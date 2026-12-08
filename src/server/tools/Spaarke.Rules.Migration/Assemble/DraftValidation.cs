using Spaarke.Rules.Model;
using Spaarke.Rules.Validation;

namespace Spaarke.Rules.Migration.Assemble;

/// <summary>
/// The repeatable schema check of the spike drafts (task 004 hand-off to task 005). Rule drafts go through the content validator of
/// the core (<see cref="RuleValidator"/>: the strict schema v1 load, then every conditional rule the model leaves to the validator);
/// signal-map drafts through <see cref="SignalMapLoader"/>. On top of schema v1 it holds the migration invariants: every draft is
/// <c>migrated-draft</c> (or <c>helios-draft</c>), never anything else, and every closure group closes in <c>Confirm</c> mode
/// (design 12.1: an inferred group is Confirm until a reviewer marks it reviewed). Errors only: warnings (for example "a migrated draft
/// without citations", which every spike draft is) are not failures at the load stage.
/// </summary>
public static class DraftValidation
{
    /// <summary>The folder (relative to the drafts root) whose files are signal maps; everything else is a rule.</summary>
    public const string SignalMapFolder = "signal-map/";

    /// <summary>Every error in the drafts, as <c>path#pointer [code] message</c>, in path order. Empty when every draft validates.</summary>
    /// <param name="drafts">Draft path (relative to the drafts root, <c>/</c>-separated) to JSON text.</param>
    public static IReadOnlyList<string> Errors(IEnumerable<KeyValuePair<string, string>> drafts)
    {
        var errors = new List<string>();
        foreach (var (path, json) in drafts.OrderBy(d => d.Key, StringComparer.Ordinal))
        {
            if (path.StartsWith(SignalMapFolder, StringComparison.Ordinal))
            {
                var loaded = SignalMapLoader.Load(json, path);
                errors.AddRange(loaded.Errors.Select(e => e.ToString()));
                if (loaded.Value is { } map && !IsDraft(map.Assurance))
                {
                    errors.Add(path + "#/assurance [migration] a migrated signal map must be migrated-draft or helios-draft");
                }

                continue;
            }

            var report = RuleValidator.Validate(json, new RuleValidationContext { Source = path });
            errors.AddRange(report.Errors.Select(e => e.ToString()));
            if (report.HasErrors || !RuleJson.TryParse(json, out var rule, out _))
            {
                continue;
            }

            if (!IsDraft(rule.Assurance))
            {
                errors.Add(path + "#/assurance [migration] a migrated rule must be migrated-draft or helios-draft");
            }

            var groups = rule.ClosureGroups ?? [];
            for (var i = 0; i < groups.Count; i++)
            {
                if (groups[i].CloseGate != ContentGate.Confirm)
                {
                    errors.Add(path + "#/closureGroups/" + i + "/closeGate [migration] a migrated closure group closes in Confirm mode until reviewed");
                }
            }
        }

        return errors;
    }

    private static bool IsDraft(ContentAssurance assurance) => assurance is ContentAssurance.MigratedDraft or ContentAssurance.HeliosDraft;
}
