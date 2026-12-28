using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Tests.Shared.Ip;
using Xunit;
using static Sprk.Bff.Api.Tests.Shared.Ip.IpPeriodCloseSamples;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1, close a renewal period by hand (slice S2): the reader of the statements "closed by mistake" that are in force
/// (<see cref="IpClosedByMistakeReader"/>): when one is, when it has ended, and that an answer it cannot give is an exception and never "none". KEEP path:
/// tests/integration/data-mutation (ADR-038).
/// </summary>
public sealed class IpClosedByMistakeReaderTests
{
    private static readonly Guid OtherRight = Guid.Parse("c105e000-0000-4000-8000-0000000000a2");
    private static readonly DateTime Answered = ClosedAt.AddHours(1);

    private readonly InMemoryEntityWorld _world = new();
    private readonly Mock<ILogger<IpClosedByMistakeReader>> _log = new();
    private Func<CancellationToken, Task<Guid>>? _writer;

    private IpClosedByMistakeReader Reader() => new(_world.Entities.Object, IpReinstatementSamples.Reader(_world.Entities.Object, _writer), _log.Object);

    private Task<IpMistakeStatements> ReadAsync(params Guid[] rights) => Reader().ReadAsync(rights.Length == 0 ? [Right] : rights, default);

    private Entity Store(Entity record) => IpReinstatementSamples.Store(_world, record);

