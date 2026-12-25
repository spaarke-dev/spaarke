// AUTH — what spaarke_show_record and spaarke_get_record_card must never show, and what they do with no caller (spaarkeai-mcp-bff-api-r3 task 012, spec
// FR-07, FR-08, NFR-05, NFR-07, ADR-028 A10, ADR-015). KEEP path: auth.
//
// WHAT RUNS: the production MCP module serving the two production tools over the real caller record search and the real record-route Read decision,
// substituted only at module boundaries: see tests/integration/contract/Api/Mcp/Records/RecordToolsHost.cs. The shape cases are in
// tests/integration/contract/Api/Mcp/Records/ShowRecordToolsContractTests.cs.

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
public sealed class ShowRecordToolsMustNotLeakTests
{
    private const string ShowTool = "spaarke_show_record";
    private const string CardTool = "spaarke_get_record_card";

    private static readonly Guid Readable = Guid.Parse("a1b2c3d4-0000-4000-8000-000000000011");
    private static readonly Guid Unreadable = Guid.Parse("a1b2c3d4-0000-4000-8000-000000000012");
    private static readonly Guid Missing = Guid.Parse("a1b2c3d4-0000-4000-8000-000000000013");

    // ---- a record the caller cannot read is the same not-found as a missing one -------------------------------------

    [Fact]
    public async Task BothTools_ARecordTheCallerCannotRead_IsTheSameNotFoundAsAMissingOne_AndItsTitleNeverAppears()
    {
        await using var host = await RecordToolsHost.StartAsync();
        host.Grant(RecordToolsHost.Matters, Readable);
        // Another business unit's matter: it exists and is in the index, the caller holds no right on it.
        host.User.Rows[(RecordToolsHost.Matters, Unreadable)] = MatterRow(number: "SECRET-NUMBER", title: "SECRET-TITLE");
        host.RecordIndex.Returns(Hit(Unreadable, "SECRET-TITLE", "SECRET-NUMBER"));

        foreach (var (tool, unreadableArgs, missingArgs) in new[]
        {
            (ShowTool, (object)new { recordType = "matter", record = Unreadable.ToString("D") }, (object)new { recordType = "matter", record = Missing.ToString("D") }),
            (CardTool, new { recordType = "matter", recordId = Unreadable.ToString("D") }, new { recordType = "matter", recordId = Missing.ToString("D") }),
        })
        {
            var denied = await host.CallToolAsync(tool, unreadableArgs);
            var absent = await host.CallToolAsync(tool, missingArgs);

            IsError(denied).Should().BeTrue(denied.GetRawText());
            Code(denied).Should().Be("record.not_found");
            Normalised(denied).Should().Be(Normalised(absent), $"{tool}: nothing tells an unreadable record from one that does not exist");
            denied.GetRawText().Should().NotContain("SECRET").And.NotContain(Unreadable.ToString("D"));
        }

        host.User.Requests.Should().BeEmpty("a record the caller may not read is never read");
    }

    [Theory]
    [InlineData("SECRET-TITLE")]
    [InlineData("SECRET-NUMBER")]
    public async Task ShowRecord_ByTitleOrNumber_OfARecordTheCallerCannotRead_IsNotFound_AndTheRecordIsNeverOpened(string record)
    {
        await using var host = await RecordToolsHost.StartAsync();
        // The index returns another tenant's / business unit's record; the search's own row check (as the caller) removes it.
        host.User.Rows[(RecordToolsHost.Matters, Unreadable)] = MatterRow(number: "SECRET-NUMBER", title: "SECRET-TITLE");
        host.RecordIndex.Returns(Hit(Unreadable, "SECRET-TITLE", "SECRET-NUMBER"));

        var result = await host.CallToolAsync(ShowTool, new { recordType = "matter", record });

        IsError(result).Should().BeTrue(result.GetRawText());
        Code(result).Should().Be("record.not_found");
        result.GetRawText().Should().NotContain("SECRET-TITLE", "the title of a record the caller cannot read never appears; the query itself is not echoed either")
            .And.NotContain(Unreadable.ToString("D"));
        host.User.Requests.Should().ContainSingle("only the lookup as the caller").Which.Should().Match(r => StubUserClient.IsLookup(r));
        host.Logs.Entries.Should().NotContain(l => l.Message.Contains(record, StringComparison.Ordinal), "a log line carries no number and no title");

        // The same answer, byte for byte, as a number or title no record has.
        var absent = await host.CallToolAsync(ShowTool, new { recordType = "matter", record = "NO-SUCH-RECORD" });
        Normalised(result).Should().Be(Normalised(absent));
    }

