// FR-P3-08 (spaarke-ai-architecture-redesign-r1 task 047) — the work_product disposition
// leg's persistence seam. OutputRouter routes `work_product`-disposition outputs (ADR-040:
// disposition is the ONLY rendering contract) through this narrow persister, which
// generalizes the widgets-r1 topic-registry pattern (sprk_aitopicregistry +
// record-persisted envelope) from "one playbook node per topic" to platform-level,
// Binding-declared persistence — no per-capability persistence code.

using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Sprk.Bff.Api.Models.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.Handlers.Dataverse;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Infrastructure.Dataverse;

namespace Sprk.Bff.Api.Services.Ai;

/// <summary>
/// Persistence seam for the <c>work_product</c> output disposition (ADR-040 / FR-P3-08):
/// <see cref="OutputRouter"/> stores the ledger entry FIRST, then hands the STORED
/// <see cref="SessionOutput"/> here to be written onto the session's host Dataverse
/// record — the envelope OUTLIVES the session (a matter summary belongs on the matter,
/// not just in chat history).
/// </summary>
/// <remarks>
/// <para>
/// <b>Interface rationale (ADR-010 tension, documented — CLAUDE.md §11)</b>:
/// (1) Existing overlap: the shipped record-persisted-outputs slot is the widgets-r1
/// topic-registry pattern (<c>sprk_aitopicregistry</c> + envelope written to
/// <c>sprk_targetfield</c> by a per-playbook <c>UpdateRecord</c> node); this type adds no
/// second slot — it generalizes the SAME registry + envelope contract to every Binding.
/// (2) Extension test: the write must run user-OBO through <see cref="IDataverseUserClient"/>;
/// injecting that client directly into <see cref="OutputRouter"/> would put registry
/// resolution + OData mechanics inside the router and make the leg unmockable at the
/// module boundary (ADR-038) — same seam shape as <see cref="IEmailDispositionSender"/>
/// (task 043, the disposition-leg precedent). (3) Cost of doing nothing: the ADR-040
/// work_product disposition stays a loud <c>NotSupportedException</c> stub and FR-P3-08
/// acceptance ("a work_product capability persists its envelope to the host record")
/// cannot ship.
/// </para>
/// <para>
/// <b>Declaration contract (ADR-039 — Binding is the single routing surface)</b>: WHETHER
/// an output persists is declared on the Binding row alone (<c>sprk_disposition =
/// work_product</c>). WHERE it persists is the capability's <c>sprk_aitopicregistry</c>
/// row — the registry row whose <c>sprk_topicname</c> equals the Binding's capability code
/// (<see cref="Binding.ConsumerCode"/> when meaningful, else
/// <see cref="Binding.ConsumerType"/>) supplies <c>sprk_hostentity</c> +
/// <c>sprk_targetfield</c>, exactly the role it already plays for the shipped insights
/// topics (matter-health → sprk_matter.sprk_performancesummary). The registry carries
/// target-mapping DATA, not a routing decision — no appsettings key, no code list, no new
/// manifest table (spec out-of-scope rule: reuse sprk_aitopicregistry + existing columns).
/// </para>
/// <para>
/// <b>User-OBO (spec MUST)</b>: every call this type makes — entity-set metadata reads,
/// the registry read, and the host-record PATCH — goes through
/// <see cref="IDataverseUserClient"/> under the calling user's exchanged token
/// (fail-closed; no app-only fallback). The user's own security context decides what can
/// be persisted where: a host record the user cannot update surfaces the user's own 404/403.
/// </para>
/// <para>
/// <b>Idempotency (per <c>{bindingId}@t{n}</c>)</b>: the write is a single-field PATCH of
/// the registry-declared target field with <c>If-Match: *</c> (update-only — see
/// <see cref="IDataverseUserClient.PatchAsync"/>; a missing/invisible host record can
/// never be upsert-created). Re-routing the same stored entry overwrites the field with a
/// byte-identical envelope (the envelope embeds the ledger key), and a NEWER turn's
/// envelope replaces an older one — the field always holds the LATEST work product, the
/// same last-write-wins semantics the widgets-r1 node ships. No rows are ever created, so
/// repeated routing cannot duplicate.
/// </para>
/// <para>
/// <b>Confirmation gating (FR-P2-02)</b>: this type performs NO gating. Side-effect
/// gating happens at INVOCATION time — loop tool calls gate by declared
/// <c>side_effect_class</c>/Binding <c>sprk_risk</c> through the ONE pending store, and a
/// gated invocation only reaches the OutputRouter AFTER the gate resolves. By the time an
/// output is being routed, the invocation that produced it was already approved (or was
/// never gate-classed); re-gating a routing leg would create a second gate surface.
/// </para>
/// <para>
/// <b>NFR-07</b>: logs carry identifiers + payload SIZE only (ledger key, topic, entity,
/// record id, target field) — never envelope content.
/// </para>
/// </remarks>
public interface IWorkProductRecordPersister
{
    /// <summary>
    /// Persists one stored work_product ledger entry to the session's host Dataverse
    /// record. Throws on every failure mode (no registry row, host-entity mismatch,
    /// invalid host record id, Dataverse failure) — the caller treats persistence as part
    /// of routing (loud, never a silent skip; the ledger entry remains addressable).
    /// </summary>
    /// <param name="entry">The STORED ledger entry (ADR-040: storage precedes persistence).</param>
    /// <param name="binding">The Binding that declared <c>work_product</c> — supplies the capability code the registry row is keyed on.</param>
    /// <param name="hostContext">The session's host record context (entity type + record id) — the persistence target.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Receipt naming where the envelope landed (identifiers only).</returns>
    Task<WorkProductPersistenceReceipt> PersistAsync(
        SessionOutput entry,
        Binding binding,
        ChatHostContext hostContext,
        CancellationToken cancellationToken = default);
}

