using Microsoft.Extensions.DependencyInjection;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Dataverse.Models;
using Sprk.Bff.Api.Services.RecordCreation;

namespace Sprk.Bff.Api.Services.Ai.Nodes;

// ---------------------------------------------------------------------------
// Session-agnostic Layer-A action seam — UpdateRecord (task 031 / FR-07).
//
// Extracted VERBATIM from UpdateRecordNodeExecutor's private coercion + PATCH
// internals so the SAME logic is reachable WITHOUT a NodeExecutionContext (no
// playbook run, no chat session). Two callers share this core:
//   (a) UpdateRecordNodeExecutor — renders ConfigJson templates against its
//       NodeExecutionContext, THEN hands already-rendered values here.
//   (b) IActionSeam/ActionSeam (Services/Ai/PublicContracts) — supplies typed
//       values directly (no templates).
// The coercion behavior (typed Choice/Boolean/Number, legacy HeuristicParse,
// metadata-driven fail-loud FieldCoercionException) is byte-for-byte identical
// to the pre-031 executor internals — proven by task 030's characterization
// tests passing unmodified.
// ---------------------------------------------------------------------------

/// <summary>
/// A single field mapping whose template value has ALREADY been rendered by the caller.
/// Mirrors <see cref="FieldMappingEntry"/> minus the raw template — the core deals in
/// resolved values, not templates (the session-agnostic boundary).
/// </summary>
internal sealed record RenderedFieldMapping(
    string Field,
    FieldMappingType Type,
    string? RenderedValue,
    IReadOnlyDictionary<string, int>? Options);

/// <summary>A lookup field whose target id has already been rendered by the caller.</summary>
internal sealed record RenderedLookup(
    string Field,
    string TargetEntity,
    string RenderedTargetId);

/// <summary>Session-agnostic input for a record update — all values pre-rendered/typed.</summary>
/// <remarks>
/// <para><paramref name="ImpersonateSystemUserId"/> (task 031): OPTIONAL Dataverse <c>systemuserid</c> to run the PATCH
/// AS (MSCRMCallerID impersonation). Null = app-only. <see cref="Guid.Empty"/> is refused with an
/// <see cref="ArgumentException"/> before the PATCH is sent (task 104, fail closed). Two callers supply it: the Job B
/// apply seam (<c>ActionSeam</c>, the confirming user) and, since #2257 (owner round 123, "run as the user"), the Update
/// Record node on a run a person started (the run's user). A system run leaves it null.</para>
/// <para><paramref name="PayloadSource"/> (#2257 fix round 1): who built the payload. The default,
/// <see cref="UpdateRecordPayloadSource.Configuration"/>, is fail closed: the payload is asked
/// <c>InheritedAccessPermission.RefuseAppOnlyWrite</c> whatever identity the write runs as. Only
/// <see cref="UpdateRecordPayloadSource.ConfirmedProposal"/> with an impersonated user skips it.</para>
/// </remarks>
internal sealed record UpdateRecordActionInput(
    string EntityLogicalName,
    Guid RecordId,
    IReadOnlyList<RenderedFieldMapping>? FieldMappings,
    IReadOnlyDictionary<string, string?>? LegacyFields,
    IReadOnlyList<RenderedLookup>? Lookups,
    Guid? ImpersonateSystemUserId = null,
    UpdateRecordPayloadSource PayloadSource = UpdateRecordPayloadSource.Configuration);

/// <summary>
/// Who built an <see cref="UpdateRecordActionInput"/>'s payload, which decides whether it is asked the deny-lists of
/// <c>InheritedAccessPermission.RefuseAppOnlyWrite</c> (#2257 fix round 1, main-session decision).
/// </summary>
internal enum UpdateRecordPayloadSource
{
    /// <summary>
    /// A configuration (a playbook author, who may not be the person running it) or a model built the payload: it is asked
    /// the refusal whatever identity the write runs as, impersonated or app-only. The Update Record node's payload. The
    /// default, so a new caller is fail closed.
    /// </summary>
    Configuration = 0,

    /// <summary>
    /// The person the write impersonates confirmed this exact payload (the Job B apply through <c>ActionSeam</c>): their own
    /// edit, decided by their Dataverse privileges and field security. Without an impersonated user it is still refused.
    /// </summary>
    ConfirmedProposal = 1,
}

/// <summary>
/// Session-agnostic core that coerces already-rendered field values to their Dataverse
/// CLR types and PATCHes the record. Constructed inline by the executor (from its own
/// injected fields) and by <c>ActionSeam</c> (from its own injected fields) — never
/// injected into the executor (its constructor is frozen per task 031).
/// </summary>
internal sealed class UpdateRecordActionCore
{
    private readonly IFieldMappingDataverseService _fieldMappingService;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger _logger;

