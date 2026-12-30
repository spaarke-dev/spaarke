using System.Globalization;
using System.Text.Json.Nodes;
using Spaarke.Rules.Migration.Assemble;
using Spaarke.Rules.Migration.Classify;
using Spaarke.Rules.Migration.Normalise;
using Spaarke.Rules.Migration.Taxonomy;
using Spaarke.Rules.Migration.Vocabulary;
using Spaarke.Rules.Model;
using Spaarke.Rules.Validation;

namespace Spaarke.Rules.Migration.Emit;

/// <summary>Counts and review lists of one full run (ids, codes and counts only).</summary>
public sealed class FullMigrationStats
{
    public int Families { get; set; }

    public int Cycles { get; set; }

    public int Derivations { get; set; }

    public int DeferredDrafts { get; set; }

    public int SignalEntries { get; set; }

    public int SignalConflictsRemoved { get; set; }

    public int ActionTypes { get; set; }

    public int TaskTypes { get; set; }

    /// <summary>Drafts the validator rejected: removed, their rules listed as not converted (path to the first error code).</summary>
    public SortedDictionary<string, string> InvalidDrafts { get; } = new(StringComparer.Ordinal);

    /// <summary>Codes registered with two kinds or categories (first kept).</summary>
    public List<string> CodeConflicts { get; } = [];

    /// <summary>Tier and closing rules whose Task label matched blocks in several offices or none: rule id to the number of blocks.</summary>
    public SortedDictionary<long, int> ChainMatches { get; } = [];
}

/// <summary>The full migration's drafts (path under content/docketing/drafts to JSON), the per-rule ledger and the counts.</summary>
public sealed record FullMigrationOutput(
    IReadOnlyDictionary<string, string> Drafts,
    IReadOnlyList<LedgerEntry> Ledger,
    FullMigrationStats Stats,
    IReadOnlyList<string> Messages);

/// <summary>
/// FR-11 full migration (task 203): every active legacy rule of every jurisdiction, converted to the artifact its kind maps to
/// (review Q10.2) or listed with the reason it was not. Heads (ACT-TASK, IP-TASK, DOC-TASK with a due date, one-shot IP-CYCLE1)
/// become DeadlineFamily drafts; their tier rules (T-MISS, T-EXT) and closing rules (CLOSE) are merged by the legacy Task label chain;
/// an IP-CYCLE1 with a regular recurrence (T-RECUR) becomes a CycleSchedule; document rules become signal-map entries and manual
/// Actions catalog entries. The task 004 spike drafts are kept as they are: the rules they consumed are counted, not redrafted.
/// The output is a content root (<c>catalog/</c>, <c>signal-map/</c>, <c>rules/{JUR}/{AREA}/</c>) plus <c>_deferred/</c> for U-14.
/// Every draft is validated against the draft catalog; one that fails is removed and its rules are listed as not converted.
/// </summary>
public static class FullMigration
{
    public const string Statement = "Draft - not counsel-verified. Migrated by task 203 from the legacy rules listed in migratedFrom; codes are proposals and every roll is new content.";
    public const string DeferredFolder = "_deferred/";
    public const string SignalMapFolder = "signal-map/";
    public const int MaxMembers = 20;
    public const int MaxClosings = 10;

    private static readonly HashSet<string> HeadKinds = new(StringComparer.Ordinal) { "ACT-TASK", "IP-TASK", "DOC-TASK", "IP-CYCLE1" };

    public static FullMigrationOutput Run(LegacyDataSet data, IReadOnlyList<NormalisedRule> rules, IReadOnlyList<RuleAnalysis> analyses, AssemblyOutput spike)
    {
        var run = new Runner(data, rules, analyses, spike);
        return run.Execute();
    }

    private sealed class Runner(LegacyDataSet data, IReadOnlyList<NormalisedRule> rules, IReadOnlyList<RuleAnalysis> analyses, AssemblyOutput spike)
    {
        private readonly LegacyLookups _lookups = data.Lookups;
        private readonly Dictionary<long, RuleAnalysis> _analysis = analyses.ToDictionary(a => a.RuleId);
        private readonly SortedDictionary<long, LedgerEntry> _ledger = [];
        private readonly Dictionary<long, HashSet<string>> _paths = [];
        private readonly CodeRegistry _registry = new();
        private readonly List<Family> _families = [];
        private readonly SortedDictionary<string, JsonObject> _cycles = new(StringComparer.Ordinal);
        private readonly List<SignalDraft> _signals = [];
        private readonly Dictionary<(string Office, string Key), string> _documentCodes = [];
        private readonly FullMigrationStats _stats = new();
        private readonly HashSet<string> _actionNames = new(StringComparer.Ordinal);
        private readonly Dictionary<long, RuleContext> _contexts = [];

        private sealed record RuleContext(NormalisedRule Rule, RuleAnalysis Analysis, IReadOnlyList<string> Offices, IReadOnlyList<string> NonSt3, IReadOnlyList<string> IpTypes, bool U14, Translation Translation, string? LocalFiling)
        {
            /// <summary>The part of the rule a draft covers: the whole rule, or its direct filings or PCT phase rights (task 203b).</summary>
            public RulePart Part { get; init; } = RulePart.Whole;
        }

        /// <summary>One part of a legacy rule that means different dates on direct filings and on PCT phase rights (task 203b).</summary>
        /// <param name="KeySuffix">Added to the rule key.</param>
        /// <param name="Codes">The filing types the draft is limited to; null: as the legacy rule says.</param>
        /// <param name="FromEntry">True when the period counts from the phase entry although the legacy base is "Filing Date".</param>
        private sealed record RulePart(string KeySuffix, IReadOnlySet<string>? Codes, bool FromEntry)
        {
            /// <summary>True when the draft starts on the recorded phase entry, although its dates count from the filing or priority date.</summary>
            public bool StartsOnEntry { get; init; }

            /// <summary>The time limit for the entry at the part's offices, in months from the priority date, when the dates are held to it.</summary>
            public int? EntryLimit { get; init; }

            /// <summary>True for a part for direct filings that is held to <see cref="EntryLimit"/>.</summary>
            public bool Direct { get; init; }

            /// <summary>A fee of a phase right, due within the time limit for the entry, that the legacy rule itself leaves out; or null.</summary>
            public PhaseDateTaxonomy.EntryFee? Fee { get; init; }

            public static readonly RulePart Whole = new(string.Empty, null, false);
        }

        public FullMigrationOutput Execute()
        {
            foreach (var rule in rules)
            {
                foreach (var name in rule.NewActions.Select(o => Text.Key(o.Label)).Concat(LegacyRead.Tested(rule, VocabularyExtractor.ActionType, LegacyRead.EqualTo)))
                {
                    if (name.Length > 0)
                    {
                        _actionNames.Add(name);
                    }
                }
            }

            var consumed = SpikeConsumed();
            foreach (var rule in rules)
            {
                var analysis = _analysis[rule.Id];
                var offices = OfficeTaxonomy.OfficesOf(rule, _lookups);
                if (!rule.Rule.Active)
                {
                    Record(rule.Id, analysis, Dispositions.Inactive, "inactive in the legacy data", offices.Offices, false);
                    continue;
                }

                if (consumed.TryGetValue(rule.Id, out var spikePath))
                {
                    Record(rule.Id, analysis, Dispositions.Spike, spikePath, offices.Offices, false);
                    continue;
                }

                var ipTypes = LegacyRead.IpTypes(rule, _lookups);
                var u14 = IsU14(rule);
                if (ipTypes.Count == 0)
                {
                    Record(rule.Id, analysis, u14 ? Dispositions.U14Listed : Dispositions.NotConverted, u14 ? "U-14: no IP type in contract 1.2.0 (domain name or special proceeding)" : "no IP type", offices.Offices, u14);
                    continue;
                }

                if (offices.Offices.Count == 0)
                {
                    NotConverted(rule.Id, analysis, "no ST.3 office among its jurisdictions", offices.Offices, u14);
                    continue;
                }

                // The legacy local filing date means the phase entry date on PCT phase routes and the right's own filing date on
                // direct filings (R4a-1). Which one is read from the filing-type tests; the date fact never changes those tests, so a
                // first translation with the filing date gives them.
                var translation = ConditionTranslator.Translate(rule, offices.Offices, ipTypes, _actionNames, FactTaxonomy.Filing);
                var subtypeTest = SubtypeTest(rule, offices.Offices, ipTypes).Test;
                var localFiling = FactTaxonomy.LocalFilingFact(subtypeTest is null ? translation.Tests : [.. translation.Tests, subtypeTest]);
                if (localFiling != FactTaxonomy.Filing)
                {
                    translation = ConditionTranslator.Translate(rule, offices.Offices, ipTypes, _actionNames, localFiling);
                }

                _contexts[rule.Id] = new RuleContext(rule, analysis, offices.Offices, offices.NonSt3, ipTypes, u14, translation, localFiling);
            }

            ManualActions();
            Signals();
            var recurrences = Cycles();
            Heads();
            Derivations();
            Tiers();
            Closings();
            foreach (var (id, context) in _contexts.Where(c => !_ledger.ContainsKey(c.Key)))
            {
                NotConverted(id, context.Analysis, recurrences.Contains(id) ? "recurrence with no drafted first period" : "kind " + context.Analysis.Kind.Code + " is not migrated as a rule", context.Offices, context.U14);
            }

            return Render();
        }

        // ── Spike ────────────────────────────────────────────────────────────────────────────────────────────────────────────

        private Dictionary<long, string> SpikeConsumed()
        {
            var consumed = new Dictionary<long, string>();
            foreach (var (path, json) in spike.Drafts)
            {
                var document = JsonNode.Parse(json)!;
                var file = "spike/" + path;
                if (path.StartsWith(SignalMapFolder, StringComparison.Ordinal))
                {
                    _registry.RegisterSignalMap(document);
                    foreach (var entry in document["entries"] as JsonArray ?? [])
                    {
                        var value = entry!["value"]!.GetValue<string>();
                        var key = entry["signalKind"]!.GetValue<string>() == "titlePhrase" ? Text.Key(value) : value;
                        _documentCodes.TryAdd(("US", key), entry["actionTypeCode"]!.GetValue<string>());
                        foreach (var id in entry["migratedFrom"] as JsonArray ?? [])
                        {
                            consumed.TryAdd(id!.GetValue<long>(), file);
                        }
                    }

                    continue;
                }

                _registry.RegisterDraft(document);
                foreach (var id in document["migratedFrom"] as JsonArray ?? [])
                {
                    consumed.TryAdd(id!.GetValue<long>(), file);
                }
            }

            return consumed;
        }

        // ── U-14 ─────────────────────────────────────────────────────────────────────────────────────────────────────────────

        private bool IsU14(NormalisedRule rule)
        {
            var matters = rule.Rule.MatterTypeIds.Select(id => _lookups.MatterTypes.TryGetValue(id, out var name) ? Text.Key(name) : string.Empty).ToArray();
            if (matters.Any(m => m is "domain names" or "special proceeding"))
            {
                return true;
            }

            if (rule.Conditions.Any(c => c.Field == "IPRight.TLD Subtype"))
            {
                return true;
            }

            var subtypes = SubtypeNames(rule);
            return subtypes.Count > 0 && subtypes.All(s => FilingTypeTaxonomy.U14Subtypes.Contains(Text.Key(s)));
        }

