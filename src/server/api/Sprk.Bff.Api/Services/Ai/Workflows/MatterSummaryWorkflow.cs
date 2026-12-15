using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Ai.LinearConsumers;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Finance;
using Sprk.Bff.Api.Services.Signals;

namespace Sprk.Bff.Api.Services.Ai.Workflows;

// =====================================================================================================================
// spaarkeai-mcp-bff-api-r2 task 032b (spec FR-10; notes/032-design.md Design item 2).
//
// PLACEMENT JUSTIFICATION (CLAUDE.md section 10; .claude/constraints/bff-extensions.md). An in-zone AI class (Services/Ai,
// ADR-013) discovered by the existing ICodedWorkflow assembly scan: no package, no endpoint, no background work, no store.
// The only DI lines are the concrete registration and its ADR-032 Null peer, the way DailyBriefingNarrator registers.
//
// COMPONENT JUSTIFICATION (CLAUDE.md section 11).
//   Existing: the Daily Briefing coded composite (collector + narrator), ActionRunner (the prompted executor),
//     IFinanceSummaryService + FinanceAuthorizationFilter.AuthorizeMatterFinanceReadAsync (the matter finance read and its
//     rule), InternalPlaneDocumentNarrowing (the document hide decision), and the sum-chat-v1 output schema.
//   Extension: all of them are called unchanged. ADR-039 (2026-11-25 amendment) says a multi-step capability is a coded
//     workflow plus a prompted Action, never a new node graph, so the new type is this workflow and nothing else.
//   Cost of doing nothing: the matter-summary Binding has no producer that reads the matter itself, so Copilot and the
//     Console cannot generate a matter's summary (FR-10 fails).
// =====================================================================================================================

/// <summary>
/// The coded capability behind Action <c>SUM-MATTER@v1</c> (<c>sprk_workflowclass = MatterSummaryWorkflow</c>): an AI summary
/// of ONE matter, the invocation's server-set host record. It collects the matter's facts as the caller, then narrates them
/// through the prompted Action <see cref="NarrateActionCode"/>, whose output is the <c>sum-chat-v1</c> shape
/// (<c>tldr[1..3]</c>, <c>summary</c> of at most 2,000 characters, <c>keywords</c>, <c>entities</c>).
/// </summary>
/// <remarks>
/// <para><b>Subject.</b> The matter is <see cref="CodedWorkflowContext.HostRecord"/>, which the dispatch seam takes from the
/// session the server holds. <see cref="CodedWorkflowContext.ArgumentsJson"/> is never read (the Action's input schema is
/// <c>{}</c>), so neither the caller nor the model can point the workflow at another record. A missing host, or one that is not
/// a matter, is refused before any Dataverse call.</para>
/// <para><b>Reads, all as the caller (ADR-028 A10).</b> Every record read goes through <see cref="IDataverseUserClient"/>, so
/// Dataverse applies the caller's security: the matter's own columns (<see cref="MatterColumns"/>, none field-secured), the
/// names of its type, practice area, people and firms, the latest <see cref="MaxEvents"/> events regarding it, and the latest
/// <see cref="MaxDocuments"/> active documents filed under it with their existing <c>sprk_filetldr</c> / <c>sprk_filesummary</c>.
/// The document rows are then trimmed by <see cref="InternalPlaneDocumentNarrowing.ForCallerAsync"/>, as every internal-plane
/// document list is. Finance is read only when THE matter finance rule allows the caller
/// (<see cref="FinanceAuthorizationFilter.AuthorizeMatterFinanceReadAsync"/>, the rule of the REST summary route and of
/// <c>spaarke_get_matter_finance</c>); then <see cref="IFinanceSummaryService"/> is called as those callers call it, and, only when the
/// request has a signed-in caller, <see cref="IMatterFinanceAlertReader"/> reads the alerts the caller can see (ebilling-r1 task 201). A matter
/// the caller cannot read and one that does not exist fail alike. A secondary section that cannot be read is marked
/// unavailable in the input (the prompt says not to infer from it) rather than failing the whole summary, EXCEPT when the
/// caller's token could not be exchanged (<see cref="DataverseUserClientErrorCodes.OboExchangeFailed"/>) on any caller read:
/// then nothing more can be read as the caller, and the summary fails closed with <see cref="DataverseCallerTokenException"/>
/// (<see cref="CallerTokenFailedCode"/>), which a detached run ends as its sign-in-again answer (task 032 review).</para>
/// <para><b>Bounded input.</b> See <see cref="MaxPromptInputChars"/>.</para>
/// <para><b>Output.</b> The narrator's structured output is normalized to exactly the <c>sum-chat-v1</c> shape
/// (<see cref="NormalizeOutput"/>): a structurally wrong output fails; over-long text is clipped to the schema's limits.</para>
/// <para><b>ADR-015.</b> Logs carry ids, counts, error codes and timings, never row content.</para>
/// <para>Non-sealed only for the ADR-032 kill-switch peer <see cref="NullMatterSummaryWorkflow"/> (compound AI gate OFF).</para>
/// </remarks>
[WorkflowHost(WorkflowHost.InRequest)] // Task 061 (FR-26): runs inside the request; no fan-out, no timer.
public class MatterSummaryWorkflow : ICodedWorkflow
{
    /// <summary>The prompted Action that narrates the collected facts (<c>sprk_analysisaction.sprk_actioncode</c>).</summary>
    internal const string NarrateActionCode = "SUM-MATTER-NARRATE@v1";

