using System.Data;
using System.Globalization;
using System.Text.Json;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Rules.Bundles;
using Spaarke.Rules.Canonical;
using Spaarke.Rules.Model;
using Spaarke.Rules.Validation;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Finance;
using Sprk.Bff.Api.Services.Finance.Files;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;
using Sprk.Bff.Api.Services.Rules.Release;
using Sprk.Bff.Api.Services.Signals;

namespace Sprk.Bff.Api.Services.Rules.Store;

/// <summary>A release import: the two files as uploaded, the optional effective date, and who approves it.</summary>
/// <param name="Bundle">The release bundle (<c>bundle.json</c>) as uploaded; it is canonicalised (RFC 8785) before anything is checked, so a reformatted file of the same content is the same bundle.</param>
/// <param name="Manifest">The release manifest (<c>manifest.json</c>) as uploaded.</param>
/// <param name="EffectiveFrom">The release's effective date, <c>uuuu-MM-dd</c>; null leaves <c>sprk_effectivefrom</c> empty (the manifest carries none, task 212).</param>
/// <param name="ActingSystemUserId">The approving administrator's systemuser: the acting user of the stored files and the row's <c>sprk_appliedby</c> (an app-only file create is refused).</param>
/// <param name="CallerObjectId">The approving administrator's Entra object id (the owner question of the release row).</param>
public sealed record ReleaseImportRequest(
    ReadOnlyMemory<byte> Bundle, ReadOnlyMemory<byte> Manifest, string? EffectiveFrom, Guid ActingSystemUserId, Guid? CallerObjectId);

/// <summary>How an import ended.</summary>
public enum ReleaseImportOutcome
{
    /// <summary>The release was imported and is now the applied one.</summary>
    Applied,

    /// <summary>The same release (same id and content hash) was already the applied one: nothing was written.</summary>
    AlreadyApplied,

    /// <summary>The release is stored but its files have not finished the malware scan, so it is not applied yet: post the same bundle again later (it resumes).</summary>
    PendingScan,

    /// <summary>Nothing was applied: see <see cref="ReleaseImportResult.ErrorCode"/>.</summary>
    Refused,
}

/// <summary>The stable <c>errorCode</c> of every refusal of <see cref="ReleaseImporter.ImportAsync"/> (ADR-019).</summary>
public static class ReleaseImportErrors
{
    public const string BundleTooLarge = "rules.release.bundle_too_large";
    public const string ManifestInvalid = "rules.release.manifest_invalid";
    public const string EffectiveFromInvalid = "rules.release.effective_from_invalid";
    public const string BundleUnreadable = "rules.release.bundle_unreadable";
    public const string BundleMismatch = "rules.release.bundle_mismatch";
    public const string ContentInvalid = "rules.release.content_invalid";
    public const string ContentConflict = "rules.release.content_conflict";
    public const string Retired = "rules.release.retired";
    public const string Superseded = "rules.release.superseded";
    public const string OwnerUnresolved = "rules.release.owner_unresolved";
    public const string StoreUnavailable = "rules.release.store_unavailable";
    public const string FileStoreNotConfigured = "rules.release.file_store_not_configured";
    public const string FileRefused = "rules.release.file_refused";
    public const string BundleQuarantined = "rules.release.bundle_quarantined";
    public const string StoredBundleInvalid = "rules.release.stored_bundle_invalid";

    /// <summary>
    /// A stored release holds a rule with a domain or a trigger this build does not know, or with a reserved name it does not evaluate
    /// (task 405ad, rule 18a). The whole release is refused: no evaluation runs on it. The detail names the rule and the kind.
    /// </summary>
    public const string UnknownMarker = "rules.release.unknown_marker";

    /// <summary>
    /// uac-r2 K3 (notes/fix-404-k3-held-secure.md), TEMPORARY: the bundle has an UpdateField outcome whose field is a column of the engine
    /// event (a final due date or a base date), whose held change could carry values. Nothing was written. Lifted when 413c brings the
    /// opaque-token storage.
    /// </summary>
    public const string HeldChangeUnsafe = "rules.release.held_change_unsafe";

    /// <summary>
    /// TEMPORARY (uac-r2 2026-12-23, task 405i): the bundle holds two versions of one cycle rule. Nothing was written. Lifted when task 405aa decides
    /// which version governs when one of them cannot be dated.
    /// </summary>
    public const string CycleRuleVersions = "rules.release.cycle_rule_versions";

    /// <summary>Another request changed the release row between this request's read and its publish, and the row is not Published: nothing was written; post the same bundle again.</summary>
    public const string ConcurrentChange = "rules.release.concurrent_change";
}

/// <summary>The answer of an import.</summary>
public sealed record ReleaseImportResult
{
    public required ReleaseImportOutcome Outcome { get; init; }

    public string? ReleaseId { get; init; }

    public string? VersionLabel { get; init; }

    public string? ContentHash { get; init; }

    public Guid? RuleSetId { get; init; }

    public Guid? BundleFileId { get; init; }

    public DateTime? AppliedOn { get; init; }

    /// <summary>How many <see cref="IReleaseImportedHandler"/>s failed after the apply (the release is applied regardless; post the same bundle again to retry them).</summary>
    public int HandlerFailures { get; init; }

    /// <summary>The validator's findings when the release is not refused, one entry per code and severity (task 405t); empty when there are none.</summary>
    public IReadOnlyList<ReleaseImportFinding> Findings { get; init; } = [];