        private List<string> SubtypeNames(NormalisedRule rule) =>
            rule.Rule.SubTypeIds.Select(id => _lookups.SubTypes.TryGetValue(id, out var name) ? name : "?").ToList();

        /// <summary>The filing-type test of the rule's legacy subtypes, or a failure; U-14 subtypes are left out (deferred rules).</summary>
        private (JsonObject? Test, bool Narrowed, string? Failure) SubtypeTest(NormalisedRule rule, IReadOnlyList<string> offices, IReadOnlyList<string> ipTypes)
        {
            var subtypes = SubtypeNames(rule);
            if (subtypes.Count == 0)
            {
                return (null, false, null);
            }

            var codes = new SortedSet<string>(StringComparer.Ordinal);
            var narrowed = false;
            var relevant = 0;
            foreach (var subtype in subtypes)
            {
                foreach (var office in offices)
                {
                    foreach (var ipType in ipTypes)
                    {
                        var reading = FilingTypeTaxonomy.Subtype(subtype, office, ipType);
                        if (reading.Status == FilingTypeStatus.U14)
                        {
                            narrowed = true;
                            continue;
                        }

                        relevant++;
                        if (reading.Code is { } code)
                        {
                            codes.Add(code);
                        }
                        else
                        {
                            narrowed = true;
                        }
                    }
                }
            }

            if (relevant == 0)
            {
                return (null, narrowed, null);
            }

            return codes.Count == 0
                ? (null, narrowed, "no IP filing-type code for its legacy subtypes: " + string.Join("|", subtypes.Select(Text.Key).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)) + " / " + string.Join("|", ipTypes))
                : (ConditionTranslator.In(ConditionTranslator.FilingTypeCode, codes), narrowed, null);
        }

        // ── Manual Actions → catalog ─────────────────────────────────────────────────────────────────────────────────────────

        private void ManualActions()
        {
            foreach (var context in Of(RuleKinds.ManualAction))
            {
                var names = context.Rule.NewActions.Select(o => Text.Clean(o.Label)).Where(n => n.Length > 0).Distinct(StringComparer.Ordinal).ToArray();
                if (names.Length == 0)
                {
                    NotConverted(context, "creates no named Action");
                    continue;
                }

                foreach (var name in names)
                {
                    _registry.Action(CodeTaxonomy.ActionCode(name), name, CodeTaxonomy.ManualActionKind(name), context.Offices, context.IpTypes, [context.Rule.Id]);
                }

                Converted(context, Dispositions.ActionType, CodeRegistry.CatalogFolder);
            }
        }

        // ── Document rules → signal-map entries ──────────────────────────────────────────────────────────────────────────────

        private void Signals()
        {
            foreach (var context in _contexts.Values.Where(c => c.Analysis.Artifact == ArtifactKinds.SignalMapEntry).OrderBy(c => c.Rule.Id).ToArray())
            {
                var translation = context.Translation;
                if (translation.Failure is { } failure)
                {
                    NotConverted(context, failure);
                    continue;
                }

                if (translation.Documents.Count == 0)
                {
                    NotConverted(context, "document rule with no document code or title to map");
                    continue;
                }

                var completedTask = context.Analysis.Kind != RuleKinds.DocAction;
                var names = (completedTask ? context.Rule.NewTasks : context.Rule.NewActions).Select(o => Text.Clean(o.Label)).Where(n => n.Length > 0).Distinct(StringComparer.Ordinal).ToArray();
                if (names.Length == 0)
                {
                    NotConverted(context, "document rule that creates no named Action or Task");
                    continue;
                }

                foreach (var document in translation.Documents)
                {
                    foreach (var name in names)
                    {
                        var code = CodeTaxonomy.ActionCode(name);
                        _registry.Action(code, name, "office", context.Offices, context.IpTypes, [context.Rule.Id]);
                        AddSignal(context, document, code);
                    }
                }

                Converted(context, Dispositions.Signal, SignalMapFolder);
            }
        }

        private void AddSignal(RuleContext context, DocumentSignal document, string code)
        {
            foreach (var office in context.Offices)
            {
                foreach (var group in context.IpTypes.GroupBy(t => OfficeTaxonomy.SignalSource(office, t)))
                {
                    var types = group.ToArray();
                    var mode = document.Partial ? (document.Title ? "phrase" : "prefix") : "exact";
                    var value = document.Value.Length <= 200 ? document.Value : document.Value[..200].TrimEnd();
                    _signals.Add(new SignalDraft(office, OfficeTaxonomy.Area(types[0]), group.Key, document.Title, mode, value, code, types, context.Rule.Id, context.U14));
                    if (!document.Partial)
                    {
                        _documentCodes.TryAdd((office, document.Title ? Text.Key(value) : value), code);
                    }
                }
            }
        }

        /// <summary>
        /// The trigger codes of a document test, grouped by the offices that share one: the office's mapped Action where a document
        /// rule maps the value, else a synthesised <c>ACTION.DOCUMENT_{SLUG}</c> with a new signal entry.
        /// </summary>
        private IEnumerable<(string Code, IReadOnlyList<string> Offices)> DocumentTriggers(RuleContext context, DocumentSignal document, IReadOnlyList<string> offices)
        {
            var key = document.Title ? Text.Key(document.Value) : document.Value;
            var byCode = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
            var synthesised = CodeTaxonomy.DocumentActionCode(document.Value);
            foreach (var office in offices)
            {
                var code = !document.Partial && _documentCodes.TryGetValue((office, key), out var mapped) ? mapped : synthesised;
                (byCode.TryGetValue(code, out var list) ? list : byCode[code] = []).Add(office);
            }

            foreach (var (code, list) in byCode)
            {
                if (code == synthesised)
                {
                    _registry.Action(code, "Document received: " + document.Value, "office", list, context.IpTypes, [context.Rule.Id]);
                    AddSignal(context with { Offices = list }, document, code);
                }
                else
                {
                    _registry.Action(code, code, "office", list, context.IpTypes, [context.Rule.Id]);
                }

                yield return (code, list);
            }
        }

        // ── Cycles ───────────────────────────────────────────────────────────────────────────────────────────────────────────

        /// <summary>IP-CYCLE1 rules paired with a regular recurrence become CycleSchedule drafts; returns every T-RECUR rule id seen.</summary>
        private HashSet<long> Cycles()
        {
            var recurrences = Of(RuleKinds.TRecur).ToArray();
            var seen = recurrences.Select(r => r.Rule.Id).ToHashSet();
            foreach (var context in Of(RuleKinds.IpCycle1))
            {
                if (context.Translation.Failure is not null || context.Rule.CreatedLabels.Count != 1 || context.Rule.Due is not { Amount: > 0 } due)
                {
                    continue;
                }

                var label = Text.Key(context.Rule.CreatedLabels.First());
                var chain = RecurrenceChain(context, label, recurrences);
                if (chain is null)
                {
                    continue;
                }

                if (chain.Value.Failure is { } failure)
                {
                    NotConverted(context, failure);
                    continue;
                }

                BuildCycle(context, due, label, chain.Value.Period, chain.Value.Rules, chain.Value.Gaps);
            }

            return seen;
        }

        private (Offset Period, IReadOnlyList<RuleContext> Rules, IReadOnlyList<string> Gaps, string? Failure)? RecurrenceChain(RuleContext cycle, string label, IReadOnlyList<RuleContext> recurrences)
        {
            var used = new List<RuleContext>();
            var periods = new HashSet<(char, long)>();
            var gaps = new SortedSet<string>(StringComparer.Ordinal);
            var labels = new HashSet<string>(StringComparer.Ordinal) { label };
            var current = label;
            for (var step = 0; step < 60; step++)
            {
                var partners = recurrences
                    .Where(r => !_ledger.ContainsKey(r.Rule.Id) && !used.Contains(r))
                    .Where(r => LegacyRead.Tested(r.Rule, VocabularyExtractor.TaskSubject, LegacyRead.EqualTo).Contains(current, StringComparer.Ordinal))
                    .Where(r => r.Offices.Intersect(cycle.Offices, StringComparer.Ordinal).Any() && r.IpTypes.Intersect(cycle.IpTypes, StringComparer.Ordinal).Any())
                    .ToArray();
                if (partners.Length == 0)
                {
                    break;
                }

                foreach (var partner in partners)
                {
                    if (partner.Rule.Due is not { Amount: > 0 } period || period.BaseField != LegacyRead.TaskDueDate || partner.Rule.CreatedLabels.Count != 1)
                    {
                        return step == 0 ? null : (default!, used, gaps.ToArray(), "recurrence step not dated from the previous due date");
                    }

                    if (partner.Translation.Failure is { } failure)
                    {
                        if (failure.Contains("Maximum Term", StringComparison.Ordinal))
                        {
                            gaps.Add("G6");
                        }
                        else
                        {
                            return (default!, used, gaps.ToArray(), "recurrence condition: " + failure);
                        }
                    }
                    else if (partner.Translation.Tests.Any(t => !cycle.Translation.Tests.Any(c => c.ToJsonString() == t.ToJsonString())))
                    {
                        return (default!, used, gaps.ToArray(), "recurrence tests differ from the first period's (G8)");
                    }

                    periods.Add((period.Unit, period.Amount));
                    used.Add(partner);
                }

                if (periods.Count > 1)
                {
                    return (default!, used, gaps.ToArray(), "irregular series: recurrence periods differ (G10 instalments)");
                }

                var next = partners.Select(p => Text.Key(p.Rule.CreatedLabels.First())).Distinct(StringComparer.Ordinal).ToArray();
                if (next.Length != 1 || !labels.Add(next[0]))
                {
                    break;
                }

                current = next[0];
            }

            if (used.Count == 0)
            {
                return null;
            }

            var (unit, amount) = periods.Single();
            return (new Offset(LegacyRead.TaskDueDate, unit, amount), used, gaps.ToArray(), null);
        }