    public UpdateRecordActionCore(
        IFieldMappingDataverseService fieldMappingService,
        IServiceScopeFactory scopeFactory,
        ILogger logger)
    {
        _fieldMappingService = fieldMappingService;
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    /// <summary>
    /// Coerces the input's field values and PATCHes the record. Returns the exact set of
    /// payload keys written (used by callers for their result's <c>fieldsUpdated</c>).
    /// </summary>
    /// <exception cref="FieldCoercionException">
    /// Thrown (fail-loud, FR-C1) when a <c>type:"string"</c> mapping targets a
    /// metadata-confirmed Choice column with an unmatchable value. Callers catch this and
    /// surface a validation-shaped failure BEFORE the PATCH is issued.
    /// </exception>
    public async Task<IReadOnlyList<string>> UpdateAsync(
        UpdateRecordActionInput input,
        CancellationToken cancellationToken)
    {
        var updatePayload = new Dictionary<string, object?>();

        if (input.FieldMappings is { Count: > 0 })
        {
            // Metadata-driven coercion (R5 task 030): resolve the target entity's column
            // metadata ONCE per run when at least one mapping declares type:"string" —
            // String-typed mappings targeting a Choice/Boolean/Number column are coerced
            // against the real column type instead of passed through verbatim.
            EntityMetadataDto? entityMetadata = null;
            if (input.FieldMappings.Any(m => m.Type == FieldMappingType.String))
            {
                entityMetadata = await ResolveEntityMetadataAsync(
                    input.EntityLogicalName, cancellationToken).ConfigureAwait(false);
            }

            foreach (var mapping in input.FieldMappings)
            {
                if (string.IsNullOrWhiteSpace(mapping.Field)) continue;

                var coercedValue = CoerceFieldValue(mapping, entityMetadata, _logger);
                updatePayload[mapping.Field] = coercedValue;
            }
        }
        else if (input.LegacyFields is { Count: > 0 })
        {
            // LEGACY PATH: flat fields dict with heuristic type parsing
            foreach (var (fieldName, renderedValue) in input.LegacyFields)
            {
                updatePayload[fieldName] = HeuristicParse(renderedValue);
            }
        }

        // Handle lookup fields with @odata.bind syntax. The target's entity set is read from metadata (#2091 round 4: a
        // guessed plural is wrong for sprk_analysis → sprk_analysises and every -y table), once per target table per run.
        if (input.Lookups is { Count: > 0 } lookups && lookups.Any(l => Guid.TryParse(l.RenderedTargetId, out _)))
        {
            using var metadataScope = _scopeFactory.CreateScope();
            var entities = metadataScope.ServiceProvider.GetService<IGenericEntityService>()
                ?? throw new InvalidOperationException(
                    "No IGenericEntityService is registered, so a lookup's entity set cannot be read; the record was not written.");
            var entitySets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var lookup in lookups)
            {
                if (Guid.TryParse(lookup.RenderedTargetId, out var targetGuid))
                {
                    if (!entitySets.TryGetValue(lookup.TargetEntity, out var entitySetName))
                    {
                        entitySetName = await entities.GetEntitySetNameAsync(lookup.TargetEntity, cancellationToken).ConfigureAwait(false);
                        entitySets[lookup.TargetEntity] = entitySetName;
                    }

                    updatePayload[$"{lookup.Field}@odata.bind"] = $"/{entitySetName}({targetGuid})";
                }
            }
        }

        // Task 039 (FR-38): on a search-indexed table both index columns are the SERVER's (step 8 of the create writes them from
        // the owning business unit). A mapping, default or confirmed proposal that names either has it dropped — never refused,
        // and not written — so the row's index stays as it is (and fieldsUpdated does not list it).
        // Round 2 (S5): nothing left to write means no write is asked of Dataverse (not even an empty one) and none of the reads
        // or after-write steps run; a payload that was empty before the drop is not affected (DropSearchIndexFromUpdate).
        if (RecordTableRules.DropSearchIndexFromUpdate(
                input.EntityLogicalName, input.RecordId, updatePayload,
                input.PayloadSource == UpdateRecordPayloadSource.ConfirmedProposal
                    ? RecordTableRules.SearchIndexOriginCaller
                    : RecordTableRules.SearchIndexOriginMapping,
                _logger).Emptied)
        {
            return [];
        }

        // unified-access-control-r2 task 189 fix round C (K5): a payload that is not a confirmed proposal written AS its
        // confirming user (see #2257 below: the Update Record node's, whoever runs the playbook, and the action seam's without
        // an impersonated user) never writes a document's Access Permission or its own-narrowing record; only the document
        // rule's writers do. Refused before anything is written. Task 188 round 4e: nor its D7 link columns
        // (sprk_parentdocument, sprk_relatedcommunication), set, cleared or bound (InheritedAccessPermission.DocumentLinkColumns).
        // #2251: nor any row of a table whose rows are access (grants, membership, ethical walls; AccessTables), nor a secure
        // root's secure flag, access columns or container (SecureRootColumns); #2253: nor a non-root table's access columns
        // (AccessColumns), nor a table name that is not a bare identifier.
        // #2257 fix round 1 (main-session decision): a payload built by configuration or a model — the Update Record node's,
        // whoever runs the playbook — is asked the refusal even when the write impersonates the person who started the run:
        // the author of the payload may not be that person. Only a confirmed proposal (ActionSeam's Job B apply, the
        // confirming user's own edit) written AS that user skips it, and runs under that user's own Dataverse privileges,
        // which decide it. Fix round 2 (K4): Guid.Empty is no person.
        // Master merge after #2253: the refusal is asked as WriteIdentity.AppOnly (every set) even when the run writes AS a
        // person. WriteIdentity.Caller (the pre-#2251 sets only) is the field-mapping push's, which #2253 leaves to its
        // caller's own privileges; a playbook payload is built by configuration or a model, not by the runner, so the
        // runner's own rights are not the only lock on it (PlaybookRunIdentityTests).
        // #2250 (owner decision, option 2): every payload that reaches this refusal is asked as WriteIdentity.Playbook, which
        // also refuses a root's Assigned-To columns, so neither a playbook nor a model causes an Assigned-To grant. That is the
        // Update Record node's payload (Configuration) AND a confirmed proposal no person confirmed (no impersonated user, or
        // Guid.Empty): written app-only, it is configuration- or model-built, so it gets the playbook rule (uac-r2 review).
        // Only a proposal confirmed and written AS its person skips the refusal; that person's own privileges decide it.
        if ((input.PayloadSource != UpdateRecordPayloadSource.ConfirmedProposal
                || input.ImpersonateSystemUserId is not { } confirmingUser || confirmingUser == Guid.Empty)
            && InheritedAccessPermission.RefuseAppOnlyWrite(
                input.EntityLogicalName, updatePayload.Keys, InheritedAccessPermission.WriteIdentity.Playbook, _logger) is { } documentRefusal)
        {
            // Every refusal here is about an update to an existing row (EB-D-207's writer-only column, an access column, an
            // access table...): not the owner constructor, whose message is about a create's owner (DEF-057). The update's own
            // words, the same as the fixed-after-create refusal below.
            throw RecordOwnerUnresolvedException.UpdateNotWritten(input.EntityLogicalName, documentRefusal);
        }

        // spaarke-rules-engine-r1 task 305 (FR-14; uac-r2 U1 option A): a proposal confirmed and written AS its person skips the full
        // refusal above, but not a writer-only column (RecordTableRule.WriterOnlyColumns: an event's engine stamps, an invoice's AP export
        // claim, a procedure version's publish stamp). It is asked the column check alone, as every other writer that writes AS the
        // person is (the chat update tool, the child-record update, the re-file), so IActionSeam.UpdateRecordAsync refuses them too.
        if (RecordTableRules.RefuseWriterOnlyColumns(input.EntityLogicalName, updatePayload.Keys) is { } writerOnlyColumn)
        {
            throw RecordOwnerUnresolvedException.UpdateNotWritten(input.EntityLogicalName, writerOnlyColumn);
        }

        // The core record pair (sprk_corerecordtype + sprk_corerecordid) is fixed after create on BFF update paths
        // (RecordTableRule.FixedAfterCreateColumns): asked of every payload, a confirmed proposal included, on its shape alone,
        // before any row is read or written. On a Signal the refusal above answers first for the app-only payloads.
        if (RecordTableRules.RefuseFixedAfterCreateColumns(input.EntityLogicalName, updatePayload.Keys) is { } fixedRefusal)
        {
            // Not the owner constructor: its message is about a create's owner. The update's own words, the same as the chat tool's.
            throw new RecordOwnerUnresolvedException(input.EntityLogicalName, fixedRefusal.RefusalCode!,
                $"The update was NOT written: {fixedRefusal.Reason} ({fixedRefusal.RefusalCode}).");
        }

        // Task 048 (owner decision 2026-11-04, D-204 extended to updates): a Signal, a Decision Record and a Budget Revision are
        // changed only by their writers (RecordTableRule.CreatedOnlyByItsWriter, the list the general create refuses). Refused
        // whole, for every payload source and identity (the node and the action seam alike), before any row is read or written.
        if (RecordTableRules.RefuseWriterOnlyTableUpdate(input.EntityLogicalName) is { } writerOnly)
        {
            throw new RecordOwnerUnresolvedException(input.EntityLogicalName, writerOnly.RefusalCode!, writerOnly.Reason!);
        }

        // The message columns of a communication are written only by the services that own message rows: refused whole for every
        // payload source and identity, a proposal confirmed and written as its person included, before any row is read or written.
        if (RecordTableRules.RefuseMessageColumns(input.EntityLogicalName, updatePayload.Keys) is { } messageColumn)
        {
            throw RecordOwnerUnresolvedException.UpdateNotWritten(input.EntityLogicalName, messageColumn);
        }

        // spaarkeai-word-add-in-r1 task 156c (invariant E-1; access reviewer ruling "(a)"): a change to a document's link columns is
        // asked THE email-document write gate before anything else is read or written. Only a write that changes no link
        // (Unchanged) and a document that keeps its own re-file (OwnRefile) go on; every other decision, a gate fault and a host
        // without the gate are refused with the chat tool's code and words, which name no communication. On a run AS a person the
        // document is read as that person first, so one they cannot see gets this core's not-found before the gate reads app-only.
        if (await RefuseEmailDocumentLinkChangeAsync(input, updatePayload, cancellationToken).ConfigureAwait(false) is { } linkRefusal)
        {
            throw linkRefusal;
        }

        // ebilling-r1 DEF-022 (#2056): an invoice or invoice line names exactly one core record, a line regards its invoice's,
        // and an invoice re-file keeps its lines (D-96) — decided BEFORE the PATCH on the stored lookups (read as the app)
        // overlaid with this payload. A refusal writes nothing and throws the guard's stable code (as an owner refusal does).
        // Task 045b: asked BEFORE the pair planner below, so a family row's refusal keeps its own code; the planner never writes
        // a lookup this guard decides on (it writes the pair and its display columns only), so the decision is the same.
        if (InvoiceFamilyCoreRecordGuard.GuardedLookups(input.EntityLogicalName) is not null)
        {
            using var familyScope = _scopeFactory.CreateScope();
            var guardEntities = familyScope.ServiceProvider.GetService<IGenericEntityService>();
            if (await InvoiceFamilyCoreRecordGuard.CheckGenericUpdateAsync(
                    input.EntityLogicalName, input.RecordId, updatePayload,
                    guardEntities, cancellationToken,
                    writeIsImpersonated: input.ImpersonateSystemUserId is not null,
                    // Task 045g: on a person's run, a refusal of rules 1-3 is decided on the rows as that person reads them.
                    asPerson: OwnedChildWrite.PersonRowReader(
                        familyScope.ServiceProvider.GetService<Sprk.Bff.Api.Services.Communication.IImpersonatedCommunicationQuery>(),
                        guardEntities, input.ImpersonateSystemUserId)).ConfigureAwait(false)
                is { RefusalCode: { } familyCode })
            {
                // Code only: the guard read as the app, so its reason can name records the caller has not read.
                throw InvoiceFamilyCoreRecordGuard.RefusalException(input.EntityLogicalName, familyCode);
            }
        }

        // Task 045b (owner decision 4 of 2026-11-04; rulings Q2, Q4, Q7): the ADR-024 pair is kept whole and in step (the update
        // planner, with the app-only reader this core already uses for the invoice-family guard) BEFORE the filing gate below and
        // the write, so they see the pair as it will be written. The planner adds no check (UAC-r2, 2026-11-07); the same call then
        // decides a sent regarding record URL (task 045f; on a person's run, on the row as that person reads it). A failed read
        // refuses.
        if (OwnedChildWrite.RegardingPairWriteApplies(input.EntityLogicalName, updatePayload)) // task 045f: a record URL too
        {
            using var pairScope = _scopeFactory.CreateScope();
            var pairEntities = pairScope.ServiceProvider.GetService<IGenericEntityService>();
            var personQuery = pairScope.ServiceProvider.GetService<Sprk.Bff.Api.Services.Communication.IImpersonatedCommunicationQuery>();
            updatePayload = await OwnedChildWrite.KeepRegardingPairWholeAppOnlyAsync(
                    pairEntities, input.EntityLogicalName, input.RecordId,
                    updatePayload, "UpdateRecord", _logger, cancellationToken,
                    movedDisplayRecord: OwnedChildWrite.MovedDisplayReader(personQuery, pairEntities, input.ImpersonateSystemUserId),
                    storedRowAsPerson: OwnedChildWrite.PersonStoredRowReader(
                        personQuery, pairEntities, input.ImpersonateSystemUserId, input.EntityLogicalName, input.RecordId))
                .ConfigureAwait(false);
        }

        // Task 045d (owner ruling Q8 (a); owner, 2026-11-12, option (b)): an invoice-family row whose own core lookup this update
        // sets or clears takes the resolver fields of the record it will name, in this same PATCH (after the pair planner so they
        // win). The stored row and the catalog are read app-only; the name and number as the planner reads a moved pair's
        // display (MovedDisplayReader): as the person the run acts as, cleared when they may not read it, and cleared with no
        // person (never derived app-only). A derive that cannot be done is refused as the guard above refuses: its code only.
        if (InvoiceFamilyCoreRecordGuard.ColumnsToRead(input.EntityLogicalName) is not null)
        {
            using var familyFieldsScope = _scopeFactory.CreateScope();
            var familyEntities = familyFieldsScope.ServiceProvider.GetService<IGenericEntityService>();
            var familyFields = await OwnedChildWrite.KeepInvoiceFamilyResolverFieldsAppOnlyAsync(
                    familyEntities, input.EntityLogicalName, input.RecordId,
                    updatePayload, "UpdateRecord",
                    OwnedChildWrite.MovedDisplayReader(
                        familyFieldsScope.ServiceProvider.GetService<Sprk.Bff.Api.Services.Communication.IImpersonatedCommunicationQuery>(),
                        familyEntities, input.ImpersonateSystemUserId),
                    _logger, cancellationToken,
                    writeIsImpersonated: input.ImpersonateSystemUserId is not null)
                .ConfigureAwait(false);
            if (familyFields.RefusalCode is { } derivedCode)
                throw InvoiceFamilyCoreRecordGuard.RefusalException(input.EntityLogicalName, derivedCode);
            updatePayload = familyFields.Payload;
        }

        // Rules-engine task 405ag: a change of an Action that the lock below lets through; once written, the Action's engine rows are read once more.
        var acceptedChange = new Sprk.Bff.Api.Services.Rules.Execution.EngineEventAcceptedChange();

        async Task Patch(CancellationToken ct)
        {
            // ebilling-r1 #2081: an invoice or line is written UPDATE-ONLY (If-Match: *, impersonation kept). The guard above
            // checked that the row exists; a row deleted since must not be re-created by the upsert. Refused like the guard.
            if (InvoiceFamilyCoreRecordGuard.IsUpdateOnlyTarget(input.EntityLogicalName))
            {
                // #2799 (uac-r2): on a person's run, a locked invoice-family column is checked AS THAT PERSON (the probe, naming
                // them) and written AS THE APP; a run with no person, or a write with no locked column, keeps its single write.
                using var lockedScope = input.ImpersonateSystemUserId is not null ? _scopeFactory.CreateScope() : null;
                if (await InvoiceFamilyLockedWrite.UpdateExistingSplitAsync(
                        _fieldMappingService, input.EntityLogicalName, input.RecordId, updatePayload,
                        input.ImpersonateSystemUserId, notFoundAsReadFailed: input.ImpersonateSystemUserId is not null,
                        InvoiceFamilyLockedWrite.RightsOfPrincipal(
                            lockedScope?.ServiceProvider.GetService<Sprk.Bff.Api.Infrastructure.ExternalAccess.CallerRecordAccessProbe>(),
                            input.ImpersonateSystemUserId ?? Guid.Empty),
                        _logger, ct)
                        .ConfigureAwait(false) is { } gone)
                {
                    throw InvoiceFamilyLockedWrite.RefusalException(input.EntityLogicalName, gone);
                }

                return;
            }

            // Every other table is written UPDATE-ONLY too: this node updates an existing record and never creates one. An id
            // that names no row writes nothing and is refused, as the generic update handler refuses it.
            // spaarke-ip-module-r1 DEF-60 (#4666): an edit of an inventor link or ownership row marks it LOCAL in the same write, as every
            // other update path does. The mark is the server's column: every refusal above judged the payload without it, it joins only what
            // is written here (the one write of the plain update and of the re-file), and fieldsUpdated names the caller's own columns.
            try
            {
                await _fieldMappingService.UpdateExistingRecordFieldsAsync(
                    input.EntityLogicalName,
                    input.RecordId,
                    OwnedChildWrite.WithServerMarks(input.EntityLogicalName, updatePayload),
                    input.ImpersonateSystemUserId,
                    ct).ConfigureAwait(false);
            }
            catch (KeyNotFoundException)
            {
                throw DataverseUpdateHandler.RecordNotFoundRefusal(
                    input.EntityLogicalName, input.ImpersonateSystemUserId, DataverseUpdateHandler.CarriesLookupBind(updatePayload.Keys));
            }
            finally
            {
                // #4817: a contact or an organization carries a standing grant, so the request (if any) forgets what it read of it.
                // This core's constructor is frozen (task 031), so the accessor comes from a scope.
                if (Sprk.Bff.Api.Infrastructure.ExternalAccess.RequestAccessMemo.CarriesStandingGrant(input.EntityLogicalName))
                {
                    using var requestScope = _scopeFactory.CreateScope();
                    Sprk.Bff.Api.Infrastructure.ExternalAccess.RequestAccessMemo.ForgetAfterRecordWrite(
                        requestScope.ServiceProvider.GetService<IHttpContextAccessor>()?.HttpContext, input.EntityLogicalName);
                }
            }

            Sprk.Bff.Api.Services.Rules.Execution.EngineEventRegardingLock.SignalAfterWrite(acceptedChange, _logger);
        }

        // Task 146: a lookup that FILES a child table under a record (a document onto a matter, an event onto a
        // secure project) is a reparent — the child's owner is re-derived over every parent it will have
        // (secure-if-any) BEFORE the PATCH, and reassigned when it moves. A refusal writes nothing and throws
        // RecordOwnerUnresolvedException (ActionSeam returns it as a typed failure; the node executor fails the node).
        // The resolver is a singleton; it is resolved from the scope factory because this core's constructor is
        // frozen (task 031).
        // Task 158 (owner round 6): a work assignment or project filed under a secure matter or project is secured. Whether
        // the record this update files it under is secure must be readable, or nothing is written — the same refusal as an
        // unresolved owner (ActionSeam returns it as a typed failure; the node executor fails the node).
        if (Sprk.Bff.Api.Services.Access.SecureRootInheritance.Inherits(input.EntityLogicalName))
        {
            using var gateScope = _scopeFactory.CreateScope();
            var gate = gateScope.ServiceProvider.GetService<Sprk.Bff.Api.Services.Access.SecureRootFilingGate>();
            var refusal = gate is null
                ? (Sprk.Bff.Api.Services.Access.SecureRootInheritance.FilingColumnsOf(input.EntityLogicalName.Trim().ToLowerInvariant())
                        .Overlaps(updatePayload.Keys.Select(Sprk.Bff.Api.Services.Access.SecureRootInheritance.NormalizeColumn))
                    ? RecordOwnerResolution.Refused(RecordOwnerRefusal.ParentUndetermined,
                        "whether the record it would be filed under is secure cannot be checked here, so it was not written")
                    : null)
                : await gate.CheckAsync(input.EntityLogicalName, input.RecordId, updatePayload, cancellationToken).ConfigureAwait(false);
            if (refusal is not null)
                throw new RecordOwnerUnresolvedException(input.EntityLogicalName, refusal);
        }

        // A filing lookup bound to something that names no row of its target is refused here, before anything is read or
        // written (#2091 round 3; RecordOwnerUnresolvedException, like an unresolved owner).
        var parentChanges = ParentChangesOf(input, updatePayload);

        // fm task 056 (owner 2026-11-22, Q5): a private message is never filed or moved to another thread, by any payload source
        // (a confirmed proposal written as its person included). An update that sets only a typed regarding that is no ownership
        // parent, or only the regarding pair, is either a plain PATCH or a reparent the reparent's own rule does not see as a
        // filing, so the rule is asked here, on the columns this PATCH sends, for both paths, after the bind check above and
        // before anything is written (app-only read; a fault, or no app-only reader, refuses). The scope is made only for an
        // update the guard reads for.
        if (Sprk.Bff.Api.Services.Communication.Access.PrivateMessageWriteGuard.Triggers(input.EntityLogicalName, updatePayload.Keys))
        {
            using var privateScope = _scopeFactory.CreateScope();
            if (await Sprk.Bff.Api.Services.Communication.Access.PrivateMessageWriteGuard.RefuseUpdateAsync(
                    privateScope.ServiceProvider.GetService<IGenericEntityService>(), input.EntityLogicalName, input.RecordId,
                    updatePayload.Keys, _logger, cancellationToken).ConfigureAwait(false) is { } privateRefusal)
            {
                throw Sprk.Bff.Api.Services.Communication.Access.PrivateMessageWriteGuard.UpdateRefused(input.EntityLogicalName, privateRefusal);
            }
        }

        // rules-engine task 408b (uac-r2 ruling 2026-12-11): an engine or system event's right, family and type are fixed after create,
        // by any payload source (a confirmed proposal written as its person included), asked on the columns this PATCH sends, before
        // anything is written (app-only read; a fault, or no app-only reader, refuses). The scope is made only for an update it reads for.
        // Task 405ag: and an Action deadlines were made from keeps them too. On a person's run a row they cannot read gets no such answer: Dataverse
        // answers the write. This node writes on no row version, so it gives no way back.
        if (Sprk.Bff.Api.Services.Rules.Execution.EngineEventRegardingLock.Triggers(input.EntityLogicalName, updatePayload.Keys))
        {
            using var lockScope = _scopeFactory.CreateScope();
            var lockEntities = lockScope.ServiceProvider.GetService<IGenericEntityService>();
            if (await Sprk.Bff.Api.Services.Rules.Execution.EngineEventRegardingLock.RefuseUpdateAsync(
                    lockEntities, input.EntityLogicalName, input.RecordId, updatePayload,
                    Sprk.Bff.Api.Services.Rules.Execution.RenewalTaskCloseGuard.AsPerson(
                        lockScope.ServiceProvider.GetService<Sprk.Bff.Api.Services.Communication.IImpersonatedCommunicationQuery>(),
                        lockEntities, input.ImpersonateSystemUserId, input.EntityLogicalName, input.RecordId),
                    _logger, cancellationToken, accepted: acceptedChange).ConfigureAwait(false) is { } lockRefusal)
            {
                // uac-r2 pass 1 (F1-a): a row the lock's read did not find is answered as this node's update-only write answers one.
                throw lockRefusal.RefusalCode == Sprk.Bff.Api.Services.Rules.Execution.EngineEventRegardingLock.NotFound
                    ? DataverseUpdateHandler.RecordNotFoundRefusal(
                        input.EntityLogicalName, input.ImpersonateSystemUserId, DataverseUpdateHandler.CarriesLookupBind(updatePayload.Keys))
                    : Sprk.Bff.Api.Services.Rules.Execution.EngineEventRegardingLock.UpdateRefused(input.EntityLogicalName, lockRefusal);
            }
        }

        // rules-engine task 405b (#4428, uac-r2 ruling 2026-12-22): a renewal due or grace Task, and an engine Task whose type records an Action when it is
        // completed, is completed on the closure route only. On a person's run a row they cannot read is not refused here: Dataverse answers the write, as before. A write that completes no event reads nothing.
        if (Sprk.Bff.Api.Services.Rules.Execution.RenewalTaskCloseGuard.SetsCompleted(input.EntityLogicalName, updatePayload))
        {
            using var renewalScope = _scopeFactory.CreateScope();
            var renewalEntities = renewalScope.ServiceProvider.GetService<IGenericEntityService>();
            if (await Sprk.Bff.Api.Services.Rules.Execution.RenewalTaskCloseGuard.RefuseUpdateAsync(
                    renewalEntities,
                    renewalScope.ServiceProvider.GetService<Microsoft.Extensions.Options.IOptions<Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip.IpRenewalsOptions>>(),
                    renewalScope.ServiceProvider.GetService<Sprk.Bff.Api.Services.Rules.Closures.ClosureReleaseInForce>(),
                    input.EntityLogicalName, input.RecordId, updatePayload,
                    Sprk.Bff.Api.Services.Rules.Execution.RenewalTaskCloseGuard.AsPerson(
                        renewalScope.ServiceProvider.GetService<Sprk.Bff.Api.Services.Communication.IImpersonatedCommunicationQuery>(),
                        renewalEntities, input.ImpersonateSystemUserId, input.EntityLogicalName, input.RecordId),
                    _logger, cancellationToken).ConfigureAwait(false) is { } renewalRefusal)
            {
                throw Sprk.Bff.Api.Services.Rules.Execution.RenewalTaskCloseGuard.UpdateRefused(input.EntityLogicalName, renewalRefusal);
            }
        }

        // #2091: a write that may re-file the row (the ONE predicate, RecordReparent.MayRefile) runs the ONE step after a
        // re-file (SecureChildReconciler.AfterRefileAsync), as every other re-file writer does. Whether the row was isolated
        // is read BEFORE the write (once more after a fault — a timeout included — then handed to the step as a fault): a move
        // OUT releases only from a row that was. Only the caller's own cancellation ends the write here. The reconciler is
        // scoped and this core's constructor is frozen (task 031), so it comes from a scope.
        var refiledTable = input.EntityLogicalName.Trim().ToLowerInvariant();
        var mayRefile = RecordReparent.MayRefile(refiledTable, parentChanges);
        using var refileScope = mayRefile ? _scopeFactory.CreateScope() : null;
        var children = refileScope?.ServiceProvider.GetService<Sprk.Bff.Api.Services.Access.SecureChildReconciler>();
        if (mayRefile && children is null)
        {
            // Every host registers it (ExternalAccessModule); a composition without it leaves a re-filed row's sharing as it
            // was, so say so loudly rather than skip it silently.
            _logger.LogError(
                "UpdateRecord re-filed {EntityType} {RecordId} but no SecureChildReconciler is registered: its sharing and the rows "
                + "filed under it were NOT reconciled after the move (#2091)",
                refiledTable, input.RecordId);
        }

        var wasIsolated = children is not null
            ? await Sprk.Bff.Api.Services.Access.RefileIsolationRead.BeforeWriteAsync(children, refiledTable, input.RecordId, cancellationToken)
                .ConfigureAwait(false)
            : null;

        // #2091 round 4: the reparent reads the row; a change that moves none of its parents (a rebind onto the parent it
        // holds) is written and is no re-file, so the step does not run.
        var refiled = false;
        RecordOwnerResolution? refiledBy = null;
        Sprk.Bff.Api.Services.Access.SecureRemovalCaller? secureExitCaller = null;
        RecordOwnerResolution? plainFiling = null;
        if (parentChanges.Count == 0)
        {
            // Task 158 part 3e (owner 2026-12-06, option A): a write of a communication's filing that moves no parent — a regarding
            // lookup that is no ownership parent, the regarding pair, or the association status — runs the email-document mirror's
            // session around it, with the person this update runs AS (none for a system run: the mirror's no-person rule). The
            // mirror is Scoped and this core's constructor is frozen (task 031), so it comes from a scope; a host without it
            // writes alone, as every plain writer does.
            var regardingLinks = RecordReparent.RegardingLinksSetIn(input.EntityLogicalName, updatePayload);
            var status = RecordReparent.AssociationStatusSetIn(input.EntityLogicalName, updatePayload);
            var pair = RecordReparent.RegardingPairWrittenIn(input.EntityLogicalName, updatePayload);
            using var mirrorScope = Sprk.Bff.Api.Services.Communication.EmailDocumentFilingMirror.AppliesTo(input.EntityLogicalName)
                                    && (regardingLinks.Count > 0 || status is not null || pair.SetsEither)
                ? _scopeFactory.CreateScope()
                : null;
            if (mirrorScope?.ServiceProvider.GetService<Sprk.Bff.Api.Services.Communication.EmailDocumentFilingMirror>() is { } mirror)
            {
                plainFiling = await mirror.AroundPlainWriteAsync(
                    new RecordReparent
                    {
                        EntityLogicalName = input.EntityLogicalName,
                        RecordId = input.RecordId,
                        ParentChanges = parentChanges,
                        RegardingLinksSet = regardingLinks,
                        AssociationStatusSet = status,
                        RegardingPairWritten = pair,
                        SecureExitCaller = input.ImpersonateSystemUserId is { } person
                            ? Sprk.Bff.Api.Services.Access.SecureRemovalCaller.ForImpersonatedUser(
                                person, mirrorScope.ServiceProvider.GetService<Sprk.Bff.Api.Services.Access.IDataverseRecordShareService>())
                            : null,
                    },
                    current: null,
                    async token =>
                    {
                        await Patch(token).ConfigureAwait(false);
                        return true;
                    },
                    cancellationToken).ConfigureAwait(false);
                if (plainFiling.IsRefused)
                {
                    // As the re-file below answers the mirror's refusal: nothing was written.
                    throw plainFiling.MirrorTargetUnavailable
                        ? DataverseUpdateHandler.RecordNotFoundRefusal(
                            input.EntityLogicalName, input.ImpersonateSystemUserId, refersToOtherRecord: true)
                        : new RecordOwnerUnresolvedException(input.EntityLogicalName, plainFiling);
                }
            }
            else
            {
                await Patch(cancellationToken);
            }
        }
        else
        {
            using var scope = _scopeFactory.CreateScope();
            var ownership = scope.ServiceProvider.GetRequiredService<IRecordOwnershipResolver>();
            var directOwner = scope.ServiceProvider.GetService<Sprk.Bff.Api.Services.Communication.Access.DirectMessageOwnerStep>();
            var reparent = await ownership.ReparentAsync(
                new RecordReparent
                {
                    EntityLogicalName = input.EntityLogicalName,
                    RecordId = input.RecordId,
                    ParentChanges = parentChanges,
                    CallerSystemUserId = input.ImpersonateSystemUserId,
                    // fm task 054 piece 3b: the one unfile rule every re-file writer takes (an eligible Direct message returns
                    // to the Direct team; any other communication linked to nothing goes to its creator's team or keeps its owner, #2722). An update that impersonates
                    // nobody keeps the acting-user rule, so with no person named it is refused as before.
                    WhenUnfiled = Sprk.Bff.Api.Services.Communication.Access.DirectMessageOwnerStep.UnfiledOwnershipFor(
                        input.EntityLogicalName, actsForAPerson: input.ImpersonateSystemUserId is not null, directOwner),
                    RegardingLinksSet = RecordReparent.RegardingLinksSetIn(input.EntityLogicalName, updatePayload),
                    UnfileRuleColumnsWritten = RecordReparent.UnfileRuleColumnsWrittenIn(input.EntityLogicalName, updatePayload),
                    // Task 158 part 3d: the regarding pair the update writes (a switch of the primary runs the mirror).
                    RegardingPairWritten = RecordReparent.RegardingPairWrittenIn(input.EntityLogicalName, updatePayload),
                    // Task 158 fix round 2 (item G): a status CLEAR that reaches this branch carries the filing PATCH's signal,
                    // so the mirror runs and finishes (a marker C carries is cleared).
                    // Task 158 (review): the status the update SETS is carried too, so the mirror judges the row with the status it
                    // is saved with (a write that sets Resolved and sends any null moves no parent but takes this branch).
                    AssociationStatusSet = RecordReparent.AssociationStatusSetIn(input.EntityLogicalName, updatePayload),
                    AssociationStatusCleared = RecordReparent.AssociationStatusClearedIn(input.EntityLogicalName, updatePayload),
                    // Task 146 c1-r1, owner round 13 item 8: a move out of a secure root (F3) is asked of the user this
                    // update IMPERSONATES — the person it acts for — with RetrievePrincipalAccess asked as that user. An
                    // update that impersonates nobody (a system run's playbook node) passes no caller and is refused such
                    // a move.
                    SecureExitCaller = secureExitCaller = input.ImpersonateSystemUserId is { } person
                        ? Sprk.Bff.Api.Services.Access.SecureRemovalCaller.ForImpersonatedUser(
                            person, scope.ServiceProvider.GetService<Sprk.Bff.Api.Services.Access.IDataverseRecordShareService>())
                        : null,
                },
                Patch,
                cancellationToken).ConfigureAwait(false);
            if (reparent.IsRefused)
            {
                // Task 154 (review M5, R1-K2): a record the communication's email documents would be filed to that the person may
                // not read or append to is answered as a record this update refers to that is not found (the body a missing bind
                // target gets), as the generic update handler answers it.
                throw reparent.MirrorTargetUnavailable
                    ? DataverseUpdateHandler.RecordNotFoundRefusal(
                        input.EntityLogicalName, input.ImpersonateSystemUserId, refersToOtherRecord: true)
                    : new RecordOwnerUnresolvedException(input.EntityLogicalName, reparent);
            }

            // Piece 3b: an unfiled Direct message returns to the Direct team now, before the step after the re-file.
            if (directOwner is not null)
                await directOwner.AfterReparentAsync(input.RecordId, reparent, CancellationToken.None).ConfigureAwait(false);

            refiled = !reparent.ParentsUnchanged;
            refiledBy = reparent;
        }

        // After whichever path wrote the record (the plain PATCH or the re-file): task 156's re-stamp, then task 142's
        // Assigned-To materializer (batch 4 integration — the write, then the restamp, then the materializer).
        await RestampAfterWriteAsync(input.EntityLogicalName, input.RecordId, updatePayload.Keys).ConfigureAwait(false);

        // spaarkeai-word-add-in-r1 task 156c: after a written re-file, the row's inherited Access Permission follows its parents now,
        // as on the browser re-file routes (RefileCompletionStep). Never throws: the write stands; a host without the restamper says so.
        if (refiledBy is not null)
        {
            using var refreshScope = _scopeFactory.CreateScope();
            if (refreshScope.ServiceProvider.GetService<CoreAncestorRestamper>() is { } restamper)
            {
                await RefileCompletionStep.RefreshInheritedAccessPermissionAsync(input.EntityLogicalName, input.RecordId, restamper)
                    .ConfigureAwait(false);
            }
            else
            {
                _logger.LogError(
                    "UpdateRecord re-filed {EntityType} {RecordId} but no CoreAncestorRestamper is registered: its inherited Access "
                    + "Permission was NOT refreshed (the reconcile job corrects it)", input.EntityLogicalName, input.RecordId);
            }
        }

        await SecureFiledRootAfterWriteAsync(input.EntityLogicalName, input.RecordId, updatePayload.Keys).ConfigureAwait(false);

        // #2091, AFTER the re-stamp (the stamps on the rows filed under it are lookups the ownership rule reads): the re-filed
        // row's mirror and the pass over everything filed under it — and a communication's thread follows the filing. Never
        // throws; the write stands.
        if (children is not null && wasIsolated is not null)
        {
            if (refiled)
            {
                // #2143 round 7 (F1): with the person the re-file's F3 check acted for, so the thread that follows moves on it.
                // #2159 slice 2: with the reparent's answer (its F3 permission), so a re-filed document's file release is recorded.
                await children.AfterRefileAsync(
                    refiledTable, input.RecordId, wasIsolated, Sprk.Bff.Api.Services.Access.RefileThreadStep.Reconcile,
                    secureExitCaller, refiledBy, CancellationToken.None).ConfigureAwait(false);
            }
        }
        // Spaarkeai-word-add-in-r1 task 129: a re-file that could not run the step above (a host without the reconciler, logged
        // above) still lets a re-filed communication's thread follow the filing — once. Never throws.
        else if (mayRefile && refiled)
        {
            await ReconcileThreadAfterRefileAsync(input.EntityLogicalName, input.RecordId, secureExitCaller).ConfigureAwait(false);
        }

        // Task 142 (L1, owner Q5 + A4): a PATCH that wrote a root's "Assigned *" column (as a value or an @odata.bind)
        // materializes the Assigned-To access now. After the PATCH committed; never throws and never fails this update.
        await Sprk.Bff.Api.Services.ExternalAccess.AssignedAccessMaterializer.RunAfterWriteAsync(
            _scopeFactory, input.EntityLogicalName, input.RecordId, updatePayload.Keys, grantorOid: null, _logger,
            cancellationToken).ConfigureAwait(false);

        // spaarkeai-word-add-in-r1 task 154 (review M3): a re-filed email communication whose email documents could not all be
        // re-filed with it fails the node AFTER every step above ran (its change stands; it is marked for task 158's pass). On the
        // refusal contract its callers already report (a stable code and a fixed sentence that names no record).
        if (refiledBy?.DocumentFilingUnfinished == true || plainFiling?.DocumentFilingUnfinished == true)
        {
            throw new RecordOwnerUnresolvedException(
                input.EntityLogicalName, Sprk.Bff.Api.Services.Communication.EmailDocumentFilingMirror.UnfinishedReasonCode,
                Sprk.Bff.Api.Services.Communication.EmailDocumentFilingMirror.UnfinishedMessage);
        }

        return updatePayload.Keys.ToArray();
    }

