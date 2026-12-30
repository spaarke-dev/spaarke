// REGRESSION — GitHub #3699, review follow-up. The first fix made a scope=documentIds check that could not run answer "could not check"
// (503, or a partial page with ACCESS_CHECK_UNAVAILABLE + PARTIAL_RESULTS) instead of "no access" (403). Four places still fell short:
//   1. POST /api/ai/search/count ignored a partial check: it counted only the confirmed-readable ids and said nothing.
//   2. A caller whose externality could not be read (a failed systemuser lookup) was narrowed as external, which is right, but the ids that
//      narrowing hid still counted as ANSWERED, so an all-hidden list answered 403 "no access" and a partial one carried no warning.
//   3. The narrowing was started with the request's own token, so at the time limit it was abandoned, not stopped.
//   4. The readability read was all-or-nothing: at the limit every id it had already answered was thrown away, and nothing it read was
//      cached (the batch cached its answers only when it ended), so a retry started from nothing and could time out the same way.
//
// Now:
//   - the count carries ACCESS_CHECK_UNAVAILABLE + PARTIAL_RESULTS when it counted only some of the named documents; none answered stays 503;
//   - ids hidden only because the caller's externality is unknown are withheld (never served) and unanswered: partial -> warnings,
//     all -> 503. A caller whose externality WAS read still gets the 403 for hidden ids;
//   - the narrowing's token is cancelled at the limit, and a narrowing whose token is already cancelled never starts;
//   - at the limit the ids the read had answered are kept, each answer is cached as it completes, and the read and the narrowing together
//     still end within the one 15 s limit (the read gets at most DocumentIdsReadTimeLimit of it).
//
// WHAT RUNS: the production routes, filter, AuthorizationService and (where a test says so) CachedAccessDataSource and the real narrowing
// predicate, substituted only at the module boundaries (SearchToolsHost). The time limits run on a FakeTimeProvider the test advances.

using System.Net;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Channels;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Models.Ai.SemanticSearch;
using Sprk.Bff.Api.Tests.AccessControl;
using Sprk.Bff.Api.Tests.Api.Mcp.Search;
using Sprk.Bff.Api.Tests.Services.Ai.Handlers;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using static Sprk.Bff.Api.Tests.Api.Ai.PlaybookRouteAuthorizationContractTests;
using static Sprk.Bff.Api.Tests.Api.Mcp.Search.SearchToolsTestSupport;

namespace Sprk.Bff.Api.Tests.Integration.Regression;

public sealed class Issue3699_DocumentIdsPartialAnswerFollowUpTests
{
    /// <summary>A guard against a test that hangs; it measures nothing.</summary>
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan ReadLimit = SemanticSearchAuthorizationFilter.DocumentIdsReadTimeLimit;

    private static readonly TimeSpan WholeLimit = SemanticSearchAuthorizationFilter.DocumentIdsCheckTimeLimit;

    /// <summary>How long a test waits for the answer once the fake clock has passed a limit; shorter than the limit, so a limit that ran on the real clock would fail the test.</summary>
    private static readonly TimeSpan AfterTheLimit = TimeSpan.FromSeconds(5);

    /// <summary><c>sprk_permission</c> Restricted: the external narrowing hides the document.</summary>
    private const int Restricted = 100000002;

    private const string CountRoute = "/api/ai/search/count";

    // ---- 1. the count -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task RestCount_WhenSomeNamedDocumentsCouldNotBeChecked_CountsOnlyTheConfirmedIds_AndCarriesBothWarnings()
    {
        await using var host = await SearchToolsHost.StartAsync();
        var readable = Guid.NewGuid();
        var unchecked1 = Guid.NewGuid();
        host.Access.Grant(SearchToolsHost.Documents, readable, AccessRights.Read);
        host.Access.FaultedDocuments.Add(unchecked1);

        var (status, body) = await host.PostRestAsync(CountRoute, DocumentIdsScope(readable, unchecked1)).WaitAsync(Guard);

        status.Should().Be(HttpStatusCode.OK);
        body.GetProperty("count").GetInt64().Should().Be(1, "only the confirmed-readable id was counted");
        WarningCodes(body).Should().Contain(SearchWarningCode.AccessCheckUnavailable).And.Contain(SearchWarningCode.PartialResults);
        host.DocumentIndex.CountRequests.Should().ContainSingle().Which.DocumentIds.Should().Equal([readable.ToString("D")]);
    }

