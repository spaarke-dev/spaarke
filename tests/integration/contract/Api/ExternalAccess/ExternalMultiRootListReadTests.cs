using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.ExternalAccess;
using Sprk.Bff.Api.Api.ExternalAccess.Dtos;
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Dataverse.FetchXml;
using Sprk.Bff.Api.Services.Dataverse.Models;
using Sprk.Bff.Api.Services.Finance;
using Xunit;

namespace Sprk.Bff.Api.Tests.Api.ExternalAccess;

/// <summary>
/// spaarke-SPA-external-access-platform-r3 task 039, fix round: a row filed to SEVERAL core roots (project, matter, work
/// assignment) is listed only if the caller holds Read on EVERY root it carries (<see cref="ExternalMultiRootRule"/>, an
/// INTERIM decision pending the owner), on the to-do and document lists as on the event list.
/// </summary>
/// <remarks>
/// Driven through the REAL routes and the REAL <see cref="ExternalDataService"/> over
/// <see cref="ExternalRootEventReadTests.FakeDataverse"/>, which projects every response through the request's
/// <c>$select</c>: a query that drops a lookup the rule needs reads that root as "not filed" and a withholding test fails.
/// </remarks>
[Trait("category", "external-access")]
public sealed class ExternalMultiRootListReadTests : IClassFixture<ExternalRootEventReadTests.Fixture>
{
    private static readonly Guid CallerContact = Guid.Parse("99999999-9999-9999-9999-999999999039");
    private static readonly Guid RecordA = Guid.Parse("a0390000-0000-4000-8000-00000000000a");
    private static readonly Guid RecordB = Guid.Parse("a0390000-0000-4000-8000-00000000000b");

    /// <summary>A secure record the caller holds nothing on.</summary>
    private static readonly Guid Hidden = Guid.Parse("a0390000-0000-4000-8000-0000000000dd");

    private readonly ExternalRootEventReadTests.Fixture _fixture;

    public ExternalMultiRootListReadTests(ExternalRootEventReadTests.Fixture fixture)
    {
        _fixture = fixture;
        _fixture.Reset();
        // D-57: the host's ceiling and invoice seam, as a test that changed them left them.
        _fixture.WorkforceCeiling.Reset();
        _fixture.InvoiceHiding = InvoiceHidingStub.NoneHidden();
    }

    public static TheoryData<string> Roots => new() { "projects", "matters", "workassignments" };

    // =====================================================================
    // To-dos (F1): the leak. A to-do under an invoice of secure matter M and project P is stamped with both.
    // =====================================================================

    [Theory]
    [MemberData(nameof(Roots))]
    public async Task Todos_AlsoFiledToASecureRootTheCallerCannotRead_AreWithheld_OnAllThreeRoutes(string segment)
    {
        _fixture.Principal = Principal(segment, RecordA);
        SeedHiddenAsSecure();
        var plain = _fixture.Data.AddTodo(segment, RecordA, "Single root");
        if (segment != "projects") _fixture.Data.AddTodo(segment, RecordA, "Also in a hidden project", project: Hidden);
        if (segment != "matters") _fixture.Data.AddTodo(segment, RecordA, "Also in a hidden matter", matter: Hidden);
        if (segment != "workassignments") _fixture.Data.AddTodo(segment, RecordA, "Also in a hidden work assignment", workAssignment: Hidden);

        using var client = _fixture.CreateAuthenticatedClient();
        var body = await client.GetFromJsonAsync<ExternalCollectionResponse<ExternalTodoDto>>($"/api/v1/external/{segment}/{RecordA}/todos");

        body!.Value.Select(t => t.SprkTodoid).Should().Equal(plain);
        body.Truncated.Should().BeFalse("a withheld to-do is not a truncated list");
    }

    [Theory]
    [MemberData(nameof(Roots))]
    public async Task Todos_AlsoFiledToARootTheCallerCanRead_AreListed(string segment)
    {
        // The caller reads the route root AND the second root (a matter, or a project for a matter route).
        var second = segment == "matters" ? "projects" : "matters";
        _fixture.Principal = PrincipalHolding((segment, RecordA), (second, RecordB));
        var dual = _fixture.Data.AddTodo(
            segment, RecordA, "Dual",
            project: second == "projects" ? RecordB : null,
            matter: second == "matters" ? RecordB : null);

        using var client = _fixture.CreateAuthenticatedClient();
        var body = await client.GetFromJsonAsync<ExternalCollectionResponse<ExternalTodoDto>>($"/api/v1/external/{segment}/{RecordA}/todos");

        body!.Value.Select(t => t.SprkTodoid).Should().Equal(dual);
    }

    [Theory]
    [MemberData(nameof(Roots))]
    public async Task Todos_FiledToOneRoot_ListExactlyAsBefore(string segment)
    {
        _fixture.Principal = Principal(segment, RecordA);
        var a = _fixture.Data.AddTodo(segment, RecordA, "One");
        var b = _fixture.Data.AddTodo(segment, RecordA, "Two");
        _fixture.Data.AddTodo(segment, RecordB, "Another record's");

        using var client = _fixture.CreateAuthenticatedClient();
        var body = await client.GetFromJsonAsync<ExternalCollectionResponse<ExternalTodoDto>>($"/api/v1/external/{segment}/{RecordA}/todos");

        body!.Value.Select(t => t.SprkTodoid).Should().BeEquivalentTo(new[] { a, b });
        _fixture.Data.Urls.Should().ContainSingle().Which.Should().Contain("sprk_todos?");
    }

    [Fact]
    public async Task Todos_FiledToAMalformedLookup_AreWithheld_FailClosed()
    {
        _fixture.Principal = Principal("projects", RecordA);
        _fixture.Data.AddTodo("projects", RecordA, "Fine");
        _fixture.Data.AddTodo("projects", RecordA, "Garbled", rawMatterLookup: "not-a-guid");

        using var client = _fixture.CreateAuthenticatedClient();
        var body = await client.GetFromJsonAsync<ExternalCollectionResponse<ExternalTodoDto>>($"/api/v1/external/projects/{RecordA}/todos");

        body!.Value.Select(t => t.SprkName).Should().Equal("Fine");
    }

    [Theory]
    [InlineData(ExternalDataService.TodoRootKind.Project)]
    [InlineData(ExternalDataService.TodoRootKind.Matter)]
    [InlineData(ExternalDataService.TodoRootKind.WorkAssignment)]
    public void BuildTodoListUrl_SelectsEveryRootLookup_TheRuleNeeds(ExternalDataService.TodoRootKind kind)
    {
        var select = Uri.UnescapeDataString(ExternalDataService.BuildTodoListUrl("https://org.test/api/data/v9.2", kind, RecordA));

        select.Should().Contain("_sprk_regardingproject_value").And.Contain("_sprk_regardingmatter_value")
            .And.Contain("_sprk_regardingworkassignment_value");
    }

    // =====================================================================
    // Documents (F2 audit): a document carries typed links to a project, a matter and a work assignment (+ related twins)
    // =====================================================================

    [Theory]
    [MemberData(nameof(Roots))]
    public async Task Documents_AlsoFiledToASecureRootTheCallerCannotRead_AreWithheld_OnAllThreeRoutes(string segment)
    {
        _fixture.Principal = Principal(segment, RecordA);
        SeedHiddenAsSecure();
        var plain = _fixture.Data.AddDocument(segment, RecordA, "Single root");
        if (segment != "projects") _fixture.Data.AddDocument(segment, RecordA, "Typed link to a hidden project", OtherThan("projects", Hidden));
        if (segment != "matters") _fixture.Data.AddDocument(segment, RecordA, "Typed link to a hidden matter", OtherThan("matters", Hidden));
        if (segment != "workassignments") _fixture.Data.AddDocument(segment, RecordA, "Typed link to a hidden work assignment", OtherThan("workassignments", Hidden));
        _fixture.Data.AddDocument(segment, RecordA, "Related-twin link to a hidden matter", ("_sprk_relatedmatter_value", Hidden));
        _fixture.Data.AddDocument(segment, RecordA, "Related-twin link to a hidden project", ("_sprk_relatedproject_value", Hidden));
        _fixture.Data.AddDocument(segment, RecordA, "Related-twin link to a hidden work assignment", ("_sprk_relatedworkassignment_value", Hidden));

        using var client = _fixture.CreateAuthenticatedClient();
        var body = await client.GetFromJsonAsync<ExternalDocumentListResponse>($"/api/v1/external/{segment}/{RecordA}/documents");

        body!.Value.Select(d => d.SprkDocumentid).Should().Equal(plain);
        body.Truncated.Should().BeFalse();
    }

    [Fact]
    public async Task Documents_AlsoFiledToARootTheCallerCanRead_AreListed()
    {
        _fixture.Principal = PrincipalWith(
            projects: new[] { CallerProjectAccess.FromLevel(RecordA, ExternalAccessLevel.ViewOnly) },
            matters: new Dictionary<Guid, AccessRights> { [RecordB] = AccessRights.Read });
        var dual = _fixture.Data.AddDocument("projects", RecordA, "Project and readable matter", ("_sprk_matter_value", RecordB));

        using var client = _fixture.CreateAuthenticatedClient();
        var body = await client.GetFromJsonAsync<ExternalDocumentListResponse>($"/api/v1/external/projects/{RecordA}/documents");

        body!.Value.Select(d => d.SprkDocumentid).Should().Equal(dual);
    }

    [Theory]
    [MemberData(nameof(Roots))]
    public async Task Documents_FiledToOneRoot_ListExactlyAsBefore(string segment)
    {
        _fixture.Principal = Principal(segment, RecordA);
        var a = _fixture.Data.AddDocument(segment, RecordA, "One");
        var b = _fixture.Data.AddDocument(segment, RecordA, "Two");

        using var client = _fixture.CreateAuthenticatedClient();
        var body = await client.GetFromJsonAsync<ExternalDocumentListResponse>($"/api/v1/external/{segment}/{RecordA}/documents");

        body!.Value.Select(d => d.SprkDocumentid).Should().BeEquivalentTo(new[] { a, b });
    }

    [Fact]
    public void BuildDocumentListUrl_SelectsEveryRootLink_OfTheCanonicalDocumentLinkVocabulary()
    {
        // The rule can only withhold on a column the query read. DocumentLinkFields is the one declaration of the document's
        // links; every project / matter / work assignment link in it (typed + related twin) must be in the select.
        var url = Uri.UnescapeDataString(ExternalDataService.BuildDocumentListUrl(
            "https://org.test/api/data/v9.2", ExternalDataService.DocumentParentKind.Project, RecordA));

        foreach (var field in DocumentLinkFields.All.Where(f =>
                     f.TargetEntityLogicalName is "sprk_project" or "sprk_matter" or "sprk_workassignment"))
        {
            url.Should().Contain($"_{field.LogicalName}_value", $"{field.LogicalName} is a root link of a document");
        }
    }

    // =====================================================================
    // Owner decision 2026-10-12, option B: only a SECURE linked root the caller cannot read withholds a list row.
    // Events, to-dos and documents, on the three root routes, through the real secure-flag read over FakeDataverse.
    // =====================================================================

    public static TheoryData<string, string> KindsAndRoots
    {
        get
        {
            var data = new TheoryData<string, string>();
            foreach (var kind in new[] { "events", "todos", "documents" })
                foreach (var segment in new[] { "projects", "matters", "workassignments" })
                    data.Add(kind, segment);
            return data;
        }
    }

    public static TheoryData<string> Kinds => new() { "events", "todos", "documents" };

    [Theory]
    [MemberData(nameof(KindsAndRoots))]
    public async Task OptionB_ARowAlsoFiledToASecureRootTheCallerCannotRead_IsWithheld(string kind, string segment)
    {
        _fixture.Principal = Principal(segment, RecordA);
        var other = OtherSegment(segment);
        _fixture.Data.AddSecureRoot(RootOf(other), Hidden);
        var plain = AddRow(kind, segment, RecordA, "Single root");
        AddRow(kind, segment, RecordA, "Also in a secure record", other, Hidden);

        (await ListIds(kind, segment)).Should().Equal(plain);
    }

