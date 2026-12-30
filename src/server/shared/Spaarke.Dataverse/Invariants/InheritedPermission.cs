namespace Spaarke.Dataverse.Invariants;

/// <summary>What a filing parent gives a row (<see cref="InheritedPermission"/>).</summary>
public enum InheritedPermissionState
{
    /// <summary>It could not be told: a record on the way up could not be read or is missing, the filing is too deep or loops, or
    /// a level that counts is no known level. The default.</summary>
    Undetermined,

    /// <summary>The parent files the row under nothing: a thread with no regarding record (#3707). It gives no level.</summary>
    NoParent,

    /// <summary>The parent gives <see cref="InheritedPermission.Level"/>.</summary>
    Found,
}

/// <summary>
/// The Access Permission one filing parent gives a row filed under it (contract row 7, invariant I-16): the most restrictive of the
/// levels at the TOP of that parent's own filing and the OWN narrowing of every communication or document on the way, the parent
/// itself included. The value of the <see cref="Fact"/> an onboarding load asks for.
/// </summary>
/// <remarks>
/// <para><b>What a loader answers.</b> It walks as the BFF's <c>ParentLineageWalk</c> does: up every filing lookup to the records
/// with no parent of their own, a matter, project or work assignment being always a top; then <see cref="FromTops"/> over those
/// records' values AND the own narrowing of every communication or document (<see cref="RecordColumnSets.NarrowingRecordTables"/>) on
/// the way, the asked parent included, by the same rule as the BFF's <c>InheritedAccessPermission.ResolveAsync</c>: the narrowing its
/// access record holds, not a level it only inherited; its stored level when it has no record and that level is stricter than what
/// its own parents give, or when the record cannot be read. A stored level that differs from the stricter of its record's own and last
/// inherited level was set by hand: it counts when it is stricter than Standard, and otherwise the row gives nothing. A communication
/// filed under nothing (its only parent is a thread with no regarding record) gives its stored level, whatever its record says. A <see cref="RecordFilingLookups.ThreadTable"/> row with no regarding record is <see cref="NoParent"/>. A walk
/// that cannot finish is <see cref="Undetermined"/>. A parent that does not exist is not an answer: the loader returns no entry, so
/// the fact is absent.</para>
/// <para><b>Every key gets an answer.</b> A pair can name a record that files nothing (a contact, an organization, a service
/// request): the loader answers for it, and never throws, because a throw ends the whole call.</para>
/// <para><b>An unknown level</b> at any top, or stored on a communication or document on the way, is <see cref="Undetermined"/>, never Standard. (The BFF
/// answers Restricted when a top is Restricted and only a record on the way holds the unknown level; a load may refuse the row instead.)</para>
/// <para><b>Row version.</b> An answer that is <see cref="InheritedPermissionState.Found"/> carries the version of the parent it was read
/// from, always. <see cref="NoParent"/> carries it when the parent was read, and <see cref="Undetermined"/> may carry none. A row that
/// takes its level from an answer without one is refused by the rules that read another fact of the same parent; an answer the row does
/// not use, such as one about a service request its pair names, is not compared.</para>
/// </remarks>
public readonly record struct InheritedPermission
{
    private readonly int _level;

    private InheritedPermission(InheritedPermissionState state, int level)
    {
        State = state;
        _level = level;
    }

    /// <summary>The fact, by parent (<see cref="InheritedPermissionKey"/>).</summary>
    public static readonly ReferenceFactKind<InheritedPermissionKey, InheritedPermission> Fact =
        new("InheritedPermission", EqualityComparer<InheritedPermissionKey>.Default);

    /// <summary>It could not be told. The default value.</summary>
    public static InheritedPermission Undetermined => default;

    /// <summary>The parent files the row under nothing.</summary>
    public static InheritedPermission NoParent { get; } = new(InheritedPermissionState.NoParent, 0);

    /// <summary>Found, no parent, or undetermined.</summary>
    public InheritedPermissionState State { get; }

    /// <summary>The row version of the parent this was read from; every <see cref="InheritedPermissionState.Found"/> answer has one. When the
    /// parent's stamps (<see cref="CoreAncestorRowDerivation.RowVersion"/>) or its mapped values (<see cref="MappingParent.RowVersion"/>)
    /// are loaded too and the row uses them, all must come from one version of it.</summary>
    public string? RowVersion { get; init; }

    /// <summary>The level.</summary>
    /// <exception cref="InvalidOperationException">The state is not <see cref="InheritedPermissionState.Found"/>.</exception>
    public int Level => State == InheritedPermissionState.Found
        ? _level
        : throw new InvalidOperationException($"The inherited level is {State}; check State before reading Level.");

    /// <summary>The answer for a parent whose filing gives <paramref name="values"/> (null counts as Standard).
    /// <see cref="Undetermined"/> when there is none, or one is no known level.</summary>
    /// <param name="values">The values of the parent's tops AND the own narrowing of every communication or document on the way, the
    /// parent itself included, by the same rule as the BFF's <c>InheritedAccessPermission.ResolveAsync</c>. Empty when the walk
    /// reached no top.</param>
    public static InheritedPermission FromTops(IReadOnlyCollection<int?> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        return values.Count > 0 && AccessPermissionLevels.MostRestrictive(values) is { } level
            ? new InheritedPermission(InheritedPermissionState.Found, level)
            : Undetermined;
    }

    /// <summary>The state, and the level when there is one (the generated text would read <see cref="Level"/> and throw).</summary>
    public override string ToString() =>
        State == InheritedPermissionState.Found ? $"{State} {_level}" : State.ToString();
}

/// <summary>
/// Which filing parent an <see cref="InheritedPermission"/> is asked for: a record by its table, or the record a regarding pair
/// names. Facts are asked before any derivation, and a pair gives a record type, not a table, so the loader resolves the type
/// (<see cref="RegardingRecordUrlCheck.RecordTypeTable"/>) for the second form.
/// </summary>
public readonly record struct InheritedPermissionKey
{
    private InheritedPermissionKey(string? table, Guid? recordTypeId, Guid recordId)
    {
        Table = table;
        RecordTypeId = recordTypeId;
        RecordId = recordId;
    }

    /// <summary>The parent's table, lower case; null when the key names a record type.</summary>
    public string? Table { get; }

    /// <summary>The <c>sprk_recordtype_ref</c> row that names the parent's table; null when the key names the table.</summary>
    public Guid? RecordTypeId { get; }

    /// <summary>The parent's id.</summary>
    public Guid RecordId { get; }

    /// <summary>The parent a filing lookup names.</summary>
    public static InheritedPermissionKey OfRecord(string table, Guid id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        return new InheritedPermissionKey(table.Trim().ToLowerInvariant(), null, id);
    }

    /// <summary>The parent a regarding pair names.</summary>
    public static InheritedPermissionKey OfPair(Guid recordTypeId, Guid recordId) => new(null, recordTypeId, recordId);
}
