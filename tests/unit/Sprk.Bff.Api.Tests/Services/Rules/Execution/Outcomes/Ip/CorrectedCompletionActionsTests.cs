using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Services.Rules.Store;
using Sprk.Bff.Api.Tests.Shared.Ip;
using Xunit;
using static Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalDecisionKey;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Ip;

/// <summary>
/// spaarke-rules-engine-r1 task 405ad (rule 21): whether a renewal period's completion Action was corrected. The settlements are given as IP's reader gives them;
/// the Action types come from the committed release.
/// </summary>
public class CorrectedCompletionActionsTests
{
    internal const int Period = 4;
    private const string Rule = "TEST-RENEWAL";
    private const int Version = 3;
    private const string Release = "release-1";
    private const string Paid = RenewalReleaseTestData.PaidAction;
    private const string NotPayable = RenewalReleaseTestData.NotPayableAction;

    private static readonly Guid Right = Guid.Parse("11111111-0000-0000-0000-000000000001");

    private readonly SettledMistakes _ip = new();
    private readonly Claims _claims = new();
    private Func<string, ReleaseContentRead> _release = _ => RenewalReleaseTestData.Holding(Rule, Version, RenewalReleaseTestData.CatalogWithNotPayable());

    private CorrectedCompletionActions Judge() => new(
        _ip.ReadAsync, (id, _) => Task.FromResult(_release(id)), _claims, NullLogger<CorrectedCompletionActions>.Instance);

    private static RecordedAction Action(string type, int period = Period, Guid? right = null) =>
        new(Guid.NewGuid(), right ?? Right, type, CompletionActionKey.For(right ?? Right, type, period), Rule, Version, Release);

    private async Task<ActionCorrection> OfAsync(RecordedAction action) => (await Judge().JudgeAsync([action], CancellationToken.None))[action.EventId];

    [Fact]
    public async Task OutcomeChanged_EarlierActionIsMarked_LaterOneIsNot()
    {
        _ip.Settle(Right, Period, OutcomePaid, OutcomeNotPayable);
        var (earlier, later) = (Action(Paid), Action(NotPayable));

        var answers = await Judge().JudgeAsync([earlier, later], CancellationToken.None);

        answers[earlier.EventId].Should().Be(new ActionCorrection(ActionCorrectionState.Corrected, Period, null, NotPayable));
        answers[later.EventId].Should().Be(new ActionCorrection(ActionCorrectionState.NotCorrected, Period));
        _ip.Reads.Should().Be(1, "one read answers for every Action asked about");
    }

    [Fact]
    public async Task PaidOtherChannelToPaid_IsNotMarked()
    {
        _ip.Settle(Right, Period, OutcomePaidOtherChannel, OutcomePaid);

        (await OfAsync(Action(Paid))).State.Should().Be(ActionCorrectionState.NotCorrected);
    }

    [Fact]
    public async Task StatementInForce_IsNotMarkedYet()
    {
        _ip.InForce.Add(new IpClosedByMistake(Right, Guid.NewGuid(), DateTime.UtcNow) { RenewalId = Row(Period), PeriodNumber = Period, MistakenOutcome = OutcomePaid });

        (await OfAsync(Action(Paid))).State.Should().Be(ActionCorrectionState.NotCorrected);
    }

    [Fact]
    public async Task NoSettlingRecord_IsNotMarked() =>
        (await OfAsync(Action(Paid))).Should().Be(new ActionCorrection(ActionCorrectionState.NotCorrected, Period));

    [Fact]
    public async Task ASettlementThatNamesAnotherOutcomeAsTheMistake_MarksNothing()
    {
        // The Action records Paid; the only settlement says that Abandoned was the mistake.
        _ip.Settle(Right, Period, OutcomeAbandoned, OutcomeNotPayable);

        (await OfAsync(Action(Paid))).State.Should().Be(ActionCorrectionState.NotCorrected);
    }

