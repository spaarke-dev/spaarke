using System.Text.Json.Nodes;
using System.Xml.Linq;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-rules-engine-r1 413a-2b (D6, uac-r2 ruling 2026-12-11, condition 3): no security role grants Read on
/// <c>sprk_rulesimulation</c> at Business Unit (<c>Local</c>), Deep (<c>Deep</c>) or Organization (<c>Global</c>) depth. A change set
/// row is owned by the customer's restricted-content owner team in the customer's top business unit, and the BFF is its only reader
/// (it filters per reader): any depth above Basic reaches every change set of the unit, and Organization depth every customer's. Basic
/// is allowed: it is how the memberless owner team's own role (<c>config/restricted-content-owner-role.json</c>) lets Dataverse accept
/// the team as the owner.
/// <para>And no role holds Create, Write, AppendTo, Assign, Share or Delete on the table at any depth (<see cref="ChangeVerbs"/>): only the
/// BFF application user changes a row, through its typed writers (<c>WriterOnlyTablesWritersGuardTests</c>), and the settings apply's preview
/// check rests on that (docs/data-model/sprk_rulesimulation.md, Security). That rule reads the same role definitions, every
/// <c>config/*.json</c> (<see cref="JsonChangeFindings"/>) and the control plane's sources (a privilege named in code).</para>
/// <para>Two sources, the role census: every role definition under <c>src/dataverse/solutions/**/Roles/*.xml</c>
/// (<see cref="ProcedureRolePrivilegeGuardTests.RoleFiles"/>), and every declared role file <c>config/*role*.json</c> — an entry that
/// names the table (or its Read privilege) must sit at <c>depth</c> Basic (its own, else the file's); an entry naming another verb's
/// privilege is skipped. A name inside a string array (<c>writerRole { depth, privileges: [ ... ] }</c>) is judged at the depth of the
/// object holding the array (uac-r2 pass 1 F3).</para>
/// Enforced by: this guard (Stop hook and CI), with must-fire and must-not-fire controls.
/// </summary>
public class RuleSimulationReadDepthGuardTests
{
    internal const string Table = "sprk_rulesimulation";
    internal const string ReadPrivilege = "prvReadsprk_rulesimulation";

    [Fact(DisplayName = "413a-2b D6: no role definition grants Read on sprk_rulesimulation above Basic (Business Unit, Deep or Global)")]
    public void NoRoleXmlGrantsWideReadOnRuleSimulations()
    {
        var solutionsRoot = Path.Combine(SourceScan.RepoRoot, "src", "dataverse", "solutions");
        var roles = ProcedureRolePrivilegeGuardTests.RoleFiles(solutionsRoot);
        Assert.True(roles.Count >= 12,
            $"Scanner found only {roles.Count} role definitions under {solutionsRoot}/**/Roles (expected >= 12). Repo root resolved to '{SourceScan.RepoRoot}'.");

        var violations = roles
            .SelectMany(path => XmlFindings(File.ReadAllText(path)).Select(v => $"{Path.GetRelativePath(SourceScan.RepoRoot, path)}: {v}"))
            .ToList();

        Assert.True(violations.Count == 0,
            "A role grants Read on sprk_rulesimulation above Basic (413a-2b D6: the BFF is the only reader of change sets and filters per "
            + "reader). Remove the grant or lower it to Basic:\n  " + string.Join("\n  ", violations));
    }

    [Fact(DisplayName = "413a-2b D6: no declared role file (config/*role*.json) holds sprk_rulesimulation above Basic; the restricted-content owner role holds it at Basic")]
    public void NoDeclaredRoleFileGrantsWideReadOnRuleSimulations()
    {
        var files = Directory.GetFiles(Path.Combine(SourceScan.RepoRoot, "config"), "*role*.json", SearchOption.TopDirectoryOnly);
        Assert.True(files.Length >= 10, $"Found only {files.Length} config/*role*.json files; the scan is not reading what it should.");

        var mentions = 0;
        var violations = new List<string>();
        foreach (var path in files)
        {
            var (found, findings) = JsonFindings(File.ReadAllText(path));
            mentions += found;
            violations.AddRange(findings.Select(f => $"{Path.GetFileName(path)}: {f}"));
        }

        Assert.True(violations.Count == 0,
            "A declared role file holds sprk_rulesimulation above Basic, or at no stated depth (413a-2b D6):\n  " + string.Join("\n  ", violations));
        Assert.True(mentions >= 1,
            "No declared role file names sprk_rulesimulation, but restricted-content-owner-role.json must (the owner team needs Read at Basic to own a change set).");
        Assert.Equal(1, JsonFindings(File.ReadAllText(Path.Combine(SourceScan.RepoRoot, "config", "restricted-content-owner-role.json"))).Mentions);
    }