    /// <summary>The only host entity this workflow summarizes.</summary>
    internal const string MatterEntityType = "sprk_matter";

    /// <summary>The run label the prompted executor logs (identifier only).</summary>
    internal const string RunConsumerType = "matter-summary";

    /// <summary>The surface label the document narrowing logs (no ids).</summary>
    internal const string NarrowingSurface = "matter-summary";

    // ── Refusal and failure codes (the first token of every exception message this workflow throws) ──
    internal const string HostRequiredCode = "matter-summary.host-required";
    internal const string HostNotMatterCode = "matter-summary.host-not-matter";
    internal const string MatterNotFoundCode = "matter-summary.matter-not-found";
    internal const string MatterUnreadableCode = "matter-summary.matter-read-failed";
    internal const string NarrateActionMissingCode = "matter-summary.narrate-action-missing";
    internal const string OutputInvalidCode = "matter-summary.output-invalid";
    internal const string CallerTokenFailedCode = "matter-summary.caller-token-failed";

    // ── Input bounds ─────────────────────────────────────────────────────────────────────────────────────────────────
    // The prompt input is bounded BY CONSTRUCTION: every list has a row cap (the Dataverse query asks for at most that many
    // rows, and the parse takes at most that many again) and every free-text field has a character cap (Clip). The worst case
    // (every row present, every field at its cap) stays under MaxPromptInputChars both as the operand and as the indented
    // "## Input" section PromptInputSection renders for the model, and the unit test
    // MatterSummaryWorkflowTests.WorstCaseInput_StaysUnderTheInputBound pins that arithmetic, so a future cap change that
    // breaks the bound fails the test suite rather than a run.
    internal const int MaxEvents = 20;
    internal const int MaxDocuments = 20;
    internal const int MaxSignals = 10;
    internal const int MaxPeoplePerRole = 2;
    internal const int MaxNameChars = 160;
    internal const int MaxCodeChars = 60;
    internal const int MaxDescriptionChars = 1_500;
    internal const int MaxHealthChars = 1_000;
    internal const int MaxEventDescriptionChars = 240;
    internal const int MaxDocumentTldrChars = 280;
    internal const int MaxDocumentSummaryChars = 500;

    /// <summary>The ceiling the serialized prompt input stays under (characters; about 12k tokens at chars/4).</summary>
    internal const int MaxPromptInputChars = 48_000;

    // ── Output bounds (infra/dataverse/outputschemas/sum-chat-v1.schema.json) ────────────────────────────────────────────
    internal const int MaxTldrItems = 3;
    internal const int MaxTldrChars = 140;
    internal const int MaxSummaryChars = 2_000;

    private const int StateActive = 0;
    private const int StateInactive = 1;

    /// <summary>
    /// The matter columns read (as the caller). Field-secured columns are not selected: the secured person stamps on core records
    /// are <see cref="SecuredColumns"/>, and none of these is secured (docs/data-model/sprk_matter-related-tables.md; the date
    /// columns are the Date Only set PredicateCompiler.DateOnlyColumns verifies against the live schema).
    /// </summary>
    internal static readonly string[] MatterColumns =
    [
        "sprk_mattername", "sprk_matternumber", "sprk_matterdescription", "statecode",
        "sprk_openeddate", "sprk_closeddate", "sprk_nextreviewdate", "createdon",
        "sprk_performancesummary",
        "_sprk_mattertype_value", "_sprk_practicearea_value",
        "_sprk_assignedattorney1_value", "_sprk_assignedattorney2_value",
        "_sprk_assignedparalegal1_value", "_sprk_assignedparalegal2_value",
        "_sprk_assignedlawfirm1_value", "_sprk_assignedlawfirm2_value",
        "_sprk_assignedtointernal_value",
    ];

    /// <summary>The <c>sprk_event</c> columns read (docs/data-model/sprk_event-related-tables.md).</summary>
    internal static readonly string[] EventColumns =
        ["sprk_eventname", "sprk_eventtypecode", "sprk_description", "sprk_duedate", "sprk_completeddate", "statecode", "createdon"];

