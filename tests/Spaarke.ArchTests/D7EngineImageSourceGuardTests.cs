using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// D7-2 (owner, 2026-12-04; platform model §5.1): the Python engines have ONE source, <c>src/accelerators/core/engines/</c>. The
/// intake pipeline's engine image (<c>src/server/services/Sprk.Intake.EngineJob/Dockerfile</c>) must take its engines from there and
/// from nowhere else, so the standalone edition (the Legal AI Accelerator) and the connected edition produce the same redlines.
/// <para>
/// Two rules:
/// <list type="number">
///   <item><b>Dockerfile rule.</b> Every <c>COPY</c> (or <c>ADD</c>) whose destination is <c>/app/engines</c> takes every source from
///   <c>src/accelerators/core/engines/</c>, from the build context (no <c>--from=</c>); and at least one such <c>COPY</c> exists.
///   Other <c>COPY</c> lines (the requirements file, the NDA summary-intro asset, intake's own entrypoint code) are outside the rule.</item>
///   <item><b>Copy rule.</b> No file elsewhere in the repository has the content of an engine module in
///   <c>src/accelerators/core/engines/*.py</c> (line endings and trailing whitespace ignored), whatever its name. The rule is content
///   identity, not name (agreed with intake-pipeline-r1, 2026-12-08): a file that only shares a name with an engine, such as
///   <c>projects/ebilling-r1/notes/spikes/extraction/probe.py</c>, is not a finding. Engine modules are read from disk each run, so
///   adding an engine under <c>core/engines</c> needs no change here. The real tree is scanned as git sees it (tracked files plus
///   untracked files that are not ignored, <see cref="GitCandidateFiles"/>), so gitignored local build output, such as the
///   accelerator build's <c>src/accelerators/build/out/</c> skill folders that hold engines by design, is never a finding
///   (acclerator-r1, 2026-12-08). Without git the scan walks the disk instead.</item>
/// </list>
/// </para>
/// Owners: intake-pipeline-r1 (the image and its Dockerfile), spaarke-legal-ai-accelerator-r1 / acclerator-r1 (the engines). Check
/// owner: spaarke-ai-platform-consolidation-r1 (design Phase 2b, D7-2). No CI workflow change: <c>build-intake-engine-image.yml</c>
/// already rebuilds the image when an engine changes.
/// Enforced by: this test (ArchTests run in the Stop hook and CI). Must-fire and must-not-fire controls below.
/// Known limits (recorded, not defects): a <c>RUN cp</c> or a source reached through a symbolic link is not seen; a copy with more than two trailing blanks
/// per line, or edited by one character, is not identical and is not found (the Dockerfile rule is what stops the
/// image taking such a copy).
/// </summary>
public sealed class D7EngineImageSourceGuardTests
{
    private const string EnginesDir = "src/accelerators/core/engines";
    private const string DockerfilePath = "src/server/services/Sprk.Intake.EngineJob/Dockerfile";
    private const string ImageEnginesDir = "/app/engines";

    /// <summary>
    /// An engine module shorter than this (normalised) is not compared: an empty <c>__init__.py</c> or a stub would match every empty
    /// file in the repository. Every real engine is far longer.
    /// </summary>
    private const int MinEngineChars = 200;

    /// <summary>Folders the copy scan does not enter, each with the reason. Names match at any depth. No owner named a further folder.</summary>
    internal static readonly (string Name, string Reason)[] ExcludedFolders =
    {
        (".git", "version-control metadata (in a worktree it is a pointer file); never source"),
        ("node_modules", "restored third-party packages, not authored in this repo"),
        ("bin", ".NET build output"),
        ("obj", ".NET build intermediates"),
    };

    private static readonly char[] Blanks = { ' ', '\t' };

    private const string Fix =
        "Fix: take the engines from src/accelerators/core/engines/ only (one COPY src/accelerators/core/engines/*.py /app/engines/), " +
        "and change an engine in src/accelerators, never in a copy. Owners: intake-pipeline-r1 (the image), acclerator-r1 (the engines); " +
        "the check is D7-2 of spaarke-ai-platform-consolidation-r1.";

