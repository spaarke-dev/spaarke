// CONTRACT — spaarke_search_record_lookup on /mcp/legal-operations (spaarkeai-mcp-bff-api-r3 task 025, spec FR-05, NFR-02, NFR-06).
// KEEP path: endpoint-contract. The caller-path cases (no caller, unreadable and inactive rows, logs) are in
// tests/integration/auth/Mcp/Records/SearchRecordLookupMustNotLeakTests.cs.
//
// WHAT RUNS: the production MCP module serving the production tool, substituted only at the caller's own Dataverse read (RecordLookupHost).
//
// TEST SCOPE: the stated contract (the six lookups, the cap, the 64 KiB bound, app-only listing, the closed field set, escaping, the
// kill switch) plus the edge cases the task's acceptance criteria name. Three extra cases carry a one-line reason each: the lowercase-id
// case (ADR-044 says candidate ids are bare lowercase GUIDs), the Dataverse-failure cases (a refused or malformed read is an error, never a
// partial list) and the field-set coverage case (a lookup added to RecordFieldSets without a target here must fail a test, not production).

using System.Text;
using System.Text.Json;
using FluentAssertions;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Records;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Records;
using Xunit;
using static Sprk.Bff.Api.Tests.Api.Mcp.Records.RecordToolsTestSupport;

namespace Sprk.Bff.Api.Tests.Api.Mcp.Records;

public sealed class SearchRecordLookupToolTests
{
    private static Dictionary<string, object?> Row(string idColumn, Guid id, string nameColumn, string name, int state = 0, string? email = null)
    {
        var row = new Dictionary<string, object?> { [idColumn] = id.ToString("D").ToUpperInvariant(), [nameColumn] = name, ["statecode"] = state };
        if (email is not null)
        {
            row["emailaddress1"] = email;
        }

        return row;
    }

    /// <summary>The six lookups the task names: record type, the label the widget sends, entity set, id column, name column.</summary>
    public static IEnumerable<object[]> Lookups =>
    [
        ["matter", "Matter Type", "sprk_mattertype_refs", "sprk_mattertype_refid", "sprk_mattertypename"],
        ["matter", "Practice Area", "sprk_practicearea_refs", "sprk_practicearea_refid", "sprk_practiceareaname"],
        ["matter", "Assigned To", "contacts", "contactid", "fullname"],
        ["project", "Project Type", "sprk_projecttype_refs", "sprk_projecttype_refid", "sprk_name"],
        ["project", "Practice Area", "sprk_practicearea_refs", "sprk_practicearea_refid", "sprk_practiceareaname"],
        ["project", "Assigned To", "contacts", "contactid", "fullname"],
    ];

    [Theory]
    [MemberData(nameof(Lookups))]
    public async Task SearchRecordLookup_ForEachLookupField_ReadsOnlyTheNamedTableAndColumns_AndReturnsTheMatchingActiveRows(
        string recordType, string field, string entitySet, string idColumn, string nameColumn)
    {
        await using var host = await RecordLookupHost.StartAsync();
        var hit = Guid.Parse("a1b2c3d4-0000-4000-8000-000000000001");
        host.User.Tables[entitySet] =
        [
            Row(idColumn, hit, nameColumn, "Alpha Wolf", email: "alpha@example.com"),
            Row(idColumn, Guid.Parse("a1b2c3d4-0000-4000-8000-000000000002"), nameColumn, "Beta Bear", email: "beta@example.com"),
        ];

        var result = await host.CallToolAsync(new { recordType, field, query = "alpha" });

        IsError(result).Should().BeFalse(result.GetRawText());
        var candidates = Structured(result).GetProperty("candidates").EnumerateArray().ToList();
        candidates.Should().ContainSingle();
        candidates[0].GetProperty("id").GetString().Should().Be(hit.ToString("D"));
        candidates[0].GetProperty("name").GetString().Should().Be("Alpha Wolf");
        var isContact = entitySet == "contacts";
        var email = candidates[0].TryGetProperty("email", out var emailValue) && emailValue.ValueKind == JsonValueKind.String ? emailValue.GetString() : null;
        email.Should().Be(isContact ? "alpha@example.com" : null, "only a contact carries an email");

        var path = host.User.Requests.Should().ContainSingle().Subject;
        var decoded = Uri.UnescapeDataString(path);
        decoded.Should().StartWith($"{entitySet}?$select={idColumn},{nameColumn}" + (isContact ? ",emailaddress1" : string.Empty) + "&");
        var searched = isContact
            ? "contains(fullname,'alpha') or contains(emailaddress1,'alpha')"
            : $"contains({nameColumn},'alpha')";
        decoded.Should().Contain($"$filter=statecode eq 0 and ({searched})")
            .And.Contain($"$orderby={nameColumn} asc").And.EndWith("$top=26", "one row past the cap of 25 is asked for, to tell a cut list");

        // The body names the table's own columns, so the widget adapter holds no second copy of the target map.
        var body = Structured(result);
        body.GetProperty("idColumn").GetString().Should().Be(idColumn);
        body.GetProperty("nameColumn").GetString().Should().Be(nameColumn);
    }

