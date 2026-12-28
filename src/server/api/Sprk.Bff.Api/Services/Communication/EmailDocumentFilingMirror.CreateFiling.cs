using System.Security.Cryptography;
using System.Text;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Dataverse;

namespace Sprk.Bff.Api.Services.Communication;

public sealed partial class EmailDocumentFilingMirror
{
    /// <summary>The helper's create-time services, as this mirror holds them (the retry plans through the same helper).</summary>
    internal CreateFiling AtCreate => new(_ownership, _restamper, _appOnly, _logger, _shares, this);

    /// <summary>
    /// Task 158 round 6 (item 1, uac-r2): the create helper filed <paramref name="documentId"/> to C's filing as the plan read it
    /// (<paramref name="plannedFiling"/>), and C was no longer a confirmed email right after the create — an Undo (or any
    /// un-confirm) whose own pass listed C's documents before this one existed. Undo's own rule is applied to it, as if the Undo
    /// pass had seen it (uac-r2 Undo conditions 1-4; no person's intent is involved: the helper made that filing a moment ago):
    /// a document that still follows that filing (<see cref="Follows(Entity, PriorFiling)"/>) has every owned column cleared in
    /// THE per-document write (<see cref="WriteDocumentAsync"/>: task 159's core with no person, one update at the document's row
    /// version). Un-filing never loosens: no person, so the owner is kept (<see cref="UnfiledOwnership.KeepCreator"/>) and decided
    /// only through the resolver; its stored secure flag and Access Permission stay; a move off a SECURE record needs a person's
    /// F3 rights, so it is held (a Warning with the ids and the code; the document stays, fail closed), and so is a move off an
    /// effectively Restricted record (round 6 item 3). No retry entry is written.
    /// <see langword="true"/> when the document is off that filing (un-filed now, or filed to nothing already): its secure sharee
    /// sync is not run by the create. Never throws.
    /// </summary>
    internal async Task<bool> UnfileCreatedAfterUnconfirmAsync(
        Guid communicationId, Guid documentId, IReadOnlyList<EntityReference> plannedFiling)
    {
        try
        {
            var document = await _appOnly
                .RetrieveAsync(DocumentTable, documentId, DocumentColumns, CancellationToken.None)
                .ConfigureAwait(false);
            if (document is null)
            {
                _logger.LogWarning(
                    "Email-document create: communication {CommunicationId} was un-confirmed while document {DocumentId} was "
                    + "created on its filing, and the document was not found to un-file.", communicationId, documentId);
                return false;
            }

            if (FiledRecordsOf(document).Count == 0)
                return true;

            if (!Follows(document, PriorFiling.Of(false, plannedFiling)))
            {
                // Filed elsewhere since the create (a person): Undo's rule leaves a document filed on its own where it is.
                _logger.LogInformation(
                    "Email-document create: communication {CommunicationId} was un-confirmed while document {DocumentId} was "
                    + "created on its filing; the document is filed on its own now and is left where it is.",
                    communicationId, documentId);
                return false;
            }

            var cleared = EmailDocumentFilingMap.OwnedColumns.ToDictionary(
                c => c, _ => (EntityReference?)null, StringComparer.OrdinalIgnoreCase);
            switch (await WriteDocumentAsync(communicationId, document, cleared, governing: null, refiler: null).ConfigureAwait(false))
            {
                case DocumentWrite.Written:
                    await _restamper.RefreshInheritedAccessPermissionAsync(DocumentTable, documentId, CancellationToken.None)
                        .ConfigureAwait(false);
                    await RefreshIndexesAsync([document]).ConfigureAwait(false);
                    _logger.LogWarning(
                        "Email-document create: communication {CommunicationId} was un-confirmed while document {DocumentId} was "
                        + "created on its filing; the document was un-filed, as the un-confirm's own pass un-files its documents.",
                        communicationId, documentId);
                    return true;
                case DocumentWrite.HeldSecureExit:
                    _logger.LogWarning(
                        "Email-document create: communication {CommunicationId} was un-confirmed while document {DocumentId} was "
                        + "created on its filing; the document stays on its secure record: un-filing it needs a person (the "
                        + "re-file log gives the code).", communicationId, documentId);
                    return false;
                case DocumentWrite.HeldRestrictedExit:
                    // Task 158 round 6 (item 3, uac-r2): a move with no person off an effectively Restricted record waits for a
                    // person, as a secure exit does.
                    _logger.LogWarning(
                        "Email-document create: communication {CommunicationId} was un-confirmed while document {DocumentId} was "
                        + "created on its filing; the document stays on its Restricted record: un-filing it needs a person (the "
                        + "re-file log gives the code).", communicationId, documentId);
                    return false;
                default:
                    _logger.LogError(
                        "Email-document create: communication {CommunicationId} was un-confirmed while document {DocumentId} was "
                        + "created on its filing, and the document could not be un-filed (the re-file log says why); it stays on "
                        + "the communication's earlier filing.", communicationId, documentId);
                    return false;
            }
        }
        catch (Exception ex)
        {
            _logger.LogCritical(ex,
                "Email-document create: communication {CommunicationId} was un-confirmed while document {DocumentId} was created on "
                + "its filing, and whether the document was un-filed could not be settled.", communicationId, documentId);
            return false;
        }
    }

    /// <summary>How <see cref="CreateFiling.CreateAsync"/> ended.</summary>
    internal enum CreateFilingOutcome
    {
        /// <summary>C is no confirmed (Resolved) email, or the document is no email document of it: nothing of C's filing was
        /// written (owner Q1, unchanged). Round 5d item 1: when C was confirmed during the create, the document may
        /// have got an "unfiled at create" entry for the retry.</summary>
        NotConfirmed,

        /// <summary>The document was created filed like C: C's filing columns, its owner and its Access Permission in the create
        /// (and, round 5b, its secure record's sharees mirrored onto it right after).</summary>
        Filed,

        /// <summary>Filing could not be decided (uac-r2 condition 5): the document was created unfiled, as before, and an
        /// "unfiled at create" entry was put in C's retry marker.</summary>
        CreatedUnfiled,