    // ---- Dockerfile rule -------------------------------------------------------------------------------------------------------

    /// <summary>One Dockerfile instruction after line continuations are joined: <see cref="Line"/> is where it starts (1-based).</summary>
    internal sealed record Instruction(int Line, string Keyword, IReadOnlyList<string> Flags, IReadOnlyList<string> Args);

    /// <summary>
    /// Parses a Dockerfile into instructions: comment and blank lines are skipped (also inside a continuation, as Docker does), a
    /// trailing backslash joins the next line, leading <c>--flag</c> tokens are split off, and the arguments are read either as a JSON
    /// array (<c>COPY ["a", "b"]</c>) or whitespace-separated.
    /// </summary>
    internal static List<Instruction> ParseDockerfile(string text)
    {
        var result = new List<Instruction>();
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var buffer = new StringBuilder();
        var startLine = 0;

        for (var i = 0; i < lines.Length; i++)
        {
            var trimmed = lines[i].Trim();
            if (trimmed.Length == 0 || trimmed[0] == '#')
            {
                continue;
            }

            if (buffer.Length == 0)
            {
                startLine = i + 1;
            }

            if (trimmed.EndsWith('\\'))
            {
                buffer.Append(trimmed[..^1]).Append(' ');
                continue;
            }

            buffer.Append(trimmed);
            AddInstruction(result, buffer.ToString(), startLine);
            buffer.Clear();
        }

        if (buffer.Length > 0)
        {
            AddInstruction(result, buffer.ToString(), startLine);
        }

        return result;
    }

    private static void AddInstruction(List<Instruction> into, string joined, int line)
    {
        var text = joined.Trim();
        var split = text.IndexOfAny(Blanks);
        var keyword = (split < 0 ? text : text[..split]).ToUpperInvariant();
        var rest = split < 0 ? string.Empty : text[split..].TrimStart();

        var flags = new List<string>();
        while (rest.StartsWith("--", StringComparison.Ordinal))
        {
            var end = rest.IndexOfAny(Blanks);
            flags.Add(end < 0 ? rest : rest[..end]);
            rest = end < 0 ? string.Empty : rest[end..].TrimStart();
        }

        IReadOnlyList<string> args;
        if (rest.StartsWith('[') && TryParseJsonArray(rest, out var parsed))
        {
            args = parsed;
        }
        else
        {
            args = rest.Split(Blanks, StringSplitOptions.RemoveEmptyEntries);
        }

        into.Add(new Instruction(line, keyword, flags, args));
    }

    private static bool TryParseJsonArray(string text, out string[] parsed)
    {
        try
        {
            parsed = JsonSerializer.Deserialize<string[]>(text) ?? Array.Empty<string>();
            return true;
        }
        catch (JsonException)
        {
            parsed = Array.Empty<string>();
            return false;
        }
    }

    /// <summary>
    /// Every Dockerfile-rule problem in <paramref name="dockerfile"/>, one line each; empty when the engines come only from
    /// <c>src/accelerators/core/engines/</c>. A relative destination is resolved against the last <c>WORKDIR</c>.
    /// </summary>
    internal static List<string> CheckDockerfile(string dockerfile)
    {
        var problems = new List<string>();
        var workdir = "/";
        var engineCopies = 0;

        foreach (var instruction in ParseDockerfile(dockerfile))
        {
            if (instruction.Keyword == "WORKDIR" && instruction.Args.Count > 0)
            {
                workdir = ResolveImagePath(workdir, instruction.Args[0]);
                continue;
            }

            if (instruction.Keyword is not ("COPY" or "ADD") || instruction.Args.Count < 2)
            {
                continue;
            }

            var destination = ResolveImagePath(workdir, instruction.Args[^1]);
            if (destination != ImageEnginesDir && !destination.StartsWith(ImageEnginesDir + "/", StringComparison.Ordinal))
            {
                continue;
            }

            engineCopies++;
            var from = instruction.Flags.FirstOrDefault(f => f.StartsWith("--from", StringComparison.OrdinalIgnoreCase));
            if (from is not null)
            {
                problems.Add($"Dockerfile line {instruction.Line}: {instruction.Keyword} into {destination} uses {from}; engines must come from the build context's {EnginesDir}/, not another stage or image");
            }

            foreach (var source in instruction.Args.Take(instruction.Args.Count - 1))
            {
                if (!IsEngineSource(source))
                {
                    problems.Add($"Dockerfile line {instruction.Line}: {instruction.Keyword} into {destination} takes '{source}', which is not under {EnginesDir}/");
                }
            }
        }

        if (engineCopies == 0)
        {
            problems.Add($"Dockerfile has no COPY into {ImageEnginesDir}/; the image must take its engines from {EnginesDir}/");
        }

        return problems;
    }

