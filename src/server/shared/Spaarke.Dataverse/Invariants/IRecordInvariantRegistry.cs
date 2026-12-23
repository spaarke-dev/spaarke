using System.Collections.Frozen;
using Microsoft.Xrm.Sdk;

namespace Spaarke.Dataverse.Invariants;

/// <summary>
/// The code invariant registry seam (spaarke-data-onboarding-r1; contract <c>notes/invariant-registry-contract.md</c> §2, T1 /
/// D-ON-14): per-table executable checks and fill-only derivations that BOTH the BFF single-record path and the bulk writer run,
/// so each write-path invariant keeps one implementation (ADR-002 WP-1, WP-7 amendment).
/// </summary>
/// <remarks>
/// <para><b>Minimal by design (task 014).</b> This is the seam the bulk writer (<c>Bulk.BulkRecordWriter</c>) calls. Task 015
/// implements it (<c>RecordInvariantRegistry</c>) over the registered <see cref="InvariantEntry"/> list. No pass-through
/// implementation is registered in production code: a caller that has no registry cannot build the writer.</para>
/// <para><b>Chunk-level and async.</b> <see cref="EvaluateAsync"/> takes a whole chunk so an implementation can load the
/// reference facts its pure checks read (<see cref="IReferenceSnapshot"/>, through <see cref="IReferenceFactLoader"/>) in sets,
/// one load per chunk, before it runs any check (design §7.2 "one query per chunk, not per row"). The checks themselves stay
/// pure (<see cref="IRowCheck"/>, <see cref="IRowDerivation"/>).</para>
/// </remarks>
public interface IRecordInvariantRegistry
{
    /// <summary>
    /// Whether the bulk writer may write rows of <paramref name="tableLogicalName"/> at all (contract §2.4, §2.8 "Tables"). The
    /// registry (task 015: <c>RecordInvariantRegistry</c>, here in <c>Spaarke.Dataverse</c>) admits exactly the tables it has
    /// invariants registered for (<c>RecordInvariants.Entries</c>, one per table in <c>RecordColumnSets.R1TableColumnPolicies</c>)
    /// and answers <see cref="RecordTableAdmission.Unregistered"/> for every other. It does not read the BFF's
    /// <c>RecordTableRules.All</c>, which this library cannot reach; a BFF test pins each registered table's policy equal to its
    /// <c>RecordTableRule</c>. The writer refuses every answer but <see cref="RecordTableAdmission.Admitted"/> before any I/O: a
    /// table is never loaded unchecked.
    /// </summary>
    RecordTableAdmission GetTableAdmission(string tableLogicalName);

    /// <summary>
    /// Runs the table's derivations and then its checks over <paramref name="rows"/> (contract §2.3: derivations first, in the
    /// single path's order; checks then see the derived row) and returns exactly one decision per row, in input order.
    /// </summary>
    /// <param name="tableLogicalName">The table every row targets (admitted).</param>
    /// <param name="rows">The rows as the writer will send them (caller columns plus the writer's landing stamps), each with its
    /// operation, resolved by the writer's keyed read BEFORE this call (contract §2.1 rev. 4: never "Upsert"). On a
    /// <see cref="InvariantOperationKind.Create"/> row the writer sets <see cref="InvariantRow.SuppliedColumns"/> to the source's
    /// columns, declared before it binds the owner; left null, the Create seam's own <c>ownerid</c> bind is judged as the
    /// source's and refused (fail closed). A <see cref="InvariantOperationKind.Update"/> row carries the stored row, and its
    /// <see cref="InvariantRow.Row"/> IS the payload, so the declaration is optional there: every payload key is judged
    /// whatever is declared. The Update builder binds no owner, so a payload that holds <c>ownerid</c> is refused (§2.7). Every
    /// row must target <paramref name="tableLogicalName"/> and carry no related entities and no key attributes, or it is
    /// refused. The implementation must not mutate them.</param>
    /// <param name="context">Who is writing and under which approval (contract §2.1 <c>WriteContext</c>).</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>One <see cref="InvariantRowDecision"/> per row. A different count, or a fault, fails the write closed: nothing is
    /// sent.</returns>
    Task<IReadOnlyList<InvariantRowDecision>> EvaluateAsync(
        string tableLogicalName,
        IReadOnlyList<InvariantRow> rows,
        InvariantWriteContext context,
        CancellationToken ct = default);
}

/// <summary>The registry's answer to "may the bulk writer write this table" (contract §2.4, §2.8).</summary>
public enum RecordTableAdmission
{
    /// <summary>The registry has no entry for the table (the writer's <c>TableUnregistered</c> code).</summary>
    Unregistered,

    /// <summary>The table is not in <c>RecordTableRules.All</c> (the writer's <c>TableNotARecordTable</c> code).</summary>
    NotARecordTable,

    /// <summary>The table is <c>GenericCreateRefused</c>: a writer-only table such as Signal or Decision Record (the writer's
    /// <c>TableGenericCreateRefused</c> code).</summary>
    GenericCreateRefused,

    /// <summary>The writer may write the table; every row still goes through <see cref="IRecordInvariantRegistry.EvaluateAsync"/>.</summary>
    Admitted,
}

