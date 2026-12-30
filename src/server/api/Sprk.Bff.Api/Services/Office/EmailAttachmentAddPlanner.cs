using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Models.Office;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Documents;
using Sprk.Bff.Api.Services.Email;
using Sprk.Bff.Api.Workers.Office;
using Sprk.Bff.Api.Workers.Office.Messages;

namespace Sprk.Bff.Api.Services.Office;

/// <summary>
/// spaarkeai-word-add-in-r1 task 138 (#2209): which attachments of an email ALREADY saved as a <c>.eml</c> document a
/// re-save names that are not yet saved under it. Read-only: it creates nothing.
/// </summary>
/// <remarks>
/// <para>The answer is taken from the stored state, never from the client: the attachments of the STORED <c>.eml</c>, through
/// the ONE selection the upload-finalization worker also calls (<see cref="SelectAttachments"/>: converter, noise filter,
/// selection, "can be created"), minus the attachments the <c>.eml</c> already has a child document for
/// (<see cref="IsAlreadySaved"/>; task 145: by content for a repeated name, <see cref="DecideAddAsync"/>). The worker applies
/// <see cref="DecideAddAsync"/> too when it creates the children, so the save's answer and the worker's work cannot drift apart. The children are read first: a selection whose every name
/// already has one reads no SPE bytes.</para>
/// <para>Notes: <c>projects/spaarkeai-word-add-in-r1/notes/138-email-resave-add-attachments.md</c>.</para>
/// </remarks>
public class EmailAttachmentAddPlanner
{
    private readonly IDocumentDataverseService _documents;
    private readonly IGenericEntityService _entities;
    private readonly SpeFileStore _speFileStore;
    private readonly IEmailToEmlConverter _emlConverter;
    private readonly AttachmentFilterService _attachmentFilter;
    private readonly ITenantCache _cache;
    private readonly IConfiguration _configuration;
    private readonly TimeProvider _time;
    private readonly OfficeStorageUploader _storageUploader;
    private readonly RecordContainerResolver _containerResolver;
    private readonly ILogger<EmailAttachmentAddPlanner> _logger;

    /// <summary>
    /// The phase a save that queued an attachments-only finalization records on its job.
    /// </summary>
    internal const string AttachmentsQueuedPhase = "AttachmentsQueued";

    /// <summary>
    /// Task 141 review (F2): the stage the upload-finalization worker records when an attachments-only finalization created
    /// every attachment it was queued with. The job's status read reports it as the job's phase
    /// (<see cref="OfficeJobStatusService.ToEffectiveView"/>), so the pane knows the add is finished.
    /// </summary>
    internal const string AttachmentsAddedPhase = "AttachmentsAdded";

    /// <summary>
    /// Task 141 review (F2): the stage the worker records (with <c>sprk_status</c> Failed and the names not created in
    /// <c>sprk_errormessage</c>) when an attachments-only finalization finished WITHOUT creating every attachment it was
    /// queued with. The status read reports it as the job's phase, with that error.
    /// </summary>
    internal const string AttachmentsIncompletePhase = "AttachmentsIncomplete";

    /// <summary>The error code of an <see cref="AttachmentsIncompletePhase"/> job.</summary>
    internal const string AttachmentsNotCreatedErrorCode = "OFFICE_ATTACHMENTS_NOT_ADDED";

