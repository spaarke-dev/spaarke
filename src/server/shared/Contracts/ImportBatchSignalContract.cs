// -----------------------------------------------------------------------------
// ImportBatchSignalContract.cs — a SOURCE-LINKED contract (not a project), the same mechanism as
// KeylessProofContract.cs next to it. spaarke-data-onboarding-r1 task 063 (FR-18, design 8.3, ADR-004 A2).
//
// WHAT IT IS. The envelope of the three batch signals the onboarding pipeline sends to the `onboarding-batch-signals` queue:
// Loaded (the batch is Verified, or Baselining, in Dataverse), Released, RolledBack. The envelope is the ADR-004 Job Contract JSON (the nine fields
// of Services/Jobs/JobContract.cs) so an outside consumer accepts it with no reference to the BFF. Two senders compile this file:
// the BFF's ImportBatchSignalPublisher (Released) and the job's ServiceBusImportBatchSignalSender (Loaded, RolledBack). One
// definition, so both hosts send the same bytes for the same signal.
//
// IDS ONLY (NFR-07). The payload is an allowlist (PayloadFields): contractVersion, batchId, customerId, cutoverDate, signalType,
// triggerPolicyHash, and an optional releaseId. v1 was agreed with spaarke-rules-engine-r1 on 2026-12-11 (their note
// projects/spaarke-rules-engine-r1/notes/onboarding-batch-signal-proposal.md; their task 415 consumes it). A consumer pages the
// batch's rights itself by `sprk_importbatchid`, so no record id travels. Row data cannot enter the envelope: Validate refuses a
// field outside the allowlist, a string over 64 characters, a body over 4 KB, and checks each field's shape (a guid, a customer id,
// a date, a 64-hex hash, a closed set), each with a stable code that never echoes a value (ADR-015, ADR-019).
//
// KEY. `onb-sig:{batchId:N}:{loaded|released|rolledback}` (at most 64 characters; sprk_processingjob.sprk_idempotencykey is text 64).
// The job id is a deterministic GUID of the key, so a re-send is the same message. Service Bus duplicate detection is OFF on these
// queues (ADR-004), so the CONSUMER claims atomically: Spaarke.Dataverse.Onboarding.ImportBatchSignalClaim.TryClaimAsync.
//
// EXTENSION RULE (task 056 and later). A new payload field is exactly three edits: one property on ImportBatchSignalPayload, one
// entry in PayloadFields, and one rule in PayloadRules. It must be an id, a hash, a version or a date (PayloadFieldKind); never a
// label, a name or free text. The contract test enumerates PayloadFields, the payload's properties, the rules and the built JSON
// and fails when any one of them is missing from the others. Bump ContractVersion only for a change a v1 consumer cannot ignore.
// -----------------------------------------------------------------------------

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Spaarke.Dataverse.Onboarding;

namespace Spaarke.Contracts.Onboarding;

/// <summary>The three batch signals. The wire names are <see cref="ImportBatchSignalContract.SignalTypeName"/>.</summary>
internal enum ImportBatchSignalType
{
    /// <summary>The batch is Verified (written in Dataverse): the consumer builds and stages.</summary>
    Loaded = 1,

    /// <summary>The batch is Released: the consumer finalises.</summary>
    Released = 2,

    /// <summary>The batch is Rolled back: the consumer discards.</summary>
    RolledBack = 3,
}

/// <summary>The payload of the envelope: ids, a hash, a version and a date only. Its properties are the allowlist (a contract test pins it).</summary>
/// <param name="ContractVersion">1.</param>
/// <param name="BatchId">The <c>sprk_importbatch</c> row.</param>
/// <param name="CustomerId">The customer the batch belongs to (<c>sprk_customerid</c>).</param>
/// <param name="CutoverDate">The batch's cutover date (<c>sprk_cutoverdate</c>), the as-of date of the consumer's build.</param>
/// <param name="SignalType">The signal.</param>
/// <param name="TriggerPolicyHash">The batch's <c>sprk_triggerpolicyhash</c>, fixed at Approved.</param>
/// <param name="ReleaseId">Optional: the rules release the batch was approved against.</param>
internal sealed record ImportBatchSignalPayload(
    int ContractVersion,
    Guid BatchId,
    string CustomerId,
    DateOnly CutoverDate,
    ImportBatchSignalType SignalType,
    string TriggerPolicyHash,
    string? ReleaseId);

