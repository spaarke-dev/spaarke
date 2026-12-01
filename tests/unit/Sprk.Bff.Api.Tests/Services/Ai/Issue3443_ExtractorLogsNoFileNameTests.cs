using System.Text;
using FluentAssertions;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MimeKit;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Services.Ai;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Ai;

/// <summary>
/// GitHub #3443: the text extractor logs what kind of file it read (its extension), never the file's name. Files reach the
/// extractor from uploads that are otherwise kept out of the logs, such as a file uploaded only to find similar documents.
/// </summary>
public class Issue3443_ExtractorLogsNoFileNameTests
{
    private const string NamePart = "Acme-Merger-Board-Minutes";

    private static ITenantCache NoOpCache() => new TenantCache(
        new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions())),
        NullLogger<TenantCache>.Instance);

    private static (TextExtractorService Service, CapturingLogger Logger) Create()
    {
        var logger = new CapturingLogger();
        var service = new TextExtractorService(Options.Create(new DocumentIntelligenceOptions()), logger, NoOpCache());
        return (service, logger);
    }

    private static MemoryStream Text(string content) => new(Encoding.UTF8.GetBytes(content));

    [Fact]
    public async Task A_text_file_extraction_logs_its_extension_and_not_its_name()
    {
        var (service, logger) = Create();
        using var stream = Text("Term of three years with renewal.");

        var result = await service.ExtractAsync(stream, $"{NamePart}.txt");

        result.Success.Should().BeTrue();
        logger.Entries.Should().NotBeEmpty("extraction writes Debug lines, which this logger captures");
        logger.ShouldNotContain(NamePart);
        logger.Entries.Should().Contain(e => e.Message.Contains(".txt"));
    }

    [Fact]
    public async Task An_email_extraction_logs_no_file_name()
    {
        var (service, logger) = Create();
        var message = new MimeMessage();
        message.From.Add(new MailboxAddress("Sender", "sender@example.com"));
        message.To.Add(new MailboxAddress("Recipient", "recipient@example.com"));
        message.Subject = "Quarterly update";
        message.Body = new TextPart("plain") { Text = "Body of the email." };
        using var stream = new MemoryStream();
        await message.WriteToAsync(stream);
        stream.Position = 0;

        var result = await service.ExtractAsync(stream, $"{NamePart}.eml");

        result.Success.Should().BeTrue();
        logger.ShouldNotContain(NamePart);
        logger.Entries.Should().Contain(e => e.Message.Contains(".eml"));
    }

    [Fact]
    public async Task A_file_that_needs_an_unconfigured_service_logs_no_file_name()
    {
        var (service, logger) = Create();
        using var stream = Text("%PDF-1.7 not really a pdf");

        var result = await service.ExtractAsync(stream, $"{NamePart}.pdf");

        result.Success.Should().BeFalse();
        logger.Entries.Should().Contain(e => e.Level == LogLevel.Warning);
        logger.ShouldNotContain(NamePart);
    }

    [Fact]
    public async Task An_unsupported_file_type_that_is_really_text_is_not_logged()
    {
        var (service, logger) = Create();
        using var stream = Text("content");

        var result = await service.ExtractAsync(stream, $"report.{NamePart}");

        result.Success.Should().BeFalse();
        logger.ShouldNotContain(NamePart);
        logger.Entries.Should().Contain(e => e.Level == LogLevel.Warning && e.Message.Contains("(other)"));
    }

    [Theory]
    [InlineData("Contract.PDF", ".pdf")]
    [InlineData("notes.md", ".md")]
    [InlineData("no-extension", "(none)")]
    [InlineData(null, "(none)")]
    [InlineData("scan.Client Name", "(other)")]
    [InlineData("archive.verylongext", "(other)")]
    public void FileKind_gives_a_short_extension_or_a_placeholder(string? fileName, string expected)
    {
        TextExtractorService.FileKind(fileName).Should().Be(expected);
    }

    private sealed class CapturingLogger : ILogger<TextExtractorService>
    {
        public List<(LogLevel Level, string Message, string Values)> Entries { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var values = state is IEnumerable<KeyValuePair<string, object?>> pairs
                ? string.Join(" | ", pairs.Select(p => $"{p.Key}={p.Value}"))
                : string.Empty;
            lock (Entries)
            {
                Entries.Add((logLevel, formatter(state, exception), values));
            }
        }

        public void ShouldNotContain(string text)
        {
            Entries.Should().NotContain(
                e => e.Message.Contains(text, StringComparison.OrdinalIgnoreCase) || e.Values.Contains(text, StringComparison.OrdinalIgnoreCase),
                "a log line names the file");
        }
    }
}
