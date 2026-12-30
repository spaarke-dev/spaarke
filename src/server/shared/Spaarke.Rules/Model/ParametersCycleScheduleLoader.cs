using System.Text.Json;
using NodaTime;

namespace Spaarke.Rules.Model;

/// <summary>
/// Reads the <c>cycle</c> object of a CycleSchedule rule (<c>rule.schema.json</c> <c>$defs/cycle</c>) into the typed
/// <see cref="ParametersCycleSchedule"/> and reports every problem found. It checks the closed object, the types and ranges, and
/// the rules the schema states between fields: a base's fields follow its kind, <c>period</c> xor <c>instalments</c>, the
/// instruction trio together, <c>decisionFlow</c> exactly when a close mode is decision, <c>termCount</c> exactly for
/// <c>byTerms</c>, a roll calendar exactly unless the mode is <c>none</c>, and a stop that names its count or its fact.
/// </summary>
public static class ParametersCycleScheduleLoader
{
    /// <summary>Loads a cycle object from JSON text (the <c>cycle</c> value on its own).</summary>
    public static ContentLoadResult<ParametersCycleSchedule> Load(string json, string source = "")
    {
        var reader = new ContentReader(source);
        using var document = reader.Parse(json);
        ParametersCycleSchedule? cycle = null;
        if (document is not null && reader.IsObject(document.RootElement, string.Empty))
        {
            cycle = Read(reader, document.RootElement, string.Empty);
        }

        return new ContentLoadResult<ParametersCycleSchedule>(reader.ErrorCount == 0 ? cycle : null, reader.Diagnostics);
    }

    /// <summary>
    /// Loads the <c>cycle</c> element of a rule document the caller has already parsed. <paramref name="pointer"/> is where the
    /// element sits in that file (<c>/cycle</c> for a rule), so diagnostics point into the rule file.
    /// </summary>
    public static ContentLoadResult<ParametersCycleSchedule> Load(JsonElement cycle, string source = "", string pointer = "/cycle")
    {
        var reader = new ContentReader(source);
        ParametersCycleSchedule? result = null;
        if (reader.IsObject(cycle, pointer) && !reader.RejectInvalidStrings(cycle, pointer))
        {
            result = Read(reader, cycle, pointer);
        }

        return new ContentLoadResult<ParametersCycleSchedule>(reader.ErrorCount == 0 ? result : null, reader.Diagnostics);
    }

