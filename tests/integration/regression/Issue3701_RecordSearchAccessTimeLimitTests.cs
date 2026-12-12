// REGRESSION — GitHub #3701: record search (POST /api/ai/search/records and the MCP spaarke_find_records tool) checked each returned
// record as the caller, one after another, and each check waited only on the caller's own cancellation. During a Dataverse outage each
// check can wait about 90 s, so a record search could run past the App Service front end's limit (about 230 s) and the caller got a 499;
// and a record whose check faulted was dropped with nothing to say so.
//
// Now the page's checks share ONE time limit (SemanticSearchAuthorizationFilter.DocumentIdsCheckTimeLimit) and fail closed:
//   - a record not checked in time, or whose check got no answer (it faulted), is withheld;
//   - the response says so: metadata.warnings carries ACCESS_CHECK_UNAVAILABLE (the same shape and code as document search);
//   - the MCP tool answers an EMPTY page with that warning as a 503 error, and a partial page as a success that says it may be incomplete;
//   - a real answer of "no access" is unchanged: the record is dropped with no warning; the healthy path is unchanged.
//
// WHAT RUNS: the production record search route and MCP tool over the real shared access method, substituted only at the module
// boundaries (tests/integration/contract/Api/Mcp/Search/SearchToolsHost.cs). The time limit runs on a FakeTimeProvider the test advances.

using System.Net;
using System.Text.Json;
using System.Threading.Channels;
using FluentAssertions;
using Microsoft.Extensions.Time.Testing;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Models.Ai.RecordSearch;
using Sprk.Bff.Api.Models.Ai.SemanticSearch;
using Sprk.Bff.Api.Tests.Api.Mcp.Search;
using Xunit;
using static Sprk.Bff.Api.Tests.Api.Mcp.Search.SearchToolsTestSupport;

namespace Sprk.Bff.Api.Tests.Integration.Regression;

public sealed class Issue3701_RecordSearchAccessTimeLimitTests
{
    private const string RecordsTool = "spaarke_find_records";

    /// <summary>A guard against a test that hangs; it measures nothing.</summary>
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan Limit = SemanticSearchAuthorizationFilter.DocumentIdsCheckTimeLimit;

    /// <summary>
    /// How long a test waits for the answer once the fake clock has passed the limit. Shorter than the limit itself, so a time limit that
    /// ran on the real clock instead of the request's would fail the test rather than pass after a real wait.
    /// </summary>
    private static readonly TimeSpan AfterTheLimit = Limit / 3;

    [Fact]
    public async Task RestRecordSearch_WhenACheckNeverAnswers_EndsAtTheTimeLimit_WithNoRowsAndTheAccessCheckUnavailableWarning()
    {
        var (host, clock, held) = await StartAsync();
        await using var started = host;
        host.RecordIndex.Returns(Record(Guid.NewGuid(), "SECRET-ONE"), Record(Guid.NewGuid(), "SECRET-TWO"));

        var search = host.RestRecordsAsync(RecordsBody());
        var check = await held.Reader.ReadAsync().AsTask().WaitAsync(Guard);
        clock.Advance(Limit);
        var rest = await search.WaitAsync(AfterTheLimit);

        rest.Status.Should().Be(HttpStatusCode.OK);
        rest.Body.GetProperty("results").GetArrayLength().Should().Be(0, "fail closed: a record not checked in time is not served");
        rest.Body.GetProperty("metadata").GetProperty("totalCount").GetInt32().Should().Be(0, "the unfiltered total is never shown");
        WarningCodes(rest.Body).Should().Equal([SearchWarningCode.AccessCheckUnavailable]);
        rest.Body.GetRawText().Should().NotContain("SECRET");
        check.Task.IsCanceled.Should().BeTrue("the abandoned read's token is cancelled at the limit");
        held.Reader.TryRead(out _).Should().BeFalse("checking stops at the limit; the second record is never asked");
    }

