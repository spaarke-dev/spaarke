using System.Buffers;
using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using Spaarke.Dataverse.Bulk;
using Sprk.Onboarding.Job.Mapping.Transforms;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Stages.Map;
using Sprk.Onboarding.Job.Stages.Validate.Dedupe;
using Sprk.Onboarding.Job.Staging;

namespace Sprk.Onboarding.Job.Stages.Validate;

/// <summary>One row the load takes.</summary>
/// <param name="Position">Where the mapped row is staged.</param>
/// <param name="SourceId">The row's id in the source system, or null when it has none.</param>
/// <param name="RecordId">The record that exists and takes the row, or null when none was matched.</param>
/// <param name="RowVersion">That record's row version as it was read.</param>
/// <param name="Values">The mapped row's members, with the parent keys as they were decided (<see cref="MappedRowMembers.ParentBy"/>).</param>
/// <param name="Tie">What ties the row to that record, or null without one.</param>
/// <param name="Rule">The dedupe rule that found the record, with <see cref="RecordTie.Update"/>.</param>
public sealed record AcceptedRow(
    StagedRowPosition Position, string? SourceId, Guid? RecordId, string? RowVersion, IReadOnlyDictionary<string, object?> Values,
    RecordTie? Tie = null, string? Rule = null);

/// <summary>What the accepted rows of one table are.</summary>
/// <param name="Rows">How many there are.</param>
/// <param name="Sha256">The hash of their content (<see cref="AcceptedRowsHasher"/>), in lower-case hex.</param>
public sealed record AcceptedRowsContent(long Rows, string Sha256);

/// <summary>
/// The accepted rows of a table: its mapped rows with its decision list applied, as one stream. Validation hashes what this class gives, and
/// the load reads what this class gives.
/// </summary>
/// <remarks>Component justification (CLAUDE.md section 11): Existing: none. Extension: <see cref="MappedRowReader"/> gives every row,
/// decided or not. Cost of doing nothing: the load could read other rows than were hashed.</remarks>
public sealed class AcceptedRows(MappedRowReader rows, DecisionLists decisions)
{
    /// <summary>
    /// Streams the accepted rows of the list's table, by position. The rows are to be relied on only when the stream ends without an
    /// exception: a decision about a row that is not there shows at the place where the row would stand.
    /// </summary>
    /// <exception cref="StageRefusedException"><see cref="StageCodes.StagedRowsDiffer"/>: the mapped rows are not those of the summary.
    /// <see cref="StageCodes.DecisionsInvalid"/>: the stored list is not the stated one, or a decision fits no row.</exception>
    public async IAsyncEnumerable<AcceptedRow> ReadAsync(
        Guid batchId, MappingSummary summary, StagedDecisionList list, [EnumeratorCancellation] CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(list);

        await using var next = decisions.ReadAsync(batchId, list, ct).GetAsyncEnumerator(ct);
        var more = await next.MoveNextAsync().ConfigureAwait(false);
        await foreach (var row in rows.ReadAsync(batchId, summary, list.Table, ct).ConfigureAwait(false))
        {
            if (more && RowDecision.ComparePositions(next.Current.Position, row.Position) < 0)
            {
                throw RowDecision.Invalid();
            }

            AcceptedRow? accepted = new(row.Position, null, null, null, row.Values);
            while (more && next.Current.Position == row.Position)
            {
                accepted = accepted is null ? null : Apply(next.Current, accepted);
                more = await next.MoveNextAsync().ConfigureAwait(false);
            }

            if (accepted is not null)
            {
                yield return accepted with { SourceId = TransformValues.Text(accepted.Values.GetValueOrDefault(LandingColumns.SourceId)) };
            }
        }

        if (more)
        {
            throw RowDecision.Invalid();
        }
    }

    /// <summary>Counts and hashes the accepted rows of the list's table, and hands each to <paramref name="each"/> on the way.</summary>
    /// <exception cref="StageRefusedException">As <see cref="ReadAsync"/>.</exception>
    public async Task<AcceptedRowsContent> HashAsync(
        Guid batchId, MappingSummary summary, StagedDecisionList list, Action<AcceptedRow>? each, CancellationToken ct)
    {
        using var hasher = new AcceptedRowsHasher();
        await foreach (var row in ReadAsync(batchId, summary, list, ct).ConfigureAwait(false))
        {
            hasher.Add(row);
            each?.Invoke(row);
        }

        return hasher.Finish();
    }

