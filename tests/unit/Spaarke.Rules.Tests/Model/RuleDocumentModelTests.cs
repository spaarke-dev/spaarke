using System.Text.Json;
using System.Text.Json.Nodes;
using NodaTime;
using Spaarke.Rules.Canonical;
using Spaarke.Rules.Model;
using Xunit;

namespace Spaarke.Rules.Tests.Model;

/// <summary>
/// What the typed model holds for the five rule types, for the reserved names and for the two open sets (task 101, task 008
/// hand-off: domain and match.trigger are open sets with a specific diagnostic, never a crash).
/// </summary>
public class RuleDocumentModelTests
{
    private const string Family = "rule.valid.deadline-family.json";
    private const string ClosedByAction = "rule.valid.deadline-family-closed-by-action.json";
    private const string Watch = "rule.valid.watch.json";
    private const string Cycle = "rule.valid.cycle-schedule.json";
    private const string HeliosCycle = "rule.valid.cycle-schedule-helios.json";
    private const string FieldDerivation = "rule.valid.field-derivation.json";
    private const string Notice = "rule.valid.notice.json";
    private const string Synthetic = "rule.valid.synthetic-operator-coverage.json";

    private static RuleDocument Load(string file) => RuleJson.Parse(RuleTestContent.ReadExample(file));

    // ── The five rule types ──────────────────────────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "Each rule type loads as its type, carrying its own part and none of the others")]
    [InlineData(Family, RuleType.DeadlineFamily)]
    [InlineData(ClosedByAction, RuleType.DeadlineFamily)]
    [InlineData(Watch, RuleType.Watch)]
    [InlineData(Cycle, RuleType.CycleSchedule)]
    [InlineData(HeliosCycle, RuleType.CycleSchedule)]
    [InlineData(FieldDerivation, RuleType.FieldDerivation)]
    [InlineData(Notice, RuleType.Notice)]
    public void EachRuleTypeCarriesItsOwnPart(string file, RuleType type)
    {
        var document = Load(file);

        Assert.Equal(type, document.RuleType);
        Assert.Equal(type == RuleType.DeadlineFamily, document.Members is not null && document.ClosureGroups is not null);
        Assert.Equal(type == RuleType.Watch, document.Watch is not null);
        Assert.Equal(type == RuleType.CycleSchedule, document.Cycle is not null);
        Assert.Equal(type is RuleType.FieldDerivation or RuleType.Notice, document.Outcomes is not null);
    }

    // ── Stage (task 606b): optional, a closed set of six, browsing metadata ──────────────────────────────────────────────────

    [Fact(DisplayName = "Stage: absent means not declared (null, no default); present is the typed stage and writes back under its schema spelling")]
    public void StageIsOptionalAndTyped()
    {
        var staged = Load(Watch);
        var unstaged = Load(Family);

        Assert.Equal(RuleStage.Prosecution, staged.Stage);
        Assert.Null(unstaged.Stage);
        Assert.Contains("\"stage\":\"PROSECUTION\"", System.Text.Encoding.UTF8.GetString(RuleJson.Serialize(staged)), StringComparison.Ordinal);
        Assert.DoesNotContain("\"stage\"", System.Text.Encoding.UTF8.GetString(RuleJson.Serialize(unstaged)), StringComparison.Ordinal);
    }

    [Fact(DisplayName = "Stage: the schema's six spellings load, round-trip through RuleStageNames, and are exactly the legacy classification")]
    public void EveryStageSpellingLoads()
    {
        var names = new[] { "FILING", "PROSECUTION", "GRANT", "MAINTENANCE", "APPEALS", "FORMALITIES" };
        Assert.Equal(names, RuleStageNames.All);

        foreach (var name in names)
        {
            var node = RuleTestContent.LoadNode(Watch);
            node["stage"] = name;
            var document = RuleJson.Parse(RuleTestContent.Text(node));

            Assert.Equal(name, RuleStageNames.ToSchemaName(document.Stage!.Value));
            Assert.True(RuleStageNames.TryParse(name.ToLowerInvariant(), out var parsed));
            Assert.Equal(document.Stage, parsed);
        }

        Assert.False(RuleStageNames.TryParse("PENDING", out _));
        Assert.False(RuleStageNames.TryParse(null, out _));
    }

    [Fact(DisplayName = "Stage: changing it changes the rule's content hash (it is content, so a release cut with stages is a new release)")]
    public void StageIsContent()
    {
        var node = RuleTestContent.LoadNode(Watch);
        var withStage = ContentHash.OfCanonicalBytes(CanonicalJson.Canonicalize(System.Text.Encoding.UTF8.GetBytes(node.ToJsonString())));
        node["stage"] = "GRANT";
        var other = ContentHash.OfCanonicalBytes(CanonicalJson.Canonicalize(System.Text.Encoding.UTF8.GetBytes(node.ToJsonString())));

        Assert.NotEqual(withStage, other);
    }