        private void BuildCycle(RuleContext context, Offset due, string labelKey, Offset period, IReadOnlyList<RuleContext> recurrences, IReadOnlyList<string> extraGaps)
        {
            var rule = context.Rule;
            var translation = context.Translation;
            if (translation.TriggerActions.Count > 0 || translation.Documents.Count > 0 || translation.TaskConditions.Count > 0 || translation.SetFacts.Count == 0)
            {
                NotConverted(context, "cycle first period not triggered by an asset date");
                return;
            }

            var anchor = FactTaxonomy.Anchor(due.BaseField, context.IpTypes, context.LocalFiling);
            if (anchor is null || anchor["kind"]!.GetValue<string>() is not ("assetDate" or "firstNonEmpty"))
            {
                NotConverted(context, anchor is null && FactTaxonomy.IsLocalFiling(due.BaseField) ? FactTaxonomy.LocalFilingUndecided + ": " + due.BaseField : "cycle base is not an asset date");
                return;
            }

            var (subtypeTest, narrowed, subtypeFailure) = SubtypeTest(rule, context.Offices, context.IpTypes);
            if (subtypeFailure is not null)
            {
                NotConverted(context, subtypeFailure);
                return;
            }

            var gaps = new SortedSet<string>(translation.Gaps, StringComparer.Ordinal) { FullGaps.CycleCount, FullGaps.AssetDateTrigger, FullGaps.MilestoneProposed, FullGaps.CatalogProposed };
            gaps.UnionWith(extraGaps);
            Common(context, gaps, narrowed);
            var milestone = Milestone(context, translation.SetFacts[0], gaps);
            var tests = new List<JsonObject>(translation.Tests);
            tests.AddRange(translation.SetFacts.Skip(1).Select(f => ConditionTranslator.IsNull(f, false)));
            if (subtypeTest is not null)
            {
                tests.Add(subtypeTest);
            }

            FilingDateMayBeDeemed(context, [due.BaseField], tests, gaps);

            var label = Text.Clean(rule.CreatedLabels.First());
            var periodKind = CodeTaxonomy.PeriodKind(label);
            var taskCode = CodeTaxonomy.TaskCode(labelKey);
            var completion = CodeTaxonomy.CompletionCode(taskCode);
            var calendar = OfficeTaxonomy.CalendarOf(context.Offices);
            var from = new SortedSet<long> { rule.Id };
            from.UnionWith(recurrences.Select(r => r.Rule.Id));
            _registry.Action(completion, "Completed: " + label, "completion", context.Offices, context.IpTypes, from);
            _registry.Task(taskCode, label, CodeTaxonomy.CycleCategory(periodKind), OfficeTaxonomy.Area(context.IpTypes[0]), from, completion);

            var baseRef = new JsonObject();
            foreach (var (name, value) in anchor.Where(p => p.Key != "op"))
            {
                baseRef[name] = value!.DeepClone();
            }

            var cycle = new JsonObject
            {
                ["periodKind"] = periodKind,
                ["granularity"] = "right",
                ["base"] = baseRef,
                ["firstTermNumber"] = 1,
                ["firstPeriod"] = DraftJson.Period(due),
                ["period"] = DraftJson.Period(period),
                ["until"] = new JsonObject { ["kind"] = "count", ["count"] = 100 },
            };

            if (rule.Final is { } final && final.BaseField == due.BaseField && final.Unit == due.Unit && final.Amount > due.Amount)
            {
                cycle["grace"] = new JsonObject { ["period"] = DraftJson.Period(final.Unit, final.Amount - due.Amount), ["asTier"] = false };
            }

            cycle["endOfMonth"] = false;
            cycle["roll"] = calendar is null ? new JsonObject { ["mode"] = "none" } : new JsonObject { ["mode"] = "forward", ["calendar"] = calendar };
            cycle["dueTaskType"] = taskCode;
            cycle["class"] = "Mandatory";
            cycle["gate"] = "Auto";
            cycle["closeMode"] = "confirm";

            var folder = Folder(context.Offices);
            var area = OfficeTaxonomy.Area(context.IpTypes[0]);
            var ruleKey = folder + "-" + area + "-C" + rule.Id.ToString(CultureInfo.InvariantCulture);
            var header = Header(ruleKey, CodeTaxonomy.Label(label + " (migrated cycle, legacy rule " + rule.Id.ToString(CultureInfo.InvariantCulture) + ")"), "CycleSchedule", from, Confidence(context, gaps, calendar), gaps, new JsonObject { ["kind"] = "cycleDate" }, context.Offices, context.IpTypes, null, null, milestone, tests);
            header["cycle"] = cycle;
            header["sources"] = new JsonArray();
            var path = (context.U14 ? DeferredFolder : "rules/") + folder + "/" + area + "/" + ruleKey + ".json";
            _cycles[path] = header;
            Converted(context, Dispositions.Rule, path);
            foreach (var recurrence in recurrences)
            {
                Converted(recurrence, Dispositions.Recurrence, path);
            }
        }

        // ── Heads → DeadlineFamily ───────────────────────────────────────────────────────────────────────────────────────────

        private void Heads()
        {
            foreach (var context in _contexts.Values.Where(c => HeadKinds.Contains(c.Analysis.Kind.Code) && c.Analysis.Artifact == ArtifactKinds.Rule).OrderBy(c => c.Rule.Id).ToArray())
            {
                if (_ledger.ContainsKey(context.Rule.Id))
                {
                    continue;
                }

                if (HeadFailure(context) is { } failure)
                {
                    NotConverted(context, failure);
                }
            }
        }

        /// <summary>
        /// Drafts the block, once per part (<see cref="PhaseParts"/>, <see cref="StartParts"/>, <see cref="OfficeParts"/>); null, or why not. The parts differ in
        /// filing types, offices and dates only, so what cannot be drafted fails at the first part, before any draft exists.
        /// </summary>
        private string? HeadFailure(RuleContext context)
        {
            var parts = PhaseParts(context).SelectMany(StartParts).SelectMany(OfficeParts).ToArray();
            return parts.Length == 0 ? NoPhaseOffice : parts.Select(PartFailure).FirstOrDefault(f => f is not null);
        }

        /// <summary>
        /// The parts of a legacy rule by the date it means on a right in the national or regional phase of a PCT application (task 203b,
        /// <see cref="PhaseDateTaxonomy"/>). One part, the rule itself, unless the rule is listed there, or is dated from the local filing
        /// date and covers both phase rights (their entry) and direct filings (their own filing date).
        /// </summary>
        private IReadOnlyList<RuleContext> PhaseParts(RuleContext context)
        {
            var id = context.Rule.Id;
            var notForPhase = PhaseDateTaxonomy.NotForPhaseRights.ContainsKey(id);
            var fromEntry = PhaseDateTaxonomy.CountsFromEntry.ContainsKey(id);
            if (!notForPhase && !fromEntry && (context.LocalFiling is not null || !ReadsLocalFiling(context.Rule)))
            {
                return [context];
            }

            Translation Translated(string fact) => ConditionTranslator.Translate(context.Rule, context.Offices, context.IpTypes, _actionNames, fact);
            var tests = Translated(FactTaxonomy.Filing).Tests.ToList();
            if (SubtypeTest(context.Rule, context.Offices, context.IpTypes).Test is { } subtypes)
            {
                tests.Add(subtypes);
            }

            var admitted = FactTaxonomy.Admitted(tests, context.Offices, context.IpTypes, out var limited);
            var phase = admitted.Where(PhaseDateTaxonomy.IsPhase).ToHashSet(StringComparer.Ordinal);
            var direct = admitted.Where(c => !PhaseDateTaxonomy.IsPhase(c)).ToHashSet(StringComparer.Ordinal);
            if (notForPhase)
            {
                return direct.Count == 0 || phase.Count == 0
                    ? [context]
                    : [context with { Part = new RulePart(string.Empty, direct, false) }, .. PhaseDateTaxonomy.DueWithEntry.GetValueOrDefault(id, []).Select(EntryFeePart)];
            }

            // The legacy test that shuts a parent PCT application out is the reason the rule has no phase right: its fee draft is for these only.
            RuleContext EntryFeePart(PhaseDateTaxonomy.EntryFee fee)
            {
                var translation = Translated(FactTaxonomy.Filing);
                translation.Tests.RemoveAll(t => t["attr"]!.GetValue<string>() == ConditionTranslator.ParentOffice && t["test"]!.GetValue<string>() == "notIn");
                translation.Gaps.Remove(FullGaps.NullTolerantNotIn);
                return context with { Translation = translation, Part = new RulePart(fee.KeySuffix, phase, false) { StartsOnEntry = true, Fee = fee } };
            }

            if (phase.Count == 0 || (!fromEntry && !limited))
            {
                return [context];
            }

            // A right whose parent is a PCT application is in the phase: a rule that asks for one has no direct part.
            var parts = new List<RuleContext>();
            if (direct.Count > 0 && !FactTaxonomy.AsksForPctParent(tests))
            {
                var fact = fromEntry ? FactTaxonomy.Filing : FactTaxonomy.LocalFilingFact([ConditionTranslator.In(ConditionTranslator.FilingTypeCode, direct)]);
                if (fact is null)
                {
                    return [context];
                }

                parts.Add(context with { Translation = Translated(fact), LocalFiling = fact, Part = new RulePart(string.Empty, direct, false) });
            }

            var entry = Translated(FactTaxonomy.NationalPhaseEntry);
            if (fromEntry)
            {
                CountFromEntry(entry);
            }

            parts.Add(context with
            {
                Translation = entry,
                LocalFiling = FactTaxonomy.NationalPhaseEntry,
                Part = new RulePart(parts.Count == 0 ? string.Empty : PhaseDateTaxonomy.PhaseKeySuffix, phase, fromEntry),
            });
            return parts;
        }

        /// <summary>
        /// One draft per start (task 203b). A right in the national or regional phase records its entry when it is created, any other right
        /// its filing, and a deadline block has one trigger. So a rule that starts on the recorded filing and covers phase rights only
        /// starts on the entry instead; one that covers both becomes two drafts with the same dates.
        /// </summary>
        private IReadOnlyList<RuleContext> StartParts(RuleContext context)
        {
            var translation = context.Translation;
            if (translation.Failure is not null || translation.Documents.Count > 0 || translation.TriggerActions.Count > 0 || translation.SetFacts is not [FactTaxonomy.Filing, ..])
            {
                return [context];
            }

            var tests = translation.Tests.ToList();
            if (SubtypeTest(context.Rule, context.Offices, context.IpTypes).Test is { } subtypes)
            {
                tests.Add(subtypes);
            }

            if (context.Part.Codes is { } codes)
            {
                tests = LimitTo(codes, tests);
            }

            var admitted = FactTaxonomy.Admitted(tests, context.Offices, context.IpTypes, out var limited);
            var phase = admitted.Where(c => PhaseDateTaxonomy.IsPhase(c) && !FactTaxonomy.ShutsOut(tests, c)).ToHashSet(StringComparer.Ordinal);
            var direct = admitted.Where(c => !PhaseDateTaxonomy.IsPhase(c) && !FactTaxonomy.ShutsOut(tests, c)).ToHashSet(StringComparer.Ordinal);
            if (!limited || phase.Count == 0)
            {
                return [context];
            }

            return direct.Count == 0
                ? [context with { Part = context.Part with { StartsOnEntry = true } }]
                :
                [
                    context with { Part = new RulePart(string.Empty, direct, false) },
                    context with { Part = new RulePart(PhaseDateTaxonomy.PhaseKeySuffix, phase, false) { StartsOnEntry = true } },
                ];
        }

        private const string NoPhaseOffice = "covers PCT phase rights only, and none of its offices has a national phase";

