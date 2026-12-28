using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Communication.Engine;

namespace Sprk.Bff.Api.Services.Communication;

/// <summary>What <see cref="EmailDocumentWriteGate"/> decided for one pending document write (task 156).</summary>
public enum EmailDocumentWriteDecision
{
    /// <summary>The write names no document link column: it is no re-file, and the writer goes on as before.</summary>
    Unchanged,

    /// <summary>The write names an identity link (<see cref="EmailDocumentWriteGate.IdentityLinkColumns"/>) it may not change:
    /// <see cref="EmailDocumentWriteGate.AlwaysRefusedColumns"/> on EVERY document, with nothing read; <c>sprk_parentdocument</c> by
    /// the narrowed parent-document rule (<see cref="EmailDocumentWriteRefusal.EmailDocumentParent"/>,
    /// <see cref="EmailDocumentWriteRefusal.ParentUnclassified"/>).</summary>
    RefuseIdentityLink,

    /// <summary>The document is not one the email-document mirror moves with a communication (a hand-linked document, one of
    /// an invoice submission, one of a communication that is no email, or one linked to no communication at all): it keeps its
    /// own re-file through the writer's existing path.</summary>
    OwnRefile,

    /// <summary>The document moves with its email communication C: the writer re-files C instead
    /// (<see cref="EmailDocumentWriteGateResult.Move"/>), and the mirror moves C's documents.</summary>
    DelegateToCommunication,

    /// <summary>The document moves with C, but the write cannot be read as one re-file of C
    /// (<see cref="EmailDocumentWriteGateResult.Refusal"/>): refused, nothing written.</summary>
    Refuse,
}

/// <summary>Why <see cref="EmailDocumentWriteDecision.Refuse"/> was decided (for logs and tests; never shown to a caller).</summary>
public enum EmailDocumentWriteRefusal
{
    /// <summary>Not refused.</summary>
    None,

    /// <summary>The write names more than one record: C moves to one record (Q8, "re-filing means moving").</summary>
    SeveralRecords,

    /// <summary>The write clears some of the document's filing lookups and names no record: neither a move nor an unfile.</summary>
    PartialClear,

    /// <summary>The write names a link column with no communication column (<see cref="EmailDocumentWriteGate.NonMappableColumns"/>),
    /// or a lookup whose target is not the column's table.</summary>
    NonMappable,

    /// <summary>The document is linked to one communication and saved under the .eml of another: which C moves is not known.</summary>
    CommunicationAmbiguous,

    /// <summary>C's document listing is larger than the mirror reads (<see cref="EmailDocumentFilingMirror.MaxEmailDocuments"/>),
    /// so the document's class cannot be decided (fail closed).</summary>
    ListingTooLarge,

    /// <summary>A <c>sprk_parentdocument</c> change on an email document (Archive, ArchiveChild or EmailAttachment, as stored; moving
    /// one away from its archive included), or one whose new parent is an email archive or an archive child (it would make the
    /// document an email document).</summary>
    EmailDocumentParent,

    /// <summary>A <c>sprk_parentdocument</c> change whose document or new parent could not be read app-only (a fault, a missing row,
    /// a target that is no document): refused, failing toward "email document".</summary>
    ParentUnclassified,

    /// <summary>The change set names one column twice under two spellings (a plain key beside its <c>@odata.bind</c>, two cases):
    /// which value the write sends is not known, so the gate cannot decide on it (task 156 review).</summary>
    DuplicateColumn,

    /// <summary>A <c>sprk_sourcetype</c> change (task 156 review) on an email document (Archive, ArchiveChild or EmailAttachment, as
    /// stored), or one setting an email source type (Email Archive, Email Attachment) on any other document: it would reclassify
    /// the document, and the next write would re-file it away from its communication, or move it with one.</summary>
    SourceTypeChange,

    /// <summary>A <c>sprk_sourcetype</c> change whose document could not be read app-only, or whose new value the writer did not give
    /// or the gate cannot read: refused, failing toward "email document".</summary>
    SourceTypeUnclassified,
}

/// <summary>
/// The value a pending write sends to <c>sprk_sourcetype</c>, for <see cref="EmailDocumentWriteGate.DecideAsync"/> (task 156
/// review). <see langword="default"/> means NOT GIVEN: a change set naming <c>sprk_sourcetype</c> without its value is refused
/// (fail closed), so a writer cannot let a new email source type through by forgetting to pass it.
/// </summary>
public readonly record struct EmailDocumentSourceTypeWrite
{
    /// <param name="value">The value as the writer holds it (see <see cref="EmailDocumentWriteGate.TryReadSourceType"/>);
    /// <see langword="null"/> is a clear.</param>
    public EmailDocumentSourceTypeWrite(object? value)
    {
        Value = value;
        Given = true;
    }

    /// <summary>The value the write sends.</summary>
    public object? Value { get; }

    /// <summary>Whether the writer gave the value (false for <see langword="default"/>).</summary>
    public bool Given { get; }
}