    /// <summary>The <c>sprk_document</c> columns read: the name and the summaries the document profile already wrote.</summary>
    internal static readonly string[] DocumentColumns =
        ["sprk_documentid", "sprk_documentname", "sprk_filetldr", "sprk_filesummary", "createdon"];

    /// <summary>The field-secured person stamps on core records (docs/data-model/sprk_createdbycontact.md). Never selected.</summary>
    internal static readonly string[] SecuredColumns = ["sprk_createdbyperson", "sprk_createdbycontact"];

    private static readonly JsonSerializerOptions InputSerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly IDataverseUserClient _dataverse;
    private readonly AnalysisActionService _actions;
    private readonly IActionRunner _actionRunner;
    private readonly IFinanceSummaryService _finance;
    private readonly IMatterFinanceAlertReader _alerts;
    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly ILogger<MatterSummaryWorkflow> _logger;

    public MatterSummaryWorkflow(
        IDataverseUserClient dataverse,
        AnalysisActionService actions,
        IActionRunner actionRunner,
        IFinanceSummaryService finance,
        IMatterFinanceAlertReader alerts,
        IHttpContextAccessor httpContextAccessor,
        ILogger<MatterSummaryWorkflow> logger)
    {
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        _actions = actions ?? throw new ArgumentNullException(nameof(actions));
        _actionRunner = actionRunner ?? throw new ArgumentNullException(nameof(actionRunner));
        _finance = finance ?? throw new ArgumentNullException(nameof(finance));
        _alerts = alerts ?? throw new ArgumentNullException(nameof(alerts));
        _httpContextAccessor = httpContextAccessor ?? throw new ArgumentNullException(nameof(httpContextAccessor));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Constructor for <see cref="NullMatterSummaryWorkflow"/> only (ADR-032): the compound-OFF host has no
    /// <see cref="AnalysisActionService"/>, so the peer is built without dependencies and never reads the nulled fields.
    /// </summary>
    protected MatterSummaryWorkflow(ILogger<MatterSummaryWorkflow> logger)
    {
        _dataverse = null!;
        _actions = null!;
        _actionRunner = null!;
        _finance = null!;
        _alerts = null!;
        _httpContextAccessor = null!;
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public string WorkflowClassRef => nameof(MatterSummaryWorkflow);

    /// <inheritdoc />
    /// <returns>The normalized <c>sum-chat-v1</c> output as a <see cref="JsonElement"/>.</returns>
    public virtual async Task<object?> ExecuteAsync(CodedWorkflowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        // Refuse before any Dataverse call: the subject is the server-set host record, and only a matter.
        var host = context.HostRecord
            ?? throw new InvalidOperationException(
                $"{HostRequiredCode}: a matter summary runs on the matter the session is hosted on, and this invocation has no host record.");
        if (!host.IsEntityType(MatterEntityType))
        {
            throw new InvalidOperationException(
                $"{HostNotMatterCode}: a matter summary runs only on a matter; this invocation is hosted on another record type.");
        }

        var matterId = host.RecordId;
        var startedAt = DateTimeOffset.UtcNow;

        var input = await CollectAsync(matterId, cancellationToken).ConfigureAwait(false);
        var inputElement = ToOperand(input);

        var action = await _actions.GetActionByCodeAsync(NarrateActionCode, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException(
                $"{NarrateActionMissingCode}: the Action {NarrateActionCode} is not in the catalog.");

        var boundInputs = new BoundInputs
        {
            Context = ContextEnvelopeReferenceProducer.Assemble(),
            Operand = new ResolvedOperand
            {
                Channel = OperandChannel.Input,
                Kind = OperandKind.PreResolved,
                Input = inputElement,
            },
        };
        var runContext = new LinearRunContext
        {
            ConsumerType = RunConsumerType,
            CorrelationId = _httpContextAccessor.HttpContext?.TraceIdentifier,
        };

        var raw = await _actionRunner.RunAsync(action, boundInputs, runContext, cancellationToken).ConfigureAwait(false);
        var output = NormalizeOutput(raw);

        _logger.LogInformation(
            "MatterSummaryWorkflow completed for matter {MatterId} in {DurationMs}ms: events={EventCount} documents={DocumentCount} " +
            "finance={FinanceAvailable} health={HealthAvailable} inputChars={InputChars}",
            matterId, (long)(DateTimeOffset.UtcNow - startedAt).TotalMilliseconds,
            input.Events.Items.Count, input.Documents.Items.Count, input.Finance.Available, input.Health.Available,
            inputElement.GetRawText().Length);

        return output;
    }

    // ── Collector ────────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Reads every section as the caller and returns the bounded prompt input.</summary>
    private async Task<MatterSummaryInput> CollectAsync(Guid matterId, CancellationToken ct)
    {
        var matterResponse = await _dataverse
            .GetAsync($"sprk_matters({matterId:D})?$select={string.Join(",", MatterColumns)}", ct)
            .ConfigureAwait(false);
        FailClosedOnTokenExchange(matterResponse);
        if (!matterResponse.IsSuccess || matterResponse.Body is not { ValueKind: JsonValueKind.Object } matterRow)
        {
            // A matter the caller cannot read and one that does not exist fail alike (no existence oracle).
            if (matterResponse.ErrorCode is DataverseUserClientErrorCodes.NotFound or DataverseUserClientErrorCodes.AccessDenied)
            {
                throw new InvalidOperationException($"{MatterNotFoundCode}: the matter was not found.");
            }

            throw new InvalidOperationException(
                $"{MatterUnreadableCode}: the matter could not be read ({matterResponse.ErrorCode ?? "no body"}).");
        }

        var typeName = await ReadNameAsync("sprk_mattertype_refs", "sprk_mattertypename",
            GuidOf(matterRow, "_sprk_mattertype_value"), ct).ConfigureAwait(false);
        var practiceAreaName = await ReadNameAsync("sprk_practicearea_refs", "sprk_practiceareaname",
            GuidOf(matterRow, "_sprk_practicearea_value"), ct).ConfigureAwait(false);

        var attorneyIds = Ids(matterRow, "_sprk_assignedattorney1_value", "_sprk_assignedattorney2_value");
        var paralegalIds = Ids(matterRow, "_sprk_assignedparalegal1_value", "_sprk_assignedparalegal2_value");
        var internalIds = Ids(matterRow, "_sprk_assignedtointernal_value");
        var firmIds = Ids(matterRow, "_sprk_assignedlawfirm1_value", "_sprk_assignedlawfirm2_value");

        var contactNames = await ReadNamesAsync("contacts", "contactid", "fullname",
            attorneyIds.Concat(paralegalIds).Concat(internalIds).Distinct().ToList(), ct).ConfigureAwait(false);
        var firmNames = await ReadNamesAsync("sprk_organizations", "sprk_organizationid", "sprk_organizationname",
            firmIds, ct).ConfigureAwait(false);

        var matter = BuildMatterFacts(matterRow, typeName, practiceAreaName,
            NamesOf(attorneyIds, contactNames), NamesOf(paralegalIds, contactNames),
            NamesOf(firmIds, firmNames), NamesOf(internalIds, contactNames).FirstOrDefault());

        var health = BuildHealth(Str(matterRow, "sprk_performancesummary"));
        var events = await ReadEventsAsync(matterId, ct).ConfigureAwait(false);
        var documents = await ReadDocumentsAsync(matterId, ct).ConfigureAwait(false);
        var finance = await ReadFinanceAsync(matterId, ct).ConfigureAwait(false);

        return new MatterSummaryInput(matter, health, finance, events, documents);
    }

    private async Task<string?> ReadNameAsync(string entitySet, string nameColumn, Guid? id, CancellationToken ct)
    {
        if (id is null)
        {
            return null;
        }

        var response = await _dataverse.GetAsync($"{entitySet}({id.Value:D})?$select={nameColumn}", ct).ConfigureAwait(false);
        FailClosedOnTokenExchange(response);
        if (!response.IsSuccess || response.Body is not { ValueKind: JsonValueKind.Object } row)
        {
            LogSectionUnavailable(entitySet, response.ErrorCode);
            return null;
        }

        return Clip(Str(row, nameColumn), MaxNameChars);
    }

    /// <summary>One caller read of the names of <paramref name="ids"/> (an OR filter over at most a handful of ids).</summary>
    private async Task<IReadOnlyDictionary<Guid, string>> ReadNamesAsync(
        string entitySet, string idColumn, string nameColumn, IReadOnlyList<Guid> ids, CancellationToken ct)
    {
        if (ids.Count == 0)
        {
            return new Dictionary<Guid, string>();
        }

        var filter = string.Join(" or ", ids.Select(id => $"{idColumn} eq {id:D}"));
        var response = await _dataverse
            .GetAsync($"{entitySet}?$select={idColumn},{nameColumn}&$filter={filter}", ct)
            .ConfigureAwait(false);
        FailClosedOnTokenExchange(response);
        if (!response.IsSuccess)
        {
            LogSectionUnavailable(entitySet, response.ErrorCode);
            return new Dictionary<Guid, string>();
        }

        var names = new Dictionary<Guid, string>();
        foreach (var row in Rows(response.Body))
        {
            if (GuidOf(row, idColumn) is { } id && Clip(Str(row, nameColumn), MaxNameChars) is { } name)
            {
                names[id] = name;
            }
        }

        return names;
    }

    private async Task<EventsSection> ReadEventsAsync(Guid matterId, CancellationToken ct)
    {
        var response = await _dataverse.GetAsync(
            $"sprk_events?$select={string.Join(",", EventColumns)}" +
            $"&$filter=_sprk_regardingmatter_value eq {matterId:D}&$orderby=createdon desc&$top={MaxEvents}", ct)
            .ConfigureAwait(false);
        FailClosedOnTokenExchange(response);
        if (!response.IsSuccess)
        {
            LogSectionUnavailable("sprk_events", response.ErrorCode);
            return EventsSection.Unavailable;
        }

        return new EventsSection(true, Rows(response.Body).Take(MaxEvents).Select(BuildEventFact).ToList());
    }

    private async Task<DocumentsSection> ReadDocumentsAsync(Guid matterId, CancellationToken ct)
    {
        var response = await _dataverse.GetAsync(
            $"sprk_documents?$select={string.Join(",", DocumentColumns)}" +
            $"&$filter=_sprk_matter_value eq {matterId:D} and statecode eq {StateActive}&$orderby=createdon desc&$top={MaxDocuments}", ct)
            .ConfigureAwait(false);
        FailClosedOnTokenExchange(response);
        if (!response.IsSuccess)
        {
            LogSectionUnavailable("sprk_documents", response.ErrorCode);
            return DocumentsSection.Unavailable;
        }

        var rows = Rows(response.Body).Take(MaxDocuments).ToList();
        if (rows.Count == 0)
        {
            return new DocumentsSection(true, []);
        }

        // THE internal-plane document narrowing, once over the list (as ListDocumentsTool and the container list routes do): a
        // caller who is not a resolved internal systemuser sees only the documents it does not hide. No request context means
        // the decision cannot be made, so the section is withheld (fail closed).
        var http = _httpContextAccessor.HttpContext;
        if (http is null)
        {
            LogSectionUnavailable("sprk_documents", "no-request-context");
            return DocumentsSection.Unavailable;
        }

        var visibility = await InternalPlaneDocumentNarrowing
            .ForCallerAsync(http, rows.Select(r => GuidOf(r, "sprk_documentid")?.ToString()), NarrowingSurface, _logger)
            .ConfigureAwait(false);

        return new DocumentsSection(true, rows
            .Where(r => visibility.IsShown(GuidOf(r, "sprk_documentid")?.ToString()))
            .Select(BuildDocumentFact)
            .ToList());
    }

    private async Task<FinanceSection> ReadFinanceAsync(Guid matterId, CancellationToken ct)
    {
        // THE matter finance rule (step 0, then finance.read on the matter, as the caller). A refusal is not a failure of the
        // summary: the section is unavailable and the service is not called.
        var authorization = await FinanceAuthorizationFilter
            .AuthorizeMatterFinanceReadAsync(_httpContextAccessor.HttpContext, matterId, ct)
            .ConfigureAwait(false);
        if (!authorization.IsAllowed)
        {
            LogSectionUnavailable("finance", authorization.ReasonCode ?? authorization.Outcome.ToString());
            return FinanceSection.Unavailable;
        }

        try
        {
            var summary = await _finance.GetSummaryAsync(matterId, ct).ConfigureAwait(false);
            return BuildFinance(summary, summary is null ? null : await ReadAlertsAsync(matterId, ct).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The exception type only (ADR-015: a Dataverse message can carry ids and amounts).
            LogSectionUnavailable("finance", ex.GetType().Name);
            return FinanceSection.Unavailable;
        }
    }

    /// <summary>
    /// ebilling-r1 task 201 (design D5): the matter's open spend and budget alerts the caller can see, read AS THE CALLER through
    /// <see cref="IMatterFinanceAlertReader"/>, and only when the request has a signed-in caller. With no caller (a background run) nothing is
    /// read, and with any answer but a successful read the alerts are null: the narrator is told nothing about alerts (ontology-r1
    /// condition 6: no app-only fallback). The reader answers its own faults as "not available"; a fault it lets through is the same.
    /// </summary>
    private async Task<MatterFinanceAlerts?> ReadAlertsAsync(Guid matterId, CancellationToken ct)
    {
        var user = _httpContextAccessor.HttpContext?.User;
        if (!DecisionCapability.HasSignedInCaller(user))
        {
            return null;
        }

        try
        {
            var read = await _alerts.ReadAsync(matterId, user, ct).ConfigureAwait(false);
            return read.Outcome == MatterFinanceAlertOutcome.Ok ? read : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogSectionUnavailable("finance-alerts", ex.GetType().Name);
            return null;
        }
    }

    /// <summary>
    /// Task 032 review (ADR-052 condition 5): a caller read whose token exchange failed stops the summary. Nothing more can be read as the
    /// caller, so the section is not marked unavailable and narrated around; a detached run ends as its sign-in-again answer.
    /// </summary>
    private static void FailClosedOnTokenExchange(DataverseUserResponse response)
    {
        if (DataverseCallerTokenException.IsExchangeFailure(response))
        {
            throw new DataverseCallerTokenException(
                $"{CallerTokenFailedCode}: the caller's access to Dataverse could not be obtained, so the matter summary stops.", response);
        }
    }

    private void LogSectionUnavailable(string section, string? reason) =>
        _logger.LogWarning(
            "MatterSummaryWorkflow: section {Section} is unavailable ({Reason}); the summary is narrated without it",
            section, reason ?? "unknown");

    // ── Pure builders (unit-tested in tests/unit/domain/Ai/Workflows) ────────────────────────────────────────────────────

    internal static MatterFacts BuildMatterFacts(
        JsonElement row, string? typeName, string? practiceAreaName,
        IReadOnlyList<string> attorneys, IReadOnlyList<string> paralegals, IReadOnlyList<string> lawFirms, string? internalAssignee) =>
        new()
        {
            Name = Clip(Str(row, "sprk_mattername"), MaxNameChars),
            Number = Clip(Str(row, "sprk_matternumber"), MaxCodeChars),
            Type = typeName,
            PracticeArea = practiceAreaName,
            Description = Clip(Str(row, "sprk_matterdescription"), MaxDescriptionChars),
            Status = Int(row, "statecode") switch
            {
                StateActive => "Active",
                StateInactive => "Inactive",
                _ => null,
            },
            OpenedOn = DateOnlyOf(row, "sprk_openeddate"),
            ClosedOn = DateOnlyOf(row, "sprk_closeddate"),
            NextReviewOn = DateOnlyOf(row, "sprk_nextreviewdate"),
            CreatedOn = DateOnlyOf(row, "createdon"),
            Attorneys = attorneys.Take(MaxPeoplePerRole).ToList(),
            Paralegals = paralegals.Take(MaxPeoplePerRole).ToList(),
            LawFirms = lawFirms.Take(MaxPeoplePerRole).ToList(),
            InternalAssignee = internalAssignee,
        };

    /// <summary>
    /// The health text from <c>sprk_matter.sprk_performancesummary</c>: the matter-health envelope's <c>body</c> narrative (which
    /// states the composite grade), a work-product envelope's <c>payload.summary</c>, a bare <c>summary</c>, or the column's plain
    /// text. A JSON value with none of those, or an empty column, gives no health section.
    /// </summary>
    internal static HealthSection BuildHealth(string? performanceSummary)
    {
        if (string.IsNullOrWhiteSpace(performanceSummary))
        {
            return HealthSection.Unavailable;
        }

        var trimmed = performanceSummary.Trim();
        if (trimmed.StartsWith('{'))
        {
            try
            {
                using var doc = JsonDocument.Parse(trimmed);
                var root = doc.RootElement;
                var text = root.ValueKind != JsonValueKind.Object
                    ? null
                    : Str(root, "body")
                      ?? (root.TryGetProperty("payload", out var payload) && payload.ValueKind == JsonValueKind.Object
                          ? Str(payload, "summary")
                          : null)
                      ?? Str(root, "summary");
                return string.IsNullOrWhiteSpace(text)
                    ? HealthSection.Unavailable
                    : new HealthSection(true, Clip(text, MaxHealthChars));
            }
            catch (JsonException)
            {
                // Not JSON after all: fall through to plain text.
            }
        }

        return new HealthSection(true, Clip(trimmed, MaxHealthChars));
    }

    internal static EventFact BuildEventFact(JsonElement row) => new()
    {
        Name = Clip(Str(row, "sprk_eventname"), MaxNameChars),
        Type = Clip(Str(row, "sprk_eventtypecode"), MaxCodeChars),
        Status = Int(row, "statecode") switch
        {
            StateActive => "open",
            StateInactive => "closed",
            _ => null,
        },
        DueOn = DateOnlyOf(row, "sprk_duedate"),
        CompletedOn = DateOnlyOf(row, "sprk_completeddate"),
        CreatedOn = DateOnlyOf(row, "createdon"),
        Description = Clip(Str(row, "sprk_description"), MaxEventDescriptionChars),
    };

    internal static DocumentFact BuildDocumentFact(JsonElement row) => new()
    {
        Name = Clip(Str(row, "sprk_documentname"), MaxNameChars),
        Tldr = Clip(Str(row, "sprk_filetldr"), MaxDocumentTldrChars),
        Summary = Clip(Str(row, "sprk_filesummary"), MaxDocumentSummaryChars),
        CreatedOn = DateOnlyOf(row, "createdon"),
    };

    /// <summary>
    /// The finance totals the model may see: spend, budget, variance, velocity, and the caller's alerts' type and severity. The alert
    /// sentence and the recent invoice rows are left out (ADR-015). The alerts come from <paramref name="alerts"/> (ebilling-r1 task 201),
    /// never from the cached summary's own list (EB-D-277: it is always empty). Null <paramref name="alerts"/> (no caller, or the read did not
    /// succeed) is passed as nothing (null, omitted from the operand), so the narrator says nothing about alerts; a successful read with none
    /// is <c>[]</c>.
    /// </summary>
    internal static FinanceSection BuildFinance(FinanceSummaryDto? summary, MatterFinanceAlerts? alerts = null) =>
        summary is null
            ? FinanceSection.Unavailable
            : new FinanceSection(
                true,
                summary.CurrentSpend,
                summary.Budget,
                summary.BudgetVariance,
                summary.VelocityPct,
                alerts is not { Outcome: MatterFinanceAlertOutcome.Ok }
                    ? null
                    : alerts.Alerts
                        .Take(MaxSignals)
                        .Select(s => new SignalFact(Clip(s.SignalType, MaxCodeChars) ?? "", Clip(s.Severity, MaxCodeChars) ?? ""))
                        .ToList());

    /// <summary>The prompt operand: the collected facts as camelCase JSON, nulls omitted.</summary>
    internal static JsonElement ToOperand(MatterSummaryInput input) =>
        JsonSerializer.SerializeToElement(input, InputSerializerOptions);

    /// <summary>
    /// Normalizes the narrator's structured output to exactly the <c>sum-chat-v1</c> shape. A structural violation (not an
    /// object; <c>tldr</c> not a non-empty array of strings; <c>summary</c>, <c>keywords</c> not strings; <c>entities</c> without
    /// its two string arrays) throws, so nothing malformed is stored. Text over the schema's limits is clipped (Structured
    /// Outputs does not enforce <c>maxLength</c>/<c>maxItems</c>), and any extra property is dropped, so the result always
    /// validates against the schema.
    /// </summary>
    internal static JsonElement NormalizeOutput(JsonElement raw)
    {
        if (raw.ValueKind != JsonValueKind.Object)
        {
            throw Invalid("the output is not a JSON object");
        }

        if (!raw.TryGetProperty("tldr", out var tldrElement) || tldrElement.ValueKind != JsonValueKind.Array)
        {
            throw Invalid("tldr is missing or is not an array");
        }

        var tldr = new JsonArray();
        foreach (var item in tldrElement.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
            {
                throw Invalid("a tldr item is not a string");
            }

            if (tldr.Count < MaxTldrItems && Clip(item.GetString(), MaxTldrChars) is { } line)
            {
                tldr.Add(line);
            }
        }

        if (tldr.Count == 0)
        {
            throw Invalid("tldr has no non-empty item");
        }

        if (!raw.TryGetProperty("summary", out var summary) || summary.ValueKind != JsonValueKind.String)
        {
            throw Invalid("summary is missing or is not a string");
        }

        if (!raw.TryGetProperty("keywords", out var keywords) || keywords.ValueKind != JsonValueKind.String)
        {
            throw Invalid("keywords is missing or is not a string");
        }

        if (!raw.TryGetProperty("entities", out var entities) || entities.ValueKind != JsonValueKind.Object)
        {
            throw Invalid("entities is missing or is not an object");
        }

        // Declaration order is load-bearing for the TL;DR-first stream (sum-chat-v1): tldr, summary, keywords, entities.
        var normalized = new JsonObject
        {
            ["tldr"] = tldr,
            ["summary"] = Clip(summary.GetString(), MaxSummaryChars) ?? string.Empty,
            ["keywords"] = keywords.GetString() ?? string.Empty,
            ["entities"] = new JsonObject
            {
                ["organizations"] = StringArray(entities, "organizations"),
                ["persons"] = StringArray(entities, "persons"),
            },
        };

        return JsonSerializer.SerializeToElement(normalized);

        static JsonArray StringArray(JsonElement entities, string name)
        {
            if (!entities.TryGetProperty(name, out var array) || array.ValueKind != JsonValueKind.Array)
            {
                throw Invalid($"entities.{name} is missing or is not an array");
            }

            var result = new JsonArray();
            foreach (var item in array.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String)
                {
                    throw Invalid($"an entities.{name} item is not a string");
                }

                result.Add(item.GetString());
            }

            return result;
        }

        static InvalidOperationException Invalid(string reason) =>
            new($"{OutputInvalidCode}: the {NarrateActionCode} output does not match sum-chat-v1 ({reason}).");
    }

    // ── JSON helpers ─────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Trims <paramref name="value"/> and cuts it to at most <paramref name="max"/> characters (ending in an ellipsis when cut).
    /// Null or whitespace gives null.
    /// </summary>
    internal static string? Clip(string? value, int max)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        if (trimmed.Length <= max)
        {
            return trimmed;
        }

        var cut = max - 1;
        if (cut > 0 && char.IsHighSurrogate(trimmed[cut - 1]))
        {
            cut--;
        }

        return string.Concat(trimmed.AsSpan(0, cut), "…");
    }

    private static IEnumerable<JsonElement> Rows(JsonElement? body) =>
        body is { ValueKind: JsonValueKind.Object } b
        && b.TryGetProperty("value", out var value)
        && value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray()
            : [];

    private static string? Str(JsonElement row, string name) =>
        row.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;

    private static int? Int(JsonElement row, string name) =>
        row.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out var i) ? i : null;

    private static Guid? GuidOf(JsonElement row, string name) =>
        Guid.TryParse(Str(row, name), out var id) && id != Guid.Empty ? id : null;

    private static List<Guid> Ids(JsonElement row, params string[] columns) =>
        columns.Select(c => GuidOf(row, c)).OfType<Guid>().Distinct().ToList();

    private static List<string> NamesOf(IEnumerable<Guid> ids, IReadOnlyDictionary<Guid, string> names) =>
        ids.Select(id => names.TryGetValue(id, out var name) ? name : null).OfType<string>().ToList();

    private static string? DateOnlyOf(JsonElement row, string name) =>
        DateTimeOffset.TryParse(Str(row, name), CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var value)
            ? value.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : null;

    // ── Prompt input shape (the operand rendered under the Action's "## Input" section) ─────────────────────────────────────

    internal sealed record MatterSummaryInput(
        MatterFacts Matter, HealthSection Health, FinanceSection Finance, EventsSection Events, DocumentsSection Documents);

    internal sealed record MatterFacts
    {
        public string? Name { get; init; }
        public string? Number { get; init; }
        public string? Type { get; init; }
        public string? PracticeArea { get; init; }
        public string? Description { get; init; }
        public string? Status { get; init; }
        public string? OpenedOn { get; init; }
        public string? ClosedOn { get; init; }
        public string? NextReviewOn { get; init; }
        public string? CreatedOn { get; init; }
        public IReadOnlyList<string> Attorneys { get; init; } = [];
        public IReadOnlyList<string> Paralegals { get; init; } = [];
        public IReadOnlyList<string> LawFirms { get; init; } = [];
        public string? InternalAssignee { get; init; }
    }

    internal sealed record HealthSection(bool Available, string? Text)
    {
        public static HealthSection Unavailable { get; } = new(false, null);
    }

    internal sealed record FinanceSection(
        bool Available,
        decimal? CurrentSpend = null,
        decimal? Budget = null,
        decimal? BudgetVariance = null,
        decimal? VelocityPct = null,
        IReadOnlyList<SignalFact>? ActiveSignals = null)
    {
        /// <summary>What <see cref="VelocityPct"/> measures, passed beside it to the narrator (ebilling-r1 task 198). The summary's velocity is
        /// month to date, so early in a month it reads low (a "fall" that is only the month not being over yet). The narrator's prompt does
        /// not explain the figure, so the facts do.</summary>
        internal const string VelocityBasisText = "this month so far compared with all of last month; low early in a month";

        public static FinanceSection Unavailable { get; } = new(false);

        /// <summary>The basis of <see cref="VelocityPct"/>: present exactly when the velocity is (null is omitted from the operand).</summary>
        public string? VelocityBasis => VelocityPct is null ? null : VelocityBasisText;
    }

    internal sealed record SignalFact(string Type, string Severity);

    internal sealed record EventsSection(bool Available, IReadOnlyList<EventFact> Items)
    {
        public static EventsSection Unavailable { get; } = new(false, []);
    }

    internal sealed record EventFact
    {
        public string? Name { get; init; }
        public string? Type { get; init; }
        public string? Status { get; init; }
        public string? DueOn { get; init; }
        public string? CompletedOn { get; init; }
        public string? CreatedOn { get; init; }
        public string? Description { get; init; }
    }

    internal sealed record DocumentsSection(bool Available, IReadOnlyList<DocumentFact> Items)
    {
        public static DocumentsSection Unavailable { get; } = new(false, []);
    }

    internal sealed record DocumentFact
    {
        public string? Name { get; init; }
        public string? Tldr { get; init; }
        public string? Summary { get; init; }
        public string? CreatedOn { get; init; }
    }
}
