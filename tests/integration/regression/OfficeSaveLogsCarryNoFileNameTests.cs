// spaarkeai-word-add-in-r1 task 168 (owner 2026-12-24) — an Office save must not write a FILE NAME into its logs.
//
// The defect: the save path logged the document or attachment name in about twenty places: the upload, the
// name-collision steps, the duplicate check, the attachment children. A refused collision also logged the user-facing
// message, which quotes the name, and two caught exceptions were logged whole while their inner Graph error can repeat
// the upload path. Legal file names carry client and matter names, and these logs go to shared telemetry. Same rule as
// #4249 (Issue4249_UploadLogsCarryNoFileNameTests), which covers the shared upload body below this code.
//
// KEEP-path classification (ADR-038 §2 + tests/CLAUDE.md): regression — "every bug = one regression file".
// The template rule itself is held by tests/Spaarke.ArchTests/OfficeLogFileNameGuardTests.cs; these tests cover what a
// template scan cannot see: values, exception text and the user-facing message.

using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Models.Office;
using Sprk.Bff.Api.Services.Office;
using Sprk.Bff.Api.Tests.Api.Office;
using Sprk.Bff.Api.Tests.Integration.DataMutation.OfficeFinalization;
using Sprk.Bff.Api.Tests.Shared.Office;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Sprk.Bff.Api.Tests.TestInfrastructure.SharedHost;
using Sprk.Bff.Api.Workers.Office;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.Regression;