    [Fact(DisplayName = "DeadlineFamily: header, match, task block, closure groups and block-closing Actions are typed")]
    public void DeadlineFamilyIsTyped()
    {
        var document = Load(Family);

        Assert.Equal("US-PAT-OA-NONFINAL", document.RuleKey);
        Assert.Equal(1, document.Version);
        Assert.Equal(ContentAssurance.MigratedDraft, document.Assurance);
        Assert.Equal([88, 67, 68, 69, 544, 633], document.MigratedFrom);
        Assert.Equal(RuleMigrationConfidence.Medium, document.MigrationConfidence);
        Assert.Equal(["SV-01", "SV-03"], document.Gaps);
        Assert.Equal(new LocalDate(2020, 1, 1), document.Effective.From);
        Assert.Null(document.Effective.To);
        Assert.Equal(RuleGoverningDateKind.ActionBaseDate, document.GoverningDate.Kind);
        Assert.Equal(["US"], document.Scope.Offices);
        Assert.Equal([ContentIpType.Patent], document.Scope.IpTypes);
        Assert.Equal(RuleHitPolicy.Unique, document.HitPolicy);
        Assert.Null(document.Priority);

        Assert.Equal(["US.PAT.OA.NONFINAL.MAILED"], Assert.IsType<ActionTypeTrigger>(document.Match.Trigger).Codes);
        var inTest = Assert.IsType<InTest>(document.Match.Tests[0]);
        Assert.Equal("asset.status.lifecycle", inTest.Attr);
        Assert.Equal("PENDING", Assert.Single(inTest.Values).Text);
        var notIn = Assert.IsType<NotInTest>(document.Match.Tests[1]);
        Assert.True(notIn.MatchesNull);

        Assert.Equal(7, document.Members!.Count);
        var ssp = document.Members[0];
        Assert.Equal("ssp", ssp.Key);
        Assert.Equal(ContentTaskClass.Mandatory, ssp.Class);
        Assert.Equal(ContentCloseMode.Confirm, ssp.CloseMode);
        Assert.IsType<TriggerActivation>(ssp.Activation);
        Assert.Equal("bar", ssp.FinalDueMember);
        Assert.Collection(
            ssp.Formula,
            step => Assert.Equal(RuleDateRefKind.ActionBaseDate, Assert.IsType<AnchorStep>(step).Kind),
            step => Assert.Equal("P3M", Assert.IsType<PlusStep>(step).Period),
            step =>
            {
                var roll = Assert.IsType<RollStep>(step);
                Assert.Equal(RuleRollMode.Forward, roll.Mode);
                Assert.Equal("USPTO", roll.Calendar);
            });

        var internalTarget = Assert.IsType<AnchorStep>(document.Members[4].Formula[0]);
        Assert.Equal(RuleDateRefKind.MemberDate, internalTarget.Kind);
        Assert.Equal("ssp", internalTarget.Member);
        Assert.Equal(RuleMemberDateKind.Due, internalTarget.Date);
        Assert.Equal(RuleDateBasis.Computed, internalTarget.Basis);
        Assert.Equal(RuleRollMode.Backward, Assert.IsType<RollStep>(document.Members[4].Formula[2]).Mode);

        var response = document.ClosureGroups![0];
        Assert.Equal(RuleClosurePolicy.FirstCompletes, response.Policy);
        Assert.Equal(ContentGate.Confirm, response.CloseGate);
        Assert.True(response.Inferred);
        Assert.Equal(ContentCompletionOutcome.Extended, response.ClosingActions![1].CloseOutcome);
        Assert.Equal(RuleClosingTarget.EarliestOpen, response.ClosingActions[1].Target);
        Assert.Equal(RuleClosurePolicy.Each, document.ClosureGroups[1].Policy);
        Assert.Null(document.ClosureGroups[1].ClosingActions);

        Assert.Equal(ContentCompletionOutcome.NotApplicable, Assert.Single(document.BlockClosingActions!).CloseOutcome);
        Assert.Equal(2, document.Sources.Count);
        Assert.Equal(ContentCitationPart.Offset, document.Sources[0].Part);
        Assert.Equal("bar", document.Sources[0].Member);
    }

    [Fact(DisplayName = "DeadlineFamily with closedByAction: Priority, a Missed remedy, a cap, a decision close and a boolean test are typed")]
    public void ClosedByActionIsTyped()
    {
        var document = Load(ClosedByAction);

        Assert.Equal(RuleHitPolicy.Priority, document.HitPolicy);
        Assert.Equal(20, document.Priority);
        Assert.True(Assert.IsType<BoolTest>(Assert.Single(document.Match.Tests)).Value);

        var decision = document.Members![1];
        Assert.Equal(ContentCloseMode.Decision, decision.CloseMode);
        Assert.Equal("CONTINUATION_FILING", decision.DecisionFlow);
        var cap = Assert.IsType<CapStep>(decision.Formula[2]);
        Assert.Equal(RuleDateRefKind.AssetDate, cap.Kind);
        Assert.Equal("asset.dates.grant", cap.Fact);
        Assert.Equal(RuleWhenNull.Ignore, cap.WhenNull);

        var remedy = document.Members[2];
        Assert.Equal("issueFee", Assert.IsType<MissedActivation>(remedy.Activation).Member);
        Assert.Equal(RuleDateBasis.Rolled, Assert.IsType<AnchorStep>(remedy.Formula[0]).Basis);

        Assert.Equal(RuleClosurePolicy.ClosedByAction, document.ClosureGroups![0].Policy);
        Assert.Equal(RuleClosingTarget.AllOpen, Assert.Single(document.ClosureGroups[0].ClosingActions!).Target);
        Assert.True(document.Members[0].Terminal);
    }

