using System.Globalization;
using System.ServiceModel;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Bulk;
using Spaarke.Dataverse.Onboarding;
using Sprk.Bff.Api.Services.Dataverse;

namespace Sprk.Bff.Api.Services.Onboarding;

/// <summary>The kind of an import batch the create route accepts (<c>sprk_batchkind</c>); Correction batches are built by task 060 only.</summary>
public enum ImportBatchKind
{
    PreLoad = 100000000,
    Main = 100000001,
    Delta = 100000002,
    Correction = 100000003,
}

/// <summary>A validated create request (the route parsed it; <see cref="OnboardingBatchRequests.ParseCreate"/>).</summary>
public sealed record OnboardingBatchCreateInput(
    string Name, string CustomerId, string SourceSystem, ImportBatchKind Kind, DateOnly CutoverDate, string TriggerPolicyRequest);

/// <summary>What became of a create.</summary>
public enum OnboardingBatchCreateOutcome
{
    /// <summary>A Draft batch was created.</summary>
    Created,

    /// <summary>The batch exists with exactly these fields and the resolved owner; nothing was written.</summary>
    Existing,

    /// <summary>A batch of this customer and name exists with other fields, or under another owner; nothing was written.</summary>
    Conflict,

    /// <summary>The ownership resolver refused (no usable approver team); nothing was written.</summary>
    OwnerUnresolved,

    /// <summary>Dataverse refused the approver team as owner (it lacks the approver role's Read on the table); nothing was written.</summary>
    ApproverRoleMissing,
}

/// <summary>The create's result.</summary>
public sealed record OnboardingBatchCreateResult(OnboardingBatchCreateOutcome Outcome, Guid BatchId, ImportBatchStatus? Status);

/// <summary>What became of a trigger policy request.</summary>
public enum OnboardingPolicyRequestOutcome
{
    /// <summary>The request was stored (and a Validated batch moved to Staged).</summary>
    Stored,

    /// <summary>The batch already holds this request; nothing was written.</summary>
    Unchanged,

    /// <summary>The batch is past validation (or in an unknown status); nothing was written.</summary>
    WrongState,

    /// <summary>The batch changed between the read and the write; nothing was written.</summary>
    Changed,

    /// <summary>The batch does not exist (it vanished after the filter ran).</summary>
    NotFound,
}

/// <summary>The trigger policy request's result.</summary>
public sealed record OnboardingPolicyRequestResult(OnboardingPolicyRequestOutcome Outcome, ImportBatchStatus? Status);

/// <summary>
/// The one creator of import batches, and the one writer of their trigger policy request (spaarke-data-onboarding-r1 task 048; uac-r2
/// 2026-12-08; owner D-ON-21, D-ON-24). The routes' filter has already decided the caller holds <see cref="OnboardingCapability.OperateBatch"/>.
/// </summary>
/// <remarks>
/// <para><b>Owner.</b> The service resolves the owner itself (<see cref="IRecordOwnershipResolver.ResolveOwnerAsync"/> over
/// <see cref="RecordOwnershipContext.ForChild"/>): the resolver's table rule for a batch row gives the configured approver team, bound by
/// its id (D-ON-24). <b>No method takes an owner id or a team</b>: a caller cannot choose who owns a batch. A refusal is
/// <see cref="OnboardingBatchCreateOutcome.OwnerUnresolved"/> and nothing is written. Dataverse refuses a team that holds no Read on the
/// table as owner (0x80040299, live finding 2026-12-09): that is <see cref="OnboardingBatchCreateOutcome.ApproverRoleMissing"/>, a
/// configuration fault (the approver team lacks the "Spaarke Onboarding Approver" role), never a 500.</para>
/// <para><b>Person.</b> <c>sprk_createdbyperson</c> is the caller the filter resolved from their own token, never a value of the request.</para>
/// <para><b>Idempotent.</b> The batch id is customer id + name (<see cref="ImportBatchStore.BatchIdFor"/>): a repeat with equal fields
/// under the same owner is <see cref="OnboardingBatchCreateOutcome.Existing"/> and writes nothing (the person first recorded stays).</para>
/// <para><b>Writer split.</b> The create writes the batch's identity, kind, cutover date and request; the request route writes only the
/// request (<see cref="ImportBatchStore.SetTriggerPolicyRequestAsync"/>). Neither ever writes <c>sprk_triggerpolicy</c> (the job's, at
/// validate) or <c>sprk_triggerpolicyhash</c> (the approval's).</para>
/// <para>§11: <i>Existing</i> - nothing creates a batch (uac-r2 open item 2026-12-08); <see cref="OnboardingStageRunCreator"/> is the
/// pattern. <i>Extension</i> - the stage-run creator creates runs of an existing batch and cannot create the batch it needs.
/// <i>Cost of doing nothing</i> - no batch can be created with an owner and a recorded person, and no trigger policy can be chosen.</para>
/// </remarks>
public class OnboardingBatchCreateService
{
    /// <summary>The batch table, spelled here so the ownership census sees the create.</summary>
    private const string BatchEntity = "sprk_importbatch";

