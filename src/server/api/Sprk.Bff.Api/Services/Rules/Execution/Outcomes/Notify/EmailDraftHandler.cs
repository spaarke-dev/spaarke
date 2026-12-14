using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Rules.Explanation;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.ExternalAccess;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Services.Notifications;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Telemetry;

namespace Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Notify;

/// <summary>
/// The <see cref="IntentKind.EmailDraft"/> outcome handler (spaarke-rules-engine-r1 task 407b; FR-18; D-DK-08; rulings D1-D5 of 2026-12-13): a
/// notice rule's Email outcome becomes ONE <c>sprk_communication</c> row in Draft status, for the one internal person its role names, filed
/// under the record the role was read from. It is never sent: a person reviews it and sends it from the composer. Nothing here can send.
/// </summary>
/// <remarks>
/// <para><b>Fixed order, per recipient (407a's, uac-r2 D2).</b> Resolve (<see cref="NotifyRecipients.ResolveAsync"/>: the closed 421 role
/// map, <c>assignedToExternal</c> skipped, exactly one enabled systemuser through <see cref="ContactUserRepresentation"/>) → the row at the
/// create-only id (<see cref="CreateOnlyRecordId.ForEngineDraft"/>; D3) → external skip (<see cref="NotificationOwnerRefusal.IsExternalOrUnresolvableAsync"/>) →
/// <see cref="NotificationRecipientAccess.CheckAsync"/> on the ONE record the draft names (asked fresh, only Allowed drafts) → the create
/// through <see cref="RecordCreationService"/> as the system principal, with no requesting person. Every drop is coded (<see cref="Codes"/>),
/// logged with ids only and counted (<see cref="NotificationOwnerTelemetry.RecordRecipientSkipped"/>, producer <see cref="Producer"/>).</para>
/// <para><b>Text (D1, owner).</b> Fixed text only (<see cref="SubjectOf"/>, <see cref="BodyOf"/>): the template CODE, the rule key, the rule's
/// assurance label and a relative link to the one record the access check was asked about. No record column is merged and no template is
/// rendered, so the draft shows nothing the recipient's access check did not cover. Any future merge of record fields needs a new access
/// review: every merged field must be readable by every reader of the draft (it is team-owned, D2).</para>
/// <para><b>External intents (D5, owner 2026-12-13).</b> <see cref="EmailDraftIntent.External"/> changes ONE thing, in one place
/// (<see cref="ExternalMarked"/>): the fixed subject prefix and body line saying the email is intended for an external recipient. The draft
/// still goes to the internal person through the same gates, is created and owned the same way, and carries no external party: no name,
/// address or contact id anywhere, and <c>sprk_to</c> is never written (the person adds the addressee). Nothing is read for the external
/// side.</para>
/// <para><b>Owner (D2, uac-r2 D-11).</b> The ownership resolver inside <see cref="RecordCreationService"/> decides: the filing record's team
/// (or the Secure team). Never a user. <c>sprk_sentby</c> (the draft's "for" person) is the recipient; no requesting person is recorded.</para>
/// <para><b>Dedupe and planted rows (D3, uac-r2 option A).</b> The draft's id is deterministic over the intent key AND the recipient
/// (<see cref="CreateOnlyRecordId.ForEngineDraft"/>), and the one server create sends it CREATE-ONLY (<c>If-None-Match: *</c>): a row that
/// already holds it is refused (<see cref="RecordCreationService.RecordIdTakenCode"/>) and never updated. The row at that id is read app-only
/// (<see cref="ReadExistingAsync"/>) before the rechecks (so a retry of a delivered draft re-judges nothing, 407a pass 1 F1) and again on that
/// refusal: one whose <c>createdby</c> is this application AND whose <c>sprk_sentby</c> is the recipient → already delivered; any other row,
/// or (on the final delivery; before it, retried) a read that faults → the coded, counted drop <see cref="Codes.IdTaken"/>. The row is only compared, never written and never read into
/// the answer or a log.</para>
/// <para><b>Gates.</b> <see cref="CanDraft"/> is true: the executor calls this at a Draft gate in <see cref="OutcomeApplyMode.Draft"/>; a
/// Confirm gate is held and a Manual gate is a review item, without a call (<see cref="PlanExecutor.ModeOf"/>). The plan never carries an
/// Auto email (<c>OutcomePlan.Validate</c>). Either mode makes a draft and nothing else.</para>
/// <para><b>Transient faults (407a ruling 4).</b> A role read that failed, an access check that could not be made and a create that faulted
/// (or was refused as unavailable) throw <see cref="EmailDraftTransientFaultException"/>: the executor fails the run and the job retries it;
/// on the final delivery each ends as its coded, counted drop.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <see cref="RecordCreationService"/> (the one server create; the
/// <c>sprk_communication</c> column contract of <c>EmailDraftToolHandler</c>), 407a's recipient pipeline and the #4177 helpers, all called
/// unchanged. (2) Extension: the per-kind slot of the closed registry (task 402); no draft path exists the engine may call (the tool handler
/// runs as a signed-in user). (3) Cost of doing nothing: an Email outcome stays HeldNoHandler (FR-18).</para>
/// </remarks>
internal sealed class EmailDraftHandler : IOutcomeHandler
{
    /// <summary>The stable codes of an EmailDraft intent that drafted nothing (ADR-015). Each fits <c>sprk_errorcode</c> (50).</summary>
    internal static class Codes
    {
        /// <summary>The run names no source Action, so no role can be read.</summary>
        public const string NoSourceAction = "rules.email.no_source_action";