    private static ParametersCycleSchedule Read(ContentReader reader, JsonElement cycle, string pointer)
    {
        reader.Closed(
            cycle, pointer, "periodKind", "granularity", "base", "firstTermNumber", "firstTermOnOrAfter", "firstPeriod", "period", "instalments", "until", "grace",
            "windowOpenBefore", "graceAndWindowFrom", "endOfMonth", "roll", "startStageCodes", "accumulatedAtGrant", "termsPerBlock", "feeDependsOn",
            "inheritPaidTermsFromParent", "paidOtherChannelBeforeServiceStart", "appliesWhenCycleDate", "dueTaskType", "instructionTaskType",
            "instructionLead", "instructionCloseMode", "class", "gate", "closeMode", "decisionFlow", "reminders", "assignees");

        var periodKind = reader.Enum<ParametersCyclePeriodKind>(cycle, pointer, "periodKind");
        var granularity = reader.Enum<ParametersCycleGranularity>(cycle, pointer, "granularity");
        var baseDate = ReadBase(reader, cycle, pointer);
        var firstTerm = (int)reader.Integer(cycle, pointer, "firstTermNumber", 0, 100);
        var firstTermOnOrAfter = reader.OptionalString(cycle, pointer, "firstTermOnOrAfter", ContentPatterns.AssetDateFact, 1, 120);
        var firstPeriod = Period(reader, cycle, pointer, "firstPeriod", required: true) ?? default;

        var period = Period(reader, cycle, pointer, "period", required: false);
        var instalments = ReadInstalments(reader, cycle, pointer);
        if (ContentReader.Has(cycle, "period") == ContentReader.Has(cycle, "instalments"))
        {
            reader.Error("CYCLE-PERIOD-XOR", pointer, "a cycle declares exactly one of 'period' (regular recurrence) and 'instalments' (an explicit table)");
        }

        var until = ReadUntil(reader, cycle, pointer);

        ParametersCycleGrace? grace = null;
        if (cycle.TryGetProperty("grace", out var graceElement))
        {
            var gracePointer = ContentReader.Child(pointer, "grace");
            if (reader.IsObject(graceElement, gracePointer))
            {
                reader.Closed(graceElement, gracePointer, "period", "asTier");
                grace = new ParametersCycleGrace(Period(reader, graceElement, gracePointer, "period", required: true) ?? default, reader.Boolean(graceElement, gracePointer, "asTier"));
            }
        }

        var windowOpenBefore = Period(reader, cycle, pointer, "windowOpenBefore", required: false);
        var graceAndWindowFrom = reader.OptionalEnum<ParametersCycleDateOrigin>(cycle, pointer, "graceAndWindowFrom");
        var endOfMonth = reader.Boolean(cycle, pointer, "endOfMonth");
        var roll = ReadRoll(reader, cycle, pointer);
        var stages = reader.StringList(cycle, pointer, "startStageCodes", ContentPatterns.Code, 1, 10, unique: true, required: false, maxLength: 64);
        var accumulated = ReadAccumulated(reader, cycle, pointer);
        int? termsPerBlock = reader.OptionalInteger(cycle, pointer, "termsPerBlock", 2, 20) is { } blocks ? (int)blocks : null;
        var feeDependsOn = reader.EnumList<ParametersCycleFeeFactor>(cycle, pointer, "feeDependsOn", 1, 5, unique: true, required: false);
        var inherit = reader.ConstTrueFlag(cycle, pointer, "inheritPaidTermsFromParent");
        var paidOther = reader.ConstTrueFlag(cycle, pointer, "paidOtherChannelBeforeServiceStart");
        var range = ReadDateRange(reader, cycle, pointer);

        var dueTaskType = reader.String(cycle, pointer, "dueTaskType", ContentPatterns.DottedCode, 1, 100);
        var instructionTaskType = reader.OptionalString(cycle, pointer, "instructionTaskType", ContentPatterns.DottedCode, 1, 100);
        var instructionLead = Period(reader, cycle, pointer, "instructionLead", required: false);
        var instructionCloseMode = reader.OptionalEnum<ContentCloseMode>(cycle, pointer, "instructionCloseMode");
        if (ContentReader.Has(cycle, "instructionTaskType") != ContentReader.Has(cycle, "instructionLead")
            || ContentReader.Has(cycle, "instructionTaskType") != ContentReader.Has(cycle, "instructionCloseMode"))
        {
            reader.Error(
                "CYCLE-INSTRUCTION-FIELDS",
                pointer,
                "'instructionTaskType', 'instructionLead' and 'instructionCloseMode' are declared together or not at all");
        }

        var taskClass = reader.Enum<ContentTaskClass>(cycle, pointer, "class");
        var gate = reader.Enum<ContentGate>(cycle, pointer, "gate");
        var closeMode = reader.Enum<ContentCloseMode>(cycle, pointer, "closeMode");
        var decisionFlow = reader.OptionalString(cycle, pointer, "decisionFlow", ContentPatterns.Code, 1, 64);
        var needsFlow = closeMode == ContentCloseMode.Decision || instructionCloseMode == ContentCloseMode.Decision;
        if (needsFlow && !ContentReader.Has(cycle, "decisionFlow"))
        {
            reader.Error("CYCLE-DECISION-FLOW", pointer, "'decisionFlow' is required when a close mode is decision");
        }
        else if (!needsFlow && ContentReader.Has(cycle, "decisionFlow"))
        {
            reader.Error("CYCLE-DECISION-FLOW", ContentReader.Child(pointer, "decisionFlow"), "'decisionFlow' is only allowed when a close mode is decision");
        }

        var reminders = reader.OptionalString(cycle, pointer, "reminders", ContentPatterns.HyphenCode, 1, 64);
        var assignees = ReadAssignees(reader, cycle, pointer);

        return new ParametersCycleSchedule(
            periodKind, granularity, baseDate, firstTerm, firstPeriod, period, instalments, until, grace, windowOpenBefore, endOfMonth, roll, stages,
            accumulated, termsPerBlock, feeDependsOn, inherit, paidOther, range, dueTaskType, instructionTaskType, instructionLead,
            instructionCloseMode, taskClass, gate, closeMode, decisionFlow, reminders)
        {
            GraceAndWindowFrom = graceAndWindowFrom,
            FirstTermOnOrAfter = firstTermOnOrAfter,
            Assignees = assignees,
        };
    }