    /// <summary>
    /// Task 156c (access reviewer ruling "(a)"): the refusal of a <c>sprk_document</c> link change the email-document write gate does
    /// not leave to this core, or <see langword="null"/> when the write goes on (another table; no link column; a document that is
    /// no email document). The change set is the chat tool's (<c>DataverseUpdateRecordHandler</c>): a lookup names the record it
    /// binds, any other column is passed as a clear; a bind this core cannot read is refused.
    /// </summary>
    /// <remarks>
    /// <para><b>Order.</b> On a run AS a person the document is read AS that person first (<see cref="DataverseUpdateHandler.DocumentVisibleToPersonAsync"/>):
    /// a document they cannot see, and one whose visibility cannot be told, get this core's update-only not-found
    /// (<see cref="DataverseUpdateHandler.RecordNotFoundRefusal"/>), so the answer never tells an email document from an ordinary
    /// one. A run with no person goes straight to the gate, which reads app-only.</para>
    /// <para><b>Refusals.</b> Any <c>sprk_parentdocument</c> change (refused first, nothing read: a playbook never re-parents a
    /// document), a link column named twice, Delegate (a move or an unfile of the communication), an identity link, Refuse, a gate
    /// fault and a host without the gate all answer <c>DataverseUserClientErrorCodes.AccessDenied</c> with
    /// <see cref="RecordCreationService.NotAvailableToFileUnder"/>, the chat tool's refusal; nothing is written.</para>
    /// </remarks>
    private async Task<RecordOwnerUnresolvedException?> RefuseEmailDocumentLinkChangeAsync(
        UpdateRecordActionInput input, IReadOnlyDictionary<string, object?> updatePayload, CancellationToken ct)
    {
        if (!string.Equals(input.EntityLogicalName.Trim(), "sprk_document", StringComparison.OrdinalIgnoreCase))
            return null;

        // Keyed by the NORMALIZED column (task 156 review): a column the payload names twice (a plain key beside its bind) is
        // refused below, as the gate refuses it, never decided on one of its two values.
        var changes = new Dictionary<string, Microsoft.Xrm.Sdk.EntityReference?>(StringComparer.OrdinalIgnoreCase);
        var unreadable = false;
        var duplicate = false;
        var sourceType = default(Sprk.Bff.Api.Services.Communication.EmailDocumentSourceTypeWrite);
        foreach (var (key, value) in updatePayload)
        {
            var column = Sprk.Bff.Api.Services.Access.SecureRootInheritance.NormalizeColumn(key);
            if (!Sprk.Bff.Api.Services.Communication.EmailDocumentWriteGate.TriggerColumns.Contains(column))
                continue;

            // Task 156 review: the source type's new value goes to the gate (which refuses one not given).
            if (string.Equals(column, Sprk.Bff.Api.Services.Communication.EmailDocumentClassifier.SourceTypeColumn, StringComparison.Ordinal))
                sourceType = new Sprk.Bff.Api.Services.Communication.EmailDocumentSourceTypeWrite(value);

            if (!key.EndsWith("@odata.bind", StringComparison.OrdinalIgnoreCase))
            {
                duplicate |= !Sprk.Bff.Api.Services.Communication.EmailDocumentWriteGate.TryAddChange(changes, key, null);
                continue;
            }

            var target = input.Lookups?.LastOrDefault(l => string.Equals(
                    Sprk.Bff.Api.Services.Access.SecureRootInheritance.NormalizeColumn(l.Field), column, StringComparison.OrdinalIgnoreCase))
                    ?.TargetEntity
                ?? DocumentLinkFields.All
                    .FirstOrDefault(f => string.Equals(f.LogicalName, column, StringComparison.OrdinalIgnoreCase))?.TargetEntityLogicalName;
            if (target is not null
                && value is string bind && bind.LastIndexOf('(') is var open and >= 0 && bind.EndsWith(')')
                && Guid.TryParse(bind.AsSpan(open + 1, bind.Length - open - 2), out var id))
            {
                duplicate |= !Sprk.Bff.Api.Services.Communication.EmailDocumentWriteGate.TryAddChange(
                    changes, key, new Microsoft.Xrm.Sdk.EntityReference(target, id));
            }
            else
            {
                duplicate |= !Sprk.Bff.Api.Services.Communication.EmailDocumentWriteGate.TryAddChange(changes, key, null);
                unreadable = true;
            }
        }

        if (changes.Count == 0)
            return null;

        // Task 156 review: a playbook never re-parents a document. Any sprk_parentdocument change (set, cleared or bound) is refused
        // here, with nothing read: the gate's parent-document rule reads the new parent app-only, with no AppendTo asked of the
        // person, so an answer that depended on it would tell an email archive (or a missing row) from an ordinary document the
        // person cannot see (uac-r2 condition 4). Same code and words as every other refusal here.
        if (changes.ContainsKey(Sprk.Bff.Api.Services.Communication.EmailDocumentCommunicationLink.ParentDocumentColumn))
        {
            _logger.LogWarning("UpdateRecord: a parent-document change on document {DocumentId} was refused (a playbook never "
                + "re-parents a document)", input.RecordId);
            return new RecordOwnerUnresolvedException(
                input.EntityLogicalName,
                Sprk.Bff.Api.Infrastructure.Dataverse.DataverseUserClientErrorCodes.AccessDenied,
                RecordCreationService.NotAvailableToFileUnder);
        }

        bool visibleToPerson;
        if (input.ImpersonateSystemUserId is not { } person)
        {
            visibleToPerson = true;
        }
        else
        {
            // THE one visibility read (DataverseUpdateHandler), with the readers resolved from a scope as this core resolves them.
            using var readScope = _scopeFactory.CreateScope();
            visibleToPerson = await DataverseUpdateHandler.DocumentVisibleToPersonAsync(
                readScope.ServiceProvider.GetService<Sprk.Bff.Api.Services.Communication.IImpersonatedCommunicationQuery>(),
                readScope.ServiceProvider.GetService<IGenericEntityService>(),
                input.RecordId, person, _logger, "UpdateRecord", ct).ConfigureAwait(false);
        }

        if (!visibleToPerson)
        {
            _logger.LogWarning(
                "UpdateRecord: a link change on document {DocumentId} was refused: the person the write runs as cannot see it",
                input.RecordId);
            return DataverseUpdateHandler.RecordNotFoundRefusal(
                input.EntityLogicalName, input.ImpersonateSystemUserId, DataverseUpdateHandler.CarriesLookupBind(updatePayload.Keys));
        }

        Sprk.Bff.Api.Services.Communication.EmailDocumentWriteDecision decision;
        using (var gateScope = _scopeFactory.CreateScope())
        {
            var gate = gateScope.ServiceProvider.GetService<Sprk.Bff.Api.Services.Communication.EmailDocumentWriteGate>();
            if (unreadable || duplicate || gate is null)
            {
                if (duplicate)
                {
                    _logger.LogWarning(
                        "UpdateRecord: the payload names a link column of document {DocumentId} twice; refused", input.RecordId);
                }
                else if (gate is null)
                {
                    _logger.LogError(
                        "UpdateRecord: no email-document write gate is registered: a change to the links of document {DocumentId} is "
                        + "refused (fail closed)", input.RecordId);
                }

                decision = Sprk.Bff.Api.Services.Communication.EmailDocumentWriteDecision.Refuse;
            }
            else
            {
                try
                {
                    decision = (await gate.DecideAsync(input.RecordId, changes, ct, sourceType).ConfigureAwait(false)).Decision;
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    _logger.LogWarning(ex,
                        "UpdateRecord: the email-document write gate faulted for document {DocumentId}; the link change was refused",
                        input.RecordId);
                    decision = Sprk.Bff.Api.Services.Communication.EmailDocumentWriteDecision.Refuse;
                }
            }
        }

        if (decision is Sprk.Bff.Api.Services.Communication.EmailDocumentWriteDecision.Unchanged
            or Sprk.Bff.Api.Services.Communication.EmailDocumentWriteDecision.OwnRefile)
        {
            return null;
        }

        _logger.LogWarning(
            "UpdateRecord: a link change on document {DocumentId} was refused by the email-document write gate ({Decision})",
            input.RecordId, decision);
        return new RecordOwnerUnresolvedException(
            input.EntityLogicalName,
            Sprk.Bff.Api.Infrastructure.Dataverse.DataverseUserClientErrorCodes.AccessDenied,
            RecordCreationService.NotAvailableToFileUnder);
    }

