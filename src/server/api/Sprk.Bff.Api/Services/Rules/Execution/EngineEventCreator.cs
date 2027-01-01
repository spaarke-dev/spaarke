using System.Text.Json;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Rules.Catalog;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;

namespace Sprk.Bff.Api.Services.Rules.Execution;

/// <summary>Where an engine row stands at the confirmation gate (<c>sprk_confirmationstate</c>, task 300: values from 100000000 in this order).</summary>
internal enum EngineConfirmationState
{
    /// <summary>Awaiting a person: a confirmation, a draft or a review item (FR-28, FR-36).</summary>
    Pending = 100000000,

    /// <summary>A person confirmed the held item and it became its effect (task 409b; the same option value the intake candidate uses for Confirmed).</summary>
    Confirmed = 100000001,

    /// <summary>Applied without a person (the Auto gate), logged by the run.</summary>
    AutoCreated = 100000003,
}

/// <summary>The gate colour of an engine row (<c>sprk_confidenceband</c>, task 300: Green, Yellow, Red from 100000000).</summary>
internal enum EngineConfidenceBand
{
    /// <summary>Applied without a person (Auto).</summary>
    Green = 100000000,

    /// <summary>One person's click applies it (Confirm, Draft).</summary>
    Yellow = 100000001,

    /// <summary>A person does it (Manual).</summary>
    Red = 100000002,
}

/// <summary>
/// One engine create of an <c>sprk_event</c> row: the intent's claim (FR-17), filed under the run's source Action, stamped (FR-14).
/// </summary>
/// <param name="SourceActionId">The run's source Action: the row is filed under it (<c>sprk_regardingevent</c>), so it is that Action's
/// child and is owned and walled as the Action is (uac-r2 absent-record rule 2; condition C4: the one parent a system run may file under,
/// because the run is the evaluation of that Action).</param>
/// <param name="EngineRightId">Task 411c R3 (uac-r2 ruling C): the right the row is about, stamped once as <c>sprk_engineright</c>. Required
/// (<see cref="EngineEventCreator.BodyOf"/> throws on an empty one): the executor passes the job-verified right; recalculation's claim row and
/// held change, and a completion Action, pass the matched or completed Task's own stamp (<see cref="EngineEventColumns.ReadEngineRight"/>).
/// Never <c>sprk_regardingipright</c> or any other lookup. Its construction sites are pinned (ArchTest <c>EngineRightStampGuardTests</c>).</param>
/// <param name="IntentKey">The intent id (task 106): the alternate key <c>sprk_event_intentkey</c>, the atomic claim.</param>
/// <param name="Stamp">The provenance stamps (rule key, version, release, content hash; engine and calendar versions when known).</param>
/// <param name="Confirmation">Where the row stands at the gate.</param>
/// <param name="Band">The gate colour.</param>
internal sealed record EngineEventCreate(
    Guid SourceActionId, Guid EngineRightId, string IntentKey, EngineEventStamp Stamp, EngineConfirmationState Confirmation, EngineConfidenceBand Band)
{
    /// <summary>
    /// The row's ordinary columns (Web API names and JSON values: a name, a type code, a date as <c>yyyy-MM-dd</c>, a choice as its number).
    /// Never a stamp, the origin, a filing lookup, the owner or the assignee (task 404): the creator writes those, once.
    /// </summary>
    public IReadOnlyDictionary<string, object?> Columns { get; init; } = new Dictionary<string, object?>();

    /// <summary>The family member key (identity stamp), when the intent has one.</summary>
    public string? MemberKey { get; init; }

    /// <summary>The block id (identity stamp), when the intent has one.</summary>
    public string? BlockId { get; init; }

    /// <summary>The closure group, when the intent has one.</summary>
    public string? ClosureGroup { get; init; }

    /// <summary>
    /// Task 404 (owner decision 2026-12-10 covers TASKS): whether the row is a Task, so the creator decides its <c>sprk_assignedto</c>. Set
    /// only by the creator's callers (a rule Task of kind <c>PlanEventKind.Task</c> the CreateTask handler applies; a HeldFieldChange Task),
    /// never by an outcome's columns. Default <see langword="false"/>: an Action, a claim or a held item stays unassigned and nothing is read
    /// for it (fail closed).
    /// </summary>
    public bool IsTask { get; init; }

    /// <summary>
    /// Task 421: the role CODE named for each assignee slot (the settings override, else the rule's map; <c>TaskAssigneeRoles.Effective</c>),
    /// or null when nothing maps a slot. Set only by the executor for a rule Task; ignored unless <see cref="IsTask"/>. Codes, never a contact
    /// or a column: the creator reads each role's contact from the record the Task is about (uac-r2 conditions 1 and 2).
    /// </summary>
    public TaskAssigneeCodes? AssigneeRoles { get; init; }

    /// <summary>
    /// Task 405d: the contacts of the Task's slots, already decided and checked by <c>RightNotice</c>, the only class that sets it (ArchTest
    /// <c>RightNoticeGuardTests</c>). They are written as they are and nobody is looked up; an empty map assigns nobody. Null: the creator decides, as for
    /// every other Task. Ignored unless <see cref="IsTask"/>.
    /// </summary>
    public IReadOnlyDictionary<TaskAssigneeSlot, Guid>? Assignees { get; init; }

    /// <summary>
    /// Task 405c: the row is created already closed, as a record nobody has to act on (<see cref="CreateTaskIntent.ClosedOutcome"/>); null: the
    /// row takes the platform's default status, as every other create. Set only by the executor. The creator writes the close with the row, in the
    /// one create, so it is never open; it assigns nobody and names this application as the closer.
    /// </summary>
    public EngineEventClosed? Closed { get; init; }

    /// <summary>
    /// Task 405h (uac-r2, 2026-12-23): whether the row also keeps its source Action's id in its provenance (<c>FieldProvenanceEntry.SourceAction</c>), from the
    /// same value as the link and the seal. Set only for a completion Action and for an Action that records that a Task's date has passed (task 405af), by
    /// <c>CompletionActionEnqueuer</c> (ArchTest <c>EngineRowSealGuardTests</c>).
    /// </summary>
    public bool KeepsSourceActionId { get; init; }
}

/// <summary>
/// Task 405c: how a row that is created closed was closed. The closer is always this application (the creator reads its own systemuser; a caller
/// cannot name one), so no person is ever recorded as having closed it.
/// </summary>
/// <param name="Outcome">The completion outcome recorded (never Completed: that belongs to a Task somebody did, and needs a completed date).</param>
/// <param name="DecidedOn">
/// Task 405ap: the moment of the decision that the row records, in UTC. It is kept with the close, to the second, so that a later decision about the same period can be told from it.
/// </param>
internal sealed record EngineEventClosed(ContentCompletionOutcome Outcome, DateTime DecidedOn)
{
    /// <summary>The moment, in UTC. A moment of another kind is refused: its day would be the one of the host's time zone.</summary>
    public DateTime DecidedOn { get; } = DecidedOn.Kind == DateTimeKind.Utc
        ? DecidedOn
        : throw new ArgumentException("The moment of the decision is given in UTC.", nameof(DecidedOn));

    /// <summary>The date of the close: the UTC calendar day of the decision.</summary>
    public DateOnly ClosedOn => DateOnly.FromDateTime(DecidedOn);
}