    [Fact(DisplayName = "Watch: the watch body and a parameterised period are typed")]
    public void WatchIsTyped()
    {
        var document = Load(Watch);
        var watch = document.Watch!;

        Assert.Equal("DES.HAGUE.REFUSAL.WATCH", watch.TaskType);
        Assert.Equal(ContentCloseMode.Quick, watch.CloseMode);
        Assert.Equal("HAGUE.REFUSAL_PERIOD", Assert.IsType<PlusStep>(watch.Formula[1]).Param);
        Assert.Null(Assert.IsType<PlusStep>(watch.Formula[1]).Period);
        Assert.Equal(["WO.DES.GRANT_STATEMENT.RECEIVED"], watch.ConfirmingActions);
        Assert.Equal("SYS.HAGUE.REFUSAL_PERIOD.LAPSED", watch.LapseAction);
        Assert.Null(watch.Reminders);
        Assert.Equal([ContentIpType.Design], document.Scope.IpTypes);
    }

    [Fact(DisplayName = "CycleSchedule: all 14 Helios parameters are typed members")]
    public void CycleScheduleHasAllFourteenParameters()
    {
        var cycle = Load(HeliosCycle).Cycle!;

        Assert.Equal(ParametersCyclePeriodKind.Annuity, cycle.PeriodKind);
        Assert.Equal(ParametersCycleGranularity.Right, cycle.Granularity);
        Assert.Equal(ParametersCycleBaseKind.FirstNonEmpty, cycle.Base.Kind);                   // 1 base
        Assert.Equal("asset.parent.dates.filing", cycle.Base.OrElse);
        Assert.Equal("P1Y", cycle.FirstPeriod.Text);                                           // 2 first instance
        Assert.Equal(1, cycle.FirstTermNumber);                                            // 3 first term
        Assert.Equal("P1Y", cycle.Period!.Value.Text);                                                // 4 recurrence
        Assert.Equal(ParametersCycleUntilKind.AssetDate, cycle.Until.Kind);                      // 5 stop
        Assert.Equal("asset.dates.filing", cycle.Until.Fact);
        Assert.Equal("P20Y", cycle.Until.Period!.Value.Text);
        Assert.Equal(new ParametersCycleGrace(ParametersPeriod.Parse("P6M"), false), cycle.Grace);  // 6 grace
        Assert.Equal("P3M", cycle.WindowOpenBefore!.Value.Text);                                      // 7 window open
        Assert.True(cycle.EndOfMonth);                                                     // 8 end of month
        Assert.Equal(ParametersCycleRollMode.Forward, cycle.Roll.Mode);                              // 9 roll
        Assert.Equal("IMPI", cycle.Roll.Calendar);
        Assert.Equal(["GRANTED"], cycle.StartStageCodes);                                  // 10 start stage
        Assert.Equal(ParametersCycleAccumulatedMode.ToGrantDate, cycle.AccumulatedAtGrant!.Mode); // 11 accumulated at grant
        Assert.Equal("P2M", cycle.AccumulatedAtGrant.DueOffset.Text);
        Assert.Equal(5, cycle.TermsPerBlock);                                              // 12 blocks
        Assert.Equal([ParametersCycleFeeFactor.Claims], cycle.FeeDependsOn);                     // 13 fee depends on
        Assert.True(cycle.InheritPaidTermsFromParent);                                     // 14a parent inheritance
        Assert.True(cycle.PaidOtherChannelBeforeServiceStart);                             // 14b another channel

        Assert.Equal(new LocalDate(2020, 11, 5), cycle.AppliesWhenCycleDate!.From);
        Assert.Null(cycle.AppliesWhenCycleDate.To);
        Assert.Equal("PAT.ANNUITY.INSTRUCT", cycle.InstructionTaskType);
        Assert.Equal(ContentCloseMode.Decision, cycle.InstructionCloseMode);
        Assert.Equal("RENEWAL_PAY_OR_ABANDON", cycle.DecisionFlow);
        Assert.Equal("STD-ANNUITY", cycle.Reminders);
        Assert.Empty(Load(HeliosCycle).Sources); // an empty array is kept, not dropped
        Assert.Equal(ContentAssurance.HeliosDraft, Load(HeliosCycle).Assurance);
        Assert.Equal(["hip_country:MX"], Load(HeliosCycle).HeliosFrom);
    }