    /// <summary>
    /// Task 129: after a written re-file of a <c>sprk_communication</c>, its thread follows the filing
    /// (<see cref="Sprk.Bff.Api.Services.Communication.IThreadResolver.ReconcileThreadForFilingAsync"/>, best-effort, never
    /// throws). No other table; a host without the resolver skips it. Runs to completion once the record is written. It runs
    /// outside the after-re-file step, so it reconciles as <c>Standalone</c>: a join it makes under another record runs that
    /// step itself (#2110 re-check K2).
    /// </summary>
    private async Task ReconcileThreadAfterRefileAsync(
        string entityLogicalName, Guid recordId, Sprk.Bff.Api.Services.Access.SecureRemovalCaller? secureExitCaller)
    {
        if (!string.Equals(entityLogicalName?.Trim(), "sprk_communication", StringComparison.OrdinalIgnoreCase))
            return;

        using var scope = _scopeFactory.CreateScope();
        if (scope.ServiceProvider.GetService<Sprk.Bff.Api.Services.Communication.IThreadResolver>() is { } threads)
            await threads.ReconcileThreadForFilingAsync(
                recordId, Sprk.Bff.Api.Services.Communication.FilingReconcileHost.Standalone, secureExitCaller,
                beforeMessageGrant: null, CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>
    /// Task 156 (owner round 4 item 5, option b): an UpdateRecord node can write ANY column — including what a to-do /
    /// event / communication / analysis is filed under, or the matter / project of a record others are filed under. Such a
    /// write re-stamps the affected copies in the same operation (<see cref="CoreAncestorRestamper"/>). A write that cannot
    /// move a stamp resolves nothing. Never thrown: a child that fails is logged and the reconciliation job repairs it,
    /// unless its table is held back there; this record's own update stands. Runs to completion once the record is written (no caller token).
    /// </summary>
    private async Task RestampAfterWriteAsync(string entityLogicalName, Guid recordId, IEnumerable<string> writtenKeys)
    {
        if (!CoreAncestorRestamper.WriteCanMoveAStamp(entityLogicalName, writtenKeys))
        {
            return;
        }

        using var scope = _scopeFactory.CreateScope();
        await scope.ServiceProvider.GetRequiredService<CoreAncestorRestamper>()
            .AfterWriteAsync(entityLogicalName, recordId, writtenKeys, CancellationToken.None)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// The parent lookups this update writes, as <c>column → parent</c>, when the target is a child table whose
    /// owner follows its parents (<see cref="RecordOwnershipResolver.IsReparentableChild"/>). The column is the
    /// lookup's attribute name, lower-cased (the navigation-property spelling the bind uses differs only in case).
    /// </summary>
    /// <remarks>
    /// The node's own <see cref="UpdateRecordActionInput.Lookups"/> are read as typed references. Everything else the PATCH
    /// writes — field mappings and legacy fields, which can carry a <c>"sprk_RegardingMatter@odata.bind": "/sprk_matters(id)"</c>
    /// or a clear — goes through the ONE payload reading, <see cref="RecordReparent.ParentChangesWithClearsIn{TValue}"/>
    /// (#2091 round 3): a bound filing lookup is a parent change, a malformed or mismatched bind refuses the write, and every
    /// <c>null</c> is a candidate CLEAR (task 146 verifier item 8) that the resolver ignores for a column holding no parent.
    /// </remarks>
    private static IReadOnlyDictionary<string, Microsoft.Xrm.Sdk.EntityReference?> ParentChangesOf(
        UpdateRecordActionInput input, IReadOnlyDictionary<string, object?> payload)
    {
        var changes = new Dictionary<string, Microsoft.Xrm.Sdk.EntityReference?>(StringComparer.OrdinalIgnoreCase);
        if (!RecordOwnershipResolver.IsReparentableChild(input.EntityLogicalName))
            return changes;

        var lookupKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var lookup in input.Lookups ?? [])
        {
            if (!Guid.TryParse(lookup.RenderedTargetId, out var targetId))
                continue;

            lookupKeys.Add($"{lookup.Field}@odata.bind");
            if (RecordOwnershipResolver.IsOwnershipParent(lookup.TargetEntity) && targetId != Guid.Empty)
                changes[lookup.Field.ToLowerInvariant()] = new Microsoft.Xrm.Sdk.EntityReference(lookup.TargetEntity, targetId);
        }

        foreach (var (column, parent) in RecordReparent.ParentChangesWithClearsIn(
                     input.EntityLogicalName, payload.Where(p => !lookupKeys.Contains(p.Key))))
        {
            changes.TryAdd(column, parent);
        }

        // #2110 (ontology K3): with the lineage lookups the update sets that are no ownership parent (a message's thread) — the
        // typed lookups are binds in the payload by now — so the reparent can tell whether it moved one (ParentsUnchanged).
        return RecordReparent.WithLineageLookupsIn(input.EntityLogicalName, changes, payload);
    }

    /// <summary>
    /// Task 158 (owner round 6): a work assignment or project this update filed under a secure matter or project is secured
    /// now, through provisioning's own steps (<see cref="Sprk.Bff.Api.Services.Access.SecureRootFilingGate"/>). Never thrown:
    /// an incomplete securing is logged and the secure-root inheritance job completes it. Costs nothing for any other table.
    /// </summary>
    private async Task SecureFiledRootAfterWriteAsync(string entityLogicalName, Guid recordId, IEnumerable<string> writtenKeys)
    {
        if (!Sprk.Bff.Api.Services.Access.SecureRootInheritance.Inherits(entityLogicalName))
        {
            return;
        }

        using var scope = _scopeFactory.CreateScope();
        var gate = scope.ServiceProvider.GetService<Sprk.Bff.Api.Services.Access.SecureRootFilingGate>();
        if (gate is not null)
        {
            await gate.SecureAfterWriteAsync(entityLogicalName, recordId, writtenKeys, traceId: null).ConfigureAwait(false);
        }
    }

    // ---------------------------------------------------------------------------
    // Typed field mapping coercion (moved verbatim from UpdateRecordNodeExecutor)
    // ---------------------------------------------------------------------------

    private static object? CoerceFieldValue(
        RenderedFieldMapping mapping,
        EntityMetadataDto? entityMetadata,
        ILogger logger)
    {
        var renderedValue = mapping.RenderedValue;
        if (string.IsNullOrEmpty(renderedValue))
            return null;

        switch (mapping.Type)
        {
            case FieldMappingType.String:
                return CoerceStringMapping(mapping.Field, renderedValue, entityMetadata, logger);

            case FieldMappingType.Choice:
                if (mapping.Options is null || mapping.Options.Count == 0)
                {
                    logger.LogWarning(
                        "Choice field '{Field}' has no options map; falling back to int parse",
                        mapping.Field);
                    return int.TryParse(renderedValue.Trim(), out var raw) ? raw : (object)renderedValue;
                }

                // Case-insensitive label lookup
                var trimmed = renderedValue.Trim();
                foreach (var (label, optionValue) in mapping.Options)
                {
                    if (string.Equals(label, trimmed, StringComparison.OrdinalIgnoreCase))
                        return optionValue;
                }

                // Fallback: AI may have returned the int value directly (e.g. "100000002")
                if (int.TryParse(trimmed, out var intFallback) &&
                    mapping.Options.Values.Contains(intFallback))
                    return intFallback;

                logger.LogWarning(
                    "Choice field '{Field}': value '{Value}' not found in options [{Options}]",
                    mapping.Field, renderedValue,
                    string.Join(", ", mapping.Options.Keys));
                return renderedValue; // pass through; Dataverse will reject if invalid

            case FieldMappingType.Boolean:
                return renderedValue.Trim().ToLowerInvariant() switch
                {
                    "true" or "yes" or "1" or "on" => true,
                    "false" or "no" or "0" or "off" => false,
                    _ => bool.TryParse(renderedValue, out var b) ? b : (object)renderedValue
                };

            case FieldMappingType.Number:
                var numStr = renderedValue.Trim();
                if (int.TryParse(numStr, out var intVal)) return intVal;
                if (decimal.TryParse(numStr, out var decVal)) return decVal;
                return renderedValue;

            case FieldMappingType.Lookup:
                // Future: resolve by querying Dataverse for matching record.
                // For now, pass through (value should be a rendered GUID).
                return renderedValue;

            default:
                return renderedValue;
        }
    }

    private async Task<EntityMetadataDto?> ResolveEntityMetadataAsync(
        string entityLogicalName,
        CancellationToken cancellationToken)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var metadataService = scope.ServiceProvider.GetRequiredService<MetadataService>();
            return await metadataService.GetMetadataAsync(entityLogicalName, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "Failed to resolve column metadata for entity '{Entity}'; type:\"string\" mappings " +
                "will pass through verbatim for this run",
                entityLogicalName);
            return null;
        }
    }