        /// <summary>
        /// The offices of a part for phase rights only (task 203b). An office without a national phase is left out; no part is left when there is no
        /// other. A rule held to the time limit for the entry becomes one draft per limit; the offices whose own law gives the legacy period, or
        /// whose limit no date of the rule passes, keep the rule's key and dates. A part for direct filings is split only where an office counts
        /// the period from the priority date (<see cref="PhaseDateTaxonomy.NotAfterPriority"/>).
        /// </summary>
        private IReadOnlyList<RuleContext> OfficeParts(RuleContext context)
        {
            if (Folder(context.Offices) == "ANY")
            {
                return [context];
            }

            if (!PhaseRightsOnly(context))
            {
                if (!context.Offices.Any(o => PhaseDateTaxonomy.NotAfterPriority.ContainsKey((context.Rule.Id, o))))
                {
                    return [context];
                }

                context = context with { Part = context.Part with { Direct = true } };
            }

            var offices = context.Part.Direct ? context.Offices.ToArray() : context.Offices.Where(PctOffices.HasPhase).ToArray();
            var groups = offices.GroupBy(o => EntryLimit(context, o)).OrderByDescending(g => g.Key ?? int.MaxValue).ToArray();
            return groups.Select(g => AtOffices(context, g.ToArray(), g.Key, groups.Length > 1 && g.Key is { } months ? PhaseDateTaxonomy.LimitKeySuffix + months.ToString(CultureInfo.InvariantCulture) : string.Empty)).ToArray();
        }

        private bool PhaseRightsOnly(RuleContext context)
        {
            var tests = context.Translation.Tests.ToList();
            if (tests.Any(t => t["attr"]!.GetValue<string>() == ConditionTranslator.ParentOffice && t["test"]!.GetValue<string>() == "in" && t["values"]!.AsArray().All(v => v!.GetValue<string>() != "WO")))
            {
                return false; // It asks for another parent than a PCT application: the validation of a European patent, for one.
            }

            if (context.Part.StartsOnEntry || context.LocalFiling == FactTaxonomy.NationalPhaseEntry)
            {
                return true;
            }

            if (SubtypeTest(context.Rule, context.Offices, context.IpTypes).Test is { } subtypes)
            {
                tests.Add(subtypes);
            }

            var admitted = FactTaxonomy.Admitted(context.Part.Codes is { } codes ? LimitTo(codes, tests) : tests, context.Offices, context.IpTypes, out var limited);
            return limited && admitted.Count > 0 && admitted.All(PhaseDateTaxonomy.IsPhase);
        }

        /// <summary>The months from the priority date the rule's dates are held to at the office (the time limit for the entry, or the office's own period), or null.</summary>
        private static int? EntryLimit(RuleContext context, string office)
        {
            var rule = context.Rule;
            if (PhaseDateTaxonomy.NotAfterPriority.TryGetValue((rule.Id, office), out var months))
            {
                return months;
            }

            if (context.Part.Direct || !PhaseDateTaxonomy.NotAfterEntryLimit.Contains(rule.Id) || PhaseDateTaxonomy.PeriodInChapter.ContainsKey((rule.Id, office)))
            {
                return null;
            }

            var limit = PctOffices.EntryLimitMonths[office];
            return new[] { rule.Due, rule.Final }.OfType<Offset>().Select(d => Resolve(rule, d, context).Offset).All(d => d is { BaseField: FactTaxonomy.PriorityElseFiling, Unit: 'M' } && d.Amount <= limit) ? null : limit;
        }

        private RuleContext AtOffices(RuleContext context, IReadOnlyList<string> offices, int? limit, string keySuffix)
        {
            var part = context.Part with { EntryLimit = limit, KeySuffix = context.Part.KeySuffix + keySuffix };
            if (offices.Count == context.Offices.Count)
            {
                return context with { Part = part };
            }

            var translation = ConditionTranslator.Translate(context.Rule, offices, context.IpTypes, _actionNames, context.LocalFiling);
            if (part.FromEntry)
            {
                CountFromEntry(translation);
            }

            return context with { Offices = offices, Translation = translation, Part = part };
        }

        private static void CountFromEntry(Translation translation)
        {
            for (var i = 0; i < translation.SetFacts.Count; i++)
            {
                translation.SetFacts[i] = translation.SetFacts[i] == FactTaxonomy.Filing ? FactTaxonomy.NationalPhaseEntry : translation.SetFacts[i];
            }
        }

        /// <summary>
        /// The step that keeps a phase right on the earlier of two readings (<see cref="PhaseDateTaxonomy.NotAfterEntryLimit"/>,
        /// <see cref="PhaseDateTaxonomy.NotAfterDate"/>, <see cref="PhaseDateTaxonomy.NotBeforeEntry"/>), or null. When the date it reads is missing,
        /// the plan stops with a message. The time limit for the entry is different: without a priority date it counts from the filing date, and
        /// no message says so. That is right only when no priority is claimed; one that is claimed but not recorded makes the date too late.
        /// </summary>
        private static JsonObject? PhaseBound(RuleContext context, bool final)
        {
            var unknownLimit = PhaseDateTaxonomy.NoOfficeHasLimit.GetValueOrDefault(context.Rule.Id);
            if (unknownLimit == 0 && !context.Part.Direct && !context.Part.StartsOnEntry && context.LocalFiling != FactTaxonomy.NationalPhaseEntry)
            {
                return null;
            }

            if ((unknownLimit > 0 ? unknownLimit : context.Part.EntryLimit) is { } months)
            {
                return new JsonObject
                {
                    ["op"] = "earliestOf",
                    ["kind"] = "firstNonEmpty",
                    ["fact"] = FactTaxonomy.EarliestPriority,
                    ["orElse"] = FactTaxonomy.Filing,
                    ["period"] = DraftJson.Period(new Offset(null, 'M', months)),
                    ["sign"] = "plus",
                    ["whenNull"] = "cannotEvaluate",
                };
            }

            if (PhaseDateTaxonomy.NotAfterDate.TryGetValue(context.Rule.Id, out var second))
            {
                return new JsonObject
                {
                    ["op"] = "earliestOf",
                    ["kind"] = "assetDate",
                    ["fact"] = second.Fact,
                    ["period"] = DraftJson.Period(new Offset(null, second.Unit, final ? second.Final : second.Due)),
                    ["sign"] = "plus",
                    ["whenNull"] = "cannotEvaluate",
                };
            }

            return PhaseDateTaxonomy.NotBeforeEntry.Contains(context.Rule.Id)
                ? new JsonObject { ["op"] = "latestOf", ["kind"] = "assetDate", ["fact"] = FactTaxonomy.NationalPhaseEntry, ["whenNull"] = "cannotEvaluate" }
                : null;
        }

        private static bool ReadsLocalFiling(NormalisedRule rule) =>
            rule.Conditions.Any(c => FactTaxonomy.IsLocalFiling(c.Field))
            || FactTaxonomy.IsLocalFiling(rule.Due?.BaseField) || FactTaxonomy.IsLocalFiling(rule.Final?.BaseField) || FactTaxonomy.IsLocalFiling(rule.Base?.BaseField);

        /// <summary>The tests with every filing-type list cut to the part's filing types (equal lists once).</summary>
        private static List<JsonObject> LimitTo(IReadOnlySet<string> codes, IEnumerable<JsonObject> tests)
        {
            var result = new List<JsonObject>();
            foreach (var test in tests)
            {
                var filingType = test["attr"]!.GetValue<string>() == ConditionTranslator.FilingTypeCode && test["test"]!.GetValue<string>() == "in";
                var limited = filingType ? ConditionTranslator.In(ConditionTranslator.FilingTypeCode, test["values"]!.AsArray().Select(v => v!.GetValue<string>()).Where(codes.Contains)) : test;
                if (!result.Any(t => JsonNode.DeepEquals(t, limited)))
                {
                    result.Add(limited);
                }
            }

            if (!result.Any(t => t["attr"]!.GetValue<string>() == ConditionTranslator.FilingTypeCode && t["test"]!.GetValue<string>() == "in"))
            {
                result.Add(ConditionTranslator.In(ConditionTranslator.FilingTypeCode, codes));
            }

            return result;
        }

