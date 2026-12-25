// -----------------------------------------------------------------------------
// ExternalCollaboratorRoleDefinition.cs
//
// H7b — L2's reader of config/external-collaborator-role.json, THE definition of the "External Collaborators" business unit
// and the "Spaarke External Collaborator" role (unified-access-control-r2 task 191d). The file is linked into this assembly
// as an embedded resource (never copied), so H7b grants exactly what scripts/Set-ExternalCollaboratorRole.ps1 grants.
//
// RULES. The same rules the script's Read-ExternalCollaboratorConfig applies (schemaVersion 1; the unit under the root;
// isinherited 1; Basic on every lineage table with Read always and only Read/Write/Append/AppendTo/Create; catalogs Read and
// AppendTo at Global; platform privileges never on a sprk_ table, never Share, Assign or prvWriteUser, Basic/Local/Global
// only and Delete at Basic only; no table listed twice), plus the rules of Spaarke.ArchTests ExternalCollaboratorRoleGuardTests
// that need no lineage registry: the never list is exactly the declared never tables, the three design-3.2 user privileges
// are at their declared depths, and the default team checks the Stored File table. One rule is H7b's own: the default team's
// reader-profile list is empty (owner decision OQ-1 (a): H7b refuses the team in any field-security profile).
// The lineage-registry rules (every registry table declared, every root with AppendTo) stay in the ArchTest, which needs the
// BFF's SecureChildLineage.
// -----------------------------------------------------------------------------

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Sprk.Provisioning.ControlPlane.Handlers.SecureRecordSetup;

/// <summary>
/// The External Collaborators unit and role, parsed from the embedded <c>config/external-collaborator-role.json</c>. The
/// role's privileges come only from this file.
/// </summary>
public sealed class ExternalCollaboratorRoleDefinition
{
    /// <summary>Manifest resource name of the embedded JSON (set by <c>LogicalName</c> in the csproj).</summary>
    public const string EmbeddedResourceName = "Sprk.Provisioning.ControlPlane.Handlers.SecureRecordSetup.ExternalCollaboratorRole.json";

    /// <summary>The role every flagged-external systemuser holds (the BFF's <c>ExternalCollaboratorPlacement.RoleName</c>).</summary>
    public const string ExpectedRoleName = "Spaarke External Collaborator";

    /// <summary>The depth of every lineage grant.</summary>
    public const string LineageDepth = "Basic";

    /// <summary>The depth of every catalog grant (an organization-owned table has Global only).</summary>
    public const string CatalogDepth = "Global";

    /// <summary>The only <c>isinherited</c> the role may have: 1, direct user access (the role is assigned to users).</summary>
    public const int RequiredIsInherited = 1;

    /// <summary>
    /// The tables on which the role holds no privilege of any kind (task 191d; ebilling 088, D-185, round 131, Q6 = a). The
    /// file's never list must be exactly this set; Spaarke.ArchTests ExternalCollaboratorRoleGuardTests pins the same list, and ExternalCollaboratorNeverListParityTests fails when either copy or the file differs.
    /// </summary>
    public static readonly IReadOnlyList<string> NeverTables =
    [
        "sprk_procedure", "sprk_procedureversion", "sprk_procedureassignment", "sprk_storedfile",
        "sprk_ruleset", "sprk_policy", "sprk_policyversion",
        "sprk_emailartifact", "sprk_attachmentartifact", "sprk_emailreviewlog", "sprk_affinity",
        "sprk_invoice", "sprk_invoicesubmission", "sprk_invoiceapproval", "sprk_invoicecorrection",
        "sprk_externalidentifier", "sprk_billingevent",
        // spaarke-ip-module-r1 task 030: IP data is internal until task 031 (walls and external grants).
        "sprk_ipfamily", "sprk_ipright", "sprk_iprightlink", "sprk_ipinventorlink", "sprk_ipownership",
        // task 050: the right's class rows and design item rows.
        "sprk_iptrademarkclass", "sprk_ipdesignitem",
        // task 060: the right's renewal period rows.
        "sprk_iprenewal",
        // task 037b (b1): the family's wizard run rows.
        "sprk_ipwizardrun",
        // specialist-legal-agents-contracts-r2 task 040 (uac-r2 2026-12-08): agent profiles are internal configuration; no external reach.
        "sprk_agentprofile", "sprk_agentprofileversion",
    ];

    private static readonly HashSet<string> LineageAccess = new(StringComparer.Ordinal) { "Read", "Write", "Append", "AppendTo", "Create" };
    private static readonly HashSet<string> CatalogAccess = new(StringComparer.Ordinal) { "Read", "AppendTo" };
    private static readonly HashSet<string> PlatformDepths = new(StringComparer.Ordinal) { "Basic", "Local", "Global" };