    [Theory]
    [InlineData("ip_record.changed")]
    [InlineData("a_code_this_build_does_not_know")]
    public async Task SettlingRecordNotTrusted_CannotTell(string code)
    {
        _ip.Settle(Right, Period, OutcomePaid, OutcomeNotPayable);
        _ip.NotTrusted.Add(new IpSettledMistake(Right, Guid.NewGuid(), Row(Period), null, Period) { NotTrustedCode = code });

        (await OfAsync(Action(Paid))).Should().Be(new ActionCorrection(ActionCorrectionState.CannotTell, Period, ActionCorrectionCodes.RecordNotTrusted));
    }

    [Fact]
    public async Task AnOlderTrustedSettlementAndAnswersThatDoNotAgree_CannotTell()
    {
        _ip.Settle(Right, Period, OutcomePaid, OutcomeNotPayable);
        _ip.Clashes.Add(new IpMistakeAnswerClash(Right, Row(Period), Guid.NewGuid(), [Guid.NewGuid(), Guid.NewGuid()]));

        (await OfAsync(Action(Paid))).Should().Be(new ActionCorrection(ActionCorrectionState.CannotTell, Period, ActionCorrectionCodes.AnswersDiffer));
    }

    [Fact]
    public async Task ASettlementThatDoesNotSayItsTrueOutcome_CannotTell()
    {
        _ip.Settle(Right, Period, OutcomePaid, null);

        (await OfAsync(Action(Paid))).State.Should().Be(ActionCorrectionState.CannotTell);
    }

