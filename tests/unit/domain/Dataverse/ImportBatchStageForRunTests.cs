using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.ServiceModel;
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

namespace Sprk.Bff.Api.Tests.Domain.Dataverse;

/// <summary>
/// The extract's own move into Staged (spaarke-data-onboarding-r1 task 031, <c>notes/031-stages-design.md</c> section 2):
/// <see cref="ImportBatchStore.StageForRunAsync"/> refuses what the rule does not allow, one test per reason, writes the status and its
/// time only, on the row version that was read, and returns a time that tells its move from another one. The adopted run it takes comes
/// from the run's row (<see cref="ImportBatchStageRuns.ReadAdoptedAsync"/>). No live Dataverse (ADR-038).
///
/// KEEP path: tests/unit/domain/** (ADR-038 — pure domain logic).
/// </summary>
public class ImportBatchStageForRunTests
{
    private static readonly Guid BatchId = Guid.Parse("03100000-0000-4000-8000-0000000000b1");
    private static readonly Guid RunId = Guid.Parse("03100000-0000-4000-8000-0000000000c1");
    private static readonly Guid Other = Guid.Parse("03100000-0000-4000-8000-0000000000ff");
    private static readonly Guid Person = Guid.Parse("03100000-0000-4000-8000-0000000000a1");
    private static readonly DateTimeOffset Now = new(2026, 12, 26, 9, 30, 15, 700, TimeSpan.Zero);
    private static readonly DateTime NowInSeconds = new(2026, 12, 26, 9, 30, 15, DateTimeKind.Utc);
    private static readonly HashSet<string> Proven = [.. ImportBatchStore.ApprovalColumns];

    private readonly Mock<IGenericEntityService> _entities = new(MockBehavior.Strict);
    private readonly List<(string RowVersion, Dictionary<string, object> Fields)> _updates = [];
    private Exception? _updateFault;

    public ImportBatchStageForRunTests()
    {
        _entities.Setup(e => e.UpdateIfRowVersionMatchesAsync(
                "sprk_importbatch", BatchId, It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns((string _, Guid _, string version, Dictionary<string, object> fields, CancellationToken _) =>
            {
                _updates.Add((version, fields));
                return _updateFault is null ? Task.CompletedTask : Task.FromException(_updateFault);
            });
    }

    private ImportBatchStore Store => new(_entities.Object, new FakeTimeProvider(Now), NullLogger<ImportBatchStore>.Instance);

    private ImportBatchStageRuns Runs => new(_entities.Object, new FakeTimeProvider(Now), NullLogger<ImportBatchStageRuns>.Instance);

    private static Entity BatchRow(ImportBatchStatus? status = ImportBatchStatus.Draft)
    {
        var row = new Entity("sprk_importbatch", BatchId) { RowVersion = "7001" };
        if (status is { } value) row["sprk_batchstatus"] = new OptionSetValue((int)value);
        row["sprk_stagedby"] = new EntityReference("systemuser", Person);
        row["sprk_statuschangedon"] = new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);
        return row;
    }

    private async Task<ImportBatchSnapshot> SnapshotAsync(Entity row)
    {
        _entities.Setup(e => e.RetrieveAsync("sprk_importbatch", BatchId, It.IsAny<string[]>(), It.IsAny<CancellationToken>())).ReturnsAsync(row);
        return (await Store.ReadAsync(BatchId, [ImportBatchStore.ApprovedFallbackTeamColumn], CancellationToken.None))!;
    }

    private static ImportBatchAdoptedRun Run(Guid? batch = null, Guid? person = null) => new(RunId, batch ?? BatchId, person ?? Person);

    private async Task RefusesAsync(ImportBatchSnapshot snapshot, ImportBatchAdoptedRun run, IReadOnlySet<string> proven)
    {
        var result = await Store.StageForRunAsync(snapshot, run, proven, CancellationToken.None);

        result.Outcome.Should().Be(ImportBatchTransitionOutcome.WrongState);
        result.Code.Should().Be("ONBOARDING_BATCH_WRONG_STATE");
        result.StatusChangedOn.Should().BeNull();
        _updates.Should().BeEmpty();
    }

    // ── The move ─────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(ImportBatchStatus.Draft)]
    [InlineData(ImportBatchStatus.Staged)]
    [InlineData(ImportBatchStatus.Validated)]
    public async Task StageForRun_FromAnAllowedStatus_WritesStatusAndTimeOnly_OnTheVersionThatWasRead(ImportBatchStatus from)
    {
        var result = await Store.StageForRunAsync(await SnapshotAsync(BatchRow(from)), Run(), Proven, CancellationToken.None);

        result.Outcome.Should().Be(ImportBatchTransitionOutcome.Applied, "Staged to Staged is a write too: it starts a new extract");
        var (version, fields) = _updates.Should().ContainSingle().Subject;
        version.Should().Be("7001");
        fields.Keys.Should().BeEquivalentTo("sprk_batchstatus", "sprk_statuschangedon");
        ((OptionSetValue)fields["sprk_batchstatus"]).Value.Should().Be((int)ImportBatchStatus.Staged);
        fields["sprk_statuschangedon"].Should().Be(result.StatusChangedOn);
    }

    [Fact]
    public async Task StageForRun_ReturnsTheTimeInWholeSeconds_AsDataverseKeepsIt()
    {
        var result = await Store.StageForRunAsync(await SnapshotAsync(BatchRow()), Run(), Proven, CancellationToken.None);

        result.StatusChangedOn.Should().Be(NowInSeconds);
        result.StatusChangedOn!.Value.Kind.Should().Be(DateTimeKind.Utc);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)] // another machine's clock runs ahead
    public async Task StageForRun_InTheSecondOfTheLastMove_OrBeforeIt_TakesALaterTime(int ahead)
    {
        var row = BatchRow(ImportBatchStatus.Staged);
        row["sprk_statuschangedon"] = NowInSeconds.AddSeconds(ahead);

        var result = await Store.StageForRunAsync(await SnapshotAsync(row), Run(), Proven, CancellationToken.None);

        result.StatusChangedOn.Should().Be(NowInSeconds.AddSeconds(ahead + 1), "two moves never share a time");
    }

