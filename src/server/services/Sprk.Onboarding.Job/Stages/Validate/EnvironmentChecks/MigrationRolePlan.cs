using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Crm.Sdk.Messages;

namespace Sprk.Onboarding.Job.Stages.Validate.EnvironmentChecks;

/// <summary>
/// What the job's identity may do in Dataverse, and through which roles: <c>config/onboarding-migration-role.json</c>, the file the role
/// scripts read too (<c>scripts/onboarding/OnboardingMigrationRole.psm1</c>). A change of that file is uac-r2's decision.
/// </summary>
/// <remarks>Component justification (CLAUDE.md section 11): Existing: the script module, which the job cannot call. Extension: both read one
/// file, so the rules stand once. Cost of doing nothing: the job checks itself against a second list that drifts from the role.</remarks>
internal sealed class MigrationRolePlan
{
    /// <summary>The name of the embedded file.</summary>
    internal const string ResourceName = "onboarding-migration-role.json";

    private const string FirstField = "changesAreDecidedBy";
    private const string Direct = "direct";
    private const string DefaultTeam = "default team";

    private static readonly string[] Groups = ["loaded", "batch", "stageRun", "reference", "mapping", "automation", "identity"];

    /// <summary>The groups whose tables the job writes.</summary>
    private static readonly HashSet<string> WrittenGroups = ["loaded", "batch", "stageRun"];

    /// <summary>The groups whose rows must all be seen: at a narrower depth Dataverse leaves rows out and says nothing.</summary>
    private static readonly HashSet<string> WholeGroups = ["mapping", "automation"];

