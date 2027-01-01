using System.Data;
using System.Globalization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Monitoring;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Services.Signals.Actions;
using Sprk.Bff.Api.Tests.Services.Communication;
using Sprk.Bff.Api.Tests.Services.Signals;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Directory = Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory;

namespace Sprk.Bff.Api.Tests.Api.Monitoring;

/// <summary>
/// One flagged (or unflagged) record, a matter unless a test says otherwise, its Decision Records, the team and the caller's rights, for the Don't Monitor route
/// (spaarke-data-onboarding-r1 task 046). The access checks, the service, the writer and the team resolution are the real ones; doubled are the
/// Dataverse reads and writes, the questions asked with the caller's token, and the baseline pass.
/// </summary>
internal sealed class DontMonitorWorld
{
    internal const string Token = "user-token";
    internal const string Table = "sprk_matter";

    internal static readonly Guid Record = Guid.Parse("00460000-0000-4000-8000-0000000001a1");
    internal static readonly Guid Caller = Guid.Parse("00460000-0000-4000-8000-0000000001b1");
    private static readonly Guid Team = Guid.Parse("00460000-0000-4000-8000-0000000001e1");

    private readonly Directory _directory = Directory.Standard();
    private readonly Mock<IGenericEntityService> _teamReads = new(MockBehavior.Strict);
    private readonly string _table;
    private long _version = 7;
    private int _standsBaselined;

    public DontMonitorWorld(bool flagged, RecordOwnerResolution? owner = null, string table = Table, IRecordOwnershipResolver? owners = null)
    {
        _table = table;
        Writer = DecisionRecordWriterTests.WithBillingLookups(new DecisionRecordWriterTests.Harness(
            owner, owners, recordTypes: new Dictionary<string, Guid>(RecordTypeCatalogStub.SpaarkeDev1) { ["sprk_ipfamily"] = Guid.NewGuid() }));
        Row = new Entity(table, Record) { ["sprk_dontmonitor"] = flagged, ["versionnumber"] = _version };
        Writer.Rows[(table, Record)] = Row;
        Writer.BeforeCreate = row =>
        {
            Steps.Add("decision");
            if ((DecisionFault ?? OnDecision?.Invoke(row)) is { } fault) throw fault;
        };
        Writer.QueryFault = (query, ct) =>
        {
            if (query.EntityName == "sprk_decisionrecord") Steps.Add("key");
            return ct.IsCancellationRequested ? new OperationCanceledException(ct) : ReadFault?.Invoke(query);
        };
        Writer.Entities.Setup(e => e.GetEntitySetNameAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string table, CancellationToken _) => table == "sprk_policy" ? "sprk_policies" : table + "s");
        Writer.Entities.Setup(e => e.UpdateIfRowVersionMatchesAsync(
                It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, string version, Dictionary<string, object> fields, CancellationToken ct) =>
            {
                BeforeFlagWrite?.Invoke();
                ct.ThrowIfCancellationRequested();
                if (version != _version.ToString(CultureInfo.InvariantCulture))
                    return Task.FromException(new DBConcurrencyException());
                Steps.Add("flag");
                FlagWrites.Add((table, id, fields));
                SetFlag((bool)fields["sprk_dontmonitor"]);
                return Task.CompletedTask;
            });

