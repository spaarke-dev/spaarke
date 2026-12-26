using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Invariants;

namespace Spaarke.Dataverse.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 029a (DEF-24; design-4043 §8 condition 2): the numbering plan as a registry derivation. A row that names
/// its number (an import's legacy number: FR-15 "imports keep legacy numbers") gets its key copy <c>sprk_referencenumbernorm</c>; a
/// row that names none gets the pattern's next number when the host loaded the sequence fact, and is refused
/// <see cref="IpRefusalCodes.NumberUndecided"/> otherwise. It never changes a number the row holds. Pure; the decision is
/// <see cref="IpNumbering.Plan"/>, the one the BFF's allocator runs.
/// </summary>
public sealed class IpReferenceNumberDerivation : IRowDerivation
{
    /// <summary>The registration name (onboarding task 070 and the parity corpus key on it).</summary>
    public const string RegistrationName = "IP-reference-number";

    /// <summary>The one instance (stateless).</summary>
    public static IpReferenceNumberDerivation Instance { get; } = new();

    private IpReferenceNumberDerivation()
    {
    }

    /// <inheritdoc />
    public string Name => RegistrationName;

    /// <summary>Exactly the columns <see cref="Derive"/> proposes: the number and its key copy. Both are writer-only
    /// (<c>RecordTableRules.Ip</c>), so the registry accepts them from this derivation and from no other.</summary>
    public IReadOnlySet<string> DerivesServerOwnedColumns { get; } =
        System.Collections.Frozen.FrozenSet.ToFrozenSet([IpNumbering.NumberColumn, IpNumbering.NormColumn], StringComparer.Ordinal);

    /// <inheritdoc />
    public IEnumerable<ReferenceFactRequest> FactsNeeded(InvariantRow row, InvariantWriteContext context)
    {
        ArgumentNullException.ThrowIfNull(row);
        return IpNumbering.Numbers(row.Row.LogicalName) ? IpNumbering.FactsFor(IpNumberingRowValues.InputOf(row)) : [];
    }

    /// <inheritdoc />
    public DerivationResult Derive(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(refs);
        if (!IpNumbering.Numbers(row.Row.LogicalName))
            return DerivationResult.None;

        switch (IpNumbering.Plan(IpNumberingRowValues.InputOf(row), refs))
        {
            case IpNumberingStep.Named named:
                {
                    var norm = IpNumberPattern.Normalize(named.Number);
                    if (row.GetMergedValue(IpNumbering.NormColumn) is { } supplied)
                    {
                        return string.Equals(supplied as string, norm, StringComparison.Ordinal)
                            ? DerivationResult.None
                            : DerivationResult.Reject(IpRefusalCodes.NumberInvalid, IpNumbering.NormColumn,
                                "The reference number's key copy does not match the reference number.");
                    }

                    return DerivationResult.Propose(new Dictionary<string, object?> { [IpNumbering.NormColumn] = norm });
                }

            case IpNumberingStep.Computed computed:
                {
                    if (!refs.Lookup(IpFacts.SequenceHighest, computed.Scope).TryGetValue(out var highest))
                    {
                        return DerivationResult.Reject(IpRefusalCodes.NumberUndecided, IpNumbering.NumberColumn,
                            $"The reference number could not be computed: the fact '{IpFacts.SequenceHighest.Name}' was not loaded.");
                    }

                    var number = computed.Render(highest.Highest + 1);
                    return DerivationResult.Propose(new Dictionary<string, object?>
                    {
                        [IpNumbering.NumberColumn] = number,
                        [IpNumbering.NormColumn] = IpNumberPattern.Normalize(number),
                    });
                }

            case IpNumberingStep.Refused refused:
                return DerivationResult.Reject(CodeOf(refused.Fault), IpNumbering.NumberColumn,
                    $"The reference number could not be assigned: {refused.Detail}.");

            case IpNumberingStep.Pending pending:
                return DerivationResult.Reject(IpRefusalCodes.NumberUndecided, IpNumbering.NumberColumn,
                    $"The reference number could not be decided: the fact '{pending.Facts[0].Kind.Name}' was not loaded.");

            default:
                return DerivationResult.Reject(IpRefusalCodes.NumberUndecided, IpNumbering.NumberColumn,
                    "The reference number could not be decided.");
        }
    }

    private static string CodeOf(IpNumberingFault fault) => fault switch
    {
        IpNumberingFault.InvalidPayload => IpRefusalCodes.NumberInvalid,
        IpNumberingFault.SettingUnusable => IpRefusalCodes.NumberSettingUnusable,
        IpNumberingFault.FamilyHasNoNumber => IpRefusalCodes.NumberUnavailable,
        _ => IpRefusalCodes.NumberUndecided,
    };
}

