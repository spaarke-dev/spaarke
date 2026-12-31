using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Decisions;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Documents;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Records;
using Sprk.Bff.Api.Services.Records.Jobs;
using Sprk.Bff.Api.Services.Signals;

namespace Sprk.Bff.Api.Api.Mcp.LegalOperations.Records;

// =====================================================================================================================
// spaarkeai-mcp-bff-api-r3 task 024 (spec FR-01, FR-03 a, FR-15, NFR-02, NFR-05, NFR-06; ADR-009, ADR-015, ADR-028 A10, ADR-044).
//
// PLACEMENT JUSTIFICATION (CLAUDE.md section 10; .claude/constraints/bff-extensions.md; spec "Placement & New Components"). A thin,
// read-only, app-only MCP adapter inside the BFF over the draft store (task 011) on the /mcp/legal-operations host: no package, no DI
// registration (found by [McpArea]), no background work, no AI-internal type, no write.
//
// COMPONENT JUSTIFICATION (CLAUDE.md section 11).
//   Existing: RecordDraftStore.GetAsync (the caller-keyed read), GetRecordCardTool's app-only shape.
//   Extension: the store is reused unchanged; this tool adds only the argument check and the widget's view of the draft.
//   Cost of doing nothing: the create widget (task 029) cannot read the hints, the staged files or the pre-fill stage and result, so the
//     form cannot be seeded or show progress (FR-03 a, FR-04).
// =====================================================================================================================

/// <summary>
/// <c>spaarke_get_record_draft</c>: one create draft of the signed-in caller, for the record create widget: its record type, the hints, the
/// staged files' names and sizes, and the pre-fill stage and result. App-only (<c>_meta.ui.visibility = ["app"]</c>): file names and values
/// never reach the model. Read-only.
/// </summary>
/// <remarks>
/// <para><b>As the caller (ADR-009, ADR-028 A10).</b> The draft is read under the caller's <c>tid</c> + <c>oid</c> + draft id
/// (<see cref="RecordDraftStore.GetAsync"/>): another caller's draft, another tenant's, an expired one and an unknown id are one
/// <see cref="RecordDraftStore.NotFoundReasonCode"/>. No caller is <c>UserContextRequired</c>. No authorization decision is in the draft:
/// the commit decides again.</para>
/// <para><b>Result.</b> <c>{ draftId, recordType, hints, files[{ fileId, name, contentType, sizeBytes }], preFill{ stage, reasonCode?, fields? }?, expiresAt }</c>;
/// stages are <c>queued, reading, extracting, done, nothing_found, not_configured, failed</c>. Each value is cut to a byte budget, so the result
/// stays under 64 KiB (NFR-02). Logs carry the tool, outcome, latency, the file count and the correlation id; never a value (NFR-05).</para>
/// </remarks>
[McpArea(McpEndpoints.LegalOperationsArea)]
[Authorize]
internal sealed class GetRecordDraftTool : McpToolDefinition
{
    internal const string ToolName = "spaarke_get_record_draft";

    internal const string DraftIdArgument = "draftId";

    /// <summary>The longest pre-fill description returned, as JSON bytes (a description can be long; the widget's form holds it).</summary>
    internal const int PrefillDescriptionBytes = 8_000;

    /// <summary>The longest other pre-fill value returned, as JSON bytes (names and display names).</summary>
    internal const int PrefillValueBytes = RecordToolSupport.ValueBytes;

    /// <summary>The longest pre-fill field name returned, as JSON bytes.</summary>
    private const int PrefillKeyBytes = 100;

    /// <summary>An unknown, expired, another caller's or another tenant's draft: one answer.</summary>
    internal static McpToolError NotFound { get; } = new(
        RecordDraftStore.NotFoundReasonCode,
        "No draft with that id was found for the signed-in user. A draft ends when it is created, cancelled or 4 hours old. Check Spaarke for the record before starting the create again.",
        StatusCodes.Status404NotFound);

