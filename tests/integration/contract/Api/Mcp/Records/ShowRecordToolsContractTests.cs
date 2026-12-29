// CONTRACT — spaarke_show_record and spaarke_get_record_card on /mcp/legal-operations (spaarkeai-mcp-bff-api-r3 task 012, spec FR-07, FR-08, NFR-02,
// NFR-06, NFR-07). KEEP path: endpoint-contract. The must-not-leak and no-caller cases are in tests/integration/auth/Mcp/Records/.
//
// WHAT RUNS: the production MCP module serving the two production tools over the real caller record search and the real record-route Read decision,
// substituted only at module boundaries: see RecordToolsHost.

using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Sprk.Bff.Api.Api.Mcp;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Documents;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Records;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Models.Ai.RecordSearch;
using Sprk.Bff.Api.Services.Records;
using Xunit;
using static Sprk.Bff.Api.Tests.Api.Mcp.Records.RecordToolsTestSupport;

namespace Sprk.Bff.Api.Tests.Api.Mcp.Records;

public sealed class ShowRecordToolsContractTests
{
    private const string ShowTool = "spaarke_show_record";
    private const string CardTool = "spaarke_get_record_card";

    private static readonly Guid MatterId = Guid.Parse("a1b2c3d4-0000-4000-8000-000000000001");
    private static readonly Guid ProjectId = Guid.Parse("a1b2c3d4-0000-4000-8000-000000000002");

    private static async Task<RecordToolsHost> HostWithMatterAndProjectAsync()
    {
        var host = await RecordToolsHost.StartAsync();
        host.Grant(RecordToolsHost.Matters, MatterId);
        host.Grant(RecordToolsHost.Projects, ProjectId);
        host.User.Rows[(RecordToolsHost.Matters, MatterId)] = MatterRow();
        host.User.Rows[(RecordToolsHost.Projects, ProjectId)] = ProjectRow();
        host.RecordIndex.Returns(
            Hit(MatterId, "Acme v. Globex", "2026-0142"),
            Hit(ProjectId, "Data room clean-up", "PRJ-0007", RecordEntityType.Project));
        return host;
    }

    // ---- spaarke_show_record: resolution ----------------------------------------------------------------------------

    [Theory]
    [InlineData("a1b2c3d4-0000-4000-8000-000000000001")]
    [InlineData("2026-0142")]
    [InlineData("Acme v. Globex")]
    [InlineData("  acme   V.  GLOBEX ")]
    public async Task ShowRecord_ForAMatter_ByIdNumberOrExactTitle_ResolvesTheSameRecord_AndTheTextHasHeaderFieldsOnly(string record)
    {
        await using var host = await HostWithMatterAndProjectAsync();

        var result = await host.CallToolAsync(ShowTool, new { recordType = "matter", record });

        IsError(result).Should().BeFalse(result.GetRawText());
        Structured(result).GetProperty("recordId").GetString().Should().Be(MatterId.ToString("D"));
        Structured(result).GetProperty("recordType").GetString().Should().Be("matter");
        var text = Text(result);
        text.Should().Contain("2026-0142").And.Contain("Acme v. Globex").And.Contain("Litigation").And.Contain("Commercial");
        text.Should().NotContain("master services agreement", "the description goes to the widget only (FR-07b)").And.NotContain("Pat Doe");
    }

    [Theory]
    [InlineData("a1b2c3d4-0000-4000-8000-000000000002")]
    [InlineData("PRJ-0007")]
    [InlineData("Data room clean-up")]
    public async Task ShowRecord_ForAProject_ByIdNumberOrExactTitle_ResolvesTheSameRecord(string record)
    {
        await using var host = await HostWithMatterAndProjectAsync();

        var result = await host.CallToolAsync(ShowTool, new { recordType = "project", record });

        IsError(result).Should().BeFalse(result.GetRawText());
        Structured(result).GetProperty("recordId").GetString().Should().Be(ProjectId.ToString("D"));
        Text(result).Should().Contain("PRJ-0007").And.Contain("Data room clean-up").And.Contain("Transaction").And.Contain("Commercial");
    }

