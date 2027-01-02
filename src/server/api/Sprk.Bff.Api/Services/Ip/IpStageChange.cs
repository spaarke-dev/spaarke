using System.Data;
using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip.Registration;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Signals;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 023 (FR-06, FR-14; DEF-8, decided 2026-12-08 on the owner's E1 pattern: lock on generic update, change
/// through a typed operation): the ONE operation that moves an IP right's stage after create. Every generic update path refuses
/// <c>sprk_stageid</c> and <c>sprk_closedreasonid</c> (fixed after create) and the lifecycle and ST.27 columns (writer-only), so a
/// right's status changes only here, and every check runs on the right as it will be. A right closed as lapsed goes back to an active stage through
/// the reinstatement only (task 064, <c>IpStageChange.Reinstatement.cs</c>).
/// </summary>
/// <remarks>
/// <para><b>Shape</b> (<c>PATCH /api/ip/rights/{id}/stage</c>): a JSON object of logical names. <c>sprk_stageid</c> is required (a
/// bare GUID, ADR-044); <c>sprk_closedreasonid</c> is the closing stage's reason (a bare GUID, or <c>null</c>); the filing-plan
/// approval columns <c>sprk_approvedbyuserid</c>, <c>sprk_approvedbycontactid</c> (at most one) and <c>sprk_approvedtofileon</c>
/// (<c>yyyy-MM-dd</c>) are optional. The lifecycle is refused with <see cref="IpErrorCodes.LifecycleWrittenDirectly"/>; any other
/// column with <see cref="IpErrorCodes.KeyChangeInvalid"/>.</para>
/// <para><b>As it will be.</b> The stored right is read as the caller (<see cref="IpKeyFieldChange.ReadStoredAsync"/>: key fields,
/// parent, facts, links), the stage and closed reason are put on it, and the classification
/// (<see cref="IpClassificationRules.CheckAsync"/>: a move out of Planned is refused when a required link or fact is missing, task 022
/// DEF-8) and the status (<see cref="IpStatusRules.ResolveAsync"/>) decide on that row. The family and identity checks are not run: a
/// stage change touches neither. The lifecycle and ST.27 columns are derived from the stage row (the state of a Closed right from the
/// closed-reason row), the closed reason is cleared when the new stage does not close, and a move to
/// <see cref="IpStatusRules.ApprovedToFileStageCode"/> stamps the approver and date the caller gave none of
/// (<see cref="IpStatusRules.StampApproval"/>).</para>
/// <para><b>Checked as the caller, written as the application (DEF-40 (c), uac-r2 rulings 2026-12-22).</b> Once the right is read, and before any
/// rule, who the caller is and their Write and Append on it are asked AS THE CALLER (<see cref="CallerOnRight"/>), and the stored status is compared
/// with the application's read of it (<see cref="IpKeyFieldChange.StoredStatusRefusalAsync"/>). After the rules, AppendTo is asked
/// as the caller on every row the write binds (<see cref="CheckedWrite"/>: stage, closed reason, approving user or contact, taken from the write's
/// own lookups). Then ONE application write of <see cref="StageChangeColumns"/> at most, conditional on the version read first
/// (<see cref="WriteStageAsync"/>). Any question about the caller (who they are, their Write and Append on the right, an AppendTo) that gets no answer
/// is 503 <c>record_creation.dataverse</c>; a "no" is one 403 <c>record_creation.denied</c>, told apart in the log only; an approver who is unknown or
/// out of the caller's reach is one 404 that says so. Both writers take a <see cref="CheckedWrite"/>, which only its check can
/// make, so a write without the check does not compile (guard: <c>IpStageChangeAppWriteGuardTests</c>). Known limit: a right can change between the
/// check and the write, within one request; a change of the record itself is refused by its version.</para>
/// <para><b>Leaving Planned needs a base date (task 062, owner decision 2026-12-17).</b> A routine move out of Planned is refused with
/// <see cref="IpErrorCodes.BaseDateRequired"/> (400, nothing written) unless the stored right has the base date its filing type's creating
/// Action code names (<c>sprk_filingdate</c> or <c>sprk_nationalphaseentrydate</c>, the raiser's own mapping). A close needs no date, and neither
/// does a right whose filing type's <c>sprk_creatingactioncode</c> is <c>NONE</c> (EP-PAT-UP); a right with no filing type is 400
/// <see cref="IpErrorCodes.FilingTypeRequired"/>, a null or empty code 500 <see cref="IpErrorCodes.CheckFailed"/>: see <see cref="BaseDateRefusalAsync"/>. It runs after the classification and status checks, before
/// the non-routine close and any write.</para>
/// <para><b>A non-routine close is a Decision (task 023 criterion 4, owner option a, 2026-12-09; uac-r2 conditions).</b> A close for a
/// non-routine reason (abandon, withdraw, surrender, stop prosecution) is written with its Decision Record entry in ONE transaction on the
/// writer identity, after every check above, the caller's access included (<see cref="CloseNonRoutineAsync"/>).</para>
/// <para><b>Every other change into, out of or within Closed is recorded too.</b> A close for a routine reason (Expired, Not filed, a route-completed reason, and so
/// on), another closing stage or closed reason of a closed right, and a reopening are written with their Decision Record in ONE transaction on the writer
/// identity, after the same checks (<see cref="WriteClosedStateAsync"/>). <see cref="WriteStageAsync"/> refuses them.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: <see cref="IpKeyFieldChange"/> (the typed key-field change) and the
/// generic update paths. Extension: the key-field change takes key fields and writes only what it changes; a stage change also
/// derives and writes the status, stamps the approval and decides a close, so it is a second typed operation over the same reads and
/// refusal helpers (made internal, not copied). Cost of doing nothing: with the stage locked on generic updates no route could move a
/// right out of Planned, and with it unlocked a right could leave Planned without its required links and facts (DEF-8).</para>
/// <para>ADR-010: a static class with its dependencies passed in; no DI registration. ADR-015: identifiers and codes are logged,
/// never a number or a title.</para>
/// </remarks>
internal static partial class IpStageChange
{
    internal const string UserApproverColumn = "sprk_approvedbyuserid";
    internal const string ContactApproverColumn = "sprk_approvedbycontactid";
    internal const string ApprovedOnColumn = "sprk_approvedtofileon";

    /// <summary>Both approvers named together (the create says the same, <see cref="IpCreateApprovalRule"/>).</summary>
    internal const string TwoApproversDetail = "At most one of the approving user and contact may be named.";

    /// <summary>The parsed change: the stage, the closed reason, and which approval columns the caller named (a named null clears).</summary>
    internal sealed record Change(
        Guid StageId, Guid? ClosedReasonId, bool NamedUser, Guid? UserId, bool NamedContact, Guid? ContactId, bool NamedOn, DateOnly? On);

    /// <summary>The change's shape (no I/O): the parsed change, or the refusal. Pure.</summary>
    internal static (Change? Change, IpKeyFieldChange.ShapeRefusal? Refusal) ParseChange(JsonElement body)
    {
        if (body.ValueKind != JsonValueKind.Object || !body.EnumerateObject().Any())
            return (null, new IpKeyFieldChange.ShapeRefusal(IpErrorCodes.KeyChangeInvalid, "The change names no stage."));

        Guid? stage = null, reason = null, user = null, contact = null;
        DateOnly? on = null;
        bool namedUser = false, namedContact = false, namedOn = false;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var property in body.EnumerateObject())
        {
            var column = property.Name.Trim().ToLowerInvariant();
            if (column == IpStatusRules.LifecycleColumn)
            {
                return (null, new IpKeyFieldChange.ShapeRefusal(IpErrorCodes.LifecycleWrittenDirectly,
                    "The lifecycle follows the stage and is never written directly."));
            }

            if (!seen.Add(column))
                return (null, Invalid($"'{property.Name}' is named twice."));

            var value = property.Value;
            switch (column)
            {
                case IpClassificationRules.StageColumn:
                    if (!TryLookup(value, out stage) || stage is null)
                        return (null, Invalid($"'{property.Name}' must be the id of a stage."));
                    break;
                case IpStatusRules.ClosedReasonColumn:
                    if (!TryLookup(value, out reason))
                        return (null, Invalid($"'{property.Name}' must be the id of a closed reason, or null."));
                    break;
                case UserApproverColumn:
                    if (!TryLookup(value, out user))
                        return (null, Invalid($"'{property.Name}' must be the id of a user, or null."));
                    namedUser = true;
                    break;
                case ContactApproverColumn:
                    if (!TryLookup(value, out contact))
                        return (null, Invalid($"'{property.Name}' must be the id of a contact, or null."));
                    namedContact = true;
                    break;
                case ApprovedOnColumn:
                    if (value.ValueKind == JsonValueKind.Null)
                    {
                        on = null;
                    }
                    else if (value.ValueKind == JsonValueKind.String
                             && DateOnly.TryParseExact(value.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                    {
                        on = date;
                    }
                    else
                    {
                        return (null, Invalid($"'{property.Name}' must be a date as yyyy-MM-dd, or null."));
                    }

                    namedOn = true;
                    break;
                default:
                    return (null, Invalid($"'{property.Name}' is not a column this operation changes."));
            }
        }

        if (stage is null)
            return (null, Invalid("The change names no stage."));
        if (user is not null && contact is not null)
            return (null, Invalid(TwoApproversDetail));

        return (new Change(stage.Value, reason, namedUser, user, namedContact, contact, namedOn, on), null);
    }

    private static IpKeyFieldChange.ShapeRefusal Invalid(string detail) => new(IpErrorCodes.KeyChangeInvalid, detail);

    /// <summary>A lookup value: a non-empty GUID string (<paramref name="id"/> set) or <c>null</c> (<paramref name="id"/> <c>null</c>).</summary>
    private static bool TryLookup(JsonElement value, out Guid? id)
    {
        id = null;
        if (value.ValueKind == JsonValueKind.Null)
            return true;
        if (value.ValueKind == JsonValueKind.String && Guid.TryParse(value.GetString(), out var parsed) && parsed != Guid.Empty)
        {
            id = parsed;
            return true;
        }

        return false;
    }

    /// <summary>
    /// Moves right <paramref name="id"/> to the stage the body names: shape, the caller's read, the caller's Write and Append, the checks on the
    /// right as it will be, the caller's AppendTo on every row the write binds, then one version-conditional application write. The HTTP result
    /// (204, or ProblemDetails with an <c>ip_</c> code). <paramref name="access"/> or <paramref name="closeRecords"/> not wired fails closed.
    /// <paramref name="resolveGateway"/> takes the signal of a reopen (<see cref="Engine.IpReopenRaise"/>); not wired is logged as an Error. It also says whether a
    /// lapsed right can be reinstated, for the words of that refusal.
    /// </summary>
    internal static async Task<IResult> ApplyAsync(
        Guid id, JsonElement body, IDataverseUserClient user, IGenericEntityService entities, IpBaseDateChange.WriteAccess? access, ILogger logger,
        string traceId, CancellationToken ct, TimeProvider? clock = null, DecisionRecordWriter? closeRecords = null, ConfirmedRaise? confirmed = null,
        Func<Engine.IIpRulesEngineGateway?>? resolveGateway = null)
    {
        var (change, shapeRefusal) = ParseChange(body);
        if (shapeRefusal is not null)
        {
            return IpKeyFieldChange.Problem(StatusCodes.Status400BadRequest, shapeRefusal.Code,
                $"Nothing was changed: {shapeRefusal.Detail}", traceId);
        }

        // ── The stored right, as the caller ──────────────────────────────────────────────────────────────────────────
        // Task 062: the right's two base dates ride along on the row's JSON (never in the values the checks see). So do the other columns this
        // operation writes, for the one question whether the write changes any of them (IpKeyChangePerson.Changes).
        var (stored, readFailure) = await IpKeyFieldChange.ReadStoredAsync(
            IpFamilyInvariant.RightTable, id, user, logger, "[IP-STAGE-CHANGE]", traceId, ct, [.. IpBaseDateRule.BaseDateColumns, .. ComparedColumns]).ConfigureAwait(false);
        if (readFailure is not null)
            return readFailure;

        // ── Who the caller is, and their Write and Append on the right, as the caller, before any rule: no rule's refusal reaches a caller
        // who could not make the change ───────────────────────────────────────────────────────────────────────────────
        // The same check then compares the stored status the rules decide on with the application's read of it, which also gives the base dates.
        var (onRight, notHeld) = await CallerOnRight.CheckRightAsync(id, stored!, access, user, entities, logger, traceId, ct).ConfigureAwait(false);
        if (notHeld is not null)
            return notHeld;
        stored = onRight!.Stored;

        // ── The right as it will be, and its status ─────────────────────────────────────────────────────────────────────────
        var (status, moveRefusal) = await ResolveMoveAsync(
            id, stored!, change!.StageId, change.ClosedReasonId, user, entities, "[IP-STAGE-CHANGE]", logger, traceId, ct).ConfigureAwait(false);
        if (moveRefusal is not null)
            return moveRefusal;
        var (stage, derived) = (status!.Stage!, status.Derived!);
        var now = (clock ?? TimeProvider.System).GetUtcNow();

        // ── Task 064: a right closed as lapsed goes back to an active stage through the reinstatement only, which records the decision ──────
        var (closedAs, correctsLapsed, reinstatementRequired) = await ReinstatementRequiredAsync(
            onRight, access, derived, status.ClosedReason, user, entities, resolveGateway, logger, traceId, now, ct).ConfigureAwait(false);
        if (reinstatementRequired is not null)
            return reinstatementRequired;

        // ── Task 062 (owner decision 2026-12-17): leaving Planned (or Closed, or no stage) for an active stage needs a base date, before any
        // write or branch below. A close needs none (LeavesPlanned excludes it), and neither does a right whose filing type raises no Action (EP-PAT-UP).
        if (LeavesPlanned(stored!.Values, derived)
            && await BaseDateRefusalAsync(id, stored, user, logger, traceId, ct).ConfigureAwait(false) is { } baseDateRefusal)
        {
            return baseDateRefusal;
        }

        // ── A non-routine close is a Decision (FR-14): written with its Decision Record (CloseNonRoutineAsync), never by the routine write ──
        var nonRoutine = IpStatusRules.NonRoutineCloseRefusal(status) is not null ? status.ClosedReason : null;
        // ── So is every other change into, out of or within Closed (WriteClosedStateAsync) ──
        var ofClosed = derived.IsClosed || IsClosed(stored);
        if (ofClosed && !derived.IsClosed && string.Equals(stage.Code, IpStatusRules.ApprovedToFileStageCode, StringComparison.OrdinalIgnoreCase))
        {
            // That stage stamps the filing approval, which is not among the columns of a recorded change.
            return IpKeyFieldChange.Problem(StatusCodes.Status400BadRequest, IpErrorCodes.KeyChangeInvalid,
                "Reopen the right to another stage first, then approve it.", traceId);
        }

        if (ofClosed && (change.NamedUser || change.NamedContact || change.NamedOn))
        {
            // It changes the status only; the filing approval is a separate change (nothing from the body reaches the writer).
            return IpKeyFieldChange.Problem(StatusCodes.Status400BadRequest, IpErrorCodes.KeyChangeInvalid,
                $"Nothing was changed: {(derived.IsClosed ? "a close for this reason" : "a reopening")} does not change the filing approval; send the approval in a separate change.",
                traceId);
        }

        // ── The approval stamp (design §5.5.6): a move to Approved to file stamps what the caller did not give ──────────────
        var given = new IpStatusRules.Approval(change.UserId, change.ContactId, change.On);
        // A re-send of the stage the right is already at is not a move: it stamps nothing (a retry must not replace the approver), so what the
        // caller names is written as given and a null clears its column.
        var alreadyThere = stored.Values.TryGetValue(IpClassificationRules.StageColumn, out var storedStage) && Equals(storedStage, stage.Id);
        var stamps = !alreadyThere && string.Equals(stage.Code, IpStatusRules.ApprovedToFileStageCode, StringComparison.OrdinalIgnoreCase);
        var actingUser = onRight.ActingUser;
        var approval = stamps
            ? IpStatusRules.StampApproval(stage.Code, given, actingUser, DateOnly.FromDateTime(now.UtcDateTime))
            : given;

        // ── What will be written: the derived status, and the approval when it is stamped or named ─────────────────────────────
        var fields = StatusFields(stage, status.ClosedReason, derived);
        if (stamps || change.NamedUser || change.NamedContact)
        {
            // At most one approver: setting one clears the other.
            fields[UserApproverColumn] = approval.UserId is { } approver ? new EntityReference("systemuser", approver) : DBNull.Value;
            fields[ContactApproverColumn] = approval.ContactId is { } contact ? new EntityReference("contact", contact) : DBNull.Value;
        }

        if (stamps || change.NamedOn)
            fields[ApprovedOnColumn] = approval.On is { } on ? on.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified) : DBNull.Value;

        // ── AppendTo on every row it binds, as the caller, then the one write ────────────────────────────────────────────────
        var (write, refused) = await CheckedWrite.CheckLookupsAsync(onRight, fields, user, logger, traceId, ct).ConfigureAwait(false);
        if (refused is not null)
            return refused;

        if (nonRoutine is not null)
        {
            var closed = await CloseNonRoutineAsync(write!, stage, nonRoutine, user, closeRecords, logger, traceId, now, ct).ConfigureAwait(false);
            if (correctsLapsed && closed is NoContent)
                LogLapsedCorrected(id, nonRoutine, actingUser, logger, traceId);
            return closed;
        }

        // The checks are done: a caller who disconnects stops neither the write nor what follows it (the log of who did it, the raise).
        var reopens = Reopens(stored, derived);
        var (ended, outcomeUnknown) = ofClosed
            ? await WriteClosedStateAsync(write!, stage, closedAs, status.ClosedReason, user, closeRecords, logger, traceId, now, ct).ConfigureAwait(false)
            : await WriteStageAsync(write!, entities, clock ?? TimeProvider.System, logger, traceId, CancellationToken.None).ConfigureAwait(false);
        if (ended is not null)
        {
            // Rules-engine task 405d: a reopen that may have been saved is signalled all the same; the answer stays what it is.
            if (outcomeUnknown && reopens && await ReopenMayBeSavedAsync(id, stored.Version, stage.Id, derived, entities, logger, traceId).ConfigureAwait(false))
                await Engine.IpReopenRaise.AfterReopenAsync(resolveGateway, id, stored.Version, onRight.ActingUser, logger).ConfigureAwait(false);
            return ended;
        }

        // DEF-40 (c): the row's Modified By is the application, so this line is the record of who moved it (their systemuserid).
        logger.LogInformation("[IP-STAGE-CHANGE] {Id}: moved to stage {Stage}, lifecycle {Lifecycle} by {ActingUserId} (traceId={TraceId})",
            id, stage.Code, derived.Lifecycle, onRight.ActingUser, traceId);
        if (correctsLapsed)
            LogLapsedCorrected(id, status.ClosedReason!, actingUser, logger, traceId);

        // Task 062 (contract §2.1): a committed move from a not-active lifecycle (Planned, Closed or none) into an active one raises the
        // right's creating Action (CONFIRMED); a reopen meets the Action already held and is AlreadyRaised.
        // After the commit; the hook never throws and never changes this 204.
        if (LeavesPlanned(stored.Values, derived))
        {
            await Engine.IpCreatingActionRaiser.AfterStageMoveHookAsync(
                confirmed?.ResolveRaiser, id, onRight.ActingUser, user, confirmed?.CallerBearerToken, logger).ConfigureAwait(false);
        }

        // Rules-engine task 405d: the engine is told of a reopen itself, whatever the creating Action's raise did. After the commit; never throws.
        if (reopens)
            await Engine.IpReopenRaise.AfterReopenAsync(resolveGateway, id, stored.Version, onRight.ActingUser, logger).ConfigureAwait(false);

        return Results.NoContent();
    }

    /// <summary>The code of an unknown write outcome of a reopen that a second read could not settle: the reopen is signalled.</summary>
    internal const string ReopenOutcomeUnknownCode = "ip_reopen.outcome_unknown";

    /// <summary>Whether a routine move is a reopen: from Closed, by the stored lifecycle (<see cref="StoredIsNotActive"/>'s own), to an active stage. A right
    /// in Planned or with no stage is not reopened.</summary>
    private static bool Reopens(IpKeyFieldChange.StoredRow stored, IpStatusRules.Derived moved) => IsClosed(stored) && IpBaseDateRule.IsActive(moved);

    /// <summary>
    /// Rules-engine task 405d: after a reopen's write whose outcome is not known, the right read again as the application. <c>false</c> only when it is
    /// still at <paramref name="movedFromVersion"/>: the write was not saved (its Error is logged). A right that shows this move is <c>true</c>. Anything
    /// else, and a read that fails, is <c>true</c> with an Error, because a signal too many is checked by the engine and one too few is not found.
    /// </summary>
    private static async Task<bool> ReopenMayBeSavedAsync(
        Guid id, long movedFromVersion, Guid stageId, IpStatusRules.Derived moved, IGenericEntityService entities, ILogger logger, string traceId)
    {
        var fault = "none";
        try
        {
            if (await IpKeyFieldChange.StoredStatusAsApplicationAsync(id, entities, CancellationToken.None).ConfigureAwait(false) is { } now)
            {
                if (now.Version == movedFromVersion)
                    return false;
                if (now.Stage == stageId && now.Lifecycle == moved.Lifecycle)
                    return true;
            }
        }
        catch (Exception ex)
        {
            fault = ex.GetType().Name;
        }

        logger.LogError("[IP-STAGE-CHANGE] {Id}: whether the reopen was saved is not known; it is signalled | Code: {Code} | ExceptionType: {ExceptionType} (traceId={TraceId})",
            id, ReopenOutcomeUnknownCode, fault, traceId);
        return true;
    }

    /// <summary>
    /// The right as it will be on stage <paramref name="stageId"/>, and what the classification and status rules say of it. A refusal is worded here
    /// (nothing has been written); the resolution comes with it when the status rule made it. With no refusal, the stage and the derived status are set.
    /// </summary>
    private static async Task<(IpStatusRules.Resolution? Status, IResult? Refusal)> ResolveMoveAsync(
        Guid id, IpKeyFieldChange.StoredRow stored, Guid stageId, Guid? closedReasonId, IDataverseUserClient user, IGenericEntityService entities,
        string logTag, ILogger logger, string traceId, CancellationToken ct)
    {
        // ── The right as it will be: the new stage and closed reason; the lifecycle is re-derived, never carried ──────────
        var values = new Dictionary<string, object?>(stored.Values, StringComparer.OrdinalIgnoreCase);
        values.Remove(IpStatusRules.LifecycleColumn);
        values[IpClassificationRules.StageColumn] = stageId;
        values[IpStatusRules.ClosedReasonColumn] = closedReasonId;
        var row = new IpRuleRow(IpFamilyInvariant.RightTable, values)
        {
            FilingTypeSiblings = IpCallerFilingTypeReads.CallerSiblings(user),
            LinkTypeCodes = stored.LinkTypeCodes,
            StoredParentType = IpInternationalFilingDateRule.StoredTypeReads(entities),
        };
        var read = OwnedChildWrite.CallerDisplayRecords(entities, OwnedChildWrite.CallerRecordDisplay(user));

        IpStatusRules.Resolution status;
        try
        {
            // The classification first (a move out of Planned needs its required links and facts), then the status.
            var classification = await IpClassificationRules.CheckAsync(row, read, ct).ConfigureAwait(false);
            if (classification.Refusal is { } classificationRefusal)
            {
                logger.LogWarning("{Tag} {Id} refused: {Code} (traceId={TraceId})", logTag, id, classificationRefusal.Code ?? "not_found", traceId);
                return (null, IpKeyFieldChange.RefusalResult(classificationRefusal, traceId));
            }

            status = await IpStatusRules.ResolveAsync(row, read, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogError(ex, "{Tag} a check of {Id} faulted; nothing was changed (traceId={TraceId})", logTag, id, traceId);
            return (null, IpKeyFieldChange.Problem(StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed,
                "A check could not be completed, so nothing was changed.", traceId));
        }

        if (status.Refusal is { } statusRefusal)
        {
            logger.LogWarning("{Tag} {Id} refused: {Code} (traceId={TraceId})", logTag, id, statusRefusal.Code ?? "not_found", traceId);
            return (status, IpKeyFieldChange.RefusalResult(statusRefusal, traceId));
        }

        if (status.Derived is null || status.Stage is null)
        {
            // The row names a stage, so a derivation always exists: anything else is a check that did not decide.
            return (null, IpKeyFieldChange.Problem(StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed,
                "A check could not be completed, so nothing was changed.", traceId));
        }

        return (status, null);
    }

    // =====================================================================================
    // The caller's access, then the application's write (DEF-40 (c); uac-r2 rulings 2026-12-22)
    // =====================================================================================

    // Why the caller's access was not confirmed, for the log only (codes and ids, ADR-015).
    internal const string RightDeniedCode = "right_denied";
    internal const string RightUnknownCode = "right_unknown";
    internal const string RightFaultedCode = "right_faulted";
    internal const string AppendToRefusedCode = "append_to_refused";
    internal const string AppendToFaultedCode = "append_to_faulted";

    /// <summary>The one answer to a "no": a 403 or 404 to who the caller is, Write or Append on the right not held, or an AppendTo refused. A 403
    /// that never says which. The log does (<paramref name="why"/>, with the column and row a refused lookup named).</summary>
    private static IResult NotConfirmed(
        Guid id, string why, ILogger logger, string traceId, string? column = null, Guid? target = null, string? fault = null)
    {
        logger.LogWarning("[IP-STAGE-CHANGE] {Id} refused: {Code} | Access: {Access} | Column: {Column} | Target: {Target} | Fault: {Fault} (traceId={TraceId})",
            id, RecordCreationRefusal.DeniedCode, why, column, target, fault, traceId);
        return IpKeyFieldChange.Problem(StatusCodes.Status403Forbidden, RecordCreationRefusal.DeniedCode,
            "Your permission to make this change could not be confirmed, so nothing was changed.", traceId);
    }

    /// <summary>The answer when who the caller is, their rights on the right, or an AppendTo got no answer: a fault (503, the key-field change's), never
    /// a "no". The log says which (<paramref name="why"/>).</summary>
    private static IResult NotAnswered(Guid id, string why, ILogger logger, string traceId, string? column = null, string? fault = null)
    {
        logger.LogWarning("[IP-STAGE-CHANGE] {Id}: a question about the caller was not answered; nothing was changed | Access: {Access} | Column: {Column} | Fault: {Fault} (traceId={TraceId})",
            id, why, column, fault, traceId);
        return IpKeyFieldChange.CallerFailure(
            DataverseUserResponse.Fail(0, RecordCreationRefusal.UpstreamCode, "The caller's rights were not answered."), traceId);
    }

    /// <summary>
    /// The proof that the caller is known and holds Write and Append on the right, as Dataverse answered AS THE CALLER
    /// (<see cref="CallerRecordAccessProbe"/>: role depth, teams and shares included). Only <see cref="CheckRightAsync"/> can make one. It carries the
    /// right as read BEFORE the check, so the write is conditional on that version and no later one; and it is made only when that read's stage,
    /// lifecycle and closed reason are the ones the application reads (<see cref="IpKeyFieldChange.StoredStatusRefusalAsync"/>, asked once the
    /// caller's rights are held), so no rule and no write can run without that comparison.
    /// </summary>
    private sealed class CallerOnRight
    {
        private CallerOnRight(Guid rightId, Guid actingUser, IpKeyFieldChange.StoredRow stored) =>
            (RightId, ActingUser, Stored) = (rightId, actingUser, stored);

        internal Guid RightId { get; }

        /// <summary>The caller's <c>systemuserid</c> (<c>WhoAmI</c> under their own token).</summary>
        internal Guid ActingUser { get; }

        internal IpKeyFieldChange.StoredRow Stored { get; }

        internal static async Task<(CallerOnRight? Held, IResult? Refusal)> CheckRightAsync(
            Guid id, IpKeyFieldChange.StoredRow stored, IpBaseDateChange.WriteAccess? access, IDataverseUserClient user, IGenericEntityService entities,
            ILogger logger, string traceId, CancellationToken ct)
        {
            var asked = new IpCallerQuestions(user);
            (Guid SystemUserId, DataverseUserResponse? Failure) me;
            try
            {
                me = await CallerWriteAuthorization.WhoAmIAsync(asked, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                return (null, NotAnswered(id, RightFaultedCode, logger, traceId, fault: ex.GetType().Name));
            }

            if (asked.OneWasNotAnswered)
                return (null, NotAnswered(id, RightUnknownCode, logger, traceId));
            if (me.Failure is not null)
                return (null, NotConfirmed(id, RightUnknownCode, logger, traceId));
            if (access is null)
                return (null, NotAnswered(id, RightUnknownCode, logger, traceId));

            try
            {
                // The gate's question: None for a right that is denied or not there, null when Dataverse gave no answer.
                var answer = await access.Probe.GetCallerRightsForAuthorizationGateOrUnknownAsync(access.CallerBearerToken, "sprk_iprights", id, ct)
                    .ConfigureAwait(false);
                if (answer is not { } rights)
                    return (null, NotAnswered(id, RightUnknownCode, logger, traceId));

                if (!rights.HasFlag(AccessRights.Write) || !rights.HasFlag(AccessRights.Append))
                    return (null, NotConfirmed(id, RightDeniedCode, logger, traceId));
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                return (null, NotAnswered(id, RightFaultedCode, logger, traceId, fault: ex.GetType().Name));
            }

            var (confirmed, unconfirmed) = await IpKeyFieldChange.StoredStatusRefusalAsync(id, stored, entities, logger, "[IP-STAGE-CHANGE]", traceId, ct).ConfigureAwait(false);
            return unconfirmed is null ? (new CallerOnRight(id, me.SystemUserId, confirmed!), null) : (null, unconfirmed);
        }
    }

    /// <summary>
    /// A write the caller may make: the columns to set on a right they hold (<see cref="CallerOnRight"/>), with AppendTo confirmed AS THE CALLER on
    /// every row those columns bind. Only <see cref="CheckLookupsAsync"/> can make one, and it copies the columns it checked, so what is written is
    /// what was checked, with the checked caller's own name added when a watched value changes (<see cref="IpKeyChangePerson"/>). Both writers take it: <see cref="WriteStageAsync"/> and <see cref="CloseNonRoutineAsync"/>.
    /// </summary>
    private sealed class CheckedWrite
    {
        /// <summary>The entity set of each table a stage change binds. A lookup to any other table faults the check, so nothing is written.</summary>
        private static readonly IReadOnlyDictionary<string, string> EntitySetByTable = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [IpFilingTypeReader.StageTable] = "sprk_ipstage_refs",
            [IpStatusRules.ClosedReasonTable] = "sprk_ipclosedreason_refs",
            ["systemuser"] = "systemusers",
            ["contact"] = "contacts",
        };

        private CheckedWrite(CallerOnRight right, IReadOnlyDictionary<string, object> fields) => (Right, Fields) = (right, fields);

        internal CallerOnRight Right { get; }

        /// <summary>The columns to set, as checked; <see cref="DBNull.Value"/> clears one.</summary>
        internal IReadOnlyDictionary<string, object> Fields { get; }

        /// <summary>The version the right was read at, before any check.</summary>
        internal string RowVersion => Right.Stored.Version.ToString(CultureInfo.InvariantCulture);

        /// <summary>
        /// AppendTo on each lookup in <paramref name="fields"/> (<see cref="CallerWriteAuthorization.CheckCallerMayAppendToAsync"/>: record rights,
        /// or the table's privilege for the organization-owned stage and closed reason and for a user). A refused approver is one answer, whether
        /// they do not exist or are out of the caller's reach; another refused lookup is the one 403. A lookup that is not confirmed because a
        /// question got no answer (<see cref="IpCallerQuestions"/>) or the check faulted is 503.
        /// </summary>
        internal static async Task<(CheckedWrite? Write, IResult? Refusal)> CheckLookupsAsync(
            CallerOnRight right, IReadOnlyDictionary<string, object> fields, IDataverseUserClient user, ILogger logger, string traceId, CancellationToken ct)
        {
            var id = right.RightId;
            try
            {
                var bound = fields.Where(f => f.Value is EntityReference).ToDictionary(f => f.Key, f => (EntityReference)f.Value, StringComparer.Ordinal);
                var lookups = bound.Select(b =>
                    new DataverseWriteItemMapper.MappedLookup(b.Key, b.Value.LogicalName, EntitySetByTable[b.Value.LogicalName], b.Value.Id)).ToArray();
                // Each lookup is asked through its own client, so "no answer" is that lookup's own; they are asked together and read in their order.
                var checks = lookups.Select(lookup =>
                {
                    var asked = new IpCallerQuestions(user);
                    return (Asked: asked, Answer: CallerWriteAuthorization.CheckCallerMayAppendToAsync(asked, right.ActingUser, [lookup], ct));
                }).ToArray();
                await CallerWriteAuthorization.WhenAllSettledAsync(checks.Select(c => c.Answer)).ConfigureAwait(false);

                foreach (var (asked, answer) in checks)
                {
                    var appendTo = await answer.ConfigureAwait(false);
                    if (appendTo.Denied is null)
                        continue;

                    var column = appendTo.RefusedColumn;
                    if (asked.OneWasNotAnswered)
                        return (null, NotAnswered(id, AppendToFaultedCode, logger, traceId, column));

                    Guid? target = column is not null && bound.TryGetValue(column, out var row) ? row.Id : null;
                    if (column is not (UserApproverColumn or ContactApproverColumn))
                        return (null, NotConfirmed(id, AppendToRefusedCode, logger, traceId, column, target));

                    logger.LogWarning("[IP-STAGE-CHANGE] {Id} refused: {Code} | Access: {Access} | Column: {Column} | Target: {Target} (traceId={TraceId})",
                        id, IpErrorCodes.RecordNotFound, AppendToRefusedCode, column, target, traceId);
                    return (null, IpKeyFieldChange.Problem(StatusCodes.Status404NotFound, IpErrorCodes.RecordNotFound,
                        "The approver was not found, or you do not have permission to name them as the approver, so nothing was changed. "
                        + "Choose another approver, or ask your administrator for access.", traceId));
                }

                // Who made the change, in the same write (IpKeyChangePerson): the server's own record of the checked caller, so it is added
                // after the lookups they named are confirmed. A write that changes nothing watched leaves the name.
                var columns = new Dictionary<string, object>(fields, StringComparer.Ordinal);
                if (IpKeyChangePerson.Changes(right.Stored.Row, columns))
                    IpKeyChangePerson.Set(columns, right.ActingUser);
                return (new CheckedWrite(right, columns), null);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                return (null, NotAnswered(id, AppendToFaultedCode, logger, traceId, fault: ex.GetType().Name));
            }
        }
    }

    /// <summary>
    /// The stage, the closed reason and the derived status columns, typed for the application's write. A value
    /// to clear is <see cref="DBNull.Value"/>, never <c>null</c>: <see cref="IGenericEntityService.UpdateIfRowVersionMatchesAsync"/> skips a
    /// <c>null</c>, and a reopened right would keep its old reason.
    /// </summary>
    internal static Dictionary<string, object> StatusFields(
        IpStatusRules.IpStage stage, IpStatusRules.IpClosedReason? reason, IpStatusRules.Derived derived)
    {
        static object Choice(long? value) => value is { } option ? new OptionSetValue(checked((int)option)) : DBNull.Value;

        return new Dictionary<string, object>(StringComparer.Ordinal)
        {
            [IpClassificationRules.StageColumn] = new EntityReference(IpFilingTypeReader.StageTable, stage.Id),
            // A stage that does not close carries no closed reason: a reopened right loses the old one.
            [IpStatusRules.ClosedReasonColumn] = derived.IsClosed && reason is not null
                ? new EntityReference(IpStatusRules.ClosedReasonTable, reason.Id)
                : DBNull.Value,
            [IpStatusRules.LifecycleColumn] = Choice(derived.Lifecycle),
            [IpStatusRules.St27StateColumn] = Choice(derived.St27State),
            [IpStatusRules.St27StageColumn] = Choice(derived.St27Stage),
        };
    }

    /// <summary>
    /// The ONE application write of a stage change that neither starts from nor ends in Closed (any other throws, before the write): exactly the checked columns, in one update, conditional on the version read before the
    /// check. <c>null</c> when it committed. After a version conflict the stored right decides (<see cref="IpProcessingJobStore.HeldAfterConflictAsync"/>):
    /// when it holds every column written, the write is saved (<c>null</c>); when it does not, 409 <see cref="IpErrorCodes.ChangeConflict"/>. A right that
    /// could not be read then, and any other failure (the right deleted in between, Dataverse throttling, no answer), is 500
    /// <see cref="IpErrorCodes.SaveNotConfirmed"/>: whether it was saved is not known (<c>OutcomeUnknown</c>).
    /// </summary>
    private static async Task<(IResult? NotWritten, bool OutcomeUnknown)> WriteStageAsync(
        CheckedWrite write, IGenericEntityService entities, TimeProvider clock, ILogger logger, string traceId, CancellationToken ct)
    {
        var id = write.Right.RightId;
        if (IsClosed(write.Right.Stored) || write.Fields.GetValueOrDefault(IpStatusRules.LifecycleColumn) is OptionSetValue { Value: (int)IpStatusRules.ClosedLifecycle })
            throw new InvalidOperationException("A change into, out of or within Closed is written with its Decision Record.");

        try
        {
            await entities.UpdateIfRowVersionMatchesAsync(IpFamilyInvariant.RightTable, id, write.RowVersion,
                new Dictionary<string, object>(write.Fields, StringComparer.Ordinal), ct).ConfigureAwait(false);
            return (null, false);
        }
        catch (Exception ex) when (ex is DBConcurrencyException || SignalWriter.IsConcurrencyVersionMismatch(ex))
        {
            switch (await IpProcessingJobStore.HeldAfterConflictAsync(
                ex, entities, IpFamilyInvariant.RightTable, id, write.Fields, clock, logger, "[IP-STAGE-CHANGE]", traceId).ConfigureAwait(false))
            {
                case true:
                    return (null, false);
                case false:
                    logger.LogWarning("[IP-STAGE-CHANGE] {Id} refused at the write: {Code} (traceId={TraceId})", id, IpErrorCodes.ChangeConflict, traceId);
                    return (IpKeyFieldChange.Problem(StatusCodes.Status409Conflict, IpErrorCodes.ChangeConflict,
                        "The record changed while this change was being checked, so nothing was changed. Reload it and try again.", traceId), false);
                default:
                    return (NotConfirmed(ex), true);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return (NotConfirmed(ex), true);
        }

        IResult NotConfirmed(Exception failure)
        {
            logger.LogError("[IP-STAGE-CHANGE] {Id}: the write faulted ({ExceptionType}) (traceId={TraceId})", id, failure.GetType().Name, traceId);
            return IpKeyFieldChange.Problem(StatusCodes.Status500InternalServerError, IpErrorCodes.SaveNotConfirmed,
                "The change could not be confirmed. Reload the record to see whether it was saved before trying again.", traceId);
        }
    }

    /// <summary>
    /// Task 062 (owner decision 2026-12-17: "yes required to move out of planned"; uac-r2 pass 1 F1): a routine move OUT of Planned needs THE base
    /// date its filing type's creating Action runs from, on the stored right. The filing type's <c>sprk_creatingactioncode</c> is ALWAYS read, as
    /// the caller, and mapped to the date by the one shared function (<see cref="Engine.IpCreatingActionRaiser.BaseDateColumnOf"/>, the raiser's
    /// own): <c>ASSET.FILING.RECORDED</c> needs <c>sprk_filingdate</c>, <c>ASSET.NATIONAL_PHASE_ENTRY.RECORDED</c> needs
    /// <c>sprk_nationalphaseentrydate</c>; the other date does not count (the raise never reads it, so a right with only that one would leave Planned
    /// and never be docketed). The code <c>NONE</c> (<see cref="Engine.IpCreatingActionRaiser.NoActionSentinel"/>; EP-PAT-UP creates no Action) is the
    /// one exemption. A missing matching date is <see cref="IpErrorCodes.BaseDateRequired"/> (400, naming the date); a right with no filing type is
    /// <see cref="IpErrorCodes.FilingTypeRequired"/> (400: the type decides the date, and <c>sprk_filingtypeid</c> is not required on a right);
    /// a read that fails, a malformed answer, a null, empty or whitespace code (a missing value, never the exemption; logged at Warning as
    /// <c>ip_creating_action.no_code</c>) is <see cref="IpErrorCodes.CheckFailed"/> (500; fail closed), and so is a code that names no known date
    /// (logged at Warning as <c>ip_creating_action.unknown_code</c>): such a right could never be docketed, so it must not leave Planned silently. Called only for a move <see cref="LeavesPlanned"/> decides, so a close never gets
    /// here. <c>null</c> = allowed. Nothing has been written when this answers.
    /// </summary>
    private static async Task<IResult?> BaseDateRefusalAsync(
        Guid id, IpKeyFieldChange.StoredRow stored, IDataverseUserClient user, ILogger logger, string traceId, CancellationToken ct)
    {
        var (verdict, failure) = await CallerBaseDateVerdictAsync(id, stored.Values, column => HasValue(stored.Row, column),
            IpBaseDateRule.Occasion.LeavingPlanned, user, logger, "[IP-STAGE-CHANGE]", traceId, ct).ConfigureAwait(false);
        if (failure is not null)
            return failure;
        if (verdict!.Kind == IpBaseDateRule.VerdictKind.Allowed)
            return null;

        logger.LogWarning("[IP-STAGE-CHANGE] {Id} refused: {Code} (traceId={TraceId})", id, IpErrorCodes.BaseDateRequired, traceId);
        return IpKeyFieldChange.Problem(StatusCodes.Status400BadRequest, IpErrorCodes.BaseDateRequired,
            IpBaseDateRule.BaseDateRequiredDetail(verdict.DateColumn!, IpBaseDateRule.Occasion.LeavingPlanned), traceId);
    }

    /// <summary>
    /// The base-date rule's caller side, shared by the stage change, the key-field change (a new filing type, B4) and the base-date change (a
    /// clear, B4): the filing type in <paramref name="values"/> (<c>sprk_filingtypeid</c>), its <c>sprk_creatingactioncode</c> read AS THE CALLER,
    /// and <see cref="IpBaseDateRule.Decide"/> over <paramref name="hasDate"/>. Answers the verdict when it is <see cref="IpBaseDateRule.VerdictKind.Allowed"/>
    /// or <see cref="IpBaseDateRule.VerdictKind.BaseDateRequired"/> (the caller words the second); otherwise the HTTP failure: no filing type is 400
    /// <see cref="IpErrorCodes.FilingTypeRequired"/> (worded for <paramref name="occasion"/>); a read that fails, a malformed answer, a null, empty
    /// or whitespace code (Warning <c>ip_creating_action.no_code</c>) and a code that names no known date (Warning
    /// <c>ip_creating_action.unknown_code</c>) are 500 <see cref="IpErrorCodes.CheckFailed"/>. Nothing is written here.
    /// </summary>
    internal static async Task<(IpBaseDateRule.Verdict? Verdict, IResult? Failure)> CallerBaseDateVerdictAsync(
        Guid id, IReadOnlyDictionary<string, object?> values, Func<string, bool> hasDate, IpBaseDateRule.Occasion occasion,
        IDataverseUserClient user, ILogger logger, string logTag, string traceId, CancellationToken ct)
    {
        IResult CheckFailed() => IpKeyFieldChange.Problem(StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed,
            "A check could not be completed, so nothing was changed.", traceId);

        // sprk_filingtypeid is not required on a right, so "no filing type" is a state the user can fix: say so (400), never a 500.
        var (noFilingType, code, readFailure) = await CallerCreatingActionCodeAsync(id, values, user, logger, logTag, traceId, ct).ConfigureAwait(false);
        if (noFilingType)
        {
            logger.LogWarning("{Tag} {Id} refused: {Code} (traceId={TraceId})", logTag, id, IpErrorCodes.FilingTypeRequired, traceId);
            return (null, IpKeyFieldChange.Problem(StatusCodes.Status400BadRequest, IpErrorCodes.FilingTypeRequired,
                IpBaseDateRule.FilingTypeRequiredDetail(occasion), traceId));
        }

        if (readFailure is not null)
            return (null, readFailure);

        // The one decision (IpBaseDateRule.Decide, the create's too): NONE is the one deliberate exemption (EP-PAT-UP creates no Action); a
        // null, empty or whitespace code is a missing value and a code that names no known date can never be docketed: both fail closed.
        var verdict = IpBaseDateRule.Decide(code, hasDate);
        switch (verdict.Kind)
        {
            case IpBaseDateRule.VerdictKind.NoCode:
                logger.LogWarning("{Tag} {Id}: the filing type's creating action code is empty; nothing was changed | Code: {Code} (traceId={TraceId})",
                    logTag, id, Engine.IpCreatingActionRaiser.NoCodeCode, traceId);
                return (null, CheckFailed());
            case IpBaseDateRule.VerdictKind.UnknownCode:
                logger.LogWarning("{Tag} {Id}: the filing type's creating action code names no known base date; nothing was changed | Code: {Code} (traceId={TraceId})",
                    logTag, id, Engine.IpCreatingActionRaiser.UnknownCodeCode, traceId);
                return (null, CheckFailed());
            default:
                return (verdict, null);
        }
    }

    /// <summary>
    /// The read half of <see cref="CallerBaseDateVerdictAsync"/> (also the base-date change's engine base-date sync, B4): the filing type in
    /// <paramref name="values"/> and its <c>sprk_creatingactioncode</c> read AS THE CALLER. Answers <c>NoFilingType</c> (nothing read, nothing
    /// logged: the caller words it), the code as read (null when empty), or the 500 <see cref="IpErrorCodes.CheckFailed"/> of a read that failed
    /// or a malformed answer (logged here). Nothing is written.
    /// </summary>
    internal static async Task<(bool NoFilingType, string? Code, IResult? Failure)> CallerCreatingActionCodeAsync(
        Guid id, IReadOnlyDictionary<string, object?> values, IDataverseUserClient user, ILogger logger, string logTag, string traceId, CancellationToken ct)
    {
        IResult CheckFailed() => IpKeyFieldChange.Problem(StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed,
            "A check could not be completed, so nothing was changed.", traceId);

        if (!values.TryGetValue(IpIdentity.FilingTypeColumn, out var filingType) || filingType is not Guid filingTypeId || filingTypeId == Guid.Empty)
            return (true, null, null);

        DataverseUserResponse answer;
        try
        {
            answer = await user.GetAsync(
                $"sprk_ipfilingtype_refs({filingTypeId:D})?$select={Engine.IpCreatingActionRaiser.CreatingActionCodeColumn}", ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogError(ex, "{Tag} the filing type of {Id} could not be read; nothing was changed (traceId={TraceId})", logTag, id, traceId);
            return (false, null, CheckFailed());
        }

        // The column must be in the answer (a selected column comes back, null when empty): a missing property is a malformed answer, not "empty".
        // With the column absent from the environment EVERY move out of Planned reaches here and is a 500, dated or not (see the deploy note).
        if (!answer.IsSuccess
            || answer.Body is not { ValueKind: JsonValueKind.Object } body
            || !body.TryGetProperty(Engine.IpCreatingActionRaiser.CreatingActionCodeColumn, out var code)
            || code.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))
        {
            logger.LogWarning("{Tag} {Id}: the filing type's creating action code could not be read (status {Status}); nothing was changed (traceId={TraceId})",
                logTag, id, answer.StatusCode, traceId);
            return (false, null, CheckFailed());
        }

        return (false, code.GetString(), null);
    }

    /// <summary>Whether <paramref name="column"/> is on the stored row with a value (not absent, null or an empty string).</summary>
    private static bool HasValue(JsonElement row, string column) =>
        row.TryGetProperty(column, out var value)
        && value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined)
        && !(value.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(value.GetString()));

    /// <summary>Task 062: what the CONFIRMED raise needs beyond the caller's client: the raiser and the caller's own bearer token (its
    /// AppendTo check runs as the caller). The raiser is resolved lazily, inside the hook's try, so a fault building it never fails the move.
    /// <c>null</c> (not wired): no raise.</summary>
    internal sealed record ConfirmedRaise(Func<Engine.IpCreatingActionRaiser?> ResolveRaiser, string? CallerBearerToken);

    /// <summary>
    /// Task 062 (contract §2.1): whether a committed routine move takes the right from a NOT-ACTIVE lifecycle into an active one. The stored
    /// right is not active when it was Planned or Closed (its lifecycle, derived from the stored stage by <see cref="IpStatusRules"/> and read with
    /// the row) OR has no stage and so no lifecycle (a right created with no stage derives nothing, <c>IpStatus.Evaluate</c>; its first stage move
    /// is its first status, so a move straight into an active stage must get the base-date rule and the CONFIRMED raise, or it would never be
    /// docketed); and the new lifecycle is active (<see cref="IpBaseDateRule.IsActive"/>: neither Planned nor Closed). A reopen of a Closed right
    /// into an active stage counts (owner rule 2026-12-17, uac-r2 item 4: an active right has its date; B3). A close (e.g. not filed), a move into
    /// Planned and a move between active stages are not, from any start. A stored stage with no readable lifecycle (or a lifecycle with no readable
    /// stage) is not "no stage", and never gets here: <see cref="IpKeyFieldChange.ReadStoredAsync"/> refuses it. Pure.
    /// </summary>
    internal static bool LeavesPlanned(IReadOnlyDictionary<string, object?> storedValues, IpStatusRules.Derived moved) =>
        StoredIsNotActive(storedValues) && IpBaseDateRule.IsActive(moved);

    /// <summary>Whether the stored right is NOT active: its stored lifecycle is Planned or Closed, or it has no stored stage (and so no lifecycle).
    /// A stored stage or lifecycle without the other is refused before any caller asks this (<see cref="IpKeyFieldChange.ReadStoredAsync"/>, DEF-40 (c));
    /// were a stage alone to reach it, the answer is "active", never "not active". Pure; also the base-date change's and the key-field change's test (B4).</summary>
    internal static bool StoredIsNotActive(IReadOnlyDictionary<string, object?> storedValues)
    {
        if (storedValues.TryGetValue(IpStatusRules.LifecycleColumn, out var storedLifecycle) && storedLifecycle is not null)
            return storedLifecycle is long lifecycle && lifecycle is IpFilingTypeReader.PlannedLifecycle or IpStatusRules.ClosedLifecycle;

        // No stored lifecycle: only a right with no stored stage either has no status yet.
        return !storedValues.TryGetValue(IpClassificationRules.StageColumn, out var storedStage) || storedStage is null
            || storedStage is Guid stage && stage == Guid.Empty;
    }

    // =====================================================================================
    // The non-routine close (task 023 criterion 4 slice B; owner option a, 2026-12-09; uac-r2 conditions 1-7)
    // =====================================================================================

    /// <summary>
    /// uac-r2 condition 3: the ONE set of IP right columns the stage change owns. The application's update and the writer-identity
    /// updates (into, out of or within Closed) set columns from this set only, and never an owner, state, status or access column. Pinned by
    /// <c>IpStageChangeFieldSecurityGuardTests</c> (condition 2, as amended 2026-12-22: one of them may be field-secured only while both writes
    /// require the caller's record-rights check, <see cref="CheckedWrite"/>).
    /// </summary>
    internal static readonly IReadOnlyList<string> StageChangeColumns =
    [
        IpClassificationRules.StageColumn,
        IpStatusRules.ClosedReasonColumn,
        IpStatusRules.LifecycleColumn,
        IpStatusRules.St27StateColumn,
        IpStatusRules.St27StageColumn,
        UserApproverColumn,
        ContactApproverColumn,
        ApprovedOnColumn,
        IpKeyChangePerson.Column,
    ];

    /// <summary>The columns this operation writes that the shared read does not select, by their <c>$select</c> names: read so that a re-send of
    /// what the right holds is known to change nothing.</summary>
    private static readonly IReadOnlyList<string> ComparedColumns =
    [
        $"_{UserApproverColumn}_value",
        $"_{ContactApproverColumn}_value",
        ApprovedOnColumn,
        IpStatusRules.St27StateColumn,
        IpStatusRules.St27StageColumn,
    ];

    /// <summary>The columns the writer identity sets on a right (a close, a reopening, a reinstatement): the stage, the closed reason, the three derived status columns and who closed it (a subset of
    /// <see cref="StageChangeColumns"/>; none of them changes the filing approval).</summary>
    internal static readonly IReadOnlyList<string> NonRoutineCloseColumns =
    [
        IpClassificationRules.StageColumn,
        IpStatusRules.ClosedReasonColumn,
        IpStatusRules.LifecycleColumn,
        IpStatusRules.St27StateColumn,
        IpStatusRules.St27StageColumn,
        IpKeyChangePerson.Column,
    ];

    /// <summary>
    /// The non-routine close, already checked as the caller (<paramref name="write"/>): WRITE as the writer identity, the right's close and its
    /// Decision Record in ONE transaction (<see cref="DecisionRecordWriter.CommitIpCloseAsync"/>, the ONE call site guarded by
    /// <c>IpCloseWriterCallSiteGuardTests</c>).
    /// </summary>
    /// <remarks>
    /// <para><b>Fail closed before any write (condition 1).</b> The caller's rights are asked before this is reached, by the check every stage
    /// change runs (<see cref="CallerOnRight"/>, <see cref="CheckedWrite"/>). No writer wired is 500 <see cref="IpErrorCodes.CheckFailed"/>.</para>
    /// <para><b>The server builds the update (condition 3).</b> <see cref="BuildCloseUpdate"/> sends the checked columns
    /// (<see cref="NonRoutineCloseColumns"/> only: <see cref="StatusFields"/> and the checked caller), from the rows the server read and derived; nothing in the body
    /// passes through (approval columns in the body are refused).</para>
    /// <para><b>Concurrency (condition 5).</b> The update is conditional on the row version the server read in THIS request
    /// (<see cref="IpKeyFieldChange.ReadStoredAsync"/>), never a client value. Known limit (as for Unsecure): the caller's rights are checked
    /// before the write and can change in between; the window is one request long, and a change of the right itself is refused by the version.</para>
    /// <para><b>Walls (task 031).</b> Not on this branch; <see cref="NonRoutineCloseWallHook"/> marks where the wall check runs.</para>
    /// <para><b>After a refused transaction.</b> A moved version and a taken record id can each answer this close's own earlier send, so
    /// <see cref="DecisionRecordWriter.CommitIpCloseAsync"/> reads this close's record first: stored, it returns as after any commit (204 here). The
    /// refusals that reach this method are those of a close whose record is not stored, or could not be read (500
    /// <see cref="IpErrorCodes.SaveNotConfirmed"/>).</para>
    /// </remarks>
    private static async Task<IResult> CloseNonRoutineAsync(
        CheckedWrite write, IpStatusRules.IpStage stage, IpStatusRules.IpClosedReason reason, IDataverseUserClient user,
        DecisionRecordWriter? records, ILogger logger, string traceId, DateTimeOffset now, CancellationToken ct)
    {
        var (id, stored) = (write.Right.RightId, write.Right.Stored);
        if (records is null)
        {
            logger.LogError("[IP-STAGE-CHANGE] {Id}: no Decision Record writer for a non-routine close; nothing was changed (traceId={TraceId})", id, traceId);
            return IpKeyFieldChange.Problem(StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed,
                "The close could not be recorded as a Decision, so nothing was changed.", traceId);
        }

        NonRoutineCloseWallHook();

        // A re-send of the close the right already has is not a change: no second update and no second Decision Record.
        if (stored.Values.TryGetValue(IpClassificationRules.StageColumn, out var storedStage) && Equals(storedStage, stage.Id)
            && stored.Values.TryGetValue(IpStatusRules.ClosedReasonColumn, out var storedReason) && Equals(storedReason, reason.Id))
        {
            logger.LogInformation("[IP-STAGE-CHANGE] {Id}: already closed for reason {Reason}; nothing written (traceId={TraceId})", id, reason.Code, traceId);
            return Results.NoContent();
        }

        // Condition 6: the acting person is the one the check identified, as the caller (never from the body).
        var rowVersion = write.RowVersion;
        IpCloseDecisionRecord record;
        try
        {
            record = await records.BuildIpCloseDecisionAsync(
                new IpCloseDecisionRecordRequest(id, rowVersion, reason.Id, reason.Code, stage.Id, stage.Code, write.Right.ActingUser, DecidedOn: now),
                ct).ConfigureAwait(false);
        }
        catch (DecisionRecordRefusedException ex)
        {
            logger.LogWarning("[IP-STAGE-CHANGE] {Id}: the close's Decision Record could not be built ({Reason}); nothing was changed (traceId={TraceId})",
                id, ex.Reason, traceId);
            return IpKeyFieldChange.Problem(StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed,
                "The close could not be recorded as a Decision, so nothing was changed.", traceId);
        }

        try
        {
            // Never the request's token: the log lines that follow the write must follow it (as for the routine write).
            await records.CommitIpCloseAsync(record, BuildCloseUpdate(id, rowVersion, write.Fields), CancellationToken.None).ConfigureAwait(false);
        }
        catch (DecisionRecordRefusedException ex)
        {
            logger.LogWarning("[IP-STAGE-CHANGE] {Id} refused at the close transaction: {Reason} (traceId={TraceId})", id, ex.Reason, traceId);

            // uac-r2 review item 7: the derived id is taken. When the right's version has NOT moved since this request read it, no attempt of
            // this change committed (a commit moves the version), so a record that was already there (an administrator's, an import's) holds
            // the id and blocks this close for good: retrying cannot help. A moved version (or a re-read that did not answer) keeps the 409.
            if (ex.Reason == DecisionRecordRefusalReason.IpCloseAlreadyRecorded
                && await VersionUnmovedAsync(id, stored.Version, user).ConfigureAwait(false))
            {
                logger.LogError("[IP-STAGE-CHANGE] {Id}: Decision Record {RecordId} already exists while the right is unchanged; the close is blocked "
                    + "until an administrator resolves it (traceId={TraceId})", id, record.RecordId, traceId);
                return IpKeyFieldChange.Problem(StatusCodes.Status500InternalServerError, IpErrorCodes.CloseBlockedByExistingRecord,
                    "An existing Decision Record blocks this close, so nothing was changed. Retrying will not help: ask an administrator to resolve it.",
                    traceId);
            }

            return ex.Reason switch
            {
                DecisionRecordRefusalReason.IpCloseRightChanged or DecisionRecordRefusalReason.IpCloseAlreadyRecorded =>
                    IpKeyFieldChange.Problem(StatusCodes.Status409Conflict, IpErrorCodes.ChangeConflict,
                        "The record changed while this change was being checked, so nothing was changed. Reload it and try again.", traceId),
                // The transaction was refused, so it was rolled back: the last answer below.
                DecisionRecordRefusalReason.CreateFailed when !IpKeyFieldChange.TransactionRefused(ex.InnerException) =>
                    IpKeyFieldChange.Problem(StatusCodes.Status500InternalServerError, IpErrorCodes.SaveNotConfirmed,
                        "The close could not be confirmed. Reload the record to see whether it was closed before trying again.", traceId),
                _ => IpKeyFieldChange.Problem(StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed,
                    "The close could not be recorded as a Decision, so nothing was changed.", traceId),
            };
        }

        logger.LogInformation("[IP-STAGE-CHANGE] {Id}: closed for non-routine reason {Reason} with Decision Record {RecordId} (traceId={TraceId})",
            id, reason.Code, record.RecordId, traceId);
        return Results.NoContent();
    }

    /// <summary>uac-r2 review item 7: whether the right's version, re-read AS THE CALLER, is still <paramref name="readVersion"/>. False when it
    /// moved or the re-read did not answer (the caller then gets the ordinary 409, as before). Asked with no request token: the transaction was
    /// sent, so a caller who went away does not change the answer.</summary>
    private static async Task<bool> VersionUnmovedAsync(Guid id, long readVersion, IDataverseUserClient user)
    {
        try
        {
            var now = await user.GetAsync($"sprk_iprights({id:D})?$select=versionnumber", CancellationToken.None).ConfigureAwait(false);
            return now is { IsSuccess: true, Body: { ValueKind: JsonValueKind.Object } nowRow }
                   && IpKeyFieldChange.VersionOf(nowRow) == readVersion;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Task 031 (walls) hook point: an ethical wall around the right is checked HERE, after the caller's access and before either writer-identity
    /// transaction (the non-routine close, task 064's reinstatement, and every other change into, out of or within Closed). Walls are not on this branch, so it does nothing yet; it exists so the check has one named place to land.
    /// </summary>
    private static void NonRoutineCloseWallHook()
    {
    }

    /// <summary>
    /// Condition 3: the writer-identity update of the right (the closes', the reopening's and task 064's reinstatement: the same columns), built server-side from <paramref name="fields"/> (<see cref="StatusFields"/>:
    /// <see cref="NonRoutineCloseColumns"/> only; a cleared one null), conditional on <paramref name="rowVersion"/> (read in this request).
    /// </summary>
    internal static UpdateRequest BuildCloseUpdate(Guid rightId, string rowVersion, IReadOnlyDictionary<string, object> fields)
    {
        var right = new Entity(IpFamilyInvariant.RightTable, rightId) { RowVersion = rowVersion };
        foreach (var (column, value) in fields)
            right[column] = value is DBNull ? null : value;
        return new UpdateRequest { Target = right, ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches };
    }
}
