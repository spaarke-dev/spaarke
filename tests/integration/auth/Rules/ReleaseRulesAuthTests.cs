using System.Net;
using System.Text.Json;
using FluentAssertions;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Rules.Admin;
using Sprk.Bff.Api.Services.Rules.Store;
using Sprk.Bff.Api.Tests.Services.Rules.Store;
using Xunit;

namespace Sprk.Bff.Api.Tests.Auth.Rules;

/// <summary>
/// spaarke-rules-engine-r1 task 606a (FR-39): the rules browser reads behind a real host, as an administrator with the docketing privilege
/// (the refusals, 401 and 403 for each route, are the <see cref="ReleaseImportAuthTests"/> matrix). The release is the committed one, stored through
/// the real importer and store (the <see cref="RulesStoreRig"/>). These tests pin the response contract the Rules browser code page (task 606) reads.
/// </summary>
public sealed class ReleaseRulesAuthTests : IClassFixture<RulesHostFixture>
{
    private const string RulesUrl = "/api/rules/releases/current/rules";

    private readonly RulesHostFixture _fixture;

    public ReleaseRulesAuthTests(RulesHostFixture fixture)
    {
        _fixture = fixture;
        _fixture.ResetRules();
    }

    private static string RuleUrl(string releaseId, string ruleKey) => $"/api/rules/releases/{Uri.EscapeDataString(releaseId)}/rules/{Uri.EscapeDataString(ruleKey)}";

    private async Task ImportAsync() => (await _fixture.Rig.ImportAsync()).Outcome.Should().Be(ReleaseImportOutcome.Applied);

    [Theory(DisplayName = "Admin (must-not-fire): Admin and SystemAdmin with the docketing privilege get 200 from both reads, and nothing is written")]
    [InlineData("Admin")]
    [InlineData("SystemAdmin")]
    public async Task Administrators_Get200(string role)
    {
        await ImportAsync();
        var writes = _fixture.Rig.RuleSets.Writes + _fixture.Rig.Files.Dataverse.Writes;
        using var client = _fixture.CreateCaller([role]);

        var list = await client.GetAsync(RulesUrl);
        var rule = await client.GetAsync(RuleUrl(RulesReleaseFiles.ReleaseId, "US-PAT-OA-NONFINAL"));

        list.StatusCode.Should().Be(HttpStatusCode.OK, await list.Content.ReadAsStringAsync());
        rule.StatusCode.Should().Be(HttpStatusCode.OK, await rule.Content.ReadAsStringAsync());
        _fixture.Probe.Asked.Should().Equal(DocketingAdminMarker.PrivilegeName, DocketingAdminMarker.PrivilegeName);
        (_fixture.Rig.RuleSets.Writes + _fixture.Rig.Files.Dataverse.Writes).Should().Be(writes, "the reads write nothing");
    }

    [Fact(DisplayName = "List contract: the page's fields, the item's fields and the facets, as the code page reads them")]
    public async Task List_Contract()
    {
        await ImportAsync();
        using var client = _fixture.CreateCaller(["SystemAdmin"]);

        var body = await (await client.GetAsync(RulesUrl + "?top=2")).Content.ReadAsStringAsync();
        var page = JsonDocument.Parse(body).RootElement;

        Names(page).Should().Equal("releaseId", "versionLabel", "contentHash", "total", "skip", "top", "items", "facets");
        page.GetProperty("releaseId").GetString().Should().Be(RulesReleaseFiles.ReleaseId);
        page.GetProperty("total").GetInt32().Should().Be(46);
        page.GetProperty("top").GetInt32().Should().Be(2);
        page.GetProperty("items").GetArrayLength().Should().Be(2);
        Names(page.GetProperty("items")[0]).Should().Equal(
            "ruleKey", "version", "title", "ruleType", "jurisdictions", "ipTypes", "trigger", "triggers", "stage", "assurance", "assuranceLabel", "effectiveFrom", "effectiveTo", "sourceCount");
        Names(page.GetProperty("facets")).Should().Equal("jurisdictions", "ipTypes", "ruleTypes", "triggers", "stages");
        Names(page.GetProperty("facets").GetProperty("jurisdictions")[0]).Should().Equal("value", "count");
        body.Should().NotContain("\"members\"").And.NotContain("\"outcomes\"", "the list is slim: no rule body");
    }