    private static readonly (string Name, string Depth)[] RequiredPlatform =
        [("prvReadUser", "Local"), ("prvReadUserSettings", "Basic"), ("prvWriteUserSettings", "Basic")];

    private static readonly Lazy<ExternalCollaboratorRoleDefinition> EmbeddedDefinition = new(LoadEmbedded);

    private ExternalCollaboratorRoleDefinition(
        string businessUnitName, string roleName, IReadOnlyList<ExternalCollaboratorTableGrant> lineage,
        IReadOnlyList<ExternalCollaboratorTableGrant> catalogs, IReadOnlyList<string> never,
        IReadOnlyList<ExternalCollaboratorPlatformGrant> platform)
    {
        BusinessUnitName = businessUnitName;
        RoleName = roleName;
        Lineage = lineage;
        Catalogs = catalogs;
        Never = never;
        Platform = platform;
    }

    /// <summary>The business unit (<c>External Collaborators</c>), a direct child of the root.</summary>
    public string BusinessUnitName { get; }

    /// <summary>The role (<c>Spaarke External Collaborator</c>), created IN the unit with <c>isinherited</c> 1.</summary>
    public string RoleName { get; }

    /// <summary>Lineage tables, each at <see cref="LineageDepth"/>, in file order.</summary>
    public IReadOnlyList<ExternalCollaboratorTableGrant> Lineage { get; }

    /// <summary>Organization-owned catalog tables, each at <see cref="CatalogDepth"/>, in file order.</summary>
    public IReadOnlyList<ExternalCollaboratorTableGrant> Catalogs { get; }

    /// <summary>The never tables, in file order (exactly <see cref="NeverTables"/>).</summary>
    public IReadOnlyList<string> Never { get; }

    /// <summary>Platform privileges by name, each at its declared depth, in file order.</summary>
    public IReadOnlyList<ExternalCollaboratorPlatformGrant> Platform { get; }

    /// <summary>The definition compiled into this assembly. Throws <see cref="InvalidOperationException"/> when it is missing or invalid.</summary>
    public static ExternalCollaboratorRoleDefinition Embedded => EmbeddedDefinition.Value;

    /// <summary>
    /// SHA-256 (lower-case hex) of every declared grant and never table, one line each, sorted ordinally. A change to the
    /// file changes it, so H7b's idempotency key changes and the next run re-applies.
    /// </summary>
    public string SetHash()
    {
        var lines = Lineage.SelectMany(g => g.Access.Select(a => $"lineage {g.LogicalName} {a} {LineageDepth}"))
            .Concat(Catalogs.SelectMany(g => g.Access.Select(a => $"catalog {g.LogicalName} {a} {CatalogDepth}")))
            .Concat(Platform.Select(p => $"platform {p.PrivilegeName} {p.Depth}"))
            .Concat(Never.Select(n => $"never {n}"))
            .Append($"unit {BusinessUnitName}")
            .Append($"role {RoleName} {RequiredIsInherited}")
            .Order(StringComparer.Ordinal);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', lines)))).ToLowerInvariant();
    }

    /// <summary>Parses and validates the definition. Throws <see cref="InvalidOperationException"/> on anything the script or its guard refuses.</summary>
    public static ExternalCollaboratorRoleDefinition Parse(string json)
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

            if (Int(root, "schemaVersion") != 1)
            {
                throw Invalid("schemaVersion is not 1.");
            }

            var unitName = root.TryGetProperty("businessUnit", out var unit) && unit.ValueKind == JsonValueKind.Object ? Text(unit, "name") : null;
            var parent = unit.ValueKind == JsonValueKind.Object ? Text(unit, "parent") : null;
            if (!string.Equals(unitName, SecureRecordSetupProcedure.ExternalCollaboratorsBusinessUnitName, StringComparison.Ordinal)
                || !string.Equals(parent, "root", StringComparison.Ordinal))
            {
                throw Invalid($"businessUnit is not '{SecureRecordSetupProcedure.ExternalCollaboratorsBusinessUnitName}' under the root " +
                              $"(name '{unitName}', parent '{parent}').");
            }

            var roleName = Text(root, "roleName");
            if (!string.Equals(roleName, ExpectedRoleName, StringComparison.Ordinal))
            {
                throw Invalid($"roleName is '{roleName}', not '{ExpectedRoleName}'.");
            }

            if (Int(root, "isinherited") != RequiredIsInherited)
            {
                throw Invalid("isinherited is not 1 (direct user access): the role is assigned to users.");
            }

