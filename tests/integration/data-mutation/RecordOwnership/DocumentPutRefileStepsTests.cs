// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/RecordOwnership/**`
//   - Justification: spaarkeai-word-add-in-r1 task 159 (uac-r2 review 2026-12-04, R2-M1b) — the steps of
//     PUT /api/v1/documents/{id} that no route test pinned before its re-file sequence moved into DocumentRefileCore: the
//     404, the re-read 200 body, the 400 / 500 mapping of a failed write, an isolation read fault carried as "unknown", and
//     a restamp that never fails the update. Each passes on the route before the extraction and after it.

using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Tests.AccessControl;
using Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping;
using Xunit;
using Directory = Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

/// <summary>R2-M1b: the document read before and after the update — the 404, and the 200 body is the re-read row.</summary>
public sealed class DocumentPutReadStepsTests : IClassFixture<DocumentPutReadFixture>
{
    private static readonly Guid Document = Guid.Parse("15915915-0000-4000-8000-0000000000d1");

    private readonly DocumentPutReadFixture _fixture;

    public DocumentPutReadStepsTests(DocumentPutReadFixture fixture)
    {
        _fixture = fixture;
        _fixture.Reset();
    }

    [Fact]
    public async Task Put_ADocumentThatDoesNotExist_Is404_AndWritesNothing()
    {
        _fixture.Read = (_, _) => null;
        using var client = _fixture.CreateClientWithRights("ReadAccess,WriteAccess,AppendToAccess");

        var response = await client.PutAsJsonAsync($"/api/v1/documents/{Document}", new { matterLookup = Guid.NewGuid() });

        response.StatusCode.Should().Be(HttpStatusCode.NotFound, await response.Content.ReadAsStringAsync());
        JsonNode.Parse(await response.Content.ReadAsStringAsync())!["title"]!.GetValue<string>().Should().Be("Document Not Found");
        _fixture.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task Put_AnswersTheDocumentAsItIsReReadAfterTheWrite()
    {
        _fixture.Read = (id, read) => new DocumentEntity { Id = id, Name = read == 1 ? "before.pdf" : "after.pdf" };
        using var client = _fixture.CreateClientWithRights("ReadAccess,WriteAccess");

        var response = await client.PutAsJsonAsync($"/api/v1/documents/{Document}", new { name = "after.pdf" });

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        body["data"]!["name"]!.GetValue<string>().Should().Be("after.pdf", "the body is the row read AFTER the write");
        body["metadata"]!["version"]!.GetValue<string>().Should().Be("v1");
        body["metadata"]!["requestId"]!.GetValue<string>().Should().NotBeNullOrWhiteSpace();
        _fixture.Writes.Should().Equal(Document.ToString());
        _fixture.Reads.Should().Be(2, "once to find the document, once after the write");
    }
}

/// <summary>R2-M1b: a failed write maps to 400 / 500, and a restamp that fails never fails the update.</summary>
public sealed class DocumentPutWriteStepsTests : IClassFixture<DocumentRefileRestampFixture>
{
    private static readonly Guid MatterB = Guid.Parse("b0000000-0000-0000-0000-00000000000b");
    private static readonly Guid Document = Guid.Parse("15600000-0000-0000-0000-000000000d01");
    private static readonly Guid TodoUnderDocument = Guid.Parse("15600000-0000-0000-0000-000000000107");

    private readonly DocumentRefileRestampFixture _fixture;

    public DocumentPutWriteStepsTests(DocumentRefileRestampFixture fixture)
    {
        _fixture = fixture;
        _fixture.Reset();
        _fixture.Reseed();
        _fixture.OnDocumentUpdated = null;
    }

    [Fact]
    public async Task Put_WhenTheWriteRejectsAnArgument_Is400_WithTheMessage()
    {
        _fixture.OnDocumentUpdated = (_, _) => throw new ArgumentException("Test: the description is too long.");
        using var client = _fixture.CreateClientWithRights("ReadAccess,WriteAccess");

        var response = await client.PutAsJsonAsync($"/api/v1/documents/{Document}", new { description = "x" });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Contain("Test: the description is too long.");
    }

    [Fact]
    public async Task Put_WhenTheWriteFaults_Is500_AndNamesNoFault()
    {
        _fixture.OnDocumentUpdated = (_, _) => throw new InvalidOperationException("Test: Dataverse is down.");
        using var client = _fixture.CreateClientWithRights("ReadAccess,WriteAccess,AppendToAccess");

        var response = await client.PutAsJsonAsync($"/api/v1/documents/{Document}", new { matterLookup = MatterB });

        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        var body = await response.Content.ReadAsStringAsync();
        body.Should().Contain("An unexpected error occurred while updating the document").And.Contain("traceId");
        body.Should().NotContain("Dataverse is down");
        _fixture.World.Lookup("sprk_todo", TodoUnderDocument, "sprk_regardingmatter").Should().NotBe(MatterB,
            "a failed write is followed by no restamp");
    }

