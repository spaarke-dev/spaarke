using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using Sprk.Onboarding.Job.Staging;

namespace Sprk.Onboarding.Job.Stages.Validate;

/// <summary>The decisions about one table's mapped rows, as they are staged.</summary>
/// <param name="Table">The target table's logical name.</param>
/// <param name="Sha256">The hash of the list's content, in lower-case hex.</param>
public sealed record StagedDecisionList(string Table, string Sha256)
{
    /// <summary>The name the list is staged under (<see cref="StagingPaths.DecisionTable"/>).</summary>
    public string StagedTable => StagingPaths.DecisionTable(Sha256, Table);
}

/// <summary>
/// Writes and reads the decision lists. A list is sorted by position and named by the hash of its lines, so the same decisions are the same
/// bytes under the same name, in whatever order they were made.
/// </summary>
/// <remarks>Component justification (CLAUDE.md section 11): Existing: none keeps a decision per row. Extension: a copy of the accepted rows
/// would store every row twice. Cost of doing nothing: what was approved about a row is nowhere to be read.</remarks>
public sealed class DecisionLists(IStagingStore staging)
{
    /// <summary>The lines of one part. It is fixed, so that a list written again has the same parts.</summary>
    private const int LinesPerPart = 100_000;

    /// <summary>
    /// Stages the decisions about the rows of <paramref name="table"/>. A decision given twice counts once. Whether the rows exist shows when
    /// <see cref="AcceptedRows"/> reads them.
    /// </summary>
    /// <exception cref="StageRefusedException">Two decisions contradict each other (<see cref="RowDecision"/>).</exception>
    public async Task<StagedDecisionList> WriteAsync(Guid batchId, string table, IEnumerable<RowDecision> decisions, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(decisions);

        var lines = decisions.ToList();
        lines.Sort(RowDecision.Compare);
        var count = 0;
        for (var index = 0; index < lines.Count; index++)
        {
            var line = lines[index];
            if (count > 0 && line == lines[count - 1])
            {
                continue;
            }

            if (line == default || (count > 0 && !line.MayFollow(lines[count - 1])))
            {
                throw RowDecision.Invalid();
            }

            lines[count++] = line;
        }

        lines.RemoveRange(count, lines.Count - count);
        using var hash = new LineHash();
        lines.ForEach(hash.Add);
        var list = new StagedDecisionList(table, hash.Finish());
        for (var (part, from) = (0, 0); from < lines.Count; part++, from += LinesPerPart)
        {
            var rows = lines.Skip(from).Take(LinesPerPart).Select(line => line.ToRow());
            await staging.WriteRowsAsync(
                batchId, StagingArea.Mapped, list.StagedTable, part, rows.ToAsyncEnumerable(), overwrite: true, ct).ConfigureAwait(false); // the same lines
        }

        return list;
    }

    /// <summary>Streams the list, in order. The first line comes after the whole list was read once and had the stated hash.</summary>
    /// <exception cref="StageRefusedException">Before the first line: the stored list is not the stated one.</exception>
    internal async IAsyncEnumerable<RowDecision> ReadAsync(Guid batchId, StagedDecisionList list, [EnumeratorCancellation] CancellationToken ct)
    {
        using var hash = new LineHash();
        await foreach (var line in LinesAsync(batchId, list, ct).ConfigureAwait(false))
        {
            hash.Add(line);
        }

        if (hash.Finish() != list.Sha256)
        {
            throw RowDecision.Invalid();
        }

        await foreach (var line in LinesAsync(batchId, list, ct).ConfigureAwait(false))
        {
            yield return line;
        }
    }

    private async IAsyncEnumerable<RowDecision> LinesAsync(Guid batchId, StagedDecisionList list, [EnumeratorCancellation] CancellationToken ct)
    {
        RowDecision? previous = null;
        await foreach (var row in staging.ReadRowsAsync(batchId, StagingArea.Mapped, list.StagedTable, ct: ct).ConfigureAwait(false))
        {
            var line = RowDecision.FromRow(row);
            if (previous is { } before && !line.MayFollow(before))
            {
                throw RowDecision.Invalid();
            }

            previous = line;
            yield return line;
        }
    }

    /// <summary>The hash over the lines as staging writes them.</summary>
    private sealed class LineHash : IDisposable
    {
        private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        private readonly MemoryStream _line = new();

        public void Add(RowDecision decision)
        {
            _line.SetLength(0);
            StagingRowCodec.WriteLine(_line, decision.ToRow());
            _hash.AppendData(_line.GetBuffer(), 0, (int)_line.Length);
        }

        public string Finish() => Convert.ToHexStringLower(_hash.GetHashAndReset());

        public void Dispose()
        {
            _hash.Dispose();
            _line.Dispose();
        }
    }
}
