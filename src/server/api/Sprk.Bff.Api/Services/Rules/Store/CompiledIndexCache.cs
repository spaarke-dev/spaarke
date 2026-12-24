using Spaarke.Rules.Bundles;
namespace Sprk.Bff.Api.Services.Rules.Store;

/// <summary>
/// The in-memory cache of compiled rule indexes (spaarke-rules-engine-r1 task 210, FR-13, ADR-009: in-memory only in R1; a distributed
/// cache is a later decision). Holds ONE index per tenant, the one for the latest key asked for: a request with a different key (a new
/// release, re-imported content, a new settings version) builds anew and the old index is dropped, so nothing stale is ever returned
/// and nothing accumulates. A key asked for again is served without building. Concurrent requests for one missing key share one build
/// (single flight); a failed build is not kept, so the next request builds again.
/// </summary>
/// <remarks>
/// <para>Component justification (CLAUDE.md section 11). (1) Existing: <c>IDistributedCache</c> wrappers (ADR-009), which serialise values
/// to bytes; a compiled index holds parsed rule trees and calendar sets, which are not serialisable and are cheap to hold once.
/// (2) Extension: none holds a value built from a release bundle with single-flight and drop-on-new-key. (3) Cost of doing nothing:
/// every evaluation reads the bundle from blob storage and recompiles ~50 rules, or two requests build the same index at once.</para>
/// </remarks>
public sealed class CompiledIndexCache
{
    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private int _builds;

    /// <summary>How many builds have started since the process began (the build counter the tests assert on).</summary>
    public int Builds => Volatile.Read(ref _builds);

    /// <summary>The cached index for <paramref name="key"/>, built once with <paramref name="build"/> when this key is not the tenant's current one.</summary>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> was cancelled (the shared build carries on for the other waiters).</exception>
    public async Task<CompiledRuleIndex> GetOrBuildAsync(
        CompiledIndexKey key, Func<CancellationToken, Task<CompiledRuleIndex>> build, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(build);
        ArgumentException.ThrowIfNullOrEmpty(key.Tenant);

        Entry entry;
        lock (_gate)
        {
            if (!_entries.TryGetValue(key.Tenant, out entry!) || (entry.Key != key && !ServesUnversioned(entry, key)))
            {
                // The build does not belong to the first caller: it must not stop when that caller's request is cancelled.
                var created = new Entry(key, new Lazy<Task<CompiledRuleIndex>>(() =>
                {
                    Interlocked.Increment(ref _builds);
                    return Task.Run(() => build(CancellationToken.None), CancellationToken.None);
                }));
                _entries[key.Tenant] = entry = created;
            }
        }

        try
        {
            return await entry.Index.Value.WaitAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            // A caller that stopped waiting (its token) leaves the shared build to the others. A build that itself failed - whatever
            // the fault, a timeout's TaskCanceledException included - is not kept: the next request builds again.
            var shared = entry.Index.Value;
            if (shared.IsCompleted && !shared.IsCompletedSuccessfully)
            {
                lock (_gate)
                {
                    if (_entries.TryGetValue(key.Tenant, out var current) && ReferenceEquals(current, entry))
                    {
                        _entries.Remove(key.Tenant);
                    }
                }
            }

            throw;
        }
    }

    /// <summary>Drops the tenant's index (the next request builds anew).</summary>
    public void Invalidate(string tenant)
    {
        lock (_gate)
        {
            _entries.Remove(tenant);
        }
    }

    /// <summary>
    /// The settings version of a caller that loads no settings (the interactive, provenance and office-notice paths; equal to
    /// <c>EvaluateActionJobHandler.UnversionedSettings</c>, pinned by a test).
    /// </summary>
    public const string UnversionedSettings = "none";

    /// <summary>
    /// True when an unversioned request (<see cref="UnversionedSettings"/>) can be served by the tenant's index of the same release and
    /// content under a real settings version (task 418). The compiled index does not depend on the settings (they are applied when a run
    /// executes), so the two are the same index; without this the one-entry cache would rebuild each time an evaluation job (versioned)
    /// and an interactive request (unversioned) alternate. A versioned request is never served an index of another version.
    /// </summary>
    private static bool ServesUnversioned(Entry entry, CompiledIndexKey key) =>
        string.Equals(key.SettingsVersion, UnversionedSettings, StringComparison.Ordinal)
        && string.Equals(entry.Key.ReleaseId, key.ReleaseId, StringComparison.Ordinal)
        && string.Equals(entry.Key.ContentHash, key.ContentHash, StringComparison.Ordinal);

    private sealed record Entry(CompiledIndexKey Key, Lazy<Task<CompiledRuleIndex>> Index);
}