    [Fact]
    public async Task TwoSettlementsOfOneMoment_CannotTell()
    {
        var on = new DateTime(2027, 3, 1, 9, 0, 0, DateTimeKind.Utc);
        _ip.Settle(Right, Period, OutcomePaid, OutcomeNotPayable, on);
        _ip.Settle(Right, Period, OutcomeNotPayable, OutcomePaid, on);

        (await OfAsync(Action(Paid))).Should().Be(new ActionCorrection(ActionCorrectionState.CannotTell, Period, ActionCorrectionCodes.OrderUnknown));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AStatementInForceThatIsNotTrusted_CannotTell_ForItsPeriodOrForEveryPeriodOfTheRight(bool namesItsPeriod)
    {
        _ip.InForce.Add(new IpClosedByMistake(Right, Guid.NewGuid(), null) { RenewalId = namesItsPeriod ? Row(Period) : null, NotTrustedCode = "ip_record.changed" });
        var otherRight = Guid.NewGuid();

        (await OfAsync(Action(Paid))).State.Should().Be(ActionCorrectionState.CannotTell);
        (await OfAsync(Action(Paid, Period + 1))).State.Should().Be(namesItsPeriod ? ActionCorrectionState.NotCorrected : ActionCorrectionState.CannotTell);
        (await OfAsync(Action(Paid, Period, otherRight))).State.Should().Be(ActionCorrectionState.NotCorrected, "another right's Action is not concerned");
    }

    [Theory(DisplayName = "405ad must-fire: IP is asked about a few rights at a time, so many rights are answered; a read that faults leaves only its own rights unread")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ManyRights_AreAskedAFewAtATime(bool oneFaults)
    {
        var rights = Enumerable.Range(1, 45).Select(n => Guid.Parse($"11111111-0000-0000-0000-0000000001{n:00}")).ToList();
        var actions = rights.Select(r => Action(Paid, right: r)).ToList();
        _ip.Settle(rights[44], Period, OutcomePaid, OutcomeNotPayable);
        _ip.Refuses = asked => asked.Count > CorrectedCompletionActions.RightsPerRead || (oneFaults && asked.Contains(rights[0]));

        var answers = await Judge().JudgeAsync(actions, CancellationToken.None);

        _ip.Reads.Should().Be(3);
        var unread = actions.Where(a => answers[a.EventId].State == ActionCorrectionState.NotRead).Select(a => a.RightId).ToList();
        unread.Should().Equal(oneFaults ? rights.Take(CorrectedCompletionActions.RightsPerRead) : []);
        answers[actions[44].EventId].Should().Be(new ActionCorrection(ActionCorrectionState.Corrected, Period, null, NotPayable));
    }

    [Fact(DisplayName = "405ad must-fire: over IP's own reader, rights whose renewal rows would not fit in one page together are answered; asked at once they are not")]
    public async Task RowsOfManyRights_FitInTheirPages()
    {
        var entities = new Mock<IGenericEntityService>(MockBehavior.Strict);
        entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>())).ReturnsAsync((QueryExpression query, CancellationToken _) =>
        {
            // Every right has a row for each of its periods: each id the query names is one, and a page holds 5,000.
            var rows = query.Criteria.Filters.SelectMany(f => f.Conditions).Where(c => c.AttributeName == IpRenewalPeriodWriter.IdColumn).Sum(c => c.Values.Count);
            return new EntityCollection { MoreRecords = query.EntityName == IpRenewalPeriodWriter.Table && rows > 5000 };
        });
        var reader = IpPeriodCloseSamples.MistakeReader(entities.Object);
        var rights = Enumerable.Range(0, 60).Select(_ => Guid.NewGuid()).ToList();
        var judge = new CorrectedCompletionActions(reader.ReadAsync, (id, _) => Task.FromResult(_release(id)), _claims, NullLogger<CorrectedCompletionActions>.Instance);

        var answers = await judge.JudgeAsync(rights.Select(r => Action(Paid, right: r)).ToList(), CancellationToken.None);

        answers.Values.Should().HaveCount(60).And.OnlyContain(a => a.State == ActionCorrectionState.NotCorrected);
        await reader.Invoking(r => r.ReadAsync(rights, CancellationToken.None)).Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact(DisplayName = "405ad must-fire: a trusted true outcome counts when only the statement it answers is not trusted: the Action of that outcome is not corrected, any other of the period is, and the Action of the outcome answers")]
    public async Task AnAnsweredStatementThatIsNotTrusted_CountsByItsAnswer()
    {
        _ip.Answer(Right, Period, OutcomeNotPayable);
        var (paid, notPayable, lapse) = (Action(Paid), Action(NotPayable), Action(RenewalReleaseTestData.LapseAction));

        var answers = await Judge().JudgeAsync([paid, notPayable, lapse, Action(Paid, Period + 1)], CancellationToken.None);

        answers[paid.EventId].Should().Be(new ActionCorrection(ActionCorrectionState.Corrected, Period, null, NotPayable));
        answers[lapse.EventId].Should().Be(new ActionCorrection(ActionCorrectionState.Corrected, Period, null, NotPayable));
        answers[notPayable.EventId].Should().Be(new ActionCorrection(ActionCorrectionState.NotCorrected, Period));
        answers.Values.Last().State.Should().Be(ActionCorrectionState.NotCorrected, "another period");
    }

