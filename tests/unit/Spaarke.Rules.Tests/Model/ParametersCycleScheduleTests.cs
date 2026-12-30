using System.Text.Json;
using System.Text.Json.Nodes;
using NodaTime;
using Spaarke.Rules.Model;
using Xunit;

namespace Spaarke.Rules.Tests.Model;

/// <summary>
/// Task 102 (spec FR-04, design 6.5): the 14 Helios CycleSchedule parameters are typed members of <see cref="ParametersCycleSchedule"/>,
/// loaded from the <c>cycle</c> object of the task-001 rule examples, with the rules the schema states between fields.
/// </summary>
public class ParametersCycleScheduleTests
{
    private const string Maintenance = "rule.valid.cycle-schedule.json";
    private const string Helios = "rule.valid.cycle-schedule-helios.json";

    [Fact(DisplayName = "FR-04: all 14 CycleSchedule parameters are typed members, none a string or an untyped bag")]
    public void AllFourteenParametersAreTypedMembers()
    {
        var parameters = ParametersCycleSchedule.HeliosParameters;

        Assert.Equal(Enumerable.Range(1, 14), parameters.Select(p => p.Number));
        var untyped = new[] { typeof(string), typeof(object), typeof(JsonElement), typeof(JsonNode), typeof(Dictionary<string, object>) };
        foreach (var parameter in parameters)
        {
            Assert.NotEmpty(parameter.Members);
            foreach (var member in parameter.Members)
            {
                var property = typeof(ParametersCycleSchedule).GetProperty(member);
                Assert.True(property is not null, "parameter " + parameter.Number + " names member " + member + ", which does not exist");
                Assert.DoesNotContain(property!.PropertyType, untyped);
            }
        }

        // Parameter 14 has two members (14a and 14b); the others have one, except 4 (a period or a table of instalments).
        Assert.Equal(2, parameters[13].Members.Count);
        Assert.Equal(2, parameters[3].Members.Count);
        Assert.Equal(12, parameters.Count(p => p.Members.Count == 1));
    }

    [Fact(DisplayName = "FR-04: the Helios example loads and carries every one of the 14 parameters, typed")]
    public void HeliosExampleCarriesAllFourteenParameters()
    {
        var cycle = LoadCycle(Helios, out var result);

        Assert.True(result.Succeeded, string.Join("; ", result.Diagnostics));
        Assert.Empty(result.Diagnostics);

        // 1 base date, first non-empty
        Assert.Equal(ParametersCycleBaseKind.FirstNonEmpty, cycle.Base.Kind);
        Assert.Equal("asset.dates.filing", cycle.Base.Fact);
        Assert.Equal("asset.parent.dates.filing", cycle.Base.OrElse);
        Assert.Null(cycle.Base.ShiftDays);

        // 2 first instance, 3 first term number, 4 recurrence, 5 stop
        Assert.Equal(new ParametersPeriod(1, 0, 0), cycle.FirstPeriod);
        Assert.Equal(1, cycle.FirstTermNumber);
        Assert.Equal(new ParametersPeriod(1, 0, 0), cycle.Period);
        Assert.Empty(cycle.Instalments);
        Assert.Equal(ParametersCycleUntilKind.AssetDate, cycle.Until.Kind);
        Assert.Equal("asset.dates.filing", cycle.Until.Fact);
        Assert.Equal(new ParametersPeriod(20, 0, 0), cycle.Until.Period);
        Assert.Null(cycle.Until.Count);

        // 6 grace, 7 window open, 8 end of month, 9 roll
        Assert.Equal(new ParametersCycleGrace(new ParametersPeriod(0, 6, 0), AsTier: false), cycle.Grace);
        Assert.Equal(new ParametersPeriod(0, 3, 0), cycle.WindowOpenBefore);
        Assert.True(cycle.EndOfMonth);
        Assert.Equal(new ParametersCycleRoll(ParametersCycleRollMode.Forward, "IMPI"), cycle.Roll);
        Assert.Equal(ParametersCycleDateOrigin.Anchor, cycle.GraceAndWindowFrom); // R4c-3, stated explicitly in the example

        // 10 start stage, 11 accumulated at grant, 12 blocks, 13 fee depends on, 14 parent inheritance and other channel
        Assert.Equal(["GRANTED"], cycle.StartStageCodes);
        Assert.Equal(new ParametersCycleAccumulatedAtGrant(ParametersCycleAccumulatedMode.ToGrantDate, new ParametersPeriod(0, 2, 0), null), cycle.AccumulatedAtGrant);
        Assert.Equal(5, cycle.TermsPerBlock);
        Assert.Equal([ParametersCycleFeeFactor.Claims], cycle.FeeDependsOn);
        Assert.True(cycle.InheritPaidTermsFromParent);
        Assert.True(cycle.PaidOtherChannelBeforeServiceStart);

        // The rest of the cycle object
        Assert.Equal(ParametersCyclePeriodKind.Annuity, cycle.PeriodKind);
        Assert.Equal(ParametersCycleGranularity.Right, cycle.Granularity);
        Assert.Equal(new ParametersCycleDateRange(new LocalDate(2020, 11, 5), null), cycle.AppliesWhenCycleDate);
        Assert.Equal("PAT.ANNUITY.PAY", cycle.DueTaskType);
        Assert.Equal("PAT.ANNUITY.INSTRUCT", cycle.InstructionTaskType);
        Assert.Equal(new ParametersPeriod(0, 1, 0), cycle.InstructionLead);
        Assert.Equal(ContentCloseMode.Decision, cycle.InstructionCloseMode);
        Assert.Equal("RENEWAL_PAY_OR_ABANDON", cycle.DecisionFlow);
        Assert.Equal(ContentTaskClass.Mandatory, cycle.Class);
        Assert.Equal(ContentGate.Auto, cycle.Gate);
        Assert.Equal(ContentCloseMode.Quick, cycle.CloseMode);
        Assert.Equal("STD-ANNUITY", cycle.Reminders);
    }

