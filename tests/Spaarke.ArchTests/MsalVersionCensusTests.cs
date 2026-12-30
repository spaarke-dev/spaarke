using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// Census of the MSAL.js version (<c>@azure/msal-browser</c>) in every git-tracked lock file, built bundle and page.
/// Each file is on <see cref="TargetVersion"/>, or listed in a ratchet baseline with its exact version.
/// </summary>
/// <remarks>
/// <para><b>Why a fitness function.</b> The version a surface ships follows how its build resolves <c>@spaarke/auth</c>,
/// not its own <c>package.json</c>: one install in <c>Spaarke.Auth</c> moves every PCF at its next rebuild, with no
/// change in the PCF. Moving surfaces in the wrong order costs users their sign-in: MSAL 4 cannot read the token cache
/// MSAL 5 writes, so the pages on MSAL 4 must all move before the library's own copy does (issue #4082).</para>
///
/// <para><b>What counts.</b> Lock files: every installed <c>@azure/msal-browser</c>, except a copy only
/// <c>@azure/identity</c> asks for (a Node build tool). The library's test-matrix copies
/// are installed under other names and do not count. Committed scripts and pages, with or without a file extension: the version in MSAL's
/// banner, in its bundled package constant, or in a CDN address. A file that carries MSAL without a readable version is
/// <i>unknown</i> and fails: the census does not guess. Not covered: <c>projects/**</c> (old backups) and bundles that
/// are not committed (their lock file is, and must agree with <c>package.json</c>).</para>
///
/// <para><b>Ratchet.</b> <c>MsalVersion.baseline.txt</c> lists each file that is not on the target yet as
/// <c>path | version | reason</c>. The guard fails on a file on another version that is not listed, a listed file whose
/// version changed, and a line for a file that reached the target or no longer carries MSAL.</para>
///
/// <para><b>Maintenance procedure.</b> Surface moved to the target: delete its line in the same PR. New surface: install
/// the target version. New target: change <see cref="TargetVersion"/> together with the library's MSAL 5 test version.
/// A version that changed without the PR meaning to: rebuild with <c>Spaarke.Auth</c> installed from its lock file.</para>
///
/// <para><b>Enforced by:</b> this class. MAINTAIN-class structural fitness function (<c>tests/CLAUDE.md</c>).</para>
/// </remarks>
public sealed class MsalVersionCensusTests
{
    /// <summary>The one version every sign-in surface converges on.</summary>
    private const string TargetVersion = "5.31.1";

    private const string BaselineFile = "tests/Spaarke.ArchTests/MsalVersion.baseline.txt";
    private const string LibraryLock = "src/client/shared/Spaarke.Auth/package-lock.json";
    private const string Package = "@azure/msal-browser";
    private const string Unknown = "unknown";

    // ── Pure logic ────────────────────────────────────────────────────────────────────────────

    private static readonly Regex[] VersionPatterns =
    [
        new(@"@azure/msal-browser v(\d+\.\d+\.\d+)", RegexOptions.CultureInvariant),
        new(@"""@azure/msal-browser""\s*,\s*[\w$]+\s*=\s*""(\d+\.\d+\.\d+)""", RegexOptions.CultureInvariant),
        new(@"alcdn\.ms(?:ft)?auth\.net/browser/(\d+\.\d+\.\d+)", RegexOptions.CultureInvariant),
        new(@"msal-browser@(\d+\.\d+\.\d+)", RegexOptions.CultureInvariant),
    ];

