using System.Collections.Frozen;
using System.Text;
using System.Text.Json.Serialization;

namespace Spaarke.Dataverse.Invariants;

/// <summary>
/// One registered write-path invariant (contract <c>notes/invariant-registry-contract.md</c> §2.2–§2.4). It is either an
/// <see cref="IRowCheck"/> or an <see cref="IRowDerivation"/>, never both (<see cref="InvariantEntry"/> enforces it).
/// </summary>
/// <remarks>
/// <para><b>Pure (contract §2.2).</b> An implementation does no I/O, reads no clock and uses no randomness: the same row,
/// context and snapshot always give the same result. Everything it reads beyond the row and the context is a fact in the
/// <see cref="IReferenceSnapshot"/>, which the host loads for the whole chunk BEFORE any invariant runs.</para>
/// <para><b>Fail closed.</b> A fact the snapshot did not load (<see cref="FactState.NotLoaded"/>) means the invariant cannot
/// decide, and it rejects the row with an <c>…undecided</c> code. It never accepts.</para>
/// <para><b>Lasting or not.</b> A rejection says whether it is lasting (<see cref="CheckResult.IsLasting"/>). It is only when the source
/// row alone causes it: its columns and their values, as handed in. It is not when a fact, the stored row, a parent, the write context
/// or a catalog has a part in it, because the same row can pass once that is put right. The bulk writer records a chunk as complete
/// only with lasting rejections, so the default is "not lasting": a rejection that does not say costs a reread, never a row that stays
/// refused.</para>
/// </remarks>
public interface IRowInvariant
{
    /// <summary>
    /// The invariant's stable name: its contract row (e.g. <c>I-6</c>) or, for a rule another project owns, that project's
    /// rule name. The parity corpus (§2.5) and the guard tests (§2.4) key on it.
    /// </summary>
    string Name { get; }

    /// <summary>
    /// The facts this invariant reads for <paramref name="row"/>. The host collects them across the chunk, loads each kind in
    /// one set read (<see cref="IReferenceFactLoader"/>), and only then runs the invariants. A fact asked for here and not
    /// loaded reads as <see cref="FactState.NotLoaded"/>. The default is none.
    /// </summary>
    /// <remarks>
    /// <b>Which row.</b> <paramref name="row"/> is the row as handed to the registry, BEFORE any derivation: its payload and, on
    /// <see cref="InvariantOperationKind.Update"/>, its stored row (read through <see cref="InvariantRow.GetMergedValue"/> or
    /// <see cref="InvariantOperation.ReadStored"/>). Facts
    /// are loaded once, so a key must come from those inputs, never from a derived value. A check whose fact is keyed on a value
    /// a derivation fills computes the same key from the same inputs the derivation reads (both are pure, so they can share the
    /// function); otherwise the fact is not loaded and every row is rejected <c>….undecided</c>.
    /// </remarks>
    IEnumerable<ReferenceFactRequest> FactsNeeded(InvariantRow row, InvariantWriteContext context) => [];
}

/// <summary>A check: it accepts or rejects a row and never changes it (contract §2.2).</summary>
public interface IRowCheck : IRowInvariant
{
    /// <summary>
    /// Decides <paramref name="row"/> after every derivation has run (§2.3). A rule about what the row will hold reads columns
    /// through <see cref="InvariantRow.GetMergedValue"/> or <see cref="InvariantOperation.ReadStored"/>, so an
    /// <see cref="InvariantOperationKind.Update"/> is not judged on its payload alone; a rule about what the payload names reads
    /// <see cref="InvariantRow.Row"/>.
    /// </summary>
    CheckResult Check(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs);
}

/// <summary>A derivation: it proposes fill-only values for columns the row did not supply (contract §2.3).</summary>
public interface IRowDerivation : IRowInvariant
{
    /// <summary>
    /// Proposes values for <paramref name="row"/>. The caller applies a proposed value only to a column that is not supplied
    /// (<see cref="RowSupply.IsSupplied"/>, judged on the merged row): a supplied value always wins.
    /// </summary>
    DerivationResult Derive(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs);