    private Entity Row(Guid? right = null, int period = 4, DateTime? decidedOn = null, DateOnly? due = null, bool grace = true) =>
        _world.Add("sprk_iprenewal", RenewalOf(right ?? Right, period),
            ("createdon", RowCreatedAt), ("sprk_rightid", new EntityReference("sprk_ipright", right ?? Right)), ("sprk_periodnumber", period),
            ("sprk_outcome", new OptionSetValue((int)IpFactCodes.OutcomePaidOtherChannel)), ("sprk_decidedon", decidedOn ?? ClosedAt),
            ("sprk_duedate", (due ?? new DateOnly(2026, 6, 1)).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc)),
            ("sprk_graceperiodend", grace ? InMemoryEntityWorld.Day("2026-12-01") : null));

    private static Entity ChangedForAPerson(Entity record)
    {
        record["modifiedonbehalfby"] = new EntityReference("systemuser", OtherPerson);
        return record;
    }

    private List<(LogLevel Level, string Text)> Lines() => _log.Invocations.Select(i => ((LogLevel)i.Arguments[0], i.Arguments[2].ToString()!)).ToList();

    [Fact]
    public async Task AStatement_IsInForceFromItsRecord_AndEndsWhenTheRowHoldsTheAnswer()
    {
        var row = Row();
        Store(Record(Mistake(), createdOn: "2026-12-21"));

        var statement = (await Reader().ReadInForceAsync([Right], default)).Should().ContainSingle().Subject;
        statement.Should().Be(new IpClosedByMistake(Right, Mistake().RecordId, InMemoryEntityWorld.Day("2026-12-21"))
        {
            RenewalId = RenewalOf(Right),
            PeriodNumber = 4,
            RowCreatedOn = RowCreatedAt,
            MistakenOutcome = IpRenewalDecisionKey.OutcomePaidOtherChannel,
            MistakenDecidedOn = ClosedAt,
            DueDate = new(2026, 6, 1),
            LastPayableDate = new(2026, 12, 1),
            SkippedByReinstatement = false,
        });
        statement.Trusted.Should().BeTrue();

        Store(Record(TrueOutcome(toWrite: Answered)));
        (await ReadAsync()).InForce.Should().ContainSingle("the answer is recorded and the row is not written yet");

        row["sprk_decidedon"] = Answered;
        (await ReadAsync()).Should().BeEquivalentTo(new IpMistakeStatements([], []));

        row["sprk_decidedon"] = Answered.AddDays(3);
        row["sprk_outcome"] = new OptionSetValue((int)IpFactCodes.OutcomeNotPayable);
        (await ReadAsync()).InForce.Should().BeEmpty("a later write of the row does not bring it back");
    }

    /// <summary>A row that is deleted and created again has the same id: a statement is about the earlier one, also when the new one holds the same data.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AStatement_IsAboutTheRowItWasMadeOn_AndNotAboutOneCreatedAgain(bool hasDecidedOn)
    {
        DateTime? held = hasDecidedOn ? ClosedAt : null;
        var row = Row();
        row["sprk_decidedon"] = held;
        var earlier = Mistake() with { MistakenDecidedOn = held };
        Store(Record(earlier));
        var read = await ReadAsync();
        (read.InForce.Single().StatementId, read.OfEarlierRows.Count).Should().Be((earlier.RecordId, 0));

        row["createdon"] = RowCreatedAt.AddMilliseconds(400);
        (await ReadAsync()).InForce.Should().ContainSingle("a time is compared to the second");

        row["createdon"] = RowCreatedAt.AddSeconds(1);
        read = await ReadAsync();
        read.InForce.Should().BeEmpty();
        read.OfEarlierRows.Should().Equal(earlier.RecordId);

        var again = earlier with { RowCreatedOn = RowCreatedAt.AddSeconds(1) };
        Store(Record(again));
        read = await ReadAsync();
        read.InForce.Should().ContainSingle().Which.StatementId.Should().Be(again.RecordId).And.NotBe(earlier.RecordId);
        read.OfEarlierRows.Should().Equal(earlier.RecordId);

        _world.Remove("sprk_iprenewal", RenewalOf(Right));
        (await ReadAsync()).Should().BeEquivalentTo(new IpMistakeStatements([], []), "there is no row to tell it from");
    }

    /// <summary>The row holds another outcome or another decided-on than the statement names.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AStatement_IsInForceOnlyWhileTheRowHoldsTheOutcomeAndTheDecidedOnItNames(bool answered)
    {
        Store(Record(Mistake()));
        if (answered)
            Store(Record(TrueOutcome(toWrite: Answered)));
        (await ReadAsync()).InForce.Should().BeEmpty("there is no row");

        var row = Row(grace: false);
        var held = (await ReadAsync()).InForce.Should().ContainSingle().Subject;
        held.LastPayableDate.Should().Be(new DateOnly(2026, 6, 1), "without a grace end the due date is the last day");

        void Holds(long? outcome, DateTime? decidedOn) =>
            (row["sprk_outcome"], row["sprk_decidedon"]) = (outcome is { } value ? new OptionSetValue((int)value) : null, decidedOn);
        foreach (var (outcome, decidedOn) in new (long?, DateTime?)[]
                 {
                     (null, null), (null, ClosedAt), (IpFactCodes.OutcomeOnHold, ClosedAt), (IpFactCodes.OutcomeNotPayable, ClosedAt),
                     (IpFactCodes.OutcomePaidOtherChannel, null), (IpFactCodes.OutcomePaidOtherChannel, ClosedAt.AddSeconds(1)),
                     (IpFactCodes.OutcomePaidOtherChannel, ClosedAt.AddSeconds(-1)),
                 })
        {
            Holds(outcome, decidedOn);
            (await ReadAsync()).Should().BeEquivalentTo(new IpMistakeStatements([], []), $"{outcome} at {decidedOn}");
        }

        Holds(IpFactCodes.OutcomePaidOtherChannel, ClosedAt.AddMilliseconds(300));
        (await ReadAsync()).InForce.Should().ContainSingle("a time is compared to the second");
    }

    [Fact]
    public async Task AStatementAboutARowWithoutADecidedOn_IsInForceWhileTheRowHasNone()
    {
        var row = Row();
        row["sprk_decidedon"] = null;
        Store(Record(Mistake() with { MistakenDecidedOn = null }));
        (await ReadAsync()).InForce.Should().ContainSingle().Which.MistakenDecidedOn.Should().BeNull();

        row["sprk_decidedon"] = Answered;
        (await ReadAsync()).InForce.Should().BeEmpty();
    }

    /// <summary>A changed record cannot take its statement away: what it names is not used.</summary>
    [Fact]
    public async Task AStatementThatIsNotTrusted_StaysUntilTheRowWasWrittenWithATrustedAnswer()
    {
        var row = Row(decidedOn: ClosedAt.AddMinutes(5));
        ChangedForAPerson(Store(Record(Mistake())));
        Store(Record(TrueOutcome(toWrite: Answered)));

        var statement = (await ReadAsync()).InForce.Should().ContainSingle().Subject;
        (statement.Trusted, statement.MistakenOutcome, statement.MistakenDecidedOn).Should().Be((false, null, null));

        row["sprk_decidedon"] = Answered;
        (await ReadAsync()).InForce.Should().BeEmpty();
    }

    /// <summary>The record of the answer is older or newer than the row's decided-on: only what it states for the row counts.</summary>
    [Theory]
    [InlineData("2026-01-01")]
    [InlineData("2027-06-01")]
    public async Task WhenTheAnswerWasRecorded_IsNeverUsed(string createdOn)
    {
        var row = Row();
        Store(Record(Mistake()));
        Store(Record(TrueOutcome(toWrite: Answered), createdOn: createdOn));
        (await ReadAsync()).InForce.Should().ContainSingle();

        row["sprk_decidedon"] = Answered;
        (await ReadAsync()).InForce.Should().BeEmpty();
    }

    [Fact]
    public async Task AnAnswerToAnotherStatement_OrAboutAnotherPeriod_EndsNothing()
    {
        Row(decidedOn: Answered);
        Row(period: 5, decidedOn: Answered);
        ChangedForAPerson(Store(Record(Mistake())));
        Store(Record(TrueOutcome(Mistake(decidedOn: ClosedAt.AddSeconds(3)), toWrite: Answered)));
        Store(Record(TrueOutcome(toWrite: Answered) with { RenewalId = RenewalOf(Right, 5), PeriodNumber = 5 }));

        (await ReadAsync()).InForce.Should().ContainSingle("only an answer to it ends a statement that is not trusted");
    }

    [Theory]
    [InlineData("changed for a person", IpPeriodCloseRecords.ChangedCode, true)]
    [InlineData("with another decision's code", IpPeriodCloseRecords.OtherActionCode, true)]
    [InlineData("with facts that cannot be read", IpPeriodCloseRecords.UnreadableFactsCode, false)]
    [InlineData("without when the row was created", IpPeriodCloseRecords.UnreadableFactsCode, false)]
    public async Task AStatementThatIsNotTrusted_IsReturnedAsSuch(string how, string code, bool readable)
    {
        Row();
        var record = Store(Record(Mistake()));
        switch (how)
        {
            case "changed for a person": ChangedForAPerson(record); break;
            case "with another decision's code": record["sprk_actioncode"] = "ip-renewal-pay"; break;
            case "without when the row was created":
                record["sprk_factsnapshot"] = System.Text.Json.JsonSerializer.Serialize(
                    new { facts = Mistake().ToFactValues().Where(f => f.Key != "rowCreatedOn").ToDictionary(f => f.Key, f => f.Value) });
                break;
            default: record["sprk_factsnapshot"] = "{\"facts\":{\"mistakenOutcome\":7}}"; break;
        }

        var statement = (await ReadAsync()).InForce.Should().ContainSingle().Subject;

        (statement.StatementId, statement.Trusted, statement.NotTrustedCode).Should().Be((Mistake().RecordId, false, code));
        (statement.RowCreatedOn, statement.MistakenOutcome).Should().Be((null, null), "what it names is not used");
        (statement.RenewalId, statement.PeriodNumber, statement.DueDate).Should().Be(
            readable ? (RenewalOf(Right), 4, new DateOnly(2026, 6, 1)) : ((Guid?)null, (int?)null, (DateOnly?)null));
        Lines().Should().ContainSingle().Which.Should().Match<(LogLevel Level, string Text)>(l => l.Level == LogLevel.Warning && l.Text.Contains(code));
    }

    /// <summary>The facts were changed so that they name another period of the same right.</summary>
    [Fact]
    public async Task AStatementWhoseFactsNameAnotherPeriod_IsShownOnNone()
    {
        Row();
        Row(period: 5);
        var record = Store(Record(Mistake()));
        var other = Mistake() with { RenewalId = RenewalOf(Right, 5), PeriodNumber = 5 };
        record["sprk_factsnapshot"] = System.Text.Json.JsonSerializer.Serialize(new { facts = other.ToFactValues().ToDictionary(f => f.Key, f => f.Value) });
        IpPeriodCloseRecords.StatedFactsOf(record).Should().Be(other, "the changed facts can be read");

        var statement = (await ReadAsync()).InForce.Should().ContainSingle().Subject;

        (statement.StatementId, statement.NotTrustedCode).Should().Be((Mistake().RecordId, IpPeriodCloseRecords.OtherIdCode));
        (statement.RenewalId, statement.PeriodNumber, statement.DueDate).Should().Be(((Guid?)null, (int?)null, (DateOnly?)null));
    }

    [Fact]
    public async Task AnAnswerThatIsNotTrusted_EndsNothing()
    {
        Row(decidedOn: Answered);
        var statement = ChangedForAPerson(Store(Record(Mistake())));
        var answer = ChangedForAPerson(Store(Record(TrueOutcome(toWrite: Answered))));

        (await ReadAsync()).InForce.Should().ContainSingle();
        Lines().Should().HaveCount(2).And.ContainSingle(l => l.Text.Contains(statement.Id.ToString())).And.ContainSingle(l => l.Text.Contains(answer.Id.ToString()))
            .Which.Text.Should().Contain(answer.Id.ToString()).And.Contain(IpPeriodCloseRecords.ChangedCode);

        answer.Attributes.Remove("modifiedonbehalfby");
        (await ReadAsync()).InForce.Should().BeEmpty("the same answer, trusted, ends it");
    }

    [Fact]
    public async Task TwoAnswersThatTheRowWasWrittenWith_AndThatDoNotAgree_AreAClash()
    {
        var row = Row(decidedOn: Answered);
        Store(Record(Mistake()));
        var paid = Store(Record(TrueOutcome(toWrite: Answered)));
        var abandoned = Store(Record(TrueOutcome(person: OtherPerson, outcome: IpRenewalDecisionKey.OutcomeAbandoned, toWrite: Answered)));

        var read = await ReadAsync();
        read.InForce.Should().BeEmpty("the row was written with an answer");
        var clash = read.Clashes.Should().ContainSingle().Subject;
        (clash.RightId, clash.RenewalId, clash.StatementId).Should().Be((Right, RenewalOf(Right), Mistake().RecordId));
        clash.AnswerIds.Should().BeEquivalentTo([paid.Id, abandoned.Id]);

        row["sprk_decidedon"] = Answered.AddSeconds(1);
        (await ReadAsync()).Clashes.Should().BeEmpty("the row holds neither of them now");

        row["sprk_decidedon"] = Answered;
        ChangedForAPerson(abandoned);
        (await ReadAsync()).Clashes.Should().BeEmpty("an answer that is not trusted says nothing");
    }

    /// <summary>The row created again holds, by chance, the very second that both answers to the earlier row's statement wrote.</summary>
    [Fact]
    public async Task AnswersToAStatementOfAnEarlierRow_AreNoClashOfTheRowThatIsThereNow()
    {
        var row = Row(decidedOn: Answered);
        Store(Record(Mistake()));
        Store(Record(TrueOutcome(toWrite: Answered)));
        Store(Record(TrueOutcome(person: OtherPerson, outcome: IpRenewalDecisionKey.OutcomeAbandoned, toWrite: Answered)));
        (await ReadAsync()).Clashes.Should().ContainSingle("on the row that the statement is about, they are one");

        row["createdon"] = RowCreatedAt.AddSeconds(1);
        var read = await ReadAsync();

        read.Clashes.Should().BeEmpty();
        read.OfEarlierRows.Should().Equal(Mistake().RecordId);
    }

    [Fact]
    public async Task TwoAnswersThatAgree_OrOfWhichTheRowHoldsOne_AreNoClash()
    {
        Row(decidedOn: Answered.AddSeconds(1));
        Store(Record(Mistake()));
        Store(Record(TrueOutcome(outcome: IpRenewalDecisionKey.OutcomeNotPayable, toWrite: Answered)));
        Store(Record(TrueOutcome(toWrite: Answered.AddSeconds(1))));
        Store(Record(TrueOutcome(person: OtherPerson, reference: "RCPT-2", toWrite: Answered.AddSeconds(1))));

        (await ReadAsync()).Should().BeEquivalentTo(new IpMistakeStatements([], []));
    }

    [Fact]
    public async Task ManyRights_AreReadInOnePass_EachWithItsOwnStatements_PastDueOnesAndSkippedOnesIncluded()
    {
        Row(due: new DateOnly(2020, 6, 1));
        Row(OtherRight, 3);
        Row(OtherRight, 7);
        Store(Record(Mistake(), createdOn: "2026-12-23"));
        Store(Record(Mistake(OtherRight, 3), createdOn: "2026-12-21"));
        Store(Record(Mistake(OtherRight, 7), createdOn: "2026-12-22"));
        Store(IpReinstatementSamples.Record(IpReinstatementSamples.Facts(OtherRight, 3)));

        var read = await ReadAsync(Right, OtherRight, Right, Guid.NewGuid());

        read.InForce.Select(s => (s.RightId, s.PeriodNumber, s.SkippedByReinstatement)).Should().Equal(
            (OtherRight, 3, true), (OtherRight, 7, false), (Right, 4, false));
        read.InForce[^1].DueDate.Should().Be(new DateOnly(2020, 6, 1));
        _world.Queried.Should().Equal("sprk_decisionrecord", "sprk_iprenewal", "sprk_decisionrecord");
    }

    [Fact]
    public async Task ARightWithoutAStatement_TakesOneQuery_AndNoRightTakesNone()
    {
        Row();
        Store(Record(Close(toWrite: ClosedAt)));
        Store(IpReinstatementSamples.Record(IpReinstatementSamples.Facts(Right, 4)));
        (await ReadAsync()).Should().BeEquivalentTo(new IpMistakeStatements([], []));
        _world.Queried.Should().Equal("sprk_decisionrecord");

        (await Reader().ReadInForceAsync([], default)).Should().BeEmpty();
        _world.Queried.Should().HaveCount(1);
        Lines().Should().BeEmpty();
    }

    [Fact]
    public async Task AClosedRightsStatement_IsReturned()
    {
        _world.Add("sprk_ipright", Right, ("statecode", new OptionSetValue(0)), ("sprk_statuslifecycle", new OptionSetValue((int)IpStatusRules.ClosedLifecycle)));
        Row();
        Store(Record(Mistake()));

        (await ReadAsync()).InForce.Should().ContainSingle();
        _world.Queried.Should().NotContain("sprk_ipright", "the right's state is no part of the answer");
    }

    [Fact]
    public async Task AReinstatementThatIsNotTrusted_SkipsNothing()
    {
        Row();
        Store(Record(Mistake()));
        IpReinstatementSamples.ChangedForAPerson(Store(IpReinstatementSamples.Record(IpReinstatementSamples.Facts(Right, 4))));

        (await ReadAsync()).InForce.Should().ContainSingle().Which.SkippedByReinstatement.Should().BeFalse();
    }

    public static TheoryData<string, string> CannotTell => new()
    {
        { "the writer is not known", IpClosedByMistakeReader.WriterUnknownCode },
        { "the records fail", IpClosedByMistakeReader.QueryFailedCode },
        { "the records are not answered", IpClosedByMistakeReader.QueryFailedCode },
        { "the records fill a page", IpClosedByMistakeReader.PageFullCode },
        { "the rows fail", IpClosedByMistakeReader.RowsNotReadCode },
        { "the rows fill a page", IpClosedByMistakeReader.RowsNotReadCode },
        { "a statement cannot be checked", ApplicationDecisionRecord.NoBffIdentityCode },
        { "an answer cannot be checked", ApplicationDecisionRecord.NoBffIdentityCode },
        { "the reinstatement fails", IpClosedByMistakeReader.ReinstatementUnavailableCode },
    };

    [Theory]
    [MemberData(nameof(CannotTell))]
    public async Task WhenItCannotTell_ItThrows_WithOneErrorAndItsCode(string how, string code)
    {
        Row();
        var statement = Store(Record(Mistake()));
        var answer = Store(Record(TrueOutcome(toWrite: Answered)));
        var stranger = new EntityReference("systemuser", OtherPerson);
        void Table(string table, Func<int, EntityCollection?> answers)
        {
            var asked = 0;
            _world.Entities.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == table), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => answers(asked++)!);
        }

        switch (how)
        {
            case "the writer is not known": _writer = _ => throw new TimeoutException("the fault's own text"); break;
            case "the records fail": Table("sprk_decisionrecord", _ => throw new TimeoutException("the fault's own text")); break;
            case "the records are not answered": Table("sprk_decisionrecord", _ => null); break;
            case "the records fill a page": Table("sprk_decisionrecord", _ => new EntityCollection { MoreRecords = true }); break;
            case "the rows fail": Table("sprk_iprenewal", _ => throw new TimeoutException("the fault's own text")); break;
            case "the rows fill a page": Table("sprk_iprenewal", _ => new EntityCollection { MoreRecords = true }); break;
            case "a statement cannot be checked": statement["modifiedby"] = stranger; break;
            case "an answer cannot be checked": answer["modifiedby"] = stranger; break;
            default:
                Table("sprk_decisionrecord", n => n == 0 ? new EntityCollection([statement, answer]) : throw new TimeoutException("the fault's own text"));
                break;
        }

        var thrown = (await FluentActions.Awaiting(() => Reader().ReadInForceAsync([Right], default)).Should().ThrowAsync<InvalidOperationException>()).Which;

        thrown.ToString().Should().Contain(code).And.NotContain("the fault's own text");
        Lines().Where(l => l.Level == LogLevel.Error).Should().ContainSingle().Which.Text.Should().Contain(code).And.NotContain("the fault's own text");
    }

    [Fact]
    public async Task TheCallersOwnCancellation_IsNotAFault()
    {
        using var stop = new CancellationTokenSource();
        _world.Entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Returns((QueryExpression _, CancellationToken ct) =>
            {
                stop.Cancel();
                return Task.FromCanceled<EntityCollection>(ct);
            });

        await FluentActions.Awaiting(() => Reader().ReadInForceAsync([Right], stop.Token)).Should().ThrowAsync<OperationCanceledException>();
        Lines().Should().BeEmpty();
    }
}
