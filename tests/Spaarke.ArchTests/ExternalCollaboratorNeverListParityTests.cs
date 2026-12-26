using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// The "never" list of the External Collaborator role lives in THREE places, and a table added to one and not the others breaks
/// a different thing each time:
/// <list type="number">
/// <item><c>config/external-collaborator-role.json</c> "never" (what <c>scripts/Set-ExternalCollaboratorRole.ps1</c> applies);</item>
/// <item><c>ExternalCollaboratorRoleDefinition.NeverTables</c> in the control plane (what <c>Parse</c> accepts; a file that differs
/// is REFUSED, so H7b and H11c, the two handlers that load the role, cannot load it at all);</item>
/// <item><see cref="ExternalCollaboratorRoleGuardTests.NeverTables"/> (what the role guard checks).</item>
/// </list>
/// IP tasks 030, 050 and 060 added tables to the file and this guard but not to the control-plane list; the failure showed only
/// when H7b or H11c loaded the role (regression fixed in cb377bd3e9). This test fails, naming the table and the copy that lacks it, the moment the
/// three differ. The control plane is not a ProjectReference of this project (see the csproj note), so its list is read from the
/// source file; the parse is fail-closed (a moved or reshaped list fails here instead of passing on nothing).
/// <para><b>Procedure when adding a never table</b> (the whole change, in one commit): (1) add the entry to the "never" array of
/// <c>config/external-collaborator-role.json</c>; (2) add the name to <c>ExternalCollaboratorRoleDefinition.NeverTables</c>;
/// (3) add the name to <c>ExternalCollaboratorRoleGuardTests.NeverTables</c>; (4) run this class and the control-plane
/// <c>ExternalCollaboratorRoleDefinitionTests</c>. The findings below say which of the three to change.</para>
/// <para>Runs: Tier 1 blocking runs the full ArchTests suite on every pull request (<c>ci-tier1-blocking.yml</c>, no path filter).
/// Enforced by: this guard; controls: the live trio gives no finding, and a table added to or removed from any one copy gives its
/// finding.</para>
/// </summary>
public class ExternalCollaboratorNeverListParityTests
{
    private const string DefinitionRelativePath =
        "src/server/services/Sprk.Provisioning.ControlPlane.Core/Handlers/SecureRecordSetup/ExternalCollaboratorRoleDefinition.cs";

    private const string FileCopy = "config/external-collaborator-role.json";
    private const string ControlPlaneCopy = "ExternalCollaboratorRoleDefinition.NeverTables";
    private const string GuardCopy = "ExternalCollaboratorRoleGuardTests.NeverTables";

    private static readonly Regex Literal = new("\"([^\"]+)\"", RegexOptions.Compiled);

    /// <summary>The logical names of the file's "never" array.</summary>
    internal static IReadOnlyList<string> FileNever(string json)
    {
        var root = JsonNode.Parse(json)?.AsObject() ?? throw new InvalidOperationException("the role file is not an object");
        var never = root["never"] as JsonArray ?? throw new InvalidOperationException("the role file has no never array");
        return never.Select(e => e?["logicalName"]?.GetValue<string>() ?? throw new InvalidOperationException("a never entry has no logicalName")).ToList();
    }

    /// <summary>
    /// The string literals of the <c>NeverTables</c> initializer in <paramref name="source"/>: from the line holding
    /// <c>NeverTables =</c> to the line closing it with <c>];</c>, comments dropped. Throws when the list is absent or empty.
    /// </summary>
    internal static IReadOnlyList<string> SourceNever(string source)
    {
        var lines = source.Split('\n').Select(l => SourceScan.StripLineComment(l.TrimEnd('\r'))).ToList();
        var start = lines.FindIndex(l => Regex.IsMatch(l, @"\bNeverTables\s*="));
        if (start < 0)
            throw new InvalidOperationException("no 'NeverTables =' initializer found; update this guard with the move");

        var names = new List<string>();
        for (var i = start; i < lines.Count; i++)
        {
            names.AddRange(Literal.Matches(lines[i]).Select(m => m.Groups[1].Value));
            if (lines[i].Contains("];", StringComparison.Ordinal))
                break;
        }

        if (names.Count == 0)
            throw new InvalidOperationException("the NeverTables initializer holds no table names; update this guard with the change");
        return names;
    }

    /// <summary>Every way the three copies differ; empty when they hold the same set.</summary>
    internal static IReadOnlyList<string> Drift(IEnumerable<string> file, IEnumerable<string> controlPlane, IEnumerable<string> guard)
    {
        var copies = new (string Name, HashSet<string> Tables)[]
        {
            (FileCopy, file.ToHashSet(StringComparer.OrdinalIgnoreCase)),
            (ControlPlaneCopy, controlPlane.ToHashSet(StringComparer.OrdinalIgnoreCase)),
            (GuardCopy, guard.ToHashSet(StringComparer.OrdinalIgnoreCase)),
        };

        var findings = new List<string>();
        var all = copies.SelectMany(c => c.Tables).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(t => t, StringComparer.Ordinal);
        foreach (var table in all)
        {
            var lacking = copies.Where(c => !c.Tables.Contains(table)).Select(c => c.Name).ToList();
            if (lacking.Count > 0)
                findings.Add($"{table}: a never table that {string.Join(" and ", lacking)} does not list (all three copies must match)");
        }

        return findings;
    }

