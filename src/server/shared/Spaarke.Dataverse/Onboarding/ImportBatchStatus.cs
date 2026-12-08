namespace Spaarke.Dataverse.Onboarding;

/// <summary>
/// The status of an onboarding batch: the <c>sprk_importbatch.sprk_batchstatus</c> choice, with the same values the schema script
/// creates (<c>scripts/dataverse/Setup-OnboardingBatchSchema.ps1</c>, <c>$BatchStatusLabels</c>; <c>docs/data-model/sprk_importbatch.md</c>).
/// </summary>
/// <remarks>
/// The forward chain is Draft, Staged, Validated, Approved, Loading, Loaded, Verified, Baselining, Released (spec FR-02, D-ON-23).
/// Failed and Rolled back are the two other end states. Which moves are allowed is <see cref="ImportBatchStateMachine"/>'s; the schema enforces none of it.
/// </remarks>
public enum ImportBatchStatus
{
    /// <summary>The batch row exists; nothing is staged.</summary>
    Draft = 100000000,

    /// <summary>The source extract is staged.</summary>
    Staged = 100000001,

    /// <summary>The validation report is written and the batch passed.</summary>
    Validated = 100000002,

    /// <summary>An approver accepted the report and the mapping version (FR-03).</summary>
    Approved = 100000003,

    /// <summary>The load is running.</summary>
    Loading = 100000004,

    /// <summary>The load finished.</summary>
    Loaded = 100000005,

    /// <summary>The loaded counts were verified.</summary>
    Verified = 100000006,

    /// <summary>The batch is released to the customer.</summary>
    Released = 100000007,

    /// <summary>A stage failed; <c>sprk_failurecode</c> holds the stable code.</summary>
    Failed = 100000008,

    /// <summary>The batch was rolled back.</summary>
    RolledBack = 100000009,

    /// <summary>
    /// The baseline pass runs between Verified and Released (D-ON-23, task 011 amendment): it reports how many rows were baselined and
    /// how many will raise, and waits for a person to confirm those counts. Appended: 100000000 to 100000009 keep their values.
    /// </summary>
    Baselining = 100000010,
}

/// <summary>Conversions between <see cref="ImportBatchStatus"/> and the stored option value.</summary>
public static class ImportBatchStatuses
{
    /// <summary>
    /// The status the stored option value <paramref name="optionValue"/> names, or false when it names none (null, or a value
    /// outside 100000000 to 100000010). A caller treats false as a refusal, never as Draft.
    /// </summary>
    public static bool TryFromOptionValue(int? optionValue, out ImportBatchStatus status)
    {
        if (optionValue is { } value && Enum.IsDefined(typeof(ImportBatchStatus), value))
        {
            status = (ImportBatchStatus)value;
            return true;
        }

        status = default;
        return false;
    }
}
