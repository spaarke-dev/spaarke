using Spaarke.Rules.Bundles;
using Sprk.Bff.Api.Services.Rules.Store;

namespace Sprk.Bff.Api.Services.Rules.Provenance;

/// <summary>
/// The verified bundles of releases that are NOT the applied one, for the provenance lookup (spaarke-rules-engine-r1 task 419 review F3): keyed
/// by (release id, content hash), so an entry can never answer for other bytes (a release's content is immutable once its hash is verified),
/// and bounded to <see cref="Capacity"/> entries, least recently used dropped first. Only an <see cref="VerifiedBundleOutcome.Ok"/> bundle is
/// kept: a missing, pending, quarantined or mismatched release is read again on the next call, so it is never answered from memory.
/// </summary>
/// <remarks>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <see cref="CompiledIndexCache"/> (one compiled index per tenant, the
/// applied release's, dropped on a new key; the provenance lookup uses it for the applied release), <c>IMemoryCache</c> (registered with no size
/// limit in this host, so it would hold every release ever asked for). (2) Extension: making <see cref="CompiledIndexCache"/> keep history would
/// break its "one index, nothing stale" contract the evaluator relies on. (3) Cost of doing nothing: every provenance call for a Task of an
/// earlier release downloads and re-verifies the whole bundle (about 3.5 MB) from storage.</para>
/// </remarks>
public sealed class VerifiedReleaseCache
{
    /// <summary>How many verified bundles are held at most (each holds one release's parsed content).</summary>
    public const int Capacity = 4;

    private readonly object _gate = new();
    private readonly LinkedList<(string Key, ReleaseBundleContent Content)> _entries = new();

    /// <summary>The verified content of (<paramref name="releaseId"/>, <paramref name="contentHash"/>), when held; a hit becomes the most recent.</summary>
    public bool TryGet(string releaseId, string contentHash, out ReleaseBundleContent content)
    {
        var key = KeyOf(releaseId, contentHash);
        lock (_gate)
        {
            for (var node = _entries.First; node is not null; node = node.Next)
            {
                if (string.Equals(node.Value.Key, key, StringComparison.Ordinal))
                {
                    _entries.Remove(node);
                    _entries.AddFirst(node);
                    content = node.Value.Content;
                    return true;
                }
            }
        }

        content = null!;
        return false;
    }

    /// <summary>Holds a VERIFIED bundle's content; the least recently used entry is dropped past <see cref="Capacity"/>.</summary>
    public void Add(string releaseId, string contentHash, ReleaseBundleContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        var key = KeyOf(releaseId, contentHash);
        lock (_gate)
        {
            for (var node = _entries.First; node is not null; node = node.Next)
            {
                if (string.Equals(node.Value.Key, key, StringComparison.Ordinal))
                {
                    _entries.Remove(node);
                    break;
                }
            }

            _entries.AddFirst((key, content));
            while (_entries.Count > Capacity)
            {
                _entries.RemoveLast();
            }
        }
    }

    /// <summary>How many bundles are held (for the tests).</summary>
    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _entries.Count;
            }
        }
    }

    private static string KeyOf(string releaseId, string contentHash)
    {
        ArgumentException.ThrowIfNullOrEmpty(releaseId);
        ArgumentException.ThrowIfNullOrEmpty(contentHash);
        return releaseId + "\n" + contentHash;
    }
}