    private static AcceptedRow? Apply(RowDecision decision, AcceptedRow row)
    {
        switch (decision.Action)
        {
            case RowAction.Match:
                return row with { RecordId = decision.RecordId, RowVersion = decision.RowVersion, Tie = decision.Tie, Rule = decision.Rule };
            case RowAction.Repoint or RowAction.Without:
                if (TransformValues.Text(row.Values.GetValueOrDefault(decision.Column!)) != decision.From)
                {
                    throw RowDecision.Invalid();
                }

                var values = new Dictionary<string, object?>(row.Values, StringComparer.Ordinal);
                if (decision.Action is RowAction.Without)
                {
                    values.Remove(decision.Column!);
                    return row with { Values = values };
                }

                values[decision.Column!] = decision.To;
                if (decision.By is not null)
                {
                    values[MappedRowMembers.ParentBy(decision.Column!)] = decision.By;
                }

                return row with { Values = values };
            default:
                return null;
        }
    }
}

/// <summary>
/// The hash over accepted rows, in the order given. Per row: the source id, what ties it to an existing record, that record's id and row
/// version, the dedupe rule that found it, and every member by ordinal name with its type and value; at the end the number of rows. Every text stands with its length
/// before it. A value counts as staging gives it back, so the hash is the same before and after staging.
/// </summary>
internal sealed class AcceptedRowsHasher : IDisposable
{
    private const byte RowMark = (byte)'R';
    private const byte EndMark = (byte)'E';

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    private readonly ArrayBufferWriter<byte> _row = new();
    private long _rows;

    public void Add(AcceptedRow row)
    {
        _row.ResetWrittenCount();
        Mark(RowMark);
        Text(row.SourceId);
        Text(row.RecordId is null ? "accept" : RowDecision.NameOf(row.Tie));
        Text(row.RecordId?.ToString("D"));
        Text(row.RowVersion);
        Text(row.Rule);
        Number(row.Values.Count);
        foreach (var (name, value) in row.Values.OrderBy(member => member.Key, StringComparer.Ordinal))
        {
            Text(name);
            Value(StagingRowCodec.AsStored(value));
        }

        _hash.AppendData(_row.WrittenSpan);
        _rows++;
    }

    public AcceptedRowsContent Finish()
    {
        _row.ResetWrittenCount();
        Mark(EndMark);
        Number(_rows);
        _hash.AppendData(_row.WrittenSpan);
        return new AcceptedRowsContent(_rows, Convert.ToHexStringLower(_hash.GetHashAndReset()));
    }

    public void Dispose() => _hash.Dispose();

    /// <summary>The type and the value. Every number is one type: a whole decimal comes back from staging as a whole number.</summary>
    private void Value(object? value)
    {
        switch (value)
        {
            case null: Mark((byte)'n'); break;
            case string text: Mark((byte)'s'); Text(text); break;
            case bool flag: Mark((byte)'b'); Text(TransformValues.Text(flag)); break;
            case 0m: Mark((byte)'d'); Text("0"); break;
            case long or decimal: Mark((byte)'d'); Text(TransformValues.Text(value)); break;
            case double number: Mark((byte)'d'); Text(number.ToString("R", CultureInfo.InvariantCulture)); break; // beyond what a decimal holds
            default: throw new ArgumentException($"A staged value of type {value.GetType().Name} is not supported.", nameof(value));
        }
    }

    private void Mark(byte mark) => _row.Write([mark]);

    private void Number(long number)
    {
        BinaryPrimitives.WriteInt64LittleEndian(_row.GetSpan(sizeof(long)), number);
        _row.Advance(sizeof(long));
    }

    /// <summary>The length in bytes and the text; -1 for null.</summary>
    private void Text(string? text)
    {
        if (text is null)
        {
            Number(-1);
            return;
        }

        Number(Utf8.GetByteCount(text));
        Utf8.GetBytes(text, _row);
    }
}
