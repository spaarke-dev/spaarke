using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Models.Office;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Signals;

namespace Sprk.Bff.Api.Services.Office;

/// <summary>What <see cref="ReconciledEmailFiling.FileIfUnfiledAsync"/> did with the reconciled communication.</summary>
public enum ReconciledFilingResult
{
    /// <summary>Nothing to decide: the save created its own communication, named no record, or named one the engine does not file to.</summary>
    NotApplicable,

    /// <summary>The communication was filed to the save's record.</summary>
    Filed,

    /// <summary>The communication was already filed and was left as it was. Task 140: on the confirm path, only when the save's
    /// record is not on it (filed to other records only) or it is already Resolved; a row the save's record IS on that cannot
    /// be confirmed is <see cref="NotConfirmable"/>.</summary>
    AlreadyFiled,

    /// <summary>The caller may not change the communication; it was left unfiled.</summary>
    NotPermitted,

    /// <summary>The filing could not be completed (a read, the owner decision or the write failed); left as it was.</summary>
    Failed,

    /// <summary>Task 140: the communication was already filed to the save's record ALONE (its only regarding, the ADR-024
    /// pair naming it), not yet confirmed; the save confirmed it (<c>sprk_associationstatus</c> = Resolved).</summary>
    Confirmed,

    /// <summary>Task 140: as <see cref="Confirmed"/>, but the caller may not change the communication; it was left as it was
    /// (filed, unconfirmed).</summary>
    ConfirmNotPermitted,

    /// <summary>Task 140: as <see cref="Confirmed"/>, but the confirmation could not be completed (the check, a read or the
    /// write failed); left as it was (filed, unconfirmed).</summary>
    ConfirmFailed,

    /// <summary>Task 140 (review pass 2): the save's record IS on the communication (a typed regarding lookup or the ADR-024
    /// pair holds it) and the row is not Resolved, but the save may not confirm it — another record is filed beside it, it is
    /// Ambiguous, or the pair or its type does not stand for the save's record alone. Left as it was (filed, unconfirmed): the
    /// user is told it still needs confirming in Spaarke.</summary>
    NotConfirmable,
}