    [Fact]
    public async Task ShowRecord_WithAPartialTitle_IsNotFound_BecauseNoFuzzyMatchIsTakenAsTheRecord()
    {
        await using var host = await HostWithMatterAndProjectAsync();

        var result = await host.CallToolAsync(ShowTool, new { recordType = "matter", record = "Acme" });

        IsError(result).Should().BeTrue();
        Code(result).Should().Be("record.not_found");
        Structured(result).TryGetProperty("recordId", out _).Should().BeFalse("no card opens");
    }

    [Fact]
    public async Task ShowRecord_WhenNothingMatches_IsNotFound_WithNoCard()
    {
        await using var host = await HostWithMatterAndProjectAsync();

        var result = await host.CallToolAsync(ShowTool, new { recordType = "matter", record = "No such matter" });

        IsError(result).Should().BeTrue();
        Code(result).Should().Be("record.not_found");
        Structured(result).GetProperty("status").GetInt32().Should().Be(404);
        Structured(result).TryGetProperty("recordId", out _).Should().BeFalse();
    }

    [Fact]
    public async Task ShowRecord_WhenMoreThanOneMatches_IsAmbiguous_ListsAtMostFiveCandidatesByNumberAndTitle_AndNoCard()
    {
        await using var host = await RecordToolsHost.StartAsync();
        var hits = Enumerable.Range(1, 7).Select(i => Guid.Parse($"b1b2c3d4-0000-4000-8000-00000000000{i}")).ToArray();
        foreach (var id in hits)
        {
            host.Grant(RecordToolsHost.Matters, id);
        }

        host.RecordIndex.Returns(hits.Select((id, i) => Hit(id, "Smith estate", $"2026-02{i:00}")).ToArray());

        var result = await host.CallToolAsync(ShowTool, new { recordType = "matter", record = "Smith estate" });

        IsError(result).Should().BeTrue();
        Code(result).Should().Be("record.ambiguous");
        var candidates = Structured(result).GetProperty("partial").GetProperty("candidates").EnumerateArray().ToList();
        candidates.Should().HaveCount(5);
        candidates.Should().OnlyContain(c => c.EnumerateObject().Select(p => p.Name).OrderBy(n => n).SequenceEqual(new[] { "number", "title" }));
        Text(result).Should().Contain("2026-0200").And.Contain("Smith estate").And.NotContain("2026-0205", "only five are listed");
        Structured(result).TryGetProperty("recordId", out _).Should().BeFalse("no card opens");
    }

    // ---- GitHub #4622: a record the search index does not have yet is found by its number or title in Dataverse, as the caller --------

    [Theory]
    [InlineData("matter", "2026-0142", "a1b2c3d4-0000-4000-8000-000000000001")]
    [InlineData("matter", "  acme   V.  GLOBEX ", "a1b2c3d4-0000-4000-8000-000000000001")]
    [InlineData("project", "PRJ-0007", "a1b2c3d4-0000-4000-8000-000000000002")]
    [InlineData("project", "Data room clean-up", "a1b2c3d4-0000-4000-8000-000000000002")]
    public async Task ShowRecord_ARecordNotInTheSearchIndexYet_IsFoundByNumberOrTitle(string recordType, string record, string expected)
    {
        await using var host = await HostWithMatterAndProjectAsync();
        host.RecordIndex.Returns();

        var result = await host.CallToolAsync(ShowTool, new { recordType, record });

        IsError(result).Should().BeFalse(result.GetRawText());
        Structured(result).GetProperty("recordId").GetString().Should().Be(expected);
    }

    [Fact]
    public async Task ShowRecord_ATitleWithAQuoteAndUrlCharacters_StaysInsideTheFilterValue()
    {
        const string title = "O'Brien & Co #2 [draft] 50%_a+b ' or sprk_mattername ne 'x";
        await using var host = await HostWithMatterAndProjectAsync();
        var id = Guid.Parse("d1b2c3d4-0000-4000-8000-000000000001");
        host.Grant(RecordToolsHost.Matters, id);
        host.User.Rows[(RecordToolsHost.Matters, id)] = MatterRow(number: "2026-0400", title: title);
        host.RecordIndex.Returns();

        var result = await host.CallToolAsync(ShowTool, new { recordType = "matter", record = title });

        IsError(result).Should().BeFalse(result.GetRawText());
        Structured(result).GetProperty("recordId").GetString().Should().Be(id.ToString("D"));
        host.User.Requests[0].Should().Contain("O%27%27Brien%20%26%20Co%20%232").And.NotContain("O'Brien");
    }