    public EmailAttachmentAddPlanner(
        IDocumentDataverseService documents,
        IGenericEntityService entities,
        SpeFileStore speFileStore,
        IEmailToEmlConverter emlConverter,
        AttachmentFilterService attachmentFilter,
        ITenantCache cache,
        IConfiguration configuration,
        TimeProvider time,
        OfficeStorageUploader storageUploader,
        RecordContainerResolver containerResolver,
        ILogger<EmailAttachmentAddPlanner> logger)
    {
        _storageUploader = storageUploader ?? throw new ArgumentNullException(nameof(storageUploader));
        _containerResolver = containerResolver ?? throw new ArgumentNullException(nameof(containerResolver));
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _documents = documents ?? throw new ArgumentNullException(nameof(documents));
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _speFileStore = speFileStore ?? throw new ArgumentNullException(nameof(speFileStore));
        _emlConverter = emlConverter ?? throw new ArgumentNullException(nameof(emlConverter));
        _attachmentFilter = attachmentFilter ?? throw new ArgumentNullException(nameof(attachmentFilter));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// The <c>.eml</c> document a re-save would add attachments under, and the names of the attachments to add.
    /// </summary>
    /// <param name="EmlDocumentId">The existing <c>.eml</c> document.</param>
    /// <param name="DriveId">Its SPE drive.</param>
    /// <param name="ItemId">Its SPE item.</param>
    /// <param name="EmlFileName">Its stored file name (the children's "attachment from" name).</param>
    /// <param name="EmlFileSize">Its size.</param>
    /// <param name="AttachmentNames">The attachments to add, by file name; empty when the plan only reports
    /// <see cref="NotStored"/> or <see cref="NotSaveable"/>.</param>
    public sealed record Plan(
        Guid EmlDocumentId,
        string DriveId,
        string ItemId,
        string EmlFileName,
        long EmlFileSize,
        IReadOnlyList<string> AttachmentNames)
    {
        /// <summary>
        /// The names the selection asked for that the stored <c>.eml</c> does not hold (the first save left them out: unreadable
        /// or too big then). They cannot be added: the app creates children only from the stored <c>.eml</c>, never from the
        /// request's own bytes. Reported, so the user is told instead of seeing "Saved".
        /// </summary>
        public IReadOnlyList<string> NotStored { get; init; } = Array.Empty<string>();

        /// <summary>Task 171: the add was accepted only because Spaarke itself keeps the <c>.eml</c> in the shared email archive
        /// (set by the save; <c>UploadFinalizationPayload.BesideArchivedEml</c>).</summary>
        public bool BesideArchivedEml { get; init; }

        /// <summary>
        /// Task 141 review: the names the selection asked for that the stored <c>.eml</c> DOES hold but an email save never
        /// creates a document for: the noise filter drops them (<see cref="AttachmentFilterService"/>: a calendar file, a
        /// blocked extension, an inline or signature image, a tiny image, an oversized file) or they have no content
        /// (<see cref="CanBeCreated"/>), and no child saves them. They can never be added, by this save or a new one, so they
        /// are reported (never answered as "nothing to add", which the pane would show as saved). Kept apart from
        /// <see cref="NotStored"/> because the reason differs: these are in the stored <c>.eml</c>, but no save creates them.
        /// </summary>
        public IReadOnlyList<string> NotSaveable { get; init; } = Array.Empty<string>();

        /// <summary>
        /// Task 141 review: the <c>.eml</c> row's own <c>sprk_relatedcommunication</c>, read with its filing (named add only;
        /// <see langword="null"/> when it has none, and on task 138's key-matched add). The children of a named add are linked to
        /// this communication, never to one found from the request.
        /// </summary>
        public Guid? CommunicationId { get; init; }

        /// <summary>
        /// Task 141 review (F4): the <c>.eml</c> row's own <c>sprk_emailmessageid</c> (named add only; <see langword="null"/> when
        /// the row has none, and on task 138's key-matched add). The children of a named add carry it as their parent email's
        /// message id, never the request's.
        /// </summary>
        public string? EmlMessageId { get; init; }

        /// <summary>
        /// Task 141 review (F4): the <c>.eml</c> row's own <c>sprk_emailconversationindex</c> (named add only, as
        /// <see cref="EmlMessageId"/>). The children of a named add carry it, never the request's conversation id.
        /// </summary>
        public string? EmlConversationIndex { get; init; }

        /// <summary>Whether this plan is for an add that NAMED its saved email (task 141), not task 138's key-matched add.</summary>
        public bool NamedEmail { get; init; }

        /// <summary>
        /// Task 145: the attachments to add, one per stored part, each by its name and the SHA-256 of the part's bytes (read from
        /// the stored <c>.eml</c>, so exact). The add's job selects by these, so of two attachments with one name it creates only
        /// the one not yet saved. Empty when <see cref="AttachmentNames"/> is.
        /// </summary>
        public IReadOnlyList<Workers.Office.Messages.SelectedAttachmentPayload> Picks { get; init; } =
            Array.Empty<Workers.Office.Messages.SelectedAttachmentPayload>();

        /// <summary>
        /// Task 155e (F3): the <c>.eml</c> row's own filing (<see cref="FilingOf"/>), read in this plan's one read of the row, for
        /// the add to copy onto its new children; <see langword="null"/> when the row names no filing record.
        /// </summary>
        public EmlFiling? Filing { get; init; }
    }

    /// <summary>
    /// Task 155e (F3): an <c>.eml</c> row's own filing as stored: the record each filing lookup it holds names (the direct and
    /// related columns <see cref="EmailDocumentFilingMap.OwnedColumns"/> lists), its owner team, and its Access Permission with its
    /// record — both, or neither when the row holds a value without its record (a create stages a value only with its record).
    /// </summary>
    /// <param name="Targets">Lookup column → the record it names; never empty.</param>
    /// <param name="OwningTeamId">The row's <c>ownerid</c> when it is a team; otherwise <see langword="null"/>.</param>
    public sealed record EmlFiling(
        IReadOnlyDictionary<string, Microsoft.Xrm.Sdk.EntityReference?> Targets,
        Guid? OwningTeamId,
        int? AccessPermission,
        string? AccessRecord);

    /// <summary>
    /// The plan for a re-save of an email whose earlier save created <paramref name="emlDocumentId"/> on
    /// <paramref name="emlItemId"/>, or <see langword="null"/> when there is nothing to add or report: the selection names no
    /// attachment that is not already saved, or the <c>.eml</c> no longer exists or no longer points at that item.
    /// </summary>
    /// <param name="selection"><c>null</c> = every attachment; a list = those names. The caller never passes <c>[]</c>
    /// (none): there is no add operation for it.</param>
    /// <param name="targetLogicalName">The logical name of the record the request files to (<see cref="DocumentAssociationMap.ToLogicalName"/>).</param>
    /// <param name="targetRecordId">That record's id.</param>
    /// <remarks>
    /// <para>A read that fails throws: the caller answers the save as it would without this task (a duplicate).</para>
    /// <para>The <c>.eml</c> must still be filed to the request's record (<see cref="IsFiledTo"/>): the job that named it was
    /// found by an idempotency key, which says nothing about WHERE the email was filed (the client may send its own key, and
    /// the <c>.eml</c> may have been re-filed since). Otherwise nothing is added.</para>
    /// <para>Task 155h: with <paramref name="filedAs"/> (the targets of the save's 155 decision for an <c>.eml</c> filed like its
    /// Resolved communication), the <c>.eml</c> must instead be filed exactly as those targets (<see cref="IsFiledExactlyAs"/>);
    /// the request's record is not compared.</para>
    /// </remarks>
    public async Task<Plan?> PlanAsync(
        Guid emlDocumentId,
        string emlItemId,
        IReadOnlyCollection<string>? selection,
        string? targetLogicalName,
        Guid targetRecordId,
        CancellationToken cancellationToken,
        IReadOnlyCollection<SelectedAttachmentPayload>? picks = null,
        IReadOnlyDictionary<string, Microsoft.Xrm.Sdk.EntityReference?>? filedAs = null)
        => (await PlanCoreAsync(
            emlDocumentId, emlItemId, selection, targetLogicalName, targetRecordId, cancellationToken, picks: picks, filedAs: filedAs)).Plan;

    /// <summary>
    /// Task 155h: the <c>.eml</c> row's own <c>sprk_relatedcommunication</c> (app-only), or <see langword="null"/> when it has none or
    /// the row is gone. A read that faults throws: the caller answers the re-save as a duplicate.
    /// </summary>
    internal async Task<Guid?> CommunicationOfEmlAsync(Guid emlDocumentId, CancellationToken cancellationToken)
    {
        var row = await _entities.RetrieveAsync("sprk_document", emlDocumentId, [RelatedCommunicationColumn], cancellationToken);
        return CommunicationOf(row);
    }

    /// <summary>
    /// Task 141: why <see cref="PlanForSavedEmailAsync"/> has no plan to act on.
    /// </summary>
    public enum SavedEmailOutcome
    {
        /// <summary>There is a plan: names to add, names the <c>.eml</c> does not hold, or both.</summary>
        Planned,

        /// <summary>Every name asked for already has a child document: nothing to add or report.</summary>
        NothingToAdd,

        /// <summary>
        /// The document is gone, is not a saved email (the email archive itself, <see cref="IsSavedEmail"/>), is an invoice
        /// submission's email (task 141 review, F5), or has no file to read the attachments from.
        /// </summary>
        NotASavedEmail,

        /// <summary>
        /// The <c>.eml</c> is not filed to the request's record, or — task 143 — the request names no record and the <c>.eml</c> is
        /// filed to one, by THE filed rule (<see cref="IsPlacedHereAsync"/>: its own record link, else its communication's).
        /// </summary>
        NotFiledToTheRecord,

        /// <summary>The stored <c>.eml</c> could not be read, or — task 143 — the <c>.eml</c> has no record link of its own and its
        /// communication could not be read (<see cref="IsPlacedHereAsync"/>), so where it is filed is not known.</summary>
        Unreadable,

        /// <summary>
        /// Task 141 review: the request's email is not the email the named <c>.eml</c> stores (<see cref="IsTheNamedEmailAsync"/>).
        /// </summary>
        NotThisEmail,
    }

    /// <summary>
    /// Task 141 review: the keys of the email a named add's request describes: its RFC Message-ID
    /// (<see cref="OfficeEmailEnricher.ResolveRfcMessageId"/>) and its Exchange item id
    /// (<see cref="OfficeEmailEnricher.ResolveExchangeItemId"/>).
    /// </summary>
    public sealed record RequestEmailKeys(string? RfcMessageId, string? ExchangeItemId);

    /// <summary><c>sprk_document</c>'s stored message id (the Office save writes the RFC Message-ID, or an item id before task 121).</summary>
    internal const string EmailMessageIdColumn = "sprk_emailmessageid";

    /// <summary>Task 141 review (F4): <c>sprk_document</c>'s stored conversation index (the email save writes the conversation id).</summary>
    internal const string EmailConversationIndexColumn = "sprk_emailconversationindex";

    private const string RelatedCommunicationColumn = "sprk_relatedcommunication";
    private const string CommunicationEntityName = "sprk_communication";
    private const string CommunicationInternetMessageIdColumn = "sprk_internetmessageid";

    /// <summary>
    /// Task 141: the plan for an add-attachments save that NAMES the saved email (<c>SaveRequest.Email.SavedDocumentId</c>), so it
    /// needs no earlier job under the same key. The same plan as <see cref="PlanAsync"/> (filing check, children first, the ONE
    /// selection over the STORED <c>.eml</c>, <see cref="DecideAddAsync"/>), read from the document's own SPE pointer instead
    /// of a job's, plus a check that the document is a saved email at all. It says why there is no plan, so the save can refuse
    /// instead of answering "already saved". Read-only. A read that faults throws.
    /// </summary>
    /// <param name="selection">The names to add. The caller never passes <c>null</c> or <c>[]</c>: the request validator
    /// refuses an add that names none.</param>
    /// <param name="requestEmail">The keys of the email the request describes. The named <c>.eml</c> must store that email
    /// (<see cref="IsTheNamedEmailAsync"/>), else <see cref="SavedEmailOutcome.NotThisEmail"/>: the request's metadata never
    /// decides anything about another email's <c>.eml</c>.</param>
    /// <param name="targetLogicalName">The request's record type, or <see langword="null"/> with <paramref name="targetRecordId"/>
    /// <see cref="Guid.Empty"/> when the request names no record (task 143): the <c>.eml</c> must then be filed to no record
    /// (<see cref="IsFiledToNoRecord"/>); otherwise to that record (<see cref="IsFiledTo"/>).</param>
    /// <param name="targetRecordId">The request's record id, or <see cref="Guid.Empty"/>.</param>
    public async Task<(SavedEmailOutcome Outcome, Plan? Plan)> PlanForSavedEmailAsync(
        Guid emlDocumentId,
        IReadOnlyCollection<string> selection,
        RequestEmailKeys requestEmail,
        string? targetLogicalName,
        Guid targetRecordId,
        CancellationToken cancellationToken,
        IReadOnlyCollection<SelectedAttachmentPayload>? picks = null)
    {
        ArgumentNullException.ThrowIfNull(requestEmail);
        return await PlanCoreAsync(
            emlDocumentId, emlItemId: null, selection, targetLogicalName, targetRecordId, cancellationToken, requestEmail, picks);
    }

    /// <summary>
    /// The plan shared by both triggers. <paramref name="emlItemId"/> is the SPE item an earlier job uploaded (task 138: the
    /// <c>.eml</c> must still point at it), or <see langword="null"/> when the request named the document (task 141: its own
    /// pointer is used, and it must be a saved email).
    /// </summary>
    private async Task<(SavedEmailOutcome Outcome, Plan? Plan)> PlanCoreAsync(
        Guid emlDocumentId,
        string? emlItemId,
        IReadOnlyCollection<string>? selection,
        string? targetLogicalName,
        Guid targetRecordId,
        CancellationToken cancellationToken,
        RequestEmailKeys? requestEmail = null,
        IReadOnlyCollection<SelectedAttachmentPayload>? picks = null,
        IReadOnlyDictionary<string, Microsoft.Xrm.Sdk.EntityReference?>? filedAs = null)
    {
        var eml = await _documents.GetDocumentAsync(emlDocumentId.ToString("D"), cancellationToken);
        var itemId = emlItemId ?? eml?.GraphItemId;
        if (eml is null
            || string.IsNullOrEmpty(eml.GraphDriveId)
            || string.IsNullOrEmpty(itemId)
            || !string.Equals(eml.GraphItemId, itemId, StringComparison.Ordinal)
            || (emlItemId is null && !IsSavedEmail(eml)))
        {
            // A deleted .eml, one that no longer points at the item its save uploaded, or (task 141) a named document that is
            // not a saved email: no child is created under it.
            _logger.LogInformation(
                "Email re-save: the saved .eml document {DocumentId} is gone, is not a saved email, or no longer points at its "
                + "item; nothing to add",
                emlDocumentId);
            return (SavedEmailOutcome.NotASavedEmail, null);
        }

        // A named add (task 141) also reads the row's own message id and conversation index (its children carry them, F4) and
        // its invoice-submission marker (F5), in the same read; the communication link is one of the filing columns. Task 155e
        // (F3): every add also reads the row's owner and Access Permission with its record, which its children copy (FilingOf).
        var filingColumns = DocumentLinkFields.LogicalNames.Concat(EmlFilingColumns);
        var columns = requestEmail is null
            ? filingColumns.ToArray()
            : filingColumns
                .Append(EmailMessageIdColumn)
                .Append(EmailConversationIndexColumn)
                .Append(InheritedAccessPermission.SubmissionMarkerColumn)
                .ToArray();
        var filing = await _entities.RetrieveAsync("sprk_document", emlDocumentId, columns, cancellationToken);
        if (requestEmail is not null && IsSubmissionEmail(filing))
        {
            // Task 141 review (F5): a from-email invoice submission's .eml never has attachment documents (its own Restricted
            // narrowing covers the .eml alone). Refused as "not a saved email"; nothing is added.
            _logger.LogWarning(
                "Email attachments add: .eml document {DocumentId} is an invoice submission's email; nothing is added",
                emlDocumentId);
            return (SavedEmailOutcome.NotASavedEmail, null);
        }

        if (requestEmail is not null && !await IsTheNamedEmailAsync(filing, requestEmail, cancellationToken))
        {
            // Task 141 review: the request names this .eml but describes another email. Nothing is added, captured or filed
            // for either email.
            _logger.LogWarning(
                "Email attachments add: the request's email is not the email .eml document {DocumentId} stores; nothing is added",
                emlDocumentId);
            return (SavedEmailOutcome.NotThisEmail, null);
        }

        // Task 143: THE "filed" rule (FiledRecordAsync): the .eml's own record link, else its communication's record. A named
        // add that names NO record adds only under an .eml filed to neither; one that names a record, only under an .eml filed
        // to that record by the rule. The key-matched add (task 138) always names its save's record.
        // Task 155h: a key-matched re-save of an .eml filed like its Resolved communication is placed by that filing (the save's
        // 155 decision), never by the request's record; the row must hold exactly those targets.
        var namesNoRecord = requestEmail is not null && targetLogicalName is null && targetRecordId == Guid.Empty;
        var placement = filedAs is not null
            ? IsFiledExactlyAs(filing, filedAs)
            : await IsPlacedHereAsync(emlDocumentId, filing, namesNoRecord, targetLogicalName, targetRecordId, cancellationToken);
        if (placement is null)
        {
            // The .eml has no record link of its own and its communication could not be read: where it is filed is not
            // known, so nothing is added (fail closed; the caller answers it as an unreadable email, retryable).
            _logger.LogWarning(
                "Email re-save: the communication of saved .eml document {DocumentId} could not be read; nothing is added",
                emlDocumentId);
            return (SavedEmailOutcome.Unreadable, null);
        }

        if (placement is false)
        {
            // The key matched a save that filed this .eml somewhere else (or it was re-filed since): adding under it would
            // make children of another record's email, and expose that record's content to this record's readers.
            _logger.LogWarning(
                "Email re-save: the saved .eml document {DocumentId} is not filed to this request's record; nothing is added",
                emlDocumentId);
            return (SavedEmailOutcome.NotFiledToTheRecord, null);
        }

        // The children first: a selection whose every name already has a child has nothing missing, whatever the .eml holds,
        // and then no SPE byte is read (as before this task). Only a selection of every attachment (null), or one naming a
        // file with no child yet, needs the .eml to say what is there.
        // Task 145: a selection that names attachments by content (a hash: the name occurs more than once in the email) needs the
        // stored parts to decide, so it always reads the .eml. One that names them by name only keeps this shortcut: the pane and
        // ResolveRequestPicks hash only a repeated name, so a re-save of once-named attachments reads no byte, as before.
        var children = (await _documents.GetDocumentsByParentAsync(emlDocumentId, cancellationToken)).ToList();
        if (picks is not null && picks.Count == 0)
        {
            return (SavedEmailOutcome.NothingToAdd, null);
        }

        var namedOnly = picks?.All(p => string.IsNullOrEmpty(p.ContentSha256)) ?? true;
        var selectedNames = picks?.Select(p => p.FileName).ToList() ?? selection?.ToList();
        if (selectedNames is not null
            && namedOnly
            && selectedNames.All(name => children.Any(child => IsAlreadySaved(child, name))))
        {
            _logger.LogInformation(
                "Email re-save: every selected attachment already has a child under .eml document {DocumentId}; nothing to add",
                emlDocumentId);
            return (SavedEmailOutcome.NothingToAdd, null);
        }

        // The .eml is read app-only from its row's own pointer, so the pointer is verified first (round 72 rule:
        // RecordContainerResolver.IsDocumentPointerContainerAllowedAsync, before every app-only read that follows a row's
        // pointer). Not allowed: nothing is read and nothing is added under it, answered as for a document with no usable
        // file. The check reports a fault it could not decide as not allowed, so a transient fault is answered the same way.
        if (!await _containerResolver.IsDocumentPointerContainerAllowedAsync(emlDocumentId, eml.GraphDriveId, itemId, cancellationToken))
        {
            _logger.LogWarning(
                "Email re-save: the storage pointer of saved .eml document {DocumentId} could not be verified; nothing is read or added",
                emlDocumentId);
            return (SavedEmailOutcome.NotASavedEmail, null);
        }

        var stream = await _speFileStore.DownloadFileAsync(eml.GraphDriveId, itemId, cancellationToken);
        if (stream is null)
        {
            _logger.LogWarning("Email re-save: the saved .eml of document {DocumentId} could not be read; nothing to add", emlDocumentId);
            return (SavedEmailOutcome.Unreadable, null);
        }

        EmailAttachmentSelection chosen;
        using (stream)
        {
            chosen = SelectAttachments(stream, _emlConverter, _attachmentFilter, selection, picks);
        }

        try
        {
            var decision = await DecideAddAsync(
                chosen.Wanted, chosen.Saveable, children, _storageUploader, _containerResolver, cancellationToken);
            if (decision.Undecided.Count > 0)
            {
                // Task 145 (review S3): a saved attachment of a repeated name could not be read, so whether the ticked one is saved
                // is not known. Nothing is added (never a second copy); the caller answers it as an unreadable email (retryable).
                _logger.LogWarning(
                    "Email re-save: {Count} selected attachment(s) under .eml document {DocumentId} could not be compared with the "
                    + "saved ones; nothing is added",
                    decision.Undecided.Count, emlDocumentId);
                return (SavedEmailOutcome.Unreadable, null);
            }

            var missingParts = decision.ToAdd;
            var missing = missingParts
                .Select(a => a.FileName)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            // The names the selection asked for that the stored .eml does not hold at all. Nothing is created for them from the
            // request's bytes; the answer names them. Task 145: so is a pick of a repeated name that no stored part matches by
            // content (no hash, or a hash no part has): it is never guessed. Task 145 (review F2): the picks come from
            // chosen.UnmatchedPicks, the selection's own answer (matched against the saveable parts only), which is also what the
            // worker reports: a pick whose only matching part is one the filter drops is not stored here either.
            var stored = new HashSet<string>(chosen.All.Select(a => a.FileName), StringComparer.OrdinalIgnoreCase);
            var notStored = picks is not null
                ? chosen.UnmatchedPicks.Select(p => p.FileName).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
                : selection is null
                    ? new List<string>()
                    : selection.Where(name => !stored.Contains(name)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            // Task 141 review: the names the .eml holds that the ONE selection drops (the noise filter, or no content) and no
            // child saves: no save can ever create them, so they are reported too, never answered as "nothing to add".
            var creatable = new HashSet<string>(chosen.Wanted.Select(a => a.FileName), StringComparer.OrdinalIgnoreCase);
            var notSaveable = selectedNames is null
                ? new List<string>()
                : selectedNames
                    .Where(name => stored.Contains(name)
                        && !notStored.Contains(name, StringComparer.OrdinalIgnoreCase)
                        && !creatable.Contains(name)
                        && !children.Any(child => IsAlreadySaved(child, name)))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

            _logger.LogInformation(
                "Email re-save: {Missing} of {Wanted} selected attachment(s) are not yet saved under .eml document {DocumentId}; "
                + "{NotStored} selected name(s) are not in the stored .eml; {NotSaveable} can never be saved",
                missing.Count, chosen.Wanted.Count, emlDocumentId, notStored.Count, notSaveable.Count);

            return missing.Count == 0 && notStored.Count == 0 && notSaveable.Count == 0
                ? (SavedEmailOutcome.NothingToAdd, null)
                : (SavedEmailOutcome.Planned,
                    new Plan(emlDocumentId, eml.GraphDriveId, itemId, eml.FileName ?? eml.Name, eml.FileSize ?? 0, missing)
                    {
                        NotStored = notStored,
                        NotSaveable = notSaveable,
                        CommunicationId = requestEmail is null ? null : CommunicationOf(filing),
                        EmlMessageId = requestEmail is null ? null : NonEmpty(filing?.GetAttributeValue<string>(EmailMessageIdColumn)),
                        EmlConversationIndex = requestEmail is null
                            ? null
                            : NonEmpty(filing?.GetAttributeValue<string>(EmailConversationIndexColumn)),
                        NamedEmail = requestEmail is not null,
                        Picks = missingParts.Select(PickOf).ToList(),
                        Filing = FilingOf(filing),
                    });
        }
        finally
        {
            foreach (var attachment in chosen.All)
            {
                attachment.Content?.Dispose();
            }
        }
    }

    /// <summary>
    /// Whether the finalization of the job a re-save matched has NOT finished yet: its worker has not set the processed mark
    /// AND the job is younger than <see cref="OfficeJobStatusService.MaxSaveDuration"/> (the age past which a save that never
    /// completed reads as abandoned). While it has not finished the attachments are still being created, so a re-save would
    /// count them as missing and add them again: it adds nothing yet. Once the mark is set, or the job is older than that
    /// age, planning proceeds (the children are re-read, and again by the worker just before it creates any).
    /// </summary>
    /// <remarks>
    /// The mark is the worker's own (<see cref="UploadFinalizationWorker.ProcessedMarkResource"/>), set under the job's message key
    /// (<see cref="OfficeJobQueue.MessageKey"/>). A read that faults throws: the caller answers the save as a duplicate.
    /// </remarks>
    /// <param name="emlDocumentId">The <c>.eml</c> <paramref name="job"/> created.</param>
    public async Task<bool> IsFinalizationPendingAsync(
        JobStatusResponse job,
        Guid emlDocumentId,
        CancellationToken cancellationToken)
    {
        if (job.CurrentPhase is AttachmentsAddedPhase or AttachmentsIncompletePhase)
        {
            // Task 141 review (F2): the status read says this add's worker has finished (it reports the worker's final stage).
            return false;
        }

        var messageKey = OfficeJobQueue.MessageKey(job.JobId);

        var mark = await _cache.GetAsync<string>(
            UploadFinalizationWorker.TenantIdForCache(_configuration),
            resource: UploadFinalizationWorker.ProcessedMarkResource,
            id: messageKey,
            version: UploadFinalizationWorker.ProcessedMarkVersion,
            ct: cancellationToken);
        if (string.IsNullOrEmpty(mark))
        {
            // #4848: the email itself is done and no attachment is being saved any more, so a re-save may add what is missing at once.
            mark = await _cache.GetAsync<string>(
                UploadFinalizationWorker.TenantIdForCache(_configuration),
                resource: UploadFinalizationWorker.ProcessedMarkResource,
                id: UploadFinalizationWorker.EmailItselfDoneKey(messageKey, emlDocumentId),
                version: UploadFinalizationWorker.ProcessedMarkVersion,
                ct: cancellationToken);
        }

        if (!string.IsNullOrEmpty(mark))
        {
            return false;
        }

        var young = _time.GetUtcNow() - job.CreatedAt < OfficeJobStatusService.MaxSaveDuration;
        if (young)
        {
            _logger.LogInformation(
                "Email re-save: the matched job {JobId} has not finished creating its documents; nothing is added yet", job.JobId);
        }

        return young;
    }

    /// <summary>
    /// What a stored <c>.eml</c> holds (<see cref="All"/>, the caller disposes every <c>Content</c>) and which of it an email
    /// save would create documents for (<see cref="Wanted"/>).
    /// </summary>
    internal sealed record EmailAttachmentSelection(
        IReadOnlyList<EmailAttachmentInfo> All,
        IReadOnlyList<EmailAttachmentInfo> Wanted)
    {
        /// <summary>
        /// Task 145: the parts of <see cref="All"/> that become documents (the attachment filter keeps them and they have content),
        /// in <c>.eml</c> order: the population of THE "repeated" rule (<see cref="IsRepeatedName"/>).
        /// </summary>
        public IReadOnlyList<EmailAttachmentInfo> Saveable { get; init; } = Array.Empty<EmailAttachmentInfo>();

        /// <summary>Task 145: the picks that selected no part of <see cref="Saveable"/> (<see cref="MatchPicks"/>); empty for a
        /// selection by name.</summary>
        public IReadOnlyList<SelectedAttachmentPayload> UnmatchedPicks { get; init; } = Array.Empty<SelectedAttachmentPayload>();
    }

    /// <summary>
    /// THE selection of attachments an email save creates documents for, from the stored <c>.eml</c>: extract (the converter),
    /// drop the noise (the filter), apply the user's selection (<see cref="ApplySelection"/>), and keep only what can become a
    /// document (<see cref="CanBeCreated"/>). The save's "not yet saved" answer (this class) and the upload-finalization worker's
    /// create loop both call it, so what the save says it adds is what the worker can create.
    /// </summary>
    /// <param name="selection">The selection by name (<c>null</c> = every attachment). Ignored when <paramref name="picks"/> is set.</param>
    /// <param name="picks">Task 145: the selection by name and content (<see cref="MatchPicks"/>), or <see langword="null"/> for
    /// the selection by name.</param>
    internal static EmailAttachmentSelection SelectAttachments(
        Stream emlStream,
        IEmailToEmlConverter converter,
        AttachmentFilterService filter,
        IReadOnlyCollection<string>? selection,
        IReadOnlyCollection<SelectedAttachmentPayload>? picks = null)
    {
        var all = converter.ExtractAttachments(emlStream);
        var saveable = filter.FilterAttachments(all).Where(CanBeCreated).ToList();
        if (picks is null)
        {
            return new EmailAttachmentSelection(all, ApplySelection(saveable, selection)) { Saveable = saveable };
        }

        var (matched, unmatched) = MatchPicks(saveable, saveable, picks);
        return new EmailAttachmentSelection(all, matched) { Saveable = saveable, UnmatchedPicks = unmatched };
    }

    /// <summary>
    /// Task 145: the parts of <paramref name="candidates"/> that <paramref name="picks"/> select, in <c>.eml</c> order, and the
    /// picks that select none. A name that is not repeated among <paramref name="saveable"/> (<see cref="IsRepeatedName"/>) is
    /// matched by name, as <see cref="ApplySelection"/> does (a hash, if any, is not needed and is ignored). A repeated name is
    /// matched only by name AND the SHA-256 of the part's bytes; a pick of such a name with no hash, or with a hash no part has,
    /// selects nothing (it is never guessed). Each part is selected at most once, so two picks of one content select two parts
    /// that hold it.
    /// </summary>
    internal static (IReadOnlyList<EmailAttachmentInfo> Matched, IReadOnlyList<SelectedAttachmentPayload> Unmatched) MatchPicks(
        IReadOnlyList<EmailAttachmentInfo> candidates,
        IReadOnlyList<EmailAttachmentInfo> saveable,
        IReadOnlyCollection<SelectedAttachmentPayload> picks)
    {
        var taken = new HashSet<EmailAttachmentInfo>(ReferenceEqualityComparer.Instance);
        var unmatched = new List<SelectedAttachmentPayload>();
        foreach (var pick in picks)
        {
            var sameName = candidates
                .Where(a => !taken.Contains(a) && string.Equals(a.FileName, pick.FileName, StringComparison.OrdinalIgnoreCase))
                .ToList();
            var match = !IsRepeatedName(saveable, pick.FileName)
                ? sameName.FirstOrDefault()
                : string.IsNullOrEmpty(pick.ContentSha256)
                    ? null
                    : sameName.FirstOrDefault(a => string.Equals(ContentSha256(a), pick.ContentSha256, StringComparison.OrdinalIgnoreCase));
            if (match is null)
            {
                unmatched.Add(pick);
            }
            else
            {
                taken.Add(match);
            }
        }

        return (candidates.Where(taken.Contains).ToList(), unmatched);
    }

    /// <summary>
    /// Task 145: THE "repeated" rule. A name is repeated when more than one of <paramref name="saveable"/> — the parts of the
    /// stored <c>.eml</c> that become documents (<see cref="EmailAttachmentSelection.Saveable"/>: after the attachment filter,
    /// with content) — has it, compared case-insensitively as the selection compares names. The planner, the worker's
    /// selection and skip rule, and the worker's stored names all use it, so a name present once among the saved parts (even if
    /// a filtered inline image shares it) is handled exactly as before task 145: by name, at today's stored path.
    /// </summary>
    internal static bool IsRepeatedName(IReadOnlyList<EmailAttachmentInfo> saveable, string fileName) =>
        saveable.Count(a => string.Equals(a.FileName, fileName, StringComparison.OrdinalIgnoreCase)) > 1;

    /// <summary>Task 145: the lower-case hex SHA-256 of an extracted part's bytes (<see cref="EmlMimeParts.Sha256Hex"/>); the
    /// stream is left at position 0. A part with no content hashes as empty.</summary>
    internal static string ContentSha256(EmailAttachmentInfo attachment) => EmlMimeParts.Sha256Hex(ContentBytes(attachment));

    /// <summary>Task 145: a stored part as the selection the add's job carries (its name and the hash of its bytes).</summary>
    internal static SelectedAttachmentPayload PickOf(EmailAttachmentInfo attachment) =>
        new() { FileName = attachment.FileName, ContentSha256 = ContentSha256(attachment) };

    /// <summary>
    /// Task 145 (contract <c>SelectedAttachments</c>): the selection an email save's request makes, as the job carries it, or
    /// <see langword="null"/> when the request sends no <c>SelectedAttachments</c> (the selection is then
    /// <c>SelectedAttachmentFileNames</c>, as before). An entry with an <c>attachmentId</c> names the request attachment with that
    /// id: its own name, and — only when that name occurs more than once among the request's attachments (a superset of the parts
    /// that become documents, so an extra hash is harmless: the name rule ignores it) — the SHA-256 of the bytes the request
    /// carries for it (the bytes the save's <c>.eml</c> builder writes, <see cref="EmlMimeParts.TryCarriedBytes"/>). An id the
    /// request has no attachment for, or a repeated name whose bytes the request does not carry, selects nothing (never another
    /// file). An entry without an id (an add, which sends no bytes) is taken as sent: its name and its hash, if any.
    /// </summary>
    internal static List<SelectedAttachmentPayload>? ResolveRequestPicks(EmailMetadata email)
    {
        if (email.SelectedAttachments is not { } selected)
        {
            return null;
        }

        var picks = new List<SelectedAttachmentPayload>();
        foreach (var entry in selected)
        {
            if (string.IsNullOrEmpty(entry.AttachmentId))
            {
                if (!string.IsNullOrWhiteSpace(entry.FileName))
                {
                    picks.Add(new SelectedAttachmentPayload
                    {
                        FileName = entry.FileName,
                        ContentSha256 = string.IsNullOrWhiteSpace(entry.ContentSha256) ? null : entry.ContentSha256.ToLowerInvariant(),
                    });
                }

                continue;
            }

            if (RequestAttachmentOf(email, entry) is not { } attachment)
            {
                continue;
            }

            if (!IsRepeatedRequestName(email, attachment.FileName))
            {
                picks.Add(new SelectedAttachmentPayload { FileName = attachment.FileName });
            }
            else if (EmlMimeParts.TryCarriedBytes(attachment.ContentBase64, attachment.ContentType, out var bytes))
            {
                picks.Add(new SelectedAttachmentPayload { FileName = attachment.FileName, ContentSha256 = EmlMimeParts.Sha256Hex(bytes) });
            }
        }

        return picks;
    }

    /// <summary>
    /// Task 145: the names an email save's request selects, read WITHOUT decoding or hashing any attachment — the names
    /// <see cref="ResolveRequestPicks"/> would select (the same entries: an unknown id and a blank name select nothing) when the
    /// request sends <c>SelectedAttachments</c>, else <c>SelectedAttachmentFileNames</c> (<see langword="null"/> = every attachment).
    /// </summary>
    internal static List<string>? SelectedNamesOf(EmailMetadata email)
    {
        if (email.SelectedAttachments is not { } selected)
        {
            return email.SelectedAttachmentFileNames;
        }

        var names = new List<string>();
        foreach (var entry in selected)
        {
            if (string.IsNullOrEmpty(entry.AttachmentId))
            {
                if (!string.IsNullOrWhiteSpace(entry.FileName))
                {
                    names.Add(entry.FileName);
                }
            }
            else if (RequestAttachmentOf(email, entry) is { } attachment)
            {
                names.Add(attachment.FileName);
            }
        }

        return names;
    }

    /// <summary>
    /// Task 145 (review S7): the request's email with its <c>SelectedAttachments</c> resolved (<see cref="ResolveRequestPicks"/>) to
    /// entries that carry no Office attachment id, only the attachment's name and, for a repeated name, its hash. The save calls it
    /// BEFORE the Graph enrichment, which can replace the request's attachments (and their ids) with the mailbox's own list: an id
    /// resolved afterwards would match nothing. Unchanged when the request sends no <c>SelectedAttachments</c> or no entry has an id.
    /// </summary>
    internal static EmailMetadata WithSelectionResolved(EmailMetadata email)
    {
        if (email.SelectedAttachments is not { } selected || selected.All(e => string.IsNullOrEmpty(e.AttachmentId)))
        {
            return email;
        }

        return email with
        {
            SelectedAttachments = ResolveRequestPicks(email)!
                .Select(p => new SelectedAttachmentReference { FileName = p.FileName, ContentSha256 = p.ContentSha256 })
                .ToList(),
            SelectedWithoutContent = selected.Where(e => !string.IsNullOrEmpty(e.AttachmentId) && ResolvesToNothing(email, e))
                .Select(e => RequestAttachmentOf(email, e)?.FileName ?? e.FileName)
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .ToList(),
        };
    }

    /// <summary>
    /// #4857: what an add's answer reports as not stored: <paramref name="plan"/>'s names and the ticked attachments the request could
    /// not identify, which no plan sees. <see langword="null"/> when there are none.
    /// </summary>
    internal static IReadOnlyList<string>? NotStoredWith(Plan? plan, EmailMetadata? email) =>
        (plan?.NotStored ?? []).Concat(email?.SelectedWithoutContent ?? []).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
            is { Count: > 0 } names ? names : null;

    /// <summary>#4857: whether <see cref="ResolveRequestPicks"/> selects nothing for <paramref name="entry"/>, which the user ticked.</summary>
    private static bool ResolvesToNothing(EmailMetadata email, SelectedAttachmentReference entry) =>
        ResolveRequestPicks(email with { SelectedAttachments = [entry] }) is { Count: 0 };

    private static AttachmentReference? RequestAttachmentOf(EmailMetadata email, SelectedAttachmentReference entry) =>
        email.Attachments?.FirstOrDefault(a => string.Equals(a.AttachmentId, entry.AttachmentId, StringComparison.Ordinal));

    /// <summary>Task 145: whether more than one of the request's attachments has this name (case-insensitive).</summary>
    private static bool IsRepeatedRequestName(EmailMetadata email, string fileName) =>
        (email.Attachments?.Count(a => string.Equals(a.FileName, fileName, StringComparison.OrdinalIgnoreCase)) ?? 0) > 1;

    /// <summary>
    /// Task 145: what an add decides for the parts it was asked to add (<see cref="DecideAddAsync"/>): those to create, in
    /// <c>.eml</c> order, and those whose saved state could not be read (never created; the caller reports them not added).
    /// </summary>
    internal sealed record AddDecision(IReadOnlyList<EmailAttachmentInfo> ToAdd, IReadOnlyList<EmailAttachmentInfo> Undecided);

    /// <summary>
    /// Task 145 (D4): which of <paramref name="wanted"/> an add creates. A name not repeated among <paramref name="saveable"/>
    /// (<see cref="IsRepeatedName"/>) keeps the name rule (<see cref="IsAlreadySaved"/>) and reads no bytes, as before. For a
    /// repeated name the saved state is counted by content: for each content X among that name's saveable parts, the children of
    /// that name holding X (<see cref="OfficeStorageUploader.ItemHoldsContentAsync"/>; each child counted once) save that many of
    /// the parts holding X — wanted or not — and the rest are not saved. So of two identical files, one saved, ticking either adds
    /// the second; ticking any once both are saved adds nothing.
    /// </summary>
    /// <remarks>
    /// <para><b>A read that faults decides nothing.</b> When a child of a repeated name cannot be read (the read faults, or its item
    /// is gone) and no readable child accounts for a wanted part of that name, that part is <see cref="AddDecision.Undecided"/>: it
    /// is NOT created, and the caller reports it not added (the planner refuses the add as retryable; the worker records it not
    /// created). A second copy is not safe here: if the unreadable child holds the same file, the copy makes the saved count reach
    /// the number of attachments of that name, and the other file, still unsaved, could then never be added.</para>
    /// <para><b>A pointer that is not verified decides nothing either.</b> A child's file is read app-only from its row's own
    /// pointer, so the pointer is verified first (round 72 rule: <see cref="RecordContainerResolver.IsDocumentPointerContainerAllowedAsync(string?, string?, string?, CancellationToken)"/>),
    /// at most once per child. A child whose pointer is not allowed (or whose check fails) is never read and counts as a child
    /// that cannot be read: its name's wanted parts are <see cref="AddDecision.Undecided"/>, never a second copy. Known limit:
    /// such a child blocks the add of that name until its stored file is repaired, as an unreadable one does.</para>
    /// <para>Every part's bytes are read from its extracted stream here, before any upload, and never after.</para>
    /// </remarks>
    internal static async Task<AddDecision> DecideAddAsync(
        IReadOnlyList<EmailAttachmentInfo> wanted,
        IReadOnlyList<EmailAttachmentInfo> saveable,
        IEnumerable<DocumentEntity>? existingChildren,
        OfficeStorageUploader storageUploader,
        RecordContainerResolver containerResolver,
        CancellationToken cancellationToken)
    {
        var children = existingChildren?.ToList() ?? new List<DocumentEntity>();
        var pointerVerdicts = new Dictionary<DocumentEntity, bool>(ReferenceEqualityComparer.Instance);
        var notSaved = new HashSet<EmailAttachmentInfo>(ReferenceEqualityComparer.Instance);
        var undecided = new HashSet<EmailAttachmentInfo>(ReferenceEqualityComparer.Instance);
        var wantedSet = new HashSet<EmailAttachmentInfo>(wanted, ReferenceEqualityComparer.Instance);

        foreach (var attachment in wanted.Where(a => !IsRepeatedName(saveable, a.FileName)))
        {
            if (!children.Any(c => IsAlreadySaved(c, attachment.FileName)))
            {
                notSaved.Add(attachment);
            }
        }

        foreach (var name in wanted.Where(a => IsRepeatedName(saveable, a.FileName))
                     .Select(a => a.FileName)
                     .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var candidates = children
                .Where(c => IsAlreadySaved(c, name) && !string.IsNullOrEmpty(c.GraphDriveId) && !string.IsNullOrEmpty(c.GraphItemId))
                .ToList();
            var consumed = new HashSet<DocumentEntity>(ReferenceEqualityComparer.Instance);
            var unreadable = new HashSet<DocumentEntity>(ReferenceEqualityComparer.Instance);
            var notSavedHere = new List<EmailAttachmentInfo>();
            var sameName = saveable.Where(p => string.Equals(p.FileName, name, StringComparison.OrdinalIgnoreCase)).ToList();
            foreach (var content in sameName.GroupBy(ContentSha256, StringComparer.Ordinal))
            {
                var parts = content.ToList();
                var bytes = ContentBytes(parts[0]);
                var holders = 0;
                foreach (var child in candidates.Where(c => !consumed.Contains(c) && !unreadable.Contains(c)))
                {
                    if (holders == parts.Count)
                    {
                        break;
                    }

                    if (!await IsChildPointerAllowedAsync(child))
                    {
                        unreadable.Add(child);
                        continue;
                    }

                    var holds = await storageUploader.ItemHoldsContentAsync(child.GraphDriveId!, child.GraphItemId!, bytes, cancellationToken);
                    if (holds == true)
                    {
                        consumed.Add(child);
                        holders++;
                    }
                    else if (holds is null)
                    {
                        unreadable.Add(child);
                    }
                }

                // Identical bytes are interchangeable: of the wanted parts holding X, as many are not saved as X lacks children.
                var wantedHere = parts.Where(wantedSet.Contains).ToList();
                notSavedHere.AddRange(wantedHere.Skip(Math.Max(0, wantedHere.Count - (parts.Count - holders))));
            }

            foreach (var part in notSavedHere)
            {
                (unreadable.Count > 0 ? undecided : notSaved).Add(part);
            }
        }

        return new AddDecision(
            wanted.Where(notSaved.Contains).ToList(),
            wanted.Where(undecided.Contains).ToList());

        // The resolver logs each refusal it makes; the callers log the Undecided count.
        async Task<bool> IsChildPointerAllowedAsync(DocumentEntity child)
        {
            if (pointerVerdicts.TryGetValue(child, out var known))
            {
                return known;
            }

            bool allowed;
            try
            {
                allowed = await containerResolver.IsDocumentPointerContainerAllowedAsync(
                    child.Id, child.GraphDriveId, child.GraphItemId, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                allowed = false;
            }

            pointerVerdicts[child] = allowed;
            return allowed;
        }
    }

    private static byte[] ContentBytes(EmailAttachmentInfo attachment)
    {
        if (attachment.Content is not { } content)
        {
            return Array.Empty<byte>();
        }

        if (content.CanSeek)
        {
            content.Position = 0;
        }

        using var copy = new MemoryStream();
        content.CopyTo(copy);
        if (content.CanSeek)
        {
            content.Position = 0;
        }

        return copy.ToArray();
    }

    /// <summary>
    /// Whether an attachment can become a document: it has content. The worker's create (<c>ProcessSingleAttachmentAsync</c>)
    /// skips one with none, so it would otherwise be counted missing on every re-save while nothing is ever created.
    /// </summary>
    internal static bool CanBeCreated(EmailAttachmentInfo attachment) =>
        attachment.Content is { Length: > 0 };

    /// <summary>
    /// Whether the <c>.eml</c> row is filed to the record <paramref name="targetLogicalName"/> / <paramref name="targetRecordId"/>:
    /// it carries at least one link of that record's type (both column families, <c>sprk_*</c> and <c>sprk_related*</c>, from
    /// <see cref="DocumentLinkFields.All"/>), and EVERY link of that type points at that record. A link to a different record of
    /// the type (a re-filing, or a save to another record) makes it not filed here. No target, an unknown type or an unreadable
    /// row is not filed here: fail closed.
    /// </summary>
    internal static bool IsFiledTo(Microsoft.Xrm.Sdk.Entity? emlRow, string? targetLogicalName, Guid targetRecordId)
    {
        if (emlRow is null || string.IsNullOrEmpty(targetLogicalName) || targetRecordId == Guid.Empty)
        {
            return false;
        }

        var links = DocumentLinkFields.All
            .Where(f => string.Equals(f.TargetEntityLogicalName, targetLogicalName, StringComparison.Ordinal))
            .Select(f => emlRow.GetAttributeValue<Microsoft.Xrm.Sdk.EntityReference>(f.LogicalName))
            .Where(r => r is { Id: var id } && id != Guid.Empty)
            .ToList();
        return links.Count > 0 && links.All(r => r!.Id == targetRecordId);
    }

    /// <summary>
    /// Task 143 (owner 2026-11-27: an email's <c>.eml</c> and its communication are always filed to the same record): THE
    /// "filed" rule an attachments add applies, the one the email identity route reports to the pane
    /// (<c>DocumentUrlIdentityResolution.ResolveDerivedRelatedRecordAsync</c>, task 132). The <c>.eml</c> is filed by its OWN
    /// record links when it has any (<see cref="IsFiledToNoRecord"/> false): then <see cref="IsFiledTo"/> decides, and its
    /// communication is not read. With none, it is filed to the record its <c>sprk_communication</c>
    /// (<c>sprk_relatedcommunication</c>) is filed to — the first populated regarding lookup, read by that SAME reader (same
    /// columns, same priority). Unfiled = neither.
    /// </summary>
    /// <param name="namesNoRecord">The request is a named add that names no record: placed here only when unfiled.</param>
    /// <returns><see langword="true"/> when the add may go under the <c>.eml</c>, <see langword="false"/> when it is filed
    /// elsewhere (or an unreadable row: fail closed), <see langword="null"/> when its communication could not be read (where it
    /// is filed is not known: the caller refuses).</returns>
    internal async Task<bool?> IsPlacedHereAsync(
        Guid emlDocumentId,
        Microsoft.Xrm.Sdk.Entity? emlRow,
        bool namesNoRecord,
        string? targetLogicalName,
        Guid targetRecordId,
        CancellationToken cancellationToken)
    {
        if (emlRow is null)
        {
            return false;
        }

        if (!IsFiledToNoRecord(emlRow))
        {
            return !namesNoRecord && IsFiledTo(emlRow, targetLogicalName, targetRecordId);
        }

        if (CommunicationOf(emlRow) is not { } communicationId)
        {
            return namesNoRecord;
        }

        // The identity route's columns and its record selector (DocumentUrlIdentityResolution, task 132): one reader. A read
        // that faults, or no row, is "not known", as the route answers it (RelatedRecordWithheld): never "unfiled".
        Microsoft.Xrm.Sdk.Entity? communication;
        try
        {
            communication = await _entities.RetrieveAsync(
                CommunicationEntityName,
                communicationId,
                DocumentUrlIdentityResolution.CommunicationRecordColumns.ToArray(),
                cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(
                ex,
                "Email re-save: could not read the communication {CommunicationId} of .eml document {DocumentId}",
                communicationId,
                emlDocumentId);
            return null;
        }

        if (communication is null)
        {
            return null;
        }

        var record = DocumentUrlIdentityResolution.CommunicationRecordOf(communication);
        if (record is null)
        {
            return namesNoRecord;
        }

        return !namesNoRecord
            && !string.IsNullOrEmpty(targetLogicalName)
            && targetRecordId != Guid.Empty
            && string.Equals(record.LogicalName, targetLogicalName, StringComparison.Ordinal)
            && record.Id == targetRecordId;
    }

    /// <summary>
    /// Task 143: the link columns that name the email ITSELF, not a record it is filed to: its communication
    /// (<c>sprk_relatedcommunication</c>, the identity of the email in Spaarke) and its email activity (<c>sprk_email</c>).
    /// </summary>
    private static readonly HashSet<string> EmailIdentityLinkColumns =
        new(StringComparer.Ordinal) { RelatedCommunicationColumn, "sprk_email" };

    /// <summary>
    /// Task 143: whether the <c>.eml</c> row is filed to NO record — the only <c>.eml</c> an attachments add that names no record
    /// adds under. Filed to no record = no non-empty link in ANY <see cref="DocumentLinkFields.All"/> column (both column
    /// families, every record type, not only the save targets) except <see cref="EmailIdentityLinkColumns"/>. A link to any record
    /// — a matter, a project, a contact, an event, … — is a filing. An unreadable row is not unfiled: fail closed.
    /// </summary>
    internal static bool IsFiledToNoRecord(Microsoft.Xrm.Sdk.Entity? emlRow) =>
        emlRow is not null
        && DocumentLinkFields.All
            .Where(f => !EmailIdentityLinkColumns.Contains(f.LogicalName))
            .All(f => emlRow.GetAttributeValue<Microsoft.Xrm.Sdk.EntityReference>(f.LogicalName) is not { Id: var id }
                || id == Guid.Empty);

    /// <summary>
    /// Task 155h: whether the <c>.eml</c> row is filed EXACTLY as <paramref name="targets"/> (the targets of the save's 155 decision
    /// for an <c>.eml</c> filed like its Resolved communication): every <see cref="DocumentLinkFields.All"/> column except
    /// <see cref="EmailIdentityLinkColumns"/> holds the record the targets name for it, or is empty where they name none. Used only
    /// by the key-matched add of such an <c>.eml</c>; <see cref="IsFiledTo"/> and <see cref="IsPlacedHereAsync"/> are unchanged
    /// for every other caller. A row filed otherwise (C was re-filed and the mirror has not caught up, or the <c>.eml</c> was
    /// re-filed on its own), a target column outside those links, no target, or an unreadable row is not placed: fail closed.
    /// </summary>
    internal static bool IsFiledExactlyAs(
        Microsoft.Xrm.Sdk.Entity? emlRow,
        IReadOnlyDictionary<string, Microsoft.Xrm.Sdk.EntityReference?> targets)
    {
        if (emlRow is null)
        {
            return false;
        }

        var linkColumns = DocumentLinkFields.All
            .Where(f => !EmailIdentityLinkColumns.Contains(f.LogicalName))
            .Select(f => f.LogicalName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var named = targets
            .Where(t => t.Value is { Id: var id } && id != Guid.Empty)
            .ToDictionary(t => t.Key, t => t.Value!.Id, StringComparer.OrdinalIgnoreCase);
        if (named.Count == 0 || named.Keys.Any(column => !linkColumns.Contains(column)))
        {
            return false;
        }

        return linkColumns.All(column =>
            (emlRow.GetAttributeValue<Microsoft.Xrm.Sdk.EntityReference>(column) is { Id: var held } ? held : Guid.Empty)
            == (named.TryGetValue(column, out var wanted) ? wanted : Guid.Empty));
    }

    /// <summary>
    /// The attachment selection rule of an email save: <c>null</c> = every attachment, a list = the attachments with those
    /// file names (case-insensitive). The caller handles <c>[]</c> (none) before asking.
    /// </summary>
    internal static IReadOnlyList<EmailAttachmentInfo> ApplySelection(
        IReadOnlyList<EmailAttachmentInfo> attachments,
        IReadOnlyCollection<string>? selection)
    {
        if (selection is null)
        {
            return attachments;
        }

        var selectedNames = new HashSet<string>(selection, StringComparer.OrdinalIgnoreCase);
        return attachments.Where(a => selectedNames.Contains(a.FileName)).ToList();
    }

    /// <summary>
    /// #4857: the names in <paramref name="selection"/> that <paramref name="stored"/> (every part of the <c>.eml</c>, the ones the
    /// noise filter drops too) does not hold, or holds fewer times than they were picked, and those of <paramref name="picks"/> with a
    /// repeated name whose bytes no part of that name has. No attempt can save them.
    /// </summary>
    internal static IReadOnlyList<string> NamesNotIn(
        IReadOnlyList<EmailAttachmentInfo> stored,
        IEnumerable<string>? selection,
        IReadOnlyCollection<SelectedAttachmentPayload>? picks = null)
    {
        List<EmailAttachmentInfo> Named(string name) =>
            stored.Where(a => string.Equals(a.FileName, name, StringComparison.OrdinalIgnoreCase)).ToList();

        return (selection ?? [])
            .GroupBy(name => name, StringComparer.OrdinalIgnoreCase)
            .Where(name => name.Count() > Named(name.Key).Count)
            .Select(name => name.Key)
            .Concat((picks ?? [])
                .Where(pick => !string.IsNullOrEmpty(pick.ContentSha256)
                    && Named(pick.FileName) is { Count: > 1 } parts
                    && !parts.Any(a => string.Equals(ContentSha256(a), pick.ContentSha256, StringComparison.OrdinalIgnoreCase)))
                .Select(pick => pick.FileName))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Whether <paramref name="child"/> is the saved document of the attachment named <paramref name="attachmentFileName"/>:
    /// the worker creates each child named (<c>sprk_documentname</c>) and filed (<c>sprk_filename</c>) by the attachment's
    /// file name, so either one equal to it, case-insensitive as the selection is, is that attachment.
    /// </summary>
    internal static bool IsAlreadySaved(DocumentEntity child, string attachmentFileName) =>
        SavedNamesOf(child).Any(name => string.Equals(name, attachmentFileName, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The attachment names <paramref name="child"/> counts as saving: its <c>sprk_documentname</c> and its
    /// <c>sprk_filename</c> (the non-empty ones). THE name rule: <see cref="IsAlreadySaved"/> is "the attachment's file name is
    /// one of these, case-insensitive", and task 141's <c>savedAttachmentNames</c> on the email identity response is these names
    /// for every child the caller may read, so the pane marks an attachment saved by the same rule (a case-insensitive match).
    /// </summary>
    /// <remarks>Task 146: a repeated attachment's document is named <c>"{name} ({n})"</c> and filed under the own name
    /// (<see cref="AttachmentNameOf"/>); it saves only that own name, never the suffixed one (which a different attachment may
    /// really have).</remarks>
    internal static IEnumerable<string> SavedNamesOf(DocumentEntity child)
    {
        if (SpeUploadPath.IsRepeatSuffixedName(child.Name, child.FileName))
        {
            yield return child.FileName!;
            yield break;
        }

        if (!string.IsNullOrEmpty(child.Name))
        {
            yield return child.Name;
        }

        if (!string.IsNullOrEmpty(child.FileName))
        {
            yield return child.FileName;
        }
    }

    /// <summary>
    /// THE one attachment name of a saved attachment document, for every match that needs a single key (the per-name counts of
    /// the email identity answer first of all). Task 146: when <c>sprk_documentname</c> is exactly <c>sprk_filename</c> with
    /// <c>" (n)"</c> (n ≥ 2) before its extension — the shape a repeated attachment's document is written in
    /// (<see cref="SpeUploadPath.AttachmentDocumentName"/>) — the name is <c>sprk_filename</c>, the attachment's own name;
    /// otherwise it is <c>sprk_documentname</c> (empty → <c>sprk_filename</c>), as before this task. Every row written before it
    /// answers as it did: both names equal, or (the pane's save-one row, task 143) the own name as the document name and a
    /// hash-suffixed stored name. <see langword="null"/> when the row has neither.
    /// <para>Review F1-b (since task 145): an own name longer than the 200-character document name column is written truncated
    /// to sprk_documentname and whole to sprk_filename; a document name that is exactly the first 200 characters of a longer
    /// file name is keyed on the file name too, so two such documents count under the attachment's own name.</para>
    /// </summary>
    internal static string? AttachmentNameOf(DocumentEntity child)
    {
        if (SpeUploadPath.IsRepeatSuffixedName(child.Name, child.FileName) || IsTruncatedFileName(child.Name, child.FileName))
        {
            return child.FileName;
        }

        return !string.IsNullOrEmpty(child.Name) ? child.Name
            : !string.IsNullOrEmpty(child.FileName) ? child.FileName
            : null;
    }

    /// <summary>The length the attachment writers truncate <c>sprk_documentname</c> to (their <c>TruncateTo(name, 200)</c>).</summary>
    private const int DocumentNameColumnLength = 200;

    /// <summary>Whether <paramref name="documentName"/> is exactly the first <see cref="DocumentNameColumnLength"/> characters of a
    /// longer <paramref name="fileName"/> — the shape a writer leaves for an own name past the column (review F1-b).</summary>
    private static bool IsTruncatedFileName(string? documentName, string? fileName) =>
        documentName is { Length: DocumentNameColumnLength }
        && fileName is not null
        && fileName.Length > DocumentNameColumnLength
        && fileName.StartsWith(documentName, StringComparison.Ordinal);

    /// <summary>
    /// Task 141 review: whether the <c>.eml</c> row <paramref name="emlRow"/> stores the email <paramref name="requestEmail"/>
    /// describes, by the rule <c>resolve-email-identity</c> found it with (<c>DocumentUrlIdentityResolution.ResolveByEmailMessageIdAsync</c>):
    /// the row's own <c>sprk_emailmessageid</c> equals either key, OR its <c>sprk_relatedcommunication</c>'s
    /// <c>sprk_internetmessageid</c> equals the RFC Message-ID (a mailbox-captured or Spaarke-sent archive stores no key of its
    /// own). Compared case-insensitively, as Dataverse string equality is. No key, an unreadable row or a communication that
    /// cannot be found: not this email (fail closed). The communication is read only when the row's own key does not match.
    /// </summary>
    internal async Task<bool> IsTheNamedEmailAsync(
        Microsoft.Xrm.Sdk.Entity? emlRow, RequestEmailKeys requestEmail, CancellationToken cancellationToken)
    {
        if (emlRow is null)
        {
            return false;
        }

        var stored = emlRow.GetAttributeValue<string>(EmailMessageIdColumn);
        if (SameKey(stored, requestEmail.RfcMessageId) || SameKey(stored, requestEmail.ExchangeItemId))
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(requestEmail.RfcMessageId) || CommunicationOf(emlRow) is not { } communicationId)
        {
            return false;
        }

        var communication = await _entities.RetrieveAsync(
            CommunicationEntityName, communicationId, new[] { CommunicationInternetMessageIdColumn }, cancellationToken);
        return SameKey(communication?.GetAttributeValue<string>(CommunicationInternetMessageIdColumn), requestEmail.RfcMessageId);
    }

    private static bool SameKey(string? stored, string? requested) =>
        !string.IsNullOrWhiteSpace(stored)
        && !string.IsNullOrWhiteSpace(requested)
        && string.Equals(stored, requested, StringComparison.OrdinalIgnoreCase);

    /// <summary>The <c>.eml</c> row's own <c>sprk_relatedcommunication</c>, or <see langword="null"/>.</summary>
    private static Guid? CommunicationOf(Microsoft.Xrm.Sdk.Entity? emlRow) =>
        emlRow?.GetAttributeValue<Microsoft.Xrm.Sdk.EntityReference>(RelatedCommunicationColumn) is { Id: var id } && id != Guid.Empty
            ? id
            : null;

    /// <summary>
    /// Task 141: whether a document the request named is a saved email: flagged an email archive
    /// (<c>sprk_isemailarchive = true</c>), the predicate <c>resolve-email-identity</c> finds the saved <c>.eml</c> by
    /// (<c>DocumentUrlIdentityResolution</c>). Task 141 review (F3): a <c>.eml</c> FILE NAME is not enough: a forwarded
    /// <c>.eml</c> saved as an attachment child of another email is named so too, and is not the email archive itself.
    /// </summary>
    internal static bool IsSavedEmail(DocumentEntity document) => document.IsEmailArchive == true;

    /// <summary>
    /// Task 141 review (F5): whether the <c>.eml</c> row carries the invoice-submission marker
    /// (<see cref="InheritedAccessPermission.SubmissionMarkerColumn"/>). A value of another type throws: the caller refuses.
    /// </summary>
    private static bool IsSubmissionEmail(Microsoft.Xrm.Sdk.Entity? emlRow) =>
        emlRow?.GetAttributeValue<bool?>(InheritedAccessPermission.SubmissionMarkerColumn) == true;

    private static string? NonEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private const string OwnerColumn = "ownerid";

    /// <summary>Task 155e (F3): the row's columns besides its links that <see cref="FilingOf"/> reads.</summary>
    private static readonly string[] EmlFilingColumns =
        [OwnerColumn, InheritedAccessPermission.Column, Sprk.Bff.Api.Services.Access.AccessInheritance.Column];

    /// <summary>
    /// Task 155e (F3): <paramref name="emlRow"/>'s own filing (<see cref="EmlFiling"/>) as this plan read it; <see langword="null"/>
    /// when the row names no record in a filing lookup (the add then copies nothing and runs as before).
    /// </summary>
    internal static EmlFiling? FilingOf(Microsoft.Xrm.Sdk.Entity? emlRow)
    {
        if (emlRow is null)
            return null;

        var targets = TargetsOf(emlRow);
        if (targets.Count == 0)
            return null;

        var permission = emlRow.GetAttributeValue<Microsoft.Xrm.Sdk.OptionSetValue>(InheritedAccessPermission.Column)?.Value;
        var record = NonEmpty(emlRow.GetAttributeValue<string>(Sprk.Bff.Api.Services.Access.AccessInheritance.Column));
        var withRecord = permission is not null && record is not null;
        return new EmlFiling(
            targets,
            OwnerTeamOf(emlRow),
            withRecord ? permission : null,
            withRecord ? record : null);
    }

    private static Dictionary<string, Microsoft.Xrm.Sdk.EntityReference?> TargetsOf(Microsoft.Xrm.Sdk.Entity emlRow)
    {
        var targets = new Dictionary<string, Microsoft.Xrm.Sdk.EntityReference?>(StringComparer.OrdinalIgnoreCase);
        foreach (var column in EmailDocumentFilingMap.OwnedColumns)
        {
            if (emlRow.GetAttributeValue<Microsoft.Xrm.Sdk.EntityReference>(column) is { } link && link.Id != Guid.Empty)
                targets[column] = new Microsoft.Xrm.Sdk.EntityReference(link.LogicalName, link.Id);
        }

        return targets;
    }

    private static bool IsFilingColumn(DocumentLinkField field) =>
        EmailDocumentFilingMap.OwnedColumns.Contains(field.LogicalName, StringComparer.OrdinalIgnoreCase);

    private static bool IsPickColumn(DocumentLinkField field) => string.Equals(
        DocumentAssociationMap.AssociationFieldFor(field.TargetEntityLogicalName)?.LogicalName, field.LogicalName,
        StringComparison.OrdinalIgnoreCase);

    /// <summary>A record link (an IP right, an agreement) that is neither filing nor pick: it can narrow the email, and a child would lose
    /// it. Not the communication, which is carried, nor <c>sprk_email</c>, which names the email's own activity.</summary>
    private static bool HasALinkNoCreateHereWrites(Microsoft.Xrm.Sdk.Entity emlRow) => DocumentLinkFields.All.Any(field =>
        !IsFilingColumn(field) && !IsPickColumn(field) && field.LogicalName is not (RelatedCommunicationColumn or "sprk_email")
        && emlRow.GetAttributeValue<Microsoft.Xrm.Sdk.EntityReference>(field.LogicalName) is { } link && link.Id != Guid.Empty);

    private static List<(string Column, Microsoft.Xrm.Sdk.EntityReference Record)> PicksBesideTheFilingOf(Microsoft.Xrm.Sdk.Entity emlRow) =>
        DocumentLinkFields.All
            .Where(field => !IsFilingColumn(field) && IsPickColumn(field))
            .Select(field => (field.LogicalName, Record: emlRow.GetAttributeValue<Microsoft.Xrm.Sdk.EntityReference>(field.LogicalName)))
            .Where(link => link.Record is { } record && record.Id != Guid.Empty)
            .Select(link => (link.LogicalName, link.Record!))
            .ToList();

    private static Guid? OwnerTeamOf(Microsoft.Xrm.Sdk.Entity emlRow) =>
        emlRow.GetAttributeValue<Microsoft.Xrm.Sdk.EntityReference>(OwnerColumn) is { LogicalName: "team" } owner && owner.Id != Guid.Empty
            ? owner.Id
            : null;

    /// <summary>
    /// #4848: what a first save's RETRY gives its attachments: owner team, filing, communication and Access Permission of the <c>.eml</c>
    /// row as it is now, which may have been re-filed, narrowed or made secure since the save queued <paramref name="payload"/>. As an
    /// attachments add copies them (<see cref="FilingOf"/>), and also for an <c>.eml</c> that has no filing.
    /// <see langword="null"/> when the row is gone or its children cannot be made like it: no owner team, a filing a create cannot
    /// write, or an unknown level. A level the create cannot write (no level record, or no communication) makes the child Restricted.
    /// A read that faults throws.
    /// </summary>
    internal static async Task<EmlNow?> AsTheEmlIsNowAsync(
        IGenericEntityService entities, Guid emlDocumentId, UploadFinalizationPayload payload, CancellationToken cancellationToken)
    {
        var columns = DocumentLinkFields.LogicalNames.Concat(EmlFilingColumns).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var row = await entities.RetrieveAsync("sprk_document", emlDocumentId, columns, cancellationToken);
        if (row is null || OwnerTeamOf(row) is not { } team)
            return null;

        var targets = TargetsOf(row);
        var communication = CommunicationOf(row);
        var permission = row.GetAttributeValue<Microsoft.Xrm.Sdk.OptionSetValue>(InheritedAccessPermission.Column)?.Value;
        var record = NonEmpty(row.GetAttributeValue<string>(Sprk.Bff.Api.Services.Access.AccessInheritance.Column));
        if (EmailFilingAtCreate.CopyOfEmlFiling(new EmlFiling(targets, team, permission, record)) is not { } copy
            || HasALinkNoCreateHereWrites(row)
            || Sprk.Bff.Api.Services.Access.SecureRootInheritance.RankOf(permission) < 0) // no known level
        {
            return null;
        }

        // What the create writes as the save's pick, not as the communication's filing: a pick the filing map does not own (a To Do),
        // and any filing when there is no communication. It names one record, in the column the pick's map gives its table.
        var picks = PicksBesideTheFilingOf(row);
        if (communication is null)
        {
            picks.AddRange(targets.Select(target => (target.Key, target.Value!)));
            targets.Clear();
        }

        if (picks.Count > 1
            || (picks.Count == 1 && targets.Count > 0)
            || picks.Any(pick => !string.Equals(
                DocumentAssociationMap.AssociationFieldFor(pick.Record.LogicalName)?.LogicalName, pick.Column, StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        var pick = picks.Select(p => p.Record).SingleOrDefault();

        // The after-create check (re-filed meanwhile?) of a save filed like its communication still runs, against the communication as
        // the save planned it: a change since then marks the new document for the alignment pass.
        if (targets.Count > 0 && communication == payload.RelatedCommunicationId
            && payload.EmailFilingDecision is { Outcome: EmailFilingDecisionOutcome.Filed, PlannedOn: { } plannedOn })
        {
            copy = copy with { Outcome = EmailFilingDecisionOutcome.Filed, PlannedOn = plannedOn };
        }

        return new EmlNow(team, pick?.LogicalName, pick?.Id, communication, communication is null ? null : copy);
    }

    /// <summary>#4848: <see cref="AsTheEmlIsNowAsync"/>'s answer. The association is the record written as the save's pick, if any.</summary>
    internal sealed record EmlNow(
        Guid OwnerTeam, string? AssociationType, Guid? AssociationId, Guid? Communication, EmailFilingDecisionPayload? Filing);
}