/// <summary>
/// spaarkeai-word-add-in-r1 task 121, owner decision 2026-10-09 ("file it if unfiled"): an Office email save (task pane
/// or Quick Save) that reconciles to a <c>sprk_communication</c> that ALREADY existed — the same email, captured from a
/// mailbox or saved by someone else, found by its RFC Message-ID — files that communication to the record the user picked,
/// when it is filed to nothing. A communication that is already filed is never moved, and an unfiled save files nothing.
/// </summary>
/// <remarks>
/// <para><b>One writer per invariant.</b> The filing is the association engine's own write for an EXISTING communication
/// (<see cref="IncomingAssociationResolver.ApplyToExistingRecordAsync"/> — what <c>ResolveAsync</c> writes after evaluating):
/// the regarding lookup, the ADR-024 resolver fields, the FR-26 core-ancestor stamps, the inherited Access Permission, and
/// the owner re-derived by <see cref="Dataverse.IRecordOwnershipResolver.ReparentAsync"/> (the named Secure team under a
/// secure record). It applies the decision the capture already evaluated for THIS save, with the save's record as the
/// caller-supplied regarding (rung 0) — narrowed by the resolver to that one record, so nothing else the engine proposed is
/// written by the caller's act, and the provenance marks every dropped candidate not written. Then the core-ancestor re-stamp
/// of what is filed under the communication (<see cref="CoreAncestorRestamper.AfterWriteAsync"/>, ontology task 144 — the
/// same call the communication filing route and the AI update tool make), then <see cref="SecureChildReconciler.AfterRefileAsync"/>, the one step after every re-file (the row's share
/// mirror and task 148's pass over what is filed under it). Nothing here writes a regarding column by hand.</para>
/// <para><b>Authorization: the communication re-file rule.</b> <c>PATCH /api/communications/{id}/filing</c> requires Write on
/// the communication as the caller (<c>CommunicationRecordAuthorizationFilter</c>, <c>Refile</c>) and AppendTo on the record
/// it is filed under. The save route's <c>EntityAccessFilter</c> has already required AppendTo on the save's record
/// (<c>entity.associate_document</c>); Write on the communication is asked here, through the same
/// <see cref="CallerRecordAccessProbe"/>, with the caller's own token. The F3 rule (a move OUT of a secure record) CAN arise
/// although only an unfiled communication is filed: an unfiled email may still sit in a secure record's thread (an unlink
/// leaves it there, #2165), and the filing moves it out of that thread (#2143 round 7b asks F3 at the filing). So the filing
/// and the thread move after it act for the caller (<see cref="SecureRemovalCaller.ForBearerToken"/>, #2143 round 8 F1-B):
/// a Full Access holder on that record is permitted; anyone else is refused, and the communication is left unfiled.</para>
/// <para><b>Never fails the save.</b> A refusal or a failure leaves the communication as it was and is logged; the document
/// still saves and links. The outcome is returned in <see cref="SaveResponse.EmailFiling"/> (task 131), so the client can tell
/// the user the email was not filed.</para>
/// <para><b>Concurrency.</b> The filing is read again immediately before the write; a communication filed in between is left
/// alone. The generic Dataverse seam has no conditional update, so a filing that lands in the milliseconds between that
/// re-read and the write is not detected (the engine's write is additive, so it would add the save's record beside it).
/// Likewise a reviewer's Undo that lands between the re-read and the status write can leave an unfiled row Resolved (out of
/// Needs Review). Two more windows of the same kind are accepted known limits (task 140 review pass 2): on the confirm path, a
/// second regarding written between the re-read and the status write leaves the row Resolved with BOTH records, and later
/// replies in the thread then AUTO-FILE to both records (<c>ThreadContinuityRung</c> inherits every regarding of a Resolved
/// row at confidence 1.0), not merely surface for review; it needs a deliberate second filing within the same few
/// milliseconds. On the unfiled path, a filing that lands between the re-read and the engine's additive write now also ends
/// Resolved (the save's filing writes Resolved, <see cref="ConfirmedByTheSave"/>), with the save's record beside it. Each
/// needs an If-Match (row-version) update, which the generic Dataverse seam lacks.</para>
/// <para><b>The user's pick confirms (task 140, owner 2026-11-25, ISS-043 #3194).</b> Picking the record in the save is a
/// human confirmation, as a send is (<c>CommunicationService.MarkFiledBySender</c>) and as the review panel's Confirm is
/// (<c>advanceAssociationStatus</c>): both write <c>sprk_associationstatus</c> = Resolved and nothing else.</para>
/// <para><b>Only the one record the user picked is confirmed.</b> A reply to a Resolved communication inherits EVERY regarding
/// it holds at confidence 1.0 (<c>ThreadContinuityRung</c>), so confirming a row filed to the save's record AND another one
/// would auto-file every later reply to both, widening who can read those replies on the strength of a pick of one. So a
/// confirm requires the save's record to be the row's ONLY regarding, on both paths below.</para>
/// <list type="bullet">
/// <item><b>Already filed, to the save's record.</b> Confirmed only when the typed regarding lookups hold exactly the save's
/// record, in the lookup the capture's own rung-0 write uses for its type; the ADR-024 pair (<c>sprk_regardingrecordid</c>)
/// names it; the pair's type (<c>sprk_regardingrecordtype</c>, a <c>sprk_recordtype_ref</c> row) is written
/// (<see cref="RequirePairType"/>) and stands for that same table; and the status is neither Resolved nor Ambiguous. The save
/// then asks the caller's Write on that communication (the same <see cref="CallerRecordAccessProbe"/> check as the filing,
/// ADR-008 A1), reads the row again and applies the same conditions, and writes the status alone. A refusal or a fault leaves
/// the row as it was and never fails the save. Anything else filed is neither moved nor confirmed (logged with the reason):
/// <see cref="ReconciledFilingResult.NotConfirmable"/> when the save's record is on it (the user is told it still needs
/// confirming), <see cref="ReconciledFilingResult.AlreadyFiled"/> when it is not.</item>
/// <item><b>Unfiled, filed by this save.</b> The capture's decision carries the save's record as rung 0 (caller-supplied,
/// confidence 1.0), which the ladder makes Resolved whenever auto-file is on. With auto-file off it is Suggested; the save's
/// filing writes it Resolved when the decision names no other regarding record (<see cref="ConfirmedByTheSave"/>). An
/// Ambiguous decision (a conflict on another field) is written as it is: that conflict is still the reviewer's.</item>
/// </list>
/// </remarks>
public sealed class ReconciledEmailFiling
{
    internal const string CommunicationEntity = "sprk_communication";
    internal const string CommunicationEntitySet = "sprk_communications";
    private const string PairColumn = "sprk_regardingrecordid";
    private const string OwningTeamColumn = "owningteam";
    private const string StatusColumn = "sprk_associationstatus";
    private const string PairTypeColumn = CoreAncestorResolver.RegardingRecordTypeColumn;
    private const string RecordTypeRefEntity = "sprk_recordtype_ref";
    private const string RecordTypeLogicalNameColumn = "sprk_recordlogicalname";

