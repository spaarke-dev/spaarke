using System.Security.Claims;
using NodaTime;

namespace Sprk.Bff.Api.Services.Rules.Facts;

/// <summary>
/// Returns the engine facts of one IP right, as one immutable <see cref="FactSnapshot"/> per evaluation (spec FR-03, FR-18).
/// </summary>
/// <remarks>
/// <para>
/// Two sources stand behind it (IP fact contract 1.x, <c>spaarke-ip-module-r1/notes/ip-fact-contract-v1.md</c>):
/// <see cref="IpFactResolver"/> reads the IP module's facts service in-process, <see cref="FixtureFactResolver"/> reads the golden
/// fixtures of <c>content/docketing/golden/facts/</c>. <see cref="FactResolverSelector"/> picks one behind the ADR-018 flag
/// <c>Rules:Facts:IpAdapterEnabled</c> (default off, so the fixture reader). Task 401 registers the selector; nothing here is registered.
/// </para>
/// <para>
/// A right the caller cannot read is <see cref="FactResolution.NotFound"/>, the same value as a right that does not exist: no
/// existence signal, no partial facts, no nulled facts (unified-access-control-r2 conditions, 2026-12-08, section 1). Reads are per
/// right; a batch caller resolves each right and leaves the unreadable ones out.
/// </para>
/// </remarks>
public interface IFactResolver
{
    /// <summary>Resolves the facts of <see cref="FactRequest.RightId"/> as the caller in <see cref="FactRequest.Caller"/>.</summary>
    /// <exception cref="Spaarke.Rules.Evaluation.FactContractVersionException">The source answered in a MAJOR contract version other than 1 (escalate, do not adapt).</exception>
    /// <exception cref="IpFamilyUnreadException">The right's family cannot be read now: try again. Never for a caller who may not read the right and its family.</exception>
    Task<FactResolution> ResolveAsync(FactRequest request, CancellationToken cancellationToken = default);
}

/// <summary>What one evaluation asks the resolver for.</summary>
public sealed record FactRequest
{
    /// <summary>The right whose facts are wanted.</summary>
    public required Guid RightId { get; init; }

    /// <summary>
    /// The bitemporal as-of instant, an input: the resolver never reads a clock. The snapshot carries it unchanged, and the IP source
    /// builds its document as of this instant.
    /// </summary>
    public required Instant AsOf { get; init; }

    /// <summary>Who asks. The IP module's record security applies to this caller (ADR-003, OQ-2).</summary>
    public required FactCaller Caller { get; init; }

    /// <summary>
    /// The family a person names in a request, compared with the right's family now: a right that is not in it is
    /// <see cref="FactResolution.NotFound"/> (a family id never widens what the caller can read). A family of a job's payload or of a stored run is a record
    /// and is never put here: those reads name the right alone, and its family is the one in the facts (task 405ag).
    /// </summary>
    public Guid? FamilyId { get; init; }

    /// <summary>The source Action's id, stamped on the snapshot so one evaluation holds one snapshot. An id only (ADR-015).</summary>
    public string? ActionId { get; init; }
}

/// <summary>Which identity a fact read runs as (OQ-2, unified-access-control-r2 conditions, 2026-12-08).</summary>
public enum FactCallerKind
{
    /// <summary>A signed-in user's request: the source checks that user's access to the right, then reads app-only.</summary>
    User,

    /// <summary>
    /// A background run (ADR-004 queue, ADR-036 schedule) as the BFF managed identity. It may read walled rights; what it reads may
    /// flow only into writes on the same family or into outputs that obey section 3c of the conditions.
    /// </summary>
    BackgroundSystem,
}

/// <summary>The identity of a fact read. It travels to the source unchanged; the resolver never invents or widens it.</summary>
public sealed class FactCaller
{
    private FactCaller(FactCallerKind kind, ClaimsPrincipal? user)
    {
        Kind = kind;
        User = user;
    }

    /// <summary>Which identity the read runs as.</summary>
    public FactCallerKind Kind { get; }

    /// <summary>The signed-in user, for <see cref="FactCallerKind.User"/>; null for a background run.</summary>
    public ClaimsPrincipal? User { get; }

    /// <summary>A read for the signed-in user of the current request.</summary>
    public static FactCaller ForUser(ClaimsPrincipal user)
    {
        ArgumentNullException.ThrowIfNull(user);
        return new FactCaller(FactCallerKind.User, user);
    }

    /// <summary>A read by a background run as the BFF managed identity.</summary>
    public static FactCaller ForBackgroundRun() => new(FactCallerKind.BackgroundSystem, null);
}

/// <summary>The result of <see cref="IFactResolver.ResolveAsync"/>.</summary>
public enum FactResolutionStatus
{
    /// <summary>The right was read; <see cref="FactResolution.Snapshot"/> is set.</summary>
    Resolved,

    /// <summary>No such right, or the caller cannot read it (the two are indistinguishable).</summary>
    NotFound,
}

/// <summary>The outcome of one resolve: a snapshot, or not found.</summary>
public sealed class FactResolution
{
    private FactResolution(FactResolutionStatus status, FactSnapshot? snapshot)
    {
        Status = status;
        Snapshot = snapshot;
    }

    /// <summary>Not found, or not readable by the caller. One shared value, so the two cannot be told apart.</summary>
    public static FactResolution NotFound { get; } = new(FactResolutionStatus.NotFound, null);

    /// <summary>Whether the right was read.</summary>
    public FactResolutionStatus Status { get; }

    /// <summary>The snapshot when <see cref="Status"/> is <see cref="FactResolutionStatus.Resolved"/>; otherwise null.</summary>
    public FactSnapshot? Snapshot { get; }

    /// <summary>A resolved right.</summary>
    public static FactResolution Found(FactSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return new FactResolution(FactResolutionStatus.Resolved, snapshot);
    }
}
