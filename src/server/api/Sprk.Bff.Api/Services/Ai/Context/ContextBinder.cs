using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Models.Ai.Chat;
using Sprk.Bff.Api.Models.Memory;
using Sprk.Bff.Api.Services.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.Memory;
using Sprk.Bff.Api.Services.Ai.PublicContracts;

namespace Sprk.Bff.Api.Services.Ai.Context;

/// <summary>
/// Default <see cref="IContextBinder"/> — the platform input-resolution seam (ADR-043 Move 1 / E-10;
/// re-scopes task 053). Resolves an Action's declared inputs into grounding CONTEXT
/// (<see cref="ContextEnvelope"/>) + the typed OPERAND, and writes the ContextEnvelope fingerprint via
/// <see cref="ChatSessionManager.AppendContextFingerprintAsync"/> (task-038's dark writer seam, now live).
/// </summary>
/// <remarks>
/// <para>
/// <b>Component Justification (CLAUDE.md §11)</b>: (1) <i>Existing</i> — nothing on the platform resolved
/// an Action's declared <c>selectionText</c>/<c>changesText</c>/<c>documentText</c>/<c>ledger_resolution</c>
/// inputs; the dispatch path read only session <c>fileIds</c> and the declared inputs were "accepted and
/// ignored". (2) <i>Extension</i> — the resolution is shared by the dispatch engine now and (E-12) the node
/// engine + narrator; embedding it in <see cref="LinearConsumers.ActionRunner"/> would fit it to one consumer
/// and force a reshape in E-12 (the exact recurrence Phase E cures). (3) <i>Cost-of-doing-nothing</i> — the
/// compose args-text dispatch (compose-B2) 422s / no-ops because its declared operand never reaches the
/// prompt, and task-038's <c>AppendContextFingerprintAsync</c> stays a dark seam with no production writer.
/// </para>
/// <para>
/// <b>ADR-013 placement</b>: in-zone AI code (<c>Services/Ai/Context/</c>); it consumes
/// <see cref="ChatSessionManager"/> (in-zone) and <see cref="ContextEnvelope"/> (PublicContracts). External
/// CRUD code binds to the PublicContracts facade, not to this type. <b>ADR-010</b>: an interface is warranted —
/// three completion consumers converge on it and it is a genuine module boundary (mockable per ADR-038).
/// </para>
/// </remarks>
public sealed class ContextBinder : IContextBinder
{
    private readonly ChatSessionManager _sessionManager;
    private readonly IOrganizationalContextProvider _organizationalContextProvider;
    private readonly ICallerContactResolver _callerContactResolver;
    private readonly ICallerSystemUserResolver _callerSystemUserResolver;
    private readonly IStatedProfileReader _statedProfileReader;
    private readonly IUserOrgContextReader _userOrgContextReader;
    private readonly IHttpContextAccessor? _httpContextAccessor;
    private readonly IMemoryItemStore? _memoryItemStore;
    private readonly IPinnedContextRepository? _pinnedContextRepository;
    private readonly PinnedContextRecallOptions _pinnedContextRecallOptions;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<ContextBinder> _logger;

    /// <summary>
    /// The closed structured-operand vocabulary (ADR-039). Checked in this deterministic order so the
    /// resolved operand is a pure function of the declared schema + args (no runtime model judgement).
    /// </summary>
    private static readonly (string Field, OperandKind Kind)[] OperandVocabulary =
    {
        ("selectionText", OperandKind.SelectionText),
        ("changesText", OperandKind.ChangesText),
        ("documentText", OperandKind.DocumentText),
    };

    /// <summary>The Args member carrying an ADR-040 read-by-reference: <c>{ "ledger_resolution": { "key": "{bindingId}@t{n}" } }</c>.</summary>
    private const string LedgerResolutionMember = "ledger_resolution";
    private const string LedgerResolutionKeyMember = "key";

