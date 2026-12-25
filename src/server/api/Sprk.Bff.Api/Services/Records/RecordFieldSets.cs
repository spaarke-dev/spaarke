using Sprk.Bff.Api.Services.RecordCreation;

namespace Sprk.Bff.Api.Services.Records;

/// <summary>
/// The Copilot field sets of a matter and a project (spaarkeai-mcp-bff-api-r3 task 010, spec FR-14): ONE server definition per
/// record type of the fields Copilot may show on a card and stage a change to, each with its label, the safe words a model may
/// use for it (synonyms), whether it is editable, its Dataverse logical name and, for a lookup, the table it points at and the
/// columns a search matches. It is the Copilot write allow-list (FR-10: a field outside it is <see cref="FieldNotEditableReasonCode"/>
/// naming the editable fields) and the card's field list (FR-08a: the card returns only these fields).
/// </summary>
/// <remarks>
/// <para><b>States what Copilot may write, never what may never be written (ADR-002).</b> <see cref="RecordTableRules"/> owns the
/// columns no path may write (server-owned, writer-only, fixed after create, mapping-protected). This class copies none of those
/// lists: it names the few fields Copilot offers, and <c>RecordFieldSetsTests</c> asks <see cref="RecordTableRules"/>' own methods
/// and sets about every editable field, so a field that becomes server-owned there fails the test here.</para>
/// <para><b>Lookup columns.</b> Matter Type and Practice Area are the columns <c>sprk_mattertype</c> and <c>sprk_practicearea</c>
/// (the <c>_ref</c> names are the TARGET tables); Project Type is the column <c>sprk_projecttype_ref</c>, which carries its
/// table's name (<see cref="RecordTableRules"/> <c>OptionalReferenceLookups</c>). Assigned To is <c>sprk_assignedtointernal</c>
/// on both tables (D-005). Number is read-only (an autonumber the server assigns).</para>
/// <para><b>Matching is exact.</b> A label or synonym matches case- and whitespace-insensitively and never fuzzily. The synonyms
/// are only unambiguous words: "owner", "attorney", "paralegal", "law firm", "outside counsel" and "external" never resolve to an
/// editable field (the attorney, paralegal, law firm and external assignee columns are not editable in v1).</para>
/// <para><b>ADR-010.</b> A static class: no DI registration, no interface, no I/O.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing — <see cref="RecordTableRules"/> lists what may never be written on
/// any path and has no labels, synonyms or per-surface allow-list. Extension — adding a Copilot list there would mix one surface's
/// policy into the invariant owner. Cost of doing nothing — <c>spaarke_update_record</c> could not refuse "change the assigned
/// attorney" as <see cref="FieldNotEditableReasonCode"/>, and <c>spaarke_get_record_card</c> would have no defined field list.</para>
/// </remarks>
internal static class RecordFieldSets
{
    /// <summary>The reason code of a request to change a field that is not in the editable set (FR-10a).</summary>
    internal const string FieldNotEditableReasonCode = "record.field_not_editable";

    /// <summary>The record type key of a matter.</summary>
    internal const string Matter = "matter";

    /// <summary>The record type key of a project.</summary>
    internal const string Project = "project";

    /// <summary>The two field sets, in declaration order.</summary>
    internal static IReadOnlyList<RecordFieldSet> All { get; } =
    [
        new RecordFieldSet(
            Matter,
            "sprk_matter",
            Fields:
            [
                Number("sprk_matternumber", "matter number"),
                Text("title", "Title", "sprk_mattername", "title", "name", "matter name"),
                Text("description", "Description", "sprk_matterdescription", "description"),
                Lookup("type", "Matter Type", "sprk_mattertype", "sprk_mattertype_ref", "sprk_mattertypename",
                    "type", "matter type"),
                Lookup("practiceArea", "Practice Area", "sprk_practicearea", "sprk_practicearea_ref", "sprk_practiceareaname",
                    "practice area"),
                AssignedTo(),
            ],
            NotEditableFields: NotEditableAssignees()),
        new RecordFieldSet(
            Project,
            "sprk_project",
            Fields:
            [
                Number("sprk_projectnumber", "project number"),
                Text("title", "Title", "sprk_projectname", "title", "name", "project name"),
                Text("description", "Description", "sprk_projectdescription", "description"),
                Lookup("type", "Project Type", "sprk_projecttype_ref", "sprk_projecttype_ref", "sprk_name",
                    "type", "project type"),
                Lookup("practiceArea", "Practice Area", "sprk_practicearea", "sprk_practicearea_ref", "sprk_practiceareaname",
                    "practice area"),
                AssignedTo(),
            ],
            NotEditableFields: NotEditableAssignees()),
    ];

    /// <summary>
    /// The field set of <paramref name="recordType"/> (<c>matter</c> or <c>project</c>; the table name <c>sprk_matter</c> /
    /// <c>sprk_project</c> is accepted too; case and surrounding whitespace ignored), or <c>null</c> when it is neither.
    /// </summary>
    internal static RecordFieldSet? Get(string? recordType)
    {
        var key = Normalize(recordType);
        return All.FirstOrDefault(s => key == s.RecordType || key == s.Table);
    }