    [Fact]
    public async Task GetRecordCard_ForARecordTheCallerCanReadAsAnotherType_IsNotFound()
    {
        await using var host = await RecordToolsHost.StartAsync();
        host.Grant(RecordToolsHost.Matters, Readable);
        host.User.Rows[(RecordToolsHost.Matters, Readable)] = MatterRow();

        var result = await host.CallToolAsync(CardTool, new { recordType = "project", recordId = Readable.ToString("D") });

        IsError(result).Should().BeTrue();
        Code(result).Should().Be("record.not_found", "the id is asked of the project table: a matter's id is no project");
    }

    // ---- field-level security: omitted, never empty ----------------------------------------------------------------

    [Fact]
    public async Task GetRecordCard_AFieldTheCallerCannotRead_IsOmitted_NotReturnedEmpty()
    {
        await using var host = await RecordToolsHost.StartAsync();
        host.Grant(RecordToolsHost.Matters, Readable);
        var row = MatterRow(description: "SECRET-DESCRIPTION");
        // What Dataverse answers a caller without field security on the column: null for the secured Description, no property at all for Assigned To.
        row["sprk_matterdescription"] = null;
        row.Remove("_sprk_assignedtointernal_value");
        row.Remove("_sprk_assignedtointernal_value@OData.Community.Display.V1.FormattedValue");
        host.User.Rows[(RecordToolsHost.Matters, Readable)] = row;
        host.User.Catalog["sprk_matter"] = [("sprk_matterdescription", true), ("sprk_mattername", false), ("sprk_practicearea", false)];

        var result = await host.CallToolAsync(CardTool, new { recordType = "matter", recordId = Readable.ToString("D") });

        IsError(result).Should().BeFalse(result.GetRawText());
        var keys = Structured(result).GetProperty("fields").EnumerateArray().Select(f => f.GetProperty("key").GetString()).ToList();
        keys.Should().NotContain("description", "a secured column that reads as null may be hidden, not blank: omitted").And.NotContain("assignedTo");
        keys.Should().Contain(["number", "title", "type", "practiceArea"]);
        result.GetRawText().Should().NotContain("SECRET-DESCRIPTION");
    }

    [Fact]
    public async Task GetRecordCard_ANullFieldOfAnUnsecuredColumn_IsKeptAsEmpty_SoBlankIsNotConfusedWithHidden()
    {
        await using var host = await RecordToolsHost.StartAsync();
        host.Grant(RecordToolsHost.Matters, Readable);
        host.User.Rows[(RecordToolsHost.Matters, Readable)] = MatterRow(description: null);
        host.User.Catalog["sprk_matter"] = [("sprk_matterdescription", false)];

        var result = await host.CallToolAsync(CardTool, new { recordType = "matter", recordId = Readable.ToString("D") });

        var description = Structured(result).GetProperty("fields").EnumerateArray().Single(f => f.GetProperty("key").GetString() == "description");
        description.TryGetProperty("value", out _).Should().BeFalse("explicitly unsecured and blank: present, with no value");
    }

    [Fact]
    public async Task GetRecordCard_WhenTheFieldSecurityCatalogCannotBeRead_EveryNullFieldIsOmitted_FailingClosed()
    {
        await using var host = await RecordToolsHost.StartAsync();
        host.Grant(RecordToolsHost.Matters, Readable);
        host.User.Rows[(RecordToolsHost.Matters, Readable)] = MatterRow(description: null);
        // No catalog entry: the stub answers a 500 for the metadata read.

        var result = await host.CallToolAsync(CardTool, new { recordType = "matter", recordId = Readable.ToString("D") });

        IsError(result).Should().BeFalse(result.GetRawText());
        Structured(result).GetProperty("fields").EnumerateArray().Select(f => f.GetProperty("key").GetString())
            .Should().NotContain("description");
    }

