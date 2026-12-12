using System.Diagnostics;
using System.Text.Json;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// Census of every git-tracked <c>tsconfig*.json</c> under <c>src/</c> whose effective <c>compilerOptions.strict</c>
/// is not <c>true</c>, held to a ratchet baseline so the list can only shrink.
/// </summary>
/// <remarks>
/// <para><b>Why a fitness function.</b> A config without <c>strict</c> silently allows implicit <c>any</c> and
/// unchecked <c>null</c>. The shared packages under <c>src/client/shared/**</c> are imported by every surface, so
/// their loose types reach the most code. Before this census nobody could say how many configs were non-strict,
/// or notice a new one (the 2026-11-10 hand counts of 76 and 118 configs disagreed). Design:
/// <c>projects/reuse-governance-tightening-r1/design.md</c> §7.2 (issue #3807).</para>
///
/// <para><b>What counts.</b> The effective <c>strict</c> is the nearest definition in the <c>extends</c> chain
/// (the config itself, then its <c>extends</c> targets, later array entries winning over earlier ones). A config is
/// <i>non-strict</i> unless that value is <c>true</c>. A config whose chain reaches an <c>extends</c> target that
/// cannot be resolved inside the repository (a package name such as <c>pcf-scripts/tsconfig_base.json</c>, or a
/// path into the untracked <c>node_modules</c>) is <i>strict unknown</i>: the census does not guess, so it is
/// listed in the baseline with that reason like any other non-strict config. That is why every PCF <c>tsconfig.json</c>
/// that extends <c>pcf-scripts/tsconfig_base.json</c> (which sets <c>strict: true</c> in pcf-scripts 1.51.1) also sets
/// <c>"strict": true</c> itself: the census cannot read the untracked <c>node_modules</c>.</para>
///
/// <para><b>Ratchet.</b> <c>TsconfigStrictness.baseline.txt</c> lists each known non-strict config as
/// <c>repo-relative-path | one-line reason</c>. The guard fails on (a) a non-strict config that is not listed, and
/// (b) a listed config that is now strict or no longer exists. Both messages say what to do.</para>
///
/// <para><b>Maintenance procedure.</b> Making a config strict: set <c>"strict": true</c> (or extend a base that
/// does), delete its baseline line in the same PR. Adding a config that must stay non-strict: add its line with a
/// reason in the same PR. Do not add a line to silence the guard without a reason a reviewer would accept.</para>
///
/// <para><b>Enforced by:</b> this class. MAINTAIN-class structural fitness function (<c>tests/CLAUDE.md</c>).</para>
/// </remarks>
public sealed class TsconfigStrictnessCensusTests
{
    private const string BaselineFile = "tests/Spaarke.ArchTests/TsconfigStrictness.baseline.txt";
    private const string ReasonSeparator = " | ";

    // ── Model ─────────────────────────────────────────────────────────────────────────────────

    internal enum StrictState
    {
        /// <summary>Effective <c>strict</c> is <c>true</c>.</summary>
        Strict,

        /// <summary>Effective <c>strict</c> is <c>false</c>, a non-boolean, or never set anywhere in the chain.</summary>
        NonStrict,

        /// <summary>The chain reaches something the census cannot read; it will not guess.</summary>
        Unknown,
    }

    internal sealed record ConfigResult(string Path, StrictState State, string Detail)
    {
        internal bool NeedsBaseline => State != StrictState.Strict;
    }

    /// <summary>Result of walking one config: a definition, "not set here or above", or "cannot tell".</summary>
    private readonly record struct Walk(bool Defined, bool Value, string? UnknownReason, string Source)
    {
        internal static Walk Undefined => new(false, false, null, string.Empty);
        internal static Walk Set(bool value, string source) => new(true, value, null, source);
        internal static Walk Unknown(string reason) => new(false, false, reason, string.Empty);
    }

    // ── Pure logic ────────────────────────────────────────────────────────────────────────────

    private static readonly JsonDocumentOptions JsoncOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    /// <summary>
    /// Classifies every config in <paramref name="configPaths"/>. <paramref name="read"/> returns the text of a
    /// repo-relative, forward-slash path, or <c>null</c> when the file does not exist.
    /// </summary>
    internal static IReadOnlyList<ConfigResult> Classify(IEnumerable<string> configPaths, Func<string, string?> read) =>
        configPaths
            .OrderBy(p => p, StringComparer.Ordinal)
            .Select(p => Resolve(p, read))
            .ToList();