        /// <summary>The role is not one of task 421's closed role codes.</summary>
        public const string RoleNotInMap = "rules.email.role_not_in_map";

        /// <summary>The role is the external assignee: no communication to external people this release.</summary>
        public const string ExternalRole = "rules.email.external_role";

        /// <summary>The role's contact does not resolve to exactly one enabled systemuser (or the role is empty).</summary>
        public const string RecipientUnresolved = "rules.email.recipient_unresolved";

        /// <summary>A read of the record, the contact or its link failed (retried; this code on the final delivery), or the binding column is not provisioned.</summary>
        public const string RecipientUnreadable = "rules.email.recipient_unreadable";

        /// <summary>The recipient is flagged external, or whether it is could not be read.</summary>
        public const string RecipientExternal = "rules.email.recipient_external";

        /// <summary>The recipient access check answered Refused.</summary>
        public const string AccessRefused = "rules.email.access_refused";

        /// <summary>The recipient access check could not be made (retried; this code on the final delivery).</summary>
        public const string AccessUnverified = "rules.email.access_unverified";

        /// <summary>The record the role was read from is not one a communication can be filed under.</summary>
        public const string NotFiled = "rules.email.not_filed";

        /// <summary>A row this application did not create for this recipient holds the draft's id, or on the final delivery that row could not be read (D3; retried before it, F1-b).</summary>
        public const string IdTaken = "rules.email.id_taken";

        /// <summary>The one server create refused the draft for good.</summary>
        public const string CreateRefused = "rules.email.create_refused";

        /// <summary>The create faulted or was refused as unavailable (retried; this code on the final delivery).</summary>
        public const string CreateFailed = "rules.email.create_failed";

        /// <summary>Every code, for the length test.</summary>
        internal static readonly IReadOnlyList<string> All =
        [
            NoSourceAction, RoleNotInMap, ExternalRole, RecipientUnresolved, RecipientUnreadable, RecipientExternal, AccessRefused,
            AccessUnverified, NotFiled, IdTaken, CreateRefused, CreateFailed,
        ];
    }

    /// <summary>The producer tag of this handler's logs and counts.</summary>
    internal const string Producer = "rules-email-draft";

    /// <summary>The count reason of a draft dropped because its id is held by a row that is not this application's draft (D3).</summary>
    internal const string ReasonIdTaken = "id-taken";

    /// <summary>The count reason of a draft dropped because the create was refused or failed.</summary>
    internal const string ReasonCreateFailed = "create-failed";

    /// <summary>The count reason of a draft dropped because the record cannot hold a communication.</summary>
    internal const string ReasonNotFiled = "not-filed";

    internal const string Table = "sprk_communication";
    internal const string IdColumn = "sprk_communicationid";
    internal const string SentByColumn = "sprk_sentby";
    internal const string CreatedByColumn = "createdby";
    internal const string StatusColumn = "statuscode";
    internal const string ToColumn = "sprk_to";

