using System.Data;
using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Dataverse.FieldMapping;
using Spaarke.Dataverse.Invariants;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Ai.Membership;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Dataverse.FieldMapping;
using Sprk.Bff.Api.Services.Ip;
using RestrictedContentOwnerTeam = Sprk.Bff.Api.Infrastructure.Dataverse.RestrictedContentOwnerTeam;
using SecureRecordOwnerTeam = Sprk.Bff.Api.Infrastructure.Dataverse.SecureRecordOwnerTeam;

namespace Sprk.Bff.Api.Services.RecordCreation;

/// <summary>
/// Repair mode (field-mapping-server-write-path-r1 task 016, spec FR-14 / FR-25 / NFR-03): steps 3, 7, 8 and 10 of the
/// create pipeline applied to an EXISTING row, fill-only, against the row's CURRENT values.
/// </summary>
/// <remarks>
/// <para><b>One read, at most one write.</b> The row is read once, committed, with every column (its filing lookups decide
/// the mapping source and the owner, as the reparent's whole-row read does). The four steps add to ONE patch; an empty patch
/// writes nothing, so a second repair of the same row writes nothing (NFR-03). A non-empty patch is ONE update conditioned on
/// the version that was read (<see cref="Spaarke.Dataverse.IGenericEntityService.UpdateIfRowVersionMatchesAsync"/>): a row
/// another writer changed meanwhile is not written and not retried (the next pass reads it afresh), so a value that writer
/// set is never overwritten by a patch computed before it.</para>
/// <para><b>Fill-only.</b> A present value is never overwritten, even one that differs from what the mapping, the owner rule,
/// the business unit or the stamp would give (FR-02 "not supplied": scalars absent, null or blank; lookups unbound; booleans
/// and option sets absent). The owner is changed only on a systemuser-owned row (a team-owned row keeps its owner) and never
/// on a row its table's ownership exception keeps with its creator.</para>
/// <para><b>System principal (ADR-028, FR-07).</b> Every read and the write are app-only under the managed identity; there
/// is no caller, no WhoAmI, no impersonation and no caller check. Pre-write rules are not run: they are create rules, and
/// are not widened to updates (ebilling-r1, w2-coordination).</para>
/// <para><b>Fail closed (NFR-01, ADR-019).</b> An owner that cannot be resolved leaves <c>ownerid</c> unchanged and is
/// reported as a typed refusal; the other fields are still repaired. No exception text is returned: the detail is logged
/// with the row id.</para>
/// <para><b>ADR-010.</b> A method on the existing scoped service: no registration, no endpoint. The scheduled pass and the
/// admin trigger (task 052) call it.</para>
/// </remarks>
internal sealed partial class RecordCreationService
{
    /// <summary>
    /// The invoice family: ebilling-r1's <c>InvoiceFamilyCoreRecordGuard</c> owns every stored-row write of these — its
    /// <see cref="InvoiceFamilyCoreRecordGuard.CoreRecordLookups"/> tables, all six in the registry since task 017, so
    /// none is repaired past the guard.
    /// </summary>
    private static readonly IReadOnlySet<string> InvoiceFamilyTables =
        new HashSet<string>(InvoiceFamilyCoreRecordGuard.CoreRecordLookups.Keys, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Review F1-f / UAC-r2: tables Repair never touches. Repair's own set, NOT the registry's ownership exception: Create's
    /// step 7 reads <see cref="RecordTableRule.OwnershipException"/> and refuses an unfiled create with it, so a registry
    /// entry would change Create.
    /// </summary>
    internal static readonly IReadOnlySet<string> AppendOnlyTables =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "sprk_decisionrecord" };

    /// <summary>
    /// DEF-061 fix round 1: <c>sprk_procedureversion</c> is in the registry only for its writer-only publish stamp
    /// (<see cref="RecordTableRule.WriterOnlyColumns"/>). A Procedure Version is created, owned and changed by <c>ProcedureService</c>, so
    /// registering it must not make Repair read, map into or re-own it: it stays exactly what it was before the entry, a table this service
    /// does not create (<see cref="RecordRepairReason.TableUnsupported"/>, neutral wording; not "append-only", which it is not).
    /// spaarke-ai-platform-consolidation-r1 task 062 (uac-r2 review): and <c>sprk_playbookrun</c>, registered only for its two writer-only person
    /// columns; a run row is created, owned and changed by <c>PlaybookRunRecordStore</c> alone.
    /// spaarke-rules-engine-r1 task 418 (uac-r2 pass 1 item 2): and <c>sprk_policy</c> / <c>sprk_policyversion</c>, registered only for the columns that
    /// decide which rule is in force; their rows are created, owned and changed by their typed writers alone.
    /// <para>spaarke-ip-module-r1 task 021 (FR-04): and the IP reference tables (<see cref="RecordTableRules.IpReferenceTables"/>),
    /// registered only so a create is refused and their Spaarke-maintained columns are fixed. They are organisation-owned seed data:
    /// Repair has no owner, mapping or stamp to give them.</para>
    /// <para>spaarke-ip-module-r1 task 063b: and <c>sprk_iprenewal</c>, registered for its user update allow-list and its create and delete
    /// refusals. Its rows are created only by the BFF's app-only writers (W3 and onboarding's import), which set the owner through
    /// <c>RecordOwnershipResolver</c> and the family stamp themselves.</para>
    /// </summary>
    internal static readonly IReadOnlySet<string> NotCreatedHereTables =
        new HashSet<string>(["sprk_procedureversion", "sprk_playbookrun", "sprk_policy", "sprk_policyversion", "sprk_iprenewal", .. RecordTableRules.IpReferenceTables], StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Task 052b (owner 2026-11-08): the chat create's <c>task</c> and <c>account</c> are registered for the create only. Repair
    /// neither reads nor writes either (a user-created task or account is never re-owned to a team); the repair pass leaves
    /// them out of its table list too (<see cref="RecordRepairPassJob.ExcludedTables"/>).
    /// </summary>
    internal static readonly IReadOnlySet<string> NotRepairedTables =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "task", "account" };

    /// <summary>Repair's warning for a mapping source it could not read — neutral: no caller is addressed (K4).</summary>
    internal const string RepairSourceUnreadableWarning =
        "The related record could not be read, so no fields were copied from it.";

    private const string OwnerColumn = "ownerid";
    private const string OwningBusinessUnitColumn = "owningbusinessunit";
    private const string VersionNumberColumn = "versionnumber";