/// <summary>Where a work_product envelope was persisted (identifiers only — NFR-07-safe to log).</summary>
public sealed record WorkProductPersistenceReceipt
{
    /// <summary>Host entity logical name the envelope was written to (from the registry row).</summary>
    public required string EntityLogicalName { get; init; }

    /// <summary>Host record id (from the session host context).</summary>
    public required Guid RecordId { get; init; }

    /// <summary>Registry-declared target column that now holds the envelope.</summary>
    public required string TargetField { get; init; }

    /// <summary>Ledger key of the persisted entry (<c>{bindingId}@t{n}</c>).</summary>
    public required string LedgerKey { get; init; }
}

/// <summary>
/// Default <see cref="IWorkProductRecordPersister"/>: resolves the capability's
/// <c>sprk_aitopicregistry</c> target mapping and PATCHes the envelope (derived verbatim
/// from the stored <see cref="SessionOutput"/> — see <see cref="WorkProductEnvelope"/>)
/// onto the host record under user-OBO. See the interface remarks for the full contract.
/// </summary>
public sealed partial class TopicRegistryWorkProductPersister : IWorkProductRecordPersister
{
    /// <summary>Logical name of the shipped record-persisted-outputs registry (widgets-r1 FR-04).</summary>
    internal const string RegistryLogicalName = "sprk_aitopicregistry";

    /// <summary>Envelope schema version — pinned by <c>infra/dataverse/outputschemas/work-product-envelope-v1.schema.json</c>.</summary>
    internal const string EnvelopeSchemaVersion = "1.0";

    [GeneratedRegex(@"^[a-z][a-z0-9_]*\z")]
    private static partial Regex LogicalNameRegex();

    private static readonly JsonSerializerOptions EnvelopeSerializerOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly IDataverseUserClient _dataverse;
    private readonly ILogger<TopicRegistryWorkProductPersister> _logger;
    private readonly Spaarke.Dataverse.IGenericEntityService? _appOnlyEntities;

