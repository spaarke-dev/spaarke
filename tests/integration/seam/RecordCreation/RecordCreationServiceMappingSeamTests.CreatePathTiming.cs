using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Seam.RecordCreation;

/// <summary>
/// field-mapping-server-write-path-r1 task 049c (NFR-02, round 2): the create path's step split, reproduced with delayed
/// doubles (every Dataverse round trip, caller and app-only, takes <see cref="RoundTrip"/>), and the three speed-ups pinned:
/// step 3's reads for a NAMED source start beside step 2 (option b); steps 2 and 3 ask each table-metadata read once
/// (option a); step 5's two checks of a mapped row are asked together (option b). Each test also pins that the answer — the
/// records written, the warnings, the refusal and which refusal — is the one the sequential pipeline gave.
/// </summary>
/// <remarks>The split comes from the pipeline's own step lines (<c>stepMs</c>, task 049c). Bounds are in round trips (100 ms
/// each); measured, three runs each way (task-049c-notes.md, "Local before and after" and "Fix round 1"): FieldMapping 326 ms
/// after / 869 ms before, bound 5 round trips (about 1.7 round trips above the measured time, 3.7 below the sequential one);
/// CallerChecks 218 ms after / 327 ms before. Step 5 is pinned WITHOUT a clock, by the gate-double test below: a clock bound
/// half a round trip either side of the measured time failed on a loaded CI runner at 398 ms, above even the sequential time
/// (flake-hunt, #2067), so no wall-clock bound there separates overlapped from sequential. Its time is still written by
/// <c>SPRK_049C_TIMING_OUT</c>. Set
/// <c>SPRK_049C_TIMING_OUT</c> to a file path to write the measured split there.</remarks>
public sealed partial class RecordCreationServiceMappingSeamTests
{
    private static readonly TimeSpan RoundTrip = TimeSpan.FromMilliseconds(100);

    /// <summary>The longest a gate double holds a read for another to be asked (a held read that runs out fails its test).</summary>
    private static readonly TimeSpan HoldLimit = TimeSpan.FromSeconds(3);

    /// <summary>Every round trip delayed: the caller's reads, the probe, the app-only reads and the owner resolver.</summary>
    private StepTimingLogger EveryReadDelayed()
    {
        _user.DelayOf = _ => RoundTrip;
        _probe.Delay = RoundTrip;
        _appOnlyDelay = RoundTrip;
        _ownerDelay = RoundTrip;
        var timings = new StepTimingLogger();
        _logger = timings;
        return timings;
    }

    [Fact]
    public async Task CreatePath_ANamedSourceMappedCreate_WithDelayedReads_OverlapsTheMappingReads_AndAnswersAsTheSequentialRun()
    {
        MatterToEventProfile();
        var request = EventUnder(OrdinaryMatter, mappingSource: ("sprk_matter", OrdinaryMatter));

        // Today's answer: the same create with every double answering at once (each read completes before the next starts).
        var immediate = await Service().CreateAsync(request, AsCaller(), CancellationToken.None);
        var timings = EveryReadDelayed();
        var delayed = await Service().CreateAsync(request, AsCaller(), CancellationToken.None);

        timings.WriteSplitIfAsked(nameof(CreatePath_ANamedSourceMappedCreate_WithDelayedReads_OverlapsTheMappingReads_AndAnswersAsTheSequentialRun));
        immediate.Succeeded.Should().BeTrue(immediate.Refusal?.Detail);
        delayed.Succeeded.Should().BeTrue(delayed.Refusal?.Detail);
        _creates.Should().HaveCount(2);
        _creates[1].Fields.Where(f => f.Key != "sprk_eventid")
            .Select(f => (f.Key, Value: JsonSerializer.Serialize(f.Value)))
            .Should().Equal(_creates[0].Fields.Where(f => f.Key != "sprk_eventid").Select(f => (f.Key, Value: JsonSerializer.Serialize(f.Value))),
                "the same row is written");
        StringOf(_creates[1].Fields, "sprk_AssignedTo@odata.bind").Should().Be($"/contacts({Assignee:D})");
        delayed.Warnings.Should().Equal(immediate.Warnings);
        delayed.MappingWarnings.Should().Equal(immediate.MappingWarnings);
        delayed.Steps.Should().Equal(immediate.Steps, "the same steps, states and notes, in the same order");

        // Step 3 waits only for what is left of its reads after step 2 (they started beside it), then maps: the sequential
        // step was profile, probe, source read, mask, target columns and the merge's three metadata reads (8 round trips).
        timings.Of(RecordCreationStep.FieldMapping).Should().BeLessThan(RoundTrip * 5, timings.Split);

        // Step 5's two checks of the mapped row run together: pinned by ordering, not time, in
        // CreatePath_StepFiveChecks_AreInFlightTogether_TheCallersOwnCheckIsHeldUntilTheMergedChecksFirstRead (see remarks).
        timings.Of(RecordCreationStep.CallerChecks).Should().BePositive("step 5 ran and was timed");
    }

