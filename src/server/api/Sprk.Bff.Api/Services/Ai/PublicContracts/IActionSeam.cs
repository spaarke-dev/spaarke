namespace Sprk.Bff.Api.Services.Ai.PublicContracts;

/// <summary>
/// Public facade (ADR-013) for session-agnostic Layer-A record actions: create an
/// <c>appnotification</c>, create a <c>task</c>, or PATCH a Dataverse record — WITHOUT a
/// chat session or playbook run.
/// </summary>
/// <remarks>
/// <para>
/// Introduced by task 031 (FR-07). The three node executors
/// (<c>CreateNotificationNodeExecutor</c>/<c>CreateTaskNodeExecutor</c>/<c>UpdateRecordNodeExecutor</c>)
/// and this facade share the SAME extracted cores (<c>Services/Ai/Nodes/ActionCore/*</c>), so the
/// records produced here are identical to what the executors produce today — the executors just add
/// template rendering + ConfigJson parsing on top.
/// </para>
/// <para>
/// Per refined ADR-013 (2026-05-20), non-AI/CRUD code (Phase 4 comms-RI, Phase 5 suggestions) MUST
/// consume Layer-A record creation THROUGH this facade — never by injecting the node executors
/// directly, and never by synthesizing a <c>NodeExecutionContext</c> to satisfy an executor signature.
/// </para>
/// <para>
/// Failure contract: each method returns a typed result carrying <c>Success</c> + <c>Error</c> rather
/// than throwing for expected validation failures (missing required field, unmatchable Choice label).
/// This is at least as strict as the executors' failure handling today.
/// </para>
/// </remarks>
public interface IActionSeam
{
    /// <summary>
    /// Creates an <c>appnotification</c> for the given recipient (with the same idempotency
    /// skip-if-unread-duplicate behavior as the CreateNotification node). Returns a failure result
    /// when <see cref="CreateNotificationRequest.RecipientId"/> is absent (the seam has no run-context
    /// recipient fallback), never a throw or a silent no-op.
    /// </summary>
    Task<CreateNotificationResult> CreateNotificationAsync(
        CreateNotificationRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Creates a <c>task</c> record. Preserves the "degraded success" contract — a Dataverse
    /// rejection yields <see cref="Guid.Empty"/> in <see cref="CreateTaskResult.TaskId"/> rather than
    /// propagating the exception.
    /// </summary>
    Task<CreateTaskResult> CreateTaskAsync(
        CreateTaskRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// PATCHes a Dataverse record from typed field mappings and/or legacy flat fields, applying the
    /// same coercion (Choice/Boolean/Number, metadata-driven fail-loud) as the UpdateRecord node.
    /// Returns a failure result (never a throw) for an unmatchable metadata-confirmed Choice value.
    /// </summary>
    /// <remarks>
    /// <b>A person-CONFIRMED proposal only</b> (#2257 fix round 2, K5). A call that sets
    /// <see cref="UpdateRecordRequest.ImpersonateSystemUserId"/> is treated as the apply of a proposal THAT person confirmed
    /// (<c>UpdateRecordPayloadSource.ConfirmedProposal</c>): it runs AS them and SKIPS the configuration deny-lists
    /// (ALL of <c>InheritedAccessPermission.RefuseAppOnlyWrite</c>: the table-name check; every row of an access table
    /// (<c>AccessTables</c>, #2251); a document's Access Permission, D7 links and BFF-owned columns; a secure root's secure
    /// flag, access columns and container (<c>SecureRootColumns</c>, #2251); another table's access columns
    /// (<c>AccessColumns</c>, #2253); every row's owner and creator), leaving the write to their own Dataverse privileges and
    /// field security. It must
    /// therefore NEVER carry a payload built by a model or by configuration that the person did not confirm field by field;
    /// such a write goes through the Update Record node or the output mapping, which ask the deny-lists whoever they run as.
    /// The callers are pinned to <c>CommunicationProposalApplyService</c> and <c>CommunicationCreateTaskApplyService</c>
    /// (ArchTest <c>ActionSeamUpdateRecordCallerGuardTests</c>, which also pins <c>ActionSeam</c> as the only claimer of
    /// <c>ConfirmedProposal</c>). A call without a user (or with <see cref="Guid.Empty"/>) is
    /// asked the deny-lists.
    /// </remarks>
    Task<UpdateRecordResult> UpdateRecordAsync(
        UpdateRecordRequest request,
        CancellationToken cancellationToken = default);
}

// ---------------------------------------------------------------------------
// CreateNotification
// ---------------------------------------------------------------------------

/// <summary>Session-agnostic request to create an appnotification.</summary>
public sealed record CreateNotificationRequest
{
    public required string Title { get; init; }
    public required string Body { get; init; }

    /// <summary>Recipient systemuserid. Nullable so the seam can return a typed failure when absent
    /// (unlike the executor, the seam has no run-context recipient fallback).</summary>
    public Guid? RecipientId { get; init; }

    public string? Category { get; init; }

    /// <summary>Priority option-set value: Normal 200000000 (default) or High 200000001 (<c>AppNotificationOptions.Priority</c>).</summary>
    public int Priority { get; init; } = Sprk.Bff.Api.Services.AppNotificationOptions.Priority.Normal;

    /// <summary>Toast option-set value: Timed 200000000 (default) or Hidden 200000001.</summary>
    public int ToastType { get; init; } = Sprk.Bff.Api.Services.AppNotificationOptions.ToastType.Timed;

    public string? ActionUrl { get; init; }
    public Guid? RegardingId { get; init; }
    public string? RegardingType { get; init; }
    public string? DueDate { get; init; }

    // FR-6 enrichment (optional).
    public string? RegardingName { get; init; }
    public string? SourceEntityType { get; init; }
    public string? SourceId { get; init; }
    public string? SourceModifiedOn { get; init; }
    public string? SourceOwningUser { get; init; }
    public string? ViaMatterId { get; init; }
    public string? ViaMatterName { get; init; }
    public IReadOnlyList<object>? ViaMatterMemberships { get; init; }

    /// <summary>Written to <c>appnotification.sprk_source</c>. Non-playbook callers supply their own
    /// (the CreateNotification node passes "playbook"). Default "system".</summary>
    public string Source { get; init; } = "system";

    /// <summary>Written to <c>appnotification.sprk_playbookrunid</c> (the node passes its RunId). A
    /// correlation id for the originating operation; null → empty.</summary>
    public string? CorrelationId { get; init; }
}

/// <summary>Result of a <see cref="IActionSeam.CreateNotificationAsync"/> call.</summary>
/// <param name="SkipReason">#1548: why a <paramref name="Skipped"/> notification was not written — a duplicate unread
/// notification, or a recipient who cannot read the regarding record. <c>null</c> when nothing was skipped.</param>
/// <remarks>#1548: a recipient whose access to the regarding record could not be checked is a failure, not a skip:
/// <c>Success = false</c> with <see cref="Error"/> = <see cref="RecipientAccessUnverified"/>.</remarks>
public sealed record CreateNotificationResult(
    bool Success,
    Guid? NotificationId,
    bool Skipped,
    string? Error,
    string? SkipReason = null)
{
    /// <summary>The <see cref="Error"/> when the recipient's access to the regarding record could not be checked (#1548).</summary>
    public const string RecipientAccessUnverified = "recipient_access_unverified";
}

// ---------------------------------------------------------------------------
// CreateTask
// ---------------------------------------------------------------------------

/// <summary>Session-agnostic request to create a task.</summary>
public sealed record CreateTaskRequest
{
    public required string Subject { get; init; }
    public string? Description { get; init; }

    /// <summary>Due date (<c>sprk_duedate</c>) — a calendar date (Date Only, task 098): its date part as written is
    /// stored, with no time-zone conversion. Pass midnight of the intended day (callers use <c>DateTimeKind.Utc</c>
    /// midnight of the user's local date).</summary>
    public DateTime? DueDate { get; init; }

    /// <summary>
    /// Final/outer due date (<c>sprk_event.sprk_finalduedate</c>) — the later "must be done by" bound where
    /// <see cref="DueDate"/> is the target. Optional; null leaves the column unset. A calendar date, like
    /// <see cref="DueDate"/>.
    /// </summary>
    /// <remarks>
    /// Added 2026-09-29 (<c>spaarke-ontology-platform-r1</c>). Since D-27 (task 065, folded into 098) this column is
    /// informational: <c>DailyBriefingCollector</c>, the Do lane and Reschedule use <see cref="DueDate"/>
    /// (<c>sprk_duedate</c>) alone, and the briefing's task channels filter by it — a task without it cannot appear
    /// there.
    /// </remarks>
    public DateTime? FinalDueDate { get; init; }

    public Guid? RegardingObjectId { get; init; }
    public string? RegardingObjectType { get; init; }
    public Guid? OwnerId { get; init; }

    /// <summary>
    /// unified-access-control-r2 task 152: the systemuser the task is FOR (the assignee the confirming user chose, else
    /// the confirming user; the recipient a signal is for). Their linked contact becomes <c>sprk_event.sprk_assignedto</c> when no
    /// <see cref="AssignedToContactId"/> is supplied. Null → the regarding parent's responsible internal contact.
    /// </summary>
    public Guid? ActingUserId { get; init; }

    /// <summary>A supplied assignee (contact) for <c>sprk_event.sprk_assignedto</c>. Never overwritten.</summary>
    public Guid? AssignedToContactId { get; init; }

    /// <summary>
    /// unified-access-control-r2 task 146 c1-r1 (owner round 13 item 9): the systemuser who ASKED for the task (the user
    /// confirming a proposal), recorded as the app-created task's creator person (<c>sprk_createdbyperson</c>) so F3's
    /// "or the creator" branch can admit them. Null when nobody asked. Distinct from <see cref="ActingUserId"/>, the
    /// person the task is FOR.
    /// </summary>
    public Guid? RequestedBySystemUserId { get; init; }
}

/// <summary>Result of a <see cref="IActionSeam.CreateTaskAsync"/> call. <see cref="TaskId"/> is
/// <see cref="Guid.Empty"/> on degraded success (Dataverse rejected the create).</summary>
public sealed record CreateTaskResult(
    bool Success,
    Guid TaskId,
    string? Error);

// ---------------------------------------------------------------------------
// UpdateRecord
// ---------------------------------------------------------------------------

/// <summary>Public field-type discriminator for <see cref="ActionFieldMapping"/> (maps 1:1 to the
/// executor's internal FieldMappingType).</summary>
public enum ActionFieldType
{
    String,
    Choice,
    Boolean,
    Number,
    Lookup
}

/// <summary>A single typed field mapping. <see cref="Value"/> is the final resolved value (the seam
/// does no template rendering).</summary>
public sealed record ActionFieldMapping(
    string Field,
    ActionFieldType Type,
    string? Value,
    IReadOnlyDictionary<string, int>? Options = null);

/// <summary>A lookup field with a resolved target id.</summary>
public sealed record ActionLookup(
    string Field,
    string TargetEntity,
    string TargetId);

/// <summary>Session-agnostic request to update a Dataverse record. Provide <see cref="FieldMappings"/>
/// (preferred) and/or <see cref="LegacyFields"/>; mappings win when both are present.</summary>
public sealed record UpdateRecordRequest
{
    public required string EntityLogicalName { get; init; }
    public required Guid RecordId { get; init; }
    public IReadOnlyList<ActionFieldMapping>? FieldMappings { get; init; }
    public IReadOnlyDictionary<string, string?>? LegacyFields { get; init; }
    public IReadOnlyList<ActionLookup>? Lookups { get; init; }

    /// <summary>
    /// OPTIONAL Dataverse <c>systemuserid</c> to run the PATCH AS, via <c>MSCRMCallerID</c> impersonation
    /// (effective privileges = intersection of the BFF app user and this user; honest <c>modifiedby</c>).
    /// Null = app-only, asked the configuration deny-lists. A playbook run's identity (#2257: a person-started run
    /// writes as that person) travels in its run context to the node executors, not through this field; only the two
    /// proposal-apply services set it (<c>ActionSeamUpdateRecordCallerGuardTests</c>). <see cref="Guid.Empty"/> is refused with an <see cref="ArgumentException"/> before the PATCH
    /// is sent (unified-access-control-r2 task 104, fail closed); it is not turned into a failed
    /// <c>UpdateRecordResult</c>. Supplied only by the Job B apply endpoint (task 031) with the confirming user's id, so
    /// the human-approved field update is attributed to and gated by them at the Dataverse layer.
    /// <para>#2257 fix round 2 (K5): setting it declares the payload a proposal THIS person confirmed, so the write skips the
    /// configuration deny-lists (<c>InheritedAccessPermission.RefuseAppOnlyWrite</c>). Never set it for a payload a model or a
    /// configuration built that the person did not confirm (see <see cref="IActionSeam.UpdateRecordAsync"/>).</para>
    /// </summary>
    public Guid? ImpersonateSystemUserId { get; init; }
}

/// <summary>Result of a <see cref="IActionSeam.UpdateRecordAsync"/> call. On a fail-loud coercion
/// failure, <see cref="Success"/> is false and <see cref="Error"/> carries the descriptive message
/// (no PATCH was issued).</summary>
public sealed record UpdateRecordResult(
    bool Success,
    IReadOnlyList<string> FieldsUpdated,
    string? Error);