    [Fact(DisplayName = "List filters through the query string: jurisdiction, ipType, ruleType, trigger, q; the default page is 50 (ADR-051)")]
    public async Task List_Filters()
    {
        await ImportAsync();
        using var client = _fixture.CreateCaller(["SystemAdmin"]);

        var all = await PageAsync(client, RulesUrl);
        var wo = await PageAsync(client, RulesUrl + "?jurisdiction=WO");
        var narrowed = await PageAsync(client, RulesUrl + "?jurisdiction=us&ipType=patent&ruleType=deadlinefamily&trigger=US.PAT.OA.NONFINAL.MAILED");
        var text = await PageAsync(client, RulesUrl + "?q=" + Uri.EscapeDataString("non-final rejection"));

        all.GetProperty("top").GetInt32().Should().Be(50);
        all.GetProperty("total").GetInt32().Should().Be(46);
        wo.GetProperty("total").GetInt32().Should().Be(1);
        narrowed.GetProperty("items")[0].GetProperty("ruleKey").GetString().Should().Be("US-PAT-OA-NONFINAL");
        narrowed.GetProperty("total").GetInt32().Should().Be(1);
        text.GetProperty("total").GetInt32().Should().Be(1);
    }

    [Fact(DisplayName = "List stage (task 606b): the stage filter and facet reach the code page through the query string; a release with no stages is all unset")]
    public async Task List_Stage_FilterAndFacet()
    {
        await ImportAsync();
        using var client = _fixture.CreateCaller(["SystemAdmin"]);

        var all = await PageAsync(client, RulesUrl);
        var unset = await PageAsync(client, RulesUrl + "?stage=unset");
        var filing = await PageAsync(client, RulesUrl + "?stage=filing");

        all.GetProperty("items")[0].GetProperty("stage").ValueKind.Should().Be(JsonValueKind.Null);
        all.GetProperty("facets").GetProperty("stages").EnumerateArray().Select(f => (f.GetProperty("value").GetString(), f.GetProperty("count").GetInt32()))
            .Should().Equal(("unset", 46));
        unset.GetProperty("total").GetInt32().Should().Be(46);
        filing.GetProperty("total").GetInt32().Should().Be(0);
    }

    [Fact(DisplayName = "List stage (task 606b): a release whose rules declare a stage lists it, filters by it and counts it in the facet")]
    public async Task List_Stage_OfAStagedRelease()
    {
        var (bundle, manifest) = RulesReleaseFiles.WithStages(new Dictionary<string, string>(StringComparer.Ordinal) { ["US-PAT-OA-NONFINAL"] = "PROSECUTION" });
        (await _fixture.Rig.ImportAsync(bundle, manifest)).Outcome.Should().Be(ReleaseImportOutcome.Applied);
        using var client = _fixture.CreateCaller(["SystemAdmin"]);

        var prosecution = await PageAsync(client, RulesUrl + "?stage=PROSECUTION");
        var detail = await PageAsync(client, RuleUrl(RulesReleaseFiles.ReleaseId, "US-PAT-OA-NONFINAL"));

        prosecution.GetProperty("total").GetInt32().Should().Be(1);
        prosecution.GetProperty("items")[0].GetProperty("stage").GetString().Should().Be("PROSECUTION");
        prosecution.GetProperty("facets").GetProperty("stages").EnumerateArray().Select(f => (f.GetProperty("value").GetString(), f.GetProperty("count").GetInt32()))
            .Should().Equal(("PROSECUTION", 1), ("unset", 45));
        detail.GetProperty("stage").GetString().Should().Be("PROSECUTION");
    }

