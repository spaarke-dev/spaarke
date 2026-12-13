using System.Text.Json;
using System.Text.RegularExpressions;
using Spaarke.Rules.Migration.Normalise;

namespace Spaarke.Rules.Migration.Reports;

/// <summary>
/// The privacy guard for the draft reports (task 003 acceptance 6, ADR-015): a report may hold counts,
/// codes, labels from the controlled vocabulary and rule ids, but never free text copied from a legacy
/// row. This check reads the free-text columns of the legacy rules (notes, reference, reference link,
/// version notes) and fails when any report string equals one of them, contains a long one, or looks
/// like an email address. Findings name the report and the rule, never the text.
/// </summary>
public static partial class ReportLeakCheck
{
    /// <summary>Shorter texts ("N/A", "Final") are too common to identify a row, so only equality on longer ones counts.</summary>
    public const int MinimumEqualityLength = 12;

    /// <summary>Texts at least this long are also searched for inside report strings.</summary>
    public const int MinimumContainmentLength = 40;

    [GeneratedRegex(@"[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}")]
    private static partial Regex EmailAddress();

    /// <summary>The free-text columns of a rule, by column name.</summary>
    private static IEnumerable<(string Column, string? Text)> FreeText(LegacyRule rule)
    {
        yield return ("Notes", rule.Notes);
        yield return ("Reference", rule.Reference);
        yield return ("ReferenceLink", rule.ReferenceLink);
        yield return ("versionNotes", rule.VersionNotes);
    }

    /// <summary>
    /// Returns one finding per leak. <paramref name="vocabulary"/> are the labels and values the reports are
    /// meant to carry (outcome labels and condition values): a rule's note that merely repeats one of them,
    /// as the note of a task rule often repeats the task label, is vocabulary, not a leak.
    /// <paramref name="reports"/> are (file name, content) pairs; JSON reports are checked string by string,
    /// other reports (markdown) line by line.
    /// </summary>
    public static IReadOnlyList<string> Find(
        IEnumerable<LegacyRule> rules,
        IEnumerable<string?> vocabulary,
        IEnumerable<KeyValuePair<string, string>> reports)
    {
        var allowed = vocabulary.Select(Text.Clean).Where(v => v.Length > 0).ToHashSet(StringComparer.Ordinal);
        var known = new Dictionary<string, string>(StringComparer.Ordinal);
        var longTexts = new List<(string Text, string Source)>();
        foreach (var rule in rules)
        {
            foreach (var (column, raw) in FreeText(rule))
            {
                var cleaned = Text.Clean(raw);
                if (cleaned.Length < MinimumEqualityLength || allowed.Contains(cleaned))
                {
                    continue;
                }

                var source = $"{column} of rule {rule.Id}";
                known.TryAdd(cleaned, source);
                if (cleaned.Length >= MinimumContainmentLength)
                {
                    longTexts.Add((cleaned, source));
                }
            }
        }

        var findings = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var (name, content) in reports)
        {
            foreach (var candidate in Strings(name, content))
            {
                var cleaned = Text.Clean(candidate);
                if (known.TryGetValue(cleaned, out var source))
                {
                    findings.Add($"{name}: a string equals the {source}");
                    continue;
                }

                foreach (var (text, longSource) in longTexts)
                {
                    if (cleaned.Contains(text, StringComparison.Ordinal))
                    {
                        findings.Add($"{name}: a string contains the {longSource}");
                        break;
                    }
                }

                if (EmailAddress().IsMatch(candidate))
                {
                    findings.Add($"{name}: a string looks like an email address");
                }
            }
        }

        return findings.ToArray();
    }

    private static IEnumerable<string> Strings(string name, string content)
    {
        if (!name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var line in content.Split('\n'))
            {
                yield return line;
            }

            yield break;
        }

        using var document = JsonDocument.Parse(content);
        var stack = new Stack<JsonElement>();
        stack.Push(document.RootElement);
        while (stack.Count > 0)
        {
            var element = stack.Pop();
            switch (element.ValueKind)
            {
                case JsonValueKind.String:
                    yield return element.GetString() ?? string.Empty;
                    break;
                case JsonValueKind.Array:
                    foreach (var item in element.EnumerateArray())
                    {
                        stack.Push(item);
                    }

                    break;
                case JsonValueKind.Object:
                    foreach (var property in element.EnumerateObject())
                    {
                        yield return property.Name;
                        stack.Push(property.Value);
                    }

                    break;
            }
        }
    }
}
