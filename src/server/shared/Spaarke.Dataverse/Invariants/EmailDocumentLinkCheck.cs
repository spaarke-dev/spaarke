using System.Collections.Frozen;
using Microsoft.Xrm.Sdk;

namespace Spaarke.Dataverse.Invariants;

/// <summary>
/// No load creates a document that comes from an email or a message yet (spaarke-data-onboarding-r1 task 015 slice 4d-3; uac-r2
/// ruling, 2026-12-23). Who may see one depends on its communication, and no source row may name that
/// (<see cref="RecordColumnSupply"/>). Spaarke's own save makes such a document Restricted until it is linked; a load has no such
/// step. So the row is refused, and a loader leaves the document out of the file.
/// </summary>
/// <remarks>
/// <para><b>What marks one.</b> The row supplies one of <see cref="EmailColumns"/>, a related communication, any relationship type
/// (its one option is Email Attachment), a source type of <see cref="EmailSourceTypes"/> or the document type Email. A type of any
/// other kind than an option counts as a mark (fail closed).</para>
/// <para><b>A document under another document</b> cannot be loaded yet either: that document may be an email. It has its own text,
/// because no source row may name the parent document.</para>
/// <para><b>Not a mark: a <c>.msg</c> or <c>.eml</c> file name</b> (uac-r2 ruling). Such a file with no mark is an ordinary document,
/// as when a person uploads it: <c>DocumentRecordService.buildRecordPayload</c> (Spaarke.UI.Components) sends its name, size,
/// description and parent for every kind of file.</para>
/// <para><b>Update.</b> Judged only when the payload supplies a mark. A stored document that names its communication is accepted; one
/// whose communication was not read is refused. A payload that names a parent document is refused whatever is stored.</para>
/// <para><b>First.</b> It runs before row 1, which refuses some marks and the communication itself and says to omit them: a loader
/// that did so would load the document as an ordinary one.</para>
/// <para><b>To open it</b> (uac-r2): the communication gets its own supplier rule, it is already stored or in an earlier chunk, and
/// it counts among the document's parents for the level.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: the BFF's <c>EmailDocumentClassifier</c>, which sorts documents
/// of a known communication. Extension: it answers another question, and the job cannot reference it. Cost of doing nothing: an
/// email file whose email is unknown would load as Standard.</para>
/// </remarks>
public sealed class EmailDocumentLinkCheck : IRowCheck
{
    /// <summary>The invariant's name.</summary>
    public const string InvariantName = "EmailDocumentHasItsCommunication";

    /// <summary>Its position among the document's checks: before row 1 (<see cref="ServerOwnedColumnsCheck.Order"/>).</summary>
    public const int Order = 190;

    /// <summary>The document comes from an email or a message, and no stored communication is known for it.</summary>
    public const string NoCommunicationCode = "invariant.email_document.no_communication";

    /// <summary>Whether the stored document names a communication was not read.</summary>
    public const string UndecidedCode = "invariant.email_document.undecided";

    /// <summary>The document is filed under another document.</summary>
    public const string ParentDocumentCode = "invariant.email_document.parent_document";

    private const string ParentDocumentColumn = "sprk_parentdocument";

    private const string SourceTypeColumn = "sprk_sourcetype";

    private const string DocumentTypeColumn = "sprk_documenttype";

    private const string RelationshipTypeColumn = "sprk_relationshiptype";

    private const string CommunicationColumn = "sprk_relatedcommunication";

    /// <summary>The document columns that describe an email.</summary>
    public static FrozenSet<string> EmailColumns { get; } = new[]
    {
        "sprk_email", "sprk_emailbody", "sprk_emailcc", "sprk_emailconversationindex", "sprk_emaildate", "sprk_emaildirection",
        "sprk_emailfrom", "sprk_emailmessageid", "sprk_emailparentid", "sprk_emailsubject", "sprk_emailto",
        "sprk_emailtrackingtoken", "sprk_isemailarchive",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>The source types of a document that belongs to a communication: Email Received, Email Sent, Email Archive, Email
    /// Attachment and Message Attachment.</summary>
    public static FrozenSet<int> EmailSourceTypes { get; } =
        new[] { 659490001, 659490002, 659490003, 659490004, 659490007 }.ToFrozenSet();

    /// <summary>The document type Email.</summary>
    public const int EmailDocumentType = 100000006;

    /// <inheritdoc />
    public string Name => InvariantName;

    /// <inheritdoc />
    public CheckResult Check(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs)
    {
        ArgumentNullException.ThrowIfNull(row);

        // The registry has already refused a key that is not a canonical logical name, so names are compared as they are.
        var supplied = row.Row.Attributes.Where(a => RowSupply.IsSupplied(a.Value)).ToList();
        var filing = supplied.Any(a => a.Key == ParentDocumentColumn)
            ? CheckResult.Reject(ParentDocumentCode, ParentDocumentColumn,
                "Documents under another document cannot be loaded yet; leave this document out of the file.", isLasting: true)
            : CheckResult.Accept;
        var marks = supplied.Where(a => IsMark(a.Key, a.Value)).Select(a => a.Key).Order(StringComparer.Ordinal).ToList();
        if (marks.Count == 0)
        {
            return filing;
        }

        // The communication itself is named last: another mark says more about the row.
        var mark = marks.FirstOrDefault(m => m != CommunicationColumn) ?? CommunicationColumn;

        return row.Operation.ReadStored(CommunicationColumn).State switch
        {
            StoredValueState.Known => filing,
            StoredValueState.Unread => CheckResult.Reject(UndecidedCode, CommunicationColumn,
                $"The stored '{CommunicationColumn}' of a document that comes from an email was not read, so it is not written."),
            _ => CheckResult.Reject(NoCommunicationCode, mark,
                $"'{mark}' says this document comes from an email or a message. Such documents cannot be loaded yet, because who may "
                + "see one depends on its communication; leave this document out of the file.",
                isLasting: row.Operation.Kind == InvariantOperationKind.Create), // a stored document can come to name its communication
        };
    }

    /// <summary>Whether the stored document is known to name its communication, so that a mark on it is accepted.</summary>
    internal static bool NamesItsCommunication(InvariantOperation operation) =>
        operation.ReadStored(CommunicationColumn).State == StoredValueState.Known;

    /// <summary>Whether a supplied <paramref name="value"/> marks an email.</summary>
    internal static bool IsMark(string column, object? value) => column switch
    {
        CommunicationColumn or RelationshipTypeColumn => true,
        SourceTypeColumn => value is not OptionSetValue { Value: var type } || EmailSourceTypes.Contains(type),
        DocumentTypeColumn => value is not OptionSetValue { Value: var type } || type == EmailDocumentType,
        _ => EmailColumns.Contains(column) && value is not false,
    };
}