    /// <summary>
    /// Task 140 review pass 2 (authorization reviewer, option b): a row whose ADR-024 pair type (<c>sprk_regardingrecordtype</c>)
    /// is NOT written is never confirmed by a save — the pair's record id alone does not say which table it stands for, so it
    /// is <see cref="ReconciledFilingResult.NotConfirmable"/>. The one switch for that decision: <see langword="false"/> would
    /// let the typed lookup's column stand for the type instead.
    /// </summary>
    internal const bool RequirePairType = true;

    /// <summary>Every column that says what a communication is filed under: the regarding family and the ADR-024 pair.</summary>
    internal static readonly string[] FilingColumns = RegardingFieldMap.AllRegardingFields.Append(PairColumn).ToArray();

    private readonly IncomingAssociationResolver _associationResolver;
    private readonly IGenericEntityService _dataverse;
    private readonly CallerRecordAccessProbe _accessProbe;
    private readonly SecureChildReconciler _children;
    private readonly CoreAncestorRestamper _restamper;
    private readonly ILogger<ReconciledEmailFiling> _logger;
    private readonly SignalEvaluationTrigger? _signalTrigger;
    private readonly EmailDocumentFilingMirror? _mirror;

    /// <param name="signalTrigger">Ontology D-48 (#1659): queues the matter's Signal re-evaluation once a classified communication
    /// is filed to it. Registered in production; null only where a test builds the filing without it.</param>
    /// <param name="mirror">Spaarkeai-word-add-in-r1 task 158: the email-document mirror the confirm runs around its status write
    /// (Scoped, as this class is). Registered in production; null only where a test builds the filing without it.</param>
    public ReconciledEmailFiling(
        IncomingAssociationResolver associationResolver,
        IGenericEntityService dataverse,
        CallerRecordAccessProbe accessProbe,
        SecureChildReconciler children,
        CoreAncestorRestamper restamper,
        ILogger<ReconciledEmailFiling> logger,
        SignalEvaluationTrigger? signalTrigger = null,
        EmailDocumentFilingMirror? mirror = null)
    {
        _mirror = mirror;
        _associationResolver = associationResolver ?? throw new ArgumentNullException(nameof(associationResolver));
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        _accessProbe = accessProbe ?? throw new ArgumentNullException(nameof(accessProbe));
        _children = children ?? throw new ArgumentNullException(nameof(children));
        _restamper = restamper ?? throw new ArgumentNullException(nameof(restamper));
        _logger = logger;
        _signalTrigger = signalTrigger;
    }