    [Fact(DisplayName = "FR-04: the US maintenance-fee cycle loads (first period, recurrence, count stop, grace as a tier)")]
    public void MaintenanceExampleLoads()
    {
        var cycle = LoadCycle(Maintenance, out var result);

        Assert.True(result.Succeeded, string.Join("; ", result.Diagnostics));
        Assert.Equal(ParametersCyclePeriodKind.Maintenance, cycle.PeriodKind);
        Assert.Equal(new ParametersCycleBase(ParametersCycleBaseKind.AssetDate, "asset.dates.grant", null, null), cycle.Base);
        Assert.Equal(new ParametersPeriod(3, 6, 0), cycle.FirstPeriod);
        Assert.Equal(42, cycle.FirstPeriod.TotalMonths);
        Assert.Equal(new ParametersPeriod(4, 0, 0), cycle.Period);
        Assert.Equal(new ParametersCycleUntil(ParametersCycleUntilKind.Count, 3, null), cycle.Until);
        Assert.True(cycle.Grace!.AsTier);
        Assert.False(cycle.EndOfMonth);
        Assert.Equal("USPTO", cycle.Roll.Calendar);
        Assert.Equal([ParametersCycleFeeFactor.EntitySize], cycle.FeeDependsOn);
        Assert.False(cycle.InheritPaidTermsFromParent);
        Assert.False(cycle.PaidOtherChannelBeforeServiceStart);
        Assert.Null(cycle.AccumulatedAtGrant);
        Assert.Null(cycle.TermsPerBlock);
        Assert.Null(cycle.DecisionFlow);
        Assert.Null(cycle.GraceAndWindowFrom); // absent: read as anchor, written back absent (R4c-3)
    }

    [Fact(DisplayName = "405al: the first term by a date and a stop a period after a date load typed; both are optional")]
    public void FirstTermAndStopPeriodLoad()
    {
        var loaded = ParametersCycleScheduleLoader.Load(EditCycle(Maintenance, c =>
        {
            c["firstTermOnOrAfter"] = "asset.dates.grant";
            c["until"] = JsonNode.Parse("{\"kind\":\"assetDate\",\"fact\":\"asset.dates.filing\",\"period\":\"P20Y\"}");
        }));

        Assert.True(loaded.Succeeded, string.Join("; ", loaded.Diagnostics));
        Assert.Equal("asset.dates.grant", loaded.Value!.FirstTermOnOrAfter);
        Assert.Equal(new ParametersCycleUntil(ParametersCycleUntilKind.AssetDate, null, "asset.dates.filing") { Period = new ParametersPeriod(20, 0, 0) }, loaded.Value.Until);

        Assert.Null(LoadCycle(Maintenance, out _).FirstTermOnOrAfter);
        Assert.Null(LoadCycle(Maintenance, out _).Until.Period);
    }