/// <summary>One signal envelope: the nine Job Contract fields.</summary>
internal sealed record ImportBatchSignalEnvelope(
    Guid JobId,
    string JobType,
    string SubjectId,
    string CorrelationId,
    string IdempotencyKey,
    int Attempt,
    int MaxAttempts,
    ImportBatchSignalPayload Payload,
    DateTimeOffset CreatedAt)
{
    /// <summary>The envelope as the compact JSON both senders put on the wire (field order fixed, camelCase).</summary>
    public string ToJson() => ImportBatchSignalContract.Serialize(this);
}

/// <summary>What a sender answers: sent, or refused with a stable code (nothing was sent). A send fault is thrown to the caller, never returned.</summary>
/// <param name="Sent">True when exactly one message went to the queue.</param>
/// <param name="Code">The stable refusal code (<see cref="ImportBatchSignalContract.Codes"/>); null when sent.</param>
internal readonly record struct ImportBatchSignalSendResult(bool Sent, string? Code)
{
    public static ImportBatchSignalSendResult Ok { get; } = new(true, null);

    public static ImportBatchSignalSendResult Refused(string code) => new(false, code);
}

/// <summary>The result of <see cref="ImportBatchSignalContract.Validate(ReadOnlySpan{byte})"/>.</summary>
/// <param name="IsValid">True when the body is a valid v1 envelope.</param>
/// <param name="Code">The first failure's stable code; null when valid. It never carries a value from the body.</param>
internal readonly record struct ImportBatchSignalValidation(bool IsValid, string? Code)
{
    public static ImportBatchSignalValidation Valid { get; } = new(true, null);

    public static ImportBatchSignalValidation Invalid(string code) => new(false, code);
}

/// <summary>The kinds a payload field may have. Only these are allowed to travel (NFR-07); <see cref="Code"/> is the closed signal-type set.</summary>
internal enum PayloadFieldKind
{
    Id,
    Hash,
    Version,
    Date,

    /// <summary>A member of a closed set. Only <c>signalType</c> is one; a new field is never a Code.</summary>
    Code,
}

/// <summary>The one definition of the batch signal.</summary>
internal static partial class ImportBatchSignalContract
{
    /// <summary>The queue every signal goes to (ADR-004 A2: a queue, not a topic; rules-engine-r1 agreed).</summary>
    public const string QueueName = "onboarding-batch-signals";

    /// <summary>The payload version this file defines. A consumer refuses an unknown major version.</summary>
    public const int ContractVersion = 1;

    /// <summary>The largest envelope body, in bytes.</summary>
    public const int MaxBodyBytes = 4096;

    /// <summary>The longest string in the envelope except the correlation id (which has its own rule, up to 128).</summary>
    public const int MaxStringLength = 64;

    /// <summary>Attempts a message may be delivered (the Job Contract's <c>MaxDeliveryCount</c>; a test pins them equal).</summary>
    public const int MaxAttempts = 5;

    /// <summary>The key's prefix.</summary>
    public const string KeyPrefix = "onb-sig:";

    /// <summary>The correlation id rule, shared with the intake engine's envelope (an identifier: nothing that could carry text).</summary>
    [GeneratedRegex(@"^[A-Za-z0-9._:|-]{1,128}\z", RegexOptions.CultureInvariant)]
    internal static partial Regex CorrelationIdPattern();

    [GeneratedRegex(@"^[a-z][a-z0-9]{2,7}\z", RegexOptions.CultureInvariant)]
    private static partial Regex CustomerIdPattern();

    [GeneratedRegex(@"^[0-9a-f]{64}\z", RegexOptions.CultureInvariant)]
    private static partial Regex HashPattern();

    [GeneratedRegex(@"^[A-Za-z0-9._:-]{1,64}\z", RegexOptions.CultureInvariant)]
    private static partial Regex ReleaseIdPattern();

