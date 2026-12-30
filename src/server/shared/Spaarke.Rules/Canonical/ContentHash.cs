using System.Security.Cryptography;
using Spaarke.Rules.Model;

namespace Spaarke.Rules.Canonical;

/// <summary>
/// The content hash of a rule version: SHA-256 over its canonical JSON bytes (<see cref="CanonicalJson"/>), written
/// <c>sha256:</c> followed by 64 lowercase hexadecimal digits (71 characters; the stamp column holds 100).
/// </summary>
/// <remarks>
/// <para>The hash identifies a rule version in every stamp (FR-01, FR-17): rule key, version, release and content hash. Two
/// documents have the same hash exactly when their canonical bytes are equal: key order, whitespace and the spelling of a number
/// (1, 1.0, 1e0) do not matter; any change of a value, of an array element or of array order does.</para>
/// <para>It is independent of the host, the thread culture and the run.</para>
/// </remarks>
public static class ContentHash
{
    /// <summary>The algorithm prefix of every hash string.</summary>
    public const string Prefix = "sha256:";

    /// <summary>The number of hexadecimal digits after the prefix.</summary>
    public const int HexLength = 64;

    /// <summary>The content hash of a rule document (the hash of <see cref="CanonicalJson.Serialize(RuleDocument)"/>).</summary>
    public static string Compute(RuleDocument document) => OfCanonicalBytes(CanonicalJson.Serialize(document));

    /// <summary>
    /// The content hash of JSON text, with no model in between: the hash of <see cref="CanonicalJson.Canonicalize(string)"/>.
    /// For a valid rule document this equals <see cref="Compute(RuleDocument)"/> of the loaded document; it also serves content
    /// that has no model yet.
    /// </summary>
    public static string ComputeFromJson(string json) => OfCanonicalBytes(CanonicalJson.Canonicalize(json));

    /// <summary>The content hash of UTF-8 JSON (see <see cref="ComputeFromJson(string)"/>).</summary>
    public static string ComputeFromJson(ReadOnlyMemory<byte> utf8Json) => OfCanonicalBytes(CanonicalJson.Canonicalize(utf8Json));

    /// <summary>The hash string of bytes that are already canonical. Does not canonicalise.</summary>
    public static string OfCanonicalBytes(ReadOnlySpan<byte> canonicalUtf8) =>
        Prefix + Convert.ToHexStringLower(SHA256.HashData(canonicalUtf8));

    /// <summary>True when <paramref name="value"/> is a well-formed hash string: the prefix and 64 lowercase hexadecimal digits.</summary>
    public static bool IsWellFormed(string? value)
    {
        if (value is null || value.Length != Prefix.Length + HexLength || !value.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return false;
        }

        for (var i = Prefix.Length; i < value.Length; i++)
        {
            if (value[i] is not ((>= '0' and <= '9') or (>= 'a' and <= 'f')))
            {
                return false;
            }
        }

        return true;
    }
}