        private string? PartFailure(RuleContext context)
        {
            var rule = context.Rule;
            var translation = context.Translation;
            if (translation.Failure is { } failure)
            {
                return failure;
            }

            if (translation.TaskConditions.Count > 0)
            {
                return "head rule tests a Task";
            }

            if (rule.CreatedLabels.Count != 1)
            {
                return "creates " + rule.CreatedLabels.Count.ToString(CultureInfo.InvariantCulture) + " Task labels; one is drafted per block";
            }

            if (rule.Due is not { } due)
            {
                return "no due date offset";
            }

            var (dueAnchor, dueOffset, dueFailure) = Resolve(rule, due, context);
            if (dueFailure is not null)
            {
                return dueFailure;
            }

            var (subtypeTest, narrowed, subtypeFailure) = SubtypeTest(rule, context.Offices, context.IpTypes);
            if (subtypeFailure is not null)
            {
                return subtypeFailure;
            }

            var gaps = new SortedSet<string>(translation.Gaps, StringComparer.Ordinal) { FullGaps.CatalogProposed };
            Common(context, gaps, narrowed);
            var tests = new List<JsonObject>(translation.Tests);
            if (subtypeTest is not null)
            {
                tests.Add(subtypeTest);
            }

            if (context.Part.Codes is { } partCodes)
            {
                tests = LimitTo(partCodes, tests);
            }

            // Here and not in the translation: the chains of a series compare the translated tests of rules with other offices.
            if (Folder(context.Offices) != "ANY" && FilingTypeTaxonomy.FilesOnRegionalRoute(context.Offices, context.IpTypes))
            {
                var national = ConditionTranslator.In(ConditionTranslator.RouteCode, ["NATIONAL"]);
                tests = tests.ConvertAll(t => JsonNode.DeepEquals(t, national) ? ConditionTranslator.In(ConditionTranslator.RouteCode, ["NATIONAL", "REGIONAL"]) : t);
            }

            // The trigger: Action types, document signals, or the first asset date that must be set (a milestone).
            var triggers = new List<(string Code, IReadOnlyList<string> Offices)>();
            JsonObject governing;
            if (translation.Documents.Count > 0)
            {
                if (context.Analysis.Kind != RuleKinds.DocTask || translation.TriggerActions.Count > 0)
                {
                    return "document test outside a document rule";
                }

                foreach (var document in translation.Documents)
                {
                    triggers.AddRange(DocumentTriggers(context, document, context.Offices));
                }

                tests.AddRange(translation.SetFacts.Select(f => ConditionTranslator.IsNull(f, false)));
                governing = new JsonObject { ["kind"] = "actionBaseDate" };
            }
            else if (translation.TriggerActions.Count > 0)
            {
                foreach (var name in translation.TriggerActions)
                {
                    var code = CodeTaxonomy.ActionCode(name);
                    _registry.Action(code, name, "office", context.Offices, context.IpTypes, [rule.Id]);
                    triggers.Add((code, context.Offices));
                }

                tests.AddRange(translation.SetFacts.Select(f => ConditionTranslator.IsNull(f, false)));
                governing = new JsonObject { ["kind"] = "actionBaseDate" };
            }
            else if (translation.SetFacts.Count > 0)
            {
                var fact = translation.SetFacts[0];
                triggers.Add((Milestone(context, context.Part.StartsOnEntry ? FactTaxonomy.NationalPhaseEntry : fact, gaps), context.Offices));
                tests.AddRange(translation.SetFacts.Skip(1).Select(f => ConditionTranslator.IsNull(f, false)));
                gaps.Add(FullGaps.AssetDateTrigger);
                gaps.Add(FullGaps.MilestoneProposed);
                governing = new JsonObject { ["kind"] = "assetDate", ["fact"] = fact };
            }
            else
            {
                return "no trigger: no Action type, document or asset date to start the block";
            }

            if (triggers.Select(t => t.Code).Distinct(StringComparer.Ordinal).Count() > 1)
            {
                gaps.Add(FullGaps.TriggerSplit);
            }

            // The legacy label stays the key of its tiers and closings, whatever the Task is called; a fee with its own label has none.
            var legacyLabel = context.Part.Fee?.Label ?? Text.Clean(rule.CreatedLabels.First());
            var labelKey = Text.Key(legacyLabel);
            var label = PhaseDateTaxonomy.PeriodInNotice.GetValueOrDefault(rule.Id) ?? PhaseDateTaxonomy.CorrectedLabels.GetValueOrDefault(rule.Id) ?? legacyLabel;
            var taskCode = CodeTaxonomy.TaskCode(Text.Key(label));
            _registry.Task(taskCode, label, CodeTaxonomy.TaskCategory(label), OfficeTaxonomy.Area(context.IpTypes[0]), [rule.Id]);
            var headClass = rule.Rule.IsStatutory == false ? "Recommended" : "Mandatory";
            if (headClass == "Recommended")
            {
                gaps.Add(FullGaps.NotStatutory);
            }

            // The final due date: a terminal bar member, unless it equals the due date (the head is then terminal).
            (JsonObject Anchor, Offset Offset)? bar = null;
            var baseFields = new List<string?> { dueOffset!.BaseField };
            if (rule.Final is { } final)
            {
                var (finalAnchor, finalOffset, finalFailure) = Resolve(rule, final, context);
                if (finalFailure is not null)
                {
                    return "final due date: " + finalFailure;
                }

                baseFields.Add(finalOffset!.BaseField);

                var same = finalAnchor!.ToJsonString() == dueAnchor!.ToJsonString();
                if (!(same && finalOffset!.Unit == dueOffset!.Unit && finalOffset.Amount == dueOffset.Amount))
                {
                    if (same && finalOffset!.Unit == dueOffset!.Unit && finalOffset.Amount < dueOffset.Amount)
                    {
                        gaps.Add(FullGaps.FinalBeforeDue);
                    }
                    else if (!(context.Part.EntryLimit is { } limit && dueOffset!.BaseField == FactTaxonomy.PriorityElseFiling && dueOffset.Unit == 'M' && dueOffset.Amount >= limit))
                    {
                        // A due date that always reaches the time limit for the entry leaves no later final date.
                        bar = (finalAnchor!, finalOffset!);
                    }
                }
            }

            if (context.Part.Fee is not null)
            {
                gaps.Add(FullGaps.EntryFeeAdded);
            }

            if (PhaseDateTaxonomy.PeriodInNotice.ContainsKey(rule.Id))
            {
                gaps.Add(FullGaps.PeriodOnAction);
            }

            if (context.Part.FromEntry)
            {
                gaps.Add(FullGaps.CountsFromPhaseEntry);
            }
            else
            {
                FilingDateMayBeDeemed(context, baseFields, tests, gaps);
            }

            var bound = PhaseBound(context, final: false);
            if (bound is not null)
            {
                gaps.Add(FullGaps.EarlierReading);
            }

            // The final date is the head's Task again, unless the table names the Task it really is.
            var (barTaskCode, barLabelKey) = (taskCode, labelKey + " (final)");
            if (bar is not null && PhaseDateTaxonomy.FinalDateLabels.TryGetValue(rule.Id, out var finalLabel))
            {
                (barTaskCode, barLabelKey) = (CodeTaxonomy.TaskCode(Text.Key(finalLabel)), Text.Key(finalLabel));
                _registry.Task(barTaskCode, finalLabel, CodeTaxonomy.TaskCategory(finalLabel), OfficeTaxonomy.Area(context.IpTypes[0]), [rule.Id]);
            }

            var split = triggers.Count > 1;
            for (var i = 0; i < triggers.Count; i++)
            {
                var (trigger, offices) = triggers[i];
                var folder = Folder(offices);
                var area = OfficeTaxonomy.Area(context.IpTypes[0]);
                var key = folder + "-" + area + "-L" + rule.Id.ToString(CultureInfo.InvariantCulture) + context.Part.KeySuffix + (split ? "-T" + (i + 1).ToString(CultureInfo.InvariantCulture) : string.Empty);
                var familyGaps = new SortedSet<string>(gaps, StringComparer.Ordinal);
                if (offices.Count != context.Offices.Count)
                {
                    familyGaps.UnionWith(OfficeGaps(offices));
                }

                var family = new Family
                {
                    RuleKey = key,
                    Folder = folder,
                    Area = area,
                    Deferred = context.U14,
                    Head = rule,
                    Offices = offices,
                    IpTypes = context.IpTypes,
                    Trigger = trigger,
                    GoverningDate = governing,
                    Tests = tests,
                    EffectiveFrom = translation.EffectiveFrom is { } effectiveFrom ? ConditionTranslator.Iso(effectiveFrom) : null,
                    EffectiveTo = translation.EffectiveTo is { } effectiveTo ? ConditionTranslator.Iso(effectiveTo) : null,
                    Calendar = OfficeTaxonomy.CalendarOf(offices),
                    Title = CodeTaxonomy.Label(label + " (migrated legacy rule " + rule.Id.ToString(CultureInfo.InvariantCulture) + (context.Part.KeySuffix.Length > 0 && !context.Part.Direct ? ", PCT phase" : string.Empty) + ")"),
                };
                family.Gaps.UnionWith(familyGaps);
                family.From.Add(rule.Id);
                family.LowConfidence = Confidence(context, familyGaps, family.Calendar) == "low";
                family.Members.Add(new FamilyMember
                {
                    Key = "due",
                    TaskCode = taskCode,
                    LabelKey = labelKey,
                    Class = headClass,
                    Activation = new JsonObject { ["on"] = "trigger" },
                    Anchor = dueAnchor!,
                    Offset = dueOffset!,
                    Bound = bound,
                    Terminal = bar is null,
                    FinalDue = bar is null ? null : "bar",
                });
                if (bar is { } b)
                {
                    family.Members.Add(new FamilyMember
                    {
                        Key = "bar",
                        TaskCode = barTaskCode,
                        LabelKey = barLabelKey,
                        Class = "Mandatory",
                        Activation = new JsonObject { ["on"] = "trigger" },
                        Anchor = b.Anchor,
                        Offset = b.Offset,
                        Bound = PhaseBound(context, final: true),
                        Terminal = true,
                    });
                    family.BarKey = "bar";
                }

                _families.Add(family);
                Converted(context, context.U14 ? Dispositions.Deferred : Dispositions.Rule, family.Path);
            }

            return null;
        }

        /// <summary>The anchor and the single offset of a due or final date: a "Task base date" base is resolved through the rule's base offset.</summary>
        private static (JsonObject? Anchor, Offset? Offset, string? Failure) Resolve(NormalisedRule rule, Offset offset, RuleContext context)
        {
            // Due and final date are the same here, so the block has one Task: the day of the notice, or the time limit for the entry.
            if (PhaseDateTaxonomy.PeriodInNotice.ContainsKey(rule.Id))
            {
                return (new JsonObject { ["op"] = "anchor", ["kind"] = "actionBaseDate" }, new Offset(LegacyRead.ActionDate, 'D', 0), null);
            }

            if (context.Part.Fee is not null)
            {
                return (FactTaxonomy.Anchor(FactTaxonomy.PriorityElseFiling, context.IpTypes, null), new Offset(FactTaxonomy.PriorityElseFiling, 'M', context.Offices.Min(o => PctOffices.EntryLimitMonths[o])), null);
            }

            var baseField = offset.BaseField;
            var amount = offset.Amount;
            if (baseField == LegacyRead.TaskBaseDate && rule.Base is { } moved && moved.BaseField != LegacyRead.TaskBaseDate)
            {
                if (moved.Amount != 0 && moved.Unit != offset.Unit)
                {
                    return (null, null, "base date moved in another unit than the due date");
                }

                baseField = moved.BaseField;
                amount += moved.Amount;
            }

            if (context.Part.FromEntry && baseField == FactTaxonomy.LegacyFilingDate)
            {
                return (new JsonObject { ["op"] = "anchor", ["kind"] = "assetDate", ["fact"] = FactTaxonomy.NationalPhaseEntry }, new Offset(baseField, offset.Unit, amount), null);
            }

            var anchor = FactTaxonomy.Anchor(baseField, context.IpTypes, context.LocalFiling);
            return anchor is null
                ? (null, null, FactTaxonomy.IsLocalFiling(baseField) ? FactTaxonomy.LocalFilingUndecided + ": " + baseField : "dated from an unsupported base: " + (baseField ?? "none"))
                : (anchor, new Offset(baseField, offset.Unit, amount), null);
        }

        /// <summary>The milestone Action type recording an asset date fact, registered for the rule's scope.</summary>
        private string Milestone(RuleContext context, string fact, ISet<string> gaps)
        {
            var milestone = FactTaxonomy.Milestones[fact];
            if (!FactTaxonomy.ContractFacts.Contains(fact))
            {
                gaps.Add(FullGaps.FactProposed);
            }

            _registry.Action(milestone.Code, milestone.Label, "milestone", context.Offices, context.IpTypes, [context.Rule.Id], fact);
            return milestone.Code;
        }

        // ── IP-DERIVE → FieldDerivation ──────────────────────────────────────────────────────────────────────────────────────

        /// <summary>The legacy IPRight fields a derivation may write, to their asset facts (review Q1: 62 of 77 set the standard expiration date).</summary>
        private static readonly Dictionary<string, string> DerivedFields = new(StringComparer.Ordinal)
        {
            ["IPRight.Standard Expiration Date"] = FactTaxonomy.Expiry,
        };

        private void Derivations()
        {
            foreach (var context in Of(RuleKinds.IpDerive))
            {
                if (DerivationFailure(context) is { } failure)
                {
                    NotConverted(context, failure);
                }
            }
        }

