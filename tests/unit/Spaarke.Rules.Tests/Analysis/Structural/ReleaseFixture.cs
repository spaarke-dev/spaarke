using System.Text.Json.Nodes;
using Spaarke.Rules.Analysis;
using Spaarke.Rules.Model;
using Spaarke.Rules.Tests.Model;
using Spaarke.Rules.Tests.Validation;
using Spaarke.Rules.Validation;

namespace Spaarke.Rules.Tests.Analysis.Structural;

/// <summary>
/// A small clean release for the structural checks: four rules (the valid 001 examples for a deadline family, a field derivation, a
/// watch and a cycle schedule), a catalog that defines and uses everything they name, a one-entry signal map and the IP reference
/// lists they need. The unedited fixture gives an empty report. A case edits ONE thing (a rule, the catalog or the lists) and
/// expects one check to fire; its neighbour on the other side of the boundary expects it quiet.
/// </summary>
internal sealed class ReleaseFixture
{
    internal const string DeadlineFile = "US-PAT-OA-NONFINAL.json";
    internal const string DerivationFile = "US-PAT-GRANT-FIELDS.json";
    internal const string WatchFile = "US-DES-HAGUE-REFUSAL-WINDOW.json";
    internal const string CycleFile = "US-PAT-MAINTENANCE.json";
    internal const string CatalogFile = "catalog/US-PAT.json";
    internal const string SignalMapFile = "signal-map/US-PAT.json";

    private const string TriggerAction = "US.PAT.OA.NONFINAL.MAILED";

    private readonly List<(string File, JsonObject Rule)> _extraRules = [];

    internal JsonObject Deadline { get; } = ValidatorTestSupport.Example("rule.valid.deadline-family.json");

    internal JsonObject Derivation { get; } = ValidatorTestSupport.Example("rule.valid.field-derivation.json");

    internal JsonObject Watch { get; } = ValidatorTestSupport.Example("rule.valid.watch.json");

    internal JsonObject Cycle { get; } = ValidatorTestSupport.Example("rule.valid.cycle-schedule.json");

    internal JsonObject Catalog { get; } = BaseCatalog();

    internal JsonObject SignalMap { get; } = BaseSignalMap();

    /// <summary>The IP reference lists beyond the catalogs' stage and closed-reason mirror. A kind removed from here is unchecked.</summary>
    internal Dictionary<IpReferenceKind, string[]> IpLists { get; } = new()
    {
        [IpReferenceKind.FilingType] = ["US-PAT-NS", "US-PAT-CON"],
        [IpReferenceKind.Route] = ["HAGUE_DESIGNATION", "NATIONAL"],
        [IpReferenceKind.FilingKind] = ["ORIGINAL", "CONTINUATION"],
        [IpReferenceKind.Subtype] = ["UTILITY", "PROVISIONAL"],
        [IpReferenceKind.LinkType] = ["PRIORITY", "US_PROVISIONAL_BENEFIT"],
    };

    internal RuleValidationStage Stage { get; set; } = RuleValidationStage.Load;

    internal bool OmitCatalog { get; set; }

    internal bool OmitIpLists { get; set; }

    internal bool OmitSignalMap { get; set; }

    internal AnalysisSettings? Settings { get; set; }

    /// <summary>The clean release's rules, in a fixed order.</summary>
    internal IReadOnlyList<(string File, JsonObject Rule)> Rules => [(DeadlineFile, Deadline), (DerivationFile, Derivation), (WatchFile, Watch), (CycleFile, Cycle), .. _extraRules];

    internal void AddRule(string file, JsonObject rule) => _extraRules.Add((file, rule));

    internal void AddAction(string code, string kind = "office", string[]? offices = null, string[]? ipTypes = null, string? recordsFact = null)
    {
        var action = new JsonObject
        {
            ["code"] = code,
            ["label"] = "Test action " + code,
            ["kind"] = kind,
            ["scope"] = new JsonObject { ["offices"] = ToArray(offices ?? ["US"]), ["ipTypes"] = ToArray(ipTypes ?? ["PATENT"]) },
        };
        if (recordsFact is not null)
        {
            action["recordsFact"] = recordsFact;
        }

        Catalog["actionTypes"]!.AsArray().Add(action);
    }