    private static object CoerceStringMapping(
        string fieldName,
        string renderedValue,
        EntityMetadataDto? entityMetadata,
        ILogger logger)
    {
        var attribute = entityMetadata?.Attributes.FirstOrDefault(
            a => string.Equals(a.LogicalName, fieldName, StringComparison.OrdinalIgnoreCase));

        if (attribute is null)
        {
            // No metadata available for this run (resolution failed/skipped) or the field isn't
            // in the projected attribute list — preserve the original verbatim String behavior.
            return renderedValue;
        }

        var trimmed = renderedValue.Trim();

        switch (attribute.AttributeType)
        {
            case "Picklist":
            case "State":
            case "Status":
            case "MultiSelectPicklist":
                return CoerceChoiceFromMetadata(fieldName, trimmed, attribute.OptionSet, logger);

            case "Boolean":
                return trimmed.ToLowerInvariant() switch
                {
                    "true" or "yes" or "1" or "on" => true,
                    "false" or "no" or "0" or "off" => false,
                    _ => bool.TryParse(trimmed, out var b) ? b : (object)renderedValue
                };

            case "Integer":
            case "BigInt":
            case "Decimal":
            case "Double":
            case "Money":
                if (int.TryParse(trimmed, out var intVal)) return intVal;
                if (decimal.TryParse(trimmed, out var decVal)) return decVal;
                return renderedValue;

            default:
                // Text/Memo/etc. — verbatim pass-through (existing behavior preserved).
                return renderedValue;
        }
    }

