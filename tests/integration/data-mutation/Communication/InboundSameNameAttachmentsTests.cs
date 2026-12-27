using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Graph.Models;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Tests.Services.Communication;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using DataverseEntity = Microsoft.Xrm.Sdk.Entity;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Communication;

/// <summary>
/// spaarkeai-word-add-in-r1 task 145 (D2): a mailbox-captured email with two DIFFERENT attachments of the same name. The
/// inbound upload stored every attachment at <c>{communicationId:N}_{name}</c> through the path-keyed PUT that replaces
/// silently, so the second file overwrote the first and both documents pointed at one item holding the second file's
/// bytes. Each document must read back its own bytes; a name that occurs once keeps today's exact path.
/// </summary>
/// <remarks>
/// The real <see cref="IncomingCommunicationProcessor"/> attachment loop, doubled only at its module boundaries: the SPE
/// facade (a drive keyed by path), the Dataverse rows, and the noise filter (<see cref="InboundMailWorld"/>).
/// </remarks>
[Trait("status", "task-145-word-add-in-r1")]
public partial class InboundSameNameAttachmentsTests
{
    private const string ArchiveDrive = "b!archive";
    private static readonly Guid CommunicationId = Guid.Parse("14514514-0145-4145-8145-00000000c0c0");

    [Fact]
    public async Task TwoDifferentAttachmentsWithTheSameName_AreStoredAsTwoFiles_EachDocumentHoldingItsOwnBytes()
    {
        var world = new World();
        var first = Bytes(1);
        var second = Bytes(2);

        await world.Processor.ProcessIncomingAttachmentsAsync(
            new List<Attachment> { File("report.pdf", first), File("report.pdf", second) },
            "intake@contoso.com", Run(), CommunicationId,
            Sprk.Bff.Api.Services.Dataverse.RecordOwnerResolution.Owned(RecordOwnershipResolverDouble.DefaultTeamId),
            CancellationToken.None);

        var documents = world.Documents();
        documents.Should().HaveCount(2, "each attachment is its own document");
        documents.Select(d => (string)d["sprk_documentname"]).Should().Equal(new[] { "report.pdf", "report (2).pdf" },
            "task 146: the second document of a repeated name carries its stored file's \" (2)\"");
        documents.Select(d => world.Drive.BytesOf((string)d["sprk_graphitemid"]))
            .Should().BeEquivalentTo(new[] { first, second }, o => o.WithStrictOrdering(), "each document reads back its own file");
    }

    [Fact]
    public async Task ANameThatOccursOnce_KeepsTodaysExactStoredPath()
    {
        var world = new World();

        await world.Processor.ProcessIncomingAttachmentsAsync(
            new List<Attachment> { File("report.pdf", Bytes(1)), File("brief.pdf", Bytes(2)) },
            "intake@contoso.com", Run(), CommunicationId,
            Sprk.Bff.Api.Services.Dataverse.RecordOwnerResolution.Owned(RecordOwnershipResolverDouble.DefaultTeamId),
            CancellationToken.None);

        world.Drive.Names.Should().BeEquivalentTo($"{CommunicationId:N}_report.pdf", $"{CommunicationId:N}_brief.pdf");
    }

    [Fact]
    public async Task ARetryOfTheSameMessage_WritesTheSameStoredNames_AndNoThirdFile()
    {
        var world = new World();
        var attachments = new List<Attachment> { File("report.pdf", Bytes(1)), File("report.pdf", Bytes(2)) };
        var owner = Sprk.Bff.Api.Services.Dataverse.RecordOwnerResolution.Owned(RecordOwnershipResolverDouble.DefaultTeamId);

        await world.Processor.ProcessIncomingAttachmentsAsync(attachments, "intake@contoso.com", Run(), CommunicationId, owner, CancellationToken.None);
        var firstRun = world.Drive.Names.ToList();
        await world.Processor.ProcessIncomingAttachmentsAsync(attachments, "intake@contoso.com", Run(), CommunicationId, owner, CancellationToken.None);

        world.Drive.Names.Should().BeEquivalentTo(firstRun, "a retry adds no third item");
        world.Documents().Should().HaveCount(2, "and no third document (#2625)");
        firstRun.Should().BeEquivalentTo($"{CommunicationId:N}_report.pdf", $"{CommunicationId:N}_report (2).pdf");
    }

    // ── Helpers ────────────────────────────────────────────────────────────────────────────────────────────────────

    private static byte[] Bytes(byte seed) => Enumerable.Range(0, 30_000).Select(i => (byte)((i * 7 + seed) % 251)).ToArray();

    private static FileAttachment File(string name, byte[] bytes) => new()
    {
        Name = name,
        ContentType = "application/pdf",
        ContentBytes = bytes,
    };

    private static InboundRun Run() => new(null, "graph-msg-145", Guid.Empty, NullLogger.Instance);

    /// <summary>The inbound mail world with the email's row in it: filed to nothing, owned by the default team.</summary>
    private sealed class World
    {
        private readonly InboundMailWorld _mail = new();

        public World() => _mail.Seed(new DataverseEntity("sprk_communication", CommunicationId)
        {
            ["ownerid"] = new Microsoft.Xrm.Sdk.EntityReference("team", RecordOwnershipResolverDouble.DefaultTeamId),
        });

        public IncomingCommunicationProcessor Processor => _mail.Processor;

        public InboundMailWorld.Drive Drive => _mail.Files;

        public IReadOnlyList<DataverseEntity> Documents() => Rows("sprk_document");

        /// <summary>Task 146: every row the loop created of <paramref name="logicalName"/>, in order.</summary>
        public IReadOnlyList<DataverseEntity> Rows(string logicalName) => _mail.All(logicalName);
    }
}