    /// <summary>0x80040299 as a signed 32-bit integer: Dataverse refuses the owner (it lacks a privilege on the table).</summary>
    internal const int OwnerLacksPrivilegeErrorCode = -2147220839;

    private static readonly string[] ExistingColumns =
    [
        ImportBatchStore.NameColumn, ImportBatchStore.CustomerIdColumn, ImportBatchStore.SourceSystemColumn, ImportBatchStore.BatchKindColumn,
        ImportBatchStore.CutoverDateColumn, ImportBatchStore.TriggerPolicyRequestColumn, ImportBatchStore.OwnerColumn, ImportBatchStore.StatusColumn,
    ];

    private readonly IGenericEntityService _entities;
    private readonly IRecordOwnershipResolver _ownership;
    private readonly ImportBatchStore _store;
    private readonly ILogger<OnboardingBatchCreateService> _logger;

    public OnboardingBatchCreateService(
        IGenericEntityService entities, IRecordOwnershipResolver ownership, ImportBatchStore store, ILogger<OnboardingBatchCreateService> logger)
    {
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _ownership = ownership ?? throw new ArgumentNullException(nameof(ownership));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>Test seam for Moq.</summary>
    protected OnboardingBatchCreateService()
    {
        _entities = null!;
        _ownership = null!;
        _store = null!;
        _logger = null!;
    }

    /// <summary>Creates the Draft batch of <paramref name="input"/> for <paramref name="callingPerson"/>, or returns the equal existing one.</summary>
    public virtual async Task<OnboardingBatchCreateResult> CreateAsync(OnboardingBatchCreateInput input, Guid callingPerson, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.Kind == ImportBatchKind.Correction)
        {
            throw new ArgumentException("Correction batches are built by the correction builder only.", nameof(input));
        }

        if (callingPerson == Guid.Empty)
        {
            throw new ArgumentException("A batch names the person who asked for it.", nameof(callingPerson));
        }

        var batchId = ImportBatchStore.BatchIdFor(input.CustomerId, input.Name);
        var entity = new Entity(BatchEntity, batchId)
        {
            [ImportBatchStore.NameColumn] = input.Name,
            [ImportBatchStore.CustomerIdColumn] = input.CustomerId,
            [ImportBatchStore.SourceSystemColumn] = input.SourceSystem,
            [ImportBatchStore.BatchKindColumn] = new OptionSetValue((int)input.Kind),
            [ImportBatchStore.CutoverDateColumn] = input.CutoverDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified),
            [ImportBatchStore.TriggerPolicyRequestColumn] = input.TriggerPolicyRequest,
            [ImportBatchStore.StatusColumn] = new OptionSetValue((int)ImportBatchStatus.Draft),
        };

        var owner = await _ownership.ResolveOwnerAsync(RecordOwnershipContext.ForChild(entity), ct).ConfigureAwait(false);
        if (!owner.IsOwned || owner.OwningTeamId is not { } teamId)
        {
            _logger.LogWarning("Import batch {BatchId} not created: no owner resolved ({ReasonCode})", batchId, owner.RefusalCode);
            return new OnboardingBatchCreateResult(OnboardingBatchCreateOutcome.OwnerUnresolved, batchId, null);
        }

        entity["ownerid"] = new EntityReference("team", teamId);
        RecordCreatorPerson.Stamp(entity, callingPerson);