    /// <summary>
    /// Task 421: the optional slot-to-role map (rule schema <c>$defs/taskAssignees</c>): a closed object of the three slots, each a role code
    /// of the closed set, at least one slot. An unknown slot or role code is an error, as anywhere else in a rule.
    /// </summary>
    private static RuleTaskAssignees? ReadAssignees(ContentReader reader, JsonElement cycle, string pointer)
    {
        var path = ContentReader.Child(pointer, "assignees");
        if (!cycle.TryGetProperty("assignees", out var element) || !reader.IsObject(element, path))
        {
            return null;
        }

        reader.Closed(element, path, "assignedTo", "assignedTo1", "assignedTo2");
        var assignees = new RuleTaskAssignees
        {
            AssignedTo = reader.OptionalEnum<RuleAssigneeRole>(element, path, "assignedTo"),
            AssignedTo1 = reader.OptionalEnum<RuleAssigneeRole>(element, path, "assignedTo1"),
            AssignedTo2 = reader.OptionalEnum<RuleAssigneeRole>(element, path, "assignedTo2"),
        };
        if (!ContentReader.Has(element, "assignedTo") && !ContentReader.Has(element, "assignedTo1") && !ContentReader.Has(element, "assignedTo2"))
        {
            reader.Error("CYCLE-ASSIGNEES-EMPTY", path, "an assignee map names at least one slot; leave it out to map none");
        }

        return assignees;
    }

    private static ParametersPeriod? Period(ContentReader reader, JsonElement parent, string pointer, string name, bool required)
    {
        var path = ContentReader.Child(pointer, name);
        if (!parent.TryGetProperty(name, out var element))
        {
            if (required)
            {
                reader.Error("REQUIRED-PROPERTY", path, "required property '" + name + "' is missing");
            }

            return null;
        }

        var text = reader.StringValue(element, path, ContentPatterns.Period, 1, 16);
        return text is not null && ParametersPeriod.TryParse(text, out var period) ? period : null;
    }

