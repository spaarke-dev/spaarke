namespace Sprk.Bff.Api.Services.Rules.Facts;

/// <summary>
/// Reads a right's facts from the IP module's facts service through <see cref="IIpFactSource"/> (IP fact contract 1.x; IP task 061).
/// It is reached only through <see cref="FactResolverSelector"/>, behind the ADR-018 flag <c>Rules:Facts:IpAdapterEnabled</c>.
/// </summary>
/// <remarks>
/// The caller's identity goes to the source unchanged, so the IP module's record security applies (ADR-003). A right the source reports as
/// not found or forbidden is one result, <see cref="FactResolution.NotFound"/>: no existence signal, no partial facts. Logs carry ids and
/// outcome codes only (ADR-015).
/// </remarks>
public sealed class IpFactResolver : IFactResolver
{
    private readonly IIpFactSource _source;
    private readonly ILogger<IpFactResolver> _logger;

    /// <summary>Creates the resolver over the IP module's facts source.</summary>
    public IpFactResolver(IIpFactSource source, ILogger<IpFactResolver> logger)
    {
        _source = source;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<FactResolution> ResolveAsync(FactRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var read = await _source.ReadAsync(request.RightId, request.AsOf, request.Caller, cancellationToken).ConfigureAwait(false);
        if (read.Status != IpFactReadStatus.Found || read.Document is not { } document)
        {
            _logger.LogDebug("Rules facts: right {RightId} not readable (outcome {Outcome}).", request.RightId, "rules.facts.notFound");
            return FactResolution.NotFound;
        }

        var resolution = IpFactMapper.Resolve(document, request, FactSource.Ip);
        if (resolution.Status != FactResolutionStatus.Resolved)
        {
            // The source answered for another right or family than asked: a source defect, never an answer to hand on.
            _logger.LogWarning("Rules facts: the IP source answered a different right or family than {RightId} (outcome {Outcome}).", request.RightId, "rules.facts.mismatch");
        }

        return resolution;
    }
}
