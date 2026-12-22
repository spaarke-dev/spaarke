using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Ai.Handlers.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Services.Signals.Actions;

namespace Sprk.Bff.Api.Services.Ai.Handlers;

/// <summary>
/// Chat-side typed handler for the <c>dataverse.update_record</c> tool — updates one existing
/// row in a Dataverse table over the user-OBO Web API
/// (spaarke-ai-architecture-redesign-r1 task 009, FR-P0-07 write half).
/// </summary>
/// <remarks>
/// <para>
/// <b>ADR-039 contract freeze</b>: name + argument shape mirror the GA Dataverse MCP
/// <c>update_record</c> tool — <c>update_record(tablename, recordId, item)</c> with the same
/// <c>item</c> value contract as <c>create_record</c> (see
/// <see cref="DataverseWriteItemMapper"/>). See <see cref="DataverseToolNames"/> for the
/// frozen-name citation.
/// </para>
/// <para>
/// <b>Update-only</b>: the PATCH is issued with <c>If-Match: *</c> (see
/// <see cref="IDataverseUserClient.PatchAsync"/>) so a missing/invisible record yields the
/// user's own 404 instead of the Web API's default upsert-create.
/// </para>
/// <para>
/// <b>SIDE-EFFECT tool</b>: the <c>sprk_analysistool</c> row declares
/// <c>sprk_sideeffectclass = Write (100000001)</c>. The P2 confirmation gate (FR-P2-02,
/// task 031) gates by that declared class — NO gating/confirmation logic lives here.
/// </para>
/// <para>
/// <b>User-OBO (spec MUST rule)</b>: the caller's update executes through <see cref="IDataverseUserClient"/>
/// under the calling user's exchanged token; privilege-denied updates surface the user's own
/// access error. That is unchanged: no step of the caller's own write runs app-only.
/// </para>
/// <para>
/// <b>The "User-OBO ONLY" rule is AMENDED for ONE helper — owner decisions round 8 item 1 (2026-10-03), CLAUDE.md §6.5
/// path B</b> (unified-access-control-r2 task 156; the same reasoning as round 7 item 3, which amended the rule for the
/// two AI CREATE tools). An update can change what a to-do / event / communication / analysis is filed under, or the
/// matter / project of a record others are filed under, which leaves copies of that root stale. The core-ancestor
/// re-stamp is a SERVER-owned invariant written app-only (ADR-002 WP-1), and task 156 AC1 requires it IN THE SAME
/// OPERATION as the re-file. So, once the caller's PATCH has succeeded, this class calls
/// <see cref="Sprk.Bff.Api.Services.Dataverse.CoreAncestorAfterWriteRestamp"/> inline. That helper is the re-stamp's ONLY app-only
/// dependency (the re-file step below is the other, owner round 13 item 7), and it is narrow by construction: its ONE member re-stamps the copies the write just moved and writes
/// only stamp columns, with values derived from the data (never a value from the caller). It exposes no Dataverse
/// client and holds no <see cref="IServiceProvider"/>, so nothing can be resolved through it; the app-only client the
/// re-stamp writes with stays private to <c>CoreAncestorRestamper</c>. The queued path this tool used before
/// (an enqueue onto <c>CoreAncestorRestampQueue</c>, run by the background job seconds later) is removed; the queue stays
/// for the storage resolver's stale refusals. Record: the task 156 note (owner round 8 section) and the task 156 POML
/// execution block.
/// </para>
/// <para>
/// <b>A RE-FILE re-derives the owner (unified-access-control-r2 task 146 r2, verifier item 2).</b> An update that sets or
/// clears a lookup to a project, matter, work assignment or another ownership parent on a CHILD table moves the row into
/// or out of that record. Its owner is re-derived through the one
/// <see cref="Sprk.Bff.Api.Services.Dataverse.IRecordOwnershipResolver.ReparentAsync"/>: the caller's PATCH (still run as
/// the caller — Dataverse authorizes it) is applied only once the owner is decided, then the owner is assigned in a
/// separate write and read back — the same re-file every other BFF writer makes. Before anything is decided, the caller
/// must see the row and hold AppendTo on each record it is moved under, so a refusal never answers questions about
/// records they cannot see. A row of any other table moved under a SECURE record is refused (it cannot be re-owned here).
/// The app-only steps are the resolver's reads, the owner assignment and, if that assignment fails, the restore of the
/// filing columns the PATCH moved (owner S1 / G5: "owned by the team, never the user"). <b>CLAUDE.md §6.5 PATH B — owner
/// round 13 item 7 (2026-10-03): "the update tool's re-file step is folded into ADR path B, as round 8 did for 156's
/// re-stamp."</b> spaarke-ai-architecture-redesign-r1 spec Amendment A-UAC146 now covers this step beside the two CREATE
/// tools; it supersedes the project-scoped path-A record (task 146 note §12c) for it. The caller's own PATCH stays
/// user-OBO; F3 on a move out of a secure root is asked AS THE CALLER (task 146 c1).
/// After whichever path wrote the caller's update (the re-file's PATCH or the plain PATCH), the task 156 re-stamp runs,
/// then the task 142 Assigned-To materializer (batch 4 integration).
/// <b>Also (unified-access-control-r2 task 158):</b>
/// (3) ACCEPTED (owner round 32, 2026-10-04 — unified-access-control-r2 task 158, owner rounds 6 and 31; the same reasoning
/// as (1) and (2), recorded as Amendment A-UAC158, an extension of A-UAC146, in spaarke-ai-architecture-redesign-r1's spec):
/// when the caller's own update files a work assignment or project under a SECURE matter or project, the record's recorded
/// creator is first checked against the No Access list of the record and of every secure parent (app-only reads; walled
/// or unverifiable refuses with nothing written), and after the caller's PATCH that record is secured in the same call
/// through <see cref="Sprk.Bff.Api.Services.Access.SecureRootFilingGate"/> — provisioning's own app-only steps, for the
/// person who created the record (never the caller's choice of anyone else); nothing of the caller's own write runs
/// app-only.
/// </para>
/// <para>
/// <b>ADR-015 / NFR-07</b>: telemetry carries table logical name, record id, column COUNT,
/// outcome, duration — never column values.
/// </para>
/// </remarks>
public sealed partial class DataverseUpdateRecordHandler : IToolHandler
{
    private const string HandlerIdValue = nameof(DataverseUpdateRecordHandler);

    [GeneratedRegex(@"^[a-z][a-z0-9_]*\z")]
    private static partial Regex LogicalNameRegex();

    private readonly IDataverseUserClient _dataverse;
    private readonly Sprk.Bff.Api.Services.Dataverse.CoreAncestorAfterWriteRestamp _restamp;
    private readonly ILogger<DataverseUpdateRecordHandler> _logger;
    private readonly IServiceScopeFactory? _scopes;
    private readonly Sprk.Bff.Api.Services.Dataverse.IRecordOwnershipResolver _ownership;
    private readonly Sprk.Bff.Api.Services.Access.SecureRootFilingGate _rootFiling;
    private readonly Spaarke.Dataverse.IGenericEntityService? _appOnlyEntities;
    private readonly Sprk.Bff.Api.Services.Communication.Access.DirectMessageOwnerStep? _directOwner;
    private readonly IHttpContextAccessor? _requests;

    /// <summary>The renewals switch, for the re-file core's renewal Task check (rules-engine task 405b).</summary>
    private readonly Microsoft.Extensions.Options.IOptions<Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip.IpRenewalsOptions>? _renewals;

    /// <param name="scopes">Task 142 (L1): the scope the Assigned-To materializer is resolved from after an update that
    /// wrote a root's "Assigned *" column. Optional for the same reason as on <c>DataverseCreateRecordHandler</c>.</param>
    /// <param name="appOnlyEntities">ebilling-r1 D-96: the app-only reader an invoice's lines are counted with when this tool
    /// moves an invoice to another core record (<c>OwnedChildWrite.RefileAsync</c>). Registered unconditionally by the host;
    /// optional so the test compositions keep compiling — absent, such a move fails closed.</param>
    /// <param name="directOwner">fm task 054 piece 3b: the step that returns an unfiled Direct message to the Direct team
    /// (<c>OwnedChildWrite.RefileAsync</c>). Registered by the host; absent, an unfiled communication keeps its owner.</param>
    /// <param name="requests">bff-performance-r1 task 011: the request whose table-metadata reads are shared
    /// (<see cref="ChatToolMetadataReads"/>). Registered by AddToolFramework (AddHttpContextAccessor); optional so a test
    /// composition keeps compiling — absent, each call keeps a memo of its own.</param>
    /// <param name="renewals">rules-engine task 405b: the renewals switch, for the renewal Task check
    /// (<see cref="Sprk.Bff.Api.Services.Rules.Execution.RenewalTaskCloseGuard"/>). Registered by the host; absent, the check runs as if it were on.</param>
    public DataverseUpdateRecordHandler(
        IDataverseUserClient dataverse,
        Sprk.Bff.Api.Services.Dataverse.CoreAncestorAfterWriteRestamp restamp,
        ILogger<DataverseUpdateRecordHandler> logger,
        Sprk.Bff.Api.Services.Dataverse.IRecordOwnershipResolver ownership,
        Sprk.Bff.Api.Services.Access.SecureRootFilingGate rootFiling,
        IServiceScopeFactory? scopes = null,
        Spaarke.Dataverse.IGenericEntityService? appOnlyEntities = null,
        Sprk.Bff.Api.Services.Communication.Access.DirectMessageOwnerStep? directOwner = null,
        IHttpContextAccessor? requests = null,
        Microsoft.Extensions.Options.IOptions<Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip.IpRenewalsOptions>? renewals = null)
    {
        _renewals = renewals;
        _requests = requests;
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        // Owner round 8 item 1: unconditionally registered beside the restamper (AddCoreAncestorResolver, which
        // AddToolFramework also calls), so this handler's registration gains no asymmetric dependency (§10 F.1).
        _restamp = restamp ?? throw new ArgumentNullException(nameof(restamp));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        // Task 146 r2: unconditionally registered (MetadataServiceExtensions) — no asymmetric registration (§10 F.1).
        _ownership = ownership ?? throw new ArgumentNullException(nameof(ownership));
        // Task 158 (owner round 6): a work assignment or project re-filed under a secure record is secured in the same
        // call. Registered beside the restamper (AddCoreAncestorResolver, which AddToolFramework calls) — §10 F.1.
        _rootFiling = rootFiling ?? throw new ArgumentNullException(nameof(rootFiling));
        _scopes = scopes;
        _appOnlyEntities = appOnlyEntities;
        _directOwner = directOwner;
    }

