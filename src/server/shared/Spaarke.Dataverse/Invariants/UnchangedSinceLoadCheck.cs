using Microsoft.Xrm.Sdk;

namespace Spaarke.Dataverse.Invariants;

/// <summary>
/// A load never overwrites what somebody else changed (spaarke-data-onboarding-r1 task 015 slice 4e; uac-r2, 2026-12-23): a stored row
/// is updated only when the loading identity was the last to change it, for itself and nobody else.
/// </summary>
/// <remarks>
/// <para><b>Every Update, every table</b>, not only one that names the filing: an Update that left the filing out would make the
/// loading identity the last to change the row, and hide the person's change from the next load.</para>
/// <para><b>What it reads.</b> The stored <c>modifiedby</c> is <see cref="InvariantWriteContext.LoadingIdentityId"/>, and the stored
/// <c>modifiedonbehalfby</c> was read and is empty.</para>
/// <para><b>A refused row goes to a person.</b> No later pass takes it.</para>
/// </remarks>
public sealed class UnchangedSinceLoadCheck : IRowCheck
{
    /// <summary>The invariant's name.</summary>
    public const string InvariantName = "UnchangedSinceLoad";

    /// <summary>Its position among a table's checks.</summary>
    public const int Order = 207;

    /// <summary>Somebody other than the loading identity changed the stored row.</summary>
    public const string ChangedCode = "invariant.update.changed_since_load";

    /// <summary>Who changed the stored row last could not be told.</summary>
    public const string UndecidedCode = "invariant.update.changed_since_load_undecided";

    private const string ModifiedBy = "modifiedby";

    private const string ModifiedOnBehalfBy = "modifiedonbehalfby";

    /// <inheritdoc />
    public string Name => InvariantName;

    /// <inheritdoc />
    public CheckResult Check(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(context);
        return row.Operation.Kind == InvariantOperationKind.Create
            ? CheckResult.Accept
            : OwnerJudgment.DefiniteFirst(ChangedCode, [ByIdentity(row.Operation, context), OnBehalf(row.Operation)]);
    }

    private static CheckResult ByIdentity(InvariantOperation operation, InvariantWriteContext context)
    {
        var stored = operation.ReadStored(ModifiedBy);
        if (stored.State == StoredValueState.Unread)
        {
            return Undecided(ModifiedBy, $"the stored value of '{ModifiedBy}' was not read");
        }

        if (context.LoadingIdentityId is not { } identity || identity == Guid.Empty)
        {
            return Undecided(ModifiedBy, "the load did not say which identity writes it");
        }

        return stored.Value is EntityReference by
               && string.Equals(by.LogicalName, "systemuser", StringComparison.OrdinalIgnoreCase)
               && by.Id == identity
            ? CheckResult.Accept
            : Changed(ModifiedBy);
    }

    private static CheckResult OnBehalf(InvariantOperation operation) => operation.ReadStored(ModifiedOnBehalfBy).State switch
    {
        StoredValueState.KnownEmpty => CheckResult.Accept,
        StoredValueState.Known => Changed(ModifiedOnBehalfBy),
        _ => Undecided(ModifiedOnBehalfBy, $"the stored value of '{ModifiedOnBehalfBy}' was not read"),
    };

    private static CheckResult Changed(string column) =>
        CheckResult.Reject(ChangedCode, column,
            "Somebody has changed this record since it was loaded, so the load leaves it as it is. A person decides what to do with the row; "
            + "no later pass takes it.");

    private static CheckResult Undecided(string column, string why) =>
        CheckResult.Reject(UndecidedCode, column,
            $"Whether somebody has changed this record since it was loaded could not be told: {why}. It is not written; load the row again "
            + "when it can be told.");
}