    /// <summary>The draft's status, server-pinned: Draft (1). The ONLY status this handler can write (ArchTest pins it).</summary>
    internal const int DraftStatus = (int)CommunicationStatus.Draft;

    /// <summary>The fixed subject prefix of an external-intended draft (D5).</summary>
    internal const string ExternalSubjectPrefix = "[External] ";

    /// <summary>The fixed body line of an external-intended draft (D5): fixed text only, no party identity.</summary>
    internal const string ExternalBodyLine = "Intended for an external recipient: review before sending. Add the addressee yourself.";

    private const int NameMaxLength = 200;
    private const int SubjectMaxLength = 400;

    /// <summary>
    /// The tables a draft can be filed under: the records <see cref="EngineEventCreator.ReadRoleRecordAsync"/> returns, each with its
    /// <c>sprk_communication</c> regarding column, navigation property and entity set (SpaarkeMaster <c>sprk_communication</c> Entity.xml).
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, (string Column, string Navigation, string EntitySet)> FilingColumns =
        new Dictionary<string, (string, string, string)>(StringComparer.Ordinal)
        {
            ["sprk_matter"] = ("sprk_regardingmatter", "sprk_RegardingMatter", "sprk_matters"),
            ["sprk_project"] = ("sprk_regardingproject", "sprk_RegardingProject", "sprk_projects"),
            ["sprk_workassignment"] = ("sprk_regardingworkassignment", "sprk_RegardingWorkAssignment", "sprk_workassignments"),
            ["sprk_event"] = ("sprk_regardingevent", "sprk_RegardingEvent", "sprk_events"),
        };

    private readonly IGenericEntityService _dataverse;
    private readonly ContactUserRepresentation _people;
    private readonly ISystemUserIdentityResolver _identities;
    private readonly IServiceScopeFactory _scopes;
    private readonly RecordCreationService _records;
    private readonly ILogger<EmailDraftHandler> _logger;

