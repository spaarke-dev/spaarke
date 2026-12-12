// -----------------------------------------------------------------------------
// ProductContentOwnerRoleDefinition.cs
//
// H7b S31 — L2's reader of config/product-content-owner-role.json, THE definition of the memberless Owner team "Spaarke
// Product Content Owners" in the ROOT business unit and its "Product Content Owner" role (spaarke-rules-engine-r1 Q-700-1,
// owner 2026-12-10; uac-r2 conditions of the same date). The BFF's release importer owns every Official rules release row
// (sprk_ruleset) and its bundle (sprk_storedfile) to that team. The file is linked into this assembly as an embedded
// resource (never copied), so H7b grants exactly what scripts/rules/Deploy-RulesProductContentOwnerTeam.ps1 grants.
//
// RULES. The same rules the script's Read-Config applies: schemaVersion 1; access Read; depth Basic; business unit 'root';
// no member list of any kind ('membership', 'memberPrivilege', 'members'); a team name and a role name; at least one table,
// each with a logicalName and a privilegeName, no logicalName or privilegeName twice. The BFF's guard
// (Spaarke.ArchTests ProductContentOwnerRoleGuardTests) pins the tables and the team name to the BFF's own constants.
// -----------------------------------------------------------------------------

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Sprk.Provisioning.ControlPlane.Handlers.SecureRecordSetup;

/// <summary>
/// The product content owner team and role, parsed from the embedded <c>config/product-content-owner-role.json</c>. The role's
/// privileges come only from this file.
/// </summary>
public sealed class ProductContentOwnerRoleDefinition
{
    /// <summary>Manifest resource name of the embedded JSON (set by <c>LogicalName</c> in the csproj).</summary>
    public const string EmbeddedResourceName = "Sprk.Provisioning.ControlPlane.Handlers.SecureRecordSetup.ProductContentOwnerRole.json";

    /// <summary>The only access the file may declare.</summary>
    public const string Access = "Read";

    /// <summary>The only depth the file may declare (User / Basic).</summary>
    public const string Depth = "Basic";

    /// <summary>The only business unit the file may declare: the root (the one unit with no parent).</summary>
    public const string RootBusinessUnit = "root";

    private static readonly string[] MemberKeys = ["membership", "memberPrivilege", "members"];

    private static readonly Lazy<ProductContentOwnerRoleDefinition> EmbeddedDefinition = new(LoadEmbedded);

    private ProductContentOwnerRoleDefinition(string teamName, string roleName, IReadOnlyList<ProductContentOwnerTable> tables)
    {
        TeamName = teamName;
        RoleName = roleName;
        Tables = tables;
    }

    /// <summary>The Owner team (<c>Spaarke Product Content Owners</c>), in the root business unit, with no member ever.</summary>
    public string TeamName { get; }

    /// <summary>The role (<c>Product Content Owner</c>), created in the root business unit, held by that team alone.</summary>
    public string RoleName { get; }

    /// <summary>The tables the role reads at <see cref="Depth"/>, each with its metadata Read privilege name, in file order.</summary>
    public IReadOnlyList<ProductContentOwnerTable> Tables { get; }

    /// <summary>The definition compiled into this assembly. Throws <see cref="InvalidOperationException"/> when it is missing or invalid.</summary>
    public static ProductContentOwnerRoleDefinition Embedded => EmbeddedDefinition.Value;

