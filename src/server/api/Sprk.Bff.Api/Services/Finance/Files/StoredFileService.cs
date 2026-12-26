using System.Data;
using System.Globalization;
using System.Security.Claims;
using Azure;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Onboarding;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Finance.Procedures;

namespace Sprk.Bff.Api.Services.Finance.Files;

/// <summary>
/// The Finance file store (ebilling-r1 task 090; procedure-and-file-model sections 4.1-4.3, 9.1 steps 2 and 4-6; EB-D-148): the ONE
/// owner of <c>sprk_storedfile</c> rows and their blobs. Bytes are staged to Azure Blob under a deterministic id, the row is created
/// Not yet servable, and it is flipped to Servable only after the blob is proven present with the row's SHA-256. The download
/// (<c>StoredFileAccessFilter</c>, then <see cref="JudgeServableAsync"/>) and the job read (<see cref="OpenForProcessingAsync"/>) serve
/// only a Servable row whose path is its own and whose scan verdict is clean.
/// </summary>
/// <remarks>
/// <para><b>Component justification (root CLAUDE.md §11).</b> Existing: <c>SessionFileBlobStore</c> stores AI chat bytes keyed by
/// session under AI retention; <c>sprk_document</c> is SPE document management (ruled out, O-2, O-8). Extension: the blob gateway is
/// shared (moved to <c>Infrastructure/Storage</c>), and FinanceOptions, FinanceModule and the scheduler are extended; a new service is
/// needed because nothing writes business files keyed by a Dataverse parent with a servable status. Cost of doing nothing: invoice
/// PDFs, Procedure sources and export files have nowhere to live once the SPE path retires (092, 150).</para>
/// <para><b>Placement (ADR-052 B2, B3).</b> In the BFF: request-scoped authorization over the caller's token and short app-only
/// writes; no new process. Scoped: per request, like the typed-HttpClient <see cref="CallerRecordAccessProbe"/> (transient) and the
/// request <see cref="IServiceProvider"/> it takes; <see cref="IGenericEntityService"/> is a singleton (GraphModule).</para>
/// <para><b>ADR-013.</b> No Services.Ai type is referenced: step 0 comes through <see cref="FinanceAuthorizationFilter.EvaluateStepZeroAsync"/>.</para>
/// <para><b>Authorization.</b> The download's caller checks (step 0, the caller's own Read on the parent and the source document) are
/// made in the route's endpoint filter (ADR-008), which then asks <see cref="JudgeServableAsync"/>. The caller upload makes its own:
/// step 0 and Write on the parent, before any write.</para>
/// <para><b>Logs carry ids only</b>: file, parent and submission ids, blob names (tenant/table/ids) and codes; never file names.</para>
/// </remarks>
public sealed class StoredFileService
{
    private readonly IGenericEntityService _entities;
    private readonly StoredFileBlobs _blobs;
    private readonly CallerRecordAccessProbe _probe;
    private readonly IRecordOwnershipResolver _owners;
    private readonly IServiceProvider _services;
    private readonly LandingColumnProbe _columns;
    private readonly ILogger<StoredFileService> _logger;

    public StoredFileService(
        IGenericEntityService entities,
        StoredFileBlobs blobs,
        CallerRecordAccessProbe probe,
        IRecordOwnershipResolver owners,
        IServiceProvider services,
        LandingColumnProbe columns,
        ILogger<StoredFileService> logger)
    {
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _blobs = blobs ?? throw new ArgumentNullException(nameof(blobs));
        _probe = probe ?? throw new ArgumentNullException(nameof(probe));
        _owners = owners ?? throw new ArgumentNullException(nameof(owners));
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _columns = columns ?? throw new ArgumentNullException(nameof(columns));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    // =============================================================================================================================
    // Write path: stage → row → flip
    // =============================================================================================================================

    /// <summary>
    /// Stages the bytes of <paramref name="spec"/> (9.1 step 2): a refused spec, a length outside 0..int.MaxValue and different bytes
    /// under an existing id are refusals with nothing written; the same bytes under an existing id are reused (a retry): write-once per
    /// content, the same verified bytes are rewritten on reuse (DEF-044, owner 2026-11-05), see <see cref="StoredFileBlobs.StageAsync"/>.
    /// </summary>
    /// <exception cref="RequestFailedException">A storage fault.</exception>
    public Task<StageResult> StageAsync(StoredFileRowSpec spec, Stream content, CancellationToken ct) => StageAsync(spec, content, manifest: null, ct);

    /// <summary>
    /// <see cref="StageAsync(StoredFileRowSpec, Stream, CancellationToken)"/>, recording the spec's source facts in the blob's metadata
    /// (task 094: the job that writes the row reads them back, <see cref="ReadStagedSourceAsync"/>) and, for a from-email Invoice part,
    /// <paramref name="manifest"/>: the Supporting parts staged with it and the file extension.
    /// </summary>
    internal Task<StageResult> StageAsync(StoredFileRowSpec spec, Stream content, StagedSourceManifest? manifest, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(content);
        if (spec.Invalid() is { } reason)
        {
            _logger.LogWarning("Stored file {FileId} refused before staging: {Reason} ({Code})", spec.FileId, reason, StoredFileRefusal.InvalidRequest);
            return Task.FromResult(StageResult.Refused(StoredFileRefusal.InvalidRequest));
        }

        return _blobs.StageAsync(spec.Purpose, spec.Parent, spec.FileId, content, spec.ContentType, spec.SubmissionId, ct, SourceMetadataOf(spec, manifest));
    }

    /// <summary>The source facts of <paramref name="spec"/> (and the manifest) as blob metadata; ASCII only (an identity that is not is left out).</summary>
    internal static IReadOnlyDictionary<string, string> SourceMetadataOf(StoredFileRowSpec spec, StagedSourceManifest? manifest)
    {
        var metadata = new Dictionary<string, string>(StringComparer.Ordinal);
        if (spec.SourceDocumentId is { } document)
            metadata[StoredFileBlobs.MetadataSourceDocument] = document.ToString("D");
        if (spec.SourceCommunicationId is { } communication)
            metadata[StoredFileBlobs.MetadataSourceCommunication] = communication.ToString("D");
        if (spec.SourceVersion is { } version)
            metadata[StoredFileBlobs.MetadataSourceVersion] = StoredFileSourceVersion.ToCanonical(version);
        if (spec.SourceAttachmentIdentity is { } identity && IsMetadataToken(identity))
            metadata[StoredFileBlobs.MetadataSourceAttachment] = identity;
        if (manifest is not null)
        {
            if (manifest.SupportingOrdinals.Count > 0)
                metadata[StoredFileBlobs.MetadataEmlParts] = string.Join(",", manifest.SupportingOrdinals.Select(o => o.ToString(CultureInfo.InvariantCulture)));
            if (manifest.Extension is { } extension && IsExtension(extension))
                metadata[StoredFileBlobs.MetadataExtension] = extension;
        }

        return metadata;
    }

    /// <summary>A file extension the metadata may carry: a dot and 1 to 10 ASCII letters or digits.</summary>
    internal static bool IsExtension(string value) =>
        value.Length is >= 2 and <= 11 && value[0] == '.' && value.Skip(1).All(char.IsAsciiLetterOrDigit);

    private static bool IsMetadataToken(string value) =>
        value.Length is > 0 and <= 200 && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');

    /// <summary>
    /// ebilling-r1 task 094 (review round 5): whether a stage can be made now: the store is configured and its name segment is confirmed as
    /// this environment's OrganizationId (the two checks a stage answers <see cref="StoredFileRefusal.NotConfigured"/> on). Read-only (the
    /// environment read is cached for the process), so a caller can refuse before its first write. A fault of the environment read throws.
    /// </summary>
    internal async Task<bool> CanStageAsync(CancellationToken ct) =>
        _blobs.IsConfigured && await _blobs.EnvironmentConfirmedAsync(ct).ConfigureAwait(false);

    /// <summary>
    /// ebilling-r1 task 094 (from-email): the blob staged under <paramref name="fileId"/> and the source facts its stage recorded
    /// (<see cref="StageAsync(StoredFileRowSpec, Stream, StagedSourceManifest?, CancellationToken)"/>), read back by its name (built from
    /// the typed purpose, parent and id). <c>null</c> when no usable blob is there (as <see cref="GetStagedAsync"/>). A fault throws.
    /// </summary>
    /// <exception cref="InvalidOperationException">The store is not configured.</exception>
    internal async Task<StagedSource?> ReadStagedSourceAsync(StoredFilePurpose purpose, StoredFileParent parent, Guid fileId, CancellationToken ct)
    {
        if (!Enum.IsDefined(purpose) || StoredFileSchema.ParentKindOf(purpose) != parent.Kind || parent.Id == Guid.Empty || fileId == Guid.Empty)
        {
            return null;
        }

        if (!_blobs.IsConfigured)
        {
            throw new InvalidOperationException("The Finance file store is not configured; a staged file cannot be read.");
        }

        var container = StoredFileSchema.ContainerOf(purpose);
        var name = StoredFileBlobName.Build(_blobs.TenantId, parent, fileId);
        var properties = await _blobs.GetPropertiesAsync(container, name, ct).ConfigureAwait(false);
        if (properties is null || StagedSha256Of(properties) is not { } sha || !StoredFileSize.TryToColumnValue(properties.ContentLength, out _))
        {
            return null;
        }

        var metadata = properties.Metadata;
        // Review round 5: a source key that is present but cannot be read marks the blob unreadable (fail closed), never an upload. A
        // present key with a blank value is one of them (the stage never writes a blank value; an absent key is the upload's shape).
        var unreadable = false;
        string? Value(string key)
        {
            if (!metadata.TryGetValue(key, out var value))
                return null;
            if (!string.IsNullOrWhiteSpace(value))
                return value;
            unreadable = true;
            return null;
        }

        Guid? IdOf(string key)
        {
            if (Value(key) is not { } raw)
                return null;
            if (Guid.TryParse(raw, out var id) && id != Guid.Empty)
                return id;
            unreadable = true;
            return null;
        }

        var ordinals = new List<int>();
        foreach (var token in (Value(StoredFileBlobs.MetadataEmlParts) ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!int.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out var ordinal))
            {
                unreadable = true;
                ordinals.Clear();
                break;
            }

            ordinals.Add(ordinal);
        }

        var document = IdOf(StoredFileBlobs.MetadataSourceDocument);
        var communication = IdOf(StoredFileBlobs.MetadataSourceCommunication);
        long? version = null;
        if (Value(StoredFileBlobs.MetadataSourceVersion) is { } rawVersion)
        {
            if (long.TryParse(rawVersion, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed))
                version = parsed;
            else
                unreadable = true;
        }

        string? extension = null;
        if (Value(StoredFileBlobs.MetadataExtension) is { } rawExtension)
        {
            if (IsExtension(rawExtension))
                extension = rawExtension;
            else
                unreadable = true;
        }

        var attachment = Value(StoredFileBlobs.MetadataSourceAttachment);
        if (unreadable)
        {
            _logger.LogWarning("Stored file {FileId}: a source fact its stage recorded is not readable", fileId);
        }

        return new StagedSource(
            new StagedBlob(container, name, sha, properties.ContentLength, Reused: true),
            document,
            communication,
            version,
            attachment,
            ordinals,
            extension,
            string.IsNullOrWhiteSpace(properties.ContentType) ? null : properties.ContentType,
            unreadable);
    }

