using System.Text.Json.Nodes;
using Spaarke.Rules.Model;
using Spaarke.Rules.Tests.Model;
using Spaarke.Rules.Validation;

namespace Spaarke.Rules.Tests.Validation;

/// <summary>Which reference data a case validates against.</summary>
internal enum CaseRefs
{
    /// <summary>No context: shape, reserved names, parts and formulas only.</summary>
    None,

    /// <summary>Reference data generated to fit the UNEDITED example, load stage.</summary>
    Load,

    /// <summary>The same reference data, publish stage.</summary>
    Publish,

    /// <summary>Publish stage with no reference data at all.</summary>
    PublishBare,
}

/// <summary>
/// One must-fire or must-not-fire case of one diagnostic code. A must-fire case edits a valid 001 example (or uses an invalid one)
/// so that exactly the rule of the code is broken, and expects that code at the pointer. A must-not-fire case is the neighbour on
/// the other side of the boundary and expects the code absent. <see cref="Pointer"/> <c>*</c> means "any pointer".
/// <see cref="Files"/> gives the same case as the content files of a release (the edited rule or map, and the reference data that fits the
/// unedited one), which the release import's tests post (spaarke-rules-engine-r1 task 405t; linked into Sprk.Bff.Api.Tests).
/// </summary>
internal sealed record ValidatorCase(string Code, bool Fires, string Name, string Pointer, Func<RuleValidationReport> Run, Func<IReadOnlyList<ReleaseFile>> Files)
{
    internal string Id => Code + (Fires ? " fires: " : " quiet: ") + Name;
}

/// <summary>The case table: every diagnostic code has at least one must-fire and one must-not-fire case here.</summary>
internal static class ValidatorCases
{
    private const string DeadlineFamily = "rule.valid.deadline-family.json";
    private const string ClosedByAction = "rule.valid.deadline-family-closed-by-action.json";
    private const string Watch = "rule.valid.watch.json";
    private const string Cycle = "rule.valid.cycle-schedule.json";
    private const string HeliosCycle = "rule.valid.cycle-schedule-helios.json";
    private const string FieldDerivation = "rule.valid.field-derivation.json";
    private const string Notice = "rule.valid.notice.json";
    private const string Synthetic = "rule.valid.synthetic-operator-coverage.json";

    private const string TriggerAction = "US.PAT.OA.NONFINAL.MAILED";

    internal static IReadOnlyList<ValidatorCase> All { get; } = Build();

    internal static IReadOnlyDictionary<string, ValidatorCase> ById { get; } = All.ToDictionary(c => c.Id, StringComparer.Ordinal);

    internal static IEnumerable<object[]> FireRows() => All.Where(c => c.Fires).Select(c => new object[] { c.Id });

    internal static IEnumerable<object[]> QuietRows() => All.Where(c => !c.Fires).Select(c => new object[] { c.Id });

    private static ValidatorCase Fire(string code, string name, string example, Action<JsonObject>? edit, string pointer = "*", CaseRefs refs = CaseRefs.None, (string Action, string Name, string Type)[]? facts = null, string[]? integerParams = null, (string Task, string Outcome, string Action)[]? completions = null) =>
        new(code, true, name, pointer, () => Run(example, edit, refs, facts, integerParams, completions), () => FilesOf(example, edit, refs, facts, integerParams, completions));

    private static ValidatorCase Quiet(string code, string name, string example, Action<JsonObject>? edit = null, CaseRefs refs = CaseRefs.None, (string Action, string Name, string Type)[]? facts = null, string[]? integerParams = null, (string Task, string Outcome, string Action)[]? completions = null) =>
        new(code, false, name, "*", () => Run(example, edit, refs, facts, integerParams, completions), () => FilesOf(example, edit, refs, facts, integerParams, completions));

    private static RuleValidationReport Run(string example, Action<JsonObject>? edit, CaseRefs refs, (string Action, string Name, string Type)[]? facts, string[]? integerParams, (string Task, string Outcome, string Action)[]? completions)
    {
        var rule = ValidatorTestSupport.Example(example);
        var context = refs switch
        {
            CaseRefs.None => null,
            CaseRefs.Load => ReferenceFixtures.For(rule, facts ?? [], integerParams, completions).Context(RuleValidationStage.Load),
            CaseRefs.Publish => ReferenceFixtures.For(rule, facts ?? [], integerParams, completions).Context(RuleValidationStage.Publish),
            _ => new RuleValidationContext { Stage = RuleValidationStage.Publish },
        };
        edit?.Invoke(rule);
        return ValidatorTestSupport.Validate(rule, context);
    }

    private static IReadOnlyList<ReleaseFile> FilesOf(string example, Action<JsonObject>? edit, CaseRefs refs, (string Action, string Name, string Type)[]? facts, string[]? integerParams, (string Task, string Outcome, string Action)[]? completions)
    {
        var rule = ValidatorTestSupport.Example(example);
        var references = refs == CaseRefs.PublishBare ? [] : ReferenceFixtures.For(rule, facts ?? [], integerParams, completions).Files;
        edit?.Invoke(rule);
        return [new ReleaseFile(ReleaseArtifactKinds.Rule, rule.ToJsonString()), .. references];
    }

    private static Action<JsonObject> Set(string pointer, JsonNode? value) => r => JsonEdit.Set(r, pointer, value?.DeepClone());

    private static Action<JsonObject> Remove(string pointer) => r => JsonEdit.Remove(r, pointer);

    private static Action<JsonObject> All2(params Action<JsonObject>[] edits) => r =>
    {
        foreach (var edit in edits)
        {
            edit(r);
        }
    };

    private static JsonNode Step(string json) => JsonEdit.Parse(json);

    private static (string Action, string Name, string Type)[] MailDateFact() => [(TriggerAction, "mailDate", "date")];

    private const string FeePaid = "US.PAT.FEE.PAID";
    private const string FeeDeclined = "US.PAT.FEE.DECLINED";
    private const string FeeNotPayable = "US.PAT.FEE.NOT_PAYABLE";

    /// <summary>The due Task type of the cycle example records one Action when it is paid, another when it is abandoned, and has a notPayableAction.</summary>
    private static (string Task, string Outcome, string Action)[] FeeOutcomes() => [.. PaidOrDeclined(), ("PAT.MAINT.FEE", ReferenceFixtures.NotPayable, FeeNotPayable)];

    /// <summary>As <see cref="FeeOutcomes"/>, without a notPayableAction.</summary>
    private static (string Task, string Outcome, string Action)[] PaidOrDeclined() => [("PAT.MAINT.FEE", "Completed", FeePaid), ("PAT.MAINT.FEE", "Abandoned", FeeDeclined)];

    private static Action<JsonObject> Triggers(params string[] codes) => Set("/match/trigger", new JsonArray(codes.Select(c => (JsonNode)c).ToArray()));