    /// <summary>
    /// Files the communication <paramref name="capture"/> reconciled to under the save's record, when it is filed to
    /// nothing and the caller may change it; confirms it when it is already filed to the save's record alone and not yet
    /// Resolved (task 140). Never throws (other than cancellation).
    /// </summary>
    public async Task<ReconciledFilingResult> FileIfUnfiledAsync(
        SaveRequest request, EmailCaptureOutcome? capture, string? callerBearerToken, CancellationToken ct)
    {
        if (capture is not { ReconciledToExisting: true } || request.TargetEntity is not { } target)
            return ReconciledFilingResult.NotApplicable;

        // Only the save's own record — the caller-supplied regarding — never another target the engine proposed. The
        // resolver narrows the decision (writes and provenance together) when it applies it; this is the early answer.
        if (IncomingAssociationResolver.NarrowToRecord(capture.Decision, target.EntityId) is not { } narrowed)
            return ReconciledFilingResult.NotApplicable;

        var communicationId = capture.CommunicationId;
        try
        {
            var before = await ReadFilingAsync(communicationId, ct).ConfigureAwait(false);
            if (before.Filed)
            {
                // Never moved (task 121). Task 140: confirmed when it is filed to the save's own record alone and not yet
                // Resolved. The record as the capture's rung 0 writes it: its typed lookup column and its table.
                return await ConfirmIfFiledToTheSavesRecordAsync(
                    before, communicationId, narrowed, target, callerBearerToken, ct).ConfigureAwait(false);
            }

            var rights = await _accessProbe
                .GetCallerRightsAsync(callerBearerToken, CommunicationEntitySet, communicationId, ct)
                .ConfigureAwait(false);
            if ((rights & AccessRights.Write) != AccessRights.Write)
            {
                _logger.LogInformation(
                    "Office save reconciled to unfiled communication {CommunicationId}; the caller may not change it, so it " +
                    "was left unfiled (task 121).", communicationId);
                return ReconciledFilingResult.NotPermitted;
            }

            if ((await ReadFilingAsync(communicationId, ct).ConfigureAwait(false)).Filed)
                return ReconciledFilingResult.AlreadyFiled; // filed by someone else since the first read — never moved

            // #2143 round 8 (F1-B): the person who saved — the reparent asks F3 for them, and the thread move after it acts for them.
            var caller = SecureRemovalCaller.ForBearerToken(_accessProbe, callerBearerToken);
            await _associationResolver
                .ApplyToExistingRecordAsync(
                    communicationId, ConfirmedByTheSave(capture.Decision, target.EntityId), target.EntityId, caller, ct)
                .ConfigureAwait(false);

            // Ontology task 144: the rows filed under the communication (to-dos, events, Signals, Decision Records) copy its
            // root, so they are re-stamped NOW, in the same operation — the filing route and the AI update tool do the same.
            // A stamp left stale since the communication was unfiled outside the BFF is corrected here rather than at the
            // 5-minute job. Before the step below, which reads those stamps as ownership parents. The restamper never throws
            // by contract (no caller token is passed); a fault here is still caught locally, because the filing has landed and
            // the ownership step and the Signal trigger below must run whatever happens to the re-stamp.
            try
            {
                var restamp = await _restamper
                    .AfterWriteAsync(CommunicationEntity, communicationId, FilingColumns, CancellationToken.None)
                    .ConfigureAwait(false);
                if (!restamp.Complete)
                {
                    _logger.LogWarning(
                        "Office save filed communication {CommunicationId}, but the core-ancestor re-stamp of what is filed under " +
                        "it did not finish (failures={Failures} truncated={Truncated}); the reconciliation job repairs it within one " +
                        "cycle, except Signals and Decision Records while they are report-only there (ontology task 144).",
                        communicationId, restamp.Failures.Count, restamp.Truncated);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    ex,
                    "Office save filed communication {CommunicationId}, but the core-ancestor re-stamp of what is filed under it " +
                    "faulted; the filing stands, and the reconciliation job re-stamps them within one cycle, except Signals and " +
                    "Decision Records while they are report-only there (ontology task 144).",
                    communicationId);
            }

            // The one step after every re-file. Never throws; the filing above stands.
            await _children.AfterRefileAsync(
                CommunicationEntity, communicationId,
                () => before.OwningTeam is { } team
                    ? _children.IsSecureOwnerTeamAsync(team, CancellationToken.None)
                    : Task.FromResult(false),
                RefileThreadStep.Reconcile, caller, CancellationToken.None).ConfigureAwait(false);

            _logger.LogInformation(
                "Office save filed the unfiled communication {CommunicationId} it reconciled to under {EntityType} {EntityId} " +
                "(task 121).", communicationId, target.EntityType, target.EntityId);

            // Ontology D-48 / #1659 (additive): a communication classified first and filed to a matter now is evaluated for
            // that matter's Signals at once, not at the nightly pass. Never throws; the filing above stands either way.
            await FiledCommunicationSignalTrigger
                .EnqueueIfClassifiedOnMatterAsync(_dataverse, _signalTrigger, communicationId, _logger)
                .ConfigureAwait(false);

            // Task 167: this save's evaluation left the AI labels out, and no job follows a filing here. Always asked: the filing's
            // write kept the labels it read, but labels the first save's job stored after that read were overwritten. Does nothing
            // when they are there; never throws, and the filing above stands.
            if (request.Email is { } email)
            {
                await _associationResolver
                    .AddDeferredClassificationAsync(communicationId, EmailUploadCaptureService.BuildEnvelope(email), CancellationToken.None)
                    .ConfigureAwait(false);
            }

            return ReconciledFilingResult.Filed;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(
                ex,
                "Office save could not file the communication {CommunicationId} it reconciled to; it was left as it was and " +
                "the save proceeds (task 121).", communicationId);
            return ReconciledFilingResult.Failed;
        }
    }