    /// <summary>
    /// The create of a Stored File row for the caller's own transaction (9.1 step 4; uac-r2 F2-1): status Not yet servable and every
    /// authorization column — purpose, Firm-visible, the parent lookup, the source ids, both SHA-256 values, size, content type and
    /// path — with the owner written through <paramref name="owner"/> and the creator person stamped. Nothing is sent.
    /// </summary>
    /// <param name="spec">The row's facts; must be valid.</param>
    /// <param name="blob">The stage's answer for this spec (its path must be the spec's own).</param>
    /// <param name="owner">The resolved owner (never a refusal).</param>
    /// <param name="creatorPersonId">The person who asked (<c>sprk_createdbyperson</c>); <c>null</c> when a job acts for nobody.</param>
    /// <exception cref="ArgumentException">An invalid spec, a blob that is not the spec's, a size that does not fit, or a refused owner.</exception>
    public CreateRequest BuildRow(StoredFileRowSpec spec, StagedBlob blob, RecordOwnerResolution owner, Guid? creatorPersonId)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(blob);
        ArgumentNullException.ThrowIfNull(owner);
        if (spec.Invalid() is { } reason)
        {
            throw new ArgumentException($"Invalid Stored File spec: {reason}.", nameof(spec));
        }

        if (owner.IsRefused)
        {
            throw new ArgumentException($"A refused owner ({owner.RefusalCode}) cannot own a Stored File.", nameof(owner));
        }

        if (!string.Equals(blob.Container, StoredFileSchema.ContainerOf(spec.Purpose), StringComparison.Ordinal)
            || !string.Equals(blob.BlobPath, StoredFileBlobName.Build(_blobs.TenantId, spec.Parent, spec.FileId), StringComparison.Ordinal)
            || !StoredFileRowSpec.IsSha256Hex(blob.Sha256))
        {
            throw new ArgumentException("The staged blob is not this spec's.", nameof(blob));
        }

        // 088 retype: the size is written through the CHECKED conversion; the stage already refused a length that does not fit.
        if (!StoredFileSize.TryToColumnValue(blob.SizeBytes, out var sizeBytes))
        {
            throw new ArgumentOutOfRangeException(nameof(blob), blob.SizeBytes, $"A stored file is at most {StoredFileSize.MaxBytes} bytes.");
        }

        var row = new Entity(StoredFileSchema.Entity, spec.FileId)
        {
            [StoredFileSchema.Name] = StoredFileSchema.StoredName(spec.Name),
            [StoredFileSchema.Purpose] = new OptionSetValue((int)spec.Purpose),
            [StoredFileSchema.FirmVisible] = spec.FirmVisible,
            [StoredFileSchema.Status] = new OptionSetValue((int)StoredFileStatus.NotYetServable),
            [spec.Parent.Table] = new EntityReference(spec.Parent.Table, spec.Parent.Id),
            [StoredFileSchema.Sha256] = blob.Sha256,
            [StoredFileSchema.ContentType] = spec.ContentType,
            [StoredFileSchema.SizeBytes] = sizeBytes,
            [StoredFileSchema.BlobPath] = blob.BlobPath,
        };

        if (spec.SourceDocumentId is { } document)
            row[StoredFileSchema.SourceDocument] = new EntityReference(StoredFileSchema.DocumentTable, document);
        if (spec.SourceCommunicationId is { } communication)
            row[StoredFileSchema.SourceCommunication] = new EntityReference(StoredFileSchema.CommunicationTable, communication);
        if (spec.SourceAttachmentIdentity is { } identity)
            row[StoredFileSchema.SourceAttachmentIdentity] = identity;
        if (spec.SourceVersion is { } version)
            row[StoredFileSchema.SourceVersion] = StoredFileSourceVersion.ToCanonical(version);
        if (spec.SourceSha256 is { } sourceSha)
            row[StoredFileSchema.SourceSha256] = sourceSha;

        owner.ApplyTo(row);
        if (creatorPersonId is { } person && person != Guid.Empty)
        {
            // sprk_storedfile is in RecordCreatorPerson.StampedChildTables (task 086), so ApplyTo stamps the resolution's
            // CreatedByPerson when the owner was resolved with a RequestedBy. A transaction writer that resolves its owner once for
            // every row and names the person here instead (the submission persister) still records them: the same column, the
            // same person, written last.
            RecordCreatorPerson.Stamp(row, person);
        }