    [Theory]
    [InlineData("type")]
    [InlineData("practiceArea")]
    [InlineData("assignedTo")]
    [InlineData("  ASSIGNEE ")]
    [InlineData("practice   area")]
    public async Task SearchRecordLookup_AcceptsTheFieldKeyOrASynonym_CaseAndSpacingIgnored(string field)
    {
        await using var host = await RecordLookupHost.StartAsync();
        host.User.Tables["sprk_mattertype_refs"] = [];
        host.User.Tables["sprk_practicearea_refs"] = [];
        host.User.Tables["contacts"] = [];

        var result = await host.CallToolAsync(new { recordType = "matter", field, query = "ab" });

        IsError(result).Should().BeFalse(result.GetRawText());
        host.User.Requests.Should().ContainSingle();
    }

    [Fact]
    public async Task SearchRecordLookup_WithAnEmptyQuery_ListsAReferenceTableFirstRows_AndAContactSearchBelowTwoCharactersReadsNothing()
    {
        await using var host = await RecordLookupHost.StartAsync();
        host.User.Tables["sprk_mattertype_refs"] =
        [
            Row("sprk_mattertype_refid", Guid.NewGuid(), "sprk_mattertypename", "Litigation"),
            Row("sprk_mattertype_refid", Guid.NewGuid(), "sprk_mattertypename", "Transaction"),
        ];
        host.User.Tables["contacts"] = [Row("contactid", Guid.NewGuid(), "fullname", "Pat Doe")];

        var types = await host.CallToolAsync(new { recordType = "matter", field = "Matter Type", query = "" });
        var contactsBefore = host.User.Requests.Count;
        var tooShort = await host.CallToolAsync(new { recordType = "matter", field = "Assigned To", query = "p" });

        Structured(types).GetProperty("candidates").GetArrayLength().Should().Be(2);
        Uri.UnescapeDataString(host.User.Requests[0]).Should().Contain("$filter=statecode eq 0&", "an empty query adds no contains() term");
        IsError(tooShort).Should().BeFalse();
        Structured(tooShort).GetProperty("candidates").GetArrayLength().Should().Be(0);
        host.User.Requests.Count.Should().Be(contactsBefore, "a one-character contact search reads nothing");
    }

    [Fact]
    public async Task SearchRecordLookup_ForAContactQueryUnderTwoCharacters_SaysTooShort_AndOtherSearchesDoNot()
    {
        await using var host = await RecordLookupHost.StartAsync();
        host.User.Tables["contacts"] = [Row("contactid", Guid.NewGuid(), "fullname", "Pat Doe")];
        host.User.Tables["sprk_practicearea_refs"] = [];

        var oneChar = Structured(await host.CallToolAsync(new { recordType = "matter", field = "Assigned To", query = "p" }));
        host.User.Requests.Should().BeEmpty("a too-short contact search reads nothing");
        var twoChars = Structured(await host.CallToolAsync(new { recordType = "matter", field = "Assigned To", query = "pa" }));
        var reference = Structured(await host.CallToolAsync(new { recordType = "matter", field = "Practice Area", query = "" }));

        oneChar.GetProperty("tooShort").GetBoolean().Should().BeTrue();
        oneChar.GetProperty("minQueryLength").GetInt32().Should().Be(2);
        oneChar.GetProperty("candidates").GetArrayLength().Should().Be(0);
        twoChars.GetProperty("tooShort").GetBoolean().Should().BeFalse();
        twoChars.GetProperty("candidates").GetArrayLength().Should().Be(1);
        reference.GetProperty("tooShort").GetBoolean().Should().BeFalse("a reference list needs no typing");
        reference.GetProperty("minQueryLength").GetInt32().Should().Be(0);
    }