    [Fact(DisplayName = "CycleSchedule (US maintenance fees): a count stop, a grace tier and an unset optional are typed")]
    public void UsMaintenanceCycleIsTyped()
    {
        var cycle = Load(Cycle).Cycle!;

        Assert.Equal(ParametersCycleUntilKind.Count, cycle.Until.Kind);
        Assert.NotNull(cycle.Until.Count);
        Assert.Null(cycle.AccumulatedAtGrant);
        Assert.False(cycle.InheritPaidTermsFromParent);
        Assert.Null(cycle.InstructionTaskType);
    }

    [Fact(DisplayName = "CycleSchedule: an irregular series (instalments instead of a period) is typed, and round-trips to the bytes it was read from")]
    public void AnInstalmentCycleRoundTrips()
    {
        var node = RuleTestContent.LoadNode(HeliosCycle);
        node["cycle"]!.AsObject().Remove("period");
        node["cycle"]!["instalments"] = new JsonArray(
            new JsonObject { ["term"] = 1, ["offset"] = "P1Y" },
            new JsonObject { ["term"] = 2, ["offset"] = "P2Y6M" },
            new JsonObject { ["term"] = 4, ["offset"] = "P30D" });
        var json = RuleTestContent.Text(node);

        var cycle = RuleJson.Parse(json).Cycle!;

        Assert.Null(cycle.Period);
        Assert.Equal(["P1Y", "P2Y6M", "P30D"], cycle.Instalments.Select(i => i.Offset.Text));
        Assert.Equal([1, 2, 4], cycle.Instalments.Select(i => i.Term));
        Assert.Equal(CanonicalJson.Canonicalize(json), CanonicalJson.Serialize(RuleJson.Parse(json)));
    }

    [Fact(DisplayName = "405al: the first term by a date and a stop a period after a date round-trip to the bytes they were read from")]
    public void FirstTermAndStopPeriodRoundTrip()
    {
        var node = RuleTestContent.LoadNode(Cycle);
        node["cycle"]!["firstTermOnOrAfter"] = "asset.dates.grant";
        node["cycle"]!["until"] = new JsonObject { ["kind"] = "assetDate", ["fact"] = "asset.dates.filing", ["period"] = "P20Y" };
        var json = RuleTestContent.Text(node);

        Assert.Equal(CanonicalJson.CanonicalizeToString(json), System.Text.Encoding.UTF8.GetString(CanonicalJson.Serialize(RuleJson.Parse(json))));
    }

    [Theory(DisplayName = "405am: the payment after the grant round-trips to the bytes it was read from, with each optional member, with both and with none")]
    [InlineData("")]
    [InlineData(",\"through\":\"grant\"")]
    [InlineData(",\"through\":\"dueDay\"")]
    [InlineData(",\"endOfMonth\":true")]
    [InlineData(",\"through\":\"dueDay\",\"endOfMonth\":true")]
    public void PaymentAfterTheGrantRoundTrips(string members)
    {
        var node = RuleTestContent.LoadNode(Cycle);
        node["cycle"]!["accumulatedAtGrant"] = JsonNode.Parse("{\"mode\":\"toGrantDate\",\"dueOffset\":\"P3M\"" + members + "}");
        var json = RuleTestContent.Text(node);

        Assert.Equal(CanonicalJson.CanonicalizeToString(json), System.Text.Encoding.UTF8.GetString(CanonicalJson.Serialize(RuleJson.Parse(json))));
    }

    [Fact(DisplayName = "CycleSchedule: an optional flag or list that is absent stays absent, and endOfMonth false is written")]
    public void AbsentCycleMembersStayAbsent()
    {
        var node = RuleTestContent.LoadNode(Cycle);
        node["cycle"]!["endOfMonth"] = false;
        var json = RuleTestContent.Text(node);

        var written = JsonNode.Parse(System.Text.Encoding.UTF8.GetString(CanonicalJson.Serialize(RuleJson.Parse(json))))!["cycle"]!.AsObject();

        Assert.False(written["endOfMonth"]!.GetValue<bool>());
        Assert.Equal(
            JsonNode.Parse(CanonicalJson.CanonicalizeToString(json))!["cycle"]!.AsObject().Select(p => p.Key).Order(StringComparer.Ordinal),
            written.Select(p => p.Key).Order(StringComparer.Ordinal));
    }