        /// <summary>
        /// One FieldDerivation per trigger (review Q10.2): Confirm-gated <c>UpdateField</c> date outcomes, never rolled (a legal date
        /// such as an expiry falls where the term ends). The written fact is a proposal (MG-04).
        /// </summary>
        private string? DerivationFailure(RuleContext context)
        {
            var rule = context.Rule;
            var translation = context.Translation;
            if (translation.Failure is { } failure)
            {
                return failure;
            }

            if (translation.TaskConditions.Count > 0 || translation.Documents.Count > 0)
            {
                return "field derivation tests a Task or a document";
            }

            var outcomes = new JsonArray();
            var baseFields = new List<string?>();
            for (var i = 0; i < rule.IpUpdates.Count; i++)
            {
                var field = _lookups.FieldName(rule.IpUpdates[i].FieldId);
                if (!DerivedFields.TryGetValue(field, out var fact))
                {
                    return "derives a field with no asset fact: " + field;
                }

                if (rule.IpUpdateOffsets[i] is not { } offset)
                {
                    return "derived value is not a date offset";
                }

                var anchor = FactTaxonomy.Anchor(offset.BaseField, context.IpTypes, context.LocalFiling);
                if (anchor is null)
                {
                    return FactTaxonomy.IsLocalFiling(offset.BaseField) ? FactTaxonomy.LocalFilingUndecided + ": " + offset.BaseField : "derived date from an unsupported base: " + (offset.BaseField ?? "none");
                }

                baseFields.Add(offset.BaseField);
                var formula = new JsonArray { anchor };
                if (DraftJson.Period(offset) is { } period)
                {
                    formula.Add(new JsonObject { ["op"] = offset.Amount < 0 ? "minus" : "plus", ["period"] = period });
                }

                formula.Add(new JsonObject { ["op"] = "roll", ["mode"] = "none" });
                outcomes.Add(new JsonObject { ["type"] = "UpdateField", ["gate"] = "Confirm", ["field"] = fact, ["valueKind"] = "date", ["formula"] = formula });
            }

            if (outcomes.Count == 0)
            {
                return "derives no field";
            }

            var (subtypeTest, narrowed, subtypeFailure) = SubtypeTest(rule, context.Offices, context.IpTypes);
            if (subtypeFailure is not null)
            {
                return subtypeFailure;
            }

            var gaps = new SortedSet<string>(translation.Gaps, StringComparer.Ordinal) { FullGaps.CatalogProposed, FullGaps.FactProposed };
            Common(context, gaps, narrowed);
            var tests = new List<JsonObject>(translation.Tests);
            if (subtypeTest is not null)
            {
                tests.Add(subtypeTest);
            }

            FilingDateMayBeDeemed(context, baseFields, tests, gaps);
            var triggers = new List<string>();
            JsonObject governing;
            if (translation.TriggerActions.Count > 0)
            {
                foreach (var name in translation.TriggerActions)
                {
                    var code = CodeTaxonomy.ActionCode(name);
                    _registry.Action(code, name, "office", context.Offices, context.IpTypes, [rule.Id]);
                    triggers.Add(code);
                }

                tests.AddRange(translation.SetFacts.Select(f => ConditionTranslator.IsNull(f, false)));
                governing = new JsonObject { ["kind"] = "actionBaseDate" };
            }
            else if (translation.SetFacts.Count > 0)
            {
                var fact = translation.SetFacts[0];
                triggers.Add(Milestone(context, fact, gaps));
                tests.AddRange(translation.SetFacts.Skip(1).Select(f => ConditionTranslator.IsNull(f, false)));
                gaps.Add(FullGaps.AssetDateTrigger);
                gaps.Add(FullGaps.MilestoneProposed);
                governing = new JsonObject { ["kind"] = "assetDate", ["fact"] = fact };
            }
            else
            {
                return "no trigger: no Action type or asset date to start the derivation";
            }

            if (triggers.Count > 1)
            {
                gaps.Add(FullGaps.TriggerSplit);
            }

            var folder = Folder(context.Offices);
            var area = OfficeTaxonomy.Area(context.IpTypes[0]);
            for (var i = 0; i < triggers.Count; i++)
            {
                var ruleKey = folder + "-" + area + "-D" + rule.Id.ToString(CultureInfo.InvariantCulture) + (triggers.Count > 1 ? "-T" + (i + 1).ToString(CultureInfo.InvariantCulture) : string.Empty);
                var title = CodeTaxonomy.Label("Derived asset date (migrated legacy rule " + rule.Id.ToString(CultureInfo.InvariantCulture) + ")");
                var effectiveFrom = translation.EffectiveFrom is { } from ? ConditionTranslator.Iso(from) : null;
                var effectiveTo = translation.EffectiveTo is { } to ? ConditionTranslator.Iso(to) : null;
                var header = Header(ruleKey, title, "FieldDerivation", [rule.Id], "low", gaps, governing, context.Offices, context.IpTypes, effectiveFrom, effectiveTo, triggers[i], tests);
                header["hitPolicy"] = "Collect";
                header["outcomes"] = outcomes.DeepClone();
                header["sources"] = new JsonArray();
                var path = (context.U14 ? DeferredFolder : "rules/") + folder + "/" + area + "/" + ruleKey + ".json";
                _cycles[path] = header;
                Converted(context, Dispositions.Rule, path);
            }

            return null;
        }

        // ── Tiers ────────────────────────────────────────────────────────────────────────────────────────────────────────────

        private void Tiers()
        {
            var tiers = Of(RuleKinds.TMiss).Concat(Of(RuleKinds.TExt)).OrderBy(t => t.Rule.Id).ToList();
            var pending = new List<RuleContext>();
            foreach (var tier in tiers)
            {
                if (TierFailure(tier) is { } failure)
                {
                    NotConverted(tier, failure);
                }
                else
                {
                    pending.Add(tier);
                }
            }

            for (var pass = 0; pass < 30 && pending.Count > 0; pass++)
            {
                var merged = pending.Where(MergeTier).ToList();
                if (merged.Count == 0)
                {
                    break;
                }

                pending.RemoveAll(merged.Contains);
            }

            foreach (var tier in pending)
            {
                _stats.ChainMatches[tier.Rule.Id] = 0;
                NotConverted(tier, "its Task label is created by no drafted block in its offices");
            }
        }

        private string? TierFailure(RuleContext tier)
        {
            var translation = tier.Translation;
            if (translation.Failure is { } failure)
            {
                return failure;
            }

            if (translation.Tests.Count > 0 || translation.TriggerActions.Count > 0 || translation.Documents.Count > 0 || translation.SetFacts.Count > 0 || translation.EffectiveFrom is not null || translation.EffectiveTo is not null)
            {
                return "tier has conditions beyond its Task chain";
            }

            if (translation.TaskConditions.Any(c => c.Field is not (VocabularyExtractor.TaskSubject or VocabularyExtractor.TaskStatus or LegacyRead.TaskDueDate or LegacyRead.TaskBaseDate or LegacyRead.TaskCompletionDate)))
            {
                return "tier tests a Task field other than subject, status and dates";
            }

            var subjects = LegacyRead.Tested(tier.Rule, VocabularyExtractor.TaskSubject, LegacyRead.EqualTo).Distinct(StringComparer.Ordinal).ToArray();
            if (subjects.Length != 1)
            {
                return "tier tests " + subjects.Length.ToString(CultureInfo.InvariantCulture) + " Task subjects; one is expected";
            }

            if (tier.Rule.NewTasks.Count == 0)
            {
                return tier.Analysis.Kind == RuleKinds.TMiss && LegacyRead.StatusWrites(tier.Rule, _lookups).Any(w => w.Status == LegacyRead.StatusMissed)
                    ? null
                    : "tier creates no Task and marks none Missed";
            }

            if (tier.Rule.CreatedLabels.Count != 1 || tier.Rule.Due is not { } due)
            {
                return "tier creates several Tasks or has no due offset";
            }

            return due.BaseField is LegacyRead.TaskBaseDate or LegacyRead.TaskDueDate ? null : "tier dated from an unsupported base: " + (due.BaseField ?? "none");
        }

        /// <summary>Merges the tier into every block of its offices that has a member with its subject; true when any did.</summary>
        private bool MergeTier(RuleContext tier)
        {
            var subject = LegacyRead.Tested(tier.Rule, VocabularyExtractor.TaskSubject, LegacyRead.EqualTo)[0];
            var targets = _families
                .Where(f => f.MemberWithLabel(subject) is not null)
                .Where(f => f.Offices.All(o => tier.Offices.Contains(o, StringComparer.Ordinal)) && f.IpTypes.Intersect(tier.IpTypes, StringComparer.Ordinal).Any())
                .ToArray();
            if (targets.Length == 0)
            {
                return false;
            }

            var mergedAny = false;
            var extension = tier.Analysis.Kind == RuleKinds.TExt;
            foreach (var family in targets)
            {
                var previous = family.MemberWithLabel(subject)!;
                if (tier.Rule.NewTasks.Count == 0)
                {
                    // A miss rule that only marks the Task Missed: the TaskMissed system Action does that (MS-01).
                    if (!extension && LegacyRead.StatusWrites(tier.Rule, _lookups).Any(w => w.Status == LegacyRead.StatusMissed))
                    {
                        Absorb(family, tier);
                        mergedAny = true;
                    }

                    continue;
                }

                var due = tier.Rule.Due!;
                var fromDue = due.BaseField == LegacyRead.TaskDueDate;
                var anchor = fromDue
                    ? new JsonObject { ["op"] = "anchor", ["kind"] = "memberDate", ["member"] = previous.Key, ["date"] = "due", ["basis"] = "computed" }
                    : (JsonObject)family.Members[0].Anchor.DeepClone();
                var moved = family.Head.Base is { Amount: not 0 } headBase && headBase.BaseField != LegacyRead.TaskBaseDate ? headBase : null;
                if (!fromDue && moved is not null && moved.Unit != due.Unit)
                {
                    continue;
                }

                var months = PhaseDateTaxonomy.CorrectedTierMonths.GetValueOrDefault(tier.Rule.Id, due.Amount);
                var offset = new Offset(due.BaseField, due.Unit, fromDue ? months : months + (moved?.Amount ?? 0));
                var activation = extension
                    ? new JsonObject { ["on"] = "outcome", ["member"] = previous.Key, ["outcome"] = "Extended" }
                    : fromDue ? new JsonObject { ["on"] = "missed", ["member"] = previous.Key } : new JsonObject { ["on"] = "trigger" };
                var label = Text.Clean(tier.Rule.CreatedLabels.First());
                var labelKey = Text.Key(label);
                var taskCode = CodeTaxonomy.TaskCode(labelKey);
                var formulaKey = anchor.ToJsonString() + "|" + offset.Unit + offset.Amount;
                if (family.Members.Any(m => m.FormulaKey == formulaKey && m.TaskCode == taskCode))
                {
                    Absorb(family, tier);
                    mergedAny = true;
                    continue;
                }

                if (family.Members.Count >= MaxMembers)
                {
                    continue;
                }

                _registry.Task(taskCode, label, CodeTaxonomy.TaskCategory(label), family.Area, [tier.Rule.Id]);
                if (extension)
                {
                    _registry.AllowExtended(previous.TaskCode);
                }

                family.Members.Add(new FamilyMember
                {
                    Key = "t" + family.Members.Count.ToString(CultureInfo.InvariantCulture),
                    TaskCode = taskCode,
                    LabelKey = labelKey,
                    Class = "Recommended",
                    Activation = activation,
                    Anchor = anchor,
                    Offset = offset,
                    FinalDue = family.BarKey,
                });
                Absorb(family, tier);
                mergedAny = true;
            }

            if (mergedAny)
            {
                _stats.ChainMatches[tier.Rule.Id] = targets.Length;
            }

            return mergedAny;
        }

        private void Absorb(Family family, RuleContext rule)
        {
            family.From.Add(rule.Rule.Id);
            family.Gaps.Add(FullGaps.ChainInferred);
            family.LowConfidence = true;
            Converted(rule, rule.Analysis.Kind == RuleKinds.Close ? Dispositions.Closing : Dispositions.Tier, family.Path);
        }

        // ── Closings ─────────────────────────────────────────────────────────────────────────────────────────────────────────