    [Theory(DisplayName = "405ad: with an answered statement that is not trusted among others, the last trusted outcome decides, in either order")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnAnsweredStatementAmongOthers_TheLastOutcomeDecides(bool answeredFirst)
    {
        if (answeredFirst)
            _ip.Answer(Right, Period, OutcomePaid);
        _ip.Settle(Right, Period, OutcomePaid, OutcomeNotPayable);
        if (!answeredFirst)
            _ip.Answer(Right, Period, OutcomePaid);

        (await OfAsync(Action(Paid))).State.Should().Be(answeredFirst ? ActionCorrectionState.Corrected : ActionCorrectionState.NotCorrected);
        (await OfAsync(Action(NotPayable))).State.Should().Be(answeredFirst ? ActionCorrectionState.NotCorrected : ActionCorrectionState.Corrected);
    }

    [Theory(DisplayName = "405ad must-not-fire: every other entry that is not trusted stays undecided: the answer is not trusted, no record is named, no outcome, no answer; and an answered one beside such an entry")]
    [InlineData("the answer")]
    [InlineData("none named")]
    [InlineData("no outcome")]
    [InlineData("no answer")]
    [InlineData("beside another")]
    public async Task EveryOtherEntryThatIsNotTrusted_CannotTell(string which)
    {
        var entry = _ip.Answer(Right, Period, OutcomeNotPayable);
        _ip.NotTrusted.Clear();
        _ip.NotTrusted.Add(which switch
        {
            "the answer" => entry with { NotTrustedId = entry.AnswerId },
            "none named" => entry with { NotTrustedId = null },
            "no outcome" => entry with { TrueOutcome = null },
            "no answer" => entry with { AnswerId = null },
            _ => entry,
        });
        if (which == "beside another")
            _ip.NotTrusted.Add(entry with { NotTrustedId = entry.AnswerId });

        (await OfAsync(Action(Paid))).Should().Be(new ActionCorrection(ActionCorrectionState.CannotTell, Period, ActionCorrectionCodes.RecordNotTrusted));
    }

    [Fact]
    public async Task ReadFault_CannotTell()
    {
        _ip.Fault = new InvalidOperationException("ip_mistake_read.query_failed");

        (await OfAsync(Action(Paid))).Should().Be(new ActionCorrection(ActionCorrectionState.NotRead, Period, ActionCorrectionCodes.NotRead), "a fault is kept apart: another try can answer");
    }

    [Fact]
    public async Task TheReleaseCannotBeReadNow_IsNotRead_AndOneThatDoesNotNameTheRule_CannotTell()
    {
        _ip.Settle(Right, Period, OutcomePaid, OutcomeNotPayable);

        _release = _ => throw new TimeoutException();
        (await OfAsync(Action(Paid))).State.Should().Be(ActionCorrectionState.NotRead);
        _release = _ => new ReleaseContentRead(ReleaseContentState.Pending);
        (await OfAsync(Action(Paid))).State.Should().Be(ActionCorrectionState.NotRead);
        _release = _ => new ReleaseContentRead(ReleaseContentState.NotFound);
        (await OfAsync(Action(Paid))).Should().Be(new ActionCorrection(ActionCorrectionState.CannotTell, Period, ActionCorrectionCodes.ActionUnresolved));
        _release = _ => RenewalReleaseTestData.Holding("ANOTHER-RULE", Version, RenewalReleaseTestData.CatalogWithNotPayable());
        (await OfAsync(Action(Paid))).State.Should().Be(ActionCorrectionState.CannotTell);
    }

    [Fact]
    public async Task TheReleaseNamesNoActionForTheTrueOutcome_CannotTell()
    {
        _ip.Settle(Right, Period, OutcomePaid, OutcomeNotPayable);
        _release = _ =>
        {
            var held = RenewalReleaseTestData.Holding(Rule, Version, RenewalReleaseTestData.CatalogWithNotPayable());
            var catalog = CatalogSet.Create(held.Content!.Catalog.Documents.Select(d => new KeyValuePair<string, CatalogDocument>(
                d.CatalogId, d with { TaskTypes = [.. d.TaskTypes.Select(t => t with { NotPayableActionCode = null })] })).ToList());
            return RenewalReleaseTestData.Holding(Rule, Version, catalog.Value);
        };

        (await OfAsync(Action(Paid))).Should().Be(new ActionCorrection(ActionCorrectionState.CannotTell, Period, ActionCorrectionCodes.ActionUnresolved));
    }

    [Fact]
    public async Task AnotherPeriod_IsNotMarked()
    {
        _ip.Settle(Right, Period, OutcomePaid, OutcomeNotPayable);

        (await OfAsync(Action(Paid, Period + 1))).Should().Be(new ActionCorrection(ActionCorrectionState.NotCorrected, Period + 1));
    }

    [Fact]
    public async Task CorrectedTwice_TheLastSettlementDecides()
    {
        _ip.Settle(Right, Period, OutcomePaid, OutcomeNotPayable, new DateTime(2027, 3, 1, 0, 0, 0, DateTimeKind.Utc));
        _ip.Settle(Right, Period, OutcomeNotPayable, OutcomePaid, new DateTime(2027, 4, 1, 0, 0, 0, DateTimeKind.Utc));
        // A settlement of another period comes later in the one ordered list.
        _ip.Settle(Right, Period + 1, OutcomePaid, OutcomeAbandoned, new DateTime(2027, 5, 1, 0, 0, 0, DateTimeKind.Utc));

        (await OfAsync(Action(Paid))).State.Should().Be(ActionCorrectionState.NotCorrected);
        (await OfAsync(Action(NotPayable))).Should().Be(new ActionCorrection(ActionCorrectionState.Corrected, Period, null, Paid));
    }

    [Fact]
    public async Task AnActionOfNoRenewalPeriod_IsNotAskedAbout()
    {
        _ip.Fault = new InvalidOperationException("must not be read");
        var action = Action(Paid) with { IntentKey = "sha256:another-key" };

        (await OfAsync(action)).Should().Be(ActionCorrection.NoPeriod);
        _ip.Reads.Should().Be(0);
    }

    [Fact]
    public async Task Mark_WritesNothing()
    {
        _ip.Settle(Right, Period, OutcomePaid, OutcomeNotPayable);
        var corrected = Action(Paid);

        await Judge().AnsweringAsync(corrected, await OfAsync(corrected), CancellationToken.None);

        _claims.Writes.Should().Be(0);
    }

    [Fact]
    public async Task Answering_IsTheVerifiedRowThatHoldsTheLastSettlementsKey()
    {
        _ip.Settle(Right, Period, OutcomePaid, OutcomeNotPayable);
        var corrected = Action(Paid);
        var correction = await OfAsync(corrected);
        async Task<AnsweringAction> Ask() => await Judge().AnsweringAsync(corrected, correction, CancellationToken.None);

        (await Ask()).Should().Be(new AnsweringAction(null), "the later Action is not recorded yet");

        var later = Guid.NewGuid();
        var key = CompletionActionKey.For(Right, NotPayable, Period);
        _claims.Rows[key] = new EngineClaimHolder(later, null, null) { Verified = true, Resumable = true, RightId = Right };
        (await Ask()).Should().Be(new AnsweringAction(later));

        _claims.Rows[key] = new EngineClaimHolder(later, null, null) { Verified = false, Resumable = false };
        (await Ask()).Should().Be(new AnsweringAction(null, ActionCorrectionCodes.AnswerNotVerified));
        _claims.Rows[key] = new EngineClaimHolder(later, null, null) { Verified = true, Resumable = true, RightId = Guid.NewGuid() };
        (await Ask()).Should().Be(new AnsweringAction(null, ActionCorrectionCodes.AnswerNotVerified));
    }

    [Fact]
    public async Task TrueOutcomeAbandoned_NothingAnswers()
    {
        _ip.Settle(Right, Period, OutcomePaid, OutcomeAbandoned);
        var corrected = Action(Paid);
        var correction = await OfAsync(corrected);

        correction.Should().Be(new ActionCorrection(ActionCorrectionState.Corrected, Period));
        (await Judge().AnsweringAsync(corrected, correction, CancellationToken.None)).Should().Be(new AnsweringAction(null));
    }

    private static Guid Row(int period) => IpRenewalRowId.RowIdOf(Right, null, period);

    private sealed class Claims : IEngineEventCreator
    {
        internal Dictionary<string, EngineClaimHolder> Rows { get; } = [];

        internal int Writes { get; private set; }

        public Task<EngineClaimHolder?> FindClaimAsync(string intentKey, CancellationToken ct) => Task.FromResult(Rows.GetValueOrDefault(intentKey));

        public Task<EngineEventCreateResult> CreateAsync(EngineRunRoute route, EngineEventCreate create, string? correlationId, CancellationToken ct)
        {
            Writes++;
            throw new InvalidOperationException("nothing is written");
        }

        public Task<bool> ReleaseClaimAsync(EngineRunRoute route, Guid eventId, string intentKey, CancellationToken ct)
        {
            Writes++;
            throw new InvalidOperationException("nothing is written");
        }
    }
}

/// <summary>What IP's reader answers about settled mistakes, as a test sets it, in the reader's order.</summary>
internal sealed class SettledMistakes
{
    private readonly List<IpSettledMistake> _settled = [];

