using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Spaarke.Rules.Evaluation.Cycles;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Tests.Shared.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Ip;

/// <summary>
/// Task 405ah: what the engine's read of IP's own renewal row (<see cref="IpRenewalRowReader"/>) makes of the outcome "Not paid": this application's own row, a
/// finished period, whatever its pipeline says. A value the engine does not know is still not trusted.
/// </summary>
public sealed class IpRenewalRowReaderNotPaidTests
{
    private static readonly Guid App = Guid.Parse("405a0000-0000-4000-8000-000000000001");
    private static readonly Guid Right = Guid.Parse("405a0000-0000-4000-8000-000000000002");
    private const int Period = 4;
    private const long Unknown = 100000009;

    private static Entity Row(long outcome, params (string Column, object Value)[] values)
    {
        var row = new Entity(IpRenewalPeriodWriter.Table, IpRenewalRowId.RowIdOf(Right, designItemId: null, Period))
        {
            [IpRenewalPeriodWriter.CreatedByColumn] = new EntityReference("systemuser", App),
            [IpRenewalPeriodWriter.RightColumn] = new EntityReference(IpRenewalPeriodWriter.RightTable, Right),
            [IpRenewalPeriodWriter.PeriodColumn] = Period,
            [IpRenewalDecisionRules.OutcomeColumn] = new OptionSetValue((int)outcome),
        };
        foreach (var (column, value) in values)
            row[column] = value;
        return row;
    }

    private static Mock<IGenericEntityService> Holding(Entity row)
    {
        var dataverse = new Mock<IGenericEntityService>();
        dataverse.Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression query, CancellationToken _) => QueriedColumns.Of(query, new EntityCollection([row])));
        dataverse.Setup(d => d.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(App);
        return dataverse;
    }

    private static async Task<(RenewalPeriodOutcome? Outcome, IpRenewalPeriodRowState OfTheRight, IpRenewalPeriodRowState OfThePeriod)> ReadAsync(Entity row)
    {
        var read = (await IpRenewalRowReader.ReadRightAsync(Holding(row).Object, Right, CancellationToken.None)).Should().ContainSingle("the row is this application's own").Which;
        read.Period.Should().Be(Period);
        return (IpRenewalRowReader.OutcomeOf(read.Row), IpRenewalRowReader.StateOf(read.Row, skippedThroughPeriod: null),
            await IpRenewalRowReader.ReadPeriodStateAsync(Holding(row).Object, IpReinstatementSamples.NoneReader(), Right, Period, Period, NullLogger.Instance, CancellationToken.None));
    }

    /// <summary>The row with nothing beside the outcome, with the pipeline "Lapsed", with a person's decision, and with a due date.</summary>
    private static IEnumerable<Entity> NotPaidRows() =>
    [
        Row(IpFactCodes.OutcomeNotPaid),
        Row(IpFactCodes.OutcomeNotPaid, (IpRenewalDecisionRules.PipelineColumn, new OptionSetValue((int)IpRenewalDecisionRules.PipelineLapsed))),
        Row(IpFactCodes.OutcomeNotPaid, (IpRenewalDecisionRules.DecisionColumn, new OptionSetValue((int)IpRenewalDecisionRules.DecisionAbandon)),
            (IpRenewalDecisionRules.DecisionActorColumn, new OptionSetValue((int)IpRenewalDecisionRules.ActorStanding))),
        Row(IpFactCodes.OutcomeNotPaid, (IpRenewalPeriodWriter.DueDateColumn, new DateTime(2026, 6, 1))),
    ];

    [Fact(DisplayName = "405ah must-fire: a row with the outcome Not paid is this application's own row of a finished period: Not paid whatever its pipeline and decision say, never open, lapsed or abandoned")]
    public async Task IsTrusted_Settled_NotOpen()
    {
        foreach (var row in NotPaidRows())
        {
            (await ReadAsync(row)).Should().Be((RenewalPeriodOutcome.NotPaid, IpRenewalPeriodRowState.Finished, IpRenewalPeriodRowState.Finished));

            // The read of one row by IP's own check follows IP's list of known values.
            var one = await IpRenewalRowReader.ReadAsync(Holding(row).Object, Right, Period, App, CancellationToken.None);
            (one.State, one.Outcome).Should().Be(IpFactCodes.IsKnownOutcome(IpFactCodes.OutcomeNotPaid)
                ? (IpRenewalRowState.Found, IpFactCodes.OutcomeNotPaid) : (IpRenewalRowState.Untrusted, (long?)null));
        }

        // Left behind by a reinstatement it is finished as well.
        IpRenewalRowReader.StateOf(new IpRenewalDecisionRow { Id = Guid.NewGuid(), PeriodNumber = Period, Outcome = IpFactCodes.OutcomeNotPaid }, Period)
            .Should().Be(IpRenewalPeriodRowState.Finished);
    }

    [Fact(DisplayName = "405ah must-not-fire: an outcome this build does not know is still no outcome, neither finished nor open, and its row is not trusted")]
    public async Task AnUnknownValue_IsStillUntrusted()
    {
        (await ReadAsync(Row(Unknown))).Should().Be(((RenewalPeriodOutcome?)null, IpRenewalPeriodRowState.UnknownOutcome, IpRenewalPeriodRowState.UnknownOutcome));

        (await IpRenewalRowReader.ReadAsync(Holding(Row(Unknown)).Object, Right, Period, App, CancellationToken.None))
            .Should().Be(new IpRenewalRowRead(IpRenewalRowState.Untrusted));
    }
}
