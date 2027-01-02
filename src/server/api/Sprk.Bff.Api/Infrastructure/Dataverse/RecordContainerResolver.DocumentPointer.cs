using System.Runtime.ExceptionServices;
using System.Collections.Concurrent;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.SpeAdmin;

namespace Sprk.Bff.Api.Infrastructure.Dataverse;

// ─────────────────────────────────────────────────────────────────────────────────────────────────────────────────
// The document-pointer check — unified-access-control-r2 task 166 r1 (owner round 21 item 1, part b), made the
// INTERIM check of owner round 23 item 1 in task 166 r2, and given its STRICT successor (the derived-container rule
// round 21 decided) behind a flag in task 166 f1.
//
// Same type as RecordContainerResolver.cs, split into its own file by reason-to-change (CLAUDE.md §11.5): this half
// answers "may the BFF follow THIS row's pointer as the application?" and "where does THIS document's file belong?"
// — an identity question (who created the item, who created the row) plus a tenancy / placement question — while the
// main file answers where a record's content is placed. No new type registration: the call sites and the DI
// registration (Program.cs) are unchanged.
// ─────────────────────────────────────────────────────────────────────────────────────────────────────────────────
public sealed partial class RecordContainerResolver
{
    /// <summary>The code every app-only download refusal of an unverifiable document pointer carries.</summary>
    public const string DocumentStorageUnverifiedCode = "document_storage_unverified";

    /// <summary>
    /// The configuration flag that switches the check from the round-23 INTERIM rule to the STRICT derived-container rule
    /// (owner round 21 item 1 (b); task 166 f1). Default <see langword="false"/> = the interim rule. The main session sets
    /// it to <c>true</c> (App Service setting <c>DocumentPointer__StrictDerivedContainer</c>) only after the legacy
    /// migration's <c>-Verify</c> has passed — that gate proves the flip refuses no document the interim rule serves.
    /// </summary>
    public const string StrictDerivedContainerKey = "DocumentPointer:StrictDerivedContainer";

    /// <summary>
    /// The configuration flag that ends the transition of owner round 72 item 1 (task 171, adversarial finding 4): once
    /// <c>scripts/Invoke-DocumentItemIdBoundBackfill.ps1 -Verify</c> has passed, the main session sets it to <c>true</c>
    /// (App Service setting <c>DocumentPointer__ItemIdBoundBackfillComplete</c>) and a row whose field-secured item-id copy
    /// is EMPTY is refused. Default <see langword="false"/>: an empty copy falls back to the rule in force (interim or
    /// strict) exactly as before — a row not yet backfilled is not newly refused. A copy that DIFFERS from the item is
    /// refused in both states.
    /// </summary>
    public const string ItemIdBoundBackfillCompleteKey = "DocumentPointer:ItemIdBoundBackfillComplete";

    /// <summary>
    /// <c>EmailProcessing:DefaultContainerId</c> — the Office save path's last-resort container for content with no
    /// record when the acting user's business unit has none (<c>OfficeService</c>). The derived container of an UNFILED
    /// document whose owner's business unit stamps no container is this one, exactly as that save chose it.
    /// </summary>
    internal const string UnfiledDefaultContainerKey = "EmailProcessing:DefaultContainerId";

    /// <summary>An email attachment is a child document of the email document; its file lives where the email's does.</summary>
    private const string ParentDocumentColumn = "sprk_parentdocument";

    /// <summary>The system column naming the identity that CREATED the row.</summary>
    private const string CreatedByColumn = "createdby";

    /// <summary>
    /// The server-stamped "Created By (Person)" lookup to <c>systemuser</c> (tasks 133 / 146 c1-r1): the person an
    /// APP-created row was made for. Owner round 23: the row's creator is <c>createdby</c> when that is a person, else
    /// this column. Spelled here because task 146's shared constant (<c>Spaarke.Dataverse.RecordCreatorPersonColumn</c>)
    /// is not on this branch — switch to it at integration. Read in its OWN query: on an environment where the child
    /// schema has not been applied the column does not exist, and that must make only THIS answer unverifiable (owner
    /// round 17: a missing creator column is unverifiable), not every pointer check.
    /// </summary>
    internal const string CreatedByPersonColumn = "sprk_createdbyperson";

    /// <summary><c>systemuser.applicationid</c>: set for an application user (an Entra app's Dataverse identity). <c>internal</c> (#2253 fix round 2): <c>InheritedAccessPermission.AccessColumns</c> refuses it to app-only generic writers.</summary>
    internal const string ApplicationIdColumn = ApplicationUserRow.ApplicationIdAttribute;

    /// <summary><c>businessunit.parentbusinessunitid</c> — null on the root business unit only. <c>internal</c> (#2253 fix round 5): <c>InheritedAccessPermission.AccessColumns</c> refuses it to app-only generic writers.</summary>
    internal const string ParentBusinessUnitColumn = "parentbusinessunitid";

    /// <summary>The communication a document belongs to (the archive path's link; every archive writer stamps it).</summary>
    private const string CommunicationEntity = "sprk_communication";

    /// <summary>
    /// How many business units one hierarchy read returns. Business-unit counts are small (tens); one read is cheaper and
    /// race-free compared with walking parent by parent (the <see cref="SpeAdminTenantScope"/> precedent). A hierarchy
    /// that does not fit is unverifiable and refuses.
    /// </summary>
    private const int BusinessUnitHierarchyLimit = 5000;

    /// <summary>
    /// The configuration keys that carry an Entra application (client) id the BFF authenticates AS: its API app
    /// registration, the user-assigned managed identity it uses for app-only Graph and Dataverse, and Dataverse's own
    /// client id. Together they are "the BFF identity" — the <c>createdBy.application.id</c> of an item the BFF uploaded
    /// app-only, and the <c>applicationid</c> of the Dataverse application user that creates rows app-only.
    /// </summary>
    /// <remarks>
    /// An environment whose app-only Graph or Dataverse identity is NOT under one of these keys (for example a
    /// system-assigned managed identity with no client-id setting) cannot recognise the rows and items the BFF made, so
    /// under the interim rule every BFF-created document is refused (fail closed). The deployment guide names the keys
    /// (task 166 f1, verifier item 12).
    /// </remarks>
    internal static readonly string[] BffApplicationIdKeys =
    [
        "AzureAd:ClientId", "API_APP_ID", "Graph:ManagedIdentity:ClientId", "ManagedIdentity:ClientId", "Dataverse:ClientId",
    ];

    /// <summary>The STRICT rule is in force (see <see cref="StrictDerivedContainerKey"/>).</summary>
    private readonly bool _strictDerivedContainer;

    /// <summary>An EMPTY item-id copy refuses (see <see cref="ItemIdBoundBackfillCompleteKey"/>).</summary>
    private readonly bool _itemIdBoundBackfillComplete;

    /// <summary><see cref="UnfiledDefaultContainerKey"/>, when configured.</summary>
    private readonly string? _unfiledDefaultContainerId;

    // Per-SCOPE memo of the two directory reads every interim check repeats (task 166 f1, verifier item 13): the
    // resolver is registered Scoped, so this lives for one request (a bulk download of N documents reads the hierarchy
    // once, not N times) or one job run. Only SUCCESSFUL answers are kept — a faulted read is dropped, so a later call in
    // the same scope asks again; nothing crosses requests, so a change to the directory is seen by the next request.
    private readonly ConcurrentDictionary<string, Task<IReadOnlyList<Guid>>> _claimantsMemo = new(StringComparer.Ordinal);
    private Task<IReadOnlyDictionary<Guid, Guid?>>? _hierarchyMemo;

    /// <summary>The distinct, non-empty GUIDs under <see cref="BffApplicationIdKeys"/>. Empty without configuration.</summary>
    internal static IReadOnlySet<Guid> BffApplicationIdsFrom(Microsoft.Extensions.Configuration.IConfiguration? configuration)
    {
        var ids = new HashSet<Guid>();
        if (configuration is null)
        {
            return ids;
        }

        foreach (var key in BffApplicationIdKeys)
        {
            if (Guid.TryParse(configuration[key], out var id) && id != Guid.Empty)
            {
                ids.Add(id);
            }
        }

        return ids;
    }

    /// <summary><see cref="StrictDerivedContainerKey"/> as a boolean; absent, blank or unparseable = the interim rule.</summary>
    internal static bool StrictDerivedContainerFrom(Microsoft.Extensions.Configuration.IConfiguration? configuration)
        => bool.TryParse(configuration?[StrictDerivedContainerKey], out var strict) && strict;

    /// <summary><see cref="ItemIdBoundBackfillCompleteKey"/> as a boolean; absent, blank or unparseable = the transition.</summary>
    internal static bool ItemIdBoundBackfillCompleteFrom(Microsoft.Extensions.Configuration.IConfiguration? configuration)
        => bool.TryParse(configuration?[ItemIdBoundBackfillCompleteKey], out var complete) && complete;

    /// <summary>
    /// Owner round 72 item 1 (task 171, adversarial finding 4): why the row's item id may NOT be followed because its
    /// field-secured copy (<see cref="Spaarke.Dataverse.DocumentPointerBinding.BoundItemIdColumn"/>) disagrees with the
    /// item about to be read, or <see langword="null"/> when the copy agrees (or is empty during the transition).
    /// </summary>
    /// <remarks>
    /// <c>sprk_graphitemid</c> cannot be field-secured (it is in an alternate key), so any Write holder can re-point it;
    /// the copy can only be written by the BFF. A copy naming a DIFFERENT item means the pointer was changed outside the
    /// BFF — refused under both rules. An EMPTY copy is a row not yet backfilled (or written outside the BFF): refused once
    /// <see cref="ItemIdBoundBackfillCompleteKey"/> is set, otherwise left to the rule in force.
    /// <para>The ONE definition: the pointer check and <c>DocumentContainerRelocator</c> (which must never move — and so
    /// re-bind — a forged pointer) both call it. <paramref name="row"/> must carry the copy column.</para>
    /// </remarks>
    internal string? ItemBindingRefusal(Entity row, string item)
        => Spaarke.Dataverse.DocumentPointerBinding.Compare(
                row.GetAttributeValue<string>(Spaarke.Dataverse.DocumentPointerBinding.BoundItemIdColumn), item) switch
        {
            Spaarke.Dataverse.DocumentPointerBinding.BindingState.Mismatch =>
                "the item id differs from its field-secured copy (sprk_graphitemidbound) — the pointer was changed outside the BFF",
            Spaarke.Dataverse.DocumentPointerBinding.BindingState.Unbound when _itemIdBoundBackfillComplete =>
                "the item id has no field-secured copy (sprk_graphitemidbound is empty) and the backfill is complete",
            _ => null,
        };

    /// <summary>Which rule <see cref="IsDocumentPointerContainerAllowedAsync(Guid, string?, string?, CancellationToken)"/> applies.</summary>
    internal bool StrictDerivedContainerMode => _strictDerivedContainer;

    /// <summary>Is <paramref name="drive"/> the same container id as <paramref name="container"/> (trimmed, ordinal)?</summary>
    internal static bool IsSameContainerId(string? container, string? drive)
        => !string.IsNullOrWhiteSpace(drive) && IsSameContainer(container, drive.Trim());

