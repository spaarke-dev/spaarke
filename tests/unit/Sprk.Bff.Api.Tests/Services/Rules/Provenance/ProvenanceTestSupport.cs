using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Rules.Bundles;
using Spaarke.Rules.Evaluation;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Rules.Provenance;
using Sprk.Bff.Api.Services.Rules.Store;
using Sprk.Bff.Api.Tests.Services.Rules.Store;

namespace Sprk.Bff.Api.Tests.Services.Rules.Provenance;

/// <summary>
/// The provenance lookup's world (spaarke-rules-engine-r1 task 419): the committed release imported into the real store over in-memory files, and
/// an in-memory <c>sprk_event</c> table behind a strict Moq <see cref="IGenericEntityService"/>. Every read of the table is recorded.
/// </summary>
internal sealed class ProvenanceWorld
{
    public static readonly Guid EngineTaskId = Guid.Parse("e0419000-0000-4000-8000-000000000001");
    public static readonly Guid ManualTaskId = Guid.Parse("e0419000-0000-4000-8000-000000000002");
    public static readonly Guid SourceActionId = Guid.Parse("e0419000-0000-4000-8000-0000000000a1");
    public static readonly Guid AbsentTaskId = Guid.Parse("e0419000-0000-4000-8000-0000000000ff");

    private readonly Dictionary<Guid, Entity> _events = [];

    public ProvenanceWorld(bool scanning = false)
    {
        Rig = new RulesStoreRig(scanning);
        Rule = ReleaseBundleReader.Read(RulesReleaseFiles.CanonicalBundle).Content!.Rules.First();
        Events = new Mock<IGenericEntityService>(MockBehavior.Strict);
        Events.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Returns((QueryExpression query, CancellationToken _) =>
            {
                Reads.Add(query.EntityName);
                var id = (Guid)query.Criteria.Conditions.Single(c => c.AttributeName == "sprk_eventid").Values.Single();
                var collection = new EntityCollection();
                if (_events.TryGetValue(id, out var row))
                {
                    collection.Entities.Add(row);
                }

                return Task.FromResult(collection);
            });
    }

    public RulesStoreRig Rig { get; }

    /// <summary>A rule of the committed release: the one the engine Task is stamped with.</summary>
    public CompiledRule Rule { get; }

    public Mock<IGenericEntityService> Events { get; }

    public List<string> Reads { get; } = [];

    public async Task<ProvenanceWorld> ImportedAsync()
    {
        (await Rig.ImportAsync()).Outcome.Should().Be(ReleaseImportOutcome.Applied);
        return this;
    }

    /// <summary>An engine Task stamped with <see cref="Rule"/> of the committed release; <paramref name="edit"/> changes the row afterwards.</summary>
    public Entity AddEngineTask(Guid id, Action<Entity>? edit = null)
    {
        var row = new Entity("sprk_event", id)
        {
            ["sprk_source"] = new OptionSetValue(5),
            ["sprk_rulekey"] = Rule.Document.RuleKey,
            ["sprk_ruleversion"] = Rule.Document.Version.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["sprk_releaseid"] = RulesReleaseFiles.ReleaseId,
            ["sprk_contenthash"] = Rule.ContentHash,
            ["sprk_engineversion"] = "1.0.0",
            ["sprk_calendarversion"] = "USPTO 2027.1",
            ["sprk_sourceaction"] = new EntityReference("sprk_event", SourceActionId),
            ["sprk_runid"] = "run-419",
        };
        edit?.Invoke(row);
        _events[id] = row;
        return row;
    }

    /// <summary>A Task a person created: no stamps.</summary>
    public Entity AddManualTask(Guid id, int? source = 0)
    {
        var row = new Entity("sprk_event", id);
        if (source is { } value)
        {
            row["sprk_source"] = new OptionSetValue(value);
        }

        _events[id] = row;
        return row;
    }

    public ProvenanceService Service(ILogger<ProvenanceService>? logger = null) =>
        new(Events.Object, new ReleaseRulesReader(Rig.Store, Releases, NullLogger<ReleaseRulesReader>.Instance), logger ?? NullLogger<ProvenanceService>.Instance);

    /// <summary>The verified-bundle cache the services of this world share (a singleton in the host).</summary>
    public VerifiedReleaseCache Releases { get; } = new();
}

