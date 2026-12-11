using System.Security.Claims;
using NodaTime;
using Sprk.Bff.Api.Services.Rules.Facts;

namespace Sprk.Bff.Api.Services.Rules.Intake.Gate;

/// <summary>
/// The read check of a candidate's right (task 500), answered by the fact resolver's own record-security stance (task 400, ADR-003): the
/// IP module checks the signed-in user's access to the right and answers "not found" for a right the user cannot read, the same value as one
/// that does not exist. No second access mechanism.
/// </summary>
/// <remarks>
/// <para><b>Lazy.</b> The resolver is taken from the service provider on use, not in the constructor: the fact selector refuses to be built
/// outside Development and Testing while the IP fact source (IP task 061) is not wired (<c>FactResolverSelector</c>), and a constructor
/// dependency would fail every consumer of the gate at build time. A resolver that cannot be built here is "unavailable" to the dispositions,
/// never "readable".</para>
/// <para><b>By user id.</b> The fact resolver takes a signed-in principal, not a user id, so <see cref="CanUserReadAsync"/> answers false: a reassignment
/// to a user whose access cannot be proven is refused (fail closed, <see cref="GateCodes.AssigneeInvalid"/>) until the adapter that reads a
/// system user's access (task notes, open item) replaces this.</para>
/// </remarks>
internal sealed class FactResolverCandidateAccess : ICandidateAccess
{
    private readonly IServiceProvider _services;
    private readonly TimeProvider _time;

    public FactResolverCandidateAccess(IServiceProvider services, TimeProvider time)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _time = time ?? throw new ArgumentNullException(nameof(time));
    }

    /// <inheritdoc />
    public async Task<bool> CanCallerReadAsync(Guid rightId, ClaimsPrincipal caller, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(caller);
        if (rightId == Guid.Empty)
            return false;

        IFactResolver resolver;
        try
        {
            resolver = _services.GetRequiredService<IFactResolver>();
        }
        catch (Exception ex) when (ex is InvalidOperationException)
        {
            throw new CandidateUnavailableException("The fact resolver cannot be built here.");
        }

        var result = await resolver.ResolveAsync(new FactRequest
        {
            RightId = rightId,
            AsOf = Instant.FromDateTimeOffset(_time.GetUtcNow()),
            Caller = FactCaller.ForUser(caller),
        }, ct).ConfigureAwait(false);
        return result.Status == FactResolutionStatus.Resolved;
    }

    /// <inheritdoc />
    public Task<bool> CanUserReadAsync(Guid rightId, Guid userId, CancellationToken ct) => Task.FromResult(false);
}