    /// <param name="sessionManager">Session ledger + fingerprint writer (ADR-040 store-before-render).</param>
    /// <param name="logger">Diagnostic logger.</param>
    /// <param name="organizationalContextProvider">
    /// Read-only inbound Organizational-scope provider seam (task 060, FR-B-11). Optional — when the DI
    /// container has no registration (or a caller constructs <see cref="ContextBinder"/> directly, e.g.
    /// existing tests), the Binder falls back to <see cref="NullOrganizationalContextProvider"/> so the
    /// Organizational slice is always an ADR-032 empty Null-Object default rather than a null-reference
    /// failure.
    /// </param>
    /// <param name="callerContactResolver">
    /// Deterministic claims→Dataverse-contact resolver (task 055, FR-B-06). Optional — when the DI
    /// container has no registration (or a caller constructs <see cref="ContextBinder"/> directly, e.g.
    /// existing tests), the Binder falls back to <see cref="NullCallerContactResolver"/> (ADR-032 empty
    /// default) so the User slice's <c>CallerContactId</c> stays honestly null rather than throwing.
    /// </param>
    /// <param name="httpContextAccessor">
    /// Ambient caller-principal source for the live HTTP dispatch path (task 055, FR-B-06). Optional —
    /// null in background/pre-session binds and in most tests. <see cref="ContextBindingRequest.Caller"/>,
    /// when supplied, always takes precedence over the ambient <c>HttpContext.User</c>.
    /// </param>
    /// <param name="memoryItemStore">
    /// Record/User structured-memory store (task 050). Optional — when null (or a caller constructs
    /// <see cref="ContextBinder"/> directly, e.g. existing tests) the Binder self-produces NO Memory
    /// references from host context (the Memory slice stays empty). When present AND a host record is
    /// supplied, the Binder reads the record's memory (task 053, FR-B-04) with a DEFENSE-IN-DEPTH
    /// Dataverse-field-mirror filter; a store read failure soft-fails to empty items (bind never takes
    /// down dispatch). Registered unconditionally (AiPersistenceModule) so DI injects it in production.
    /// </param>
    /// <param name="timeProvider">
    /// Clock for the Workspace slice's environment-facts (current-date) production (task 053). Optional —
    /// defaults to <see cref="TimeProvider.System"/>; tests inject a fake for a deterministic date slice.
    /// </param>
    /// <param name="callerSystemUserResolver">
    /// Deterministic claims→Dataverse-systemuser resolver (F-2 / D3) keying the User slice's user-memory
    /// RECALL fragment. Optional — when the DI container has no registration (or a caller constructs
    /// <see cref="ContextBinder"/> directly, e.g. existing tests), the Binder falls back to
    /// <see cref="NullCallerSystemUserResolver"/> (ADR-032 empty default) so the User slice's user-memory
    /// fragment stays honestly absent rather than throwing.
    /// </param>
    /// <param name="statedProfileReader">
    /// User-scope STATED-profile reader (task 030, FR-E2) — the SIBLING of the user-memory RECALL fragment.
    /// Reads the caller's typed <c>sprk_userprofile</c> row (keyed by the resolved systemuserid) + its N:N
    /// practice-area names; <see cref="ContextBinder"/> renders it (<see cref="StatedProfileRenderer"/>) and
    /// folds the block into the User slice's <c>userFragment</c> AHEAD of the memory-recall block. Optional —
    /// when the DI container has no registration (or a caller constructs <see cref="ContextBinder"/> directly,
    /// e.g. existing tests), the Binder falls back to <see cref="NullStatedProfileReader"/> (ADR-032 P2 quiet
    /// no-op) so the stated-profile fragment stays absent rather than throwing. ADR-042: this is the STATED
    /// typed profile, NOT a memory store. ADR-039: preference-only — never feeds AgentToolFilterContext.
    /// </param>
    /// <param name="userOrgContextReader">
    /// User-scope ORG (business-unit + team NAME) reader (FR-E5 BU/team half, un-defer D-032-01) — a further
    /// SIBLING of the stated-profile + user-memory RECALL fragments. Reuses the SAME resolved systemuserid
    /// to key <c>IIdentityNormalizationService</c> for the (Redis-cached) BU/team IDs, resolves their NAMES,
    /// and (Redis-cached, 10-min TTL) returns them; <see cref="ContextBinder"/> renders it
    /// (<see cref="UserOrgContextRenderer"/>) as its OWN deterministic block folded into the User slice's
    /// <c>userFragment</c> AFTER the stated-profile block and BEFORE the memory-recall block. Optional —
    /// when the DI container has no registration (or a caller constructs <see cref="ContextBinder"/> directly,
    /// e.g. existing tests), the Binder falls back to <see cref="NullUserOrgContextReader"/> (ADR-032 P2 quiet
    /// no-op) so the org block stays absent rather than throwing. ADR-039: preference-only — this is context
    /// that biases the one turn's prompt; it never feeds AgentToolFilterContext / grounding / dispatch.
    /// </param>
    /// <param name="pinnedContextRepository">
    /// User-curated pinned-context repository (R6 Pillar 7, task 065). Optional — when the DI container
    /// has no registration (or a caller constructs <see cref="ContextBinder"/> directly, e.g. existing
    /// tests) the Binder self-produces NO pinned-context block. When present AND a MATTER host is supplied,
    /// the Binder reads the matter's pinned facts (<see cref="IPinnedContextRepository.GetByMatterAsync"/>)
    /// and folds a deterministic, TopK-capped "Pinned context" block into the record-memory fragment
    /// (memory-activation Move 1: pins were written but never recalled into any prompt). Registered
    /// unconditionally (AnalysisServicesModule) so DI injects it in production. ADR-015: pins are BY DESIGN
    /// user-curated content — the user explicitly chose to remember them; this recall path never edits or
    /// classifies them. A repo read failure soft-fails to no block (a bind is never taken down by pins).
    /// </param>
    /// <param name="pinnedContextRecallOptions">
    /// Options for the pinned-context recall (kill switch <c>Enabled</c> + <c>TopK</c> cap). Optional —
    /// defaults to a fresh <see cref="PinnedContextRecallOptions"/> (Enabled=true, TopK=5) when unregistered.
    /// The Binder uses only <c>Enabled</c> (short-circuit) + <c>TopK</c> (deterministic cap); the embedding
    /// ranker (<see cref="PinnedContextRecallService"/>) is NOT invoked here — matter pins are user-curated
    /// and few, so this path injects ALL of them (capped), byte-stable across turns for the budget/fingerprint.
    /// </param>
    public ContextBinder(
        ChatSessionManager sessionManager,
        ILogger<ContextBinder> logger,
        IOrganizationalContextProvider? organizationalContextProvider = null,
        ICallerContactResolver? callerContactResolver = null,
        IHttpContextAccessor? httpContextAccessor = null,
        IMemoryItemStore? memoryItemStore = null,
        TimeProvider? timeProvider = null,
        ICallerSystemUserResolver? callerSystemUserResolver = null,
        IStatedProfileReader? statedProfileReader = null,
        IUserOrgContextReader? userOrgContextReader = null,
        IPinnedContextRepository? pinnedContextRepository = null,
        IOptions<PinnedContextRecallOptions>? pinnedContextRecallOptions = null)
    {
        _sessionManager = sessionManager ?? throw new ArgumentNullException(nameof(sessionManager));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _organizationalContextProvider = organizationalContextProvider ?? new NullOrganizationalContextProvider();
        _callerContactResolver = callerContactResolver ?? NullCallerContactResolver.Instance;
        _callerSystemUserResolver = callerSystemUserResolver ?? NullCallerSystemUserResolver.Instance;
        _statedProfileReader = statedProfileReader ?? NullStatedProfileReader.Instance;
        _userOrgContextReader = userOrgContextReader ?? NullUserOrgContextReader.Instance;
        _httpContextAccessor = httpContextAccessor;
        _memoryItemStore = memoryItemStore;
        _pinnedContextRepository = pinnedContextRepository;
        _pinnedContextRecallOptions = pinnedContextRecallOptions?.Value ?? new PinnedContextRecallOptions();
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <inheritdoc />
    public bool HasStructuredOperand(string? inputSchemaJson, JsonElement? args)
    {
        if (args is not { ValueKind: JsonValueKind.Object } obj)
        {
            return false;
        }

        if (TryReadLedgerResolutionKey(obj, out _))
        {
            return true;
        }

        var declared = GetDeclaredProperties(inputSchemaJson);
        return TryFindDeclaredOperandField(obj, declared, out _, out _, out _);
    }

    /// <inheritdoc />
    public async Task<BoundInputs> BindAsync(ContextBindingRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);

        var operand = ResolveOperand(request);
        var callerContactId = await ResolveCallerContactIdAsync(request, ct).ConfigureAwait(false);
        var (envelope, recordMemoryFragment) =
            await AssembleEnvelopeAsync(request, callerContactId, ct).ConfigureAwait(false);
        var budgetReport = EvaluateAndLogBudget(request, envelope, recordMemoryFragment);
        var fingerprint = await WriteFingerprintAsync(request, envelope, ct).ConfigureAwait(false);

        return new BoundInputs
        {
            Context = envelope,
            Operand = operand,
            Fingerprint = fingerprint,
            BudgetReport = budgetReport,
            RecordMemoryFragment = recordMemoryFragment,
        };
    }