/// <summary>
/// The executor's seam to the engine create and its claim (task 402): <see cref="EngineEventCreator"/> in production, an in-memory
/// alternate key in the executor's tests.
/// </summary>
internal interface IEngineEventCreator
{
    /// <summary>Creates the row and takes the intent's claim, or says who holds it.</summary>
    Task<EngineEventCreateResult> CreateAsync(EngineRunRoute route, EngineEventCreate create, string? correlationId, CancellationToken ct);

    /// <summary>
    /// The row holding an intent key, or <see langword="null"/> when no row holds it. Never null for anything else: a read that faults throws,
    /// and a row that cannot be verified is a holder whose <see cref="EngineClaimHolder.Verified"/> is false.
    /// </summary>
    Task<EngineClaimHolder?> FindClaimAsync(string intentKey, CancellationToken ct);

    /// <summary>Deletes a claim row this run created (compensation); false when the row is not this run's claim.</summary>
    Task<bool> ReleaseClaimAsync(EngineRunRoute route, Guid eventId, string intentKey, CancellationToken ct);
}

/// <summary>How an engine create ended.</summary>
internal enum EngineEventCreateOutcome
{
    /// <summary>The row was created: this delivery holds the claim.</summary>
    Created,

    /// <summary>A row already holds the intent key: the claim is someone else's (an earlier delivery, or a concurrent one). Nothing written.</summary>
    ClaimHeld,

    /// <summary>The create was refused by a rule of the one server create (ownership, filing, access). Nothing written; retrying will not help.</summary>
    Refused,

    /// <summary>
    /// A check the one server create asks faulted, or could not be decided (Unavailable, Undecided, Upstream: review F1-2). Nothing written; a
    /// retry may succeed, so the executor treats it as a fault, never as a permanent refusal.
    /// </summary>
    Unavailable,
}

/// <summary>The result: the outcome, the row (created, or the one holding the claim) and the refusal code.</summary>
internal sealed record EngineEventCreateResult(EngineEventCreateOutcome Outcome, Guid? EventId, string? Code = null);

/// <summary>
/// THE engine route for creating <c>sprk_event</c> rows (spaarke-rules-engine-r1 task 402; FR-14, FR-17; ADR-002 one owner per invariant).
/// Every engine create goes through the one server create, <see cref="RecordCreationService"/>, as the system principal with a typed
/// <see cref="EngineRunRoute"/> (uac-r2 C3): that lifts only the refusal of the engine's stamp columns and of the origin Engine (C2); the
/// owner (the ownership resolver over the source Action), the core-ancestor stamp, the filing rules, the Access Permission floor and
/// secure-if-filed-under-secure run as for every create. The create carries <c>sprk_intentkey</c>, so it is also the intent's atomic claim:
/// a second create of the same intent is refused whole by the alternate key and answered <see cref="EngineEventCreateOutcome.ClaimHeld"/>.
/// </summary>
/// <remarks>
/// <para><b>Who calls it (C1).</b> App-only, past the writer-only refusal: only the executor in <c>Services/Rules/Execution</c> may call it,
/// never an endpoint, an AI or MCP tool or a field-mapping path (ArchTest <c>EngineEventWriterCallerGuardTests</c>).</para>
/// <para><b>The person behind a run (C4).</b> The evaluation run has no person (a background job, a <c>PersonLessWriters</c> census entry): it
/// files the row under its own source Action and records that reason in the log. A run started by a person (task 417's bulk entry) must ask
/// that person's right to create under the parent, as that person, before this create: not built here (hand-off to 417).</para>
/// <para><b>Assigned To (task 404; owner decision 2026-12-10: "Tasks should follow the 'Assigned To' that we use for other Event
/// tasks"; uac-r2 conditions in the task 404 notes).</b> Tasks only (<see cref="EngineEventCreate.IsTask"/>, set by the callers, default
/// false): an Action, a claim or a held item stays unassigned and nothing is read for it. For a Task the creator decides
/// <c>sprk_assignedto</c> once, by the one rule every server
/// writer of a Task applies, <see cref="AssignedToDefaults.ApplyAsync"/> (as <c>TaskActionCore</c> calls it), with the row's parent being
/// the source Action it is filed under: no triggering person (the run carries none: the <c>rules.evaluate</c> payload is ids only and its
/// one producer is the engine), so the source Action's <c>sprk_assignedtointernal</c>, then <c>sprk_assignedattorney1</c>, else blank with
/// the <c>todo_unassigned</c> warning (never a retry or a failure; a failed read is blank too). Internal columns only, never a team, an
/// email or a name match. The only read is of the source Action, by its id; nothing an outcome names is read, and an outcome may not name
/// the assignee (<see cref="OutcomeColumns"/>). The decision is made only after the body is built, so a row that could not be filed (no
/// source Action) throws before anything is read, and a row the one server create refuses is not written at all: an engine row with an
/// assignee is always filed. No notification is sent from this path.</para>
/// <para><b>Assigned To, 1 and 2 by role (task 421; owner decision 2026-12-10; uac-r2 conditions in the task 421 notes).</b> A rule Task may
/// carry a slot-to-role map (<see cref="EngineEventCreate.AssigneeRoles"/>: role CODES of the closed set <see cref="TaskAssigneeRoles"/>,
/// the docketing settings' override or the rule's own). The creator reads each role's contact from the record the Task is about, the source
/// Action's FR-26 core record (else the source Action itself), and fills <c>sprk_assignedto</c>, <c>sprk_assignedto1</c> and
/// <c>sprk_assignedto2</c> with ACTIVE contacts only (external contacts included: the owner's decision). An unknown code, an empty column,
/// a failed read or an inactive contact leaves that slot blank with a warning; <c>sprk_assignedto</c> then falls back to the task 404 rule
/// above, unchanged. Nothing an outcome or a payload names is read, and no outcome may name any of the three slots
/// (<see cref="OwnedByTheCreator"/>). See <see cref="DecideAssigneesAsync"/>.</para>
/// <para><b>Created closed (task 405c).</b> A row with <see cref="EngineEventCreate.Closed"/> is a Task that records a decision nobody has to act
/// on. It is written closed in the one create, never open first: the status pair from its one owner (<see cref="EventStateColumns.AddStatus"/>,
/// the status <see cref="EngineEventWriter.ClosureStatusFor"/> gives its outcome), the outcome, and the outcome's provenance naming this
/// application as the closer (source Engine), the shape a close by the engine writes. It is assigned to nobody. When the application's own
/// systemuser cannot be read nothing is written and the run is retried (<see cref="CloserUnknownCode"/>).</para>
/// <para><b>Read and release.</b> <see cref="FindClaimAsync"/> reads the row holding an intent key (resume); <see cref="ReleaseClaimAsync"/>
/// deletes a claim THIS delivery created when its intent then failed, so the retry can claim it again (compensation, task 402). Both app-only.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <see cref="EngineEventWriter"/> (the engine's UPDATE route),
/// <c>IEventsCapability.CreateAsync</c> (a person's create; it fails closed without an HTTP caller, ADR-028), <c>IActionSeam.CreateTaskAsync</c>
/// (a generic create with no stamps and no claim). (2) Extension: the update route reads and conditionally updates an existing row, and the two
/// seams must keep refusing the stamps, so neither can widen; this class only composes the one server create. (3) Cost of doing nothing: the
/// engine cannot create a stamped Task or take an atomic claim (FR-14, FR-17, NFR-06), so a retried job would create duplicates.</para>
/// </remarks>
internal sealed class EngineEventCreator : IEngineEventCreator
{
    /// <summary>The navigation property of <c>sprk_event.sprk_regardingevent</c> (SpaarkeMaster Other/Relationships/sprk_Event.xml).</summary>
    internal const string RegardingEventBind = "sprk_RegardingEvent@odata.bind";