    /// <summary>
    /// Repairs <paramref name="table"/> <paramref name="id"/> as the system principal: mapping (step 3), owner (step 7)
    /// and the I-1 stamp (step 10), fill-only, in ONE conditional update — or none when nothing is missing. No search-index
    /// column is written (task 041, FR-40). Never throws for a Dataverse fault (cancellation aside): every outcome is in the report.
    /// </summary>
    /// <param name="pass">Task 052b: the scheduled pass this repair runs in, or <c>null</c>. When given, the row Repair reads must
    /// meet the pass's rule (<see cref="RecordRepairPassContext.RowOutsideThePass"/>: created at or after go-live, by no product
    /// principal) or nothing is decided or written, and column metadata is read through the pass's cache.</param>
    /// <exception cref="ArgumentException">No table or no id.</exception>
    internal async Task<RecordRepairOutcome> RepairAsync(
        string table, Guid id, CancellationToken ct, RecordRepairPassContext? pass = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        if (id == Guid.Empty)
            throw new ArgumentException("A record id is required.", nameof(id));

        table = table.Trim().ToLowerInvariant();
        if (NotRepairedTables.Contains(table))
        {
            // Task 052b (owner 2026-11-08): never read, never written.
            _logger.LogInformation("[RECORD-REPAIR] {Table} {Id}: the table is excluded from repair; not repaired", table, id);
            return RecordRepairOutcome.Row(table, id, RecordRepairStatus.Skipped, RecordRepairReason.TableExcluded);
        }

        if (AppendOnlyTables.Contains(table))
        {
            // Review F1-f / UAC-r2: a Decision Record is append-only (D-144 as amended: a user-owned one stays its user's,
            // never its unit's team). Repair neither reads nor writes it: no owner, no mapping, no stamp, no search index.
            _logger.LogInformation("[RECORD-REPAIR] {Table} {Id}: the table is append-only; not repaired", table, id);
            return RecordRepairOutcome.Row(table, id, RecordRepairStatus.Skipped, RecordRepairReason.TableAppendOnly);
        }

        var rule = TableRules(table);
        if (rule is null || NotCreatedHereTables.Contains(table))
        {
            _logger.LogInformation("[RECORD-REPAIR] {Table} {Id}: the table is not one this service creates; not repaired", table, id);
            return RecordRepairOutcome.Row(table, id, RecordRepairStatus.Skipped, RecordRepairReason.TableUnsupported);
        }

        Entity? row;
        try
        {
            row = await ReadRowForRepairAsync(table, id, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[RECORD-REPAIR] {Table} {Id} could not be read; nothing was repaired", table, id);
            return RecordRepairOutcome.Row(table, id, RecordRepairStatus.Failed, RecordRepairReason.ReadFailed);
        }

        if (row is null)
            return RecordRepairOutcome.Row(table, id, RecordRepairStatus.Skipped, RecordRepairReason.RowNotFound);

        // Task 052b (forward-only, defence in depth): the row as read must meet the pass's rule before anything is decided.
        if (pass?.RowOutsideThePass(row) is { } outside)
        {
            _logger.LogWarning("[RECORD-REPAIR] {Table} {Id} is outside the repair pass ({Reason}); nothing was decided or written",
                table, id, outside);
            return RecordRepairOutcome.Row(table, id, RecordRepairStatus.Skipped, outside);
        }

        var patch = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        var mapped = new HashSet<string>(StringComparer.OrdinalIgnoreCase); // #2247: the patch columns a mapping rule gave
        var report = new List<RecordRepairField>();
        var warnings = new List<string>();

        // FR-41 (#2483, task 042b): the I-1 stamp is planned ONCE, before the owner. The owner question asks over the row as it
        // ends (042b F1, owner decision A': a held stamp that disagrees is replaced); the stamp step adds the fill-only part of
        // the same plan. A fault keeps the owner (RepairOwnerAsync) and adds no stamp.
        (IReadOnlyDictionary<string, object>? Plan, bool Faulted) stamp = (null, false);
        if (CoreAncestorResolver.StampSourceColumns.ContainsKey(table))
        {
            try
            {
                stamp = (await _restamper.PlanStampOfRowAsync(table, row, ct).ConfigureAwait(false), false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[RECORD-REPAIR] the core-ancestor stamp of {Table} {Id} could not be planned; none added", table, row.Id);
                stamp = (null, true);
            }
        }

        // Review F1-b: the owner (and what the row's filing resolves to) is decided BEFORE the mapping, which it may block.
        var ownerParents = new List<RecordOwnershipParent>();
        var owner = await RepairOwnerAsync(table, rule, row, patch, report, ownerParents, stamp, ct).ConfigureAwait(false);

        // Task 052b (review F1-a) / 052f: an owner write is an Assign, which Dataverse cascades to child rows. Not written for a
        // row that has a child along a relationship the allow-list does not accept, or whose children cannot be told; the mapping
        // and the stamp are still repaired. The child reads are kept, to be asked again after the write (the race, K1). The note
        // check compares against the owner the row was read with (not the owner Repair would write).
        AssignCascadeCheck cascadeCheck = default;
        if (patch.ContainsKey(OwnerColumn))
        {
            var currentOwner = row.Attributes.TryGetValue(OwnerColumn, out var ownerValue) ? ownerValue as EntityReference : null;
            cascadeCheck = await AssignCascadeCheckAsync(table, id, currentOwner, pass, ct).ConfigureAwait(false);
            if (cascadeCheck.Refusal is { } cascades)
            {
                patch.Remove(OwnerColumn);
                report.RemoveAll(f => f.Part == RecordRepairPart.Owner);
                report.Add(RecordRepairField.Skipped(RecordRepairPart.Owner, OwnerColumn, cascades));
            }
        }

        if (owner.MappingBlocked is { } blocked)
        {
            _logger.LogInformation("[RECORD-REPAIR] {Table} {Id}: nothing was mapped ({Reason})", table, id, blocked);
            report.Add(RecordRepairField.Skipped(RecordRepairPart.Mapping, null, blocked));
        }
        else
        {
            await RepairMappingAsync(table, rule, row, ownerParents, patch, mapped, report, warnings, pass, ct).ConfigureAwait(false);
        }

        // No search-index step (task 041, FR-40): the index follows the content type, so Repair writes neither column.
        RepairStamp(table, row, stamp, patch, report);

        RecordRepairOutcome Outcome(RecordRepairStatus status, string? reason) => new()
        {
            Table = table,
            Id = id,
            Status = status,
            ReasonCode = reason,
            Fields = reason is null ? report : NotWritten(report, reason),
            OwnerRefusal = owner.Refusal,
            Warnings = warnings,
        };

        if (patch.Count == 0)
            return Outcome(RecordRepairStatus.NothingToRepair, null);

        var version = row.RowVersion
            ?? (row.GetAttributeValue<long?>(VersionNumberColumn) is { } number ? number.ToString(CultureInfo.InvariantCulture) : null);
        if (string.IsNullOrWhiteSpace(version))
        {
            _logger.LogError("[RECORD-REPAIR] {Table} {Id} came back without its version, so it cannot be written conditionally; " +
                             "nothing was written", table, id);
            return Outcome(RecordRepairStatus.Failed, RecordRepairReason.VersionUnknown);
        }

        if (await InvoiceFamilyUpdateRefusalAsync(table, id, patch, ct).ConfigureAwait(false) is { } refusedBy)
            return Outcome(RecordRepairStatus.Skipped, refusedBy);

        // #2170: the write itself asks the app-only refusal (the per-member guard, EveryGenericUpdateWriter_AsksTheAppOnlyRefusal).
        // #2247: it asks over the MAPPED columns only (`mapped`: what a field-mapping rule, a configuration, gave), never over
        // the columns Repair decides itself: the owner (step 7, its ownership logic writes `ownerid`, which the refusal
        // refuses from every configuration) and the I-1 stamp (step 10). A rule that
        // targets the owner or the creator is never mapped: the per-rule ask (DocumentServerOwnedRefusal) skips it first, and
        // ProtectedFromMapping also holds the plain owner and creator-person names. So this only fires if the mapping ever
        // lets one through: nothing is written.
        if (InheritedAccessPermission.RefuseAppOnlyWrite(table, patch.Keys.Where(mapped.Contains), logger: _logger) is { } refusedWrite)
        {
            _logger.LogError("[RECORD-REPAIR] {Table} {Id}: the repair write names a column Spaarke sets ({Reason}); nothing " +
                             "was written", table, id, refusedWrite.Reason);
            return Outcome(RecordRepairStatus.Skipped,
                refusedWrite.RefusalCode ?? InheritedAccessPermission.AppOnlyDocumentWriteReasonCode);
        }

        // fm task 056 (owner 2026-11-22, Q5): a private message is never filed. Repair maps into an existing communication, so its
        // one write asks the private-message guard on every column it sends (app-only read; a fault is a failed read, nothing
        // written; a private message is skipped with the code, nothing written).
        if (await Sprk.Bff.Api.Services.Communication.Access.PrivateMessageWriteGuard.RefuseUpdateAsync(
                _entities, table, id, patch.Keys, _logger, ct).ConfigureAwait(false) is { } privateRefusal)
        {
            return privateRefusal.RefusalCode == Sprk.Bff.Api.Services.Communication.Access.PrivateMessageWriteGuard.CheckUnavailable
                ? Outcome(RecordRepairStatus.Failed, privateRefusal.RefusalCode)
                : Outcome(RecordRepairStatus.Skipped, privateRefusal.RefusalCode);
        }

        // rules-engine task 408b (uac-r2 ruling 2026-12-11): an engine or system event's right, family and type are fixed after create, so
        // a mapping into one is skipped with the code (an unreadable origin fails the row); nothing is written either way.
        if (await Sprk.Bff.Api.Services.Rules.Execution.EngineEventRegardingLock.RefuseUpdateAsync(
                _entities, table, id, patch.Keys, _logger, ct).ConfigureAwait(false) is { } lockRefusal)
        {
            // uac-r2 pass 1 (F1-a): a row gone since it was read is Repair's usual not-found answer, nothing written.
            if (lockRefusal.RefusalCode == Sprk.Bff.Api.Services.Rules.Execution.EngineEventRegardingLock.NotFound)
                return RecordRepairOutcome.Row(table, id, RecordRepairStatus.Skipped, RecordRepairReason.RowNotFound);

            return lockRefusal.RefusalCode == Sprk.Bff.Api.Services.Rules.Execution.EngineEventRegardingLock.CheckUnavailable
                ? Outcome(RecordRepairStatus.Failed, lockRefusal.RefusalCode)
                : Outcome(RecordRepairStatus.Skipped, lockRefusal.RefusalCode);
        }

        // "Last changed by" (ruling 1): Repair is no person's change. It fills empty columns only, so a watched column of a right in the patch
        // is always a real change, and the name is cleared in the same write.
        if (string.Equals(table, Sprk.Bff.Api.Services.Ip.IpFamilyInvariant.RightTable, StringComparison.OrdinalIgnoreCase)
            && patch.Keys.Any(Sprk.Bff.Api.Services.Ip.IpKeyChangePerson.WatchedColumns.Contains))
        {
            Sprk.Bff.Api.Services.Ip.IpKeyChangePerson.Clear(patch);
        }

        AddFamilyValues(table, row, ownerParents, mapped, patch);

        var ownerWritten = patch.ContainsKey(OwnerColumn);
        var plannedOwner = ownerWritten ? patch[OwnerColumn] as EntityReference : null;
        try
        {
            await _entities.UpdateIfRowVersionMatchesAsync(table, id, version, patch, ct).ConfigureAwait(false);
        }
        catch (DBConcurrencyException ex)
        {
            // Nothing was written: the row moved after it was read. Not retried (NFR-03) — the next pass reads it afresh.
            _logger.LogInformation(ex, "[RECORD-REPAIR] {Table} {Id} changed after it was read; nothing was written", table, id);

            // Task 052g (design 052e §3.4, UAC-r2 U3): a 412 on an owner write means another writer may have settled the row.
            // Its owner is read once, for the log; nothing is written again and nothing loops.
            if (ownerWritten)
                await LogOwnerAfterConflictAsync(table, id, ct).ConfigureAwait(false);
            return Outcome(RecordRepairStatus.RowChanged, RecordRepairReason.RowChanged);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Ambiguous: it may have landed. Never retried blindly (NFR-03); an owner write is evicted for anyway.
            _logger.LogError(ex, "[RECORD-REPAIR] the repair write of {Table} {Id} failed ({Columns}); not retried", table, id,
                string.Join(", ", patch.Keys.Order(StringComparer.Ordinal)));
            if (ownerWritten)
                await EvictOwnerChangeAsync(table, id).ConfigureAwait(false);

            // Task 052g review round 1 (design 052e §3.3.2, "a read-back"): the fault is ambiguous, so when a move was planned the
            // row's owner is read ONCE. When the planned team now owns it the write landed despite the fault: the move is
            // reported (the status stays WriteFailed). A read fault is logged and ignored; nothing is written again.
            RecordRepairBusinessUnitMove? landed = null;
            if (owner.MovedBusinessUnit is { } plannedMove && plannedOwner is not null)
            {
                var (readBack, readUnit) = await ReadBackOwnerAsync(table, id, plannedOwner.Id, ct).ConfigureAwait(false);
                if (readBack == OwnerReadBack.Landed)
                {
                    landed = plannedMove with { ToUnit = readUnit ?? plannedMove.ToUnit };
                    LogMovedBusinessUnit(table, id, landed, " (the write landed despite the fault)");
                }
            }

            return Outcome(RecordRepairStatus.Failed, RecordRepairReason.WriteFailed) with { MovedBusinessUnit = landed };
        }
        catch (OperationCanceledException)
        {
            if (ownerWritten)
                await EvictOwnerChangeAsync(table, id).ConfigureAwait(false);
            throw;
        }

        if (ownerWritten)
            await EvictOwnerChangeAsync(table, id).ConfigureAwait(false);

        _logger.LogInformation("[RECORD-REPAIR] {Table} {Id} repaired ({Columns})", table, id,
            string.Join(", ", patch.Keys.Order(StringComparer.Ordinal)));

        // Task 052g (design 052e §3.3.2): a confirmed owner write that moved the row to another business unit is logged once, with
        // ids only, and carried to the outcome (counted by the pass). An owner the cascade check took out of the patch moved nothing.
        // Review round 1: a planned move is read back ONCE (the owner and its unit, app-only). It is reported when the planned team
        // owns the row, with the unit the read showed; a different owner means another writer changed it after our write (logged,
        // no move reported); a read that faults reports the planned move and says so (over-reporting is the safe side here).
        // Only a planned move is read: a same-unit owner write adds no read.
        RecordRepairBusinessUnitMove? moved = null;
        if (ownerWritten && owner.MovedBusinessUnit is { } planned && plannedOwner is not null)
        {
            var (readBack, readUnit) = await ReadBackOwnerAsync(table, id, plannedOwner.Id, ct).ConfigureAwait(false);
            if (readBack != OwnerReadBack.Different)
            {
                moved = planned with { ToUnit = readUnit ?? planned.ToUnit };
                LogMovedBusinessUnit(table, id, moved, readBack == OwnerReadBack.Unread ? " (not read back: the read faulted)" : string.Empty);
            }
        }

        // Task 052f (design 052e §3.2, the race): a child added along an unaccepted relationship between the check and the write
        // moved with the Assign. Asked again after a confirmed owner write; a hit is logged and counted, never undone (K1).
        if (ownerWritten && cascadeCheck.Reads is { Count: > 0 })
        {
            var (raced, raceUnchecked) = await AssignCascadeRaceAsync(table, id, cascadeCheck, ct).ConfigureAwait(false);
            return Outcome(RecordRepairStatus.Repaired, null) with
            {
                RacedChildren = raced,
                RaceUnchecked = raceUnchecked,
                MovedBusinessUnit = moved,
            };
        }

        return Outcome(RecordRepairStatus.Repaired, null) with { MovedBusinessUnit = moved };
    }

    // ── Task 052g: Repair leaves isolated rows to the secure pass (design 052e §3.3.1, shape set by UAC-r2) ─────────────────

    /// <summary>What <see cref="IsolatedRowGuardAsync"/> decided: why the owner is kept
    /// (<see cref="RecordRepairReason.OwnerLeftToSecurePass"/> or <see cref="RecordRepairReason.OwnerIsolationUnknown"/>), or
    /// <c>null</c> with the answer team's business unit.</summary>
    private readonly record struct IsolatedRowGuard(string? KeptBecause, Guid TeamUnit);

    /// <summary>
    /// Task 052g (design 052e §3.3.1): Repair leaves isolated rows to the secure pass. Asked on the one path that would write
    /// <paramref name="decided"/>'s team as the owner of a person-owned row, before the business-unit decision. The owner is kept
    /// as <see cref="RecordRepairReason.OwnerLeftToSecurePass"/> (an answer) when, in this order:
    /// <list type="number">
    /// <item>the answer is the Secure Record owner team (<see cref="RecordOwnerResolution.IsSecureOwner"/>);</item>
    /// <item>the row's owning business unit is the Secure Record unit (the configured <c>SecureRecord:BusinessUnitName</c>,
    /// <see cref="SecureRecordOwnerTeam.ResolveSecureBusinessUnitAsync"/>);</item>
    /// <item>the answer team's business unit is the Secure Record unit (any team there, not only the named one);</item>
    /// <item>the answer is the restricted-content owner team (the resolver substituted it,
    /// <see cref="RecordOwnerResolution.InPlaceOfDefaultTeamId"/>, or its name is the configured
    /// <see cref="RestrictedContentOwnerTeam.OwnerTeamName"/>);</item>
    /// <item>the row is owned by the Secure Record owner team, through the shared isolation read
    /// (<see cref="RefileIsolationRead.BeforeWriteAsync"/> over <see cref="SecureChildReconciler.IsSecureTeamOwnedAsync"/>).</item>
    /// </list>
    /// It fails closed: when the shared read's services cannot be resolved, which unit is the Secure Record unit cannot be read
    /// or told, the row's unit is unread, the answer team cannot be read or names no unit, or the isolation read faults, the owner
    /// is kept as <see cref="RecordRepairReason.OwnerIsolationUnknown"/> (a fault: asked again). Only the caller's own
    /// cancellation propagates. No team id is named here.
    /// </summary>
    /// <remarks>
    /// A row whose CURRENT owner is a team (the Secure Record owner team or a restricted-content owner team) needs no check here:
    /// Repair re-owns only a systemuser-owned row and keeps a team-owned one earlier (<see cref="RecordRepairReason.OwnerTeamOwned"/>),
    /// and the write is conditioned on the version read (If-Match), so a row re-owned meanwhile is not written.
    /// </remarks>
    private async Task<IsolatedRowGuard> IsolatedRowGuardAsync(
        string table, Entity row, Guid? rowUnit, RecordOwnerResolution decided, CancellationToken ct)
    {
        IsolatedRowGuard Left(string condition)
        {
            _logger.LogInformation(
                "[RECORD-REPAIR] the owner of {Table} {Id} was not changed ({Reason}): Repair leaves isolated rows to the secure pass ({Condition})",
                table, row.Id, RecordRepairReason.OwnerLeftToSecurePass, condition);
            return new IsolatedRowGuard(RecordRepairReason.OwnerLeftToSecurePass, Guid.Empty);
        }

        IsolatedRowGuard Unknown(string condition, Exception? fault = null)
        {
            _logger.LogWarning(fault,
                "[RECORD-REPAIR] the owner of {Table} {Id} was not changed ({Reason}): whether the row is isolated could not be told " +
                "({Condition}); it is asked again", table, row.Id, RecordRepairReason.OwnerIsolationUnknown, condition);
            return new IsolatedRowGuard(RecordRepairReason.OwnerIsolationUnknown, Guid.Empty);
        }

        if (decided.IsSecureOwner)
            return Left("the answer is the Secure Record owner team");

        // Review round 1: building the shared read can itself fault (the scope, or a factory that throws); that is "cannot be told".
        IServiceScope scope;
        IConfiguration? configuration;
        SecureChildReconciler? children;
        try
        {
            scope = _scopes.CreateScope();
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return Unknown("the shared isolation read could not be built", ex);
        }

        using var scopeLifetime = scope;
        try
        {
            configuration = scope.ServiceProvider.GetService<IConfiguration>();
            children = scope.ServiceProvider.GetService<SecureChildReconciler>();
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return Unknown("the shared isolation read could not be built", ex);
        }

        if (configuration is null || children is null)
            return Unknown("the shared isolation read is not available in this host");

        Guid? secureUnit;
        try
        {
            var (unitId, ambiguous) = await SecureRecordOwnerTeam.ResolveSecureBusinessUnitAsync(_entities, configuration, ct, _logger)
                .ConfigureAwait(false);
            if (ambiguous)
                return Unknown("which business unit is the Secure Record unit cannot be told");
            secureUnit = unitId; // null: this environment has no Secure Record unit
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return Unknown("the Secure Record unit could not be read", ex);
        }

        if (rowUnit is not { } currentUnit)
            return Unknown("the row's owning business unit could not be read");
        if (currentUnit == secureUnit)
            return Left("the row's owning business unit is the Secure Record unit");

        // One app-only read of the answer team: its business unit (the Secure Record unit test, and the move) and its name.
        Entity? team;
        try
        {
            team = await _entities.RetrieveAsync("team", decided.OwningTeamId!.Value, [TeamBusinessUnitColumn, TeamNameColumn], ct)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return Unknown("the answer team could not be read", ex);
        }

        if (team?.GetAttributeValue<EntityReference>(TeamBusinessUnitColumn) is not { } teamUnit || teamUnit.Id == Guid.Empty)
            return Unknown("the answer team reported no business unit");
        if (teamUnit.Id == secureUnit)
            return Left("the answer team is in the Secure Record unit");

        if (decided.InPlaceOfDefaultTeamId is not null
            || string.Equals(team.GetAttributeValue<string>(TeamNameColumn)?.Trim(), RestrictedContentOwnerTeam.OwnerTeamName(configuration),
                StringComparison.OrdinalIgnoreCase))
        {
            return Left("the answer is the restricted-content owner team");
        }

        try
        {
            var isolated = await RefileIsolationRead.BeforeWriteAsync(children, table, row.Id, ct).ConfigureAwait(false);
            if (await isolated().ConfigureAwait(false))
                return Left("the row is owned by the Secure Record owner team");
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return Unknown("the shared isolation read faulted", ex);
        }

        return new IsolatedRowGuard(null, teamUnit.Id);
    }

    private const string TeamBusinessUnitColumn = "businessunitid";
    private const string TeamNameColumn = "name";

    /// <summary>
    /// Task 052g (design 052e §3.3.2): the family root a cross-unit move is reported with — the row as it ENDS
    /// (<see cref="AsTheRowEnds"/>'s precedence): for each I-1 stamp column in <see cref="CoreAncestorResolver.CoreAncestorLookups"/>
    /// order, the stamp plan's value when the plan names the column (a planned clear gives no root: the next column is asked),
    /// otherwise the value the row holds; <c>null</c> when no column names one.
    /// </summary>
    internal static EntityReference? FamilyRootOf(Entity row, IReadOnlyDictionary<string, object>? stampPlan)
    {
        foreach (var (_, column) in CoreAncestorResolver.CoreAncestorLookups)
        {
            var root = stampPlan is not null && stampPlan.TryGetValue(column, out var planned)
                ? planned as EntityReference
                : row.GetAttributeValue<EntityReference>(column);
            if (root is not null && root.Id != Guid.Empty)
                return root;
        }

        return null;
    }

    /// <summary>
    /// Task 052g (design 052e §3.4): after a 412 on an owner write, the row's owner and business unit are read once, app-only, and
    /// logged (another writer settled the owner when it is now a team). Never writes, never retries; a fault is logged and
    /// ignored. Only the caller's own cancellation propagates.
    /// </summary>
    private async Task LogOwnerAfterConflictAsync(string table, Guid id, CancellationToken ct)
    {
        try
        {
            var (owner, unit) = await ReadOwnerAsync(table, id, ct).ConfigureAwait(false);
            _logger.LogInformation(
                "[RECORD-REPAIR] {Table} {Id} after the conflict: owner {OwnerTable} {OwnerId} in business unit {Unit}{Settled}; " +
                "not written again", table, id, owner?.LogicalName ?? "-", owner is { } o ? o.Id.ToString("D") : "-",
                unit is { } u ? u.Id.ToString("D") : "-",
                owner is { LogicalName: "team" } ? " (another writer settled the owner)" : string.Empty);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "[RECORD-REPAIR] {Table} {Id} after the conflict: its owner could not be read again; ignored", table, id);
        }
    }

    /// <summary>Task 052g review round 1: the one app-only read of a row's owner and owning business unit (a fault propagates;
    /// each caller decides what a fault means).</summary>
    private async Task<(EntityReference? Owner, EntityReference? Unit)> ReadOwnerAsync(string table, Guid id, CancellationToken ct)
    {
        var now = await _entities.RetrieveAsync(table, id, [OwnerColumn, OwningBusinessUnitColumn], ct).ConfigureAwait(false);
        return (now?.GetAttributeValue<EntityReference>(OwnerColumn), now?.GetAttributeValue<EntityReference>(OwningBusinessUnitColumn));
    }

    /// <summary>What the read after an owner write found (<see cref="ReadBackOwnerAsync"/>).</summary>
    private enum OwnerReadBack
    {
        /// <summary>The planned team owns the row.</summary>
        Landed,

        /// <summary>Another principal owns the row: the planned write did not land, or another writer changed it since.</summary>
        Different,

        /// <summary>The read faulted (logged, ignored).</summary>
        Unread,
    }

    /// <summary>
    /// Task 052g review round 1 (design 052e §3.3.2 / §3.4, "a read-back"): after an owner write, or an ambiguous fault on one,
    /// the row's owner and unit are read ONCE, app-only. Never writes, never loops; a fault is logged and ignored. Only the
    /// caller's own cancellation propagates. <c>Unit</c> is the unit the read showed when the planned team owns the row.
    /// </summary>
    private async Task<(OwnerReadBack Result, Guid? Unit)> ReadBackOwnerAsync(
        string table, Guid id, Guid plannedTeam, CancellationToken ct)
    {
        try
        {
            var (owner, unit) = await ReadOwnerAsync(table, id, ct).ConfigureAwait(false);
            if (owner is { LogicalName: "team" } team && team.Id == plannedTeam)
                return (OwnerReadBack.Landed, unit is { } u && u.Id != Guid.Empty ? u.Id : null);

            _logger.LogInformation(
                "[RECORD-REPAIR] {Table} {Id} after the owner write: owner {OwnerTable} {OwnerId} is not the team Repair wrote " +
                "(another writer changed it, or the write did not land); no move is reported", table, id,
                owner?.LogicalName ?? "-", owner is { } o ? o.Id.ToString("D") : "-");
            return (OwnerReadBack.Different, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "[RECORD-REPAIR] {Table} {Id} after the owner write: its owner could not be read back; ignored", table, id);
            return (OwnerReadBack.Unread, null);
        }
    }

    /// <summary>Task 052g (design 052e §3.3.2): the one cross-unit move line, ids only.</summary>
    private void LogMovedBusinessUnit(string table, Guid id, RecordRepairBusinessUnitMove moved, string note) =>
        _logger.LogInformation(
            "[RECORD-REPAIR] {Table} {Id} re-owned across business units from {FromUnit} to {ToUnit} (family root {RootTable} {RootId}){Note}",
            table, id, moved.FromUnit, moved.ToUnit, moved.FamilyRoot?.LogicalName ?? "-",
            moved.FamilyRoot is { } root ? root.Id.ToString("D") : "-", note);

    // ── Task 052f: the Assign-cascade allow-list and the per-row child check (design 052e §3.1, §3.2) ────────────────────

    private const string MovesNothingTeam =
        "Moves nothing: a team has no owner columns, so an Assign cannot re-own it. Never read per row.";

    private const string MovesNothingSharePointDocument =
        "Moves nothing: a SharePoint document is not stored in Dataverse (its rows are the files SharePoint lists under a "
        + "document location, AssignCascadeChildOwners), and its read is refused while that integration is off. Never read per row.";

    private const string MovesNothingExternalIdentity =
        "Moves nothing: an external identity has no owner columns (organization-owned). Never read per row.";

    private const string FollowsDocumentLocation =
        "Follows the record: the record's own SharePoint document location, which the owner accepted to follow the record's "
        + "owner (UAC-r2 round 4 item 3). Never read per row.";

    private const string FollowsAnalysisContent =
        "Follows the record: the analysis's own content, parental by design (sprk_analysis.xml). Never read per row.";

    private const string FollowsOwnersNotes =
        "Assign carries every note on the row; Repair re-owns the row only when every note on it is the row owner's.";

    /// <summary>
    /// Task 052b (review F1-a) / 052f (design 052e §3.1, owner 2026-11-18): the one-to-many relationships an owner write may
    /// cascade along, parent table to child table, each with the reason in its value. Key: <c>"{table}->{child table}"</c>. Exactly
    /// the design's "moves nothing" and "follows the record" entries. An accepted relationship is never read per row, except
    /// the note relationships in <see cref="AcceptedOnlyWithTheOwnersNotes"/>, which are read for a note owned by another
    /// principal. A relationship on <see cref="NeverAcceptedAssignCascadeChildren"/> or <see cref="NeverAcceptedAssignCascades"/>
    /// is refused even if it is added here (<see cref="IsAcceptedAssignCascade"/>).
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, string> AcceptedAssignCascades =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            // Moves nothing.
            ["sprk_matter->team"] = MovesNothingTeam,
            ["sprk_project->team"] = MovesNothingTeam,
            ["sprk_event->team"] = MovesNothingTeam,
            ["sprk_document->team"] = MovesNothingTeam,
            ["sprk_invoice->team"] = MovesNothingTeam,
            ["contact->team"] = MovesNothingTeam,
            ["contact->adx_externalidentity"] = MovesNothingExternalIdentity,
            ["sprk_matter->sharepointdocument"] = MovesNothingSharePointDocument,
            ["sprk_project->sharepointdocument"] = MovesNothingSharePointDocument,
            ["sprk_event->sharepointdocument"] = MovesNothingSharePointDocument,
            ["contact->sharepointdocument"] = MovesNothingSharePointDocument,

            // Follows the record.
            ["sprk_matter->sharepointdocumentlocation"] = FollowsDocumentLocation,
            ["sprk_project->sharepointdocumentlocation"] = FollowsDocumentLocation,
            ["sprk_event->sharepointdocumentlocation"] = FollowsDocumentLocation,
            ["contact->sharepointdocumentlocation"] = FollowsDocumentLocation,
            ["sprk_analysis->sprk_analysischatmessage"] = FollowsAnalysisContent,
            ["sprk_analysis->sprk_analysisemailmetadata"] = FollowsAnalysisContent,
            ["sprk_analysis->sprk_analysisworkingversion"] = FollowsAnalysisContent,
            ["sprk_event->annotation"] = FollowsOwnersNotes,
            ["sprk_analysis->annotation"] = FollowsOwnersNotes,
        };

