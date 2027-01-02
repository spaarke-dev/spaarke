using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Sprk.Bff.Api.Services.Ai.Handlers.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.Exceptions;

namespace Sprk.Bff.Api.Services.Ai.Handlers;

/// <summary>
/// Chat-side typed handler for the <c>email.draft</c> tool — creates a Spaarke
/// <c>sprk_communication</c> DRAFT record for user review in the Communication (Email)
/// service (spaarke-ai-architecture-redesign-r1 task 041, FR-P3-02).
/// </summary>
/// <remarks>
/// <para>
/// <b>Delegation contract (spec FR-P3-02 owner clarification)</b>: the draft is a record in
/// Spaarke's OWN Communication (Email) service — explicitly NOT an Outlook draft. The record
/// uses the same <c>sprk_communication</c> column contract that
/// <c>Services/Communication/CommunicationService</c> writes (name / subject / body / to / cc /
/// type / direction / bodyformat / regarding association), so the Communication UI treats it as
/// a first-class draft. Sending remains USER-INITIATED through the Communication service (which
/// sends via Graph); this handler performs no Graph call of any kind.
/// </para>
/// <para>
/// <b>DRAFT-ONLY invariant (server-pinned)</b>: <c>statuscode</c> is hardcoded to
/// <c>Draft (1)</c> and <c>statecode</c> to <c>Active (0)</c> INSIDE this handler — the model's
/// arguments carry no status vocabulary, and the closed argument parser ignores everything
/// outside the declared schema, so no prompt content can produce a sent/queued communication.
/// Assistant-initiated send is the named FR-P4-07 deferral.
/// </para>
/// <para>
/// <b>SIDE-EFFECT tool (communicate)</b>: the <c>sprk_analysistool</c> row declares
/// <c>sprk_sideeffectclass = Communicate (100000002)</c>. The ONE confirmation gate
/// (<c>SideEffectGateAIFunction</c>, FR-P2-02) suspends/resumes this tool BY THAT DECLARED
/// CLASS — deliberately, NO gating or confirmation logic lives in this class; when invoked,
/// it executes. (Never gate by tool-name lists — ADR-039.)
/// </para>
/// <para>
/// <b>User-OBO (spec MUST rule)</b>: the record is created through
/// <see cref="IDataverseUserClient"/> under the CALLING USER's exchanged token — a user who
/// cannot create communications fails with their own access error (same posture as the task-009
/// dataverse.* write handlers).
/// </para>
/// <para>
/// <b>The User-OBO rule is AMENDED for this create — owner round 7 item 3 (2026-10-02), CLAUDE.md §6.5 path B</b>
/// (unified-access-control-r2 task 146; it supersedes the r2 path-A exception and is recorded in
/// spaarke-ai-architecture-redesign-r1's spec and the task 146 note §13): the G5 pattern. A draft FILED under a project,
/// matter or work assignment (its regarding, or the FR-26 stamp of one) is checked AS THE CALLER (Create/Append, AppendTo
/// on every record named), then created by the APPLICATION owned by the team
/// <see cref="Sprk.Bff.Api.Services.Dataverse.IRecordOwnershipResolver"/> names — the named Secure team for a secure
/// one — with the drafting user recorded in the "for" column, the sender (<c>sprk_sentby</c>; Created By is then the
/// application). See <see cref="OwnedChildWrite"/>. An UNFILED draft keeps its creator — the resolver's own answer for
/// an unfiled communication (escalation E1: the per-user master thread keys on the owning user, and a team-owned draft
/// would show one person's unsent email to their whole business unit), so it is still created as the user.
/// </para>
/// <para>
/// <b>Ledger grounding (ADR-039/ADR-040)</b>: <c>source_refs</c> carries the addressable
/// ledger keys (<c>{bindingId}@t{n}</c>) and/or record citation paths the draft was composed
/// from (e.g. the draft-correspondence capability output and the matter created earlier in the
/// session). They are identifiers only (NFR-07-safe), echoed on the tool result and recorded on
/// the turn's ToolChain by the loop contract, and denormalized onto the record's
/// <c>sprk_regardingrecordid</c>/association fields where a regarding target is supplied.
/// </para>
/// <para>
/// <b>§11 Component Justification</b>: (1) <i>Existing</i> — <c>dataverse.create_record</c> can
/// insert arbitrary rows, but it would require the model to know the sprk_communication column
/// contract free-form, would gate as generic <c>write</c> rather than <c>communicate</c>, and —
/// decisive — could not server-pin the DRAFT-ONLY invariant (a steered model could set
/// <c>statuscode = Send</c>). (2) <i>Extension</i> — teaching create_record communication
/// defaults would smuggle per-capability branching into the frozen GA-contract generic tool
/// (the r7 anti-pattern ADR-039 deletes). (3) <i>Cost of doing nothing</i> — FR-P3-02's G-P3
/// step ("client-letter draft in the Communication service") has no executor, and the
/// communicate side-effect class has no first consumer proving the gate's communicate leg.
/// </para>
/// <para>
/// <b>ADR-015 / NFR-07</b>: telemetry carries recipient/source-ref COUNTS, outcome, duration,
/// and the created record id — never subject/body text or email addresses.
/// </para>
/// </remarks>
internal sealed class EmailDraftToolHandler : IToolHandler
{
    private const string HandlerIdValue = nameof(EmailDraftToolHandler);

    // ── multi-row method dispatch (spaarkeai-assistant-enhancements-r3 task 023, FR-09) ──
    // Four sprk_analysistool rows point at sprk_handlerclass = EmailDraftToolHandler; each row's
    // sprk_configuration carries a "method" discriminator the handler reads at execution time to
    // route to the matching internal path (the TextRefinementHandler multi-row precedent). The
    // legacy email.draft row carries NO "method" (its sprk_configuration is the risk-profile
    // object), so the discriminator DEFAULTS to "draft" — preserving task-041 behaviour exactly.
    private const string MethodDraft = "draft";               // email.draft (existing — creates a DRAFT record)
    private const string MethodReply = "reply";               // email.draft_reply (authors reply body TEXT)
    private const string MethodForward = "forward";           // email.draft_forward (authors forward body TEXT)
    private const string MethodSummarizeThread = "summarize_thread"; // email.summarize_thread (plain narrative in chat)

    /// <summary>LLM-facing tool ids the four catalog rows project (used only for the result <c>tool</c> echo).</summary>
    private const string DraftToolId = "email.draft";
    private const string ReplyToolId = "email.draft_reply";
    private const string ForwardToolId = "email.draft_forward";
    private const string SummarizeThreadToolId = "email.summarize_thread";

    /// <summary>Reply modes accepted by <c>email.draft_reply</c> (client owns recipient derivation; the authored body is identical).</summary>
    private const string ReplyModeReply = "reply";
    private const string ReplyModeReplyAll = "replyAll";

    /// <summary>Communication entity-set (deterministic plural — same convention as GridOverviewHandler's hardcoded set).</summary>
    private const string CommunicationEntitySet = "sprk_communications";

    /// <summary>Archived-.eml document entity-set (the sprk_document flagged sprk_isemailarchive = true).</summary>
    private const string DocumentEntitySet = "sprk_documents";

    /// <summary>Communication table logical name (the Communication service's contract).</summary>
    internal const string CommunicationTable = "sprk_communication";

    // Dataverse option-set values come from the Communication service's OWN enums
    // (Services/Communication/Models — same assembly) so the pinned discriminators
    // cannot drift from the service that owns the sprk_communication contract.
    // (code-review task-041: enum refs replace mirrored int constants.)
    private const int StatusDraft = (int)CommunicationStatus.Draft;
    private const int StateActive = 0;                    // statecode Active (no enum exists)
    private const int TypeEmail = (int)CommunicationType.Email;
    private const int DirectionOutgoing = (int)CommunicationDirection.Outgoing;
    private const int BodyFormatPlainText = (int)BodyFormat.PlainText;
    private const int BodyFormatHtml = (int)BodyFormat.HTML;

    private const int MaxRecipients = 20;
    private const int MaxSourceRefs = 20;
    private const int MaxSubjectLength = 400;
    private const string BodyRequired = "A non-empty 'body' string is required.";
    private const string ReducedNote = " Some formatting was left out of the draft.";
    private const int NameTruncateLength = 200;

