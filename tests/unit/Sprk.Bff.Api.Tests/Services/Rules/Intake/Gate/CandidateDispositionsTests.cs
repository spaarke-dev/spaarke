using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Sprk.Bff.Api.Services.Rules.Evaluation.Ip;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Intake.Gate;

/// <summary>
/// spaarke-rules-engine-r1 task 500 (FR-28, ADR-041): confirm, correct, reassign and dismiss. A person always confirms; confirm executes the plan
/// once (through the recorder that enqueues the evaluation job, so through the executor); a double confirm creates nothing new; a dismissal
/// creates nothing; a caller who cannot read the matched right cannot see the candidate.
/// </summary>
public sealed class CandidateDispositionsTests
{
    private static readonly System.Security.Claims.ClaimsPrincipal Caller = Cand.User();

    private readonly InMemoryCandidateStore _store = new();
    private readonly FakeCandidateAccess _access = new();
    private readonly FakeActionRecorder _recorder = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 11, 9, 0, 0, TimeSpan.Zero));

    private CandidateDispositions Dispositions() =>
        new(_store, _access, _recorder, ClosedDoor.New(), _time, NullLogger<CandidateDispositions>.Instance);

    private async Task<DocketCandidate> Seed(CandidateSignal? signal = null)
    {
        var result = await new CandidateIntake(_store, NullLogger<CandidateIntake>.Instance).SubmitAsync(signal ?? Cand.Signal(), CancellationToken.None);
        return result.Candidate!;
    }

    // ── confirm ─────────────────────────────────────────────────────────────

    [Fact(DisplayName = "500: confirm records the Action once, marks the candidate Confirmed with the Action id and who confirmed")]
    public async Task Confirm_RecordsTheActionOnce()
    {
        var candidate = await Seed();

        var result = await Dispositions().ConfirmAsync(candidate.Id, candidate.Version, Caller, Cand.Person, "corr-1", CancellationToken.None);

        result.Outcome.Should().Be(DispositionOutcome.Applied);
        _recorder.Recorded.Should().ContainSingle().Which.Id.Should().Be(candidate.Id);
        result.ActionEventId.Should().NotBeNull();
        var stored = _store.All.Single();
        stored.State.Should().Be(CandidateState.Confirmed);
        stored.ActionEventId.Should().Be(result.ActionEventId);
        stored.DispositionedBy.Should().Be(Cand.Person);
        stored.DispositionedAt.Should().Be(_time.GetUtcNow());
    }

    [Theory(DisplayName = "500b must-fire: a candidate whose date is one of the right's own is not confirmed, and none is corrected to one: nothing is written and nothing recorded")]
    [InlineData(IpCreatingActionBaseDate.FilingCode, "sprk_filingdate")]
    [InlineData(IpCreatingActionBaseDate.NationalPhaseEntryCode, "sprk_nationalphaseentrydate")]
    public async Task ADateOfTheRight_IsNotConfirmed(string code, string column)
    {
        var ofTheRight = await Seed(Cand.Signal(code: code));
        var other = await Seed(Cand.Signal(signalRef: "feed-2"));

        var confirm = await Dispositions().ConfirmAsync(ofTheRight.Id, ofTheRight.Version, Caller, Cand.Person, "c", CancellationToken.None);
        var correct = await Dispositions().CorrectAsync(other.Id, other.Version, new CandidateCorrectionRequest(code, null, null), Caller, Cand.Person, "c", CancellationToken.None);
        var dateOnly = await Dispositions().CorrectAsync(
            ofTheRight.Id, ofTheRight.Version, new CandidateCorrectionRequest(null, new DateOnly(2026, 12, 3), null), Caller, Cand.Person, "c", CancellationToken.None);

        foreach (var result in new[] { confirm, correct, dateOnly })
            (result.Outcome, result.Code, result.RightDateColumn).Should().Be((DispositionOutcome.Refused, GateCodes.DateOnRight, column));
        _store.Replaces.Should().Be(0);
        _recorder.Calls.Should().Be(0);
        _store.All.Should().OnlyContain(c => c.State == CandidateState.Pending);
    }

    [Fact(DisplayName = "500b: a candidate whose date is one of the right's own can be dismissed, or corrected to another type")]
    public async Task ADateOfTheRight_IsDismissedOrCorrected()
    {
        var first = await Seed(Cand.Signal(code: IpCreatingActionBaseDate.FilingCode));
        var second = await Seed(Cand.Signal(signalRef: "feed-2", code: IpCreatingActionBaseDate.NationalPhaseEntryCode));

        (await Dispositions().DismissAsync(first.Id, first.Version, Caller, Cand.Person, CancellationToken.None)).Outcome.Should().Be(DispositionOutcome.Applied);
        (await Dispositions().CorrectAsync(second.Id, second.Version, new CandidateCorrectionRequest(Cand.Code, null, null), Caller, Cand.Person, "c", CancellationToken.None))
            .Outcome.Should().Be(DispositionOutcome.Applied);
    }

    [Fact(DisplayName = "500: a double confirm creates nothing new: the second call never reaches the recorder and answers the same Action")]
    public async Task DoubleConfirm_CreatesNothingNew()
    {
        var candidate = await Seed();
        var dispositions = Dispositions();

        var first = await dispositions.ConfirmAsync(candidate.Id, candidate.Version, Caller, Cand.Person, "corr-1", CancellationToken.None);
        var second = await dispositions.ConfirmAsync(candidate.Id, candidate.Version, Caller, Cand.Person, "corr-2", CancellationToken.None);

        second.Outcome.Should().Be(DispositionOutcome.AlreadyDone);
        second.ActionEventId.Should().Be(first.ActionEventId);
        _recorder.Calls.Should().Be(1, "the second confirm stopped at the candidate's state");
        _recorder.Recorded.Should().ContainSingle();
        _store.Replaces.Should().Be(2, "one write marks the candidate, one keeps the Action id; the second confirm wrote nothing");
    }

    [Fact(DisplayName = "500: two confirms at once record one Action and both end Applied or AlreadyDone with that Action (the claim and the conditional write)")]
    public async Task ConcurrentConfirms_RecordOneAction()
    {
        var candidate = await Seed();
        var dispositions = Dispositions();

        var results = await Task.WhenAll(Enumerable.Range(0, 6)
            .Select(i => Task.Run(() => dispositions.ConfirmAsync(candidate.Id, candidate.Version, Caller, Cand.Person, $"corr-{i}", CancellationToken.None))));

        _recorder.Recorded.Should().ContainSingle("the recorder's claim is the candidate id");
        results.Should().OnlyContain(r => r.Outcome == DispositionOutcome.Applied || r.Outcome == DispositionOutcome.AlreadyDone);
        results.Count(r => r.Outcome == DispositionOutcome.Applied).Should().Be(1);
        results.Where(r => r.ActionEventId is not null).Select(r => r.ActionEventId).Distinct().Should().ContainSingle();
        _store.All.Single().State.Should().Be(CandidateState.Confirmed);
    }

    [Fact(DisplayName = "500: a recorder that is unavailable leaves the candidate finishing (confirmed, no Action) and the retry completes it; a refusal hands it back to Pending with its code")]
    public async Task Confirm_RecorderUnavailableOrRefusing()
    {
        var candidate = await Seed();
        var dispositions = Dispositions();

        _recorder.Force = new CandidateRecordResult(CandidateRecordState.Unavailable, null, GateCodes.Unavailable);
        (await dispositions.ConfirmAsync(candidate.Id, candidate.Version, Caller, Cand.Person, "c", CancellationToken.None)).Outcome.Should().Be(DispositionOutcome.Unavailable);
        _store.All.Single().State.Should().Be(CandidateState.Confirmed, "marked and finishing");
        _store.All.Single().ActionEventId.Should().BeNull();
        _recorder.Recorded.Should().BeEmpty();

        _recorder.Force = new CandidateRecordResult(CandidateRecordState.Refused, null, "rules.exec.claim_refused");
        var refused = await dispositions.ConfirmAsync(candidate.Id, candidate.Version, Caller, Cand.Person, "c", CancellationToken.None);
        refused.Outcome.Should().Be(DispositionOutcome.Refused);
        refused.Code.Should().Be("rules.exec.claim_refused");

        _store.All.Single().State.Should().Be(CandidateState.Pending, "a refusal hands the candidate back");
        _store.All.Single().DispositionedBy.Should().BeNull();
        _recorder.Force = null;
        (await dispositions.ConfirmAsync(candidate.Id, _store.All.Single().Version, Caller, Cand.Person, "c", CancellationToken.None)).Outcome.Should().Be(DispositionOutcome.Applied);
        _recorder.Recorded.Should().ContainSingle();
    }

    [Fact(DisplayName = "500: a confirm that crashed after marking and recording (candidate Confirmed with no Action id, claim held) finishes on retry without a second Action")]
    public async Task Confirm_RetryAfterACrash_RecordsNothingNew()
    {
        var candidate = await Seed();
        var crashed = await _recorder.RecordAsync(candidate, "c0", CancellationToken.None); // the first attempt recorded, then died
        crashed.State.Should().Be(CandidateRecordState.Recorded);
        _store.Mutate(candidate.Id, c => c with { State = CandidateState.Confirmed, DispositionedBy = Cand.Person });

        var retry = await Dispositions().ConfirmAsync(candidate.Id, candidate.Version, Caller, Cand.Person, "c1", CancellationToken.None);

        retry.Outcome.Should().Be(DispositionOutcome.Applied);
        retry.ActionEventId.Should().Be(crashed.ActionEventId);
        _recorder.Recorded.Should().ContainSingle();
        _store.All.Single().ActionEventId.Should().Be(crashed.ActionEventId);
    }

    [Fact(DisplayName = "500: a confirm that loses the marking write to a dismissal records nothing and keeps the dismissal")]
    public async Task Confirm_LosingToADismissal_RecordsNothing()
    {
        var candidate = await Seed();
        _store.BeforeReplace = store => store.Mutate(candidate.Id, c => c with { State = CandidateState.Dismissed });

        var result = await Dispositions().ConfirmAsync(candidate.Id, candidate.Version, Caller, Cand.Person, "c", CancellationToken.None);

        result.Outcome.Should().Be(DispositionOutcome.Refused);
        result.Code.Should().Be(GateCodes.Dismissed);
        _recorder.Calls.Should().Be(0, "nothing is recorded before the marking write wins");
        _store.All.Single().State.Should().Be(CandidateState.Dismissed);
    }
    // ── the checked version ─────────────────────────────────────────────────

    [Fact(DisplayName = "501: confirm and correct of a pending candidate that changed since it was checked are a conflict and write nothing")]
    public async Task ConfirmAndCorrect_OfAnotherVersion_AreAConflict()
    {
        var candidate = await Seed();
        _store.Mutate(candidate.Id, c => c with { Facts = [Cand.Fact("responsePeriodDays", "90")] });
        var dispositions = Dispositions();

        var results = new[]
        {
            await dispositions.ConfirmAsync(candidate.Id, candidate.Version, Caller, Cand.Person, "c", CancellationToken.None),
            await dispositions.CorrectAsync(candidate.Id, candidate.Version, new CandidateCorrectionRequest("US.PAT.OA.FINAL.MAILED", null, null), Caller, Cand.Person, "c", CancellationToken.None),
        };

        results.Should().OnlyContain(r => r.Outcome == DispositionOutcome.Conflict && r.Code == GateCodes.Conflict);
        _store.Replaces.Should().Be(0);
        _recorder.Calls.Should().Be(0);
    }

    [Fact(DisplayName = "501: a candidate already confirmed answers as before whatever version the caller checked")]
    public async Task ConfirmAndCorrect_AfterAConfirmation_IgnoreTheVersion()
    {
        var candidate = await Seed();
        var dispositions = Dispositions();
        await dispositions.ConfirmAsync(candidate.Id, candidate.Version, Caller, Cand.Person, "c", CancellationToken.None);

        var again = await dispositions.ConfirmAsync(candidate.Id, candidate.Version, Caller, Cand.Person, "c", CancellationToken.None);

        again.Outcome.Should().Be(DispositionOutcome.AlreadyDone);
    }

    // ── the corrected candidate ─────────────────────────────────────────────

    [Fact(DisplayName = "501: a corrected candidate keeps no plan")]
    public async Task Correct_DropsThePlan()
    {
        var candidate = await Seed(Cand.Signal(plan: new ProposedPlan("{}", "sha256:" + new string('b', 64), "r1")));

        await Dispositions().CorrectAsync(candidate.Id, candidate.Version, new CandidateCorrectionRequest(null, new DateOnly(2026, 12, 3), null), Caller, Cand.Person, "c", CancellationToken.None);

        _store.All.Single().Plan.Should().BeNull();
    }

    [Fact(DisplayName = "501: a typed fact takes the span of the one fact of its name, and none when there are two or no such fact")]
    public async Task Correct_ATypedFact_TakesTheSpanOfTheOneFactOfItsName()
    {
        var candidate = await Seed(Cand.Signal(facts:
            [Cand.Fact("kindCode", "B1", start: 4), Cand.Fact("assetNumber", "1111111", start: 10), Cand.Fact("assetNumber", "2222222", start: 30)]));
        var typed = new[] { new ExtractedFact("kindCode", "B2"), new ExtractedFact("assetNumber", "3333333"), new ExtractedFact("baseDate", "2026-12-01") };

        await Dispositions().CorrectAsync(candidate.Id, candidate.Version, new CandidateCorrectionRequest(null, null, typed), Caller, Cand.Person, "c", CancellationToken.None);

        var expected = new[]
        {
            new ExtractedFact("kindCode", "B2", new GroundingSpan("doc-1", 4, 2)),
            new ExtractedFact("assetNumber", "3333333"),
            new ExtractedFact("baseDate", "2026-12-01"),
        };
        var stored = _store.All.Single();
        stored.Facts.Should().Equal(expected);
        stored.Correction!.Facts.Should().Equal(expected);
    }

    // ── dismiss ─────────────────────────────────────────────────────────────

    [Fact(DisplayName = "500: dismiss creates no Action, no Task and no job: the recorder is never called")]
    public async Task Dismiss_CreatesNothing()
    {
        var candidate = await Seed();

        var result = await Dispositions().DismissAsync(candidate.Id, candidate.Version, Caller, Cand.Person, CancellationToken.None);

        result.Outcome.Should().Be(DispositionOutcome.Applied);
        _recorder.Calls.Should().Be(0);
        _store.All.Single().State.Should().Be(CandidateState.Dismissed);
        _store.All.Single().ActionEventId.Should().BeNull();
        _store.All.Single().DispositionedBy.Should().Be(Cand.Person);
    }

    [Fact(DisplayName = "500: dismiss twice is a no-op; confirm after dismiss and dismiss after confirm are refused")]
    public async Task Dismiss_Idempotent_AndNeverOverturnsAConfirmation()
    {
        var dismissed = await Seed(Cand.Signal(signalRef: "s1"));
        var confirmed = await Seed(Cand.Signal(signalRef: "s2", code: "US.PAT.OA.FINAL.MAILED"));
        var dispositions = Dispositions();

        await dispositions.DismissAsync(dismissed.Id, dismissed.Version, Caller, Cand.Person, CancellationToken.None);
        (await dispositions.DismissAsync(dismissed.Id, dismissed.Version, Caller, Cand.Person, CancellationToken.None)).Outcome.Should().Be(DispositionOutcome.AlreadyDone);
        var confirmAfter = await dispositions.ConfirmAsync(dismissed.Id, dismissed.Version, Caller, Cand.Person, "c", CancellationToken.None);
        confirmAfter.Outcome.Should().Be(DispositionOutcome.Refused);
        confirmAfter.Code.Should().Be(GateCodes.Dismissed);

        await dispositions.ConfirmAsync(confirmed.Id, confirmed.Version, Caller, Cand.Person, "c", CancellationToken.None);
        var dismissAfter = await dispositions.DismissAsync(confirmed.Id, confirmed.Version, Caller, Cand.Person, CancellationToken.None);
        dismissAfter.Outcome.Should().Be(DispositionOutcome.Refused);
        dismissAfter.Code.Should().Be(GateCodes.AlreadyConfirmed);
        _recorder.Recorded.Should().ContainSingle().Which.Id.Should().Be(confirmed.Id);
    }

    // ── correct ─────────────────────────────────────────────────────────────

    [Fact(DisplayName = "500: correct stores the original and the correction, records the CORRECTED Action once and ends Corrected")]
    public async Task Correct_StoresTheOriginalAndTheCorrection_AndRecordsTheCorrectedAction()
    {
        var candidate = await Seed(Cand.Signal(facts: [Cand.Fact("responsePeriodDays", "90")], plan: new ProposedPlan("{}", "sha256:" + new string('b', 64), "r1")));
        var correction = new CandidateCorrectionRequest("US.PAT.OA.FINAL.MAILED", new DateOnly(2026, 12, 3), [Cand.Fact("responsePeriodDays", "60")]);

        var result = await Dispositions().CorrectAsync(candidate.Id, candidate.Version, correction, Caller, Cand.Person, "c", CancellationToken.None);

        result.Outcome.Should().Be(DispositionOutcome.Applied);
        var stored = _store.All.Single();
        stored.State.Should().Be(CandidateState.Corrected);
        stored.Resolution.ActionTypeCode.Should().Be("US.PAT.OA.FINAL.MAILED");
        stored.OfficeDate.Should().Be(new DateOnly(2026, 12, 3));
        stored.Facts.Should().ContainSingle().Which.Value.Should().Be("60");
        stored.Original.Should().NotBeNull();
        stored.Original!.Resolution.ActionTypeCode.Should().Be(Cand.Code);
        stored.Original.OfficeDate.Should().Be(Cand.OfficeDate);
        stored.Original.Facts.Should().ContainSingle().Which.Value.Should().Be("90");
        stored.Original.Original.Should().BeNull("the original never nests");
        stored.Original.Plan.Should().BeNull("the original keeps no stale plan");
        stored.Correction.Should().NotBeNull();
        stored.Correction!.CorrectedBy.Should().Be(Cand.Person);
        stored.Correction.ActionTypeCode.Should().Be("US.PAT.OA.FINAL.MAILED");
        stored.Correction.At.Should().Be(_time.GetUtcNow());
        _recorder.Recorded.Should().ContainSingle().Which.Resolution.ActionTypeCode.Should().Be("US.PAT.OA.FINAL.MAILED");
    }

    [Fact(DisplayName = "500: a correction that names nothing or a malformed code is refused and changes nothing")]
    public async Task Correct_InvalidCorrection_IsRefused()
    {
        var candidate = await Seed();
        var dispositions = Dispositions();

        foreach (var bad in new[]
                 {
                     new CandidateCorrectionRequest(null, null, null),
                     new CandidateCorrectionRequest("no good!", null, null),
                     new CandidateCorrectionRequest(null, null, [new ExtractedFact("", "v")]),
                 })
        {
            var result = await dispositions.CorrectAsync(candidate.Id, candidate.Version, bad, Caller, Cand.Person, "c", CancellationToken.None);
            result.Outcome.Should().Be(DispositionOutcome.Refused);
            result.Code.Should().Be(GateCodes.CorrectionInvalid);
        }

        _store.All.Single().Should().Be(candidate with { Version = candidate.Version }, "nothing was stored");
        _recorder.Calls.Should().Be(0);
    }

    [Fact(DisplayName = "500: a correction that would not fit the payload is refused whole")]
    public async Task Correct_OversizePayload_IsRefused()
    {
        var candidate = await Seed();
        var big = new CandidateCorrectionRequest(null, null, [new ExtractedFact("a", new string('z', CandidatePayload.MaxLength + 1))]);

        var result = await Dispositions().CorrectAsync(candidate.Id, candidate.Version, big, Caller, Cand.Person, "c", CancellationToken.None);

        result.Outcome.Should().Be(DispositionOutcome.Refused);
        result.Code.Should().Be(GateCodes.PayloadTooLarge);
        _recorder.Calls.Should().Be(0);
    }

    [Fact(DisplayName = "500: a late copy of the original (wrong) code after a correction merges into the corrected candidate, no second candidate")]
    public async Task LateCopyOfTheOriginalCode_MergesAfterACorrection()
    {
        var candidate = await Seed();
        await Dispositions().CorrectAsync(candidate.Id, candidate.Version, new CandidateCorrectionRequest("US.PAT.OA.FINAL.MAILED", null, null), Caller, Cand.Person, "c", CancellationToken.None);

        var late = await new CandidateIntake(_store, NullLogger<CandidateIntake>.Instance)
            .SubmitAsync(Cand.Signal(CandidateChannel.Email, "comm-late", trust: Spaarke.Rules.Model.SignalMapTrust.Yellow), CancellationToken.None);

        late.State.Should().Be(IntakeState.Merged);
        _store.All.Should().ContainSingle().Which.Sources.Should().HaveCount(2);
        _store.All[0].State.Should().Be(CandidateState.Corrected);
    }

    // ── who may record, and an Action that is already there (task 500b) ────────

    private Task<DispositionResult> Confirm(DocketCandidate candidate, params Guid[] known) =>
        Dispositions().ConfirmAsync(candidate.Id, candidate.Version, Caller, Cand.Person, "c", CancellationToken.None, known);

    private Task<DispositionResult> Correct(DocketCandidate candidate, params Guid[] known) =>
        Dispositions().CorrectAsync(candidate.Id, candidate.Version, new CandidateCorrectionRequest("US.PAT.OA.FINAL.MAILED", null, null, known), Caller, Cand.Person, "c", CancellationToken.None);

    private Task<DispositionResult> Record(bool correct, DocketCandidate candidate, params Guid[] known) =>
        correct ? Correct(candidate, known) : Confirm(candidate, known);

    /// <summary>The Actions already on the right that the caller can read, of the type and date the disposition records.</summary>
    private void AlreadyThere(bool correct, DocketCandidate candidate, params Guid[] actions) =>
        _access.Actions[correct ? candidate.Key with { ActionTypeCode = "US.PAT.OA.FINAL.MAILED" } : candidate.Key] = actions;

    private void RefusedWith(DispositionResult result, DocketCandidate candidate, params Guid[] actions)
    {
        (result.Outcome, result.Code, result.ActionEventId).Should().Be((DispositionOutcome.Refused, GateCodes.ActionExists, null));
        result.Candidate.Should().Be(candidate);
        result.ActionEventIds.Should().Equal(actions);
        _store.All.Single().Should().Be(candidate);
        _store.Replaces.Should().Be(0);
        _recorder.Calls.Should().Be(0);
    }

    [Theory(DisplayName = "500b must-fire: a caller who may not create an event under the right can neither confirm nor correct nor finish a confirmation; nothing is written")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ACallerWhoMayNotRecord_IsRefused(bool finishing)
    {
        var candidate = await Seed();
        if (finishing)
        {
            _store.Mutate(candidate.Id, c => c with { State = CandidateState.Confirmed, DispositionedBy = Cand.Person, DispositionedAt = _time.GetUtcNow() });
            candidate = _store.All.Single();
        }

        _access.NotRecordable.Add(candidate.RightId);

        (await Confirm(candidate)).Should().Be(new DispositionResult(DispositionOutcome.Refused, candidate, GateCodes.NotPermitted));
        if (!finishing)
            (await Correct(candidate)).Should().Be(new DispositionResult(DispositionOutcome.Refused, candidate, GateCodes.NotPermitted));

        _store.All.Single().Should().Be(candidate);
        _store.Replaces.Should().Be(0);
        _recorder.Calls.Should().Be(0);
    }

    [Fact(DisplayName = "500b must-fire: a corrected candidate that is not finished asks the same check before it is recorded")]
    public async Task ACorrectedCandidate_AsksTheSameCheck()
    {
        var candidate = await Seed();
        _recorder.Force = new CandidateRecordResult(CandidateRecordState.Unavailable, null, GateCodes.Unavailable);
        await Correct(candidate);
        _recorder.Force = null;
        var calls = _recorder.Calls;
        _access.NotRecordable.Add(candidate.RightId);

        (await Correct(_store.All.Single())).Code.Should().Be(GateCodes.NotPermitted);

        _recorder.Calls.Should().Be(calls);
        _store.All.Single().IsFinishing.Should().BeTrue();
    }

    [Fact(DisplayName = "500b: dismiss needs no right to record")]
    public async Task Dismiss_NeedsNoRightToRecord()
    {
        var candidate = await Seed();
        _access.NotRecordable.Add(candidate.RightId);

        (await Dispositions().DismissAsync(candidate.Id, candidate.Version, Caller, Cand.Person, CancellationToken.None)).Outcome.Should().Be(DispositionOutcome.Applied);
        _access.RecordChecks.Should().BeEmpty();
    }

    [Theory(DisplayName = "500b must-fire: Actions of the same type and date that the caller can read are already on the right: they are told all of them, in order, and nothing is written")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ActionsAlreadyThere_AreNamed(bool correct)
    {
        var candidate = await Seed();
        Guid[] there = [Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()];
        AlreadyThere(correct, candidate, there);

        RefusedWith(await Record(correct, candidate), candidate, there);
    }

    [Theory(DisplayName = "500b must-fire: a call that names exactly the Actions that are there, in any order and repeated, records a further one and keeps their ids with the confirmation")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFurtherAction_IsRecorded(bool correct)
    {
        var candidate = await Seed();
        Guid[] there = [Guid.NewGuid(), Guid.NewGuid()];
        AlreadyThere(correct, candidate, there);

        var result = await Record(correct, candidate, there[1], there[0], there[1]);

        result.Outcome.Should().Be(DispositionOutcome.Applied);
        there.Should().NotContain(result.ActionEventId!.Value);
        _recorder.Recorded.Should().ContainSingle();
        var stored = _store.All.Single();
        stored.KnownActionEventIds.Should().Equal(there);
        (stored.State, stored.DispositionedBy, stored.DispositionedAt)
            .Should().Be((correct ? CandidateState.Corrected : CandidateState.Confirmed, Cand.Person, _time.GetUtcNow()));
        stored.Original?.KnownActionEventIds.Should().BeNull();
    }

    [Theory(DisplayName = "500b must-fire: ids that are not exactly the Actions there now record nothing and are answered with the Actions there now")]
    [InlineData(false, "one is missing")]
    [InlineData(false, "one is not there")]
    [InlineData(false, "one was added since")]
    [InlineData(false, "one is gone since")]
    [InlineData(false, "all are gone since")]
    [InlineData(true, "one is missing")]
    [InlineData(true, "one is not there")]
    [InlineData(true, "one was added since")]
    [InlineData(true, "one is gone since")]
    [InlineData(true, "all are gone since")]
    public async Task AnotherSet_RecordsNothing(bool correct, string how)
    {
        var candidate = await Seed();
        var (first, second, other) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        AlreadyThere(correct, candidate, first, second);
        RefusedWith(await Record(correct, candidate), candidate, first, second);
        Guid[] now = how switch
        {
            "one was added since" => [first, second, other],
            "one is gone since" => [second],
            "all are gone since" => [],
            _ => [first, second],
        };
        AlreadyThere(correct, candidate, now);
        Guid[] named = how switch
        {
            "one is missing" => [second],
            "one is not there" => [first, second, other],
            _ => [first, second],
        };

        RefusedWith(await Record(correct, candidate, named), candidate, now);

        (await Record(correct, candidate, now)).Outcome.Should().Be(DispositionOutcome.Applied, "the answer names what a further call needs");
        _store.All.Single().KnownActionEventIds.Should().Equal(now.Length == 0 ? null : now);
    }

    [Fact(DisplayName = "500b must-fire: a candidate handed back to waiting loses the ids its confirmation named, and the next confirm is asked again")]
    public async Task ACandidateHandedBack_LosesTheIds()
    {
        var candidate = await Seed();
        var there = Guid.NewGuid();
        AlreadyThere(false, candidate, there);
        _recorder.Force = new CandidateRecordResult(CandidateRecordState.Refused, null, GateCodes.RecordRefused);

        (await Confirm(candidate, there)).Code.Should().Be(GateCodes.RecordRefused);

        var waiting = _store.All.Single();
        (waiting.State, waiting.KnownActionEventIds).Should().Be((CandidateState.Pending, null));
        CandidatePayload.TryParse(CandidatePayload.Serialize(waiting)).Should().NotBeNull();
        _recorder.Force = null;
        var again = await Confirm(waiting);
        (again.Code, again.ActionEventIds!.Single()).Should().Be((GateCodes.ActionExists, there));
        _recorder.Recorded.Should().BeEmpty();
    }

    [Theory(DisplayName = "500b must-fire: ids that would not fit the payload with the candidate are refused before anything is written")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IdsThatDoNotFit_AreRefused(bool correct)
    {
        const int Room = 1_500; // enough for a correction, not for fifty ids
        var empty = Cand.Candidate(Cand.Signal(facts: [new ExtractedFact("a", "")]));
        var length = CandidatePayload.MaxLength - CandidatePayload.SerializeStored(empty with { Version = int.MaxValue }).Length;
        var fact = new ExtractedFact("a", new string('y', correct ? (length - Room) / 2 : length - Room));
        var candidate = await Seed(Cand.Signal(facts: [fact]));
        var there = Enumerable.Range(0, 50).Select(_ => Guid.NewGuid()).ToArray();
        AlreadyThere(correct, candidate, there);

        var result = await Record(correct, candidate, there);

        (result.Outcome, result.Code).Should().Be((DispositionOutcome.Refused, GateCodes.PayloadTooLarge));
        _store.All.Single().Should().Be(candidate);
        _recorder.Calls.Should().Be(0);
    }

    [Fact(DisplayName = "500b must-fire: the log of a refused confirm carries the candidate's id and the code, and nothing about how many Actions were found")]
    public async Task TheLog_SaysNothingAboutTheActionsFound()
    {
        var candidate = await Seed();
        var log = new Sprk.Bff.Api.Tests.Services.Rules.Store.ListLogger<CandidateDispositions>();
        var dispositions = new CandidateDispositions(_store, _access, _recorder, ClosedDoor.New(), _time, log);
        Task<DispositionResult> Ask() => dispositions.ConfirmAsync(candidate.Id, candidate.Version, Caller, Cand.Person, "c", CancellationToken.None);

        AlreadyThere(false, candidate, Guid.NewGuid());
        await Ask();
        AlreadyThere(false, candidate, Guid.NewGuid(), Guid.NewGuid());
        await Ask();

        log.Lines.Should().HaveCount(2);
        log.Lines.Distinct().Should().ContainSingle().Which.Should().Contain(candidate.Id.ToString()).And.Contain(GateCodes.ActionExists);
    }

    [Fact(DisplayName = "500b: an Action the caller cannot read is not mentioned and the candidate is recorded; the look is for the corrected type and date")]
    public async Task AnActionTheCallerCannotRead_IsNotMentioned()
    {
        var candidate = await Seed();
        AlreadyThere(false, candidate, Guid.NewGuid()); // of the type the correction replaces

        var result = await Correct(candidate);

        (result.Outcome, result.Code, result.ActionEventIds).Should().Be((DispositionOutcome.Applied, null, null));
        _store.All.Single().KnownActionEventIds.Should().BeNull();
        _recorder.Recorded.Should().ContainSingle();
    }

    [Fact(DisplayName = "500b must-fire: when the look for an Action that is already there has no answer, nothing is written")]
    public async Task AnUnansweredLook_WritesNothing()
    {
        var candidate = await Seed();
        _access.ActionReadFaults = true;

        (await Confirm(candidate)).Outcome.Should().Be(DispositionOutcome.Unavailable);
        (await Correct(candidate)).Outcome.Should().Be(DispositionOutcome.Unavailable);

        _store.All.Single().Should().Be(candidate);
        _recorder.Calls.Should().Be(0);
    }

    [Theory(DisplayName = "500b must-fire: a confirmation that is already stored is finished without asking again, whatever Actions are there by then; the ids it named stay")]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task AFinishingCandidate_IsNotAskedAgain(bool correct, bool withoutACaller)
    {
        var candidate = await Seed();
        var there = Guid.NewGuid();
        AlreadyThere(correct, candidate, there);
        _recorder.Force = new CandidateRecordResult(CandidateRecordState.Unavailable, null, GateCodes.Unavailable);
        await Record(correct, candidate, there);
        _recorder.Force = null;
        AlreadyThere(correct, candidate, there, Guid.NewGuid());
        var looks = _access.ActionLooks;

        var result = withoutACaller
            ? await Dispositions().FinishAsync(_store.All.Single(), "c", CancellationToken.None)
            : await Record(correct, candidate);

        result.Outcome.Should().Be(DispositionOutcome.Applied);
        _access.ActionLooks.Should().Be(looks);
        _store.All.Single().KnownActionEventIds.Should().Equal(there);
    }

    [Theory(DisplayName = "500b must-fire: finishing without a caller confirms nothing: only a stored confirmation that names its person is finished")]
    [InlineData("Pending", true, false)]
    [InlineData("Dismissed", true, false)]
    [InlineData("Confirmed", false, false)]
    [InlineData("Confirmed", true, true)]
    [InlineData("Corrected", true, true)]
    public async Task Finish_ConfirmsNothing(string stored, bool person, bool finished)
    {
        var state = Enum.Parse<CandidateState>(stored);
        var candidate = await Seed();
        _store.Mutate(candidate.Id, c => c with { State = state, DispositionedBy = person ? Cand.Person : null, DispositionedAt = _time.GetUtcNow() });
        candidate = _store.All.Single();

        var result = await Dispositions().FinishAsync(candidate, "c", CancellationToken.None);

        result.Outcome.Should().Be(finished ? DispositionOutcome.Applied : DispositionOutcome.Refused);
        _recorder.Calls.Should().Be(finished ? 1 : 0);
        _store.All.Single().State.Should().Be(state);
        if (!finished)
            _store.All.Single().Should().Be(candidate);
        _access.CallerChecks.Should().BeEmpty();
        _access.RecordChecks.Should().BeEmpty();
    }

    // ── reassign ────────────────────────────────────────────────────────────

    [Fact(DisplayName = "500: reassign moves a pending candidate to a reviewer who can read the right; nothing is recorded")]
    public async Task Reassign_MovesTheCandidate()
    {
        var candidate = await Seed();
        _access.ReadableUsers.Add(Cand.Reviewer);

        var result = await Dispositions().ReassignAsync(candidate.Id, candidate.Version, Cand.Reviewer, Caller, CancellationToken.None);

        result.Outcome.Should().Be(DispositionOutcome.Applied);
        _store.All.Single().OwnerId.Should().Be(Cand.Reviewer);
        _store.All.Single().State.Should().Be(CandidateState.Pending);
        _recorder.Calls.Should().Be(0);
        (await Dispositions().ReassignAsync(candidate.Id, candidate.Version, Cand.Reviewer, Caller, CancellationToken.None)).Outcome.Should().Be(DispositionOutcome.AlreadyDone);
    }

    [Fact(DisplayName = "500: reassign to an empty id, or to someone who cannot read the right, is refused (an item must not be handed to a person who cannot see it)")]
    public async Task Reassign_ToSomeoneWhoCannotRead_IsRefused()
    {
        var candidate = await Seed();
        var dispositions = Dispositions();

        foreach (var assignee in new[] { Guid.Empty, Cand.Reviewer })
        {
            var result = await dispositions.ReassignAsync(candidate.Id, candidate.Version, assignee, Caller, CancellationToken.None);
            result.Outcome.Should().Be(DispositionOutcome.Refused);
            result.Code.Should().Be(GateCodes.AssigneeInvalid);
        }

        _store.All.Single().OwnerId.Should().BeNull();
    }

    [Fact(DisplayName = "500: a confirmed or dismissed candidate cannot be reassigned")]
    public async Task Reassign_AfterADisposition_IsRefused()
    {
        var done = await Seed();
        _access.ReadableUsers.Add(Cand.Reviewer);
        await Dispositions().ConfirmAsync(done.Id, done.Version, Caller, Cand.Person, "c", CancellationToken.None);

        var result = await Dispositions().ReassignAsync(done.Id, done.Version, Cand.Reviewer, Caller, CancellationToken.None);

        result.Outcome.Should().Be(DispositionOutcome.Refused);
        result.Code.Should().Be(GateCodes.AlreadyConfirmed);
    }

    // ── access ──────────────────────────────────────────────────────────────

    [Fact(DisplayName = "500: a caller who cannot read the matched right cannot see the candidate, and no disposition applies (NotFound, the same as a missing candidate)")]
    public async Task CallerWhoCannotReadTheRight_CannotSeeOrActOnTheCandidate()
    {
        var candidate = await Seed();
        _access.Walled.Add(Cand.Right);
        _access.ReadableUsers.Add(Cand.Reviewer);
        var dispositions = Dispositions();

        (await dispositions.GetAsync(candidate.Id, Caller, CancellationToken.None)).Should().BeNull();
        var missing = await dispositions.ConfirmAsync(Guid.NewGuid(), 1, Caller, Cand.Person, "c", CancellationToken.None);
        var results = new[]
        {
            await dispositions.ConfirmAsync(candidate.Id, candidate.Version, Caller, Cand.Person, "c", CancellationToken.None),
            await dispositions.CorrectAsync(candidate.Id, candidate.Version, new CandidateCorrectionRequest("US.PAT.OA.FINAL.MAILED", null, null), Caller, Cand.Person, "c", CancellationToken.None),
            await dispositions.ReassignAsync(candidate.Id, candidate.Version, Cand.Reviewer, Caller, CancellationToken.None),
            await dispositions.DismissAsync(candidate.Id, candidate.Version, Caller, Cand.Person, CancellationToken.None),
        };

        results.Should().OnlyContain(r => r.Outcome == DispositionOutcome.NotFound && r.Candidate == null && r.Code == GateCodes.NotFound);
        results.Should().OnlyContain(r => r.Outcome == missing.Outcome && r.Code == missing.Code, "no existence signal");
        _recorder.Calls.Should().Be(0);
        _store.All.Single().Should().Be(candidate, "nothing about the candidate changed");
    }

    [Fact(DisplayName = "500: a caller who can read the right sees the candidate; a right the caller reads is checked as THAT caller")]
    public async Task CallerWhoCanRead_SeesTheCandidate()
    {
        var candidate = await Seed();
        var other = Cand.User("someone-else");

        (await Dispositions().GetAsync(candidate.Id, other, CancellationToken.None))!.Id.Should().Be(candidate.Id);

        _access.CallerChecks.Should().ContainSingle().Which.Should().Be((Cand.Right, other));
    }

    [Fact(DisplayName = "500: an access check that faults shows nothing and applies nothing (never readable by default)")]
    public async Task AccessFault_FailsClosed()
    {
        var candidate = await Seed();
        _access.Faults = true;
        var dispositions = Dispositions();

        (await dispositions.GetAsync(candidate.Id, Caller, CancellationToken.None)).Should().BeNull();
        var result = await dispositions.ConfirmAsync(candidate.Id, candidate.Version, Caller, Cand.Person, "c", CancellationToken.None);

        result.Outcome.Should().Be(DispositionOutcome.Unavailable);
        _recorder.Calls.Should().Be(0);
        _store.All.Single().State.Should().Be(CandidateState.Pending);
    }

    [Fact(DisplayName = "500: with the default (Null Object) recorder a confirm is unavailable, creates no Action and leaves the candidate finishing")]
    public async Task DefaultRecorder_IsUnavailable()
    {
        var candidate = await Seed();
        var dispositions = new CandidateDispositions(_store, _access, new UnavailableCandidateActionRecorder(), ClosedDoor.New(), _time, NullLogger<CandidateDispositions>.Instance);

        var result = await dispositions.ConfirmAsync(candidate.Id, candidate.Version, Caller, Cand.Person, "c", CancellationToken.None);

        result.Outcome.Should().Be(DispositionOutcome.Unavailable);
        _store.All.Single().ActionEventId.Should().BeNull();
    }

    [Fact(DisplayName = "500: an empty candidate id is not found, without reading the store")]
    public async Task EmptyId_IsNotFound()
    {
        (await Dispositions().ConfirmAsync(Guid.Empty, 1, Caller, Cand.Person, "c", CancellationToken.None)).Outcome.Should().Be(DispositionOutcome.NotFound);
    }
}