    /// <param name="appOnlyEntities">Reads the stored row for the engine-event lock (rules-engine task 405h), only when the registry row targets an
    /// event's base date; without it that write is refused.</param>
    public TopicRegistryWorkProductPersister(
        IDataverseUserClient dataverse,
        ILogger<TopicRegistryWorkProductPersister> logger,
        Spaarke.Dataverse.IGenericEntityService? appOnlyEntities = null)
    {
        _appOnlyEntities = appOnlyEntities;
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<WorkProductPersistenceReceipt> PersistAsync(
        SessionOutput entry,
        Binding binding,
        ChatHostContext hostContext,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(binding);
        ArgumentNullException.ThrowIfNull(hostContext);

        var topic = ResolveTopicName(binding);

        if (!Guid.TryParse(hostContext.EntityId, out var recordId) || recordId == Guid.Empty)
        {
            throw new InvalidOperationException(
                $"Work-product persistence for output '{entry.Key}' (topic '{topic}'): the session host context " +
                $"carries an invalid record id ('{hostContext.EntityId}'). The host record IS the persistence " +
                "target — fix the surface that created the session's HostContext.");
        }

        // ── 1. Resolve the registry target mapping (topic → host entity + target field).
        var mapping = await ResolveTargetMappingAsync(topic, entry.Key, hostContext, cancellationToken)
            .ConfigureAwait(false);

        // The core record pair is fixed after create on BFF update paths (RecordTableRule.FixedAfterCreateColumns): a registry
        // row that names one as its target is refused as a bad mapping, before anything is written.
        if (Sprk.Bff.Api.Services.RecordCreation.RecordTableRules.RefuseFixedAfterCreateColumns(
                mapping.HostEntity, [mapping.TargetField]) is { } refusal)
        {
            throw new InvalidOperationException(
                $"Work-product persistence for output '{entry.Key}': registry row for topic '{topic}' targets " +
                $"{mapping.HostEntity}.{mapping.TargetField}, which is not written: {refusal.Reason} ({refusal.RefusalCode}). " +
                "Fix the registry row.");
        }

        // rules-engine task 408b (uac-r2 ruling 4, 2026-12-11): this writer reads no row, so an event's right, family and type are refused
        // on shape alone, whatever the event's origin (no registry row targets them: task 408b notes). Fix the registry row.
        if (Sprk.Bff.Api.Services.Rules.Execution.EngineEventRegardingLock.RefuseLockedColumns(
                mapping.HostEntity, [mapping.TargetField]) is { } lockedColumn)
        {
            throw new InvalidOperationException(
                $"Work-product persistence for output '{entry.Key}': registry row for topic '{topic}' targets " +
                $"{mapping.HostEntity}.{mapping.TargetField}, which is not written: {lockedColumn.Reason} ({lockedColumn.RefusalCode}). " +
                "Fix the registry row.");
        }

        // ebilling-r1 task 165d fix round (EB-D-207; the configuration-built payload rule, #2257): the target column comes from a registry
        // row (configuration), not reviewed code, so it is asked the writer-only column refusal as the Update Record node and the output
        // mapping are: a row that targets a column only its typed writer sets (the invoice's AP export claim) is refused as a bad mapping.
        if (Sprk.Bff.Api.Services.RecordCreation.RecordTableRules.RefuseWriterOnlyColumns(
                mapping.HostEntity, [mapping.TargetField]) is { } writerOnlyColumn)
        {
            throw new InvalidOperationException(
                $"Work-product persistence for output '{entry.Key}': registry row for topic '{topic}' targets " +
                $"{mapping.HostEntity}.{mapping.TargetField}, which is not written: {writerOnlyColumn.Reason} ({writerOnlyColumn.RefusalCode}). " +
                "Fix the registry row.");
        }

        // Task 048 (owner decision 2026-11-04, D-204 extended to updates): a Signal, a Decision Record and a Budget Revision are
        // changed only by their writers (RecordTableRule.CreatedOnlyByItsWriter). A registry row that targets one is refused as a
        // bad mapping, as above, before anything is written.
        if (Sprk.Bff.Api.Services.RecordCreation.RecordTableRules.RefuseWriterOnlyTableUpdate(mapping.HostEntity) is { } writerOnly)
        {
            throw new InvalidOperationException(
                $"Work-product persistence for output '{entry.Key}': registry row for topic '{topic}' targets " +
                $"{mapping.HostEntity}.{mapping.TargetField}, which is not written: {writerOnly.Reason} Fix the registry row.");
        }

        // The message columns of a communication are written only by the services that own message rows: a registry row that
        // targets one is refused as a bad mapping, as above, before anything is written.
        if (Sprk.Bff.Api.Services.RecordCreation.RecordTableRules.RefuseMessageColumns(
                mapping.HostEntity, [mapping.TargetField]) is { } messageColumn)
        {
            throw new InvalidOperationException(
                $"Work-product persistence for output '{entry.Key}': registry row for topic '{topic}' targets " +
                $"{mapping.HostEntity}.{mapping.TargetField}, which is not written: {messageColumn.Reason} ({messageColumn.RefusalCode}). " +
                "Fix the registry row.");
        }

        // ── 2. Derive the envelope VERBATIM from the stored ledger entry (ADR-040: the
        // ledger SessionOutput is the source the persisted envelope derives from).
        var envelopeJson = JsonSerializer.Serialize(
            WorkProductEnvelope.FromStoredEntry(entry),
            EnvelopeSerializerOptions);

        // rules-engine task 405h: whether an event's base date may change depends on the stored row, so the lock reads it app-only (a fault, or no
        // app-only reader, refuses). Any other target reads nothing here: the locked columns were refused on shape above.
        if (await Sprk.Bff.Api.Services.Rules.Execution.EngineEventRegardingLock.RefuseUpdateAsync(
                _appOnlyEntities, mapping.HostEntity, recordId, [KeyValuePair.Create(mapping.TargetField, (object?)envelopeJson)], personCanRead: null,
                _logger, cancellationToken).ConfigureAwait(false) is { } lockRefusal)
        {
            throw new InvalidOperationException(
                $"Work-product persistence for output '{entry.Key}': {mapping.HostEntity}.{mapping.TargetField} is not written: " +
                $"{lockRefusal.Reason} ({lockRefusal.RefusalCode}).");
        }

        // ── 3. PATCH the single registry-declared column under the USER's token.
        // Entity-set resolution under the same token (write-handler pattern): a host table
        // invisible to the user 404s here, BEFORE any write is attempted.
        var hostEntitySet = await GetEntitySetNameAsync(mapping.HostEntity, entry.Key, cancellationToken)
            .ConfigureAwait(false);

        string patchBody;
        {
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream))
            {
                writer.WriteStartObject();
                writer.WriteString(mapping.TargetField, envelopeJson);
                writer.WriteEndObject();
            }
            patchBody = System.Text.Encoding.UTF8.GetString(stream.ToArray());
        }

