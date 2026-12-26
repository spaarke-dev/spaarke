using System.Text.Json.Nodes;
using Spaarke.Rules.Model;
using Spaarke.Rules.Tests.Model;
using Spaarke.Rules.Validation;

namespace Spaarke.Rules.Tests.Validation;

/// <summary>Fixtures and the case table for the content-release checks (RV110..RV114).</summary>
internal static class ReleaseCases
{
    private const string SignalMapExample = "signal-map.valid.us-pat.json";

    /// <summary>A catalog that defines every Action type a signal map names, each declaring every fact the map extracts (as a date).</summary>
    internal static CatalogSet CatalogFor(JsonNode signalMap) => LoadCatalog(CatalogJsonFor(signalMap));

    private static string CatalogJsonFor(JsonNode signalMap)
    {
        var actions = new SortedSet<string>(StringComparer.Ordinal);
        var facts = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var entry in signalMap["entries"]!.AsArray())
        {
            actions.Add(entry!["actionTypeCode"]!.GetValue<string>());
            if (entry["facts"] is JsonArray list)
            {
                foreach (var fact in list)
                {
                    facts.Add(fact!["name"]!.GetValue<string>());
                }
            }
        }

        var actionTypes = new JsonArray();
        foreach (var code in actions)
        {
            var action = new JsonObject
            {
                ["code"] = code,
                ["label"] = "Test action",
                ["kind"] = "office",
                ["scope"] = new JsonObject { ["offices"] = new JsonArray("US"), ["ipTypes"] = new JsonArray("PATENT") },
            };
            if (facts.Count > 0)
            {
                action["facts"] = new JsonArray(facts.Select(f => (JsonNode)new JsonObject { ["name"] = f, ["type"] = "date", ["required"] = false }).ToArray());
            }

            actionTypes.Add(action);
        }

