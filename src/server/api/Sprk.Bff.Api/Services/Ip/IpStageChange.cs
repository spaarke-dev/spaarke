using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 023 (FR-06, FR-14; DEF-8, decided 2026-12-08 on the owner's E1 pattern: lock on generic update, change
/// through a typed operation): the ONE operation that moves an IP right's stage after create. Every generic update path refuses
/// <c>sprk_stageid</c> and <c>sprk_closedreasonid</c> (fixed after create) and the lifecycle and ST.27 columns (writer-only), so a
/// right's status changes only here, and every check runs on the right as it will be.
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
/// (<see cref="IpStatusRules.StampApproval"/>). The one write is the caller's own version-conditional PATCH.</para>
/// <para><b>A non-routine close is not written (escalation, task 023 POML).</b> A close for a non-routine reason (abandon, withdraw,
/// surrender, stop prosecution) must be recorded as a Decision Record entry in the same operation as the right's update. The Decision
/// Record writer cannot do that: it creates through its own identity and client (not the caller's version-conditional PATCH), has
/// no atomic step with it, and its subjects and action catalog do not include an IP right. So this operation fails closed on such a
/// close (<see cref="IpErrorCodes.CheckFailed"/>, nothing written) until the owner decides the path (<c>notes/task-023-notes.md</c>).
/// A routine close (Expired, Not filed, a route-completed reason, and so on) is written and needs no decision.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: <see cref="IpKeyFieldChange"/> (the typed key-field change) and the
/// generic update paths. Extension: the key-field change takes key fields and writes only what it changes; a stage change also
/// derives and writes the status, stamps the approval and decides a close, so it is a second typed operation over the same reads and
/// refusal helpers (made internal, not copied). Cost of doing nothing: with the stage locked on generic updates no route could move a
/// right out of Planned, and with it unlocked a right could leave Planned without its required links and facts (DEF-8).</para>
/// <para>ADR-010: a static class with its dependencies passed in; no DI registration. ADR-015: identifiers and codes are logged,
/// never a number or a title.</para>
/// </remarks>
internal static class IpStageChange
{
    private const string UserApproverColumn = "sprk_approvedbyuserid";
    private const string ContactApproverColumn = "sprk_approvedbycontactid";
    private const string ApprovedOnColumn = "sprk_approvedtofileon";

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
            return (null, Invalid("At most one of the approving user and contact may be named."));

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
    /// Moves right <paramref name="id"/> to the stage the body names, as the caller: shape, read, the checks on the right as it will
    /// be, then one version-conditional write. The HTTP result (204, or ProblemDetails with an <c>ip_</c> code).
    /// </summary>
    internal static async Task<IResult> ApplyAsync(
        Guid id, JsonElement body, IDataverseUserClient user, IGenericEntityService entities, ILogger logger, string traceId,
        CancellationToken ct, TimeProvider? clock = null)
    {
        var (change, shapeRefusal) = ParseChange(body);
        if (shapeRefusal is not null)
        {
            return IpKeyFieldChange.Problem(StatusCodes.Status400BadRequest, shapeRefusal.Code,
                $"Nothing was changed: {shapeRefusal.Detail}", traceId);
        }

        const string entity = IpFamilyInvariant.RightTable;
        var path = $"sprk_iprights({id:D})";

        // ── The stored right, as the caller ──────────────────────────────────────────────────────────────────────────
        var (stored, readFailure) = await IpKeyFieldChange.ReadStoredAsync(entity, id, user, traceId, ct).ConfigureAwait(false);
        if (readFailure is not null)
            return readFailure;

        // ── The right as it will be: the new stage and closed reason; the lifecycle is re-derived, never carried ──────────
        var values = new Dictionary<string, object?>(stored!.Values, StringComparer.OrdinalIgnoreCase);
        values.Remove(IpStatusRules.LifecycleColumn);
        values[IpClassificationRules.StageColumn] = change!.StageId;
        values[IpStatusRules.ClosedReasonColumn] = change.ClosedReasonId;
        var row = new IpRuleRow(entity, values)
        {
            FilingTypeSiblings = IpFilingTypeReader.CallerSiblings(user),
            LinkTypeCodes = stored.LinkTypeCodes,
        };
        var read = OwnedChildWrite.CallerDisplayRecords(entities, OwnedChildWrite.CallerRecordDisplay(user));

        IpStatusRules.Resolution status;
        try
        {
            // The classification first (a move out of Planned needs its required links and facts), then the status.
            var classification = await IpClassificationRules.CheckAsync(row, read, ct).ConfigureAwait(false);
            if (classification.Refusal is { } classificationRefusal)
            {
                logger.LogWarning("[IP-STAGE-CHANGE] {Id} refused: {Code} (traceId={TraceId})", id, classificationRefusal.Code ?? "not_found", traceId);
                return IpKeyFieldChange.RefusalResult(classificationRefusal, traceId);
            }

            status = await IpStatusRules.ResolveAsync(row, read, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogError(ex, "[IP-STAGE-CHANGE] a check of {Id} faulted; nothing was changed (traceId={TraceId})", id, traceId);
            return IpKeyFieldChange.Problem(StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed,
                "A check could not be completed, so nothing was changed.", traceId);
        }

        if (status.Refusal is { } statusRefusal)
        {
            logger.LogWarning("[IP-STAGE-CHANGE] {Id} refused: {Code} (traceId={TraceId})", id, statusRefusal.Code ?? "not_found", traceId);
            return IpKeyFieldChange.RefusalResult(statusRefusal, traceId);
        }

        if (status.Derived is not { } derived || status.Stage is not { } stage)
        {
            // The row names a stage, so a derivation always exists: anything else is a check that did not decide.
            return IpKeyFieldChange.Problem(StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed,
                "A check could not be completed, so nothing was changed.", traceId);
        }

        // ── A non-routine close is a Decision (FR-14): not writable in the same operation yet (escalation) ────────────────
        if (IpStatusRules.NonRoutineCloseRefusal(status) is { } nonRoutine)
        {
            logger.LogWarning(
                "[IP-STAGE-CHANGE] {Id}: closing for non-routine reason {Reason} needs a Decision Record entry in the same operation, which is not available; " +
                "nothing was changed (traceId={TraceId})", id, status.ClosedReason!.Code, traceId);
            return IpKeyFieldChange.RefusalResult(nonRoutine, traceId);
        }

        // ── The approval stamp (design §5.5.6): a move to Approved to file stamps what the caller did not give ──────────────
        var given = new IpStatusRules.Approval(change.UserId, change.ContactId, change.On);
        // A re-send of the stage the right is already at is not a move: it stamps nothing (a retry must not replace the approver).
        var alreadyThere = stored.Values.TryGetValue(IpClassificationRules.StageColumn, out var storedStage) && Equals(storedStage, stage.Id);
        var stamps = !alreadyThere && string.Equals(stage.Code, IpStatusRules.ApprovedToFileStageCode, StringComparison.OrdinalIgnoreCase);
        var acting = Guid.Empty;
        if (stamps && given.UserId is null && given.ContactId is null)
        {
            var me = await CallerWriteAuthorization.WhoAmIAsync(user, ct).ConfigureAwait(false);
            if (me.Failure is { } whoAmIFailure)
                return IpKeyFieldChange.CallerFailure(whoAmIFailure, traceId);
            acting = me.SystemUserId;
        }

        var today = DateOnly.FromDateTime((clock ?? TimeProvider.System).GetUtcNow().UtcDateTime);
        var approval = IpStatusRules.StampApproval(stage.Code, given, acting, today);

        // ── One write, as the caller, conditional on the version read ────────────────────────────────────────────────
        var patch = new JsonObject
        {
            ["sprk_StageId@odata.bind"] = $"/sprk_ipstage_refs({stage.Id:D})",
            // A stage that does not close carries no closed reason: a reopened right loses the old one.
            ["sprk_ClosedReasonId@odata.bind"] = derived.IsClosed && status.ClosedReason is { } reason ? $"/sprk_ipclosedreason_refs({reason.Id:D})" : null,
            [IpStatusRules.LifecycleColumn] = derived.Lifecycle,
            [IpStatusRules.St27StateColumn] = derived.St27State,
            [IpStatusRules.St27StageColumn] = derived.St27Stage,
        };

        if (stamps || change.NamedUser || change.NamedContact)
        {
            // At most one approver: setting one clears the other.
            patch["sprk_ApprovedByUserId@odata.bind"] = approval.UserId is { } approver ? $"/systemusers({approver:D})" : null;
            patch["sprk_ApprovedByContactId@odata.bind"] = approval.ContactId is { } contact ? $"/contacts({contact:D})" : null;
        }

        if (stamps || change.NamedOn)
            patch[ApprovedOnColumn] = approval.On?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        var written = await user.PatchAsync(path, patch.ToJsonString(), stored.Version, ct).ConfigureAwait(false);
        if (written.IsSuccess)
        {
            logger.LogInformation("[IP-STAGE-CHANGE] {Id}: moved to stage {Stage}, lifecycle {Lifecycle} (traceId={TraceId})",
                id, stage.Code, derived.Lifecycle, traceId);
            return Results.NoContent();
        }

        if (written.StatusCode == StatusCodes.Status412PreconditionFailed)
        {
            logger.LogWarning("[IP-STAGE-CHANGE] {Id} refused at the write: {Code} (traceId={TraceId})", id, IpErrorCodes.ChangeConflict, traceId);
            return IpKeyFieldChange.Problem(StatusCodes.Status409Conflict, IpErrorCodes.ChangeConflict,
                "The record changed while this change was being checked, so nothing was changed. Reload it and try again.", traceId);
        }

        logger.LogWarning("[IP-STAGE-CHANGE] {Id}: the write failed (status {Status}, {ErrorCode}) (traceId={TraceId})",
            id, written.StatusCode, written.ErrorCode, traceId);
        return written.StatusCode == StatusCodes.Status404NotFound
            ? IpKeyFieldChange.Problem(StatusCodes.Status404NotFound, IpErrorCodes.RecordNotFound, "The record was not found.", traceId)
            : IpKeyFieldChange.CallerFailure(written, traceId);
    }
}
