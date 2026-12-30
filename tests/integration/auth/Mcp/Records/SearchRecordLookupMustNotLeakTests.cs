// AUTH — what spaarke_search_record_lookup must never show, and what it does with no caller (spaarkeai-mcp-bff-api-r3 task 025, spec FR-05,
// NFR-05, NFR-07, ADR-028 A10, ADR-015). KEEP path: auth.
//
// WHAT RUNS: the production MCP module serving the production tool, substituted only at the caller's own Dataverse read: see
// tests/integration/contract/Api/Mcp/Records/RecordLookupHost.cs. The shape cases are in
// tests/integration/contract/Api/Mcp/Records/SearchRecordLookupToolTests.cs.
//
// TENANT: the tool reads only through the caller's own Dataverse client, which is bound to the caller's tenant and environment by the
// caller's token; it holds no app-only client, so there is no read that could cross a tenant. The host registers no app-only Dataverse seam,
// which the 403 case below leans on together with its single-read assertion (a fallback would have no seam to read from).

using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Sprk.Bff.Api.Api.Mcp;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Records;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Tests.Api.Mcp.Records;
using Xunit;
using static Sprk.Bff.Api.Tests.Api.Mcp.Records.RecordToolsTestSupport;

namespace Sprk.Bff.Api.Tests.Integration.Auth.Mcp.Records;

[Trait("category", "authorization")]
public sealed class SearchRecordLookupMustNotLeakTests
{
    private const string Tool = "spaarke_search_record_lookup";

    private static Dictionary<string, object?> Contact(string name, string email, int state = 0) =>
        new() { ["contactid"] = Guid.NewGuid().ToString("D"), ["fullname"] = name, ["emailaddress1"] = email, ["statecode"] = state };

    // ---- rows the caller cannot read, and rows that are not active --------------------------------------------------

    [Fact]
    public async Task SearchRecordLookup_ARowOfAnotherBusinessUnitIsNotInTheCallersRead_SoItNeverAppears_AndNoOtherReadIsMade()
    {
        await using var host = await RecordLookupHost.StartAsync();
        // Dataverse answers the caller's own read with the rows the caller's security lets them see; another business unit's contact is
        // not among them. The stub is the caller's client: it is the only read the tool has.
        host.User.Tables["contacts"] = [Contact("Pat Visible", "pat@example.com")];

        var result = await host.CallToolAsync(new { recordType = "matter", field = "Assigned To", query = "pat" });

        Structured(result).GetProperty("candidates").EnumerateArray().Select(c => c.GetProperty("name").GetString())
            .Should().Equal("Pat Visible");
        host.User.Requests.Should().ContainSingle("one read, as the caller; nothing widens it");
    }

    [Fact]
    public async Task SearchRecordLookup_WhenTheCallerCannotReadTheTargetTable_IsRefused_WithNoNamesAndNoSecondReadAsAnotherIdentity()
    {
        await using var host = await RecordLookupHost.StartAsync();
        host.User.Override = () => DataverseUserResponse.Fail(403, "forbidden", "SENTINEL-DETAIL-4417 the caller has no read on contact");

        var result = await host.CallToolAsync(new { recordType = "matter", field = "Assigned To", query = "pat" });

        IsError(result).Should().BeTrue(result.GetRawText());
        Code(result).Should().Be("record.unavailable");
        Structured(result).GetProperty("status").GetInt32().Should().Be(403);
        result.GetRawText().Should().NotContain("SENTINEL");
        host.User.Requests.Should().ContainSingle("no app-only fallback after a refused caller read");
    }

    [Fact]
    public async Task SearchRecordLookup_AnInactiveRow_NeverAppears()
    {
        await using var host = await RecordLookupHost.StartAsync();
        host.User.Tables["contacts"] =
        [
            Contact("Pat Active", "pat.active@example.com"),
            Contact("Pat Retired", "pat.retired@example.com", state: 1),
        ];

        var result = await host.CallToolAsync(new { recordType = "project", field = "Assigned To", query = "pat" });

        result.GetRawText().Should().Contain("Pat Active").And.NotContain("Pat Retired").And.NotContain("retired@");
    }

    // ---- no caller: nothing is read ---------------------------------------------------------------------------------

    public enum NoCaller
    {
        /// <summary>No request context at all.</summary>
        NullContext,

        /// <summary>A principal whose identity carries claims but no authentication type.</summary>
        Unauthenticated,
    }

