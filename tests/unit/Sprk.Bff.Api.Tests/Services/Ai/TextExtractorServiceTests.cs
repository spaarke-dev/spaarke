using System.Text;
using FluentAssertions;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MimeKit;
using Moq;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Services.Ai;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Ai;

public class TextExtractorServiceTests
{
    private readonly Mock<ILogger<TextExtractorService>> _loggerMock;
    private readonly IOptions<DocumentIntelligenceOptions> _options;
    private readonly TextExtractorService _service;

    // Helper: spin up a no-op ITenantCache backed by an in-memory distributed cache so the
    // service's required ctor dependency is satisfied. Tests don't exercise cache hits.
    private static ITenantCache CreateNoOpCache() => new TenantCache(
        new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions())),
        NullLogger<TenantCache>.Instance);

    public TextExtractorServiceTests()
    {
        _loggerMock = new Mock<ILogger<TextExtractorService>>();
        _options = Options.Create(new DocumentIntelligenceOptions());
        _service = new TextExtractorService(_options, _loggerMock.Object, CreateNoOpCache());
    }

    [Theory]
    [InlineData(".txt")]
    [InlineData(".md")]
    [InlineData(".json")]
    [InlineData(".csv")]
    [InlineData(".xml")]
    [InlineData(".html")]
    public async Task ExtractAsync_NativeTextFile_ReturnsSuccess(string extension)
    {
        var content = "Hello, World! This is test content.";
        using var stream = CreateStream(content);

        var result = await _service.ExtractAsync(stream, $"test{extension}");

        result.Success.Should().BeTrue();
        result.Text.Should().Be(content);
        result.Method.Should().Be(TextExtractionMethod.Native);
        result.CharacterCount.Should().Be(content.Length);
    }

    [Fact]
    public async Task ExtractAsync_TxtFile_ReturnsNativeMethod()
    {
        var content = "Simple text file content.";
        using var stream = CreateStream(content);

        var result = await _service.ExtractAsync(stream, "document.txt");

        result.Success.Should().BeTrue();
        result.Text.Should().Be(content);
        result.Method.Should().Be(TextExtractionMethod.Native);
    }

    [Fact]
    public async Task ExtractAsync_MarkdownFile_ReturnsContent()
    {
        var content = "# Heading\n\nThis is **markdown** content.";
        using var stream = CreateStream(content);

        var result = await _service.ExtractAsync(stream, "README.md");

        result.Success.Should().BeTrue();
        result.Text.Should().Be(content);
    }

    [Fact]
    public async Task ExtractAsync_JsonFile_ReturnsContent()
    {
        var content = "{\"name\": \"test\", \"value\": 123}";
        using var stream = CreateStream(content);

        var result = await _service.ExtractAsync(stream, "config.json");

        result.Success.Should().BeTrue();
        result.Text.Should().Be(content);
    }

    [Fact]
    public async Task ExtractAsync_CsvFile_ReturnsContent()
    {
        var content = "name,value\ntest,123\nfoo,456";
        using var stream = CreateStream(content);

        var result = await _service.ExtractAsync(stream, "data.csv");

        result.Success.Should().BeTrue();
        result.Text.Should().Be(content);
    }

    [Fact]
    public async Task ExtractAsync_PdfFile_WhenDocIntelNotConfigured_ReturnsConfigurationError()
    {
        // Default options have no DocIntel configured
        using var stream = CreateStream("fake pdf content");

        var result = await _service.ExtractAsync(stream, "document.pdf");

        result.Success.Should().BeFalse();
        result.Method.Should().Be(TextExtractionMethod.DocumentIntelligence);
        result.ErrorMessage.Should().Contain("not configured");
    }

    [Fact]
    public async Task ExtractAsync_DocxFile_WhenDocIntelNotConfigured_ReturnsConfigurationError()
    {
        // Default options have no DocIntel configured
        using var stream = CreateStream("fake docx content");

        var result = await _service.ExtractAsync(stream, "document.docx");

        result.Success.Should().BeFalse();
        result.Method.Should().Be(TextExtractionMethod.DocumentIntelligence);
        result.ErrorMessage.Should().Contain("not configured");
    }

    [Fact]
    public async Task ExtractAsync_DocFile_WhenDocIntelNotConfigured_ReturnsConfigurationError()
    {
        // Default options have no DocIntel configured
        using var stream = CreateStream("fake doc content");

        var result = await _service.ExtractAsync(stream, "document.doc");

        result.Success.Should().BeFalse();
        result.Method.Should().Be(TextExtractionMethod.DocumentIntelligence);
        result.ErrorMessage.Should().Contain("not configured");
    }

    [Theory]
    [InlineData(".pdf")]
    [InlineData(".docx")]
    [InlineData(".doc")]
    public async Task ExtractAsync_DocIntelTypes_WhenEndpointMissing_ReturnsConfigurationError(string extension)
    {
        // Only key configured, endpoint missing
        var options = Options.Create(new DocumentIntelligenceOptions
        {
            DocIntelKey = "test-key"
            // DocIntelEndpoint not set
        });
        var service = new TextExtractorService(options, _loggerMock.Object, CreateNoOpCache());

        using var stream = CreateStream("content");
        var result = await service.ExtractAsync(stream, $"document{extension}");

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain("not configured");
    }

    [Theory]
    [InlineData(".pdf")]
    [InlineData(".docx")]
    [InlineData(".doc")]
    public async Task ExtractAsync_DocIntelTypes_WhenKeyAndCredentialMissing_ReturnsConfigurationError(string extension)
    {
        // Only endpoint configured: no key AND no managed-identity credential (task 243 — either one suffices)
        var options = Options.Create(new DocumentIntelligenceOptions
        {
            DocIntelEndpoint = "https://test.cognitiveservices.azure.com/"
            // DocIntelKey not set
        });
        var service = new TextExtractorService(options, _loggerMock.Object, CreateNoOpCache());

        using var stream = CreateStream("content");
        var result = await service.ExtractAsync(stream, $"document{extension}");

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain("not configured");
    }

    // ---------- Task 243 (owner D13): "key if configured, else managed identity" ----------
    // Each managed-identity test sets a 100-byte limit and sends 200 bytes: the file-size check runs AFTER the
    // configuration guard and BEFORE any client call, so "exceeds maximum" proves the guard accepted the
    // credential without a network call (ThrowingTokenCredential would fail the test if a token were requested).

    [Fact]
    public async Task ExtractAsync_DocIntelFile_WithManagedIdentityAndNoKey_PassesTheConfigurationGuard()
    {
        var service = new TextExtractorService(
            ManagedIdentityOnlyOptions(), _loggerMock.Object, CreateNoOpCache(),
            managedIdentityCredential: new ThrowingTokenCredential());

        using var stream = CreateStream(new string('a', 200));
        var result = await service.ExtractAsync(stream, "document.pdf");

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain("exceeds maximum", "the managed identity alone satisfies the guard");
    }

    [Fact]
    public async Task ExtractLayoutAsync_WithManagedIdentityAndNoKey_PassesTheConfigurationGuard()
    {
        var service = new TextExtractorService(
            ManagedIdentityOnlyOptions(), _loggerMock.Object, CreateNoOpCache(),
            managedIdentityCredential: new ThrowingTokenCredential());

        using var stream = CreateStream(new string('a', 200));
        var result = await service.ExtractLayoutAsync(stream, "document.pdf");

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain("exceeds maximum", "the managed identity alone satisfies the guard");
    }

    [Fact]
    public async Task ExtractLayoutAsync_WhenKeyAndCredentialMissing_ReturnsConfigurationError()
    {
        var service = new TextExtractorService(ManagedIdentityOnlyOptions(), _loggerMock.Object, CreateNoOpCache());

        using var stream = CreateStream(new string('a', 200));
        var result = await service.ExtractLayoutAsync(stream, "document.pdf");

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain("not configured");
    }

    [Fact]
    public async Task ExtractAsync_DocIntelFile_WhenTheManagedIdentityIsRejected_ReportsTheCredential()
    {
        var service = new TextExtractorService(
            ManagedIdentityOnlyOptions(), _loggerMock.Object, CreateNoOpCache(),
            managedIdentityCredential: new RejectingTokenCredential());

        using var stream = CreateStream("small");   // under the size limit, so the client is called
        var result = await service.ExtractAsync(stream, "document.pdf");

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain("rejected the service's credential",
            "a credential fault is configuration, not 'temporarily unavailable'");
    }

    [Fact]
    public async Task ExtractLayoutAsync_WhenTheManagedIdentityIsRejected_ReportsTheCredential()
    {
        var service = new TextExtractorService(
            ManagedIdentityOnlyOptions(), _loggerMock.Object, CreateNoOpCache(),
            managedIdentityCredential: new RejectingTokenCredential());

        using var stream = CreateStream("small");
        var result = await service.ExtractLayoutAsync(stream, "document.pdf");

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain("rejected the service's credential");
    }

    private static IOptions<DocumentIntelligenceOptions> ManagedIdentityOnlyOptions() =>
        Options.Create(new DocumentIntelligenceOptions
        {
            DocIntelEndpoint = "https://test.cognitiveservices.azure.com/",
            // DocIntelKey not set — the stamp shape since task 243
            MaxFileSizeBytes = 100,
        });

    /// <summary>A managed identity whose token request fails the way Azure.Identity reports it (no network).</summary>
    private sealed class RejectingTokenCredential : Azure.Core.TokenCredential
    {
        public override Azure.Core.AccessToken GetToken(Azure.Core.TokenRequestContext requestContext, CancellationToken cancellationToken)
            => throw new Azure.Identity.AuthenticationFailedException("ManagedIdentityCredential authentication failed.");

        public override ValueTask<Azure.Core.AccessToken> GetTokenAsync(Azure.Core.TokenRequestContext requestContext, CancellationToken cancellationToken)
            => throw new Azure.Identity.AuthenticationFailedException("ManagedIdentityCredential authentication failed.");
    }

    /// <summary>A credential that fails the test if a token is ever requested (no network in unit tests).</summary>
    private sealed class ThrowingTokenCredential : Azure.Core.TokenCredential
    {
        public override Azure.Core.AccessToken GetToken(Azure.Core.TokenRequestContext requestContext, CancellationToken cancellationToken)
            => throw new InvalidOperationException("No token may be requested in this unit test.");

        public override ValueTask<Azure.Core.AccessToken> GetTokenAsync(Azure.Core.TokenRequestContext requestContext, CancellationToken cancellationToken)
            => throw new InvalidOperationException("No token may be requested in this unit test.");
    }

    [Fact]
    public async Task ExtractAsync_DocIntelFile_WhenFileTooLarge_ReturnsFileSizeError()
    {
        // Configure DocIntel but with small max file size
        var options = Options.Create(new DocumentIntelligenceOptions
        {
            DocIntelEndpoint = "https://test.cognitiveservices.azure.com/",
            DocIntelKey = "test-key",
            MaxFileSizeBytes = 100 // 100 bytes max
        });
        var service = new TextExtractorService(options, _loggerMock.Object, CreateNoOpCache());

        var content = new string('a', 200); // 200 bytes > 100 bytes limit
        using var stream = CreateStream(content);

        var result = await service.ExtractAsync(stream, "document.pdf");

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain("exceeds maximum");
    }

    [Theory]
    [InlineData(".png")]
    [InlineData(".jpg")]
    [InlineData(".jpeg")]
    [InlineData(".gif")]
    [InlineData(".bmp")]
    [InlineData(".tiff")]
    [InlineData(".webp")]
    public async Task ExtractAsync_ImageFile_WhenVisionNotConfigured_ReturnsConfigurationError(string extension)
    {
        // Default options have no ImageSummarizeModel configured
        using var stream = CreateStream("fake image");

        var result = await _service.ExtractAsync(stream, $"image{extension}");

        result.Success.Should().BeFalse();
        result.Method.Should().Be(TextExtractionMethod.VisionOcr);
        result.ErrorMessage.Should().Contain("not configured");
    }

    [Theory]
    [InlineData(".png")]
    [InlineData(".jpg")]
    [InlineData(".jpeg")]
    [InlineData(".gif")]
    public async Task ExtractAsync_ImageFile_WhenVisionConfigured_ReturnsRequiresVision(string extension)
    {
        // Configure vision model
        var options = Options.Create(new DocumentIntelligenceOptions
        {
            ImageSummarizeModel = "gpt-4o"
        });
        var service = new TextExtractorService(options, _loggerMock.Object, CreateNoOpCache());

        using var stream = CreateStream("fake image");

        var result = await service.ExtractAsync(stream, $"image{extension}");

        result.Success.Should().BeTrue();
        result.Method.Should().Be(TextExtractionMethod.VisionOcr);
        result.Text.Should().BeNull(); // No text extracted, vision model will process directly
        result.IsVisionRequired.Should().BeTrue();
    }

    #region Email Extraction Tests

    [Fact]
    public async Task ExtractAsync_EmlFile_ReturnsEmailContent()
    {
        // Create a valid EML file using MimeKit
        using var emlStream = CreateEmlStream(
            subject: "Test Email Subject",
            from: "sender@example.com",
            to: "recipient@example.com",
            body: "This is the email body content for testing.");

        var result = await _service.ExtractAsync(emlStream, "test-email.eml");

        result.Success.Should().BeTrue();
        result.Method.Should().Be(TextExtractionMethod.Email);
        result.Text.Should().Contain("EMAIL MESSAGE");
        result.Text.Should().Contain("Test Email Subject");
        result.Text.Should().Contain("sender@example.com");
        result.Text.Should().Contain("recipient@example.com");
        result.Text.Should().Contain("This is the email body content");
    }

    [Fact]
    public async Task ExtractAsync_EmlFile_WithHtmlBody_ExtractsPlainText()
    {
        // Create EML with HTML body only
        var message = new MimeMessage();
        message.From.Add(new MailboxAddress("Sender", "sender@example.com"));
        message.To.Add(new MailboxAddress("Recipient", "recipient@example.com"));
        message.Subject = "HTML Email Test";
        message.Body = new TextPart("html")
        {
            Text = "<html><body><p>Hello <strong>World</strong>!</p></body></html>"
        };

        using var stream = new MemoryStream();
        await message.WriteToAsync(stream);
        stream.Position = 0;

        var result = await _service.ExtractAsync(stream, "html-email.eml");

        result.Success.Should().BeTrue();
        result.Text.Should().Contain("Hello");
        result.Text.Should().Contain("World");
        result.Text.Should().NotContain("<strong>");
    }

    [Fact]
    public async Task ExtractAsync_EmlFile_WithCcRecipients_IncludesCc()
    {
        var message = new MimeMessage();
        message.From.Add(new MailboxAddress("Sender", "sender@example.com"));
        message.To.Add(new MailboxAddress("Recipient", "to@example.com"));
        message.Cc.Add(new MailboxAddress("CC Person", "cc@example.com"));
        message.Subject = "Email with CC";
        message.Body = new TextPart("plain") { Text = "Body text" };

        using var stream = new MemoryStream();
        await message.WriteToAsync(stream);
        stream.Position = 0;

        var result = await _service.ExtractAsync(stream, "cc-email.eml");

        result.Success.Should().BeTrue();
        result.Text.Should().Contain("cc@example.com");
    }

    /// <summary>An Outlook .msg gives its recipients as an .eml does: To in To, Cc in Cc, and no other kind.</summary>
    [Fact]
    public async Task ExtractAsync_MsgFile_GivesToAndCc_AndNoOtherKindOfRecipient()
    {
        using var stream = CreateMsgStream(
            (1, "to1@example.com"), (2, "cc@example.com"), (3, "third@example.com"), (4, "resource@example.com"),
            (null, "unknown@example.com"), (1, "to2@example.com"));

        var result = await _service.ExtractAsync(stream, "recipients.msg");

        result.Success.Should().BeTrue(result.ErrorMessage);
        result.EmailMetadata!.Subject.Should().Be("Test subject");
        result.EmailMetadata.To.Should().Be("to1@example.com, to2@example.com");
        result.EmailMetadata.Cc.Should().Be("cc@example.com");
        result.Text.Should().Contain("To: to1@example.com, to2@example.com").And.Contain("CC: cc@example.com").And.Contain("Test body")
            .And.NotContain("third@").And.NotContain("resource@").And.NotContain("unknown@");
    }

    [Fact]
    public async Task ExtractAsync_MsgFile_WithoutToAndCc_HasNoRecipientLines()
    {
        using var stream = CreateMsgStream((3, "third@example.com"));

        var result = await _service.ExtractAsync(stream, "no-to.msg");

        result.Success.Should().BeTrue(result.ErrorMessage);
        result.EmailMetadata!.To.Should().BeNull();
        result.EmailMetadata.Cc.Should().BeNull();
        result.Text.Should().NotContain("To:").And.NotContain("CC:").And.NotContain("third@");
    }

    /// <summary>A file read from storage comes as a stream that cannot seek; the .msg is read all the same.</summary>
    [Fact]
    public async Task ExtractAsync_MsgFile_FromAStreamThatCannotSeek_IsRead()
    {
        using var msg = CreateMsgStream((1, "to@example.com"), (2, "cc@example.com"));
        using var stream = new ForwardOnlyStream(msg);

        var result = await _service.ExtractAsync(stream, "stored.msg");

        result.Success.Should().BeTrue(result.ErrorMessage);
        result.Text.Should().Contain("To: to@example.com").And.Contain("CC: cc@example.com").And.Contain("Test body");
    }

    [Fact]
    public async Task ExtractAsync_MsgFile_FromAStreamThatCannotSeek_StopsReadingAtTheSizeLimit()
    {
        var options = Options.Create(new DocumentIntelligenceOptions { MaxFileSizeBytes = 100 });
        var service = new TextExtractorService(options, _loggerMock.Object, CreateNoOpCache());
        using var large = new MemoryStream(new byte[1024 * 1024]);
        using var stream = new ForwardOnlyStream(large);

        var result = await service.ExtractAsync(stream, "stored.msg");

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain("exceeds maximum allowed");
        large.Position.Should().BeLessThan(large.Length, "the rest of the file is not read");
    }

    /// <summary>Reads forward only, as a download does.</summary>
    private sealed class ForwardOnlyStream(Stream inner) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>A small .msg ([MS-OXMSG]): subject, body and one storage per recipient with its PidTagRecipientType, null = none written.</summary>
    private static MemoryStream CreateMsgStream(params (int? Type, string Address)[] recipients)
    {
        var stream = new MemoryStream();
        using (var root = OpenMcdf.RootStorage.Create(stream, OpenMcdf.Version.V3, OpenMcdf.StorageModeFlags.LeaveOpen))
        {
            Write(root, "__properties_version1.0", new byte[32]);
            Write(root, "__substg1.0_001A001F", Encoding.Unicode.GetBytes("IPM.Note"));
            Write(root, "__substg1.0_0037001F", Encoding.Unicode.GetBytes("Test subject"));
            Write(root, "__substg1.0_1000001F", Encoding.Unicode.GetBytes("Test body"));
            for (var i = 0; i < recipients.Length; i++)
            {
                var (type, address) = recipients[i];
                var recipient = root.CreateStorage($"__recip_version1.0_#{i:X8}");
                byte[] property = type is { } value
                    ? [.. BitConverter.GetBytes(0x0C150003), .. BitConverter.GetBytes(6), .. BitConverter.GetBytes((long)value)]
                    : [];
                Write(recipient, "__properties_version1.0", [.. new byte[8], .. property]);
                Write(recipient, "__substg1.0_3001001F", Encoding.Unicode.GetBytes(address));
                Write(recipient, "__substg1.0_39FE001F", Encoding.Unicode.GetBytes(address));
            }
        }

        stream.Position = 0;
        return stream;

        static void Write(OpenMcdf.Storage storage, string name, byte[] content)
        {
            using var part = storage.CreateStream(name);
            part.Write(content);
        }
    }

    [Fact]
    public async Task ExtractAsync_MsgFile_WithInvalidFormat_ReturnsError()
    {
        // MSG files require specific OLE2 format - invalid data should fail gracefully
        using var stream = CreateStream("This is not a valid MSG file format");

        var result = await _service.ExtractAsync(stream, "invalid.msg");

        result.Success.Should().BeFalse();
        result.Method.Should().Be(TextExtractionMethod.Email);
        result.ErrorMessage.Should().NotBeNullOrEmpty();
    }

    [Theory]
    [InlineData(".eml")]
    [InlineData(".msg")]
    [InlineData(".EML")]
    [InlineData(".MSG")]
    public void IsSupported_EmailType_ReturnsTrue(string extension)
    {
        var result = _service.IsSupported(extension);

        result.Should().BeTrue();
    }

    [Theory]
    [InlineData(".eml")]
    [InlineData(".msg")]
    public void GetMethod_EmailType_ReturnsEmail(string extension)
    {
        var result = _service.GetMethod(extension);

        result.Should().Be(ExtractionMethod.Email);
    }

    [Theory]
    [InlineData(".eml")]
    [InlineData(".msg")]
    public async Task ExtractAsync_EmailFile_ExceedsMaxSize_ReturnsFailed(string extension)
    {
        var options = Options.Create(new DocumentIntelligenceOptions
        {
            MaxFileSizeBytes = 100 // 100 bytes max
        });
        var service = new TextExtractorService(options, _loggerMock.Object, CreateNoOpCache());

        var content = new string('a', 200); // 200 bytes > 100 bytes limit
        using var stream = CreateStream(content);

        var result = await service.ExtractAsync(stream, $"large{extension}");

        result.Success.Should().BeFalse();
        result.Method.Should().Be(TextExtractionMethod.Email);
        result.ErrorMessage.Should().Contain("exceeds maximum");
    }

    [Fact]
    public async Task ExtractAsync_EmlFile_EmptyBody_ReturnsHeadersOnly()
    {
        var message = new MimeMessage();
        message.From.Add(new MailboxAddress("Sender", "sender@example.com"));
        message.To.Add(new MailboxAddress("Recipient", "recipient@example.com"));
        message.Subject = "Email with no body";
        // No body set

        using var stream = new MemoryStream();
        await message.WriteToAsync(stream);
        stream.Position = 0;

        var result = await _service.ExtractAsync(stream, "no-body.eml");

        // Should still succeed with headers, even if body is empty
        result.Success.Should().BeTrue();
        result.Text.Should().Contain("Email with no body");
        result.Text.Should().Contain("sender@example.com");
    }

    [Theory]
    [InlineData(20, false)]
    [InlineData(200, true)]
    public async Task ExtractAsync_EmlFile_SaysWhenDeeplyNestedPartsWereNotRead(int levels, bool expected)
    {
        MimeEntity nested = new TextPart("plain") { Text = "Inside" };
        for (var i = 0; i < levels; i++)
        {
            nested = new Multipart("mixed") { nested };
        }

        var message = new MimeMessage { Subject = "Nested", Body = new Multipart("mixed") { new TextPart("plain") { Text = "Top" }, nested } };
        using var stream = new MemoryStream();
        await message.WriteToAsync(stream);
        stream.Position = 0;

        var result = await _service.ExtractAsync(stream, "nested.eml");

        result.Success.Should().BeTrue();
        result.Text.Should().Contain("Top");
        result.Text!.Contains("[1 deeply nested parts of this email were not read]").Should().Be(expected);
    }

    [Fact]
    public async Task ExtractAsync_EmlFile_LargeContent_TruncatesContent()
    {
        var options = Options.Create(new DocumentIntelligenceOptions
        {
            MaxInputTokens = 100 // Very small limit for testing
        });
        var service = new TextExtractorService(options, _loggerMock.Object, CreateNoOpCache());

        // Create EML with large body
        var largeBody = new string('x', 1000);
        using var emlStream = CreateEmlStream(
            subject: "Large Email",
            from: "sender@example.com",
            to: "recipient@example.com",
            body: largeBody);

        var result = await service.ExtractAsync(emlStream, "large-email.eml");

        result.Success.Should().BeTrue();
        result.Text.Should().Contain("[Content truncated");
    }

    /// <summary>
    /// Helper method to create a valid EML stream using MimeKit
    /// </summary>
    private static MemoryStream CreateEmlStream(string subject, string from, string to, string body)
    {
        var message = new MimeMessage();
        message.From.Add(MailboxAddress.Parse(from));
        message.To.Add(MailboxAddress.Parse(to));
        message.Subject = subject;
        message.Date = DateTimeOffset.UtcNow;
        message.Body = new TextPart("plain") { Text = body };

        var stream = new MemoryStream();
        message.WriteTo(stream);
        stream.Position = 0;
        return stream;
    }

    #endregion

    #region Email Metadata Tests

    [Fact]
    public async Task ExtractAsync_EmlFile_ReturnsEmailMetadata()
    {
        var message = new MimeMessage();
        message.From.Add(new MailboxAddress("Sender Name", "sender@example.com"));
        message.To.Add(new MailboxAddress("Recipient Name", "recipient@example.com"));
        message.Subject = "Test Email Subject";
        message.Date = new DateTimeOffset(2024, 6, 15, 10, 30, 0, TimeSpan.Zero);
        message.Body = new TextPart("plain") { Text = "This is the email body content." };

        using var stream = new MemoryStream();
        await message.WriteToAsync(stream);
        stream.Position = 0;

        var result = await _service.ExtractAsync(stream, "test.eml");

        result.Success.Should().BeTrue();
        result.IsEmail.Should().BeTrue();
        result.EmailMetadata.Should().NotBeNull();
        result.EmailMetadata!.Subject.Should().Be("Test Email Subject");
        result.EmailMetadata.From.Should().Contain("sender@example.com");
        result.EmailMetadata.To.Should().Contain("recipient@example.com");
        // Date is converted to local time, so just check date part
        result.EmailMetadata.Date.Should().HaveYear(2024);
        result.EmailMetadata.Date.Should().HaveMonth(6);
        result.EmailMetadata.Date.Should().HaveDay(15);
        result.EmailMetadata.Body.Should().Contain("This is the email body content.");
    }

    [Fact]
    public async Task ExtractAsync_EmlFile_WithCc_IncludesCcInMetadata()
    {
        var message = new MimeMessage();
        message.From.Add(new MailboxAddress("Sender", "sender@example.com"));
        message.To.Add(new MailboxAddress("To Person", "to@example.com"));
        message.Cc.Add(new MailboxAddress("CC Person", "cc@example.com"));
        message.Subject = "Email with CC";
        message.Body = new TextPart("plain") { Text = "Body text" };

        using var stream = new MemoryStream();
        await message.WriteToAsync(stream);
        stream.Position = 0;

        var result = await _service.ExtractAsync(stream, "cc-email.eml");

        result.EmailMetadata.Should().NotBeNull();
        result.EmailMetadata!.Cc.Should().Contain("cc@example.com");
    }

    [Fact]
    public async Task ExtractAsync_EmlFile_WithAttachment_IncludesAttachmentInMetadata()
    {
        var message = new MimeMessage();
        message.From.Add(new MailboxAddress("Sender", "sender@example.com"));
        message.To.Add(new MailboxAddress("Recipient", "recipient@example.com"));
        message.Subject = "Email with Attachment";

        var multipart = new Multipart("mixed");
        multipart.Add(new TextPart("plain") { Text = "Email body with attachment." });

        var attachment = new MimePart("application", "pdf")
        {
            Content = new MimeContent(new MemoryStream(Encoding.UTF8.GetBytes("fake pdf content"))),
            ContentDisposition = new ContentDisposition(ContentDisposition.Attachment),
            FileName = "document.pdf"
        };
        multipart.Add(attachment);

        message.Body = multipart;

        using var stream = new MemoryStream();
        await message.WriteToAsync(stream);
        stream.Position = 0;

        var result = await _service.ExtractAsync(stream, "attachment-email.eml");

        result.Success.Should().BeTrue();
        result.EmailMetadata.Should().NotBeNull();
        result.EmailMetadata!.HasAttachments.Should().BeTrue();
        result.EmailMetadata.Attachments.Should().HaveCount(1);
        result.EmailMetadata.Attachments[0].Filename.Should().Be("document.pdf");
        result.EmailMetadata.Attachments[0].MimeType.Should().Be("application/pdf");
    }

    [Fact]
    public async Task ExtractAsync_EmlFile_WithMultipleAttachments_IncludesAllAttachments()
    {
        var message = new MimeMessage();
        message.From.Add(new MailboxAddress("Sender", "sender@example.com"));
        message.To.Add(new MailboxAddress("Recipient", "recipient@example.com"));
        message.Subject = "Email with Multiple Attachments";

        var multipart = new Multipart("mixed");
        multipart.Add(new TextPart("plain") { Text = "Email body with multiple attachments." });

        // Add first attachment
        var attachment1 = new MimePart("application", "pdf")
        {
            Content = new MimeContent(new MemoryStream(Encoding.UTF8.GetBytes("pdf content"))),
            ContentDisposition = new ContentDisposition(ContentDisposition.Attachment),
            FileName = "document.pdf"
        };
        multipart.Add(attachment1);

        // Add second attachment
        var attachment2 = new MimePart("image", "png")
        {
            Content = new MimeContent(new MemoryStream(Encoding.UTF8.GetBytes("image content"))),
            ContentDisposition = new ContentDisposition(ContentDisposition.Attachment),
            FileName = "image.png"
        };
        multipart.Add(attachment2);

        message.Body = multipart;

        using var stream = new MemoryStream();
        await message.WriteToAsync(stream);
        stream.Position = 0;

        var result = await _service.ExtractAsync(stream, "multiple-attachments.eml");

        result.EmailMetadata.Should().NotBeNull();
        result.EmailMetadata!.Attachments.Should().HaveCount(2);
        result.EmailMetadata.Attachments.Should().Contain(a => a.Filename == "document.pdf");
        result.EmailMetadata.Attachments.Should().Contain(a => a.Filename == "image.png");
    }

    [Fact]
    public async Task ExtractAsync_EmlFile_WithInlineAttachment_SetsIsInlineFlag()
    {
        var message = new MimeMessage();
        message.From.Add(new MailboxAddress("Sender", "sender@example.com"));
        message.To.Add(new MailboxAddress("Recipient", "recipient@example.com"));
        message.Subject = "Email with Inline Image";

        var multipart = new Multipart("related");
        multipart.Add(new TextPart("html") { Text = "<html><body><img src=\"cid:image1\"/></body></html>" });

        var inlineImage = new MimePart("image", "png")
        {
            Content = new MimeContent(new MemoryStream(Encoding.UTF8.GetBytes("image content"))),
            ContentDisposition = new ContentDisposition(ContentDisposition.Inline),
            ContentId = "image1",
            FileName = "inline-image.png"
        };
        multipart.Add(inlineImage);

        message.Body = multipart;

        using var stream = new MemoryStream();
        await message.WriteToAsync(stream);
        stream.Position = 0;

        var result = await _service.ExtractAsync(stream, "inline-image.eml");

        result.EmailMetadata.Should().NotBeNull();
        result.EmailMetadata!.Attachments.Should().Contain(a =>
            a.Filename == "inline-image.png" && a.IsInline && a.ContentId == "image1");
    }

    [Fact]
    public async Task ExtractAsync_EmlFile_TruncatesLargeBody()
    {
        var options = Options.Create(new DocumentIntelligenceOptions
        {
            MaxInputTokens = 100000 // Large enough to not truncate the AI text
        });
        var service = new TextExtractorService(options, _loggerMock.Object, CreateNoOpCache());

        // Create email with body larger than 10K chars
        var largeBody = new string('x', 15000);
        using var emlStream = CreateEmlStream(
            subject: "Large Body Email",
            from: "sender@example.com",
            to: "recipient@example.com",
            body: largeBody);

        var result = await service.ExtractAsync(emlStream, "large-body.eml");

        result.Success.Should().BeTrue();
        result.EmailMetadata.Should().NotBeNull();
        result.EmailMetadata!.Body.Should().HaveLength(10000 + "\n\n[Content truncated]".Length);
        result.EmailMetadata.Body.Should().EndWith("[Content truncated]");
    }

    [Fact]
    public async Task ExtractAsync_EmlFile_NoAttachments_HasAttachmentsFalse()
    {
        using var emlStream = CreateEmlStream(
            subject: "Simple Email",
            from: "sender@example.com",
            to: "recipient@example.com",
            body: "No attachments here.");

        var result = await _service.ExtractAsync(emlStream, "simple.eml");

        result.EmailMetadata.Should().NotBeNull();
        result.EmailMetadata!.HasAttachments.Should().BeFalse();
        result.EmailMetadata.Attachments.Should().BeEmpty();
    }

    #endregion

    [Fact]
    public async Task ExtractAsync_UnknownExtension_ReturnsNotSupported()
    {
        using var stream = CreateStream("content");

        var result = await _service.ExtractAsync(stream, "file.zip");

        result.Success.Should().BeFalse();
        result.Method.Should().Be(TextExtractionMethod.NotSupported);
        result.ErrorMessage.Should().Contain(".zip");
    }

    [Fact]
    public async Task ExtractAsync_EmptyFile_ReturnsFailed()
    {
        using var stream = CreateStream("");

        var result = await _service.ExtractAsync(stream, "empty.txt");

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain("empty");
    }

    [Fact]
    public async Task ExtractAsync_WhitespaceOnlyFile_ReturnsFailed()
    {
        using var stream = CreateStream("   \n\t  ");

        var result = await _service.ExtractAsync(stream, "whitespace.txt");

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain("empty");
    }

    [Fact]
    public async Task ExtractAsync_Utf8WithBom_ReturnsCorrectContent()
    {
        var content = "UTF-8 content with BOM";
        var bom = new byte[] { 0xEF, 0xBB, 0xBF };
        var contentBytes = Encoding.UTF8.GetBytes(content);
        var fullBytes = bom.Concat(contentBytes).ToArray();
        using var stream = new MemoryStream(fullBytes);

        var result = await _service.ExtractAsync(stream, "utf8bom.txt");

        result.Success.Should().BeTrue();
        result.Text.Should().Be(content);
    }

    [Fact]
    public async Task ExtractAsync_Utf16LittleEndian_ReturnsCorrectContent()
    {
        var content = "UTF-16 LE content";
        var encoding = Encoding.Unicode; // UTF-16 LE
        var preamble = encoding.GetPreamble();
        var contentBytes = encoding.GetBytes(content);
        var fullBytes = preamble.Concat(contentBytes).ToArray();
        using var stream = new MemoryStream(fullBytes);

        var result = await _service.ExtractAsync(stream, "utf16le.txt");

        result.Success.Should().BeTrue();
        result.Text.Should().Be(content);
    }

    [Fact]
    public async Task ExtractAsync_Utf16BigEndian_ReturnsCorrectContent()
    {
        var content = "UTF-16 BE content";
        var encoding = Encoding.BigEndianUnicode; // UTF-16 BE
        var preamble = encoding.GetPreamble();
        var contentBytes = encoding.GetBytes(content);
        var fullBytes = preamble.Concat(contentBytes).ToArray();
        using var stream = new MemoryStream(fullBytes);

        var result = await _service.ExtractAsync(stream, "utf16be.txt");

        result.Success.Should().BeTrue();
        result.Text.Should().Be(content);
    }


    [Fact]
    public async Task ExtractAsync_LargeFile_TruncatesContent()
    {
        var options = Options.Create(new DocumentIntelligenceOptions
        {
            MaxInputTokens = 100 // Very small limit for testing
        });
        var service = new TextExtractorService(options, _loggerMock.Object, CreateNoOpCache());

        // Create content larger than limit (100 tokens * 4 chars = 400 chars)
        var content = new string('a', 1000);
        using var stream = CreateStream(content);

        var result = await service.ExtractAsync(stream, "large.txt");

        result.Success.Should().BeTrue();
        result.Text.Should().Contain("[Content truncated");
        result.CharacterCount.Should().BeLessThan(1000);
    }

    [Fact]
    public async Task ExtractAsync_FileExceedsMaxSize_ReturnsFailed()
    {
        var options = Options.Create(new DocumentIntelligenceOptions
        {
            MaxFileSizeBytes = 100 // 100 bytes max
        });
        var service = new TextExtractorService(options, _loggerMock.Object, CreateNoOpCache());

        var content = new string('a', 200); // 200 chars > 100 bytes
        using var stream = CreateStream(content);

        var result = await service.ExtractAsync(stream, "toolarge.txt");

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain("exceeds maximum");
    }

    [Fact]
    public void IsSupported_EnabledType_ReturnsTrue()
    {
        var result = _service.IsSupported(".txt");

        result.Should().BeTrue();
    }

    [Fact]
    public void IsSupported_ImageType_ReturnsTrue()
    {
        // Image types are now enabled by default
        var result = _service.IsSupported(".png");

        result.Should().BeTrue();
    }

    [Fact]
    public void IsSupported_UnknownType_ReturnsFalse()
    {
        var result = _service.IsSupported(".xyz");

        result.Should().BeFalse();
    }


    [Fact]
    public void GetMethod_NativeType_ReturnsNative()
    {
        var result = _service.GetMethod(".txt");

        result.Should().Be(ExtractionMethod.Native);
    }

    [Fact]
    public void GetMethod_DocIntelType_ReturnsDocIntel()
    {
        var result = _service.GetMethod(".pdf");

        result.Should().Be(ExtractionMethod.DocumentIntelligence);
    }

    [Fact]
    public void GetMethod_ImageType_ReturnsVisionOcr()
    {
        // Image types are now enabled by default
        var result = _service.GetMethod(".png");

        result.Should().Be(ExtractionMethod.VisionOcr);
    }

    [Fact]
    public void GetMethod_UnknownType_ReturnsNull()
    {
        var result = _service.GetMethod(".xyz");

        result.Should().BeNull();
    }

    private static MemoryStream CreateStream(string content)
    {
        return new MemoryStream(Encoding.UTF8.GetBytes(content));
    }
}

