using System.Text.RegularExpressions;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// D7-1 (owner, 2026-12-04; platform model §5.1): the standalone edition (the Legal AI Accelerator) and the connected edition
/// (the BFF's NDA review, <see cref="PinnedNdaStandard"/>) review against ONE NDA standard. This guard compares the standard the
/// BFF compiles in with the mutual NDA standard the accelerator ships, topic by topic, so the two editions cannot drift apart.
/// <para>
/// What the accelerator ships is read from <c>src/accelerators/practices/nda/accelerator.yaml</c>:
/// <list type="bullet">
///   <item>When the file declares <c>standard: { source: practices/nda/positions/&lt;file&gt;.md }</c> (key agreed with
///   accelerator-r1, 2026-12-06), that file is the shipped standard, and no OTHER mutual positions file may be referenced.</item>
///   <item>Until then, every positions file the YAML references whose header says <c>Side: mutual</c> is compared.</item>
/// </list>
/// Only referenced files count: a file that merely sits in <c>positions/</c> (for example the previous version, kept until the BFF
/// re-pins) is not shipped. One-sided standards are skipped: R1's server review is mutual-only (owner, 2026-12-06), a recorded
/// difference between the editions.
/// </para>
/// <para>
/// Compared: the <c>Version:</c> header value and each <c>## topic:</c> section's text, ignoring line endings and trailing
/// whitespace. Not compared: the title and scope prose. The intake contract test <c>AgreementEditPlanPinnedStandardContractTests</c>
/// compares the whole file with v1.2 by name, but runs only in the advisory tier; this guard runs in the blocking ArchTests tier and
/// follows the accelerator's declaration instead of a file name.
/// </para>
/// Content owners: intake-pipeline-r1 (the BFF pin), spaarke-legal-ai-accelerator-r1 (the accelerator's standard). Check owner:
/// spaarke-ai-platform-consolidation-r1 (design Phase 2b, D7-1). A change to either side goes through the shared-change notice
/// (<c>projects/spaarke-ai-platform-consolidation-r1/coordination/README.md</c>).
/// Enforced by: this test (ArchTests run in the Stop hook and CI). Must-fire and must-not-fire controls below; known drift is a
/// shrink-only baseline.
/// </summary>
public sealed class D7SharedNdaStandardGuardTests
{
    private static readonly string RepoRoot = FindRepoRoot();

    private const string AcceleratorRoot = "src/accelerators";
    private const string AcceleratorYaml = "src/accelerators/practices/nda/accelerator.yaml";

    /// <summary>
    /// Drift that exists on master and is being fixed, one problem line each. Shrink-only: a new problem fails the guard, and so does
    /// an entry here that no longer occurs (delete it in the PR that fixes it).
    /// </summary>
    internal static readonly string[] KnownDrift =
    {
        // accelerator skills ship baseline-mutual.md (v0.1.0) while the BFF pins Mutual v1.2. Fixed by accelerator PR #3839, which
        // ships the v1.2 file as the skills' baseline copy and deletes baseline-mutual.md: delete these four lines there.
        "practices/nda/positions/baseline-mutual.md: version 0.1.0, BFF pin 1.2",
        "practices/nda/positions/baseline-mutual.md: topic nda.compelled-disclosure differs from the BFF pin",
        "practices/nda/positions/baseline-mutual.md: topic nda.reverse-engineering differs from the BFF pin",
        "practices/nda/positions/baseline-mutual.md: topic nda.term differs from the BFF pin",
    };

