using System.Text.Json;
using Spaarke.Rules.Canonical;
using Spaarke.Rules.Plans;

namespace Spaarke.Rules.Timeline;

/// <summary>
/// The JSON of a projection: written with the options every plan uses (camelCase, nulls omitted, enums by name, ISO dates), and
/// canonicalised (RFC 8785, <see cref="CanonicalJson"/>), so the same inputs give byte-identical output on every run, host and culture.
/// Write only: a projection is computed on read and never read back.
/// </summary>
public static class TimelineJson
{
    /// <summary>The projection as compact JSON, properties in declaration order. Not canonical: see <see cref="Canonical"/>.</summary>
    public static byte[] Serialize(TimelineProjection projection)
    {
        ArgumentNullException.ThrowIfNull(projection);
        return JsonSerializer.SerializeToUtf8Bytes(projection, PlanJson.Options);
    }

    /// <summary>The canonical UTF-8 bytes of a projection: stable across runs, hosts, cultures and property order.</summary>
    /// <exception cref="CanonicalJsonException">A string in the projection holds a lone surrogate.</exception>
    public static byte[] Canonical(TimelineProjection projection) => CanonicalJson.Canonicalize(Serialize(projection));
}