        return new JsonObject
        {
            ["schemaVersion"] = "1.0",
            ["catalogId"] = "TEST-CATALOG",
            ["assurance"] = "authored-draft",
            ["actionTypes"] = actionTypes,
            ["taskTypes"] = new JsonArray(),
        }.ToJsonString();
    }

    internal static CatalogSet LoadCatalog(string json)
    {
        var loaded = CatalogSet.Load([new CatalogSource("catalog.json", json)]);
        return loaded.Value ?? throw new InvalidOperationException("The test catalog did not load: " + string.Join("; ", loaded.Diagnostics.Select(d => d.ToString())));
    }

    internal static SignalMapDocument LoadMap(JsonNode map)
    {
        var loaded = SignalMapLoader.Load(map.ToJsonString(), "signal-map.json");
        return loaded.Value ?? throw new InvalidOperationException("The test signal map did not load: " + string.Join("; ", loaded.Diagnostics.Select(d => d.ToString())));
    }

    /// <summary>The signal map example with <paramref name="edit"/> applied, checked against a catalog that fits the unedited map.</summary>
    private static ReleaseCase Map(Action<JsonObject>? edit)
    {
        (string Catalog, JsonObject Map) Content()
        {
            var json = RuleTestContent.LoadNode(SignalMapExample).AsObject();
            var catalog = CatalogJsonFor(json);
            edit?.Invoke(json);
            return (catalog, json);
        }

        return new ReleaseCase(
            () =>
            {
                var (catalog, map) = Content();
                return ContentReleaseValidator.CheckSignalMap(LoadCatalog(catalog), LoadMap(map), "signal-map.json");
            },
            () =>
            {
                var (catalog, map) = Content();
                return [new ReleaseFile(ReleaseArtifactKinds.Catalog, catalog), new ReleaseFile(ReleaseArtifactKinds.SignalMap, map.ToJsonString())];
            });
    }

    private static Action<JsonObject> AppendCopyOfFirstEntry(string id, string? actionTypeCode, Action<JsonObject>? change = null) => root =>
    {
        var copy = root["entries"]![0]!.DeepClone().AsObject();
        copy["id"] = id;
        if (actionTypeCode is not null)
        {
            copy["actionTypeCode"] = actionTypeCode;
        }

        change?.Invoke(copy);
        root["entries"]!.AsArray().Add(copy);
    };

    /// <summary>What a case of this table checks, and the same content as the files of a release.</summary>
    private sealed record ReleaseCase(Func<RuleValidationReport> Run, Func<IReadOnlyList<ReleaseFile>> Files);

    private static ValidatorCase Fire(string code, string name, string pointer, ReleaseCase content) => new(code, true, name, pointer, content.Run, content.Files);

    private static ValidatorCase Quiet(string code, string name, ReleaseCase content) => new(code, false, name, "*", content.Run, content.Files);

    private static ReleaseCase Catalog(string json) => new(
        () => ContentReleaseValidator.CheckCatalog(LoadCatalog(json), "catalog.json"), () => [new ReleaseFile(ReleaseArtifactKinds.Catalog, json)]);

    internal static string CatalogJson(string actionCode, string taskCode) => new JsonObject
    {
        ["schemaVersion"] = "1.0",
        ["catalogId"] = "TEST-CATALOG",
        ["assurance"] = "authored-draft",
        ["actionTypes"] = new JsonArray(new JsonObject
        {
            ["code"] = actionCode,
            ["label"] = "Test action",
            ["kind"] = "filing",
            ["scope"] = new JsonObject { ["offices"] = new JsonArray("US"), ["ipTypes"] = new JsonArray("PATENT") },
        }),
        ["taskTypes"] = new JsonArray(new JsonObject
        {
            ["code"] = taskCode,
            ["label"] = "Test task",
            ["category"] = "other",
            ["completionOutcomes"] = new JsonArray(new JsonObject { ["outcome"] = "Completed" }),
        }),
    }.ToJsonString();

    internal static IReadOnlyList<ValidatorCase> Build() =>
    [
        Fire(DiagnosticCodes.SignalMapUnknownActionType, "an entry maps to an unknown Action type", "/entries/0/actionTypeCode", Map(r => r["entries"]![0]!["actionTypeCode"] = "US.PAT.NO.SUCH.ACTION")),
        Quiet(DiagnosticCodes.SignalMapUnknownActionType, "every target Action type is defined", Map(null)),
        Fire(DiagnosticCodes.SignalMapUndeclaredFact, "an entry extracts an undeclared fact", "/entries/0/facts/0/name", Map(r => r["entries"]![0]!["facts"]![0]!["name"] = "zzzNotDeclared")),
        Quiet(DiagnosticCodes.SignalMapUndeclaredFact, "every extracted fact is declared", Map(null)),
        Fire(DiagnosticCodes.SignalMapConflict, "the same signal maps to two Action types", "/entries/4", Map(AppendCopyOfFirstEntry("US-PAT-0099", "US.PAT.OA.FINAL.MAILED"))),
        Quiet(DiagnosticCodes.SignalMapConflict, "the same signal in a window that does not overlap", Map(AppendCopyOfFirstEntry("US-PAT-0099", "US.PAT.OA.FINAL.MAILED", e => e["effective"] = new JsonObject { ["from"] = "1990-01-01", ["to"] = "1999-12-31" }))),
        Quiet(DiagnosticCodes.SignalMapConflict, "the same signal for another office", Map(AppendCopyOfFirstEntry("US-PAT-0099", "US.PAT.OA.FINAL.MAILED", e => e["scope"]!["offices"] = new JsonArray("EP")))),
        Quiet(DiagnosticCodes.SignalMapConflict, "another signal value", Map(AppendCopyOfFirstEntry("US-PAT-0099", "US.PAT.OA.FINAL.MAILED", e => e["value"] = "CTNF2"))),
        Fire(DiagnosticCodes.SignalMapDuplicate, "the same signal maps to the same Action type twice", "/entries/4", Map(AppendCopyOfFirstEntry("US-PAT-0099", null))),
        Quiet(DiagnosticCodes.SignalMapDuplicate, "the same signal in the day after the first window ends", Map(r =>
        {
            r["entries"]![0]!["effective"] = new JsonObject { ["from"] = "2000-01-01", ["to"] = "2019-12-31" };
            AppendCopyOfFirstEntry("US-PAT-0099", null, e => e["effective"] = new JsonObject { ["from"] = "2020-01-01" })(r);
        })),
        Fire(DiagnosticCodes.CodeUsedAsActionAndTask, "a code that is an Action type and a Task type", "/taskTypes/0/code", Catalog(CatalogJson("PAT.SAME.CODE", "PAT.SAME.CODE"))),
        Quiet(DiagnosticCodes.CodeUsedAsActionAndTask, "an Action type and a Task type with different codes", Catalog(CatalogJson("US.PAT.ACTION.ONE", "PAT.TASK.ONE"))),
    ];
}