[Trait("status", "new")]
public sealed class OfficeSaveLogsCarryNoFileNameTests
    : SharedHostTest<OfficeVersionSaveSharedHost>, IClassFixture<OfficeVersionSaveSharedHost>
{
    private const string FileName = "Sentinel168 Acme Holdings v Smith.docx";
    private const string AttachmentName = "Sentinel168 Acme Holdings engagement.pdf";

    // The start of the name, and a part that would survive a partial redaction (plain and URL-escaped).
    private static readonly string[] Forbidden = ["Sentinel168", "Acme Holdings", "Acme%20Holdings"];

    public OfficeSaveLogsCarryNoFileNameTests(OfficeVersionSaveSharedHost fixture)
        : base(fixture)
    {
    }

    [Fact]
    public async Task ASave_AndTheCollisionRefusalAfterIt_LogNoFileName_WhileTheUserIsStillToldIt()
    {
        Fixture.UseWorld(new OfficeVersionSaveWorld());
        var client = Fixture.CreateClient();
        var logs = new Capture();
        Fixture.Services.GetRequiredService<ILoggerFactory>().AddProvider(logs);

        var first = await client.PostAsJsonAsync("/api/office/save", Save(MinimalDocx.Create("draft B")));
        first.StatusCode.Should().Be(HttpStatusCode.Accepted);
        logs.Lines.Should().Contain(l => l.Contains("File uploaded to SPE") && l.Contains(".docx"),
            "the save's own lines are captured, and carry the extension");

        var refused = await client.PostAsJsonAsync("/api/office/save", Save(MinimalDocx.Create("draft A")));
        refused.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await refused.Content.ReadAsStringAsync()).Should().Contain(FileName, "the user is still told which name exists");
        logs.Lines.Should().Contain(l => l.Contains("Save failed for") && l.Contains("OFFICE_020"),
            "the refusal line, which carries the user-facing message, is captured");

        logs.AssertNoFileName();
    }

    [Theory]
    [InlineData(409)]
    [InlineData(500)]
    public async Task AnUploadThatFails_LogsNoFileName_EvenWhenTheInnerErrorNamesIt(int status)
    {
        // As UploadSessionManager throws it: a nameless message over Graph's own error, which quotes the path.
        var graph = new InvalidOperationException($"The item {FileName} ({Uri.EscapeDataString(FileName)}) could not be written.");
        Exception thrown = status == 409
            ? new SpaarkeStorageException("A file with this name already exists in this location", 409, "nameAlreadyExists", graph)
            : new InvalidOperationException("Failed to upload file", graph);
        var store = SpeStore();
        store.Setup(s => s.UploadSmallAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Stream>(),
                It.IsAny<ConflictBehavior>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(thrown);
        var logs = new Capture();

        var result = await new OfficeStorageUploader(store.Object, new Capture.For<OfficeStorageUploader>(logs))
            .UploadToSpeAsync("b!drive-168", FileName, new MemoryStream([1]), CancellationToken.None);

        result.Success.Should().BeFalse();
        result.IsNameCollision.Should().Be(status == 409);
        logs.Lines.Should().Contain(l => l.Contains("b!drive-168") && l.Contains(".docx"));
        if (status == 500)
            logs.Lines.Should().Contain(l => l.Contains(nameof(InvalidOperationException)) && l.Contains("[file name]"),
                "the error is still logged in full, with the name taken out");
        logs.AssertNoFileName();
    }

    [Fact]
    public async Task AttachmentsOfAnEmail_StoredAndFailed_LogNoFileName()
    {
        const string failing = "Sentinel168 Acme Holdings bad|name.pdf"; // stored under its sanitized name
        var logs = new Capture();
        var world = new UploadFinalizationSameNameAttachmentsTests.World(
            new Capture.For<UploadFinalizationWorker>(logs),
            Attachment("a1", AttachmentName, 1), Attachment("a2", failing, 2));
        world.Spe
            .Setup(s => s.UploadSmallAsync(It.IsAny<string>(), It.Is<string>(p => p.Contains("bad")), It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Failed to upload file",
                new InvalidOperationException($"The item {SpeUploadPath.SanitizeFileName(failing)} is refused.")));

        (await world.Worker.ProcessAsync(world.Message(world.Payload(selection: [AttachmentName, failing])), CancellationToken.None))
            .IsSuccess.Should().BeFalse("#4848: a first save with an attachment missing is retried");

        world.Created.Should().ContainSingle().Which.Name.Should().Be(AttachmentName, "the record keeps its name");
        logs.Lines.Should().Contain(l => l.Contains("User selected"), "the add-in sends the ticked names on every such save");
        logs.Lines.Should().Contain(l => l.Contains("Created child document") && l.Contains(".pdf"));
        logs.Lines.Should().Contain(l => l.Contains("Failed to process an attachment") && l.Contains("[file name]"),
            "the failure is still logged in full, with the name taken out");
        logs.AssertNoFileName();
    }

    [Fact]
    public async Task ARepeatedAttachmentName_ThatFailsUnderItsNumberedStoredName_LogsNoFileName()
    {
        const string stored = "Sentinel168 Acme Holdings engagement (2).pdf"; // the second of one name is stored numbered
        var logs = new Capture();
        var world = new UploadFinalizationSameNameAttachmentsTests.World(
            new Capture.For<UploadFinalizationWorker>(logs),
            Attachment("a1", AttachmentName, 1), Attachment("a2", AttachmentName, 2));
        world.Spe
            .Setup(s => s.UploadSmallAsync(It.IsAny<string>(), It.Is<string>(p => p.EndsWith(stored)), It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Failed to upload file",
                new InvalidOperationException($"The item {stored} is refused.")));

        (await world.Worker.ProcessAsync(world.Message(world.Payload(selection: [AttachmentName])), CancellationToken.None))
            .IsSuccess.Should().BeFalse("#4848: a first save with an attachment missing is retried");

        world.Created.Should().ContainSingle("the numbered one failed");
        logs.Lines.Should().Contain(l => l.Contains("Failed to process an attachment") && l.Contains("[file name]"));
        logs.AssertNoFileName();
    }

    private static SaveRequest Save(byte[] bytes) => new()
    {
        ContentType = SaveContentType.Document,
        TargetEntity = new SaveEntityReference { EntityType = "matter", EntityId = Guid.Parse("16816816-0168-4168-8168-0000000000aa") },
        Document = new DocumentMetadata { FileName = FileName, ContentBase64 = Convert.ToBase64String(bytes) },
    };

    private static AttachmentReference Attachment(string id, string name, byte seed)
    {
        var bytes = Enumerable.Range(0, 8 * 1024).Select(i => (byte)(i * seed)).ToArray();
        return new AttachmentReference
        {
            AttachmentId = id,
            FileName = name,
            ContentType = "application/pdf",
            Size = bytes.Length,
            ContentBase64 = Convert.ToBase64String(bytes),
        };
    }

    private static Mock<SpeFileStore> SpeStore()
    {
        var gcf = Mock.Of<IGraphClientFactory>();
        return new Mock<SpeFileStore>(MockBehavior.Loose,
            new ContainerOperations(gcf, TestSpeOwnership.AllowAll(gcf), Mock.Of<ILogger<ContainerOperations>>()),
            new DriveItemOperations(gcf, TestSpeOwnership.AllowAll(gcf), Mock.Of<ILogger<DriveItemOperations>>()),
            new UploadSessionManager(gcf, TestSpeOwnership.AllowAll(gcf), Mock.Of<IHttpClientFactory>(), Mock.Of<ILogger<UploadSessionManager>>()),
            new UserOperations(gcf, Mock.Of<ILogger<UserOperations>>()),
            null!);
    }

    /// <summary>Every line written: its text, structured values and exception, as one string.</summary>
    private sealed class Capture : ILoggerProvider, ILogger
    {
        private readonly List<string> _lines = [];

        public IReadOnlyList<string> Lines
        {
            get { lock (_lines) return _lines.ToList(); }
        }

        public void AssertNoFileName()
        {
            var leaks = Lines.Where(l => Forbidden.Any(f => l.Contains(f, StringComparison.OrdinalIgnoreCase))).ToList();
            leaks.Should().BeEmpty("no log line of an Office save may carry a file name");
        }

        public ILogger CreateLogger(string categoryName) => this;

        public void Dispose()
        {
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var values = state is IEnumerable<KeyValuePair<string, object?>> pairs
                ? string.Join("; ", pairs.Select(p => $"{p.Key}={p.Value}"))
                : "";
            lock (_lines)
                _lines.Add($"{formatter(state, exception)} | {values} | {exception}");
        }

        public sealed class For<T>(ILogger inner) : ILogger<T>
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => inner.BeginScope(state);

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
                => inner.Log(logLevel, eventId, state, exception, formatter);
        }
    }
}
