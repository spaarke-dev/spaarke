using System.Collections.Frozen;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Signals.Actions;
using Sprk.Bff.Api.Services.Workspace;
using Sprk.Bff.Api.Telemetry;

namespace Sprk.Bff.Api.Services.Signals;

/// <summary>The <c>sprk_decisionrecord.sprk_recordclass</c> option-set values (live schema, spaarkedev1 2026-10-10).</summary>
public enum RecordedDecisionClass
{
    Judgement = 100000000,
    Routine = 100000001,
    Dismissal = 100000002,
}

/// <summary>The core record a Decision Record is about: the SAME one its Signal groups under (D-34, D-36).</summary>
/// <param name="EntityLogicalName">One of <see cref="CoreAncestorResolver.CoreRecordEntities"/>.</param>
/// <param name="RecordId">The core record's id (copied to <c>sprk_corerecordid</c>).</param>
/// <param name="RecordTypeRefId">The <c>sprk_recordtype_ref</c> row the Signal's <c>sprk_corerecordtype</c> names (copied).</param>
public sealed record DecisionRecordCore(string EntityLogicalName, Guid RecordId, Guid RecordTypeRefId);

/// <summary>One action the plan OFFERED, taken or skipped. The label comes from the catalog, never from the caller.</summary>
/// <param name="ActionCode">A catalog code that may appear in a plan (<see cref="DecisionActionDefinition.PlanLane"/> set).</param>
/// <param name="Taken">True when the human took it.</param>
/// <param name="Values">The values used (null for a skipped action).</param>
/// <param name="Outcome">What actually happened, from the executor. Required for a taken action.</param>
/// <param name="Written">The rows the action wrote.</param>
public sealed record DecisionRecordStep(
    string ActionCode,
    bool Taken,
    IReadOnlyDictionary<string, object?>? Values,
    string? Outcome,
    IReadOnlyList<DecisionRecordRef>? Written = null);

/// <summary>A Next step the review created, listed in <c>sprk_followons</c>.</summary>
/// <param name="ActionCode">A catalog Next-step code (<see cref="DecisionActionDefinition.IsNextStep"/>).</param>
/// <param name="Entity">The created row's table.</param>
/// <param name="Id">The created row's id.</param>
public sealed record DecisionRecordFollowOn(string ActionCode, string Entity, Guid Id);

/// <summary>
/// ONE review's outcome (D-17), as the commit route (task 043) assembles it after every other write succeeded.
/// </summary>
/// <param name="ReviewId">The client's review id; stored in <c>sprk_steps</c> so a retry can find it.</param>
/// <param name="PolicyVersionId">The immutable policy version the Signal came from.</param>
/// <param name="Core">The Signal's core record; <c>null</c> for a no-core item (D-35, D-39).</param>
/// <param name="ItemSubject">The record the decision is about: the primary Signal's subject (the subject lookup that carries its pair id
/// <c>sprk_regardingrecordid</c>, task 141); required when <paramref name="Core"/> is null, and the core record stands in for it when
/// null. Task 142 (contract C1/C2): the Decision Record is FILED under it (its subject lookup and pair, through the shared regarding
/// builder) and stamped from it (<see cref="CoreAncestorResolver"/>); it and every core it derives are parents uac-r2's
/// <see cref="IRecordOwnershipResolver"/> is asked about, so the record is owned by the team that answer names (D-39 as amended by
/// D-129: owned by teams, never by a person).</param>
/// <param name="ConfirmedByUserId">The confirming human (<c>systemuserid</c>).</param>
/// <param name="DecidedOn">When decided; the writer's clock when null.</param>
/// <param name="Steps">Every action the plan offered, taken or skipped.</param>
/// <param name="FollowOns">The Next steps created, with their ids.</param>
/// <param name="GateTier">The strictest gate tier among taken actions (task 007 <c>sprk_gatetier</c>); null when nothing was taken.</param>
/// <param name="ResolvedSignalIds">Every Signal this review resolves (the primary and any Also-resolve). The caller links them.</param>
/// <param name="FactValues">What the data said at DECISION time. MANDATORY and non-empty.</param>
/// <param name="DeciderRole">The decider's role, recorded in the snapshot (#16, S-10).</param>
/// <param name="Because">The decider's "because" text, recorded in the snapshot.</param>
/// <param name="Reason">The dismissal / denial reason ("code - detail"); required when nothing was taken.</param>
/// <param name="Denied">True when the human denied at the gate; the record then carries outcome Denied.</param>
/// <param name="PrivilegeFlagged">Copied forward from the Signal (ADR-015: flagged, never decided).</param>
/// <param name="UnnamedNextSteps">Next steps that ran but created no row the record can name (a notification email whose
/// communication row was not saved after the send; task 043). Catalog Next-step codes; listed in <c>sprk_followons</c> as
/// follow-ons without an id, and they count as something done (not a dismissal), exactly as a follow-on does.</param>
/// <param name="ReviewHash">The commit route's content hash of the review (task 043, F1), stored in <c>sprk_steps</c> so a repeat
/// that finds this record by its review id can prove it is the same review before closing anything with it.</param>
/// <param name="DeciderContactId">The deciding caller's linked internal contact (D-129: the individual comes from Assigned To
/// Internal, never <c>ownerid</c>), written to <c>sprk_assignedtointernal</c>. Null when the caller has no linked contact: the column
/// stays empty and the commit still succeeds. <c>sprk_confirmedby</c> stays the caller's <c>systemuserid</c>.</param>
/// <param name="SignalSubjects">The subject record of EVERY Signal the review resolves (primary and also-resolve), read app-only from
/// the Signals. They are ownership parents beside the core record (uac-r2 F1): a Signal whose subject sits under a secure record
/// makes the Decision Record the Secure Record Owners team's even when its core is an ordinary matter.</param>
/// <param name="AssigneeSystemUserId">D-134: for a no-core review of a PERSONAL To Do, the one enabled systemuser its Assigned To
/// names (<see cref="PersonalToDoAssignee"/>); null for no single user. Used ONLY when there is no core and every parent's answer is
/// ordinary (item 7: a secure parent wins): the record is then that user's business-unit team's.</param>
public sealed record DecisionRecordRequest(
    Guid ReviewId,
    Guid PolicyVersionId,
    DecisionRecordCore? Core,
    DecisionRecordRef? ItemSubject,
    Guid ConfirmedByUserId,
    DateTimeOffset? DecidedOn,
    IReadOnlyList<DecisionRecordStep> Steps,
    IReadOnlyList<DecisionRecordFollowOn> FollowOns,
    string? GateTier,
    IReadOnlyList<Guid> ResolvedSignalIds,
    IReadOnlyDictionary<string, object?> FactValues,
    string? DeciderRole,
    string? Because,
    string? Reason,
    bool Denied = false,
    bool PrivilegeFlagged = false,
    IReadOnlyList<string>? UnnamedNextSteps = null,
    string? ReviewHash = null,
    Guid? DeciderContactId = null,
    IReadOnlyList<DecisionRecordRef>? SignalSubjects = null,
    Guid? AssigneeSystemUserId = null);

/// <summary>The result of <see cref="DecisionRecordWriter.WriteAsync(DecisionRecordRequest, CancellationToken)"/>.</summary>
/// <param name="RecordId">The new <c>sprk_decisionrecord</c> id: the caller sets it on every resolved Signal.</param>
/// <param name="RecordClass">The class derived from the catalog.</param>
/// <param name="ResolvedSignalIds">The Signals the record covers, echoed for the caller's one link step.</param>
public sealed record DecisionRecordWriteResult(
    Guid RecordId, RecordedDecisionClass RecordClass, IReadOnlyList<Guid> ResolvedSignalIds)
{
    /// <summary>The Secure Record Owners team that owns the row when the create set it; null otherwise.</summary>
    public Guid? SecureOwnerTeamId { get; init; }

    /// <summary>Task 149 (D-139): true when <see cref="DecisionRecordWriter.WriteGateDecisionAsync"/> found the gate decision's record
    /// already written and created nothing; <see cref="RecordId"/> is then the existing record's id. Task 153: the same for
    /// <see cref="DecisionRecordWriter.WriteConditionClearedAsync"/>.</summary>
    public bool AlreadyRecorded { get; init; }

    /// <summary>Task 153 (D-145b): the record's <c>sprk_confirmedby</c> as written (or, when <see cref="AlreadyRecorded"/>, as stored);
    /// null when it names nobody. The job copies it to the Signal's <c>sprk_resolvedby</c>.</summary>
    public Guid? ConfirmedByUserId { get; init; }
}

/// <summary>
/// Task 153 (D-145b, D-139): the ONE idempotency key of the Routine Decision Record written when the nightly pass closes a Do-lane
/// Signal as ConditionCleared, deterministic from the Signal and its episode. Stored as the record's review id in <c>sprk_steps</c>, as
/// <see cref="GateDecisionKey"/> is; its prefix (<c>cleared-dr-</c>) differs from the gate's (<c>gate-dr-</c>), so neither key can hash to
/// the other's value.
/// </summary>
public static class ConditionClearedRecordKey
{
    /// <summary>The key as the log carries it: <c>cleared-dr-{signalId}-{episode}</c>.</summary>
    public static string Of(Guid signalId, int episode) =>
        $"cleared-dr-{signalId.ToString("D", CultureInfo.InvariantCulture)}-{episode.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>The key as a <see cref="Guid"/> (the first 16 bytes of its SHA-256), the form <c>sprk_steps</c> keeps a review id in.</summary>
    public static Guid IdOf(Guid signalId, int episode) =>
        new(SHA256.HashData(Encoding.UTF8.GetBytes(Of(signalId, episode))).AsSpan(0, 16));
}

/// <summary>
/// Task 153 (D-145b): a Do-lane Signal the nightly pass closed as ConditionCleared (its subject is no longer a hit), for
/// <see cref="DecisionRecordWriter.WriteConditionClearedAsync"/>.
/// </summary>
/// <param name="SignalId">The closed Signal (the record's one resolved Signal).</param>
/// <param name="Episode">Its episode (with <paramref name="SignalId"/>, the record's key).</param>
/// <param name="PolicyCode">The policy, for the fact snapshot.</param>
/// <param name="PolicyVersionId">The Signal's <c>sprk_policyversion</c> (copied, D-34); <see cref="Guid.Empty"/> when it has none.</param>
/// <param name="Subject">The Signal's subject (a To Do, an event or a work assignment): the record is filed under it, and the person who
/// last changed it is the attribution.</param>
/// <param name="Core">The Signal's core record (D-34, D-36); null for a no-core item.</param>
/// <param name="ClosedOn">When the Signal was closed (its <c>sprk_resolvedon</c>, or the time the job closed it).</param>
/// <param name="SignalRaisedOn">When the Signal was raised (its <c>createdon</c>); null when unknown.</param>
/// <param name="AssigneeSystemUserId">D-134: for a no-core PERSONAL To Do, the one enabled user its Assigned To names; null otherwise.</param>
/// <param name="PrivilegeFlagged">Task 233 (D-232): derived by the job from the Signal's subject and evidence communications
/// (<see cref="WorkItemPrivilege.FlaggedAppOnlyAsync{TKey}"/>), never the Signal's own column (DI-64). Record accuracy only (ADR-015).</param>
public sealed record ConditionClearedRecordRequest(
    Guid SignalId,
    int Episode,
    string PolicyCode,
    Guid PolicyVersionId,
    DecisionRecordRef Subject,
    DecisionRecordCore? Core,
    DateTime ClosedOn,
    DateTime? SignalRaisedOn,
    Guid? AssigneeSystemUserId = null,
    bool PrivilegeFlagged = false);

/// <summary>
/// Task 149 (D-139): the ONE idempotency key of a communications-gate Decision Record, deterministic from the pair (communication,
/// gate outcome) and from nothing else. The gate evaluates again on every enrichment retry and each run has its own id, so a run id can
/// never be the key; this one is the same on every run of the same decision. The writer stores <see cref="IdOf"/> as the record's review
/// id in <c>sprk_steps</c> (the column <c>DecisionCommitService</c> already finds a review's record by) and looks it up there before it
/// creates, so a second record for the same decision is never written. A DIFFERENT outcome for the same communication (a deny, then an
/// authorize after a rule change) has a different key and is its own record.
/// </summary>
public static class GateDecisionKey
{
    /// <summary>The key as the job's idempotency key and the log carry it: <c>gate-dr-{communicationId}-{authorized|denied}</c>.</summary>
    public static string Of(Guid communicationId, bool authorize) =>
        $"gate-dr-{communicationId.ToString("D", CultureInfo.InvariantCulture)}-{(authorize ? "authorized" : "denied")}";

    /// <summary>The key as a <see cref="Guid"/> (the first 16 bytes of its SHA-256), the form <c>sprk_steps</c> keeps a review id in.</summary>
    public static Guid IdOf(Guid communicationId, bool authorize) =>
        new(SHA256.HashData(Encoding.UTF8.GetBytes(Of(communicationId, authorize))).AsSpan(0, 16));
}

/// <summary>
/// Task 042 (FR-23; main-session decision "A+C"): ONE automated gate decision of the communications policy gate
/// (<c>CommunicationRuleGate</c>), for <see cref="DecisionRecordWriter.WriteGateDecisionAsync"/>. The review-shaped
/// <see cref="DecisionRecordRequest"/> cannot carry it: the gate has no confirming human, no <c>sprk_policyversion</c> (its rules are
/// <c>sprk_communicationrule</c> rows), no Signal it resolves and no action in <see cref="DecisionActionCatalog"/>.
/// </summary>
/// <param name="CommunicationId">The assessed <c>sprk_communication</c>: the record the Decision Record is FILED under (its subject).
/// The core record (matter or project, D-34) is derived from it by <see cref="CoreAncestorResolver"/>, never read off the row.</param>
/// <param name="EvaluationId">The id of the gate RUN that decided (an enrichment run), for the writer's logs and the caller's fact snapshot.
/// It is NOT the record's key: a new run of the same decision has a new id, and the record is keyed by <see cref="GateDecisionKey"/> from
/// (<paramref name="CommunicationId"/>, <paramref name="Authorize"/>) alone (task 149, D-139: one record per decision).</param>
/// <param name="Authorize">The gate's outcome: Authorized (true) or Denied (false). Maps to <c>sprk_decisionoutcome</c>.</param>
/// <param name="Reason">The gate's reason code (<c>CommunicationRuleDecision.Reason</c>); required, stored in <c>sprk_reason</c>.</param>
/// <param name="ProposedActionCode">The action the gate proposes, as free text (NOT a catalog code): stored in <c>sprk_actioncode</c> on
/// an authorize only, null on a deny (FR-01). At most 100 characters.</param>
/// <param name="ProposedActionLabel">The same action in words, listed in <c>sprk_proposedaction</c> and <c>sprk_steps</c> on both paths.</param>
/// <param name="Facts">What the gate saw (ids, confidence, threshold, matched rule, priority): MANDATORY and non-empty. Never message content.</param>
/// <param name="PrivilegeFlagged">Copied forward from the gate decision (ADR-015: flagged, never decided).</param>
/// <param name="DirectFiledUnderId">The record the communication is DIRECTLY filed under (its regarding pair id, ADR-024); D-37's first
/// tie-break between the matter and the project it is stamped with. Null when unknown.</param>
/// <param name="DecidedOn">When decided; the writer's clock when null.</param>
public sealed record GateDecisionRecordRequest(
    Guid CommunicationId,
    Guid EvaluationId,
    bool Authorize,
    string Reason,
    string ProposedActionCode,
    string ProposedActionLabel,
    IReadOnlyDictionary<string, object?> Facts,
    bool PrivilegeFlagged = false,
    Guid? DirectFiledUnderId = null,
    DateTimeOffset? DecidedOn = null);

/// <summary>
/// ebilling-r1 task 074 (D-100): the ONE idempotency key of a billing Decision Record, deterministic from the decision's subject and the
/// caller's decision id. Stored as the record's review id in <c>sprk_steps</c>, as <see cref="GateDecisionKey"/> and
/// <see cref="ConditionClearedRecordKey"/> are; its prefix (<c>billing-dr-</c>) differs from both, so no key can hash to another's value.
/// </summary>
public static class BillingDecisionKey
{
    /// <summary>The key as the log carries it: <c>billing-dr-{subjectEntity}-{subjectId}-{decisionId}</c>.</summary>
    public static string Of(string subjectEntity, Guid subjectId, Guid decisionId) =>
        $"billing-dr-{subjectEntity}-{subjectId.ToString("D", CultureInfo.InvariantCulture)}-{decisionId.ToString("D", CultureInfo.InvariantCulture)}";

    /// <summary>The key as a <see cref="Guid"/> (the first 16 bytes of its SHA-256), the form <c>sprk_steps</c> keeps a review id in.</summary>
    public static Guid IdOf(string subjectEntity, Guid subjectId, Guid decisionId) =>
        new(SHA256.HashData(Encoding.UTF8.GetBytes(Of(subjectEntity, subjectId, decisionId))).AsSpan(0, 16));
}

/// <summary>
/// ebilling-r1 task 074 (spec FR-30, FR-19, FR-35 to FR-37; D-75, D-100, D-101): ONE billing decision (a line accept / reduce / disallow,
/// an invoice approve / reject / return, or an override), for <see cref="DecisionRecordWriter.WriteBillingDecisionAsync"/>. The review-shaped
/// <see cref="DecisionRecordRequest"/> cannot carry it: a clean decision has no policy version and resolves no Signal, its code is not a
/// Signals plan action, and an automatic rejection has no confirming human.
/// </summary>
/// <param name="DecisionId">The caller's decision id; with the subject, the record's idempotency key (<see cref="BillingDecisionKey"/>).</param>
/// <param name="ActionCode">A billing code (<see cref="DecisionActionCatalog.TryGetBilling"/>); a Signals code is refused.</param>
/// <param name="Subject">The line (<c>sprk_billingevent</c>) for a line code; the invoice (<c>sprk_invoice</c>) for every other code (D-75, D-101).
/// The core record is derived from it, never passed.</param>
/// <param name="ConfirmedByUserId">The deciding human (<c>systemuserid</c>); null ONLY for a system decision, whose
/// <paramref name="DeciderRole"/> starts with <c>automated:</c>.</param>
/// <param name="DeciderRole">The human's role, or <c>automated: &lt;what&gt;</c> for a system decision; recorded in the fact snapshot.</param>
/// <param name="Values">The action's parameter values (<c>approvedAmount</c>, <c>note</c>); every required parameter but <c>reason</c> must be here.</param>
/// <param name="Outcome">What the caller did, e.g. <c>Reduced</c> or <c>Approved</c>; listed in <c>sprk_steps</c>.</param>
/// <param name="Facts">What the data said at decision time. MANDATORY and non-empty.</param>
/// <param name="Reason">Stored in <c>sprk_reason</c>; required when the catalog marks the code's <c>reason</c> parameter required.</param>
/// <param name="PolicyVersionId">The primary resolved finding's policy version; null when the decision resolves none.</param>
/// <param name="ResolvedSignalIds">The findings this decision resolves (may be empty); the caller closes and links them.</param>
/// <param name="Written">Rows the decision wrote (an approval portion, a correction record).</param>
/// <param name="DeciderContactId">The decider's linked internal contact (D-129), written to <c>sprk_assignedtointernal</c>.</param>
/// <param name="PrivilegeFlagged">Copied forward (ADR-015: flagged, never decided).</param>
/// <param name="DecidedOn">When decided; the writer's clock when null.</param>
public sealed record BillingDecisionRecordRequest(
    Guid DecisionId,
    string ActionCode,
    DecisionRecordRef Subject,
    Guid? ConfirmedByUserId,
    string DeciderRole,
    IReadOnlyDictionary<string, object?>? Values,
    string Outcome,
    IReadOnlyDictionary<string, object?> Facts,
    string? Reason,
    Guid? PolicyVersionId = null,
    IReadOnlyList<Guid>? ResolvedSignalIds = null,
    IReadOnlyList<DecisionRecordRef>? Written = null,
    Guid? DeciderContactId = null,
    bool PrivilegeFlagged = false,
    DateTimeOffset? DecidedOn = null);

/// <summary>
/// ebilling-r1 task 084h-1 (EB-D-238; design notes/084h section 6.2): the ONE idempotency key of a per-record Procedure change's Decision
/// Record, deterministic from the core record and the server-minted decision id (one per change). Stored as the record's review id in
/// <c>sprk_steps</c>, as <see cref="BillingDecisionKey"/> is; its prefix (<c>procedure-dr-</c>) differs from every other key's, so no key can
/// hash to another's value. The override row id is deliberately NOT in the key: row ids recur when an override is removed and added again
/// (design section 6.2), so it stays in the record's <c>Values</c> under <c>override</c>.
/// </summary>
public static class RecordProcedureDecisionKey
{
    /// <summary>The key as the log carries it: <c>procedure-dr-{subjectEntity}-{subjectId}-{decisionId}</c>.</summary>
    public static string Of(string subjectEntity, Guid subjectId, Guid decisionId) =>
        $"procedure-dr-{subjectEntity}-{subjectId.ToString("D", CultureInfo.InvariantCulture)}-{decisionId.ToString("D", CultureInfo.InvariantCulture)}";

    /// <summary>The key as a <see cref="Guid"/> (the first 16 bytes of its SHA-256), the form <c>sprk_steps</c> keeps a review id in.</summary>
    public static Guid IdOf(string subjectEntity, Guid subjectId, Guid decisionId) =>
        new(SHA256.HashData(Encoding.UTF8.GetBytes(Of(subjectEntity, subjectId, decisionId))).AsSpan(0, 16));
}

/// <summary>
/// ebilling-r1 task 084h-1 (EB-D-238; design notes/084h sections 3.2, 4): ONE per-record Procedure change (assign, pin, unpin, exclude a
/// Procedure, exclude a rule, change a rule, remove an override) made by a person on a matter, project or work assignment, for
/// <see cref="DecisionRecordWriter.WriteRecordProcedureDecisionAsync(RecordProcedureDecisionRecordRequest, CancellationToken)"/>. It
/// deliberately has NO resolved Signals, NO policy version and NO privilege flag (design section 5, ontology-r1 Q2): the record's parents are
/// exactly the core record, so two secure families can never meet on it (C9 by construction).
/// </summary>
/// <param name="DecisionId">The server-minted decision id (one per change, minted before the preflight); with the subject, the record's
/// idempotency key (<see cref="RecordProcedureDecisionKey"/>).</param>
/// <param name="ActionCode">A per-record Procedure code (<see cref="DecisionActionCatalog.TryGetRecordProcedure"/>); a Signals or billing code
/// is refused.</param>
/// <param name="Subject">The core record the change was made on: <c>sprk_matter</c>, <c>sprk_project</c> or <c>sprk_workassignment</c>.</param>
/// <param name="ConfirmedByUserId">The deciding user (<c>systemuserid</c>). Never empty: there is no automated decider on this path.</param>
/// <param name="DeciderRole">The decider's role (for example <c>procedure-editor</c>), recorded in the fact snapshot.</param>
/// <param name="Values">The decided content, keyed by the catalog parameter codes (<c>procedure</c>, <c>version</c>, <c>rule</c>, <c>firm</c>,
/// <c>note</c>) plus the undeclared ids of design section 4.1 (<c>override</c>, and so on). A <c>note</c> that is null or only white space is
/// the same as no note: it is neither written nor hashed.</param>
/// <param name="Outcome">What the change did (<c>Assigned</c>, <c>Pinned</c>, <c>Excluded</c>, <c>Changed</c>, <c>Unpinned</c>, <c>Removed</c>).</param>
/// <param name="Facts">Context at decision time (<c>coreTable</c>, <c>recordId</c>). MANDATORY and non-empty; not hashed.</param>
/// <param name="Reason">The change's reason as stored on the override row (the POST codes); null for an unpin or a removal.</param>
/// <param name="Written">Rows the change wrote (the override row).</param>
/// <param name="DeciderContactId">The decider's linked internal contact (D-129), written to <c>sprk_assignedtointernal</c>.</param>
/// <param name="DecidedOn">When decided; the writer's clock when null.</param>
public sealed record RecordProcedureDecisionRecordRequest(
    Guid DecisionId,
    string ActionCode,
    DecisionRecordRef Subject,
    Guid ConfirmedByUserId,
    string DeciderRole,
    IReadOnlyDictionary<string, object?> Values,
    string Outcome,
    IReadOnlyDictionary<string, object?> Facts,
    string? Reason,
    IReadOnlyList<DecisionRecordRef>? Written = null,
    Guid? DeciderContactId = null,
    DateTimeOffset? DecidedOn = null);

/// <summary>
/// spaarke-data-onboarding-r1 task 036c (FR-03): the ONE idempotency key of an import batch approval's Decision Record. It names ONE approval
/// attempt within ONE validation cycle: the batch, exactly what was approved (the validation report hash, the mapping version and the
/// trigger policy hash), the approver, and the cycle (<c>sprk_statuschangedon</c> as read while the batch is Validated; every move into
/// Validated stamps it anew). Stored as the record's review id in <c>sprk_steps</c>, as <see cref="RecordProcedureDecisionKey"/> is; its
/// prefix (<c>onboarding-dr-sprk_importbatch-{batchId}-</c>) differs from every other key's. A retry by the same approver in the same cycle
/// converges on the same key (and the same derived record id); another approver, or the same inputs re-validated (a new cycle), is another
/// key, so an earlier attempt's record (one whose transition did not take effect) never blocks a later approval (review pass 1, F1).
/// </summary>
public static class ImportBatchDecisionKey
{
    /// <summary>The key as the log carries it:
    /// <c>onboarding-dr-sprk_importbatch-{batchId}-{reportHash}-{mappingVersion}-{policyHash}-{approver}-{validatedOn}</c> (hashes in lower
    /// case, so the key does not depend on the caller's casing; the cycle as UTC <c>yyyyMMddTHHmmss.fffffffZ</c>).</summary>
    public static string Of(
        Guid batchId, string reportHash, int mappingVersion, string triggerPolicyHash, Guid approverSystemUserId, DateTime validatedOn)
    {
        ArgumentNullException.ThrowIfNull(reportHash);
        ArgumentNullException.ThrowIfNull(triggerPolicyHash);
        var cycle = (validatedOn.Kind == DateTimeKind.Local ? validatedOn.ToUniversalTime() : validatedOn)
            .ToString("yyyyMMdd'T'HHmmss'.'fffffff'Z'", CultureInfo.InvariantCulture);
        return string.Create(CultureInfo.InvariantCulture,
            $"onboarding-dr-sprk_importbatch-{batchId:D}-{reportHash.ToLowerInvariant()}-{mappingVersion}-{triggerPolicyHash.ToLowerInvariant()}-{approverSystemUserId:D}-{cycle}");
    }

    /// <summary>The key as a <see cref="Guid"/> (the first 16 bytes of its SHA-256), the form <c>sprk_steps</c> keeps a review id in.</summary>
    public static Guid IdOf(
        Guid batchId, string reportHash, int mappingVersion, string triggerPolicyHash, Guid approverSystemUserId, DateTime validatedOn) =>
        new(SHA256.HashData(Encoding.UTF8.GetBytes(
            Of(batchId, reportHash, mappingVersion, triggerPolicyHash, approverSystemUserId, validatedOn))).AsSpan(0, 16));
}

/// <summary>
/// spaarke-data-onboarding-r1 task 036c (FR-03, D-ON-18, D-ON-23): ONE approval of a validated import batch, for
/// <see cref="DecisionRecordWriter.WriteImportBatchDecisionAsync"/>. Filed under the batch (<c>sprk_regardingimportbatch</c>), owned by
/// the resolver's batch rule (the configured approver team, task 036a); no core record, no Signal, no assignee (036c item a).
/// </summary>
/// <param name="BatchId">The <c>sprk_importbatch</c> approved.</param>
/// <param name="ApproverSystemUserId">The approving person (<c>systemuserid</c>), resolved by the BFF from the authenticated caller; never empty.</param>
/// <param name="ReportHash">The validation report's SHA-256 (<c>sprk_reporthash</c>) the approval covers.</param>
/// <param name="MappingVersion">The mapping version (<c>sprk_mappingversion</c>) the approval covers.</param>
/// <param name="TriggerPolicyHash">The trigger policy's hash (<c>sprk_triggerpolicyhash</c> once Approved) the approval covers.</param>
/// <param name="StagedBy">The batch's <c>sprk_stagedby</c> at approval; null when unknown (only possible with four-eyes off).</param>
/// <param name="StageRunPersons">The <c>sprk_createdbyperson</c> of every stage run of the batch (null for a run with none; only possible
/// with four-eyes off).</param>
/// <param name="FourEyesRequired">Whether the four-eyes switch (<c>OnboardingAdmin:RequireFourEyes</c>) was on at approval.</param>
/// <param name="ReportFileId">The <c>sprk_storedfile</c> the validation report was copied to.</param>
/// <param name="ValidatedOn">The validation cycle approved: the batch's <c>sprk_statuschangedon</c> as read while it is Validated (part of
/// <see cref="ImportBatchDecisionKey"/>); never default.</param>
/// <param name="DecidedOn">When decided; the writer's clock when null.</param>
/// <param name="CreatedBy">Task 048 (uac-r2 2026-12-09): the batch's <c>sprk_createdbyperson</c>, who chose its first trigger policy request;
/// null when unknown. ADDITIVE: stated in the facts only, outside <see cref="ImportBatchDecisionKey"/> and the content hash, so a record
/// written before it existed still matches its retry. It cannot change within a batch (create-only), so the hash loses nothing.</param>
/// <param name="PolicyRequestedBy">Task 048 (uac-r2 F1(A)): the batch's <c>sprk_triggerpolicyrequestedby</c>, the author of the trigger
/// policy request in force; null when unknown. Additive like <paramref name="CreatedBy"/>: in the facts only, outside the key and the hash
/// (the policy hash, which the hash covers, already fixes what was approved).</param>
/// <param name="FallbackTeamId">Task 035: the fallback team approved (<c>sprk_approvedfallbackteam</c> once Approved); null when the batch
/// has none. Always stated in the facts. Outside the key and the hash: the report hash, which both cover, is of a report that states it.</param>
/// <param name="FallbackTeamBy">Task 035: the batch's <c>sprk_fallbackteamby</c>, the person who chose the fallback team or cleared it; null when
/// nobody is recorded. Additive like <paramref name="PolicyRequestedBy"/>: in the facts only, outside the key and the hash.</param>
public sealed record ImportBatchDecisionRecordRequest(
    Guid BatchId,
    Guid ApproverSystemUserId,
    string ReportHash,
    int MappingVersion,
    string TriggerPolicyHash,
    Guid? StagedBy,
    IReadOnlyList<Guid?> StageRunPersons,
    bool FourEyesRequired,
    Guid ReportFileId,
    DateTime ValidatedOn,
    DateTimeOffset? DecidedOn = null,
    Guid? CreatedBy = null,
    Guid? PolicyRequestedBy = null,
    Guid? FallbackTeamId = null,
    Guid? FallbackTeamBy = null);

/// <summary>
/// spaarke-data-onboarding-r1 task 044: the ONE idempotency key of the Decision Record that states how many records an import batch created
/// with Don't Monitor: the batch and its trigger policy's hash, and nothing else, so whoever repeats it finds the first record. Its prefix
/// (<c>onboarding-dontmonitor-dr-</c>) differs from every other key's.
/// </summary>
public static class ImportBatchDontMonitorDecisionKey
{
    /// <summary>The key as the log carries it: <c>onboarding-dontmonitor-dr-{batchId}-{policyHash}</c> (the hash in lower case).</summary>
    public static string Of(Guid batchId, string triggerPolicyHash)
    {
        ArgumentNullException.ThrowIfNull(triggerPolicyHash);
        return $"onboarding-dontmonitor-dr-{batchId:D}-{triggerPolicyHash.ToLowerInvariant()}";
    }

    /// <summary>The key as a <see cref="Guid"/>, the form <c>sprk_steps</c> keeps a review id in.</summary>
    public static Guid IdOf(Guid batchId, string triggerPolicyHash) =>
        new(SHA256.HashData(Encoding.UTF8.GetBytes(Of(batchId, triggerPolicyHash))).AsSpan(0, 16));
}

/// <summary>spaarke-data-onboarding-r1 task 044: what an import batch created with Don't Monitor, for
/// <see cref="DecisionRecordWriter.WriteImportBatchDontMonitorDecisionAsync"/>. Counts only: no record id and no value.</summary>
/// <param name="BatchId">The batch, under which the record is filed.</param>
/// <param name="ConfirmedByUserId">The person who releases the batch, resolved by the BFF from the authenticated caller.</param>
/// <param name="TriggerPolicyHash">The hash of the policy the rows were sent under
/// (<see cref="Spaarke.Dataverse.Bulk.BulkWriteResult.TriggerPolicyHash"/>).</param>
/// <param name="FlaggedByTable">The confirmed count of each table (<see cref="Spaarke.Dataverse.Bulk.BulkWriteResult.DontMonitorStampedCount"/>).</param>
/// <param name="DecidedOn">When decided; the writer's clock when null.</param>
public sealed record ImportBatchDontMonitorRecordRequest(
    Guid BatchId,
    Guid ConfirmedByUserId,
    string TriggerPolicyHash,
    IReadOnlyDictionary<string, int> FlaggedByTable,
    DateTimeOffset? DecidedOn = null);

/// <summary>
/// spaarke-data-onboarding-r1 task 034: the ONE idempotency key of a confirmed import match's Decision Record: the batch, the pair, the hash of
/// what was confirmed, and who confirmed it. Its prefix (<c>onboarding-match-dr-</c>) differs from every other key's.
/// </summary>
public static class MatchConfirmationKey
{
    /// <summary>The key as the log carries it: <c>onboarding-match-dr-{batchId}-{pairId}-{hash}-{person}</c>.</summary>
    public static string Of(Guid batchId, Guid pairId, string hash, Guid confirmedBy)
    {
        ArgumentNullException.ThrowIfNull(hash);
        return $"onboarding-match-dr-{batchId:D}-{pairId:D}-{hash}-{confirmedBy:D}";
    }

    /// <summary>The key as a <see cref="Guid"/>, the form <c>sprk_steps</c> keeps a review id in.</summary>
    public static Guid IdOf(Guid batchId, Guid pairId, string hash, Guid confirmedBy) =>
        new(SHA256.HashData(Encoding.UTF8.GetBytes(Of(batchId, pairId, hash, confirmedBy))).AsSpan(0, 16));
}

/// <summary>spaarke-data-onboarding-r1 task 034: ONE confirmed pair, for <see cref="DecisionRecordWriter.WriteMatchConfirmationAsync"/>.</summary>
/// <param name="BatchId">The batch, under which the record is filed.</param>
/// <param name="ConfirmedByUserId">The confirming person, resolved by the BFF from the authenticated caller.</param>
/// <param name="Match">What is confirmed: ids, kinds and hashes, never a value of the pair.</param>
/// <param name="CreatedBy">The batch's creator; stated in the facts.</param>
/// <param name="StagedBy">The batch's stager; stated in the facts.</param>
/// <param name="StageRunPersons">The person of every stage run; stated in the facts.</param>
/// <param name="DecidedOn">When decided; the writer's clock when null.</param>
public sealed record MatchConfirmationRecordRequest(
    Guid BatchId,
    Guid ConfirmedByUserId,
    Spaarke.Dataverse.Onboarding.MatchQuestion Match,
    Guid CreatedBy,
    Guid StagedBy,
    IReadOnlyList<Guid> StageRunPersons,
    DateTimeOffset? DecidedOn = null);

/// <summary>
/// spaarke-data-onboarding-r1 task 046: the ONE idempotency key of a Don't Monitor decision's Decision Record: the record and the request.
/// Its prefix (<c>dont-monitor-dr-</c>) differs from every other key's. The value, the reason and the person are in the content hash.
/// </summary>
public static class DontMonitorDecisionKey
{
    /// <summary>The key as the log carries it: <c>dont-monitor-dr-{table}-{id}-{requestId}</c>.</summary>
    public static string Of(string table, Guid id, Guid requestId) => $"dont-monitor-dr-{table}-{id:D}-{requestId:D}";

    /// <summary>The key as a <see cref="Guid"/>, the form <c>sprk_steps</c> keeps a review id in.</summary>
    public static Guid IdOf(string table, Guid id, Guid requestId) =>
        new(SHA256.HashData(Encoding.UTF8.GetBytes(Of(table, id, requestId))).AsSpan(0, 16));
}

/// <summary>spaarke-data-onboarding-r1 task 046: ONE person's decision to set or clear Don't Monitor on a record, for
/// <see cref="DecisionRecordWriter.WriteDontMonitorDecisionAsync"/>.</summary>
/// <param name="Subject">The record, under which the Decision Record is filed.</param>
/// <param name="RequestId">The client's id of the request; with the subject, the key.</param>
/// <param name="DontMonitor">The value asked for.</param>
/// <param name="Reason">The person's reason (<c>sprk_reason</c>).</param>
/// <param name="ConfirmedByUserId">The person, resolved by the BFF from the authenticated caller.</param>
public sealed record DontMonitorDecisionRecordRequest(
    DecisionRecordRef Subject, Guid RequestId, bool DontMonitor, string Reason, Guid ConfirmedByUserId)
{
    /// <summary>What the pass before a clear counted; null when no pass ran.</summary>
    public DontMonitorPassCounts? Pass { get; init; }

    /// <summary>True when this request changed the flag, false when the flag had the value before, null when nobody can tell who set it. The record
    /// says which of the three it is.</summary>
    public bool? FlagChanged { get; init; } = true;
}

/// <summary>The counts of a baseline pass in the facts of a clear. <paramref name="StandsBaselined"/> is what stands as baselined when the flag was
/// cleared, by an earlier pass too; <paramref name="PassedOver"/> is the number of policies, without their codes.</summary>
public sealed record DontMonitorPassCounts(int WillRaise, int Refused, int StandsBaselined, int PassedOver);

/// <summary>
/// spaarke-ip-module-r1 task 023 criterion 4: the ONE idempotency key of a non-routine IP close's Decision Record, deterministic from the right
/// and the row version the close was decided on (read by the server in the same request, never a client value). Its prefix
/// (<c>ip-close-dr-</c>) differs from every other key's. The record's primary id is <c>DecisionRecordWriter.DecisionRecordIdOf</c> of it.
/// </summary>
public static class IpCloseDecisionKey
{
    /// <summary>The key as the log carries it: <c>ip-close-dr-sprk_ipright-{rightId}-{rowVersion}</c>.</summary>
    public static string Of(Guid rightId, string rowVersion) =>
        $"ip-close-dr-sprk_ipright-{rightId.ToString("D", CultureInfo.InvariantCulture)}-{rowVersion}";

    /// <summary>The key as a <see cref="Guid"/> (the first 16 bytes of its SHA-256), the form <c>sprk_steps</c> keeps a review id in.</summary>
    public static Guid IdOf(Guid rightId, string rowVersion) =>
        new(SHA256.HashData(Encoding.UTF8.GetBytes(Of(rightId, rowVersion))).AsSpan(0, 16));
}

/// <summary>
/// spaarke-ip-module-r1 task 023 criterion 4: ONE non-routine close of an IP right, for
/// <see cref="DecisionRecordWriter.BuildIpCloseDecisionAsync"/>. Codes and ids only (ADR-015).
/// </summary>
/// <param name="RightId">The IP right closed: the record's subject.</param>
/// <param name="RowVersion">The right's row version the server read for this change; with the right, the key (<see cref="IpCloseDecisionKey"/>).</param>
/// <param name="ClosedReasonId">The closed reason row.</param>
/// <param name="ClosedReasonCode">Its code; only a non-routine code the catalog maps has an action.</param>
/// <param name="StageId">The closing stage row.</param>
/// <param name="StageCode">Its code.</param>
/// <param name="ConfirmedByUserId">The acting person, resolved server-side from the caller (<c>systemuserid</c>); never from the body.</param>
/// <param name="DeciderContactId">The person's linked internal contact (D-129), written to <c>sprk_assignedtointernal</c>.</param>
/// <param name="DecidedOn">When decided; the writer's clock when null.</param>
public sealed record IpCloseDecisionRecordRequest(
    Guid RightId,
    string RowVersion,
    Guid ClosedReasonId,
    string ClosedReasonCode,
    Guid StageId,
    string StageCode,
    Guid ConfirmedByUserId,
    Guid? DeciderContactId = null,
    DateTimeOffset? DecidedOn = null);

/// <summary>A non-routine IP close's Decision Record as built (not created): its derived id, the create's entity, its class, and the
/// Secure Record Owners team when the owner answer is secure (read back after the commit).</summary>
/// <remarks>uac-r2 review item 1 (task 023 criterion 4): a class with a PRIVATE constructor, not a positional record, so nothing but
/// <see cref="Of"/> (called only by <see cref="DecisionRecordWriter.BuildIpCloseDecisionAsync"/>, pinned by <c>IpCloseWriterCallSiteGuardTests</c>)
/// makes one, and no <c>with</c> expression copies one with another entity. <see cref="DecisionRecordWriter.CommitIpCloseAsync"/> still checks
/// the create's table and id (the entity itself is mutable).</remarks>
public sealed class IpCloseDecisionRecord
{
    private IpCloseDecisionRecord(Guid recordId, Entity create, RecordedDecisionClass recordClass, Guid? secureOwnerTeamId)
    {
        RecordId = recordId;
        Create = create;
        RecordClass = recordClass;
        SecureOwnerTeamId = secureOwnerTeamId;
    }

    /// <summary>The record's derived primary id (<see cref="DecisionRecordWriter.DecisionRecordIdOf"/> of <see cref="IpCloseDecisionKey"/>).</summary>
    public Guid RecordId { get; }

    /// <summary>The create's entity (<c>sprk_decisionrecord</c>, <see cref="RecordId"/>).</summary>
    public Entity Create { get; }

    /// <summary>The record's class.</summary>
    public RecordedDecisionClass RecordClass { get; }

    /// <summary>The Secure Record Owners team when the owner answer is secure; null otherwise.</summary>
    public Guid? SecureOwnerTeamId { get; }

    /// <summary>The one factory: called only by <see cref="DecisionRecordWriter.BuildIpCloseDecisionAsync"/> (IL-pinned).</summary>
    internal static IpCloseDecisionRecord Of(Guid recordId, Entity create, RecordedDecisionClass recordClass, Guid? secureOwnerTeamId) =>
        new(recordId, create, recordClass, secureOwnerTeamId);
}

/// <summary>A reinstatement's Decision Record as built (not created). As <see cref="IpCloseDecisionRecord"/>: a private constructor and one factory,
/// called only by <see cref="DecisionRecordWriter.BuildIpReinstateDecisionAsync"/> (IL-pinned). A type of its own, so a close's record can never be
/// committed as a reinstatement, nor the reverse.</summary>
internal sealed class IpReinstateDecisionRecord
{
    private IpReinstateDecisionRecord(Guid recordId, Entity create, Guid? secureOwnerTeamId) =>
        (RecordId, Create, SecureOwnerTeamId) = (recordId, create, secureOwnerTeamId);

    /// <summary>The record's derived primary id (<see cref="IpReinstateDecisionKey.RecordIdOf"/>).</summary>
    internal Guid RecordId { get; }

    /// <summary>The create's entity (<c>sprk_decisionrecord</c>, <see cref="RecordId"/>).</summary>
    internal Entity Create { get; }

    /// <summary>The Secure Record Owners team when the owner answer is secure; null otherwise.</summary>
    internal Guid? SecureOwnerTeamId { get; }

    /// <summary>The one factory: called only by <see cref="DecisionRecordWriter.BuildIpReinstateDecisionAsync"/> (IL-pinned).</summary>
    internal static IpReinstateDecisionRecord Of(Guid recordId, Entity create, Guid? secureOwnerTeamId) => new(recordId, create, secureOwnerTeamId);
}

/// <summary>
/// spaarke-ip-module-r1: the ONE idempotency key of the Decision Record of a routine close or a reopening of an IP right, deterministic from the right and
/// the row version the change was decided on (read by the server in the same request, never a client value). Its prefix (<c>ip-right-state-dr-</c>)
/// differs from every other key's. One prefix for both directions: one version of a right is left once.
/// </summary>
internal static class IpRightStateDecisionKey
{
    /// <summary>The key as text: <c>ip-right-state-dr-sprk_ipright-{rightId}-{rowVersion}</c>.</summary>
    internal static string Of(Guid rightId, string rowVersion) =>
        $"ip-right-state-dr-sprk_ipright-{rightId.ToString("D", CultureInfo.InvariantCulture)}-{rowVersion}";

    /// <summary>The key as a <see cref="Guid"/> (the first 16 bytes of its SHA-256), the form <c>sprk_steps</c> keeps a review id in.</summary>
    internal static Guid IdOf(Guid rightId, string rowVersion) =>
        new(SHA256.HashData(Encoding.UTF8.GetBytes(Of(rightId, rowVersion))).AsSpan(0, 16));
}

/// <summary>A closed reason of a right: its row and its code.</summary>
internal sealed record IpClosedReasonRef(Guid Id, string Code);

/// <summary>
/// spaarke-ip-module-r1: ONE routine close or reopening of an IP right, for <see cref="DecisionRecordWriter.BuildIpRightStateDecisionAsync"/>. Codes and ids
/// only (ADR-015).
/// </summary>
/// <param name="RightId">The IP right: the record's subject.</param>
/// <param name="RowVersion">The right's row version the server read for this change; with the right, the key (<see cref="IpRightStateDecisionKey"/>).</param>
/// <param name="ReasonBefore">The closed reason the right is stored with; null for a right that holds none.</param>
/// <param name="ReasonAfter">The closed reason of a close; null for a reopening. This alone says which of the two the change is.</param>
/// <param name="StageId">The stage after the change.</param>
/// <param name="StageCode">Its code.</param>
/// <param name="ConfirmedByUserId">The acting person, resolved server-side from the caller; never from the body.</param>
/// <param name="DecidedOn">When decided.</param>
internal sealed record IpRightStateDecisionRequest(
    Guid RightId, string RowVersion, IpClosedReasonRef? ReasonBefore, IpClosedReasonRef? ReasonAfter, Guid StageId, string StageCode, Guid ConfirmedByUserId,
    DateTimeOffset DecidedOn);

/// <summary>The Decision Record of a routine close or a reopening as built (not created). As <see cref="IpCloseDecisionRecord"/>: a private constructor and one
/// factory, called only by <see cref="DecisionRecordWriter.BuildIpRightStateDecisionAsync"/> (IL-pinned). A type of its own, so a record of another entry
/// can never be committed by <see cref="DecisionRecordWriter.CommitIpRightClosedAsync"/> or <see cref="DecisionRecordWriter.CommitIpRightReopenedAsync"/>.</summary>
internal sealed class IpRightStateDecisionRecord
{
    private IpRightStateDecisionRecord(Guid recordId, Entity create, string? reasonBefore, Guid? secureOwnerTeamId) =>
        (RecordId, Create, ReasonBefore, SecureOwnerTeamId) = (recordId, create, reasonBefore, secureOwnerTeamId);

    /// <summary>The record's derived primary id (<see cref="DecisionRecordWriter.DecisionRecordIdOf"/> of <see cref="IpRightStateDecisionKey"/>).</summary>
    internal Guid RecordId { get; }

    /// <summary>The create's entity (<c>sprk_decisionrecord</c>, <see cref="RecordId"/>).</summary>
    internal Entity Create { get; }

    /// <summary>The code of the closed reason before the change; null for a right that held none.</summary>
    internal string? ReasonBefore { get; }

    /// <summary>The Secure Record Owners team when the owner answer is secure; null otherwise.</summary>
    internal Guid? SecureOwnerTeamId { get; }

    /// <summary>The one factory: called only by <see cref="DecisionRecordWriter.BuildIpRightStateDecisionAsync"/> (IL-pinned).</summary>
    internal static IpRightStateDecisionRecord Of(Guid recordId, Entity create, string? reasonBefore, Guid? secureOwnerTeamId) =>
        new(recordId, create, reasonBefore, secureOwnerTeamId);
}

/// <summary>
/// spaarke-ip-module-r1 task 037a (owner 2026-12-11), changed in task 037b slice b3b (uac-r2): the ONE idempotency key of a family wizard run's
/// Decision Record, deterministic from the run id AND the run's final status (Completed or Failed). Records are append-only, so a run that is
/// written Failed and later re-driven to Completed holds two records, one under each status's key; a retry of either finds its own record.
/// Its prefix (<c>ip-family-wizard-dr-</c>) differs from every other key's. The record's primary id is
/// <c>DecisionRecordWriter.DecisionRecordIdOf</c> of it.
/// </summary>
internal static class IpFamilyWizardDecisionKey
{
    /// <summary>The key as text: <c>ip-family-wizard-dr-{runId}-{completed|failed}</c>.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="finalStatus"/> is not Completed or Failed: no other status has a record.</exception>
    public static string Of(Guid runId, Ip.IpWizardRunStatus finalStatus) =>
        $"ip-family-wizard-dr-{runId.ToString("D", CultureInfo.InvariantCulture)}-{StatusText(finalStatus)}";

    /// <summary>The key as a <see cref="Guid"/> (the first 16 bytes of its SHA-256), the form <c>sprk_steps</c> keeps a review id in.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="finalStatus"/> is not Completed or Failed.</exception>
    public static Guid IdOf(Guid runId, Ip.IpWizardRunStatus finalStatus) =>
        new(SHA256.HashData(Encoding.UTF8.GetBytes(Of(runId, finalStatus))).AsSpan(0, 16));

    /// <summary>The final status as the key, the hash and the record's facts spell it: <c>completed</c> or <c>failed</c>.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="finalStatus"/> is not Completed or Failed.</exception>
    public static string StatusText(Ip.IpWizardRunStatus finalStatus) => finalStatus switch
    {
        Ip.IpWizardRunStatus.Completed => "completed",
        Ip.IpWizardRunStatus.Failed => "failed",
        _ => throw new ArgumentOutOfRangeException(nameof(finalStatus), finalStatus, "Only a Completed or Failed run has a Decision Record."),
    };
}

/// <summary>Task 037a: one member of a family wizard run that was refused, by its position in the run, its member key when it has one (parent,
/// purpose and office: <c>IpFamilyWizardService</c>), and the refusal code. Codes and ids only (ADR-015).</summary>
/// <param name="Index">The member's position in the run's request (0-based).</param>
/// <param name="MemberKey">The wizard member key; null for a member refused before it had one (an unknown office, say).</param>
/// <param name="Code">The refusal code (<c>IpRefusalCodes</c>).</param>
public sealed record IpFamilyWizardRefusedMember(int Index, string? MemberKey, string Code);

/// <summary>
/// spaarke-ip-module-r1 task 037a (owner 2026-12-11, decision 1), changed in task 037b slice b3b (uac-r2): ONE family wizard run that reached a
/// final status, for <see cref="DecisionRecordWriter.WriteIpFamilyWizardDecisionAsync"/>. Its one builder is the shared recorder
/// (<c>IpWizardDecisionRecorder</c>, for the run-completion job and the commit's Failed record), from a run row read as the application. It has NO Signal, NO policy version
/// and NO privilege flag: the record's parents are exactly the family. Codes, counts and ids only (ADR-015): never a title, a name or a number.
/// Internal, like the writer entry, because it carries the run's internal status type.
/// </summary>
/// <param name="RunId">The wizard run id; with <paramref name="FinalStatus"/>, the record's idempotency key (<see cref="IpFamilyWizardDecisionKey"/>).</param>
/// <param name="FamilyId">The family the run created members of: the record's subject and core.</param>
/// <param name="BasisRightId">The basis right the members were derived from.</param>
/// <param name="WizardAction">The wizard action code (<c>IpWizardActionMap</c>: <c>paris-filing</c>, <c>pct-national-phase</c>, ...).</param>
/// <param name="ConfirmedByUserId">The decider: the person who started the run (the run row's requester, A), resolved by the server; never from a
/// body, never the completer. Written to <c>sprk_confirmedby</c> and, as the requester, to <c>sprk_createdbyperson</c>.</param>
/// <param name="CreatedRightIds">The rights the run created (the step's written rows), from the run row's members.</param>
/// <param name="RefusedMembers">The members the run refused, from the run row's members.</param>
/// <param name="FinalStatus">The run's final status: Completed or Failed only; any other status is refused.</param>
/// <param name="CompletedByUserId">The person who completed the run when that is not the decider (the Completed run row's completer, B);
/// <c>null</c> when the starter completed it. Recorded apart from the decider, in the facts, as the person who "completed the run". A Failed
/// record names none (refused).</param>
/// <param name="LinkDropCount">How many coded drops the run's completion recorded (members not adopted or not linked, links not written):
/// a count, never an id.</param>
/// <param name="DeciderContactId">The decider's linked internal contact (D-129), written to <c>sprk_assignedtointernal</c>.</param>
/// <param name="DecidedOn">When decided; the writer's clock when null.</param>
internal sealed record IpFamilyWizardDecisionRecordRequest(
    Guid RunId,
    Guid FamilyId,
    Guid BasisRightId,
    string WizardAction,
    Guid ConfirmedByUserId,
    IReadOnlyList<Guid> CreatedRightIds,
    IReadOnlyList<IpFamilyWizardRefusedMember> RefusedMembers,
    Ip.IpWizardRunStatus FinalStatus,
    Guid? CompletedByUserId = null,
    int LinkDropCount = 0,
    Guid? DeciderContactId = null,
    DateTimeOffset? DecidedOn = null);

/// <summary>
/// spaarke-ip-module-r1 task 064a (uac-r2 ruling on the 064a stop point, option (b)): ONE standing renewal instruction applied to one renewal
/// period, for <see cref="DecisionRecordWriter.WriteIpRenewalDecisionAsync"/>. Its one builder is W5's standing path
/// (<c>IpRenewalDecisionWriter</c>), from the trusted renewal row and the right's stored data read as the application under the right's lease;
/// nothing comes from a message or a request body. No person (uac-r2 U3: nobody asked). Codes, dates and ids only (ADR-015).
/// Or the withdrawal of such a decision (<see cref="Withdrawal"/>), which has no decision, source or dates of its own.
/// </summary>
/// <param name="RenewalId">The renewal row (its W3 id); with the prior decision and decided-on and <paramref name="StandingDecision"/>, the
/// record's key (<c>IpRenewalDecisionKey.StandingKeyOf</c>).</param>
/// <param name="RightId">The renewal's right: the record's subject (secure-if-any, uac-r2 U7).</param>
/// <param name="PeriodNumber">The period the row's W3 id encodes.</param>
/// <param name="StandingDecision">PAY_AUTO or DO_NOT_RENEW; null for a withdrawal, as the source and the dates are.</param>
/// <param name="InstructionSource">Where the instruction was resolved: RIGHT, PARENT or FAMILY.</param>
/// <param name="DueDate">The period's due date, as decided (the 064f sweep's lapse date comes from the record, not the row).</param>
/// <param name="GraceEnd">The period's grace end, as decided; null when there is no grace.</param>
/// <param name="DecidedOn">When W5 applied the instruction (its clock).</param>
internal sealed record IpRenewalDecisionRecordRequest(
    Guid RenewalId,
    Guid RightId,
    int PeriodNumber,
    string? StandingDecision,
    string? InstructionSource,
    DateOnly? DueDate,
    DateOnly? GraceEnd,
    DateTimeOffset DecidedOn)
{
    /// <summary>The kind of level the look-up ended at (<c>IpRenewalStandingDerivation.EndedBy</c>). Set for a withdrawal only.</summary>
    public string? EndedBy { get; private init; }

    /// <summary>The withdrawal of the standing decision that the row holds, <paramref name="priorDecision"/> decided on <paramref name="priorDecidedOn"/>.</summary>
    internal static IpRenewalDecisionRecordRequest Withdrawal(
        Guid renewalId, Guid rightId, int periodNumber, string endedBy, long? priorDecision, DateTime? priorDecidedOn, DateTimeOffset decidedOn) =>
        new(renewalId, rightId, periodNumber, StandingDecision: null, InstructionSource: null, DueDate: null, GraceEnd: null, decidedOn)
        {
            EndedBy = endedBy,
            PriorDecision = priorDecision,
            PriorDecidedOn = priorDecidedOn,
        };

    /// <summary>The row's decision before this one, as W5 read it (uac-r2 review 2, F1): part of the record's key, and stored in its facts so
    /// a reader can recompute the key from the record alone (064f).</summary>
    public long? PriorDecision { get; init; }

    /// <summary>The row's decided-on before this one, as W5 read it: part of the key with <see cref="PriorDecision"/>.</summary>
    public DateTime? PriorDecidedOn { get; init; }
}

/// <summary>Bounded-cardinality refusal reasons for the Decision Record writer (log and metric dimension).</summary>
public static class DecisionRecordRefusalReason
{
    /// <summary>spaarke-ip-module-r1 task 064a: whether a standing renewal decision's record already exists could not be checked (the lookup,
    /// or the read of the taken derived id, faulted). Nothing was written.</summary>
    public const string IpRenewalDecisionLookupFailed = "decision_ip_renewal_lookup_failed";

    /// <summary>spaarke-ip-module-r1, close a renewal period by hand: whether this record, or an earlier one of the period, already exists could not be
    /// read or checked. Nothing was written, and the same request can be sent again.</summary>
    public const string IpPeriodCloseLookupFailed = "decision_ip_period_close_lookup_failed";

    /// <summary>spaarke-ip-module-r1 task 023 criterion 4: the IP close's derived record id is taken (this change is already recorded), so the
    /// transaction (the right's close with it) wrote nothing.</summary>
    public const string IpCloseAlreadyRecorded = "decision_ip_close_already_recorded";

    /// <summary>spaarke-ip-module-r1 task 023 criterion 4: the IP right's row version moved between the read and the transaction, so the
    /// transaction (the record with it) wrote nothing.</summary>
    public const string IpCloseRightChanged = "decision_ip_close_right_changed";

    /// <summary>spaarke-ip-module-r1 task 064 slice R1a: the reinstatement's derived record id is taken, so the transaction (the right's update
    /// with it) wrote nothing.</summary>
    public const string IpReinstateAlreadyRecorded = "decision_ip_reinstate_already_recorded";

    /// <summary>spaarke-ip-module-r1 task 064 slice R1a: the IP right's row version moved between the read and the reinstatement's transaction, so
    /// the transaction (the record with it) wrote nothing.</summary>
    public const string IpReinstateRightChanged = "decision_ip_reinstate_right_changed";

    /// <summary>spaarke-ip-module-r1: the derived record id of a routine close or a reopening is taken, so the transaction (the right's update with it)
    /// wrote nothing.</summary>
    public const string IpRightStateAlreadyRecorded = "decision_ip_right_state_already_recorded";

    /// <summary>spaarke-ip-module-r1: the IP right's row version moved between the read and the transaction of a routine close or a reopening, so the
    /// transaction (the record with it) wrote nothing.</summary>
    public const string IpRightStateRightChanged = "decision_ip_right_state_right_changed";

    /// <summary>Task 042: the consumer's gate-decision write failed for a reason the writer did not classify (an unexpected exception
    /// out of <see cref="DecisionRecordWriter.WriteGateDecisionAsync"/>). The writer's own refusals keep their reasons.</summary>
    public const string GateRecordFailed = "decision_gate_record_failed";

    /// <summary>Task 149 (D-144, replacing task 042's <c>gate_dr_skipped_unfiled</c>): a gate decision about a communication that stands alone
    /// (filed under no core record) is owned by the communication's own owning user (D-144 as amended; the Secure Record business unit's
    /// named team when the communication sits there); when that owner, or the unit needed to rule out the Secure Record unit, cannot be read,
    /// nothing is written. Not a failure: logged at Warning (<see cref="DecisionRecordEvents.GateDecisionSkippedNoUnitTeam"/>) and counted on the
    /// SKIP counter (<c>ontology.writer.skips</c>, never <c>ontology.writer.failures</c>) under this tag.</summary>
    public const string GateSkippedNoUnitTeam = "gate_dr_skipped_no_unit_team";

    /// <summary>Task 149 (D-144 as amended, uac-r2 K2): the unfiled communication's owning user is DISABLED, so Dataverse would refuse the create
    /// (a retry meets the same condition and would dead-letter and page the writer-failures alert). Nothing is written; it is a skip, not a
    /// failure: Warning (<see cref="DecisionRecordEvents.GateDecisionSkippedOwnerDisabled"/>) and counted on <c>ontology.writer.skips</c>
    /// under this tag. It never falls through to a team.</summary>
    public const string GateSkippedOwnerDisabled = "gate_dr_skipped_owner_disabled";

    /// <summary>Task 149 (D-139): whether the gate decision's record already exists could not be checked (a Dataverse fault on the lookup), so
    /// nothing was written rather than risk a second record. A retry may succeed.</summary>
    public const string GateRecordLookupFailed = "decision_gate_lookup_failed";

    /// <summary>Task 149 (D-139): the gate decided but its Decision Record job could not be queued (a Service Bus fault or timeout), so no
    /// record will be written for that run. The gate's outcome and the RI action are unchanged.</summary>
    public const string GateEnqueueFailed = "decision_gate_enqueue_failed";

    public const string ReviewInvalid = "decision_review_invalid";
    public const string FactSnapshotMissing = "decision_fact_snapshot_missing";
    public const string RecordClassUnderivable = "decision_record_class_underivable";
    public const string CoreUnsupported = "decision_core_unsupported";
    public const string OwnerMissing = "decision_owner_missing";
    public const string OwnerRefused = "decision_owner_refused";
    public const string OwnerResolutionFailed = "decision_owner_resolution_failed";
    public const string CreateFailed = "decision_create_failed";
    public const string DataverseAccessDenied = "decision_dataverse_access_denied";
    public const string SecureOwnerMismatch = "decision_secure_owner_mismatch";

    /// <summary>Task 153 (D-139, D-145b): whether a condition-cleared closure's Decision Record already exists could not be checked (a
    /// Dataverse fault on the lookup), so nothing was written rather than risk a second record. The next pass retries.</summary>
    public const string ConditionClearedLookupFailed = "decision_cleared_lookup_failed";

    /// <summary>Task 153 (adversarial pass 1 F1): the closed Signal's subject no longer exists (the attribution read by id found no row), so
    /// the closure cannot be filed. Permanent: a counted skip (<see cref="DecisionRecordWriter.ConditionClearedSkipTag"/>), never retried.</summary>
    public const string ConditionClearedSubjectMissing = "decision_cleared_subject_missing";

    /// <summary>Task 142: the record's subject is a table the Decision Record has no subject lookup for (contract C1). No I/O.</summary>
    public const string SubjectUnsupported = "decision_subject_unsupported";

    /// <summary>Task 142: the filing (subject lookup and pair, or the core-ancestor stamp, contract C1/C2) could not be derived, so the
    /// record's place and the parents its owner is asked about are unknown. Nothing was written; a retry may succeed.</summary>
    public const string FilingFailed = "decision_filing_failed";

    /// <summary>Task 142 (adversarial pass 1 F1): the subject cannot be filed for a reason a retry does not change (its lineage names
    /// two different records of one core table, or it no longer exists). A refusal, not an outage.</summary>
    public const string SubjectUnfileable = "decision_subject_unfileable";

    /// <summary>ebilling-r1 task 074 (D-100): a read the billing entry needs before it writes faulted, so nothing was written: whether the
    /// decision's Decision Record already exists (the lookup, or the writer identity it is narrowed by; guessing "none" would risk a second
    /// record), the policy version it names, or (in the Finance recorder, before it calls this entry) the deciding user's linked contact. A
    /// retry may succeed.</summary>
    public const string BillingRecordLookupFailed = "decision_billing_lookup_failed";

    /// <summary>ebilling-r1 task 084h-1 (design 084h, ontology-r1 Q1): whether a per-record Procedure change's Decision Record already exists
    /// could not be checked (the lookup, or the writer identity it is narrowed by, faulted), so nothing was written: guessing "none" would
    /// risk a second record. A retry may succeed.</summary>
    public const string RecordProcedureLookupFailed = "decision_record_procedure_lookup_failed";

    /// <summary>spaarke-data-onboarding-r1 task 036c: whether an import batch approval's Decision Record already exists could not be
    /// checked (a Dataverse fault on the lookup). Nothing was written; a retry may succeed.</summary>
    public const string ImportBatchLookupFailed = "decision_import_batch_lookup_failed";

    /// <summary>spaarke-data-onboarding-r1 task 046: a read that a Don't Monitor decision needs (its earlier records, or the revision it is about)
    /// faulted. Nothing was written; a retry may succeed.</summary>
    public const string DontMonitorLookupFailed = "decision_dont_monitor_lookup_failed";

    /// <summary>spaarke-ip-module-r1 task 037a: whether a family wizard run's Decision Record already exists could not be checked (the lookup, or
    /// the writer identity it is narrowed by, faulted), or the run's derived record id is taken by a row that is not this writer's wizard record,
    /// so nothing was written. A retry may succeed.</summary>
    public const string IpFamilyWizardLookupFailed = "decision_ip_family_wizard_lookup_failed";

    /// <summary>Task 042b (D-169): a read or a grant of an unfiled communication's gate record participant share failed. Not a refusal: the
    /// record is written and owner-visible; nothing is shared beyond the communication's sharees (<see cref="GateDecisionRecordSharing"/>).</summary>
    public const string ParticipantShareFailed = "decision_participant_share_failed";

    /// <summary>Task 042b (D-169): the gate record of a communication an Office save filed could not be re-owned, read back, or have its
    /// shares revoked. The filing stands; a record not re-owned keeps its user owner and its participant shares (<see cref="GateDecisionRecordSharing"/>).</summary>
    public const string FilingReownFailed = "decision_filing_reown_failed";
}

/// <summary>
/// Task 142: the Decision Record's owner as <see cref="DecisionRecordWriter.ResolveOwnerAsync"/> resolved it before the commit's first
/// write, with the parents it was asked about. <see cref="DecisionRecordWriter.WriteAsync(DecisionRecordRequest, DecisionRecordOwner?, CancellationToken)"/>
/// uses the answer only when the record it files sits under exactly those parents; otherwise it asks again, so an owner is never applied
/// to a record filed somewhere the answer was not given for.
/// </summary>
/// <remarks>It also carries the FILING step 1f computed (<see cref="Filing"/>), so the write at step 5 applies it with no Dataverse
/// read: a catalog or stamp read that faults after the route has sent an email would leave a decision sent but not recorded.
/// Component justification (CLAUDE.md section 11). Existing: <see cref="RecordOwnerResolution"/> is the answer. Extension: it
/// carries no record of the question, and adding one there would change uac-r2's shared type for one caller. Cost of doing nothing: a
/// subject re-filed between the route's step 1f and its step 5 would get an owner resolved for parents it no longer has, and every
/// filing read would run again after the sends.</remarks>
public sealed class DecisionRecordOwner
{
    internal DecisionRecordOwner(
        RecordOwnerResolution resolution, IReadOnlyList<RecordOwnershipParent> parents, Guid? assignee, DecisionRecordFiling? filing = null,
        EntityReference? principal = null)
    {
        Principal = principal;
        Resolution = resolution ?? throw new ArgumentNullException(nameof(resolution));
        Parents = parents ?? throw new ArgumentNullException(nameof(parents));
        Assignee = assignee;
        Filing = filing;
    }

    /// <summary>The filing the answer was given for (null when none was computed with it).</summary>
    internal DecisionRecordFiling? Filing { get; }

    /// <summary>Task 149 / D-144 as amended: the owning USER of an unfiled gate communication, applied as the record's owner in place of a
    /// team (null for every other record, whose owner is the resolver's team).</summary>
    internal EntityReference? Principal { get; }

    /// <summary>The resolver's answer, as returned.</summary>
    public RecordOwnerResolution Resolution { get; }

    /// <summary>The parents the resolver was asked about, in order (the first is primary).</summary>
    internal IReadOnlyList<RecordOwnershipParent> Parents { get; }

    /// <summary>The D-134 assignee the answer may have been re-resolved for.</summary>
    internal Guid? Assignee { get; }

    /// <summary>True when this answer was given for exactly <paramref name="parents"/> and <paramref name="assignee"/>.</summary>
    internal bool Answers(IReadOnlyList<RecordOwnershipParent> parents, Guid? assignee) =>
        Assignee == assignee && Parents.SequenceEqual(parents);
}

/// <summary>spaarke-data-onboarding-r1 task 046: the core and the owner (with the filing) of a Don't Monitor decision's record, as
/// <see cref="DecisionRecordWriter.PreflightDontMonitorDecisionAsync"/> answered them before the flag is written.</summary>
/// <param name="Core">The one core; null when the record has none or more than one.</param>
/// <param name="Owner">The owner and the filing, applied as they are.</param>
public sealed record DontMonitorFiling(DecisionRecordCore? Core, DecisionRecordOwner Owner);

/// <summary>
/// What a budget revision is filed under. <c>CoreAncestorTaxonomy.IntermediateRootColumns</c> has no core for a revision: it has its budget's.
/// </summary>
/// <param name="BudgetId">The budget that the revision names.</param>
/// <param name="OwnMatterId">The matter that the revision names itself.</param>
/// <param name="Derived">The derivation of the budget; null without a budget.</param>
internal sealed record BudgetRevisionFiling(Guid? BudgetId, Guid? OwnMatterId, CoreAncestorResult? Derived)
{
    internal const string RevisionTable = "sprk_budgetrevision";
    internal const string BudgetTable = "sprk_budget";

    /// <summary>Reads the revision as the application and derives the stamps of its budget; null when the revision does not exist. A read that
    /// faults is thrown; a derivation that failed is in <see cref="Derived"/>.</summary>
    internal static async Task<BudgetRevisionFiling?> ReadAsync(
        Func<QueryExpression, CancellationToken, Task<EntityCollection>> read, CoreAncestorResolver coreAncestors, Guid revisionId,
        CoreAncestorIntent intent, CancellationToken ct)
    {
        var query = new QueryExpression(RevisionTable) { ColumnSet = new ColumnSet(BudgetTable, "sprk_matter"), TopCount = 1, NoLock = true };
        query.Criteria.AddCondition($"{RevisionTable}id", ConditionOperator.Equal, revisionId);
        if ((await read(query, ct).ConfigureAwait(false)).Entities.FirstOrDefault() is not { } revision)
        {
            return null;
        }

        var budget = revision.GetAttributeValue<EntityReference>(BudgetTable)?.Id;
        return new BudgetRevisionFiling(
            budget, revision.GetAttributeValue<EntityReference>("sprk_matter")?.Id,
            budget is { } id ? await coreAncestors.ResolveStampsAsync(BudgetTable, id, ct, intent).ConfigureAwait(false) : null);
    }
}

/// <summary>
/// Task 142: a Decision Record's filing under <paramref name="Subject"/> as computed once: the columns the shared regarding builder and
/// the core-ancestor stamp wrote (subject lookup, ADR-024 pair, <c>sprk_regarding{core}</c> stamps, inherited Access Permission), and
/// the cores the stamp derived (owner parents).
/// </summary>
internal sealed record DecisionRecordFiling(
    DecisionRecordRef Subject, IReadOnlyDictionary<string, object> Columns, IReadOnlyList<CoreAncestorStamp> DerivedCores);

/// <summary>Stable EventIds for the Decision Record writer (the 5030x range is the Signal side's).</summary>
public static class DecisionRecordEvents
{
    /// <summary>Error: the writer refused (nothing written), or the create failed. Properties: reason only, never fact values.</summary>
    public static readonly EventId WriteRefused = new(50310, nameof(WriteRefused));

    /// <summary>Error: a Secure-team create read back with another owner. The row exists (append-only except the live stamp columns, task 144 C2); uac-r2's reconcile corrects the owner.</summary>
    public static readonly EventId SecureOwnerMismatch = new(50311, nameof(SecureOwnerMismatch));

    /// <summary>Error (task 042): the communications gate decided but its Decision Record was NOT written (a refusal or a fault). The
    /// gate's outcome and the consumer's behaviour are unchanged. Properties: ids and the refusal reason only, never fact values.</summary>
    public static readonly EventId GateDecisionNotRecorded = new(50312, nameof(GateDecisionNotRecorded));

    /// <summary>Warning (task 149, D-144; replaces task 042's Information event of the same id): a gate decision about a communication that
    /// stands alone is not recorded because its owner, or its owning business unit (needed to rule out the Secure Record unit), cannot be read
    /// (<see cref="DecisionRecordRefusalReason.GateSkippedNoUnitTeam"/>). Ids and the resolver's refusal code only.</summary>
    public static readonly EventId GateDecisionSkippedNoUnitTeam = new(50313, nameof(GateDecisionSkippedNoUnitTeam));

    /// <summary>Warning (task 149, D-144 as amended, uac-r2 K2): a gate decision about an unfiled communication is not recorded because the
    /// communication's owning user is disabled (<see cref="DecisionRecordRefusalReason.GateSkippedOwnerDisabled"/>). Ids only.</summary>
    public static readonly EventId GateDecisionSkippedOwnerDisabled = new(50314, nameof(GateDecisionSkippedOwnerDisabled));

    /// <summary>Warning (task 153, adversarial pass 1 F1): a Do-lane condition-cleared closure is not recorded because its record can never be
    /// written (the subject no longer exists, cannot be filed or is not a table a record can be filed under). Counted on
    /// <c>ontology.writer.skips</c>, not retried. Ids and the reason only.</summary>
    public static readonly EventId ConditionClearedSkipped = new(50315, nameof(ConditionClearedSkipped));

    /// <summary>Warning (task 042b, D-169): an unfiled communication's gate record participant share could not be read or made. Ids only.</summary>
    public static readonly EventId ParticipantShareFailed = new(50316, nameof(ParticipantShareFailed));

    /// <summary>Warning (task 042b, D-169): a filed communication's gate record could not be re-owned, read back, or have its shares
    /// revoked. Ids only; the filing stands.</summary>
    public static readonly EventId FilingReownFailed = new(50317, nameof(FilingReownFailed));

    /// <summary>Error (spaarke-data-onboarding-r1 task 046): Don't Monitor was changed and its Decision Record was not written. Table, record id,
    /// request id, value and the refusal reason only, never the person or their reason.</summary>
    public static readonly EventId DontMonitorNotRecorded = new(50389, nameof(DontMonitorNotRecorded));

    /// <summary>Error (spaarke-data-onboarding-r1 task 046): a write of Don't Monitor was not answered or met another row version, so whether it landed is
    /// not known, and the request ended without a Decision Record. Table, record id, request id, value, the type of the fault and the end only, never
    /// the person or their reason.</summary>
    public static readonly EventId DontMonitorNotAnswered = new(50388, nameof(DontMonitorNotAnswered));
}

/// <summary>Thrown when the writer refuses a review. NOTHING was written. The commit route reports it and writes no record.</summary>
public sealed class DecisionRecordRefusedException : Exception
{
    /// <summary>One of <see cref="DecisionRecordRefusalReason"/>'s constants.</summary>
    public string Reason { get; }

    /// <summary>The ownership resolver's refusal code when <see cref="Reason"/> is owner_refused.</summary>
    public string? OwnerRefusalCode { get; }

    /// <summary>True only for the keyed "same decision id, same action code, other readable content" refusal (billing and Procedure entries,
    /// <c>AlreadyRecordedOrRefuse</c>). Typed so a caller never reads <see cref="Exception.Message"/> to tell it from the other
    /// <see cref="DecisionRecordRefusalReason.ReviewInvalid"/> refusals.</summary>
    public bool IsOtherContent { get; }

    /// <summary>Set only for a Don't Monitor decision that is refused because a record is filed under nothing, or is of a table that gives no
    /// answer: true for the record the decision is about, false for the one it belongs to.</summary>
    public bool? SubjectIsUnfiled { get; init; }

    public DecisionRecordRefusedException(
        string reason, string message, string? ownerRefusalCode = null, Exception? innerException = null, bool isOtherContent = false)
        : base(message, innerException)
    {
        Reason = reason;
        OwnerRefusalCode = ownerRefusalCode;
        IsOtherContent = isOtherContent;
    }
}

/// <summary>
/// Writes the ONE <c>sprk_decisionrecord</c> a review produces (append-only except the live stamp columns, task 144 C2) (task 040; spec FR-18, FR-19, FR-20, FR-22,
/// FR-50, FR-51; D-17, D-33, D-34, D-36, D-39).
/// </summary>
/// <remarks>
/// <para><b>Every human resolution writes one record, typed.</b> BR-1 was reversed: there is no lane carve-out. The class is
/// derived here from task 036's catalog and never from the client: Dismissal when nothing was taken and no Next step was
/// created; Judgement when any taken action or any Next step is Judgement; Routine otherwise. An action code the catalog does
/// not know is refused, never defaulted (the option set is closed).</para>
/// <para><b>Append-only except the live stamp columns (task 144, C2).</b> The core-ancestor restamper re-writes the record's
/// FR-26 stamp (<c>sprk_regarding{matter,project,workassignment,servicerequest}</c>) when its subject is re-filed and in the shared
/// step this writer runs after each create or committed transaction (#4948, <see cref="CoreAncestorAfterWriteRestamp"/>), and uac-r2's
/// reconcile re-owns it (both under the BFF's own identity); the decision context (D-34) is never written again. The writer only
/// ever calls <c>CreateAsync</c>. No human role and not this writer identity holds Write or Delete on the table, and this class
/// has no update path.</para>
/// <para><b>Ownership.</b> uac-r2's <see cref="IRecordOwnershipResolver"/> is asked with EVERY parent the record sits under: the
/// core record (if any), the record's own subject, every core its filing derives (task 142, contract C3) and the subject of every
/// Signal the record resolves (<see cref="DecisionRecordRequest.SignalSubjects"/>),
/// and its answer is used exactly as returned (D-39 / D-129: records are owned by teams, uac-r2 F1): the owning team is set in the
/// create (the Secure Record Owners team when ANY parent is secure, D-123, even when the core is an ordinary matter; otherwise the
/// team the resolver picks for the core's, or with no core the subject's, business unit). A refusal writes nothing and throws
/// <see cref="DecisionRecordRefusedException"/>; the writer never picks an owner, never keeps its own, and never sets
/// <c>owningbusinessunit</c>. The decider, an individual, is <c>sprk_assignedtointernal</c> (a contact), never <c>ownerid</c>.
/// D-134: a no-core review of a PERSONAL To Do whose parents are all ordinary is owned by its Assigned To user's business-unit
/// team instead (<see cref="DecisionRecordRequest.AssigneeSystemUserId"/>), still the resolver's answer; a secure parent wins.
/// The typed lineage lookup (<c>sprk_matter</c>, <c>sprk_project</c>,
/// <c>sprk_workassignment</c>) is read from uac-r2's <see cref="SecureChildLineage"/> entry for this table, not branched per
/// type; a service request has none and is recorded in the generic columns only.</para>
/// <para><b>Filing (task 142, child-record contract C1/C2/C3).</b> The record is filed under its subject
/// (<see cref="DecisionRecordRequest.ItemSubject"/>, else the core record): its one subject lookup and the regarding pair are written
/// by the shared regarding builder (<c>TodoRegardingBuilder.ApplySubjectLookupAndPairAsync</c>, D-133; an untyped pair is valid), and
/// THEN the core-ancestor stamp <c>sprk_regarding{matter,project,workassignment,servicerequest}</c> is derived from the same subject by
/// <see cref="CoreAncestorResolver"/> (K2: the builder's ADR-024 guard refuses a row that already carries a regarding lookup). Every
/// core the stamp derives is an owner parent too. A filing that cannot be derived refuses with nothing written.</para>
/// <para><b>Fact snapshot.</b> <c>sprk_factsnapshot</c> is mandatory: a review with no fact values is refused. The decider's role
/// and the "because" text sit in it beside the facts.</para>
/// <para><b>Privilege.</b> <see cref="DecisionRecordRequest.PrivilegeFlagged"/> is copied to <c>sprk_privilegeflagged</c> and
/// nothing reads it for a decision (ADR-015).</para>
/// <para><b>The Signal link is NOT made here.</b> The commit route (task 043, step 6) closes each resolved Signal and sets
/// <c>sprk_signal.sprk_decisionrecord</c> in the same update, in one place; this writer returns the record id and echoes the
/// resolved Signal ids (they are also stored in <c>sprk_steps</c>).</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> Existing: <see cref="SignalWriter"/> writes a different table
/// with a different lifecycle (create-or-reconcile, business-unit ownership). Extension: no; this table is create-only, one
/// row per review, with a derived class, and shares only the injected client and resolver. Cost of doing nothing: no durable
/// per-matter answer to why a decision was made (task 040 justification).</para>
/// </remarks>
public sealed class DecisionRecordWriter
{
    private const string Table = "sprk_decisionrecord";
    private const int ProposedActionMaxLength = 400;
    private const int NameMaxLength = 200;
    private const int ActionCodeMaxLength = 100;
    private const int GateTierMaxLength = 100;
    private const int ReasonMaxLength = 2000;
    // Live MaxLengths (sprk_decisionrecord): the fact snapshot 100000, the two JSON memos 1048576 (task 007). An oversize memo is
    // refused BEFORE any I/O: by the time a create would fail, 043 has already sent its emails.
    private const int FactSnapshotMaxLength = 100_000;
    private const int JsonMemoMaxLength = 1_048_576;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DictionaryKeyPolicy = null,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    /// <summary>
    /// The typed lineage column on this table for each core entity, read from uac-r2's lineage entry for
    /// <c>sprk_decisionrecord</c>. One data table; no per-type branch. A core entity absent here (the service request) has no
    /// typed column (D-36).
    /// </summary>
    /// <remarks>
    /// <para><b>The <c>Key == Value</c> typed-core rule (uac-r2 task 182, #1780).</b> The lineage entry maps each lookup COLUMN
    /// (key) to the root TABLE it points at (value). A lookup is kept here only when its target is a secure root AND its column
    /// name IS that root's logical name (<c>sprk_matter</c> → <c>sprk_matter</c>, <c>sprk_project</c> → <c>sprk_project</c>,
    /// <c>sprk_workassignment</c> → <c>sprk_workassignment</c>): that is the typed core column. The <c>sprk_regarding{core}</c>
    /// lookups the same entry lists (key ≠ value) are the filing and stamp columns: the shared regarding builder and
    /// <see cref="CoreAncestorResolver"/> write them (task 142, contract C1/C2), never this map.</para>
    /// <para><b>Never empty (#1780 K3).</b> The typed columns stay populated for new rows. <b>Task 145 decided: they are decision
    /// CONTEXT, not filing</b> (D-34): the core the decision was about, frozen with <c>sprk_corerecordid</c>, and kept as a lineage
    /// row because that core is one of the record's owner parents (the writer asks with it) and a record about a secure core belongs
    /// to that family (D-123). The filing is the subject lookup plus the live <c>sprk_regarding{core}</c> stamp, which follows the
    /// SUBJECT, so after a re-file it can name another core (144 review K1): a stamp never stands in for this column. No reader
    /// treats it as filing (<c>notes/task-145-matter-readers.md</c>). Pinned by <c>DecisionRecordWriterTests</c> (a missing root
    /// fails there with <c>KeyNotFoundException</c>).</para>
    /// </remarks>
    internal static readonly FrozenDictionary<string, string> LineageColumnByCoreEntity =
        SecureChildLineage.Children[Table].Lookups
            .Where(l => SecureChildLineage.Roots.Contains(l.Value) && l.Key == l.Value)
            .ToFrozenDictionary(l => l.Value, l => l.Key, StringComparer.OrdinalIgnoreCase);

    /// <summary>The Decision Record's subject lookups, by subject table: the shared regarding builder's own map for this host
    /// (task 141, D-133), never a copy. A subject whose table is not here cannot be filed (contract C1).</summary>
    private static readonly IReadOnlyDictionary<string, string> SubjectLookupByEntity =
        TodoRegardingBuilder.RegardingLookupsByHostTable[Table];

    private readonly OntologyWriterDataverseClient _writerClient;
    private readonly IRecordOwnershipResolver _ownership;
    private readonly CoreAncestorResolver _coreAncestors;
    private readonly CoreAncestorAfterWriteRestamp _restamp;
    private readonly IGenericEntityService _entities;
    /// <summary>The shared regarding builder (D-133), ONE for the writer's life so its <c>sprk_recordtype_ref</c> cache (answers only; a faulting
    /// read is never cached) is paid once per type across every record (ontology task 042, K2).</summary>
    private readonly TodoRegardingBuilder _regarding;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<DecisionRecordWriter> _logger;
    private readonly GateDecisionRecordSharing _participantShares;

    /// <param name="writerClient">The ontology writer identity: the record's ONLY create, and the secure-owner read-back.</param>
    /// <param name="ownership">uac-r2's owner resolver (contract C3).</param>
    /// <param name="coreAncestors">The core-ancestor stamp of the record's subject (contract C2), and the derived cores its owner is asked about.</param>
    /// <param name="entities">The shared sysadmin reader, used for ONE read only: whether a gate decision's record already exists (task 149,
    /// D-139). The writer identity cannot be assumed to see records owned by other teams, so the lookup is not made through it.</param>
    /// <param name="recordTypes">The <c>sprk_recordtype_ref</c> catalog the shared regarding builder types the pair from (task 141).</param>
    /// <param name="timeProvider">The decision time when the review gives none.</param>
    /// <param name="logger">Refusals and the secure-owner read-back.</param>
    /// <param name="participantShares">Task 042b (D-169): shares an unfiled communication's gate record, Read only, with the communication's
    /// internal sharees after the create (best-effort, never throws). Required (042b round 3, as uac-r2 required for its two consumers).</param>
    /// <param name="restamp">#4948: the shared step after a create or a committed transaction, on the BFF's own connection, never the writer identity's.</param>
    public DecisionRecordWriter(
        OntologyWriterDataverseClient writerClient,
        IRecordOwnershipResolver ownership,
        CoreAncestorResolver coreAncestors,
        IGenericEntityService entities,
        ICommunicationDataverseService recordTypes,
        TimeProvider timeProvider,
        ILogger<DecisionRecordWriter> logger,
        GateDecisionRecordSharing participantShares,
        CoreAncestorAfterWriteRestamp restamp)
    {
        _restamp = restamp ?? throw new ArgumentNullException(nameof(restamp));
        _participantShares = participantShares ?? throw new ArgumentNullException(nameof(participantShares));
        _writerClient = writerClient ?? throw new ArgumentNullException(nameof(writerClient));
        _ownership = ownership ?? throw new ArgumentNullException(nameof(ownership));
        _coreAncestors = coreAncestors ?? throw new ArgumentNullException(nameof(coreAncestors));
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _regarding = new TodoRegardingBuilder(
            recordTypes ?? throw new ArgumentNullException(nameof(recordTypes)), _coreAncestors, logger ?? throw new ArgumentNullException(nameof(logger)));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    // ── ebilling-r1 task 084h-5 (EB-D-247; ontology-r1 option 1): a derived primary id for every keyed Decision Record ──────────────

    /// <summary>The keyed entry points: each has ONE idempotency key per decision (<see cref="GateDecisionKey"/>,
    /// <see cref="ConditionClearedRecordKey"/>, <see cref="BillingDecisionKey"/>, <see cref="RecordProcedureDecisionKey"/>). The review path
    /// (<see cref="WriteAsync(DecisionRecordRequest, CancellationToken)"/>) is not one: its review id is chosen by the client.</summary>
    internal enum KeyedEntry
    {
        Gate,
        ConditionCleared,
        Billing,
        RecordProcedure,
        ImportBatch,
        MatchConfirmation,
        DontMonitor,
        ImportBatchDontMonitor,
    }

    /// <summary>
    /// Task 084h-5: the keyed entry points that create their record with <see cref="DecisionRecordIdOf"/> as its primary id, so a second
    /// concurrent create of the same decision is refused by Dataverse (<see cref="IsDuplicateRecord"/>) and answered as the existing
    /// already-recorded case. One line per entry point: removing a line returns that entry to a random id (today's behaviour) with no other
    /// edit. Condition-cleared and Procedure are on; the gate and billing are off (owner option B, EB-D-251), so their records keep random ids and their duplicates stay guarded by the lock and lookup.
    /// </summary>
    internal static readonly FrozenSet<KeyedEntry> DerivedRecordIdEntriesByDefault = new[]
    {
        KeyedEntry.ConditionCleared,
        KeyedEntry.RecordProcedure,
        // spaarke-data-onboarding-r1 task 036c: a batch approval is one record per (batch, report, version, policy), whoever retries.
        KeyedEntry.ImportBatch,
        // spaarke-data-onboarding-r1 task 034: a confirmed pair is one record per (batch, pair, hash, person).
        KeyedEntry.MatchConfirmation,
        // spaarke-data-onboarding-r1 task 046: a Don't Monitor decision is one record per (record, request id).
        KeyedEntry.DontMonitor,
        // spaarke-data-onboarding-r1 task 044: what a batch created with Don't Monitor is one record per (batch, trigger policy hash).
        KeyedEntry.ImportBatchDontMonitor,
    }.ToFrozenSet();

    /// <summary>Task 084h-5: the entry points this writer creates with a derived record id; <see cref="DerivedRecordIdEntriesByDefault"/> in
    /// production. A test seam only (set at construction, never changed after).</summary>
    internal IReadOnlySet<KeyedEntry> DerivedRecordIdEntries { get; init; } = DerivedRecordIdEntriesByDefault;

    /// <summary>
    /// Task 084h-5: THE derivation of a keyed Decision Record's primary id from its idempotency key, and from nothing else (never the action
    /// code, so one key is one record whatever the code). The first 16 bytes of the SHA-256 of the key under its own prefix, the scheme every
    /// key in this file uses (<see cref="GateDecisionKey.IdOf"/>); never the raw key. Every keyed entry point gets its id here and nowhere
    /// else, so a change of derivation is a change to this one function. Nothing finds a record by this id (the <c>sprk_steps</c> lookup
    /// stays first and a refused create re-runs it), so a changed derivation leaves existing rows found as before.
    /// </summary>
    internal static Guid DecisionRecordIdOf(Guid key) => DecisionRecordRow.DecisionRecordIdOf(key);

    /// <summary>Task 084h-5: the primary id <paramref name="entry"/> creates its record with for <paramref name="key"/>, or null (a random id,
    /// chosen by Dataverse) when the entry is not in <see cref="DerivedRecordIdEntries"/>.</summary>
    private Guid? RecordIdFor(KeyedEntry entry, Guid key) => DerivedRecordIdEntries.Contains(entry) ? DecisionRecordIdOf(key) : null;

    /// <summary>
    /// Task 084h-5: <see cref="CreateAsync"/> was refused because a record with the derived primary id already exists (a concurrent attempt
    /// of the same decision created it first). Private, and thrown only for a plan with <see cref="Plan.RecordId"/> set: every keyed entry
    /// point catches it around its one create call, re-runs its own "already recorded" lookup and applies that lookup's rules, so it never
    /// leaves the writer. Nothing was written by this attempt.
    /// </summary>
    private sealed class DerivedRecordIdTakenException(
        Exception inner, Guid derivedId, Func<Guid, Task> restampAfterCreate, Func<Guid, Task> shareParticipants)
        : Exception("A Decision Record with this decision's derived id already exists.", inner)
    {
        /// <summary>The primary id this call tried to create the record with.</summary>
        internal Guid DerivedId { get; } = derivedId;

        /// <summary>#4948: the after-create step the create path would have run for this call, given the record id.</summary>
        internal Func<Guid, Task> RestampAfterCreate { get; } = restampAfterCreate;

        /// <summary>The participant share the create path would have run for this call (owner and principal as <see cref="CreateAsync"/>
        /// computed them), given the record id to share.</summary>
        internal Func<Guid, Task> ShareParticipants { get; } = shareParticipants;
    }

    /// <summary>Task 084h-5 review F1: a duplicate-path answer of AlreadyRecorded for the record with this call's own derived id means the
    /// create committed and the SDK's internal retry was refused, so what the create path runs after its create runs now, in the same
    /// order: the after-create step (#4948), then the share (neither throws; a second run is harmless). A stored record with any other id is
    /// another attempt's or an older row, finished by whoever created it: nothing runs. The secure-owner read-back stays skipped on this path.</summary>
    private static async Task FinishIfThisCallsRecordAsync(DerivedRecordIdTakenException taken, Guid storedId)
    {
        if (storedId != taken.DerivedId)
        {
            return;
        }

        await taken.RestampAfterCreate(storedId).ConfigureAwait(false);
        await taken.ShareParticipants(storedId).ConfigureAwait(false);
    }

    /// <summary>Task 084h-5: the refusal when the derived id is taken but the entry's own lookup does not find this decision's record (so the
    /// lookup's rules cannot answer it). The entry's lookup-failed reason: nothing was written, and a retry runs the lookup again. Never
    /// <see cref="DecisionRecordRefusalReason.CreateFailed"/>.</summary>
    private static DecisionRecordRefusedException DerivedRecordIdNotAnswered(string lookupFailedReason, DerivedRecordIdTakenException taken) =>
        new(lookupFailedReason,
            "This decision's Decision Record id is already taken, but its record is not found by the lookup, so nothing was written.",
            innerException: taken.InnerException);

    /// <summary>Writes the review's one Decision Record.</summary>
    /// <exception cref="DecisionRecordRefusedException">The ONLY exception this writer throws (other than cancellation): the
    /// review is invalid or too large for its columns, has no fact snapshot, cannot be typed from the catalog, has no subject the
    /// record can be filed under, could not be filed, or its owner was refused (nothing was written); or the Dataverse create failed
    /// (<see cref="DecisionRecordRefusalReason.CreateFailed"/>, or <see cref="DecisionRecordRefusalReason.DataverseAccessDenied"/> for a
    /// privilege fault; the inner exception is kept, and after a timeout the row may exist).</exception>
    /// <exception cref="OperationCanceledException">The caller cancelled.</exception>
    public Task<DecisionRecordWriteResult> WriteAsync(DecisionRecordRequest request, CancellationToken ct = default) =>
        WriteAsync(request, resolvedOwner: null, ct);

    /// <summary>Writes the review's one Decision Record with an owner already resolved by <see cref="ResolveOwnerAsync"/>
    /// (null: resolve it here). The handed-in answer is used only when the record is filed under exactly the parents it was given
    /// for; otherwise the owner is asked again. Same exceptions as <see cref="WriteAsync(DecisionRecordRequest, CancellationToken)"/>.</summary>
    public async Task<DecisionRecordWriteResult> WriteAsync(DecisionRecordRequest request, DecisionRecordOwner? resolvedOwner, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);

        try
        {
            return await CreateAsync(request, Validate(request), resolvedOwner, ct).ConfigureAwait(false);
        }
        catch (DecisionRecordRefusedException ex)
        {
            LogRefusal(request.ReviewId, ex);
            throw;
        }
    }

    /// <summary>
    /// Task 042 (FR-23; main-session decision "A+C"): writes the ONE Decision Record of an automated communications-gate decision, on
    /// the authorize path AND the deny path. It is an additive entry point: <see cref="WriteAsync(DecisionRecordRequest, CancellationToken)"/>
    /// and the review shape are unchanged, and everything below the request is the SAME code: <see cref="Content"/> (so the D-34
    /// context columns still have one writer), <see cref="FiledAndOwnedAsync"/> (the communication filed through the shared regarding
    /// builder, the core-ancestor stamp, uac-r2's owner answer over EVERY parent, secure-if-any) and the one <see cref="CreateAsync"/>.
    /// </summary>
    /// <remarks>
    /// <para><b>Closed field semantics.</b> Class: always Judgement, set here (owner, D-17 amendment), not derived from the catalog.
    /// Outcome: Authorized or Denied from <see cref="GateDecisionRecordRequest.Authorize"/>. <c>sprk_action</c> is never set and
    /// <c>sprk_actioncode</c> is null on a deny (FR-01); on an authorize it is the gate's proposed action as free text (never added to
    /// <see cref="DecisionActionCatalog"/>). <c>sprk_confirmedby</c>, <c>sprk_policyversion</c>, <c>sprk_gatetier</c>, <c>sprk_gatesessionid</c>
    /// and <c>sprk_assignedtointernal</c> are null: no human decided (D-129: never the BFF identity or an owner), the gate's rules are
    /// <c>sprk_communicationrule</c> rows (the matched rule id and priority are in the fact snapshot), and no SessionGate exists in
    /// enrichment (the correlation id is in the fact snapshot). No Signal is resolved, and none is linked.</para>
    /// <para><b>The core record (D-34, D-37).</b> Derived from the communication by <see cref="CoreAncestorResolver"/>, never read off its
    /// row: one stamp is the core; several are decided by the record it is DIRECTLY filed under, then matter over project. A tie that
    /// neither decides is NOT a reason to lose the decision: the record is written without the core pair and typed lineage lookup, and
    /// the filing stamps (which name every matter and project) still make it queryable per matter and per project; every one is an owner
    /// parent. The communication is also an owner parent, so a secure matter, project or work assignment above it makes the record a
    /// secure child (D-33, D-123).</para>
    /// </remarks>
    /// <exception cref="DecisionRecordRefusedException">The same single exception type as <see cref="WriteAsync(DecisionRecordRequest, CancellationToken)"/>:
    /// the request is invalid, the communication cannot be filed, the owner was refused, or the create failed. Nothing was written (after
    /// a timeout the row may exist).</exception>
    /// <exception cref="OperationCanceledException">The caller cancelled.</exception>
    public async Task<DecisionRecordWriteResult> WriteGateDecisionAsync(GateDecisionRecordRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        try
        {
            var plan = ValidateGate(request);

            // Task 149 (D-139): ONE record per (communication, outcome). The record's key is deterministic from those two values (never the
            // per-run EvaluationId) and is stored where every record already carries its review id (sprk_steps.reviewId), so a repeat -- an
            // enrichment retry, a redelivered job, a second job for the same decision -- finds the record and writes nothing.
            var decisionKey = GateDecisionKey.IdOf(request.CommunicationId, request.Authorize);
            if (await FindGateRecordAsync(request.CommunicationId, decisionKey, ct).ConfigureAwait(false) is { } existing)
            {
                return AlreadyRecorded(existing);
            }

            var (core, derived) = await ResolveGateCoreAsync(request, ct).ConfigureAwait(false);
            // The review shape the shared builders read: no confirmer, no policy version, no Signal (Guid.Empty and [] mean "none").
            var review = new DecisionRecordRequest(
                ReviewId: decisionKey,
                PolicyVersionId: Guid.Empty,
                Core: core,
                ItemSubject: new DecisionRecordRef(GateSubjectEntity, request.CommunicationId),
                ConfirmedByUserId: Guid.Empty,
                DecidedOn: request.DecidedOn,
                Steps: plan.Steps.Select(s => s.Step).ToList(),
                FollowOns: [],
                GateTier: null,
                ResolvedSignalIds: [],
                FactValues: request.Facts,
                DeciderRole: GateDeciderRole,
                Because: request.Reason,
                Reason: request.Reason,
                Denied: !request.Authorize,
                PrivilegeFlagged: request.PrivilegeFlagged);
            try
            {
                return await CreateAsync(
                        review,
                        plan with { AlreadyDerived = derived, RecordId = RecordIdFor(KeyedEntry.Gate, decisionKey) },
                        resolvedOwner: null,
                        ct)
                    .ConfigureAwait(false);
            }
            catch (DerivedRecordIdTakenException taken)
            {
                // Task 084h-5: a concurrent attempt of this decision created the record first. The same lookup and the same answer as above.
                if (await FindGateRecordAsync(request.CommunicationId, decisionKey, ct).ConfigureAwait(false) is { } stored)
                {
                    await FinishIfThisCallsRecordAsync(taken, stored).ConfigureAwait(false);
                    return AlreadyRecorded(stored);
                }

                throw DerivedRecordIdNotAnswered(DecisionRecordRefusalReason.GateRecordLookupFailed, taken);
            }
        }
        catch (DecisionRecordRefusedException ex)
        {
            LogRefusal(request.EvaluationId, ex);
            throw;
        }

        DecisionRecordWriteResult AlreadyRecorded(Guid existing)
        {
            _logger.LogInformation(
                "Gate decision {EvaluationId} already recorded as Decision Record {RecordId} (outcome {Outcome}); nothing written.",
                request.EvaluationId, existing, request.Authorize ? "Authorized" : "Denied");
            return new DecisionRecordWriteResult(existing, RecordedDecisionClass.Judgement, [])
            {
                AlreadyRecorded = true,
            };
        }
    }

    /// <summary>
    /// Task 149 (D-139): the Decision Record already written for this gate decision, or null. Narrowed by the communication's regarding
    /// lookup (the indexed column the writer files the record under, so Dataverse never scans every record's <c>sprk_steps</c> memo), then
    /// by the decision key stored in <c>sprk_steps</c> -- the lookup <c>DecisionCommitService</c> already makes for a review id -- and only among
    /// records with no <c>sprk_confirmedby</c> (a gate record has none; a human review's always does, so a client-chosen review id equal to the
    /// key cannot hide the gate's record). Read through
    /// the shared sysadmin reader, so a record owned by any team (a business-unit or secure team) is found.
    /// </summary>
    /// <exception cref="DecisionRecordRefusedException"><see cref="DecisionRecordRefusalReason.GateRecordLookupFailed"/>: the lookup faulted.
    /// Nothing is written then: guessing "none" would risk a second record, and a retry may succeed.</exception>
    private async Task<Guid?> FindGateRecordAsync(Guid communicationId, Guid decisionKey, CancellationToken ct)
    {
        try
        {
            var query = new QueryExpression(Table)
            {
                ColumnSet = new ColumnSet(false),
                TopCount = 1,
                NoLock = true,
            };
            query.Criteria.AddCondition(SubjectLookupByEntity[GateSubjectEntity], ConditionOperator.Equal, communicationId);
            query.Criteria.AddCondition("sprk_steps", ConditionOperator.Like, $"%\"reviewId\":\"{decisionKey:D}\"%");
            // A gate record never sets sprk_confirmedby; a human review's record always does. A review commit can carry a client-chosen
            // review id equal to this key, so without this condition it would count as the gate record and the gate's record would never be written.
            query.Criteria.AddCondition("sprk_confirmedby", ConditionOperator.Null);
            // Task 153 (adversarial pass 2 F1): and only a record the writer itself created. A Console user may create a Decision Record
            // (Deep create) carrying this key and no confirmer; without this condition it would stop the gate's record being written.
            // Task 223 (DI-144): the one rule, WriterCreatedRecord (createdby the writer AND createdonbehalfby empty).
            WriterCreatedRecord.AddConditions(query.Criteria, await WriterUserIdAsync(ct).ConfigureAwait(false));
            var rows = await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
            return rows?.Entities?.FirstOrDefault() is { } row && row.Id != Guid.Empty ? row.Id : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            throw new DecisionRecordRefusedException(
                DecisionRecordRefusalReason.GateRecordLookupFailed,
                "Whether the gate decision's Decision Record already exists could not be checked, so nothing was written.",
                innerException: ex);
        }
    }

    /// <summary>The table a gate decision's Decision Record is filed under.</summary>
    private const string GateSubjectEntity = "sprk_communication";

    /// <summary>Task 153 (adversarial pass 2 F1): the column Dataverse stamps with the identity that created a row.</summary>
    internal const string CreatedByColumn = DecisionRecordRow.CreatedByColumn;

    /// <summary>
    /// Task 153 (adversarial pass 2 F1): the ontology writer's own <c>systemuserid</c> (WhoAmI on its dedicated connection, cached by
    /// <see cref="OntologyWriterDataverseClient.GetWriterUserIdAsync"/>). The writer creates every Decision Record through that connection
    /// with no impersonation, so it is the <c>createdby</c> of every record it wrote; a row a person created is never the writer's. A fault
    /// propagates: the lookups that use it then refuse (fail closed) rather than match on anything weaker.
    /// </summary>
    internal Task<Guid> WriterUserIdAsync(CancellationToken ct) => _writerClient.GetWriterUserIdAsync(ct);

    /// <summary>The decider recorded in the fact snapshot for a gate decision: a system, not a person.</summary>
    private const string GateDeciderRole = "automated: communications policy gate";

    private const int AuthorizedOutcome = 100000000;
    private const int DeniedOutcome = 100000001;

    /// <summary>
    /// Task 153 (D-145b): writes the ONE Routine Decision Record of a Do-lane Signal the nightly pass closed as ConditionCleared: the item's
    /// work was done outside the decision route (a colleague completed the To Do on its form, recorded the response). An additive entry
    /// point beside <see cref="WriteGateDecisionAsync"/>: below the request it is the SAME code, <see cref="Content"/> (D-34 context),
    /// <see cref="FiledAndOwnedAsync"/> (filed under the Signal's subject through the shared regarding builder, the core-ancestor stamp, uac-r2's
    /// owner answer over EVERY parent, secure-if-any, D-134's assignee for a personal To Do) and the one <see cref="CreateAsync"/>.
    /// </summary>
    /// <remarks>
    /// <para><b>Closed field semantics.</b> Class Routine, outcome Authorized (the work was done), one taken step <c>condition-cleared</c>
    /// (not a catalog action: <c>sprk_action</c> stays null), the Signal's policy version and core copied (D-34), the Signal named in
    /// <c>sprk_steps.resolvedSignalIds</c>. <b>Attribution, best effort (D-145b, D-129)</b>: <c>sprk_confirmedby</c> is the user in the
    /// subject's <c>modifiedby</c>, read here by the closing pass, ONLY when that user is a person (enabled, interactive, not an application
    /// user such as the Spaarke service identity, not flagged external: the one eligibility rule,
    /// <c>InternalShareEndpoints.ClassifyEligibility</c>) AND the change falls while the Signal was open (after it was raised, not after it
    /// was closed). Otherwise, or when the read fails, the record is still written, with <c>sprk_confirmedby</c> null and a reason saying the
    /// person is unknown and why. Never the assignee, never the owner: nobody is guessed.</para>
    /// <para><b>One record per closure (D-139).</b> Keyed by <see cref="ConditionClearedRecordKey"/> (Signal, episode), stored as the review
    /// id in <c>sprk_steps</c> and looked up first, so a re-run of the pass writes nothing new and a failed write is retried on the next pass.
    /// The gate's lookup cannot match this record: it is filed under a communication and keyed <c>gate-dr-</c>.</para>
    /// </remarks>
    /// <exception cref="DecisionRecordRefusedException">The only exception type (besides cancellation): the lookup faulted
    /// (<see cref="DecisionRecordRefusalReason.ConditionClearedLookupFailed"/>), the subject cannot be filed, the owner was refused, or the
    /// create failed. Logged and metered on <c>ontology.writer.failures</c> here; a permanent refusal (the subject no longer exists, cannot be
    /// filed or is unsupported: <see cref="ConditionClearedSkipTag"/>) is logged at Warning and metered on <c>ontology.writer.skips</c>
    /// instead.</exception>
    public async Task<DecisionRecordWriteResult> WriteConditionClearedAsync(ConditionClearedRecordRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var key = ConditionClearedRecordKey.IdOf(request.SignalId, request.Episode);

        try
        {
            var plan = ValidateConditionCleared(request);
            if (await FindConditionClearedRecordAsync(request.Subject, key, ct).ConfigureAwait(false) is { } existing)
            {
                return AlreadyRecorded(existing);
            }

            var (person, unknownWhy, changedOn) = await ReadChangedByAsync(request, ct).ConfigureAwait(false);
            var subjectLabel = request.Subject.Entity;
            var reason = person is not null
                ? $"condition_cleared - The {subjectLabel} was changed and the item's condition no longer holds; Confirmed By is the person who last changed it before the nightly pass closed the item."
                : $"condition_cleared_person_unknown - The item's condition no longer holds, but the person who changed the {subjectLabel} is unknown ({unknownWhy}).";
            var facts = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["signalId"] = request.SignalId.ToString("D", CultureInfo.InvariantCulture),
                ["episode"] = request.Episode,
                ["policyCode"] = request.PolicyCode,
                ["subjectEntity"] = request.Subject.Entity,
                ["subjectId"] = request.Subject.Id.ToString("D", CultureInfo.InvariantCulture),
                ["resolution"] = "ConditionCleared",
                ["closedOn"] = request.ClosedOn,
                ["changedOn"] = changedOn,
                ["attribution"] = person is not null ? "modifiedby" : "unknown",
                ["attributionUnknownReason"] = unknownWhy,
            };

            var review = new DecisionRecordRequest(
                ReviewId: key,
                PolicyVersionId: request.PolicyVersionId,
                Core: request.Core,
                ItemSubject: request.Subject,
                ConfirmedByUserId: person ?? Guid.Empty,
                DecidedOn: new DateTimeOffset(DateTime.SpecifyKind(request.ClosedOn, DateTimeKind.Utc)),
                Steps: plan.Steps.Select(s => s.Step).ToList(),
                FollowOns: [],
                GateTier: null,
                ResolvedSignalIds: [request.SignalId],
                FactValues: facts,
                DeciderRole: ConditionClearedDeciderRole,
                Because: null,
                Reason: reason,
                PrivilegeFlagged: request.PrivilegeFlagged,
                SignalSubjects: [request.Subject],
                AssigneeSystemUserId: request.AssigneeSystemUserId);
            DecisionRecordWriteResult written;
            try
            {
                written = await CreateAsync(review, plan with { RecordId = RecordIdFor(KeyedEntry.ConditionCleared, key) }, resolvedOwner: null, ct)
                    .ConfigureAwait(false);
            }
            catch (DerivedRecordIdTakenException taken)
            {
                // Task 084h-5: a concurrent attempt of this closure created the record first. The same lookup and the same answer as above.
                if (await FindConditionClearedRecordAsync(request.Subject, key, ct).ConfigureAwait(false) is { } stored)
                {
                    await FinishIfThisCallsRecordAsync(taken, stored.Id).ConfigureAwait(false);
                    return AlreadyRecorded(stored);
                }

                throw DerivedRecordIdNotAnswered(DecisionRecordRefusalReason.ConditionClearedLookupFailed, taken);
            }

            return written with { ConfirmedByUserId = person };
        }
        catch (DecisionRecordRefusedException ex) when (ConditionClearedSkipTag(ex.Reason) is { } skip)
        {
            // Adversarial pass 1 F1: a record that can never be written (the subject is gone, cannot be filed, or is not a filing table) is
            // a counted SKIP, never ontology.writer.failures (which pages). Warning, so an operator can see the unrecorded closure.
            _logger.LogWarning(DecisionRecordEvents.ConditionClearedSkipped,
                "Signal {SignalId} (episode {Episode}): its condition-cleared closure cannot be recorded (reason={Reason}); nothing was written and it is not retried.",
                request.SignalId, request.Episode, skip);
            OntologyWriterTelemetry.RecordSkip(skip);
            throw;
        }
        catch (DecisionRecordRefusedException ex)
        {
            LogRefusal(key, ex);
            throw;
        }

        DecisionRecordWriteResult AlreadyRecorded((Guid Id, Guid? ConfirmedBy) existing)
        {
            _logger.LogInformation(
                "Signal {SignalId} (episode {Episode}): its condition-cleared closure is already recorded as Decision Record {RecordId}; nothing written.",
                request.SignalId, request.Episode, existing.Id);
            return new DecisionRecordWriteResult(existing.Id, RecordedDecisionClass.Routine, [request.SignalId])
            {
                AlreadyRecorded = true,
                ConfirmedByUserId = existing.ConfirmedBy,
            };
        }
    }

    /// <summary>
    /// Task 153 (adversarial pass 1 F1): the <c>ontology.writer.skips</c> tag of a <see cref="WriteConditionClearedAsync"/> refusal that is
    /// permanent (a retry is refused the same way), or null for a refusal a later pass can still succeed at. The writer meters the skip; the
    /// job counts it and does not retry it.
    /// </summary>
    internal static string? ConditionClearedSkipTag(string reason) => reason switch
    {
        DecisionRecordRefusalReason.ConditionClearedSubjectMissing => OntologyWriterFailureReason.ClosureRecordSkippedSubjectMissing,
        DecisionRecordRefusalReason.SubjectUnfileable => OntologyWriterFailureReason.ClosureRecordSkippedSubjectUnfileable,
        DecisionRecordRefusalReason.SubjectUnsupported => OntologyWriterFailureReason.ClosureRecordSkippedSubjectUnsupported,
        _ => null,
    };

    /// <summary>
    /// Task 153 (adversarial pass 1 F2): true when a Decision Record's <c>sprk_steps</c> is the condition-cleared record of this Signal and
    /// episode: the same two tests <see cref="FindConditionClearedRecordAsync"/> makes in Dataverse (the key as the review id, and the step
    /// code only this entry point writes). The job uses it on a closed Signal's link, so a closure already linked to its record is not retried.
    /// </summary>
    internal static bool IsConditionClearedRecordFor(string? steps, Guid signalId, int episode) =>
        steps is not null
        && steps.Contains($"\"reviewId\":\"{ConditionClearedRecordKey.IdOf(signalId, episode):D}\"", StringComparison.Ordinal)
        && steps.Contains($"\"code\":\"{ConditionClearedStepCode}\"", StringComparison.Ordinal);

    /// <summary>
    /// Task 153 (uac-r2 re-check K2): THE rule for whether a review's record leaves its Signals open: something was done (an action taken or a
    /// Next step created) and none of the taken actions resolves the Signal (the catalog's <see cref="DecisionActionDefinition.ResolvesSignal"/>;
    /// D-119's budget inquiry, D-128 Q18's Do-lane reminder, or a review that only created Next steps). <c>DecisionCommitService</c>'s
    /// <c>RecordedResolution</c> (InquirySent) and <see cref="IsNonResolvingReviewRecord"/> (the job's retry) both derive from it, so a record
    /// the commit leaves a Signal Acknowledged and linked to is the same record the closure retry may replace.
    /// </summary>
    internal static bool LeavesSignalOpen(IReadOnlyCollection<string> takenCodes, int followOnCount) =>
        (takenCodes.Count > 0 || followOnCount > 0)
        && !takenCodes.Any(code => DecisionActionCatalog.TryGet(code, out var definition) && definition.ResolvesSignal);

    /// <summary>
    /// Task 153 (adversarial pass 2; uac-r2 re-check K2): true when a Decision Record (its <c>sprk_steps</c> and <c>sprk_followons</c>) is one
    /// that <see cref="LeavesSignalOpen"/> says leaves the item open: the record a review leaves the Signal Acknowledged and linked to
    /// (<c>DecisionCommitService</c>'s InquirySent). Only such a record's link is the one a condition-cleared closure's record replaces on a
    /// retry. Narrower than the commit's rule in one respect: a taken code the catalog does not know makes it false (such a record is no D-128
    /// link; the job logs and meters the drop). Unreadable steps or follow-ons are false.
    /// </summary>
    internal static bool IsNonResolvingReviewRecord(string? steps, string? followOns)
    {
        if (string.IsNullOrWhiteSpace(steps)) return false;
        try
        {
            using var document = JsonDocument.Parse(steps);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("steps", out var list)
                || list.ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            var taken = new List<string>();
            foreach (var step in list.EnumerateArray())
            {
                if (step.ValueKind != JsonValueKind.Object
                    || !step.TryGetProperty("taken", out var isTaken) || isTaken.ValueKind != JsonValueKind.True)
                {
                    continue;
                }

                var code = step.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
                if (!DecisionActionCatalog.TryGet(code, out _)) return false;
                taken.Add(code!);
            }

            var followOnCount = 0;
            if (!string.IsNullOrWhiteSpace(followOns))
            {
                using var next = JsonDocument.Parse(followOns);
                if (next.RootElement.ValueKind != JsonValueKind.Array) return false;
                followOnCount = next.RootElement.GetArrayLength();
            }

            return LeavesSignalOpen(taken, followOnCount);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>Task 153: the one step of a condition-cleared record. Not a catalog code (a review can never carry it: <see cref="Validate"/>
    /// refuses any code the catalog does not know), so the lookup below can require it. No '_' or '%' (it is matched with LIKE).</summary>
    internal const string ConditionClearedStepCode = "condition-cleared";

    /// <summary>The decider recorded in the fact snapshot for a condition-cleared closure: the nightly pass, not a person.</summary>
    private const string ConditionClearedDeciderRole = "automated: nightly pass (condition cleared)";

    /// <summary>The alias of the modifying user's <c>systemuser</c> link in <see cref="ReadChangedByAsync"/>.</summary>
    private const string ChangedByAlias = "changedby";

    /// <summary>Task 153: the condition-cleared request's checks, with no I/O, and the plan its record is built from.</summary>
    private static Plan ValidateConditionCleared(ConditionClearedRecordRequest r)
    {
        static DecisionRecordRefusedException Invalid(string message) => new(DecisionRecordRefusalReason.ReviewInvalid, message);

        if (r.SignalId == Guid.Empty) throw Invalid("SignalId is required.");
        if (r.Episode < 1) throw Invalid("Episode must be 1 or more.");
        if (r.Subject is null || string.IsNullOrWhiteSpace(r.Subject.Entity) || r.Subject.Id == Guid.Empty) throw Invalid("Subject is required.");
        if (!SubjectLookupByEntity.ContainsKey(r.Subject.Entity))
        {
            throw new DecisionRecordRefusedException(
                DecisionRecordRefusalReason.SubjectUnsupported,
                "The closed Signal's subject is not a record a Decision Record can be filed under; nothing was written.");
        }

        var definition = new DecisionActionDefinition(
            ConditionClearedStepCode, "Done outside the decision route (condition cleared)", PlanLane: null, IsNextStep: false, WorkType: null,
            Parameters: [], EffectLines: [], Excludes: [], DecisionRecordClass.Routine);
        var step = new DecisionRecordStep(ConditionClearedStepCode, Taken: true, Values: null, Outcome: "ConditionCleared");
        var steps = new List<(DecisionRecordStep Step, DecisionActionDefinition Def)> { (step, definition) };

        return new Plan(
            RecordedDecisionClass.Routine,
            AuthorizedOutcome,
            steps,
            steps,
            Name: $"{RecordedDecisionClass.Routine}: condition cleared",
            NoRequester: true);
    }

    /// <summary>
    /// Task 153 (D-139): the condition-cleared record already written for this key, with its <c>sprk_confirmedby</c>, or null. Narrowed by the
    /// subject's regarding lookup (indexed), then by the key in <c>sprk_steps</c> and by the step code only this entry point writes (a review's
    /// record cannot carry it, so a client-chosen review id equal to the key cannot hide this record), and only among records the writer itself
    /// created (<c>createdby</c>, adversarial pass 2 F1: a user's row carrying the key and the code is not this record). Read through the shared
    /// sysadmin reader, so a record owned by any team is found (a re-owned record keeps its <c>createdby</c>).
    /// </summary>
    /// <exception cref="DecisionRecordRefusedException"><see cref="DecisionRecordRefusalReason.ConditionClearedLookupFailed"/>: the lookup
    /// faulted. Nothing is written: guessing "none" would risk a second record; the next pass retries.</exception>
    private async Task<(Guid Id, Guid? ConfirmedBy)?> FindConditionClearedRecordAsync(DecisionRecordRef subject, Guid key, CancellationToken ct)
    {
        try
        {
            var query = new QueryExpression(Table)
            {
                ColumnSet = new ColumnSet("sprk_confirmedby"),
                TopCount = 1,
                NoLock = true,
            };
            query.Criteria.AddCondition(SubjectLookupByEntity[subject.Entity], ConditionOperator.Equal, subject.Id);
            query.Criteria.AddCondition("sprk_steps", ConditionOperator.Like, $"%\"reviewId\":\"{key:D}\"%");
            query.Criteria.AddCondition("sprk_steps", ConditionOperator.Like, $"%\"code\":\"{ConditionClearedStepCode}\"%");
            // Adversarial pass 2 F1: and only a record the writer itself created. The key is computable from the Signal id and episode, and a
            // Console user may create a Decision Record (Deep create): a user's row with this key, this code and a confirmer of their choosing
            // would otherwise be taken as the closure's record, and its confirmer copied to the Signal's sprk_resolvedby.
            // Task 223 (DI-144): the one rule, WriterCreatedRecord (createdby the writer AND createdonbehalfby empty).
            WriterCreatedRecord.AddConditions(query.Criteria, await WriterUserIdAsync(ct).ConfigureAwait(false));
            var rows = await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
            return rows?.Entities?.FirstOrDefault() is { } row && row.Id != Guid.Empty
                ? (row.Id, row.GetAttributeValue<EntityReference>("sprk_confirmedby")?.Id)
                : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            throw new DecisionRecordRefusedException(
                DecisionRecordRefusalReason.ConditionClearedLookupFailed,
                "Whether the closure's Decision Record already exists could not be checked, so nothing was written.",
                innerException: ex);
        }
    }

    /// <summary>
    /// Task 153 (D-145b, D-129): the person who last changed the closed Signal's subject, from its <c>modifiedby</c> as read now (one read: the
    /// user's eligibility columns come with it through a left outer link), or null with the reason the person is unknown. A read that faults
    /// is "unknown", and the record is still written.
    /// </summary>
    /// <exception cref="DecisionRecordRefusedException"><see cref="DecisionRecordRefusalReason.ConditionClearedSubjectMissing"/>: the read
    /// answered and found no row (the subject was deleted).</exception>
    private async Task<(Guid? Person, string? UnknownWhy, DateTime? ChangedOn)> ReadChangedByAsync(
        ConditionClearedRecordRequest request, CancellationToken ct)
    {
        Entity? row;
        try
        {
            var query = new QueryExpression(request.Subject.Entity)
            {
                ColumnSet = new ColumnSet("modifiedby", "modifiedon"),
                TopCount = 1,
                NoLock = true,
            };
            query.Criteria.AddCondition($"{request.Subject.Entity}id", ConditionOperator.Equal, request.Subject.Id);
            var link = query.AddLink("systemuser", "modifiedby", "systemuserid", JoinOperator.LeftOuter);
            link.EntityAlias = ChangedByAlias;
            link.Columns = new ColumnSet("isdisabled", "accessmode", "applicationid", "sprk_isexternal");
            row = (await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false))?.Entities?.FirstOrDefault();
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(
                "Signal {SignalId}: the {SubjectEntity} it was about could not be read for its last change ({ExceptionType}); the closure is recorded with the person unknown.",
                request.SignalId, request.Subject.Entity, ex.GetType().Name);
            return (null, "the change could not be read", null);
        }

        if (row is null)
        {
            // Adversarial pass 1 F1: a by-id read through the sysadmin reader that finds no row means the subject was deleted. The record
            // could never be filed under it (the stamp read would fail the same way on every pass), so this is a permanent refusal.
            throw new DecisionRecordRefusedException(
                DecisionRecordRefusalReason.ConditionClearedSubjectMissing,
                "The closed Signal's subject no longer exists, so its closure cannot be filed; nothing was written.");
        }

        var changedOn = row.GetAttributeValue<DateTime?>("modifiedon");
        if (row.GetAttributeValue<EntityReference>("modifiedby") is not { LogicalName: "systemuser", Id: var userId } || userId == Guid.Empty)
        {
            return (null, "the record names no user who changed it", changedOn);
        }

        // An unreadable (absent) value is passed as null: ClassifyEligibility reads a null as "not enabled" / "not a person" (fail closed).
        object? Aliased(string column) => row.GetAttributeValue<AliasedValue>($"{ChangedByAlias}.{column}")?.Value;
        var eligibility = Sprk.Bff.Api.Api.ExternalAccess.InternalShareEndpoints.ClassifyEligibility(
            Aliased("isdisabled") is bool disabled ? disabled : null,
            Aliased("accessmode") switch { OptionSetValue o => o.Value, int i => i, _ => null },
            Aliased("applicationid") is Guid app && app != Guid.Empty ? app : null,
            Aliased("sprk_isexternal") is bool external ? external : null,
            rootIsRestricted: null);
        if (eligibility != Sprk.Bff.Api.Api.ExternalAccess.InternalShareEndpoints.ShareEligibility.Eligible)
        {
            return (null, "it was last changed by an application, service, disabled or external account", changedOn);
        }

        if (changedOn is not { } on)
        {
            return (null, "the time of the last change is unknown", null);
        }

        var onUtc = DateTime.SpecifyKind(on, DateTimeKind.Utc);
        if (onUtc > DateTime.SpecifyKind(request.ClosedOn, DateTimeKind.Utc))
        {
            return (null, "it was changed again after the item was closed", changedOn);
        }

        if (request.SignalRaisedOn is not { } raised || onUtc <= DateTime.SpecifyKind(raised, DateTimeKind.Utc))
        {
            return (null, "it was not changed while the item was open", changedOn);
        }

        return (userId, null, changedOn);
    }

    /// <summary>
    /// The gate request's checks, with no I/O, and the plan its record is built from. The one step is the gate's proposed action
    /// (free text, an ad-hoc definition that is NOT in the catalog): taken with outcome Authorized on an authorize; not taken on a deny,
    /// where <c>sprk_steps</c> shows it with outcome Denied.
    /// </summary>
    private static Plan ValidateGate(GateDecisionRecordRequest g)
    {
        static DecisionRecordRefusedException Invalid(string message) => new(DecisionRecordRefusalReason.ReviewInvalid, message);

        if (g.Facts is null || g.Facts.Count == 0)
        {
            throw new DecisionRecordRefusedException(
                DecisionRecordRefusalReason.FactSnapshotMissing,
                "sprk_factsnapshot is mandatory: the gate decision carries no fact values, so no Decision Record was written.");
        }

        if (g.CommunicationId == Guid.Empty) throw Invalid("CommunicationId is required.");
        if (g.EvaluationId == Guid.Empty) throw Invalid("EvaluationId is required.");
        if (string.IsNullOrWhiteSpace(g.Reason)) throw Invalid("Reason is required (the gate's reason code).");
        if (g.Reason.Length > ReasonMaxLength) throw Invalid("Reason is too long for sprk_reason.");
        if (string.IsNullOrWhiteSpace(g.ProposedActionCode)) throw Invalid("ProposedActionCode is required.");
        if (g.ProposedActionCode.Length > ActionCodeMaxLength) throw Invalid("ProposedActionCode is too long for sprk_actioncode.");
        // Free text here, and stored in the column the readers of a reinstatement, a lapse, a routine close and a reopening ask: those codes belong to
        // entries of their own, in whatever case they are typed.
        var typed = g.ProposedActionCode.Trim().ToLowerInvariant();
        if (DecisionActionCatalog.TryGetIpReinstate(typed, out _) || DecisionActionCatalog.TryGetIpLapse(typed, out _)
            || DecisionActionCatalog.TryGetIpRightState(typed, out _))
            throw Invalid("ProposedActionCode is a code of another entry.");
        if (string.IsNullOrWhiteSpace(g.ProposedActionLabel)) throw Invalid("ProposedActionLabel is required.");

        var definition = new DecisionActionDefinition(
            g.ProposedActionCode, g.ProposedActionLabel, PlanLane: null, IsNextStep: false, WorkType: null,
            Parameters: [], EffectLines: [], Excludes: [], DecisionRecordClass.Judgement);
        var step = new DecisionRecordStep(
            g.ProposedActionCode, Taken: g.Authorize, Values: null, Outcome: g.Authorize ? "Authorized" : null);
        var steps = new List<(DecisionRecordStep Step, DecisionActionDefinition Def)> { (step, definition) };

        return new Plan(
            RecordedDecisionClass.Judgement,
            g.Authorize ? AuthorizedOutcome : DeniedOutcome,
            steps,
            g.Authorize ? steps : [],
            Name: g.Authorize ? null : $"{RecordedDecisionClass.Judgement}: denied ({g.Reason})",
            SkippedOutcome: "Denied",
            IsGate: true);
    }

    /// <summary>
    /// D-34 / D-37: the core record of the communication, from <see cref="CoreAncestorResolver"/> (never the row's own matter lookup),
    /// or null when it has none, cannot be decided, or the <c>sprk_recordtype_ref</c> catalog has no row for it. A derivation that
    /// FAILS returns null here: the filing step (<see cref="FileUnderSubjectAsync"/>) derives it again and gives the classified refusal.
    /// </summary>
    /// <exception cref="DecisionRecordRefusedException"><see cref="DecisionRecordRefusalReason.FilingFailed"/>: the catalog read, or the
    /// tie-break's read of the candidate core records (D-243), faulted.</exception>
    private async Task<(DecisionRecordCore? Core, CoreAncestorResult? Derived)> ResolveGateCoreAsync(GateDecisionRecordRequest g, CancellationToken ct)
    {
        var derived = await _coreAncestors.ResolveStampsAsync(GateSubjectEntity, g.CommunicationId, ct).ConfigureAwait(false);
        if (!derived.Succeeded)
        {
            return (null, null); // the filing step derives again and classifies the failure
        }

        if (derived.Stamps.Count == 0)
        {
            return (null, derived);
        }

        var stamps = derived.Stamps;
        // D-37 as amended by D-243: the same tie-break as SignalWriter (CoreRecordTieBreak), so a Signal and its Decision Record group
        // under one core record. Its read of the candidate core rows faulting is a filing failure (the gate job retries it), never a
        // record written without a core pair on a fault.
        CoreAncestorStamp? pick;
        try
        {
            pick = await CoreRecordTieBreak.PickAsync(
                    stamps, g.DirectFiledUnderId, _coreAncestors.ProbeColumnsAsync,
                    (table, id, columns, token) => _entities.RetrieveAsync(table, id, columns, token), ct)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            throw FilingFailed(new DecisionRecordRef(GateSubjectEntity, g.CommunicationId),
                $"the candidate core records could not be read ({ex.GetType().Name})", ex);
        }

        if (pick is not { } core)
        {
            _logger.LogWarning(
                "Gate decision {EvaluationId}: the communication names {Count} core records and neither its direct filed-under record, " +
                "matter-over-project nor one filed under another decides between them (D-37, D-243); the Decision Record is written " +
                "without a core pair and stays queryable by every stamp.", g.EvaluationId, stamps.Count);
            return (null, derived);
        }

        // The shared regarding builder's record-type cache (one builder for the writer's life): the catalog is read once per type,
        // not once per decision. A read that FAULTS is not cached (the builder's contract) and is a refusal here.
        (Guid Id, string DisplayName)? typeRow;
        try
        {
            typeRow = await _regarding.ResolveRecordTypeRefAsync(core.EntityType, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            throw FilingFailed(new DecisionRecordRef(GateSubjectEntity, g.CommunicationId),
                $"the record-type catalog could not be read ({ex.GetType().Name})", ex);
        }

        if (typeRow is not { } type || type.Id == Guid.Empty)
        {
            _logger.LogWarning(
                "Gate decision {EvaluationId}: the record-type catalog has no row for {CoreEntity}; the Decision Record is written " +
                "without a core pair.", g.EvaluationId, core.EntityType);
            return (null, derived);
        }

        return (new DecisionRecordCore(core.EntityType, core.RecordId, type.Id), derived);
    }

    // ── ebilling-r1 task 074 (D-100, owner-approved section 6.5 path B): the billing entry ─────────────────────────────

    /// <summary>The line table: the subject of a line decision (D-75).</summary>
    internal const string BillingLineEntity = "sprk_billingevent";

    /// <summary>The invoice table: the subject of an invoice decision and of an override (D-75, D-101).</summary>
    internal const string BillingInvoiceEntity = "sprk_invoice";

    /// <summary>The prefix of a system decision's <see cref="BillingDecisionRecordRequest.DeciderRole"/>, as the gate's and the closure's
    /// decider roles carry it. The only case a billing record may have no confirmer.</summary>
    private const string AutomatedDeciderPrefix = "automated:";

    /// <summary>The most rows the billing "already recorded" lookup reads (see <see cref="FindBillingRecordsAsync"/>).</summary>
    private const int BillingLookupTop = 10;

    /// <summary>The <see cref="DecisionRecordRefusalReason.ReviewInvalid"/> message when the decision id is recorded with the same billing action and
    /// other, readable content (the request is not a repeat of the recorded decision).</summary>
    internal const string BillingOtherContentRefusal =
        "This decision id is already recorded on its subject with the same billing action but other content; nothing was written.";

    /// <summary>The <see cref="DecisionRecordRefusalReason.ReviewInvalid"/> message when a record under the decision id has the same billing action
    /// but its content hash cannot be read (nothing is proven either way).</summary>
    internal const string BillingContentUnreadableRefusal =
        "This decision id is already recorded on its subject with the same billing action, but the recorded content cannot be read; nothing was written.";

    /// <summary>The <see cref="DecisionRecordRefusalReason.ReviewInvalid"/> message when the decision id is recorded on its subject with ANOTHER billing
    /// action (the key carries no code). Moved unchanged from <see cref="WriteBillingDecisionAsync(BillingDecisionRecordRequest, Func{CancellationToken, Task{Guid?}}?, CancellationToken)"/>
    /// (ebilling-r1 iss029) so <see cref="PreflightBillingRepeat"/> refuses with the same words.</summary>
    internal const string BillingOtherCodeRefusal =
        "This decision id is already recorded on its subject with another billing action; nothing was written.";

    /// <summary>
    /// The billing entry's OWN allowed subjects, one table per billing code: the line for the line codes (accept, reduce, disallow and add-line), the invoice for every other
    /// (D-75; D-101: an override and an automatic rejection file under the invoice the submission created). This list is consulted by
    /// <see cref="WriteBillingDecisionAsync"/> only; <see cref="WriteAsync(DecisionRecordRequest, CancellationToken)"/> neither reads nor
    /// changes it. Built from the catalog's billing set, so every billing code has a subject; but a NEW line-level code that is not named in
    /// the literal below silently maps to the invoice. Nothing throws for that: the guard is the exact-set test
    /// <c>DecisionRecordWriterTests.Billing_C2_TheBillingEntrysSubjects_AreTheLineForLineCodes_AndTheInvoiceForEveryOther</c>, which fails
    /// when the billing set changes, so a new code's table is decided there.
    /// </summary>
    private static readonly FrozenDictionary<string, string> BillingSubjectByCode = DecisionActionCatalog.BillingActions
        .ToFrozenDictionary(
            d => d.Code,
            d => d.Code is "accept-line" or "reduce-line" or "disallow-line" or "add-line" ? BillingLineEntity : BillingInvoiceEntity,
            StringComparer.Ordinal);

    /// <summary>K4 (ontology-r1): the billing codes, as the "already recorded" lookup's <c>sprk_actioncode In</c> values (ordinal order, so
    /// the query is stable).</summary>
    private static readonly object[] BillingLookupCodes = [.. BillingSubjectByCode.Keys.Order(StringComparer.Ordinal)];

    /// <summary>The subject table a billing code's record is filed under, or null for a code that is not a billing code. The recorder uses
    /// it so a caller names only the record id and can never pair a code with the wrong table.</summary>
    internal static string? BillingSubjectEntityOf(string? actionCode) =>
        actionCode is not null && BillingSubjectByCode.TryGetValue(actionCode, out var entity) ? entity : null;

    /// <summary>
    /// ebilling-r1 task 074 (spec FR-30, FR-19, FR-35 to FR-37; D-75, D-100, D-101): writes the ONE Decision Record of a billing decision,
    /// human or system, exactly once per (subject, decision id) for retries made one after another: a second call with the same decision id
    /// and the same content (<see cref="BillingDecisionHash"/>, stored in <c>sprk_steps</c> as the review path stores its review hash) returns
    /// the first record; with the same decision id but ANOTHER billing code, or the same code with other content (reduce-line 800, then 700),
    /// it is refused (<see cref="DecisionRecordRefusalReason.ReviewInvalid"/>). Two CONCURRENT calls can both write (lookup then create, no unique key, as on
    /// the gate path), so a caller serialises its decisions per invoice (its status check-and-set). An additive entry point beside
    /// <see cref="WriteGateDecisionAsync"/> and
    /// <see cref="WriteConditionClearedAsync"/>: <see cref="WriteAsync(DecisionRecordRequest, CancellationToken)"/>, <see cref="Validate"/>
    /// and the existing request shapes are unchanged, and below the request it is the SAME code: <see cref="Content"/> (D-34 context),
    /// <see cref="FiledAndOwnedAsync"/> (the subject filed through the shared regarding builder, the core-ancestor stamp, the ebilling-r1 026
    /// invoice-family checks, uac-r2's owner answer over every parent, secure-if-any) and the one <see cref="CreateAsync"/>.
    /// </summary>
    /// <remarks>
    /// <para><b>Order.</b> (1) <see cref="ValidateBilling"/>, no I/O: the code is a billing code, the subject is the code's table, a null
    /// confirmer only with an <c>automated:</c> decider, a required reason and the other required parameters present. (2) The "already
    /// recorded" lookup (<see cref="FindBillingRecordsAsync"/>): a record is returned, nothing written; a fault writes nothing. (3) The
    /// policy version, when given, exists (<see cref="RequireBillingPolicyVersionAsync"/>). (4) The subject of every resolved Signal, read
    /// app-only (<see cref="BillingSignalSubjectsAsync"/>, the commit route's rule): each is a parent of the owner question beside the core
    /// (D-123, secure-if-any), as <see cref="DecisionRecordRequest.SignalSubjects"/> is on the review path. (5) The core, derived from the
    /// subject (<see cref="ResolveBillingCoreAsync"/>; never passed by a caller, so a line can never be given its invoice's matter). (6) The
    /// shared create.</para>
    /// <para><b>Closed field semantics.</b> Class: the catalog's <see cref="DecisionActionDefinition.RecordClass"/>. Outcome: Authorized (the
    /// decision was taken; the code says which, reject and return included). One taken step: the code with its catalog label, values, outcome
    /// and written rows. <c>sprk_gatetier</c>: the code's declared gate factors through <see cref="Ai.PublicContracts.DecisionGateTier"/> for a human decision;
    /// null for a system decision, as on the gate path. <c>sprk_policyversion</c> only when given. <c>sprk_confirmedby</c> null for a system
    /// decision, and then no person is the requester (<c>sprk_createdbyperson</c> stays empty, as for the condition-cleared record).</para>
    /// </remarks>
    /// <exception cref="DecisionRecordRefusedException">The only exception type (besides cancellation): the request is invalid (a policy
    /// version that does not exist included), the lookup or the policy-version read faulted
    /// (<see cref="DecisionRecordRefusalReason.BillingRecordLookupFailed"/>), a resolved Signal is missing or its subject cannot be determined
    /// (<see cref="DecisionRecordRefusalReason.OwnerRefused"/>) or could not be read
    /// (<see cref="DecisionRecordRefusalReason.OwnerResolutionFailed"/>), the subject cannot be filed, the owner was refused, or the create
    /// failed. Nothing was written (after a create timeout the row may exist).</exception>
    /// <exception cref="OperationCanceledException">The caller cancelled.</exception>
    public Task<DecisionRecordWriteResult> WriteBillingDecisionAsync(BillingDecisionRecordRequest request, CancellationToken ct = default) =>
        WriteBillingDecisionAsync(request, deciderContact: null, ct);

    /// <summary>
    /// <see cref="WriteBillingDecisionAsync(BillingDecisionRecordRequest, CancellationToken)"/> with the deciding contact supplied LAZILY:
    /// <paramref name="deciderContact"/> runs only when a record is going to be written, after the "already recorded" check and before any
    /// other read or the create. A true repeat is therefore answered without it, so a fault in the identity read cannot turn a retry of a
    /// recorded decision into a refusal; a new decision whose contact read faults throws from the supplier (the supplier owns that refusal,
    /// logged here with the other refusals) before anything is written. Used for a confirmed decision only (a system decision names no contact,
    /// <see cref="ValidateBilling"/>); when the request already names a contact the supplier is not called.
    /// </summary>
    internal async Task<DecisionRecordWriteResult> WriteBillingDecisionAsync(
        BillingDecisionRecordRequest request, Func<CancellationToken, Task<Guid?>>? deciderContact, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);

        try
        {
            var plan = ValidateBilling(request);
            var key = BillingDecisionKey.IdOf(request.Subject.Entity, request.Subject.Id, request.DecisionId);
            var recorded = await FindBillingRecordsAsync(request.Subject, key, ct).ConfigureAwait(false);
            // The key carries no code, so one decision id can only ever be one billing decision on its subject: another code under it (a retry
            // that changed its mind after a create timeout) would be a second, contradictory record. Refused; a retry does not change it.
            // K2 (ontology-r1): the same id and code with other content (reduce-line 800, then 700) is not a repeat of the recorded decision;
            // answering AlreadyRecorded would tell the caller its 700 was recorded when 800 was. A record whose hash cannot be read proves
            // nothing either, so it is refused the same way (same reason), never written over with a second record; its message says so, so a
            // caller can tell it from proven other content (ebilling-r1 164a fix round K2). The rules are shared with the Procedure entry
            // (AlreadyRecordedOrRefuse, task 084h-1 fix round 1); the messages are billing's own. PreflightBillingRepeat applies the same rules,
            // with the same messages, to a stored record a caller read before its own writes (ebilling-r1 iss029).
            var (existing, hash) = AlreadyRecordedOrRefuse(
                recorded,
                request.ActionCode,
                () => BillingDecisionHash(request),
                BillingOtherCodeRefusal,
                BillingOtherContentRefusal,
                BillingContentUnreadableRefusal);

            if (existing.Id != Guid.Empty)
            {
                return AlreadyRecorded(existing, plan);
            }

            if (deciderContact is not null && NoneIfEmpty(request.ConfirmedByUserId) is not null && NoneIfEmpty(request.DeciderContactId) is null)
            {
                request = request with { DeciderContactId = await deciderContact(ct).ConfigureAwait(false) };
            }

            await RequireBillingPolicyVersionAsync(request.PolicyVersionId, ct).ConfigureAwait(false);
            var signalSubjects = await BillingSignalSubjectsAsync(request.ResolvedSignalIds, ct).ConfigureAwait(false);
            var (core, derived) = await ResolveBillingCoreAsync(request.Subject, ct).ConfigureAwait(false);
            DecisionRecordWriteResult written;
            try
            {
                written = await CreateAsync(
                        BillingReview(request, plan, key, core) with { SignalSubjects = signalSubjects, ReviewHash = hash },
                        plan with { AlreadyDerived = derived, RecordId = RecordIdFor(KeyedEntry.Billing, key) },
                        resolvedOwner: null,
                        ct)
                    .ConfigureAwait(false);
            }
            catch (DerivedRecordIdTakenException taken)
            {
                // Task 084h-5: a concurrent attempt of this decision id created the record first. The same lookup and EXACTLY the same rules as
                // above (another code, other content or an unreadable hash refused; the same code and hash answered), on this decision's hash.
                var stored = await FindBillingRecordsAsync(request.Subject, key, ct).ConfigureAwait(false);
                var (found, _) = AlreadyRecordedOrRefuse(
                    stored, request.ActionCode, () => hash, BillingOtherCodeRefusal, BillingOtherContentRefusal, BillingContentUnreadableRefusal);
                if (found.Id != Guid.Empty)
                {
                    await FinishIfThisCallsRecordAsync(taken, found.Id).ConfigureAwait(false);
                    return AlreadyRecorded(found, plan);
                }

                throw DerivedRecordIdNotAnswered(DecisionRecordRefusalReason.BillingRecordLookupFailed, taken);
            }

            return written with { ConfirmedByUserId = NoneIfEmpty(request.ConfirmedByUserId) };
        }
        catch (DecisionRecordRefusedException ex)
        {
            LogRefusal(request.DecisionId, ex);
            throw;
        }

        DecisionRecordWriteResult AlreadyRecorded((Guid Id, Guid? ConfirmedBy, string Code, string? Hash) existing, Plan plan)
        {
            _logger.LogInformation(
                "Billing decision {DecisionId} ({ActionCode}) already recorded as Decision Record {RecordId}; nothing written.",
                request.DecisionId, request.ActionCode, existing.Id);
            return new DecisionRecordWriteResult(existing.Id, plan.Class, request.ResolvedSignalIds ?? [])
            {
                AlreadyRecorded = true,
                ConfirmedByUserId = existing.ConfirmedBy,
            };
        }
    }

    /// <summary>
    /// ebilling-r1 task 074: every refusal <see cref="WriteBillingDecisionAsync"/> can give WITHOUT I/O (validation, column sizes), so a
    /// billing endpoint can refuse before its own first write (a missing reason is a 400 before the invoice changes status). Writes and reads
    /// nothing; logs nothing.
    /// </summary>
    /// <exception cref="DecisionRecordRefusedException">The decision as given would be refused.</exception>
    public void PreflightBillingDecision(BillingDecisionRecordRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var plan = ValidateBilling(request);
        _ = Content(BillingReview(request, plan, BillingDecisionKey.IdOf(request.Subject.Entity, request.Subject.Id, request.DecisionId), core: null), plan);
    }

    /// <summary>
    /// ebilling-r1 iss029 (ISS-029): the "already recorded" decision <see cref="WriteBillingDecisionAsync(BillingDecisionRecordRequest, Func{CancellationToken, Task{Guid?}}?, CancellationToken)"/>
    /// will make, made BEFORE a caller's own first write, against the record <paramref name="stored"/> that the caller already read under this
    /// request's subject and decision id (<see cref="FindBillingDecisionResolvedSetsAsync"/>). The SAME rules and messages
    /// (<see cref="AlreadyRecordedOrRefuse"/>, <see cref="BillingDecisionHash"/>): another billing code, or the same code with other readable
    /// content (<see cref="DecisionRecordRefusedException.IsOtherContent"/>), or a stored content that cannot be read, is refused; the same code
    /// and content returns (the write will answer AlreadyRecorded). No I/O; writes and logs nothing.
    /// </summary>
    /// <exception cref="DecisionRecordRefusedException"><see cref="DecisionRecordRefusalReason.ReviewInvalid"/>, as the write would throw it.</exception>
    internal static void PreflightBillingRepeat(BillingDecisionRecordRequest request, BillingStoredResolvedSet stored)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(stored);
        _ = AlreadyRecordedOrRefuse(
            [(stored.RecordId, stored.ConfirmedByUserId, stored.ActionCode ?? string.Empty, stored.ContentHash)],
            request.ActionCode,
            () => BillingDecisionHash(request),
            BillingOtherCodeRefusal,
            BillingOtherContentRefusal,
            BillingContentUnreadableRefusal);
    }

    private static Guid? NoneIfEmpty(Guid? id) => id is { } value && value != Guid.Empty ? value : null;

    /// <summary>
    /// K2 (ontology-r1): a stable hash of what the billing decision IS, stored in <c>sprk_steps</c> beside the key (the review path's
    /// <see cref="DecisionRecordRequest.ReviewHash"/> slot, task 043), so a repeat of the decision id can be told from a different decision
    /// under the same id. The values are hashed in a canonical form (<see cref="CanonicalHashValue"/>): 800 and 800.00 are one amount, and
    /// nested maps are in key order. Covered: the code, the subject, who decided (confirmer and role), the values (ordered by key), the outcome, the
    /// reason, the policy version and the resolved Signals (ordered). Not covered, because an honest retry may differ in them: the fact
    /// snapshot (re-read at retry time), the decision time (the clock when not given), the written rows (a caller may recreate them on a retry)
    /// and the deciding contact and privilege flag (derived from the confirmer and the findings, not decided).
    /// </summary>
    internal static string BillingDecisionHash(BillingDecisionRecordRequest r)
    {
        ArgumentNullException.ThrowIfNull(r);
        var canonical = new
        {
            code = r.ActionCode,
            subject = r.Subject.Entity,
            subjectId = r.Subject.Id,
            confirmedBy = NoneIfEmpty(r.ConfirmedByUserId),
            role = r.DeciderRole,
            values = (r.Values ?? new Dictionary<string, object?>()).OrderBy(v => v.Key, StringComparer.Ordinal)
                .Select(v => new object?[] { v.Key, CanonicalHashValue(v.Value) }).ToArray(),
            outcome = r.Outcome,
            reason = r.Reason,
            policyVersion = NoneIfEmpty(r.PolicyVersionId),
            signals = (r.ResolvedSignalIds ?? []).OrderBy(id => id).ToArray(),
        };
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(canonical))));
    }

    /// <summary>
    /// The canonical form of one value in <see cref="BillingDecisionHash"/>, so the same amount or the same map hashes the same however a
    /// caller built it: System.Text.Json writes <c>800m</c> as <c>800</c> and <c>800.00m</c> as <c>800.00</c>, and writes a map in insertion
    /// order. A decimal (or a JSON number that fits one) has its trailing zeros removed; every map (a dictionary or a JSON object) is written
    /// in ordinal key order, recursively; a list keeps its order (it is content). Culture never reaches the output: the serializer writes numbers
    /// with the invariant culture. Anything else is left to the serializer as it was.
    /// </summary>
    private static object? CanonicalHashValue(object? value)
    {
        switch (value)
        {
            case null:
            case string:
            case byte[]:
                return value;
            case decimal d:
                return NormalizedDecimal(d);
            case System.Text.Json.Nodes.JsonNode node:
                return CanonicalHashValue(JsonSerializer.SerializeToElement(node));
            case JsonElement element:
                return element.ValueKind switch
                {
                    JsonValueKind.Object => SortedMap(element.EnumerateObject().Select(p => KeyValuePair.Create<string, object?>(p.Name, p.Value))),
                    JsonValueKind.Array => element.EnumerateArray().Select(e => CanonicalHashValue(e)).ToList(),
                    JsonValueKind.Number => CanonicalJsonNumber(element),
                    JsonValueKind.String => element.GetString(),
                    JsonValueKind.True => true,
                    JsonValueKind.False => false,
                    _ => null,
                };
            case IReadOnlyDictionary<string, object?> map:
                return SortedMap(map);
            case System.Collections.IDictionary dictionary:
                return SortedMap(dictionary.Cast<System.Collections.DictionaryEntry>()
                    .Select(e => KeyValuePair.Create(Convert.ToString(e.Key, CultureInfo.InvariantCulture) ?? string.Empty, e.Value)));
            case System.Collections.IEnumerable list:
                return list.Cast<object?>().Select(CanonicalHashValue).ToList();
            default:
                return value;
        }

        static SortedDictionary<string, object?> SortedMap(IEnumerable<KeyValuePair<string, object?>> entries)
        {
            var sorted = new SortedDictionary<string, object?>(StringComparer.Ordinal);
            foreach (var entry in entries)
            {
                sorted[entry.Key] = CanonicalHashValue(entry.Value);
            }

            return sorted;
        }
    }

    /// <summary>The same number with its trailing zeros removed (<c>800.00</c> is <c>800</c>, <c>0.50</c> is <c>0.5</c>, <c>0.00</c> is <c>0</c>).</summary>
    private static decimal NormalizedDecimal(decimal value) => value / 1.0000000000000000000000000000m;

    /// <summary>
    /// A JSON number as a hash value: the normalised decimal when it fits one without losing its non-zero value, otherwise its raw text under a
    /// marker (so a value outside the decimal range neither throws, as <c>1e400</c> did through <c>GetDouble</c>, nor collapses to zero, as
    /// <c>1e-30</c> did). Residual: a number with more than 28 significant digits is rounded by the decimal and can still equal its rounded
    /// neighbour; callers pass decimals, so no such value reaches the hash today (ontology-r1 re-check of the 074 follow-up).
    /// </summary>
    private static object CanonicalJsonNumber(JsonElement element)
    {
        var raw = element.GetRawText();
        if (element.TryGetDecimal(out var number) && (number != 0m || !MantissaHasNonZeroDigit(raw)))
        {
            return NormalizedDecimal(number);
        }

        return "json-number:" + raw;
    }

    private static bool MantissaHasNonZeroDigit(string raw)
    {
        var exponent = raw.IndexOfAny(['e', 'E']);
        var mantissa = exponent >= 0 ? raw[..exponent] : raw;
        return mantissa.Any(c => c is >= '1' and <= '9');
    }

    /// <summary>The review shape the shared builders read (<see cref="Content"/>, <see cref="FiledAndOwnedAsync"/>): <see cref="Guid.Empty"/>
    /// means "none" for the policy version and the confirmer, as on the gate and closure paths.</summary>
    private static DecisionRecordRequest BillingReview(BillingDecisionRecordRequest r, Plan plan, Guid key, DecisionRecordCore? core) => new(
        ReviewId: key,
        PolicyVersionId: NoneIfEmpty(r.PolicyVersionId) ?? Guid.Empty,
        Core: core,
        ItemSubject: r.Subject,
        ConfirmedByUserId: NoneIfEmpty(r.ConfirmedByUserId) ?? Guid.Empty,
        DecidedOn: r.DecidedOn,
        Steps: plan.Steps.Select(s => s.Step).ToList(),
        FollowOns: [],
        GateTier: plan.NoRequester ? null : Ai.PublicContracts.DecisionGateTier.ToText(Ai.PublicContracts.DecisionGateTier.Resolve(plan.Steps[0].Def.Gate!)),
        ResolvedSignalIds: r.ResolvedSignalIds ?? [],
        FactValues: r.Facts,
        DeciderRole: r.DeciderRole,
        Because: null,
        Reason: r.Reason,
        PrivilegeFlagged: r.PrivilegeFlagged,
        DeciderContactId: r.DeciderContactId);

    /// <summary>ebilling-r1 task 074: the billing request's checks, with no I/O, and the plan its record is built from.</summary>
    private static Plan ValidateBilling(BillingDecisionRecordRequest r)
    {
        static DecisionRecordRefusedException Invalid(string message) => new(DecisionRecordRefusalReason.ReviewInvalid, message);

        if (r.Facts is null || r.Facts.Count == 0)
        {
            throw new DecisionRecordRefusedException(
                DecisionRecordRefusalReason.FactSnapshotMissing,
                "sprk_factsnapshot is mandatory: the billing decision carries no fact values, so no Decision Record was written.");
        }

        if (r.DecisionId == Guid.Empty) throw Invalid("DecisionId is required.");

        // A Signals (ontology) code is not a billing decision, and a billing code is never a Signals review (WriteAsync refuses it): the
        // two entries take disjoint code sets.
        if (!DecisionActionCatalog.TryGetBilling(r.ActionCode, out var definition) || definition.Gate is null)
        {
            throw new DecisionRecordRefusedException(
                DecisionRecordRefusalReason.RecordClassUnderivable,
                "The action is not a billing action in the catalog, so the record class cannot be derived.");
        }

        if (r.Subject is null || string.IsNullOrWhiteSpace(r.Subject.Entity) || r.Subject.Id == Guid.Empty) throw Invalid("Subject is required.");
        if (!string.Equals(r.Subject.Entity, BillingSubjectByCode[definition.Code], StringComparison.Ordinal))
        {
            throw new DecisionRecordRefusedException(
                DecisionRecordRefusalReason.SubjectUnsupported,
                "A billing decision is filed under its line (line decisions) or its invoice (every other); this subject is not that table, so nothing was written.");
        }

        if (string.IsNullOrWhiteSpace(r.DeciderRole)) throw Invalid("DeciderRole is required.");
        var automated = r.DeciderRole.StartsWith(AutomatedDeciderPrefix, StringComparison.Ordinal);
        var confirmed = NoneIfEmpty(r.ConfirmedByUserId) is not null;
        if (!confirmed && !automated) throw Invalid("A billing decision with no confirming user must be a system decision (an 'automated:' decider).");
        if (confirmed && automated) throw Invalid("A billing decision a user confirmed cannot carry an 'automated:' decider.");
        // D-129: sprk_assignedtointernal names the individual who decided; a system decision has none.
        if (!confirmed && NoneIfEmpty(r.DeciderContactId) is not null) throw Invalid("A system decision cannot name a deciding contact.");

        if (string.IsNullOrWhiteSpace(r.Outcome)) throw Invalid("Outcome is required.");
        if (r.Reason is { Length: > ReasonMaxLength }) throw Invalid("Reason is too long for sprk_reason.");
        foreach (var parameter in definition.Parameters.Where(p => p.Required))
        {
            if (parameter.Code == "reason")
            {
                if (string.IsNullOrWhiteSpace(r.Reason)) throw Invalid($"'{definition.Code}' requires a reason.");
                continue;
            }

            if (r.Values is null || !r.Values.TryGetValue(parameter.Code, out var value) || value is null || value is string text && string.IsNullOrWhiteSpace(text))
            {
                throw Invalid($"'{definition.Code}' requires '{parameter.Code}'.");
            }
        }

        if (r.ResolvedSignalIds is { } signals && (signals.Any(id => id == Guid.Empty) || signals.Distinct().Count() != signals.Count))
        {
            throw Invalid("ResolvedSignalIds must be distinct Signal ids.");
        }

        var step = new DecisionRecordStep(definition.Code, Taken: true, r.Values, r.Outcome, r.Written);
        var steps = new List<(DecisionRecordStep Step, DecisionActionDefinition Def)> { (step, definition) };
        var recordClass = definition.RecordClass == DecisionRecordClass.Judgement ? RecordedDecisionClass.Judgement : RecordedDecisionClass.Routine;
        return new Plan(recordClass, AuthorizedOutcome, steps, steps, NoRequester: !confirmed);
    }

    /// <summary>
    /// ebilling-r1 task 074 (D-100): the billing records already written under this key, each with its code, <c>sprk_confirmedby</c> (empty
    /// when none) and stored content hash (<see cref="BillingDecisionHash"/>, from <c>sprk_steps</c>; null when it cannot be read). Narrowed
    /// by the subject's regarding lookup (indexed), then by the key in <c>sprk_steps</c>, only among records the writer itself created
    /// (<c>createdby</c> = the writer identity: a row a person created with this key is not this record), and only among billing codes
    /// (<c>sprk_actioncode</c> in <see cref="BillingLookupCodes"/>: a Signals review's record that reused the id never carries one, because
    /// <see cref="Validate"/> refuses billing codes, and must not use up the row cap). The key carries no code, so the code is READ rather
    /// than matched to the request's: the caller can then tell "this decision, already recorded" from "this decision id, recorded with
    /// another billing code". The billing-code check is repeated on each row read, so a row outside the set is never matched. Read through
    /// the shared sysadmin reader, so a record owned by any team is found (a re-owned record keeps its <c>createdby</c>).
    /// </summary>
    /// <exception cref="DecisionRecordRefusedException"><see cref="DecisionRecordRefusalReason.BillingRecordLookupFailed"/>: the lookup (or
    /// the writer identity it is narrowed by) faulted, a timeout surfacing as a cancellation the caller did not ask for included. Nothing is
    /// written: guessing "none" would risk a second record; a retry may succeed.</exception>
    private Task<IReadOnlyList<(Guid Id, Guid? ConfirmedBy, string Code, string? Hash)>> FindBillingRecordsAsync(
        DecisionRecordRef subject, Guid key, CancellationToken ct) =>
        FindKeyedRecordsAsync(
            subject,
            key,
            BillingLookupCodes,
            BillingSubjectByCode.ContainsKey,
            DecisionRecordRefusalReason.BillingRecordLookupFailed,
            "Whether the billing decision's Decision Record already exists could not be checked, so nothing was written.",
            ct);

    /// <summary>
    /// ebilling-r1 task 084h-1 fix round 1: the body of the billing "already recorded" lookup (<see cref="FindBillingRecordsAsync"/>), moved
    /// here unchanged so the per-record Procedure lookup (<see cref="FindRecordProcedureRecordsAsync"/>) reuses it instead of copying it. Runs
    /// <see cref="KeyedRecordsQueryAsync"/> on <paramref name="codes"/> and reads each row's code, <c>sprk_confirmedby</c> and stored hash
    /// (<see cref="StoredBillingHashOf"/>), keeping only rows whose code <paramref name="isCode"/> accepts (the code check repeated on each row).
    /// Any fault, a timeout surfacing as a cancellation the caller did not ask for included, is refused as <paramref name="refusalReason"/>
    /// with <paramref name="refusalMessage"/>; the caller's own cancellation propagates.
    /// </summary>
    private async Task<IReadOnlyList<(Guid Id, Guid? ConfirmedBy, string Code, string? Hash)>> FindKeyedRecordsAsync(
        DecisionRecordRef subject,
        Guid key,
        object[] codes,
        Func<string, bool> isCode,
        string refusalReason,
        string refusalMessage,
        CancellationToken ct)
    {
        try
        {
            var query = await KeyedRecordsQueryAsync(subject, key, ["sprk_confirmedby", "sprk_actioncode", "sprk_steps"], codes, ct).ConfigureAwait(false);
            var rows = await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);

            var found = new List<(Guid Id, Guid? ConfirmedBy, string Code, string? Hash)>();
            foreach (var row in rows?.Entities ?? Enumerable.Empty<Entity>())
            {
                if (row.Id != Guid.Empty
                    && row.GetAttributeValue<string>("sprk_actioncode") is { } code
                    && isCode(code))
                {
                    found.Add((row.Id, row.GetAttributeValue<EntityReference>("sprk_confirmedby")?.Id, code, StoredBillingHashOf(row)));
                }
            }

            return found;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            throw new DecisionRecordRefusedException(refusalReason, refusalMessage, innerException: ex);
        }
    }

    /// <summary>
    /// ebilling-r1 task 084h-1 fix round 1: the "already recorded" decision of the billing entry, moved here unchanged so the per-record
    /// Procedure entry reuses it. In order: (1) rows found but none with <paramref name="code"/> → <see cref="DecisionRecordRefusalReason.ReviewInvalid"/>
    /// with <paramref name="otherCodeRefusal"/> (the key carries no code); (2) the request's hash is computed (<paramref name="hashOf"/>, only
    /// now, as before the move); (3) of the rows with the code, the one with this hash answers, whichever came first; (4) rows with the code
    /// but none with this hash → <see cref="DecisionRecordRefusalReason.ReviewInvalid"/> with <paramref name="contentUnreadableRefusal"/> when
    /// any of them has no readable hash, otherwise <paramref name="otherContentRefusal"/>.
    /// </summary>
    /// <returns>The matching row (its <c>Id</c> is <see cref="Guid.Empty"/> when nothing is recorded yet) and the request's hash.</returns>
    private static ((Guid Id, Guid? ConfirmedBy, string Code, string? Hash) Existing, string Hash) AlreadyRecordedOrRefuse(
        IReadOnlyList<(Guid Id, Guid? ConfirmedBy, string Code, string? Hash)> recorded,
        string code,
        Func<string> hashOf,
        string otherCodeRefusal,
        string otherContentRefusal,
        string contentUnreadableRefusal)
    {
        if (recorded.Count > 0 && !recorded.Any(r => string.Equals(r.Code, code, StringComparison.Ordinal)))
        {
            throw new DecisionRecordRefusedException(DecisionRecordRefusalReason.ReviewInvalid, otherCodeRefusal);
        }

        var hash = hashOf();
        // Of the rows with this code (two can exist after a concurrent pair), the one with THIS decision's hash answers, whichever row the
        // lookup returned first.
        var sameCode = recorded.Where(r => string.Equals(r.Code, code, StringComparison.Ordinal)).ToList();
        var existing = sameCode.FirstOrDefault(r => string.Equals(r.Hash, hash, StringComparison.Ordinal));
        if (existing.Id == Guid.Empty && sameCode.Count > 0)
        {
            throw new DecisionRecordRefusedException(
                DecisionRecordRefusalReason.ReviewInvalid,
                sameCode.Any(r => r.Hash is null) ? contentUnreadableRefusal : otherContentRefusal,
                isOtherContent: sameCode.All(r => r.Hash is not null));
        }

        return (existing, hash);
    }

    /// <summary>The billing "already recorded" query (<see cref="FindBillingRecordsAsync"/> runs the same query through <see cref="FindKeyedRecordsAsync"/>
    /// with <see cref="BillingLookupCodes"/>), shared UNCHANGED with
    /// <see cref="FindBillingDecisionResolvedSetAsync"/>: the subject's regarding lookup, the key in <c>sprk_steps</c>, created by the writer
    /// identity, billing codes only, at most <see cref="BillingLookupTop"/> rows. Only the columns differ.</summary>
    private Task<QueryExpression> BillingRecordsQueryAsync(DecisionRecordRef subject, Guid key, string[] columns, CancellationToken ct) =>
        KeyedRecordsQueryAsync(subject, key, columns, BillingLookupCodes, ct);

    /// <summary>The part of the "already recorded" filter that says WHO wrote the row and WHAT it is, shared unchanged by
    /// <see cref="BillingRecordsQueryAsync"/> and <see cref="FindBillingDecisionResolvedSetsAsync"/>: created by the writer identity (a row a
    /// person created is never trusted), billing codes only.</summary>
    private Task AddBillingWriterFilterAsync(QueryExpression query, CancellationToken ct) =>
        AddWriterFilterAsync(query, BillingLookupCodes, ct);

    /// <summary>
    /// ebilling-r1 task 084h-1 (design 084h section 3.2 step 2, ontology-r1 review round 1 item 6): the body of the billing "already recorded"
    /// query, moved here UNCHANGED so the per-record Procedure lookup reuses it instead of copying it. The billing callers pass
    /// <see cref="BillingLookupCodes"/>, so their query (conditions, their order, the row cap) is exactly what it was; the Procedure lookup
    /// passes <see cref="RecordProcedureLookupCodes"/>. The subject's regarding lookup, the key in <c>sprk_steps</c>, created by the writer
    /// identity, <c>sprk_actioncode</c> in <paramref name="codes"/>, at most <see cref="BillingLookupTop"/> rows.
    /// </summary>
    private async Task<QueryExpression> KeyedRecordsQueryAsync(
        DecisionRecordRef subject, Guid key, string[] columns, object[] codes, CancellationToken ct)
    {
        var query = new QueryExpression(Table)
        {
            ColumnSet = new ColumnSet(columns),
            // Sequential use leaves at most one row per key, billing or Procedure (each key is per entry: BillingDecisionKey,
            // RecordProcedureDecisionKey); only a concurrent pair (see WriteBillingDecisionAsync, and K-b in the 084h-1 notes) adds another.
            // Since task 084h-5 a concurrent pair also leaves one row (the derived record id), except on an entry switched off in
            // DerivedRecordIdEntries; rows written before it may still be two. Bounded, never a scan.
            TopCount = BillingLookupTop,
            NoLock = true,
        };
        query.Criteria.AddCondition(SubjectLookupByEntity[subject.Entity], ConditionOperator.Equal, subject.Id);
        query.Criteria.AddCondition("sprk_steps", ConditionOperator.Like, $"%\"reviewId\":\"{key:D}\"%");
        await AddWriterFilterAsync(query, codes, ct).ConfigureAwait(false);
        return query;
    }

    /// <summary>The body of <see cref="AddBillingWriterFilterAsync"/>, moved here unchanged (task 084h-1): created by the writer identity
    /// (task 223, DI-144: <see cref="WriterCreatedRecord"/>, so <c>createdonbehalfby</c> empty as well), <c>sprk_actioncode</c> in
    /// <paramref name="codes"/>.</summary>
    private async Task AddWriterFilterAsync(QueryExpression query, object[] codes, CancellationToken ct)
    {
        WriterCreatedRecord.AddConditions(query.Criteria, await WriterUserIdAsync(ct).ConfigureAwait(false));
        // K4 (ontology-r1): only billing records count against the cap. Signals reviews that reused the id would otherwise fill the 10
        // rows and hide this decision's record, and a second record would be written. (084h-1: the same holds for the Procedure codes.)
        query.Criteria.AddCondition("sprk_actioncode", ConditionOperator.In, codes);
    }

    // ── ebilling-r1 task 084h-1 (EB-D-238; design notes/084h sections 3.2, 3.4; root CLAUDE.md 6.5 path B, as D-100): the per-record Procedure entry

    /// <summary>The per-record Procedure codes, as the "already recorded" lookup's <c>sprk_actioncode In</c> values (ordinal order).</summary>
    private static readonly object[] RecordProcedureLookupCodes =
        [.. DecisionActionCatalog.RecordProcedureActions.Select(d => d.Code).Order(StringComparer.Ordinal)];

    /// <summary>The <c>Values</c> key of the optional note (design section 4.1); a null or blank value is the same as none.</summary>
    internal const string RecordProcedureNoteKey = "note";

    /// <summary>The <see cref="DecisionRecordRefusalReason.ReviewInvalid"/> message when the decision id is recorded with the same Procedure code and
    /// other, readable content (another note, say): the request is not a repeat of the recorded change.</summary>
    internal const string RecordProcedureOtherContentRefusal =
        "This decision id is already recorded on its core record with the same Procedure change but other content; nothing was written.";

    /// <summary>The <see cref="DecisionRecordRefusalReason.ReviewInvalid"/> message when a record under the decision id has the same Procedure code
    /// but its content hash cannot be read (nothing is proven either way).</summary>
    internal const string RecordProcedureContentUnreadableRefusal =
        "This decision id is already recorded on its core record with the same Procedure change, but the recorded content cannot be read; nothing was written.";

    /// <summary>
    /// ebilling-r1 task 084h-1 (EB-D-238; design notes/084h sections 3.2, 3.4, 6.2): writes the ONE Decision Record of a per-record Procedure
    /// change (assign, pin, unpin, exclude a Procedure, exclude a rule, change a rule, remove an override), filed under the core record the change
    /// was made on, exactly once per (core record, decision id) for retries made one after another: a second call with the same decision id and
    /// the same content (<see cref="RecordProcedureDecisionHash"/>) returns the first record; with the same decision id but another code, or the
    /// same code with other content (another note), it is refused (<see cref="DecisionRecordRefusalReason.ReviewInvalid"/>). An additive entry
    /// point beside <see cref="WriteBillingDecisionAsync(BillingDecisionRecordRequest, CancellationToken)"/> (section 6.5 path B, the D-100 shape):
    /// no existing entry, request or validation changes, and below the request it is the SAME code: <see cref="Content"/> (D-34 context),
    /// <see cref="FiledAndOwnedAsync"/> (the core record filed through the shared regarding builder, the core-ancestor stamp, uac-r2's owner
    /// answer) and the one <see cref="CreateAsync"/>.
    /// </summary>
    /// <remarks>
    /// <para><b>Order.</b> (1) <see cref="ValidateRecordProcedure"/>, no I/O: a per-record Procedure code, a core-record subject, a deciding
    /// user (never an <c>automated:</c> decider), the required parameters under their declared codes. (2) The "already recorded" lookup
    /// (<see cref="FindRecordProcedureRecordsAsync"/>): a record is returned, nothing written; a fault writes nothing. (3) The lazy decider
    /// contact. (4) The core pair (<see cref="ResolveBillingCoreAsync"/>, unchanged: for a core subject the derivation is the CORE branch, no
    /// read, plus the one cached record-type read). (5) The shared create.</para>
    /// <para><b>Closed field semantics.</b> Class: the catalog's <see cref="DecisionActionDefinition.RecordClass"/>. Outcome: Authorized (the
    /// change was made). One taken step: the code with its catalog label, values, outcome and written rows. <c>sprk_gatetier</c>: the code's
    /// declared gate through <see cref="Ai.PublicContracts.DecisionGateTier"/>. <c>sprk_policyversion</c> is never set (ontology-r1 Q4); no Signal
    /// is resolved or linked (Q2: the owner's parents are exactly the core record).</para>
    /// </remarks>
    /// <exception cref="DecisionRecordRefusedException">The only exception type (besides cancellation): the request is invalid, the lookup
    /// faulted (<see cref="DecisionRecordRefusalReason.RecordProcedureLookupFailed"/>), the subject cannot be filed, the owner was refused, or the
    /// create failed. Nothing was written (after a create timeout the row may exist).</exception>
    /// <exception cref="OperationCanceledException">The caller cancelled.</exception>
    public Task<DecisionRecordWriteResult> WriteRecordProcedureDecisionAsync(RecordProcedureDecisionRecordRequest request, CancellationToken ct = default) =>
        WriteRecordProcedureDecisionAsync(request, deciderContact: null, ct);

    /// <summary>
    /// <see cref="WriteRecordProcedureDecisionAsync(RecordProcedureDecisionRecordRequest, CancellationToken)"/> with the deciding contact supplied
    /// LAZILY, as the billing entry takes it: <paramref name="deciderContact"/> runs only when a record is going to be written, after the
    /// "already recorded" check; when the request already names a contact it is not called.
    /// </summary>
    internal async Task<DecisionRecordWriteResult> WriteRecordProcedureDecisionAsync(
        RecordProcedureDecisionRecordRequest request, Func<CancellationToken, Task<Guid?>>? deciderContact, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);

        try
        {
            var plan = ValidateRecordProcedure(request);
            var key = RecordProcedureDecisionKey.IdOf(request.Subject.Entity, request.Subject.Id, request.DecisionId);
            var recorded = await FindRecordProcedureRecordsAsync(request.Subject, key, ct).ConfigureAwait(false);
            // The billing entry's rules (AlreadyRecordedOrRefuse): one decision id is one change on its core record, so another code under it
            // is a contradiction; the same code with other content is not a repeat (K2); an unreadable hash proves nothing.
            const string otherCodeRefusal = "This decision id is already recorded on its core record with another Procedure change; nothing was written.";
            var (existing, hash) = AlreadyRecordedOrRefuse(
                recorded,
                request.ActionCode,
                () => RecordProcedureDecisionHash(request),
                otherCodeRefusal,
                RecordProcedureOtherContentRefusal,
                RecordProcedureContentUnreadableRefusal);

            if (existing.Id != Guid.Empty)
            {
                return AlreadyRecorded(existing, plan);
            }

            if (deciderContact is not null && NoneIfEmpty(request.DeciderContactId) is null)
            {
                request = request with { DeciderContactId = await deciderContact(ct).ConfigureAwait(false) };
            }

            var (core, derived) = await ResolveBillingCoreAsync(request.Subject, ct).ConfigureAwait(false);
            DecisionRecordWriteResult written;
            try
            {
                written = await CreateAsync(
                        RecordProcedureReview(request, plan, key, core) with { ReviewHash = hash },
                        plan with { AlreadyDerived = derived, RecordId = RecordIdFor(KeyedEntry.RecordProcedure, key) },
                        resolvedOwner: null,
                        ct)
                    .ConfigureAwait(false);
            }
            catch (DerivedRecordIdTakenException taken)
            {
                // Task 084h-5: a concurrent attempt of this change created the record first. The same lookup and EXACTLY the same rules as above.
                var stored = await FindRecordProcedureRecordsAsync(request.Subject, key, ct).ConfigureAwait(false);
                var (found, _) = AlreadyRecordedOrRefuse(
                    stored, request.ActionCode, () => hash, otherCodeRefusal, RecordProcedureOtherContentRefusal, RecordProcedureContentUnreadableRefusal);
                if (found.Id != Guid.Empty)
                {
                    await FinishIfThisCallsRecordAsync(taken, found.Id).ConfigureAwait(false);
                    return AlreadyRecorded(found, plan);
                }

                throw DerivedRecordIdNotAnswered(DecisionRecordRefusalReason.RecordProcedureLookupFailed, taken);
            }

            return written with { ConfirmedByUserId = request.ConfirmedByUserId };
        }
        catch (DecisionRecordRefusedException ex)
        {
            LogRefusal(request.DecisionId, ex);
            throw;
        }

        DecisionRecordWriteResult AlreadyRecorded((Guid Id, Guid? ConfirmedBy, string Code, string? Hash) existing, Plan plan)
        {
            _logger.LogInformation(
                "Procedure change {DecisionId} ({ActionCode}) already recorded as Decision Record {RecordId}; nothing written.",
                request.DecisionId, request.ActionCode, existing.Id);
            return new DecisionRecordWriteResult(existing.Id, plan.Class, [])
            {
                AlreadyRecorded = true,
                ConfirmedByUserId = existing.ConfirmedBy,
            };
        }
    }

    /// <summary>
    /// ebilling-r1 task 084h-1 (design 084h section 6.1 step 2): every refusal <see cref="WriteRecordProcedureDecisionAsync(RecordProcedureDecisionRecordRequest, CancellationToken)"/>
    /// can give WITHOUT I/O (validation, column sizes), so the Procedure service can refuse a request the writer would refuse before its own
    /// transaction. Writes and reads nothing; logs nothing.
    /// </summary>
    /// <exception cref="DecisionRecordRefusedException">The change as given would be refused.</exception>
    internal void PreflightRecordProcedureDecision(RecordProcedureDecisionRecordRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var plan = ValidateRecordProcedure(request);
        _ = Content(RecordProcedureReview(
            request, plan, RecordProcedureDecisionKey.IdOf(request.Subject.Entity, request.Subject.Id, request.DecisionId), core: null), plan);
    }

    /// <summary>
    /// The decided content as it is recorded and hashed: <see cref="RecordProcedureDecisionRecordRequest.Values"/> without a <c>note</c> whose
    /// value is null or only white space (design section 4.1: the hash covers every key, a null one included, so a blank note would make two
    /// otherwise identical changes hash differently; it is never written either). Every other key is kept as given. A note that came through
    /// JSON (a <see cref="JsonElement"/> or <see cref="System.Text.Json.Nodes.JsonNode"/> holding a JSON null or a blank string, as Values
    /// read back from a payload are) is blank in the same way (task 084h-1 fix round 1).
    /// </summary>
    internal static IReadOnlyDictionary<string, object?> RecordProcedureValuesOf(RecordProcedureDecisionRecordRequest r) =>
        (r.Values ?? new Dictionary<string, object?>())
            .Where(v => !(string.Equals(v.Key, RecordProcedureNoteKey, StringComparison.Ordinal) && IsBlankNote(v.Value)))
            .ToDictionary(v => v.Key, v => v.Value, StringComparer.Ordinal);

    /// <summary>True for a note value that is no note: null, a blank string, or JSON holding null or a blank string.</summary>
    private static bool IsBlankNote(object? value) => value switch
    {
        null => true,
        string text => string.IsNullOrWhiteSpace(text),
        JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined } => true,
        JsonElement { ValueKind: JsonValueKind.String } element => string.IsNullOrWhiteSpace(element.GetString()),
        System.Text.Json.Nodes.JsonNode node => node.GetValueKind() switch
        {
            JsonValueKind.Null or JsonValueKind.Undefined => true,
            // TryGetValue, not GetValue: a JsonValue over a Guid or a date reports the String kind but holds no string (GetValue<string> throws).
            JsonValueKind.String => node is System.Text.Json.Nodes.JsonValue text && text.TryGetValue<string>(out var noteText) && string.IsNullOrWhiteSpace(noteText),
            _ => false,
        },
        _ => false,
    };

    /// <summary>True for a note that is text: a string, a JSON string, or a JsonValue holding a string. Anything else (a number, an object, an
    /// array, a Guid) is not a note and is refused (task 084h-1 fix round 2).</summary>
    private static bool IsTextNote(object? value) => value switch
    {
        string => true,
        JsonElement { ValueKind: JsonValueKind.String } => true,
        System.Text.Json.Nodes.JsonValue node => node.TryGetValue<string>(out _),
        _ => false,
    };

    /// <summary>
    /// A stable hash of what the per-record Procedure change IS (design section 6.2), stored in <c>sprk_steps</c> beside the key, with the
    /// billing hash's shape: every value through the shared <see cref="CanonicalHashValue"/>. Covered: the code, the core record, who decided
    /// (confirmer and role), the values (ordered by key; a blank note is not a value), the outcome and the reason. Not covered, because an
    /// honest retry (the 084h-3 repair job) may differ in them: the fact snapshot, the decision time, the written rows and the deciding contact.
    /// </summary>
    internal static string RecordProcedureDecisionHash(RecordProcedureDecisionRecordRequest r)
    {
        ArgumentNullException.ThrowIfNull(r);
        var canonical = new
        {
            code = r.ActionCode,
            subject = r.Subject.Entity,
            subjectId = r.Subject.Id,
            confirmedBy = NoneIfEmpty(r.ConfirmedByUserId),
            role = r.DeciderRole,
            values = RecordProcedureValuesOf(r).OrderBy(v => v.Key, StringComparer.Ordinal)
                .Select(v => new object?[] { v.Key, CanonicalHashValue(v.Value) }).ToArray(),
            outcome = r.Outcome,
            reason = r.Reason,
        };
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(canonical))));
    }

    /// <summary>The review shape the shared builders read (<see cref="Content"/>, <see cref="FiledAndOwnedAsync"/>): no policy version
    /// (<see cref="Guid.Empty"/>), no Signal, filed under the core record, which is also the decision context.</summary>
    private static DecisionRecordRequest RecordProcedureReview(
        RecordProcedureDecisionRecordRequest r, Plan plan, Guid key, DecisionRecordCore? core) => new(
        ReviewId: key,
        PolicyVersionId: Guid.Empty,
        Core: core,
        ItemSubject: r.Subject,
        ConfirmedByUserId: r.ConfirmedByUserId,
        DecidedOn: r.DecidedOn,
        Steps: plan.Steps.Select(s => s.Step).ToList(),
        FollowOns: [],
        GateTier: Ai.PublicContracts.DecisionGateTier.ToText(Ai.PublicContracts.DecisionGateTier.Resolve(plan.Steps[0].Def.Gate!)),
        ResolvedSignalIds: [],
        FactValues: r.Facts,
        DeciderRole: r.DeciderRole,
        Because: null,
        Reason: r.Reason,
        DeciderContactId: r.DeciderContactId);

    /// <summary>ebilling-r1 task 084h-1 (design section 3.2 step 1): the per-record Procedure request's checks, with no I/O, and the plan its
    /// record is built from. Modelled on <see cref="ValidateBilling"/>.</summary>
    private static Plan ValidateRecordProcedure(RecordProcedureDecisionRecordRequest r)
    {
        static DecisionRecordRefusedException Invalid(string message) => new(DecisionRecordRefusalReason.ReviewInvalid, message);

        if (r.Facts is null || r.Facts.Count == 0)
        {
            throw new DecisionRecordRefusedException(
                DecisionRecordRefusalReason.FactSnapshotMissing,
                "sprk_factsnapshot is mandatory: the Procedure change carries no fact values, so no Decision Record was written.");
        }

        if (r.DecisionId == Guid.Empty) throw Invalid("DecisionId is required.");

        // P1: a Signals or billing code is not a per-record Procedure change, and a Procedure code is neither (WriteAsync and the billing entry
        // refuse it): the three entries take disjoint code sets.
        if (!DecisionActionCatalog.TryGetRecordProcedure(r.ActionCode, out var definition) || definition.Gate is null)
        {
            throw new DecisionRecordRefusedException(
                DecisionRecordRefusalReason.RecordClassUnderivable,
                "The action is not a per-record Procedure action in the catalog, so the record class cannot be derived.");
        }

        if (r.Subject is null || string.IsNullOrWhiteSpace(r.Subject.Entity) || r.Subject.Id == Guid.Empty) throw Invalid("Subject is required.");

        // P2: only the three filing core tables (matter, project, work assignment), before any I/O.
        if (!InvoiceFamilyCoreRecordGuard.FilingCoreTables.Contains(r.Subject.Entity, StringComparer.Ordinal))
        {
            throw new DecisionRecordRefusedException(
                DecisionRecordRefusalReason.SubjectUnsupported,
                "A per-record Procedure change is filed under its matter, project or work assignment; this subject is not one, so nothing was written.");
        }

        // P5: human-only. No null confirmer and no system decider.
        if (r.ConfirmedByUserId == Guid.Empty) throw Invalid("ConfirmedByUserId is required: a Procedure change is always a person's.");
        if (string.IsNullOrWhiteSpace(r.DeciderRole)) throw Invalid("DeciderRole is required.");
        if (r.DeciderRole.StartsWith(AutomatedDeciderPrefix, StringComparison.Ordinal))
        {
            throw Invalid("A Procedure change a user confirmed cannot carry an 'automated:' decider.");
        }

        if (string.IsNullOrWhiteSpace(r.Outcome)) throw Invalid("Outcome is required.");
        if (r.Reason is { Length: > ReasonMaxLength }) throw Invalid("Reason is too long for sprk_reason.");

        var values = RecordProcedureValuesOf(r);

        // A blank note is already dropped above; a note that is left must be text (a non-string JSON value is not one).
        if (values.TryGetValue(RecordProcedureNoteKey, out var note) && !IsTextNote(note)) throw Invalid("A note must be text.");

        foreach (var parameter in definition.Parameters.Where(p => p.Required))
        {
            if (parameter.Code == "reason")
            {
                if (string.IsNullOrWhiteSpace(r.Reason)) throw Invalid($"'{definition.Code}' requires a reason.");
                continue;
            }

            if (!values.TryGetValue(parameter.Code, out var value) || value is null || value is string text && string.IsNullOrWhiteSpace(text))
            {
                throw Invalid($"'{definition.Code}' requires '{parameter.Code}'.");
            }
        }

        var step = new DecisionRecordStep(definition.Code, Taken: true, values, r.Outcome, r.Written);
        var steps = new List<(DecisionRecordStep Step, DecisionActionDefinition Def)> { (step, definition) };
        var recordClass = definition.RecordClass == DecisionRecordClass.Judgement ? RecordedDecisionClass.Judgement : RecordedDecisionClass.Routine;
        return new Plan(recordClass, AuthorizedOutcome, steps, steps);
    }

    /// <summary>
    /// ebilling-r1 task 084h-1 (design section 3.2 step 2, P3): the per-record Procedure records already written under this key, each with its
    /// code, <c>sprk_confirmedby</c> and stored content hash (read as the billing lookup reads it). The query is the billing lookup's own
    /// (<see cref="KeyedRecordsQueryAsync"/>: the core record's regarding lookup, the key in <c>sprk_steps</c>, created by the writer identity),
    /// narrowed to the Procedure codes; the code check is repeated on each row read.
    /// </summary>
    /// <exception cref="DecisionRecordRefusedException"><see cref="DecisionRecordRefusalReason.RecordProcedureLookupFailed"/>: the lookup (or
    /// the writer identity it is narrowed by) faulted. Nothing is written.</exception>
    private Task<IReadOnlyList<(Guid Id, Guid? ConfirmedBy, string Code, string? Hash)>> FindRecordProcedureRecordsAsync(
        DecisionRecordRef subject, Guid key, CancellationToken ct) =>
        FindKeyedRecordsAsync(
            subject,
            key,
            RecordProcedureLookupCodes,
            static code => DecisionActionCatalog.TryGetRecordProcedure(code, out _),
            DecisionRecordRefusalReason.RecordProcedureLookupFailed,
            "Whether the Procedure change's Decision Record already exists could not be checked, so nothing was written.",
            ct);

    // ── spaarke-data-onboarding-r1 task 036c (FR-03, D-ON-18, D-ON-23): the import batch approval entry ──────────────────────────────

    /// <summary>The table an import batch approval is filed under (<c>sprk_regardingimportbatch</c> through the DR-only map, task 036a).</summary>
    internal const string ImportBatchSubjectEntity = "sprk_importbatch";

    /// <summary>The decider role recorded in the fact snapshot of a batch approval.</summary>
    internal const string ImportBatchDeciderRole = "onboarding-batch-approver";

    /// <summary>The onboarding codes, as the "already recorded" lookup's <c>sprk_actioncode In</c> values (ordinal order).</summary>
    private static readonly object[] ImportBatchLookupCodes =
        [.. DecisionActionCatalog.OnboardingActions.Select(d => d.Code).Order(StringComparer.Ordinal)];

    /// <summary>The <see cref="DecisionRecordRefusalReason.ReviewInvalid"/> message when this approver's approval of this validation cycle is
    /// already recorded with other, readable content (other stagers, another four-eyes setting or report file): the request is not a repeat
    /// of the recorded approval. The key names the approver and the cycle, so another approver or a re-validation never meets it.</summary>
    internal const string ImportBatchOtherContentRefusal =
        "This approver's approval of this validation of the batch is already recorded with other content (other stagers or another four-eyes setting); nothing was written.";

    /// <summary>The <see cref="DecisionRecordRefusalReason.ReviewInvalid"/> message when the recorded approval's content hash cannot be read.</summary>
    internal const string ImportBatchContentUnreadableRefusal =
        "This batch's approval is already recorded, but the recorded content cannot be read; nothing was written.";

    /// <summary>
    /// spaarke-data-onboarding-r1 task 036c (FR-03): writes the ONE Decision Record of an import batch approval, filed under the batch and
    /// keyed by <see cref="ImportBatchDecisionKey"/> (batch, report hash, mapping version, policy hash, approver, validation cycle), with a
    /// derived record id (<see cref="DecisionRecordIdOf"/>), so a retry or a concurrent attempt by the same approver in the same cycle finds the
    /// first record and writes nothing. A record under the key with other content (other stagers or four-eyes setting) is refused
    /// (<see cref="DecisionRecordRefusalReason.ReviewInvalid"/>, other content). An
    /// additive entry point beside the Procedure entry (D-100 shape): below the request it is the SAME code: <see cref="Content"/>,
    /// <see cref="FiledAndOwnedAsync"/> (the batch filed through the shared regarding builder's Decision Record map, uac-r2's owner answer:
    /// the configured approver team) and the one <see cref="CreateAsync"/>.
    /// </summary>
    /// <remarks>
    /// <para><b>Closed field semantics.</b> Class: the catalog's (Judgement). Outcome: Authorized. Action code: <c>onboarding.batch.approve</c>
    /// (the code the batch store requires of an approval link). Confirmer: the approver. One taken step with the approved values. Facts: the
    /// batch, the report hash, the mapping version, the trigger policy hash, the fallback team, the approver, the stager (<c>sprk_stagedby</c>) and every stage
    /// run's person, whether four-eyes was on, and the report file. No core, no policy version, no Signal, no assignee.</para>
    /// </remarks>
    /// <exception cref="DecisionRecordRefusedException">The only exception type (besides cancellation): the request is invalid, the lookup
    /// faulted (<see cref="DecisionRecordRefusalReason.ImportBatchLookupFailed"/>), the batch cannot be filed, the owner was refused, or the
    /// create failed. Nothing was written (after a create timeout the row may exist; a retry finds it by its key).</exception>
    public async Task<DecisionRecordWriteResult> WriteImportBatchDecisionAsync(ImportBatchDecisionRecordRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        try
        {
            var plan = ValidateImportBatch(request);
            var subject = new DecisionRecordRef(ImportBatchSubjectEntity, request.BatchId);
            var key = ImportBatchDecisionKey.IdOf(
                request.BatchId, request.ReportHash, request.MappingVersion, request.TriggerPolicyHash, request.ApproverSystemUserId,
                request.ValidatedOn);
            var recorded = await FindImportBatchRecordsAsync(subject, key, ct).ConfigureAwait(false);
            const string otherCodeRefusal = "This batch's approval key is already recorded with another onboarding decision; nothing was written.";
            var (existing, hash) = AlreadyRecordedOrRefuse(
                recorded,
                Spaarke.Dataverse.Onboarding.ImportBatchStore.ApprovalActionCode,
                () => ImportBatchDecisionHash(request),
                otherCodeRefusal,
                ImportBatchOtherContentRefusal,
                ImportBatchContentUnreadableRefusal);

            if (existing.Id != Guid.Empty)
            {
                return AlreadyRecorded(existing, plan);
            }

            DecisionRecordWriteResult written;
            try
            {
                written = await CreateAsync(
                        ImportBatchReview(request, plan, key) with { ReviewHash = hash },
                        plan with { RecordId = RecordIdFor(KeyedEntry.ImportBatch, key) },
                        resolvedOwner: null,
                        ct)
                    .ConfigureAwait(false);
            }
            catch (DerivedRecordIdTakenException taken)
            {
                // A concurrent attempt of this approval created the record first. The same lookup and EXACTLY the same rules as above.
                var stored = await FindImportBatchRecordsAsync(subject, key, ct).ConfigureAwait(false);
                var (found, _) = AlreadyRecordedOrRefuse(
                    stored, Spaarke.Dataverse.Onboarding.ImportBatchStore.ApprovalActionCode, () => hash, otherCodeRefusal,
                    ImportBatchOtherContentRefusal, ImportBatchContentUnreadableRefusal);
                if (found.Id != Guid.Empty)
                {
                    await FinishIfThisCallsRecordAsync(taken, found.Id).ConfigureAwait(false);
                    return AlreadyRecorded(found, plan);
                }

                throw DerivedRecordIdNotAnswered(DecisionRecordRefusalReason.ImportBatchLookupFailed, taken);
            }

            return written with { ConfirmedByUserId = request.ApproverSystemUserId };
        }
        catch (DecisionRecordRefusedException ex)
        {
            LogRefusal(request.BatchId, ex);
            throw;
        }

        DecisionRecordWriteResult AlreadyRecorded((Guid Id, Guid? ConfirmedBy, string Code, string? Hash) existing, Plan plan)
        {
            _logger.LogInformation(
                "Import batch {BatchId}: approval already recorded as Decision Record {RecordId}; nothing written.", request.BatchId, existing.Id);
            return new DecisionRecordWriteResult(existing.Id, plan.Class, [])
            {
                AlreadyRecorded = true,
                ConfirmedByUserId = existing.ConfirmedBy,
            };
        }
    }

    /// <summary>
    /// A stable hash of what the batch approval IS, stored in <c>sprk_steps</c> beside the key (the billing hash's shape). Covered: the code,
    /// the batch, the approver, the report hash, the mapping version, the policy hash, the validation cycle, the stager, every stage run's
    /// person (ordered), the four-eyes state and the report file. Not covered: the decision time (an honest retry has another) and the
    /// batch's creator, the policy request's author (task 048), the fallback team and who chose it (task 035) (additive: in the facts only, so records
    /// written before them keep their hash).
    /// </summary>
    internal static string ImportBatchDecisionHash(ImportBatchDecisionRecordRequest r)
    {
        ArgumentNullException.ThrowIfNull(r);
        var canonical = new
        {
            code = Spaarke.Dataverse.Onboarding.ImportBatchStore.ApprovalActionCode,
            batch = r.BatchId,
            approver = r.ApproverSystemUserId,
            reportHash = r.ReportHash.ToLowerInvariant(),
            mappingVersion = r.MappingVersion,
            policyHash = r.TriggerPolicyHash.ToLowerInvariant(),
            validatedOn = ImportBatchDecisionCycle(r.ValidatedOn),
            stagedBy = r.StagedBy,
            stageRunPersons = (r.StageRunPersons ?? []).Select(p => p?.ToString("D", CultureInfo.InvariantCulture) ?? string.Empty)
                .Order(StringComparer.Ordinal).ToArray(),
            fourEyes = r.FourEyesRequired,
            reportFile = r.ReportFileId,
        };
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(canonical))));
    }

    /// <summary>The validation cycle as the content hash and the facts state it: UTC, round-trip text.</summary>
    private static string ImportBatchDecisionCycle(DateTime validatedOn) =>
        (validatedOn.Kind == DateTimeKind.Local ? validatedOn.ToUniversalTime() : DateTime.SpecifyKind(validatedOn, DateTimeKind.Utc))
            .ToString("O", CultureInfo.InvariantCulture);

    /// <summary>The batch approval's facts (<c>sprk_factsnapshot</c>): ids, hashes, the version and the four-eyes state; never content.</summary>
    internal static IReadOnlyDictionary<string, object?> ImportBatchFactsOf(ImportBatchDecisionRecordRequest r) =>
        new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["batchId"] = r.BatchId,
            ["approver"] = r.ApproverSystemUserId,
            // uac-r2 gate K-b: the store reads these five back (ImportBatchStore.ApprovalFact*) and refuses Validated to Approved unless
            // they equal the approved columns written and the validation cycle read.
            [Spaarke.Dataverse.Onboarding.ImportBatchStore.ApprovalFactReportHash] = r.ReportHash.ToLowerInvariant(),
            [Spaarke.Dataverse.Onboarding.ImportBatchStore.ApprovalFactMappingVersion] = r.MappingVersion,
            [Spaarke.Dataverse.Onboarding.ImportBatchStore.ApprovalFactTriggerPolicyHash] = r.TriggerPolicyHash.ToLowerInvariant(),
            [Spaarke.Dataverse.Onboarding.ImportBatchStore.ApprovalFactValidatedOn] = ImportBatchDecisionCycle(r.ValidatedOn),
            [Spaarke.Dataverse.Onboarding.ImportBatchStore.ApprovalFactFallbackTeam] = r.FallbackTeamId?.ToString("D"),
            ["stagedBy"] = r.StagedBy,
            ["stageRunPersons"] = (r.StageRunPersons ?? []).ToArray(),
            ["fourEyes"] = r.FourEyesRequired ? "on" : "off",
            ["reportFileId"] = r.ReportFileId,
            ["createdBy"] = r.CreatedBy,
            ["policyRequestedBy"] = r.PolicyRequestedBy,
            ["fallbackTeamBy"] = r.FallbackTeamBy,
        };

    /// <summary>The review shape the shared builders read: no policy version, no core, no Signal, no assignee; filed under the batch.</summary>
    private static DecisionRecordRequest ImportBatchReview(ImportBatchDecisionRecordRequest r, Plan plan, Guid key) => new(
        ReviewId: key,
        PolicyVersionId: Guid.Empty,
        Core: null,
        ItemSubject: new DecisionRecordRef(ImportBatchSubjectEntity, r.BatchId),
        ConfirmedByUserId: r.ApproverSystemUserId,
        DecidedOn: r.DecidedOn,
        Steps: plan.Steps.Select(s => s.Step).ToList(),
        FollowOns: [],
        GateTier: Ai.PublicContracts.DecisionGateTier.ToText(Ai.PublicContracts.DecisionGateTier.Resolve(plan.Steps[0].Def.Gate!)),
        ResolvedSignalIds: [],
        FactValues: ImportBatchFactsOf(r),
        DeciderRole: ImportBatchDeciderRole,
        Because: null,
        Reason: null);

    /// <summary>The batch approval's checks, with no I/O, and the plan its record is built from.</summary>
    private static Plan ValidateImportBatch(ImportBatchDecisionRecordRequest r)
    {
        static DecisionRecordRefusedException Invalid(string message) => new(DecisionRecordRefusalReason.ReviewInvalid, message);

        if (!DecisionActionCatalog.TryGetOnboarding(Spaarke.Dataverse.Onboarding.ImportBatchStore.ApprovalActionCode, out var definition)
            || definition.Gate is null)
        {
            throw new DecisionRecordRefusedException(
                DecisionRecordRefusalReason.RecordClassUnderivable,
                "The batch approval is not an onboarding action in the catalog, so the record class cannot be derived.");
        }

        if (r.BatchId == Guid.Empty) throw Invalid("BatchId is required.");
        if (r.ApproverSystemUserId == Guid.Empty) throw Invalid("ApproverSystemUserId is required: a batch approval is always a person's.");
        if (string.IsNullOrWhiteSpace(r.ReportHash) || r.ReportHash.Length > 128) throw Invalid("ReportHash is required (at most 128 characters).");
        if (string.IsNullOrWhiteSpace(r.TriggerPolicyHash) || r.TriggerPolicyHash.Length > 128)
            throw Invalid("TriggerPolicyHash is required (at most 128 characters).");
        if (r.MappingVersion < 0) throw Invalid("MappingVersion cannot be negative.");
        if (r.ReportFileId == Guid.Empty) throw Invalid("ReportFileId is required: the approval names the report it covers.");
        if (r.ValidatedOn == default) throw Invalid("ValidatedOn is required: the approval names the validation cycle it covers.");
        if (r.StageRunPersons is null) throw Invalid("StageRunPersons is required (empty when the batch has no stage run).");
        if (r.FallbackTeamId == Guid.Empty) throw Invalid("FallbackTeamId is a team's id, or null when the batch has no fallback team.");
        if (r.FourEyesRequired
            && (r.StagedBy is not { } stager || stager == Guid.Empty || r.StageRunPersons.Count == 0 || r.StageRunPersons.Any(p => p is null || p == Guid.Empty)
                || r.CreatedBy is not { } creator || creator == Guid.Empty || r.PolicyRequestedBy is not { } requester || requester == Guid.Empty
                || r.FallbackTeamBy == Guid.Empty || (r.FallbackTeamId is not null && r.FallbackTeamBy is null)))
        {
            throw Invalid("With four-eyes on, the creator, the policy request's author, the stager, every stage run's person and who chose the fallback team are known.");
        }

        if (r.FourEyesRequired
            && (r.StagedBy == r.ApproverSystemUserId || r.StageRunPersons.Contains(r.ApproverSystemUserId) || r.CreatedBy == r.ApproverSystemUserId
                || r.PolicyRequestedBy == r.ApproverSystemUserId || r.FallbackTeamBy == r.ApproverSystemUserId))
        {
            throw Invalid("With four-eyes on, the approver cannot be a person who created, staged or validated the batch, wrote its policy request, or chose or cleared its fallback team.");
        }

        var values = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["reportHash"] = r.ReportHash.ToLowerInvariant(),
            ["mappingVersion"] = r.MappingVersion,
            ["triggerPolicyHash"] = r.TriggerPolicyHash.ToLowerInvariant(),
            ["reportFileId"] = r.ReportFileId,
        };
        var step = new DecisionRecordStep(definition.Code, Taken: true, values, "Approved", [new DecisionRecordRef("sprk_storedfile", r.ReportFileId)]);
        var steps = new List<(DecisionRecordStep Step, DecisionActionDefinition Def)> { (step, definition) };
        var recordClass = definition.RecordClass == DecisionRecordClass.Judgement ? RecordedDecisionClass.Judgement : RecordedDecisionClass.Routine;
        return new Plan(recordClass, AuthorizedOutcome, steps, steps, Name: "Approval: import batch");
    }

    /// <summary>The import batch approvals already written under this key (the billing lookup's own query, narrowed to the onboarding codes).</summary>
    /// <exception cref="DecisionRecordRefusedException"><see cref="DecisionRecordRefusalReason.ImportBatchLookupFailed"/>: the lookup faulted.</exception>
    private Task<IReadOnlyList<(Guid Id, Guid? ConfirmedBy, string Code, string? Hash)>> FindImportBatchRecordsAsync(
        DecisionRecordRef subject, Guid key, CancellationToken ct) =>
        FindKeyedRecordsAsync(
            subject,
            key,
            ImportBatchLookupCodes,
            static code => DecisionActionCatalog.TryGetOnboarding(code, out _),
            DecisionRecordRefusalReason.ImportBatchLookupFailed,
            "Whether the onboarding decision's Decision Record (batch approval, match confirmation or Don't Monitor count) already exists could not be checked, so nothing was written.",
            ct);

    // ── spaarke-data-onboarding-r1 task 044: what a batch created with Don't Monitor ─────────────────────────────────────────────────

    /// <summary>
    /// Writes the ONE Decision Record that states how many records an import batch created with Don't Monitor, filed under the batch and owned
    /// as its approval is, keyed by <see cref="ImportBatchDontMonitorDecisionKey"/> with a derived record id: a repeat, by whomever, finds the
    /// first record and writes nothing, and one with other counts is refused. An additive entry point beside
    /// <see cref="WriteImportBatchDecisionAsync"/>, over the same content, filing, owner and create.
    /// </summary>
    /// <remarks>Class Judgement, outcome Authorized, code <c>onboarding.batch.dontmonitor</c>. The facts hold the batch, the policy's hash, the
    /// count of each table and the total: no record id and no value. Without a flagged record there is no decision: a total of 0 is refused.</remarks>
    /// <exception cref="DecisionRecordRefusedException">The only exception type (besides cancellation), as for the approval.</exception>
    public async Task<DecisionRecordWriteResult> WriteImportBatchDontMonitorDecisionAsync(
        ImportBatchDontMonitorRecordRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        try
        {
            var (plan, facts) = ValidateImportBatchDontMonitor(request);
            var subject = new DecisionRecordRef(ImportBatchSubjectEntity, request.BatchId);
            var key = ImportBatchDontMonitorDecisionKey.IdOf(request.BatchId, request.TriggerPolicyHash);
            var (existing, hash) = await RecordedAsync().ConfigureAwait(false);
            if (existing.Id != Guid.Empty)
            {
                return AlreadyRecorded(existing);
            }

            try
            {
                var written = await CreateAsync(
                        ImportBatchDontMonitorReview(request, plan, facts, key) with { ReviewHash = hash },
                        plan with { RecordId = RecordIdFor(KeyedEntry.ImportBatchDontMonitor, key) }, resolvedOwner: null, ct).ConfigureAwait(false);
                return written with { ConfirmedByUserId = request.ConfirmedByUserId };
            }
            catch (DerivedRecordIdTakenException taken)
            {
                var (found, _) = await RecordedAsync().ConfigureAwait(false);
                if (found.Id == Guid.Empty)
                {
                    throw DerivedRecordIdNotAnswered(DecisionRecordRefusalReason.ImportBatchLookupFailed, taken);
                }

                await FinishIfThisCallsRecordAsync(taken, found.Id).ConfigureAwait(false);
                return AlreadyRecorded(found);
            }

            // The content is the facts: the person is not part of it, so a repeat by another person is the same decision.
            async Task<((Guid Id, Guid? ConfirmedBy, string Code, string? Hash) Existing, string Hash)> RecordedAsync() => AlreadyRecordedOrRefuse(
                await FindImportBatchRecordsAsync(subject, key, ct).ConfigureAwait(false),
                DecisionActionCatalog.ImportBatchDontMonitorCode,
                () => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(facts)))),
                "This batch's Don't Monitor key is already recorded with another onboarding decision; nothing was written.",
                "This batch's Don't Monitor count is already recorded with other counts; nothing was written.",
                "This batch's Don't Monitor count is already recorded, but the recorded content cannot be read; nothing was written.");

            DecisionRecordWriteResult AlreadyRecorded((Guid Id, Guid? ConfirmedBy, string Code, string? Hash) record) =>
                new(record.Id, plan.Class, []) { AlreadyRecorded = true, ConfirmedByUserId = record.ConfirmedBy };
        }
        catch (DecisionRecordRefusedException ex)
        {
            LogRefusal(request.BatchId, ex);
            throw;
        }
    }

    private static DecisionRecordRequest ImportBatchDontMonitorReview(
        ImportBatchDontMonitorRecordRequest r, Plan plan, IReadOnlyDictionary<string, object?> facts, Guid key) => new(
        ReviewId: key,
        PolicyVersionId: Guid.Empty,
        Core: null,
        ItemSubject: new DecisionRecordRef(ImportBatchSubjectEntity, r.BatchId),
        ConfirmedByUserId: r.ConfirmedByUserId,
        DecidedOn: r.DecidedOn,
        Steps: plan.Steps.Select(s => s.Step).ToList(),
        FollowOns: [],
        GateTier: Ai.PublicContracts.DecisionGateTier.ToText(Ai.PublicContracts.DecisionGateTier.Resolve(plan.Steps[0].Def.Gate!)),
        ResolvedSignalIds: [],
        FactValues: facts,
        DeciderRole: ImportBatchDeciderRole,
        Because: null,
        Reason: null);

    private static (Plan Plan, IReadOnlyDictionary<string, object?> Facts) ValidateImportBatchDontMonitor(ImportBatchDontMonitorRecordRequest r)
    {
        static DecisionRecordRefusedException Invalid(string message) => new(DecisionRecordRefusalReason.ReviewInvalid, message);

        if (!DecisionActionCatalog.TryGetOnboarding(DecisionActionCatalog.ImportBatchDontMonitorCode, out var definition) || definition.Gate is null)
        {
            throw new DecisionRecordRefusedException(
                DecisionRecordRefusalReason.RecordClassUnderivable,
                "The batch's Don't Monitor count is not an onboarding action in the catalog, so the record class cannot be derived.");
        }

        if (r.BatchId == Guid.Empty) throw Invalid("BatchId is required.");
        if (r.ConfirmedByUserId == Guid.Empty) throw Invalid("ConfirmedByUserId is required: the release of a batch is always a person's.");
        if (string.IsNullOrWhiteSpace(r.TriggerPolicyHash) || r.TriggerPolicyHash.Length > 128)
            throw Invalid("TriggerPolicyHash is required (at most 128 characters).");
        if (r.FlaggedByTable is null || r.FlaggedByTable.Any(t => t.Value < 0 || !Spaarke.Dataverse.Bulk.LandingColumns.MonitoringStampTables.Contains(t.Key)))
            throw Invalid("FlaggedByTable holds a count of 0 or more for each table whose rows a load may create with Don't Monitor, and no other table.");

        if (r.FlaggedByTable.Keys.Distinct(StringComparer.OrdinalIgnoreCase).Count() != r.FlaggedByTable.Count)
            throw Invalid("FlaggedByTable names a table twice, in letters that differ in case only.");

        var total = r.FlaggedByTable.Sum(t => (long)t.Value);
        if (total <= 0) throw Invalid("The batch created no record with Don't Monitor, so there is no decision to record.");

        var facts = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["batchId"] = r.BatchId,
            ["triggerPolicyHash"] = r.TriggerPolicyHash.ToLowerInvariant(),
            ["flaggedByTable"] = new SortedDictionary<string, int>(
                r.FlaggedByTable.Where(t => t.Value > 0).ToDictionary(t => t.Key.ToLowerInvariant(), t => t.Value), StringComparer.Ordinal),
            ["flaggedTotal"] = total,
        };
        var values = new Dictionary<string, object?>(StringComparer.Ordinal) { ["triggerPolicyHash"] = facts["triggerPolicyHash"], ["flaggedTotal"] = total };
        var steps = new List<(DecisionRecordStep Step, DecisionActionDefinition Def)>
        {
            (new DecisionRecordStep(definition.Code, Taken: true, values, "Loaded with monitoring off", null), definition),
        };
        return (new Plan(RecordedDecisionClass.Judgement, AuthorizedOutcome, steps, steps, Name: "Don't Monitor: import batch"), facts);
    }

    // ── spaarke-data-onboarding-r1 task 034, slice 10: a person confirms a match ────────────────────────────────────────────────────

    private const string MatchFact = "match";

    /// <summary>
    /// Writes the ONE Decision Record of a confirmed pair, filed under the batch and owned as its approval is, keyed by
    /// <see cref="MatchConfirmationKey"/> with a derived record id: a repeat by the same person finds the first record and writes nothing. An
    /// additive entry point beside <see cref="WriteImportBatchDecisionAsync"/>, over the same content, filing, owner and create.
    /// </summary>
    /// <remarks>Class Judgement, outcome Authorized, code <c>onboarding.match.confirm</c>. The facts hold ids, kinds and hashes, no value of the
    /// pair. That the person may confirm is the caller's judgment; here a person who staged or created the batch is refused once more.</remarks>
    /// <exception cref="DecisionRecordRefusedException">The only exception type (besides cancellation), as for the approval.</exception>
    public async Task<DecisionRecordWriteResult> WriteMatchConfirmationAsync(MatchConfirmationRecordRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        try
        {
            var plan = ValidateMatchConfirmation(request);
            var subject = new DecisionRecordRef(ImportBatchSubjectEntity, request.BatchId);
            var key = MatchConfirmationKey.IdOf(request.BatchId, request.Match.PairId, request.Match.Hash, request.ConfirmedByUserId);
            var (existing, hash) = await RecordedAsync().ConfigureAwait(false);
            if (existing.Id != Guid.Empty)
            {
                return AlreadyRecorded(existing);
            }

            try
            {
                var written = await CreateAsync(
                        MatchConfirmationReview(request, plan, key) with { ReviewHash = hash },
                        plan with { RecordId = RecordIdFor(KeyedEntry.MatchConfirmation, key) }, resolvedOwner: null, ct).ConfigureAwait(false);
                return written with { ConfirmedByUserId = request.ConfirmedByUserId };
            }
            catch (DerivedRecordIdTakenException taken)
            {
                var (found, _) = await RecordedAsync().ConfigureAwait(false);
                if (found.Id == Guid.Empty)
                {
                    throw DerivedRecordIdNotAnswered(DecisionRecordRefusalReason.ImportBatchLookupFailed, taken);
                }

                await FinishIfThisCallsRecordAsync(taken, found.Id).ConfigureAwait(false);
                return AlreadyRecorded(found);
            }

            async Task<((Guid Id, Guid? ConfirmedBy, string Code, string? Hash) Existing, string Hash)> RecordedAsync() => AlreadyRecordedOrRefuse(
                await FindImportBatchRecordsAsync(subject, key, ct).ConfigureAwait(false),
                Spaarke.Dataverse.Onboarding.MatchPairs.ConfirmActionCode, () => MatchConfirmationHash(request),
                "This confirmation's key is already recorded with another onboarding decision; nothing was written.",
                "This confirmation is already recorded with other content; nothing was written.",
                "This confirmation is already recorded, but the recorded content cannot be read; nothing was written.");

            DecisionRecordWriteResult AlreadyRecorded((Guid Id, Guid? ConfirmedBy, string Code, string? Hash) record) =>
                new(record.Id, plan.Class, []) { AlreadyRecorded = true, ConfirmedByUserId = record.ConfirmedBy };
        }
        catch (DecisionRecordRefusedException ex)
        {
            LogRefusal(request.BatchId, ex);
            throw;
        }
    }

    /// <summary>What a confirmation IS. The stagers are in the facts only: a later stage run does not make another confirmation of it.</summary>
    internal static string MatchConfirmationHash(MatchConfirmationRecordRequest r) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        {
            code = Spaarke.Dataverse.Onboarding.MatchPairs.ConfirmActionCode,
            batch = r.BatchId,
            person = r.ConfirmedByUserId,
            match = r.Match,
        }))));

    private static DecisionRecordRequest MatchConfirmationReview(MatchConfirmationRecordRequest r, Plan plan, Guid key) => new(
        ReviewId: key,
        PolicyVersionId: Guid.Empty,
        Core: null,
        ItemSubject: new DecisionRecordRef(ImportBatchSubjectEntity, r.BatchId),
        ConfirmedByUserId: r.ConfirmedByUserId,
        DecidedOn: r.DecidedOn,
        Steps: plan.Steps.Select(s => s.Step).ToList(),
        FollowOns: [],
        GateTier: Ai.PublicContracts.DecisionGateTier.ToText(Ai.PublicContracts.DecisionGateTier.Resolve(plan.Steps[0].Def.Gate!)),
        ResolvedSignalIds: [],
        FactValues: new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["batchId"] = r.BatchId,
            ["confirmedBy"] = r.ConfirmedByUserId,
            [MatchFact] = r.Match,
            ["createdBy"] = r.CreatedBy,
            ["stagedBy"] = r.StagedBy,
            ["stageRunPersons"] = r.StageRunPersons.ToArray(),
        },
        DeciderRole: ImportBatchDeciderRole,
        Because: null,
        Reason: null);

    private static Plan ValidateMatchConfirmation(MatchConfirmationRecordRequest r)
    {
        static DecisionRecordRefusedException Invalid(string message) => new(DecisionRecordRefusalReason.ReviewInvalid, message);

        if (!DecisionActionCatalog.TryGetOnboarding(Spaarke.Dataverse.Onboarding.MatchPairs.ConfirmActionCode, out var definition) || definition.Gate is null)
        {
            throw new DecisionRecordRefusedException(
                DecisionRecordRefusalReason.RecordClassUnderivable,
                "The match confirmation is not an onboarding action in the catalog, so the record class cannot be derived.");
        }

        if (r.BatchId == Guid.Empty) throw Invalid("BatchId is required.");
        if (r.ConfirmedByUserId == Guid.Empty) throw Invalid("ConfirmedByUserId is required: a confirmation is always a person's.");
        if (r.Match?.IsValid() != true) throw Invalid("Match is required and must be a whole question about one pair.");
        if (r.CreatedBy == Guid.Empty || r.StagedBy == Guid.Empty || r.StageRunPersons is not { Count: > 0 } || r.StageRunPersons.Contains(Guid.Empty))
            throw Invalid("The creator, the stager and every stage run's person are known.");
        if (r.ConfirmedByUserId == r.CreatedBy || r.ConfirmedByUserId == r.StagedBy || r.StageRunPersons.Contains(r.ConfirmedByUserId))
            throw Invalid("A person who created or staged the batch cannot confirm its matches.");

        var values = new Dictionary<string, object?>(StringComparer.Ordinal) { ["pairId"] = r.Match.PairId, ["hash"] = r.Match.Hash };
        var step = new DecisionRecordStep(
            definition.Code, Taken: true, values, "Confirmed", r.Match.RecordId is { } record ? [new DecisionRecordRef(r.Match.Table, record)] : null);
        var steps = new List<(DecisionRecordStep Step, DecisionActionDefinition Def)> { (step, definition) };
        return new Plan(RecordedDecisionClass.Judgement, AuthorizedOutcome, steps, steps, Name: "Confirmation: import match");
    }

    /// <summary>How many records one page of <see cref="ReadMatchConfirmationsAsync"/> holds, and how many pages it reads.</summary>
    internal const int MatchPageSize = 500, MatchMaxPages = 20;

    /// <summary>
    /// The confirmations of one map run of a batch that still stand as records: written by this application, active, authorized, with the
    /// confirmation's code, about the batch, and with a person and whole facts that name the batch and that person. A record that lacks one of
    /// these is left out. Whether the person may still confirm is the caller's judgment.
    /// </summary>
    /// <exception cref="InvalidOperationException">There are more records than are read. A fault of a read propagates too.</exception>
    public async Task<IReadOnlyList<(Guid ConfirmedBy, Spaarke.Dataverse.Onboarding.MatchQuestion Match)>> ReadMatchConfirmationsAsync(
        Guid batchId, Guid mapRunId, CancellationToken ct)
    {
        var query = new QueryExpression(Table)
        {
            ColumnSet = new ColumnSet("sprk_confirmedby", "sprk_factsnapshot"),
            PageInfo = new PagingInfo { Count = MatchPageSize, PageNumber = 1 },
        };
        query.Criteria.AddCondition(SubjectLookupByEntity[ImportBatchSubjectEntity], ConditionOperator.Equal, batchId);
        query.Criteria.AddCondition("sprk_actioncode", ConditionOperator.Equal, Spaarke.Dataverse.Onboarding.MatchPairs.ConfirmActionCode);
        query.Criteria.AddCondition("sprk_decisionoutcome", ConditionOperator.Equal, AuthorizedOutcome);
        query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        query.Criteria.AddCondition("sprk_factsnapshot", ConditionOperator.Like, $"%\"mapRunId\":\"{mapRunId:D}\"%");
        WriterCreatedRecord.AddConditions(query.Criteria, await WriterUserIdAsync(ct).ConfigureAwait(false));
        query.AddOrder($"{Table}id", OrderType.Ascending);

        var found = new List<(Guid, Spaarke.Dataverse.Onboarding.MatchQuestion)>();
        while (true)
        {
            var page = await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)
                ?? throw new InvalidOperationException("The batch's match confirmations could not be read.");
            foreach (var row in page.Entities)
            {
                if (row.GetAttributeValue<EntityReference>("sprk_confirmedby") is { LogicalName: "systemuser" } person && person.Id != Guid.Empty
                    && MatchOf(row.GetAttributeValue<string>("sprk_factsnapshot"), batchId, person.Id) is { } match && match.MapRunId == mapRunId)
                {
                    found.Add((person.Id, match));
                }
            }

            if (!page.MoreRecords)
            {
                return found;
            }

            if (query.PageInfo.PageNumber >= MatchMaxPages)
            {
                throw new InvalidOperationException("The batch has more match confirmations than are read.");
            }

            query.PageInfo.PageNumber++;
            query.PageInfo.PagingCookie = page.PagingCookie;
        }
    }

    private static Spaarke.Dataverse.Onboarding.MatchQuestion? MatchOf(string? snapshot, Guid batchId, Guid person)
    {
        try
        {
            using var json = JsonDocument.Parse(snapshot ?? "{}");
            return json.RootElement.ValueKind == JsonValueKind.Object
                && json.RootElement.TryGetProperty("facts", out var facts) && facts.ValueKind == JsonValueKind.Object
                && Is(facts, "batchId", batchId) && Is(facts, "confirmedBy", person)
                && facts.TryGetProperty(MatchFact, out var match)
                && match.Deserialize<Spaarke.Dataverse.Onboarding.MatchQuestion>() is { } question && question.IsValid()
                ? question : null;
        }
        catch (JsonException)
        {
            return null;
        }

        static bool Is(JsonElement facts, string name, Guid id) =>
            facts.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.TryGetGuid(out var stated) && stated == id;
    }

    // ── spaarke-data-onboarding-r1 task 046: a person sets or clears Don't Monitor ───────────────────────────────────────────────────

    /// <summary>The decider role recorded in the fact snapshot of a Don't Monitor decision.</summary>
    internal const string DontMonitorDeciderRole = "monitoring-administrator";

    /// <summary>What a record says when the flag had the value before the request.</summary>
    internal const string DontMonitorHadTheValue =
        "the flag already had this value when this request ran";

    /// <summary>What a record says when nobody can tell who set the flag.</summary>
    internal const string DontMonitorChangeNotKnown =
        "the flag has this value; whether this request or somebody else set it is not known";

    private static readonly object[] DontMonitorLookupCodes =
        [.. DecisionActionCatalog.MonitoringActions.Select(d => d.Code).Order(StringComparer.Ordinal)];

    /// <summary>The Decision Record already written for this request (its record and request id); null when there is none. Writes nothing.</summary>
    /// <exception cref="DecisionRecordRefusedException"><see cref="DecisionRecordRefusedException.IsOtherContent"/>: the request id is recorded
    /// with another value, reason or person. <see cref="DecisionRecordRefusalReason.DontMonitorLookupFailed"/>: the lookup faulted.</exception>
    public async Task<Guid?> FindDontMonitorDecisionAsync(DontMonitorDecisionRecordRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var recorded = await FindKeyedRecordsAsync(
            request.Subject,
            DontMonitorDecisionKey.IdOf(request.Subject.Entity, request.Subject.Id, request.RequestId),
            DontMonitorLookupCodes,
            static code => DecisionActionCatalog.TryGetMonitoring(code, out _),
            DecisionRecordRefusalReason.DontMonitorLookupFailed,
            "Whether the Don't Monitor decision's Decision Record already exists could not be checked, so nothing was written.",
            ct).ConfigureAwait(false);
        if (recorded.Count == 0)
        {
            return null;
        }

        var (code, hash) = (DontMonitorCode(request.DontMonitor), DontMonitorHash(request));
        var same = recorded.FirstOrDefault(r => r.Code == code && r.Hash == hash);
        return same.Id != Guid.Empty
            ? same.Id
            : throw new DecisionRecordRefusedException(
                DecisionRecordRefusalReason.ReviewInvalid,
                "This request id is already recorded for this record with another value, reason or person; nothing was written.",
                isOtherContent: true);
    }

    /// <summary>
    /// Everything that can refuse the Decision Record of this request for good, asked before the flag is written: the request, the column sizes, the
    /// subject, the core, the owner and what the record is filed under. <see cref="WriteDontMonitorDecisionAsync"/> takes the answer and files and owns the record by it without a
    /// read of its own. Writes nothing.
    /// </summary>
    /// <exception cref="DecisionRecordRefusedException">The record would be refused, or a read faulted.</exception>
    public async Task<DontMonitorFiling> PreflightDontMonitorDecisionAsync(DontMonitorDecisionRecordRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        try
        {
            var plan = ValidateDontMonitor(request);
            _ = Content(DontMonitorReview(request, plan, core: null), plan);
            await RequireFiledAsync(request.Subject, request.Subject, ct).ConfigureAwait(false);
            var (core, derived) = await DontMonitorCoreAsync(request.Subject, ct).ConfigureAwait(false);
            var (_, owner) = await FiledAndOwnedAsync(DontMonitorReview(request, plan, core), handed: null, ct, derived).ConfigureAwait(false);
            if (!owner.Resolution.IsSecureOwner)
            {
                var gaveTheOwner = owner.Resolution.OrdinaryParent;
                await RequireFiledAsync(
                    gaveTheOwner is null ? null : new DecisionRecordRef(gaveTheOwner.EntityLogicalName, gaveTheOwner.RecordId), request.Subject, ct)
                    .ConfigureAwait(false);
            }

            return new DontMonitorFiling(core, owner);
        }
        catch (DecisionRecordRefusedException ex)
        {
            LogRefusal(request.RequestId, ex);
            throw;
        }
    }

    /// <summary>
    /// Writes the ONE Decision Record of a Don't Monitor decision, filed under the record it is about, with the filing and owner that
    /// <see cref="PreflightDontMonitorDecisionAsync"/> answered, keyed by <see cref="DontMonitorDecisionKey"/> with a derived record id. The caller
    /// looks for the key first (<see cref="FindDontMonitorDecisionAsync"/>); a concurrent attempt of the same request finds the first record.
    /// </summary>
    /// <remarks>Class Judgement, outcome Authorized, code <c>monitoring.flag.set</c> or <c>monitoring.flag.clear</c>. No Signal, no policy version and
    /// no assignee. That the person may decide is the caller's judgment.</remarks>
    /// <exception cref="DecisionRecordRefusedException">The only exception type (besides cancellation).</exception>
    public async Task<DecisionRecordWriteResult> WriteDontMonitorDecisionAsync(
        DontMonitorDecisionRecordRequest request, DontMonitorFiling filing, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(filing);
        try
        {
            var plan = ValidateDontMonitor(request);
            var review = DontMonitorReview(request, plan, filing.Core) with { ReviewHash = DontMonitorHash(request) };
            try
            {
                var written = await CreateAsync(
                    review, plan with { RecordId = RecordIdFor(KeyedEntry.DontMonitor, review.ReviewId) }, filing.Owner, ct).ConfigureAwait(false);
                return written with { ConfirmedByUserId = request.ConfirmedByUserId };
            }
            catch (DerivedRecordIdTakenException taken)
            {
                if (await FindDontMonitorDecisionAsync(request, ct).ConfigureAwait(false) is not { } found)
                {
                    throw DerivedRecordIdNotAnswered(DecisionRecordRefusalReason.DontMonitorLookupFailed, taken);
                }

                await FinishIfThisCallsRecordAsync(taken, found).ConfigureAwait(false);
                return new DecisionRecordWriteResult(found, plan.Class, []) { AlreadyRecorded = true, ConfirmedByUserId = request.ConfirmedByUserId };
            }
        }
        catch (DecisionRecordRefusedException ex)
        {
            LogRefusal(request.RequestId, ex);
            throw;
        }
    }

    /// <summary>The tables whose rows need no filing to be the subject of a Don't Monitor decision or to give its record the owner. A budget and a
    /// budget revision need a core (<see cref="DontMonitorCoreAsync"/>).</summary>
    private static readonly string[] TakenWithoutFiling =
        ["sprk_matter", "sprk_project", "sprk_workassignment", "sprk_invoice", IpFamilyTable, BudgetRevisionFiling.BudgetTable, BudgetRevisionFiling.RevisionTable];

    /// <summary>
    /// The one judgement of a record that is filed under nothing, for the record the decision is about and for the record whose business unit gave
    /// the ordinary owner. A communication and an IP right are refused, whoever owns them; a service request or another child row is refused unless a
    /// team owns it. What files a record is the ownership resolver's answer for its row (<see cref="RecordOwnershipContext.OrderedParentsOf"/>); a
    /// communication, a To Do, an event and another service request do not file a service request, and only its family files an IP right. No record,
    /// and a table on neither side, are refused.
    /// </summary>
    private async Task RequireFiledAsync(DecisionRecordRef? record, DecisionRecordRef subject, CancellationToken ct)
    {
        if (record is not null && TakenWithoutFiling.Contains(record.Entity))
        {
            return;
        }

        if (record is null || !(record.Entity == "sprk_servicerequest" || RecordOwnershipResolver.IsReparentableChild(record.Entity)))
        {
            throw Unfiled();
        }

        Entity? row;
        try
        {
            var query = new QueryExpression(record.Entity) { ColumnSet = new ColumnSet(true), TopCount = 1, NoLock = true };
            query.Criteria.AddCondition($"{record.Entity}id", ConditionOperator.Equal, record.Id);
            row = (await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities.FirstOrDefault();
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            throw new DecisionRecordRefusedException(
                DecisionRecordRefusalReason.DontMonitorLookupFailed,
                "What the record the decision is about is filed under could not be read, so nothing was written.",
                innerException: ex);
        }

        bool Files(RecordOwnershipParent parent) =>
            parent != new RecordOwnershipParent(record.Entity, record.Id)
            && !(record.Entity == "sprk_servicerequest"
                && parent.EntityLogicalName is GateSubjectEntity or "sprk_todo" or "sprk_event" or "sprk_servicerequest");

        var isFiled = row is not null && (record.Entity == IpRightTable
            ? row.GetAttributeValue<EntityReference>("sprk_familyid") is not null
            : RecordOwnershipContext.OrderedParentsOf(row).Any(Files));
        var mayBeUnfiled = record.Entity is not (GateSubjectEntity or IpRightTable)
            && row?.GetAttributeValue<EntityReference>("owningteam") is { Id: var team } && team != Guid.Empty;
        if (!isFiled && !mayBeUnfiled)
        {
            throw Unfiled();
        }

        DecisionRecordRefusedException Unfiled() =>
            new(DecisionRecordRefusalReason.SubjectUnfileable, "The record the decision is about, or the one it belongs to, is not filed; nothing was written.")
            {
                SubjectIsUnfiled = record == subject,
            };
    }

    /// <summary>
    /// The core of the record and the derivation its filing uses. A budget or a budget revision needs at least one core; a revision's filing uses
    /// the derivation of its budget (<see cref="BudgetRevisionFiling"/>).
    /// </summary>
    private async Task<(DecisionRecordCore? Core, CoreAncestorResult? Derived)> DontMonitorCoreAsync(DecisionRecordRef subject, CancellationToken ct)
    {
        if (subject.Entity is not (BudgetRevisionFiling.BudgetTable or BudgetRevisionFiling.RevisionTable))
        {
            return await ResolveBillingCoreAsync(subject, ct).ConfigureAwait(false);
        }

        static DecisionRecordRefusedException Unfileable(string why, bool? subjectIsUnfiled = null) =>
            new(DecisionRecordRefusalReason.SubjectUnfileable, $"The decision's subject cannot be filed: {why}; nothing was written.")
            {
                SubjectIsUnfiled = subjectIsUnfiled,
            };

        var (budget, ownMatter, ofBudget) = subject.Entity == BudgetRevisionFiling.BudgetTable
            ? (subject, null, null)
            : await ReadRevisionAsync(subject.Id, ct).ConfigureAwait(false) is { BudgetId: { } budgetId } revision
                ? (new DecisionRecordRef(BudgetRevisionFiling.BudgetTable, budgetId), revision.OwnMatterId, revision.Derived)
                : throw Unfileable("it is a budget revision that does not exist or names no budget");

        var (core, derived) = await ResolveBillingCoreAsync(budget, ct, ofBudget).ConfigureAwait(false);
        if (derived is not { Stamps.Count: > 0 })
        {
            throw Unfileable("the budget names no matter and no project", ownMatter is null ? budget == subject : null);
        }

        if (ownMatter is { } own && !derived.Stamps.Any(s => s.EntityType == "sprk_matter" && s.RecordId == own))
        {
            throw Unfileable("the budget revision names another matter than its budget");
        }

        return (core, derived with { For = (subject.Entity, subject.Id) });
    }

    private async Task<BudgetRevisionFiling?> ReadRevisionAsync(Guid revisionId, CancellationToken ct)
    {
        try
        {
            return await BudgetRevisionFiling.ReadAsync(
                (query, token) => _entities.RetrieveMultipleAsync(query, token), _coreAncestors, revisionId, CoreAncestorIntent.Write, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            throw new DecisionRecordRefusedException(
                DecisionRecordRefusalReason.DontMonitorLookupFailed,
                "The budget revision the decision is about could not be read, so nothing was written.",
                innerException: ex);
        }
    }

    private static string DontMonitorCode(bool dontMonitor) =>
        dontMonitor ? DecisionActionCatalog.SetDontMonitorCode : DecisionActionCatalog.ClearDontMonitorCode;

    /// <summary>What a request IS besides its key: the value, the reason and the person. What the flag or the pass was when it ran is in the facts
    /// only, so a repeat is the same request.</summary>
    internal static string DontMonitorHash(DontMonitorDecisionRecordRequest r) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        {
            code = DontMonitorCode(r.DontMonitor),
            reason = r.Reason,
            person = r.ConfirmedByUserId,
        }))));

    private static DecisionRecordRequest DontMonitorReview(DontMonitorDecisionRecordRequest r, Plan plan, DecisionRecordCore? core)
    {
        var facts = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["table"] = r.Subject.Entity,
            ["recordId"] = r.Subject.Id,
            ["dontMonitor"] = r.DontMonitor,
            ["person"] = r.ConfirmedByUserId,
            ["flagChanged"] = r.FlagChanged is { } changed ? changed : "unknown",
        };
        if (r.FlagChanged != true)
        {
            facts["note"] = r.FlagChanged == false ? DontMonitorHadTheValue : DontMonitorChangeNotKnown;
        }

        if (r.Pass is { } pass)
        {
            facts["willRaise"] = pass.WillRaise;
            facts["refused"] = pass.Refused;
            facts["standAsBaselinedWhenCleared"] = pass.StandsBaselined;
            facts["passedOverPolicies"] = pass.PassedOver;
        }
        else if (!r.DontMonitor)
        {
            facts["baselineRan"] = false;
        }

        return new DecisionRecordRequest(
            ReviewId: DontMonitorDecisionKey.IdOf(r.Subject.Entity, r.Subject.Id, r.RequestId),
            PolicyVersionId: Guid.Empty,
            Core: core,
            ItemSubject: r.Subject,
            ConfirmedByUserId: r.ConfirmedByUserId,
            DecidedOn: null,
            Steps: plan.Steps.Select(s => s.Step).ToList(),
            FollowOns: [],
            GateTier: Ai.PublicContracts.DecisionGateTier.ToText(Ai.PublicContracts.DecisionGateTier.Resolve(plan.Steps[0].Def.Gate!)),
            ResolvedSignalIds: [],
            FactValues: facts,
            DeciderRole: DontMonitorDeciderRole,
            Because: null,
            Reason: r.Reason);
    }

    private static Plan ValidateDontMonitor(DontMonitorDecisionRecordRequest r)
    {
        static DecisionRecordRefusedException Invalid(string message) => new(DecisionRecordRefusalReason.ReviewInvalid, message);

        if (!DecisionActionCatalog.TryGetMonitoring(DontMonitorCode(r.DontMonitor), out var definition) || definition.Gate is null)
        {
            throw new DecisionRecordRefusedException(
                DecisionRecordRefusalReason.RecordClassUnderivable,
                "The decision is not a monitoring action in the catalog, so the record class cannot be derived.");
        }

        if (r.Subject is null || r.Subject.Id == Guid.Empty || !SignalEvaluator.HasFlag(r.Subject.Entity))
            throw Invalid("Subject is required and must be a record of a table that has the flag.");
        if (r.RequestId == Guid.Empty) throw Invalid("RequestId is required.");
        if (r.ConfirmedByUserId == Guid.Empty) throw Invalid("ConfirmedByUserId is required: the decision is always a person's.");
        if (string.IsNullOrWhiteSpace(r.Reason) || r.Reason.Length > ReasonMaxLength) throw Invalid("Reason is required and must fit sprk_reason.");

        var (outcome, name) = (r.FlagChanged, r.DontMonitor) switch
        {
            (null, true) => ("Unknown", "Monitoring is off, by whom is not known"),
            (null, false) => ("Unknown", "Monitoring is on, by whom is not known"),
            (false, true) => ("Unchanged", "Monitoring was already off"),
            (false, false) => ("Unchanged", "Monitoring was already on"),
            (true, true) => ("Set", "Monitoring turned off"),
            _ => ("Cleared", "Monitoring turned on"),
        };
        var step = new DecisionRecordStep(definition.Code, Taken: true, new Dictionary<string, object?> { ["dontMonitor"] = r.DontMonitor }, outcome);
        var steps = new List<(DecisionRecordStep Step, DecisionActionDefinition Def)> { (step, definition) };
        return new Plan(RecordedDecisionClass.Judgement, AuthorizedOutcome, steps, steps, Name: name);
    }

    // ── spaarke-ip-module-r1 task 023 criterion 4 (FR-14; owner option a, 2026-12-09): the non-routine close of an IP right ──────────

    /// <summary>The IP right table: the subject of a non-routine close's record.</summary>
    internal const string IpRightTable = "sprk_ipright";

    /// <summary>The IP family table: the one core record a right is filed under.</summary>
    internal const string IpFamilyTable = "sprk_ipfamily";

    /// <summary>
    /// Builds, WITHOUT creating it, the ONE Decision Record of a non-routine close of an IP right (abandoned, withdrawn, surrendered, stop
    /// prosecution), so the caller can create it in the same transaction as the right's close (<see cref="CommitIpCloseAsync"/>): neither
    /// lands without the other (owner option a). Below the request it is the SAME code as every other entry: <see cref="Content"/>,
    /// <see cref="FiledAndOwnedAsync"/> (filed under the right through the shared regarding builder, stamped with the right's family by
    /// <see cref="CoreAncestorResolver"/>, owned by uac-r2's answer over every parent, so a secure family makes the record secure) and the
    /// derived primary id (<see cref="DecisionRecordIdOf"/> of <see cref="IpCloseDecisionKey"/>).
    /// </summary>
    /// <remarks>
    /// <para><b>No review validation.</b> A close has no Signal, no policy version and no plan; <see cref="ValidateIpClose"/> checks what it
    /// has: an IP close code (<see cref="DecisionActionCatalog.TryGetIpClose"/>, reached only from a closed reason flagged non-routine), the
    /// right, the version read, the deciding person. Codes and ids only (ADR-015): never the right's title or number.</para>
    /// <para><b>Attribution.</b> <see cref="IpCloseDecisionRecordRequest.ConfirmedByUserId"/> is the caller the server resolved, written to
    /// <c>sprk_confirmedby</c> and, as the requester, to <c>sprk_createdbyperson</c> (<see cref="OwnershipContextOf"/>). It is outside the key.</para>
    /// <para><b>Idempotency.</b> The key is the right and the row version read for the change, so two attempts of ONE change derive one
    /// record id (Dataverse refuses the second create, and the transaction with it); a later change of the same right reads another version.</para>
    /// </remarks>
    /// <exception cref="DecisionRecordRefusedException">The only exception type (besides cancellation): the request is invalid, the reason has no
    /// IP close code, the right cannot be filed under exactly one family, or the owner was refused. Nothing was read for a write, nothing written.</exception>
    internal async Task<IpCloseDecisionRecord> BuildIpCloseDecisionAsync(IpCloseDecisionRecordRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var reviewId = request.RightId;
        try
        {
            var plan = ValidateIpClose(request);
            reviewId = IpCloseDecisionKey.IdOf(request.RightId, request.RowVersion);
            var (entity, secureOwnerTeamId) = await IpRightRowAsync(IpCloseReview(request, plan, reviewId), plan, "close", ct).ConfigureAwait(false);
            return IpCloseDecisionRecord.Of(entity.Id, entity, plan.Class, secureOwnerTeamId);
        }
        catch (DecisionRecordRefusedException ex)
        {
            LogRefusal(reviewId, ex);
            throw;
        }
    }

    /// <summary>
    /// Creates <paramref name="record"/> and applies <paramref name="rightUpdate"/> (the right's close, version-conditional) in ONE
    /// <c>ExecuteTransaction</c> on the writer identity's connection: both land or neither does. After it commits, a Secure-team record's owner
    /// is read back (<see cref="VerifySecureOwnerAsync"/>, never throws). Which identity runs the transaction, and the caller's access check
    /// before it, are the IP stage change's to decide (slice B); this method is only the Decision Record's side of the one write.
    /// <para>A duplicate record or a moved version can be the answer to this close's own transaction, which the Dataverse client can send
    /// once more by itself. After either, this close's stored Decision Record decides (<see cref="IpRightRecordStoredAsync"/>): when it is
    /// there, the close is saved and this method goes on as after any commit.</para>
    /// </summary>
    /// <exception cref="DecisionRecordRefusedException">This close's record is not stored, or is not known to be:
    /// <see cref="DecisionRecordRefusalReason.IpCloseAlreadyRecorded"/> (the derived id is taken),
    /// <see cref="DecisionRecordRefusalReason.IpCloseRightChanged"/> (the right's version moved),
    /// <see cref="DecisionRecordRefusalReason.DataverseAccessDenied"/>, or <see cref="DecisionRecordRefusalReason.CreateFailed"/>
    /// (after a timeout, or after a refusal whose stored record could not be read, the transaction may have committed).</exception>
    internal async Task CommitIpCloseAsync(IpCloseDecisionRecord record, UpdateRequest rightUpdate, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(rightUpdate);
        // Task 064 slice R1a: a close closes. An update that leaves the right in another lifecycle, or names no closed reason, belongs to another entry.
        if (IpRightProblem(rightUpdate, record.RecordId, record.Create, IpCloseDecisionKey.IdOf, IpCloseWords, Ip.IpStageChange.Closes) is { } problem)
        {
            throw new DecisionRecordRefusedException(DecisionRecordRefusalReason.ReviewInvalid, $"{problem}; nothing was written.");
        }

        await SendIpRightAsync(rightUpdate, record.Create, record.SecureOwnerTeamId, IpCloseWords, IpRightLook.AfterARefusal, ct).ConfigureAwait(false);
    }

    /// <summary>What the messages and the log lines of one entry say, and the two refusal reasons that are its own.</summary>
    /// <param name="Entry">The entry, with its article.</param>
    /// <param name="Change">The change of the right, without one.</param>
    /// <param name="Direction">What the entry's update must do to the right.</param>
    private sealed record IpRightWords(string Entry, string Change, string Direction, string AlreadyRecorded, string RightChanged);

    private static readonly IpRightWords IpCloseWords = new("An IP close", "close", "sets the Closed lifecycle and a closed reason",
        DecisionRecordRefusalReason.IpCloseAlreadyRecorded, DecisionRecordRefusalReason.IpCloseRightChanged);

    private static readonly IpRightWords IpReinstateWords = new("A reinstatement", "reinstatement", "sets an active lifecycle and clears the closed reason",
        DecisionRecordRefusalReason.IpReinstateAlreadyRecorded, DecisionRecordRefusalReason.IpReinstateRightChanged);

    private static readonly IpRightWords IpRightClosedWords = new("A routine close", "routine close", "sets the Closed lifecycle and a closed reason",
        DecisionRecordRefusalReason.IpRightStateAlreadyRecorded, DecisionRecordRefusalReason.IpRightStateRightChanged);

    private static readonly IpRightWords IpRightReopenedWords = new("A reopening", "reopening", "sets a lifecycle other than Closed and clears the closed reason",
        DecisionRecordRefusalReason.IpRightStateAlreadyRecorded, DecisionRecordRefusalReason.IpRightStateRightChanged);

    /// <summary>When <see cref="SendIpRightAsync"/> looks for the record itself after the transaction gave a fault.</summary>
    private enum IpRightLook
    {
        /// <summary>Never: the caller looks after a taken record id or a moved version, and logs those two refusals (<see cref="LogIpReinstateRefusal"/>).</summary>
        ByTheCaller,

        /// <summary>After a taken record id or a moved version.</summary>
        AfterARefusal,

        /// <summary>After those two, and after a fault that does not say that the transaction was refused; a record found has the same facts too.</summary>
        AfterARefusalOrNoAnswer,
    }

    /// <summary>What stops <paramref name="rightUpdate"/> and the record's <paramref name="create"/> from being the one change of the entry that
    /// <paramref name="words"/> names, or null: the checks every IP right entry makes before it sends anything. Names only, never values (ADR-015).</summary>
    /// <param name="keyOf">The entry's own key of a right and its version.</param>
    /// <param name="direction">The entry's own direction, asked of the right's update.</param>
    private static string? IpRightProblem(
        UpdateRequest rightUpdate, Guid recordId, Entity? create, Func<Guid, string, Guid> keyOf, IpRightWords words, Func<Entity, bool> direction)
    {
        // RequestName is settable on OrganizationRequest: the request must still be an Update (not a Delete/Assign renamed into this type).
        if (!string.Equals(rightUpdate.RequestName, "Update", StringComparison.Ordinal)
            || rightUpdate.Target is not { LogicalName: IpRightTable } right || rightUpdate.ConcurrencyBehavior != ConcurrencyBehavior.IfRowVersionMatches
            || string.IsNullOrWhiteSpace(right.RowVersion))
        {
            return $"{words.Entry} is written only with a version-conditional update of the IP right";
        }

        // uac-r2 review item 3 (K1): the writer holds a Global grant on sprk_ipright, so the update may carry the status columns only (never
        // sprk_familyid, an owner or a secure column): IpStageChange.NonRoutineCloseColumns, plus the right's own primary key naming this right.
        var stray = IpCloseStrayAttributes(right);
        if (right.Id == Guid.Empty || stray.Count > 0)
            return $"{words.Entry} sets only the right's status columns ({string.Join(", ", stray)} is not one)";
        if (!direction(right))
            return $"{words.Entry} {words.Direction}";

        // uac-r2 review item 1 (F4): the transaction's create is THE Decision Record of THIS change: the Decision Record table, at the id derived
        // from the right and the version the update is conditional on (so it cannot be another table's row or another change's record).
        var expectedId = DecisionRecordIdOf(keyOf(right.Id, right.RowVersion));
        if (create is not { LogicalName: Table } || create.Id != expectedId || recordId != expectedId)
            return $"{words.Entry} creates only its own Decision Record (the Decision Record table, at the id derived from the right and its version)";

        // uac-r2 round 3 (F4): nothing else rides on either request. Related records on an entity are written by Dataverse as their own rows,
        // under the writer's grant; a key addresses another row than the Id checked above; an extra request parameter changes what the message does.
        return IpCloseCarriedExtras(rightUpdate, create) is { Count: > 0 } carried
            ? $"{words.Entry} carries only the right's status columns and its own Decision Record ({string.Join(", ", carried)} is not allowed)"
            : null;
    }

    /// <summary>
    /// The ONE transaction of every IP right entry: <paramref name="rightUpdate"/> and the create of <paramref name="create"/>, both already checked by the entry
    /// (<see cref="IpRightProblem"/>). Then the steps after the commit, once: the after-create step, the owner read-back of a secure record and the log line. A
    /// change that <paramref name="look"/> finds stored after a fault goes on as after any commit, with one warning; every other fault is the refusal, logged and
    /// metered once, here unless <see cref="IpRightLook.ByTheCaller"/> says otherwise.
    /// </summary>
    /// <remarks><b>Component justification (CLAUDE.md section 11).</b> Existing: each entry sent its own transaction. Extension: the entries stay, each with its own
    /// checks of what it may send. Cost of doing nothing: four copies of one transaction, its refusals and its steps.</remarks>
    private async Task SendIpRightAsync(
        UpdateRequest rightUpdate, Entity create, Guid? secureOwnerTeamId, IpRightWords words, IpRightLook look, CancellationToken ct)
    {
        var (recordId, rightId) = (create.Id, rightUpdate.Target.Id);
        try
        {
            await _writerClient.ExecuteTransactionAsync([rightUpdate, new CreateRequest { Target = create }], ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            var refusal = IsDuplicateRecord(ex)
                ? new DecisionRecordRefusedException(words.AlreadyRecorded,
                    $"The {words.Change}'s Decision Record id is taken; nothing was written.", innerException: ex)
                : DataverseConcurrencyFault.IsVersionMismatch(ex)
                    ? new DecisionRecordRefusedException(words.RightChanged,
                        "The IP right changed after it was read; nothing was written.", innerException: ex)
                    : IsDataverseAccessDenied(ex)
                        ? new DecisionRecordRefusedException(DecisionRecordRefusalReason.DataverseAccessDenied,
                            $"Dataverse refused the {words.Change} for lack of a privilege; nothing was written.", innerException: ex)
                        : new DecisionRecordRefusedException(DecisionRecordRefusalReason.CreateFailed,
                            $"The {words.Change} transaction failed; the right and its record may not have been written.", innerException: ex);

            var ownOrRepeat = refusal.Reason == words.AlreadyRecorded || refusal.Reason == words.RightChanged;
            if (look == IpRightLook.ByTheCaller)
            {
                if (!ownOrRepeat)
                    LogRefusal(recordId, refusal);
                throw refusal;
            }

            var noAnswer = refusal.Reason == DecisionRecordRefusalReason.CreateFailed && !Ip.IpKeyFieldChange.TransactionRefused(ex);
            var stored = ownOrRepeat || (noAnswer && look == IpRightLook.AfterARefusalOrNoAnswer)
                ? await IpRightRecordStoredAsync(recordId, create, sameFacts: look == IpRightLook.AfterARefusalOrNoAnswer).ConfigureAwait(false)
                : false;
            if (stored is null && ownOrRepeat)
            {
                // The inner fault says that the outcome is not known, so the refusal is not answered as one.
                refusal = new DecisionRecordRefusedException(DecisionRecordRefusalReason.CreateFailed,
                    $"The {words.Change} transaction was refused, and whether it is stored could not be read.",
                    innerException: Ip.IpProcessingJobStore.NotKnownWhetherStored());
            }

            if (stored is not true)
            {
                LogRefusal(recordId, refusal);
                throw refusal;
            }

            LogIpRightStored(recordId, rightId, words, ex);
        }

        // #4948: directly after the commit, before the owner read-back.
        await _restamp.RestampAfterCreateAsync(Table, recordId, create.Attributes.Keys.ToArray(), _logger, "Decision Record").ConfigureAwait(false);
        await AfterIpRightStampAsync(recordId, secureOwnerTeamId, rightId, words, ct).ConfigureAwait(false);
    }

    /// <summary>The one line of a change that ended in <paramref name="fault"/> and is stored: a warning, never a failure of the writer.</summary>
    private void LogIpRightStored(Guid recordId, Guid rightId, IpRightWords words, Exception fault) =>
        _logger.LogWarning("Decision Record {RecordId}: the {Change} of IP right {RightId} ended in a fault ({ExceptionType}) and is stored | Code: {Code}",
            recordId, words.Change, rightId, fault.GetType().Name, Ip.IpProcessingJobStore.LandedAfterFaultCode);

    /// <summary>What follows the after-create step of an IP right's Decision Record, committed now or found stored: the owner read-back of a secure
    /// record, then the log line. The after-create step itself stands in the member that sends the create (<c>DirectCreateRestampGuardTests</c>).</summary>
    private async Task AfterIpRightStampAsync(Guid recordId, Guid? secureOwnerTeamId, Guid rightId, IpRightWords words, CancellationToken ct)
    {
        if (secureOwnerTeamId is { } expectedTeam)
        {
            await VerifySecureOwnerAsync(recordId, expectedTeam, ct).ConfigureAwait(false);
        }

        _logger.LogInformation("Decision Record {RecordId} written with the {Change} of IP right {RightId}.", recordId, words.Change, rightId);
    }

    /// <summary>The row of an IP right's Decision Record, at the id derived from <paramref name="review"/>'s key, and the Secure Record Owners team when its owner
    /// is one: the right's one core record (its family) as the decision context, the content, the filing and the owner. It writes nothing.</summary>
    /// <param name="change">The change, for the refusal.</param>
    /// <exception cref="DecisionRecordRefusedException">The right cannot be filed under exactly one family, its filing failed, or the owner was refused.</exception>
    private async Task<(Entity Row, Guid? SecureOwnerTeamId)> IpRightRowAsync(DecisionRecordRequest review, Plan plan, string change, CancellationToken ct)
    {
        var (core, derived) = await ResolveBillingCoreAsync(review.ItemSubject!, ct).ConfigureAwait(false);
        if (core is null || !string.Equals(core.EntityLogicalName, IpFamilyTable, StringComparison.OrdinalIgnoreCase))
        {
            throw new DecisionRecordRefusedException(
                DecisionRecordRefusalReason.SubjectUnfileable,
                $"The IP right is not filed under exactly one family, so its {change} cannot be recorded; nothing was written.");
        }

        review = review with { Core = core };
        var content = Content(review, plan);
        var (entity, owner) = await FiledAndOwnedAsync(review, handed: null, ct, derived).ConfigureAwait(false);
        foreach (var (column, value) in content)
        {
            entity[column] = value;
        }

        entity.Id = DecisionRecordIdOf(review.ReviewId);
        return (entity, owner.Resolution.IsSecureOwner ? owner.Resolution.OwningTeamId : null);
    }

    /// <summary>
    /// Whether THIS change's Decision Record is stored: the row at the record's id, created by the writer (<see cref="WriterCreatedRecord"/>), with
    /// the decider and the action code of <paramref name="create"/>, and with <paramref name="sameFacts"/> its fact snapshot. The transaction is atomic, so that
    /// record says that the change was saved, whatever the right holds by now. <c>false</c>: it is not there, or the record to create names no decider or no action code.
    /// <c>null</c>: not read within <see cref="Ip.IpProcessingJobStore.MaxLandingRead"/>. Read as the application, as every other query of this class, with no request token.
    /// Never throws.
    /// </summary>
    /// <param name="sameFacts">For an entry whose action code does not say what was decided: two requests on one version can hold different facts.</param>
    private async Task<bool?> IpRightRecordStoredAsync(Guid recordId, Entity create, bool sameFacts)
    {
        // Both are conditions of the read, so without either there is nothing that would tell this change's record from another.
        if (create.GetAttributeValue<EntityReference>("sprk_confirmedby") is not { Id: var decider } || decider == Guid.Empty
            || create.GetAttributeValue<string>("sprk_actioncode") is not { Length: > 0 } actionCode)
        {
            return false;
        }

        try
        {
            using var time = new CancellationTokenSource(Ip.IpProcessingJobStore.MaxLandingRead, _timeProvider);
            // No NoLock: only a committed row says that the change is saved.
            var query = new QueryExpression(Table) { ColumnSet = sameFacts ? new ColumnSet("sprk_factsnapshot") : new ColumnSet(false), TopCount = 1 };
            query.Criteria.AddCondition($"{Table}id", ConditionOperator.Equal, recordId);
            query.Criteria.AddCondition("sprk_confirmedby", ConditionOperator.Equal, decider);
            query.Criteria.AddCondition("sprk_actioncode", ConditionOperator.Equal, actionCode);
            // Each wait ends at the limit, also where the call itself does not end with its token.
            WriterCreatedRecord.AddConditions(query.Criteria, await WriterUserIdAsync(time.Token).WaitAsync(time.Token).ConfigureAwait(false));
            var rows = await _entities.RetrieveMultipleAsync(query, time.Token).WaitAsync(time.Token).ConfigureAwait(false)
                       ?? throw new InvalidOperationException("The read was not answered.");
            return rows.Entities.Count > 0 && (!sameFacts || string.Equals(rows.Entities[0].GetAttributeValue<string>("sprk_factsnapshot"),
                create.GetAttributeValue<string>("sprk_factsnapshot"), StringComparison.Ordinal));
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Decision Record {RecordId}: whether it is stored is not known, it was not read ({ExceptionType}).",
                recordId, ex.GetType().Name);
            return null;
        }
    }

    /// <summary>The request parameters an IP close's update may carry: its target and the version condition (what the stage route builds).</summary>
    private static readonly string[] IpCloseUpdateParameters = ["Target", "ConcurrencyBehavior"];

    /// <summary>uac-r2 round 3 (F4): what <paramref name="rightUpdate"/> or the record's <paramref name="create"/> carries beyond the close: related
    /// records or alternate keys on either entity (the right is addressed by its Id, the record by its derived Id), and any request parameter other
    /// than <see cref="IpCloseUpdateParameters"/>. The create REQUEST is built inside <see cref="SendIpRightAsync"/> (one <c>newobj</c>, IL-pinned)
    /// with only its target, so its parameters are not the caller's to set. Names only, never values (ADR-015). Empty when nothing extra rides along.</summary>
    internal static IReadOnlyList<string> IpCloseCarriedExtras(UpdateRequest rightUpdate, Entity create)
    {
        var extras = new List<string>();
        if (rightUpdate.Target.RelatedEntities.Count > 0)
            extras.Add("related records on the right");
        if (create.RelatedEntities.Count > 0)
            extras.Add("related records on the Decision Record");
        if (rightUpdate.Target.KeyAttributes.Count > 0)
            extras.Add("a key on the right");
        if (create.KeyAttributes.Count > 0)
            extras.Add("a key on the Decision Record");
        extras.AddRange(rightUpdate.Parameters.Keys.Where(k => !IpCloseUpdateParameters.Contains(k, StringComparer.Ordinal)).Select(k => $"the parameter {k}"));
        return extras;
    }

    /// <summary>The right's primary key column: allowed on the close's update only when it names the update's own right.</summary>
    private const string IpRightPrimaryKey = "sprk_iprightid";

    /// <summary>uac-r2 review item 3: the attributes of <paramref name="right"/> outside <see cref="Ip.IpStageChange.NonRoutineCloseColumns"/>
    /// (the primary key is allowed only when it equals the target's id). Empty when the update is the close's own column set.</summary>
    internal static IReadOnlyList<string> IpCloseStrayAttributes(Entity right)
    {
        var stray = new List<string>();
        foreach (var (column, value) in right.Attributes)
        {
            if (Ip.IpStageChange.NonRoutineCloseColumns.Contains(column, StringComparer.Ordinal))
                continue;
            if (string.Equals(column, IpRightPrimaryKey, StringComparison.Ordinal) && value is Guid id && id == right.Id)
                continue;
            stray.Add(column);
        }

        return stray;
    }

    /// <summary>The non-routine close's checks, with no I/O, and the plan its record is built from (one taken step, Judgement, Authorized).</summary>
    private static Plan ValidateIpClose(IpCloseDecisionRecordRequest r)
    {
        static DecisionRecordRefusedException Invalid(string message) => new(DecisionRecordRefusalReason.ReviewInvalid, message);

        if (r.RightId == Guid.Empty) throw Invalid("RightId is required.");
        if (string.IsNullOrWhiteSpace(r.RowVersion)) throw Invalid("RowVersion is required: the record's key is the version the close was decided on.");
        if (r.ClosedReasonId == Guid.Empty || r.StageId == Guid.Empty) throw Invalid("The closed reason and the stage are required.");
        if (r.ConfirmedByUserId == Guid.Empty) throw Invalid("ConfirmedByUserId is required: a close is always a person's decision.");
        if (string.IsNullOrWhiteSpace(r.StageCode)) throw Invalid("StageCode is required.");

        // Only a closed reason the catalog maps (a non-routine one) has a code; any other, a firm-added non-routine reason included, is refused.
        if (r.ClosedReasonCode is null
            || !DecisionActionCatalog.IpCloseActionCodeByClosedReason.TryGetValue(r.ClosedReasonCode, out var code)
            || !DecisionActionCatalog.TryGetIpClose(code, out var definition) || definition.Gate is null)
        {
            throw new DecisionRecordRefusedException(
                DecisionRecordRefusalReason.RecordClassUnderivable,
                "The closed reason has no IP close action in the catalog, so the record class cannot be derived; nothing was written.");
        }

        var values = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["closedReason"] = r.ClosedReasonId,
            ["stage"] = r.StageId,
        };
        var step = new DecisionRecordStep(definition.Code, Taken: true, values, "Closed", [new DecisionRecordRef(IpRightTable, r.RightId)]);
        var steps = new List<(DecisionRecordStep Step, DecisionActionDefinition Def)> { (step, definition) };
        var recordClass = definition.RecordClass == DecisionRecordClass.Judgement ? RecordedDecisionClass.Judgement : RecordedDecisionClass.Routine;
        return new Plan(recordClass, AuthorizedOutcome, steps, steps);
    }

    /// <summary>The review shape the shared builders read: no policy version, no Signal, filed under the right; <see cref="IpRightRowAsync"/> adds the family as the core.</summary>
    private static DecisionRecordRequest IpCloseReview(IpCloseDecisionRecordRequest r, Plan plan, Guid key) => new(
        ReviewId: key,
        PolicyVersionId: Guid.Empty,
        Core: null,
        ItemSubject: new DecisionRecordRef(IpRightTable, r.RightId),
        ConfirmedByUserId: r.ConfirmedByUserId,
        DecidedOn: r.DecidedOn,
        Steps: plan.Steps.Select(s => s.Step).ToList(),
        FollowOns: [],
        GateTier: Ai.PublicContracts.DecisionGateTier.ToText(Ai.PublicContracts.DecisionGateTier.Resolve(plan.Steps[0].Def.Gate!)),
        ResolvedSignalIds: [],
        FactValues: new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["rightId"] = r.RightId.ToString("D", CultureInfo.InvariantCulture),
            ["closedReason"] = r.ClosedReasonCode,
            ["stage"] = r.StageCode,
        },
        DeciderRole: "ip-right-editor",
        Because: null,
        Reason: r.ClosedReasonCode,
        DeciderContactId: r.DeciderContactId);

    // ── spaarke-ip-module-r1 task 064 slice R1a: the reinstatement of a lapsed IP right ──────────────────────────────────────────────

    /// <summary>
    /// Builds, WITHOUT creating it, the ONE Decision Record of a reinstatement, so <see cref="CommitIpReinstateAsync"/> can create it in the same
    /// transaction as the right's update: neither lands without the other. Below the request it is the SAME code as the close
    /// (<see cref="BuildIpCloseDecisionAsync"/>): <see cref="Content"/>, <see cref="FiledAndOwnedAsync"/> and the derived primary id
    /// (<see cref="IpReinstateDecisionKey.RecordIdOf"/>). What was decided is <paramref name="facts"/>, kept in <c>sprk_factsnapshot</c>.
    /// </summary>
    /// <remarks><b>Component justification (CLAUDE.md section 11).</b> Existing: <see cref="BuildIpCloseDecisionAsync"/> and
    /// <see cref="CommitIpCloseAsync"/>. Extension: the close's pair is pinned to closing (its code comes from the closed reason, its update must
    /// close), and one pair that both closes and opens could be handed either update; the shared parts are shared. Cost of doing nothing: a right
    /// is reinstated with no record of the office's decision or of the fee.</remarks>
    /// <exception cref="DecisionRecordRefusedException">The only exception type (besides cancellation): the request is invalid, the right cannot be
    /// filed under exactly one family, or the owner was refused. Nothing was written.</exception>
    internal async Task<IpReinstateDecisionRecord> BuildIpReinstateDecisionAsync(
        IpReinstatementFacts facts, Guid confirmedByUserId, DateTimeOffset decidedOn, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var reviewId = facts.RightId;
        try
        {
            var plan = ValidateIpReinstate(facts, confirmedByUserId);
            reviewId = IpReinstateDecisionKey.IdOf(facts.RightId, facts.RowVersion);
            var (entity, secureOwnerTeamId) = await IpReinstateRowAsync(facts, confirmedByUserId, decidedOn, plan, ct).ConfigureAwait(false);
            return IpReinstateDecisionRecord.Of(entity.Id, entity, secureOwnerTeamId);
        }
        catch (DecisionRecordRefusedException ex)
        {
            LogRefusal(reviewId, ex);
            throw;
        }
    }

    /// <summary>The row of a reinstatement's Decision Record, at its derived id, and the Secure Record Owners team when its owner is one. It
    /// writes nothing. Only <see cref="BuildIpReinstateDecisionAsync"/> makes a record that can be committed from it.</summary>
    /// <exception cref="DecisionRecordRefusedException">The right cannot be filed under exactly one family, its filing failed, or the owner was refused.</exception>
    private Task<(Entity Row, Guid? SecureOwnerTeamId)> IpReinstateRowAsync(
        IpReinstatementFacts facts, Guid confirmedByUserId, DateTimeOffset decidedOn, Plan plan, CancellationToken ct) =>
        IpRightRowAsync(new DecisionRecordRequest(
            ReviewId: IpReinstateDecisionKey.IdOf(facts.RightId, facts.RowVersion),
            PolicyVersionId: Guid.Empty,
            Core: null,
            ItemSubject: new DecisionRecordRef(IpRightTable, facts.RightId),
            ConfirmedByUserId: confirmedByUserId,
            DecidedOn: decidedOn,
            Steps: plan.Steps.Select(s => s.Step).ToList(),
            FollowOns: [],
            GateTier: Ai.PublicContracts.DecisionGateTier.ToText(Ai.PublicContracts.DecisionGateTier.Resolve(plan.Steps[0].Def.Gate!)),
            ResolvedSignalIds: [],
            FactValues: facts.ToFactValues(),
            DeciderRole: "ip-right-editor",
            Because: null,
            Reason: null), plan, "reinstatement", ct);

    /// <summary>
    /// Creates <paramref name="record"/> and applies <paramref name="rightUpdate"/> (the right's move to an active stage, version-conditional) in ONE
    /// <c>ExecuteTransaction</c> on the writer identity's connection: both land or neither does. As strict as <see cref="CommitIpCloseAsync"/>
    /// (the same column set, version condition, derived id, and nothing else on either request), and it only OPENS: an active lifecycle and the closed
    /// reason cleared (<see cref="Ip.IpStageChange.Opens"/>).
    /// <para>After a refusal the caller decides whether the record is stored all the same, and hands a stored one to
    /// <see cref="FinishStoredIpReinstateAsync"/>, which runs the steps that follow the commit here.</para>
    /// </summary>
    /// <exception cref="DecisionRecordRefusedException">Nothing was written: <see cref="DecisionRecordRefusalReason.IpReinstateAlreadyRecorded"/>,
    /// <see cref="DecisionRecordRefusalReason.IpReinstateRightChanged"/>, <see cref="DecisionRecordRefusalReason.DataverseAccessDenied"/>,
    /// <see cref="DecisionRecordRefusalReason.ReviewInvalid"/>, or <see cref="DecisionRecordRefusalReason.CreateFailed"/> (after a timeout the
    /// transaction may have committed). The first two can also be the answer to a reinstatement that is stored. <b>Who logs it:</b> those two are not
    /// logged here: every caller looks for the record and then calls <see cref="LogIpReinstateRefusal"/>, whatever it found. Any other refusal of the
    /// transaction is logged and metered here.</exception>
    internal async Task CommitIpReinstateAsync(IpReinstateDecisionRecord record, UpdateRequest rightUpdate, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(rightUpdate);
        if (IpRightProblem(rightUpdate, record.RecordId, record.Create, IpReinstateDecisionKey.IdOf, IpReinstateWords, Ip.IpStageChange.Opens) is { } problem)
        {
            throw new DecisionRecordRefusedException(DecisionRecordRefusalReason.ReviewInvalid, $"{problem}; nothing was written.");
        }

        await SendIpRightAsync(rightUpdate, record.Create, record.SecureOwnerTeamId, IpReinstateWords, IpRightLook.ByTheCaller, ct).ConfigureAwait(false);
    }

    /// <summary>The one log line of a <see cref="CommitIpReinstateAsync"/> refused because the record's id is taken or the right's version moved. Its caller
    /// calls it once, when it has looked for the record and before any step that follows.</summary>
    /// <param name="stored">This reinstatement is stored: one warning, as for a close. Otherwise, also when that could not be read, the refusal is
    /// logged and metered as any other.</param>
    internal void LogIpReinstateRefusal(Guid recordId, Guid rightId, DecisionRecordRefusedException refusal, bool stored)
    {
        ArgumentNullException.ThrowIfNull(refusal);
        if (!stored)
        {
            LogRefusal(recordId, refusal);
            return;
        }

        LogIpRightStored(recordId, rightId, IpReinstateWords, refusal.InnerException ?? refusal);
    }

    /// <summary>
    /// The steps of <see cref="CommitIpReinstateAsync"/> after its commit, for a reinstatement whose Decision Record was found stored: the after-create
    /// step, the owner read-back of a secure record, and the log line. Called once per request that finds the record. It sends no transaction, takes no
    /// token of the request, and never throws: what comes of it changes no answer.
    /// </summary>
    /// <param name="stored">The record as <see cref="IpReinstatementRecord"/> trusts it: the one check, and the caller's to ask.</param>
    /// <param name="built">The record this request built and sent. <c>null</c>: it built none, so the row is built again from <paramref name="stored"/>'s own
    /// facts and person, for its column names and its owner only. When that is refused, fails or is not answered within
    /// <see cref="Ip.IpProcessingJobStore.MaxLandingRead"/>, no step runs and one warning says so.</param>
    /// <remarks><b>Component justification (CLAUDE.md section 11).</b> Existing: <see cref="CommitIpReinstateAsync"/>. Extension: it takes the right's update
    /// and sends it, and a repeat has neither an update nor a record to send. Need: every request that writes or finds the record runs the same
    /// steps, once.
    /// <para>With no <paramref name="built"/> the expected owner is the one of today: when the family was made secure after the record was written, the
    /// read-back can show a mismatch until the record has its new owner.</para></remarks>
    internal async Task FinishStoredIpReinstateAsync(IpReinstatementTrust.Trusted stored, IpReinstateDecisionRecord? built)
    {
        ArgumentNullException.ThrowIfNull(stored);
        var (facts, person) = (stored.Facts, stored.ConfirmedBy);
        var recordId = IpReinstateDecisionKey.RecordIdOf(facts.RightId, facts.RowVersion);
        string[] columns;
        Guid? secureOwnerTeamId;
        if (built is not null)
        {
            (columns, secureOwnerTeamId) = ([.. built.Create.Attributes.Keys], built.SecureOwnerTeamId);
        }
        else
        {
            try
            {
                using var time = new CancellationTokenSource(Ip.IpProcessingJobStore.MaxLandingRead, _timeProvider);
                // The wait ends at the limit, also where a read does not end with its token. The time of the decision is not used.
                var building = IpReinstateRowAsync(facts, person, _timeProvider.GetUtcNow(), ValidateIpReinstate(facts, person), time.Token);
                // After the limit nobody awaits it, so its fault is observed here.
                _ = building.ContinueWith(static t => _ = t.Exception, CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                var (row, team) = await building.WaitAsync(time.Token).ConfigureAwait(false);
                (columns, secureOwnerTeamId) = ([.. row.Attributes.Keys], team);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    "Decision Record {RecordId}: the reinstatement of IP right {RightId} is stored; the steps after its commit did not run | Code: {Code}",
                    recordId, facts.RightId, ex is DecisionRecordRefusedException refused ? refused.Reason : ex.GetType().Name);
                return;
            }
        }

        await _restamp.RestampAfterCreateAsync(Table, recordId, columns, _logger, "Decision Record").ConfigureAwait(false);
        await AfterIpRightStampAsync(recordId, secureOwnerTeamId, facts.RightId, IpReinstateWords, CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>The reinstatement's checks, with no I/O, and the plan its record is built from (one taken step, Judgement, Authorized).</summary>
    private static Plan ValidateIpReinstate(IpReinstatementFacts facts, Guid confirmedByUserId)
    {
        if (confirmedByUserId == Guid.Empty || !facts.IsComplete())
        {
            throw new DecisionRecordRefusedException(
                DecisionRecordRefusalReason.ReviewInvalid,
                "A reinstatement needs the person, the right, its version, the stage and complete answers; nothing was written.");
        }

        if (!DecisionActionCatalog.TryGetIpReinstate(DecisionActionCatalog.IpReinstateCode, out var definition))
        {
            throw new DecisionRecordRefusedException(
                DecisionRecordRefusalReason.RecordClassUnderivable,
                "The reinstatement has no action in the catalog, so the record class cannot be derived; nothing was written.");
        }

        var values = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["stage"] = facts.Answers.StageId,
            ["reinstatedOn"] = IpReinstatementFacts.Text(facts.Answers.ReinstatedOn),
            ["fee"] = facts.Answers.Fee,
        };
        var step = new DecisionRecordStep(definition.Code, Taken: true, values, "Reinstated", [new DecisionRecordRef(IpRightTable, facts.RightId)]);
        var steps = new List<(DecisionRecordStep Step, DecisionActionDefinition Def)> { (step, definition) };
        return new Plan(RecordedDecisionClass.Judgement, AuthorizedOutcome, steps, steps);
    }

    // ── spaarke-ip-module-r1: a routine close and a reopening of an IP right ───────────────────────────────────────────────────────────

    /// <summary>
    /// Builds, WITHOUT creating it, the ONE Decision Record of a routine close or a reopening, so <see cref="CommitIpRightClosedAsync"/> or
    /// <see cref="CommitIpRightReopenedAsync"/> can create it in the same transaction as the right's update: neither lands without the other. Below the
    /// request it is the SAME code as the close's and the reinstatement's (<see cref="IpRightRowAsync"/>). What was decided is kept in <c>sprk_factsnapshot</c>.
    /// </summary>
    /// <remarks><b>Component justification (CLAUDE.md section 11).</b> Existing: <see cref="BuildIpCloseDecisionAsync"/> and
    /// <see cref="BuildIpReinstateDecisionAsync"/>. Extension: the first takes its code from a non-routine closed reason and the second needs the office's
    /// answers; the row and the transaction are shared. Cost of doing nothing: the Decision Record each such change requires has no builder.</remarks>
    /// <exception cref="DecisionRecordRefusedException">The only exception type (besides cancellation): the request is invalid, it reopens a right closed as
    /// lapsed, the right cannot be filed under exactly one family, or the owner was refused. Nothing was written.</exception>
    internal async Task<IpRightStateDecisionRecord> BuildIpRightStateDecisionAsync(IpRightStateDecisionRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var reviewId = request.RightId;
        try
        {
            var plan = ValidateIpRightState(request);
            reviewId = IpRightStateDecisionKey.IdOf(request.RightId, request.RowVersion);
            var change = request.ReasonAfter is null ? IpRightReopenedWords.Change : IpRightClosedWords.Change;
            var (entity, secureOwnerTeamId) = await IpRightRowAsync(IpRightStateReview(request, plan, reviewId), plan, change, ct).ConfigureAwait(false);
            return IpRightStateDecisionRecord.Of(entity.Id, entity, request.ReasonBefore?.Code, secureOwnerTeamId);
        }
        catch (DecisionRecordRefusedException ex)
        {
            LogRefusal(reviewId, ex);
            throw;
        }
    }

    /// <summary>
    /// Creates <paramref name="record"/> and applies <paramref name="rightUpdate"/> (a routine close, version-conditional) in ONE <c>ExecuteTransaction</c> on
    /// the writer identity's connection: both land or neither does. As strict as <see cref="CommitIpCloseAsync"/> (the same column set, version
    /// condition, derived id, and nothing else on either request), and it only CLOSES: a record of a close, and an update that sets the Closed lifecycle and a
    /// closed reason (<see cref="Ip.IpStageChange.Closes"/>).
    /// <para>After a taken record id, a moved version or a fault that gives no answer, this change's stored record decides: when it is there, the change is
    /// saved and this method goes on as after any commit.</para>
    /// </summary>
    /// <exception cref="DecisionRecordRefusedException">This change's record is not stored, or is not known to be:
    /// <see cref="DecisionRecordRefusalReason.IpRightStateAlreadyRecorded"/>, <see cref="DecisionRecordRefusalReason.IpRightStateRightChanged"/>,
    /// <see cref="DecisionRecordRefusalReason.DataverseAccessDenied"/>, <see cref="DecisionRecordRefusalReason.ReviewInvalid"/>, or
    /// <see cref="DecisionRecordRefusalReason.CreateFailed"/> (the transaction may have committed, unless its fault says that it was refused).</exception>
    internal Task CommitIpRightClosedAsync(IpRightStateDecisionRecord record, UpdateRequest rightUpdate, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(rightUpdate);
        if (IpRightStateProblem(record, rightUpdate, DecisionActionCatalog.IpRightClosedCode, IpRightClosedWords, Ip.IpStageChange.Closes) is { } problem)
        {
            throw new DecisionRecordRefusedException(DecisionRecordRefusalReason.ReviewInvalid, $"{problem}; nothing was written.");
        }

        return SendIpRightAsync(rightUpdate, record.Create, record.SecureOwnerTeamId, IpRightClosedWords, IpRightLook.AfterARefusalOrNoAnswer, ct);
    }

    /// <summary>
    /// As <see cref="CommitIpRightClosedAsync"/>, for a reopening, and it only REOPENS: a record of a reopening, and an update that leaves the Closed lifecycle and
    /// clears the closed reason (<see cref="Ip.IpStageChange.LeavesClosed"/>). It refuses a right closed as lapsed, whatever its caller checked:
    /// that one is put back by <see cref="CommitIpReinstateAsync"/> only.
    /// </summary>
    /// <exception cref="DecisionRecordRefusedException">As <see cref="CommitIpRightClosedAsync"/>.</exception>
    internal Task CommitIpRightReopenedAsync(IpRightStateDecisionRecord record, UpdateRequest rightUpdate, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(rightUpdate);
        var problem = IsLapsed(record.ReasonBefore)
            ? LapsedIsReinstated
            : IpRightStateProblem(record, rightUpdate, DecisionActionCatalog.IpRightReopenedCode, IpRightReopenedWords, Ip.IpStageChange.LeavesClosed);
        if (problem is not null)
        {
            throw new DecisionRecordRefusedException(DecisionRecordRefusalReason.ReviewInvalid, $"{problem}; nothing was written.");
        }

        return SendIpRightAsync(rightUpdate, record.Create, record.SecureOwnerTeamId, IpRightReopenedWords, IpRightLook.AfterARefusalOrNoAnswer, ct);
    }

    private const string LapsedIsReinstated = "A right closed as lapsed is reinstated, never reopened";

    private static bool IsLapsed(string? closedReasonCode) =>
        string.Equals(closedReasonCode?.Trim(), Ip.Renewals.IpRenewalDecisionWriter.LapsedClosedReasonCode, StringComparison.OrdinalIgnoreCase);

    /// <summary>The checks of every IP right entry (<see cref="IpRightProblem"/>), and that the record is one of this entry's own direction.</summary>
    private static string? IpRightStateProblem(
        IpRightStateDecisionRecord record, UpdateRequest rightUpdate, string actionCode, IpRightWords words, Func<Entity, bool> direction) =>
        IpRightProblem(rightUpdate, record.RecordId, record.Create, IpRightStateDecisionKey.IdOf, words, direction)
        ?? (string.Equals(record.Create.GetAttributeValue<string>("sprk_actioncode"), actionCode, StringComparison.Ordinal)
            ? null
            : $"{words.Entry} writes only the record of a {words.Change}");

    /// <summary>The checks of a routine close or a reopening, with no I/O, and the plan its record is built from (one taken step, Routine, Authorized).</summary>
    private static Plan ValidateIpRightState(IpRightStateDecisionRequest r)
    {
        static DecisionRecordRefusedException Invalid(string message) => new(DecisionRecordRefusalReason.ReviewInvalid, message);
        static bool Incomplete(IpClosedReasonRef? reason) => reason is not null && (reason.Id == Guid.Empty || string.IsNullOrWhiteSpace(reason.Code));

        if (r.RightId == Guid.Empty) throw Invalid("RightId is required.");
        if (string.IsNullOrWhiteSpace(r.RowVersion)) throw Invalid("RowVersion is required: the record's key is the version the change was decided on.");
        if (r.StageId == Guid.Empty || string.IsNullOrWhiteSpace(r.StageCode)) throw Invalid("The stage is required.");
        if (r.ConfirmedByUserId == Guid.Empty) throw Invalid("ConfirmedByUserId is required: a close and a reopening are always a person's.");
        if (Incomplete(r.ReasonBefore) || Incomplete(r.ReasonAfter)) throw Invalid("A closed reason is its row and its code.");
        if (r.ReasonAfter is null && IsLapsed(r.ReasonBefore?.Code)) throw Invalid($"{LapsedIsReinstated}; nothing was written.");

        var code = r.ReasonAfter is null ? DecisionActionCatalog.IpRightReopenedCode : DecisionActionCatalog.IpRightClosedCode;
        if (!DecisionActionCatalog.TryGetIpRightState(code, out var definition) || definition.Gate is null)
        {
            throw new DecisionRecordRefusedException(
                DecisionRecordRefusalReason.RecordClassUnderivable,
                "The change has no action in the catalog, so the record class cannot be derived; nothing was written.");
        }

        var values = new Dictionary<string, object?>(StringComparer.Ordinal) { ["closedReasonBefore"] = r.ReasonBefore?.Id };
        if (r.ReasonAfter is not null)
            values["closedReason"] = r.ReasonAfter.Id;
        values["stage"] = r.StageId;
        var step = new DecisionRecordStep(
            definition.Code, Taken: true, values, r.ReasonAfter is null ? "Reopened" : "Closed", [new DecisionRecordRef(IpRightTable, r.RightId)]);
        var steps = new List<(DecisionRecordStep Step, DecisionActionDefinition Def)> { (step, definition) };
        return new Plan(RecordedDecisionClass.Routine, AuthorizedOutcome, steps, steps);
    }

    /// <summary>The review shape the shared builders read, as <see cref="IpCloseReview"/>: the facts are codes, and a reason a right does not hold is null.</summary>
    private static DecisionRecordRequest IpRightStateReview(IpRightStateDecisionRequest r, Plan plan, Guid key)
    {
        var facts = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["rightId"] = r.RightId.ToString("D", CultureInfo.InvariantCulture),
            ["closedReasonBefore"] = r.ReasonBefore?.Code,
        };
        if (r.ReasonAfter is not null)
            facts["closedReason"] = r.ReasonAfter.Code;
        facts["stage"] = r.StageCode;

        return new DecisionRecordRequest(
            ReviewId: key,
            PolicyVersionId: Guid.Empty,
            Core: null,
            ItemSubject: new DecisionRecordRef(IpRightTable, r.RightId),
            ConfirmedByUserId: r.ConfirmedByUserId,
            DecidedOn: r.DecidedOn,
            Steps: plan.Steps.Select(s => s.Step).ToList(),
            FollowOns: [],
            GateTier: Ai.PublicContracts.DecisionGateTier.ToText(Ai.PublicContracts.DecisionGateTier.Resolve(plan.Steps[0].Def.Gate!)),
            ResolvedSignalIds: [],
            FactValues: facts,
            DeciderRole: "ip-right-editor",
            Because: null,
            Reason: r.ReasonAfter?.Code);
    }

    // ── spaarke-ip-module-r1 task 037a (FR-19; owner 2026-12-11, decision 1): the commit of a family wizard run ────────────────────────

    /// <summary>The family wizard code, as the "already recorded" lookup's <c>sprk_actioncode In</c> values (ordinal order).</summary>
    private static readonly object[] IpFamilyWizardLookupCodes =
        [.. DecisionActionCatalog.IpFamilyWizardActions.Select(d => d.Code).Order(StringComparer.Ordinal)];

    /// <summary>The decider role a wizard commit's fact snapshot records.</summary>
    internal const string IpFamilyWizardDeciderRole = "ip-wizard-user";

    /// <summary>The <c>Values</c> key of the refused members (undeclared, as the Procedure entry's extra ids are).</summary>
    internal const string IpFamilyWizardRefusedKey = "refusedMembers";

    /// <summary>Task 037b b3b: the fact (in <c>sprk_factsnapshot</c>'s <c>facts</c>) holding the run's final status, <c>completed</c> or
    /// <c>failed</c>.</summary>
    internal const string IpFamilyWizardFinalStatusFact = "finalStatus";

    /// <summary>Task 037b b3b (uac-r2 run-binding item 5): the fact holding the person who COMPLETED THE RUN, when that is not the decider (the
    /// Completed run row's completer, B, as a <c>systemuserid</c>); <c>null</c> when the starter completed it, and always on a Failed record. It is
    /// attribution of the completion only: the decider stays <c>sprk_confirmedby</c> (A). No column holds it (no new schema).</summary>
    internal const string IpFamilyWizardCompletedTheRunFact = "completedTheRunBy";

    /// <summary>Task 037b b3b: the fact holding how many coded drops the run's completion recorded (a count, never an id).</summary>
    internal const string IpFamilyWizardLinkDropsFact = "linkDrops";

    /// <summary>A wizard member key (<c>IpFamilyWizardService</c>: parent <c>N</c>-format id or <c>-</c>, purpose, office code, ordinal above 1;
    /// task 053 adds class and design parts): three to six <c>|</c>-separated identifier segments, never free text (ADR-015). The shape is checked,
    /// not the segment meanings, so a new key part does not make a run unrecordable.</summary>
    private static readonly System.Text.RegularExpressions.Regex IpWizardMemberKeyShape = new(
        @"^[A-Za-z0-9_-]{1,40}(\|[A-Za-z0-9_-]{1,40}){2,5}$",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    /// <summary>
    /// The member refusal codes a wizard record may store: a closed list (uac-r2 condition on 037a, 2026-12-11). The record is readable by
    /// every family reader, so it must not tell them more than the caller saw. A duplicate whose existing row was found as the application, or
    /// behind a wall, is stored under the SAME code as one the caller can see (<see cref="Spaarke.Dataverse.Ip.IpRefusalCodes.MemberDuplicateOpen"/>,
    /// <see cref="Spaarke.Dataverse.Ip.IpRefusalCodes.MemberPossibleDuplicate"/>, <see cref="Spaarke.Dataverse.Ip.IpRefusalCodes.IdentityDuplicate"/>);
    /// a missing row is the uniform <see cref="Spaarke.Dataverse.Ip.IpRefusalCodes.RecordNotFound"/>. No walled-, hidden- or access-specific code is
    /// on the list, and <see cref="IpFamilyWizardRefusedMember"/> has no field for the other row's id. Adding a code needs uac-r2 review (a test pins
    /// the list).
    /// </summary>
    internal static readonly FrozenSet<string> IpFamilyWizardStorableRefusalCodes = new[]
    {
        Spaarke.Dataverse.Ip.IpRefusalCodes.MemberDuplicateOpen,
        Spaarke.Dataverse.Ip.IpRefusalCodes.MemberPossibleDuplicate,
        Spaarke.Dataverse.Ip.IpRefusalCodes.IdentityDuplicate,
        Spaarke.Dataverse.Ip.IpRefusalCodes.MemberFilingTypeAmbiguous,
        Spaarke.Dataverse.Ip.IpRefusalCodes.FilingTypeInvalidAtOffice,
        Spaarke.Dataverse.Ip.IpRefusalCodes.FilingTypeGenericShadowed,
        Spaarke.Dataverse.Ip.IpRefusalCodes.IpTypeMismatch,
        Spaarke.Dataverse.Ip.IpRefusalCodes.ParentMissing,
        Spaarke.Dataverse.Ip.IpRefusalCodes.ParentNotAllowed,
        Spaarke.Dataverse.Ip.IpRefusalCodes.SecondParent,
        Spaarke.Dataverse.Ip.IpRefusalCodes.RequiredLinkMissing,
        Spaarke.Dataverse.Ip.IpRefusalCodes.RequiredFactMissing,
        Spaarke.Dataverse.Ip.IpRefusalCodes.LinkTypeNotApplicable,
        Spaarke.Dataverse.Ip.IpRefusalCodes.LinkTargetIncomplete,
        Spaarke.Dataverse.Ip.IpRefusalCodes.SelfLink,
        Spaarke.Dataverse.Ip.IpRefusalCodes.SingleClassExceeded,
        Spaarke.Dataverse.Ip.IpRefusalCodes.SingleDesignExceeded,
        Spaarke.Dataverse.Ip.IpRefusalCodes.NumberCollision,
        Spaarke.Dataverse.Ip.IpRefusalCodes.NumberInvalid,
        Spaarke.Dataverse.Ip.IpRefusalCodes.NumberSettingUnusable,
        Spaarke.Dataverse.Ip.IpRefusalCodes.NumberUnavailable,
        Spaarke.Dataverse.Ip.IpRefusalCodes.NumberUndecided,
        Spaarke.Dataverse.Ip.IpRefusalCodes.IdentityUndecided,
        Spaarke.Dataverse.Ip.IpRefusalCodes.IdentityInvalid,
        Spaarke.Dataverse.Ip.IpRefusalCodes.ClassificationUndecided,
        Spaarke.Dataverse.Ip.IpRefusalCodes.LinkUndecided,
        Spaarke.Dataverse.Ip.IpRefusalCodes.OutsideNumberInvalid,
        Spaarke.Dataverse.Ip.IpRefusalCodes.CheckFailed,
        Spaarke.Dataverse.Ip.IpRefusalCodes.RecordNotFound,
    }.ToFrozenSet(StringComparer.Ordinal);

    internal const string IpFamilyWizardOtherContentRefusal =
        "This wizard run is already recorded on its family with other content (another basis, action, person, completer or final status); nothing was written.";

    internal const string IpFamilyWizardContentUnreadableRefusal =
        "This wizard run is already recorded on its family, but the recorded content cannot be read; nothing was written.";

    /// <summary>
    /// Writes the ONE Decision Record of a family wizard run in one final status (owner 2026-12-11, decision 1: a wizard kind with no Signal, as
    /// the non-routine IP close; task 037b b3b: keyed on the run AND its final status), filed under the FAMILY, exactly once per run and status: a
    /// second call for the same run and status with the same basis, action, decider and completer (<see cref="IpFamilyWizardDecisionHash"/>)
    /// returns the first record (AlreadyRecorded); the same run and status with other content is refused
    /// (<see cref="DecisionRecordRefusalReason.ReviewInvalid"/>). Records are append-only: a run written Failed and later re-driven to Completed
    /// holds two records, the Failed one and the Completed one. Below the request it is the SAME code as every other entry:
    /// <see cref="Content"/>, <see cref="FiledAndOwnedAsync"/> (the family filed through the shared regarding builder on
    /// <c>sprk_regardingipfamily</c>, owned by uac-r2's answer, so a secure family makes the record secure) and the one shared
    /// <see cref="CreateAsync"/> with the primary id derived from the run and its final status (<see cref="DecisionRecordIdOf"/> of
    /// <see cref="IpFamilyWizardDecisionKey"/>).
    /// </summary>
    /// <remarks>
    /// <para><b>Order</b> (the Procedure entry's, <see cref="WriteRecordProcedureDecisionAsync(RecordProcedureDecisionRecordRequest, Func{CancellationToken, Task{Guid?}}?, CancellationToken)"/>):
    /// (1) <see cref="ValidateIpFamilyWizard"/>, no I/O; (2) the "already recorded" lookup under the family (<see cref="FindKeyedRecordsAsync"/>,
    /// the wizard code only, writer-created rows only): a record is returned, nothing written; a fault writes nothing; (3) the family's core pair
    /// (<see cref="ResolveBillingCoreAsync"/>: the family is a core record, its own core); (4) the shared create.</para>
    /// <para><b>Why no build/commit split (a deviation from task 023's close).</b> A close's record must land in the same transaction as the
    /// right's update. A wizard run's record is written ALONE, after the run's rights exist (task 037b's background job), so it is one ordinary
    /// create through <see cref="CreateAsync"/>; the writer's one <c>CreateRequest</c> stays in <see cref="CommitIpCloseAsync"/>.</para>
    /// <para><b>Why the derived id is unconditional.</b> As the close's, and unlike the Signals-era keyed entries, it is not behind
    /// <see cref="DerivedRecordIdEntries"/>: the run id is the record's identity from the start, so there is no earlier random-id behaviour to keep.
    /// A retry that names another family for the same run cannot write a second record: its create meets the taken id, its lookup under the other
    /// family finds nothing, and the id's holder is read: this writer's wizard record is refused as permanent
    /// (<see cref="DecisionRecordRefusalReason.ReviewInvalid"/>), any other holder as <see cref="DecisionRecordRefusalReason.IpFamilyWizardLookupFailed"/>.</para>
    /// <para><b>The run id is the caller's to vouch for.</b> The one caller, the shared recorder (<c>IpWizardDecisionRecorder</c>),
    /// passes only a server-recorded run (the run row, bound to its family and run key, re-read as the application with its inputs hash checked)
    /// that is Completed or Failed, and builds every value from that row; nothing comes from a message or a request body.</para>
    /// <para><b>Attribution.</b> <see cref="IpFamilyWizardDecisionRecordRequest.ConfirmedByUserId"/> is <c>sprk_confirmedby</c> (the decider: the
    /// run's requester, A) and, through <see cref="OwnershipContextOf"/>, the requester <c>sprk_createdbyperson</c>. The completer (B, a person other
    /// than A, from a Completed run only) is recorded apart from the decider, as the fact <see cref="IpFamilyWizardCompletedTheRunFact"/> in
    /// <c>sprk_factsnapshot</c>: the person who completed the run, never the decider and never the requester column. No new column (uac-r2
    /// run-binding item 5).</para>
    /// <para><b>Not listed with Signal decisions.</b> The record resolves no Signal (<c>resolvedSignalIds: []</c>), is filed under no communication
    /// and its code is in no <c>SignalReadService.SignalLessKinds</c> read (pinned by <c>SignalReadRouteTests.IpFamilyWizard</c>).</para>
    /// <para><b>One caller.</b> Internal and IL-pinned (<c>IpFamilyWizardDecisionCallSiteGuardTests</c>): the shared recorder
    /// <c>IpWizardDecisionRecorder.RecordAsync</c>, signed off by uac-r2 (task 037b b3b; its two callers, the job and the commit's Failed record,
    /// per pass-1 pre-review ruling 2, 2026-12-15).</para>
    /// </remarks>
    /// <exception cref="DecisionRecordRefusedException">The only exception type (besides cancellation): the request is invalid, the lookup faulted
    /// (<see cref="DecisionRecordRefusalReason.IpFamilyWizardLookupFailed"/>), the family cannot be filed, the owner was refused, or the create
    /// failed. Nothing was written (after a create timeout the row may exist; a retry then answers AlreadyRecorded).</exception>
    /// <exception cref="OperationCanceledException">The caller cancelled.</exception>
    internal async Task<DecisionRecordWriteResult> WriteIpFamilyWizardDecisionAsync(IpFamilyWizardDecisionRecordRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);

        try
        {
            var plan = ValidateIpFamilyWizard(request);
            var key = IpFamilyWizardDecisionKey.IdOf(request.RunId, request.FinalStatus);
            var subject = new DecisionRecordRef(IpFamilyTable, request.FamilyId);
            var recorded = await FindIpFamilyWizardRecordsAsync(subject, key, ct).ConfigureAwait(false);
            // One code only, so "another code under this key" cannot arise from this entry's own rows; the rule is kept as the Procedure entry's.
            const string otherCodeRefusal = "This wizard run is already recorded on its family under another action; nothing was written.";
            var (existing, hash) = AlreadyRecordedOrRefuse(
                recorded,
                DecisionActionCatalog.IpFamilyWizardCommitCode,
                () => IpFamilyWizardDecisionHash(request),
                otherCodeRefusal,
                IpFamilyWizardOtherContentRefusal,
                IpFamilyWizardContentUnreadableRefusal);

            if (existing.Id != Guid.Empty)
            {
                return AlreadyRecorded(existing, plan);
            }

            // The family's one core record: itself (the CORE branch of the core-ancestor resolver), the decision context.
            var (core, derived) = await ResolveBillingCoreAsync(subject, ct).ConfigureAwait(false);
            if (core is null || !string.Equals(core.EntityLogicalName, IpFamilyTable, StringComparison.OrdinalIgnoreCase) || core.RecordId != request.FamilyId)
            {
                throw new DecisionRecordRefusedException(
                    DecisionRecordRefusalReason.SubjectUnfileable,
                    "The family is not its own core record, so the wizard run cannot be recorded; nothing was written.");
            }

            DecisionRecordWriteResult written;
            try
            {
                written = await CreateAsync(
                        IpFamilyWizardReview(request, plan, key, core) with { ReviewHash = hash },
                        plan with { AlreadyDerived = derived, RecordId = DecisionRecordIdOf(key) },
                        resolvedOwner: null,
                        ct)
                    .ConfigureAwait(false);
            }
            catch (DerivedRecordIdTakenException taken)
            {
                // A concurrent attempt of this run created the record first. The same lookup and EXACTLY the same rules as above.
                var stored = await FindIpFamilyWizardRecordsAsync(subject, key, ct).ConfigureAwait(false);
                var (found, _) = AlreadyRecordedOrRefuse(
                    stored, DecisionActionCatalog.IpFamilyWizardCommitCode, () => hash, otherCodeRefusal,
                    IpFamilyWizardOtherContentRefusal, IpFamilyWizardContentUnreadableRefusal);
                if (found.Id != Guid.Empty)
                {
                    await FinishIfThisCallsRecordAsync(taken, found.Id).ConfigureAwait(false);
                    return AlreadyRecorded(found, plan);
                }

                // Review finding 3: the run's id is held, but not under this family. When the holder is this writer's own wizard record (the run
                // is recorded on ANOTHER family), a retry can never succeed: refused as permanent, not as a lookup fault.
                if (await WizardRecordHoldsIdAsync(taken.DerivedId, ct).ConfigureAwait(false))
                {
                    throw new DecisionRecordRefusedException(
                        DecisionRecordRefusalReason.ReviewInvalid,
                        "This wizard run is already recorded on another family; nothing was written.",
                        innerException: taken.InnerException);
                }

                throw DerivedRecordIdNotAnswered(DecisionRecordRefusalReason.IpFamilyWizardLookupFailed, taken);
            }

            _logger.LogInformation(
                "Decision Record {RecordId} written for family wizard run {RunId} on family {FamilyId}: {Created} created, {Refused} refused.",
                written.RecordId, request.RunId, request.FamilyId, request.CreatedRightIds.Count, request.RefusedMembers.Count);
            return written with { ConfirmedByUserId = request.ConfirmedByUserId };
        }
        catch (DecisionRecordRefusedException ex)
        {
            LogRefusal(request.RunId, ex);
            throw;
        }

        DecisionRecordWriteResult AlreadyRecorded((Guid Id, Guid? ConfirmedBy, string Code, string? Hash) existing, Plan plan)
        {
            _logger.LogInformation(
                "Family wizard run {RunId} already recorded as Decision Record {RecordId}; nothing written.", request.RunId, existing.Id);
            return new DecisionRecordWriteResult(existing.Id, plan.Class, [])
            {
                AlreadyRecorded = true,
                ConfirmedByUserId = existing.ConfirmedBy,
            };
        }
    }

    /// <summary>
    /// A stable hash of what the wizard run's decision IS, stored in <c>sprk_steps</c> beside the key (the Procedure hash's shape). Covered: the
    /// code, the family, the run, the basis right, the action, the decider, the final status and the completer (task 037b b3b). Not covered,
    /// because a retry of the same run may differ in them: the created and refused lists and the drop count (the first record stands), the
    /// decision time and the deciding contact.
    /// </summary>
    internal static string IpFamilyWizardDecisionHash(IpFamilyWizardDecisionRecordRequest r)
    {
        ArgumentNullException.ThrowIfNull(r);
        var canonical = new
        {
            code = DecisionActionCatalog.IpFamilyWizardCommitCode,
            familyId = r.FamilyId,
            runId = r.RunId,
            basisRightId = r.BasisRightId,
            action = r.WizardAction,
            confirmedBy = NoneIfEmpty(r.ConfirmedByUserId),
            finalStatus = r.FinalStatus.ToString(),
            completedBy = r.CompletedByUserId,
        };
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(canonical))));
    }

    /// <summary>
    /// Task 037b b3b (uac-r2 b3b pass 2, K8): whether wizard run <paramref name="runId"/>'s Decision Record for <paramref name="finalStatus"/>
    /// exists as THIS writer's own family wizard record: the row at its derived id, created by the writer identity (the writer filter, never a
    /// row a person created there) with a wizard action code. The run-completion job asks it on a final-delivery fault of a Completed run.
    /// </summary>
    /// <exception cref="DecisionRecordRefusedException"><see cref="DecisionRecordRefusalReason.IpFamilyWizardLookupFailed"/>: the read faulted.</exception>
    internal Task<bool> IpFamilyWizardRecordExistsAsync(Guid runId, Ip.IpWizardRunStatus finalStatus, CancellationToken ct) =>
        WizardRecordHoldsIdAsync(DecisionRecordIdOf(IpFamilyWizardDecisionKey.IdOf(runId, finalStatus)), ct);

    /// <summary>Whether the record holding <paramref name="recordId"/> is this writer's own family wizard record (created by the writer identity,
    /// the wizard code), on whatever family. A row a person created at the id is not (it stays a lookup failure, the derivable-id known limit).</summary>
    /// <exception cref="DecisionRecordRefusedException"><see cref="DecisionRecordRefusalReason.IpFamilyWizardLookupFailed"/>: the read faulted.</exception>
    private async Task<bool> WizardRecordHoldsIdAsync(Guid recordId, CancellationToken ct)
    {
        try
        {
            var query = new QueryExpression(Table) { ColumnSet = new ColumnSet("sprk_actioncode"), TopCount = 1, NoLock = true };
            query.Criteria.AddCondition("sprk_decisionrecordid", ConditionOperator.Equal, recordId);
            await AddWriterFilterAsync(query, IpFamilyWizardLookupCodes, ct).ConfigureAwait(false);
            var rows = await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
            return (rows?.Entities ?? Enumerable.Empty<Entity>()).Any(row => row.Id == recordId
                && DecisionActionCatalog.TryGetIpFamilyWizard(row.GetAttributeValue<string>("sprk_actioncode"), out _));
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            throw new DecisionRecordRefusedException(
                DecisionRecordRefusalReason.IpFamilyWizardLookupFailed,
                "Whether the wizard run's Decision Record already exists could not be checked, so nothing was written.",
                innerException: ex);
        }
    }

    /// <summary>The wizard run records already written under this key on the family (the Procedure lookup's query, narrowed to the wizard code;
    /// the code check is repeated on each row read).</summary>
    /// <exception cref="DecisionRecordRefusedException"><see cref="DecisionRecordRefusalReason.IpFamilyWizardLookupFailed"/>: the lookup (or the
    /// writer identity it is narrowed by) faulted. Nothing is written.</exception>
    private Task<IReadOnlyList<(Guid Id, Guid? ConfirmedBy, string Code, string? Hash)>> FindIpFamilyWizardRecordsAsync(
        DecisionRecordRef subject, Guid key, CancellationToken ct) =>
        FindKeyedRecordsAsync(
            subject,
            key,
            IpFamilyWizardLookupCodes,
            static code => DecisionActionCatalog.TryGetIpFamilyWizard(code, out _),
            DecisionRecordRefusalReason.IpFamilyWizardLookupFailed,
            "Whether the wizard run's Decision Record already exists could not be checked, so nothing was written.",
            ct);

    /// <summary>The wizard run's checks, with no I/O, and the plan its record is built from (one taken step, Judgement, Authorized): the basis and
    /// action as values, the refused members as an undeclared value, the created rights as the step's written rows.</summary>
    private static Plan ValidateIpFamilyWizard(IpFamilyWizardDecisionRecordRequest r)
    {
        static DecisionRecordRefusedException Invalid(string message) => new(DecisionRecordRefusalReason.ReviewInvalid, message);

        if (r.RunId == Guid.Empty) throw Invalid("RunId is required: the record's key is the wizard run.");
        if (r.FamilyId == Guid.Empty) throw Invalid("FamilyId is required.");
        if (r.BasisRightId == Guid.Empty) throw Invalid("BasisRightId is required.");
        if (r.ConfirmedByUserId == Guid.Empty) throw Invalid("ConfirmedByUserId is required: a wizard commit is always a person's decision.");
        // Task 037b b3b: a record is written only for a final run, and a completer is a person other than the decider, of a Completed run only.
        if (r.FinalStatus is not (Ip.IpWizardRunStatus.Completed or Ip.IpWizardRunStatus.Failed))
            throw Invalid("FinalStatus is Completed or Failed: only a final run is recorded.");
        if (r.CompletedByUserId is { } completer)
        {
            if (r.FinalStatus != Ip.IpWizardRunStatus.Completed) throw Invalid("A Failed run names no completer.");
            if (completer == Guid.Empty) throw Invalid("A completer is a person (a non-empty systemuserid).");
            if (completer == r.ConfirmedByUserId) throw Invalid("The completer is a person other than the decider; a starter's own run names none.");
        }

        if (r.LinkDropCount < 0) throw Invalid("The drop count is not negative.");
        if (r.WizardAction is null || !Ip.IpWizardActionMap.Actions.ContainsKey(r.WizardAction)) throw Invalid("WizardAction is not a wizard action.");
        if (r.CreatedRightIds is null || r.RefusedMembers is null) throw Invalid("The created rights and the refused members are required (empty when none).");

        var members = r.CreatedRightIds.Count + r.RefusedMembers.Count;
        // Task 037b b3b (uac-r2 b3b pass 1 ruling on K7): every final run is recorded. A Completed run whose every member the job dropped records
        // no member and its drop count; an empty record with no drops is still refused. Dropped members are never listed as refused.
        if (members == 0 && !(r.FinalStatus == Ip.IpWizardRunStatus.Completed && r.LinkDropCount > 0))
            throw Invalid("A wizard run records at least one created or refused member, or, when Completed, its dropped members' count.");
        if (members > Ip.IpFamilyWizardService.MaxMembers) throw Invalid($"A wizard run has at most {Ip.IpFamilyWizardService.MaxMembers} members.");
        if (r.CreatedRightIds.Any(id => id == Guid.Empty) || r.CreatedRightIds.Distinct().Count() != r.CreatedRightIds.Count)
        {
            throw Invalid("The created rights must be distinct, non-empty ids.");
        }

        if (r.CreatedRightIds.Contains(r.BasisRightId)) throw Invalid("The basis right is not a member the run created.");

        foreach (var refused in r.RefusedMembers)
        {
            if (refused is null || refused.Index < 0 || refused.Index >= Ip.IpFamilyWizardService.MaxMembers)
                throw Invalid("A refused member names its position in the run.");
            if (refused.MemberKey is not null && !IpWizardMemberKeyShape.IsMatch(refused.MemberKey))
                throw Invalid("A refused member's key is not a wizard member key.");
            if (refused.Code is null || !IpFamilyWizardStorableRefusalCodes.Contains(refused.Code))
                throw Invalid("A refused member's code is not one a wizard record may store.");
        }

        if (r.RefusedMembers.Select(m => m.Index).Distinct().Count() != r.RefusedMembers.Count) throw Invalid("A refused member is listed twice.");

        if (!DecisionActionCatalog.TryGetIpFamilyWizard(DecisionActionCatalog.IpFamilyWizardCommitCode, out var definition) || definition.Gate is null)
        {
            throw new DecisionRecordRefusedException(
                DecisionRecordRefusalReason.RecordClassUnderivable,
                "The family wizard commit is not in the catalog, so the record class cannot be derived; nothing was written.");
        }

        var values = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["basisRight"] = r.BasisRightId,
            ["action"] = r.WizardAction,
            [IpFamilyWizardRefusedKey] = r.RefusedMembers.Select(m => new { index = m.Index, memberKey = m.MemberKey, code = m.Code }).ToList(),
        };
        var written = r.CreatedRightIds.Select(id => new DecisionRecordRef(IpRightTable, id)).ToList();
        var step = new DecisionRecordStep(definition.Code, Taken: true, values, "Committed", written);
        var steps = new List<(DecisionRecordStep Step, DecisionActionDefinition Def)> { (step, definition) };
        var recordClass = definition.RecordClass == DecisionRecordClass.Judgement ? RecordedDecisionClass.Judgement : RecordedDecisionClass.Routine;
        return new Plan(recordClass, AuthorizedOutcome, steps, steps);
    }

    /// <summary>The review shape the shared builders read: no policy version, no Signal, filed under the family, which is also the core.</summary>
    private static DecisionRecordRequest IpFamilyWizardReview(IpFamilyWizardDecisionRecordRequest r, Plan plan, Guid key, DecisionRecordCore core) => new(
        ReviewId: key,
        PolicyVersionId: Guid.Empty,
        Core: core,
        ItemSubject: new DecisionRecordRef(IpFamilyTable, r.FamilyId),
        ConfirmedByUserId: r.ConfirmedByUserId,
        DecidedOn: r.DecidedOn,
        Steps: plan.Steps.Select(s => s.Step).ToList(),
        FollowOns: [],
        GateTier: Ai.PublicContracts.DecisionGateTier.ToText(Ai.PublicContracts.DecisionGateTier.Resolve(plan.Steps[0].Def.Gate!)),
        ResolvedSignalIds: [],
        FactValues: new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["runId"] = r.RunId.ToString("D", CultureInfo.InvariantCulture),
            ["familyId"] = r.FamilyId.ToString("D", CultureInfo.InvariantCulture),
            ["basisRightId"] = r.BasisRightId.ToString("D", CultureInfo.InvariantCulture),
            ["action"] = r.WizardAction,
            ["created"] = r.CreatedRightIds.Count,
            ["refused"] = r.RefusedMembers.Count,
            [IpFamilyWizardFinalStatusFact] = IpFamilyWizardDecisionKey.StatusText(r.FinalStatus),
            [IpFamilyWizardCompletedTheRunFact] = r.CompletedByUserId?.ToString("D", CultureInfo.InvariantCulture),
            [IpFamilyWizardLinkDropsFact] = r.LinkDropCount,
        },
        DeciderRole: IpFamilyWizardDeciderRole,
        Because: null,
        Reason: null,
        DeciderContactId: r.DeciderContactId);

    // ── spaarke-ip-module-r1 task 064a (uac-r2 ruling on the 064a stop point, option (b)): a standing renewal instruction's record ──────

    /// <summary>The standing renewal codes, as the "already recorded" lookup's <c>sprk_actioncode In</c> values (ordinal order).</summary>
    private static readonly object[] IpRenewalDecisionLookupCodes =
        [.. DecisionActionCatalog.IpRenewalActions.Select(d => d.Code).Order(StringComparer.Ordinal)];

    /// <summary>The decider role a standing renewal record's fact snapshot records: a system decision, no person.</summary>
    internal const string IpRenewalStandingDeciderRole = "automated: standing renewal instruction";

    /// <summary>
    /// Writes the ONE Decision Record of a standing renewal instruction (PAY_AUTO or DO_NOT_RENEW) applied to one renewal period, filed under the
    /// RIGHT (uac-r2 U7: secure-if-any through <see cref="FiledAndOwnedAsync"/>, the family as its core), with NO person (uac-r2 U3: nobody
    /// asked; no <c>sprk_confirmedby</c>, no requester, an <c>automated:</c> decider), at the primary id derived from the renewal and the decision
    /// (<c>IpRenewalDecisionKey.StandingRecordIdOf</c>; the key's guid is the review id). Exactly once per (renewal, decision): a second call
    /// with the same content returns the first record (AlreadyRecorded), whatever its dates.
    /// The withdrawal of such a decision (<see cref="IpRenewalDecisionRecordRequest.Withdrawal"/>) goes the same way, at an id and with a code of its own.
    /// </summary>
    /// <remarks>
    /// <para><b>Order</b> (the family wizard entry's): (1) <see cref="ValidateIpRenewalDecision"/>, no I/O; (2) the "already recorded" lookup
    /// under the right (writer-created rows with a standing renewal code); (3) the right's core (its family); (4) the shared create.</para>
    /// <para><b>Why no build/commit split.</b> uac-r2 ruled option (b) on the 064a stop point: the record is written FIRST and ALONE, as the
    /// Decision Record writer; W5 then verifies it exactly as it verifies any record and writes the renewal row as the application. The writer's
    /// identity keeps its six IP close privileges and nothing more, so this entry creates through <see cref="CreateAsync"/>; the writer's one
    /// <c>CreateRequest</c> stays in <see cref="CommitIpCloseAsync"/>.</para>
    /// <para><b>The hash</b> (<see cref="IpRenewalDecisionHash"/>) covers the code, the renewal, the right, the period and the decision, all of which
    /// the id already binds. The dates and the decision time are not in it: a resume after W3 moved the due date finds the first record, which
    /// stands as decided (064f cross-checks the row's grace end against it).</para>
    /// <para><b>One caller.</b> Internal and IL-pinned (<c>IpRenewalDecisionWriterCallerGuardTests</c>): the W5 factory in <c>IpModule</c>, whose
    /// delegate only W5's standing path invokes.</para>
    /// </remarks>
    /// <exception cref="DecisionRecordRefusedException">The only exception type (besides cancellation): the request is invalid, the lookup faulted
    /// (<see cref="DecisionRecordRefusalReason.IpRenewalDecisionLookupFailed"/>), the right cannot be filed under one family, the owner was refused,
    /// or the create failed (after a timeout the row may exist; W5 reads it back either way).</exception>
    /// <exception cref="OperationCanceledException">The caller cancelled.</exception>
    internal async Task<DecisionRecordWriteResult> WriteIpRenewalDecisionAsync(IpRenewalDecisionRecordRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var reviewId = request.RenewalId;
        try
        {
            var plan = ValidateIpRenewalDecision(request);
            var key = Ip.Renewals.IpRenewalDecisionKey.KeyIdOf(request.StandingDecision is { } decision
                ? Ip.Renewals.IpRenewalDecisionKey.StandingKeyOf(request.RenewalId, request.PriorDecision, request.PriorDecidedOn, decision)
                : Ip.Renewals.IpRenewalDecisionKey.WithdrawalKeyOf(request.RenewalId, request.PriorDecision, request.PriorDecidedOn));
            reviewId = key;
            var code = plan.Steps[0].Def.Code;
            var subject = new DecisionRecordRef(IpRightTable, request.RightId);
            const string otherCodeRefusal = "This renewal decision is already recorded on its right under another action; nothing was written.";
            const string otherContentRefusal = "This renewal decision is already recorded on its right with other content; nothing was written.";
            const string unreadableRefusal = "This renewal decision is already recorded on its right, but the recorded content cannot be read; nothing was written.";

            var recorded = await FindIpRenewalDecisionRecordsAsync(subject, key, ct).ConfigureAwait(false);
            var (existing, hash) = AlreadyRecordedOrRefuse(
                recorded, code, () => IpRenewalDecisionHash(request, code), otherCodeRefusal, otherContentRefusal, unreadableRefusal);
            if (existing.Id != Guid.Empty)
            {
                return AlreadyRecorded(existing.Id, plan);
            }

            var (core, derived) = await ResolveBillingCoreAsync(subject, ct).ConfigureAwait(false);
            if (core is null || !string.Equals(core.EntityLogicalName, IpFamilyTable, StringComparison.OrdinalIgnoreCase))
            {
                throw new DecisionRecordRefusedException(
                    DecisionRecordRefusalReason.SubjectUnfileable,
                    "The IP right is not filed under exactly one family, so its renewal decision cannot be recorded; nothing was written.");
            }

            try
            {
                var written = await CreateAsync(
                        IpRenewalDecisionReview(request, plan, key, core) with { ReviewHash = hash },
                        plan with { AlreadyDerived = derived, RecordId = DecisionRecordIdOf(key) },
                        resolvedOwner: null,
                        ct)
                    .ConfigureAwait(false);
                _logger.LogInformation("Decision Record {RecordId} written for standing renewal decision on renewal {RenewalId} of right {RightId}.",
                    written.RecordId, request.RenewalId, request.RightId);
                return written;
            }
            catch (DerivedRecordIdTakenException taken)
            {
                // A concurrent attempt (or the SDK's retry of this create) wrote it first: the same lookup and the same rules as above.
                var stored = await FindIpRenewalDecisionRecordsAsync(subject, key, ct).ConfigureAwait(false);
                var (found, _) = AlreadyRecordedOrRefuse(stored, code, () => hash, otherCodeRefusal, otherContentRefusal, unreadableRefusal);
                if (found.Id != Guid.Empty)
                {
                    await FinishIfThisCallsRecordAsync(taken, found.Id).ConfigureAwait(false);
                    return AlreadyRecorded(found.Id, plan);
                }

                throw DerivedRecordIdNotAnswered(DecisionRecordRefusalReason.IpRenewalDecisionLookupFailed, taken);
            }
        }
        catch (DecisionRecordRefusedException ex)
        {
            LogRefusal(reviewId, ex);
            throw;
        }

        DecisionRecordWriteResult AlreadyRecorded(Guid id, Plan plan)
        {
            _logger.LogInformation("Standing renewal decision on renewal {RenewalId} already recorded as Decision Record {RecordId}; nothing written.",
                request.RenewalId, id);
            return new DecisionRecordWriteResult(id, plan.Class, []) { AlreadyRecorded = true };
        }
    }

    /// <summary>The standing renewal decision's stable hash (stored in <c>sprk_steps</c> beside the key): code, renewal, right, period, decision.</summary>
    internal static string IpRenewalDecisionHash(IpRenewalDecisionRecordRequest r, string code)
    {
        ArgumentNullException.ThrowIfNull(r);
        var canonical = new
        {
            code,
            renewalId = r.RenewalId,
            rightId = r.RightId,
            period = r.PeriodNumber,
            decision = r.StandingDecision,
        };
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(canonical))));
    }

    private Task<IReadOnlyList<(Guid Id, Guid? ConfirmedBy, string Code, string? Hash)>> FindIpRenewalDecisionRecordsAsync(
        DecisionRecordRef subject, Guid key, CancellationToken ct) =>
        FindKeyedRecordsAsync(
            subject,
            key,
            IpRenewalDecisionLookupCodes,
            static code => DecisionActionCatalog.TryGetIpRenewal(code, out _),
            DecisionRecordRefusalReason.IpRenewalDecisionLookupFailed,
            "Whether the renewal decision's Decision Record already exists could not be checked, so nothing was written.",
            ct);

    /// <summary>The standing renewal decision's checks, with no I/O, and its plan: one taken step under the decision's standing code, Routine,
    /// Authorized, no requester (nobody asked).</summary>
    private static Plan ValidateIpRenewalDecision(IpRenewalDecisionRecordRequest r)
    {
        static DecisionRecordRefusedException Invalid(string message) => new(DecisionRecordRefusalReason.ReviewInvalid, message);

        if (r.RenewalId == Guid.Empty) throw Invalid("RenewalId is required: the record's key is the renewal row.");
        if (r.RightId == Guid.Empty) throw Invalid("RightId is required.");
        if (r.PeriodNumber < 1) throw Invalid("PeriodNumber is a period (1 or more).");
        if (r.EndedBy is not null)
        {
            if (!Ip.Renewals.IpRenewalDecisionKey.LevelKinds.Contains(r.EndedBy, StringComparer.Ordinal)) throw Invalid("EndedBy is a kind of level.");
            if (r.StandingDecision is not null) throw Invalid("A withdrawal has no standing decision of its own.");
            if (!Ip.Renewals.IpRenewalDecisionKey.CanWithdraw(r.PriorDecision, r.PriorDecidedOn))
                throw Invalid("A withdrawal names the decision it takes back, and when that was made.");
        }
        else
        {
            if (r.InstructionSource is not ("RIGHT" or "PARENT" or "FAMILY")) throw Invalid("InstructionSource is RIGHT, PARENT or FAMILY.");
            if (r.StandingDecision is null || !Ip.Renewals.IpRenewalDecisionKey.StandingDecisions.Contains(r.StandingDecision, StringComparer.Ordinal))
                throw Invalid("StandingDecision is PAY_AUTO or DO_NOT_RENEW.");
            if (r.DueDate is not { } due) throw Invalid("DueDate is required.");
            if (r.GraceEnd is { } grace && grace < due) throw Invalid("The grace end is not before the due date.");
        }

        var actionCode = r.StandingDecision is { } decided
            ? Ip.Renewals.IpRenewalDecisionKey.StandingActionCodeOf(decided)
            : Ip.Renewals.IpRenewalDecisionKey.WithdrawalActionCode();
        if (!DecisionActionCatalog.TryGetIpRenewal(actionCode, out var definition)
            || definition.Gate is null)
        {
            throw new DecisionRecordRefusedException(
                DecisionRecordRefusalReason.RecordClassUnderivable,
                "The standing renewal decision is not in the catalog, so the record class cannot be derived; nothing was written.");
        }

        var values = new Dictionary<string, object?>(StringComparer.Ordinal) { ["renewal"] = r.RenewalId };
        if (r.StandingDecision is not null)
        {
            values["dueDate"] = r.DueDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            values["graceEnd"] = r.GraceEnd?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        var outcome = r.StandingDecision switch
        {
            null => "Withdrawn",
            Ip.Renewals.IpRenewalDecisionKey.PayAuto => "Instructed to pay",
            _ => "Abandoned",
        };
        var step = new DecisionRecordStep(definition.Code, Taken: true, values, outcome, [new DecisionRecordRef(IpRightTable, r.RightId)]);
        var steps = new List<(DecisionRecordStep Step, DecisionActionDefinition Def)> { (step, definition) };
        var recordClass = definition.RecordClass == DecisionRecordClass.Judgement ? RecordedDecisionClass.Judgement : RecordedDecisionClass.Routine;
        return new Plan(recordClass, AuthorizedOutcome, steps, steps, NoRequester: true);
    }

    /// <summary>The review shape the shared builders read: no confirmer, no policy version, no Signal, filed under the right, the family as core.
    /// The facts carry the renewal, the period, the decision, where it was resolved, and the due date and grace end as decided (064f). Those of a
    /// withdrawal carry the renewal, the decision taken back and the kind of level the look-up ended at, and nothing else.</summary>
    private static DecisionRecordRequest IpRenewalDecisionReview(IpRenewalDecisionRecordRequest r, Plan plan, Guid key, DecisionRecordCore core) => new(
        ReviewId: key,
        PolicyVersionId: Guid.Empty,
        Core: core,
        ItemSubject: new DecisionRecordRef(IpRightTable, r.RightId),
        ConfirmedByUserId: Guid.Empty,
        DecidedOn: r.DecidedOn,
        Steps: plan.Steps.Select(s => s.Step).ToList(),
        FollowOns: [],
        GateTier: Ai.PublicContracts.DecisionGateTier.ToText(Ai.PublicContracts.DecisionGateTier.Resolve(plan.Steps[0].Def.Gate!)),
        ResolvedSignalIds: [],
        FactValues: r.EndedBy is { } endedBy ? new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["renewalId"] = r.RenewalId.ToString("D", CultureInfo.InvariantCulture),
            ["priorDecision"] = Ip.Renewals.IpRenewalDecisionKey.PriorText(r.PriorDecision),
            ["priorDecidedOn"] = Ip.Renewals.IpRenewalDecisionKey.PriorDecidedOnFact(r.PriorDecidedOn),
            ["endedBy"] = endedBy,
        } : new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["renewalId"] = r.RenewalId.ToString("D", CultureInfo.InvariantCulture),
            ["rightId"] = r.RightId.ToString("D", CultureInfo.InvariantCulture),
            ["periodNumber"] = r.PeriodNumber,
            ["standingDecision"] = r.StandingDecision,
            ["instructionSource"] = r.InstructionSource,
            ["dueDate"] = r.DueDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["graceEnd"] = r.GraceEnd?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["priorDecision"] = Ip.Renewals.IpRenewalDecisionKey.PriorText(r.PriorDecision),
            ["priorDecidedOn"] = Ip.Renewals.IpRenewalDecisionKey.PriorDecidedOnFact(r.PriorDecidedOn),
        },
        DeciderRole: IpRenewalStandingDeciderRole,
        Because: null,
        Reason: null);

    // ── spaarke-ip-module-r1, close a renewal period by hand (slice S1): a person's close, the statement of a mistake, the true outcome ──

    private const string IpPeriodReadFailedMessage =
        "The Decision Records of the renewal period could not be read or checked, so nothing was written; the same request can be sent again.";

    /// <summary>
    /// Writes the ONE Decision Record of a person's close of an open renewal period, filed under the right (its family the core), with the person in
    /// <c>sprk_confirmedby</c> and the reason in <c>sprk_reason</c>. It writes no renewal row: the row's writer does that from this record. The same facts
    /// and reason again return the first record (AlreadyRecorded).
    /// </summary>
    /// <param name="facts">What was closed and by whom, without <see cref="Ip.Renewals.IpPeriodRecordFacts.DecidedOnToWrite"/>: this entry sets it, later
    /// than the row's decided-on and than every earlier trusted close, and change of the decision, of the same renewal. A close whose row write did not follow
    /// therefore never states the value a later close writes.</param>
    /// <param name="reason">Why, in the person's words; stored without the space around it, never logged.</param>
    /// <param name="identities">The identities the earlier records are checked with.</param>
    /// <remarks>
    /// <para><b>Order</b>, as <see cref="WriteIpRenewalDecisionAsync"/>: (1) the checks, no I/O; (2) the "already recorded" lookup; (3) the right's family;
    /// (4) the earlier records of the period; (5) the shared create. When (4) cannot be read or checked, nothing is written.</para>
    /// <para><b>Component justification (CLAUDE.md section 11).</b> Existing: the standing entry and the reinstatement's pair. Extension: the standing entry
    /// is an automated decision with no person, and the reinstatement's record is created in one transaction with the right's update; the lookup, the
    /// comparison, the filing, the owner and the create are the shared ones. Cost of doing nothing: a period is closed with no record of who did it and
    /// why.</para>
    /// <para><b>Callers.</b> Internal and pinned: <c>IpPeriodCloseCallerGuardTests</c>.</para>
    /// </remarks>
    /// <exception cref="DecisionRecordRefusedException">The only exception type besides cancellation: the request is invalid, or the same close is recorded
    /// with other content; <see cref="DecisionRecordRefusalReason.IpPeriodCloseLookupFailed"/>; the right cannot be filed under one family; the owner was
    /// refused; or the create failed, and the record may be there (<see cref="DecisionRecordRefusalReason.CreateFailed"/>).</exception>
    /// <exception cref="OperationCanceledException">The caller cancelled.</exception>
    internal Task<DecisionRecordWriteResult> WriteIpPeriodCloseAsync(
        Ip.Renewals.IpPeriodCloseFacts facts, string reason, ApplicationRecordIdentities identities, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(facts);
        return WriteIpPeriodRecordAsync(facts, facts.ClosedBy, reason, reference: null, facts.PriorDecidedOn, identities, ct);
    }

    /// <summary>
    /// Writes the ONE Decision Record of the statement that a period was closed by mistake, or of its true outcome, as
    /// <see cref="WriteIpPeriodCloseAsync"/> writes a close. There is one statement for what a row holds: a second person's is refused as other content. A
    /// true outcome states a decided-on later than the row's and than every trusted answer to the same statement.
    /// </summary>
    /// <exception cref="DecisionRecordRefusedException">As <see cref="WriteIpPeriodCloseAsync"/>.</exception>
    /// <exception cref="OperationCanceledException">The caller cancelled.</exception>
    internal Task<DecisionRecordWriteResult> WriteIpPeriodCorrectionAsync(
        Ip.Renewals.IpPeriodCorrection correction, ApplicationRecordIdentities identities, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(correction);
        return WriteIpPeriodRecordAsync(
            correction.Facts, correction.Person, correction.Reason, correction.Reference, correction.RowDecidedOn, identities, ct);
    }

    /// <summary>
    /// Writes the ONE Decision Record of a person's change of the decision on a period, as <see cref="WriteIpPeriodCloseAsync"/> writes a close, before the
    /// row changes. Its decided-on is later than the row's and than every trusted close and change of the same renewal states. The reason may be left out,
    /// except to and from Abandon.
    /// </summary>
    /// <remarks><b>Component justification (CLAUDE.md section 11).</b> Existing: the entries of a close and of a correction. Extension: they take a close's facts and
    /// a correction; the lookup, the comparison, the filing and the create are the shared ones. Cost of doing nothing: a decision is changed with no record of
    /// who did it. <b>Callers.</b> Internal and pinned: <c>IpPeriodCloseCallerGuardTests</c>.</remarks>
    /// <param name="facts">What the change is about. <c>DecidedOnToWrite</c> is set here and refused when it is handed in.</param>
    /// <param name="reason">Why, or null; stored without the space around it, never logged.</param>
    /// <param name="identities">The identities the earlier records are checked with.</param>
    /// <exception cref="DecisionRecordRefusedException">As <see cref="WriteIpPeriodCloseAsync"/>.</exception>
    /// <exception cref="OperationCanceledException">The caller cancelled.</exception>
    internal Task<DecisionRecordWriteResult> WriteIpPeriodDecisionChangeAsync(
        Ip.Renewals.IpDecisionChangeFacts facts, string? reason, ApplicationRecordIdentities identities, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(facts);
        return WriteIpPeriodRecordAsync(facts, facts.ChangedBy, reason, reference: null, facts.PriorDecidedOn, identities, ct);
    }

    /// <summary>
    /// Whether a Decision Record about IP right <paramref name="rightId"/> can be filed: the right is there and names exactly one family. By the derivation that
    /// the entries above file by. Writes nothing. For a route that answers before it writes.
    /// </summary>
    /// <remarks><b>Component justification (CLAUDE.md section 11).</b> Existing: the filing step of the entries above. Extension: it runs inside a write. Cost of
    /// doing nothing: a form offers an answer that cannot be recorded, and the person is told to try again.</remarks>
    /// <exception cref="DecisionRecordRefusedException"><see cref="DecisionRecordRefusalReason.FilingFailed"/>: it could not be read; a retry may answer.</exception>
    /// <exception cref="OperationCanceledException">The caller cancelled.</exception>
    internal async Task<bool> IsIpRightUnderOneFamilyAsync(Guid rightId, CancellationToken ct)
    {
        var subject = new DecisionRecordRef(IpRightTable, rightId);
        var derived = await _coreAncestors.ResolveStampsAsync(subject.Entity, subject.Id, ct, CoreAncestorIntent.ReadOnly).ConfigureAwait(false);
        if (!derived.Succeeded)
        {
            return derived.IsPermanent ? false : throw FilingFailed(subject, derived.Error);
        }

        return derived.Stamps is [var own] && string.Equals(own.EntityType, IpFamilyTable, StringComparison.OrdinalIgnoreCase);
    }

    private async Task<DecisionRecordWriteResult> WriteIpPeriodRecordAsync(
        Ip.Renewals.IpPeriodRecordFacts facts, Guid person, string? reason, string? reference, DateTime? rowDecidedOn, ApplicationRecordIdentities identities,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(identities);
        var reviewId = facts.RenewalId;
        try
        {
            var plan = ValidateIpPeriodRecord(facts, person, reason, reference);
            var key = facts.KeyId;
            reviewId = key;
            var code = plan.Steps[0].Def.Code;
            var subject = new DecisionRecordRef(IpRightTable, facts.RightId);
            const string otherCodeRefusal = "This entry for the renewal period is already recorded on its right under another action; nothing was written.";
            const string otherContentRefusal = "This entry for the renewal period is already recorded on its right with other content; nothing was written.";
            const string unreadableRefusal =
                "This entry for the renewal period is already recorded on its right, but the recorded content cannot be read; nothing was written.";

            var recorded = await FindIpPeriodRecordsAsync(subject, key, ct).ConfigureAwait(false);
            var (existing, hash) = AlreadyRecordedOrRefuse(
                recorded, code, () => IpPeriodRecordHash(facts, code, person, reason), otherCodeRefusal, otherContentRefusal, unreadableRefusal);
            if (existing.Id != Guid.Empty)
            {
                return AlreadyRecorded(existing.Id, plan);
            }

            var (core, derived) = await ResolveBillingCoreAsync(subject, ct).ConfigureAwait(false);
            if (core is null || !string.Equals(core.EntityLogicalName, IpFamilyTable, StringComparison.OrdinalIgnoreCase))
            {
                throw new DecisionRecordRefusedException(
                    DecisionRecordRefusalReason.SubjectUnfileable,
                    "The IP right is not filed under exactly one family, so the entry for its renewal period cannot be recorded; nothing was written.");
            }

            var now = _timeProvider.GetUtcNow();
            var toRecord = facts;
            if (facts.Kind != Ip.Renewals.IpPeriodRecordKind.Mistake)
            {
                var latest = await LatestDecidedOnToWriteAsync(facts, identities, ct).ConfigureAwait(false);
                var after = latest is { } l && (rowDecidedOn is not { } row || l > row) ? l : rowDecidedOn;
                var toWrite = Ip.Renewals.IpRenewalDecisionKey.NextDecidedOn(now.UtcDateTime, after);
                toRecord = facts with { DecidedOnToWrite = toWrite };
                now = new DateTimeOffset(toWrite, TimeSpan.Zero);
            }

            try
            {
                var written = await CreateAsync(
                        IpPeriodRecordReview(toRecord, plan, key, core, person, reason, now) with { ReviewHash = hash },
                        plan with { AlreadyDerived = derived, RecordId = DecisionRecordIdOf(key) },
                        resolvedOwner: null,
                        ct)
                    .ConfigureAwait(false);
                _logger.LogInformation("Decision Record {RecordId} ({ActionCode}) written for renewal {RenewalId} of right {RightId}.",
                    written.RecordId, code, facts.RenewalId, facts.RightId);
                return written;
            }
            catch (DerivedRecordIdTakenException taken)
            {
                // A concurrent attempt (or the SDK's retry of this create) wrote it first: the same lookup and the same rules as above. When that
                // record is not read or not found it may be this very create's, so the answer is that of a create that may have been written.
                DecisionRecordRefusedException? unread = null;
                try
                {
                    var stored = await FindIpPeriodRecordsAsync(subject, key, ct).ConfigureAwait(false);
                    var (found, _) = AlreadyRecordedOrRefuse(stored, code, () => hash, otherCodeRefusal, otherContentRefusal, unreadableRefusal);
                    if (found.Id != Guid.Empty)
                    {
                        await FinishIfThisCallsRecordAsync(taken, found.Id).ConfigureAwait(false);
                        return AlreadyRecorded(found.Id, plan);
                    }
                }
                catch (DecisionRecordRefusedException ex) when (ex.Reason == DecisionRecordRefusalReason.IpPeriodCloseLookupFailed)
                {
                    unread = ex;
                }

                throw new DecisionRecordRefusedException(
                    DecisionRecordRefusalReason.CreateFailed, "The Decision Record's id is taken and the record there was not found; it may be this entry's own.",
                    innerException: unread ?? taken.InnerException);
            }
        }
        catch (DecisionRecordRefusedException ex)
        {
            LogRefusal(reviewId, ex);
            throw;
        }

        DecisionRecordWriteResult AlreadyRecorded(Guid id, Plan plan)
        {
            _logger.LogInformation("The entry for renewal {RenewalId} is already recorded as Decision Record {RecordId}; nothing written.",
                facts.RenewalId, id);
            return new DecisionRecordWriteResult(id, plan.Class, []) { AlreadyRecorded = true };
        }
    }

    /// <summary>The latest decided-on that a trusted record <paramref name="facts"/> comes after states for the row; null when there is none. A record that is
    /// not trusted says nothing. A read that failed or was cut short, or a check that could not be made, refuses the write.</summary>
    private async Task<DateTime?> LatestDecidedOnToWriteAsync(
        Ip.Renewals.IpPeriodRecordFacts facts, ApplicationRecordIdentities identities, CancellationToken ct)
    {
        static DecisionRecordRefusedException NotRead(Exception? inner = null) =>
            new(DecisionRecordRefusalReason.IpPeriodCloseLookupFailed, IpPeriodReadFailedMessage, innerException: inner);

        if (await identities.OntologyWriterAsync(ct).ConfigureAwait(false) is not { } writer)
        {
            throw NotRead();
        }

        EntityCollection? page;
        try
        {
            page = await _entities.RetrieveMultipleAsync(Ip.Renewals.IpPeriodCloseRecords.QueryOf([facts.RightId], writer), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            throw NotRead(ex);
        }

        if (page is null || page.MoreRecords)
        {
            throw NotRead();
        }

        DateTime? latest = null;
        foreach (var row in page.Entities)
        {
            // What the record says of itself decides whether it matters here; only then is it checked.
            if (Ip.Renewals.IpPeriodCloseRecords.StatedFactsOf(row) is not { DecidedOnToWrite: { } on } stated || !facts.ComesAfter(stated))
            {
                continue;
            }

            switch (await Ip.Renewals.IpPeriodCloseRecords.CheckAsync(row, facts.RightId, identities, ct).ConfigureAwait(false))
            {
                case Ip.Renewals.IpPeriodRecordTrust.Unavailable { LogCode: var logCode }:
                    if (logCode is not null)
                    {
                        _logger.LogError("Decision Record {RecordId} could not be checked ({Code}); nothing written.", row.Id, logCode);
                    }

                    throw NotRead();
                case Ip.Renewals.IpPeriodRecordTrust.Trusted when latest is not { } known || on > known:
                    latest = on;
                    break;
            }
        }

        return latest;
    }

    /// <summary>The stable hash of such an entry (stored in <c>sprk_steps</c> beside the key): its code, the facts as handed in (without the decided-on
    /// this writer sets, and for a close without who made the earlier decision, which a repeat takes from the stored record), the person and the reason's
    /// hash.</summary>
    internal static string IpPeriodRecordHash(Ip.Renewals.IpPeriodRecordFacts facts, string code, Guid person, string? reason)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var canonical = new
        {
            code,
            facts = (facts is Ip.Renewals.IpPeriodCloseFacts close ? close with { PriorActor = null, PriorDecidedBy = null } : facts).ToFactValues(),
            person,
            reasonHash = reason is null ? null : Ip.Renewals.IpPeriodCloseRecords.HashOf(reason),
        };
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(canonical))));
    }

    /// <summary>The codes of these records, as the "already recorded" lookup's <c>sprk_actioncode In</c> values (ordinal order).</summary>
    private static readonly object[] IpPeriodCloseLookupCodes =
        [.. DecisionActionCatalog.IpPeriodCloseActions.Select(d => d.Code).Order(StringComparer.Ordinal)];

    private Task<IReadOnlyList<(Guid Id, Guid? ConfirmedBy, string Code, string? Hash)>> FindIpPeriodRecordsAsync(
        DecisionRecordRef subject, Guid key, CancellationToken ct) =>
        FindKeyedRecordsAsync(
            subject,
            key,
            IpPeriodCloseLookupCodes,
            static code => DecisionActionCatalog.TryGetIpPeriodClose(code, out _),
            DecisionRecordRefusalReason.IpPeriodCloseLookupFailed,
            IpPeriodReadFailedMessage,
            ct);

    /// <summary>The checks of such an entry, with no I/O, and its plan: one taken step under the facts' code, Judgement, Authorized, asked by the person who
    /// confirmed it. No refusal repeats the reason or the reference.</summary>
    private static Plan ValidateIpPeriodRecord(Ip.Renewals.IpPeriodRecordFacts facts, Guid person, string? reason, string? reference)
    {
        static DecisionRecordRefusedException Invalid(string message) => new(DecisionRecordRefusalReason.ReviewInvalid, message);

        if (!facts.IsComplete()) throw Invalid("The entry's facts are not complete, or do not fit the renewal period.");
        if (facts.DecidedOnToWrite is not null) throw Invalid("The decided-on for the row is set here, never handed in.");
        if (person == Guid.Empty || (facts.Person is { } named && named != person)) throw Invalid("The entry names the person who made it.");
        // Only a change of the decision can be without one, and its facts then name none.
        var withoutReason = reason is null && facts is Ip.Renewals.IpDecisionChangeFacts { ReasonHash: null };
        if (!withoutReason && string.IsNullOrWhiteSpace(reason)) throw Invalid("A reason is required.");
        if (reason?.Trim().Length > ReasonMaxLength) throw Invalid("The reason is too long for sprk_reason.");
        var (reasonHash, referenceHash) = facts switch
        {
            Ip.Renewals.IpPeriodCloseFacts close => (close.ReasonHash, null),
            Ip.Renewals.IpTrueOutcomeFacts answer => (answer.ReasonHash, answer.ReferenceHash),
            Ip.Renewals.IpDecisionChangeFacts change => (change.ReasonHash ?? string.Empty, null),
            _ => ((string?)null, (string?)null),
        };
        if (reasonHash is not null && reasonHash != (reason is null ? string.Empty : Ip.Renewals.IpPeriodCloseRecords.HashOf(reason))) throw Invalid("The facts name another reason.");
        if ((referenceHash is null) != string.IsNullOrWhiteSpace(reference)
            || (referenceHash is not null && referenceHash != Ip.Renewals.IpPeriodCloseRecords.HashOf(reference!)))
        {
            throw Invalid("A reference stands with a paid fee, and is the one the facts name.");
        }

        if (reference?.Trim().Length > Ip.Renewals.IpPeriodCloseRecords.ReferenceMaxLength) throw Invalid("The reference is too long.");

        if (!DecisionActionCatalog.TryGetIpPeriodClose(facts.ActionCode, out var definition) || definition.Gate is null)
        {
            throw new DecisionRecordRefusedException(
                DecisionRecordRefusalReason.RecordClassUnderivable,
                "The entry's action is not in the catalog, so the record class cannot be derived; nothing was written.");
        }

        static string Day(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var values = new Dictionary<string, object?>(StringComparer.Ordinal) { ["renewal"] = facts.RenewalId };
        var outcome = "Stated";
        switch (facts)
        {
            case Ip.Renewals.IpPeriodCloseFacts close:
                values["dueDate"] = Day(close.DueDate);
                values["lastPayableDate"] = Day(close.LastPayableDate);
                outcome = "Closed";
                break;
            case Ip.Renewals.IpTrueOutcomeFacts answer:
                values["statement"] = answer.StatementId;
                values["outcome"] = answer.TrueOutcome;
                values["paidOn"] = answer.PaidOn is { } paid ? Day(paid) : null;
                values["reference"] = reference?.Trim();
                outcome = "Recorded";
                break;
            case Ip.Renewals.IpDecisionChangeFacts change:
                values["dueDate"] = Day(change.DueDate);
                values["lastPayableDate"] = Day(change.LastPayableDate);
                values["decision"] = change.ChangedDecision;
                outcome = "Changed";
                break;
        }

        var step = new DecisionRecordStep(definition.Code, Taken: true, values, outcome, [new DecisionRecordRef(IpRightTable, facts.RightId)]);
        var steps = new List<(DecisionRecordStep Step, DecisionActionDefinition Def)> { (step, definition) };
        var recordClass = definition.RecordClass == DecisionRecordClass.Judgement ? RecordedDecisionClass.Judgement : RecordedDecisionClass.Routine;
        return new Plan(recordClass, AuthorizedOutcome, steps, steps);
    }

    /// <summary>The review shape the shared builders read: the person as confirmer, no policy version, no Signal, filed under the right, the family as the
    /// core.</summary>
    private static DecisionRecordRequest IpPeriodRecordReview(
        Ip.Renewals.IpPeriodRecordFacts facts, Plan plan, Guid key, DecisionRecordCore core, Guid person, string? reason, DateTimeOffset decidedOn) => new(
        ReviewId: key,
        PolicyVersionId: Guid.Empty,
        Core: core,
        ItemSubject: new DecisionRecordRef(IpRightTable, facts.RightId),
        ConfirmedByUserId: person,
        DecidedOn: decidedOn,
        Steps: plan.Steps.Select(s => s.Step).ToList(),
        FollowOns: [],
        GateTier: Ai.PublicContracts.DecisionGateTier.ToText(Ai.PublicContracts.DecisionGateTier.Resolve(plan.Steps[0].Def.Gate!)),
        ResolvedSignalIds: [],
        FactValues: facts.ToFactValues(),
        DeciderRole: "ip-right-editor",
        Because: null,
        Reason: reason?.Trim());

    /// <summary>
    /// The fact (in <c>sprk_factsnapshot</c>'s <c>facts</c>) under which a human billing decision stores the D-122 set it read before its
    /// record (ebilling-r1 tasks 100 and 105): <c>{ "setReadAtUtc": "...Z", "signals": [ { "id": ..., "policyCode": ... } ] }</c>. The ids
    /// themselves are the record's <c>resolvedSignalIds</c> (covered by the hash); this fact adds only what the close needs.
    /// </summary>
    internal const string BillingResolvedSetFact = "resolvedSignalSet";

    /// <summary>The D-122 set a recorded billing decision stored (<see cref="FindBillingDecisionResolvedSetAsync"/>): ids, the instant the
    /// set was read and each Signal's policy code. Never record text.</summary>
    /// <param name="SetReadAtUtc">Null when the record lists no Signal and stored no set (a record written before the set was stored).</param>
    /// <param name="ConfirmedByUserId">The record's <c>sprk_confirmedby</c> (the deciding person's <c>systemuserid</c>, as the writer wrote
    /// it); null for a system decision. A repeat names this decider, never one read from a column a person can edit.</param>
    /// <param name="Reason">The record's <c>sprk_reason</c> as stored (095f-2c review round 1); null when the column is empty.</param>
    /// <param name="Note">The record's stored <c>values.note</c> (095f-2c review round 1); null when the decision took no note.</param>
    /// <param name="StoredContentReadable">True only when <see cref="StoredSetOf"/> could read the record's step and its <c>values</c> (a
    /// note that is absent or null is readable and means none). False (the default) means <see cref="Reason"/> and <see cref="Note"/> must not
    /// be trusted: a caller that finishes a decision from the stored content refuses (fail closed).</param>
    /// <param name="ActionCode">ebilling-r1 iss029: the record's <c>sprk_actioncode</c> (a billing code), for <see cref="PreflightBillingRepeat"/>.</param>
    /// <param name="ContentHash">ebilling-r1 iss029: the record's stored content hash (<see cref="BillingDecisionHash"/>, <c>sprk_steps.reviewHash</c>);
    /// null when it cannot be read, which <see cref="PreflightBillingRepeat"/> refuses as the write does.</param>
    internal sealed record BillingStoredResolvedSet(
        Guid RecordId, DateTime? SetReadAtUtc, IReadOnlyList<(Guid SignalId, string PolicyCode)> Signals, Guid? ConfirmedByUserId = null,
        string? Reason = null, string? Note = null, bool StoredContentReadable = false, string? ActionCode = null, string? ContentHash = null);

    /// <summary>
    /// ebilling-r1 tasks 100 and 105 (D-122, additive; ontology-r1 approved): the set the billing decision <paramref name="decisionId"/> on
    /// <paramref name="subject"/> stored with its Decision Record, so a retry closes EXACTLY that set (the record's hash covers its
    /// <c>resolvedSignalIds</c>; a fresh read would differ once the first attempt closed any). Read only, through
    /// <see cref="BillingRecordsQueryAsync"/> (the "already recorded" lookup's query, unchanged: a row a person created with the key is never
    /// trusted). Null: no record, so this is a first attempt. Writes nothing; <see cref="WriteBillingDecisionAsync"/> and its hash are unchanged.
    /// </summary>
    /// <exception cref="DecisionRecordRefusedException"><see cref="DecisionRecordRefusalReason.ReviewInvalid"/>: more than one record
    /// matches the key (never one is picked), or the record lists Signals whose stored set cannot be read.
    /// <see cref="DecisionRecordRefusalReason.BillingRecordLookupFailed"/>: the lookup faulted. Nothing is written.</exception>
    internal async Task<BillingStoredResolvedSet?> FindBillingDecisionResolvedSetAsync(
        DecisionRecordRef subject, Guid decisionId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(subject);
        if (!SubjectLookupByEntity.ContainsKey(subject.Entity) || subject.Id == Guid.Empty || decisionId == Guid.Empty)
        {
            throw new DecisionRecordRefusedException(DecisionRecordRefusalReason.ReviewInvalid, "A billing subject and a decision id are required.");
        }

        var key = BillingDecisionKey.IdOf(subject.Entity, subject.Id, decisionId);
        List<Entity> rows;
        try
        {
            var query = await BillingRecordsQueryAsync(subject, key, BillingStoredSetColumns, ct).ConfigureAwait(false);
            rows = ((await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false))?.Entities ?? Enumerable.Empty<Entity>())
                .Where(IsBillingRow)
                .ToList();
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            throw new DecisionRecordRefusedException(
                DecisionRecordRefusalReason.BillingRecordLookupFailed,
                "Whether the billing decision's Decision Record already exists could not be checked, so nothing was written.",
                innerException: ex);
        }

        if (rows.Count == 0)
        {
            return null;
        }

        return StoredSetOf(rows);
    }

    /// <summary>The columns <see cref="StoredSetOf"/> reads.</summary>
    private static readonly string[] BillingStoredSetColumns = ["sprk_actioncode", "sprk_steps", "sprk_factsnapshot", "sprk_confirmedby", "sprk_reason"];

    private static bool IsBillingRow(Entity r) =>
        r.Id != Guid.Empty && r.GetAttributeValue<string>("sprk_actioncode") is { } code && BillingSubjectByCode.ContainsKey(code);

    /// <summary>
    /// ebilling-r1 task 100 (K2, ontology-r1 review): <see cref="FindBillingDecisionResolvedSetAsync"/> for MANY subjects of one table under
    /// one decision id, in ONE paged query instead of one per subject: the subject lookup <c>In</c> the ids, then
    /// <see cref="AddBillingWriterFilterAsync"/> (created by the writer identity, billing codes: the single lookup's filter, unchanged), and
    /// each row's key (<c>sprk_steps.reviewId</c>) matched in memory against the subjects' keys. A row whose key is none of them is another
    /// decision's and is ignored. Every subject is answered: its stored set, or null (no record, a first attempt). The writer's existing IN
    /// lists are not chunked, so neither is this one (the caller sends at most 1,000 ids).
    /// </summary>
    /// <exception cref="DecisionRecordRefusedException"><see cref="DecisionRecordRefusalReason.ReviewInvalid"/>: a bad argument, more than one
    /// record under one subject's key (fails closed, as the single lookup), or a record whose stored set cannot be read.
    /// <see cref="DecisionRecordRefusalReason.BillingRecordLookupFailed"/>: the lookup faulted. Nothing is written.</exception>
    internal async Task<IReadOnlyDictionary<Guid, BillingStoredResolvedSet?>> FindBillingDecisionResolvedSetsAsync(
        string subjectEntity, IReadOnlyCollection<Guid> subjectIds, Guid decisionId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(subjectIds);
        if (subjectEntity is null || !SubjectLookupByEntity.TryGetValue(subjectEntity, out var lookup)
            || decisionId == Guid.Empty || subjectIds.Any(id => id == Guid.Empty))
        {
            throw new DecisionRecordRefusedException(DecisionRecordRefusalReason.ReviewInvalid, "A billing subject and a decision id are required.");
        }

        var subjectByKey = subjectIds.Distinct().ToDictionary(id => BillingDecisionKey.IdOf(subjectEntity, id, decisionId));
        var found = subjectByKey.Values.ToDictionary(id => id, _ => new List<Entity>());
        if (found.Count == 0)
        {
            return new Dictionary<Guid, BillingStoredResolvedSet?>();
        }

        try
        {
            var query = new QueryExpression(Table)
            {
                ColumnSet = new ColumnSet(BillingStoredSetColumns),
                NoLock = true,
                PageInfo = new PagingInfo { Count = 5000, PageNumber = 1 },
            };
            query.Criteria.AddCondition(lookup, ConditionOperator.In, found.Keys.Cast<object>().ToArray());
            await AddBillingWriterFilterAsync(query, ct).ConfigureAwait(false);
            while (true)
            {
                var page = await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
                foreach (var row in (page?.Entities ?? Enumerable.Empty<Entity>()).Where(IsBillingRow))
                {
                    if (StoredReviewIdOf(row) is { } key && subjectByKey.TryGetValue(key, out var subjectId))
                    {
                        found[subjectId].Add(row);
                    }
                }

                if (page is not { MoreRecords: true })
                {
                    break;
                }

                query.PageInfo.PageNumber++;
                query.PageInfo.PagingCookie = page.PagingCookie;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            throw new DecisionRecordRefusedException(
                DecisionRecordRefusalReason.BillingRecordLookupFailed,
                "Whether the billing decision's Decision Records already exist could not be checked, so nothing was written.",
                innerException: ex);
        }

        return found.ToDictionary(f => f.Key, f => f.Value.Count == 0 ? null : StoredSetOf(f.Value));
    }

    /// <summary>The record's key (<c>sprk_steps.reviewId</c>); null when unreadable.</summary>
    private static Guid? StoredReviewIdOf(Entity row)
    {
        try
        {
            using var steps = JsonDocument.Parse(row.GetAttributeValue<string>("sprk_steps") ?? "{}");
            return steps.RootElement.ValueKind == JsonValueKind.Object
                && steps.RootElement.TryGetProperty("reviewId", out var id) && id.ValueKind == JsonValueKind.String
                && Guid.TryParse(id.GetString(), out var key)
                ? key
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The stored set of the ONE record under a key; more than one fails closed. Throws <see cref="DecisionRecordRefusalReason.ReviewInvalid"/>.</summary>
    private static BillingStoredResolvedSet StoredSetOf(IReadOnlyList<Entity> rows)
    {
        if (rows.Count > 1)
        {
            // Fail closed: two records under one key (a concurrent pair) may store different sets; picking one could close the wrong set.
            throw new DecisionRecordRefusedException(
                DecisionRecordRefusalReason.ReviewInvalid,
                "More than one Decision Record matches this billing decision, so its stored Signal set is ambiguous; nothing was written.");
        }

        var row = rows[0];
        var ids = StoredResolvedSignalIdsOf(row);
        var stored = StoredResolvedSetFactOf(row);
        if (ids is null || (ids.Count > 0 && (stored is null || ids.Any(id => !stored.Value.Codes.ContainsKey(id)))))
        {
            throw new DecisionRecordRefusedException(
                DecisionRecordRefusalReason.ReviewInvalid,
                "The recorded billing decision lists Signals whose stored set cannot be read; nothing was written.");
        }

        var (note, contentReadable) = StoredNoteOf(row);
        return new BillingStoredResolvedSet(
            row.Id,
            stored?.ReadAt,
            ids.Select(id => (id, stored!.Value.Codes[id])).ToList(),
            row.GetAttributeValue<EntityReference>("sprk_confirmedby")?.Id is { } by && by != Guid.Empty ? by : null,
            row.GetAttributeValue<string>("sprk_reason") is { Length: > 0 } reason ? reason : null,
            note,
            contentReadable,
            row.GetAttributeValue<string>("sprk_actioncode"),
            StoredBillingHashOf(row));
    }

    private const string NoteValueKey = "note";

    /// <summary>
    /// 095f-2c review round 1: the optional note a billing record stored (<c>sprk_steps</c>: the record's own taken step, <c>values.note</c>,
    /// which <see cref="BillingDecisionHash"/> covers), read the way approve reads its stored amount. <c>Readable</c> is false when the step
    /// or its <c>values</c> cannot be read, or the note is not a non-blank string (a note that is absent or JSON null is readable and means none).
    /// </summary>
    private static (string? Note, bool Readable) StoredNoteOf(Entity row)
    {
        try
        {
            using var steps = JsonDocument.Parse(row.GetAttributeValue<string>("sprk_steps") ?? "{}");
            var code = row.GetAttributeValue<string>("sprk_actioncode");
            if (steps.RootElement.ValueKind != JsonValueKind.Object
                || !steps.RootElement.TryGetProperty("steps", out var list) || list.ValueKind != JsonValueKind.Array)
            {
                return (null, false);
            }

            foreach (var step in list.EnumerateArray())
            {
                if (step.ValueKind != JsonValueKind.Object
                    || !step.TryGetProperty("code", out var stepCode) || stepCode.ValueKind != JsonValueKind.String || stepCode.GetString() != code
                    || !step.TryGetProperty("taken", out var taken) || taken.ValueKind != JsonValueKind.True)
                {
                    continue;
                }

                if (!step.TryGetProperty("values", out var values) || values.ValueKind != JsonValueKind.Object)
                {
                    return (null, false);
                }

                if (!values.TryGetProperty(NoteValueKey, out var note) || note.ValueKind == JsonValueKind.Null)
                {
                    return (null, true);
                }

                return note.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(note.GetString())
                    ? (note.GetString(), true)
                    : (null, false);
            }

            return (null, false);
        }
        catch (JsonException)
        {
            return (null, false);
        }
    }

    /// <summary>The record's <c>resolvedSignalIds</c> from <c>sprk_steps</c>; null when unreadable.</summary>
    private static IReadOnlyList<Guid>? StoredResolvedSignalIdsOf(Entity row)
    {
        try
        {
            using var steps = JsonDocument.Parse(row.GetAttributeValue<string>("sprk_steps") ?? "{}");
            if (steps.RootElement.ValueKind != JsonValueKind.Object
                || !steps.RootElement.TryGetProperty("resolvedSignalIds", out var list) || list.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var ids = new List<Guid>();
            foreach (var item in list.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String || !Guid.TryParse(item.GetString(), out var id) || id == Guid.Empty)
                {
                    return null;
                }

                ids.Add(id);
            }

            return ids;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The <see cref="BillingResolvedSetFact"/> fact from <c>sprk_factsnapshot</c>: when the set was read and each id's policy
    /// code; null when absent or unreadable.</summary>
    private static (DateTime ReadAt, Dictionary<Guid, string> Codes)? StoredResolvedSetFactOf(Entity row)
    {
        try
        {
            using var snapshot = JsonDocument.Parse(row.GetAttributeValue<string>("sprk_factsnapshot") ?? "{}");
            if (snapshot.RootElement.ValueKind != JsonValueKind.Object
                || !snapshot.RootElement.TryGetProperty("facts", out var facts) || facts.ValueKind != JsonValueKind.Object
                || !facts.TryGetProperty(BillingResolvedSetFact, out var set) || set.ValueKind != JsonValueKind.Object
                || !set.TryGetProperty("setReadAtUtc", out var at) || at.ValueKind != JsonValueKind.String
                || !DateTime.TryParseExact(at.GetString(), "O", CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var readAt)
                || !set.TryGetProperty("signals", out var signals) || signals.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var codes = new Dictionary<Guid, string>();
            foreach (var signal in signals.EnumerateArray())
            {
                if (signal.ValueKind != JsonValueKind.Object
                    || !signal.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String || !Guid.TryParse(id.GetString(), out var signalId)
                    || !signal.TryGetProperty("policyCode", out var code) || code.ValueKind != JsonValueKind.String || code.GetString() is not { Length: > 0 } policyCode)
                {
                    return null;
                }

                codes[signalId] = policyCode;
            }

            return (DateTime.SpecifyKind(readAt, DateTimeKind.Utc), codes);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>K2: the content hash a billing record stored in <c>sprk_steps</c> (<c>reviewHash</c>, right after the key); null when the
    /// column is missing, not JSON, or carries none. A null never matches, so such a record refuses a repeat instead of answering it.</summary>
    private static string? StoredBillingHashOf(Entity row)
    {
        try
        {
            using var steps = JsonDocument.Parse(row.GetAttributeValue<string>("sprk_steps") ?? "{}");
            return steps.RootElement.ValueKind == JsonValueKind.Object
                && steps.RootElement.TryGetProperty("reviewHash", out var hash) && hash.ValueKind == JsonValueKind.String
                ? hash.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The columns a resolved Signal's subject is read from: the pair id and every subject lookup (the commit route reads the same
    /// ones, task 141), so <see cref="DecisionCommitService.ToRow"/> derives the subject exactly as the commit route does.</summary>
    private static readonly string[] BillingSignalSubjectColumns =
        ["sprk_regardingrecordid", "sprk_corerecordtype", "sprk_corerecordid", .. SignalWriter.RegardingLookupByEntity.Values];

    /// <summary>
    /// ontology-r1 F4-1 (D-123, secure-if-any): the subject of every Signal a billing decision resolves, read app-only through the shared
    /// sysadmin reader (one query by id; the writer may use that reader only for <c>RetrieveMultipleAsync</c>, D-34), as parents of the
    /// record's owner question. The rule is the commit route's own, REUSED, not copied: <see cref="DecisionCommitService.ToRow"/> derives the
    /// subject from the subject lookup that carries the pair id, and <see cref="DecisionCommitService.SignalSubjectsOf"/> keeps it (a Signal
    /// with no pair id and no core adds none; one with a core but no pair id is refused here, because its core would never be asked; a pair
    /// id no single lookup carries is refused). Without this, a finding about a line under a secure record
    /// could be closed by an invoice decision whose record an ordinary team owns.
    /// </summary>
    /// <exception cref="DecisionRecordRefusedException"><see cref="DecisionRecordRefusalReason.OwnerRefused"/>
    /// (<see cref="RecordOwnerRefusal.ParentUndetermined"/>): a Signal does not exist, or its subject cannot be determined.
    /// <see cref="DecisionRecordRefusalReason.OwnerResolutionFailed"/>: the Signals could not be read (a retry may succeed). Nothing is
    /// written.</exception>
    private async Task<IReadOnlyList<DecisionRecordRef>> BillingSignalSubjectsAsync(IReadOnlyList<Guid>? signalIds, CancellationToken ct)
    {
        if (signalIds is not { Count: > 0 })
        {
            return [];
        }

        EntityCollection? found;
        try
        {
            var query = new QueryExpression("sprk_signal")
            {
                ColumnSet = new ColumnSet(BillingSignalSubjectColumns),
                TopCount = signalIds.Count,
                NoLock = true,
            };
            query.Criteria.AddCondition("sprk_signalid", ConditionOperator.In, signalIds.Cast<object>().ToArray());
            found = await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            throw new DecisionRecordRefusedException(
                DecisionRecordRefusalReason.OwnerResolutionFailed,
                "A Signal the decision resolves could not be read, so the Decision Record owner is unknown; nothing was written.",
                RecordOwnerRefusal.ParentUndetermined,
                ex);
        }

        var byId = new Dictionary<Guid, Entity>();
        foreach (var entity in found?.Entities ?? Enumerable.Empty<Entity>())
        {
            if (entity.Id != Guid.Empty)
            {
                byId.TryAdd(entity.Id, entity);
            }
        }

        var rows = new List<DecisionCommitService.SignalRow>(signalIds.Count);
        foreach (var signalId in signalIds)
        {
            if (!byId.TryGetValue(signalId, out var row))
            {
                throw new DecisionRecordRefusedException(
                    DecisionRecordRefusalReason.OwnerRefused,
                    "A Signal the decision resolves does not exist, so the Decision Record owner is unknown; nothing was written.",
                    RecordOwnerRefusal.ParentUndetermined);
            }

            var signal = DecisionCommitService.ToRow(signalId, row);
            if ((signal.HasCore || signal.CoreMalformed) && signal.SubjectId is null)
            {
                // The commit route first requires every resolved Signal to sit on the request's own core, so a Signal's core is always one of the
                // record's parents. The billing request's core is derived from its subject, so a Signal on some other core would add no parent
                // here (SignalSubjectsOf skips a Signal with no pair id) and its core would never be asked. Unknown parent: refused, never dropped.
                throw new DecisionRecordRefusedException(
                    DecisionRecordRefusalReason.OwnerRefused,
                    "A Signal the decision resolves sits on a core record but names no subject, so the Decision Record owner is unknown; nothing was written.",
                    RecordOwnerRefusal.ParentUndetermined);
            }

            rows.Add(signal);
        }

        return DecisionCommitService.SignalSubjectsOf(rows);
    }

    /// <summary>ontology-r1 F4-1: a billing decision's policy version, when it names one, must exist; the record would otherwise reference a
    /// version no rule ever had. Read app-only through the shared sysadmin reader (a query by id, D-34, as for the Signals).</summary>
    /// <exception cref="DecisionRecordRefusedException"><see cref="DecisionRecordRefusalReason.ReviewInvalid"/>: no such policy version.
    /// <see cref="DecisionRecordRefusalReason.BillingRecordLookupFailed"/>: the read faulted (a retry may succeed). Nothing is written.</exception>
    private async Task RequireBillingPolicyVersionAsync(Guid? policyVersionId, CancellationToken ct)
    {
        if (NoneIfEmpty(policyVersionId) is not { } versionId)
        {
            return;
        }

        bool exists;
        try
        {
            var query = new QueryExpression("sprk_policyversion")
            {
                ColumnSet = new ColumnSet("sprk_policyversionid"),
                TopCount = 1,
                NoLock = true,
            };
            query.Criteria.AddCondition("sprk_policyversionid", ConditionOperator.Equal, versionId);
            var rows = await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
            exists = rows?.Entities?.Any(e => e.Id == versionId) == true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            throw new DecisionRecordRefusedException(
                DecisionRecordRefusalReason.BillingRecordLookupFailed,
                "The billing decision's policy version could not be read, so nothing was written.",
                innerException: ex);
        }

        if (!exists)
        {
            throw new DecisionRecordRefusedException(
                DecisionRecordRefusalReason.ReviewInvalid,
                "PolicyVersionId names no policy version; nothing was written.");
        }
    }

    /// <summary>
    /// D-34 / D-75: the core record of a billing subject, and also of the per-record Procedure entry's core subject (task 084h-1: a matter,
    /// project or work assignment takes the resolver's CORE branch and is its own core, with no ancestor read), derived from the subject's OWN
    /// core lookups by <see cref="CoreAncestorResolver"/> (a line's core is never its invoice's). Only a single derived core is a core here; none or several is returned as no core, and the shared
    /// filing step (<see cref="FileUnderSubjectAsync"/>, ebilling-r1 026) refuses it (SubjectUnfileable). The derivation is handed to that
    /// step, so it is not paid for twice. A FAILED derivation is refused here with its own class: a fault is FilingFailed (a retry may
    /// succeed), a data condition SubjectUnfileable.
    /// </summary>
    /// <exception cref="DecisionRecordRefusedException"><see cref="DecisionRecordRefusalReason.FilingFailed"/>: the record-type catalog read
    /// faulted, or it has no row for the core (the record could not carry its core pair, which an invoice-family subject requires), or the
    /// derivation faulted. <see cref="DecisionRecordRefusalReason.SubjectUnfileable"/>: the derivation failed on a data condition.</exception>
    /// <param name="alreadyDerived">The derivation of <paramref name="subject"/>, when the caller has it.</param>
    private async Task<(DecisionRecordCore? Core, CoreAncestorResult? Derived)> ResolveBillingCoreAsync(
        DecisionRecordRef subject, CancellationToken ct, CoreAncestorResult? alreadyDerived = null)
    {
        var derived = alreadyDerived ?? await _coreAncestors.ResolveStampsAsync(subject.Entity, subject.Id, ct).ConfigureAwait(false);
        if (!derived.Succeeded)
        {
            // Classified HERE, as the filing step classifies its own (FileUnderSubjectAsync): handing no core on would let a second
            // derivation that succeeds reach the 026 core check with no core, a permanent refusal for a transient fault (adversarial F1).
            throw derived.IsPermanent
                ? new DecisionRecordRefusedException(
                    DecisionRecordRefusalReason.SubjectUnfileable,
                    "The decision's subject cannot be filed: the records it sits under conflict, or it no longer exists; nothing was written.")
                : FilingFailed(subject, derived.Error);
        }

        if (derived.Stamps is not [var own])
        {
            return (null, derived); // the filing step's invoice-family check refuses it (SubjectUnfileable)
        }

        (Guid Id, string DisplayName)? typeRow;
        try
        {
            typeRow = await _regarding.ResolveRecordTypeRefAsync(own.EntityType, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            throw FilingFailed(subject, $"the record-type catalog could not be read ({ex.GetType().Name})", ex);
        }

        if (typeRow is not { } type || type.Id == Guid.Empty)
        {
            throw FilingFailed(subject, $"the record-type catalog has no row for {own.EntityType}");
        }

        return (new DecisionRecordCore(own.EntityType, own.RecordId, type.Id), derived);
    }

    /// <summary>One logging/metering point for every refusal: reason only, never fact values, values or reasons text.</summary>
    private void LogRefusal(Guid reviewId, DecisionRecordRefusedException ex)
    {
        if (ex.Reason == DecisionRecordRefusalReason.GateSkippedNoUnitTeam)
        {
            // D-144: the communication's owner or its owning business unit cannot be read. Not a failure (counted on the SKIP
            // counter, never ontology.writer.failures), but Warning, not Information: a decision went unrecorded and an operator can
            // act on it (uac-r2 K3: a visible, dimensioned skip). Ids and the resolver's refusal code only (D-123).
            _logger.LogWarning(DecisionRecordEvents.GateDecisionSkippedNoUnitTeam,
                "Gate decision {EvaluationId} not recorded: its communication's owner or owning business unit cannot be read "
                + "(ownerRefusal={OwnerRefusalCode}).", reviewId, ex.OwnerRefusalCode);
            OntologyWriterTelemetry.RecordSkip(ex.Reason);
            return;
        }

        if (ex.Reason == DecisionRecordRefusalReason.GateSkippedOwnerDisabled)
        {
            // D-144 as amended (uac-r2 K2): same shape as the skip above. A disabled owner cannot be assigned a record and does not recover on
            // a retry, so it is metered as a skip, not a failure, and logged at Warning so an operator can see it.
            _logger.LogWarning(DecisionRecordEvents.GateDecisionSkippedOwnerDisabled,
                "Gate decision {EvaluationId} not recorded: its communication's owning user is disabled.", reviewId);
            OntologyWriterTelemetry.RecordSkip(ex.Reason);
            return;
        }

        _logger.LogError(DecisionRecordEvents.WriteRefused, ex,
            "Decision Record writer refused review {ReviewId} (reason={Reason}, ownerRefusal={OwnerRefusalCode}).",
            reviewId, ex.Reason, ex.OwnerRefusalCode);
        OntologyWriterTelemetry.RecordFailure(ex.Reason);
    }

    /// <summary>
    /// THE record's one create, for every entry point (<see cref="WriteAsync(DecisionRecordRequest, DecisionRecordOwner?, CancellationToken)"/>,
    /// <see cref="WriteGateDecisionAsync"/> and, task 153, <see cref="WriteConditionClearedAsync"/>): the content (<see cref="Content"/>), the
    /// filing and owner (<see cref="FiledAndOwnedAsync"/>),
    /// the one <c>CreateAsync</c>, and the secure-owner read-back. A second create site is pinned out by
    /// <c>DecisionRecordContextImmutabilityTests</c>.
    /// </summary>
    private async Task<DecisionRecordWriteResult> CreateAsync(
        DecisionRecordRequest request, Plan plan, DecisionRecordOwner? resolvedOwner, CancellationToken ct)
    {
        var content = Content(request, plan);
        // Filed under its subject and owned (FiledAndOwnedAsync); the route's step-1f filing and owner are applied with no read.
        var (entity, recordOwner) = await FiledAndOwnedAsync(
            request, resolvedOwner, ct, plan.AlreadyDerived, plan.IsGate, plan.NoRequester).ConfigureAwait(false);
        var owner = recordOwner.Resolution;
        foreach (var (column, value) in content)
        {
            entity[column] = value;
        }

        Guid? secureTeamId = owner.IsSecureOwner ? owner.OwningTeamId : null;

        // Task 084h-5: a keyed entry point's derived primary id (DecisionRecordIdOf), so Dataverse refuses a second create of the same
        // decision. Null for the review path and for an entry that is switched off: Dataverse picks the id, as before.
        if (plan.RecordId is { } derivedId)
        {
            entity.Id = derivedId;
        }

        Guid recordId;
        try
        {
            recordId = await _writerClient.CreateAsync(entity, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when ((ex is not OperationCanceledException || !ct.IsCancellationRequested) && plan.RecordId is not null && IsDuplicateRecord(ex))
        {
            // Task 084h-5: the derived id is taken, so this decision's record already exists (a concurrent attempt created it, or the SDK's
            // internal retry of this very call's committed create). Not a refusal here: the entry point re-runs its lookup and answers with
            // that lookup's rules. No secure-owner read-back runs, as on the lookup-found path. Review F1: the participant share does not run
            // here either; the entry point runs it (carried on the exception) only when the record it finds is this call's own derived id.
            var duplicateOwnerPrincipal = recordOwner.Principal;
            var duplicateSubjectId = SubjectOf(request).Id;
            var duplicateIsGate = plan.IsGate;
            var duplicateSecureTeamId = secureTeamId;
            var duplicateOwningTeamId = owner.OwningTeamId;
            throw new DerivedRecordIdTakenException(
                ex,
                plan.RecordId.Value,
                id => _restamp.RestampAfterCreateAsync(Table, id, entity.Attributes.Keys.ToArray(), _logger, "Decision Record"),
                id => ShareParticipantsAsync(id, duplicateSubjectId, duplicateOwnerPrincipal, duplicateIsGate, duplicateSecureTeamId, duplicateOwningTeamId));
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Wrapped, not leaked: the commit route handles ONE exception type from this writer. The inner exception is kept.
            // A timeout can leave the row created; the route must not assume "failed" means "absent" without a check.
            var denied = IsDataverseAccessDenied(ex);
            throw new DecisionRecordRefusedException(
                denied ? DecisionRecordRefusalReason.DataverseAccessDenied : DecisionRecordRefusalReason.CreateFailed,
                denied
                    ? "Dataverse refused the Decision Record create for lack of a privilege; no record was written."
                    : "The Decision Record create failed; the record may not have been written.",
                innerException: ex);
        }

        // #4948: directly after the create, before the owner read-back and the share.
        await _restamp.RestampAfterCreateAsync(Table, recordId, entity.Attributes.Keys.ToArray(), _logger, "Decision Record")
            .ConfigureAwait(false);

        if (secureTeamId is { } expectedTeam)
        {
            await VerifySecureOwnerAsync(recordId, expectedTeam, ct).ConfigureAwait(false);
        }

        await ShareParticipantsAsync(recordId, SubjectOf(request).Id, recordOwner.Principal, plan.IsGate, secureTeamId, owner.OwningTeamId)
            .ConfigureAwait(false);

        _logger.LogInformation(
            "Decision Record {RecordId} written for review {ReviewId}: class {RecordClass}, {SignalCount} Signal(s).",
            recordId, request.ReviewId, plan.Class, request.ResolvedSignalIds.Count);

        return new DecisionRecordWriteResult(recordId, plan.Class, request.ResolvedSignalIds)
        {
            SecureOwnerTeamId = secureTeamId,
        };
    }

    /// <summary>
    /// The participant share after a record has landed, for the create path and (task 084h-5 review F1) for the duplicate path that answers
    /// with this call's own record. Never throws (the share classes swallow their faults; the record has landed).
    /// </summary>
    private async Task ShareParticipantsAsync(
        Guid recordId, Guid subjectId, EntityReference? principal, bool isGate, Guid? secureTeamId, Guid? owningTeamId)
    {
        // Task 042b (D-169): a gate record owned by an unfiled communication's own user (the only record with a Principal owner, D-144) is
        // also readable by the communication's internal sharees. After the create, never before. A team-owned record is shared only for a
        // Direct message (D-215, below).
        if (principal is { LogicalName: "systemuser", Id: var ownerUserId })
        {
            await _participantShares.ShareAtWriteAsync(recordId, subjectId, ownerUserId).ConfigureAwait(false);
        }
        else if (isGate && secureTeamId is null && owningTeamId is { } ownerTeamId)
        {
            // D-215 (uac-r2 task 198 Part E): a team-owned gate record is shared only when its communication is an unfiled Direct message
            // (Direct-message owner team); for every other communication the call writes nothing (D-123). Never throws.
            await _participantShares.ShareTeamOwnedAtWriteAsync(recordId, subjectId, ownerTeamId).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Task 043 / 142: resolves the Decision Record's owner over every parent it will sit under, with every owner refusal the write
    /// would give, and the record's whole FILING (every read the write would make: the record-type catalog, the stamp derivation and
    /// its column probe), so a parent the filing adds can never be left out of the answer and no filing read is left for after the
    /// sends. The commit route calls it before its first write and passes the answer to
    /// <see cref="WriteAsync(DecisionRecordRequest, DecisionRecordOwner?, CancellationToken)"/>, which applies it with no read. Writes
    /// nothing.
    /// </summary>
    /// <exception cref="DecisionRecordRefusedException">The owner was refused, the subject cannot be filed, or the resolver or the
    /// filing derivation failed (<see cref="DecisionRecordRefusalReason.OwnerResolutionFailed"/> /
    /// <see cref="DecisionRecordRefusalReason.FilingFailed"/>).</exception>
    public async Task<DecisionRecordOwner> ResolveOwnerAsync(DecisionRecordRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        try
        {
            return (await FiledAndOwnedAsync(request, handed: null, ct).ConfigureAwait(false)).Owner;
        }
        catch (DecisionRecordRefusedException ex)
        {
            _logger.LogError(DecisionRecordEvents.WriteRefused, ex,
                "Decision Record writer refused the owner for review {ReviewId} (reason={Reason}, ownerRefusal={OwnerRefusalCode}).",
                request.ReviewId, ex.Reason, ex.OwnerRefusalCode);
            OntologyWriterTelemetry.RecordFailure(ex.Reason);
            throw;
        }
    }

    /// <summary>
    /// The review's owner, in D-134's order. FIRST every parent (<paramref name="context"/>, <see cref="OwnershipContextOf"/>): a refusal
    /// refuses and a secure answer stands (item 7, binding: a secure parent wins). Only when that answer is ordinary AND the review has
    /// no core (a core filing always takes precedence) AND a personal To Do's Assigned To named one enabled user, the owner is that
    /// user's business-unit team (<see cref="RecordOwnershipContext.ForUserTeam"/>), with the same refusals. Otherwise the parents' answer.
    /// </summary>
    private async Task<DecisionRecordOwner> ResolveRequestOwnerAsync(
        DecisionRecordRequest request, RecordOwnershipContext context, DecisionRecordFiling filing, CancellationToken ct)
    {
        var (owner, principal) = await ResolveOwnerCoreAsync(context, requireTeam: true, ct).ConfigureAwait(false);
        // spaarke-data-onboarding-r1 036c item (a): a record filed under an import batch is owned by the resolver's batch rule (the
        // configured approver team) alone; an assignee never moves it to a person's team.
        if (!owner.IsSecureOwner && principal is null && request.Core is null && !IsImportBatchSubject(request)
            && request.AssigneeSystemUserId is { } assignee && assignee != Guid.Empty)
        {
            (owner, _) = await ResolveOwnerCoreAsync(
                RecordOwnershipContext.ForUserTeam(assignee) with { RequestedBy = context.RequestedBy }, requireTeam: true, ct).ConfigureAwait(false);
        }

        return new DecisionRecordOwner(owner, context.Parents, request.AssigneeSystemUserId, filing, principal);
    }

    /// <summary>spaarke-data-onboarding-r1 036c item (a): true when the record is filed under an import batch (<see cref="SubjectOf"/>).</summary>
    private static bool IsImportBatchSubject(DecisionRecordRequest request) =>
        string.Equals(SubjectOf(request).Entity, ImportBatchSubjectEntity, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The ownership question for a review (D-39 / D-129, uac-r2 F1, contract C3): EVERY parent the record sits under, as one list:
    /// the core record first (it decides an ordinary record's business unit), then the record's subject (<see cref="SubjectOf"/>; a
    /// no-core review's primary parent), every core its filing derived from that subject (<paramref name="derivedCores"/>, the stamp
    /// the record carries), and the subject of every Signal the record resolves, primary and also-resolve. Duplicates collapse
    /// (<see cref="RecordOwnershipContext.ForParents"/>). The resolver reads them all (secure-if-any) and the list is not bounded or
    /// truncated here; the route caps the Signals it resolves (25), so nothing is dropped. A user-owned subject (a personal To Do) is
    /// the resolver's call, never a writer-picked owner (D-134's assignee is applied after this answer, by
    /// <see cref="ResolveRequestOwnerAsync"/>, and only when it is ordinary). A parent whose table is not an ownership parent is
    /// ignored by the resolver itself, as for every other writer. The deciding user is the person who asked
    /// (<see cref="RecordOwnershipContext.RequestedBy"/>, #1783 / D-135): stamped as <c>sprk_createdbyperson</c>, deciding nothing
    /// about the owner. Task 153 (adversarial pass 1 F3): with <paramref name="noRequester"/> (a condition-cleared closure, written by the
    /// nightly job for nobody) no person is the requester, so <c>sprk_createdbyperson</c> stays empty as for every background-job writer
    /// (<see cref="RecordCreatorPerson"/>); the person who did the work is named only in <c>sprk_confirmedby</c>.
    /// </summary>
    internal static RecordOwnershipContext OwnershipContextOf(
        DecisionRecordRequest request, IReadOnlyList<CoreAncestorStamp> derivedCores, bool noRequester = false)
    {
        ArgumentNullException.ThrowIfNull(derivedCores);
        var subject = SubjectOf(request);

        var parents = new List<RecordOwnershipParent?>();
        if (request.Core is { } core)
        {
            parents.Add(new RecordOwnershipParent(core.EntityLogicalName, core.RecordId));
        }

        parents.Add(new RecordOwnershipParent(subject.Entity, subject.Id));
        foreach (var derived in derivedCores)
        {
            parents.Add(new RecordOwnershipParent(derived.EntityType, derived.RecordId));
        }

        foreach (var signalSubject in request.SignalSubjects ?? [])
        {
            parents.Add(new RecordOwnershipParent(signalSubject.Entity, signalSubject.Id));
        }

        // UAC task 194b fix round R (B3): the writer's own order IS sprk_decisionrecord's rule — the closed opt-out.
        return RecordOwnershipContext.ForParentsInWriterOrder(parents) with
        {
            RequestedBy = noRequester ? null : RecordRequester.Of(request.ConfirmedByUserId),
        };
    }

    /// <summary>
    /// Task 142 (contract C1): the record the Decision Record is filed under: <see cref="DecisionRecordRequest.ItemSubject"/>, else the
    /// core record. No I/O.
    /// </summary>
    /// <exception cref="DecisionRecordRefusedException">There is no subject (<see cref="DecisionRecordRefusalReason.OwnerMissing"/>), or
    /// its table has no subject lookup on this table (<see cref="DecisionRecordRefusalReason.SubjectUnsupported"/>).</exception>
    internal static DecisionRecordRef SubjectOf(DecisionRecordRequest request)
    {
        DecisionRecordRef? subject = request.ItemSubject is { } item && !string.IsNullOrWhiteSpace(item.Entity) && item.Id != Guid.Empty
            ? item
            : request.Core is { } core ? new DecisionRecordRef(core.EntityLogicalName, core.RecordId) : null;
        if (subject is null)
        {
            throw new DecisionRecordRefusedException(
                DecisionRecordRefusalReason.OwnerMissing,
                "A review of an item with no core record needs the item's subject record to resolve its Decision Record owner; nothing was written.");
        }

        if (!SubjectLookupByEntity.ContainsKey(subject.Entity))
        {
            throw new DecisionRecordRefusedException(
                DecisionRecordRefusalReason.SubjectUnsupported,
                "The decision's subject is not a record a Decision Record can be filed under; nothing was written.");
        }

        return subject;
    }

    /// <summary>
    /// Task 142: the ONE place a Decision Record entity is built: filed under its subject (<see cref="FileUnderSubjectAsync"/>) and owned
    /// by the resolver's answer over every parent (<see cref="OwnershipContextOf"/>), applied with <c>ApplyTo</c> (ownerid and, for the
    /// deciding user, <c>sprk_createdbyperson</c>). With <paramref name="handed"/> (the route's step-1f answer) for the same subject, its
    /// filing is applied as computed then, with NO Dataverse read: the route resolves at 1f so that a read fault refuses before any send
    /// (task 043). A handed filing that does not answer the request (another subject, or an owner answer for other parents or another
    /// assignee) is REFUSED (<see cref="DecisionRecordRefusalReason.FilingFailed"/>), never re-read: that would be a Dataverse read after
    /// the sends. With no handed filing (a non-route caller) the owner is used only when it answered for exactly these parents and
    /// assignee; otherwise it is asked again.
    /// </summary>
    private async Task<(Entity Record, DecisionRecordOwner Owner)> FiledAndOwnedAsync(
        DecisionRecordRequest request, DecisionRecordOwner? handed, CancellationToken ct, CoreAncestorResult? alreadyDerived = null, bool gate = false,
        bool noRequester = false)
    {
        var subject = SubjectOf(request);
        var entity = new Entity(Table);

        DecisionRecordFiling filing;
        if (handed?.Filing is { } computed)
        {
            // The route's contract (fix round 2, K1): a filing handed in at step 1f is for THIS subject, applied with no read. If it is
            // not, re-filing would read Dataverse after the sends began, so it refuses (fail closed) instead of silently re-reading.
            if (computed.Subject != subject)
            {
                throw HandedFilingDoesNotAnswer(request, "the handed filing is for a different subject");
            }

            foreach (var (column, value) in computed.Columns)
            {
                entity[column] = value;
            }

            filing = computed;
        }
        else
        {
            var derivedCores = await FileUnderSubjectAsync(entity, subject, alreadyDerived, ct).ConfigureAwait(false);
            filing = new DecisionRecordFiling(
                subject, entity.Attributes.ToDictionary(a => a.Key, a => a.Value, StringComparer.Ordinal), derivedCores);
        }

        RequireCoreIsTheInvoiceFamilySubjectsOwn(request, subject, filing.DerivedCores);

        // D-33/D-34/D-39 as amended by D-129 (records are owned by TEAMS), uac-r2 F1 and contract C3: the owner is uac-r2's resolver
        // asked with EVERY parent the record sits under, exactly as returned (secure-if-any). owningbusinessunit is never set here (it
        // derives from the owner); a refusal writes nothing; KeepCreator is not requested, so an Unchanged answer is refused.
        var context = OwnershipContextOf(request, filing.DerivedCores, noRequester);
        // Task 153: the gate is named by its plan (ValidateGate), not by an empty confirmer: a condition-cleared record whose person is
        // unknown also has no confirmer, and must be owned like a review, never through the gate's unfiled-communication rule.
        if (gate)
        {
            // Task 042 (security fails closed): the gate asks as the CONTENT of a communication (uac-r2's ContentOf shape). The resolver
            // applies KeepCreatorUnlessTargetIsTeamOwned to the FIRST parent it is asked about, which is the core when the communication has
            // one: then the check is made against the CORE, not against the communication. A core record is never content (owner decision
            // 2026-10-29): it stays among the parents, the record resolves record-first over every parent (secure-if-any), and a work
            // assignment with no owning team that is filed answers with its matter's (then project's) business unit, as every other path
            // does; any other core record, and an unfiled work assignment, answers with its own business unit. The D-144 owner below never
            // applies to a core. With no core the first parent is the communication itself: if it is not team-owned the resolver
            // reads ITS OWN filing (filed -> secure-if-any over what it is filed under; UNFILED -> E1, owner round 10 item 8: it keeps its
            // creator and its privacy rests on per-participant shares -> Unchanged). Task 149 / D-144 (owner decision): that Unchanged is
            // no longer a refusal. D-144 as amended (owner ruling on uac-r2 F1): a decision about an unfiled communication is owned by the
            // communication's own owning user, never by its business unit's default team (that would show its subject, privilege flag and
            // snapshot to every colleague in the unit). ResolveOwnerCoreAsync asks the resolver once more, as a plain parent, only for
            // secure-if-any (the Secure Record unit's named team still wins); a missing or unreadable owner is the by-design skip. The
            // review route never sets this.
            context = context with { KeepCreatorUnlessTargetIsTeamOwned = true };
        }

        DecisionRecordOwner owner;
        if (handed is not null && handed.Answers(context.Parents, request.AssigneeSystemUserId))
        {
            owner = handed;
        }
        else
        {
            if (handed?.Filing is not null)
            {
                // Same contract as above: a handed filing whose owner answer is for other parents (or another assignee) cannot be
                // re-asked after the sends; the route never takes this path, so reaching it is a bug and fails closed.
                throw HandedFilingDoesNotAnswer(request, "the handed owner answer is for other parents or another assignee");
            }

            if (handed is not null)
            {
                _logger.LogWarning(
                    "Decision Record owner for review {ReviewId} was resolved for other parents than the record is filed under; asking again.",
                    request.ReviewId);
            }

            owner = await ResolveRequestOwnerAsync(request, context, filing, ct).ConfigureAwait(false);
        }

        if (!owner.Resolution.IsOwned && owner.Principal is null)
        {
            throw new DecisionRecordRefusedException(
                DecisionRecordRefusalReason.OwnerRefused,
                "The resolved owner of the Decision Record is not a team; nothing was written.",
                owner.Resolution.RefusalCode ?? RecordOwnerRefusal.NoOwnerSource);
        }

        owner.Resolution.ApplyTo(entity);
        if (owner.Principal is { } principal)
        {
            entity["ownerid"] = principal; // D-144 as amended: the communication's own owning user; D-169: shared after the create (CreateAsync)
        }

        return (entity, owner);
    }

    /// <summary>
    /// Task 142 (contract C1/C2; 140-schema-delta section 9 K2): the subject lookup and the regarding pair through the SHARED regarding
    /// builder, THEN the core-ancestor stamp from the same subject. Never the other way round: the builder's ADR-024 guard refuses a row
    /// that already carries any regarding lookup, and the stamp columns are regarding lookups. Returns every core the stamp derived (the
    /// subject itself when it is a core record): they are parents of the owner question. A derived core this table has no column for is
    /// logged by the resolver and not a reason to refuse (its documented contract); every derived core is still an owner parent.
    /// </summary>
    /// <exception cref="DecisionRecordRefusedException"><see cref="DecisionRecordRefusalReason.FilingFailed"/>: the catalog read or the
    /// stamp derivation failed (fail closed, nothing written).</exception>
    private async Task<IReadOnlyList<CoreAncestorStamp>> FileUnderSubjectAsync(
        Entity entity, DecisionRecordRef subject, CoreAncestorResult? alreadyDerived, CancellationToken ct)
    {
        try
        {
            await _regarding
                .ApplySubjectLookupAndPairAsync(entity, subject.Entity, subject.Id, regardingDisplayName: null, ct)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            throw FilingFailed(subject, $"the subject lookup and pair could not be built ({ex.GetType().Name})", ex);
        }

        var stamp = await _coreAncestors.StampAsync(entity, subject.Entity, subject.Id, ct, alreadyDerived).ConfigureAwait(false);
        if (!stamp.Succeeded)
        {
            // A data condition (two different roots of one table, or a subject that no longer exists) is a refusal a retry does not
            // change; anything else is a fault (503). Neither text names a record.
            throw stamp.IsPermanent
                ? new DecisionRecordRefusedException(
                    DecisionRecordRefusalReason.SubjectUnfileable,
                    "The decision's subject cannot be filed: the records it sits under conflict, or it no longer exists; nothing was written.")
                : FilingFailed(subject, stamp.Error);
        }

        // ebilling-r1 task 026 (FR-05, FR-15, D-75): an invoice or invoice-line subject is filed under exactly ONE core record, its own
        // (the resolver reads the subject's own core lookups, never a line's invoice). None (a NoAncestor derivation) or more than one is a
        // data condition a retry does not change: refused, never written as a record with no core, or with two.
        if (InvoiceFamilyCoreRecordGuard.CoreRecordLookups.ContainsKey(subject.Entity) && stamp.Stamps.Count != 1)
        {
            throw new DecisionRecordRefusedException(
                DecisionRecordRefusalReason.SubjectUnfileable,
                "The decision's subject is an invoice or invoice line that is not filed under exactly one core record; nothing was written.");
        }

        return stamp.Stamps;
    }

    /// <summary>
    /// ebilling-r1 task 026 fix-round-1 (FR-05, D-75; ontology K3): for an invoice or invoice-line subject the decision context
    /// (<see cref="DecisionRecordRequest.Core"/>, written as <c>sprk_corerecordtype</c> / <c>sprk_corerecordid</c> and the typed
    /// lineage lookup) must BE the one core record the subject is filed under, the single stamp its filing derived. A request naming
    /// another core (a line's invoice's matter, say), or none, would record a decision against a record the subject does not belong to:
    /// refused as <see cref="DecisionRecordRefusalReason.SubjectUnfileable"/>, a data condition a retry does not change. Applies to a
    /// handed filing too (its derived cores are the ones it was computed with). Other subjects are untouched.
    /// </summary>
    internal static void RequireCoreIsTheInvoiceFamilySubjectsOwn(
        DecisionRecordRequest request, DecisionRecordRef subject, IReadOnlyList<CoreAncestorStamp> derivedCores)
    {
        if (!InvoiceFamilyCoreRecordGuard.CoreRecordLookups.ContainsKey(subject.Entity))
        {
            return;
        }

        if (derivedCores is [var own] && request.Core is { } core
            && string.Equals(core.EntityLogicalName, own.EntityType, StringComparison.OrdinalIgnoreCase)
            && core.RecordId == own.RecordId)
        {
            return;
        }

        throw new DecisionRecordRefusedException(
            DecisionRecordRefusalReason.SubjectUnfileable,
            "The decision's core record is not the one core record its invoice or invoice-line subject is filed under; nothing was written.");
    }

    /// <summary>
    /// UAC task 194b fix round (F3): the parents this writer asks the owner question over for <paramref name="request"/> — through
    /// the write's own filing and owner step (<see cref="FiledAndOwnedAsync"/>: the shared regarding builder, the derived cores,
    /// <see cref="DecisionRecordRequest.SignalSubjects"/>, then the resolver) — with no write. The parity seam: tests compare it
    /// with the reconciler's question for the existing row.
    /// </summary>
    internal async Task<IReadOnlyList<RecordOwnershipParent>> OwnershipParentsForAsync(DecisionRecordRequest request, CancellationToken ct)
    {
        var (_, owner) = await FiledAndOwnedAsync(request, handed: null, ct, noRequester: true).ConfigureAwait(false);
        return owner.Parents;
    }

    /// <summary>Fix round 2 (K1): a handed filing that does not answer the request. Logged at Error (a caller bug, not a data
    /// condition); the refusal names no record and nothing has been read or written for it.</summary>
    private DecisionRecordRefusedException HandedFilingDoesNotAnswer(DecisionRecordRequest request, string why)
    {
        _logger.LogError(
            "Decision Record writer for review {ReviewId} was handed a filing that does not answer the request ({Why}); refusing without re-reading (fail closed).",
            request.ReviewId, why);
        return new DecisionRecordRefusedException(
            DecisionRecordRefusalReason.FilingFailed,
            "The Decision Record's handed-in filing does not match the request, and it is not re-read once the commit has begun; nothing was written.");
    }

    private static DecisionRecordRefusedException FilingFailed(DecisionRecordRef subject, string? detail, Exception? inner = null) =>
        new(DecisionRecordRefusalReason.FilingFailed,
            $"The Decision Record could not be filed under its {subject.Entity} subject ({detail ?? "no detail"}); nothing was written.",
            innerException: inner);

    /// <param name="context">The ownership question.</param>
    /// <param name="requireTeam">True for every Decision Record whose owner is the resolver's team: any answer that names no team (a
    /// refusal, or an Unchanged the context never asked for) refuses HERE, before the route's first write. The one exception is the gate
    /// decision about an unfiled communication, whose owner is the communication's own owning user (D-144 as amended).</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The resolver's answer and, only for an unfiled gate communication, the owning principal to apply instead of a team.</returns>
    private async Task<(RecordOwnerResolution Resolution, EntityReference? Principal)> ResolveOwnerCoreAsync(
        RecordOwnershipContext context, bool requireTeam, CancellationToken ct)
    {
        var owner = await AskOwnerAsync(context, ct).ConfigureAwait(false);

        // Task 149 / D-144 AS AMENDED (owner ruling on uac-r2 F1). Only the gate path asks as the content of a communication
        // (KeepCreatorUnlessTargetIsTeamOwned), and its Unchanged answer means the communication is not team-owned and filed under
        // nothing (E1: it keeps its creator). The decision is then owned by the communication's OWN owning principal, never by its
        // business unit's default team (a default-team owner would show the communication's subject, privilege flag and snapshot to every
        // colleague in the unit). Secure-if-any still comes first, and it is uac-r2's predicate, not this writer's: the same parents are
        // asked once more as a plain parent ONLY to learn whether the communication sits in the Secure Record business unit. A secure
        // answer is used as returned (the named Secure team); an ordinary team answer is DISCARDED, never applied.
        var gate = context.KeepCreatorUnlessTargetIsTeamOwned;
        var askedAsPlainParent = false;
        EntityReference? principal = null;
        if (gate && owner.Outcome == RecordOwnerOutcome.Unchanged)
        {
            askedAsPlainParent = true;
            var secureCheck = await AskOwnerAsync(context with { KeepCreatorUnlessTargetIsTeamOwned = false }, ct).ConfigureAwait(false);
            if (secureCheck.IsOwned && !secureCheck.IsSecureOwner)
            {
                principal = await ReadCommunicationOwnerAsync(context, ct).ConfigureAwait(false);
            }
            else if (secureCheck.IsRefused && secureCheck.RefusalCode == RecordOwnerRefusal.NoDefaultOwnerTeam)
            {
                // The resolver decides "secure" before it looks for a default team, so this answer is "ordinary, and the unit has no
                // default team": the team is not needed any more, the communication's owner is.
                principal = await ReadCommunicationOwnerAsync(context, ct).ConfigureAwait(false);
            }
            else
            {
                owner = secureCheck; // secure (the named team), or a refusal handled below
            }
        }

        if (owner.IsRefused)
        {
            // D-144: the communication's business unit (or, for a filing the first ask could not read, a parent) cannot be read: by design
            // nothing is written, and it is a SKIP, not a failure. Limited to what D-144 names: the answer for a communication that stands
            // alone (the secure check above, or a first ask whose only parent is the communication). A core record whose unit cannot be
            // read stays a real, fail-closed refusal.
            var skip = gate
                && owner.RefusalCode is RecordOwnerRefusal.ParentUnresolved or RecordOwnerRefusal.NoDefaultOwnerTeam
                && (askedAsPlainParent || context.Parents.All(p => p.EntityLogicalName == GateSubjectEntity));
            throw new DecisionRecordRefusedException(
                skip ? DecisionRecordRefusalReason.GateSkippedNoUnitTeam : DecisionRecordRefusalReason.OwnerRefused,
                skip
                    ? "The communication's owner, or its owning business unit (needed to rule out the Secure Record unit), cannot be read, so nobody can own a Decision Record about it; nothing was written."
                    : "The ownership resolver refused an owner for the Decision Record; nothing was written.",
                owner.RefusalCode ?? RecordOwnerRefusal.NoOwnerSource);
        }

        // A secure answer with no team is malformed: falling through would write an ordinary-owned child of a secure root.
        if (owner.IsSecureOwner && !owner.IsOwned)
        {
            throw new DecisionRecordRefusedException(
                DecisionRecordRefusalReason.OwnerRefused,
                "The ownership resolver marked the record secure but named no owner team; nothing was written.",
                RecordOwnerRefusal.NoOwnerSource);
        }

        if (requireTeam && !owner.IsOwned && principal is null)
        {
            throw new DecisionRecordRefusedException(
                DecisionRecordRefusalReason.OwnerRefused,
                "The ownership resolver named no owner team for the Decision Record; nothing was written.",
                owner.RefusalCode ?? RecordOwnerRefusal.NoOwnerSource);
        }

        return (owner, principal);
    }

    /// <summary>The alias of the owner's <c>systemuser</c> link in <see cref="ReadCommunicationOwnerAsync"/>.</summary>
    private const string OwnerAlias = "owner";

    /// <summary>
    /// Task 149 / D-144 as amended: the owning principal of the unfiled communication a gate decision is about, as READ from the row (the
    /// shared sysadmin reader, which sees any owner; the writer identity cannot be assumed to). Only a user owner is accepted: a
    /// communication that is not team-owned kept a user (or application) owner, which Dataverse reports as a <c>systemuser</c>. Anything
    /// else (no row, no owner, a team, an empty id) is "missing or unreadable": the by-design skip, never a fall-through to any team.
    /// </summary>
    /// <exception cref="DecisionRecordRefusedException"><see cref="DecisionRecordRefusalReason.GateSkippedNoUnitTeam"/> when there is no
    /// readable user owner; <see cref="DecisionRecordRefusalReason.GateSkippedOwnerDisabled"/> when that user is disabled;
    /// <see cref="DecisionRecordRefusalReason.OwnerResolutionFailed"/> when the read faulted.</exception>
    private async Task<EntityReference> ReadCommunicationOwnerAsync(RecordOwnershipContext context, CancellationToken ct)
    {
        var communicationId = context.Parents.First(p => p.EntityLogicalName == GateSubjectEntity).RecordId;
        EntityReference? owner;
        bool disabled;
        try
        {
            var query = new QueryExpression(GateSubjectEntity)
            {
                ColumnSet = new ColumnSet("ownerid"),
                TopCount = 1,
                NoLock = true,
            };
            query.Criteria.AddCondition($"{GateSubjectEntity}id", ConditionOperator.Equal, communicationId);
            // The owner's isdisabled comes back with the SAME read (a left outer link to systemuser: a team owner still returns the row, with
            // no alias value), so a disabled owner costs no second request.
            var ownerLink = query.AddLink("systemuser", "ownerid", "systemuserid", JoinOperator.LeftOuter);
            ownerLink.EntityAlias = OwnerAlias;
            ownerLink.Columns = new ColumnSet("isdisabled");
            var row = (await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false))?.Entities?.FirstOrDefault();
            owner = row?.GetAttributeValue<EntityReference>("ownerid");
            // Issue #1576 (fail closed): only an explicit isdisabled = false is an active owner. A user owner whose linked row carries
            // no value is not proof of an active user, so it is the disabled skip, never an assignment. (A team owner also has no value;
            // `disabled` is consulted only for a systemuser owner below.)
            disabled = row?.GetAttributeValue<AliasedValue>($"{OwnerAlias}.isdisabled")?.Value is not false;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            throw new DecisionRecordRefusedException(
                DecisionRecordRefusalReason.OwnerResolutionFailed,
                "The communication's owner could not be read, so the Decision Record owner is unknown; nothing was written.",
                innerException: ex);
        }

        if (owner is { Id: var id, LogicalName: "systemuser" } && id != Guid.Empty)
        {
            if (disabled)
            {
                // Uac-r2 K2: Dataverse refuses to assign a record to a disabled user, and a retry meets the same condition. Skip by design;
                // never fall through to a team.
                throw new DecisionRecordRefusedException(
                    DecisionRecordRefusalReason.GateSkippedOwnerDisabled,
                    "The communication's owning user is disabled, so nobody can own a Decision Record about it; nothing was written.");
            }

            return owner;
        }

        throw new DecisionRecordRefusedException(
            DecisionRecordRefusalReason.GateSkippedNoUnitTeam,
            "The communication has no readable user owner, so nobody can own a Decision Record about it; nothing was written.",
            RecordOwnerRefusal.ParentUnresolved);
    }

    /// <summary>One question to the ownership resolver; a fault in it is not an answer, so it becomes the writer's one exception type.</summary>
    private async Task<RecordOwnerResolution> AskOwnerAsync(RecordOwnershipContext context, CancellationToken ct)
    {
        try
        {
            return await _ownership.ResolveOwnerAsync(context, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // A Dataverse fault in the resolver is not an answer (it propagates there); here it becomes the writer's one
            // exception type. Nothing was written.
            throw new DecisionRecordRefusedException(
                DecisionRecordRefusalReason.OwnerResolutionFailed,
                "The ownership resolver failed, so the Decision Record owner is unknown; nothing was written.",
                innerException: ex);
        }
    }

    /// <summary>
    /// Task 043: every refusal <see cref="WriteAsync(DecisionRecordRequest, CancellationToken)"/> can give WITHOUT I/O (validation, record
    /// class, column sizes, the subject the record is filed under), for a review projected before its first write. The commit route calls
    /// it before any action runs, because by the time <see cref="WriteAsync(DecisionRecordRequest, CancellationToken)"/> refuses, the
    /// review's emails have gone. Writes and reads nothing; logs nothing.
    /// </summary>
    /// <exception cref="DecisionRecordRefusedException">The review as projected would be refused.</exception>
    public void Preflight(DecisionRecordRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var plan = Validate(request);
        _ = Content(request, plan);
        _ = SubjectOf(request);
    }

    /// <summary>
    /// After a Secure-team create, reads <c>owningteam</c> back. A mismatch cannot be corrected by the writer (the row is append-only except the live stamp columns) and a
    /// failure here must not make the route retry into a duplicate, so it is logged at Error and metered, and the record id is
    /// still returned: uac-r2's secure-child reconcile re-owns the row (the table is registered in its lineage).
    /// </summary>
    private async Task VerifySecureOwnerAsync(Guid recordId, Guid expectedTeam, CancellationToken ct)
    {
        try
        {
            var row = await _writerClient.RetrieveAsync(Table, recordId, new[] { "owningteam" }, ct).ConfigureAwait(false);
            var actual = row.GetAttributeValue<EntityReference>("owningteam")?.Id;
            if (actual == expectedTeam)
            {
                return;
            }

            _logger.LogError(DecisionRecordEvents.SecureOwnerMismatch,
                "Decision Record {RecordId} was created but owningteam is {ActualTeam}, not the Secure Record Owners team {ExpectedTeam}.",
                recordId, actual, expectedTeam);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogError(DecisionRecordEvents.SecureOwnerMismatch, ex,
                "Decision Record {RecordId} was created but its owner could not be read back to verify.", recordId);
        }

        OntologyWriterTelemetry.RecordFailure(DecisionRecordRefusalReason.SecureOwnerMismatch);
    }

    /// <summary>
    /// True for a Dataverse privilege-denied fault (0x80040220 / 0x80040299), by typed fault code first, message fallback second.
    /// Same classification as <c>SignalWriter</c>'s private helper; copied rather than made shared because lane 037 is editing
    /// that file (consolidate afterwards).
    /// </summary>
    private static bool IsDataverseAccessDenied(Exception ex)
    {
        for (Exception? e = ex; e is not null; e = e.InnerException)
        {
            if (e is System.ServiceModel.FaultException<OrganizationServiceFault> fault
                && (fault.Detail?.ErrorCode == unchecked((int)0x80040220) || fault.Detail?.ErrorCode == unchecked((int)0x80040299)))
            {
                return true;
            }

            var m = e.Message;
            if (!string.IsNullOrEmpty(m) && (
                m.Contains("0x80040220", StringComparison.OrdinalIgnoreCase) ||
                m.Contains("0x80040299", StringComparison.OrdinalIgnoreCase) ||
                (m.Contains("does not have", StringComparison.OrdinalIgnoreCase) && m.Contains("right", StringComparison.OrdinalIgnoreCase)) ||
                m.Contains("Privilege Check", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Dataverse's DuplicateRecord fault ("Cannot insert duplicate key"), <c>0x80040237</c>: a create whose primary id is taken. The
    /// code <c>TrackingNumberAllocator</c> already matches (measured in dev 2026-10-16) and <c>ProcedureAssignmentService</c> names.</summary>
    private const int DuplicateRecordFault = unchecked((int)0x80040237);

    /// <summary>
    /// Task 084h-5: true for Dataverse's DuplicateRecord fault (<see cref="DuplicateRecordFault"/>), by typed fault code first and the code in
    /// the message second, as <see cref="IsDataverseAccessDenied"/> classifies. The code only, never words: any other fault stays
    /// <see cref="DecisionRecordRefusalReason.CreateFailed"/> or <see cref="DecisionRecordRefusalReason.DataverseAccessDenied"/>.
    /// </summary>
    private static bool IsDuplicateRecord(Exception ex)
    {
        for (Exception? e = ex; e is not null; e = e.InnerException)
        {
            if (e is System.ServiceModel.FaultException<OrganizationServiceFault> fault && fault.Detail?.ErrorCode == DuplicateRecordFault)
            {
                return true;
            }

            if (!string.IsNullOrEmpty(e.Message) && e.Message.Contains("0x80040237", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    // ── Validation and typing ───────────────────────────────────────────────────────────────────────────────────

    /// <param name="Name">Task 042: the record's name when the gate path sets it; null derives it from the class and the taken labels.</param>
    /// <param name="SkippedOutcome">Task 042: the outcome <c>sprk_steps</c> shows for a step that was not taken ("Skipped" for a review;
    /// "Denied" for a gate deny).</param>
    /// <param name="AlreadyDerived">Task 042 (K2): the subject's stamps the gate path already derived to find the core, handed to the filing
    /// step so the derivation is not paid for twice; null derives there.</param>
    /// <param name="IsGate">Task 153: true only for a communications-gate decision (<see cref="ValidateGate"/>), the one record whose owner
    /// question is asked as the content of a communication (<see cref="FiledAndOwnedAsync"/>).</param>
    /// <param name="NoRequester">Task 153 (adversarial pass 1 F3): true only for a condition-cleared closure
    /// (<see cref="ValidateConditionCleared"/>): the nightly job writes it for nobody, so the owner question names no requester and
    /// <c>sprk_createdbyperson</c> stays empty (<see cref="OwnershipContextOf"/>).</param>
    /// <param name="RecordId">Task 084h-5: the primary id a keyed entry point creates its record with (<see cref="RecordIdFor"/>); null for
    /// the review path, whose id Dataverse picks.</param>
    private sealed record Plan(
        RecordedDecisionClass Class,
        int Outcome,
        IReadOnlyList<(DecisionRecordStep Step, DecisionActionDefinition Def)> Steps,
        IReadOnlyList<(DecisionRecordStep Step, DecisionActionDefinition Def)> Taken,
        string? Name = null,
        string SkippedOutcome = "Skipped",
        CoreAncestorResult? AlreadyDerived = null,
        bool IsGate = false,
        bool NoRequester = false,
        Guid? RecordId = null);

    private static Plan Validate(DecisionRecordRequest r)
    {
        static DecisionRecordRefusedException Invalid(string message) =>
            new(DecisionRecordRefusalReason.ReviewInvalid, message);

        // sprk_factsnapshot is MANDATORY (D-2): a review with no facts is refused, not written empty.
        if (r.FactValues is null || r.FactValues.Count == 0)
        {
            throw new DecisionRecordRefusedException(
                DecisionRecordRefusalReason.FactSnapshotMissing,
                "sprk_factsnapshot is mandatory: the review carries no fact values, so no Decision Record was written.");
        }

        if (r.ReviewId == Guid.Empty) throw Invalid("ReviewId is required.");
        if (r.PolicyVersionId == Guid.Empty) throw Invalid("PolicyVersionId is required.");
        if (r.ConfirmedByUserId == Guid.Empty) throw Invalid("ConfirmedByUserId is required.");
        // sprk_proposedaction is required and is the offered labels: a review that offered nothing has nothing to record.
        if (r.Steps is not { Count: > 0 }) throw Invalid("Steps is required (every offered action, taken or skipped).");
        if (r.FollowOns is null) throw Invalid("FollowOns is required (empty when no Next step was created).");
        if (r.ResolvedSignalIds is not { Count: > 0 } || r.ResolvedSignalIds.Any(id => id == Guid.Empty)
            || r.ResolvedSignalIds.Distinct().Count() != r.ResolvedSignalIds.Count)
        {
            throw Invalid("ResolvedSignalIds must name at least one distinct Signal.");
        }

        if (r.GateTier is { Length: > GateTierMaxLength }) throw Invalid("GateTier is too long for sprk_gatetier.");
        if (r.Reason is { Length: > ReasonMaxLength }) throw Invalid("Reason is too long for sprk_reason.");

        if (r.Core is { } core)
        {
            if (core.RecordId == Guid.Empty || core.RecordTypeRefId == Guid.Empty
                || !CoreAncestorResolver.CoreRecordEntities.Contains(core.EntityLogicalName, StringComparer.Ordinal))
            {
                throw new DecisionRecordRefusedException(
                    DecisionRecordRefusalReason.CoreUnsupported,
                    "The core record is not one of the access-control core record types, or is missing its id or type reference.");
            }
        }

        var steps = new List<(DecisionRecordStep, DecisionActionDefinition)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var step in r.Steps)
        {
            if (step is null || !DecisionActionCatalog.TryGet(step.ActionCode, out var def) || def.PlanLane is null)
            {
                throw new DecisionRecordRefusedException(
                    DecisionRecordRefusalReason.RecordClassUnderivable,
                    "An offered action is not a plan action in the catalog, so the record class cannot be derived.");
            }

            if (!seen.Add(def.Code)) throw Invalid($"Action '{def.Code}' is listed twice.");
            if (step.Taken && string.IsNullOrWhiteSpace(step.Outcome)) throw Invalid($"Taken action '{def.Code}' has no outcome.");
            // Section 0.3: a skipped action did nothing, so it may not carry an outcome or written rows.
            if (!step.Taken && (!string.IsNullOrWhiteSpace(step.Outcome) || step.Written is { Count: > 0 }))
                throw Invalid($"Skipped action '{def.Code}' carries an outcome or written rows.");
            steps.Add((step, def));
        }

        var taken = steps.Where(s => s.Item1.Taken).ToList();
        if (DecisionActionCatalog.FirstConflict(taken.Select(t => t.Item2.Code)) is { } clash)
        {
            throw Invalid($"Actions '{clash.First}' and '{clash.Second}' exclude each other and cannot both be taken.");
        }

        foreach (var followOn in r.FollowOns)
        {
            if (followOn is null || followOn.Id == Guid.Empty || string.IsNullOrWhiteSpace(followOn.Entity)
                || !DecisionActionCatalog.TryGet(followOn.ActionCode, out var nextDef) || !nextDef.IsNextStep)
            {
                throw new DecisionRecordRefusedException(
                    DecisionRecordRefusalReason.RecordClassUnderivable,
                    "A follow-on is not a Next-step creator in the catalog, or has no created row, so the record class cannot be derived.");
            }
        }

        var unnamed = r.UnnamedNextSteps ?? [];
        foreach (var code in unnamed)
        {
            if (!DecisionActionCatalog.TryGet(code, out var unnamedDef) || !unnamedDef.IsNextStep)
            {
                throw new DecisionRecordRefusedException(
                    DecisionRecordRefusalReason.RecordClassUnderivable,
                    "An unnamed Next step is not a Next-step creator in the catalog, so the record class cannot be derived.");
            }
        }

        var nextSteps = r.FollowOns.Count + unnamed.Count;
        var nothingTaken = taken.Count == 0 && nextSteps == 0;
        if (r.Denied && !nothingTaken) throw Invalid("A denied review cannot also have taken an action or created a Next step.");
        if (nothingTaken && string.IsNullOrWhiteSpace(r.Reason))
        {
            throw Invalid("A review that took nothing needs a reason.");
        }

        // Section 0.3: the gate tier is "the strictest among taken actions", so nothing taken means there is none to record.
        if (nothingTaken && !string.IsNullOrWhiteSpace(r.GateTier))
        {
            throw Invalid("A review that took nothing cannot carry a gate tier.");
        }

        // The class comes from the catalog (D-17, FR-50): Dismissal when nothing was taken; Judgement when any taken action or any
        // Next step is Judgement (every Next-step creator is); Routine otherwise.
        var recordClass = nothingTaken
            ? RecordedDecisionClass.Dismissal
            : nextSteps > 0 || taken.Any(t => t.Item2.RecordClass == DecisionRecordClass.Judgement)
                ? RecordedDecisionClass.Judgement
                : RecordedDecisionClass.Routine;

        // sprk_decisionoutcome: what the human decided at the gate. NOT sprk_servicerequest.sprk_disposition.
        var outcome = r.Denied ? 100000001 : nothingTaken ? 100000002 : 100000000;

        return new Plan(recordClass, outcome, steps, taken);
    }

    private static string Memo(string column, int maxLength, object value)
    {
        var json = JsonSerializer.Serialize(value, Json);
        if (json.Length > maxLength)
        {
            throw new DecisionRecordRefusedException(
                DecisionRecordRefusalReason.ReviewInvalid,
                $"{column} would be {json.Length} characters; the column holds {maxLength}. Nothing was written.");
        }

        return json;
    }

    // ── Content ──────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The record's content columns (everything but its filing, stamp and owner), as one column → value map: the create is
    /// built from it in <see cref="WriteAsync(DecisionRecordRequest, DecisionRecordOwner?, CancellationToken)"/>, and <see cref="Preflight"/>
    /// builds it only for its refusals. D-34: the context columns (core pair, policy version, fact snapshot) are written here, at
    /// create, and by no later path (the writer has no update; pinned by <c>DecisionRecordContextImmutabilityTests</c>).</summary>
    private Dictionary<string, object> Content(DecisionRecordRequest r, Plan plan)
    {
        var e = new Dictionary<string, object>(StringComparer.Ordinal);

        var proposed = string.Join("; ", plan.Steps.Select(s => s.Def.Label));
        if (proposed.Length > ProposedActionMaxLength) proposed = proposed[..(ProposedActionMaxLength - 3)] + "...";
        e["sprk_proposedaction"] = proposed;

        var takenLabels = string.Join(", ", plan.Taken.Select(t => t.Def.Label));
        var name = plan.Name
            ?? (plan.Class == RecordedDecisionClass.Dismissal
                ? "Dismissal"
                : takenLabels.Length > 0 ? $"{plan.Class}: {takenLabels}" : $"{plan.Class}: next steps");
        e["sprk_name"] = name.Length > NameMaxLength ? name[..(NameMaxLength - 3)] + "..." : name;

        // A review always has both (Validate refuses an empty id); the gate path (task 042) has neither -- no policy version (its rules
        // are sprk_communicationrule rows) and no confirming human (D-129) -- and leaves the columns null (live: both nullable).
        if (r.PolicyVersionId != Guid.Empty)
        {
            e["sprk_policyversion"] = new EntityReference("sprk_policyversion", r.PolicyVersionId);
        }

        e["sprk_recordclass"] = new OptionSetValue((int)plan.Class);
        e["sprk_decisionoutcome"] = new OptionSetValue(plan.Outcome);
        if (r.ConfirmedByUserId != Guid.Empty)
        {
            e["sprk_confirmedby"] = new EntityReference("systemuser", r.ConfirmedByUserId);
        }
        e["sprk_decidedon"] = (r.DecidedOn ?? _timeProvider.GetUtcNow()).UtcDateTime;
        e["sprk_privilegeflagged"] = r.PrivilegeFlagged; // copied forward, never branched on (ADR-015)

        if (!string.IsNullOrWhiteSpace(r.Reason)) e["sprk_reason"] = r.Reason;

        // sprk_action (the nullable lookup) is never set: it stays null on deny and for every catalog action (#6).
        if (plan.Taken.Count > 0)
        {
            var first = plan.Taken[0].Def.Code;
            e["sprk_actioncode"] = first.Length > ActionCodeMaxLength ? first[..ActionCodeMaxLength] : first;
        }

        if (!string.IsNullOrWhiteSpace(r.GateTier)) e["sprk_gatetier"] = r.GateTier;

        e["sprk_factsnapshot"] = Memo("sprk_factsnapshot", FactSnapshotMaxLength, new
        {
            facts = r.FactValues,
            decidedBy = new { role = r.DeciderRole },
            because = r.Because,
        });

        var envelope = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["reviewId"] = r.ReviewId.ToString("D", CultureInfo.InvariantCulture),
            ["resolvedSignalIds"] = r.ResolvedSignalIds.Select(id => id.ToString("D", CultureInfo.InvariantCulture)),
            ["steps"] = plan.Steps.Select(s => new
            {
                code = s.Def.Code,
                label = s.Def.Label,
                taken = s.Step.Taken,
                values = s.Step.Taken ? s.Step.Values : null,
                outcome = s.Step.Taken ? s.Step.Outcome : plan.SkippedOutcome,
                written = (s.Step.Written ?? Array.Empty<DecisionRecordRef>()).Select(w => new { entity = w.Entity, id = w.Id }),
            }),
        };
        if (r.ReviewHash is { Length: > 0 } reviewHash)
        {
            // Task 043 (F1): kept right after the review id, so the stored-record lookup can prove the repeat is the same review.
            var ordered = new Dictionary<string, object?>(StringComparer.Ordinal) { ["reviewId"] = envelope["reviewId"], ["reviewHash"] = reviewHash };
            foreach (var (key, value) in envelope.Where(kv => kv.Key != "reviewId"))
                ordered[key] = value;
            envelope = ordered;
        }

        e["sprk_steps"] = Memo("sprk_steps", JsonMemoMaxLength, envelope);

        // Task 043: a Next step that ran but created no row the record can name (a notification whose communication row was
        // not saved after the send) is still a follow-on: listed with a null entity and id, never dropped.
        e["sprk_followons"] = Memo("sprk_followons", JsonMemoMaxLength,
            r.FollowOns.Select(f => new { actionCode = f.ActionCode, entity = (string?)f.Entity, id = (Guid?)f.Id })
                .Concat((r.UnnamedNextSteps ?? []).Select(code => new { actionCode = code, entity = (string?)null, id = (Guid?)null })));

        // D-129: the individual who decided comes from Assigned To Internal (a contact lookup), never from ownerid. Empty when the
        // caller has no linked internal contact; sprk_confirmedby above stays the caller's systemuser.
        if (r.DeciderContactId is { } deciderContact && deciderContact != Guid.Empty)
        {
            e["sprk_assignedtointernal"] = new EntityReference("contact", deciderContact);
        }

        if (r.Core is { } core)
        {
            // D-34/D-36: copy the Signal's core pair, and set the typed lineage lookup when the core type has one.
            e["sprk_corerecordtype"] = new EntityReference("sprk_recordtype_ref", core.RecordTypeRefId);
            e["sprk_corerecordid"] = core.RecordId.ToString("D", CultureInfo.InvariantCulture).ToLowerInvariant();
            if (LineageColumnByCoreEntity.TryGetValue(core.EntityLogicalName, out var column))
            {
                e[column] = new EntityReference(core.EntityLogicalName, core.RecordId);
            }
        }

        return e;
    }
}
