using NodaTime;
using Sprk.Bff.Api.Services.Rules.Facts;

namespace Sprk.Bff.Api.Services.Rules.Evaluation;

/// <summary>
/// The IP facts source until IP task 061 ships its own (spaarke-rules-engine-r1 task 400 hand-off): it answers every right not found, so
/// the container can build <see cref="IpFactResolver"/> and the evaluation job reports "facts unavailable" for a run instead of failing to
/// start. Registered with <c>TryAdd</c> in <c>RulesModule.Evaluation.cs</c>; IP's implementation of <see cref="IIpFactSource"/> replaces it.
/// With <c>Rules:Facts:IpAdapterEnabled</c> off (the default) it is never called.
/// </summary>
internal sealed class UnavailableIpFactSource : IIpFactSource
{
    /// <inheritdoc />
    public Task<IpFactReadResult> ReadAsync(Guid rightId, Instant asOf, FactCaller caller, CancellationToken cancellationToken = default) =>
        Task.FromResult(IpFactReadResult.NotFound);
}
