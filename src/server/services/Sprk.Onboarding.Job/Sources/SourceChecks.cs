using System.Collections.ObjectModel;
using Sprk.Onboarding.Job.Registry;

namespace Sprk.Onboarding.Job.Sources;

/// <summary>One file that is, or holds, source sets: its name below the location, which every message states.</summary>
internal sealed record SourcePart(string Set, SourceFile File, string FileName);

/// <summary>What an adapter reads of a location, and how many files it leaves alone because of their extension.</summary>
internal sealed record SourceParts(IReadOnlyList<SourcePart> Parts, int Skipped);

/// <summary>What the file adapters share: the options, the files and their set names, the header rule and a row that failed.</summary>
internal static class SourceChecks
{
    /// <summary>Refuses an option the adapter does not have.</summary>
    public static void Options(SourceReference source, params string[] known)
    {
        if (source.Options.Keys.Where(name => !known.Contains(name, StringComparer.Ordinal)).Order(StringComparer.Ordinal).FirstOrDefault() is { } name)
        {
            throw new SourceReadException(SourceErrorCodes.OptionUnknown, $"There is no option '{name}'.", SourceNames.Option(name));
        }
    }

    /// <summary>A <c>true</c> or <c>false</c> option.</summary>
    public static bool Flag(SourceReference source, string name, bool fallback) =>
        !source.Options.TryGetValue(name, out var text) ? fallback
        : bool.TryParse(text, out var value) ? value
        : throw new SourceReadException(SourceErrorCodes.OptionInvalid, $"The option '{name}' must be true or false.", SourceNames.Option(name));

    /// <summary>The files under the location with one of the extensions, each named after its set: the file without folder and extension.</summary>
    public static async Task<SourceParts> FilesAsync(ISourceFiles files, string location, string[] extensions, CancellationToken ct)
    {
        var listed = await files.ListAsync(location, ct).ConfigureAwait(false);
        SourcePart[] parts = [.. listed
            .Where(file => extensions.Contains(Path.GetExtension(file.Name), StringComparer.OrdinalIgnoreCase))
            .Select(file => new SourcePart(Path.GetFileNameWithoutExtension(file.Name), file, FileName(location, file)))];
        return new SourceParts(parts, listed.Count - parts.Length);
    }

    public static string FileName(string location, SourceFile file) =>
        file.Name.StartsWith(location, StringComparison.Ordinal) ? file.Name[location.Length..] : file.Name;

    /// <summary>Refuses two parts with one set name, compared without case.</summary>
    public static void UniqueSets(IEnumerable<SourcePart> parts)
    {
        var repeated = parts.GroupBy(part => part.Set, StringComparer.OrdinalIgnoreCase).FirstOrDefault(group => group.Count() > 1);
        if (repeated is not null)
        {
            throw new SourceReadException(
                SourceErrorCodes.SetRepeated,
                $"Two source sets have one name. The files: {string.Join(", ", repeated.Select(part => $"'{part.FileName}'"))}.",
                new SourceNames { Files = [.. repeated.Select(part => part.FileName).Distinct(StringComparer.Ordinal)], Sets = [.. repeated.Select(part => part.Set).Distinct(StringComparer.Ordinal)] });
        }
    }

    public static SourcePart Find(IReadOnlyList<SourcePart> parts, string sourceSet) =>
        parts.FirstOrDefault(part => string.Equals(part.Set, sourceSet, StringComparison.Ordinal))
        ?? throw UnknownSet(sourceSet);

    public static SourceReadException UnknownSet(string sourceSet) =>
        new(SourceErrorCodes.SetUnknown, $"The source has no set '{sourceSet}'.", new SourceNames { Sets = [sourceSet] });

    /// <summary>Refuses a header with a name that is empty, no text or repeated, compared without case. Nothing is repaired.</summary>
    /// <param name="columns">The names.</param>
    /// <param name="where">Where they stand, for the message.</param>
    /// <param name="names">The same as names, for the report.</param>
    public static void Header(IReadOnlyList<string> columns, string where, SourceNames names)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < columns.Count; i++)
        {
            if (string.IsNullOrWhiteSpace(columns[i]))
            {
                throw new SourceReadException(SourceErrorCodes.HeaderEmpty, $"Column {i + 1} of {where} has no name.", names with { ColumnPositions = [i + 1] });
            }

            if (!SourceText.IsText(columns[i]))
            {
                throw new SourceReadException(SourceErrorCodes.HeaderUnreadable, $"The name of column {i + 1} of {where} holds a character that is no text.",
                    names with { ColumnPositions = [i + 1] });
            }

            if (!seen.Add(columns[i]))
            {
                throw new SourceReadException(SourceErrorCodes.HeaderRepeated, $"The column name '{columns[i]}' stands twice in {where}.", names with
                {
                    ColumnPositions = [.. Enumerable.Range(1, columns.Count).Where(number => string.Equals(columns[number - 1], columns[i], StringComparison.OrdinalIgnoreCase))],
                });
            }
        }
    }

    /// <summary>The columns of a source without a header: <c>column1</c>, <c>column2</c>, ...</summary>
    public static IReadOnlyList<string> Numbered(int count) => [.. Enumerable.Range(1, count).Select(number => FormattableString.Invariant($"column{number}"))];

    public static SourceRow Failed(long rowNumber, string location, string code, string reason) =>
        new(rowNumber, ReadOnlyDictionary<string, object?>.Empty, new SourceRowError(location, code, reason));
}