    /// <summary>Adds a Task type closable as Completed (and with each of <paramref name="outcomes"/>).</summary>
    internal void AddTask(string code, params (string Outcome, string? CompletionAction)[] outcomes)
    {
        var list = new JsonArray(new JsonObject { ["outcome"] = "Completed" });
        foreach (var (outcome, action) in outcomes)
        {
            var entry = new JsonObject { ["outcome"] = outcome };
            if (action is not null)
            {
                entry["completionAction"] = action;
            }

            list.Add(entry);
        }

        Catalog["taskTypes"]!.AsArray().Add(new JsonObject { ["code"] = code, ["label"] = "Test task " + code, ["category"] = "other", ["completionOutcomes"] = list });
    }

    /// <summary>The Action by which the fee of <c>PAT.MAINT.FEE</c> is not payable, once <see cref="AddNotPayable"/> gave the Task type one.</summary>
    internal const string NotPayableAction = "US.PAT.MAINT_FEE.NOT_PAYABLE";

    /// <summary>Adds the completion Action type <see cref="NotPayableAction"/> and makes it the notPayableAction of <c>PAT.MAINT.FEE</c> (task 405ad, rule 19).</summary>
    internal void AddNotPayable(string[]? offices = null)
    {
        AddAction(NotPayableAction, "completion", offices);
        Catalog["taskTypes"]!.AsArray().Single(t => t!["code"]!.GetValue<string>() == "PAT.MAINT.FEE")!["notPayableAction"] = NotPayableAction;
    }

    internal void AddSignalEntry(string id, string value, string actionTypeCode)
    {
        var entry = SignalMap["entries"]![0]!.DeepClone().AsObject();
        entry["id"] = id;
        entry["value"] = value;
        entry["actionTypeCode"] = actionTypeCode;
        SignalMap["entries"]!.AsArray().Add(entry);
    }

    /// <summary>Appends match tests (JSON objects) to the deadline rule. The rule has two tests already, so the first new one is <c>/match/tests/2</c>.</summary>
    internal void AddTests(params string[] testJson)
    {
        foreach (var json in testJson)
        {
            JsonEdit.Append(Deadline, "/match/tests", JsonEdit.Parse(json));
        }
    }

    internal AnalysisInput Build()
    {
        var rules = Rules.Select(r => new AnalysisRuleFile(r.File, RuleJson.Parse(r.Rule.ToJsonString()))).ToList();
        var map = OmitSignalMap ? null : SignalMapLoader.Load(SignalMap.ToJsonString(), SignalMapFile).Value
            ?? throw new InvalidOperationException("The fixture signal map did not load.");
        return new AnalysisInput
        {
            Rules = rules,
            Catalog = OmitCatalog ? null : LoadCatalog(Catalog),
            CatalogNames = [CatalogFile],
            SignalMaps = map is null ? null : [new AnalysisSignalMapFile(SignalMapFile, map)],
            IpReferenceCodes = OmitIpLists ? null : new IpReferenceCodes("ip-ref-2027.1", IpLists.ToDictionary(p => p.Key, p => (IReadOnlyCollection<string>)p.Value)),
            Stage = Stage,
        };
    }

    internal AnalysisReport Run() => StructuralChecks.Run(Build(), Settings);

    internal static CatalogSet LoadCatalog(JsonObject catalog)
    {
        var loaded = CatalogSet.Load([new CatalogSource(CatalogFile, catalog.ToJsonString())]);
        return loaded.Value ?? throw new InvalidOperationException("The fixture catalog did not load: " + string.Join("; ", loaded.Diagnostics.Select(d => d.ToString())));
    }

    private static JsonArray ToArray(string[] values) => new(values.Select(v => (JsonNode)JsonValue.Create(v)!).ToArray());

    private static JsonObject BaseSignalMap()
    {
        var map = RuleTestContent.LoadNode("signal-map.valid.us-pat.json").AsObject();
        var first = map["entries"]![0]!.DeepClone();
        map["entries"] = new JsonArray(first);
        return map;
    }

