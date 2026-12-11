using Microsoft.Extensions.Options;
using Sprk.Bff.Api.Services.Registration;

namespace Sprk.Bff.Api.Services.Rules.Facts;

/// <summary>What <see cref="SyntheticPortfolio.Decide"/> found. Only <see cref="Served"/> serves synthetic facts.</summary>
public enum SyntheticPortfolioDecision
{
    /// <summary><c>Rules:Facts:SyntheticPortfolio:Enabled</c> is not true (the default).</summary>
    Disabled,

    /// <summary>Enabled, but the allowlist is empty: refused.</summary>
    NoAllowlist,

    /// <summary>Enabled, but this BFF's own Dataverse environment is not on the allowlist (or is not configured, or not a usable URL): refused.</summary>
    EnvironmentNotAllowed,

    /// <summary>Enabled and this BFF's own Dataverse environment is on the allowlist: synthetic facts are served.</summary>
    Served,
}

/// <summary>
/// The development-only synthetic IP portfolio (spaarke-rules-engine-r1, DEV vertical slice before IP task 061 ships a real
/// <see cref="IIpFactSource"/>): a handful of plainly fake rights (<c>SYNTHETIC-US-PAT-0001</c>, ...) embedded in the BFF from
/// <c>content/docketing/synthetic/dev-portfolio/</c>, read by the fixture reader (<see cref="FixtureFactResolver.ForSyntheticPortfolio"/>).
/// </summary>
/// <remarks>
/// <para><b>The gate (fails closed).</b> Synthetic facts are served only when BOTH hold: <c>Rules:Facts:SyntheticPortfolio:Enabled</c> is
/// true, AND this BFF's own Dataverse environment is on <c>Rules:Facts:SyntheticPortfolio:AllowedEnvironmentUrls</c>. "Own environment" is
/// <c>Dataverse:ServiceUrl</c>, the URL every app-only Dataverse client of the BFF connects to (so the one the rules job reads Actions from
/// and writes runs and Tasks to), and also <c>Dataverse:EnvironmentUrl</c> when that is set: each configured one must be on the list. The
/// comparison is <see cref="RegistrationDataverseService.IsSameEnvironment"/> (scheme, host, port; an unusable URL is never "the same").
/// Anything else (switch off, empty list, URL missing or unusable, URL not listed) leaves the fact source exactly as before.</para>
/// <para><b>Visible.</b> The decision is made once (options and configuration are read when the singleton is built); the startup log names
/// the mode with counts only, and every rules run that read synthetic facts carries the run-level diagnostic <see cref="DiagnosticCode"/>.</para>
/// <para><b>Temporary.</b> Removed when IP task 061's <see cref="IIpFactSource"/> lands (notes/dev-synthetic-portfolio.md).</para>
/// </remarks>
public sealed class SyntheticPortfolio
{
    /// <summary>The run-level diagnostic code every run that read synthetic facts carries.</summary>
    public const string DiagnosticCode = "rules.facts.synthetic";

    /// <summary>The prefix of the embedded resources that hold the portfolio (one IP fact document per resource; see the BFF csproj).</summary>
    public const string ResourcePrefix = "Sprk.Bff.Api.Rules.SyntheticPortfolio.";

    /// <summary>This BFF's Dataverse URL key (every app-only Dataverse client of the BFF reads it).</summary>
    internal const string ServiceUrlKey = "Dataverse:ServiceUrl";

    /// <summary>The Dataverse options' URL key (<c>DataverseOptions.EnvironmentUrl</c>); checked too when set.</summary>
    internal const string EnvironmentUrlKey = "Dataverse:EnvironmentUrl";

    private readonly FixtureFactResolver _reader;

    /// <summary>Decides once, from the options and this BFF's own Dataverse URL(s).</summary>
    public SyntheticPortfolio(IOptions<FactResolverOptions> options, IConfiguration configuration)
        : this(options.Value.SyntheticPortfolio, configuration[ServiceUrlKey], configuration[EnvironmentUrlKey], EmbeddedDocuments)
    {
    }

    internal SyntheticPortfolio(
        SyntheticPortfolioOptions? options, string? serviceUrl, string? environmentUrl, Func<IEnumerable<(string Name, string Json)>> documents)
    {
        Decision = Decide(options, serviceUrl, environmentUrl);
        AllowedUrlCount = options?.AllowedEnvironmentUrls?.Count(url => !string.IsNullOrWhiteSpace(url)) ?? 0;
        var served = Decision == SyntheticPortfolioDecision.Served;
        _reader = FixtureFactResolver.ForSyntheticPortfolio(documents, () => served);
    }

    /// <summary>A portfolio that is never served (the decision is <see cref="SyntheticPortfolioDecision.Disabled"/>).</summary>
    public static SyntheticPortfolio Disabled { get; } = new(null, null, null, () => []);

    /// <summary>The decision.</summary>
    public SyntheticPortfolioDecision Decision { get; }

    /// <summary>True only when the decision is <see cref="SyntheticPortfolioDecision.Served"/>.</summary>
    public bool IsServed => Decision == SyntheticPortfolioDecision.Served;

    /// <summary>How many non-blank URLs the allowlist holds (a count, for the startup log; the URLs are never logged).</summary>
    public int AllowedUrlCount { get; }

    /// <summary>The reader over the portfolio. It refuses every read unless <see cref="IsServed"/>.</summary>
    public FixtureFactResolver Reader => _reader;

    /// <summary>
    /// The one decision: <see cref="SyntheticPortfolioDecision.Served"/> only when <paramref name="options"/> is enabled, its allowlist holds
    /// at least one URL, <paramref name="serviceUrl"/> names an environment on the list, and <paramref name="environmentUrl"/>, when set,
    /// does too. Pure.
    /// </summary>
    public static SyntheticPortfolioDecision Decide(SyntheticPortfolioOptions? options, string? serviceUrl, string? environmentUrl)
    {
        if (options is not { Enabled: true })
        {
            return SyntheticPortfolioDecision.Disabled;
        }

        var allowed = (options.AllowedEnvironmentUrls ?? []).Where(url => !string.IsNullOrWhiteSpace(url)).ToList();
        if (allowed.Count == 0)
        {
            return SyntheticPortfolioDecision.NoAllowlist;
        }

        bool Listed(string? url) => allowed.Any(entry => RegistrationDataverseService.IsSameEnvironment(entry, url));

        if (!Listed(serviceUrl))
        {
            return SyntheticPortfolioDecision.EnvironmentNotAllowed;
        }

        if (!string.IsNullOrWhiteSpace(environmentUrl) && !Listed(environmentUrl))
        {
            return SyntheticPortfolioDecision.EnvironmentNotAllowed;
        }

        return SyntheticPortfolioDecision.Served;
    }

    /// <summary>The portfolio documents embedded in this assembly, ordinal order of resource name (the name is the file name).</summary>
    internal static IEnumerable<(string Name, string Json)> EmbeddedDocuments()
    {
        var assembly = typeof(SyntheticPortfolio).Assembly;
        var documents = new List<(string Name, string Json)>();
        foreach (var name in assembly.GetManifestResourceNames()
                     .Where(n => n.StartsWith(ResourcePrefix, StringComparison.Ordinal) && n.EndsWith(".json", StringComparison.Ordinal))
                     .Order(StringComparer.Ordinal))
        {
            using var stream = assembly.GetManifestResourceStream(name)
                ?? throw new InvalidOperationException("The embedded resource '" + name + "' cannot be opened.");
            using var reader = new StreamReader(stream);
            documents.Add((name[ResourcePrefix.Length..], reader.ReadToEnd()));
        }

        return documents;
    }
}
