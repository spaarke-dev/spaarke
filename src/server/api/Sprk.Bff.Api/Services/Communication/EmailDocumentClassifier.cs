using Microsoft.Xrm.Sdk;

namespace Sprk.Bff.Api.Services.Communication;

/// <summary>What kind of email document a document read for a communication C is (task 158, owner ruling 2026-12-06 "Narrow the
/// mirror"; uac-r2 accepted).</summary>
public enum EmailDocumentClass
{
    /// <summary>An .eml archive of C: <c>sprk_isemailarchive</c> is true and <c>sprk_relatedcommunication</c> is C.</summary>
    Archive,

    /// <summary>A document saved under an archive of C: its <c>sprk_parentdocument</c> is an <see cref="Archive"/> of C.</summary>
    ArchiveChild,

    /// <summary>A document linked directly to C by an email creator: <c>sprk_relatedcommunication</c> is C, it is no archive, has
    /// no archive parent, and its <c>sprk_sourcetype</c> says Email Archive, Email Attachment or (#3880) Message Attachment.</summary>
    EmailAttachment,

    /// <summary>Every other document read for C: linked to C and nothing more (by hand, by an import, or by a creator that wrote no
    /// email source type), or one whose source type is missing or unknown (fail closed). It is never written, never pending, and
    /// is counted.</summary>
    LinkedOnly,
}

/// <summary>
/// THE one rule for which of an email communication C's documents move with it (task 158, owner ruling 2026-12-06, uac-r2 gate
/// checks 1-3): the email-document mirror's alignment passes (person, no-person, the marked retry, the plain writers' run) and
/// the fill-empty backfill both call <see cref="Classify"/>; neither keeps a copy of the rule.
/// </summary>
/// <remarks>
/// <para>The candidates are the documents <c>EmailDocumentFilingMirror</c> lists for C (every document whose
/// <c>sprk_relatedcommunication</c> is C, plus every document saved under an archive of C); the classifier only filters them.
/// A <see cref="EmailDocumentClass.LinkedOnly"/> document gets no write of any kind.</para>
/// <para><b>R2-S4 (uac-r2 review):</b> <c>sprk_sourcetype</c> is read here only to NARROW, never to grant or widen. The candidate set
/// is fixed first, by link columns only; a source type can only remove a directly linked document from it. A hand-linked document
/// whose source type someone edited to an email value would be written, and that stays safe: the edit needs Write on the document
/// and the write never leaves the candidate set. A missing or unknown source type is
/// <see cref="EmailDocumentClass.LinkedOnly"/>, never "moved".</para>
/// </remarks>
internal static class EmailDocumentClassifier
{
    /// <summary><c>sprk_sourcetype</c>: Email Archive (written by the inbound and outbound .eml creators).</summary>
    internal const int SourceTypeEmailArchive = 659490003;

    /// <summary><c>sprk_sourcetype</c>: Email Attachment (written by the inbound, outbound and Office-save attachment creators).</summary>
    internal const int SourceTypeEmailAttachment = 659490004;

    /// <summary><c>sprk_sourcetype</c>: Message Attachment (#3880, owner 2026-12-14: written by <c>MessageAttachmentMaterializer</c>
    /// for a file attached to a Message). It follows its Message as an Email Attachment follows its email
    /// (<see cref="EmailDocumentClass.EmailAttachment"/>).</summary>
    internal const int SourceTypeMessageAttachment = 659490007;

    /// <summary>The column the classifier reads besides the link columns the mirror already reads.</summary>
    internal const string SourceTypeColumn = "sprk_sourcetype";

    private const string RelatedCommunicationColumn = "sprk_relatedcommunication";
    private const string ParentDocumentColumn = "sprk_parentdocument";
    internal const string EmailArchiveColumn = "sprk_isemailarchive";
    internal const string CommunicationTypeColumn = "sprk_communicationtype";

    /// <summary>
    /// #3880: whether <paramref name="communication"/> is a kind whose documents follow it — an Email or a Message
    /// (<c>sprk_communicationtype</c>), and no other (a Teams message, an SMS or a notification is parked as before). The
    /// mirror's gates, the create helper and the manual backfill's listing all ask this one question.
    /// </summary>
    internal static bool HasFollowers(Entity communication)
    {
        ArgumentNullException.ThrowIfNull(communication);
        return communication.GetAttributeValue<OptionSetValue>(CommunicationTypeColumn)?.Value
            is (int)Models.CommunicationType.Email or (int)Models.CommunicationType.Message;
    }