    /// <summary>
    /// Task 140: the decision the save's filing writes. The save's record is the caller's own pick (rung 0, caller-supplied), so
    /// a Suggested decision — auto-file off — is written Resolved: the user confirmed it by picking it, but only when the
    /// decision names no regarding record other than <paramref name="recordId"/>. "Names" is what the decision would file the
    /// row under: a regarding write (the engine's winner on a field) or a provenance candidate marked written. A candidate that
    /// is not written (a review suggestion) is not filed and is not inherited by a reply, so it does not count. A reply to a
    /// Resolved row inherits every regarding it holds, so the user's pick of one record never confirms another. Only the status
    /// changes; the provenance keeps the engine's own verdict, as the review panel's Confirm leaves it. Resolved and Ambiguous
    /// (a conflict on another field, still the reviewer's) are written as they are.
    /// </summary>
    internal static AssociationDecision ConfirmedByTheSave(AssociationDecision decision, Guid recordId) =>
        decision.Status == AssociationStatusCodes.Suggested && NamesOnly(decision, recordId)
            ? decision with { Status = AssociationStatusCodes.Resolved }
            : decision;

    private static bool NamesOnly(AssociationDecision decision, Guid recordId) =>
        decision.RegardingWrites.Count > 0
        && decision.RegardingWrites.Values.All(target => target.Id == recordId)
        && decision.Provenance.Candidates
            .Where(candidate => candidate.Written)
            .All(candidate => Guid.TryParse(candidate.TargetId, out var id) && id == recordId);

