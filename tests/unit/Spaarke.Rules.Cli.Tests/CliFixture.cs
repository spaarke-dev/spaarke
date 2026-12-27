using System.Text.Json.Nodes;

namespace Spaarke.Rules.Cli.Tests;

/// <summary>The result of one CLI run: the exit code and what went to each stream.</summary>
internal sealed record CliRun(int Exit, string Out, string Err)
{
    /// <summary>The lines written to stdout.</summary>
    public IReadOnlyList<string> Lines => Out.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}

/// <summary>Runs the CLI in process, the way <c>dotnet run</c> would, with both streams captured.</summary>
internal static class Cli
{
    internal static CliRun Run(params string[] args)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exit = Program.Run(args, stdout, stderr);
        return new CliRun(exit, stdout.ToString(), stderr.ToString());
    }
}

/// <summary>The repository's own content folder, found above the test output folder.</summary>
internal static class RepoContent
{
    private static readonly Lazy<string> Found = new(FindRoot);

    /// <summary><c>content/docketing</c> of this repository.</summary>
    internal static string Root => Found.Value;

    /// <summary>A task 001 schema example (<c>schema/examples/</c>).</summary>
    internal static string Example(string name) => Path.Combine(Root, "schema", "examples", name);

    private static string FindRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "content", "docketing");
            if (File.Exists(Path.Combine(directory.FullName, "Spaarke.sln")) && Directory.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new InvalidOperationException("content/docketing was not found above " + AppContext.BaseDirectory);
    }
}

/// <summary>
/// A throw-away copy of the parts of the content folder the CLI reads (catalog, calendars and golden), so a test can add or break a
/// file without touching the repository. Deleted on dispose.
/// </summary>
internal sealed class TempContent : IDisposable
{
    private TempContent(string root)
    {
        Root = root;
    }

    /// <summary>The root of the copy.</summary>
    internal string Root { get; }

    /// <summary>
    /// Copies the seed to a new temp folder: the shared catalog (<c>catalog/GENERIC.json</c>), the calendars and the date and fact
    /// golden suites. The area content (area catalogs, rules and their per-rule golden cases) is left out, so the area folders are
    /// empty whatever the content tasks have committed.
    /// </summary>
    internal static TempContent Seed()
    {
        var content = Empty();
        var root = content.Root;
        Directory.CreateDirectory(Path.Combine(root, "catalog"));
        File.Copy(Path.Combine(RepoContent.Root, "catalog", "GENERIC.json"), Path.Combine(root, "catalog", "GENERIC.json"));
        foreach (var folder in new[] { "calendars", Path.Combine("golden", "date-edge-cases"), Path.Combine("golden", "facts") })
        {
            CopyFolder(Path.Combine(RepoContent.Root, folder), Path.Combine(root, folder));
        }

        return content;
    }

