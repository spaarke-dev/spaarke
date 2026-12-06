using System.Text.RegularExpressions;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarkeai-word-add-in-r1 task 158 (uac-r2 binding condition a): the email-document mirror's session — <c>Begin</c>, then
/// <c>RefuseBeforeWriteAsync</c> over C as read before the write, then the write with <c>ParentMoveAttempted</c> /
/// <c>ParentMoveWritten</c>, then <c>AlignAsync</c> — is run in exactly two places: the re-file
/// (<c>RecordOwnershipResolver.ReparentAsync</c>) and the mirror's own named entries (<see cref="AllowedMirrorEntries"/>: the plain
/// writers' run <c>AroundPlainWriteAsync</c>, which every other writer of a communication's filing calls, and the marked-C retry
/// <c>RetryMarkedAsync</c>, which the scheduled alignment job calls). A session run anywhere else could align C's documents without
/// C's filing before the write (uac-r2 gate F1 rule A), so this guard fails on any other call site — in another file, or in
/// another method of the mirror's file — and on a named entry that aligns without asking <c>RefuseBeforeWriteAsync</c> first.
/// </summary>
/// <remarks>
/// <para><b>Signal.</b> Source scan of <c>src/server/**</c> (line comments stripped): any file that calls <c>.AlignAsync(</c>,
/// assigns <c>ParentMoveWritten</c> or <c>ParentMoveAttempted</c>, or names the type <c>EmailDocumentFilingMirror.Session</c>; and
/// any file that names <c>EmailDocumentFilingMirror</c> and calls <c>.Begin(</c> (other <c>Begin</c> methods — the metering
/// context, a creation trace — live in files that never name the mirror).</para>
/// <para><b>Limits.</b> A session reached through a variable in a file that never names the mirror's type and calls only
/// <c>.Begin(</c> is not seen; it would still need <c>.AlignAsync(</c> to move anything, which is scanned everywhere. Enforced by:
/// this guard (ArchTests in CI and the Stop hook). No baseline: there are no violations today.</para>
/// <para><b>Controls.</b> Must fire: a seeded writer that begins a session and aligns it. Must not fire: the two allowed files
/// as they are, and a writer that only calls <c>AroundPlainWriteAsync</c> (or mentions the session in a comment).</para>
/// </remarks>
public class EmailDocumentFilingMirrorSessionGuardTests
{
    /// <summary>The only files that may run a session, relative to the repository root.</summary>
    internal static readonly string[] AllowedFiles =
    [
        "src/server/api/Sprk.Bff.Api/Services/Communication/EmailDocumentFilingMirror.cs",
        "src/server/api/Sprk.Bff.Api/Services/Dataverse/RecordOwnershipResolver.cs",
    ];

    /// <summary>
    /// The methods of <c>EmailDocumentFilingMirror</c> that may start, flag or align a session (uac-r2 condition a: the allow-list
    /// is of entries, not only of files). Each asks <c>RefuseBeforeWriteAsync</c> over C as read before aligning.
    /// </summary>
    internal static readonly string[] AllowedMirrorEntries = ["AroundPlainWriteAsync", "RetryMarkedAsync"];

    private static readonly Regex[] AnywherePatterns =
    [
        new(@"\.\s*AlignAsync\s*\(", RegexOptions.Compiled),
        new(@"\bParentMove(?:Written|Attempted)\s*=(?!=)", RegexOptions.Compiled),
        new(@"\bEmailDocumentFilingMirror\s*\.\s*Session\b", RegexOptions.Compiled),
    ];

    private static readonly Regex MirrorName = new(@"\bEmailDocumentFilingMirror\b", RegexOptions.Compiled);
    private static readonly Regex BeginCall = new(@"\.\s*Begin\s*\(", RegexOptions.Compiled);

    /// <summary>Each session call site in <paramref name="source"/> (comments stripped), as "line N: text".</summary>
    internal static IReadOnlyList<string> SessionCallSitesIn(string source)
    {
        var code = SourceScan.CodeText(source.Replace("\r", string.Empty, StringComparison.Ordinal).Split('\n'));
        var hits = new List<string>();
        foreach (var pattern in AnywherePatterns)
        {
            foreach (Match m in pattern.Matches(code))
                hits.Add($"line {SourceScan.LineOf(code, m.Index)}: {m.Value.Trim()}");
        }

        if (MirrorName.IsMatch(code))
        {
            foreach (Match m in BeginCall.Matches(code))
                hits.Add($"line {SourceScan.LineOf(code, m.Index)}: {m.Value.Trim()}");
        }

        return hits;
    }

    /// <summary>A member declaration with a parameter list (a method), its name captured; properties and fields never match.</summary>
    private static readonly Regex MethodDeclaration = new(
        @"^[ \t]*(?:public|internal|private|protected)[ \t]+(?:(?:static|async|override|virtual|sealed)[ \t]+)*[\w<>\[\],.?() ]+?[ \t]+(\w+)[ \t]*(?:<[^>\n]*>)?[ \t]*\(",
        RegexOptions.Compiled | RegexOptions.Multiline);

