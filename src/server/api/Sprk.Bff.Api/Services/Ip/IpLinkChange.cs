using System.Text.Json;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip.Registration;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 025 (FR-05, FR-11; task 022 DEF-8; coordinator 2026-12-09): the ONE operation that deletes an IP link,
/// <c>DELETE /api/ip/iprightlinks/{id}</c>. Every generic delete path refuses the link table
/// (<see cref="RecordTableRule.GenericDeleteOnlyRefused"/>, <c>record_delete.changed_only_by_its_writer</c>), so a link is removed only
/// here, and only when the right it starts at keeps every link its filing type requires (<see cref="IpLinkRules.CheckLinkChangeAsync"/>,
/// <see cref="IpErrorCodes.RequiredLinkMissing"/>, 400). A Planned right, and a link no filing type requires, are deleted freely.
/// A retype is not an operation: the link's type is fixed after create (E1 lock), so a link is retyped by deleting it and creating
/// another, and the delete is the step this rule guards.
/// </summary>
/// <remarks>
/// <para><b>As the caller.</b> The link, its right and the right's links are read, and the delete is sent, through the caller's own client
/// (<see cref="IDataverseUserClient"/>), so Dataverse applies their Read and Delete privileges. A link the caller cannot read, one that
/// does not exist and a right they cannot read all answer the one 404 (<see cref="IpErrorCodes.RecordNotFound"/>); their own Dataverse
/// failure keeps its status (403 for a denied delete). The check reads the filing type and the stage as the caller too
/// (<see cref="OwnedChildWrite.CallerDisplayRecords"/>), and fails closed: a read that fails is never taken as "no required link"
/// (500 <see cref="IpErrorCodes.CheckFailed"/> or the caller's failure), and nothing is deleted. After the caller's read of the right, its filing type must
/// be what the application reads: a difference, or a read of the application that fails, is that same 500. A stage the caller's read does not show counts as not Planned.</para>
/// <para><b>Component justification (CLAUDE.md §10, §11).</b> <i>Existing:</i> the generic delete paths (the chat delete tool and the
/// playbook compensations), which cannot run an IP rule. <i>Extension:</i> the IP routes file (<c>IpEndpoints</c>, the typed key-field
/// change's group) takes one more typed operation; no new service or DI registration, this is a static class like
/// <see cref="IpKeyFieldChange"/>. <i>Cost of doing nothing:</i> a required link can be deleted and the right silently loses validity
/// (FR-05, FR-11; FR-07: the BFF writes IP tables), because the E1 lock leaves no other path that could keep it.</para>
/// <para>Not covered: a delete from a Dataverse form or <c>Xrm.WebApi</c> is outside the BFF; it needs the IP security roles to
/// withhold user Delete on <c>sprk_iprightlink</c> (tasks 046 and 031; the same shape as DEF-15).</para>
/// <para>ADR-010: a static class with its dependencies passed in; no DI registration. ADR-015: identifiers and codes are logged, never
/// a number or a title.</para>
/// </remarks>
internal static class IpLinkChange
{
    /// <summary>The link table's Web API entity set.</summary>
    internal const string LinkEntitySet = "sprk_iprightlinks";

    private const string RightEntitySet = "sprk_iprights";

    /// <summary>
    /// Deletes link <paramref name="id"/> as the caller after the required-link check. The HTTP result: 204, or ProblemDetails with an
    /// <c>ip_</c> code (400 <see cref="IpErrorCodes.RequiredLinkMissing"/>; 404 <see cref="IpErrorCodes.RecordNotFound"/>; the caller's
    /// own 403; 500 <see cref="IpErrorCodes.CheckFailed"/>).
    /// </summary>
    internal static async Task<IResult> DeleteAsync(
        Guid id, IDataverseUserClient user, IGenericEntityService entities, ILogger logger, string traceId, CancellationToken ct)
    {
        // ── The link, as the caller: its right and its type's code ───────────────────────────────────────────────────
        var link = await user.GetAsync(
                $"{LinkEntitySet}({id:D})?$select={IpFilingTypeReader.LookupSelect(IpLinkRules.FromRightColumn)}" +
                $"&$expand=sprk_LinkTypeId($select={IpLinkRules.LinkTypeCodeColumn})", ct)
            .ConfigureAwait(false);
        if (!link.IsSuccess)
            return ReadFailed(link, traceId);
        if (link.Body is not { ValueKind: JsonValueKind.Object } linkRow
            || GuidOf(linkRow, IpFilingTypeReader.LookupSelect(IpLinkRules.FromRightColumn)) is not { } rightId
            || CodeOf(linkRow) is not { } removedCode)
        {
            return Unreadable("The link could not be read, so nothing was deleted.", traceId);
        }

        // ── Its right: the filing type and stage the classification reads ────────────────────────────────────────────
        var right = await user.GetAsync(
                $"{RightEntitySet}({rightId:D})?$select={IpFilingTypeReader.LookupSelect(IpIdentity.FilingTypeColumn)}," +
                IpFilingTypeReader.LookupSelect(IpClassificationRules.StageColumn), ct)
            .ConfigureAwait(false);
        if (!right.IsSuccess)
            return ReadFailed(right, traceId);
        if (right.Body is not { ValueKind: JsonValueKind.Object } rightRow)
            return Unreadable("The link's right could not be read, so nothing was deleted.", traceId);

        var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            [IpIdentity.FilingTypeColumn] = GuidOf(rightRow, IpFilingTypeReader.LookupSelect(IpIdentity.FilingTypeColumn)),
            [IpClassificationRules.StageColumn] = GuidOf(rightRow, IpFilingTypeReader.LookupSelect(IpClassificationRules.StageColumn)),
        };