/// <summary>Contract §2.1 <c>Operation</c>: <c>Create | Update(storedRow)</c>.</summary>
public enum InvariantOperationKind
{
    /// <summary>No stored row holds the landing key.</summary>
    Create,

    /// <summary>A stored row holds the landing key; <see cref="InvariantOperation.StoredRow"/> is it.</summary>
    Update,
}

/// <summary>
/// A row's operation, decided by the writer's keyed read before any derivation or check (contract §2.1 rev. 4).
/// </summary>
public sealed record InvariantOperation
{
    private InvariantOperation(InvariantOperationKind kind, Entity? storedRow)
    {
        Kind = kind;
        StoredRow = storedRow;
    }

    /// <summary>Create or Update.</summary>
    public InvariantOperationKind Kind { get; }

    /// <summary>For <see cref="InvariantOperationKind.Update"/>, the stored row as the keyed read returned it; null for Create.</summary>
    public Entity? StoredRow { get; }

    /// <summary>The row is new.</summary>
    public static InvariantOperation Create { get; } = new(InvariantOperationKind.Create, null);

    /// <summary>The row exists as <paramref name="storedRow"/>.</summary>
    public static InvariantOperation Update(Entity storedRow) =>
        new(InvariantOperationKind.Update, storedRow ?? throw new ArgumentNullException(nameof(storedRow)));
}

/// <summary>One row handed to <see cref="IRecordInvariantRegistry.EvaluateAsync"/>: the target the writer will send, and its operation.</summary>
/// <param name="Row">The target: the Create seam's row (with its <c>ownerid</c> bind) or the Update builder's payload (the builder
/// binds no owner; a payload that carries <c>ownerid</c> is refused by contract row 1).</param>
/// <param name="Operation">Create, or Update with the stored row.</param>
public sealed record InvariantRow(Entity Row, InvariantOperation Operation)
{
    /// <summary>
    /// The columns the SOURCE supplied: the writer's declaration, matched in any case. It is a declaration, not a filter: it
    /// can only ADD columns to what contract row 1 judges (<see cref="JudgedColumns"/>), never hide a key <see cref="Row"/>
    /// carries. Its one other effect is the Create seam's owner bind: on a Create whose declaration names no form of
    /// <c>ownerid</c>, the row key <c>ownerid</c> (ordinal) is taken for the writer's own bind and not judged, provided no OTHER
    /// row key names the owner in any form (<see cref="ServerOwnedColumnsCheck"/>).
    /// <para><b>Who sets it.</b> The bulk writer computes it from the source row BEFORE it binds the owner, so the Create seam's
    /// own <c>ownerid</c> bind is not in it. The registry never changes it. Null means undeclared: on a Create, the
    /// <c>ownerid</c> bind is then judged as the source's and refused (fail closed). On an Update the payload IS
    /// <see cref="Row"/>, so the declaration is optional there and changes nothing.</para>
    /// <para><b>Immutable.</b> A <see cref="FrozenSet{T}"/>. A set in another comparer is copied into
    /// <see cref="StringComparer.OrdinalIgnoreCase"/> on init; one already in that comparer is kept as given.</para>
    /// </summary>
    public FrozenSet<string>? SuppliedColumns
    {
        get => _suppliedColumns;
        init => _suppliedColumns = value is null || ReferenceEquals(value.Comparer, StringComparer.OrdinalIgnoreCase)
            ? value
            : value.ToFrozenSet(StringComparer.OrdinalIgnoreCase);
    }

    private readonly FrozenSet<string>? _suppliedColumns;

    /// <summary>
    /// The columns contract row 1 judges on this row (<see cref="ServerOwnedColumnsCheck"/>), computed by the registry from the
    /// row AS HANDED IN, before any derivation runs (<see cref="ServerOwnedColumnsCheck.JudgedColumnsOf"/>): every declared column
    /// and every key of <see cref="Row"/>, trimmed and matched in any case, less the Create seam's <c>ownerid</c> bind when the
    /// declaration is present and names no form of <c>ownerid</c>, the key is exactly <c>ownerid</c> (ordinal), and no other row
    /// key names the owner in any form. A derived value is never in it: derived keys are judged by
    /// the registry itself, against the deriving invariant's declaration.
    /// <para><b>Registry-owned.</b> Always recomputed by the registry; any value a caller sets is ignored. The registry sets it
    /// on the row it passes to the checks. Null outside the registry; <see cref="ServerOwnedColumnsCheck"/> then computes the
    /// same set itself. A separate property (not a recomputed <see cref="SuppliedColumns"/>), so the declaration a check sees
    /// is still the writer's own and <see cref="InvariantRow"/> stays additive.</para>
    /// </summary>
    public FrozenSet<string>? JudgedColumns { get; internal init; }

