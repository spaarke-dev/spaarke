using System.Globalization;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>
/// spaarke-ip-module-r1 DEF-40 (uac-r2, 2026-12-22): a right created at Approved to file carries the same approval a move there writes
/// (<see cref="IpStageChange"/>): an approver and a date by the one rule <see cref="IpStatusRules.StampApproval"/>, the acting user and today
/// unless the create names them, and at most one of the approving user and contact. Create only; every other stage is admitted unchanged.
/// </summary>
/// <remarks>
/// <para><b>AppendTo.</b> The approver, stamped or named, is asked AS THE CALLER (<see cref="CallerWriteAuthorization.CheckCallerMayAppendToAsync"/>),
/// the caller's own user row included. Refused is the create's uniform not-found, as for any record the row names; a question that gets no answer
/// (<see cref="IpCallerQuestions"/>) or faults, and a create with no acting user, are 500 <see cref="IpErrorCodes.CheckFailed"/>. The server log has
/// the reason (<see cref="PreWriteRefusal.LogCode"/>).</para>
/// <para><b>What it adds.</b> Only the column the create left out: an approver or a date the create names is written as sent.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: <see cref="IpStageChange"/> stamps a move, <see cref="IpBaseDateRule.CreateRule"/>
/// is the other create-only rule. Extension: neither can hold it, since the stage change reads a stored right and the base-date rule is
/// caller-free, while this one needs the acting user and a question asked as the caller. Cost of doing nothing: a right created at Approved to
/// file would not carry the approval a right moved there does.</para>
/// </remarks>
internal static class IpCreateApprovalRule
{
    /// <summary>The Web API navigation property of the right's approving user.</summary>
    internal const string UserApproverNavigationProperty = "sprk_ApprovedByUserId";

    // Why a create was refused, for the log only (codes, ADR-015).
    internal const string NoActingUserCode = "ip_create_approval.no_acting_user";
    internal const string AppendToRefusedCode = "ip_create_approval.append_to_refused";
    internal const string AppendToFaultedCode = "ip_create_approval.append_to_faulted";

    /// <summary>The create path's pre-write rule: registered on the right after its checks and the base-date rule, before the number.</summary>
    internal static readonly PreWriteRule Rule = new(
        new NamedRule("IpCreateApproval",
            "spaarke-ip-module-r1 (uac-r2, 2026-12-22): a right created at Approved to file carries the approver and date a move there stamps " +
            "(the acting user and today unless the create names them, at most one approver), with AppendTo on the approver asked as the caller. " +
            "Create only."),
        (row, ct) => CheckAsync(row, TimeProvider.System, ct));

    /// <summary>The approval of the right <paramref name="row"/> creates: the columns to add, or the refusal. Today is the UTC day, as on the stage change.</summary>
    internal static async Task<PreWriteResult> CheckAsync(PreWriteRow row, TimeProvider clock, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(row);
        var right = IpRuleRow.FromMapped(row.Table, row.Item);
        if (!string.Equals(right.Table, IpFamilyInvariant.RightTable, StringComparison.OrdinalIgnoreCase)
            || right.Lookup(IpClassificationRules.StageColumn) is null)
        {
            return PreWriteResult.Admit;
        }

        // The stage exactly as the status rule reads it (it ran first and admitted the row, so a refusal here is not new).
        var status = await IpStatusRules.ResolveAsync(right, row.Records, ct).ConfigureAwait(false);
        if (status.Refusal is { } statusRefusal)
            return PreWriteResult.Refuse(statusRefusal);
        if (status.Stage is not { } stage)
            return CheckFailed(null);
        if (!string.Equals(stage.Code, IpStatusRules.ApprovedToFileStageCode, StringComparison.OrdinalIgnoreCase))
            return PreWriteResult.Admit;

        var given = new IpStatusRules.Approval(right.Lookup(IpStageChange.UserApproverColumn), right.Lookup(IpStageChange.ContactApproverColumn), null);
        if (given.UserId is not null && given.ContactId is not null)
        {
            return PreWriteResult.Refuse(PreWriteRefusal.Refused(IpErrorCodes.KeyChangeInvalid,
                $"{IpStageChange.TwoApproversDetail} Nothing was created."));
        }

        if (row.ActingUser is not { } actingUser || actingUser == Guid.Empty)
            return CheckFailed(NoActingUserCode);

        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var approval = IpStatusRules.StampApproval(stage.Code, given, actingUser, today);
        var approver = approval.ContactId is { } contact
            ? new DataverseWriteItemMapper.MappedLookup(IpStageChange.ContactApproverColumn, "contact", "contacts", contact)
            : UserLookup(approval.UserId!.Value);
        var asked = new IpCallerQuestions(row.Caller);
        try
        {
            var appendTo = await CallerWriteAuthorization.CheckCallerMayAppendToAsync(asked, actingUser, [approver], ct).ConfigureAwait(false);
            if (appendTo.Denied is not null)
            {
                return asked.OneWasNotAnswered
                    ? CheckFailed(AppendToFaultedCode)
                    : PreWriteResult.Refuse(PreWriteRefusal.NotFound() with { LogCode = AppendToRefusedCode });
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return CheckFailed(AppendToFaultedCode);
        }

        var added = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        if (given.UserId is null && given.ContactId is null)
            added[IpStageChange.UserApproverColumn] = new EntityReference("systemuser", approver.RecordId);
        if (!HasDate(right))
            added[IpStageChange.ApprovedOnColumn] = approval.On!.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return added.Count == 0 ? PreWriteResult.Admit : PreWriteResult.Add(added);
    }

    /// <summary>The lookup of <paramref name="value"/> when it is the approving user of a right; <c>null</c> for any other table, column or target.</summary>
    internal static DataverseWriteItemMapper.MappedLookup? ApproverLookup(string table, string column, EntityReference value) =>
        string.Equals(table, IpFamilyInvariant.RightTable, StringComparison.OrdinalIgnoreCase)
        && string.Equals(column, IpStageChange.UserApproverColumn, StringComparison.OrdinalIgnoreCase)
        && string.Equals(value.LogicalName, "systemuser", StringComparison.OrdinalIgnoreCase)
            ? UserLookup(value.Id)
            : null;

    private static DataverseWriteItemMapper.MappedLookup UserLookup(Guid user) =>
        new(IpStageChange.UserApproverColumn, "systemuser", "systemusers", user);

    /// <summary>Whether the create names a date (not absent, cleared or blank); its form is Dataverse's to judge, as for any column.</summary>
    private static bool HasDate(IpRuleRow right) =>
        right.Values.TryGetValue(IpStageChange.ApprovedOnColumn, out var value) && value is not null
        && !(value is string text && string.IsNullOrWhiteSpace(text));

    private static PreWriteResult CheckFailed(string? logCode) =>
        PreWriteResult.Refuse(PreWriteRefusal.Undecided(IpErrorCodes.CheckFailed, IpBaseDateRule.CreateCheckFailedDetail) with { LogCode = logCode });
}
