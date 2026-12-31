// -----------------------------------------------------------------------------
// CustomerOwnerRoleSet.cs
//
// #2429 (H7c) — L2's reader of the declared customer roles: config/restricted-content-owner-role.json,
// config/customer-configuration-owner-role.json, config/billing-rule-readers-role.json and config/ip-owner-role.json, the files
// scripts/Set-CustomerOwnerTeams.ps1 reads ($DeclaredRoleFiles, in its order). Each is linked into this assembly as an
// embedded resource (never copied or re-typed), and this type applies the script's Read-Config rules VERBATIM:
//   - schemaVersion 1; access Read only; businessUnit 'customer' only; a roleName; at least one table; no logicalName or
//     privilegeName twice; every entry carries logicalName, privilegeName, reason and evidence; no 'membership' or
//     'memberPrivilege' (089d option R);
//   - 'assignment' absent or 'team': a memberless owner team — depth Basic, a teamName, and none of the directly assigned
//     role's fields (holderPrivilege, isinherited, requiresOrgSetting);
//   - 'assignment' 'users': a role assigned directly to users — depth Deep (never Global, never the root's copy), no
//     teamName, isinherited "0", a holderPrivilege, and requiresOrgSetting EnableOwnershipAcrossBusinessUnits;
//   - any other assignment is refused.
// Across the files (Group-Object: case-insensitive): no teamName twice among the owner teams, no roleName twice among all
// files, and no table declared by two OWNER teams (a directly assigned role only reads, so its table may be an owner team's).
// CustomerOwnerRoleSetTests pins the embedded set to what the script reads.
//
// The Direct-message owner role (config/direct-message-owner-role.json, the script's $DirectMessageRoleFiles) is embedded
// too, read by the script's Read-DirectConfig rules: its role name, by which H7c finds the Direct unit by what it holds
// (R6), and its team, role and tables, which H7c sets up in the Direct unit. It is one team per environment, not per
// customer unit, so it is not one of the Definitions.
//
// The Secure Record Owner role is a different file and a different reader (SecureRecordOwnerRoleSet, H7b).
// -----------------------------------------------------------------------------

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Sprk.Provisioning.ControlPlane.Handlers.CustomerOwnerTeams;

/// <summary>
/// The declared customer roles (<see cref="RestrictedContent"/>, <see cref="CustomerConfiguration"/>,
/// <see cref="BillingRuleReader"/> and <see cref="IpOwner"/>), parsed from the embedded config files, plus the Direct-message owner role
/// (<see cref="DirectMessage"/>).
/// </summary>
public sealed class CustomerOwnerRoleSet
{
    /// <summary>File name of the restricted-content owner role (the script's first <c>$DeclaredRoleFiles</c> entry).</summary>
    public const string RestrictedContentFile = "restricted-content-owner-role.json";

    /// <summary>File name of the customer-configuration owner role (the script's second <c>$DeclaredRoleFiles</c> entry).</summary>
    public const string CustomerConfigurationFile = "customer-configuration-owner-role.json";

    /// <summary>File name of the directly assigned Billing Rule Reader role (the script's third <c>$DeclaredRoleFiles</c> entry).</summary>
    public const string BillingRuleReaderFile = "billing-rule-readers-role.json";

    /// <summary>File name of the IP owner role (the script's fourth <c>$DeclaredRoleFiles</c> entry; IP task 038).</summary>
    public const string IpOwnerFile = "ip-owner-role.json";

    /// <summary>File name of the Direct-message owner role (the script's <c>$DirectMessageRoleFiles</c>).</summary>
    public const string DirectMessageOwnerFile = "direct-message-owner-role.json";

    /// <summary>Manifest resource name of <see cref="RestrictedContentFile"/> (set by <c>LogicalName</c> in the csproj).</summary>
    public const string RestrictedContentResourceName = "Sprk.Provisioning.ControlPlane.Handlers.CustomerOwnerTeams.RestrictedContentOwnerRole.json";