    [Theory(DisplayName = "List stage (400, task 606b): a stage that is not one of the six, or unset, is query_invalid (as a bad skip or top is)")]
    [InlineData("?stage=NOT-A-STAGE")]
    [InlineData("?stage=PENDING")]
    [InlineData("?stage=FILING,GRANT")]
    [InlineData("?stage=1")]
    public async Task List_BadStage_Is400(string query)
    {
        await ImportAsync();
        using var client = _fixture.CreateCaller(["SystemAdmin"]);

        var response = await client.GetAsync(RulesUrl + query);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorCodeOf(response)).Should().Be("rules.rules.query_invalid");
    }

    [Theory(DisplayName = "List stage (task 606b): an empty or blank stage is no filter, not a 400")]
    [InlineData("?stage=")]
    [InlineData("?stage=%20")]
    public async Task List_BlankStage_IsNoFilter(string query)
    {
        await ImportAsync();
        using var client = _fixture.CreateCaller(["SystemAdmin"]);

        var page = await PageAsync(client, RulesUrl + query);

        page.GetProperty("total").GetInt32().Should().Be(46);
    }

    [Theory(DisplayName = "List (400): a skip or top that is not a whole number in range is query_invalid")]
    [InlineData("?top=0")]
    [InlineData("?top=501")]
    [InlineData("?top=ten")]
    [InlineData("?skip=-1")]
    [InlineData("?skip=1.5")]
    public async Task List_BadPaging_Is400(string query)
    {
        await ImportAsync();
        using var client = _fixture.CreateCaller(["SystemAdmin"]);

        var response = await client.GetAsync(RulesUrl + query);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorCodeOf(response)).Should().Be("rules.rules.query_invalid");
    }

    [Fact(DisplayName = "List (404): with no applied release the list is none_applied")]
    public async Task List_NoRelease_Is404()
    {
        using var client = _fixture.CreateCaller(["SystemAdmin"]);

        var response = await client.GetAsync(RulesUrl);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ErrorCodeOf(response)).Should().Be("rules.release.none_applied");
    }

    [Fact(DisplayName = "Detail contract: the rule in controlled English with its sources and a not-verified tier; the encoded release id round-trips")]
    public async Task Detail_Contract()
    {
        await ImportAsync();
        using var client = _fixture.CreateCaller(["SystemAdmin"]);

        var response = await client.GetAsync(RuleUrl(RulesReleaseFiles.ReleaseId, "US-PAT-OA-NONFINAL") + "?version=1");
        var rule = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        Names(rule).Should().Equal(
            "releaseId", "versionLabel", "ruleKey", "version", "title", "ruleType", "jurisdictions", "ipTypes", "trigger", "triggers", "stage", "assurance", "assuranceLabel",
            "effectiveFrom", "effectiveTo", "contentHash", "explanation", "sources");
        rule.GetProperty("releaseId").GetString().Should().Be(RulesReleaseFiles.ReleaseId);
        rule.GetProperty("ruleKey").GetString().Should().Be("US-PAT-OA-NONFINAL");
        rule.GetProperty("version").GetInt32().Should().Be(1);
        rule.GetProperty("assuranceLabel").GetString().Should().StartWith("draft - not counsel-verified");
        rule.GetProperty("explanation").GetString().Should().Contain("draft - not counsel-verified").And.NotContain("Missed");
        rule.GetProperty("sources").GetArrayLength().Should().BePositive();
        Names(rule.GetProperty("sources")[0]).Should().Equal("authorityCode", "edition", "locator", "quote", "url");
    }

    [Theory(DisplayName = "Detail (404): an unknown release is release not_found; an unknown rule or version is rule not_found")]
    [InlineData("docketing/us/2099.Q1-draft", "US-PAT-OA-NONFINAL", "", "rules.release.not_found")]
    [InlineData("docketing/us/2027.Q1-draft", "US-PAT-NOPE", "", "rules.rule.not_found")]
    [InlineData("docketing/us/2027.Q1-draft", "US-PAT-OA-NONFINAL", "?version=7", "rules.rule.not_found")]
    public async Task Detail_Unknown_Is404(string releaseId, string ruleKey, string query, string errorCode)
    {
        await ImportAsync();
        using var client = _fixture.CreateCaller(["SystemAdmin"]);

        var response = await client.GetAsync(RuleUrl(releaseId, ruleKey) + query);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ErrorCodeOf(response)).Should().Be(errorCode);
    }

    [Fact(DisplayName = "Detail: an empty version parameter is no version (the highest), not version 0")]
    public async Task Detail_EmptyVersion_IsTheHighest()
    {
        await ImportAsync();
        using var client = _fixture.CreateCaller(["SystemAdmin"]);

        var page = await PageAsync(client, RuleUrl(RulesReleaseFiles.ReleaseId, "US-PAT-OA-NONFINAL") + "?version=");

        page.GetProperty("version").GetInt32().Should().Be(1);
    }

    [Fact(DisplayName = "503: an applied release whose files are gone answers store_unavailable on both reads, never an empty list or a 404")]
    public async Task BrokenRelease_Is503()
    {
        await ImportAsync();
        _fixture.Rig.Cache.Invalidate("environment");
        _fixture.Rig.Files.Dataverse.Rows.Clear();
        using var client = _fixture.CreateCaller(["SystemAdmin"]);

        var list = await client.GetAsync(RulesUrl);
        var rule = await client.GetAsync(RuleUrl(RulesReleaseFiles.ReleaseId, "US-PAT-OA-NONFINAL"));

        list.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await ErrorCodeOf(list)).Should().Be("rules.release.store_unavailable");
        rule.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await ErrorCodeOf(rule)).Should().Be("rules.release.store_unavailable");
    }

    [Fact(DisplayName = "405ad: a rule with a list of triggers answers triggers and no trigger on both reads, and is found by its second code")]
    public async Task ListOfTriggers_Contract()
    {
        var (bundle, manifest) = RulesReleaseFiles.WithTriggerList();
        (await _fixture.Rig.ImportAsync(bundle, manifest)).Outcome.Should().Be(ReleaseImportOutcome.Applied);
        using var client = _fixture.CreateCaller(["SystemAdmin"]);

        var page = await PageAsync(client, RulesUrl + "?trigger=" + RulesReleaseFiles.ListTriggers[1]);
        var rule = await PageAsync(client, RuleUrl(RulesReleaseFiles.ReleaseId, RulesReleaseFiles.ListRuleKey));

        page.GetProperty("total").GetInt32().Should().Be(1);
        foreach (var answer in new[] { page.GetProperty("items")[0], rule })
        {
            Names(answer).Should().NotContain("trigger");
            answer.GetProperty("triggers").EnumerateArray().Select(t => t.GetString()).Should().Equal(RulesReleaseFiles.ListTriggers);
        }
    }

    [Fact(DisplayName = "405ad (503): an applied release with a rule that holds a marker answers unknown_marker on both reads, and the detail names the rule and the kind")]
    public async Task ReleaseWithAMarker_Is503WithItsCode()
    {
        await ImportAsync();
        var (release, ruleKey) = RulesReleaseFiles.WithMarker("UnknownDomain");
        _fixture.Rig.ReplaceStored(release);
        using var client = _fixture.CreateCaller(["SystemAdmin"]);

        foreach (var response in new[] { await client.GetAsync(RulesUrl), await client.GetAsync(RuleUrl(RulesReleaseFiles.ReleaseId, "US-PAT-OA-NONFINAL")) })
        {
            response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
            (await ErrorCodeOf(response)).Should().Be("rules.release.unknown_marker");
            JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("detail").GetString().Should().Contain(ruleKey).And.Contain("UnknownDomain");
        }
    }

    [Fact(DisplayName = "503: a file store that throws answers store_unavailable (a problem with a code, not the global 500) on both reads")]
    public async Task StoreFault_Is503()
    {
        await ImportAsync();
        _fixture.Rig.Cache.Invalidate("environment");
        _fixture.Rig.Files.Gateway.FailEverything = new TimeoutException("storage slow");
        using var client = _fixture.CreateCaller(["SystemAdmin"]);

        var list = await client.GetAsync(RulesUrl);
        var rule = await client.GetAsync(RuleUrl(RulesReleaseFiles.ReleaseId, "US-PAT-OA-NONFINAL"));

        list.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await ErrorCodeOf(list)).Should().Be("rules.release.store_unavailable");
        rule.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await ErrorCodeOf(rule)).Should().Be("rules.release.store_unavailable");
    }

    [Fact(DisplayName = "500: a code bug in the reader (not a store fault) reaches the global 500, never store_unavailable, on both reads")]
    public async Task CodeBug_Is500Not503()
    {
        await ImportAsync();
        _fixture.Rig.Cache.Invalidate("environment");
        _fixture.Rig.Files.Gateway.FailEverything = new NullReferenceException("a bug");
        using var client = _fixture.CreateCaller(["SystemAdmin"]);

        var list = await client.GetAsync(RulesUrl);
        var rule = await client.GetAsync(RuleUrl(RulesReleaseFiles.ReleaseId, "US-PAT-OA-NONFINAL"));

        list.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        rule.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        (await list.Content.ReadAsStringAsync()).Should().NotContain("store_unavailable");
        (await rule.Content.ReadAsStringAsync()).Should().NotContain("store_unavailable");
    }

    [Theory(DisplayName = "Detail (400): a version that is not a whole number of 1 or more is query_invalid")]
    [InlineData("0")]
    [InlineData("one")]
    public async Task Detail_BadVersion_Is400(string version)
    {
        await ImportAsync();
        using var client = _fixture.CreateCaller(["SystemAdmin"]);

        var response = await client.GetAsync(RuleUrl(RulesReleaseFiles.ReleaseId, "US-PAT-OA-NONFINAL") + "?version=" + version);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorCodeOf(response)).Should().Be("rules.rules.query_invalid");
    }

    [Fact(DisplayName = "Marker (must-fire): an administrator without the docketing privilege is refused both reads before the store is read")]
    public async Task WithoutThePrivilege_Is403()
    {
        await ImportAsync();
        var calls = _fixture.Rig.RuleSets.Calls.Count;
        _fixture.Probe.Answer = CallerPrivilegeAnswer.NotHeld;
        using var client = _fixture.CreateCaller(["SystemAdmin"]);

        var list = await client.GetAsync(RulesUrl);
        var rule = await client.GetAsync(RuleUrl(RulesReleaseFiles.ReleaseId, "US-PAT-OA-NONFINAL"));

        list.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        rule.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await ErrorCodeOf(rule)).Should().Be(DocketingAdminMarker.NotDocketingAdministrator);
        _fixture.Rig.RuleSets.Calls.Count.Should().Be(calls, "nothing is read for a refused caller");
    }

    private static async Task<JsonElement> PageAsync(HttpClient client, string url)
    {
        var response = await client.GetAsync(url);
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        return JsonDocument.Parse(body).RootElement;
    }

    private static List<string> Names(JsonElement element) => element.EnumerateObject().Select(p => p.Name).ToList();

    private static async Task<string?> ErrorCodeOf(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("errorCode").GetString();
}