    /// <summary>
    /// Regarding tables the Communication service maps to first-class regarding lookups.
    /// MIRRORS <c>CommunicationService.RegardingLookupMap</c> (table → lookup column) — the
    /// Communication service owns this contract; extending it happens THERE first.
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, string> RegardingLookupColumns =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["sprk_matter"] = "sprk_regardingmatter",
            ["sprk_organization"] = "sprk_regardingorganization",
            ["contact"] = "sprk_regardingperson",
            ["sprk_project"] = "sprk_regardingproject",
            ["sprk_analysis"] = "sprk_regardinganalysis",
            ["sprk_budget"] = "sprk_regardingbudget",
            ["sprk_invoice"] = "sprk_regardinginvoice",
            ["sprk_workassignment"] = "sprk_regardingworkassignment",
            // spaarke-ip-module-r1 task 032 (FR-17): the same two IP entries CommunicationService.RegardingLookupMap carries.
            ["sprk_ipfamily"] = "sprk_regardingipfamily",
            ["sprk_ipright"] = "sprk_regardingipright",
        };

    private readonly IDataverseUserClient _dataverse;
    private readonly IEmailDraftAi _emailDraftAi;

    /// <summary>FR-26 core-ancestor derivation for the drafted communication (task 052).</summary>
    private readonly Sprk.Bff.Api.Services.Dataverse.CoreAncestorResolver _coreAncestors;

    private readonly ILogger<EmailDraftToolHandler> _logger;

    /// <summary>
    /// Field-mapping-server-write-path-r1 task 017 (2d-4): the ONE server create a FILED draft takes, as the caller — the
    /// as-the-caller checks, the resolver's owner and the app-only create of task 146 r2 (S1 / G5), now in one place.
    /// </summary>
    private readonly Sprk.Bff.Api.Services.RecordCreation.RecordCreationService _recordCreation;

    /// <summary>
    /// Task 065 fix round 6 (F1, defensive): the one communication-visibility decision (the flag rule and, for an external
    /// caller, D7). An AI handler reading the Communication CRUD read service is the allowed direction (ADR-013 forbids
    /// CRUD code taking AI-internal types, not the reverse); no AI type crosses into the Communication services.
    /// </summary>
    private readonly CommunicationThreadReadService _communicationVisibility;

    /// <summary>The request principal for the visibility check (the same source the user-OBO Dataverse client reads its token from).</summary>
    private readonly IHttpContextAccessor _httpContextAccessor;

    public EmailDraftToolHandler(
        IDataverseUserClient dataverse,
        IEmailDraftAi emailDraftAi,
        Sprk.Bff.Api.Services.Dataverse.CoreAncestorResolver coreAncestors,
        ILogger<EmailDraftToolHandler> logger,
        Sprk.Bff.Api.Services.RecordCreation.RecordCreationService recordCreation,
        CommunicationThreadReadService communicationVisibility,
        IHttpContextAccessor httpContextAccessor)
    {
        // Registered unconditionally (CommunicationModule scoped; the accessor by AddHttpContextAccessor): no asymmetric registration (§10 F.1).
        _communicationVisibility = communicationVisibility ?? throw new ArgumentNullException(nameof(communicationVisibility));
        _httpContextAccessor = httpContextAccessor ?? throw new ArgumentNullException(nameof(httpContextAccessor));
        // Scoped and registered unconditionally (OfficeModule, Program.cs), as the child-records route takes it: no asymmetric
        // registration (§10 F.1).
        _recordCreation = recordCreation ?? throw new ArgumentNullException(nameof(recordCreation));
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        // ADR-013 / BFF §10: AI text generation is consumed through the PublicContracts facade
        // (never IChatClient/IOpenAiClient injected into this handler). Always resolvable — a
        // NullEmailDraftAi mirror is registered when the AzureOpenAI gate is off (ADR-032; AiModule),
        // so adding this dependency does NOT create an asymmetric-registration risk (§10 F.1).
        _emailDraftAi = emailDraftAi ?? throw new ArgumentNullException(nameof(emailDraftAi));
        // FR-26 (task 052). Registered by AddToolFramework alongside the handler assembly scan, so
        // this dependency is resolvable wherever the handler is - no asymmetric registration (§10 F.1).
        _coreAncestors = coreAncestors ?? throw new ArgumentNullException(nameof(coreAncestors));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public string HandlerId => HandlerIdValue;

    /// <inheritdoc />
    public ToolHandlerMetadata Metadata { get; } = new(
        Name: "SYS-Email Draft",
        // FR-A-01 (AIR2-020): mirror of the authored sprk_description in infra/dataverse/sprk_analysistool-email-draft-row.json — keep byte-equal; edit the JSON, not this literal.
        Description: @"Creates a DRAFT email record in Spaarke's Communication service for the user to review and send. NEVER sends email — sending is always user-initiated from the Communication service. Compose the subject and body from grounded session outputs (summaries, records created this session) and cite their ledger keys in source_refs. The draft CANNOT carry attachments — never write body text that references an attached or enclosed document ('please find attached', 'enclosed is'). When the user asks to email content already produced in this conversation (a summary, findings, a comparison), include that content INLINE in the body; if their request implies attaching a file, say the email is sent without attachments and inline the material instead. Optionally associate the draft to a record via 'regarding' (e.g. the matter it concerns). COMMUNICATE tool: invocation is confirmation-gated; the record is created with the user's own privileges.",
        Version: "1.0.0",
        SupportedInputTypes: new[] { "text/plain" },
        Parameters: new[]
        {
            new ToolParameterDefinition(
                "subject",
                "Email subject line (required, non-empty).",
                ToolParameterType.String,
                Required: true),
            new ToolParameterDefinition(
                "body",
                "Full email body text (required). Plain text by default; set body_format to 'html' when the body is HTML.",
                ToolParameterType.String,
                Required: true),
            new ToolParameterDefinition(
                "to",
                "Recipient email addresses (required, at least one).",
                ToolParameterType.Array,
                Required: true),
            new ToolParameterDefinition(
                "cc",
                "Optional CC email addresses.",
                ToolParameterType.Array,
                Required: false),
            new ToolParameterDefinition(
                "body_format",
                "Body format: 'text' (default) or 'html'.",
                ToolParameterType.String,
                Required: false),
            new ToolParameterDefinition(
                "regarding",
                "Optional record this draft is about, as {\"table\": \"sprk_matter\", \"recordId\": \"guid\", \"name\": \"display name\"}. " +
                "Supported tables: sprk_matter, sprk_organization, contact, sprk_project, sprk_analysis, sprk_budget, sprk_invoice, sprk_workassignment.",
                ToolParameterType.Object,
                Required: false),
            new ToolParameterDefinition(
                "source_refs",
                "Ledger output keys ({bindingId}@t{n}) and/or record citation paths (tables/{table}/records/{guid}) " +
                "the draft content was composed from. Cite every session output you used.",
                ToolParameterType.Array,
                Required: false)
        });

    /// <inheritdoc />
    public IReadOnlyList<ToolType> SupportedToolTypes { get; } = new[] { ToolType.Custom };

    /// <inheritdoc />
    public InvocationContextKind SupportedInvocationContexts => InvocationContextKind.Chat;

    /// <inheritdoc />
    public ToolValidationResult Validate(ToolExecutionContext context, AnalysisTool tool) =>
        ToolValidationResult.Failure(
            "EmailDraftToolHandler is chat-context-only (agent-loop tool). Playbook-context invocation is unsupported.");

    /// <inheritdoc />
    public Task<ToolResult> ExecuteAsync(ToolExecutionContext context, AnalysisTool tool, CancellationToken cancellationToken) =>
        Task.FromResult(ToolResult.Error(
            HandlerId, tool.Id, tool.Name,
            "EmailDraftToolHandler is chat-context-only (agent-loop tool). Playbook-context invocation is unsupported.",
            ToolErrorCodes.ValidationFailed));

    /// <inheritdoc />
    public ToolValidationResult ValidateChat(ChatInvocationContext context, AnalysisTool tool)
    {
        if (string.IsNullOrWhiteSpace(context.TenantId))
            return ToolValidationResult.Failure("TenantId is required.");

        var method = ResolveMethod(tool.Configuration);
        if (method == MethodDraft)
        {
            // email.draft (task 041): the closed subject/body/to vocabulary.
            if (!TryParseArgs(context.ToolArgumentsJson, out _, out var error))
                return ToolValidationResult.Failure(error!);
            return ToolValidationResult.Success();
        }

        // email.draft_reply / draft_forward / summarize_thread (task 023): the by-id closed
        // vocabulary. No email content enters the arguments (ADR-015) — content is tool-fetched
        // by communicationId over OBO at execution time.
        if (!TryParseThreadArgs(context.ToolArgumentsJson, method, out _, out var threadError))
            return ToolValidationResult.Failure(threadError!);
        return ToolValidationResult.Success();
    }

    /// <inheritdoc />
    public Task<ToolResult> ExecuteChatAsync(
        ChatInvocationContext context,
        AnalysisTool tool,
        CancellationToken cancellationToken)
    {
        // Multi-row dispatch (task 023): route by the row's sprk_configuration "method"
        // discriminator. The legacy email.draft row carries no method → defaults to draft.
        var method = ResolveMethod(tool.Configuration);
        return method switch
        {
            MethodReply or MethodForward => ExecuteComposeAsync(method, context, tool, cancellationToken),
            MethodSummarizeThread => ExecuteSummarizeThreadAsync(context, tool, cancellationToken),
            _ => ExecuteDraftAsync(context, tool, cancellationToken)
        };
    }

    /// <summary>
    /// email.draft (task 041) — creates a Spaarke <c>sprk_communication</c> DRAFT record. Unchanged
    /// behaviour; only relocated behind the method-discriminator dispatch (task 023).
    /// </summary>
    private async Task<ToolResult> ExecuteDraftAsync(
        ChatInvocationContext context,
        AnalysisTool tool,
        CancellationToken cancellationToken)
    {
        var startedAt = DateTimeOffset.UtcNow;
        var stopwatch = Stopwatch.StartNew();

        if (!TryParseArgs(context.ToolArgumentsJson, out var args, out var parseError))
        {
            return Error(tool, parseError!, ToolErrorCodes.ValidationFailed, startedAt);
        }

        try
        {
            // Entity-set resolution under the USER's token (task-009 pattern): a user for whom
            // the communication table is invisible fails HERE, before any write is attempted. Task 011: this call's metadata
            // reads (this one and the write mapper's) are asked once per request (ChatToolMetadataReads); every other read,
            // each access check and the create stay on the caller's own client.
            var metadata = ChatToolMetadataReads.For(_dataverse, _httpContextAccessor);
            var metaResponse = await metadata.GetAsync(
                $"EntityDefinitions(LogicalName='{CommunicationTable}')?$select=EntitySetName,PrimaryIdAttribute",
                cancellationToken).ConfigureAwait(false);
            if (!metaResponse.IsSuccess)
            {
                return LogOutcome(context, args, MapClientError(tool, metaResponse, startedAt), stopwatch);
            }
            var entitySetName = GetString(metaResponse.Body!.Value, "EntitySetName");
            var primaryIdAttribute = GetString(metaResponse.Body!.Value, "PrimaryIdAttribute");
            if (entitySetName is null || primaryIdAttribute is null)
            {
                return LogOutcome(context, args,
                    Error(tool, $"Table '{CommunicationTable}' has no entity-set / primary-id metadata.", ToolErrorCodes.InternalError, startedAt),
                    stopwatch);
            }

            // FR-26 core-ancestor derivation (task 052) BEFORE the item is built, so a failure aborts
            // before any payload exists and cannot become a partially-built write. Two of the eight
            // regarding tables this tool accepts are child-class (sprk_analysis, sprk_invoice), so a draft
            // filed against an invoice would otherwise carry no matter stamp and be invisible to everyone
            // whose access comes from that matter.
            IReadOnlyList<Spaarke.Dataverse.CoreAncestorStamp> ancestorStamps = [];
            Guid? caller = null;
            if (args.RegardingTable is not null && args.RegardingRecordId is { } ancestorTargetId)
            {
                // AS THE CALLER first: AppendTo on the regarding record — the right filing the draft under it costs — BEFORE
                // its ancestry is derived. The derivation reads that record app-only, so its own answers ("could not be
                // resolved" for a missing record, a stamp for an existing one) would otherwise tell a caller who may not
                // file under it that it exists. A missing record, one they cannot see and one they may not append to are
                // the same denial.
                var me = await CallerWriteAuthorization.WhoAmIAsync(_dataverse, cancellationToken).ConfigureAwait(false);
                if (me.Failure is { } whoAmIFailure)
                {
                    return LogOutcome(context, args, MapClientError(tool, whoAmIFailure, startedAt), stopwatch);
                }

                caller = me.SystemUserId;
                var regardingAccess = await CallerWriteAuthorization.CheckCallerMayAppendToRecordAsync(
                    _dataverse, me.SystemUserId, args.RegardingTable, ancestorTargetId, cancellationToken).ConfigureAwait(false);
                if (regardingAccess.ClientFailure is { } accessFailure)
                {
                    return LogOutcome(context, args, MapClientError(tool, accessFailure, startedAt), stopwatch);
                }

                if (regardingAccess.Invalid is { } regardingInvalid)
                {
                    return LogOutcome(context, args,
                        Error(tool, regardingInvalid, ToolErrorCodes.ValidationFailed, startedAt), stopwatch);
                }

                if (regardingAccess.Denied is { } regardingDenied)
                {
                    return LogOutcome(context, args,
                        Error(tool, regardingDenied, DataverseUserClientErrorCodes.AccessDenied, startedAt), stopwatch);
                }

                var ancestors = await _coreAncestors
                    .DeriveForHostAsync(CommunicationTable, args.RegardingTable, ancestorTargetId, cancellationToken)
                    .ConfigureAwait(false);

                if (!ancestors.Succeeded)
                {
                    // NFR-01 fail-closed, in this handler's existing error contract (a ToolResult error the
                    // model surfaces to the user), NOT a silent unstamped draft.
                    return LogOutcome(context, args,
                        Error(tool,
                            "The regarding record's access ancestry could not be resolved, so the draft was not created.",
                            ToolErrorCodes.InternalError, startedAt),
                        stopwatch);
                }

                ancestorStamps = ancestors.Stamps;
                // Task 173 (owner round 81) / UAC-r2 191f R1: the Access Permission the draft takes from what it is filed
                // under is NOT put in the item. A draft that has a filing parent is created by the server create below, whose
                // step 10 stamps that level; a parentless one keeps the column's default (its own value).
            }

            // Task 146 r2 (S1 / G5): a draft FILED under a project, matter or work assignment — its regarding, or the
            // FR-26 stamp of one — is created by the application owned by that record's team, so the drafting user is
            // recorded as its sender (S1's "for" person; Created By is then the application).
            // Task 017 (2d-4): the sender is the caller the AppendTo check above identified. "Filed" needs a regarding, so that
            // check always ran here; the second WhoAmI this block used to fall back on was unreachable and is gone. Should a
            // future change break that, nothing is created (the catch below: INTERNAL_ERROR), never a draft without its sender.
            Guid? sender = null;
            if (IsFiledUnderAnOwnershipParent(args, ancestorStamps))
            {
                sender = caller ?? throw new InvalidOperationException(
                    "A filed draft reached its sender without the caller the regarding AppendTo check identified.");
            }

            // Build the record ITEM server-side (Communication-service column contract).
            // DRAFT-ONLY: statuscode/statecode are pinned constants — never model-supplied.
            var item = BuildCommunicationItem(args, context, ancestorStamps, sender);

            // Reuse the task-009 write mapper: metadata-driven lookup navigation-property
            // resolution for the regarding association, OData-annotation smuggling blocked.
            var mapped = await DataverseWriteItemMapper.MapAsync(metadata, CommunicationTable, item, cancellationToken).ConfigureAwait(false);
            if (mapped.ValidationError is not null)
            {
                return LogOutcome(context, args, Error(tool, mapped.ValidationError, ToolErrorCodes.ValidationFailed, startedAt), stopwatch);
            }
            if (mapped.ClientFailure is not null)
            {
                return LogOutcome(context, args, MapClientError(tool, mapped.ClientFailure, startedAt), stopwatch);
            }

            var warnings = new List<string>();
            Guid? communicationId = null;

            if (OwnedChildWrite.AppliesTo(CommunicationTable, mapped.Item!))
            {
                // S1 / G5 (task 146 r2) through the ONE server create (task 017, 2d-4), as the caller: the as-the-caller checks,
                // the resolver's owner and the app-only create. The item keeps the derived I-1 stamp (option a', coordinator
                // 2026-10-30): the service decides the owner and asks AppendTo over the item, so the stamped root takes part in
                // both exactly as before, and its step 10 finds no stamp missing. The sender is a server-set lookup, as before.
                // A refusal writes nothing; a fault propagates to the catch below. No fallback create (NFR-01).
                // UAC-r2 191f R1: the item carries no access marker (BuildCommunicationItem). Step 10 of the server create sets
                // the inherited Access Permission itself (and step 12 refreshes it after the create); with the markers
                // field-locked, a marker in the caller's item would be refused by the as-the-caller field-security check
                // (CallerWriteAuthorization.NoFieldSecuredColumnAsync) for every user, internal ones included.
                var outcome = await _recordCreation.CreateAsync(
                    new Sprk.Bff.Api.Services.RecordCreation.RecordCreationRequest(
                        CommunicationTable, new Sprk.Bff.Api.Services.RecordCreation.RecordCreationPayload.Mapped(mapped.Item!))
                    {
                        ServerSetLookupColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { SenderLookupColumn },
                        CorrelationId = context.DecisionId.ToString("N"),
                    },
                    Sprk.Bff.Api.Services.RecordCreation.RecordCreationPrincipal.ForCaller(
                        _dataverse, Guid.TryParse(context.UserId, out var oid) && oid != Guid.Empty ? oid : null),
                    cancellationToken).ConfigureAwait(false);

                if (outcome.Refusal is { } refusal)
                {
                    return LogOutcome(context, args, RefusalError(tool, refusal, outcome.CorrelationId, startedAt), stopwatch);
                }

                if (outcome.CreatedId is not { } ownedId)
                {
                    // Neither a row nor a refusal: never a success (fail closed).
                    return LogOutcome(context, args,
                        Error(tool, "The draft was NOT created.", ToolErrorCodes.InternalError, startedAt), stopwatch);
                }

                communicationId = ownedId;
                warnings.AddRange(outcome.Warnings);
            }
            else
            {
                var response = await _dataverse.PostAsync(
                    $"/api/data/v9.2/{entitySetName}",
                    mapped.Item!.JsonBody,
                    preferRepresentation: true,
                    cancellationToken).ConfigureAwait(false);
                if (!response.IsSuccess)
                {
                    // Privilege-denied create surfaces the USER's own access error — never escalates.
                    return LogOutcome(context, args, MapClientError(tool, response, startedAt), stopwatch);
                }

                if (response.Body is { } body &&
                    body.ValueKind == JsonValueKind.Object &&
                    body.TryGetProperty(primaryIdAttribute, out var idProp) &&
                    idProp.ValueKind == JsonValueKind.String &&
                    Guid.TryParse(idProp.GetString(), out var parsedId))
                {
                    communicationId = parsedId;
                }
                else
                {
                    warnings.Add("The draft record was created but Dataverse did not echo the created row; the record id " +
                                 "could not be determined. The user can locate the draft in the Communication service.");
                }
            }

            var citationPath = communicationId.HasValue
                ? DataverseRecordCitations.RecordPath(CommunicationTable, communicationId.Value)
                : null;

            var reducedNote = args.BodyReduced ? ReducedNote : string.Empty;

            var result = ToolResult.Ok(
                HandlerId, tool.Id, tool.Name,
                data: new
                {
                    tool = "email.draft",
                    status = "draft",
                    communicationId = communicationId?.ToString("D"),
                    path = citationPath,
                    recipientCount = args.To.Count,
                    ccCount = args.Cc.Count,
                    regardingTable = args.RegardingTable,
                    regardingRecordId = args.RegardingRecordId?.ToString("D"),
                    sourceRefs = args.SourceRefs
                },
                summary: (communicationId.HasValue
                    ? $"Created DRAFT communication {communicationId:D} ({args.To.Count} recipient(s)) in the Spaarke " +
                      "Communication service. NO email was sent — tell the user the draft is ready for their review, " +
                      "and that they can edit and send it from Communications."
                    : $"Created a DRAFT communication ({args.To.Count} recipient(s)); id not echoed. NO email was sent — " +
                      "the user reviews and sends from the Communication service.") + reducedNote,
                confidence: 1.0,
                execution: Timed(startedAt),
                warnings: warnings);

            if (communicationId.HasValue)
            {
                result = result with
                {
                    Metadata = new Dictionary<string, object?>
                    {
                        [ToolResultMetadataKeys.Citations] = new[]
                        {
                            DataverseRecordCitations.ForRecord(CommunicationTable, communicationId.Value)
                        },
                        // R4-6 (2026-07-07): the gate-resume path persists the outcome VERBATIM
                        // into the transcript — the model-facing Summary above ("…tell the user
                        // the draft is ready…") leaked instruction text to the operator. This is
                        // the user-facing sentence the transcript renders instead. R4-3: record
                        // reference for the clickable MDA link.
                        [ToolResultMetadataKeys.UserSummary] =
                            $"Draft email created ({args.To.Count} recipient(s)) — ready for your review in " +
                            "Communications. No email was sent." + reducedNote,
                        [ToolResultMetadataKeys.CreatedRecord] = new ToolCreatedRecord(CommunicationTable, communicationId.Value)
                    }
                };
            }

            return LogOutcome(context, args, result, stopwatch);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Error(tool, "email.draft was cancelled.", ToolErrorCodes.Cancelled, startedAt);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "[email.draft] failed decisionId={DecisionId}: {ErrorType}",
                context.DecisionId, ex.GetType().Name);
            return Error(tool, "email.draft failed unexpectedly.", ToolErrorCodes.InternalError, startedAt);
        }
    }

    // ── per-item email tools (task 023 / FR-09) ───────────────────────────────

    /// <summary>
    /// <c>email.draft_reply</c> / <c>email.draft_forward</c> — auto-generate ONLY the authored
    /// message body region for a selected email, addressed by <c>communicationId</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Thread-preservation invariant (FR-10 boundary)</b>: the tool returns the AI-authored draft
    /// TEXT ONLY. It never composes, appends, or duplicates the quoted thread — task 024's client-side
    /// <c>bodyOverride</c> injects this text ABOVE the reducer-derived <c>quotedThread</c>, which the
    /// composer still appends. A tool that embedded the thread would be a whole-body-replacing defect.
    /// </para>
    /// <para>
    /// <b>User-OBO ONLY (ADR-028 / ADR-015)</b>: the source email body/subject is read through
    /// <see cref="IDataverseUserClient"/> under the caller's exchanged token — an email the user
    /// cannot read fails with their own access error; no app-only path is reachable. AI generation is
    /// consumed through the <see cref="IEmailDraftAi"/> PublicContracts facade (ADR-013).
    /// </para>
    /// </remarks>
    private async Task<ToolResult> ExecuteComposeAsync(
        string method,
        ChatInvocationContext context,
        AnalysisTool tool,
        CancellationToken cancellationToken)
    {
        var startedAt = DateTimeOffset.UtcNow;
        var stopwatch = Stopwatch.StartNew();
        var toolId = method == MethodForward ? ForwardToolId : ReplyToolId;

        if (!TryParseThreadArgs(context.ToolArgumentsJson, method, out var args, out var parseError))
        {
            return Error(tool, parseError!, ToolErrorCodes.ValidationFailed, startedAt);
        }

        try
        {
            var (thread, fetchError) = await FetchThreadAsync(args.CommunicationId, tool, startedAt, cancellationToken)
                .ConfigureAwait(false);
            if (fetchError is not null)
            {
                return LogThreadOutcome(context, method, args.CommunicationId, fetchError, stopwatch, resultLength: 0);
            }

            // reply → the facade's "reply" preset; forward → a fixed forwarding-note instruction via
            // the facade's "custom" intent. Either way ALL AI prompt text lives inside the facade;
            // this handler never authors an LLM prompt (ADR-013). Output format follows the source
            // email's body format so the client composes it cleanly above the quoted thread.
            var request = method == MethodForward
                ? new EmailDraftAiRequest
                {
                    Intent = "custom",
                    UserInstruction =
                        "Write a brief, professional note to accompany forwarding this email to a new recipient. " +
                        "Introduce the forwarded message in one or two sentences. Do NOT restate or quote the full " +
                        "message — the original thread is preserved separately below your note.",
                    CurrentBody = thread!.Body,
                    IsHtml = thread.IsHtml,
                    Subject = thread.Subject
                }
                : new EmailDraftAiRequest
                {
                    Intent = "reply",
                    CurrentBody = thread!.Body,
                    IsHtml = thread.IsHtml,
                    Subject = thread.Subject
                };

            var draft = await _emailDraftAi.DraftAsync(request, cancellationToken).ConfigureAwait(false);

            // The formatting of an HTML draft is limited to text. Only the draft: the source email is not part of the result.
            var draftReduced = false;
            if (thread.IsHtml && !string.IsNullOrWhiteSpace(draft))
            {
                var reduced = DraftedEmailHtml.ReduceWithAddresses(draft);
                if (reduced.Html is null)
                {
                    return LogThreadOutcome(context, method, args.CommunicationId,
                        Error(tool,
                            "The draft could not be used. Try again, or write the text yourself with the email draft tool, as plain text.",
                            ToolErrorCodes.ValidationFailed, startedAt),
                        stopwatch, resultLength: 0);
                }

                draft = reduced.HasText ? reduced.Html : null;
                draftReduced = reduced.HasRemovals;
            }

            if (string.IsNullOrWhiteSpace(draft))
            {
                // NullEmailDraftAi (AI gate off) or a best-effort failure returns null; a draft that shows no text is none.
                return LogThreadOutcome(context, method, args.CommunicationId,
                    Error(tool, "AI drafting is unavailable; no draft was produced.", ToolErrorCodes.DependencyUnavailable, startedAt),
                    stopwatch, resultLength: 0);
            }

            var result = ToolResult.Ok(
                HandlerId, tool.Id, tool.Name,
                data: new
                {
                    tool = toolId,
                    communicationId = args.CommunicationId.ToString("D"),
                    mode = method == MethodReply ? (args.Mode ?? ReplyModeReply) : null,
                    // The authored message region ONLY — the client composes it above the quoted
                    // thread via task 024's bodyOverride (thread-preservation invariant, FR-10).
                    draft,
                    isHtml = thread.IsHtml,
                    emlDocumentId = thread.EmlDocumentId
                },
                summary: (method == MethodForward
                    ? "Drafted a forwarding note. This is the authored message region only — the composer preserves the " +
                      "original thread below it. Hand the draft to the Forward composer's bodyOverride; do not restate it in chat."
                    : "Drafted a reply body. This is the authored message region only — the composer preserves the quoted " +
                      "thread below it. Hand the draft to the Reply composer's bodyOverride; do not restate it in chat.")
                    + (draftReduced ? ReducedNote : string.Empty),
                confidence: 1.0,
                execution: Timed(startedAt));

            return LogThreadOutcome(context, method, args.CommunicationId, result, stopwatch, resultLength: draft.Length);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Error(tool, $"{toolId} was cancelled.", ToolErrorCodes.Cancelled, startedAt);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "[{ToolId}] failed decisionId={DecisionId}: {ErrorType}",
                toolId, context.DecisionId, ex.GetType().Name);
            return Error(tool, $"{toolId} failed unexpectedly.", ToolErrorCodes.InternalError, startedAt);
        }
    }

    /// <summary>
    /// <c>email.summarize_thread</c> — loads the selected email's thread content by
    /// <c>communicationId</c> and answers IN CHAT with a PLAIN NARRATIVE summary, identical in shape
    /// to the file/document-summarize path (the resolved FR-09 output shape — NOT a bespoke
    /// structured/JSON thread format). Opens no composer.
    /// </summary>
    /// <remarks>
    /// The narrative is produced through the <see cref="IEmailDraftAi"/> facade's <c>summarize</c>
    /// preset (plain-text output, <c>IsHtml=false</c>) over the OBO-read email body — the same
    /// single-shot summarise prompt/response path the compose "sparkle" summarise uses, mirroring the
    /// chat file-summarize shape (plain prose in a <c>text</c> field, no sections object).
    /// </remarks>
    private async Task<ToolResult> ExecuteSummarizeThreadAsync(
        ChatInvocationContext context,
        AnalysisTool tool,
        CancellationToken cancellationToken)
    {
        var startedAt = DateTimeOffset.UtcNow;
        var stopwatch = Stopwatch.StartNew();

        if (!TryParseThreadArgs(context.ToolArgumentsJson, MethodSummarizeThread, out var args, out var parseError))
        {
            return Error(tool, parseError!, ToolErrorCodes.ValidationFailed, startedAt);
        }

        try
        {
            var (thread, fetchError) = await FetchThreadAsync(args.CommunicationId, tool, startedAt, cancellationToken)
                .ConfigureAwait(false);
            if (fetchError is not null)
            {
                return LogThreadOutcome(context, MethodSummarizeThread, args.CommunicationId, fetchError, stopwatch, resultLength: 0);
            }

            var request = new EmailDraftAiRequest
            {
                Intent = "summarize",
                CurrentBody = thread!.Body,
                IsHtml = false,          // plain narrative out (file-summarize shape), regardless of source format
                Subject = thread.Subject
            };

            var narrative = await _emailDraftAi.DraftAsync(request, cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(narrative))
            {
                return LogThreadOutcome(context, MethodSummarizeThread, args.CommunicationId,
                    Error(tool, "AI summarization is unavailable; no summary was produced.", ToolErrorCodes.DependencyUnavailable, startedAt),
                    stopwatch, resultLength: 0);
            }

            // Shape mirrors the chat file-summarize path (TextRefinementHandler summary): the plain
            // narrative lives in data.text; the LLM relays it in chat. No composer is opened, no
            // structured sections object is emitted.
            var result = ToolResult.Ok(
                HandlerId, tool.Id, tool.Name,
                data: new
                {
                    tool = SummarizeThreadToolId,
                    communicationId = args.CommunicationId.ToString("D"),
                    text = narrative,
                    emlDocumentId = thread.EmlDocumentId
                },
                summary: "Summarized the email thread as a plain narrative — relay it to the user in chat.",
                confidence: 1.0,
                execution: Timed(startedAt));

            return LogThreadOutcome(context, MethodSummarizeThread, args.CommunicationId, result, stopwatch, resultLength: narrative.Length);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Error(tool, $"{SummarizeThreadToolId} was cancelled.", ToolErrorCodes.Cancelled, startedAt);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "[{ToolId}] failed decisionId={DecisionId}: {ErrorType}",
                SummarizeThreadToolId, context.DecisionId, ex.GetType().Name);
            return Error(tool, $"{SummarizeThreadToolId} failed unexpectedly.", ToolErrorCodes.InternalError, startedAt);
        }
    }

    /// <summary>
    /// Fetches the selected email's thread content by <c>communicationId</c> OVER OBO
    /// (<see cref="IDataverseUserClient"/>): the <c>sprk_communication</c> subject + body (the OBO
    /// authorization boundary — a user who cannot read the record fails with their own access error),
    /// plus a best-effort resolution of the archived <c>.eml</c> document id (the
    /// <c>sprk_document</c> flagged <c>sprk_isemailarchive = true</c>) for grounding.
    /// </summary>
    /// <remarks>
    /// The email body/subject are read from Dataverse over the caller's OBO token — never app-only
    /// (ADR-028). The archived <c>.eml</c> binary lives in SPE and is MI-written (SPE writer-identity
    /// rule); a chat-tool handler has no request <c>HttpContext</c> / endpoint-filter OBO gate, so the
    /// OBO-safe thread content is the <c>sprk_communication</c> record. The <c>.eml</c> id is resolved
    /// and echoed for grounding + a future OBO-safe eml-text enrichment path.
    /// </remarks>
    private async Task<(ThreadContent? Content, ToolResult? Error)> FetchThreadAsync(
        Guid communicationId,
        AnalysisTool tool,
        DateTimeOffset startedAt,
        CancellationToken cancellationToken)
    {
        // Task 065 fix round 6 (F1): the communication must be visible to the caller under the shared communication rule
        // (internal-only flag; for an external caller also D7, an explicitly Open thread) BEFORE any content is read. A
        // row the caller may not see answers exactly like one the user client cannot find. No request principal, or a
        // visibility fault, never reads the content (fail closed).
        var principal = _httpContextAccessor.HttpContext?.User;
        bool visible;
        try
        {
            visible = principal is not null
                && await _communicationVisibility.ReadVisibleCommunicationAsync(communicationId, principal, null, cancellationToken)
                    .ConfigureAwait(false) is not null;
        }
        catch (SdapProblemException ex) when (ex.StatusCode == StatusCodes.Status403Forbidden)
        {
            // An unresolvable caller is refused by the visibility read; answer exactly as for a missing or hidden row.
            visible = false;
        }
        if (!visible)
        {
            return (null, ToolResult.Error(
                HandlerId, tool.Id, tool.Name,
                "The email was not found or is not visible to the calling user.",
                DataverseUserClientErrorCodes.NotFound,
                Timed(startedAt)));
        }

        var recordResponse = await _dataverse.GetAsync(
            $"{CommunicationEntitySet}({communicationId:D})?$select=sprk_subject,sprk_body,sprk_bodyformat",
            cancellationToken).ConfigureAwait(false);
        if (!recordResponse.IsSuccess)
        {
            // Privilege-denied / not-visible surfaces the USER's own access error — fail-closed, no escalation.
            return (null, MapClientError(tool, recordResponse, startedAt));
        }

        var record = recordResponse.Body!.Value;
        var subject = GetString(record, "sprk_subject") ?? string.Empty;
        var body = GetString(record, "sprk_body") ?? string.Empty;
        var isHtml = TryGetInt(record, "sprk_bodyformat") == (int)BodyFormat.HTML;

        // Best-effort archived-.eml resolution (grounding by id). An archive-less email is a normal
        // degradation state (email-r5 task 033), not an error — a failed lookup leaves the id null.
        string? emlDocumentId = null;
        var docFilter = Uri.EscapeDataString(
            $"_sprk_relatedcommunication_value eq {communicationId:D} and sprk_isemailarchive eq true");
        var docResponse = await _dataverse.GetAsync(
            $"{DocumentEntitySet}?$select=sprk_documentid&$filter={docFilter}&$top=1",
            cancellationToken).ConfigureAwait(false);
        if (docResponse.IsSuccess && docResponse.Body is { } docBody &&
            docBody.TryGetProperty("value", out var value) &&
            value.ValueKind == JsonValueKind.Array &&
            value.GetArrayLength() > 0)
        {
            emlDocumentId = GetString(value[0], "sprk_documentid");
        }

        return (new ThreadContent(subject, body, isHtml, emlDocumentId), null);
    }

    /// <summary>Resolved thread content for the per-item tools (task 023).</summary>
    private sealed record ThreadContent(string Subject, string Body, bool IsHtml, string? EmlDocumentId);

    /// <summary>Closed by-id vocabulary for the per-item tools (task 023).</summary>
    private sealed record ThreadToolArgs(Guid CommunicationId, string? Mode);

    /// <summary>
    /// Parses the by-id arguments for draft_reply / draft_forward / summarize_thread. NO email content
    /// is accepted (ADR-015) — only the <c>communicationId</c> and, for reply, an optional <c>mode</c>.
    /// Unknown members are ignored (closed vocabulary).
    /// </summary>
    private static bool TryParseThreadArgs(string? argsJson, string method, out ThreadToolArgs args, out string? error)
    {
        args = null!;
        error = null;

        if (string.IsNullOrWhiteSpace(argsJson))
        {
            error = "Tool arguments JSON is required (expected { \"communicationId\": \"<guid>\" }).";
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(argsJson);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                error = "Tool arguments must be a JSON object.";
                return false;
            }

            if (!root.TryGetProperty("communicationId", out var idProp) ||
                idProp.ValueKind != JsonValueKind.String ||
                string.IsNullOrWhiteSpace(idProp.GetString()))
            {
                error = "Tool arguments must include a non-empty 'communicationId' string (the selected email's sprk_communication GUID).";
                return false;
            }
            if (!Guid.TryParse(idProp.GetString(), out var communicationId))
            {
                error = "'communicationId' must be a valid GUID identifying a sprk_communication record.";
                return false;
            }

            string? mode = null;
            if (method == MethodReply &&
                root.TryGetProperty("mode", out var modeProp) &&
                modeProp.ValueKind == JsonValueKind.String)
            {
                var raw = modeProp.GetString()?.Trim();
                if (!string.IsNullOrEmpty(raw))
                {
                    if (!string.Equals(raw, ReplyModeReply, StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(raw, ReplyModeReplyAll, StringComparison.OrdinalIgnoreCase))
                    {
                        error = $"'mode' must be '{ReplyModeReply}' or '{ReplyModeReplyAll}'.";
                        return false;
                    }
                    mode = string.Equals(raw, ReplyModeReplyAll, StringComparison.OrdinalIgnoreCase)
                        ? ReplyModeReplyAll
                        : ReplyModeReply;
                }
            }

            args = new ThreadToolArgs(communicationId, mode);
            return true;
        }
        catch (JsonException ex)
        {
            error = $"Tool arguments JSON is malformed: {ex.Message}";
            return false;
        }
    }

    /// <summary>Whether the tool of this row reads an email and returns a text; the one that is left writes a draft record.</summary>
    internal static bool OnlyReads(AnalysisTool tool) => ResolveMethod(tool.Configuration) != MethodDraft;

    /// <summary>
    /// Resolves the method discriminator from the row's <c>sprk_configuration</c>. The legacy
    /// email.draft row carries none → defaults to <see cref="MethodDraft"/> (task-041 behaviour
    /// preserved). Unrecognized values also fall back to draft so a mis-authored row degrades safely.
    /// </summary>
    private static string ResolveMethod(string? configurationJson)
    {
        if (string.IsNullOrWhiteSpace(configurationJson))
            return MethodDraft;

        try
        {
            using var doc = JsonDocument.Parse(configurationJson);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("method", out var methodProp) &&
                methodProp.ValueKind == JsonValueKind.String)
            {
                var method = methodProp.GetString()?.Trim().ToLowerInvariant();
                return method switch
                {
                    MethodReply => MethodReply,
                    MethodForward => MethodForward,
                    MethodSummarizeThread => MethodSummarizeThread,
                    _ => MethodDraft
                };
            }
        }
        catch (JsonException)
        {
            // Malformed configuration → safe default.
        }

        return MethodDraft;
    }

    /// <summary>
    /// ADR-015 / NFR-07 telemetry for the per-item tools: method + communicationId + outcome +
    /// duration + a coarse output-length bucket ONLY — NEVER the subject/body/draft/summary text.
    /// </summary>
    private ToolResult LogThreadOutcome(
        ChatInvocationContext context, string method, Guid communicationId,
        ToolResult result, Stopwatch stopwatch, int resultLength)
    {
        stopwatch.Stop();
        _logger.LogInformation(
            "[email.{Method}][ADR-015] outcome={Outcome} communicationId={CommunicationId} " +
            "outputLengthBucket={OutputBucket} decisionId={DecisionId} durationMs={DurationMs}",
            method, result.Success ? "ok" : result.ErrorCode, communicationId,
            BucketLength(resultLength), context.DecisionId, stopwatch.ElapsedMilliseconds);
        return result;
    }

    private static string BucketLength(int length) => length switch
    {
        0 => "0",
        < 100 => "<100",
        < 500 => "100-500",
        < 2000 => "500-2000",
        _ => "2000+"
    };

    private static int? TryGetInt(JsonElement element, string property) =>
        element.TryGetProperty(property, out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out var v)
            ? v
            : null;

    // ── item construction ─────────────────────────────────────────────────────

    /// <summary>
    /// Builds the <c>sprk_communication</c> item in the write-mapper's GA item shape.
    /// The DRAFT-ONLY pins (<c>statuscode = 1</c>, <c>statecode = 0</c>) and the
    /// outgoing-email discriminators are CONSTANTS here — the parsed args carry no status,
    /// direction, or type vocabulary, so no model/prompt content can alter them.
    /// </summary>
    /// <summary>The draft's sender lookup — the "for" person of a draft the application creates (task 146 r2, S1).</summary>
    internal const string SenderLookupColumn = "sprk_sentby";

    /// <summary>True when the draft's regarding, or an FR-26 stamp of it, is a record the resolver files children under.</summary>
    private static bool IsFiledUnderAnOwnershipParent(
        EmailDraftArgs args, IReadOnlyList<Spaarke.Dataverse.CoreAncestorStamp> ancestorStamps) =>
        (args.RegardingTable is { } table && args.RegardingRecordId is not null
            && Sprk.Bff.Api.Services.Dataverse.RecordOwnershipResolver.IsOwnershipParent(table))
        || ancestorStamps.Any(s => Sprk.Bff.Api.Services.Dataverse.RecordOwnershipResolver.IsOwnershipParent(s.EntityType));

    private static JsonElement BuildCommunicationItem(
        EmailDraftArgs args,
        ChatInvocationContext context,
        IReadOnlyList<Spaarke.Dataverse.CoreAncestorStamp> ancestorStamps,
        Guid? sender = null)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("sprk_name", Truncate($"Email: {args.Subject}", NameTruncateLength));
            writer.WriteNumber("sprk_communicationtype", TypeEmail);
            writer.WriteNumber("statuscode", StatusDraft);          // DRAFT-ONLY (server-pinned)
            writer.WriteNumber("statecode", StateActive);
            writer.WriteNumber("sprk_direction", DirectionOutgoing);
            writer.WriteNumber("sprk_bodyformat", args.IsHtml ? BodyFormatHtml : BodyFormatPlainText);
            writer.WriteString("sprk_to", string.Join("; ", args.To));
            if (args.Cc.Count > 0)
            {
                writer.WriteString("sprk_cc", string.Join("; ", args.Cc));
            }
            writer.WriteString("sprk_subject", args.Subject);
            writer.WriteString("sprk_body", args.Body);
            writer.WriteString("sprk_correlationid", context.DecisionId.ToString("N"));

            if (sender is { } senderId)
            {
                // Task 146 r2 (S1): the drafting user, for a draft the application creates on their behalf.
                writer.WritePropertyName(SenderLookupColumn);
                writer.WriteStartObject();
                writer.WriteString("relatedTable", "systemuser");
                writer.WriteString("recordId", senderId.ToString("D"));
                writer.WriteEndObject();
            }

            if (args.RegardingTable is not null && args.RegardingRecordId is { } regardingId)
            {
                // Communication-service association contract (regarding lookup + denormalized
                // fields). Lookup uses the mapper's object shape so the navigation property is
                // resolved from metadata (custom-lookup casing safe).
                writer.WriteNumber("sprk_associationcount", 1);
                writer.WritePropertyName(RegardingLookupColumns[args.RegardingTable]);
                writer.WriteStartObject();
                writer.WriteString("relatedTable", args.RegardingTable);
                writer.WriteString("recordId", regardingId.ToString("D"));
                writer.WriteEndObject();
                writer.WriteString("sprk_regardingrecordid", Truncate(regardingId.ToString("D"), 100));
                if (!string.IsNullOrWhiteSpace(args.RegardingName))
                {
                    writer.WriteString("sprk_regardingrecordname", Truncate(args.RegardingName!, 100));
                }

                // FR-26 core-ancestor stamps (task 052) — emitted in the SAME mapper object shape as the
                // regarding lookup above, so navigation properties stay metadata-resolved. Written last so
                // nothing above can overwrite them; the directly-bound target is already excluded upstream
                // by DeriveForHostAsync.
                foreach (var stamp in ancestorStamps)
                {
                    writer.WritePropertyName(stamp.LookupAttribute);
                    writer.WriteStartObject();
                    writer.WriteString("relatedTable", stamp.EntityType);
                    writer.WriteString("recordId", stamp.RecordId.ToString("D"));
                    writer.WriteEndObject();
                }

                // UAC-r2 191f R1: no access marker (sprk_accesspermission, sprk_isinternalonly) is written here. The
                // markers are field-locked; the inherited Access Permission is the server create's step-10 stamp.
            }

            writer.WriteEndObject();
        }

        var bytes = stream.ToArray();
        using var doc = JsonDocument.Parse(bytes);
        return doc.RootElement.Clone();
    }

    // ── argument parsing (closed vocabulary — unknown members are ignored) ─────

    internal sealed record EmailDraftArgs(
        string Subject,
        string Body,
        IReadOnlyList<string> To,
        IReadOnlyList<string> Cc,
        bool IsHtml,
        string? RegardingTable,
        Guid? RegardingRecordId,
        string? RegardingName,
        IReadOnlyList<string> SourceRefs,
        bool BodyReduced);

    internal static bool TryParseArgs(string? argsJson, out EmailDraftArgs args, out string? error)
    {
        args = null!;
        error = null;

        if (string.IsNullOrWhiteSpace(argsJson))
        {
            error = "Tool arguments JSON is required (expected { \"subject\": \"…\", \"body\": \"…\", \"to\": [\"…\"] }).";
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(argsJson);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                error = "Tool arguments must be a JSON object.";
                return false;
            }

            var subject = ReadString(root, "subject");
            if (string.IsNullOrWhiteSpace(subject))
            {
                error = "A non-empty 'subject' string is required.";
                return false;
            }
            if (subject!.Length > MaxSubjectLength)
            {
                error = $"'subject' exceeds {MaxSubjectLength} characters.";
                return false;
            }

            var bodyText = ReadString(root, "body");
            if (string.IsNullOrWhiteSpace(bodyText))
            {
                error = BodyRequired;
                return false;
            }

            if (!TryReadEmailArray(root, "to", required: true, out var to, out error))
            {
                return false;
            }
            if (!TryReadEmailArray(root, "cc", required: false, out var cc, out error))
            {
                return false;
            }

            var format = ReadString(root, "body_format")?.Trim().ToLowerInvariant();
            if (format is not null && format is not ("text" or "html"))
            {
                error = "'body_format' must be 'text' or 'html'.";
                return false;
            }

            // The formatting of an HTML body is limited to text here, so nothing after this has the body as it came in.
            var bodyReduced = false;
            if (format == "html")
            {
                var reduced = DraftedEmailHtml.ReduceWithAddresses(bodyText!);
                if (reduced.Html is null)
                {
                    error = "The 'body' could not be used as HTML. Send it as plain text (body_format 'text'), or make it shorter.";
                    return false;
                }
                if (!reduced.HasText)
                {
                    error = BodyRequired;
                    return false;
                }
                bodyText = reduced.Html;
                bodyReduced = reduced.HasRemovals;
            }

            string? regardingTable = null;
            Guid? regardingRecordId = null;
            string? regardingName = null;
            if (root.TryGetProperty("regarding", out var regarding) && regarding.ValueKind != JsonValueKind.Null)
            {
                if (regarding.ValueKind != JsonValueKind.Object)
                {
                    error = "'regarding' must be an object: {\"table\": \"…\", \"recordId\": \"guid\"}.";
                    return false;
                }
                var table = ReadString(regarding, "table")?.Trim().ToLowerInvariant();
                if (string.IsNullOrWhiteSpace(table) || !RegardingLookupColumns.ContainsKey(table!))
                {
                    error = "'regarding.table' must be one of: " + string.Join(", ", RegardingLookupColumns.Keys) + ".";
                    return false;
                }
                var recordIdText = ReadString(regarding, "recordId");
                if (!Guid.TryParse(recordIdText, out var parsedRegardingId))
                {
                    error = "'regarding.recordId' must be a GUID. Find it via dataverse.search_data / dataverse.read_query, " +
                            "or use the id of a record created earlier this session.";
                    return false;
                }
                regardingTable = table;
                regardingRecordId = parsedRegardingId;
                regardingName = ReadString(regarding, "name");
            }

            var sourceRefs = new List<string>();
            if (root.TryGetProperty("source_refs", out var refs) && refs.ValueKind == JsonValueKind.Array)
            {
                foreach (var r in refs.EnumerateArray())
                {
                    if (r.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(r.GetString()))
                    {
                        sourceRefs.Add(r.GetString()!.Trim());
                    }
                }
                if (sourceRefs.Count > MaxSourceRefs)
                {
                    error = $"'source_refs' exceeds {MaxSourceRefs} entries.";
                    return false;
                }
            }

            args = new EmailDraftArgs(
                subject.Trim(),
                bodyText!,
                to,
                cc,
                IsHtml: format == "html",
                regardingTable,
                regardingRecordId,
                regardingName,
                sourceRefs,
                bodyReduced);
            return true;
        }
        catch (JsonException ex)
        {
            error = $"Tool arguments JSON is malformed: {ex.Message}";
            return false;
        }
    }

    private static bool TryReadEmailArray(
        JsonElement root, string property, bool required,
        out IReadOnlyList<string> values, out string? error)
    {
        values = Array.Empty<string>();
        error = null;

        if (!root.TryGetProperty(property, out var element) || element.ValueKind == JsonValueKind.Null)
        {
            if (required)
            {
                error = $"'{property}' is required: an array with at least one recipient email address.";
                return false;
            }
            return true;
        }

        if (element.ValueKind != JsonValueKind.Array)
        {
            error = $"'{property}' must be an array of email address strings.";
            return false;
        }

        var list = new List<string>();
        foreach (var entry in element.EnumerateArray())
        {
            var address = entry.ValueKind == JsonValueKind.String ? entry.GetString()?.Trim() : null;
            if (string.IsNullOrWhiteSpace(address))
            {
                continue;
            }
            // Light shape check only — full validation belongs to the Communication service
            // at (user-initiated) send time.
            var at = address!.IndexOf('@');
            if (at <= 0 || at == address.Length - 1)
            {
                error = $"'{property}' contains an entry that is not an email address.";
                return false;
            }
            list.Add(address);
        }

        if (required && list.Count == 0)
        {
            error = $"'{property}' must contain at least one recipient email address.";
            return false;
        }
        if (list.Count > MaxRecipients)
        {
            error = $"'{property}' exceeds {MaxRecipients} recipients.";
            return false;
        }

        values = list;
        return true;
    }

    // ── helpers ───────────────────────────────────────────────────────────────

    private ToolResult LogOutcome(ChatInvocationContext context, EmailDraftArgs args, ToolResult result, Stopwatch stopwatch)
    {
        stopwatch.Stop();
        // ADR-015 / NFR-07: counts + outcome + duration + deterministic IDs only — never
        // subject/body text or email addresses.
        _logger.LogInformation(
            "[email.draft][ADR-015] outcome={Outcome} recipientCount={RecipientCount} sourceRefCount={SourceRefCount} " +
            "hasRegarding={HasRegarding} decisionId={DecisionId} durationMs={DurationMs}",
            result.Success ? "ok" : result.ErrorCode, args.To.Count, args.SourceRefs.Count,
            args.RegardingRecordId.HasValue, context.DecisionId, stopwatch.ElapsedMilliseconds);
        return result;
    }

    private ToolResult MapClientError(AnalysisTool tool, DataverseUserResponse response, DateTimeOffset startedAt) =>
        ToolResult.Error(
            HandlerId, tool.Id, tool.Name,
            response.ErrorMessage ?? "Dataverse request failed.",
            response.ErrorCode,
            Timed(startedAt));

    /// <summary>
    /// Task 017 (2d-4, ADR-019, NFR-07): a <see cref="Sprk.Bff.Api.Services.RecordCreation.RecordCreationService"/> refusal
    /// in this tool's error contract — the Office precedent (<c>OfficeService.MapQuickCreateRefusal</c>): each refusal KIND
    /// keeps the tool code the owned create (<c>OwnedChildWrite.CreateAsync</c>, deleted in 017) gave for it; only the text comes from the
    /// shared map (<see cref="Sprk.Bff.Api.Services.RecordCreation.RecordCreationProblemMap"/>), which never carries upstream
    /// text and renders a not-found or denied record as one uniform body.
    /// <list type="bullet">
    /// <item>a question asked as the caller that failed (WhoAmI, a check, the mapper): the failure's own code;</item>
    /// <item>a record the caller may not use, their own rights, a server-owned column: <c>AccessDenied</c>;</item>
    /// <item>a payload the service refuses (including <c>record_creation.stamp_underivable</c>): <c>VALIDATION_FAILED</c>;</item>
    /// <item>no owner (the resolver's refusal) and any other coded refusal: that code, carried;</item>
    /// <item>a check or a read that could not be made (including <c>record_creation.stamp_unavailable</c>), a refusal with no
    /// decision, a conflict: <c>INTERNAL_ERROR</c>, as a fault in the owned create surfaced before.</item>
    /// </list>
    /// </summary>
    internal static (string? Code, string Message) RefusalCodeAndText(
        Sprk.Bff.Api.Services.RecordCreation.RecordCreationRefusal refusal, string correlationId)
    {
        ArgumentNullException.ThrowIfNull(refusal);
        var text = Sprk.Bff.Api.Services.RecordCreation.RecordCreationProblemMap.ToProblemDetails(
            refusal, CommunicationTable, string.IsNullOrWhiteSpace(correlationId) ? Guid.NewGuid().ToString("N") : correlationId)
            .Detail ?? "The draft was NOT created.";
        var code = refusal switch
        {
            // Task 017 review F-6 (NFR-07): a Dataverse failure asked as the caller is passed through as it was (MapClientError
            // gave the result the failure's own ErrorCode, null included), never as a code of this tool's own.
            { Kind: Sprk.Bff.Api.Services.RecordCreation.RecordCreationRefusalKind.Upstream, ClientFailure: { } upstream } =>
                upstream.ErrorCode,
            {
                Kind: Sprk.Bff.Api.Services.RecordCreation.RecordCreationRefusalKind.PrincipalUnresolved
                or Sprk.Bff.Api.Services.RecordCreation.RecordCreationRefusalKind.Upstream
            } =>
                refusal.ClientFailure?.ErrorCode ?? ToolErrorCodes.InternalError,
            {
                Kind: Sprk.Bff.Api.Services.RecordCreation.RecordCreationRefusalKind.NotFoundOrDenied
                or Sprk.Bff.Api.Services.RecordCreation.RecordCreationRefusalKind.BlockedColumn
            } =>
                DataverseUserClientErrorCodes.AccessDenied,
            {
                Kind: Sprk.Bff.Api.Services.RecordCreation.RecordCreationRefusalKind.Forbidden,
                Code: Sprk.Bff.Api.Services.RecordCreation.RecordCreationRefusal.DeniedCode
            } =>
                DataverseUserClientErrorCodes.AccessDenied,
            { Kind: Sprk.Bff.Api.Services.RecordCreation.RecordCreationRefusalKind.Invalid } => ToolErrorCodes.ValidationFailed,
            {
                Kind: Sprk.Bff.Api.Services.RecordCreation.RecordCreationRefusalKind.OwnerUnresolved
                or Sprk.Bff.Api.Services.RecordCreation.RecordCreationRefusalKind.Forbidden
            } => refusal.Code,
            _ => ToolErrorCodes.InternalError,
        };
        return (code, text);
    }

    private ToolResult RefusalError(
        AnalysisTool tool, Sprk.Bff.Api.Services.RecordCreation.RecordCreationRefusal refusal, string correlationId,
        DateTimeOffset startedAt)
    {
        var (code, message) = RefusalCodeAndText(refusal, correlationId);
        _logger.LogWarning("[email.draft] the draft was refused: {Kind} {Code} (correlationId={CorrelationId})",
            refusal.Kind, refusal.Code, correlationId);
        return ToolResult.Error(HandlerId, tool.Id, tool.Name, message, code, Timed(startedAt));
    }

    private ToolResult Error(AnalysisTool tool, string message, string code, DateTimeOffset startedAt) =>
        ToolResult.Error(HandlerId, tool.Id, tool.Name, message, code, Timed(startedAt));

    private static ToolExecutionMetadata Timed(DateTimeOffset startedAt) =>
        new() { StartedAt = startedAt, CompletedAt = DateTimeOffset.UtcNow };

    private static string? ReadString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;

    private static string? GetString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength];
}
