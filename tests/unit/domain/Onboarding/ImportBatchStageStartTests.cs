using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Onboarding;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Onboarding;

/// <summary>
/// What a stage start does to an import batch and its runs (spaarke-data-onboarding-r1 task 042, <c>notes/042-stage-start.md</c>): which stage
/// starts on which status, the one write into Staged, and closing a run. One row in memory that keeps its version; no live Dataverse
/// (ADR-038).
///
/// KEEP path: tests/unit/domain/** (ADR-038 — pure domain logic).
/// </summary>
public class ImportBatchStageStartTests
{
    private static readonly Guid BatchId = Guid.Parse("04200000-0000-4000-8000-0000000000b1");
    private static readonly Guid OtherBatch = Guid.Parse("04200000-0000-4000-8000-0000000000b2");
    private static readonly Guid Person = Guid.Parse("04200000-0000-4000-8000-0000000000a1");
    private static readonly Guid Earlier = Guid.Parse("04200000-0000-4000-8000-0000000000a2");
    private static readonly Guid RunId = ImportBatchStageRuns.RunIdFor(BatchId, "map", 1);
    private static readonly DateTimeOffset Now = new(2026, 12, 30, 10, 0, 0, TimeSpan.Zero);

    private static readonly string[] Cleared =
    [
        "sprk_reporthash", "sprk_mappingversion", "sprk_triggerpolicy", "sprk_triggerpolicyhash", "sprk_approval", "sprk_approvedmappingversion",
        "sprk_approvedreporthash", "sprk_approvedfallbackteam",
    ];

    private sealed record Starter(Guid SystemUserId) : IImportBatchStageStarter;