    internal List<IpSettledMistake> NotTrusted { get; } = [];

    internal List<IpClosedByMistake> InForce { get; } = [];

    internal List<IpMistakeAnswerClash> Clashes { get; } = [];

    /// <summary>The rights a read faults for, while it is set.</summary>
    internal Func<IReadOnlyCollection<Guid>, bool>? Refuses { get; set; }

    /// <summary>Thrown by the read, while it is set.</summary>
    internal Exception? Fault { get; set; }

    internal int Reads { get; private set; }

    internal void Settle(Guid right, int period, string mistaken, string? trueOutcome, DateTime? on = null) =>
        _settled.Add(new IpSettledMistake(right, Guid.NewGuid(), IpRenewalRowId.RowIdOf(right, null, period), null, period)
        {
            MistakenOutcome = mistaken,
            TrueOutcome = trueOutcome,
            AnswerId = trueOutcome is null ? null : Guid.NewGuid(),
            SettledOn = on ?? new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(_settled.Count + NotTrusted.Count),
        });

    /// <summary>A statement that is not trusted, with a trusted true outcome, as the reader answers it: nothing of the statement but its id.</summary>
    internal IpSettledMistake Answer(Guid right, int period, string trueOutcome)
    {
        var statement = Guid.NewGuid();
        var entry = new IpSettledMistake(right, statement, IpRenewalRowId.RowIdOf(right, null, period), null, period)
        {
            TrueOutcome = trueOutcome,
            AnswerId = Guid.NewGuid(),
            SettledOn = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(_settled.Count + NotTrusted.Count),
            NotTrustedCode = "ip_record.changed",
            NotTrustedId = statement,
        };
        NotTrusted.Add(entry);
        return entry;
    }

