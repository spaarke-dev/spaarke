using System.Diagnostics;
using System.Text.RegularExpressions;
using Xunit;
using Yaml = Spaarke.ArchTests.WorkflowRunnerPolicyGuardTests.Yaml;

namespace Spaarke.ArchTests;

/// <summary>
/// The CI Standalone Checks jobs that run their tests on a pull request only when a file they depend on changed
/// (ci-self-hosting-r1). Their <c>changes</c> step holds the list of those files; this guard keeps the list from going
/// stale, because a stale list means tests that silently stop running on the pull request that breaks them.
/// </summary>
/// <remarks>
/// <para>(gate) exactly the jobs in <see cref="GatedJobs"/> have the step, its script is <see cref="GateScript"/> (run on
/// any event but a pull request, and whenever the diff cannot be worked out), and a step that reads it reads it as
/// <c>!= 'false'</c>.</para>
/// <para>(entries) every entry is a literal tracked file or directory, and the list holds the workflow and .gitattributes.</para>
/// <para>(checkout) every sparse-checkout directory of the job is in the list. A job cannot read what it does not check
/// out, so a new dependency has to be added there, and then has to be added here.</para>
/// <para>(names) every test file the job runs, and every repository path literal in those tests, in the scripts they name
/// and in what those dot-source, is in the list.</para>
/// <para><b>MAINTENANCE PROCEDURE</b>: add the new path to the <c>paths=(...)</c> list of the job, with its reason. Only a
/// path that is named but cannot change the job's result goes into <see cref="NamedNotRead"/>.</para>
/// <para><b>Known limits</b>: (names) sees quoted literals and adjacent quoted segments only, so not a path built from a
/// variable, an unquoted shell argument, a Python <c>import</c>, or a repository scan such as <c>git grep</c>; it does not
/// follow a script that a script runs without dot-sourcing it. The files a cone-mode checkout adds beside the listed
/// directories (the root, and each parent's direct files) are covered only when named. (checkout) is the backstop, and
/// every job still runs on each push to master.</para>
/// </remarks>
public class WorkflowPathGateGuardTests
{
    private const string WorkflowPath = ".github/workflows/ci-standalone-checks.yml";
    private const string GateId = "changes";
    private const string ReadsGate = "steps.changes.outputs.changed != 'false'";

    private static readonly string[] GatedJobs =
        ["accelerator-tests", "agent-guard-tests", "ontology-script-tests", "owner-teams-script-tests"];

    /// <summary>The gate step's script, without the entries of its <c>paths</c> array; lines are trimmed.</summary>
    private const string GateScript = """
        set -euo pipefail
        paths=(
        )
        changed=true
        if [ "$GITHUB_EVENT_NAME" = "pull_request" ]; then
        if git fetch -q --depth=2 origin "$GITHUB_SHA" \
        && git rev-parse -q --verify 'HEAD^2' > /dev/null \
        && git diff --quiet --no-renames 'HEAD^1' HEAD -- "${paths[@]}"; then
        changed=false
        echo "Tests not run: this pull request changes no file they read." >> "$GITHUB_STEP_SUMMARY"
        fi
        fi
        echo "changed=$changed" >> "$GITHUB_OUTPUT"
        """;

