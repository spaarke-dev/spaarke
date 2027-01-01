using System.Text.Json;
using NodaTime;

namespace Sprk.Bff.Api.Services.Rules.Facts;

/// <summary>
/// The engine's side of the in-process seam to the IP module's facts service (IP task 061, <c>GET /api/ip/rights/{id}/facts</c>; IP OQ-1
/// recommends an in-process interface, owner decision OQ-2, 2026-12-08). It returns the contract document <c>IpRightFacts</c> as JSON, the
/// same shape the IP endpoint serves, so the engine consumes the contract and does not re-implement the read.
/// </summary>
/// <remarks>
/// <para>
/// Implemented by the IP module (or by a thin adapter over its read model) once task 061 merges; until then no implementation is registered
/// and the ADR-018 flag keeps <see cref="IpFactResolver"/> off. The implementation owns record security:
/// </para>
/// <list type="bullet">
/// <item><description>For <see cref="FactCallerKind.User"/> it checks that user's access to the right and reads app-only (no OBO to Dataverse, ADR-028).</description></item>
/// <item><description>For <see cref="FactCallerKind.BackgroundSystem"/> it reads as the BFF managed identity, walled rights included.</description></item>
/// <item><description>A right the caller cannot read answers <see cref="IpFactReadStatus.Forbidden"/> or <see cref="IpFactReadStatus.NotFound"/>; the resolver turns both into one not-found result.</description></item>
/// </list>
/// </remarks>
public interface IIpFactSource
{
    /// <summary>Reads the facts document of <paramref name="rightId"/> as of <paramref name="asOf"/>, as <paramref name="caller"/>.</summary>
    Task<IpFactReadResult> ReadAsync(Guid rightId, Instant asOf, FactCaller caller, CancellationToken cancellationToken = default);
}

/// <summary>
/// The right names a family and that family cannot be read now: its row does not come back, or the read faults (spaarke-rules-engine-r1 task 405ag, slice 6).
/// It is "try again", so it is thrown: never a document that says the right has no family, and never <see cref="IpFactReadStatus.NotFound"/>. A user gets it
/// only after the checks that the person may read the right and that family, so it says nothing about a record the person may not read.
/// </summary>
/// <remarks>Component justification (CLAUDE.md section 11): (1) Existing: any other fault of the read is thrown as it is. (2) Extension: a plain fault cannot be
/// told from a defect, so the preview, the timeline and the renewal check could not answer "try again" for this one alone. (3) Cost of doing nothing:
/// "try again" could be told neither from "no family" nor from a defect.</remarks>
internal sealed class IpFamilyUnreadException : Exception
{
    public IpFamilyUnreadException(Exception? cause = null)
        : base("The right's family cannot be read now.", cause)
    {
    }

    /// <summary>The read was answered and there is no such row. False: it faulted.</summary>
    internal bool RowNotFound => InnerException is null;
}

/// <summary>How a read ended.</summary>
public enum IpFactReadStatus
{
    /// <summary>The document is set.</summary>
    Found,

    /// <summary>No such right.</summary>
    NotFound,

    /// <summary>The right exists and the caller may not read it.</summary>
    Forbidden,
}

/// <summary>The outcome of <see cref="IIpFactSource.ReadAsync"/>.</summary>
public sealed class IpFactReadResult
{
    private IpFactReadResult(IpFactReadStatus status, JsonElement? document)
    {
        Status = status;
        Document = document;
    }

    /// <summary>How the read ended.</summary>
    public IpFactReadStatus Status { get; }

    /// <summary>The <c>IpRightFacts</c> document when <see cref="Status"/> is <see cref="IpFactReadStatus.Found"/>.</summary>
    public JsonElement? Document { get; }

    /// <summary>A read right.</summary>
    public static IpFactReadResult Found(JsonElement document) => new(IpFactReadStatus.Found, document);

    /// <summary>No such right.</summary>
    public static IpFactReadResult NotFound { get; } = new(IpFactReadStatus.NotFound, null);

    /// <summary>The caller may not read the right.</summary>
    public static IpFactReadResult Forbidden { get; } = new(IpFactReadStatus.Forbidden, null);
}
