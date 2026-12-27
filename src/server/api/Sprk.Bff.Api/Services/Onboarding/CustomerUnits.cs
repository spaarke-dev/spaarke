using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;

namespace Sprk.Bff.Api.Services.Onboarding;

/// <summary>Whether a person's business unit is one of the customer's.</summary>
/// <param name="Inside">Null: it cannot be told, for the reason in <paramref name="Fault"/>.</param>
/// <param name="Fault">Why it cannot be told, for the log; it holds no id.</param>
/// <param name="IsConfiguration">True when the configured customer unit cannot be used, false when the person's unit chain cannot be read.</param>
internal readonly record struct CustomerUnitAnswer(bool? Inside, string? Fault = null, bool IsConfiguration = false)
{
    /// <summary>True when a read failed, whichever chain it was for: asking again may tell.</summary>
    public bool IsReadFailure { get; init; }
}

/// <summary>
/// The customer's business units: those with the same top business unit as the configured customer unit
/// (<see cref="ExternalAccessOptionsValidator.CustomerBusinessUnitKey"/>), as <see cref="ConfiguredOwnerTeam"/> tells it for a team. The one
/// rule for the acting user of <see cref="OwnerAnswersService"/> and the people of <see cref="PersonAnswersService"/>.
/// </summary>
/// <remarks>One instance per call: a top unit that was found is kept for the call, a fault is read again. The caller logs.</remarks>
internal sealed class CustomerUnits(IGenericEntityService dataverse, IConfiguration configuration)
{
    private readonly Dictionary<Guid, Guid> _topUnits = [];

    /// <summary>Whether <paramref name="businessUnitId"/> is in the customer's subtree. Cannot be told when the configured customer unit has
    /// no top business unit (not set, the root, missing, unreadable), or the person's own chain cannot be read. A person who sits in the root
    /// unit is in no customer unit.</summary>
    internal async Task<CustomerUnitAnswer> HoldAsync(Guid? businessUnitId, CancellationToken ct)
    {
        if (!Guid.TryParse(configuration[ExternalAccessOptionsValidator.CustomerBusinessUnitKey], out var customerUnit) || customerUnit == Guid.Empty)
            return new CustomerUnitAnswer(null, "NotSet", IsConfiguration: true);

        var customer = await TopUnitAsync(customerUnit, ct).ConfigureAwait(false);
        if (customer.Top is not { } customerTop)
            return new CustomerUnitAnswer(null, customer.Status, IsConfiguration: true) { IsReadFailure = customer.IsReadFailure };

        var person = businessUnitId is { } unit
            ? await TopUnitAsync(unit, ct).ConfigureAwait(false)
            : (Top: null, Status: "NoBusinessUnit", IsReadFailure: false);
        if (person.Top is { } top)
            return new CustomerUnitAnswer(top == customerTop);

        return person.Status == nameof(RestrictedContentOwnerTeamStatus.AnswerIsRootBusinessUnit)
            ? new CustomerUnitAnswer(false)
            : new CustomerUnitAnswer(null, person.Status) { IsReadFailure = person.IsReadFailure };
    }

    /// <summary>The top business unit above <paramref name="businessUnitId"/>, or null and why there is none: the status of
    /// <see cref="RestrictedContentOwnerTeam.CustomerTopBusinessUnitAsync"/>, or the fault that ended the walk. Only a top unit is kept for
    /// the call.</summary>
    private async Task<(Guid? Top, string Status, bool IsReadFailure)> TopUnitAsync(Guid businessUnitId, CancellationToken ct)
    {
        const string resolved = nameof(RestrictedContentOwnerTeamStatus.Resolved);
        if (_topUnits.TryGetValue(businessUnitId, out var known))
            return (known, resolved, false);

        try
        {
            var (top, status) = await RestrictedContentOwnerTeam.CustomerTopBusinessUnitAsync(dataverse, businessUnitId, ct).ConfigureAwait(false);
            if (top is { } found)
                _topUnits[businessUnitId] = found;
            return (top, status.ToString(), false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return (null, ex.GetType().Name, true);
        }
    }
}
