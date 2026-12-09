// spaarke-ip-module-r1 task 030, the uac-r2 search question (2026-12-09). Search authorizes a document's row by its indexed PARENT:
// scope=entity by the parent the caller may read, scope=all by each row's own parent. DocumentIndexParentResolver never names an IP
// family or right as a parent, so a document filed under matter M AND an IP family F was indexed with M as its parent, and a caller
// who can read M (but not F) got its title and snippets. Nothing else stops that caller: an IP family is always ordinary in R1
// (walls are task 031's), so secure-if-any never makes the document Secure-team owned, and the caller-scoped document trim lets every
// reader of M's business unit through (the trim below keeps every document, as Dataverse would). The fix holds such a document back
// from every parent until search can authorize an IP record (task 031/032).
//
// Real: DocumentIndexParentResolver (over CoreAncestorResolver), both search routes, their filters and handlers, AuthorizationService,
// the per-row parent check and the /index-file route handler. Substituted only at module boundaries (ADR-038): the Dataverse rows
// (IGenericEntityService, answering only the columns asked), the access-data source (what Dataverse answers for the caller), the
// document index (it returns the rows the resolver's parents were written to) and the retrieval trim.

using System.Reflection;
using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Core.Auth;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Ai;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Models.Ai.SemanticSearch;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Tests.AccessControl;
using Xunit;
using SearchAuthHost = Sprk.Bff.Api.Tests.Integration.Auth.Ai.SearchAuthorizationSharedMethodTests.SearchAuthHost;

namespace Sprk.Bff.Api.Tests.Integration.Auth.Ai;

[Trait("category", "authorization")]
public sealed class IpFiledDocumentSearchAuthorizationTests
{
    private static readonly Guid Matter = Guid.Parse("030a0000-0000-4000-8000-0000000000a1");
    private static readonly Guid Family = Guid.Parse("030a0000-0000-4000-8000-0000000000f1");
    private static readonly Guid Right = Guid.Parse("030a0000-0000-4000-8000-0000000000e1");
    private static readonly Guid Event = Guid.Parse("030a0000-0000-4000-8000-0000000000c1");

    /// <summary>Filed under the matter and the IP family.</summary>
    private static readonly Guid MatterAndFamily = Guid.Parse("030a0000-0000-4000-8000-000000000d01");

    /// <summary>Filed under the matter and an IP right.</summary>
    private static readonly Guid MatterAndRight = Guid.Parse("030a0000-0000-4000-8000-000000000d02");

    /// <summary>Filed under the matter only (must-not-fire).</summary>
    private static readonly Guid MatterOnly = Guid.Parse("030a0000-0000-4000-8000-000000000d03");

    /// <summary>Related only to an event that regards the matter and is stamped with the IP family.</summary>
    private static readonly Guid UnderAnIpEvent = Guid.Parse("030a0000-0000-4000-8000-000000000d04");

    /// <summary>Filed under the IP family only.</summary>
    private static readonly Guid FamilyOnly = Guid.Parse("030a0000-0000-4000-8000-000000000d05");

    private readonly Dictionary<(string Table, Guid Id), Entity> _rows = new();
    private readonly Mock<IGenericEntityService> _dataverse = new();