    /// <summary>Each session call site in <paramref name="source"/> with the name of the method it sits in ("(none)": no method).</summary>
    internal static IReadOnlyList<(string Method, string Hit)> SessionCallSitesByMethod(string source)
    {
        var code = SourceScan.CodeText(source.Replace("\r", string.Empty, StringComparison.Ordinal).Split('\n'));
        var declarations = MethodDeclaration.Matches(code).Select(m => (m.Index, Name: m.Groups[1].Value)).ToList();
        var hits = new List<(string, string)>();
        foreach (var pattern in AnywherePatterns)
        {
            foreach (Match m in pattern.Matches(code))
            {
                var method = declarations.LastOrDefault(d => d.Index < m.Index).Name ?? "(none)";
                hits.Add((method, $"line {SourceScan.LineOf(code, m.Index)}: {m.Value.Trim()}"));
            }
        }

        return hits;
    }

    /// <summary>The text of method <paramref name="method"/> (comments stripped): from its declaration to the next one; empty when absent.</summary>
    internal static string BodyOf(string source, string method)
    {
        var code = SourceScan.CodeText(source.Replace("\r", string.Empty, StringComparison.Ordinal).Split('\n'));
        var declarations = MethodDeclaration.Matches(code).ToList();
        var at = declarations.FindIndex(m => m.Groups[1].Value == method);
        if (at < 0)
            return string.Empty;

        var end = at + 1 < declarations.Count ? declarations[at + 1].Index : code.Length;
        return code[declarations[at].Index..end];
    }

    /// <summary>The problems with <paramref name="source"/> (the mirror's file): a session call site outside the named entries, or
    /// an entry that aligns before it asks <c>RefuseBeforeWriteAsync</c> (or never does).</summary>
    internal static IReadOnlyList<string> MirrorEntryProblemsIn(string source)
    {
        var problems = SessionCallSitesByMethod(source)
            .Where(h => !AllowedMirrorEntries.Contains(h.Method, StringComparer.Ordinal))
            .Select(h => $"{h.Method}: {h.Hit} is not in a named mirror entry ({string.Join(", ", AllowedMirrorEntries)})")
            .ToList();

        foreach (var entry in AllowedMirrorEntries)
        {
            var body = BodyOf(source, entry);
            var refuse = body.IndexOf(".RefuseBeforeWriteAsync(", StringComparison.Ordinal);
            var align = body.IndexOf(".AlignAsync(", StringComparison.Ordinal);
            if (body.Length == 0)
                problems.Add($"{entry}: the entry is not in the file (the allow-list is stale).");
            else if (refuse < 0 || align < 0 || refuse > align)
                problems.Add($"{entry}: must call .RefuseBeforeWriteAsync( before .AlignAsync( (uac-r2 condition a).");
        }

        return problems;
    }

    private static string Normalized(string relative) => relative.Replace('\\', '/');

    [Fact(DisplayName = "158 (uac-r2 condition a): only the re-file and the plain writers' run start, write-flag or align a mirror session")]
    public void OnlyTheAllowedFiles_RunAMirrorSession()
    {
        var problems = new List<string>();
        foreach (var file in SourceScan.ServerSourceFiles())
        {
            var relative = Normalized(SourceScan.Relative(file));
            if (AllowedFiles.Contains(relative, StringComparer.OrdinalIgnoreCase))
                continue;

            problems.AddRange(SessionCallSitesIn(File.ReadAllText(file)).Select(hit => $"{relative}: {hit}"));
        }

        Assert.True(problems.Count == 0,
            "A writer of a communication's filing runs the email-document mirror through EmailDocumentFilingMirror.AroundPlainWriteAsync "
            + "(or RecordOwnershipResolver.ReparentAsync); it never starts, flags or aligns a session itself (task 158, uac-r2 condition a):\n"
            + string.Join("\n", problems));
    }

    [Fact(DisplayName = "158 (non-vacuity, must not fire on the sanctioned shape): the allowed files hold the session, the check before the write and the alignment")]
    public void TheAllowedFiles_HoldTheSession()
    {
        foreach (var allowed in AllowedFiles)
        {
            var path = Path.Combine(SourceScan.RepoRoot, allowed.Replace('/', Path.DirectorySeparatorChar));
            Assert.True(File.Exists(path), $"{allowed} does not exist: the guard lost its signal.");
            var source = File.ReadAllText(path);
            var hits = SessionCallSitesIn(source);
            Assert.True(hits.Any(h => h.Contains("AlignAsync", StringComparison.Ordinal)),
                $"{allowed} no longer aligns a session: the guard lost its signal.");
            Assert.Contains(".RefuseBeforeWriteAsync(", SourceScan.CodeText(source.Split('\n')), StringComparison.Ordinal);
        }
    }