    internal const string RuleKey = "TEST-RENEWAL";
    internal const int RuleVersion = 3;
    private static readonly Lazy<ReleaseContentRead> Release = new(() => RenewalReleaseTestData.Holding(RuleKey, RuleVersion, RenewalReleaseTestData.CatalogWithNotPayable()));

    /// <summary>The real decision over these settlements, over a release in which every outcome of <see cref="RuleKey"/>'s due Task type has its Action.</summary>
    internal CorrectedCompletionActions Judge(IEngineEventCreator claims) =>
        new(ReadAsync, (_, _) => Task.FromResult(Release.Value), claims, NullLogger<CorrectedCompletionActions>.Instance);

    internal void Clear() => _settled.Clear();

    internal Task<IpMistakeStatements> ReadAsync(IReadOnlyCollection<Guid> rights, CancellationToken ct)
    {
        Reads++;
        if (Fault is not null)
            throw Fault;
        if (Refuses?.Invoke(rights) == true)
            throw new InvalidOperationException("ip_mistake_read.rows_not_read");
        return Task.FromResult(new IpMistakeStatements(
            InForce.Where(s => rights.Contains(s.RightId)).ToList(), Clashes.Where(c => rights.Contains(c.RightId)).ToList())
        {
            Settled = _settled.Where(s => rights.Contains(s.RightId)).OrderBy(s => s.SettledOn).ToList(),
            SettledNotTrusted = NotTrusted.Where(s => rights.Contains(s.RightId)).ToList(),
        });
    }
}