    private static string LiveJson() => File.ReadAllText(Path.Combine(SourceScan.RepoRoot, "config", ExternalCollaboratorRoleGuardTests.FileName));

    private static string LiveSource() => SourceScan.ReadText(Path.Combine(SourceScan.RepoRoot, DefinitionRelativePath.Replace('/', Path.DirectorySeparatorChar)));

    private static IReadOnlyList<string> LiveFindings(string? json = null, string? source = null) =>
        Drift(FileNever(json ?? LiveJson()), SourceNever(source ?? LiveSource()), ExternalCollaboratorRoleGuardTests.NeverTables);

    /// <summary>Must-not-fire: the checked-in trio is one set (and the sets are not empty, so equality is not vacuous).</summary>
    [Fact]
    public void TheCheckedInNeverLists_AreOneSet()
    {
        Assert.NotEmpty(FileNever(LiveJson()));
        Assert.Equal(ExternalCollaboratorRoleGuardTests.NeverTables.Length, SourceNever(LiveSource()).Count);
        Assert.Empty(LiveFindings());
    }

    /// <summary>Must-fire: a table added to the file only, to the control plane only, or to the guard only each fails, naming who lacks it.</summary>
    [Fact]
    public void ATableOnOneSideOnly_GivesItsFinding()
    {
        var file = FileNever(LiveJson());
        var controlPlane = SourceNever(LiveSource());
        var guard = ExternalCollaboratorRoleGuardTests.NeverTables;

        var inFile = Drift(file.Append("sprk_seeded"), controlPlane, guard);
        Assert.Contains($"sprk_seeded: a never table that {ControlPlaneCopy} and {GuardCopy} does not list", inFile.Single(), StringComparison.Ordinal);

        var inControlPlane = Drift(file, controlPlane.Append("sprk_seeded"), guard);
        Assert.Contains($"{FileCopy} and {GuardCopy} does not list", inControlPlane.Single(), StringComparison.Ordinal);

        var inGuard = Drift(file, controlPlane, guard.Append("sprk_seeded"));
        Assert.Contains($"{FileCopy} and {ControlPlaneCopy} does not list", inGuard.Single(), StringComparison.Ordinal);
    }

    /// <summary>Must-fire: a table dropped from any one copy fails (the regression that shipped: the file and guard had it, the C# list did not).</summary>
    [Fact]
    public void ATableMissingFromOneCopy_GivesItsFinding()
    {
        var file = FileNever(LiveJson());
        var controlPlane = SourceNever(LiveSource());
        var guard = ExternalCollaboratorRoleGuardTests.NeverTables;

        Assert.Single(Drift(file.Where(t => t != "sprk_iprenewal"), controlPlane, guard));
        Assert.Single(Drift(file, controlPlane.Where(t => t != "sprk_iprenewal"), guard));
        Assert.Single(Drift(file, controlPlane, guard.Where(t => t != "sprk_iprenewal")));
    }

    /// <summary>Must-fire on the real parse path: a table seeded into the C# source text, and one into the JSON text, each fail.</summary>
    [Fact]
    public void ASeededTableInTheSourceOrTheJson_GivesItsFinding()
    {
        var seededSource = LiveSource().Replace("\"sprk_iprenewal\",", "\"sprk_iprenewal\", \"sprk_seeded\",", StringComparison.Ordinal);
        Assert.NotEqual(LiveSource(), seededSource);
        Assert.Contains(LiveFindings(source: seededSource), f => f.StartsWith("sprk_seeded:", StringComparison.Ordinal));

        var seededJson = JsonNode.Parse(LiveJson())!.AsObject();
        seededJson["never"]!.AsArray().Add(new JsonObject { ["logicalName"] = "sprk_seeded", ["reason"] = "seeded" });
        Assert.Contains(LiveFindings(json: seededJson.ToJsonString()), f => f.StartsWith("sprk_seeded:", StringComparison.Ordinal));
    }

    /// <summary>Must-fire: a list that moves or is reshaped fails the parse instead of passing on nothing.</summary>
    [Fact]
    public void AnAbsentOrEmptyList_FailsClosed()
    {
        Assert.Throws<InvalidOperationException>(() => SourceNever("public sealed class X { }"));
        Assert.Throws<InvalidOperationException>(() => SourceNever("static readonly string[] NeverTables = [\n];"));
    }
}