    [Fact(DisplayName = "405al negative: a first-term date that is no asset date, a period on a count stop, a period without its fact or in another spelling, is not loaded")]
    public void FirstTermAndStopPeriodAreChecked()
    {
        Assert.Equal("PATTERN", Only(Maintenance, c => c["firstTermOnOrAfter"] = "asset.status.stageCode"));
        Assert.Equal("TYPE-MISMATCH", Only(Maintenance, c => c["firstTermOnOrAfter"] = true));
        Assert.Equal("CYCLE-UNTIL-FIELDS", Only(Maintenance, c => c["until"]!["period"] = "P20Y"));
        Assert.Equal("CYCLE-UNTIL-FIELDS", Only(Helios, c => c["until"]!.AsObject().Remove("fact")));
        Assert.Equal("PATTERN", Only(Helios, c => c["until"]!["period"] = "P240M"));
        Assert.Equal("UNKNOWN-PROPERTY", Only(Helios, c => c["until"]!["plus"] = "P20Y"));
    }

    [Fact(DisplayName = "405am: which terms the payment after the grant takes, and its month end, load typed; both are optional and stay absent")]
    public void PaymentAfterTheGrantLoads()
    {
        ParametersCycleAccumulatedAtGrant Load(string json) => ParametersCycleScheduleLoader.Load(EditCycle(Maintenance, c => c["accumulatedAtGrant"] = JsonNode.Parse(json))).Value!.AccumulatedAtGrant!;

        var both = Load("{\"mode\":\"toGrantDate\",\"dueOffset\":\"P3M\",\"through\":\"dueDay\",\"endOfMonth\":true}");
        Assert.Equal((ParametersCycleAccumulatedThrough.DueDay, true), (both.Through, both.EndOfMonth));
        Assert.Equal(ParametersCycleAccumulatedThrough.Grant, Load("{\"mode\":\"toGrantDate\",\"dueOffset\":\"P3M\",\"through\":\"grant\"}").Through);
        var neither = Load("{\"mode\":\"toGrantDate\",\"dueOffset\":\"P3M\"}");
        Assert.Equal((null, false), (neither.Through, neither.EndOfMonth));

        Assert.Equal("UNKNOWN-VALUE", Only(Helios, c => c["accumulatedAtGrant"]!["through"] = "later"));
        Assert.Equal("TYPE-MISMATCH", Only(Helios, c => c["accumulatedAtGrant"]!["through"] = true));
        Assert.Equal("CONST", Only(Helios, c => c["accumulatedAtGrant"]!["endOfMonth"] = false));
    }

    [Fact(DisplayName = "Negative: a cycle with no stop is not loaded (legacy G6: no unbounded series), at the rule file's own pointer")]
    public void CycleWithoutUntilFails()
    {
        var cycle = LoadCycleElement("rule.invalid.cycle-without-until.json", out var result);

        Assert.Null(result.Value);
        Assert.Null(cycle);
        var error = Assert.Single(result.Errors);
        Assert.Equal("REQUIRED-PROPERTY", error.Id);
        Assert.Equal("/cycle/until", error.Pointer);
        Assert.Equal("rule.invalid.cycle-without-until.json#/cycle/until", error.Location);
    }

    [Fact(DisplayName = "Task 421: the cycle's assignee map loads by role code and is optional")]
    public void AssigneesLoad()
    {
        var mapped = ParametersCycleScheduleLoader.Load(EditCycle(Maintenance, c => c["assignees"] = JsonNode.Parse(
            "{\"assignedTo\":\"assignedAttorney1\",\"assignedTo1\":\"assignedParalegal2\",\"assignedTo2\":\"assignedToExternal\"}")));

        Assert.True(mapped.Succeeded, string.Join("; ", mapped.Diagnostics));
        Assert.Equal(RuleAssigneeRole.AssignedAttorney1, mapped.Value!.Assignees!.AssignedTo);
        Assert.Equal(RuleAssigneeRole.AssignedParalegal2, mapped.Value.Assignees.AssignedTo1);
        Assert.Equal(RuleAssigneeRole.AssignedToExternal, mapped.Value.Assignees.AssignedTo2);
        Assert.Null(LoadCycle(Maintenance, out _).Assignees);
    }