    /// <summary>The package constant in the other minified shape: <c>new L(a,"@azure/msal-browser",V)</c> with <c>V="4.29.0"</c> elsewhere.</summary>
    private static readonly Regex VersionByName = new(@"""@azure/msal-browser""\s*,\s*([\w$]+)\s*\)", RegexOptions.CultureInvariant);

    private static IEnumerable<string> NamedVersions(string text) =>
        VersionByName.Matches(text).Select(m => m.Groups[1].Value).Distinct(StringComparer.Ordinal)
            .SelectMany(name => Regex.Matches(text, $@"(?<![\w$.]){Regex.Escape(name)}\s*=\s*""(\d+\.\d+\.\d+)""", RegexOptions.CultureInvariant))
            .Select(m => m.Groups[1].Value);

    /// <summary>Text only the library itself (its SKU constant) or a page that loads it from a CDN contains.</summary>
    private static readonly string[] LibraryMarkers = ["msal.js.browser", "alcdn.ms", "msal-browser.min.js"];

    /// <summary>The MSAL versions a file carries: empty when none, <c>unknown</c> when it does but none can be read.</summary>
    internal static IReadOnlyList<string> VersionsIn(string path, string text)
    {
        if (!text.Contains("msal", StringComparison.OrdinalIgnoreCase))
        {
            return [];
        }

        var name = path[(path.LastIndexOf('/') + 1)..];
        if (name == "package-lock.json")
        {
            return Sorted(InstalledVersions(text));
        }

        if (name == "package.json")
        {
            return []; // read by PackageMismatch, together with its lock file
        }

        if (name is "yarn.lock" or "pnpm-lock.yaml")
        {
            return text.Contains(Package, StringComparison.Ordinal) ? [Unknown] : [];
        }

        var found = Sorted(VersionPatterns.SelectMany(p => p.Matches(text)).Select(m => m.Groups[1].Value).Concat(NamedVersions(text)));
        return found.Count == 0 && LibraryMarkers.Any(m => text.Contains(m, StringComparison.Ordinal)) ? [Unknown] : found;
    }

    private static List<string> Sorted(IEnumerable<string> versions) =>
        versions.Distinct(StringComparer.Ordinal).OrderBy(v => v, StringComparer.Ordinal).ToList();

    private static List<string> InstalledVersions(string lockText)
    {
        using var doc = JsonDocument.Parse(lockText);
        if (!doc.RootElement.TryGetProperty("packages", out var packages))
        {
            return [Unknown]; // lockfileVersion 1, which npm 7 and later no longer writes
        }

        var all = packages.EnumerateObject().ToList();
        var requirers = all.Where(p => Requires(p.Value)).Select(p => p.Name).ToList();
        var onlyBuildTool = requirers.Count > 0 && requirers.All(IsAzureIdentity);
        return all
            .Where(p => p.Name.EndsWith("node_modules/" + Package, StringComparison.Ordinal))
            .Where(p => !onlyBuildTool && !p.Name.EndsWith("node_modules/@azure/identity/node_modules/" + Package, StringComparison.Ordinal))
            .Select(p => p.Value.TryGetProperty("version", out var v) ? v.GetString() ?? Unknown : Unknown)
            .ToList();
    }

    /// <summary>
    /// The builds run <c>npm install</c>, which follows <c>package.json</c> when its lock file disagrees, so the lock file
    /// only proves the version while the two declare the same range. Returns the problem, or <c>null</c>.
    /// </summary>
    internal static string? PackageMismatch(string path, string packageJson, string? lockText)
    {
        var declared = DeclaredRange(JsonDocument.Parse(packageJson).RootElement);
        if (declared is null)
        {
            return null;
        }

        if (lockText is null)
        {
            return $"{path}: declares {Package} {declared} without a package-lock.json beside it; commit one";
        }

        var root = JsonDocument.Parse(lockText).RootElement;
        var locked = root.TryGetProperty("packages", out var packages) && packages.TryGetProperty("", out var own) ? DeclaredRange(own) : null;
        return locked == declared ? null
            : $"{path}: declares {Package} {declared}, but its package-lock.json has {locked ?? "nothing"}; run npm install and commit the lock file";
    }

    private static string? DeclaredRange(JsonElement package) =>
        new[] { "dependencies", "devDependencies" }
            .Select(kind => package.TryGetProperty(kind, out var d) && d.TryGetProperty(Package, out var v) ? v.GetString() : null)
            .FirstOrDefault(v => v is not null);

    private static bool IsAzureIdentity(string key) => key.EndsWith("node_modules/@azure/identity", StringComparison.Ordinal);

    private static bool Requires(JsonElement package) =>
        new[] { "dependencies", "devDependencies", "optionalDependencies", "peerDependencies" }.Any(kind =>
            package.TryGetProperty(kind, out var d) && d.ValueKind == JsonValueKind.Object && d.TryGetProperty(Package, out _));

    internal sealed record Entry(string Versions, string Reason);

    internal static IReadOnlyDictionary<string, Entry> ParseBaseline(IEnumerable<string> lines, out IReadOnlyList<string> malformed)
    {
        var entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
        var bad = new List<string>();
        foreach (var line in lines.Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#')))
        {
            var parts = line.Split('|', 3, StringSplitOptions.TrimEntries);
            if (parts.Length != 3 || parts.Any(p => p.Length == 0) || parts[1].Contains(Unknown, StringComparison.Ordinal)
                || !entries.TryAdd(parts[0], new Entry(parts[1], parts[2])))
            {
                bad.Add(line);
            }
        }

        malformed = bad;
        return entries;
    }

    /// <summary>One message per problem; empty when every file is on the target or exactly as listed.</summary>
    internal static IReadOnlyList<string> Evaluate(
        IReadOnlyDictionary<string, IReadOnlyList<string>> census, IReadOnlyDictionary<string, Entry> baseline)
    {
        var problems = new List<string>();
        foreach (var (path, versions) in census.OrderBy(c => c.Key, StringComparer.Ordinal))
        {
            var actual = string.Join(", ", versions);
            var listed = baseline.GetValueOrDefault(path);
            if (versions.Contains(Unknown))
            {
                problems.Add($"{path}: carries MSAL but its version cannot be read; teach VersionsIn its shape");
            }
            else if (actual == TargetVersion)
            {
                if (listed is not null)
                {
                    problems.Add($"{path}: now on {TargetVersion}; delete its line from {BaselineFile}");
                }
            }
            else if (listed is null)
            {
                problems.Add($"{path}: carries MSAL {actual}; new surfaces pin exactly {TargetVersion} (a comment naming a version counts too)");
            }
            else if (listed.Versions != actual)
            {
                problems.Add($"{path}: MSAL changed from {listed.Versions} to {actual}, and only a move to {TargetVersion} is planned "
                    + $"({listed.Reason}). If this PR did not mean to change it, reinstall from the lock files and rebuild");
            }
        }

        problems.AddRange(baseline.Keys.Where(p => !census.ContainsKey(p)).OrderBy(p => p, StringComparer.Ordinal)
            .Select(p => $"{p}: gone, or no longer carries MSAL; delete its line from {BaselineFile}"));
        return problems;
    }

    /// <summary>Lock files, scripts and pages outside <c>projects/**</c>. Most committed Dataverse pages have no file extension.</summary>
    internal static bool IsCensusPath(string path)
    {
        if (path.StartsWith("projects/", StringComparison.Ordinal))
        {
            return false;
        }

        var name = path[(path.LastIndexOf('/') + 1)..];
        return (!name.Contains('.') && path.Contains("/WebResources/", StringComparison.Ordinal))
            || name is "package-lock.json" or "yarn.lock" or "pnpm-lock.yaml"
            || new[] { ".js", ".mjs", ".cjs", ".html", ".htm" }.Any(e => name.EndsWith(e, StringComparison.OrdinalIgnoreCase));
    }

    // ── Real tree ─────────────────────────────────────────────────────────────────────────────

    private static readonly Lazy<IReadOnlyList<string>> TrackedFiles = new(() =>
    {
        // Git-tracked files only, so local build output never counts. No fallback: without git there is nothing to judge.
        using var git = Process.Start(new ProcessStartInfo("git", ["-c", "core.quotepath=off", "ls-files"])
        {
            WorkingDirectory = SourceScan.RepoRoot,
            RedirectStandardOutput = true,
            UseShellExecute = false,
        })!;
        var output = git.StandardOutput.ReadToEnd();
        git.WaitForExit();
        Assert.True(git.ExitCode == 0, "git ls-files failed");

        return output.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim()).Distinct(StringComparer.Ordinal).Where(p => File.Exists(FullPath(p))).ToList();
    });

    private static readonly Lazy<IReadOnlyDictionary<string, IReadOnlyList<string>>> RealCensus = new(() =>
        TrackedFiles.Value.Where(IsCensusPath)
            .Select(p => (Path: p, Versions: VersionsIn(p, File.ReadAllText(FullPath(p)))))
            .Where(f => f.Versions.Count > 0)
            .ToDictionary(f => f.Path, f => f.Versions, StringComparer.Ordinal));

    private static string FullPath(string path) => Path.Combine(SourceScan.RepoRoot, path.Replace('/', Path.DirectorySeparatorChar));

    [Fact(DisplayName = "Every package.json that declares MSAL agrees with its lock file")]
    public void RealTree_PackageAndLockAgree()
    {
        var problems = TrackedFiles.Value
            .Where(p => p.EndsWith("/package.json", StringComparison.Ordinal) && !p.StartsWith("projects/", StringComparison.Ordinal))
            .Select(p => (Path: p, Text: File.ReadAllText(FullPath(p))))
            .Where(f => f.Text.Contains(Package, StringComparison.Ordinal))
            .Select(f => PackageMismatch(f.Path, f.Text,
                f.Path.Replace("/package.json", "/package-lock.json", StringComparison.Ordinal) is var l && File.Exists(FullPath(l)) ? File.ReadAllText(FullPath(l)) : null))
            .Where(p => p is not null).ToList();

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [Fact(DisplayName = "Every lock file and committed bundle is on the one MSAL version, or exactly as listed in the baseline")]
    public void RealTree_NoMsalVersionDrift()
    {
        var baseline = ParseBaseline(
            File.ReadAllLines(FullPath(BaselineFile)), out var malformed);
        Assert.True(malformed.Count == 0,
            "Baseline lines must be 'path | version | reason' with a unique path: " + string.Join("; ", malformed));

        var problems = Evaluate(RealCensus.Value, baseline);

        Assert.True(problems.Count == 0,
            $"MSAL version drift (#4082):{Environment.NewLine}" + string.Join(Environment.NewLine, problems));
    }

    [Fact(DisplayName = "The scan sees every kind of file that carries MSAL")]
    public void RealTree_ScanSeesEveryKind()
    {
        // Stops a broken enumerator or pattern from passing once the baseline is empty.
        var census = RealCensus.Value;
        Assert.Contains(LibraryLock, census.Keys);
        Assert.Contains("src/solutions/webresources/sprk_bff_auth.js", census.Keys);
        Assert.Contains("src/dataverse/solutions/SpaarkeMaster/WebResources/sprk_spaarkeai", census.Keys); // no file extension
        Assert.Contains("src/dataverse/solutions/SpaarkeMaster/WebResources/sprk_authbridge.html", census.Keys);
        Assert.Contains(census.Keys, p => p.StartsWith("src/client/pcf/", StringComparison.Ordinal) && p.EndsWith("/bundle.js", StringComparison.Ordinal));
        Assert.Contains(census.Keys, p => p.StartsWith("src/solutions/", StringComparison.Ordinal) && p.EndsWith("/package-lock.json", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "The target is a version the sign-in library's own tests run on")]
    public void Target_IsTestedByTheLibrary()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(FullPath(LibraryLock)));
        var tested = doc.RootElement.GetProperty("packages").EnumerateObject()
            .Where(p => p.Name.Contains("node_modules/" + Package, StringComparison.Ordinal))
            .Select(p => p.Value.GetProperty("version").GetString());
        Assert.Contains(TargetVersion, tested);
    }

    // ── Controls (in-memory fixtures; never real repo files) ──────────────────────────────────

    private const string AppLock = "src/app/package-lock.json";
    private const string Bundle = "src/app/bundle.js";

    private static string Lock(params string[] packages) => $$"""{ "lockfileVersion": 3, "packages": { {{string.Join(", ", packages)}} } }""";

    private static string Installed(string version, string parent = "") =>
        $$""" "{{parent}}node_modules/@azure/msal-browser": { "version": "{{version}}" } """;

    private const string AppNeedsMsal = """ "": { "dependencies": { "@azure/msal-browser": "*" } } """;
    private const string IdentityNeedsMsal = """ "node_modules/@azure/identity": { "dependencies": { "@azure/msal-browser": "^4.2.0" } } """;

    private static IReadOnlyList<string> Judge(string path, string text, params string[] baselineLines)
    {
        var versions = VersionsIn(path, text);
        var census = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        if (versions.Count > 0)
        {
            census[path] = versions;
        }

        return Evaluate(census, ParseBaseline(baselineLines, out _));
    }

    [Theory(DisplayName = "Control (must fire): a file on another version that is not listed")]
    [InlineData("/*! @azure/msal-browser v5.31.0 2027-01-01 */")]
    [InlineData("""const a="@azure/msal-browser",b="4.30.0";""")]
    [InlineData("""var Ua="4.29.0",k=new j(a,"@azure/msal-browser",Ua);""")]
    [InlineData("""s.src = "https://alcdn.msauth.net/browser/2.38.0/js/msal-browser.min.js";""")]
    [InlineData("""s.src = "https://alcdn.msftauth.net/browser/2.38.0/js/msal-browser.min.js";""")]
    [InlineData("""<script src="https://cdn.example/npm/@azure/msal-browser@3.30.0/lib/msal-browser.min.js"></script>""")]
    public void Control_UnlistedBundle_Fires(string text) =>
        Assert.Contains("new surfaces pin", Assert.Single(Judge(Bundle, text)), StringComparison.Ordinal);

    [Fact(DisplayName = "Control (must fire): a lock file on another version that is not listed")]
    public void Control_UnlistedLock_Fires() =>
        Assert.Contains("4.30.0", Assert.Single(Judge(AppLock, Lock(AppNeedsMsal, Installed("4.30.0")))), StringComparison.Ordinal);

    [Theory(DisplayName = "Control (must fire): a listed file whose version changed, in either direction")]
    [InlineData("4.31.0")]
    [InlineData("3.30.0")]
    [InlineData("5.32.0")]
    public void Control_ListedVersionChanged_Fires(string version) =>
        Assert.Contains($"changed from 4.30.0 to {version}",
            Assert.Single(Judge(AppLock, Lock(AppNeedsMsal, Installed(version)), $"{AppLock} | 4.30.0 | W3")), StringComparison.Ordinal);

    [Fact(DisplayName = "Control (must fire): a second version beside the target in one bundle")]
    public void Control_TwoVersionsInOneBundle_Fires() =>
        Assert.Contains("3.30.0, 5.31.1",
            Assert.Single(Judge(Bundle, "@azure/msal-browser v5.31.1 @azure/msal-browser v3.30.0")), StringComparison.Ordinal);

    [Theory(DisplayName = "Control (must fire): MSAL whose version cannot be read, even when listed")]
    [InlineData(Bundle, """x="msal.js.browser";""")]
    [InlineData(Bundle, """s.src = "https://alcdn.msauth.net/browser/latest/js/msal-browser.min.js";""")]
    [InlineData("src/app/yarn.lock", "\"@azure/msal-browser@^3.0.0\":\n  version \"3.30.0\"")]
    [InlineData(AppLock, """{ "lockfileVersion": 1, "dependencies": { "@azure/msal-browser": { "version": "3.30.0" } } }""")]
    public void Control_UnreadableVersion_Fires(string path, string text) =>
        Assert.Contains("cannot be read", Assert.Single(Judge(path, text, $"{path} | 3.30.0 | W3")), StringComparison.Ordinal);

    [Fact(DisplayName = "Control (must fire): a line whose file reached the target, or no longer carries MSAL")]
    public void Control_StaleLine_Fires()
    {
        Assert.Contains("delete its line", Assert.Single(Judge(AppLock, Lock(AppNeedsMsal, Installed(TargetVersion)), $"{AppLock} | 4.30.0 | W3")),
            StringComparison.Ordinal);
        Assert.Contains("delete its line", Assert.Single(Judge(Bundle, "no sign-in here", $"{Bundle} | 3.30.0 | W4")), StringComparison.Ordinal);
    }

    [Theory(DisplayName = "Control (must fire): a baseline line without a version or reason, or listing 'unknown', is malformed")]
    [InlineData("src/a.js | 3.30.0")]
    [InlineData("src/a.js | | W4")]
    [InlineData("src/a.js | unknown | W4")]
    public void Control_MalformedLine_Fires(string line)
    {
        ParseBaseline([line], out var malformed);
        Assert.Equal([line], malformed);
    }

    [Fact(DisplayName = "Control (must not fire): the target version, and a file exactly as listed")]
    public void Control_TargetOrAsListed_IsQuiet()
    {
        Assert.Empty(Judge(AppLock, Lock(AppNeedsMsal, Installed(TargetVersion))));
        Assert.Empty(Judge(Bundle, $"/*! @azure/msal-browser v{TargetVersion} */"));
        Assert.Empty(Judge(AppLock, Lock(AppNeedsMsal, Installed("4.30.0")), $"{AppLock} | 4.30.0 | W3"));
    }

    [Fact(DisplayName = "Control (must not fire): copies only the @azure/identity build tool uses, and the library's test copies")]
    public void Control_BuildToolAndTestCopies_AreIgnored()
    {
        Assert.Empty(Judge("package-lock.json", Lock(IdentityNeedsMsal, Installed("4.24.1"))));
        Assert.Empty(Judge(AppLock, Lock(AppNeedsMsal, IdentityNeedsMsal, Installed(TargetVersion),
            Installed("4.28.1", "node_modules/@azure/identity/"))));
        Assert.Empty(Judge(AppLock, Lock(AppNeedsMsal, Installed(TargetVersion),
            """ "node_modules/@azure/msal-browser-v4": { "name": "@azure/msal-browser", "version": "4.28.2" } """)));
    }

    [Fact(DisplayName = "Control (must fire): the app's own copy counts even when @azure/identity asks for MSAL too")]
    public void Control_AppCopyBesideBuildTool_Fires() =>
        Assert.Single(Judge(AppLock, Lock(AppNeedsMsal, IdentityNeedsMsal, Installed("4.30.0"))));

    [Fact(DisplayName = "Control: a package.json fires when its lock file declares another range or is missing, and is quiet when they agree")]
    public void Control_PackageMismatch()
    {
        const string package = """{ "dependencies": { "@azure/msal-browser": "^5.31.0" } }""";
        Assert.Contains("run npm install", PackageMismatch("src/app/package.json", package, Lock(AppNeedsMsal)), StringComparison.Ordinal);
        Assert.Contains("run npm install", PackageMismatch("src/app/package.json", package, Lock()), StringComparison.Ordinal);
        Assert.Contains("commit one", PackageMismatch("src/app/package.json", package, null), StringComparison.Ordinal);
        Assert.Null(PackageMismatch("src/app/package.json", package, Lock($$""" "": {{package}} """)));
        Assert.Null(PackageMismatch("src/app/package.json", """{ "peerDependencies": { "@azure/msal-browser": "*" } }""", null));
    }

    [Theory(DisplayName = "Control (must not fire): code that only imports or mentions MSAL")]
    [InlineData("""import { PublicClientApplication } from "@azure/msal-browser";""")]
    [InlineData("""alias: { "@azure/msal-browser": path.resolve("node_modules/@azure/msal-browser") }""")]
    public void Control_SourceMention_IsQuiet(string text) => Assert.Empty(Judge("src/app/webpack.config.js", text));

    [Theory(DisplayName = "Census paths: lock files, scripts and pages outside projects/")]
    [InlineData("package-lock.json", true)]
    [InlineData("src/a/Solution/bundle.js", true)]
    [InlineData("infrastructure/x/page.HTML", true)]
    [InlineData("src/x/WebResources/sprk_page", true)]
    [InlineData("src/x/Dockerfile", false)]
    [InlineData("src/a/index.ts", false)]
    [InlineData("projects/old/bundle.js", false)]
    public void CensusPath_Covers(string path, bool expected) => Assert.Equal(expected, IsCensusPath(path));
}