    [Theory]
    [MemberData(nameof(KindsAndRoots))]
    public async Task OptionB_ARowAlsoFiledToANonSecureRootTheCallerCannotRead_IsListed(string kind, string segment)
    {
        _fixture.Principal = Principal(segment, RecordA);
        var other = OtherSegment(segment);
        _fixture.Data.AddOpenRoot(RootOf(other), Hidden);
        var plain = AddRow(kind, segment, RecordA, "Single root");
        var dual = AddRow(kind, segment, RecordA, "Also in a non-secure record", other, Hidden);

        (await ListIds(kind, segment)).Should().BeEquivalentTo(new[] { plain, dual });
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task OptionB_ARowAlsoFiledToASecureRootTheCallerCanRead_IsListed_WithoutAFlagRead(string kind)
    {
        _fixture.Principal = PrincipalHolding(("projects", RecordA), ("matters", RecordB));
        _fixture.Data.AddSecureRoot(ExternalGrantRootType.Matter, RecordB);
        var dual = AddRow(kind, "projects", RecordA, "Project and readable secure matter", "matters", RecordB);

        (await ListIds(kind, "projects")).Should().Equal(dual);
        _fixture.Data.FlagReads.Should().BeEmpty("a root the caller can read never needs its secure flag");
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task OptionB_ARowFiledToOneRoot_CausesNoFlagRead(string kind)
    {
        _fixture.Principal = Principal("projects", RecordA);
        var plain = AddRow(kind, "projects", RecordA, "Single root");

        (await ListIds(kind, "projects")).Should().Equal(plain);
        _fixture.Data.FlagReads.Should().BeEmpty();
    }

    public static TheoryData<string, string> KindsAndFailures
    {
        get
        {
            var data = new TheoryData<string, string>();
            foreach (var kind in new[] { "events", "todos", "documents" })
                foreach (var failure in new[] { "throws", "fault", "missing", "flag-null", "malformed" })
                    data.Add(kind, failure);
            return data;
        }
    }

    [Theory]
    [MemberData(nameof(KindsAndFailures))]
    public async Task OptionB_TheOtherRootsSecureStateCannotBeRead_TheRowIsWithheld_FailClosed(string kind, string failure)
    {
        _fixture.Principal = Principal("projects", RecordA);
        switch (failure)
        {
            case "throws": _fixture.Data.AddOpenRoot(ExternalGrantRootType.Matter, Hidden); _fixture.Data.FlagReadThrows = true; break;
            case "fault": _fixture.Data.AddOpenRoot(ExternalGrantRootType.Matter, Hidden); _fixture.Data.FlagFault = HttpStatusCode.InternalServerError; break;
            case "flag-null": _fixture.Data.AddRoot(ExternalGrantRootType.Matter, Hidden, isSecure: null); break;
                // "missing": the matter record does not exist; "malformed": the lookup is not a GUID.
        }

        var plain = AddRow(kind, "projects", RecordA, "Single root");
        if (failure == "malformed")
            AddMalformedMatterRow(kind, "projects", RecordA, "Garbled");
        else
            AddRow(kind, "projects", RecordA, "Unknown secure state", "matters", Hidden);

        (await ListIds(kind, "projects")).Should().Equal(plain);
    }

    // ---- Review of 039 option B, K2: an INCOMPLETE flag read must not silently shrink a list ----

    [Theory]
    [InlineData("events", "throws")]
    [InlineData("events", "fault")]
    [InlineData("todos", "throws")]
    [InlineData("todos", "fault")]
    [InlineData("documents", "throws")]
    [InlineData("documents", "fault")]
    public async Task OptionB_AnIncompleteFlagRead_ThatWithholdsARow_SetsTruncated(string kind, string failure)
    {
        _fixture.Principal = Principal("projects", RecordA);
        _fixture.Data.AddOpenRoot(ExternalGrantRootType.Matter, Hidden);
        if (failure == "throws") _fixture.Data.FlagReadThrows = true; else _fixture.Data.FlagFault = HttpStatusCode.InternalServerError;
        var plain = AddRow(kind, "projects", RecordA, "Single root");
        AddRow(kind, "projects", RecordA, "Withheld only because its matter could not be read", "matters", Hidden);

        var (ids, truncated) = await ListIdsAndTruncated(kind, "projects");

        ids.Should().Equal(plain);
        truncated.Should().BeTrue("the row was withheld only because the secure-flag read failed, so the list may be short");
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task OptionB_AnUnresolvedRootInASucceededFlagRead_ThatWithholdsARow_SetsTruncated(string kind)
    {
        // F4: the chunk succeeds, but the linked matter has no row (missing, or invisible to the app identity).
        _fixture.Principal = Principal("projects", RecordA);
        var plain = AddRow(kind, "projects", RecordA, "Single root");
        AddRow(kind, "projects", RecordA, "Withheld because its matter did not resolve", "matters", Hidden);

        var (ids, truncated) = await ListIdsAndTruncated(kind, "projects");

        ids.Should().Equal(plain);
        truncated.Should().BeTrue("the row was withheld on an unresolved root, so the list may be short");
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task OptionB_ARootWithANonBooleanFlag_ThatWithholdsARow_SetsTruncated(string kind)
    {
        _fixture.Principal = Principal("projects", RecordA);
        _fixture.Data.AddRootWithRawFlag(ExternalGrantRootType.Matter, Hidden, "no");
        var plain = AddRow(kind, "projects", RecordA, "Single root");
        AddRow(kind, "projects", RecordA, "Withheld because its flag is not a boolean", "matters", Hidden);

        var (ids, truncated) = await ListIdsAndTruncated(kind, "projects");

        ids.Should().Equal(plain);
        truncated.Should().BeTrue();
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task OptionB_AResolvedNonSecureRoot_ListsTheRow_WithoutTruncated(string kind)
    {
        _fixture.Principal = Principal("projects", RecordA);
        _fixture.Data.AddOpenRoot(ExternalGrantRootType.Matter, Hidden);
        var plain = AddRow(kind, "projects", RecordA, "Single root");
        var shown = AddRow(kind, "projects", RecordA, "Its matter resolved as non-secure", "matters", Hidden);

        var (ids, truncated) = await ListIdsAndTruncated(kind, "projects");

        ids.Should().BeEquivalentTo(new[] { plain, shown });
        truncated.Should().BeFalse();
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task OptionB_ACompleteFlagRead_WithASecureRowWithheld_DoesNotSetTruncated(string kind)
    {
        _fixture.Principal = Principal("projects", RecordA);
        _fixture.Data.AddSecureRoot(ExternalGrantRootType.Matter, Hidden);
        var plain = AddRow(kind, "projects", RecordA, "Single root");
        AddRow(kind, "projects", RecordA, "Genuinely secure", "matters", Hidden);

        var (ids, truncated) = await ListIdsAndTruncated(kind, "projects");

        ids.Should().Equal(plain);
        truncated.Should().BeFalse("a complete read that withheld a secure row is not a truncated list");
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task OptionB_AFaultedFlagRead_ThatWithholdsNothing_DoesNotSetTruncated(string kind)
    {
        // A fault only matters when it costs a row: a list with no linked unreadable root never reads a flag.
        _fixture.Principal = Principal("projects", RecordA);
        _fixture.Data.FlagFault = HttpStatusCode.InternalServerError;
        var plain = AddRow(kind, "projects", RecordA, "Single root");

        var (ids, truncated) = await ListIdsAndTruncated(kind, "projects");

        ids.Should().Equal(plain);
        truncated.Should().BeFalse();
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task OptionB_ManyRowsLinkedToTheSameUnreadableRoots_CostOneFlagQueryPerRootType(string kind)
    {
        _fixture.Principal = Principal("projects", RecordA);
        var secureMatter = Guid.Parse("a0390000-0000-4000-8000-0000000000ee");
        var openWorkAssignment = Guid.Parse("a0390000-0000-4000-8000-0000000000ef");
        _fixture.Data.AddOpenRoot(ExternalGrantRootType.Matter, Hidden);
        _fixture.Data.AddSecureRoot(ExternalGrantRootType.Matter, secureMatter);
        _fixture.Data.AddOpenRoot(ExternalGrantRootType.WorkAssignment, openWorkAssignment);
        var listed = new List<string>();
        for (var i = 0; i < 6; i++)
        {
            var id = AddRow(kind, "projects", RecordA, $"Row {i}", "matters", i % 3 == 0 ? secureMatter : Hidden);
            if (i % 3 != 0) listed.Add(id);
        }

        listed.Add(AddRow(kind, "projects", RecordA, "Work assignment", "workassignments", openWorkAssignment));

        (await ListIds(kind, "projects")).Should().BeEquivalentTo(listed);
        var flagReads = _fixture.Data.FlagReads;
        flagReads.Should().HaveCount(2, "one query per root entity for the whole list, never one per row");
        flagReads.Should().ContainSingle(u => u.Contains("/sprk_matters?")).Which.Should()
            .Contain(Hidden.ToString()).And.Contain(secureMatter.ToString()).And.Contain("$select=sprk_matterid,sprk_issecure");
        flagReads.Should().ContainSingle(u => u.Contains("/sprk_workassignments?"));
    }

    // =====================================================================
    // Main-session decision 2026-10-12 (stricter reading of option B): "secure" means EFFECTIVELY secure (UAC-r2 task 174).
    // An unreadable work assignment W whose OWN flag is false but which is filed under a secure matter M is secure, even when
    // the row carries no stamp for M. The own flag comes over the Web API; the filing chain over the fake filing reader.
    // =====================================================================

    private static readonly Guid FiledWorkAssignment = Guid.Parse("a0390000-0000-4000-8000-0000000000e1");
    private static readonly Guid FilingMatter = Guid.Parse("a0390000-0000-4000-8000-0000000000e2");

    /// <summary>W (own flag FALSE) filed under matter M, which is <paramref name="matterSecure"/>. The caller reads neither.</summary>
    private void SeedWorkAssignmentUnderMatter(bool matterSecure)
    {
        _fixture.Data.AddOpenRoot(ExternalGrantRootType.WorkAssignment, FiledWorkAssignment);
        _fixture.Data.AddRoot(ExternalGrantRootType.Matter, FilingMatter, matterSecure);
        _fixture.Data.FileWorkAssignmentUnder(FiledWorkAssignment, ExternalGrantRootType.Matter, FilingMatter);
    }

    public static TheoryData<string, string> KindsAndProjectOrMatterRoutes
    {
        get
        {
            var data = new TheoryData<string, string>();
            foreach (var kind in new[] { "events", "todos", "documents" })
                foreach (var segment in new[] { "projects", "matters" })
                    data.Add(kind, segment);
            return data;
        }
    }

    [Theory]
    [MemberData(nameof(KindsAndProjectOrMatterRoutes))]
    public async Task Effective_ARowFiledToAWorkAssignmentWithAFalseOwnFlag_UnderASecureMatter_IsWithheld_EvenWithNoStampForTheMatter(
        string kind, string segment)
    {
        _fixture.Principal = Principal(segment, RecordA);
        SeedWorkAssignmentUnderMatter(matterSecure: true);
        var plain = AddRow(kind, segment, RecordA, "Single root");
        AddRow(kind, segment, RecordA, "Filed to W only; W is under a secure matter", "workassignments", FiledWorkAssignment);

        (await ListIds(kind, segment)).Should().Equal(plain);
    }

    [Theory]
    [MemberData(nameof(KindsAndProjectOrMatterRoutes))]
    public async Task Effective_ARowFiledToAWorkAssignmentWithAFalseOwnFlag_UnderANonSecureMatter_IsListed(string kind, string segment)
    {
        _fixture.Principal = Principal(segment, RecordA);
        SeedWorkAssignmentUnderMatter(matterSecure: false);
        var plain = AddRow(kind, segment, RecordA, "Single root");
        var dual = AddRow(kind, segment, RecordA, "Filed to W only; W is under a non-secure matter", "workassignments", FiledWorkAssignment);

        (await ListIds(kind, segment)).Should().BeEquivalentTo(new[] { plain, dual });
    }

    public static TheoryData<string, string> KindsAndAncestryFailures
    {
        get
        {
            var data = new TheoryData<string, string>();
            foreach (var kind in new[] { "events", "todos", "documents" })
                foreach (var failure in new[] { "walk-throws", "ancestor-read-throws", "ancestor-flag-empty" })
                    data.Add(kind, failure);
            return data;
        }
    }

    [Theory]
    [MemberData(nameof(KindsAndAncestryFailures))]
    public async Task Effective_WhenTheFilingChainCannotBeRead_TheRowIsWithheld_FailClosed(string kind, string failure)
    {
        _fixture.Principal = Principal("projects", RecordA);
        SeedWorkAssignmentUnderMatter(matterSecure: false);
        switch (failure)
        {
            case "walk-throws": _fixture.Data.FilingReadThrows = true; break;
            case "ancestor-read-throws": _fixture.Data.FilingFaultEntity = "sprk_matter"; break;
            case "ancestor-flag-empty": _fixture.Data.AddRoot(ExternalGrantRootType.Matter, FilingMatter, isSecure: null); break;
        }

        var plain = AddRow(kind, "projects", RecordA, "Single root");
        AddRow(kind, "projects", RecordA, "Filed to W; its ancestry cannot be decided", "workassignments", FiledWorkAssignment);

        (await ListIds(kind, "projects")).Should().Equal(plain);
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task Effective_ManyRowsLinkedToTheSameWorkAssignment_CostABoundedNumberOfReads(string kind)
    {
        _fixture.Principal = Principal("projects", RecordA);
        SeedWorkAssignmentUnderMatter(matterSecure: false);
        var secondWorkAssignment = Guid.Parse("a0390000-0000-4000-8000-0000000000e3");
        _fixture.Data.AddOpenRoot(ExternalGrantRootType.WorkAssignment, secondWorkAssignment);
        _fixture.Data.FileWorkAssignmentUnder(secondWorkAssignment, ExternalGrantRootType.Matter, FilingMatter);
        var listed = new List<string>();
        for (var i = 0; i < 12; i++)
            listed.Add(AddRow(kind, "projects", RecordA, $"Row {i}", "workassignments", i % 4 == 0 ? secondWorkAssignment : FiledWorkAssignment));

        (await ListIds(kind, "projects")).Should().BeEquivalentTo(listed);
        _fixture.Data.FlagReads.Should().ContainSingle("one own-flag query for the two work assignments, never one per row");
        _fixture.Data.FilingReadLog.Should().Equal(
            new[] { "sprk_workassignment", "sprk_matter" }, "one batched read of the two work assignments, one of their matter");
    }

    [Fact]
    public async Task Effective_DocumentsModuleFetch_AWorkAssignmentWithAFalseOwnFlag_UnderASecureMatter_IsWithheld()
    {
        var caller = PrincipalWith(projects: new[] { CallerProjectAccess.FromLevel(RecordA, ExternalAccessLevel.ViewOnly) });
        SeedWorkAssignmentUnderMatter(matterSecure: true);

        var (body, _) = await RunDocumentsFetchAsync(
            caller, ProjectOnlyGridFetch,
            new[]
            {
                DocRow("Project only", project: RecordA),
                DocRow("W under a secure matter", project: RecordA, workAssignment: FiledWorkAssignment),
                DocRow("W under a secure matter, through the twin", project: RecordA, extra: ("sprk_relatedworkassignment", FiledWorkAssignment)),
            });

        body.Entities.Select(r => r["sprk_documentname"]).Should().Equal("Project only");
    }

    [Fact]
    public async Task Effective_DocumentsModuleFetch_AWorkAssignmentWithAFalseOwnFlag_UnderANonSecureMatter_IsListed()
    {
        var caller = PrincipalWith(projects: new[] { CallerProjectAccess.FromLevel(RecordA, ExternalAccessLevel.ViewOnly) });
        SeedWorkAssignmentUnderMatter(matterSecure: false);

        var (body, _) = await RunDocumentsFetchAsync(
            caller, ProjectOnlyGridFetch,
            new[] { DocRow("Project only", project: RecordA), DocRow("W under a non-secure matter", project: RecordA, workAssignment: FiledWorkAssignment) });

        body.Entities.Select(r => r["sprk_documentname"]).Should().BeEquivalentTo(new[] { "Project only", "W under a non-secure matter" });
    }

    [Fact]
    public async Task Effective_DocumentsModuleFetch_WhenTheFilingChainCannotBeRead_TheRowIsWithheld_FailClosed()
    {
        var caller = PrincipalWith(projects: new[] { CallerProjectAccess.FromLevel(RecordA, ExternalAccessLevel.ViewOnly) });
        SeedWorkAssignmentUnderMatter(matterSecure: false);
        _fixture.Data.FilingFaultEntity = "sprk_matter";

        var (body, _) = await RunDocumentsFetchAsync(
            caller, ProjectOnlyGridFetch,
            new[] { DocRow("Project only", project: RecordA), DocRow("W with an unreadable ancestry", project: RecordA, workAssignment: FiledWorkAssignment) });

        body.Entities.Select(r => r["sprk_documentname"]).Should().Equal("Project only");
    }

    // =====================================================================
    // The module grid's documents module (GET /data/savedquery/...): ScopeRows
    // =====================================================================

    [Fact]
    public void DocumentsModule_ScopeRows_WithholdsADocumentAlsoFiledToARootTheCallerCannotRead()
    {
        var module = Registry().FindByEntity("sprk_document")!;
        var caller = PrincipalWith(projects: new[] { CallerProjectAccess.FromLevel(RecordA, ExternalAccessLevel.ViewOnly) });

        var kept = module.ScopeRows(caller, new[]
        {
            DocRow("Project only", project: RecordA),
            DocRow("Project and hidden matter", project: RecordA, matter: Hidden),
            DocRow("Project and hidden work assignment", project: RecordA, workAssignment: Hidden),
        });

        kept.Select(r => r["sprk_documentname"]).Should().Equal("Project only");
    }

    [Fact]
    public void DocumentsModule_ScopeRows_ListsADocumentFiledToTwoRootsTheCallerCanRead()
    {
        var module = Registry().FindByEntity("sprk_document")!;
        var caller = PrincipalWith(
            projects: new[] { CallerProjectAccess.FromLevel(RecordA, ExternalAccessLevel.ViewOnly) },
            matters: new Dictionary<Guid, AccessRights> { [RecordB] = AccessRights.Read });

        module.ScopeRows(caller, new[] { DocRow("Both readable", project: RecordA, matter: RecordB) }).Should().HaveCount(1);
    }

    // ---- K3 (fix round 2): a root reached only through a RELATED TWIN of a typed link ----

    [Theory]
    [InlineData("sprk_relatedproject")]
    [InlineData("sprk_relatedmatter")]
    [InlineData("sprk_relatedworkassignment")]
    public void DocumentsModule_ScopeRows_WithholdsADocumentLinkedToAHiddenRootOnlyThroughARelatedTwin(string twin)
    {
        var module = Registry().FindByEntity("sprk_document")!;
        var caller = PrincipalWith(projects: new[] { CallerProjectAccess.FromLevel(RecordA, ExternalAccessLevel.ViewOnly) });

        var kept = module.ScopeRows(caller, new[]
        {
            DocRow("Project only", project: RecordA),
            DocRow("Project and a hidden twin", project: RecordA, extra: (twin, (object)Hidden)),
            DocRow("Project and a garbled twin", project: RecordA, extra: (twin, "not-a-guid")),
        });

        kept.Select(r => r["sprk_documentname"]).Should().Equal("Project only");
    }

    [Fact]
    public void DocumentsModule_ScopeRows_ListsADocumentWhoseTwinIsARootTheCallerCanRead()
    {
        var module = Registry().FindByEntity("sprk_document")!;
        var caller = PrincipalWith(
            projects: new[] { CallerProjectAccess.FromLevel(RecordA, ExternalAccessLevel.ViewOnly) },
            matters: new Dictionary<Guid, AccessRights> { [RecordB] = AccessRights.Read });

        module.ScopeRows(caller, new[] { DocRow("Twin readable", project: RecordA, extra: ("sprk_relatedmatter", RecordB)) })
            .Should().HaveCount(1);
    }

    [Fact]
    public void DocumentsModule_DeclaresTheThreeRelatedTwins_AsRootLookups()
    {
        Registry().FindByEntity("sprk_document")!.AdditionalRootLookups.Should().BeEquivalentTo(new[]
        {
            new RootLookup("sprk_relatedproject", ExternalGrantRootType.Project),
            new RootLookup("sprk_relatedmatter", ExternalGrantRootType.Matter),
            new RootLookup("sprk_relatedworkassignment", ExternalGrantRootType.WorkAssignment),
        });
        foreach (var other in new[] { "sprk_project", "sprk_matter", "sprk_workassignment" })
            Registry().FindByEntity(other)!.AdditionalRootLookups.Should().BeEmpty($"{other} keeps its rule");
        // ebilling-r1 task 130-0 fix round 3: the invoice's work assignment (D-28) is a root of the rule through its scope dimension,
        // which RootLinks types; it is no longer also declared as an extra root lookup, and is projected once.
        var invoices = Registry().FindByEntity("sprk_invoice")!;
        invoices.AdditionalRootLookups.Should().BeEmpty();
        invoices.RootRuleAttributes.Should().Contain(new[] { "sprk_matter", "sprk_project", "sprk_regardingworkassignment" });
        // Fix round 3g (census): ExternalMessageEndpoints.RightsThroughParents reads these three from the gate's row; the row is an SDK row,
        // which omits an unset attribute, so the rights are read only where the projection is pinned (here and in
        // ExternalLookupAbsentColumnReadTests). The rights are a union: an unread parent adds no rights.
        invoices.RootRuleAttributes.Should().Contain(Sprk.Bff.Api.Api.ExternalAccess.ExternalMessageEndpoints.InvoiceWorkAssignmentColumn);
        invoices.RootRuleAttributes.Count(a => a == "sprk_regardingworkassignment").Should().Be(1);
        var workAssignment = Guid.NewGuid();
        invoices.RootLinks(new Dictionary<string, object?> { ["sprk_regardingworkassignment"] = workAssignment })
            .Should().ContainSingle(l => l.Root == ExternalGrantRootType.WorkAssignment).Which.LookupValue.Should().Be(workAssignment.ToString());
    }

    [Fact]
    public async Task DocumentsModuleFetch_ProjectsTheTwinsServerSide_WithholdsOnThem_AndNeverReturnsThem()
    {
        // The REAL fetch pipeline over the production registry. The grid's FetchXML names only the typed columns; the server
        // adds the twins AFTER the column guard, withholds on them, and the response strip removes them.
        var caller = PrincipalWith(projects: new[] { CallerProjectAccess.FromLevel(RecordA, ExternalAccessLevel.ViewOnly) });
        const string gridFetch = "<fetch><entity name='sprk_document'><attribute name='sprk_documentid'/>"
            + "<attribute name='sprk_documentname'/><attribute name='sprk_project'/><attribute name='sprk_matter'/>"
            + "<attribute name='sprk_workassignment'/><order attribute='sprk_documentname'/></entity></fetch>";
        string? executed = null;
        var rows = new IReadOnlyDictionary<string, object?>[]
        {
            DocRow("Project only", project: RecordA),
            DocRow("Project and a hidden twin", project: RecordA, extra: ("sprk_relatedmatter", Hidden)),
        };

        var result = await ExternalModuleDataEndpoints.ExecuteScopedFetchCoreAsync(
            new FetchRequestDto("sprk_document", gridFetch, PagingCookie: null),
            caller, Registry(), new FetchXmlEntityExtractor(),
            (request, _) =>
            {
                executed = request.FetchXml;
                return Task.FromResult(new FetchResponseDto(rows, MoreRecords: false, PagingCookie: null));
            },
            _fixture.Data.NewService().GetNonSecureRootsAsync, _fixture.Data.NewService().NarrowDocumentsAsync,
            NullLogger.Instance, CancellationToken.None);

        executed.Should().Contain("name=\"sprk_relatedproject\"").And.Contain("name=\"sprk_relatedmatter\"")
            .And.Contain("name=\"sprk_relatedworkassignment\"");
        var body = result.Should().BeOfType<Ok<FetchResponseDto>>().Subject.Value!;
        body.Entities.Select(r => r["sprk_documentname"]).Should().Equal("Project only");
        body.Entities.Single().Keys.Should().NotContain(k => k.StartsWith("sprk_related", StringComparison.Ordinal));
    }

    // ---- F1 (fix round 3): a grid whose FetchXML omits a typed root column must not fail OPEN ----

    private const string ProjectOnlyGridFetch =
        "<fetch><entity name='sprk_document'><attribute name='sprk_documentid'/><attribute name='sprk_documentname'/>"
        + "<attribute name='sprk_project'/></entity></fetch>";

    [Fact]
    public async Task DocumentsModuleFetch_NamingOnlySprkProject_StillWithholdsARowFiledToAHiddenRoot_AndNeverReturnsTheUnrequestedRoots()
    {
        // Dataverse omits a null attribute, and a column the query did not read is omitted too. The executeFetch double
        // therefore projects every row through the EXECUTED FetchXML's attribute list (as FakeDataverse does for $select):
        // a pipeline that never asked for sprk_matter / sprk_workassignment / the twins would see the P+M row as project-only.
        var caller = PrincipalWith(
            projects: new[] { CallerProjectAccess.FromLevel(RecordA, ExternalAccessLevel.ViewOnly) });
        SeedHiddenAsSecure();
        var rows = new IReadOnlyDictionary<string, object?>[]
        {
            DocRow("Project only", project: RecordA),
            DocRow("Project and hidden matter", project: RecordA, matter: Hidden),
            DocRow("Project and hidden work assignment", project: RecordA, workAssignment: Hidden),
            DocRow("Project and hidden twin", project: RecordA, extra: ("sprk_relatedproject", Hidden)),
        };

        var (body, executed) = await RunDocumentsFetchAsync(caller, ProjectOnlyGridFetch, rows);

        body.Entities.Select(r => r["sprk_documentname"]).Should().Equal("Project only");
        // The server asked for every attribute the rule reads...
        foreach (var attribute in new[]
                 {
                     "sprk_matter", "sprk_workassignment", "sprk_relatedproject", "sprk_relatedmatter", "sprk_relatedworkassignment",
                 })
        {
            executed.Should().Contain($"name=\"{attribute}\"");
        }
        // ...and gave back none the caller did not.
        body.Entities.Single().Keys.Should().BeEquivalentTo(new[] { "@logicalName", "sprk_documentname", "sprk_project", "hasFile" }); // hasFile: R3 ISS-011, derived by the server
    }

    [Fact]
    public async Task DocumentsModuleFetch_NamingOnlySprkProject_ListsARowFiledToTwoReadableRoots_WithoutTheUnrequestedRootColumn()
    {
        var caller = PrincipalWith(
            projects: new[] { CallerProjectAccess.FromLevel(RecordA, ExternalAccessLevel.ViewOnly) },
            matters: new Dictionary<Guid, AccessRights> { [RecordB] = AccessRights.Read });
        var dual = (Dictionary<string, object?>)DocRow("Project and readable matter", project: RecordA, matter: RecordB);
        dual["@formattedValues"] = new Dictionary<string, string> { ["sprk_matter"] = "Matter B", ["sprk_project"] = "Project A" };

        _fixture.Data.AddSecureRoot(ExternalGrantRootType.Matter, RecordB);

        var (body, _) = await RunDocumentsFetchAsync(caller, ProjectOnlyGridFetch, new[] { dual });

        var row = body.Entities.Should().ContainSingle().Subject;
        row.Keys.Should().NotContain("sprk_matter");
        ((IReadOnlyDictionary<string, string>)row["@formattedValues"]!).Keys.Should().Equal("sprk_project");
        _fixture.Data.FlagReads.Should().BeEmpty("a secure root the caller can read needs no flag read");
    }

    // ---- Owner decision 2026-10-12, option B: the grid's documents module ----

    [Theory]
    [InlineData("sprk_matter")]
    [InlineData("sprk_workassignment")]
    [InlineData("sprk_relatedproject")]
    [InlineData("sprk_relatedmatter")]
    public async Task DocumentsModuleFetch_ARowAlsoFiledToANonSecureRootTheCallerCannotRead_IsListed_OptionB(string column)
    {
        var caller = PrincipalWith(projects: new[] { CallerProjectAccess.FromLevel(RecordA, ExternalAccessLevel.ViewOnly) });
        foreach (var root in new[] { ExternalGrantRootType.Project, ExternalGrantRootType.Matter, ExternalGrantRootType.WorkAssignment })
            _fixture.Data.AddOpenRoot(root, Hidden);

        var (body, _) = await RunDocumentsFetchAsync(
            caller, ProjectOnlyGridFetch,
            new[] { DocRow("Project only", project: RecordA), DocRow("Also non-secure", project: RecordA, extra: (column, Hidden)) });

        body.Entities.Select(r => r["sprk_documentname"]).Should().BeEquivalentTo(new[] { "Project only", "Also non-secure" });
    }

    [Theory]
    [InlineData("sprk_matter")]
    [InlineData("sprk_relatedmatter")]
    public async Task DocumentsModuleFetch_ARowAlsoFiledToASecureRootTheCallerCannotRead_IsWithheld_OptionB(string column)
    {
        var caller = PrincipalWith(projects: new[] { CallerProjectAccess.FromLevel(RecordA, ExternalAccessLevel.ViewOnly) });
        _fixture.Data.AddSecureRoot(ExternalGrantRootType.Matter, Hidden);

        var (body, _) = await RunDocumentsFetchAsync(
            caller, ProjectOnlyGridFetch,
            new[] { DocRow("Project only", project: RecordA), DocRow("Also secure", project: RecordA, extra: (column, Hidden)) });

        body.Entities.Select(r => r["sprk_documentname"]).Should().Equal("Project only");
    }

    [Theory]
    [InlineData("throws")]
    [InlineData("fault")]
    [InlineData("missing")]
    [InlineData("flag-null")]
    [InlineData("malformed")]
    public async Task DocumentsModuleFetch_TheOtherRootsSecureStateCannotBeRead_TheRowIsWithheld_FailClosed(string failure)
    {
        var caller = PrincipalWith(projects: new[] { CallerProjectAccess.FromLevel(RecordA, ExternalAccessLevel.ViewOnly) });
        switch (failure)
        {
            case "throws": _fixture.Data.AddOpenRoot(ExternalGrantRootType.Matter, Hidden); _fixture.Data.FlagReadThrows = true; break;
            case "fault": _fixture.Data.AddOpenRoot(ExternalGrantRootType.Matter, Hidden); _fixture.Data.FlagFault = HttpStatusCode.InternalServerError; break;
            case "flag-null": _fixture.Data.AddRoot(ExternalGrantRootType.Matter, Hidden, isSecure: null); break;
        }

        var (body, _) = await RunDocumentsFetchAsync(
            caller, ProjectOnlyGridFetch,
            new[]
            {
                DocRow("Project only", project: RecordA),
                failure == "malformed"
                    ? DocRow("Garbled twin", project: RecordA, extra: ("sprk_relatedmatter", "not-a-guid"))
                    : DocRow("Unknown secure state", project: RecordA, matter: Hidden),
            });

        body.Entities.Select(r => r["sprk_documentname"]).Should().Equal("Project only");
    }

    [Fact]
    public async Task DocumentsModuleFetch_ManyRowsLinkedToTheSameUnreadableRoot_CostOneFlagQuery()
    {
        var caller = PrincipalWith(projects: new[] { CallerProjectAccess.FromLevel(RecordA, ExternalAccessLevel.ViewOnly) });
        _fixture.Data.AddOpenRoot(ExternalGrantRootType.Matter, Hidden);
        var rows = Enumerable.Range(1, 5)
            .Select(i => DocRow($"Doc {i}", project: RecordA, matter: i % 2 == 0 ? Hidden : null, extra: ("sprk_relatedmatter", Hidden)))
            .ToArray();

        var (body, _) = await RunDocumentsFetchAsync(caller, ProjectOnlyGridFetch, rows);

        body.Entities.Should().HaveCount(5);
        _fixture.Data.FlagReads.Should().ContainSingle().Which.Should().Contain(Hidden.ToString())
            .And.Contain("$select=sprk_matterid,sprk_issecure");
    }

    [Fact]
    public void DocumentsModule_ScopeRows_WithoutFlags_CountsEveryUnreadableRootAsSecure()
    {
        // ScopeRows is synchronous: without the pre-fetched flags it knows nothing and fails closed.
        var module = Registry().FindByEntity("sprk_document")!;
        var caller = PrincipalWith(projects: new[] { CallerProjectAccess.FromLevel(RecordA, ExternalAccessLevel.ViewOnly) });
        var rows = new[] { DocRow("Project only", project: RecordA), DocRow("Also elsewhere", project: RecordA, matter: Hidden) };

        module.ScopeRows(caller, rows).Select(r => r["sprk_documentname"]).Should().Equal("Project only");
        module.ScopeRows(caller, rows, SecureRootFlags.None).Select(r => r["sprk_documentname"]).Should().Equal("Project only");
    }

    [Fact]
    public async Task DocumentsModuleFetch_NamingEveryRootColumn_ReturnsThem_AsBefore()
    {
        const string fetch = "<fetch><entity name='sprk_document'><attribute name='sprk_documentname'/>"
            + "<attribute name='sprk_project'/><attribute name='sprk_matter'/></entity></fetch>";
        var caller = PrincipalWith(
            projects: new[] { CallerProjectAccess.FromLevel(RecordA, ExternalAccessLevel.ViewOnly) },
            matters: new Dictionary<Guid, AccessRights> { [RecordB] = AccessRights.Read });

        var (body, _) = await RunDocumentsFetchAsync(
            caller, fetch, new[] { DocRow("Both readable", project: RecordA, matter: RecordB) });

        body.Entities.Single().Keys.Should().BeEquivalentTo(
            new[] { "@logicalName", "sprk_documentname", "sprk_project", "sprk_matter", "hasFile" }); // hasFile: R3 ISS-011
    }

    [Fact]
    public void EveryModuleWithTheEveryRootRule_ProjectsEveryAttributeTheRuleReads()
    {
        // "Projection covers every attribute the rule reads": the scope dimensions plus the declared extra root lookups.
        // Every module that sets RequireReadOnSecureRoots is checked, so a new one cannot leave a root unprojected.
        var modules = Registry().Modules.Where(m => m.RequireReadOnSecureRoots).ToList();
        modules.Should().NotBeEmpty();
        foreach (var module in modules)
        {
            module.RootRuleAttributes.Should().BeEquivalentTo(
                module.EffectiveDimensions.Select(d => d.Attribute).Concat(module.AdditionalRootLookups.Select(l => l.Attribute))
                    .Concat(module.LiveParentAttributes));
        }

        // Task 187: plus the document's other parents, whose LIVE roots the rule takes in.
        Registry().FindByEntity("sprk_document")!.RootRuleAttributes.Should().BeEquivalentTo(new[]
        {
            "sprk_project", "sprk_matter", "sprk_workassignment",
            "sprk_relatedservicerequest", // D-57 #3734: the request dimension, projected so ScopeRows sees it (not a root of the rule)
            "sprk_relatedproject", "sprk_relatedmatter", "sprk_relatedworkassignment",
            "sprk_canonicaldocument", "sprk_invoice", "sprk_parentdocument", "sprk_relatedagreement",
            "sprk_relatedcommunication", "sprk_relatedevent", "sprk_relatedinvoice", "sprk_relatedtodo",
            "sprk_relatedipfamily", "sprk_relatedipright", // task 030 (uac-r2 C1): live parents; a family withholds the row
        });
    }

    /// <summary>
    /// Runs the real documents-module fetch pipeline over the production registry. The double executes the FetchXML it is
    /// handed the way Dataverse does: each row keeps <c>@logicalName</c> plus only the attributes named in the executed
    /// FetchXML, and a null attribute is omitted.
    /// </summary>
    private async Task<(FetchResponseDto Body, string Executed)> RunDocumentsFetchAsync(
        CallerPrincipal caller, string callerFetchXml, IReadOnlyList<IReadOnlyDictionary<string, object?>> rows)
    {
        var executed = string.Empty;
        var result = await ExternalModuleDataEndpoints.ExecuteScopedFetchCoreAsync(
            new FetchRequestDto("sprk_document", callerFetchXml, PagingCookie: null),
            caller, Registry(), new FetchXmlEntityExtractor(),
            (request, _) =>
            {
                executed = request.FetchXml;
                return Task.FromResult(new FetchResponseDto(
                    ProjectThroughFetch(request.FetchXml, rows), MoreRecords: false, PagingCookie: null));
            },
            // Owner option B: the REAL secure-flag read over FakeDataverse (root-set queries through $select, nulls omitted).
            _fixture.Data.NewService().GetNonSecureRootsAsync,
            // Task 188: the REAL document narrowing over the same fake.
            _fixture.Data.NewService().NarrowDocumentsAsync,
            NullLogger.Instance, CancellationToken.None);
        return (result.Should().BeOfType<Ok<FetchResponseDto>>().Subject.Value!, executed);
    }

    private static IReadOnlyList<IReadOnlyDictionary<string, object?>> ProjectThroughFetch(
        string fetchXml, IReadOnlyList<IReadOnlyDictionary<string, object?>> rows)
    {
        var names = System.Xml.Linq.XDocument.Parse(fetchXml).Descendants("attribute")
            .Select(a => (string?)a.Attribute("name")).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        return rows.Select(row =>
        {
            var projected = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            foreach (var (key, value) in row)
            {
                if (key == "@logicalName")
                    projected[key] = value;
                else if (key == "@formattedValues" && value is IEnumerable<KeyValuePair<string, string>> formatted)
                    projected[key] = formatted.Where(f => names.Contains(f.Key)).ToDictionary(f => f.Key, f => f.Value);
                else if (value is not null && names.Contains(key))
                    projected[key] = value;
            }

            return (IReadOnlyDictionary<string, object?>)projected;
        }).ToList();
    }

    [Fact]
    public async Task DocumentsModule_SingleRecordRead_IsRefusedForADocumentId()
    {
        // /data/record/sprk_document/{id}: the module's dimensions are PARENT ids, so a document's own id is never in them and the
        // Tier-2 gate refuses before any read. The every-root rule has no single-record path here to apply to.
        var caller = PrincipalWith(projects: new[] { CallerProjectAccess.FromLevel(RecordA, ExternalAccessLevel.ViewOnly) });
        var reads = 0;

        var result = await ExternalModuleDataEndpoints.GetScopedRecordCoreAsync(
            "sprk_document", Guid.NewGuid(), select: null, caller, Registry(),
            (_, _, _, _) => { reads++; return Task.FromResult<IReadOnlyDictionary<string, object?>>(new Dictionary<string, object?>()); },
            NullLogger.Instance, CancellationToken.None);

        result.Should().BeOfType<ProblemHttpResult>().Which.StatusCode.Should().Be(403);
        reads.Should().Be(0);
    }

    // ---- Task 187, fix round 1, owner decision D2: the invoices module (/fetch) applies the live-parent rule ----
    //
    // An invoice is still reached through ANY accessible parent (owner decision 2026-10-11, option A): one also under an
    // ORDINARY root the caller cannot read is listed. One whose live roots include a SECURE root the caller cannot read (its
    // own matter or project, or the root its agreement is filed under) is withheld, as round 100's family rule asks.

    private static readonly Guid Agreement = Guid.Parse("a0390000-0000-4000-8000-0000000000a6");

    private const string InvoiceGridFetch =
        "<fetch><entity name='sprk_invoice'><attribute name='sprk_invoiceid'/><attribute name='sprk_name'/>"
        + "<attribute name='sprk_project'/></entity></fetch>";

    [Fact]
    public void InvoicesModule_RequiresReadOnSecureRoots_AndReadsItsAgreement()
    {
        var module = Registry().FindByEntity("sprk_invoice")!;

        module.RequireReadOnSecureRoots.Should().BeTrue("D2: an invoice behind a secure root's wall is withheld");
        // ebilling-r1 task 130-0 fix round 2 (K3, D-28): and its work assignment (a scope dimension; since fix round 3 listed once).
        module.RootRuleAttributes.Distinct(StringComparer.OrdinalIgnoreCase).Should().BeEquivalentTo(
            new[] { "sprk_matter", "sprk_project", "sprk_regardingworkassignment", "sprk_regardingagreement" });
    }

    [Fact]
    public async Task InvoicesModuleFetch_AnInvoiceAlsoUnderASecureRootTheCallerCannotRead_IsWithheld()
    {
        var caller = PrincipalWith(projects: new[] { CallerProjectAccess.FromLevel(RecordA, ExternalAccessLevel.ViewOnly) });
        _fixture.Data.AddSecureRoot(ExternalGrantRootType.Matter, Hidden);

        var (body, executed) = await RunInvoicesFetchAsync(caller, new[]
        {
            InvoiceRow("Project only", project: RecordA),
            InvoiceRow("Also under secure matter", project: RecordA, matter: Hidden),
        });

        body.Entities.Select(r => r["sprk_name"]).Should().Equal("Project only");
        executed.Should().Contain("name=\"sprk_matter\"").And.Contain("name=\"sprk_regardingagreement\"");
        // The grid asks for sprk_invoiceid (InvoiceGridFetch), so it comes back; the rule's own columns do not.
        body.Entities.Single().Keys.Should().BeEquivalentTo(new[] { "@logicalName", "sprk_invoiceid", "sprk_name", "sprk_project" },
            "the columns the server projected for the rule are not returned");
    }

    [Fact]
    public async Task InvoicesModuleFetch_AnInvoiceAlsoUnderAnOrdinaryRootTheCallerCannotRead_IsListed_OptionA()
    {
        var caller = PrincipalWith(projects: new[] { CallerProjectAccess.FromLevel(RecordA, ExternalAccessLevel.ViewOnly) });
        _fixture.Data.AddOpenRoot(ExternalGrantRootType.Matter, Hidden);

        var (body, _) = await RunInvoicesFetchAsync(caller, new[] { InvoiceRow("Also under an ordinary matter", project: RecordA, matter: Hidden) });

        body.Entities.Select(r => r["sprk_name"]).Should().Equal("Also under an ordinary matter");
    }

    [Fact]
    public async Task InvoicesModuleFetch_AnInvoiceWhoseAgreementIsUnderSecureX_IsWithheld_AndListed_ForACallerWhoReadsX()
    {
        _fixture.Data.AddSecureRoot(ExternalGrantRootType.Matter, Hidden);
        _fixture.Data.AddFilingRow("sprk_agreement", Agreement, ("sprk_regardingmatter", "sprk_matter", Hidden));
        var rows = new[] { InvoiceRow("Plain", project: RecordA), InvoiceRow("Agreement under secure X", project: RecordA, agreement: Agreement) };

        var (projectOnly, _) = await RunInvoicesFetchAsync(
            PrincipalWith(projects: new[] { CallerProjectAccess.FromLevel(RecordA, ExternalAccessLevel.ViewOnly) }), rows);
        var (alsoX, _) = await RunInvoicesFetchAsync(
            PrincipalWith(
                projects: new[] { CallerProjectAccess.FromLevel(RecordA, ExternalAccessLevel.ViewOnly) },
                matters: new Dictionary<Guid, AccessRights> { [Hidden] = AccessRights.Read }),
            rows);

        projectOnly.Entities.Select(r => r["sprk_name"]).Should().Equal("Plain");
        alsoX.Entities.Select(r => r["sprk_name"]).Should().Equal("Plain", "Agreement under secure X");
    }

    [Fact]
    public async Task InvoicesModuleFetch_AnInvoiceWhoseAgreementIsUnderAnOrdinaryRoot_IsListed()
    {
        _fixture.Data.AddOpenRoot(ExternalGrantRootType.Matter, Hidden);
        _fixture.Data.AddFilingRow("sprk_agreement", Agreement, ("sprk_regardingmatter", "sprk_matter", Hidden));
        var caller = PrincipalWith(projects: new[] { CallerProjectAccess.FromLevel(RecordA, ExternalAccessLevel.ViewOnly) });

        var (body, _) = await RunInvoicesFetchAsync(caller, new[] { InvoiceRow("Agreement under ordinary", project: RecordA, agreement: Agreement) });

        body.Entities.Select(r => r["sprk_name"]).Should().Equal("Agreement under ordinary");
    }

    // ---- ebilling-r1 task 098 surface (a): the (a') invoice predicate on the invoices module fetch ----

    [Fact]
    public async Task InvoicesModule_SingleRecordRead_IsRefusedForEveryInvoiceId_BeforeAnyRead_SoThePredicateIsNotNeededThere()
    {
        // Task 098 classification: /data/record/sprk_invoice/{id} never returns an invoice to an external caller. The module's
        // Tier-2 dimensions are PARENT ids (project, matter), so an invoice's own id is never in them and the route refuses
        // with the SAME 403 for an invoice the caller's project holds and for an id that does not exist, reading nothing.
        var caller = PrincipalWith(projects: new[] { CallerProjectAccess.FromLevel(RecordA, ExternalAccessLevel.ViewOnly) });
        var reads = 0;
        Task<IReadOnlyDictionary<string, object?>> Read(string _, Guid __, string[]? ___, CancellationToken ____)
        {
            reads++;
            return Task.FromResult<IReadOnlyDictionary<string, object?>>(new Dictionary<string, object?>());
        }

        var known = await ExternalModuleDataEndpoints.GetScopedRecordCoreAsync(
            "sprk_invoice", Guid.NewGuid(), select: null, caller, Registry(), Read, NullLogger.Instance, CancellationToken.None);
        var unknown = await ExternalModuleDataEndpoints.GetScopedRecordCoreAsync(
            "sprk_invoice", Guid.NewGuid(), select: null, caller, Registry(), Read, NullLogger.Instance, CancellationToken.None);

        var knownProblem = known.Should().BeOfType<ProblemHttpResult>().Subject;
        var unknownProblem = unknown.Should().BeOfType<ProblemHttpResult>().Subject;
        knownProblem.StatusCode.Should().Be(403);
        knownProblem.ProblemDetails.Detail.Should().Be(unknownProblem.ProblemDetails.Detail);
        reads.Should().Be(0);
    }

    private const string InvoiceGridFetchWithoutId =
        "<fetch><entity name='sprk_invoice'><attribute name='sprk_name'/><attribute name='sprk_project'/></entity></fetch>";

    [Fact]
    public async Task InvoicesModuleFetch_AnInvoiceThePredicateHides_IsAbsent_EvenWhenTheGridDoesNotAskForItsId()
    {
        var caller = PrincipalWith(projects: new[] { CallerProjectAccess.FromLevel(RecordA, ExternalAccessLevel.ViewOnly) });
        var visible = InvoiceRow("Visible", project: RecordA);
        var hidden = InvoiceRow("Isolated source", project: RecordA);
        var hiding = InvoiceHidingStub.Hiding((Guid)hidden["sprk_invoiceid"]!);

        var (body, executed) = await RunInvoicesFetchAsync(caller, new[] { visible, hidden }, hiding.Seam, InvoiceGridFetchWithoutId);

        body.Entities.Select(r => r["sprk_name"]).Should().Equal("Visible");
        body.Truncated.Should().BeFalse("a row the rule hides is not a read failure");
        executed.Should().Contain("name=\"sprk_invoiceid\"", "the server projects the key the predicate needs");
        body.Entities.Single().Keys.Should().NotContain("sprk_invoiceid", "a key the grid did not ask for is stripped");
        hiding.Calls.Should().ContainSingle().Which.Should().BeEquivalentTo(
            new[] { (Guid)visible["sprk_invoiceid"]!, (Guid)hidden["sprk_invoiceid"]! }, "one predicate call per page");
    }

    [Fact]
    public async Task InvoicesModuleFetch_APredicateThatHidesNothing_ListsEveryRow_AsBefore()
    {
        var caller = PrincipalWith(projects: new[] { CallerProjectAccess.FromLevel(RecordA, ExternalAccessLevel.ViewOnly) });

        var (body, _) = await RunInvoicesFetchAsync(caller,
            new[] { InvoiceRow("One", project: RecordA), InvoiceRow("Two", project: RecordA) }, InvoiceHidingStub.NoneHidden().Seam);

        body.Entities.Select(r => r["sprk_name"]).Should().Equal("One", "Two");
        body.Truncated.Should().BeFalse();
    }

    [Fact]
    public async Task InvoicesModuleFetch_APredicateReadFault_HidesEveryRow_AndSaysTruncated()
    {
        var caller = PrincipalWith(projects: new[] { CallerProjectAccess.FromLevel(RecordA, ExternalAccessLevel.ViewOnly) });

        var (body, _) = await RunInvoicesFetchAsync(caller,
            new[] { InvoiceRow("One", project: RecordA), InvoiceRow("Two", project: RecordA) }, InvoiceHidingStub.Faulting().Seam);

        body.Entities.Should().BeEmpty();
        body.Truncated.Should().BeTrue("rows were dropped because a read failed");
    }

    // Task 130-0 fix round 3b: one notion of a fault. A decision that failed for one invoice alone drops that row and says truncated;
    // a row decided hidden is dropped without it, and the other row is listed either way.
    [Theory(DisplayName = "130-0 fix3b module list (must fire / must not fire): a per-invoice decision fault says truncated; a decided hidden invoice does not")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task InvoicesModuleFetch_APerInvoiceDecisionFault_DropsThatRow_AndSaysTruncated(bool fault)
    {
        var caller = PrincipalWith(projects: new[] { CallerProjectAccess.FromLevel(RecordA, ExternalAccessLevel.ViewOnly) });
        var affected = InvoiceRow("Affected", project: RecordA);
        var other = InvoiceRow("Other", project: RecordA);
        var affectedId = (Guid)affected["sprk_invoiceid"]!;
        var stub = fault ? InvoiceHidingStub.PerInvoiceFault(affectedId) : InvoiceHidingStub.Hiding(affectedId);

        var (body, _) = await RunInvoicesFetchAsync(caller, new[] { affected, other }, stub.Seam);

        body.Entities.Select(r => r["sprk_name"]).Should().Equal("Other");
        body.Truncated.Should().Be(fault, "a fault for one invoice must not read as 'there are no more rows'");
    }

    [Fact]
    public async Task InvoicesModuleFetch_NoPredicate_HidesEveryRow_AndSaysTruncated_FailClosed()
    {
        var caller = PrincipalWith(projects: new[] { CallerProjectAccess.FromLevel(RecordA, ExternalAccessLevel.ViewOnly) });

        var (body, _) = await RunInvoicesFetchAsync(caller, new[] { InvoiceRow("One", project: RecordA) }, hideInvoices: null);

        body.Entities.Should().BeEmpty();
        body.Truncated.Should().BeTrue();
    }

    [Fact]
    public async Task InvoicesModuleFetch_ARowWithoutAReadableId_IsHidden_FailClosed()
    {
        var caller = PrincipalWith(projects: new[] { CallerProjectAccess.FromLevel(RecordA, ExternalAccessLevel.ViewOnly) });
        var noId = new Dictionary<string, object?>(InvoiceRow("No id", project: RecordA)) { ["sprk_invoiceid"] = "not-a-guid" };

        var (body, _) = await RunInvoicesFetchAsync(caller,
            new IReadOnlyDictionary<string, object?>[] { noId, InvoiceRow("Fine", project: RecordA) }, InvoiceHidingStub.NoneHidden().Seam);

        body.Entities.Select(r => r["sprk_name"]).Should().Equal("Fine");
    }

    // ---- ebilling-r1 task 130-0 (design.md:414): a partner sees only invoices of its own firms, through the REAL seam ----

    private static readonly Guid OtherFirm = Guid.Parse("13000000-0000-4000-8000-0000000000b2");

    [Fact(DisplayName = "130-0 module list (must fire / must not fire): on a shared record, another firm's invoice is absent and the caller's own firm's invoice is listed")]
    public async Task InvoicesModuleFetch_OwnFirms_AnotherFirmsInvoiceIsAbsent_TheCallersOwnIsListed()
    {
        var caller = PrincipalWith(projects: new[] { CallerProjectAccess.FromLevel(RecordA, ExternalAccessLevel.ViewOnly) });
        var world = new Sprk.Bff.Api.Tests.Infrastructure.ExternalAccess.InvoiceWorld();
        var own = world.OwnedInvoice();
        var other = world.OwnedInvoice();
        world.InvoiceFirm(other, OtherFirm);
        var hiding = InvoiceHidingStub.Real(world);

        var (body, _) = await RunInvoicesFetchAsync(caller, new IReadOnlyDictionary<string, object?>[]
        {
            new Dictionary<string, object?>(InvoiceRow("Own firm", project: RecordA)) { ["sprk_invoiceid"] = own },
            new Dictionary<string, object?>(InvoiceRow("Other firm", project: RecordA)) { ["sprk_invoiceid"] = other },
        }, hiding.Seam);

        body.Entities.Select(r => r["sprk_name"]).Should().Equal("Own firm");
        body.Truncated.Should().BeFalse("a row the own-firms rule hides is not a read failure");
        world.CallerFirmReads.Should().Be(1);
    }

    [Fact(DisplayName = "130-0 /record read (must fire): another firm's invoice is refused, as every invoice id is on this route, before any read")]
    public async Task InvoicesModule_SingleRecordRead_OwnFirms_AnotherFirmsInvoiceIsRefused_BeforeAnyRead()
    {
        // The route never returns an invoice to an external caller (task 098 classification above), so the own-firms rule holds
        // there without the seam: the answer for another firm's invoice is the same 403 as for any id, and nothing is read.
        var caller = PrincipalWith(projects: new[] { CallerProjectAccess.FromLevel(RecordA, ExternalAccessLevel.ViewOnly) });
        var world = new Sprk.Bff.Api.Tests.Infrastructure.ExternalAccess.InvoiceWorld();
        var other = world.OwnedInvoice();
        world.InvoiceFirm(other, OtherFirm);
        var reads = 0;
        Task<IReadOnlyDictionary<string, object?>> Read(string _, Guid __, string[]? ___, CancellationToken ____)
        {
            reads++;
            return Task.FromResult<IReadOnlyDictionary<string, object?>>(new Dictionary<string, object?>());
        }

        var result = await ExternalModuleDataEndpoints.GetScopedRecordCoreAsync(
            "sprk_invoice", other, select: null, caller, Registry(), Read, NullLogger.Instance, CancellationToken.None);

        result.Should().BeOfType<ProblemHttpResult>().Which.StatusCode.Should().Be(403);
        reads.Should().Be(0);
    }

    private static IReadOnlyDictionary<string, object?> InvoiceRow(
        string name, Guid? project = null, Guid? matter = null, Guid? agreement = null) => new Dictionary<string, object?>
        {
            ["@logicalName"] = "sprk_invoice",
            // ebilling-r1 task 098: the primary id every FetchXML row carries (the (a') predicate is keyed on it).
            ["sprk_invoiceid"] = Guid.NewGuid(),
            ["sprk_name"] = name,
            ["sprk_project"] = project,
            ["sprk_matter"] = matter,
            ["sprk_regardingagreement"] = agreement is { } a ? new Microsoft.Xrm.Sdk.EntityReference("sprk_agreement", a) : null,
        };

    /// <summary>The real invoices-module fetch pipeline, with the REAL secure-flag and live-parent reads over FakeDataverse.</summary>
    private Task<(FetchResponseDto Body, string Executed)> RunInvoicesFetchAsync(
        CallerPrincipal caller, IReadOnlyList<IReadOnlyDictionary<string, object?>> rows) =>
        // ebilling-r1 task 098: these tests are about the multi-root rule; the (a') predicate hides nothing here.
        RunInvoicesFetchAsync(caller, rows, InvoiceHidingStub.NoneHidden().Seam);

    private async Task<(FetchResponseDto Body, string Executed)> RunInvoicesFetchAsync(
        CallerPrincipal caller, IReadOnlyList<IReadOnlyDictionary<string, object?>> rows, ExternalInvoiceHiding? hideInvoices,
        string fetchXml = InvoiceGridFetch)
    {
        var executed = string.Empty;
        var data = _fixture.Data.NewService();
        var result = await ExternalModuleDataEndpoints.ExecuteScopedFetchCoreAsync(
            new FetchRequestDto("sprk_invoice", fetchXml, PagingCookie: null),
            caller, Registry(), new FetchXmlEntityExtractor(),
            (request, _) =>
            {
                executed = request.FetchXml;
                return Task.FromResult(new FetchResponseDto(
                    ProjectThroughFetch(request.FetchXml, rows), MoreRecords: false, PagingCookie: null));
            },
            data.GetNonSecureRootsAsync, data.NarrowDocumentsAsync, NullLogger.Instance, CancellationToken.None,
            data.GetLiveParentRootsAsync,
            hideInvoices);
        return (result.Should().BeOfType<Ok<FetchResponseDto>>().Subject.Value!, executed);
    }

    // ---- 082c-2 fix round 3 (uac-r2 U1): the review detail is returned only while the invoice is In Review ----
    //
    // A status change made outside the BFF (the native form, a field mapping, a playbook Update Record) can leave sprk_reviewdetail set on an
    // invoice that is no longer In Review. The external reads return the column null then (value and display label), on the grid fetch and on
    // the single-record read, judged on the row's real statuscode even when the caller did not ask for the status.

    private const string DetailAndStatusFetch =
        "<fetch><entity name='sprk_invoice'><attribute name='sprk_invoiceid'/><attribute name='sprk_name'/><attribute name='sprk_project'/>"
        + "<attribute name='sprk_reviewdetail'/><attribute name='statuscode'/></entity></fetch>";

    private const string DetailOnlyFetch =
        "<fetch><entity name='sprk_invoice'><attribute name='sprk_invoiceid'/><attribute name='sprk_name'/><attribute name='sprk_project'/>"
        + "<attribute name='sprk_reviewdetail'/></entity></fetch>";

    private static IReadOnlyDictionary<string, object?> InvoiceRowWithDetail(string name, object? status, int detail = 659490002, bool label = true)
    {
        var row = new Dictionary<string, object?>(InvoiceRow(name, project: RecordA))
        {
            ["sprk_reviewdetail"] = new Microsoft.Xrm.Sdk.OptionSetValue(detail),
        };
        if (status is not null)
        {
            row["statuscode"] = status;
        }

        if (label)
        {
            row["@formattedValues"] = new Dictionary<string, string> { ["sprk_reviewdetail"] = "Waiting for the firm to be confirmed", ["statuscode"] = "Status" };
        }

        return row;
    }

    private static CallerPrincipal InvoiceCaller() => PrincipalWith(projects: new[] { CallerProjectAccess.FromLevel(RecordA, ExternalAccessLevel.ViewOnly) });

    [Theory(DisplayName = "082c-2 fix round 3 (U1, must fire): the grid fetch returns the review detail null (value and label) when the invoice is not In Review")]
    [InlineData(659490000)] // Approved
    [InlineData(659490001)] // Sent to AP
    [InlineData(659490002)] // Paid
    [InlineData(659490003)] // Rejected
    [InlineData(659490004)] // Returned to Firm
    [InlineData(2)] // any other status, a value the lifecycle does not know included
    public async Task InvoicesModuleFetch_ReviewDetail_IsNullOutsideInReview(int status)
    {
        var (body, _) = await RunInvoicesFetchAsync(
            InvoiceCaller(), new[] { InvoiceRowWithDetail("Not in review", status) }, InvoiceHidingStub.NoneHidden().Seam, DetailAndStatusFetch);

        var row = body.Entities.Should().ContainSingle().Subject;
        row.Should().ContainKey("sprk_reviewdetail").WhoseValue.Should().BeNull($"status {status} is not In Review");
        row["statuscode"].Should().Be(status, "the status itself is a readable column and is returned as asked");
        ((IReadOnlyDictionary<string, string>)row["@formattedValues"]!).Keys.Should().NotContain("sprk_reviewdetail", "the display label is a value of the column too");
    }

    [Fact(DisplayName = "082c-2 fix round 3 (U1, positive control): the grid fetch returns the review detail, value and label, while the invoice is In Review")]
    public async Task InvoicesModuleFetch_ReviewDetail_IsReturnedWhileInReview()
    {
        var (body, _) = await RunInvoicesFetchAsync(
            InvoiceCaller(), new[] { InvoiceRowWithDetail("In review", InvoiceStatusCodes.InReview) }, InvoiceHidingStub.NoneHidden().Seam, DetailAndStatusFetch);

        var row = body.Entities.Should().ContainSingle().Subject;
        ((Microsoft.Xrm.Sdk.OptionSetValue)row["sprk_reviewdetail"]!).Value.Should().Be(659490002);
        ((IReadOnlyDictionary<string, string>)row["@formattedValues"]!)["sprk_reviewdetail"].Should().Be("Waiting for the firm to be confirmed");
    }

    [Fact(DisplayName = "082c-2 fix round 3 (U1): in one page each row is judged on its own status")]
    public async Task InvoicesModuleFetch_ReviewDetail_IsJudgedPerRow()
    {
        var (body, _) = await RunInvoicesFetchAsync(
            InvoiceCaller(),
            new[]
            {
                InvoiceRowWithDetail("A in review", InvoiceStatusCodes.InReview),
                InvoiceRowWithDetail("B approved", InvoiceStatusCodes.Approved),
                InvoiceRowWithDetail("C in review", InvoiceStatusCodes.InReview, detail: 659490000),
            },
            InvoiceHidingStub.NoneHidden().Seam, DetailAndStatusFetch);

        body.Entities.ToDictionary(r => (string)r["sprk_name"]!, r => r["sprk_reviewdetail"] is Microsoft.Xrm.Sdk.OptionSetValue o ? (int?)o.Value : null)
            .Should().BeEquivalentTo(new Dictionary<string, int?> { ["A in review"] = 659490002, ["B approved"] = null, ["C in review"] = 659490000 });
    }

    [Theory(DisplayName = "082c-2 fix round 3 (U1): a caller who asked for the detail but not the status is judged on the real status - which the server reads and does not return")]
    [InlineData(659490000, false)]
    [InlineData(1, true)]
    public async Task InvoicesModuleFetch_DetailWithoutStatus_IsJudgedOnTheRealStatus_AndTheStatusIsNotReturned(int status, bool returned)
    {
        var (body, executed) = await RunInvoicesFetchAsync(
            InvoiceCaller(), new[] { InvoiceRowWithDetail("Detail only", status, label: false) }, InvoiceHidingStub.NoneHidden().Seam, DetailOnlyFetch);

        executed.Should().Contain("name=\"statuscode\"", "the server projects the status it judges on");
        var row = body.Entities.Should().ContainSingle().Subject;
        row.Keys.Should().NotContain("statuscode", "the caller did not ask for it");
        (row.TryGetValue("sprk_reviewdetail", out var value) && value is not null).Should().Be(returned);
    }

    [Fact(DisplayName = "082c-2 fix round 3 (U1, fail closed): a row that carries the detail but no readable status has it nulled")]
    public async Task InvoicesModuleFetch_DetailWithNoReadableStatus_IsNull()
    {
        var (body, _) = await RunInvoicesFetchAsync(
            InvoiceCaller(),
            new[] { InvoiceRowWithDetail("No status", status: null), InvoiceRowWithDetail("Garbled status", status: "In Review") },
            InvoiceHidingStub.NoneHidden().Seam, DetailAndStatusFetch);

        body.Entities.Should().HaveCount(2).And.OnlyContain(r => r["sprk_reviewdetail"] == null);
    }

    [Fact(DisplayName = "082c-2 fix round 3 (U1): the projection touches only the invoices module - a row of any other table is returned as it is")]
    public void ReviewDetailProjection_AppliesOnlyToInvoices()
    {
        ExternalInvoiceReviewDetail.Applies("sprk_invoice").Should().BeTrue();
        foreach (var other in new[] { "sprk_document", "sprk_project", "sprk_matter", "sprk_workassignment", null })
        {
            ExternalInvoiceReviewDetail.Applies(other).Should().BeFalse(other);
            ExternalInvoiceReviewDetail.RequiredAttributes(other).Should().BeEmpty();
        }

        var withoutColumn = InvoiceRow("Plain", project: RecordA);
        ExternalInvoiceReviewDetail.Project(withoutColumn).Should().BeSameAs(withoutColumn, "a row that does not carry the column is untouched");
    }

    // ---- 082c-2 fix round 4 (R4-1): the review detail is readable but nulled outside In Review, so it cannot be a filter or a sort key ----
    //
    // A condition on sprk_reviewdetail (attribute= or valueof=) or an order on it would let a partner select exactly the invoices that carry a
    // stale label (value 659490002 outside In Review) although the read nulls it. The invoices module refuses all three; reading the column as a
    // plain attribute is unchanged; no other module is affected.

    private async Task<(Microsoft.AspNetCore.Http.IResult Result, bool Executed)> RunInvoicesFetchRawAsync(string fetchXml)
    {
        var executed = false;
        var data = _fixture.Data.NewService();
        var result = await ExternalModuleDataEndpoints.ExecuteScopedFetchCoreAsync(
            new FetchRequestDto("sprk_invoice", fetchXml, PagingCookie: null),
            InvoiceCaller(), Registry(), new FetchXmlEntityExtractor(),
            (request, _) =>
            {
                executed = true;
                return Task.FromResult(new FetchResponseDto(
                    ProjectThroughFetch(request.FetchXml, new[] { InvoiceRowWithDetail("Stale", 659490000) }), MoreRecords: false, PagingCookie: null));
            },
            data.GetNonSecureRootsAsync, data.NarrowDocumentsAsync, NullLogger.Instance, CancellationToken.None,
            data.GetLiveParentRootsAsync,
            InvoiceHidingStub.NoneHidden().Seam);
        return (result, executed);
    }

    private const string InvoiceFetchHead = "<fetch><entity name='sprk_invoice'><attribute name='sprk_invoiceid'/><attribute name='sprk_name'/><attribute name='sprk_project'/>";

    [Theory(DisplayName = "082c-2 fix round 4 (R4-1, must fire): the invoices fetch refuses a condition attribute, a condition valueof and an order naming the review detail, in any case")]
    [InlineData("<filter><condition attribute='sprk_reviewdetail' operator='eq' value='659490002'/></filter>")]
    [InlineData("<filter><condition attribute='SPRK_ReviewDetail' operator='eq' value='659490002'/></filter>")]
    [InlineData("<filter><condition attribute='sprk_reviewdetail' operator='in'><value>659490002</value></condition></filter>")]
    [InlineData("<filter><condition attribute='sprk_name' operator='eq' valueof='sprk_reviewdetail'/></filter>")]
    [InlineData("<filter><condition attribute='sprk_name' operator='eq' valueof='Sprk_ReviewDetail'/></filter>")]
    [InlineData("<order attribute='sprk_reviewdetail' descending='false'/>")]
    [InlineData("<order attribute='SPRK_REVIEWDETAIL' descending='true'/>")]
    public async Task InvoicesModuleFetch_FilterOrOrderOnTheReviewDetail_IsRefusedAsColumnNotPermitted(string clause)
    {
        var (result, executed) = await RunInvoicesFetchRawAsync(InvoiceFetchHead + "<attribute name='sprk_reviewdetail'/>" + clause + "</entity></fetch>");

        var problem = result.Should().BeOfType<Microsoft.AspNetCore.Http.HttpResults.ProblemHttpResult>().Subject;
        problem.StatusCode.Should().Be(400);
        problem.ProblemDetails.Extensions["errorCode"].Should().Be(ExternalModuleDataEndpoints.ErrorFetchXmlColumnNotPermitted);
        executed.Should().BeFalse("the guard refuses before any read");
    }

    [Theory(DisplayName = "082c-2 fix round 4 (R4-1, must not fire): the review detail as a plain attribute is still returned, and statuscode can still be filtered and sorted on")]
    [InlineData("<attribute name='sprk_reviewdetail'/><attribute name='statuscode'/><filter><condition attribute='statuscode' operator='eq' value='659490000'/></filter><order attribute='statuscode'/>")]
    [InlineData("<attribute name='sprk_reviewdetail'/><attribute name='statuscode'/><filter><condition attribute='statuscode' operator='eq' valueof='statuscode'/></filter>")]
    [InlineData("<attribute name='sprk_reviewdetail'/><attribute name='statuscode'/>")]
    public async Task InvoicesModuleFetch_PlainReviewDetailAttribute_AndAFilterOnStatus_AreStillAllowed(string clause)
    {
        var (result, executed) = await RunInvoicesFetchRawAsync(InvoiceFetchHead + clause + "</entity></fetch>");

        var body = result.Should().BeOfType<Ok<FetchResponseDto>>().Subject.Value!;
        executed.Should().BeTrue();
        var row = body.Entities.Should().ContainSingle().Subject;
        row.Should().ContainKey("sprk_reviewdetail").WhoseValue.Should().BeNull("the status is Approved, so the detail is nulled exactly as before");
    }

    [Fact(DisplayName = "082c-2 fix round 4 (R4-1, must not fire): another module's condition on one of its readable columns is unaffected, and only the invoice table has an unfilterable set")]
    public async Task DocumentsModuleFetch_ConditionAndOrderOnAReadableColumn_AreStillAllowed()
    {
        var caller = PrincipalWith(projects: new[] { CallerProjectAccess.FromLevel(RecordA, ExternalAccessLevel.ViewOnly) });
        var fetch = "<fetch><entity name='sprk_document'><attribute name='sprk_documentid'/><attribute name='sprk_documentname'/><attribute name='sprk_project'/>"
                    + "<filter><condition attribute='sprk_documentname' operator='like' value='A%'/></filter><order attribute='sprk_documentname'/></entity></fetch>";

        var (body, _) = await RunDocumentsFetchAsync(caller, fetch, new[] { DocRow("A doc", project: RecordA) });

        body.Entities.Select(r => r["sprk_documentname"]).Should().Equal("A doc");
        ExternalInvoiceReviewDetail.UnfilterableColumns("sprk_invoice").Should().BeEquivalentTo(new[] { "sprk_reviewdetail" });
        foreach (var other in new[] { "sprk_document", "sprk_project", "sprk_matter", "sprk_workassignment", null })
        {
            ExternalInvoiceReviewDetail.UnfilterableColumns(other).Should().BeNull(other);
        }
    }

    // The single-record read. The production invoices module refuses the single-record route at the Tier-2 gate (an invoice id is never in the
    // matter / project sets it is scoped by, so GetScopedRecordCoreAsync answers 403), so a test module that admits the record drives the path.

    private static readonly Guid RecordInvoice = Guid.Parse("a0390000-0000-4000-8000-0000000000c1");

    private static ExternalModuleRegistry RecordRegistry(string entity = "sprk_invoice")
    {
        var registry = new ExternalModuleRegistry();
        registry.Register(new ExternalModuleDescriptor
        {
            Name = "invoices-test",
            RecordEntity = entity,
            RecordIdAttribute = entity + "id",
            AccessibleRecordIds = p => p.GetAccessibleMatterIds(),
            PrimaryNameAttribute = "sprk_name",
            ReadableColumns = new HashSet<string> { entity + "id", "sprk_name", "statuscode", "sprk_reviewdetail" },
        });
        return registry;
    }

    private static async Task<(IReadOnlyDictionary<string, object?> Body, string[]? ReadSelect)> ReadInvoiceRecordAsync(
        string? select, IReadOnlyDictionary<string, object?> stored, string entity = "sprk_invoice")
    {
        string[]? readSelect = null;
        var caller = PrincipalWith(matters: new Dictionary<Guid, AccessRights> { [RecordInvoice] = AccessRights.Read });

        var result = await ExternalModuleDataEndpoints.GetScopedRecordCoreAsync(
            entity, RecordInvoice, select, caller, RecordRegistry(entity),
            (_, _, columns, _) =>
            {
                readSelect = columns;
                // The double reads what it is asked for, as RecordService does.
                var asked = columns is null ? null : new HashSet<string>(columns, StringComparer.OrdinalIgnoreCase);
                return Task.FromResult<IReadOnlyDictionary<string, object?>>(
                    stored.Where(kv => asked is null || asked.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value));
            },
            NullLogger.Instance, CancellationToken.None);

        return (result.Should().BeOfType<Ok<IReadOnlyDictionary<string, object?>>>().Subject.Value!, readSelect);
    }

    private static IReadOnlyDictionary<string, object?> StoredInvoice(int status) => new Dictionary<string, object?>
    {
        ["sprk_invoiceid"] = RecordInvoice,
        ["sprk_name"] = "INV-1",
        ["statuscode"] = status,
        ["sprk_reviewdetail"] = new Microsoft.Xrm.Sdk.OptionSetValue(659490002),
    };

    [Fact(DisplayName = "082c-2 fix round 3 (U1, must fire): the single-record read returns the review detail null when the invoice is not In Review")]
    public async Task InvoiceRecordRead_ReviewDetail_IsNullOutsideInReview()
    {
        var (body, _) = await ReadInvoiceRecordAsync("sprk_name,statuscode,sprk_reviewdetail", StoredInvoice(InvoiceStatusCodes.Approved));

        body.Should().ContainKey("sprk_reviewdetail").WhoseValue.Should().BeNull();
        body["statuscode"].Should().Be(InvoiceStatusCodes.Approved);
    }

    [Fact(DisplayName = "082c-2 fix round 3 (U1, positive control): the single-record read returns the review detail while the invoice is In Review")]
    public async Task InvoiceRecordRead_ReviewDetail_IsReturnedWhileInReview()
    {
        var (body, _) = await ReadInvoiceRecordAsync("sprk_name,statuscode,sprk_reviewdetail", StoredInvoice(InvoiceStatusCodes.InReview));

        ((Microsoft.Xrm.Sdk.OptionSetValue)body["sprk_reviewdetail"]!).Value.Should().Be(659490002);
    }

    [Theory(DisplayName = "082c-2 fix round 3 (U1): the single-record read of the detail without the status reads the status too, judges on it, and does not return it")]
    [InlineData(InvoiceStatusCodes.Approved, false)]
    [InlineData(InvoiceStatusCodes.InReview, true)]
    public async Task InvoiceRecordRead_DetailWithoutStatus_IsJudgedOnTheRealStatus_AndTheStatusIsNotReturned(int status, bool returned)
    {
        var (body, readSelect) = await ReadInvoiceRecordAsync("sprk_name,sprk_reviewdetail", StoredInvoice(status));

        readSelect.Should().Contain("statuscode");
        body.Keys.Should().NotContain("statuscode");
        (body.TryGetValue("sprk_reviewdetail", out var value) && value is not null).Should().Be(returned);
    }

    [Fact(DisplayName = "082c-2 fix round 3 (U1): a record read of another entity is not touched (no status added to the read, the row as it is)")]
    public async Task RecordRead_OfAnotherEntity_IsUntouched()
    {
        var stored = new Dictionary<string, object?> { ["sprk_invoiceid"] = RecordInvoice, ["sprk_name"] = "Other", ["sprk_reviewdetail"] = new Microsoft.Xrm.Sdk.OptionSetValue(1) };

        var (body, readSelect) = await ReadInvoiceRecordAsync("sprk_name,sprk_reviewdetail", stored, entity: "sprk_matter");

        readSelect.Should().Equal("sprk_name", "sprk_reviewdetail");
        body["sprk_reviewdetail"].Should().NotBeNull();
    }

    // =====================================================================
    // Helpers
    // =====================================================================

    /// <summary><see cref="Hidden"/> as a SECURE project, matter and work assignment (option B's must-fire case).</summary>
    private void SeedHiddenAsSecure()
    {
        foreach (var root in new[] { ExternalGrantRootType.Project, ExternalGrantRootType.Matter, ExternalGrantRootType.WorkAssignment })
            _fixture.Data.AddSecureRoot(root, Hidden);
    }

    private static string OtherSegment(string segment) => segment == "matters" ? "projects" : "matters";

    private static ExternalGrantRootType RootOf(string segment) => segment switch
    {
        "projects" => ExternalGrantRootType.Project,
        "matters" => ExternalGrantRootType.Matter,
        _ => ExternalGrantRootType.WorkAssignment,
    };

    /// <summary>Seeds an event, to-do or document filed to <paramref name="segment"/>'s <paramref name="record"/>, and also
    /// to <paramref name="otherSegment"/>'s <paramref name="otherRecord"/> when given (a typed link for a document).</summary>
    private string AddRow(string kind, string segment, Guid record, string name, string? otherSegment = null, Guid? otherRecord = null)
    {
        Guid? project = otherSegment == "projects" ? otherRecord : null;
        Guid? matter = otherSegment == "matters" ? otherRecord : null;
        Guid? workAssignment = otherSegment == "workassignments" ? otherRecord : null;
        return kind switch
        {
            "events" => _fixture.Data.Add(segment, record, name, project, matter, workAssignment),
            "todos" => _fixture.Data.AddTodo(segment, record, name, project, matter, workAssignment),
            _ => otherSegment is null
                ? _fixture.Data.AddDocument(segment, record, name)
                : _fixture.Data.AddDocument(segment, record, name, OtherThan(otherSegment, otherRecord!.Value)),
        };
    }

    /// <summary>A row whose matter lookup is present but not a GUID.</summary>
    private string AddMalformedMatterRow(string kind, string segment, Guid record, string name) => kind switch
    {
        "events" => _fixture.Data.Add(segment, record, name, rawMatterLookup: "not-a-guid"),
        "todos" => _fixture.Data.AddTodo(segment, record, name, rawMatterLookup: "not-a-guid"),
        _ => _fixture.Data.AddDocumentRaw(segment, record, name, ("_sprk_matter_value", "not-a-guid")),
    };

    // =====================================================================
    // D-57 (#3734, owner 2026-12-05; uac-r2 ruling 2026-12-05): the documents module (grid 3af4102c) also lists the documents of
    // the caller's OWN service requests, exactly as GET /servicerequests/{id}/documents lists them for that caller, never more.
    // The route runs through the real host; the module through the real pipeline over the SAME FakeDataverse (its request read,
    // invoice decision, secure flags, live parents, narrowing and ancestor chain are the production reads).
    // =====================================================================

    private static readonly Guid OwnRequest = Guid.Parse("d5700000-0000-4000-8000-000000000001");
    private static readonly Guid OtherContactsRequest = Guid.Parse("d5700000-0000-4000-8000-000000000002");
    private static readonly Guid OtherContact = Guid.Parse("d5700000-0000-4000-8000-0000000000c2");
    private static readonly Guid RequestInvoice = Guid.Parse("d5700000-0000-4000-8000-0000000000a1");

    /// <summary>Grid 3af4102c's FetchXML shape: the typed roots, not the request column (the server projects that).</summary>
    private const string DocumentsGridFetch =
        "<fetch><entity name='sprk_document'><attribute name='sprk_documentid'/><attribute name='sprk_documentname'/>"
        + "<attribute name='sprk_project'/><attribute name='sprk_matter'/><attribute name='sprk_workassignment'/></entity></fetch>";

    /// <summary>
    /// The cases of the parity table. Must fire: "own", and the linked systemuser whose role holds the route's ceiling (the
    /// control). Every other one must not fire.
    /// </summary>
    public static TheoryData<string> RequestPathCases => new()
    {
        "own", "another-contacts-request", "partner-switch-off", "below-the-ceiling", "also-on-a-secure-root",
        "restricted", "request-invoice-hidden", "parent-chain-unreadable",
        // D-57 review F4: filed on an unreadable secure root through a related twin, and through a live parent.
        "also-on-a-secure-root-through-a-twin", "also-on-a-secure-root-through-a-live-parent",
        // D-57 review F1: a systemuser reading the secure matter only through its linked WorkforceHome contact.
        "linked-systemuser-role-below-the-route-ceiling", "linked-systemuser-role-holds-the-route-ceiling",
    };

    /// <summary>The parity cases the route and the module list the document in; every other one lists nothing.</summary>
    private static readonly HashSet<string> RequestPathMustFire = new() { "own", "linked-systemuser-role-holds-the-route-ceiling" };

    /// <summary>The parity cases whose empty answer is a DECISION, so the list must not say "may be incomplete".</summary>
    private static readonly HashSet<string> RequestPathDecidedEmpty = new()
    {
        "another-contacts-request", "partner-switch-off", "below-the-ceiling",
    };

    /// <summary>
    /// D-57 gate K (uac-r2): the parity cases whose empty answer may hide rows the route would list, so the list says "may be
    /// incomplete": the request path dropped for a linked systemuser (its route binding would drop the linked contact's term).
    /// </summary>
    private static readonly HashSet<string> RequestPathTruncatedEmpty = new() { "linked-systemuser-role-below-the-route-ceiling" };

    [Theory]
    [MemberData(nameof(RequestPathCases))]
    public async Task DocumentsModuleFetch_RequestPath_AdmitsExactlyWhatTheServiceRequestDocumentsRouteLists(string @case)
    {
        var (caller, request, rows, hiding) = ArrangeRequestCase(@case);
        try
        {
            _fixture.Principal = caller;
            _fixture.InvoiceHiding = hiding;
            var routeIds = await ServiceRequestRouteIdsAsync(request);

            var (body, _) = await RunRequestDocumentsFetchAsync(caller, rows, hiding.Seam);

            var moduleIds = body.Entities.Select(r => r["sprk_documentid"]!.ToString()!.ToLowerInvariant()).ToList();
            moduleIds.Should().BeEquivalentTo(routeIds.Select(id => id.ToLowerInvariant()), "parity with GET /servicerequests/{id}/documents");
            if (RequestPathMustFire.Contains(@case))
                moduleIds.Should().ContainSingle($"must fire: {@case}");
            else
                moduleIds.Should().BeEmpty($"must not fire: {@case}");
            if (RequestPathDecidedEmpty.Contains(@case))
                body.Truncated.Should().BeFalse($"{@case} is a decision, not a fault");
            if (RequestPathTruncatedEmpty.Contains(@case))
                body.Truncated.Should().BeTrue($"{@case} drops the request path: the list must say it may be incomplete");
        }
        finally
        {
            _fixture.WorkforceCeiling.Reset();
        }
    }

    [Fact]
    public async Task DocumentsModuleFetch_AWorkforceRequester_SeesTheirOwnRequestsDocument_WithTheRequestLink()
    {
        _fixture.Data.AddServiceRequest(OwnRequest, CallerContact);
        var (id, row) = SeedRequestDocument(OwnRequest, "Own request document");

        var (body, executed) = await RunRequestDocumentsFetchAsync(WorkforceRequester(), new[] { row }, InvoiceHidingStub.NoneHidden().Seam);

        var returned = body.Entities.Should().ContainSingle().Subject;
        returned["sprk_documentid"].Should().Be(Guid.Parse(id));
        returned["sprk_relatedservicerequest"].Should().Be(OwnRequest, "the SPA opens the row through the request's own routes");
        body.Truncated.Should().BeFalse();
        executed.Should().Contain("attribute=\"sprk_relatedservicerequest\" operator=\"in\"").And.Contain(OwnRequest.ToString());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DocumentsModuleFetch_ACiamPartnerRequester_SeesTheirRequestsDocument_OnlyWithThePartnerSwitchOn(bool switchOn)
    {
        _fixture.Data.AddServiceRequest(OwnRequest, CallerContact);
        var (_, row) = SeedRequestDocument(OwnRequest, "Partner request document");
        var registry = Registry(partnerServiceRequests: switchOn);

        var (body, _) = await RunRequestDocumentsFetchAsync(
            PrincipalWith(), new[] { row }, InvoiceHidingStub.NoneHidden().Seam, registry);

        body.Entities.Should().HaveCount(switchOn ? 1 : 0);
        body.Truncated.Should().BeFalse("a partner the switch excludes is a decision, not a fault");
    }

    [Fact]
    public async Task DocumentsModuleFetch_ARowOnTheCallersMatterNamingAnotherContactsRequest_IsListedWithoutTheRequestLink()
    {
        // Read-only and never more: the request column is returned only when it names one of the caller's own admitted requests.
        _fixture.Data.AddServiceRequest(OwnRequest, CallerContact);
        _fixture.Data.AddServiceRequest(OtherContactsRequest, OtherContact);
        var caller = WorkforceRequester(matter: RecordB);
        var row = (Dictionary<string, object?>)DocRow("Matter document", matter: RecordB, extra: ("sprk_relatedservicerequest", OtherContactsRequest));
        row["sprk_documentid"] = Guid.NewGuid();
        row["@formattedValues"] = new Dictionary<string, string> { ["sprk_relatedservicerequest"] = "Someone else's request" };

        var (body, _) = await RunRequestDocumentsFetchAsync(caller, new[] { row }, InvoiceHidingStub.NoneHidden().Seam);

        var returned = body.Entities.Should().ContainSingle().Subject;
        returned.Keys.Should().NotContain("sprk_relatedservicerequest");
        returned.Keys.Should().NotContain("@formattedValues");
    }

    [Fact]
    public async Task ResolveCallerServiceRequestIds_ARequestLinkedToAnInvoiceTheCallerCannotSee_AdmitsNone_AndAFaultedDecisionSaysTruncated()
    {
        // The route's own request-level invoice gate (RightsForServiceRequestAsync → GetServiceRequestInvoiceLinksAsync +
        // DecideInvoiceLinkedRowAsync), isolated from the documents' ancestor chain.
        _fixture.Data.AddServiceRequest(OwnRequest, CallerContact, invoice: RequestInvoice);
        _fixture.Data.AddServiceRequest(OtherContactsRequest, CallerContact);
        var registry = Registry();
        var service = _fixture.Data.NewService();

        async Task<PerRequestScopeIds> ResolveAsync(InvoiceHidingStub hiding) =>
            await ExternalModuleDataEndpoints.ResolveCallerServiceRequestIdsAsync(
                WorkforceRequester(), registry, _fixture.WorkforceCeiling, service.GetServiceRequestsRequestedByAsync, hiding.Seam,
                NullLogger.Instance, CancellationToken.None);

        var hidden = await ResolveAsync(InvoiceHidingStub.Hiding(RequestInvoice));
        hidden.Ids.Should().BeEquivalentTo(new[] { OtherContactsRequest });
        hidden.Truncated.Should().BeFalse("a decided 'not visible' is an answer");

        var visible = await ResolveAsync(InvoiceHidingStub.NoneHidden());
        visible.Ids.Should().BeEquivalentTo(new[] { OwnRequest, OtherContactsRequest });

        var faulted = await ResolveAsync(InvoiceHidingStub.Faulting());
        faulted.Ids.Should().BeEquivalentTo(new[] { OtherContactsRequest });
        faulted.Truncated.Should().BeTrue("a decision that could not be made must not read as 'no request documents'");
    }

    [Fact]
    public async Task DocumentsModuleFetch_TheRequestReadFaults_NoRequestRows_TruncatedAndLogged_ThePmwRowsStillReturn()
    {
        _fixture.Data.AddServiceRequest(OwnRequest, CallerContact);
        var (_, requestRow) = SeedRequestDocument(OwnRequest, "Request document");
        var matterRow = (Dictionary<string, object?>)DocRow("Matter document", matter: RecordB);
        matterRow["sprk_documentid"] = Guid.NewGuid();
        var registry = Registry();
        var logs = new ExternalRecordDocumentRoutesTests.CapturingLoggerProvider();
        var logger = logs.CreateLogger("test");
        var resolver = ExternalModuleDataEndpoints.PerRequestScope(
            registry, _fixture.WorkforceCeiling,
            (_, _) => throw new ExternalDataService.DataverseUnavailableException("the request read failed (test)"),
            InvoiceHidingStub.NoneHidden().Seam, logger);

        var (body, _) = await RunRequestDocumentsFetchAsync(
            WorkforceRequester(matter: RecordB), new IReadOnlyDictionary<string, object?>[] { requestRow, matterRow },
            InvoiceHidingStub.NoneHidden().Seam, registry, resolver, logger);

        body.Entities.Select(r => r["sprk_documentname"]).Should().Equal("Matter document");
        body.Truncated.Should().BeTrue("the SPA shows its 'list may be incomplete' notice");
        var entry = logs.Entries.Should().ContainSingle(e => e.Level == LogLevel.Error && e.Message.Contains("sprk_relatedservicerequest")).Subject;
        entry.Message.Should().NotContain(CallerContact.ToString()).And.NotContain(WorkforceRequester().Email);
    }

    [Fact]
    public async Task DocumentsModuleFetch_DataverseFailsTheRequestRead_NoRequestRows_Truncated_TheProjectMatterAndWorkAssignmentRowsStillReturn()
    {
        // D-57 review F4: the production shape of a fault. GetServiceRequestsRequestedByAsync does not throw on a Dataverse fault; the
        // read comes back EMPTY and truncated, so only the truncated flag tells the list it may be incomplete.
        var workAssignment = Guid.Parse("d5700000-0000-4000-8000-0000000000f1");
        _fixture.Data.AddServiceRequest(OwnRequest, CallerContact);
        var (_, requestRow) = SeedRequestDocument(OwnRequest, "Request document");
        var rows = new List<IReadOnlyDictionary<string, object?>> { requestRow };
        foreach (var (name, project, matter, wa) in new (string, Guid?, Guid?, Guid?)[]
                 {
                     ("Project document", RecordA, null, null), ("Matter document", null, RecordB, null), ("Work assignment document", null, null, workAssignment),
                 })
        {
            var row = (Dictionary<string, object?>)DocRow(name, project: project, matter: matter, workAssignment: wa);
            row["sprk_documentid"] = Guid.NewGuid();
            rows.Add(row);
        }

        _fixture.Data.LookupReadFaults["sprk_servicerequests"] = HttpStatusCode.ServiceUnavailable;

        var (body, executed) = await RunRequestDocumentsFetchAsync(
            WorkforceRequester(matter: RecordB, project: RecordA, workAssignment: workAssignment), rows, InvoiceHidingStub.NoneHidden().Seam);

        _fixture.Data.Urls.Should().Contain(u => u.Contains("/sprk_servicerequests?", StringComparison.Ordinal), "the request read was sent and failed");
        body.Entities.Select(r => r["sprk_documentname"]).Should().BeEquivalentTo(new[] { "Project document", "Matter document", "Work assignment document" });
        body.Truncated.Should().BeTrue("a failed request read must not read as 'no request documents'");
        executed.Should().NotContain("attribute=\"sprk_relatedservicerequest\" operator=\"in\"");
    }

    [Fact]
    public async Task DocumentsModuleFetch_TheCallerCancels_DuringTheRequestRead_IsRethrown_NotLoggedAsAFault()
    {
        // D-57 review F4: a cancelled request is the caller going away, not a fault: rethrown, nothing logged as an error, no
        // truncated answer.
        _fixture.Data.AddServiceRequest(OwnRequest, CallerContact);
        var (_, row) = SeedRequestDocument(OwnRequest, "Request document");
        var registry = Registry();
        var logs = new ExternalRecordDocumentRoutesTests.CapturingLoggerProvider();
        var logger = logs.CreateLogger("test");
        var service = _fixture.Data.NewService();
        var resolver = ExternalModuleDataEndpoints.PerRequestScope(
            registry, _fixture.WorkforceCeiling, service.GetServiceRequestsRequestedByAsync, InvoiceHidingStub.NoneHidden().Seam, logger);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        var act = () => RunRequestDocumentsFetchAsync(
            WorkforceRequester(), new[] { row }, InvoiceHidingStub.NoneHidden().Seam, registry, resolver, logger, cancelled.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        logs.Entries.Should().NotContain(e => e.Level >= LogLevel.Warning, "a cancelled request is not a fault and says nothing truncated");
    }

    [Fact]
    public async Task DocumentsModuleFetch_ManyOwnRequests_InjectChunkedInConditions()
    {
        var ids = Enumerable.Range(1, Tier2ScopeFilterInjector.MaxValuesPerInCondition + 1).Select(_ => Guid.NewGuid()).ToHashSet();
        PerRequestScopeResolver resolver = (_, _, _) => Task.FromResult(new PerRequestScopeIds(ids, Truncated: false));

        var (_, executed) = await RunRequestDocumentsFetchAsync(
            WorkforceRequester(), Array.Empty<IReadOnlyDictionary<string, object?>>(), InvoiceHidingStub.NoneHidden().Seam, resolver: resolver);

        System.Text.RegularExpressions.Regex.Matches(executed, "attribute=\"sprk_relatedservicerequest\" operator=\"in\"").Count
            .Should().Be(2);
        foreach (var id in ids)
            executed.Should().Contain(id.ToString());
    }

    // =====================================================================
    // D-57 gate F4 (uac-r2): a row admitted ONLY through the request dimension carries no column value GET
    // /servicerequests/{id}/documents would not show that caller: no link to an internal record the caller does not hold, no root
    // name, no creator name (the route returns the creator ids only), no file type or modified date. A row also admitted through
    // a project, matter or work assignment is unchanged.
    // =====================================================================

    private static readonly Guid InternalRoot = Guid.Parse("d5700000-0000-4000-8000-0000000000b1");
    private static readonly Guid InternalUploader = Guid.Parse("d5700000-0000-4000-8000-0000000000b2");
    private const string InternalRootName = "Internal root record F4-name";
    private const string InternalUploaderName = "Internal uploader F4-name";

    /// <summary>Grid 3af4102c's columns with the creator stamps, file type and modified date the module also returns.</summary>
    private const string DocumentsGridFetchWithCreators =
        "<fetch><entity name='sprk_document'><attribute name='sprk_documentid'/><attribute name='sprk_documentname'/>"
        + "<attribute name='sprk_documenttype'/><attribute name='createdon'/><attribute name='modifiedon'/><attribute name='sprk_filetype'/>"
        + "<attribute name='sprk_project'/><attribute name='sprk_matter'/><attribute name='sprk_workassignment'/>"
        + "<attribute name='sprk_createdbyperson'/><attribute name='sprk_createdbycontact'/></entity></fetch>";

    public static TheoryData<string> RequestOnlyRootColumns => new() { "sprk_matter", "sprk_project", "sprk_workassignment" };

    [Theory]
    [MemberData(nameof(RequestOnlyRootColumns))]
    public async Task DocumentsModuleFetch_ARequestOnlyRowAlsoFiledUnderAnUnheldInternalRoot_ReturnsNoRootLinkAndNoName(string rootColumn)
    {
        _fixture.Data.AddServiceRequest(OwnRequest, CallerContact);
        var row = SeedRequestDocumentFiledUnder(rootColumn);
        var caller = WorkforceRequester();
        _fixture.Principal = caller;
        var routeIds = await ServiceRequestRouteIdsAsync(OwnRequest);

        var (body, _) = await RunRequestDocumentsFetchAsync(
            caller, new[] { row }, InvoiceHidingStub.NoneHidden().Seam, fetchXml: DocumentsGridFetchWithCreators);

        var returned = body.Entities.Should().ContainSingle("the route lists it too").Subject;
        routeIds.Select(Guid.Parse).Should().Equal((Guid)returned["sprk_documentid"]!);
        returned.Keys.Should().NotContain(k => k == rootColumn || k == "sprk_filetype" || k == "modifiedon", "the route returns none of them");
        returned["sprk_relatedservicerequest"].Should().Be(OwnRequest);
        var creator = returned["sprk_createdbyperson"].Should().BeOfType<Microsoft.Xrm.Sdk.EntityReference>().Subject;
        creator.Id.Should().Be(InternalUploader, "the route returns the creator ids");
        creator.Name.Should().BeNull("the route never returns a creator name");
        var formatted = returned.TryGetValue("@formattedValues", out var raw) ? (IReadOnlyDictionary<string, string>)raw! : new Dictionary<string, string>();
        formatted.Keys.Should().NotContain(k => k == rootColumn || k == "sprk_createdbyperson" || k == "sprk_createdbycontact" || k == "modifiedon" || k == "sprk_filetype");

        var payload = System.Text.Json.JsonSerializer.Serialize(body, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        payload.Should().NotContain(InternalRootName).And.NotContain(InternalUploaderName).And.NotContain(InternalRoot.ToString());
    }

    [Theory]
    [MemberData(nameof(RequestOnlyRootColumns))]
    public async Task DocumentsModuleFetch_TheSameRowForACallerWhoHoldsTheRoot_IsReturnedUnchanged(string rootColumn)
    {
        // Must not fire: the row is admitted through the root's own dimension too, so it keeps today's columns and names.
        _fixture.Data.AddServiceRequest(OwnRequest, CallerContact);
        var row = SeedRequestDocumentFiledUnder(rootColumn);
        var caller = rootColumn switch
        {
            "sprk_matter" => WorkforceRequester(matter: InternalRoot),
            "sprk_project" => WorkforceRequester(project: InternalRoot),
            _ => WorkforceRequester(workAssignment: InternalRoot),
        };

        var (body, _) = await RunRequestDocumentsFetchAsync(
            caller, new[] { row }, InvoiceHidingStub.NoneHidden().Seam, fetchXml: DocumentsGridFetchWithCreators);

        var returned = body.Entities.Should().ContainSingle().Subject;
        returned[rootColumn].Should().BeOfType<Microsoft.Xrm.Sdk.EntityReference>().Which.Name.Should().Be(InternalRootName);
        returned["sprk_createdbyperson"].Should().BeOfType<Microsoft.Xrm.Sdk.EntityReference>().Which.Name.Should().Be(InternalUploaderName);
        returned["sprk_filetype"].Should().Be("PDF");
        ((IReadOnlyDictionary<string, string>)returned["@formattedValues"]!)[rootColumn].Should().Be(InternalRootName);
    }

    [Fact]
    public async Task DocumentsModuleFetch_ARowWithNoRequestLink_IsReturnedUnchanged()
    {
        // Must not fire: an ordinary matter document of a caller who holds the matter (no request dimension involved).
        _fixture.Data.AddServiceRequest(OwnRequest, CallerContact);
        _fixture.Data.AddOpenRoot(ExternalGrantRootType.Matter, RecordB);
        var row = (Dictionary<string, object?>)DocRow("Matter document", matter: RecordB);
        row["sprk_documentid"] = Guid.NewGuid();
        row["sprk_matter"] = new Microsoft.Xrm.Sdk.EntityReference("sprk_matter", RecordB) { Name = InternalRootName };
        row["sprk_createdbyperson"] = new Microsoft.Xrm.Sdk.EntityReference("systemuser", InternalUploader) { Name = InternalUploaderName };
        row["sprk_filetype"] = "PDF";
        row["@formattedValues"] = new Dictionary<string, string> { ["sprk_matter"] = InternalRootName, ["sprk_createdbyperson"] = InternalUploaderName };

        var (body, _) = await RunRequestDocumentsFetchAsync(
            WorkforceRequester(matter: RecordB), new[] { row }, InvoiceHidingStub.NoneHidden().Seam, fetchXml: DocumentsGridFetchWithCreators);

        var returned = body.Entities.Should().ContainSingle().Subject;
        returned["sprk_matter"].Should().BeSameAs(row["sprk_matter"]);
        returned["sprk_createdbyperson"].Should().BeSameAs(row["sprk_createdbyperson"]);
        returned["sprk_filetype"].Should().Be("PDF");
        ((IReadOnlyDictionary<string, string>)returned["@formattedValues"]!).Should().BeEquivalentTo(
            new Dictionary<string, string> { ["sprk_matter"] = InternalRootName, ["sprk_createdbyperson"] = InternalUploaderName });
    }

    /// <summary>
    /// A document on <see cref="OwnRequest"/> that staff also filed under the ordinary (not secure) internal record
    /// <see cref="InternalRoot"/> through <paramref name="rootColumn"/>, uploaded by <see cref="InternalUploader"/>; the module row
    /// carries the lookups as the SDK does (entity references with names, and their display values).
    /// </summary>
    private IReadOnlyDictionary<string, object?> SeedRequestDocumentFiledUnder(string rootColumn)
    {
        var (rootType, entity) = rootColumn switch
        {
            "sprk_matter" => (ExternalGrantRootType.Matter, "sprk_matter"),
            "sprk_project" => (ExternalGrantRootType.Project, "sprk_project"),
            _ => (ExternalGrantRootType.WorkAssignment, "sprk_workassignment"),
        };
        _fixture.Data.AddOpenRoot(rootType, InternalRoot);
        var (_, seeded) = rootColumn switch
        {
            "sprk_matter" => SeedRequestDocument(OwnRequest, "Request document F4", matter: InternalRoot, createdByPerson: InternalUploader),
            "sprk_project" => SeedRequestDocument(OwnRequest, "Request document F4", project: InternalRoot, createdByPerson: InternalUploader),
            _ => SeedRequestDocument(OwnRequest, "Request document F4", workAssignment: InternalRoot, createdByPerson: InternalUploader),
        };
        var row = new Dictionary<string, object?>(seeded, StringComparer.OrdinalIgnoreCase)
        {
            [rootColumn] = new Microsoft.Xrm.Sdk.EntityReference(entity, InternalRoot) { Name = InternalRootName },
            ["sprk_createdbyperson"] = new Microsoft.Xrm.Sdk.EntityReference("systemuser", InternalUploader) { Name = InternalUploaderName },
            ["sprk_filetype"] = "PDF",
            ["modifiedon"] = new DateTime(2026, 11, 30, 9, 0, 0, DateTimeKind.Utc),
            ["@formattedValues"] = new Dictionary<string, string>
            {
                [rootColumn] = InternalRootName,
                ["sprk_createdbyperson"] = InternalUploaderName,
                ["sprk_filetype"] = "PDF",
                ["modifiedon"] = "11/30/2026 9:00 AM",
            },
        };
        return row;
    }

    private static readonly Guid LinkedMatter = Guid.Parse("d5700000-0000-4000-8000-0000000000e1");
    private static readonly Guid SecureEvent = Guid.Parse("d5700000-0000-4000-8000-0000000000e2");

    private (CallerPrincipal Caller, Guid Request, IReadOnlyList<IReadOnlyDictionary<string, object?>> Rows, InvoiceHidingStub Hiding)
        ArrangeRequestCase(string @case)
    {
        var caller = @case switch
        {
            "partner-switch-off" => PrincipalWith(),
            "linked-systemuser-role-below-the-route-ceiling" or "linked-systemuser-role-holds-the-route-ceiling" => LinkedSystemUser(),
            _ => WorkforceRequester(),
        };
        var request = @case == "another-contacts-request" ? OtherContactsRequest : OwnRequest;
        _fixture.Data.AddServiceRequest(OwnRequest, CallerContact, invoice: @case == "request-invoice-hidden" ? RequestInvoice : null);
        _fixture.Data.AddServiceRequest(OtherContactsRequest, OtherContact);
        var hiding = @case == "request-invoice-hidden" ? InvoiceHidingStub.Hiding(RequestInvoice) : InvoiceHidingStub.NoneHidden();
        if (@case is "below-the-ceiling" or "linked-systemuser-role-below-the-route-ceiling")
        {
            // The role reads documents and matters (so the module's own bindings keep the linked term) but not service requests.
            _fixture.WorkforceCeiling.Ceiling = Sprk.Bff.Api.Services.Dataverse.Privileges.WorkforceRoleCeiling.Available(
                Sprk.Bff.Api.Tests.AccessControl.WorkforceCeilingDouble.OwnerPrerequisite
                    .Where(p => p.Key != "sprk_servicerequest").ToDictionary(p => p.Key, p => p.Value));
        }

        if (@case is "also-on-a-secure-root" or "also-on-a-secure-root-through-a-twin" or "also-on-a-secure-root-through-a-live-parent")
            _fixture.Data.AddSecureRoot(ExternalGrantRootType.Matter, Hidden);
        if (@case == "also-on-a-secure-root-through-a-live-parent")
            _fixture.Data.AddFilingRow("sprk_event", SecureEvent, ("sprk_regardingmatter", "sprk_matter", Hidden));
        if (@case.StartsWith("linked-systemuser", StringComparison.Ordinal))
            _fixture.Data.AddSecureRoot(ExternalGrantRootType.Matter, LinkedMatter);

        var (_, row) = @case switch
        {
            "also-on-a-secure-root" => SeedRequestDocument(request, "Also on a secure matter", matter: Hidden),
            "also-on-a-secure-root-through-a-twin" => SeedRequestDocument(request, "Also on a secure matter's twin", relatedMatter: Hidden),
            "also-on-a-secure-root-through-a-live-parent" =>
                SeedRequestDocument(request, "On an event under a secure matter", relatedEvent: SecureEvent),
            "linked-systemuser-role-below-the-route-ceiling" or "linked-systemuser-role-holds-the-route-ceiling" =>
                SeedRequestDocument(request, "Also on a matter read through the linked contact", relatedMatter: LinkedMatter),
            "restricted" => SeedRequestDocument(request, "Restricted", accessPermission: Sprk.Bff.Api.Services.Dataverse.InheritedAccessPermission.Restricted),
            "parent-chain-unreadable" => SeedRequestDocument(request, "Parent never comes back", parentDocument: Guid.NewGuid()),
            _ => SeedRequestDocument(request, "Request document"),
        };
        return (caller, request, new[] { row }, hiding);
    }

    /// <summary>
    /// Seeds one document filed to <paramref name="request"/> in the FakeDataverse (what the route reads), and returns the SAME
    /// seeded row as a module FetchXML row (what the grid's fetch returns; <see cref="ModuleRowOf"/>), so the two sides cannot drift.
    /// </summary>
    private (string Id, IReadOnlyDictionary<string, object?> Row) SeedRequestDocument(
        Guid request, string name, Guid? matter = null, Guid? parentDocument = null, int? accessPermission = null,
        Guid? relatedMatter = null, Guid? relatedEvent = null, Guid? project = null, Guid? workAssignment = null,
        Guid? createdByPerson = null)
    {
        var extra = new List<(string Column, Guid Value)>();
        if (matter is { } m) extra.Add(("_sprk_matter_value", m));
        if (project is { } pr) extra.Add(("_sprk_project_value", pr));
        if (workAssignment is { } wa) extra.Add(("_sprk_workassignment_value", wa));
        if (createdByPerson is { } cp) extra.Add(("_sprk_createdbyperson_value", cp));
        if (parentDocument is { } p) extra.Add(("_sprk_parentdocument_value", p));
        if (relatedMatter is { } rm) extra.Add(("_sprk_relatedmatter_value", rm));
        if (relatedEvent is { } ev) extra.Add(("_sprk_relatedevent_value", ev));
        var id = accessPermission is { } level
            ? _fixture.Data.AddDocumentRaw("servicerequests", request, name, (ExternalDocumentNarrowing.AccessPermissionField, level))
            : _fixture.Data.AddDocument("servicerequests", request, name, extra.ToArray());
        return (id, ModuleRowOf(id));
    }

    /// <summary>
    /// D-57 review F4: the FakeDataverse's stored document row as the SDK hands it to the module fetch: <c>_x_value</c> lookups as
    /// GUIDs under their logical names <c>x</c> (a value that is not a GUID is passed on unchanged), the key as a GUID, every other
    /// column as stored. Projected later through the executed FetchXML (<see cref="ProjectThroughFetch"/>).
    /// </summary>
    private IReadOnlyDictionary<string, object?> ModuleRowOf(string documentId)
    {
        var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase) { ["@logicalName"] = "sprk_document" };
        foreach (var (column, value) in _fixture.Data.StoredRow("sprk_documents", "sprk_documentid", documentId))
        {
            var lookup = System.Text.RegularExpressions.Regex.Match(column, "^_(\\w+)_value$");
            if (lookup.Success)
                row[lookup.Groups[1].Value] = value is string text && Guid.TryParse(text, out var target) ? target : value;
            else if (column == "sprk_documentid")
                row[column] = Guid.Parse((string)value!);
            else
                row[column] = value;
        }

        return row;
    }

    /// <summary>The ids <c>GET /servicerequests/{id}/documents</c> lists for the fixture's caller; a refusal lists none.</summary>
    private async Task<IReadOnlyList<string>> ServiceRequestRouteIdsAsync(Guid request)
    {
        using var client = _fixture.CreateAuthenticatedClient();
        using var response = await client.GetAsync($"/api/v1/external/servicerequests/{request}/documents");
        if (response.StatusCode == HttpStatusCode.Forbidden)
            return Array.Empty<string>();
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var doc = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("value").EnumerateArray().Select(v => v.GetProperty("sprk_documentid").GetString()!).ToList();
    }

    /// <summary>
    /// The real documents-module pipeline with the production request resolver over the FakeDataverse, on the principal the
    /// production handler hands it: the route filter's per-table binding of a linked contact's term (/fetch declares its ceiling
    /// in the handler), then <see cref="ExternalModuleDataEndpoints.WithWorkforceCeilingAsync"/> (deny, bind to the module's table).
    /// </summary>
    private async Task<(FetchResponseDto Body, string Executed)> RunRequestDocumentsFetchAsync(
        CallerPrincipal caller, IReadOnlyList<IReadOnlyDictionary<string, object?>> rows, ExternalInvoiceHiding? hiding,
        ExternalModuleRegistry? registry = null, PerRequestScopeResolver? resolver = null, ILogger? logger = null,
        CancellationToken ct = default, string? fetchXml = null)
    {
        registry ??= Registry();
        var service = _fixture.Data.NewService();
        resolver ??= ExternalModuleDataEndpoints.PerRequestScope(
            registry, _fixture.WorkforceCeiling, service.GetServiceRequestsRequestedByAsync, hiding, NullLogger.Instance);
        var executed = string.Empty;
        var handlerPrincipal = await WorkforceRoleCeilingGate.BindLinkedContactTermPerTableAsync(
            caller, _fixture.WorkforceCeiling, NullLogger.Instance, ct);
        var result = await ExternalModuleDataEndpoints.WithWorkforceCeilingAsync(
            "sprk_document", handlerPrincipal, registry, _fixture.WorkforceCeiling, NullLogger.Instance, ct,
            bound => ExternalModuleDataEndpoints.ExecuteScopedFetchCoreAsync(
                new FetchRequestDto("sprk_document", fetchXml ?? DocumentsGridFetch, PagingCookie: null), bound, registry, new FetchXmlEntityExtractor(),
                (request, _) =>
                {
                    executed = request.FetchXml;
                    return Task.FromResult(new FetchResponseDto(ProjectThroughFetch(request.FetchXml, rows), MoreRecords: false, PagingCookie: null));
                },
                service.GetNonSecureRootsAsync, service.NarrowDocumentsAsync, logger ?? NullLogger.Instance, ct,
                service.GetLiveParentRootsAsync, hiding, service.ReadModuleDocumentAncestorLinksAsync, resolver));
        return (result.Should().BeOfType<Ok<FetchResponseDto>>().Subject.Value!, executed);
    }

    /// <summary>A workforce contact (the requester), optionally holding Read on a project, a matter and a work assignment.</summary>
    private static CallerPrincipal WorkforceRequester(Guid? matter = null, Guid? project = null, Guid? workAssignment = null) => new()
    {
        Plane = CallerPrincipalPlane.Workforce,
        ContactId = CallerContact,
        Email = "workforce.requester@example.test",
        ProjectAccess = project is { } p
            ? new[] { CallerProjectAccess.FromLevel(p, ExternalAccessLevel.ViewOnly) }
            : Array.Empty<CallerProjectAccess>(),
        MatterAccess = matter is { } m ? new Dictionary<Guid, AccessRights> { [m] = AccessRights.Read } : new Dictionary<Guid, AccessRights>(),
        WorkAssignmentAccess = workAssignment is { } w
            ? new Dictionary<Guid, AccessRights> { [w] = AccessRights.Read }
            : new Dictionary<Guid, AccessRights>(),
    };

    /// <summary>
    /// D-57 review F1: a licensed user (systemuser) whose own contact requested <see cref="OwnRequest"/>, holding Read on the
    /// secure <see cref="LinkedMatter"/> ONLY through its A9-linked WorkforceHome contact's grant (#3154).
    /// </summary>
    private static CallerPrincipal LinkedSystemUser() => new()
    {
        Plane = CallerPrincipalPlane.Workforce,
        ContactId = CallerContact,
        SystemUserId = Guid.Parse("d5700000-0000-4000-8000-000000000051"),
        Email = "linked.user@example.test",
        ProjectAccess = Array.Empty<CallerProjectAccess>(),
        MatterAccess = new Dictionary<Guid, AccessRights> { [LinkedMatter] = AccessRights.Read },
        WorkAssignmentAccess = new Dictionary<Guid, AccessRights>(),
        LinkedContactOnlyRights = new Dictionary<(ExternalGrantRootType, Guid), AccessRights>
        {
            [(ExternalGrantRootType.Matter, LinkedMatter)] = AccessRights.Read,
        },
    };

    /// <summary>The ids the list route returned, through the real host.</summary>
    private async Task<IReadOnlyList<string>> ListIds(string kind, string segment)
    {
        using var client = _fixture.CreateAuthenticatedClient();
        var json = await client.GetStringAsync($"/api/v1/external/{segment}/{RecordA}/{kind}");
        var idProperty = kind switch { "events" => "sprk_eventid", "todos" => "sprk_todoid", _ => "sprk_documentid" };
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        return doc.RootElement.GetProperty("value").EnumerateArray()
            .Select(v => v.GetProperty(idProperty).GetString()!).ToList();
    }

    /// <summary><see cref="ListIds"/>, and the list's <c>truncated</c> flag (omitted from the JSON when false).</summary>
    private async Task<(IReadOnlyList<string> Ids, bool Truncated)> ListIdsAndTruncated(string kind, string segment)
    {
        using var client = _fixture.CreateAuthenticatedClient();
        var json = await client.GetStringAsync($"/api/v1/external/{segment}/{RecordA}/{kind}");
        var idProperty = kind switch { "events" => "sprk_eventid", "todos" => "sprk_todoid", _ => "sprk_documentid" };
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        var ids = doc.RootElement.GetProperty("value").EnumerateArray().Select(v => v.GetProperty(idProperty).GetString()!).ToList();
        var truncated = doc.RootElement.TryGetProperty("truncated", out var flag) && flag.GetBoolean();
        return (ids, truncated);
    }

    private static IReadOnlyDictionary<string, object?> DocRow(
        string name, Guid? project = null, Guid? matter = null, Guid? workAssignment = null,
        (string Column, object? Value)? extra = null)
    {
        var row = new Dictionary<string, object?>
        {
            ["@logicalName"] = "sprk_document",
            ["sprk_documentname"] = name,
            ["sprk_project"] = project,
            ["sprk_matter"] = matter,
            ["sprk_workassignment"] = workAssignment,
        };
        if (extra is { } e) row[e.Column] = e.Value;
        return row;
    }

    private static ExternalModuleRegistry Registry(bool partnerServiceRequests = false)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        // D-57: the partner switch (ExternalAccess:PartnerServiceRequestsEnabled), off by default as in production.
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ExternalAccess:PartnerServiceRequestsEnabled"] = partnerServiceRequests ? "true" : "false",
            })
            .Build());
        services.AddExternalAccess();
        return services.BuildServiceProvider().GetRequiredService<ExternalModuleRegistry>();
    }

    /// <summary>The typed link column of <paramref name="other"/>'s root, set to <paramref name="value"/>.</summary>
    private static (string Column, Guid Value)[] OtherThan(string other, Guid value) =>
        new[] { (other switch
        {
            "projects" => "_sprk_project_value",
            "matters" => "_sprk_matter_value",
            _ => "_sprk_workassignment_value",
        }, value) };

    /// <summary>A caller holding Read on each (route segment, record) pair.</summary>
    private static CallerPrincipal PrincipalHolding(params (string Segment, Guid Record)[] held) => PrincipalWith(
        projects: held.Where(h => h.Segment == "projects")
            .Select(h => CallerProjectAccess.FromLevel(h.Record, ExternalAccessLevel.ViewOnly)).ToList(),
        matters: held.Where(h => h.Segment == "matters").ToDictionary(h => h.Record, _ => AccessRights.Read),
        workAssignments: held.Where(h => h.Segment == "workassignments").ToDictionary(h => h.Record, _ => AccessRights.Read));

    /// <summary>A caller holding Read on <paramref name="record"/> of the route's type, and nothing else.</summary>
    private static CallerPrincipal Principal(string segment, Guid record) => PrincipalWith(
        projects: segment == "projects" ? new[] { CallerProjectAccess.FromLevel(record, ExternalAccessLevel.Collaborate) } : null,
        matters: segment == "matters" ? new Dictionary<Guid, AccessRights> { [record] = AccessRights.Read } : null,
        workAssignments: segment == "workassignments" ? new Dictionary<Guid, AccessRights> { [record] = AccessRights.Read } : null);

    private static CallerPrincipal PrincipalWith(
        IReadOnlyList<CallerProjectAccess>? projects = null,
        IReadOnlyDictionary<Guid, AccessRights>? matters = null,
        IReadOnlyDictionary<Guid, AccessRights>? workAssignments = null) => new()
        {
            Plane = CallerPrincipalPlane.CiamContact,
            ContactId = CallerContact,
            Email = "external.user@example.test",
            ProjectAccess = projects ?? Array.Empty<CallerProjectAccess>(),
            MatterAccess = matters ?? new Dictionary<Guid, AccessRights>(),
            WorkAssignmentAccess = workAssignments ?? new Dictionary<Guid, AccessRights>(),
        };
}
