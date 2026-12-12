using FluentAssertions;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Seam.RecordCreation;

/// <summary>
/// DI-010 (#2484): <see cref="RecordCreationService.DecideOnlyAsync"/> with field mapping (<see cref="RecordCreationRequest.Mapping"/>,
/// a NAMED source, so step 3's reads start beside step 2 — task 049c's prefetch). The decision writes nothing, and the prefetch is
/// settled before it answers: taken at step 3 when the decision passes, cancelled and awaited when it refuses first, so no mapping
/// read runs on after the answer.
/// </summary>
public sealed partial class RecordCreationServiceMappingSeamTests
{
    [Fact]
    public async Task DecideOnlyAsync_AMappedCreateThatWouldPass_IsNull_TakesItsMappingReads_AndWritesNothing_Di010()
    {
        MatterToEventProfile();
        var request = EventUnder(OrdinaryMatter, mappingSource: ("sprk_matter", OrdinaryMatter));

        var decided = await Service().DecideOnlyAsync(request, AsCaller(), CancellationToken.None);
        int readsWhenAnswered;
        lock (_journal)
            readsWhenAnswered = _user.Paths.Count + _sourceReads.Count;

        decided.Should().BeNull("every step 1 to 10 passes, mapping included");
        _journal.Should().Contain("profile", "the mapping reads ran");
        _sourceReads.Should().ContainSingle("the prefetched source read was taken at step 3");
        AssertMappedDecideWroteNothing();

        await Task.Delay(RoundTrip * 3);
        lock (_journal)
            (_user.Paths.Count + _sourceReads.Count).Should().Be(readsWhenAnswered, "no mapping read runs after the decision answered");

        // Control: the same request creates.
        (await Service().CreateAsync(request, AsCaller(), CancellationToken.None)).Succeeded.Should().BeTrue();
        _creates.Should().ContainSingle();
    }

    [Fact]
    public async Task DecideOnlyAsync_AStepTwoRefusal_WhileTheMappingPrefetchIsHeld_CancelsAndAwaitsIt_BeforeAnswering_AsTheCreate_Di010()
    {
        // The FR-04 Read-as-caller probe on the named source (the prefetch's first caller read) is held in flight; step 2 refuses a
        // server-owned column. The decision answers the create's refusal only after the prefetch was cancelled and settled.
        MatterToEventProfile();
        var request = EventUnder(OrdinaryMatter, extra: ("sprk_eventnumber", "EVT-1"), mappingSource: ("sprk_matter", OrdinaryMatter));
        var expected = await Service().CreateAsync(request with { Mapping = null }, AsCaller(), CancellationToken.None);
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
        var decided = await Service().DecideOnlyAsync(request, AsCaller(), CancellationToken.None);
        clock.Stop();

        // Settled when the decision answered (DisposeAsync cancelled AND awaited it), not later.
        probeHeld.Task.IsCompleted.Should().BeTrue("the prefetch's probe was asked, and held, before step 2 refused");
        probeCancelled.Should().BeTrue("the held probe's token was cancelled when the decision refused before step 3");
        probeReleased.Should().BeFalse("the hold was not waited out");
        clock.Elapsed.Should().BeLessThan(HoldLimit / 2);

        expected.Refusal!.Code.Should().Be(RecordCreationRefusal.BlockedColumnCode);
        decided.Should().NotBeNull();
        decided!.Kind.Should().Be(expected.Refusal.Kind);
        decided.Code.Should().Be(expected.Refusal.Code);
        decided.Detail.Should().Be(expected.Refusal.Detail);
        _sourceReads.Should().BeEmpty("the app-only source read starts only after an Allowed probe");
        AssertMappedDecideWroteNothing();

        await Task.Delay(RoundTrip * 3);
        _sourceReads.Should().BeEmpty("and not after the answer either");
        probeReleased.Should().BeFalse();
    }

    /// <summary>No write of any kind: no app-only create, no caller write, no restamp.</summary>
    private void AssertMappedDecideWroteNothing()
    {
        _creates.Should().BeEmpty("no app-only create");
        _appOnly.Invocations.Where(i => i.Method.Name == nameof(Spaarke.Dataverse.IFieldMappingDataverseService.UpdateRecordFieldsAsync))
            .Should().BeEmpty();
        _journal.Should().NotContain("create");
        _scripted.Posts.Should().BeEmpty("no write as the caller");
        _stamps.Patches.Should().BeEmpty("no restamp");
    }
}
