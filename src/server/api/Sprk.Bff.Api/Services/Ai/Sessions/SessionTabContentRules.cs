using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Sprk.Bff.Api.Services.Ai.Sessions;

/// <summary>
/// The one table of what a stored workspace tab holds: per widget type its general title and its permitted members, each with
/// a form check. A tab names what it shows (ids and settings); its content is loaded with the person's current access.
/// </summary>
/// <remarks>
/// <para>Applied where tabs are saved (<see cref="ForSave"/>) and wherever stored tabs are read (<see cref="ForReturn"/>): the
/// reopened tabs, the Assistant's open-tabs block and the recent-chats titles (<see cref="TitleOf"/>). A type without a row is
/// left out; a member that is not in the row, or whose value does not have the required form, is left out.</para>
/// <para>A new widget type needs a row here: <c>SessionTabContentRulesGuardTests</c> compares this table with the client's
/// register files.</para>
/// <para>A type without members of its own keeps an empty object as an empty object: its widget is opened without data.</para>
/// </remarks>
internal static class SessionTabContentRules
{
    /// <summary>The member that holds a Compose tab's own data.</summary>
    internal const string ComposeMember = "compose";

    private const string DraftMember = "draft";
    private const string HtmlMember = "html";
    private const string DocumentIdMember = "sprkDocumentId";
    private const string AnalysisIdMember = "analysisId";
    private const string DriveItemIdMember = "speDriveItemId";
    private const string DriveIdMember = "speDriveId";
    private const string LedgerRefMember = "ledgerRef";
    private const string UploadMember = "upload";
    private const string LayoutIdMember = "layoutId";
    private const string KindMember = "kind";

    /// <summary>The members of a Compose tab's data that name what a draft belongs to, and the draft itself.</summary>
    private static readonly string[] ReferenceMembers =
        [DocumentIdMember, DriveItemIdMember, DriveIdMember, UploadMember, AnalysisIdMember, DraftMember];

    private const int MaxSearchTextLength = 500;
    private const int MaxLabelLength = 100;
    private const int MaxListItems = 50;

    private static readonly TimeSpan FormTimeout = TimeSpan.FromSeconds(1);

    /// <summary>A value in its permitted form, or null when it does not have that form.</summary>
    private delegate JsonNode? MemberForm(JsonElement value);

    /// <summary>One row: the general title, the permitted members, and whether the type's content is a generated result.</summary>
    /// <param name="Title">The title shown for every tab of the type.</param>
    /// <param name="Members">The permitted members of the tab's data.</param>
    /// <param name="Generated">
    /// The tab shows a generated result, which is neither stored nor returned (a search keeps its query and runs again).
    /// </param>
    private sealed record TabRow(string Title, IReadOnlyDictionary<string, MemberForm> Members, bool Generated = false)
    {
        /// <summary>The type has no member of its own: its tab holds an empty object.</summary>
        internal bool HasNoOwnMembers => !Generated && Members.Keys.All(name => name == KindMember);
    }

    // ── the forms ─────────────────────────────────────────────────────────────────────────────────────────────────

    private static readonly MemberForm Id = Text(value => Guid.TryParse(value, out var id) && id != Guid.Empty && value.Length <= 38);
    private static readonly MemberForm DriveItemId = Pattern(@"^[A-Z0-9]{20,64}\z");
    private static readonly MemberForm DriveId = Pattern(@"^b![A-Za-z0-9_-]{20,200}\z");
    private static readonly MemberForm LedgerRef = Pattern(@"^(loop|[0-9a-fA-F-]{32,36})@t[0-9]{1,6}\z");

