// Regression anchor for GitHub #3677, review round 1: the check that withholds the creator's name from a caller who is not an internal
// systemuser asked Dataverse who the caller is (a Dataverse read) with no time limit, on every search that returned a name, after the
// access steps rather than beside them.
//
// Now:
//   - the read has SemanticSearchAuthorizationFilter.AccessStepTimeLimit like the other access steps; one that does not finish in time
//     withholds the names (fail closed), and the rows are still served;
//   - a fault of the read withholds the names, and the log line says what is withheld (creator names), not only documents;
//   - the MCP document search (SearchDocumentsAsCallerAsync) never emits a creator name, so it asks nothing and strips the names;
//   - scope=documentIds already asked who the caller is in the request phase (the external document narrowing), so the result phase
//     reuses that answer: one lookup in all, not two.
//
// WHAT RUNS: the production search route and MCP tool over the real shared access method (tests/integration/contract/Api/Mcp/Search/
// SearchToolsHost.cs), the caller's lookup wrapped in a counter that can hang (CallerResolverProbe). Time limits run on a
// FakeTimeProvider the test advances.

using System.Net;
using System.Text.Json;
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

public sealed class Issue3677_SearchCreatorNameReadTests
{
    private const string DocumentsTool = "spaarke_search_documents";
    private const string Author = "Pat Person";

    /// <summary>A guard against a test that hangs; it measures nothing.</summary>
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan Limit = SemanticSearchAuthorizationFilter.AccessStepTimeLimit;

    /// <summary>
    /// How long a test waits for the answer once the fake clock has passed the limit. Shorter than the limit itself, so a time limit
    /// that ran on the real clock instead of the request's would fail the test rather than pass after a real 10 s.
    /// </summary>
    private static readonly TimeSpan AfterTheLimit = Limit / 2;

    [Fact]
    public async Task RestSearchEntity_WhenTheCallerLookupForCreatorNamesNeverAnswers_EndsAtTheTimeLimit_ServingTheRowsWithoutTheName()
    {
        var clock = new FakeTimeProvider(TimeProvider.System.GetUtcNow());
        await using var host = await SearchToolsHost.StartAsync(new SearchToolsWorld { Clock = clock });
        var parent = Guid.NewGuid();
        host.Access.Grant(SearchToolsHost.Matters, parent, AccessRights.Read);
        host.DocumentIndex.Returns(Doc(parent, "Alpha") with { CreatedBy = Author });
        host.World.CallerProbe.Hang = true;

        var search = host.RestDocumentsAsync(EntityScope(parent));
        await host.World.CallerProbe.HangStarted.Task.WaitAsync(Guard);
        clock.Advance(Limit);
        var rest = await search.WaitAsync(AfterTheLimit);

        rest.Status.Should().Be(HttpStatusCode.OK);
        RowNames(rest.Body).Should().Equal(["Alpha"], "a lookup that ran out of time costs the names, not the rows");
        CreatedBy(rest.Body).Should().BeNull("the caller is not known to be an internal systemuser");
        rest.Body.GetRawText().Should().NotContain(Author);
        host.World.Logs.Entries
            .Where(e => e.Level == LogLevel.Warning && e.Message.Contains("creator names", StringComparison.Ordinal)
                && e.Message.Contains("did not finish within", StringComparison.Ordinal))
            .Should().ContainSingle("an operator sees that the lookup ran out of time")
            .Which.Properties["LimitMs"].Should().Be((long)Limit.TotalMilliseconds);
    }

    [Fact]
    public async Task RestSearchEntity_WhenTheCallerLookupForCreatorNamesFaults_ServesTheRowsWithoutTheName_AndTheLogSaysCreatorNamesAreWithheld()
    {
        await using var host = await SearchToolsHost.StartAsync();
        var parent = Guid.NewGuid();
        host.Access.Grant(SearchToolsHost.Matters, parent, AccessRights.Read);
        host.DocumentIndex.Returns(Doc(parent, "Alpha") with { CreatedBy = Author });
        host.World.CallerProbe.Fault = new InvalidOperationException("systemuser read failed");

        var rest = await host.RestDocumentsAsync(EntityScope(parent)).WaitAsync(Guard);

        rest.Status.Should().Be(HttpStatusCode.OK);
        RowNames(rest.Body).Should().Equal(["Alpha"]);
        CreatedBy(rest.Body).Should().BeNull("fail closed: a caller whose flag cannot be read is not shown who created the document");
        host.World.Logs.Entries
            .Where(e => e.Level == LogLevel.Warning && e.Message.Contains("only creator names are withheld", StringComparison.Ordinal))
            .Should().ContainSingle("the log names what is withheld: creator names, not documents");
    }

