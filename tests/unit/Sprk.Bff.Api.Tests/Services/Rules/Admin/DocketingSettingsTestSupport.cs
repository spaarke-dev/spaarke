using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Rules.Admin;
using Sprk.Bff.Api.Services.Rules.Release;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Tests.Services.Rules.Store;

namespace Sprk.Bff.Api.Tests.Services.Rules.Admin;

/// <summary>Rows and documents for the docketing settings tests (task 418).</summary>
internal static class SettingsTestData
{
    public static readonly Guid AdminUser = Guid.Parse("a1c70000-0000-4000-8000-000000000418");
    public static readonly Guid AdminOid = Guid.Parse("0b7d1f60-9c3a-4d21-8f5e-2a6b7c8d0418");
    public static readonly Guid OtherPerson = Guid.Parse("a1c70000-0000-4000-8000-000000000419");
    public static readonly Guid TeamId = Guid.Parse("7e470000-0000-4000-8000-000000000418");

    public static SettingsCaller Caller { get; } = new(AdminUser, AdminOid);

    public static Guid PolicyId => ReleaseManifestRow.DocketingSettingsPolicyId;

    public static Guid VersionId(int number) => ReleaseManifestRow.DocketingSettingsVersionIdFor(number);

    /// <summary>The committed default settings, as a tree to edit.</summary>
    public static JsonObject Defaults() => JsonNode.Parse(DocketingSettingsValidator.DefaultSettingsText)!.AsObject();

    public static string Text(JsonObject settings) => settings.ToJsonString();

    public static string With(Action<JsonObject> edit)
    {
        var settings = Defaults();
        edit(settings);
        return Text(settings);
    }

    public static Entity Policy(Guid? currentVersion, Guid? id = null, int domain = RuleDomains.PolicyDomainDocketing, string code = DocketingSettingsStore.PolicyCode)
    {
        var row = new Entity("sprk_policy", id ?? PolicyId)
        {
            ["sprk_policycode"] = code,
            [RuleDomains.PolicyDomainColumn] = new OptionSetValue(domain),
            ["sprk_name"] = "Docketing settings",
        };
        if (currentVersion is { } current)
        {
            row["sprk_currentversion"] = new EntityReference("sprk_policyversion", current);
        }

        return row;
    }

    public static Entity Version(int number, string body, DateTime? inForceFrom, Guid? policyId = null, DateTime? createdOn = null, int ruleType = DocketingSettingsStore.RuleTypeDocketingSettings) =>
        new("sprk_policyversion", VersionId(number))
        {
            ["sprk_policy"] = new EntityReference("sprk_policy", policyId ?? PolicyId),
            ["sprk_versionnumber"] = number,
            ["sprk_ruletype"] = new OptionSetValue(ruleType),
            ["sprk_rulebody"] = body,
            ["sprk_inforcefrom"] = inForceFrom,
            ["createdon"] = createdOn,
        };

    /// <summary>The BFF application user (the fake's WhoAmI): the only identity whose preview rows count (uac-r2 pass 1 K5).</summary>
    public static readonly Guid AppUser = Guid.Parse("a1b2c3d4-0418-4000-8000-0000000000ab");

    public static Entity Preview(Guid id, Guid proposalId, Guid person, DateTime? completedOn, int kind = 100000002, int status = 100000002, int domain = RuleDomains.PolicyDomainDocketing, Guid? createdBy = null) =>
        new("sprk_rulesimulation", id)
        {
            ["createdby"] = new EntityReference("systemuser", createdBy ?? AppUser),
            ["modifiedby"] = new EntityReference("systemuser", AppUser),
            [RuleDomains.PolicyDomainColumn] = new OptionSetValue(domain),
            ["sprk_kind"] = new OptionSetValue(kind),
            ["sprk_status"] = new OptionSetValue(status),
            ["sprk_settingsversion"] = new EntityReference("sprk_policyversion", proposalId),
            ["sprk_createdbyperson"] = new EntityReference("systemuser", person),
            ["sprk_completedon"] = completedOn,
        };

