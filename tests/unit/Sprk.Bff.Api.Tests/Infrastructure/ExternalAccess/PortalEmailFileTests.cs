using System.Text;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Graph.Models;
using MimeKit;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Models.Office;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.Office;
using Xunit;
using DocumentScopeRead = Sprk.Bff.Api.Infrastructure.ExternalAccess.ExternalDataService.DocumentScopeRead;
using OfficeRecipient = Sprk.Bff.Api.Models.Office.Recipient;

namespace Sprk.Bff.Api.Tests.Infrastructure.ExternalAccess;

/// <summary>The portal gives an archived email without its blind-copy line, and every other byte and file as it is stored.</summary>
public sealed class PortalEmailFileTests
{
    private const string Hidden = "hidden@example.com";

    private static DocumentScopeRead Email => new(null, "Archived: a subject", default) { IsEmailFile = true };

    private static async Task<byte[]?> Give(byte[] stored, DocumentScopeRead? document = null, int chunk = int.MaxValue)
    {
        await using var given = await PortalEmailFile.OpenAsync(document ?? Email, new ChunkStream(stored, chunk), CancellationToken.None);
        if (given is null)
            return null;
        using var all = new MemoryStream();
        await given.CopyToAsync(all);
        return all.ToArray();
    }

    private static async Task<string?> Give(string stored, int chunk = int.MaxValue) =>
        await Give(Encoding.Latin1.GetBytes(stored), chunk: chunk) is { } given ? Encoding.Latin1.GetString(given) : null;

    [Fact]
    public async Task ASentArchive_LosesOnlyItsBlindCopyLine()
    {
        var request = new SendCommunicationRequest
        {
            To = ["to1@example.com"],
            Cc = ["cc1@example.com"],
            Bcc = Enumerable.Range(1, 12).Select(i => $"hidden{i}@example.com").ToArray(), // long enough to be folded
            Subject = "Résumé of the matter",
            Body = "<p>Bcc: stays in the body</p>",
            BodyFormat = BodyFormat.HTML,
        };
        var response = new SendCommunicationResponse
        {
            CommunicationId = Guid.NewGuid(),
            GraphMessageId = "abc@example.com",
            Status = CommunicationStatus.Send,
            SentAt = DateTimeOffset.UnixEpoch,
            From = "from@example.com",
            CorrelationId = "c",
        };
        var stored = new EmlGenerationService(NullLogger<EmlGenerationService>.Instance).GenerateEml(
            request, response, [new EmlAttachment { FileName = "a.bin", Content = [0, 13, 10, 255], ContentType = "application/octet-stream" }]).Content;
        Encoding.Latin1.GetString(stored).Should().Contain("hidden12@example.com", "the stored archive names them");

        var given = await Give(stored);

        Encoding.Latin1.GetString(given!).Should().NotContain("hidden").And.Contain("Bcc: stays in the body");
        var message = MimeMessage.Load(new MemoryStream(given!));
        message.Bcc.Count.Should().Be(0);
        message.To.ToString().Should().Contain("to1@example.com");
        message.Cc.ToString().Should().Contain("cc1@example.com");
        message.Subject.Should().Be("Résumé of the matter");
        message.Attachments.Should().ContainSingle();

        ShouldBeTheStoredFileWithoutItsBlindCopyField(given, stored);
    }

    [Fact]
    public async Task AnArchiveFromOutlook_LosesOnlyItsBlindCopyLine()
    {
        using var built = new MemoryStream();
        await using (var eml = OfficeEmailEnricher.BuildEmlFromMetadata(new EmailMetadata
        {
            Subject = "RE: Discovery schedule",
            SenderEmail = "from@example.com",
            Recipients = Recipients(RecipientType.To, "to").Concat(Recipients(RecipientType.Cc, "cc"))
                .Concat(Recipients(RecipientType.Bcc, "hidden")).ToList(),
            Body = "<p>Bcc: stays in the body</p>",
            IsBodyHtml = true,
        }))
        {
            await eml.CopyToAsync(built);
        }

        ShouldBeTheStoredFileWithoutItsBlindCopyField(await Give(built.ToArray()), built.ToArray());

        static IEnumerable<OfficeRecipient> Recipients(RecipientType type, string name) => Enumerable.Range(1, 6)
            .Select(i => new OfficeRecipient { Type = type, Name = $"Person {i}", Email = $"{name}{i}@example.com" });
    }

    [Fact]
    public async Task AReceivedMessagesArchive_LosesOnlyItsBlindCopyLine()
    {
        var stored = new Sprk.Bff.Api.Infrastructure.Graph.GraphMessageToEmlConverter().ConvertToEml(new Message
        {
            Id = "m",
            Subject = "A subject",
            From = Person("from@example.com"),
            ToRecipients = [Person("to1@example.com")],
            CcRecipients = [Person("cc1@example.com")],
            BccRecipients = Enumerable.Range(1, 6).Select(i => Person($"hidden{i}@example.com")).ToList(),
            Body = new ItemBody { ContentType = BodyType.Html, Content = "<p>Bcc: stays in the body</p>" },
            InternetMessageId = "<m@example.com>",
        }).Content;

        ShouldBeTheStoredFileWithoutItsBlindCopyField(await Give(stored), stored);

        static Microsoft.Graph.Models.Recipient Person(string address) => new() { EmailAddress = new EmailAddress { Name = address, Address = address } };
    }