    [Theory(DisplayName = "CycleSchedule: the loader's rules between cycle fields are enforced at load, with a pointer into the rule file")]
    [InlineData("count-without-count", "/cycle/until", "CYCLE-UNTIL-FIELDS")]
    [InlineData("period-and-instalments", "/cycle", "CYCLE-PERIOD-XOR")]
    [InlineData("noncanonical-period", "/cycle/period", "P12M")]
    [InlineData("decision-flow-missing", "/cycle", "CYCLE-DECISION-FLOW")]
    [InlineData("roll-none-with-calendar", "/cycle/roll/calendar", "CYCLE-ROLL-CALENDAR")]
    public void CycleFieldRulesAreEnforcedAtLoad(string defect, string pointer, string mention)
    {
        var node = RuleTestContent.LoadNode(HeliosCycle);
        var cycle = node["cycle"]!.AsObject();
        switch (defect)
        {
            case "count-without-count":
                cycle["until"] = new JsonObject { ["kind"] = "count" };
                break;
            case "period-and-instalments":
                cycle["instalments"] = new JsonArray(new JsonObject { ["term"] = 1, ["offset"] = "P1Y" });
                break;
            case "noncanonical-period":
                cycle["period"] = "P12M";
                break;
            case "decision-flow-missing":
                cycle.Remove("decisionFlow");
                break;
            case "roll-none-with-calendar":
                cycle["roll"] = new JsonObject { ["mode"] = "none", ["calendar"] = "IMPI" };
                break;
        }

        var ex = Assert.Throws<RuleModelException>(() => RuleJson.Parse(RuleTestContent.Text(node)));

        Assert.Equal(pointer, ex.Pointer);
        Assert.Contains(mention, ex.Message, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "CycleSchedule: every defect of the cycle is listed in the one exception, not only the first")]
    public void AllCycleDefectsAreReported()
    {
        var node = RuleTestContent.LoadNode(HeliosCycle);
        node["cycle"]!["period"] = "P12M";
        node["cycle"]!["until"] = new JsonObject { ["kind"] = "count" };

        var ex = Assert.Throws<RuleModelException>(() => RuleJson.Parse(RuleTestContent.Text(node)));

        Assert.Contains("/cycle/period", ex.Detail, StringComparison.Ordinal);
        Assert.Contains("/cycle/until", ex.Detail, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "FieldDerivation: a code literal, a date formula and a range test with a date bound are typed")]
    public void FieldDerivationIsTyped()
    {
        var document = Load(FieldDerivation);

        var range = Assert.IsType<RangeTest>(document.Match.Tests[1]);
        Assert.Equal(new LocalDate(1995, 6, 8), range.Min!.Value.Date);
        Assert.Null(range.Min.Value.Integer);
        Assert.Null(range.Max);
        Assert.True(range.MinInclusive);
        Assert.Null(range.MaxInclusive);

        var code = Assert.IsType<UpdateFieldOutcome>(document.Outcomes![0]);
        Assert.Equal(RuleValueKind.Code, code.ValueKind);
        Assert.Equal("GRANTED", code.Value!.Value.Text);
        Assert.Null(code.Formula);

        var date = Assert.IsType<UpdateFieldOutcome>(document.Outcomes[1]);
        Assert.Equal(RuleValueKind.Date, date.ValueKind);
        Assert.Null(date.Value);
        Assert.Equal(3, date.Formula!.Count);
        Assert.All(document.Outcomes, o => Assert.Equal(ContentGate.Confirm, ((RuleGatedOutcome)o).Gate));
    }

    [Fact(DisplayName = "Notice: a notification and a draft external email are typed")]
    public void NoticeIsTyped()
    {
        var outcomes = Load(Notice).Outcomes!;

        var notify = Assert.IsType<NotifyOutcome>(outcomes[0]);
        Assert.Equal(RuleNotifyChannel.InApp, notify.Channel);
        Assert.Equal("assignedAttorney1", notify.RecipientRole);
        var email = Assert.IsType<EmailOutcome>(outcomes[1]);
        Assert.Equal(ContentGate.Draft, email.Gate);
        Assert.True(email.External);
    }

    [Fact(DisplayName = "The synthetic example holds every operator, anchor kind and activation of the closed set")]
    public void TheSyntheticExampleCoversTheClosedSets()
    {
        var document = Load(Synthetic);
        var steps = document.Members!.SelectMany(m => m.Formula).ToList();

        var operators = steps.Select(s => s.Op).Distinct().Order(StringComparer.Ordinal).ToList();
        Assert.Equal(
            new[] { "anchor", "anniversary", "cap", "earliestOf", "endOfMonth", "graceAfter", "latestOf", "minus", "notificationFiction", "plus", "roll", "shiftDays", "window" },
            operators);

        var anchorKinds = steps.OfType<AnchorStep>().Select(a => a.Kind.ToString()).Distinct().Order(StringComparer.Ordinal).ToList();
        Assert.Equal(
            new[] { "ActionBaseDate", "AssetDate", "FirstNonEmpty", "MemberDate", "RuleOutput" },
            anchorKinds);
        Assert.Contains(steps.OfType<LatestOfStep>(), s => s.Kind == RuleDateRefKind.LinkDate);

        Assert.Equal(
            new[] { "action", "outcome", "trigger" },
            document.Members!.Select(m => m.Activation.On).Distinct().Order(StringComparer.Ordinal));
        Assert.Equal(
            new[] { "Backward", "Forward", "None" },
            steps.OfType<RollStep>().Select(r => r.Mode.ToString()).Distinct().Order(StringComparer.Ordinal));
        Assert.Equal(["isNull", "range"], document.Match.Tests.Select(t => t.Test).Order(StringComparer.Ordinal));
    }