        // If-Match: * (update-only) — see IDataverseUserClient.PatchAsync. Single-field
        // overwrite: idempotent per entry, last-write-wins across turns (class remarks).
        var response = await _dataverse.PatchAsync(
            $"{hostEntitySet}({recordId:D})",
            patchBody,
            cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccess)
        {
            // The user's OWN access error surfaces (user-OBO — never escalates); the ledger
            // entry stays addressable (storage already happened in OutputRouter). Task 032 review: a failed token
            // exchange rides as the inner exception, so a detached run tells it from a refused write (ADR-052
            // condition 5) while every other caller still sees this type and message.
            throw new InvalidOperationException(
                $"Work-product persistence for output '{entry.Key}' failed: PATCH " +
                $"{mapping.HostEntity}({recordId:D}).{mapping.TargetField} returned {response.StatusCode} " +
                $"({response.ErrorCode}): {response.ErrorMessage}. The entry WAS stored to the session ledger " +
                "(ADR-040); only the record persistence failed.",
                CallerTokenFailureOf(response));
        }

        // NFR-07: identifiers + size only.
        _logger.LogInformation(
            "Work-product output persisted: key={Key} topic={Topic} entity={Entity} recordId={RecordId} " +
            "targetField={TargetField} envelopeBytes={EnvelopeBytes}",
            entry.Key, topic, mapping.HostEntity, recordId, mapping.TargetField, envelopeJson.Length);