    [Fact]
    public async Task ShowRecord_WhenDataverseHasTwoExactMatches_IsAmbiguous_AndOneUnansweredCheckIsNotAUniqueCard()
    {
        await using var host = await RecordToolsHost.StartAsync();
        var first = Guid.Parse("d1b2c3d4-0000-4000-8000-000000000002");
        var second = Guid.Parse("d1b2c3d4-0000-4000-8000-000000000003");
        host.User.Rows[(RecordToolsHost.Matters, first)] = MatterRow(number: "2026-0401", title: "Smith estate");
        host.User.Rows[(RecordToolsHost.Matters, second)] = MatterRow(number: "2026-0402", title: "Smith estate");
        host.Grant(RecordToolsHost.Matters, first);
        host.User.RightsCheckFaulted.Add(second);

        var oneAnswered = await host.CallToolAsync(ShowTool, new { recordType = "matter", record = "Smith estate" });
        host.Grant(RecordToolsHost.Matters, second);
        var both = await host.CallToolAsync(ShowTool, new { recordType = "matter", record = "Smith estate" });

        Code(oneAnswered).Should().Be("ACCESS_CHECK_UNAVAILABLE", "the readable match is not known to be the only one");
        Code(both).Should().Be("record.ambiguous");
        Text(both).Should().Contain("2026-0401").And.Contain("2026-0402");
        Structured(both).TryGetProperty("recordId", out _).Should().BeFalse("no card opens");
    }

    [Fact]
    public async Task ShowRecord_WhenTheOnlyDataverseMatchsRightsCheckDoesNotAnswer_IsAccessCheckUnavailable_NotNotFound()
    {
        await using var host = await RecordToolsHost.StartAsync();
        host.User.Rows[(RecordToolsHost.Matters, MatterId)] = MatterRow();
        host.User.RightsCheckFaulted.Add(MatterId);

        var result = await host.CallToolAsync(ShowTool, new { recordType = "matter", record = "2026-0142" });

        Code(result).Should().Be("ACCESS_CHECK_UNAVAILABLE", "the caller's own read returned the matter, so 'not found' would be untrue");
    }

    [Fact]
    public async Task ShowRecord_WhenTheSearchHasOneTitleMatchAndDataverseANewerOne_IsAmbiguous_NotTheOlderRecord()
    {
        await using var host = await HostWithMatterAndProjectAsync();
        var newer = Guid.Parse("d1b2c3d4-0000-4000-8000-000000000004");
        host.Grant(RecordToolsHost.Matters, newer);
        host.User.Rows[(RecordToolsHost.Matters, newer)] = MatterRow(number: "2026-0403");

        var result = await host.CallToolAsync(ShowTool, new { recordType = "matter", record = "Acme v. Globex" });

        Code(result).Should().Be("record.ambiguous");
        Text(result).Should().Contain("2026-0142").And.Contain("2026-0403");
    }

