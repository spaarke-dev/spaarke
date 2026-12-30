// REGRESSION — GitHub #3699: two request-phase cases of a document search were left as they were by #3494.
//   1. scope=documentIds had no overall time limit: during a Dataverse outage the readability checks of up to 100 named documents and
//      the external-document narrowing could run past the App Service front end's limit (about 230 s), and the caller got a 499.
//   2. A request-phase check that could not run read as "no access": a scope=entity parent check that faulted or ran out of time
//      answered 403 ENTITY_ACCESS_DENIED, and a scope=documentIds list where no check answered answered 403 NO_READABLE_DOCUMENTS.
//
// Now a request-phase check that could not run answers "could not check", never a denial:
//   - scope=entity, no answer (out of time, faulted or thrown):            503 ACCESS_CHECK_UNAVAILABLE; the search never runs;
//   - scope=documentIds, no id answered (or none readable and some unanswered): 503 ACCESS_CHECK_UNAVAILABLE;
//   - scope=documentIds, some ids answered readable and some unanswered:    200 over the readable ids, ACCESS_CHECK_UNAVAILABLE and
//                                                                           PARTIAL_RESULTS in metadata.warnings;
//   - the readability read and the external narrowing share one limit (SemanticSearchAuthorizationFilter.DocumentIdsCheckTimeLimit);
//   - a REAL denial is unchanged: 403 ENTITY_ACCESS_DENIED / NO_READABLE_DOCUMENTS; the healthy path is unchanged.
//
// WHAT RUNS: the production search route and MCP tool over the real shared access method, substituted only at the module boundaries
// (tests/integration/contract/Api/Mcp/Search/SearchToolsHost.cs). The time limits run on a FakeTimeProvider the test advances.

using System.Net;
using System.Text.Json;
using System.Threading.Channels;
using FluentAssertions;
using Microsoft.Extensions.Time.Testing;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Models.Ai.SemanticSearch;
using Sprk.Bff.Api.Tests.AccessControl;
using Sprk.Bff.Api.Tests.Api.Mcp.Search;
using Xunit;
using static Sprk.Bff.Api.Tests.Api.Ai.PlaybookRouteAuthorizationContractTests;
using static Sprk.Bff.Api.Tests.Api.Mcp.Search.SearchToolsTestSupport;

namespace Sprk.Bff.Api.Tests.Integration.Regression;

public sealed class Issue3699_DocumentSearchRequestPhaseUnavailableTests
{
    private const string DocumentsTool = "spaarke_search_documents";

    /// <summary>A guard against a test that hangs; it measures nothing.</summary>
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan EntityLimit = SemanticSearchAuthorizationFilter.AccessStepTimeLimit;

    private static readonly TimeSpan ListLimit = SemanticSearchAuthorizationFilter.DocumentIdsCheckTimeLimit;

    /// <summary>
    /// How long a test waits for the answer once the fake clock has passed the limit. Shorter than the limit itself, so a time limit that
    /// ran on the real clock instead of the request's would fail the test rather than pass after a real wait.
    /// </summary>
    private static readonly TimeSpan AfterTheLimit = EntityLimit / 2;

    // ---- scope=entity ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task RestSearchEntity_WhenTheParentCheckNeverAnswers_Is503AccessCheckUnavailable_NotForbidden_AndTheSearchNeverRuns()
    {
        var (host, clock, held) = await StartAsync();
        await using var started = host;
        host.DocumentIndex.Returns(Doc(Guid.NewGuid(), "SECRET-ONE"));

        var search = host.RestDocumentsAsync(EntityScope(Guid.NewGuid()));
        await held.Reader.ReadAsync().AsTask().WaitAsync(Guard);
        clock.Advance(EntityLimit);
        var rest = await search.WaitAsync(AfterTheLimit);

        rest.Status.Should().Be(HttpStatusCode.ServiceUnavailable, "a check that did not run says nothing about the caller's access");
        rest.Body.GetProperty("code").GetString().Should().Be(SearchWarningCode.AccessCheckUnavailable);
        rest.Body.GetProperty("errorCode").GetString().Should().Be(SearchWarningCode.AccessCheckUnavailable);
        rest.Body.GetProperty("detail").GetString().Should().Be("We couldn't confirm your access to this record right now. Try again in a moment.");
        rest.Body.GetRawText().Should().NotContain("SECRET").And.NotContainEquivalentOf("time");
        host.DocumentIndex.Requests.Should().BeEmpty("the request was not authorized, so nothing was searched");
    }