        /// <summary>Task 158 round 5b (owner ruling 2026-10-06, outbound archive option A): the row already held a record link
        /// (the copy of a secure source, carrying the source's secure record; round 5d item 6: any filing link, to any record,
        /// C's own included). It is as protected as its source and was created exactly as the caller built it: no filing of C,
        /// no entry, no Error.</summary>
        LeftAsBuilt,
    }

    /// <summary>What <see cref="CreateFiling.CreateAsync"/> created and how.</summary>
    internal sealed record CreateFilingResult(Guid DocumentId, CreateFilingOutcome Outcome, string? ReasonCode);

    /// <summary>
    /// spaarkeai-word-add-in-r1 task 158 round 4a (uac-r2 create-path conditions 1-6 and follow-up rulings Q1/Q2): THE create-time
    /// filing of a document that follows an email communication C — its archived .eml and its attachment documents. Given C as it is
    /// at that moment, when C is a Resolved email (<see cref="TargetsOf"/>, the one computation the mirror and the backfill use;
    /// condition 1) the document is created with C's filing columns, the owner the resolver answers for the DOCUMENT
    /// (<see cref="RecordOwnershipContext.ForChild"/> with C's filing staged, so a later mirror pass asks the same question; Q2,
    /// condition 3) and the Access Permission the shared new-document decision gives it
    /// (<see cref="CoreAncestorResolver.DecideNewDocumentAccessPermissionAsync"/>; condition 4), all in the ONE create call
    /// (condition 2). Not Resolved, not an email, an invoice-submission document or a document the classifier does not call an
    /// email document of C: nothing of C's filing is written (condition 6). A row that already holds any filing link (a secure
    /// source's copy; round 5d item 6: to any record, C's own included) is created as built (<see cref="CreateFilingOutcome.LeftAsBuilt"/>, round 5b). When filing
    /// cannot be decided (an owner refused or not read, a secure placement refused, an Access Permission not decided, a read
    /// fault, a staged column already naming another of C's records): the document is created unfiled exactly as the caller built it, C's retry marker gets an "unfiled at create" entry
    /// bound to C's filing as the entry write reads it (<see cref="BindingOf"/>; Q1 limits 1-2, this class alone writes one; round
    /// 5d: only while C is a Resolved email with a pair and the document an unfiled follower), and an Error naming the ids and a
    /// reason code is logged (condition 5). It never throws for any of that: only the caller's own create can throw.
    /// </summary>
    /// <remarks>Component Justification (CLAUDE.md §11): (1) Existing — <c>CommunicationService.StageArchiveRecordLink</c> staged
    /// the filing columns of the send's .eml only, with its owner from C and its Access Permission patched after the create. (2)
    /// Extension — it is that staging, moved here beside <see cref="TargetsOf"/> and extended with the owner and access decision
    /// the unified create already makes; the send path now calls this. (3) Cost of doing nothing — a Resolved email's attachments
    /// and on-demand archives are created filed to nothing, and the send's .eml exists for a moment without its Access
    /// Permission (owner rule 2026-11-27: an email and its documents are always filed alike).</remarks>
    internal sealed class CreateFiling
    {
        /// <summary>The reason codes of condition 5 (logged; never returned to a caller of an API).</summary>
        internal const string CommunicationUnreadable = "communication_unreadable";
        internal const string FilingConflict = "filing_conflict";
        internal const string OwnerRefused = "owner_refused";
        internal const string OwnerUnreadable = "owner_unreadable";
        internal const string AccessUnreadable = "access_unreadable";
        internal const string AccessUndecided = "access_undecided";
        internal const string PlanFault = "plan_fault";

        private readonly IRecordOwnershipResolver _ownership;
        private readonly Func<string, CancellationToken, Task<IReadOnlySet<string>>> _probeColumns;
        private readonly Func<string, IReadOnlyDictionary<string, object>, int?, CancellationToken,
            Task<CoreAncestorResolver.NewDocumentAccessPermission>> _decideAccess;
        private readonly IGenericEntityService _appOnly;
        private readonly ILogger _logger;
        private readonly SecureChildShareSynchronizer? _shares;
        private readonly EmailDocumentFilingMirror? _mirror;

        /// <summary>
        /// bff-performance-r1 task 010 (FR-06): the email send request's or the post-send job run's business-unit and team
        /// configuration cache (<see cref="RecordOwnerLookupCache"/>), read by this create's owner question and its secure sharee
        /// mirror. <see langword="null"/> (every other caller): each reads, as before.
        /// </summary>
        internal RecordOwnerLookupCache? OwnerLookups { get; init; }

        /// <summary>
        /// Task 172: the copy of a sent attachment. A document created NOT filed like C (left as built, or C not confirmed) still
        /// gets the decided Access Permission in its create: the most restrictive of its own and what its filing gives it, as a
        /// filed one does. Where that cannot be decided it is created as built, with its own level only, never with Restricted as
        /// its own (that would stay for good); one Warning names it, and the reconciliation job sets what its filing gives.
        /// </summary>
        internal bool DecidesAccessWhenNotFiled { get; init; }

        /// <param name="appOnly">THE app-only entity service (the BFF's own identity): C is read and its marker written through it.</param>
        /// <param name="shares">uac-r2's per-child sharee mirror (<see cref="SecureChildShareSynchronizer.SyncChildAsync(string, Guid, CancellationToken)"/>),
        /// run for a document created filed (round 5b, item 6); <see langword="null"/> where the host composes none (the */2
        /// reconcile then mirrors it, and each such create logs one Warning with the ids: round 5c, item 6b).</param>
        /// <param name="mirror">Round 6 (item 1): the mirror whose per-document write un-files a document created filed when C was
        /// un-confirmed during its create (<see cref="UnfileCreatedAfterUnconfirmAsync"/>); <see langword="null"/> where the host
        /// composes none (that case is then logged as an Error with the ids, and the document stays on C's earlier filing).</param>
        internal CreateFiling(
            IRecordOwnershipResolver ownership, CoreAncestorResolver coreAncestors, IGenericEntityService appOnly, ILogger logger,
            SecureChildShareSynchronizer? shares = null, EmailDocumentFilingMirror? mirror = null)
            : this(ownership, (coreAncestors ?? throw new ArgumentNullException(nameof(coreAncestors))).ProbeColumnsAsync,
                coreAncestors.DecideNewDocumentAccessPermissionAsync, appOnly, logger, shares, mirror)
        {
        }

