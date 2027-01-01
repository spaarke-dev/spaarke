using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Intake.Gate;

/// <summary>
/// spaarke-rules-engine-r1 task 500, adversarial review fixes (F1-1 .. F1-4, F2-1, F2-3): a correction onto another candidate's key, a retried
/// correct that never finished, a stored number read back as a band, a corrected candidate confirmed plain, a fault of the read, an empty person.
/// </summary>
public sealed class CandidateReviewFixTests
{
    private const string OtherCode = "US.PAT.OA.FINAL.MAILED";
    private static readonly System.Security.Claims.ClaimsPrincipal Caller = Cand.User();

    private readonly InMemoryCandidateStore _store = new();
    private readonly FakeCandidateAccess _access = new();
    private readonly FakeActionRecorder _recorder = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 11, 9, 0, 0, TimeSpan.Zero));

    private CandidateDispositions Dispositions(ICandidateAccess? access = null) =>
        new(_store, access ?? _access, _recorder, ClosedDoor.New(), _time, NullLogger<CandidateDispositions>.Instance);

    private async Task<DocketCandidate> Seed(CandidateSignal signal) =>
        (await new CandidateIntake(_store, NullLogger<CandidateIntake>.Instance).SubmitAsync(signal, CancellationToken.None)).Candidate!;

    // ── F1-1 ────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "500 review F1-1: a correction onto the key of ANOTHER candidate is refused; nothing is stored or recorded")]
    public async Task Correct_OntoAnotherCandidatesKey_IsRefused()
    {
        var email = await Seed(Cand.Signal(channel: CandidateChannel.Email, signalRef: "mail-1", code: Cand.Code));
        var feed = await Seed(Cand.Signal(channel: CandidateChannel.OfficeFeed, signalRef: "feed-1", code: OtherCode));
        email.Id.Should().NotBe(feed.Id);
        var replacesBefore = _store.Replaces;

        var result = await Dispositions().CorrectAsync(email.Id, email.Version, new CandidateCorrectionRequest(OtherCode, null, null), Caller, Cand.Person, "c", CancellationToken.None);

        result.Outcome.Should().Be(DispositionOutcome.Refused);
        result.Code.Should().Be(GateCodes.KeyHeld);
        _recorder.Calls.Should().Be(0);
        _store.Replaces.Should().Be(replacesBefore);
        _store.All.Single(c => c.Id == email.Id).State.Should().Be(CandidateState.Pending);
    }

    [Fact(DisplayName = "500 review F1-1: a correction to a key nobody holds still goes through")]
    public async Task Correct_ToAFreeKey_Applies()
    {
        var email = await Seed(Cand.Signal(channel: CandidateChannel.Email, signalRef: "mail-1", code: Cand.Code));

        var result = await Dispositions().CorrectAsync(email.Id, email.Version, new CandidateCorrectionRequest(OtherCode, null, null), Caller, Cand.Person, "c", CancellationToken.None);

        result.Outcome.Should().Be(DispositionOutcome.Applied);
        _store.All.Single().Resolution.ActionTypeCode.Should().Be(OtherCode);
    }

    // ── F1-2 ────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "500 review F1-2: a correct whose recording did not finish is resumed by the same call again: one Action, ends Corrected")]
    public async Task Correct_Retry_ResumesAnUnfinishedRecording()
    {
        var candidate = await Seed(Cand.Signal());
        var request = new CandidateCorrectionRequest(OtherCode, null, null);
        _recorder.Force = new CandidateRecordResult(CandidateRecordState.Unavailable, null, GateCodes.Unavailable);

        var first = await Dispositions().CorrectAsync(candidate.Id, candidate.Version, request, Caller, Cand.Person, "c1", CancellationToken.None);
        first.Outcome.Should().Be(DispositionOutcome.Unavailable);
        _store.All.Single().State.Should().Be(CandidateState.Corrected);
        _store.All.Single().ActionEventId.Should().BeNull();

        _recorder.Force = null;
        var retry = await Dispositions().CorrectAsync(candidate.Id, candidate.Version, request, Caller, Cand.Person, "c2", CancellationToken.None);

        retry.Outcome.Should().Be(DispositionOutcome.Applied);
        retry.ActionEventId.Should().NotBeNull();
        _recorder.Recorded.Should().ContainSingle();
        _store.All.Single().ActionEventId.Should().Be(retry.ActionEventId);
        _store.All.Single().State.Should().Be(CandidateState.Corrected);
    }

    [Fact(DisplayName = "500 review F1-2: a correct repeated after it finished answers the one Action and creates nothing")]
    public async Task Correct_Repeated_AfterItFinished_IsAlreadyDone()
    {
        var candidate = await Seed(Cand.Signal());
        var request = new CandidateCorrectionRequest(OtherCode, null, null);
        var first = await Dispositions().CorrectAsync(candidate.Id, candidate.Version, request, Caller, Cand.Person, "c1", CancellationToken.None);

        var again = await Dispositions().CorrectAsync(candidate.Id, candidate.Version, request, Caller, Cand.Person, "c2", CancellationToken.None);

        again.Outcome.Should().Be(DispositionOutcome.AlreadyDone);
        again.ActionEventId.Should().Be(first.ActionEventId);
        _recorder.Calls.Should().Be(1);
    }

    [Theory(DisplayName = "500b must-fire: a correct with other values than the stored correction finishes the stored one and says its own values were not applied")]
    [InlineData("the type", true)]
    [InlineData("the date", true)]
    [InlineData("a fact", true)]
    [InlineData("the same in small letters", false)]
    [InlineData("one of the stored values", false)]
    public async Task Correct_WithOtherValues_SaysTheEarlierOneStands(string what, bool stands)
    {
        var candidate = await Seed(Cand.Signal());
        var stored = new CandidateCorrectionRequest(OtherCode, new DateOnly(2026, 12, 3), null);
        _recorder.Force = new CandidateRecordResult(CandidateRecordState.Unavailable, null, GateCodes.Unavailable);
        await Dispositions().CorrectAsync(candidate.Id, candidate.Version, stored, Caller, Cand.Person, "c1", CancellationToken.None);
        var second = what switch
        {
            "the type" => stored with { ActionTypeCode = "US.PAT.OA.RESTRICTION.MAILED" },
            "the date" => stored with { OfficeDate = new DateOnly(2026, 12, 4) },
            "a fact" => stored with { Facts = [new ExtractedFact("typedByHand", "2026-12-04")] },
            "the same in small letters" => stored with { ActionTypeCode = OtherCode.ToLowerInvariant() },
            _ => new CandidateCorrectionRequest(null, stored.OfficeDate, null),
        };

        var unfinished = await Dispositions().CorrectAsync(candidate.Id, candidate.Version, second, Caller, Cand.Person, "c2", CancellationToken.None);
        _recorder.Force = null;
        var finished = await Dispositions().CorrectAsync(candidate.Id, candidate.Version, second, Caller, Cand.Person, "c3", CancellationToken.None);
        var repeated = await Dispositions().CorrectAsync(candidate.Id, candidate.Version, second, Caller, Cand.Person, "c4", CancellationToken.None);

        (unfinished.Outcome, finished.Outcome, repeated.Outcome).Should().Be((DispositionOutcome.Unavailable, DispositionOutcome.Applied, DispositionOutcome.AlreadyDone));
        new[] { unfinished, finished, repeated }.Should().OnlyContain(r => r.EarlierCorrectionStands == stands);
        (_store.All.Single().Resolution.ActionTypeCode, _store.All.Single().OfficeDate).Should().Be((OtherCode, new DateOnly(2026, 12, 3)));
    }

    [Theory(DisplayName = "500b must-fire: a repeated correct that drops or doubles a stored fact says its values were not applied; the same facts again do not")]
    [InlineData("a=1,b=2", "a=1,a=1", true)]
    [InlineData("a=1,a=1", "a=1,b=2", true)]
    [InlineData("a=1,b=2", "a=1", true)]
    [InlineData("a=1,b=2", "a=1,b=3", true)]
    [InlineData("a=1,b=2", "b=2,a=1", false)]
    [InlineData("a=1,a=3", "a=1,a=3", false)]
    [InlineData("a=1,a=1", "a=1,a=1", false)]
    public async Task Correct_Repeated_ComparesTheWholeListOfFacts(string first, string second, bool stands)
    {
        static CandidateCorrectionRequest Typed(string facts) =>
            new(null, null, [.. facts.Split(',').Select(f => new ExtractedFact(f[..1], f[2..]))]);
        var candidate = await Seed(Cand.Signal(facts: [new ExtractedFact("a", "0", new GroundingSpan("email:1", 0, 1))]));
        await Dispositions().CorrectAsync(candidate.Id, candidate.Version, Typed(first), Caller, Cand.Person, "c1", CancellationToken.None);

        var again = await Dispositions().CorrectAsync(candidate.Id, candidate.Version, Typed(second), Caller, Cand.Person, "c2", CancellationToken.None);

        (again.Outcome, again.EarlierCorrectionStands).Should().Be((DispositionOutcome.AlreadyDone, stands));
    }

    [Theory(DisplayName = "500b: a repeated correct that names where a value was read is the same only when it names the same place")]
    [InlineData(0, false)]
    [InlineData(5, true)]
    public async Task Correct_Repeated_ComparesTheSpan(int start, bool stands)
    {
        static CandidateCorrectionRequest At(int at) => new(null, null, [new ExtractedFact("a", "1", new GroundingSpan("email:1", at, 1))]);
        var candidate = await Seed(Cand.Signal());
        await Dispositions().CorrectAsync(candidate.Id, candidate.Version, At(0), Caller, Cand.Person, "c1", CancellationToken.None);

        var again = await Dispositions().CorrectAsync(candidate.Id, candidate.Version, At(start), Caller, Cand.Person, "c2", CancellationToken.None);

        (again.Outcome, again.EarlierCorrectionStands).Should().Be((DispositionOutcome.AlreadyDone, stands));
    }

    // ── F1-4 ────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "500 review F1-4: a corrected candidate handed back to Pending and then confirmed plain still ends Corrected")]
    public async Task Confirm_OfACandidateThatCarriesACorrection_EndsCorrected()
    {
        var candidate = await Seed(Cand.Signal());
        _recorder.Force = new CandidateRecordResult(CandidateRecordState.Refused, null, "rules.exec.claim_refused");
        var refused = await Dispositions().CorrectAsync(candidate.Id, candidate.Version, new CandidateCorrectionRequest(OtherCode, null, null), Caller, Cand.Person, "c1", CancellationToken.None);
        refused.Outcome.Should().Be(DispositionOutcome.Refused);
        _store.All.Single().State.Should().Be(CandidateState.Pending);
        _store.All.Single().Correction.Should().NotBeNull();

        _recorder.Force = null;
        var confirmed = await Dispositions().ConfirmAsync(candidate.Id, _store.All.Single().Version, Caller, Cand.Person, "c2", CancellationToken.None);

        confirmed.Outcome.Should().Be(DispositionOutcome.Applied);
        _store.All.Single().State.Should().Be(CandidateState.Corrected);
    }

    // ── F2-3 ────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "500 review F2-3: confirm, correct and dismiss by an empty person are refused before anything is read or written")]
    public async Task EmptyPerson_IsRefused()
    {
        var candidate = await Seed(Cand.Signal());
        var writes = _store.Replaces;
        var dispositions = Dispositions();

        var results = new[]
        {
            await dispositions.ConfirmAsync(candidate.Id, candidate.Version, Caller, Guid.Empty, "c", CancellationToken.None),
            await dispositions.CorrectAsync(candidate.Id, candidate.Version, new CandidateCorrectionRequest(OtherCode, null, null), Caller, Guid.Empty, "c", CancellationToken.None),
            await dispositions.DismissAsync(candidate.Id, candidate.Version, Caller, Guid.Empty, CancellationToken.None),
        };

        results.Should().OnlyContain(r => r.Outcome == DispositionOutcome.Refused && r.Code == GateCodes.CandidateInvalid);
        _store.Replaces.Should().Be(writes);
        _recorder.Calls.Should().Be(0);
        _access.CallerChecks.Should().BeEmpty();
    }

    // ── F2-1 ────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "500 review F2-1: a read whose access check faults with ANY exception shows nothing")]
    public async Task Get_WhenTheAccessCheckFaultsWithAnyException_ShowsNothing()
    {
        var candidate = await Seed(Cand.Signal());

        var shown = await Dispositions(new ThrowingAccess()).GetAsync(candidate.Id, Caller, CancellationToken.None);

        shown.Should().BeNull();
    }

    // ── review: a dismissed candidate and a late copy ───────────────────────

    [Fact(DisplayName = "500 review: a late copy of a DISMISSED candidate only adds its source; the candidate stays dismissed and nothing is recorded")]
    public async Task DismissedCandidate_AbsorbsALateCopyAsASourceOnly()
    {
        var candidate = await Seed(Cand.Signal(channel: CandidateChannel.Email, signalRef: "mail-1"));
        (await Dispositions().DismissAsync(candidate.Id, candidate.Version, Caller, Cand.Person, CancellationToken.None)).Outcome.Should().Be(DispositionOutcome.Applied);

        var late = await new CandidateIntake(_store, NullLogger<CandidateIntake>.Instance)
            .SubmitAsync(Cand.Signal(channel: CandidateChannel.OfficeFeed, signalRef: "feed-9"), CancellationToken.None);

        late.State.Should().Be(IntakeState.Merged);
        var stored = _store.All.Single();
        stored.State.Should().Be(CandidateState.Dismissed);
        stored.Sources.Should().HaveCount(2);
        _recorder.Calls.Should().Be(0);
    }

    private sealed class ThrowingAccess : ICandidateAccess
    {
        public Task<bool> CanCallerReadAsync(Guid rightId, System.Security.Claims.ClaimsPrincipal caller, CancellationToken ct) =>
            throw new InvalidOperationException("resolver fault");

        public Task<IReadOnlyDictionary<Guid, bool?>> CanCallerReadManyAsync(
            IReadOnlyCollection<Guid> rightIds, System.Security.Claims.ClaimsPrincipal caller, CancellationToken ct) => throw new InvalidOperationException("resolver fault");

        public Task<IReadOnlyDictionary<Guid, bool?>> CanCallerReadTasksAsync(
            IReadOnlyCollection<Guid> taskIds, System.Security.Claims.ClaimsPrincipal caller, CancellationToken ct) => throw new InvalidOperationException("resolver fault");

        public Task<bool> CanCallerRecordAsync(Guid rightId, System.Security.Claims.ClaimsPrincipal caller, CancellationToken ct) =>
            throw new InvalidOperationException("resolver fault");

        public Task<IReadOnlyList<Guid>> FindReadableActionsAsync(CandidateKey key, System.Security.Claims.ClaimsPrincipal caller, CancellationToken ct) =>
            throw new InvalidOperationException("resolver fault");

        public Task<bool> CanUserReadAsync(Guid rightId, Guid userId, CancellationToken ct) =>
            throw new InvalidOperationException("resolver fault");
    }
}
