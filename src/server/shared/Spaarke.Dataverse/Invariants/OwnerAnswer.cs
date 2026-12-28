using System.Collections.Immutable;

namespace Spaarke.Dataverse.Invariants;

/// <summary>What the BFF answered to an <see cref="OwnerQuestion"/>.</summary>
public enum OwnerAnswerState
{
    /// <summary>It could not be told. The default.</summary>
    Undecided,

    /// <summary>The row belongs to <see cref="OwnerAnswer.TeamId"/>.</summary>
    Owned,

    /// <summary>The row is Secure: a record it names, or one above it, is.</summary>
    Secure,

    /// <summary>The BFF refuses an owner; <see cref="OwnerAnswer.RefusalCode"/> says why.</summary>
    Refused,
}

/// <summary>Why the batch's fallback team owns a row that names no record.</summary>
public enum OwnerFallbackReason
{
    /// <summary>No creator is mapped either, so nothing says whose the row is.</summary>
    NoOwnerSource,

    /// <summary>Its mapped creator may not act.</summary>
    ActingUserRefused,
}

/// <summary>
/// The BFF's answer to "who owns this row" (contract rows 5 and 6), with the ownership parents it was decided over. A load holds no
/// copy of the rule; it asks, and compares the parents with those of the row it is about to write. The value of <see cref="Fact"/>.
/// </summary>
/// <remarks>
/// <para><b>What a loader answers.</b> Every question gets an entry. A call that failed is <see cref="Undecided"/>, never an owner.</para>
/// <para><b>The parents it lists.</b> Every ownership parent of the row in the sense of <see cref="OwnershipLookups"/>, a lookup
/// filled from the pair or from an intermediate included, and so are a document's canonical document and a contact's invoice. A
/// project has no such lookup: the answer about one with a pair may list the pair's record, and its parents are not compared. A
/// message that holds a thread is never asked about, so no answer lists a parent reached through one. A refusal is reported
/// whatever parents it lists.</para>
/// <para><b>The fallback team.</b> A row given to the batch's fallback team is <see cref="OwnerAnswerState.Owned"/> like any other;
/// <see cref="FallbackReason"/> marks it. It has no parents, and only a new row that names no record may use it.</para>
/// <para><b>Value equality</b>, whatever order the parents are given in.</para>
/// </remarks>
public readonly struct OwnerAnswer : IEquatable<OwnerAnswer>
{
    private readonly Guid _teamId;
    private readonly string? _refusalCode;
    private readonly ImmutableArray<(string Table, Guid Id)> _parents;

    private OwnerAnswer(
        OwnerAnswerState state, Guid teamId, string? refusalCode, IEnumerable<(string Table, Guid Id)> parents,
        OwnerFallbackReason? fallbackReason = null)
    {
        ArgumentNullException.ThrowIfNull(parents);
        State = state;
        _teamId = teamId;
        _refusalCode = refusalCode;
        FallbackReason = fallbackReason;
        _parents =
        [
            .. parents.Select(p => (p.Table.Trim().ToLowerInvariant(), p.Id)).Distinct()
                .OrderBy(p => p.Item1, StringComparer.Ordinal).ThenBy(p => p.Id),
        ];
    }

    /// <summary>The fact, by question.</summary>
    public static readonly ReferenceFactKind<OwnerQuestion, OwnerAnswer> Fact =
        new("OwnerAnswer", EqualityComparer<OwnerQuestion>.Default);

    /// <summary>It could not be told. The default value.</summary>
    public static OwnerAnswer Undecided => default;

    /// <summary>The row belongs to <paramref name="teamId"/>, decided over <paramref name="parents"/>.</summary>
    /// <exception cref="ArgumentException">The team id is all zeros.</exception>
    public static OwnerAnswer Owned(Guid teamId, IEnumerable<(string Table, Guid Id)> parents) =>
        teamId != Guid.Empty
            ? new OwnerAnswer(OwnerAnswerState.Owned, teamId, null, parents)
            : throw new ArgumentException("An all-zero id names no team.", nameof(teamId));

    /// <summary>The row belongs to <paramref name="teamId"/>, the batch's fallback team, for <paramref name="reason"/>.</summary>
    /// <exception cref="ArgumentException">The team id is all zeros, or the reason is none that is named.</exception>
    public static OwnerAnswer OwnedByFallback(Guid teamId, OwnerFallbackReason reason)
    {
        if (teamId == Guid.Empty)
        {
            throw new ArgumentException("An all-zero id names no team.", nameof(teamId));
        }

        return Enum.IsDefined(reason)
            ? new OwnerAnswer(OwnerAnswerState.Owned, teamId, null, [], reason)
            : throw new ArgumentException("The reason is not a named one.", nameof(reason));
    }

    /// <summary>The row is Secure, decided over <paramref name="parents"/>.</summary>
    public static OwnerAnswer Secure(IEnumerable<(string Table, Guid Id)> parents) =>
        new(OwnerAnswerState.Secure, Guid.Empty, null, parents);

    /// <summary>The BFF refuses an owner with <paramref name="code"/>, decided over <paramref name="parents"/>.</summary>
    public static OwnerAnswer Refused(string code, IEnumerable<(string Table, Guid Id)> parents)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        return new OwnerAnswer(OwnerAnswerState.Refused, Guid.Empty, code, parents);
    }

    /// <summary>Undecided, owned, Secure or refused.</summary>
    public OwnerAnswerState State { get; }

    /// <summary>Why the batch's fallback team owns the row; null on every other answer.</summary>
    public OwnerFallbackReason? FallbackReason { get; }

    /// <summary>The ownership parents the answer was decided over, distinct, by table (lower case) and id.</summary>
    public ImmutableArray<(string Table, Guid Id)> Parents => _parents.IsDefault ? [] : _parents;

    /// <summary>The team.</summary>
    /// <exception cref="InvalidOperationException">The state is not <see cref="OwnerAnswerState.Owned"/>.</exception>
    public Guid TeamId => State == OwnerAnswerState.Owned
        ? _teamId
        : throw new InvalidOperationException($"The owner answer is {State}; check State before reading TeamId.");

    /// <summary>The BFF's refusal code.</summary>
    /// <exception cref="InvalidOperationException">The state is not <see cref="OwnerAnswerState.Refused"/>.</exception>
    public string RefusalCode => State == OwnerAnswerState.Refused
        ? _refusalCode!
        : throw new InvalidOperationException($"The owner answer is {State}; check State before reading RefusalCode.");

    /// <inheritdoc />
    public bool Equals(OwnerAnswer other) =>
        State == other.State
        && _teamId == other._teamId
        && _refusalCode == other._refusalCode
        && FallbackReason == other.FallbackReason
        && Parents.SequenceEqual(other.Parents);

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is OwnerAnswer other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(State);
        hash.Add(_teamId);
        hash.Add(_refusalCode);
        hash.Add(FallbackReason);
        foreach (var parent in Parents)
        {
            hash.Add(parent);
        }

        return hash.ToHashCode();
    }

    /// <summary>Whether two answers are equal.</summary>
    public static bool operator ==(OwnerAnswer left, OwnerAnswer right) => left.Equals(right);

    /// <summary>Whether two answers differ.</summary>
    public static bool operator !=(OwnerAnswer left, OwnerAnswer right) => !left.Equals(right);

    /// <summary>The state, and the refusal code or the fallback reason when there is one. It holds no id.</summary>
    public override string ToString() => this switch
    {
        { State: OwnerAnswerState.Refused } => $"{State} {_refusalCode}",
        { FallbackReason: { } reason } => $"{State} by the fallback team {reason}",
        _ => State.ToString(),
    };
}

/// <summary>Where a team stands for the loading identity (contract row 5). The value of <see cref="OwnerScopeCheck.TeamScope"/>.</summary>
public enum OwnerTeamScope
{
    /// <summary>It could not be told. The default.</summary>
    Undetermined,

    /// <summary>In the loading identity's own business unit or one below it, and in no reserved unit.</summary>
    InScope,

    /// <summary>In any other business unit.</summary>
    OutOfScope,

    /// <summary>In the Secure Record unit: a row it owns is Secure.</summary>
    SecureRecord,

    /// <summary>In another reserved unit, whose rows no load writes.</summary>
    ReservedOther,
}