    [Fact]
    public async Task RestRecordSearch_TheChecksShareOneTimeLimit_SoTheRowsCheckedInTimeAreServed_AndTheRestAreWithheldWithTheWarning()
    {
        var (host, clock, held) = await StartAsync();
        await using var started = host;
        var first = Guid.NewGuid();
        host.RecordIndex.Returns(Record(first, "Alpha"), Record(Guid.NewGuid(), "SECRET-LATE"), Record(Guid.NewGuid(), "SECRET-LATER"));

        var search = host.RestRecordsAsync(RecordsBody());

        // The first check answers after 9 s; the second then has only the 6 s left of the page's 15 s.
        var one = await held.Reader.ReadAsync().AsTask().WaitAsync(Guard);
        clock.Advance(TimeSpan.FromSeconds(9));
        one.SetResult(Snapshot(first, AccessRights.Read));
        var two = await held.Reader.ReadAsync().AsTask().WaitAsync(Guard);
        clock.Advance(Limit - TimeSpan.FromSeconds(9));
        var rest = await search.WaitAsync(AfterTheLimit);

        rest.Status.Should().Be(HttpStatusCode.OK);
        rest.Body.GetProperty("results").EnumerateArray().Select(r => r.GetProperty("recordName").GetString()).Should().Equal(["Alpha"]);
        rest.Body.GetProperty("metadata").GetProperty("totalCount").GetInt32().Should().Be(1);
        WarningCodes(rest.Body).Should().Equal([SearchWarningCode.AccessCheckUnavailable]);
        two.Task.IsCanceled.Should().BeTrue();
        held.Reader.TryRead(out _).Should().BeFalse("no check starts once the limit has passed");
        rest.Body.GetRawText().Should().NotContain("SECRET-LATE");
    }

    [Fact]
    public async Task RestRecordSearch_AfterTheLimit_ARowWhoseDecisionIsAlreadyKnownIsStillServed()
    {
        var (host, clock, held) = await StartAsync();
        await using var started = host;
        var known = Guid.NewGuid();
        host.RecordIndex.Returns(Record(known, "Alpha"), Record(Guid.NewGuid(), "SECRET-LATE"), Record(known, "Alpha again"));

        var search = host.RestRecordsAsync(RecordsBody());
        (await held.Reader.ReadAsync().AsTask().WaitAsync(Guard)).SetResult(Snapshot(known, AccessRights.Read));
        await held.Reader.ReadAsync().AsTask().WaitAsync(Guard);
        clock.Advance(Limit);
        var rest = await search.WaitAsync(AfterTheLimit);

        rest.Body.GetProperty("results").EnumerateArray().Select(r => r.GetProperty("recordName").GetString())
            .Should().Equal(["Alpha", "Alpha again"], "the repeat row needs no new check, so running out of time does not withhold it");
        WarningCodes(rest.Body).Should().Equal([SearchWarningCode.AccessCheckUnavailable]);
    }

    [Fact]
    public async Task RestRecordSearch_WhenEveryCheckFaults_ReturnsNoRowsAndTheAccessCheckUnavailableWarning()
    {
        var (host, _, held) = await StartAsync();
        await using var started = host;
        var record = Guid.NewGuid();
        host.RecordIndex.Returns(Record(record, "SECRET-ONE"));

        var search = host.RestRecordsAsync(RecordsBody());
        (await held.Reader.ReadAsync().AsTask().WaitAsync(Guard)).SetResult(Snapshot(record, AccessRights.None, faulted: true));
        var rest = await search.WaitAsync(Guard);

        rest.Status.Should().Be(HttpStatusCode.OK);
        rest.Body.GetProperty("results").GetArrayLength().Should().Be(0);
        WarningCodes(rest.Body).Should().Equal([SearchWarningCode.AccessCheckUnavailable],
            "a check that could not answer is not \"nothing you can open matched\"");
    }

    [Fact]
    public async Task RestRecordSearch_WhenACheckThrows_IsStillA200_WithNoRowsAndTheAccessCheckUnavailableWarning()
    {
        // Second review: a check that THROWS (rather than answering with a faulted snapshot) used to end the whole request in a 500.
        // It is "no answer", as for the document search: the row is withheld and announced, and the fault's text is never sent.
        await using var host = await SearchToolsHost.StartAsync();
        host.Access.ThrowOnRecordCalls = new HttpRequestException("dataverse unreachable");
        host.RecordIndex.Returns(Record(Guid.NewGuid(), "SECRET-ONE"));

        var rest = await host.RestRecordsAsync(RecordsBody()).WaitAsync(Guard);

        rest.Status.Should().Be(HttpStatusCode.OK);
        rest.Body.GetProperty("results").GetArrayLength().Should().Be(0, "fail closed: a record whose check threw is not served");
        rest.Body.GetProperty("metadata").GetProperty("totalCount").GetInt32().Should().Be(0);
        WarningCodes(rest.Body).Should().Equal([SearchWarningCode.AccessCheckUnavailable]);
        rest.Body.GetRawText().Should().NotContain("SECRET").And.NotContain("dataverse unreachable");
    }