    // ---- no caller: nothing is read --------------------------------------------------------------------------------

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
    public async Task BothTools_WithNoSignedInCaller_AreUserContextRequired_AndReadNothingAndAskNoRightsQuestion(NoCaller @case)
    {
        await using var host = await RecordToolsHost.StartAsync();
        host.Grant(RecordToolsHost.Matters, Readable);
        host.User.Rows[(RecordToolsHost.Matters, Readable)] = MatterRow();
        host.RecordIndex.Returns(Hit(Readable, "Acme v. Globex", "2026-0142"));
        var http = @case == NoCaller.NullContext ? null : host.DirectContext(authenticated: false);

        var show = JsonOf(await ShowRecordTool.RunAsync(
            Args(new { recordType = "matter", record = "Acme v. Globex" }), http, host.Probe, host.User, NullLogger.Instance, default));
        var card = JsonOf(await GetRecordCardTool.RunAsync(
            Args(new { recordType = "matter", recordId = Readable.ToString("D") }), http, host.Probe, host.User, RecordToolsHost.EnvironmentUrl, NullLogger.Instance, default));

        foreach (var result in new[] { show, card })
        {
            IsError(result).Should().BeTrue(result.GetRawText());
            Code(result).Should().Be(DataverseUserClientErrorCodes.UserContextRequired);
            result.GetProperty("structuredContent").GetProperty("status").GetInt32().Should().Be(401);
        }

        host.User.Requests.Should().BeEmpty("no read without a signed-in caller, and no app-only fallback");
        host.Probe.Asked.Should().BeEmpty("no rights question without a signed-in caller");
        host.RecordIndex.Requests.Should().BeEmpty();
    }

    // ---- the model-visible text and the logs carry no value (NFR-05, ADR-015) --------------------------------------

    [Fact]
    public async Task BothTools_ASentinelInDescriptionAndAssignedTo_IsInNeitherTheShowTextNorAnyLogLine_AndTheShowReadNeverSelectsThem()
    {
        await using var host = await RecordToolsHost.StartAsync();
        host.Grant(RecordToolsHost.Matters, Readable);
        host.User.Rows[(RecordToolsHost.Matters, Readable)] = MatterRow(description: "SENTINEL-DESCRIPTION-7731", assignee: "SENTINEL-ASSIGNEE-7731");
        host.RecordIndex.Returns(Hit(Readable, "Acme v. Globex", "2026-0142"));

        var show = await host.CallToolAsync(ShowTool, new { recordType = "matter", record = "2026-0142" });
        var showRequests = host.User.Requests.ToList();
        var card = await host.CallToolAsync(CardTool, new { recordType = "matter", recordId = Readable.ToString("D") });

        IsError(show).Should().BeFalse(show.GetRawText());
        show.GetRawText().Should().NotContain("SENTINEL");
        showRequests.Should().OnlyContain(r => !r.Contains("sprk_matterdescription") && !r.Contains("sprk_assignedtointernal"),
            "the model-visible tool never selects the columns it must not show");
        card.GetRawText().Should().Contain("SENTINEL-DESCRIPTION-7731", "the app-only tool returns them to the widget");
        host.Logs.Entries.Select(e => e.Message).Should().OnlyContain(m => !m.Contains("SENTINEL") && !m.Contains("Acme v. Globex"),
            "no log line of either tool carries a value or the record's title");
        host.Logs.Entries.Should().Contain(e => e.Message.Contains(ShowTool) && e.Message.Contains("completed"), "the one telemetry line is written");
    }

    // ---- startup: the card tool is app-only or the app does not start (ADR-015) -----------------------------------

    [Fact]
    public void Startup_RefusesTheCardToolUnlessAppOnly_AndLeavesTheShowToolAlone()
    {
        var services = new ServiceCollection().BuildServiceProvider();
        var definition = typeof(GetRecordCardTool);

        var asBuilt = new GetRecordCardTool().Create(services);
        var accept = () => McpToolAuthorization.ValidateTool(asBuilt, definition);
        accept.Should().NotThrow();
        McpToolAuthorization.AppOnlyTools.Should().Contain(CardTool);

        foreach (var meta in new JsonObject?[]
                 {
                     new() { ["ui"] = new JsonObject { ["visibility"] = new JsonArray("model", "app") } },
                     new() { ["ui"] = new JsonObject { ["visibility"] = new JsonArray("model") } },
                     new() { ["ui"] = new JsonObject { ["visibility"] = new JsonArray() } },
                     new() { ["ui"] = new JsonObject() },
                     null,
                 })
        {
            var tool = new GetRecordCardTool().Create(services);
            tool.ProtocolTool.Meta = meta;
            var refuse = () => McpToolAuthorization.ValidateTool(tool, definition);
            refuse.Should().Throw<InvalidOperationException>().WithMessage("*AppOnlyTools*", meta?.ToJsonString() ?? "null");
        }

        // Must not fire: the show tool is model-visible and is not listed.
        McpToolAuthorization.AppOnlyTools.Should().NotContain(ShowTool);
        var show = new ShowRecordTool().Create(services);
        var showAccept = () => McpToolAuthorization.ValidateTool(show, typeof(ShowRecordTool));
        showAccept.Should().NotThrow();
    }
}