    /// <summary>The raw bytes of the embedded resource (the byte-identity test compares them with the repository file).</summary>
    internal static byte[] EmbeddedBytes()
    {
        using var stream = OpenEmbedded();
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    /// <summary>
    /// SHA-256 (lower-case hex) of the team, the role and every table with its privilege name, one line each, sorted ordinally.
    /// A change to the file changes it, so H7b's idempotency key changes and the next run re-applies.
    /// </summary>
    public string SetHash()
    {
        var lines = Tables.Select(t => $"table {t.LogicalName} {t.PrivilegeName} {Access} {Depth}")
            .Append($"team {TeamName} {RootBusinessUnit}")
            .Append($"role {RoleName}")
            .Order(StringComparer.Ordinal);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', lines)))).ToLowerInvariant();
    }

    /// <summary>Parses and validates the definition. Throws <see cref="InvalidOperationException"/> on anything the script refuses.</summary>
    public static ProductContentOwnerRoleDefinition Parse(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException ex)
        {
            throw Invalid($"it is not JSON ({ex.Message}).");
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw Invalid("its root is not an object.");
            }
            if (!root.TryGetProperty("schemaVersion", out var version) || version.ValueKind != JsonValueKind.Number
                || !version.TryGetInt32(out var schemaVersion) || schemaVersion != 1)
            {
                throw Invalid("schemaVersion is not 1.");
            }
            if (!string.Equals(Text(root, "access"), Access, StringComparison.Ordinal))
            {
                throw Invalid($"access is '{Text(root, "access")}'. Only {Access} is supported, by design.");
            }
            if (!string.Equals(Text(root, "depth"), Depth, StringComparison.Ordinal))
            {
                throw Invalid($"depth is '{Text(root, "depth")}'. Only {Depth} (User) is supported, by design.");
            }
            if (!string.Equals(Text(root, "businessUnit"), RootBusinessUnit, StringComparison.Ordinal))
            {
                throw Invalid($"businessUnit is '{Text(root, "businessUnit")}'. Only '{RootBusinessUnit}' is supported (Spaarke product " +
                              "content is owned in the root business unit).");
            }
            foreach (var key in MemberKeys.Where(k => root.TryGetProperty(k, out _)))
            {
                throw Invalid($"it names '{key}'. The team has no members, ever.");
            }

            var teamName = Text(root, "teamName");
            var roleName = Text(root, "roleName");
            if (string.IsNullOrWhiteSpace(teamName) || string.IsNullOrWhiteSpace(roleName))
            {
                throw Invalid("it has no 'teamName' or no 'roleName'.");
            }

            if (!root.TryGetProperty("tables", out var array) || array.ValueKind != JsonValueKind.Array || array.GetArrayLength() == 0)
            {
                throw Invalid("it lists no tables.");
            }
            var tables = new List<ProductContentOwnerTable>();
            foreach (var entry in array.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object)
                {
                    throw Invalid("a 'tables' entry is not an object.");
                }
                var logicalName = Text(entry, "logicalName");
                var privilegeName = Text(entry, "privilegeName");
                if (string.IsNullOrWhiteSpace(logicalName) || string.IsNullOrWhiteSpace(privilegeName))
                {
                    throw Invalid($"the entry '{logicalName}' has no 'logicalName' or no 'privilegeName'.");
                }
                tables.Add(new ProductContentOwnerTable(logicalName, privilegeName));
            }
            // As the script's Group-Object (case-insensitive): no table and no privilege twice.
            foreach (var (key, select) in new (string, Func<ProductContentOwnerTable, string>)[] { ("logicalName", t => t.LogicalName), ("privilegeName", t => t.PrivilegeName) })
            {
                var twice = tables.GroupBy(select, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key).ToArray();
                if (twice.Length > 0)
                {
                    throw Invalid($"it lists a {key} twice: {string.Join(", ", twice)}.");
                }
            }

            return new ProductContentOwnerRoleDefinition(teamName, roleName, tables);
        }
    }

    private static ProductContentOwnerRoleDefinition LoadEmbedded()
    {
        using var stream = OpenEmbedded();
        using var reader = new StreamReader(stream);
        return Parse(reader.ReadToEnd());
    }

    private static Stream OpenEmbedded()
    {
        var assembly = typeof(ProductContentOwnerRoleDefinition).Assembly;
        return assembly.GetManifestResourceStream(EmbeddedResourceName)
            ?? throw new InvalidOperationException(
                $"The embedded resource '{EmbeddedResourceName}' is missing from {assembly.GetName().Name}. It is linked from " +
                "config/product-content-owner-role.json in Sprk.Provisioning.ControlPlane.Core.csproj; without it H7b cannot say " +
                "which team owns Official rules releases or which privileges its role holds.");
    }

    private static InvalidOperationException Invalid(string reason) =>
        new($"config/product-content-owner-role.json is not a valid product content owner definition: {reason}");

    private static string? Text(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}

/// <summary>A table the product content owner role reads, with its metadata Read privilege name (casing as the schema name).</summary>
/// <param name="LogicalName">The table (e.g. <c>sprk_ruleset</c>).</param>
/// <param name="PrivilegeName">The Read privilege's name in metadata (e.g. <c>prvReadsprk_ruleset</c>), matched case-sensitively.</param>
public sealed record ProductContentOwnerTable(string LogicalName, string PrivilegeName);