    private static JsonObject BaseCatalog() => JsonNode.Parse("""
        {
          "schemaVersion": "1.0",
          "catalogId": "US-PAT",
          "assurance": "authored-draft",
          "actionTypes": [
            { "code": "US.PAT.OA.NONFINAL.MAILED", "label": "Non-final Office action mailed", "kind": "office", "scope": { "offices": ["US"], "ipTypes": ["PATENT"] } },
            { "code": "US.PAT.OA.RESPONSE.FILED", "label": "Response filed", "kind": "filing", "scope": { "offices": ["US"], "ipTypes": ["PATENT"] } },
            { "code": "US.PAT.EXTENSION.FILED", "label": "Extension of time filed", "kind": "filing", "scope": { "offices": ["US"], "ipTypes": ["PATENT"] } },
            { "code": "US.PAT.ABANDONMENT.MAILED", "label": "Abandonment mailed", "kind": "office", "scope": { "offices": ["US"], "ipTypes": ["PATENT"] } },
            { "code": "US.PAT.GRANTED", "label": "Patent granted", "kind": "milestone", "scope": { "offices": ["US"], "ipTypes": ["PATENT"] }, "recordsFact": "asset.dates.grant" },
            { "code": "US.PAT.MAINT_FEE.PAID", "label": "Maintenance fee paid", "kind": "completion", "scope": { "offices": ["US"], "ipTypes": ["PATENT"] } },
            { "code": "WO.DES.IR.PUBLISHED", "label": "International registration published", "kind": "office", "scope": { "offices": ["ANY"], "ipTypes": ["DESIGN"] } },
            { "code": "WO.DES.GRANT_STATEMENT.RECEIVED", "label": "Statement of grant received", "kind": "office", "scope": { "offices": ["ANY"], "ipTypes": ["DESIGN"] } },
            { "code": "SYS.HAGUE.REFUSAL_PERIOD.LAPSED", "label": "Refusal period lapsed", "kind": "system", "scope": { "offices": ["ANY"], "ipTypes": ["DESIGN"] } }
          ],
          "taskTypes": [
            { "code": "PAT.RESP.OA", "label": "Respond to Office action", "category": "response", "completionOutcomes": [
              { "outcome": "Completed", "completionAction": "US.PAT.OA.RESPONSE.FILED" },
              { "outcome": "Extended", "completionAction": "US.PAT.EXTENSION.FILED" },
              { "outcome": "Abandoned" },
              { "outcome": "NotApplicable" } ] },
            { "code": "PAT.RESP.OA.INTERNAL", "label": "Internal target", "category": "other", "completionOutcomes": [{ "outcome": "Completed" }] },
            { "code": "PAT.REPORT.CLIENT", "label": "Report to client", "category": "report", "completionOutcomes": [{ "outcome": "Completed" }] },
            { "code": "PAT.IDS.CONSIDER", "label": "Consider IDS", "category": "review", "completionOutcomes": [{ "outcome": "Completed" }] },
            { "code": "DES.HAGUE.REFUSAL.WATCH", "label": "Hague refusal window", "category": "watch", "completionOutcomes": [{ "outcome": "Completed" }] },
            { "code": "PAT.MAINT.FEE", "label": "Pay maintenance fee", "category": "maintenance", "completionOutcomes": [{ "outcome": "Completed", "completionAction": "US.PAT.MAINT_FEE.PAID" }] }
          ],
          "referenceCodes": {
            "referenceRelease": "ip-ref-2027.1",
            "stages": [{ "code": "PENDING", "label": "Pending" }, { "code": "GRANTED", "label": "Granted" }],
            "closedReasons": [{ "code": "ABANDONED", "label": "Abandoned" }, { "code": "EXPIRED", "label": "Expired" }]
          }
        }
        """)!.AsObject();

    /// <summary>The trigger Action type of the deadline rule, for cases that point a closing Action at it.</summary>
    internal static string Trigger => TriggerAction;
}