    [Theory]
    [InlineData(25, false)]
    [InlineData(26, true)]
    [InlineData(40, true)]
    public async Task SearchRecordLookup_WhenDataverseHasMoreRowsThanTheCap_FlagsTruncated_ElseNot(int rowCount, bool truncated)
    {
        await using var host = await RecordLookupHost.StartAsync();
        host.User.Tables["sprk_practicearea_refs"] = Enumerable.Range(1, rowCount)
            .Select(i => Row("sprk_practicearea_refid", Guid.Parse($"d1b2c3d4-0000-4000-8000-0000000000{i:00}"), "sprk_practiceareaname", $"Area {i:00}"))
            .ToList();

        var body = Structured(await host.CallToolAsync(new { recordType = "matter", field = "Practice Area", query = "" }));

        Uri.UnescapeDataString(host.User.Requests.Should().ContainSingle().Subject).Should().EndWith("$top=26");
        body.GetProperty("candidates").GetArrayLength().Should().Be(Math.Min(rowCount, 25));
        body.GetProperty("truncated").GetBoolean().Should().Be(truncated);
    }

    [Fact]
    public async Task SearchRecordLookup_ForAssignedTo_MatchesTheEmailToo_UsingOnlyTheColumnsTheFieldSetNames()
    {
        await using var host = await RecordLookupHost.StartAsync();
        var byEmail = Guid.Parse("e1b2c3d4-0000-4000-8000-000000000001");
        host.User.Tables["contacts"] =
        [
            Row("contactid", byEmail, "fullname", "Pat Doe", email: "pat.doe@acme-law.example"),
            Row("contactid", Guid.Parse("e1b2c3d4-0000-4000-8000-000000000002"), "fullname", "Lee Roe", email: "lee@other.example"),
        ];

        var result = await host.CallToolAsync(new { recordType = "matter", field = "Assigned To", query = "acme-law" });

        Structured(result).GetProperty("candidates").EnumerateArray().Select(c => c.GetProperty("id").GetString())
            .Should().Equal(byEmail.ToString("D"));
        var assignedTo = RecordFieldSets.Get("matter")!.Fields.Single(f => f.Key == "assignedTo").Lookup!;
        assignedTo.SearchColumns.Should().Contain("emailaddress1");
        var filter = Uri.UnescapeDataString(host.User.Requests.Should().ContainSingle().Subject);
        System.Text.RegularExpressions.Regex.Matches(filter, @"contains\((\w+),'acme-law'\)").Select(m => m.Groups[1].Value)
            .Should().BeEquivalentTo(assignedTo.SearchColumns, "the query is matched against exactly the columns RecordFieldSets names, email included");
    }

    [Fact]
    public async Task SearchRecordLookup_WhenDataverseReturnsMoreThanTheCap_ReturnsAtMost25_AndTheIdsAreBareLowercaseGuids()
    {
        await using var host = await RecordLookupHost.StartAsync();
        var rows = Enumerable.Range(1, 40)
            .Select(i => (object)new { sprk_practicearea_refid = Guid.Parse($"B1B2C3D4-0000-4000-8000-0000000000{i:00}").ToString("D").ToUpperInvariant(), sprk_practiceareaname = $"Area {i:00}" })
            .ToArray();
        host.User.Override = () => DataverseUserResponse.Ok(200, JsonSerializer.SerializeToElement(new { value = rows }));

        var result = await host.CallToolAsync(new { recordType = "matter", field = "Practice Area", query = "" });

        var ids = Structured(result).GetProperty("candidates").EnumerateArray().Select(c => c.GetProperty("id").GetString()!).ToList();
        ids.Should().HaveCount(25);
        ids.Should().OnlyContain(id => id == id.ToLowerInvariant() && !id.Contains('{') && Guid.Parse(id) != Guid.Empty);
    }