    /// <summary>The refusal's stable code (<see cref="ReleaseImportErrors"/>); null unless <see cref="ReleaseImportOutcome.Refused"/>.</summary>
    public string? ErrorCode { get; init; }

    /// <summary>The refusal's reason, safe to show an administrator (a manifest or content problem; never rule text beyond a file path and pointer).</summary>
    public string? Detail { get; init; }

    /// <summary>Set with <see cref="ReleaseImportErrors.OwnerUnresolved"/> when the release row's owner resolver refused.</summary>
    public RecordOwnerResolution? OwnerRefusal { get; init; }

    public static ReleaseImportResult Refused(string errorCode, string? detail = null, RecordOwnerResolution? owner = null) =>
        new() { Outcome = ReleaseImportOutcome.Refused, ErrorCode = errorCode, Detail = detail, OwnerRefusal = owner };
}

/// <summary>
/// Imports a rules release (spaarke-rules-engine-r1 task 210, FR-13): checks the bundle against its manifest, stores both files in the
/// file store, writes the release's <c>sprk_ruleset</c> row (scope Official, domain Docketing, release id, version label, content hash,
/// schema version) and marks the release applied for the environment.
/// </summary>
/// <remarks>
/// <para><b>Integrity.</b> The bundle is unsigned, so the RFC 8785 content hash is the only integrity check (K-4a-1): the uploaded bundle
/// is canonicalised and <c>ReleaseManifest.FindBundleMismatch</c> (size, hash, and the manifest's claims about the bundle) must accept
/// the canonical bytes, else 422 and nothing is written. Canonicalising first makes a reformatted copy of the same content (a pretty-printed
/// file, as a formatter leaves a committed bundle) the same bundle; the stored bytes are the canonical ones, so the load checks the same
/// way. The manifest's calendar list is never read: calendars come from the bundle.</para>
/// <para><b>Content (task 405t).</b> Every import is judged by the validator that save and publish use
/// (<see cref="ContentReleaseValidator.CheckRelease"/>), at the publish stage, over the rule text in the bundle, with the server's own
/// UpdateField list (<see cref="FieldAllowList"/>). One error refuses the whole release and nothing is written. Warnings, and a draft's
/// missing citation (<see cref="DiagnosticCodes.IsDraftCitationFinding"/>), are returned and logged. Loading a stored release does not ask it.</para>
/// <para><b>Repair (uac-r2, 2026-12-22).</b> Posting the applied release again, the same release id with the same content, brings nothing new: it puts
/// files back and runs the after-apply steps. It is judged too, but an error does not refuse it: the errors are returned as findings of severity
/// <c>error</c> and logged. The content is compared by the hash of the posted bytes. A staged release was never applied, so posting it again is
/// judged as an import. The planner still refuses a stored rule by its own check (<see cref="RuleValidator.ServiceStartRefusal"/>).</para>
/// <para><b>Idempotent and resumable.</b> Ids are deterministic (<see cref="ReleaseManifestRow"/>). Order: the row (Draft), the two files,
/// a read-back through <see cref="RuleStore.ReadVerifiedBundleAsync"/> (the load check), then the apply (Published, <c>sprk_appliedon</c>,
/// <c>sprk_appliedby</c>). A release is applied only once it is loadable, so a file still in its malware scan leaves the row Draft
/// (<see cref="ReleaseImportOutcome.PendingScan"/>) and the same request resumes it. The same release again writes nothing; the same
/// release id with other content is refused (409): a release's content never changes.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <c>RateCardImportService</c> imports one workbook into
/// Dataverse rows; none stores a verified bundle. (2) Extension: the stored files go through <c>StoredFileService</c> (extended with the
/// two purposes and parents) and the row through the Official scope of task 302; the verification and apply are new. (3) Cost of doing
/// nothing: no rules release can reach the engine (FR-13).</para>
/// </remarks>
public sealed class ReleaseImporter
{
    /// <summary>The largest bundle an import accepts (the committed bundle is about 0.4 MB).</summary>
    public const int MaxBundleBytes = 32 * 1024 * 1024;

    /// <summary>The largest manifest an import accepts.</summary>
    public const int MaxManifestBytes = 1024 * 1024;

    /// <summary>The longest schema version the <c>sprk_schemaversion</c> column holds (Text 20); the manifest validator has no cap of its own.</summary>
    private const int MaxSchemaVersionLength = 20;

    /// <summary>The longest rule key an answer or a log line shows: the longest a valid key can be (the rule-key pattern).</summary>
    private const int MaxShownRuleKeyLength = 64;

    private const string ContentTypeJson = "application/json";

    private readonly IGenericEntityService _entities;
    private readonly RuleStore _store;
    private readonly StoredFileService _files;
    private readonly IRecordOwnershipResolver _owners;
    private readonly IEnumerable<IReleaseImportedHandler> _handlers;
    private readonly TimeProvider _time;
    private readonly ILogger<ReleaseImporter> _logger;

    public ReleaseImporter(
        IGenericEntityService entities,
        RuleStore store,
        StoredFileService files,
        IRecordOwnershipResolver owners,
        IEnumerable<IReleaseImportedHandler> handlers,
        TimeProvider time,
        ILogger<ReleaseImporter> logger)
    {
        _entities = entities;
        _store = store;
        _files = files;
        _owners = owners;
        _handlers = handlers;
        _time = time;
        _logger = logger;
    }

    public async Task<ReleaseImportResult> ImportAsync(ReleaseImportRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Bundle.Length == 0 || request.Bundle.Length > MaxBundleBytes)
        {
            return ReleaseImportResult.Refused(ReleaseImportErrors.BundleTooLarge, $"The bundle must be 1 to {MaxBundleBytes} bytes.");
        }

