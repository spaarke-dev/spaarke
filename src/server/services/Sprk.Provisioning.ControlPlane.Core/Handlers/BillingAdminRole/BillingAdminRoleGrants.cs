// -----------------------------------------------------------------------------
// BillingAdminRoleGrants.cs
//
// P3 (H11c) — L2's reader of config/billing-admin-role-grants.json, THE definition of the "Spaarke Billing Administrator"
// role's grants, of Spaarke Core User's per-environment O-6 Reads and of the sprk_ruleset Read that Core and Basic User lose
// (D-185). The file is linked into this assembly as an embedded resource (never copied), so H11c applies exactly what
// scripts/Deploy-EbillingBillingAdminRole.ps1 applies (BillingAdminRoleEmbeddedFilesTests.TheEmbeddedGrants_AreTheRepositoryFile_ByteForByte).
//
// RULES: the script's own (Get-GrantsValue / Get-GrantsRows): every field present and non-empty; role.id a GUID; verbs one
// of the eight, depths one of the four; placementCheckTables has at least one 'procedure' table, exactly one 'storedFile'
// table and no other kind. Anything else throws InvalidOperationException (fail closed: H11c reads or writes nothing).
// -----------------------------------------------------------------------------

using System.Text.Json;

namespace Sprk.Provisioning.ControlPlane.Handlers.BillingAdminRole;

/// <summary>One <c>{ table, schemaName, verb, depth }</c> grant of the file's <c>rateCardGrants</c>.</summary>
public sealed record BillingAdminRateCardGrant(string Table, string SchemaName, string Verb, string Depth);

/// <summary>One <c>{ table, verb, depth }</c> grant of the file.</summary>
public sealed record BillingAdminTableGrant(string Table, string Verb, string Depth);

/// <summary>An admin table: logical name, and the schema name the live privilege names spell (<c>prv{Verb}{SchemaName}</c>).</summary>
public sealed record BillingAdminTable(string LogicalName, string SchemaName);

/// <summary>The grants file, parsed and validated.</summary>
public sealed class BillingAdminRoleGrants
{
    /// <summary>Manifest resource name of the embedded JSON (set by <c>LogicalName</c> in the csproj).</summary>
    public const string EmbeddedResourceName = "Sprk.Provisioning.ControlPlane.Handlers.BillingAdminRole.BillingAdminRoleGrants.json";

    /// <summary>The eight privilege verbs, as the script's <c>$Verbs</c>.</summary>
    public static readonly IReadOnlyList<string> Verbs = ["Create", "Read", "Write", "Delete", "Append", "AppendTo", "Assign", "Share"];

    /// <summary>Depth → rank (the script's <c>$Rank</c>).</summary>
    public static readonly IReadOnlyDictionary<string, int> DepthRank =
        new Dictionary<string, int>(StringComparer.Ordinal) { ["Basic"] = 0, ["Local"] = 1, ["Deep"] = 2, ["Global"] = 3 };

    private static readonly Lazy<BillingAdminRoleGrants> EmbeddedGrants = new(LoadEmbedded);

    private BillingAdminRoleGrants() { }

    /// <summary>The fixed role id of the role source (role.id).</summary>
    public Guid RoleId { get; private init; }

    /// <summary>role.name.</summary>
    public string RoleName { get; private init; } = string.Empty;

    /// <summary>adminTables, in file order.</summary>
    public IReadOnlyList<BillingAdminTable> AdminTables { get; private init; } = [];

    /// <summary>adminVerbs: verb → depth (the same on every admin table).</summary>
    public IReadOnlyList<(string Verb, string Depth)> AdminVerbs { get; private init; } = [];

    /// <summary>procedureGrants: the Billing Administrator's whole list on the Procedure tables.</summary>
    public IReadOnlyList<BillingAdminTableGrant> ProcedureGrants { get; private init; } = [];

    /// <summary>rateCardGrants: the Billing Administrator's whole list on the rate card tables (ISS-084).</summary>
    public IReadOnlyList<BillingAdminRateCardGrant> RateCardGrants { get; private init; } = [];

    /// <summary>coreUser.roleName.</summary>
    public string CoreUserRoleName { get; private init; } = string.Empty;

    /// <summary>coreUser.grants (O-6).</summary>
    public IReadOnlyList<BillingAdminTableGrant> CoreUserGrants { get; private init; } = [];

    /// <summary>ruleSetReadStrip.roles.</summary>
    public IReadOnlyList<string> StripRoleNames { get; private init; } = [];

    /// <summary>ruleSetReadStrip.privilegeName.</summary>
    public string StripPrivilegeName { get; private init; } = string.Empty;

    /// <summary>ruleSetReadStrip.sourceDepth — the strip happens only when the Read is held at this depth.</summary>
    public string StripSourceDepth { get; private init; } = string.Empty;

    /// <summary>placementCheckTables of kind 'procedure'.</summary>
    public IReadOnlyList<string> ProcedureTables { get; private init; } = [];

    /// <summary>The one placementCheckTables row of kind 'storedFile'.</summary>
    public string StoredFileTable { get; private init; } = string.Empty;

    /// <summary>platformDefaults: privilege names Dataverse puts on every role, allowed beyond the grants (never required).</summary>
    public IReadOnlyList<string> PlatformDefaults { get; private init; } = [];

    /// <summary>The embedded file (parsed once). Throws <see cref="InvalidOperationException"/> when missing or invalid.</summary>
    public static BillingAdminRoleGrants Embedded => EmbeddedGrants.Value;