    /// <summary>The draft store could not be read (the cache faulted).</summary>
    internal static McpToolError Unavailable { get; } = new(
        RecordDraftStore.UnavailableReasonCode, "The draft could not be read just now. Try again shortly.", StatusCodes.Status503ServiceUnavailable);

    /// <summary>
    /// A view that came out over the result limit (NFR-02). Unreachable while the intake bounds hold (<c>CreateRecordTool.HintsMaxJsonBytes</c>,
    /// the file and pre-fill clips); kept as the last check, and answered as a fault, not a retry: reading it again gives the same answer.
    /// </summary>
    internal static McpToolError TooLargeToShow { get; } = new(
        RecordDraftStore.UnavailableReasonCode,
        "This draft is too large to show in the create window. Start the create again with fewer or shorter hints.",
        StatusCodes.Status500InternalServerError);

    /// <summary>
    /// The <c>reasonCode</c> of an update proposal whose view is over the result limit (fix round 2, K3): its own code, not the store's, because
    /// the store's means "try again shortly" and reading or saving this proposal again gives the same answer. Read and Save both answer it.
    /// </summary>
    internal const string ProposalTooLargeReasonCode = "record.proposal_too_large";

    /// <summary>An update proposal whose view came out over the result limit (NFR-02): see <see cref="TooLargeToShow"/>.</summary>
    internal static McpToolError ProposalTooLargeToShow { get; } = new(
        ProposalTooLargeReasonCode,
        "This change is too large to show on the record card. Stage it again with shorter values or fewer files.",
        StatusCodes.Status500InternalServerError);

    /// <summary>The description (at most 1,024 characters, "use for / not for"). The host does not list this tool to the model.</summary>
    internal const string Description =
        "Use for: the Spaarke record create widget and the record card's confirm mode only. It reads one matter or project create "
        + "draft or update proposal of the signed-in user by its draftId and returns the user's hints or proposed changes, the staged "
        + "files' names and sizes, and the pre-fill stage and result. Not for: the model; starting a create (use spaarke_create_record) "
        + "or a change (use spaarke_update_record); creating or saving the record.";