    /// <summary>
    /// What <paramref name="labelOrSynonym"/> names on a <paramref name="recordType"/>: an editable field, a field Copilot may
    /// not change (the answer carries <see cref="FieldNotEditableReasonCode"/> and the editable labels), or nothing known.
    /// Performs no I/O and never throws for a bad input: an unknown record type or an empty label is <see cref="RecordFieldOutcome.NotFound"/>.
    /// </summary>
    /// <param name="recordType">The record type (see <see cref="Get"/>).</param>
    /// <param name="labelOrSynonym">A field label or one of its synonyms; matched exactly, ignoring case and extra whitespace.</param>
    internal static RecordFieldResolution Resolve(string? recordType, string? labelOrSynonym)
    {
        if (Get(recordType) is not { } set)
            return RecordFieldResolution.NotFound([]);

        var term = Normalize(labelOrSynonym);
        if (term.Length == 0)
            return RecordFieldResolution.NotFound(set.EditableLabels);

        return set.Find(term) switch
        {
            { Editable: true } field => RecordFieldResolution.Editable(field, set.EditableLabels),
            { } field => RecordFieldResolution.NotEditable(field, set.EditableLabels),
            null => RecordFieldResolution.NotFound(set.EditableLabels),
        };
    }

    /// <summary>Lower-cases, trims and collapses runs of whitespace; <c>null</c> is the empty string.</summary>
    internal static string Normalize(string? text) =>
        text is null
            ? string.Empty
            : string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();

    private static RecordField Number(string logicalName, string synonym) =>
        new("number", "Number", logicalName, Editable: false, [synonym], Lookup: null,
            ReadOnlyReason: "The number is assigned by Spaarke when the record is created.");

    private static RecordField Text(string key, string label, string logicalName, params string[] synonyms) =>
        new(key, label, logicalName, Editable: true, synonyms, Lookup: null, ReadOnlyReason: null);

    private static RecordField Lookup(string key, string label, string logicalName, string targetEntity,
        string searchColumn, params string[] synonyms) =>
        new(key, label, logicalName, Editable: true, synonyms, new RecordFieldLookup(targetEntity, [searchColumn]),
            ReadOnlyReason: null);

    /// <summary>Assigned To is <c>sprk_assignedtointernal</c> (a contact) on both tables (D-005).</summary>
    private static RecordField AssignedTo() =>
        new("assignedTo", "Assigned To", "sprk_assignedtointernal", Editable: true, ["assigned to", "assignee"],
            new RecordFieldLookup("contact", ["fullname", "emailaddress1"]), ReadOnlyReason: null);

    /// <summary>
    /// The assignee columns Copilot may not change in v1, kept only so a request that names one is answered "not editable"
    /// rather than "unknown". They are not in <see cref="RecordFieldSet.Fields"/>, so a card never shows them. The generic words
    /// ("attorney", "paralegal", "law firm") sit on the first column of each pair, so each word names exactly one column.
    /// </summary>
    private static IReadOnlyList<RecordField> NotEditableAssignees() =>
    [
        NotEditable("Assigned To External", "sprk_assignedtoexternal", "assigned to external", "external"),
        NotEditable("Assigned Attorney 1", "sprk_assignedattorney1", "assigned attorney", "attorney", "assigned attorney 1", "attorney 1"),
        NotEditable("Assigned Attorney 2", "sprk_assignedattorney2", "assigned attorney 2", "attorney 2"),
        NotEditable("Assigned Paralegal 1", "sprk_assignedparalegal1", "assigned paralegal", "paralegal", "assigned paralegal 1", "paralegal 1"),
        NotEditable("Assigned Paralegal 2", "sprk_assignedparalegal2", "assigned paralegal 2", "paralegal 2"),
        NotEditable("Assigned Law Firm 1", "sprk_assignedlawfirm1", "assigned law firm", "law firm", "outside counsel", "assigned law firm 1", "law firm 1"),
        NotEditable("Assigned Law Firm 2", "sprk_assignedlawfirm2", "assigned law firm 2", "law firm 2"),
    ];

    private static RecordField NotEditable(string label, string logicalName, params string[] synonyms) =>
        new(logicalName, label, logicalName, Editable: false, synonyms, Lookup: null,
            ReadOnlyReason: "This field can't be changed from Copilot.");
}