    private static object CoerceChoiceFromMetadata(
        string fieldName,
        string trimmedValue,
        OptionSetDto? optionSet,
        ILogger logger)
    {
        var options = optionSet?.Options ?? Array.Empty<OptionDto>();

        if (options.Count == 0)
        {
            logger.LogWarning(
                "Choice field '{Field}' has no option-set metadata; cannot coerce type:\"string\" value '{Value}'",
                fieldName, trimmedValue);
            throw new FieldCoercionException(
                $"Field '{fieldName}' is a Choice column with no option-set metadata available; " +
                $"cannot coerce value '{trimmedValue}'.");
        }

        // Case-insensitive label lookup — mirrors the FieldMappingType.Choice branch.
        foreach (var option in options)
        {
            if (string.Equals(option.Label, trimmedValue, StringComparison.OrdinalIgnoreCase))
                return option.Value;
        }

        // Fallback: AI may have returned the int option value directly (e.g. "100000002").
        if (int.TryParse(trimmedValue, out var intFallback) &&
            options.Any(o => o.Value == intFallback))
            return intFallback;

        var validLabels = string.Join(", ", options.Select(o => o.Label));

        logger.LogWarning(
            "Choice field '{Field}': value '{Value}' not found in metadata options [{Options}]",
            fieldName, trimmedValue, validLabels);

        // FAIL LOUD (R5 task 030 / FR-C1) — do NOT return the raw string.
        throw new FieldCoercionException(
            $"Field '{fieldName}': value '{trimmedValue}' is not a valid option. " +
            $"Valid options: {validLabels}.");
    }

    private static object? HeuristicParse(string? value)
    {
        if (value is null) return null;
        if (int.TryParse(value, out var i)) return i;
        if (decimal.TryParse(value, out var d)) return d;
        if (bool.TryParse(value, out var b)) return b;
        return value;
    }
}

/// <summary>
/// Thrown when a <c>type:"string"</c> mapping's rendered value cannot be resolved against the
/// target column's real Choice metadata. Caught by both <see cref="UpdateRecordNodeExecutor"/>
/// and <c>ActionSeam</c> and surfaced as a <c>NODE_VALIDATION_FAILED</c> / validation-shaped
/// failure — the FAIL LOUD contract (never a silent pass-through, never a downstream Dataverse 500).
/// Moved here from <see cref="UpdateRecordNodeExecutor"/> in task 031 so both callers share it.
/// </summary>
internal sealed class FieldCoercionException : Exception
{
    public FieldCoercionException(string message) : base(message)
    {
    }
}
