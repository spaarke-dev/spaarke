// Regression test for GitHub #3832 (ebilling-r1 ISS-063, task 198, EB-D-273).
//
// FinanceSummaryService built a matter's summary from the latest sprk_spendsnapshot ToDate row, which nothing writes (task 197 retired
// its job). So GET /api/finance/matters/{id}/summary, the Copilot tool spaarke_get_matter_finance and MatterSummaryWorkflow reported
// "no financial data" for matters with approved invoices. The summary now reads the shared counted-spend reader and the rollup's formulas.

using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Finance;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Services.Finance;
using Sprk.Bff.Api.Tests.Services.Finance;
using Sprk.Bff.Api.Tests.Services.Signals;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.Regression;

/// <summary>
/// #3832: the matter finance summary reports the counted spend the rollup computes (D-103 statuses with the approve record, EB-D-208 /
/// 165b-4), never figures from the retired spend snapshots.
/// </summary>
/// <remarks>
/// Maintain-class (ADR-038, regression): drives the REAL <see cref="FinanceSummaryService.GetSummaryAsync"/> and the REAL
/// <see cref="FinanceRollupService"/> over <see cref="SpendWorld"/>, the in-memory Dataverse the spend readers are tested on (it refuses any
/// table it does not model, so a read of <c>sprk_spendsnapshot</c> or <c>sprk_spendsignal</c> fails). Fail-before: the old service read the
/// snapshot through a <c>ServiceClient</c> unwrap and returned no figures for a matter with counted invoices.
/// </remarks>
public sealed class Issue3832_FinanceSummaryCountedSpendTests
{
    private const string Matter = FinanceBaseValues.MatterEntity;
    private static readonly Guid MatterId = Guid.Parse("3832a0d1-6b0e-4c3a-9a51-0b2d3c4e5f60");