    /// <summary>A new, empty temp folder (task 213 uses it as a drafts folder).</summary>
    internal static TempContent Empty()
    {
        var root = Path.Combine(Path.GetTempPath(), "rules-cli-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return new TempContent(root);
    }

    /// <summary>
    /// A seed plus one valid release: the example US-PAT catalog (without the system Action the shared GENERIC catalog owns, and
    /// with the three codes the example rule uses that the example catalog does not define), the example treaty parameters and the
    /// example DeadlineFamily rule as <c>rules/US/PAT/US-PAT-OA-NONFINAL.json</c>. The validator and the analysis give no error on it.
    /// </summary>
    internal static TempContent WithValidRule()
    {
        var content = Seed();
        var catalog = JsonNode.Parse(File.ReadAllText(RepoContent.Example("catalog.valid.us-pat.json")))!.AsObject();
        var actions = catalog["actionTypes"]!.AsArray();
        var system = actions.Single(a => a!["code"]!.GetValue<string>() == "SYS.TASK.MISSED");
        actions.Remove(system);
        actions.Add(JsonNode.Parse("""{ "code": "US.PAT.ABANDONMENT.MAILED", "label": "Notice of abandonment mailed", "kind": "office", "scope": { "offices": ["US"], "ipTypes": ["PATENT"] } }"""));
        var tasks = catalog["taskTypes"]!.AsArray();
        foreach (var code in new[] { "PAT.RESP.OA.INTERNAL", "PAT.IDS.CONSIDER" })
        {
            tasks.Add(JsonNode.Parse($$"""{ "code": "{{code}}", "label": "Internal review", "category": "review", "completionOutcomes": [{ "outcome": "Completed" }] }"""));
        }

        content.Write("catalog/US-PAT.json", catalog.ToJsonString());
        content.Copy(RepoContent.Example("parameters.valid.treaty-periods.json"), "parameters/treaty-periods.json");
        content.Copy(RepoContent.Example("rule.valid.deadline-family.json"), "rules/US/PAT/US-PAT-OA-NONFINAL.json");

        // The example rule is a migrated draft, and a release with those needs the list of open questions (task 203b); it has none here.
        content.Write("migration/phase-date-classes.json", """{ "rules": [] }""");

        // Every rule of a release needs a per-rule golden case (task 205): the example rule's, so golden passes on this tree.
        content.Write("golden/US/PAT/US-PAT-OA-NONFINAL.json", RuleGoldenCases.ExampleRuleCases);
        return content;
    }

    /// <summary>
    /// Adds the example CycleSchedule rule to a <see cref="WithValidRule"/> tree as <c>rules/US/PAT/US-PAT-MAINTENANCE.json</c>, with the
    /// service-start flag when <paramref name="serviceStartFlag"/> is true (task 405i). Without it the tree stays valid.
    /// </summary>
    internal void AddCycleRule(bool serviceStartFlag)
    {
        const string Path = "rules/US/PAT/US-PAT-MAINTENANCE.json";
        Copy(RepoContent.Example("rule.valid.cycle-schedule.json"), Path);
        Edit(Path, rule =>
        {
            rule["ruleKey"] = "US-PAT-MAINTENANCE";
            if (serviceStartFlag)
            {
                rule["cycle"]!["paidOtherChannelBeforeServiceStart"] = true;
            }
        });
    }

    /// <summary>Adds an Action type (office kind, US patent scope, a <c>mailDate</c> fact) to <c>catalog/US-PAT.json</c> of a <see cref="WithValidRule"/> tree.</summary>
    internal void AddActionType(string code) => Edit(
        "catalog/US-PAT.json",
        catalog => catalog["actionTypes"]!.AsArray().Add(JsonNode.Parse($$"""{ "code": "{{code}}", "label": "Added for a test", "kind": "office", "scope": { "offices": ["US"], "ipTypes": ["PATENT"] }, "facts": [{ "name": "mailDate", "type": "date", "required": true }] }""")));

    /// <summary>Writes <paramref name="text"/> to <paramref name="relative"/> (with <c>/</c> separators), creating its folders.</summary>
    internal void Write(string relative, string text)
    {
        var path = Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    /// <summary>Copies the file <paramref name="from"/> to <paramref name="relative"/>.</summary>
    internal void Copy(string from, string relative) => Write(relative, File.ReadAllText(from));

    /// <summary>The text of <paramref name="relative"/>.</summary>
    internal string Read(string relative) => File.ReadAllText(Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar)));

    /// <summary>Reads a JSON file, lets <paramref name="edit"/> change it, and writes it back.</summary>
    internal void Edit(string relative, Action<JsonObject> edit)
    {
        var json = JsonNode.Parse(Read(relative))!.AsObject();
        edit(json);
        Write(relative, json.ToJsonString());
    }

    /// <summary>Deletes the copy.</summary>
    public void Dispose()
    {
        if (Directory.Exists(Root))
        {
            Directory.Delete(Root, recursive: true);
        }
    }

    /// <summary>Copies a folder and everything in it; files that are already there are not overwritten but refused.</summary>
    internal static void CopyFolder(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.EnumerateFiles(from))
        {
            File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
        }

        foreach (var directory in Directory.EnumerateDirectories(from))
        {
            CopyFolder(directory, Path.Combine(to, Path.GetFileName(directory)));
        }
    }
}