    /// <summary>
    /// Task 052f fix round (owner decision "owner's notes only"): the accepted note relationships, whose Assign value carries
    /// every note on the row. Accepted with a per-row check: one app-only <c>top 1</c> read for a note on the row owned by a
    /// principal other than the row's current owner (compared by owner id and owner type); one keeps the row
    /// (<see cref="RecordRepairReason.OwnerAssignCascades"/>). A contact's notes are never accepted
    /// (<see cref="NeverAcceptedAssignCascades"/>).
    /// </summary>
    internal static readonly IReadOnlySet<string> AcceptedOnlyWithTheOwnersNotes =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "sprk_event->annotation", "sprk_analysis->annotation" };

    /// <summary>
    /// Task 052f (design 052e §3.1, owner Q5): the activity tables. Their rows change hands only through their person or the
    /// product, so no relationship to one is ever accepted; a row's activity children are read in ONE <c>activitypointer</c>
    /// read on <c>regardingobjectid</c>, which covers every activity type. An activity table missing here is still read, on its
    /// own table.
    /// </summary>
    internal static readonly IReadOnlySet<string> ActivityTables = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ActivityPointerTable, "appointment", "chat", "email", "fax", "letter", "phonecall", "recurringappointmentmaster",
        "socialactivity", "task", "adx_inviteredemption", "adx_portalcomment", "serviceappointment", "campaignactivity",
        "campaignresponse", "bulkoperation",
    };

    /// <summary>
    /// Task 052f (design 052e §3.1 "never accepted", D-204): child tables no Repair owner write may move, from any table —
    /// every activity table, actioncard, socialprofile, mailboxtrackingfolder and syncerror, and the tables written only by
    /// their own writer (<c>sprk_signal</c>, <c>sprk_decisionrecord</c>, <c>sprk_budgetrevision</c>). Listed so that an allow-list
    /// entry cannot be added for one by habit: <see cref="IsAcceptedAssignCascade"/> refuses it.
    /// </summary>
    internal static readonly IReadOnlySet<string> NeverAcceptedAssignCascadeChildren =
        new HashSet<string>(
            ActivityTables.Concat(
            [
                "actioncard", "socialprofile", "mailboxtrackingfolder", "syncerror",
                "sprk_signal", "sprk_decisionrecord", "sprk_budgetrevision",
            ]),
            StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Task 052f (design 052e §3.1, UAC-r2 U4, owner Q5): parent-to-child relationships never accepted. A child contact is a
    /// customer in its own right; a contact's notes stay where they are.
    /// </summary>
    internal static readonly IReadOnlySet<string> NeverAcceptedAssignCascades =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "contact->contact", "contact->annotation" };

    /// <summary>Task 052f: whether an owner write of a <paramref name="table"/> row may cascade to <paramref name="child"/>
    /// rows without reading them: on the allow-list and not on either never-accepted list.</summary>
    internal static bool IsAcceptedAssignCascade(string table, string child) =>
        !NeverAcceptedAssignCascadeChildren.Contains(child)
        && !NeverAcceptedAssignCascades.Contains($"{table}->{child}")
        && AcceptedAssignCascades.ContainsKey($"{table}->{child}");

    private const string ActivityPointerTable = "activitypointer";
    private const string RegardingObjectColumn = "regardingobjectid";
    private const string ActivityTypeColumn = "activitytypecode";
    private const string OwningUserColumn = "owninguser";
    private const string OwningTeamColumn = "owningteam";
    private const string SystemUserRolesTable = "systemuserroles";
    private const string RoleTable = "role";

    /// <summary>Task 052f fix round (D): how many children the race re-read asks for per relationship; a full page is logged as
    /// truncated.</summary>
    internal const int RaceReadTopCount = 50;

    /// <summary>Task 052f fix round (B): the System Administrator role's template id — the same in every business unit, so the
    /// role is matched by it, never by its name.</summary>
    internal static readonly Guid SystemAdministratorRoleTemplateId = new("627090ff-40a3-4053-8790-584edc5be201");

    /// <summary>
    /// Task 052f: the per-row child reads for <paramref name="table"/>'s Assign cascades — one per (child table, referencing
    /// column) the allow-list does not accept, every activity relationship on <c>regardingobjectid</c> folded into one
    /// <c>activitypointer</c> read; one per accepted note relationship (<see cref="AcceptedOnlyWithTheOwnersNotes"/>), for a note
    /// owned by another principal — and the relationships that cannot be read (no child table or no referencing column stated:
    /// unknown, never "no children"). Every listed relationship counts as cascading, an unstated Assign value included. Pure.
    /// </summary>
    internal static (IReadOnlyList<AssignCascadeChildRead> Reads, IReadOnlyList<AssignCascadeRelationship> Unreadable) ChildReadsOf(
        string table, IEnumerable<AssignCascadeRelationship> cascades)
    {
        var unreadable = new List<AssignCascadeRelationship>();
        var reads = new SortedDictionary<(string Table, string Column, AssignCascadeChildReadKind Kind), SortedSet<string>>();
        foreach (var cascade in cascades)
        {
            var child = cascade.ReferencingEntity?.Trim().ToLowerInvariant() ?? string.Empty;
            var kind = AssignCascadeChildReadKind.AnyChild;
            if (child.Length > 0 && IsAcceptedAssignCascade(table, child))
            {
                if (!AcceptedOnlyWithTheOwnersNotes.Contains($"{table}->{child}"))
                    continue;
                kind = AssignCascadeChildReadKind.NoteOfAnotherOwner;
            }

            var column = cascade.ReferencingAttribute?.Trim().ToLowerInvariant() ?? string.Empty;
            if (child.Length == 0 || column.Length == 0)
            {
                unreadable.Add(cascade);
                continue;
            }

            var key = kind == AssignCascadeChildReadKind.AnyChild && ActivityTables.Contains(child) && column == RegardingObjectColumn
                ? (ActivityPointerTable, RegardingObjectColumn, kind)
                : (child, column, kind);
            if (!reads.TryGetValue(key, out var names))
                reads[key] = names = new SortedSet<string>(StringComparer.Ordinal);
            names.Add(string.IsNullOrWhiteSpace(cascade.SchemaName) ? $"(unnamed) -> {child}" : cascade.SchemaName);
        }

        return (reads.Select(r => new AssignCascadeChildRead(r.Key.Table, r.Key.Column, r.Value.ToArray(), r.Key.Kind)).ToArray(),
            unreadable);
    }

    /// <summary>
    /// Task 052b (review F1-a) / 052f (design 052e §3.2): whether <paramref name="table"/> <paramref name="id"/>'s owner may be
    /// written. The table's Assign cascades are read app-only, once per pass when a pass is given (a successful read is kept; a
    /// failed one is kept as unknown, logged once). A row that needs a per-row child read needs the pass to have confirmed
    /// organization-level Read (<see cref="ReadDepthAsync"/>); otherwise it is unknown and nothing is read. Then one app-only
    /// <c>top 1</c> read per <see cref="ChildReadsOf"/> read; a read that fails is recorded and the next is still made. Refusal:
    /// <list type="bullet">
    /// <item><see cref="RecordRepairReason.OwnerAssignCascades"/> — some read found a child along an unaccepted relationship, or a
    /// note owned by a principal other than <paramref name="currentOwner"/> (an answer; logged with the relationship schema
    /// names), whatever the other reads gave;</item>
    /// <item><see cref="RecordRepairReason.OwnerAssignCascadeUnknown"/> — otherwise, when the metadata failed, the read depth is
    /// not confirmed, a child read failed or was refused, a relationship cannot be read, or the note check has no readable owner
    /// (fail closed: a fault, retried, never "no children").</item>
    /// </list>
    /// No refusal: the reads made, when the check began and the owner it compared against, to be asked again after the write
    /// (<see cref="AssignCascadeRaceAsync"/>). Internal for the tests: Repair re-owns only a user-owned row, so the note check's
    /// team-owner and unreadable-owner branches are asked directly there.
    /// </summary>
    internal async Task<AssignCascadeCheck> AssignCascadeCheckAsync(
        string table, Guid id, EntityReference? currentOwner, RecordRepairPassContext? pass, CancellationToken ct)
    {
        IReadOnlyList<AssignCascadeRelationship> cascades;
        if (pass is not null && pass.AssignCascadesUnknown(table))
        {
            return AssignCascadeCheck.Refused(RecordRepairReason.OwnerAssignCascadeUnknown);
        }

        if (pass is not null && pass.TryGetAssignCascades(table, out var kept))
        {
            cascades = kept;
        }
        else
        {
            try
            {
                cascades = await _entities.GetAssignCascadesAsync(table, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                if (pass is null || pass.KeepAssignCascadesUnknown(table))
                {
                    _logger.LogWarning(ex, "[RECORD-REPAIR] the relationship metadata of {Table} could not be read, so whether an " +
                                           "owner write would cascade cannot be told; no {Table} row is re-owned this pass (first: {Id})",
                        table, table, id);
                }

                return AssignCascadeCheck.Refused(RecordRepairReason.OwnerAssignCascadeUnknown);
            }

            pass?.KeepAssignCascades(table, cascades);
        }

        var (reads, unreadable) = ChildReadsOf(table, cascades);
        if (unreadable.Count > 0)
        {
            _logger.LogWarning(
                "[RECORD-REPAIR] {Table} {Id}: the relationship metadata does not say which table or column holds the children along " +
                "{Relationships}, so whether the row has any cannot be told; its owner is not written unless another read finds a child",
                table, id, string.Join(", ", unreadable.Select(c => $"{c.SchemaName} -> {c.ReferencingEntity} ({c.Assign ?? "unstated"})")));
        }

        // Fix round (B): a per-row child read with less than organization-level Read sees only some rows, so "none found" would
        // not mean none. Held unless the pass confirmed it; rows needing no per-row read are unaffected.
        if (reads.Count > 0 && await ReadDepthAsync(pass, ct).ConfigureAwait(false) != RecordRepairReadDepth.Confirmed)
        {
            _logger.LogInformation(
                "[RECORD-REPAIR] {Table} {Id} is not re-owned ({Reason}): per-row child checks need organization-level Read, which " +
                "this pass has not confirmed; the row is asked again", table, id, RecordRepairReason.OwnerAssignCascadeUnknown);
            return AssignCascadeCheck.Refused(RecordRepairReason.OwnerAssignCascadeUnknown);
        }

        var checkBegan = DateTime.UtcNow;
        var found = new List<AssignCascadeChildRead>();
        var faulted = 0;
        foreach (var read in reads)
        {
            if (read.Kind == AssignCascadeChildReadKind.NoteOfAnotherOwner && !IsUserOrTeam(currentOwner))
            {
                faulted++;
                _logger.LogWarning(
                    "[RECORD-REPAIR] {Table} {Id}: its owner could not be read as a user or a team, so whether a note along " +
                    "{Relationships} is owned by another principal cannot be told", table, id, string.Join(", ", read.Relationships));
                continue;
            }

            EntityCollection? children;
            try
            {
                children = await ReadAssignCascadeChildAsync(read, id, currentOwner, raceSince: null, top: 1, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                // Failed or refused: unknown, never "no children" (fail closed). Recorded; the other reads are still made.
                faulted++;
                _logger.LogWarning(ex,
                    "[RECORD-REPAIR] {Table} {Id}: its children along {Relationships} ({ChildTable}.{Column}) could not be read",
                    table, id, string.Join(", ", read.Relationships), read.Table, read.Column);
                continue;
            }

            if (children?.Entities is not { } rows)
            {
                faulted++;
                _logger.LogWarning(
                    "[RECORD-REPAIR] {Table} {Id}: the read of its children along {Relationships} ({ChildTable}.{Column}) returned no " +
                    "answer", table, id, string.Join(", ", read.Relationships), read.Table, read.Column);
                continue;
            }

            if (rows.Count > 0)
                found.Add(read);
        }

        if (found.Count > 0)
        {
            if (found.Where(f => f.Kind == AssignCascadeChildReadKind.AnyChild).SelectMany(f => f.Relationships).ToArray() is
                { Length: > 0 } anyChild)
            {
                _logger.LogInformation(
                    "[RECORD-REPAIR] {Table} {Id} is not re-owned ({Reason}): an owner write is an Assign, and the row has a child " +
                    "along {Relationships} (not on the accepted list); the mapping and the stamp are still repaired", table, id,
                    RecordRepairReason.OwnerAssignCascades, string.Join(", ", anyChild));
            }

            if (found.Where(f => f.Kind == AssignCascadeChildReadKind.NoteOfAnotherOwner).SelectMany(f => f.Relationships).ToArray() is
                { Length: > 0 } notes)
            {
                _logger.LogInformation(
                    "[RECORD-REPAIR] {Table} {Id} is not re-owned ({Reason}): an owner write is an Assign, which carries every note " +
                    "on the row, and the row has a note owned by another principal along {Relationships}; the mapping and the stamp " +
                    "are still repaired", table, id, RecordRepairReason.OwnerAssignCascades, string.Join(", ", notes));
            }

            return AssignCascadeCheck.Refused(RecordRepairReason.OwnerAssignCascades);
        }

        if (faulted > 0 || unreadable.Count > 0)
        {
            _logger.LogInformation(
                "[RECORD-REPAIR] {Table} {Id} is not re-owned ({Reason}): {Faulted} child read(s) gave no answer and {Unreadable} " +
                "relationship(s) cannot be read, and no other read found a child; the row is asked again", table, id,
                RecordRepairReason.OwnerAssignCascadeUnknown, faulted, unreadable.Count);
            return AssignCascadeCheck.Refused(RecordRepairReason.OwnerAssignCascadeUnknown);
        }

        return new AssignCascadeCheck(null, reads, checkBegan, currentOwner);
    }

    private static bool IsUserOrTeam(EntityReference? owner) =>
        owner is { Id: var ownerId, LogicalName: var type }
        && ownerId != Guid.Empty
        && (string.Equals(type, "systemuser", StringComparison.OrdinalIgnoreCase)
            || string.Equals(type, "team", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Task 052f fix round (B): whether the app identity holds organization-level Read for the per-row child reads — the System
    /// Administrator role held directly, matched by <see cref="SystemAdministratorRoleTemplateId"/>. Asked once per pass when a
    /// pass is given (<see cref="RecordRepairPassContext.ReadDepthAsync"/>), per call otherwise.
    /// </summary>
    private Task<RecordRepairReadDepth> ReadDepthAsync(RecordRepairPassContext? pass, CancellationToken ct) =>
        pass is null ? ReadOrganizationReadDepthAsync(ct) : pass.ReadDepthAsync(() => ReadOrganizationReadDepthAsync(ct));

    /// <summary>
    /// Task 052f fix round (B): one app-only read of the app identity's <c>systemuserroles</c> joined to <c>role</c> on
    /// <see cref="SystemAdministratorRoleTemplateId"/>. A row: <see cref="RecordRepairReadDepth.Confirmed"/>. None:
    /// <see cref="RecordRepairReadDepth.NotConfirmed"/> (a role held only through a team reads so too). The identity or the
    /// roles cannot be read, or no answer: <see cref="RecordRepairReadDepth.Faulted"/>. Only a row confirms. Each result other
    /// than Confirmed logs one error line stating the rule.
    /// </summary>
    private async Task<RecordRepairReadDepth> ReadOrganizationReadDepthAsync(CancellationToken ct)
    {
        const string Rule = "per-row child checks need organization-level Read; held";
        EntityCollection? roles;
        try
        {
            var identity = await _entities.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
            if (identity == Guid.Empty)
                throw new InvalidOperationException("The app identity came back empty.");

            var query = new QueryExpression(SystemUserRolesTable) { ColumnSet = new ColumnSet(false), TopCount = 1, NoLock = false };
            query.Criteria.AddCondition("systemuserid", ConditionOperator.Equal, identity);
            var role = query.AddLink(RoleTable, "roleid", "roleid", JoinOperator.Inner);
            role.LinkCriteria.AddCondition("roletemplateid", ConditionOperator.Equal, SystemAdministratorRoleTemplateId);
            roles = await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[RECORD-REPAIR] {Rule} ({Reason}): the app identity's roles could not be read, so organization-level " +
                                 "Read is not confirmed; every row that needs a per-row child read keeps its owner this pass", Rule,
                RecordRepairReason.OwnerAssignCascadeUnknown);
            return RecordRepairReadDepth.Faulted;
        }

        if (roles?.Entities is not { } rows)
        {
            _logger.LogError("[RECORD-REPAIR] {Rule} ({Reason}): the read of the app identity's roles returned no answer, so " +
                             "organization-level Read is not confirmed; every row that needs a per-row child read keeps its owner " +
                             "this pass", Rule, RecordRepairReason.OwnerAssignCascadeUnknown);
            return RecordRepairReadDepth.Faulted;
        }

        if (rows.Count > 0)
            return RecordRepairReadDepth.Confirmed;

        _logger.LogError("[RECORD-REPAIR] {Rule} ({Reason}): the app identity does not hold the role with template {Template} " +
                         "directly, so organization-level Read is not confirmed; every row that needs a per-row child read keeps its " +
                         "owner this pass", Rule, RecordRepairReason.OwnerAssignCascadeUnknown, SystemAdministratorRoleTemplateId);
        return RecordRepairReadDepth.NotConfirmed;
    }

    /// <summary>
    /// Task 052f (design 052e §3.2, the race; UAC-r2 U2): after a confirmed owner write, each child read the check made is asked
    /// again, up to <see cref="RaceReadTopCount"/> children each (a full page is logged as truncated). The check found no child
    /// along any of them, so a child found now was added after the check began and moved with the Assign; for a note
    /// relationship, a note created since the check began by a principal other than the previous owner. Each is logged with its
    /// table and id (<see cref="RecordRepairReason.OwnerAssignCascadeRaced"/>) and counted. Never undone here (known limit K1). A
    /// read that fails is logged and reported as unchecked.
    /// </summary>
    private async Task<(IReadOnlyList<RecordRepairRacedChild> Raced, bool Unchecked)> AssignCascadeRaceAsync(
        string table, Guid id, AssignCascadeCheck check, CancellationToken ct)
    {
        var raced = new List<RecordRepairRacedChild>();
        var notChecked = false;
        foreach (var read in check.Reads ?? [])
        {
            EntityCollection? children;
            try
            {
                children = await ReadAssignCascadeChildAsync(read, id, check.PreviousOwner, check.CheckBegan, RaceReadTopCount, ct)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                notChecked = true;
                _logger.LogError(ex,
                    "[RECORD-REPAIR] {Table} {Id} was re-owned, and its children along {Relationships} ({ChildTable}.{Column}) could " +
                    "not be read again, so a child added since the check cannot be ruled out", table, id,
                    string.Join(", ", read.Relationships), read.Table, read.Column);
                continue;
            }

            if (children?.Entities is not { } rows)
            {
                notChecked = true;
                _logger.LogError(
                    "[RECORD-REPAIR] {Table} {Id} was re-owned, and the read again of its children along {Relationships} " +
                    "({ChildTable}.{Column}) returned no answer", table, id, string.Join(", ", read.Relationships), read.Table,
                    read.Column);
                continue;
            }

            foreach (var child in rows)
            {
                var childTable = read.Table == ActivityPointerTable
                    && child.Attributes.TryGetValue(ActivityTypeColumn, out var type) && type is string { Length: > 0 } activity
                        ? activity
                        : read.Table;
                raced.Add(new RecordRepairRacedChild(childTable, child.Id, read.Relationships));
                _logger.LogWarning(
                    "[RECORD-REPAIR] {Table} {Id} ({Reason}): {ChildTable} {ChildId} was added along {Relationships} after the cascade " +
                    "check, and moved with the owner write; it is not moved back", table, id, RecordRepairReason.OwnerAssignCascadeRaced,
                    childTable, child.Id, string.Join(", ", read.Relationships));
            }

            if (rows.Count > 0)
            {
                var truncated = rows.Count >= RaceReadTopCount || children.MoreRecords;
                _logger.LogWarning(
                    "[RECORD-REPAIR] {Table} {Id} ({Reason}): {Count} child(ren) found again along {Relationships} (truncated: " +
                    "{Truncated}; the re-read asks for at most {Top})", table, id, RecordRepairReason.OwnerAssignCascadeRaced, rows.Count,
                    string.Join(", ", read.Relationships), truncated, RaceReadTopCount);
            }
        }

        return (raced, notChecked);
    }

    /// <summary>
    /// Task 052f: one app-only read of <paramref name="id"/>'s children along <paramref name="read"/>, at most
    /// <paramref name="top"/>. A note read (<see cref="AssignCascadeChildReadKind.NoteOfAnotherOwner"/>) asks, at the check, for a
    /// note not owned by <paramref name="owner"/> (by owner id and type: its owning user, or its owning team, differs or is
    /// empty); in the race (<paramref name="raceSince"/> given), for a note created since then by anyone but
    /// <paramref name="owner"/>.
    /// </summary>
    private Task<EntityCollection> ReadAssignCascadeChildAsync(
        AssignCascadeChildRead read, Guid id, EntityReference? owner, DateTime? raceSince, int top, CancellationToken ct)
    {
        var query = new QueryExpression(read.Table)
        {
            ColumnSet = read.Table == ActivityPointerTable ? new ColumnSet(ActivityTypeColumn) : new ColumnSet(false),
            TopCount = top,
            NoLock = false,
        };
        query.Criteria.AddCondition(read.Column, ConditionOperator.Equal, id);
        if (read.Kind == AssignCascadeChildReadKind.NoteOfAnotherOwner && owner is not null)
        {
            if (raceSince is { } since)
            {
                query.Criteria.AddCondition(RecordRepairPassContext.CreatedOnColumn, ConditionOperator.GreaterEqual, since);
                var notByTheOwner = query.Criteria.AddFilter(LogicalOperator.Or);
                notByTheOwner.AddCondition(RecordRepairPassContext.CreatedByColumn, ConditionOperator.NotEqual, owner.Id);
                notByTheOwner.AddCondition(RecordRepairPassContext.CreatedByColumn, ConditionOperator.Null);
            }
            else
            {
                var owning = string.Equals(owner.LogicalName, "team", StringComparison.OrdinalIgnoreCase)
                    ? OwningTeamColumn
                    : OwningUserColumn;
                var notTheOwners = query.Criteria.AddFilter(LogicalOperator.Or);
                notTheOwners.AddCondition(owning, ConditionOperator.NotEqual, owner.Id);
                notTheOwners.AddCondition(owning, ConditionOperator.Null);
            }
        }

        return _entities.RetrieveMultipleAsync(query, ct);
    }

    /// <summary>Task 052f: the cascade check's answer — a refusal reason, or none and the child reads it made, when the check
    /// began and the owner the row had (both asked again by the race).</summary>
    internal readonly record struct AssignCascadeCheck(
        string? Refusal, IReadOnlyList<AssignCascadeChildRead>? Reads, DateTime CheckBegan = default,
        EntityReference? PreviousOwner = null)
    {
        public static AssignCascadeCheck Refused(string reason) => new(reason, []);
    }

    /// <summary>The row, read committed with every column (the reparent's whole-row read); <c>null</c> when it does not exist.</summary>
    private async Task<Entity?> ReadRowForRepairAsync(string table, Guid id, CancellationToken ct)
    {
        var query = new QueryExpression(table)
        {
            ColumnSet = new ColumnSet(true),
            TopCount = 1,
            NoLock = false,
        };
        query.Criteria.AddCondition($"{table}id", ConditionOperator.Equal, id);
        return (await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities.FirstOrDefault();
    }

    // ── Step 3: mapping ─────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Step 3 against the row's current values: the source inferred from the row's filing (FR-03: its pair, else its one
    /// filed-under parent; the record-type catalog read app-only), the profile, the source read app-only
    /// (<see cref="MappingSourceReader.System"/>, no probe), then <see cref="CreateTimeFieldMapping.ApplyFillOnly"/> — the
    /// create's own fill decision — over a copy of the row. A mapped value that would file the row under a record (a filing
    /// or ownership-parent lookup, or an I-1 stamp column) is not written: Repair never re-files a row. Task 052a: both
    /// tables' column metadata is read app-only first — task 067: a field-secured column of the source (the row's filing parent)
    /// is copied too, except an access-model column (<see cref="AccessModelSourceColumns"/>), which is neither read for mapping nor
    /// copied; a mapped value its column cannot take is not written, Money columns get a Money (#2124), and metadata that
    /// cannot be read maps nothing.
    /// </summary>
    private async Task RepairMappingAsync(
        string table, RecordTableRule rule, Entity row, IReadOnlyList<RecordOwnershipParent> ownerParents,
        Dictionary<string, object> patch, HashSet<string> mappedColumns, List<RecordRepairField> report, List<string> warnings,
        RecordRepairPassContext? pass, CancellationToken ct)
    {
        if (!rule.MappingApplies)
        {
            report.Add(RecordRepairField.Skipped(RecordRepairPart.Mapping, null, RecordRepairReason.MappingExcluded));
            return;
        }

        var mappedHere = new List<string>(); // the patch's mapping columns, removed again on a fault (the owner may be in it)
        try
        {
            // A stamped child's I-1 stamp columns are COPIES of its source's root, not filings: leaving them in would read the
            // row as filed under two records (its source and the root), which FR-03 cannot tell apart.
            var copies = StampCopyColumns(table, row);
            var resolution = await MappingSourceResolver.ResolveAsync(
                    table, null, null, row.Attributes.Where(a => a.Value is not null && !copies.Contains(a.Key)).ToArray(),
                    RecordTypeTableAppOnlyAsync, ct)
                .ConfigureAwait(false);
            if (resolution.Source is not { } source)
            {
                if (resolution.Origin == MappingSourceOrigin.Undetermined)
                {
                    report.Add(RecordRepairField.Skipped(RecordRepairPart.Mapping, null, RecordRepairReason.MappingSourceUndetermined));
                }
                else
                {
                    // FR-03: filed under nothing, so no source — the silent no-op, counted by the caller from this code.
                    report.Add(RecordRepairField.Skipped(RecordRepairPart.Mapping, null, RecordRepairReason.MappingSourceNone));
                }

                return;
            }

            // Review F1-e (i): the source must be a record the owner step resolved over. The pair can name ANY table and is
            // free text any writer sets; a source the owner was not decided over was never checked for secure data.
            if (!ownerParents.Any(p => p.RecordId == source.RecordId
                    && string.Equals(p.EntityLogicalName, source.EntityLogicalName, StringComparison.OrdinalIgnoreCase)))
            {
                _logger.LogWarning("[RECORD-REPAIR] {Table} {Id}: the mapping source {Source} {SourceId} is not what the owner was " +
                                   "decided over; nothing was mapped", table, row.Id, source.EntityLogicalName, source.RecordId);
                report.Add(RecordRepairField.Skipped(RecordRepairPart.Mapping, null, RecordRepairReason.MappingSourceUndetermined));
                return;
            }

            FieldMappingProfileEntity? profile;
            try
            {
                profile = await _appOnly
                    .GetFieldMappingProfileWithRulesAsync(source.EntityLogicalName, table, activeRulesOnly: true, ct)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[RECORD-REPAIR] the field-mapping profile {Source} -> {Table} could not be read for {Id}; " +
                                       "nothing was mapped", source.EntityLogicalName, table, row.Id);
                warnings.Add(MappingConfigurationUnreadable);
                report.Add(RecordRepairField.Skipped(RecordRepairPart.Mapping, null, RecordRepairReason.MappingUnavailable));
                return;
            }

            var rules = (profile?.Rules ?? []).Select(NormalizedRule).ToList();
            // spaarke-ip-module-r1: a rule that reads a right's value record is not applied, and its target is named.
            warnings.AddRange(rules.Where(IpFamilyValues.IsReadBy).Select(r => IpFamilyValues.RuleSkippedWarning(r.TargetField)));
            rules.RemoveAll(IpFamilyValues.IsReadBy);
            if (rules.Count == 0)
            {
                report.Add(RecordRepairField.Skipped(RecordRepairPart.Mapping, null, RecordRepairReason.MappingNoRules));
                return;
            }

            // Task 052a: both tables' column metadata, read app-only before anything is read from the source (owner decision
            // 2026-10-21, option 1; UAC-r2 condition 1: metadata that cannot be read, or does not say, maps nothing).
            if (await SourceColumnsRepairMayCopyAsync(table, row.Id, source.EntityLogicalName, rules, warnings, pass, ct)
                    .ConfigureAwait(false) is not { } sourceAnswer)
            {
                report.Add(RecordRepairField.Skipped(RecordRepairPart.Mapping, null, RecordRepairReason.MappingSourceMetadataUnavailable));
                return;
            }

            if (await ColumnMetadataForRepairAsync(table, row.Id, pass, ct).ConfigureAwait(false) is not { } targetColumns)
            {
                report.Add(RecordRepairField.Skipped(RecordRepairPart.Mapping, null, RecordRepairReason.MappingTargetMetadataUnavailable));
                return;
            }

            // The source's own secure status (review F1-e (ii)) and, task 022c, its Access Permission (where its table carries
            // the column) are read in the same one read as its mapped columns.
            var copyable = sourceAnswer.Copyable;
            var sourceColumns = copyable
                .Concat(SourceGateColumns(source.EntityLogicalName))
                .Concat(MappingSourceAccessColumns(source.EntityLogicalName))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            var read = await MappingSourceReadProbe.ReadAsync(
                    MappingSourceReader.System, source, sourceColumns, _entities, _logger, ct)
                .ConfigureAwait(false);
            if (!read.Readable || read.Record is null)
            {
                // Fail closed: a source that cannot be read cannot be told not secure, so nothing is copied from it.
                // K4: the probe's warning addresses a caller ("not available to you"); Repair runs as the system principal.
                warnings.Add(RepairSourceUnreadableWarning);
                report.Add(RecordRepairField.Skipped(RecordRepairPart.Mapping, null, RecordRepairReason.MappingSourceUnreadable));
                return;
            }

            if (!await SourceMayBeCopiedAsync(table, row, source, read.Record, ct).ConfigureAwait(false))
            {
                report.Add(RecordRepairField.Skipped(RecordRepairPart.Mapping, null, RecordRepairReason.MappingSourceSecure));
                return;
            }

            // Task 022c (the Restricted-source rule, as the create applies it): values mapped from a Restricted source, or from a
            // source whose Access Permission cannot be read, are written only into a row that is Restricted. The row's answer is
            // its stored value (Repair never maps sprk_accesspermission), held by the whole-row read: nothing more is read.
            var sourceAccess = MappingSourceAccessOf(source.EntityLogicalName, read.Record);
            if (sourceAccess is MappingSourceAccess.Restricted or MappingSourceAccess.Unreadable
                && !StoredRowIsRestricted(table, row))
            {
                _logger.LogInformation("[RECORD-REPAIR] {Table} {Id}: the mapping source {Source} {SourceId} is {Access} and the row " +
                                       "is not Restricted; nothing was mapped", table, row.Id, source.EntityLogicalName,
                    source.RecordId, sourceAccess);
                report.Add(RecordRepairField.Skipped(RecordRepairPart.Mapping, null, RecordRepairReason.MappingSourceRestricted));
                return;
            }

            var target = new Entity(table, row.Id);
            foreach (var (column, value) in row.Attributes)
                target[column] = value;

            // UAC-r2 condition (b) F1-1: on top of Create's protected set (unchanged), the columns Repair never maps on any table.
            var neverMapped = ColumnsRepairNeverMaps(table, row);
            var protectedColumns = new HashSet<string>(ProtectedFromMapping(table, rule, serverSetLookupColumns: null),
                StringComparer.OrdinalIgnoreCase);
            protectedColumns.UnionWith(neverMapped.Keys);
            // Review R3 (FR-38), task 041 (FR-40): on a search-indexed table both index columns are server-owned and nothing writes
            // them, so a rule that targets either never copies the parent's index. Kept here, not in ProtectedFromMapping:
            // create's step 3 drops a mapped index itself (and logs it, origin=mapping), so its behaviour stays as it is.
            // Data-onboarding task 015 slice 4c: the shared set (the same two columns), not a copy of it.
            if (rule.SearchIndexed)
                protectedColumns.UnionWith(RecordColumnSets.SearchIndexColumns);

            // Task 052a: only the columns Repair may copy reach the engine — a gate column (the owner, the secure flag) is read to
            // decide the gate, never copied unless a rule names it and Repair may copy it (task 067: any column of the row's
            // filing parent, field-secured or not, except a field-secured access-model column). #2124: the row's Money columns,
            // so a Default or an expression into one is written as a Money.
            var copySource = CopyableSource(source.EntityLogicalName, read.Record, copyable);
            var written = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            CreateTimeFieldMapping.ApplyFillOnly(
                rules, target, copySource, protectedColumns, warnings, _logger,
                moneyAttributes: MoneyColumns(targetColumns), mappedColumns: written);

            var columns = rules
                .Select(r => r.TargetField?.Trim())
                .Where(c => !string.IsNullOrEmpty(c))
                .Select(c => c!)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.Ordinal);
            // Task 080: whether the row is an email document, from the row as read (every column).
            var isEmailDocument = EmailDocumentMappingTargets.IsEmailDocument(row);
            foreach (var column in columns)
            {
                if (DocumentServerOwnedRefusal(table, column) is { } serverOwned)
                {
                    // UAC-r2: a document's access record and its D7 links are Spaarke's. Fill-only does not make a write safe:
                    // filling an empty link changes who sees the document.
                    report.Add(RecordRepairField.Skipped(RecordRepairPart.Mapping, column, serverOwned));
                    continue;
                }

                if (EmailDocumentMappingTargets.Refuses(table, column, isEmailDocument))
                {
                    // Task 080: an email document's record links follow its email (one writer); a mapping rule never fills one.
                    report.Add(HoldsValue(row, column)
                        ? RecordRepairField.Present(RecordRepairPart.Mapping, column)
                        : RecordRepairField.Skipped(RecordRepairPart.Mapping, column, RecordRepairReason.MappedValueEmailDocumentLink));
                    continue;
                }

                if (neverMapped.TryGetValue(column, out var neverReason))
                {
                    // F1-1: never filled, even where empty — the value would decide access or filing, not describe the row.
                    report.Add(HoldsValue(row, column)
                        ? RecordRepairField.Present(RecordRepairPart.Mapping, column)
                        : RecordRepairField.Skipped(RecordRepairPart.Mapping, column, neverReason));
                    continue;
                }

                if (written.Contains(column) && target.Attributes.TryGetValue(column, out var value) && value is not null)
                {
                    if (WouldFileTheRow(table, column, value))
                    {
                        report.Add(RecordRepairField.Skipped(RecordRepairPart.Mapping, column, RecordRepairReason.MappedValueWouldRefile));
                        continue;
                    }

                    if (value is string text && string.IsNullOrWhiteSpace(text))
                    {
                        // Review F1-c (NFR-03): a blank mapped string is no value — written, it would read as unset again and be
                        // written on every pass.
                        report.Add(RecordRepairField.Skipped(RecordRepairPart.Mapping, column, RecordRepairReason.MappingNoValue));
                        continue;
                    }

                    var (unfit, columnValue) = TargetColumnValue(targetColumns, column, value);
                    if (unfit is not null || columnValue is null)
                    {
                        // Task 052a (task 016 K-1; review F1): a value Dataverse would refuse is left out, so it cannot fail the
                        // whole update.
                        report.Add(RecordRepairField.Skipped(RecordRepairPart.Mapping, column,
                            unfit ?? RecordRepairReason.MappedValueTypeMismatch));
                        continue;
                    }

                    patch[column] = columnValue;
                    mappedHere.Add(column);
                    report.Add(RecordRepairField.Repaired(RecordRepairPart.Mapping, column));
                }
                else if (HoldsValue(row, column))
                {
                    report.Add(RecordRepairField.Present(RecordRepairPart.Mapping, column));
                }
                else
                {
                    report.Add(RecordRepairField.Skipped(RecordRepairPart.Mapping, column, RecordRepairReason.MappingNoValue));
                }
            }

            // Task 067 (C7): each value Repair copied from a field-secured column of the filing parent, by rule, source and target
            // column (never the value).
            if (sourceAnswer.CopiedSecured.Count > 0)
            {
                var copiedSecured = new HashSet<string>(sourceAnswer.CopiedSecured, StringComparer.OrdinalIgnoreCase);
                var repairedTargets = new HashSet<string>(mappedHere, StringComparer.OrdinalIgnoreCase);
                foreach (var copied in rules.Where(r => r.TargetField?.Trim() is { Length: > 0 } t && repairedTargets.Contains(t)))
                {
                    var secured = CreateTimeFieldMapping.CollectSourceColumns([copied]).Where(copiedSecured.Contains).ToArray();
                    if (secured.Length > 0)
                    {
                        _logger.LogInformation(
                            "[RECORD-REPAIR] {Table} {Id}: rule {RuleId} copied the field-secured column(s) {SourceTable}.{SourceColumns} " +
                            "of the filing parent into {TargetColumn}", table, row.Id, copied.Id, source.EntityLogicalName,
                            string.Join(",", secured), copied.TargetField?.Trim());
                    }
                }
            }

            // #2247: what the write asks the app-only refusal over (a fault above maps nothing, so adds nothing).
            mappedColumns.UnionWith(mappedHere);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[RECORD-REPAIR] mapping {Table} {Id} faulted; nothing was mapped", table, row.Id);
            foreach (var mapped in mappedHere)
                patch.Remove(mapped);
            report.RemoveAll(f => f.Part == RecordRepairPart.Mapping);
            warnings.Add(MappingFaulted);
            report.Add(RecordRepairField.Skipped(RecordRepairPart.Mapping, null, RecordRepairReason.MappingUnavailable));
        }
    }

    /// <summary>
    /// Why <paramref name="column"/> of a <paramref name="table"/> row is never written by Repair's mapping, or <c>null</c>:
    /// the app-only refusal every generic writer asks (<see cref="InheritedAccessPermission.RefuseAppOnlyWrite"/>, asked per
    /// rule as the field-mapping push asks it) — a document's Access Permission and own-narrowing record, and its D7 links
    /// (#2170), and on every table the owner and the creator (#2247). Its code is the reason reported.
    /// </summary>
    private static string? DocumentServerOwnedRefusal(string table, string column) =>
        InheritedAccessPermission.RefuseAppOnlyWrite(table, [column]) is { } refused
            ? refused.RefusalCode ?? InheritedAccessPermission.AppOnlyDocumentWriteReasonCode
            : null;

    /// <summary>
    /// The mapped source columns Repair may read and copy (task 052a; task 067, owner 2026-11-27: "Yes also field secured
    /// values"). The source is the row's own filing parent (FR-03, checked against the parents the owner was decided over), so a
    /// column its metadata states is field-secured is copied too, EXCEPT an access-model column
    /// (<see cref="AccessModelSourceColumns"/>, UAC-r2 C3): one of those, field-secured or not (#4409), is left out, logged, and each
    /// rule that reads one is named in a warning by its target. A column the table does not have is left out (nothing to read or
    /// copy). <c>null</c> — map nothing for the row (UAC-r2 condition 1, fail closed) — when the metadata cannot be read, comes
    /// back empty, or does not say whether a mapped column is secured (kept: an access-model column cannot be told apart
    /// otherwise, and the answer is per profile).
    /// </summary>
    /// <remarks>Task 032b-1: a wrapper over <see cref="MappingColumnMetadata.CopyableSourceColumns"/> (the shared gate) that keeps
    /// Repair's log lines. <see cref="RepairSourceColumns.CopiedSecured"/> are the field-secured columns now copied (C7 logs each
    /// value copied from one).</remarks>
    private async Task<RepairSourceColumns?> SourceColumnsRepairMayCopyAsync(
        string table, Guid rowId, string sourceTable, IReadOnlyList<FieldMappingRuleEntity> rules, List<string> warnings,
        RecordRepairPassContext? pass, CancellationToken ct)
    {
        if (await ColumnMetadataForRepairAsync(sourceTable, rowId, pass, ct).ConfigureAwait(false) is not { } columns)
            return null;

        var answer = MappingColumnMetadata.CopyableSourceColumns(columns, CreateTimeFieldMapping.CollectSourceColumns(rules));
        if (answer.Copyable is not { } copyable)
        {
            _logger.LogWarning("[RECORD-REPAIR] {Table} {Id}: the metadata of the mapping source column {Source}.{Column} does not " +
                               "say whether it is field-secured; nothing was mapped", table, rowId, sourceTable, answer.UnknownColumn);
            return null;
        }

        // #4409 (UAC-r2 C3): an access-model source column is never copied by Repair, field-secured or not, as create, send and
        // push keep it behind the caller's view (Repair has no caller). This wrapper is the shared gate's only caller.
        var notCopied = copyable.Concat(answer.Secured).Where(AccessModelSourceColumns.Contains)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var copiedSecured = answer.Secured.Where(c => !AccessModelSourceColumns.Contains(c)).ToArray();
        var copiedUnsecured = copyable.Where(c => !AccessModelSourceColumns.Contains(c)).ToArray();
        if (notCopied.Length > 0)
        {
            _logger.LogInformation("[RECORD-REPAIR] {Table} {Id}: the access-model source column(s) {Columns} of {Source} are not " +
                                   "copied", table, rowId, string.Join(", ", notCopied), sourceTable);
            var notCopiedSet = new HashSet<string>(notCopied, StringComparer.OrdinalIgnoreCase);
            foreach (var target in AccessModelSourceColumns.TargetsOfRulesReadingOne(
                         rules.Where(r => CreateTimeFieldMapping.CollectSourceColumns([r]).Any(notCopiedSet.Contains))))
            {
                warnings.Add(AccessModelSourceColumns.NotCopiedByRepairWarning(target));
            }
        }

        return new RepairSourceColumns([.. copiedUnsecured, .. copiedSecured], copiedSecured);
    }

    /// <summary>The mapped source columns Repair reads and copies, and those of them that are field-secured (task 067).</summary>
    private sealed record RepairSourceColumns(IReadOnlyList<string> Copyable, IReadOnlyList<string> CopiedSecured);

    /// <summary>
    /// <paramref name="table"/>'s column metadata, read app-only (<see cref="IGenericEntityService.GetColumnMetadataAsync"/>,
    /// task 052a), or <c>null</c> when it faulted or came back empty (an empty answer cannot be told from a failed read).
    /// Cancellation is rethrown. Task 032b-1: a wrapper over <see cref="MappingColumnMetadata.ReadAsync"/> (the shared gate)
    /// that keeps Repair's log lines. Task 052b: within a repair pass (<paramref name="pass"/>) a table's columns are read once and
    /// kept for the pass; a fault or an empty answer is never kept.
    /// </summary>
    private async Task<IReadOnlyDictionary<string, ColumnMetadata>?> ColumnMetadataForRepairAsync(
        string table, Guid rowId, RecordRepairPassContext? pass, CancellationToken ct)
    {
        if (pass is not null && pass.TryGetColumns(table, out var kept))
            return kept;

        pass?.CountMetadataRead();
        var read = await MappingColumnMetadata.ReadAsync(_entities, table, ct).ConfigureAwait(false);
        if (read.Columns is { } columns)
        {
            pass?.KeepColumns(table, columns);
            return columns;
        }

        if (read.Fault is { } fault)
        {
            _logger.LogWarning(fault, "[RECORD-REPAIR] the column metadata of {Table} could not be read while repairing {Id}; nothing " +
                                      "was mapped", table, rowId);
        }
        else
        {
            _logger.LogWarning("[RECORD-REPAIR] the column metadata of {Table} came back empty while repairing {Id}; nothing was " +
                               "mapped", table, rowId);
        }

        return null;
    }

    /// <summary>The engine's source: the read row's <paramref name="copyable"/> columns only, with their labels.</summary>
    private static Entity CopyableSource(string sourceTable, Entity read, IReadOnlyCollection<string> copyable)
    {
        var source = new Entity(sourceTable, read.Id);
        foreach (var column in copyable)
        {
            if (read.Attributes.TryGetValue(column, out var value))
                source[column] = value;
            if (read.FormattedValues.TryGetValue(column, out var label))
                source.FormattedValues[column] = label;
        }

        return source;
    }

    /// <summary>The Money columns of a table (#2124: a Default or an expression into one is written as a <see cref="Money"/>).</summary>
    private static IReadOnlySet<string> MoneyColumns(IReadOnlyDictionary<string, ColumnMetadata> columns) =>
        columns.Values
            .Where(c => string.Equals(c.AttributeType, nameof(Microsoft.Xrm.Sdk.Metadata.AttributeTypeCode.Money), StringComparison.OrdinalIgnoreCase))
            .Select(c => c.LogicalName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The mapped <paramref name="value"/> as the SDK writes it to <paramref name="column"/> of the row's table, or why it is not
    /// written (task 052a; review F1, K4) — each a refusal the SDK would otherwise give for the WHOLE update, and with it the
    /// row's owner repair, on every pass. Task 032b-1: the check is the shared <see cref="MappedTargetFit.Check"/>, moved there
    /// unchanged; its refusals are listed on it.
    /// </summary>
    private static (string? Refusal, object? Value) TargetColumnValue(
        IReadOnlyDictionary<string, ColumnMetadata> columns, string column, object value) =>
        MappedTargetFit.Check(columns, column, value);

    /// <summary>A secure root's security business unit (provisioning's; it decides where the record's access lives).</summary>
    private const string SecurityBusinessUnitColumn = "sprk_securitybu";

    /// <summary>A record's SharePoint Embedded container (provisioning's; it decides where its documents' access lives).</summary>
    private const string ContainerColumn = "sprk_containerid";

    /// <summary>
    /// The access columns that are NEVER a mapping target, on any table and from any source (unified-access-control-r2,
    /// 2026-11-12): the secure flag, the Access Permission, the access inheritance record, the security unit and the container.
    /// They decide access and change only through the access endpoints and the stamp / reconcile path. Repair skips them
    /// (<see cref="ColumnsRepairNeverMaps"/>, <see cref="RecordRepairReason.MappedValueConfersAccess"/>), and the field-mapping
    /// push skips a rule that targets one, visibly, with its code (task 022c,
    /// <c>FieldMappingEndpoints.AccessColumnNotMappedReasonCode</c>). The regarding pair is not in this list. Pure.
    /// </summary>
    internal static readonly IReadOnlySet<string> AccessColumnsNeverMapped = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        AccessFollowsParent.SecureFlagColumn, InheritedAccessPermission.Column, AccessInheritance.Column,
        SecurityBusinessUnitColumn, ContainerColumn,
    };

    /// <summary>
    /// UAC-r2 condition (b) F1-1: the target columns Repair's mapping never fills on <paramref name="table"/>, each with its
    /// reason — on EVERY table, not only where Create's protected set names them (Create's set is unchanged). The secure flag,
    /// the access record, the access inheritance, the security unit and the container decide access
    /// (<see cref="RecordRepairReason.MappedValueConfersAccess"/>); the regarding pair decides the filing
    /// (<see cref="RecordRepairReason.MappedValueWouldRefilePair"/>); the table's Assigned / access-conferring columns grant
    /// access (<see cref="RecordRepairReason.MappedValueAssignsAccess"/>), from BOTH the canonical registry
    /// (<see cref="MembershipOptionsDefaults.CanonicalAccessConferringRegistry"/>) and the bound one
    /// (<see cref="MembershipOptions.AccessConferringRoles"/>, which <c>AssignedAccessMaterializer.RegistryFor</c> reads), so
    /// neither can be widened past the other. A fault reading the bound registry propagates to the mapping step, which then
    /// maps nothing (fail closed). Task 032b-1: the table's display copies
    /// (<see cref="MembershipOptionsDefaults.DisplayCopyColumns"/>) are never filled either
    /// (<see cref="RecordRepairReason.MappedValueIsDisplayCopy"/>). Internal so a seam test can ask it directly.
    /// spaarke-ip-module-r1 DEF-31: with the <paramref name="row"/> of an IP right as read, also the columns that were emptied on it
    /// (<see cref="RecordRepairReason.MappedValueEmptiedOnTheRight"/>), after every reason above.
    /// </summary>
    internal IReadOnlyDictionary<string, string> ColumnsRepairNeverMaps(string table, Entity? row = null)
    {
        // A column → reason map of what is NOT written (never a payload): built from column lists.
        var columns = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var column in AccessColumnsNeverMapped)
            columns.TryAdd(column, RecordRepairReason.MappedValueConfersAccess);
        foreach (var column in new[] { SecureRootInheritance.PairIdColumn, SecureRootInheritance.PairTypeColumn })
            columns.TryAdd(column, RecordRepairReason.MappedValueWouldRefilePair);

        var conferring = new List<AccessConferringColumn>();
        if (MembershipOptionsDefaults.CanonicalAccessConferringRegistry.TryGetValue(table, out var canonical))
            conferring.AddRange(canonical);
        using (var scope = _scopes.CreateScope())
        {
            if (scope.ServiceProvider.GetService<IOptions<MembershipOptions>>()?.Value.AccessConferringRoles.Entities
                    .TryGetValue(table, out var bound) == true && bound is not null)
            {
                conferring.AddRange(bound);
            }
        }

        foreach (var field in conferring.Select(c => c?.Field?.Trim()).Where(f => !string.IsNullOrEmpty(f)))
            columns.TryAdd(field!, RecordRepairReason.MappedValueAssignsAccess);

        // Task 032b-1: a display copy (an invoice's attorney columns) is set at create only; Repair never re-fills it.
        if (MembershipOptionsDefaults.DisplayCopyColumns.TryGetValue(table, out var displayCopies))
        {
            foreach (var column in displayCopies)
                columns.TryAdd(column, RecordRepairReason.MappedValueIsDisplayCopy);
        }

        // spaarke-ip-module-r1 task 030 (task 021 K1): an IP family's or right's key fields are fixed after create and change only
        // through the typed key-field change (IpKeyFieldChange), which runs the IP checks; every generic update path refuses them
        // (RecordTableRules.RefuseFixedAfterCreateColumns). Repair runs after create, so it never fills one, even where empty.
        // Review (adversarial pass 1): every IP table that carries the family stamp too (its link, inventor link and ownership
        // rows), so a row's family lookup is never filled by a mapping either.
        if (RecordTableRules.Find(table) is { } ipRule
            && (Sprk.Bff.Api.Services.Ip.IpKeyFieldChange.Tables.Contains(table, StringComparer.OrdinalIgnoreCase)
                || ipRule.FixedAfterCreateColumns.Contains(Sprk.Bff.Api.Services.Ip.IpFamilyInvariant.StampColumn)))
        {
            foreach (var column in ipRule.FixedAfterCreateColumns)
                columns.TryAdd(column, RecordRepairReason.MappedValueFixedAfterCreate);
        }

        foreach (var column in ColumnsEmptiedOnTheRight(table, row))
            columns.TryAdd(column, RecordRepairReason.MappedValueEmptiedOnTheRight);

        return columns;
    }

    /// <summary>
    /// spaarke-ip-module-r1 DEF-31: the columns of an IP right that its value record (<see cref="IpFamilyValues"/>) says the family gave a value
    /// and that hold none now: a person emptied them. None on another table, and none for a column with no entry or an entry of "nothing".
    /// </summary>
    private static IEnumerable<string> ColumnsEmptiedOnTheRight(string table, Entity? row)
    {
        if (row is null || !IpFamilyValues.Tracks(table))
            return [];

        var entries = IpFamilyValues.Parse(row.GetAttributeValue<string>(IpFamilyValues.Column));
        return entries.Keys.Where(column => IpFamilyValues.WasGivenAValue(row.Id, column, entries) && !HoldsValue(row, column));
    }

    /// <summary>
    /// spaarke-ip-module-r1 DEF-31: adds the value record's new text to the <paramref name="patch"/> of an IP right, so that a filled value and its
    /// entry are written together or not at all. Entries only for the columns the mapping fills in this patch, over the entries of the row as
    /// read; a patch that fills none, or whose values did not come from the family, is left as it is. The mapping reads only from a record the
    /// owner was decided over, so filing parents that are all families name the family as the source.
    /// </summary>
    private void AddFamilyValues(
        string table, Entity row, IReadOnlyCollection<RecordOwnershipParent> filedUnder, IReadOnlySet<string> mapped, Dictionary<string, object> patch)
    {
        if (!IpFamilyValues.Tracks(table) || filedUnder.Count == 0
            || !filedUnder.All(p => string.Equals(p.EntityLogicalName, IpFamilyInvariant.FamilyTable, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        var entries = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var column in patch.Keys.Where(mapped.Contains))
        {
            if (IpFamilyValues.Canonical(patch[column]) is { } given)
                entries[column] = IpFamilyValues.Fingerprint(row.Id, column, given);
        }

        if (entries.Count == 0)
            return;

        var stored = row.GetAttributeValue<string>(IpFamilyValues.Column);
        var (text, leftOut) = IpFamilyValues.Merge(stored, entries);
        if (leftOut.Count > 0)
        {
            _logger.LogWarning("[RECORD-REPAIR] {Table} {Id}: no record of the family's value for ({Columns}): it does not fit", table, row.Id,
                string.Join(", ", leftOut));
        }

        if (text is not null && text != stored)
            patch[IpFamilyValues.Column] = text;
    }

    /// <summary>The source columns Repair reads to tell whether it may copy from it (review F1-e (ii)): the shared
    /// <see cref="MappingSourceCopyGate.SourceGateColumns"/> (task 032b-1).</summary>
    private static IEnumerable<string> SourceGateColumns(string sourceTable) => MappingSourceCopyGate.SourceGateColumns(sourceTable);

    /// <summary>
    /// Review F1-e (ii), belt and braces over the owner gate: whether the source's data may be copied into the row. Not when
    /// the source is a secure-flagged root whose flag is not an explicit <c>false</c> (empty reads as flagged), or is owned
    /// by the Secure Record owner team, unless the row is owned by that Secure team. Anything that cannot be told — an
    /// owner that did not come back, a fault deciding the team, or (review pass 3) a Secure Record owner team that is
    /// missing or ambiguous when a team owns the source — is secure (fail closed). Task 032b-1: the decision is the shared
    /// <see cref="MappingSourceCopyGate.DecideAsync"/>; this wrapper keeps Repair's log lines and maps
    /// <see cref="MappingSourceCopyVerdict.Allowed"/> to <c>true</c> and every other answer to <c>false</c>.
    /// </summary>
    private async Task<bool> SourceMayBeCopiedAsync(string table, Entity row, MappingSource source, Entity read, CancellationToken ct)
    {
        MappingSourceCopyDecision decision;
        try
        {
            // Read inside the guard, as before the move: an owner value of the wrong type is "could not be told" (fail closed).
            var rowOwner = row.GetAttributeValue<EntityReference>(OwnerColumn);
            decision = await MappingSourceCopyGate.DecideAsync(source.EntityLogicalName, read, rowOwner, _shares.SecureOwnerTeamAsync, ct)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            decision = MappingSourceCopyDecision.Unknown(MappingSourceCopyGate.ReasonFault, ex);
        }

        switch (decision)
        {
            case { Verdict: MappingSourceCopyVerdict.Allowed }:
                return true;
            case { Verdict: MappingSourceCopyVerdict.Secure }:
                _logger.LogInformation("[RECORD-REPAIR] {Table} {Id}: the mapping source {Source} {SourceId} is secure and the row " +
                                       "is not isolated; nothing was mapped", table, row.Id, source.EntityLogicalName, source.RecordId);
                return false;
            case { Reason: MappingSourceCopyGate.ReasonSourceOwnerMissing }:
                _logger.LogWarning("[RECORD-REPAIR] {Table} {Id}: the owner of the mapping source {Source} {SourceId} did not come " +
                                   "back; nothing was mapped", table, row.Id, source.EntityLogicalName, source.RecordId);
                return false;
            case { Reason: MappingSourceCopyGate.ReasonSecureTeamMissing or MappingSourceCopyGate.ReasonSecureTeamAmbiguous }:
                _logger.LogWarning("[RECORD-REPAIR] {Table} {Id}: the Secure Record owner team is {State}, so whether the mapping " +
                                   "source {Source} {SourceId} is secure cannot be told; nothing was mapped", table, row.Id,
                    decision.Reason == MappingSourceCopyGate.ReasonSecureTeamMissing ? "missing" : "ambiguous",
                    source.EntityLogicalName, source.RecordId);
                return false;
            default:
                _logger.LogWarning(decision.Fault, "[RECORD-REPAIR] {Table} {Id}: whether the mapping source {Source} {SourceId} is " +
                                                   "secure could not be told; nothing was mapped", table, row.Id,
                    source.EntityLogicalName, source.RecordId);
                return false;
        }
    }

    /// <summary>The I-1 stamp columns of a row filed under an intermediate (its copies of that record's root); else none.</summary>
    private static IReadOnlySet<string> StampCopyColumns(string table, Entity row)
    {
        if (!CoreAncestorResolver.StampSourceColumns.ContainsKey(table)
            || CoreAncestorResolver.ClassifyStampSource(table, row, CoreAncestorResolver.PartyRegardingColumnNames(table)).Kind
               != StampSourceKind.Source)
        {
            return new HashSet<string>();
        }

        return CoreAncestorResolver.CoreAncestorLookups.Select(l => l.LookupAttribute).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Whether writing <paramref name="value"/> to <paramref name="column"/> would file the row under a record.</summary>
    private static bool WouldFileTheRow(string table, string column, object value) =>
        IsFilingLookup(table, column)
        || CoreAncestorResolver.CoreAncestorLookups.Any(l => string.Equals(l.LookupAttribute, column, StringComparison.OrdinalIgnoreCase))
        || (value is EntityReference reference
            && RecordOwnershipResolver.IsOwnershipParent(reference.LogicalName)
            && !RecordOwnershipResolver.IsCitation(table, column));

    /// <summary>FR-02 "supplied", for the report: a value that is not blank text and not an unbound lookup.</summary>
    private static bool HoldsValue(Entity row, string column) =>
        row.Attributes.TryGetValue(column, out var value) && value switch
        {
            null => false,
            string text => !string.IsNullOrWhiteSpace(text),
            EntityReference reference => reference.Id != Guid.Empty,
            _ => true,
        };

    /// <summary>The table a <c>sprk_recordtype_ref</c> names, read app-only (the pair's type, FR-03).</summary>
    private async Task<string?> RecordTypeTableAppOnlyAsync(Guid typeId, CancellationToken ct)
    {
        var query = new QueryExpression(RecordTypeTable)
        {
            ColumnSet = new ColumnSet(OwnedChildWrite.RecordTypeLogicalNameColumn),
            TopCount = 1,
        };
        query.Criteria.AddCondition(RecordTypeTable + "id", ConditionOperator.Equal, typeId);
        var type = (await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities.FirstOrDefault();
        return type?.GetAttributeValue<string>(OwnedChildWrite.RecordTypeLogicalNameColumn);
    }

    // ── Step 10: I-1 stamp ──────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Step 10 (I-1) for an existing row: the stamp columns it is MISSING, from its source's current root
    /// (<see cref="CoreAncestorRestamper.MissingOf"/> of <see cref="CoreAncestorRestamper.PlanStampOfRowAsync"/>), as planned once before the owner (FR-41, task 042b:
    /// <paramref name="stamp"/>; no second derivation). A held stamp — stale or not — and the row's children are
    /// <see cref="CoreAncestorStampReconciliationJob"/>'s.
    /// </summary>
    private static void RepairStamp(
        string table, Entity row, (IReadOnlyDictionary<string, object>? Plan, bool Faulted) stamp, Dictionary<string, object> patch,
        List<RecordRepairField> report)
    {
        if (!CoreAncestorResolver.StampSourceColumns.ContainsKey(table))
            return;

        if (stamp.Faulted)
        {
            report.Add(RecordRepairField.Skipped(RecordRepairPart.CoreAncestorStamp, null, RecordRepairReason.StampUnavailable));
            return;
        }

        if (CoreAncestorRestamper.MissingOf(row, stamp.Plan) is not { } missing)
        {
            report.Add(RecordRepairField.Present(RecordRepairPart.CoreAncestorStamp, null, RecordRepairReason.StampNothingMissing));
            return;
        }

        foreach (var (column, value) in missing.OrderBy(m => m.Key, StringComparer.Ordinal))
        {
            patch[column] = value;
            report.Add(RecordRepairField.Repaired(RecordRepairPart.CoreAncestorStamp, column));
        }
    }

    // ── The write ───────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The ONE place ebilling-r1's invoice-family guard drops into (w2-coordination: tasks 016 and 040 call
    /// <c>InvoiceFamilyCoreRecordGuard.CheckGenericUpdateAsync</c>, app-only, D-96, on stored-row writes). A reason code
    /// refuses the write (the row is skipped, nothing written); <c>null</c> lets it go ahead.
    /// </summary>
    /// <remarks>
    /// TODO(#1911): the guard is not on master yet (ebilling-r1 PR #1911 is a draft). Until it lands, a repair of a
    /// <c>sprk_invoice</c> or <c>sprk_billingevent</c> row is NOT written (fail closed): replace the refusal below with
    /// <c>await InvoiceFamilyCoreRecordGuard.CheckGenericUpdateAsync(...)</c> over <paramref name="patch"/>, returning its
    /// refusal's reason code, or <c>null</c> when it admits the write. Pre-write rules are not widened to updates.
    /// </remarks>
    private Task<string?> InvoiceFamilyUpdateRefusalAsync(
        string table, Guid id, IReadOnlyDictionary<string, object> patch, CancellationToken ct)
    {
        _ = patch;
        _ = ct;
        if (!InvoiceFamilyTables.Contains(table))
            return Task.FromResult<string?>(null);

        _logger.LogWarning(
            "[RECORD-REPAIR] {Table} {Id} was not repaired: the invoice-family update guard (ebilling-r1 #1911) is not available " +
            "on this build, so a stored invoice-family row is not written", table, id);
        return Task.FromResult<string?>(RecordRepairReason.InvoiceFamilyGuardUnavailable);
    }

    /// <summary>
    /// An owner write stales the access caches (<see cref="IMembershipCacheInvalidator.InvalidateRecordOwnerChangeAsync"/>:
    /// "every owner-changing writer MUST call it"), once per write ATTEMPT. Resolved from a scope, so the service's
    /// registration is unchanged; never throws — the TTLs are the backstop.
    /// </summary>
    private async Task EvictOwnerChangeAsync(string table, Guid id)
    {
        var set = (SecureChildLineage.Children.TryGetValue(table, out var lineage) ? lineage.EntitySet : null)
                  ?? RegardingNameFields.EntitySetName(table);
        if (set is null)
        {
            _logger.LogError("[RECORD-REPAIR] {Table} {Id} was re-owned, but its entity set is not known, so its cached access " +
                             "was not evicted (the TTL backstop applies)", table, id);
            return;
        }

        try
        {
            using var scope = _scopes.CreateScope();
            if (scope.ServiceProvider.GetService<IMembershipCacheInvalidator>() is not { } invalidator)
            {
                _logger.LogWarning("[RECORD-REPAIR] {Table} {Id} was re-owned, but no cache invalidator is registered in this host " +
                                   "(the TTL backstop applies)", table, id);
                return;
            }

            await invalidator.InvalidateRecordOwnerChangeAsync(table, set, id, $"record-repair:{table}:{id:D}", CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[RECORD-REPAIR] evicting the caches after re-owning {Table} {Id} failed; the TTLs are the backstop",
                table, id);
        }
    }

    /// <summary>The report of a patch that was not written: each repaired field becomes skipped, with the row's reason.</summary>
    private static IReadOnlyList<RecordRepairField> NotWritten(IReadOnlyList<RecordRepairField> report, string reason) =>
        report.Select(f => f.State == RecordRepairFieldState.Repaired
                ? f with { State = RecordRepairFieldState.Skipped, ReasonCode = reason }
                : f)
            .ToArray();
}

/// <summary>What a repair did with the row (task 016).</summary>
internal enum RecordRepairStatus
{
    /// <summary>The fill-only patch was written in one update.</summary>
    Repaired,

    /// <summary>Nothing was missing: no write.</summary>
    NothingToRepair,

    /// <summary>The row was not repaired (unsupported table, no such row, the invoice-family guard): no write.</summary>
    Skipped,

    /// <summary>The row changed after it was read: nothing was written, not retried.</summary>
    RowChanged,

    /// <summary>The read or the write faulted (the write is not retried; see the logs, with the row id).</summary>
    Failed,
}

/// <summary>The pipeline step a reported field belongs to.</summary>
internal enum RecordRepairPart
{
    /// <summary>Step 3, field mapping.</summary>
    Mapping,

    /// <summary>Step 7, the owner.</summary>
    Owner,

    /// <summary>Step 10, the I-1 core-ancestor stamp.</summary>
    CoreAncestorStamp,
}

/// <summary>
/// Task 052f: one per-row child read of the Assign-cascade check — the child table and its referencing column read with
/// <c>top 1</c>, the relationship schema names it stands for (every activity relationship on <c>regardingobjectid</c> is one
/// <c>activitypointer</c> read), and what it looks for (<paramref name="Kind"/>).
/// </summary>
internal sealed record AssignCascadeChildRead(
    string Table, string Column, IReadOnlyList<string> Relationships,
    AssignCascadeChildReadKind Kind = AssignCascadeChildReadKind.AnyChild);

/// <summary>Task 052f: what a per-row child read looks for.</summary>
internal enum AssignCascadeChildReadKind
{
    /// <summary>Any child along a relationship the allow-list does not accept: one keeps the row.</summary>
    AnyChild,

    /// <summary>A note on the row owned by a principal other than the row's current owner, along an accepted note relationship
    /// (<see cref="RecordCreationService.AcceptedOnlyWithTheOwnersNotes"/>): one keeps the row.</summary>
    NoteOfAnotherOwner,
}

/// <summary>Task 052f (the race): a child that moved with an owner write after the check — its table, its id and the
/// relationships it was found along.</summary>
internal sealed record RecordRepairRacedChild(string Table, Guid Id, IReadOnlyList<string> Relationships);

/// <summary>Task 052g (design 052e §3.3.2): a confirmed owner write that moved a row from <paramref name="FromUnit"/> to
/// <paramref name="ToUnit"/>, with the family root its I-1 stamp names (<c>null</c> when none).</summary>
internal sealed record RecordRepairBusinessUnitMove(Guid FromUnit, Guid ToUnit, EntityReference? FamilyRoot);

/// <summary>A reported field's outcome.</summary>
internal enum RecordRepairFieldState
{
    /// <summary>Filled by the repair's write.</summary>
    Repaired,

    /// <summary>The row holds a value: kept (fill-only).</summary>
    Present,

    /// <summary>Not filled, for <see cref="RecordRepairField.ReasonCode"/>.</summary>
    Skipped,

    /// <summary>The owner could not be decided: <see cref="RecordRepairOutcome.OwnerRefusal"/> is the typed refusal.</summary>
    Refused,
}

/// <summary>One field (or, with no <see cref="Column"/>, one whole step) of a repair report.</summary>
internal sealed record RecordRepairField(
    RecordRepairPart Part, string? Column, RecordRepairFieldState State, string? ReasonCode = null)
{
    internal static RecordRepairField Repaired(RecordRepairPart part, string column) =>
        new(part, column, RecordRepairFieldState.Repaired);

    internal static RecordRepairField Present(RecordRepairPart part, string? column, string? reason = null) =>
        new(part, column, RecordRepairFieldState.Present, reason);

    internal static RecordRepairField Skipped(RecordRepairPart part, string? column, string reason) =>
        new(part, column, RecordRepairFieldState.Skipped, reason);

    internal static RecordRepairField Refused(RecordRepairPart part, string column, string reason) =>
        new(part, column, RecordRepairFieldState.Refused, reason);
}

/// <summary>A repair's report (ADR-019: codes and caller-safe words only; the detail is in the logs, with the row id).</summary>
internal sealed record RecordRepairOutcome
{
    public required string Table { get; init; }

    public required Guid Id { get; init; }

    public required RecordRepairStatus Status { get; init; }

    /// <summary>Why the row was skipped, changed or failed; <c>null</c> when it was repaired or had nothing to repair.</summary>
    public string? ReasonCode { get; init; }

    /// <summary>Every field each step considered, in step order.</summary>
    public IReadOnlyList<RecordRepairField> Fields { get; init; } = [];

    /// <summary>The typed refusal when the owner could not be decided (the owner is then unchanged).</summary>
    public RecordCreationRefusal? OwnerRefusal { get; init; }

    /// <summary>Field-mapping warnings, as the create reports them.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>Task 052f (the race): children found along an unaccepted relationship after the owner write that the check before
    /// it did not find (<see cref="RecordRepairReason.OwnerAssignCascadeRaced"/>); empty when none, or when no owner was written.</summary>
    public IReadOnlyList<RecordRepairRacedChild> RacedChildren { get; init; } = [];

    /// <summary>Task 052f (the race): <c>true</c> when a read made again after the owner write failed, so a raced child cannot be
    /// ruled out for that relationship.</summary>
    public bool RaceUnchecked { get; init; }

    /// <summary>Task 052g (design 052e §3.3.2): the business-unit move a confirmed owner write made (from the row's unit to the
    /// answer team's), with the family root; <c>null</c> when no owner was written or it stayed in its unit.</summary>
    public RecordRepairBusinessUnitMove? MovedBusinessUnit { get; init; }

    /// <summary>Whether the one update was written.</summary>
    public bool Wrote => Status == RecordRepairStatus.Repaired;

    /// <summary>
    /// Task 052b (NFR-04): whether the repair pass must ask this row again on a later run — something that may succeed then did
    /// not succeed now: the read or the write faulted, the row changed under the repair, the owner could not be decided right now
    /// (<see cref="RecordCreationRefusalKind.Unavailable"/>) or a contact's customer team cannot be resolved yet (an
    /// administrator's fix), or a step faulted (<see cref="TransientReasons"/>). A decided outcome (repaired, nothing to repair,
    /// a refusal that is an answer, a table or row the rules skip) is not asked again.
    /// </summary>
    public bool NeedsRetry =>
        Status is RecordRepairStatus.Failed or RecordRepairStatus.RowChanged
        || OwnerRefusal is { Kind: RecordCreationRefusalKind.Unavailable }
        || OwnerRefusal?.Code == Sprk.Bff.Api.Services.Dataverse.RecordOwnerRefusal.CustomerContactTeamUnresolved
        || Fields.Any(f => f.ReasonCode is { } reason && TransientReasons.Contains(reason));

    /// <summary>Task 052b: the per-step reasons that report a fault, not an answer (see <see cref="NeedsRetry"/>).</summary>
    internal static readonly IReadOnlySet<string> TransientReasons = new HashSet<string>(StringComparer.Ordinal)
    {
        RecordRepairReason.MappingUnavailable,
        RecordRepairReason.MappingSourceMetadataUnavailable,
        RecordRepairReason.MappingTargetMetadataUnavailable,
        RecordRepairReason.StampUnavailable,
        // Review F2-a: an owner-resolution fault (the filing's owner, and so the mapping, undecided), and a mapping source that
        // could not be read (Repair reads app-only, with no probe: a read fault, or a source that is gone — asked again up to the
        // pass's attempt limit).
        RecordRepairReason.MappingFilingUnavailable,
        RecordRepairReason.MappingSourceUnreadable,
        // Review F1-a / 052f: whether an owner write would move a child along an unaccepted relationship could not be told.
        RecordRepairReason.OwnerAssignCascadeUnknown,
        // Task 052g: whether the row or its answer is isolated could not be told (fail closed: never written, asked again).
        RecordRepairReason.OwnerIsolationUnknown,
    };

    internal static RecordRepairOutcome Row(string table, Guid id, RecordRepairStatus status, string reason) =>
        new() { Table = table, Id = id, Status = status, ReasonCode = reason };
}

/// <summary>The stable reason codes of a repair report.</summary>
internal static class RecordRepairReason
{
    internal const string TableUnsupported = "record_repair.table_unsupported";
    internal const string RowNotFound = "record_repair.row_not_found";
    internal const string ReadFailed = "record_repair.read_failed";
    internal const string VersionUnknown = "record_repair.version_unknown";
    internal const string RowChanged = "record_repair.row_changed";
    internal const string WriteFailed = "record_repair.write_failed";

    /// <summary>Task 052b (owner 2026-11-08): <c>task</c> and <c>account</c> are never repaired (read or written).</summary>
    internal const string TableExcluded = "record_repair.table_excluded";

    /// <summary>spaarke-ip-module-r1 task 030: the mapped column is an IP key field, fixed after create (it changes only through
    /// the typed key-field change); Repair never fills it.</summary>
    internal const string MappedValueFixedAfterCreate = "record_repair.mapped_value_fixed_after_create";

    /// <summary>spaarke-ip-module-r1 DEF-31: the family gave this column of an IP right a value and the column is empty now: a person emptied
    /// it, so Repair does not fill it again. An answer, not a fault: the row is not asked again.</summary>
    internal const string MappedValueEmptiedOnTheRight = "record_repair.mapped_value_emptied_on_the_right";

    /// <summary>Task 052b (forward-only): the row was created before the pass's go-live instant, or its <c>createdon</c> could not
    /// be read — the pass never writes it.</summary>
    internal const string RowCreatedBeforeGoLive = "record_repair.row_created_before_go_live";

    /// <summary>Task 052b (task 050's marker): the row was created by a product principal — the product already decided it.</summary>
    internal const string RowCreatedByProduct = "record_repair.row_created_by_product";

    /// <summary>Task 052b: the row's <c>createdby</c> could not be read, so it cannot be told native — the pass never writes it.</summary>
    internal const string RowCreatorUnknown = "record_repair.row_creator_unknown";

    /// <summary>ebilling-r1 #1911's guard is not on this build: an invoice-family row is not written (fail closed).</summary>
    internal const string InvoiceFamilyGuardUnavailable = "record_repair.invoice_family_guard_unavailable";

    internal const string MappingExcluded = "record_repair.mapping_excluded";

    /// <summary>FR-03: the row is filed under nothing, so no mapping source can be inferred (the silent no-op, counted).</summary>
    internal const string MappingSourceNone = "record_repair.mapping_source_none";

    internal const string MappingSourceUndetermined = "record_repair.mapping_source_undetermined";
    internal const string MappingUnavailable = "record_repair.mapping_unavailable";
    internal const string MappingNoRules = "record_repair.mapping_no_rules";
    internal const string MappingSourceUnreadable = "record_repair.mapping_source_unreadable";
    internal const string MappingNoValue = "record_repair.mapping_no_value";
    internal const string MappedValueWouldRefile = "record_repair.mapped_value_would_refile";

    /// <summary>Task 052a (owner decision 2026-10-21, UAC-r2 condition 1): the mapping source's column metadata could not be
    /// read, or does not say whether a mapped source column is field-secured — nothing is mapped (fail closed).</summary>
    internal const string MappingSourceMetadataUnavailable = "record_repair.mapping_source_metadata_unavailable";

    /// <summary>Task 052a: the row's own column metadata could not be read, so no mapped value can be checked against its
    /// column (update validity, length, Money) — nothing is mapped (fail closed).</summary>
    internal const string MappingTargetMetadataUnavailable = "record_repair.mapping_target_metadata_unavailable";

    /// <summary>Task 052a: the mapped column does not exist on the row's table, or an update may not set it.</summary>
    internal const string MappedColumnNotUpdatable = "record_repair.mapped_column_not_updatable";

    /// <summary>Task 052a: the mapped text is longer than its column takes.</summary>
    internal const string MappedValueTooLong = "record_repair.mapped_value_too_long";

    /// <summary>Task 052a: the mapped value is not of a kind its column takes (the create path's <c>Fits</c>).</summary>
    internal const string MappedValueTypeMismatch = "record_repair.mapped_value_type_mismatch";

    /// <summary>Task 052a review F1: the mapped number is outside its column's range (or the range is not stated).</summary>
    internal const string MappedValueOutOfRange = "record_repair.mapped_value_out_of_range";

    /// <summary>Task 052a review F1: the mapped lookup points at a table its column does not take (or no targets are stated).</summary>
    internal const string MappedLookupTableNotAccepted = "record_repair.mapped_lookup_table_not_accepted";

    /// <summary>Task 052a review F1: the mapped option is not one of its column's choices (or no choices are stated).</summary>
    internal const string MappedOptionNotAccepted = "record_repair.mapped_option_not_accepted";

    /// <summary>UAC-r2 condition (b) F1-1: a column that decides access (the secure flag, the access record, the access
    /// inheritance, the security unit, the container) — never filled by Repair's mapping, on any table.</summary>
    internal const string MappedValueConfersAccess = "record_repair.mapped_value_confers_access";

    /// <summary>UAC-r2 condition (b) F1-1: an Assigned / access-conferring registry column (a value there is a grant) —
    /// never filled by Repair's mapping.</summary>
    internal const string MappedValueAssignsAccess = "record_repair.mapped_value_assigns_access";

    /// <summary>UAC-r2 condition (b) F1-1: the ADR-024 regarding pair — filling it would change what the row is filed under
    /// (its stamp source), so Repair's mapping never fills it.</summary>
    internal const string MappedValueWouldRefilePair = "record_repair.mapped_value_would_refile_pair";

    /// <summary>Task 032b-1: a display copy (<see cref="MembershipOptionsDefaults.DisplayCopyColumns"/>, e.g. an invoice's
    /// attorney columns) — set only when the row is created, never re-filled by Repair's mapping.</summary>
    internal const string MappedValueIsDisplayCopy = "record_repair.mapped_value_display_copy";

    /// <summary>Task 080: a record lookup of an email document (<see cref="EmailDocumentMappingTargets"/>) — it follows the
    /// document's email and has one writer, so Repair's mapping never fills it. Also the code for a document's source type
    /// (<c>sprk_sourcetype</c>), refused on every document; the code is stable, it carries no user-visible text.</summary>
    internal const string MappedValueEmailDocumentLink = "record_repair.mapped_value_email_document_link";

    internal const string OwnerUnknown = "record_repair.owner_unknown";
    internal const string OwnerTeamOwned = "record_repair.owner_team_owned";
    internal const string OwnerKeptByException = "record_repair.owner_kept_by_exception";

    /// <summary>Review F1-a: a secure-flagged root (flag not an explicit false) is provisioned by task 144, never re-owned here.</summary>
    internal const string OwnerRootSecure = "record_repair.owner_root_secure";

    /// <summary>Review F1-f / UAC-r2: a Decision Record is append-only; Repair neither reads nor writes it.</summary>
    internal const string TableAppendOnly = "record_repair.table_append_only";

    /// <summary>Review F1-b: the row's filing resolves to the Secure team, which does not own the row yet — nothing is mapped.</summary>
    internal const string MappingSourceSecure = "record_repair.mapping_source_secure";

    /// <summary>Task 022c: the mapping source's Access Permission is Restricted, or cannot be read, and the row is not Restricted
    /// (<c>RecordCreationService.StoredRowIsRestricted</c>) — nothing is mapped.</summary>
    internal const string MappingSourceRestricted = "record_repair.mapping_source_restricted";

    /// <summary>Review F1-b: the owner of what the row is filed under could not be decided — nothing is mapped (fail closed).</summary>
    internal const string MappingFilingUndecided = "record_repair.mapping_filing_undecided";

    /// <summary>Task 052b (review F2-a): deciding the owner of what the row is filed under faulted — nothing is mapped, and the
    /// row is asked again (a fault, not an answer: <see cref="RecordRepairOutcome.TransientReasons"/>).</summary>
    internal const string MappingFilingUnavailable = "record_repair.mapping_filing_unavailable";

    /// <summary>Task 052g (design 052e §3.3.1): Repair leaves isolated rows to the secure pass — the answer is the Secure Record
    /// owner team, a team in the Secure Record unit or a restricted-content owner team, the row sits in the Secure Record unit, or
    /// the row is owned by the Secure Record owner team. The owner is kept. An answer, not a fault: the row is not asked again.</summary>
    internal const string OwnerLeftToSecurePass = "record_repair.owner_left_to_secure_pass";

    /// <summary>Task 052g (design 052e §3.3.1, fail closed): whether the row or its answer is isolated could not be told — the
    /// shared isolation read faulted or is not available, the Secure Record unit is unread or ambiguous, the row's unit is unread,
    /// or the answer team is unread or names no unit. The owner is kept and the row is asked again (a fault,
    /// <see cref="RecordRepairOutcome.TransientReasons"/>).</summary>
    internal const string OwnerIsolationUnknown = "record_repair.owner_isolation_unknown";

    /// <summary>Task 052b (review F1-a) / 052f: the row has a child along a one-to-many relationship that cascades on Assign to
    /// a child table the allow-list does not accept (<see cref="RecordCreationService.AcceptedAssignCascades"/>), so an owner
    /// write would re-own that child too — or, along an accepted note relationship, a note owned by a principal other than the
    /// row's current owner (an Assign carries every note on the row) — the owner is not written. An answer, not a fault: the row is not asked again, and the
    /// pass does not revisit it when the child is removed later (its watermark has passed the row; known limit K2); the
    /// on-demand repair (task 052c) is the path for such rows.</summary>
    internal const string OwnerAssignCascades = "record_repair.owner_assign_cascades";

    /// <summary>Task 052b (review F1-a) / 052f: whether an owner write would move a child along an unaccepted relationship, or a
    /// note owned by another principal, cannot be told — the table's relationship metadata, or a child read, failed or was
    /// refused, or a relationship does not state its referencing column, or the row's owner cannot be read for the note check, or
    /// the pass has not confirmed the organization-level Read the per-row child reads need. The owner is not written, and the
    /// row is asked again (a fault, never "no children").</summary>
    internal const string OwnerAssignCascadeUnknown = "record_repair.owner_assign_cascade_unknown";

    /// <summary>Task 052f (the race): after a confirmed owner write, a child was found along an unaccepted relationship that the
    /// check before the write did not find — it was added in between and moved with the Assign (for a note relationship: a note
    /// created since the check began by a principal other than the previous owner). Logged with the child's table and
    /// id and counted; not moved back (known limit K1).</summary>
    internal const string OwnerAssignCascadeRaced = "record_repair.owner_assign_cascade_raced";

    internal const string StampUnavailable = "record_repair.stamp_unavailable";
    internal const string StampNothingMissing = "record_repair.stamp_nothing_missing";
}
