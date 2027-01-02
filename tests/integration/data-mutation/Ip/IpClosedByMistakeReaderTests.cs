using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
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

    /// <summary>How the statement of <see cref="Mistake"/> ended with the true outcome recorded at <paramref name="answer"/>.</summary>
    private static IpSettledMistake SettledBy(Entity answer, string outcome = IpRenewalDecisionKey.OutcomePaid) =>
        new(Right, Mistake().RecordId, RenewalOf(Right), null, 4)
        {
            MistakenOutcome = IpRenewalDecisionKey.OutcomePaidOtherChannel,
            TrueOutcome = outcome,
            AnswerId = answer.Id,
            SettledOn = Answered,
        };

    /// <summary>Only that: nothing in force, no clash, nothing of an earlier row and nothing apart.</summary>
    private static void OnlySettled(IpMistakeStatements read, params IpSettledMistake[] settled)
    {
        read.Settled.Should().Equal(settled);
        (read.InForce.Count, read.Clashes.Count, read.OfEarlierRows.Count, read.SettledNotTrusted.Count).Should().Be((0, 0, 0, 0));
    }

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

        var answer = Store(Record(TrueOutcome(toWrite: Answered)));
        var read = await ReadAsync();
        read.InForce.Should().ContainSingle("the answer is recorded and the row is not written yet");
        (read.Settled.Count, read.SettledNotTrusted.Count).Should().Be((0, 0));

        row["sprk_decidedon"] = Answered;
        OnlySettled(await ReadAsync(), SettledBy(answer));

        row["sprk_decidedon"] = Answered.AddDays(3);
        row["sprk_outcome"] = new OptionSetValue((int)IpFactCodes.OutcomeNotPayable);
        OnlySettled(await ReadAsync(), SettledBy(answer));
    }

    /// <summary>A person's change of the decision is no statement and no answer, whatever became of its record: the answer is the one without it.</summary>
    [Theory]
    [InlineData("as written")]
    [InlineData("changed for a person")]
    [InlineData("created for a person")]
    [InlineData("with facts that cannot be read")]
    [InlineData("without facts")]
    public async Task ARecordOfAChangedDecision_ChangesNothingHere(string how)
    {
        Row();
        void AChange()
        {
            var record = Record(Change(toWrite: ClosedAt));
            switch (how)
            {
                case "changed for a person": ChangedForAPerson(record); break;
                case "created for a person": record["createdonbehalfby"] = new EntityReference("systemuser", OtherPerson); break;
                case "with facts that cannot be read": record["sprk_factsnapshot"] = "{\"facts\":{\"changedDecision\":7}}"; break;
                case "without facts": record["sprk_factsnapshot"] = null; break;
            }

            Store(record);
        }

        AChange();
        (await ReadAsync()).Should().BeEquivalentTo(new IpMistakeStatements([], []));
        (await Reader().RightsWithRecordsAsync(10, default)).Rights.Should().BeEmpty();

        Store(Record(Mistake()));
        (await ReadAsync()).InForce.Should().ContainSingle().Which.StatementId.Should().Be(Mistake().RecordId);
        Lines().Should().BeEmpty();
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
        Store(Record(TrueOutcome(earlier, toWrite: ClosedAt)));
        row["sprk_decidedon"] = ClosedAt;
        read = await ReadAsync();
        (read.OfEarlierRows.Count, read.Settled.Count, read.SettledNotTrusted.Count).Should().Be((1, 0, 0), "an answer to it does not settle this row");
        row["sprk_decidedon"] = held;

        var again = earlier with { RowCreatedOn = RowCreatedAt.AddSeconds(1) };
        Store(Record(again));
        read = await ReadAsync();
        read.InForce.Should().ContainSingle().Which.StatementId.Should().Be(again.RecordId).And.NotBe(earlier.RecordId);
        read.OfEarlierRows.Should().Equal(earlier.RecordId);

        _world.Remove("sprk_iprenewal", RenewalOf(Right));
        (await ReadAsync()).Should().BeEquivalentTo(new IpMistakeStatements([], []), "there is no row to tell it from");
    }

    /// <summary>A statement that is not trusted, whose facts still give its record's own id: they say which row it is about. It is not in force on a row that
    /// was created again, open or closed, and stays in force on its own.</summary>
    [Theory]
    [InlineData("changed for a person", IpPeriodCloseRecords.ChangedCode)]
    [InlineData("with another decision's code", IpPeriodCloseRecords.OtherActionCode)]
    public async Task AStatementThatIsNotTrusted_IsAboutTheRowThatItsOwnIdNames(string how, string code)
    {
        var row = Row();
        var record = Store(Record(Mistake()));
        if (how == "changed for a person")
            ChangedForAPerson(record);
        else
            record["sprk_actioncode"] = "ip-renewal-pay";
        var read = await ReadAsync();
        (read.InForce.Single().NotTrustedCode, read.OfEarlierRows.Count).Should().Be((code, 0));

        row["createdon"] = RowCreatedAt.AddSeconds(1);
        read = await ReadAsync();
        read.InForce.Should().BeEmpty();
        read.OfEarlierRows.Should().Equal(record.Id);

        row["sprk_outcome"] = null;
        row["sprk_decidedon"] = null;
        (await ReadAsync()).InForce.Should().BeEmpty();
        Lines().Should().OnlyContain(l => l.Level == LogLevel.Warning && l.Text.Contains(code), "it is still reported in the log");
    }

    /// <summary>Its facts do not give its own id, so they say nothing of the row it is about: it stays in force, with its code.</summary>
    [Theory]
    [InlineData("that cannot be read", IpPeriodCloseRecords.UnreadableFactsCode)]
    [InlineData("that name another creation of the row", IpPeriodCloseRecords.OtherIdCode)]
    public async Task AStatementWithFactsThatDoNotGiveItsOwnId_StaysInForce_OnARowCreatedAgainToo(string facts, string code)
    {
        var row = Row();
        var record = Store(Record(Mistake()));
        record["sprk_factsnapshot"] = facts == "that cannot be read"
            ? "{\"facts\":{\"mistakenOutcome\":7}}"
            : System.Text.Json.JsonSerializer.Serialize(
                new { facts = (Mistake() with { RowCreatedOn = RowCreatedAt.AddSeconds(-5) }).ToFactValues().ToDictionary(f => f.Key, f => f.Value) });

        foreach (var created in new[] { RowCreatedAt, RowCreatedAt.AddSeconds(1) })
        {
            row["createdon"] = created;
            var read = await ReadAsync();
            var statement = read.InForce.Should().ContainSingle().Subject;
            (statement.StatementId, statement.NotTrustedCode, read.OfEarlierRows.Count).Should().Be((record.Id, code, 0));
        }
    }

    /// <summary>The row holds another outcome or another decided-on than the statement names, and no answer explains it: it was changed directly, or an answer was
    /// recorded and never written on it. The statement is listed as ended, with a code and without a moment.</summary>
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
            _log.Invocations.Clear();
            var read = await ReadAsync();
            (read.InForce.Count, read.Settled.Count, read.Clashes.Count, read.OfEarlierRows.Count).Should().Be((0, 0, 0, 0), $"{outcome} at {decidedOn}");
            read.SettledNotTrusted.Should().Equal(new IpSettledMistake(Right, Mistake().RecordId, RenewalOf(Right), null, 4)
            {
                MistakenOutcome = IpRenewalDecisionKey.OutcomePaidOtherChannel,
                NotTrustedCode = IpClosedByMistakeReader.EndedWithoutAnswerCode,
            });
            Lines().Should().ContainSingle(l => l.Level == LogLevel.Warning).Which.Text.Should().Contain(IpClosedByMistakeReader.EndedWithoutAnswerCode);
        }

        Holds(IpFactCodes.OutcomePaidOtherChannel, ClosedAt.AddMilliseconds(300));
        var again = await ReadAsync();
        again.InForce.Should().ContainSingle("a time is compared to the second");
        again.SettledNotTrusted.Should().BeEmpty();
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

    /// <summary>What an administrator's true outcome leaves behind: the statement's record stays as it is, so the period is settled, and the statement is listed
    /// apart, with the period and the outcome from the trusted answer and nothing from the damaged record.</summary>
    [Theory]
    [InlineData(false, IpPeriodCloseRecords.ChangedCode)]
    [InlineData(true, IpPeriodCloseRecords.UnreadableFactsCode)]
    public async Task AStatementThatIsNotTrusted_AndSettledByAnAdministrator_IsListedApartWithItsCode(bool unreadable, string code)
    {
        Row(decidedOn: Answered);
        var statement = ChangedForAPerson(Store(Record(Mistake())));
        if (unreadable)
        {
            statement.Attributes.Remove("modifiedonbehalfby");
            statement["sprk_factsnapshot"] = "{\"facts\":{\"mistakenOutcome\":7}}";
        }

        var answer = Store(Record(TrueOutcome(outcome: IpRenewalDecisionKey.OutcomeAbandoned, toWrite: Answered) with { StatementNotTrustedCode = code }));

        var read = await ReadAsync();

        (read.InForce.Count, read.Clashes.Count, read.Settled.Count).Should().Be((0, 0, 0));
        read.SettledNotTrusted.Should().ContainSingle().Which.Should().Be(SettledBy(answer, IpRenewalDecisionKey.OutcomeAbandoned) with
        {
            MistakenOutcome = null,
            NotTrustedCode = code,
            NotTrustedId = statement.Id,
        });
    }

    /// <summary>A row that was corrected more than once: its settlements come in the order in which their answers wrote the row, whatever the query's order is and
    /// whenever the records were made.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheSettlementsOfARow_ComeInTheOrderInWhichTheyWroteTheRow(bool laterOnesFirst)
    {
        var first = Mistake();
        var firstAnswer = TrueOutcome(first, outcome: IpRenewalDecisionKey.OutcomeNotPayable, toWrite: Answered);
        var second = first with { MistakenOutcome = IpRenewalDecisionKey.OutcomeNotPayable, MistakenDecidedOn = Answered };
        var secondAnswer = TrueOutcome(second, outcome: IpRenewalDecisionKey.OutcomePaidOtherChannel, toWrite: Answered.AddDays(1));
        var third = first with { MistakenDecidedOn = Answered.AddDays(1) };
        var thirdAnswer = TrueOutcome(third, outcome: IpRenewalDecisionKey.OutcomePaid, toWrite: Answered.AddDays(2));
        Row(decidedOn: Answered.AddDays(2));
        IpPeriodRecordFacts[] facts = [first, firstAnswer, second, secondAnswer, third, thirdAnswer];
        var day = 0;
        foreach (var each in laterOnesFirst ? facts.Reverse() : facts)
            Store(Record(each, createdOn: $"2026-12-{10 + day++}"));

        var read = await ReadAsync();

        read.Settled.Select(s => (s.StatementId, s.AnswerId, s.SettledOn)).Should().Equal(
            (first.RecordId, firstAnswer.RecordId, Answered),
            (second.RecordId, secondAnswer.RecordId, Answered.AddDays(1)),
            (third.RecordId, thirdAnswer.RecordId, Answered.AddDays(2)));
        (read.InForce.Count, read.Clashes.Count, read.SettledNotTrusted.Count).Should().Be((0, 0, 0));
    }

    /// <summary>Nothing says when it ended, or with what: it is listed with a code and without a moment, after those that have one, and never left out.</summary>
    [Fact]
    public async Task AStatementWhoseAnswerCannotBeRead_IsListedApart_WithoutAMoment()
    {
        var row = Row(decidedOn: Answered);
        var first = Mistake();
        Store(Record(first));
        Store(Record(TrueOutcome(first, outcome: IpRenewalDecisionKey.OutcomeNotPayable, toWrite: Answered)))["sprk_factsnapshot"] = "{\"facts\":{\"decidedOnToWrite\":7}}";
        var second = first with { MistakenOutcome = IpRenewalDecisionKey.OutcomeNotPayable, MistakenDecidedOn = Answered };
        ChangedForAPerson(Store(Record(second)));
        var answer = TrueOutcome(second, outcome: IpRenewalDecisionKey.OutcomePaid, toWrite: Answered.AddDays(1)) with { StatementNotTrustedCode = IpPeriodCloseRecords.ChangedCode };
        Store(Record(answer));
        row["sprk_decidedon"] = Answered.AddDays(1);

        var read = await ReadAsync();

        (read.InForce.Count, read.Settled.Count).Should().Be((0, 0));
        read.SettledNotTrusted.Select(s => (s.StatementId, s.AnswerId, s.SettledOn, s.NotTrustedCode)).Should().Equal(
            (second.RecordId, answer.RecordId, Answered.AddDays(1), IpPeriodCloseRecords.ChangedCode),
            (first.RecordId, null, null, IpClosedByMistakeReader.AnswerNotReadCode));
        Lines().Should().ContainSingle(l => l.Level == LogLevel.Warning && l.Text.Contains(IpClosedByMistakeReader.AnswerNotReadCode));
    }

    /// <summary>The row no longer holds the mistake, and the record of its true outcome was changed since.</summary>
    [Fact]
    public async Task ATrueOutcomeThatIsNotTrusted_SettlesNothing_AndItsStatementIsListedApart()
    {
        var row = Row(decidedOn: Answered);
        Store(Record(Mistake()));
        var answer = ChangedForAPerson(Store(Record(TrueOutcome(toWrite: Answered))));

        var read = await ReadAsync();

        (read.InForce.Count, read.Settled.Count).Should().Be((0, 0));
        read.SettledNotTrusted.Should().ContainSingle().Which.Should().Be(SettledBy(answer) with
        {
            TrueOutcome = null,
            AnswerId = null,
            SettledOn = null,
            NotTrustedCode = IpPeriodCloseRecords.ChangedCode,
            NotTrustedId = answer.Id,
        });

        row["sprk_decidedon"] = ClosedAt;
        read = await ReadAsync();
        (read.InForce.Count, read.SettledNotTrusted.Count).Should().Be((1, 0), "while the row holds the mistake, the statement is in force");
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

        (read.Settled.Count, read.SettledNotTrusted.Count).Should().Be((0, 0), "a clash stays a clash");

        row["sprk_decidedon"] = Answered.AddSeconds(1);
        OnlySettled(await ReadAsync(), SettledBy(paid) with { TrueOutcome = null, AnswerId = null }); // The row holds neither of them now: nothing tells which.

        row["sprk_decidedon"] = Answered;
        ChangedForAPerson(abandoned);
        OnlySettled(await ReadAsync(), SettledBy(paid)); // An answer that is not trusted says nothing.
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
    public async Task TwoAnswersThatAgree_OrOfWhichTheRowHoldsOne_AreNoClash_AndSettleWithTheOneItHolds()
    {
        var row = Row(decidedOn: Answered.AddSeconds(1));
        Store(Record(Mistake()));
        var notPayable = Store(Record(TrueOutcome(outcome: IpRenewalDecisionKey.OutcomeNotPayable, toWrite: Answered)));
        var paid = Store(Record(TrueOutcome(toWrite: Answered.AddSeconds(1))));
        var same = Store(Record(TrueOutcome(person: OtherPerson, reference: "RCPT-2", toWrite: Answered.AddSeconds(1))));

        OnlySettled(await ReadAsync(), SettledBy(paid.Id.CompareTo(same.Id) < 0 ? paid : same) with { SettledOn = Answered.AddSeconds(1) });

        row["sprk_decidedon"] = Answered;
        OnlySettled(await ReadAsync(), SettledBy(notPayable, IpRenewalDecisionKey.OutcomeNotPayable)); // The others were recorded and never written.
    }

    [Fact]
    public async Task ManyRights_AreReadInOnePass_EachWithItsOwnStatements_PastDueOnesAndSkippedOnesIncluded()
    {
        Row(due: new DateOnly(2020, 6, 1));
        Row(OtherRight, 3);
        Row(OtherRight, 7);
        Row(OtherRight, 9, decidedOn: Answered);
        Store(Record(Mistake(OtherRight, 9), createdOn: "2026-12-20"));
        Store(Record(TrueOutcome(Mistake(OtherRight, 9), toWrite: Answered), createdOn: "2026-12-24"));
        Store(Record(Mistake(), createdOn: "2026-12-23"));
        Store(Record(Mistake(OtherRight, 3), createdOn: "2026-12-21"));
        Store(Record(Mistake(OtherRight, 7), createdOn: "2026-12-22"));
        Store(IpReinstatementSamples.Record(IpReinstatementSamples.Facts(OtherRight, 3)));

        var read = await ReadAsync(Right, OtherRight, Right, Guid.NewGuid());

        read.InForce.Select(s => (s.RightId, s.PeriodNumber, s.SkippedByReinstatement)).Should().Equal(
            (OtherRight, 3, true), (OtherRight, 7, false), (Right, 4, false));
        read.InForce[^1].DueDate.Should().Be(new DateOnly(2020, 6, 1));
        read.Settled.Select(s => (s.RightId, s.PeriodNumber)).Should().Equal((OtherRight, 9));
        // The records, the rows, the records at the rows' own ids (period 9 was written since) and the reinstatements: one query each.
        _world.Queried.Should().Equal("sprk_decisionrecord", "sprk_iprenewal", "sprk_decisionrecord", "sprk_decisionrecord");
    }

    /// <summary>No closed row costs a query of its own.</summary>
    [Fact]
    public async Task ARightWithoutAStatement_TakesThreeQueries_AndTwoWithoutAClosedRow_AndNoRightTakesNone()
    {
        var rows = new[] { Row(), Row(period: 5), Row(period: 6) };
        Store(Record(Close(toWrite: ClosedAt)));
        Store(IpReinstatementSamples.Record(IpReinstatementSamples.Facts(Right, 4)));
        (await ReadAsync()).Should().BeEquivalentTo(new IpMistakeStatements([], []));
        _world.Queried.Should().Equal("sprk_decisionrecord", "sprk_iprenewal", "sprk_decisionrecord");

        _world.Queried.Clear();
        foreach (var row in rows)
            row["sprk_outcome"] = null;
        (await ReadAsync()).Should().BeEquivalentTo(new IpMistakeStatements([], []));
        _world.Queried.Should().Equal("sprk_decisionrecord", "sprk_iprenewal");

        _world.Queried.Clear();
        (await Reader().ReadInForceAsync([], default)).Should().BeEmpty();
        _world.Queried.Should().BeEmpty();
        Lines().Should().BeEmpty();
    }

    /// <summary>The record at the id computed from a closed row is the statement about that row, whoever wrote it, whatever right it names and whatever it says it
    /// is. Not trusted, it is in force on its own row, also when the right it names is read with it.</summary>
    [Theory]
    [InlineData("written by another identity", IpPeriodCloseRecords.NotTheWriterCode)]
    [InlineData("written on behalf of somebody", IpPeriodCloseRecords.OnBehalfCode)]
    [InlineData("that names another right", IpPeriodCloseRecords.OtherRightCode)]
    [InlineData("that names no right", IpPeriodCloseRecords.OtherRightCode)]
    [InlineData("that is another decision", IpPeriodCloseRecords.OtherActionCode)]
    [InlineData("that says it is a true outcome", IpPeriodCloseRecords.UnreadableFactsCode)]
    public async Task ARecordAtTheIdOfAClosedRow_ThatIsNotTrusted_IsInForceOnThatRow(string how, string code)
    {
        Row();
        var record = Store(Record(Mistake()));
        switch (how)
        {
            case "written by another identity": record["createdby"] = new EntityReference("systemuser", OtherPerson); break;
            case "written on behalf of somebody": record["createdonbehalfby"] = new EntityReference("systemuser", OtherPerson); break;
            case "that names another right": record["sprk_regardingipright"] = new EntityReference("sprk_ipright", OtherRight); break;
            case "that names no right": record.Attributes.Remove("sprk_regardingipright"); break;
            case "that is another decision": (record["sprk_actioncode"], record["sprk_factsnapshot"]) = ("ip-renewal-pay", "{}"); break;
            default: (record["sprk_actioncode"], record["sprk_factsnapshot"]) = (TrueOutcome().ActionCode, "{\"facts\":{\"statementId\":7}}"); break;
        }

        foreach (var rights in new[] { new[] { Right }, [Right, OtherRight] })
        {
            var read = await ReadAsync(rights);

            var statement = read.InForce.Should().ContainSingle().Subject;
            (statement.RightId, statement.StatementId, statement.Trusted, statement.NotTrustedCode).Should().Be((Right, record.Id, false, code));
            IpClosedByMistakeRules.IsAbout(statement, IpRenewalDecisionWriter.RowOf(_world.Row("sprk_iprenewal", RenewalOf(Right)))).Should().BeTrue();
            (read.Settled.Count, read.SettledNotTrusted.Count, read.OfEarlierRows.Count, read.Clashes.Count).Should().Be((0, 0, 0, 0));
        }

        Lines().Should().OnlyContain(l => l.Level == LogLevel.Warning && l.Text.Contains(code));
    }

    public static TheoryData<string, string> OnlyFoundByItsTrueOutcome => new()
    {
        { "written by another identity", IpPeriodCloseRecords.NotTheWriterCode },
        { "written on behalf of somebody", IpPeriodCloseRecords.OnBehalfCode },
        { "that names another right", IpPeriodCloseRecords.OtherRightCode },
        { "that names no right", IpPeriodCloseRecords.OtherRightCode },
        { "that is another decision", IpPeriodCloseRecords.OtherActionCode },
    };

    private static void Damage(Entity record, string how)
    {
        switch (how)
        {
            case "written by another identity": record["createdby"] = new EntityReference("systemuser", OtherPerson); break;
            case "written on behalf of somebody": record["createdonbehalfby"] = new EntityReference("systemuser", OtherPerson); break;
            case "that names another right": record["sprk_regardingipright"] = new EntityReference("sprk_ipright", OtherRight); break;
            case "that names no right": record.Attributes.Remove("sprk_regardingipright"); break;
            case "that is another decision": (record["sprk_actioncode"], record["sprk_factsnapshot"]) = ("ip-renewal-pay", "{}"); break;
            default: throw new ArgumentOutOfRangeException(nameof(how), how, null);
        }
    }

    /// <summary>The row was written with the true outcome, so its data no longer give the statement's id. The trusted true outcome names the statement: it is listed
    /// as settled and not trusted, on the true outcome's right.</summary>
    [Theory]
    [MemberData(nameof(OnlyFoundByItsTrueOutcome))]
    public async Task ASettledStatement_ThatOnlyItsTrueOutcomeNames_IsListedApart(string how, string code)
    {
        var row = Row(decidedOn: Answered);
        var statement = Store(Record(Mistake()));
        Damage(statement, how);
        var answer = Store(Record(TrueOutcome(toWrite: Answered) with { StatementNotTrustedCode = code }));
        var expected = SettledBy(answer) with { MistakenOutcome = null, NotTrustedCode = code, NotTrustedId = statement.Id };

        foreach (var (rights, decidedOn) in new[] { (new[] { Right }, Answered), ([Right, OtherRight], Answered), ([Right], Answered.AddDays(2)) })
        {
            row["sprk_decidedon"] = decidedOn;
            var read = await ReadAsync(rights);

            read.SettledNotTrusted.Should().Equal(expected);
            (read.InForce.Count, read.Settled.Count, read.Clashes.Count, read.OfEarlierRows.Count).Should().Be((0, 0, 0, 0));
            RenewalMistakeStatements.IsAnswered(read.SettledNotTrusted[0]).Should().BeTrue("its true outcome counts for the engine");
        }

        row["sprk_decidedon"] = Answered.AddSeconds(-1);
        (await ReadAsync()).InForce.Should().ContainSingle("the row was not written with the true outcome").Which.NotTrustedCode.Should().Be(code);
        Lines().Should().OnlyContain(l => l.Level == LogLevel.Warning && l.Text.Contains(code));
    }

    /// <summary>The true outcomes lead to their statements in one query, whatever their number.</summary>
    [Fact]
    public async Task TheStatementsThatTrueOutcomesName_AreReadInOneQuery()
    {
        foreach (var period in new[] { 4, 5 })
        {
            Row(period: period, decidedOn: Answered);
            Damage(Store(Record(Mistake(period: period))), "written by another identity");
            Store(Record(TrueOutcome(Mistake(period: period), toWrite: Answered)));
        }

        (await ReadAsync()).SettledNotTrusted.Select(s => s.PeriodNumber).Should().BeEquivalentTo([4, 5]);
        _world.Queried.Should().Equal("sprk_decisionrecord", "sprk_iprenewal", "sprk_decisionrecord", "sprk_decisionrecord");
    }

    [Theory]
    [InlineData("the row was written with it")]
    [InlineData("the row holds the mistake")]
    [InlineData("there is no row")]
    public async Task ATrustedTrueOutcome_WhoseStatementIsNotThere_IsListedApart(string how)
    {
        if (how != "there is no row")
            Row(decidedOn: how == "the row holds the mistake" ? ClosedAt : Answered);
        var answer = Store(Record(TrueOutcome(toWrite: Answered)));
        var written = how == "the row was written with it";

        var read = await ReadAsync();

        read.SettledNotTrusted.Should().Equal(SettledBy(answer) with
        {
            MistakenOutcome = null,
            TrueOutcome = written ? IpRenewalDecisionKey.OutcomePaid : null,
            AnswerId = written ? answer.Id : null,
            SettledOn = written ? Answered : null,
            NotTrustedCode = IpClosedByMistakeReader.StatementNotFoundCode,
            NotTrustedId = Mistake().RecordId,
        });
        (read.InForce.Count, read.Settled.Count, read.Clashes.Count, read.OfEarlierRows.Count).Should().Be((0, 0, 0, 0));
        RenewalMistakeStatements.IsAnswered(read.SettledNotTrusted[0]).Should().Be(written);
        Lines().Should().ContainSingle().Which.Should().Match<(LogLevel Level, string Text)>(
            l => l.Level == LogLevel.Warning && l.Text.Contains(IpClosedByMistakeReader.StatementNotFoundCode) && l.Text.Contains(Mistake().RecordId.ToString()));
    }

    /// <summary>A true outcome that is not trusted settles nothing. It leads to its statement, which is then in force like any other one that is not trusted.</summary>
    [Fact]
    public async Task ATrueOutcomeThatIsNotTrusted_LeadsToItsStatement_AndToNothingElse()
    {
        Row(decidedOn: Answered);
        var statement = Store(Record(Mistake()));
        Damage(statement, "written by another identity");
        var answer = ChangedForAPerson(Store(Record(TrueOutcome(toWrite: Answered))));

        var read = await ReadAsync();
        var stated = read.InForce.Should().ContainSingle().Subject;
        (stated.StatementId, stated.RightId, stated.NotTrustedCode).Should().Be((statement.Id, Right, IpPeriodCloseRecords.NotTheWriterCode));
        (read.Settled.Count, read.SettledNotTrusted.Count, read.Clashes.Count, read.OfEarlierRows.Count).Should().Be((0, 0, 0, 0));

        // One that names another right than its facts leads nowhere.
        answer["sprk_regardingipright"] = new EntityReference("sprk_ipright", OtherRight);
        (await ReadAsync(OtherRight)).Should().BeEquivalentTo(new IpMistakeStatements([], []));

        answer["sprk_regardingipright"] = new EntityReference("sprk_ipright", Right);
        _world.Remove("sprk_decisionrecord", statement.Id);
        (await ReadAsync()).Should().BeEquivalentTo(new IpMistakeStatements([], []));
    }

    /// <summary>A trusted record of another kind is no statement, although a true outcome names it.</summary>
    [Fact]
    public async Task ATrueOutcomeThatNamesAnotherKindOfRecord_IsListedApart()
    {
        Row(decidedOn: Answered);
        var close = Store(Record(Close(toWrite: ClosedAt)));
        var answer = Store(Record(TrueOutcome(toWrite: Answered) with { StatementId = close.Id }));

        (await ReadAsync()).SettledNotTrusted.Should().Equal(SettledBy(answer) with
        {
            StatementId = close.Id,
            MistakenOutcome = null,
            NotTrustedCode = IpPeriodCloseRecords.OtherActionCode,
            NotTrustedId = close.Id,
        });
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
        { "the records at the rows' own ids fail", IpClosedByMistakeReader.QueryFailedCode },
        { "the records at the rows' own ids are not answered", IpClosedByMistakeReader.QueryFailedCode },
        { "the records at the rows' own ids fill a page", IpClosedByMistakeReader.PageFullCode },
        { "the statements that true outcomes name fail", IpClosedByMistakeReader.QueryFailedCode },
        { "the statements that true outcomes name are not answered", IpClosedByMistakeReader.QueryFailedCode },
        { "the statements that true outcomes name fill a page", IpClosedByMistakeReader.PageFullCode },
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
        void TheNamedStatements(Func<EntityCollection?> answers)
        {
            _world.Row("sprk_iprenewal", RenewalOf(Right))["sprk_decidedon"] = Answered;
            Table("sprk_decisionrecord", n => n switch { 0 => new EntityCollection([answer]), 1 => new EntityCollection(), _ => answers() });
        }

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
            case "the records at the rows' own ids fail":
                Table("sprk_decisionrecord", n => n == 0 ? new EntityCollection() : throw new TimeoutException("the fault's own text"));
                break;
            case "the records at the rows' own ids are not answered": Table("sprk_decisionrecord", n => n == 0 ? new EntityCollection() : null); break;
            case "the records at the rows' own ids fill a page":
                Table("sprk_decisionrecord", n => new EntityCollection { MoreRecords = n > 0 });
                break;
            case "the statements that true outcomes name fail": TheNamedStatements(() => throw new TimeoutException("the fault's own text")); break;
            case "the statements that true outcomes name are not answered": TheNamedStatements(() => null); break;
            case "the statements that true outcomes name fill a page": TheNamedStatements(() => new EntityCollection { MoreRecords = true }); break;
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
