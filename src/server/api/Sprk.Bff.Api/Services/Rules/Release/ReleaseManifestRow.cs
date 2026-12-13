using System.Security.Cryptography;
using System.Text;
using Microsoft.Xrm.Sdk;
using Spaarke.Rules.Canonical;

namespace Sprk.Bff.Api.Services.Rules.Release;

/// <summary>
/// The release-manifest row of a rules release (spaarke-rules-engine-r1 task 302; <c>notes/policy-store-fit.md</c> 4.2, U-06 approved
/// 2026-12-09 with the reviewers' conditions): one <c>sprk_ruleset</c> row per imported release bundle, scope Official, domain
/// Docketing. Columns added by <c>scripts/rules/Deploy-RulesPolicyStoreSchema.ps1</c>; the writer (the release-import service) and the
/// reader (the engine's release load) are later tasks and take the row id and the content-hash read from here.
/// </summary>
/// <remarks>
/// <para><b>Row id.</b> No alternate key: the id is a version-5 (SHA-1) UUID of (domain, release id) in the rules engine's OWN
/// namespace <see cref="RowIdNamespace"/> (ebilling-r1 review condition 2(a): never <c>ProcedureAssignmentService.RowIdNamespace</c>), so
/// a retried import lands on the same row and no billing-derived id can ever equal a release row's id.</para>
/// <para><b>Content hash fails closed.</b> The release columns are field-secured (BFF-write-only). A caller without the read grant reads
/// a secured column as null, so <see cref="TryReadContentHash"/> treats null, empty, a non-string value and a malformed hash alike: no
/// hash, the release is not loadable (ebilling-r1 review condition 2(b); ontology-r1 review Q8 note on null reads).</para>
/// </remarks>
public static class ReleaseManifestRow
{
    /// <summary><c>sprk_ruleset.sprk_scope</c> Official: the manifest of one release bundle (task 302; ebilling-r1 accepted the value).</summary>
    public const int ScopeOfficial = 100000004;

    /// <summary>The bundle manifest's release id, e.g. <c>docketing/us/2027.Q1.1</c> (Text 100).</summary>
    public const string ReleaseIdColumn = "sprk_releaseid";

    /// <summary>The human release label, e.g. <c>2027.Q1.1</c> (Text 50).</summary>
    public const string VersionLabelColumn = "sprk_versionlabel";

    /// <summary><c>sha256:</c> and 64 lower-case hex digits of the canonical bundle (Text 100).</summary>
    public const string ContentHashColumn = "sprk_contenthash";

    /// <summary>The rule-schema version the bundle was built against (Text 20).</summary>
    public const string SchemaVersionColumn = "sprk_schemaversion";

    /// <summary>Record time: when this release became the applied one (Date and time).</summary>
    public const string AppliedOnColumn = "sprk_appliedon";

    /// <summary>The approver of the apply (Lookup to <c>systemuser</c>).</summary>
    public const string AppliedByColumn = "sprk_appliedby";

    /// <summary>The longest release id the column holds.</summary>
    public const int ReleaseIdMaxLength = 100;

    /// <summary>The rules engine's namespace for deterministic <c>sprk_ruleset</c> row ids. Its own value: never another service's.</summary>
    public static readonly Guid RowIdNamespace = new("6f1d3b2a-8c4e-4a97-b5d0-2e7c9a41f638");

    /// <summary>The deterministic <c>sprk_ruleset</c> id of the release <paramref name="releaseId"/> of <paramref name="domain"/>.</summary>
    /// <exception cref="ArgumentException">A blank or over-long release id, or one with surrounding white space (two spellings of one
    /// release would otherwise get two rows).</exception>
    public static Guid RuleSetIdFor(int domain, string releaseId)
    {
        RequireReleaseId(releaseId);
        return DerivedId($"rules-release-{domain.ToString(System.Globalization.CultureInfo.InvariantCulture)}-{releaseId}");
    }

    /// <summary>
    /// The deterministic <c>sprk_storedfile</c> id of the release bundle of <paramref name="releaseId"/> in <paramref name="domain"/>
    /// (task 210): the same rules-engine namespace as <see cref="RuleSetIdFor"/> and a different name, so a retried import meets the
    /// row and blob its first attempt left, and the reader opens the bundle by id without a query.
    /// </summary>
    /// <exception cref="ArgumentException">As <see cref="RuleSetIdFor"/>.</exception>
    public static Guid BundleFileIdFor(int domain, string releaseId)
    {
        RequireReleaseId(releaseId);
        return DerivedId($"rules-release-bundle-{domain.ToString(System.Globalization.CultureInfo.InvariantCulture)}-{releaseId}");
    }

    /// <summary>
    /// The deterministic <c>sprk_storedfile</c> id of the release manifest of <paramref name="releaseId"/> in <paramref name="domain"/>
    /// (task 210). The manifest is stored beside its bundle so that every load can run <c>ReleaseManifest.FindBundleMismatch</c> again
    /// (task 201: on import AND on every load), not only the hash check against the row.
    /// </summary>
    /// <exception cref="ArgumentException">As <see cref="RuleSetIdFor"/>.</exception>
    public static Guid ManifestFileIdFor(int domain, string releaseId)
    {
        RequireReleaseId(releaseId);
        return DerivedId($"rules-release-manifest-{domain.ToString(System.Globalization.CultureInfo.InvariantCulture)}-{releaseId}");
    }