        private void Closings()
        {
            foreach (var close in Of(RuleKinds.Close).OrderBy(c => c.Rule.Id).ToArray())
            {
                var translation = close.Translation;
                if (translation.Failure is { } failure)
                {
                    NotConverted(close, failure);
                    continue;
                }

                if (translation.Tests.Count > 0 || translation.TaskConditions.Count > 0 || translation.SetFacts.Count > 0 || translation.EffectiveFrom is not null || translation.EffectiveTo is not null)
                {
                    NotConverted(close, "closing rule has conditions beyond its trigger");
                    continue;
                }

                var writes = LegacyRead.StatusWrites(close.Rule, _lookups)
                    .Select(w => (w.Label, Outcome: w.Status switch { LegacyRead.StatusCompleted => "Completed", "closed - no action required" => "NotApplicable", _ => null }))
                    .Where(w => w.Outcome is not null)
                    .ToArray();
                if (writes.Length == 0 || (translation.TriggerActions.Count == 0 && translation.Documents.Count == 0))
                {
                    NotConverted(close, "closing rule sets no closing status or has no trigger");
                    continue;
                }

                var targets = _families
                    .Where(f => writes.Any(w => f.MemberWithLabel(w.Label) is not null))
                    .Where(f => f.Offices.All(o => close.Offices.Contains(o, StringComparer.Ordinal)) && f.IpTypes.Intersect(close.IpTypes, StringComparer.Ordinal).Any())
                    .ToArray();
                var attached = 0;
                foreach (var family in targets)
                {
                    var outcome = writes.First(w => family.MemberWithLabel(w.Label) is not null).Outcome!;
                    var codes = new List<string>();
                    foreach (var name in translation.TriggerActions)
                    {
                        var code = CodeTaxonomy.ActionCode(name);
                        _registry.Action(code, name, "office", family.Offices, family.IpTypes, [close.Rule.Id]);
                        codes.Add(code);
                    }

                    foreach (var document in translation.Documents)
                    {
                        var byCode = DocumentTriggers(close, document, family.Offices).ToArray();
                        if (byCode.Length == 1)
                        {
                            codes.Add(byCode[0].Code);
                        }
                    }

                    foreach (var code in codes.Distinct(StringComparer.Ordinal).Where(c => c != family.Trigger))
                    {
                        if (family.Closings.Count < MaxClosings && !family.Closings.Any(c => c.Code == code))
                        {
                            family.Closings.Add((code, outcome));
                        }
                    }

                    Absorb(family, close);
                    attached++;
                }

                if (attached == 0)
                {
                    _stats.ChainMatches[close.Rule.Id] = 0;
                    NotConverted(close, "closes no drafted block in its offices");
                }
                else
                {
                    _stats.ChainMatches[close.Rule.Id] = attached;
                }
            }
        }

        // ── Rendering and validation ─────────────────────────────────────────────────────────────────────────────────────────

