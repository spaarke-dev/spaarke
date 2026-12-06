using System.Text.RegularExpressions;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarkeai-word-add-in-r1 task 158 (uac-r2 binding condition a): the email-document mirror's session — <c>Begin</c>, then
/// <c>RefuseBeforeWriteAsync</c> over C as read before the write, then the write with <c>ParentMoveAttempted</c> /
/// <c>ParentMoveWritten</c>, then <c>AlignAsync</c> — is run in exactly two places: the re-file
/// (<c>RecordOwnershipResolver.ReparentAsync</c>) and the plain writers' run (<c>EmailDocumentFilingMirror.AroundPlainWriteAsync</c>,
/// which every other writer of a communication's filing calls). A session run anywhere else could align C's documents without
/// C's filing before the write (uac-r2 gate F1 rule A), so this guard fails on any other call site.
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
