// REGRESSION — GitHub #3494: during a Dataverse outage the access steps of a document search had no overall time limit. Each waited as
// long as its HTTP clients allowed: the parent-record checks of a cross-record page (up to 25, about 90 s each) and the readable-document
// trim. A search ran past the App Service front end's limit (about 230 s) and the caller got a 499.
//
// Now each step has SemanticSearchAuthorizationFilter.AccessStepTimeLimit (10 s): the scope=entity parent check, all parent checks of a
// scope=all page together, and the trim. A step that runs out of time fails closed, as one that faulted:
//   - a scope=all page whose parent checks gave no answer: 200, no rows, ACCESS_CHECK_UNAVAILABLE, no next page (MCP: 503);
//   - a page whose time ran out after some rows were checked: those rows, PARTIAL_RESULTS;
//   - a trim that does not finish, even one that ignores its token: 200, no rows, ACCESS_CHECK_UNAVAILABLE;
//   - a scope=entity parent check that does not finish: denied (403), the search never runs.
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

    [Fact]
    public async Task RestSearchAll_WhenAParentCheckNeverAnswers_EndsAtTheTimeLimit_WithNoRowsAndTheAccessCheckUnavailableWarning()
    {
        var (host, clock, held) = await StartAsync();
        await using var started = host;
        host.DocumentIndex.Returns(Doc(Guid.NewGuid(), "SECRET-ONE"), Doc(Guid.NewGuid(), "SECRET-TWO"));

        var search = host.RestDocumentsAsync(AllScope());
        var check = await held.Reader.ReadAsync().AsTask().WaitAsync(Guard);
        clock.Advance(Limit);
        var rest = await search.WaitAsync(Guard);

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
        var rest = await search.WaitAsync(Guard);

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
        var result = await call.WaitAsync(Guard);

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
        var rest = await search.WaitAsync(Guard);

        rest.Status.Should().Be(HttpStatusCode.OK);
        rest.Body.GetProperty("results").GetArrayLength().Should().Be(0, "a trim that did not finish shows no rows");
        WarningCodes(rest.Body).Should().Contain(SearchWarningCode.AccessCheckUnavailable);
        HasNextPage(rest.Body).Should().BeFalse();
        rest.Body.GetRawText().Should().NotContain("SECRET");
    }

    [Fact]
    public async Task RestSearchEntity_WhenTheParentCheckNeverAnswers_IsDeniedAtTheTimeLimit_AndTheSearchNeverRuns()
    {
        var (host, clock, held) = await StartAsync();
        await using var started = host;
        host.DocumentIndex.Returns(Doc(Guid.NewGuid(), "SECRET-ONE"));

        var search = host.RestDocumentsAsync(EntityScope(Guid.NewGuid()));
        await held.Reader.ReadAsync().AsTask().WaitAsync(Guard);
        clock.Advance(Limit);
        var rest = await search.WaitAsync(Guard);

        rest.Status.Should().Be(HttpStatusCode.Forbidden);
        rest.Body.GetProperty("code").GetString().Should().Be(SearchErrorCodes.EntityAccessDenied);
        host.DocumentIndex.Requests.Should().BeEmpty("the request was not authorized, so nothing was searched");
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

    // ── GitHub #1821 (mutation night 2026-12-05): the lines #3494 added that no test above pinned ──────────────────────────

    /// <summary>How long a step may take once its time is up. Far below the 10 s limit, so a step timed on the real clock fails.</summary>
    private static readonly TimeSpan Prompt = TimeSpan.FromSeconds(5);

    private const string ParentCheckTimedOut = "Semantic search: the parent-record check on";
    private const string DocumentCheckTimedOut = "Semantic search: the document access check did not finish within 10000 ms";

    [Fact]
    public async Task RestSearchEntity_WhenTheParentCheckNeverAnswers_LogsTheTimeLimit_ThenTheDenial()
    {
        var logs = new CapturingLogs();
        var (host, clock, held) = await StartAsync(logs);
        await using var started = host;

        var search = host.RestDocumentsAsync(EntityScope(Guid.NewGuid()));
        await held.Reader.ReadAsync().AsTask().WaitAsync(Guard);
        clock.Advance(Limit);
        (await search.WaitAsync(Guard)).Status.Should().Be(HttpStatusCode.Forbidden);

        Warnings(logs).Should().ContainSingle(m => m.StartsWith(ParentCheckTimedOut, StringComparison.Ordinal))
            .Which.Should().EndWith("did not finish within 10000 ms; denied (fail closed)");
        Warnings(logs).Should().ContainSingle(m => m.StartsWith("Semantic search DENIED: caller", StringComparison.Ordinal))
            .Which.Should().EndWith("(rights=None)", "a check that gave no answer granted nothing");
    }

    [Fact]
    public async Task RestSearchEntity_WhenTheParentCheckAnswersWithoutRead_LogsTheRightsHeld_AndNoTimeLimit()
    {
        var logs = new CapturingLogs();
        var (host, _, held) = await StartAsync(logs);
        await using var started = host;
        var parent = Guid.NewGuid();

        var search = host.RestDocumentsAsync(EntityScope(parent));
        (await held.Reader.ReadAsync().AsTask().WaitAsync(Guard)).SetResult(Snapshot(parent, AccessRights.Write));
        var rest = await search.WaitAsync(Guard);

        rest.Status.Should().Be(HttpStatusCode.Forbidden);
        rest.Body.GetProperty("code").GetString().Should().Be(SearchErrorCodes.EntityAccessDenied);
        Warnings(logs).Should().ContainSingle(m => m.StartsWith("Semantic search DENIED: caller", StringComparison.Ordinal))
            .Which.Should().EndWith("(rights=Write)", "the denial records what Dataverse answered");
        Warnings(logs).Should().NotContain(m => m.StartsWith(ParentCheckTimedOut, StringComparison.Ordinal),
            "the check answered in time");
    }

    [Fact]
    public async Task RestSearchEntity_WhenEveryCheckAnswersInTime_LogsNoTimeLimitWarning()
    {
        var logs = new CapturingLogs();
        var (host, _) = await StartEntityAsync(logs);
        await using var started = host;
        var parent = Guid.NewGuid();
        host.Access.Grant(SearchToolsHost.Matters, parent, AccessRights.Read);
        host.DocumentIndex.Returns(Doc(parent, "Alpha"));

        var rest = await host.RestDocumentsAsync(EntityScope(parent)).WaitAsync(Guard);

        rest.Status.Should().Be(HttpStatusCode.OK);
        rest.Body.GetProperty("results").GetArrayLength().Should().Be(1);
        Warnings(logs).Should().NotContain(m => m.Contains("did not finish within", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RestSearchEntity_TheDocumentCheckRunsOnTheRequestClock_AndItsTimeLimitIsLogged()
    {
        var logs = new CapturingLogs();
        var (host, clock) = await StartEntityAsync(logs);
        await using var started = host;
        var parent = Guid.NewGuid();
        host.Access.Grant(SearchToolsHost.Matters, parent, AccessRights.Read);
        host.DocumentIndex.Returns(Doc(parent, "SECRET-ONE"));
        host.Trim.Hang = true;

        var search = host.RestDocumentsAsync(EntityScope(parent));
        await host.Trim.HangStarted.Task.WaitAsync(Guard);
        clock.Advance(Limit);

        // Advancing the request's clock ends the step; a step timed on the real clock would still wait its 10 s here.
        var rest = await search.WaitAsync(Prompt);

        rest.Body.GetProperty("results").GetArrayLength().Should().Be(0);
        Warnings(logs).Should().ContainSingle(m => m == DocumentCheckTimedOut);
    }

    [Fact]
    public async Task RestSearchEntity_WhenTheDocumentCheckGivesNoResultInTime_FailsClosed()
    {
        var (host, _) = await StartEntityAsync();
        await using var started = host;
        var parent = Guid.NewGuid();
        host.Access.Grant(SearchToolsHost.Matters, parent, AccessRights.Read);
        host.DocumentIndex.Returns(Doc(parent, "SECRET-ONE"));
        host.Trim.AnswerNull = true;

        var rest = await host.RestDocumentsAsync(EntityScope(parent)).WaitAsync(Guard);

        rest.Status.Should().Be(HttpStatusCode.OK);
        rest.Body.GetProperty("results").GetArrayLength().Should().Be(0, "no answer is not an answer: no rows are served");
        WarningCodes(rest.Body).Should().Contain(SearchWarningCode.AccessCheckUnavailable);
        HasNextPage(rest.Body).Should().BeFalse();
        rest.Body.GetRawText().Should().NotContain("SECRET");
    }

    [Fact]
    public async Task ReadWithinTimeLimit_WhenTheCallerHasAlreadyCancelled_ThrowsWithoutStartingTheRead()
    {
        var started = 0;
        var read = SemanticSearchAuthorizationFilter.ReadWithinTimeLimitAsync(
            _ => { started++; return Task.FromResult(1); }, Limit, new FakeTimeProvider(), new CancellationToken(canceled: true));

        await read.Awaiting(r => r.WaitAsync(Guard)).Should().ThrowAsync<OperationCanceledException>();
        started.Should().Be(0);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task ReadWithinTimeLimit_WithNoTimeLeft_IsNotInTime_AndNeverStartsTheRead(int milliseconds)
    {
        var started = 0;

        var (inTime, answer) = await SemanticSearchAuthorizationFilter.ReadWithinTimeLimitAsync(
            _ => { started++; return Task.FromResult(42); }, TimeSpan.FromMilliseconds(milliseconds), new FakeTimeProvider(),
            CancellationToken.None).WaitAsync(Guard);

        inTime.Should().BeFalse();
        answer.Should().Be(0);
        started.Should().Be(0, "a read with no time to finish is not started");
    }

    [Fact]
    public async Task ReadWithinTimeLimit_ObservesTheFaultOfARead_AbandonedAtTheTimeLimit()
    {
        var clock = new FakeTimeProvider();
        var marker = new InvalidOperationException("abandoned read fault (#1821 time limit)");
        var abandoned = new Holder();

        var read = SemanticSearchAuthorizationFilter.ReadWithinTimeLimitAsync(abandoned.Start, Limit, clock, CancellationToken.None);
        clock.Advance(Limit);
        (await read.WaitAsync(Guard)).InTime.Should().BeFalse();

        (await FaultIsUnobservedAsync(abandoned, marker)).Should().BeFalse("the abandoned read's fault is observed");
    }

    [Fact]
    public async Task ReadWithinTimeLimit_ObservesTheFaultOfARead_AbandonedWhenTheCallerCancels()
    {
        var marker = new InvalidOperationException("abandoned read fault (#1821 caller cancel)");
        var abandoned = new Holder();

        (await CancelledByTheCallerAsync(abandoned)).Should().BeTrue();

        (await FaultIsUnobservedAsync(abandoned, marker)).Should().BeFalse("the abandoned read's fault is observed");
    }

    /// <summary>
    /// Starts a read and cancels it as the caller, keeping nothing of it once it returns (the caller's token, the read's task and its
    /// exception all go out of scope here), so only the read itself can still reach the abandoned task. True when it threw the cancellation.
    /// </summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static async Task<bool> CancelledByTheCallerAsync(Holder abandoned)
    {
        using var caller = new CancellationTokenSource();
        var read = SemanticSearchAuthorizationFilter.ReadWithinTimeLimitAsync(abandoned.Start, Limit, new FakeTimeProvider(), caller.Token);
        caller.Cancel();
        try
        {
            await read.WaitAsync(Guard);
            return false;
        }
        catch (OperationCanceledException)
        {
            return true;
        }
    }

    /// <summary>A read that never answers on its own; the test faults it after the time limit gave up on it.</summary>
    private sealed class Holder
    {
        public TaskCompletionSource<int>? Pending { get; set; }

        public Task<int> Start(CancellationToken token)
        {
            Pending = new TaskCompletionSource<int>();
            return Pending.Task;
        }
    }

    /// <summary>
    /// Faults the abandoned read, drops every reference to it and collects: true when the runtime reports that fault as unobserved.
    /// Only <paramref name="marker"/> counts, so another test's unobserved task cannot fail this one.
    /// </summary>
    private static async Task<bool> FaultIsUnobservedAsync(Holder abandoned, Exception marker)
    {
        var unobserved = false;
        EventHandler<UnobservedTaskExceptionEventArgs> handler = (_, e) =>
        {
            if (e.Exception.Flatten().InnerExceptions.Contains(marker))
            {
                unobserved = true;
            }
        };
        TaskScheduler.UnobservedTaskException += handler;
        try
        {
            FaultAndForget(abandoned, marker);
            for (var i = 0; i < 3 && !unobserved; i++)
            {
                await Task.Delay(50);
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }

            return unobserved;
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= handler;
        }
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void FaultAndForget(Holder abandoned, Exception marker)
    {
        abandoned.Pending!.SetException(marker);
        abandoned.Pending = null;
    }

    private static IEnumerable<string> Warnings(CapturingLogs logs) =>
        logs.Entries.Where(e => e.Level == Microsoft.Extensions.Logging.LogLevel.Warning).Select(e => e.Message).ToList();

    private static async Task<(SearchToolsHost Host, FakeTimeProvider Clock)> StartEntityAsync(CapturingLogs? logs = null)
    {
        var clock = new FakeTimeProvider(TimeProvider.System.GetUtcNow());
        return (await SearchToolsHost.StartAsync(new SearchToolsWorld { Clock = clock, Logs = logs }), clock);
    }

    private static async Task<(SearchToolsHost Host, FakeTimeProvider Clock, Channel<TaskCompletionSource<AccessSnapshot>> Held)> StartAsync(
        CapturingLogs? logs = null)
    {
        var clock = new FakeTimeProvider(TimeProvider.System.GetUtcNow());
        var host = await SearchToolsHost.StartAsync(new SearchToolsWorld { Clock = clock, Logs = logs });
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