        if (request.Manifest.Length == 0 || request.Manifest.Length > MaxManifestBytes)
        {
            return ReleaseImportResult.Refused(ReleaseImportErrors.ManifestInvalid, $"The manifest must be 1 to {MaxManifestBytes} bytes.");
        }

        // The manifest first: the identity and the hash everything else is checked against.
        ReleaseManifest manifest;
        try
        {
            manifest = ReleaseManifest.Parse(request.Manifest);
        }
        catch (ReleaseManifestException ex)
        {
            return ReleaseImportResult.Refused(ReleaseImportErrors.ManifestInvalid, (ex.Pointer + " " + ex.Detail).Trim());
        }

        if (manifest.SchemaVersion is not { Length: > 0 and <= MaxSchemaVersionLength })
        {
            return ReleaseImportResult.Refused(
                ReleaseImportErrors.ManifestInvalid, "The manifest's schemaVersion is 1 to " + MaxSchemaVersionLength + " characters (the sprk_schemaversion column).");
        }

        if (!TryReadEffectiveFrom(request.EffectiveFrom, out var effectiveFrom))
        {
            return ReleaseImportResult.Refused(ReleaseImportErrors.EffectiveFromInvalid, "The effective date is an ISO date, uuuu-MM-dd.");
        }

        // The integrity check: canonical bytes, then the one check the manifest owns (task 201). Nothing is written before it passes.
        byte[] canonical;
        try
        {
            canonical = CanonicalJson.Canonicalize(request.Bundle);
        }
        catch (Exception ex) when (ex is CanonicalJsonException or JsonException)
        {
            return ReleaseImportResult.Refused(ReleaseImportErrors.BundleUnreadable, "The bundle is not canonicalisable JSON (" + ex.GetType().Name + ").");
        }

        if (manifest.FindBundleMismatch(canonical) is { } mismatch)
        {
            _logger.LogWarning("Rules release {ReleaseId}: the bundle does not match its manifest; nothing was written", manifest.ReleaseId);
            return ReleaseImportResult.Refused(ReleaseImportErrors.BundleMismatch, mismatch);
        }

        var load = ReleaseBundleReader.Read(canonical);
        if (load.Content is not { } content)
        {
            _logger.LogWarning("Rules release {ReleaseId}: the bundle does not load ({Problems} problems); nothing was written", manifest.ReleaseId, load.Problems.Count);
            var unread = Judge(canonical, content: null);
            return ReleaseImportResult.Refused(
                ReleaseImportErrors.ContentInvalid,
                RefusalDetail("The bundle does not load; " + CountOf(load.Problems) + " problem(s), " + unread.Headline, load.Problems.Concat(unread.Refusals)));
        }

        // TEMPORARY guard (uac-r2 K3, notes/fix-404-k3-held-secure.md): lifted when 413c brings the opaque-token storage for held changes.
        if (HeldChangeUnsafeRules(content) is { Count: > 0 } unsafeRules)
        {
            _logger.LogWarning("Rules release {ReleaseId}: {Count} rule(s) write an engine-event date by UpdateField; nothing was written ({Code})",
                manifest.ReleaseId, unsafeRules.Count, ReleaseImportErrors.HeldChangeUnsafe);
            return ReleaseImportResult.Refused(
                ReleaseImportErrors.HeldChangeUnsafe,
                "An UpdateField outcome writes a final due date or a base date, which this release of the engine cannot hold safely (rule " +
                string.Join(", ", unsafeRules.Take(5)) + "). Nothing was written.");
        }

        var domain = RuleDomains.PolicyDomainDocketing;
        var ruleSetId = ReleaseManifestRow.RuleSetIdFor(domain, manifest.ReleaseId);
        var bundleFileId = ReleaseManifestRow.BundleFileIdFor(domain, manifest.ReleaseId);
        var manifestFileId = ReleaseManifestRow.ManifestFileIdFor(domain, manifest.ReleaseId);
        var existing = await _store.ReadReleaseRowAsync(ruleSetId, ct).ConfigureAwait(false);

        // What the stored row says about this release id answers before its content is judged.
        if (existing is { ContentHash: null })
        {
            return ReleaseImportResult.Refused(ReleaseImportErrors.StoreUnavailable, "The release row's content hash cannot be read; nothing was changed.");
        }

        if (existing is { IsRetired: true })
        {
            return ReleaseImportResult.Refused(ReleaseImportErrors.Retired, "This release was retired and is never loaded again.");
        }

        // Task 405t: the validator of save and publish. Asked here and not in ReleaseBundleReader, so that a stored release still loads.
        var verdict = Judge(canonical, content);
        var isRepair = existing is { IsPublished: true }
            && string.Equals(existing.ContentHash, ContentHash.OfCanonicalBytes(canonical), StringComparison.Ordinal);
        if (verdict.Refusals.Count > 0 && !isRepair)
        {
            _logger.LogWarning("Rules release {ReleaseId}: {Count} error finding(s) of the validator; nothing was written ({Codes})",
                manifest.ReleaseId, verdict.Refusals.Count, string.Join(", ", verdict.RefusalCodes));
            return ReleaseImportResult.Refused(ReleaseImportErrors.ContentInvalid, RefusalDetail(verdict.Headline, verdict.Refusals));
        }

