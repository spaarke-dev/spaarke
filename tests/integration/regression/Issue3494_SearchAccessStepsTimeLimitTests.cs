// REGRESSION — GitHub #3494: during a Dataverse outage the access steps of a document search had no overall time limit. Each waited as
// long as its HTTP clients allowed: the parent-record checks of a cross-record page (up to 25, about 90 s each) and the readable-document
// trim. A search ran past the App Service front end's limit (about 230 s) and the caller got a 499.
//
// Now each step has SemanticSearchAuthorizationFilter.AccessStepTimeLimit (10 s): the scope=entity parent check, all parent checks of a
// scope=all page together, and the trim. A step that runs out of time fails closed, as one that faulted:
//   - a scope=all page whose parent checks gave no answer: 200, no rows, ACCESS_CHECK_UNAVAILABLE, no next page (MCP: 503);
//   - a page whose time ran out after some rows were checked: those rows, PARTIAL_RESULTS;
//   - a trim that does not finish, even one that ignores its token: 200, no rows, ACCESS_CHECK_UNAVAILABLE;
//   - a scope=entity parent check that does not finish: the search never runs; answered 503 ACCESS_CHECK_UNAVAILABLE since #3699
//     (#3494 answered 403, which read as a claim about the caller's access).
//
// WHAT RUNS: the production search route and MCP tool over the real shared access method, substituted only at the module boundaries
// (tests/integration/contract/Api/Mcp/Search/SearchToolsHost.cs). The time limits run on a FakeTimeProvider the test advances.
//
// #1821 (mutation-nightly): also pinned here, because a test passed with each of them broken: the warning an operator sees when a
// step runs out of time, the trim's limit running on the request's clock, a read never started when the caller has gone or no time is
// left, and an abandoned read's late fault being observed.

using System.Collections.Concurrent;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Channels;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Models.Ai.SemanticSearch;
using Sprk.Bff.Api.Tests.Api.Mcp.Search;
using Sprk.Bff.Api.Tests.Auth.Admin;
using Xunit;
using static Sprk.Bff.Api.Tests.Api.Mcp.Search.SearchToolsTestSupport;

namespace Sprk.Bff.Api.Tests.Integration.Regression;

public sealed class Issue3494_SearchAccessStepsTimeLimitTests
{
    private const string DocumentsTool = "spaarke_search_documents";

    /// <summary>A guard against a test that hangs; it measures nothing.</summary>
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan Limit = SemanticSearchAuthorizationFilter.AccessStepTimeLimit;

    /// <summary>
    /// How long a test waits for the answer once the fake clock has passed the limit. Shorter than the limit itself, so a time limit
    /// that ran on the real clock instead of the request's would fail the test rather than pass after a real 10 s (#1821).
    /// </summary>
    private static readonly TimeSpan AfterTheLimit = Limit / 2;

    [Fact]
    public async Task RestSearchAll_WhenAParentCheckNeverAnswers_EndsAtTheTimeLimit_WithNoRowsAndTheAccessCheckUnavailableWarning()
    {
        var (host, clock, held) = await StartAsync();
        await using var started = host;
        host.DocumentIndex.Returns(Doc(Guid.NewGuid(), "SECRET-ONE"), Doc(Guid.NewGuid(), "SECRET-TWO"));

        var search = host.RestDocumentsAsync(AllScope());
        var check = await held.Reader.ReadAsync().AsTask().WaitAsync(Guard);
        clock.Advance(Limit);
        var rest = await search.WaitAsync(AfterTheLimit);

        rest.Status.Should().Be(HttpStatusCode.OK);
        rest.Body.GetProperty("results").GetArrayLength().Should().Be(0, "fail closed: a parent not checked in time is not readable");
        WarningCodes(rest.Body).Should().Contain(SearchWarningCode.AccessCheckUnavailable)
            .And.NotContain(SearchWarningCode.PartialResults, "the page says the check did not run, not that access was missing");
        HasNextPage(rest.Body).Should().BeFalse("no next page is offered when the access check did not run");
        rest.Body.GetRawText().Should().NotContain("SECRET");
        check.Task.IsCanceled.Should().BeTrue("the abandoned read's token is cancelled at the limit");
        held.Reader.TryRead(out _).Should().BeFalse("checking stops at the limit; the second parent is never asked");
    }

