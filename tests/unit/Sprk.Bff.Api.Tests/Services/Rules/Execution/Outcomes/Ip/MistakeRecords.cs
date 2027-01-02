using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Tests.Shared.Ip;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Ip;

/// <summary>
/// spaarke-rules-engine-r1 task 405ad (rules 9 to 14a): what people stated about renewal periods closed by mistake, as IP's Decision Records, and the engine's one
/// question about them (<see cref="RenewalMistakeStatements"/>) over IP's REAL reader. The renewal rows are the test's own (<paramref name="renewals"/>), so a statement
/// is in force only when the row really agrees with it.
/// </summary>
internal sealed class MistakeRecords(Func<IEnumerable<Entity>> renewals)
{
    private static readonly DateTime CreatedOn = new(2026, 3, 1, 8, 30, 15, DateTimeKind.Utc);

    private readonly List<Entity> _records = [];

    /// <summary>How many times the Decision Records of statements were asked for.</summary>
    public int Asked { get; private set; }

    /// <summary>While set, no Decision Record can be read.</summary>
    public bool Fail { get; set; }

    /// <summary>While set, the identity that writes the Decision Records can't be looked up.</summary>
    public bool NoWriter { get; set; }

    /// <summary>Runs before each read of the Decision Records.</summary>
    public Action? OnAsk { get; set; }

    /// <summary>The engine's question over a Dataverse with no Decision Record, for a test that is not about one.</summary>
    public static RenewalMistakeStatements None() => new MistakeRecords(() => []).Statements();

    public RenewalMistakeStatements Statements(ILogger<RenewalMistakeStatements>? logger = null)
    {
        var entities = Entities();
        return new RenewalMistakeStatements(IpPeriodCloseSamples.MistakeReader(entities), entities, logger ?? NullLogger<RenewalMistakeStatements>.Instance);
    }

    /// <summary>IP's reader of the statements and settlements, over the same records.</summary>
    public IpClosedByMistakeReader Reader() => IpPeriodCloseSamples.MistakeReader(Entities());

    /// <summary>IP's reader of the reinstatements, which gives the identities a record is checked with, over the same records.</summary>
    public IpReinstatementReader Reinstatements() => IpReinstatementSamples.Reader(Entities(), _ => NoWriter ? throw new TimeoutException() : Task.FromResult(IpReinstatementSamples.Writer));

    /// <summary>The records that are there.</summary>
    public IReadOnlyList<Entity> Records => _records;

    /// <summary>A person abandoned <paramref name="renewal"/>, on the row and as its record, as IP writes them together. The record's id.</summary>
    public Guid Abandon(Entity renewal, Guid person, DateTime at)
    {
        renewal["createdon"] = CreatedOn;
        renewal[IpRenewalDecisionRules.OutcomeColumn] = new OptionSetValue((int)IpFactCodes.OutcomeAbandoned);
        renewal[IpRenewalDecisionRules.DecisionColumn] = new OptionSetValue((int)IpRenewalDecisionRules.DecisionAbandon);
        renewal[IpRenewalDecisionRules.DecisionActorColumn] = new OptionSetValue((int)IpRenewalDecisionRules.ActorUser);
        renewal[IpRenewalDecisionRules.DecidedByColumn] = new EntityReference("systemuser", person);
        renewal[IpRenewalDecisionRules.DecidedOnColumn] = at;
        renewal.Attributes.Remove(IpRenewalDecisionRules.PipelineColumn);
        var (right, period) = (renewal.GetAttributeValue<EntityReference>("sprk_rightid").Id, renewal.GetAttributeValue<int>("sprk_periodnumber"));
        var facts = IpPeriodCloseSamples.Change(IpRenewalDecisionKey.Abandon, person: person, right: right, period: period, toWrite: at) with { RowCreatedOn = CreatedOn };
        _records.Add(IpPeriodCloseSamples.Record(facts));
        return facts.RecordId;
    }