    private static List<ValidatorCase> Build()
    {
        var cases = new List<ValidatorCase>();

        // ── RV00x: the shape of the document ─────────────────────────────────────────────────────────────────────────────
        cases.Add(Fire(DiagnosticCodes.SchemaViolation, "an unknown property", DeadlineFamily, Set("/bogus", 1)));
        cases.Add(Fire(DiagnosticCodes.SchemaViolation, "assurance verified is not in the closed set", DeadlineFamily, Set("/assurance", "verified"), "/assurance"));
        cases.Add(Fire(DiagnosticCodes.SchemaViolation, "a trigger list of one code", Cycle, Triggers("US.PAT.GRANTED"), "/match/trigger"));
        cases.Add(Fire(DiagnosticCodes.SchemaViolation, "an empty trigger list", Cycle, Triggers(), "/match/trigger"));
        cases.Add(Fire(DiagnosticCodes.SchemaViolation, "a trigger list that repeats a code", Cycle, Triggers("US.PAT.GRANTED", "US.PAT.GRANTED"), "/match/trigger"));
        cases.Add(Quiet(DiagnosticCodes.SchemaViolation, "property order does not matter", DeadlineFamily, r =>
        {
            var version = r["version"]!.DeepClone();
            r.Remove("version");
            r["version"] = version;
        }));

        cases.Add(Fire(DiagnosticCodes.UnsupportedSchemaVersion, "schemaVersion 2.0", DeadlineFamily, Set("/schemaVersion", "2.0"), "/schemaVersion"));
        cases.Add(Quiet(DiagnosticCodes.UnsupportedSchemaVersion, "schemaVersion 1.0", DeadlineFamily));

        cases.Add(Fire(DiagnosticCodes.PatternViolation, "a lower-case rule key", DeadlineFamily, Set("/ruleKey", "us-pat-oa"), "/ruleKey"));
        cases.Add(Fire(DiagnosticCodes.PatternViolation, "a non-canonical period P12M", DeadlineFamily, Set("/members/0/formula/1/period", "P12M"), "/members/0/formula/1/period"));
        cases.Add(Fire(DiagnosticCodes.PatternViolation, "a label where a code value belongs", DeadlineFamily, Set("/match/tests/0/values/0", "Not final"), "/match/tests/0/values/0"));
        cases.Add(Fire(DiagnosticCodes.PatternViolation, "a lower-case trigger", DeadlineFamily, Set("/match/trigger", "us.pat.oa"), "/match/trigger"));
        cases.Add(Fire(DiagnosticCodes.PatternViolation, "a lower-case code second in a trigger list", Cycle, Triggers("US.PAT.GRANTED", "us.pat.paid"), "/match/trigger/1"));
        cases.Add(Fire(DiagnosticCodes.PatternViolation, "a slot with a space", DeadlineFamily, Set("/slot", "US PAT"), "/slot"));
        cases.Add(Quiet(DiagnosticCodes.PatternViolation, "the longest canonical periods P1Y11M and P9999D", DeadlineFamily, All2(Set("/members/0/formula/1/period", "P1Y11M"), Set("/members/1/formula/1/period", "P9999D"))));
        cases.Add(Quiet(DiagnosticCodes.PatternViolation, "a code value with the allowed punctuation", DeadlineFamily, Set("/match/tests/0/values/0", "A1_b.c:d/e-f")));

        cases.Add(Fire(DiagnosticCodes.LimitViolation, "version 0", DeadlineFamily, Set("/version", 0), "/version"));
        cases.Add(Fire(DiagnosticCodes.LimitViolation, "shiftDays 32", DeadlineFamily, r => JsonEdit.Insert(r, "/members/0/formula", 2, Step("""{ "op": "shiftDays", "days": 32 }""")), "/members/0/formula/2/days"));
        cases.Add(Fire(DiagnosticCodes.LimitViolation, "priority 1001", ClosedByAction, Set("/priority", 1001), "/priority"));
        cases.Add(Fire(DiagnosticCodes.LimitViolation, "a title of 201 characters", DeadlineFamily, Set("/title", new string('T', 201)), "/title"));
        cases.Add(Fire(DiagnosticCodes.LimitViolation, "an empty values list", DeadlineFamily, Set("/match/tests/0/values", new JsonArray()), "/match/tests/0/values"));
        cases.Add(Quiet(DiagnosticCodes.LimitViolation, "shiftDays 31, priority 1000, a title of 200 characters", ClosedByAction, All2(Set("/priority", 1000), Set("/title", new string('T', 200)), r => JsonEdit.Insert(r, "/members/0/formula", 2, Step("""{ "op": "shiftDays", "days": 31 }""")))));

        cases.Add(Fire(DiagnosticCodes.DuplicateValue, "a repeated member key", DeadlineFamily, Set("/members/1/key", "ssp"), "/members/1/key"));
        cases.Add(Fire(DiagnosticCodes.DuplicateValue, "a repeated test value", DeadlineFamily, Set("/match/tests/0/values", new JsonArray("PENDING", "PENDING")), "/match/tests/0/values/1"));
        cases.Add(Fire(DiagnosticCodes.DuplicateValue, "a repeated closure group code", DeadlineFamily, Set("/closureGroups/1/code", "RESPONSE"), "/closureGroups/1/code"));
        cases.Add(Quiet(DiagnosticCodes.DuplicateValue, "distinct keys, values and groups", DeadlineFamily, Set("/match/tests/0/values", new JsonArray("PENDING", "ALLOWED"))));

        // ── RV01x: reserved names and open sets ──────────────────────────────────────────────────────────────────────────
        cases.Add(Fire(DiagnosticCodes.ReservedOperator, "plusBusinessDays", "rule.invalid.reserved-plus-business-days.json", null, "/members/0/formula/1"));
        cases.Add(Quiet(DiagnosticCodes.ReservedOperator, "plus", DeadlineFamily));
        cases.Add(Fire(DiagnosticCodes.ReservedAnchorKind, "actionFactDate", "rule.invalid.reserved-action-fact-date.json", null, "/members/0/formula/0/kind"));
        cases.Add(Quiet(DiagnosticCodes.ReservedAnchorKind, "actionBaseDate", DeadlineFamily));
        cases.Add(Fire(DiagnosticCodes.ReservedOutcomeType, "CreateTodo", Notice, r => JsonEdit.Append(r, "/outcomes", Step("""{ "type": "CreateTodo", "gate": "Auto", "name": "x" }""")), "/outcomes/2"));
        cases.Add(Quiet(DiagnosticCodes.ReservedOutcomeType, "Notify and Email", Notice));
        cases.Add(Fire(DiagnosticCodes.UnknownDomain, "a domain with no pack", DeadlineFamily, Set("/domain", "Todo"), "/domain"));
        cases.Add(Quiet(DiagnosticCodes.UnknownDomain, "Docketing", DeadlineFamily));
        cases.Add(Fire(DiagnosticCodes.UnknownTrigger, "a schedule trigger", DeadlineFamily, Set("/match/trigger", Step("""{ "kind": "schedule" }""")), "/match/trigger"));
        cases.Add(Quiet(DiagnosticCodes.UnknownTrigger, "an Action type code", DeadlineFamily));

        // ── RV02x: header and rule-type parts ────────────────────────────────────────────────────────────────────────────
        cases.Add(Fire(DiagnosticCodes.RuleTypePartMissing, "a DeadlineFamily without members", DeadlineFamily, Remove("/members"), "/members"));
        cases.Add(Fire(DiagnosticCodes.RuleTypePartMissing, "a Watch without a watch", Watch, Remove("/watch"), "/watch"));
        cases.Add(Fire(DiagnosticCodes.RuleTypePartMissing, "a CycleSchedule without a cycle", Cycle, All2(Remove("/cycle"), Set("/governingDate", Step("""{ "kind": "actionBaseDate" }"""))), "/cycle"));
        cases.Add(Fire(DiagnosticCodes.RuleTypePartMissing, "a Notice without outcomes", Notice, Remove("/outcomes"), "/outcomes"));
        cases.Add(Quiet(DiagnosticCodes.RuleTypePartMissing, "every part present", Watch));
        cases.Add(Fire(DiagnosticCodes.RuleTypePartForbidden, "a Notice with blockClosingActions", Notice, Set("/blockClosingActions", Step("""[{ "actionTypeCode": "US.PAT.ABANDONMENT.MAILED", "closeOutcome": "Completed" }]""")), "/blockClosingActions"));
        cases.Add(Fire(DiagnosticCodes.RuleTypePartForbidden, "a CycleSchedule with outcomes", Cycle, Set("/outcomes", Step("""[{ "type": "Notify", "gate": "Auto", "template": "T-ONE", "recipientRole": "assignedAttorney1", "channel": "inApp" }]""")), "/outcomes"));
        cases.Add(Quiet(DiagnosticCodes.RuleTypePartForbidden, "a DeadlineFamily with blockClosingActions", DeadlineFamily));
        cases.Add(Fire(DiagnosticCodes.OutcomeTypeNotAllowed, "a FieldDerivation with Notify", "rule.invalid.field-derivation-wrong-outcome.json", null, "/outcomes/2/type"));
        cases.Add(Quiet(DiagnosticCodes.OutcomeTypeNotAllowed, "a DeadlineFamily with CreateEvent", DeadlineFamily, Set("/outcomes", Step("""[{ "type": "CreateEvent", "gate": "Auto", "eventKind": "SystemAction", "actionTypeCode": "SYS.TASK.MISSED" }]"""))));
        cases.Add(Fire(DiagnosticCodes.GoverningDateInvalid, "assetDate without a fact", FieldDerivation, Remove("/governingDate/fact"), "/governingDate/fact"));
        cases.Add(Fire(DiagnosticCodes.GoverningDateInvalid, "actionBaseDate with a fact", DeadlineFamily, Set("/governingDate/fact", "asset.dates.filing"), "/governingDate/fact"));
        cases.Add(Fire(DiagnosticCodes.GoverningDateInvalid, "cycleDate on a DeadlineFamily", DeadlineFamily, Set("/governingDate/kind", "cycleDate"), "/governingDate/kind"));
        cases.Add(Quiet(DiagnosticCodes.GoverningDateInvalid, "cycleDate on a CycleSchedule", Cycle));
        cases.Add(Fire(DiagnosticCodes.PriorityMismatch, "Priority without a priority", "rule.invalid.priority-without-priority.json", null, "/priority"));
        cases.Add(Fire(DiagnosticCodes.PriorityMismatch, "a priority on a Unique rule", DeadlineFamily, Set("/priority", 5), "/priority"));
        cases.Add(Quiet(DiagnosticCodes.PriorityMismatch, "Priority with a priority", ClosedByAction));
        cases.Add(Fire(DiagnosticCodes.AssuranceProvenanceMissing, "migrated-draft without migratedFrom", DeadlineFamily, Remove("/migratedFrom"), "/migratedFrom"));
        cases.Add(Fire(DiagnosticCodes.AssuranceProvenanceMissing, "helios-draft without heliosFrom", HeliosCycle, Remove("/heliosFrom"), "/heliosFrom"));
        cases.Add(Quiet(DiagnosticCodes.AssuranceProvenanceMissing, "an authored draft needs neither", Watch));
        cases.Add(Fire(DiagnosticCodes.SourcesMissing, "an authored draft with no sources", Watch, Set("/sources", new JsonArray()), "/sources"));
        cases.Add(Fire(DiagnosticCodes.SourcesMissing, "a migrated draft with no sources (a warning)", DeadlineFamily, Set("/sources", new JsonArray()), "/sources"));
        cases.Add(Quiet(DiagnosticCodes.SourcesMissing, "a rule with a source", Watch));
        cases.Add(Fire(DiagnosticCodes.ScopeInvalid, "ANY with another office", DeadlineFamily, Set("/scope/offices", new JsonArray("ANY", "US")), "/scope/offices"));
        cases.Add(Quiet(DiagnosticCodes.ScopeInvalid, "ANY alone", DeadlineFamily, Set("/scope/offices", new JsonArray("ANY"))));
        cases.Add(Fire(DiagnosticCodes.EffectiveWindowInverted, "to before from", DeadlineFamily, Set("/effective/to", "2019-12-31"), "/effective/to"));
        cases.Add(Quiet(DiagnosticCodes.EffectiveWindowInverted, "to equal to from", DeadlineFamily, Set("/effective/to", "2020-01-01")));

        // ── RV03x: formulas ──────────────────────────────────────────────────────────────────────────────────────────────
        cases.Add(Fire(DiagnosticCodes.FormulaShape, "no anchor first", DeadlineFamily, Remove("/members/0/formula/0"), "/members/0/formula/0"));
        cases.Add(Fire(DiagnosticCodes.FormulaShape, "a second anchor", DeadlineFamily, r => JsonEdit.Insert(r, "/members/0/formula", 1, Step("""{ "op": "anchor", "kind": "actionBaseDate" }""")), "/members/0/formula/1"));
        cases.Add(Fire(DiagnosticCodes.FormulaShape, "a one-step formula", DeadlineFamily, Set("/members/0/formula", Step("""[{ "op": "anchor", "kind": "actionBaseDate" }]""")), "/members/0/formula"));
        cases.Add(Quiet(DiagnosticCodes.FormulaShape, "a two-step formula", DeadlineFamily, Set("/members/0/formula", Step("""[{ "op": "anchor", "kind": "actionBaseDate" }, { "op": "roll", "mode": "none" }]"""))));
        cases.Add(Fire(DiagnosticCodes.FormulaRollCount, "no roll", "rule.invalid.missing-roll.json", null));
        cases.Add(Fire(DiagnosticCodes.FormulaRollCount, "two rolls", DeadlineFamily, r => JsonEdit.Append(r, "/members/0/formula", Step("""{ "op": "roll", "mode": "none" }""")), "/members/0/formula"));
        cases.Add(Quiet(DiagnosticCodes.FormulaRollCount, "one roll of mode none", DeadlineFamily, null));
        cases.Add(Fire(DiagnosticCodes.StepRepeated, "two offsets", "rule.invalid.two-offsets.json", null));
        cases.Add(Fire(DiagnosticCodes.StepRepeated, "two endOfMonth steps", DeadlineFamily, r =>
        {
            JsonEdit.Insert(r, "/members/0/formula", 2, Step("""{ "op": "endOfMonth" }"""));
            JsonEdit.Insert(r, "/members/0/formula", 3, Step("""{ "op": "endOfMonth" }"""));
        }, "/members/0/formula/3"));
        cases.Add(Quiet(DiagnosticCodes.StepRepeated, "one offset and one graceAfter", DeadlineFamily, r => JsonEdit.Insert(r, "/members/0/formula", 2, Step("""{ "op": "graceAfter", "period": "P1M" }"""))));
        cases.Add(Fire(DiagnosticCodes.StepOrder, "plus after roll", DeadlineFamily, Set("/members/0/formula", Step("""[{ "op": "anchor", "kind": "actionBaseDate" }, { "op": "roll", "mode": "none" }, { "op": "plus", "period": "P3M" }]""")), "/members/0/formula/2"));
        cases.Add(Fire(DiagnosticCodes.StepOrder, "an adjustment before the offset", DeadlineFamily, Set("/members/0/formula", Step("""[{ "op": "anchor", "kind": "actionBaseDate" }, { "op": "endOfMonth" }, { "op": "plus", "period": "P3M" }, { "op": "roll", "mode": "none" }]""")), "/members/0/formula/2"));
        cases.Add(Quiet(DiagnosticCodes.StepOrder, "the adjustments in either order between offset and roll", DeadlineFamily, Set("/members/0/formula", Step("""[{ "op": "anchor", "kind": "actionBaseDate" }, { "op": "plus", "period": "P3M" }, { "op": "endOfMonth" }, { "op": "shiftDays", "days": -1 }, { "op": "roll", "mode": "none" }]"""))));        // An excess-extension fiction extends the period: after the offset, before roll (task 107 working decision on OQ-104-1).
        cases.Add(Fire(DiagnosticCodes.StepOrder, "an excess-extension fiction directly after the anchor", Synthetic, Set("/members/0/formula/1/fiction", ReferenceFixtures.ExcessFictionCode), "/members/0/formula/1", CaseRefs.Load));
        cases.Add(Fire(DiagnosticCodes.StepOrder, "an excess-extension fiction after roll", Synthetic, Set("/members/0/formula", Step("""[{ "op": "anchor", "kind": "actionBaseDate" }, { "op": "plus", "period": "P4M" }, { "op": "roll", "mode": "forward", "calendar": "EPO" }, { "op": "notificationFiction", "fiction": "TEST.EXCESS", "calendar": "EPO" }]""")), "/members/0/formula/3", CaseRefs.Load));
        cases.Add(Quiet(DiagnosticCodes.StepOrder, "an excess-extension fiction after the offset", Synthetic, Set("/members/0/formula", Step("""[{ "op": "anchor", "kind": "actionBaseDate" }, { "op": "plus", "period": "P4M" }, { "op": "notificationFiction", "fiction": "TEST.EXCESS", "calendar": "EPO" }, { "op": "roll", "mode": "forward", "calendar": "EPO" }]""")), CaseRefs.Load));
        cases.Add(Quiet(DiagnosticCodes.StepOrder, "a deemed fiction directly after the anchor, unchanged", Synthetic, null, CaseRefs.Load));
        cases.Add(Fire(DiagnosticCodes.StepOrder, "a fiction that changes kind inside the effective window", Synthetic, All2(Set("/members/0/formula/1/fiction", ReferenceFixtures.MixedFictionCode), Set("/effective/to", "2025-12-31")), "/members/0/formula/1", CaseRefs.Load));
        cases.Add(Quiet(DiagnosticCodes.StepOrder, "a changing fiction whose window sees only the deemed kind", Synthetic, All2(Set("/members/0/formula/1/fiction", ReferenceFixtures.MixedFictionCode), All2(Set("/effective/from", "2020-01-01"), Set("/effective/to", "2023-10-31"))), CaseRefs.Load));
        cases.Add(Fire(DiagnosticCodes.StepOrder, "a deemed fiction after the offset, unchanged", Synthetic, Set("/members/0/formula", Step("""[{ "op": "anchor", "kind": "actionBaseDate" }, { "op": "plus", "period": "P4M" }, { "op": "notificationFiction", "fiction": "EPO.R126", "calendar": "EPO" }, { "op": "roll", "mode": "forward", "calendar": "EPO" }]""")), "/members/0/formula/2", CaseRefs.Load));
        cases.Add(Fire(DiagnosticCodes.OffsetSpecInvalid, "plus with period and param", DeadlineFamily, Set("/members/0/formula/1/param", "A.PARAM"), "/members/0/formula/1"));
        cases.Add(Fire(DiagnosticCodes.OffsetSpecInvalid, "plus with neither", DeadlineFamily, Remove("/members/0/formula/1/period"), "/members/0/formula/1"));
        cases.Add(Fire(DiagnosticCodes.OffsetSpecInvalid, "a bound with a sign and no offset", ClosedByAction, Set("/members/1/formula/2/sign", "plus"), "/members/1/formula/2/sign"));
        cases.Add(Fire(DiagnosticCodes.OffsetSpecInvalid, "a bound with an offset and no sign", ClosedByAction, Set("/members/1/formula/2/period", "P1M"), "/members/1/formula/2"));
        cases.Add(Quiet(DiagnosticCodes.OffsetSpecInvalid, "a bound with sign and period", ClosedByAction, All2(Set("/members/1/formula/2/period", "P1M"), Set("/members/1/formula/2/sign", "plus"))));
        cases.Add(Fire(DiagnosticCodes.DateRefFieldsInvalid, "assetDate without a fact", DeadlineFamily, Set("/members/0/formula/0", Step("""{ "op": "anchor", "kind": "assetDate" }""")), "/members/0/formula/0/fact"));
        cases.Add(Fire(DiagnosticCodes.DateRefFieldsInvalid, "actionBaseDate with a fact", DeadlineFamily, Set("/members/0/formula/0/fact", "asset.dates.filing"), "/members/0/formula/0/fact"));
        cases.Add(Fire(DiagnosticCodes.DateRefFieldsInvalid, "a due memberDate without a basis", DeadlineFamily, Remove("/members/4/formula/0/basis"), "/members/4/formula/0/basis"));
        cases.Add(Fire(DiagnosticCodes.DateRefFieldsInvalid, "a completion memberDate with a basis", DeadlineFamily, Set("/members/4/formula/0", Step("""{ "op": "anchor", "kind": "memberDate", "member": "ssp", "date": "completion", "basis": "computed" }""")), "/members/4/formula/0/basis"));
        cases.Add(Quiet(DiagnosticCodes.DateRefFieldsInvalid, "a completion memberDate without a basis", DeadlineFamily, Set("/members/4/formula/0", Step("""{ "op": "anchor", "kind": "memberDate", "member": "ssp", "date": "completion" }"""))));
        cases.Add(Fire(DiagnosticCodes.RollCalendarMismatch, "a forward roll without a calendar", DeadlineFamily, Remove("/members/0/formula/2/calendar"), "/members/0/formula/2/calendar"));
        cases.Add(Fire(DiagnosticCodes.RollCalendarMismatch, "a roll of mode none with a calendar", DeadlineFamily, Set("/members/5/formula/2/calendar", "USPTO"), "/members/5/formula/2/calendar"));
        cases.Add(Quiet(DiagnosticCodes.RollCalendarMismatch, "a roll of mode none without a calendar", DeadlineFamily));

        // ── A trigger that is a list (task 405ad, rule 18) ───────────────────────────────────────────────────────────────
        cases.Add(Fire(DiagnosticCodes.TriggerListNotAllowed, "ListOnAnotherRuleType_IsRefused: a DeadlineFamily", DeadlineFamily, Triggers(TriggerAction, "US.PAT.FEE.PAID"), "/match/trigger"));
        cases.Add(Fire(DiagnosticCodes.TriggerListNotAllowed, "ListOnAnotherRuleType_IsRefused: a Watch", Watch, Triggers("WO.DES.IR.PUBLISHED", "US.PAT.FEE.PAID"), "/match/trigger"));
        cases.Add(Fire(DiagnosticCodes.TriggerListNotAllowed, "a next-fee rule whose list also names the Action of an abandoned fee", Cycle, Triggers(FeePaid, FeeDeclined), "/match/trigger/1", CaseRefs.Load, null, null, FeeOutcomes()));
        cases.Add(Fire(DiagnosticCodes.TriggerListNotAllowed, "a next-fee rule whose list also names an Action its due Task type does not record", Cycle, Triggers("US.PAT.GRANTED", FeeNotPayable), "/match/trigger/0", CaseRefs.Load, null, null, FeeOutcomes()));
        cases.Add(Fire(DiagnosticCodes.TriggerListNotAllowed, "a third code after the paid and the Not payable Action", Cycle, Triggers(FeePaid, FeeNotPayable, FeeDeclined), "/match/trigger/2", CaseRefs.Load, null, null, FeeOutcomes()));
        cases.Add(Fire(DiagnosticCodes.TriggerListNotAllowed, "a list where the due Task type has no notPayableAction", Cycle, Triggers(FeePaid, FeeDeclined), "/match/trigger/1", CaseRefs.Load, null, null, PaidOrDeclined()));
        cases.Add(Fire(DiagnosticCodes.TriggerListNotAllowed, "a CycleSchedule whose due Task type records no paid or filed Action", Cycle, Triggers("US.PAT.GRANTED", FeeDeclined), "/match/trigger/0", CaseRefs.Load, null, null, [("PAT.MAINT.FEE", "Abandoned", FeeDeclined)]));
        cases.Add(Quiet(DiagnosticCodes.TriggerListNotAllowed, "a next-fee rule whose list holds the paid and the Not payable Action", Cycle, Triggers(FeePaid, FeeNotPayable), CaseRefs.Load, null, null, FeeOutcomes()));
        cases.Add(Quiet(DiagnosticCodes.TriggerListNotAllowed, "the same list in the other order", Cycle, Triggers(FeeNotPayable, FeePaid), CaseRefs.Load, null, null, FeeOutcomes()));
        cases.Add(Quiet(DiagnosticCodes.TriggerListNotAllowed, "a code of the list that the catalog does not define is RV050's", Cycle, Triggers(FeePaid, "US.PAT.NOT.IN.CATALOG"), CaseRefs.Load, null, null, FeeOutcomes()));
        cases.Add(Quiet(DiagnosticCodes.TriggerListNotAllowed, "a single trigger on any rule", DeadlineFamily, null, CaseRefs.Load));

        // ── RV04x: match tests ───────────────────────────────────────────────────────────────────────────────────────────
        cases.Add(Fire(DiagnosticCodes.TestShapeInvalid, "a range with no bound", FieldDerivation, Set("/match/tests/1", Step("""{ "attr": "asset.dates.filing", "test": "range" }""")), "/match/tests/1"));
        cases.Add(Fire(DiagnosticCodes.TestShapeInvalid, "a min without minInclusive", FieldDerivation, Remove("/match/tests/1/minInclusive"), "/match/tests/1/minInclusive"));
        cases.Add(Fire(DiagnosticCodes.TestShapeInvalid, "a maxInclusive without a max", FieldDerivation, Set("/match/tests/1/maxInclusive", true), "/match/tests/1/maxInclusive"));
        cases.Add(Quiet(DiagnosticCodes.TestShapeInvalid, "a range with only a max and its flag", FieldDerivation, Set("/match/tests/1", Step("""{ "attr": "asset.dates.filing", "test": "range", "max": "2030-01-01", "maxInclusive": false }"""))));
        cases.Add(Fire(DiagnosticCodes.RuleReadsTask, "task.status", DeadlineFamily, r => JsonEdit.Append(r, "/match/tests", Step("""{ "attr": "task.status", "test": "in", "values": ["OPEN"] }""")), "/match/tests/2/attr"));
        cases.Add(Quiet(DiagnosticCodes.RuleReadsTask, "an asset fact whose name starts with task", DeadlineFamily, r => JsonEdit.Append(r, "/match/tests", Step("""{ "attr": "asset.taskNote", "test": "isNull", "value": true }"""))));
        cases.Add(Fire(DiagnosticCodes.UnknownFact, "an Action fact the trigger does not declare", DeadlineFamily, r => JsonEdit.Append(r, "/match/tests", Step("""{ "attr": "action.noSuchFact", "test": "isNull", "value": true }""")), "/match/tests/2/attr", CaseRefs.Load, MailDateFact()));
        cases.Add(Fire(DiagnosticCodes.UnknownFact, "an Action fact the second trigger of a list does not declare", Cycle, All2(Triggers(FeeNotPayable, FeePaid), Set("/match/tests/0", Step("""{ "attr": "action.period", "test": "isNull", "value": true }"""))), "/match/tests/0/attr", CaseRefs.Load, [(FeeNotPayable, "period", "integer")], null, FeeOutcomes()));
        cases.Add(Quiet(DiagnosticCodes.UnknownFact, "an Action fact both triggers of a list declare", Cycle, All2(Triggers(FeeNotPayable, FeePaid), Set("/match/tests/0", Step("""{ "attr": "action.period", "test": "isNull", "value": true }"""))), CaseRefs.Load, [(FeeNotPayable, "period", "integer"), (FeePaid, "period", "integer")], null, FeeOutcomes()));
        cases.Add(Quiet(DiagnosticCodes.UnknownFact, "a declared Action fact", DeadlineFamily, r => JsonEdit.Append(r, "/match/tests", Step("""{ "attr": "action.mailDate", "test": "isNull", "value": true }""")), CaseRefs.Load, MailDateFact()));
        cases.Add(Fire(DiagnosticCodes.FactTypeMismatch, "a code test on a date fact", DeadlineFamily, r => JsonEdit.Append(r, "/match/tests", Step("""{ "attr": "action.mailDate", "test": "in", "values": ["X"] }""")), "/match/tests/2/attr", CaseRefs.Load, MailDateFact()));
        cases.Add(Fire(DiagnosticCodes.FactTypeMismatch, "a fact whose type under the second trigger of a list does not fit the test", Cycle, All2(Triggers(FeeNotPayable, FeePaid), Set("/match/tests/0", Step("""{ "attr": "action.period", "test": "in", "values": [3] }"""))), "/match/tests/0/attr", CaseRefs.Load, [(FeeNotPayable, "period", "integer"), (FeePaid, "period", "code")], null, FeeOutcomes()));
        cases.Add(Fire(DiagnosticCodes.FactTypeMismatch, "an integer range on a date fact", DeadlineFamily, r => JsonEdit.Append(r, "/match/tests", Step("""{ "attr": "action.mailDate", "test": "range", "min": 5, "minInclusive": true }""")), "/match/tests/2/attr", CaseRefs.Load, MailDateFact()));
        const string firstType = "asset.parentChain.firstApplication.filingTypeCode";
        const string firstDate = "asset.parentChain.firstApplication.filingDate";
        Action<JsonObject> fromFirst = Set("/cycle/base/fact", firstDate);
        Action<JsonObject> Tested(string test) => r => JsonEdit.Append(r, "/match/tests", Step("{ \"attr\": \"" + firstType + "\", " + test + " }"));
        cases.Add(Fire(DiagnosticCodes.FirstApplicationTypeNotTested, "a cycle counted from the first application's filing date, its type not tested, load stage", Cycle, fromFirst, "/match/tests", CaseRefs.Load));
        cases.Add(Fire(DiagnosticCodes.FirstApplicationTypeNotTested, "a cycle counted from the first application's filing date, its type not tested, publish stage", Cycle, fromFirst, "/match/tests", CaseRefs.Publish));
        cases.Add(Fire(DiagnosticCodes.FirstApplicationTypeNotTested, "a range test on that date alone", Cycle, r => JsonEdit.Append(r, "/match/tests", Step("{ \"attr\": \"" + firstDate + "\", \"test\": \"range\", \"min\": \"1989-10-01\", \"minInclusive\": true }")), "/match/tests", CaseRefs.Load));
        cases.Add(Fire(DiagnosticCodes.FirstApplicationTypeNotTested, "a type tested with notIn, which lets a type through that nobody listed", Cycle, All2(fromFirst, Tested("\"test\": \"notIn\", \"values\": [\"EP-PAT-APP\"], \"matchesNull\": false")), "/match/tests", CaseRefs.Load));
        foreach (var type in new[] { "EP-PAT-EPCT", "EP-PAT-DIV", "XX-PAT-NP", "US-PAT-PROV", "NEW-TYPE" })
        {
            cases.Add(Fire(DiagnosticCodes.FirstApplicationTypeNotTested, "a first application of the type " + type + ", which is no first filing", Cycle, All2(fromFirst, Tested("\"test\": \"in\", \"values\": [\"WO-PAT-PCT\", \"" + type + "\"]")), "/match/tests/1/values/1", CaseRefs.Load));
        }

        cases.Add(Quiet(DiagnosticCodes.FirstApplicationTypeNotTested, "that type tested by a rule that does not read the date", Cycle, Tested("\"test\": \"in\", \"values\": [\"EP-PAT-EPCT\"]"), CaseRefs.Load));
        cases.Add(Quiet(DiagnosticCodes.FirstApplicationTypeNotTested, "a cycle counted from that date for a first application of one type", Cycle, All2(fromFirst, Tested("\"test\": \"in\", \"values\": [\"WO-PAT-PCT\"]")), CaseRefs.Load));
        cases.Add(Quiet(DiagnosticCodes.FirstApplicationTypeNotTested, "a rule that does not read the date", Cycle, refs: CaseRefs.Publish));
        cases.Add(Quiet(DiagnosticCodes.FactTypeMismatch, "a date range on a date fact", DeadlineFamily, r => JsonEdit.Append(r, "/match/tests", Step("""{ "attr": "action.mailDate", "test": "range", "min": "2020-01-01", "minInclusive": true }""")), CaseRefs.Load, MailDateFact()));

        // ── RV05x: references ────────────────────────────────────────────────────────────────────────────────────────────
        cases.Add(Fire(DiagnosticCodes.UnknownActionType, "an unknown trigger", DeadlineFamily, Set("/match/trigger", "US.PAT.NOT.IN.CATALOG"), "/match/trigger", CaseRefs.Load));
        cases.Add(Fire(DiagnosticCodes.UnknownActionType, "an unknown code second in a trigger list", Cycle, Triggers(FeePaid, "US.PAT.NOT.IN.CATALOG"), "/match/trigger/1", CaseRefs.Load, null, null, FeeOutcomes()));
        cases.Add(Fire(DiagnosticCodes.UnknownActionType, "an unknown closing Action", DeadlineFamily, Set("/closureGroups/0/closingActions/0/actionTypeCode", "US.PAT.NO.SUCH.ACTION"), "/closureGroups/0/closingActions/0/actionTypeCode", CaseRefs.Load));
        cases.Add(Fire(DiagnosticCodes.UnknownActionType, "an unknown lapse Action", Watch, Set("/watch/lapseAction", "SYS.NO.SUCH.ACTION"), "/watch/lapseAction", CaseRefs.Load));
        cases.Add(Quiet(DiagnosticCodes.UnknownActionType, "every Action type defined", DeadlineFamily, null, CaseRefs.Load));
        cases.Add(Quiet(DiagnosticCodes.UnknownActionType, "an unknown Action type with no catalog supplied (load stage)", DeadlineFamily, Set("/match/trigger", "US.PAT.NOT.IN.CATALOG")));
        cases.Add(Fire(DiagnosticCodes.UnknownTaskType, "an unknown member Task type", DeadlineFamily, Set("/members/0/taskType", "PAT.NO.SUCH.TASK"), "/members/0/taskType", CaseRefs.Load));
        cases.Add(Fire(DiagnosticCodes.UnknownTaskType, "an unknown cycle due Task type", Cycle, Set("/cycle/dueTaskType", "PAT.NO.SUCH.TASK"), "/cycle/dueTaskType", CaseRefs.Load));
        cases.Add(Quiet(DiagnosticCodes.UnknownTaskType, "every Task type defined", Cycle, null, CaseRefs.Load));
        cases.Add(Fire(DiagnosticCodes.UnknownParameter, "an unknown period parameter", Watch, Set("/watch/formula/1/param", "NO.SUCH_PARAM"), "/watch/formula/1/param", CaseRefs.Load));
        cases.Add(Quiet(DiagnosticCodes.UnknownParameter, "a defined period parameter", Watch, null, CaseRefs.Load));
        cases.Add(Fire(DiagnosticCodes.UnknownReminderSet, "an unknown reminder set", DeadlineFamily, Set("/members/0/reminders", "NO-SUCH-SET"), "/members/0/reminders", CaseRefs.Load));
        cases.Add(Quiet(DiagnosticCodes.UnknownReminderSet, "a defined reminder set", DeadlineFamily, null, CaseRefs.Load));
        cases.Add(Fire(DiagnosticCodes.ParameterTypeMismatch, "an integer parameter used as a period", Watch, Set("/watch/formula/1/param", "TEST.INTEGER"), "/watch/formula/1/param", CaseRefs.Load, null, ["TEST.INTEGER"]));
        cases.Add(Quiet(DiagnosticCodes.ParameterTypeMismatch, "a period parameter used as a period", Watch, null, CaseRefs.Load, null, ["TEST.INTEGER"]));
        cases.Add(Fire(DiagnosticCodes.UnknownCalendar, "an unknown calendar", DeadlineFamily, Set("/members/0/formula/2/calendar", "NOSUCH"), "/members/0/formula/2/calendar", CaseRefs.Load));
        cases.Add(Quiet(DiagnosticCodes.UnknownCalendar, "a known calendar", DeadlineFamily, null, CaseRefs.Load));
        cases.Add(Fire(DiagnosticCodes.UnknownNotificationFiction, "a fiction its calendar does not define", Synthetic, Set("/members/0/formula/1/fiction", "EPO.R999"), "/members/0/formula/1/fiction", CaseRefs.Load));
        cases.Add(Quiet(DiagnosticCodes.UnknownNotificationFiction, "a fiction its calendar defines", Synthetic, null, CaseRefs.Load));
        cases.Add(Quiet(DiagnosticCodes.UnknownNotificationFiction, "an unknown calendar is reported once, as the calendar", Synthetic, Set("/members/0/formula/1/calendar", "NOSUCH"), CaseRefs.Load));
        cases.Add(Fire(DiagnosticCodes.FieldNotAllowed, "a field off the allow-list", FieldDerivation, Set("/outcomes/0/field", "asset.status.other"), "/outcomes/0/field", CaseRefs.Load));
        cases.Add(Quiet(DiagnosticCodes.FieldNotAllowed, "fields on the allow-list", FieldDerivation, null, CaseRefs.Load));
        cases.Add(Fire(DiagnosticCodes.ReferenceDataMissing, "publish with no reference data", DeadlineFamily, null, "/match/trigger", CaseRefs.PublishBare));
        cases.Add(Quiet(DiagnosticCodes.ReferenceDataMissing, "publish with the reference data", DeadlineFamily, null, CaseRefs.Publish));
        cases.Add(Quiet(DiagnosticCodes.ReferenceDataMissing, "load with no reference data", DeadlineFamily));

        // ── RV06x: members and closure groups ────────────────────────────────────────────────────────────────────────────
        cases.Add(Fire(DiagnosticCodes.UnknownMember, "an anchor on a missing member", DeadlineFamily, Set("/members/4/formula/0/member", "nosuch"), "/members/4/formula/0/member"));
        cases.Add(Fire(DiagnosticCodes.UnknownMember, "finalDueMember names a missing member", DeadlineFamily, Set("/members/0/finalDueMember", "nosuch"), "/members/0/finalDueMember"));
        cases.Add(Fire(DiagnosticCodes.UnknownMember, "a missed activation on a missing member", ClosedByAction, Set("/members/2/activation/member", "nosuch"), "/members/2/activation/member"));
        cases.Add(Fire(DiagnosticCodes.UnknownMember, "a source for a missing member", DeadlineFamily, Set("/sources/0/member", "nosuch"), "/sources/0/member"));
        cases.Add(Quiet(DiagnosticCodes.UnknownMember, "members all exist", ClosedByAction));
        cases.Add(Fire(DiagnosticCodes.UnknownClosureGroup, "a member in a missing group", DeadlineFamily, Set("/members/0/closureGroup", "NOSUCH"), "/members/0/closureGroup"));
        cases.Add(Quiet(DiagnosticCodes.UnknownClosureGroup, "every member in a defined group", DeadlineFamily));
        cases.Add(Fire(DiagnosticCodes.ClosureGroupInvalid, "an inferred group that auto-closes", "rule.invalid.inferred-group-auto-close.json", null, "/closureGroups/0/closeGate"));
        cases.Add(Fire(DiagnosticCodes.ClosureGroupInvalid, "closedByAction without closing Actions", ClosedByAction, Remove("/closureGroups/0/closingActions"), "/closureGroups/0/closingActions"));
        cases.Add(Fire(DiagnosticCodes.ClosureGroupInvalid, "reviewed without inferred", DeadlineFamily, Set("/closureGroups/1/reviewed", true), "/closureGroups/1/reviewed"));
        cases.Add(Fire(DiagnosticCodes.ClosureGroupInvalid, "Extended on allOpen", DeadlineFamily, Set("/closureGroups/0/closingActions/1/target", "allOpen"), "/closureGroups/0/closingActions/1/target"));
        cases.Add(Quiet(DiagnosticCodes.ClosureGroupInvalid, "an inferred group that was reviewed may auto-close", DeadlineFamily, All2(Set("/closureGroups/0/closeGate", "Auto"), Set("/closureGroups/0/reviewed", true))));
        cases.Add(Fire(DiagnosticCodes.NarrowedValueNotAllowed, "a closing Action that abandons", DeadlineFamily, Set("/closureGroups/0/closingActions/0/closeOutcome", "Abandoned"), "/closureGroups/0/closingActions/0/closeOutcome"));
        cases.Add(Fire(DiagnosticCodes.NarrowedValueNotAllowed, "a block-closing Action that waives", DeadlineFamily, Set("/blockClosingActions/0/closeOutcome", "Waived"), "/blockClosingActions/0/closeOutcome"));
        cases.Add(Fire(DiagnosticCodes.NarrowedValueNotAllowed, "a Draft close gate", DeadlineFamily, Set("/closureGroups/1/closeGate", "Draft"), "/closureGroups/1/closeGate"));
        cases.Add(Fire(DiagnosticCodes.NarrowedValueNotAllowed, "a decision watch", Watch, Set("/watch/closeMode", "decision"), "/watch/closeMode"));
        cases.Add(Quiet(DiagnosticCodes.NarrowedValueNotAllowed, "a confirm watch and NotApplicable closes", DeadlineFamily, Set("/blockClosingActions/0/closeOutcome", "NotApplicable")));
        cases.Add(Quiet(DiagnosticCodes.NarrowedValueNotAllowed, "a confirm watch", Watch, Set("/watch/closeMode", "confirm")));
        cases.Add(Fire(DiagnosticCodes.DecisionFlowMismatch, "a decision close without a flow", DeadlineFamily, Set("/members/0/closeMode", "decision"), "/members/0/decisionFlow"));
        cases.Add(Fire(DiagnosticCodes.DecisionFlowMismatch, "a flow on a quick close", DeadlineFamily, Set("/members/0/decisionFlow", "SOME_FLOW"), "/members/0/decisionFlow"));
        cases.Add(Quiet(DiagnosticCodes.DecisionFlowMismatch, "a decision close with its flow", ClosedByAction));
        cases.Add(Fire(DiagnosticCodes.ClosingActionRepeated, "two closing entries for one Action type in a group", DeadlineFamily, r => r["closureGroups"]![0]!["closingActions"]!.AsArray().Add(r["closureGroups"]![0]!["closingActions"]![0]!.DeepClone()), "/closureGroups/0/closingActions/2/actionTypeCode"));
        cases.Add(Fire(DiagnosticCodes.ClosingActionRepeated, "two closing entries for one Action type in a group, different targets", DeadlineFamily, Set("/closureGroups/0/closingActions/1/actionTypeCode", "US.PAT.OA.RESPONSE.FILED"), "/closureGroups/0/closingActions/1/actionTypeCode"));
        cases.Add(Fire(DiagnosticCodes.ClosingActionRepeated, "two block-closing entries for one Action type", DeadlineFamily, r => r["blockClosingActions"]!.AsArray().Add(Step("""{ "actionTypeCode": "US.PAT.ABANDONMENT.MAILED", "closeOutcome": "Completed" }""")), "/blockClosingActions/1/actionTypeCode"));
        cases.Add(Quiet(DiagnosticCodes.ClosingActionRepeated, "one entry per Action type in each group and in the block; the same type in two groups", DeadlineFamily, Set("/closureGroups/1", Step("""{ "code": "WORK", "policy": "closedByAction", "closeGate": "Auto", "closingActions": [{ "actionTypeCode": "US.PAT.OA.RESPONSE.FILED", "closeOutcome": "Completed", "target": "allOpen" }] }"""))));
        cases.Add(Fire(DiagnosticCodes.MemberDateCycle, "two trigger members read each other's dates", DeadlineFamily, Set("/members/0/formula", Step("""[{ "op": "anchor", "kind": "memberDate", "member": "internalTarget", "date": "due", "basis": "computed" }, { "op": "plus", "period": "P3M" }, { "op": "roll", "mode": "forward", "calendar": "USPTO" }]""")), "/members/0/formula"));
        cases.Add(Fire(DiagnosticCodes.MemberDateCycle, "a trigger member bounded by its own date", DeadlineFamily, r => JsonEdit.Insert(r, "/members/1/formula", 2, Step("""{ "op": "cap", "kind": "memberDate", "member": "ext1", "date": "due", "basis": "computed", "whenNull": "ignore" }""")), "/members/1/formula"));
        cases.Add(Quiet(DiagnosticCodes.MemberDateCycle, "a chain of memberDate references with no cycle, in any declaration order", DeadlineFamily, r => JsonEdit.Insert(r, "/members/0/formula", 2, Step("""{ "op": "cap", "kind": "memberDate", "member": "bar", "date": "due", "basis": "computed", "whenNull": "ignore" }"""))));
        cases.Add(Quiet(DiagnosticCodes.MemberDateCycle, "a remedy anchored on a trigger member it is activated by", ClosedByAction));
        cases.Add(Fire(DiagnosticCodes.MemberKeyReserved, "a deadline member keyed watch", DeadlineFamily, Set("/members/0/key", "watch"), "/members/0/key"));
        cases.Add(Fire(DiagnosticCodes.MemberKeyReserved, "a remedy member keyed watch", ClosedByAction, Set("/members/2/key", "watch"), "/members/2/key"));
        cases.Add(Quiet(DiagnosticCodes.MemberKeyReserved, "a watch rule (its item is keyed watch by the engine and is not a listed member)", Watch));
        cases.Add(Quiet(DiagnosticCodes.MemberKeyReserved, "a deadline member keyed watcher (only the exact key is the watch item's)", DeadlineFamily, Set("/members/0/key", "watcher")));
        cases.Add(Quiet(DiagnosticCodes.MemberKeyReserved, "a deadline member keyed Watch (the sweep compares ordinally, so another case is not the key)", DeadlineFamily, Set("/members/0/key", "Watch")));
        cases.Add(Quiet(DiagnosticCodes.MemberKeyReserved, "the deadline family example as written", DeadlineFamily));
        cases.Add(Fire(DiagnosticCodes.CycleDueDaysWithMonthPeriod, "a first period in days with a 6-month grace and window counted from the anchor", Cycle, Set("/cycle/firstPeriod", "P90D"), "/cycle/firstPeriod"));
        cases.Add(Fire(DiagnosticCodes.CycleDueDaysWithMonthPeriod, "a recurrence in days with a month window only, origin anchor stated", Cycle, All2(Set("/cycle/period", "P400D"), Remove("/cycle/grace"), Set("/cycle/graceAndWindowFrom", "anchor")), "/cycle/period"));
        cases.Add(Fire(DiagnosticCodes.CycleDueDaysWithMonthPeriod, "an instalment offset in days with a month grace", Cycle, All2(Remove("/cycle/period"), Set("/cycle/instalments", Step("""[{ "term": 2, "offset": "P2000D" }]"""))), "/cycle/instalments/0/offset"));
        cases.Add(Fire(DiagnosticCodes.CycleDueDaysWithMonthPeriod, "an accumulated-at-grant due offset in days with a month grace", HeliosCycle, Set("/cycle/accumulatedAtGrant/dueOffset", "P60D"), "/cycle/accumulatedAtGrant/dueOffset"));
        cases.Add(Quiet(DiagnosticCodes.CycleDueDaysWithMonthPeriod, "month due offsets with a month grace and window (the example)", Cycle));
        cases.Add(Quiet(DiagnosticCodes.CycleDueDaysWithMonthPeriod, "month due offsets and accumulated-at-grant in months, origin anchor stated (the Helios example)", HeliosCycle));
        cases.Add(Quiet(DiagnosticCodes.CycleDueDaysWithMonthPeriod, "a first period in days with a month grace counted from the due date", Cycle, All2(Set("/cycle/firstPeriod", "P90D"), Set("/cycle/graceAndWindowFrom", "due"))));
        cases.Add(Quiet(DiagnosticCodes.CycleDueDaysWithMonthPeriod, "a first period in days with a grace in days and no window", Cycle, All2(Set("/cycle/firstPeriod", "P90D"), Set("/cycle/grace/period", "P30D"), Remove("/cycle/windowOpenBefore"))));
        cases.Add(Quiet(DiagnosticCodes.CycleDueDaysWithMonthPeriod, "a first period in days with no grace and no window", Cycle, All2(Set("/cycle/firstPeriod", "P90D"), Remove("/cycle/grace"), Remove("/cycle/windowOpenBefore"))));
        cases.Add(Fire(DiagnosticCodes.CycleServiceStartRefused, "a cycle that sets the service-start flag, load stage", Cycle, Set("/cycle/paidOtherChannelBeforeServiceStart", true), RuleValidator.ServiceStartPointer, CaseRefs.Load));
        cases.Add(Fire(DiagnosticCodes.CycleServiceStartRefused, "a cycle that sets the service-start flag, publish stage", Cycle, Set("/cycle/paidOtherChannelBeforeServiceStart", true), RuleValidator.ServiceStartPointer, CaseRefs.Publish));
        cases.Add(Fire(DiagnosticCodes.CycleServiceStartRefused, "the Helios example, which shows every parameter", HeliosCycle, null, RuleValidator.ServiceStartPointer));
        cases.Add(Quiet(DiagnosticCodes.CycleServiceStartRefused, "a cycle without the service-start flag", Cycle, refs: CaseRefs.Publish));
        cases.Add(Quiet(DiagnosticCodes.CycleServiceStartRefused, "the Helios example without the flag: the other half of parameter 14 stays allowed", HeliosCycle, Remove("/cycle/paidOtherChannelBeforeServiceStart")));

        // ── RV08x: cycles ────────────────────────────────────────────────────────────────────────────────────────────────
        cases.Add(Fire(DiagnosticCodes.CycleFirstTermWithParentPaid, "a first term by the grant date beside the parent's paid terms", Cycle, All2(Set("/cycle/firstTermOnOrAfter", "asset.dates.grant"), Set("/cycle/inheritPaidTermsFromParent", true)), "/cycle/inheritPaidTermsFromParent"));
        Action<JsonObject> atGrant = Set("/cycle/accumulatedAtGrant", Step("""{ "mode": "toGrantDate", "dueOffset": "P3M" }"""));
        cases.Add(Fire(DiagnosticCodes.CycleFirstTermWithParentPaid, "a first term by the grant date beside a block of the terms before it", Cycle, All2(Set("/cycle/firstTermOnOrAfter", "asset.dates.grant"), atGrant), "/cycle/accumulatedAtGrant"));
        cases.Add(Quiet(DiagnosticCodes.CycleFirstTermWithParentPaid, "a block of the terms before the grant alone", Cycle, atGrant));
        cases.Add(Quiet(DiagnosticCodes.CycleFirstTermWithParentPaid, "a first term by the grant date alone", Cycle, Set("/cycle/firstTermOnOrAfter", "asset.dates.grant"), CaseRefs.Publish));
        cases.Add(Quiet(DiagnosticCodes.CycleFirstTermWithParentPaid, "the parent's paid terms alone (the Helios example)", HeliosCycle));
        foreach (var other in new[] { """ "mode": "grantDateOnly" """, """ "mode": "byTerms", "termCount": 2 """, """ "mode": "yearBeforeGrant" """ })
        {
            cases.Add(Fire(DiagnosticCodes.CycleAccumulatedMemberWithoutGrantDate, "through beside" + other, Cycle, Set("/cycle/accumulatedAtGrant", Step("{ \"dueOffset\": \"P3M\", \"through\": \"dueDay\"," + other + "}")), "/cycle/accumulatedAtGrant/through"));
            cases.Add(Fire(DiagnosticCodes.CycleAccumulatedMemberWithoutGrantDate, "endOfMonth beside" + other, Cycle, Set("/cycle/accumulatedAtGrant", Step("{ \"dueOffset\": \"P3M\", \"endOfMonth\": true," + other + "}")), "/cycle/accumulatedAtGrant/endOfMonth"));
            cases.Add(Quiet(DiagnosticCodes.CycleAccumulatedMemberWithoutGrantDate, "neither member beside" + other, Cycle, Set("/cycle/accumulatedAtGrant", Step("{ \"dueOffset\": \"P3M\"," + other + "}"))));
        }

        cases.Add(Quiet(DiagnosticCodes.CycleAccumulatedMemberWithoutGrantDate, "both members with toGrantDate", Cycle, Set("/cycle/accumulatedAtGrant", Step("""{ "mode": "toGrantDate", "dueOffset": "P3M", "through": "dueDay", "endOfMonth": true }"""))));
        cases.Add(Fire(DiagnosticCodes.CycleBoundIsDerived, "a stop at the expiry date, no reference data", Cycle, Set("/cycle/until", Step("""{ "kind": "assetDate", "fact": "asset.dates.expiry" }""")), "/cycle/until/fact"));
        cases.Add(Fire(DiagnosticCodes.CycleBoundIsDerived, "a stop a period after the expiry date, publish stage", Cycle, Set("/cycle/until", Step("""{ "kind": "assetDate", "fact": "asset.dates.expiry", "period": "P1Y" }""")), "/cycle/until/fact", CaseRefs.Publish));
        cases.Add(Fire(DiagnosticCodes.CycleBoundIsDerived, "a stop at the next renewal date", Cycle, Set("/cycle/until", Step("""{ "kind": "assetDate", "fact": "asset.dates.nextRenewal" }""")), "/cycle/until/fact"));
        cases.Add(Fire(DiagnosticCodes.CycleBoundIsDerived, "a first term by the expiry date", Cycle, Set("/cycle/firstTermOnOrAfter", "asset.dates.expiry"), "/cycle/firstTermOnOrAfter"));
        cases.Add(Quiet(DiagnosticCodes.CycleBoundIsDerived, "a stop 20 years after the filing date (the Helios example)", HeliosCycle, refs: CaseRefs.Publish));
        cases.Add(Quiet(DiagnosticCodes.CycleBoundIsDerived, "a stop at a recorded date, with no period", Cycle, Set("/cycle/until", Step("""{ "kind": "assetDate", "fact": "asset.dates.filing" }""")), CaseRefs.Publish));

        // ── RV07x: outcomes ──────────────────────────────────────────────────────────────────────────────────────────────
        cases.Add(Fire(DiagnosticCodes.OutcomeGateInvalid, "an external Email that is not a draft", "rule.invalid.external-email-auto.json", null, "/outcomes/1/gate"));
        cases.Add(Fire(DiagnosticCodes.OutcomeGateInvalid, "a CreateRecord on Auto", DeadlineFamily, Set("/outcomes", Step("""[{ "type": "CreateRecord", "gate": "Auto", "recordKind": "FAMILY_RECORD", "relation": "CHILD" }]""")), "/outcomes/0/gate"));
        cases.Add(Quiet(DiagnosticCodes.OutcomeGateInvalid, "a CreateRecord on Confirm", DeadlineFamily, Set("/outcomes", Step("""[{ "type": "CreateRecord", "gate": "Confirm", "recordKind": "FAMILY_RECORD", "relation": "CHILD" }]"""))));
        cases.Add(Fire(DiagnosticCodes.UpdateFieldValueInvalid, "a date field with a value", FieldDerivation, Set("/outcomes/1/value", "X"), "/outcomes/1/value"));
        cases.Add(Fire(DiagnosticCodes.UpdateFieldValueInvalid, "a code field with no value", FieldDerivation, Remove("/outcomes/0/value"), "/outcomes/0/value"));
        cases.Add(Fire(DiagnosticCodes.UpdateFieldValueInvalid, "a code field with an integer", FieldDerivation, Set("/outcomes/0/value", 5), "/outcomes/0/value"));
        cases.Add(Quiet(DiagnosticCodes.UpdateFieldValueInvalid, "a code value and a date formula", FieldDerivation));
        cases.Add(Fire(DiagnosticCodes.FieldWrittenTwice, "one rule writes one field twice", FieldDerivation, r => r["outcomes"]!.AsArray().Add(Step("""{ "type": "UpdateField", "gate": "Confirm", "field": "asset.status.stageCode", "valueKind": "code", "value": "GRANTED" }""")), "/outcomes/2/field"));
        cases.Add(Quiet(DiagnosticCodes.FieldWrittenTwice, "one write per field", FieldDerivation));
        cases.Add(Fire(DiagnosticCodes.SelfReferentialDerivation, "a date write anchored on the field it writes", FieldDerivation, Set("/outcomes/1/formula/0/fact", "asset.dates.expiry"), "/outcomes/1/formula/0/fact"));
        cases.Add(Fire(DiagnosticCodes.SelfReferentialDerivation, "a date write bounded by the field it writes", FieldDerivation, r => JsonEdit.Insert(r, "/outcomes/1/formula", 2, Step("""{ "op": "cap", "kind": "firstNonEmpty", "fact": "asset.dates.grant", "orElse": "asset.dates.expiry", "whenNull": "ignore" }""")), "/outcomes/1/formula/2/orElse"));
        cases.Add(Quiet(DiagnosticCodes.SelfReferentialDerivation, "a date write read from another field", FieldDerivation));
        cases.Add(Fire(DiagnosticCodes.NoticeRecipientRoleInvalid, "a Notify to the label RESPONSIBLE_ATTORNEY", Notice, Set("/outcomes/0/recipientRole", "RESPONSIBLE_ATTORNEY"), "/outcomes/0/recipientRole"));
        cases.Add(Fire(DiagnosticCodes.NoticeRecipientRoleInvalid, "an Email to the label CLIENT_CONTACT", Notice, Set("/outcomes/1/recipientRole", "CLIENT_CONTACT"), "/outcomes/1/recipientRole"));
        cases.Add(Fire(DiagnosticCodes.NoticeRecipientRoleInvalid, "a Notify to a team code outside the closed notice team list", Notice, Set("/outcomes/0/recipientRole", "LEGAL_TEAM"), "/outcomes/0/recipientRole"));
        cases.Add(Fire(DiagnosticCodes.NoticeRecipientRoleInvalid, "a Notify to a notice team code spelled in another case", Notice, Set("/outcomes/0/recipientRole", "annuity_team"), "/outcomes/0/recipientRole"));
        cases.Add(Fire(DiagnosticCodes.NoticeRecipientRoleInvalid, "an Email to a notice team code (no team drafts an email)", Notice, Set("/outcomes/1/recipientRole", "DOCKETING_TEAM"), "/outcomes/1/recipientRole"));
        cases.Add(Quiet(DiagnosticCodes.NoticeRecipientRoleInvalid, "a Notify to the notice team code ANNUITY_TEAM (task 407c)", Notice, Set("/outcomes/0/recipientRole", "ANNUITY_TEAM")));
        cases.Add(Quiet(DiagnosticCodes.NoticeRecipientRoleInvalid, "a Notify to the notice team code DOCKETING_TEAM (task 407c)", Notice, Set("/outcomes/0/recipientRole", "DOCKETING_TEAM")));
        cases.Add(Fire(DiagnosticCodes.NoticeRecipientRoleInvalid, "a Notify to a party role", Notice, Set("/outcomes/0/recipientRole", "APPLICANT"), "/outcomes/0/recipientRole"));
        cases.Add(Fire(DiagnosticCodes.NoticeRecipientRoleInvalid, "a role code spelled in another case", Notice, Set("/outcomes/0/recipientRole", "assignedattorney1"), "/outcomes/0/recipientRole"));
        cases.Add(Quiet(DiagnosticCodes.NoticeRecipientRoleInvalid, "a Notify to assignedAttorney1", Notice, Set("/outcomes/0/recipientRole", "assignedAttorney1")));
        cases.Add(Quiet(DiagnosticCodes.NoticeRecipientRoleInvalid, "a Notify to assignedAttorney2", Notice, Set("/outcomes/0/recipientRole", "assignedAttorney2")));
        cases.Add(Quiet(DiagnosticCodes.NoticeRecipientRoleInvalid, "a Notify to assignedParalegal1", Notice, Set("/outcomes/0/recipientRole", "assignedParalegal1")));
        cases.Add(Quiet(DiagnosticCodes.NoticeRecipientRoleInvalid, "a Notify to assignedParalegal2", Notice, Set("/outcomes/0/recipientRole", "assignedParalegal2")));
        cases.Add(Quiet(DiagnosticCodes.NoticeRecipientRoleInvalid, "a Notify to assignedToInternal", Notice, Set("/outcomes/0/recipientRole", "assignedToInternal")));
        cases.Add(Quiet(DiagnosticCodes.NoticeRecipientRoleInvalid, "a Notify to assignedToExternal", Notice, Set("/outcomes/0/recipientRole", "assignedToExternal")));
        cases.Add(Quiet(DiagnosticCodes.NoticeRecipientRoleInvalid, "an Email to assignedToExternal", Notice, Set("/outcomes/1/recipientRole", "assignedToExternal")));

        // ── RV08x: rules for a closed right (task 405ah) ─────────────────────────────────────────────────────────────────
        cases.Add(Fire(DiagnosticCodes.ClosedRightRuleType, "a marked cycle rule", Cycle, All2(Set("/closedRight", true), Set("/match/trigger", ClosedRightTriggers.LapsedFee)), "/closedRight"));
        cases.Add(Quiet(DiagnosticCodes.ClosedRightRuleType, "a marked deadline family", DeadlineFamily, r => ClosedRightFixture.Mark(r)));
        cases.Add(Fire(DiagnosticCodes.ClosedRightOutcome, "a marked rule that closes Tasks by an outcome", DeadlineFamily, All2(r => ClosedRightFixture.Mark(r), Set("/outcomes", Step("""[{ "type": "CloseEvent", "gate": "Auto", "taskTypes": ["PAT.RESP.OA"], "closeOutcome": "NotApplicable" }]"""))), "/outcomes/0/type"));
        cases.Add(Quiet(DiagnosticCodes.ClosedRightOutcome, "a marked rule without outcomes", DeadlineFamily, r => ClosedRightFixture.Mark(r)));
        cases.Add(Fire(DiagnosticCodes.ClosedRightBlockClosing, "a marked rule with a block-closing Action", DeadlineFamily, All2(Set("/closedRight", true), Set("/match/trigger", ClosedRightTriggers.GivenUp)), "/blockClosingActions"));
        cases.Add(Quiet(DiagnosticCodes.ClosedRightBlockClosing, "a marked rule with closing Actions in its group only", DeadlineFamily, r => ClosedRightFixture.Mark(r)));
        cases.Add(Fire(DiagnosticCodes.ClosedRightTrigger, "a marked rule on another Action", DeadlineFamily, r => ClosedRightFixture.Mark(r, TriggerAction), "/match/trigger"));
        cases.Add(Quiet(DiagnosticCodes.ClosedRightTrigger, "a marked rule on the lapse for a missed answer", DeadlineFamily, r => ClosedRightFixture.Mark(r, ClosedRightTriggers.LapsedAnswer)));
        cases.Add(Fire(DiagnosticCodes.ClosingTriggerWithoutMarker, "an unmarked rule on a closing code", DeadlineFamily, Set("/match/trigger", ClosedRightTriggers.LapsedFee), "/match/trigger"));
        cases.Add(Quiet(DiagnosticCodes.ClosingTriggerWithoutMarker, "an unmarked rule on another system code", DeadlineFamily, Set("/match/trigger", "SYS.TASK.MISSED")));

        cases.AddRange(ReleaseCases.Build());
        return cases;
    }
}