    [Fact]
    public async Task StageForRun_WhenTheRowChanged_IsChanged_WithoutATime()
    {
        _updateFault = new DBConcurrencyException("row changed");

        var result = await Store.StageForRunAsync(await SnapshotAsync(BatchRow()), Run(), Proven, CancellationToken.None);

        result.Outcome.Should().Be(ImportBatchTransitionOutcome.Changed);
        result.Code.Should().Be("ONBOARDING_BATCH_CHANGED");
        result.StatusChangedOn.Should().BeNull();
    }

    // ── What it refuses ──────────────────────────────────────────────────────────────────────────────────────────

    public static IEnumerable<object[]> OtherStatuses() =>
        Enum.GetValues<ImportBatchStatus>()
            .Except([ImportBatchStatus.Draft, ImportBatchStatus.Staged, ImportBatchStatus.Validated])
            .Select(status => new object[] { status });

    [Theory]
    [MemberData(nameof(OtherStatuses))]
    public async Task StageForRun_FromAnyOtherStatus_IsRefused(ImportBatchStatus from) =>
        await RefusesAsync(await SnapshotAsync(BatchRow(from)), Run(), Proven);

    [Fact]
    public async Task StageForRun_WithoutAReadableStatus_IsRefused() => await RefusesAsync(await SnapshotAsync(BatchRow(null)), Run(), Proven);

    [Fact]
    public async Task StageForRun_ForARunOfAnotherBatch_IsRefused() => await RefusesAsync(await SnapshotAsync(BatchRow()), Run(batch: Other), Proven);

    [Fact]
    public async Task StageForRun_WhenTheRunHasNoPerson_IsRefused()
    {
        var snapshot = await SnapshotAsync(BatchRow());

        await RefusesAsync(snapshot, new ImportBatchAdoptedRun(RunId, BatchId, null), Proven);
        await RefusesAsync(snapshot, new ImportBatchAdoptedRun(RunId, BatchId, Guid.Empty), Proven);
    }

    [Fact]
    public async Task StageForRun_WhenTheBatchHasNoStager_IsRefused_ThoughTheRunHasNoPersonEither()
    {
        var row = BatchRow();
        row.Attributes.Remove("sprk_stagedby");
        var snapshot = await SnapshotAsync(row);

        await RefusesAsync(snapshot, Run(), Proven);
        await RefusesAsync(snapshot, new ImportBatchAdoptedRun(RunId, BatchId, null), Proven);
    }

    [Fact]
    public async Task StageForRun_WhenBothPersonsAreTheEmptyId_IsRefused()
    {
        var row = BatchRow();
        row["sprk_stagedby"] = new EntityReference("systemuser", Guid.Empty);

        await RefusesAsync(await SnapshotAsync(row), Run(person: Guid.Empty), Proven);
    }

    [Fact]
    public async Task StageForRun_WhenThePersonsDiffer_IsRefused() => await RefusesAsync(await SnapshotAsync(BatchRow()), Run(person: Other), Proven);

    public static IEnumerable<object[]> ApprovalValues() =>
    [
        ["sprk_approvedmappingversion", 4],
        ["sprk_approvedreporthash", "aaaa"],
        ["sprk_approval", new EntityReference("sprk_decisionrecord", Other)],
        ["sprk_triggerpolicyhash", "bbbb"],
        ["sprk_approvedfallbackteam", new EntityReference("team", Other)],
    ];

    [Fact]
    public void ApprovalColumns_AreTheFiveOfTheApproval() =>
        ImportBatchStore.ApprovalColumns.Should().BeEquivalentTo(ApprovalValues().Select(row => (string)row[0]));