        /// <summary>The mirror's form: it holds the restamper, which passes the same two questions through to the resolver.</summary>
        internal CreateFiling(
            IRecordOwnershipResolver ownership, CoreAncestorRestamper restamper, IGenericEntityService appOnly, ILogger logger,
            SecureChildShareSynchronizer? shares = null, EmailDocumentFilingMirror? mirror = null)
            : this(ownership, (restamper ?? throw new ArgumentNullException(nameof(restamper))).ProbeColumnsAsync,
                restamper.DecideNewDocumentAccessPermissionAsync, appOnly, logger, shares, mirror)
        {
        }

        private CreateFiling(
            IRecordOwnershipResolver ownership,
            Func<string, CancellationToken, Task<IReadOnlySet<string>>> probeColumns,
            Func<string, IReadOnlyDictionary<string, object>, int?, CancellationToken, Task<CoreAncestorResolver.NewDocumentAccessPermission>> decideAccess,
            IGenericEntityService appOnly, ILogger logger, SecureChildShareSynchronizer? shares, EmailDocumentFilingMirror? mirror)
        {
            _ownership = ownership ?? throw new ArgumentNullException(nameof(ownership));
            _probeColumns = probeColumns;
            _decideAccess = decideAccess;
            _appOnly = appOnly ?? throw new ArgumentNullException(nameof(appOnly));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _shares = shares;
            _mirror = mirror;
        }

        /// <summary>The plan for one document (<see cref="PlanAsync"/>).</summary>
        /// <param name="AwaitsConfirm">Round 5d item 1: <see cref="CreateFilingOutcome.NotConfirmed"/> because C (an email) is not
        /// Resolved — a confirm may land before the document exists, so the create looks at C once more after it.</param>
        internal sealed record Plan(
            CreateFilingOutcome Outcome, string? ReasonCode, IReadOnlyDictionary<string, object> Columns, RecordOwnerResolution? Owner,
            bool AwaitsConfirm = false)
        {
            internal static Plan NotConfirmed { get; } = new(CreateFilingOutcome.NotConfirmed, null, new Dictionary<string, object>(), null);

            internal static Plan NotYetConfirmed { get; } =
                new(CreateFilingOutcome.NotConfirmed, null, new Dictionary<string, object>(), null, AwaitsConfirm: true);

            internal static Plan LeftAsBuilt { get; } = new(CreateFilingOutcome.LeftAsBuilt, null, new Dictionary<string, object>(), null);

            internal static Plan Undecided(string reason) =>
                new(CreateFilingOutcome.CreatedUnfiled, reason, new Dictionary<string, object>(), null);
        }

        /// <summary>
        /// Creates <paramref name="document"/> through the app-only entity service the helper holds (the one create the
        /// <see cref="PlanAsync"/> outcome was decided for: Q1 limit 1 holds by construction, no caller supplies its own create),
        /// filed like C when C is a Resolved email (see the class remarks). <paramref name="current"/> is C as the caller holds it
        /// (its type, status, pair and regarding lookups: <see cref="CurrentColumns"/>); <see langword="null"/>: read here, app-only,
        /// just before the create (task 158 round 5 item 2: every production caller passes <see langword="null"/>). A document
        /// created filed is marked for the retry when C was re-filed during the create (<see cref="MarkIfReFiledMeanwhileAsync"/>).
        /// </summary>
        internal async Task<CreateFilingResult> CreateAsync(
            Entity document, Guid communicationId, Entity? current, RecordRequester? requestedBy, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(document);

            Plan plan;
            if (current is null)
            {
                try
                {
                    // A row that is not found reads as null: undecided, as a fault is.
                    current = await _appOnly.RetrieveAsync(CommunicationTable, communicationId, CurrentColumns.ToArray(), ct)
                        .ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    _logger.LogWarning(ex,
                        "Email-document create: communication {CommunicationId} could not be read before its document's create.",
                        communicationId);
                    current = null;
                }
            }

            plan = current is null
                ? Plan.Undecided(CommunicationUnreadable)
                : await PlanAsync(document, communicationId, current, requestedBy, ct).ConfigureAwait(false);

            if (plan.Outcome == CreateFilingOutcome.Filed)
                Apply(document, plan);

            var accessLeftToReconciler = plan.Outcome != CreateFilingOutcome.Filed && DecidesAccessWhenNotFiled
                && !await ApplyAccessOnlyAsync(document, communicationId, ct).ConfigureAwait(false);

            var documentId = await _appOnly.CreateAsync(document, ct).ConfigureAwait(false);
            if (accessLeftToReconciler)
            {
                _logger.LogWarning(
                    "Email-document create: document {DocumentId} of communication {CommunicationId} was created with its own Access "
                    + "Permission only: what its filing gives it could not be decided. The reconciliation job sets it.",
                    documentId, communicationId);
            }

            return await AfterCreateAsync(documentId, communicationId, current, plan).ConfigureAwait(false);
        }

        /// <returns>Whether it was decided; when not, nothing is written on <paramref name="document"/>.</returns>
        private async Task<bool> ApplyAccessOnlyAsync(Entity document, Guid communicationId, CancellationToken ct)
        {
            var access = await DecideAccessOnlyAsync(document, communicationId, ct).ConfigureAwait(false);
            if (!access.IsDecided)
                return false;
            if (access.Permission is { } level)
                document[InheritedAccessPermission.Column] = new OptionSetValue(level);
            if (access.Record is { } record)
                document[AccessInheritance.Column] = record;
            return true;
        }