    /// <summary>Parses and validates the file. Throws <see cref="InvalidOperationException"/> on anything the script refuses.</summary>
    public static BillingAdminRoleGrants Parse(string json)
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
            var role = Object(root, "role");
            var roleIdText = Text(role, "id");
            if (!Guid.TryParse(roleIdText, out var roleId) || roleId == Guid.Empty)
            {
                throw Invalid($"role.id '{roleIdText}' is not a GUID.");
            }

            var adminTables = Array(root, "adminTables")
                .Select(t => new BillingAdminTable(Text(t, "logicalName"), Text(t, "schemaName")))
                .ToList();
            var adminVerbs = Array(root, "adminVerbs")
                .Select(a => (Verb(Text(a, "verb"), "adminVerbs"), Depth(Text(a, "depth"), "adminVerbs")))
                .ToList();
            var core = Object(root, "coreUser");
            var strip = Object(root, "ruleSetReadStrip");
            var placement = Array(root, "placementCheckTables").Select(p => (Kind: Text(p, "kind"), Table: Text(p, "logicalName"))).ToList();
            var procedureTables = placement.Where(p => p.Kind == "procedure").Select(p => p.Table).ToList();
            var storedFile = placement.Where(p => p.Kind == "storedFile").Select(p => p.Table).ToList();
            if (procedureTables.Count == 0)
            {
                throw Invalid("placementCheckTables names no 'procedure' table.");
            }
            if (storedFile.Count != 1)
            {
                throw Invalid($"placementCheckTables must name exactly one 'storedFile' table, names {storedFile.Count}.");
            }
            if (procedureTables.Count + 1 != placement.Count)
            {
                throw Invalid("placementCheckTables has a row whose kind is neither 'procedure' nor 'storedFile'.");
            }

            return new BillingAdminRoleGrants
            {
                RoleId = roleId,
                RoleName = Text(role, "name"),
                AdminTables = adminTables,
                AdminVerbs = adminVerbs,
                ProcedureGrants = Grants(Array(root, "procedureGrants"), "procedureGrants"),
                RateCardGrants = Array(root, "rateCardGrants")
                    .Select(r => new BillingAdminRateCardGrant(
                        Text(r, "table"), Text(r, "schemaName"), Verb(Text(r, "verb"), "rateCardGrants"), Depth(Text(r, "depth"), "rateCardGrants")))
                    .ToList(),
                CoreUserRoleName = Text(core, "roleName"),
                CoreUserGrants = Grants(Array(core, "grants"), "coreUser.grants"),
                StripRoleNames = Array(strip, "roles").Select(r => Scalar(r, "ruleSetReadStrip.roles")).ToList(),
                StripPrivilegeName = Text(strip, "privilegeName"),
                StripSourceDepth = Depth(Text(strip, "sourceDepth"), "ruleSetReadStrip"),
                ProcedureTables = procedureTables,
                StoredFileTable = storedFile[0],
                PlatformDefaults = Array(root, "platformDefaults").Select(p => Scalar(p, "platformDefaults")).ToList(),
            };
        }
    }

    private static List<BillingAdminTableGrant> Grants(IEnumerable<JsonElement> rows, string where)
        => rows.Select(r => new BillingAdminTableGrant(Text(r, "table"), Verb(Text(r, "verb"), where), Depth(Text(r, "depth"), where)))
            .ToList();

    private static string Verb(string verb, string where)
        => Verbs.Contains(verb, StringComparer.Ordinal)
            ? verb
            : throw Invalid($"{where} has verb '{verb}', not one of {string.Join(", ", Verbs)}.");

    private static string Depth(string depth, string where)
        => DepthRank.ContainsKey(depth) ? depth : throw Invalid($"{where} has depth '{depth}', not one of Basic, Local, Deep, Global.");

    private static JsonElement Object(JsonElement parent, string name)
        => parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Object
            ? value
            : throw Invalid($"required field '{name}' is missing or not an object.");

    private static List<JsonElement> Array(JsonElement parent, string name)
    {
        if (parent.ValueKind != JsonValueKind.Object || !parent.TryGetProperty(name, out var value)
            || value.ValueKind != JsonValueKind.Array || value.GetArrayLength() == 0)
        {
            throw Invalid($"required field '{name}' is missing or empty.");
        }
        return value.EnumerateArray().ToList();
    }

    private static string Text(JsonElement parent, string name)
        => parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString())
            ? value.GetString()!
            : throw Invalid($"required field '{name}' is missing or empty.");

    private static string Scalar(JsonElement value, string where)
        => value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString())
            ? value.GetString()!
            : throw Invalid($"{where} has an empty or non-string entry.");

    private static InvalidOperationException Invalid(string detail)
        => new($"config/billing-admin-role-grants.json (embedded): {detail} Nothing was read or written.");

    private static BillingAdminRoleGrants LoadEmbedded()
    {
        var assembly = typeof(BillingAdminRoleGrants).Assembly;
        using var stream = assembly.GetManifestResourceStream(EmbeddedResourceName)
            ?? throw new InvalidOperationException(
                $"The embedded resource '{EmbeddedResourceName}' is missing from {assembly.GetName().Name}. It is linked from " +
                "config/billing-admin-role-grants.json in Sprk.Provisioning.ControlPlane.Core.csproj; without it H11c cannot say " +
                "which privileges the Billing Administrator role holds. Nothing was read or written.");
        using var reader = new StreamReader(stream);
        return Parse(reader.ReadToEnd());
    }
}
