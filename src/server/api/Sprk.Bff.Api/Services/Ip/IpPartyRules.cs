using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 021: the rule seam task 026 fills: an inventor, inventor link or ownership row names a valid target, a unique inventor order, a share in range and a valid date range (FR-13). Codes: <see cref="IpErrorCodes.PartyRowTargetInvalid"/>, <see cref="IpErrorCodes.InventorOrderDuplicate"/>, <see cref="IpErrorCodes.ShareOutOfRange"/>, <see cref="IpErrorCodes.DateRangeInvalid"/>.
/// </summary>
/// <remarks>
/// <para><b>Seam only.</b> Task 021 registers <see cref="Rule"/> in <c>RecordTableRules.Ip.cs</c>; <see cref="CheckAsync"/>
/// admits every row until task 026 fills it. The check is a caller-independent core (<see cref="IpRuleRow"/>; owner
/// 2026-12-08): the create path runs it through <see cref="Rule"/>, and other writers call <see cref="CheckAsync"/>.</para>
/// <para>ADR-010: a static class; no DI registration.</para>
/// </remarks>
internal static class IpPartyRules
{
    /// <summary>The create path's pre-write rule over <see cref="CheckAsync"/>.</summary>
    internal static readonly PreWriteRule Rule = IpRuleRow.Rule(
        new NamedRule("IpParty", "spaarke-ip-module-r1 task 026: an inventor, inventor link or ownership row names a valid target, a unique inventor order, a share in range and a valid date range (FR-13). Seam registered by task 021; admits every row until task 026."),
        CheckAsync);

    /// <summary>The check on <paramref name="row"/>, with <paramref name="read"/> for any record it names. Admits every row (task 021 seam).</summary>
    internal static Task<PreWriteResult> CheckAsync(
        IpRuleRow row, InvoiceFamilyCoreRecordGuard.RecordLookup? read, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(row);
        return Task.FromResult(PreWriteResult.Admit);
    }
}