        return new CreateRequest { Target = row };
    }

    /// <summary>
    /// UAC 194b R4b-2 (uac-r2 Q2): the ownership question of the row <see cref="BuildRow"/> writes for <paramref name="spec"/> — its table
    /// (<c>sprk_storedfile</c>, a hard-deny table) and the lookups it holds, through the one builder — with the acting user's ids for a
    /// row whose parent files nothing, and the person who asked. Kept apart from the create so the table name is loaded only here
    /// (the task 094 writer guard reads a method that loads it and creates a row as a Stored File writer).
    /// </summary>
    private static RecordOwnershipContext OwnerQuestionOf(StoredFileRowSpec spec, RecordRequester? requester, Guid? creatorPersonId) =>
        RecordOwnershipContext.ForRow(
            StoredFileSchema.Entity, RowLookupsOf(spec),
            callerObjectId: requester?.ObjectId, callerSystemUserId: creatorPersonId) with
        { RequestedBy = requester };

    /// <summary>
    /// The lookups <see cref="BuildRow"/> writes on a row for <paramref name="spec"/> (column → record): the parent lookup and, when set,
    /// the source document and source communication. The ownership question of the row is asked over exactly these.
    /// </summary>
    private static KeyValuePair<string, RecordOwnershipParent?>[] RowLookupsOf(StoredFileRowSpec spec)
    {
        var lookups = new List<KeyValuePair<string, RecordOwnershipParent?>>
        {
            KeyValuePair.Create(spec.Parent.Table, (RecordOwnershipParent?)new RecordOwnershipParent(spec.Parent.Table, spec.Parent.Id)),
        };
        if (spec.SourceDocumentId is { } document)
            lookups.Add(KeyValuePair.Create(StoredFileSchema.SourceDocument, (RecordOwnershipParent?)new RecordOwnershipParent(StoredFileSchema.DocumentTable, document)));
        if (spec.SourceCommunicationId is { } communication)
            lookups.Add(KeyValuePair.Create(StoredFileSchema.SourceCommunication, (RecordOwnershipParent?)new RecordOwnershipParent(StoredFileSchema.CommunicationTable, communication)));
        return lookups.ToArray();
    }

    /// <summary>
    /// Flips a Not yet servable row to Servable (9.1 step 5): the row's path must be its own, the blob must exist and its SHA-256,
    /// recomputed by streaming, must equal <c>sprk_sha256</c>; then ONE update of <c>sprk_filestatus</c> with
    /// <c>IfRowVersionMatches</c>. Missing blob, mismatch or a row that is not flippable → <see cref="StoredFileFlipOutcome.Definitive"/>
    /// with no write; a row changed since the read → <see cref="StoredFileFlipOutcome.Concurrency"/>; a fault throws.
    /// </summary>
    public async Task<StoredFileFlipResult> FlipToServableAsync(Guid fileId, CancellationToken ct)
    {
        var row = await ReadRowAsync(fileId, ct).ConfigureAwait(false);
        if (row is null)
        {
            return Definitive(fileId, StoredFileRefusal.RowNotFlippable);
        }

        if (row.Status == StoredFileStatus.Servable)
        {
            return new StoredFileFlipResult(StoredFileFlipOutcome.AlreadyServable);
        }

        if (row.Status != StoredFileStatus.NotYetServable || !PathIsOwn(row) || row.Sha256 is null)
        {
            return Definitive(fileId, StoredFileRefusal.RowNotFlippable);
        }

        var rowVersion = row.RowVersion ?? throw new InvalidOperationException($"Stored file {fileId} was read without a row version.");
        var verification = await _blobs.VerifyAsync(row.Container!, row.BlobPath!, row.Sha256, ct).ConfigureAwait(false);
        if (verification == StoredFileBlobs.Verification.Missing)
        {
            return Definitive(fileId, StoredFileRefusal.BlobMissing);
        }

        if (verification == StoredFileBlobs.Verification.Mismatch)
        {
            return Definitive(fileId, StoredFileRefusal.HashMismatch);
        }

        try
        {
            // Task 116 fix round 2: the flip runs on CancellationToken.None. A cancelled request must not see a committed flip as a fault and
            // stop before what follows it (the replace's re-check and withdraw, which run on None too), or the parent keeps two Servable files.
            await _entities.UpdateIfRowVersionMatchesAsync(
                StoredFileSchema.Entity, fileId, rowVersion,
                new Dictionary<string, object> { [StoredFileSchema.Status] = new OptionSetValue((int)StoredFileStatus.Servable) },
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (DBConcurrencyException)
        {
            _logger.LogInformation("Stored file {FileId} flip skipped: the row changed since it was read ({Code})", fileId, StoredFileRefusal.Concurrency);
            return new StoredFileFlipResult(StoredFileFlipOutcome.Concurrency, StoredFileRefusal.Concurrency);
        }

        return new StoredFileFlipResult(StoredFileFlipOutcome.Flipped);
    }

    /// <summary>
    /// A caller's upload (section 4.3; the HTTP route waits for O-14): step 0 → the caller's own Write on the parent (gate variant) →
    /// owner → stage under <see cref="StoredFileIds.New"/> → row → flip. Refused before any read or write for a caller step 0
    /// refuses; refused before any storage call without Write. A failed row write deletes the staged blob and rethrows. Internal
    /// uploads are never Firm-visible and carry no source.
    /// </summary>
    public async Task<StoredFileCreateResult> UploadForCallerAsync(
        ClaimsPrincipal user, string? callerBearerToken, StoredFilePurpose purpose, StoredFileParent parent, string name,
        string contentType, Stream content, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(content);

        var stepZero = await FinanceAuthorizationFilter.EvaluateStepZeroAsync(user, _services, _logger, ct).ConfigureAwait(false);
        if (!stepZero.IsInternal)
        {
            _logger.LogWarning("Stored file upload refused at step 0 ({Reason})", stepZero.RefusalReasonCode);
            return StoredFileCreateResult.Refused(StoredFileRefusal.CallerNotInternal);
        }

        var spec = new StoredFileRowSpec
        {
            FileId = StoredFileIds.New(),
            Purpose = purpose,
            Parent = parent,
            Name = name,
            ContentType = contentType,
            FirmVisible = false,
        };
        if (spec.Invalid() is { } reason)
        {
            _logger.LogWarning("Stored file upload refused: {Reason} ({Code})", reason, StoredFileRefusal.InvalidRequest);
            return StoredFileCreateResult.Refused(StoredFileRefusal.InvalidRequest);
        }

        if (!_blobs.IsConfigured)
        {
            return StoredFileCreateResult.Refused(StoredFileRefusal.NotConfigured);
        }

        AccessRights rights;
        try
        {
            // Null (no answer) is refused too; both callers checked the right first, so they answer this refusal as a system failure.
            rights = await GetCallerRightsOnParentAsync(callerBearerToken, parent, ct).ConfigureAwait(false) ?? AccessRights.None;
        }
        catch (Exception ex) when (parent.Kind == StoredFileParentKind.ProcedureVersion
            && (ex is not OperationCanceledException || !ct.IsCancellationRequested))
        {
            // ISS-082: the version's Procedure could not be read (a Dataverse timeout is an OperationCanceledException too, on a token that is
            // not the caller's), so the right cannot be decided: refused, never a write.
            _logger.LogWarning(ex, "Stored file upload: the caller's rights on {ParentTable} {ParentId} could not be decided", parent.Table, parent.Id);
            rights = AccessRights.None;
        }

        if (!rights.HasFlag(AccessRights.Write))
        {
            _logger.LogWarning("Stored file upload refused: no Write on {ParentTable} {ParentId} ({Code})",
                parent.Table, parent.Id, StoredFileRefusal.NoWriteOnParent);
            return StoredFileCreateResult.Refused(StoredFileRefusal.NoWriteOnParent);
        }

        return await StageCreateFlipAsync(spec, content, RecordRequester.OfCaller(user), stepZero.SystemUserId, OwnerQuestionKind.Row, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// The caller's own rights on <paramref name="parent"/>, asked as the user through the authorization-gate probe: the check
    /// <see cref="UploadForCallerAsync"/> makes (task 116 fix round 1: the version routes ask it before their other answers, and the upload
    /// keeps it as a backstop). A fault of the version read throws.
    /// <para>ISS-082 (#4452, uac-r2 ruling 2026-12-22): on a Procedure Version, Write in the answer means the caller's own Write on the
    /// version's PROCEDURE, with Read on the version. No role holds Write on <c>sprk_procedureversion</c>
    /// (<c>ProcedureRolePrivilegeGuardTests</c>), so Write on the version itself decides nothing. The Procedure is read app-only from the
    /// stored version, never taken from the request, and only once the caller may read the version; a version that names no Procedure gives no
    /// Write. This is the ONE decision for the version routes, the rate card import and the upload's backstop. <see langword="null"/>: either
    /// question got no answer (a 429, a 5xx, a token failure), which is a fault, never a missing right
    /// (<see cref="CallerRecordAccessProbe.GetCallerRightsForAuthorizationGateOrUnknownAsync"/>). Every other parent kind
    /// answers with the caller's rights on the parent itself, never null.</para>
    /// </summary>
    internal async Task<AccessRights?> GetCallerRightsOnParentAsync(string? callerBearerToken, StoredFileParent parent, CancellationToken ct)
    {
        if (parent.Kind != StoredFileParentKind.ProcedureVersion)
        {
            return await _probe.GetCallerRightsForAuthorizationGateAsync(callerBearerToken, parent.EntitySet, parent.Id, ct).ConfigureAwait(false);
        }

        if (await _probe.GetCallerRightsForAuthorizationGateOrUnknownAsync(callerBearerToken, parent.EntitySet, parent.Id, ct)
                .ConfigureAwait(false) is not { } onParent)
        {
            return null;
        }

        if (!onParent.HasFlag(AccessRights.Read))
        {
            return AccessRights.None;
        }

        var version = await _entities.RetrieveAsync(
            ProcedureEntity.VersionEntity, parent.Id, [ProcedureEntity.VersionProcedureColumn], ct).ConfigureAwait(false);
        if (version.GetAttributeValue<EntityReference>(ProcedureEntity.VersionProcedureColumn)?.Id is not { } procedureId || procedureId == Guid.Empty)
        {
            _logger.LogError("Procedure Version {ProcedureVersionId} names no Procedure; the caller may not change it", parent.Id);
            return onParent & ~AccessRights.Write;
        }

        if (await _probe.GetCallerRightsForAuthorizationGateOrUnknownAsync(
                callerBearerToken, ProcedureEntity.EntitySet, procedureId, ct).ConfigureAwait(false) is not { } onProcedure)
        {
            return null;
        }

        return onProcedure.HasFlag(AccessRights.Write) ? onParent | AccessRights.Write : onParent & ~AccessRights.Write;
    }

    /// <summary>
    /// Task 116 fix round 2: the refusals <see cref="UploadForCallerAsync"/> would give for the request itself (the row's name and type rules,
    /// a length the size column holds, a store that can stage now: <see cref="CanStageAsync"/>), decided with no write (fix round 3: the
    /// stage check's cached environment read is the only read), so a route can answer them before it changes anything. Null: the upload goes
    /// on to its own checks (which still run). Otherwise the <see cref="StoredFileRefusal"/> code. A fault of the environment read throws.
    /// </summary>
    /// <remarks>Component Justification (CLAUDE.md §11): (1) Existing — the same checks inside <see cref="UploadForCallerAsync"/> and the stage.
    /// (2) Extension — they run there only after the caller's version route has already reset the drafted state; this exposes them, it adds no
    /// rule. (3) Cost of doing nothing — a refused name or an unconfigured store would leave a drafted version reset with no new file.</remarks>
    internal async Task<string?> PrecheckUploadAsync(
        StoredFilePurpose purpose, StoredFileParent parent, string name, string contentType, long length, CancellationToken ct)
    {
        var spec = new StoredFileRowSpec
        {
            FileId = StoredFileIds.New(),
            Purpose = purpose,
            Parent = parent,
            Name = name,
            ContentType = contentType,
            FirmVisible = false,
        };
        if (spec.Invalid() is not null)
        {
            return StoredFileRefusal.InvalidRequest;
        }

        if (!StoredFileSize.TryToColumnValue(length, out _))
        {
            return StoredFileRefusal.SizeOutOfRange;
        }

        // Fix round 3: the stage's own condition (configured AND its name segment confirmed as this environment's), not only configured.
        return await CanStageAsync(ct).ConfigureAwait(false) ? null : StoredFileRefusal.NotConfigured;
    }

    /// <summary>
    /// stage → row → flip for a caller that has ALREADY authorized the work (150's export files): no caller checks here. The owner
    /// is the row's own answer (its table and lookups, UAC 194b R4b-2); <paramref name="requestedBy"/> is also the acting user a
    /// parent that files nothing falls back to, and is recorded as the creator person when given. A
    /// retry with a deterministic id meets the row and blob of the first attempt and completes it.
    /// </summary>
    public Task<StoredFileCreateResult> CreateForAppAsync(StoredFileRowSpec spec, Stream content, Guid? requestedBy, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(content);
        if (spec.Invalid() is { } reason)
        {
            _logger.LogWarning("Stored file {FileId} refused: {Reason} ({Code})", spec.FileId, reason, StoredFileRefusal.InvalidRequest);
            return Task.FromResult(StoredFileCreateResult.Refused(StoredFileRefusal.InvalidRequest));
        }

        return StageCreateFlipAsync(spec, content, RecordRequester.Of(systemUserId: requestedBy), requestedBy, OwnerQuestionKind.Row, ct);
    }

    /// <summary>
    /// spaarke-rules-engine-r1 Q-700-1 (owner 2026-12-10, uac-r2 conditions): <see cref="CreateForAppAsync"/> for an Official rules
    /// release's bundle — Spaarke product content, owned by the product content owner team in the ROOT business unit
    /// (<see cref="RecordOwnershipContext.ForOfficialRulesRelease"/>) instead of the row's own restricted-content question. Called by
    /// <c>ReleaseImporter</c> only, after it has written the Official release row (<c>OfficialRulesReleaseOwnerCallerGuardTests</c>).
    /// Refused (<see cref="StoredFileRefusal.InvalidRequest"/>) before any read or write for any other file: a purpose other than
    /// <see cref="StoredFilePurpose.RulesReleaseBundle"/>, a parent other than a rule set, Firm-visible, or any source.
    /// <paramref name="requestedBy"/> is recorded as the creator person; it decides nothing about the owner.
    /// </summary>
    /// <remarks>Component Justification (CLAUDE.md §11): (1) Existing — <see cref="CreateForAppAsync"/>, the same stage, row and flip.
    /// (2) Extension — it is that path with the owner question swapped; the question cannot be a parameter of the public create
    /// without letting any caller ask for the root team. (3) Cost of doing nothing — the bundle's own question refuses in the root
    /// (<c>AnswerIsRootBusinessUnit</c>), so an Official release could store no bundle.</remarks>
    internal Task<StoredFileCreateResult> CreateOfficialRulesReleaseFileAsync(
        StoredFileRowSpec spec, Stream content, Guid? requestedBy, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(content);
        if (spec.Invalid() is { } reason
            || spec.Purpose != StoredFilePurpose.RulesReleaseBundle
            || spec.Parent.Kind != StoredFileParentKind.RuleSet
            || spec.FirmVisible
            || spec.SourceDocumentId is not null || spec.SourceCommunicationId is not null || spec.SourceAttachmentIdentity is not null
            || spec.SourceVersion is not null || spec.SourceSha256 is not null || spec.SubmissionId is not null)
        {
            _logger.LogWarning("Stored file {FileId} refused: not an Official rules release bundle ({Code})", spec.FileId, StoredFileRefusal.InvalidRequest);
            return Task.FromResult(StoredFileCreateResult.Refused(StoredFileRefusal.InvalidRequest));
        }

        return StageCreateFlipAsync(spec, content, RecordRequester.Of(systemUserId: requestedBy), requestedBy, OwnerQuestionKind.OfficialRulesRelease, ct);
    }

    /// <summary>Q-700-1: the owner question of an Official rules release bundle — kept apart from the create, as
    /// <see cref="OwnerQuestionOf"/> is, so the table name is loaded only here.</summary>
    private static RecordOwnershipContext OfficialRulesReleaseQuestionOf(RecordRequester? requester) =>
        RecordOwnershipContext.ForOfficialRulesRelease(StoredFileSchema.Entity) with { RequestedBy = requester };

    /// <summary>
    /// spaarke-rules-engine-r1 413a-2b (D6, uac-r2 ruling 2026-12-11): <see cref="CreateForAppAsync"/> for a recalculation change set's
    /// report — owned by the customer's restricted-content owner team above the BFF application user's own business unit
    /// (<see cref="RecordOwnershipContext.ForRulesChangeSet"/>) instead of the row's own question, which would follow the requester's
    /// business unit. Called by <c>ChangeSetStore</c> only (<c>RulesChangeSetOwnerCallerGuardTests</c>). Refused
    /// (<see cref="StoredFileRefusal.InvalidRequest"/>) before any read or write for any other file: a purpose other than
    /// <see cref="StoredFilePurpose.RulesSimulationReport"/>, a parent other than a rule simulation, Firm-visible, or any source.
    /// <paramref name="requestedBy"/> is recorded as the creator person; it decides nothing about the owner.
    /// </summary>
    /// <remarks>Component Justification (CLAUDE.md §11): (1) Existing — <see cref="CreateForAppAsync"/>, the same stage, row and flip, and
    /// <see cref="CreateOfficialRulesReleaseFileAsync"/>, the same swap for another owner. (2) Extension — it is that path with the owner
    /// question swapped; the question cannot be a parameter of the public create without letting any caller ask for the team. (3) Cost of
    /// doing nothing — the report's own question gives the requester's customer unit (D6 forbids the requester deciding the owner), and a
    /// job-started change set, which has no requester, would have no owner at all.</remarks>
    internal Task<StoredFileCreateResult> CreateRulesChangeSetReportFileAsync(
        StoredFileRowSpec spec, Stream content, Guid? requestedBy, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(content);
        if (spec.Invalid() is { } reason
            || spec.Purpose != StoredFilePurpose.RulesSimulationReport
            || spec.Parent.Kind != StoredFileParentKind.RuleSimulation
            || spec.FirmVisible
            || spec.SourceDocumentId is not null || spec.SourceCommunicationId is not null || spec.SourceAttachmentIdentity is not null
            || spec.SourceVersion is not null || spec.SourceSha256 is not null || spec.SubmissionId is not null)
        {
            _logger.LogWarning("Stored file {FileId} refused: not a rules change set report ({Code})", spec.FileId, StoredFileRefusal.InvalidRequest);
            return Task.FromResult(StoredFileCreateResult.Refused(StoredFileRefusal.InvalidRequest));
        }

        return StageCreateFlipAsync(spec, content, RecordRequester.Of(systemUserId: requestedBy), requestedBy, OwnerQuestionKind.RulesChangeSet, ct);
    }

    /// <summary>413a-2b (D6): the owner question of a rules change set report — kept apart from the create, as
    /// <see cref="OfficialRulesReleaseQuestionOf"/> is, so the table name is loaded only here.</summary>
    private static RecordOwnershipContext RulesChangeSetQuestionOf(RecordRequester? requester) =>
        RecordOwnershipContext.ForRulesChangeSet(StoredFileSchema.Entity) with { RequestedBy = requester };

    /// <summary>
    /// The owner question <see cref="CreateForAppAsync"/> will ask for <paramref name="spec"/> — and nothing else: no read of the content, no
    /// blob, no row. For a caller that must know BEFORE it writes anything whether the file can be owned (the AP export asks it before it creates its
    /// batch or claims an invoice). It is the SAME question as the create's, from the same builder (<see cref="OwnerQuestionOf"/>) and the same
    /// <paramref name="requestedBy"/>, so the two cannot be asked differently; the create still asks again and its answer decides (a change
    /// between the two calls is still refused there). A resolver fault propagates. Returns the resolver's answer unchanged
    /// (<see cref="RecordOwnerResolution.IsRefused"/>, <see cref="RecordOwnerResolution.RefusalCode"/>).
    /// </summary>
    /// <remarks>Component Justification (CLAUDE.md §11): (1) Existing — the create asks this question inline. (2) Extension — the same builder and
    /// the same resolver call, now behind one private method both use; nothing about the owner rule is copied. (3) Cost of doing nothing — the AP export
    /// either rebuilds the file's question itself (a second copy of the owner rule) or creates its batch first and finds out afterwards, leaving a
    /// Failed batch row in the caller's business unit for a refusal that can never succeed.</remarks>
    public Task<RecordOwnerResolution> ResolveOwnerForAppAsync(StoredFileRowSpec spec, Guid? requestedBy, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return AskOwnerAsync(spec, RecordRequester.Of(systemUserId: requestedBy), requestedBy, ct);
    }

    private Task<RecordOwnerResolution> AskOwnerAsync(StoredFileRowSpec spec, RecordRequester? requester, Guid? creatorPersonId, CancellationToken ct) =>
        _owners.ResolveOwnerAsync(OwnerQuestionOf(spec, requester, creatorPersonId), ct);

    /// <summary>Q-700-1 review K3: the ONE place the Official rules release question is built and put to the resolver. Its own method so
    /// <c>HardDenyOwnershipQuestionGuardTests</c> can accept the Official builder for this method alone: <see cref="StageCreateFlipAsync"/>
    /// asks only through this and <see cref="AskOwnerAsync"/>, so a direct resolver ask added there with another question is seen.</summary>
    private Task<RecordOwnerResolution> AskOfficialRulesReleaseOwnerAsync(RecordRequester? requester, CancellationToken ct) =>
        _owners.ResolveOwnerAsync(OfficialRulesReleaseQuestionOf(requester), ct);

    /// <summary>413a-2b (D6): the ONE place the rules change set question is put to the resolver for a file, as
    /// <see cref="AskOfficialRulesReleaseOwnerAsync"/> is for the Official one (callers pinned by <c>RulesChangeSetOwnerCallerGuardTests</c>).</summary>
    private Task<RecordOwnerResolution> AskRulesChangeSetOwnerAsync(RecordRequester? requester, CancellationToken ct) =>
        _owners.ResolveOwnerAsync(RulesChangeSetQuestionOf(requester), ct);

    /// <summary>Which owner question <see cref="StageCreateFlipAsync"/> asks: the row's own, or one of the two pinned special questions.</summary>
    private enum OwnerQuestionKind
    {
        /// <summary>The row's own question (<see cref="OwnerQuestionOf"/>): every create but the two below.</summary>
        Row,

        /// <summary>Q-700-1: <see cref="CreateOfficialRulesReleaseFileAsync"/> only.</summary>
        OfficialRulesRelease,

        /// <summary>413a-2b (D6): <see cref="CreateRulesChangeSetReportFileAsync"/> only.</summary>
        RulesChangeSet,
    }

    private async Task<StoredFileCreateResult> StageCreateFlipAsync(
        StoredFileRowSpec spec, Stream content, RecordRequester? requester, Guid? creatorPersonId, OwnerQuestionKind question, CancellationToken ct)
    {
        // ebilling-r1 task 094 (uac-r2, the InvoicePdf writer guard): an invoice PDF is created ONLY in the commit that creates its
        // invoice (InvoiceSubmissionPersister). The external invoice predicate (task 098) reads a sourceless InvoicePdf as the
        // upload's own PDF, so no route may add one onto an existing invoice. Refused before any read or write.
        if (spec.Purpose == StoredFilePurpose.InvoicePdf)
        {
            _logger.LogWarning("Stored file {FileId} refused: an invoice PDF is created only with its invoice ({Code})",
                spec.FileId, StoredFileRefusal.InvalidRequest);
            return StoredFileCreateResult.Refused(StoredFileRefusal.InvalidRequest);
        }

        // UAC 194b R4b-2 (uac-r2 Q2): sprk_storedfile is a hard-deny table, so the question is the row's own (OwnerQuestionOf: its table
        // and the lookups BuildRow writes), never its parent's content question. An ordinary answer is then the restricted-content owner
        // team, a Secure one the Secure team. A parent that files nothing (a billing export, a procedure version) leaves the row unfiled:
        // the acting user's business unit decides, through the same restricted-content exit; no acting user refuses.
        // Q-700-1: an Official rules release file (CreateOfficialRulesReleaseFileAsync only) asks the release question instead.
        // 413a-2b (D6): a recalculation change set's report (CreateRulesChangeSetReportFileAsync only) asks the change-set question.
        var owner = question switch
        {
            OwnerQuestionKind.OfficialRulesRelease => await AskOfficialRulesReleaseOwnerAsync(requester, ct).ConfigureAwait(false),
            OwnerQuestionKind.RulesChangeSet => await AskRulesChangeSetOwnerAsync(requester, ct).ConfigureAwait(false),
            _ => await AskOwnerAsync(spec, requester, creatorPersonId, ct).ConfigureAwait(false),
        };
        if (owner.IsRefused)
        {
            _logger.LogWarning("Stored file {FileId} refused: no owner under {ParentTable} {ParentId} ({OwnerCode})",
                spec.FileId, spec.Parent.Table, spec.Parent.Id, owner.RefusalCode);
            // The resolver's own code rides along (never re-derived here), so a caller can tell a refusal no retry changes from a fault.
            return StoredFileCreateResult.Refused(StoredFileRefusal.OwnerUnresolved, owner.RefusalCode);
        }

        var staged = await StageAsync(spec, content, ct).ConfigureAwait(false);
        if (staged.Blob is not { } blob)
        {
            return StoredFileCreateResult.Refused(staged.RefusalCode!);
        }

        var create = BuildRow(spec, blob, owner, creatorPersonId);
        try
        {
            await _entities.CreateAsync(create.Target, ct).ConfigureAwait(false);
        }
        catch (Exception createFault) when (createFault is not OperationCanceledException)
        {
            // A retry of a deterministic id meets the row the first attempt wrote: that is not a failure.
            var (known, existing) = await TryReadRowAsync(spec.FileId, ct).ConfigureAwait(false);
            if (existing is not null
                && string.Equals(existing.BlobPath, blob.BlobPath, StringComparison.Ordinal)
                && string.Equals(existing.Sha256, blob.Sha256, StringComparison.Ordinal))
            {
                _logger.LogInformation("Stored file {FileId} row already existed with the same blob; continuing to the flip", spec.FileId);
            }
            else
            {
                // Delete only bytes THIS attempt wrote, and only on a definite "no row": a reused blob may be another attempt's
                // (whose row is still coming), and a faulted re-read may hide a committed row. Anything kept that really is an
                // orphan is removed by the reconcile job after the grace.
                if (!blob.Reused && known && existing is null)
                {
                    await DeleteStagedBlobAsync(blob, spec.FileId).ConfigureAwait(false);
                }
                else
                {
                    _logger.LogWarning(
                        "Stored file {FileId}: the row write failed; the blob {BlobName} is kept (reused={Reused}, rowKnown={Known}) for the reconcile job",
                        spec.FileId, blob.BlobPath, blob.Reused, known);
                }

                throw;
            }
        }

        var flip = await FlipToServableAsync(spec.FileId, ct).ConfigureAwait(false);
        return flip.Outcome is StoredFileFlipOutcome.Flipped or StoredFileFlipOutcome.AlreadyServable
            ? StoredFileCreateResult.Created(spec.FileId)
            : StoredFileCreateResult.Refused(flip.RefusalCode ?? StoredFileRefusal.RowNotFlippable);
    }

    /// <summary>
    /// The clean-up of a blob THIS attempt wrote (<c>!blob.Reused</c>) whose row write failed. DEF-044 (owner option B): the delete is pinned
    /// to <see cref="StagedBlob.ETag"/>, the version this attempt wrote, so a concurrent retry that reused the blob since (its rewrite
    /// moved the ETag) makes the delete fail 412, and the blob is KEPT for that retry (its row is still coming). Without an ETag there is
    /// nothing to pin to, so the blob is kept for the reconcile job.
    /// </summary>
    private async Task DeleteStagedBlobAsync(StagedBlob blob, Guid fileId)
    {
        if (blob.ETag is not { } staged)
        {
            _logger.LogWarning("Stored file {FileId}: the row write failed; the blob {BlobName} has no recorded ETag to pin a delete to and is kept for the reconcile job",
                fileId, blob.BlobPath);
            return;
        }

        try
        {
            // Not the request's token: the blob must go even when the caller went away (otherwise the reconcile job removes it).
            await _blobs.DeleteAsync(blob.Container, blob.BlobPath, staged, CancellationToken.None).ConfigureAwait(false);
            _logger.LogWarning("Stored file {FileId}: the row write failed, so the staged blob {BlobName} was deleted", fileId, blob.BlobPath);
        }
        catch (RequestFailedException ex) when (ex.Status == 412)
        {
            // The blob is no longer the version this attempt wrote: another attempt reused (rewrote) it. Theirs now; kept.
            _logger.LogWarning(
                "Stored file {FileId}: the row write failed; the staged blob {BlobName} was reused by another attempt since (412) and is kept ({Fault})",
                fileId, blob.BlobPath, ex.GetType().Name);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Stored file {FileId}: the row write failed and deleting the staged blob {BlobName} failed too; the reconcile job will remove it",
                fileId, blob.BlobPath);
        }
    }

    // =============================================================================================================================
    // Read paths
    // =============================================================================================================================

    /// <summary>
    /// Step (5) of the download rule (section 4.3; uac-r2 Q5), for a row whose caller checks (step 0, Read on the parent, the copy
    /// rule) <c>StoredFileAccessFilter</c> has already passed: Servable, path parent equals row parent, scan Clean (or NotScanned when
    /// scanning is off) → serve; Malicious, not Servable, Removed, a path mismatch or a missing blob → 404; Pending → 409; the store
    /// not configured or a storage fault → 503.
    /// </summary>
    internal async Task<StoredFileDownloadDecision> JudgeServableAsync(StoredFileRow row, Guid callerSystemUserId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (row.Parent is not { } parent || row.Status != StoredFileStatus.Servable)
        {
            return StoredFileDownloadDecision.NotFound;
        }

        // Before the path check: an unconfigured store has no tenant, so no path could prove its own (an operator fault, not a 404).
        if (!_blobs.IsConfigured)
        {
            return StoredFileDownloadDecision.Unavailable;
        }

        if (!PathIsOwn(row))
        {
            return StoredFileDownloadDecision.NotFound;
        }

        var fileId = row.FileId;

        (StoredFileScanState State, Infrastructure.Storage.BlobPropertiesInfo Properties)? scan;
        try
        {
            scan = await _blobs.GetScanStateAsync(row.Container!, row.BlobPath!, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogError(ex, "Stored file {FileId} download: the blob read faulted (503)", fileId);
            return StoredFileDownloadDecision.Unavailable;
        }

        return scan switch
        {
            null => StoredFileDownloadDecision.NotFound,
            { State: StoredFileScanState.Malicious } => LogMalicious(fileId),
            { State: StoredFileScanState.Pending } => StoredFileDownloadDecision.ScanPending,
            { } verdict => StoredFileDownloadDecision.Serve(new StoredFileServable(
                fileId, parent, row.Container!, row.BlobPath!, verdict.Properties.ETag, row.ContentType, callerSystemUserId, verdict.State)),
        };
    }

    /// <summary>
    /// The bytes of a file for a JOB (section 4.3): only when the row is Servable or staged (Not yet servable with its blob present),
    /// the path is its own, the bytes match <c>sprk_sha256</c> and the scan is Clean (NotScanned when scanning is off). Otherwise a
    /// typed <see cref="StoredFileProcessingOutcome.Pending"/>, <see cref="StoredFileProcessingOutcome.Malicious"/> or
    /// <see cref="StoredFileProcessingOutcome.Missing"/>. A fault throws (the job retries).
    /// </summary>
    public async Task<StoredFileProcessingRead> OpenForProcessingAsync(Guid fileId, CancellationToken ct)
    {
        var row = await ReadRowAsync(fileId, ct).ConfigureAwait(false);
        return row is null
            ? new StoredFileProcessingRead(StoredFileProcessingOutcome.Missing)
            : await ReadRowForProcessingAsync(row, ct).ConfigureAwait(false);
    }

    private async Task<StoredFileProcessingRead> ReadRowForProcessingAsync(StoredFileRow row, CancellationToken ct)
    {
        if (row.Status is not (StoredFileStatus.Servable or StoredFileStatus.NotYetServable) || !PathIsOwn(row) || row.Sha256 is null)
        {
            return new StoredFileProcessingRead(StoredFileProcessingOutcome.Missing);
        }

        return await ReadVerifiedAsync(row.FileId, row.Container!, row.BlobPath!, expectedSha256: _ => row.Sha256, row.ContentType, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// The job read of a file STAGED under a deterministic id whose row is written later, in the caller's own transaction (ebilling-r1
    /// task 092: a firm upload is staged at intake, and its row is created with the invoice the job commits). When the row exists the
    /// answer is <see cref="OpenForProcessingAsync"/>'s, provided the row has the asked purpose and parent (a row that does not is
    /// <see cref="StoredFileProcessingOutcome.Missing"/>). Otherwise the blob is found by its name (built from the typed purpose, parent
    /// and id, never read back), its scan verdict is read as for a row, and its bytes must match the SHA-256 the stage recorded in the
    /// blob's metadata; no metadata hash, a mismatch or no blob is <see cref="StoredFileProcessingOutcome.Missing"/>. A fault throws.
    /// </summary>
    /// <exception cref="InvalidOperationException">The store is not configured (an operator fault; the job retries).</exception>
    public async Task<StoredFileProcessingRead> OpenStagedForProcessingAsync(
        StoredFilePurpose purpose, StoredFileParent parent, Guid fileId, CancellationToken ct)
    {
        if (await ReadRowAsync(fileId, ct).ConfigureAwait(false) is { } row)
        {
            // 092 review K6: the row under this id must be the file asked for (same purpose and parent); anything else fails closed.
            return row.Purpose == purpose && row.Parent == parent
                ? await ReadRowForProcessingAsync(row, ct).ConfigureAwait(false)
                : new StoredFileProcessingRead(StoredFileProcessingOutcome.Missing);
        }

        if (!Enum.IsDefined(purpose) || StoredFileSchema.ParentKindOf(purpose) != parent.Kind || parent.Id == Guid.Empty || fileId == Guid.Empty)
        {
            return new StoredFileProcessingRead(StoredFileProcessingOutcome.Missing);
        }

        if (!_blobs.IsConfigured)
        {
            throw new InvalidOperationException("The Finance file store is not configured; a staged file cannot be read.");
        }

        var name = StoredFileBlobName.Build(_blobs.TenantId, parent, fileId);
        return await ReadVerifiedAsync(fileId, StoredFileSchema.ContainerOf(purpose), name, StagedSha256Of, contentType: null, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// The facts of the blob staged for <paramref name="spec"/> (ebilling-r1 task 092), read back where the stage's answer is not at
    /// hand: the job that writes the row runs in another process than the intake that staged the bytes. The SHA-256 is the one the
    /// stage recorded in the blob's metadata; <see cref="FlipToServableAsync"/> later recomputes it by streaming before the row is
    /// served. <c>null</c> when no blob is there, its metadata hash is not 64 lower-case hex characters or its length does not fit
    /// the size column. A fault throws.
    /// </summary>
    /// <exception cref="ArgumentException">An invalid spec.</exception>
    /// <exception cref="InvalidOperationException">The store is not configured.</exception>
    public async Task<StagedBlob?> GetStagedAsync(StoredFileRowSpec spec, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(spec);
        if (spec.Invalid() is { } reason)
        {
            throw new ArgumentException($"Invalid Stored File spec: {reason}.", nameof(spec));
        }

        if (!_blobs.IsConfigured)
        {
            throw new InvalidOperationException("The Finance file store is not configured; a staged file cannot be read.");
        }

        var container = StoredFileSchema.ContainerOf(spec.Purpose);
        var name = StoredFileBlobName.Build(_blobs.TenantId, spec.Parent, spec.FileId);
        var properties = await _blobs.GetPropertiesAsync(container, name, ct).ConfigureAwait(false);
        if (properties is null
            || StagedSha256Of(properties) is not { } sha
            || !StoredFileSize.TryToColumnValue(properties.ContentLength, out _))
        {
            _logger.LogWarning("Stored file {FileId}: no usable staged blob at {BlobName}", spec.FileId, name);
            return null;
        }

        return new StagedBlob(container, name, sha, properties.ContentLength, Reused: true);
    }

    /// <summary>
    /// The compensation of a stage whose caller then failed before any row could reference it (ebilling-r1 task 092: the intake's
    /// submission create or job enqueue failed). Deletes the blob of <paramref name="spec"/>, found by its name, only when Dataverse
    /// answers that no row with the file id exists; a row (or a row read that faulted) keeps the blob. False when nothing was deleted.
    /// <para>DEF-044 (owner option B): the blob's properties (its ETag) are read BEFORE the row-absence question, and the delete is pinned
    /// to that ETag (<c>If-Match</c>). A retry that reuses the blob after that read rewrites it (new ETag), so the delete fails 412 and
    /// the blob is KEPT (false) for the retry whose row is still coming. A blob that was not there at the read is not deleted.</para>
    /// <para>Adversarial pass F1: a read-time pin alone closes almost nothing when the caller's own stage is long past (a run whose submission
    /// lock expired fails after a newer run reused the blob: the read sees the newer run's ETag and the delete would match it). A caller
    /// that staged the blob passes <paramref name="stagedETag"/>, the ETag its own stage left (<see cref="StagedBlob.ETag"/>); the delete is
    /// then pinned to THAT, so any later rewrite makes it fail 412 and the blob is kept. The properties read and the row-absence check
    /// are unchanged. Null keeps the read-time pin (a caller with no <see cref="StagedBlob"/>).</para>
    /// </summary>
    /// <exception cref="RequestFailedException">A storage fault.</exception>
    public async Task<bool> DeleteStagedAsync(StoredFileRowSpec spec, CancellationToken ct, ETag? stagedETag = null)
    {
        ArgumentNullException.ThrowIfNull(spec);
        if (spec.Invalid() is not null || !_blobs.IsConfigured)
        {
            return false;
        }

        var container = StoredFileSchema.ContainerOf(spec.Purpose);
        var name = StoredFileBlobName.Build(_blobs.TenantId, spec.Parent, spec.FileId);

        // The version judged: read first, so whatever is written after this read changes the ETag the delete is pinned to.
        var properties = await _blobs.GetPropertiesAsync(container, name, ct).ConfigureAwait(false);

        var (known, row) = await TryReadRowAsync(spec.FileId, ct).ConfigureAwait(false);
        if (!known || row is not null)
        {
            _logger.LogWarning("Stored file {FileId}: the staged blob is kept (rowKnown={Known}, rowExists={Exists})", spec.FileId, known, row is not null);
            return false;
        }

        if (properties is null)
        {
            _logger.LogInformation("Stored file {FileId}: no staged blob {BlobName} at the read; nothing to remove", spec.FileId, name);
            return false;
        }

        try
        {
            var deleted = await _blobs.DeleteAsync(container, name, stagedETag ?? properties.ETag, ct).ConfigureAwait(false);
            _logger.LogInformation("Stored file {FileId}: staged blob {BlobName} removed by compensation (deleted={Deleted})", spec.FileId, name, deleted);
            return deleted;
        }
        catch (RequestFailedException ex) when (ex.Status == 412)
        {
            _logger.LogWarning(
                "Stored file {FileId}: the staged blob {BlobName} changed after it was read (a retry reused it, 412) and is kept ({Fault})",
                spec.FileId, name, ex.GetType().Name);
            return false;
        }
    }

    /// <summary>
    /// ebilling-r1 task 094 (uac-r2 re-check (b); procedure-and-file-model 9.1 undo): withdraws every row of <paramref name="rows"/> that is
    /// not already <see cref="StoredFileStatus.Removed"/> (one write of <c>sprk_filestatus</c> = Removed per row, conditioned on the row
    /// version that was read), so no row of an invoice being undone is served once its blob is deleted. Called before
    /// <see cref="DeleteBlobForUndoAsync"/> by <see cref="Submission.SubmissionCommitGate.CompensateAsync"/>, by
    /// <see cref="WithdrawExportFileAsync"/> and (task 123 fix round 2) by <see cref="RemoveOwnUploadAsync"/>. A row changed
    /// since the read or any fault throws (the undo is held and a later delivery re-reads and retries); a row already gone is skipped.
    /// </summary>
    internal Task WithdrawForUndoAsync(IReadOnlyList<StoredFileRow> rows, CancellationToken ct) =>
        WithdrawRowsAsync(rows, "the undo of its invoice's commit", ct);

    /// <summary>
    /// The one withdraw (task 094's semantics, shared by task 116's replace): every row of <paramref name="rows"/> that is not already Removed
    /// gets ONE write of <c>sprk_filestatus</c> = Removed, conditioned on the row version that was read. A row changed since the read or any
    /// fault throws; a row already gone is skipped. <paramref name="why"/> only names the cause in the warning a Servable row logs.
    /// </summary>
    private async Task WithdrawRowsAsync(IReadOnlyList<StoredFileRow> rows, string why, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(rows);
        foreach (var row in rows.Where(r => r.Status != StoredFileStatus.Removed))
        {
            var rowVersion = row.RowVersion ?? throw new InvalidOperationException($"Stored file {row.FileId} was read without a row version.");
            if (row.Status == StoredFileStatus.Servable)
            {
                _logger.LogWarning("Stored file {FileId}: Servable, withdrawn by {Why}", row.FileId, why);
            }

            try
            {
                await _entities.UpdateIfRowVersionMatchesAsync(
                    StoredFileSchema.Entity, row.FileId, rowVersion,
                    new Dictionary<string, object> { [StoredFileSchema.Status] = new OptionSetValue((int)StoredFileStatus.Removed) },
                    ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (StoredFileNotFound.Is(ex))
            {
                // Already gone: nothing to serve.
            }
        }
    }

    /// <summary>
    /// ebilling-r1 task 094 fix round (undo ordering): the blob of <paramref name="row"/> only, when the row's path is its own (a path that
    /// is not cannot name this file's blob, so nothing is touched). The row stays: the undo deletes it in ONE transaction with its invoice
    /// (<see cref="Submission.SubmissionCommitGate.CompensateAsync"/>), so the invoice is never left without its file rows. A blob that is
    /// already gone is not a fault; a storage fault throws (the undo is then held and retried).
    /// <para>DEF-044: deliberately NOT pinned to an ETag. The undo's judgment is the ROW (read, then withdrawn to Removed under its row
    /// version, by every caller, before this runs), not a read of the blob, and a row carries no ETag. A properties read taken here and
    /// followed at once by the delete would pin to whatever the blob is by then, a reuse included, and refuse nothing. Nor is this the
    /// DEF-044 race: the row already exists under the deterministic id (withdrawn to Removed above), so a retry that reuses the blob
    /// meets that row, writes no second one and cannot flip it back to Servable.</para>
    /// </summary>
    internal async Task DeleteBlobForUndoAsync(StoredFileRow row, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (!PathIsOwn(row))
        {
            return;
        }

        if (!_blobs.IsConfigured)
        {
            throw new InvalidOperationException("The Finance file store is not configured; a committed file's blob cannot be deleted.");
        }

        if (row.Status == StoredFileStatus.Servable)
        {
            _logger.LogWarning("Stored file {FileId}: Servable, its blob deleted by the undo of its invoice's commit", row.FileId);
        }

        await _blobs.DeleteAsync(row.Container!, row.BlobPath!, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// ebilling-r1 task 150: the compensation of a FAILED export batch. Withdraws the file <paramref name="fileId"/> (status Removed, under the row's own
    /// version, through <see cref="WithdrawForUndoAsync"/>) and then deletes its blob (<see cref="DeleteBlobForUndoAsync"/>), so a file of a batch that
    /// never completed is never served and no payment file exists for it. A row already gone is done; a changed row or any fault throws (the caller
    /// logs it and reports an incomplete compensation). Called only by <see cref="ApExportService"/>, only for files it wrote itself.
    /// </summary>
    internal async Task WithdrawExportFileAsync(Guid fileId, CancellationToken ct)
    {
        var row = await ReadRowAsync(fileId, ct).ConfigureAwait(false);
        if (row is null)
        {
            return;
        }

        await WithdrawForUndoAsync([row], ct).ConfigureAwait(false);
        await DeleteBlobForUndoAsync(row, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// ebilling-r1 task 123 fix round 2 (uac-r2 condition 1): removes a file the caller's own upload just stored, when the upload route's count
    /// after the write finds the invoice over its file limit (concurrent uploads passed the check before the write together). The submission
    /// undo's own order (<see cref="Submission.SubmissionCommitGate.CompensateAsync"/>): the row is read (for its row version), withdrawn
    /// (<see cref="WithdrawForUndoAsync"/>: Removed, never served again), its blob deleted (<see cref="DeleteBlobForUndoAsync"/>), then the row
    /// itself deleted, so the invoice's row count drops back. A row already gone is done. Any fault throws, logged with the step that failed (a
    /// step after the withdraw leaves a Removed row, never a Servable one). The route passes <see cref="CancellationToken.None"/>: the row
    /// already exists, and a cancelled request must not skip its removal.
    /// </summary>
    /// <remarks>Component Justification (CLAUDE.md §11): (1) Existing — <see cref="WithdrawExportFileAsync"/> (withdraw, then blob) and the
    /// undo's compensation. (2) Extension — this composes the same two steps plus the undo's row delete; <see cref="WithdrawExportFileAsync"/>
    /// keeps its row on purpose (an export file's history), so it is not reused. (3) Cost of doing nothing — the row stays counted and the
    /// invoice file list answers 503 for that invoice for good (or the route deletes Stored File rows itself, outside the row's writer).</remarks>
    internal async Task RemoveOwnUploadAsync(Guid fileId, CancellationToken ct)
    {
        var step = "read";
        try
        {
            if (await ReadRowAsync(fileId, ct).ConfigureAwait(false) is not { } row)
            {
                return;
            }

            step = "withdraw";
            await WithdrawForUndoAsync([row], ct).ConfigureAwait(false);
            step = "blob";
            await DeleteBlobForUndoAsync(row, ct).ConfigureAwait(false);
            step = "row";
            try
            {
                await _entities.DeleteAsync(StoredFileSchema.Entity, fileId, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (StoredFileNotFound.Is(ex))
            {
                // Already gone: nothing is left.
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogError(ex, "Stored file {FileId}: the removal of an upload over its invoice's file limit failed at step {Step}", fileId, step);
            throw;
        }
    }

    /// <summary>
    /// ebilling-r1 task 094: every Stored File row whose parent is the invoice <paramref name="invoiceId"/>, as the store's rules read them
    /// (whatever their channel: an upload, a Submit Invoice copy or a from-email part). At most <paramref name="max"/>; a fault throws.
    /// With <paramref name="purpose"/>, only the rows of that purpose, filtered server-side (task 123 fix round 1: the commit gate reads the
    /// invoice's Invoice PDF rows apart from the capped read of every row, so other rows can never crowd them out of it).
    /// </summary>
    internal async Task<IReadOnlyList<StoredFileRow>> ReadRowsForInvoiceAsync(
        Guid invoiceId, int max, CancellationToken ct, StoredFilePurpose? purpose = null)
    {
        var query = new QueryExpression(StoredFileSchema.Entity) { ColumnSet = await ReadColumnsAsync(ct).ConfigureAwait(false), TopCount = max };
        query.Criteria.AddCondition(StoredFileSchema.InvoiceTable, ConditionOperator.Equal, invoiceId);
        if (purpose is { } only)
        {
            query.Criteria.AddCondition(StoredFileSchema.Purpose, ConditionOperator.Equal, (int)only);
        }

        var rows = await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
        return rows.Entities.Select(e => StoredFileRow.From(e, _blobs.TenantId)).ToList();
    }

    /// <summary>
    /// ebilling-r1 task 093 fix round 1 (the sibling of <see cref="ReadRowsForInvoiceAsync"/>, filtered as
    /// <see cref="ReadRowsForProcedureVersionAsync"/> is): the rows of the invoice <paramref name="invoiceId"/> a firm may be shown, filtered
    /// SERVER-SIDE: parent = the invoice, purpose Invoice PDF, <c>sprk_firmvisible</c> true, Servable, and no source document or source
    /// communication. At most <paramref name="max"/>; a fault throws. The caller re-checks every row
    /// (<c>ExternalInvoiceSubmissionAuthorizationFilter.IsFirmFile</c>), so a query that lost a filter cannot widen the set.
    /// </summary>
    /// <remarks>Component Justification (CLAUDE.md §11): (1) Existing — <see cref="ReadRowsForInvoiceAsync"/> reads every row of the invoice.
    /// (2) Extension — filtering that read would change the answer its other callers (the internal file list and the submission commit gate)
    /// need, which is every row. (3) Cost of doing nothing — the firm routes cap the rows they read, so an invoice with many internal files
    /// would answer the firm's own PDF with a lasting 503.</remarks>
    internal async Task<IReadOnlyList<StoredFileRow>> ReadFirmVisibleRowsForInvoiceAsync(Guid invoiceId, int max, CancellationToken ct)
    {
        var query = new QueryExpression(StoredFileSchema.Entity) { ColumnSet = await ReadColumnsAsync(ct).ConfigureAwait(false), TopCount = max };
        query.Criteria.AddCondition(StoredFileSchema.InvoiceTable, ConditionOperator.Equal, invoiceId);
        query.Criteria.AddCondition(StoredFileSchema.Purpose, ConditionOperator.Equal, (int)StoredFilePurpose.InvoicePdf);
        query.Criteria.AddCondition(StoredFileSchema.FirmVisible, ConditionOperator.Equal, true);
        query.Criteria.AddCondition(StoredFileSchema.Status, ConditionOperator.Equal, (int)StoredFileStatus.Servable);
        query.Criteria.AddCondition(StoredFileSchema.SourceDocument, ConditionOperator.Null);
        query.Criteria.AddCondition(StoredFileSchema.SourceCommunication, ConditionOperator.Null);
        var rows = await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
        return rows.Entities.Select(e => StoredFileRow.From(e, _blobs.TenantId)).ToList();
    }

    /// <summary>The most Servable rows of one Procedure Version a read takes (task 116). A version holds one Servable source file.</summary>
    internal const int MaxRowsPerProcedureVersion = 100;

    /// <summary>
    /// ebilling-r1 task 116 (the sibling of <see cref="ReadRowsForInvoiceAsync"/>): the SERVABLE Stored File rows of <paramref name="purpose"/>
    /// whose parent is the Procedure Version <paramref name="procedureVersionId"/>, at most <see cref="MaxRowsPerProcedureVersion"/> (fix round 1:
    /// Removed history is not read, so it cannot crowd a Servable row out of the page). A read that reports more rows than it returned throws
    /// rather than answer with a partial set. The parent, purpose and status are re-checked on each row, so a query that lost a filter cannot
    /// return another version's file. A fault throws.
    /// </summary>
    /// <remarks>Component Justification (CLAUDE.md §11): (1) Existing — <c>ProcedureService.CountServableSourceFilesAsync</c> and
    /// <c>RuleSetService.LoadServableSourceFilesAsync</c> ask the same question (at most two rows, for "exactly one"). (2) Extension — they are not
    /// rewired onto this method: neither service holds the file store (a new constructor dependency on both, and on every test that builds them),
    /// and they need the "exactly one" answer, not the rows. (3) Cost of doing nothing — the replace needs the rows with their row versions to
    /// withdraw them conditionally; the other two return none.</remarks>
    internal async Task<IReadOnlyList<StoredFileRow>> ReadRowsForProcedureVersionAsync(Guid procedureVersionId, StoredFilePurpose purpose, CancellationToken ct)
    {
        var query = new QueryExpression(StoredFileSchema.Entity) { ColumnSet = await ReadColumnsAsync(ct).ConfigureAwait(false), TopCount = MaxRowsPerProcedureVersion };
        query.Criteria.AddCondition(StoredFileSchema.ProcedureVersionTable, ConditionOperator.Equal, procedureVersionId);
        query.Criteria.AddCondition(StoredFileSchema.Purpose, ConditionOperator.Equal, (int)purpose);
        query.Criteria.AddCondition(StoredFileSchema.Status, ConditionOperator.Equal, (int)StoredFileStatus.Servable);
        var rows = await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
        if (rows.MoreRecords)
        {
            throw new InvalidOperationException(
                $"Procedure Version {procedureVersionId} has more than {MaxRowsPerProcedureVersion} servable files; the set was not read whole.");
        }

        return rows.Entities
            .Select(e => StoredFileRow.From(e, _blobs.TenantId))
            .Where(r => r.Purpose == purpose && r.Status == StoredFileStatus.Servable
                && r.Parent is { Kind: StoredFileParentKind.ProcedureVersion } p && p.Id == procedureVersionId)
            .ToList();
    }

    /// <summary>
    /// ebilling-r1 task 116 (procedure-and-file-model 3.2 "one file per version", 4.2 write-once): a caller's upload that REPLACES the parent's
    /// Servable file(s) of <paramref name="purpose"/>. The parent must be a Procedure Version. In this order: the Servable rows of the parent
    /// are read; the new file goes through <see cref="UploadForCallerAsync"/> (step 0, Write on the parent, owner, stage, row, flip) and is
    /// Servable FIRST; only then is every earlier Servable row set Removed (<see cref="WithdrawRowsAsync"/>, under the row version that was
    /// read). A refused upload, or one whose flip failed, returns its refusal and leaves the earlier rows untouched (still Servable). When the
    /// withdraw of an earlier row fails, the NEW row is withdrawn (best effort) so the earlier file stays the version's one Servable file, and
    /// the fault is rethrown. Blobs are never deleted here (write-once; the reconcile job owns orphans).
    /// <para>Fix round 1: once the new row is Servable, <paramref name="parentStillAccepts"/> (when given) is asked BEFORE the earlier rows are
    /// withdrawn. It re-reads the parent (for a Procedure Version: still a Draft, and its drafted state reset if a run marked it meanwhile);
    /// false withdraws the new row and refuses <see cref="StoredFileRefusal.ParentNoLongerAccepts"/>, leaving the earlier file as it was; a
    /// fault is handled as a failed withdraw. Everything after the new row is Servable (the check, the withdraw and the rollback) runs on
    /// <see cref="CancellationToken.None"/>: a cancelled request must not stop between the two and leave two Servable files.</para>
    /// </summary>
    /// <remarks>Component Justification (CLAUDE.md §11): (1) Existing — <see cref="UploadForCallerAsync"/> creates; <see cref="WithdrawForUndoAsync"/>
    /// withdraws. (2) Extension — this composes the two with one shared withdraw; no new type or service. (3) Cost of doing nothing — a second upload
    /// would leave two Servable source files, and drafting and publish refuse a version without exactly one (422 / 400).</remarks>
    public async Task<StoredFileCreateResult> ReplaceForCallerAsync(
        ClaimsPrincipal user, string? callerBearerToken, StoredFilePurpose purpose, StoredFileParent parent, string name,
        string contentType, Stream content, CancellationToken ct, Func<CancellationToken, Task<bool>>? parentStillAccepts = null)
    {
        if (parent.Kind != StoredFileParentKind.ProcedureVersion)
        {
            return StoredFileCreateResult.Refused(StoredFileRefusal.InvalidRequest);
        }

        var earlier = await ReadRowsForProcedureVersionAsync(parent.Id, purpose, ct).ConfigureAwait(false);
        var created = await UploadForCallerAsync(user, callerBearerToken, purpose, parent, name, contentType, content, ct).ConfigureAwait(false);
        if (!created.IsCreated)
        {
            return created;
        }

        var replaced = earlier.Where(r => r.FileId != created.FileId).ToList();
        try
        {
            if (parentStillAccepts is not null && !await parentStillAccepts(CancellationToken.None).ConfigureAwait(false))
            {
                _logger.LogWarning("Stored file {FileId}: {ParentTable} {ParentId} no longer accepts a file; the new file is withdrawn ({Code})",
                    created.FileId, parent.Table, parent.Id, StoredFileRefusal.ParentNoLongerAccepts);
                await WithdrawNewRowAsync(created.FileId!.Value, "a parent that no longer accepts it").ConfigureAwait(false);
                return StoredFileCreateResult.Refused(StoredFileRefusal.ParentNoLongerAccepts);
            }

            await WithdrawRowsAsync(replaced, "its replacement", CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception withdrawFault)
        {
            _logger.LogError(withdrawFault, "Stored file {FileId}: the earlier file(s) of {ParentTable} {ParentId} could not be withdrawn; withdrawing the new file",
                created.FileId, parent.Table, parent.Id);
            try
            {
                await WithdrawNewRowAsync(created.FileId!.Value, "a failed replace").ConfigureAwait(false);
            }
            catch (Exception rollbackFault)
            {
                _logger.LogError(rollbackFault, "Stored file {FileId}: the new file could not be withdrawn either; {ParentTable} {ParentId} may hold two Servable files",
                    created.FileId, parent.Table, parent.Id);
            }

            throw;
        }

        if (replaced.Count > 0)
        {
            _logger.LogInformation("Stored file {FileId} replaced {Count} earlier file(s) of {ParentTable} {ParentId}", created.FileId, replaced.Count, parent.Table, parent.Id);
        }

        return created;
    }

    /// <summary>The replace's rollback of its own new row: re-read (for its row version) and withdrawn, on <see cref="CancellationToken.None"/>.</summary>
    private async Task WithdrawNewRowAsync(Guid fileId, string why)
    {
        if (await ReadRowAsync(fileId, CancellationToken.None).ConfigureAwait(false) is { } row)
        {
            await WithdrawRowsAsync([row], why, CancellationToken.None).ConfigureAwait(false);
        }
    }

    /// <summary>The most copies <see cref="CountCopiesOfDocumentAsync"/> counts; any count above zero refuses a delete.</summary>
    internal const int CopyCountCap = 5000;

    /// <summary>
    /// ebilling-r1 task 094 (ontology-r1 088 gate F1; procedure-and-file-model 5.2): how many Stored Files, active or not, name
    /// <paramref name="documentId"/> as their source document (<c>sprk_sourcedocument</c>, Delete = Restrict), up to
    /// <see cref="CopyCountCap"/>. App-only, ids never returned. Static: the Dataverse document delete route calls it without a
    /// request's store. A fault throws (the caller refuses the delete; fail closed).
    /// </summary>
    internal static async Task<int> CountCopiesOfDocumentAsync(IGenericEntityService entities, Guid documentId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(entities);
        var query = new QueryExpression(StoredFileSchema.Entity) { ColumnSet = new ColumnSet(StoredFileSchema.IdColumn), TopCount = CopyCountCap };
        query.Criteria.AddCondition(StoredFileSchema.SourceDocument, ConditionOperator.Equal, documentId);
        var rows = await entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
        return rows.Entities.Count;
    }

    /// <summary>The SHA-256 the stage wrote to the blob's metadata, when it is 64 lower-case hex characters.</summary>
    private static string? StagedSha256Of(Infrastructure.Storage.BlobPropertiesInfo properties) =>
        properties.Metadata.TryGetValue(StoredFileBlobs.MetadataSha256, out var sha) && StoredFileRowSpec.IsSha256Hex(sha) ? sha : null;

    /// <summary>
    /// The verdict-gated, hash-checked read shared by <see cref="OpenForProcessingAsync"/> (hash from the row) and
    /// <see cref="OpenStagedForProcessingAsync"/> (hash from the staged blob's metadata). The bytes are read pinned to the ETag whose
    /// verdict was read; a change since then is Pending.
    /// </summary>
    private async Task<StoredFileProcessingRead> ReadVerifiedAsync(
        Guid fileId, string container, string blobPath, Func<Infrastructure.Storage.BlobPropertiesInfo, string?> expectedSha256,
        string? contentType, CancellationToken ct)
    {
        var scan = await _blobs.GetScanStateAsync(container, blobPath, ct).ConfigureAwait(false);
        switch (scan)
        {
            case null:
                return new StoredFileProcessingRead(StoredFileProcessingOutcome.Missing);
            case { State: StoredFileScanState.Malicious }:
                return new StoredFileProcessingRead(StoredFileProcessingOutcome.Malicious);
            case { State: StoredFileScanState.Pending }:
                return new StoredFileProcessingRead(StoredFileProcessingOutcome.Pending);
        }

        var expected = expectedSha256(scan.Value.Properties);
        if (expected is null)
        {
            _logger.LogWarning("Stored file {FileId}: no SHA-256 to check the bytes against; not processed ({Code})", fileId, StoredFileRefusal.HashMismatch);
            return new StoredFileProcessingRead(StoredFileProcessingOutcome.Missing);
        }

        BinaryData? bytes;
        try
        {
            bytes = await _blobs.ReadAllAsync(container, blobPath, scan.Value.Properties.ETag, ct).ConfigureAwait(false);
        }
        catch (RequestFailedException ex) when (ex.Status == StatusCodes.Status412PreconditionFailed)
        {
            // Changed since its verdict was read: the new content has no verdict yet.
            return new StoredFileProcessingRead(StoredFileProcessingOutcome.Pending);
        }

        if (bytes is null)
        {
            return new StoredFileProcessingRead(StoredFileProcessingOutcome.Missing);
        }

        var sha = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes.ToMemory().Span));
        if (!string.Equals(sha, expected, StringComparison.Ordinal))
        {
            _logger.LogWarning("Stored file {FileId}: the blob's bytes do not match the recorded SHA-256; not processed ({Code})", fileId, StoredFileRefusal.HashMismatch);
            return new StoredFileProcessingRead(StoredFileProcessingOutcome.Missing);
        }

        return new StoredFileProcessingRead(StoredFileProcessingOutcome.Ok, bytes, contentType ?? scan.Value.Properties.ContentType);
    }

    /// <summary>Opens the stream of a file <see cref="JudgeServableAsync"/> decided to serve, pinned to the version it judged.</summary>
    internal Task<Stream?> OpenServableAsync(StoredFileServable file, CancellationToken ct) =>
        _blobs.OpenReadAsync(file.Container, file.BlobPath, file.ETag, ct);

    // =============================================================================================================================
    // Row reads
    // =============================================================================================================================

    /// <summary>
    /// ebilling-r1 task 151e: the display name of the source email Document <paramref name="documentId"/>, app-only. Called only for a document
    /// the CALLER may Read (the copy rule, <c>StoredFileAccessFilter.DecideRowAsync</c>). <c>null</c> when it has no name or does not exist; a
    /// fault throws.
    /// </summary>
    internal async Task<string?> ReadDocumentNameAsync(Guid documentId, CancellationToken ct)
    {
        try
        {
            var entity = await _entities.RetrieveAsync(StoredFileSchema.DocumentTable, documentId, [StoredFileSchema.DocumentName], ct).ConfigureAwait(false);
            return entity.GetAttributeValue<string>(StoredFileSchema.DocumentName);
        }
        catch (Exception ex) when (StoredFileNotFound.Is(ex))
        {
            return null;
        }
    }

    /// <summary>
    /// <paramref name="columns"/> of <c>sprk_storedfile</c> as this environment can answer them: the import batch lookup comes with the data
    /// onboarding schema, which may be applied after the BFF is deployed, and is left out where it is absent (no file has a batch parent there).
    /// Every other column is always asked. A probe that faults answers "present", so the read fails rather than report "no parent".
    /// </summary>
    internal static async Task<string[]> PresentColumnsAsync(LandingColumnProbe probe, string[] columns, CancellationToken ct) =>
        await probe.ExistsAsync(StoredFileSchema.Entity, StoredFileSchema.ImportBatchTable, ct).ConfigureAwait(false)
            ? columns
            : columns.Where(c => c != StoredFileSchema.ImportBatchTable).ToArray();

    private async Task<ColumnSet> ReadColumnsAsync(CancellationToken ct) =>
        new(await PresentColumnsAsync(_columns, StoredFileSchema.ReadColumns, ct).ConfigureAwait(false));

    /// <summary>The row, or <c>null</c> when Dataverse answered not-found. Any other fault throws.</summary>
    internal async Task<StoredFileRow?> ReadRowAsync(Guid fileId, CancellationToken ct)
    {
        if (fileId == Guid.Empty)
        {
            return null;
        }

        var columns = await PresentColumnsAsync(_columns, StoredFileSchema.ReadColumns, ct).ConfigureAwait(false);
        Entity entity;
        try
        {
            entity = await _entities.RetrieveAsync(StoredFileSchema.Entity, fileId, columns, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (StoredFileNotFound.Is(ex))
        {
            return null;
        }

        return StoredFileRow.From(entity, _blobs.TenantId);
    }

    /// <summary>The re-read after a failed create: <c>Known</c> is false when the read itself faulted (the row may exist).</summary>
    private async Task<(bool Known, StoredFileRow? Row)> TryReadRowAsync(Guid fileId, CancellationToken ct)
    {
        try
        {
            return (true, await ReadRowAsync(fileId, ct).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Stored file {FileId}: the row could not be re-read after a failed create", fileId);
            return (false, null);
        }
    }

    /// <summary>The row's path parses for this tenant, names the row's own parent and file id, and the row has a container.</summary>
    private bool PathIsOwn(StoredFileRow row) =>
        row.Parent is { } parent
        && row.Container is not null
        && StoredFileBlobName.TryParseForTenant(row.BlobPath, _blobs.TenantId, out var pathParent, out var pathFile)
        && pathParent == parent
        && pathFile == row.FileId;

    private StoredFileFlipResult Definitive(Guid fileId, string code)
    {
        _logger.LogWarning("Stored file {FileId} not flipped: {Code}", fileId, code);
        return new StoredFileFlipResult(StoredFileFlipOutcome.Definitive, code);
    }

    private StoredFileDownloadDecision LogMalicious(Guid fileId)
    {
        _logger.LogWarning("Stored file {FileId} download refused: the scan verdict is Malicious", fileId);
        return StoredFileDownloadDecision.NotFound;
    }
}

/// <summary>A Stored File row as the store's rules read it.</summary>
internal sealed record StoredFileRow
{
    public required Guid FileId { get; init; }

    /// <summary>The display name (<c>sprk_name</c>). Shown in the invoice file list and on a Procedure Version (task 196, <c>GET /procedures/{id}</c>); never logged.</summary>
    public string? Name { get; init; }

    /// <summary>The recorded size in bytes (<c>sprk_sizebytes</c>), when set.</summary>
    public int? SizeBytes { get; init; }

    /// <summary>The purpose, or <c>null</c> for an unknown value.</summary>
    public StoredFilePurpose? Purpose { get; init; }

    /// <summary><c>sprk_firmvisible</c> is exactly true (ebilling-r1 task 093: the firm route serves only such a file; unset is false).</summary>
    public bool FirmVisible { get; init; }

    public StoredFileStatus? Status { get; init; }

    /// <summary>The ONE parent lookup set, when exactly one is set and it is the purpose's kind; <c>null</c> otherwise.</summary>
    public StoredFileParent? Parent { get; init; }

    /// <summary>True when no parent lookup is set at all (every parent was deleted: RemoveLink).</summary>
    public bool NoParentLookups { get; init; }

    public Guid? SourceDocumentId { get; init; }

    /// <summary>The <c>sprk_sourcecommunication</c> lookup (a copy of an email attachment).</summary>
    public Guid? SourceCommunicationId { get; init; }

    public string? Sha256 { get; init; }

    public string? ContentType { get; init; }

    public string? BlobPath { get; init; }

    /// <summary>The purpose's container, or <c>null</c> for an unknown purpose.</summary>
    public string? Container { get; init; }

    /// <summary>The row version for <c>IfRowVersionMatches</c>.</summary>
    public string? RowVersion { get; init; }

    public DateTime? CreatedOn { get; init; }

    public static StoredFileRow From(Entity entity, Guid tenantId)
    {
        ArgumentNullException.ThrowIfNull(entity);
        StoredFilePurpose? purpose = entity.GetAttributeValue<OptionSetValue>(StoredFileSchema.Purpose) is { } p && StoredFileSchema.IsKnownPurpose(p.Value)
            ? (StoredFilePurpose)p.Value
            : null;
        StoredFileStatus? status = entity.GetAttributeValue<OptionSetValue>(StoredFileSchema.Status) is { } s && Enum.IsDefined(typeof(StoredFileStatus), s.Value)
            ? (StoredFileStatus)s.Value
            : null;

        var setParents = StoredFileSchema.ParentLookups
            .Select(column => (column, reference: entity.GetAttributeValue<EntityReference>(column)))
            .Where(x => x.reference is not null && x.reference.Id != Guid.Empty)
            .ToList();

        StoredFileParent? parent = null;
        if (purpose is { } knownPurpose && setParents.Count == 1
            && StoredFileSchema.TryKindOfTable(setParents[0].column, out var kind)
            && kind == StoredFileSchema.ParentKindOf(knownPurpose))
        {
            parent = new StoredFileParent(kind, setParents[0].reference!.Id);
        }

        var rowVersion = entity.RowVersion;
        if (string.IsNullOrEmpty(rowVersion) && entity.Attributes.TryGetValue(StoredFileSchema.VersionNumber, out var raw) && raw is long number)
        {
            rowVersion = number.ToString(CultureInfo.InvariantCulture);
        }

        return new StoredFileRow
        {
            FileId = entity.Id,
            Name = entity.GetAttributeValue<string>(StoredFileSchema.Name),
            SizeBytes = entity.GetAttributeValue<int?>(StoredFileSchema.SizeBytes),
            Purpose = purpose,
            FirmVisible = entity.GetAttributeValue<bool?>(StoredFileSchema.FirmVisible) == true,
            Status = status,
            Parent = parent,
            NoParentLookups = setParents.Count == 0,
            SourceDocumentId = entity.GetAttributeValue<EntityReference>(StoredFileSchema.SourceDocument)?.Id,
            SourceCommunicationId = entity.GetAttributeValue<EntityReference>(StoredFileSchema.SourceCommunication)?.Id,
            Sha256 = entity.GetAttributeValue<string>(StoredFileSchema.Sha256),
            ContentType = entity.GetAttributeValue<string>(StoredFileSchema.ContentType),
            BlobPath = entity.GetAttributeValue<string>(StoredFileSchema.BlobPath),
            Container = purpose is { } c ? StoredFileSchema.ContainerOf(c) : null,
            RowVersion = rowVersion,
            CreatedOn = entity.GetAttributeValue<DateTime?>(StoredFileSchema.CreatedOn),
        };
    }
}

/// <summary>A file the download rule decided to serve: what the handler opens and what the audit event records.</summary>
/// <param name="Scan">The verdict it was served on: <see cref="StoredFileScanState.Clean"/>, or <see cref="StoredFileScanState.NotScanned"/>
/// when scanning is off (ebilling-r1 task 093: the firm list tells the two apart).</param>
public sealed record StoredFileServable(
    Guid FileId, StoredFileParent Parent, string Container, string BlobPath, ETag ETag, string? ContentType, Guid CallerSystemUserId,
    StoredFileScanState Scan);

/// <summary>The download rule's answer.</summary>
public sealed record StoredFileDownloadDecision
{
    private StoredFileDownloadDecision(StoredFileDownloadOutcome outcome, string? reasonCode = null, StoredFileServable? file = null)
    {
        Outcome = outcome;
        ReasonCode = reasonCode;
        File = file;
    }

    public StoredFileDownloadOutcome Outcome { get; }

    /// <summary>The 403 reason code (step 0 only).</summary>
    public string? ReasonCode { get; }

    /// <summary>The file to serve (on <see cref="StoredFileDownloadOutcome.Serve"/> only).</summary>
    public StoredFileServable? File { get; }

    public static readonly StoredFileDownloadDecision NotFound = new(StoredFileDownloadOutcome.NotFound);
    public static readonly StoredFileDownloadDecision ScanPending = new(StoredFileDownloadOutcome.ScanPending);
    public static readonly StoredFileDownloadDecision Unavailable = new(StoredFileDownloadOutcome.Unavailable);

    public static StoredFileDownloadDecision Forbidden(string reasonCode) => new(StoredFileDownloadOutcome.Forbidden, reasonCode);

    public static StoredFileDownloadDecision Serve(StoredFileServable file) =>
        new(StoredFileDownloadOutcome.Serve, file: file ?? throw new ArgumentNullException(nameof(file)));
}

/// <summary>What the download answers.</summary>
public enum StoredFileDownloadOutcome
{
    /// <summary>200 with the bytes.</summary>
    Serve,

    /// <summary>403: step 0 refused the caller.</summary>
    Forbidden,

    /// <summary>The uniform 404.</summary>
    NotFound,

    /// <summary>409 <c>file_scan_pending</c>.</summary>
    ScanPending,

    /// <summary>503 <c>file_store_unavailable</c>.</summary>
    Unavailable,
}

/// <summary>
/// The download audit event (section 4.3, O-29): ONE structured log event per served file, written before the first byte, with ids
/// only. No Dataverse audit row. Shared with 093's firm route (route kind <c>firm</c>; caller kind <c>contact</c> for a CIAM contact,
/// <c>systemuser</c> for a licensed user).
/// </summary>
public static class StoredFileAudit
{
    /// <summary>The event's fixed id.</summary>
    public static readonly EventId Downloaded = new(9090, "StoredFileDownloaded");

    /// <summary>The internal route's kind.</summary>
    public const string RouteInternal = "internal";

    /// <summary>The firm route's kind (093).</summary>
    public const string RouteFirm = "firm";

    /// <summary>A systemuser caller (internal route; a licensed user on the firm route, 093).</summary>
    public const string CallerSystemUser = "systemuser";

    /// <summary>A contact caller (firm route, 093).</summary>
    public const string CallerContact = "contact";

    /// <summary>Writes the event.</summary>
    public static void LogDownloaded(
        ILogger logger, Guid fileId, string parentTable, Guid parentId, string callerKind, Guid callerId, string routeKind)
    {
        ArgumentNullException.ThrowIfNull(logger);
        logger.LogInformation(
            Downloaded,
            "StoredFileDownloaded file {FileId} parent {ParentTable} {ParentId} caller {CallerKind} {CallerId} route {RouteKind}",
            fileId, parentTable, parentId, callerKind, callerId, routeKind);
    }
}