        private FullMigrationOutput Render()
        {
            var rulesByPath = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (var family in _families)
            {
                rulesByPath[family.Path] = DraftJson.Serialize(FamilyJson(family));
            }

            foreach (var (path, cycle) in _cycles)
            {
                rulesByPath[path] = DraftJson.Serialize(cycle);
            }

            var catalogFiles = _registry.Render();
            var catalog = CatalogSet.Load(catalogFiles.Select(f => new CatalogSource(f.Key, f.Value)));
            if (catalog.Value is null)
            {
                throw new AssemblyException("The draft catalog does not load: " + string.Join("; ", catalog.Errors.Take(5).Select(e => e.ToString())));
            }

            var context = new RuleValidationContext { Catalog = catalog.Value, CalendarIds = OfficeTaxonomy.Calendars.Values.ToArray() };
            foreach (var (path, json) in rulesByPath.ToArray())
            {
                var report = RuleValidator.Validate(json, new RuleValidationContext { Catalog = context.Catalog, CalendarIds = context.CalendarIds, Source = path });
                if (report.HasErrors)
                {
                    _stats.InvalidDrafts[path] = string.Join(",", report.Errors.Select(e => e.Code).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
                    rulesByPath.Remove(path);
                    Unconvert(path, "draft failed validation: " + _stats.InvalidDrafts[path]);
                }
            }

            var maps = SignalMaps(catalog.Value);
            var drafts = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (var (path, json) in catalogFiles.Concat(maps).Concat(rulesByPath))
            {
                drafts[path] = json;
            }

            _stats.Families = rulesByPath.Count(p => p.Value.Contains("\"DeadlineFamily\"", StringComparison.Ordinal));
            _stats.Cycles = rulesByPath.Count(p => p.Value.Contains("\"CycleSchedule\"", StringComparison.Ordinal));
            _stats.Derivations = rulesByPath.Count(p => p.Value.Contains("\"FieldDerivation\"", StringComparison.Ordinal));
            _stats.DeferredDrafts = drafts.Keys.Count(p => p.StartsWith(DeferredFolder, StringComparison.Ordinal));
            _stats.ActionTypes = _registry.ActionCount + 1;
            _stats.TaskTypes = _registry.TaskCount;
            _stats.CodeConflicts.AddRange(_registry.Conflicts);

            var messages = new List<string>
            {
                $"Full migration: {_stats.Families} DeadlineFamily, {_stats.Cycles} CycleSchedule and {_stats.Derivations} FieldDerivation drafts ({_stats.DeferredDrafts} deferred under U-14), {_stats.SignalEntries} signal entries, {_stats.ActionTypes} Action types and {_stats.TaskTypes} Task types (migrated-draft).",
                $"Rules: {_ledger.Values.Count(e => Dispositions.Converted.Contains(e.Disposition))} converted (spike included), {_ledger.Values.Count(e => e.Disposition == Dispositions.Deferred)} deferred, {_ledger.Values.Count(e => e.Disposition == Dispositions.NotConverted)} not converted, {_ledger.Values.Count(e => e.Disposition == Dispositions.Inactive)} inactive.",
            };
            if (_stats.InvalidDrafts.Count > 0)
            {
                messages.Add($"Drafts removed by the validator: {_stats.InvalidDrafts.Count} (listed in coverage-full.json).");
            }

            return new FullMigrationOutput(drafts, _ledger.Values.ToArray(), _stats, messages);
        }

        private JsonObject FamilyJson(Family family)
        {
            var header = Header(
                family.RuleKey,
                family.Title,
                "DeadlineFamily",
                family.From,
                family.LowConfidence ? "low" : "medium",
                family.Gaps,
                family.GoverningDate,
                family.Offices,
                family.IpTypes,
                family.EffectiveFrom,
                family.EffectiveTo,
                family.Trigger,
                family.Tests);

            var members = new JsonArray();
            foreach (var member in family.Members)
            {
                var formula = new JsonArray { member.Anchor.DeepClone() };
                if (DraftJson.Period(member.Offset) is { } period)
                {
                    formula.Add(new JsonObject { ["op"] = member.Offset.Amount < 0 ? "minus" : "plus", ["period"] = period });
                }

                if (member.Bound is not null)
                {
                    formula.Add(member.Bound.DeepClone());
                }

                formula.Add(family.Calendar is null
                    ? new JsonObject { ["op"] = "roll", ["mode"] = "none" }
                    : new JsonObject { ["op"] = "roll", ["mode"] = member.Offset.Amount < 0 ? "backward" : "forward", ["calendar"] = family.Calendar });
                var json = new JsonObject
                {
                    ["key"] = member.Key,
                    ["taskType"] = member.TaskCode,
                    ["class"] = member.Class,
                    ["closureGroup"] = "MAIN",
                    ["closeMode"] = "confirm",
                    ["activation"] = member.Activation.DeepClone(),
                    ["gate"] = "Auto",
                    ["formula"] = formula,
                };

                if (member.Terminal)
                {
                    json["terminal"] = true;
                }

                if (member.FinalDue is not null)
                {
                    json["finalDueMember"] = member.FinalDue;
                }

                members.Add(json);
            }

            var group = new JsonObject
            {
                ["code"] = "MAIN",
                ["policy"] = family.Members.Count > 1 ? "firstCompletes" : "each",
                ["closeGate"] = "Confirm",
            };
            if (family.Closings.Count > 0)
            {
                group["closingActions"] = new JsonArray(family.Closings.Select(c => (JsonNode?)new JsonObject { ["actionTypeCode"] = c.Code, ["closeOutcome"] = c.Outcome, ["target"] = "allOpen" }).ToArray());
            }

            group["inferred"] = true;
            header["members"] = members;
            header["closureGroups"] = new JsonArray(group);
            header["sources"] = new JsonArray();
            if (family.Gaps.Contains(FullGaps.BeforeDate) is false && family.Members.Any(m => m.Offset.Amount < 0))
            {
                var gaps = (JsonArray)header["gaps"]!;
                header["gaps"] = DraftJson.Array(gaps.Select(g => g!.GetValue<string>()).Append(FullGaps.BeforeDate).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
            }

            return header;
        }

        private static JsonObject Header(
            string ruleKey,
            string title,
            string ruleType,
            IEnumerable<long> from,
            string confidence,
            IEnumerable<string> gaps,
            JsonObject governingDate,
            IReadOnlyList<string> offices,
            IReadOnlyList<string> ipTypes,
            string? effectiveFrom,
            string? effectiveTo,
            string trigger,
            IReadOnlyList<JsonObject> tests)
        {
            var gapList = gaps.Concat(effectiveFrom is null ? [FullGaps.NoEffectiveDates] : Array.Empty<string>()).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Take(30).ToArray();
            var effective = new JsonObject { ["from"] = effectiveFrom ?? DraftJson.PlaceholderEffectiveFrom };
            if (effectiveTo is not null)
            {
                effective["to"] = effectiveTo;
            }

            var fromList = from.Distinct().Order().ToArray();
            return new JsonObject
            {
                ["schemaVersion"] = "1.0",
                ["domain"] = "Docketing",
                ["ruleKey"] = ruleKey,
                ["version"] = 1,
                ["title"] = title,
                ["description"] = Statement,
                ["ruleType"] = ruleType,
                ["assurance"] = DraftJson.Assurance,
                ["migratedFrom"] = DraftJson.Array(fromList.Take(CodeRegistry.MaxMigratedFrom)),
                ["migrationConfidence"] = confidence,
                ["gaps"] = DraftJson.Array(gapList),
                ["effective"] = effective,
                ["governingDate"] = governingDate.DeepClone(),
                ["scope"] = new JsonObject
                {
                    ["offices"] = DraftJson.Array(offices.Count > 200 ? ["ANY"] : offices),
                    ["ipTypes"] = DraftJson.Array(ipTypes),
                },
                ["match"] = new JsonObject
                {
                    ["trigger"] = trigger,
                    ["tests"] = new JsonArray(tests.Take(20).Select(t => (JsonNode?)t.DeepClone()).ToArray()),
                },
                ["hitPolicy"] = "Unique",
                ["slot"] = ruleKey,
            };
        }

        /// <summary>The signal maps: entries merged per office, area and signal; conflicting entries (RV112) removed and counted.</summary>
        private SortedDictionary<string, string> SignalMaps(CatalogSet catalog)
        {
            var merged = _signals
                .GroupBy(s => (s.Deferred, s.Office, s.Area, s.Source, s.Title, s.MatchMode, s.Value, s.ActionCode))
                .Select(g => (Draft: g.First() with { IpTypes = LegacyRead.IpTypeOrder.Where(t => g.Any(s => s.IpTypes.Contains(t, StringComparer.Ordinal))).ToArray() }, Ids: g.Select(s => s.RuleId).Distinct().Order().ToArray()))
                .ToList();

            for (var round = 0; round < 5; round++)
            {
                var files = RenderMaps(merged);
                var loaded = files.Select(f => (f.Key, Result: SignalMapLoader.Load(f.Value, f.Key))).ToArray();
                var broken = loaded.Where(l => l.Result.Value is null).ToArray();
                if (broken.Length > 0)
                {
                    throw new AssemblyException("A migrated signal map does not load: " + string.Join("; ", broken.SelectMany(b => b.Result.Errors).Take(5).Select(e => e.ToString())));
                }

                var maps = loaded.Where(l => !l.Key.StartsWith(DeferredFolder, StringComparison.Ordinal)).Select(l => KeyValuePair.Create(l.Key, l.Result.Value!)).ToList();
                var deferred = loaded.Where(l => l.Key.StartsWith(DeferredFolder, StringComparison.Ordinal)).Select(l => KeyValuePair.Create(l.Key, l.Result.Value!)).ToList();
                var errors = ContentReleaseValidator.CheckSignalMaps(catalog, maps).Errors
                    .Concat(ContentReleaseValidator.CheckSignalMaps(catalog, deferred).Errors)
                    .ToArray();
                if (errors.Length == 0)
                {
                    _stats.SignalEntries = merged.Count(m => !m.Draft.Deferred);
                    return files;
                }

                if (errors.Any(e => e.Code != DiagnosticCodes.SignalMapConflict))
                {
                    throw new AssemblyException("A migrated signal map fails the release check: " + string.Join("; ", errors.Take(5).Select(e => e.ToString())));
                }

                var remove = new HashSet<(string, int)>();
                foreach (var error in errors)
                {
                    remove.Add((error.Source, EntryIndex(error.Pointer)));
                }

                var index = IndexByFile(merged);
                var before = merged.Count;
                merged = merged.Where(m => !remove.Contains(index[m])).ToList();
                _stats.SignalConflictsRemoved += before - merged.Count;
            }

            throw new AssemblyException("Signal-map conflicts did not settle in five rounds.");
        }

        private static int EntryIndex(string pointer)
        {
            var parts = pointer.Split('/');
            var at = Array.IndexOf(parts, "entries");
            return at >= 0 && at + 1 < parts.Length && int.TryParse(parts[at + 1], NumberStyles.None, CultureInfo.InvariantCulture, out var index) ? index : -1;
        }

        private static string MapFile(SignalDraft draft) => (draft.Deferred ? DeferredFolder : string.Empty) + SignalMapFolder + draft.Office + "-" + draft.Area + ".json";

        private static Dictionary<(SignalDraft, long[]), (string, int)> IndexByFile(List<(SignalDraft Draft, long[] Ids)> merged)
        {
            var index = new Dictionary<(SignalDraft, long[]), (string, int)>();
            foreach (var group in merged.GroupBy(m => MapFile(m.Draft)))
            {
                var ordered = Ordered(group).ToArray();
                for (var i = 0; i < ordered.Length; i++)
                {
                    index[ordered[i]] = (group.Key, i);
                }
            }

            return index;
        }

        private static IEnumerable<(SignalDraft Draft, long[] Ids)> Ordered(IEnumerable<(SignalDraft Draft, long[] Ids)> entries) =>
            entries
                .OrderBy(e => e.Draft.Title)
                .ThenBy(e => e.Draft.Source, StringComparer.Ordinal)
                .ThenBy(e => e.Draft.Value, StringComparer.Ordinal)
                .ThenBy(e => e.Draft.MatchMode, StringComparer.Ordinal)
                .ThenBy(e => e.Draft.ActionCode, StringComparer.Ordinal);

        private static SortedDictionary<string, string> RenderMaps(List<(SignalDraft Draft, long[] Ids)> merged)
        {
            var files = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (var group in merged.GroupBy(m => MapFile(m.Draft)))
            {
                var first = group.First().Draft;
                var id = first.Office + "-" + first.Area;
                var entries = new JsonArray();
                var number = 0;
                foreach (var (draft, ids) in Ordered(group))
                {
                    number++;
                    var us = draft.Office == "US";
                    entries.Add(new JsonObject
                    {
                        ["id"] = id + "-" + number.ToString("0000", CultureInfo.InvariantCulture),
                        ["source"] = draft.Source,
                        ["signalKind"] = draft.Title ? "titlePhrase" : us ? "ifwDocumentCode" : "formNumber",
                        ["precedence"] = draft.Title ? "titlePhrase" : us ? "structuredCode" : "documentCode",
                        ["matchMode"] = draft.MatchMode,
                        ["value"] = draft.Value,
                        ["scope"] = new JsonObject { ["offices"] = DraftJson.Array([draft.Office]), ["ipTypes"] = DraftJson.Array(draft.IpTypes) },
                        ["effective"] = new JsonObject { ["from"] = DraftJson.PlaceholderEffectiveFrom },
                        ["actionTypeCode"] = draft.ActionCode,
                        ["baseDate"] = "documentDate",
                        ["maxTrust"] = "yellow",
                        ["migratedFrom"] = DraftJson.Array(ids.Take(CodeRegistry.MaxMigratedFrom)),
                    });
                }

                var gaps = new[] { FullGaps.NoEffectiveDates, SpikeGaps.SignalBaseDateDocumentDate, SpikeGaps.SignalSeveralActionTypes, SpikeGaps.SignalExtraConditions };
                files[group.Key] = DraftJson.Serialize(new JsonObject
                {
                    ["schemaVersion"] = "1.0",
                    ["signalMapId"] = id,
                    ["description"] = "Draft - not counsel-verified. Migrated by task 203 from the legacy document rules of " + first.Office + "; codes are proposals, every entry is capped at yellow and dated at the document date as the legacy rules did.",
                    ["assurance"] = DraftJson.Assurance,
                    ["gaps"] = DraftJson.Array(gaps.Order(StringComparer.Ordinal)),
                    ["entries"] = entries,
                });
            }

            return files;
        }

        // ── Ledger ───────────────────────────────────────────────────────────────────────────────────────────────────────────

        private IEnumerable<RuleContext> Of(RuleKind kind) =>
            _contexts.Values.Where(c => c.Analysis.Kind == kind && !_ledger.ContainsKey(c.Rule.Id)).OrderBy(c => c.Rule.Id).ToArray();

        private void Common(RuleContext context, ISet<string> gaps, bool narrowed)
        {
            if (narrowed)
            {
                gaps.Add(FullGaps.FilingTypeNarrowed);
            }

            if (context.NonSt3.Count > 0)
            {
                gaps.Add(FullGaps.NonSt3Dropped);
            }

            if (context.U14)
            {
                gaps.Add(FullGaps.U14Deferred);
            }

            foreach (var gap in context.Analysis.Gaps)
            {
                gaps.Add(gap.Split(' ')[0]);
            }

            gaps.UnionWith(OfficeGaps(context.Offices));
        }

        /// <summary>
        /// R4a-8: a rule that reads the legacy "Filing Date" or "Priority Else Filing Date" (a condition, or the base of a date it computes) on rights that can have
        /// a parent carries MG-17. The anchor is not changed: which ancestor's date applies is a legal reading. On a PCT phase right there is
        /// no such question: its filing date is the international filing date (owner, 2026-12-26; task 203b).
        /// </summary>
        private static void FilingDateMayBeDeemed(RuleContext context, IEnumerable<string?> baseFields, IEnumerable<JsonObject> tests, ISet<string> gaps)
        {
            if ((context.Translation.ReadsFilingDate || baseFields.Any(FactTaxonomy.ReadsLegacyFilingDate))
                && FactTaxonomy.CanHaveParent(tests, context.Offices, context.IpTypes))
            {
                gaps.Add(FullGaps.DeemedFilingDate);
            }
        }

        private static IEnumerable<string> OfficeGaps(IReadOnlyList<string> offices) =>
            OfficeTaxonomy.CalendarOf(offices) is not null ? [] : offices.Count == 1 ? [FullGaps.NoCalendar] : [FullGaps.SeveralOffices];

        private static string Confidence(RuleContext context, IEnumerable<string> gaps, string? calendar) =>
            context.Analysis.Verdict == Verdicts.C || calendar is null || gaps.Any(g => g.StartsWith('G') || g is FullGaps.FilingTypeNarrowed or FullGaps.TextMatchEnumerated or FullGaps.ProxyTest or FullGaps.ChainInferred or FullGaps.U14Deferred or FullGaps.FinalBeforeDue or FullGaps.DeemedFilingDate)
                ? "low"
                : "medium";

        private static string Folder(IReadOnlyList<string> offices) => offices.Count > 200 ? "ANY" : OfficeTaxonomy.Folder(offices);

        private void Converted(RuleContext context, string disposition, string path)
        {
            (_paths.TryGetValue(context.Rule.Id, out var set) ? set : _paths[context.Rule.Id] = new HashSet<string>(StringComparer.Ordinal)).Add(path);
            if (!_ledger.ContainsKey(context.Rule.Id))
            {
                var final = context.U14 && disposition is Dispositions.Rule or Dispositions.Tier or Dispositions.Closing or Dispositions.Recurrence ? Dispositions.Deferred : disposition;
                Record(context.Rule.Id, context.Analysis, final, path, context.Offices, context.U14);
            }
            else if (_contexts.TryGetValue(context.Rule.Id, out var rule) && _ledger[context.Rule.Id] is var entry && entry.Offices.Count < rule.Offices.Count)
            {
                // A further draft of the same rule for other offices (OfficeParts).
                _ledger[context.Rule.Id] = entry with { Offices = rule.Offices.Where(o => entry.Offices.Contains(o, StringComparer.Ordinal) || context.Offices.Contains(o, StringComparer.Ordinal)).ToArray() };
            }
        }

        /// <summary>A removed draft: every rule whose only draft it was becomes not converted.</summary>
        private void Unconvert(string path, string reason)
        {
            foreach (var (id, paths) in _paths)
            {
                if (paths.Remove(path) && paths.Count == 0 && _ledger.TryGetValue(id, out var entry))
                {
                    _ledger[id] = entry with { Disposition = Dispositions.NotConverted, Detail = reason };
                }
                else if (_ledger.TryGetValue(id, out var current) && current.Detail == path && paths.Count > 0)
                {
                    _ledger[id] = current with { Detail = paths.Order(StringComparer.Ordinal).First() };
                }
            }
        }

        private void NotConverted(RuleContext context, string reason) => NotConverted(context.Rule.Id, context.Analysis, reason, context.Offices, context.U14);

        private void NotConverted(long id, RuleAnalysis analysis, string reason, IReadOnlyList<string> offices, bool u14) =>
            Record(id, analysis, u14 ? Dispositions.U14Listed : Dispositions.NotConverted, reason, offices, u14);

        private void Record(long id, RuleAnalysis analysis, string disposition, string detail, IReadOnlyList<string> offices, bool u14) =>
            _ledger[id] = new LedgerEntry(id, analysis.Kind.Code, disposition, detail, offices, u14);
    }
}