            if (!string.Equals(Text(root, "lineageDepth"), LineageDepth, StringComparison.Ordinal))
            {
                throw Invalid($"lineageDepth is '{Text(root, "lineageDepth")}', not {LineageDepth}.");
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void Once(string table)
            {
                if (!seen.Add(table))
                {
                    throw Invalid($"it lists '{table}' twice (across lineage, never and catalogs).");
                }
            }

            var lineage = new List<ExternalCollaboratorTableGrant>();
            foreach (var entry in Entries(root, "lineage"))
            {
                var table = Required(entry, "logicalName", "lineage");
                Once(table);
                foreach (var property in entry.EnumerateObject().Where(p => p.Name is not ("logicalName" or "access" or "reason")))
                {
                    throw Invalid($"lineage '{table}' has the field '{property.Name}'; every lineage table is at lineageDepth ({LineageDepth}).");
                }
                if (string.IsNullOrWhiteSpace(Text(entry, "reason")))
                {
                    throw Invalid($"lineage '{table}' has no reason.");
                }
                var access = Strings(entry, "access");
                if (!access.Contains("Read", StringComparer.Ordinal))
                {
                    throw Invalid($"lineage '{table}' has no Read.");
                }
                foreach (var a in access.Where(a => !LineageAccess.Contains(a)))
                {
                    throw Invalid($"lineage '{table}' asks for '{a}'. Only Read, Write, Append, AppendTo, Create are allowed (no Delete, Share or Assign).");
                }
                if (access.Count != access.Distinct(StringComparer.Ordinal).Count())
                {
                    throw Invalid($"lineage '{table}' lists an access type twice.");
                }
                lineage.Add(new ExternalCollaboratorTableGrant(table, access));
            }

            var never = new List<string>();
            foreach (var entry in Entries(root, "never"))
            {
                var table = Required(entry, "logicalName", "never");
                Once(table);
                foreach (var property in entry.EnumerateObject().Where(p => p.Name is not ("logicalName" or "reason")))
                {
                    throw Invalid($"never '{table}' has the field '{property.Name}'; a never table gets nothing.");
                }
                never.Add(table);
            }

            if (lineage.Count == 0 || never.Count == 0)
            {
                throw Invalid("it lists no lineage or no never tables.");
            }

            var declaredNever = NeverTables.ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var table in never.Where(t => !declaredNever.Contains(t)))
            {
                throw Invalid($"never '{table}' is not a declared never table (the guard's list changes with it).");
            }
            foreach (var table in NeverTables.Where(t => !never.Contains(t, StringComparer.OrdinalIgnoreCase)))
            {
                throw Invalid($"'{table}' is a never table the file does not list as never.");
            }

            var catalogs = new List<ExternalCollaboratorTableGrant>();
            foreach (var entry in Entries(root, "catalogs"))
            {
                var table = Required(entry, "logicalName", "catalogs");
                Once(table);
                if (!string.Equals(Text(entry, "depth"), CatalogDepth, StringComparison.Ordinal))
                {
                    throw Invalid($"catalog '{table}' is at '{Text(entry, "depth")}'. A catalog is an organization-owned table: {CatalogDepth} is its only depth.");
                }
                var access = Strings(entry, "access");
                foreach (var a in access.Where(a => !CatalogAccess.Contains(a)))
                {
                    throw Invalid($"catalog '{table}' asks for '{a}'. Only Read and AppendTo are allowed.");
                }
                if (access.Count == 0 || access.Count != access.Distinct(StringComparer.Ordinal).Count())
                {
                    throw Invalid($"catalog '{table}' lists no access type, or one twice.");
                }
                catalogs.Add(new ExternalCollaboratorTableGrant(table, access));
            }

            var platform = new List<ExternalCollaboratorPlatformGrant>();
            foreach (var entry in Entries(root, "platform"))
            {
                var name = Required(entry, "privilegeName", "platform");
                var depth = Text(entry, "depth") ?? string.Empty;
                if (name.Contains("sprk_", StringComparison.OrdinalIgnoreCase))
                {
                    throw Invalid($"platform '{name}' names a sprk_ table. Spaarke tables go in lineage, never or catalogs.");
                }
                if (name.StartsWith("prvShare", StringComparison.Ordinal) || name.StartsWith("prvAssign", StringComparison.Ordinal))
                {
                    throw Invalid($"platform '{name}': the role holds no Share or Assign privilege.");
                }
                if (string.Equals(name, "prvWriteUser", StringComparison.Ordinal))
                {
                    throw Invalid("platform names prvWriteUser. A flagged user must never write a systemuser row (it could clear sprk_isexternal).");
                }
                if (!PlatformDepths.Contains(depth))
                {
                    throw Invalid($"platform '{name}' has depth '{depth}'. Only Basic, Local or Global (the lowest each privilege supports; never Deep).");
                }
                if (name.StartsWith("prvDelete", StringComparison.Ordinal) && depth != "Basic")
                {
                    throw Invalid($"platform '{name}' is a Delete above Basic.");
                }
                if (platform.Any(p => string.Equals(p.PrivilegeName, name, StringComparison.Ordinal)))
                {
                    throw Invalid($"it lists the platform privilege '{name}' twice.");
                }
                platform.Add(new ExternalCollaboratorPlatformGrant(name, depth));
            }