    /// <summary>A rule of the committed release, with <paramref name="edit"/> applied to its JSON, compiled as the store compiles it.</summary>
    public static CompiledRule Rule(string ruleKey, Action<JsonObject>? edit = null)
    {
        var bundle = JsonNode.Parse(RulesReleaseFiles.OnDiskBundle)!;
        var doc = bundle["artifacts"]!.AsArray()
            .Select(a => a!["content"]!)
            .First(c => c["ruleKey"]?.GetValue<string>() == ruleKey)
            .DeepClone()
            .AsObject();
        edit?.Invoke(doc);
        return CompiledRule.Compile(RuleJson.Parse(doc.ToJsonString()));
    }
}

/// <summary>The settings service over an in-memory policy store and the real rules store (the committed release imported).</summary>
internal sealed class SettingsRig
{
    public SettingsRig()
    {
        Owners.Setup(o => o.ResolveOwnerAsync(It.IsAny<RecordOwnershipContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => OwnerAnswer);
        Rows.Mock.Setup(e => e.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(() => AppIdentity);
    }

    public RulesStoreRig Release { get; } = new();

    public RuleSetFake Rows { get; } = new();

    public Mock<IRecordOwnershipResolver> Owners { get; } = new();

    public RecordOwnerResolution OwnerAnswer { get; set; } = RecordOwnerResolution.Owned(SettingsTestData.TeamId);

    /// <summary>What WhoAmI answers for the BFF's connection (Guid.Empty: unknown).</summary>
    public Guid AppIdentity { get; set; } = SettingsTestData.AppUser;

    public CapturingLogger<AdminAuditWriter> AuditLog { get; } = new();

    public DocketingSettingsStore Store => new(Rows.Service);

    /// <summary>The configuration the save-time notice group check reads (the security team names).</summary>
    public IConfiguration Configuration { get; } = new ConfigurationBuilder().Build();

    public DocketingSettingsService Service => new(
        Store, Rows.Service, Release.Store, Release.Cache, Owners.Object, new AdminAuditWriter(AuditLog), Release.Time, Configuration,
        NullLogger<DocketingSettingsService>.Instance);

    public DateTime Now => Release.Time.GetUtcNow().UtcDateTime;

    public static async Task<SettingsRig> CreateAsync(bool importRelease = true)
    {
        var rig = new SettingsRig();
        if (importRelease)
        {
            (await rig.Release.ImportAsync()).Outcome.Should().Be(Sprk.Bff.Api.Services.Rules.Store.ReleaseImportOutcome.Applied);
        }

        return rig;
    }

    /// <summary>DK-SETTINGS as the H12b seed leaves it: the policy and version 1 (the defaults) in force.</summary>
    public SettingsRig Seeded()
    {
        Rows.Add(SettingsTestData.Version(1, SettingsTestData.Text(SettingsTestData.Defaults()), new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            createdOn: new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)));
        Rows.Add(SettingsTestData.Policy(SettingsTestData.VersionId(1)));
        return this;
    }

    public Entity Policy => Rows.Rows[SettingsTestData.PolicyId];

    public Guid? CurrentVersionId => Policy.GetAttributeValue<EntityReference>("sprk_currentversion")?.Id;

    public IReadOnlyList<Entity> Table(string table) => Rows.Rows.Values.Where(r => r.LogicalName == table).ToList();

    /// <summary>Saves a proposal and stamps its createdon (Dataverse's), returning its id.</summary>
    public async Task<SettingsProposal> ProposeAsync(string text)
    {
        var result = await Service.ProposeAsync(text, SettingsTestData.Caller, CancellationToken.None);
        result.ErrorCode.Should().BeNull(result.Detail);
        Rows.Rows[result.Value!.ProposalId]["createdon"] = Now;
        return result.Value;
    }
}

/// <summary>An <see cref="ILogger{T}"/> that keeps every entry.</summary>
internal sealed class CapturingLogger<T> : ILogger<T>
{
    public ConcurrentQueue<(LogLevel Level, EventId Event, string Message)> Entries { get; } = new();

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
        Entries.Enqueue((logLevel, eventId, formatter(state, exception)));

    public int Count(EventId id) => Entries.Count(e => e.Event.Id == id.Id);
}