    [Fact(DisplayName = "Task 421 negative: an assignee role outside the closed set, an unknown slot, or an empty map is not loaded")]
    public void AssigneesAreClosed()
    {
        Assert.Equal("UNKNOWN-VALUE", Only(Maintenance, c => c["assignees"] = JsonNode.Parse("{\"assignedTo\":\"assignedLawFirm1\"}")));
        Assert.Equal("UNKNOWN-VALUE", Only(Maintenance, c => c["assignees"] = JsonNode.Parse("{\"assignedTo\":\"sprk_assignedattorney1\"}")));
        Assert.Equal("UNKNOWN-VALUE", Only(Maintenance, c => c["assignees"] = JsonNode.Parse("{\"assignedTo1\":\"0b0c2f53-8d2e-4f8b-9a43-3e0d6b0f6c11\"}")));
        Assert.Equal("UNKNOWN-PROPERTY", Only(Maintenance, c => c["assignees"] = JsonNode.Parse("{\"assignedTo\":\"assignedAttorney1\",\"assignedTo3\":\"assignedAttorney1\"}")));
        Assert.Equal("CYCLE-ASSIGNEES-EMPTY", Only(Maintenance, c => c["assignees"] = new JsonObject()));
    }

    [Fact(DisplayName = "FR-04: the instalment table replaces the period; both or neither is an error")]
    public void PeriodXorInstalments()
    {
        var table = EditCycle(Maintenance, cycle =>
        {
            cycle.Remove("period");
            cycle["instalments"] = JsonNode.Parse("[{\"term\":1,\"offset\":\"P3Y6M\"},{\"term\":2,\"offset\":\"P7Y6M\"},{\"term\":3,\"offset\":\"P11Y6M\"}]");
        });
        var both = EditCycle(Maintenance, cycle => cycle["instalments"] = JsonNode.Parse("[{\"term\":1,\"offset\":\"P3Y6M\"}]"));
        var neither = EditCycle(Maintenance, cycle => cycle.Remove("period"));

        var loaded = ParametersCycleScheduleLoader.Load(table).Value!;
        Assert.Null(loaded.Period);
        Assert.Equal([1, 2, 3], loaded.Instalments.Select(i => i.Term));
        Assert.Equal(new ParametersPeriod(11, 6, 0), loaded.Instalments[2].Offset);
        Assert.Equal("CYCLE-PERIOD-XOR", Assert.Single(ParametersCycleScheduleLoader.Load(both).Errors).Id);
        Assert.Equal("CYCLE-PERIOD-XOR", Assert.Single(ParametersCycleScheduleLoader.Load(neither).Errors).Id);
    }

    [Fact(DisplayName = "FR-04: the fields between parameters follow the schema (base kind, roll calendar, stop, decision flow, accumulation, instruction trio)")]
    public void CrossFieldRules()
    {
        Assert.Equal("CYCLE-BASE-FIELDS", Only(Maintenance, c => c["base"]!["orElse"] = "asset.dates.filing"));
        Assert.Equal("CYCLE-BASE-FIELDS", Only(Maintenance, c => c["base"]!.AsObject().Remove("fact")));
        Assert.Equal("CYCLE-BASE-FIELDS", Only(Helios, c => c["base"]!.AsObject().Remove("orElse")));
        Assert.Equal("CYCLE-BASE-FIELDS", Only(Maintenance, c => c["base"]!["kind"] = "actionBaseDate"));
        Assert.Equal("CYCLE-ROLL-CALENDAR", Only(Maintenance, c => c["roll"]!["mode"] = "none"));
        Assert.Equal("CYCLE-ROLL-CALENDAR", Only(Maintenance, c => c["roll"]!.AsObject().Remove("calendar")));
        Assert.Equal("CYCLE-UNTIL-FIELDS", Only(Maintenance, c => c["until"]!["fact"] = "asset.dates.expiry"));
        Assert.Equal("CYCLE-UNTIL-FIELDS", Only(Helios, c => c["until"]!["count"] = 3));
        Assert.Equal("CYCLE-DECISION-FLOW", Only(Maintenance, c => c["closeMode"] = "decision"));
        Assert.Equal("CYCLE-DECISION-FLOW", Only(Helios, c => c.Remove("decisionFlow")));
        Assert.Equal("CYCLE-DECISION-FLOW", Only(Maintenance, c => c["decisionFlow"] = "RENEWAL_PAY_OR_ABANDON"));
        Assert.Equal("CYCLE-ACCUMULATED-TERMCOUNT", Only(Helios, c => c["accumulatedAtGrant"]!["mode"] = "byTerms"));
        Assert.Equal("CYCLE-ACCUMULATED-TERMCOUNT", Only(Helios, c => c["accumulatedAtGrant"]!["termCount"] = 2));
        Assert.Equal("CYCLE-INSTRUCTION-FIELDS", Only(Helios, c => c.Remove("instructionLead")));
        Assert.Equal("CYCLE-DATE-RANGE-EMPTY", Only(Helios, c => c["appliesWhenCycleDate"] = new JsonObject()));
    }

