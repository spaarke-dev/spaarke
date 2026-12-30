using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Spaarke.Rules.Data;

/// <summary>What a reader has to know of a stored Decision Record (<c>sprk_decisionrecord</c>). The BFF's writer takes them from here.</summary>
internal static class DecisionRecordRow
{
    /// <summary>The column Dataverse stamps with the identity that created the record.</summary>
    internal const string CreatedByColumn = "createdby";

    /// <summary>The one reinstatement code: a right closed as lapsed is put back in an active stage after the office's decision.</summary>
    internal const string IpReinstateCode = "ip-reinstate";

    /// <summary>THE derivation of a keyed Decision Record's primary id from its idempotency key, and from nothing else: the first 16 bytes of the SHA-256
    /// of the key under its own prefix; never the raw key.</summary>
    internal static Guid DecisionRecordIdOf(Guid key) =>
        new(SHA256.HashData(Encoding.UTF8.GetBytes("decision-record-id:" + key.ToString("D", CultureInfo.InvariantCulture))).AsSpan(0, 16));
}

/// <summary>
/// spaarke-ip-module-r1 task 064 slice R1a: the ONE key of a reinstatement's Decision Record, deterministic from the right and the row version the
/// caller saw. That version is the right's own when the first request runs (a different one is refused before anything is written), so a repeat of
/// the same request finds the record from the version it sends, although the first request moved the right's version. A later reinstatement of the
/// same right reads another version, so it has a record of its own. The prefix (<c>ip-reinstate-dr-</c>) differs from every other key's.
/// </summary>
internal static class IpReinstateDecisionKey
{
    /// <summary>The key as text: <c>ip-reinstate-dr-sprk_ipright-{rightId}-{rowVersion}</c>.</summary>
    public static string Of(Guid rightId, string rowVersion) =>
        $"ip-reinstate-dr-sprk_ipright-{rightId.ToString("D", CultureInfo.InvariantCulture)}-{rowVersion}";

    /// <summary>The key as a <see cref="Guid"/> (the first 16 bytes of its SHA-256), the form <c>sprk_steps</c> keeps a review id in.</summary>
    public static Guid IdOf(Guid rightId, string rowVersion) =>
        new(SHA256.HashData(Encoding.UTF8.GetBytes(Of(rightId, rowVersion))).AsSpan(0, 16));

    /// <summary>The Decision Record's primary id: THE one derivation, for the write, the repeat and the trust check.</summary>
    public static Guid RecordIdOf(Guid rightId, string rowVersion) => DecisionRecordRow.DecisionRecordIdOf(IdOf(rightId, rowVersion));
}
