using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Rules.Closures;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;

namespace Sprk.Bff.Api.Tests.TestInfrastructure;

/// <summary>
/// spaarke-rules-engine-r1 task 405b: the app-only stamp read <c>RenewalTaskCloseGuard</c> makes before a BFF path completes an event, answered at its
/// module boundary. Every event is a person's ordinary one unless a test names it: with <see cref="MemberKeys"/> it is an engine Task of that member key,
/// with <see cref="Missing"/> the read finds no row, with <see cref="Fault"/> the read throws. #4428: an engine Task has the type <see cref="RecordsNothing"/> unless
/// <see cref="TypeCodes"/> gives it another, and <see cref="Releases"/> is the release in force that says what a type records.
/// </summary>
public sealed class RenewalStampReads
{
    public const string RenewalDue = "period:3/due";
    public const string RenewalGrace = "period:3/grace";
    public const string RenewalInstruction = "period:3/instruction";
    public const string BlockMember = "response";

    /// <summary>The engine Tasks, by event id: the member key each carries.</summary>
    public Dictionary<Guid, string> MemberKeys { get; } = [];

    /// <summary>The engine Tasks whose source Action was deleted: the lookup is empty.</summary>
    public HashSet<Guid> ActionGone { get; } = [];

    /// <summary>The confirmation state of an engine Task, by event id. A Task that is not listed has none.</summary>
    public Dictionary<Guid, int> ConfirmationStates { get; } = [];

    /// <summary>The release id an engine Task carries: no refusal names it.</summary>
    public const string TheReleaseId = "2027.Q1-release-under-test";

    /// <summary>A Task type that records an Action when it is completed.</summary>
    public const string RecordsAnAction = "PAT.REPLY.TEST";

    /// <summary>A Task type that records none.</summary>
    public const string RecordsNothing = "PAT.REPORT.TEST";

    /// <summary>A Task type that records an Action when it is abandoned, and none when it is completed.</summary>
    public const string RecordsOnlyWhenAbandoned = "PAT.FEE.TEST";

    /// <summary>The Action <see cref="RecordsAnAction"/> records: no refusal names it.</summary>
    public const string TheAction = "US.PAT.REPLY.TEST.FILED";

    /// <summary>The Task type of an engine Task, by event id; null: it has none. A Task that is not listed has <see cref="RecordsNothing"/>.</summary>
    public Dictionary<Guid, string?> TypeCodes { get; } = [];

    /// <summary>What the read of the release in force answers in place of the release.</summary>
    public enum ReleaseRead
    {
        InForce,
        None,
        Faults,
    }

    public ReleaseRead Release { get; set; }

    /// <summary>How often the release in force was read.</summary>
    public int ReleaseReads { get; private set; }

    /// <summary>The release in force as the host registers it.</summary>
    public ClosureReleaseInForce Releases => new(Mock.Of<IServiceProvider>())
    {
        Source = _ =>
        {
            ReleaseReads++;
            return Release switch
            {
                ReleaseRead.InForce => Task.FromResult<ClosureRelease?>(new ClosureRelease(Catalog.Value, (_, _, _) => null)),
                ReleaseRead.None => Task.FromResult<ClosureRelease?>(null),
                _ => Task.FromException<ClosureRelease?>(new TimeoutException("secret-detail")),
            };
        },
    };