    [Fact]
    public async Task RestCount_WhenNoNamedDocumentCouldBeChecked_Is503_NotForbidden_AndNothingIsCounted()
    {
        await using var host = await SearchToolsHost.StartAsync();
        var ids = new[] { Guid.NewGuid(), Guid.NewGuid() };
        host.Access.FaultedDocuments.UnionWith(ids);

        var (status, body) = await host.PostRestAsync(CountRoute, DocumentIdsScope(ids)).WaitAsync(Guard);

        status.Should().Be(HttpStatusCode.ServiceUnavailable);
        body.GetProperty("code").GetString().Should().Be(SearchWarningCode.AccessCheckUnavailable);
        host.DocumentIndex.CountRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task RestCount_WhenEveryNamedDocumentIsChecked_CarriesNoWarning()
    {
        await using var host = await SearchToolsHost.StartAsync();
        var readable = Guid.NewGuid();
        var denied = Guid.NewGuid();
        host.Access.Grant(SearchToolsHost.Documents, readable, AccessRights.Read);
        host.Access.Grant(SearchToolsHost.Documents, denied, AccessRights.None);

        var (status, body) = await host.PostRestAsync(CountRoute, DocumentIdsScope(readable, denied)).WaitAsync(Guard);

        status.Should().Be(HttpStatusCode.OK);
        body.GetProperty("count").GetInt64().Should().Be(1);
        WarningCodes(body).Should().BeEmpty("every id was answered: a real denial of one is not \"could not check\"");
    }

    // ---- 2. a caller whose externality could not be read --------------------------------------------------------------

    [Theory]
    [InlineData(NarrowingCallerMode.LookupFault)]
    [InlineData(NarrowingCallerMode.ExternalFlagFault)]
    public async Task RestSearchDocumentIds_WhenTheCallersExternalityCannotBeRead_AndTheNarrowingHidesOneId_ServesOnlyTheShownId_WithBothWarnings(
        NarrowingCallerMode mode)
    {
        await using var host = await SearchToolsHost.StartAsync(new SearchToolsWorld { NarrowingMode = mode });
        var (shown, hidden) = ReadableShownAndRestricted(host);
        host.DocumentIndex.Returns(Doc(Guid.NewGuid(), "Alpha", id: shown), Doc(Guid.NewGuid(), "SECRET-HIDDEN", id: hidden));

        var rest = await host.RestDocumentsAsync(DocumentIdsScope(shown, hidden)).WaitAsync(Guard);

        rest.Status.Should().Be(HttpStatusCode.OK);
        rest.Body.GetProperty("results").EnumerateArray().Select(r => r.GetProperty("name").GetString()).Should().Equal(["Alpha"]);
        rest.Body.GetRawText().Should().NotContain("SECRET-HIDDEN", "a document the narrowing hid is never served, whatever was unknown");
        WarningCodes(rest.Body).Should().Contain(SearchWarningCode.AccessCheckUnavailable).And.Contain(SearchWarningCode.PartialResults,
            "the hidden id might be one an internal caller sees, so it is \"could not check\"");
        host.DocumentIndex.Requests.Should().ContainSingle().Which.DocumentIds.Should().Equal([shown.ToString("D")]);
    }

    [Theory]
    [InlineData(NarrowingCallerMode.LookupFault)]
    [InlineData(NarrowingCallerMode.ExternalFlagFault)]
    public async Task RestSearchDocumentIds_WhenTheCallersExternalityCannotBeRead_AndTheNarrowingHidesEveryId_Is503_NotNoReadableDocuments(
        NarrowingCallerMode mode)
    {
        await using var host = await SearchToolsHost.StartAsync(new SearchToolsWorld { NarrowingMode = mode });
        var hidden = RestrictedReadable(host);
        host.DocumentIndex.Returns(Doc(Guid.NewGuid(), "SECRET-HIDDEN", id: hidden));

        var rest = await host.RestDocumentsAsync(DocumentIdsScope(hidden)).WaitAsync(Guard);

        rest.Status.Should().Be(HttpStatusCode.ServiceUnavailable, "nothing could be said about the caller, so it is not a denial");
        rest.Body.GetProperty("code").GetString().Should().Be(SearchWarningCode.AccessCheckUnavailable);
        rest.Body.GetRawText().Should().NotContain("SECRET");
        host.DocumentIndex.Requests.Should().BeEmpty("the hidden id is never searched");
    }

    [Fact]
    public async Task RestCount_WhenTheCallersExternalityCannotBeRead_AndTheNarrowingHidesOneId_CountsOnlyTheShownId_WithBothWarnings()
    {
        await using var host = await SearchToolsHost.StartAsync(new SearchToolsWorld { NarrowingMode = NarrowingCallerMode.LookupFault });
        var (shown, hidden) = ReadableShownAndRestricted(host);

        var (status, body) = await host.PostRestAsync(CountRoute, DocumentIdsScope(shown, hidden)).WaitAsync(Guard);

        status.Should().Be(HttpStatusCode.OK);
        body.GetProperty("count").GetInt64().Should().Be(1);
        WarningCodes(body).Should().Contain(SearchWarningCode.AccessCheckUnavailable).And.Contain(SearchWarningCode.PartialResults);
        host.DocumentIndex.CountRequests.Should().ContainSingle().Which.DocumentIds.Should().Equal([shown.ToString("D")]);
    }

    [Fact]
    public async Task RestSearchDocumentIds_WhenTheCallerIsKnownExternal_AndTheNarrowingHidesEveryId_IsStillForbidden()
    {
        await using var host = await SearchToolsHost.StartAsync(new SearchToolsWorld { NarrowingMode = NarrowingCallerMode.External });
        var hidden = RestrictedReadable(host);

        var rest = await host.RestDocumentsAsync(DocumentIdsScope(hidden)).WaitAsync(Guard);

        rest.Status.Should().Be(HttpStatusCode.Forbidden, "the caller was read as external: the narrowing's hiding is a real answer");
        rest.Body.GetProperty("code").GetString().Should().Be(SearchErrorCodes.NoReadableDocuments);
    }

    [Fact]
    public async Task RestSearchDocumentIds_WhenTheCallersExternalityCannotBeRead_ButEveryIdIsUnreadable_IsStillForbidden()
    {
        await using var host = await SearchToolsHost.StartAsync(new SearchToolsWorld { NarrowingMode = NarrowingCallerMode.LookupFault });
        var denied = Guid.NewGuid();
        host.Access.Grant(SearchToolsHost.Documents, denied, AccessRights.None);

        var rest = await host.RestDocumentsAsync(DocumentIdsScope(denied)).WaitAsync(Guard);

        rest.Status.Should().Be(HttpStatusCode.Forbidden, "the caller's own rights were answered: the narrowing never ran");
        rest.Body.GetProperty("code").GetString().Should().Be(SearchErrorCodes.NoReadableDocuments);
    }

    [Theory]
    [InlineData(NarrowingCallerMode.LookupFault, true, true)]
    [InlineData(NarrowingCallerMode.ExternalFlagFault, true, true)]
    [InlineData(NarrowingCallerMode.External, true, false)]
    [InlineData(NarrowingCallerMode.Internal, false, false)]
    public async Task ForCaller_NarrowsEveryCallerButAnInternalOne_AndSaysOnlyAFailedLookupLeftTheCallerUnknown(
        NarrowingCallerMode mode, bool narrowed, bool externalityUnknown)
    {
        await using var host = await SearchToolsHost.StartAsync(new SearchToolsWorld { NarrowingMode = mode });
        var (shown, hidden) = ReadableShownAndRestricted(host);
        var http = host.DirectContext();

        var visibility = await InternalPlaneDocumentNarrowing.ForCallerAsync(
            http, [shown.ToString("D"), hidden.ToString("D")], "regression-3699", null);

        visibility.Narrowed.Should().Be(narrowed);
        visibility.ExternalityUnknown.Should().Be(externalityUnknown);
        visibility.IsShown(hidden.ToString("D")).Should().Be(!narrowed, "a hidden document is never shown to a narrowed caller, known or not");
        visibility.IsShown(shown.ToString("D")).Should().BeTrue();
        (await InternalPlaneDocumentNarrowing.IsExternalOrUnknownCallerAsync(http, "regression-3699", null, CancellationToken.None))
            .Should().Be(narrowed, "the helper every other surface uses answers as before: anything but a resolved internal user is narrowed");
    }

    // ---- 3. the narrowing observes the limit --------------------------------------------------------------------------

    [Fact]
    public async Task RestSearchDocumentIds_AtTheLimit_TheNarrowingObservesTheCancellation()
    {
        var observed = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var clock = new FakeTimeProvider(TimeProvider.System.GetUtcNow());
        await using var host = await SearchToolsHost.StartAsync(new SearchToolsWorld
        {
            Clock = clock,
            NarrowingMode = NarrowingCallerMode.External,
            Narrowing = (_, token) =>
            {
                observed.TrySetResult(token);
                return new TaskCompletionSource<DocumentNarrowingResult>().Task;
            },
        });
        var readable = Guid.NewGuid();
        host.Access.Grant(SearchToolsHost.Documents, readable, AccessRights.Read);
        host.DocumentIndex.Returns(Doc(Guid.NewGuid(), "SECRET-ONE", id: readable));

        var search = host.RestDocumentsAsync(DocumentIdsScope(readable));
        var narrowingToken = await observed.Task.WaitAsync(Guard);
        narrowingToken.IsCancellationRequested.Should().BeFalse("the limit has not passed");
        clock.Advance(WholeLimit);
        var rest = await search.WaitAsync(AfterTheLimit);

        rest.Status.Should().Be(HttpStatusCode.ServiceUnavailable);
        narrowingToken.IsCancellationRequested.Should().BeTrue("at the limit the narrowing is stopped, not only abandoned");
    }

    [Fact]
    public async Task ForCaller_WhenTheTokenIsAlreadyCancelled_NeverStartsTheNarrowing()
    {
        var narrowingCalls = 0;
        await using var host = await SearchToolsHost.StartAsync(new SearchToolsWorld
        {
            NarrowingMode = NarrowingCallerMode.External,
            Narrowing = (_, _) =>
            {
                Interlocked.Increment(ref narrowingCalls);
                return Task.FromResult(DocumentNarrowingResult.ReadFailed);
            },
        });
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        var narrowing = InternalPlaneDocumentNarrowing.ForCallerAsync(
            host.DirectContext(), [Guid.NewGuid().ToString("D")], "regression-3699", null, cancelled.Token);

        await narrowing.Awaiting(n => n).Should().ThrowAsync<OperationCanceledException>();
        narrowingCalls.Should().Be(0, "no app-only read is started once the limit has passed");
    }

    [Fact]
    public async Task ForCaller_WithNoToken_StillStopsWhenTheRequestIsAborted()
    {
        await using var host = await SearchToolsHost.StartAsync(new SearchToolsWorld { NarrowingMode = NarrowingCallerMode.External });
        using var aborted = new CancellationTokenSource();
        var http = host.DirectContext();
        http.RequestAborted = aborted.Token;
        aborted.Cancel();

        var narrowing = InternalPlaneDocumentNarrowing.ForCallerAsync(http, [Guid.NewGuid().ToString("D")], "regression-3699", null);

        await narrowing.Awaiting(n => n).Should().ThrowAsync<OperationCanceledException>("a caller that passes no token keeps the request's own");
    }

    // ---- 4. a read that runs out of time keeps what it answered; each answer is cached; one 15 s limit -----------------

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RestSearchDocumentIds_WhenTheReadRunsOutOfTime_KeepsTheIdsAlreadyAnswered_AndSearchesOnlyThem(bool sourceHasBatchRead)
    {
        var (host, clock, held) = await StartAsync(sourceHasBatchRead);
        await using var started = host;
        var (answered, stuck) = (Guid.NewGuid(), Guid.NewGuid());
        host.Access.Grant(SearchToolsHost.Documents, answered, AccessRights.Read);
        host.Access.HeldOnlyDocuments.Add(stuck);
        host.DocumentIndex.Returns(Doc(Guid.NewGuid(), "Alpha", id: answered), Doc(Guid.NewGuid(), "SECRET-UNCHECKED", id: stuck));

        var search = host.RestDocumentsAsync(DocumentIdsScope(answered, stuck));
        await held.Reader.ReadAsync().AsTask().WaitAsync(Guard);
        clock.Advance(ReadLimit);
        var rest = await search.WaitAsync(AfterTheLimit);

        rest.Status.Should().Be(HttpStatusCode.OK, "the id the read answered is kept; only the stuck one is unanswered");
        rest.Body.GetProperty("results").EnumerateArray().Select(r => r.GetProperty("name").GetString()).Should().Equal(["Alpha"]);
        rest.Body.GetRawText().Should().NotContain("SECRET-UNCHECKED");
        WarningCodes(rest.Body).Should().Contain(SearchWarningCode.AccessCheckUnavailable).And.Contain(SearchWarningCode.PartialResults);
        host.DocumentIndex.Requests.Should().ContainSingle().Which.DocumentIds.Should().Equal([answered.ToString("D")]);
    }

    [Fact]
    public async Task RestSearchDocumentIds_WhenTheReadRunsOutOfTime_TheNarrowingGetsOnlyWhatIsLeftOfTheOneLimit()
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
        var (answered, stuck) = (Guid.NewGuid(), Guid.NewGuid());
        host.Access.Grant(SearchToolsHost.Documents, answered, AccessRights.Read);
        host.Access.HeldOnlyDocuments.Add(stuck);
        host.DocumentIndex.Returns(Doc(Guid.NewGuid(), "SECRET-ONE", id: answered));

        var search = host.RestDocumentsAsync(DocumentIdsScope(answered, stuck));
        await held.Reader.ReadAsync().AsTask().WaitAsync(Guard);
        clock.Advance(ReadLimit);
        await narrowingStarted.Task.WaitAsync(Guard);

        // The read used its 10 s; the answered id is narrowed in what is left of the ONE 15 s limit, so the request ends at 15 s, not at 25 s.
        clock.Advance(WholeLimit - ReadLimit - TimeSpan.FromSeconds(1));
        search.IsCompleted.Should().BeFalse("the narrowing still has its last second");
        clock.Advance(TimeSpan.FromSeconds(1));
        var rest = await search.WaitAsync(AfterTheLimit);

        rest.Status.Should().Be(HttpStatusCode.ServiceUnavailable, "the answered id could not be narrowed in time, and the other never answered");
        rest.Body.GetRawText().Should().NotContain("SECRET");
        host.DocumentIndex.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task RestSearchDocumentIds_ARetryAfterAPartialTimeout_ReusesTheAnswersTheFirstRequestCached()
    {
        var clock = new FakeTimeProvider(TimeProvider.System.GetUtcNow());
        await using var host = await SearchToolsHost.StartAsync(new SearchToolsWorld { Clock = clock, CacheAccessAnswers = true });
        host.Access.StreamBatch = true;
        var held = Channel.CreateUnbounded<TaskCompletionSource<AccessSnapshot>>();
        host.Access.HeldDocumentCalls = held;
        var (first, stuck) = (Guid.NewGuid(), Guid.NewGuid());
        host.Access.Grant(SearchToolsHost.Documents, first, AccessRights.Read);
        host.Access.Grant(SearchToolsHost.Documents, stuck, AccessRights.Read);
        host.Access.HeldOnlyDocuments.Add(stuck);
        host.DocumentIndex.Returns(Doc(Guid.NewGuid(), "Alpha", id: first), Doc(Guid.NewGuid(), "Beta", id: stuck));

        var firstRequest = host.RestDocumentsAsync(DocumentIdsScope(first, stuck));
        await held.Reader.ReadAsync().AsTask().WaitAsync(Guard);
        clock.Advance(ReadLimit);
        var partial = await firstRequest.WaitAsync(AfterTheLimit);
        partial.Status.Should().Be(HttpStatusCode.OK);
        WarningCodes(partial.Body).Should().Contain(SearchWarningCode.AccessCheckUnavailable);

        host.Access.HeldDocumentCalls = null;
        var callsBeforeRetry = host.Access.Calls.Count;
        var retry = await host.RestDocumentsAsync(DocumentIdsScope(first, stuck)).WaitAsync(Guard);

        retry.Status.Should().Be(HttpStatusCode.OK);
        retry.Body.GetProperty("results").EnumerateArray().Select(r => r.GetProperty("name").GetString()).Should().Equal(["Alpha", "Beta"]);
        WarningCodes(retry.Body).Should().BeEmpty("the retry answered every id");
        host.Access.Calls.Skip(callsBeforeRetry).Select(c => c.Id).Should().Equal([stuck],
            "the id the first request answered came from the cache: the retry reads only the one that timed out");
    }

    // ---- helpers ------------------------------------------------------------------------------------------------------

    /// <summary>A host whose document-path reads are held (so a test decides which ones answer), on a fake clock.</summary>
    private static async Task<(SearchToolsHost Host, FakeTimeProvider Clock, Channel<TaskCompletionSource<AccessSnapshot>> Held)> StartAsync(
        bool sourceHasBatchRead)
    {
        var clock = new FakeTimeProvider(TimeProvider.System.GetUtcNow());
        var host = await SearchToolsHost.StartAsync(new SearchToolsWorld { Clock = clock });
        var held = Channel.CreateUnbounded<TaskCompletionSource<AccessSnapshot>>();
        host.Access.HeldDocumentCalls = held;
        host.Access.StreamBatch = sourceHasBatchRead;
        return (host, clock, held);
    }

    /// <summary>A document the caller may read (Read granted) and the external narrowing hides.</summary>
    private static Guid RestrictedReadable(SearchToolsHost host)
    {
        var id = Guid.NewGuid();
        host.Access.Grant(SearchToolsHost.Documents, id, AccessRights.Read);
        host.World.NarrowingWorld.Document(id, permission: Restricted);
        return id;
    }

    private static (Guid Shown, Guid Hidden) ReadableShownAndRestricted(SearchToolsHost host)
    {
        var shown = Guid.NewGuid();
        host.Access.Grant(SearchToolsHost.Documents, shown, AccessRights.Read);
        host.World.NarrowingWorld.Document(shown);
        return (shown, RestrictedReadable(host));
    }

    private static object DocumentIdsScope(params Guid[] ids) => new
    {
        query = "agreement",
        scope = "documentIds",
        documentIds = ids.Select(i => i.ToString("D")).ToArray(),
        options = new { limit = 20, offset = 0 },
    };

    private static IEnumerable<string?> WarningCodes(JsonElement body)
    {
        // A search carries its warnings in metadata.warnings, a count at the top level.
        var warnings = body.TryGetProperty("warnings", out var top) ? top
            : body.TryGetProperty("metadata", out var metadata) && metadata.TryGetProperty("warnings", out var inner) ? inner
            : default;
        return warnings.ValueKind == JsonValueKind.Array
            ? warnings.EnumerateArray().Select(w => w.GetProperty("code").GetString()).ToList()
            : [];
    }
}