    // ── Reserved names ───────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "Reserved: plusBusinessDays (the 001 example) deserialises to a reserved marker at its step")]
    public void PlusBusinessDaysIsAReservedMarker()
    {
        var document = Load("rule.invalid.reserved-plus-business-days.json");

        var step = Assert.IsType<ReservedPlusBusinessDaysStep>(document.Members![0].Formula[1]);
        Assert.Equal("plusBusinessDays", step.Op);
        Assert.Equal("P10D", step.Fields!["period"].GetString());

        var marker = Assert.Single(RuleMarkers.Find(document));
        Assert.Equal(RuleMarkerKind.ReservedOperator, marker.Kind);
        Assert.Equal("/members/0/formula/1", marker.Pointer);
        Assert.Equal("plusBusinessDays", marker.Name);
    }

    [Theory(DisplayName = "Reserved: every reserved operator is a marker type, and a marker round-trips to the bytes it was read from")]
    [InlineData("plusBusinessDays", typeof(ReservedPlusBusinessDaysStep))]
    [InlineData("nextFixedDate", typeof(ReservedNextFixedDateStep))]
    [InlineData("statedPeriod", typeof(ReservedStatedPeriodStep))]
    public void EveryReservedOperatorIsAMarker(string op, Type markerType)
    {
        var node = RuleTestContent.LoadNode(Family);
        node["members"]![0]!["formula"]![1] = new JsonObject { ["op"] = op, ["month"] = 6, ["day"] = 30, ["note"] = "kept verbatim" };
        var json = RuleTestContent.Text(node);

        var document = RuleJson.Parse(json);

        Assert.IsType(markerType, document.Members![0].Formula[1]);
        Assert.Equal(op, Assert.Single(RuleMarkers.Find(document)).Name);
        Assert.Equal(CanonicalJson.Canonicalize(json), CanonicalJson.Serialize(document));
    }

    [Fact(DisplayName = "Reserved: the anchor kind actionFactDate (the 001 example) deserialises, and is reported at its kind")]
    public void ActionFactDateIsAReservedKind()
    {
        var document = Load("rule.invalid.reserved-action-fact-date.json");

        var anchor = Assert.IsType<AnchorStep>(document.Members![0].Formula[0]);
        Assert.Equal(RuleDateRefKind.ActionFactDate, anchor.Kind);

        var marker = Assert.Single(RuleMarkers.Find(document));
        Assert.Equal(RuleMarkerKind.ReservedAnchorKind, marker.Kind);
        Assert.Equal("/members/0/formula/0/kind", marker.Pointer);
    }

    [Fact(DisplayName = "Reserved: the reserved kind is also found on a bounded operator")]
    public void ActionFactDateIsFoundOnABoundedOperator()
    {
        var node = RuleTestContent.LoadNode(ClosedByAction);
        node["members"]![1]!["formula"]![2]!["kind"] = "actionFactDate";

        var marker = Assert.Single(RuleMarkers.Find(RuleJson.Parse(RuleTestContent.Text(node))));

        Assert.Equal(RuleMarkerKind.ReservedAnchorKind, marker.Kind);
        Assert.Equal("/members/1/formula/2/kind", marker.Pointer);
    }

    [Theory(DisplayName = "Reserved: an outcome type reserved in v1 deserialises to a marker and round-trips")]
    [InlineData("UpdateRecordFamily", typeof(ReservedUpdateRecordFamilyOutcome))]
    [InlineData("CalendarEntry", typeof(ReservedCalendarEntryOutcome))]
    [InlineData("CreateTodo", typeof(ReservedCreateTodoOutcome))]
    public void EveryReservedOutcomeTypeIsAMarker(string type, Type markerType)
    {
        var node = RuleTestContent.LoadNode(Notice);
        node["outcomes"]![1] = new JsonObject { ["type"] = type, ["gate"] = "Auto", ["title"] = "kept verbatim" };
        var json = RuleTestContent.Text(node);

        var document = RuleJson.Parse(json);

        Assert.IsType(markerType, document.Outcomes![1]);
        var marker = Assert.Single(RuleMarkers.Find(document));
        Assert.Equal(RuleMarkerKind.ReservedOutcomeType, marker.Kind);
        Assert.Equal("/outcomes/1", marker.Pointer);
        Assert.Equal(type, marker.Name);
        Assert.Equal(CanonicalJson.Canonicalize(json), CanonicalJson.Serialize(document));
    }

    [Fact(DisplayName = "Reserved: a reserved operator inside an outcome formula is found at its pointer")]
    public void AReservedOperatorInAnOutcomeFormulaIsFound()
    {
        var node = RuleTestContent.LoadNode(FieldDerivation);
        node["outcomes"]![1]!["formula"]![1] = new JsonObject { ["op"] = "statedPeriod" };

        var marker = Assert.Single(RuleMarkers.Find(RuleJson.Parse(RuleTestContent.Text(node))));

        Assert.Equal("/outcomes/1/formula/1", marker.Pointer);
    }