    public EmailDraftHandler(
        IGenericEntityService dataverse,
        ContactUserRepresentation people,
        ISystemUserIdentityResolver identities,
        IServiceScopeFactory scopes,
        RecordCreationService records,
        ILogger<EmailDraftHandler> logger)
    {
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        _people = people ?? throw new ArgumentNullException(nameof(people));
        _identities = identities ?? throw new ArgumentNullException(nameof(identities));
        _scopes = scopes ?? throw new ArgumentNullException(nameof(scopes));
        _records = records ?? throw new ArgumentNullException(nameof(records));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// The one server create this handler calls. A test seam only (the <see cref="RecordCreationService.TableRules"/> precedent): a unit test
    /// records the request instead of running the whole create pipeline, which the seam tests run for real.
    /// </summary>
    internal Func<RecordCreationRequest, RecordCreationPrincipal, CancellationToken, Task<RecordCreationOutcome>>? CreateOverride { get; init; }

    /// <inheritdoc />
    public IntentKind Kind => IntentKind.EmailDraft;

    /// <inheritdoc />
    public bool CanDraft => true;

    /// <inheritdoc />
    public IReadOnlyDictionary<string, object?> ClaimColumns(OutcomeContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var intent = Intent(context);
        var name = $"Email draft: {intent.RecipientRole} ({intent.Rule.RuleKey})";
        return new Dictionary<string, object?>(StringComparer.Ordinal) { [PlanExecutor.NameColumn] = Truncate(name, NameMaxLength) };
    }

    /// <inheritdoc />
    public async Task<OutcomeApplyResult> ApplyAsync(OutcomeContext context, OutcomeApplyMode mode, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var intent = Intent(context);
        var sourceActionId = context.Request.ActionEventId;
        var finalDelivery = context.Request.FinalDelivery;
        if (sourceActionId == Guid.Empty)
            return Drop(Codes.NoSourceAction, NotifyHandler.ReasonRecipientUnresolved, intent, sourceActionId, null);

        // 1) Resolve: the role's one enabled internal person (407a's pipeline; nothing is read for an external party).
        var recipient = await NotifyRecipients.ResolveAsync(_dataverse, _people, sourceActionId, intent.RecipientRole, _logger, ct).ConfigureAwait(false);
        if (recipient is not { Status: NotifyRecipientStatus.Resolved, SystemUserId: { } user, Record: { } record })
            return Unresolved(intent, sourceActionId, recipient, finalDelivery);

        if (!FilingColumns.ContainsKey(record.Table))
            return Drop(Codes.NotFiled, ReasonNotFiled, intent, sourceActionId, user);

        // 2) The row at the draft's create-only id (D3), read first so a retry of a delivered draft re-judges nothing (407a pass 1 F1):
        //    only this application's draft for this recipient is "delivered"; any other row is id_taken. A read that faults is retried
        //    (407a ruling 4) and is id_taken only on the final delivery (uac-r2 407b pass 1 F1-b).
        var draftId = CreateOnlyRecordId.ForEngineDraft(intent.IntentId, user);
        var (existing, readFault) = await ReadExistingAsync(draftId.Value, user, intent, ct).ConfigureAwait(false);
        switch (existing)
        {
            case ExistingDraft.Ours:
                return AlreadyMade(draftId.Value, user, context, intent);
            case ExistingDraft.Taken:
                return Drop(Codes.IdTaken, ReasonIdTaken, intent, sourceActionId, user);
            case ExistingDraft.Faulted when !finalDelivery:
                throw Retry(Codes.IdTaken, intent, user, readFault);
            case ExistingDraft.Faulted:
                return Drop(Codes.IdTaken, ReasonIdTaken, intent, sourceActionId, user, readFault?.GetType().Name);
        }

        // 3) External skip: no communication to external users this release.
        if (await NotificationOwnerRefusal.IsExternalOrUnresolvableAsync(_identities, _logger, Producer, user, ct).ConfigureAwait(false))
            return Drop(Codes.RecipientExternal, NotificationOwnerTelemetry.ReasonExternalRecipient, intent, sourceActionId, user);

        // 4) The recipient access check on the ONE record the draft names (its filing record and link), asked now: only Allowed drafts.
        using (var lease = new NotificationRecipientAccessLease(_scopes))
        {
            var access = await NotificationOwnerRefusal.CheckRecipientAccessAsync(lease, _logger, Producer, user, record.Table, record.Id, ct)
                .ConfigureAwait(false);
            if (access != NotificationRecipientDecision.Allowed)
            {
                if (access != NotificationRecipientDecision.Refused && !finalDelivery)
                    throw Retry(Codes.AccessUnverified, intent, user, null);
                return access == NotificationRecipientDecision.Refused
                    ? Drop(Codes.AccessRefused, NotificationOwnerTelemetry.ReasonAccessRefused, intent, sourceActionId, user)
                    : Drop(Codes.AccessUnverified, NotificationOwnerTelemetry.ReasonAccessUnverified, intent, sourceActionId, user);
            }
        }

        // 5) The create: the one server create, as the system principal with no requesting person; the resolver decides the (team) owner;
        //    the write is create-only (If-None-Match: *), so a row that holds the id is refused, never updated (uac-r2 option A).
        RecordCreationOutcome outcome;
        try
        {
            var request = RequestFor(draftId, intent, user, record, context.Request.CorrelationId);
            var principal = RecordCreationPrincipal.ForSystem();
            outcome = await (CreateOverride is { } create ? create(request, principal, ct) : _records.CreateAsync(request, principal, ct)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // It may have landed (NFR-03): the retry reads the row at the id and finds this application's draft.
            if (!finalDelivery)
                throw Retry(Codes.CreateFailed, intent, user, ex);
            return Drop(Codes.CreateFailed, ReasonCreateFailed, intent, sourceActionId, user, ex.GetType().Name);
        }

        if (outcome.CreatedId is not null && outcome.Refusal is null)
        {
            _logger.LogInformation(
                "[{Producer}] draft {DraftId} made for recipient {RecipientId}, filed under {Table}({RecordId}) (run {RunId}, rule {RuleKey}, external-intended {External}).",
                Producer, draftId.Value, user, record.Table, record.Id, context.Request.RunId, intent.Rule.RuleKey, intent.External);
            return OutcomeApplyResult.Done;
        }

        var refusal = outcome.Refusal;
        if (refusal?.Code == RecordCreationService.RecordIdTakenCode)
        {
            // uac-r2 condition 3: the id is held (a concurrent delivery, or a planted row). Read it app-only; it is delivered only when it is
            // this application's draft for this recipient. Nothing of the row goes into the answer, and nothing writes to it. A read that
            // faults is retried, and is id_taken only on the final delivery (F1-b).
            var (held, heldFault) = await ReadExistingAsync(draftId.Value, user, intent, ct).ConfigureAwait(false);
            if (held == ExistingDraft.Ours)
                return AlreadyMade(draftId.Value, user, context, intent);
            if (held == ExistingDraft.Faulted && !finalDelivery)
                throw Retry(Codes.IdTaken, intent, user, heldFault);
            return Drop(Codes.IdTaken, ReasonIdTaken, intent, sourceActionId, user, held == ExistingDraft.Faulted ? heldFault?.GetType().Name : null);
        }

        var transient = refusal?.Kind is null or RecordCreationRefusalKind.Unavailable or RecordCreationRefusalKind.Undecided or RecordCreationRefusalKind.Upstream;
        if (transient && !finalDelivery)
            throw Retry(Codes.CreateFailed, intent, user, null, refusal?.Code);
        return Drop(transient ? Codes.CreateFailed : Codes.CreateRefused, ReasonCreateFailed, intent, sourceActionId, user, refusal?.Code);
    }

    /// <summary>Nothing to undo: every refusal is decided before the create, and a draft that was made is Done. The executor releases the claim.</summary>
    public Task CompensateAsync(OutcomeContext context, CancellationToken ct) => Task.CompletedTask;

    private OutcomeApplyResult AlreadyMade(Guid draftId, Guid user, OutcomeContext context, EmailDraftIntent intent)
    {
        _logger.LogInformation(
            "[{Producer}] draft already made: {DraftId} for recipient {RecipientId} (run {RunId}, rule {RuleKey}); no recheck, no create.",
            Producer, draftId, user, context.Request.RunId, intent.Rule.RuleKey);
        return OutcomeApplyResult.Done;
    }

    /// <summary>Whether the row at the draft's id is absent, this application's draft for the recipient, or anything else.</summary>
    internal enum ExistingDraft
    {
        /// <summary>No row: make the draft.</summary>
        None,

        /// <summary>This application created it, for this recipient: already delivered.</summary>
        Ours,

        /// <summary>Another row: <see cref="Codes.IdTaken"/> (fail closed, never delivered).</summary>
        Taken,

        /// <summary>
        /// The read faulted (uac-r2 407b pass 1 F1-b): retried as a transient fault (407a ruling 4); on the final delivery the coded drop
        /// <see cref="Codes.IdTaken"/> (fail closed, never delivered).
        /// </summary>
        Faulted,
    }

    /// <summary>
    /// D3: the row at <paramref name="draftId"/>, app-only (a query by id, so absent is an empty answer and every fault stays a fault). Only
    /// <c>createdby</c> and <c>sprk_sentby</c> are read, and only compared: no value of the row goes into the answer or a log. A read that
    /// faults is <see cref="ExistingDraft.Faulted"/>, with the fault (its type is logged, never its message); only the caller's cancellation
    /// propagates. Never writes.
    /// </summary>
    private async Task<(ExistingDraft State, Exception? Fault)> ReadExistingAsync(Guid draftId, Guid recipient, EmailDraftIntent intent, CancellationToken ct)
    {
        try
        {
            var query = new QueryExpression(Table) { ColumnSet = new ColumnSet(CreatedByColumn, SentByColumn), TopCount = 1 };
            query.Criteria.AddCondition(IdColumn, ConditionOperator.Equal, draftId);
            var rows = (await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities;
            if (rows.Count == 0)
                return (ExistingDraft.None, null);

            var app = await _dataverse.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
            return (IsOurs(rows[0], app, recipient) ? ExistingDraft.Ours : ExistingDraft.Taken, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(
                "[{Producer}] the row at draft id {DraftId} could not be read ({ExceptionType}); retried, or id_taken on the final delivery (rule {RuleKey}).",
                Producer, draftId, ex.GetType().Name, intent.Rule.RuleKey);
            return (ExistingDraft.Faulted, ex);
        }
    }

    /// <summary>True only when <paramref name="row"/> was created by <paramref name="app"/> AND is for <paramref name="recipient"/> (D3): both are required.</summary>
    internal static bool IsOurs(Entity row, Guid app, Guid recipient) =>
        app != Guid.Empty
        && row.GetAttributeValue<EntityReference>(CreatedByColumn)?.Id is { } creator && creator == app
        && row.GetAttributeValue<EntityReference>(SentByColumn)?.Id is { } sentBy && sentBy == recipient;

    /// <summary>The one server create's request for the draft: a mapped item built here (no caller payload), with the create-only id.</summary>
    internal static RecordCreationRequest RequestFor(CreateOnlyRecordId draftId, EmailDraftIntent intent, Guid recipient, (string Table, Guid Id) record, string? correlationId)
    {
        ArgumentNullException.ThrowIfNull(draftId);
        var body = BodyColumns(intent, recipient, record);
        var (column, _, entitySet) = FilingColumns[record.Table];
        var item = new DataverseWriteItemMapper.MappedItem(
            JsonSerializer.Serialize(body), [.. body.Keys.Select(k => SecureRootInheritance.NormalizeColumn(k).Trim())])
        {
            Lookups =
            [
                new DataverseWriteItemMapper.MappedLookup(column, record.Table, entitySet, record.Id),
                new DataverseWriteItemMapper.MappedLookup(SentByColumn, "systemuser", "systemusers", recipient),
            ],
        };
        return new RecordCreationRequest(Table, new RecordCreationPayload.Mapped(item))
        {
            CorrelationId = correlationId,
            CreateOnlyId = draftId,
            // The "for" person (sprk_sentby, a BFF-owned column) is set here by the server, as EmailDraftToolHandler sets its sender: the
            // one server create refuses it from any other source (fm task 054b).
            ServerSetLookupColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { SentByColumn },
            // A system run has no person to invite or record.
            Grantor = AssignedAccessGrantor.None,
        };
    }

    /// <summary>
    /// The draft's columns (the <c>sprk_communication</c> contract <c>EmailDraftToolHandler</c> writes): Draft status pinned, an outgoing
    /// plain-text email, the fixed subject and body, the recipient as its "for" person, filed under the record. Never <c>sprk_to</c>,
    /// <c>sprk_cc</c> or any address, name or record field (D1, D5).
    /// </summary>
    internal static Dictionary<string, object?> BodyColumns(EmailDraftIntent intent, Guid recipient, (string Table, Guid Id) record)
    {
        ArgumentNullException.ThrowIfNull(intent);
        var (_, navigation, entitySet) = FilingColumns[record.Table];
        return new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["sprk_name"] = Truncate("Email draft: " + intent.Template, NameMaxLength),
            ["sprk_communicationtype"] = (int)CommunicationType.Email,
            [StatusColumn] = DraftStatus,
            ["statecode"] = 0,
            ["sprk_direction"] = (int)CommunicationDirection.Outgoing,
            ["sprk_bodyformat"] = (int)BodyFormat.PlainText,
            ["sprk_subject"] = SubjectOf(intent),
            ["sprk_body"] = BodyOf(intent, record),
            ["sprk_SentBy@odata.bind"] = $"/systemusers({recipient:D})",
            [$"{navigation}@odata.bind"] = $"/{entitySet}({record.Id:D})",
            ["sprk_associationcount"] = 1,
            ["sprk_regardingrecordid"] = record.Id.ToString("D"),
        };
    }

    /// <summary>The fixed subject (D1): the template code, with the external marker when the intent is external-intended (D5).</summary>
    internal static string SubjectOf(EmailDraftIntent intent) =>
        Truncate(ExternalMarked(intent, ExternalSubjectPrefix) + "Rules engine draft: " + intent.Template, SubjectMaxLength);

    /// <summary>
    /// The fixed body (D1): that it is a draft not sent, the rule key, the template code, the rule's assurance label, a relative link to the one
    /// record the access check was asked about, and the external line when the intent is external-intended (D5). No record field.
    /// </summary>
    internal static string BodyOf(EmailDraftIntent intent, (string Table, Guid Id) record)
    {
        var text = new StringBuilder()
            .AppendLine("Prepared by the rules engine for your review. It has not been sent.")
            .Append("Rule: ").AppendLine(intent.Rule.RuleKey)
            .Append("Template: ").AppendLine(intent.Template);
        if (intent.Rule.Assurance is { } tier)
            text.AppendLine(AssuranceText.For(tier));
        text.Append("Record: ").AppendLine(string.Create(CultureInfo.InvariantCulture, $"/main.aspx?pagetype=entityrecord&etn={record.Table}&id={record.Id:D}"));
        var external = ExternalMarked(intent, ExternalBodyLine);
        if (external.Length > 0)
            text.AppendLine(external);
        return text.ToString();
    }

    /// <summary>
    /// D5 (owner 2026-12-13), the ONE place <see cref="EmailDraftIntent.External"/> is read: an external-intended draft carries the fixed
    /// <paramref name="marker"/>; any other draft carries nothing. Everything else (recipient, gates, owner, columns) is the same.
    /// </summary>
    private static string ExternalMarked(EmailDraftIntent intent, string marker) => intent.External ? marker : string.Empty;

    private OutcomeApplyResult Unresolved(EmailDraftIntent intent, Guid sourceActionId, NotifyRecipient recipient, bool finalDelivery)
    {
        var (code, reason) = recipient.Status switch
        {
            NotifyRecipientStatus.RoleNotInMap => (Codes.RoleNotInMap, NotifyHandler.ReasonRecipientUnresolved),
            NotifyRecipientStatus.ExternalRole => (Codes.ExternalRole, NotificationOwnerTelemetry.ReasonExternalRecipient),
            NotifyRecipientStatus.Unreadable or NotifyRecipientStatus.BindingColumnMissing => (Codes.RecipientUnreadable, NotifyHandler.ReasonRecipientUnreadable),
            _ => (Codes.RecipientUnresolved, NotifyHandler.ReasonRecipientUnresolved),
        };

        // A read that failed is a fault: retried, and counted once on the final delivery.
        if (recipient.Status == NotifyRecipientStatus.Unreadable && !finalDelivery)
            throw Retry(code, intent, null, recipient.Fault, recipient.Outcome);

        return Drop(code, reason, intent, sourceActionId, null, recipient.Outcome);
    }

    private OutcomeApplyResult Drop(string code, string reason, EmailDraftIntent intent, Guid sourceActionId, Guid? recipient, string? detail = null)
    {
        // Ids and codes only (ADR-015): never the template text, the subject, the body or an address.
        _logger.LogInformation(
            "[{Producer}] EmailDraft intent of rule {RuleKey} drafted nothing ({Code}, {Detail}): sourceAction={ActionId} recipient={RecipientId}.",
            Producer, intent.Rule.RuleKey, code, detail ?? "none", sourceActionId, recipient);
        NotificationOwnerTelemetry.RecordRecipientSkipped(Producer, reason);
        return OutcomeApplyResult.Refused(code);
    }

    private EmailDraftTransientFaultException Retry(string code, EmailDraftIntent intent, Guid? recipient, Exception? fault, string? detail = null)
    {
        _logger.LogWarning(
            "[{Producer}] draft not made ({Code}, {Detail}) for recipient {RecipientId} ({ExceptionType}); the run is retried (rule {RuleKey}).",
            Producer, code, detail ?? "none", recipient, fault?.GetType().Name ?? "none", intent.Rule.RuleKey);
        return new EmailDraftTransientFaultException(code, fault);
    }

    private static string Truncate(string text, int max) => text.Length <= max ? text : text[..max];

    private static EmailDraftIntent Intent(OutcomeContext context) =>
        context.Intent as EmailDraftIntent
        ?? throw new InvalidOperationException($"The EmailDraft handler was given a {context.Intent.Kind} intent.");
}

/// <summary>
/// An EmailDraft intent's transient fault (a read that failed, an access check that could not be made, a create that faulted): the executor
/// treats it as a handler fault and the job retries the run (407a ruling 4). Carries the stable code; never a message.
/// </summary>
internal sealed class EmailDraftTransientFaultException : Exception
{
    public EmailDraftTransientFaultException(string code, Exception? inner = null)
        : base(code, inner) => Code = code;

    /// <summary>The <see cref="EmailDraftHandler.Codes"/> value the intent ends with if the retries run out.</summary>
    public string Code { get; }
}
