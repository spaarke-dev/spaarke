namespace Spaarke.Rules.Model;

/// <summary>A named catalog file's JSON text, as the caller read it.</summary>
/// <param name="Name">The file name or any label for diagnostics.</param>
/// <param name="Json">The JSON text.</param>
public readonly record struct CatalogSource(string Name, string Json);

/// <summary>
/// All catalog files of one release, loaded together: <c>catalog/GENERIC.json</c> plus every <c>catalog/{JUR}-{AREA}.json</c>.
/// Codes are unique across the whole release (design 6.7, loader check of task 102), and every Action a Task type records, by an
/// outcome or as its notPayableAction, must exist in the release. It answers "which Action type has this code" for rules, signal maps and the validator.
/// </summary>
public sealed class CatalogSet
{
    private readonly Dictionary<string, CatalogActionType> _actionTypes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CatalogTaskType> _taskTypes = new(StringComparer.Ordinal);

    private CatalogSet(IReadOnlyList<CatalogDocument> documents)
    {
        Documents = documents;
    }

    /// <summary>The catalog files, in the order given.</summary>
    public IReadOnlyList<CatalogDocument> Documents { get; }

    /// <summary>Every Action type of the release, in file order then position.</summary>
    public IEnumerable<CatalogActionType> ActionTypes => Documents.SelectMany(d => d.ActionTypes);

    /// <summary>Every Task type of the release, in file order then position.</summary>
    public IEnumerable<CatalogTaskType> TaskTypes => Documents.SelectMany(d => d.TaskTypes);

    /// <summary>The Action type with exactly this code (case-sensitive, ordinal), or null.</summary>
    public CatalogActionType? FindActionType(string? code) => code is not null && _actionTypes.TryGetValue(code, out var found) ? found : null;

    /// <summary>The Task type with exactly this code (case-sensitive, ordinal), or null.</summary>
    public CatalogTaskType? FindTaskType(string? code) => code is not null && _taskTypes.TryGetValue(code, out var found) ? found : null;

    /// <summary>Loads every catalog file and cross-checks them. Any error in any file means no set.</summary>
    public static ContentLoadResult<CatalogSet> Load(IEnumerable<CatalogSource> sources)
    {
        var diagnostics = new List<ContentDiagnostic>();
        var documents = new List<KeyValuePair<string, CatalogDocument>>();
        var failed = false;
        foreach (var source in sources)
        {
            var result = CatalogLoader.Load(source.Json, source.Name);
            diagnostics.AddRange(result.Diagnostics);
            if (result.Value is { } document)
            {
                documents.Add(new KeyValuePair<string, CatalogDocument>(source.Name, document));
            }
            else
            {
                failed = true;
            }
        }

        if (failed)
        {
            // A file that did not load may hold the codes the others refer to; cross-checking now would only add noise.
            return new ContentLoadResult<CatalogSet>(null, diagnostics);
        }

        var combined = Create(documents);
        diagnostics.AddRange(combined.Diagnostics);
        return new ContentLoadResult<CatalogSet>(combined.Value, diagnostics);
    }

    /// <summary>Cross-checks catalogs that are already loaded. The key of each pair names the file in diagnostics.</summary>
    public static ContentLoadResult<CatalogSet> Create(IReadOnlyList<KeyValuePair<string, CatalogDocument>> documents)
    {
        var set = new CatalogSet(documents.Select(d => d.Value).ToList());
        var diagnostics = new List<ContentDiagnostic>();
        var actionOrigin = new Dictionary<string, string>(StringComparer.Ordinal);
        var taskOrigin = new Dictionary<string, string>(StringComparer.Ordinal);
        var catalogOrigin = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var (source, document) in documents)
        {
            if (catalogOrigin.TryGetValue(document.CatalogId, out var firstFile))
            {
                diagnostics.Add(Error(
                    "CATALOG-DUPLICATE-ID", source, "/catalogId", "catalog id '" + document.CatalogId + "' is already used by " + Where(firstFile), document.CatalogId));
            }
            else
            {
                catalogOrigin.Add(document.CatalogId, source);
            }

            for (var i = 0; i < document.ActionTypes.Count; i++)
            {
                var action = document.ActionTypes[i];
                var pointer = "/actionTypes/" + ContentReader.Number(i) + "/code";
                if (actionOrigin.TryGetValue(action.Code, out var first))
                {
                    diagnostics.Add(Error(
                        "CATALOG-DUPLICATE-CODE", source, pointer, "Action type code '" + action.Code + "' is already defined in " + Where(first) + "; codes are unique across the release", action.Code));
                }
                else
                {
                    actionOrigin.Add(action.Code, source + "#" + pointer);
                    set._actionTypes.Add(action.Code, action);
                }
            }

            for (var i = 0; i < document.TaskTypes.Count; i++)
            {
                var task = document.TaskTypes[i];
                var pointer = "/taskTypes/" + ContentReader.Number(i) + "/code";
                if (taskOrigin.TryGetValue(task.Code, out var first))
                {
                    diagnostics.Add(Error(
                        "CATALOG-DUPLICATE-CODE", source, pointer, "Task type code '" + task.Code + "' is already defined in " + Where(first) + "; codes are unique across the release", task.Code));
                }
                else
                {
                    taskOrigin.Add(task.Code, source + "#" + pointer);
                    set._taskTypes.Add(task.Code, task);
                }
            }
        }

        // Every Action a Task type records must exist somewhere in the release (FR-07; its notPayableAction too, task 405ad). Checked after
        // all files are indexed, because a Task type in a jurisdiction catalog may record an Action defined in GENERIC.
        foreach (var (source, document) in documents)
        {
            for (var t = 0; t < document.TaskTypes.Count; t++)
            {
                var task = document.TaskTypes[t];
                for (var o = 0; o < task.CompletionOutcomes.Count; o++)
                {
                    var action = task.CompletionOutcomes[o].CompletionActionCode;
                    if (action is not null && !set._actionTypes.ContainsKey(action))
                    {
                        diagnostics.Add(Error(
                            "CATALOG-UNKNOWN-ACTION",
                            source,
                            "/taskTypes/" + ContentReader.Number(t) + "/completionOutcomes/" + ContentReader.Number(o) + "/completionAction",
                            "Task type '" + task.Code + "' records Action type '" + action + "', which no catalog of the release defines",
                            action));
                    }
                }

                if (task.NotPayableActionCode is { } notPayable && !set._actionTypes.ContainsKey(notPayable))
                {
                    diagnostics.Add(Error(
                        "CATALOG-UNKNOWN-ACTION",
                        source,
                        "/taskTypes/" + ContentReader.Number(t) + "/notPayableAction",
                        "Task type '" + task.Code + "' has the notPayableAction '" + notPayable + "', which no catalog of the release defines",
                        notPayable));
                }
            }
        }

        var failed = diagnostics.Any(d => d.Severity == ContentSeverity.Error);
        return new ContentLoadResult<CatalogSet>(failed ? null : set, diagnostics);
    }

    private static string Where(string location) => location.Length == 0 ? "another file" : location;

    private static ContentDiagnostic Error(string id, string source, string pointer, string message, string code) =>
        new(ContentSeverity.Error, id, message, source, pointer, code);
}
