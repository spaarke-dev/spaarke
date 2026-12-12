using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Intake;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Intake;

/// <summary>
/// The re-drive marker on an intake run (spaarke-intake-pipeline-r1 task 023, FR-15 b and c): <c>sprk_redrivecount</c> (empty reads as 0)
/// and <c>sprk_lastredriveon</c> are written conditionally on the row version, only for a run that is not finished, and never touch the
/// run's stored state or claim. Real <see cref="IntakeRunStore"/> over <see cref="IntakeRunTestBed"/>'s in-memory Dataverse.
/// </summary>
/// <remarks>Maintain-class (ADR-038, write path): every refusal is checked to have written nothing.</remarks>
public sealed class IntakeRunRedriveMarkerTests
{
    private static int Count(IntakeRunTestBed bed, Guid runId) =>
        bed.Dataverse.Get(IntakeRunStore.RunEntity, runId).GetAttributeValue<int?>(IntakeRunStore.RunRedriveCount) ?? 0;

    private static IEnumerable<WriteRecord> MarkerWrites(IntakeRunTestBed bed) =>
        bed.Dataverse.Writes.Where(w => w.Fields.ContainsKey(IntakeRunStore.RunRedriveCount));

    [Fact]
    public async Task RecordRedrive_OnALiveRun_CountsFromNothingAndStampsTheTime_WithoutTouchingTheStoredState()
    {
        var bed = new IntakeRunTestBed();
        var runId = await bed.CreateRunAsync();
        var stateBefore = bed.Dataverse.Get(IntakeRunStore.RunEntity, runId).GetAttributeValue<string>(IntakeRunStore.RunState);
        bed.Time.Advance(TimeSpan.FromMinutes(5));

        var first = await bed.Store.RecordRedriveAsync(runId, CancellationToken.None);
        var second = await bed.Store.RecordRedriveAsync(runId, CancellationToken.None);

        first.Should().Be(new IntakeRedriveMark(IntakeRedriveMarkOutcome.Marked, 1), "an empty count reads as 0");
        second.Should().Be(new IntakeRedriveMark(IntakeRedriveMarkOutcome.Marked, 2));
        var row = bed.Dataverse.Get(IntakeRunStore.RunEntity, runId);
        row.GetAttributeValue<DateTime?>(IntakeRunStore.RunLastRedrive).Should().Be(bed.Time.GetUtcNow().UtcDateTime);
        row.GetAttributeValue<string>(IntakeRunStore.RunState).Should().Be(stateBefore, "only the two marker columns are written");
        MarkerWrites(bed).Should().OnlyContain(w => w.Fields.Keys.OrderBy(k => k).SequenceEqual(new[] { IntakeRunStore.RunLastRedrive, IntakeRunStore.RunRedriveCount }));
    }

    [Theory]
    [InlineData(ProcessingJobStatus.Completed)]
    [InlineData(ProcessingJobStatus.Failed)]
    [InlineData(ProcessingJobStatus.Cancelled)]
    public async Task RecordRedrive_OnAFinishedRun_IsRefusedAndWritesNothing(ProcessingJobStatus status)
    {
        var bed = new IntakeRunTestBed();
        var runId = await bed.CreateRunAsync();
        var row = bed.Dataverse.Get(IntakeRunStore.RunEntity, runId);
        row[IntakeRunStore.RunStatus] = new OptionSetValue((int)status);
        bed.Dataverse.Seed(row);
        var writes = bed.Dataverse.Writes.Count;

        var mark = await bed.Store.RecordRedriveAsync(runId, CancellationToken.None);

        mark.Outcome.Should().Be(IntakeRedriveMarkOutcome.Terminal);
        bed.Dataverse.Writes.Skip(writes).Should().BeEmpty();
        Count(bed, runId).Should().Be(0);
    }

    [Fact]
    public async Task RecordRedrive_OnAnOfficeRowOrAMissingRow_IsNotFound_AndWritesNothing()
    {
        var bed = new IntakeRunTestBed();
        var office = Guid.Parse("02300000-0000-4000-8000-0000000000f1");
        bed.Dataverse.Seed(new Entity(IntakeRunStore.RunEntity, office)
        {
            [IntakeRunStore.RunJobType] = new OptionSetValue((int)ProcessingJobType.DocumentSave),
            [IntakeRunStore.RunStatus] = new OptionSetValue((int)ProcessingJobStatus.InProgress),
        });

        var officeMark = await bed.Store.RecordRedriveAsync(office, CancellationToken.None);
        var missingMark = await bed.Store.RecordRedriveAsync(Guid.NewGuid(), CancellationToken.None);

        officeMark.Outcome.Should().Be(IntakeRedriveMarkOutcome.NotFound);
        missingMark.Outcome.Should().Be(IntakeRedriveMarkOutcome.NotFound);
        MarkerWrites(bed).Should().BeEmpty();
    }

    [Fact]
    public async Task RecordRedrive_WhenAnotherWriterChangesTheRowOnce_ReadsAgainAndMarksExactlyOnce()
    {
        var bed = new IntakeRunTestBed();
        var runId = await bed.CreateRunAsync();
        var interruptions = 1;
        bed.Dataverse.RunReadGate = () =>
        {
            if (interruptions-- > 0)
            {
                bed.Dataverse.Seed(bed.Dataverse.Get(IntakeRunStore.RunEntity, runId)); // a live delivery wrote: the version moved on
            }

            return Task.CompletedTask;
        };

        var mark = await bed.Store.RecordRedriveAsync(runId, CancellationToken.None);

        mark.Should().Be(new IntakeRedriveMark(IntakeRedriveMarkOutcome.Marked, 1));
        MarkerWrites(bed).Should().ContainSingle();
    }

    [Fact]
    public async Task RecordRedrive_WhenTheRowKeepsChanging_GivesUpWithChanged_AndWritesNothing()
    {
        var bed = new IntakeRunTestBed();
        var runId = await bed.CreateRunAsync();
        bed.Dataverse.RunReadGate = () =>
        {
            bed.Dataverse.Seed(bed.Dataverse.Get(IntakeRunStore.RunEntity, runId));
            return Task.CompletedTask;
        };

        var mark = await bed.Store.RecordRedriveAsync(runId, CancellationToken.None);

        mark.Outcome.Should().Be(IntakeRedriveMarkOutcome.Changed);
        MarkerWrites(bed).Should().BeEmpty();
        Count(bed, runId).Should().Be(0);
    }

    [Fact]
    public async Task RecordRedrive_WhenTheRunFinishesWhileTheMarkerIsRetried_IsRefusedAsTerminal()
    {
        var bed = new IntakeRunTestBed();
        var runId = await bed.CreateRunAsync();
        var interruptions = 1;
        bed.Dataverse.RunReadGate = () =>
        {
            if (interruptions-- > 0)
            {
                var row = bed.Dataverse.Get(IntakeRunStore.RunEntity, runId);
                row[IntakeRunStore.RunStatus] = new OptionSetValue((int)ProcessingJobStatus.Completed);
                bed.Dataverse.Seed(row);
            }

            return Task.CompletedTask;
        };

        var mark = await bed.Store.RecordRedriveAsync(runId, CancellationToken.None);

        mark.Outcome.Should().Be(IntakeRedriveMarkOutcome.Terminal, "the terminal check is repeated on every re-read");
        MarkerWrites(bed).Should().BeEmpty();
    }
}