    [Fact]
    public async Task RestSearchAll_TheParentChecksShareOneTimeLimit_SoTheRowsCheckedInTimeAreServedAsAPartialPage()
    {
        var (host, clock, held) = await StartAsync();
        await using var started = host;
        var readable = Guid.NewGuid();
        host.DocumentIndex.Returns(
            Doc(readable, "Alpha") with { IndexPosition = 0 },
            Doc(Guid.NewGuid(), "SECRET-LATE") with { IndexPosition = 1 });

        var search = host.RestDocumentsAsync(AllScope());

        // The first check answers after 6 s; the second then has only the 4 s left of the page's 10 s.
        var first = await held.Reader.ReadAsync().AsTask().WaitAsync(Guard);
        clock.Advance(TimeSpan.FromSeconds(6));
        first.SetResult(Snapshot(readable, AccessRights.Read));
        var second = await held.Reader.ReadAsync().AsTask().WaitAsync(Guard);
        clock.Advance(TimeSpan.FromSeconds(4));
        var rest = await search.WaitAsync(AfterTheLimit);

        rest.Status.Should().Be(HttpStatusCode.OK);
        rest.Body.GetProperty("results").EnumerateArray().Select(r => r.GetProperty("name").GetString())
            .Should().Equal(["Alpha"]);
        WarningCodes(rest.Body).Should().Contain(SearchWarningCode.PartialResults)
            .And.NotContain(SearchWarningCode.AccessCheckUnavailable, "rows were served: the check ran for them");
        HasNextPage(rest.Body).Should().BeTrue("the next page starts at the first row not checked");
        second.Task.IsCanceled.Should().BeTrue();
        rest.Body.GetRawText().Should().NotContain("SECRET-LATE", "the row whose parent was not checked in time is not served");
    }

    [Fact]
    public async Task RestSearchAll_WhenEveryParentCheckFaults_ReturnsNoRowsAndTheAccessCheckUnavailableWarning()
    {
        var (host, _, held) = await StartAsync();
        await using var started = host;
        var parent = Guid.NewGuid();
        host.DocumentIndex.Returns(Doc(parent, "SECRET-ONE"));

        var search = host.RestDocumentsAsync(AllScope());
        var check = await held.Reader.ReadAsync().AsTask().WaitAsync(Guard);
        check.SetResult(Snapshot(parent, AccessRights.None, faulted: true));
        var rest = await search.WaitAsync(Guard);

        rest.Status.Should().Be(HttpStatusCode.OK);
        rest.Body.GetProperty("results").GetArrayLength().Should().Be(0);
        WarningCodes(rest.Body).Should().Contain(SearchWarningCode.AccessCheckUnavailable,
            "a check that could not answer is not \"nothing you can open matched\"");
        WarningCodes(rest.Body).Should().NotContain(SearchWarningCode.PartialResults);
        HasNextPage(rest.Body).Should().BeFalse();
    }

    [Fact]
    public async Task RestSearchAll_WhenOneParentCheckFaultsAndAnotherAnswers_ServesTheReadableRows_AsAPartialPage()
    {
        var (host, _, held) = await StartAsync();
        await using var started = host;
        var faulted = Guid.NewGuid();
        var readable = Guid.NewGuid();
        host.DocumentIndex.Returns(
            Doc(faulted, "SECRET-UNCHECKED") with { IndexPosition = 0 },
            Doc(readable, "Beta") with { IndexPosition = 1 });

        var search = host.RestDocumentsAsync(AllScope());
        (await held.Reader.ReadAsync().AsTask().WaitAsync(Guard)).SetResult(Snapshot(faulted, AccessRights.None, faulted: true));
        (await held.Reader.ReadAsync().AsTask().WaitAsync(Guard)).SetResult(Snapshot(readable, AccessRights.Read));
        var rest = await search.WaitAsync(Guard);

        rest.Status.Should().Be(HttpStatusCode.OK);
        rest.Body.GetProperty("results").EnumerateArray().Select(r => r.GetProperty("name").GetString())
            .Should().Equal(["Beta"]);
        WarningCodes(rest.Body).Should().Contain(SearchWarningCode.PartialResults, "a parent's rows were withheld without an answer")
            .And.NotContain(SearchWarningCode.AccessCheckUnavailable, "rows were served: the MCP tool must not turn this page into a 503");
        rest.Body.GetRawText().Should().NotContain("SECRET-UNCHECKED");
    }

