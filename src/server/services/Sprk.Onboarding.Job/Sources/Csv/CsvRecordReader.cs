using System.Text;

namespace Sprk.Onboarding.Job.Sources.Csv;

/// <summary>One record: the line it starts on and its fields, or why it cannot be read. The reason holds no value.</summary>
internal sealed record CsvRecord(long Line, IReadOnlyList<string> Fields, string? ErrorCode = null, string? Reason = null);

/// <summary>
/// RFC 4180 records, streamed. A field in quotes may hold the delimiter, a doubled quote and line ends; a quote inside a field that
/// does not start with one is text. A blank line is no record.
/// </summary>
/// <remarks>
/// A record that cannot be read (text after a closing quote, a quote never closed, more than <see cref="MaxRecordLength"/> characters) is
/// one error, and reading goes on at the line after the one it started on. The lines taken since are kept for that, so the memory is
/// bounded by the limit.
/// </remarks>
internal sealed class CsvRecordReader(TextReader reader, char delimiter)
{
    public const int MaxRecordLength = 1024 * 1024;

    private readonly LineReader _lines = new(reader, MaxRecordLength);
    private readonly LinkedList<SourceLine> _again = new();

    public async ValueTask<CsvRecord?> ReadAsync(CancellationToken ct)
    {
        SourceLine first;
        do
        {
            if (await NextAsync(ct).ConfigureAwait(false) is not { } line)
            {
                return null;
            }

            first = line;
        }
        while (first is { TooLong: false, Text.Length: 0 });

        if (first.TooLong)
        {
            return TooLong(first.Number);
        }

        var taken = new List<SourceLine>();
        var fields = new List<string>();
        var field = new StringBuilder();
        var current = first;
        var length = first.Text.Length;
        var at = 0;
        while (true)
        {
            if (at < current.Text.Length && current.Text[at] == '"')
            {
                at++;
                while (true)
                {
                    var quote = current.Text.IndexOf('"', at);
                    if (quote < 0)
                    {
                        // The field goes on over the line's end.
                        field.Append(current.Text, at, current.Text.Length - at).Append(current.Ending);
                        if (await NextAsync(ct).ConfigureAwait(false) is not { } next)
                        {
                            return Failed(first.Number, taken, SourceErrorCodes.RecordQuoteOpen, "a quote is never closed");
                        }

                        taken.Add(next);
                        length += current.Ending.Length + next.Text.Length;
                        if (next.TooLong || length > MaxRecordLength)
                        {
                            PutBack(taken);
                            return TooLong(first.Number);
                        }

                        current = next;
                        at = 0;
                        continue;
                    }

                    field.Append(current.Text, at, quote - at);
                    if (quote + 1 < current.Text.Length && current.Text[quote + 1] == '"')
                    {
                        field.Append('"');
                        at = quote + 2;
                        continue;
                    }

                    at = quote + 1;
                    break;
                }

                if (at < current.Text.Length && current.Text[at] != delimiter)
                {
                    return Failed(first.Number, taken, SourceErrorCodes.RecordTextAfterQuote, "there is text after a closing quote");
                }
            }
            else
            {
                var end = current.Text.IndexOf(delimiter, at);
                end = end < 0 ? current.Text.Length : end;
                field.Append(current.Text, at, end - at);
                at = end;
            }

            fields.Add(field.ToString());
            field.Clear();
            if (at >= current.Text.Length)
            {
                return new CsvRecord(first.Number, fields);
            }

            at++; // the delimiter
        }
    }

    private ValueTask<SourceLine?> NextAsync(CancellationToken ct)
    {
        if (_again.First is not { } node)
        {
            return _lines.ReadAsync(ct);
        }

        _again.RemoveFirst();
        return ValueTask.FromResult<SourceLine?>(node.Value);
    }

    private void PutBack(List<SourceLine> taken)
    {
        for (var i = taken.Count - 1; i >= 0; i--)
        {
            _again.AddFirst(taken[i]);
        }
    }

    private CsvRecord Failed(long line, List<SourceLine> taken, string code, string what)
    {
        PutBack(taken);
        return Error(line, code, what);
    }

    private static CsvRecord TooLong(long line) =>
        Error(line, SourceErrorCodes.RecordTooLong, FormattableString.Invariant($"the record is longer than {MaxRecordLength} characters"));

    private static CsvRecord Error(long line, string code, string what) =>
        new(line, [], code, FormattableString.Invariant($"Line {line}: {what}."));
}