    /// <summary>
    /// The server-owned columns (contract rows 1 and 2) this derivation is the ONE writer of on the bulk path, each as its canonical
    /// logical name (lower case, no padding, no bind or read form), matched ordinal. Empty by default. Each slice that declares a
    /// column here proves it against the BFF writer of that column (for example slice 4d's row-7 derivation of
    /// <c>sprk_accesspermission</c>, against the BFF's own derivation of it).
    /// </summary>
    /// <remarks>
    /// <para><b>How the registry reads it.</b> After the derivations run, <see cref="RecordInvariantRegistry"/> judges every key a
    /// derivation proposed against the table's row-1 rule (<see cref="ServerOwnedColumnRule.FirstServerOwnedColumn"/>) and its
    /// row-2 rule (<see cref="AppOnlyColumnRule.FirstRefusal"/>). A key either refuses is accepted only when EVERY derivation that
    /// proposed it declares it here and is registered for the table being evaluated; a column declared by one derivation and proposed
    /// by another is refused. Two sets are refused even when declared: <see cref="RecordColumnSets.NeverDerivedColumns"/>
    /// (<see cref="RecordInvariantRegistry.DerivedHardColumnCode"/>) and <see cref="RecordColumnSets.SearchIndexColumns"/>
    /// (<see cref="SearchIndexColumnsCheck.ServerOnlyCode"/>).</para>
    /// <para><b>A bad declaration faults (slice 4d-1).</b> A null set, or a member that is not a canonical logical name, faults every
    /// row the derivation proposes a value for (<see cref="RecordInvariantRegistry.FaultCode"/>): it is a coding error, never
    /// trimmed into a match.</para>
    /// <para><b>Per table.</b> The declaration has no table of its own: a derivation is registered per table
    /// (<see cref="InvariantEntry"/>), and that registration is what scopes it. The registry only runs, and only reads the
    /// declarations of, the derivations registered for the table it evaluates.</para>
    /// <para><b>Additive.</b> A default interface member, so every existing implementation still builds and declares nothing.</para>
    /// </remarks>
    IReadOnlySet<string> DerivesServerOwnedColumns => System.Collections.Frozen.FrozenSet<string>.Empty;
}

/// <summary>Whether an entry is a derivation or a check (contract §2.4). Derivations run before checks (§2.3).</summary>
public enum InvariantKind
{
    /// <summary>An <see cref="IRowDerivation"/>.</summary>
    Derivation,

    /// <summary>An <see cref="IRowCheck"/>.</summary>
    Check,
}

/// <summary>
/// A registration (contract §2.4): the table it applies to, its order, and the implementation. The single path and the bulk
/// path read the same entries, so an invariant has one implementation and one position in the pipeline.
/// </summary>
public sealed record InvariantEntry
{
    /// <param name="tableLogicalName">The table the invariant applies to.</param>
    /// <param name="order">Its position among the table's entries of the same kind, in <c>RecordCreationService</c>'s pipeline
    /// order (§2.3); lower runs first.</param>
    /// <param name="invariant">The implementation: an <see cref="IRowCheck"/> or an <see cref="IRowDerivation"/>, not both.</param>
    public InvariantEntry(string tableLogicalName, int order, IRowInvariant invariant)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tableLogicalName);
        ArgumentNullException.ThrowIfNull(invariant);
        ArgumentException.ThrowIfNullOrWhiteSpace(invariant.Name, $"{nameof(invariant)}.{nameof(IRowInvariant.Name)}");

        Kind = invariant switch
        {
            IRowCheck and IRowDerivation => throw new ArgumentException(
                $"Invariant '{invariant.Name}' is both a check and a derivation; register two entries.", nameof(invariant)),
            IRowCheck => InvariantKind.Check,
            IRowDerivation => InvariantKind.Derivation,
            _ => throw new ArgumentException(
                $"Invariant '{invariant.Name}' is neither a check nor a derivation.", nameof(invariant)),
        };

        TableLogicalName = tableLogicalName;
        Order = order;
        Invariant = invariant;
    }

    /// <summary>The table the invariant applies to.</summary>
    public string TableLogicalName { get; }

    /// <summary>Its position among the table's entries of the same kind; lower runs first.</summary>
    public int Order { get; }

    /// <summary>The implementation.</summary>
    public IRowInvariant Invariant { get; }

    /// <summary>Derivation or check, from the implementation's type.</summary>
    public InvariantKind Kind { get; }
}