    [Fact]
    public async Task CreatePath_StepFiveChecks_AreInFlightTogether_TheCallersOwnCheckIsHeldUntilTheMergedChecksFirstRead()
    {
        // Ordering, not time (K4): the caller's own check is held at its first read of the matter until the MERGED check -
        // the only one that asks the mapped contact - has a read in flight. Asked one after the other, the merged check would
        // not start until the held read was released, and the hold would run out (the hook waits at most HoldLimit).
        MatterToEventProfile();
        var mergedAsked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var held = 0;
        var releasedByMergedCheck = false;
        _user.BeforeAnswer = async (path, token) =>
        {
            if (!path.Contains("RetrievePrincipalAccess", StringComparison.Ordinal))
                return;
            if (path.Contains(Assignee.ToString("D"), StringComparison.Ordinal))
            {
                mergedAsked.TrySetResult();
                return;
            }

            if (path.Contains(OrdinaryMatter.ToString("D"), StringComparison.Ordinal) && Interlocked.Increment(ref held) == 1)
            {
                var first = await Task.WhenAny(mergedAsked.Task, Task.Delay(HoldLimit, token)).ConfigureAwait(false);
                releasedByMergedCheck = first == mergedAsked.Task;
            }
        };

        var outcome = await Service().CreateAsync(
            EventUnder(OrdinaryMatter, mappingSource: ("sprk_matter", OrdinaryMatter)), AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        releasedByMergedCheck.Should().BeTrue("the merged check was asked while the caller's own check was still in flight");
    }

    [Fact]
    public async Task CreatePath_WhenTheCallersOwnCheckRefuses_TheMergedCheckIsCancelled_AndTheRefusalIsUnchanged()
    {
        // The caller's own value fails AppendTo while the merged check (held at its read of the mapped filing lookup's record) is still in
        // flight: the refusal answers as with no mapping, and the held read sees its token cancelled - not left to finish.
        Profile("sprk_matter", "sprk_event",
            Rule("sprk_matterdescription", "sprk_description", Memo),
            Rule("sprk_primaryproject", "sprk_regardingproject", Lookup));
        _scripted.NoAppendToIn.Add(("contacts", CallersContact));
        var request = EventUnder(OrdinaryMatter, assignedTo: CallersContact, mappingSource: ("sprk_matter", OrdinaryMatter));
        var expected = await Service().CreateAsync(request with { Mapping = null }, AsCaller(), CancellationToken.None);

        var heldRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var mergedReadCancelled = false;
        _user.BeforeAnswer = async (path, token) =>
        {
            if (!path.Contains("RetrievePrincipalAccess", StringComparison.Ordinal)
                || !path.Contains(OtherProject.ToString("D"), StringComparison.Ordinal))
            {
                return;
            }

            heldRead.TrySetResult();
            try
            {
                await Task.Delay(HoldLimit, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                mergedReadCancelled = true;
                throw;
            }
        };

        var outcome = await Service().CreateAsync(request, AsCaller(), CancellationToken.None);

        heldRead.Task.IsCompleted.Should().BeTrue("the merged check was in flight when the caller's own check refused");
        mergedReadCancelled.Should().BeTrue("the merged check's read was cancelled when its answer was not taken");
        outcome.Refusal.Should().NotBeNull();
        outcome.Refusal!.Kind.Should().Be(expected.Refusal!.Kind);
        outcome.Refusal.Code.Should().Be(expected.Refusal.Code);
        outcome.Refusal.Detail.Should().Be(expected.Refusal.Detail);
        Problem(outcome, "sprk_event").Status.Should().Be(StatusCodes.Status404NotFound);
        _creates.Should().BeEmpty();
    }

    [Fact]
    public async Task CreatePath_StepsTwoAndThree_AskEachTableMetadataReadOnce_ButEveryAccessQuestionIsAskedAgain()
    {
        MatterToEventProfile();

        var outcome = await Service().CreateAsync(
            EventUnder(OrdinaryMatter, mappingSource: ("sprk_matter", OrdinaryMatter)), AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        _user.Paths.Count(p => p.Contains("ManyToOneRelationships", StringComparison.Ordinal)
                               && p.Contains("'sprk_event'", StringComparison.Ordinal))
            .Should().Be(1, "step 3's merge takes step 2's answer for the table's relationships");
        _user.Paths.Count(p => p == "EntityDefinitions(LogicalName='sprk_matter')?$select=EntitySetName")
            .Should().Be(1, "and for the matter's entity set");
        _user.Paths.Count(p => p == "EntityDefinitions(LogicalName='contact')?$select=EntitySetName")
            .Should().Be(1, "a table step 2 never read is read once, by step 3");
        _user.Paths.Count(p => p.Contains("RetrievePrincipalAccess", StringComparison.Ordinal)
                               && p.Contains(OrdinaryMatter.ToString("D"), StringComparison.Ordinal))
            .Should().BeGreaterThan(1, "AppendTo on the matter is asked in each check, never remembered (ADR-009)");
    }

    [Fact]
    public async Task CreatePath_TwoChecksWouldFail_TheCallersOwnRefusalAnswers_NeverTheMergedChecksFault()
    {
        // Seeded two-refusal case (NFR-07): the caller's own value fails AppendTo (refused, uniform not-found) and the mapped
        // filing lookup's check faults. The merged check is asked beside the caller's own now; the caller's own still answers,
        // as when the merged check was never asked.
        Profile("sprk_matter", "sprk_event",
            Rule("sprk_matterdescription", "sprk_description", Memo),
            Rule("sprk_primaryproject", "sprk_regardingproject", Lookup));
        _scripted.NoAppendToIn.Add(("contacts", CallersContact));
        var request = EventUnder(OrdinaryMatter, assignedTo: CallersContact, mappingSource: ("sprk_matter", OrdinaryMatter));

        var expected = await Service().CreateAsync(request with { Mapping = null }, AsCaller(), CancellationToken.None);
        EveryReadDelayed();
        _user.ThrowOn = path => path.Contains("RetrievePrincipalAccess", StringComparison.Ordinal)
                                && path.Contains(OtherProject.ToString("D"), StringComparison.Ordinal)
            ? new TimeoutException("access read timed out at 10.0.0.7")
            : null;

        var outcome = await Service().CreateAsync(request, AsCaller(), CancellationToken.None);

        expected.Refusal.Should().NotBeNull();
        outcome.Refusal.Should().NotBeNull();
        outcome.Refusal!.Kind.Should().Be(expected.Refusal!.Kind);
        outcome.Refusal.Code.Should().Be(expected.Refusal.Code);
        outcome.Refusal.Detail.Should().Be(expected.Refusal.Detail);
        Problem(outcome, "sprk_event").Status.Should().Be(Problem(expected, "sprk_event").Status).And.Be(StatusCodes.Status404NotFound);
        _user.Paths.Should().Contain(p => p.Contains("RetrievePrincipalAccess", StringComparison.Ordinal)
                                          && p.Contains(OtherProject.ToString("D"), StringComparison.Ordinal),
            "the merged check was asked (and faulted) beside the caller's own");
        _creates.Should().BeEmpty();
    }

    [Fact]
    public async Task CreatePath_AStepTwoRefusal_AnswersAsBefore_WhileTheEarlyMappingReadsFault_AndNothingIsCreated()
    {
        // Seeded two-failure case: step 2 refuses (the platform's number in the caller's payload) while step 3's early reads
        // fault (the target columns' read). Step 2's refusal answers, exactly as with no mapping asked; the fault is dropped.
        MatterToEventProfile();
        var request = EventUnder(OrdinaryMatter, extra: ("sprk_eventnumber", "EVT-1"), mappingSource: ("sprk_matter", OrdinaryMatter));
        var expected = await Service().CreateAsync(request with { Mapping = null }, AsCaller(), CancellationToken.None);
        EveryReadDelayed();
        // Ordering, not time (K4): step 2's read of the table's relationships is held until the early target-columns read has
        // been asked and has faulted, so the fault has happened before step 2 refuses. (A head start of a few round trips was
        // not enough on a loaded runner: the early read had not been asked when step 2 answered.) The hold waits at most
        // HoldLimit; if the early read is never asked, the hold runs out and the assertion on the paths below fails.
        var earlyReadFaulted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _user.BeforeAnswer = async (path, token) =>
        {
            if (path.Contains("ManyToOneRelationships", StringComparison.Ordinal))
                await Task.WhenAny(earlyReadFaulted.Task, Task.Delay(HoldLimit, token)).ConfigureAwait(false);
            else
                await Task.Delay(RoundTrip, token).ConfigureAwait(false);
        };
        _user.ThrowOn = path =>
        {
            if (!path.Contains("AttributeType", StringComparison.Ordinal))
                return null;
            earlyReadFaulted.TrySetResult();
            return new TimeoutException("metadata read timed out at 10.0.0.9");
        };
        _journal.Clear();
        _user.Paths.Clear();

        var outcome = await Service().CreateAsync(request, AsCaller(), CancellationToken.None);
        int readsWhenAnswered;
        lock (_journal)
            readsWhenAnswered = _user.Paths.Count;

        expected.Refusal!.Code.Should().Be(RecordCreationRefusal.BlockedColumnCode);
        outcome.Refusal.Should().BeEquivalentTo(expected.Refusal);
        outcome.Steps.Should().Equal(expected.Steps, "refused at step 2, recorded the same; step 3 never ran");
        _journal.Should().Contain("profile", "the early mapping reads ran beside step 2");
        _user.Paths.Should().Contain(p => p.Contains("AttributeType", StringComparison.Ordinal),
            "the early target-columns read was asked, and faulted, before step 2 refused");
        _creates.Should().BeEmpty();
        _journal.Should().NotContain(["owner", "create"]);

        // Nothing of the early reads runs after the answer: they were cancelled and awaited.
        await Task.Delay(RoundTrip * 3);
        lock (_journal)
            _user.Paths.Count.Should().Be(readsWhenAnswered, "no read is made after the create answered");
    }

    [Fact]
    public async Task CreatePath_AStepTwoRefusal_AnswersAsBefore_WhileTheCallersReadProbeIsHeldInFlight_AndNoSourceIsReadAppOnly()
    {
        // UAC-r2 condition A2: step 2 refuses while the FR-04 Read-as-caller probe on the named source is still in flight (held, and
        // it would have ALLOWED). The refusal answers as with no mapping source; the held probe is cancelled and settled, the
        // app-only source read (which only an Allowed probe starts) never starts, and nothing of the cancelled read surfaces.
        MatterToEventProfile();
        var request = EventUnder(OrdinaryMatter, extra: ("sprk_eventnumber", "EVT-1"), mappingSource: ("sprk_matter", OrdinaryMatter));
        var expected = await Service().CreateAsync(request with { Mapping = null }, AsCaller(), CancellationToken.None);

        // Control: the probe would allow Read on this matter - the same request without the refused column maps from it, so the
        // app-only source read is what an Allowed probe starts.
        var allowed = await Service().CreateAsync(
            EventUnder(OrdinaryMatter, mappingSource: ("sprk_matter", OrdinaryMatter)), AsCaller(), CancellationToken.None);
        allowed.Succeeded.Should().BeTrue(allowed.Refusal?.Detail);
        _sourceReads.Should().ContainSingle("control: an Allowed probe is followed by the app-only source read");
        _sourceReads.Clear();
        _creates.Clear();
        _journal.Clear();
        _user.Paths.Clear();

        var probeHeld = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var probeCancelled = false;
        var probeReleased = false;
        _probe.BeforeAnswer = async (_, token) =>
        {
            probeHeld.TrySetResult();
            try
            {
                await Task.Delay(HoldLimit, token).ConfigureAwait(false);
                probeReleased = true; // the hold ran out: not cancelled
            }
            catch (OperationCanceledException)
            {
                probeCancelled = true;
                throw;
            }
        };

        var clock = System.Diagnostics.Stopwatch.StartNew();
        var outcome = await Service().CreateAsync(request, AsCaller(), CancellationToken.None);
        clock.Stop();
        int sourceReadsWhenAnswered;
        lock (_journal)
            sourceReadsWhenAnswered = _sourceReads.Count;
        await Task.Delay(RoundTrip * 3);

        // (a) the same refusal as without a mapping source: status, code, wording.
        expected.Refusal!.Code.Should().Be(RecordCreationRefusal.BlockedColumnCode);
        outcome.Refusal.Should().NotBeNull("the step-2 refusal answered; the held read's cancellation did not replace it");
        outcome.Refusal!.Kind.Should().Be(expected.Refusal.Kind);
        outcome.Refusal.Code.Should().Be(expected.Refusal.Code);
        outcome.Refusal.Detail.Should().Be(expected.Refusal.Detail);
        JsonSerializer.Serialize(Problem(outcome, "sprk_event")).Should().Be(JsonSerializer.Serialize(Problem(expected, "sprk_event")));
        outcome.Steps.Should().Equal(expected.Steps, "refused at step 2, recorded the same; step 3 never ran");

        // (b) the probe was in flight when step 2 refused, and saw its token cancelled; no app-only source read, then or later.
        probeHeld.Task.IsCompleted.Should().BeTrue("the probe was asked, and held, before step 2 refused");
        probeCancelled.Should().BeTrue("the held probe's token was cancelled when the early reads were not taken");
        probeReleased.Should().BeFalse("the hold was not waited out");
        sourceReadsWhenAnswered.Should().Be(0, "the app-only source read starts only after an Allowed probe: not before the refusal");
        _sourceReads.Should().BeEmpty("and not after it either");
        _journal.Should().NotContain("source-read");

        // (c) nothing created or written.
        _creates.Should().BeEmpty();
        _journal.Should().NotContain(["owner", "create"]);

        // (d) nothing of the cancelled read surfaced as a different answer (a 5xx, a 429, another code).
        var status = Problem(outcome, "sprk_event").Status;
        status.Should().Be(Problem(expected, "sprk_event").Status);
        status.Should().BeLessThan(StatusCodes.Status500InternalServerError).And.NotBe(StatusCodes.Status429TooManyRequests);

        // (e) the call did not wait out the hold.
        clock.Elapsed.Should().BeLessThan(HoldLimit / 2, "the create answered long before the held probe's hold would have run out");
    }

    [Fact]
    public async Task CreatePath_AStepTwoRefusal_StartsNoAppOnlySourceRead_EvenWhenTheProbeIgnoresCancellation_AndAnswersAllowed()
    {
        // UAC-r2 condition A2, the case fix round 2 left open: a probe that does not observe its token (it waits for the
        // cancellation, then answers Allowed anyway). The app-only source read must still not start: the read checks the token
        // between the probe's answer and the app-only retrieve.
        MatterToEventProfile();
        var request = EventUnder(OrdinaryMatter, extra: ("sprk_eventnumber", "EVT-1"), mappingSource: ("sprk_matter", OrdinaryMatter));
        var expected = await Service().CreateAsync(request with { Mapping = null }, AsCaller(), CancellationToken.None);
        _sourceReads.Clear();
        _creates.Clear();
        _journal.Clear();

        var probeHeld = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var probeSawCancellation = false;
        _probe.BeforeAnswer = async (_, token) =>
        {
            probeHeld.TrySetResult();
            var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using (token.Register(() => cancelled.TrySetResult()))
                await Task.WhenAny(cancelled.Task, Task.Delay(HoldLimit)).ConfigureAwait(false);
            probeSawCancellation = token.IsCancellationRequested;
            // no throw: the probe answers Allowed after its token was cancelled
        };

        var outcome = await Service().CreateAsync(request, AsCaller(), CancellationToken.None);
        await Task.Delay(RoundTrip * 3);

        probeHeld.Task.IsCompleted.Should().BeTrue("the probe was asked, and held, before step 2 refused");
        probeSawCancellation.Should().BeTrue("the probe's token was cancelled when step 2 refused");
        outcome.Refusal.Should().NotBeNull();
        outcome.Refusal!.Kind.Should().Be(expected.Refusal!.Kind);
        outcome.Refusal.Code.Should().Be(expected.Refusal.Code);
        outcome.Refusal.Detail.Should().Be(expected.Refusal.Detail);
        _sourceReads.Should().BeEmpty("an Allowed answer that arrives after cancellation starts no app-only source read");
        _journal.Should().NotContain("source-read");
        _creates.Should().BeEmpty();
    }

    [Fact]
    public async Task CreatePath_ASourceTheCallerMayNotRead_AnswersAsBefore_AndTheTargetColumnsReadBesideItIsCancelled()
    {
        // The target columns' read is asked beside the source's; when the source answers "unavailable" first, that read's
        // answer is never taken: it is cancelled and awaited, so it never runs on after the create has answered.
        MatterToEventProfile();
        _sources[("sprk_matter", DeniedMatter)] = _sources[("sprk_matter", OrdinaryMatter)];
        _rights[DeniedMatter] = AccessRights.Write | AccessRights.AppendTo | AccessRights.Append;
        var request = EventUnder(OrdinaryMatter, mappingSource: ("sprk_matter", DeniedMatter));
        var expected = await Service().CreateAsync(request, AsCaller(), CancellationToken.None);
        EveryReadDelayed();
        _user.DelayOf = path => path.Contains("AttributeType", StringComparison.Ordinal) ? RoundTrip * 15 : RoundTrip;
        _user.Paths.Clear();

        var outcome = await Service().CreateAsync(request, AsCaller(), CancellationToken.None);
        await Task.Delay(RoundTrip * 16);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        outcome.MappingWarnings.Should().Equal(expected.MappingWarnings);
        outcome.MappingWarnings.Should().ContainSingle().Which.Code.Should().Be(RecordCreationWarning.MappingSourceUnavailableCode);
        _sourceReads.Should().BeEmpty("the probe answered first");
        lock (_journal)
            _user.Paths.Should().NotContain(p => p.Contains("AttributeType", StringComparison.Ordinal),
                "the target columns' read was cancelled when the source answered unavailable, never completed after");
    }

    [Fact]
    public async Task CreatePath_WhenTheEarlyMappingReadsFault_NothingIsMapped_AndTheRowIsCreatedWithTheCallersValues()
    {
        // AC5 / NFR-01: a fault in reads that ran beside step 2 is step 3's fault, as before: nothing mapped, one warning.
        MatterToEventProfile();
        EveryReadDelayed();
        _user.ThrowOn = path => path.Contains("AttributeType", StringComparison.Ordinal)
            ? new TimeoutException("metadata read timed out at 10.0.0.9")
            : null;

        var outcome = await Service().CreateAsync(
            EventUnder(OrdinaryMatter, mappingSource: ("sprk_matter", OrdinaryMatter)), AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        outcome.MappingWarnings.Should().ContainSingle().Which.Should().Be(new RecordCreationWarning(
            RecordCreationWarning.MappingUnavailableCode, null, RecordCreationService.MappingFaulted));
        var fields = _creates.Should().ContainSingle().Subject.Fields;
        fields.Should().NotContainKey("sprk_description").And.NotContainKey("sprk_AssignedTo@odata.bind");
        StringOf(fields, "sprk_eventname").Should().Be("Hearing");
    }

    [Fact]
    public async Task CreatePath_WhenACheckBothStepFiveChecksAskFaults_TheCreateIsRefused503_AndNothingIsWritten()
    {
        // AC5 (negative): the two checks run together, and a fault in a read both make still refuses (fail closed).
        MatterToEventProfile();
        EveryReadDelayed();
        _user.ThrowOn = path => path.Contains("RetrievePrincipalAccess", StringComparison.Ordinal)
                                && path.Contains(OrdinaryMatter.ToString("D"), StringComparison.Ordinal)
            ? new TimeoutException("access read timed out at 10.0.0.7")
            : null;

        var outcome = await Service().CreateAsync(
            EventUnder(OrdinaryMatter, mappingSource: ("sprk_matter", OrdinaryMatter)), AsCaller(), CancellationToken.None);

        outcome.Refusal!.Code.Should().Be(RecordCreationRefusal.CheckFailedCode);
        Problem(outcome, "sprk_event").Status.Should().Be(StatusCodes.Status503ServiceUnavailable);
        _creates.Should().BeEmpty();
        _journal.Should().NotContain("create");
    }

    /// <summary>An app-only read's round trip: at once when no delay is set (as before), else after the delay, journaled
    /// under the journal's lock.</summary>
    private Task<T> AppOnlyRoundTrip<T>(Func<Task<T>> answer)
    {
        return _appOnlyDelay > TimeSpan.Zero ? DelayedAsync() : answer();

        async Task<T> DelayedAsync()
        {
            await Task.Delay(_appOnlyDelay).ConfigureAwait(false);
            Task<T> answered;
            lock (_journal)
                answered = answer();
            return await answered.ConfigureAwait(false);
        }
    }

    /// <summary>The pipeline's step lines (<c>[RECORD-CREATE] … step …</c>), kept by step: the last create's split.</summary>
    private sealed class StepTimingLogger : ILogger<RecordCreationService>
    {
        private readonly List<(RecordCreationStep Step, long Ms)> _steps = [];

        public string Split
        {
            get
            {
                lock (_steps)
                    return string.Join(", ", _steps.Select(s => $"{s.Step}={s.Ms}ms"));
            }
        }

        public TimeSpan Of(RecordCreationStep step)
        {
            lock (_steps)
                return TimeSpan.FromMilliseconds(_steps.LastOrDefault(s => s.Step == step).Ms);
        }

        public void WriteSplitIfAsked(string test)
        {
            if (Environment.GetEnvironmentVariable("SPRK_049C_TIMING_OUT") is { Length: > 0 } path)
                File.AppendAllText(path, $"{test}: {Split}{Environment.NewLine}");
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (state is not IReadOnlyList<KeyValuePair<string, object?>> values)
                return;
            var step = values.FirstOrDefault(v => v.Key == "Step").Value;
            var ms = values.FirstOrDefault(v => v.Key == "StepMs").Value;
            if (step is RecordCreationStep named && ms is long elapsed)
            {
                lock (_steps)
                    _steps.Add((named, elapsed));
            }
        }
    }
}