    [Fact]
    public async Task McpFindRecords_WhenEveryCheckThrows_IsA503ErrorThatSaysTheCheckDidNotRun()
    {
        await using var host = await SearchToolsHost.StartAsync();
        host.Access.ThrowOnRecordCalls = new HttpRequestException("dataverse unreachable");
        host.RecordIndex.Returns(Record(Guid.NewGuid(), "SECRET-ONE"));

        var result = await host.CallToolAsync(RecordsTool, new { query = "acme" }).WaitAsync(Guard);

        IsError(result).Should().BeTrue(result.GetRawText());
        Code(result).Should().Be(SearchWarningCode.AccessCheckUnavailable);
        Status(result).Should().Be(503);
        result.GetRawText().Should().NotContain("SECRET");
    }

    [Fact]
    public async Task RestRecordSearch_WhenAFaultedCheckStillGrantsRead_ServesTheRow_WithNoWarning()
    {
        var (host, _, held) = await StartAsync();
        await using var started = host;
        var record = Guid.NewGuid();
        host.RecordIndex.Returns(Record(record, "Alpha"));

        var search = host.RestRecordsAsync(RecordsBody());
        // A Read degraded to the read probe is marked faulted (never cached), but it IS Dataverse's answer for this request.
        (await held.Reader.ReadAsync().AsTask().WaitAsync(Guard)).SetResult(Snapshot(record, AccessRights.Read, faulted: true));
        var rest = await search.WaitAsync(Guard);

        rest.Body.GetProperty("results").EnumerateArray().Select(r => r.GetProperty("recordName").GetString()).Should().Equal(["Alpha"]);
        WarningCodes(rest.Body).Should().BeEmpty();
    }

    [Fact]
    public async Task RestRecordSearch_WhenTheCallerCannotReadTheRecord_DropsItWithNoWarning()
    {
        await using var host = await SearchToolsHost.StartAsync();
        var hidden = Guid.NewGuid();
        var readable = Guid.NewGuid();
        host.Access.Grant(SearchToolsHost.Matters, readable, AccessRights.Read);
        host.Access.Grant(SearchToolsHost.Matters, hidden, AccessRights.None);
        host.RecordIndex.Returns(Record(hidden, "SECRET-ONE"), Record(readable, "Alpha"));

        var rest = await host.RestRecordsAsync(RecordsBody()).WaitAsync(Guard);

        rest.Status.Should().Be(HttpStatusCode.OK);
        rest.Body.GetProperty("results").EnumerateArray().Select(r => r.GetProperty("recordName").GetString()).Should().Equal(["Alpha"]);
        WarningCodes(rest.Body).Should().BeEmpty("Dataverse answered: no access is a real answer, not \"could not check\"");
        rest.Body.GetRawText().Should().NotContain("SECRET-ONE");
    }

    [Fact]
    public async Task RestRecordSearch_WhenEveryCheckAnswersInTime_ServesTheRows_Unchanged_AndCarriesNoWarnings()
    {
        var clock = new FakeTimeProvider(TimeProvider.System.GetUtcNow());
        await using var host = await SearchToolsHost.StartAsync(new SearchToolsWorld { Clock = clock });
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        host.Access.Grant(SearchToolsHost.Matters, a, AccessRights.Read);
        host.Access.Grant(SearchToolsHost.Matters, b, AccessRights.Read);
        host.RecordIndex.Returns(Record(a, "Alpha"), Record(b, "Beta"));

        var rest = await host.RestRecordsAsync(RecordsBody()).WaitAsync(Guard);

        rest.Status.Should().Be(HttpStatusCode.OK);
        rest.Body.GetProperty("results").EnumerateArray().Select(r => r.GetProperty("recordName").GetString()).Should().Equal(["Alpha", "Beta"]);
        rest.Body.GetProperty("metadata").GetProperty("totalCount").GetInt32().Should().Be(2);
        WarningCodes(rest.Body).Should().BeEmpty("every check answered in time");
    }