    /// <summary>Byte for byte: the stored file with its (folded) blind-copy field cut out.</summary>
    private static void ShouldBeTheStoredFileWithoutItsBlindCopyField(byte[]? given, byte[] stored)
    {
        var text = Encoding.Latin1.GetString(stored);
        var start = text.IndexOf("\nBcc:", StringComparison.Ordinal) + 1;
        start.Should().BePositive("the stored archive has the field");
        var end = start;
        do
            end = text.IndexOf('\n', end) + 1;
        while (text[end] is ' ' or '\t');
        text[start..end].Split('\n').Length.Should().BeGreaterThan(2, "the field is folded");

        var result = Encoding.Latin1.GetString(given!);
        result.Should().Be(text.Remove(start, end - start));
        result.Should().NotContain("hidden").And.Contain("to1@example.com").And.Contain("cc1@example.com").And.Contain("Bcc: stays in the body");
    }

    public static TheoryData<string, string> Mails => new()
    {
        // An Outlook save and a received message.
        { $"From: a@x\r\nTo: b@x\r\nBcc: {Hidden}\r\nSubject: s\r\n\r\nbody", "From: a@x\r\nTo: b@x\r\nSubject: s\r\n\r\nbody" },
        { $"Received: from x by y;\r\n\tMon, 1 Jan 2026 10:00:00 +0000\r\nbCC : {Hidden}\r\nTo: b@x\r\n\r\nbody", "Received: from x by y;\r\n\tMon, 1 Jan 2026 10:00:00 +0000\r\nTo: b@x\r\n\r\nbody" },
        // Folded with a space and a tab, any letter case, twice, first and last.
        { $"BCC: one@x,\r\n {Hidden},\r\n\t{Hidden}\r\nCc: c@x\r\nbcc: {Hidden}\r\n\r\n", "Cc: c@x\r\n\r\n" },
        { $"To: b@x\nBcc:\n {Hidden}\nResent-To: r@x\nResent-Bcc: {Hidden}\nresent-bcc:\n\t{Hidden}\n\nbody\n", "To: b@x\nResent-To: r@x\n\nbody\n" },
        // A folded line that is only blanks does not end the header.
        { $"To: b@x\r\nBcc: {Hidden},\r\n \r\n {Hidden}\r\nSubject: s\r\n\r\nbody", "To: b@x\r\nSubject: s\r\n\r\nbody" },
        // A UTF-8 mark, a mailbox line, no body, no last line end.
        { $"\u00EF\u00BB\u00BFBcc: {Hidden}\r\nTo: b@x\r\n\r\nbody", "\u00EF\u00BB\u00BFTo: b@x\r\n\r\nbody" },
        { $"From a@x Mon Jan 1 10:00:00 2026\nBcc: {Hidden}\nTo: b@x\n\nbody", "From a@x Mon Jan 1 10:00:00 2026\nTo: b@x\n\nbody" },
        { $"To: b@x\r\nBcc: {Hidden}", "To: b@x\r\n" },
        { $"Bcc: {Hidden}\r\n\r\nbody", "\r\nbody" },
    };

    [Theory]
    [MemberData(nameof(Mails))]
    public async Task TheBlindCopyFields_AreLeftOut_AndNothingElse(string stored, string expected)
    {
        foreach (var chunk in new[] { 1, 2, 3, 7, int.MaxValue })
            (await Give(stored, chunk)).Should().Be(expected, "read {0} bytes at a time", chunk);
    }

    [Theory]
    [InlineData("From: a@x\r\nTo: b@x\r\n\r\nBcc: in the body\r\n\r\nResent-Bcc: too\r\n")]
    [InlineData("To: b@x\r\nX-Bcc-Note: n\r\nSubject: Bcc: x\r\n Bcc: folded into the subject\r\n\r\nbody \u0000\u00FF\r")]
    [InlineData("To: b@x\nSubject: \u00E9\n\nmixed\r\nline\rends\n")]
    public async Task AnEmailWithoutABlindCopyField_IsTheSameBytes(string stored) =>
        (await Give(stored, 5)).Should().Be(stored);

