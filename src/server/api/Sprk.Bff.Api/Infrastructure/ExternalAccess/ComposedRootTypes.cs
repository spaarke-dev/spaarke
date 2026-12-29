using System.Collections.Frozen;

namespace Sprk.Bff.Api.Infrastructure.ExternalAccess;

/// <summary>The sets of grant root types a request composes (#4817). Immutable.</summary>
public static class ExternalRootTypes
{
    /// <summary>Project, matter and work assignment: what is composed unless a route declares less.</summary>
    public static IReadOnlySet<ExternalGrantRootType> All { get; } = Enum.GetValues<ExternalGrantRootType>().ToFrozenSet();

    /// <summary>No root type: the route reads no record scope.</summary>
    public static IReadOnlySet<ExternalGrantRootType> None { get; } = FrozenSet<ExternalGrantRootType>.Empty;

    /// <summary>Exactly <paramref name="types"/>; at least one (<see cref="None"/> is stated by name).</summary>
    public static IReadOnlySet<ExternalGrantRootType> Of(params ExternalGrantRootType[] types)
    {
        ArgumentNullException.ThrowIfNull(types);
        if (types.Length == 0)
            throw new ArgumentException("State at least one root type, or use None.", nameof(types));
        return types.ToFrozenSet();
    }
}

/// <summary>
/// #4817 rule 3: a read of a root type this request did not compose. The caller's access to it is UNKNOWN, not empty, so it is
/// never answered as "no records": it fails the request (<c>CallerPrincipalAuthorizationFilter</c> answers 500), and every
/// catch-all between a principal read and the response lets it through. It means a declaration is narrower than its route.
/// </summary>
/// <remarks>Derives from <see cref="Exception"/> only: handlers map InvalidOperationException and ArgumentException to a 4xx.</remarks>
public sealed class RootTypeNotComposedException : Exception
{
    public RootTypeNotComposedException(string member, IReadOnlySet<ExternalGrantRootType> composed)
        : base($"{member} was read, but this request composed only [{string.Join(", ", composed.Order())}].")
    {
        Member = member;
    }

    /// <summary>The principal member that was read.</summary>
    public string Member { get; }
}

/// <summary>
/// The root types one request needs composed (#4817): a fixed set, or decided by the caller once sign-in is resolved
/// (<see cref="ByCaller"/>, rule 8). The default everywhere is <see cref="All"/>.
/// </summary>
public sealed class RootTypesNeeded
{
    private readonly IReadOnlySet<ExternalGrantRootType>? _fixed;

    private RootTypesNeeded(IReadOnlySet<ExternalGrantRootType>? types) => _fixed = types;

    /// <summary>All three.</summary>
    public static RootTypesNeeded All { get; } = new(ExternalRootTypes.All);

    /// <summary>None.</summary>
    public static RootTypesNeeded None { get; } = new(ExternalRootTypes.None);

    /// <summary>
    /// The record-tab entitlement's need (<c>ModuleEntitlementResolver.IsGrantedWorkforceContact</c>). A CIAM contact: none. A
    /// workforce contact: all three. A systemuser: all three when it has a separate linked home contact
    /// (<see cref="WorkforcePrincipal.HasSeparateLinkedHomeContact"/>), otherwise none.
    /// </summary>
    public static RootTypesNeeded ByCaller { get; } = new(types: null);

    /// <summary>Exactly <paramref name="types"/>.</summary>
    public static RootTypesNeeded Of(IReadOnlySet<ExternalGrantRootType> types) =>
        new(types ?? throw new ArgumentNullException(nameof(types)));

    /// <summary>The fixed set; null for <see cref="ByCaller"/>.</summary>
    public IReadOnlySet<ExternalGrantRootType>? Fixed => _fixed;

    internal IReadOnlySet<ExternalGrantRootType> ForCiamContact() => _fixed ?? ExternalRootTypes.None;

    internal IReadOnlySet<ExternalGrantRootType> ForWorkforce(WorkforcePrincipal principal)
    {
        ArgumentNullException.ThrowIfNull(principal);
        return _fixed
            ?? (principal.IsSystemUser && !principal.HasSeparateLinkedHomeContact ? ExternalRootTypes.None : ExternalRootTypes.All);
    }
}