    /// <summary>
    /// Task 140: confirms a communication that is already filed to the save's record ALONE and is not Resolved or Ambiguous
    /// (<see cref="NotConfirmableAsync"/>) — the caller's Write on it first (ADR-008 A1, the filing's own check), then a fresh
    /// read with the same conditions, then the status alone. Anything else filed is untouched:
    /// <see cref="NotConfirmedResult"/>. Never throws (other than cancellation): a refusal or a
    /// fault leaves the row as it was.
    /// </summary>
    /// <param name="narrowed">The capture's decision narrowed to the save's record: its rung-0 write says which typed lookup
    /// and which table the save's record is.</param>
    private async Task<ReconciledFilingResult> ConfirmIfFiledToTheSavesRecordAsync(
        FilingState before, Guid communicationId, AssociationDecision narrowed, SaveEntityReference target,
        string? callerBearerToken, CancellationToken ct)
    {
        if (before.IsResolved)
            return ReconciledFilingResult.AlreadyFiled; // nothing to confirm

        try
        {
            var pairTables = new Dictionary<Guid, string?>();
            if (await NotConfirmableAsync(before, narrowed, target.EntityId, pairTables, ct).ConfigureAwait(false) is { } reason)
            {
                _logger.LogInformation(
                    "Office save to {EntityType} {EntityId} left communication {CommunicationId} as it was: {Reason} (task 140).",
                    target.EntityType, target.EntityId, communicationId, reason);
                return NotConfirmedResult(before, target.EntityId); // never moved, never confirmed
            }

            var rights = await _accessProbe
                .GetCallerRightsAsync(callerBearerToken, CommunicationEntitySet, communicationId, ct)
                .ConfigureAwait(false);
            if ((rights & AccessRights.Write) != AccessRights.Write)
            {
                _logger.LogInformation(
                    "Office save to the record communication {CommunicationId} is filed to; the caller may not change it, so it " +
                    "was left unconfirmed (task 140).", communicationId);
                return ReconciledFilingResult.ConfirmNotPermitted;
            }

            var now = await ReadFilingAsync(communicationId, ct).ConfigureAwait(false);
            var since = now.IsResolved
                ? "it was confirmed since the first read"
                : await NotConfirmableAsync(now, narrowed, target.EntityId, pairTables, ct).ConfigureAwait(false);
            if (since is not null)
            {
                _logger.LogInformation(
                    "Office save to {EntityType} {EntityId} left communication {CommunicationId} as it was on the re-read: " +
                    "{Reason} (task 140).", target.EntityType, target.EntityId, communicationId, since);
                // Confirmed (Resolved) or changed by someone else since the first read.
                return now.IsResolved ? ReconciledFilingResult.AlreadyFiled : NotConfirmedResult(now, target.EntityId);
            }

            // The review panel's Confirm (advanceAssociationStatus) and a send (MarkFiledBySender): the status, nothing else.
            var statusOnly = new Dictionary<string, object> { [StatusColumn] = new OptionSetValue(AssociationStatusCodes.Resolved) };
            if (_mirror is null)
            {
                await _dataverse.UpdateAsync(CommunicationEntity, communicationId, statusOnly, ct).ConfigureAwait(false);
            }
            else
            {
                // spaarkeai-word-add-in-r1 task 158 (uac-r2 conditions a, c, d): the person's confirm runs the email-document
                // mirror around it, from the re-read this write is based on. The person's Read and AppendTo on every record the
                // documents would be filed to is asked BEFORE the write (the status rides on the request); a "no", or a check that
                // cannot be made, writes nothing and is answered as this path answers a caller who may not confirm.
                var mirrored = await _mirror.AroundPlainWriteAsync(
                    new RecordReparent
                    {
                        EntityLogicalName = CommunicationEntity,
                        RecordId = communicationId,
                        ParentChanges = new Dictionary<string, EntityReference?>(StringComparer.OrdinalIgnoreCase),
                        AssociationStatusSet = AssociationStatusCodes.Resolved,
                        // Task 158 part 3d: the pair this write leaves (status only: none), read from its payload.
                        RegardingPairWritten = RecordReparent.RegardingPairWrittenIn(CommunicationEntity, statusOnly),
                        WhenUnfiled = UnfiledOwnership.KeepCreator,
                        SecureExitCaller = SecureRemovalCaller.ForBearerToken(_accessProbe, callerBearerToken),
                    },
                    now.Row,
                    async token =>
                    {
                        await _dataverse.UpdateAsync(CommunicationEntity, communicationId, statusOnly, token).ConfigureAwait(false);
                        return true;
                    },
                    ct).ConfigureAwait(false);
                if (mirrored.IsRefused)
                {
                    _logger.LogInformation(
                        "Office save to the record communication {CommunicationId} is filed to was not confirmed: its email documents "
                        + "may not be filed by the caller to its records ({Code}); it was left as it was (task 158).",
                        communicationId, mirrored.RefusalCode);
                    return mirrored.MirrorTargetUnavailable
                        ? ReconciledFilingResult.ConfirmNotPermitted
                        : ReconciledFilingResult.ConfirmFailed;
                }

                if (mirrored.DocumentFilingUnfinished)
                {
                    // As the save's filing of an unfiled communication reports it (IncomingAssociationResolver): the confirm stands,
                    // C carries the retry marker. Ids only.
                    _logger.LogCritical(
                        "Office save confirmed communication {CommunicationId}, but its email documents are not all filed with it "
                        + "({ReasonCode}); marked for the alignment pass.",
                        communicationId, EmailDocumentFilingMirror.UnfinishedReasonCode);
                }
            }

            _logger.LogInformation(
                "Office save confirmed communication {CommunicationId}, already filed to {EntityType} {EntityId} alone as a " +
                "suggestion (task 140).", communicationId, target.EntityType, target.EntityId);
            return ReconciledFilingResult.Confirmed;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(
                ex,
                "Office save could not confirm communication {CommunicationId}, filed to the save's record; it was left as it was " +
                "and the save proceeds (task 140).", communicationId);
            return ReconciledFilingResult.ConfirmFailed;
        }
    }