/// <summary>
/// spaarke-ip-module-r1 task 029a (DEF-24; design-4043 §8 condition 2, contract DEF-18): a number the row names must not be held by
/// another row of its table (<see cref="IpRefusalCodes.NumberCollision"/>), over the held-number fact the host loaded. The fact is
/// keyed on the SUPPLIED number's key copy (contract §2.2: facts load before derivations), with the normaliser the derivation uses.
/// A row that names no number is accepted (the BFF's allocator settles a computed number against the key). The alternate key stays
/// the write-time backstop.
/// </summary>
public sealed class IpNumberCollisionCheck : IRowCheck
{
    /// <summary>The registration name.</summary>
    public const string RegistrationName = "IP-number-collision";

    /// <summary>The one instance (stateless).</summary>
    public static IpNumberCollisionCheck Instance { get; } = new();

    private IpNumberCollisionCheck()
    {
    }

    /// <inheritdoc />
    public string Name => RegistrationName;

    /// <inheritdoc />
    public IEnumerable<ReferenceFactRequest> FactsNeeded(InvariantRow row, InvariantWriteContext context)
    {
        ArgumentNullException.ThrowIfNull(row);
        return KeyOf(row) is { } key ? [IpFacts.HeldNumber.For(key)] : [];
    }

    /// <inheritdoc />
    public CheckResult Check(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(refs);
        if (KeyOf(row) is not { } key)
            return CheckResult.Accept;

        return IpNumbering.HolderOf(refs.Lookup(IpFacts.HeldNumber, key), row.Operation.StoredRow?.Id) switch
        {
            IpNumberHolder.Nobody or IpNumberHolder.Self => CheckResult.Accept,
            IpNumberHolder.Other => CheckResult.Reject(IpRefusalCodes.NumberCollision, IpNumbering.NumberColumn,
                "Another row already holds this reference number."),
            _ => CheckResult.Reject(IpRefusalCodes.NumberUndecided, IpNumbering.NumberColumn,
                $"Whether the reference number is held could not be decided: the fact '{IpFacts.HeldNumber.Name}' was not loaded."),
        };
    }

    /// <summary>The held-number key of the number the row names; <c>null</c> when it names none it could keep.</summary>
    private static IpHeldNumberKey? KeyOf(InvariantRow row)
    {
        if (!IpNumbering.Numbers(row.Row.LogicalName) || row.GetMergedValue(IpNumbering.NumberColumn) is not string number)
            return null;
        var norm = IpNumberPattern.Normalize(number);
        return norm.Length == 0 ? null : new IpHeldNumberKey(row.Row.LogicalName, norm);
    }
}

/// <summary>Task 029a: a registry row's values as the numbering cores read them (the merged row: contract §2.1 rev. 4.1).</summary>
public static class IpNumberingRowValues
{
    /// <summary>The numbering input of <paramref name="row"/>: a lookup is its id, a choice or whole number its value.</summary>
    public static IpNumberingInput InputOf(InvariantRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        var number = row.GetMergedValue(IpNumbering.NumberColumn) as string;
        return new IpNumberingInput(
            row.Row.LogicalName,
            NamesNumber: number is not null,
            number,
            WholeNumber(row.GetMergedValue(IpNumbering.IpTypeColumn)),
            Id(row.GetMergedValue(IpNumbering.ClientColumn)),
            Id(row.GetMergedValue(IpNumbering.FamilyColumn)),
            Id(row.GetMergedValue(IpNumbering.OfficeColumn)),
            Id(row.GetMergedValue(IpNumbering.FilingTypeColumn)));
    }

    internal static long? WholeNumber(object? value) => value switch
    {
        OptionSetValue option => option.Value,
        int i => i,
        long l => l,
        _ => null,
    };

    internal static Guid? Id(object? value) => value switch
    {
        EntityReference { Id: var id } when id != Guid.Empty => id,
        Guid id when id != Guid.Empty => id,
        _ => null,
    };

    /// <summary>
    /// Whether the merged row supplies the lookup <paramref name="column"/> with no id to decide on (bound by alternate key, an empty
    /// reference, an empty GUID). That is UNDECIDED, not "no value": a rule that reads the lookup refuses such a row. An absent or null
    /// lookup is not supplied.
    /// </summary>
    internal static bool SuppliedWithoutId(InvariantRow row, string column)
    {
        var value = row.GetMergedValue(column);
        return RowSupply.IsSupplied(value) && Id(value) is null;
    }
}