    private static readonly JsonSerializerOptions Strict = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        AllowDuplicateProperties = false,
    };

    private MigrationRolePlan(PlanFile file, string hash)
    {
        Hash = hash;
        Role = file.Role.Id;
        Rights = file.Tables.SelectMany(group => group.Names.Select(name => (Name: name, group.Rights))).ToDictionary(
            table => table.Name,
            table => (IReadOnlyDictionary<string, PrivilegeDepth>)table.Rights.ToDictionary(right => right.Key, right => DepthOf(right.Value)),
            StringComparer.Ordinal);
        Written = [.. file.Tables.Where(group => WrittenGroups.Contains(group.Group)).SelectMany(group => group.Names)];
        ReadWhole = [.. file.Tables.Where(group => WholeGroups.Contains(group.Group)).SelectMany(group => group.Names)];
        PlatformDefaults = file.PlatformDefaults;
        PlannedRoles = [.. file.PlannedRoles.Select(role => new PlannedRole(role.RootId, role.Name, role.Route == Direct))];
        TeamRefusedRights = file.TeamRefusedRights;
        TeamRightExceptions = [.. file.TeamRightExceptions.Select(line =>
            new TeamRightException(line.RoleRootId, line.Table, line.Right, line.Route == Direct, DepthOf(line.MaxDepth)))];
    }

    /// <summary>SHA-256 of the file's text with LF line ends, lower-case hex: the value the role scripts print.</summary>
    public string Hash { get; }

    /// <summary>The root role id of the migration role.</summary>
    public Guid Role { get; }

    /// <summary>Per table the rights the migration role holds, each with its depth.</summary>
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, PrivilegeDepth>> Rights { get; }

    /// <summary>The tables the job writes.</summary>
    public IReadOnlyList<string> Written { get; }

    /// <summary>The tables of which the job must see every row.</summary>
    public IReadOnlyList<string> ReadWhole { get; }

    /// <summary>The privileges Dataverse puts on every new role.</summary>
    public IReadOnlyList<string> PlatformDefaults { get; }

    /// <summary>The only roles the identity may hold, each by its one route.</summary>
    public IReadOnlyList<PlannedRole> PlannedRoles { get; }

    /// <summary>The rights a team's role may not add on <see cref="Written"/>, apart from <see cref="TeamRightExceptions"/>;
    /// what the identity can do over all its roles is asked for the same rights.</summary>
    public IReadOnlyList<string> TeamRefusedRights { get; }

    /// <summary>The closed list of rights that a team's role may add.</summary>
    public IReadOnlyList<TeamRightException> TeamRightExceptions { get; }

    /// <summary>The plan built into the job.</summary>
    public static MigrationRolePlan Embedded()
    {
        using var reader = new StreamReader(typeof(MigrationRolePlan).Assembly.GetManifestResourceStream(ResourceName)!);
        return Parse(reader.ReadToEnd());
    }

    /// <exception cref="InvalidDataException">A field is missing, unknown, blank or of an unknown value.</exception>
    public static MigrationRolePlan Parse(string json)
    {
        var text = json.Replace("\r\n", "\n", StringComparison.Ordinal);
        PlanFile file;
        try
        {
            file = JsonSerializer.Deserialize<PlanFile>(text, Strict) ?? throw Invalid("it is empty");
            using var document = JsonDocument.Parse(text);
            Require(document.RootElement.EnumerateObject().First().Name == FirstField, "its first field does not say who decides a change");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"{ResourceName}: {ex.Message}", ex);
        }

        Texts([file.ChangesAreDecidedBy, file.Role.Name], "the head");
        Require(file.Tables.Select(group => group.Group).SequenceEqual(Groups, StringComparer.Ordinal), "the groups of 'tables' are not the known ones");
        foreach (var group in file.Tables)
        {
            Texts(group.Names, group.Group);
            Texts(group.Rights.Keys, group.Group);
            foreach (var depth in group.Rights.Values)
            {
                DepthOf(depth);
            }
        }

        var names = file.Tables.SelectMany(group => group.Names).ToList();
        Require(names.Distinct(StringComparer.Ordinal).Count() == names.Count, "a table stands in two places");
        Texts(file.PlatformDefaults, "platformDefaults");
        Texts(file.TeamRefusedRights, "teamRefusedRights");
        Texts(file.PlannedRoles.Select(role => role.Name), "plannedRoles");
        Require(
            file.PlannedRoles.Select(role => role.Route).Concat(file.TeamRightExceptions.Select(line => line.Route)).All(route => route is Direct or DefaultTeam),
            "a route is unknown");
        Require(file.PlannedRoles.Count(role => role.RootId == file.Role.Id && role.Route == Direct) == 1, "plannedRoles does not hold the role itself, held directly");
        foreach (var line in file.TeamRightExceptions)
        {
            Texts([line.Table, line.Right, line.Reason], "teamRightExceptions");
            DepthOf(line.MaxDepth);
        }

        return new MigrationRolePlan(file, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text))));
    }

    private static PrivilegeDepth DepthOf(string name) => name switch
    {
        nameof(PrivilegeDepth.Basic) => PrivilegeDepth.Basic,
        nameof(PrivilegeDepth.Local) => PrivilegeDepth.Local,
        nameof(PrivilegeDepth.Deep) => PrivilegeDepth.Deep,
        nameof(PrivilegeDepth.Global) => PrivilegeDepth.Global,
        _ => throw Invalid("a depth is unknown"),
    };

    private static void Texts(IEnumerable<string> texts, string where)
    {
        var list = texts.ToList();
        Require(list.Count > 0 && !list.Exists(string.IsNullOrWhiteSpace), $"{where} lacks a text");
    }

    private static void Require(bool holds, string why)
    {
        if (!holds)
        {
            throw Invalid(why);
        }
    }

    private static InvalidDataException Invalid(string why) => new($"{ResourceName}: {why}.");

    private sealed record PlanFile(
        string ChangesAreDecidedBy, FileRole Role, List<FileTables> Tables, List<string> PlatformDefaults, List<FilePlannedRole> PlannedRoles,
        List<string> TeamRefusedRights, List<FileException> TeamRightExceptions);

    private sealed record FileRole(Guid Id, string Name);

    private sealed record FileTables(string Group, List<string> Names, Dictionary<string, string> Rights);

    private sealed record FilePlannedRole(Guid RootId, string Name, string Route);

    private sealed record FileException(Guid RoleRootId, string Table, string Right, string Route, string MaxDepth, string Reason);
}

/// <summary>A role the identity may hold.</summary>
/// <param name="RootId">The root role: every business unit holds its own copy.</param>
/// <param name="Name">The role's name.</param>
/// <param name="IsDirect">True when the identity holds it itself; false when it comes through the default team of its own unit.</param>
internal sealed record PlannedRole(Guid RootId, string Name, bool IsDirect);

/// <summary>A right that a role may add on a table the job writes, up to a depth.</summary>
internal sealed record TeamRightException(Guid RoleRootId, string Table, string Right, bool IsDirect, PrivilegeDepth MaxDepth);
