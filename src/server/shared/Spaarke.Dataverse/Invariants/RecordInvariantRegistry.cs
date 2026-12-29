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
/// for it and it is not closed (below), and <see cref="RecordTableAdmission.Unregistered"/> otherwise. The bulk path admits only registered tables (contract
/// §2.4). The other refusals (<see cref="RecordTableAdmission.NotARecordTable"/>,
/// <see cref="RecordTableAdmission.GenericCreateRefused"/>) are the BFF registry's answers for its single path, and this
/// registry never registers such a table.</para>
/// <para><b>Closed until the rules are complete.</b> Having an entry is not proof that every §4 row a table needs is registered,
/// so a table in <see cref="RecordInvariants.ClosedToLoads"/> or <see cref="RecordInvariants.IpTablesClosedToLoads"/> answers <see cref="RecordTableAdmission.RulesIncomplete"/>, whatever
/// entries this registry was built from. A table leaves that set in the change that registers its last required row,
/// and none before slice 4d-4; a test names the rows each still needs.</para>
/// <para><b>Order.</b> Derivations run first, by <see cref="InvariantEntry.Order"/>; then checks, by order (contract §2.3:
/// the <c>RecordCreationService</c> order). A check sees the row with the derived values applied. A derivation may not change a
/// column an earlier derivation set to a different value (<see cref="DerivationConflictCode"/>).</para>
/// <para><b>Facts.</b> Each invariant's <see cref="IRowInvariant.FactsNeeded"/> is asked once per row, on the row as supplied
/// (before derivations). The keys are grouped by kind and given to the ONE loader of that kind. A kind with no loader stays
/// NotLoaded, so an invariant that reads it must reject as undecided. A loader that throws ends the call: the writer's ledger
/// makes the chunk resumable, and no row is decided on a partial load.</para>
/// <para><b>Fail closed.</b> An invariant that throws rejects its row with <see cref="FaultCode"/>; the row is never passed.</para>
/// <para><b>Lasting or not.</b> A decision is as lasting as the result it comes from. Of the registry's own refusals only one is lasting,
/// a key of the row itself that is not canonical: a fault, an entity the writer built wrongly and a key a derivation proposed are not
/// the source row's doing.</para>
/// <para><b>Row shape.</b> Before any fact is asked for, a row is refused when its entity targets another table
/// (<see cref="TableMismatchCode"/>; trimmed, any case), carries related entities (a deep insert the invariants never see,
/// <see cref="RelatedEntitiesRefusedCode"/>), carries key attributes (<see cref="KeyAttributesRefusedCode"/>; the writer
/// resolves the operation by its keyed read, never by an alternate-key upsert) or carries a key that is not a canonical logical
/// name (<see cref="NonCanonicalColumnCode"/>, uac-r2 pass 3: <c>OwnerId</c>, <c>" ownerid "</c>, <c>ownerid@odata.bind</c>,
/// <c>_ownerid_value</c>). Such a row is judged by no invariant.</para>
/// <para><b>Row 1's columns (uac-r2 pass 2, F1).</b> Before any derivation runs, the registry computes the columns contract row
/// 1 judges (<see cref="InvariantRow.JudgedColumns"/>, <see cref="ServerOwnedColumnsCheck.JudgedColumnsOf"/>): the writer's
/// declaration (<see cref="InvariantRow.SuppliedColumns"/>) UNION every key of the row as handed in, trimmed, in any case. The
/// declaration never narrows it. The one exemption is the Create seam's <c>ownerid</c> bind (the ordinal key, and no other key
/// naming the owner), and only when the declaration is present and names no form of <c>ownerid</c>; an undeclared Create's bind is judged and refused (fail closed), and an Update
/// has no exemption. The checks see that set on the row; the writer's declaration is passed through unchanged.</para>
/// <para><b>Derived keys (uac-r2 pass 2, item 2 and conditions a and c).</b> After the derivations and before any check, every
/// key a derivation proposed is judged. A key that is not canonical is refused first (<see cref="NonCanonicalColumnCode"/>,
/// uac-r2 pass 3). A key in <see cref="RecordColumnSets.NeverDerivedColumns"/> is refused
/// (<see cref="DerivedHardColumnCode"/>) whoever declares it, and so is one in <see cref="RecordColumnSets.SearchIndexColumns"/>
/// (row 9's code, <see cref="SearchIndexColumnsCheck.ServerOnlyCode"/>; slice 4d-1). Any other key the table's row-1 rule calls server-owned
/// (<see cref="ServerOwnedColumnRule.FirstServerOwnedColumn"/> over <see cref="RecordColumnSets.R1TableColumnPolicies"/>, or
/// <see cref="TableColumnPolicy.None"/> for a table with no R1 policy; the autonumber column included) is refused with the rule's
/// code and column, unless EVERY derivation registered for this table that proposed it declares it
/// (<see cref="IRowDerivation.DerivesServerOwnedColumns"/>). Only this table's derivations run, so a declaration registered for
/// another table never covers a key here.</para>
/// <para><b>Derived keys and row 2 (slice 4d-1).</b> The checks judge the source's columns only, so a derived key is also asked of
/// row 2's rule here, with row 2's own inputs (<see cref="AccessColumnsCheck"/>): a key any arm of <see cref="AppOnlyColumnRule"/>
/// refuses is refused with that arm's code and column, under the same exemption (every proposer declares it). The
/// <see cref="AppOnlyColumnArm.Undecided"/> and <see cref="AppOnlyColumnArm.Malformed"/> arms are never exempt. A table with no R1
/// policy has no access-column entry, so row 2's rule cannot decide there and every derived key is refused as undecided (fail
/// closed); the row-1 arm answers first, as before. A proposer whose declaration is null or holds a name that is not canonical
/// faults the row (<see cref="FaultCode"/>).</para>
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

    /// <summary>
    /// The refusal when a derivation proposes a column of <see cref="RecordColumnSets.NeverDerivedColumns"/>, which no declaration
    /// can cover (uac-r2 pass 2 condition a).
    /// </summary>
    public const string DerivedHardColumnCode = "invariant.registry.derived_hard_column";

    /// <summary>
    /// The refusal when a row key, or a key a derivation proposed, is not a canonical logical name: it is not equal (ordinal) to
    /// its own <see cref="ServerOwnedColumnRule.NormalizeColumn"/>, trimmed (uac-r2 pass 3, F2). The SDK carries only lowercase
    /// logical names, so a real row never has one; a bind form, a read form, a space or another case is refused, with the key.
    /// </summary>
    public const string NonCanonicalColumnCode = "invariant.registry.non_canonical_column";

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
        // Before the question whether it is registered: an IP table is closed whatever entries this registry was built from.
        if (RecordInvariants.IpTablesClosedToLoads.Contains(tableLogicalName))
        {
            return RecordTableAdmission.RulesIncomplete;
        }

        if (!_byTable.ContainsKey(tableLogicalName))
        {
            return RecordTableAdmission.Unregistered;
        }

        return RecordInvariants.ClosedToLoads.Contains(tableLogicalName)
            ? RecordTableAdmission.RulesIncomplete
            : RecordTableAdmission.Admitted;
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
                    : Decide(tableLogicalName, entries, rows[i], context, snapshot);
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

        if (entity.Attributes.Keys.FirstOrDefault(key => !IsCanonical(key)) is { } nonCanonical)
        {
            return InvariantRowDecision.Reject(
                NonCanonicalColumnCode,
                nonCanonical,
                $"The row's key '{nonCanonical}' is not a canonical logical name ('{Canonical(nonCanonical)}'); the SDK carries only lowercase logical names.",
                isLasting: true);
        }

        return null;
    }

    /// <summary>A key's canonical logical name: <see cref="ServerOwnedColumnRule.NormalizeColumn"/>, trimmed.</summary>
    private static string Canonical(string? key) => ServerOwnedColumnRule.NormalizeColumn(key!).Trim();

    /// <summary>Whether <paramref name="key"/> is its own canonical logical name (ordinal).</summary>
    private static bool IsCanonical(string? key) => string.Equals(key, Canonical(key), StringComparison.Ordinal);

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

    /// <summary>The decision, with what the field mapping came to beside it (<see cref="InvariantRowDecision.Fill"/>).</summary>
    private static InvariantRowDecision Decide(
        string table,
        IReadOnlyList<InvariantEntry> entries,
        InvariantRow supplied,
        InvariantWriteContext context,
        IReferenceSnapshot snapshot)
    {
        var decision = Decide(table, entries, supplied, context, snapshot, out var fill);
        return fill is null ? decision : decision with { Fill = fill };
    }

    private static InvariantRowDecision Decide(
        string table,
        IReadOnlyList<InvariantEntry> entries,
        InvariantRow supplied,
        InvariantWriteContext context,
        IReferenceSnapshot snapshot,
        out FilingParentFill? fill)
    {
        fill = null;

        // Row 1's columns are computed here, before the loop, from the row as handed in (uac-r2 pass 2, F1): the declaration
        // UNION the row's keys, never the working copy, so a value a derivation proposes is not taken for the source's. The
        // writer's declaration itself is passed through unchanged.
        var working = Copy(supplied.Row);
        var derived = new Dictionary<string, object?>(StringComparer.Ordinal);
        var proposers = new Dictionary<string, List<IRowDerivation>>(StringComparer.Ordinal);
        var row = supplied with { Row = working, JudgedColumns = ServerOwnedColumnsCheck.JudgedColumnsOf(supplied), HandedIn = supplied.Row };

        // 1. Every derivation, in order.
        foreach (var entry in entries.Where(e => e.Kind == InvariantKind.Derivation))
        {
            var derivation = (IRowDerivation)entry.Invariant;
            try
            {
                var result = derivation.Derive(row, context, snapshot);
                fill = result.Fill ?? fill;
                if (result.IsRejected)
                {
                    return InvariantRowDecision.Reject(result.Code!, result.Column, result.Reason ?? string.Empty, result.IsLasting);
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
                    // A raise is conditional: the checks see its level, the decision keeps the condition.
                    working[column] = value is RaisedAccessPermission raised ? raised.ForChecks() : value;
                    if (!proposers.TryGetValue(column, out var by))
                    {
                        proposers[column] = by = [];
                    }

                    by.Add(derivation);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return Fault(entry.Invariant.Name, ex);
            }
        }

        // 2. Every derived key, against the table's row-1 rule and the proposers' declarations.
        try
        {
            if (DerivedKeyRefusal(table, proposers) is { } refused)
            {
                return refused;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Fault("derived-key judgment", ex);
        }

        // 3. Every check, in order, on the derived row.
        foreach (var entry in entries.Where(e => e.Kind == InvariantKind.Check))
        {
            try
            {
                var result = ((IRowCheck)entry.Invariant).Check(row, context, snapshot);
                if (!result.IsAccepted)
                {
                    return InvariantRowDecision.Reject(
                        result.Code!, result.Column, result.Reason ?? string.Empty, result.IsLasting, result.Details);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return Fault(entry.Invariant.Name, ex);
            }
        }

        return InvariantRowDecision.Accept(derived.ToFrozenDictionary(StringComparer.Ordinal));
    }

    private static InvariantRowDecision Fault(string name, Exception ex) =>
        InvariantRowDecision.Reject(FaultCode, null, $"'{name}' failed ({ex.GetType().Name}); the row is not passed.");

    /// <summary>The code this registry would refuse a row of <paramref name="table"/> with if <paramref name="derivation"/> proposed
    /// <paramref name="column"/>; null when it may. A derivation whose columns come from configuration asks it, so that one bad column
    /// costs that column and not the row.</summary>
    internal static string? RefusalOfProposing(IRowDerivation derivation, string table, string column) =>
        DerivedKeyRefusal(table, new Dictionary<string, List<IRowDerivation>> { [column] = [derivation] })?.Code;

    /// <summary>
    /// The refusal of the first derived key, in ordinal order, that no derivation may propose: first any key that is not
    /// canonical (<see cref="NonCanonicalColumnCode"/>); then, whatever is declared, one in
    /// <see cref="RecordColumnSets.NeverDerivedColumns"/> (<see cref="DerivedHardColumnCode"/>) or in
    /// <see cref="RecordColumnSets.SearchIndexColumns"/> (<see cref="SearchIndexColumnsCheck.ServerOnlyCode"/>); then one the
    /// table's row-1 rule, or its row-2 rule (<see cref="AccessColumnsCheck.FirstRefusal"/>), refuses that some derivation proposed
    /// without declaring it (the rule's code and column). Row 2's undecided and malformed arms refuse whatever is declared. Last, a
    /// column of <see cref="RecordColumnSupply"/> from a derivation not named for it (<see cref="ColumnSupplyCheck.NotFromDerivationCode"/>).
    /// Null when every derived key may stand. A declaration that cannot be read, or that names a column that is not canonical,
    /// throws, which faults the row (fail closed).
    /// </summary>
    private static InvariantRowDecision? DerivedKeyRefusal(string table, IReadOnlyDictionary<string, List<IRowDerivation>> proposers)
    {
        if (proposers.Count == 0)
        {
            return null;
        }

        // A derived key that is not canonical is refused before any other derived-key check (uac-r2 pass 3, F2).
        if (proposers.Keys.Order(StringComparer.Ordinal).FirstOrDefault(key => !IsCanonical(key)) is { } nonCanonical)
        {
            return InvariantRowDecision.Reject(
                NonCanonicalColumnCode,
                nonCanonical,
                $"A derivation proposed '{nonCanonical}', which is not a canonical logical name ('{ShownColumnName.Of(Canonical(nonCanonical))}').");
        }

        var policy = RecordColumnSets.R1TableColumnPolicies.TryGetValue(table.Trim(), out var r1) ? r1 : TableColumnPolicy.None;
        var rowTwo = new AccessColumnsCheck(table.Trim(), policy);
        foreach (var column in proposers.Keys.Order(StringComparer.Ordinal))
        {
            var normalized = Canonical(column);
            if (RecordColumnSets.NeverDerivedColumns.Contains(normalized))
            {
                return InvariantRowDecision.Reject(
                    DerivedHardColumnCode,
                    normalized,
                    $"A derivation proposed '{normalized}', which no derivation may set on the bulk path, whatever it declares.");
            }

            if (RecordColumnSets.SearchIndexColumns.Contains(normalized))
            {
                return InvariantRowDecision.Reject(
                    SearchIndexColumnsCheck.ServerOnlyCode,
                    normalized,
                    $"A derivation proposed '{normalized}', which only Spaarke's indexing sets, whatever it declares.");
            }

            // Every proposer is asked, not only until the first that does not declare the column, so a bad declaration always faults.
            var undeclared = proposers[column].Where(d => !Declares(d, normalized)).ToList();

            // The key as proposed and its normalised form, so a bind or read form of a server-owned column is judged as the column.
            if (undeclared.Count > 0
                && ServerOwnedColumnRule.FirstServerOwnedColumn(table, policy, [column, normalized], numberAllowed: false) is { } hit)
            {
                return InvariantRowDecision.Reject(
                    hit.Code,
                    hit.Column,
                    $"'{undeclared[0].Name}' proposed '{hit.Column}', a column Spaarke sets on a {table} ({hit.Reason}), and does not declare it.");
            }

            // Row 2's rule, with row 2's inputs. An undecided or malformed answer is about the rule or the key, not about who writes
            // the column, so no declaration exempts it.
            if (rowTwo.FirstRefusal([column]) is not { } appOnly)
            {
                continue;
            }

            if (appOnly.Arm is AppOnlyColumnArm.Undecided or AppOnlyColumnArm.Malformed)
            {
                return InvariantRowDecision.Reject(
                    appOnly.Code,
                    appOnly.Column,
                    $"Spaarke could not judge the column '{appOnly.Column}' a derivation proposed on a {table}, so the row is not written.");
            }

            if (undeclared.Count > 0)
            {
                return InvariantRowDecision.Reject(
                    appOnly.Code,
                    appOnly.Column,
                    $"'{undeclared[0].Name}' proposed '{appOnly.Column}', a column only Spaarke's own writers set on a {table}, and does not declare it.");
            }
        }

        // Last, whatever is declared: a column that decides who sees a record is set only by the derivation named for it.
        foreach (var column in proposers.Keys.Order(StringComparer.Ordinal))
        {
            if (RecordColumnSupply.For(table.Trim(), column) is { } suppliers
                && proposers[column].FirstOrDefault(d => !suppliers.Derivations.Contains(d.Name)) is { } unnamed)
            {
                return InvariantRowDecision.Reject(
                    ColumnSupplyCheck.NotFromDerivationCode,
                    column,
                    $"'{unnamed.Name}' proposed '{column}' of a {table}, which that derivation may not set, whatever it declares.");
            }
        }

        return null;
    }

    /// <summary>Whether <paramref name="derivation"/> declares <paramref name="column"/>, a canonical logical name (ordinal).</summary>
    /// <exception cref="InvalidOperationException">Its declaration is null, or any member is not a canonical logical name (another
    /// case, padding, a bind or read form, a blank): a coding error, so the row faults instead of the name being mended.</exception>
    private static bool Declares(IRowDerivation derivation, string column)
    {
        var declared = derivation.DerivesServerOwnedColumns ?? throw new InvalidOperationException(
            $"'{derivation.Name}' declares no set of server-owned columns (null).");
        if (declared.Any(name => !ServerOwnedColumnRule.TryNormalizeWellFormedColumn(name, out var canonical)
                                 || !string.Equals(name, canonical, StringComparison.Ordinal)))
        {
            throw new InvalidOperationException($"'{derivation.Name}' declares a column that is not a canonical logical name.");
        }

        return declared.Any(name => string.Equals(name, column, StringComparison.Ordinal));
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