    [Fact(DisplayName = "Reserved: a reserved operator in a Watch formula is found at its pointer")]
    public void AReservedOperatorInAWatchIsFound()
    {
        var node = RuleTestContent.LoadNode(Watch);
        node["watch"]!["formula"]![1] = new JsonObject { ["op"] = "nextFixedDate" };

        Assert.Equal("/watch/formula/1", Assert.Single(RuleMarkers.Find(RuleJson.Parse(RuleTestContent.Text(node)))).Pointer);
    }

    // ── Open sets ────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "Open set: the known domain is Docketing and has no diagnostic")]
    public void TheKnownDomainHasNoDiagnostic()
    {
        var domain = Load(Family).Domain;

        Assert.True(domain.IsKnown);
        Assert.Null(domain.UnknownDiagnostic);
        Assert.Equal([RuleDomainName.Docketing], RuleDomainName.Known);
    }

    [Fact(DisplayName = "Open set: an unknown domain loads (it is not a closed enum) and gets a specific diagnostic")]
    public void AnUnknownDomainGetsASpecificDiagnostic()
    {
        var node = RuleTestContent.LoadNode(Family);
        node["domain"] = "Todo";

        var document = RuleJson.Parse(RuleTestContent.Text(node));

        Assert.Equal("Todo", document.Domain.Value);
        Assert.False(document.Domain.IsKnown);
        var marker = Assert.Single(RuleMarkers.Find(document));
        Assert.Equal(RuleMarkerKind.UnknownDomain, marker.Kind);
        Assert.Equal("/domain", marker.Pointer);
        Assert.Contains("'Todo'", marker.Message, StringComparison.Ordinal);
        Assert.Contains("Docketing", marker.Message, StringComparison.Ordinal);
    }

    [Theory(DisplayName = "Open set: a domain name is case-sensitive, so 'docketing' is unknown")]
    [InlineData("docketing")]
    [InlineData("DOCKETING")]
    [InlineData("")]
    public void ADomainNameIsCaseSensitive(string domain)
    {
        Assert.False(new RuleDomainName(domain).IsKnown);
    }

    [Fact(DisplayName = "Open set: an unknown domain still round-trips to the canonical bytes it was read from")]
    public void AnUnknownDomainRoundTrips()
    {
        var node = RuleTestContent.LoadNode(Family);
        node["domain"] = "Todo";
        var json = RuleTestContent.Text(node);

        Assert.Equal(CanonicalJson.Canonicalize(json), CanonicalJson.Serialize(RuleJson.Parse(json)));
    }

    [Theory(DisplayName = "Open set: a trigger of a shape this build does not know loads, is flagged with a specific diagnostic, and round-trips")]
    [InlineData("{\"kind\":\"schedule\",\"cadence\":\"daily\"}")]
    [InlineData("[\"US.PAT.A\",42]")]
    [InlineData("42")]
    [InlineData("true")]
    public void UnknownShape_IsStillRefused(string trigger)
    {
        var node = RuleTestContent.LoadNode(Family);
        node["match"]!["trigger"] = JsonNode.Parse(trigger);
        var json = RuleTestContent.Text(node);

        var document = RuleJson.Parse(json);

        var unrecognized = Assert.IsType<UnrecognizedTrigger>(document.Match.Trigger);
        Assert.False(unrecognized.IsKnown);
        var marker = Assert.Single(RuleMarkers.Find(document));
        Assert.Equal(RuleMarkerKind.UnknownTrigger, marker.Kind);
        Assert.Equal("/match/trigger", marker.Pointer);
        Assert.Contains("Action type code", marker.Message, StringComparison.Ordinal);
        Assert.Equal(CanonicalJson.Canonicalize(json), CanonicalJson.Serialize(document));
        Assert.Equal(JsonSerializer.Deserialize<JsonElement>(trigger).GetRawText(), unrecognized.Raw.GetRawText());
    }

    // ── The trigger as a list (task 405ad, rule 18) ──────────────────────────────────────────────────────────────────────

    /// <summary>A cycle rule whose trigger is <paramref name="trigger"/> (JSON).</summary>
    private static string CycleWithTrigger(string trigger)
    {
        var node = RuleTestContent.LoadNode(Cycle);
        node["match"]!["trigger"] = JsonNode.Parse(trigger);
        return RuleTestContent.Text(node);
    }

    [Fact(DisplayName = "405ad: a rule with one trigger is written as the plain code, with the bytes and the hash it was read with")]
    public void SingleTrigger_KeepsItsBytesAndHash()
    {
        var json = RuleTestContent.ReadExample(Cycle);

        var written = CanonicalJson.Serialize(RuleJson.Parse(json));

        Assert.Equal(CanonicalJson.Canonicalize(json), written);
        Assert.Contains("\"trigger\":\"US.PAT.GRANTED\"", System.Text.Encoding.UTF8.GetString(written), StringComparison.Ordinal);
        Assert.Equal("sha256:cbf477c243f459fae882ca39e1d9e888283ea457e8a10f36c1e3cb183b327000", ContentHash.OfCanonicalBytes(written));
    }

