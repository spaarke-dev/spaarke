using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Sprk.Onboarding.Job.Sources.Csv;

namespace Sprk.Onboarding.Job.Sources.Json;

/// <summary>One value of the file and where it stands, or why it cannot be read. The reason holds no value.</summary>
internal readonly record struct JsonItem(JsonElement Value, string Place, string? ErrorCode = null, string? Reason = null);

/// <summary>The values of a JSON Lines file or of a file that is one array, streamed.</summary>
/// <remarks>
/// A parser's message and path can hold the file's text, so only the line number is taken from it. The array is read with
/// <see cref="Utf8JsonReader"/>: <c>JsonSerializer.DeserializeAsyncEnumerable</c> drops the values it had read in the same buffer as a
/// syntax error.
/// </remarks>
internal static class JsonItems
{
    public const int MaxLineLength = CsvRecordReader.MaxRecordLength;

    // The bytes of the longest line in UTF-8, so one value of an array has the same room as one line.
    private const int MaxValueBytes = 4 * MaxLineLength;
    private const int BufferBytes = 64 * 1024;

    public static async IAsyncEnumerable<JsonItem> LinesAsync(Stream stream, [EnumeratorCancellation] CancellationToken ct)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        var lines = new LineReader(reader, MaxLineLength);
        while (await lines.ReadAsync(ct).ConfigureAwait(false) is { } line)
        {
            if (line.TooLong || !string.IsNullOrWhiteSpace(line.Text))
            {
                yield return Line(line);
            }
        }
    }

    public static async IAsyncEnumerable<JsonItem> ArrayAsync(Stream stream, [EnumeratorCancellation] CancellationToken ct)
    {
        var buffer = new byte[BufferBytes];
        var count = 0;
        var final = false;
        var atStart = true;
        var state = new JsonReaderState();
        var opened = false;
        long number = 0;
        while (true)
        {
            while (!final && count < buffer.Length)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(count), ct).ConfigureAwait(false);
                final = read == 0;
                count += read;
            }

            if (atStart && buffer.AsSpan(0, count).StartsWith(Encoding.UTF8.Preamble))
            {
                count -= Encoding.UTF8.Preamble.Length;
                buffer.AsSpan(Encoding.UTF8.Preamble.Length, count).CopyTo(buffer);
            }

            atStart = false;

            var values = new List<JsonElement>();
            var consumed = Parse(buffer.AsSpan(0, count), final, ref state, ref opened, values, out var failure);
            foreach (var value in values)
            {
                yield return new JsonItem(value, FormattableString.Invariant($"Item {++number} of the array"));
            }

            if (failure is { } failed)
            {
                yield return failed;
                yield break;
            }

            if (final)
            {
                yield break;
            }

            if (consumed == 0 && count == buffer.Length)
            {
                if (buffer.Length >= MaxValueBytes)
                {
                    yield return new JsonItem(default, "", SourceErrorCodes.JsonRestUnread, FormattableString.Invariant(
                        $"Item {number + 1} of the array is longer than {MaxValueBytes} bytes; nothing from it on was read."));
                    yield break;
                }

                Array.Resize(ref buffer, buffer.Length * 2);
                continue;
            }

            count -= consumed;
            buffer.AsSpan(consumed, count).CopyTo(buffer);
        }
    }

    private static JsonItem Line(SourceLine line)
    {
        var place = FormattableString.Invariant($"Line {line.Number}");
        if (line.TooLong)
        {
            return new JsonItem(default, place, SourceErrorCodes.RecordTooLong,
                FormattableString.Invariant($"{place}: the line is longer than {MaxLineLength} characters."));
        }

        try
        {
            using var document = JsonDocument.Parse(line.Text);
            return new JsonItem(document.RootElement.Clone(), place);
        }
        catch (JsonException)
        {
            return new JsonItem(default, place, SourceErrorCodes.JsonInvalid, $"{place}: the line is not valid JSON.");
        }
    }

    /// <summary>Takes the whole values the buffer holds and gives the number of bytes they used.</summary>
    private static int Parse(
        ReadOnlySpan<byte> data, bool final, ref JsonReaderState state, ref bool opened, List<JsonElement> values, out JsonItem? failure)
    {
        failure = null;
        var consumed = 0;
        try
        {
            var reader = new Utf8JsonReader(data, final, state);
            while (true)
            {
                var before = reader;
                if (!reader.Read())
                {
                    break;
                }

                if (!opened)
                {
                    if (reader.TokenType != JsonTokenType.StartArray)
                    {
                        failure = new JsonItem(default, "", SourceErrorCodes.JsonRestUnread, "The file is not a JSON array; nothing was read.");
                        break;
                    }

                    opened = true;
                }
                else if (reader.CurrentDepth > 0)
                {
                    var whole = reader;
                    if (!whole.TrySkip())
                    {
                        reader = before;
                        break;
                    }

                    values.Add(JsonElement.ParseValue(ref reader));
                }

                consumed = (int)reader.BytesConsumed;
                state = reader.CurrentState;
            }
        }
        catch (JsonException ex)
        {
            failure = new JsonItem(default, "", SourceErrorCodes.JsonRestUnread, FormattableString.Invariant(
                $"Line {(ex.LineNumber ?? 0) + 1}: the JSON is not valid; nothing after this point was read."));
        }

        return consumed;
    }
}