/// <summary>Where C goes when a write on one of its email documents is delegated to it (task 156, notes §3 and Q8).</summary>
public sealed class EmailDocumentCommunicationMove
{
    private EmailDocumentCommunicationMove(EntityReference? target, string? communicationColumn)
    {
        Target = target;
        CommunicationColumn = communicationColumn;
        CommunicationChanges = RegardingFieldMap.All.ToDictionary(
            m => m.RegardingField,
            m => string.Equals(m.RegardingField, communicationColumn, StringComparison.OrdinalIgnoreCase) ? target : null,
            StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The one record C moves to; <see langword="null"/> when C is unfiled.</summary>
    public EntityReference? Target { get; }

    /// <summary>Whether C is unfiled (every filing lookup of the document was cleared).</summary>
    public bool Unfiles => Target is null;

    /// <summary>The C regarding column <see cref="Target"/> goes to (<c>sprk_regardingmatter</c>, …); <see langword="null"/> when
    /// C is unfiled.</summary>
    public string? CommunicationColumn { get; }

    /// <summary>Every typed regarding lookup of C (<see cref="RegardingFieldMap.All"/>): <see cref="CommunicationColumn"/> set to
    /// <see cref="Target"/>, every other one cleared ("re-filing means moving"). All cleared when C is unfiled. The regarding
    /// pair (<c>sprk_regardingrecordid</c> / type) is the C re-file path's own business.</summary>
    public IReadOnlyDictionary<string, EntityReference?> CommunicationChanges { get; }

    internal static EmailDocumentCommunicationMove MoveTo(EntityReference target, string communicationColumn) =>
        new(target, communicationColumn);

    internal static EmailDocumentCommunicationMove Unfile() => new(null, null);
}

/// <summary>The answer of <see cref="EmailDocumentWriteGate.DecideAsync"/>.</summary>
public sealed record EmailDocumentWriteGateResult
{
    public required EmailDocumentWriteDecision Decision { get; init; }

    /// <summary>Why the write is refused, for <see cref="EmailDocumentWriteDecision.Refuse"/>; otherwise
    /// <see cref="EmailDocumentWriteRefusal.None"/>.</summary>
    public EmailDocumentWriteRefusal Refusal { get; init; }

    /// <summary>The column that decided a refusal (the identity link, or the non-mappable column), as a logical name.</summary>
    public string? Column { get; init; }

    /// <summary>The document's communication C when one was found (set for <see cref="EmailDocumentWriteDecision.DelegateToCommunication"/>).</summary>
    public Guid? CommunicationId { get; init; }

    /// <summary>The document's class within C's listing (<see cref="EmailDocumentClassifier.Classify"/>), when it was classified.</summary>
    public EmailDocumentClass? DocumentClass { get; init; }

    /// <summary>Whether C's filing was confirmed (Resolved) when read. A delegated re-file of an unconfirmed C also confirms it
    /// (owner answer D1, 2026-12-13).</summary>
    public bool CommunicationConfirmed { get; init; }

    /// <summary>Where C goes, for <see cref="EmailDocumentWriteDecision.DelegateToCommunication"/>.</summary>
    public EmailDocumentCommunicationMove? Move { get; init; }

    internal static EmailDocumentWriteGateResult Of(EmailDocumentWriteDecision decision) => new() { Decision = decision };
}

/// <summary>
/// THE decision, for a PENDING write on one <c>sprk_document</c>, whether it re-files an email document that moves with its
/// communication C (spaarkeai-word-add-in-r1 task 156, invariant E-1). Every generic document writer (PUT, the chat tool, the
/// playbook update node) asks it before it writes; the writer then refuses, writes as before, or re-files C instead.
/// </summary>
/// <remarks>
/// <para><b>Detection</b> keys on "any document link column touched" (<see cref="TriggerColumns"/>), never on the writer's own
/// parent changes: a write of only a related column (<c>sprk_relatedcontact</c>, …) skips the reparent, and is still a re-file.</para>
/// <para><b>Order.</b> (1) No trigger column → <see cref="EmailDocumentWriteDecision.Unchanged"/>, nothing read. (2) An identity link
/// of <see cref="AlwaysRefusedColumns"/> → <see cref="EmailDocumentWriteDecision.RefuseIdentityLink"/> on every document, nothing
/// read. (2b) A <c>sprk_parentdocument</c> change → the narrowed parent-document rule (uac-r2, 2026-12-15): refused when the
/// document as stored is an email document (<see cref="EmailDocumentClassifier.EmailClassOf"/>: Archive, ArchiveChild or
/// EmailAttachment), or when the new parent is an email archive or an archive child; both read app-only before the write, and a
/// fault or a missing row on either refuses (never falls through). Any other parent change goes on to (3) and keeps the writer's
/// own path (the PUT route's task 188 r4d checks).
/// (3) The document's C, read app-only: its own <c>sprk_relatedcommunication</c>, or the C of the .eml it is saved under
/// (<see cref="EmailDocumentCommunicationLink"/>, the reading <c>DocumentRefileCore</c> also uses). (4) The movable set, exactly the
/// mirror's: C has followers (an Email or, #3880, a Message: <see cref="EmailDocumentClassifier.HasFollowers"/>), no document of
/// C's whole listing is an invoice submission, <see cref="EmailDocumentClassifier.Classify"/> calls the document Archive, ArchiveChild or EmailAttachment, and it follows C as
/// stored (<see cref="EmailDocumentFilingMirror.FollowsAsStored"/>, uac-r2 review B4); anything else →
/// <see cref="EmailDocumentWriteDecision.OwnRefile"/>. (5) The inverse map (notes §3, <see cref="CommunicationColumnFor"/>): one
/// record named → move C there; every filing lookup cleared → unfile C; several records, a partial clear or a non-mappable column
/// → <see cref="EmailDocumentWriteDecision.Refuse"/>.</para>
/// <para><b>Reads only.</b> App-only, never as the caller: it classifies a row and plans; every right is asked by the writer, as
/// the caller, before anything is written (uac-r2 G1). A Dataverse fault propagates to the writer, whose own fault handling
/// applies; a listing too large to classify is refused (fail closed).</para>
/// <para>Component Justification (CLAUDE.md §11): (1) Existing — <see cref="EmailDocumentClassifier"/> and
/// <see cref="EmailDocumentFilingMirror"/> decide which of C's STORED documents move with C. (2) Extension — they decide for a stored
/// row after C moved; this decides for a pending write on one document, before anything is written, and maps the document's
/// columns back to C's (the mirror maps the other way); it calls the classifier, the mirror's listing and its email / submission
/// tests rather than copying them. (3) Cost of doing nothing — a generic writer re-files an email document on its own, and the
/// document ends up filed apart from its communication C (E-1 broken; the chat tool's link-column gap closes here).</para>
/// <para>Registered SCOPED in <c>CommunicationModule</c> (ADR-010: concrete), beside the mirror: it composes the app-only
/// <see cref="IGenericEntityService"/>.</para>
/// </remarks>
public sealed class EmailDocumentWriteGate
{
    private const string DocumentTable = "sprk_document";
    private const string CommunicationTable = "sprk_communication";
    private const string CommunicationTypeColumn = "sprk_communicationtype";
    private const string AssociationStatusColumn = "sprk_associationstatus";
    private const string CanonicalDocumentColumn = "sprk_canonicaldocument";

    /// <summary>The links that make a row an email document of C, or name its email: never written by a generic writer, on any
    /// document (notes §3).</summary>
    public static readonly IReadOnlySet<string> IdentityLinkColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        EmailDocumentCommunicationLink.RelatedCommunicationColumn,
        EmailDocumentCommunicationLink.ParentDocumentColumn,
        "sprk_email",
        EmailDocumentCommunicationLink.EmailArchiveColumn,
    };

    /// <summary>The columns refused on EVERY document with nothing read (uac-r2, 2026-12-15): every
    /// <see cref="IdentityLinkColumns"/> but <c>sprk_parentdocument</c>, which the narrowed parent-document rule decides, and the
    /// archive's recorded message key <c>sprk_emailmessageid</c> (uac-r2 review, 2026-12-15): a BFF-owned column
    /// (<c>InheritedAccessPermission.BffOwnedDocumentColumns</c>) that the capture-side link
    /// (<see cref="CrossPathLink.FindAndLinkArchiveDocumentsAsync"/>) keys on, so writing it chooses which communication an archive
    /// is linked to.</summary>
    public static readonly IReadOnlySet<string> AlwaysRefusedColumns = IdentityLinkColumns
        .Where(c => !string.Equals(c, EmailDocumentCommunicationLink.ParentDocumentColumn, StringComparison.OrdinalIgnoreCase))
        .Append(CrossPathLink.EmailMessageIdAttribute)
        .ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>The columns the parent-document rule reads on the document and on the new parent.</summary>
    private static readonly string[] ParentRuleColumns =
    [
        EmailDocumentCommunicationLink.RelatedCommunicationColumn,
        EmailDocumentCommunicationLink.ParentDocumentColumn,
        EmailDocumentCommunicationLink.EmailArchiveColumn,
        EmailDocumentClassifier.SourceTypeColumn,
    ];

    /// <summary>The filing links with no communication column (notes §3): every <see cref="DocumentLinkFields.All"/> column that is
    /// neither one <see cref="EmailDocumentFilingMap.OwnedColumns"/> maps nor an identity link, plus <c>sprk_canonicaldocument</c>
    /// (<c>sprk_relatedagreement</c>, <c>sprk_relatedtodo</c>, <c>sprk_relatedvendororg</c>, <c>sprk_canonicaldocument</c>, and the
    /// IP links <c>sprk_relatedipfamily</c> and <c>sprk_relatedipright</c>). Accepted (uac-r2, 2026-12-17): a generic update that sets an
    /// IP link on an email document is refused as <see cref="EmailDocumentWriteRefusal.NonMappable"/>, as the agreement and to-do links
    /// are; an email document is filed through its communication.</summary>
    public static readonly IReadOnlySet<string> NonMappableColumns = DocumentLinkFields.LogicalNames
        .Where(c => !EmailDocumentFilingMap.OwnedColumns.Contains(c, StringComparer.OrdinalIgnoreCase) && !IdentityLinkColumns.Contains(c))
        .Append(CanonicalDocumentColumn)
        .ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>THE set of document columns whose write makes the gate look (defined once): the identity links, every column the
    /// mapping owns (<see cref="EmailDocumentFilingMap.OwnedColumns"/>), the non-mappable links, and <c>sprk_sourcetype</c> (task 156
    /// review: it decides whether a linked document is an email attachment, so changing it reclassifies the document), and every
    /// <see cref="AlwaysRefusedColumns"/> column (<c>sprk_emailmessageid</c> included).</summary>
    public static readonly IReadOnlySet<string> TriggerColumns = IdentityLinkColumns
        .Concat(EmailDocumentFilingMap.OwnedColumns)
        .Concat(NonMappableColumns)
        .Append(EmailDocumentClassifier.SourceTypeColumn)
        .Concat(AlwaysRefusedColumns)
        .ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>The <c>sprk_sourcetype</c> values that make a document linked to a communication one of its email documents
    /// (<see cref="EmailDocumentClassifier"/>: Email Archive, Email Attachment, and (#3880) Message Attachment, which follows its
    /// Message as an Email Attachment follows its email).</summary>
    private static readonly IReadOnlySet<int> EmailSourceTypes = new HashSet<int>
    {
        EmailDocumentClassifier.SourceTypeEmailArchive,
        EmailDocumentClassifier.SourceTypeEmailAttachment,
        EmailDocumentClassifier.SourceTypeMessageAttachment,
    };

    /// <summary>
    /// The <c>sprk_sourcetype</c> value a pending write sends, as a writer read it (task 156 review): <see langword="null"/> (a
    /// clear), an <see cref="int"/>, an <see cref="OptionSetValue"/>, a numeric string or a <see cref="System.Text.Json.JsonElement"/>
    /// holding one of those. <see langword="false"/> for any other shape (refused).
    /// </summary>
    internal static bool TryReadSourceType(object? value, out int? sourceType)
    {
        sourceType = null;
        switch (value)
        {
            case null:
                return true;
            case int number:
                sourceType = number;
                return true;
            case long number when number is >= int.MinValue and <= int.MaxValue:
                sourceType = (int)number;
                return true;
            case decimal number when number == decimal.Truncate(number) && number is >= int.MinValue and <= int.MaxValue:
                sourceType = (int)number;
                return true;
            case double number when number == Math.Truncate(number) && number is >= int.MinValue and <= int.MaxValue:
                sourceType = (int)number;
                return true;
            case OptionSetValue option:
                sourceType = option.Value;
                return true;
            case string text when int.TryParse(text.Trim(), System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out var parsed):
                sourceType = parsed;
                return true;
            case System.Text.Json.JsonElement { ValueKind: System.Text.Json.JsonValueKind.Null }:
                return true;
            case System.Text.Json.JsonElement { ValueKind: System.Text.Json.JsonValueKind.Number } json when json.TryGetInt32(out var n):
                sourceType = n;
                return true;
            case System.Text.Json.JsonElement { ValueKind: System.Text.Json.JsonValueKind.String } json:
                return TryReadSourceType(json.GetString(), out sourceType);
            default:
                return false;
        }
    }

    private static readonly string[] CommunicationColumns =
        [.. new[] { CommunicationTypeColumn, AssociationStatusColumn }.Union(EmailDocumentFilingMirror.FollowsAsStoredColumns, StringComparer.OrdinalIgnoreCase)];

    private readonly IGenericEntityService _appOnly;
    private readonly ILogger<EmailDocumentWriteGate> _logger;

    /// <param name="appOnly">THE app-only <see cref="IGenericEntityService"/> (the BFF's own identity, as registered), the one the
    /// mirror lists C's documents through.</param>
    public EmailDocumentWriteGate(IGenericEntityService appOnly, ILogger<EmailDocumentWriteGate> logger)
    {
        _appOnly = appOnly ?? throw new ArgumentNullException(nameof(appOnly));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// The inverse map (notes §3): the C regarding column a document column's record goes to — <c>sprk_matter</c> and
    /// <c>sprk_relatedmatter</c> → <c>sprk_regardingmatter</c>, …, <c>sprk_relatedcontact</c> → <c>sprk_regardingperson</c>.
    /// Derived from <see cref="EmailDocumentFilingMap.OwnedColumns"/> and <see cref="RegardingFieldMap"/> (never a third table);
    /// <see langword="null"/> for any column the mapping does not own.
    /// </summary>
    public static string? CommunicationColumnFor(string documentColumn)
    {
        var column = SecureRootInheritance.NormalizeColumn(documentColumn);
        return EmailDocumentFilingMap.OwnedColumns.Contains(column, StringComparer.OrdinalIgnoreCase)
            ? RegardingFieldMap.FieldFor(FieldOf(column).TargetEntityLogicalName)
            : null;
    }

    /// <summary>
    /// Adds one change to a writer's change set keyed by its NORMALIZED column (<c>SecureRootInheritance.NormalizeColumn</c>:
    /// <c>sprk_Matter@odata.bind</c> → <c>sprk_matter</c>), so every reader of the set downstream sees logical names (task 156
    /// review). <see langword="false"/>, and the set unchanged, when the set already names that column: the write names it twice
    /// (a plain key beside its bind), and the writer refuses it as the gate refuses a duplicate
    /// (<see cref="EmailDocumentWriteRefusal.DuplicateColumn"/>).
    /// </summary>
    public static bool TryAddChange(IDictionary<string, EntityReference?> changes, string key, EntityReference? target)
    {
        ArgumentNullException.ThrowIfNull(changes);
        var column = SecureRootInheritance.NormalizeColumn(key);
        if (changes.ContainsKey(column))
            return false;

        changes[column] = target;
        return true;
    }

    /// <summary>
    /// Decides one pending write on document <paramref name="documentId"/> (see the class remarks).
    /// </summary>
    /// <param name="documentId">The document the write changes.</param>
    /// <param name="changes">Every column the write sets or clears, keyed by column (any spelling
    /// <c>SecureRootInheritance.NormalizeColumn</c> reads: <c>sprk_Matter@odata.bind</c>, <c>_sprk_matter_value</c>). For a lookup, the
    /// record it names, or <see langword="null"/> (or an empty id) for a clear. For any other column (<c>sprk_isemailarchive</c>, a
    /// name, a description) the value is not read: pass <see langword="null"/>.</param>
    /// <param name="ct">The writer's token; every read takes it.</param>
    /// <param name="sourceType">The value the write sends to <c>sprk_sourcetype</c> when <paramref name="changes"/> names it (task
    /// 156 review); <see langword="default"/> (not given) refuses such a change.</param>
    public async Task<EmailDocumentWriteGateResult> DecideAsync(
        Guid documentId, IReadOnlyDictionary<string, EntityReference?> changes, CancellationToken ct,
        EmailDocumentSourceTypeWrite sourceType = default)
    {
        ArgumentNullException.ThrowIfNull(changes);

        var linkChanges = changes
            .Select(c => (Column: SecureRootInheritance.NormalizeColumn(c.Key), Target: c.Value))
            .Where(c => TriggerColumns.Contains(c.Column))
            .ToArray();
        if (linkChanges.Length == 0)
            return EmailDocumentWriteGateResult.Of(EmailDocumentWriteDecision.Unchanged);

        // One value per column (task 156 review): a change set naming the same column twice under two spellings (a plain key
        // beside its bind) leaves the write to send one of them, and the gate would decide on the other. Refused, nothing read.
        if (changes.Keys.GroupBy(SecureRootInheritance.NormalizeColumn, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault(g => g.Count() > 1)?.Key is { } twice)
        {
            _logger.LogWarning(
                "Email document write gate: document {DocumentId}: the write names column {Column} twice; refused", documentId, twice);
            return Refused(EmailDocumentWriteRefusal.DuplicateColumn, twice, null);
        }

        // Every document, before anything is read: these identity links are never a generic writer's to change.
        if (linkChanges.FirstOrDefault(c => AlwaysRefusedColumns.Contains(c.Column)).Column is { } identityColumn)
        {
            _logger.LogWarning(
                "Email document write gate: document {DocumentId}: the write names the identity link {Column}; refused",
                documentId, identityColumn);
            return new EmailDocumentWriteGateResult
            {
                Decision = EmailDocumentWriteDecision.RefuseIdentityLink,
                Column = identityColumn,
            };
        }

        // Task 156 review: the source type decides whether a linked document is an email attachment. An email document's is never
        // a generic writer's to change, and no writer may make an ordinary document one.
        if (linkChanges.Any(c => string.Equals(c.Column, EmailDocumentClassifier.SourceTypeColumn, StringComparison.OrdinalIgnoreCase))
            && await RefuseSourceTypeChangeAsync(documentId, sourceType, ct).ConfigureAwait(false) is { } sourceTypeRefused)
        {
            return sourceTypeRefused;
        }

        // The narrowed parent-document rule: an email document's parent, or a parent that would make one, is refused.
        if (linkChanges.Any(c => string.Equals(c.Column, EmailDocumentCommunicationLink.ParentDocumentColumn, StringComparison.OrdinalIgnoreCase))
            && await RefuseParentChangeAsync(
                documentId,
                linkChanges.First(c => string.Equals(c.Column, EmailDocumentCommunicationLink.ParentDocumentColumn, StringComparison.OrdinalIgnoreCase)).Target,
                ct).ConfigureAwait(false) is { } parentRefused)
        {
            return parentRefused;
        }

        // The document's C: its own link, and the C of the .eml it is saved under.
        var document = await _appOnly.RetrieveAsync(
            DocumentTable, documentId, EmailDocumentCommunicationLink.DocumentColumns, ct).ConfigureAwait(false);
        var candidates = new HashSet<Guid>();
        if (EmailDocumentCommunicationLink.CommunicationOf(document) is { } own)
            candidates.Add(own);
        if (EmailDocumentCommunicationLink.ParentDocumentOf(document) is { } parentId)
        {
            var eml = await _appOnly.RetrieveAsync(
                DocumentTable, parentId, EmailDocumentCommunicationLink.ArchiveColumns, ct).ConfigureAwait(false);
            if (EmailDocumentCommunicationLink.ArchiveCommunicationOf(eml) is { } viaArchive)
                candidates.Add(viaArchive);
        }

        if (candidates.Count == 0)
            return EmailDocumentWriteGateResult.Of(EmailDocumentWriteDecision.OwnRefile);

        if (candidates.Count > 1)
        {
            _logger.LogWarning(
                "Email document write gate: document {DocumentId} is linked to one communication and saved under the .eml of " +
                "another; refused (fail closed)", documentId);
            return Refused(EmailDocumentWriteRefusal.CommunicationAmbiguous, null, null);
        }

        var communicationId = candidates.Single();
        var communication = await _appOnly.RetrieveAsync(
            CommunicationTable, communicationId, CommunicationColumns, ct).ConfigureAwait(false);
        if (!EmailDocumentFilingMirror.IsEmail(communication))
            return OwnRefile(communicationId, null);

        IReadOnlyList<Entity> listed;
        try
        {
            listed = await EmailDocumentFilingMirror.ReadEmailDocumentsAsync(_appOnly, communicationId, ct).ConfigureAwait(false);
        }
        catch (EmailDocumentFilingMirror.ListingTooLargeException)
        {
            _logger.LogWarning(
                "Email document write gate: document {DocumentId}: communication {CommunicationId} lists more documents than " +
                "can be classified; refused (fail closed)", documentId, communicationId);
            return Refused(EmailDocumentWriteRefusal.ListingTooLarge, null, communicationId);
        }

        // Invoice submission: decided over C's WHOLE listing, as the mirror decides it.
        if (listed.Any(EmailDocumentFilingMirror.IsSubmissionDocument))
            return OwnRefile(communicationId, null);

        var classes = EmailDocumentClassifier.Classify(listed, communicationId);
        var row = listed.FirstOrDefault(d => d.Id == documentId);
        if (row is null)
            return OwnRefile(communicationId, null);

        var documentClass = classes[documentId];
        if (documentClass == EmailDocumentClass.LinkedOnly)
            return OwnRefile(communicationId, documentClass);

        // Uac-r2 review B4 (2026-12-15): delegated only when the document FOLLOWS C as stored (the mirror's rule B: every record it
        // is filed to is one of C's filing, or of a valid marker's earlier filing). A document filed on its own keeps its own
        // re-file, asked as the caller on that document only; it never moves or confirms C.
        if (!EmailDocumentFilingMirror.FollowsAsStored(row, communication))
        {
            _logger.LogInformation(
                "Email document write gate: document {DocumentId} of communication {CommunicationId} is filed on its own; it keeps its "
                + "own re-file", documentId, communicationId);
            return OwnRefile(communicationId, documentClass);
        }

        return Plan(row, linkChanges, communicationId, documentClass, EmailDocumentFilingMirror.IsConfirmed(communication));
    }

    /// <summary>
    /// The narrowed parent-document rule (uac-r2, 2026-12-15): <see langword="null"/> when the change may go on to the writer's own
    /// path; otherwise the refusal. Refused when (i) the document as stored is an email document
    /// (<see cref="EmailDocumentClassifier.EmailClassOf"/>; moving one away from its archive included, and a clear too), or (ii) the
    /// new parent is an email archive or an archive child. Reads app-only, before the write; a fault, a missing row or a target that
    /// is no document refuses (<see cref="EmailDocumentWriteRefusal.ParentUnclassified"/>), never falls through.
    /// </summary>
    private async Task<EmailDocumentWriteGateResult?> RefuseParentChangeAsync(Guid documentId, EntityReference? newParent, CancellationToken ct)
    {
        try
        {
            var (row, storedParent) = await ReadForParentRuleAsync(documentId, ct).ConfigureAwait(false);
            if (EmailDocumentClassifier.EmailClassOf(row, storedParent) is { } documentClass)
            {
                _logger.LogWarning(
                    "Email document write gate: document {DocumentId} is an email document ({Class}); its parent document is not a " +
                    "generic writer's to change; refused", documentId, documentClass);
                return ParentRefused(EmailDocumentWriteRefusal.EmailDocumentParent, documentClass);
            }

            if (newParent is null || newParent.Id == Guid.Empty)
                return null;

            if (!string.Equals(newParent.LogicalName?.Trim(), DocumentTable, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"The new parent names table '{newParent.LogicalName}', not a document.");

            var (parent, parentsParent) = await ReadForParentRuleAsync(newParent.Id, ct).ConfigureAwait(false);
            if (EmailDocumentClassifier.EmailClassOf(parent, parentsParent) is EmailDocumentClass.Archive or EmailDocumentClass.ArchiveChild)
            {
                _logger.LogWarning(
                    "Email document write gate: document {DocumentId}: the new parent document would make it an email document; refused",
                    documentId);
                return ParentRefused(EmailDocumentWriteRefusal.EmailDocumentParent, null);
            }

            return null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex,
                "Email document write gate: document {DocumentId}: the document or its new parent could not be read; its parent " +
                "change is refused (fail closed)", documentId);
            return ParentRefused(EmailDocumentWriteRefusal.ParentUnclassified, null);
        }
    }

    /// <summary>
    /// The source-type rule (task 156 review): <see langword="null"/> when the change may go on; otherwise the refusal
    /// (<see cref="EmailDocumentWriteDecision.RefuseIdentityLink"/> on <c>sprk_sourcetype</c>). Refused when (i) the document as
    /// stored is an email document (<see cref="EmailDocumentClassifier.EmailClassOf"/>: Archive, ArchiveChild or EmailAttachment;
    /// any change, a clear included), or (ii) the new value is an email source type (Email Archive, Email Attachment, Message
    /// Attachment). A value the
    /// writer did not give or that cannot be read, a fault and a missing row refuse
    /// (<see cref="EmailDocumentWriteRefusal.SourceTypeUnclassified"/>), never fall through.
    /// </summary>
    private async Task<EmailDocumentWriteGateResult?> RefuseSourceTypeChangeAsync(
        Guid documentId, EmailDocumentSourceTypeWrite sourceType, CancellationToken ct)
    {
        try
        {
            var (row, storedParent) = await ReadForParentRuleAsync(documentId, ct).ConfigureAwait(false);
            if (EmailDocumentClassifier.EmailClassOf(row, storedParent) is { } documentClass)
            {
                _logger.LogWarning(
                    "Email document write gate: document {DocumentId} is an email document ({Class}); its source type is not a generic "
                    + "writer's to change; refused", documentId, documentClass);
                return SourceTypeRefused(EmailDocumentWriteRefusal.SourceTypeChange, documentClass);
            }

            if (!sourceType.Given || !TryReadSourceType(sourceType.Value, out var value))
            {
                _logger.LogWarning(
                    "Email document write gate: document {DocumentId}: the new source type was not given or cannot be read; refused "
                    + "(fail closed)", documentId);
                return SourceTypeRefused(EmailDocumentWriteRefusal.SourceTypeUnclassified, null);
            }

            if (value is { } type && EmailSourceTypes.Contains(type))
            {
                _logger.LogWarning(
                    "Email document write gate: document {DocumentId}: the write would give it an email source type ({SourceType}); "
                    + "refused", documentId, type);
                return SourceTypeRefused(EmailDocumentWriteRefusal.SourceTypeChange, null);
            }

            return null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex,
                "Email document write gate: document {DocumentId} could not be read; its source-type change is refused (fail closed)",
                documentId);
            return SourceTypeRefused(EmailDocumentWriteRefusal.SourceTypeUnclassified, null);
        }
    }

    private static EmailDocumentWriteGateResult SourceTypeRefused(EmailDocumentWriteRefusal refusal, EmailDocumentClass? documentClass) => new()
    {
        Decision = EmailDocumentWriteDecision.RefuseIdentityLink,
        Refusal = refusal,
        Column = EmailDocumentClassifier.SourceTypeColumn,
        DocumentClass = documentClass,
    };

    /// <summary>A document as stored, and the document its stored <c>sprk_parentdocument</c> names (app-only). A missing row throws.</summary>
    private async Task<(Entity Row, Entity? Parent)> ReadForParentRuleAsync(Guid documentId, CancellationToken ct)
    {
        var row = await _appOnly.RetrieveAsync(DocumentTable, documentId, ParentRuleColumns, ct).ConfigureAwait(false)
                  ?? throw new InvalidOperationException($"Document {documentId} was not found.");
        if (EmailDocumentCommunicationLink.ParentDocumentOf(row) is not { } parentId)
            return (row, null);

        var parent = await _appOnly.RetrieveAsync(DocumentTable, parentId, ParentRuleColumns, ct).ConfigureAwait(false)
                     ?? throw new InvalidOperationException($"Document {parentId} was not found.");
        return (row, parent);
    }

    private static EmailDocumentWriteGateResult ParentRefused(EmailDocumentWriteRefusal refusal, EmailDocumentClass? documentClass) => new()
    {
        Decision = EmailDocumentWriteDecision.RefuseIdentityLink,
        Refusal = refusal,
        Column = EmailDocumentCommunicationLink.ParentDocumentColumn,
        DocumentClass = documentClass,
    };

    /// <summary>The inverse map over a movable document's link changes (notes §3, Q8).</summary>
    private EmailDocumentWriteGateResult Plan(
        Entity row,
        IReadOnlyList<(string Column, EntityReference? Target)> linkChanges,
        Guid communicationId,
        EmailDocumentClass documentClass,
        bool confirmed)
    {
        if (linkChanges.FirstOrDefault(c => NonMappableColumns.Contains(c.Column)).Column is { } nonMappable)
            return Refused(EmailDocumentWriteRefusal.NonMappable, nonMappable, communicationId, documentClass);

        var records = new HashSet<(string Table, Guid Id)>();
        var cleared = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        EntityReference? named = null;
        foreach (var (column, target) in linkChanges)
        {
            // The source type is no filing link (its rule refused it on every email document above).
            if (string.Equals(column, EmailDocumentClassifier.SourceTypeColumn, StringComparison.OrdinalIgnoreCase))
                continue;

            if (target is null || target.Id == Guid.Empty)
            {
                cleared.Add(column);
                continue;
            }

            var table = FieldOf(column).TargetEntityLogicalName;
            if (!string.Equals(target.LogicalName?.Trim(), table, StringComparison.OrdinalIgnoreCase))
                return Refused(EmailDocumentWriteRefusal.NonMappable, column, communicationId, documentClass);

            if (records.Add((table.ToLowerInvariant(), target.Id)))
                named = new EntityReference(table, target.Id);
        }

        if (records.Count > 1)
            return Refused(EmailDocumentWriteRefusal.SeveralRecords, null, communicationId, documentClass);

        EmailDocumentCommunicationMove move;
        if (named is not null)
        {
            move = EmailDocumentCommunicationMove.MoveTo(named, RegardingFieldMap.FieldFor(named.LogicalName)!);
        }
        else
        {
            // Only clears: an unfile when the document is left filed under nothing the mapping owns; otherwise a partial clear.
            var stillFiled = EmailDocumentFilingMap.OwnedColumns.FirstOrDefault(c =>
                !cleared.Contains(c) && row.GetAttributeValue<EntityReference>(c) is { } held && held.Id != Guid.Empty);
            if (stillFiled is not null)
                return Refused(EmailDocumentWriteRefusal.PartialClear, null, communicationId, documentClass);

            move = EmailDocumentCommunicationMove.Unfile();
        }

        return new EmailDocumentWriteGateResult
        {
            Decision = EmailDocumentWriteDecision.DelegateToCommunication,
            CommunicationId = communicationId,
            DocumentClass = documentClass,
            CommunicationConfirmed = confirmed,
            Move = move,
        };
    }

    private EmailDocumentWriteGateResult Refused(
        EmailDocumentWriteRefusal refusal, string? column, Guid? communicationId, EmailDocumentClass? documentClass = null)
    {
        if (refusal is not (EmailDocumentWriteRefusal.CommunicationAmbiguous or EmailDocumentWriteRefusal.ListingTooLarge
            or EmailDocumentWriteRefusal.DuplicateColumn))
        {
            _logger.LogWarning(
                "Email document write gate: a write on an email document of communication {CommunicationId} cannot be read as " +
                "one re-file of it ({Refusal}, column {Column}); refused", communicationId, refusal, column);
        }

        return new EmailDocumentWriteGateResult
        {
            Decision = EmailDocumentWriteDecision.Refuse,
            Refusal = refusal,
            Column = column,
            CommunicationId = communicationId,
            DocumentClass = documentClass,
        };
    }

    private static EmailDocumentWriteGateResult OwnRefile(Guid communicationId, EmailDocumentClass? documentClass) => new()
    {
        Decision = EmailDocumentWriteDecision.OwnRefile,
        CommunicationId = communicationId,
        DocumentClass = documentClass,
    };

    private static DocumentLinkField FieldOf(string column) =>
        DocumentLinkFields.All.Single(f => string.Equals(f.LogicalName, column, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// THE reading of which communication a document belongs to (task 156): its own <c>sprk_relatedcommunication</c>, or the
/// <c>sprk_relatedcommunication</c> of the .eml archive (<c>sprk_isemailarchive</c>) its <c>sprk_parentdocument</c> names (review
/// R2-S4). Shared by <c>DocumentRefileCore</c>'s no-caller read and <see cref="EmailDocumentWriteGate"/>: the columns each read and
/// the tests on each row, never two copies.
/// </summary>
internal static class EmailDocumentCommunicationLink
{
    internal const string RelatedCommunicationColumn = "sprk_relatedcommunication";
    internal const string ParentDocumentColumn = "sprk_parentdocument";
    internal const string EmailArchiveColumn = "sprk_isemailarchive";

    /// <summary>The columns read on the document itself.</summary>
    internal static string[] DocumentColumns => [RelatedCommunicationColumn, ParentDocumentColumn];

    /// <summary>The columns read on the document its <c>sprk_parentdocument</c> names.</summary>
    internal static string[] ArchiveColumns => [RelatedCommunicationColumn, EmailArchiveColumn];

    /// <summary>Whether <paramref name="document"/>'s own <c>sprk_relatedcommunication</c> is <paramref name="communicationId"/>.</summary>
    internal static bool LinksTo(Entity document, Guid communicationId) =>
        document.GetAttributeValue<EntityReference>(RelatedCommunicationColumn)?.Id == communicationId;

    /// <summary>The communication <paramref name="document"/>'s own <c>sprk_relatedcommunication</c> names; <see langword="null"/> when none.</summary>
    internal static Guid? CommunicationOf(Entity document) =>
        document.GetAttributeValue<EntityReference>(RelatedCommunicationColumn) is { } link && link.Id != Guid.Empty ? link.Id : null;

    /// <summary>The document <paramref name="document"/>'s <c>sprk_parentdocument</c> names; <see langword="null"/> when none.</summary>
    internal static Guid? ParentDocumentOf(Entity document) =>
        document.GetAttributeValue<EntityReference>(ParentDocumentColumn) is { } parent && parent.Id != Guid.Empty ? parent.Id : null;

    /// <summary>The communication <paramref name="eml"/> is the .eml archive of; <see langword="null"/> when it is no archive or
    /// is linked to none.</summary>
    internal static Guid? ArchiveCommunicationOf(Entity eml) =>
        eml.GetAttributeValue<bool?>(EmailArchiveColumn) == true ? CommunicationOf(eml) : null;
}