    [Fact]
    public async Task McpFindRecords_WhenEveryCheckNeverAnswers_IsA503ErrorThatSaysTheCheckDidNotRun()
    {
        var (host, clock, held) = await StartAsync();
        await using var started = host;
        host.RecordIndex.Returns(Record(Guid.NewGuid(), "SECRET-ONE"));

        var call = host.CallToolAsync(RecordsTool, new { query = "acme" });
        await held.Reader.ReadAsync().AsTask().WaitAsync(Guard);
        clock.Advance(Limit);
        var result = await call.WaitAsync(AfterTheLimit);

        IsError(result).Should().BeTrue(result.GetRawText());
        Code(result).Should().Be(SearchWarningCode.AccessCheckUnavailable);
        Status(result).Should().Be(503);
        Text(result).Should().Contain("does not mean nothing matched");
        result.GetRawText().Should().NotContain("SECRET");
    }

    [Fact]
    public async Task McpFindRecords_WhenSomeChecksAnswerAndOthersDoNot_ServesTheReadableRows_AsAPartialPage_NotAnError()
    {
        var (host, clock, held) = await StartAsync();
        await using var started = host;
        var first = Guid.NewGuid();
        host.RecordIndex.Returns(Record(first, "Alpha"), Record(Guid.NewGuid(), "SECRET-LATE"));

        var call = host.CallToolAsync(RecordsTool, new { query = "acme" });
        (await held.Reader.ReadAsync().AsTask().WaitAsync(Guard)).SetResult(Snapshot(first, AccessRights.Read));
        await held.Reader.ReadAsync().AsTask().WaitAsync(Guard);
        clock.Advance(Limit);
        var result = await call.WaitAsync(AfterTheLimit);

        IsError(result).Should().BeFalse(result.GetRawText());
        ItemIds(result).Should().Equal([first.ToString("D")]);
        Text(result).Should().Contain("may be incomplete");
        result.GetRawText().Should().NotContain("SECRET");
    }

    [Fact]
    public async Task McpFindRecords_WhenTheCallerCannotReadAnyRecord_IsASuccessWithNoMatches_NotAnAccessCheckError()
    {
        await using var host = await SearchToolsHost.StartAsync();
        var hidden = Guid.NewGuid();
        host.Access.Grant(SearchToolsHost.Matters, hidden, AccessRights.None);
        host.RecordIndex.Returns(Record(hidden, "SECRET-ONE"));

        var result = await host.CallToolAsync(RecordsTool, new { query = "acme" }).WaitAsync(Guard);

        IsError(result).Should().BeFalse(result.GetRawText());
        Items(result).Should().BeEmpty();
    }

    [Fact]
    public async Task SharedMethod_WhenTheCallerCancelsDuringTheChecks_PropagatesTheCancellation_NotAWarning()
    {
        var (host, _, held) = await StartAsync();
        await using var started = host;
        host.RecordIndex.Returns(Record(Guid.NewGuid(), "SECRET-ONE"));
        using var caller = new CancellationTokenSource();

        var search = RecordSearchAuthorizationFilter.SearchRecordsAsCallerAsync(
            host.DirectContext(), new RecordSearchRequest { Query = "acme", RecordTypes = [RecordEntityType.Matter] }, caller.Token);
        await held.Reader.ReadAsync().AsTask().WaitAsync(Guard);
        caller.Cancel();

        await search.Awaiting(s => s.WaitAsync(Guard)).Should().ThrowAsync<OperationCanceledException>();
    }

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

    private static object RecordsBody() => new { query = "acme", recordTypes = new[] { "sprk_matter" }, options = new { limit = 20, offset = 0 } };

    private static IEnumerable<string?> WarningCodes(JsonElement body) =>
        body.GetProperty("metadata").TryGetProperty("warnings", out var warnings) && warnings.ValueKind == JsonValueKind.Array
            ? warnings.EnumerateArray().Select(w => w.GetProperty("code").GetString()).ToList()
            : [];
}
