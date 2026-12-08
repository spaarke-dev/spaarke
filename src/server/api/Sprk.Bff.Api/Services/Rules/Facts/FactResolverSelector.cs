using Microsoft.Extensions.Options;

namespace Sprk.Bff.Api.Services.Rules.Facts;

/// <summary>
/// The <see cref="IFactResolver"/> the engine uses: it owns the ADR-018 flag <c>Rules:Facts:IpAdapterEnabled</c> and sends each read to one
/// source. Flag off (the default): the fixture reader, and <see cref="IpFactResolver"/> is never called. Flag on: the IP adapter.
/// </summary>
/// <remarks>
/// The flag selects a source; it never bypasses authorization (ADR-018). Task 401 registers this class as <see cref="IFactResolver"/>
/// (with <see cref="IpFactResolver"/>, <see cref="FixtureFactResolver"/> and, once IP task 061 ships, an <see cref="IIpFactSource"/>).
/// </remarks>
public sealed class FactResolverSelector : IFactResolver
{
    private readonly IOptions<FactResolverOptions> _options;
    private readonly IpFactResolver _ip;
    private readonly FixtureFactResolver _fixture;

    /// <summary>Creates the selector.</summary>
    public FactResolverSelector(IOptions<FactResolverOptions> options, IpFactResolver ip, FixtureFactResolver fixture)
    {
        _options = options;
        _ip = ip;
        _fixture = fixture;
    }

    /// <inheritdoc />
    public Task<FactResolution> ResolveAsync(FactRequest request, CancellationToken cancellationToken = default) =>
        (_options.Value.IpAdapterEnabled ? (IFactResolver)_ip : _fixture).ResolveAsync(request, cancellationToken);
}