public class TextExtractionResultTests
{
    [Fact]
    public void Succeeded_CreatesSuccessfulResult()
    {
        var result = TextExtractionResult.Succeeded("content", TextExtractionMethod.Native);

        result.Success.Should().BeTrue();
        result.Text.Should().Be("content");
        result.Method.Should().Be(TextExtractionMethod.Native);
        result.ErrorMessage.Should().BeNull();
    }

    [Fact]
    public void Failed_CreatesFailedResult()
    {
        var result = TextExtractionResult.Failed("error", TextExtractionMethod.Native);

        result.Success.Should().BeFalse();
        result.Text.Should().BeNull();
        result.ErrorMessage.Should().Be("error");
    }

    [Fact]
    public void NotSupported_CreatesNotSupportedResult()
    {
        var result = TextExtractionResult.NotSupported(".xyz");

        result.Success.Should().BeFalse();
        result.Method.Should().Be(TextExtractionMethod.NotSupported);
        result.ErrorMessage.Should().Contain(".xyz");
    }

    [Fact]
    public void Disabled_CreatesDisabledResult()
    {
        var result = TextExtractionResult.Disabled(".png");

        result.Success.Should().BeFalse();
        result.Method.Should().Be(TextExtractionMethod.Disabled);
        result.ErrorMessage.Should().Contain(".png");
    }

