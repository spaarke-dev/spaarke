using Sprk.Onboarding.Job.Stages;

namespace Sprk.Onboarding.Job.Mapping.Users;

/// <summary>
/// Which business units are the customer's: those under the same top business unit as the customer's unit, as the owner-answers route
/// judges an acting user. A user outside them gets no person field and is no acting user.
/// </summary>
public interface ICustomerUnitRule
{
    /// <summary>Those of <paramref name="businessUnits"/> that are the customer's.</summary>
    /// <exception cref="StageRefusedException">It cannot be told; never an answer in its place.</exception>
    Task<IReadOnlySet<Guid>> CustomerUnitsAmongAsync(IReadOnlyCollection<Guid> businessUnits, CancellationToken ct);
}

/// <summary>
/// The job has no unit rule yet: the route's stands in the BFF, which the job does not reference (ADR-052). Until one the job can
/// reach is registered, a run whose map names a user of the environment stops.
/// </summary>
internal sealed class MissingCustomerUnitRule : ICustomerUnitRule
{
    public Task<IReadOnlySet<Guid>> CustomerUnitsAmongAsync(IReadOnlyCollection<Guid> businessUnits, CancellationToken ct) =>
        throw new StageRefusedException(UserCodes.UnitRuleMissing);
}