    [Theory]
    [MemberData(nameof(ApprovalValues))]
    public async Task StageForRun_WhenAnApprovalColumnHoldsAValue_IsRefused(string column, object value)
    {
        var row = BatchRow(ImportBatchStatus.Staged);
        row[column] = value;

        await RefusesAsync(await SnapshotAsync(row), Run(), Proven);
    }

    [Fact]
    public async Task StageForRun_WhenTheApprovedTeamHoldsAValueThatIsNoTeam_IsRefused()
    {
        var row = BatchRow(ImportBatchStatus.Staged);
        row["sprk_approvedfallbackteam"] = new EntityReference("systemuser", Other);

        await RefusesAsync(await SnapshotAsync(row), Run(), Proven);
    }

    [Fact]
    public async Task StageForRun_WhenTheSnapshotWasReadWithoutTheApprovedTeam_IsRefused_ThoughItsReadIsProven()
    {
        await SnapshotAsync(BatchRow(ImportBatchStatus.Staged));
        var unread = (await Store.ReadAsync(BatchId, null, CancellationToken.None))!;

        await RefusesAsync(unread, Run(), Proven);
    }

    [Theory]
    [MemberData(nameof(ApprovalValues))]
    public async Task StageForRun_WhenTheReadOfAnApprovalColumnIsNotProven_IsRefused(string column, object _) =>
        await RefusesAsync(await SnapshotAsync(BatchRow(ImportBatchStatus.Staged)), Run(), Proven.Where(c => c != column).ToHashSet());

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task StageForRun_WithoutARowVersion_IsRefused(string? version)
    {
        var row = BatchRow();
        row.RowVersion = version;

        await RefusesAsync(await SnapshotAsync(row), Run(), Proven);
    }

    // ── The adopted run ──────────────────────────────────────────────────────────────────────────────────────────

    private static Entity RunRow()
    {
        var row = new Entity("sprk_processingjob", RunId) { RowVersion = "12" };
        row["sprk_jobtype"] = new OptionSetValue(8);
        row["sprk_status"] = new OptionSetValue(1);
        row["sprk_importbatch"] = new EntityReference("sprk_importbatch", BatchId);
        row["sprk_currentstage"] = "extract";
        row["sprk_createdbyperson"] = new EntityReference("systemuser", Person);
        row["sprk_initiatedby"] = new EntityReference("systemuser", Other);
        return row;
    }

    private Task<ImportBatchAdoptedRun?> ReadAdoptedAsync(Entity row, Action<string[]>? asked = null)
    {
        _entities.Setup(e => e.RetrieveAsync("sprk_processingjob", RunId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns((string _, Guid _, string[] columns, CancellationToken _) =>
            {
                asked?.Invoke(columns);
                return Task.FromResult(row);
            });
        return Runs.ReadAdoptedAsync(RunId, BatchId, "extract", CancellationToken.None);
    }

    [Fact]
    public async Task ReadAdopted_GivesTheRowsPerson_AndDoesNotReadTheInitiator()
    {
        string[] columns = [];

        var run = await ReadAdoptedAsync(RunRow(), asked => columns = asked);

        run!.RunId.Should().Be(RunId);
        run.BatchId.Should().Be(BatchId);
        run.PersonId.Should().Be(Person);
        columns.Should().Contain("sprk_createdbyperson").And.NotContain("sprk_initiatedby");
    }

    [Fact]
    public async Task ReadAdopted_WithoutAUser_GivesTheRunWithoutAPerson()
    {
        var hidden = RunRow();
        hidden.Attributes.Remove("sprk_createdbyperson");
        var noUser = RunRow();
        noUser["sprk_createdbyperson"] = new EntityReference("team", Person);

        (await ReadAdoptedAsync(hidden))!.PersonId.Should().BeNull();
        (await ReadAdoptedAsync(noUser))!.PersonId.Should().BeNull();
    }

    public static IEnumerable<object[]> OtherRuns() =>
    [
        ["sprk_jobtype", new OptionSetValue(7)],
        ["sprk_status", new OptionSetValue(0)],
        ["sprk_status", new OptionSetValue(2)],
        ["sprk_status", new OptionSetValue(3)],
        ["sprk_importbatch", new EntityReference("sprk_importbatch", Other)],
        ["sprk_currentstage", "profile"],
    ];

    [Theory]
    [MemberData(nameof(OtherRuns))]
    public async Task ReadAdopted_OfARunThatIsNotTheRunningOneOfThisBatchAndStage_IsNull(string column, object value)
    {
        var row = RunRow();
        row[column] = value;

        (await ReadAdoptedAsync(row)).Should().BeNull();
    }

    [Fact]
    public async Task ReadAdopted_OfAnUnknownRun_IsNull()
    {
        _entities.Setup(e => e.RetrieveAsync("sprk_processingjob", RunId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new FaultException<OrganizationServiceFault>(
                new OrganizationServiceFault { ErrorCode = -2147220969, Message = "does not exist" }, new FaultReason("does not exist")));

        (await Runs.ReadAdoptedAsync(RunId, BatchId, "extract", CancellationToken.None)).Should().BeNull();
    }
}