    /// <inheritdoc />
    public string HandlerId => HandlerIdValue;

    /// <inheritdoc />
    public ToolHandlerMetadata Metadata { get; } = new(
        Name: "Dataverse Update Record",
        // FR-A-01 (AIR2-020): mirror of the authored sprk_description in infra/dataverse/sprk_analysistool-dataverse-update-record-row.json — keep byte-equal; edit the JSON, not this literal.
        Description: @"Updates columns on one existing Dataverse record under the calling user's permissions. Call dataverse.describe first if the table's schema is unknown — do NOT guess column logical names from display names. Only the columns present in 'item' are changed. Values: strings/numbers/booleans for simple fields; numeric option values for choice columns; comma-separated numeric values for multi-select choice; lookup fields as {""relatedTable"": ""..."", ""recordId"": ""guid""}. Update-only: a record that does not exist or is not visible to the user fails with not-found — it is never created. WRITE tool: executes with the user's own privileges. Spaarke entity map: 'matter' = sprk_matter (name column sprk_mattername), 'project' = sprk_project (sprk_projectname), 'document' = sprk_document (sprk_documentname); people = contact, companies = account.",
        Version: "1.0.0",
        SupportedInputTypes: new[] { "text/plain" },
        Parameters: new[]
        {
            new ToolParameterDefinition(
                "tablename",
                "The logical (schema) name of the table to update a record in (e.g. 'account', 'sprk_event').",
                ToolParameterType.String,
                Required: true),
            new ToolParameterDefinition(
                "recordId",
                "The GUID of the record to update.",
                ToolParameterType.String,
                Required: true),
            new ToolParameterDefinition(
                "item",
                "Properties to update as key-value pairs. Keys are column logical names from dataverse.describe. " +
                "Values: strings, numbers, or booleans for simple fields. For lookup/customer fields use an object: " +
                "{\"relatedTable\": \"account\", \"name\": \"Contoso Ltd\", \"recordId\": \"guid\"} (recordId required " +
                "on this transport). For choice fields use the numeric option value. For multi-select choice use " +
                "comma-separated values like \"100000002,100000004\".",
                ToolParameterType.Object,
                Required: true)
        });

    /// <inheritdoc />
    public IReadOnlyList<ToolType> SupportedToolTypes { get; } = new[] { ToolType.Custom };

    /// <inheritdoc />
    public InvocationContextKind SupportedInvocationContexts => InvocationContextKind.Chat;

    /// <inheritdoc />
    public ToolValidationResult Validate(ToolExecutionContext context, AnalysisTool tool) =>
        ToolValidationResult.Failure(
            "DataverseUpdateRecordHandler is chat-context-only (agent-loop tool). Playbook-context invocation is unsupported.");

    /// <inheritdoc />
    public Task<ToolResult> ExecuteAsync(ToolExecutionContext context, AnalysisTool tool, CancellationToken cancellationToken) =>
        Task.FromResult(ToolResult.Error(
            HandlerId, tool.Id, tool.Name,
            "DataverseUpdateRecordHandler is chat-context-only (agent-loop tool). Playbook-context invocation is unsupported.",
            ToolErrorCodes.ValidationFailed));

    /// <inheritdoc />
    public ToolValidationResult ValidateChat(ChatInvocationContext context, AnalysisTool tool)
    {
        if (string.IsNullOrWhiteSpace(context.TenantId))
            return ToolValidationResult.Failure("TenantId is required.");

        if (!TryParseArgs(context.ToolArgumentsJson, out var tablename, out _, out var item, out var error))
            return ToolValidationResult.Failure(error!);

        // The one update-side check (RecordTableRules.RefuseFixedAfterCreateColumns: the core record pair, and fm task 054b's
        // BFF-owned columns of a communication and its thread) is asked here too, so a proposal naming one is refused before
        // the confirm dialog and never suspends; ExecuteChatAsync asks again, in the same words.
        if (RecordTableRules.RefuseFixedAfterCreateColumns(tablename, item.EnumerateObject().Select(p => p.Name)) is { } fixedRefusal)
            return ToolValidationResult.Failure(FixedAfterCreateMessage(fixedRefusal));

        // Task 048 (owner decision 2026-11-04, D-204 extended to updates): a Signal, a Decision Record and a Budget Revision are
        // changed only by their writers. Refused here too, as the create tool refuses them, so the gate shows the refusal and
        // never a confirm dialog; ExecuteChatAsync asks again.
        if (RecordTableRules.RefuseWriterOnlyTableUpdate(tablename) is not null)
            return ToolValidationResult.Failure(ChangedOnlyByItsWriterChatMessage(tablename));

        // ebilling-r1 task 165d fix round (EB-D-207; uac-r2 U1 option A): this tool writes AS the person, so only the writer-only COLUMN
        // refusal is asked, never the full RefuseAppOnlyWrite (the document, owner and creator refusals are not a person's edit's).
        // A column only the table's typed writer sets (the invoice's AP export claim) is refused before the dialog too.
        if (RecordTableRules.RefuseWriterOnlyColumns(tablename, item.EnumerateObject().Select(p => p.Name)) is { } writerOnlyColumn)
            return ToolValidationResult.Failure(WriterOnlyColumnChatMessage(writerOnlyColumn));

        return ToolValidationResult.Success();
    }

    /// <inheritdoc />
    /// <remarks>
    /// DI-181 (#3291): the read-needing refusal <see cref="ValidateChat"/> cannot make (it does no I/O by design) — closing the
    /// "Record the outcome" To Do of an OPEN budget inquiry — asked before the confirm dialog, as the caller, with the SAME check
    /// <see cref="ExecuteChatAsync"/> runs (<see cref="CheckInquiryTodoCloseAsync"/>) and in the same words. Only a definite
    /// "open inquiry" answer refuses; a read failure or an unavailable check passes, so the dialog is shown and the post-confirm
    /// check (which fails closed) decides. Nothing is written here.
    /// </remarks>
    public async ValueTask<ToolValidationResult> ValidateChatBeforeConfirmAsync(
        ChatInvocationContext context, AnalysisTool tool, CancellationToken cancellationToken)
    {
        if (!TryParseArgs(context.ToolArgumentsJson, out var tablename, out var recordId, out var item, out _)
            || !IsInquiryTodoClose(tablename, item))
        {
            return ToolValidationResult.Success();
        }

        // Task 011: the same metadata path ExecuteChatAsync reads, asked once per request (ChatToolMetadataReads).
        var meta = await ChatToolMetadataReads.For(_dataverse, _requests).GetAsync(
            $"EntityDefinitions(LogicalName='{tablename}')?$select=EntitySetName,PrimaryIdAttribute", cancellationToken).ConfigureAwait(false);
        if (!meta.IsSuccess || GetString(meta.Body!.Value, "EntitySetName") is not { } entitySetName)
        {
            return ToolValidationResult.Success();
        }

        var check = await CheckInquiryTodoCloseAsync(tablename, recordId, item, entitySetName, cancellationToken).ConfigureAwait(false);
        // Refuse before the dialog ONLY on the guard's definite 409 "record the outcome first"; anything else (a 503 "check
        // unavailable", or a result of another shape) shows the dialog and leaves the decision to the post-confirm check.
        return check.Refusal is Microsoft.AspNetCore.Http.IStatusCodeHttpResult { StatusCode: StatusCodes.Status409Conflict } refusal
            && InquiryTodoCloseRefusal((IResult)refusal) is { Code: DecisionCommitReasons.InquiryDispositionRequired } open
            ? ToolValidationResult.Failure(open.Message)
            : ToolValidationResult.Success();
    }

    private static bool IsInquiryTodoClose(string tablename, JsonElement item) =>
        string.Equals(tablename, InquiryDispositionService.TodoTable, StringComparison.OrdinalIgnoreCase)
        && InquiryDispositionService.ClosesTodo(item);

    /// <summary>The outcome of <see cref="CheckInquiryTodoCloseAsync"/>: both null when the update does not close a To Do or the
    /// To Do's inquiry (if any) is not open.</summary>
    private readonly record struct InquiryTodoCloseCheck(DataverseUserResponse? TodoReadFailure, IResult? Refusal);

