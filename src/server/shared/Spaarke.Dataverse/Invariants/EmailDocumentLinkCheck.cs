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
/// <para><b>What marks one.</b> The row supplies one of <see cref="EmailColumns"/>, or a source type of
/// <see cref="EmailSourceTypes"/>; a source type of any other kind than an option counts as one (fail closed).</para>
/// <para><b>Update.</b> Judged only when the payload supplies a mark. A stored document that names its communication is accepted; one
/// whose communication was not read is refused.</para>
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

    private const string SourceTypeColumn = "sprk_sourcetype";

    private const string CommunicationColumn = "sprk_relatedcommunication";

    /// <summary>The document columns that describe an email.</summary>
    public static FrozenSet<string> EmailColumns { get; } = new[]
    {
        "sprk_email", "sprk_emailbody", "sprk_emailcc", "sprk_emailconversationindex", "sprk_emaildate", "sprk_emaildirection",
        "sprk_emailfrom", "sprk_emailmessageid", "sprk_emailparentid", "sprk_emailsubject", "sprk_emailto",
        "sprk_emailtrackingtoken", "sprk_isemailarchive",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>The source types of a document that belongs to a communication: Email Archive, Email Attachment and Message
    /// Attachment.</summary>
    public static FrozenSet<int> EmailSourceTypes { get; } = new[] { 659490003, 659490004, 659490007 }.ToFrozenSet();

    /// <inheritdoc />
    public string Name => InvariantName;

    /// <inheritdoc />
    public CheckResult Check(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (row.Row.Attributes.Where(a => IsMark(a.Key, a.Value)).Select(a => a.Key).Order(StringComparer.Ordinal).FirstOrDefault()
            is not { } mark)
        {
            return CheckResult.Accept;
        }

        return row.Operation.ReadStored(CommunicationColumn).State switch
        {
            StoredValueState.Known => CheckResult.Accept,
            StoredValueState.Unread => CheckResult.Reject(UndecidedCode, CommunicationColumn,
                $"The stored '{CommunicationColumn}' of a document that comes from an email was not read, so it is not written."),
            _ => CheckResult.Reject(NoCommunicationCode, mark,
                $"'{mark}' says this document comes from an email or a message. Such documents cannot be loaded yet, because who may "
                + "see one depends on its communication; leave this document out of the file."),
        };
    }

    private static bool IsMark(string column, object? value) =>
        RowSupply.IsSupplied(value)
        && (EmailColumns.Contains(column)
            ? value is not false
            : string.Equals(column, SourceTypeColumn, StringComparison.OrdinalIgnoreCase)
              && (value is not OptionSetValue { Value: var type } || EmailSourceTypes.Contains(type)));
}