    [Fact]
    public async Task RestSearchEntity_WhenTheParentCheckFaults_Is503_NotForbidden()
    {
        var (host, _, held) = await StartAsync();
        await using var started = host;
        var parent = Guid.NewGuid();
        host.DocumentIndex.Returns(Doc(parent, "SECRET-ONE"));

        var search = host.RestDocumentsAsync(EntityScope(parent));
        (await held.Reader.ReadAsync().AsTask().WaitAsync(Guard)).SetResult(Snapshot(parent, AccessRights.None, faulted: true));
        var rest = await search.WaitAsync(Guard);

        rest.Status.Should().Be(HttpStatusCode.ServiceUnavailable);
        rest.Body.GetProperty("code").GetString().Should().Be(SearchWarningCode.AccessCheckUnavailable);
        host.DocumentIndex.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task RestSearchEntity_WhenTheParentCheckThrows_Is503_NotForbidden()
    {
        await using var host = await SearchToolsHost.StartAsync();
        host.Access.ThrowOnRecordCalls = new HttpRequestException("dataverse unreachable");
        host.DocumentIndex.Returns(Doc(Guid.NewGuid(), "SECRET-ONE"));

        var rest = await host.RestDocumentsAsync(EntityScope(Guid.NewGuid())).WaitAsync(Guard);

        rest.Status.Should().Be(HttpStatusCode.ServiceUnavailable);
        rest.Body.GetProperty("code").GetString().Should().Be(SearchWarningCode.AccessCheckUnavailable);
        rest.Body.GetRawText().Should().NotContain("dataverse unreachable", "the fault's text is never sent");
        host.DocumentIndex.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task RestSearchEntity_WhenDataverseAnswersNoRead_IsStillForbidden()
    {
        await using var host = await SearchToolsHost.StartAsync();
        var parent = Guid.NewGuid();
        host.Access.Grant(SearchToolsHost.Matters, parent, AccessRights.None);
        host.DocumentIndex.Returns(Doc(parent, "SECRET-ONE"));

        var rest = await host.RestDocumentsAsync(EntityScope(parent)).WaitAsync(Guard);

        rest.Status.Should().Be(HttpStatusCode.Forbidden, "a real answer of no access is a denial");
        rest.Body.GetProperty("code").GetString().Should().Be(SearchErrorCodes.EntityAccessDenied);
        rest.Body.GetProperty("detail").GetString().Should().Be("You do not have access to this record.");
        host.DocumentIndex.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task RestSearchEntity_WhenTheParentCheckAnswersInTime_ServesTheRows_Unchanged()
    {
        var clock = new FakeTimeProvider(TimeProvider.System.GetUtcNow());
        await using var host = await SearchToolsHost.StartAsync(new SearchToolsWorld { Clock = clock });
        var parent = Guid.NewGuid();
        host.Access.Grant(SearchToolsHost.Matters, parent, AccessRights.Read);
        host.DocumentIndex.Returns(Doc(parent, "Alpha"));

        var rest = await host.RestDocumentsAsync(EntityScope(parent)).WaitAsync(Guard);

        rest.Status.Should().Be(HttpStatusCode.OK);
        rest.Body.GetProperty("results").EnumerateArray().Select(r => r.GetProperty("name").GetString()).Should().Equal(["Alpha"]);
        WarningCodes(rest.Body).Should().BeEmpty();
    }

    [Fact]
    public async Task RestSearchEntity_WhenAFaultedCheckStillGrantsRead_ServesTheRows()
    {
        var (host, _, held) = await StartAsync();
        await using var started = host;
        var parent = Guid.NewGuid();
        host.DocumentIndex.Returns(Doc(parent, "Alpha"));

        var search = host.RestDocumentsAsync(EntityScope(parent));
        // A Read degraded to the read probe is marked faulted (never cached), but it IS Dataverse's answer for this request.
        (await held.Reader.ReadAsync().AsTask().WaitAsync(Guard)).SetResult(Snapshot(parent, AccessRights.Read, faulted: true));
        var rest = await search.WaitAsync(Guard);

        rest.Status.Should().Be(HttpStatusCode.OK);
        rest.Body.GetProperty("results").EnumerateArray().Select(r => r.GetProperty("name").GetString()).Should().Equal(["Alpha"]);
    }

    [Fact]
    public async Task McpSearchEntity_WhenTheParentCheckNeverAnswers_Is503AccessCheckUnavailable_NotAForbidden()
    {
        var (host, clock, held) = await StartAsync();
        await using var started = host;
        host.DocumentIndex.Returns(Doc(Guid.NewGuid(), "SECRET-ONE"));

        var call = host.CallToolAsync(DocumentsTool, new { query = "agreement", entityType = "matter", entityId = Guid.NewGuid().ToString("D") });
        await held.Reader.ReadAsync().AsTask().WaitAsync(Guard);
        clock.Advance(EntityLimit);
        var result = await call.WaitAsync(AfterTheLimit);

        IsError(result).Should().BeTrue(result.GetRawText());
        Code(result).Should().Be(SearchWarningCode.AccessCheckUnavailable);
        Status(result).Should().Be(503);
        result.GetRawText().Should().NotContain("SECRET");
    }

    [Fact]
    public async Task McpSearchEntity_WhenDataverseAnswersNoRead_IsStillA403()
    {
        await using var host = await SearchToolsHost.StartAsync();
        var parent = Guid.NewGuid();
        host.Access.Grant(SearchToolsHost.Matters, parent, AccessRights.None);

        var result = await host.CallToolAsync(DocumentsTool, new { query = "agreement", entityType = "matter", entityId = parent.ToString("D") }).WaitAsync(Guard);

        IsError(result).Should().BeTrue();
        Status(result).Should().Be(403);
        Code(result).Should().Be(SearchErrorCodes.EntityAccessDenied);
    }

    // ---- scope=documentIds -------------------------------------------------------------------------------------------

    [Fact]
    public async Task RestSearchDocumentIds_WhenNoReadabilityCheckAnswers_EndsAtTheTimeLimit_With503_NotForbidden()
    {
        var (host, clock, held) = await StartAsync(documents: true);
        await using var started = host;
        var ids = new[] { Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid() };
        host.DocumentIndex.Returns(Doc(Guid.NewGuid(), "SECRET-ONE", id: ids[0]));

        var search = host.RestDocumentsAsync(DocumentIdsScope(ids));
        var check = await held.Reader.ReadAsync().AsTask().WaitAsync(Guard);
        clock.Advance(ListLimit);
        var rest = await search.WaitAsync(AfterTheLimit);

        rest.Status.Should().Be(HttpStatusCode.ServiceUnavailable);
        rest.Body.GetProperty("code").GetString().Should().Be(SearchWarningCode.AccessCheckUnavailable);
        rest.Body.GetProperty("detail").GetString().Should().Be("We couldn't confirm your access to these documents right now. Try again in a moment.");
        rest.Body.GetRawText().Should().NotContain("SECRET");
        check.Task.IsCanceled.Should().BeTrue("the abandoned read's token is cancelled at the limit");
        host.DocumentIndex.Requests.Should().BeEmpty("nothing was confirmed readable, so nothing was searched");
    }

    [Fact]
    public async Task RestSearchDocumentIds_WhenEveryReadabilityCheckFaults_Is503_NotNoReadableDocuments()
    {
        await using var host = await SearchToolsHost.StartAsync();
        var ids = new[] { Guid.NewGuid(), Guid.NewGuid() };
        host.Access.FaultedDocuments.UnionWith(ids);
        host.DocumentIndex.Returns(Doc(Guid.NewGuid(), "SECRET-ONE", id: ids[0]));

        var rest = await host.RestDocumentsAsync(DocumentIdsScope(ids)).WaitAsync(Guard);

        rest.Status.Should().Be(HttpStatusCode.ServiceUnavailable);
        rest.Body.GetProperty("code").GetString().Should().Be(SearchWarningCode.AccessCheckUnavailable);
        host.DocumentIndex.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task RestSearchDocumentIds_WhenOneIdIsDeniedAndTheOtherNeverAnswered_Is503_BecauseNothingCanBeSaidAboutTheSecond()
    {
        await using var host = await SearchToolsHost.StartAsync();
        var denied = Guid.NewGuid();
        var faulted = Guid.NewGuid();
        host.Access.Grant(SearchToolsHost.Documents, denied, AccessRights.None);
        host.Access.FaultedDocuments.Add(faulted);

        var rest = await host.RestDocumentsAsync(DocumentIdsScope(denied, faulted)).WaitAsync(Guard);

        rest.Status.Should().Be(HttpStatusCode.ServiceUnavailable);
        rest.Body.GetProperty("code").GetString().Should().Be(SearchWarningCode.AccessCheckUnavailable);
    }

    [Fact]
    public async Task RestSearchDocumentIds_WhenEveryIdIsAnsweredUnreadable_IsStillForbiddenNoReadableDocuments()
    {
        await using var host = await SearchToolsHost.StartAsync();
        var ids = new[] { Guid.NewGuid(), Guid.NewGuid() };
        foreach (var id in ids)
        {
            host.Access.Grant(SearchToolsHost.Documents, id, AccessRights.None);
        }

        var rest = await host.RestDocumentsAsync(DocumentIdsScope(ids)).WaitAsync(Guard);

        rest.Status.Should().Be(HttpStatusCode.Forbidden, "Dataverse answered for every id: that is a real denial");
        rest.Body.GetProperty("code").GetString().Should().Be(SearchErrorCodes.NoReadableDocuments);
        host.DocumentIndex.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task RestSearchDocumentIds_WhenOneIdIsReadableAndOneNeverAnswered_SearchesOnlyTheReadableId_AndCarriesTheWarning()
    {
        await using var host = await SearchToolsHost.StartAsync();
        var readable = Guid.NewGuid();
        var faulted = Guid.NewGuid();
        host.Access.Grant(SearchToolsHost.Documents, readable, AccessRights.Read);
        host.Access.FaultedDocuments.Add(faulted);
        host.DocumentIndex.Returns(Doc(Guid.NewGuid(), "Alpha", id: readable), Doc(Guid.NewGuid(), "SECRET-UNCHECKED", id: faulted));

        var rest = await host.RestDocumentsAsync(DocumentIdsScope(readable, faulted)).WaitAsync(Guard);

        rest.Status.Should().Be(HttpStatusCode.OK);
        rest.Body.GetProperty("results").EnumerateArray().Select(r => r.GetProperty("name").GetString()).Should().Equal(["Alpha"]);
        rest.Body.GetRawText().Should().NotContain("SECRET-UNCHECKED");
        WarningCodes(rest.Body).Should().Contain(SearchWarningCode.AccessCheckUnavailable).And.Contain(SearchWarningCode.PartialResults);
        host.DocumentIndex.Requests.Should().ContainSingle().Which.DocumentIds.Should().Equal([readable.ToString("D")],
            "only the id confirmed readable reaches the index");
    }

    [Fact]
    public async Task RestSearchDocumentIds_WhenOneIdIsReadableAndOneAnsweredUnreadable_ServesTheReadableId_WithNoWarning()
    {
        await using var host = await SearchToolsHost.StartAsync();
        var readable = Guid.NewGuid();
        var denied = Guid.NewGuid();
        host.Access.Grant(SearchToolsHost.Documents, readable, AccessRights.Read);
        host.Access.Grant(SearchToolsHost.Documents, denied, AccessRights.None);
        host.DocumentIndex.Returns(Doc(Guid.NewGuid(), "Alpha", id: readable), Doc(Guid.NewGuid(), "SECRET-DENIED", id: denied));

        var rest = await host.RestDocumentsAsync(DocumentIdsScope(readable, denied)).WaitAsync(Guard);

        rest.Status.Should().Be(HttpStatusCode.OK);
        rest.Body.GetProperty("results").EnumerateArray().Select(r => r.GetProperty("name").GetString()).Should().Equal(["Alpha"]);
        WarningCodes(rest.Body).Should().BeEmpty("every id was answered: a real denial of one is not \"could not check\"");
    }

    [Fact]
    public async Task RestSearchDocumentIds_WhenEveryIdIsReadable_ServesTheRows_Unchanged()
    {
        await using var host = await SearchToolsHost.StartAsync();
        var ids = new[] { Guid.NewGuid(), Guid.NewGuid() };
        foreach (var id in ids)
        {
            host.Access.Grant(SearchToolsHost.Documents, id, AccessRights.Read);
        }

        host.DocumentIndex.Returns(Doc(Guid.NewGuid(), "Alpha", id: ids[0]), Doc(Guid.NewGuid(), "Beta", id: ids[1]));

        var rest = await host.RestDocumentsAsync(DocumentIdsScope(ids)).WaitAsync(Guard);

        rest.Status.Should().Be(HttpStatusCode.OK);
        rest.Body.GetProperty("results").EnumerateArray().Select(r => r.GetProperty("name").GetString()).Should().Equal(["Alpha", "Beta"]);
        WarningCodes(rest.Body).Should().BeEmpty();
    }

    [Fact]
    public async Task RestSearchDocumentIds_WhenTheNarrowingNeverAnswers_WithholdsTheReadableIds_At503_AtTheSharedLimit()
    {
        var narrowingStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var clock = new FakeTimeProvider(TimeProvider.System.GetUtcNow());
        await using var host = await SearchToolsHost.StartAsync(new SearchToolsWorld
        {
            Clock = clock,
            NarrowingMode = NarrowingCallerMode.External,
            Narrowing = (_, _) =>
            {
                narrowingStarted.TrySetResult();
                return new TaskCompletionSource<DocumentNarrowingResult>().Task;
            },
        });
        var held = Channel.CreateUnbounded<TaskCompletionSource<AccessSnapshot>>();
        host.Access.HeldDocumentCalls = held;
        var readable = Guid.NewGuid();
        host.DocumentIndex.Returns(Doc(Guid.NewGuid(), "SECRET-ONE", id: readable));

        var search = host.RestDocumentsAsync(DocumentIdsScope(readable));
        // The readability read answers after 9 s (inside its own 10 s); the narrowing then has the 6 s left of the one 15 s limit.
        var read = await held.Reader.ReadAsync().AsTask().WaitAsync(Guard);
        clock.Advance(TimeSpan.FromSeconds(9));
        read.SetResult(Snapshot(readable, AccessRights.Read));
        await narrowingStarted.Task.WaitAsync(Guard);

        clock.Advance(TimeSpan.FromSeconds(5));
        search.IsCompleted.Should().BeFalse("5 s of the narrowing's 6 s have passed");
        clock.Advance(TimeSpan.FromSeconds(1));
        var rest = await search.WaitAsync(AfterTheLimit);

        rest.Status.Should().Be(HttpStatusCode.ServiceUnavailable, "the readable id could not be narrowed, so it is withheld and unanswered");
        rest.Body.GetProperty("code").GetString().Should().Be(SearchWarningCode.AccessCheckUnavailable);
        rest.Body.GetRawText().Should().NotContain("SECRET");
        host.DocumentIndex.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task RestSearchDocumentIds_WhenTheNarrowingFaults_Is503_NotNoReadableDocuments()
    {
        await using var host = await SearchToolsHost.StartAsync(new SearchToolsWorld
        {
            NarrowingMode = NarrowingCallerMode.External,
            Narrowing = (_, _) => Task.FromException<DocumentNarrowingResult>(new InvalidOperationException("narrowing read failed")),
        });
        var readable = Guid.NewGuid();
        host.Access.Grant(SearchToolsHost.Documents, readable, AccessRights.Read);
        host.DocumentIndex.Returns(Doc(Guid.NewGuid(), "SECRET-ONE", id: readable));

        var rest = await host.RestDocumentsAsync(DocumentIdsScope(readable)).WaitAsync(Guard);

        rest.Status.Should().Be(HttpStatusCode.ServiceUnavailable);
        rest.Body.GetProperty("code").GetString().Should().Be(SearchWarningCode.AccessCheckUnavailable);
        rest.Body.GetRawText().Should().NotContain("SECRET").And.NotContain("narrowing read failed");
        host.DocumentIndex.Requests.Should().BeEmpty();
    }

    // ---- the caller's own cancellation -------------------------------------------------------------------------------

    [Fact]
    public async Task SharedMethod_WhenTheCallerCancelsDuringTheEntityParentCheck_PropagatesTheCancellation_NotA503()
    {
        var (host, _, held) = await StartAsync();
        await using var started = host;
        using var caller = new CancellationTokenSource();

        var search = SemanticSearchAuthorizationFilter.SearchDocumentsAsCallerAsync(
            host.DirectContext(), new SemanticSearchRequest
            {
                Query = "agreement",
                Scope = SearchScope.Entity,
                EntityType = "matter",
                EntityId = Guid.NewGuid().ToString("D"),
            }, caller.Token);
        await held.Reader.ReadAsync().AsTask().WaitAsync(Guard);
        caller.Cancel();

        await search.Awaiting(s => s.WaitAsync(Guard)).Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task SharedMethod_WhenTheCallerCancelsDuringTheDocumentIdsChecks_PropagatesTheCancellation_NotA503()
    {
        var (host, _, held) = await StartAsync(documents: true);
        await using var started = host;
        using var caller = new CancellationTokenSource();

        var search = SemanticSearchAuthorizationFilter.SearchDocumentsAsCallerAsync(
            host.DirectContext(), new SemanticSearchRequest
            {
                Query = "agreement",
                Scope = SearchScope.DocumentIds,
                DocumentIds = [Guid.NewGuid().ToString("D")],
            }, caller.Token);
        await held.Reader.ReadAsync().AsTask().WaitAsync(Guard);
        caller.Cancel();

        await search.Awaiting(s => s.WaitAsync(Guard)).Should().ThrowAsync<OperationCanceledException>();
    }

    private static async Task<(SearchToolsHost Host, FakeTimeProvider Clock, Channel<TaskCompletionSource<AccessSnapshot>> Held)> StartAsync(
        bool documents = false)
    {
        var clock = new FakeTimeProvider(TimeProvider.System.GetUtcNow());
        var host = await SearchToolsHost.StartAsync(new SearchToolsWorld { Clock = clock });
        var held = Channel.CreateUnbounded<TaskCompletionSource<AccessSnapshot>>();
        if (documents)
        {
            host.Access.HeldDocumentCalls = held;
        }
        else
        {
            host.Access.HeldRecordCalls = held;
        }

        return (host, clock, held);
    }

    private static AccessSnapshot Snapshot(Guid record, AccessRights rights, bool faulted = false) => new()
    {
        UserId = SearchToolsHost.CallerOid.ToString("D"),
        ResourceId = record.ToString("D"),
        AccessRights = rights,
        Faulted = faulted,
    };

    private static object EntityScope(Guid parent) => new
    {
        query = "agreement",
        scope = "entity",
        entityType = "matter",
        entityId = parent.ToString("D"),
        options = new { limit = 20, offset = 0 },
    };

    private static object DocumentIdsScope(params Guid[] ids) => new
    {
        query = "agreement",
        scope = "documentIds",
        documentIds = ids.Select(i => i.ToString("D")).ToArray(),
        options = new { limit = 20, offset = 0 },
    };

    private static IEnumerable<string?> WarningCodes(JsonElement body) =>
        body.GetProperty("metadata").TryGetProperty("warnings", out var warnings) && warnings.ValueKind == JsonValueKind.Array
            ? warnings.EnumerateArray().Select(w => w.GetProperty("code").GetString()).ToList()
            : [];
}