    private static readonly JsonElement InputSchema = JsonSerializer.SerializeToElement(new JsonObject
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            [DraftIdArgument] = new JsonObject { ["type"] = "string", ["description"] = "The draft's id (GUID), as spaarke_create_record returned it." },
        },
        ["required"] = new JsonArray(DraftIdArgument),
        ["additionalProperties"] = false,
    });

    public override McpServerTool Create(IServiceProvider services)
    {
        var tool = McpServerTool.Create(
            GetAsync,
            new McpServerToolCreateOptions
            {
                Services = services,
                Name = ToolName,
                Title = "Read a record draft",
                Description = Description,
                ReadOnly = true,
                Idempotent = true,
                Destructive = false,
                OpenWorld = false,
                // MCP Apps visibility: listed to the widget (app), never to the model.
                Meta = PlanAndLookupToolSupport.AppOnlyMeta(),
            });

        // The input schema is stated, not inferred; the handler reads the raw arguments against the same closed set.
        tool.ProtocolTool.InputSchema = InputSchema;
        return tool;
    }

    /// <summary>The handler the SDK binds: <see cref="RunAsync"/> inside the one per-call telemetry line (NFR-05; rows = staged files).</summary>
    internal static Task<CallToolResult> GetAsync(
        RequestContext<CallToolRequestParams> request,
        IHttpContextAccessor accessor,
        RecordDraftStore drafts,
        IDataverseUserClient user,
        CallerRecordAccessProbe probe,
        TimeProvider time,
        ILogger<GetRecordDraftTool> logger,
        CancellationToken cancellationToken) =>
        DecisionToolCall.LogAroundAsync(
            logger, time, ToolName, accessor.HttpContext,
            () => RunAsync(request.Params?.Arguments, accessor.HttpContext, drafts, cancellationToken, user, logger, probe),
            FileCount);

    /// <param name="user">The caller's own Dataverse client: an update proposal's file-proposed lookups are searched with it (task 042 fix 1). Null only for a create draft, which has none.</param>
    /// <param name="logger">The logger the lookup search writes to.</param>
    /// <param name="probe">Decides the caller's Read on an update proposal's record. Without it an update proposal is not shown.</param>
    internal static async Task<CallToolResult> RunAsync(
        IDictionary<string, JsonElement>? arguments, HttpContext? http, RecordDraftStore drafts, CancellationToken cancellationToken,
        IDataverseUserClient? user = null, ILogger? logger = null, CallerRecordAccessProbe? probe = null)
    {
        // ADR-028 A10: no caller, no read. The draft is keyed by the caller's tid and oid.
        if (!PlanAndLookupToolSupport.HasCaller(http) || CreateRecordTool.OwnerOf(http!) is not { } owner)
        {
            return DocumentToolSupport.Failure(DocumentToolSupport.UserContextRequired, http);
        }

        if (!DocumentToolSupport.TryReadStringArguments(arguments, ToolName, [DraftIdArgument], http, out var values, out var argumentError))
        {
            return argumentError!;
        }

        // ADR-044: the wire id is a GUID; the store keys it as 32 hex digits. Anything that is not a GUID cannot name a draft.
        if (!Guid.TryParse(values[0].Trim(), out var id) || id == Guid.Empty)
        {
            return DocumentToolSupport.Failure(NotFound, http);
        }

        var read = await drafts.GetAsync(owner, id.ToString("N"), cancellationToken);
        if (read.Outcome == RecordDraftOutcome.Unavailable)
        {
            return DocumentToolSupport.Failure(Unavailable, http);
        }

        // A create draft (task 024), or an update proposal (task 042: the record card's confirm mode reads it here). An update draft with no
        // proposal cannot be shown, so it is the same not-found.
        if (read.Value is not { } draft || (draft.Kind == RecordDraftKind.Update && draft.Proposal is null))
        {
            return DocumentToolSupport.Failure(NotFound, http);
        }

        // An update proposal holds the record's current values, so Read on the record is decided now, as the caller and as the record card
        // decides it (RecordToolSupport.ResolveIdAsync), before anything of the proposal is read. No Read is the same not-found.
        if (draft.Kind == RecordDraftKind.Update)
        {
            if (probe is null)
            {
                return DocumentToolSupport.Failure(Unavailable, http);
            }

            if (RecordFieldSets.Get(draft.RecordType) is not { } recordSet || RecordToolSupport.TryReadId(draft.Proposal!.RecordId) is not { } proposalRecordId)
            {
                return DocumentToolSupport.Failure(NotFound, http);
            }

            var resolution = await RecordToolSupport.ResolveIdAsync(
                http!, probe, recordSet, proposalRecordId, logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, cancellationToken);
            if (!resolution.Resolved)
            {
                return DocumentToolSupport.Failure(resolution.Fault is null ? NotFound : Unavailable, http);
            }
        }

        // The lookups the pre-fill proposed from a file are resolved here, as the caller (ADR-028 A10: the job has no user token, and an app-only
        // read of reference rows would be a read the caller may not be allowed). A lookup whose search cannot answer is left out of the view
        // (fix round 2): the typed changes and the other rows still show, and the row that is absent can never be saved.
        IReadOnlyDictionary<string, RecordLookupChoice>? fileLookups = null;
        if (draft.Kind == RecordDraftKind.Update && RecordFieldSets.Get(draft.RecordType) is { } set && draft.Proposal is { } proposal)
        {
            fileLookups = await ResolveFileLookupsAsync(set, proposal, user, logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, cancellationToken);
        }

        // NFR-02: hints, names and values are bounded above; this is the check that says so. An update view over the limit drops file-proposed
        // plain rows, largest first (a file value is shown whole or not at all), before it is refused.
        var fitted = FitBodyOf(draft, fileLookups);
        return fitted.Fits
            ? fitted.Result
            : DocumentToolSupport.Failure(draft.Kind == RecordDraftKind.Update ? ProposalTooLargeToShow : TooLargeToShow, http);
    }

    /// <summary>The result <see cref="BodyOf"/> builds, after file-proposed plain rows were dropped to make it fit (see <see cref="FitBodyOf"/>).</summary>
    /// <param name="Dropped">The file-proposed plain rows left out to fit (the card could not show them, so Save cannot check them again either).</param>
    internal sealed record FittedBody(DraftBody Body, CallToolResult Result, bool Fits, IReadOnlySet<string> Dropped);

    /// <summary>
    /// The draft's view as the card reads it, within 64 KiB (NFR-02). When an update view is over the limit, the file-proposed PLAIN rows (title,
    /// description) are dropped largest first until it fits: a file value is never clipped (Save writes it whole), so a row that does not fit is
    /// absent, and Save refuses an absent row (<see cref="SaveRecordChangesTool"/> asks this same function). <see cref="FittedBody.Fits"/> is
    /// false when nothing more can be dropped and the view is still over the limit. Pure.
    /// </summary>
    internal static FittedBody FitBodyOf(RecordDraft draft, IReadOnlyDictionary<string, RecordLookupChoice>? fileLookups)
    {
        var dropped = new HashSet<string>(StringComparer.Ordinal);
        while (true)
        {
            var body = BodyOf(draft, fileLookups, dropped);
            var result = DecisionToolCall.Success($"Read the {draft.RecordType} draft as the signed-in user.", body);
            if (RecordToolSupport.WireBytes(result) < RecordToolSupport.ResultLimitBytes)
            {
                return new FittedBody(body, result, true, dropped);
            }

            var largest = body.Proposal?.FileProposals
                .Where(r => r.Candidates is null && r.NewValue is not null)
                .OrderByDescending(r => r.NewValue!.Length)
                .FirstOrDefault();
            if (largest is null)
            {
                return new FittedBody(body, result, false, dropped);
            }

            dropped.Add(largest.Field);
        }
    }

    /// <summary>
    /// The choices for the lookups the pre-fill job proposed from a file, by field key, each resolved exactly as a typed lookup is (task 042
    /// fix 1, owner decision 2026-12-13): searched as the caller (<see cref="SearchRecordLookupTool.SearchAsync"/>); one exact match is the
    /// selected single candidate, otherwise up to 25 candidates with nothing selected, none matching an empty list. A lookup the user typed
    /// (or pinned), one with no value and one equal to the current value is not searched. A lookup whose search fails (an error, a Forbidden on
    /// the target table, or no caller's client) is left out, never shown as an empty or partial list: <see cref="ProposalViewOf"/> drops a
    /// file lookup row that has no entry, so it cannot be saved (fix round 2). The drop is logged with the reason code and field key only.
    /// <paramref name="failed"/>, when given, receives the keys of the lookups left out because the search could not answer (Save tells
    /// "could not check just now" from "never proposed" with it, fix round 2 F4).
    /// </summary>
    internal static async Task<IReadOnlyDictionary<string, RecordLookupChoice>> ResolveFileLookupsAsync(
        RecordFieldSet set, RecordUpdateProposal proposal, IDataverseUserClient? user, ILogger logger, CancellationToken cancellationToken,
        ISet<string>? failed = null)
    {
        var choices = new Dictionary<string, RecordLookupChoice>(StringComparer.Ordinal);
        var taken = TypedKeysOf(proposal);
        var currentValues = proposal.CurrentValues ?? new Dictionary<string, string?>();
        foreach (var file in proposal.FileProposals)
        {
            if (taken.Contains(file.Field)
                || choices.ContainsKey(file.Field)
                || set.EditableFields.FirstOrDefault(f => f.Key == file.Field) is not { Lookup: not null } field
                || string.IsNullOrWhiteSpace(file.NewValue)
                || RecordFieldSets.Normalize(currentValues.GetValueOrDefault(file.Field)) == RecordFieldSets.Normalize(file.NewValue))
            {
                continue;
            }

            if (user is null)
            {
                logger.LogWarning("A file-proposed lookup was left out of the proposal view: {ReasonCode}, field {FieldKey}.", DocumentToolSupport.UserContextRequired.ReasonCode, field.Key);
                failed?.Add(field.Key);
                continue;
            }

            var query = file.NewValue.Trim();
            query = query.Length > DecisionLookupSearch.MaxQueryLength ? query[..DecisionLookupSearch.MaxQueryLength] : query;
            var search = await SearchRecordLookupTool.SearchAsync(user, set, field, query, logger, cancellationToken);
            if (search.Error is { } error)
            {
                logger.LogWarning("A file-proposed lookup was left out of the proposal view: {ReasonCode}, field {FieldKey}.", error.ReasonCode, field.Key);
                failed?.Add(field.Key);
                continue;
            }

            var (match, choice) = UpdateRecordTool.ResolveLookup(field.Key, search, query, UpdateRecordTool.FileCandidateLabelBytes);
            // The one row the file names is the one the record already has: nothing to propose.
            if (match is not null && RecordFieldSets.Normalize(currentValues.GetValueOrDefault(file.Field)) == RecordFieldSets.Normalize(match.Name))
            {
                continue;
            }

            choices[field.Key] = choice;
        }

        return choices;
    }

    /// <summary>The fields the user typed: the staged changes and the fields typed equal to their current value (pinned). A file never proposes them.</summary>
    private static HashSet<string> TypedKeysOf(RecordUpdateProposal proposal) =>
        proposal.Changes.Select(c => c.Field).Concat(proposal.PinnedFields ?? []).ToHashSet(StringComparer.Ordinal);

    /// <summary>The widget's view of a draft. Pure.</summary>
    internal static DraftBody BodyOf(
        RecordDraft draft, IReadOnlyDictionary<string, RecordLookupChoice>? fileLookups = null, ISet<string>? droppedFileFields = null) =>
        new(
            CreateRecordTool.WireIdOf(draft.DraftId),
            draft.RecordType,
            draft.Hints,
            [.. draft.Files.Select(f => new DraftFile(CreateRecordTool.WireIdOf(f.FileId), f.Name, f.ContentType, f.SizeBytes))],
            draft.PreFill is { } preFill
                ? new DraftPreFill(
                    StageText(preFill.Stage),
                    preFill.ReasonCode,
                    preFill.Fields?
                        .Where(f => f.Value is not null)
                        .ToDictionary(f => WorklistItemSummary.Clip(f.Key, PrefillKeyBytes) ?? string.Empty, f => WorklistItemSummary.Clip(
                            f.Value,
                            f.Key.Contains("description", StringComparison.OrdinalIgnoreCase) ? PrefillDescriptionBytes : PrefillValueBytes)))
                : null,
            draft.ExpiresAtUtc,
            draft.Kind == RecordDraftKind.Update && RecordFieldSets.Get(draft.RecordType) is { } set && draft.Proposal is { } proposal
                ? ProposalViewOf(set, proposal, fileLookups, droppedFileFields)
                : null);

    /// <summary>
    /// The record card's view of an update proposal (task 042, FR-11): one row per typed change (field key, label, the column and, for a
    /// lookup, its target table from <see cref="RecordFieldSets"/>; current and new value; source; the include tick; for a lookup its
    /// candidates and the staged pick) and the file proposals the pre-fill job added, each given its current value from the values read at
    /// staging and dropped when it equals it (task 023 note c: the job reads no Dataverse data). A file proposal for a field that is not
    /// editable, for a field the user typed (also one typed equal to its current value), or for a lookup that has no entry in
    /// <paramref name="fileLookups"/> is left out. A lookup proposed from a file carries candidates exactly as a typed lookup does (see
    /// <see cref="ResolveFileLookupsAsync"/>). A typed value is returned whole (Save writes the stored value, so the card must show it
    /// uncut; so is a file-proposed plain value: it is shown whole or not offered, never clipped, because Save writes it whole. A file value longer
    /// than its column is not offered (the job drops it too), and <paramref name="droppedFileFields"/> names file rows left out to fit the result
    /// limit, see <see cref="FitBodyOf"/>). Current values are cut to the pre-fill byte budgets (display only). Pure.
    /// </summary>
    internal static ProposalView ProposalViewOf(
        RecordFieldSet set, RecordUpdateProposal proposal, IReadOnlyDictionary<string, RecordLookupChoice>? fileLookups = null,
        ISet<string>? droppedFileFields = null)
    {
        ChangeView? ViewOf(RecordDraftChange change, string? current)
        {
            if (set.EditableFields.FirstOrDefault(f => f.Key == change.Field) is not { } field)
            {
                return null;
            }

            var typed = change.Source == RecordChangeSource.Typed;
            var budget = field.Key == "description" ? PrefillDescriptionBytes : PrefillValueBytes;
            var choice = typed
                ? proposal.LookupChoices.FirstOrDefault(c => c.Field == change.Field)
                : fileLookups?.GetValueOrDefault(change.Field);
            if (!typed && field.Lookup is not null && choice is null)
            {
                return null;
            }

            // A file lookup's value is the row it matched (one candidate selected) or nothing while the user picks, as a typed one.
            var newValue = typed
                ? change.NewValue
                : field.Lookup is null
                    ? change.NewValue
                    : choice?.SelectedId is { } selected ? choice.Candidates.FirstOrDefault(c => c.Id == selected)?.Label : null;
            return new ChangeView(
                field.Key,
                field.Label,
                field.LogicalName,
                field.Lookup?.TargetEntity,
                WorklistItemSummary.Clip(current, budget),
                newValue,
                typed ? "typed" : "file",
                change.Included,
                field.Lookup is not null ? choice?.Candidates.Select(c => new CandidateView(c.Id, c.Label)).ToList() ?? [] : null,
                choice?.SelectedId);
        }

        var currentValues = proposal.CurrentValues ?? new Dictionary<string, string?>();
        var taken = TypedKeysOf(proposal);
        var typedViews = proposal.Changes.Select(c => ViewOf(c, c.CurrentValue)).OfType<ChangeView>().ToList();
        var fromFiles = proposal.FileProposals
            .Where(p => !taken.Contains(p.Field))
            .Where(p => RecordFieldSets.Normalize(currentValues.GetValueOrDefault(p.Field)) != RecordFieldSets.Normalize(p.NewValue))
            .Where(p => !(droppedFileFields?.Contains(p.Field) ?? false))
            .Where(p => p.NewValue is null || RecordPrefillJobHandler.ColumnMaxLength(set.RecordType, p.Field) is not { } max || p.NewValue.Length <= max)
            .Select(p => ViewOf(p, currentValues.GetValueOrDefault(p.Field)))
            .OfType<ChangeView>()
            .ToList();
        return new ProposalView(
            proposal.RecordId,
            typedViews,
            fromFiles,
            proposal.SaveFileToRecord,
            WorklistItemSummary.Clip(proposal.RecordNumber, PrefillValueBytes),
            WorklistItemSummary.Clip(proposal.RecordTitle, PrefillValueBytes));
    }

    /// <summary>The wire spelling of a pre-fill stage (FR-03).</summary>
    internal static string StageText(RecordPreFillStage stage) => stage switch
    {
        RecordPreFillStage.Queued => "queued",
        RecordPreFillStage.Reading => "reading",
        RecordPreFillStage.Extracting => "extracting",
        RecordPreFillStage.Done => "done",
        RecordPreFillStage.NothingFound => "nothing_found",
        RecordPreFillStage.NotConfigured => "not_configured",
        _ => "failed",
    };

    private static int FileCount(CallToolResult result) =>
        result.IsError != true
        && result.StructuredContent is { ValueKind: JsonValueKind.Object } body
        && body.TryGetProperty("files", out var files) && files.ValueKind == JsonValueKind.Array
            ? files.GetArrayLength()
            : 0;

    /// <summary><c>structuredContent</c> of <c>spaarke_get_record_draft</c>. <see cref="Proposal"/> is present only for an update draft (task 042).</summary>
    internal sealed record DraftBody(
        string DraftId,
        string RecordType,
        IReadOnlyDictionary<string, string> Hints,
        IReadOnlyList<DraftFile> Files,
        DraftPreFill? PreFill,
        DateTimeOffset ExpiresAt,
        ProposalView? Proposal = null);

    /// <summary>An update proposal as the record card's confirm mode reads it (task 042; consumed by tasks 043 and 044).</summary>
    /// <param name="RecordId">The record the proposal changes (bare lowercase GUID).</param>
    /// <param name="Changes">The typed changes, in field-set order.</param>
    /// <param name="FileProposals">The changes the pre-fill job proposed from the files (none until it finishes), never for a typed field (nor one typed equal to its current value).</param>
    /// <param name="SaveFileToRecord">The answer to "Save this file to the record's documents?"; null until answered.</param>
    /// <param name="RecordNumber">The record's number as the caller read it when the proposal was staged; display only; null when it has none.</param>
    /// <param name="RecordTitle">The record's title as read then (the CURRENT title, before any change); display only; null when not read.</param>
    internal sealed record ProposalView(
        string RecordId,
        IReadOnlyList<ChangeView> Changes,
        IReadOnlyList<ChangeView> FileProposals,
        bool? SaveFileToRecord,
        string? RecordNumber,
        string? RecordTitle);

    /// <summary>One proposed change on the confirm card.</summary>
    /// <param name="Field">The <c>RecordFieldSets</c> key (title, description, type, practiceArea, assignedTo): what Save (task 043) is sent.</param>
    /// <param name="Label">The label the card shows.</param>
    /// <param name="Column">The Dataverse column the field is (<c>sprk_mattertype</c>, <c>sprk_assignedtointernal</c>, ...).</param>
    /// <param name="TargetEntity">For a lookup, the table it points at; null otherwise.</param>
    /// <param name="CurrentValue">The value as read when staged (a lookup's display name); null when not set or not readable.</param>
    /// <param name="NewValue">The proposed value: a typed or file-proposed plain value whole (never cut); a lookup's staged row label (typed or from a file); null while a lookup pick is needed.</param>
    /// <param name="Source"><c>typed</c> or <c>file</c>.</param>
    /// <param name="Included">The include tick (default ticked).</param>
    /// <param name="Candidates">For a lookup change, typed or proposed from a file, the rows to pick from (one when the value matched one row; empty when nothing matched); null for a plain field.</param>
    /// <param name="SelectedId">For a lookup change, the staged row's id when exactly one matched; null when the user must pick.</param>
    internal sealed record ChangeView(
        string Field,
        string Label,
        string Column,
        string? TargetEntity,
        string? CurrentValue,
        string? NewValue,
        string Source,
        bool Included,
        IReadOnlyList<CandidateView>? Candidates,
        string? SelectedId);

    /// <summary>One lookup candidate: the row id and the label the card shows.</summary>
    internal sealed record CandidateView(string Id, string Label);

    /// <summary>One staged file: its id in the draft, its name, content type and decoded size.</summary>
    internal sealed record DraftFile(string FileId, string Name, string ContentType, long SizeBytes);

    /// <summary>The pre-fill's stage, its reason when not done, and the extracted values by field name once there are any.</summary>
    internal sealed record DraftPreFill(string Stage, string? ReasonCode, IReadOnlyDictionary<string, string?>? Fields);
}