    private IGenericEntityService Entities()
    {
        var entities = new Mock<IGenericEntityService>(MockBehavior.Strict);
        entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>())).Returns((QueryExpression query, CancellationToken ct) =>
        {
            ct.ThrowIfCancellationRequested();
            if (query.EntityName == "sprk_decisionrecord")
            {
                OnAsk?.Invoke();
                Asked++;
                if (Fail)
                    throw new TimeoutException("secret-405ad: the records could not be read");
            }

            var rows = query.EntityName switch
            {
                "sprk_decisionrecord" => _records,
                IpRenewalPeriodWriter.Table => renewals(),
                _ => throw new InvalidOperationException($"IP's reader of statements does not read {query.EntityName}."),
            };
            return Task.FromResult(new EntityCollection(rows.Where(r => InMemoryEntityWorld.Matches(r, query.Criteria)).Select(r => Projected(r, query.ColumnSet)).ToList()));
        });
        return entities.Object;
    }

    /// <summary>
    /// A person's statement that <paramref name="renewal"/>, a row with a final outcome, was closed by mistake. A row without the times that IP's own writes leave
    /// gets them here. <paramref name="ofEarlierRow"/>: the statement is about a row that was there before this one.
    /// </summary>
    public IpMistakeStatementFacts State(Entity renewal, string outcome = IpRenewalDecisionKey.OutcomePaidOtherChannel, bool ofEarlierRow = false, string createdOn = "2027-01-21")
    {
        if (!renewal.Contains("createdon"))
            renewal["createdon"] = CreatedOn;
        if (!renewal.Contains(IpRenewalDecisionRules.DecidedOnColumn))
            renewal[IpRenewalDecisionRules.DecidedOnColumn] = new DateTime(2027, 1, 20, 14, 30, 0, DateTimeKind.Utc);
        var facts = IpPeriodCloseSamples.Mistake(
            renewal.GetAttributeValue<EntityReference>("sprk_rightid").Id, renewal.GetAttributeValue<int>("sprk_periodnumber"), outcome: outcome,
            decidedOn: renewal.GetAttributeValue<DateTime>(IpRenewalDecisionRules.DecidedOnColumn),
            rowCreated: ofEarlierRow ? CreatedOn.AddDays(-30) : renewal.GetAttributeValue<DateTime>("createdon"));
        _records.Add(IpPeriodCloseSamples.Record(facts, createdOn: createdOn));
        return facts;
    }

    /// <summary>The true outcome of <paramref name="statement"/>, on the row and as its record, as IP writes them together. The record's id.</summary>
    public Guid Settle(Entity renewal, IpMistakeStatementFacts statement, string outcome, DateOnly? paidOn = null, string at = "2027-01-22T10:00:00Z")
    {
        var written = DateTimeOffset.Parse(at, System.Globalization.CultureInfo.InvariantCulture).UtcDateTime;
        var facts = IpPeriodCloseSamples.TrueOutcome(statement, outcome: outcome, paidOn: paidOn ?? new DateOnly(2027, 1, 15), toWrite: written);
        _records.Add(IpPeriodCloseSamples.Record(facts, createdOn: "2027-01-22"));
        renewal[IpRenewalDecisionRules.OutcomeColumn] = new OptionSetValue((int)CodeOf(outcome));
        renewal[IpRenewalDecisionRules.DecidedOnColumn] = written;
        renewal.Attributes.Remove("sprk_paidon");
        if (outcome == IpRenewalDecisionKey.OutcomePaid)
            renewal["sprk_paidon"] = (paidOn ?? new DateOnly(2027, 1, 15)).ToDateTime(TimeOnly.MinValue);
        return facts.RecordId;
    }

    /// <summary>Makes the record one that IP does not trust: a person changed it.</summary>
    public void Untrust(Guid record) => IpReinstatementSamples.ChangedForAPerson(_records.Single(r => r.Id == record));

    /// <summary>The record, for a test that changes it.</summary>
    public Entity Of(Guid record) => _records.Single(r => r.Id == record);

    /// <summary>The record is not there. The answer puts it back.</summary>
    public Action Remove(Guid record)
    {
        var removed = Of(record);
        _records.Remove(removed);
        return () => _records.Add(removed);
    }

    /// <summary>Changes what the record states and not its id: what it says is not believed, so what it is about cannot be read from it.</summary>
    public void Restate(Guid record, IpMistakeStatementFacts facts) =>
        _records.Single(r => r.Id == record)["sprk_factsnapshot"] = IpPeriodCloseSamples.SnapshotOf(facts);

    /// <summary>The right was reinstated, which leaves the periods up to <paramref name="lapsedPeriod"/> behind.</summary>
    public void Reinstated(Guid right, int lapsedPeriod) => _records.Add(IpReinstatementSamples.Record(IpReinstatementSamples.Facts(right, lapsedPeriod)));

    internal static long CodeOf(string outcome) => outcome switch
    {
        IpRenewalDecisionKey.OutcomePaid => IpFactCodes.OutcomePaid,
        IpRenewalDecisionKey.OutcomePaidOtherChannel => IpFactCodes.OutcomePaidOtherChannel,
        IpRenewalDecisionKey.OutcomeNotPayable => IpRenewalDecisionRules.OutcomeNotPayable,
        IpRenewalDecisionKey.OutcomeAbandoned => IpFactCodes.OutcomeAbandoned,
        _ => throw new ArgumentOutOfRangeException(nameof(outcome)),
    };

    private static Entity Projected(Entity row, ColumnSet columns)
    {
        var copy = new Entity(row.LogicalName, row.Id) { RowVersion = row.RowVersion };
        foreach (var column in columns.Columns.Where(row.Contains))
            copy[column] = row[column];
        return copy;
    }
}