    /// <summary>The envelope's own fields: exactly the ADR-004 Job Contract.</summary>
    public static readonly IReadOnlyList<string> EnvelopeFields =
    [
        "jobId", "jobType", "subjectId", "correlationId", "idempotencyKey", "attempt", "maxAttempts", "payload", "createdAt",
    ];

    /// <summary>
    /// The one optional envelope field: <c>JobSubmissionService</c> serialises the BFF's <c>JobContract</c>, whose computed
    /// <c>IsAtMaxAttempts</c> property goes on the wire too. The consumer accepts it (the intake engine's envelope does the same).
    /// The job sender, which builds the JSON itself, omits it.
    /// </summary>
    public const string OptionalEnvelopeField = "isAtMaxAttempts";

    /// <summary>The payload allowlist (ids only). A field not listed here is refused by <see cref="Validate(ReadOnlySpan{byte})"/>.</summary>
    public static readonly IReadOnlyList<string> PayloadFields =
    [
        "contractVersion", "batchId", "customerId", "cutoverDate", "signalType", "triggerPolicyHash", "releaseId",
    ];

    /// <summary>The rule of each allowed payload field: its kind and whether it is required. The extension rule's third edit.</summary>
    public static readonly IReadOnlyDictionary<string, (PayloadFieldKind Kind, bool Required)> PayloadRules =
        new Dictionary<string, (PayloadFieldKind, bool)>(StringComparer.Ordinal)
        {
            ["contractVersion"] = (PayloadFieldKind.Version, true),
            ["batchId"] = (PayloadFieldKind.Id, true),
            ["customerId"] = (PayloadFieldKind.Id, true),
            ["cutoverDate"] = (PayloadFieldKind.Date, true),
            ["signalType"] = (PayloadFieldKind.Code, true),
            ["triggerPolicyHash"] = (PayloadFieldKind.Hash, true),
            ["releaseId"] = (PayloadFieldKind.Id, false),
        };

    /// <summary>The stable codes (ADR-019). A code never carries a value from the message.</summary>
    public static class Codes
    {
        // Senders.
        public const string StatusNotWritten = "ONBOARDING_SIGNAL_STATUS_NOT_WRITTEN";
        public const string BatchNotFound = "ONBOARDING_SIGNAL_BATCH_NOT_FOUND";
        public const string BatchFactsMissing = "ONBOARDING_SIGNAL_BATCH_FACTS_MISSING";
        public const string InvalidInput = "ONBOARDING_SIGNAL_INVALID_INPUT";

        // Validate.
        public const string BodyTooLarge = "ONBOARDING_SIGNAL_BODY_TOO_LARGE";
        public const string NotJson = "ONBOARDING_SIGNAL_NOT_JSON";
        public const string NotObject = "ONBOARDING_SIGNAL_NOT_OBJECT";
        public const string DuplicateField = "ONBOARDING_SIGNAL_DUPLICATE_FIELD";
        public const string UnknownField = "ONBOARDING_SIGNAL_UNKNOWN_FIELD";
        public const string MissingField = "ONBOARDING_SIGNAL_MISSING_FIELD";
        public const string WrongType = "ONBOARDING_SIGNAL_WRONG_TYPE";
        public const string StringTooLong = "ONBOARDING_SIGNAL_STRING_TOO_LONG";
        public const string BadCorrelationId = "ONBOARDING_SIGNAL_BAD_CORRELATION_ID";
        public const string BadJobId = "ONBOARDING_SIGNAL_BAD_JOB_ID";
        public const string BadAttempt = "ONBOARDING_SIGNAL_BAD_ATTEMPT";
        public const string BadCreatedAt = "ONBOARDING_SIGNAL_BAD_CREATED_AT";
        public const string PayloadUnknownField = "ONBOARDING_SIGNAL_PAYLOAD_UNKNOWN_FIELD";
        public const string PayloadMissingField = "ONBOARDING_SIGNAL_PAYLOAD_MISSING_FIELD";
        public const string PayloadWrongType = "ONBOARDING_SIGNAL_PAYLOAD_WRONG_TYPE";
        public const string BadContractVersion = "ONBOARDING_SIGNAL_BAD_CONTRACT_VERSION";
        public const string BadSignalType = "ONBOARDING_SIGNAL_BAD_SIGNAL_TYPE";
        public const string BadBatchId = "ONBOARDING_SIGNAL_BAD_BATCH_ID";
        public const string BadCustomerId = "ONBOARDING_SIGNAL_BAD_CUSTOMER_ID";
        public const string BadCutoverDate = "ONBOARDING_SIGNAL_BAD_CUTOVER_DATE";
        public const string BadTriggerPolicyHash = "ONBOARDING_SIGNAL_BAD_TRIGGER_POLICY_HASH";
        public const string BadReleaseId = "ONBOARDING_SIGNAL_BAD_RELEASE_ID";
        public const string JobTypeMismatch = "ONBOARDING_SIGNAL_JOB_TYPE_MISMATCH";
        public const string SubjectMismatch = "ONBOARDING_SIGNAL_SUBJECT_MISMATCH";
        public const string KeyMismatch = "ONBOARDING_SIGNAL_KEY_MISMATCH";
        public const string JobIdMismatch = "ONBOARDING_SIGNAL_JOB_ID_MISMATCH";
    }