    /// <summary>The filing lookup column itself.</summary>
    internal const string RegardingEventColumn = "sprk_regardingevent";

    /// <summary>
    /// Task 403: the navigation property of the provenance stamp <c>sprk_sourceaction</c> (task 300 script: schema <c>sprk_SourceAction</c>,
    /// self-lookup to <c>sprk_event</c>). Writer-only: set here, once, to the run's source Action on every engine row.
    /// </summary>
    internal const string SourceActionBind = "sprk_SourceAction@odata.bind";

    /// <summary>
    /// Task 411c R3: the navigation property of the identity stamp <c>sprk_engineright</c> (task 411c S1 script: schema
    /// <c>sprk_EngineRight</c>, a lookup to <c>sprk_ipright</c>). Writer-only: set here, once, to <see cref="EngineEventCreate.EngineRightId"/>
    /// on every engine row; the only place in the BFF that writes the column (ArchTest <c>EngineRightStampGuardTests</c>).
    /// </summary>
    internal const string EngineRightBind = "sprk_EngineRight@odata.bind";

    /// <summary>The entity set of <see cref="EngineEventColumns.EngineRightTable"/>.</summary>
    internal const string EngineRightEntitySet = "sprk_iprights";

    /// <summary>
    /// Task 404: the navigation property of <c>sprk_event.sprk_assignedto</c> (a contact lookup). Set here only, to the contact
    /// <see cref="DecideAssigneesAsync"/> names, never from an outcome's columns. Task 421: the three slots and their binds are
    /// <see cref="TaskAssigneeRoles.Slots"/> (this is the first).
    /// </summary>
    internal const string AssignedToBind = "sprk_AssignedTo@odata.bind";

    /// <summary>The engine's confirmation state column (writer-only).</summary>
    internal const string ConfirmationStateColumn = EngineEventColumns.ConfirmationState;

    /// <summary>The engine's gate colour column (writer-only).</summary>
    internal const string ConfidenceBandColumn = EngineEventColumns.ConfidenceBand;

    /// <summary>
    /// Task 411c R3 S2b (uac-r2 ruling 2026-12-15): the navigation property of <c>sprk_event.sprk_eventtype_ref</c> (the same case-sensitive name
    /// the external create binds; <see cref="EngineEventRegardingLock.TypeLookupColumn"/> is the column). Set here only, at create, from the row's
    /// <c>sprk_eventtypecode</c>; never on an update (the lookup is locked after create, and <c>EngineEventWriter.ConfirmAsync</c> writes the code
    /// text only).
    /// </summary>
    internal const string EventTypeBind = "sprk_EventType_Ref@odata.bind";

    /// <summary>The code has no <c>sprk_eventtype_ref</c> row (a <c>SYS.*</c> code by design, or a catalog the sync has not applied): the row is created without the bind.</summary>
    internal const string EventTypeNotFoundCode = "rules.event_type.not_found";

    /// <summary>More than one row holds the code (the table's alternate key is missing): none is bound, so a Task is never bound to the wrong kind.</summary>
    internal const string EventTypeAmbiguousCode = "rules.event_type.ambiguous";

    /// <summary>The type row could not be read (a fault): nothing was written and the create is retryable (the lookup cannot be bound after create).</summary>
    internal const string EventTypeReadFailedCode = "rules.event_type.read_failed";

    /// <summary>
    /// The row has a type row, but of the other kind than the create is (a Task create bound to an Action-kind row, or the reverse): it is created
    /// without the bind, so a row is never counted or shown under the wrong kind (uac-r2 pass 2 K-b). Ids and a code only in the log.
    /// </summary>
    internal const string EventTypeKindMismatchCode = "rules.event_type.kind_mismatch";

    /// <summary>
    /// The engine's own type codes (<c>SYS.HELD_FIELD_CHANGE</c>, <c>SYS.DOCKET_CANDIDATE</c>, <c>SYS.RIGHT_NOTICE</c>): catalog Task types, the first two from release 2027.Q1-draft2, with no
    /// row before it. Not a rule's Task: <c>ReportByVersionService</c> does not count them.
    /// </summary>
    internal const string SystemTypeCodePrefix = "SYS.";

    /// <summary>Task 405c: the application's own systemuser could not be read, so a row that is created closed has no closer: nothing written, retryable.</summary>
    internal const string CloserUnknownCode = "rules.create.closer_unknown";

    /// <summary>
    /// Task 405h: a stamp starts or ends with a space, or has no UTF-8 form, so it may not be stored exactly as sent and cannot be sealed. Nothing written;
    /// a retry sends the same stamp, so it is a refusal.
    /// </summary>
    internal const string StampNotSealableCode = "rules.create.stamp_not_sealable";

    private readonly RecordCreationService _records;
    private readonly IGenericEntityService _dataverse;
    private readonly ILogger<EngineEventCreator> _logger;

    // The type rows already read by this instance (scoped: one job delivery), by code without case: one read per distinct code, found or not.
    // A fault is never kept, so the next create asks again.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, EventTypeResolution> _typeRows = new(StringComparer.OrdinalIgnoreCase);

