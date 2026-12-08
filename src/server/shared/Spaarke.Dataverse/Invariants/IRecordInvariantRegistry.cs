using Microsoft.Xrm.Sdk;

namespace Spaarke.Dataverse.Invariants;

/// <summary>
/// The code invariant registry seam (spaarke-data-onboarding-r1; contract <c>notes/invariant-registry-contract.md</c> §2, T1 /
/// D-ON-14): per-table executable checks and fill-only derivations that BOTH the BFF single-record path and the bulk writer run,
/// so each write-path invariant keeps one implementation (ADR-002 WP-1, WP-7 amendment).
/// </summary>
/// <remarks>
/// <para><b>Minimal by design (task 014).</b> This task defines only the seam the bulk writer
/// (<see cref="Bulk.BulkRecordWriter"/>) calls. Task 015 implements it (<c>RecordInvariantRegistry</c>) with the extracted checks
/// and may widen <see cref="InvariantWriteContext"/> to the contract's principal union (§2.1). No pass-through implementation
/// is registered in production code: a caller that has no registry cannot build the writer.</para>
/// <para><b>Chunk-level and async.</b> <see cref="EvaluateAsync"/> takes a whole chunk so an implementation can load the
/// reference facts its pure checks read (contract §2.1 <c>IReferenceSnapshot</c>) in sets, one load per chunk, before it runs
/// any check (design §7.2 "one query per chunk, not per row"; task 015 "a chunk-level lookup delegate"). The checks themselves
/// stay pure.</para>
/// </remarks>
public interface IRecordInvariantRegistry
{
    /// <summary>
    /// Whether the bulk writer may write rows of <paramref name="tableLogicalName"/> at all (contract §2.4, §2.8 "Tables"). The
    /// answer carries the BFF's record-table list (<c>RecordTableRules.All</c> and its <c>GenericCreateRefused</c> flag) to the
    /// shared library: <c>RecordTableRules</c> lives in the BFF and this library cannot reach it, so the registry (task 015, in
    /// the BFF) answers from it and no second table list exists here. The writer refuses every answer but
    /// <see cref="RecordTableAdmission.Admitted"/> before any I/O: a table is never loaded unchecked.
    /// </summary>
    RecordTableAdmission GetTableAdmission(string tableLogicalName);

    /// <summary>
    /// Runs the table's derivations and then its checks over <paramref name="rows"/> (contract §2.3: derivations first, in the
    /// single path's order; checks then see the derived row) and returns exactly one decision per row, in input order.
    /// </summary>
    /// <param name="tableLogicalName">The table every row targets (admitted).</param>
    /// <param name="rows">The rows as the writer will send them (caller columns plus the writer's landing stamps), each with its
    /// operation, resolved by the writer's keyed read BEFORE this call (contract §2.1 rev. 4: never "Upsert"). A
    /// <see cref="InvariantOperationKind.Update"/> row carries the stored row; its payload never holds <c>ownerid</c>
    /// (§2.7). The implementation must not mutate them.</param>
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
    /// <summary>The registry has no entry for the table (<see cref="Bulk.BulkWriteCodes.TableUnregistered"/>).</summary>
    Unregistered,

    /// <summary>The table is not in <c>RecordTableRules.All</c> (<see cref="Bulk.BulkWriteCodes.TableNotARecordTable"/>).</summary>
    NotARecordTable,

    /// <summary>The table is <c>GenericCreateRefused</c>: a writer-only table such as Signal or Decision Record
    /// (<see cref="Bulk.BulkWriteCodes.TableGenericCreateRefused"/>).</summary>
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
/// <param name="Row">The target: the Create seam's row (with its <c>ownerid</c> bind) or the Update builder's (never <c>ownerid</c>).</param>
/// <param name="Operation">Create, or Update with the stored row.</param>
public sealed record InvariantRow(Entity Row, InvariantOperation Operation);

/// <summary>
/// The request context a check may read (contract §2.1, §3): the bulk path has no person as caller, so the identity profile and
/// the batch approver stand in for the caller probes (D-ON-08). The operation is per row (<see cref="InvariantRow.Operation"/>).
/// </summary>
/// <param name="IdentityProfile">The writer's identity profile (design §9.4), e.g. the migration identity or a rules-engine run.</param>
/// <param name="BatchId">The import batch (or engine run) the rows belong to.</param>
/// <param name="ApproverSystemUserId">The person who approved the batch (FR-03); never empty.</param>
/// <param name="MappingVersion">The approved mapping version, when the caller has one.</param>
/// <param name="CorrelationId">The caller's correlation id, for the registry's own logs.</param>
public sealed record InvariantWriteContext(
    string IdentityProfile,
    Guid BatchId,
    Guid ApproverSystemUserId,
    string? MappingVersion,
    string? CorrelationId);

/// <summary>
/// The registry's decision for one row (contract §2.2 <c>CheckResult</c> plus §2.3's fill-only proposals).
/// </summary>
public sealed record InvariantRowDecision
{
    private InvariantRowDecision(
        bool accepted, string? code, string? column, string? reason, IReadOnlyDictionary<string, object?> derivedValues)
    {
        IsAccepted = accepted;
        Code = code;
        Column = column;
        Reason = reason;
        DerivedValues = derivedValues;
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
    /// For an accepted row, the derived values to fill (contract §2.3). Each names a column the row did NOT supply
    /// (<see cref="RowSupply.IsSupplied"/>); the writer refuses the row (<see cref="Bulk.BulkWriteCodes.DerivationConflict"/>)
    /// rather than overwrite a supplied value or a writer-owned landing column.
    /// </summary>
    public IReadOnlyDictionary<string, object?> DerivedValues { get; }

    /// <summary>The row passes every check; <paramref name="derivedValues"/> are filled before it is sent.</summary>
    public static InvariantRowDecision Accept(IReadOnlyDictionary<string, object?>? derivedValues = null) =>
        new(true, null, null, null, derivedValues ?? EmptyValues);

    /// <summary>The row fails a check and is never sent.</summary>
    public static InvariantRowDecision Reject(string code, string? column, string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        return new(false, code, column, reason, EmptyValues);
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