/// <summary>A check's result (contract §2.2): <c>Accept | Reject(code, column, reason)</c>.</summary>
public sealed record CheckResult
{
    private CheckResult(
        bool accepted, string? code, string? column, string? reason, bool isLasting = false, IReadOnlyDictionary<string, string>? details = null)
    {
        IsAccepted = accepted;
        Code = code;
        Column = ShownColumnName.Of(column);
        Reason = ShownColumnName.In(reason, column);
        IsLasting = isLasting;
        Details = details;
    }

    /// <summary>The row passes this check.</summary>
    public static CheckResult Accept { get; } = new(true, null, null, null);

    /// <summary>True when the check accepted the row.</summary>
    public bool IsAccepted { get; }

    /// <summary>For a rejection, the stable code (for example <c>invariant.&lt;I-n&gt;.&lt;reason&gt;</c>); null when accepted.</summary>
    public string? Code { get; }

    /// <summary>For a rejection, the column at fault as it is shown (<see cref="ShownColumnName"/>), when there is one.</summary>
    public string? Column { get; }

    /// <summary>For a rejection, the explanation. It may quote row values, so callers return it and never log it (NFR-07).</summary>
    public string? Reason { get; }

    /// <summary>For a rejection, whether it is lasting: the source row alone causes it, so the same row is refused again whatever else
    /// changes. False unless the rejection says so.</summary>
    public bool IsLasting { get; }

    /// <summary>
    /// For a rejection, machine-readable facts the check names about the refusal (ids and codes only, never a value of the row), keyed by a
    /// name the check publishes; <c>null</c> when it names none. Additive: a host that reads only <see cref="Code"/>, <see cref="Column"/>
    /// and <see cref="Reason"/> is unchanged. Carried to <see cref="InvariantRowDecision.Details"/>.
    /// </summary>
    public IReadOnlyDictionary<string, string>? Details { get; }

    /// <summary>The row fails this check. A check that cannot decide uses a code ending <c>.undecided</c>, and is never lasting.</summary>
    /// <param name="code">The stable code.</param>
    /// <param name="column">The column at fault, when there is one.</param>
    /// <param name="reason">The explanation.</param>
    /// <param name="isLasting">True only when the source row alone causes the rejection (<see cref="IsLasting"/>).</param>
    /// <param name="details">Ids and codes only, or null (copied: a later change to the caller's dictionary changes nothing).</param>
    public static CheckResult Reject(
        string code, string? column, string reason, bool isLasting = false, IReadOnlyDictionary<string, string>? details = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        return new(false, code, column, reason, isLasting,
            details is null ? null : new Dictionary<string, string>(details, StringComparer.Ordinal).ToFrozenDictionary(StringComparer.Ordinal));
    }

    /// <summary>The row fails this check, and the check names <paramref name="details"/> (ids and codes only). Not lasting.</summary>
    public static CheckResult Reject(string code, string? column, string reason, IReadOnlyDictionary<string, string>? details) =>
        Reject(code, column, reason, isLasting: false, details);
}

/// <summary>A derivation's result (contract §2.3): <c>Proposed(column → value)[] | Reject(code, column, reason)</c>.</summary>
public sealed record DerivationResult
{
    private readonly NotCompared<FilingParentFill> _fill;

    private static readonly IReadOnlyDictionary<string, object?> NoValues = new Dictionary<string, object?>(StringComparer.Ordinal);

