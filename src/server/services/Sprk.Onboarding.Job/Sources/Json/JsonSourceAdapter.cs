using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Sprk.Onboarding.Job.Registry;

namespace Sprk.Onboarding.Job.Sources.Json;

/// <summary>
/// The <c>json</c> source: each <c>.json</c> file (one array of objects) and <c>.jsonl</c> file (one object a line) under the location is
/// one source set, named after the file (spec FR-12). No options.
/// </summary>
/// <remarks>
/// The columns are the objects' members, in order of first appearance, so the file is read once for them before its rows. A member that
/// an object lacks, a null and an empty text are null; a number or a two-option value is text (<see cref="SourceText"/>). A nested object
/// or array fails the row; nothing is flattened. The members' names follow the rule of a header: two that differ in case only refuse the
/// source.
/// </remarks>
internal sealed class JsonSourceAdapter(ISourceFiles files, ILogger<JsonSourceAdapter> logger) : ISourceAdapter
{
    private const string LinesExtension = ".jsonl";

    private static readonly string[] Extensions = [".json", LinesExtension];

    public string Name => "json";

    public async Task<SourceSchema> ReadSchemaAsync(SourceReference source, CancellationToken ct)
    {
        var parts = await PartsAsync(source, ct).ConfigureAwait(false);
        var sets = new List<SourceSet>(parts.Parts.Count);
        foreach (var part in parts.Parts)
        {
            sets.Add(new SourceSet(part.Set, await ColumnsAsync(part, ct).ConfigureAwait(false), ColumnsFromData: true));
        }

        return new SourceSchema(sets);
    }

    public async IAsyncEnumerable<SourceRow> StreamRowsAsync(
        SourceReference source, string sourceSet, [EnumeratorCancellation] CancellationToken ct)
    {
        var parts = await PartsAsync(source, ct).ConfigureAwait(false);
        var part = SourceChecks.Find(parts.Parts, sourceSet);
        var columns = await ColumnsAsync(part, ct).ConfigureAwait(false);
        long rows = 0, errors = 0;
        try
        {
            await foreach (var item in ItemsAsync(part, ct).ConfigureAwait(false))
            {
                ct.ThrowIfCancellationRequested();
                var row = Row(++rows, part.FileName, item, columns);
                errors += row.Error is null ? 0 : 1;
                yield return row;
            }
        }
        finally
        {
            logger.LogInformation(
                "Source set read. Adapter={Adapter} Rows={Rows} Errors={Errors} SkippedFiles={SkippedFiles}", Name, rows, errors, parts.Skipped);
        }
    }

    private async Task<SourceParts> PartsAsync(SourceReference source, CancellationToken ct)
    {
        SourceChecks.Options(source);
        var parts = await SourceChecks.FilesAsync(files, source.Location, Extensions, ct).ConfigureAwait(false);
        SourceChecks.UniqueSets(parts.Parts);
        return parts;
    }

    private async IAsyncEnumerable<JsonItem> ItemsAsync(SourcePart part, [EnumeratorCancellation] CancellationToken ct)
    {
        await using var stream = await files.OpenReadAsync(part.File, ct).ConfigureAwait(false);
        var items = part.File.Name.EndsWith(LinesExtension, StringComparison.OrdinalIgnoreCase)
            ? JsonItems.LinesAsync(stream, ct)
            : JsonItems.ArrayAsync(stream, ct);
        await foreach (var item in items.ConfigureAwait(false))
        {
            yield return item;
        }
    }

    private async Task<IReadOnlyList<string>> ColumnsAsync(SourcePart part, CancellationToken ct)
    {
        var columns = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        await foreach (var item in ItemsAsync(part, ct).ConfigureAwait(false))
        {
            if (item.ErrorCode is not null || item.Value.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            foreach (var member in item.Value.EnumerateObject())
            {
                if (NameOf(member) is { Length: > 0 } name && seen.Add(name))
                {
                    columns.Add(name);
                }
            }
        }

        SourceChecks.Header(columns, $"the file '{part.FileName}'", new SourceNames { Files = [part.FileName], Sets = [part.Set] });
        return columns;
    }

    private static SourceRow Row(long number, string file, JsonItem item, IReadOnlyList<string> columns)
    {
        SourceRow Failed(string code, string what) => SourceChecks.Failed(number, file, code, $"{item.Place}: {what}.");

        if (item.ErrorCode is not null)
        {
            return SourceChecks.Failed(number, file, item.ErrorCode, item.Reason!);
        }

        if (item.Value.ValueKind != JsonValueKind.Object)
        {
            return Failed(SourceErrorCodes.JsonNotObject, "the value is not an object");
        }

        var values = new Dictionary<string, object?>(columns.Count, StringComparer.Ordinal);
        foreach (var column in columns)
        {
            values[column] = null;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var member in item.Value.EnumerateObject())
        {
            if (NameOf(member) is not { } name)
            {
                return Failed(SourceErrorCodes.EncodingInvalid, "a member's name holds bytes that are not UTF-8");
            }

            if (name.Length == 0 || !seen.Add(name))
            {
                return Failed(SourceErrorCodes.JsonMemberInvalid,
                    name.Length == 0 ? "a member has no name" : $"the member '{name}' stands twice");
            }

            switch (member.Value.ValueKind)
            {
                case JsonValueKind.String:
                    if (TextOf(member.Value) is not { } text)
                    {
                        return Failed(SourceErrorCodes.EncodingInvalid, $"the member '{name}' holds bytes that are not UTF-8");
                    }

                    values[name] = text.Length == 0 ? null : text;
                    break;
                case JsonValueKind.Number:
                    if (SourceText.Number(member.Value.GetRawText()) is not { } digits)
                    {
                        return Failed(SourceErrorCodes.NumberTooLong, $"the member '{name}' holds a number with more digits than can be kept");
                    }

                    values[name] = digits;
                    break;
                case JsonValueKind.True or JsonValueKind.False:
                    values[name] = SourceText.Boolean(member.Value.ValueKind == JsonValueKind.True);
                    break;
                case JsonValueKind.Null:
                    break;
                default:
                    return Failed(SourceErrorCodes.JsonNested, $"the member '{name}' holds an object or an array");
            }
        }

        return new SourceRow(number, values);
    }

    /// <summary>The member's name, or null when it is no text.</summary>
    private static string? NameOf(JsonProperty member)
    {
        try
        {
            return SourceText.IsText(member.Name) ? member.Name : null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private static string? TextOf(JsonElement value)
    {
        try
        {
            return value.GetString() is { } text && SourceText.IsText(text) ? text : null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }
}