    private static readonly Regex PositionsPath = new(
        @"practices/nda/positions/[^'""\r\n#,}\]]+?\.md", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex StandardFlow = new(
        @"^standard:\s*\{\s*source:\s*(?<q>['""]?)(?<path>[^'""\r\n}]+?)\k<q>\s*\}\s*(#.*)?$",
        RegexOptions.Compiled | RegexOptions.Multiline | RegexOptions.CultureInvariant);

    private static readonly Regex StandardBlock = new(
        @"^standard:\s*(#.*)?\r?\n[ \t]+source:\s*(?<q>['""]?)(?<path>[^'""\r\n]+?)\k<q>\s*(#.*)?$",
        RegexOptions.Compiled | RegexOptions.Multiline | RegexOptions.CultureInvariant);

    private static readonly Regex VersionHeader = new(
        @"^Version:\s*(?<version>\d+(?:\.\d+)*)\b", RegexOptions.Compiled | RegexOptions.Multiline | RegexOptions.CultureInvariant);

    private static readonly Regex SideHeader = new(
        @"\bSide:\s*(?<side>[A-Za-z-]+)", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex TopicHeading = new(
        @"^##\s*topic:\s*(?<id>[a-z]+\.[a-z0-9-]+)\s*$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>One D7-1 problem: <see cref="Key"/> is stable (the baseline lists keys); <see cref="Detail"/> says which side says what.</summary>
    internal sealed record Problem(string Key, string Detail = "");

    /// <summary>A standard reduced to what the guard compares: its version and its topics' normalised text.</summary>
    internal sealed record Standard(string? Version, string? Side, IReadOnlyDictionary<string, string> Topics);

    internal static Standard Read(string markdown)
    {
        var text = Normalise(markdown);
        var header = string.Join('\n', text.Split('\n').TakeWhile(l => !l.StartsWith("## ", StringComparison.Ordinal)));
        var version = VersionHeader.Match(header) is { Success: true } v ? v.Groups["version"].Value : null;
        var side = SideHeader.Match(header) is { Success: true } s ? s.Groups["side"].Value.ToLowerInvariant() : null;

        // The same rule as PinnedNdaStandard.Parse: lines are TrimEnd-ed, a topic runs until the next '## ' line of any kind,
        // and its text is the lines joined with '\n' and trimmed.
        var topics = new Dictionary<string, string>(StringComparer.Ordinal);
        string? current = null;
        var body = new List<string>();
        void Close()
        {
            if (current is not null)
            {
                topics[current] = string.Join('\n', body).Trim();
            }

            body.Clear();
        }

        foreach (var line in text.Split('\n'))
        {
            var heading = TopicHeading.Match(line);
            if (heading.Success)
            {
                Close();
                current = heading.Groups["id"].Value;
            }
            else if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                Close();
                current = null;
            }
            else if (current is not null)
            {
                body.Add(line);
            }
        }

        Close();
        return new Standard(version, side, topics);
    }

    /// <summary>The differences between the BFF pin and one accelerator standard, one line each; empty when they agree.</summary>
    internal static List<Problem> Differences(Standard pin, Standard candidate, string label)
    {
        var problems = new List<Problem>();
        if (!string.Equals(pin.Version, candidate.Version, StringComparison.Ordinal))
        {
            problems.Add(new($"{label}: version {candidate.Version ?? "(none)"}, BFF pin {pin.Version ?? "(none)"}"));
        }

        foreach (var id in pin.Topics.Keys.Union(candidate.Topics.Keys).OrderBy(k => k, StringComparer.Ordinal))
        {
            if (!candidate.Topics.TryGetValue(id, out var theirs))
            {
                problems.Add(new($"{label}: topic {id} is missing (the BFF pin has it)"));
            }
            else if (!pin.Topics.TryGetValue(id, out var ours))
            {
                problems.Add(new($"{label}: topic {id} is not in the BFF pin"));
            }
            else if (!string.Equals(ours, theirs, StringComparison.Ordinal))
            {
                problems.Add(new($"{label}: topic {id} differs from the BFF pin", FirstDifference(ours, theirs)));
            }
        }

        return problems;
    }

    /// <summary>The first line where the two texts differ, as "BFF pin: '...' / shipped: '...'".</summary>
    internal static string FirstDifference(string pin, string shipped)
    {
        var a = pin.Split('\n');
        var b = shipped.Split('\n');
        for (var i = 0; i < Math.Max(a.Length, b.Length); i++)
        {
            var x = i < a.Length ? a[i] : "(no line)";
            var y = i < b.Length ? b[i] : "(no line)";
            if (!string.Equals(x, y, StringComparison.Ordinal))
            {
                return $"line {i + 1}: BFF pin '{Clip(x)}' / shipped '{Clip(y)}'";
            }
        }

        return string.Empty;

        static string Clip(string s) => s.Length <= 160 ? s : s[..157] + "...";
    }

    /// <summary>
    /// Every D7-1 problem for one accelerator.yaml and the BFF pin. <paramref name="readAcceleratorFile"/> reads a path relative to
    /// <c>src/accelerators/</c> and returns null when the file does not exist.
    /// </summary>
    internal static List<Problem> Check(string yaml, Standard pin, Func<string, string?> readAcceleratorFile)
    {
        var problems = new List<Problem>();
        var referenced = PositionsPath.Matches(yaml).Select(m => m.Value.Trim()).Distinct(StringComparer.Ordinal)
            .OrderBy(p => p, StringComparer.Ordinal).ToList();

        var declaredMatch = StandardFlow.Match(yaml) is { Success: true } flow ? flow : StandardBlock.Match(yaml);
        var declared = declaredMatch.Success ? declaredMatch.Groups["path"].Value.Trim() : null;

        var candidates = new List<(string Path, Standard Standard)>();
        if (declared is not null)
        {
            var text = readAcceleratorFile(declared);
            if (text is null)
            {
                problems.Add(new($"accelerator.yaml declares standard {declared}, which does not exist"));
                return problems;
            }

            candidates.Add((declared, Read(text)));
            foreach (var other in referenced.Where(p => !string.Equals(p, declared, StringComparison.Ordinal)))
            {
                if (readAcceleratorFile(other) is { } otherText && Read(otherText).Side == "mutual")
                {
                    problems.Add(new($"{other}: a mutual NDA standard referenced besides the declared standard {declared}"));
                }
            }
        }
        else
        {
            foreach (var path in referenced)
            {
                var text = readAcceleratorFile(path);
                if (text is null)
                {
                    problems.Add(new($"{path}: referenced by accelerator.yaml but does not exist"));
                    continue;
                }

                var standard = Read(text);
                if (standard.Side == "mutual")
                {
                    candidates.Add((path, standard));
                }
            }
        }

        if (candidates.Count == 0 && problems.Count == 0)
        {
            problems.Add(new("accelerator.yaml references no mutual NDA standard; the guard cannot find what the accelerator ships"));
        }

        foreach (var (path, standard) in candidates)
        {
            problems.AddRange(Differences(pin, standard, path));
        }

        return problems;
    }

    [Fact(DisplayName = "D7-1: the accelerator's mutual NDA standard is the BFF's pinned standard (topic by topic, shrink-only baseline)")]
    public void AcceleratorStandard_MatchesTheBffPin()
    {
        var yaml = File.ReadAllText(Path.Combine(RepoRoot, AcceleratorYaml));
        var problems = Check(yaml, CompiledPin(), ReadAcceleratorFile);
        var keys = problems.Select(p => p.Key).ToList();
        var fresh = problems.Where(p => !KnownDrift.Contains(p.Key, StringComparer.Ordinal))
            .Select(p => p.Detail.Length == 0 ? p.Key : $"{p.Key} ({p.Detail})").ToList();
        var stale = KnownDrift.Except(keys, StringComparer.Ordinal).ToList();

        Assert.True(
            fresh.Count == 0,
            "D7-1: the standalone and connected editions must review against one NDA standard, and they now differ. Re-pin the BFF " +
            "(PinnedNdaStandard's embedded copy) and the accelerator's declared standard together, after a shared-change notice " +
            "(projects/spaarke-ai-platform-consolidation-r1/coordination/README.md). Problems:\n  " + string.Join("\n  ", fresh));
        Assert.True(
            stale.Count == 0,
            "D7-1: these KnownDrift entries no longer occur. Delete them from D7SharedNdaStandardGuardTests.KnownDrift (shrink-only):\n  " +
            string.Join("\n  ", stale));
    }

    /// <summary>The BFF pin exactly as the server reads it: <see cref="PinnedNdaStandard"/>'s version and topics, from the compiled assembly.</summary>
    private static Standard CompiledPin() => new(
        PinnedNdaStandard.Version,
        "mutual",
        PinnedNdaStandard.Topics.ToDictionary(t => t.Id, t => t.Position, StringComparer.Ordinal));

    [Fact(DisplayName = "D7-1 parity: the guard reads a standard the way PinnedNdaStandard.Parse does (the embedded pin and a fixture)")]
    public void ReaderMatchesTheServerParser()
    {
        foreach (var markdown in new[] { PinnedNdaStandard.ReadResource(PinnedNdaStandard.PlaybookResource), PinFixture + "## Notes\nNot a topic.\n" })
        {
            var server = PinnedNdaStandard.Parse(markdown);
            var guard = Read(markdown);
            Assert.Equal(server.Version, guard.Version);
            Assert.Equal(server.Topics.Select(t => t.Id), guard.Topics.Keys);
            foreach (var topic in server.Topics)
            {
                Assert.Equal(topic.Position, guard.Topics[topic.Id]);
            }
        }
    }

    // ---- controls --------------------------------------------------------------------------------------------------------------

    private const string PinFixture =
        "# Playbook: Spaarke NDA – Mutual v1.2\nVersion: 1.2 | Side: mutual\n\nScope.\n\n" +
        "## topic: nda.term\nPreferred: 2 years.\nFallback: 18 months.\n\n" +
        "## topic: nda.residuals\nPreferred: no residuals clause.\n";

    private static List<string> Keys(string yaml, Func<string, string?> files) =>
        Check(yaml, Read(PinFixture), files).Select(p => p.Key).ToList();

    private static Func<string, string?> Files(params (string Path, string Text)[] files) =>
        path => files.FirstOrDefault(f => f.Path == path).Text;

    [Fact(DisplayName = "D7-1 must-fire: a changed topic, a changed version, a missing topic and a second mutual standard are each reported")]
    public void MustFire()
    {
        const string positions = "practices/nda/positions/";
        var changedTopic = PinFixture.Replace("2 years.", "3 years.", StringComparison.Ordinal);
        var changedVersion = PinFixture.Replace("Version: 1.2", "Version: 1.3", StringComparison.Ordinal);
        var missingTopic = PinFixture[..PinFixture.IndexOf("## topic: nda.residuals", StringComparison.Ordinal)];

        Assert.Contains(
            "practices/nda/positions/a.md: topic nda.term differs from the BFF pin",
            Keys($"references:\n  - {positions}a.md\n", Files(($"{positions}a.md", changedTopic))));
        Assert.Equal(
            "line 1: BFF pin 'Preferred: 2 years.' / shipped 'Preferred: 3 years.'",
            Check($"references:\n  - {positions}a.md\n", Read(PinFixture), Files(($"{positions}a.md", changedTopic))).Single().Detail);
        Assert.Contains(
            "practices/nda/positions/a.md: version 1.3, BFF pin 1.2",
            Keys($"references:\n  - {positions}a.md\n", Files(($"{positions}a.md", changedVersion))));
        Assert.Contains(
            "practices/nda/positions/a.md: topic nda.residuals is missing (the BFF pin has it)",
            Keys($"references:\n  - {positions}a.md\n", Files(($"{positions}a.md", missingTopic))));

        // With a declaration, a second mutual standard still referenced elsewhere in the YAML is a problem.
        var declaredYaml =
            $"standard: {{ source: '{positions}Spaarke NDA – Mutual v1.3.md' }}\nskills:\n  - references:\n" +
            $"      - {{ from: '{positions}Spaarke NDA – Mutual v1.2.md', as: baseline-mutual.md }}\n";
        Assert.Contains(
            $"{positions}Spaarke NDA – Mutual v1.2.md: a mutual NDA standard referenced besides the declared standard {positions}Spaarke NDA – Mutual v1.3.md",
            Keys(declaredYaml, Files(($"{positions}Spaarke NDA – Mutual v1.3.md", PinFixture), ($"{positions}Spaarke NDA – Mutual v1.2.md", PinFixture))));

        // A declaration naming a file that does not exist.
        Assert.Contains(
            $"accelerator.yaml declares standard {positions}gone.md, which does not exist",
            Keys($"standard:\n  source: {positions}gone.md\n", Files()));
    }

    [Fact(DisplayName = "D7-1 must-not-fire: line endings, trailing whitespace, unreferenced files and one-sided standards are not reported")]
    public void MustNotFire()
    {
        const string positions = "practices/nda/positions/";
        var crlf = PinFixture.Replace("\n", "  \r\n", StringComparison.Ordinal);
        Assert.Empty(Keys($"references:\n  - {positions}a.md\n", Files(($"{positions}a.md", crlf))));

        // The declared standard matches; the previous version still sits in positions/ but is not referenced.
        var declared = $"standard: {{ source: \"{positions}v13.md\" }} # the shipped standard\n";
        Assert.Empty(Keys(declared, Files(($"{positions}v13.md", PinFixture), ($"{positions}v12.md", "anything"))));

        // A one-sided standard referenced without a declaration is skipped (R1 is mutual-only), as long as a mutual one matches.
        var receiving = "# Playbook: Spaarke NDA – Receiving v1.0\nVersion: 1.0 | Side: receiving\n\n## topic: nda.term\nPreferred: 5 years.\n";
        Assert.Empty(Keys(
            $"references:\n  - {positions}mutual.md\n  - {positions}receiving.md\n",
            Files(($"{positions}mutual.md", PinFixture), ($"{positions}receiving.md", receiving))));
    }

    private static string? ReadAcceleratorFile(string relative)
    {
        var path = Path.Combine(RepoRoot, AcceleratorRoot, relative.Replace('/', Path.DirectorySeparatorChar));
        return File.Exists(path) ? File.ReadAllText(path) : null;
    }

    private static string Normalise(string text) =>
        string.Join('\n', text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').Select(l => l.TrimEnd()));

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName
               ?? throw new InvalidOperationException("Could not locate the repository root from the test output directory.");
    }
}
