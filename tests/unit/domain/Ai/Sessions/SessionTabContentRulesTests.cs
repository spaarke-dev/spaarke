using System.Text.Json;
using FluentAssertions;
using Sprk.Bff.Api.Services.Ai.Sessions;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Ai.Sessions;

/// <summary>What of a stored workspace tab is saved and returned (<see cref="SessionTabContentRules"/>).</summary>
public class SessionTabContentRulesTests
{
    private const string Id = "0f8fad5b-d9cb-469f-a165-70867728950e";
    private const string DriveId = "b!AbCdEfGhIjKlMnOpQrStUvWxYz0123456789-_AbCdEf";
    private const string ItemId = "01ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    [Theory]
    [InlineData("not-a-widget")]
    [InlineData("Workspace")]
    [InlineData("")]
    public void AWidgetTypeWithoutARow_IsLeftOut(string widgetType)
    {
        SessionTabContentRules.ForSave(Tab(widgetType, "{}")).Should().BeNull();
        SessionTabContentRules.ForReturn(Tab(widgetType, "{}")).Should().BeNull();
    }

    [Fact]
    public void AMemberThatIsNotInTheRow_IsLeftOut_AtEveryLevel()
    {
        var tab = Tab("compose", $$$"""
            {"note":"Acme v Beta","compose":{"sprkDocumentId":"{{{Id}}}","fileName":"Acme lease.docx","draft":{"ledgerRef":"loop@t3","summary":"text"}} }
            """);

        var expected = """{"compose":{"sprkDocumentId":"$ID","draft":{"ledgerRef":"loop@t3"}}}""".Replace("$ID", Id);
        Json(SessionTabContentRules.ForReturn(tab)).Should().Be(expected);
        Json(SessionTabContentRules.ForSave(tab)).Should().Be(expected);
    }

    [Theory]
    // An id member that does not hold an id.
    [InlineData("document-viewer", """{"documentId":"Acme lease.docx"}""")]
    [InlineData("document-viewer", """{"documentId":"00000000-0000-0000-0000-000000000000"}""")]
    [InlineData("document-viewer", """{"documentId":17}""")]
    [InlineData("document-viewer", """{"documentIds":["Acme lease.docx"]}""")]
    [InlineData("docket-timeline", """{"rightId":"Acme trial date"}""")]
    [InlineData("compose", """{"compose":{"speDriveItemId":"Acme lease for Beta.docx"}}""")]
    [InlineData("compose", """{"compose":{"speDriveId":"b!Acme lease for Beta and Gamma"}}""")]
    [InlineData("compose", """{"compose":{"draft":{"ledgerRef":"Acme lease@t1"}}}""")]
    [InlineData("compose", """{"compose":{"draft":{"ledgerRef":"loop@t1\n"}}}""")]
    // A setting member that does not hold one of its settings.
    [InlineData("compose", """{"compose":{"reviewDepth":"Acme has cancelled the lease"}}""")]
    [InlineData("compose", """{"compose":{"subDomain":"Acme has cancelled the lease"}}""")]
    [InlineData("compose", """{"compose":{"autoRunReview":"Acme"}}""")]
    [InlineData("matters-list", """{"pageSize":"Acme"}""")]
    [InlineData("matters-list", """{"pageSize":100000}""")]
    [InlineData("matters-dashboard", """{"dashboardId":"Acme report"}""")]
    [InlineData("search-select-wizard", """{"entityType":"Acme"}""")]
    [InlineData("search-criteria-result", """{"dateFrom":"after the Acme meeting"}""")]
    [InlineData("search-criteria-result", """{"capturedAt":"today, by Jane Doe"}""")]
    [InlineData("workspace", """{"kind":"Acme"}""")]
    public void AMemberWithoutTheRequiredForm_IsLeftOut(string widgetType, string data)
    {
        Json(SessionTabContentRules.ForSave(Tab(widgetType, data))).Should().BeNull();
        Json(SessionTabContentRules.ForReturn(Tab(widgetType, data))).Should().BeNull();
    }

    [Fact]
    public void SearchText_HasALengthLimit()
    {
        Json(SessionTabContentRules.ForSave(Tab("search-criteria-result", $$"""{"query":"{{new string('a', 500)}}"}"""))).Should().NotBeNull();
        Json(SessionTabContentRules.ForSave(Tab("search-criteria-result", $$"""{"query":"{{new string('a', 501)}}"}"""))).Should().BeNull();
    }