    [Theory]
    [InlineData("")]
    [InlineData("\r\nBcc: hidden@example.com\r\n\r\nbody")] // starts with an empty line
    [InlineData("just text")]
    [InlineData(" Bcc: hidden@example.com\r\nTo: b@x\r\n\r\n")] // starts folded
    [InlineData("To: b@x\r\nnot a field\r\nBcc: hidden@example.com\r\n\r\n")]
    [InlineData("To: b@x\rBcc: hidden@example.com\r\n\r\n")] // a lone carriage return
    [InlineData("To: b@x\r\r\nBcc: hidden@example.com\r\n\r\n")]
    [InlineData("To: b@x\r\nB cc: hidden@example.com\r\n\r\n")]
    [InlineData("To: b@x\r\nB\u00A0cc: hidden@example.com\r\n\r\n")]
    [InlineData("To: b@x\r\nFrom a@x Mon\r\nBcc: hidden@example.com\r\n\r\n")] // a mailbox line elsewhere
    [InlineData("From a@x Mon\r\n\r\nBcc: hidden@example.com")] // a mailbox line only
    [InlineData("\u00FF\u00FET\u0000o\u0000:\u0000")] // UTF-16
    public async Task AHeaderThatCannotBeRead_GivesNoFile_AndClosesTheStoredOne(string stored)
    {
        var stream = new ChunkStream(Encoding.Latin1.GetBytes(stored), 4);
        (await PortalEmailFile.OpenAsync(Email, stream, CancellationToken.None)).Should().BeNull();
        stream.Closed.Should().BeTrue();
    }

    [Fact]
    public async Task TheHeaderIsReadUpToTheLimit_AndNotBeyondIt()
    {
        string Mail(int headerBytes)
        {
            const string end = "\r\nBcc: hidden@example.com\r\n";
            var text = new StringBuilder("X: ");
            text.Append('a', headerBytes - text.Length - end.Length).Append(end);
            return text.Append("\r\nbody").ToString();
        }

        (await Give(Mail(PortalEmailFile.MaxHeaderBytes - 2))).Should().EndWith("a\r\n\r\nbody").And.NotContain(Hidden);
        (await Give(Mail(PortalEmailFile.MaxHeaderBytes + 1))).Should().BeNull();
    }

    [Fact]
    public async Task ALargeBody_IsStreamed_WithoutALength_AndTheStoredFileIsClosedWithIt()
    {
        var body = new byte[5_000_000];
        new Random(1).NextBytes(body);
        var stored = new ChunkStream([.. "To: b@x\r\nBcc: hidden@example.com\r\n\r\n"u8, .. body], 70_000);

        var given = await PortalEmailFile.OpenAsync(Email, stored, CancellationToken.None);

        stored.TotalRead.Should().BeLessThan(100_000, "only the header is read before the answer starts");
        given!.CanSeek.Should().BeFalse("a length would be the stored file's");
        using var all = new MemoryStream();
        await given.CopyToAsync(all);
        all.ToArray().Should().Equal([.. "To: b@x\r\n\r\n"u8, .. body]);
        stored.Closed.Should().BeFalse();
        await given.DisposeAsync();
        stored.Closed.Should().BeTrue();
    }

    [Fact]
    public async Task AStorageFault_IsNotServed_AndClosesTheStoredFile()
    {
        var stored = new ChunkStream("To: b@x\r\nBcc: hidden@example.com\r\n"u8.ToArray(), 4) { FaultAtEnd = true };
        await FluentActions.Awaiting(() => PortalEmailFile.OpenAsync(Email, stored, CancellationToken.None)).Should().ThrowAsync<IOException>();
        stored.Closed.Should().BeTrue();
    }

    [Fact]
    public async Task AnotherFileType_IsTheStoredStreamItself()
    {
        var stored = new MemoryStream("Bcc: hidden@example.com\r\n\r\n"u8.ToArray());
        (await PortalEmailFile.OpenAsync(new DocumentScopeRead(null, "notes.txt", default), stored, CancellationToken.None))
            .Should().BeSameAs(stored);
    }

    [Theory]
    [InlineData("a.eml", true)]
    [InlineData("A.EML", true)]
    [InlineData("a.eml ", true)]
    [InlineData("a.eml.", true)]
    [InlineData("a.eml.pdf", false)]
    [InlineData("a.msg", false)]
    [InlineData("eml", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void AnEmailName_IsKnownByItsExtension(string? name, bool expected)
    {
        PortalEmailFile.IsEmailName(name).Should().Be(expected);
        new DocumentScopeRead(null, name, default).IsEmailFile.Should().Be(expected);
    }

    /// <summary>Gives at most <c>chunk</c> bytes a read, and records what was read and whether it was closed.</summary>
    private sealed class ChunkStream(byte[] bytes, int chunk) : MemoryStream(bytes)
    {
        public long TotalRead { get; private set; }
        public bool Closed { get; private set; }
        public bool FaultAtEnd { get; init; }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var count = base.Read(buffer.Span[..Math.Min(chunk, buffer.Length)]);
            if (count == 0 && FaultAtEnd)
                throw new IOException("storage");
            TotalRead += count;
            return ValueTask.FromResult(count);
        }

        protected override void Dispose(bool disposing)
        {
            Closed = true;
            base.Dispose(disposing);
        }
    }
}