    public EngineEventCreator(RecordCreationService records, IGenericEntityService dataverse, ILogger<EngineEventCreator> logger)
    {
        _records = records ?? throw new ArgumentNullException(nameof(records));
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// The create body: the row's ordinary columns, then the stamps, the origin Engine, the intent key, the gate state and the filing under
    /// the source Action. Throws when the route or stamp is not writable (FR-14: never a bare engine row) or when the ordinary columns name
    /// anything the creator owns. <paramref name="closer"/> is this application's systemuser, required when the row is created closed
    /// (<see cref="EngineEventCreate.Closed"/>, task 405c) and unused otherwise.
    /// </summary>
    internal static Dictionary<string, object?> BodyOf(EngineRunRoute route, EngineEventCreate create, Guid closer = default)
    {
        ArgumentNullException.ThrowIfNull(route);
        ArgumentNullException.ThrowIfNull(create);
        if (create.SourceActionId == Guid.Empty)
            throw new ArgumentException("An engine row is filed under its run's source Action: the id is required.", nameof(create));

        // Task 411c R3 (uac-r2 ruling C): never a bare engine row, so every create path (the 415/417 bulk path included) stamps its right.
        if (create.EngineRightId == Guid.Empty)
            throw new ArgumentException("An engine row names the right it is about (sprk_engineright): the id is required.", nameof(create));
        if (string.IsNullOrWhiteSpace(create.IntentKey) || create.IntentKey.Length > IntentKeyMaxLength)
            throw new ArgumentException($"The intent key is required, at most {IntentKeyMaxLength} characters.", nameof(create));
        if (!Enum.IsDefined(create.Confirmation) || !Enum.IsDefined(create.Band))
            throw new ArgumentOutOfRangeException(nameof(create), "The confirmation state and band must be defined values.");

        var body = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (key, value) in create.Columns)
        {
            if (OwnedByTheCreator(key) is { } owned)
                throw new ArgumentException($"'{key}' is written by the engine creator ({owned}), never by an outcome's columns.", nameof(create));
            if (!OutcomeColumns.Contains(key))
                throw new ArgumentException($"'{key}' is not an outcome column (EngineEventCreator.OutcomeColumns): a filing, the Access Permission, the number and the status are the creator's or no one's.", nameof(create));
            body[key] = value;
        }

        // CreateStampColumns throws on an unknown route or an incomplete stamp, so an engine row is never written bare.
        foreach (var (column, value) in EngineEventWriter.CreateStampColumns(route, create.Stamp))
            body[column] = value is OptionSetValue choice ? choice.Value : value;

        // Task 404: the allow-listed dates the create sets are recorded as the engine's (the writer builds the column), so a later engine
        // write may change its own value and a person's edit after it reads as manual.
        foreach (var (column, value) in EngineEventWriter.CreateProvenanceColumns(route, create.Columns))
            body[column] = value;

        if (create.Closed is { } closed)
            AddClosed(body, route, create, closed, closer);

        body[EngineEventColumns.IntentKey] = create.IntentKey;
        if (!string.IsNullOrWhiteSpace(create.MemberKey))
            body[EngineEventColumns.MemberKey] = create.MemberKey;
        if (!string.IsNullOrWhiteSpace(create.BlockId))
            body[EngineEventColumns.BlockId] = create.BlockId;
        if (!string.IsNullOrWhiteSpace(create.ClosureGroup))
            body[EngineEventColumns.ClosureGroup] = create.ClosureGroup;
        body[ConfirmationStateColumn] = (int)create.Confirmation;
        body[ConfidenceBandColumn] = (int)create.Band;
        body[RegardingEventBind] = $"/sprk_events({create.SourceActionId:D})";

        // Task 403 (402 hand-off): the provenance stamp names the Action whose evaluation made the row, so undo and the docket can find
        // what an Action (a completion Action included) created.
        body[SourceActionBind] = $"/sprk_events({create.SourceActionId:D})";
        if (create.KeepsSourceActionId)
        {
            var source = create.SourceActionId.ToString("D");
            body[EngineEventColumns.FieldProvenance] = FieldProvenance.With(
                body.TryGetValue(EngineEventColumns.FieldProvenance, out var provenance) ? provenance as string : null,
                [(EngineEventColumns.SourceAction, FieldProvenanceEntry.For(FieldValueSource.Engine, source, route.RunId) with { SourceAction = source })]);
        }

        // Task 411c R3: the right, set once here and never by an update (an identity stamp). Not a filing: the row stays filed under its source
        // Action, and the one server create never treats this lookup as a parent (it is in no filing registry, ownership parent map or family edge;
        // it is a CITATION lookup in the ownership resolver, OwnershipParents.IsCitation, which leaves it out of the row's parents).
        body[EngineRightBind] = $"/{EngineRightEntitySet}({create.EngineRightId:D})";
        return body;
    }

    /// <summary>
    /// Task 405c: the close a row is created with (see the class remarks), in the same shape as the engine's own close of a stored row
    /// (<c>EngineEventWriter.CloseFields</c>). Throws for a row that is not a Task applied without a person, for a Completed outcome (it needs a
    /// completed date nobody gave) and for a missing closer.
    /// </summary>
    private static void AddClosed(Dictionary<string, object?> body, EngineRunRoute route, EngineEventCreate create, EngineEventClosed closed, Guid closer)
    {
        if (!create.IsTask || create.Confirmation != EngineConfirmationState.AutoCreated)
            throw new ArgumentException("Only a Task applied without a person is created closed.", nameof(create));
        if (closer == Guid.Empty)
            throw new ArgumentException("A row created closed names its closer: this application's systemuser is required.", nameof(closer));

        var outcome = CompletionOutcomeChoice.Of(closed.Outcome);
        var status = EngineEventWriter.ClosureStatusFor(outcome);
        if (status == EventStatusCode.Completed)
            throw new ArgumentException("A row is never created Completed: that outcome belongs to a Task somebody did.", nameof(create));

        EventStateColumns.AddStatus(body, status);
        body[EngineEventColumns.CompletionOutcome] = outcome;
        body[EngineEventColumns.FieldProvenance] = FieldProvenance.With(
            body.TryGetValue(EngineEventColumns.FieldProvenance, out var stored) ? stored as string : null,
            [(EngineEventColumns.CompletionOutcome,
              FieldProvenanceEntry.For(FieldValueSource.Engine, outcome, route.RunId) with
              {
                  ClosedBy = closer.ToString("D"),
                  ClosedOn = closed.ClosedOn.ToString(EngineEventWriter.ClosedOnFormat, System.Globalization.CultureInfo.InvariantCulture),
                  DecidedOn = FieldProvenance.MomentText(closed.DecidedOn),
              })]);
    }