    private static ConfigResult Resolve(string path, Func<string, string?> read)
    {
        var walk = WalkConfig(path, read, new HashSet<string>(StringComparer.Ordinal));
        if (walk.UnknownReason is not null)
        {
            return new ConfigResult(path, StrictState.Unknown, walk.UnknownReason);
        }

        if (walk is { Defined: true, Value: true })
        {
            return new ConfigResult(path, StrictState.Strict,
                walk.Source == path ? "strict: true" : $"strict: true via {walk.Source}");
        }

        return new ConfigResult(path, StrictState.NonStrict,
            walk.Defined
                ? (walk.Source == path ? "strict is not true" : $"strict is not true via {walk.Source}")
                : "strict is never set in the extends chain");
    }

    private static Walk WalkConfig(string path, Func<string, string?> read, HashSet<string> visiting)
    {
        if (!visiting.Add(path))
        {
            return Walk.Unknown($"extends cycle through {path}");
        }

        try
        {
            var text = read(path);
            if (text is null)
            {
                return Walk.Unknown($"extends target not found in the repo: {path}");
            }

            JsonDocument doc;
            try
            {
                doc = JsonDocument.Parse(text, JsoncOptions);
            }
            catch (JsonException e)
            {
                return Walk.Unknown($"{path} is not parseable as JSONC: {e.Message}");
            }

            using (doc)
            {
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                {
                    return Walk.Unknown($"{path} is not a JSON object");
                }

                if (root.TryGetProperty("compilerOptions", out var options)
                    && options.ValueKind == JsonValueKind.Object
                    && options.TryGetProperty("strict", out var strict))
                {
                    return Walk.Set(strict.ValueKind == JsonValueKind.True, path);
                }

                if (!root.TryGetProperty("extends", out var extends))
                {
                    return Walk.Undefined;
                }

                var targets = extends.ValueKind switch
                {
                    JsonValueKind.String => [extends.GetString()!],
                    JsonValueKind.Array => extends.EnumerateArray()
                        .Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!).ToList(),
                    _ => new List<string>(),
                };

                // Later array entries override earlier ones, so the last definition wins.
                for (var i = targets.Count - 1; i >= 0; i--)
                {
                    var target = targets[i];
                    if (!IsRelative(target))
                    {
                        return Walk.Unknown($"extends package '{target}' (resolved through node_modules, not tracked)");
                    }

                    var resolved = ResolveRelative(path, target, read);
                    var inner = WalkConfig(resolved, read, visiting);
                    if (inner.Defined || inner.UnknownReason is not null)
                    {
                        return inner;
                    }
                }

                return Walk.Undefined;
            }
        }
        finally
        {
            visiting.Remove(path);
        }
    }

    private static bool IsRelative(string target) =>
        target.StartsWith("./", StringComparison.Ordinal) || target.StartsWith("../", StringComparison.Ordinal);

    /// <summary>Joins <paramref name="target"/> onto the directory of <paramref name="fromPath"/>, as tsc does.</summary>
    internal static string ResolveRelative(string fromPath, string target, Func<string, string?> read)
    {
        var segments = new List<string>(fromPath.Split('/')[..^1]);
        foreach (var part in target.Split('/'))
        {
            if (part is "" or ".")
            {
                continue;
            }

            if (part == ".." && segments.Count > 0)
            {
                segments.RemoveAt(segments.Count - 1);
            }
            else
            {
                segments.Add(part);
            }
        }

        var joined = string.Join('/', segments);
        // tsc appends ".json" when the extends path has no such extension.
        return !joined.EndsWith(".json", StringComparison.OrdinalIgnoreCase) && read(joined + ".json") is not null
            ? joined + ".json"
            : joined;
    }

    internal static IReadOnlyDictionary<string, string> ParseBaseline(IEnumerable<string> lines, out IReadOnlyList<string> malformed)
    {
        var entries = new Dictionary<string, string>(StringComparer.Ordinal);
        var bad = new List<string>();
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            var at = line.IndexOf(ReasonSeparator, StringComparison.Ordinal);
            var path = at < 0 ? string.Empty : line[..at].Trim();
            var reason = at < 0 ? string.Empty : line[(at + ReasonSeparator.Length)..].Trim();
            if (path.Length == 0 || reason.Length == 0 || !entries.TryAdd(path, reason))
            {
                bad.Add(line);
            }
        }

        malformed = bad;
        return entries;
    }

    internal sealed record Verdict(
        IReadOnlyList<ConfigResult> NewlyNonStrict,
        IReadOnlyList<string> NowStrict,
        IReadOnlyList<string> Missing);

    internal static Verdict Evaluate(IReadOnlyList<ConfigResult> results, IReadOnlyDictionary<string, string> baseline)
    {
        var byPath = results.ToDictionary(r => r.Path, StringComparer.Ordinal);
        var newly = results.Where(r => r.NeedsBaseline && !baseline.ContainsKey(r.Path)).ToList();
        var nowStrict = baseline.Keys
            .Where(b => byPath.TryGetValue(b, out var r) && !r.NeedsBaseline)
            .OrderBy(b => b, StringComparer.Ordinal).ToList();
        var missing = baseline.Keys
            .Where(b => !byPath.ContainsKey(b))
            .OrderBy(b => b, StringComparer.Ordinal).ToList();
        return new Verdict(newly, nowStrict, missing);
    }

    /// <summary>True for a tsconfig the census covers: <c>src/**/tsconfig*.json</c>, not in build output or a worktree copy.</summary>
    internal static bool IsCensusPath(string repoRelativePath)
    {
        var parts = repoRelativePath.Split('/');
        var name = parts[^1];
        if (parts[0] != "src"
            || !name.StartsWith("tsconfig", StringComparison.OrdinalIgnoreCase)
            || !name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string[] excluded = ["node_modules", "bin", "obj", "dist", "out", "build"];
        if (parts[..^1].Any(p => excluded.Contains(p, StringComparer.OrdinalIgnoreCase)))
        {
            return false;
        }

        return !repoRelativePath.Contains(".claude/worktrees/", StringComparison.Ordinal);
    }

    // ── Real tree ─────────────────────────────────────────────────────────────────────────────

    /// <summary>Git-tracked tsconfigs (so untracked local build output never counts); falls back to a directory walk without git.</summary>
    private static IReadOnlyList<string> EnumerateRealConfigs()
    {
        var tracked = TryGitLsFiles();
        if (tracked is not null)
        {
            // Distinct: during a merge conflict `git ls-files` lists a conflicted path once per stage.
            return tracked.Where(IsCensusPath).Distinct(StringComparer.Ordinal).ToList();
        }

        var src = Path.Combine(SourceScan.RepoRoot, "src");
        return Directory.EnumerateFiles(src, "tsconfig*.json", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(SourceScan.RepoRoot, f).Replace('\\', '/'))
            .Where(IsCensusPath)
            .ToList();
    }

    private static List<string>? TryGitLsFiles()
    {
        try
        {
            using var git = Process.Start(new ProcessStartInfo("git", ["ls-files", "--", "src"])
            {
                WorkingDirectory = SourceScan.RepoRoot,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            });
            if (git is null)
            {
                return null;
            }

            var output = git.StandardOutput.ReadToEnd();
            git.StandardError.ReadToEnd();
            git.WaitForExit();
            return git.ExitCode == 0
                ? output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()).ToList()
                : null;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return null;
        }
    }

    private static string? ReadRepoFile(string repoRelativePath)
    {
        var full = Path.Combine(SourceScan.RepoRoot, repoRelativePath.Replace('/', Path.DirectorySeparatorChar));
        return File.Exists(full) ? File.ReadAllText(full) : null;
    }

    private static IReadOnlyList<ConfigResult> RealResults() => Classify(EnumerateRealConfigs(), ReadRepoFile);

    private static IReadOnlyDictionary<string, string> RealBaseline(out IReadOnlyList<string> malformed)
    {
        var path = Path.Combine(SourceScan.RepoRoot, BaselineFile.Replace('/', Path.DirectorySeparatorChar));
        Assert.True(File.Exists(path), $"{BaselineFile} is missing");
        return ParseBaseline(File.ReadAllLines(path), out malformed);
    }

    [Fact(DisplayName = "Every tracked tsconfig under src/ is strict or listed in the baseline with a reason; no baseline entry is stale")]
    public void RealTree_NoNewNonStrictConfig()
    {
        var results = RealResults();
        var baseline = RealBaseline(out var malformed);
        var verdict = Evaluate(results, baseline);

        Assert.True(malformed.Count == 0,
            $"Baseline lines must be 'path{ReasonSeparator}reason' with a unique path and a non-empty reason: " + string.Join("; ", malformed));
        Assert.True(verdict.NewlyNonStrict.Count == 0,
            "These tsconfigs are not strict. Make each strict (compilerOptions.strict: true, directly or through extends), "
            + $"or add it to {BaselineFile} with a one-line reason in the same PR: "
            + string.Join("; ", verdict.NewlyNonStrict.Select(r => $"{r.Path} ({r.Detail})")));
        Assert.True(verdict.NowStrict.Count == 0,
            $"These configs are now strict; remove their lines from {BaselineFile}: " + string.Join(", ", verdict.NowStrict));
        Assert.True(verdict.Missing.Count == 0,
            $"These baselined configs no longer exist; remove their lines from {BaselineFile}: " + string.Join(", ", verdict.Missing));
    }

    [Fact(DisplayName = "The real scan is not empty: it sees shared-package, PCF, code-page and Vite node configs, all strict")]
    public void RealTree_ScanSeesEverySurface()
    {
        // The baseline is empty today, so this is what stops a broken enumerator (zero configs found) from passing the ratchet.
        var results = RealResults();
        Assert.True(results.Count > 100, $"expected well over 100 tracked tsconfigs under src/, found {results.Count}");
        Assert.Contains(results, r => r.Path.StartsWith("src/client/shared/", StringComparison.Ordinal));
        Assert.Contains(results, r => r.Path.StartsWith("src/client/pcf/", StringComparison.Ordinal));
        Assert.Contains(results, r => r.Path.StartsWith("src/solutions/", StringComparison.Ordinal));
        Assert.Contains(results, r => r.Path.EndsWith("/tsconfig.node.json", StringComparison.Ordinal));
        Assert.Contains(results, r => r.State == StrictState.Strict);

        // Visible with: dotnet test --logger "console;verbosity=detailed".
        Console.WriteLine(
            $"tsconfig census: total={results.Count} strict={results.Count(r => r.State == StrictState.Strict)} "
            + $"non-strict={results.Count(r => r.State == StrictState.NonStrict)} unknown={results.Count(r => r.State == StrictState.Unknown)}");
    }

    // ── Controls (in-memory fixtures; never real repo files) ──────────────────────────────────

    private static Func<string, string?> Files(params (string Path, string Content)[] files)
    {
        var map = files.ToDictionary(f => f.Path, f => f.Content, StringComparer.Ordinal);
        return p => map.TryGetValue(p, out var c) ? c : null;
    }

    private static Dictionary<string, string> Baseline(params string[] lines) =>
        new(ParseBaseline(lines, out _), StringComparer.Ordinal);

    [Fact(DisplayName = "Control (must fire): a seeded non-strict tsconfig that is not in the baseline")]
    public void Control_NonStrictNotBaselined_Fires()
    {
        var read = Files(("src/app/tsconfig.json", """{ "compilerOptions": { "target": "ES2020" } }"""));
        var results = Classify(["src/app/tsconfig.json"], read);

        var verdict = Evaluate(results, Baseline());

        Assert.Equal(["src/app/tsconfig.json"], verdict.NewlyNonStrict.Select(r => r.Path));
        Assert.Equal(StrictState.NonStrict, results[0].State);
    }

    [Fact(DisplayName = "Control (must fire): an explicit strict:false that is not in the baseline")]
    public void Control_ExplicitStrictFalse_Fires()
    {
        var read = Files(
            ("src/base/tsconfig.base.json", """{ "compilerOptions": { "strict": true } }"""),
            ("src/app/tsconfig.json", """{ "extends": "../base/tsconfig.base.json", "compilerOptions": { "strict": false } }"""));

        var verdict = Evaluate(Classify(["src/app/tsconfig.json"], read), Baseline());

        Assert.Equal(["src/app/tsconfig.json"], verdict.NewlyNonStrict.Select(r => r.Path));
    }

    [Fact(DisplayName = "Control (must fire): a baseline entry for a config that is now strict")]
    public void Control_BaselinedButStrict_Fires()
    {
        var read = Files(("src/app/tsconfig.json", """{ "compilerOptions": { "strict": true } }"""));

        var verdict = Evaluate(Classify(["src/app/tsconfig.json"], read), Baseline("src/app/tsconfig.json | was loose"));

        Assert.Equal(["src/app/tsconfig.json"], verdict.NowStrict);
        Assert.Empty(verdict.NewlyNonStrict);
    }

    [Fact(DisplayName = "Control (must fire): a baseline entry for a config that no longer exists")]
    public void Control_BaselinedButGone_Fires()
    {
        var verdict = Evaluate(Classify([], Files()), Baseline("src/gone/tsconfig.json | removed"));

        Assert.Equal(["src/gone/tsconfig.json"], verdict.Missing);
    }

    [Fact(DisplayName = "Control (must fire): an unresolvable package extends is strict-unknown and needs a baseline line")]
    public void Control_PackageExtends_IsUnknownAndNeedsBaseline()
    {
        var read = Files(("src/pcf/tsconfig.json", """{ "extends": "pcf-scripts/tsconfig_base.json" }"""));
        var results = Classify(["src/pcf/tsconfig.json"], read);

        Assert.Equal(StrictState.Unknown, results[0].State);
        Assert.Contains("pcf-scripts", results[0].Detail, StringComparison.Ordinal);
        Assert.Single(Evaluate(results, Baseline()).NewlyNonStrict);
        Assert.Empty(Evaluate(results, Baseline("src/pcf/tsconfig.json | extends pcf-scripts base")).NewlyNonStrict);
    }

    [Fact(DisplayName = "Control (must fire): a relative extends whose target is not in the repo is strict-unknown")]
    public void Control_MissingRelativeExtends_IsUnknown()
    {
        var read = Files(("src/pcf/tsconfig.json", """{ "extends": "./node_modules/pcf-scripts/tsconfig_base.json" }"""));

        Assert.Equal(StrictState.Unknown, Classify(["src/pcf/tsconfig.json"], read)[0].State);
    }

    [Fact(DisplayName = "Control (must fire): an extends cycle is unknown rather than a hang or a guess")]
    public void Control_ExtendsCycle_IsUnknown()
    {
        var read = Files(
            ("src/a/tsconfig.json", """{ "extends": "./tsconfig.b.json" }"""),
            ("src/a/tsconfig.b.json", """{ "extends": "./tsconfig.json" }"""));

        Assert.Equal(StrictState.Unknown, Classify(["src/a/tsconfig.json"], read)[0].State);
    }

    [Fact(DisplayName = "Control (must fire): a baseline line with no reason, or a duplicate path, is malformed")]
    public void Control_MalformedBaselineLines_AreReported()
    {
        ParseBaseline(["src/a/tsconfig.json", "src/b/tsconfig.json | ", "src/c/tsconfig.json | ok", "src/c/tsconfig.json | dup"], out var malformed);

        Assert.Equal(["src/a/tsconfig.json", "src/b/tsconfig.json |", "src/c/tsconfig.json | dup"], malformed);
    }

    [Fact(DisplayName = "Control (must not fire): strict inherited through two levels of extends")]
    public void Control_StrictInheritedTwoLevelsDeep_DoesNotFire()
    {
        var read = Files(
            ("tsconfig.base.json", """{ "compilerOptions": { "strict": true } }"""),
            ("src/lib/tsconfig.json", """{ "extends": "../../tsconfig.base.json", "compilerOptions": { "jsx": "react-jsx" } }"""),
            ("src/lib/tsconfig.test.json", """{ "extends": "./tsconfig.json", "compilerOptions": { "types": ["jest"] } }"""));

        var results = Classify(["src/lib/tsconfig.test.json", "src/lib/tsconfig.json"], read);

        Assert.All(results, r => Assert.Equal(StrictState.Strict, r.State));
        var verdict = Evaluate(results, Baseline());
        Assert.Empty(verdict.NewlyNonStrict);
        Assert.Contains("tsconfig.base.json", results.Single(r => r.Path == "src/lib/tsconfig.test.json").Detail, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "Control (must not fire): comments and trailing commas with strict true, and an extensionless extends")]
    public void Control_JsoncWithStrictTrue_DoesNotFire()
    {
        var read = Files(
            ("src/base/tsconfig.base.json", "{\n  // base\n  \"compilerOptions\": { /* strict */ \"strict\": true, },\n}\n"),
            ("src/app/tsconfig.json", "{\n  /* header */\n  \"extends\": \"../base/tsconfig.base\", // no .json\n  \"include\": [\"src\",],\n}\n"),
            ("src/app/tsconfig.node.json", "{\n  // own\n  \"compilerOptions\": {\n    \"strict\": true, // yes\n    \"jsx\": \"react\",\n  },\n}\n"));

        var results = Classify(["src/app/tsconfig.json", "src/app/tsconfig.node.json"], read);

        Assert.All(results, r => Assert.Equal(StrictState.Strict, r.State));
        Assert.Empty(Evaluate(results, Baseline()).NewlyNonStrict);
    }

    [Fact(DisplayName = "Control (must not fire): an extends array where the last entry sets strict true; a child strict:true beats a loose base")]
    public void Control_ExtendsArrayAndOverride_DoNotFire()
    {
        var read = Files(
            ("src/b/loose.json", """{ "compilerOptions": { "strict": false } }"""),
            ("src/b/strict.json", """{ "compilerOptions": { "strict": true } }"""),
            ("src/app/tsconfig.json", """{ "extends": ["../b/loose.json", "../b/strict.json"] }"""),
            ("src/app/tsconfig.child.json", """{ "extends": "../b/loose.json", "compilerOptions": { "strict": true } }"""));

        var results = Classify(["src/app/tsconfig.json", "src/app/tsconfig.child.json"], read);

        Assert.All(results, r => Assert.Equal(StrictState.Strict, r.State));
    }

    [Theory(DisplayName = "Control (must fire): shapes that look strict but are not")]
    [InlineData("an extends array whose last entry is loose", """{ "extends": ["../b/strict.json", "../b/loose.json"] }""")]
    [InlineData("strict at the top level, outside compilerOptions", """{ "strict": true }""")]
    [InlineData("strict given as the string \"true\"", """{ "compilerOptions": { "strict": "true" } }""")]
    public void Control_LooksStrictButIsNot_Fires(string shape, string content)
    {
        var read = Files(
            ("src/b/loose.json", """{ "compilerOptions": { "strict": false } }"""),
            ("src/b/strict.json", """{ "compilerOptions": { "strict": true } }"""),
            ("src/app/tsconfig.json", content));

        var results = Classify(["src/app/tsconfig.json"], read);

        Assert.True(results[0].State == StrictState.NonStrict, $"{shape}: expected non-strict, got {results[0].State}");
        Assert.Single(Evaluate(results, Baseline()).NewlyNonStrict);
    }

    [Fact(DisplayName = "Control (must not fire): baselined non-strict configs are accepted")]
    public void Control_BaselinedNonStrict_DoesNotFire()
    {
        var read = Files(("src/app/tsconfig.json", "{}"));

        var verdict = Evaluate(Classify(["src/app/tsconfig.json"], read), Baseline("src/app/tsconfig.json | legacy"));

        Assert.Empty(verdict.NewlyNonStrict);
        Assert.Empty(verdict.NowStrict);
        Assert.Empty(verdict.Missing);
    }

    [Theory(DisplayName = "Census path filter: src tsconfig*.json counts; node_modules, build output and worktree copies do not")]
    [InlineData("src/client/shared/Spaarke.Auth/tsconfig.json", true)]
    [InlineData("src/solutions/X/tsconfig.node.json", true)]
    [InlineData("src/client/pcf/Y/tsconfig.test.json", true)]
    [InlineData("src/solutions/X/node_modules/pkg/tsconfig.json", false)]
    [InlineData("src/solutions/X/dist/tsconfig.json", false)]
    [InlineData("src/solutions/X/out/tsconfig.json", false)]
    [InlineData("src/.claude/worktrees/w1/src/a/tsconfig.json", false)]
    [InlineData("tsconfig.base.json", false)]
    [InlineData("tests/x/tsconfig.json", false)]
    [InlineData("src/solutions/X/package.json", false)]
    public void PathFilter(string path, bool expected) => Assert.Equal(expected, IsCensusPath(path));
}