    private static ParametersCycleBase ReadBase(ContentReader reader, JsonElement cycle, string pointer)
    {
        var path = ContentReader.Child(pointer, "base");
        if (!cycle.TryGetProperty("base", out var element))
        {
            reader.Error("REQUIRED-PROPERTY", path, "required property 'base' is missing");
            return new ParametersCycleBase(default, null, null, null);
        }

        if (!reader.IsObject(element, path))
        {
            return new ParametersCycleBase(default, null, null, null);
        }

        reader.Closed(element, path, "kind", "fact", "orElse", "shiftDays");
        var kind = reader.Enum<ParametersCycleBaseKind>(element, path, "kind");
        var fact = reader.OptionalString(element, path, "fact", ContentPatterns.AssetDateFact, 1, 120);
        var orElse = reader.OptionalString(element, path, "orElse", ContentPatterns.AssetDateFact, 1, 120);
        var shift = reader.OptionalInteger(element, path, "shiftDays", -31, 31);
        if (shift == 0)
        {
            reader.Error("RANGE", ContentReader.Child(path, "shiftDays"), "must not be 0; leave it out for no shift");
        }

        // Each base kind has its own required and forbidden fields (rule schema $defs/dateRefRules).
        var hasFact = ContentReader.Has(element, "fact");
        var hasOrElse = ContentReader.Has(element, "orElse");
        switch (kind)
        {
            case ParametersCycleBaseKind.ActionBaseDate when hasFact || hasOrElse:
                reader.Error("CYCLE-BASE-FIELDS", path, "an actionBaseDate base carries no 'fact' or 'orElse'");
                break;
            case ParametersCycleBaseKind.AssetDate when !hasFact || hasOrElse:
                reader.Error("CYCLE-BASE-FIELDS", path, "an assetDate base requires 'fact' and carries no 'orElse'");
                break;
            case ParametersCycleBaseKind.FirstNonEmpty when !hasFact || !hasOrElse:
                reader.Error("CYCLE-BASE-FIELDS", path, "a firstNonEmpty base requires both 'fact' and 'orElse'");
                break;
        }

        return new ParametersCycleBase(kind, fact, orElse, shift is { } days ? (int)days : null);
    }

    private static List<ParametersCycleInstalment> ReadInstalments(ContentReader reader, JsonElement cycle, string pointer)
    {
        var result = new List<ParametersCycleInstalment>();
        if (!reader.TryArray(cycle, pointer, "instalments", required: false, 1, 60, out var array))
        {
            return result;
        }

        var index = 0;
        foreach (var element in array.EnumerateArray())
        {
            var path = ContentReader.Child(ContentReader.Child(pointer, "instalments"), index);
            if (reader.IsObject(element, path))
            {
                reader.Closed(element, path, "term", "offset");
                result.Add(new ParametersCycleInstalment(
                    (int)reader.Integer(element, path, "term", 0, 100),
                    Period(reader, element, path, "offset", required: true) ?? default));
            }

            index++;
        }

        return result;
    }

    private static ParametersCycleUntil ReadUntil(ContentReader reader, JsonElement cycle, string pointer)
    {
        var path = ContentReader.Child(pointer, "until");
        if (!cycle.TryGetProperty("until", out var element))
        {
            reader.Error("REQUIRED-PROPERTY", path, "required property 'until' is missing: a series must stop (legacy G6)");
            return new ParametersCycleUntil(default, null, null);
        }

        if (!reader.IsObject(element, path))
        {
            return new ParametersCycleUntil(default, null, null);
        }

        reader.Closed(element, path, "kind", "count", "fact", "period");
        var kind = reader.Enum<ParametersCycleUntilKind>(element, path, "kind");
        var count = reader.OptionalInteger(element, path, "count", 1, 100);
        var fact = reader.OptionalString(element, path, "fact", ContentPatterns.AssetDateFact, 1, 120);
        var period = Period(reader, element, path, "period", required: false);
        var hasCount = ContentReader.Has(element, "count");
        var hasFact = ContentReader.Has(element, "fact");
        if (kind == ParametersCycleUntilKind.Count && (!hasCount || hasFact || ContentReader.Has(element, "period")))
        {
            reader.Error("CYCLE-UNTIL-FIELDS", path, "a count stop requires 'count' and carries no 'fact' and no 'period'");
        }
        else if (kind == ParametersCycleUntilKind.AssetDate && (!hasFact || hasCount))
        {
            reader.Error("CYCLE-UNTIL-FIELDS", path, "an assetDate stop requires 'fact' and carries no 'count'");
        }

        return new ParametersCycleUntil(kind, count is { } n ? (int)n : null, fact) { Period = period };
    }