        /// <summary>
        /// Task 155a: the steps <see cref="CreateAsync"/> runs AFTER its create, as ONE internal method, for a caller that created the
        /// document itself (the Office save's typed create, which writes <paramref name="plan"/>'s columns in its own one create
        /// call): the re-filed-meanwhile check / retry entry and the secure sharee mirror for a document created filed; the look at
        /// C after a create planned while C was not yet confirmed; the "unfiled at create" entry and its Error for a document created
        /// unfiled. <paramref name="current"/> is C as the plan was decided on (<see cref="PlanAsync"/>'s input) and is required for
        /// a filed plan. Never throws for any of it: every step logs its own failure.
        /// </summary>
        internal async Task<CreateFilingResult> AfterCreateAsync(Guid documentId, Guid communicationId, Entity? current, Plan plan)
        {
            ArgumentNullException.ThrowIfNull(plan);
            if (plan.Outcome == CreateFilingOutcome.Filed)
                ArgumentNullException.ThrowIfNull(current);

            if (plan.Outcome == CreateFilingOutcome.LeftAsBuilt)
            {
                _logger.LogInformation(
                    "Email-document create: document {DocumentId} of communication {CommunicationId} already held a filing link "
                    + "of its own; it was created as built, not filed like the communication.",
                    documentId, communicationId);
            }

            if (plan.Outcome == CreateFilingOutcome.Filed)
            {
                // Round 5d item 5: the re-filed-meanwhile check first. A document it marked pending is on C's earlier filing, and
                // the retry's move re-syncs its sharees; sharing it now would give the earlier secure record's people access.
                if (!await MarkIfReFiledMeanwhileAsync(communicationId, documentId, current!).ConfigureAwait(false))
                    await MirrorSecureShareesAsync(documentId, communicationId).ConfigureAwait(false);
            }

            if (plan.AwaitsConfirm)
            {
                // Round 5d item 1 (uac-r2, option A): C was not Resolved for the plan, so the document was created unfiled. A confirm
                // whose own mirror pass listed C's documents before this one existed would miss it: the helper looks at C ONCE
                // after the create, and puts an "unfiled at create" entry in C's marker only when C is Resolved with a pair then
                // and the document is still an unfiled follower (bound to C as read then), so the next retry files it.
                if (await AddCreateEntryAsync(communicationId, documentId, raceCheck: true).ConfigureAwait(false)
                    == CreateEntryOutcome.Marked)
                {
                    _logger.LogWarning(
                        "Email-document create: communication {CommunicationId} was confirmed while document {DocumentId} was "
                        + "created unfiled; the document is marked for the alignment pass.", communicationId, documentId);
                }
            }

            if (plan.Outcome != CreateFilingOutcome.CreatedUnfiled)
                return new CreateFilingResult(documentId, plan.Outcome, null);

            // Round 5d item 2: the entry is bound to C as the entry write reads it, and written only when that read shows C
            // Resolved with a pair and the document still an unfiled follower; the Error says which way it went (ids + reasons).
            var entry = await AddCreateEntryAsync(communicationId, documentId, raceCheck: false).ConfigureAwait(false);
            if (entry == CreateEntryOutcome.Marked)
            {
                _logger.LogError(
                    "Email-document create: document {DocumentId} of communication {CommunicationId} was created unfiled because "
                    + "its filing could not be decided ({ReasonCode}); it is marked for the alignment pass.",
                    documentId, communicationId, plan.ReasonCode);
            }
            else if (ReasonOf(entry) is { } why)
            {
                _logger.LogError(
                    "Email-document create: document {DocumentId} of communication {CommunicationId} was created unfiled because "
                    + "its filing could not be decided ({ReasonCode}), and it is left unfiled, not marked: {LeftUnfiledReason}.",
                    documentId, communicationId, plan.ReasonCode, why);
            }
            else
            {
                _logger.LogError(
                    "Email-document create: document {DocumentId} of communication {CommunicationId} was created unfiled because "
                    + "its filing could not be decided ({ReasonCode}), and it could not be marked (see the Critical).",
                    documentId, communicationId, plan.ReasonCode);
            }

            return new CreateFilingResult(documentId, CreateFilingOutcome.CreatedUnfiled, plan.ReasonCode);
        }

        /// <summary>
        /// THE decision for one document of C (the create's and the marked retry's; Q1 limit 5): <see cref="Plan.NotConfirmed"/>
        /// when nothing of C's filing applies, a filed plan (the columns, the owner and the Access Permission to write), or an
        /// undecided one with its reason code. <paramref name="document"/> is not changed. Never throws (cancellation aside): an
        /// unexpected fault anywhere in the decision (a malformed row, the classifier, the staging) is undecided
        /// (<see cref="PlanFault"/>, condition 5), so the caller's create is never aborted by it. <paramref name="valueNeedsItsRecord"/>:
        /// see <see cref="DecideAccessOnlyAsync"/>.
        /// </summary>
        internal async Task<Plan> PlanAsync(
            Entity document, Guid communicationId, Entity communication, RecordRequester? requestedBy, CancellationToken ct,
            bool valueNeedsItsRecord = false)
        {
            ArgumentNullException.ThrowIfNull(document);
            ArgumentNullException.ThrowIfNull(communication);
            try
            {
                return await DecideAsync(document, communicationId, communication, requestedBy, ct, valueNeedsItsRecord)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _logger.LogWarning(ex,
                    "Email-document create: the filing of a document of communication {CommunicationId} could not be decided "
                    + "(unexpected fault).", communicationId);
                return Plan.Undecided(PlanFault);
            }
        }