        // TEMPORARY guard (task 405i): lifted with task 405aa. A repair of the applied release is not refused.
        if (!isRepair && CycleRulesWithTwoVersions(content) is { Count: > 0 } versioned)
        {
            _logger.LogWarning("Rules release {ReleaseId}: {Count} cycle rule(s) with more than one version; nothing was written ({Code})",
                manifest.ReleaseId, versioned.Count, ReleaseImportErrors.CycleRuleVersions);
            return ReleaseImportResult.Refused(
                ReleaseImportErrors.CycleRuleVersions,
                "A release holds one version of each cycle rule for now, and this one holds more (rule " +
                string.Join(", ", versioned.Take(5)) + "). Nothing was written.");
        }

        if (verdict.Errors.Count > 0)
        {
            _logger.LogWarning("Rules release {ReleaseId}: posted again as applied; errors of the validator that do not refuse a repair: {Findings}",
                manifest.ReleaseId, LogText(verdict.Errors));
        }

        if (verdict.Reported.Count > 0)
        {
            _logger.LogWarning("Rules release {ReleaseId}: findings that do not refuse it: {Findings}", manifest.ReleaseId, LogText(verdict.Reported));
        }

        if (existing is not null && !string.Equals(existing.ContentHash, manifest.BundleHash, StringComparison.Ordinal))
        {
            return ReleaseImportResult.Refused(
                ReleaseImportErrors.ContentConflict, "This release id was imported with other content; a release's content never changes. Build a new release id.");
        }

        var result = new ReleaseImportResult
        {
            Outcome = ReleaseImportOutcome.Applied,
            ReleaseId = manifest.ReleaseId,
            VersionLabel = manifest.VersionLabel,
            ContentHash = manifest.BundleHash,
            RuleSetId = ruleSetId,
            BundleFileId = bundleFileId,
            Findings = [.. verdict.Errors, .. verdict.Reported],
        };

        var alreadyPublished = existing is { IsPublished: true };
        if (alreadyPublished)
        {
            // Applied before. It must still be THE applied release: importing never re-applies an older one (a rollback is task 413's).
            var notCurrent = await RefuseUnlessCurrentAsync(ruleSetId, ct).ConfigureAwait(false);
            if (notCurrent is not null)
            {
                return notCurrent;
            }
        }

        // The effective date comes from the request or stays empty, and once a release carries one it never changes. A staged release with
        // none takes the request's at apply; an applied one does not (its date is part of what was applied).
        var dateConflict = EffectiveDateConflict(existing, effectiveFrom, alreadyPublished);
        if (dateConflict is not null)
        {
            return dateConflict;
        }

        // What is already stored for this release decides what is written. A re-post never rewrites files that are in order: with the malware
        // scan on, a rewrite restarts the scan and the release could then never become loadable.
        VerifiedBundle? verified = null;
        var basis = existing; // the row as last read: the publish below is conditional on ITS version
        if (existing is not null)
        {
            var onStore = await _store.ReadVerifiedBundleAsync(existing, ct).ConfigureAwait(false);
            switch (onStore.Outcome)
            {
                case VerifiedBundleOutcome.Ok:
                    verified = onStore;
                    break;
                case VerifiedBundleOutcome.Missing:
                    break; // a row without (all of) its files: they are stored below; the row is not written again
                default:
                    var refused = Unverified(onStore, ruleSetId, result);
                    if (refused is not null)
                    {
                        return refused;
                    }

                    break;
            }
        }

        if (verified is null)
        {
            // Before the first write: a store that cannot stage (not configured, or not this environment's) leaves no row behind.
            if (!await _files.CanStageAsync(ct).ConfigureAwait(false))
            {
                return ReleaseImportResult.Refused(ReleaseImportErrors.FileStoreNotConfigured, "The file store is not configured in this environment.");
            }

            if (existing is null)
            {
                var created = await CreateRowAsync(ruleSetId, manifest, effectiveFrom, request, ct).ConfigureAwait(false);
                if (created is not null)
                {
                    return created;
                }
            }

            var stored = await StoreFileAsync(ruleSetId, bundleFileId, "bundle.json", canonical, request.ActingSystemUserId, ct).ConfigureAwait(false)
                ?? await StoreFileAsync(ruleSetId, manifestFileId, "manifest.json", request.Manifest.ToArray(), request.ActingSystemUserId, ct).ConfigureAwait(false);
            if (stored is not null)
            {
                return stored;
            }

            // The load check, on what was stored: a release is applied only when it is loadable.
            var row = await _store.ReadReleaseRowAsync(ruleSetId, ct).ConfigureAwait(false);
            if (row is null)
            {
                return ReleaseImportResult.Refused(ReleaseImportErrors.StoreUnavailable, "The release row could not be read back; nothing was applied.");
            }

            basis = row;
            var afterStore = await _store.ReadVerifiedBundleAsync(row, ct).ConfigureAwait(false);
            if (afterStore.Outcome != VerifiedBundleOutcome.Ok)
            {
                return Unverified(afterStore, ruleSetId, result)
                    ?? ReleaseImportResult.Refused(ReleaseImportErrors.StoredBundleInvalid, afterStore.Detail);
            }

            verified = afterStore;
        }

        if (alreadyPublished)
        {
            // Applied before, and its files are in order (or were just put back): nothing is applied twice. The handlers still run (they are
            // idempotent), so one that failed last time is retried.
            var failures = await RunHandlersAsync(ruleSetId, manifest, verified.Content!, ct).ConfigureAwait(false);
            return result with { Outcome = ReleaseImportOutcome.AlreadyApplied, AppliedOn = existing!.AppliedOn, HandlerFailures = failures };
        }