    [Fact]
    public void CharacterCount_ReturnsCorrectCount()
    {
        var result = TextExtractionResult.Succeeded("12345", TextExtractionMethod.Native);

        result.CharacterCount.Should().Be(5);
    }

    [Fact]
    public void CharacterCount_ReturnsZero_WhenTextIsNull()
    {
        var result = TextExtractionResult.Failed("error", TextExtractionMethod.Native);

        result.CharacterCount.Should().Be(0);
    }

    [Fact]
    public void EstimatedTokenCount_ReturnsApproximation()
    {
        // 100 chars / 4 = 25 tokens
        var result = TextExtractionResult.Succeeded(new string('a', 100), TextExtractionMethod.Native);

        result.EstimatedTokenCount.Should().Be(25);
    }

    [Fact]
    public void RequiresVision_CreatesVisionRequiredResult()
    {
        var result = TextExtractionResult.RequiresVision();

        result.Success.Should().BeTrue();
        result.Text.Should().BeNull();
        result.Method.Should().Be(TextExtractionMethod.VisionOcr);
        result.ErrorMessage.Should().BeNull();
    }

    [Fact]
    public void IsVisionRequired_ReturnsTrue_WhenVisionMethodWithNullText()
    {
        var result = TextExtractionResult.RequiresVision();

        result.IsVisionRequired.Should().BeTrue();
    }