        private async Task<Plan> DecideAsync(
            Entity document, Guid communicationId, Entity communication, RecordRequester? requestedBy, CancellationToken ct,
            bool valueNeedsItsRecord)
        {
            if (!IsEmail(communication) || IsSubmissionDocument(document))
                return Plan.NotConfirmed;
            if (TargetsOf(communication) is not { } targets)
                return Plan.NotYetConfirmed; // round 5d item 1: not Resolved (yet)

            // Hand-linked documents never follow (owner 2026-12-06): THE classifier decides, as for the mirror and the backfill.
            if (EmailDocumentClassifier.Classify([document], communicationId)[document.Id] == EmailDocumentClass.LinkedOnly)
                return Plan.NotConfirmed;

            // Owner ruling 2026-10-06 (outbound archive option A): a row that already holds a filing link (any of them, direct or
            // related, as the mirror reads them: FiledRecordsOf) is the copy of a secure source, carrying that source's secure
            // record. It is as protected as the source and goes to the source's placement only: C's filing is never added to it
            // (it would then follow C as filed on its own) and it is no undecided filing either. Round 5d item 6 (uac-r2, option
            // a): stamped means left as built, WHATEVER C's records are — also when the stamped record is one of C's own.
            if (FiledRecordsOf(document).Count > 0)
                return Plan.LeftAsBuilt;

            var staged = new Entity(document.LogicalName, document.Id);
            foreach (var attribute in document.Attributes)
                staged[attribute.Key] = attribute.Value;

            var columns = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            foreach (var (column, target) in targets)
            {
                if (target is null)
                    continue; // a create writes only what the filing names

                // A column the caller already set to another record is never overwritten. Round 5d item 6: a row holding any real
                // filing link is left as built above, so this is reached only for a lookup that names no record (an empty id,
                // which FiledRecordsOf does not count): that row stays undecided, as before. Round 5e item 5(b): kept, not removed —
                // nothing else stops the create writing C's record over a lookup the caller set, and a malformed row is not
                // decided (pinned: Round5e_Item5b_ACreateRowHoldingAnEmptyIdLookup_InOneOfCsColumns_IsCreatedUnfiled_FilingConflict).
                if (staged.GetAttributeValue<EntityReference>(column) is { } held
                    && (held.Id != target.Id || !string.Equals(held.LogicalName, target.LogicalName, StringComparison.OrdinalIgnoreCase)))
                {
                    return Plan.Undecided(FilingConflict);
                }

                staged[column] = target;
                columns[column] = target;
            }

            RecordOwnerResolution owner;
            try
            {
                owner = await _ownership.ResolveOwnerAsync(
                        RecordOwnershipContext.ForChild(staged) with { RequestedBy = requestedBy, LookupCache = OwnerLookups }, ct)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _logger.LogWarning(ex,
                    "Email-document create: the owner of a document of communication {CommunicationId} could not be resolved.",
                    communicationId);
                return Plan.Undecided(OwnerUnreadable);
            }

            if (owner.IsRefused)
            {
                _logger.LogWarning(
                    "Email-document create: the owner of a document of communication {CommunicationId} was refused ({Code}).",
                    communicationId, owner.RefusalCode);
                return Plan.Undecided(OwnerRefused);
            }

            var access = await DecideAccessOnlyAsync(staged, communicationId, ct, valueNeedsItsRecord).ConfigureAwait(false);
            if (!access.IsDecided)
                return Plan.Undecided(access.ReasonCode!);
            if (access.Permission is { } level)
                columns[InheritedAccessPermission.Column] = new OptionSetValue(level);
            if (access.Record is { } record)
                columns[AccessInheritance.Column] = record;

            return new Plan(CreateFilingOutcome.Filed, null, columns, owner);
        }

        /// <summary>The Access Permission of a new document as <see cref="DecideAccessOnlyAsync"/> decided it. Not decided
        /// (<see cref="IsDecided"/> false, with its <see cref="ReasonCode"/>): nothing may be written, fail closed.</summary>
        /// <param name="IsDecided">The parents were read and decided; false when they could not be.</param>
        /// <param name="Permission">The <c>sprk_accesspermission</c> option value the create writes, or <see langword="null"/>
        /// when it writes none (the row keeps its default, or this environment has no such column).</param>
        /// <param name="Record">The own-narrowing record (<c>sprk_accessinheritance</c>) written with it, or <see langword="null"/>.</param>
        /// <param name="ReasonCode"><see cref="AccessUndecided"/> or <see cref="AccessUnreadable"/> when not decided.</param>
        internal sealed record AccessDecision(bool IsDecided, int? Permission, string? Record, string? ReasonCode);

        /// <summary>
        /// THE new-document Access Permission decision of <see cref="PlanAsync"/> (condition 4), asked on its own — task 155a, for a
        /// document whose C is NOT a Resolved email, where the plan carries no columns (<see cref="Plan.NotYetConfirmed"/>) but the
        /// document's Access Permission is still the most restrictive of what its parents give (owner rule M6: C's stored and
        /// inherited value, and the record the user picked). Runs <c>CoreAncestorResolver.DecideNewDocumentAccessPermissionAsync</c>
        /// over <paramref name="staged"/> exactly as the plan does; <paramref name="staged"/> is not changed. Never throws
        /// (cancellation aside): a fault is not decided (<see cref="AccessUnreadable"/>).
        /// </summary>
        /// <param name="valueNeedsItsRecord">
        /// Task 155f (C1, uac-r2's gate condition on PR #3987): the caller creates through the typed Office create, whose stager
        /// refuses an Access Permission without its <c>sprk_accessinheritance</c> record (task 189), so a value to write with no
        /// record (an environment without the record column: the value is only raised) is NOT decided (<see cref="AccessUndecided"/>):
        /// it must never be dropped into a wider document. False (this helper's own <see cref="CreateAsync"/>, the task 158 paths):
        /// the generic create writes the value without a record, as before.
        /// </param>
        internal async Task<AccessDecision> DecideAccessOnlyAsync(
            Entity staged, Guid communicationId, CancellationToken ct, bool valueNeedsItsRecord = false)
        {
            ArgumentNullException.ThrowIfNull(staged);
            try
            {
                var probed = await _probeColumns(DocumentTable, ct).ConfigureAwait(false);
                if (!probed.Contains(InheritedAccessPermission.Column))
                    return new AccessDecision(true, null, null, null);

                var own = staged.GetAttributeValue<OptionSetValue>(InheritedAccessPermission.Column)?.Value;
                var fields = staged.Attributes.ToDictionary(a => a.Key, a => a.Value, StringComparer.OrdinalIgnoreCase);
                var decided = await _decideAccess(DocumentTable, fields!, own, ct).ConfigureAwait(false);
                if (decided.Target is null)
                    return new AccessDecision(false, null, null, AccessUndecided);

                if (valueNeedsItsRecord && decided.Write is not null && string.IsNullOrWhiteSpace(decided.Record))
                {
                    _logger.LogWarning(
                        "Email-document create: the Access Permission of a document of communication {CommunicationId} was decided "
                        + "without its own-narrowing record, which the create cannot write; it is not decided.", communicationId);
                    return new AccessDecision(false, null, null, AccessUndecided);
                }

                return new AccessDecision(true, decided.Write, decided.Record, null);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _logger.LogWarning(ex,
                    "Email-document create: the Access Permission of a document of communication {CommunicationId} could not be "
                    + "decided.", communicationId);
                return new AccessDecision(false, null, null, AccessUnreadable);
            }
        }

