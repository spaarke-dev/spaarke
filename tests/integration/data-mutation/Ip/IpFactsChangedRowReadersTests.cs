using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Onboarding;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Ai.DurableWorkflows.Runner;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Tests.Integration.DataMutation.DurableRuns;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1 (PCT filing date, slice 3): an IP change request (<c>sprk_processingjob</c>, job type 10) is no other reader's row. Here the
/// readers and jobs without a route of their own; the routes: <c>OfficeJobStatusIpFactsChangedContractTests</c>,
/// <c>IntakeRunsAdminEndpointsContractTests</c>, <c>IntakeRunStatusEndpointsContractTests</c>.
/// </summary>
public sealed class IpFactsChangedRowReadersTests
{
    private static readonly Guid RowId = Guid.Parse("0b430000-0000-4000-8000-0000000000e1");
    private readonly Mock<IGenericEntityService> _app = new(MockBehavior.Strict);
    private readonly IpJobRows _rows;

    public IpFactsChangedRowReadersTests()
    {
        _rows = new IpJobRows(_app, Guid.NewGuid());
        _rows.Seed(RowId);
    }

    /// <summary>The jobs that re-own rows, repair owners, shares or stamps, or report rows, each by the tables it walks.</summary>
    public static TheoryData<string, IEnumerable<string>> TablesOfTheOwnershipJobs => new()
    {
        { "SecureChildReconciliationJob, SecureChildShareReconciliationJob (roots)", SecureChildLineage.Roots },
        { "SecureChildReconciliationJob, SecureChildShareReconciliationJob (children)", SecureChildLineage.Children.Keys },
        { "SecureChildReconciliationJob (ordinary roots)", SecureChildReconciliationJob.OrdinaryRootTables },
        { "SecureChildReconciler.ReownOrdinaryRowAsync (TodoAssigneeOwnerReconciliationJob)", SecureChildReconciler.OrdinaryReownTables },
        { "SecureChildReconciler.ReownFiledRootAsync (SecureRootInheritanceJob)", SecureChildReconciler.FiledRootReownTables },
        { "ExternalAccessReconciliationJob (ExternalTeamShareSynchronizer)", ExternalTeamShareSynchronizer.LineageTables },
        { "ChildAccessPermissionReconciler", InheritedAccessPermission.Tables },
        { "DanglingRegardingPairReportJob", RecordContainerResolver.ChildAncestorLinks.WalkedRegardingPairTables.Select(t => t.Table) },
        { "CoreAncestorStampReconciliationJob", CoreAncestorResolver.StampSourceColumns.Keys },
    };

    [Theory]
    [MemberData(nameof(TablesOfTheOwnershipJobs))]
    public void NoOwnershipOrReconcileJob_WalksTheTable(string job, IEnumerable<string> tables)
    {
        tables.Should().NotBeEmpty($"{job} walks something, or this pins nothing");
        tables.Should().NotContain(t => string.Equals(t, IpJobRows.Table, StringComparison.OrdinalIgnoreCase), job);
    }

    [Fact]
    public void TheRepairPass_SkipsTheTable_AndNoAssignCascadeReownsIt()
    {
        RecordRepairPassJob.ExcludedTables.Should().Contain(IpJobRows.Table);
        AssignCascadeChildOwners.IsReownedByCascade(IpJobRows.Table).Should().BeFalse();
    }

    [Fact]
    public void GenericCreateUpdateAndDelete_OfTheTable_StayRefused()
    {
        RecordTableRules.Find(IpJobRows.Table)!.GenericCreateRefused.Should().BeTrue();
        RecordTableRules.RefuseWriterOnlyTableUpdate(IpJobRows.Table).Should().NotBeNull();
        RecordTableRules.RefuseWriterOnlyTableDelete(IpJobRows.Table).Should().NotBeNull();
    }

    [Fact]
    public async Task TheRulesRunStore_DoesNotReadTheRowAsARun()
    {
        var runs = new RunRecorder(_app.Object, Mock.Of<IRecordOwnershipResolver>(), TimeProvider.System, NullLogger<RunRecorder>.Instance);

        await FluentActions.Awaiting(() => runs.ReadAsync(RowId, CancellationToken.None)).Should().ThrowAsync<InvalidOperationException>().WithMessage("*not a rules run*");
    }

    [Fact]
    public async Task TheRulesRunHistory_AsksForItsOwnJobTypeOnly()
    {
        var asked = new List<QueryExpression>();
        _app.Setup(a => a.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == IpJobRows.Table), It.IsAny<CancellationToken>()))
            .Callback((QueryExpression query, CancellationToken _) => asked.Add(query))
            .ReturnsAsync(new EntityCollection());
        var runs = new RunRecorder(_app.Object, Mock.Of<IRecordOwnershipResolver>(), TimeProvider.System, NullLogger<RunRecorder>.Instance);

        await runs.FindRunsOfActionAsync(Guid.NewGuid(), CancellationToken.None);
        await runs.ConfirmerOfAsync("an-intent", CancellationToken.None);

        asked.Should().HaveCount(2).And.OnlyContain(q => AsksForType(q, ProcessingJobType.RulesEvaluation));
    }

    private static bool AsksForType(QueryExpression query, ProcessingJobType type) =>
        query.Criteria.Conditions.Any(c => c.AttributeName == "sprk_jobtype" && c.Operator == ConditionOperator.Equal && Equals(c.Values.Single(), (int)type));

    [Fact]
    public async Task TheOnboardingStageRuns_DoNotTakeTheRow_EvenWhenItNamesTheirBatchAndStage()
    {
        var batch = Guid.NewGuid();
        var row = _rows.Seed(RowId, r =>
        {
            r[ImportBatchStageRuns.BatchColumn] = new EntityReference("sprk_importbatch", batch);
            r[ImportBatchStageRuns.StageColumn] = "load";
            r[ImportBatchStageRuns.IdempotencyKeyColumn] = ImportBatchStageRuns.IdempotencyKeyFor(batch, "load", 1);
            r.RowVersion = "1";
        });
        var runs = new ImportBatchStageRuns(_app.Object, TimeProvider.System, NullLogger<ImportBatchStageRuns>.Instance);

        ImportBatchStageRuns.IsStageRunOf(row, batch, "load", 1).Should().BeFalse();
        (await runs.FindQueuedAsync(RowId, batch, "load", CancellationToken.None)).Should().BeNull();

        row["sprk_jobtype"] = new OptionSetValue(ImportBatchStageRuns.JobType);
        ImportBatchStageRuns.IsStageRunOf(row, batch, "load", 1).Should().BeTrue("the control: only the job type kept it out");
        (await runs.FindQueuedAsync(RowId, batch, "load", CancellationToken.None)).Should().NotBeNull("the control");
    }

    [Fact]
    public async Task TheDurableRunStore_NeverMarksTheRowForARedrive()
    {
        var store = new DurableRunRowStore<DurableRunRowStoreTests.IntakeShapedState>(
            _app.Object, TimeProvider.System, DurableRunRowStoreTests.IntakeShapedState.Codec);

        (await store.RecordRedriveAsync(RowId, CancellationToken.None)).Outcome.Should().Be(DurableRunRedriveOutcome.NotFound);
    }
}