        // The publish is an atomic Draft -> Published transition: it is written only while the row is still at the version this request read
        // (optimistic concurrency, as EngineEventWriter's writes). Two requests for the same staged release can both reach here; the one that
        // loses must not rewrite sprk_appliedon (the latest applied-on is THE applied release: a delayed second request would roll the
        // environment back to this release after a later one was applied) and must not run the handlers as a fresh apply.
        if (basis is null || string.IsNullOrWhiteSpace(basis.RowVersion))
        {
            return ReleaseImportResult.Refused(ReleaseImportErrors.StoreUnavailable, "The release row's version cannot be read; nothing was applied.");
        }

        if (basis.IsPublished || basis.IsRetired)
        {
            // The row read for this request was already published (or withdrawn) by another request: no write is attempted.
            return await LostPublishRaceAsync(ruleSetId, manifest, effectiveFrom, result, verified, ct).ConfigureAwait(false);
        }

        var appliedOn = _time.GetUtcNow().UtcDateTime;
        var apply = new Dictionary<string, object>
        {
            ["statecode"] = new OptionSetValue(0),
            ["statuscode"] = new OptionSetValue(RuleSetService.RuleSetPublished),
            [ReleaseManifestRow.AppliedOnColumn] = appliedOn,
            [ReleaseManifestRow.AppliedByColumn] = new EntityReference("systemuser", request.ActingSystemUserId),
        };
        if (existing is not null && existing.EffectiveFrom is null && effectiveFrom is { } adopted)
        {
            apply[RuleStore.EffectiveFromColumn] = adopted; // a resumed import: the row was staged without a date
        }

        try
        {
            await _entities.UpdateIfRowVersionMatchesAsync("sprk_ruleset", ruleSetId, basis.RowVersion, apply, ct).ConfigureAwait(false);
        }
        catch (DBConcurrencyException)
        {
            return await LostPublishRaceAsync(ruleSetId, manifest, effectiveFrom, result, verified, ct).ConfigureAwait(false);
        }

        _logger.LogInformation("Rules release {RuleSetId} applied", ruleSetId);