    /// <summary>
    /// The ONE inquiry check of an update that closes a To Do (task 234; shared by the pre-confirm and post-confirm legs): reads the
    /// To Do as the caller, then asks the browser route's own guard (<c>ChildRecordEndpoints.InquiryTodoCloseRefusalAsync</c>, the
    /// worklist's identification). The row read failing is reported as <see cref="InquiryTodoCloseCheck.TodoReadFailure"/>; the
    /// guard's 409 / 503 as <see cref="InquiryTodoCloseCheck.Refusal"/>.
    /// </summary>
    private async Task<InquiryTodoCloseCheck> CheckInquiryTodoCloseAsync(
        string tablename, Guid recordId, JsonElement item, string entitySetName, CancellationToken cancellationToken)
    {
        if (!IsInquiryTodoClose(tablename, item))
        {
            return default;
        }

        var todoRow = await _dataverse.GetAsync(
            $"{entitySetName}({recordId:D})?$select={SignalReadService.TodoNotesColumn},{SignalReadService.TodoMatterColumn}",
            cancellationToken).ConfigureAwait(false);
        if (!todoRow.IsSuccess)
        {
            return new InquiryTodoCloseCheck(todoRow, null);
        }

        return new InquiryTodoCloseCheck(
            null,
            await Sprk.Bff.Api.Api.ChildRecordEndpoints.InquiryTodoCloseRefusalAsync(
                _dataverse, recordId, todoRow.Body, _logger, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>The chat tool's wording of <see cref="RecordTableRules.RefuseFixedAfterCreateColumns"/>, before the confirm dialog
    /// (<see cref="ValidateChat"/>) and after it (<see cref="ExecuteChatAsync"/>).</summary>
    private static string FixedAfterCreateMessage(RecordOwnerResolution refusal) =>
        $"The update was NOT written: {refusal.Reason} ({refusal.RefusalCode}).";

    /// <summary>The chat tool's wording of <see cref="RecordTableRules.RefuseWriterOnlyTableUpdate"/> (model-facing, as the create
    /// tool's <c>CreatedOnlyByItsWriterCreateBlockedMessage</c>); every other path answers with
    /// <see cref="RecordTableRules.ChangedOnlyByItsWriterMessage"/>, a plain sentence.</summary>
    internal static string ChangedOnlyByItsWriterChatMessage(string tablename) =>
        ChatMessageFor(RecordTableRules.Find(tablename)?.Table ?? tablename);

    /// <summary>The chat tool's wording of <see cref="RecordTableRules.RefuseWriterOnlyColumns"/>: the same words in both legs, with the code.</summary>
    private static string WriterOnlyColumnChatMessage(RecordOwnerResolution refused) =>
        $"The update was NOT written: {refused.Reason} ({refused.RefusalCode}).";

    private static string ChatMessageFor(string tablename) =>
        $"'{tablename}' records can't be changed from chat — this update was REJECTED and nothing was written. They are changed " +
        "only by Spaarke itself: a signal by its evaluation and its lifecycle, a decision record or a budget revision when a " +
        $"decision is committed. Do NOT retry this update — {tablename} is blocked on every general update unconditionally and no " +
        $"argument change makes it valid; work from the signal or its decision instead ({RecordTableRules.ChangedOnlyByItsWriterReasonCode}).";

    /// <inheritdoc />
    public async Task<ToolResult> ExecuteChatAsync(
        ChatInvocationContext context,
        AnalysisTool tool,
        CancellationToken cancellationToken)
    {
        var startedAt = DateTimeOffset.UtcNow;
        var stopwatch = Stopwatch.StartNew();

        if (!TryParseArgs(context.ToolArgumentsJson, out var tablename, out var recordId, out var item, out var parseError))
        {
            return Error(tool, parseError!, ToolErrorCodes.ValidationFailed, startedAt);
        }

        // The core record pair (sprk_corerecordtype + sprk_corerecordid) is fixed after create on BFF update paths
        // (RecordTableRule.FixedAfterCreateColumns): an item of a Signal or a Decision Record that names either column is refused
        // whole, on its shape alone, before any read, re-file, index step or write. Nothing is written.
        if (RecordTableRules.RefuseFixedAfterCreateColumns(tablename, item.EnumerateObject().Select(p => p.Name)) is { } fixedRefusal)
        {
            return LogOutcome(context, tablename, recordId,
                Error(tool, FixedAfterCreateMessage(fixedRefusal), fixedRefusal.RefusalCode!, startedAt),
                stopwatch);
        }

        // Task 048 (owner decision 2026-11-04, D-204 extended to updates): a Signal, a Decision Record and a Budget Revision are
        // changed only by their writers (RecordTableRule.CreatedOnlyByItsWriter, the list the create tool refuses). Refused whole,
        // for any item and record, before any read, re-file, index step or write; ValidateChat already refuses it. Nothing is written.
        if (RecordTableRules.RefuseWriterOnlyTableUpdate(tablename) is { } writerOnly)
        {
            return LogOutcome(context, tablename, recordId,
                Error(tool, ChangedOnlyByItsWriterChatMessage(tablename), writerOnly.RefusalCode!, startedAt), stopwatch);
        }

        // ebilling-r1 task 165d fix round (EB-D-207; uac-r2 U1 option A): and a column only the table's typed writer sets, asked as ValidateChat
        // asks it (the column check alone: this tool writes AS the person). Nothing is written.
        if (RecordTableRules.RefuseWriterOnlyColumns(tablename, item.EnumerateObject().Select(p => p.Name)) is { } writerOnlyColumn)
        {
            return LogOutcome(context, tablename, recordId,
                Error(tool, WriterOnlyColumnChatMessage(writerOnlyColumn), writerOnlyColumn.RefusalCode!, startedAt), stopwatch);
        }

        try
        {
            // Entity-set resolution under the USER's token (read-handler pattern): a table
            // invisible to the user 404s here, BEFORE any write is attempted. Task 011: this call's metadata reads (this one and
            // the write mapper's) are asked once per request (ChatToolMetadataReads); every other read and the write stay on the
            // caller's own client.
            var metadata = ChatToolMetadataReads.For(_dataverse, _requests);
            var metaResponse = await metadata.GetAsync(
                $"EntityDefinitions(LogicalName='{tablename}')?$select=EntitySetName,PrimaryIdAttribute",
                cancellationToken).ConfigureAwait(false);
            if (!metaResponse.IsSuccess)
            {
                return LogOutcome(context, tablename, recordId, MapClientError(tool, metaResponse, startedAt), stopwatch);
            }
            var entitySetName = GetString(metaResponse.Body!.Value, "EntitySetName");
            var primaryIdAttribute = GetString(metaResponse.Body!.Value, "PrimaryIdAttribute");
            if (entitySetName is null)
            {
                return LogOutcome(context, tablename, recordId,
                    Error(tool, $"Table '{tablename}' has no entity-set name.", ToolErrorCodes.InternalError, startedAt),
                    stopwatch);
            }

            // Ontology task 234 (#3279, D-233; #1984, D-111): an update that closes a To Do (completes or dismisses it) is checked for
            // an open budget inquiry with the browser route's own guard (CheckInquiryTodoCloseAsync: ChildRecordEndpoints.
            // InquiryTodoCloseRefusalAsync, the worklist's identification, as the caller). The "Record the outcome" To Do of an open
            // inquiry closes only by recording the inquiry's disposition: refused, nothing written. A lookup fault fails closed.
            // Asked here too, after the confirm dialog (DI-181 / #3291: ValidateChatBeforeConfirmAsync asks it BEFORE the dialog,
            // but state can change between the dialog and this write, and a fault there falls through to the dialog).
            var inquiryCheck = await CheckInquiryTodoCloseAsync(
                tablename, recordId, item, entitySetName, cancellationToken).ConfigureAwait(false);
            if (inquiryCheck.TodoReadFailure is { } todoReadFailure)
            {
                return LogOutcome(context, tablename, recordId, MapClientError(tool, todoReadFailure, startedAt), stopwatch);
            }

            if (inquiryCheck.Refusal is { } inquiryRefusal)
            {
                return LogOutcome(context, tablename, recordId, InquiryTodoCloseRefused(tool, inquiryRefusal, startedAt), stopwatch);
            }

            // Task 039 (FR-38): on a search-indexed table both index columns are the SERVER's (step 8 of the create writes them from
            // the owning business unit), so an item that names either has it dropped — never refused — and the row's index stays
            // as it is. Review R2 (NFR-07: drop, never refuse): an item that held ONLY the index is left with nothing to write and
            // answers a success that says so, with nothing written; an item that was empty to begin with keeps the mapper's
            // empty-update refusal.
            var indexDrop = RecordTableRules.DropSearchIndexFromUpdate(
                tablename, recordId, item, RecordTableRules.SearchIndexOriginCaller, _logger, context.DecisionId.ToString("N"));
            item = indexDrop.Body;
            if (indexDrop.Emptied)
            {
                // Round 2 (S1): no PATCH is sent, so the row is read as the caller first — a missing or unreadable row
                // gets the tool error a normal update of that id gets, never "nothing to update".
                var rowRead = await _dataverse.GetAsync(
                    $"{entitySetName}({recordId:D})" + (primaryIdAttribute is null ? string.Empty : $"?$select={primaryIdAttribute}"),
                    cancellationToken).ConfigureAwait(false);
                if (!rowRead.IsSuccess)
                {
                    return LogOutcome(context, tablename, recordId, MapClientError(tool, rowRead, startedAt), stopwatch);
                }

                return LogOutcome(context, tablename, recordId, NothingToWrite(tool, tablename, recordId, startedAt), stopwatch);
            }

            var mapped = await DataverseWriteItemMapper.MapAsync(metadata, tablename, item, cancellationToken).ConfigureAwait(false);
            if (mapped.ValidationError is not null)
            {
                return LogOutcome(context, tablename, recordId, Error(tool, mapped.ValidationError, ToolErrorCodes.ValidationFailed, startedAt), stopwatch);
            }
            if (mapped.ClientFailure is not null)
            {
                return LogOutcome(context, tablename, recordId, MapClientError(tool, mapped.ClientFailure, startedAt), stopwatch);
            }

            // #1616: the ADR-024 pair is prepared BEFORE anything is checked — a project's half-pair completed from the row (so
            // the checks and the application's write see exactly one pair); on every other pair table the task 045b update
            // planner: a type-only pair filled or cleared, a pair kept in step with the agreement lookup this update moves.
            var prepared = await OwnedChildWrite.KeepPairInStepAsync(
                    _dataverse, tablename, entitySetName, recordId, mapped.Item!, cancellationToken, _logger)
                .ConfigureAwait(false);
            if (prepared.Refusal is { } pairRefusal)
            {
                return LogOutcome(context, tablename, recordId, RefileRefusal(tool, tablename, pairRefusal, startedAt), stopwatch);
            }
            mapped = mapped with { Item = prepared.Item };

            // spaarkeai-word-add-in-r1 task 156c (invariant E-1; uac-r2 G1, G4, Q3): a change to a document's link columns is asked
            // THE email-document write gate before anything is written. An email document that moves with its communication is
            // re-filed through it (the filing route's own path, as the caller), never on its own; an identity link is refused. This
            // closes a gap older than task 156: the tool refused no link column of a document (only writer-only columns, above).
            if (IsDocument(tablename)
                && await GateDocumentWriteAsync(tool, recordId, entitySetName, primaryIdAttribute, mapped.Item!, startedAt, cancellationToken)
                    .ConfigureAwait(false)
                    is { } gated)
            {
                return LogOutcome(context, tablename, recordId, gated, stopwatch);
            }

            // UAC-r2 task 195 (#2352): a project's pair — its only filing, field-secured so that only this server writes it —
            // goes through the ONE project filing core the browser route shares (ProjectMatterFiling): its caller checks, the
            // secure-root gate, the secure-record rules, the caller's own PATCH of any other column, the conditional
            // (If-Match on the version read) application write, the read-back and the inline securing.
            if (OwnedChildWrite.BffManagedPairColumnsOf(tablename).Count > 0 && OwnedChildWrite.PairOf(mapped.Item!).SetsEither)
            {
                return LogOutcome(context, tablename, recordId,
                    await FileProjectAsync(tool, context, tablename, recordId, mapped.Item!, startedAt, cancellationToken)
                        .ConfigureAwait(false),
                    stopwatch);
            }

            // AppendTo AS THE CALLER on every record a work assignment or project is moved under — its typed regarding
            // lookups and the record its ADR-024 pair names — BEFORE the secure-root gate below reads anything about them:
            // the gate reads app-only, so a refusal of its own (an unreadable flag, a walled creator) would otherwise tell a
            // caller who may not file under the record that it exists and is secure.
            if (Sprk.Bff.Api.Services.Access.SecureRootInheritance.Inherits(tablename)
                && await CallerWriteAuthorization.CheckCallerMayFileRootUnderAsync(
                        _dataverse, tablename, entitySetName, recordId, mapped.Item!, cancellationToken)
                    .ConfigureAwait(false) is { } filingRefusal)
            {
                return LogOutcome(context, tablename, recordId, RefileRefusal(tool, tablename, filingRefusal, startedAt), stopwatch);
            }

            // Task 158 (owner round 6): re-filing a work assignment or project — whether the record it will be filed under
            // is secure must be readable, or nothing is written (an unreadable flag is never "not secure"). #1630: a secure
            // matter or project reached only through an invoice or event this update sets costs AppendTo as the caller too.
            if (await _rootFiling.CheckAsync(tablename, recordId, OwnedChildWrite.WritesOf(mapped.Item!), cancellationToken,
                        OwnedChildWrite.CallerMayFileRootUnderSecure(_dataverse))
                    .ConfigureAwait(false) is { } rootRefusal)
            {
                return LogOutcome(context, tablename, recordId,
                    Error(tool, $"The update was NOT written: {rootRefusal.Reason} ({rootRefusal.RefusalCode}).",
                        rootRefusal.RefusalCode ?? ToolErrorCodes.ValidationFailed, startedAt),
                    stopwatch);
            }

            // Task 147 r1c: a write that may move a CHILD row into or out of a secure record reads, BEFORE it, whether the
            // row is isolated — so a move OUT also takes the secure record's mirrored shares off (owner round 22) and
            // releases what is filed under it, exactly as the browser re-file routes do. One implementation:
            // SecureChildReconciler.AfterRefileAsync (round 36). #2091 round 5: the one read every re-file writer makes
            // (RefileIsolationRead — once more after a fault, a timeout included).
            using var shareScope = MayRefile(tablename, mapped.Item!) ? _scopes?.CreateScope() : null;
            var children = shareScope?.ServiceProvider.GetService<Sprk.Bff.Api.Services.Access.SecureChildReconciler>();
            var wasIsolated = children is not null
                ? await Sprk.Bff.Api.Services.Access.RefileIsolationRead.BeforeWriteAsync(children, tablename, recordId, cancellationToken)
                    .ConfigureAwait(false)
                : null;

            // Ontology D-48 / #1659: the matter a communication is filed to BEFORE this write (for the Signal trigger below).
            var matterBefore = IsCommunication(tablename) && MayRefile(tablename, mapped.Item!)
                ? await ReadCommunicationMatterAsync(recordId).ConfigureAwait(false)
                : default;

            // #2799 (uac-r2): the application writer of a locked invoice-family column (checked as the caller first). Absent, a
            // write of one is unanswered and nothing is written (fail closed); a write without one never uses it.
            using var lockedScope = _scopes?.CreateScope();
            var lockedFields = lockedScope?.ServiceProvider.GetService<Spaarke.Dataverse.IFieldMappingDataverseService>();

            // Task 146 r2 (verifier item 2): a change to the records the row is FILED under is a re-file.
            var refile = await RefileIfFiledAsync(
                tool, tablename, recordId, entitySetName, primaryIdAttribute, mapped.Item!, context, startedAt, cancellationToken,
                lockedFields)
                .ConfigureAwait(false);
            if (refile.Result is { } refileResult)
            {
                return LogOutcome(context, tablename, recordId, refileResult, stopwatch);
            }

            // (#1616 / task 195: an update that writes a project's pair returned above, through ProjectMatterFiling.)
            if (!refile.Written)
            {
                // PATCH carries If-Match: * (update-only) — see IDataverseUserClient.PatchAsync. #2799: a locked invoice-family
                // column in it is checked as the caller and written as the app (a body without one: the caller's PATCH as before).
                var response = await InvoiceFamilyLockedWrite.PatchAsCallerAsync(
                    _dataverse, lockedFields, tablename, entitySetName, recordId,
                    mapped.Item!.JsonBody,
                    _logger, traceId: null,
                    cancellationToken).ConfigureAwait(false);
                if (response.Kind == InvoiceFamilyLockedWrite.CallerPatchKind.ClientFailure)
                {
                    // Privilege-denied update surfaces the USER's own access error — never escalates.
                    return LogOutcome(context, tablename, recordId, MapClientError(tool, response.ClientFailure!, startedAt), stopwatch);
                }

                if (response.Kind != InvoiceFamilyLockedWrite.CallerPatchKind.Written)
                    return LogOutcome(context, tablename, recordId, LockedWriteError(tool, response.Kind, startedAt), stopwatch);
            }

            // Task 156, owner round 8 item 1 (§6.5 path B — see the class remarks): the copies this write moved are
            // re-stamped NOW, in the same operation, after the caller's own update succeeded. A write that can move no
            // stamp reads nothing. Never thrown: a child that fails is logged and the reconciliation job repairs it; the
            // caller's update stands either way.
            var restamp = await _restamp
                .AfterWriteAsync(tablename, recordId, mapped.Item!.Columns)
                .ConfigureAwait(false);
            if (!restamp.Complete)
            {
                _logger.LogWarning(
                    "[dataverse.update_record] the core-ancestor re-stamp after the update of {Entity} {RecordId} did not finish "
                    + "(failures={Failures} truncated={Truncated}); the reconciliation job completes it within one cycle",
                    tablename, recordId, restamp.Failures.Count, restamp.Truncated);
            }

            // spaarkeai-word-add-in-r1 task 156c: after a written re-file, the row's inherited Access Permission follows its parents
            // now, as on the browser re-file routes (RefileCompletionStep). The restamper is scoped; a host without one says so.
            if (refile.Written)
            {
                using var refreshScope = _scopes?.CreateScope();
                if (refreshScope?.ServiceProvider.GetService<CoreAncestorRestamper>() is { } restamper)
                {
                    await RefileCompletionStep.RefreshInheritedAccessPermissionAsync(tablename, recordId, restamper).ConfigureAwait(false);
                }
                else
                {
                    _logger.LogError(
                        "[dataverse.update_record] re-filed {Entity} {RecordId} but no CoreAncestorRestamper is registered: its " +
                        "inherited Access Permission was NOT refreshed (the reconcile job corrects it)", tablename, recordId);
                }
            }

            // Task 147 r1c (round 36), AFTER the re-stamp (the stamps on the rows filed under it are lookups the ownership rule
            // reads): the re-filed row's mirror and task 148's pass over everything filed under it.
            // #2091 / fm 054 piece 3b: not when the reparent moved none of the row's parents (ParentsUnchanged — a clear of a link
            // that files nothing, a re-bind onto the record a column already holds): written, but no re-file, as on the route.
            if (refile.Written && refile.Resolution?.ParentsUnchanged != true && children is not null && wasIsolated is not null)
            {
                // #2143 round 7 (F1): with the caller the re-file's F3 check acted for, so the thread that follows moves on it.
                // #2159 slice 2: with the reparent's answer (its F3 permission), so a re-filed document's file release is recorded.
                await children.AfterRefileAsync(
                    tablename, recordId, wasIsolated, Sprk.Bff.Api.Services.Access.RefileThreadStep.Reconcile,
                    refile.SecureExitCaller, refile.Resolution, CancellationToken.None).ConfigureAwait(false);
            }

            // Ontology D-48 / #1659 (owner decision D-125, every server-side filing path): a communication this tool re-filed
            // is a classified-then-filed email too, so it reaches the same association-confirmed Signal trigger as the
            // filing route and the Office reconcile. Additive: runs only after the re-file was written, and never changes
            // this tool's result.
            if (refile.Written && IsCommunication(tablename))
            {
                await TriggerSignalForFiledCommunicationAsync(recordId, matterBefore).ConfigureAwait(false);
            }

            // Task 158 (owner round 6; §6.5 path B — see the class remarks): a work assignment or project the caller's own
            // update filed under a secure matter or project is secured NOW, through provisioning's own steps, for the person
            // who created it. Never thrown; an incomplete securing is reported, not hidden.
            var secured = await _rootFiling
                .SecureAfterWriteAsync(tablename, recordId, mapped.Item!.Columns, context.DecisionId.ToString("N"))
                .ConfigureAwait(false);

            // Task 142 (L1, owner Q5 + A4): an update that wrote a root's "Assigned *" column grants the new subject and
            // removes the previous one's unmodified auto access now. After the PATCH committed; never throws, never fails
            // this update (a non-root or a non-registry column is a no-op).
            await Sprk.Bff.Api.Services.ExternalAccess.AssignedAccessMaterializer.RunAfterWriteAsync(
                _scopes, tablename, recordId, mapped.Item!.Columns, grantorOid: null, _logger, cancellationToken)
                .ConfigureAwait(false);

            if (secured is { IsComplete: false })
            {
                return LogOutcome(context, tablename, recordId,
                    Error(tool,
                        $"The update was written, but record {recordId:D} is now filed under a secure record and could not be made " +
                        $"secure yet ({secured.ReasonCode}). " +
                        (secured.CompletesAutomatically
                            ? "It is retried automatically within a few minutes."
                            : "Retrying will not change that on its own, so an administrator needs to review it."),
                        secured.ReasonCode ?? ToolErrorCodes.InternalError, startedAt),
                    stopwatch);
            }

            // spaarkeai-word-add-in-r1 task 154 (review M3): a re-filed email communication whose email documents could not all be
            // re-filed with it is a failed call (the communication's change stands; it is marked for task 158's pass). Names nothing.
            if (refile.Resolution?.DocumentFilingUnfinished == true)
            {
                return LogOutcome(context, tablename, recordId,
                    Error(tool, Sprk.Bff.Api.Services.Communication.EmailDocumentFilingMirror.UnfinishedMessage,
                        Sprk.Bff.Api.Services.Communication.EmailDocumentFilingMirror.UnfinishedReasonCode, startedAt),
                    stopwatch);
            }

            return LogOutcome(context, tablename, recordId, Updated(tool, tablename, recordId, mapped.Item!, startedAt), stopwatch);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Error(tool, "dataverse.update_record was cancelled.", ToolErrorCodes.Cancelled, startedAt);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "[dataverse.update_record] failed decisionId={DecisionId}: {ErrorType}",
                context.DecisionId, ex.GetType().Name);
            return Error(tool, "dataverse.update_record failed unexpectedly.", ToolErrorCodes.InternalError, startedAt);
        }
    }

    // ── re-file (task 146 r2, verifier item 2) ─────────────────────────────────

    /// <summary>What the re-file step decided: a finished tool <c>Result</c> (a refusal or the caller's own error), or
    /// <c>Written</c> when the caller's PATCH already ran inside the re-file. Neither = an ordinary update.</summary>
    private readonly record struct RefileStep(
        ToolResult? Result, bool Written, Sprk.Bff.Api.Services.Access.SecureRemovalCaller? SecureExitCaller = null,
        RecordOwnerResolution? Resolution = null);

    /// <summary>
    /// Task 146 r2 (verifier item 2). The re-file itself is <see cref="OwnedChildWrite.RefileAsync"/> — since task 147 r1
    /// the ONE re-file core, shared with the browser re-file routes (owner round 28 item 1). This maps its outcome onto a
    /// tool result with the messages the tool has always returned.
    /// </summary>
    private async Task<RefileStep> RefileIfFiledAsync(
        AnalysisTool tool, string tablename, Guid recordId, string entitySetName, string? primaryIdAttribute,
        DataverseWriteItemMapper.MappedItem item, ChatInvocationContext context, DateTimeOffset startedAt, CancellationToken ct,
        Spaarke.Dataverse.IFieldMappingDataverseService? lockedFields)
    {
        var callerOid = Guid.TryParse(context.UserId, out var oid) && oid != Guid.Empty ? oid : (Guid?)null;
        var outcome = await OwnedChildWrite.RefileAsync(
            _dataverse, _ownership, tablename, recordId, entitySetName, primaryIdAttribute, item, callerOid, ct, _appOnlyEntities,
            _directOwner, lockedFields, _logger, renewals: _renewals)
            .ConfigureAwait(false);

        // rules-engine 408b, uac-r2 pass 1 (F1-a): a row the engine-event lock's read did not find gets the tool error a normal update of
        // that id gets: the row is read as the caller (as the index-only update above does) and its failure is the answer. A row the
        // caller can read after all keeps the lock's refusal (nothing was written either way).
        if (outcome.OwnerRefusal?.RefusalCode == Sprk.Bff.Api.Services.Rules.Execution.EngineEventRegardingLock.NotFound)
        {
            var rowRead = await _dataverse.GetAsync(
                $"{entitySetName}({recordId:D})" + (primaryIdAttribute is null ? string.Empty : $"?$select={primaryIdAttribute}"),
                ct).ConfigureAwait(false);
            if (!rowRead.IsSuccess)
                return new RefileStep(MapClientError(tool, rowRead, startedAt), false);
        }

        return outcome switch
        {
            { NotARefile: true } => default,
            { Written: true } => new RefileStep(null, true, outcome.SecureExitCaller, outcome.Resolution),
            _ => new RefileStep(RefileRefusal(tool, tablename, outcome, startedAt), false),
        };
    }

    /// <summary>
    /// UAC-r2 task 195 (#2352): an update that writes a project's ADR-024 pair — through the ONE project filing core
    /// (<see cref="ProjectMatterFiling.FileAsync"/>), shared with <c>PATCH /api/v1/child-records/sprk_project/{id}</c>. The
    /// core runs the caller checks, the secure-root gate and the secure-record rules, sends the caller's own PATCH of any other
    /// column, writes the pair as the application conditional on the version it read, reads it back, then (its after-write
    /// step) this tool's core-ancestor re-stamp, and secures inline. The task 142 "Assigned *" step follows, as after any update.
    /// </summary>
    private async Task<ToolResult> FileProjectAsync(
        AnalysisTool tool, ChatInvocationContext context, string tablename, Guid recordId,
        DataverseWriteItemMapper.MappedItem item, DateTimeOffset startedAt, CancellationToken ct)
    {
        using var scope = _scopes?.CreateScope();
        var outcome = await ProjectMatterFiling.FileAsync(
                _dataverse, scope?.ServiceProvider.GetService<Spaarke.Dataverse.IFieldMappingDataverseService>(), _rootFiling,
                recordId, item, _logger, context.DecisionId.ToString("N"), ct,
                // A chat update that names a matter is the user's explicit request to file (or move) the project there.
                move: true,
                afterWrite: async () =>
                {
                    var restamp = await _restamp.AfterWriteAsync(tablename, recordId, item.Columns).ConfigureAwait(false);
                    if (!restamp.Complete)
                    {
                        _logger.LogWarning(
                            "[dataverse.update_record] the core-ancestor re-stamp after the update of {Entity} {RecordId} did not finish "
                            + "(failures={Failures} truncated={Truncated}); the reconciliation job completes it within one cycle",
                            tablename, recordId, restamp.Failures.Count, restamp.Truncated);
                    }
                })
            .ConfigureAwait(false);

        if (!outcome.Wrote)
        {
            return outcome switch
            {
                { Kind: ProjectMatterFiling.OutcomeKind.ClientFailure, ClientFailure: { } failure } => MapClientError(tool, failure, startedAt),
                { Kind: ProjectMatterFiling.OutcomeKind.NotFound or ProjectMatterFiling.OutcomeKind.Denied } =>
                    Error(tool, outcome.Detail ?? "You do not have permission to change what this project is filed under.",
                        DataverseUserClientErrorCodes.AccessDenied, startedAt),
                { Kind: ProjectMatterFiling.OutcomeKind.Refused, Refusal: { } refusal } =>
                    Error(tool, $"The update was NOT written: {refusal.Reason} ({refusal.RefusalCode}).",
                        refusal.RefusalCode ?? ToolErrorCodes.ValidationFailed, startedAt),
                { Kind: ProjectMatterFiling.OutcomeKind.NotAMatter } =>
                    Error(tool, $"The update was NOT written: {outcome.Detail}", ProjectMatterFiling.NotAMatterCode, startedAt),
                { Kind: ProjectMatterFiling.OutcomeKind.SecureMatter } =>
                    Error(tool, $"The update was NOT written: {outcome.Detail}", ProjectMatterFiling.SecureMatterCode, startedAt),
                { Kind: ProjectMatterFiling.OutcomeKind.Conflict } =>
                    Error(tool, outcome.Detail!, ProjectMatterFiling.ChangedConcurrentlyCode, startedAt),
                { Kind: ProjectMatterFiling.OutcomeKind.Invalid } =>
                    Error(tool, $"The update was NOT written: {outcome.Detail}", ToolErrorCodes.ValidationFailed, startedAt),
                // F3: after the caller's own PATCH of the other columns, the detail says those were saved.
                { OtherColumnsSaved: true } =>
                    Error(tool, outcome.Detail!, DataverseUserClientErrorCodes.ServiceError, startedAt),
                _ => Error(tool, $"The update was NOT written: {outcome.Detail}", DataverseUserClientErrorCodes.ServiceError, startedAt),
            };
        }

        // Task 142 (L1, owner Q5 + A4): an "Assigned *" column the caller's own PATCH wrote (never throws, never fails this).
        await Sprk.Bff.Api.Services.ExternalAccess.AssignedAccessMaterializer.RunAfterWriteAsync(
            _scopes, tablename, recordId, item.Columns, grantorOid: null, _logger, ct)
            .ConfigureAwait(false);

        if (outcome.Secured is { IsComplete: false } secured)
        {
            return Error(tool,
                $"The update was written, but record {recordId:D} is now filed under a secure record and could not be made " +
                $"secure yet ({secured.ReasonCode}). " +
                (secured.CompletesAutomatically
                    ? "It is retried automatically within a few minutes."
                    : "Retrying will not change that on its own, so an administrator needs to review it."),
                secured.ReasonCode ?? ToolErrorCodes.InternalError, startedAt);
        }

        return Updated(tool, tablename, recordId, item, startedAt);
    }

    /// <summary>Review R2: the success result for an update whose only columns were the search index, which the server sets (FR-38) —
    /// nothing was written, and the model is told why.</summary>
    private ToolResult NothingToWrite(AnalysisTool tool, string tablename, Guid recordId, DateTimeOffset startedAt) =>
        ToolResult.Ok(
            HandlerId, tool.Id, tool.Name,
            data: new
            {
                tool = DataverseToolNames.UpdateRecord,
                tablename,
                recordId = recordId.ToString("D"),
                path = DataverseRecordCitations.RecordPath(tablename, recordId),
                columnsUpdated = Array.Empty<string>(),
                columnCount = 0
            },
            summary: $"Nothing to update on record {recordId:D} in '{tablename}': the search index is set by the server, so it was left as it is.",
            confidence: 1.0,
            execution: Timed(startedAt));

    /// <summary>The tool's success result for an update that was written.</summary>
    private ToolResult Updated(
        AnalysisTool tool, string tablename, Guid recordId, DataverseWriteItemMapper.MappedItem item, DateTimeOffset startedAt) =>
        ToolResult.Ok(
            HandlerId, tool.Id, tool.Name,
            data: new
            {
                tool = DataverseToolNames.UpdateRecord,
                tablename,
                recordId = recordId.ToString("D"),
                path = DataverseRecordCitations.RecordPath(tablename, recordId),
                columnsUpdated = item.Columns,
                columnCount = item.Columns.Count
            },
            summary: $"Updated {item.Columns.Count} column(s) on record {recordId:D} in '{tablename}' (under the calling user's permissions).",
            confidence: 1.0,
            execution: Timed(startedAt)) with
        {
            Metadata = new Dictionary<string, object?>
            {
                [ToolResultMetadataKeys.Citations] = new[] { DataverseRecordCitations.ForRecord(tablename, recordId) },
                // R4-6/R4-3 (2026-07-07): user-facing outcome + record reference for the
                // gate-resume transcript message and its clickable MDA link.
                [ToolResultMetadataKeys.UserSummary] =
                    $"Record updated in '{tablename}' ({item.Columns.Count} column(s) changed).",
                [ToolResultMetadataKeys.CreatedRecord] = new ToolCreatedRecord(tablename, recordId)
            }
        };

    /// <summary>
    /// Ontology D-48 / #1659 (owner decision D-125): after this tool re-filed a communication, queues the matter's Signal
    /// re-evaluation when the communication is classified and on a matter — the one check the filing route and the Office
    /// reconcile call (<see cref="Sprk.Bff.Api.Services.Signals.FiledCommunicationSignalTrigger"/>). Both services come from a
    /// fresh scope (same as the re-file's other scoped services); absent either, nothing happens. Never throws and never
    /// changes the tool's result: the re-file is already written and the nightly pass remains the backstop.
    /// </summary>
    private async Task TriggerSignalForFiledCommunicationAsync(
        Guid communicationId, Sprk.Bff.Api.Services.Signals.FiledCommunicationSignalTrigger.MatterBefore matterBefore)
    {
        try
        {
            using var scope = _scopes?.CreateScope();
            var provider = scope?.ServiceProvider;
            var entities = provider?.GetService<Spaarke.Dataverse.IGenericEntityService>();
            if (entities is null)
                return;

            await Sprk.Bff.Api.Services.Signals.FiledCommunicationSignalTrigger
                .EnqueueIfClassifiedOnMatterAsync(
                    entities, provider!.GetService<Sprk.Bff.Api.Services.Signals.SignalEvaluationTrigger>(),
                    communicationId, _logger, matterBefore)
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(Sprk.Bff.Api.Services.Signals.SignalTriggerEvents.FilingReadFailed, ex,
                "[dataverse.update_record] could not queue the Signal trigger for re-filed communication {CommunicationId}; " +
                "the nightly pass will pick it up ({ExceptionType}).",
                communicationId, ex.GetType().Name);
        }
    }

    /// <summary>The matter a communication is filed to before this tool's write (bounded app-only read; unknown when it
    /// cannot be read or no trigger is registered). Never throws.</summary>
    private async Task<Sprk.Bff.Api.Services.Signals.FiledCommunicationSignalTrigger.MatterBefore> ReadCommunicationMatterAsync(
        Guid communicationId)
    {
        try
        {
            using var scope = _scopes?.CreateScope();
            var entities = scope?.ServiceProvider.GetService<Spaarke.Dataverse.IGenericEntityService>();
            return entities is null
                ? default
                : await Sprk.Bff.Api.Services.Signals.FiledCommunicationSignalTrigger
                    .ReadMatterAsync(
                        entities, scope!.ServiceProvider.GetService<Sprk.Bff.Api.Services.Signals.SignalEvaluationTrigger>(),
                        communicationId, _logger)
                    .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(Sprk.Bff.Api.Services.Signals.SignalTriggerEvents.FilingReadFailed, ex,
                "[dataverse.update_record] could not read the matter of communication {CommunicationId} before the update; " +
                "the Signal trigger will queue its current matter only ({ExceptionType}).",
                communicationId, ex.GetType().Name);
            return default;
        }
    }

    private static bool IsCommunication(string tablename) =>
        string.Equals(tablename, "sprk_communication", StringComparison.OrdinalIgnoreCase);

    private static bool IsDocument(string tablename) =>
        string.Equals(tablename, "sprk_document", StringComparison.OrdinalIgnoreCase);

    // ── email documents (spaarkeai-word-add-in-r1 task 156c) ─────────────────────

    /// <summary>
    /// Task 156c: THE email-document write gate (<see cref="Sprk.Bff.Api.Services.Communication.EmailDocumentWriteGate"/>) for an
    /// update of document <paramref name="documentId"/>. <see langword="null"/>: the tool's own path goes on (no link column, or a
    /// document that keeps its own re-file). Otherwise the finished result, with nothing written unless the delegated re-file wrote.
    /// </summary>
    /// <remarks>
    /// <para><b>Decisions</b>, as <c>PUT /api/v1/documents/{id}</c> takes them (<see cref="Sprk.Bff.Api.Api.DocumentPutEmailRefile"/>):
    /// an identity link is refused (a parent document only after the caller's AppendTo on it, uac-r2 condition 4); a write the gate
    /// cannot read as one re-file of C, and an unfile of C, are refused as a record the update names that is not available; a re-file
    /// with other columns is refused; otherwise THE delegated re-file (<see cref="Sprk.Bff.Api.Api.DocumentPutEmailRefile.DelegateToCommunicationAsync"/>):
    /// G1 as the caller before any write, C moved through the filing route's handler, C confirmed when it was not (owner D1).</para>
    /// <para><b>Words.</b> No result names C, its noun or its id: a C-side refusal reads as the refusal of the record the update
    /// files the document under (the tool's AppendTo denial), and a re-file written but not finished (G4) is the tool's unfinished
    /// failure. A host with no gate, or no request to act in, refuses a link-column change (fail closed).</para>
    /// </remarks>
    private async Task<ToolResult?> GateDocumentWriteAsync(
        AnalysisTool tool, Guid documentId, string entitySetName, string? primaryIdAttribute, DataverseWriteItemMapper.MappedItem item,
        DateTimeOffset startedAt, CancellationToken ct)
    {
        // Keyed by the NORMALIZED column (task 156 review). The mapper already refuses a column named twice (MapCoreAsync); a
        // duplicate that reached here anyway is refused, never decided on one of its two values.
        var changes = new Dictionary<string, Microsoft.Xrm.Sdk.EntityReference?>(StringComparer.OrdinalIgnoreCase);
        var duplicate = false;
        foreach (var column in item.Columns)
            duplicate |= !Sprk.Bff.Api.Services.Communication.EmailDocumentWriteGate.TryAddChange(changes, column, null);
        foreach (var lookup in item.Lookups)
        {
            changes[Sprk.Bff.Api.Services.Access.SecureRootInheritance.NormalizeColumn(lookup.Column)] =
                new Microsoft.Xrm.Sdk.EntityReference(lookup.RelatedTable, lookup.RecordId);
        }

        if (!changes.Keys.Any(Sprk.Bff.Api.Services.Communication.EmailDocumentWriteGate.TriggerColumns.Contains))
            return null;

        if (duplicate)
        {
            _logger.LogWarning("[dataverse.update_record] document {DocumentId}: the item names a column twice; refused", documentId);
            return Error(tool, Sprk.Bff.Api.Services.RecordCreation.RecordCreationService.NotAvailableToFileUnder,
                DataverseUserClientErrorCodes.AccessDenied, startedAt);
        }

        // The row is read AS THE CALLER before the gate reads anything app-only: a document the caller cannot see gets the error a
        // normal update of that id gets (their own), never an answer about what the document is or what it is linked to.
        var rowRead = await _dataverse.GetAsync(
            $"{entitySetName}({documentId:D})" + (primaryIdAttribute is null ? string.Empty : $"?$select={primaryIdAttribute}"), ct)
            .ConfigureAwait(false);
        if (!rowRead.IsSuccess)
            return MapClientError(tool, rowRead, startedAt);

        var request = _requests?.HttpContext;
        using var scope = request is null ? _scopes?.CreateScope() : null;
        var services = request?.RequestServices ?? scope?.ServiceProvider;
        if (services?.GetService<Sprk.Bff.Api.Services.Communication.EmailDocumentWriteGate>() is not { } gate)
        {
            _logger.LogError(
                "[dataverse.update_record] no email-document write gate is registered: a change to the links of document {DocumentId} " +
                "is refused (fail closed)", documentId);
            return Error(tool, Sprk.Bff.Api.Services.RecordCreation.RecordCreationService.NotAvailableToFileUnder,
                DataverseUserClientErrorCodes.AccessDenied, startedAt);
        }

        // Uac-r2 condition 4 (and review A3, 2026-12-15): a parent-document change asks the caller's AppendTo on the new parent
        // FIRST, before the gate reads anything app-only. A parent the caller may not file under answers with the denial an ordinary
        // re-file under it gets, and the gate is never asked: its reads differ for an email archive, an ordinary document and a
        // missing row, so asking it would tell them apart.
        if (item.Lookups.FirstOrDefault(l => string.Equals(
                Sprk.Bff.Api.Services.Access.SecureRootInheritance.NormalizeColumn(l.Column),
                Sprk.Bff.Api.Services.Communication.EmailDocumentCommunicationLink.ParentDocumentColumn,
                StringComparison.OrdinalIgnoreCase)) is { } parent)
        {
            var me = await CallerWriteAuthorization.WhoAmIAsync(_dataverse, ct).ConfigureAwait(false);
            if (me.Failure is { } whoAmIFailure)
                return MapClientError(tool, whoAmIFailure, startedAt);
            var appendTo = await CallerWriteAuthorization.CheckCallerMayAppendToAsync(_dataverse, me.SystemUserId, [parent], ct)
                .ConfigureAwait(false);
            if (appendTo.Denied is { } hidden)
                return Error(tool, hidden, DataverseUserClientErrorCodes.AccessDenied, startedAt);
        }

        // Task 156 review: the source type's new value, as the body the tool sends carries it (the gate refuses one not given).
        var sourceType = default(Sprk.Bff.Api.Services.Communication.EmailDocumentSourceTypeWrite);
        if (changes.ContainsKey(Sprk.Bff.Api.Services.Communication.EmailDocumentClassifier.SourceTypeColumn))
        {
            using var body = System.Text.Json.JsonDocument.Parse(item.JsonBody);
            if (body.RootElement.TryGetProperty(Sprk.Bff.Api.Services.Communication.EmailDocumentClassifier.SourceTypeColumn, out var sent))
                sourceType = new Sprk.Bff.Api.Services.Communication.EmailDocumentSourceTypeWrite(sent.Clone());
        }

        var decision = await gate.DecideAsync(documentId, changes, ct, sourceType).ConfigureAwait(false);
        switch (decision.Decision)
        {
            case Sprk.Bff.Api.Services.Communication.EmailDocumentWriteDecision.Unchanged:
            case Sprk.Bff.Api.Services.Communication.EmailDocumentWriteDecision.OwnRefile:
                return null;

            case Sprk.Bff.Api.Services.Communication.EmailDocumentWriteDecision.RefuseIdentityLink:
                // A parent document the caller may not file under was answered above, before the gate.
                _logger.LogWarning("[dataverse.update_record] document {DocumentId}: the item names the identity link {Column} ({Refusal}); refused",
                    documentId, decision.Column, decision.Refusal);
                return Error(tool, IdentityLinkMessage(decision.Column!),
                    Sprk.Bff.Api.Api.DocumentPutEmailRefile.IdentityLinkRefusedReasonCode, startedAt);

            case Sprk.Bff.Api.Services.Communication.EmailDocumentWriteDecision.DelegateToCommunication
                when decision is { CommunicationId: { } communicationId, Move: { Unfiles: false, Target: { } target } move }
                     && request is not null:
                if (changes.Keys.Any(c => !Sprk.Bff.Api.Services.Communication.EmailDocumentWriteGate.TriggerColumns.Contains(
                        Sprk.Bff.Api.Services.Access.SecureRootInheritance.NormalizeColumn(c))))
                {
                    return Error(tool, "The update was NOT written: " + Sprk.Bff.Api.Api.DocumentPutEmailRefile.MixedChangeDetail,
                        ToolErrorCodes.ValidationFailed, startedAt);
                }

                var delegated = await Sprk.Bff.Api.Api.DocumentPutEmailRefile.DelegateToCommunicationAsync(
                    documentId, communicationId, move, decision.CommunicationConfirmed, changes, request, _ownership,
                    services.GetRequiredService<CoreAncestorRestamper>(),
                    services.GetRequiredService<Sprk.Bff.Api.Services.Access.SecureChildReconciler>(),
                    services.GetRequiredService<Spaarke.Core.Auth.AuthorizationService>(),
                    services.GetRequiredService<Sprk.Bff.Api.Infrastructure.ExternalAccess.CallerRecordAccessProbe>(),
                    _logger, ct).ConfigureAwait(false);
                return delegated.Kind switch
                {
                    Sprk.Bff.Api.Api.DocumentPutEmailRefile.DelegationKind.Done => Updated(tool, "sprk_document", documentId, item, startedAt),
                    Sprk.Bff.Api.Api.DocumentPutEmailRefile.DelegationKind.Denied => TargetDenied(tool, target, startedAt),
                    Sprk.Bff.Api.Api.DocumentPutEmailRefile.DelegationKind.CommunicationSide =>
                        CommunicationSideResult(tool, target, delegated.CommunicationSide!, startedAt),
                    _ => DelegationUnfinished(tool, startedAt),
                };

            default:
                // Refuse, an unfile of C, or a delegation with no request to act in: nothing written.
                _logger.LogWarning(
                    "[dataverse.update_record] document {DocumentId}: the update cannot be read as one re-file of communication " +
                    "{CommunicationId} ({Decision}, {Refusal}, unfiles={Unfiles}, request={HasRequest}); refused",
                    documentId, decision.CommunicationId, decision.Decision, decision.Refusal, decision.Move?.Unfiles, request is not null);
                return Error(tool, Sprk.Bff.Api.Services.RecordCreation.RecordCreationService.NotAvailableToFileUnder,
                    DataverseUserClientErrorCodes.AccessDenied, startedAt);
        }
    }

    /// <summary>Task 156c: the identity-link refusal (names the column only).</summary>
    private static string IdentityLinkMessage(string column) =>
        $"The update was NOT written: a document's email links are set only by the server. Remove '{column}' from the item and do NOT " +
        $"retry it ({Sprk.Bff.Api.Api.DocumentPutEmailRefile.IdentityLinkRefusedReasonCode}).";

    /// <summary>Task 156c (uac-r2 Q3): a refusal of the delegated re-file, in the words the tool's AppendTo check uses for the record
    /// the update files the document under (<see cref="CallerWriteAuthorization.CheckCallerMayAppendToAsync"/>): it never tells a
    /// refusal about C from a refusal about that record.</summary>
    private ToolResult TargetDenied(AnalysisTool tool, Microsoft.Xrm.Sdk.EntityReference target, DateTimeOffset startedAt) =>
        Error(tool, $"You do not have permission to file this record under the {target.LogicalName} it names.",
            DataverseUserClientErrorCodes.AccessDenied, startedAt);

    /// <summary>Task 156c (uac-r2 Q3): C's re-file answer by KIND (never by reading its words): a written-but-unfinished one is the
    /// unfinished failure; a refusal reads as the record's denial; a 400 and a 503 have fixed words; anything else is the tool's
    /// unexpected failure. None names C.</summary>
    private ToolResult CommunicationSideResult(
        AnalysisTool tool, Microsoft.Xrm.Sdk.EntityReference target, IResult result, DateTimeOffset startedAt)
    {
        if (Sprk.Bff.Api.Api.DocumentPutEmailRefile.IsWrittenButUnfinished(result))
            return DelegationUnfinished(tool, startedAt);

        return Sprk.Bff.Api.Api.DocumentPutEmailRefile.StatusOf(result) switch
        {
            StatusCodes.Status403Forbidden or StatusCodes.Status404NotFound or StatusCodes.Status409Conflict =>
                TargetDenied(tool, target, startedAt),
            StatusCodes.Status400BadRequest => Error(tool,
                "The update was NOT written: " + Sprk.Bff.Api.Api.DocumentPutEmailRefile.InvalidRefileDetail,
                ToolErrorCodes.ValidationFailed, startedAt),
            StatusCodes.Status503ServiceUnavailable => Error(tool,
                "The update was NOT written: the document could not be filed now. Nothing was saved; try again.",
                DataverseUserClientErrorCodes.ServiceError, startedAt),
            _ => Error(tool, "dataverse.update_record failed unexpectedly.", ToolErrorCodes.InternalError, startedAt),
        };
    }

    /// <summary>Task 156c (G4): the delegated re-file was written but is not finished; names no record.</summary>
    private ToolResult DelegationUnfinished(AnalysisTool tool, DateTimeOffset startedAt) =>
        Error(tool, Sprk.Bff.Api.Api.DocumentPutEmailRefile.UnfinishedDetail,
            Sprk.Bff.Api.Services.Communication.EmailDocumentFilingMirror.UnfinishedReasonCode, startedAt);

    /// <summary>The tool result for a re-file the core refused (nothing was written).</summary>
    private ToolResult RefileRefusal(
        AnalysisTool tool, string tablename, OwnedChildWrite.RefileOutcome outcome, DateTimeOffset startedAt) =>
        outcome switch
        {
            { ClientFailure: { } failure } => MapClientError(tool, failure, startedAt),
            { Invalid: { } invalid } => Error(tool, $"The update was NOT written: {invalid}", ToolErrorCodes.ValidationFailed, startedAt),
            // ebilling-r1 FR-05 (ISS-010): the invoice-family guard, run by the re-file core — its stable code.
            { InvoiceFamilyRefusal: { } family } => Error(tool, $"The update was NOT written: {family.Reason} ({family.RefusalCode}).",
                family.RefusalCode ?? ToolErrorCodes.ValidationFailed, startedAt),
            { LockedWrite: { } locked } => LockedWriteError(tool, locked, startedAt),
            { Denied: { } denied } => Error(tool, denied, DataverseUserClientErrorCodes.AccessDenied, startedAt),
            { SecureFilingRefused: { } owner } => Error(tool,
                $"A '{tablename}' record cannot be filed under a secure record from chat; the update was NOT written" +
                (owner.IsRefused ? $" ({owner.RefusalCode})." : ".") + " Change it from the record itself.",
                owner.RefusalCode ?? ToolErrorCodes.ValidationFailed, startedAt),
            // F3 (owner round 10 item 7): the caller may not move the row out of a secure root — the unsecure endpoint's
            // message and reason code, not an owner refusal.
            { Forbidden: { } forbidden } => Error(tool,
                $"The update was NOT written. {forbidden.Reason}",
                forbidden.RefusalCode ?? DataverseUserClientErrorCodes.AccessDenied, startedAt),
            // rules-engine 408b, uac-r2 pass 1 (F1-b): the engine-event lock and the private-message guard are no owner question, so
            // their refusals are worded as what they are: the reason and the code, never "the record's owner could not be decided".
            { OwnerRefusal: { RefusalCode: { } code } refused } when IsRowRuleRefusal(code) => Error(tool,
                $"The update was NOT written: {refused.Reason} ({code}).", code, startedAt),
            { OwnerRefusal: { } refused } => Error(tool,
                $"The update was NOT written: the record's owner could not be decided — {refused.Reason} ({refused.RefusalCode}).",
                refused.RefusalCode ?? ToolErrorCodes.ValidationFailed, startedAt),
            _ => throw new InvalidOperationException("A re-file outcome with no decision."),
        };

    /// <summary>
    /// rules-engine 408b, uac-r2 pass 1 (F1-b): whether a re-file core refusal is a row rule's, not an owner decision's: the engine-event
    /// lock (every code extending <see cref="Sprk.Bff.Api.Services.Rules.Execution.EngineEventRegardingLock.LockedReasonCode"/>), the
    /// renewal-task check (task 405b, <see cref="Sprk.Bff.Api.Services.Rules.Execution.RenewalTaskCloseGuard"/>) or the
    /// private-message guard (<see cref="RecordOwnerRefusal.PrivateMessageNotFileable"/>, its unavailable code).
    /// </summary>
    private static bool IsRowRuleRefusal(string code) =>
        code.StartsWith(Sprk.Bff.Api.Services.Rules.Execution.EngineEventRegardingLock.LockedReasonCode, StringComparison.Ordinal)
        || code.StartsWith(Sprk.Bff.Api.Services.Rules.Execution.RenewalTaskCloseGuard.UseClosureRouteCode, StringComparison.Ordinal)
        || code == RecordOwnerRefusal.PrivateMessageNotFileable
        || code == Sprk.Bff.Api.Services.Communication.Access.PrivateMessageWriteGuard.CheckUnavailable;

    /// <summary>
    /// #2799 (uac-r2): a locked invoice-family column the caller's update wrote, in this tool's words. Denied (one answer for a
    /// record they may not use and one that does not exist) is the tool's access-denied error; an unanswered check is the
    /// invoice-family "could not be read" code; nothing is written on either. Partly saved (K-1) is a service error with fixed
    /// text.
    /// </summary>
    private ToolResult LockedWriteError(AnalysisTool tool, InvoiceFamilyLockedWrite.CallerPatchKind kind, DateTimeOffset startedAt) =>
        kind switch
        {
            InvoiceFamilyLockedWrite.CallerPatchKind.Denied => Error(tool,
                "The update was NOT written: you do not have permission to change what this record is filed under.",
                DataverseUserClientErrorCodes.AccessDenied, startedAt),
            InvoiceFamilyLockedWrite.CallerPatchKind.PartlySaved => Error(tool,
                InvoiceFamilyLockedWrite.PartlySavedMessage, DataverseUserClientErrorCodes.ServiceError, startedAt),
            _ => Error(tool,
                $"The update was NOT written: whether you may change what this record is filed under could not be checked ({InvoiceFamilyCoreRecordGuard.ReadFailedCode}).",
                InvoiceFamilyCoreRecordGuard.ReadFailedCode, startedAt),
        };

    // ── helpers ───────────────────────────────────────────────────────────────

    /// <summary>
    /// Task 147 r1c: whether the update could be a RE-FILE of a child row (a set or cleared lookup on a reparentable child
    /// table) — the case <see cref="OwnedChildWrite.RefileAsync"/> decides, and the only one worth the pre-write isolation read.
    /// The ONE predicate every re-file writer shares (<see cref="Sprk.Bff.Api.Services.Dataverse.RecordReparent.MayRefile(string, IEnumerable{string}, IEnumerable{string})"/>, #2091 round 3).
    /// </summary>
    private static bool MayRefile(string tablename, DataverseWriteItemMapper.MappedItem item) =>
        Sprk.Bff.Api.Services.Dataverse.RecordReparent.MayRefile(
            tablename, item.Lookups.Select(l => l.RelatedTable), item.ClearedColumns);

    private ToolResult LogOutcome(ChatInvocationContext context, string tablename, Guid recordId, ToolResult result, Stopwatch stopwatch)
    {
        stopwatch.Stop();
        // ADR-015 / NFR-07: entity + record id + outcome + duration + deterministic IDs only.
        _logger.LogInformation(
            "[dataverse.update_record][ADR-015] entity={Entity} recordId={RecordId} outcome={Outcome} decisionId={DecisionId} durationMs={DurationMs}",
            tablename, recordId, result.Success ? "ok" : result.ErrorCode, context.DecisionId, stopwatch.ElapsedMilliseconds);
        return result;
    }

    /// <summary>
    /// Task 234: the browser route's inquiry refusal (<see cref="Sprk.Bff.Api.Api.ChildRecordEndpoints.InquiryTodoCloseRefusalAsync"/>)
    /// in this tool's words — its own detail and reason code (409 <c>inquiry.disposition_required</c>, or 503
    /// <c>child_record.inquiry_check_unavailable</c> when the check could not be made). Nothing was written either way.
    /// </summary>
    private ToolResult InquiryTodoCloseRefused(AnalysisTool tool, IResult refusal, DateTimeOffset startedAt)
    {
        var (code, message) = InquiryTodoCloseRefusal(refusal);
        return Error(tool, message, code, startedAt);
    }

    /// <summary>The reason code and words of the guard's refusal: the same on both legs of the chat tool.</summary>
    private static (string Code, string Message) InquiryTodoCloseRefusal(IResult refusal)
    {
        var problem = (refusal as Microsoft.AspNetCore.Http.HttpResults.ProblemHttpResult)?.ProblemDetails;
        var code = problem?.Extensions.TryGetValue("reasonCode", out var c) == true && c is string reason
            ? reason
            : DecisionCommitReasons.InquiryDispositionRequired;
        var detail = problem?.Detail ?? Sprk.Bff.Api.Api.ChildRecordEndpoints.InquiryDispositionRequiredDetail;
        var message = code == DecisionCommitReasons.InquiryDispositionRequired
            ? $"The update was NOT written: record the outcome on the inquiry first. {detail} Do NOT retry this update ({code})."
            : $"The update was NOT written: {detail} ({code}).";
        return (code, message);
    }

    private ToolResult MapClientError(AnalysisTool tool, DataverseUserResponse response, DateTimeOffset startedAt) =>
        ToolResult.Error(
            HandlerId, tool.Id, tool.Name,
            response.ErrorMessage ?? "Dataverse request failed.",
            response.ErrorCode,
            Timed(startedAt));

    private ToolResult Error(AnalysisTool tool, string message, string code, DateTimeOffset startedAt) =>
        ToolResult.Error(HandlerId, tool.Id, tool.Name, message, code, Timed(startedAt));

    private static ToolExecutionMetadata Timed(DateTimeOffset startedAt) =>
        new() { StartedAt = startedAt, CompletedAt = DateTimeOffset.UtcNow };

    internal static bool TryParseArgs(string? argsJson, out string tablename, out Guid recordId, out JsonElement item, out string? error)
    {
        tablename = string.Empty;
        recordId = Guid.Empty;
        item = default;
        error = null;

        if (string.IsNullOrWhiteSpace(argsJson))
        {
            error = "Tool arguments JSON is required (expected { \"tablename\": \"…\", \"recordId\": \"…\", \"item\": { … } }).";
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(argsJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                error = "Tool arguments must be a JSON object.";
                return false;
            }

            if (!doc.RootElement.TryGetProperty("tablename", out var tableProp) ||
                tableProp.ValueKind != JsonValueKind.String ||
                string.IsNullOrWhiteSpace(tableProp.GetString()))
            {
                error = "Tool arguments must include a non-empty 'tablename' string (the table's logical name).";
                return false;
            }
            tablename = tableProp.GetString()!.Trim().ToLowerInvariant();
            if (!LogicalNameRegex().IsMatch(tablename))
            {
                error = $"'{tablename}' is not a valid table logical name.";
                return false;
            }

            if (!doc.RootElement.TryGetProperty("recordId", out var idProp) ||
                idProp.ValueKind != JsonValueKind.String ||
                !Guid.TryParse(idProp.GetString(), out recordId))
            {
                error = "Tool arguments must include a 'recordId' GUID.";
                return false;
            }

            if (!doc.RootElement.TryGetProperty("item", out var itemProp) || itemProp.ValueKind != JsonValueKind.Object)
            {
                error = "Tool arguments must include an 'item' object of column logical names to values.";
                return false;
            }
            item = itemProp.Clone();
            return true;
        }
        catch (JsonException ex)
        {
            error = $"Tool arguments JSON is malformed: {ex.Message}";
            return false;
        }
    }

    private static string? GetString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
}