    /// <summary>
    /// The value a check judges for <paramref name="column"/>: the <b>merged row</b> (contract §2.1 rev. 4.1, §2.7). A supplied
    /// payload value wins; otherwise, on <see cref="InvariantOperationKind.Update"/>, the stored row's supplied value; otherwise
    /// null. "Supplied" is <see cref="RowSupply.IsSupplied"/>, so a blank payload value never hides a stored one. Every
    /// create-time check reads columns through this, so a payload cannot do on an existing row what it may not do on a new one.
    /// </summary>
    public object? GetMergedValue(string column)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(column);
        if (Row.Attributes.TryGetValue(column, out var payload) && RowSupply.IsSupplied(payload))
        {
            return payload;
        }

        return Operation.StoredRow is { } stored
               && stored.Attributes.TryGetValue(column, out var storedValue)
               && RowSupply.IsSupplied(storedValue)
            ? storedValue
            : null;
    }
}

/// <summary>
/// The request context a check may read (contract §2.1 <c>WriteContext</c>, §3): who is writing, and under which approval. The
/// bulk path has no person as caller, so a <see cref="InvariantPrincipal.Migration"/> or
/// <see cref="InvariantPrincipal.EngineRun"/> principal (the identity profile plus the approver) stands in for the caller probes
/// (D-ON-08). The operation is per row (<see cref="InvariantRow.Operation"/>).
/// </summary>
public sealed record InvariantWriteContext
{
    /// <param name="principal">Who is writing.</param>
    /// <param name="correlationId">The caller's correlation id, for the registry's own logs.</param>
    public InvariantWriteContext(InvariantPrincipal principal, string? correlationId)
    {
        Principal = principal ?? throw new ArgumentNullException(nameof(principal));
        CorrelationId = correlationId;
    }

    /// <summary>Who is writing (contract §2.1 <c>Principal</c>).</summary>
    public InvariantPrincipal Principal { get; }

    /// <summary>The caller's correlation id, for the registry's own logs.</summary>
    public string? CorrelationId { get; }
}

/// <summary>
/// The registry's decision for one row: the result of all its checks (<see cref="CheckResult"/>, contract §2.2) plus the
/// fill-only values its derivations proposed (<see cref="DerivationResult"/>, §2.3).
/// </summary>
public sealed record InvariantRowDecision
{
    private InvariantRowDecision(
        bool accepted, string? code, string? column, string? reason, IReadOnlyDictionary<string, object?> derivedValues,
        IReadOnlyDictionary<string, string>? details = null)
    {
        IsAccepted = accepted;
        Code = code;
        Column = column;
        Reason = reason;
        DerivedValues = derivedValues;
        Details = details;
    }

    /// <summary>True when every check accepted the row.</summary>
    public bool IsAccepted { get; }

    /// <summary>For a rejection, the stable code (<c>invariant.&lt;I-n&gt;.&lt;reason&gt;</c>); null when accepted.</summary>
    public string? Code { get; }

    /// <summary>For a rejection, the column at fault, when there is one.</summary>
    public string? Column { get; }

    /// <summary>For a rejection, the explanation. It may quote row values: the writer returns it and never logs it (NFR-07).</summary>
    public string? Reason { get; }

    /// <summary>
    /// For a rejection by a check that names machine-readable facts (<see cref="CheckResult.Details"/>: ids and codes only), those facts;
    /// <c>null</c> otherwise. A host that reads only <see cref="Code"/>, <see cref="Column"/> and <see cref="Reason"/> is unchanged.
    /// </summary>
    public IReadOnlyDictionary<string, string>? Details { get; }

    /// <summary>
    /// For an accepted row, the derived values to fill (contract §2.3). Each names a column the row did NOT supply
    /// (<see cref="RowSupply.IsSupplied"/>); the writer refuses the row (its <c>DerivationConflict</c> code) rather than
    /// overwrite a supplied value or a writer-owned landing column.
    /// </summary>
    public IReadOnlyDictionary<string, object?> DerivedValues { get; }

    /// <summary>The row passes every check; <paramref name="derivedValues"/> are filled before it is sent.</summary>
    public static InvariantRowDecision Accept(IReadOnlyDictionary<string, object?>? derivedValues = null) =>
        new(true, null, null, null, derivedValues ?? EmptyValues);

    /// <summary>The row fails a check and is never sent.</summary>
    public static InvariantRowDecision Reject(string code, string? column, string reason) => Reject(code, column, reason, details: null);

    /// <summary>The row fails a check that names <paramref name="details"/> (ids and codes only) and is never sent.</summary>
    public static InvariantRowDecision Reject(string code, string? column, string reason, IReadOnlyDictionary<string, string>? details)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        return new(false, code, column, reason, EmptyValues, details);
    }

    private static readonly IReadOnlyDictionary<string, object?> EmptyValues = new Dictionary<string, object?>();
}

/// <summary>
/// The FR-02 "supplied" rule (contract §2.1, field-mapping constraint 1), in one place for the registry and the writer.
/// </summary>
public static class RowSupply
{
    /// <summary>
    /// A value is supplied unless it is null or a blank string. An absent column is not supplied either (the caller checks
    /// presence first). A lookup with no bind is a null <see cref="EntityReference"/>; an absent boolean or choice is absent.
    /// </summary>
    public static bool IsSupplied(object? value) =>
        value switch
        {
            null => false,
            string text => !string.IsNullOrWhiteSpace(text),
            _ => true,
        };
}