    // ── Caller-contact resolution (task 055, FR-B-06): deterministic claims→Dataverse-contact,
    //    server-side only. No branch here reads request.Args / an LLM completion for "me" — the ONLY
    //    inputs are an explicit pre-resolved id or the caller's own ClaimsPrincipal. ──────────────────

    private async Task<string?> ResolveCallerContactIdAsync(ContextBindingRequest request, CancellationToken ct)
    {
        // An explicit pre-resolved id (e.g. a caller that already ran its own claims resolution) wins.
        // This is still server-side-only — no dispatch path populates ContextBindingRequest.CallerContactId
        // from client Args or a model completion (grep-verified: the only writers are this Binder and the
        // request's own construction site).
        if (!string.IsNullOrWhiteSpace(request.CallerContactId))
        {
            return request.CallerContactId;
        }

        var principal = request.Caller ?? _httpContextAccessor?.HttpContext?.User;
        var resolution = await _callerContactResolver.ResolveAsync(principal, ct).ConfigureAwait(false);
        if (!resolution.IsResolved)
        {
            _logger.LogDebug(
                "ContextBinder: caller-contact resolution unresolved (reason={Reason}) — User slice " +
                "CallerContactId stays null (FR-B-06 fail-honestly; never a guessed/nearest contact).",
                resolution.UnresolvedReason);
            return null;
        }

        return resolution.ContactId;
    }

    // ── Operand resolution (deterministic over declared schema — ADR-039 / ADR-040) ──────────────

    private ResolvedOperand ResolveOperand(ContextBindingRequest request)
    {
        // (1) Pre-resolved structured operand (node engine inputBinding / narrator payload — the E-12 fit).
        if (PromptInputSection.HasInput(request.PreResolvedInput))
        {
            return new ResolvedOperand
            {
                Channel = OperandChannel.Input,
                Kind = OperandKind.PreResolved,
                Input = request.PreResolvedInput!.Value.Clone(),
            };
        }

        // (2) + (3) Structured operand from the dispatch args (ledger reference, then declared field).
        if (request.Args is { ValueKind: JsonValueKind.Object } args)
        {
            // (2) ADR-040 read-by-reference — the operand IS a prior SessionOutput's payload, by key.
            if (TryReadLedgerResolutionKey(args, out var ledgerKey))
            {
                var payload = ResolveLedgerReference(ledgerKey, request.LedgerOutputs);
                return new ResolvedOperand
                {
                    Channel = OperandChannel.Input,
                    Kind = OperandKind.LedgerResolution,
                    Input = payload,
                };
            }

            // (3) A declared operand field value (selectionText / changesText / documentText) → { field: value },
            //     PLUS any DECLARED COMPANION inputs the caller supplied (see CollectDeclaredCompanions).
            if (ReadArgumentInput(request.InputSchemaJson, args, _logger) is { HasOperand: true } input)
            {
                return new ResolvedOperand
                {
                    Channel = OperandChannel.Input,
                    Kind = input.Kind,
                    Input = JsonSerializer.SerializeToElement(input.Members),
                };
            }
        }

        // (4) File-sourced grounding document → the shipped `## Document` channel (unregressed).
        if (request.FileDocument is not null)
        {
            return new ResolvedOperand
            {
                Channel = OperandChannel.Document,
                Kind = OperandKind.FileDocument,
                Document = request.FileDocument,
            };
        }

        // (5) No operand — the relaxed no-file / prompt-only run.
        return ResolvedOperand.None;
    }

    /// <summary>
    /// What the model gets of the dispatch args themselves, in the order in which it gets it: the declared operand field, then the
    /// declared companions. Empty when the args name a ledger row as the operand. Without an operand the companions are not rendered
    /// either (<see cref="ArgumentInput.HasOperand"/> is false); they go along once the operand is supplied.
    /// </summary>
    internal static ArgumentInput ReadArgumentInput(string? inputSchemaJson, JsonElement? args, ILogger? logger = null)
    {
        var members = new Dictionary<string, JsonElement>();
        if (args is not { ValueKind: JsonValueKind.Object } obj || TryReadLedgerResolutionKey(obj, out _))
        {
            return new ArgumentInput(OperandKind.None, members);
        }

        var declared = GetDeclaredProperties(inputSchemaJson);
        if (TryFindDeclaredOperandField(obj, declared, out var field, out var kind, out var value))
        {
            members[field] = value;
        }

        foreach (var companion in CollectDeclaredCompanions(obj, declared, field, logger))
        {
            members[companion.Key] = companion.Value;
        }

        return new ArgumentInput(kind, members);
    }

    /// <summary>The result of <see cref="ReadArgumentInput"/>.</summary>
    internal readonly record struct ArgumentInput(OperandKind Kind, IReadOnlyDictionary<string, JsonElement> Members)
    {
        public bool HasOperand => Kind != OperandKind.None;
    }

    /// <summary>
    /// Resolves a <c>ledger_resolution</c> key to a prior <see cref="SessionOutput"/>'s payload (ADR-040
    /// read-by-reference). Loud on a dangling key or a truncation marker — never a silent fallback.
    /// </summary>
    private static JsonElement ResolveLedgerReference(string key, IReadOnlyList<SessionOutput>? ledgerOutputs)
    {
        var entry = ledgerOutputs?.FirstOrDefault(o => string.Equals(o.Key, key, StringComparison.Ordinal));
        if (entry is null)
        {
            throw new InvalidOperationException(
                $"ContextBinder: ledger_resolution references '{key}', but no SessionOutput with that key " +
                "exists in the session ledger (ADR-040). The reference is dangling — no silent fallback.");
        }

        if (SessionLedger.IsTruncationMarker(entry.Payload))
        {
            throw new InvalidOperationException(
                $"ContextBinder: ledger_resolution references '{key}', but that SessionOutput's inline payload " +
                "was truncated (ADR-040 size cap) — feeding the lossy marker to a capability is forbidden. " +
                "The blob/SPE-pointer offload is the designed upgrade path.");
        }

        return entry.Payload.Clone();
    }