            foreach (var (name, depth) in RequiredPlatform)
            {
                var held = platform.FirstOrDefault(p => string.Equals(p.PrivilegeName, name, StringComparison.Ordinal));
                if (held is null)
                {
                    throw Invalid($"platform '{name}' is missing (design 3.2: {name} at {depth}).");
                }
                if (held.Depth != depth)
                {
                    throw Invalid($"platform '{name}' is at {held.Depth}, expected {depth} (design 3.2).");
                }
            }

            if (!root.TryGetProperty("defaultTeam", out var team) || team.ValueKind != JsonValueKind.Object)
            {
                throw Invalid("defaultTeam is missing.");
            }
            if (!Strings(team, "storedFileTables").Contains("sprk_storedfile", StringComparer.Ordinal))
            {
                throw Invalid("defaultTeam.storedFileTables does not name sprk_storedfile (the STORED FILE PROFILE check).");
            }
            if (!team.TryGetProperty("readerProfiles", out var readers) || readers.ValueKind != JsonValueKind.Array)
            {
                throw Invalid("defaultTeam.readerProfiles is missing.");
            }
            if (readers.GetArrayLength() > 0)
            {
                throw Invalid($"defaultTeam.readerProfiles names [{string.Join(", ", Strings(team, "readerProfiles"))}]. The default team holds " +
                              "no field-security profile, reader or writer (owner decision OQ-1 (a)); H7b refuses the team in any profile.");
            }

            return new ExternalCollaboratorRoleDefinition(unitName!, roleName!, lineage, catalogs, never, platform);
        }
    }

    private static ExternalCollaboratorRoleDefinition LoadEmbedded()
    {
        var assembly = typeof(ExternalCollaboratorRoleDefinition).Assembly;
        using var stream = assembly.GetManifestResourceStream(EmbeddedResourceName)
            ?? throw new InvalidOperationException(
                $"The embedded resource '{EmbeddedResourceName}' is missing from {assembly.GetName().Name}. It is linked from " +
                "config/external-collaborator-role.json in Sprk.Provisioning.ControlPlane.Core.csproj; without it H7b cannot say " +
                "which privileges the External Collaborator role holds.");
        using var reader = new StreamReader(stream);
        return Parse(reader.ReadToEnd());
    }

    private static IEnumerable<JsonElement> Entries(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var array) || array.ValueKind != JsonValueKind.Array)
        {
            throw Invalid($"'{name}' is missing or not an array.");
        }
        foreach (var entry in array.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object)
            {
                throw Invalid($"a '{name}' entry is not an object.");
            }
            yield return entry;
        }
    }

    private static string Required(JsonElement entry, string property, string list)
    {
        var value = Text(entry, property);
        return string.IsNullOrWhiteSpace(value) ? throw Invalid($"a '{list}' entry has no '{property}'.") : value;
    }

    private static List<string> Strings(JsonElement element, string property)
        => element.TryGetProperty(property, out var array) && array.ValueKind == JsonValueKind.Array
            ? array.EnumerateArray().Select(v => v.ValueKind == JsonValueKind.String ? v.GetString() ?? string.Empty : string.Empty).ToList()
            : [];

    private static int Int(JsonElement element, string property)
        => element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)
            ? number
            : int.MinValue;

    private static InvalidOperationException Invalid(string reason) =>
        new($"config/external-collaborator-role.json is not a valid External Collaborator definition: {reason}");

    private static string? Text(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}

/// <summary>A lineage or catalog table and the access types the role gets on it.</summary>
/// <param name="LogicalName">The table (e.g. <c>sprk_matter</c>).</param>
/// <param name="Access">Privilege types (<c>Read</c>, <c>Write</c>, <c>Append</c>, <c>AppendTo</c>, <c>Create</c>), in file order.</param>
public sealed record ExternalCollaboratorTableGrant(string LogicalName, IReadOnlyList<string> Access);

/// <summary>A platform (non-sprk_) privilege by name, at its declared depth.</summary>
public sealed record ExternalCollaboratorPlatformGrant(string PrivilegeName, string Depth);