    private static readonly Lazy<CatalogSet> Catalog = new(() => CatalogSet.Load([new CatalogSource("catalog/US-PAT.json", """
        {
          "schemaVersion": "1.0", "catalogId": "US-PAT", "description": "Test", "assurance": "authored-draft",
          "actionTypes": [
            { "code": "US.PAT.REPLY.TEST.FILED", "label": "Reply filed", "kind": "completion", "scope": { "offices": ["US"], "ipTypes": ["PATENT"] } },
            { "code": "US.PAT.FEE.TEST.LAPSE", "label": "Fee not paid", "kind": "completion", "scope": { "offices": ["US"], "ipTypes": ["PATENT"] } }
          ],
          "taskTypes": [
            { "code": "PAT.REPLY.TEST", "label": "Reply", "category": "response", "completionOutcomes": [
              { "outcome": "Completed", "completionAction": "US.PAT.REPLY.TEST.FILED" }, { "outcome": "NotApplicable" } ] },
            { "code": "PAT.REPORT.TEST", "label": "Report", "category": "report", "completionOutcomes": [{ "outcome": "Completed" }] },
            { "code": "PAT.FEE.TEST", "label": "Fee", "category": "fee", "completionOutcomes": [
              { "outcome": "Completed" }, { "outcome": "Abandoned", "completionAction": "US.PAT.FEE.TEST.LAPSE" } ] }
          ],
          "referenceCodes": {
            "referenceRelease": "ip-ref-2027.1",
            "stages": [{ "code": "PENDING", "label": "Pending" }],
            "closedReasons": [{ "code": "EXPIRED", "label": "Expired" }]
          }
        }
        """)]).Value ?? throw new InvalidOperationException("The test catalog does not load."));

    public HashSet<Guid> Missing { get; } = [];

    public Exception? Fault { get; set; }

    /// <summary>The renewals switch the check follows (uac-r2, 2026-12-22). On unless a test turns it off; production's default is off.</summary>
    public bool RenewalsOn { get; set; } = true;

    /// <summary>The switch as the host registers it, read at each ask.</summary>
    public IOptions<IpRenewalsOptions> Renewals => new SwitchOptions(this);

    private sealed class SwitchOptions(RenewalStampReads owner) : IOptions<IpRenewalsOptions>
    {
        public IpRenewalsOptions Value => new() { Enabled = owner.RenewalsOn };
    }

    /// <summary>The events asked about.</summary>
    public List<Guid> Asked { get; } = [];

    public void Reset()
    {
        MemberKeys.Clear();
        ActionGone.Clear();
        Missing.Clear();
        TypeCodes.Clear();
        ConfirmationStates.Clear();
        Release = ReleaseRead.InForce;
        ReleaseReads = 0;
        RenewalsOn = true;
        Fault = null;
        Asked.Clear();
    }

    /// <summary>Answers the stamp read on <paramref name="entities"/>, and nothing else.</summary>
    public RenewalStampReads On(Mock<IGenericEntityService> entities)
    {
        entities.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => IsStampRead(q)), It.IsAny<CancellationToken>()))
            .Returns((QueryExpression query, CancellationToken _) => Task.FromResult(Answer(query)));
        return this;
    }

    public static bool IsStampRead(QueryExpression query) =>
        query.EntityName == EngineEventColumns.Table && query.ColumnSet.Columns.Contains(EngineEventColumns.MemberKey)
        && query.Criteria.Conditions.Count == 1 && query.Criteria.Conditions[0].AttributeName == EngineEventColumns.Table + "id";

    public EntityCollection Answer(QueryExpression query)
    {
        var id = (Guid)query.Criteria.Conditions.Single().Values.Single();
        Asked.Add(id);
        if (Fault is not null)
            throw Fault;
        if (Missing.Contains(id))
            return new EntityCollection();

        var row = new Entity(EngineEventColumns.Table, id) { [EngineEventColumns.Source] = new OptionSetValue(0) };
        if (MemberKeys.TryGetValue(id, out var member))
        {
            row[EngineEventColumns.Source] = new OptionSetValue(EngineEventColumns.EngineSourceValue);
            foreach (var stamp in EngineEventColumns.RequiredStamps)
                row[stamp] = "stamped";
            row[EngineEventColumns.ReleaseId] = TheReleaseId;
            row[EngineEventColumns.MemberKey] = member;
            if (ConfirmationStates.TryGetValue(id, out var state))
                row[EngineEventColumns.ConfirmationState] = new OptionSetValue(state);
            if (TypeCodes.GetValueOrDefault(id, RecordsNothing) is { } type)
                row[EngineEventRegardingLock.TypeCodeColumn] = type;
            if (!ActionGone.Contains(id))
                row[EngineEventColumns.SourceAction] = new EntityReference(EngineEventColumns.Table, Guid.NewGuid());
        }

        return new EntityCollection([row.To(query.ColumnSet)]);
    }
}