    /// <summary>Manifest resource name of <see cref="CustomerConfigurationFile"/> (set by <c>LogicalName</c> in the csproj).</summary>
    public const string CustomerConfigurationResourceName = "Sprk.Provisioning.ControlPlane.Handlers.CustomerOwnerTeams.CustomerConfigurationOwnerRole.json";

    /// <summary>Manifest resource name of <see cref="BillingRuleReaderFile"/> (set by <c>LogicalName</c> in the csproj).</summary>
    public const string BillingRuleReaderResourceName = "Sprk.Provisioning.ControlPlane.Handlers.CustomerOwnerTeams.BillingRuleReadersRole.json";

    /// <summary>Manifest resource name of <see cref="IpOwnerFile"/> (set by <c>LogicalName</c> in the csproj).</summary>
    public const string IpOwnerResourceName = "Sprk.Provisioning.ControlPlane.Handlers.CustomerOwnerTeams.IpOwnerRole.json";

    /// <summary>Manifest resource name of <see cref="DirectMessageOwnerFile"/> (set by <c>LogicalName</c> in the csproj).</summary>
    public const string DirectMessageOwnerResourceName = "Sprk.Provisioning.ControlPlane.Handlers.CustomerOwnerTeams.DirectMessageOwnerRole.json";

    /// <summary>The only access type a file may name (the script refuses any other).</summary>
    public const string RequiredAccess = "Read";

    /// <summary>The only depth an owner-team file may name.</summary>
    public const string RequiredDepth = "Basic";

    /// <summary>The only depth a directly assigned role's file may name (Global and the root's copy reach Secure Record, D-123).</summary>
    public const string UsersDepth = "Deep";

    /// <summary>The only business unit a file may name: each customer's top unit (owner round 136).</summary>
    public const string RequiredBusinessUnit = "customer";

    /// <summary>The only business unit the Direct-message file may name.</summary>
    public const string DirectBusinessUnit = "direct";

    /// <summary>A memberless owner team (the default when a file names no assignment).</summary>
    public const string TeamAssignment = "team";

    /// <summary>A role assigned directly to users (089d option R).</summary>
    public const string UsersAssignment = "users";

    /// <summary>The org setting a directly assigned role from the customer top unit's copy needs (the script's <c>$CrossUnitOrgSetting</c>).</summary>
    public const string CrossUnitOrgSetting = "EnableOwnershipAcrossBusinessUnits";

    private static readonly Lazy<CustomerOwnerRoleSet> EmbeddedSet = new(LoadEmbedded);

    private CustomerOwnerRoleSet(
        CustomerOwnerRoleDefinition restrictedContent,
        CustomerOwnerRoleDefinition customerConfiguration,
        CustomerOwnerRoleDefinition billingRuleReader,
        CustomerOwnerRoleDefinition ipOwner,
        CustomerOwnerRoleDefinition directMessage)
    {
        RestrictedContent = restrictedContent;
        CustomerConfiguration = customerConfiguration;
        BillingRuleReader = billingRuleReader;
        IpOwner = ipOwner;
        Definitions = [restrictedContent, customerConfiguration, billingRuleReader, ipOwner];
        TeamDefinitions = Definitions.Where(d => !d.IsAssignedToUsers).ToArray();
        UserDefinitions = Definitions.Where(d => d.IsAssignedToUsers).ToArray();
        DirectMessage = directMessage;
    }

    /// <summary>"Spaarke Restricted Content Owners" / "Restricted Content Owner".</summary>
    public CustomerOwnerRoleDefinition RestrictedContent { get; }

    /// <summary>"Spaarke Customer Configuration Owners" / "Customer Configuration Owner".</summary>
    public CustomerOwnerRoleDefinition CustomerConfiguration { get; }

    /// <summary>"Billing Rule Reader" — assigned directly to users (never by H7c, never to a team).</summary>
    public CustomerOwnerRoleDefinition BillingRuleReader { get; }