        try
        {
            await _entities.CreateAsync(entity, ct).ConfigureAwait(false);
            _logger.LogInformation("Import batch {BatchId} created as Draft (kind {Kind}) for systemuser {SystemUserId}", batchId, input.Kind, callingPerson);
            return new OnboardingBatchCreateResult(OnboardingBatchCreateOutcome.Created, batchId, ImportBatchStatus.Draft);
        }
        catch (Exception ex) when (HasErrorCode(ex, OwnerLacksPrivilegeErrorCode))
        {
            _logger.LogError(
                "Import batch {BatchId} not created: Dataverse refused the approver team {TeamId} as owner (0x80040299); the team needs the "
                + "\"Spaarke Onboarding Approver\" role", batchId, teamId);
            return new OnboardingBatchCreateResult(OnboardingBatchCreateOutcome.ApproverRoleMissing, batchId, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // A repeated create fails on the primary key: the batch already exists. Anything else rethrows.
            var existing = await ReadExistingAsync(batchId, ct).ConfigureAwait(false);
            if (existing is null)
            {
                throw;
            }

            var status = ImportBatchStatuses.TryFromOptionValue(existing.GetAttributeValue<OptionSetValue>(ImportBatchStore.StatusColumn)?.Value, out var s)
                ? s
                : (ImportBatchStatus?)null;
            if (!SameBatch(existing, input, teamId))
            {
                _logger.LogInformation("Import batch {BatchId} exists with other fields or another owner; not created", batchId);
                return new OnboardingBatchCreateResult(OnboardingBatchCreateOutcome.Conflict, batchId, status);
            }

            _logger.LogInformation("Import batch {BatchId} already exists with these fields; nothing written", batchId);
            return new OnboardingBatchCreateResult(OnboardingBatchCreateOutcome.Existing, batchId, status);
        }
    }

    /// <summary>Stores <paramref name="requestJson"/> (canonical) as the batch's trigger policy request for <paramref name="callingPerson"/>.</summary>
    public virtual async Task<OnboardingPolicyRequestResult> SetTriggerPolicyRequestAsync(
        Guid batchId, string requestJson, Guid callingPerson, CancellationToken ct)
    {
        var snapshot = await _store.ReadAsync(batchId, [ImportBatchStore.TriggerPolicyRequestColumn], ct).ConfigureAwait(false);
        if (snapshot is null)
        {
            return new OnboardingPolicyRequestResult(OnboardingPolicyRequestOutcome.NotFound, null);
        }

        var result = await _store.SetTriggerPolicyRequestAsync(snapshot, requestJson, callingPerson, ct).ConfigureAwait(false);
        return result.Outcome switch
        {
            ImportBatchTransitionOutcome.Applied => new(OnboardingPolicyRequestOutcome.Stored, result.To),
            ImportBatchTransitionOutcome.NoOp => new(OnboardingPolicyRequestOutcome.Unchanged, snapshot.Status),
            ImportBatchTransitionOutcome.Changed => new(OnboardingPolicyRequestOutcome.Changed, snapshot.Status),
            _ => new(OnboardingPolicyRequestOutcome.WrongState, snapshot.Status),
        };
    }

    private static bool SameBatch(Entity existing, OnboardingBatchCreateInput input, Guid teamId)
    {
        var owner = existing.GetAttributeValue<EntityReference>(ImportBatchStore.OwnerColumn);
        var cutover = existing.GetAttributeValue<DateTime?>(ImportBatchStore.CutoverDateColumn);
        return owner is not null && string.Equals(owner.LogicalName, "team", StringComparison.OrdinalIgnoreCase) && owner.Id == teamId
            && string.Equals(existing.GetAttributeValue<string>(ImportBatchStore.NameColumn), input.Name, StringComparison.Ordinal)
            && string.Equals(existing.GetAttributeValue<string>(ImportBatchStore.CustomerIdColumn), input.CustomerId, StringComparison.Ordinal)
            && string.Equals(existing.GetAttributeValue<string>(ImportBatchStore.SourceSystemColumn), input.SourceSystem, StringComparison.Ordinal)
            && existing.GetAttributeValue<OptionSetValue>(ImportBatchStore.BatchKindColumn)?.Value == (int)input.Kind
            && cutover is { } date && DateOnly.FromDateTime(date) == input.CutoverDate
            && string.Equals(existing.GetAttributeValue<string>(ImportBatchStore.TriggerPolicyRequestColumn), input.TriggerPolicyRequest, StringComparison.Ordinal);
    }