        _directory.CustomerBusinessUnitSetting = Directory.ChildBu.ToString();
        _directory.WithTeam(Team, Directory.ChildBu, isDefault: false, teamType: 0, "Monitoring administrators");
        _teamReads.Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Returns(async (QueryExpression query, CancellationToken ct) =>
            {
                if (query.EntityName != "teammembership")
                    return _directory.Answer(query);
                Steps.Add("membership");
                if (MembershipNeverAnswers) await Task.Delay(Timeout.Infinite, ct);
                if (MembershipFault is { } fault) throw fault;
                return new EntityCollection(IsMember ? [new Entity("teammembership", Guid.NewGuid())] : []);
            });
        Access = new DontMonitorAccess(
            new Probe(this),
            new MonitoringAdministrators(
                _teamReads.Object,
                new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ExternalAccess:CustomerBusinessUnitId"] = _directory.CustomerBusinessUnitSetting,
                    [MonitoringAdminOptions.TeamIdKey] = Team.ToString(),
                }).Build(),
                NullLogger<MonitoringAdministrators>.Instance),
            Writer.Entities.Object, Clock, AccessLog);
        Service = new DontMonitorService(Writer.Entities.Object, Writer.Writer, Access, PassAsync, Clock, ServiceLog);
    }

    public DecisionRecordWriterTests.Harness Writer { get; }
    public FakeTimeProvider Clock { get; } = new();
    public CapturingLogger<DontMonitorAccess> AccessLog { get; } = new();
    public CapturingLogger<DontMonitorService> ServiceLog { get; } = new();
    public DontMonitorAccess Access { get; }
    public DontMonitorService Service { get; }

    /// <summary>What was asked and written, in order: rights, membership, key, pass, flag, decision.</summary>
    public List<string> Steps { get; } = [];
    public List<(string Table, Guid Id, Dictionary<string, object> Fields)> FlagWrites { get; } = [];
    public Entity Row { get; }
    public bool Flag => Row.GetAttributeValue<bool>("sprk_dontmonitor");

    /// <summary>The caller's rights on a record; null is no answer.</summary>
    public Func<Guid, AccessRights?> Rights { get; set; } = id => id == Record ? AccessRights.Read | AccessRights.Write : AccessRights.None;
    public CallerIdentityAnswer Identity { get; set; } = CallerIdentityAnswer.Known(Caller);
    public bool IsMember { get; set; } = true;
    public Exception? MembershipFault { get; set; }
    public bool MembershipNeverAnswers { get; set; }
    public HashSet<Guid> ReadablePolicies { get; } = [];

    /// <summary>What a pass finds; its <see cref="SignalBaselineResult.Baselined"/> is what it writes when nothing stands as baselined yet.</summary>
    public Func<CancellationToken, Task<SignalBaselineResult>> Pass { get; set; } = _ => Task.FromResult(new SignalBaselineResult(SignalBaselineOutcome.Completed));
    public Action? BeforeFlagWrite { get; set; }
    public Exception? DecisionFault { get; set; }

    /// <summary>Runs inside each create of a Decision Record; the create fails with what it returns.</summary>
    public Func<Entity, Exception?>? OnDecision { get; set; }
    public Func<QueryExpression, Exception?>? ReadFault { get; set; }

    /// <summary>Someone else writes the record, with the flag as it is or another.</summary>
    public void SetFlag(bool flag)
    {
        Row["sprk_dontmonitor"] = flag;
        Row["versionnumber"] = ++_version;
    }

    /// <summary>A policy that the pass could not judge.</summary>
    public DontMonitorWorld WithPolicy(string code, bool readable)
    {
        var id = Guid.NewGuid();
        Writer.Rows[("sprk_policy", id)] = new Entity("sprk_policy", id) { ["sprk_policycode"] = code };
        if (readable) ReadablePolicies.Add(id);
        return this;
    }

    public static DontMonitorDecisionRecordRequest Request(bool value, Guid? requestId = null, string reason = "Agreed with the client") =>
        new(new DecisionRecordRef(Table, Record), requestId ?? Guid.Parse("00460000-0000-4000-8000-0000000001c1"), value, reason, Caller);

    public Task<DontMonitorResult> ApplyAsync(
        bool value, DontMonitorConfirmation? confirm = null, Guid? requestId = null, string reason = "Agreed with the client", CancellationToken ct = default) =>
        Service.ApplyAsync(Request(value, requestId, reason) with { Subject = new DecisionRecordRef(_table, Record) }, confirm, Token, ct);

    private async Task<SignalBaselineResult> PassAsync(string table, Guid id, CancellationToken ct)
    {
        Steps.Add("pass");
        if (table != _table || id != Record || !Flag) throw new InvalidOperationException("The pass runs on the flagged record.");

        // As the real one: what stands as baselined is not written again.
        var found = await Pass(ct);
        var written = Math.Max(0, found.Baselined - _standsBaselined);
        _standsBaselined += written;
        return found with { Baselined = written, StandsBaselined = _standsBaselined };
    }

    /// <summary>The questions asked as the caller.</summary>
    private sealed class Probe(DontMonitorWorld world) : CallerRecordAccessProbe(
        new HttpClient(), new ConfigurationBuilder().Build(), NullLogger<CallerRecordAccessProbe>.Instance)
    {
        public override Task<CallerIdentityAnswer> GetCallerIdentityAsync(string? callerBearerToken, CancellationToken ct = default) =>
            Task.FromResult(callerBearerToken == Token ? world.Identity : CallerIdentityAnswer.Nobody);

        public override Task<AccessRights?> GetCallerRightsForAuthorizationGateOrUnknownAsync(
            string? callerBearerToken, string entitySet, Guid recordId, CancellationToken ct = default)
        {
            world.Steps.Add("rights");
            return Task.FromResult(callerBearerToken == Token && entitySet.StartsWith("sprk_", StringComparison.Ordinal) ? world.Rights(recordId) : null);
        }

        public override Task<IReadOnlyList<AccessRights?>> GetCallerRightsForRecordsOrUnknownAsync(
            string? callerBearerToken, IReadOnlyList<(string EntitySet, Guid RecordId)> targets, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AccessRights?>>(
                [.. targets.Select(t => t.EntitySet == "sprk_policies" && world.ReadablePolicies.Contains(t.RecordId) ? AccessRights.Read : (AccessRights?)null)]);
    }
}