    /// <summary>"Spaarke IP Record Owners" / "IP Record Owner": the memberless owner of non-secure IP rows (IP task 038).</summary>
    public CustomerOwnerRoleDefinition IpOwner { get; }

    /// <summary>Every definition, in the script's <c>$DeclaredRoleFiles</c> order.</summary>
    public IReadOnlyList<CustomerOwnerRoleDefinition> Definitions { get; }

    /// <summary>The memberless owner teams (the script's <c>$teamDefs</c>), in file order.</summary>
    public IReadOnlyList<CustomerOwnerRoleDefinition> TeamDefinitions { get; }

    /// <summary>The roles assigned directly to users (the script's <c>$userDefs</c>), in file order.</summary>
    public IReadOnlyList<CustomerOwnerRoleDefinition> UserDefinitions { get; }

    /// <summary>
    /// The Direct-message owner team and role: one per environment, in the Direct unit. Not one of <see cref="Definitions"/>,
    /// which are set up in each customer's top unit.
    /// </summary>
    public CustomerOwnerRoleDefinition DirectMessage { get; }

    /// <summary>The Direct-message owner role's name (R6: the Direct unit is told by a team holding it, found by role id).</summary>
    public string DirectMessageOwnerRoleName => DirectMessage.RoleName;

    /// <summary>The set compiled into this assembly. Throws <see cref="InvalidOperationException"/> when a file is missing or invalid.</summary>
    public static CustomerOwnerRoleSet Embedded => EmbeddedSet.Value;

