using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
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
        new(_store, _access, _recorder, _time, NullLogger<CandidateDispositions>.Instance);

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

        var result = await Dispositions().DismissAsync(candidate.Id, Caller, Cand.Person, CancellationToken.None);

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

        await dispositions.DismissAsync(dismissed.Id, Caller, Cand.Person, CancellationToken.None);
        (await dispositions.DismissAsync(dismissed.Id, Caller, Cand.Person, CancellationToken.None)).Outcome.Should().Be(DispositionOutcome.AlreadyDone);
        var confirmAfter = await dispositions.ConfirmAsync(dismissed.Id, dismissed.Version, Caller, Cand.Person, "c", CancellationToken.None);
        confirmAfter.Outcome.Should().Be(DispositionOutcome.Refused);
        confirmAfter.Code.Should().Be(GateCodes.Dismissed);

        await dispositions.ConfirmAsync(confirmed.Id, confirmed.Version, Caller, Cand.Person, "c", CancellationToken.None);
        var dismissAfter = await dispositions.DismissAsync(confirmed.Id, Caller, Cand.Person, CancellationToken.None);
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

    // ── reassign ────────────────────────────────────────────────────────────

    [Fact(DisplayName = "500: reassign moves a pending candidate to a reviewer who can read the right; nothing is recorded")]
    public async Task Reassign_MovesTheCandidate()
    {
        var candidate = await Seed();
        _access.ReadableUsers.Add(Cand.Reviewer);

        var result = await Dispositions().ReassignAsync(candidate.Id, Cand.Reviewer, Caller, CancellationToken.None);

        result.Outcome.Should().Be(DispositionOutcome.Applied);
        _store.All.Single().OwnerId.Should().Be(Cand.Reviewer);
        _store.All.Single().State.Should().Be(CandidateState.Pending);
        _recorder.Calls.Should().Be(0);
        (await Dispositions().ReassignAsync(candidate.Id, Cand.Reviewer, Caller, CancellationToken.None)).Outcome.Should().Be(DispositionOutcome.AlreadyDone);
    }

    [Fact(DisplayName = "500: reassign to an empty id, or to someone who cannot read the right, is refused (an item must not be handed to a person who cannot see it)")]
    public async Task Reassign_ToSomeoneWhoCannotRead_IsRefused()
    {
        var candidate = await Seed();
        var dispositions = Dispositions();

        foreach (var assignee in new[] { Guid.Empty, Cand.Reviewer })
        {
            var result = await dispositions.ReassignAsync(candidate.Id, assignee, Caller, CancellationToken.None);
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

        var result = await Dispositions().ReassignAsync(done.Id, Cand.Reviewer, Caller, CancellationToken.None);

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
            await dispositions.ReassignAsync(candidate.Id, Cand.Reviewer, Caller, CancellationToken.None),
            await dispositions.DismissAsync(candidate.Id, Caller, Cand.Person, CancellationToken.None),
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
        var dispositions = new CandidateDispositions(_store, _access, new UnavailableCandidateActionRecorder(), _time, NullLogger<CandidateDispositions>.Instance);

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
