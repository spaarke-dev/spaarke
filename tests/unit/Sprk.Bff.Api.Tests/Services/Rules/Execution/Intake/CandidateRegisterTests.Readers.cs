using System.Runtime.CompilerServices;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Onboarding;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Services.Notifications;
using Sprk.Bff.Api.Services.Office;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Tests.Services.Rules.Intake.Gate;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Intake;

// Task 500b: a register entry is a row of a table other features read too. Each of their readers passes it over, and no reconciler takes the table.
public sealed partial class CandidateRegisterTests
{
    private static readonly string Someone = Guid.NewGuid().ToString("D");

    private async Task<Entity> AnEntryAsync()
    {
        var candidate = await SeedAsync(entry: c => c with { Deleted = true, EventNotTold = true });
        return _world.EntryRowOf(candidate.Id);
    }

    [Fact(DisplayName = "500b must-fire: the job status answers a register entry as not found, whoever asks")]
    public async Task JobStatus_DoesNotShowAnEntry()
    {
        var row = await AnEntryAsync();
        var jobs = new Mock<IProcessingJobService>();
        jobs.Setup(j => j.GetProcessingJobAsync(row.Id, It.IsAny<CancellationToken>())).ReturnsAsync(new ProcessingJobRecord
        {
            Id = row.Id,
            Name = (string)row["sprk_name"],
            JobType = 9,
            Status = 1,
            IdempotencyKey = (string)row["sprk_idempotencykey"],
            Result = (string)row["sprk_result"],
            ErrorCode = (string)row["sprk_errorcode"],
        });
        var service = new OfficeJobStatusService(jobs.Object, new Mock<IJobStatusService>().Object, _world.Clock, NullLogger<OfficeJobStatusService>.Instance);

        (await service.GetAsync(row.Id, Someone, CancellationToken.None)).Should().BeNull();
        jobs.Verify(j => j.GetProcessingJobAsync(row.Id, It.IsAny<CancellationToken>()), Times.Once);
        (await service.GetAsync(row.Id, null, CancellationToken.None))!.CreatedBy.Should().BeNullOrEmpty("the job ownership filter refuses a job without a proven creator");
    }

    [Fact(DisplayName = "500b must-fire: the intake's run list and run reads do not show a register entry; must-not-fire: its own run is listed")]
    public async Task IntakeRuns_DoNotShowAnEntry()
    {
        var row = await AnEntryAsync();
        var store = new IntakeRunStore(
            _world.Mock.Object, new Mock<IRecordOwnershipResolver>().Object, (SignalEvaluationTrigger)RuntimeHelpers.GetUninitializedObject(typeof(SignalEvaluationTrigger)),
            (IntakeStatusNotifier)RuntimeHelpers.GetUninitializedObject(typeof(IntakeStatusNotifier)), _world.Clock, NullLogger<IntakeRunStore>.Instance);

        (await store.ListRunsAsync(null, null, 50, 1, CancellationToken.None)).Runs.Should().BeEmpty();
        (await store.ReadRunAdminAsync(row.Id, CancellationToken.None)).Should().BeNull();

        row["sprk_jobtype"] = new OptionSetValue(7);
        row["sprk_servicerequest"] = new EntityReference("sprk_servicerequest", Guid.NewGuid()); // an intake run names its request
        (await store.ListRunsAsync(null, null, 50, 1, CancellationToken.None)).Runs.Should().ContainSingle("the list reads this table");
    }

    [Fact(DisplayName = "500b must-fire: the onboarding's stage run reads do not take a register entry")]
    public async Task OnboardingRuns_DoNotTakeAnEntry()
    {
        var row = await AnEntryAsync();
        var runs = new ImportBatchStageRuns(_world.Mock.Object, _world.Clock, NullLogger<ImportBatchStageRuns>.Instance);
        row["sprk_currentstage"] = "extract";

        (await runs.FindQueuedAsync(row.Id, Guid.NewGuid(), "extract", CancellationToken.None)).Should().BeNull();
        (await runs.ReadAdoptedAsync(row.Id, Guid.NewGuid(), "extract", CancellationToken.None)).Should().BeNull();
        row.Attributes.Keys.Should().NotContain("sprk_importbatch", "the runs of a batch are listed by it");
    }

    [Fact(DisplayName = "500b must-fire: no reader of rules runs takes a register entry: not the runs of an Action, a run's plan, a confirmation or a closure")]
    public async Task RulesRuns_DoNotTakeAnEntry()
    {
        var row = await AnEntryAsync();
        var candidate = _world.Rows.Single().Id;
        var action = CreateOnlyRecordId.ForCandidateAction(candidate, 1).Value;

        foreach (var id in new[] { Guid.Empty, candidate, action })
        {
            (await _world.Register.FindRunsOfActionAsync(id, CancellationToken.None)).Should().BeEmpty();
            (await _world.Register.ReadPlanAsync(row.Id.ToString("D"), id, Cand.Right, CancellationToken.None)).Plan.Should().BeNull();
        }

        (await _world.Register.ConfirmerOfAsync(candidate.ToString("N"), CancellationToken.None)).Should().BeNull();
        (await _world.Register.ReadClosureAsync(action, Cand.Right, candidate, CancellationToken.None)).Should().BeNull();
        var stored = (await _world.Register.ReadAsync(row.Id, CancellationToken.None))!;
        stored.IsIntact.Should().BeTrue();
        RunRecorder.IsTrustedRunOf(stored, Guid.Empty, Cand.Right, stored.State!.PassKey).Should().BeFalse("its id is not the id of a run of that right");
        RunRecorder.CandidateNamePrefix.Should().NotBe(RunRecorder.ConfirmationNamePrefix).And.NotBe(RunRecorder.ClosureNamePrefix);
    }

    [Fact(DisplayName = "500b must-fire: no reconciler reads the register's table: not the secure children, the repair pass or the core stamps")]
    public void NoReconciler_ReadsTheTable()
    {
        SecureChildLineage.Children.Keys.Should().NotContain(RunRecorder.RunEntity).And.Contain("sprk_event");
        SecureChildLineage.IsRoot(RunRecorder.RunEntity).Should().BeFalse();
        RecordRepairPassJob.ExcludedTables.Should().Contain(RunRecorder.RunEntity);
        CoreAncestorResolver.StampSourceColumns.Keys.Should().NotContain(RunRecorder.RunEntity).And.Contain("sprk_event");
    }
}