        // ── The filing type as the application reads it: the rule goes by it, so a difference, or no answer, decides nothing ─────────────
        bool? same = null;
        var fault = "none";
        try
        {
            if (await entities.RetrieveAsync(IpFamilyInvariant.RightTable, rightId, [IpIdentity.FilingTypeColumn], ct).ConfigureAwait(false) is { } stored)
                same = values[IpIdentity.FilingTypeColumn] as Guid? == IpFilingTypeReader.LookupOf(stored, IpIdentity.FilingTypeColumn);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            fault = ex.GetType().Name;
        }

        if (same is not true)
        {
            logger.LogError("[IP-LINK-DELETE] link {Id}: the caller's read of its right could not be confirmed as the application's; nothing was deleted | Column: {Column} | Answered: {Answered} | Fault: {Fault} (traceId={TraceId})",
                id, IpIdentity.FilingTypeColumn, same is not null, fault, traceId);
            return Unreadable("A check could not be completed, so nothing was deleted.", traceId);
        }

        // ── The right's links (all of them: a second link of the required type keeps the right valid) ────────────────
        var links = await user.GetAsync(
                $"{LinkEntitySet}?$select={IpFilingTypeReader.LookupSelect(IpLinkRules.LinkTypeColumn)}" +
                $"&$expand=sprk_LinkTypeId($select={IpLinkRules.LinkTypeCodeColumn})" +
                $"&$filter={IpFilingTypeReader.LookupSelect(IpLinkRules.FromRightColumn)} eq {rightId:D}", ct)
            .ConfigureAwait(false);
        if (!links.IsSuccess)
            return ReadFailed(links, traceId);
        if (links.Body is not { ValueKind: JsonValueKind.Object } linksBody || !linksBody.TryGetProperty("value", out var linkRows)
            || linkRows.ValueKind != JsonValueKind.Array)
        {
            return Unreadable("The right's links could not be read, so nothing was deleted.", traceId);
        }

        var codes = linkRows.EnumerateArray().Select(CodeOf).OfType<string>().ToList();

        // ── The rule: the right keeps every link its filing type requires ───────────────────────────────────────────
        PreWriteResult result;
        try
        {
            result = await IpLinkRules.CheckLinkChangeAsync(
                new IpRuleRow(IpFamilyInvariant.RightTable, values), codes, removedCode, replacementCode: null,
                OwnedChildWrite.CallerDisplayRecords(entities, OwnedChildWrite.CallerRecordDisplay(user)), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogError(ex, "[IP-LINK-DELETE] the check of link {Id} faulted; nothing was deleted (traceId={TraceId})", id, traceId);
            return IpKeyFieldChange.Problem(StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed,
                "A check could not be completed, so nothing was deleted.", traceId);
        }

        if (result.Refusal is { } refusal)
        {
            logger.LogWarning("[IP-LINK-DELETE] link {Id} refused: {Code} (traceId={TraceId})", id, refusal.Code ?? "not_found", traceId);
            return IpKeyFieldChange.RefusalResult(refusal, traceId);
        }

        // ── The delete, as the caller ────────────────────────────────────────────────────────────────────────────────
        var deleted = await user.DeleteAsync($"{LinkEntitySet}({id:D})", ct).ConfigureAwait(false);
        if (!deleted.IsSuccess)
        {
            logger.LogWarning("[IP-LINK-DELETE] link {Id}: the delete failed (status {Status}, {ErrorCode}) (traceId={TraceId})",
                id, deleted.StatusCode, deleted.ErrorCode, traceId);
            return deleted.StatusCode == StatusCodes.Status404NotFound
                ? IpKeyFieldChange.NotFound(traceId)
                : IpKeyFieldChange.CallerFailure(deleted, traceId);
        }

        logger.LogInformation("[IP-LINK-DELETE] link {Id} deleted (traceId={TraceId})", id, traceId);
        return Results.NoContent();
    }

    /// <summary>The caller's failed read: a 403 or 404 is the one 404 (as the key-field change); any other failure keeps its status.</summary>
    private static IResult ReadFailed(DataverseUserResponse response, string traceId) =>
        response.StatusCode is StatusCodes.Status403Forbidden or StatusCodes.Status404NotFound
            ? IpKeyFieldChange.NotFound(traceId)
            : IpKeyFieldChange.CallerFailure(response, traceId);

    private static IResult Unreadable(string detail, string traceId) =>
        IpKeyFieldChange.Problem(StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed, detail, traceId);

    private static Guid? GuidOf(JsonElement row, string name) =>
        row.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && Guid.TryParse(value.GetString(), out var id)
        && id != Guid.Empty
            ? id
            : null;

    /// <summary>The link-type code a link row carries in its expanded type, or <c>null</c> when it carries none.</summary>
    private static string? CodeOf(JsonElement linkRow) =>
        linkRow.TryGetProperty("sprk_LinkTypeId", out var type) && type.ValueKind == JsonValueKind.Object
        && type.TryGetProperty(IpLinkRules.LinkTypeCodeColumn, out var code) && code.ValueKind == JsonValueKind.String
        && !string.IsNullOrWhiteSpace(code.GetString())
            ? code.GetString()!.Trim()
            : null;
}