        /// <summary>
        /// Round 5b item 6: a document created filed under a SECURE C is shared at once with the people who reach C's secure record
        /// through a share — uac-r2's per-child mirror (<see cref="SecureChildShareSynchronizer.SyncChildAsync(string, Guid, CancellationToken)"/>),
        /// the call <c>RecordCreationService</c> makes after a secure create and every re-file makes after its move (a row the
        /// Secure team does not own answers NotApplicable and nothing is written). Never throws and never fails the create: a
        /// failure is logged with the ids only, and the two-minute reconcile completes it.
        /// </summary>
        private async Task MirrorSecureShareesAsync(Guid documentId, Guid communicationId)
        {
            if (_shares is null)
            {
                // Round 5c item 6b: never silent. A host that composes no synchronizer leaves the document to the reconcile.
                _logger.LogWarning(
                    "Email-document create: document {DocumentId} of communication {CommunicationId} was created filed, but no "
                    + "secure sharee mirror is composed here; the two-minute reconcile completes it.", documentId, communicationId);
                return;
            }

            try
            {
                var result = await _shares.SyncChildAsync(DocumentTable, documentId, CancellationToken.None, OwnerLookups).ConfigureAwait(false);
                if (result.Status is SecureChildShareSyncStatus.Failed or SecureChildShareSyncStatus.Incomplete)
                {
                    _logger.LogWarning(
                        "Email-document create: document {DocumentId} of communication {CommunicationId} was created filed, but its "
                        + "secure record's sharees were not mirrored onto it ({Status}); the two-minute reconcile completes it.",
                        documentId, communicationId, result.Status);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    "Email-document create: document {DocumentId} of communication {CommunicationId} was created filed, but the "
                    + "mirror of its secure record's sharees stopped ({ExceptionType}); the two-minute reconcile completes it.",
                    documentId, communicationId, ex.GetType().Name);
            }
        }

        /// <summary>
        /// Task 158 round 5 (item 2): the plan was decided on C as read just before the create (<paramref name="planned"/>). A re-file
        /// of C that landed meanwhile, whose own pass listed C's documents before this one existed, would leave the new document on
        /// C's earlier filing for good. So C is read again right after the create; when its binding (<see cref="BindingOf"/>: pair,
        /// status, filing) differs from the plan's, C's marker is set through THE marker set (<c>SetMarkerAsync</c>: conditional on
        /// C's row version, with its F-4 merge and K-1 rule) as a pending re-file — <c>prior</c> the plan's filing, <c>pending</c>
        /// this document — so the next retry moves it under the normal rule (its owner re-decided through the resolver on the way).
        /// A marker C already holds is merged by that same rule: its prior and the plan's filing unioned, its pending documents and
        /// this one unioned (an overflow marker stays overflow), its <c>since</c> and its "unfiled at create" entries kept. Only a
        /// document created FILED comes here (a copy left as built, an unfiled or a not-confirmed document never does). A marker
        /// this helper cannot read is never overwritten. Round 6 (item 1): when C is no longer a confirmed email, the document is
        /// un-filed instead (<see cref="UnfileAfterUnconfirmAsync"/>), never marked; <see langword="true"/> then when it is off C's
        /// earlier filing. Never throws. <see langword="true"/> when the document was marked pending
        /// (C's marker now holds it: round 5d item 5, its sharee sync is then left to the retry's move; round 5e item 3: only a valid,
        /// non-overflow marker that names the document holds it).
        /// </summary>
        private async Task<bool> MarkIfReFiledMeanwhileAsync(Guid communicationId, Guid documentId, Entity planned)
        {
            try
            {
                var now = await _appOnly
                    .RetrieveAsync(CommunicationTable, communicationId, CreateEntryColumns, CancellationToken.None)
                    .ConfigureAwait(false);
                if (now is null || string.Equals(BindingOf(now), BindingOf(planned), StringComparison.Ordinal))
                    return false;

                // Round 6 (item 1, uac-r2): C is no longer a confirmed email (an Undo landed between the plan and the create, and
                // its own pass listed C's documents before this one existed). Undo's own rule is applied to the document the helper
                // just filed: un-filed in the one per-document write, no pending entry (a parked C is never retried, so a pending
                // entry would leave it on the earlier filing for good).
                if (IsParked(now))
                    return await UnfileAfterUnconfirmAsync(communicationId, documentId, planned).ConfigureAwait(false);

                var held = EmailDocumentFilingPendingMarker.Parse(now.GetAttributeValue<string>(PendingMarkerColumn));
                if (held.State == EmailDocumentFilingPendingMarker.MarkerState.Invalid)
                {
                    _logger.LogCritical(
                        "Email-document create: communication {CommunicationId} was re-filed while document {DocumentId} was created "
                        + "on its earlier filing, and it carries a retry marker this mirror cannot read; the marker is not "
                        + "overwritten and the document is not marked.", communicationId, documentId);
                    return false;
                }

                var valid = held.State == EmailDocumentFilingPendingMarker.MarkerState.Valid;
                var filingNow = EmailDocumentFilingMap.FilingOf(now, RegardingFieldMap.All);
                var pass = new PassState
                {
                    MarkerRead = true,
                    Marker = held,
                    Version = VersionOf(now),
                    Prior = PriorFiling.Of(
                        false, EmailDocumentFilingMap.FilingOf(planned, RegardingFieldMap.All), PriorOfMarker(held)),
                    Pending = valid && held.Overflow ? null : held.Pending.Append(documentId).Distinct().ToArray(),
                    TargetedFiling = filingNow,
                    FilingOfThisWrite = filingNow,
                };
                await SetMarkerAsync(_appOnly, _logger, communicationId, pass).ConfigureAwait(false);

                // Round 5e item 3: marked only when C's marker now NAMES the document (valid, not overflow): the retry moves a
                // named pending document, while an overflow marker names none, so the no-person retry moves nothing and the
                // document's sharee sync must run now rather than wait for the reconcile.
                var marked = pass.MarkerWritten
                    && pass.MarkerLeft is { State: EmailDocumentFilingPendingMarker.MarkerState.Valid, Overflow: false } left
                    && left.Pending.Contains(documentId);

                // Round 5e: the log says what happened (ids only), after the marker set, not before it.
                if (marked)
                {
                    _logger.LogWarning(
                        "Email-document create: communication {CommunicationId} was re-filed while document {DocumentId} was created "
                        + "on its earlier filing; the document is marked for the alignment pass.", communicationId, documentId);
                }
                else if (pass.MarkerWritten)
                {
                    _logger.LogWarning(
                        "Email-document create: communication {CommunicationId} was re-filed while document {DocumentId} was created "
                        + "on its earlier filing; its retry marker is overflow and names no document, so the document is not marked: "
                        + "it stays on the earlier filing (the scheduled retry moves nothing on an overflow marker; a person's re-file "
                        + "of the communication moves it), and its sharees are synced now.", communicationId, documentId);
                }
                else
                {
                    _logger.LogWarning(
                        "Email-document create: communication {CommunicationId} was re-filed while document {DocumentId} was created "
                        + "on its earlier filing, and the document could not be marked (the marker log says why): it stays on the "
                        + "earlier filing, and its sharees are synced now.", communicationId, documentId);
                }

                return marked;
            }
            catch (Exception ex)
            {
                _logger.LogCritical(ex,
                    "Email-document create: whether communication {CommunicationId} was re-filed while document {DocumentId} was "
                    + "created could not be settled; the document may be left on its earlier filing.", communicationId, documentId);
                return false;
            }
        }