    /// <summary>The engine create (see the class summary): the row and its claim, or why there is none.</summary>
    public async Task<EngineEventCreateResult> CreateAsync(EngineRunRoute route, EngineEventCreate create, string? correlationId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(create);

        // Task 405c: a row created closed names this application as its closer. Unknown: nothing is written and the run is retried.
        var closer = Guid.Empty;
        if (create.Closed is not null)
        {
            closer = await _dataverse.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
            if (closer == Guid.Empty)
            {
                _logger.LogWarning("[RULES-EXEC] Engine create for run {RunId} not written: the application's systemuser could not be read ({Code}).",
                    route?.RunId, CloserUnknownCode);
                return new EngineEventCreateResult(EngineEventCreateOutcome.Unavailable, null, CloserUnknownCode);
            }
        }

        // The body first: it throws for a row that would be bare, unfiled or name what the creator owns, before any record is read.
        var body = BodyOf(route!, create, closer);
        List<DataverseWriteItemMapper.MappedLookup> lookups =
        [
            new DataverseWriteItemMapper.MappedLookup(RegardingEventColumn, EngineEventColumns.Table, "sprk_events", create.SourceActionId),
            new DataverseWriteItemMapper.MappedLookup(EngineEventColumns.EngineRight, EngineEventColumns.EngineRightTable, EngineRightEntitySet, create.EngineRightId),
        ];

        // Task 411c R3 S2b (uac-r2 ruling 2026-12-15): the type lookup, bound at create when the type code has a row. Without one the row is created
        // unbound (never a block on docketing); a fault reading the row is retryable, since the lookup is locked after create.
        if (create.Columns.TryGetValue(EngineEventRegardingLock.TypeCodeColumn, out var typeCodeValue) && typeCodeValue is string typeCode
            && !string.IsNullOrWhiteSpace(typeCode))
        {
            var type = await EventTypeOfAsync(typeCode, ct).ConfigureAwait(false);
            if (type.Id is not null && type.Kind != ExpectedKindOf(create))
            {
                // K-b (uac-r2 pass 2): a Task is never bound to an Action-kind row, nor an Action to a Task-kind row. The row stays unbound.
                type = new EventTypeResolution(null, EventTypeKindMismatchCode);
            }

            if (type.Id is { } typeId)
            {
                body[EventTypeBind] = $"/{EventTypeRef.EntitySet}({typeId:D})";
                lookups.Add(new DataverseWriteItemMapper.MappedLookup(EngineEventRegardingLock.TypeLookupColumn, EventTypeColumns.Table, EventTypeRef.EntitySet, typeId));
            }
            else if (type.Code == EventTypeReadFailedCode)
            {
                _logger.LogWarning("[RULES-EXEC] Engine create for run {RunId} not written: the type row could not be read ({Code}); source Action {ActionId}.",
                    route.RunId, type.Code, create.SourceActionId);
                return new EngineEventCreateResult(EngineEventCreateOutcome.Unavailable, null, type.Code);
            }
            else
            {
                // Ids and a code only (ADR-015). The engine's own SYS.* codes have no row by design: information, not a warning.
                _logger.Log(typeCode.StartsWith(SystemTypeCodePrefix, StringComparison.Ordinal) ? LogLevel.Information : LogLevel.Warning,
                    "[RULES-EXEC] Engine create for run {RunId} without sprk_eventtype_ref ({Code}); source Action {ActionId}.",
                    route.RunId, type.Code, create.SourceActionId);
            }
        }

        // Task 404 (owner 2026-12-10, uac-r2 conditions): a Task's assignee, decided once from the source Action the row is filed under.
        // Task 421: a Task with a role map also fills its slots from the record it is about (DecideAssigneesAsync). Any other engine row
        // (an Action, a claim, a held item) stays unassigned, with no read; so does a Task created closed (task 405c: nobody has to act on it).
        var assignees = create.IsTask && create.Closed is null
            ? create.Assignees ?? await DecideAssigneesAsync(_dataverse, create.SourceActionId, create.AssigneeRoles, _logger, ct).ConfigureAwait(false)
            : NoAssignees;
        foreach (var (slot, column, bind) in TaskAssigneeRoles.Slots)
        {
            if (assignees.TryGetValue(slot, out var contact))
            {
                body[bind] = $"/contacts({contact:D})";
                lookups.Add(new DataverseWriteItemMapper.MappedLookup(column, "contact", "contacts", contact));
            }
        }

        // Task 405h: the seal is the last column of the finished body, over the id chosen here, so the row and its seal are one create.
        var id = FreshRecordId.Create();
        if (EngineRowSeal.ForCreate(id.Value, body) is not { } seal)
        {
            _logger.LogError("[RULES-EXEC] Engine create for run {RunId} refused: a stamp cannot be sealed ({Code}); source Action {ActionId}.",
                route.RunId, StampNotSealableCode, create.SourceActionId);
            return new EngineEventCreateResult(EngineEventCreateOutcome.Refused, null, StampNotSealableCode);
        }

        body[EngineEventColumns.EngineSeal] = seal;

        var request = new RecordCreationRequest(
            EngineEventColumns.Table,
            new RecordCreationPayload.Mapped(new DataverseWriteItemMapper.MappedItem(
                JsonSerializer.Serialize(body), [.. body.Keys.Select(k => SecureRootInheritance.NormalizeColumn(k).Trim())])
            {
                Lookups = [.. lookups],
            }))
        {
            CorrelationId = correlationId,
            EngineRoute = route,
            PreChosenId = id,
            // A system run has no person to invite or record (C4): the reason the parent is in scope is that the run evaluates it.
            Grantor = AssignedAccessGrantor.None,
        };

        _logger.LogInformation(
            "[RULES-EXEC] Engine create for run {RunId} ({Kind}): filed under its source Action {ActionId} (the Action the run evaluates; system run, no person), right {RightId}; assigned: {Assigned}; assignee slots filled: {AssignedSlots}.",
            route.RunId, route.Kind, create.SourceActionId, create.EngineRightId, assignees.ContainsKey(TaskAssigneeSlot.AssignedTo), assignees.Count);
        var outcome = await _records.CreateAsync(request, RecordCreationPrincipal.ForSystem(), ct).ConfigureAwait(false);
        if (outcome.CreatedId is { } created)
            return new EngineEventCreateResult(EngineEventCreateOutcome.Created, created);

        if (outcome.Refusal?.Code == RecordCreationService.EngineClaimHeldCode)
        {
            var holder = await FindClaimAsync(create.IntentKey, ct).ConfigureAwait(false);
            return new EngineEventCreateResult(EngineEventCreateOutcome.ClaimHeld, holder?.EventId);
        }

        _logger.LogWarning("[RULES-EXEC] Engine create refused for run {RunId}: {Kind} {Code}.", route.RunId, outcome.Refusal?.Kind, outcome.Refusal?.Code);
        var transient = outcome.Refusal?.Kind is null or RecordCreationRefusalKind.Unavailable or RecordCreationRefusalKind.Undecided
            or RecordCreationRefusalKind.Upstream;
        return new EngineEventCreateResult(
            transient ? EngineEventCreateOutcome.Unavailable : EngineEventCreateOutcome.Refused, null, outcome.Refusal?.Code);
    }

    /// <summary>The catalog kind a create's type row must have: a Task row for a Task (<see cref="EngineEventCreate.IsTask"/>), an Action row for any other typed row.</summary>
    private static int ExpectedKindOf(EngineEventCreate create) => (int)(create.IsTask ? EventTypeCatalogKind.Task : EventTypeCatalogKind.Action);

    /// <summary>The type row of <paramref name="typeCode"/> as this instance has it: one read per distinct code (<see cref="ResolveEventTypeAsync"/>), found or not; a fault is never kept.</summary>
    private async Task<EventTypeResolution> EventTypeOfAsync(string typeCode, CancellationToken ct)
    {
        if (_typeRows.TryGetValue(typeCode, out var known))
            return known;

        var resolution = await ResolveEventTypeAsync(_dataverse, typeCode, _logger, ct).ConfigureAwait(false);
        if (resolution.Code != EventTypeReadFailedCode)
            _typeRows[typeCode] = resolution;
        return resolution;
    }

    /// <summary>
    /// Task 411c R3 S2b: the <c>sprk_eventtype_ref</c> row of <paramref name="typeCode"/>, app-only, by the table's alternate key
    /// (<c>sprk_eventtypecode</c>: one row per code, compared without case, whatever the kind). Not by the deterministic id
    /// (<c>ReleaseManifestRow.EventTypeIdFor</c>): the catalog sync adopts a hand-maintained row of the same code and keeps its id, and the Task
    /// row has a fixed one, so the id of a code is the row's only when the sync created it. One read. The row's state is not asked: a code the
    /// catalog has since dropped still names the row its earlier Tasks were counted under.
    /// </summary>
    internal static async Task<EventTypeResolution> ResolveEventTypeAsync(IGenericEntityService dataverse, string typeCode, ILogger logger, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dataverse);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentException.ThrowIfNullOrWhiteSpace(typeCode);

        var query = new QueryExpression(EventTypeColumns.Table) { ColumnSet = new ColumnSet(EventTypeColumns.Code, EventTypeColumns.Kind), TopCount = 2 };
        query.Criteria.AddCondition(EventTypeColumns.Code, ConditionOperator.Equal, typeCode);
        EntityCollection? rows;
        try
        {
            rows = await dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning("[RULES-EXEC] The event type row could not be read ({Code}): {ExceptionType}.", EventTypeReadFailedCode, ex.GetType().Name);
            return new EventTypeResolution(null, EventTypeReadFailedCode);
        }