    [Fact(DisplayName = "158 (uac-r2 condition a): inside the mirror's file only the named entries (the plain writers' run, the marked-C retry) run a session, each asking RefuseBeforeWriteAsync before AlignAsync")]
    public void InTheMirrorFile_OnlyTheNamedEntries_RunASession()
    {
        var path = Path.Combine(SourceScan.RepoRoot, AllowedFiles[0].Replace('/', Path.DirectorySeparatorChar));

        var problems = MirrorEntryProblemsIn(File.ReadAllText(path));

        Assert.True(problems.Count == 0, string.Join("\n", problems));
        Assert.Contains("RetryMarkedAsync", AllowedMirrorEntries);
        Assert.Contains(SessionCallSitesByMethod(File.ReadAllText(path)), h =>
            h.Method == "RetryMarkedAsync" && h.Hit.Contains("AlignAsync", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "158 control (must fire): another method of the mirror's file that aligns a session, and an entry that aligns without asking first, are flagged")]
    public void Control_ASessionInAnotherMirrorMethod_OrWithoutTheCheck_IsFlagged()
    {
        var rogue = MirrorEntryProblemsIn("""
            public sealed class EmailDocumentFilingMirror
            {
                public async Task<int> AroundPlainWriteAsync(RecordReparent request)
                {
                    var session = Begin(request);
                    await session.RefuseBeforeWriteAsync(null, default);
                    session.ParentMoveWritten = true;
                    await session.AlignAsync();
                    return 0;
                }

                public async Task<int> RetryMarkedAsync(Guid id)
                {
                    var session = Begin(null);
                    await session.AlignAsync();
                    return 0;
                }

                private async Task Backdoor(RecordReparent request)
                {
                    var session = Begin(request);
                    await session.AlignAsync();
                }
            }
            """);

        Assert.Contains(rogue, p => p.StartsWith("Backdoor:", StringComparison.Ordinal));
        Assert.Contains(rogue, p => p.StartsWith("RetryMarkedAsync: must call", StringComparison.Ordinal));
        Assert.DoesNotContain(rogue, p => p.StartsWith("AroundPlainWriteAsync", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "158 control (must not fire): the sanctioned shape — both named entries asking first — and a mention in a comment are not flagged")]
    public void Control_TheNamedEntriesAskingFirst_AreNotFlagged()
    {
        Assert.Empty(MirrorEntryProblemsIn("""
            public sealed class EmailDocumentFilingMirror
            {
                // never session.AlignAsync() outside the entries
                public async Task<int> AroundPlainWriteAsync(RecordReparent request, Func<CancellationToken, Task<bool>> write)
                {
                    var session = Begin(request);
                    if (await session.RefuseBeforeWriteAsync(null, default) is { } refused) return 1;
                    session.ParentMoveAttempted = true;
                    session.ParentMoveWritten = true;
                    await session.AlignAsync();
                    return 0;
                }

                public async Task<MarkerRetryOutcome> RetryMarkedAsync(Guid id, CancellationToken ct)
                {
                    var session = Begin(null);
                    await session.RefuseBeforeWriteAsync(null, ct);
                    session.ParentMoveWritten = true;
                    await session.AlignAsync();
                    return 0;
                }

                private bool Other(Entity row) => row is not null;
            }
            """));
    }

    [Fact(DisplayName = "158 control (must fire): a writer that begins a mirror session and aligns it is flagged")]
    public void Control_ASeededSessionOutsideTheAllowedFiles_IsFlagged()
    {
        var hits = SessionCallSitesIn("""
            public sealed class RogueWriter(EmailDocumentFilingMirror mirror)
            {
                private async Task M(RecordReparent request)
                {
                    EmailDocumentFilingMirror.Session session = mirror.Begin(request);
                    session.ParentMoveWritten = true;
                    await session.AlignAsync();
                }
            }
            """);

        Assert.Equal(4, hits.Count);
        Assert.Contains(hits, h => h.Contains("AlignAsync", StringComparison.Ordinal));
        Assert.Contains(hits, h => h.Contains("ParentMoveWritten", StringComparison.Ordinal));
        Assert.Contains(hits, h => h.Contains("EmailDocumentFilingMirror.Session", StringComparison.Ordinal));
        Assert.Contains(hits, h => h.Contains(".Begin(", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "158 control (must not fire): a writer that only calls AroundPlainWriteAsync, another Begin, and a comment are not flagged")]
    public void Control_AWriterThroughThePlainRun_IsNotFlagged()
    {
        Assert.Empty(SessionCallSitesIn("""
            public sealed class PlainWriter(EmailDocumentFilingMirror mirror)
            {
                // never mirror.Begin(request) and session.AlignAsync() here
                private Task<RecordOwnerResolution> M(RecordReparent request) =>
                    mirror.AroundPlainWriteAsync(request, null, _ => Task.FromResult(true), default);

                private bool Written(RecordOwnerResolution answer) => answer.ParentMoveWritten == true;
            }
            """));
        Assert.Empty(SessionCallSitesIn("""
            public sealed class Metered
            {
                private void M() { using var scope = AiMeteringContext.Begin("t", "u", "p"); }
            }
            """));
    }
}
