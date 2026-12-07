using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Finance;
using Sprk.Bff.Api.Services.Finance.Submission;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Tests.Services.Signals;
using Xunit;
using static Sprk.Bff.Api.Tests.Services.Finance.ApprovalWorld;

namespace Sprk.Bff.Api.Tests.Services.Finance;

/// <summary>
/// Ebilling-r1 task 199 (EB-D-274): the stored matter and project finance fields refresh when counted spend changes on the server: after an
/// approve once its approve record exists, and after an Approved to Cancelled move. Plus: a parent with no Budget row stores Remaining
/// Budget 0, not -spend.
/// </summary>
/// <remarks>
/// Maintain-class (ADR-038): which verb outcomes refresh, that a refresh fault never changes a verb's answer, the order of the cancel's
/// refresh after its status write (ontology-r1 review point c), and the no-budget remaining budget. The approve runs over
/// <see cref="ApprovalWorld"/> (the REAL approval, line, totals and recorder services); the helper runs over Moq doubles of the Dataverse
/// boundary, with <see cref="FinanceRollupService"/>'s recalculations as the seam.
/// </remarks>
public sealed class FinanceRollupRefreshTests
{
    private static readonly Guid InvoiceId = Guid.NewGuid();
    private static readonly Guid MatterId = Guid.NewGuid();
    private static readonly Guid ProjectId = Guid.NewGuid();

    // ── Approve: which outcomes refresh ──

    [Fact(DisplayName = "199: an approve that answers Approved refreshes the invoice's parents once: after its approve record, with every lock released, on no request token")]
    public async Task Approve_Approved_RefreshesOnce_AfterTheRecord_AndTheLocks()
    {
        var w = new ApprovalWorld();
        w.AddLine(InvoiceLineStatus.Accepted, approved: 100m);
        var recordsAtRefresh = -1;
        var heldAtRefresh = new List<string>();
        var tokenAtRefresh = new CancellationToken(canceled: true);
        w.RefreshParents = (id, token) =>
        {
            recordsAtRefresh = w.ApproveRecords.Count;
            heldAtRefresh.AddRange(w.Locks.Acquired.Where(w.Locks.IsHeld));
            tokenAtRefresh = token;
            w.Refreshes.Add(id);
            return Task.CompletedTask;
        };

        using var request = new CancellationTokenSource();
        var result = await w.Service().ApproveAsync(w.InvoiceId, AliceUser, null, CallerToken, request.Token);

        result.Outcome.Should().Be(ApprovalOutcome.Approved);
        w.Refreshes.Should().Equal(w.InvoiceId);
        recordsAtRefresh.Should().Be(1, "the invoice counts only once its approve record exists (EB-D-208)");
        w.Locks.Acquired.Should().NotBeEmpty("the approve holds its decision and line locks while it writes");
        heldAtRefresh.Should().BeEmpty("the refresh runs after both locks are released");
        tokenAtRefresh.CanBeCanceled.Should().BeFalse("the verb has committed: a client leaving now must not turn the Approved answer into an exception");
    }

    [Fact(DisplayName = "199 (ontology-r1 N1): a refresh delegate that throws still leaves the committed approve Approved, with a Warning carrying ids and the type only")]
    public async Task Approve_RefreshDelegateThrows_StillApproved()
    {
        var w = new ApprovalWorld();
        w.AddLine(InvoiceLineStatus.Accepted, approved: 100m);
        w.RefreshParents = (_, _) => throw new InvalidOperationException("spend 1234.56");

        var result = await w.ApproveAs(AliceUser);

        result.Outcome.Should().Be(ApprovalOutcome.Approved);
        w.Log.Entries.Should().Contain(e => e.Level == LogLevel.Warning && e.Message.Contains(w.InvoiceId.ToString()) && e.Message.Contains(nameof(InvalidOperationException)));
        w.Log.Entries.Should().NotContain(e => e.Message.Contains("1234.56"));
    }

    [Fact(DisplayName = "199: a repeat approve of an approved invoice (AlreadyApproved) refreshes nothing more")]
    public async Task Approve_AlreadyApproved_RefreshesNothingMore()
    {
        var w = new ApprovalWorld();
        w.AddLine(InvoiceLineStatus.Accepted, approved: 100m);
        (await w.ApproveAs(AliceUser)).Outcome.Should().Be(ApprovalOutcome.Approved);

        (await w.ApproveAs(AliceUser)).Outcome.Should().Be(ApprovalOutcome.AlreadyApproved);

        w.Refreshes.Should().Equal(w.InvoiceId);
    }