        return new WorkProductPersistenceReceipt
        {
            EntityLogicalName = mapping.HostEntity,
            RecordId = recordId,
            TargetField = mapping.TargetField,
            LedgerKey = entry.Key,
        };
    }

    /// <summary>
    /// The registry join key: the Binding's capability code —
    /// <see cref="Binding.ConsumerCode"/> when it is a meaningful discriminator, else
    /// <see cref="Binding.ConsumerType"/> (resolution treats null/empty code as
    /// <c>"default"</c>, which is not a topic). Mirrors how the shipped insights rows key
    /// the registry by canonical capability name.
    /// </summary>
    internal static string ResolveTopicName(Binding binding) =>
        !string.IsNullOrWhiteSpace(binding.ConsumerCode)
        && !string.Equals(binding.ConsumerCode, "default", StringComparison.OrdinalIgnoreCase)
            ? binding.ConsumerCode!
            : binding.ConsumerType;

    /// <summary>
    /// Reads the enabled, active <c>sprk_aitopicregistry</c> row for <paramref name="topic"/>
    /// and validates its declared host entity against the session host context. Loud on
    /// every miss — a Binding that declares work_product WITHOUT a resolvable target
    /// mapping is a catalog authoring error, never a silent skip.
    /// </summary>
    private async Task<(string HostEntity, string TargetField)> ResolveTargetMappingAsync(
        string topic,
        string ledgerKey,
        ChatHostContext hostContext,
        CancellationToken cancellationToken)
    {
        var registrySet = await GetEntitySetNameAsync(RegistryLogicalName, ledgerKey, cancellationToken)
            .ConfigureAwait(false);

        var response = await _dataverse.GetAsync(RegistryTargetQuery(registrySet, topic), cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccess || response.Body is null)
        {
            throw new InvalidOperationException(
                $"Work-product persistence for output '{ledgerKey}': the topic-registry read for topic " +
                $"'{topic}' failed ({response.StatusCode} {response.ErrorCode}): {response.ErrorMessage}.",
                CallerTokenFailureOf(response));
        }

        var rows = RegistryRows(response.Body);
        var selection = SelectRegistryTarget(rows, hostContext.EntityType);
        switch (selection.Outcome)
        {
            case RegistryTargetOutcome.Found:
                return (selection.HostEntity!, selection.TargetField!);

            case RegistryTargetOutcome.NoRows:
                throw new InvalidOperationException(
                    $"Work-product persistence for output '{ledgerKey}': no enabled sprk_aitopicregistry row " +
                    $"declares topic '{topic}'. The Binding declares disposition work_product, so a registry row " +
                    "(sprk_topicname = the Binding's capability code, sprk_hostentity + sprk_targetfield = the " +
                    "persistence target) MUST exist — author it in the topic-registry model-driven app (widgets-r1 " +
                    "FR-09 SME form); no code change is required.");

            case RegistryTargetOutcome.Malformed:
                throw new InvalidOperationException(
                    $"Work-product persistence for output '{ledgerKey}': registry row for topic '{topic}' " +
                    $"carries a malformed sprk_hostentity/sprk_targetfield ('{selection.HostEntity}'/'{selection.TargetField}') — " +
                    "logical names must match ^[a-z][a-z0-9_]*$. Fix the registry row.");

            default:
                throw new InvalidOperationException(
                    $"Work-product persistence for output '{ledgerKey}': topic '{topic}' is registered, but no " +
                    $"registry row targets the session's host entity '{hostContext.EntityType}' " +
                    $"(registered host entities: {string.Join(", ", rows.Select(r => GetString(r, "sprk_hostentity") ?? "?"))}). " +
                    "Either the capability was invoked outside its declared host context, or the registry row's " +
                    "sprk_hostentity needs correcting.");
        }
    }

    /// <summary>How <see cref="SelectRegistryTarget"/> answered.</summary>
    internal enum RegistryTargetOutcome
    {
        /// <summary>A row for the host entity names a well-formed table and column.</summary>
        Found,

        /// <summary>The topic has no enabled, active row.</summary>
        NoRows,

        /// <summary>The topic has rows, and none of them targets the host entity.</summary>
        NoRowForHost,

        /// <summary>The first row for the host entity names a table or column that is not a plain logical name.</summary>
        Malformed,
    }

    /// <summary>The registry row <see cref="SelectRegistryTarget"/> chose (the raw values on <see cref="RegistryTargetOutcome.Malformed"/>).</summary>
    internal readonly record struct RegistryTargetSelection(RegistryTargetOutcome Outcome, string? HostEntity, string? TargetField);

    /// <summary>
    /// spaarkeai-mcp-bff-api-r2 task 032 review: THE topic-registry read, shared by this writer and <c>RecordTopicReader</c> (the read of the
    /// value written), so both ask for the same rows in the same order. Ordered by the row id so the order is stated, not the server's choice.
    /// </summary>
    internal static string RegistryTargetQuery(string registrySet, string topic)
    {
        // OData string literals escape single quotes by doubling them.
        var escapedTopic = topic.Replace("'", "''", StringComparison.Ordinal);
        return $"{registrySet}?$select=sprk_topicname,sprk_mode,sprk_hostentity,sprk_targetfield" +
               $"&$filter=sprk_topicname eq '{escapedTopic}' and sprk_enabled eq true and statecode eq 0" +
               "&$orderby=sprk_aitopicregistryid asc";
    }

    /// <summary>The rows of a registry read's body (none when it has no <c>value</c> array).</summary>
    internal static List<JsonElement> RegistryRows(JsonElement? body) =>
        body is { ValueKind: JsonValueKind.Object } b && b.TryGetProperty("value", out var value) && value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray().ToList()
            : new List<JsonElement>();

    /// <summary>
    /// spaarkeai-mcp-bff-api-r2 task 032 review: THE row selection, shared by this writer and <c>RecordTopicReader</c>, so the reader reads
    /// the column this writer wrote. The host entity selects the row when a topic targets several host entities (one registry row per
    /// topic+mode; distinct modes may target different entities); both sides normalize through the vocabulary the host context uses
    /// (<see cref="EntityTypeNormalizer"/>). The first row (in <see cref="RegistryTargetQuery"/> order) for the host wins.
    /// </summary>
    internal static RegistryTargetSelection SelectRegistryTarget(IReadOnlyList<JsonElement> rows, string hostEntityType)
    {
        if (rows.Count == 0)
        {
            return new RegistryTargetSelection(RegistryTargetOutcome.NoRows, null, null);
        }

        var host = EntityTypeNormalizer.Normalize(hostEntityType);
        foreach (var row in rows)
        {
            var hostEntity = GetString(row, "sprk_hostentity");
            var targetField = GetString(row, "sprk_targetfield");
            if (hostEntity is null || targetField is null)
            {
                continue;
            }

            if (!string.Equals(EntityTypeNormalizer.Normalize(hostEntity), host, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            // Defense-in-depth: the registry is maker-editable NVARCHAR data. Reject values
            // that are not plain Dataverse logical names before they reach an OData path or
            // a PATCH body (same posture as the dataverse.* write handlers).
            return LogicalNameRegex().IsMatch(hostEntity) && LogicalNameRegex().IsMatch(targetField)
                ? new RegistryTargetSelection(RegistryTargetOutcome.Found, hostEntity, targetField)
                : new RegistryTargetSelection(RegistryTargetOutcome.Malformed, hostEntity, targetField);
        }

        return new RegistryTargetSelection(RegistryTargetOutcome.NoRowForHost, null, null);
    }

    /// <summary>
    /// Entity-set resolution under the user's token (read-handler pattern) — a table the
    /// user cannot see fails here with the user's own error, before any write.
    /// </summary>
    private async Task<string> GetEntitySetNameAsync(
        string logicalName,
        string ledgerKey,
        CancellationToken cancellationToken)
    {
        var response = await _dataverse.GetAsync(
            $"EntityDefinitions(LogicalName='{logicalName}')?$select=EntitySetName",
            cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccess || response.Body is null)
        {
            throw new InvalidOperationException(
                $"Work-product persistence for output '{ledgerKey}': entity-set resolution for " +
                $"'{logicalName}' failed ({response.StatusCode} {response.ErrorCode}): {response.ErrorMessage}.",
                CallerTokenFailureOf(response));
        }

        return GetString(response.Body.Value, "EntitySetName")
            ?? throw new InvalidOperationException(
                $"Work-product persistence for output '{ledgerKey}': table '{logicalName}' has no entity-set name.");
    }

    /// <summary>
    /// Task 032 review: a failed caller token exchange on ANY of the save's user-token calls (the registry and
    /// entity-set reads as well as the PATCH) rides as the inner exception, so a detached run reports auth_expired
    /// rather than a failed save (ADR-052 condition 5). Every other caller still sees the same
    /// <see cref="InvalidOperationException"/> type and message.
    /// </summary>
    private static DataverseCallerTokenException? CallerTokenFailureOf(DataverseUserResponse response) =>
        DataverseCallerTokenException.IsExchangeFailure(response)
            ? new DataverseCallerTokenException("The caller's token exchange for the work-product save failed.", response)
            : null;

    private static string? GetString(JsonElement element, string propertyName) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(propertyName, out var property)
        && property.ValueKind == JsonValueKind.String
            ? property.GetString()
            : null;
}

/// <summary>
/// The persisted work-product envelope, derived VERBATIM from a stored ledger
/// <see cref="SessionOutput"/> (ADR-040: the ledger is the source; the record copy is a
/// projection). Serialized as a JSON string into the registry-declared longtext column —
/// the generalized successor of the widgets-r1 FR-14 envelope (<c>schemaVersion</c> +
/// <c>generatedAt</c> kept; topic-specific members replaced by the ledger identity +
/// schema-validated payload). Contract pinned at
/// <c>infra/dataverse/outputschemas/work-product-envelope-v1.schema.json</c> (NFR-06).
/// </summary>
public sealed record WorkProductEnvelope
{
    /// <summary>Envelope schema version (literal string, widgets-r1 convention — never an int).</summary>
    [JsonPropertyName("schemaVersion")]
    public required string SchemaVersion { get; init; }

    /// <summary>Addressable ledger key (<c>{bindingId}@t{n}</c>) — ties the record copy back to its session ledger source.</summary>
    [JsonPropertyName("ledgerKey")]
    public required string LedgerKey { get; init; }

    /// <summary>Binding (<c>sprk_playbookconsumer</c>) id that produced the output.</summary>
    [JsonPropertyName("bindingId")]
    public required string BindingId { get; init; }

    /// <summary>Stable use-case vocabulary id (canonical §3).</summary>
    [JsonPropertyName("ucId")]
    public required string UcId { get; init; }

    /// <summary>Session turn ordinal the output was produced on.</summary>
    [JsonPropertyName("turn")]
    public required int Turn { get; init; }

    /// <summary>Ledger disposition vocabulary value (<c>work_product</c> on this leg).</summary>
    [JsonPropertyName("disposition")]
    public required string Disposition { get; init; }

    /// <summary>UTC timestamp the output was written to the ledger (envelope generation time).</summary>
    [JsonPropertyName("generatedAt")]
    public required DateTimeOffset GeneratedAt { get; init; }

    /// <summary>Citations / document ids / ledger keys the output was grounded on (identifiers only). Omitted when none.</summary>
    [JsonPropertyName("sourceRefs")]
    public IReadOnlyList<string>? SourceRefs { get; init; }

    /// <summary>The schema-validated capability output — the stored ledger payload, verbatim.</summary>
    [JsonPropertyName("payload")]
    public required JsonElement Payload { get; init; }

    /// <summary>Derives the envelope from a stored ledger entry — field-for-field, no reshaping.</summary>
    public static WorkProductEnvelope FromStoredEntry(SessionOutput entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return new WorkProductEnvelope
        {
            SchemaVersion = TopicRegistryWorkProductPersister.EnvelopeSchemaVersion,
            LedgerKey = entry.Key,
            BindingId = entry.BindingId,
            UcId = entry.UcId,
            Turn = entry.Turn,
            Disposition = entry.Disposition,
            GeneratedAt = entry.CreatedAt,
            SourceRefs = entry.SourceRefs is { Count: > 0 } ? entry.SourceRefs : null,
            Payload = entry.Payload,
        };
    }
}