    /// <summary>
    /// Why <paramref name="state"/> may NOT be confirmed by a save to <paramref name="recordId"/>, or <see langword="null"/>
    /// when it may. Confirmable only when it is not Ambiguous; the typed regarding lookups hold exactly that record, in the
    /// column the capture's rung-0 write uses for it and as its table; the ADR-024 pair names it; and the pair's type is
    /// written and is a <c>sprk_recordtype_ref</c> row for that same table (<see cref="RequirePairType"/>; a row that is
    /// missing stands for no table). A type row that cannot be read throws (the caller's fault path: left as it was).
    /// </summary>
    private async Task<string?> NotConfirmableAsync(
        FilingState state, AssociationDecision narrowed, Guid recordId, Dictionary<Guid, string?> pairTables,
        CancellationToken ct)
    {
        if (state.IsAmbiguous)
            return "it is Ambiguous (a conflict that is still the reviewer's)";
        if (state.Primary != recordId)
            return "its primary regarding (the ADR-024 pair) is not the save's record";
        if (!state.FiledRecords.SetEquals([recordId]))
            return "it is filed to another record beside the save's";
        if (narrowed.RegardingWrites.Count != 1)
            return "the save's record is not one typed regarding";

        var (column, pick) = narrowed.RegardingWrites.Single();
        if (!state.Typed.TryGetValue(column, out var held) || held.Id != recordId
            || !string.Equals(held.LogicalName, pick.LogicalName, StringComparison.OrdinalIgnoreCase))
            return "the save's record is not held in its own typed regarding lookup";

        if (state.PairType is not { } typeRef)
        {
            if (RequirePairType)
                return "the ADR-024 pair's record type is not written, so the pair does not say which table it names";
        }
        else
        {
            if (!pairTables.TryGetValue(typeRef, out var table))
            {
                var row = await _dataverse
                    .RetrieveAsync(RecordTypeRefEntity, typeRef, [RecordTypeLogicalNameColumn], ct)
                    .ConfigureAwait(false);
                table = row?.GetAttributeValue<string>(RecordTypeLogicalNameColumn)?.Trim();
                pairTables[typeRef] = table;
            }

            if (!string.Equals(table, pick.LogicalName, StringComparison.OrdinalIgnoreCase))
                return "the ADR-024 pair's record type is not the save's record's table";
        }

        return null;
    }