    private DerivationResult(
        bool rejected, IReadOnlyDictionary<string, object?> proposed, string? code, string? column, string? reason, bool isLasting = false)
    {
        IsRejected = rejected;
        Proposed = proposed;
        Code = code;
        Column = ShownColumnName.Of(column);
        Reason = ShownColumnName.In(reason, column);
        IsLasting = isLasting;
    }

    /// <summary>The derivation has nothing to fill for this row.</summary>
    public static DerivationResult None { get; } = new(false, NoValues, null, null, null);

    /// <summary>True when the derivation rejected the row.</summary>
    public bool IsRejected { get; }

    /// <summary>The proposed fill-only values, keyed by column logical name (ordinal); empty for a rejection.</summary>
    public IReadOnlyDictionary<string, object?> Proposed { get; }

    /// <summary>For a rejection, the stable code; null otherwise.</summary>
    public string? Code { get; }

    /// <summary>For a rejection, the column at fault as it is shown (<see cref="ShownColumnName"/>), when there is one.</summary>
    public string? Column { get; }

    /// <summary>For a rejection, the explanation. It may quote row values, so callers return it and never log it (NFR-07).</summary>
    public string? Reason { get; }

    /// <summary>For a rejection, whether it is lasting: the source row alone causes it, so the same row is refused again whatever else
    /// changes. False unless the rejection says so.</summary>
    public bool IsLasting { get; }

    /// <summary>What the field mapping came to, for the counts of a report (<see cref="FilingParentFillSummary"/>); null from every other
    /// derivation. It decides nothing, and nothing is filled from it: only <see cref="Proposed"/> is. It holds values of the row, so it is
    /// in no text and no JSON of this result, and it takes no part in equality.</summary>
    [JsonIgnore]
    public FilingParentFill? Fill
    {
        get => _fill.Value;
        internal init => _fill = new(value);
    }

    /// <summary>
    /// Proposes <paramref name="values"/>. They are copied, so a later change to the caller's dictionary changes nothing. Each
    /// column name must be non-blank.
    /// </summary>
    public static DerivationResult Propose(IReadOnlyDictionary<string, object?> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Count == 0)
        {
            return None;
        }

        var copy = new Dictionary<string, object?>(values.Count, StringComparer.Ordinal);
        foreach (var (column, value) in values)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(column, nameof(values));
            copy.Add(column, value);
        }

        return new(false, copy, null, null, null);
    }

    /// <summary>The derivation rejects the row (for example, it cannot derive a required value from the snapshot).</summary>
    /// <param name="code">The stable code.</param>
    /// <param name="column">The column at fault, when there is one.</param>
    /// <param name="reason">The explanation.</param>
    /// <param name="isLasting">True only when the source row alone causes the rejection (<see cref="IsLasting"/>).</param>
    public static DerivationResult Reject(string code, string? column, string reason, bool isLasting = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        return new(true, NoValues, code, column, reason, isLasting);
    }

    /// <summary>The members of the text form: all but <see cref="Fill"/>.</summary>
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append($"{nameof(IsRejected)} = {IsRejected}, {nameof(Proposed)} = {Proposed}, {nameof(Code)} = {Code}, {nameof(Column)} = {Column}, "
            + $"{nameof(Reason)} = {Reason}, {nameof(IsLasting)} = {IsLasting}");
        return true;
    }
}

/// <summary>A member of a record that takes no part in the record's equality: any two are equal. It has no text of its own.</summary>
/// <remarks><b>Component justification (CLAUDE.md §11).</b> Existing: a record's own <c>Equals</c>, which compares every field. Extension: written
/// by hand it has to name each member, and the next one is forgotten. Cost of doing nothing: two equal decisions differ by the counts they
/// carry for a report.</remarks>
internal readonly struct NotCompared<T>(T? value) : IEquatable<NotCompared<T>>
    where T : class
{
    /// <summary>The value, or null.</summary>
    public T? Value => value;

    /// <inheritdoc />
    public bool Equals(NotCompared<T> other) => true;

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is NotCompared<T>;

    /// <inheritdoc />
    public override int GetHashCode() => 0;

    /// <summary>Nothing.</summary>
    public override string ToString() => string.Empty;
}
