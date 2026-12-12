using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// Pins <see cref="SourceScan.ReadText"/> and <see cref="SourceScan.ReadLines"/>, the per-process source snapshot the
/// source-scanning guards read through (bff-test-host-sharing-r1 design §13, R3), to the disk reads they replaced.
/// About 70 guard classes each read the whole server tree; reading it once per test process cut the full arch suite,
/// run single-threaded, from 620 s to 442 s. If the snapshot ever returned something other than
/// <see cref="File.ReadAllText(string)"/> / <see cref="File.ReadAllLines(string)"/>, every one of those guards would
/// scan the wrong text. This test makes the snapshot an optimisation only.
/// </summary>
/// <remarks>
/// <para><b>What is compared.</b> Every <c>.cs</c> file the guards enumerate (<see cref="SourceScan.ServerSourceFiles"/>
/// and <see cref="SourceScan.TestSourceFiles"/>), read through the snapshot twice (the second read comes from memory)
/// against a direct disk read; for lines, every 20th of those files. A second read of a source file must return the
/// kept text itself, so the snapshot is pinned as a cache, not only as a correct reader.</para>
/// <para><b>Controls.</b> Negative: a candidate that returns one file's text changed, or one line dropped, is reported
/// by name. Positive: the snapshot of a file outside <c>src/**</c> and <c>tests/**</c> is not kept, so a file a test
/// writes and rewrites is read fresh each time; and a caller that changes its array of lines does not change the next
/// caller's.</para>
/// <para><b>Maintenance.</b> If this fails after a change to <c>SourceScan</c>, the snapshot no longer returns what is on
/// disk: fix the snapshot, not this test. A file edited on disk while one test process runs is not seen by that process;
/// that is the intended scope (one <c>dotnet test</c> run reads one tree).</para>
/// </remarks>
public sealed class SourceScanSnapshotTests
{
    private static readonly Lazy<IReadOnlyList<string>> GuardedFiles = new(() =>
        SourceScan.ServerSourceFiles().Concat(SourceScan.TestSourceFiles()).OrderBy(f => f, StringComparer.Ordinal).ToList());

    /// <summary>
    /// Every 20th guarded file, for the line comparison: <c>ReadLines</c> shares <c>ReadText</c>'s path test and differs
    /// only in the reader, so a sample proves it without making this test hold a second copy of the whole tree as lines.
    /// </summary>
    private static IReadOnlyList<string> LineSample => GuardedFiles.Value.Where((_, i) => i % 20 == 0).ToList();

    [Fact]
    public void ReadTextAndReadLines_ForEverySourceFileTheGuardsScan_EqualTheDiskRead()
    {
        var files = GuardedFiles.Value;
        Assert.True(files.Count >= 2_000, $"Only {files.Count} source files found; the comparison would prove little.");

        var mismatches = TextMismatches(files, SourceScan.ReadText)
            .Concat(TextMismatches(files, SourceScan.ReadText))
            .Concat(LineMismatches(LineSample, SourceScan.ReadLines))
            .Concat(LineMismatches(LineSample, SourceScan.ReadLines))
            .ToList();

        Assert.True(mismatches.Count == 0, "The source snapshot differs from the disk for:\n" + string.Join("\n", mismatches.Distinct()));
    }

    [Fact]
    public void ReadText_ForASourceFileReadTwice_ReturnsTheKeptTextNotASecondDiskRead()
    {
        var file = GuardedFiles.Value[0];

        Assert.Same(SourceScan.ReadText(file), SourceScan.ReadText(file));
    }

    [Fact]
    public void Mismatches_WhenACandidateChangesOneFileOrDropsOneLine_ReportThatFile()
    {
        var files = GuardedFiles.Value.Where(f => new FileInfo(f).Length > 0).Take(50).ToList();
        var (edited, shortened) = (files[3], files[7]);

        var text = TextMismatches(files, f => f == edited ? File.ReadAllText(f) + " " : File.ReadAllText(f));
        var lines = LineMismatches(files, f => f == shortened ? File.ReadAllLines(f).Skip(1).ToArray() : File.ReadAllLines(f));

        Assert.Equal(new[] { SourceScan.Relative(edited) }, text);
        Assert.Equal(new[] { SourceScan.Relative(shortened) }, lines);
    }

    [Fact]
    public void ReadText_ForAFileOutsideSrcAndTests_ReadsTheDiskEveryTime()
    {
        var dir = Directory.CreateTempSubdirectory("sprk-snapshot-").FullName;
        try
        {
            var file = Path.Combine(dir, "Changing.cs");
            File.WriteAllText(file, "first");
            Assert.Equal("first", SourceScan.ReadText(file));

            File.WriteAllText(file, "second");
            Assert.Equal("second", SourceScan.ReadText(file));
            Assert.Equal(new[] { "second" }, SourceScan.ReadLines(file));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void ReadLines_WhenACallerChangesItsArray_DoesNotChangeTheNextCallersLines()
    {
        var file = GuardedFiles.Value.First(f => File.ReadAllLines(f).Length > 0);

        var first = SourceScan.ReadLines(file);
        first[0] = "changed by a caller";

        Assert.Equal(File.ReadAllLines(file), SourceScan.ReadLines(file));
    }

    private static IEnumerable<string> TextMismatches(IEnumerable<string> files, Func<string, string> candidate) =>
        files.Where(f => !string.Equals(candidate(f), File.ReadAllText(f), StringComparison.Ordinal)).Select(SourceScan.Relative).ToList();

    private static IEnumerable<string> LineMismatches(IEnumerable<string> files, Func<string, string[]> candidate) =>
        files.Where(f => !candidate(f).SequenceEqual(File.ReadAllLines(f), StringComparer.Ordinal)).Select(SourceScan.Relative).ToList();
}
