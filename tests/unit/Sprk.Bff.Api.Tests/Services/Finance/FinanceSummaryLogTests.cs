using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Services.Finance;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Finance;

/// <summary>
/// spaarkeai-mcp-bff-api-r2 task 033 review F4 (NFR-05, ADR-015): the finance summary service, shared by the REST route and the MCP tool,
/// logs ids, counts and outcomes only. A spend amount is never in a log line (a template placeholder, a rendered message or a structured
/// value). Drives <see cref="FinanceSummaryService.GetSummaryAsync"/> on a cache miss, with the Dataverse reads replaced by one seam.
/// </summary>
public class FinanceSummaryLogTests
{
    private const decimal Spend = 12345.67m;
    private const decimal Budget = 98765.43m;
    private const decimal Variance = 86419.76m;

    [Fact]
    public async Task OnACacheMiss_NoLogLine_CarriesASpendBudgetOrVarianceAmount()
    {
        var logger = new CapturingLogger();
        var service = NewService(logger);
        var matterId = Guid.NewGuid();

        var summary = await service.GetSummaryAsync(matterId);

        summary.Should().NotBeNull();
        summary!.CurrentSpend.Should().Be(Spend, "the response is unchanged: the amount is in the body, only the log drops it");
        summary.Budget.Should().Be(Budget);
        summary.BudgetVariance.Should().Be(Variance);
        logger.Lines.Should().NotBeEmpty("the miss path logs its outcome");
        logger.Lines.Should().Contain(l => l.Contains(matterId.ToString()) && l.Contains("CountedInvoices=1") && l.Contains("ActiveSignals=0")
            && l.Contains("RecentInvoices=0"), "the line keeps the id and the counts");
        foreach (var amount in new[] { Spend, Budget, Variance })
        {
            // The amount as a decimal, as a number with and without separators, and as currency in the culture-neutral and en-US forms.
            var forms = new[] { amount.ToString(System.Globalization.CultureInfo.InvariantCulture), amount.ToString("N2", System.Globalization.CultureInfo.InvariantCulture),
                amount.ToString("C", System.Globalization.CultureInfo.InvariantCulture), amount.ToString("C", System.Globalization.CultureInfo.GetCultureInfo("en-US")) };
            foreach (var form in forms)
            {
                logger.Lines.Should().NotContain(l => l.Contains(form), $"NFR-05: no log line carries the amount ('{form}')");
            }
        }

        logger.Lines.Should().NotContain(l => l.Contains("CurrentSpend", StringComparison.OrdinalIgnoreCase), "nor a CurrentSpend field at all");
    }

    private static FinanceSummaryService NewService(ILogger<FinanceSummaryService> logger)
    {
        var cache = new Mock<ITenantCache>();
        cache.Setup(c => c.GetAsync<FinanceSummaryDto>(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((FinanceSummaryDto?)null);
        var http = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("tid", "11111111-2222-4333-8444-555555555555") }, "Test")) };
        var accessor = new Mock<IHttpContextAccessor>();
        accessor.SetupGet(a => a.HttpContext).Returns(http);
        var recorder = new BillingDecisionRecorder(new Sprk.Bff.Api.Tests.Services.Signals.DecisionRecordWriterTests.Harness().Writer,
            new Mock<Sprk.Bff.Api.Services.Ai.Membership.IIdentityNormalizationService>().Object,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<BillingDecisionRecorder>.Instance);
        return new SeededService(new Mock<IDataverseService>().Object, recorder, cache.Object, accessor.Object, Options.Create(new FinanceOptions()),
            TimeProvider.System, logger);
    }

    /// <summary>The service with its one Dataverse seam answering (task 198): one counted invoice carrying the spend, the budget total (one
    /// Budget row) and no recent invoices.</summary>
    private sealed class SeededService(
        IDataverseService dataverse, BillingDecisionRecorder recorder, ITenantCache cache, IHttpContextAccessor accessor, IOptions<FinanceOptions> options,
        TimeProvider time, ILogger<FinanceSummaryService> logger)
        : FinanceSummaryService(dataverse, recorder, cache, accessor, options, time, logger)
    {
        internal override Task<FinanceData> ReadFinanceDataAsync(Guid matterId, CancellationToken ct) =>
            Task.FromResult(new FinanceData(
                [new Microsoft.Xrm.Sdk.Entity(FinanceBaseValues.InvoiceEntity, Guid.NewGuid()) { [FinanceBaseValues.InvoiceApprovedTotal] = new Microsoft.Xrm.Sdk.Money(Spend) }],
                Budget,
                1,
                []));
    }

    /// <summary>Records every line as its rendered message plus each structured value, so an amount is caught however it is logged.</summary>
    private sealed class CapturingLogger : ILogger<FinanceSummaryService>
    {
        public List<string> Lines { get; } = new();

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var values = state is IEnumerable<KeyValuePair<string, object?>> pairs
                ? string.Join(" ", pairs.Select(p => $"{p.Key}={Convert.ToString(p.Value, System.Globalization.CultureInfo.InvariantCulture)}"))
                : string.Empty;
            Lines.Add(formatter(state, exception) + " | " + values);
        }
    }
}