    /// <summary>
    /// The class of each of <paramref name="documents"/> (as listed for <paramref name="communicationId"/>, children of its archives
    /// included), by document id. THE classifier: one method, called by the mirror and by the backfill.
    /// </summary>
    internal static IReadOnlyDictionary<Guid, EmailDocumentClass> Classify(IEnumerable<Entity> documents, Guid communicationId)
    {
        ArgumentNullException.ThrowIfNull(documents);
        var list = documents.ToList();

        var archives = list.Where(d => IsArchiveOf(d, communicationId)).Select(d => d.Id).ToHashSet();
        var classes = new Dictionary<Guid, EmailDocumentClass>();
        foreach (var document in list)
        {
            if (archives.Contains(document.Id))
                classes[document.Id] = EmailDocumentClass.Archive;
            else if (document.GetAttributeValue<EntityReference>(ParentDocumentColumn) is { } parent && archives.Contains(parent.Id))
                classes[document.Id] = EmailDocumentClass.ArchiveChild;
            else if (document.GetAttributeValue<EntityReference>(RelatedCommunicationColumn)?.Id == communicationId
                     && document.GetAttributeValue<OptionSetValue>(SourceTypeColumn)?.Value
                         is SourceTypeEmailArchive or SourceTypeEmailAttachment or SourceTypeMessageAttachment)
                classes[document.Id] = EmailDocumentClass.EmailAttachment;
            else
                classes[document.Id] = EmailDocumentClass.LinkedOnly;
        }

        return classes;
    }

    /// <summary>
    /// The communication-free form of <see cref="Classify"/>'s three moving classes, for a PENDING parent-document change (task 156b,
    /// uac-r2's narrowed <c>sprk_parentdocument</c> rule in <c>EmailDocumentWriteGate</c>): <paramref name="document"/> is an
    /// <see cref="EmailDocumentClass.Archive"/> (<c>sprk_isemailarchive</c> true), an <see cref="EmailDocumentClass.ArchiveChild"/>
    /// (<paramref name="parent"/>, the document its stored <c>sprk_parentdocument</c> names, is one), or an
    /// <see cref="EmailDocumentClass.EmailAttachment"/> (linked to a communication, with a follower source type: Email Archive, Email
    /// Attachment or (#3880) Message Attachment, exactly <see cref="Classify"/>'s set); otherwise
    /// <see langword="null"/>. It asks no communication to match, so it is a superset of the classes <see cref="Classify"/> gives
    /// for any one C: it fails toward "email document".
    /// </summary>
    internal static EmailDocumentClass? EmailClassOf(Entity document, Entity? parent)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (IsArchive(document))
            return EmailDocumentClass.Archive;
        if (parent is not null && IsArchive(parent))
            return EmailDocumentClass.ArchiveChild;
        return document.GetAttributeValue<EntityReference>(RelatedCommunicationColumn) is { } link && link.Id != Guid.Empty
               && document.GetAttributeValue<OptionSetValue>(SourceTypeColumn)?.Value
                   is SourceTypeEmailArchive or SourceTypeEmailAttachment or SourceTypeMessageAttachment
            ? EmailDocumentClass.EmailAttachment
            : null;
    }

    /// <summary>
    /// word-add-in-r1 task 172: whether <paramref name="document"/>, linked to an email, is a file of it: its <c>.eml</c> or an attachment.
    /// An Office save marks the <c>.eml</c> with <c>sprk_isemailarchive</c> only, so the source type alone is not enough.
    /// </summary>
    internal static bool IsFileOfEmail(Entity document) =>
        IsArchive(document)
        || document.GetAttributeValue<OptionSetValue>(SourceTypeColumn)?.Value is SourceTypeEmailArchive or SourceTypeEmailAttachment;

    private static bool IsArchive(Entity document) => document.GetAttributeValue<bool?>(EmailArchiveColumn) == true;

    private static bool IsArchiveOf(Entity document, Guid communicationId) =>
        document.GetAttributeValue<bool?>(EmailArchiveColumn) == true
        && document.GetAttributeValue<EntityReference>(RelatedCommunicationColumn)?.Id == communicationId;
}