    [Fact]
    public async Task Put_WhenTheRestampOfAChildFails_TheUpdateStands_200()
    {
        _fixture.World.FailWrite("sprk_todo", TodoUnderDocument);
        using var client = _fixture.CreateClientWithRights("ReadAccess,WriteAccess,AppendToAccess");

        var response = await client.PutAsJsonAsync($"/api/v1/documents/{Document}", new { matterLookup = MatterB });

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        _fixture.UpdatedDataverseDocumentIds.Should().ContainSingle().Which.Should().Be(Document.ToString());
        _fixture.World.Lookup("sprk_todo", TodoUnderDocument, "sprk_regardingmatter").Should().NotBe(MatterB,
            "the child's restamp failed and is left to the reconciliation job");
    }
}

/// <summary>R2-M1b: the isolation read before the move faults — "unknown": the update is written, nothing is taken off.</summary>
public sealed class DocumentPutIsolationReadFaultTests : IClassFixture<DocumentRefileOwnershipTestFixture>
{
    private readonly DocumentRefileOwnershipTestFixture _fixture;

    public DocumentPutIsolationReadFaultTests(DocumentRefileOwnershipTestFixture fixture)
    {
        _fixture = fixture;
        _fixture.Reset();
    }

    [Fact]
    public async Task Put_MovingOutOfASecureMatter_WhenTheIsolationReadFaults_IsWritten_AndTakesNoSharesOff()
    {
        // As DocumentPut_MovingOutOfASecureMatter_ByAFullAccessHolder_TakesTheMirroredSharesOff, except that the read of
        // whether the document was isolated BEFORE the move faults (its first read): the move is still made, and the
        // mirrored shares stay — an unknown is never read as "was isolated" (nothing is removed or released).
        var documentId = DocumentRefileOwnershipTestFixture.SecureDocument;
        _fixture.ShareWorld.Set("sprk_document", documentId, "sprk_matter",
            new EntityReference("sprk_matter", DocumentRefileOwnershipTestFixture.OrdinaryMatter));
        _fixture.ShareWorld.TransientRowReadFaultsOf("sprk_document", documentId, read => read == 1);
        using var client = _fixture.CreateClientWithRights("ReadAccess,WriteAccess,AppendToAccess,DeleteAccess");

        var response = await client.PutAsJsonAsync(
            $"/api/v1/documents/{documentId}", new { matterLookup = DocumentRefileOwnershipTestFixture.OrdinaryMatter });

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        _fixture.ShareWorld.TransientRowReadFaultsFired("sprk_document", documentId).Should().Be(1, "the isolation read faulted");
        _fixture.UpdatedDataverseDocumentIds.Should().Contain(documentId.ToString());
        _fixture.World.Assignments.Should().Equal(("sprk_document", documentId, Directory.ChildTeam));
        _fixture.ShareTable.MaskOf("sprk_document", documentId, DataversePrincipalRef.User(DocumentRefileOwnershipTestFixture.Sharee))
            .Should().Be(DocumentRefileOwnershipTestFixture.CollaborateMask, "an unknown isolation removes nothing");
    }
}

/// <summary>The document-route host with a document service whose reads a test states (<see cref="Read"/>).</summary>
public sealed class DocumentPutReadFixture : DocumentDestroyAuthorizationTestFixture
{
    private int _reads;

    /// <summary>The answer to the n-th read (1-based) of a document id; null = not found.</summary>
    public Func<string, int, DocumentEntity?> Read { get; set; } = (id, _) => new DocumentEntity { Id = id, Name = "Test Document" };

    public ConcurrentQueue<string> Writes { get; } = new();

    public int Reads => _reads;

    public new void Reset()
    {
        base.Reset();
        Writes.Clear();
        _reads = 0;
        Read = (id, _) => new DocumentEntity { Id = id, Name = "Test Document" };
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);

        builder.ConfigureTestServices(services =>
        {
            var documents = new Mock<IDocumentDataverseService>();
            documents
                .Setup(d => d.GetDocumentAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Returns((string id, CancellationToken _) => Task.FromResult(Read(id, Interlocked.Increment(ref _reads))));
            documents
                .Setup(d => d.UpdateDocumentAsync(It.IsAny<string>(), It.IsAny<UpdateDocumentRequest>(), It.IsAny<CancellationToken>()))
                .Returns((string id, UpdateDocumentRequest _, CancellationToken _) =>
                {
                    Writes.Enqueue(id);
                    return Task.CompletedTask;
                });
            services.RemoveAll<IDocumentDataverseService>();
            services.AddSingleton(documents.Object);
        });
    }
}