        /// <summary>Round 6 (item 1): <see cref="UnfileCreatedAfterUnconfirmAsync"/> through the mirror this helper holds; with none
        /// composed, an Error with the ids (the document stays on C's earlier filing). <see langword="true"/>: the document is off
        /// that filing.</summary>
        private async Task<bool> UnfileAfterUnconfirmAsync(Guid communicationId, Guid documentId, Entity planned)
        {
            if (_mirror is null)
            {
                _logger.LogError(
                    "Email-document create: communication {CommunicationId} was un-confirmed while document {DocumentId} was "
                    + "created on its filing, and no mirror is composed here to un-file it; it stays on the communication's earlier "
                    + "filing.", communicationId, documentId);
                return false;
            }

            return await _mirror.UnfileCreatedAfterUnconfirmAsync(
                communicationId, documentId, EmailDocumentFilingMap.FilingOf(planned, RegardingFieldMap.All)).ConfigureAwait(false);
        }

        /// <summary>A filed plan onto the create row: the owner (a team, or the caller's when the answer is unchanged), then the
        /// columns.</summary>
        private static void Apply(Entity document, Plan plan)
        {
            plan.Owner!.ApplyTo(document);
            foreach (var (column, value) in plan.Columns)
                document[column] = value;
        }

        /// <summary>
        /// Q1 limit 2: what an "unfiled at create" entry is bound to — C's pair id, its association status and its filing (every
        /// regarding lookup, as a record set), hashed (SHA-256, the first 16 hex characters). A retry finds the entry void once
        /// any of them differs.
        /// </summary>
        internal static string BindingOf(Entity communication)
        {
            ArgumentNullException.ThrowIfNull(communication);
            var pair = Guid.TryParse(communication.GetAttributeValue<string>(RegardingRecordIdColumn)?.Trim(), out var id)
                ? id.ToString("D")
                : string.Empty;
            var status = communication.GetAttributeValue<OptionSetValue>(AssociationStatusColumn)?.Value.ToString(
                System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
            var filing = EmailDocumentFilingMap.FilingOf(communication, RegardingFieldMap.All)
                .Select(r => PriorFiling.KeyOf(r.LogicalName, r.Id))
                .Distinct()
                .Select(k => $"{k.Table}:{k.Id:D}")
                .Order(StringComparer.Ordinal);
            var text = $"{pair}|{status}|{string.Join(",", filing)}";
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16].ToLowerInvariant();
        }

        /// <summary>How <see cref="AddCreateEntryAsync"/> ended.</summary>
        internal enum CreateEntryOutcome
        {
            /// <summary>The entry is in C's marker.</summary>
            Marked,

            /// <summary>C as the entry write read it is not Resolved: no entry.</summary>
            CommunicationNotResolved,

            /// <summary>C as the entry write read it is no email (round 5e item 4): no entry.</summary>
            CommunicationNotEmail,

            /// <summary>C as the entry write read it is a Resolved email with no regarding pair (round 5e item 4): no entry.</summary>
            CommunicationHasNoPair,

            /// <summary>The document is filed to a record already (a person filed it): no entry, it is left alone.</summary>
            DocumentAlreadyFiled,

            /// <summary>The document is no email document of C (the classifier's LinkedOnly, or an invoice submission): no entry.</summary>
            DocumentNotAFollower,

            /// <summary>The entry could not be written (a read or write fault, an unreadable marker, no row version, no room): logged.</summary>
            NotMarked,
        }

        /// <summary>The reason an entry was not written, for the log; <see langword="null"/> for a written or a failed one.</summary>
        private static string? ReasonOf(CreateEntryOutcome outcome) => outcome switch
        {
            CreateEntryOutcome.CommunicationNotResolved => "C not resolved",
            CreateEntryOutcome.CommunicationNotEmail => "C is not an email",
            CreateEntryOutcome.CommunicationHasNoPair => "C has no regarding pair",
            CreateEntryOutcome.DocumentAlreadyFiled => "document already filed",
            CreateEntryOutcome.DocumentNotAFollower => "document not an email document of C",
            _ => null,
        };