    [Fact]
    public async Task RestSearchAll_WhenAFaultedCheckStillGrantsRead_ServesTheRow_WithNoWarning()
    {
        var (host, _, held) = await StartAsync();
        await using var started = host;
        var parent = Guid.NewGuid();
        host.DocumentIndex.Returns(Doc(parent, "Alpha"));

        var search = host.RestDocumentsAsync(AllScope());
        // A Read degraded to the read probe is marked faulted (never cached), but it IS Dataverse's answer for this request.
        (await held.Reader.ReadAsync().AsTask().WaitAsync(Guard)).SetResult(Snapshot(parent, AccessRights.Read, faulted: true));
        var rest = await search.WaitAsync(Guard);

        rest.Status.Should().Be(HttpStatusCode.OK);
        rest.Body.GetProperty("results").EnumerateArray().Select(r => r.GetProperty("name").GetString())
            .Should().Equal(["Alpha"]);
        WarningCodes(rest.Body).Should().BeEmpty();
    }

    [Fact]
    public async Task RestSearchAll_WhenTheCallerCannotReadTheParent_CarriesNoAccessCheckWarning()
    {
        var (host, _, held) = await StartAsync();
        await using var started = host;
        var parent = Guid.NewGuid();
        host.DocumentIndex.Returns(Doc(parent, "SECRET-ONE"));

        var search = host.RestDocumentsAsync(AllScope());
        var check = await held.Reader.ReadAsync().AsTask().WaitAsync(Guard);
        check.SetResult(Snapshot(parent, AccessRights.None));
        var rest = await search.WaitAsync(Guard);

        rest.Status.Should().Be(HttpStatusCode.OK);
        rest.Body.GetProperty("results").GetArrayLength().Should().Be(0);
        WarningCodes(rest.Body).Should().NotContain(SearchWarningCode.AccessCheckUnavailable, "Dataverse answered: no access");
    }

    [Fact]
    public async Task McpSearch_WhenAParentCheckNeverAnswers_IsAnErrorThatSaysTheCheckDidNotRun()
    {
        var (host, clock, held) = await StartAsync();
        await using var started = host;
        host.DocumentIndex.Returns(Doc(Guid.NewGuid(), "SECRET-ONE"));

        var call = host.CallToolAsync(DocumentsTool, new { query = "agreement" });
        await held.Reader.ReadAsync().AsTask().WaitAsync(Guard);
        clock.Advance(Limit);
        var result = await call.WaitAsync(AfterTheLimit);

        IsError(result).Should().BeTrue(result.GetRawText());
        Code(result).Should().Be(SearchWarningCode.AccessCheckUnavailable);
        Status(result).Should().Be(503);
        result.GetRawText().Should().NotContain("SECRET");
    }

    [Fact]
    public async Task RestSearchEntity_WhenTheDocumentCheckIgnoresItsToken_EndsAtTheTimeLimit_WithNoRows()
    {
        var clock = new FakeTimeProvider(TimeProvider.System.GetUtcNow());
        await using var host = await SearchToolsHost.StartAsync(new SearchToolsWorld { Clock = clock });
        var parent = Guid.NewGuid();
        host.Access.Grant(SearchToolsHost.Matters, parent, AccessRights.Read);
        host.DocumentIndex.Returns(Doc(parent, "SECRET-ONE"));
        host.Trim.Hang = true;

        var search = host.RestDocumentsAsync(EntityScope(parent));
        await host.Trim.HangStarted.Task.WaitAsync(Guard);
        clock.Advance(Limit);
        var rest = await search.WaitAsync(AfterTheLimit);

        rest.Status.Should().Be(HttpStatusCode.OK);
        rest.Body.GetProperty("results").GetArrayLength().Should().Be(0, "a trim that did not finish shows no rows");
        WarningCodes(rest.Body).Should().Contain(SearchWarningCode.AccessCheckUnavailable);
        HasNextPage(rest.Body).Should().BeFalse();
        rest.Body.GetRawText().Should().NotContain("SECRET");
        Warnings(host, "the document access check did not finish within").Should().ContainSingle(
            "an operator sees that the trim ran out of time, not only that rows were withheld")
            .Which.Properties["LimitMs"].Should().Be((long)Limit.TotalMilliseconds);
    }