    private async Task<Entity?> ReadExistingAsync(Guid batchId, CancellationToken ct)
    {
        try
        {
            return await _entities.RetrieveAsync(BatchEntity, batchId, ExistingColumns, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The read decides only whether the failed create was a duplicate; if it cannot tell, the create's own failure surfaces.
            _logger.LogWarning("Import batch {BatchId}: the duplicate check could not read the row ({ExceptionType})", batchId, ex.GetType().Name);
            return null;
        }
    }

    private static bool HasErrorCode(Exception ex, int errorCode)
    {
        for (var current = ex; current is not null; current = current.InnerException)
        {
            if (current is FaultException<OrganizationServiceFault> fault && fault.Detail?.ErrorCode == errorCode)
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>
/// Strict parsing of the two routes' bodies (task 048; ADR-019: a refusal names the field, never the value). Unknown and duplicate
/// properties are refused, so a body naming a person (or any other column) changes nothing.
/// </summary>
public static partial class OnboardingBatchRequests
{
    /// <summary>A malformed request (400).</summary>
    public const string InvalidRequestCode = "ONBOARDING_INVALID_REQUEST";

    /// <summary>A kind the create route does not accept, Correction included (400; only the correction builder creates those).</summary>
    public const string KindInvalidCode = "ONBOARDING_BATCH_KIND_INVALID";

    /// <summary>The preset names a request may carry (task 040's two presets and a custom document).</summary>
    public const string PresetInitialImport = TriggerPolicyPresets.InitialImportName;

    /// <summary>The delta preset.</summary>
    public const string PresetDelta = TriggerPolicyPresets.DeltaName;

    /// <summary>A custom document (validated against the job's descriptors at validate, not here).</summary>
    public const string PresetCustom = "custom";

    [GeneratedRegex("^[a-z][a-z0-9]{2,7}$", RegexOptions.CultureInvariant)]
    private static partial Regex CustomerIdPattern();

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9 ._-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex NamePattern();

    private static readonly string[] CreateProperties = ["cutoverDate", "customerId", "kind", "name", "sourceSystem", "triggerPolicyRequest"];
    private static readonly string[] RequestProperties = ["document", "preset", "recordCutoff"];

    /// <summary>A refusal: the code and the field it names.</summary>
    public sealed record Refusal(string Code, string Field);

    /// <summary>Parses the create body; null input on refusal.</summary>
    public static (OnboardingBatchCreateInput? Input, Refusal? Refusal) ParseCreate(JsonElement root)
    {
        if (ReadObject(root, CreateProperties) is not { } properties)
        {
            return (null, new Refusal(InvalidRequestCode, "body"));
        }

        var name = Text(properties, "name");
        if (name is null || name.Length > ImportBatchStore.MaxNameLength || name != name.Trim() || !NamePattern().IsMatch(name))
        {
            return (null, new Refusal(InvalidRequestCode, "name"));
        }

        var customerId = Text(properties, "customerId");
        if (customerId is null || !CustomerIdPattern().IsMatch(customerId))
        {
            return (null, new Refusal(InvalidRequestCode, "customerId"));
        }

        var sourceSystem = Text(properties, "sourceSystem");
        if (SourceKey.ValidateSourceSystem(sourceSystem) is not null)
        {
            return (null, new Refusal(InvalidRequestCode, "sourceSystem"));
        }

        ImportBatchKind? kind = Text(properties, "kind") switch
        {
            "Pre-load" => ImportBatchKind.PreLoad,
            "Main" => ImportBatchKind.Main,
            "Delta" => ImportBatchKind.Delta,
            _ => null,
        };
        if (kind is null)
        {
            return (null, new Refusal(KindInvalidCode, "kind"));
        }

        if (!TryDate(properties, "cutoverDate", out var cutover))
        {
            return (null, new Refusal(InvalidRequestCode, "cutoverDate"));
        }

        if (!properties.TryGetValue("triggerPolicyRequest", out var requestElement))
        {
            return (null, new Refusal(InvalidRequestCode, "triggerPolicyRequest"));
        }

        var (request, refusal) = ParsePolicyRequest(requestElement);
        if (request is null)
        {
            return (null, refusal! with { Field = "triggerPolicyRequest." + refusal.Field });
        }

        return (new OnboardingBatchCreateInput(name, customerId, sourceSystem!, kind.Value, cutover, request), null);
    }

    /// <summary>
    /// Parses a trigger policy request into its canonical text (ordinal keys, no whitespace): <c>{"preset":"delta"}</c>,
    /// <c>{"preset":"initial-import","recordCutoff":"yyyy-MM-dd"}</c> or <c>{"document":{…canonical policy…},"preset":"custom"}</c>. Checks
    /// structure only (D-ON-23 §1): the preset is one of the three, a cutoff is an absolute date and only on initial-import, a document is
    /// only on custom and passes the policy's strict parse; its column names are checked by the job at validate.
    /// </summary>
    public static (string? Canonical, Refusal? Refusal) ParsePolicyRequest(JsonElement element)
    {
        if (ReadObject(element, RequestProperties) is not { } properties)
        {
            return (null, new Refusal(InvalidRequestCode, "request"));
        }

        var preset = Text(properties, "preset");
        var hasCutoff = properties.ContainsKey("recordCutoff");
        var hasDocument = properties.ContainsKey("document");
        switch (preset)
        {
            case PresetInitialImport:
                if (hasDocument)
                {
                    return (null, new Refusal(InvalidRequestCode, "document"));
                }

                if (!TryDate(properties, "recordCutoff", out var cutoff))
                {
                    return (null, new Refusal(InvalidRequestCode, "recordCutoff"));
                }

                return (Serialize(w =>
                {
                    w.WriteString("preset", PresetInitialImport);
                    w.WriteString("recordCutoff", cutoff.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                }), null);

            case PresetDelta:
                if (hasCutoff || hasDocument)
                {
                    return (null, new Refusal(InvalidRequestCode, hasCutoff ? "recordCutoff" : "document"));
                }

                return (Serialize(w => w.WriteString("preset", PresetDelta)), null);

            case PresetCustom:
                if (hasCutoff)
                {
                    return (null, new Refusal(InvalidRequestCode, "recordCutoff"));
                }

                if (!properties.TryGetValue("document", out var document) || document.ValueKind != JsonValueKind.Object)
                {
                    return (null, new Refusal(InvalidRequestCode, "document"));
                }

                ImportTriggerPolicy policy;
                try
                {
                    policy = ImportTriggerPolicy.Parse(document.GetRawText());
                }
                catch (TriggerPolicyException)
                {
                    return (null, new Refusal(InvalidRequestCode, "document"));
                }

                var canonical = policy.ToCanonicalJson();
                return (Serialize(w =>
                {
                    w.WritePropertyName("document");
                    w.WriteRawValue(canonical, skipInputValidation: true);
                    w.WriteString("preset", PresetCustom);
                }), null);

            default:
                return (null, new Refusal(InvalidRequestCode, "preset"));
        }
    }

    /// <summary>The object's properties, or null when it is not an object, holds a duplicate, or holds a property not in <paramref name="allowed"/>.</summary>
    private static Dictionary<string, JsonElement>? ReadObject(JsonElement element, string[] allowed)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var properties = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        try
        {
            foreach (var property in element.EnumerateObject())
            {
                if (!allowed.Contains(property.Name, StringComparer.Ordinal) || !properties.TryAdd(property.Name, property.Value))
                {
                    return null;
                }
            }
        }
        catch (InvalidOperationException)
        {
            // A property name that is not valid UTF-16 (a lone surrogate escape).
            return null;
        }

        return properties;
    }

    private static string? Text(Dictionary<string, JsonElement> properties, string name)
    {
        if (!properties.TryGetValue(name, out var value) || value.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        try
        {
            return value.GetString() is { Length: > 0 } text ? text : null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>An absolute <c>yyyy-MM-dd</c> date; anything relative ("today", "-30d") or malformed is false.</summary>
    private static bool TryDate(Dictionary<string, JsonElement> properties, string name, out DateOnly date)
    {
        date = default;
        return Text(properties, name) is { } text
            && DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
    }

    private static string Serialize(Action<Utf8JsonWriter> write)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = false }))
        {
            writer.WriteStartObject();
            write(writer);
            writer.WriteEndObject();
        }

        return System.Text.Encoding.UTF8.GetString(buffer.ToArray());
    }
}