    /// <summary>The key of the ledger row that <paramref name="args"/> name as the operand.</summary>
    internal static bool TryReadLedgerResolutionKey(JsonElement args, out string key)
    {
        key = string.Empty;
        if (!args.TryGetProperty(LedgerResolutionMember, out var refEl) ||
            refEl.ValueKind != JsonValueKind.Object ||
            !refEl.TryGetProperty(LedgerResolutionKeyMember, out var keyEl) ||
            keyEl.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        var value = keyEl.GetString();
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        key = value;
        return true;
    }

    /// <summary>
    /// The DECLARED COMPANION inputs that ride alongside the operand in the <c>## Input</c> object
    /// (spaarkeai-compose-r8 task 051, FR-C03). Added because the operand channel is single-valued by
    /// construction — <see cref="TryFindDeclaredOperandField"/> returns on the first vocabulary match and
    /// the operand object carries exactly one key — so it can say WHAT content a completion runs over but
    /// never WHERE that content came from. A caller holding a deterministic anchor (Compose captures a
    /// stable <c>w14:paraId</c> at selection time) had nowhere to put it: the arg was accepted and then
    /// silently dropped before the prompt, leaving the model able to name its edit target only by quoting
    /// prose back. Quoting is a GENERATION step and generation is lossy, which is precisely the
    /// "wording differs slightly" failure Compose kept hitting.
    ///
    /// <para>
    /// <b>Declaration is the contract.</b> A property reaches the model when the Action DECLARES it in
    /// <c>sprk_inputschema</c> and the caller SUPPLIES it — nothing else. That is what declaring an input
    /// already means, and it closes the accepted-and-ignored trap that hid the defect. Capability shape
    /// stays in catalog DATA (ADR-039): a new companion is an Action-row edit, not a code change.
    /// </para>
    ///
    /// <para>
    /// <b>Why not widen <see cref="OperandVocabulary"/>.</b> The vocabulary is a PICK-ONE list, not an
    /// inclusion list. A fourth entry would COMPETE with <c>selectionText</c> rather than accompany it —
    /// whichever came first would win and the other would vanish — breaking every selection dispatch. And
    /// nesting the anchor inside the operand value (<c>selectionText: {text, paraId}</c>) is a type pun:
    /// <see cref="OperandKind.SelectionText"/> means the TEXT, tiered as content, while a paraId is a
    /// Tier-1 opaque identifier. Both alternatives were considered and rejected.
    /// </para>
    ///
    /// <para>
    /// <b>Bounds.</b> Never the operand field itself; never another <see cref="OperandVocabulary"/> name
    /// (a second content field must not enter this way); never the <c>ledger_resolution</c> control member;
    /// null/empty values skipped. Oversized companions are SKIPPED AND LOGGED rather than truncated — a
    /// half-sent identifier list is worse than an absent one, because the model would treat it as complete.
    /// </para>
    /// </summary>
    private static IEnumerable<KeyValuePair<string, JsonElement>> CollectDeclaredCompanions(
        JsonElement args,
        IReadOnlySet<string>? declaredProperties,
        string operandField,
        ILogger? logger)
    {
        // No declaration ⇒ no companions. The closed vocabulary is the whole contract in that case, so
        // there is nothing that authorized any other arg to reach the model.
        if (declaredProperties is null || declaredProperties.Count == 0)
        {
            yield break;
        }

        var emitted = 0;
        foreach (var property in args.EnumerateObject())
        {
            if (emitted >= MaxDeclaredCompanions)
            {
                logger?.LogWarning(
                    "ContextBinder: companion cap ({Max}) reached; later declared inputs were not sent to the model.",
                    MaxDeclaredCompanions);
                yield break;
            }

            if (string.Equals(property.Name, operandField, StringComparison.Ordinal)
                || string.Equals(property.Name, LedgerResolutionMember, StringComparison.Ordinal)
                || OperandVocabulary.Any(v => string.Equals(v.Field, property.Name, StringComparison.Ordinal))
                || !declaredProperties.Contains(property.Name)
                || !IsNonEmptyOperandValue(property.Value))
            {
                continue;
            }

            var raw = property.Value.GetRawText();
            if (raw.Length > MaxDeclaredCompanionChars)
            {
                logger?.LogWarning(
                    "ContextBinder: declared input '{Field}' ({Chars} chars) exceeds the companion cap and was NOT sent to the model.",
                    property.Name, raw.Length);
                continue;
            }

            emitted++;
            yield return new KeyValuePair<string, JsonElement>(property.Name, property.Value.Clone());
        }
    }

    /// <summary>Max declared companion inputs rendered alongside the operand.</summary>
    private const int MaxDeclaredCompanions = 8;

    /// <summary>Max serialized size of ONE companion value. Oversize is skipped + logged, never truncated.</summary>
    private const int MaxDeclaredCompanionChars = 32 * 1024;

    /// <summary>
    /// Finds the first closed-vocabulary operand field that is (a) declared by the schema when a schema is
    /// present, and (b) supplied with a non-empty value in the args. Deterministic vocabulary order.
    /// </summary>
    private static bool TryFindDeclaredOperandField(
        JsonElement args,
        IReadOnlySet<string>? declaredProperties,
        out string field,
        out OperandKind kind,
        out JsonElement value)
    {
        foreach (var (candidate, candidateKind) in OperandVocabulary)
        {
            // Respect the declared schema when present: an undeclared arg stays "accepted and ignored"
            // (the pre-E-10 contract). When no schema is declared, the closed vocabulary is the contract.
            if (declaredProperties is not null && !declaredProperties.Contains(candidate))
            {
                continue;
            }

            if (args.TryGetProperty(candidate, out var candidateValue) && IsNonEmptyOperandValue(candidateValue))
            {
                field = candidate;
                kind = candidateKind;
                value = candidateValue.Clone();
                return true;
            }
        }

        field = string.Empty;
        kind = OperandKind.None;
        value = default;
        return false;
    }

    private static bool IsNonEmptyOperandValue(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => !string.IsNullOrWhiteSpace(value.GetString()),
        JsonValueKind.Null or JsonValueKind.Undefined => false,
        JsonValueKind.Object or JsonValueKind.Array => true,
        _ => true,
    };

    /// <summary>
    /// The declared property names from a raw <c>sprk_inputschema</c> JSON (OpenAI function-parameters
    /// subset: <c>{ "properties": { … } }</c>). Null when no schema / malformed (tolerant reader — routing
    /// never throws on maker JSON); a null result means "no declaration to constrain against".
    /// </summary>
    private static IReadOnlySet<string>? GetDeclaredProperties(string? inputSchemaJson)
    {
        if (string.IsNullOrWhiteSpace(inputSchemaJson))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(inputSchemaJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                !doc.RootElement.TryGetProperty("properties", out var props) ||
                props.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var prop in props.EnumerateObject())
            {
                names.Add(prop.Name);
            }
            return names;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // ── Context envelope assembly (frozen task-015 contract for User/Workspace/Business/Memory/Semantic;
    //    the Organizational slice is read through IOrganizationalContextProvider — task 060, FR-B-11) ──

    private async Task<(ContextEnvelope Envelope, string? RecordMemoryFragment)> AssembleEnvelopeAsync(
        ContextBindingRequest request, string? callerContactId, CancellationToken ct)
    {
        // Task 053 self-production (FR-B-04): fold the six R1 primitives into the Binder. An EXPLICIT
        // request fragment ALWAYS wins; otherwise the Binder produces the slice from the SAME
        // ContextSliceProducers the interactive prompt-append sites use (one source, no dual path).
        var hasHost = !string.IsNullOrWhiteSpace(request.HostEntityType)
                      && !string.IsNullOrWhiteSpace(request.HostEntityId);

        // Business: explicit fragment, else the host-identity block (id-only-or-provided-name shape;
        // deterministic — no lazy name fetch here; the byte-pin is BusinessSliceDeterminismContractTests).
        var businessFragment = request.BusinessFragment;
        if (string.IsNullOrEmpty(businessFragment) && hasHost)
        {
            businessFragment = HostIdentityProducer.BuildEnrichmentBlock(
                request.HostEntityType!, request.HostEntityId!, request.HostEntityName, request.HostPageTypeLabel);
        }

        // Workspace: explicit fragment, else ALWAYS the environment-facts (current-date) directive —
        // environment facts exist every turn; day-granular, so byte-stable across turns within a UTC day.
        var workspaceFragment = string.IsNullOrEmpty(request.WorkspaceFragment)
            ? EnvironmentFactsProducer.BuildCurrentDateDirective(_timeProvider.GetUtcNow())
            : request.WorkspaceFragment;

        // User: explicit fragment, else the composed User-slice fragment = STATED-profile block (task 030,
        // FR-E2) FIRST, then the USER-scope memory RECALL fragment (F-2 / D3). Both are resolved off the ONE
        // server-side systemuserid resolution (claims→systemuser); each soft-fails to null independently so a
        // profile/store outage never takes down a bind. An explicit request fragment ALWAYS wins.
        var userFragment = string.IsNullOrEmpty(request.UserFragment)
            ? await ResolveUserFragmentAsync(request, ct).ConfigureAwait(false)
            : request.UserFragment;

        // Memory items: explicit references, else record memory from the store when a host + store are
        // available. DEFENSE-IN-DEPTH mirror filter + soft-fail (store outage → empty, never fails bind).
        var memoryItems = request.MemoryItems;
        if (memoryItems is null && hasHost && _memoryItemStore is not null)
        {
            memoryItems = await ResolveRecordMemoryReferencesAsync(
                request.HostEntityType!, request.HostEntityId!, ct).ConfigureAwait(false);
        }

        // Record-memory PROMPT FRAGMENT (F-2/F-7/D6): produced from the SAME store method the interactive
        // provider used (byte-identical). Carried on BoundInputs (NOT the envelope — Memory stays
        // references-only, ADR-040/NFR-07); consumed by the interactive prompt (D1) + dispatch prompt (D6),
        // and its measured token count feeds the live RecordMemory budget (D4). Soft-fail to null.
        string? recordMemoryFragment = null;
        if (hasHost && _memoryItemStore is not null)
        {
            recordMemoryFragment = await ResolveRecordMemoryFragmentAsync(
                request.HostEntityType!, request.HostEntityId!, ct).ConfigureAwait(false);
        }

        // Pinned-context PROMPT BLOCK (memory-activation Move 1): the pins-recall integrity fix — pins were
        // written (manage-pinned-context tool + Q7 UI) but NEVER recalled into any prompt (the only reader
        // was the dark MemoryCompositionService). Sourced from the SEPARATE pinned-context repository (its own
        // Cosmos container), so this is independent of the record-memory store above and runs even when
        // _memoryItemStore is null. Matter-scoped only (pins bind to a matter via GetByMatterAsync), gated on
        // a resolvable tenant partition key, deterministic order + TopK cap (byte-stable → safe for the
        // RecordMemory budget + fingerprint), soft-fail. Appended to recordMemoryFragment so it rides the SAME
        // budget + prompt-append sites (v1 minimal-surface; a sibling BoundInputs field is the future cleanup).
        if (hasHost
            && _pinnedContextRepository is not null
            && _pinnedContextRecallOptions.Enabled
            && string.Equals(request.HostEntityType, ParentEntityContext.EntityTypes.Matter, StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(request.TenantId))
        {
            var pinnedContextFragment = await ResolvePinnedContextFragmentAsync(
                request.TenantId!, request.HostEntityId!, ct).ConfigureAwait(false);
            if (pinnedContextFragment is not null)
            {
                recordMemoryFragment = string.IsNullOrEmpty(recordMemoryFragment)
                    ? pinnedContextFragment
                    : recordMemoryFragment + "\n\n" + pinnedContextFragment;
            }
        }

        var envelope = ContextEnvelopeReferenceProducer.Assemble(
            userFragment: userFragment,
            workspaceFragment: workspaceFragment,
            businessFragment: businessFragment,
            conversation: request.ConversationTail,
            memoryItems: memoryItems,
            callerContactId: callerContactId);

        // Organizational slice (task 060, FR-B-11): read through the inbound provider seam rather than
        // the hardcoded present-but-empty shape the reference producer emits. With no real provider
        // registered, IOrganizationalContextProvider resolves to the ADR-032 Null-Object default and this
        // still yields an empty slice — never a failure.
        var orgResult = await _organizationalContextProvider
            .GetContextAsync(
                new OrganizationalContextRequest { CallerContactId = callerContactId },
                ct)
            .ConfigureAwait(false);

        var assembled = envelope with
        {
            Organizational = new OrganizationalSlice
            {
                Meta = new SliceMeta
                {
                    Stability = SliceStability.SemiStable,
                    BudgetTokens = null,
                    EstimatedTokens = 0,
                    ReferenceCount = orgResult.ReferenceCount,
                    Present = orgResult.ReferenceCount > 0,
                },
                ProviderImplemented = orgResult.ProviderImplemented,
            },
        };

        return (assembled, recordMemoryFragment);
    }

    // ── User-slice fragment composition (task 030, FR-E2; FR-E5 BU/team half added by un-defer D-032-01):
    //    resolve the caller's systemuserid ONCE (server-side, deterministic) and compose, in a fixed
    //    deterministic order, the three sibling producers: the STATED-profile block (FIRST), the ORG
    //    (BU/team) context block (SECOND), then the USER-scope memory RECALL block (LAST). Each block
    //    soft-fails to null independently; an unresolved caller yields no User fragment at all (none of the
    //    blocks has a key). A bind is never taken down by any producer. ──────────────────────────────────

    private async Task<string?> ResolveUserFragmentAsync(ContextBindingRequest request, CancellationToken ct)
    {
        var systemUserId = await ResolveCallerSystemUserIdAsync(request, ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(systemUserId))
        {
            return null;
        }

        var statedProfileFragment = await ResolveStatedProfileFragmentAsync(systemUserId, ct).ConfigureAwait(false);
        var orgContextFragment = await ResolveOrgContextFragmentAsync(systemUserId, ct).ConfigureAwait(false);
        var memoryRecallFragment = await ResolveUserMemoryFragmentAsync(systemUserId, ct).ConfigureAwait(false);
        // task 032 (FR-09): the fourth sibling — the governed narrow-allow-list preference-directive HINT.
        var preferenceDirectiveFragment = await ResolvePreferenceDirectiveFragmentAsync(systemUserId, ct).ConfigureAwait(false);

        // Deterministic order: stated profile FIRST, then org (BU/team) context, then memory recall, then the
        // preference-directive hint LAST (task 032). Present blocks are joined by a blank line. This preserves
        // the prior behavior exactly when the new blocks are absent (stated-only → stated; memory-only →
        // memory; stated+memory → stated\n\nmemory). All absent → null.
        var blocks = new List<string>(4);
        if (statedProfileFragment is not null)
        {
            blocks.Add(statedProfileFragment);
        }
        if (orgContextFragment is not null)
        {
            blocks.Add(orgContextFragment);
        }
        if (memoryRecallFragment is not null)
        {
            blocks.Add(memoryRecallFragment);
        }
        if (preferenceDirectiveFragment is not null)
        {
            blocks.Add(preferenceDirectiveFragment);
        }

        return blocks.Count == 0 ? null : string.Join("\n\n", blocks);
    }

    // ── User-scope ORG context (FR-E5 BU/team half, un-defer D-032-01): read the caller's business-unit +
    //    team NAMES (via IUserOrgContextReader — which reuses the SAME resolved systemuserid to key
    //    IIdentityNormalizationService, then resolves + Redis-caches the names) and render a deterministic
    //    block. Soft-fail to null (ADR-032 P2 quiet no-op — an org-less user or any read error degrades the
    //    org block to absent; the reader already soft-fails internally, and NullUserOrgContextReader returns
    //    null when unregistered). ADR-039: preference-only — this block only ever biases the one turn's
    //    PROMPT; it never reaches AgentToolFilterContext / grounding / dispatch. ─────────────────────────────

    private async Task<string?> ResolveOrgContextFragmentAsync(string systemUserId, CancellationToken ct)
    {
        try
        {
            var context = await _userOrgContextReader.ReadAsync(systemUserId, ct).ConfigureAwait(false);
            return UserOrgContextRenderer.Render(context);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Defense-in-depth: the reader already soft-fails internally, but the composition never throws.
            _logger.LogWarning(ex,
                "ContextBinder: user-org-context (BU/team) read failed for the resolved caller — the org " +
                "block degrades to absent (soft-fail; a bind is never taken down by the org context). NFR-07.");
            return null;
        }
    }

    // ── User-scope STATED profile (task 030, FR-E2): read the caller's typed sprk_userprofile row + its N:N
    //    practice-area names and render a deterministic block. Soft-fail to null (ADR-032 P2 quiet no-op —
    //    an absent/unprofiled user or any read error degrades the stated-profile block to absent; the reader
    //    already swallows Dataverse errors, and NullStatedProfileReader returns null when unregistered). ──

    private async Task<string?> ResolveStatedProfileFragmentAsync(string systemUserId, CancellationToken ct)
    {
        try
        {
            var profile = await _statedProfileReader.ReadAsync(systemUserId, ct).ConfigureAwait(false);
            return StatedProfileRenderer.Render(profile);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Defense-in-depth: the reader already soft-fails internally, but the composition never throws.
            _logger.LogWarning(ex,
                "ContextBinder: stated-profile read failed for the resolved caller — stated-profile " +
                "fragment degrades to absent (soft-fail; a bind is never taken down by the profile). NFR-07.");
            return null;
        }
    }

    // ── User-scope memory recall (F-2 / D3): render the same-discipline USER prompt fragment for the
    //    pre-resolved systemuserid. Soft-fail to null (a store outage degrades the User recall fragment to
    //    absent; a bind is never taken down by memory). ──────────────────────────────────────────────────

    private async Task<string?> ResolveUserMemoryFragmentAsync(string systemUserId, CancellationToken ct)
    {
        if (_memoryItemStore is null)
        {
            return null;
        }

        try
        {
            var fragment = await _memoryItemStore
                .ToUserPromptFragmentAsync(systemUserId, ct)
                .ConfigureAwait(false);
            return string.IsNullOrEmpty(fragment) ? null : fragment;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "ContextBinder: user-memory store read failed for the resolved caller — User recall " +
                "fragment degrades to absent (soft-fail; a bind is never taken down by memory). NFR-07.");
            return null;
        }
    }

    // ── User-scope GOVERNED preference-directive hint (task 032, FR-09): the ONE sanctioned seam where a
    //    LEARNED preference biases behavior. Reads the caller's CONFIRMED Preference facts and runs the
    //    CLOSED-allow-list PreferenceDirectiveProducer, which emits a SERVER-AUTHORED pre-turn hint that
    //    biases the DEFAULT of an already-available capability. Soft-fail to null (store outage / no confirmed
    //    directive → absent). ADR-039 preference-only: this is PROMPT text folded into the User slice — it
    //    NEVER reaches AgentToolFilterContext / grounding / dispatch (the mount set stays preference-blind,
    //    the task-011 ProfileInjection invariant). Confirmed-only (task-031 dormant candidates never steer);
    //    the user's raw preference text is never emitted as an instruction (only the fixed hint is). ────────

    private async Task<string?> ResolvePreferenceDirectiveFragmentAsync(string systemUserId, CancellationToken ct)
    {
        if (_memoryItemStore is null)
        {
            return null;
        }

        try
        {
            var items = await _memoryItemStore.GetForUserAsync(systemUserId, ct).ConfigureAwait(false);
            var facts = items.Select(i => i.Fact).ToList();
            return PreferenceDirectiveProducer.Produce(facts);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Defense-in-depth: a store outage degrades the preference-directive hint to absent — a bind is
            // never taken down by a preference, and the ABSENCE of a hint is always the safe default (NFR-07).
            _logger.LogWarning(ex,
                "ContextBinder: preference-directive read failed for the resolved caller — the governed " +
                "preference hint degrades to absent (soft-fail; the safe default is no steering).");
            return null;
        }
    }

    // ── Caller-systemuser resolution (F-2 / D3): mirrors ResolveCallerContactIdAsync — deterministic
    //    claims→systemuser, server-side only. An explicit pre-resolved id wins; else resolve from the
    //    caller principal (or the ambient HttpContext.User). NEVER reads Args / an LLM completion. ──────

    private async Task<string?> ResolveCallerSystemUserIdAsync(ContextBindingRequest request, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(request.CallerSystemUserId))
        {
            return request.CallerSystemUserId;
        }

        var principal = request.Caller ?? _httpContextAccessor?.HttpContext?.User;
        var resolution = await _callerSystemUserResolver.ResolveAsync(principal, ct).ConfigureAwait(false);
        if (!resolution.IsResolved)
        {
            _logger.LogDebug(
                "ContextBinder: caller-systemuser resolution unresolved (reason={Reason}) — User recall " +
                "fragment stays absent (F-2 fail-honestly; never a guessed user).",
                resolution.UnresolvedReason);
            return null;
        }

        return resolution.SystemUserId;
    }

    // ── Record-memory PROMPT FRAGMENT (F-2/F-7/D6): produced from the SAME store method the interactive
    //    provider used (byte-identical). Soft-fails to null so a store outage never takes down the bind. ──

    private async Task<string?> ResolveRecordMemoryFragmentAsync(
        string hostEntityType, string hostEntityId, CancellationToken ct)
    {
        try
        {
            var fragment = await _memoryItemStore!
                .ToRecordPromptFragmentAsync(hostEntityType, hostEntityId, ct)
                .ConfigureAwait(false);
            return string.IsNullOrEmpty(fragment) ? null : fragment;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "ContextBinder: record-memory fragment read failed for host {HostEntityType}/{HostEntityId} — " +
                "the record-memory prompt fragment degrades to absent (soft-fail). NFR-07.",
                hostEntityType, hostEntityId);
            return null;
        }
    }