    /// <summary>
    /// Task 140 review pass 2: what a filed, unconfirmable row reports. The save's record on it — held in a typed regarding
    /// lookup or named by the ADR-024 pair — is <see cref="ReconciledFilingResult.NotConfirmable"/> (the user is told it still
    /// needs confirming); a row filed to other records only is <see cref="ReconciledFilingResult.AlreadyFiled"/>.
    /// </summary>
    private static ReconciledFilingResult NotConfirmedResult(FilingState state, Guid recordId) =>
        state.Primary == recordId || state.FiledRecords.Contains(recordId)
            ? ReconciledFilingResult.NotConfirmable
            : ReconciledFilingResult.AlreadyFiled;

    private async Task<FilingState> ReadFilingAsync(Guid communicationId, CancellationToken ct)
    {
        var row = await _dataverse
            .RetrieveAsync(
                CommunicationEntity, communicationId,
                FilingColumns.Append(OwningTeamColumn).Append(StatusColumn).Append(PairTypeColumn)
                    .Concat(_mirror is null ? [] : EmailDocumentFilingMirror.CurrentColumns)
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToArray(), ct)
            .ConfigureAwait(false);
        if (row is null)
            throw new InvalidOperationException($"Communication {communicationId} could not be read.");

        var filed = FilingColumns.Any(column => row.Attributes.TryGetValue(column, out var value) && value switch
        {
            null => false,
            string text => !string.IsNullOrWhiteSpace(text),
            _ => true,
        });
        var owningTeam = row.GetAttributeValue<EntityReference>(OwningTeamColumn)?.Id;
        var status = row.GetAttributeValue<OptionSetValue>(StatusColumn)?.Value;
        Guid? primary = Guid.TryParse(row.GetAttributeValue<string>(PairColumn), out var pair) ? pair : null;
        Guid? pairType = row.GetAttributeValue<EntityReference>(PairTypeColumn)?.Id is { } type && type != Guid.Empty ? type : null;
        var typed = new Dictionary<string, EntityReference>(StringComparer.OrdinalIgnoreCase);
        foreach (var column in RegardingFieldMap.AllRegardingFields)
        {
            if (row.GetAttributeValue<EntityReference>(column) is { } reference && reference.Id != Guid.Empty)
                typed[column] = reference;
        }

        return new FilingState(filed, owningTeam, status, primary, pairType, typed) { Row = row };
    }

    /// <summary>What the communication is filed under, as read.</summary>
    /// <param name="Filed">Any regarding column or the ADR-024 pair is set.</param>
    /// <param name="Primary">The record the ADR-024 pair (<c>sprk_regardingrecordid</c>) names, when it holds a GUID.</param>
    /// <param name="PairType">The pair's type (<c>sprk_regardingrecordtype</c>, a <c>sprk_recordtype_ref</c> id), when written.</param>
    /// <param name="Typed">The typed regarding lookups that hold a record, by column.</param>
    private sealed record FilingState(
        bool Filed, Guid? OwningTeam, int? Status, Guid? Primary, Guid? PairType, IReadOnlyDictionary<string, EntityReference> Typed)
    {
        /// <summary>Task 158: the row as read — the read a confirm's write is based on, handed to the email-document mirror.</summary>
        public Entity? Row { get; init; }

        public bool IsResolved => Status == AssociationStatusCodes.Resolved;

        public bool IsAmbiguous => Status == AssociationStatusCodes.Ambiguous;

        /// <summary>The records the typed regarding lookups hold.</summary>
        public IReadOnlySet<Guid> FiledRecords { get; } = Typed.Values.Select(reference => reference.Id).ToHashSet();
    }
}
