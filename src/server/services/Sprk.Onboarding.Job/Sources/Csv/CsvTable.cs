using System.Runtime.CompilerServices;
using System.Text;
using Sprk.Onboarding.Job.Registry;

namespace Sprk.Onboarding.Job.Sources.Csv;

/// <summary>How a delimited text file is read. A byte order mark wins over the encoding.</summary>
internal sealed record CsvSettings(char Delimiter, Encoding Encoding, bool Header);

/// <summary>One open delimited text file: its columns and its rows. Disposing it closes the file.</summary>
internal sealed class CsvTable : IAsyncDisposable
{
    // UTF-16, UTF-32, UTF-8 and GB 18030: they hold every character.
    private static readonly int[] UnicodeCodePages = [1200, 1201, 12000, 12001, 65001, 54936];

    private readonly StreamReader _reader;
    private readonly CsvRecordReader _records;
    private readonly string _file;
    private IReadOnlyList<string>? _columns;

    private CsvTable(Stream stream, string file, CsvSettings settings)
    {
        _reader = new StreamReader(stream, settings.Encoding, detectEncodingFromByteOrderMarks: true);
        _records = new CsvRecordReader(_reader, settings.Delimiter);
        _file = file;
    }

    /// <summary>The columns. Without a header they are known once a row has been read.</summary>
    public IReadOnlyList<string> Columns => _columns ?? [];

    /// <summary>Opens the file and reads its header.</summary>
    /// <exception cref="SourceReadException">The header cannot be read, or holds an empty or a repeated name.</exception>
    public static async Task<CsvTable> OpenAsync(ISourceFiles files, SourceFile file, string fileName, CsvSettings settings, CancellationToken ct)
    {
        var table = new CsvTable(await files.OpenReadAsync(file, ct).ConfigureAwait(false), fileName, settings);
        try
        {
            if (settings.Header)
            {
                await table.ReadHeaderAsync(ct).ConfigureAwait(false);
            }

            return table;
        }
        catch
        {
            await table.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>The columns of a file without a header: as many as its first row that can be read has fields.</summary>
    public async Task<IReadOnlyList<string>> ColumnsOfFirstRowAsync(CancellationToken ct)
    {
        await foreach (var row in RowsAsync(ct).ConfigureAwait(false))
        {
            if (row.Error is null)
            {
                break;
            }
        }

        return Columns;
    }

    public async IAsyncEnumerable<SourceRow> RowsAsync([EnumeratorCancellation] CancellationToken ct)
    {
        long number = 0;
        while (await _records.ReadAsync(ct).ConfigureAwait(false) is { } record)
        {
            ct.ThrowIfCancellationRequested();
            yield return Row(++number, record);
        }
    }

    public ValueTask DisposeAsync()
    {
        _reader.Dispose();
        return ValueTask.CompletedTask;
    }

    private async Task ReadHeaderAsync(CancellationToken ct)
    {
        if (await _records.ReadAsync(ct).ConfigureAwait(false) is not { } header)
        {
            _columns = []; // an empty file
            return;
        }

        if (header.Reason is not null || !header.Fields.All(IsText))
        {
            throw new SourceReadException(
                SourceErrorCodes.HeaderUnreadable,
                $"The header of the file '{_file}' cannot be read. {header.Reason ?? "It holds bytes that are not text in the encoding."}",
                new SourceNames { Files = [_file] });
        }

        SourceChecks.Header(header.Fields, $"the file '{_file}'", new SourceNames { Files = [_file] });
        _columns = header.Fields;
    }

    /// <summary>
    /// Whether the bytes of the field were text. The decoder of a code page gives some bytes without a character a control (U+0080 to
    /// U+009F) or a private-use character, and turns it back into the same byte, so only the character itself shows it.
    /// </summary>
    private bool IsText(string value) => SourceText.IsText(value)
        && (UnicodeCodePages.Contains(_reader.CurrentEncoding.CodePage)
            || !(value.AsSpan().ContainsAnyInRange('\u0080', '\u009F') || value.AsSpan().ContainsAnyInRange('\uE000', '\uF8FF')));

    private SourceRow Row(long number, CsvRecord record)
    {
        if (record.ErrorCode is not null)
        {
            return SourceChecks.Failed(number, _file, record.ErrorCode, record.Reason!);
        }

        if (!record.Fields.All(IsText))
        {
            return SourceChecks.Failed(number, _file, SourceErrorCodes.EncodingInvalid,
                FormattableString.Invariant($"Line {record.Line}: the row holds bytes that are not text in the encoding."));
        }

        _columns ??= SourceChecks.Numbered(record.Fields.Count);
        if (record.Fields.Count != _columns.Count)
        {
            return SourceChecks.Failed(number, _file, SourceErrorCodes.ColumnCount,
                FormattableString.Invariant($"Line {record.Line}: the row has {record.Fields.Count} columns and the file {_columns.Count}."));
        }

        var values = new Dictionary<string, object?>(_columns.Count, StringComparer.Ordinal);
        for (var i = 0; i < _columns.Count; i++)
        {
            values[_columns[i]] = record.Fields[i].Length == 0 ? null : record.Fields[i];
        }

        return new SourceRow(number, values);
    }
}