    // ── Pinned-context PROMPT BLOCK (memory-activation Move 1): read the matter's user-curated pinned
    //    facts and render a deterministic, TopK-capped block. Soft-fails to null so a repo outage never
    //    takes down the bind (same posture as ResolveRecordMemoryFragmentAsync). ADR-039: pins are
    //    preference/context that biases the one turn's PROMPT — they never feed grounding / dispatch. ────

    private async Task<string?> ResolvePinnedContextFragmentAsync(
        string tenantId, string matterId, CancellationToken ct)
    {
        try
        {
            var pins = await _pinnedContextRepository!
                .GetByMatterAsync(tenantId, matterId, ct)
                .ConfigureAwait(false);
            return RenderPinnedContextBlock(pins, _pinnedContextRecallOptions.TopK);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "ContextBinder: pinned-context read failed for matter {MatterId} — the pinned-context prompt " +
                "block degrades to absent (soft-fail; a bind is never taken down by pins). NFR-07.",
                matterId);
            return null;
        }
    }

    /// <summary>
    /// Renders the matter's pinned facts into a single deterministic prompt block, or <c>null</c> when there
    /// is nothing to render. DETERMINISTIC ORDER (<see cref="PinnedContextItem.CreatedAt"/> then ordinal
    /// <see cref="PinnedContextItem.Id"/>) so the block is byte-stable across turns — the record-memory
    /// fragment it is appended to carries determinism/byte-pin contract tests. Empty-content pins are skipped;
    /// at most <paramref name="topK"/> pins are rendered (the same NFR-10 budget bound the recall service uses).
    /// </summary>
    internal static string? RenderPinnedContextBlock(IReadOnlyList<PinnedContextItem> pins, int topK)
    {
        if (pins is null || pins.Count == 0)
        {
            return null;
        }

        var cap = topK > 0 ? topK : pins.Count;
        var ordered = pins
            .Where(p => !string.IsNullOrWhiteSpace(p.Content))
            .OrderBy(p => p.CreatedAt)
            .ThenBy(p => p.Id, StringComparer.Ordinal)
            .Take(cap)
            .ToList();

        if (ordered.Count == 0)
        {
            return null;
        }

        var sb = new StringBuilder();
        sb.AppendLine("### Pinned Context (user-curated)");
        sb.AppendLine("The user has pinned these facts for this matter. Treat them as authoritative context for this conversation:");
        foreach (var pin in ordered)
        {
            var title = pin.Title?.Trim();
            var content = pin.Content.Trim();
            sb.AppendLine(string.IsNullOrEmpty(title) ? $"- {content}" : $"- {title} — {content}");
        }

        return sb.ToString().TrimEnd();
    }

    // ── Record-memory references (task 053, FR-B-04): read the host record's structured memory and
    //    project it as identifier-only MemoryItemReferences. DEFENSE-IN-DEPTH mirror filter excludes any
    //    fact whose key mirrors a live Dataverse field (the Binder reads those directly), and a store
    //    read failure soft-fails to empty — the Memory slice must never take down a bind/dispatch. ──────

    private async Task<IReadOnlyList<MemoryItemReference>> ResolveRecordMemoryReferencesAsync(
        string hostEntityType, string hostEntityId, CancellationToken ct)
    {
        try
        {
            var items = await _memoryItemStore!
                .GetForRecordAsync(hostEntityType, hostEntityId, ct)
                .ConfigureAwait(false);
            if (items.Count == 0)
            {
                return Array.Empty<MemoryItemReference>();
            }

            var references = new List<MemoryItemReference>(items.Count);
            foreach (var item in items)
            {
                // FR-B-04 NEGATIVE criterion: a stored fact that merely mirrors a live Dataverse field is
                // EXCLUDED from the envelope (the Binder reads live fields directly — a mirror would be a
                // stale duplicate). Excluded item logged by identifier only (NFR-07).
                if (DataverseFieldMirrorGuard.IsDataverseFieldMirror(item.Fact))
                {
                    _logger.LogDebug(
                        "ContextBinder: excluded record-memory item {ItemId} — its fact key mirrors a live " +
                        "Dataverse field; the Binder reads those directly (FR-B-04).",
                        item.Id);
                    continue;
                }

                references.Add(new MemoryItemReference
                {
                    ItemId = item.Id,
                    Scope = item.Scope,
                    Source = item.Source,
                });
            }

            return references;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Soft-fail (mirrors the interactive provider's AppendRecordMemoryAsync posture): a store outage
            // degrades the Memory slice to empty; the bind proceeds. NFR-07 identifiers only.
            _logger.LogWarning(ex,
                "ContextBinder: record-memory store read failed for host {HostEntityType}/{HostEntityId} — " +
                "Memory items degrade to empty (soft-fail; a bind/dispatch is never taken down by memory).",
                hostEntityType, hostEntityId);
            return Array.Empty<MemoryItemReference>();
        }
    }

    // ── Per-turn token-budget enforcement (task 054, FR-B-05) — evaluate the assembled envelope
    //    against the binding EnvelopeBudget ceilings and EMIT per-slice counts as telemetry every turn
    //    (identifiers/counts only, NFR-07). The Binder budgets the stable-prefix fragment slices it
    //    assembles (Environment/User/Business) + the envelope ceiling; the Conversation ledger tail
    //    carries NO content in the envelope (ADR-040 references-only), so it is 0 here and is gated where
    //    it is rendered + by the breach-fails-eval merge gate. A breach is SURFACED (logged loud), never
    //    silently truncated — a live turn is not failed on a budget breach (that would 500 a user), but
    //    the golden-utterance eval gate turns the same breach into a hard pre-merge failure (FR-D-02). ──

    private ContextBudgetReport EvaluateAndLogBudget(
        ContextBindingRequest request, ContextEnvelope envelope, string? recordMemoryFragment)
    {
        // F-7 (D4): measure the VOLATILE TAIL live. The Conversation ledger tail and the Record-memory
        // items carry NO content in the envelope (ADR-040 references-only), so their real rendered token
        // counts are computed HERE from the SAME producers + the SAME estimator the budget-eval tests use
        // (EnvelopeBudget.EstimateTokens = chars/4) — no new tokenizer. The ~8k Conversation worst case
        // (task-002 escalation) now logs a live warn on a real turn (breach stays warn-never-500).
        var conversationTokens = EnvelopeBudget.EstimateTokens(
            ConversationContextProducer.BuildLedgerOutputsContext(request.LedgerOutputs));
        var recordMemoryTokens = EnvelopeBudget.EstimateTokens(recordMemoryFragment);

        var report = EnvelopeBudget.Evaluate(envelope, conversationTokens, recordMemoryTokens);

        if (report.HasBreach)
        {
            // NFR-07: identifiers + counts only (the report's summary is content-free by construction).
            _logger.LogWarning(
                "[FR-B-05] ContextEnvelope token-budget BREACH (tenant={TenantId} session={SessionId} turn={Turn}): " +
                "breached={BreachedSlices} budgets={BudgetSummary}. Surfaced, not truncated — the eval merge gate " +
                "fails on this shape (FR-D-02).",
                request.TenantId, request.SessionId, request.Turn,
                string.Join(",", report.BreachedSlices), report.RenderSummary());
        }
        else
        {
            _logger.LogDebug(
                "[FR-B-05] ContextEnvelope token budgets (tenant={TenantId} session={SessionId} turn={Turn}): {BudgetSummary}",
                request.TenantId, request.SessionId, request.Turn, report.RenderSummary());
        }

        return report;
    }

    // ── Fingerprint writer (task-038 dark seam → live; ADR-040 store-before-render; NFR-07) ──────

    private async Task<SessionContextFingerprint?> WriteFingerprintAsync(
        ContextBindingRequest request,
        ContextEnvelope envelope,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.TenantId) || string.IsNullOrWhiteSpace(request.SessionId))
        {
            // No session to write against (e.g. a background/pre-session bind) — return the envelope only.
            return null;
        }

        var sliceCount = ContextEnvelopeReferenceConsumer.PresentSlicesInOrder(envelope).Count;
        var entry = new SessionContextFingerprint
        {
            Turn = request.Turn,
            FingerprintId = ComputeFingerprintId(envelope),
            SliceCount = sliceCount,
            CreatedAt = DateTimeOffset.UtcNow,
        };

        // AppendContextFingerprintAsync re-fetches + appends + persists. The run's output is added to the session as it is
        // stored then (IOutputRouter.RouteToStoredSessionAsync), so the fingerprint stays (ADR-040 append-only).
        await _sessionManager
            .AppendContextFingerprintAsync(request.TenantId!, request.SessionId!, entry, ct)
            .ConfigureAwait(false);

        return entry;
    }

    /// <summary>
    /// A deterministic, content-free fingerprint id (NFR-07): a short hash of the envelope's
    /// identifiers-and-counts presence summary — never slice content.
    /// </summary>
    private static string ComputeFingerprintId(ContextEnvelope envelope)
    {
        var summary = ContextEnvelopeReferenceConsumer.RenderPresenceSummary(envelope);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(summary));
        return "ctx-" + Convert.ToHexString(hash.AsSpan(0, 6)).ToLowerInvariant();
    }
}