    [Fact]
    public async Task ShowRecord_WhenDataverseHasSevenExactMatches_ListsFive()
    {
        await using var host = await RecordToolsHost.StartAsync();
        foreach (var id in Enumerable.Range(1, 7).Select(i => Guid.Parse($"e1b2c3d4-0000-4000-8000-00000000000{i}")))
        {
            host.Grant(RecordToolsHost.Matters, id);
            host.User.Rows[(RecordToolsHost.Matters, id)] = MatterRow(number: "N-" + id.ToString("N")[^1], title: "Smith estate");
        }

        var result = await host.CallToolAsync(ShowTool, new { recordType = "matter", record = "Smith estate" });

        Code(result).Should().Be("record.ambiguous");
        Structured(result).GetProperty("partial").GetProperty("candidates").GetArrayLength().Should().Be(5);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task ShowRecord_WhenManyRecordsShareTheTitle_ChecksAtMostFive_AndAnUncheckedMatchIsNeverAUniqueCard(int readable)
    {
        await using var host = await RecordToolsHost.StartAsync();
        foreach (var i in Enumerable.Range(1, 7))
        {
            var id = Guid.Parse($"e1b2c3d4-0000-4000-8000-00000000000{i}");
            host.User.Rows[(RecordToolsHost.Matters, id)] = MatterRow(number: $"N-{i}", title: "NDA review");
            host.User.RightsCheckFaulted.Add(id);
            if (i <= readable)
            {
                host.Grant(RecordToolsHost.Matters, id);
            }
        }

        var result = await host.CallToolAsync(ShowTool, new { recordType = "matter", record = "NDA review" });

        Code(result).Should().Be("ACCESS_CHECK_UNAVAILABLE");
        host.Probe.Asked.Should().HaveCount(5, "a throttled check waits, so the checks attempted are bounded, not only the answers listed");
    }

    [Fact]
    public async Task ShowRecord_WhenTheChecksOutlastTheLookupBudget_IsAccessCheckUnavailable_NotACancelledCall()
    {
        await using var host = await RecordToolsHost.StartAsync();
        host.User.Rows[(RecordToolsHost.Matters, MatterId)] = MatterRow();
        host.Grant(RecordToolsHost.Matters, MatterId);
        host.Probe.Hangs = true;

        var resolution = await RecordToolSupport.ResolveAsync(
            host.DirectContext(), host.Probe, host.User, RecordFieldSets.Get("matter")!, "2026-0142", NullLogger.Instance,
            CancellationToken.None, lookupBudget: TimeSpan.FromMilliseconds(100));

        resolution.Error!.ReasonCode.Should().Be("ACCESS_CHECK_UNAVAILABLE");
        RecordToolSupport.LookupBudget.Should().BeLessThan(McpLongRunning.Budget / 2, "the search and the card read share the tool's 30 s");
    }

    [Fact]
    public async Task ShowRecord_WhenTheDataverseLookupFillsItsPageWithoutAMatch_IsAccessCheckUnavailable_NotNotFound()
    {
        await using var host = await RecordToolsHost.StartAsync();
        host.User.LookupAnswer = DataverseUserResponse.Ok(200, JsonSerializer.SerializeToElement(new
        {
            value = Enumerable.Range(0, RecordToolSupport.SearchPageSize)
                .Select(i => new { sprk_matterid = Guid.NewGuid(), sprk_matternumber = $"N-{i}", sprk_mattername = "Sm\u00edth estate" }),
        }));

        var result = await host.CallToolAsync(ShowTool, new { recordType = "matter", record = "Smith estate" });

        Code(result).Should().Be("ACCESS_CHECK_UNAVAILABLE", "rows past the page may hold the match");
    }

    [Fact]
    public async Task ShowRecord_ATitleStoredWithTwoSpaces_IsFoundAsTyped()
    {
        await using var host = await HostWithMatterAndProjectAsync();
        host.RecordIndex.Returns();
        host.User.Rows[(RecordToolsHost.Matters, MatterId)] = MatterRow(title: "Smith  estate");

        var result = await host.CallToolAsync(ShowTool, new { recordType = "matter", record = "Smith  estate" });

        IsError(result).Should().BeFalse(result.GetRawText());
    }

    [Fact]
    public async Task ShowRecord_WhenTheDataverseLookupThrowsOrHasNoCaller_SaysSo_NotNotFound()
    {
        await using var host = await HostWithMatterAndProjectAsync();
        host.RecordIndex.Returns();

        host.User.LookupThrows = new HttpRequestException("2026-0142 timed out");
        var thrown = await host.CallToolAsync(ShowTool, new { recordType = "matter", record = "2026-0142" });
        host.User.LookupThrows = null;
        host.User.LookupAnswer = DataverseUserResponse.Fail(401, DataverseUserClientErrorCodes.UserContextRequired, "no caller");
        var noCaller = await host.CallToolAsync(ShowTool, new { recordType = "matter", record = "2026-0142" });

        Code(thrown).Should().Be("record.unavailable");
        Code(noCaller).Should().Be(DocumentToolSupport.UserContextRequired.ReasonCode);
        host.Logs.Entries.Should().NotContain(l => l.Message.Contains("2026-0142", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(500, "record.unavailable")]
    [InlineData(429, "record.unavailable")]
    [InlineData(403, "record.not_found")]
    public async Task ShowRecord_WhenTheDataverseLookupFails_AFaultIsUnavailable_AndNoTableRightIsNotFound(int status, string expected)
    {
        await using var host = await HostWithMatterAndProjectAsync();
        host.RecordIndex.Returns();
        host.User.LookupAnswer = DataverseUserResponse.Fail(status, DataverseUserClientErrorCodes.ServiceError, "2026-0142 failed");

        var result = await host.CallToolAsync(ShowTool, new { recordType = "matter", record = "2026-0142" });

        Code(result).Should().Be(expected);
        host.Logs.Entries.Should().NotContain(l => l.Message.Contains("2026-0142", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ShowRecord_WhenTheSearchHasTheRecord_DataverseIsNotAskedByNumberOrTitle()
    {
        await using var host = await HostWithMatterAndProjectAsync();

        await host.CallToolAsync(ShowTool, new { recordType = "matter", record = "2026-0142" });

        host.User.Requests.Should().NotContain(r => StubUserClient.IsLookup(r));
    }

    // ---- GitHub #3701: a withheld row (its access check did not answer) is never read as "no match" or as "exactly one" ----------

    [Fact]
    public async Task ShowRecord_WhenTwoRowsMatchExactlyAndTheSecondRowsCheckIsUnanswered_IsAccessCheckUnavailable_NotAUniqueCard()
    {
        await using var host = await RecordToolsHost.StartAsync();
        var first = Guid.Parse("c1b2c3d4-0000-4000-8000-000000000001");
        var second = Guid.Parse("c1b2c3d4-0000-4000-8000-000000000002");
        host.Grant(RecordToolsHost.Matters, first);
        host.UnansweredRecords.Add(second);
        host.RecordIndex.Returns(Hit(first, "Smith estate", "2026-0300"), Hit(second, "Smith estate", "2026-0301"));

        var result = await host.CallToolAsync(ShowTool, new { recordType = "matter", record = "Smith estate" });

        IsError(result).Should().BeTrue(result.GetRawText());
        Code(result).Should().Be("ACCESS_CHECK_UNAVAILABLE");
        Structured(result).GetProperty("status").GetInt32().Should().Be(503);
        Structured(result).TryGetProperty("recordId", out _).Should().BeFalse("the one readable match is not taken as THE record");
        result.GetRawText().Should().NotContain(first.ToString("D"));
    }

    [Fact]
    public async Task ShowRecord_WhenTheOnlyExactMatchIsWithheldAndOtherRowsAreReadable_IsAccessCheckUnavailable_NotNotFound()
    {
        await using var host = await RecordToolsHost.StartAsync();
        var wanted = Guid.Parse("c1b2c3d4-0000-4000-8000-000000000003");
        var other = Guid.Parse("c1b2c3d4-0000-4000-8000-000000000004");
        host.Grant(RecordToolsHost.Matters, other);
        host.UnansweredRecords.Add(wanted);
        host.RecordIndex.Returns(Hit(other, "Smith estate (archive)", "2026-0302"), Hit(wanted, "Smith estate", "2026-0303"));

        var result = await host.CallToolAsync(ShowTool, new { recordType = "matter", record = "Smith estate" });

        IsError(result).Should().BeTrue(result.GetRawText());
        Code(result).Should().Be("ACCESS_CHECK_UNAVAILABLE");
        Code(result).Should().NotBe("record.not_found", "a withheld row may be the match");
    }

    [Fact]
    public async Task ShowRecord_WhenTwoReadableRowsMatchExactlyAndAThirdIsWithheld_IsStillAmbiguous()
    {
        await using var host = await RecordToolsHost.StartAsync();
        var a = Guid.Parse("c1b2c3d4-0000-4000-8000-000000000005");
        var b = Guid.Parse("c1b2c3d4-0000-4000-8000-000000000006");
        var withheld = Guid.Parse("c1b2c3d4-0000-4000-8000-000000000007");
        host.Grant(RecordToolsHost.Matters, a);
        host.Grant(RecordToolsHost.Matters, b);
        host.UnansweredRecords.Add(withheld);
        host.RecordIndex.Returns(Hit(a, "Smith estate", "2026-0304"), Hit(b, "Smith estate", "2026-0305"), Hit(withheld, "Smith estate", "2026-0306"));

        var result = await host.CallToolAsync(ShowTool, new { recordType = "matter", record = "Smith estate" });

        IsError(result).Should().BeTrue();
        Code(result).Should().Be("record.ambiguous");
        Structured(result).GetProperty("partial").GetProperty("candidates").GetArrayLength().Should().Be(2);
    }

    [Fact]
    public async Task ShowRecord_TheNumberOrTitleSearch_AsksForKeywordRanking_SoAnExactMatchIsNotRankedOutOfThePage()
    {
        await using var host = await HostWithMatterAndProjectAsync();

        await host.CallToolAsync(ShowTool, new { recordType = "matter", record = "2026-0142" });

        host.RecordIndex.Requests.Should().ContainSingle().Which.Options!.PreferKeywordRanking.Should().BeTrue();
    }

    [Fact]
    public async Task ShowRecord_ADescriptorOfARecordTypeThatIsNeitherMatterNorProject_IsAnInvalidArgument()
    {
        await using var host = await HostWithMatterAndProjectAsync();

        var result = await host.CallToolAsync(ShowTool, new { recordType = "invoice", record = "x" });

        IsError(result).Should().BeTrue();
        Code(result).Should().Be("mcp.invalid_argument");
    }

    // ---- spaarke_get_record_card ------------------------------------------------------------------------------------

    [Fact]
    public async Task GetRecordCard_ForAMatter_ReturnsExactlyTheFieldSet_TheRowVersion_AndAConsoleLinkWithABareLowercaseId()
    {
        await using var host = await HostWithMatterAndProjectAsync();

        var result = await host.CallToolAsync(CardTool, new { recordType = "matter", recordId = MatterId.ToString("D").ToUpperInvariant() });

        IsError(result).Should().BeFalse(result.GetRawText());
        var card = Structured(result);
        card.GetProperty("recordId").GetString().Should().Be(MatterId.ToString("D"), "ADR-044: a bare lowercase GUID");
        card.GetProperty("rowVersion").GetString().Should().Be("4711");
        card.GetProperty("consoleLink").GetString().Should()
            .Be($"{RecordToolsHost.EnvironmentUrl}/main.aspx?pagetype=entityrecord&etn=sprk_matter&id={MatterId:D}");
        var fields = card.GetProperty("fields").EnumerateArray().ToList();
        fields.Select(f => f.GetProperty("key").GetString()).Should().Equal(
            RecordFieldSets.Get("matter")!.Fields.Select(f => f.Key), "exactly the field set, in its order");
        Field(fields, "number").GetProperty("value").GetString().Should().Be("2026-0142");
        Field(fields, "number").GetProperty("editable").GetBoolean().Should().BeFalse();
        Field(fields, "title").GetProperty("value").GetString().Should().Be("Acme v. Globex");
        Field(fields, "type").GetProperty("value").GetString().Should().Be("Litigation");
        Field(fields, "type").GetProperty("id").GetString().Should().Be("11111111-1111-4111-8111-111111111111", "a lookup's id is a lowercase GUID");
        Field(fields, "assignedTo").GetProperty("value").GetString().Should().Be("Pat Doe");
        host.User.Requests.Should().OnlyContain(r => !r.Contains("sprk_assignedtoexternal") && !r.Contains("sprk_assignedattorney"),
            "no column outside the field set is read");
    }

    [Fact]
    public async Task GetRecordCard_ForAProject_ReturnsTheProjectFieldSet()
    {
        await using var host = await HostWithMatterAndProjectAsync();
        // The project's Assigned To is blank; the catalog says the column is not secured, so it is kept as a blank field (not hidden).
        host.User.Catalog["sprk_project"] = [("sprk_assignedtointernal", false)];

        var result = await host.CallToolAsync(CardTool, new { recordType = "project", recordId = ProjectId.ToString("D") });

        IsError(result).Should().BeFalse(result.GetRawText());
        Structured(result).GetProperty("rowVersion").GetString().Should().Be("900");
        Structured(result).GetProperty("fields").EnumerateArray().Select(f => f.GetProperty("key").GetString())
            .Should().Equal(RecordFieldSets.Get("project")!.Fields.Select(f => f.Key));
    }

    [Fact]
    public async Task GetRecordCard_WithAMaximumLengthDescription_StaysUnder64KiB_AndFlagsTheCutValue()
    {
        await using var host = await HostWithMatterAndProjectAsync();
        // Non-ASCII text is the worst case: the wire writes each character as six bytes.
        host.User.Rows[(RecordToolsHost.Matters, MatterId)] = MatterRow(description: new string('é', 1_048_576 / 8));

        var result = await host.CallToolAsync(CardTool, new { recordType = "matter", recordId = MatterId.ToString("D") });

        IsError(result).Should().BeFalse();
        System.Text.Encoding.UTF8.GetByteCount(result.GetRawText()).Should().BeLessThan(64 * 1024);
        var description = Field(Structured(result).GetProperty("fields").EnumerateArray().ToList(), "description");
        description.GetProperty("truncated").GetBoolean().Should().BeTrue();
    }

    // ---- listing, descriptors, the kill switch ----------------------------------------------------------------------

    [Fact]
    public async Task ToolsList_ListsTheShowToolWithTheCardResource_AndTheCardToolAsAppOnly_BothReadOnly_WithinTheDescriptionLimit()
    {
        await using var host = await HostWithMatterAndProjectAsync();

        var list = await host.RpcAsync("tools/list", new { });

        var tools = list.GetProperty("tools").EnumerateArray().ToDictionary(t => t.GetProperty("name").GetString()!);
        var show = tools[ShowTool];
        show.GetProperty("_meta").GetProperty("ui").GetProperty("resourceUri").GetString().Should().Be("ui://spaarke/record-card.html");
        show.GetProperty("_meta").GetProperty("ui").GetProperty("visibility").EnumerateArray().Select(v => v.GetString())
            .Should().BeEquivalentTo("model", "app");
        var card = tools[CardTool];
        card.GetProperty("_meta").GetProperty("ui").GetProperty("visibility").EnumerateArray().Select(v => v.GetString())
            .Should().Equal("app");
        foreach (var tool in new[] { show, card })
        {
            tool.GetProperty("title").GetString().Should().NotBeNullOrWhiteSpace();
            tool.GetProperty("description").GetString()!.Length.Should().BeLessThanOrEqualTo(1024);
            var hints = tool.GetProperty("annotations");
            hints.GetProperty("readOnlyHint").GetBoolean().Should().BeTrue();
            hints.GetProperty("destructiveHint").GetBoolean().Should().BeFalse();
            hints.GetProperty("idempotentHint").GetBoolean().Should().BeTrue();
        }

        show.GetProperty("description").GetString().Should().Contain("spaarke_get_matter_summary").And.Contain("spaarke_find_records");
    }

    [Fact]
    public async Task ResourcesList_ServesTheRecordCardResource_WithAnEmptyCsp()
    {
        await using var host = await HostWithMatterAndProjectAsync();

        var list = await host.RpcAsync("resources/list", new { });

        var widget = list.GetProperty("resources").EnumerateArray().Single(r => r.GetProperty("uri").GetString() == RecordCardWidgetResource.Uri);
        widget.GetProperty("mimeType").GetString().Should().Be("text/html;profile=mcp-app");
        widget.GetProperty("_meta").GetProperty("ui").GetProperty("csp").EnumerateObject().Should().BeEmpty();
    }

    [Fact]
    public async Task WhenMcpIsDisabled_TheRouteAnswers503_AndNeitherToolIsListedOrRun()
    {
        await using var host = await RecordToolsHost.StartAsync(mcpEnabled: false);

        foreach (var (method, parameters) in new (string, object)[]
        {
            ("tools/list", new { }),
            ("tools/call", new { name = ShowTool, arguments = new { recordType = "matter", record = "x" } }),
            ("tools/call", new { name = CardTool, arguments = new { recordType = "matter", recordId = MatterId } }),
        })
        {
            using var response = await host.PostRpcRawAsync(method, parameters);
            ((int)response.StatusCode).Should().Be(503, $"{method} with Mcp:Enabled=false");
        }

        host.User.Requests.Should().BeEmpty("nothing ran");
    }

    private static JsonElement Field(List<JsonElement> fields, string key) => fields.Single(f => f.GetProperty("key").GetString() == key);
}