    [Fact(DisplayName = "413a-2b D6 must fire: Read on sprk_rulesimulation at Local, Deep or Global is reported, in any case")]
    public void XmlGuard_FiresOnWideRead()
    {
        const string role = """
            <Role id="{00000000-0000-0000-0000-000000000041}" name="Spaarke Example">
              <RolePrivileges>
                <RolePrivilege name="prvReadsprk_RuleSimulation" level="Local" />
                <RolePrivilege name="PRVREADSPRK_RULESIMULATION" level="Deep" />
                <RolePrivilege name="prvReadsprk_rulesimulation" level="Global" />
              </RolePrivileges>
            </Role>
            """;

        var found = XmlFindings(role);

        Assert.Equal(3, found.Count);
        Assert.Contains(found, f => f.Contains("(Local)", StringComparison.Ordinal));
        Assert.Contains(found, f => f.Contains("(Deep)", StringComparison.Ordinal));
        Assert.Contains(found, f => f.Contains("(Global)", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "413a-2b D6 must not fire: Read at Basic, other verbs, other tables and look-alike names are not reported")]
    public void XmlGuard_IgnoresBasicOtherVerbsAndLookAlikes()
    {
        const string role = """
            <Role id="{00000000-0000-0000-0000-000000000042}" name="Restricted Content Owner">
              <RolePrivileges>
                <RolePrivilege name="prvReadsprk_RuleSimulation" level="Basic" />
                <RolePrivilege name="prvWritesprk_RuleSimulation" level="Global" />
                <RolePrivilege name="prvReadsprk_RuleSimulationX" level="Global" />
                <RolePrivilege name="xprvReadsprk_RuleSimulation" level="Global" />
                <RolePrivilege name="prvReadsprk_ruleset" level="Global" />
              </RolePrivileges>
            </Role>
            """;

        Assert.Empty(XmlFindings(role));
    }

    [Fact(DisplayName = "413a-2b D6 must fire / must not fire: declared role files — a Global or Deep entry, or no depth, is reported; Basic and other verbs are not")]
    public void JsonGuard_MustFireAndMustNotFire()
    {
        const string wideFile = """{ "access": "Read", "depth": "Global", "tables": [ { "logicalName": "sprk_rulesimulation" } ] }""";
        const string deepEntry = """{ "changes": [ { "table": "sprk_rulesimulation", "privilege": "prvReadsprk_RuleSimulation", "depth": "Deep" } ] }""";
        const string noDepth = """{ "tables": [ { "logicalName": "SPRK_RULESIMULATION" } ] }""";
        Assert.Single(JsonFindings(wideFile).Findings);
        Assert.Single(JsonFindings(deepEntry).Findings);
        Assert.Single(JsonFindings(noDepth).Findings);

        const string basicFile = """{ "access": "Read", "depth": "Basic", "tables": [ { "logicalName": "sprk_rulesimulation", "privilegeName": "prvReadsprk_RuleSimulation" } ] }""";
        const string otherVerb = """{ "changes": [ { "table": "sprk_rulesimulation", "privilege": "prvWritesprk_RuleSimulation", "depth": "Global" } ] }""";
        const string otherTable = """{ "depth": "Global", "tables": [ { "logicalName": "sprk_rulesimulationx" }, { "logicalName": "sprk_ruleset" } ] }""";
        var basic = JsonFindings(basicFile);
        Assert.Empty(basic.Findings);
        Assert.Equal(1, basic.Mentions);
        Assert.Empty(JsonFindings(otherVerb).Findings);
        Assert.Empty(JsonFindings(otherTable).Findings);
        Assert.Equal(0, JsonFindings(otherTable).Mentions);
    }

    [Fact(DisplayName = "413a-2b D6 must fire / must not fire: a Read privilege inside a string array is judged at its object's depth (writerRole { depth, privileges: [...] })")]
    public void JsonGuard_JudgesPrivilegeArraysAtTheirObjectsDepth()
    {
        // The shape of config/contact-organization-membership-role.json's writerRole (uac-r2 pass 1 F3).
        const string globalArray = """{ "writerRole": { "roleName": "Spaarke Example", "depth": "Global", "privileges": [ "prvCreatesprk_RuleSimulation", "PRVREADSPRK_RULESIMULATION" ] } }""";
        const string inheritedDeep = """{ "depth": "Deep", "writerRole": { "roleName": "Spaarke Example", "privileges": [ "prvReadsprk_RuleSimulation" ] } }""";
        const string nestedArray = """{ "role": { "depth": "Local", "grants": [ [ "prvReadsprk_RuleSimulation" ] ] } }""";
        Assert.Single(JsonFindings(globalArray).Findings);
        Assert.Contains("'Global'", JsonFindings(globalArray).Findings[0], StringComparison.Ordinal);
        Assert.Single(JsonFindings(inheritedDeep).Findings);
        Assert.Single(JsonFindings(nestedArray).Findings);

        const string basicArray = """{ "writerRole": { "depth": "Basic", "privileges": [ "prvReadsprk_RuleSimulation" ] } }""";
        const string otherVerbs = """{ "writerRole": { "depth": "Global", "privileges": [ "prvWritesprk_RuleSimulation", "prvReadsprk_RuleSimulationX", "prvReadsprk_ruleset" ] } }""";
        var basic = JsonFindings(basicArray);
        Assert.Empty(basic.Findings);
        Assert.Equal(1, basic.Mentions);
        var other = JsonFindings(otherVerbs);
        Assert.Empty(other.Findings);
        Assert.Equal(0, other.Mentions);
    }

    /// <summary>The rights that create or change a row, or let a role hand it on. No role holds one on the table, at any depth.</summary>
    internal static readonly string[] ChangeVerbs = ["Create", "Write", "AppendTo", "Assign", "Share", "Delete"];

    [Fact(DisplayName = "No role definition grants Create, Write, AppendTo, Assign, Share or Delete on sprk_rulesimulation, at any depth")]
    public void NoRoleXmlGrantsAChangeOfRuleSimulations()
    {
        var roles = ProcedureRolePrivilegeGuardTests.RoleFiles(Path.Combine(SourceScan.RepoRoot, "src", "dataverse", "solutions"));
        Assert.True(roles.Count >= 12, $"Scanner found only {roles.Count} role definitions (expected >= 12).");

        var violations = roles
            .SelectMany(path => XmlChangeFindings(File.ReadAllText(path)).Select(v => $"{Path.GetRelativePath(SourceScan.RepoRoot, path)}: {v}"))
            .ToList();

        Assert.True(violations.Count == 0,
            "A role grants a right to change sprk_rulesimulation. Only the BFF application user changes the table; remove the grant:\n  "
            + string.Join("\n  ", violations));
    }

    [Fact(DisplayName = "No config file (config/*.json) and no control-plane source grants Create, Write, AppendTo, Assign, Share or Delete on sprk_rulesimulation")]
    public void NoConfigFileOrControlPlaneSourceGrantsAChangeOfRuleSimulations()
    {
        var files = Directory.GetFiles(Path.Combine(SourceScan.RepoRoot, "config"), "*.json", SearchOption.TopDirectoryOnly);
        Assert.True(files.Length >= 20, $"Found only {files.Length} config/*.json files; the scan is not reading what it should.");
        var sources = Directory.GetFiles(
            Path.Combine(SourceScan.RepoRoot, "src", "server", "services", "Sprk.Provisioning.ControlPlane.Core"), "*.cs", SearchOption.AllDirectories);
        Assert.True(sources.Length >= 100, $"Found only {sources.Length} control-plane source files; the scan is not reading what it should.");

        var violations = files.SelectMany(path => JsonChangeFindings(File.ReadAllText(path)).Select(f => $"config/{Path.GetFileName(path)}: {f}"))
            .Concat(sources.SelectMany(path => ChangePrivileges.Where(p => File.ReadAllText(path).Contains(p, StringComparison.OrdinalIgnoreCase))
                .Select(p => $"{Path.GetRelativePath(SourceScan.RepoRoot, path)}: names {p}")))
            .ToList();

        Assert.True(violations.Count == 0,
            "A role list grants a right to change sprk_rulesimulation, or lists the table without saying which rights it gives. Only the BFF "
            + "application user changes the table; list Read only, or remove the entry:\n  " + string.Join("\n  ", violations));
    }

    [Fact(DisplayName = "Change rights must fire / must not fire: each of the six verbs in a role definition is reported at any level; Read, look-alikes and other tables are not")]
    public void XmlChangeGuard_MustFireAndMustNotFire()
    {
        static string Role(params string[] privileges) =>
            "<Role name=\"Spaarke Example\"><RolePrivileges>"
            + string.Concat(privileges.Select(p => $"<RolePrivilege name=\"{p}\" level=\"Basic\" />")) + "</RolePrivileges></Role>";

        foreach (var verb in ChangeVerbs)
        {
            Assert.Equal([$"prv{verb}sprk_RuleSimulation (Basic)"], XmlChangeFindings(Role($"prv{verb}sprk_RuleSimulation")));
            Assert.Single(XmlChangeFindings(Role($"PRV{verb.ToUpperInvariant()}SPRK_RULESIMULATION")));
        }

        Assert.Empty(XmlChangeFindings(Role("prvReadsprk_RuleSimulation", "prvWritesprk_RuleSimulationX", "xprvWritesprk_RuleSimulation", "prvWritesprk_ruleset")));
    }

    [Fact(DisplayName = "Change rights must fire / must not fire: config files — a privilege name, a verb, an access list, inherited access, or an entry that states no right")]
    public void JsonChangeGuard_MustFireAndMustNotFire()
    {
        foreach (var verb in ChangeVerbs)
        {
            Assert.Single(JsonChangeFindings($$"""{ "changes": [ { "role": "R", "privilege": "prv{{verb}}sprk_RuleSimulation", "depth": "Basic" } ] }"""));
            Assert.Single(JsonChangeFindings($$"""{ "writerRole": { "privileges": [ "prvReadsprk_RuleSimulation", "PRV{{verb.ToUpperInvariant()}}SPRK_RULESIMULATION" ] } }"""));
            Assert.Single(JsonChangeFindings($$"""{ "grants": [ { "table": "sprk_rulesimulation", "verb": "{{verb}}" } ] }"""));
            Assert.Single(JsonChangeFindings($$"""{ "lineage": [ { "logicalName": "SPRK_RULESIMULATION", "access": [ "Read", "{{verb}}" ] } ] }"""));
            Assert.Single(JsonChangeFindings($$"""{ "access": "{{verb}}", "tables": [ { "logicalName": "sprk_rulesimulation" } ] }"""));
        }

        // config/billing-admin-role-grants.json's shape: the table in one list, the verbs in another. An entry that states no right is reported.
        Assert.Single(JsonChangeFindings("""{ "adminTables": [ { "logicalName": "sprk_rulesimulation" } ], "adminVerbs": [ { "verb": "Write" } ] }"""));
        Assert.Single(JsonChangeFindings("""{ "grants": { "tables": [ "sprk_rulesimulation" ] } }"""));

        Assert.Empty(JsonChangeFindings("""{ "access": "Read", "tables": [ { "logicalName": "sprk_rulesimulation", "privilegeName": "prvReadsprk_RuleSimulation" } ] }"""));
        Assert.Empty(JsonChangeFindings("""{ "changes": [ { "table": "sprk_rulesimulation", "privilege": "prvReadsprk_RuleSimulation" } ] }"""));
        Assert.Empty(JsonChangeFindings("""{ "grants": [ { "table": "sprk_rulesimulation", "verb": "Read" }, { "table": "sprk_ruleset", "verb": "Write" } ] }"""));
        Assert.Empty(JsonChangeFindings("""{ "never": [ { "logicalName": "sprk_rulesimulation" } ], "excluded": [ { "logicalName": "sprk_rulesimulation" } ] }"""));
        Assert.Empty(JsonChangeFindings("""{ "tables": [ { "logicalName": "sprk_rulesimulationx" } ], "privileges": [ "prvWritesprk_RuleSimulationX" ] }"""));
    }

    private static readonly string[] ChangePrivileges = ChangeVerbs.Select(verb => $"prv{verb}{Table}").ToArray();

    /// <summary>Every change right (<see cref="ChangeVerbs"/>) on <c>sprk_rulesimulation</c> in one role definition, as "name (level)".</summary>
    internal static List<string> XmlChangeFindings(string roleXml) =>
        XDocument.Parse(roleXml)
            .Descendants()
            .Where(e => e.Name.LocalName == "RolePrivilege")
            .Where(e => ChangePrivileges.Contains((string?)e.Attribute("name") ?? string.Empty, StringComparer.OrdinalIgnoreCase))
            .Select(e => $"{(string?)e.Attribute("name")} ({(string?)e.Attribute("level") ?? "?"})")
            .ToList();

    /// <summary>
    /// The entries of one config file that give a change right on <c>sprk_rulesimulation</c>: an entry holding such a privilege's name (as a
    /// value, or in a string array it holds), or an entry naming the table whose rights — its own <c>access</c> / <c>verb</c> or its Read
    /// privilege's name, else the <c>access</c> of the objects around it — include a change verb or are not stated (fail closed: a file may
    /// keep the verbs in another list). A <c>never</c> or <c>excluded</c> list names what a role does not hold and is skipped.
    /// </summary>
    internal static List<string> JsonChangeFindings(string json)
    {
        var findings = new List<string>();
        Visit(JsonNode.Parse(json), []);
        return findings;

        void Visit(JsonNode? node, string[] inherited)
        {
            if (node is JsonArray array)
            {
                foreach (var child in array)
                    Visit(child, inherited);
                return;
            }

            if (node is not JsonObject entry)
                return;

            var stated = Strings(entry["access"]).Concat(Strings(entry["verb"])).ToArray();
            var rights = stated.Length > 0 ? stated : inherited;
            var values = entry.SelectMany(p => Strings(p.Value)).ToArray();
            var named = values.Where(v => ChangePrivileges.Contains(v, StringComparer.OrdinalIgnoreCase)).ToArray();
            if (named.Length > 0)
            {
                findings.Add("names " + string.Join(", ", named));
            }
            else if (values.Contains(Table, StringComparer.OrdinalIgnoreCase))
            {
                var changes = rights.Where(r => ChangeVerbs.Contains(r, StringComparer.OrdinalIgnoreCase)).ToArray();
                if (changes.Length > 0)
                    findings.Add($"{Table} with {string.Join(", ", changes)}");
                else if (rights.Length == 0 && !values.Contains(ReadPrivilege, StringComparer.OrdinalIgnoreCase))
                    findings.Add($"{Table} with no right stated");
            }

            foreach (var (name, child) in entry)
            {
                if (name is not ("never" or "excluded"))
                    Visit(child, rights);
            }
        }
    }

    /// <summary>Every Read of <c>sprk_rulesimulation</c> above Basic in one role definition, as "name (level)".</summary>
    internal static List<string> XmlFindings(string roleXml) =>
        XDocument.Parse(roleXml)
            .Descendants()
            .Where(e => e.Name.LocalName == "RolePrivilege")
            .Select(e => (Name: (string?)e.Attribute("name") ?? string.Empty, Level: (string?)e.Attribute("level") ?? "?"))
            .Where(p => string.Equals(p.Name, ReadPrivilege, StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(p.Level, "Basic", StringComparison.OrdinalIgnoreCase))
            .Select(p => $"{p.Name} ({p.Level})")
            .ToList();

    /// <summary>
    /// The entries of one declared role file that name <c>sprk_rulesimulation</c> or its Read privilege (an object holding either as a
    /// string value, or as an element of a string array it holds, at any array nesting), and of those the ones not at Basic — the
    /// entry's own <c>depth</c>, else the file's. An entry whose <c>privilege</c> / <c>privilegeName</c> is another verb's is skipped
    /// (not a mention).
    /// </summary>
    internal static (int Mentions, List<string> Findings) JsonFindings(string json)
    {
        var root = JsonNode.Parse(json) as JsonObject ?? throw new InvalidOperationException("a declared role file is not a JSON object");
        var fileDepth = Text(root, "depth");
        var mentions = 0;
        var findings = new List<string>();
        foreach (var entry in Objects(root))
        {
            var values = entry.SelectMany(p => Strings(p.Value)).ToArray();
            if (!values.Any(v => string.Equals(v, Table, StringComparison.OrdinalIgnoreCase) || string.Equals(v, ReadPrivilege, StringComparison.OrdinalIgnoreCase)))
                continue;
            var privilege = Text(entry, "privilege") ?? Text(entry, "privilegeName");
            if (privilege is not null && !string.Equals(privilege, ReadPrivilege, StringComparison.OrdinalIgnoreCase))
                continue;

            mentions++;
            var depth = Text(entry, "depth") ?? fileDepth;
            if (!string.Equals(depth, "Basic", StringComparison.Ordinal))
                findings.Add($"sprk_rulesimulation at depth '{depth ?? "(none stated)"}', not Basic");
        }

        return (mentions, findings);
    }

    private static IEnumerable<JsonObject> Objects(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject o:
                yield return o;
                foreach (var child in o.Select(p => p.Value).SelectMany(Objects))
                    yield return child;
                break;
            case JsonArray a:
                foreach (var child in a.SelectMany(Objects))
                    yield return child;
                break;
        }
    }

    /// <summary>A string value, or every string in an array (arrays inside arrays too); an object is its own entry, never this one's.</summary>
    private static IEnumerable<string> Strings(JsonNode? node) => node switch
    {
        JsonValue v when v.TryGetValue<string>(out var s) => [s],
        JsonArray a => a.SelectMany(Strings),
        _ => [],
    };

    private static string? Text(JsonObject o, string name) => o[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
}
