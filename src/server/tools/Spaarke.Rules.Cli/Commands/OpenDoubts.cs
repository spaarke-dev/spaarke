using System.Text.Json;
using System.Text.Json.Nodes;
using Spaarke.Rules.Model;

namespace Spaarke.Rules.Cli.Commands;

/// <summary>
/// The drafts with an open question for a patent attorney (task 203b): the entries of <c>migration/phase-date-classes.json</c> in the
/// content folder that carry a <c>doubt</c>. Such a rule stops <c>assemble</c> and <c>build-bundle</c>, unless <c>--accept-doubt</c> names
/// its key; the coverage report then names it with its question. <c>--allow-uncited-drafts</c> does not touch this. Without the list
/// nobody can tell whether a migrated draft has a question, so a release with migrated drafts then stops too.
/// </summary>
internal static class OpenDoubts
{
    /// <summary>The option that takes one rule with an open doubt into the release, by its key; give it once per rule.</summary>
    public const string Option = "--accept-doubt";

    /// <summary>The list, relative to the content folder.</summary>
    public const string ListFile = "migration/phase-date-classes.json";

    /// <summary>Whether the rule came from the legacy rules or Helios. Only these can have a question on the list; a rule written new says its own gaps.</summary>
    public static bool IsMigrated(RuleDocument? rule) => rule?.Assurance is ContentAssurance.MigratedDraft or ContentAssurance.HeliosDraft;

    /// <summary>
    /// The accepted doubts of the release (rule key to question), or null when it must stop: a rule has a doubt that no option names, an
    /// option names a key that has none, or the list is missing and there are <paramref name="migratedDrafts"/>. Says why on <paramref name="stdout"/>.
    /// </summary>
    public static IReadOnlyDictionary<string, string>? Accept(string contentFolder, IEnumerable<string> ruleKeys, bool migratedDrafts, IReadOnlyList<string> accepted, TextWriter stdout)
    {
        var list = Path.Combine(contentFolder, ListFile);
        var open = new SortedDictionary<string, string>(StringComparer.Ordinal);
        if (File.Exists(list))
        {
            using var document = JsonDocument.Parse(File.ReadAllBytes(list));
            var doubts = document.RootElement.GetProperty("rules").EnumerateArray().Where(e => e.TryGetProperty("doubt", out _))
                .ToDictionary(e => e.GetProperty("ruleKey").GetString()!, e => e.GetProperty("doubt").GetString()!, StringComparer.Ordinal);
            foreach (var key in ruleKeys.Where(doubts.ContainsKey))
            {
                open[key] = doubts[key];
            }
        }
        else if (migratedDrafts)
        {
            stdout.WriteLine("The list of open questions for a patent attorney (" + ListFile + ") is missing in " + contentFolder + ", and this release has migrated drafts. Restore the list.");
            return null;
        }

        var refused = open.Keys.Except(accepted, StringComparer.Ordinal).ToArray();
        var unknown = accepted.Except(open.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        if (refused.Length > 0)
        {
            stdout.WriteLine(refused.Length + " rule(s) with an open question for a patent attorney (" + ListFile + "). Answer it, or take the rule by name with " + Option + " KEY:");
            foreach (var key in refused)
            {
                stdout.WriteLine("  " + key + ": " + open[key]);
            }
        }

        foreach (var key in unknown)
        {
            stdout.WriteLine(Option + " " + key + ": no rule of this release has that key and an open question.");
        }

        if (refused.Length + unknown.Length > 0)
        {
            return null;
        }

        if (open.Count > 0)
        {
            stdout.WriteLine("Taken with an open question, by " + Option + ": " + string.Join(", ", open.Keys) + ".");
        }

        return open;
    }

    /// <summary>
    /// Copies the list into the assembled tree, so <c>build-bundle</c> can check that tree as well: the question of an
    /// <paramref name="accepted"/> rule becomes its <c>acceptedDoubt</c>, which is not asked again; every other one stays a <c>doubt</c>.
    /// </summary>
    public static void CopyTo(string outFolder, string contentFolder, IReadOnlyDictionary<string, string> accepted)
    {
        var from = Path.Combine(contentFolder, ListFile);
        if (!File.Exists(from))
        {
            return;
        }

        var list = JsonNode.Parse(File.ReadAllBytes(from))!.AsObject();
        foreach (var entry in list["rules"]!.AsArray().Select(e => e!.AsObject()).Where(e => accepted.ContainsKey(e["ruleKey"]!.GetValue<string>())))
        {
            entry["acceptedDoubt"] = accepted[entry["ruleKey"]!.GetValue<string>()];
            entry.Remove("doubt");
        }

        var to = Path.Combine(outFolder, ListFile);
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        File.WriteAllText(to, list.ToJsonString(new JsonSerializerOptions { WriteIndented = true, NewLine = "\n" }) + "\n");
    }
}