    /// <summary><c>job:sparse directory</c> that the list narrows to the files under it that the job runs or reads.</summary>
    private static readonly IReadOnlyDictionary<string, string> Narrowed = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["agent-guard-tests:tests/scripts"] = "The job runs named suites only, and most script changes add a suite here.",
        ["ontology-script-tests:tests/Spaarke.ArchTests"] = "One guard file is read, and most BFF changes touch this folder.",
    };

    private const string Temporary = "The suite creates it in a temporary folder of its own.";
    private const string RolesDefault = "The default of -RolesXmlDir; the suite passes a temporary folder.";

    /// <summary><c>job:path</c> that a test or script names but that cannot change the job's result.</summary>
    private static readonly IReadOnlyDictionary<string, string> NamedNotRead = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["ontology-script-tests:src/dataverse/solutions/SpaarkeMaster/Roles"] = RolesDefault,
        ["owner-teams-script-tests:.claude/archive/2026-10-07/modules/pcf.CLAUDE.md"] = "A line the publish-lint allow-list is compared with.",
        ["owner-teams-script-tests:src/server/api/Sprk.Bff.Api"] = "Deploy-BffApi.ps1 builds it; the suite always passes -SkipBuild and publishes files of its own.",
        ["owner-teams-script-tests:src/server/services/Sprk.Provisioning.ControlPlane.Api"] = Temporary,
        ["owner-teams-script-tests:src/server/services/Sprk.Provisioning.ControlPlane.Worker"] = Temporary,
        ["agent-guard-tests:.claude/agents"] = Temporary,
        ["agent-guard-tests:.claude/skills/_template/SKILL.md"] = Temporary,
        ["agent-guard-tests:.gitignore"] = Temporary,
        ["agent-guard-tests:README.md"] = Temporary,
        ["agent-guard-tests:projects/INDEX.md"] = Temporary,
        ["agent-guard-tests:projects/ebilling-r1/notes/evaluation-set/guidelines/reference-data/RS-01.json"] = Temporary,
        ["agent-guard-tests:projects/spaarke-ai-platform-consolidation-r1/coordination/tenant-inventory.md"] = Temporary,
        ["agent-guard-tests:scripts/demo-data/demo-records.json"] = Temporary,
        ["agent-guard-tests:src/solutions/CopilotPlugins/spaarke/appPackage/manifest.json"] = Temporary,
    };

    // ---- The repository's own files ------------------------------------------------------------------------------------

    [Fact(DisplayName = "Path gate: the jobs that run only on a relevant change list everything they depend on")]
    public void GatedJobs_ListWhatTheyDependOn()
    {
        var repo = LiveRepo();
        var problems = Problems(repo, repo.Read(WorkflowPath), GatedJobs, Narrowed, NamedNotRead);

        Assert.True(problems.Count == 0, $"{WorkflowPath}:{Environment.NewLine}{string.Join(Environment.NewLine, problems)}");
    }

    // ---- Controls ------------------------------------------------------------------------------------------------------

    [Fact(DisplayName = "Path gate: positive control — a complete list passes; comments and absent paths are not dependencies")]
    public void PositiveControl() => Assert.Empty(SampleProblems());

    [Theory(DisplayName = "Path gate: negative control — a stale or weakened gate is flagged")]
    // An entry that matches no file.
    [InlineData("workflow", "  config\n", "  config\n            src/gone\n", "'src/gone' matches no tracked file")]
    // A glob: git would expand it, the guard would not.
    [InlineData("workflow", "  config\n", "  config/*.json\n", "'config/*.json' matches no tracked file")]
    // The workflow itself left out.
    [InlineData("workflow", "  .github/workflows/ci-standalone-checks.yml\n", "", "does not list .github/workflows/ci-standalone-checks.yml")]
    // A test file the job runs that the list misses.
    [InlineData("workflow", "tests/a.Tests.ps1 -Output", "tests/a.Tests.ps1, other/b.Tests.ps1 -Output", "runs other/b.Tests.ps1")]
    // A sparse-checkout directory the list misses.
    [InlineData("workflow", "  tests\n          \n", "  tests\n            other\n          \n", "checks out other")]
    // A path named by a test file.
    [InlineData("tests/a.Tests.ps1", "'config' 'a.json'", "'other' 'data.json'", "tests/a.Tests.ps1 names other/data.json")]
    // A path named by a script a test loads.
    [InlineData("scripts/run.ps1", "'..\\config\\a.json'", "'..\\other\\data.json'", "scripts/run.ps1 names other/data.json")]
    // A path named by a script that one dot-sources.
    [InlineData("scripts/common/helper.ps1", "../../config/a.json", "../../other/data.json", "helper.ps1 names other/data.json")]
    // The gate turned off for pull requests only by accident, or no longer failing safe.
    [InlineData("workflow", "= \"pull_request\" ]", "!= \"push\" ]", "gate script differs")]
    [InlineData("workflow", "changed=true\n", "changed=false\n", "gate script differs")]
    // A step that runs only when the gate says yes, so it is skipped when the gate says nothing.
    [InlineData("workflow", "!= 'false'", "== 'true'", "must read the gate")]
    // The gate removed, or renamed, without telling the guard.
    [InlineData("workflow", "id: changes", "id: other", "expected a 'changes' step")]
    public void NegativeControl(string file, string find, string replace, string expected) =>
        Assert.Contains(SampleProblems(file, find, replace), problem => problem.Contains(expected, StringComparison.Ordinal));

    [Fact(DisplayName = "Path gate: an exception that is no longer needed is flagged")]
    public void StaleException_IsFlagged()
    {
        var repo = Sample(out var workflow);
        var exceptions = new Dictionary<string, string> { ["one:other/data.json"] = "why" };

        Assert.Contains(Problems(repo, workflow, ["one"], exceptions, exceptions), p => p.Contains("remove the exception", StringComparison.Ordinal));
    }

    private static List<string> SampleProblems(string? file = null, string find = "", string replace = "")
    {
        var repo = Sample(out var workflow, file, find, replace);
        return Problems(repo, workflow, ["one"], new Dictionary<string, string>(), new Dictionary<string, string>());
    }

    /// <summary>A small repository with one gated job; <paramref name="find"/> is replaced in one of its files.</summary>
    private static Repo Sample(out string workflow, string? file = null, string find = "", string replace = "")
    {
        var entries = string.Concat(new[] { WorkflowPath, ".gitattributes", "scripts", "config", "tests" }
            .Select(e => $"            {e}\n"));
        var script = string.Concat(GateScript.Replace("\r\n", "\n").Split('\n').Select(line => $"          {line}\n"))
            .Replace("paths=(\n", "paths=(\n" + entries);
        var files = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["workflow"] = "jobs:\n  one:\n    steps:\n      - uses: actions/checkout@v6\n        with:\n          sparse-checkout: |\n"
                + "            scripts\n            config\n            tests\n          \n"
                + "      - id: changes\n        run: |\n" + script
                + "      - if: steps.changes.outputs.changed != 'false'\n        run: Invoke-Pester -Path tests/a.Tests.ps1 -Output Detailed\n",
            [WorkflowPath] = "",
            [".gitattributes"] = "",
            ["config/a.json"] = "",
            ["other/data.json"] = "",
            ["other/b.Tests.ps1"] = "",
            ["tests/a.Tests.ps1"] = "# See 'other/data.json'.\n<# 'other/data.json' #>\n$a = Join-Path $root 'config' 'a.json'\n"
                + "$run = Join-Path $PSScriptRoot '..' 'scripts' 'run.ps1'\n$fake = 'projects/none/x.json'\n",
            ["scripts/run.ps1"] = ". (Join-Path $PSScriptRoot 'common/helper.ps1')\n$c = Join-Path $PSScriptRoot '..\\config\\a.json'\n",
            ["scripts/common/helper.ps1"] = "$c = \"$PSScriptRoot/../../config/a.json\"\n",
        };
        if (file is not null)
        {
            Assert.Contains(find, files[file], StringComparison.Ordinal);
            files[file] = files[file].Replace(find, replace, StringComparison.Ordinal);
        }

        workflow = files["workflow"];
        return new Repo(files.Keys.Where(k => k != "workflow"), path => files[path]);
    }

    // ---- Rules ---------------------------------------------------------------------------------------------------------

    private static List<string> Problems(Repo repo, string workflow, IReadOnlyCollection<string> gatedJobs,
        IReadOnlyDictionary<string, string> narrowed, IReadOnlyDictionary<string, string> namedNotRead)
    {
        var problems = new List<string>();
        var used = new HashSet<string>(StringComparer.Ordinal);
        var jobs = Yaml.Parse(workflow)["jobs"]!.Map;
        var found = jobs.Where(j => Steps(j.Value).Any(s => s["id"]?.Text == GateId)).Select(j => j.Key).ToList();

        foreach (var name in gatedJobs.Except(found))
            problems.Add($"job '{name}': expected a '{GateId}' step; if the job now always runs, remove it from GatedJobs");
        foreach (var name in found.Except(gatedJobs))
            problems.Add($"job '{name}': has a '{GateId}' step but is not in GatedJobs, so its list is not checked");

        foreach (var name in found)
        {
            var job = jobs[name];
            foreach (var step in Steps(job))
                if (step["if"]?.Text is { } condition && condition.Contains("steps." + GateId, StringComparison.Ordinal)
                    && condition.Trim() != ReadsGate)
                    problems.Add($"job '{name}': a step has if '{condition}'; a step must read the gate as \"{ReadsGate}\"");

            var lines = Lines(Steps(job).First(s => s["id"]?.Text == GateId)["run"]?.Text ?? "");
            var open = lines.IndexOf("paths=(");
            var close = open < 0 ? -1 : lines.IndexOf(")", open);
            if (close < 0)
            {
                problems.Add($"job '{name}': the gate script differs from GateScript (no paths=( ... ) array)");
                continue;
            }

            var paths = lines.Take(close).Skip(open + 1).Select(l => Regex.Replace(l, @"\s+#.*$", "")).ToList();
            var rest = lines.Take(open + 1).Concat(lines.Skip(close));
            if (!rest.SequenceEqual(Lines(GateScript)))
                problems.Add($"job '{name}': the gate script differs from GateScript; it must run the tests on every event but a "
                    + "pull request and whenever the diff cannot be worked out");

            bool Covered(string path) => paths.Any(p => Under(path, p));

            foreach (var path in paths.Where(p => !repo.Exists(p)))
                problems.Add($"job '{name}': entry '{path}' matches no tracked file or directory");
            foreach (var path in new[] { WorkflowPath, ".gitattributes" }.Where(p => !Covered(p)))
                problems.Add($"job '{name}': the list does not list {path}");

            var sparse = Steps(job).Where(s => s["uses"]?.Text?.StartsWith("actions/checkout@", StringComparison.Ordinal) == true)
                .SelectMany(s => Lines(s["with"]?["sparse-checkout"]?.Text ?? "")).ToList();
            if (sparse.Count == 0)
                problems.Add($"job '{name}': checks out the whole repository, so no list can be trusted to hold what it reads");
            foreach (var directory in sparse.Where(d => !Covered(d)))
            {
                if (narrowed.ContainsKey($"{name}:{directory}") && paths.Any(p => Under(p, directory)))
                    used.Add($"{name}:{directory}");
                else
                    problems.Add($"job '{name}': checks out {directory}, which the list does not cover");
            }

            var tests = TestFiles(repo, job).ToList();
            if (tests.Count == 0)
                problems.Add($"job '{name}': the guard finds no test file that it runs");
            foreach (var test in tests.Where(t => !repo.Exists(t) || !Covered(t)))
                problems.Add($"job '{name}': runs {test}, which the list does not cover");

            foreach (var (from, path) in NamedPaths(repo, tests.Where(repo.IsFile)).Where(n => !Covered(n.Path)))
            {
                if (namedNotRead.ContainsKey($"{name}:{path}"))
                    used.Add($"{name}:{path}");
                else
                    problems.Add($"job '{name}': {from} names {path}, which the list does not cover");
            }
        }

        problems.AddRange(narrowed.Keys.Concat(namedNotRead.Keys).Distinct().Where(key => !used.Contains(key))
            .Select(key => $"'{key}' is no longer needed: remove the exception"));
        return problems.Distinct().ToList();
    }

    /// <summary>The Pester files a job's steps name, and the Python files of each directory it runs unittest discovery in.</summary>
    private static IEnumerable<string> TestFiles(Repo repo, Yaml job)
    {
        // Not the gate step: its list names test files that the job may no longer run.
        foreach (var step in Steps(job).Where(s => s["id"]?.Text != GateId))
        {
            var run = step["run"]?.Text ?? "";
            foreach (Match match in Regex.Matches(run, @"[\w./-]+\.Tests\.ps1"))
                yield return match.Value;

            foreach (Match match in Regex.Matches(run, @"unittest\s+discover\s+(?:-\w\s+)*?-s\s+(\S+)"))
            {
                var directory = Normalize($"{step["working-directory"]?.Text ?? "."}/{match.Groups[1].Value}");
                var files = repo.Files.Where(f => Under(f, directory) && f.EndsWith(".py", StringComparison.Ordinal)).ToList();
                foreach (var file in files.Count > 0 ? files : [directory])
                    yield return file;
            }
        }
    }

    /// <summary>
    /// The paths that the tests name, those the scripts they name name, and those of what such a script dot-sources.
    /// </summary>
    private static IEnumerable<(string From, string Path)> NamedPaths(Repo repo, IEnumerable<string> tests)
    {
        var queue = new Queue<(string File, bool Test)>(tests.Select(t => (t, true)));
        var seen = queue.Select(q => q.File).ToHashSet(StringComparer.Ordinal);
        while (queue.TryDequeue(out var next))
        {
            foreach (var (path, loaded) in Literals(repo, next.File))
            {
                yield return (next.File, path);
                if ((next.Test || loaded) && repo.IsFile(path) && Regex.IsMatch(path, @"\.(ps1|psm1|psd1|py|sh)$") && seen.Add(path))
                    queue.Enqueue((path, false));
            }
        }
    }

    /// <summary>The tracked paths that a file's quoted literals name; <c>Loaded</c> when the line dot-sources or imports.</summary>
    private static IEnumerable<(string Path, bool Loaded)> Literals(Repo repo, string file)
    {
        var text = repo.Read(file).Replace("\r\n", "\n");
        text = Regex.Replace(text, file.EndsWith(".py", StringComparison.Ordinal) ? "\"\"\"[\\s\\S]*?\"\"\"" : @"<#[\s\S]*?#>", "");
        var directory = file.Contains('/') ? file[..file.LastIndexOf('/')] : ".";

        foreach (var line in text.Split('\n').Where(l => !l.TrimStart().StartsWith('#')))
        {
            var loaded = Regex.IsMatch(line, @"^\s*\.\s|\bImport-Module\b");
            // Adjacent literals are one path: Join-Path $root 'config' 'a.json', os.path.join(ROOT, "config", "a.json").
            foreach (Match chain in Regex.Matches(line, """(?:'[^']*'|"[^"]*")(?:(?:\s*,\s*|\s+)(?:'[^']*'|"[^"]*"))*"""))
            {
                var parts = Regex.Matches(chain.Value, @"'([^']*)'|""([^""]*)""")
                    .Select(m => Regex.Replace((m.Groups[1].Value + m.Groups[2].Value).Replace('\\', '/'), @"^\$[\w:]+/", ""))
                    .ToList();
                // Each literal alone too: a list of paths is not one path.
                foreach (var candidate in parts.Append(string.Join('/', parts)).Distinct())
                {
                    if (Resolve(repo, directory, candidate) is { } path)
                        yield return (path, loaded);
                }
            }
        }
    }

    /// <summary>
    /// The tracked file or directory a literal means, from the root or from the file's folder. A lone word that is a
    /// top-level folder (<c>'config'</c>, <c>'src'</c>) is too broad to be a dependency and is not one.
    /// </summary>
    private static string? Resolve(Repo repo, string directory, string literal)
    {
        if (literal.Length == 0 || literal.IndexOfAny([' ', '*', '?', '$', ':', '(', '{', '<', '|']) >= 0 || literal.Trim('.', '/').Length == 0)
            return null;

        var relative = literal.StartsWith("./", StringComparison.Ordinal) || literal.StartsWith("../", StringComparison.Ordinal);
        var candidates = relative ? [$"{directory}/{literal}"] : new[] { literal, $"{directory}/{literal}" };
        return candidates.Select(Normalize).FirstOrDefault(path => repo.Exists(path) && (path.Contains('/') || repo.IsFile(path)));
    }

    /// <summary>Forward slashes, no <c>.</c> or <c>..</c> segment; empty when it climbs out of the repository.</summary>
    private static string Normalize(string path)
    {
        var parts = new List<string>();
        foreach (var part in path.Split('/', StringSplitOptions.RemoveEmptyEntries).Where(p => p != "."))
        {
            if (part != "..")
                parts.Add(part);
            else if (parts.Count > 0)
                parts.RemoveAt(parts.Count - 1);
            else
                return "";
        }

        return string.Join('/', parts);
    }

    private static bool Under(string path, string entry) =>
        path == entry || path.StartsWith(entry + "/", StringComparison.Ordinal);

    private static List<string> Lines(string text) =>
        text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();

    private static IReadOnlyList<Yaml> Steps(Yaml job) => job["steps"]?.Items ?? [];

    // ---- The repository -------------------------------------------------------------------------------------------------

    /// <summary>Tracked files only, so a build output on a developer's machine does not change the result.</summary>
    private static Repo LiveRepo()
    {
        using var git = Process.Start(new ProcessStartInfo("git", ["ls-files", "-z"])
        {
            WorkingDirectory = SourceScan.RepoRoot,
            RedirectStandardOutput = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            UseShellExecute = false,
        })!;
        var output = git.StandardOutput.ReadToEnd();
        git.WaitForExit();
        Assert.Equal(0, git.ExitCode);

        return new Repo(output.Split('\0', StringSplitOptions.RemoveEmptyEntries),
            path => File.ReadAllText(Path.Combine(SourceScan.RepoRoot, path)));
    }

    private sealed class Repo(IEnumerable<string> files, Func<string, string> read)
    {
        private readonly HashSet<string> _files = files.ToHashSet(StringComparer.Ordinal);

        private HashSet<string>? _directories;

        public IEnumerable<string> Files => _files;

        public bool IsFile(string path) => _files.Contains(path);

        public bool Exists(string path) => IsFile(path) || (_directories ??= Directories()).Contains(path);

        public string Read(string path) => read(path);

        private HashSet<string> Directories()
        {
            var directories = new HashSet<string>(StringComparer.Ordinal);
            foreach (var file in _files)
                for (var at = file.LastIndexOf('/'); at > 0 && directories.Add(file[..at]); at = file.LastIndexOf('/', at - 1))
                {
                }

            return directories;
        }
    }
}