    [Fact]
    public async Task RestSearchEntity_WhenTheDocumentCheckAnswersInTime_ServesTheReadableRows_WithNoTimeLimitWarning()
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
        Warnings(host, "did not finish within").Should().BeEmpty("both access steps answered in time");
    }

    [Fact]
    public async Task RestSearchEntity_WhenTheParentCheckNeverAnswers_IsUnavailableAtTheTimeLimit_AndTheSearchNeverRuns()
    {
        var (host, clock, held) = await StartAsync();
        await using var started = host;
        host.DocumentIndex.Returns(Doc(Guid.NewGuid(), "SECRET-ONE"));

        var search = host.RestDocumentsAsync(EntityScope(Guid.NewGuid()));
        await held.Reader.ReadAsync().AsTask().WaitAsync(Guard);
        clock.Advance(Limit);
        var rest = await search.WaitAsync(AfterTheLimit);

        // GitHub #3699: a check that did not run says nothing about the caller's access, so it is a 503, no longer the 403 #3494 left.
        rest.Status.Should().Be(HttpStatusCode.ServiceUnavailable);
        rest.Body.GetProperty("code").GetString().Should().Be(SearchErrorCodes.AccessCheckUnavailable);
        host.DocumentIndex.Requests.Should().BeEmpty("the request was not authorized, so nothing was searched");
        var timedOut = Warnings(host, "the parent-record check on").Should().ContainSingle(
            "an operator sees that the check could not be completed, not only that the search was refused").Subject;
        timedOut.Message.Should().Contain("could not be completed");
        timedOut.Properties["EntitySet"].Should().Be(SearchToolsHost.Matters);
        timedOut.Properties["LimitMs"].Should().Be((long)Limit.TotalMilliseconds);
    }

    [Fact]
    public async Task RestSearchEntity_WhenTheCallerHoldsRightsButNotRead_IsDenied_AndTheWarningNamesTheRightsHeld()
    {
        await using var host = await SearchToolsHost.StartAsync();
        var parent = Guid.NewGuid();
        host.Access.Grant(SearchToolsHost.Matters, parent, AccessRights.Write);
        host.DocumentIndex.Returns(Doc(parent, "SECRET-ONE"));

        var rest = await host.RestDocumentsAsync(EntityScope(parent)).WaitAsync(Guard);

        rest.Status.Should().Be(HttpStatusCode.Forbidden);
        rest.Body.GetProperty("code").GetString().Should().Be(SearchErrorCodes.EntityAccessDenied);
        Warnings(host, "has no Read on").Should().ContainSingle()
            .Which.Properties["Rights"].Should().Be(AccessRights.Write, "the log says what the caller does hold, for diagnosis");
        Warnings(host, "did not finish within").Should().BeEmpty("Dataverse answered in time");
    }

    [Fact]
    public async Task ReadWithinTimeLimit_WhenTheCallerCancels_PropagatesTheCancellation_NotATimeout()
    {
        using var caller = new CancellationTokenSource();
        var read = SemanticSearchAuthorizationFilter.ReadWithinTimeLimitAsync(
            _ => new TaskCompletionSource<int>().Task, Limit, new FakeTimeProvider(), caller.Token);

        caller.Cancel();

        await read.Awaiting(r => r.WaitAsync(Guard)).Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task ReadWithinTimeLimit_WhenTheCallerHasAlreadyCancelled_ThrowsWithoutStartingTheRead()
    {
        var started = false;
        using var caller = new CancellationTokenSource();
        caller.Cancel();

        var read = () => SemanticSearchAuthorizationFilter.ReadWithinTimeLimitAsync(
            _ => { started = true; return Task.FromResult(1); }, Limit, new FakeTimeProvider(), caller.Token);

        await read.Should().ThrowAsync<OperationCanceledException>();
        started.Should().BeFalse("a caller that has gone costs no Dataverse read");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)] // the same value as Timeout.InfiniteTimeSpan: as a timer delay it would never fire
    [InlineData(-4000)]
    public async Task ReadWithinTimeLimit_WhenNoTimeIsLeft_IsNotInTime_WithoutStartingTheRead(int leftMs)
    {
        // A cross-record page passes what is left of its one limit to each parent check, so this is reached when the page's time ran out.
        var started = false;

        var (inTime, answer) = await SemanticSearchAuthorizationFilter.ReadWithinTimeLimitAsync(
            _ => { started = true; return Task.FromResult(1); },
            TimeSpan.FromMilliseconds(leftMs), new FakeTimeProvider(), CancellationToken.None).WaitAsync(Guard);

        inTime.Should().BeFalse();
        answer.Should().Be(0);
        started.Should().BeFalse("a check with no time left is not sent to Dataverse");
    }

    [Theory]
    [InlineData(false)] // the time limit passed
    [InlineData(true)] // the caller cancelled
    public async Task ReadWithinTimeLimit_AnAbandonedReadThatFaultsLater_RaisesNoUnobservedTaskException(bool callerCancels)
    {
        var marker = $"ABANDONED-SEARCH-ACCESS-READ-1821-{Guid.NewGuid():N}";
        var unobserved = new ConcurrentQueue<Exception>();
        void OnUnobserved(object? sender, UnobservedTaskExceptionEventArgs e)
        {
            foreach (var inner in e.Exception.Flatten().InnerExceptions)
            {
                unobserved.Enqueue(inner);
            }
        }

        TaskScheduler.UnobservedTaskException += OnUnobserved;
        try
        {
            // Everything that references the abandoned read lives and dies inside this call, so it is collectable when it returns.
            await AbandonThenFaultTheReadAsync(marker, callerCancels).WaitAsync(Guard);

            for (var i = 0; i < 3; i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= OnUnobserved;
        }

        unobserved.Where(e => e.Message == marker).Should().BeEmpty("the abandoned read's late fault is observed, not left to the finalizer");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task AbandonThenFaultTheReadAsync(string marker, bool callerCancels)
    {
        var read = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var clock = new FakeTimeProvider();
        using var caller = new CancellationTokenSource();
        var call = SemanticSearchAuthorizationFilter.ReadWithinTimeLimitAsync(_ => read.Task, Limit, clock, caller.Token);

        if (callerCancels)
        {
            caller.Cancel();
            await call.Awaiting(c => c.WaitAsync(Guard)).Should().ThrowAsync<OperationCanceledException>();
        }
        else
        {
            clock.Advance(Limit);
            (await call.WaitAsync(Guard)).InTime.Should().BeFalse();
        }

        read.SetException(new InvalidOperationException(marker));
    }

    private static IEnumerable<CapturedLog> Warnings(SearchToolsHost host, string text) =>
        host.World.Logs.Entries.Where(e => e.Level == LogLevel.Warning && e.Message.Contains(text, StringComparison.Ordinal)).ToList();

    private static async Task<(SearchToolsHost Host, FakeTimeProvider Clock, Channel<TaskCompletionSource<AccessSnapshot>> Held)> StartAsync()
    {
        var clock = new FakeTimeProvider(TimeProvider.System.GetUtcNow());
        var host = await SearchToolsHost.StartAsync(new SearchToolsWorld { Clock = clock });
        var held = Channel.CreateUnbounded<TaskCompletionSource<AccessSnapshot>>();
        host.Access.HeldRecordCalls = held;
        return (host, clock, held);
    }

    private static AccessSnapshot Snapshot(Guid record, AccessRights rights, bool faulted = false) => new()
    {
        UserId = SearchToolsHost.CallerOid.ToString("D"),
        ResourceId = record.ToString("D"),
        AccessRights = rights,
        Faulted = faulted,
    };

    private static object AllScope() => new { query = "agreement", scope = "all", options = new { limit = 20, offset = 0 } };

    private static object EntityScope(Guid parent) => new
    {
        query = "agreement",
        scope = "entity",
        entityType = "matter",
        entityId = parent.ToString("D"),
        options = new { limit = 20, offset = 0 },
    };

    private static IEnumerable<string?> WarningCodes(JsonElement body) =>
        body.GetProperty("metadata").TryGetProperty("warnings", out var warnings) && warnings.ValueKind == JsonValueKind.Array
            ? warnings.EnumerateArray().Select(w => w.GetProperty("code").GetString()).ToList()
            : [];

    /// <summary>Whether the page offers a next page: the route returns it as an opaque cursor (GitHub #3422), or as an offset.</summary>
    private static bool HasNextPage(JsonElement body)
    {
        var metadata = body.GetProperty("metadata");
        return (metadata.TryGetProperty("nextCursor", out var cursor) && cursor.ValueKind == JsonValueKind.String
                && !string.IsNullOrEmpty(cursor.GetString()))
            || (metadata.TryGetProperty("nextOffset", out var offset) && offset.ValueKind == JsonValueKind.Number);
    }
}