    // ---- names, key, ids -------------------------------------------------------------------------------------------------

    /// <summary>The payload's <c>signalType</c> value.</summary>
    public static string SignalTypeName(ImportBatchSignalType type) => type switch
    {
        ImportBatchSignalType.Loaded => "Loaded",
        ImportBatchSignalType.Released => "Released",
        ImportBatchSignalType.RolledBack => "RolledBack",
        _ => throw new ArgumentOutOfRangeException(nameof(type), "Not a batch signal type."),
    };

    /// <summary>The envelope's <c>jobType</c>: the ADR-004 job type of the signal (<c>ImportBatchLoaded</c>, <c>ImportBatchReleased</c>, <c>ImportBatchRolledBack</c>).</summary>
    public static string JobTypeFor(ImportBatchSignalType type) => "ImportBatch" + SignalTypeName(type);

    /// <summary>The key's last segment: the signal name, lowercase.</summary>
    public static string KeySuffix(ImportBatchSignalType type) => SignalTypeName(type).ToLowerInvariant();

    /// <summary>The idempotency key of a signal: <c>onb-sig:{batchId:N}:{loaded|released|rolledback}</c>, at most 64 characters.</summary>
    public static string KeyFor(Guid batchId, ImportBatchSignalType type)
    {
        if (batchId == Guid.Empty)
        {
            throw new ArgumentException("A signal names a batch.", nameof(batchId));
        }

        return string.Concat(KeyPrefix, batchId.ToString("N", CultureInfo.InvariantCulture), ":", KeySuffix(type));
    }

