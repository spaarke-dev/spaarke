using Sprk.Bff.Api.Services.Rules.Facts;

namespace Sprk.Bff.Api.Services.Rules.Timeline;

/// <summary>How a family member read ended.</summary>
public enum FamilyMembersStatus
{
    /// <summary><see cref="FamilyMembersResult.RightIds"/> holds the member rights the caller may read.</summary>
    Found,

    /// <summary>No such family, or the caller may not read it (the two are one answer: no existence signal).</summary>
    NotFound,

    /// <summary>No source of family members is available in this environment (the IP module's family read is not in the build).</summary>
    Unavailable,
}

/// <summary>The outcome of <see cref="IFamilyMemberSource.ListMembersAsync"/>.</summary>
public sealed class FamilyMembersResult
{
    private FamilyMembersResult(FamilyMembersStatus status, IReadOnlyList<Guid> rightIds)
    {
        Status = status;
        RightIds = rightIds;
    }

    /// <summary>How the read ended.</summary>
    public FamilyMembersStatus Status { get; }

    /// <summary>The rights of the family the caller may read, when <see cref="Status"/> is <see cref="FamilyMembersStatus.Found"/>; otherwise empty.</summary>
    public IReadOnlyList<Guid> RightIds { get; }

    /// <summary>No such family, or the caller may not read it.</summary>
    public static FamilyMembersResult NotFound { get; } = new(FamilyMembersStatus.NotFound, []);

    /// <summary>No source of family members is available.</summary>
    public static FamilyMembersResult Unavailable { get; } = new(FamilyMembersStatus.Unavailable, []);

    /// <summary>The member rights of a family the caller may read (possibly none).</summary>
    public static FamilyMembersResult Found(IReadOnlyList<Guid> rightIds)
    {
        ArgumentNullException.ThrowIfNull(rightIds);
        return new FamilyMembersResult(FamilyMembersStatus.Found, rightIds);
    }
}

/// <summary>
/// The engine's side of the seam to the IP module's family read (spaarke-rules-engine-r1 task 420): the rights of one IP family, as the caller
/// may read them. Like <see cref="IIpFactSource"/> it is implemented by the IP module once that read ships; the source owns record security,
/// so a family the caller cannot read answers <see cref="FamilyMembersResult.NotFound"/> (never a partial list that signals a hidden member).
/// <see cref="FamilyMembersResult.RightIds"/> holds caller-readable rights only; the 30-member 422 counts over it.
/// </summary>
/// <remarks>
/// <para>§11 (CLAUDE.md): (1) Existing: <c>RecordFamilyReader</c> walks the generic record family from registry edges and needs the IP tables
/// registered as edges; <see cref="IIpFactSource"/> reads one right by id and cannot list a family. (2) Extension: neither can list the
/// rights of an IP family, and the family link lives in the IP schema (<c>sprk_ipright</c>, not in this build). (3) Cost of doing nothing: the
/// family timeline (FR-37) cannot find its members.</para>
/// </remarks>
public interface IFamilyMemberSource
{
    /// <summary>Lists the rights of <paramref name="familyId"/> that <paramref name="caller"/> may read.</summary>
    Task<FamilyMembersResult> ListMembersAsync(Guid familyId, FactCaller caller, CancellationToken cancellationToken = default);
}

/// <summary>
/// The family source until the IP module ships its own: it answers <see cref="FamilyMembersStatus.Unavailable"/> for every family, so the
/// family route says so (503 <c>rules.timeline.family_unavailable</c>) and no family is ever shown as empty or missing. Registered with
/// <c>TryAdd</c> in <c>RulesModule.Timeline.cs</c>; the IP module's implementation of <see cref="IFamilyMemberSource"/> replaces it.
/// </summary>
internal sealed class UnavailableFamilyMemberSource : IFamilyMemberSource
{
    /// <inheritdoc />
    public Task<FamilyMembersResult> ListMembersAsync(Guid familyId, FactCaller caller, CancellationToken cancellationToken = default) =>
        Task.FromResult(FamilyMembersResult.Unavailable);
}
