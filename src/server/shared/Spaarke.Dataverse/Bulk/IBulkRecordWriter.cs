namespace Spaarke.Dataverse.Bulk;

/// <summary>
/// The shared validate-then-bulk-write path (FR-14, design §7.2, D-DK-22): used by the onboarding load stage and the rules
/// engine's docket build. Implemented by <see cref="BulkRecordWriter"/>.
/// </summary>
public interface IBulkRecordWriter
{
    /// <summary>
    /// Validates every row of <paramref name="request"/> through the invariant registry, then writes the accepted rows in chunks
    /// over the bulk primitives, resuming from the run ledger.
    /// </summary>
    /// <returns>One result per input row, plus pacing metrics.</returns>
    /// <exception cref="BulkWriteRefusedException">The whole request was refused before any row was sent.</exception>
    /// <exception cref="Onboarding.TriggerPolicyException">A row names a column of the trigger policy in a form the policy does not know;
    /// nothing was sent.</exception>
    /// <exception cref="ArgumentException">The request is malformed (no table, no batch, no approver, a null row).</exception>
    /// <exception cref="Microsoft.Extensions.Options.OptionsValidationException">The request's options are invalid.</exception>
    Task<BulkWriteResult> WriteAsync(BulkWriteRequest request, CancellationToken ct = default);
}