    /// <summary>The deterministic job id of the signal with this key: the same key is the same id (a name-based GUID, version 5 layout).</summary>
    public static Guid JobIdFor(string idempotencyKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(idempotencyKey);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes("onboarding-signal-job|" + idempotencyKey));
        var bytes = hash.AsSpan(0, 16).ToArray();
        bytes[7] = (byte)((bytes[7] & 0x0F) | 0x50);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes);
    }

    /// <summary>
    /// The status the sender writes before it sends the signal (ADR-017: send only after the status is written). Loaded is sent by the
    /// job's verify, so the batch is Verified; Released and RolledBack are their own statuses. <see cref="AcceptedBatchStatuses"/> is the
    /// full set a send is allowed in.
    /// </summary>
    public static ImportBatchStatus RequiredBatchStatus(ImportBatchSignalType type) => type switch
    {
        ImportBatchSignalType.Loaded => ImportBatchStatus.Verified,
        ImportBatchSignalType.Released => ImportBatchStatus.Released,
        ImportBatchSignalType.RolledBack => ImportBatchStatus.RolledBack,
        _ => throw new ArgumentOutOfRangeException(nameof(type), "Not a batch signal type."),
    };

    /// <summary>
    /// The statuses a signal may be sent in: <see cref="RequiredBatchStatus"/>, and for Loaded also Baselining (owner, 2026-12-13): the
    /// baseline pass follows Verified, so a Loaded send that failed can still be retried after baselining has started. Released and
    /// RolledBack match their own status exactly.
    /// </summary>
    public static IReadOnlyList<ImportBatchStatus> AcceptedBatchStatuses(ImportBatchSignalType type) => type switch
    {
        ImportBatchSignalType.Loaded => [ImportBatchStatus.Verified, ImportBatchStatus.Baselining],
        ImportBatchSignalType.Released => [ImportBatchStatus.Released],
        ImportBatchSignalType.RolledBack => [ImportBatchStatus.RolledBack],
        _ => throw new ArgumentOutOfRangeException(nameof(type), "Not a batch signal type."),
    };

    /// <summary>True when the batch is in one of <paramref name="type"/>'s <see cref="AcceptedBatchStatuses"/>; false for no status. Released
    /// and RolledBack count only with the person who made the move (<see cref="ImportBatchStatuses.EndOf"/>).</summary>
    public static bool AcceptsBatch(ImportBatchSignalType type, ImportBatchSignalFacts facts) => type switch
    {
        ImportBatchSignalType.Released => facts.End == ImportBatchEnd.Released,
        ImportBatchSignalType.RolledBack => facts.End == ImportBatchEnd.RolledBack,
        _ => facts.Status is { } status && AcceptedBatchStatuses(type).Contains(status),
    };

    // ---- building --------------------------------------------------------------------------------------------------------

    /// <summary>
    /// What both senders do before they send: read the batch, then <see cref="TryPrepare"/>. Exactly one of the two results is set: the
    /// refusal code, or the envelope that is ready to send. A read fault propagates and nothing is sent.
    /// </summary>
    /// <param name="store">The batch store of the calling host.</param>
    /// <param name="batchId">The batch.</param>
    /// <param name="type">The signal.</param>
    /// <param name="correlationId">See <see cref="TryPrepare"/>.</param>
    /// <param name="releaseId">See <see cref="TryPrepare"/>.</param>
    /// <param name="time">The clock; the creation time is read after the batch.</param>
    /// <param name="ct">Cancellation.</param>
    public static async Task<(string? Refusal, ImportBatchSignalEnvelope? Envelope)> PrepareAsync(
        ImportBatchStore store,
        Guid batchId,
        ImportBatchSignalType type,
        string? correlationId,
        string? releaseId,
        TimeProvider time,
        CancellationToken ct)
    {
        var facts = await ImportBatchSignalFacts.ReadAsync(store, batchId, ct).ConfigureAwait(false);
        var refusal = TryPrepare(facts, type, correlationId, releaseId, time.GetUtcNow(), out var envelope);
        return (refusal, envelope);
    }

    /// <summary>
    /// What both senders do after they read the batch: refuse unless it is in a status the signal accepts
    /// (<see cref="AcceptsBatch"/>), then build the
    /// envelope. Nothing is built and nothing is sent when it refuses (<see cref="Codes.StatusNotWritten"/>, <see cref="Codes.BatchNotFound"/>,
    /// <see cref="Codes.BatchFactsMissing"/>, <see cref="Codes.InvalidInput"/>).
    /// </summary>
    /// <param name="facts">The batch as <see cref="ImportBatchSignalFacts.ReadAsync"/> read it; null when it does not exist.</param>
    /// <param name="type">The signal.</param>
    /// <param name="correlationId">The caller's correlation id; one outside <see cref="CorrelationIdPattern"/> (or none) is replaced by the batch id.</param>
    /// <param name="releaseId">Optional: the rules release id (Released and Loaded).</param>
    /// <param name="now">The creation time.</param>
    /// <param name="envelope">The envelope when the result is null.</param>
    /// <returns>The refusal code, or null when <paramref name="envelope"/> is ready to send.</returns>
    public static string? TryPrepare(
        ImportBatchSignalFacts? facts,
        ImportBatchSignalType type,
        string? correlationId,
        string? releaseId,
        DateTimeOffset now,
        out ImportBatchSignalEnvelope? envelope)
    {
        envelope = null;
        if (!Enum.IsDefined(type))
        {
            return Codes.InvalidInput;
        }

        if (facts is null)
        {
            return Codes.BatchNotFound;
        }

        // ADR-017: the signal follows the status. A batch not (yet) in a status the signal accepts is never signalled.
        if (!AcceptsBatch(type, facts))
        {
            return Codes.StatusNotWritten;
        }

        if (facts.BatchId == Guid.Empty
            || facts.CutoverDate is not { } cutover
            || facts.CustomerId is not { } customerId || !CustomerIdPattern().IsMatch(customerId)
            || facts.TriggerPolicyHash is not { } hash || !HashPattern().IsMatch(hash))
        {
            return Codes.BatchFactsMissing;
        }

        if (releaseId is not null && !ReleaseIdPattern().IsMatch(releaseId))
        {
            return Codes.InvalidInput;
        }

        var correlation = correlationId is not null && CorrelationIdPattern().IsMatch(correlationId)
            ? correlationId
            : facts.BatchId.ToString("D", CultureInfo.InvariantCulture);

        var key = KeyFor(facts.BatchId, type);
        envelope = new ImportBatchSignalEnvelope(
            JobIdFor(key),
            JobTypeFor(type),
            facts.BatchId.ToString("D", CultureInfo.InvariantCulture),
            correlation,
            key,
            Attempt: 1,
            MaxAttempts,
            new ImportBatchSignalPayload(ContractVersion, facts.BatchId, customerId, cutover, type, hash, releaseId),
            now);
        return null;
    }

    /// <summary>The envelope as compact JSON. Throws when what it would write does not pass <see cref="Validate(ReadOnlySpan{byte})"/>: a sender never sends a message its consumer would refuse.</summary>
    public static string Serialize(ImportBatchSignalEnvelope envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);

        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("jobId", envelope.JobId.ToString("D", CultureInfo.InvariantCulture));
            writer.WriteString("jobType", envelope.JobType);
            writer.WriteString("subjectId", envelope.SubjectId);
            writer.WriteString("correlationId", envelope.CorrelationId);
            writer.WriteString("idempotencyKey", envelope.IdempotencyKey);
            writer.WriteNumber("attempt", envelope.Attempt);
            writer.WriteNumber("maxAttempts", envelope.MaxAttempts);
            writer.WritePropertyName("payload");
            WritePayload(writer, envelope.Payload);
            writer.WriteString("createdAt", envelope.CreatedAt.ToString("O", CultureInfo.InvariantCulture));
            writer.WriteEndObject();
        }

        var body = stream.ToArray();
        var check = Validate(body);
        if (!check.IsValid)
        {
            throw new ArgumentException($"The signal envelope is not valid ({check.Code}).", nameof(envelope));
        }

        return Encoding.UTF8.GetString(body);
    }

    /// <summary>The payload as compact JSON (the <c>payload</c> object alone), for a sender that hands it to <c>JobContract.Payload</c>.</summary>
    public static string SerializePayload(ImportBatchSignalPayload payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            WritePayload(writer, payload);
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static void WritePayload(Utf8JsonWriter writer, ImportBatchSignalPayload payload)
    {
        writer.WriteStartObject();
        writer.WriteNumber("contractVersion", payload.ContractVersion);
        writer.WriteString("batchId", payload.BatchId.ToString("D", CultureInfo.InvariantCulture));
        writer.WriteString("customerId", payload.CustomerId);
        writer.WriteString("cutoverDate", payload.CutoverDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        writer.WriteString("signalType", SignalTypeName(payload.SignalType));
        writer.WriteString("triggerPolicyHash", payload.TriggerPolicyHash);
        if (payload.ReleaseId is not null)
        {
            writer.WriteString("releaseId", payload.ReleaseId);
        }

        writer.WriteEndObject();
    }

    // ---- validating ------------------------------------------------------------------------------------------------------

    /// <summary>Validates an envelope body given as text. See <see cref="Validate(ReadOnlySpan{byte})"/>.</summary>
    public static ImportBatchSignalValidation Validate(string body) =>
        body is null ? ImportBatchSignalValidation.Invalid(Codes.NotJson) : Validate(Encoding.UTF8.GetBytes(body));

    /// <summary>
    /// Validates an envelope body and returns the FIRST failure's code. Refuses: a body over <see cref="MaxBodyBytes"/>; anything that is
    /// not one JSON object; a field outside the allowlist (envelope or payload); a duplicated or missing field; a wrong JSON type;
    /// a string over <see cref="MaxStringLength"/>; a correlation id outside <see cref="CorrelationIdPattern"/>; and a value whose shape is
    /// not the field's (guid, customer id, date, 64-hex hash, closed set), or whose job type, subject, key or job id do not follow from
    /// the payload. It reads the message once and never returns a value from it.
    /// </summary>
    public static ImportBatchSignalValidation Validate(ReadOnlySpan<byte> body)
    {
        if (body.Length > MaxBodyBytes)
        {
            return ImportBatchSignalValidation.Invalid(Codes.BodyTooLarge);
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(body.ToArray(), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Disallow, AllowTrailingCommas = false, MaxDepth = 8 });
        }
        catch (JsonException)
        {
            return ImportBatchSignalValidation.Invalid(Codes.NotJson);
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return ImportBatchSignalValidation.Invalid(Codes.NotObject);
            }

            var envelope = ReadObject(root, EnvelopeFields, OptionalEnvelopeField, Codes.DuplicateField, Codes.UnknownField, out var envelopeFault);
            if (envelopeFault is not null)
            {
                return ImportBatchSignalValidation.Invalid(envelopeFault);
            }

            foreach (var name in EnvelopeFields)
            {
                if (!envelope!.ContainsKey(name))
                {
                    return ImportBatchSignalValidation.Invalid(Codes.MissingField);
                }
            }

            // Types.
            foreach (var name in new[] { "jobId", "jobType", "subjectId", "correlationId", "idempotencyKey", "createdAt" })
            {
                if (envelope![name].ValueKind != JsonValueKind.String)
                {
                    return ImportBatchSignalValidation.Invalid(Codes.WrongType);
                }
            }

            if (envelope!["attempt"].ValueKind != JsonValueKind.Number || envelope["maxAttempts"].ValueKind != JsonValueKind.Number
                || envelope["payload"].ValueKind != JsonValueKind.Object
                || (envelope.TryGetValue(OptionalEnvelopeField, out var atMax) && atMax.ValueKind is not (JsonValueKind.True or JsonValueKind.False)))
            {
                return ImportBatchSignalValidation.Invalid(Codes.WrongType);
            }

            // Lengths: every string except the correlation id (its own rule below).
            foreach (var name in new[] { "jobId", "jobType", "subjectId", "idempotencyKey", "createdAt" })
            {
                if (envelope[name].GetString()!.Length > MaxStringLength)
                {
                    return ImportBatchSignalValidation.Invalid(Codes.StringTooLong);
                }
            }

            var correlationId = envelope["correlationId"].GetString()!;
            if (!CorrelationIdPattern().IsMatch(correlationId))
            {
                return ImportBatchSignalValidation.Invalid(Codes.BadCorrelationId);
            }

            // Payload: the allowlist, the shapes.
            var payload = ReadObject(envelope["payload"], PayloadFields, optional: null, Codes.DuplicateField, Codes.PayloadUnknownField, out var payloadFault);
            if (payloadFault is not null)
            {
                return ImportBatchSignalValidation.Invalid(payloadFault);
            }

            foreach (var (name, rule) in PayloadRules)
            {
                if (rule.Required && !payload!.ContainsKey(name))
                {
                    return ImportBatchSignalValidation.Invalid(Codes.PayloadMissingField);
                }
            }

            foreach (var (name, value) in payload!)
            {
                var expected = name == "contractVersion" ? JsonValueKind.Number : JsonValueKind.String;
                if (value.ValueKind != expected)
                {
                    return ImportBatchSignalValidation.Invalid(Codes.PayloadWrongType);
                }

                if (expected == JsonValueKind.String && value.GetString()!.Length > MaxStringLength)
                {
                    return ImportBatchSignalValidation.Invalid(Codes.StringTooLong);
                }
            }

            if (!payload["contractVersion"].TryGetInt32(out var version) || version != ContractVersion)
            {
                return ImportBatchSignalValidation.Invalid(Codes.BadContractVersion);
            }

            if (!TryParseSignalType(payload["signalType"].GetString(), out var type))
            {
                return ImportBatchSignalValidation.Invalid(Codes.BadSignalType);
            }

            if (!TryParseGuid(payload["batchId"].GetString(), out var batchId) || batchId == Guid.Empty)
            {
                return ImportBatchSignalValidation.Invalid(Codes.BadBatchId);
            }

            if (!CustomerIdPattern().IsMatch(payload["customerId"].GetString()!))
            {
                return ImportBatchSignalValidation.Invalid(Codes.BadCustomerId);
            }

            if (!DateOnly.TryParseExact(payload["cutoverDate"].GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            {
                return ImportBatchSignalValidation.Invalid(Codes.BadCutoverDate);
            }

            if (!HashPattern().IsMatch(payload["triggerPolicyHash"].GetString()!))
            {
                return ImportBatchSignalValidation.Invalid(Codes.BadTriggerPolicyHash);
            }

            if (payload.TryGetValue("releaseId", out var release) && !ReleaseIdPattern().IsMatch(release.GetString()!))
            {
                return ImportBatchSignalValidation.Invalid(Codes.BadReleaseId);
            }

            // The envelope follows from the payload.
            if (!string.Equals(envelope["jobType"].GetString(), JobTypeFor(type), StringComparison.Ordinal))
            {
                return ImportBatchSignalValidation.Invalid(Codes.JobTypeMismatch);
            }

            if (!string.Equals(envelope["subjectId"].GetString(), batchId.ToString("D", CultureInfo.InvariantCulture), StringComparison.Ordinal))
            {
                return ImportBatchSignalValidation.Invalid(Codes.SubjectMismatch);
            }

            var key = KeyFor(batchId, type);
            if (!string.Equals(envelope["idempotencyKey"].GetString(), key, StringComparison.Ordinal))
            {
                return ImportBatchSignalValidation.Invalid(Codes.KeyMismatch);
            }

            if (!TryParseGuid(envelope["jobId"].GetString(), out var jobId))
            {
                return ImportBatchSignalValidation.Invalid(Codes.BadJobId);
            }

            if (jobId != JobIdFor(key))
            {
                return ImportBatchSignalValidation.Invalid(Codes.JobIdMismatch);
            }

            if (!envelope["attempt"].TryGetInt32(out var attempt) || !envelope["maxAttempts"].TryGetInt32(out var maxAttempts)
                || attempt < 1 || maxAttempts < 1 || attempt > maxAttempts)
            {
                return ImportBatchSignalValidation.Invalid(Codes.BadAttempt);
            }

            if (!DateTimeOffset.TryParse(envelope["createdAt"].GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out _))
            {
                return ImportBatchSignalValidation.Invalid(Codes.BadCreatedAt);
            }

            return ImportBatchSignalValidation.Valid;
        }
    }

    /// <summary>The object's properties by name, or a fault code: a duplicate name, or a name outside <paramref name="allowed"/> and <paramref name="optional"/>.</summary>
    private static Dictionary<string, JsonElement>? ReadObject(
        JsonElement element, IReadOnlyList<string> allowed, string? optional, string duplicateCode, string unknownCode, out string? fault)
    {
        var properties = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            if (properties.ContainsKey(property.Name))
            {
                fault = duplicateCode;
                return null;
            }

            if (!allowed.Contains(property.Name, StringComparer.Ordinal) && !string.Equals(property.Name, optional, StringComparison.Ordinal))
            {
                fault = unknownCode;
                return null;
            }

            properties[property.Name] = property.Value;
        }

        fault = null;
        return properties;
    }

    private static bool TryParseGuid(string? text, out Guid value) =>
        Guid.TryParseExact(text, "D", out value) && string.Equals(text, value.ToString("D", CultureInfo.InvariantCulture), StringComparison.Ordinal);

    private static bool TryParseSignalType(string? text, out ImportBatchSignalType type)
    {
        foreach (var candidate in Enum.GetValues<ImportBatchSignalType>())
        {
            if (string.Equals(text, SignalTypeName(candidate), StringComparison.Ordinal))
            {
                type = candidate;
                return true;
            }
        }

        type = default;
        return false;
    }
}