    public IpFiledDocumentSearchAuthorizationTests()
    {
        Document(MatterAndFamily, ("sprk_matter", "sprk_matter", Matter), ("sprk_relatedipfamily", "sprk_ipfamily", Family));
        Document(MatterAndRight, ("sprk_matter", "sprk_matter", Matter), ("sprk_relatedipright", "sprk_ipright", Right));
        Document(MatterOnly, ("sprk_matter", "sprk_matter", Matter));
        Document(UnderAnIpEvent, ("sprk_relatedevent", "sprk_event", Event));
        Document(FamilyOnly, ("sprk_relatedipfamily", "sprk_ipfamily", Family));
        _rows[("sprk_event", Event)] = Row("sprk_event", Event,
            ("sprk_regardingmatter", "sprk_matter", Matter), ("sprk_regardingipfamily", "sprk_ipfamily", Family));

        // Dataverse answers only the columns it is asked for, so a derivation that does not ask for a link never sees it.
        _dataverse
            .Setup(d => d.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string table, Guid id, string[] columns, CancellationToken _) =>
            {
                if (!_rows.TryGetValue((table, id), out var stored))
                {
                    return null!;
                }

                var answered = new Entity(table, id);
                foreach (var column in columns.Where(stored.Contains))
                {
                    answered[column] = stored[column];
                }

                return answered;
            });
    }

    private void Document(Guid id, params (string Column, string Target, Guid Id)[] links) =>
        _rows[("sprk_document", id)] = Row("sprk_document", id, links);

    private static Entity Row(string table, Guid id, params (string Column, string Target, Guid Id)[] links)
    {
        var row = new Entity(table, id);
        foreach (var (column, target, linked) in links)
        {
            row[column] = new EntityReference(target, linked);
        }

        return row;
    }

    /// <summary>
    /// The real resolver. An event carries the four <c>sprk_regarding{core}</c> stamps and the family stamp
    /// (<c>sprk_regardingipfamily</c>, live since task 015); the secure-flag reader answers "not secure" (an IP family is always
    /// ordinary in R1).
    /// </summary>
    private DocumentIndexParentResolver Resolver()
    {
        IReadOnlySet<string> eventColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "sprk_regardingproject", "sprk_regardingmatter", "sprk_regardingworkassignment", "sprk_regardingservicerequest",
            "sprk_regardingipfamily",
        };

        return new DocumentIndexParentResolver(
            _dataverse.Object,
            new CoreAncestorResolver(_dataverse.Object, (string _, CancellationToken _) => Task.FromResult(eventColumns),
                NullLogger<CoreAncestorResolver>.Instance),
            new GrantPolicyTestDoubles.FlagStubParticipationService(new Sprk.Bff.Api.Infrastructure.ExternalAccess.RootRecordFlags(
                IsSecure: false, IsRestricted: false)),
            NullLogger<DocumentIndexParentResolver>.Instance);
    }

    /// <summary>How an indexing path asks for the parent: by id (the app-only job, the upload enqueuer) or with the document
    /// already read (Send-to-Index, <c>/index-file</c>).</summary>
    public enum IndexingPath
    {
        ById,
        DocumentRead,
    }

    /// <summary>The parent the document's chunks are written with, decided as the indexing path decides it.</summary>
    private async Task<IndexParentDecision> DecideAsync(Guid document, IndexingPath path)
    {
        if (path == IndexingPath.ById)
        {
            return await Resolver().DecideAsync(document.ToString(), CancellationToken.None);
        }

        // Spaarke.Dataverse.DocumentEntity carries the typed matter; the resolver reads the other links.
        var stored = _rows[("sprk_document", document)];
        var entity = new DocumentEntity
        {
            Id = document.ToString(),
            Name = "doc.docx",
            MatterId = stored.GetAttributeValue<EntityReference>("sprk_matter")?.Id.ToString(),
            MatterName = stored.Contains("sprk_matter") ? "Acme v. Widget" : null,
        };
        return await Resolver().DecideAsync(entity, CancellationToken.None);
    }

    /// <summary>The index after every document was written with its decided parent.</summary>
    private async Task<SearchResult[]> IndexAsync(IndexingPath path, params Guid[] documents)
    {
        var rows = new List<SearchResult>();
        foreach (var document in documents)
        {
            var parent = (await DecideAsync(document, path)).Parent;
            rows.Add(new SearchResult
            {
                DocumentId = document.ToString(),
                Name = "Patent strategy memo",
                ParentEntityType = parent?.EntityType,
                ParentEntityId = parent?.EntityId,
                DriveId = "drive-030",
                SpeFileId = "item-" + document.ToString("N"),
                CombinedScore = 0.9,
            });
        }

        return rows.ToArray();
    }

    [Theory(DisplayName = "Task 030 (uac-r2): a caller who can read only the matter finds, in record search, the matter-only document and none filed under an IP family or right, or under an event in a family")]
    [InlineData(IndexingPath.ById)]
    [InlineData(IndexingPath.DocumentRead)]
    public async Task ScopeEntity_ACallerWhoReadsOnlyTheMatter_FindsNoIpFiledDocument(IndexingPath path)
    {
        await using var host = await SearchAuthHost.StartAsync();
        host.Access.Grant("sprk_matters", Matter, AccessRights.Read);
        host.Search.Returns(await IndexAsync(path, MatterAndFamily, MatterAndRight, MatterOnly, UnderAnIpEvent));

        var (direct, rest) = await host.DocumentsDirectThenRestAsync(new SemanticSearchRequest
        {
            Query = "patent",
            Scope = SearchScope.Entity,
            EntityType = "matter",
            EntityId = Matter.ToString(),
        });

        direct.Outcome.Should().Be(SemanticSearchAccessOutcome.Allowed);
        direct.Response!.Results.Select(r => r.DocumentId).Should().Equal(
            [MatterOnly.ToString()],
            "an IP-filed document is held back from the matter's search; the matter-only document still answers");
        rest.StatusCode.Should().Be(System.Net.HttpStatusCode.OK);
        await host.AssertSameBodyAsync(rest, direct.Response);
    }

    [Theory(DisplayName = "Task 030 (uac-r2): cross-record search (scope=all) returns the matter-only document and no IP-filed one to a caller who can read only the matter")]
    [InlineData(IndexingPath.ById)]
    [InlineData(IndexingPath.DocumentRead)]
    public async Task ScopeAll_ACallerWhoReadsOnlyTheMatter_FindsNoIpFiledDocument(IndexingPath path)
    {
        await using var host = await SearchAuthHost.StartAsync();
        host.Access.Grant("sprk_matters", Matter, AccessRights.Read);
        host.Search.Returns(await IndexAsync(path, MatterAndFamily, MatterAndRight, MatterOnly, UnderAnIpEvent));

        var (direct, rest) = await host.DocumentsDirectThenRestAsync(new SemanticSearchRequest
        {
            Query = "patent",
            Scope = SearchScope.All,
            Options = new SearchOptions { Limit = 10 },
        });

        direct.Outcome.Should().Be(SemanticSearchAccessOutcome.Allowed);
        direct.Response!.Results.Select(r => r.DocumentId).Should().Equal(
            [MatterOnly.ToString()],
            "a row with no parent cannot be authorized by one, so it fails closed");
        rest.StatusCode.Should().Be(System.Net.HttpStatusCode.OK);
        await host.AssertSameBodyAsync(rest, direct.Response);
    }

    [Theory(DisplayName = "Task 030 (uac-r2): an IP-filed document's decision is the rule's fail-closed answer: no parent, an answer an index write stores, and no substitute")]
    [InlineData(IndexingPath.ById)]
    [InlineData(IndexingPath.DocumentRead)]
    public async Task TheDecision_ForAnIpFiledDocument_IsNoParent_StoredAndNotSubstituted(IndexingPath path)
    {
        foreach (var document in new[] { MatterAndFamily, MatterAndRight, UnderAnIpEvent, FamilyOnly })
        {
            var decision = await DecideAsync(document, path);

            decision.Parent.Should().BeNull(document.ToString());
            decision.Decided.Should().BeFalse("no caller may substitute a parent of its own ({0})", document);
            decision.RowUnreadable.Should().BeFalse("'no parent' replaces the parent already on the chunks ({0})", document);
        }

        var matterOnly = await DecideAsync(MatterOnly, path);
        matterOnly.Parent.Should().Be(new ParentEntityContext("matter", Matter.ToString(), matterOnly.Parent!.EntityName));
        matterOnly.Decided.Should().BeTrue();
    }

    [Fact(DisplayName = "Task 030 (uac-r2): /index-file of a document filed only under an IP family writes no parent, never the record the body names")]
    public async Task IndexFile_ADocumentFiledOnlyUnderAnIpFamily_IsNotIndexedUnderTheBodysParent()
    {
        var files = new Mock<IFileIndexingService>();
        FileIndexRequest? indexed = null;
        files
            .Setup(f => f.IndexFileAsync(It.IsAny<FileIndexRequest>(), It.IsAny<HttpContext>(), It.IsAny<CancellationToken>()))
            .Callback<FileIndexRequest, HttpContext, CancellationToken>((request, _, _) => indexed = request)
            .ReturnsAsync(FileIndexingResult.Succeeded(chunksIndexed: 2, duration: TimeSpan.FromSeconds(1)));
        var documents = new Mock<IDocumentDataverseService>();
        documents
            .Setup(d => d.GetDocumentAsync(FamilyOnly.ToString(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DocumentEntity { Id = FamilyOnly.ToString(), Name = "doc.docx", GraphDriveId = "drive-030", GraphItemId = "item-030" });
        var names = new Mock<ISearchIndexNameResolver>();
        names.Setup(n => n.GetDefaultIndexName()).Returns("spaarke-files-index");

        // The body names a matter the route filter let the caller append to: before the hold, a row naming no searchable record
        // took the body's parent.
        var body = new FileIndexRequest
        {
            TenantId = "a221a95e-6abc-4434-aecc-e48338a1b2f2",
            DriveId = "drive-030",
            ItemId = "item-030",
            FileName = "doc.docx",
            DocumentId = FamilyOnly.ToString(),
            ParentEntity = new ParentEntityContext("matter", Matter.ToString(), "Acme v. Widget"),
        };
        var caller = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("tid", body.TenantId)], "test")),
        };

        var handler = typeof(RagEndpoints).GetMethod("IndexFile", BindingFlags.NonPublic | BindingFlags.Static)!;
        await (Task<IResult>)handler.Invoke(null,
        [
            body, files.Object, documents.Object, names.Object, Resolver(), caller, NullLoggerFactory.Instance, CancellationToken.None,
        ])!;

        indexed.Should().NotBeNull("the file is still indexed, with no parent");
        indexed!.ParentEntity.Should().BeNull();
        indexed.ReplaceParentEntity.Should().BeTrue("'no parent' replaces any parent an earlier index left on the chunks");
    }
}