    [Fact]
    public async Task SearchRecordLookup_AtTheCapWithMaximumLengthNonAsciiNamesAndEmails_StaysUnder64KiB()
    {
        await using var host = await RecordLookupHost.StartAsync();
        var longName = new string('ā', 4_000);
        var longEmail = new string('é', 4_000) + "@example.com";
        host.User.Tables["contacts"] = Enumerable.Range(1, 40)
            .Select(i => Row("contactid", Guid.Parse($"c1b2c3d4-0000-4000-8000-0000000000{i:00}"), "fullname", longName, email: longEmail))
            .ToList();

        var result = await host.CallToolAsync(new { recordType = "matter", field = "Assigned To", query = "\u0101\u0101" });

        IsError(result).Should().BeFalse(result.GetRawText());
        Structured(result).GetProperty("candidates").GetArrayLength().Should().Be(25);
        Encoding.UTF8.GetByteCount(result.GetRawText()).Should().BeLessThan(64 * 1024);
    }

    // ---- the closed field set: no query for anything that is not a lookup ------------------------------------------

    [Theory]
    [InlineData("matter", "Title")]
    [InlineData("matter", "Description")]
    [InlineData("matter", "Number")]
    [InlineData("project", "title")]
    [InlineData("matter", "Assigned Attorney")]
    [InlineData("matter", "law firm")]
    [InlineData("project", "Assigned To External")]
    [InlineData("matter", "something else")]
    [InlineData("matter", "Project Type")]
    [InlineData("contract", "Practice Area")]
    [InlineData("", "Practice Area")]
    [InlineData("matter", "")]
    public async Task SearchRecordLookup_ForAFieldThatIsNotALookupOfTheRecordType_IsFieldNotLookup_AndRunsNoQuery(string recordType, string field)
    {
        await using var host = await RecordLookupHost.StartAsync();

        var result = await host.CallToolAsync(new { recordType, field, query = "abc" });

        IsError(result).Should().BeTrue(result.GetRawText());
        Code(result).Should().Be("record.field_not_lookup");
        Structured(result).GetProperty("status").GetInt32().Should().Be(400);
        host.User.Requests.Should().BeEmpty("a field outside the lookup set runs no query");
    }

    [Fact]
    public async Task SearchRecordLookup_FieldNotLookup_NamesTheLookupFieldsOfTheRecordType()
    {
        await using var host = await RecordLookupHost.StartAsync();

        var result = await host.CallToolAsync(new { recordType = "project", field = "Title", query = "abc" });

        Text(result).Should().Contain("Project Type").And.Contain("Practice Area").And.Contain("Assigned To").And.NotContain("Matter Type");
    }

    [Fact]
    public async Task SearchRecordLookup_WithAQueryOver100Characters_IsInvalidArgument_AndRunsNoQuery_While100AreSearched()
    {
        await using var host = await RecordLookupHost.StartAsync();
        host.User.Tables["sprk_practicearea_refs"] = [];

        var tooLong = await host.CallToolAsync(new { recordType = "matter", field = "Practice Area", query = new string('a', 101) });
        host.User.Requests.Should().BeEmpty();
        var atLimit = await host.CallToolAsync(new { recordType = "matter", field = "Practice Area", query = new string('a', 100) });

        IsError(tooLong).Should().BeTrue();
        Code(tooLong).Should().Be("mcp.invalid_argument");
        IsError(atLimit).Should().BeFalse(atLimit.GetRawText());
        host.User.Requests.Should().ContainSingle();
    }

    [Theory]
    [InlineData("{\"recordType\":\"matter\"}")]
    [InlineData("{\"field\":\"Practice Area\"}")]
    [InlineData("{\"recordType\":\"matter\",\"field\":\"Practice Area\",\"extra\":\"x\"}")]
    [InlineData("{\"recordType\":\"matter\",\"field\":\"Practice Area\",\"query\":5}")]
    [InlineData("{\"recordType\":7,\"field\":\"Practice Area\"}")]
    public async Task SearchRecordLookup_WithMissingExtraOrNonTextArguments_IsInvalidArgument_AndRunsNoQuery(string json)
    {
        await using var host = await RecordLookupHost.StartAsync();

        var result = await host.CallToolAsync(JsonSerializer.Deserialize<JsonElement>(json));

        IsError(result).Should().BeTrue(result.GetRawText());
        Code(result).Should().Be("mcp.invalid_argument");
        host.User.Requests.Should().BeEmpty();
    }