    private static bool IsEngineSource(string source)
    {
        var path = source.Replace('\\', '/');
        while (path.StartsWith("./", StringComparison.Ordinal))
        {
            path = path[2..];
        }

        if (path.Split('/').Contains(".."))
        {
            return false;
        }

        return path == EnginesDir || path.StartsWith(EnginesDir + "/", StringComparison.Ordinal);
    }

    /// <summary>An image path made absolute against <paramref name="workdir"/>, with <c>.</c>, <c>..</c>, repeated and trailing slashes removed.</summary>
    private static string ResolveImagePath(string workdir, string path)
    {
        var combined = path.StartsWith('/') ? path : workdir + "/" + path;
        var parts = new List<string>();
        foreach (var segment in combined.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment == "..")
            {
                if (parts.Count > 0)
                {
                    parts.RemoveAt(parts.Count - 1);
                }
            }
            else if (segment != ".")
            {
                parts.Add(segment);
            }
        }

        return "/" + string.Join('/', parts);
    }

    // ---- copy rule -------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Every file under <paramref name="root"/> (outside <see cref="ExcludedFolders"/>) whose normalised content equals an engine
    /// module's in <c>{root}/src/accelerators/core/engines/*.py</c>, as "relative/path (copy of engine.py)"; the engine files themselves
    /// are not reported. An engines folder that cannot be found is itself a problem (the guard would otherwise pass on nothing).
    /// <paramref name="candidates"/> (repo-relative paths, e.g. from <see cref="GitCandidateFiles"/>) limits the scan to those files;
    /// <see langword="null"/> walks the disk under <paramref name="root"/>. <see cref="ExcludedFolders"/> apply either way.
    /// </summary>
    internal static List<string> FindEngineCopies(string root, IReadOnlyList<string>? candidates = null)
    {
        var enginesPath = Path.Combine(root, EnginesDir.Replace('/', Path.DirectorySeparatorChar));
        if (!Directory.Exists(enginesPath))
        {
            return new List<string> { $"{EnginesDir}/ does not exist under the scanned root; the guard cannot find the engines" };
        }

        var engineByHash = new Dictionary<string, string>(StringComparer.Ordinal);
        var enginePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var windows = new List<(long Min, long Max)>();
        foreach (var file in Directory.GetFiles(enginesPath, "*.py", SearchOption.TopDirectoryOnly))
        {
            enginePaths.Add(Path.GetFullPath(file));
            var text = Normalise(File.ReadAllText(file));
            if (text.Length < MinEngineChars)
            {
                continue;
            }

            engineByHash.TryAdd(Hash(text), Path.GetFileName(file));

            // Size window: a file's bytes are at least the engine's normalised bytes (normalising only removes characters), and CRLF
            // plus up to two trailing blanks per line, or a byte-order mark, add at most 3 bytes per line and 3 more. Reading and
            // hashing every file in the repository is slow, so only files inside a window are read. Known limit: a copy with more
            // trailing blanks than that is not found.
            var bytes = Encoding.UTF8.GetByteCount(text);
            windows.Add((bytes, bytes + (3L * (text.Count(c => c == '\n') + 1)) + 3));
        }

        var found = new List<string>();
        if (engineByHash.Count == 0)
        {
            return found;
        }

        foreach (var info in candidates is null ? EnumerateFiles(root) : CandidateFiles(root, candidates))
        {
            // The listing already carries each file's size, so a file outside every window costs no further file-system call.
            var length = info.Length;
            if (!windows.Exists(w => length >= w.Min && length <= w.Max))
            {
                continue;
            }

            var file = info.FullName;
            if (enginePaths.Contains(Path.GetFullPath(file)))
            {
                continue;
            }

            string content;
            try
            {
                content = Encoding.UTF8.GetString(File.ReadAllBytes(file));
            }
            catch (IOException)
            {
                continue;
            }
            catch (UnauthorizedAccessException)
            {
                continue;
            }

            if (engineByHash.TryGetValue(Hash(Normalise(content)), out var engine))
            {
                found.Add($"{Path.GetRelativePath(root, file).Replace('\\', '/')} (copy of {engine})");
            }
        }

        found.Sort(StringComparer.Ordinal);
        return found;
    }

    /// <summary>Every file under <paramref name="root"/> outside <see cref="ExcludedFolders"/>; symbolic links and junctions are not followed.</summary>
    private static IEnumerable<FileInfo> EnumerateFiles(string root)
    {
        var pending = new Stack<DirectoryInfo>();
        pending.Push(new DirectoryInfo(root));
        var excluded = new HashSet<string>(ExcludedFolders.Select(e => e.Name), StringComparer.OrdinalIgnoreCase);

        while (pending.Count > 0)
        {
            var directory = pending.Pop();
            FileInfo[] files = Array.Empty<FileInfo>();
            DirectoryInfo[] subdirectories = Array.Empty<DirectoryInfo>();
            try
            {
                files = directory.GetFiles();
                subdirectories = directory.GetDirectories();
            }
            catch (IOException)
            {
                // a folder that vanishes or cannot be listed mid-scan holds nothing we can compare
            }
            catch (UnauthorizedAccessException)
            {
            }

            foreach (var file in files)
            {
                yield return file;
            }

            foreach (var sub in subdirectories)
            {
                if (!excluded.Contains(sub.Name) && !sub.Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    pending.Push(sub);
                }
            }
        }
    }

    /// <summary>The existing files among <paramref name="candidates"/> (repo-relative), outside <see cref="ExcludedFolders"/>.</summary>
    private static IEnumerable<FileInfo> CandidateFiles(string root, IReadOnlyList<string> candidates)
    {
        var excluded = new HashSet<string>(ExcludedFolders.Select(e => e.Name), StringComparer.OrdinalIgnoreCase);
        foreach (var relative in candidates.Distinct(StringComparer.Ordinal))
        {
            var segments = relative.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length == 0 || segments[..^1].Any(excluded.Contains))
            {
                continue;
            }

            var info = new FileInfo(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
            if (info.Exists && !info.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                yield return info;
            }
        }
    }

    /// <summary>
    /// The files git would commit under <paramref name="root"/>: tracked files plus untracked files that are not ignored
    /// (<c>git ls-files -z --cached --others --exclude-standard</c>), repo-relative with <c>/</c>. <see langword="null"/> when git
    /// cannot be run or <paramref name="root"/> is not a work tree (the caller then walks the disk).
    /// </summary>
    internal static IReadOnlyList<string>? GitCandidateFiles(string root)
    {
        var (exitCode, output) = RunGit(root, "ls-files", "-z", "--cached", "--others", "--exclude-standard");
        return exitCode == 0 ? output.Split('\0', StringSplitOptions.RemoveEmptyEntries) : null;
    }

    private static (int ExitCode, string Output) RunGit(string workingDirectory, params string[] arguments)
    {
        try
        {
            using var git = Process.Start(new ProcessStartInfo("git", arguments)
            {
                WorkingDirectory = workingDirectory,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            });
            if (git is null)
            {
                return (-1, string.Empty);
            }

            var error = git.StandardError.ReadToEndAsync();
            var output = git.StandardOutput.ReadToEnd();
            error.GetAwaiter().GetResult();
            git.WaitForExit();
            return (git.ExitCode, output);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return (-1, string.Empty);
        }
    }

    /// <summary>Line endings (CRLF), a leading byte-order mark, trailing whitespace on each line and trailing blank lines ignored.</summary>
    private static string Normalise(string text) =>
        string.Join('\n', text.TrimStart('\uFEFF').Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').Select(l => l.TrimEnd()))
            .TrimEnd('\n');

    private static string Hash(string normalised) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalised)));

    // ---- the guard on the real tree ---------------------------------------------------------------------------------------------

    [Fact(DisplayName = "D7-2: intake's engine image takes its engines only from src/accelerators/core/engines")]
    public void RealDockerfile_TakesEnginesOnlyFromTheAcceleratorSource()
    {
        var dockerfile = File.ReadAllText(Path.Combine(SourceScan.RepoRoot, DockerfilePath.Replace('/', Path.DirectorySeparatorChar)));

        var problems = CheckDockerfile(dockerfile);

        Assert.True(
            problems.Count == 0,
            $"D7-2 (Dockerfile rule): {DockerfilePath} must COPY its Python engines into {ImageEnginesDir}/ from {EnginesDir}/ only. " +
            $"{Fix} Problems:\n  " + string.Join("\n  ", problems));
    }

    [Fact(DisplayName = "D7-2: no copy of an engine module exists elsewhere in the repository")]
    public void RealRepo_HasNoCopyOfAnEngineModule()
    {
        var copies = FindEngineCopies(SourceScan.RepoRoot, GitCandidateFiles(SourceScan.RepoRoot));

        Assert.True(
            copies.Count == 0,
            $"D7-2 (copy rule): a file with the content of a module in {EnginesDir}/ exists elsewhere, so the editions can drift apart. " +
            $"{Fix} Delete the copy (or move the file into {EnginesDir}/). Copies:\n  " + string.Join("\n  ", copies));
    }

    // ---- controls: the Dockerfile rule -----------------------------------------------------------------------------------------

    private const string DockerfileHead = "FROM python:3.11-slim\nWORKDIR /app\n";

    private static List<string> Problems(string body) => CheckDockerfile(DockerfileHead + body);

    [Fact(DisplayName = "D7-2 must-fire: an engines COPY from another path, from another stage, and no engines COPY are each reported")]
    public void Dockerfile_MustFire()
    {
        // Another path: reported with its line (head is 2 lines, so the COPY is line 3), naming the source.
        Assert.Equal(
            new[] { $"Dockerfile line 3: COPY into /app/engines takes 'other/path/*.py', which is not under {EnginesDir}/" },
            Problems("COPY other/path/*.py /app/engines/\n"));

        // The real shape from a private copy next to the job.
        Assert.Single(Problems("COPY src/server/services/Sprk.Intake.EngineJob/engines/*.py /app/engines/\n"));

        // One good source and one bad source in the same COPY: the bad one is reported.
        Assert.Single(Problems($"COPY {EnginesDir}/*.py other/x.py /app/engines/\n"));

        // A path that only starts like the engines folder, and a path that climbs out of it.
        Assert.Single(Problems("COPY src/accelerators/core/engines-copy/*.py /app/engines/\n"));
        Assert.Single(Problems($"COPY {EnginesDir}/../../../server/*.py /app/engines/\n"));

        // From another stage or image.
        var fromStage = Problems($"COPY --from=builder {EnginesDir}/*.py /app/engines/\n");
        Assert.Contains(fromStage, p => p.Contains("--from=builder", StringComparison.Ordinal));

        // ADD is the same rule (it can also fetch a URL).
        Assert.Single(Problems("ADD https://example.com/engines.py /app/engines/\n"));

        // No engines COPY at all, and a Dockerfile whose only COPYs are the legitimate others.
        Assert.Equal(
            new[] { $"Dockerfile has no COPY into /app/engines/; the image must take its engines from {EnginesDir}/" },
            Problems("COPY req.txt /app/req.txt\nCOPY entrypoint/*.py /app/entrypoint/\n"));
        Assert.Single(CheckDockerfile(string.Empty));

        // A relative destination resolves against WORKDIR, so it is still an engines COPY.
        Assert.Single(Problems("COPY other/*.py engines/\n"));
        Assert.Single(Problems("COPY other/*.py ./engines\n"));
    }

    [Fact(DisplayName = "D7-2 must-not-fire: the engines COPY in its valid shapes, and the asset, requirements and entrypoint COPYs, are not reported")]
    public void Dockerfile_MustNotFire()
    {
        // The real shape, with the three legitimate non-engine COPYs around it (lines 68, 75 and 78 of the real Dockerfile).
        Assert.Empty(Problems(
            "COPY src/server/services/Sprk.Intake.EngineJob/requirements.txt /app/requirements.txt\n" +
            $"COPY {EnginesDir}/*.py /app/engines/\n" +
            "COPY src/accelerators/practices/nda/skills/spaarke-nda-review/assets/summary-intro.md /app/assets/summary-intro.md\n" +
            "COPY src/server/services/Sprk.Intake.EngineJob/entrypoint/*.py /app/entrypoint/\n"));

        // Flags, several sources, a continuation line, a comment inside it, the JSON form, a folder source, a leading './',
        // lower-case keyword, a destination without trailing slash or under /app/engines/, and Windows line endings.
        Assert.Empty(Problems($"COPY --chown=10001:10001 {EnginesDir}/*.py /app/engines/\n"));
        Assert.Empty(Problems($"COPY {EnginesDir}/a.py {EnginesDir}/b.py /app/engines/\n"));
        Assert.Empty(Problems($"COPY {EnginesDir}/a.py \\\n    # kept apart\n    {EnginesDir}/b.py \\\n    /app/engines/\n"));
        Assert.Empty(Problems($"COPY [\"{EnginesDir}/a.py\", \"/app/engines/\"]\n"));
        Assert.Empty(Problems($"COPY {EnginesDir} /app/engines\n"));
        Assert.Empty(Problems($"COPY ./{EnginesDir}/*.py /app/engines/\n"));
        Assert.Empty(Problems($"copy {EnginesDir}/*.py /app/engines/\n"));
        Assert.Empty(Problems($"COPY {EnginesDir}/*.py engines/\n"));
        Assert.Empty(CheckDockerfile($"FROM x\r\nWORKDIR /app\r\nCOPY {EnginesDir}/*.py /app/engines/\r\n"));

        // A comment that mentions another path is not a COPY.
        Assert.Empty(Problems($"# COPY other/*.py /app/engines/ was the old way\nCOPY {EnginesDir}/*.py /app/engines/\n"));
    }

    [Fact(DisplayName = "D7-2 seeding proof: the real Dockerfile with the engines path changed fails the guard")]
    public void SeedingProof_RealDockerfileWithAChangedEnginesPath_Fails()
    {
        var real = File.ReadAllText(Path.Combine(SourceScan.RepoRoot, DockerfilePath.Replace('/', Path.DirectorySeparatorChar)));
        Assert.Empty(CheckDockerfile(real));

        var seeded = real.Replace(EnginesDir + "/", "src/server/engines-copy/", StringComparison.Ordinal);

        Assert.NotEqual(real, seeded);
        Assert.Contains(CheckDockerfile(seeded), p => p.Contains("src/server/engines-copy/*.py", StringComparison.Ordinal));
    }

    // ---- controls: the copy rule -----------------------------------------------------------------------------------------------

    private static readonly string EngineText =
        "#!/usr/bin/env python3\n\"\"\"A planted engine module: long enough to be compared, short enough to read.\"\"\"\n" +
        string.Concat(Enumerable.Range(1, 12).Select(i => $"def step_{i}(value):\n    return value + {i}  # keeps the content distinctive\n")) +
        "\nif __name__ == \"__main__\":\n    print(step_1(1))\n";

    private sealed class TempRoot : IDisposable
    {
        private readonly string _path = Path.Combine(Path.GetTempPath(), "d7-2-" + Guid.NewGuid().ToString("N"));

        public TempRoot()
        {
            Directory.CreateDirectory(Path.Combine(_path, EnginesDir.Replace('/', Path.DirectorySeparatorChar)));
        }

        public string FullPath => _path;

        public TempRoot Write(string relative, string content)
        {
            var full = Path.Combine(_path, relative.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, content);
            return this;
        }

        public void Dispose() => Directory.Delete(_path, recursive: true);
    }

    [Fact(DisplayName = "D7-2 must-fire: an engine's content under its own name and under another name is reported with its path")]
    public void Copies_MustFire()
    {
        using var root = new TempRoot().Write($"{EnginesDir}/segment.py", EngineText);

        root.Write("src/server/private/segment.py", EngineText)
            .Write("tools/vendored/renamed_engine.txt", EngineText)
            .Write("docs/snippet.md", EngineText.Replace("\n", "\r\n", StringComparison.Ordinal) + "   \n\n");

        var copies = FindEngineCopies(root.FullPath);

        Assert.Equal(
            new[]
            {
                "docs/snippet.md (copy of segment.py)",
                "src/server/private/segment.py (copy of segment.py)",
                "tools/vendored/renamed_engine.txt (copy of segment.py)",
            },
            copies);
    }

    [Fact(DisplayName = "D7-2 must-not-fire: same name with different content, other engines added, the engines themselves, and excluded folders are not reported")]
    public void Copies_MustNotFire()
    {
        using var root = new TempRoot().Write($"{EnginesDir}/probe.py", EngineText);

        // The probe.py case: a file under projects/** that shares only a name with an engine, with different content.
        root.Write("projects/ebilling-r1/notes/spikes/extraction/probe.py", EngineText.Replace("value + 1 ", "value * 1 ", StringComparison.Ordinal))
            .Write("src/other/probe.py", "print('different')\n");

        // Engines ADDED under core/engines (acclerator-r1, contracts-r2) are the source, not copies; their tests folder is not an engine.
        root.Write($"{EnginesDir}/render_word_playbook.py", EngineText.Replace("step_", "render_", StringComparison.Ordinal))
            .Write($"{EnginesDir}/tests/test_probe.py", "import probe\n");

        // A same-content file in a folder the scan skips (reasons in ExcludedFolders).
        root.Write("web/node_modules/pkg/engine.py", EngineText)
            .Write("src/app/bin/engine.py", EngineText)
            .Write("src/app/obj/engine.py", EngineText);

        // A tiny engine (an empty __init__.py) is not compared, so empty files elsewhere are not copies of it.
        root.Write($"{EnginesDir}/__init__.py", string.Empty).Write("src/empty.py", string.Empty);

        Assert.Empty(FindEngineCopies(root.FullPath));
    }

    [Fact(DisplayName = "D7-2 must-fire: a copy of an engine ADDED later is found, and an absent engines folder is reported")]
    public void Copies_NewEngineIsCompared_AndMissingEnginesFolderIsAProblem()
    {
        using var root = new TempRoot().Write($"{EnginesDir}/review_segment.py", EngineText.Replace("step_", "review_", StringComparison.Ordinal));
        root.Write("src/server/copy_of_new.py", EngineText.Replace("step_", "review_", StringComparison.Ordinal));

        Assert.Equal(new[] { "src/server/copy_of_new.py (copy of review_segment.py)" }, FindEngineCopies(root.FullPath));

        var missing = Path.Combine(Path.GetTempPath(), "d7-2-none-" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture));
        Assert.Single(FindEngineCopies(missing));
    }

    [Fact(DisplayName = "D7-2 git scope: gitignored build output holding engines is not reported; tracked and untracked-unignored copies are")]
    public void Copies_GitScope_IgnoredBuildOutputIsNotACopy()
    {
        using var root = new TempRoot().Write($"{EnginesDir}/probe.py", EngineText);
        Assert.Equal(0, RunGit(root.FullPath, "init", "-q").ExitCode);

        // The accelerator build's local output (gitignored) copies engines into skill folders by design (acclerator-r1, 2026-12-08).
        root.Write(".gitignore", "src/accelerators/build/out/\n")
            .Write("src/accelerators/build/out/t0/skills/nda/scripts/probe.py", EngineText)
            .Write("src/server/vendored_probe.py", EngineText);

        var candidates = GitCandidateFiles(root.FullPath);

        Assert.NotNull(candidates);
        Assert.Equal(new[] { "src/server/vendored_probe.py (copy of probe.py)" }, FindEngineCopies(root.FullPath, candidates));

        // The disk walk (no git) still sees both: the git scope is what removes the ignored output.
        Assert.Equal(2, FindEngineCopies(root.FullPath).Count);
    }
}