    private static ParametersCycleRoll ReadRoll(ContentReader reader, JsonElement cycle, string pointer)
    {
        var path = ContentReader.Child(pointer, "roll");
        if (!cycle.TryGetProperty("roll", out var element))
        {
            reader.Error("REQUIRED-PROPERTY", path, "required property 'roll' is missing: every cycle states its roll explicitly");
            return new ParametersCycleRoll(default, null);
        }

        if (!reader.IsObject(element, path))
        {
            return new ParametersCycleRoll(default, null);
        }

        reader.Closed(element, path, "mode", "calendar");
        var mode = reader.Enum<ParametersCycleRollMode>(element, path, "mode");
        var calendar = reader.OptionalString(element, path, "calendar", ContentPatterns.CalendarId, 2, 32);
        var hasCalendar = ContentReader.Has(element, "calendar");
        if (mode == ParametersCycleRollMode.None && hasCalendar)
        {
            reader.Error("CYCLE-ROLL-CALENDAR", ContentReader.Child(path, "calendar"), "a roll of mode none carries no calendar");
        }
        else if (mode != ParametersCycleRollMode.None && !hasCalendar && ContentReader.Has(element, "mode"))
        {
            reader.Error("CYCLE-ROLL-CALENDAR", path, "a forward or backward roll requires 'calendar'");
        }

        return new ParametersCycleRoll(mode, calendar);
    }

    private static ParametersCycleAccumulatedAtGrant? ReadAccumulated(ContentReader reader, JsonElement cycle, string pointer)
    {
        var path = ContentReader.Child(pointer, "accumulatedAtGrant");
        if (!cycle.TryGetProperty("accumulatedAtGrant", out var element) || !reader.IsObject(element, path))
        {
            return null;
        }

        reader.Closed(element, path, "mode", "dueOffset", "termCount", "through", "endOfMonth");
        var mode = reader.Enum<ParametersCycleAccumulatedMode>(element, path, "mode");
        var dueOffset = Period(reader, element, path, "dueOffset", required: true) ?? default;
        var termCount = reader.OptionalInteger(element, path, "termCount", 1, 50);
        var hasTermCount = ContentReader.Has(element, "termCount");
        if (mode == ParametersCycleAccumulatedMode.ByTerms && !hasTermCount)
        {
            reader.Error("CYCLE-ACCUMULATED-TERMCOUNT", path, "mode byTerms requires 'termCount'");
        }
        else if (mode != ParametersCycleAccumulatedMode.ByTerms && hasTermCount)
        {
            reader.Error("CYCLE-ACCUMULATED-TERMCOUNT", ContentReader.Child(path, "termCount"), "'termCount' is only allowed with mode byTerms");
        }

        return new ParametersCycleAccumulatedAtGrant(mode, dueOffset, termCount is { } n ? (int)n : null)
        {
            Through = reader.OptionalEnum<ParametersCycleAccumulatedThrough>(element, path, "through"),
            EndOfMonth = reader.ConstTrueFlag(element, path, "endOfMonth"),
        };
    }

    private static ParametersCycleDateRange? ReadDateRange(ContentReader reader, JsonElement cycle, string pointer)
    {
        var path = ContentReader.Child(pointer, "appliesWhenCycleDate");
        if (!cycle.TryGetProperty("appliesWhenCycleDate", out var element) || !reader.IsObject(element, path))
        {
            return null;
        }

        reader.Closed(element, path, "from", "to");
        var from = reader.OptionalDate(element, path, "from");
        var to = reader.OptionalDate(element, path, "to");
        if (!ContentReader.Has(element, "from") && !ContentReader.Has(element, "to"))
        {
            reader.Error("CYCLE-DATE-RANGE-EMPTY", path, "a cycle-date range needs 'from', 'to', or both");
        }
        else if (from is { } start && to is { } end && end < start)
        {
            reader.Error("WINDOW-INVERTED", ContentReader.Child(path, "to"), "the range ends before it starts");
        }

        return new ParametersCycleDateRange(from, to);
    }
}