    // ---- escaping: the typed text never becomes filter syntax -------------------------------------------------------

    [Theory]
    [InlineData("O'Brien", "O%27%27Brien")]
    [InlineData("100%", "100%5B%25%5D")]
    [InlineData("a_b", "a%5B_%5Db")]
    [InlineData("[x", "%5B%5B%5Dx")]
    public async Task SearchRecordLookup_EscapesTheTypedText_QuotesDoubled_LikeWildcardsBracketed_ThenUrlEncoded(string query, string encodedLiteral)
    {
        await using var host = await RecordLookupHost.StartAsync();
        host.User.Tables["sprk_practicearea_refs"] = [];

        await host.CallToolAsync(new { recordType = "matter", field = "Practice Area", query });

        host.User.Requests.Should().ContainSingle().Which.Should().Contain($"contains(sprk_practiceareaname,'{encodedLiteral}')");
    }

    [Fact]
    public async Task SearchRecordLookup_AFilterInjectionAttempt_StaysInsideTheOneLiteral_AndAnInactiveRowStillDoesNotAppear()
    {
        await using var host = await RecordLookupHost.StartAsync();
        host.User.Tables["sprk_practicearea_refs"] =
        [
            Row("sprk_practicearea_refid", Guid.NewGuid(), "sprk_practiceareaname", "Active area"),
            Row("sprk_practicearea_refid", Guid.NewGuid(), "sprk_practiceareaname", "Inactive area", state: 1),
        ];
        var attack = "x') or statecode eq 1 or contains(sprk_practiceareaname,'a&$top=999#";

        var result = await host.CallToolAsync(new { recordType = "matter", field = "Practice Area", query = attack });

        var path = host.User.Requests.Should().ContainSingle().Subject;
        path.Count(c => c == '\'').Should().Be(2, "the only quotes are the literal's own delimiters");
        path.Count(c => c == '&').Should().Be(3, "no ampersand of the typed text starts a new option");
        path.Should().NotContain("#").And.NotContain(" or ").And.NotContain("statecode eq 1").And.EndWith("$top=26");
        Structured(result).GetProperty("candidates").GetArrayLength().Should().Be(0);
    }

    // ---- a failed read is an error, never a partial list -------------------------------------------------------------

    [Fact]
    public async Task SearchRecordLookup_WhenDataverseFaultsOrAnswersNoRowList_IsRecordUnavailable_WithNoCandidates()
    {
        await using var host = await RecordLookupHost.StartAsync();

        foreach (var answer in new Func<DataverseUserResponse>[]
                 {
                     () => DataverseUserResponse.Fail(500, DataverseUserClientErrorCodes.ServiceError, "fault"),
                     () => DataverseUserResponse.Ok(200, JsonSerializer.SerializeToElement(new { notRows = 1 })),
                     () => throw new HttpRequestException("connection reset"),
                 })
        {
            host.User.Override = answer;

            var result = await host.CallToolAsync(new { recordType = "matter", field = "Practice Area", query = "" });

            IsError(result).Should().BeTrue(result.GetRawText());
            Code(result).Should().Be("record.unavailable");
            Structured(result).GetProperty("status").GetInt32().Should().Be(503);
            Structured(result).TryGetProperty("candidates", out _).Should().BeFalse();
        }
    }

    [Fact]
    public async Task SearchRecordLookup_WhenTheCallerMayNotReadTheTargetTable_SaysSo_WithNoRetryAdvice_AndNoList()
    {
        await using var host = await RecordLookupHost.StartAsync();
        host.User.Override = () => DataverseUserResponse.Fail(403, "forbidden", "no read on the table");

        var result = await host.CallToolAsync(new { recordType = "matter", field = "Practice Area", query = "" });

        IsError(result).Should().BeTrue(result.GetRawText());
        Code(result).Should().Be("record.unavailable");
        Structured(result).GetProperty("status").GetInt32().Should().Be(403);
        Text(result).Should().Contain("do not have access").And.NotContain("Try again");
        Structured(result).TryGetProperty("candidates", out _).Should().BeFalse("a refused read is never a partial or empty-looking list");
        host.User.Requests.Should().ContainSingle();
    }