    /// <summary>
    /// Throws <see cref="SdapProblemException"/> (<see cref="DocumentStorageUnverifiedCode"/>, 409) unless
    /// <see cref="IsDocumentPointerContainerAllowedAsync(Guid, string?, string?, CancellationToken)"/> accepts the
    /// pointer. Call it BEFORE every app-only read that follows a <c>sprk_document</c> row's <c>sprk_graphdriveid</c> /
    /// <c>sprk_graphitemid</c>, with exactly the drive and item that read will use.
    /// </summary>
    public async Task EnsureDocumentPointerContainerAsync(
        Guid documentId, string? pointerDriveId, string? pointerItemId, CancellationToken ct = default)
    {
        if (await IsDocumentPointerContainerAllowedAsync(documentId, pointerDriveId, pointerItemId, ct).ConfigureAwait(false))
        {
            return;
        }

        throw new SdapProblemException(
            code: DocumentStorageUnverifiedCode,
            title: "Document storage could not be verified",
            detail: "This document's file could not be verified as the one its record may use, so it is not served. "
                    + "An administrator must repair the document's storage location.",
            statusCode: 409);
    }

    /// <summary>
    /// May the BFF follow this document row's SharePoint Embedded pointer AS THE APPLICATION?
    /// </summary>
    /// <remarks>
    /// <para><b>The threat.</b> The BFF downloads a document's bytes as the managed identity from the drive and item the
    /// row's <c>sprk_graphdriveid</c> / <c>sprk_graphitemid</c> name. Until the pointer columns are field-secured
    /// (<c>scripts/Set-DocumentPointerFieldSecurity.ps1</c>) any Write holder can re-point a row — and rows forged before
    /// that lock stay forged.</para>
    /// <para><b>Two rules, one flag</b> (<see cref="StrictDerivedContainerKey"/>):</para>
    /// <list type="bullet">
    /// <item><b>STRICT</b> (round 21 item 1 (b), task 166 f1): the pointer's container must be the container DERIVED for
    /// the document's own record (<see cref="DeriveDocumentContainersAsync"/>) and the item must be in it. In force once
    /// the client no longer writes pointers (the pointer-attach route), the pointer columns are locked, and the legacy
    /// migration has moved every misplaced file — the main session flips the flag after the migration's <c>-Verify</c>.
    /// Its residual: a row forged BEFORE the lock that points at another item of the SAME derived container (round 21:
    /// "the check does not stop the write"; the lock does).</item>
    /// <item><b>INTERIM</b> (round 23 item 1, the default): <see cref="IsAllowedUnderInterimRuleAsync"/>.</item>
    /// </list>
    /// </remarks>
    public Task<bool> IsDocumentPointerContainerAllowedAsync(
        Guid documentId, string? pointerDriveId, string? pointerItemId, CancellationToken ct = default)
        => _strictDerivedContainer
            ? IsAllowedUnderStrictRuleAsync(documentId, pointerDriveId, pointerItemId, ct)
            : IsAllowedUnderInterimRuleAsync(documentId, pointerDriveId, pointerItemId, ct);

    /// <summary>
    /// <see cref="IsDocumentPointerContainerAllowedAsync(Guid, string?, string?, CancellationToken)"/> for callers
    /// holding the document id as text (<see cref="DocumentEntity.Id"/>, job payloads). An id that is not a GUID names no
    /// <c>sprk_document</c> row, so its pointer cannot be verified — refused.
    /// </summary>
    public Task<bool> IsDocumentPointerContainerAllowedAsync(
        string? documentId, string? pointerDriveId, string? pointerItemId, CancellationToken ct = default)
    {
        if (!Guid.TryParse(documentId, out var id))
        {
            _logger.LogWarning(
                "[DOCUMENT-POINTER] REFUSED: '{DocumentId}' is not a document id, so the pointer it carries cannot be "
                + "verified (fail closed).", documentId);
            return Task.FromResult(false);
        }

        return IsDocumentPointerContainerAllowedAsync(id, pointerDriveId, pointerItemId, ct);
    }

    /// <summary>
    /// The INTERIM rule — owner round 23 item 1 (task 166 r2), with round 25 item 6's root rule (task 166 f1). Both
    /// halves must hold, and anything that cannot be decided refuses:
    /// </summary>
    /// <remarks>
    /// <list type="number">
    /// <item><b>The ITEM.</b> The drive item's <c>createdBy</c> (read app-only from Graph — the item must exist in THAT
    /// drive) is the row's creator: <c>createdby</c> when that is a person, else <see cref="CreatedByPersonColumn"/>
    /// (compared by Entra object id); or, for a row the BFF itself created, the BFF identity
    /// (<see cref="BffApplicationIdKeys"/>) for an item it uploaded app-only.</item>
    /// <item><b>The CONTAINER.</b> (a) A SECURE record's own container is honoured only for a document that hangs off
    /// that very record (one of its <c>DocumentLinkFields</c>, a related record the resolver resolves to that container,
    /// or its parent document, one level). (b) The communication archive container only on the ARCHIVE PATH: the row is
    /// linked to communication <c>C</c> (<c>sprk_relatedcommunication</c>, which every archive writer stamps) and the
    /// item is one the archive wrote for <c>C</c> (every archive upload is named <c>{C:N}_…</c>). (c) Otherwise a
    /// business unit's container, and only one in the DOCUMENT OWNER's customer subtree: the owner's top-level business
    /// unit (the ancestor directly under the root) and everything beneath it — and for a ROOT-owned row, only a
    /// container the root unit itself stamps (round 25 item 6: no cross-customer re-pointing under Model 1).</item>
    /// </list>
    /// <para><b>Residual exposure until the strict check (recorded by owner round 23):</b> a pointer to ANOTHER
    /// legitimately uploaded item of the same creator, inside the owner's own customer subtree — for a BFF-created row
    /// "the same creator" is the BFF identity.</para>
    /// <para><b>A file the BFF placed (owner round 37 item 3, task 166 f1-v1).</b> When those two halves refuse an item
    /// that the BFF IDENTITY uploaded app-only — a file <c>DocumentContainerRelocator</c> copied into the document's
    /// derived container (the legacy migration and every Make Secure move), whose uploader can never be the row's
    /// person — the interim rule ALSO serves it, but only when the pointer passes the STRICT derived-container test
    /// (<see cref="StrictRefusalAsync"/>: the drive is the container derived for this document and the item is in it).
    /// That disjunct admits nothing the strict rule refuses, so the interim rule is never weaker than the strict rule; its
    /// residual is the strict rule's (a pre-lock forged pointer to another BFF-placed item of the SAME derived container).
    /// Without it every relocated file was refused for app-only download from the migration's <c>-Apply</c> until the
    /// strict flip, and every Make Secure move while the interim rule is in force.</para>
    /// </remarks>
    internal async Task<bool> IsAllowedUnderInterimRuleAsync(
        Guid documentId, string? pointerDriveId, string? pointerItemId, CancellationToken ct = default)
    {
        if (documentId == Guid.Empty || string.IsNullOrWhiteSpace(pointerDriveId) || string.IsNullOrWhiteSpace(pointerItemId))
        {
            return false;
        }

        try
        {
            return await InterimRuleCoreAsync(documentId, pointerDriveId.Trim(), pointerItemId.Trim(), ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "[DOCUMENT-POINTER] REFUSED: document {DocumentId}'s pointer could not be verified (fail closed).", documentId);
            return false;
        }
    }

    /// <summary>
    /// The interim rule's body with FAULTS PROPAGATING: <see langword="false"/> is a refusal, an exception is a check that
    /// could not be made. <see cref="IsAllowedUnderInterimRuleAsync"/> folds both into <see langword="false"/> (the contract
    /// every download caller relies on); <see cref="VerifyDocumentPointerForDeleteAsync"/> tells them apart (R3 ISS-004).
    /// </summary>
    private async Task<bool> InterimRuleCoreAsync(Guid documentId, string drive, string item, CancellationToken ct)
    {
        var row = await _entityService.RetrieveAsync(
            "sprk_document", documentId,
            [CreatedByColumn, OwningBusinessUnitColumn, CrossPathLink.LinkedCommunicationAttribute,
             Spaarke.Dataverse.DocumentPointerBinding.BoundItemIdColumn], ct).ConfigureAwait(false);
        if (row is null)
        {
            return Refuse(documentId, "the document row could not be read");
        }

        // Round 72 item 1: before anything else, the item must be the one the BFF bound to this row.
        if (ItemBindingRefusal(row, item) is { } bindingRefusal)
        {
            return Refuse(documentId, bindingRefusal);
        }

        if (_speFiles is null)
        {
            return Refuse(documentId, "no SharePoint Embedded reader is available to verify the item");
        }

        var creator = await _speFiles.GetItemCreatorAsync(drive, item, ct).ConfigureAwait(false);
        if (creator is null)
        {
            return Refuse(documentId, "the item is not in the drive the row names");
        }

        var refusal = await InterimRefusalAsync(documentId, row, drive, creator, ct).ConfigureAwait(false);
        if (refusal is null)
        {
            return true;
        }

        // Round 37 item 3: a file the BFF identity placed is served when — and only when — the strict rule would
        // serve it. Anything the strict test refuses (another container, an undecidable document) stays refused.
        if (IsUploadedByTheBffIdentity(creator))
        {
            var strictRefusal = await StrictRefusalAsync(documentId, drive, item, creator, ct).ConfigureAwait(false);
            if (strictRefusal is null)
            {
                _logger.LogInformation(
                    "[DOCUMENT-POINTER] served under the interim rule: document {DocumentId}'s item {Item} was placed by the "
                    + "BFF identity in the document's derived container {Drive} (owner round 37 item 3).",
                    documentId, item, drive);
                return true;
            }

            refusal = $"{refusal}; and, uploaded by the BFF identity, it fails the derived-container test ({strictRefusal})";
        }

        return Refuse(documentId, refusal);
    }

    /// <summary>
    /// The STRICT rule — owner round 21 item 1 (b), task 166 f1: the pointer's drive is a container DERIVED for the
    /// document (<see cref="DeriveDocumentContainersAsync"/>) and the item exists in that drive. Anything undecidable —
    /// an underivable container, an unreadable row, no item reader, a Graph fault — refuses.
    /// </summary>
    internal async Task<bool> IsAllowedUnderStrictRuleAsync(
        Guid documentId, string? pointerDriveId, string? pointerItemId, CancellationToken ct = default)
    {
        if (documentId == Guid.Empty || string.IsNullOrWhiteSpace(pointerDriveId) || string.IsNullOrWhiteSpace(pointerItemId))
        {
            return false;
        }

        try
        {
            return await StrictRuleCoreAsync(documentId, pointerDriveId.Trim(), pointerItemId.Trim(), ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "[DOCUMENT-POINTER] REFUSED (strict): document {DocumentId}'s pointer could not be verified (fail closed).",
                documentId);
            return false;
        }
    }

    /// <summary>The strict rule's body with faults propagating (see <see cref="InterimRuleCoreAsync"/>).</summary>
    private async Task<bool> StrictRuleCoreAsync(Guid documentId, string drive, string item, CancellationToken ct)
    {
        // Round 72 item 1: the item must be the one the BFF bound to this row (the strict derivation does not look at
        // the item id, so without this a pre- or post-lock re-point inside the derived container would be served).
        var row = await _entityService.RetrieveAsync(
            "sprk_document", documentId, [Spaarke.Dataverse.DocumentPointerBinding.BoundItemIdColumn], ct).ConfigureAwait(false);
        if (row is null)
        {
            return Refuse(documentId, "the document row could not be read");
        }

        if (ItemBindingRefusal(row, item) is { } bindingRefusal)
        {
            return Refuse(documentId, bindingRefusal);
        }

        var refusal = await StrictRefusalAsync(documentId, drive, item, knownItem: null, ct).ConfigureAwait(false);
        return refusal is null || Refuse(documentId, refusal);
    }