    [Fact]
    public async Task RestSearchEntity_ForAnInternalCaller_ShowsTheName_AfterOneCallerLookup()
    {
        await using var host = await SearchToolsHost.StartAsync();
        var parent = Guid.NewGuid();
        host.Access.Grant(SearchToolsHost.Matters, parent, AccessRights.Read);
        host.DocumentIndex.Returns(Doc(parent, "Alpha") with { CreatedBy = Author });

        var rest = await host.RestDocumentsAsync(EntityScope(parent)).WaitAsync(Guard);

        rest.Status.Should().Be(HttpStatusCode.OK);
        CreatedBy(rest.Body).Should().Be(Author, "the control: an internal caller is shown the creator");
        host.World.CallerProbe.Calls.Should().Be(1, "the request phase of scope=entity asks nothing about the caller; the names check asks once");
    }

    [Fact]
    public async Task RestSearchEntity_WhenNoRowCarriesAName_AsksNothingAboutTheCaller()
    {
        await using var host = await SearchToolsHost.StartAsync();
        var parent = Guid.NewGuid();
        host.Access.Grant(SearchToolsHost.Matters, parent, AccessRights.Read);
        host.DocumentIndex.Returns(Doc(parent, "Alpha") with { CreatedBy = null });

        var rest = await host.RestDocumentsAsync(EntityScope(parent)).WaitAsync(Guard);

        rest.Status.Should().Be(HttpStatusCode.OK);
        host.World.CallerProbe.Calls.Should().Be(0);
    }

    [Fact]
    public async Task McpSearch_MakesNoCallerLookupForCreatorNames_AndTheSharedMethodStripsThem()
    {
        await using var host = await SearchToolsHost.StartAsync();
        var parent = Guid.NewGuid();
        host.Access.Grant(SearchToolsHost.Matters, parent, AccessRights.Read);
        host.DocumentIndex.Returns(Doc(parent, "Alpha") with { CreatedBy = Author });

        var result = await host.CallToolAsync(
            DocumentsTool, new { query = "agreement", entityType = "matter", entityId = parent.ToString("D") }).WaitAsync(Guard);
        var direct = await SemanticSearchAuthorizationFilter.SearchDocumentsAsCallerAsync(
            host.DirectContext(),
            new SemanticSearchRequest { Query = "agreement", Scope = SearchScope.Entity, EntityType = "matter", EntityId = parent.ToString("D") },
            CancellationToken.None).WaitAsync(Guard);

        IsError(result).Should().BeFalse(result.GetRawText());
        ItemIds(result).Should().HaveCount(1, "the row itself is returned");
        direct.Response!.Results.Should().ContainSingle().Which.CreatedBy.Should().BeNull("this host never shows a creator name");
        host.World.CallerProbe.Calls.Should().Be(0, "a host that shows no names does not ask who the caller is for them");
    }

    [Fact]
    public async Task RestSearchDocumentIds_ReusesTheCallerAnswerOfTheRequestPhase_ForTheCreatorNames()
    {
        await using var host = await SearchToolsHost.StartAsync();
        var parent = Guid.NewGuid();
        var document = Guid.NewGuid();
        host.Access.Grant(SearchToolsHost.Documents, document, AccessRights.Read);
        host.DocumentIndex.Returns(Doc(parent, "Alpha", id: document) with { CreatedBy = Author });

        var rest = await host.RestDocumentsAsync(
            new { query = "agreement", scope = "documentIds", documentIds = new[] { document.ToString("D") } }).WaitAsync(Guard);

        rest.Status.Should().Be(HttpStatusCode.OK, rest.Body.GetRawText());
        RowNames(rest.Body).Should().Equal(["Alpha"]);
        CreatedBy(rest.Body).Should().Be(Author, "an internal caller is shown the creator");
        host.World.CallerProbe.Calls.Should().Be(1, "the external document narrowing of the request phase asked who the caller is; the result phase reuses it");
    }

    private static object EntityScope(Guid parent) => new
    {
        query = "agreement",
        scope = "entity",
        entityType = "matter",
        entityId = parent.ToString("D"),
        options = new { limit = 20, offset = 0 },
    };

    private static IEnumerable<string?> RowNames(JsonElement body) =>
        body.GetProperty("results").EnumerateArray().Select(r => r.GetProperty("name").GetString()).ToList();

    /// <summary>The <c>createdBy</c> of the only row; null when the row has none.</summary>
    private static string? CreatedBy(JsonElement body)
    {
        var row = body.GetProperty("results").EnumerateArray().Should().ContainSingle().Subject;
        return row.TryGetProperty("createdBy", out var name) && name.ValueKind == JsonValueKind.String ? name.GetString() : null;
    }
}