/// <summary>
/// The caller's own Dataverse security context for the by-version report (task 419): every <c>sprk_event</c> row is readable by a set of
/// callers, and a read returns only the rows the CURRENT caller may read, in pages of <see cref="PageSize"/> linked by an absolute
/// <c>@odata.nextLink</c>, as Dataverse does. Everything else throws: the report never writes.
/// </summary>
internal sealed class FakeUserClient : IDataverseUserClient
{
    public const string Org = "https://example.crm.dynamics.com";

    private readonly List<(string Json, HashSet<string> Readers)> _rows = [];

    /// <summary>The caller whose security context the next reads run under.</summary>
    public string Caller { get; set; } = "insider";

    public int PageSize { get; set; } = 1000;

    /// <summary>When set, every read answers it (a user context that is missing, throttling, a fault).</summary>
    public DataverseUserResponse? Failure { get; set; }

    public List<string> Paths { get; } = [];

    /// <summary>From this (1-based) request on, a read answers a Dataverse fault (a later page fails).</summary>
    public int? FailFromRequest { get; set; }

    /// <summary>The root of a next-page link (default: the Web API root of <see cref="Org"/>); another value is a link that does not point into the API.</summary>
    public string NextLinkHost { get; set; } = $"{Org}/api/data/v9.2/";

    /// <summary>Adds one engine row readable by <paramref name="readers"/>; <paramref name="kind"/> null is a row with no event type.</summary>
    public void Add(
        string ruleKey, string version, string release, int statusCode, string[] readers, int? kind = 100000001, string? versionJson = null)
    {
        var type = kind is { } k ? $"{{\"sprk_catalogkind\":{k}}}" : "null";
        var versionPart = versionJson ?? (version is null ? "null" : JsonSerializer.Serialize(version));
        _rows.Add((
            $"{{\"sprk_eventid\":\"{Guid.NewGuid()}\",\"sprk_rulekey\":{JsonSerializer.Serialize(ruleKey)},\"sprk_ruleversion\":{versionPart},"
            + $"\"sprk_releaseid\":{JsonSerializer.Serialize(release)},\"statuscode\":{statusCode},\"sprk_EventType_Ref\":{type}}}",
            [.. readers]));
    }

    public Task<DataverseUserResponse> GetAsync(string relativePath, CancellationToken cancellationToken)
    {
        Paths.Add(relativePath);
        if (FailFromRequest is { } from && Paths.Count >= from)
        {
            return Task.FromResult(DataverseUserResponse.Fail(500, DataverseUserClientErrorCodes.ServiceError, "a later page failed"));
        }

        if (Failure is { } failure)
        {
            return Task.FromResult(failure);
        }

        var skip = 0;
        var marker = relativePath.IndexOf("&$skiptoken=", StringComparison.Ordinal);
        if (marker >= 0)
        {
            skip = int.Parse(relativePath[(marker + "&$skiptoken=".Length)..], System.Globalization.CultureInfo.InvariantCulture);
        }

        var onlyKey = System.Text.RegularExpressions.Regex.Match(relativePath, "sprk_rulekey eq '([^']+)'") is { Success: true } m ? m.Groups[1].Value : null;
        var visible = _rows
            .Where(r => r.Readers.Contains(Caller) && (onlyKey is null || r.Json.Contains($"\"sprk_rulekey\":\"{onlyKey}\"", StringComparison.Ordinal)))
            .Select(r => r.Json)
            .ToList();
        var page = visible.Skip(skip).Take(PageSize).ToList();
        var next = skip + PageSize < visible.Count
            ? $",\"@odata.nextLink\":\"{NextLinkHost}{BasePath(relativePath)}&$skiptoken={skip + PageSize}\""
            : string.Empty;
        using var document = JsonDocument.Parse($"{{\"value\":[{string.Join(',', page)}]{next}}}");
        return Task.FromResult(DataverseUserResponse.Ok(200, document.RootElement.Clone()));
    }

    private static string BasePath(string path)
    {
        var marker = path.IndexOf("&$skiptoken=", StringComparison.Ordinal);
        return marker >= 0 ? path[..marker] : path;
    }

    public Task<DataverseUserResponse> PostAsync(string absoluteApiPath, string jsonBody, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("The report never writes.");

    public Task<DataverseUserResponse> PostAsync(string absoluteApiPath, string jsonBody, bool preferRepresentation, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("The report never writes.");

    public Task<DataverseUserResponse> PatchAsync(string relativePath, string jsonBody, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("The report never writes.");

    public Task<DataverseUserResponse> DeleteAsync(string relativePath, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("The report never writes.");
}
