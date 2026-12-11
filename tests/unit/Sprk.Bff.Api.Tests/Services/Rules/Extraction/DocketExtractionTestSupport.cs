using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Sprk.Bff.Api.Services.Ai.PublicContracts;

namespace Sprk.Bff.Api.Tests.Services.Rules.Extraction;

/// <summary>Shared builders for the task 506 extraction tests. All text is synthetic (ADR-015, spec A6).</summary>
internal static class DocketExtractionTestSupport
{
    public const string Code = "US.PAT.OA.NONFINAL.MAILED";

    public const string Subject = "FW: letter from the patent office";

    // Adapted from the synthetic DOCKET-INTERPRET example DI-POS-001 (task 507), itself from corpus item NTC-PAT-CTNF-005.
    public const string Body =
        "Hello,\n\nWe received the letter below on January 21, 2026.\n\n---------- Forwarded letter ----------\n\n" +
        "United States Patent and Trademark Office\nOffice Communication\nMail Date: January 19, 2026\nApplication No.: 17/755,427\n" +
        "Claims 1-6 are refused. A reply is expected within three (3) months of January 19, 2026, and no later than six (6) months " +
        "after that date even with paid extensions. Entity status: SMALL.";

    public static IReadOnlyList<DocketSourcePart> Parts() =>
        [new DocketSourcePart("email.subject", Subject), new DocketSourcePart("email.body", Body)];

    public static DocketActionTypeDescriptor ActionType(params DocketFactDeclaration[] facts) =>
        new(Code, "Non-final Office action mailed", "office", facts.Length > 0
            ? facts
            :
            [
                new DocketFactDeclaration("responsePeriod", DocketFactType.Period, Required: true),
                new DocketFactDeclaration("statutoryMax", DocketFactType.Period, Required: false),
            ]);

    public static DocketExtractionRequest Request(IReadOnlyList<DocketSourcePart>? parts = null, DocketActionTypeDescriptor? actionType = null) => new()
    {
        SourceId = Guid.Parse("6f1c2d3e-4b5a-4c6d-8e7f-0a1b2c3d4e5f"),
        SourceKind = DocketSourceKind.Email,
        Parts = parts ?? Parts(),
        ActionType = actionType ?? ActionType(),
        NumberKinds = ["applicationNumber"],
        SentAt = new DateTimeOffset(2026, 1, 21, 19, 14, 0, TimeSpan.Zero),
        TenantId = "tenant-1",
    };

    /// <summary>A DOCKET-EXTRACT output whose every quote is verbatim in <see cref="Body"/>.</summary>
    public static JsonElement GoodOutput(string? extraFacts = null) => ParseJson($$"""
        {
          "baseDateKind": "mailDate", "baseDateValue": "2026-01-19", "baseDateQuote": "Mail Date: January 19, 2026",
          "assetNumberKind": "applicationNumber", "assetNumberNormalised": "17755427", "assetNumberQuote": "Application No.: 17/755,427",
          "facts": [
            { "name": "responsePeriod", "values": ["P3M"], "quote": "within three (3) months of January 19, 2026" },
            { "name": "statutoryMax", "values": ["P6M"], "quote": "no later than six (6) months" }
            {{extraFacts ?? string.Empty}}
          ]
        }
        """);

    public static JsonElement ParseJson(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }
}

/// <summary>Collects every log entry (message, state values and exception text) written through it.</summary>
internal sealed class CapturingLoggerProvider : ILoggerProvider
{
    public ConcurrentQueue<string> Lines { get; } = new();

    public ILogger CreateLogger(string categoryName) => new CapturingLogger(this);

    public void Dispose()
    {
    }

    private sealed class CapturingLogger(CapturingLoggerProvider owner) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var values = state is IEnumerable<KeyValuePair<string, object?>> pairs
                ? string.Join(" | ", pairs.Select(p => $"{p.Key}={p.Value}"))
                : string.Empty;
            owner.Lines.Enqueue($"{logLevel}: {formatter(state, exception)} || {values} || {exception}");
        }
    }
}