    // ─────────────────────────────────────────────────────────────────────────────────────────────────────────────
    // The DELETE path's variant of the check (R3 ISS-004 review, F1) — the only caller is
    // DocumentCheckoutService.DeleteFileOrRefuseAsync (VerifiedFileFirstKeepRowOnFailure).
    // ─────────────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The pointer check as the document DELETE needs it: the same rule in force
    /// (<see cref="IsDocumentPointerContainerAllowedAsync(Guid, string?, string?, CancellationToken)"/>), but a fault is
    /// told apart from a refusal, and an item that is already gone from an OWNED container is not a reason to keep the row.
    /// </summary>
    /// <remarks>
    /// <para><b>Why the delete needs its own answer.</b> Both rules refuse an item Graph no longer has ("the item is not in
    /// the drive the row names"), which is right for a download and wrong for a delete: a row whose file is already gone —
    /// deleted by an earlier attempt that timed out, or by the task-188 race (file deleted, row kept for children) —
    /// could then never be deleted. And both fold every exception into <see langword="false"/>, so a transient Graph 429
    /// or Dataverse fault answered the delete with a permanent 409 instead of a retryable 503.</para>
    /// <para><b>The one extra question</b>, asked only when the rule refused: is the file provably already gone? Yes only
    /// when ALL hold — (i) the row's field-secured copy of the item id equals the pointer's item
    /// (<see cref="Spaarke.Dataverse.DocumentPointerBinding.BindingState.Bound"/>, so the pointer is the one the BFF bound; an
    /// EMPTY copy is not enough, unlike in the rule); (ii) the drive is a container this stamp owns, and (iii) Graph answers
    /// a real 404 for the item. (ii) and (iii) are one call: <see cref="Sprk.Bff.Api.Infrastructure.Graph.ISpeFileOperations.GetItemCreatorAsync"/>
    /// opens with <c>SpeContainerOwnershipGuard.ForOwnedContainerAsync</c> (a drive another customer owns, or none, is a
    /// 404 <c>spe_container_not_owned</c> problem, no Graph read), and then returns <see langword="null"/> only for a Graph
    /// 404; any other fault throws. Nothing is ever read or deleted through a pointer that fails (i) or (ii).</para>
    /// </remarks>
    internal async Task<DocumentPointerDeleteVerdict> VerifyDocumentPointerForDeleteAsync(
        Guid documentId, string? pointerDriveId, string? pointerItemId, CancellationToken ct = default)
    {
        if (documentId == Guid.Empty || string.IsNullOrWhiteSpace(pointerDriveId) || string.IsNullOrWhiteSpace(pointerItemId))
        {
            return DocumentPointerDeleteVerdict.Refused;
        }

        var drive = pointerDriveId.Trim();
        var item = pointerItemId.Trim();
        try
        {
            var allowed = _strictDerivedContainer
                ? await StrictRuleCoreAsync(documentId, drive, item, ct).ConfigureAwait(false)
                : await InterimRuleCoreAsync(documentId, drive, item, ct).ConfigureAwait(false);
            if (allowed)
            {
                return DocumentPointerDeleteVerdict.Verified;
            }

            if (await IsFileAlreadyGoneAsync(documentId, drive, item, ct).ConfigureAwait(false))
            {
                _logger.LogInformation(
                    "[DOCUMENT-POINTER] delete: document {DocumentId}'s item {Item} is bound to the row, its drive {Drive} is "
                    + "this stamp's and Graph reports the item gone; the file is already deleted, so the row may go.",
                    documentId, item, drive);
                return DocumentPointerDeleteVerdict.FileAlreadyGone;
            }

            return DocumentPointerDeleteVerdict.Refused;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (SdapProblemException ex) when (ex.StatusCode < 500 && ex.StatusCode != 429)
        {
            // A typed, deterministic refusal (an unowned container, ambiguous ownership...): the data is wrong, retrying
            // cannot help. The same fail-closed answer the boolean check gives.
            _logger.LogWarning(
                "[DOCUMENT-POINTER] REFUSED (delete): document {DocumentId}'s pointer is refused ({Code}).", documentId, ex.Code);
            return DocumentPointerDeleteVerdict.Refused;
        }
        catch (Microsoft.Graph.Models.ODataErrors.ODataError ex) when (ex.ResponseStatusCode is 400 or 403)
        {
            // R3 ISS-004 re-check F3-2: a Graph answer that is final for THIS pointer (400 a malformed item id, 403 the app
            // may not read it). Retrying cannot help, so it is a refusal (409), not a 503 "try again" that never succeeds.
            // 404 never reaches here (GetItemCreatorAsync maps it to null); 429 and 5xx stay faults below. Graph types are
            // confined to this one catch (ADR-007; the ArchTest checks member signatures only, and SpeContainerMembershipService
            // already catches ODataError outside Infrastructure.Graph) — changing GetItemCreatorAsync's exception type would
            // change every other caller.
            _logger.LogWarning(
                "[DOCUMENT-POINTER] REFUSED (delete): document {DocumentId}'s item read was refused by Graph ({Status}).",
                documentId, ex.ResponseStatusCode);
            return DocumentPointerDeleteVerdict.Refused;
        }
        catch (Exception ex)
        {
            // Graph throttling or unavailability, a Dataverse fault, a timeout: the check could not be made. Not a refusal.
            _logger.LogWarning(ex,
                "[DOCUMENT-POINTER] delete: document {DocumentId}'s pointer could not be checked (a fault, not a refusal).",
                documentId);
            return DocumentPointerDeleteVerdict.Fault;
        }
    }

    /// <summary>Is the document's file provably already gone? Conditions (i) to (iii) of <see cref="VerifyDocumentPointerForDeleteAsync"/>. Faults propagate.</summary>
    private async Task<bool> IsFileAlreadyGoneAsync(Guid documentId, string drive, string item, CancellationToken ct)
    {
        if (_speFiles is null)
        {
            return false;
        }

        var row = await _entityService.RetrieveAsync(
            "sprk_document", documentId, [Spaarke.Dataverse.DocumentPointerBinding.BoundItemIdColumn], ct).ConfigureAwait(false);
        if (row is null
            || Spaarke.Dataverse.DocumentPointerBinding.Compare(
                   row.GetAttributeValue<string>(Spaarke.Dataverse.DocumentPointerBinding.BoundItemIdColumn), item)
               != Spaarke.Dataverse.DocumentPointerBinding.BindingState.Bound)
        {
            return false;
        }

        return await _speFiles.GetItemCreatorAsync(drive, item, ct).ConfigureAwait(false) is null;
    }

    private bool Refuse(Guid documentId, string reason)
    {
        _logger.LogWarning(
            "[DOCUMENT-POINTER] REFUSED: document {DocumentId} — {Reason}. Not served app-only.", documentId, reason);
        return false;
    }

    /// <summary>
    /// The round-23 interim rule's two halves for an item that EXISTS in <paramref name="drive"/>: why it refuses, or
    /// <see langword="null"/> when both halves hold. Faults propagate (the caller refuses).
    /// </summary>
    private async Task<string?> InterimRefusalAsync(
        Guid documentId, Entity row, string drive, SpeItemCreator creator, CancellationToken ct)
    {
        // (1) The CONTAINER.
        var secureOwner = await ResolveOwningRecordAsync(drive, ct).ConfigureAwait(false);
        if (secureOwner is not null)
        {
            if (!await DocumentHangsOffAsync(documentId, secureOwner, drive, depth: 0, ct).ConfigureAwait(false))
            {
                return $"the pointer names the OWN container of secure {secureOwner.EntityLogicalName} {secureOwner.RecordId}, "
                       + "but the document does not belong to that record";
            }
        }
        else
        {
            // The archive may ALSO be a business unit's container (on dev, Communication:ArchiveContainerId is the
            // "Spaarke Demo" unit's), so either rule may admit the pointer: the archive path for the archive's own
            // records, the owner's customer subtree for everything else.
            var onTheArchivePath = !string.IsNullOrWhiteSpace(_archiveContainerId)
                                   && IsSameContainer(_archiveContainerId, drive)
                                   && IsArchivePathItem(row, creator);
            if (!onTheArchivePath && !await IsBusinessUnitContainerInOwnersSubtreeAsync(row, drive, ct).ConfigureAwait(false))
            {
                return "the pointer names neither the archive's own record of this item nor a container in the document "
                       + "owner's customer subtree (another customer's, a child unit's for a root-owned row, or none)";
            }
        }

        // (2) The ITEM.
        return await ItemWasCreatedByTheRowsCreatorAsync(documentId, row, creator, ct).ConfigureAwait(false)
            ? null
            : "the item was not created by the document's creator";
    }

    /// <summary>
    /// The STRICT derived-container test: why it refuses, or <see langword="null"/> when the pointer's drive is a
    /// container derived for the document and the item exists in it. <paramref name="knownItem"/> is the item's Graph
    /// facts when the caller already read them from that drive (no second read). Faults propagate (the caller refuses).
    /// </summary>
    private async Task<string?> StrictRefusalAsync(
        Guid documentId, string drive, string item, SpeItemCreator? knownItem, CancellationToken ct)
    {
        if (_speFiles is null)
        {
            return "no SharePoint Embedded reader is available to verify the item";
        }

        // Faults PROPAGATE here (R3 ISS-004 re-check F3-1): a Dataverse fault reading the row or one of its records is
        // "could not check", not "not derivable" — folding it into Undecided made the delete answer a permanent 409
        // instead of a retryable 503. The boolean wrappers (IsAllowedUnder*RuleAsync) catch it and refuse, as before.
        var derivation = await DeriveDocumentContainersCoreAsync(documentId, ct).ConfigureAwait(false);
        if (!derivation.Decided)
        {
            return $"its container cannot be derived ({derivation.Reason})";
        }

        if (!derivation.Allows(drive))
        {
            return $"the pointer names a container that is not the one derived for the document ({derivation.Reason})";
        }

        if ((knownItem ?? await _speFiles.GetItemCreatorAsync(drive, item, ct).ConfigureAwait(false)) is null)
        {
            return "the item is not in the drive the row names";
        }

        return null;
    }

    /// <summary>
    /// Did the BFF IDENTITY upload this item app-only? Graph reports no user and an application id under
    /// <see cref="BffApplicationIdKeys"/>. Owner round 37 item 3: such an item is one the BFF placed — a relocation copy —
    /// and the interim rule serves it when the strict derived-container test passes.
    /// </summary>
    internal bool IsUploadedByTheBffIdentity(SpeItemCreator item)
        => (!Guid.TryParse(item.UserObjectId, out var user) || user == Guid.Empty)
           && Guid.TryParse(item.ApplicationId, out var application)
           && _bffApplicationIds.Contains(application);

    /// <summary>
    /// Was this ROW created by the BFF identity? Its <c>createdby</c> is an application user whose application id is under
    /// <see cref="BffApplicationIdKeys"/> — the row half of <see cref="IsUploadedByTheBffIdentity"/>, by the same rule
    /// <c>ReadRowCreatorAsync</c> applies. <paramref name="row"/> must carry <c>createdby</c>; no creator, an unreadable user or a
    /// person is <see langword="false"/>. spaarke-intake-pipeline-r1 task 015: the NDA harness's provenance check on a row it finds
    /// at one of its deterministic ids, so it never adopts a row it did not write.
    /// </summary>
    internal async Task<bool> IsRowCreatedByTheBffIdentityAsync(Entity row, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (row.GetAttributeValue<EntityReference>(CreatedByColumn) is not { Id: var createdById } || createdById == Guid.Empty)
        {
            return false;
        }

        Entity? createdBy;
        try
        {
            createdBy = await _entityService.RetrieveAsync(SystemUserEntity, createdById, [ApplicationIdColumn], ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsRecordNotFoundInChain(ex))
        {
            return false;
        }

        var application = createdBy?.GetAttributeValue<Guid>(ApplicationIdColumn) ?? Guid.Empty;
        return application != Guid.Empty && _bffApplicationIds.Contains(application);
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // THE DERIVED CONTAINER (task 166 f1) — where a document's file BELONGS, by the same answers that place content.
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// The container(s) a document's file BELONGS in, derived server-side from the document's own record links — the
    /// strict rule's reference, the pointer-attach route's check, and the legacy migration's / Make Secure's target.
    /// </summary>
    /// <remarks>
    /// <para>Derived from the SAME answers that place content (this type's forward resolution), so a file the record-keyed
    /// upload routes, the Office save, Compose and the communication archive stored is in a container the derivation
    /// names:</para>
    /// <list type="number">
    /// <item>Every record link on the row (<see cref="DocumentLinkFields"/>) whose target can OWN content — a project,
    /// matter or work assignment, or a record that can hang off one (<c>ChildAncestorLinks</c>: event, invoice, to-do,
    /// analysis, agreement, budget, report card, service request) — is resolved with <see cref="ResolveForRecordAsync(string, Guid, CancellationToken)"/>;
    /// <c>sprk_relatedcommunication</c> with the communication pipeline's own answer (the communication's secure root,
    /// else <c>Communication:ArchiveContainerId</c>). A PARTY link (contact, organization) or the OOB <c>email</c> activity
    /// owns no content and is not consulted.</item>
    /// <item>No such link: the PARENT document's derivation (one level — an email attachment lives where its email
    /// does).</item>
    /// <item>Still nothing (an unfiled document): the container of the document's OWNING business unit — where the record-less
    /// upload routes put the bytes — else <see cref="UnfiledDefaultContainerKey"/>. (The declared-home container of #2151, which
    /// the retired <c>Finance:ProcedureLibraryContainerId</c> alone named, was removed by ebilling-r1 task 124: no owner stores
    /// unfiled documents in a container of its own.)</item>
    /// </list>
    /// <para><b>A secure answer dominates.</b> If any link resolves to a SECURE container, that container is the ONLY
    /// allowed one (two different secure containers are ambiguous and undecidable). Otherwise every non-secure answer is
    /// allowed (a document filed to two non-secure records may live in either one's container) and the first, in
    /// <see cref="DocumentLinkFields"/> order, is the primary — the migration's target.</para>
    /// <para><b>Fail closed.</b> An unreadable row, a link whose resolution throws (an ambiguous or unreadable ancestor,
    /// a secure record with no container) or no derivable container is NOT decided; the strict rule refuses and the
    /// migration reports it.</para>
    /// <para><b>IP links</b> (spaarke-ip-module-r1 task 030, uac-r2 C1/C2; task 032c, owner 2026-12-09 option 1a):
    /// <c>sprk_relatedipfamily</c> (a root) and <c>sprk_relatedipright</c> (an intermediate) are resolved like every other
    /// link: an ordinary family to its own business unit's container, a right to its own (the family's, by the ownership rule),
    /// after its family is read. So a document under matter M and family F follows the multi-link rule above unchanged: M
    /// secure → M's own container (secure dominates); both ordinary → either business-unit container, M's first (the IP links
    /// are last in <see cref="DocumentLinkFields"/> order). A SECURE family or right refuses
    /// (<see cref="IpSecureFamilyNotSupportedCode"/>) and so does a family with no readable business unit or a right that names
    /// no single family (<see cref="AncestorUnresolvedCode"/> 409); the refusal wins over every other link (<c>Undecided</c>,
    /// its code kept as <c>RefusalCode</c>). No container is ever less restrictive than the most restrictive link's.</para>
    /// </remarks>
    public async Task<DocumentContainerDerivation> DeriveDocumentContainersAsync(Guid documentId, CancellationToken ct = default)
    {
        if (documentId == Guid.Empty)
        {
            return DocumentContainerDerivation.Undecided("an empty document id names no document");
        }

        try
        {
            return await DeriveDocumentContainersCoreAsync(documentId, ct, withPrimary: true).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (SdapProblemException ex) when (ex.StatusCode == 409
                                              && ex.Code is AncestorAmbiguousCode or AncestorUnresolvedCode or IpSecureFamilyNotSupportedCode)
        {
            // spaarke-ip-module-r1 task 030 (uac-r2 review C2, 2026-12-09); task 032c: the secure IP family refusal is a verdict
            // too, named by its code; it still yields Undecided (fail closed).
            // #3390: the resolver REFUSED the record's filing as undecidable data (two secure roots, or a missing row above
            // it) and already logged why. A verdict, not a fault: no exception is logged again, and the code is kept so a
            // caller can report it by name. The 503 form of container_ancestor_unresolved (a failed read) is a fault below.
            _logger.LogInformation(
                "[DOCUMENT-CONTAINER] The container of document {DocumentId} is undecidable: the resolver refused it ({Code}).",
                documentId, ex.Code);
            return DocumentContainerDerivation.Undecided($"its filing is undecidable ({ex.Code})") with { RefusalCode = ex.Code };
        }
        catch (Exception ex)
        {
            _logger.LogInformation(ex, "[DOCUMENT-CONTAINER] The container of document {DocumentId} could not be derived.", documentId);
            return DocumentContainerDerivation.Undecided($"the document or one of its records could not be read ({ex.GetType().Name})");
        }
    }

    /// <summary>
    /// <see cref="DeriveDocumentContainersAsync"/> with FAULTS PROPAGATING: an <c>Undecided</c> result is a derivation that
    /// ran and found nothing derivable; an exception is a derivation that could not be made (a Dataverse fault). The public
    /// method folds the latter into <c>Undecided</c> (the contract the download, relocator and migration callers rely on);
    /// the delete's pointer verdict (<see cref="StrictRefusalAsync"/>) tells them apart so a fault is a 503, not a 409
    /// (R3 ISS-004 re-check F3-1). Cancellation of the caller propagates from both. Without <paramref name="withPrimary"/> the
    /// primary of a filed email's document is not worked out (task 172: it costs reads a pointer check does not need).
    /// </summary>
    private Task<DocumentContainerDerivation> DeriveDocumentContainersCoreAsync(
        Guid documentId, CancellationToken ct, bool withPrimary = false)
        => documentId == Guid.Empty
            ? Task.FromResult(DocumentContainerDerivation.Undecided("an empty document id names no document"))
            : DeriveCoreAsync(documentId, depth: 0, ct, withPrimary: withPrimary);

    /// <summary>
    /// The container(s) a COMMUNICATION's content belongs in — the communication pipeline's own answer (its secure root's
    /// own container, else <c>Communication:ArchiveContainerId</c>), exactly the answer <see cref="DeriveDocumentContainersAsync"/>
    /// gives a document linked to that communication (<c>sprk_relatedcommunication</c>).
    /// </summary>
    /// <remarks>
    /// unified-access-control-r2 task 166, owner round 45 item 3: a <c>sprk_communicationattachment</c> row that names a
    /// moved file but is not linked to the moved document is classified by the subtree of the record its communication is
    /// regarding — inside the moved file's container (re-keyed to the copy), outside it (the source stays for it), or
    /// undecidable (pending). Fail closed: an unreadable communication or an ambiguous / refused resolution is NOT decided.
    /// <para>word-add-in-r1 task 172: a filed email's content may also be in its record's container, which is then allowed beside the
    /// archive.</para>
    /// </remarks>
    internal async Task<DocumentContainerDerivation> DeriveCommunicationContainersAsync(
        Guid communicationId, CancellationToken ct = default)
    {
        if (communicationId == Guid.Empty)
        {
            return DocumentContainerDerivation.Undecided("an empty communication id names no communication");
        }

        try
        {
            var read = new RowRead(FiledEmailColumns);
            var decision = await ResolveForRecordWithFixedFallbackAsync(CommunicationEntity, communicationId, _archiveContainerId, ct, read)
                .ConfigureAwait(false);
            if (decision.Outcome == ContainerDecisionOutcome.ResolvedFallback && ContainerOf(decision) is { } archive
                && await PlaceOfFiledEmailAsync(read.Row, ct).ConfigureAwait(false)
                    is { Container: { } filedTo } place)
            {
                if (place.IsSecure)
                {
                    return new DocumentContainerDerivation(
                        true, [filedTo], filedTo, IsSecure: true, "the secure container of the communication's record");
                }

                var both = Distinct([archive, filedTo]);
                var primary = both.Count == 1
                    ? new FiledEmailPrimary(archive, IsSettled: false)
                    : await PrimaryOfFiledEmailAsync(place, archive, otherwise: archive, documents: [], ct).ConfigureAwait(false);
                return new DocumentContainerDerivation(
                    true, both, primary.Container, IsSecure: false,
                    "the communication's container or its record's (not secure)" + (primary.Container is null ? LevelNotKnown : string.Empty))
                {
                    // Only the way back: an attachment row never keeps a file out of the archive. An older email's archive is not settled.
                    MovesTo = _filedEmailContainerSince is not null && primary.IsSettled && IsSameContainerId(primary.Container, archive)
                        ? archive : null,
                    IsPlaceUnknown = _filedEmailContainerSince is not null && primary.Container is null,
                };
            }

            return decision.Outcome switch
            {
                ContainerDecisionOutcome.ResolvedSecure when !string.IsNullOrWhiteSpace(decision.ContainerId)
                    => new DocumentContainerDerivation(true, [decision.ContainerId!.Trim()], decision.ContainerId!.Trim(), IsSecure: true,
                        "the secure container of the communication's record"),
                ContainerDecisionOutcome.ResolvedFallback when !string.IsNullOrWhiteSpace(decision.ContainerId)
                    => new DocumentContainerDerivation(true, [decision.ContainerId!.Trim()], decision.ContainerId!.Trim(), IsSecure: false,
                        "the communication's container (its record is not secure)"),
                _ => DocumentContainerDerivation.Undecided($"the communication resolved to {decision.Outcome}"),
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogInformation(ex, "[DOCUMENT-CONTAINER] The container of communication {CommunicationId} could not be derived.", communicationId);
            return DocumentContainerDerivation.Undecided($"the communication or one of its records could not be read ({ex.GetType().Name})");
        }
    }

    /// <summary>
    /// Tasks 171 and 172 (word-add-in-r1; uac-r2's conditions 2026-12-26/27): whether attachments may still be stored beside
    /// <paramref name="emlDocumentId"/> in <paramref name="driveId"/>, asked right before the write of every attachments-only add and
    /// of every first save's attachments (#4868).
    /// The <c>.eml</c>'s records are read now, its communication and what that is filed under included.
    /// <list type="bullet">
    /// <item>One of them is secure: only that secure record's own container.</item>
    /// <item>None is, and the save accepted the add because Spaarke keeps the <c>.eml</c> in the shared email archive
    /// (<paramref name="besideArchivedEml"/>, <c>UploadFinalizationPayload.BesideArchivedEml</c>): the archive must still be allowed.</item>
    /// <item>None is, any other add: stored as the save decided, also when no business unit stamps a container
    /// (<see cref="DocumentContainerDerivation.OrdinaryWithoutContainer"/>: the save uses its default one). An <c>.eml</c> linked
    /// only through its communication can lie in its record's business-unit container, which its own derivation does not name.</item>
    /// <item>Its communication's filing cannot be verified (a service request it is filed under, a stale copy): the walk stopped
    /// before it read every record the communication names, so one of them may be secure. Each of them is then resolved itself,
    /// live with the records above it, as the save does (<see cref="CommunicationsRecordsAreOrdinaryAsync"/>), and so are the
    /// <c>.eml</c> row's own links. All ordinary: stored as the save decided; anything else: nothing is stored.</item>
    /// <item>Two different secure containers: only the one the <c>.eml</c> row's own links alone name.</item>
    /// <item>Anything else undecided, or a fault: <see langword="false"/>.</item>
    /// </list>
    /// The children are filed to the picked record (<paramref name="pickEntity"/> / <paramref name="pickId"/>, as the save named it),
    /// which the <c>.eml</c> may no longer be filed to: it is resolved last, live, and when it is secure only its own container is
    /// allowed. An add with no picked record passes none. A first save filed like its communication passes that
    /// filing's records instead (<paramref name="filedTo"/>): each one the <c>.eml</c> no longer names is resolved the same way.
    /// </summary>
    internal async Task<bool> MayStillStoreBesideEmlAsync(
        Guid emlDocumentId, string driveId, bool besideArchivedEml, string? pickEntity, Guid? pickId,
        IReadOnlyCollection<EntityReference>? filedTo = null, CancellationToken ct = default)
    {
        if (emlDocumentId == Guid.Empty)
        {
            return false;
        }

        try
        {
            return await EmlsRecordsAllowAsync(emlDocumentId, driveId, besideArchivedEml, ct).ConfigureAwait(false)
                && await PickAllowsAsync(pickEntity, pickId, driveId, ct).ConfigureAwait(false)
                && await CarriedFilingAllowsAsync(emlDocumentId, filedTo, driveId, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogInformation(
                ex, "[DOCUMENT-CONTAINER] Whether attachments may still be stored beside document {DocumentId} could not be told.",
                emlDocumentId);
            return false;
        }
    }

    /// <summary><see cref="MayStillStoreBesideEmlAsync"/>'s first half: the <c>.eml</c>'s records. Faults propagate.</summary>
    private async Task<bool> EmlsRecordsAllowAsync(Guid emlDocumentId, string driveId, bool besideArchivedEml, CancellationToken ct)
    {
        string refusal;
        try
        {
            var derived = await DeriveCoreAsync(emlDocumentId, depth: 0, ct).ConfigureAwait(false);
            if (derived.Decided)
            {
                return derived.IsSecure
                    ? !besideArchivedEml && derived.Allows(driveId)
                    : !besideArchivedEml || derived.Allows(driveId);
            }

            if (derived.OrdinaryWithoutContainer)
            {
                return !besideArchivedEml;
            }

            if (!derived.TwoSecureContainers)
            {
                return false;
            }

            refusal = AncestorAmbiguousCode;
        }
        catch (SdapProblemException ex) when (
            ex.StatusCode == 409 && ex.Code is AncestorUnverifiableCode or AncestorStaleCode or AncestorAmbiguousCode)
        {
            refusal = ex.Code;
        }

        if (besideArchivedEml)
        {
            return false;
        }

        var own = await DeriveCoreAsync(emlDocumentId, depth: 0, ct, withCommunication: false).ConfigureAwait(false);
        if (own is { Decided: true, IsSecure: true })
        {
            return own.Allows(driveId);
        }

        // The communication is read AFTER the .eml's own links: a re-file writes it first, so it is not missed in between.
        return refusal != AncestorAmbiguousCode && (own.Decided || own.OrdinaryWithoutContainer)
            && await CommunicationsRecordsAreOrdinaryAsync(emlDocumentId, ct).ConfigureAwait(false);
    }

    /// <summary>Its second half: the record the children are filed to, when the add names one. Faults propagate.</summary>
    private async Task<bool> PickAllowsAsync(string? pickEntity, Guid? pickId, string driveId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(pickEntity) || pickId is not { } id || id == Guid.Empty)
        {
            return true;
        }

        var decision = await ResolveForRecordAsync(pickEntity, id, ct).ConfigureAwait(false);
        return decision.Outcome switch
        {
            ContainerDecisionOutcome.ResolvedSecure => IsSameContainerId(decision.ContainerId, driveId),
            ContainerDecisionOutcome.ResolvedFallback or ContainerDecisionOutcome.Unresolved => true,
            _ => false,
        };
    }

    /// <summary>
    /// #4868: the records a first save files its children to, as the save decided them. The <c>.eml</c> may have been re-filed since,
    /// so a record its row no longer names was not read by <see cref="EmlsRecordsAllowAsync"/>. A party owns no content. Faults propagate.
    /// </summary>
    private async Task<bool> CarriedFilingAllowsAsync(
        Guid emlDocumentId, IReadOnlyCollection<EntityReference>? filedTo, string driveId, CancellationToken ct)
    {
        if (filedTo is not { Count: > 0 })
        {
            return true;
        }

        var row = await _entityService.RetrieveAsync(
            "sprk_document", emlDocumentId, DocumentLinkFields.LogicalNames.ToArray(), ct).ConfigureAwait(false);
        foreach (var record in filedTo)
        {
            if (ChildAncestorLinks.KindOf(record.LogicalName) is not (ChildAncestorLinks.RecordKind.Root or ChildAncestorLinks.RecordKind.Intermediate)
                || DocumentLinkFields.LogicalNames.Any(column => row?.GetAttributeValue<EntityReference>(column)?.Id == record.Id))
            {
                continue;
            }

            if (!await PickAllowsAsync(record.LogicalName, record.Id, driveId, ct).ConfigureAwait(false))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Task 172: whether every record the document's communication names (each typed link the walk reads) is itself resolved, live
    /// with the records above it, and is not secure. The regarding pair must name one of them, or a party (a contact or an
    /// organization owns no content). Faults and refusals propagate (the caller stores nothing).
    /// </summary>
    private async Task<bool> CommunicationsRecordsAreOrdinaryAsync(Guid documentId, CancellationToken ct)
    {
        var link = DocumentLinkFields.All.Single(l =>
            string.Equals(l.TargetEntityLogicalName, CommunicationEntity, StringComparison.Ordinal));
        var document = await _entityService.RetrieveAsync("sprk_document", documentId, [link.LogicalName], ct).ConfigureAwait(false);
        if (document?.GetAttributeValue<EntityReference>(link.LogicalName) is not { Id: var communicationId }
            || communicationId == Guid.Empty
            || ChildAncestorLinks.For(CommunicationEntity) is not { } links)
        {
            return false;
        }

        var communication = await _entityService.RetrieveAsync(
            CommunicationEntity, communicationId, links.AllColumns.Distinct(StringComparer.Ordinal).ToArray(), ct).ConfigureAwait(false);
        if (communication is null)
        {
            return false;
        }

        var records = links.LinkColumns
            .Select(column => communication.GetAttributeValue<EntityReference>(column))
            .Where(record => record is not null && record.Id != Guid.Empty)
            .ToList();
        var pair = communication.GetAttributeValue<string>(RegardingRecordIdColumn);
        if (!string.IsNullOrWhiteSpace(pair)
            && !(Guid.TryParse(pair, out var named)
                 && (records.Any(record => record.Id == named)
                     || links.PartyRegardingColumns.Any(c => communication.GetAttributeValue<EntityReference>(c)?.Id == named))))
        {
            return false;
        }

        foreach (var record in records)
        {
            var decision = await ResolveForRecordAsync(record.LogicalName, record.Id, ct).ConfigureAwait(false);
            if (decision.Outcome is not (ContainerDecisionOutcome.ResolvedFallback or ContainerDecisionOutcome.Unresolved))
            {
                return false;
            }
        }

        return records.Count > 0;
    }

    private static List<string> Distinct(IEnumerable<string> containers) => containers.Distinct(StringComparer.Ordinal).ToList();

    private async Task<DocumentContainerDerivation> DeriveCoreAsync(
        Guid documentId, int depth, CancellationToken ct, bool withCommunication = true, bool withPrimary = false,
        (Guid Id, bool IsEmailFile)? child = null)
    {
        var columns = DocumentLinkFields.LogicalNames
            .Append(ParentDocumentColumn)
            .Append(OwningBusinessUnitColumn)
            .Append(EmailDocumentClassifier.SourceTypeColumn)
            .Append(EmailDocumentClassifier.EmailArchiveColumn)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var row = await _entityService.RetrieveAsync("sprk_document", documentId, columns, ct).ConfigureAwait(false);
        if (row is null)
        {
            return DocumentContainerDerivation.Undecided("the document row could not be read");
        }

        var secure = new List<string>();
        var plain = new List<string>();
        var consulted = new List<string>();
        var linkedRecords = new List<Guid>();
        string? archive = null;
        FiledEmailPlace? filedEmail = null;
        var isUnconfirmedEmail = false;
        var isEmailFile = EmailDocumentClassifier.IsFileOfEmail(row);
        var unverifiable = new List<(Guid Record, ExceptionDispatchInfo Refusal)>();

        foreach (var link in DocumentLinkFields.All)
        {
            if (row.GetAttributeValue<EntityReference>(link.LogicalName) is not { Id: var linkedId } || linkedId == Guid.Empty)
            {
                continue;
            }

            ContainerDecision decision;
            if (string.Equals(link.TargetEntityLogicalName, CommunicationEntity, StringComparison.Ordinal))
            {
                if (!withCommunication)
                {
                    continue; // task 172: only the document's own record links (MayStillStoreBesideEmlAsync)
                }

                var read = new RowRead(FiledEmailColumns);
                decision = await ResolveForRecordWithFixedFallbackAsync(CommunicationEntity, linkedId, _archiveContainerId, ct, read)
                    .ConfigureAwait(false);

                // Task 172: the files of a filed email may also be in its record's container. A document only linked to the email by
                // hand is no file of it, and keeps the rule it had.
                if (isEmailFile && decision.Outcome == ContainerDecisionOutcome.ResolvedFallback
                    && ContainerOf(decision) is { } archiveContainer)
                {
                    archive = archiveContainer;
                    filedEmail = await PlaceOfFiledEmailAsync(read.Row, ct).ConfigureAwait(false);
                    isUnconfirmedEmail = IsUnconfirmedEmail(read.Row);
                }
            }
            else if (ChildAncestorLinks.KindOf(link.TargetEntityLogicalName) is ChildAncestorLinks.RecordKind.Root
                     or ChildAncestorLinks.RecordKind.Intermediate)
            {
                try
                {
                    decision = await ResolveForRecordAsync(link.TargetEntityLogicalName, linkedId, ct).ConfigureAwait(false);
                }
                catch (SdapProblemException refusal) when (isEmailFile && IsUnverifiable(refusal))
                {
                    // Decided after the loop, when the email's own answer is known.
                    unverifiable.Add((linkedId, ExceptionDispatchInfo.Capture(refusal)));
                    consulted.Add(link.LogicalName);
                    linkedRecords.Add(linkedId);
                    continue;
                }

                linkedRecords.Add(linkedId);
            }
            else
            {
                // A party, or the OOB email activity: not an owner of content.
                continue;
            }

            consulted.Add(link.LogicalName);
            switch (decision.Outcome)
            {
                case ContainerDecisionOutcome.ResolvedSecure when !string.IsNullOrWhiteSpace(decision.ContainerId):
                    secure.Add(decision.ContainerId!.Trim());
                    break;
                case ContainerDecisionOutcome.ResolvedFallback when !string.IsNullOrWhiteSpace(decision.ContainerId):
                    plain.Add(decision.ContainerId!.Trim());
                    break;
                case ContainerDecisionOutcome.Unresolved:
                    break;
                default:
                    return DocumentContainerDerivation.Undecided(
                        $"{link.LogicalName} -> {link.TargetEntityLogicalName} resolved to {decision.Outcome}");
            }
        }

        // Task 172: a filed email's file is linked to the email's record as well. When that record's filing cannot be verified but the
        // email's own walk answered ordinary, its files are in the archive (PreferredContainerOfFiledEmailAsync): the same answer
        // here. Any other record that cannot be verified, or a secure one beside it, stays a refusal.
        if (unverifiable.Count > 0
            && (secure.Count > 0 || filedEmail is not { IsUnverifiable: true }
                || unverifiable.Any(u => u.Record != filedEmail.Email.Governing.Id)))
        {
            unverifiable[0].Refusal.Throw();
        }

        // Task 172: after the document's own answers, so that the first of them stays the primary while the setting is off.
        if (filedEmail?.Container is { } filedTo)
        {
            (filedEmail.IsSecure ? secure : plain).Add(filedTo);
        }

        // A document linked to a communication never asks its parent, also when that link is left out here (task 172).
        if (secure.Count == 0 && plain.Count == 0 && consulted.Count == 0 && depth == 0 && withCommunication
            && row.GetAttributeValue<EntityReference>(ParentDocumentColumn) is { Id: var parentId }
            && parentId != Guid.Empty && parentId != documentId)
        {
            var viaParent = await DeriveCoreAsync(
                parentId, depth: 1, ct, withPrimary: withPrimary, child: (documentId, isEmailFile)).ConfigureAwait(false);
            return viaParent.Decided
                ? viaParent with { Reason = $"the parent document's: {viaParent.Reason}" }
                : DocumentContainerDerivation.Undecided($"the parent document's container: {viaParent.Reason}") with { OrdinaryWithoutContainer = viaParent.OrdinaryWithoutContainer };
        }

        var distinctSecure = secure.Distinct(StringComparer.Ordinal).ToList();
        if (distinctSecure.Count > 1)
        {
            return DocumentContainerDerivation.Undecided("its records resolve to two different secure containers (ambiguous)") with { TwoSecureContainers = true };
        }

        if (distinctSecure.Count == 1)
        {
            return new DocumentContainerDerivation(
                true, distinctSecure, distinctSecure[0], IsSecure: true,
                $"the secure container of its record ({string.Join(", ", consulted)})");
        }

        var distinctPlain = plain.Distinct(StringComparer.Ordinal).ToList();
        if (distinctPlain.Count > 0)
        {
            // Task 172: a filed email's file, unless the document is also linked to a record the email is not filed to. With one
            // container there is nothing to choose, so nothing more is read.
            IReadOnlyList<Guid> documents = child is { } c ? [documentId, c.Id] : [documentId];
            var primary = new FiledEmailPrimary(distinctPlain[0], IsSettled: false);
            if (withPrimary && distinctPlain.Count > 1 && archive is not null)
            {
                if (filedEmail is not null && linkedRecords.All(filedEmail.Email.Records.Contains))
                {
                    primary = await PrimaryOfFiledEmailAsync(filedEmail, archive, otherwise: distinctPlain[0], documents, ct)
                        .ConfigureAwait(false);
                }
                else if (isUnconfirmedEmail && _filedEmailContainerSince is not null)
                {
                    primary = await PrimaryOfUnconfirmedEmailAsync(archive, otherwise: distinctPlain[0], documents, ct).ConfigureAwait(false);
                }
            }

            // Slice 2: only while the setting is set, and only for an email file: a child document put under the .eml by hand stays.
            var mayMove = _filedEmailContainerSince is not null && child is not { IsEmailFile: false };
            return new DocumentContainerDerivation(
                true, distinctPlain, primary.Container, IsSecure: false,
                $"the container(s) of its record(s) ({string.Join(", ", consulted)})"
                + (primary.Container is null ? LevelNotKnown : string.Empty))
            {
                MovesTo = mayMove && primary.IsSettled ? primary.Container : null,
                IsPlaceUnknown = mayMove && primary.Container is null,
            };
        }

        if (consulted.Count > 0)
        {
            return DocumentContainerDerivation.Undecided($"its records ({string.Join(", ", consulted)}) resolve to no container (their business units stamp none)") with { OrdinaryWithoutContainer = true };
        }

        // Unfiled: the owning business unit's container — where the record-less upload routes store the bytes.
        var ownerContainer = await ResolveOwningBusinessUnitContainerAsync(row, "sprk_document", documentId, ct).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(ownerContainer))
        {
            return new DocumentContainerDerivation(
                true, [ownerContainer.Trim()], ownerContainer.Trim(), IsSecure: false,
                "the owning business unit's container (unfiled document)")
            { Unfiled = true };
        }

        if (!string.IsNullOrWhiteSpace(_unfiledDefaultContainerId))
        {
            return new DocumentContainerDerivation(
                true, [_unfiledDefaultContainerId.Trim()], _unfiledDefaultContainerId.Trim(), IsSecure: false,
                $"{UnfiledDefaultContainerKey} (unfiled document; its business unit stamps no container)")
            { Unfiled = true };
        }

        return DocumentContainerDerivation.Undecided("it is unfiled and its business unit stamps no container") with { OrdinaryWithoutContainer = true };
    }

    /// <summary>
    /// #2159: does a business unit stamp <paramref name="drive"/> as its container (<c>businessunit.sprk_containerid</c>)?
    /// The re-file relocation asks it before it moves an UNFILED document's file into its business unit's container: a
    /// file in no business unit's container (a record's own, another owner's) is never pulled into one. Faults propagate
    /// (the caller moves nothing).
    /// </summary>
    internal async Task<bool> IsBusinessUnitContainerAsync(string drive, CancellationToken ct = default)
        => !string.IsNullOrWhiteSpace(drive) && (await BusinessUnitsClaimingAsync(drive.Trim(), ct).ConfigureAwait(false)).Count > 0;

    /// <summary>
    /// The relocation source check of the legacy migration (task 166 f1, owner round 26 item 3): may the BFF move this
    /// row's file into its derived container? Only a file that is VERIFIABLY the row's own: the item exists, was
    /// uploaded by the row's creator (the round-23 ITEM half), and sits in a container of this environment — a business
    /// unit's, the archive, or the own container of a secure record the document hangs off. A forged pointer to another
    /// person's item is therefore never copied into the document's container (it is reported for an administrator).
    /// </summary>
    internal async Task<bool> IsRelocationSourceVerifiedAsync(
        Guid documentId, string? pointerDriveId, string? pointerItemId, CancellationToken ct = default)
    {
        if (documentId == Guid.Empty || string.IsNullOrWhiteSpace(pointerDriveId) || string.IsNullOrWhiteSpace(pointerItemId)
            || _speFiles is null)
        {
            return false;
        }

        var drive = pointerDriveId.Trim();
        try
        {
            var row = await _entityService.RetrieveAsync(
                "sprk_document", documentId, [CreatedByColumn, OwningBusinessUnitColumn], ct).ConfigureAwait(false);
            var creator = row is null ? null : await _speFiles.GetItemCreatorAsync(drive, pointerItemId.Trim(), ct).ConfigureAwait(false);
            if (row is null || creator is null
                || !await ItemWasCreatedByTheRowsCreatorAsync(documentId, row, creator, ct).ConfigureAwait(false))
            {
                return false;
            }

            if (!string.IsNullOrWhiteSpace(_archiveContainerId) && IsSameContainer(_archiveContainerId, drive))
            {
                return true;
            }

            if ((await BusinessUnitsClaimingAsync(drive, ct).ConfigureAwait(false)).Count > 0)
            {
                return true;
            }

            var secureOwner = await ResolveOwningRecordAsync(drive, ct).ConfigureAwait(false);
            return secureOwner is not null
                   && await DocumentHangsOffAsync(documentId, secureOwner, drive, depth: 0, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogInformation(ex, "[DOCUMENT-CONTAINER] The file of document {DocumentId} could not be verified for relocation.", documentId);
            return false;
        }
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // The ITEM half (round 23)
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// The ITEM half of owner round 23 item 1: was the drive item created by the row's creator?
    /// </summary>
    /// <remarks>
    /// The row's creator is <c>createdby</c> when that is a person (no <c>applicationid</c>), else
    /// <see cref="CreatedByPersonColumn"/>; a person is compared by Entra object id (<c>azureactivedirectoryobjectid</c>
    /// against Graph's <c>createdBy.user.id</c>). An item uploaded app-only (no user id) is accepted only for a row the
    /// BFF itself created, and only when its <c>createdBy.application.id</c> is the BFF identity. Every unreadable or
    /// missing piece is a refusal.
    /// </remarks>
    private async Task<bool> ItemWasCreatedByTheRowsCreatorAsync(
        Guid documentId, Entity row, SpeItemCreator creator, CancellationToken ct)
    {
        if (await ReadRowCreatorAsync(documentId, row, ct).ConfigureAwait(false) is not { } rowCreator)
        {
            return false;
        }

        if (Guid.TryParse(creator.UserObjectId, out var itemUser) && itemUser != Guid.Empty)
        {
            // Uploaded BY A PERSON: it must be the row's person.
            return rowCreator.PersonObjectId is { } person && person == itemUser;
        }

        // Uploaded app-only: only the BFF's own rows, and only by the BFF identity.
        return rowCreator.CreatedByTheBff
               && Guid.TryParse(creator.ApplicationId, out var itemApplication)
               && _bffApplicationIds.Contains(itemApplication);
    }

    /// <summary>
    /// The Entra object id of the PERSON who created this document row — <c>createdby</c> when that is a person, else the
    /// person recorded in <see cref="CreatedByPersonColumn"/> — or <see langword="null"/> when there is none or it cannot
    /// be read. <paramref name="row"/> must carry <c>createdby</c>.
    /// </summary>
    /// <remarks>
    /// The ONE definition of "the row's creator" (owner round 23 item 1): the ITEM half of the pointer check and the
    /// pointer attach (<c>DocumentContainerRelocator.AttachFileAsync</c>, task 166 f1) both ask it, so a row whose file
    /// the check would accept is a row whose creator may attach that file, and no other.
    /// </remarks>
    internal async Task<Guid?> ReadDocumentCreatorObjectIdAsync(Guid documentId, Entity row, CancellationToken ct = default)
        => (await ReadRowCreatorAsync(documentId, row, ct).ConfigureAwait(false))?.PersonObjectId;

    /// <summary>
    /// Who created the row: the person (see <see cref="ReadDocumentCreatorObjectIdAsync"/>), and whether the row's
    /// <c>createdby</c> is the BFF identity. <see langword="null"/> = no readable <c>createdby</c>.
    /// </summary>
    private async Task<RowCreator?> ReadRowCreatorAsync(Guid documentId, Entity row, CancellationToken ct)
    {
        if (row.GetAttributeValue<EntityReference>(CreatedByColumn) is not { Id: var createdById } || createdById == Guid.Empty)
        {
            return null;
        }

        var createdBy = await _entityService.RetrieveAsync(
            SystemUserEntity, createdById, [AzureAdObjectIdColumn, ApplicationIdColumn], ct).ConfigureAwait(false);
        if (createdBy is null)
        {
            return null;
        }

        var createdByApplication = createdBy.GetAttributeValue<Guid>(ApplicationIdColumn);
        var rowCreatedByPerson = createdByApplication == Guid.Empty;
        var personObjectId = rowCreatedByPerson
            ? NonEmpty(createdBy.GetAttributeValue<Guid>(AzureAdObjectIdColumn))
            : await ReadCreatedByPersonObjectIdAsync(documentId, ct).ConfigureAwait(false);

        return new RowCreator(personObjectId, !rowCreatedByPerson && _bffApplicationIds.Contains(createdByApplication));
    }

    private readonly record struct RowCreator(Guid? PersonObjectId, bool CreatedByTheBff);

    /// <summary>
    /// The Entra object id of the person in <see cref="CreatedByPersonColumn"/>, or <see langword="null"/> — no person, a
    /// person that is an application user, or an unreadable column (including one this environment does not have yet).
    /// </summary>
    private async Task<Guid?> ReadCreatedByPersonObjectIdAsync(Guid documentId, CancellationToken ct)
    {
        try
        {
            var row = await _entityService.RetrieveAsync("sprk_document", documentId, [CreatedByPersonColumn], ct).ConfigureAwait(false);
            if (row?.GetAttributeValue<EntityReference>(CreatedByPersonColumn) is not { Id: var personId } || personId == Guid.Empty)
            {
                return null;
            }

            var person = await _entityService.RetrieveAsync(
                SystemUserEntity, personId, [AzureAdObjectIdColumn, ApplicationIdColumn], ct).ConfigureAwait(false);
            if (person is null || person.GetAttributeValue<Guid>(ApplicationIdColumn) != Guid.Empty)
            {
                return null;
            }

            return NonEmpty(person.GetAttributeValue<Guid>(AzureAdObjectIdColumn));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Owner round 17: a missing (or unreadable) creator column is unverifiable — the caller refuses.
            _logger.LogInformation(ex,
                "[DOCUMENT-POINTER] '{Column}' of document {DocumentId} could not be read; its person is unverifiable.",
                CreatedByPersonColumn, documentId);
            return null;
        }
    }

    private static Guid? NonEmpty(Guid id) => id == Guid.Empty ? null : id;

    /// <summary>
    /// The archive path: the row is linked to communication <c>C</c> and the item is one the archive wrote FOR <c>C</c>
    /// — every archive writer (<c>CommunicationService</c>, <c>IncomingCommunicationProcessor</c>,
    /// <c>MessageAttachmentMaterializer</c>) names its upload <c>{C:N}_…</c> and stamps <c>sprk_relatedcommunication</c>.
    /// </summary>
    private static bool IsArchivePathItem(Entity row, SpeItemCreator creator)
    {
        if (row.GetAttributeValue<EntityReference>(CrossPathLink.LinkedCommunicationAttribute) is not { Id: var communicationId }
            || communicationId == Guid.Empty)
        {
            return false;
        }

        return IsArchiveItemNameFor(creator.Name, communicationId);
    }

    /// <summary>
    /// The archive's naming rule: every archive writer names its upload for communication <c>C</c> <c>{C:N}_…</c>
    /// (<c>CommunicationService</c>, <c>IncomingCommunicationProcessor</c>, <c>MessageAttachmentMaterializer</c>). One
    /// definition, read by the pointer check's archive path and by <see cref="CommunicationAttachmentItemRefusalAsync"/>.
    /// </summary>
    internal static bool IsArchiveItemNameFor(string? itemName, Guid communicationId)
        => communicationId != Guid.Empty
           && itemName?.StartsWith($"{communicationId:N}_", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>
    /// #2246: is the drive item a <c>sprk_communicationattachment</c> row names one fit to bind to a new document of
    /// communication <paramref name="communicationId"/>? <see langword="null"/> when it is; otherwise why not. Read before the
    /// on-demand archive binds a new <c>sprk_document</c> (pointer AND its field-secured bound copy) to the row's item.
    /// <paramref name="communicationContainer"/> is <see cref="DeriveCommunicationContainersAsync"/>'s answer for the
    /// communication, derived ONCE per archive call by the caller (PR #2248 fix round 1, K4), not once per attachment.
    /// </summary>
    /// <remarks>
    /// <para><b>Why the row's own columns are not evidence.</b> <c>sprk_communicationattachment.sprk_graphitemid</c> and
    /// <c>sprk_graphdriveid</c> are ordinary columns: a user with Write on the row, or an app-only generic writer (a
    /// playbook update-record node), can set them to ANOTHER communication's attachment item in the shared archive
    /// container. Copying them into a new document's pointer and bound copy would launder that pointer — the binding check
    /// (<see cref="Spaarke.Dataverse.DocumentPointerBinding"/>, <see cref="ItemBindingRefusal"/>) then passes, because the
    /// BFF wrote both columns.</para>
    /// <para><b>What this check proves</b>, from Graph read app-only (<see cref="Sprk.Bff.Api.Infrastructure.Graph.ISpeFileOperations.GetItemCreatorAsync"/>,
    /// uncached) and the communication's own container derivation — never from a column a caller can write: (1) the item
    /// EXISTS in the drive the row names (a Graph 404 is "not in that drive"); (2) that drive is the container derived for
    /// THIS communication (<see cref="DeriveCommunicationContainersAsync"/> — the same answer every archive writer and the
    /// relocator use); (3) the item was written by the BFF application identity (<see cref="IsUploadedByTheBffIdentity"/>);
    /// and (4) its name carries THIS communication's archive prefix <c>{C:N}_</c> (<see cref="IsArchiveItemNameFor"/>). That
    /// rules out another communication's attachment (its name carries that communication's id) and any file a person wrote
    /// to the container directly.</para>
    /// <para><b>What it does NOT prove</b> is that the archive wrote the item. The BFF also writes app-only on a person's
    /// behalf, with a name the caller chooses: <c>PUT /api/obo/records/{entity}/{id}/files/{*path}</c>
    /// (<c>OBOEndpoints</c>) uploads into the record's derived container as the application. A user who may upload to the
    /// communication's regarding record can therefore create an item named <c>{C:N}_x.pdf</c> in C's container, and it
    /// passes (1)–(4). That remaining case discloses nothing: to bind it, the attacker also needs Write on one of C's
    /// <c>sprk_communicationattachment</c> rows (to point it at the item), and the bytes bound are ones the attacker could
    /// already upload into C's container — the new document lands in that same container, owned like C's content, so no
    /// one gains access to a file they could not already reach.</para>
    /// <para><b>Fail closed.</b> Anything undecidable — no item reader, an underivable container, a Graph or Dataverse
    /// fault — is a refusal with its reason. Cancellation propagates.</para>
    /// <para><b>Not admitted:</b> an item from before the 2026-08-28 flattening, stored as <c>communications/{C:N}/attachments/{name}</c>
    /// — its name carries no prefix. Such a row's document was always created with it, so it reaches this path only when
    /// that document was removed; it is refused and counted, never archived silently.</para>
    /// </remarks>
    internal async Task<string?> CommunicationAttachmentItemRefusalAsync(
        Guid communicationId, DocumentContainerDerivation communicationContainer, string? drive, string? item,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(communicationContainer);
        if (communicationId == Guid.Empty || string.IsNullOrWhiteSpace(drive) || string.IsNullOrWhiteSpace(item))
        {
            return "the attachment names no communication, drive or item";
        }

        if (_speFiles is null)
        {
            return "no SharePoint Embedded reader is available to verify the item";
        }

        if (!communicationContainer.Decided)
        {
            return $"the communication's container cannot be derived ({communicationContainer.Reason})";
        }

        var driveId = drive.Trim();
        if (!communicationContainer.Allows(driveId))
        {
            return $"the attachment names a drive that is not the communication's container ({communicationContainer.Reason})";
        }

        try
        {
            var facts = await _speFiles.GetItemCreatorAsync(driveId, item.Trim(), ct).ConfigureAwait(false);
            if (facts is null)
            {
                return "the item is not in the drive the attachment names";
            }

            if (!IsUploadedByTheBffIdentity(facts))
            {
                return "the item was not uploaded by the archive (the BFF identity, app-only)";
            }

            return IsArchiveItemNameFor(facts.Name, communicationId)
                ? null
                : "the item is not one the archive wrote for this communication (its name lacks the communication's prefix)";
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogInformation(ex,
                "[DOCUMENT-POINTER] The attachment item {Item} of communication {CommunicationId} could not be verified.",
                item, communicationId);
            return $"the item could not be verified ({ex.GetType().Name})";
        }
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // The CONTAINER half of the interim rule: the document owner's customer subtree
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Does a business unit IN THE DOCUMENT OWNER'S CUSTOMER SUBTREE stamp <paramref name="drive"/> as its container?
    /// </summary>
    private async Task<bool> IsBusinessUnitContainerInOwnersSubtreeAsync(Entity row, string drive, CancellationToken ct)
    {
        if (row.GetAttributeValue<EntityReference>(OwningBusinessUnitColumn) is not { Id: var ownerBusinessUnit }
            || ownerBusinessUnit == Guid.Empty)
        {
            return false;
        }

        var claimants = await BusinessUnitsClaimingAsync(drive, ct).ConfigureAwait(false);
        if (claimants.Count == 0)
        {
            return false;
        }

        var hierarchy = await LoadBusinessUnitHierarchyAsync(ct).ConfigureAwait(false);
        var subtree = CustomerSubtree(ownerBusinessUnit, hierarchy);
        return subtree is not null && claimants.Any(subtree.Contains);
    }

    /// <summary>The business units whose <c>sprk_containerid</c> is <paramref name="drive"/> (memoized per scope).</summary>
    private async Task<IReadOnlyList<Guid>> BusinessUnitsClaimingAsync(string drive, CancellationToken ct)
    {
        var read = _claimantsMemo.GetOrAdd(drive, d => QueryBusinessUnitsClaimingAsync(d, ct));
        try
        {
            return await read.ConfigureAwait(false);
        }
        catch
        {
            // Never remember a failure: the next question in this scope asks Dataverse again.
            _claimantsMemo.TryRemove(new KeyValuePair<string, Task<IReadOnlyList<Guid>>>(drive, read));
            throw;
        }
    }

    private async Task<IReadOnlyList<Guid>> QueryBusinessUnitsClaimingAsync(string drive, CancellationToken ct)
    {
        var query = new QueryExpression(BusinessUnitEntity)
        {
            ColumnSet = new ColumnSet(ContainerColumn),
            TopCount = ClaimantProbeLimit,
            Criteria = new FilterExpression(LogicalOperator.And)
            {
                Conditions = { new ConditionExpression(ContainerColumn, ConditionOperator.Like, $"%{EscapeForLike(drive)}%") }
            }
        };

        var results = await _entityService.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
        return results?.Entities?
            .Where(e => e.Id != Guid.Empty && IsSameContainer(e.GetAttributeValue<string>(ContainerColumn), drive))
            .Select(e => e.Id)
            .ToList() ?? [];
    }

    /// <summary>Every business unit, child → parent (the root's parent is null). One read per scope.</summary>
    private async Task<IReadOnlyDictionary<Guid, Guid?>> LoadBusinessUnitHierarchyAsync(CancellationToken ct)
    {
        var read = _hierarchyMemo ??= QueryBusinessUnitHierarchyAsync(ct);
        try
        {
            return await read.ConfigureAwait(false);
        }
        catch
        {
            // Never remember a failure (see BusinessUnitsClaimingAsync).
            _ = Interlocked.CompareExchange(ref _hierarchyMemo, null, read);
            throw;
        }
    }

    private async Task<IReadOnlyDictionary<Guid, Guid?>> QueryBusinessUnitHierarchyAsync(CancellationToken ct)
    {
        var query = new QueryExpression(BusinessUnitEntity)
        {
            ColumnSet = new ColumnSet(ParentBusinessUnitColumn),
            TopCount = BusinessUnitHierarchyLimit,
        };

        var results = await _entityService.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
        var units = results?.Entities ?? throw new InvalidOperationException("The business-unit hierarchy could not be read.");
        if (units.Count >= BusinessUnitHierarchyLimit)
        {
            throw new InvalidOperationException("The business-unit hierarchy is larger than one read; it cannot be verified.");
        }

        var map = new Dictionary<Guid, Guid?>();
        foreach (var unit in units)
        {
            var parent = unit.GetAttributeValue<EntityReference>(ParentBusinessUnitColumn)?.Id;
            map[unit.Id] = parent is { } p && p != Guid.Empty ? p : null;
        }

        return map;
    }

    /// <summary>
    /// The CUSTOMER subtree of <paramref name="ownerBusinessUnit"/>: its top-level business unit — the ancestor directly
    /// under the root — and every unit beneath it. For a ROOT-owned row it is the root unit ALONE (owner round 25 item 6,
    /// task 166 f1): under Model 1 the customers are the units beneath the root, so the root's own documents may use only
    /// the container the root itself stamps, never a customer's. Null — refuse — when the unit is unknown, its chain is
    /// broken, or the hierarchy has a cycle.
    /// </summary>
    internal static IReadOnlyCollection<Guid>? CustomerSubtree(Guid ownerBusinessUnit, IReadOnlyDictionary<Guid, Guid?> hierarchy)
    {
        if (!hierarchy.TryGetValue(ownerBusinessUnit, out var ownerParent))
        {
            return null;
        }

        if (ownerParent is null)
        {
            // The owner IS the root: only the root's own container (round 25 item 6). Before f1 this returned the whole
            // environment ("the operator level"), which let a Write holder on a root-owned row re-point it at any
            // customer's container.
            return [ownerBusinessUnit];
        }

        var customer = ownerBusinessUnit;
        var visited = new HashSet<Guid> { ownerBusinessUnit };
        while (hierarchy[customer] is { } parent)
        {
            if (!hierarchy.TryGetValue(parent, out var grandparent) || !visited.Add(parent))
            {
                return null;
            }

            if (grandparent is null)
            {
                break; // `parent` is the root: `customer` is the top-level unit.
            }

            customer = parent;
        }

        return SpeAdminTenantScope.CollectSelfAndDescendants(customer, hierarchy);
    }

    /// <summary>
    /// Is <paramref name="businessUnit"/> the unit <paramref name="subtreeRoot"/> or beneath it? One hierarchy read per
    /// scope (shared with the pointer check). Unknown unit, broken chain, cycle or a read fault → <see langword="false"/>
    /// (fail closed). Used by the reporting module's allowed-workspace check for a workspace bound to one customer
    /// (task 166 f1, owner round 25 item 6).
    /// </summary>
    internal async Task<bool> IsBusinessUnitInSubtreeAsync(Guid businessUnit, Guid subtreeRoot, CancellationToken ct = default)
    {
        if (businessUnit == Guid.Empty || subtreeRoot == Guid.Empty)
        {
            return false;
        }

        try
        {
            var hierarchy = await LoadBusinessUnitHierarchyAsync(ct).ConfigureAwait(false);
            var visited = new HashSet<Guid>();
            Guid? current = businessUnit;
            while (current is { } unit)
            {
                if (unit == subtreeRoot)
                {
                    return true;
                }

                if (!visited.Add(unit) || !hierarchy.TryGetValue(unit, out var parent))
                {
                    return false;
                }

                current = parent;
            }

            return false;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "[BUSINESS-UNIT] Whether {Unit} is beneath {Root} could not be read; answering no (fail closed).",
                businessUnit, subtreeRoot);
            return false;
        }
    }

    private async Task<bool> DocumentHangsOffAsync(
        Guid documentId, OwningSecureRecord owner, string drive, int depth, CancellationToken ct)
    {
        // The document's record links are the ONE canonical vocabulary (DocumentLinkFields — every sprk_document
        // record-link lookup, verified against live metadata). A link whose target this resolver cannot resolve to a
        // secure container simply does not match; it never widens what is honoured. An IP link (task 030, uac-r2 C1) is
        // refused by the resolver, so it never matches either: it can only leave a pointer unhonoured, never honour one.
        var columns = DocumentLinkFields.LogicalNames.Append(ParentDocumentColumn).ToArray();
        var row = await _entityService.RetrieveAsync("sprk_document", documentId, columns, ct).ConfigureAwait(false);
        if (row is null)
        {
            return false;
        }

        foreach (var (column, target) in DocumentLinkFields.All.Select(f => (f.LogicalName, f.TargetEntityLogicalName)))
        {
            if (row.GetAttributeValue<EntityReference>(column) is not { Id: var linkedId } || linkedId == Guid.Empty)
            {
                continue;
            }

            if (string.Equals(target, owner.EntityLogicalName, StringComparison.Ordinal) && linkedId == owner.RecordId)
            {
                return true;
            }

            try
            {
                var decision = await ResolveForRecordAsync(target, linkedId, ct).ConfigureAwait(false);
                if (decision.Outcome == ContainerDecisionOutcome.ResolvedSecure && IsSameContainer(decision.ContainerId, drive))
                {
                    return true;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                // One unresolvable link is not a match; the others may still be.
                _logger.LogInformation(ex,
                    "[DOCUMENT-POINTER] Link {Column} -> {Target} {LinkedId} of document {DocumentId} could not be resolved.",
                    column, target, linkedId, documentId);
            }
        }

        if (depth == 0 && row.GetAttributeValue<EntityReference>(ParentDocumentColumn) is { Id: var parentId }
            && parentId != Guid.Empty && parentId != documentId)
        {
            return await DocumentHangsOffAsync(parentId, owner, drive, depth: 1, ct).ConfigureAwait(false);
        }

        return false;
    }
}

/// <summary>
/// Where a document's file BELONGS (<see cref="RecordContainerResolver.DeriveDocumentContainersAsync"/>; task 166 f1).
/// </summary>
/// <param name="Decided">A container could be derived. When false the strict rule refuses and the migration reports it.</param>
/// <param name="AllowedContainers">Every container the file may live in: exactly one when <paramref name="IsSecure"/>.</param>
/// <param name="PrimaryContainer">The one a misplaced file is moved into. Decided without one (task 172): the containers a filed
/// email's file may be in are known, but its Access Permission is not, so nothing is moved.</param>
/// <param name="IsSecure">The derivation is a secure record's own container.</param>
/// <param name="Reason">Why — for logs and the migration report.</param>
public sealed record DocumentContainerDerivation(
    bool Decided,
    IReadOnlyList<string> AllowedContainers,
    string? PrimaryContainer,
    bool IsSecure,
    string Reason)
{
    /// <summary>Not decided, with the reason.</summary>
    public static DocumentContainerDerivation Undecided(string reason) => new(false, [], null, false, reason);

    /// <summary>Is <paramref name="drive"/> one of the allowed containers? Never true when not decided.</summary>
    public bool Allows(string? drive)
        => Decided && AllowedContainers.Any(c => RecordContainerResolver.IsSameContainerId(c, drive));

    /// <summary>
    /// word-add-in-r1 task 172: the one allowed container a filed email's own file belongs in, so the re-file pass moves it there from
    /// another allowed one (an email filed after it was stored, or narrowed since). <see langword="null"/>: it stays in any allowed
    /// container. Always null while <c>Communication:FiledEmailContainerSince</c> is unset.
    /// </summary>
    public string? MovesTo { get; init; }

    /// <summary>
    /// Task 172: a filed email's own file whose Access Permission could not be told, so <see cref="MovesTo"/> is not known. The re-file
    /// pass asks again. Never set while <c>Communication:FiledEmailContainerSince</c> is unset.
    /// </summary>
    public bool IsPlaceUnknown { get; init; }

    /// <summary>Task 172: does a file in <paramref name="drive"/> belong in another allowed container (<see cref="MovesTo"/>)?</summary>
    public bool MovesFrom(string? drive) => MovesTo is { } target && !RecordContainerResolver.IsSameContainerId(target, drive);

    /// <summary>
    /// #2159: derived for an UNFILED document (no record link and no parent document's filing applied): its owning business
    /// unit's container or the unfiled default.
    /// </summary>
    public bool Unfiled { get; init; }

    /// <summary>
    /// Task 172 (word-add-in-r1): not decided only because no business unit stamps a container: every record was read and none is
    /// secure (a contact or organization link owns no content and is not read). <see langword="false"/> for every other undecided
    /// outcome (a fault, a refusal, an ambiguous filing).
    /// </summary>
    public bool OrdinaryWithoutContainer { get; init; }

    /// <summary>Task 172: not decided because the document's records resolve to two different secure containers.</summary>
    public bool TwoSecureContainers { get; init; }

    /// <summary>
    /// #3390: not decided because the resolver REFUSED the document's filing as undecidable data — the 409 forms of
    /// <c>container_ancestor_ambiguous</c> and <c>container_ancestor_unresolved</c> (two secure roots, or a missing row above
    /// it) — with that code, and (spaarke-ip-module-r1 task 032c, uac-r2 C2) <c>container_ip_secure_family_not_supported</c>, a
    /// filing that reaches a secure IP family or right. <see langword="null"/> for every other outcome, including a failed read
    /// (the 503 form).
    /// </summary>
    public string? RefusalCode { get; init; }
}

/// <summary>
/// What <see cref="RecordContainerResolver.VerifyDocumentPointerForDeleteAsync"/> decided about a document's pointer for a
/// DELETE (R3 ISS-004 review, F1). The boolean pointer check cannot say which of "refused" and "could not check" it meant.
/// </summary>
internal enum DocumentPointerDeleteVerdict
{
    /// <summary>The pointer passes the rule in force: the BFF may follow it to delete the file.</summary>
    Verified,

    /// <summary>The pointer is refused (a mismatched or unbound item id, an unowned container, a container or item the rule refuses): keep the row, 409. Retrying cannot help.</summary>
    Refused,

    /// <summary>The check could not be made (Graph throttling or unavailable, a Dataverse fault, a timeout): keep the row, 503. Retrying can help.</summary>
    Fault,

    /// <summary>
    /// The rule refused only because the item is gone, and the row's bound item id equals the pointer, the drive is this
    /// stamp's and Graph answered 404: there is no file to delete, so the row may go. No file is touched on this path.
    /// </summary>
    FileAlreadyGone,
}
