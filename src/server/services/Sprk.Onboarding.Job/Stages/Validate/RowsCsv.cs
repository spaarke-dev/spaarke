using System.Globalization;
using System.Text;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Staging;

namespace Sprk.Onboarding.Job.Stages.Validate;

/// <summary>
/// The list of rejected and warned rows, for people: one line per finding, sorted by table, part, row, check and code, whatever the order
/// the checks gave them in. It holds a bounded number of findings and keeps the others, sorted, in temporary files.
/// </summary>
/// <remarks>
/// <para>The file holds source ids: staging only, never a log line.</para>
/// <para>Component justification (CLAUDE.md section 11): Existing: none writes a text file; the source adapter reads one. Extension: a
/// report is held in memory whole. Cost of doing nothing: nobody can see which rows are left out.</para>
/// </remarks>
internal sealed class RowsCsv(IStagingStore staging, Guid batchId, int findingsInMemory = RowsCsv.DefaultFindingsInMemory) : IAsyncDisposable
{
    private const int DefaultFindingsInMemory = 100_000;

    /// <summary>The first characters by which a spreadsheet takes a cell for a formula.</summary>
    private const string FormulaStarts = "=+-@\t\r";

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly List<Line> _held = [];
    private readonly List<FileStream> _runs = [];

    /// <summary>Takes one finding of the check <paramref name="check"/>.</summary>
    public async ValueTask AddAsync(string check, RowFinding finding, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(finding);
        _held.Add(new Line(
            finding.Table, finding.Position, check, finding.Code, finding.Severity is RowFindingSeverity.Rejected, finding.SourceId, finding.Reason));
        if (_held.Count >= findingsInMemory)
        {
            await SpillAsync(ct).ConfigureAwait(false);
        }
    }

    /// <summary>Stores the list under the hash of its bytes. Without a finding it is the heading alone.</summary>
    public async Task<StagedRowsCsv> WriteAsync(CancellationToken ct)
    {
        long rows = 0;
        var file = await staging.PutTextFileAsync(batchId, async (stream, token) =>
        {
            await using var writer = new StreamWriter(stream, Utf8, bufferSize: 64 * 1024, leaveOpen: true) { NewLine = "\n" };
            await writer.WriteLineAsync(Cells("table", "part", "row", "source_id", "check", "severity", "code", "reason").AsMemory(), token).ConfigureAwait(false);
            foreach (var line in Sorted())
            {
                token.ThrowIfCancellationRequested();
                await writer.WriteLineAsync(line.ToCells().AsMemory(), token).ConfigureAwait(false);
                rows++;
            }
        }, ct).ConfigureAwait(false);
        return new StagedRowsCsv(file, rows);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var run in _runs)
        {
            await run.DisposeAsync().ConfigureAwait(false);
        }
    }

    private async Task SpillAsync(CancellationToken ct)
    {
        _held.Sort();
        var run = new FileStream(
            Path.Combine(Path.GetTempPath(), $"sprk-findings-{Guid.NewGuid():N}.tmp"),
            FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.DeleteOnClose | FileOptions.SequentialScan);
        _runs.Add(run);
        using (var writer = new BinaryWriter(run, Utf8, leaveOpen: true))
        {
            _held.ForEach(line => line.Write(writer));
        }

        await run.FlushAsync(ct).ConfigureAwait(false);
        _held.Clear();
    }

    /// <summary>Every finding in order: the runs and what is held, merged.</summary>
    private IEnumerable<Line> Sorted()
    {
        _held.Sort();
        var next = new PriorityQueue<IEnumerator<Line>, Line>();
        foreach (var source in _runs.Select(Lines).Append(_held))
        {
            var lines = source.GetEnumerator();
            if (lines.MoveNext())
            {
                next.Enqueue(lines, lines.Current);
            }
        }

        while (next.TryDequeue(out var lines, out var line))
        {
            yield return line;
            if (lines.MoveNext())
            {
                next.Enqueue(lines, lines.Current);
            }
        }
    }

    private static IEnumerable<Line> Lines(FileStream run)
    {
        run.Position = 0;
        using var reader = new BinaryReader(run, Utf8, leaveOpen: true);
        while (run.Position < run.Length)
        {
            yield return Line.Read(reader);
        }
    }

    private static string Cells(params ReadOnlySpan<string> texts)
    {
        var cells = new StringBuilder();
        foreach (var text in texts)
        {
            cells.Append(cells.Length == 0 ? "\"" : ",\"");
            if (text.Length > 0 && FormulaStarts.Contains(text[0]))
            {
                cells.Append('\'');
            }

            cells.Append(text.Replace("\"", "\"\"", StringComparison.Ordinal)).Append('"');
        }

        return cells.ToString();
    }

    private sealed record Line(string Table, StagedRowPosition Position, string Check, string Code, bool Rejected, string? SourceId, string Reason) : IComparable<Line>
    {
        /// <summary>The stated order; what follows the code only makes the order of equal findings the same every time.</summary>
        public int CompareTo(Line? other) =>
            other is null ? 1
            : string.CompareOrdinal(Table, other.Table) is var table and not 0 ? table
            : RowDecision.ComparePositions(Position, other.Position) is var position and not 0 ? position
            : string.CompareOrdinal(Check, other.Check) is var check and not 0 ? check
            : string.CompareOrdinal(Code, other.Code) is var code and not 0 ? code
            : Rejected.CompareTo(other.Rejected) is var severity and not 0 ? severity
            : string.CompareOrdinal(Reason, other.Reason) is var reason and not 0 ? reason
            : string.CompareOrdinal(SourceId, other.SourceId);

        public string ToCells() => Cells(
            Table, Position.Part.ToString(CultureInfo.InvariantCulture), Position.RowNumber.ToString(CultureInfo.InvariantCulture),
            SourceId ?? string.Empty, Check, Rejected ? "rejected" : "warned", Code, Reason);

        public void Write(BinaryWriter writer)
        {
            writer.Write(Table);
            writer.Write(Position.Part);
            writer.Write(Position.RowNumber);
            writer.Write(Check);
            writer.Write(Code);
            writer.Write(Rejected);
            writer.Write(SourceId is not null);
            writer.Write(SourceId ?? string.Empty);
            writer.Write(Reason);
        }

        public static Line Read(BinaryReader reader)
        {
            var table = reader.ReadString();
            var position = new StagedRowPosition(reader.ReadInt32(), reader.ReadInt64());
            var check = reader.ReadString();
            var code = reader.ReadString();
            var rejected = reader.ReadBoolean();
            var hasSourceId = reader.ReadBoolean();
            var sourceId = reader.ReadString();
            return new Line(table, position, check, code, rejected, hasSourceId ? sourceId : null, reader.ReadString());
        }
    }
}
