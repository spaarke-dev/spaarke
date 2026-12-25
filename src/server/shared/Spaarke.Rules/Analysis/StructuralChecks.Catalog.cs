using Spaarke.Rules.Model;

namespace Spaarke.Rules.Analysis;

// SA111..SA115: the codes the rules, the catalogs and the signal maps use of each other.
public static partial class StructuralChecks
{
    /// <summary>The id <see cref="SignalMapCatalogCheck"/> gives an entry whose Action type is not in the catalog.</summary>
    private const string SignalMapUnknownActionContentId = "SIGNALMAP-UNKNOWN-ACTION";

    private static void CheckCatalogCodes(RunContext context)
    {
        if (context.Catalog is not { } catalog)
        {
            return;
        }

        var usedActions = new HashSet<string>(context.RecordedActions, StringComparer.Ordinal);
        var usedTasks = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rule in context.Rules)
        {
            foreach (var use in rule.Uses.Codes)
            {
                if (use.IsAction)
                {
                    usedActions.Add(use.Code);
                    if (catalog.FindActionType(use.Code) is null)
                    {
                        context.Add(rule, UnknownActionCode, use.Pointer, "the Action type '" + use.Code + "' is not defined by any catalog of the release", use.Code);
                    }
                }
                else
                {
                    usedTasks.Add(use.Code);
                    if (catalog.FindTaskType(use.Code) is null)
                    {
                        context.Add(rule, UnknownTaskCode, use.Pointer, "the Task type '" + use.Code + "' is not defined by any catalog of the release", use.Code);
                    }
                }
            }
        }

        foreach (var map in context.Input.SignalMaps ?? [])
        {
            foreach (var entry in map.Map.Entries)
            {
                usedActions.Add(entry.ActionTypeCode);
            }
        }

        for (var d = 0; d < catalog.Documents.Count; d++)
        {
            var document = catalog.Documents[d];
            var source = context.Input.CatalogNames is { } names && d < names.Count ? names[d] : document.CatalogId;
            for (var i = 0; i < document.ActionTypes.Count; i++)
            {
                var action = document.ActionTypes[i];

                // A system Action type is raised by the engine itself (TaskMissed, RightDateReached): no rule has to name it.
                if (action.Kind != CatalogActionKind.System && !usedActions.Contains(action.Code))
                {
                    context.Add(UnusedActionType, source, string.Empty, Item("/actionTypes", i) + "/code", "the Action type '" + action.Code + "' is not used by any rule, recorded by any Task type or mapped by any signal-map entry", action.Code);
                }
            }

            for (var i = 0; i < document.TaskTypes.Count; i++)
            {
                var task = document.TaskTypes[i];
                if (!usedTasks.Contains(task.Code))
                {
                    context.Add(UnusedTaskType, source, string.Empty, Item("/taskTypes", i) + "/code", "the Task type '" + task.Code + "' is not created, closed or superseded by any rule", task.Code);
                }
            }
        }
    }

    /// <summary>SA115: re-reports <see cref="SignalMapCatalogCheck"/>'s unknown Action type, so the analysis gate does not depend on the validator having run.</summary>
    private static void CheckSignalMaps(RunContext context)
    {
        if (context.Catalog is not { } catalog)
        {
            return;
        }

        foreach (var map in context.Input.SignalMaps ?? [])
        {
            foreach (var content in SignalMapCatalogCheck.Check(map.Map, catalog, map.Source))
            {
                if (string.Equals(content.Id, SignalMapUnknownActionContentId, StringComparison.Ordinal))
                {
                    context.Add(SignalMapUnknownActionType, map.Source, string.Empty, content.Pointer, content.Message, content.Code);
                }
            }
        }
    }
}