    /// <summary>A registry key such as <c>nda</c>: the agreement types are rows, so their keys have a form, not a list.</summary>
    private static readonly MemberForm RegistryKey = Pattern(@"^[a-z0-9]{1,24}([-_][a-z0-9]{1,24}){0,3}\z");
    private static readonly MemberForm SearchText = Text(value => value.Length <= MaxSearchTextLength);
    private static readonly MemberForm SearchLabel = Text(value => value.Length <= MaxLabelLength);
    private static readonly MemberForm Day = Text(value => DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _));
    private static readonly MemberForm Instant = Text(value =>
        value.Length <= 40 && value.Length > 10 && value[10] == 'T'
        && DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out _));

    private static readonly MemberForm Flag = value =>
        value.ValueKind is JsonValueKind.True or JsonValueKind.False ? JsonValue.Create(value.GetBoolean()) : null;

    private static readonly MemberForm Kind = OneOf("Summary", "DocumentViewer", "Dashboard", "Table", "Email");

    private static readonly MemberForm WizardId = OneOf(
        "create-matter", "create-project", "create-analysis", "document-upload", "search-select", "find-similar", "email-compose", "meeting-schedule");

    private static readonly MemberForm RecordType = OneOf(
        "sprk_matter", "sprk_project", "sprk_invoice", "sprk_workassignment", "sprk_document", "sprk_event", "sprk_communication",
        "sprk_analysis", "sprk_organization", "account", "contact", "systemuser");

    /// <summary>
    /// The Compose data. The draft text (<c>draft.html</c>) is not in this row: <see cref="ForSave"/> carries it over and
    /// <see cref="ForReturn"/> leaves it out, so a reader that does not check the draft first never has it.
    /// </summary>
    private static readonly MemberForm Compose = Members(
        (DocumentIdMember, Id),
        (DriveItemIdMember, DriveItemId),
        (DriveIdMember, DriveId),
        (UploadMember, Members(("sessionId", Id), ("sessionFileId", Id))),
        (DraftMember, Members((LedgerRefMember, LedgerRef), ("sessionId", Id))),
        ("activeWorkType", OneOf("agreement-analysis", "legal-research")),
        ("subDomain", RegistryKey),
        ("composeSessionId", Id),
        (AnalysisIdMember, Id),
        ("autoRunReview", Flag),
        ("reviewDepth", OneOf("quick", "thorough")));

    // ── the table ─────────────────────────────────────────────────────────────────────────────────────────────────

    private static readonly Dictionary<string, TabRow> Rows = new(StringComparer.Ordinal)
    {
        ["workspace"] = Row("Workspace", (LayoutIdMember, Id), (ComposeMember, Compose)),
        ["compose"] = Row("Compose", (ComposeMember, Compose)),

        ["document-viewer"] = Row("Document Viewer", ("documentId", Id), ("fileId", Id), ("sessionId", Id), ("documentIds", ListOf(Id))),
        ["redline-viewer"] = Row("Document Comparison", ("documentId1", Id), ("documentId2", Id)),
        ["email"] = Row("Email", ("emlDocumentId", Id), ("threadId", Id)),

        ["documents-list"] = List("Documents"),
        ["matters-list"] = List("Matters"),
        ["projects-list"] = List("Projects"),
        ["invoices-list"] = List("Invoices"),
        ["work-assignments-list"] = List("Work Assignments"),
        ["my-tasks-list"] = List("My Tasks"),
        ["analysis-hub"] = List("Analysis"),
        ["matters-dashboard"] = Row("Matters Report", ("dashboardId", OneOf("matters-dashboard"))),
        ["docketing"] = Row("Docketing"),
        ["docket-review-queue"] = Row("Docket review queue"),
        ["docket-timeline"] = Row("Docket timeline", ("rightId", Id), ("familyId", Id)),
        ["communications-list"] = Row("Messages"),
        ["communications-reconciliation"] = Row("Reconciliation"),
        ["worklist"] = Row("Worklist"),
        ["ontology-admin"] = Row("Ontology admin"),

        ["create-matter-wizard"] = Wizard("Create Matter Wizard"),
        ["create-project-wizard"] = Wizard("Create New Project"),
        ["create-analysis-wizard"] = Row("Create Analysis", ("wizardId", WizardId)),
        ["document-upload-wizard"] = Wizard("Upload Documents"),
        ["search-select-wizard"] = Wizard("Search & Select", ("entityType", RecordType)),
        ["find-similar-wizard"] = Wizard("Find Similar Documents", ("documentId", Id), ("containerId", DriveId)),
        ["email-compose"] = Wizard("Send Email"),
        ["meeting-schedule"] = Wizard("Schedule Meeting"),

        ["search-criteria-result"] = Row("Search Criteria",
            ("query", SearchText),
            ("domain", OneOf("documents", "matters", "projects", "invoices")),
            ("documentTypes", ListOf(SearchLabel)),
            ("fileTypes", ListOf(SearchLabel)),
            ("matterTypes", ListOf(SearchLabel)),
            ("documentType", SearchLabel),
            ("fileType", SearchLabel),
            ("matterType", SearchLabel),
            ("dateFrom", Day),
            ("dateTo", Day),
            ("dateRange", OneOf("off", "last7", "last30", "last90", "custom")),
            ("capturedAt", Instant)),

        ["SearchResults"] = Generated("Search Results", ("query", SearchText)),
        ["structured-output-stream"] = Generated("Structured AI Output"),
        ["BudgetDashboard"] = Generated("Budget Dashboard"),
        ["AnalysisEditor"] = Generated("Analysis Editor"),
        ["ContractComparison"] = Generated("Contract Comparison"),
        ["StatusSummary"] = Generated("Status Summary"),
        ["Recommendation"] = Generated("Recommendations"),
        ["ActionPlan"] = Generated("Action Plan"),
    };

    /// <summary>The widget types the table has a row for.</summary>
    internal static IReadOnlyCollection<string> KnownTypes => Rows.Keys;

    /// <summary>The general title of a widget type, or null for a type without a row.</summary>
    internal static string? TitleOf(string? widgetType) =>
        widgetType is not null && Rows.TryGetValue(widgetType, out var row) ? row.Title : null;

    /// <summary>The tab as it is stored, or null for a type without a row. An unsaved draft is stored as sent.</summary>
    internal static StoredWorkspaceTab? ForSave(StoredWorkspaceTab tab)
    {
        if (!Rows.TryGetValue(tab.WidgetType, out var row))
        {
            return null;
        }

        var saved = tab with { WidgetData = Reduce(row, tab.WidgetData), DisplayName = row.Title, Withheld = null };
        return DraftHtmlOf(tab) is not { } html ? saved : WithDraftHtml(saved, html);
    }

    /// <summary>
    /// The tab as every reader gets it, or null for a type without a row: the general title and the permitted members. The
    /// unsaved draft text is never in it; the route that has checked the draft adds it with <see cref="WithDraftHtml"/>.
    /// </summary>
    internal static StoredWorkspaceTab? ForReturn(StoredWorkspaceTab tab) =>
        Rows.TryGetValue(tab.WidgetType, out var row)
            ? tab with { WidgetData = Reduce(row, tab.WidgetData), DisplayName = row.Title }
            : null;

    // ── what a Compose tab names ──────────────────────────────────────────────────────────────────────────────────

    /// <summary>What a tab's Compose data names. A member that is present in any form counts as named.</summary>
    /// <param name="NamesDocument">A document id is present.</param>
    /// <param name="DocumentId">The document id, or null when absent or malformed.</param>
    /// <param name="NamesStorage">Storage ids are present.</param>
    /// <param name="NamesLedgerDraft">A reference to a draft in the session ledger is present.</param>
    /// <param name="NamesUpload">A file uploaded to the session is present.</param>
    /// <param name="NamesAnalysis">An Analysis id is present.</param>
    /// <param name="AnalysisId">The Analysis id, or null when absent or malformed.</param>
    /// <param name="DraftHtml">The unsaved draft text, or null.</param>
    internal sealed record ComposeReferences(
        bool NamesDocument, Guid? DocumentId, bool NamesStorage, bool NamesLedgerDraft, bool NamesUpload,
        bool NamesAnalysis, Guid? AnalysisId, string? DraftHtml)
    {
        /// <summary>The draft text belongs to something that is loaded by its own id, so the text itself is not returned.</summary>
        internal bool DraftIsSavedElsewhere => NamesDocument || NamesStorage || NamesLedgerDraft;
    }

    /// <summary>What <paramref name="tab"/>'s Compose data names, or null when the tab has none.</summary>
    internal static ComposeReferences? ComposeOf(StoredWorkspaceTab tab)
    {
        if (!Rows.TryGetValue(tab.WidgetType, out var row) || !row.Members.ContainsKey(ComposeMember)
            || tab.WidgetData is not { ValueKind: JsonValueKind.Object } data
            || !data.TryGetProperty(ComposeMember, out var compose) || compose.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var draft = compose.TryGetProperty(DraftMember, out var d) && d.ValueKind == JsonValueKind.Object ? d : default;
        var html = draft.ValueKind == JsonValueKind.Object && draft.TryGetProperty(HtmlMember, out var h) && h.ValueKind == JsonValueKind.String
            ? h.GetString()
            : null;
        return new ComposeReferences(
            NamesDocument: IsPresent(compose, DocumentIdMember),
            DocumentId: GuidOf(compose, DocumentIdMember),
            NamesStorage: IsPresent(compose, DriveItemIdMember) || IsPresent(compose, DriveIdMember),
            NamesLedgerDraft: draft.ValueKind == JsonValueKind.Object && IsPresent(draft, LedgerRefMember),
            NamesUpload: IsPresent(compose, UploadMember),
            NamesAnalysis: IsPresent(compose, AnalysisIdMember),
            AnalysisId: GuidOf(compose, AnalysisIdMember),
            DraftHtml: string.IsNullOrEmpty(html) ? null : html);
    }

    /// <summary>The unsaved draft text of <paramref name="tab"/>, or null. Not null means its Compose data is an object.</summary>
    internal static string? DraftHtmlOf(StoredWorkspaceTab? tab) => tab is null ? null : ComposeOf(tab)?.DraftHtml;

    /// <summary>
    /// The tab names something to open: for a tab with Compose data a document, storage ids, an uploaded file or a ledger draft;
    /// otherwise any member at all.
    /// </summary>
    internal static bool NamesSomethingToOpen(StoredWorkspaceTab tab) =>
        ComposeOf(tab) is { } compose
            ? compose.DraftIsSavedElsewhere || compose.NamesUpload
            : tab.WidgetData is { ValueKind: JsonValueKind.Object } data && data.EnumerateObject().Any(member => member.Name != KindMember);

    /// <summary><paramref name="tab"/> with <paramref name="html"/> as its unsaved draft text.</summary>
    internal static StoredWorkspaceTab WithDraftHtml(StoredWorkspaceTab tab, string html) =>
        WithCompose(tab, compose => ObjectIn(compose, DraftMember)[HtmlMember] = html);

    /// <summary><paramref name="tab"/> without its unsaved draft text. What the draft belongs to stays named.</summary>
    internal static StoredWorkspaceTab WithoutDraftHtml(StoredWorkspaceTab tab)
    {
        if (DraftHtmlOf(tab) is null)
        {
            return tab;
        }

        var data = JsonObject.Create(tab.WidgetData!.Value)!;
        var compose = data[ComposeMember]!.AsObject();
        var draft = compose[DraftMember]!.AsObject();
        draft.Remove(HtmlMember);
        if (draft.Count == 0)
        {
            compose.Remove(DraftMember);
        }

        if (compose.Count == 0)
        {
            data.Remove(ComposeMember);
        }

        return tab with { WidgetData = data.Count == 0 ? null : JsonSerializer.SerializeToElement(data) };
    }

    /// <summary>
    /// <paramref name="tab"/> with the draft of <paramref name="stored"/> and everything that draft belongs to: the document,
    /// the storage ids, the ledger draft, the uploaded file and the Analysis are those of <paramref name="stored"/>.
    /// </summary>
    /// <param name="tab">The tab whose settings are taken.</param>
    /// <param name="stored">The stored tab with the draft.</param>
    /// <param name="keepNewAnalysis">An Analysis that <paramref name="tab"/> names stays when <paramref name="stored"/> names none.</param>
    internal static StoredWorkspaceTab WithDraftOf(StoredWorkspaceTab tab, StoredWorkspaceTab stored, bool keepNewAnalysis)
    {
        var from = JsonObject.Create(stored.WidgetData!.Value.GetProperty(ComposeMember))!;
        return WithCompose(tab, compose =>
        {
            foreach (var member in ReferenceMembers)
            {
                if (from[member] is { } value)
                {
                    compose[member] = value.DeepClone();
                }
                else if (member != AnalysisIdMember || !keepNewAnalysis)
                {
                    compose.Remove(member);
                }
            }
        });
    }

    /// <summary>
    /// <paramref name="tab"/> names something to open that <paramref name="stored"/> does not name: another document, file or
    /// ledger draft, or another workspace layout. The storage ids of one and the same document may differ, because a reopened
    /// tab gets those of the document's own row. An Analysis is not something to open.
    /// </summary>
    internal static bool NamesSomethingElse(StoredWorkspaceTab tab, StoredWorkspaceTab stored)
    {
        if (tab.WidgetType != stored.WidgetType || Differs(tab.WidgetData, stored.WidgetData, LayoutIdMember))
        {
            return true;
        }

        var (compose, storedCompose) = (Member(tab.WidgetData, ComposeMember), Member(stored.WidgetData, ComposeMember));
        var sameDocument = Member(compose, DocumentIdMember) is not null && !Differs(compose, storedCompose, DocumentIdMember);
        return Differs(compose, storedCompose, DocumentIdMember)
            || (!sameDocument && (Differs(compose, storedCompose, DriveItemIdMember) || Differs(compose, storedCompose, DriveIdMember)))
            || Differs(compose, storedCompose, UploadMember)
            || Differs(Member(compose, DraftMember), Member(storedCompose, DraftMember), LedgerRefMember);
    }

    /// <summary>Both tabs hold the same unsaved draft text, and that draft belongs to the same things.</summary>
    internal static bool HoldTheSameDraft(StoredWorkspaceTab one, StoredWorkspaceTab other)
    {
        if (DraftHtmlOf(one) is not { } html || html != DraftHtmlOf(other))
        {
            return false;
        }

        var (a, b) = (Member(one.WidgetData, ComposeMember), Member(other.WidgetData, ComposeMember));
        return ReferenceMembers.Where(member => member != DraftMember).All(member => Comparable(Member(a, member)) == Comparable(Member(b, member)))
            && Comparable(Member(Member(a, DraftMember), LedgerRefMember)) == Comparable(Member(Member(b, DraftMember), LedgerRefMember));
    }

    private static bool Differs(JsonElement? element, JsonElement? stored, string member) =>
        Member(element, member) is { } value && Comparable(value) != Comparable(Member(stored, member));

    private static JsonElement? Member(JsonElement? parent, string member) =>
        parent is { ValueKind: JsonValueKind.Object } element && element.TryGetProperty(member, out var value)
            && value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined)
            ? value
            : null;

    /// <summary>A value for comparison: an id in one spelling, anything else as it is.</summary>
    private static string? Comparable(JsonElement? value) => value switch
    {
        null => null,
        { ValueKind: JsonValueKind.String } text => Guid.TryParse(text.GetString(), out var id) ? id.ToString("D") : text.GetString(),
        { ValueKind: JsonValueKind.Object } members => string.Join('|', members.EnumerateObject()
            .OrderBy(member => member.Name, StringComparer.Ordinal).Select(member => $"{member.Name}={Comparable(member.Value)}")),
        { } other => other.GetRawText(),
    };

    /// <summary><paramref name="tab"/> with the storage ids a document's own row holds.</summary>
    internal static StoredWorkspaceTab WithStorageIds(StoredWorkspaceTab tab, string driveId, string itemId) =>
        WithCompose(tab, compose =>
        {
            compose[DriveItemIdMember] = itemId;
            compose[DriveIdMember] = driveId;
        });

    private static StoredWorkspaceTab WithCompose(StoredWorkspaceTab tab, Action<JsonObject> change)
    {
        var data = tab.WidgetData is { ValueKind: JsonValueKind.Object } element ? JsonObject.Create(element)! : [];
        change(ObjectIn(data, ComposeMember));
        return tab with { WidgetData = JsonSerializer.SerializeToElement(data) };
    }

    private static JsonObject ObjectIn(JsonObject parent, string member)
    {
        if (parent[member] is JsonObject existing)
        {
            return existing;
        }

        var created = new JsonObject();
        parent[member] = created;
        return created;
    }

    private static bool IsPresent(JsonElement parent, string member) =>
        parent.TryGetProperty(member, out var value)
        && value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined)
        && !(value.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(value.GetString()));

    private static Guid? GuidOf(JsonElement parent, string member) =>
        parent.TryGetProperty(member, out var value) && value.ValueKind == JsonValueKind.String
        && Guid.TryParse(value.GetString(), out var id) && id != Guid.Empty
            ? id
            : null;

    // ── applying a row ────────────────────────────────────────────────────────────────────────────────────────────

    private static JsonElement? Reduce(TabRow row, JsonElement? data)
    {
        if (data is not { ValueKind: JsonValueKind.Object } element)
        {
            return null;
        }

        var kept = Keep(element, row.Members);
        return kept.Count == 0 && !row.HasNoOwnMembers ? null : JsonSerializer.SerializeToElement(kept);
    }

    /// <summary>The permitted members of <paramref name="element"/>, in the order they were sent (the <c>kind</c> discriminator is read first).</summary>
    private static JsonObject Keep(JsonElement element, IReadOnlyDictionary<string, MemberForm> members)
    {
        var kept = new JsonObject();
        foreach (var member in element.EnumerateObject())
        {
            if (members.TryGetValue(member.Name, out var form) && form(member.Value) is { } value)
            {
                kept[member.Name] = value;
            }
        }

        return kept;
    }

    private static TabRow Row(string title, params (string Name, MemberForm Form)[] members) =>
        new(title, WithKind(members));

    private static TabRow Generated(string title, params (string Name, MemberForm Form)[] members) =>
        new(title, WithKind(members), Generated: true);

    private static TabRow List(string title) =>
        Row(title, ("configId", Id), ("pageSize", WholeNumber(1, 5000)), ("availableViews", ListOf(Id)));

    private static TabRow Wizard(string title, params (string Name, MemberForm Form)[] members) =>
        Row(title, [("wizardId", WizardId), ("initialStepIndex", WholeNumber(0, 50)), ("sessionId", Id), .. members]);

    private static Dictionary<string, MemberForm> WithKind((string Name, MemberForm Form)[] members)
    {
        var all = members.ToDictionary(member => member.Name, member => member.Form, StringComparer.Ordinal);
        all[KindMember] = Kind;
        return all;
    }

    private static MemberForm Members(params (string Name, MemberForm Form)[] members)
    {
        var permitted = members.ToDictionary(member => member.Name, member => member.Form, StringComparer.Ordinal);
        return value =>
        {
            if (value.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var kept = Keep(value, permitted);
            return kept.Count == 0 ? null : kept;
        };
    }

    private static MemberForm ListOf(MemberForm item) => value =>
    {
        if (value.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var kept = new JsonArray();
        foreach (var element in value.EnumerateArray().Take(MaxListItems))
        {
            if (item(element) is { } node)
            {
                kept.Add(node);
            }
        }

        return kept.Count == 0 ? null : kept;
    };

    private static MemberForm WholeNumber(int min, int max) => value =>
        value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) && number >= min && number <= max
            ? JsonValue.Create(number)
            : null;

    private static MemberForm OneOf(params string[] values)
    {
        var permitted = values.ToHashSet(StringComparer.Ordinal);
        return Text(permitted.Contains);
    }

    private static MemberForm Pattern(string pattern)
    {
        var expression = new Regex(pattern, RegexOptions.CultureInvariant, FormTimeout);
        return Text(expression.IsMatch);
    }

    private static MemberForm Text(Func<string, bool> hasForm) => value =>
        value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text && hasForm(text) ? JsonValue.Create(text) : null;
}