        return (rows?.Entities.Count ?? 0) switch
        {
            0 => new EventTypeResolution(null, EventTypeNotFoundCode),
            1 => new EventTypeResolution(rows!.Entities[0].Id, null, rows.Entities[0].GetAttributeValue<OptionSetValue>(EventTypeColumns.Kind)?.Value),
            _ => new EventTypeResolution(null, EventTypeAmbiguousCode),
        };
    }

    /// <summary>
    /// Task 404: who an engine row is assigned to, by <see cref="AssignedToDefaults.ApplyAsync"/> (the rule every server writer of a Task
    /// applies) with the source Action as the parent and no triggering person (a rules run carries none). Its one read is of the source
    /// Action (<c>sprk_event</c>, by <paramref name="sourceActionId"/>; columns <c>sprk_assignedtointernal</c> and <c>sprk_assignedattorney1</c>),
    /// app-only. <see langword="null"/>: blank, which is valid (<c>todo_unassigned</c> logged, also when the read failed).
    /// </summary>
    internal static async Task<Guid?> DecideAssigneeAsync(IGenericEntityService dataverse, Guid sourceActionId, ILogger logger, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dataverse);
        ArgumentNullException.ThrowIfNull(logger);
        if (sourceActionId == Guid.Empty)
            throw new ArgumentException("An engine row is filed under its run's source Action: the id is required.", nameof(sourceActionId));

        var row = new Entity(EngineEventColumns.Table);
        await AssignedToDefaults.ApplyAsync(dataverse, row, triggeringContactId: null, EngineEventColumns.Table, sourceActionId, logger, ct)
            .ConfigureAwait(false);
        return row.GetAttributeValue<EntityReference>(AssignedToDefaults.AssignedToAttribute) is { } assigned && assigned.Id != Guid.Empty
            ? assigned.Id
            : null;
    }

    private static readonly IReadOnlyDictionary<TaskAssigneeSlot, Guid> NoAssignees = new Dictionary<TaskAssigneeSlot, Guid>();

    /// <summary>A contact's active state (<c>contact.statecode</c>).</summary>
    private const int ContactStateActive = 0;

    /// <summary>
    /// Task 421 (owner decision 2026-12-10; uac-r2 conditions 1 to 4 in <c>notes/task-421-task-assignment.md</c>): the contact for each of a
    /// Task's three slots. With no role map (<paramref name="roles"/> null or naming no slot) it is exactly task 404: <c>sprk_assignedto</c>
    /// by <see cref="DecideAssigneeAsync"/> and nothing else.
    /// <list type="number">
    /// <item><b>Codes to columns.</b> Each slot's role code goes through the closed map (<see cref="TaskAssigneeRoles.TryColumnOf"/>): a code
    /// outside it leaves the slot blank, with a warning carrying the slot and the code.</item>
    /// <item><b>The record the Task is about.</b> One read of the source Action (by its id: its FR-26 core lookups, the mapped columns and
    /// AssignedToDefaults' responsible columns), then, when it names a core record (matter, project or work assignment, in that order; the
    /// first set), one read of that record for the mapped columns. No core record: the source Action's own columns. Never another hop, an
    /// outcome's or a payload's data, or an Organization column. A failed read leaves the mapped slots blank with a warning (no fallback to
    /// another record).</item>
    /// <item><b>Each slot.</b> An empty column, or one that is not a contact reference, leaves the slot blank with a warning. Then one
    /// query keeps only ACTIVE contacts (<c>statecode</c> 0); an inactive or missing contact leaves its slot blank with a warning (so does a
    /// failed query).</item>
    /// <item><b>Assigned To fallback.</b> When <c>sprk_assignedto</c> is still blank, task 404's rule decides it with the same precedence
    /// (<see cref="AssignedToDefaults.ResponsibleContactOf"/> over the source Action row already read: its internal contact, then its first
    /// attorney). Its pick is checked in the same state query, so a contact a slot just refused as inactive is not assigned through the
    /// fallback. Assigned To 1 and 2 have no fallback.</item>
    /// </list>
    /// At most three calls (the source Action, the core record, one state query). Logs carry ids, slots and codes only (ADR-015). App-only.
    /// Cancellation propagates.
    /// </summary>
    /// <param name="assignedToTaken">
    /// Task 421 K3 (409b confirm; uac-r2 ruling 2026-12-13): <c>sprk_assignedto</c> already holds a person on the row, so it is not decided: no
    /// fallback is computed or logged as blank. Only with a role map (the no-map path decides nothing else). The create never sets it.
    /// </param>
    internal static async Task<IReadOnlyDictionary<TaskAssigneeSlot, Guid>> DecideAssigneesAsync(
        IGenericEntityService dataverse, Guid sourceActionId, TaskAssigneeCodes? roles, ILogger logger, CancellationToken ct, bool assignedToTaken = false) =>
        (await DecideAssigneesReportingAsync(dataverse, sourceActionId, roles, logger, ct, assignedToTaken).ConfigureAwait(false)).Assignees;

    /// <summary>Task 421 K3 (uac-r2 pass 1 F2): the source Action or its core record could not be read, so the mapped slots were not filled.</summary>
    internal const string RoleReadFailedCode = "role_read_failed";

    /// <summary>Task 421 K3 (uac-r2 pass 1 F2): the active-contact query failed, so no candidate could be assigned.</summary>
    internal const string ContactStateReadFailedCode = "contact_state_read_failed";

    /// <summary>
    /// <see cref="DecideAssigneesAsync"/>, also saying when a FAULT left slots unfilled (<see cref="RoleReadFailedCode"/>,
    /// <see cref="ContactStateReadFailedCode"/>; null otherwise), so the 409b confirm can carry the code out (uac-r2 pass 1 F2). The decision and the
    /// logs are exactly <see cref="DecideAssigneesAsync"/>'s. The no-map path (task 404) reports nothing: <c>AssignedToDefaults</c> swallows its fault.
    /// </summary>
    internal static async Task<TaskAssigneeDecision> DecideAssigneesReportingAsync(
        IGenericEntityService dataverse, Guid sourceActionId, TaskAssigneeCodes? roles, ILogger logger, CancellationToken ct, bool assignedToTaken = false)
    {
        ArgumentNullException.ThrowIfNull(dataverse);
        ArgumentNullException.ThrowIfNull(logger);
        if (sourceActionId == Guid.Empty)
            throw new ArgumentException("An engine row is filed under its run's source Action: the id is required.", nameof(sourceActionId));

        if (roles is null || TaskAssigneeRoles.Slots.All(s => roles.CodeOf(s.Slot) is null))
        {
            // No map: task 404, unchanged.
            return new TaskAssigneeDecision(await DecideAssigneeAsync(dataverse, sourceActionId, logger, ct).ConfigureAwait(false) is { } assignee
                ? new Dictionary<TaskAssigneeSlot, Guid> { [TaskAssigneeSlot.AssignedTo] = assignee }
                : NoAssignees, null);
        }

        var wanted = new List<(TaskAssigneeSlot Slot, string Code, string Column)>();
        foreach (var (slot, _, _) in TaskAssigneeRoles.Slots)
        {
            var code = roles.CodeOf(slot);
            if (code is null)
                continue;
            if (TaskAssigneeRoles.TryColumnOf(code, out var column))
                wanted.Add((slot, code, column));
            else
                logger.LogWarning("task_assignee_blank: sourceAction={ActionId} slot={Slot} role={Role} reason=unknown_role", sourceActionId, slot, Truncate(code));
        }

        var (action, record, _) = await ReadRoleRecordAsync(dataverse, sourceActionId, [.. wanted.Select(w => w.Column).Distinct(StringComparer.Ordinal)], logger, ct)
            .ConfigureAwait(false);
        var candidates = new List<(TaskAssigneeSlot Slot, string Code, Guid Contact)>();
        foreach (var (slot, code, column) in wanted)
        {
            if (record is null)
                logger.LogWarning("task_assignee_blank: sourceAction={ActionId} slot={Slot} role={Role} reason=role_read_failed", sourceActionId, slot, code);
            else if (record.Contains(column) && record[column] is EntityReference { Id: var id } reference && id != Guid.Empty
                     && string.Equals(reference.LogicalName, "contact", StringComparison.OrdinalIgnoreCase))
                candidates.Add((slot, code, id));
            else
                logger.LogWarning("task_assignee_blank: sourceAction={ActionId} slot={Slot} role={Role} record={Entity} reason=role_empty", sourceActionId, slot, code, record.LogicalName);
        }

        // Task 404's precedence over the source Action row already read (null when that read failed): checked in the same state query.
        var fallback = action is null || assignedToTaken ? null : AssignedToDefaults.ResponsibleContactOf(action);
        var (active, stateReadFailed) = await ActiveContactsAsync(dataverse, [.. candidates.Select(c => c.Contact), .. fallback is { } f ? new[] { f } : []], logger, ct)
            .ConfigureAwait(false);
        var picked = new Dictionary<TaskAssigneeSlot, Guid>();
        foreach (var (slot, code, contact) in candidates)
        {
            if (active.Contains(contact))
                picked[slot] = contact;
            else
                logger.LogWarning("task_assignee_blank: sourceAction={ActionId} slot={Slot} role={Role} contact={ContactId} reason=contact_inactive_or_missing", sourceActionId, slot, code, contact);
        }

        if (!assignedToTaken && !picked.ContainsKey(TaskAssigneeSlot.AssignedTo))
        {
            if (fallback is { } contact && active.Contains(contact))
                picked[TaskAssigneeSlot.AssignedTo] = contact;
            else if (fallback is { } refused)
                logger.LogWarning("task_assignee_blank: sourceAction={ActionId} slot={Slot} contact={ContactId} reason=fallback_contact_inactive_or_missing", sourceActionId, TaskAssigneeSlot.AssignedTo, refused);
            else
                logger.LogWarning("task_assignee_blank: sourceAction={ActionId} slot={Slot} reason={Reason}", sourceActionId, TaskAssigneeSlot.AssignedTo,
                    action is null ? "fallback_read_failed" : "no_person_to_name");
        }

        var notFilled = action is null || (record is null && wanted.Count > 0) ? RoleReadFailedCode
            : stateReadFailed ? ContactStateReadFailedCode
            : null;
        return new TaskAssigneeDecision(picked, notFilled);
    }

    /// <summary>
    /// Task 421: the source Action (read once, by its id: its FR-26 core lookups, <paramref name="columns"/> and AssignedToDefaults'
    /// responsible columns, the fallback's input) and the record a Task is about, for <paramref name="columns"/> (role columns only): the
    /// source Action's core record when it names one, else the source Action itself. A null is a failed read (logged; never another record
    /// instead). With no role column, nothing but the responsible columns is read. Task 407a: also returns which record was read for the role
    /// columns (table and id; null when none was), so the Notify outcome reads its recipient role from the same record and names that record.
    /// </summary>
    internal static async Task<(Entity? Action, Entity? Record, (string Table, Guid Id)? RecordRef)> ReadRoleRecordAsync(
        IGenericEntityService dataverse, Guid sourceActionId, string[] columns, ILogger logger, CancellationToken ct)
    {
        Entity action;
        try
        {
            string[] actionColumns = columns.Length == 0
                ? [.. AssignedToDefaults.ResponsibleContactColumns]
                : [.. AssignedToDefaults.ResponsibleContactColumns.Concat(TaskAssigneeRoles.CoreLookups.Select(l => l.Attribute)).Concat(columns)
                    .Distinct(StringComparer.Ordinal)];
            action = await dataverse.RetrieveAsync(EngineEventColumns.Table, sourceActionId, actionColumns, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning("task_assignee_read_failed: sourceAction={ActionId} record={Entity}({RecordId}) error={Error}", sourceActionId, EngineEventColumns.Table, sourceActionId, ex.GetType().Name);
            return (null, null, null);
        }

        if (columns.Length == 0)
            return (action, null, null);

        foreach (var (attribute, coreEntity) in TaskAssigneeRoles.CoreLookups)
        {
            if (action.Contains(attribute) && action[attribute] is EntityReference core && core.Id != Guid.Empty)
            {
                try
                {
                    return (action, await dataverse.RetrieveAsync(coreEntity, core.Id, columns, ct).ConfigureAwait(false), (coreEntity, core.Id));
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    logger.LogWarning("task_assignee_read_failed: sourceAction={ActionId} record={Entity}({RecordId}) error={Error}", sourceActionId, coreEntity, core.Id, ex.GetType().Name);
                    return (action, null, null);
                }
            }
        }

        return (action, action, (EngineEventColumns.Table, sourceActionId));
    }

    /// <summary>
    /// Task 421: which of <paramref name="contacts"/> may be assigned (one query): ACTIVE contacts (<c>statecode</c> 0) whose external access
    /// was not removed (<see cref="ContactBindingDecision.ExternalAccessRemovedOnColumn"/> empty; uac-r2 pass 1 F1: a person removed through
    /// <c>ExternalPersonRemovalService</c> stays active and stays in the parent's role column). Empty, and Failed, when the query failed (logged).
    /// </summary>
    private static async Task<(IReadOnlySet<Guid> Active, bool Failed)> ActiveContactsAsync(IGenericEntityService dataverse, IEnumerable<Guid> contacts, ILogger logger, CancellationToken ct)
    {
        var ids = contacts.Distinct().ToArray();
        if (ids.Length == 0)
            return (new HashSet<Guid>(), false);

        var query = new QueryExpression("contact") { ColumnSet = new ColumnSet("contactid") };
        query.Criteria.AddCondition("contactid", ConditionOperator.In, ids.Cast<object>().ToArray());
        query.Criteria.AddCondition("statecode", ConditionOperator.Equal, ContactStateActive);
        query.Criteria.AddCondition(ContactBindingDecision.ExternalAccessRemovedOnColumn, ConditionOperator.Null);
        try
        {
            return ((await dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities.Select(e => e.Id).ToHashSet(), false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning("task_assignee_state_read_failed: contacts={Count} error={Error}", ids.Length, ex.GetType().Name);
            return (new HashSet<Guid>(), true);
        }
    }

    private static string Truncate(string code) => code.Length <= 64 ? code : code[..64];

    /// <summary>The row holding <paramref name="intentKey"/>, with the run that claimed it, or <see langword="null"/>. App-only.</summary>
    public async Task<EngineClaimHolder?> FindClaimAsync(string intentKey, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(intentKey);
        var query = new QueryExpression(EngineEventColumns.Table)
        {
            ColumnSet = new ColumnSet(EngineRowSeal.With(EngineEventColumns.RunId, EngineEventColumns.ConfirmationState,
                Evaluation.RunRecorder.ModifiedByColumn, Evaluation.RunRecorder.ModifiedOnBehalfByColumn)),
            TopCount = 1,
        };
        query.Criteria.AddCondition(EngineEventColumns.IntentKey, ConditionOperator.Equal, intentKey);
        var row = (await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities.FirstOrDefault();
        if (row is null)
            return null;

        var app = await _dataverse.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        EngineRowSeal.VerifyAndLog(row, app, _logger, "claim holder");
        return HolderOf(row, app);
    }

    /// <summary>
    /// Task 405a (uac-r2 pass 1, and its ruling on modifiedby): the holder <paramref name="row"/> is, judged against <paramref name="app"/>.
    /// Verified on the creator and the seal: <see cref="Evaluation.RunRecorder.CreatedByApp"/> and, task 405h, <see cref="EngineRowSeal.Verify"/>
    /// (people legitimately edit engine Tasks, for example a due date, which the seal does not cover). Resumable only when, besides, nobody else has modified it (<see cref="Evaluation.RunRecorder.IntegrityOf"/>
    /// Intact, the run row's own check). Pure; <see cref="FindClaimAsync"/> is its production caller, and since task 405as the same question for many keys.
    /// </summary>
    internal static EngineClaimHolder HolderOf(Entity row, Guid app)
    {
        ArgumentNullException.ThrowIfNull(row);
        var sealedRow = Evaluation.RunRecorder.CreatedByApp(row, app) ? EngineRowSeal.Verify(row, app).Verified : null;
        var verified = sealedRow is not null;
        return new EngineClaimHolder(row.Id, row.GetAttributeValue<string>(EngineEventColumns.RunId),
            row.GetAttributeValue<OptionSetValue>(EngineEventColumns.ConfirmationState)?.Value)
        {
            Verified = verified,
            Resumable = verified && Evaluation.RunRecorder.IntegrityOf(row, app) == Evaluation.RunIntegrity.Intact,
            RightId = sealedRow?.RightId,
        };
    }

    /// <summary>
    /// Deletes a claim row THIS delivery created (compensation: its intent failed after the claim, so the retry must be able to claim it again).
    /// Only a verified row (task 405h) that still holds the given intent key and the given run is deleted; anything else is left and reported false.
    /// </summary>
    public async Task<bool> ReleaseClaimAsync(EngineRunRoute route, Guid eventId, string intentKey, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(route);
        if (!route.IsKnown || eventId == Guid.Empty)
            return false;

        var holder = await FindClaimAsync(intentKey, ct).ConfigureAwait(false);
        if (holder is not { Verified: true } || holder.EventId != eventId || !string.Equals(holder.RunId, route.RunId.ToString("D"), StringComparison.OrdinalIgnoreCase))
            return false;

        await _dataverse.DeleteAsync(EngineEventColumns.Table, eventId, ct).ConfigureAwait(false);
        _logger.LogInformation("[RULES-EXEC] Released the claim row {EventId} of run {RunId} after its intent failed.", eventId, route.RunId);
        return true;
    }

    /// <summary>
    /// Task 403 (uac-r2 review of task 402, F4 and K): the ONLY ordinary columns an outcome's <see cref="EngineEventCreate.Columns"/> may
    /// name, by their plain logical name. An allowlist, not a denylist: a filing (any <c>@odata.bind</c>, the regarding pair
    /// <c>sprk_regardingrecordid</c> / <c>sprk_RegardingRecordType</c>), <c>sprk_accesspermission</c>, the event number, the status triple or a
    /// stamp would each decide something the creator must decide once from the source Action (C4: the owner and the Access Permission come
    /// from that one parent; a named number is never retried). A new outcome column is added here, with its review. Task 404 (issue #3933
    /// fixed by PR #4009): a Task's working due date <c>sprk_duedate</c>, a new row's initial value (no reschedule stamps; the status triple
    /// stays out: a close or cancel is an update through <c>EventStateColumns</c>, and only <see cref="EngineEventCreate.Closed"/> makes a row that
    /// is created closed, task 405c). Never <c>sprk_assignedto</c>, <c>sprk_assignedto1</c> or
    /// <c>sprk_assignedto2</c>: the creator decides them (<see cref="DecideAssigneesAsync"/>; uac-r2 condition 4 of tasks 404 and 421).
    /// </summary>
    internal static readonly IReadOnlySet<string> OutcomeColumns = new HashSet<string>(StringComparer.Ordinal)
    {
        "sprk_eventname", "sprk_eventtypecode", "sprk_description", "sprk_basedate", EngineEventColumns.FinalDueDate, EventStateColumns.DueDate,
    };

    private const int IntentKeyMaxLength = 200;

    /// <summary>What a column key is when the creator owns it, or <see langword="null"/>.</summary>
    private static string? OwnedByTheCreator(string key)
    {
        var column = SecureRootInheritance.NormalizeColumn(key).Trim();
        if (EngineEventColumns.WriterOnly.Contains(column, StringComparer.OrdinalIgnoreCase))
            return "an engine stamp";
        if (string.Equals(column, EngineEventColumns.Source, StringComparison.OrdinalIgnoreCase))
            return "the origin";
        if (string.Equals(column, "ownerid", StringComparison.OrdinalIgnoreCase))
            return "the owner, decided by the ownership resolver";
        if (string.Equals(column, EngineEventRegardingLock.TypeLookupColumn, StringComparison.OrdinalIgnoreCase))
            return "the event type lookup, bound by the creator from the type code";
        if (TaskAssigneeRoles.Slots.Any(s => string.Equals(column, s.Column, StringComparison.OrdinalIgnoreCase)))
            return "the assignee, a slot the creator decides (AssignedToDefaults; the task 421 role map)";
        return Sprk.Bff.Api.Services.Access.SecureChildLineage.Children.TryGetValue(EngineEventColumns.Table, out var lineage)
               && lineage.Lookups.ContainsKey(column)
            ? "a filing lookup: the row is filed under its source Action"
            : null;
    }
}

/// <summary>
/// Task 421 K3: who each slot goes to (<see cref="EngineEventCreator.DecideAssigneesAsync"/>), and the code of a fault that left slots unfilled
/// (<see cref="EngineEventCreator.RoleReadFailedCode"/>, <see cref="EngineEventCreator.ContactStateReadFailedCode"/>), or null.
/// </summary>
internal sealed record TaskAssigneeDecision(IReadOnlyDictionary<TaskAssigneeSlot, Guid> Assignees, string? NotFilled);

/// <summary>
/// The row holding a claim: its id, the run that claimed it and its gate state.
/// </summary>
internal sealed record EngineClaimHolder(Guid EventId, string? RunId, int? ConfirmationState)
{
    /// <summary>
    /// Task 405a (uac-r2 pass 1; ruling on modifiedby) and task 405h: the engine created the holder and its stamps are the engine's
    /// (<see cref="EngineRowSeal.Verify"/>). A person who later edits a column the seal does not cover (an engine Task's due date) does not unverify it. Required, so every
    /// construction states it (fail closed: never a default); <see cref="EngineEventCreator.HolderOf"/> is the one production constructor. Every
    /// consumer refuses (or, the TaskMissed sweep, treats as a squatter) an unverified holder.
    /// </summary>
    public required bool Verified { get; init; }

    /// <summary>
    /// Task 405a (ruling on modifiedby): <see cref="Verified"/>, and nobody but this application has modified it since. A verified holder that
    /// is not resumable is AlreadyApplied: never resumed, its id never reused for a write, its content never read as input. Required (fail
    /// closed).
    /// </summary>
    public required bool Resumable { get; init; }

    /// <summary>
    /// Task 405c (uac-r2 2026-12-22): the right a <see cref="Verified"/> holder is about (its engine right stamp). Null when the holder is not
    /// verified or names none: no right matches it.
    /// </summary>
    public Guid? RightId { get; init; }
}

/// <summary>
/// Task 411c R3 S2b: the type row of a code (<see cref="Id"/>, with its catalog <see cref="Kind"/>), or why there is none (<see cref="Code"/>: not found,
/// ambiguous, read failed, or, from <c>CreateAsync</c>, a kind that is not the create's).
/// </summary>
internal sealed record EventTypeResolution(Guid? Id, string? Code, int? Kind = null);