/// <summary>One field of a record type's Copilot field set.</summary>
/// <param name="Key">A stable key for the field, the same on a matter and a project where the field is the same.</param>
/// <param name="Label">The label a card and the model-visible text use (spec FR-09/FR-14 wording).</param>
/// <param name="LogicalName">The Dataverse column's logical name.</param>
/// <param name="Editable">Whether Copilot may stage a change to the field.</param>
/// <param name="Synonyms">The other words that name the field, lower case, besides its label.</param>
/// <param name="Lookup">For a lookup column, the table it points at and the columns a search matches; otherwise <c>null</c>.</param>
/// <param name="ReadOnlyReason">For a field that is not editable, a plain sentence saying why; otherwise <c>null</c>.</param>
internal sealed record RecordField(
    string Key,
    string Label,
    string LogicalName,
    bool Editable,
    IReadOnlyList<string> Synonyms,
    RecordFieldLookup? Lookup,
    string? ReadOnlyReason);

/// <summary>The target of a lookup field: the table it points at and the columns of that table a search matches.</summary>
/// <param name="TargetEntity">The logical name of the table the lookup points at.</param>
/// <param name="SearchColumns">The columns of <paramref name="TargetEntity"/> a search by text matches (the primary name first).</param>
internal sealed record RecordFieldLookup(string TargetEntity, IReadOnlyList<string> SearchColumns);

/// <summary>The Copilot field set of one record type.</summary>
/// <param name="RecordType">The record type key (<c>matter</c> or <c>project</c>).</param>
/// <param name="Table">The Dataverse table.</param>
/// <param name="Fields">The card's fields, in display order: the read-only Number and the editable fields.</param>
/// <param name="NotEditableFields">Fields a request may name that Copilot never changes in v1; not shown on a card.</param>
internal sealed record RecordFieldSet(
    string RecordType,
    string Table,
    IReadOnlyList<RecordField> Fields,
    IReadOnlyList<RecordField> NotEditableFields)
{
    private readonly IReadOnlyDictionary<string, RecordField> _byTerm = IndexTerms(Fields, NotEditableFields);

    /// <summary>The editable fields, in display order.</summary>
    public IReadOnlyList<RecordField> EditableFields { get; } = [.. Fields.Where(f => f.Editable)];

    /// <summary>The labels of <see cref="EditableFields"/>, for the "editable fields are …" answer.</summary>
    public IReadOnlyList<string> EditableLabels { get; } = [.. Fields.Where(f => f.Editable).Select(f => f.Label)];

    /// <summary>The field whose label or synonym is <paramref name="normalizedTerm"/> (already normalized), or <c>null</c>.</summary>
    internal RecordField? Find(string normalizedTerm) => _byTerm.GetValueOrDefault(normalizedTerm);

    /// <summary>One entry per label and synonym; a word naming two fields is a definition error, found at first use.</summary>
    private static Dictionary<string, RecordField> IndexTerms(IReadOnlyList<RecordField> fields, IReadOnlyList<RecordField> notEditable)
    {
        var index = new Dictionary<string, RecordField>(StringComparer.Ordinal);
        foreach (var field in fields.Concat(notEditable))
        {
            foreach (var term in field.Synonyms.Prepend(field.Label).Select(RecordFieldSets.Normalize))
            {
                if (!index.TryAdd(term, field) && !ReferenceEquals(index[term], field))
                    throw new InvalidOperationException($"'{term}' names both '{index[term].Label}' and '{field.Label}'.");
            }
        }

        return index;
    }
}

/// <summary>How a label resolved against a field set.</summary>
internal enum RecordFieldOutcome
{
    /// <summary>The label names an editable field.</summary>
    Editable,

    /// <summary>The label names a field Copilot does not change (Number, an attorney, a paralegal, a law firm, the external assignee).</summary>
    NotEditable,

    /// <summary>The label names nothing in the field set, or the record type is unknown, or the label is empty.</summary>
    NotFound,
}

/// <summary>The answer of <see cref="RecordFieldSets.Resolve"/>.</summary>
/// <param name="Outcome">Which of the three answers it is.</param>
/// <param name="Field">The field named; <c>null</c> for <see cref="RecordFieldOutcome.NotFound"/>.</param>
/// <param name="ReasonCode"><see cref="RecordFieldSets.FieldNotEditableReasonCode"/> for <see cref="RecordFieldOutcome.NotEditable"/>; otherwise <c>null</c>.</param>
/// <param name="EditableLabels">The labels of the record type's editable fields; empty when the record type is unknown.</param>
internal sealed record RecordFieldResolution(
    RecordFieldOutcome Outcome,
    RecordField? Field,
    string? ReasonCode,
    IReadOnlyList<string> EditableLabels)
{
    internal static RecordFieldResolution Editable(RecordField field, IReadOnlyList<string> editableLabels) =>
        new(RecordFieldOutcome.Editable, field, null, editableLabels);

    internal static RecordFieldResolution NotEditable(RecordField field, IReadOnlyList<string> editableLabels) =>
        new(RecordFieldOutcome.NotEditable, field, RecordFieldSets.FieldNotEditableReasonCode, editableLabels);

    internal static RecordFieldResolution NotFound(IReadOnlyList<string> editableLabels) =>
        new(RecordFieldOutcome.NotFound, null, null, editableLabels);
}