    [Fact]
    public void IsVisionRequired_ReturnsFalse_WhenNativeMethod()
    {
        var result = TextExtractionResult.Succeeded("content", TextExtractionMethod.Native);

        result.IsVisionRequired.Should().BeFalse();
    }

    [Fact]
    public void IsVisionRequired_ReturnsFalse_WhenVisionMethodFailed()
    {
        var result = TextExtractionResult.Failed("not configured", TextExtractionMethod.VisionOcr);

        result.IsVisionRequired.Should().BeFalse();
    }

    [Fact]
    public void SucceededWithEmail_CreatesEmailResult()
    {
        var metadata = new EmailMetadata
        {
            Subject = "Test Subject",
            From = "sender@example.com",
            To = "recipient@example.com",
            Date = new DateTime(2024, 6, 15),
            Body = "Email body content"
        };

        var result = TextExtractionResult.SucceededWithEmail("formatted text", metadata);

        result.Success.Should().BeTrue();
        result.Text.Should().Be("formatted text");
        result.Method.Should().Be(TextExtractionMethod.Email);
        result.EmailMetadata.Should().BeSameAs(metadata);
        result.IsEmail.Should().BeTrue();
    }

    [Fact]
    public void IsEmail_ReturnsTrue_WhenEmailMethodWithMetadata()
    {
        var metadata = new EmailMetadata { Subject = "Test" };
        var result = TextExtractionResult.SucceededWithEmail("text", metadata);

        result.IsEmail.Should().BeTrue();
    }

    [Fact]
    public void IsEmail_ReturnsFalse_WhenNativeMethod()
    {
        var result = TextExtractionResult.Succeeded("content", TextExtractionMethod.Native);

        result.IsEmail.Should().BeFalse();
    }

    [Fact]
    public void IsEmail_ReturnsFalse_WhenEmailMethodButNoMetadata()
    {
        // Edge case: Email method but EmailMetadata is null
        var result = new TextExtractionResult
        {
            Success = true,
            Text = "text",
            Method = TextExtractionMethod.Email,
            EmailMetadata = null
        };

        result.IsEmail.Should().BeFalse();
    }
}