        /// <summary>
        /// Q1 limit 1: the ONE writer of an "unfiled at create" entry — C's marker, conditional on C's row version (the mirror's
        /// marker write), keeping what it holds (since, prior, pending, other entries) and adding this document's entry. Round 5d
        /// (items 1 and 2, uac-r2): the entry is written only when C, as read HERE, is a Resolved email with a pair, and the
        /// document, as read here, is still filed to nothing and a classifier follower of C; it is bound to C's binding as read
        /// here (<see cref="BindingOf"/>), so a re-file of C between the plan and this write binds it to C's new filing, and an
        /// un-confirm writes none. A marker this mirror cannot read is never overwritten. Never throws: a failure is CRITICAL
        /// (nothing else would name the document) — for <paramref name="raceCheck"/> (the not-confirmed create's one look after the
        /// create, item 1) a fault before the entry was found due is a Warning, as that create owes no entry otherwise.
        /// Internal since task 155a: the linkers (<c>CrossPathLink</c>, the sweep job) put an UNFILED archive of a Resolved C in the
        /// retry's hands through this one writer, never a second one.
        /// </summary>
        internal async Task<CreateEntryOutcome> AddCreateEntryAsync(Guid communicationId, Guid documentId, bool raceCheck)
        {
            Entity? document = null;
            var due = false;
            for (var attempt = 1; attempt <= MaxMarkerSetAttempts; attempt++)
            {
                try
                {
                    var row = await _appOnly
                        .RetrieveAsync(CommunicationTable, communicationId, CreateEntryColumns, CancellationToken.None)
                        .ConfigureAwait(false);
                    if (row is null)
                    {
                        _logger.Log(raceCheck && !due ? LogLevel.Warning : LogLevel.Critical,
                            "Email-document create: communication {CommunicationId} was not found, so document {DocumentId}, created "
                            + "unfiled, is not marked.", communicationId, documentId);
                        return CreateEntryOutcome.NotMarked;
                    }

                    // Round 5e item 4: each way C is not a Resolved email with a pair has its own reason.
                    if (!IsEmail(row))
                        return CreateEntryOutcome.CommunicationNotEmail;
                    if (!IsConfirmed(row))
                        return CreateEntryOutcome.CommunicationNotResolved;
                    if (!Guid.TryParse(row.GetAttributeValue<string>(RegardingRecordIdColumn)?.Trim(), out var pair) || pair == Guid.Empty)
                        return CreateEntryOutcome.CommunicationHasNoPair;

                    // The document as it is now, read once (Q1 limit 4 at its birth: a person may have filed it since the create).
                    if (document is null)
                    {
                        document = await _appOnly
                            .RetrieveAsync(DocumentTable, documentId, DocumentColumns, CancellationToken.None)
                            .ConfigureAwait(false);
                        if (document is null)
                        {
                            _logger.Log(raceCheck ? LogLevel.Warning : LogLevel.Critical,
                                "Email-document create: document {DocumentId} of communication {CommunicationId} was not found after "
                                + "its create, so it is not marked.", documentId, communicationId);
                            return CreateEntryOutcome.NotMarked;
                        }

                        if (FiledRecordsOf(document).Count > 0)
                            return CreateEntryOutcome.DocumentAlreadyFiled;
                        if (IsSubmissionDocument(document)
                            || EmailDocumentClassifier.Classify([document], communicationId)[document.Id] == EmailDocumentClass.LinkedOnly)
                        {
                            return CreateEntryOutcome.DocumentNotAFollower;
                        }

                        due = true;
                    }

                    var held = EmailDocumentFilingPendingMarker.Parse(row.GetAttributeValue<string>(PendingMarkerColumn));
                    if (held.State == EmailDocumentFilingPendingMarker.MarkerState.Invalid)
                    {
                        _logger.LogCritical(
                            "Email-document create: communication {CommunicationId} carries a retry marker this mirror cannot read; it "
                            + "is not overwritten, and document {DocumentId}, created unfiled, is not marked.", communicationId, documentId);
                        return CreateEntryOutcome.NotMarked;
                    }

                    if (VersionOf(row) is not { } version)
                    {
                        _logger.LogCritical(
                            "Email-document create: communication {CommunicationId} carries no row version, so document {DocumentId}, "
                            + "created unfiled, is not marked.", communicationId, documentId);
                        return CreateEntryOutcome.NotMarked;
                    }

                    var valid = held.State == EmailDocumentFilingPendingMarker.MarkerState.Valid;
                    var created = new Dictionary<Guid, string>(valid ? held.Created : EmailDocumentFilingPendingMarker.EmptyCreated)
                    {
                        [documentId] = BindingOf(row),
                    };
                    var result = EmailDocumentFilingPendingMarker.Serialize(
                        valid ? held.Since : DateTime.UtcNow,
                        valid ? held.Prior : [],
                        valid && held.Overflow ? null : valid ? held.Pending : [],
                        created);
                    if (result.Outcome != EmailDocumentFilingPendingMarker.SerializeOutcome.Written)
                    {
                        // Known limit (the marker's length bound): the entry is lost and the document is left for the backfill.
                        // The Critical names C and the count only (the create's Error names the document).
                        _logger.LogCritical(
                            "Email-document create: the retry marker of communication {CommunicationId} cannot hold another "
                            + "unfiled-at-create entry; {LostEntries} entry was lost and the marker is left as it is.",
                            communicationId, 1);
                        return CreateEntryOutcome.NotMarked;
                    }

                    await WriteMarkerAtVersionAsync(_appOnly, communicationId, version, result.Value).ConfigureAwait(false);
                    return CreateEntryOutcome.Marked;
                }
                catch (System.Data.DBConcurrencyException) when (attempt < MaxMarkerSetAttempts)
                {
                    // C changed since it was read: read it again, decide again on what it holds now, and add the entry to it.
                }
                catch (Exception ex)
                {
                    _logger.Log(raceCheck && !due ? LogLevel.Warning : LogLevel.Critical, ex,
                        "Email-document create: document {DocumentId}, created unfiled, could not be marked on communication "
                        + "{CommunicationId}.", documentId, communicationId);
                    return CreateEntryOutcome.NotMarked;
                }
            }

            return CreateEntryOutcome.NotMarked; // unreachable: the last attempt's conflict is caught by the general catch
        }

        /// <summary>What <see cref="AddCreateEntryAsync"/> reads: the marker, the row version, the columns of the binding and the
        /// communication's type.</summary>
        private static readonly string[] CreateEntryColumns = RegardingFieldMap.AllRegardingFields
            .Append(RegardingRecordIdColumn).Append(AssociationStatusColumn).Append(PendingMarkerColumn).Append(VersionNumberColumn)
            .Append(CommunicationTypeColumn).ToArray();
    }

    /// <summary>One conditional write of C's marker (<see langword="null"/>: clear) at <paramref name="version"/>: THE marker write
    /// (the mirror's passes and the create helper).</summary>
    private static Task WriteMarkerAtVersionAsync(IGenericEntityService appOnly, Guid communicationId, string version, string? value) =>
        appOnly.UpdateIfRowVersionMatchesAsync(
            CommunicationTable, communicationId, version,
            new Dictionary<string, object> { [PendingMarkerColumn] = value is null ? DBNull.Value : value },
            CancellationToken.None);
}