    [Fact(DisplayName = "FR-04: ranges, units and flags: out-of-range numbers, non-canonical periods, unknown members and false flags are reported")]
    public void RangesAndSpellings()
    {
        Assert.Equal("RANGE", Only(Maintenance, c => c["firstTermNumber"] = 101));
        Assert.Equal("RANGE", Only(Helios, c => c["termsPerBlock"] = 1));
        Assert.Equal("RANGE", Only(Helios, c => c["termsPerBlock"] = 21));
        Assert.Equal("PATTERN", Only(Maintenance, c => c["firstPeriod"] = "P42M"));
        Assert.Equal("PATTERN", Only(Maintenance, c => c["windowOpenBefore"] = "six months"));
        Assert.Equal("UNKNOWN-VALUE", Only(Maintenance, c => c["periodKind"] = "RENEWAL"));
        Assert.Equal("UNKNOWN-VALUE", Only(Maintenance, c => c["roll"]!["mode"] = "sideways"));
        Assert.Equal("UNKNOWN-PROPERTY", Only(Maintenance, c => c["colour"] = "red"));
        Assert.Equal("CONST", Only(Helios, c => c["inheritPaidTermsFromParent"] = false));
        Assert.Equal("TYPE-MISMATCH", Only(Maintenance, c => c["endOfMonth"] = "no"));
        Assert.Equal("RANGE", Only(Helios, c => c["base"]!["shiftDays"] = 0));
        Assert.Equal("DUPLICATE-ITEM", Only(Maintenance, c => c["startStageCodes"] = JsonNode.Parse("[\"GRANTED\",\"GRANTED\"]")));
        Assert.Equal("ITEM-COUNT", Only(Maintenance, c => c["feeDependsOn"] = new JsonArray()));
    }

    [Fact(DisplayName = "FR-04: the shiftDays variant of the base (Helios 'Filing Date (-1 Day)') loads typed")]
    public void ShiftDaysVariant()
    {
        var json = EditCycle(Maintenance, c => c["base"]!["shiftDays"] = -1);

        var cycle = ParametersCycleScheduleLoader.Load(json).Value!;

        Assert.Equal(-1, cycle.Base.ShiftDays);
    }

    private static ParametersCycleSchedule LoadCycle(string file, out ContentLoadResult<ParametersCycleSchedule> result)
    {
        var cycle = LoadCycleElement(file, out result);
        return cycle ?? result.Value!;
    }

    private static ParametersCycleSchedule? LoadCycleElement(string file, out ContentLoadResult<ParametersCycleSchedule> result)
    {
        using var document = JsonDocument.Parse(CatalogExampleFiles.Read(file));
        result = ParametersCycleScheduleLoader.Load(document.RootElement.GetProperty("cycle"), file);
        return result.Value;
    }

    private static string EditCycle(string file, Action<JsonObject> edit)
    {
        var rule = JsonNode.Parse(CatalogExampleFiles.Read(file))!.AsObject();
        var cycle = rule["cycle"]!.AsObject();
        edit(cycle);
        return cycle.ToJsonString();
    }

    /// <summary>Edits the cycle of an example, loads it, and returns the id of its one error.</summary>
    private static string Only(string file, Action<JsonObject> edit)
    {
        var result = ParametersCycleScheduleLoader.Load(EditCycle(file, edit));
        Assert.Null(result.Value);
        return Assert.Single(result.Errors).Id;
    }
}
