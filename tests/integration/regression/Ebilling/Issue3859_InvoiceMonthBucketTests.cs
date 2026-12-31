// Regression test for GitHub #3859 (ebilling-r1 ISS-065): the month an invoice's spend is counted in.
//
// The rollup groups by the date part of sprk_invoice.sprk_invoicedate. The column goes from User Local to Date Only
// (docs/data-model/sprk_invoice-date-columns.md) and the code is deployed first, so the month must be the invoice's own
// month in both shapes the SDK can hand over.

using System.Globalization;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.Finance;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.Regression;

/// <summary>
/// #3859: an invoice dated the first or the last day of a month is counted in that month, before and after the column is Date Only.
/// </summary>
/// <remarks>Maintain-class (ADR-038, regression). A conversion to any time zone in either method moves the first of the month to the previous
/// one (or the last to the next) and fails here on a machine whose zone is not UTC; the kinds make it fail for a conversion to UTC as well.</remarks>
public sealed class Issue3859_InvoiceMonthBucketTests
{
    private static readonly DateTime Now = new(2026, 11, 15, 12, 0, 0, DateTimeKind.Utc);

    private static Entity Invoice(string storedDate, DateTimeKind kind, decimal amount) => new("sprk_invoice", Guid.NewGuid())
    {
        [FinanceRollupService.InvoiceDateColumn] =
            DateTime.SpecifyKind(DateTime.Parse(storedDate, CultureInfo.InvariantCulture), kind),
        ["sprk_totalamount"] = new Money(amount),
    };

    [Theory]
    [InlineData(DateTimeKind.Utc, "00:00:00")]         // User Local column, written by the server
    [InlineData(DateTimeKind.Utc, "05:00:00")]         // User Local column, entered on a form in US Central
    [InlineData(DateTimeKind.Unspecified, "00:00:00")] // Date Only column
    public void AnInvoiceOnTheFirstOrLastDayOfAMonth_IsCountedInThatMonth(DateTimeKind kind, string time)
    {
        Entity[] counted =
        [
            Invoice($"2026-10-01 {time}", kind, 100m),
            Invoice($"2026-10-31 {time}", kind, 20m),
            Invoice($"2026-11-01 {time}", kind, 3m),
        ];
        Entity[] pending = [Invoice($"2026-10-01 {time}", kind, 7m), Invoice($"2026-11-01 {time}", kind, 9m)];

        var figures = FinanceRollupService.ComputeSpendFigures(counted, Now);
        var timeline = JsonDocument.Parse(FinanceRollupService.BuildTimelineJson(figures.MonthlyBuckets, pending)).RootElement
            .EnumerateArray()
            .ToDictionary(r => r.GetProperty("month").GetString()!, r => (Spend: r.GetProperty("spend").GetDecimal(), Pending: r.GetProperty("pending").GetDecimal()));

        figures.CurrentMonthSpend.Should().Be(3m, "only the invoice of 1 November is in the current month");
        figures.PriorMonthSpend.Should().Be(120m, "1 and 31 October are both October");
        timeline["2026-09"].Should().Be((0m, 0m), "nothing of 1 October moves back to September");
        timeline["2026-10"].Should().Be((120m, 7m));
        timeline["2026-11"].Should().Be((3m, 9m));
    }
}