    [Theory]
    [InlineData("workspace", """{"kind":"Dashboard","layoutId":"$ID"}""")]
    [InlineData("compose", """{"compose":{"speDriveItemId":"$ITEM","speDriveId":"$DRIVE","activeWorkType":"agreement-analysis","subDomain":"nda","analysisId":"$ID","autoRunReview":true,"reviewDepth":"quick"}}""")]
    [InlineData("compose", """{"compose":{"upload":{"sessionId":"$ID","sessionFileId":"0f8fad5bd9cb469fa16570867728950e"}}}""")]
    [InlineData("compose", """{"compose":{"draft":{"ledgerRef":"$ID@t12","sessionId":"$ID"}}}""")]
    [InlineData("document-viewer", """{"documentId":"$ID","documentIds":["$ID"]}""")]
    [InlineData("email", """{"kind":"Email","emlDocumentId":"$ID","threadId":"$ID"}""")]
    [InlineData("matters-list", """{"configId":"$ID","pageSize":50,"availableViews":["$ID"]}""")]
    [InlineData("docket-timeline", """{"rightId":"$ID"}""")]
    [InlineData("docket-timeline", """{"familyId":"$ID"}""")]
    [InlineData("create-matter-wizard", """{"wizardId":"create-matter","initialStepIndex":0,"sessionId":"$ID"}""")]
    [InlineData("search-criteria-result", """{"query":"unpaid invoices","domain":"invoices","documentTypes":["Contract"],"dateFrom":"2026-01-31","dateRange":"last30","capturedAt":"2026-12-28T10:00:00.000Z"}""")]
    public void PermittedMembers_AreSavedAndReturnedUnchanged_InOrder(string widgetType, string data)
    {
        data = data.Replace("$ID", Id).Replace("$ITEM", ItemId).Replace("$DRIVE", DriveId);

        Json(SessionTabContentRules.ForSave(Tab(widgetType, data))).Should().Be(data);
        Json(SessionTabContentRules.ForReturn(Tab(widgetType, data))).Should().Be(data);
    }

    [Theory]
    [InlineData("docketing", "Docketing")]
    [InlineData("docket-review-queue", "Docket review queue")]
    public void ATypeWithoutMembers_KeepsItsEmptyObject_AndNothingElse(string widgetType, string title)
    {
        foreach (var data in new[] { "{}", """{"title":"Acme v Beta"}""" })
        {
            Json(SessionTabContentRules.ForSave(Tab(widgetType, data))).Should().Be("{}");
            Json(SessionTabContentRules.ForReturn(Tab(widgetType, data))).Should().Be("{}");
        }

        Json(SessionTabContentRules.ForReturn(Tab(widgetType, null))).Should().BeNull();
        SessionTabContentRules.ForReturn(Tab(widgetType, "{}"))!.DisplayName.Should().Be(title);
    }

    [Fact]
    public void ATypeWithMembers_WithNoneOfThemLeft_HasNoData() =>
        Json(SessionTabContentRules.ForReturn(Tab("document-viewer", "{}"))).Should().BeNull();

    [Fact]
    public void AGeneratedResult_IsNeitherStoredNorReturned()
    {
        const string results = """{"query":"unpaid invoices","results":[{"title":"Acme invoice 12"}]}""";

        Json(SessionTabContentRules.ForSave(Tab("SearchResults", results))).Should().Be("""{"query":"unpaid invoices"}""");
        Json(SessionTabContentRules.ForSave(Tab("StatusSummary", """{"summary":"Acme is late"}"""))).Should().BeNull();
        Json(SessionTabContentRules.ForReturn(Tab("SearchResults", results))).Should().Be("""{"query":"unpaid invoices"}""");
        Json(SessionTabContentRules.ForReturn(Tab("StatusSummary", """{"summary":"Acme is late"}"""))).Should().BeNull();
        Json(SessionTabContentRules.ForReturn(Tab("structured-output-stream", """{"title":"Acme lease.docx"}"""))).Should().BeNull();
    }

    [Fact]
    public void ATitleThatNamesARecord_IsReplacedByTheGeneralTitle()
    {
        SessionTabContentRules.ForSave(Tab("compose", null))!.DisplayName.Should().Be("Compose");
        SessionTabContentRules.ForReturn(Tab("docket-timeline", null))!.DisplayName.Should().Be("Docket timeline");
    }

    [Fact]
    public void AnUnsavedDraft_IsSaved_AndNotInWhatAReaderGetsWithoutItsCheck()
    {
        var tab = Tab("compose", """{"compose":{"draft":{"html":"<p>Dear Acme</p>"}}}""");

        SessionTabContentRules.DraftHtmlOf(SessionTabContentRules.ForSave(tab)).Should().Be("<p>Dear Acme</p>");
        Json(SessionTabContentRules.ForReturn(tab)).Should().BeNull();
    }

    private static StoredWorkspaceTab Tab(string widgetType, string? data) =>
        new("tab-1", widgetType, data is null ? null : JsonDocument.Parse(data).RootElement, "Acme v Beta");

    private static string? Json(StoredWorkspaceTab? tab) => tab!.WidgetData?.GetRawText();
}
