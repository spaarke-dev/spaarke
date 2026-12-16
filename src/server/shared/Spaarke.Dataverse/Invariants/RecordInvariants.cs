using System.Collections.Immutable;

namespace Spaarke.Dataverse.Invariants;

/// <summary>
/// The registered invariants of the onboarding R1 tables (spaarke-data-onboarding-r1 task 015, contract §2.4): the entries
/// <see cref="RecordInvariantRegistry"/> runs for the bulk path. Step 4a registers contract row 1
/// (<see cref="ServerOwnedColumnsCheck"/>) for each table in <see cref="RecordColumnSets.R1TableColumnPolicies"/> (six tables;
/// <c>sprk_organization</c> waits for its <c>RecordTableRule</c>, Q-F5); later slices add their rows here.
/// </summary>
/// <remarks>
/// The BFF does not register these: its single path calls each extracted pure function itself (row 1:
/// <c>RecordCreationService.CallerBlockedColumnRefusal</c> calls <see cref="ServerOwnedColumnRule.FirstServerOwnedColumn"/>).
/// No DI registration yet (ADR-010): nothing on master consumes the registry. The onboarding job host registers
/// <c>new RecordInvariantRegistry(RecordInvariants.Entries, loaders)</c> when it lands with the onboarding branch.
/// </remarks>
public static class RecordInvariants
{
    /// <summary>
    /// Every entry, one row-1 check per R1 table. Immutable (uac-r2 condition iv): an <see cref="ImmutableArray{T}"/>, so no
    /// caller can cast it back to a list and add, remove or replace an entry.
    /// </summary>
    public static IReadOnlyList<InvariantEntry> Entries { get; } =
        RecordColumnSets.R1TableColumnPolicies
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => new InvariantEntry(pair.Key, ServerOwnedColumnsCheck.Order, new ServerOwnedColumnsCheck(pair.Key, pair.Value)))
            .ToImmutableArray();
}
