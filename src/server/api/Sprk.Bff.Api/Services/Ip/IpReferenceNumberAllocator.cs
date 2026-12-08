using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 021: the reference-number seam task 024 fills (FR-15, design §5.7): the firm's docket number of a
/// family or right (<c>sprk_referencenumber</c>, its normalised key copy and the alias), assigned in the create write and never
/// changed automatically. Task 024 follows <c>TrackingNumberAllocator</c> and retries only on a duplicate key
/// (<see cref="IpErrorCodes.NumberCollision"/>).
/// </summary>
/// <remarks>
/// <para><b>Seam only.</b> Task 021 registers <see cref="Rule"/> on the family and the right in <c>RecordTableRules.Ip.cs</c>;
/// <see cref="AllocateAsync"/> assigns nothing and admits every row until task 024. The reference-number columns are
/// writer-only on both tables (a caller's payload naming one is refused), so only this seam will set them on a create.</para>
/// <para>ADR-010: a static class; no DI registration.</para>
/// </remarks>
internal static class IpReferenceNumberAllocator
{
    /// <summary>The create path's pre-write rule over <see cref="AllocateAsync"/>.</summary>
    internal static readonly PreWriteRule Rule = IpRuleRow.Rule(
        new NamedRule("IpReferenceNumber",
            "spaarke-ip-module-r1 task 024 (FR-15): the family's or right's reference number, assigned in the create write. " +
            "Seam registered by task 021; assigns nothing until task 024."),
        AllocateAsync);

    /// <summary>The reference-number columns for <paramref name="row"/>. Assigns nothing (task 021 seam).</summary>
    internal static Task<PreWriteResult> AllocateAsync(
        IpRuleRow row, InvoiceFamilyCoreRecordGuard.RecordLookup? read, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(row);
        return Task.FromResult(PreWriteResult.Admit);
    }
}