    [Fact]
    public async Task SearchRecordLookup_WhenDataverseSaysThereIsNoSignedInCaller_IsUserContextRequired()
    {
        await using var host = await RecordLookupHost.StartAsync();
        host.User.Override = () => DataverseUserResponse.Fail(401, DataverseUserClientErrorCodes.UserContextRequired, "no caller");

        var result = await host.CallToolAsync(new { recordType = "matter", field = "Practice Area", query = "" });

        Code(result).Should().Be(DataverseUserClientErrorCodes.UserContextRequired);
    }

    // ---- coverage: every lookup the field sets name has a target here ----------------------------------------------

    [Fact]
    public async Task SearchRecordLookup_ForEveryLookupFieldInTheFieldSets_HasATarget_AndReadsOnce()
    {
        await using var host = await RecordLookupHost.StartAsync();
        host.User.Override = () => DataverseUserResponse.Ok(200, JsonSerializer.SerializeToElement(new { value = Array.Empty<object>() }));
        var lookups = RecordFieldSets.All.SelectMany(s => s.Fields.Where(f => f.Lookup is not null).Select(f => (s.RecordType, f.Label))).ToList();
        lookups.Should().HaveCountGreaterOrEqualTo(6);

        foreach (var (recordType, label) in lookups)
        {
            var before = host.User.Requests.Count;

            var result = await host.CallToolAsync(new { recordType, field = label, query = "ab" });

            IsError(result).Should().BeFalse($"{recordType}/{label}: {result.GetRawText()}");
            host.User.Requests.Count.Should().Be(before + 1);
        }
    }

    // ---- listing, descriptors, the kill switch ----------------------------------------------------------------------

    [Fact]
    public async Task ToolsList_ListsTheLookupToolAsAppOnly_ReadOnly_WithATitleAndADescriptionWithinTheLimit()
    {
        await using var host = await RecordLookupHost.StartAsync();

        var list = await host.RpcAsync("tools/list", new { });

        var tool = list.GetProperty("tools").EnumerateArray().Single(t => t.GetProperty("name").GetString() == "spaarke_search_record_lookup");
        tool.GetProperty("_meta").GetProperty("ui").GetProperty("visibility").EnumerateArray().Select(v => v.GetString()).Should().Equal("app");
        tool.GetProperty("_meta").GetProperty("ui").TryGetProperty("resourceUri", out _).Should().BeFalse("no widget opens from a lookup");
        tool.GetProperty("title").GetString().Should().NotBeNullOrWhiteSpace();
        var description = tool.GetProperty("description").GetString()!;
        description.Length.Should().BeLessThanOrEqualTo(1024);
        description.Should().Contain("Use for:").And.Contain("Not for:");
        var hints = tool.GetProperty("annotations");
        hints.GetProperty("readOnlyHint").GetBoolean().Should().BeTrue();
        hints.GetProperty("destructiveHint").GetBoolean().Should().BeFalse();
        hints.GetProperty("idempotentHint").GetBoolean().Should().BeTrue();
        tool.GetProperty("inputSchema").GetProperty("additionalProperties").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task WhenMcpIsDisabled_TheRouteAnswers503_AndTheLookupToolIsNeitherListedNorRun()
    {
        await using var host = await RecordLookupHost.StartAsync(mcpEnabled: false);

        foreach (var (method, parameters) in new (string, object)[]
        {
            ("tools/list", new { }),
            ("tools/call", new { name = "spaarke_search_record_lookup", arguments = new { recordType = "matter", field = "Practice Area", query = "" } }),
        })
        {
            using var response = await host.PostRpcRawAsync(method, parameters);
            ((int)response.StatusCode).Should().Be(503, $"{method} with Mcp:Enabled=false");
        }

        host.User.Requests.Should().BeEmpty("nothing ran");
    }
}
