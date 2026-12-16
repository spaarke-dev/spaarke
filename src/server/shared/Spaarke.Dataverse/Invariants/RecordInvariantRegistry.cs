using System.Collections.Frozen;
using Microsoft.Xrm.Sdk;

namespace Spaarke.Dataverse.Invariants;

/// <summary>
/// The code invariant registry (spaarke-data-onboarding-r1 task 015, contract §2; ADR-002 WP-7 as amended 2026-12-10): it
/// judges a chunk of rows for one table by running the registered derivations, then the registered checks, over a
/// reference snapshot loaded once for the chunk. Pure apart from the fact loads: every invariant is a function of the row,
/// the write context and the snapshot.
/// </summary>
/// <remarks>
/// <para><b>Admission.</b> A table is <see cref="RecordTableAdmission.Admitted"/> when at least one invariant is registered
/// for it and <see cref="RecordTableAdmission.Unregistered"/> otherwise. The bulk path admits only registered tables (contract
/// §2.4). The other refusals (<see cref="RecordTableAdmission.NotARecordTable"/>,
/// <see cref="RecordTableAdmission.GenericCreateRefused"/>) are the BFF registry's answers for its single path, and this
/// registry never registers such a table.</para>
/// <para><b>Order.</b> Derivations run first, by <see cref="InvariantEntry.Order"/>; then checks, by order (contract §2.3:
/// the <c>RecordCreationService</c> order). A check sees the row with the derived values applied. A derivation may not change a
/// column an earlier derivation set to a different value (<see cref="DerivationConflictCode"/>).</para>
/// <para><b>Facts.</b> Each invariant's <see cref="IRowInvariant.FactsNeeded"/> is asked once per row, on the row as supplied
/// (before derivations). The keys are grouped by kind and given to the ONE loader of that kind. A kind with no loader stays
/// NotLoaded, so an invariant that reads it must reject as undecided. A loader that throws ends the call: the writer's ledger
/// makes the chunk resumable, and no row is decided on a partial load.</para>
/// <para><b>Fail closed.</b> An invariant that throws rejects its row with <see cref="FaultCode"/>; the row is never passed.</para>
/// <para><b>Row shape.</b> Before any fact is asked for, a row is refused when its entity targets another table
/// (<see cref="TableMismatchCode"/>; trimmed, any case), carries related entities (a deep insert the invariants never see,
/// <see cref="RelatedEntitiesRefusedCode"/>) or carries key attributes (<see cref="KeyAttributesRefusedCode"/>; the writer
/// resolves the operation by its keyed read, never by an alternate-key upsert). Such a row is judged by no invariant.</para>
/// <para><b>Source columns.</b> <see cref="InvariantRow.SuppliedColumns"/> is the caller's declaration of the columns the source
/// supplied, computed by the writer before it binds the owner; the registry uses it as given. Only when it is null does the
/// registry compute it, from every key of the row as handed in (before derivations, in any case), so an undeclared Create's
/// <c>ownerid</c> bind is judged as the source's and refused (fail closed).</para>
/// <para><b>Immutable results.</b> The decision list and each decision's derived values cannot be cast back and changed.</para>
/// </remarks>
public sealed class RecordInvariantRegistry : IRecordInvariantRegistry
{
    /// <summary>The refusal when an invariant throws while judging a row.</summary>
    public const string FaultCode = "invariant.registry.fault";

    /// <summary>The refusal when two derivations set one column to different values.</summary>
    public const string DerivationConflictCode = "invariant.registry.derivation_conflict";

    /// <summary>The refusal when a row's entity targets a table other than the one being evaluated.</summary>
    public const string TableMismatchCode = "invariant.registry.table_mismatch";

    /// <summary>The refusal when a row's entity carries related entities (a deep insert).</summary>
    public const string RelatedEntitiesRefusedCode = "invariant.registry.related_entities_refused";

    /// <summary>The refusal when a row's entity carries key attributes (an alternate-key target).</summary>
    public const string KeyAttributesRefusedCode = "invariant.registry.key_attributes_refused";

    private readonly IReadOnlyDictionary<string, IReadOnlyList<InvariantEntry>> _byTable;
    private readonly IReadOnlyDictionary<ReferenceFactKind, IReferenceFactLoader> _loaders;