    [Fact(DisplayName = "199: a refused 014 transition (409) refreshes nothing")]
    public async Task Approve_TransitionRefused_RefreshesNothing()
    {
        var w = new ApprovalWorld();
        w.AddLine(InvoiceLineStatus.Accepted, approved: 100m);
        w.Lifecycle.Setup(l => l.TransitionAsync(w.InvoiceId, InvoiceLifecycleStatus.Approved, It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new InvoiceTransitionResult(InvoiceTransitionOutcome.Refused, InvoiceLifecycleStatus.Approved, InvoiceLifecycleStatus.InReview, "invoice-lifecycle.transition-not-allowed"));

        (await w.ApproveAs(AliceUser)).Outcome.Should().Be(ApprovalOutcome.Conflict);

        w.Refreshes.Should().BeEmpty();
    }

    [Fact(DisplayName = "199: an approve refused before anything is written (no rights to close its Signals, 403) refreshes nothing")]
    public async Task Approve_Refused_RefreshesNothing()
    {
        var w = new ApprovalWorld();
        w.AddLine(InvoiceLineStatus.Accepted, approved: 100m);
        w.AddInvoiceSignal();
        w.Rights = (set, _) => set == "sprk_projects" ? AccessRights.Read | AccessRights.Write : AccessRights.Read | AccessRights.Write | AccessRights.AppendTo;

        (await w.ApproveAs(AliceUser)).Outcome.Should().Be(ApprovalOutcome.Forbidden);

        w.Refreshes.Should().BeEmpty();
    }

    [Fact(DisplayName = "199: an Incomplete approve (status moved, a later step not finished) refreshes, since the invoice may already count; its claimant's finishing repeat refreshes again")]
    public async Task Approve_Incomplete_Refreshes_AndTheFinishingRepeatRefreshesAgain()
    {
        var w = new ApprovalWorld();
        w.AddLine(InvoiceLineStatus.Accepted, approved: 100m);
        var fails = w.AddInvoiceSignal("EB-TOTAL");
        w.CloseFailsOnce[fails] = SignalAutomatedCloseOutcome.ChangedSinceRead;

        (await w.ApproveAs(AliceUser)).Outcome.Should().Be(ApprovalOutcome.Incomplete);
        w.Refreshes.Should().Equal(w.InvoiceId);

        (await w.ApproveAs(AliceUser)).Outcome.Should().Be(ApprovalOutcome.Approved);
        w.Refreshes.Should().Equal(w.InvoiceId, w.InvoiceId);
    }

    [Fact(DisplayName = "199: with the REAL refresh over a Dataverse that fails, the approve still answers exactly what it answers without a refresh")]
    public async Task Approve_RefreshFaults_AnswerUnchanged()
    {
        var w = new ApprovalWorld();
        w.AddLine(InvoiceLineStatus.Accepted, approved: 100m);
        var reads = new Mock<IDataverseService>();
        reads.Setup(r => r.RetrieveAsync(FinanceBaseValues.InvoiceEntity, w.InvoiceId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("Dataverse did not answer"));
        var log = new ApprovalListLogger<FinanceRollupService>();
        w.RefreshParents = Rollup(reads, log).RefreshInvoiceParentsAsync;

        var result = await w.ApproveAs(AliceUser);

        result.Outcome.Should().Be(ApprovalOutcome.Approved);
        result.DecisionRecordId.Should().NotBeNull();
        w.InvoiceStatus.Should().Be(InvoiceStatusCodes.Approved);
        log.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning)
            .Which.Message.Should().Contain(w.InvoiceId.ToString()).And.Contain(nameof(TimeoutException));
    }

    // ── The shared helper ──

    private static FinanceRollupService Rollup(Mock<IDataverseService> reads, ILogger<FinanceRollupService>? log = null) => new(
        reads.Object, new Mock<IFieldMappingDataverseService>().Object, Recorder(), log ?? NullLogger<FinanceRollupService>.Instance);

    private static BillingDecisionRecorder Recorder() => new(new DecisionRecordWriterTests.Harness().Writer,
        Mock.Of<Sprk.Bff.Api.Services.Ai.Membership.IIdentityNormalizationService>(), NullLogger<BillingDecisionRecorder>.Instance);

    /// <summary>The helper with its two recalculations stubbed (they are the existing, separately tested entry points).</summary>
    private static (Mock<FinanceRollupService> Rollup, ApprovalListLogger<FinanceRollupService> Log) Helper(Entity invoice)
    {
        var reads = new Mock<IDataverseService>();
        reads.Setup(r => r.RetrieveAsync(FinanceBaseValues.InvoiceEntity, InvoiceId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(invoice);
        var log = new ApprovalListLogger<FinanceRollupService>();
        var rollup = new Mock<FinanceRollupService>(reads.Object, new Mock<IFieldMappingDataverseService>().Object, Recorder(), log) { CallBase = true };
        rollup.Setup(r => r.RecalculateMatterAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(new RecalculateFinanceResponse());
        rollup.Setup(r => r.RecalculateProjectAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(new RecalculateFinanceResponse());
        return (rollup, log);
    }

    private static Entity Invoice(Guid? matter, Guid? project)
    {
        var invoice = new Entity(FinanceBaseValues.InvoiceEntity, InvoiceId);
        if (matter is { } m) invoice[FinanceBaseValues.MatterEntity] = new EntityReference(FinanceBaseValues.MatterEntity, m);
        if (project is { } p) invoice[FinanceBaseValues.ProjectEntity] = new EntityReference(FinanceBaseValues.ProjectEntity, p);
        return invoice;
    }

    [Fact(DisplayName = "199: an invoice with a matter and a project refreshes both, once each")]
    public async Task Helper_BothParents_RefreshesBoth()
    {
        var (rollup, _) = Helper(Invoice(MatterId, ProjectId));

        await rollup.Object.RefreshInvoiceParentsAsync(InvoiceId, CancellationToken.None);

        rollup.Verify(r => r.RecalculateMatterAsync(MatterId, It.IsAny<CancellationToken>()), Times.Once);
        rollup.Verify(r => r.RecalculateProjectAsync(ProjectId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName = "199: an invoice with no matter and no project refreshes nothing")]
    public async Task Helper_NoParent_RefreshesNothing()
    {
        var (rollup, log) = Helper(Invoice(null, null));

        await rollup.Object.RefreshInvoiceParentsAsync(InvoiceId, CancellationToken.None);

        rollup.Verify(r => r.RecalculateMatterAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        rollup.Verify(r => r.RecalculateProjectAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        log.Entries.Should().NotContain(e => e.Level >= LogLevel.Warning);
    }

    [Fact(DisplayName = "199: a recalculation fault is a Warning with ids and the exception type only, and the other parent is still refreshed")]
    public async Task Helper_RecalculationFaults_WarnsWithIdsOnly_AndGoesOn()
    {
        var (rollup, log) = Helper(Invoice(MatterId, ProjectId));
        rollup.Setup(r => r.RecalculateMatterAsync(MatterId, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("spend 1234.56 could not be written"));

        await rollup.Object.Invoking(r => r.RefreshInvoiceParentsAsync(InvoiceId, CancellationToken.None)).Should().NotThrowAsync();

        rollup.Verify(r => r.RecalculateProjectAsync(ProjectId, It.IsAny<CancellationToken>()), Times.Once);
        var warning = log.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning).Subject.Message;
        warning.Should().Contain(InvoiceId.ToString()).And.Contain(MatterId.ToString()).And.Contain(nameof(InvalidOperationException));
        warning.Should().NotContain("1234.56", "ADR-015: the exception's message (which may carry an amount) is never logged");
    }

    [Fact(DisplayName = "199: an invoice read fault is a Warning and refreshes nothing")]
    public async Task Helper_InvoiceReadFaults_WarnsAndStops()
    {
        var reads = new Mock<IDataverseService>();
        reads.Setup(r => r.RetrieveAsync(FinanceBaseValues.InvoiceEntity, InvoiceId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException());
        var log = new ApprovalListLogger<FinanceRollupService>();

        await Rollup(reads, log).Invoking(r => r.RefreshInvoiceParentsAsync(InvoiceId, CancellationToken.None)).Should().NotThrowAsync();

        log.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning);
    }

    [Fact(DisplayName = "199: the caller's cancellation propagates")]
    public async Task Helper_CallerCancelled_Propagates()
    {
        using var cts = new CancellationTokenSource();
        var (rollup, _) = Helper(Invoice(MatterId, null));
        rollup.Setup(r => r.RecalculateMatterAsync(MatterId, It.IsAny<CancellationToken>()))
            .Returns(() => { cts.Cancel(); throw new OperationCanceledException(cts.Token); });

        await rollup.Object.Invoking(r => r.RefreshInvoiceParentsAsync(InvoiceId, cts.Token)).Should().ThrowAsync<OperationCanceledException>();
    }

    // ── The lifecycle: Approved to Cancelled ──

    private static Dictionary<string, object?> Row(InvoiceLifecycleStatus status) => new()
    {
        ["statuscode"] = (long)InvoiceStatusCodes.StatusCodeOf(status),
        ["versionnumber"] = 7L,
    };

    private static (InvoiceLifecycleService Service, List<string> Order) Lifecycle(InvoiceLifecycleStatus from)
    {
        var order = new List<string>();
        var records = new Mock<IFieldMappingDataverseService>();
        records.Setup(r => r.RetrieveRecordFieldsAsync("sprk_invoice", InvoiceId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Row(from));
        records.Setup(r => r.UpdateRecordFieldsIfUnchangedAsync("sprk_invoice", InvoiceId, It.IsAny<Dictionary<string, object?>>(), 7L, It.IsAny<CancellationToken>()))
            .Callback(() => order.Add("status write"))
            .Returns(Task.CompletedTask);
        var service = new InvoiceLifecycleService(records.Object, NullLogger<InvoiceLifecycleService>.Instance)
        {
            ReviewDetailProbe = ReviewDetailColumnProbe.Fixed(present: true),
            RefreshInvoiceParents = (id, token) =>
            {
                order.Add("refresh " + id + (token.CanBeCanceled ? " (request token)" : ""));
                return Task.CompletedTask;
            },
        };
        return (service, order);
    }

    [Fact(DisplayName = "199 (ontology-r1 c): Approved to Cancelled refreshes the parents AFTER the status write, so the rollup no longer counts it")]
    public async Task Lifecycle_ApprovedToCancelled_RefreshesAfterTheStatusWrite()
    {
        var (service, order) = Lifecycle(InvoiceLifecycleStatus.Approved);

        using var request = new CancellationTokenSource();
        (await service.TransitionAsync(InvoiceId, InvoiceLifecycleStatus.Cancelled, null, request.Token)).Outcome.Should().Be(InvoiceTransitionOutcome.Transitioned);

        order.Should().Equal("status write", "refresh " + InvoiceId);
    }

    [Theory(DisplayName = "199: moves that keep spend counted, or that never counted, refresh nothing")]
    [InlineData(InvoiceLifecycleStatus.Approved, InvoiceLifecycleStatus.SentToAp)]
    [InlineData(InvoiceLifecycleStatus.SentToAp, InvoiceLifecycleStatus.Paid)]
    [InlineData(InvoiceLifecycleStatus.InReview, InvoiceLifecycleStatus.Approved)]
    [InlineData(InvoiceLifecycleStatus.InReview, InvoiceLifecycleStatus.Rejected)]
    [InlineData(InvoiceLifecycleStatus.InReview, InvoiceLifecycleStatus.ReturnedToFirm)]
    [InlineData(InvoiceLifecycleStatus.InReview, InvoiceLifecycleStatus.Cancelled)]
    public async Task Lifecycle_OtherMoves_RefreshNothing(InvoiceLifecycleStatus from, InvoiceLifecycleStatus to)
    {
        var (service, order) = Lifecycle(from);

        (await service.TransitionAsync(InvoiceId, to)).Outcome.Should().Be(InvoiceTransitionOutcome.Transitioned);

        order.Should().Equal("status write");
    }

    [Fact(DisplayName = "199 (ontology-r1 N1): a refresh delegate that throws still leaves the committed Approved to Cancelled move Transitioned, with a Warning")]
    public async Task Lifecycle_RefreshThrows_MoveStillTransitioned()
    {
        var log = new ApprovalListLogger<InvoiceLifecycleService>();
        var records = new Mock<IFieldMappingDataverseService>();
        records.Setup(r => r.RetrieveRecordFieldsAsync("sprk_invoice", InvoiceId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Row(InvoiceLifecycleStatus.Approved));
        var throwing = new InvoiceLifecycleService(records.Object, log)
        {
            ReviewDetailProbe = ReviewDetailColumnProbe.Fixed(present: true),
            RefreshInvoiceParents = (_, _) => throw new InvalidOperationException("spend 1234.56"),
        };

        (await throwing.TransitionAsync(InvoiceId, InvoiceLifecycleStatus.Cancelled)).Outcome.Should().Be(InvoiceTransitionOutcome.Transitioned);

        var warning = log.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning).Subject.Message;
        warning.Should().Contain(InvoiceId.ToString()).And.Contain(nameof(InvalidOperationException)).And.NotContain("1234.56");
    }

    [Fact(DisplayName = "199: a refused Approved to Cancelled (already Cancelled) writes nothing and refreshes nothing")]
    public async Task Lifecycle_AlreadyCancelled_RefreshesNothing()
    {
        var (service, order) = Lifecycle(InvoiceLifecycleStatus.Cancelled);

        (await service.TransitionAsync(InvoiceId, InvoiceLifecycleStatus.Cancelled)).Outcome.Should().Be(InvoiceTransitionOutcome.AlreadyInTarget);

        order.Should().BeEmpty();
    }

    // ── Remaining budget with no Budget row ──

    [Theory(DisplayName = "199: remaining budget is 0 with no Budget row; budget rows that sum to 0 still read as over budget")]
    [InlineData(0, 0, 500, 0)]
    [InlineData(1, 0, 500, -500)]
    [InlineData(2, 1000, 400, 600)]
    [InlineData(1, 1000, 1500, -500)]
    public void RemainingBudget_ByRowCount(int rows, decimal total, decimal spend, decimal expected) =>
        FinanceRollupService.RemainingBudget(new FinanceRollupService.BudgetRead(total, rows), spend).Should().Be(expected);

    [Fact(DisplayName = "199: a matter with counted spend and NO Budget row stores Remaining Budget 0 and utilization 0 (it stored -spend before)")]
    public async Task Recalculate_CountedSpendNoBudgetRow_StoresZeroRemaining()
    {
        var world = new SpendWorld();
        world.Approved(FinanceBaseValues.MatterEntity, MatterId, 700m);
        var writer = new Mock<IFieldMappingDataverseService>();
        var written = new List<Dictionary<string, object?>>();
        writer.Setup(w => w.UpdateExistingRecordFieldsAsync("sprk_matter", MatterId, It.IsAny<Dictionary<string, object?>>(), It.IsAny<CancellationToken>()))
            .Callback<string, Guid, Dictionary<string, object?>, CancellationToken>((_, _, fields, _) => written.Add(fields))
            .Returns(Task.CompletedTask);
        var rollup = new FinanceRollupService(world.Service().Object, writer.Object, Recorder(), NullLogger<FinanceRollupService>.Instance);

        var response = await rollup.RecalculateMatterAsync(MatterId);

        response.TotalSpendToDate.Should().Be(700m);
        response.RemainingBudget.Should().Be(0m);
        response.BudgetUtilizationPercent.Should().Be(0m);
        written[0]["sprk_remainingbudget"].Should().Be(0m);
    }

    [Theory(DisplayName = "199: the FinancialCalculation AI tool reports remaining budget by the same rule: 0 with no Budget row, budget - spend with one")]
    [InlineData(false, 0)]
    [InlineData(true, 300)]
    public async Task FinancialTool_RemainingBudget_FollowsTheSharedRule(bool budgetRow, decimal expected)
    {
        var world = new SpendWorld();
        world.Approved(FinanceBaseValues.MatterEntity, MatterId, 700m);
        if (budgetRow)
        {
            world.Budget(FinanceBaseValues.MatterEntity, MatterId, 1000m);
        }

        var tool = new Sprk.Bff.Api.Services.Finance.Tools.FinancialCalculationToolHandler(world.Service().Object, Recorder(),
            new Mock<Sprk.Bff.Api.Telemetry.FinanceTelemetry>().Object, NullLogger<Sprk.Bff.Api.Services.Finance.Tools.FinancialCalculationToolHandler>.Instance);
        var result = await tool.ExecuteAsync(new Sprk.Bff.Api.Services.Ai.ToolParameters(new Dictionary<string, object> { ["matterId"] = MatterId }), CancellationToken.None);

        result.Success.Should().BeTrue(result.Error);
        using var json = System.Text.Json.JsonDocument.Parse((string)result.Data!);
        json.RootElement.GetProperty("totalSpend").GetDecimal().Should().Be(700m);
        json.RootElement.GetProperty("remainingBudget").GetDecimal().Should().Be(expected, "the stored column and the finance summary give the same figure");
    }
}