        var handlerFailures = await RunHandlersAsync(ruleSetId, manifest, verified.Content!, ct).ConfigureAwait(false);
        return result with { AppliedOn = appliedOn, HandlerFailures = handlerFailures };
    }

    /// <summary>
    /// The answer when the publish did not happen because the row changed after this request read it. Nothing is written. The row is read
    /// again: Published (another request applied this same release) is answered as the already-applied branch answers it (same checks: it
    /// must still be THE applied release and carry the requested date; the idempotent handlers run as they do there, with the row's
    /// EXISTING applied-on); any other state is refused with <see cref="ReleaseImportErrors.ConcurrentChange"/>.
    /// </summary>
    private async Task<ReleaseImportResult> LostPublishRaceAsync(
        Guid ruleSetId, ReleaseManifest manifest, DateTime? effectiveFrom, ReleaseImportResult result, VerifiedBundle verified, CancellationToken ct)
    {
        var current = await _store.ReadReleaseRowAsync(ruleSetId, ct).ConfigureAwait(false);
        if (current is null)
        {
            return ReleaseImportResult.Refused(ReleaseImportErrors.StoreUnavailable, "The release row could not be read back; nothing was applied.");
        }

        if (!current.IsPublished)
        {
            _logger.LogWarning("Rules release {RuleSetId} was changed by another request before it could be applied; nothing was written", ruleSetId);
            return ReleaseImportResult.Refused(ReleaseImportErrors.ConcurrentChange, "The release was changed by another request while it was being applied; nothing was written. Post the same bundle again.");
        }

        _logger.LogInformation("Rules release {RuleSetId} was applied by another request; this request wrote nothing", ruleSetId);
        var notCurrent = await RefuseUnlessCurrentAsync(ruleSetId, ct).ConfigureAwait(false)
            ?? EffectiveDateConflict(current, effectiveFrom, alreadyPublished: true);
        if (notCurrent is not null)
        {
            return notCurrent;
        }

        var failures = await RunHandlersAsync(ruleSetId, manifest, verified.Content!, ct).ConfigureAwait(false);
        return result with { Outcome = ReleaseImportOutcome.AlreadyApplied, AppliedOn = current.AppliedOn, HandlerFailures = failures };
    }

    /// <summary>Refused unless <paramref name="ruleSetId"/> is THE applied release: importing never re-applies an older one (a rollback is task 413's). Null when it is.</summary>
    private async Task<ReleaseImportResult?> RefuseUnlessCurrentAsync(Guid ruleSetId, CancellationToken ct)
    {
        var current = await _store.ReadAppliedReleaseAsync(ct).ConfigureAwait(false);
        if (current.State != AppliedReleaseState.Found)
        {
            return ReleaseImportResult.Refused(ReleaseImportErrors.StoreUnavailable, "The applied release cannot be read; nothing was changed.");
        }

        return current.Release!.RuleSetId != ruleSetId
            ? ReleaseImportResult.Refused(
                ReleaseImportErrors.Superseded, "This release was applied before and a later release has been applied since; importing does not re-apply it.")
            : null;
    }

    /// <summary>The refusal when the requested date is not the one the stored release carries (see the call site); null when there is none.</summary>
    private static ReleaseImportResult? EffectiveDateConflict(ReleaseRow? existing, DateTime? effectiveFrom, bool alreadyPublished)
    {
        if (existing is null || effectiveFrom is not { } requested)
        {
            return null;
        }

        var carried = existing.EffectiveFrom?.Date;
        if (carried == requested.Date || (carried is null && !alreadyPublished))
        {
            return null;
        }

        return ReleaseImportResult.Refused(
            ReleaseImportErrors.ContentConflict,
            carried is null
                ? "This release was applied without an effective date; it is not changed by a later import."
                : "This release carries the effective date " + carried.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "; it is not changed by a later import.");
    }

    /// <summary>The answer for a stored release whose files are not (yet) verified: pending scan, quarantined, or not loadable. Null for Ok and Missing.</summary>
    private ReleaseImportResult? Unverified(VerifiedBundle verified, Guid ruleSetId, ReleaseImportResult result)
    {
        switch (verified.Outcome)
        {
            case VerifiedBundleOutcome.Ok:
            case VerifiedBundleOutcome.Missing:
                return null;
            case VerifiedBundleOutcome.Pending:
                _logger.LogInformation("Rules release {RuleSetId} is stored; its files have not finished the malware scan, so it is not applied yet", ruleSetId);
                return result with { Outcome = ReleaseImportOutcome.PendingScan };
            case VerifiedBundleOutcome.Quarantined:
                return ReleaseImportResult.Refused(ReleaseImportErrors.BundleQuarantined, verified.Detail);
            default:
                return ReleaseImportResult.Refused(ReleaseImportErrors.StoredBundleInvalid, verified.Detail);
        }
    }

    /// <summary>
    /// Q-700-1 (owner 2026-12-10, uac-r2 conditions): the owner question of a release row. Every release this importer writes is
    /// written with scope Official (<see cref="CreateRowAsync"/>), and an Official release is Spaarke product content: the product
    /// content owner team in the root (<see cref="RecordOwnershipContext.ForOfficialRulesRelease"/>). There is no scope parameter and no
    /// check that the bundle was authored by Spaarke: the route's gate is the Admin app role, and the bundle is unsigned (task-210
    /// known limit K1). <paramref name="callerObjectId"/> is recorded as the approving person; it decides nothing about the owner.
    /// The ONE call site of the Official route for a rule set (<c>OfficialRulesReleaseOwnerCallerGuardTests</c>).
    /// </summary>
    internal static RecordOwnershipContext OwnerQuestionOf(Guid? callerObjectId) =>
        RecordOwnershipContext.ForOfficialRulesRelease("sprk_ruleset") with { RequestedBy = RecordRequester.Of(objectId: callerObjectId) };

    /// <summary>Writes the release row, Draft. Null when it is written (or another request wrote the same one); otherwise the refusal.</summary>
    private async Task<ReleaseImportResult?> CreateRowAsync(
        Guid ruleSetId, ReleaseManifest manifest, DateTime? effectiveFrom, ReleaseImportRequest request, CancellationToken ct)
    {
        // Q-700-1 (owner 2026-12-10): every release written here is scope Official, so it is treated as Spaarke product content, owned
        // by the product content owner team in the root business unit (OwnerQuestionOf); the caller's business unit decides nothing.
        // Nothing checks who authored the bundle (known limit K1, task-210 notes).
        var owner = await _owners.ResolveOwnerAsync(OwnerQuestionOf(request.CallerObjectId), ct).ConfigureAwait(false);
        if (!owner.IsOwned)
        {
            _logger.LogWarning("Rules release {RuleSetId}: no owner resolved ({OwnerCode}); nothing was written", ruleSetId, owner.RefusalCode);
            return ReleaseImportResult.Refused(ReleaseImportErrors.OwnerUnresolved, owner.Reason, owner);
        }

        // sprk_visibletofirms is not written: its column default is No (fail closed), and a rules release is never visible to a firm.
        var row = new Entity("sprk_ruleset", ruleSetId)
        {
            ["sprk_name"] = "Docketing " + manifest.VersionLabel, // the label is at most 50 characters: the name column holds 200
            [RuleDomains.PolicyDomainColumn] = new OptionSetValue(RuleDomains.PolicyDomainDocketing),
            ["sprk_scope"] = new OptionSetValue(ReleaseManifestRow.ScopeOfficial),
            [ReleaseManifestRow.ReleaseIdColumn] = manifest.ReleaseId,
            [ReleaseManifestRow.VersionLabelColumn] = manifest.VersionLabel,
            [ReleaseManifestRow.ContentHashColumn] = manifest.BundleHash,
            [ReleaseManifestRow.SchemaVersionColumn] = manifest.SchemaVersion,
            ["statecode"] = new OptionSetValue(0),
            ["statuscode"] = new OptionSetValue(RuleSetService.RuleSetDraft),
        };
        if (effectiveFrom is { } date)
        {
            row[RuleStore.EffectiveFromColumn] = date;
        }

        owner.ApplyTo(row);
        try
        {
            await _entities.CreateAsync(row, ct).ConfigureAwait(false);
        }
        catch (Exception createFault) when (createFault is not OperationCanceledException)
        {
            // A retry (or a second administrator) of a deterministic id meets the row the first attempt wrote: that is not a failure.
            var again = await _store.ReadReleaseRowAsync(ruleSetId, ct).ConfigureAwait(false);
            if (again is null || !string.Equals(again.ContentHash, manifest.BundleHash, StringComparison.Ordinal))
            {
                throw;
            }
        }

        return null;
    }

    /// <summary>Stores one file under the release row through <see cref="StoredFileService"/> (acting user: the approver). Null when stored.</summary>
    private async Task<ReleaseImportResult?> StoreFileAsync(
        Guid ruleSetId, Guid fileId, string name, byte[] bytes, Guid actingSystemUserId, CancellationToken ct)
    {
        var spec = new StoredFileRowSpec
        {
            FileId = fileId,
            Purpose = StoredFilePurpose.RulesReleaseBundle,
            Parent = new StoredFileParent(StoredFileParentKind.RuleSet, ruleSetId),
            Name = name,
            ContentType = ContentTypeJson,
        };
        await using var content = new MemoryStream(bytes, writable: false);
        var created = await _files.CreateOfficialRulesReleaseFileAsync(spec, content, actingSystemUserId, ct).ConfigureAwait(false);
        if (created.IsCreated)
        {
            return null;
        }

        _logger.LogWarning("Rules release {RuleSetId}: the file {FileId} was refused ({Code})", ruleSetId, fileId, created.RefusalCode);
        return created.RefusalCode switch
        {
            StoredFileRefusal.NotConfigured => ReleaseImportResult.Refused(ReleaseImportErrors.FileStoreNotConfigured, "The file store is not configured in this environment."),
            StoredFileRefusal.OwnerUnresolved => ReleaseImportResult.Refused(
                ReleaseImportErrors.OwnerUnresolved, "The release file could not be given an owner.", RecordOwnerResolution.Refused(created.OwnerRefusalCode ?? StoredFileRefusal.OwnerUnresolved, "no owner could be resolved for the release file")),
            _ => ReleaseImportResult.Refused(ReleaseImportErrors.FileRefused, "The file store refused the release file (" + created.RefusalCode + ")."),
        };
    }

    private async Task<int> RunHandlersAsync(Guid ruleSetId, ReleaseManifest manifest, ReleaseBundleContent content, CancellationToken ct)
    {
        var context = new ReleaseImportedContext(ruleSetId, manifest.ReleaseId, manifest.VersionLabel, manifest.BundleHash, content);
        var failures = 0;
        foreach (var handler in _handlers)
        {
            try
            {
                await handler.HandleAsync(context, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failures++;
                _logger.LogError(ex, "Rules release {RuleSetId}: handler {Handler} failed after the apply ({ExceptionType})", ruleSetId, handler.GetType().Name, ex.GetType().Name);
            }
        }

        return failures;
    }

    /// <summary>
    /// TEMPORARY (uac-r2 K3; lifted when 413c brings the opaque-token storage): the rules (key and version, ids only) with an UpdateField
    /// outcome whose field the allow-list places on the engine event (<see cref="FieldTarget.EngineEvent"/>: the final due date or the base
    /// date), the only fields whose held change <c>UpdateFieldHandler</c> raises. The allow-list's own lookup decides, so the two never drift.
    /// </summary>
    internal static IReadOnlyList<string> HeldChangeUnsafeRules(ReleaseBundleContent content) =>
        content.Rules
            .Where(rule => rule.Document.Outcomes?.Any(o => o is UpdateFieldOutcome update
                && FieldAllowList.Find(update.Field) is { Target: FieldTarget.EngineEvent }) == true)
            .Select(rule => ShownKey(rule.Document.RuleKey) + " v" + rule.Document.Version.ToString(CultureInfo.InvariantCulture))
            .ToList();

    /// <summary>TEMPORARY (task 405i; lifted with task 405aa): the keys of the rules with a cycle that the release holds in more than one version.</summary>
    private static IReadOnlyList<string> CycleRulesWithTwoVersions(ReleaseBundleContent content) =>
        content.Rules
            .GroupBy(rule => rule.Document.RuleKey, StringComparer.Ordinal)
            .Where(versions => versions.Count() > 1 && versions.Any(rule => rule.Document.Cycle is not null))
            .Select(versions => ShownKey(versions.Key))
            .ToList();

    /// <summary>What the validator said about a release.</summary>
    /// <param name="Refusals">Each error that refuses it: code, rule key and version, place, and the code's summary.</param>
    /// <param name="RefusalCodes">The distinct codes of <paramref name="Refusals"/>.</param>
    /// <param name="Errors">The same errors, per code: what a repair of the applied release returns.</param>
    /// <param name="Reported">The findings that never refuse it, per code.</param>
    private sealed record ContentVerdict(
        IReadOnlyList<string> Refusals, IReadOnlyList<string> RefusalCodes, IReadOnlyList<ReleaseImportFinding> Errors, IReadOnlyList<ReleaseImportFinding> Reported)
    {
        /// <summary>How many errors there are and their codes: what a refusal's detail starts with, so a reader that cuts the detail keeps it.</summary>
        internal string Headline => Refusals.Count.ToString(CultureInfo.InvariantCulture) + " validator error(s)"
            + (RefusalCodes.Count > 0 ? ": " + string.Join(", ", RefusalCodes) : string.Empty);
    }

    /// <summary>A refusal's detail: the headline, then the first problems, separated by <c> | </c>.</summary>
    private static string RefusalDetail(string headline, IEnumerable<string> problems) =>
        string.Join(" | ", problems.Take(ReleaseBundleReader.MaxProblems).Prepend(headline));

    /// <summary>The number of the reader's problems; the reader stops listing at its limit.</summary>
    private static string CountOf(IReadOnlyList<string> problems) =>
        problems.Count.ToString(CultureInfo.InvariantCulture) + (problems.Count == ReleaseBundleReader.MaxProblems ? " or more" : string.Empty);

    /// <summary>
    /// Task 405t: asks <see cref="ContentReleaseValidator.CheckRelease"/>, which the content CLI asks too, about the rule text in
    /// <paramref name="bundle"/>. The checks are the validator's: there is no list of codes here. An error refuses the release unless it is a
    /// draft and citation finding. A bundle that did not load has no reference data (<paramref name="content"/> null): its rules are read at the
    /// load stage without any, which gives the code, key and version of each rule that is not a schema v1 rule document.
    /// </summary>
    /// <param name="bundle">The canonical bundle, already accepted by <c>ReleaseManifest.FindBundleMismatch</c> (its artifact paths are unique).</param>
    /// <param name="content">The bundle as the engine loaded it, or null.</param>
    private static ContentVerdict Judge(ReadOnlyMemory<byte> bundle, ReleaseBundleContent? content)
    {
        using var document = JsonDocument.Parse(bundle);
        var artifacts = document.RootElement.GetProperty("artifacts").EnumerateArray()
            .Select(a => (Kind: a.GetProperty("kind").GetString(), Path: a.GetProperty("path").GetString()!, Content: a.GetProperty("content")))
            .ToList();
        var rules = artifacts.Where(a => a.Kind == ReleaseArtifactKinds.Rule).ToList();
        var context = content is null
            ? RuleValidationContext.Empty
            : new RuleValidationContext
            {
                Stage = RuleValidationStage.Publish,
                Catalog = content.Catalog,
                Parameters = content.Parameters,
                Calendars = content.Calendars,
                UpdatableFields = FieldAllowList.Fields.Select(f => f.Key).ToList(),
            };

        // The reader keeps bundle order and loads everything or nothing, so the nth map or rule it loaded is the nth artifact of that kind.
        var maps = content is null
            ? []
            : artifacts.Where(a => a.Kind == ReleaseArtifactKinds.SignalMap).Zip(content.SignalMaps, (a, map) => KeyValuePair.Create(a.Path, map)).ToList();
        var tiers = content is null
            ? []
            : rules.Zip(content.Rules, (a, rule) => (a.Path, rule.Document.Assurance)).ToDictionary(r => r.Path, r => (ContentAssurance?)r.Assurance, StringComparer.Ordinal);
        var versions = rules.ToDictionary(a => a.Path, a => VersionOf(a.Content), StringComparer.Ordinal);

        var report = ContentReleaseValidator.CheckRelease(rules.Select(a => new CatalogSource(a.Path, a.Content.GetRawText())), context, maps);
        var refuses = report.Diagnostics.ToLookup(d =>
            d.Severity == ContentSeverity.Error && !DiagnosticCodes.IsDraftCitationFinding(d.Code, tiers.GetValueOrDefault(d.Source)));
        return new ContentVerdict(
            refuses[true]
                .Select(d => d.Code + (versions.TryGetValue(d.Source, out var version) ? " rule " + ShownKey(d.RuleKey) + version : string.Empty)
                    + " (" + d.Location + "): " + SummaryOf(d.Code))
                .ToList(),
            refuses[true].Select(d => d.Code).Distinct(StringComparer.Ordinal).ToList(),
            FindingsOf(refuses[true], ReleaseImportFinding.ErrorSeverity),
            FindingsOf(refuses[false], ReleaseImportFinding.WarningSeverity));
    }

    /// <summary>One finding per code, with the first rule keys.</summary>
    private static List<ReleaseImportFinding> FindingsOf(IEnumerable<RuleDiagnostic> diagnostics, string severity) =>
        diagnostics.GroupBy(d => d.Code, StringComparer.Ordinal)
            .Select(g => new ReleaseImportFinding(
                g.Key, severity, SummaryOf(g.Key), g.Count(),
                g.Select(d => ShownKey(d.RuleKey)).Where(key => key.Length > 0).Distinct(StringComparer.Ordinal).Take(ReleaseBundleReader.MaxProblems).ToList()))
            .ToList();

    /// <summary>
    /// A rule key as a detail, a finding or a log line shows it: without control and other invisible characters, and at most
    /// <see cref="MaxShownRuleKeyLength"/> characters. The key is text from the bundle.
    /// </summary>
    private static string ShownKey(string ruleKey)
    {
        var shown = string.Concat(ruleKey.Where(c => char.GetUnicodeCategory(c)
            is not (UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator or UnicodeCategory.Surrogate)));
        return shown.Length <= MaxShownRuleKeyLength ? shown : shown[..MaxShownRuleKeyLength] + "...";
    }

    /// <summary>Codes, counts and rule keys only.</summary>
    private static string LogText(IEnumerable<ReleaseImportFinding> findings) =>
        string.Join("; ", findings.Select(f => f.Code + " (" + f.Count.ToString(CultureInfo.InvariantCulture) + ") " + string.Join(", ", f.RuleKeys)));

    /// <summary>The code's one-sentence rule from the catalog; never the finding's message, which can quote content.</summary>
    private static string SummaryOf(string code) => DiagnosticCodes.Find(code)?.Summary ?? string.Empty;

    /// <summary><c> v{version}</c> of a rule as written, also of one that does not load; empty when it states no whole number.</summary>
    private static string VersionOf(JsonElement rule) =>
        rule.ValueKind == JsonValueKind.Object && rule.TryGetProperty("version", out var version) && version.ValueKind == JsonValueKind.Number && version.TryGetInt32(out var number)
            ? " v" + number.ToString(CultureInfo.InvariantCulture)
            : string.Empty;

    private static bool TryReadEffectiveFrom(string? text, out DateTime? date)
    {
        date = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }

        if (!DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
        {
            return false;
        }

        date = new DateTime(parsed.Year, parsed.Month, parsed.Day, 0, 0, 0, DateTimeKind.Utc);
        return true;
    }
}