    /// <summary>
    /// SHA-256 (lower-case hex) over each definition's file, assignment, team, role, depth, holder privilege, org setting and
    /// sorted privilege names, the Direct-message owner role included — any change to a declared role changes it, so the
    /// next run re-applies.
    /// </summary>
    public string SetHash()
    {
        var lines = Definitions.Append(DirectMessage).SelectMany(d => new[]
            {
                d.File, d.Assignment, d.TeamName ?? string.Empty, d.RoleName, d.Depth, d.HolderPrivilege ?? string.Empty,
                d.RequiresOrgSetting ?? string.Empty,
            }
            .Concat(d.Tables.Select(t => t.PrivilegeName).Order(StringComparer.Ordinal)));
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', lines)));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    /// <summary>
    /// Parses and validates the four declared files (the script's order) and the Direct-message file. Throws
    /// <see cref="InvalidOperationException"/> on anything the script refuses.
    /// </summary>
    public static CustomerOwnerRoleSet Parse(
        string restrictedContentJson, string customerConfigurationJson, string billingRuleReaderJson, string ipOwnerJson,
        string directMessageOwnerJson)
    {
        var definitions = new[]
        {
            ParseOne(RestrictedContentFile, restrictedContentJson),
            ParseOne(CustomerConfigurationFile, customerConfigurationJson),
            ParseOne(BillingRuleReaderFile, billingRuleReaderJson),
            ParseOne(IpOwnerFile, ipOwnerJson),
        };
        var direct = ParseDirect(DirectMessageOwnerFile, directMessageOwnerJson);

        // The script's cross-file rules (Group-Object: case-insensitive).
        var teams = definitions.Where(d => !d.IsAssignedToUsers).ToArray();
        var teamDupe = teams.GroupBy(d => d.TeamName!, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
        if (teamDupe is not null)
        {
            throw new InvalidOperationException(
                $"Two config files declare the same teamName '{teamDupe.Key}'. Each team and role is declared once.");
        }
        var roleDupe = definitions.GroupBy(d => d.RoleName, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
        if (roleDupe is not null)
        {
            throw new InvalidOperationException(
                $"Two config files declare the same roleName '{roleDupe.Key}'. Each team and role is declared once.");
        }
        // Two OWNER teams may not declare the same table (whose would its rows be?). A directly assigned role only reads, so
        // its table may also be an owner team's (089d: sprk_policy is the restricted-content team's too).
        var tableDupes = teams
            .SelectMany(d => d.Tables.Select(t => (Table: t.LogicalName, d.File)))
            .GroupBy(x => x.Table, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .ToArray();
        if (tableDupes.Length > 0)
        {
            throw new InvalidOperationException(
                "A table is declared by two owner roles: " +
                string.Join("; ", tableDupes.Select(g => $"{g.Key} ({string.Join(", ", g.Select(x => x.File))})")) + ".");
        }

        return new CustomerOwnerRoleSet(definitions[0], definitions[1], definitions[2], definitions[3], direct);
    }

    private static CustomerOwnerRoleDefinition ParseOne(string file, string json)
    {
        using var document = ParseDocument(file, json);
        var root = document.RootElement;
        RequireSchemaVersion(file, root);

        // 089d (option R): 'assignment' absent or 'team' = a memberless owner team (Read at Basic); 'users' = a role assigned
        // directly to users (Read at Deep, the customer top unit's copy), never to a team.
        var assignment = root.TryGetProperty("assignment", out var assignmentElement) && assignmentElement.ValueKind != JsonValueKind.Null
            ? AsString(assignmentElement)
            : TeamAssignment;

        var access = Text(root, "access");
        if (!string.Equals(access, RequiredAccess, StringComparison.Ordinal))
        {
            throw Invalid(file, $"it asks for access '{access}'. Only {RequiredAccess} is supported, by design.");
        }
        foreach (var gone in new[] { "membership", "memberPrivilege" })
        {
            if (Present(root, gone))
            {
                throw Invalid(file, $"it names '{gone}'. No declared team has members (089d option R replaced the member team " +
                    "with a directly assigned role).");
            }
        }

        var depth = Text(root, "depth");
        var teamName = Text(root, "teamName");
        string? holderPrivilege = null;
        string? requiresOrgSetting = null;
        if (string.Equals(assignment, TeamAssignment, StringComparison.Ordinal))
        {
            if (!string.Equals(depth, RequiredDepth, StringComparison.Ordinal))
            {
                throw Invalid(file, $"it declares a memberless owner team at depth '{depth}'. Only {RequiredDepth} is supported, by design.");
            }
            foreach (var field in new[] { "holderPrivilege", "isinherited", "requiresOrgSetting" })
            {
                if (Present(root, field))
                {
                    throw Invalid(file, $"it declares an owner team with '{field}' (a directly assigned role's field).");
                }
            }
            if (string.IsNullOrWhiteSpace(teamName))
            {
                throw Invalid(file, "it has no 'teamName'.");
            }
        }
        else if (string.Equals(assignment, UsersAssignment, StringComparison.Ordinal))
        {
            if (!string.Equals(depth, UsersDepth, StringComparison.Ordinal))
            {
                throw Invalid(file, $"it declares a directly assigned role at depth '{depth}'. Only {UsersDepth} is supported: Global " +
                    "and the root's copy reach Secure Record (D-123), Business Unit misses the child units.");
            }
            if (Present(root, "teamName"))
            {
                throw Invalid(file, "it declares a directly assigned role with a teamName. No team holds it (089d option R).");
            }
            var isInherited = root.TryGetProperty("isinherited", out var inherited) ? AsString(inherited) : null;
            if (!string.Equals(isInherited, "0", StringComparison.Ordinal))
            {
                throw Invalid(file, $"it declares isinherited '{isInherited}'. Only 0 (Team privileges only) is supported.");
            }
            holderPrivilege = Text(root, "holderPrivilege");
            if (string.IsNullOrWhiteSpace(holderPrivilege))
            {
                throw Invalid(file, "it declares a directly assigned role with no holderPrivilege (the privilege every holder must hold).");
            }
            requiresOrgSetting = Text(root, "requiresOrgSetting");
            if (!string.Equals(requiresOrgSetting, CrossUnitOrgSetting, StringComparison.Ordinal))
            {
                throw Invalid(file, $"it names requiresOrgSetting '{requiresOrgSetting}'. A directly assigned role from the customer " +
                    $"top unit's copy needs '{CrossUnitOrgSetting}'.");
            }
            teamName = null;
        }
        else
        {
            throw Invalid(file, $"it names assignment '{assignment}'. Only '{TeamAssignment}' (or absent) and '{UsersAssignment}' are supported.");
        }

        var businessUnit = Text(root, "businessUnit");
        if (!string.Equals(businessUnit, RequiredBusinessUnit, StringComparison.Ordinal))
        {
            throw Invalid(file, $"it names business unit '{businessUnit}'. Only '{RequiredBusinessUnit}' (each customer's top " +
                "business unit) is supported, by design (owner round 136).");
        }
        var roleName = Text(root, "roleName");
        if (string.IsNullOrWhiteSpace(roleName))
        {
            throw Invalid(file, "it has no 'roleName'.");
        }

        return new CustomerOwnerRoleDefinition(file, assignment!, teamName, roleName, depth!, ReadTables(file, root),
            holderPrivilege, requiresOrgSetting);
    }

    /// <summary>The script's Read-DirectConfig rules: a memberless owner team in the Direct unit, Read at Basic.</summary>
    private static CustomerOwnerRoleDefinition ParseDirect(string file, string json)
    {
        using var document = ParseDocument(file, json);
        var root = document.RootElement;
        var businessUnit = Text(root, "businessUnit");
        if (!string.Equals(businessUnit, DirectBusinessUnit, StringComparison.Ordinal))
        {
            throw Invalid(file, $"it names business unit '{businessUnit}'. The Direct-message file names only '{DirectBusinessUnit}'.");
        }
        RequireSchemaVersion(file, root);
        var access = Text(root, "access");
        var depth = Text(root, "depth");
        if (!string.Equals(access, RequiredAccess, StringComparison.Ordinal) || !string.Equals(depth, RequiredDepth, StringComparison.Ordinal))
        {
            throw Invalid(file, $"it asks for access '{access}' at depth '{depth}'. Only {RequiredAccess} at {RequiredDepth} is supported, by design.");
        }
        foreach (var field in new[] { "teamName", "roleName" })
        {
            if (string.IsNullOrWhiteSpace(Text(root, field)))
            {
                throw Invalid(file, $"it has no '{field}'.");
            }
        }
        return new CustomerOwnerRoleDefinition(file, TeamAssignment, Text(root, "teamName"), Text(root, "roleName")!, depth!,
            ReadTables(file, root));
    }

    private static JsonDocument ParseDocument(string file, string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException ex)
        {
            throw Invalid(file, $"it is not JSON ({ex.Message}).");
        }
        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            document.Dispose();
            throw Invalid(file, "its root is not an object.");
        }
        return document;
    }

    private static void RequireSchemaVersion(string file, JsonElement root)
    {
        var schemaVersion = root.TryGetProperty("schemaVersion", out var version) && version.ValueKind == JsonValueKind.Number
            && version.TryGetInt32(out var parsedVersion)
            ? parsedVersion
            : 0;
        if (schemaVersion != 1)
        {
            throw Invalid(file, $"unsupported schemaVersion '{schemaVersion}'; this reader understands 1.");
        }
    }

    private static List<CustomerOwnerRoleTable> ReadTables(string file, JsonElement root)
    {
        if (!root.TryGetProperty("tables", out var tablesElement) || tablesElement.ValueKind != JsonValueKind.Array)
        {
            throw Invalid(file, "it lists no tables.");
        }

        var tables = new List<CustomerOwnerRoleTable>();
        foreach (var entry in tablesElement.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object)
            {
                throw Invalid(file, "a 'tables' entry is not an object.");
            }
            var logicalName = Text(entry, "logicalName");
            foreach (var field in new[] { "logicalName", "privilegeName", "reason", "evidence" })
            {
                if (string.IsNullOrWhiteSpace(Text(entry, field)))
                {
                    throw Invalid(file, $"entry '{logicalName ?? "(no logicalName)"}' has no '{field}'.");
                }
            }
            tables.Add(new CustomerOwnerRoleTable(logicalName!, Text(entry, "privilegeName")!));
        }

        if (tables.Count == 0)
        {
            throw Invalid(file, "it lists no tables.");
        }

        foreach (var (key, select) in new (string, Func<CustomerOwnerRoleTable, string>)[]
                 {
                     ("logicalName", t => t.LogicalName), ("privilegeName", t => t.PrivilegeName),
                 })
        {
            var duplicates = tables.GroupBy(select, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1)
                .Select(g => g.Key).ToArray();
            if (duplicates.Length > 0)
            {
                throw Invalid(file, $"it lists a {key} twice: {string.Join(", ", duplicates)}.");
            }
        }
        return tables;
    }

    private static CustomerOwnerRoleSet LoadEmbedded()
        => Parse(ReadResource(RestrictedContentResourceName, RestrictedContentFile),
            ReadResource(CustomerConfigurationResourceName, CustomerConfigurationFile),
            ReadResource(BillingRuleReaderResourceName, BillingRuleReaderFile),
            ReadResource(IpOwnerResourceName, IpOwnerFile),
            ReadResource(DirectMessageOwnerResourceName, DirectMessageOwnerFile));

    private static string ReadResource(string resourceName, string file)
    {
        var assembly = typeof(CustomerOwnerRoleSet).Assembly;
        using var stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException(
                $"The embedded resource '{resourceName}' is missing from {assembly.GetName().Name}. It is linked from " +
                $"config/{file} in Sprk.Provisioning.ControlPlane.Core.csproj; without it H7c cannot say which tables the " +
                "declared customer roles must read.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static InvalidOperationException Invalid(string file, string reason) =>
        new($"config/{file} is not a valid declared customer role: {reason}");

    /// <summary>The script's <c>$null -ne $c.field</c>: the property exists and is not JSON null.</summary>
    private static bool Present(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind != JsonValueKind.Null;

    /// <summary>A scalar as the script's <c>"$($c.field)"</c> renders it (a string as is, a number as written).</summary>
    private static string? AsString(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Number => value.GetRawText(),
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        _ => value.GetRawText(),
    };

    private static string? Text(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}

/// <summary>One declared customer role.</summary>
/// <param name="File">The config file name (e.g. <c>restricted-content-owner-role.json</c>).</param>
/// <param name="Assignment"><c>team</c> (a memberless owner team) or <c>users</c> (assigned directly to users).</param>
/// <param name="TeamName">The memberless Owner team in each customer top unit (the Direct-message team: in the Direct unit); null for a directly assigned role.</param>
/// <param name="RoleName">The role, created once in the root unit (Dataverse copies it into every child unit).</param>
/// <param name="Depth"><c>Basic</c> for an owner team's role; <c>Deep</c> for a directly assigned role.</param>
/// <param name="Tables">Every table the role reads, in file order.</param>
/// <param name="HolderPrivilege">A directly assigned role: the privilege every holder must hold; null otherwise.</param>
/// <param name="RequiresOrgSetting">A directly assigned role: the org setting it needs; null otherwise.</param>
public sealed record CustomerOwnerRoleDefinition(
    string File,
    string Assignment,
    string? TeamName,
    string RoleName,
    string Depth,
    IReadOnlyList<CustomerOwnerRoleTable> Tables,
    string? HolderPrivilege = null,
    string? RequiresOrgSetting = null)
{
    /// <summary>True for a role assigned directly to users (no team holds it).</summary>
    public bool IsAssignedToUsers => string.Equals(Assignment, CustomerOwnerRoleSet.UsersAssignment, StringComparison.Ordinal);
}

/// <summary>One table of a declared role.</summary>
/// <param name="LogicalName">The table (e.g. <c>sprk_policy</c>).</param>
/// <param name="PrivilegeName">Its Read privilege's exact name from metadata (casing follows the schema name).</param>
public sealed record CustomerOwnerRoleTable(string LogicalName, string PrivilegeName);