    /// <summary>
    /// The deterministic <c>sprk_eventtype_ref</c> id of the catalog type <paramref name="code"/> of <paramref name="kind"/> (task 301;
    /// the same rules-engine namespace, a different name). The catalog sync creates a row under this id, so two syncs that both find the
    /// code missing create ONE row (the second create is refused by the platform), as the release rows are. The two kinds are separate
    /// code namespaces, so the kind is part of the name.
    /// </summary>
    /// <exception cref="ArgumentException">A blank code, or one with surrounding white space.</exception>
    public static Guid EventTypeIdFor(int kind, string code)
    {
        if (string.IsNullOrWhiteSpace(code) || code.Trim().Length != code.Length)
        {
            throw new ArgumentException("A catalog code is required and has no surrounding white space.", nameof(code));
        }

        return DerivedId($"rules-eventtype-{kind.ToString(System.Globalization.CultureInfo.InvariantCulture)}-{code}");
    }

    /// <summary>
    /// The deterministic <c>sprk_rulesimulation</c> id of the recalculation change set of run <paramref name="runId"/> (task 413a-2; the
    /// same rules-engine namespace, a different name; <c>docs/data-model/sprk_rulesimulation.md</c>: "a deterministic GUID computed from the
    /// run id"), so a retried store meets the row its first attempt wrote.
    /// </summary>
    /// <exception cref="ArgumentException">An empty run id.</exception>
    public static Guid RecalculationSimulationIdFor(Guid runId)
    {
        RequireRunId(runId);
        return DerivedId($"rules-recalculation-{runId:D}");
    }

    /// <summary>
    /// The deterministic <c>sprk_storedfile</c> id of the per-line report of the recalculation change set of run <paramref name="runId"/>
    /// (task 413a-2): a retried store meets the file its first attempt staged, and the reader opens the report by id without a query.
    /// </summary>
    /// <exception cref="ArgumentException">An empty run id.</exception>
    public static Guid RecalculationReportFileIdFor(Guid runId)
    {
        RequireRunId(runId);
        return DerivedId($"rules-recalculation-report-{runId:D}");
    }

    private static void RequireRunId(Guid runId)
    {
        if (runId == Guid.Empty)
        {
            throw new ArgumentException("A run id is required.", nameof(runId));
        }
    }

    private static void RequireReleaseId(string releaseId)
    {
        if (string.IsNullOrWhiteSpace(releaseId) || releaseId.Trim().Length != releaseId.Length)
        {
            throw new ArgumentException("A release id is required and has no surrounding white space.", nameof(releaseId));
        }

        if (releaseId.Length > ReleaseIdMaxLength)
        {
            throw new ArgumentException($"A release id is at most {ReleaseIdMaxLength} characters.", nameof(releaseId));
        }
    }

    /// <summary>True only when the row carries a well-formed content hash (<see cref="ContentHash.IsWellFormed"/>). A null read (no
    /// read grant on the secured column, or never written), an empty or non-string value, and a malformed hash all return false.</summary>
    public static bool TryReadContentHash(Entity row, out string contentHash)
    {
        ArgumentNullException.ThrowIfNull(row);
        contentHash = string.Empty;
        if (!row.Attributes.TryGetValue(ContentHashColumn, out var value) || value is not string text || !ContentHash.IsWellFormed(text))
        {
            return false;
        }

        contentHash = text;
        return true;
    }

    /// <summary>
    /// The <c>sprk_policy</c> id of the docketing settings policy <c>DK-SETTINGS</c> (task 418): the version-5 UUID of
    /// <c>docketing-settings-policy</c> in <see cref="RowIdNamespace"/>, the same id the H12b seeder of task 304 writes
    /// (<c>DataverseWebApiDocketingSettingsSeeder.PolicyId</c>, pinned by the tests), so the BFF and the seeder can never create two.
    /// </summary>
    public static Guid DocketingSettingsPolicyId { get; } = DerivedId("docketing-settings-policy");

    /// <summary>
    /// The <c>sprk_policyversion</c> id of version <paramref name="versionNumber"/> of <c>DK-SETTINGS</c> (task 418): the version-5 UUID of
    /// <c>docketing-settings-policy-v{n}</c>. Version 1 is the seeder's <c>VersionOneId</c>; two requests that take the same next number
    /// meet the same id, so the second create fails instead of writing a second version N.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="versionNumber"/> is not positive.</exception>
    public static Guid DocketingSettingsVersionIdFor(int versionNumber)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(versionNumber);
        return DerivedId("docketing-settings-policy-v" + versionNumber.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>A version-5 UUID (SHA-1, RFC 9562) of <paramref name="name"/> in <see cref="RowIdNamespace"/>.</summary>
    private static Guid DerivedId(string name)
    {
        var text = Encoding.UTF8.GetBytes(name);
        var input = new byte[16 + text.Length];
        RowIdNamespace.ToByteArray(bigEndian: true).CopyTo(input, 0);
        text.CopyTo(input, 16);

        var bytes = SHA1.HashData(input)[..16];
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x50);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes, bigEndian: true);
    }
}