    /// <summary>One stored row with a version. A write on another version is refused, as Dataverse refuses it.</summary>
    private sealed class Row
    {
        public Row(Entity stored)
        {
            Stored = stored;
            Stored.RowVersion = "1";
            Entities.Setup(e => e.RetrieveAsync(stored.LogicalName, stored.Id, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .Returns(() =>
                {
                    var copy = new Entity(Stored.LogicalName, Stored.Id) { RowVersion = Stored.RowVersion };
                    foreach (var (key, value) in Stored.Attributes) copy[key] = value;
                    AfterRead?.Invoke();
                    return Task.FromResult(copy);
                });
            Entities.Setup(e => e.UpdateIfRowVersionMatchesAsync(
                    stored.LogicalName, stored.Id, It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
                .Returns((string _, Guid _, string version, Dictionary<string, object> fields, CancellationToken _) =>
                {
                    if (Stored.RowVersion != version) return Task.FromException(new DBConcurrencyException());
                    Writes.Add(fields);
                    Change(fields.ToDictionary(f => f.Key, f => f.Value is DBNull ? null : f.Value)!);
                    return AnswerIsLost ? Task.FromException(new DBConcurrencyException()) : Task.CompletedTask;
                });
        }

        public Mock<IGenericEntityService> Entities { get; } = new(MockBehavior.Strict);
        public Entity Stored { get; }
        public List<Dictionary<string, object>> Writes { get; } = [];

        /// <summary>What happens between a read and the next call.</summary>
        public Action? AfterRead { get; set; }

        /// <summary>The write lands, and is then answered as a conflict: the client sent it a second time.</summary>
        public bool AnswerIsLost { get; set; }

        public void Change(IReadOnlyDictionary<string, object?> fields)
        {
            foreach (var (column, value) in fields)
            {
                if (value is null) Stored.Attributes.Remove(column);
                else Stored[column] = value;
            }

            Stored.RowVersion = (int.Parse(Stored.RowVersion!) + 1).ToString();
        }

        public int Status => Stored.GetAttributeValue<OptionSetValue>(Stored.LogicalName == "sprk_importbatch" ? "sprk_batchstatus" : "sprk_status").Value;
    }

    // ── Which stage on which status ────────────────────────────────────────────

    /// <summary>The table of the note, written out: every status and stage that is not here is a wrong state.</summary>
    private static readonly HashSet<(ImportBatchStatus, string)> Startable =
    [
        (ImportBatchStatus.Draft, "extract"),
        (ImportBatchStatus.Staged, "extract"), (ImportBatchStatus.Staged, "profile"), (ImportBatchStatus.Staged, "map"), (ImportBatchStatus.Staged, "validate"),
        (ImportBatchStatus.Validated, "extract"), (ImportBatchStatus.Validated, "map"), (ImportBatchStatus.Validated, "validate"),
        (ImportBatchStatus.Approved, "extract"),
    ];

    [Fact(DisplayName = "042: each stage starts on the statuses of the table, and on no other")]
    public void Check_IsTheTable()
    {
        foreach (var status in Enum.GetValues<ImportBatchStatus>())
        {
            foreach (var stage in new[] { "extract", "profile", "map", "validate" })
            {
                ImportBatchStageStarts.Check(stage, status, voidApproval: true).Should().Be(
                    Startable.Contains((status, stage)) ? ImportBatchStageStartCheck.Allowed : ImportBatchStageStartCheck.WrongState, $"{stage} on {status}");
            }
        }

        ImportBatchStageStarts.Check("extract", null, voidApproval: true).Should().Be(ImportBatchStageStartCheck.WrongState);
    }

    [Fact(DisplayName = "042: only an Approved batch asks for the word that the approval may be lost")]
    public void Check_VoidApproval_CountsForAnApprovedBatchOnly()
    {
        ImportBatchStageStarts.Check("extract", ImportBatchStatus.Approved, voidApproval: false).Should().Be(ImportBatchStageStartCheck.WouldVoidTheApproval);
        foreach (var status in Enum.GetValues<ImportBatchStatus>().Where(s => s != ImportBatchStatus.Approved))
        {
            ImportBatchStageStarts.Check("extract", status, voidApproval: true).Should().Be(ImportBatchStageStarts.Check("extract", status, voidApproval: false));
        }
    }

    [Theory(DisplayName = "042: another name is no stage, in another case too")]
    [InlineData("load")]
    [InlineData("rollback")]
    [InlineData("noop")]
    [InlineData("Extract")]
    [InlineData("extract ")]
    [InlineData("")]
    [InlineData(null)]
    public void Check_AnotherName_IsUnknown(string? stage) =>
        ImportBatchStageStarts.Check(stage, ImportBatchStatus.Staged, voidApproval: true).Should().Be(ImportBatchStageStartCheck.UnknownStage);

    // ── The write into Staged ──────────────────────────────────────────────────

    private static Row Batch(ImportBatchStatus status, DateTime? changedOn = null) => new(new Entity("sprk_importbatch", BatchId)
    {
        ["sprk_batchstatus"] = new OptionSetValue((int)status),
        ["sprk_statuschangedon"] = changedOn ?? Now.UtcDateTime.AddHours(-1),
        ["sprk_stagedby"] = new EntityReference("systemuser", Earlier),
        ["sprk_reporthash"] = "aaaa",
        ["sprk_mappingversion"] = 4,
        ["sprk_triggerpolicy"] = "{}",
        ["sprk_triggerpolicyhash"] = "bbbb",
        ["sprk_approval"] = new EntityReference("sprk_decisionrecord", Guid.NewGuid()),
        ["sprk_approvedmappingversion"] = 4,
        ["sprk_approvedreporthash"] = "aaaa",
        ["sprk_approvedfallbackteam"] = new EntityReference("team", Guid.NewGuid()),
        ["sprk_fallbackteam"] = new EntityReference("team", Guid.NewGuid()),
        ["sprk_fallbackteamby"] = new EntityReference("systemuser", Earlier),
        ["sprk_triggerpolicyrequest"] = "{\"preset\":\"delta\"}",
        ["sprk_triggerpolicyrequestedby"] = new EntityReference("systemuser", Earlier),
        ["sprk_createdbyperson"] = new EntityReference("systemuser", Earlier),
    });

    private static ImportBatchStore StoreOf(Row row) =>
        new(row.Entities.Object, new FakeTimeProvider(Now), NullLogger<ImportBatchStore>.Instance);

    private static async Task<ImportBatchTransitionResult> StartAsync(Row row, string stage, bool voidApproval = false, Guid? person = null)
    {
        var store = StoreOf(row);
        return await store.StageForStartAsync(
            (await store.ReadAsync(BatchId, null, CancellationToken.None))!, stage, new Starter(person ?? Person), voidApproval, CancellationToken.None);
    }

    [Fact(DisplayName = "042: every start writes the status, its time and the person, and clears the validation and the approval, in one write")]
    public async Task StageForStart_IsOneWrite_TheSameOnEveryStart()
    {
        foreach (var (status, stage) in Startable)
        {
            var row = Batch(status);
            var kept = new[] { "sprk_fallbackteam", "sprk_fallbackteamby", "sprk_triggerpolicyrequest", "sprk_triggerpolicyrequestedby", "sprk_createdbyperson" }
                .ToDictionary(column => column, column => row.Stored[column]);

            var result = await StartAsync(row, stage, voidApproval: true);

            result.Outcome.Should().Be(ImportBatchTransitionOutcome.Applied, $"{stage} on {status}");
            result.From.Should().Be(status);
            var write = row.Writes.Should().ContainSingle().Subject;
            write.Keys.Should().BeEquivalentTo([.. Cleared, "sprk_batchstatus", "sprk_statuschangedon", "sprk_stagedby"]);
            Cleared.Should().OnlyContain(column => write[column] is DBNull);
            row.Status.Should().Be((int)ImportBatchStatus.Staged);
            row.Stored.GetAttributeValue<EntityReference>("sprk_stagedby").Should().Be(new EntityReference("systemuser", Person));
            kept.Should().OnlyContain(column => Equals(row.Stored[column.Key], column.Value));
        }
    }

    [Fact(DisplayName = "042: a start that the table refuses, and an approval nobody gave up, write nothing")]
    public async Task StageForStart_Refused_WritesNothing()
    {
        foreach (var (status, stage) in new[]
                 {
                     (ImportBatchStatus.Approved, "extract"), (ImportBatchStatus.Approved, "map"), (ImportBatchStatus.Draft, "map"),
                     (ImportBatchStatus.Loading, "extract"), (ImportBatchStatus.Staged, "load"),
                 })
        {
            var row = Batch(status);

            var result = await StartAsync(row, stage);

            result.Outcome.Should().Be(ImportBatchTransitionOutcome.WrongState, $"{stage} on {status}");
            row.Writes.Should().BeEmpty();
        }
    }

    [Fact(DisplayName = "042: a batch that changed since it was read is not written")]
    public async Task StageForStart_ALostRace_IsChanged()
    {
        var row = Batch(ImportBatchStatus.Validated);
        row.AfterRead = () => row.Change(new Dictionary<string, object?> { ["sprk_batchstatus"] = new OptionSetValue((int)ImportBatchStatus.Approved) });

        var result = await StartAsync(row, "extract");

        result.Outcome.Should().Be(ImportBatchTransitionOutcome.Changed);
        result.Code.Should().Be("ONBOARDING_BATCH_CHANGED");
        row.Writes.Should().BeEmpty();
        row.Status.Should().Be((int)ImportBatchStatus.Approved);
    }

    [Fact(DisplayName = "042: a conflict that follows this call's own write is a lost race too, though the batch is Staged")]
    public async Task StageForStart_AConflictAfterItsOwnWrite_IsChanged()
    {
        var row = Batch(ImportBatchStatus.Validated);
        row.AnswerIsLost = true;

        (await StartAsync(row, "extract")).Outcome.Should().Be(ImportBatchTransitionOutcome.Changed);

        row.Status.Should().Be((int)ImportBatchStatus.Staged);
    }

    [Fact(DisplayName = "042: nobody as the starter, and a read without a version, are refused before the write")]
    public async Task StageForStart_WithoutAPersonOrAVersion_IsRefused()
    {
        var row = Batch(ImportBatchStatus.Staged);
        await FluentActions.Awaiting(() => StartAsync(row, "map", person: Guid.Empty)).Should().ThrowAsync<ArgumentException>();

        row.Stored.RowVersion = null;
        await FluentActions.Awaiting(() => StartAsync(row, "map")).Should().ThrowAsync<InvalidOperationException>();

        row.Writes.Should().BeEmpty();
    }

    [Theory(DisplayName = "042: the time of the move is in whole seconds and later than the one before")]
    [InlineData(-3600, 0)]
    [InlineData(0, 1)]
    [InlineData(90, 91)]
    public async Task StageForStart_TheTime_IsLaterThanBefore(int beforeSeconds, int expectedSeconds)
    {
        var row = Batch(ImportBatchStatus.Staged, Now.UtcDateTime.AddSeconds(beforeSeconds));

        var result = await StartAsync(row, "map");

        result.StatusChangedOn.Should().Be(Now.UtcDateTime.AddSeconds(expectedSeconds));
        row.Stored["sprk_statuschangedon"].Should().Be(result.StatusChangedOn);
    }

    // ── Closing a run ──────────────────────────────────────────────────────────

    private static Row Run(int? status, bool started = false, string stage = "map")
    {
        var stored = new Entity("sprk_processingjob", RunId)
        {
            ["sprk_importbatch"] = new EntityReference("sprk_importbatch", BatchId),
            ["sprk_jobtype"] = new OptionSetValue(ImportBatchStageRuns.JobType),
            ["sprk_currentstage"] = stage,
        };
        if (status is { } value) stored["sprk_status"] = new OptionSetValue(value);
        if (started) stored["sprk_starteddate"] = Now.UtcDateTime.AddMinutes(-20);
        return new Row(stored);
    }

    private static ImportBatchStageRuns RunsOf(Row row) => new(row.Entities.Object, new FakeTimeProvider(Now), NullLogger<ImportBatchStageRuns>.Instance);

    private static ImportBatchOpenRun OpenOf(Row row, string? version = "1") => new(
        RunId, BatchId, row.Stored.GetAttributeValue<string>("sprk_currentstage"), row.Stored.GetAttributeValue<OptionSetValue>("sprk_status")?.Value,
        Now.UtcDateTime.AddMinutes(-30), row.Stored.GetAttributeValue<DateTime?>("sprk_starteddate"), version);

    private static void IsClosed(Row row, string code)
    {
        row.Status.Should().Be(ImportBatchStageRuns.StatusFailed);
        row.Stored["sprk_errorcode"].Should().Be(code);
        row.Stored["sprk_completeddate"].Should().Be(Now.UtcDateTime);
    }

    [Theory(DisplayName = "042: a Queued run that did not start, and a Running one, are closed with their code")]
    [InlineData(ImportBatchStageRuns.StatusQueued, false)]
    [InlineData(ImportBatchStageRuns.StatusRunning, true)]
    public async Task CloseOpen_ClosesTheRunThatWasRead(int status, bool started)
    {
        var row = Run(status, started);

        (await RunsOf(row).CloseOpenAsync(OpenOf(row), "SOME_CODE", CancellationToken.None)).Should().BeTrue();

        IsClosed(row, "SOME_CODE");
    }

    [Fact(DisplayName = "042: a run that is closed while Queued can no longer be adopted")]
    public async Task CloseOpen_ThenAdopt_IsRefused()
    {
        var row = Run(ImportBatchStageRuns.StatusQueued);
        await RunsOf(row).CloseOpenAsync(OpenOf(row), ImportBatchStageRuns.NeverStartedCode, CancellationToken.None);

        (await RunsOf(row).AdoptAsync(RunId, BatchId, "map", CancellationToken.None)).Succeeded.Should().BeFalse();

        IsClosed(row, "ONBOARDING_STAGE_RUN_NEVER_STARTED");
    }

    [Fact(DisplayName = "042: a run that the job adopted after the read is not closed")]
    public async Task CloseOpen_ARunThatChanged_IsLeft()
    {
        var row = Run(ImportBatchStageRuns.StatusQueued);
        var open = OpenOf(row);
        (await RunsOf(row).AdoptAsync(RunId, BatchId, "map", CancellationToken.None)).Succeeded.Should().BeTrue();

        (await RunsOf(row).CloseOpenAsync(open, "SOME_CODE", CancellationToken.None)).Should().BeFalse();

        row.Status.Should().Be(ImportBatchStageRuns.StatusRunning);
    }

    [Fact(DisplayName = "042: a run of another stage, of an unknown state, or read without a version is not closed")]
    public async Task CloseOpen_WhatItMayNotClose_IsLeft()
    {
        foreach (var (row, version) in new[]
                 {
                     (Run(ImportBatchStageRuns.StatusRunning, started: true, stage: "load"), "1"),
                     (Run(ImportBatchStageRuns.StatusQueued, started: true), "1"),
                     (Run(7), "1"),
                     (Run(null), "1"),
                     (Run(ImportBatchStageRuns.StatusCompleted, started: true), "1"),
                     (Run(ImportBatchStageRuns.StatusRunning, started: true), null),
                 })
        {
            (await RunsOf(row).CloseOpenAsync(OpenOf(row, version), "SOME_CODE", CancellationToken.None)).Should().BeFalse();
            row.Writes.Should().BeEmpty();
        }
    }

    private static Task<ImportBatchRunClose> CloseUnstartedAsync(Row row, Guid? batch = null) =>
        RunsOf(row).CloseUnstartedAsync(RunId, batch ?? BatchId, ImportBatchStageRuns.StartFailedCode, CancellationToken.None);

    [Fact(DisplayName = "042: a run whose start failed is closed")]
    public async Task CloseUnstarted_AQueuedRun_IsClosed()
    {
        var row = Run(ImportBatchStageRuns.StatusQueued);

        (await CloseUnstartedAsync(row)).Should().Be(ImportBatchRunClose.Closed);

        IsClosed(row, "ONBOARDING_STAGE_START_FAILED");
    }

    [Theory(DisplayName = "042: a run that an execution adopted is left, also when it has ended")]
    [InlineData(ImportBatchStageRuns.StatusRunning)]
    [InlineData(ImportBatchStageRuns.StatusCompleted)]
    [InlineData(ImportBatchStageRuns.StatusFailed)]
    public async Task CloseUnstarted_AnAdoptedRun_IsLeft(int status)
    {
        var row = Run(status, started: true);

        (await CloseUnstartedAsync(row)).Should().Be(ImportBatchRunClose.Adopted);

        row.Writes.Should().BeEmpty();
    }

    [Fact(DisplayName = "042: a run that is adopted between the read and the close counts as adopted")]
    public async Task CloseUnstarted_AdoptedMeanwhile_IsAdopted()
    {
        var row = Run(ImportBatchStageRuns.StatusQueued);
        row.AfterRead = () =>
        {
            row.AfterRead = null;
            row.Change(new Dictionary<string, object?>
            {
                ["sprk_status"] = new OptionSetValue(ImportBatchStageRuns.StatusRunning),
                ["sprk_starteddate"] = Now.UtcDateTime,
            });
        };

        (await CloseUnstartedAsync(row)).Should().Be(ImportBatchRunClose.Adopted);

        row.Writes.Should().BeEmpty();
    }

    [Fact(DisplayName = "042: a conflict that follows the close's own write says closed")]
    public async Task CloseUnstarted_AConflictAfterItsOwnWrite_IsClosed()
    {
        var row = Run(ImportBatchStageRuns.StatusQueued);
        row.AnswerIsLost = true;

        (await CloseUnstartedAsync(row)).Should().Be(ImportBatchRunClose.Closed);

        IsClosed(row, "ONBOARDING_STAGE_START_FAILED");
    }

    [Fact(DisplayName = "042: a run of another batch, of an unknown state, or one that keeps changing is not closed")]
    public async Task CloseUnstarted_WhatCannotBeTold_IsNotClosed()
    {
        (await CloseUnstartedAsync(Run(ImportBatchStageRuns.StatusQueued), OtherBatch)).Should().Be(ImportBatchRunClose.NotClosed);
        (await CloseUnstartedAsync(Run(null))).Should().Be(ImportBatchRunClose.NotClosed);
        (await CloseUnstartedAsync(Run(ImportBatchStageRuns.StatusQueued, started: true))).Should().Be(ImportBatchRunClose.NotClosed);

        var busy = Run(ImportBatchStageRuns.StatusQueued);
        busy.AfterRead = () => busy.Change(new Dictionary<string, object?>());
        (await CloseUnstartedAsync(busy)).Should().Be(ImportBatchRunClose.NotClosed);
        busy.Writes.Should().BeEmpty();
    }
}