    [Fact(DisplayName = "405ad: a list of two different codes is a known trigger with both codes, in the order they were written, and round-trips")]
    public void ListOfTwo_IsReadAndRoundTrips()
    {
        var json = CycleWithTrigger("[\"US.PAT.B\",\"US.PAT.A\"]");

        var document = RuleJson.Parse(json);

        Assert.Equal(["US.PAT.B", "US.PAT.A"], Assert.IsType<ActionTypeTrigger>(document.Match.Trigger).Codes);
        Assert.Empty(RuleMarkers.Find(document));
        Assert.Equal(CanonicalJson.Canonicalize(json), CanonicalJson.Serialize(document));
        Assert.Contains("\"trigger\":[\"US.PAT.B\",\"US.PAT.A\"]", System.Text.Encoding.UTF8.GetString(CanonicalJson.Serialize(document)), StringComparison.Ordinal);
    }

    [Fact(DisplayName = "405ad: a list of one code is refused; one trigger is written as the code itself")]
    public void ListOfOne_IsRefused() => TriggerListIsRefused("[\"US.PAT.A\"]", "is written as the code itself");

    [Fact(DisplayName = "405ad: an empty list is refused")]
    public void EmptyList_IsRefused() => TriggerListIsRefused("[]", "names no Action type code");

    [Theory(DisplayName = "405ad: a list that repeats a code is refused, and the message names the code")]
    [InlineData("[\"US.PAT.A\",\"US.PAT.A\"]")]
    [InlineData("[\"US.PAT.A\",\"US.PAT.B\",\"US.PAT.A\"]")]
    public void SameCodeTwice_IsRefused(string trigger) => TriggerListIsRefused(trigger, "names 'US.PAT.A' more than once");

    private static void TriggerListIsRefused(string trigger, string reason)
    {
        var refused = Assert.Throws<RuleModelException>(() => RuleJson.Parse(CycleWithTrigger(trigger)));

        Assert.Equal("/match/trigger", refused.Pointer);
        Assert.Contains(reason, refused.Message, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "Open set: an Action type code trigger is known and has no diagnostic")]
    public void AnActionTypeCodeTriggerIsKnown()
    {
        var trigger = Load(Family).Match.Trigger;

        Assert.True(trigger.IsKnown);
        Assert.Null(trigger.UnknownDiagnostic);
    }

    [Fact(DisplayName = "Markers: a document with a reserved operator, an unknown domain and an unknown trigger reports all three, in document order")]
    public void MarkersAreReportedInDocumentOrder()
    {
        var node = RuleTestContent.LoadNode(Family);
        node["domain"] = "Todo";
        node["match"]!["trigger"] = JsonNode.Parse("{\"kind\":\"schedule\"}");
        node["members"]![0]!["formula"]![1] = new JsonObject { ["op"] = "plusBusinessDays", ["period"] = "P10D" };

        var markers = RuleMarkers.Find(RuleJson.Parse(RuleTestContent.Text(node)));

        Assert.Equal(
            [RuleMarkerKind.UnknownDomain, RuleMarkerKind.UnknownTrigger, RuleMarkerKind.ReservedOperator],
            markers.Select(m => m.Kind));
    }

    // ── Printing ─────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "Printing: a record that holds a date prints it in ISO form under every thread culture (NFR-01)")]
    [InlineData("th-TH")]   // Buddhist calendar: 2558
    [InlineData("ar-SA")]   // Umm al-Qura calendar
    [InlineData("fa-IR")]
    [InlineData("sv-SE")]
    [InlineData("en-US")]
    [InlineData("")]
    public void RecordsPrintDatesInIsoForm(string culture)
    {
        var effective = new RuleEffective { From = new LocalDate(2015, 5, 13) };
        var closed = new RuleEffective { From = new LocalDate(2015, 5, 13), To = new LocalDate(2030, 1, 2) };
        var range = new ParametersCycleDateRange(new LocalDate(2020, 11, 5), null);
        var dateBound = RuleBound.FromDate(new LocalDate(1995, 6, 8));
        var integerBound = RuleBound.FromInteger(-42);

        var text = Canonical.CultureScope.Run(culture, () => new[] { effective.ToString(), closed.ToString(), range.ToString(), dateBound.ToString(), integerBound.ToString() });

        Assert.Equal("RuleEffective { From = 2015-05-13, To = null }", text[0]);
        Assert.Equal("RuleEffective { From = 2015-05-13, To = 2030-01-02 }", text[1]);
        Assert.Equal("ParametersCycleDateRange { From = 2020-11-05, To = null }", text[2]);
        Assert.Equal("RuleBound { Date = 1995-06-08, Integer = null }", text[3]);
        Assert.Equal("RuleBound { Date = null, Integer = -42 }", text[4]);
    }

    // ── Equality and immutability ────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "A document is a record: 'with' changes one value and leaves the original")]
    public void ADocumentIsAnImmutableRecord()
    {
        var original = Load(Family);

        var next = original with { Version = 2 };

        Assert.Equal(1, original.Version);
        Assert.Equal(2, next.Version);
        Assert.NotEqual(ContentHash.Compute(original), ContentHash.Compute(next));
    }
}
