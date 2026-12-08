// REGRESSION — GitHub #3496: when document search could not run its caller-scoped readability check (Dataverse unreachable, a
// timeout, no verified caller), it returned an empty page with no warning, so the user or Copilot read "no documents matched" when
// the access check simply did not run. Fail closed stays (no rows, no next page); the empty page is now announced:
//   - REST POST /api/ai/search: 200, no rows, warning ACCESS_CHECK_UNAVAILABLE;
//   - MCP spaarke_search_documents: isError, reasonCode ACCESS_CHECK_UNAVAILABLE, 503.
// A page with nothing to check carries no such warning, and a trim that throws stays the route's failure, never an empty "no match".
//
// WHAT RUNS: the production search route and MCP tool over the real shared access method, substituted only at the module boundaries
// (tests/integration/contract/Api/Mcp/Search/SearchToolsHost.cs).

using System.Net;
using System.Text.Json;
using FluentAssertions;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Models.Ai.SemanticSearch;
using Sprk.Bff.Api.Tests.Api.Mcp.Search;
using Xunit;
using static Sprk.Bff.Api.Tests.Api.Mcp.Search.SearchToolsTestSupport;

namespace Sprk.Bff.Api.Tests.Integration.Regression;

public sealed class Issue3496_SearchAccessCheckUnavailableTests
{
    private const string DocumentsTool = "spaarke_search_documents";

    [Fact]
    public async Task RestSearch_WhenTheAccessCheckIsWithheld_ReturnsNoRows_AndTheAccessCheckUnavailableWarning()
    {
        await using var host = await SearchToolsHost.StartAsync();
        var parent = Guid.NewGuid();
        host.Access.Grant(SearchToolsHost.Matters, parent, AccessRights.Read);
        host.DocumentIndex.Returns(Doc(parent, "SECRET-ONE"), Doc(parent, "SECRET-TWO"));
        host.Trim.Withhold = true;

        var rest = await host.RestDocumentsAsync(EntityScope(parent));

        rest.Status.Should().Be(HttpStatusCode.OK);
        rest.Body.GetProperty("results").GetArrayLength().Should().Be(0, "fail closed: a check that could not run shows no rows");
        WarningCodes(rest.Body).Should().Contain(SearchWarningCode.AccessCheckUnavailable);
        rest.Body.GetRawText().Should().NotContain("SECRET");
    }

    [Fact]
    public async Task RestSearch_WhenThereIsNothingToCheck_CarriesNoAccessCheckWarning()
    {
        await using var host = await SearchToolsHost.StartAsync();
        var parent = Guid.NewGuid();
        host.Access.Grant(SearchToolsHost.Matters, parent, AccessRights.Read);
        host.DocumentIndex.Returns();
        host.Trim.Withhold = true;

        var rest = await host.RestDocumentsAsync(EntityScope(parent));

        rest.Status.Should().Be(HttpStatusCode.OK);
        WarningCodes(rest.Body).Should().NotContain(SearchWarningCode.AccessCheckUnavailable, "nothing was withheld: the index matched nothing");
    }

    [Fact]
    public async Task RestSearch_WhenTheAccessCheckThrows_IsNotAnEmptySuccess()
    {
        await using var host = await SearchToolsHost.StartAsync();
        var parent = Guid.NewGuid();
        host.Access.Grant(SearchToolsHost.Matters, parent, AccessRights.Read);
        host.DocumentIndex.Returns(Doc(parent, "SECRET-THROWN"));
        host.Trim.Fault = new InvalidOperationException("SECRET-DATAVERSE-FAULT");

        var rest = await host.RestDocumentsAsync(EntityScope(parent));

        ((int)rest.Status).Should().BeGreaterThanOrEqualTo(500, "a faulted check is a failure, never a page that reads as no match");
        rest.Body.GetRawText().Should().NotContain("SECRET");
    }

    [Fact]
    public async Task McpSearch_WhenTheAccessCheckIsWithheld_IsAnErrorThatSaysTheCheckDidNotRun()
    {
        await using var host = await SearchToolsHost.StartAsync();
        var parent = Guid.NewGuid();
        host.Access.Grant(SearchToolsHost.Matters, parent, AccessRights.Read);
        host.DocumentIndex.Returns(Doc(parent, "SECRET-ONE"));
        host.Trim.Withhold = true;

        var result = await host.CallToolAsync(DocumentsTool, new { query = "agreement", entityType = "matter", entityId = parent });

        IsError(result).Should().BeTrue(result.GetRawText());
        Code(result).Should().Be(SearchWarningCode.AccessCheckUnavailable);
        Status(result).Should().Be(503);
        Text(result).Should().Contain("could not check").And.NotContain("No documents you can open matched");
    }

    [Fact]
    public async Task McpSearch_WhenThereIsNothingToCheck_StillSaysNothingMatched()
    {
        await using var host = await SearchToolsHost.StartAsync();
        var parent = Guid.NewGuid();
        host.Access.Grant(SearchToolsHost.Matters, parent, AccessRights.Read);
        host.DocumentIndex.Returns();
        host.Trim.Withhold = true;

        var result = await host.CallToolAsync(DocumentsTool, new { query = "agreement", entityType = "matter", entityId = parent });

        IsError(result).Should().BeFalse(result.GetRawText());
        Text(result).Should().Contain("No documents you can open matched");
    }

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
}
