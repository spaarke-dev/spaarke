using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Store;

namespace Sprk.Bff.Api.Services.Rules.Closures;

/// <summary>
/// The rules release in force as a close reads it (<see cref="ClosureRelease"/>): the one read of it for the closing route (<see cref="ClosureService"/>) and for the
/// check every other path asks before it completes an event (<see cref="RenewalTaskCloseGuard"/>), so both judge a Task by the same release.
/// </summary>
/// <remarks>
/// <para><b>Answers.</b> The release; null when none is applied or it cannot be loaded now; a fault is thrown. Nothing is remembered here: the rule store keeps the
/// built release and reads which one is applied each time.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: this was a private method of <see cref="ClosureService"/>; the rule store answers a
/// compiled index, not a <see cref="ClosureRelease"/>. (2) Extension: the service cannot be handed to the event routes and update writers, which need the release and
/// nothing else of it, and a second method that loads it would be a second reading. (3) Cost of doing nothing: #4428 requires every completion of a Task whose type
/// records an Action to record it, and the check that keeps to this needs the release.</para>
/// <para>Public only because <c>DataverseUpdateHandler</c>, <c>RecordUpdateService</c> and the chat update tool take it in a public constructor.</para>
/// </remarks>
public sealed class ClosureReleaseInForce
{
    private readonly IServiceProvider _services;

    /// <param name="services">The scope the rule store is resolved from, at each read.</param>
    public ClosureReleaseInForce(IServiceProvider services) => _services = services ?? throw new ArgumentNullException(nameof(services));

    /// <summary>Test seam: another source of the release (null, production: the rule store's applied release).</summary>
    internal Func<CancellationToken, Task<ClosureRelease?>>? Source { get; init; }

    /// <summary>The release in force, or null when there is none to read now. A fault is thrown.</summary>
    internal async Task<ClosureRelease?> ReadAsync(CancellationToken ct)
    {
        if (Source is { } source)
            return await source(ct).ConfigureAwait(false);

        var load = await _services.GetRequiredService<RuleStore>()
            .LoadCurrentAsync(EvaluateActionJobHandler.TenantKey, EvaluateActionJobHandler.UnversionedSettings, ct).ConfigureAwait(false);
        return load.State == RuleStoreLoadState.Loaded && load.Index is { } index ? ClosureRelease.From(index.Content) : null;
    }
}