    [Theory]
    [InlineData(NoCaller.NullContext)]
    [InlineData(NoCaller.Unauthenticated)]
    public async Task SearchRecordLookup_WithNoSignedInCaller_IsUserContextRequired_BeforeAnyRead(NoCaller @case)
    {
        await using var host = await RecordLookupHost.StartAsync();
        host.User.Tables["contacts"] = [Contact("Pat Visible", "pat@example.com")];
        var http = @case == NoCaller.NullContext ? null : host.DirectContext(authenticated: false);

        var result = JsonOf(await SearchRecordLookupTool.RunAsync(
            Args(new { recordType = "matter", field = "Assigned To", query = "pat" }), http, host.User, NullLogger.Instance, default));

        IsError(result).Should().BeTrue(result.GetRawText());
        Code(result).Should().Be(DataverseUserClientErrorCodes.UserContextRequired);
        result.GetProperty("structuredContent").GetProperty("status").GetInt32().Should().Be(401);
        host.User.Requests.Should().BeEmpty("no read without a signed-in caller, and no app-only fallback");
    }

    // ---- logs carry no query text and no name (NFR-05, ADR-015) -----------------------------------------------------

    [Fact]
    public async Task SearchRecordLookup_ASentinelQueryAndASentinelName_AreInNoLogLine_OnSuccessOrOnAFailedRead()
    {
        await using var host = await RecordLookupHost.StartAsync();
        host.User.Tables["contacts"] = [Contact("SENTINEL-NAME-4417 Doe", "sentinel-email-4417@example.com")];

        var ok = await host.CallToolAsync(new { recordType = "matter", field = "Assigned To", query = "SENTINEL-QUERY-4417" });
        host.User.Tables["contacts"] = [Contact("SENTINEL-NAME-4417 Doe", "sentinel-email-4417@example.com")];
        host.User.Override = () => DataverseUserResponse.Fail(500, DataverseUserClientErrorCodes.ServiceError, "SENTINEL-QUERY-4417 SENTINEL-NAME-4417");
        var failed = await host.CallToolAsync(new { recordType = "matter", field = "Assigned To", query = "SENTINEL-QUERY-4417" });
        var invalid = await host.CallToolAsync(new { recordType = "matter", field = "Title", query = "SENTINEL-QUERY-4417" });

        IsError(ok).Should().BeFalse(ok.GetRawText());
        IsError(failed).Should().BeTrue();
        IsError(invalid).Should().BeTrue();
        host.Logs.Entries.Should().NotBeEmpty();
        host.Logs.Entries.Select(e => e.Message).Should().OnlyContain(
            m => !m.Contains("SENTINEL", StringComparison.OrdinalIgnoreCase),
            "no log line of the tool carries the typed text or a candidate name or email");
        host.Logs.Entries.Should().Contain(e => e.Message.Contains(Tool) && e.Message.Contains("completed"), "the one telemetry line is written");
        failed.GetRawText().Should().NotContain("SENTINEL");
        invalid.GetRawText().Should().NotContain("SENTINEL", "the query is not echoed in an error");
    }

    // ---- startup: the tool is app-only or the app does not start (ADR-015) -----------------------------------------

    [Fact]
    public void Startup_RefusesTheLookupToolUnlessAppOnly()
    {
        var services = new ServiceCollection().BuildServiceProvider();
        var definition = typeof(SearchRecordLookupTool);

        var asBuilt = new SearchRecordLookupTool().Create(services);
        var accept = () => McpToolAuthorization.ValidateTool(asBuilt, definition);
        accept.Should().NotThrow();
        McpToolAuthorization.AppOnlyTools.Should().Contain(Tool);

        foreach (var meta in new JsonObject?[]
                 {
                     new() { ["ui"] = new JsonObject { ["visibility"] = new JsonArray("model", "app") } },
                     new() { ["ui"] = new JsonObject { ["visibility"] = new JsonArray("model") } },
                     new() { ["ui"] = new JsonObject { ["visibility"] = new JsonArray() } },
                     new() { ["ui"] = new JsonObject() },
                     null,
                 })
        {
            var tool = new SearchRecordLookupTool().Create(services);
            tool.ProtocolTool.Meta = meta;
            var refuse = () => McpToolAuthorization.ValidateTool(tool, definition);
            refuse.Should().Throw<InvalidOperationException>().WithMessage("*AppOnlyTools*", meta?.ToJsonString() ?? "null");
        }
    }
}