    // Mid-November 2026: the current month is 2026-11, the prior month 2026-10.
    private static readonly DateTimeOffset Now = new(2026, 11, 15, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTime CurrentMonth = new(2026, 11, 5, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime PriorMonth = new(2026, 10, 10, 0, 0, 0, DateTimeKind.Utc);

    private static BillingDecisionRecorder Recorder(DecisionRecordWriterTests.Harness harness) =>
        new(harness.Writer, new Mock<Sprk.Bff.Api.Services.Ai.Membership.IIdentityNormalizationService>().Object,
            NullLogger<BillingDecisionRecorder>.Instance);

    /// <summary>The service over the world. No HttpContext, so no tenant claim and no cache read or write: every call computes.</summary>
    private static FinanceSummaryService Summary(SpendWorld world, DecisionRecordWriterTests.Harness? harness = null) =>
        new(world.Service().Object, Recorder(harness ?? new DecisionRecordWriterTests.Harness()), new Mock<ITenantCache>(MockBehavior.Strict).Object,
            new Mock<IHttpContextAccessor>().Object, Options.Create(new FinanceOptions()), new FakeTimeProvider(Now),
            NullLogger<FinanceSummaryService>.Instance);

    private static async Task<Sprk.Bff.Api.Models.RecalculateFinanceResponse> RollupAsync(SpendWorld world)
    {
        var rollup = new FinanceRollupService(world.Service().Object, new Mock<IFieldMappingDataverseService>().Object,
            Recorder(new DecisionRecordWriterTests.Harness()), NullLogger<FinanceRollupService>.Instance);
        return await rollup.RecalculateMatterAsync(MatterId);
    }

    private static void Dated(Microsoft.Xrm.Sdk.Entity invoice, DateTime date) => invoice[FinanceRollupService.InvoiceDateColumn] = date;

    [Fact]
    public async Task GetSummary_MatterWithCountedInvoices_ReturnsTheRollupsSpendBudgetVarianceAndVelocity()
    {
        var world = new SpendWorld();
        Dated(world.Approved(Matter, MatterId, 1000m, approved: 800m), CurrentMonth);                               // counts its approved total
        Dated(world.Approved(Matter, MatterId, 400m, InvoiceStatusCodes.Paid), PriorMonth);
        Dated(world.Approved(Matter, MatterId, 50m, InvoiceStatusCodes.SentToAp, approved: -250m), CurrentMonth); // credit memo
        world.Budget(Matter, MatterId, 1000m);
        world.Budget(Matter, MatterId, 500m);

        var summary = await Summary(world).GetSummaryAsync(MatterId);
        var rollup = await RollupAsync(world);
        var counted = await FinanceBaseValues.ReadCountedInvoicesAsync(
            world.Service().Object, Matter, [MatterId], SpendWorld.WriterId, CancellationToken.None, [FinanceRollupService.InvoiceDateColumn]);
        var figures = FinanceRollupService.ComputeSpendFigures(counted, Now.UtcDateTime);

        summary.Should().NotBeNull("a matter with counted invoices has financial data");
        summary!.CurrentSpend.Should().Be(rollup.TotalSpendToDate).And.Be(950m, "800 + 400 - 250");
        summary.Budget.Should().Be(rollup.TotalBudget).And.Be(1500m);
        summary.BudgetVariance.Should().Be(rollup.RemainingBudget).And.Be(550m);
        summary.VelocityPct.Should().Be(FinanceBaseValues.AsStoredPercent(FinanceBaseValues.VelocityPercent(figures.CurrentMonthSpend, figures.PriorMonthSpend)!.Value))
            .And.Be(37.5m, "(550 this month - 400 last month) / 400 * 100, the rollup's formula at the same instant");
        summary.ActiveSignals.Should().BeEmpty("no writer feeds spend signals; the retired table is not read");
        summary.RecentInvoices.Should().HaveCount(3);
        world.Reads.Select(q => q.EntityName).Should().NotContain(new[] { "sprk_spendsnapshot", "sprk_spendsignal" });
    }

    [Fact]
    public async Task GetSummary_InReviewHeldAndUnrecordedInvoices_AreNotCounted()
    {
        var world = new SpendWorld();
        world.Approved(Matter, MatterId, 100m);                                                                      // the one counted invoice
        world.Pending(Matter, MatterId, 30m);                                                                        // In Review, not held
        world.OwnSubmission(world.Invoice(Matter, MatterId, 8000m, InvoiceStatusCodes.InReview), kind: "Blocked"); // held
        world.Portion(world.Invoice(Matter, MatterId, 5000m));                                                       // Approved, no approve record
        world.Budget(Matter, MatterId, 1000m);

        var summary = await Summary(world).GetSummaryAsync(MatterId);

        summary.Should().NotBeNull();
        summary!.CurrentSpend.Should().Be(100m, "In Review (held or not) is pending, and an Approved invoice without its approve record is not counted");
        summary.CurrentSpend.Should().Be((await RollupAsync(world)).TotalSpendToDate);
        summary.BudgetVariance.Should().Be(900m);
    }

    [Fact]
    public async Task GetSummary_NothingCountedAndNoBudget_ReturnsNoData()
    {
        var world = new SpendWorld();
        world.Pending(Matter, MatterId, 30m);
        world.OwnSubmission(world.Invoice(Matter, MatterId, 8000m, InvoiceStatusCodes.InReview), kind: "Blocked");
        world.Portion(world.Invoice(Matter, MatterId, 5000m));

        var summary = await Summary(world).GetSummaryAsync(MatterId);

        summary.Should().BeNull("the existing no-data shape: the route answers 404 and the tool finance.summary.not_found");
    }

    // Beyond the named cases (task 198 notes): counted invoices whose spend cannot be decided must not read as "no financial data".
    [Fact]
    public async Task GetSummary_CountedInvoicesAndNoWriterIdentity_ThrowsInsteadOfReportingNoData()
    {
        var world = new SpendWorld();
        world.Approved(Matter, MatterId, 300m);
        var harness = new DecisionRecordWriterTests.Harness { WhoAmIFault = new InvalidOperationException("WhoAmI failed") };

        await FluentActions.Awaiting(() => Summary(world, harness).GetSummaryAsync(MatterId)).Should().ThrowAsync<InvalidOperationException>();
    }

    // ---- review round 1 -------------------------------------------------------------------------------------------------------------------

    // F1: with no Budget row the summary reported Budget 0 and BudgetVariance = -spend, which the Copilot tool reads as "over budget". The
    // service now reports variance 0, the pair the tool reads as "no budget". Driven through the tool's own text, on the real service.
    [Fact]
    public async Task GetSummary_CountedSpendAndNoBudgetRow_ReportsNoBudget_AndTheToolSaysSo()
    {
        var world = new SpendWorld();
        Dated(world.Approved(Matter, MatterId, 300m), CurrentMonth);

        var summary = await Summary(world).GetSummaryAsync(MatterId);

        summary.Should().NotBeNull();
        summary!.CurrentSpend.Should().Be(300m);
        summary.Budget.Should().Be(0m);
        summary.BudgetVariance.Should().Be(0m, "no budget is recorded: the matter is not over budget");
        var text = GetMatterFinanceTool.BuildText(summary, alertsRead: false);
        text.Should().Contain("No budget is recorded for this matter.").And.NotContain("over budget");
    }

    // F1 (the other side): a matter whose spend passes its budget reads as over budget through the tool, from the real service's figures.
    [Fact]
    public async Task GetSummary_SpendAboveTheBudget_TheToolSaysOverBudget()
    {
        var world = new SpendWorld();
        Dated(world.Approved(Matter, MatterId, 300m), CurrentMonth);
        world.Budget(Matter, MatterId, 200m);

        var summary = await Summary(world).GetSummaryAsync(MatterId);

        summary!.BudgetVariance.Should().Be(-100m).And.Be((await RollupAsync(world)).RemainingBudget);
        GetMatterFinanceTool.BuildText(summary, alertsRead: false).Should().Contain("Budget variance: -100.00 (over budget)").And.NotContain("No budget is recorded");
    }

    // Velocity is rounded as the rollup's stored column holds it (FinanceBaseValues.AsStoredPercent), not returned with 26 decimal places.
    [Fact]
    public async Task GetSummary_Velocity_IsRoundedAsTheRollupStoresIt()
    {
        var world = new SpendWorld();
        Dated(world.Approved(Matter, MatterId, 400m), CurrentMonth);
        Dated(world.Approved(Matter, MatterId, 300m), PriorMonth);

        var summary = await Summary(world).GetSummaryAsync(MatterId);

        summary!.VelocityPct.Should().Be(33.33m, "(400 - 300) / 300 * 100 = 33.333..., stored to 2 places")
            .And.Be(FinanceBaseValues.AsStoredPercent(FinanceBaseValues.VelocityPercent(400m, 300m)!.Value));
    }

    // Owner decision 2026-12-07 (EB-D-275), velocity: the rounded figure stays, labelled month to date where a model or a person reads it.
    [Fact]
    public async Task GetSummary_Velocity_TheToolLabelsItMonthToDate()
    {
        var world = new SpendWorld();
        Dated(world.Approved(Matter, MatterId, 400m), CurrentMonth);
        Dated(world.Approved(Matter, MatterId, 300m), PriorMonth);

        var summary = await Summary(world).GetSummaryAsync(MatterId);

        GetMatterFinanceTool.BuildText(summary!, alertsRead: false).Should().Contain("Spend velocity (this month so far vs last month): 33.33%")
            .And.NotContain("month over month");
        GetMatterFinanceTool.Description.Should().Contain("this month so far vs last month");
    }

    // Owner decision 2026-12-07 (EB-D-275), budget-only matters: a budget with no counted invoice is a finance position, spend 0 and the
    // whole budget remaining. Before, it was "no financial data" (null).
    [Fact]
    public async Task GetSummary_BudgetOnly_ReturnsZeroSpendAndTheWholeBudget()
    {
        var world = new SpendWorld();
        world.Budget(Matter, MatterId, 3000m);
        world.Budget(Matter, MatterId, 2000m);

        var summary = await Summary(world).GetSummaryAsync(MatterId);

        summary.Should().NotBeNull("a matter with a budget has a finance position (owner decision 2026-12-07)");
        summary!.CurrentSpend.Should().Be(0m);
        summary.Budget.Should().Be(5000m);
        summary.BudgetVariance.Should().Be(5000m, "nothing is spent yet: the whole budget remains");
        summary.VelocityPct.Should().BeNull("there is no prior-month spend");
        summary.ActiveSignals.Should().BeEmpty();
        summary.RecentInvoices.Should().BeEmpty("the matter has no invoice");
        var text = GetMatterFinanceTool.BuildText(summary, alertsRead: false);
        text.Should().Contain("Current spend: 0.00 of budget 5,000.00").And.Contain("Budget variance: 5,000.00 (under budget)")
            .And.NotContain("No budget is recorded").And.NotContain("Spend velocity");
        GetMatterFinanceTool.Description.Should().Contain("no data until the matter has a budget or an approved invoice");
    }

    // "No counted invoice" includes In Review, held and Approved-without-its-approve-record invoices: with a budget, spend is 0. Recent
    // invoices follow the summary's one rule (the last 5 of the matter, any status), so these three are listed.
    [Fact]
    public async Task GetSummary_BudgetAndOnlyUncountedInvoices_ReturnsZeroSpend()
    {
        var world = new SpendWorld();
        world.Pending(Matter, MatterId, 700m);                                                                       // In Review
        world.OwnSubmission(world.Invoice(Matter, MatterId, 8000m, InvoiceStatusCodes.InReview), kind: "Blocked"); // held
        world.Portion(world.Invoice(Matter, MatterId, 5000m));                                                       // Approved, no approve record
        world.Budget(Matter, MatterId, 5000m);

        var summary = await Summary(world).GetSummaryAsync(MatterId);

        summary.Should().NotBeNull();
        summary!.CurrentSpend.Should().Be(0m, "none of the three is counted");
        summary.CurrentSpend.Should().Be((await RollupAsync(world)).TotalSpendToDate);
        summary.Budget.Should().Be(5000m);
        summary.BudgetVariance.Should().Be(5000m);
        summary.VelocityPct.Should().BeNull();
        summary.RecentInvoices.Should().HaveCount(3, "the recent-invoices list is the matter's last 5 invoices, any status, as for any summary");
    }

    [Fact]
    public async Task GetSummary_InReviewOnlyAndNoBudget_ReturnsNoData()
    {
        var world = new SpendWorld();
        world.Pending(Matter, MatterId, 700m);

        (await Summary(world).GetSummaryAsync(MatterId)).Should().BeNull("In Review spend is pending, not counted, and there is no budget");
    }

    // EB-D-277 (owner, 2026-12-07): the summary service reads no alerts (task 201 reads them as the caller, outside the cached summary). A
    // matter over its budget, from the real service, with no alert read, must not be told it has "0" alerts: the tool says alerts are not
    // available, and the workflow passes no alert list.
    [Fact]
    public async Task GetSummary_OverBudgetWithNoSignalRead_NeverSaysZeroAlerts()
    {
        var world = new SpendWorld();
        Dated(world.Approved(Matter, MatterId, 1500m), CurrentMonth);
        world.Budget(Matter, MatterId, 1000m);

        var summary = await Summary(world).GetSummaryAsync(MatterId);

        summary!.BudgetVariance.Should().Be(-500m);
        summary.ActiveSignals.Should().BeEmpty("the DTO shape is unchanged; the cached summary never holds alerts (task 201)");
        var text = GetMatterFinanceTool.BuildText(summary, alertsRead: false);
        text.Should().Contain("(over budget)").And.Contain("Spend and budget alerts: not available here.")
            .And.NotContain("Active spend signals").And.NotMatchRegex(@"\b0\s+alerts?\b").And.NotContain("alerts: 0").And.NotContain("alerts: none");
        var narrator = Sprk.Bff.Api.Services.Ai.Workflows.MatterSummaryWorkflow.ToOperand(new Sprk.Bff.Api.Services.Ai.Workflows.MatterSummaryWorkflow.MatterSummaryInput(
            new Sprk.Bff.Api.Services.Ai.Workflows.MatterSummaryWorkflow.MatterFacts(),
            Sprk.Bff.Api.Services.Ai.Workflows.MatterSummaryWorkflow.HealthSection.Unavailable,
            Sprk.Bff.Api.Services.Ai.Workflows.MatterSummaryWorkflow.BuildFinance(summary),
            Sprk.Bff.Api.Services.Ai.Workflows.MatterSummaryWorkflow.EventsSection.Unavailable,
            Sprk.Bff.Api.Services.Ai.Workflows.MatterSummaryWorkflow.DocumentsSection.Unavailable));
        narrator.GetProperty("finance").TryGetProperty("activeSignals", out _)
            .Should().BeFalse("the narrator gets no alert list, so it says nothing about alerts");
    }
}
