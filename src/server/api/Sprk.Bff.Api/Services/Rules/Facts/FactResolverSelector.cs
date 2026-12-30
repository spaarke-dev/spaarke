using Microsoft.Extensions.Options;

namespace Sprk.Bff.Api.Services.Rules.Facts;

/// <summary>
/// The <see cref="IFactResolver"/> the engine uses: it owns the ADR-018 flag <c>Rules:Facts:IpAdapterEnabled</c> and sends each read to one
/// source. Flag on: the IP adapter. Flag off: the synthetic portfolio when its gate holds (<see cref="SyntheticPortfolio"/>), otherwise the
/// fixture reader, and <see cref="IpFactResolver"/> is never called.
/// </summary>
/// <remarks>
/// The flag selects a source; it never bypasses authorization (ADR-018). Task 401 registers this class as <see cref="IFactResolver"/>
/// (with <see cref="IpFactResolver"/>, <see cref="FixtureFactResolver"/>, <see cref="SyntheticPortfolio"/> and, once IP task 061 ships, an
/// <see cref="IIpFactSource"/>). With the flag off outside Development and Testing, and the synthetic portfolio not served, the selector
/// cannot be built: the fixture reader would answer "not found" for every real right (review wave 4a, R4a-6), so it fails where it is
/// selected, with the reason. The synthetic portfolio is chosen only when <see cref="SyntheticPortfolio.IsServed"/> (its switch AND this
/// BFF's Dataverse environment on its allowlist); its reader checks the same gate again on every read.
/// </remarks>
public sealed class FactResolverSelector : IFactResolver
{
    private readonly IFactResolver _selected;

    /// <summary>Creates the selector with no synthetic portfolio (as <see cref="SyntheticPortfolio.Disabled"/>).</summary>
    /// <exception cref="InvalidOperationException">The flag is off and the environment is not Development or Testing.</exception>
    public FactResolverSelector(IOptions<FactResolverOptions> options, IpFactResolver ip, FixtureFactResolver fixture)
        : this(options, ip, fixture, SyntheticPortfolio.Disabled)
    {
    }

    /// <summary>Creates the selector.</summary>
    /// <exception cref="InvalidOperationException">The flag is off, the synthetic portfolio is not served, and the environment is not Development or Testing.</exception>
    public FactResolverSelector(IOptions<FactResolverOptions> options, IpFactResolver ip, FixtureFactResolver fixture, SyntheticPortfolio synthetic)
    {
        ArgumentNullException.ThrowIfNull(synthetic);
        if (options.Value.IpAdapterEnabled)
        {
            _selected = ip;
            Source = FactSource.Ip;
        }
        else if (synthetic.IsServed)
        {
            synthetic.Reader.EnsureServesThisEnvironment();
            _selected = synthetic.Reader;
            Source = FactSource.Synthetic;
        }
        else
        {
            fixture.EnsureServesThisEnvironment();
            _selected = fixture;
            Source = FactSource.Fixture;
        }
    }

    /// <summary>The source every read goes to.</summary>
    public FactSource Source { get; }

    /// <inheritdoc />
    public Task<FactResolution> ResolveAsync(FactRequest request, CancellationToken cancellationToken = default) =>
        _selected.ResolveAsync(request, cancellationToken);
}