    /// <summary>Builds the registry from its entries and fact loaders.</summary>
    /// <exception cref="ArgumentException">Two entries share a table and order, or two loaders share a kind.</exception>
    public RecordInvariantRegistry(IEnumerable<InvariantEntry> entries, IEnumerable<IReferenceFactLoader> loaders)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(loaders);

        var byTable = new Dictionary<string, List<InvariantEntry>>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            ArgumentNullException.ThrowIfNull(entry);
            if (!byTable.TryGetValue(entry.TableLogicalName, out var list))
            {
                byTable[entry.TableLogicalName] = list = [];
            }

            if (list.Any(e => e.Kind == entry.Kind && e.Order == entry.Order))
            {
                throw new ArgumentException(
                    $"Two {entry.Kind} entries for '{entry.TableLogicalName}' share order {entry.Order}; the run order would be ambiguous.",
                    nameof(entries));
            }

            list.Add(entry);
        }

        _byTable = byTable.ToDictionary(
            pair => pair.Key,
            pair => (IReadOnlyList<InvariantEntry>)pair.Value
                .OrderBy(e => e.Kind == InvariantKind.Derivation ? 0 : 1)
                .ThenBy(e => e.Order)
                .ToList(),
            StringComparer.OrdinalIgnoreCase);

        var byKind = new Dictionary<ReferenceFactKind, IReferenceFactLoader>();
        foreach (var loader in loaders)
        {
            ArgumentNullException.ThrowIfNull(loader);
            if (!byKind.TryAdd(loader.Kind, loader))
            {
                throw new ArgumentException(
                    $"Two loaders fill the fact kind '{loader.Kind.Name}'; one loader per kind merges its sources.",
                    nameof(loaders));
            }
        }

        _loaders = byKind;
    }

    /// <inheritdoc />
    public RecordTableAdmission GetTableAdmission(string tableLogicalName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tableLogicalName);
        return _byTable.ContainsKey(tableLogicalName) ? RecordTableAdmission.Admitted : RecordTableAdmission.Unregistered;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<InvariantRowDecision>> EvaluateAsync(
        string tableLogicalName,
        IReadOnlyList<InvariantRow> rows,
        InvariantWriteContext context,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tableLogicalName);
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(context);

        if (!_byTable.TryGetValue(tableLogicalName, out var entries))
        {
            throw new InvalidOperationException(
                $"'{tableLogicalName}' has no registered invariants; ask GetTableAdmission before evaluating.");
        }

        var shapeRefusals = new Dictionary<int, InvariantRowDecision>();
        for (var i = 0; i < rows.Count; i++)
        {
            ArgumentNullException.ThrowIfNull(rows[i]);
            if (ShapeRefusal(tableLogicalName, rows[i]) is { } refusal)
            {
                shapeRefusals[i] = refusal;
            }
        }

        var factFaults = new Dictionary<int, string>();
        var snapshot = await LoadFactsAsync(entries, rows, shapeRefusals, context, factFaults, ct).ConfigureAwait(false);

        var decisions = new InvariantRowDecision[rows.Count];
        for (var i = 0; i < rows.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            decisions[i] = shapeRefusals.TryGetValue(i, out var refused)
                ? refused
                : factFaults.TryGetValue(i, out var faulted)
                    ? InvariantRowDecision.Reject(FaultCode, null, $"'{faulted}' failed while naming the facts it needs.")
                    : Decide(entries, rows[i], context, snapshot);
        }

        return Array.AsReadOnly(decisions);
    }

    /// <summary>The refusal of a row whose entity is not a plain target of <paramref name="table"/>, or null.</summary>
    private static InvariantRowDecision? ShapeRefusal(string table, InvariantRow row)
    {
        var entity = row.Row;
        if (!string.Equals(entity.LogicalName?.Trim(), table.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return InvariantRowDecision.Reject(
                TableMismatchCode, null, $"The row targets '{entity.LogicalName}', not '{table}'; a chunk is one table's rows.");
        }

        if (entity.RelatedEntities.Count > 0)
        {
            return InvariantRowDecision.Reject(
                RelatedEntitiesRefusedCode, null, "The row carries related entities; a deep insert is not judged, so it is not written.");
        }

        if (entity.KeyAttributes.Count > 0)
        {
            return InvariantRowDecision.Reject(
                KeyAttributesRefusedCode, null, "The row carries key attributes; the writer targets a row by its keyed read, never by an alternate key.");
        }

        return null;
    }

    private async Task<IReferenceSnapshot> LoadFactsAsync(
        IReadOnlyList<InvariantEntry> entries,
        IReadOnlyList<InvariantRow> rows,
        IReadOnlyDictionary<int, InvariantRowDecision> shapeRefusals,
        InvariantWriteContext context,
        Dictionary<int, string> factFaults,
        CancellationToken ct)
    {
        var keysByKind = new Dictionary<ReferenceFactKind, List<object>>();
        for (var i = 0; i < rows.Count; i++)
        {
            if (shapeRefusals.ContainsKey(i))
            {
                // Refused on its shape: no invariant asks a fact for it.
                continue;
            }

            foreach (var entry in entries)
            {
                IEnumerable<ReferenceFactRequest> requests;
                try
                {
                    requests = entry.Invariant.FactsNeeded(rows[i], context).ToList();
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    factFaults.TryAdd(i, entry.Invariant.Name);
                    continue;
                }

                foreach (var request in requests)
                {
                    if (!keysByKind.TryGetValue(request.Kind, out var keys))
                    {
                        keysByKind[request.Kind] = keys = [];
                    }

                    keys.Add(request.Key);
                }
            }
        }

        if (keysByKind.Count == 0)
        {
            return ReferenceSnapshot.Empty;
        }

        var builder = new ReferenceSnapshot.Builder();
        foreach (var (kind, keys) in keysByKind)
        {
            // A kind with no loader stays NotLoaded: an invariant that reads it rejects as undecided (contract §2).
            if (_loaders.TryGetValue(kind, out var loader))
            {
                await loader.LoadIntoAsync(keys, context, builder, ct).ConfigureAwait(false);
            }
        }

        return builder.Build();
    }

    private static InvariantRowDecision Decide(
        IReadOnlyList<InvariantEntry> entries, InvariantRow supplied, InvariantWriteContext context, IReferenceSnapshot snapshot)
    {
        // The caller's declaration of the source's columns is used as given. Only when it is null is it computed, here, before
        // the loop: from every key of the row as handed in (the writer's own binds included: fail closed), never from the
        // working copy, so a value a derivation proposes is not taken for the source's.
        var suppliedColumns = supplied.SuppliedColumns
                              ?? supplied.Row.Attributes.Keys.ToFrozenSet(StringComparer.OrdinalIgnoreCase);
        var working = Copy(supplied.Row);
        var derived = new Dictionary<string, object?>(StringComparer.Ordinal);
        var row = supplied with { Row = working, SuppliedColumns = suppliedColumns };

        foreach (var entry in entries)
        {
            try
            {
                if (entry.Invariant is IRowDerivation derivation)
                {
                    var result = derivation.Derive(row, context, snapshot);
                    if (result.IsRejected)
                    {
                        return InvariantRowDecision.Reject(result.Code!, result.Column, result.Reason ?? string.Empty);
                    }

                    foreach (var (column, value) in result.Proposed)
                    {
                        if (derived.TryGetValue(column, out var earlier) && !Equals(earlier, value))
                        {
                            return InvariantRowDecision.Reject(
                                DerivationConflictCode,
                                column,
                                $"'{entry.Invariant.Name}' sets '{column}' to a value an earlier derivation did not.");
                        }

                        derived[column] = value;
                        working[column] = value;
                    }
                }
                else if (entry.Invariant is IRowCheck check)
                {
                    var result = check.Check(row, context, snapshot);
                    if (!result.IsAccepted)
                    {
                        return InvariantRowDecision.Reject(result.Code!, result.Column, result.Reason ?? string.Empty);
                    }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return InvariantRowDecision.Reject(
                    FaultCode, null, $"'{entry.Invariant.Name}' failed ({ex.GetType().Name}); the row is not passed.");
            }
        }

        return InvariantRowDecision.Accept(derived.ToFrozenDictionary(StringComparer.Ordinal));
    }

    private static Entity Copy(Entity source)
    {
        var copy = new Entity(source.LogicalName, source.Id);
        foreach (var attribute in source.Attributes)
        {
            copy[attribute.Key] = attribute.Value;
        }

        foreach (var key in source.KeyAttributes)
        {
            copy.KeyAttributes[key.Key] = key.Value;
        }

        return copy;
    }
}
