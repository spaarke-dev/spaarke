using Spaarke.Rules.SignalMap;
using Sprk.Bff.Api.Services.Rules.Store;

namespace Sprk.Bff.Api.Services.Rules.Intake.OfficeNotice;

/// <summary>
/// spaarke-rules-engine-r1 task 505 (task 115: build one <see cref="SignalMapResolver"/> per content release and do not rebuild it per
/// request). Holds the resolver of the release in force for the synchronous, singleton detector. It is filled from the rules store by
/// <see cref="OfficeNoticeProcessor"/> (which already runs in a scope that can read the store) and from nowhere else.
/// </summary>
/// <remarks>
/// A release whose files are not readable yet (<see cref="RuleStoreLoadState.Pending"/>) keeps what is held; no release, or a release that
/// cannot be loaded, clears it (fail closed: with no map the detector places nothing). A rebuilt release is told apart by its id and
/// content hash, so a store read that returns the same release is free.
/// </remarks>
internal sealed class OfficeSignalMapSource
{
    private sealed record Held(string ReleaseId, string ContentHash, SignalMapResolver Resolver);

    private volatile Held? _held;

    /// <summary>The resolver of the release in force, or null when none has been published (the detector then places nothing).</summary>
    public SignalMapResolver? Current => _held?.Resolver;

    /// <summary>Takes what the store answered; returns the resolver now held (null when none).</summary>
    public SignalMapResolver? Publish(RuleStoreLoad load)
    {
        ArgumentNullException.ThrowIfNull(load);
        switch (load.State)
        {
            case RuleStoreLoadState.Loaded when load.Index is { } index && load.Release is { ReleaseId: { Length: > 0 } releaseId, ContentHash: { Length: > 0 } hash }:
                var held = _held;
                if (held is not null && held.ReleaseId == releaseId && held.ContentHash == hash)
                {
                    return held.Resolver;
                }

                var resolver = new SignalMapResolver(index.Content.SignalMaps);
                _held = new Held(releaseId, hash, resolver);
                return resolver;

            case RuleStoreLoadState.Pending:
                return _held?.Resolver;

            default:
                _held = null;
                return null;
        }
    }
}
