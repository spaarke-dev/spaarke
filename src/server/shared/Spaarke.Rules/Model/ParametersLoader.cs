using System.Text.Json;
using NodaTime;

namespace Spaarke.Rules.Model;

/// <summary>
/// Loads one parameter-set file (<c>parameters.schema.json</c>) into a <see cref="ParametersDocument"/> and reports every problem
/// found. Pure: JSON text in, document and diagnostics out.
/// </summary>
/// <remarks>
/// Beyond the schema's structure it checks: every value has the parameter's declared type (a period is the canonical spelling,
/// never a phrase); windows for the same office do not overlap (<c>PARAMS-WINDOW-OVERLAP</c>); a value's <c>source</c> names an
/// authority in the set's <c>sources</c>; a parameter code or reminder-set code is defined once; and the assurance rules
/// (migrated-draft needs <c>migratedFrom</c>, helios-draft needs <c>heliosFrom</c>, authored-draft needs at least one source).
/// </remarks>
public static class ParametersLoader
{
    /// <summary>Loads a parameter set from JSON text. <paramref name="source"/> names the file in diagnostics (may be empty).</summary>
    public static ContentLoadResult<ParametersDocument> Load(string json, string source = "")
    {
        var reader = new ContentReader(source);
        using var document = reader.Parse(json);
        ParametersDocument? set = null;
        if (document is not null && reader.IsObject(document.RootElement, string.Empty))
        {
            set = Read(reader, document.RootElement);
        }

        return new ContentLoadResult<ParametersDocument>(reader.ErrorCount == 0 ? set : null, reader.Diagnostics);
    }

    private static ParametersDocument Read(ContentReader reader, JsonElement root)
    {
        reader.Closed(
            root, string.Empty, "schemaVersion", "parameterSetId", "description", "assurance", "migratedFrom", "heliosFrom", "gaps", "sources",
            "parameters", "reminderSets");
        reader.SchemaVersion(root);

        var id = reader.String(root, string.Empty, "parameterSetId", ContentPatterns.HyphenCode, 1, 64);
        var description = reader.OptionalString(root, string.Empty, "description", null, 1, 2000);
        var assurance = reader.Assurance(root);
        var migratedFrom = reader.MigratedFrom(root, string.Empty);
        var heliosFrom = reader.HeliosFrom(root, string.Empty);
        var gaps = reader.Gaps(root, string.Empty);
        var sources = reader.Citations(root, string.Empty, "sources", required: true, 100);

        if (assurance == ContentAssurance.MigratedDraft && !ContentReader.Has(root, "migratedFrom"))
        {
            reader.Error("REQUIRED-PROPERTY", "/migratedFrom", "assurance migrated-draft requires 'migratedFrom' (the legacy rule ids)");
        }
        else if (assurance == ContentAssurance.HeliosDraft && !ContentReader.Has(root, "heliosFrom"))
        {
            reader.Error("REQUIRED-PROPERTY", "/heliosFrom", "assurance helios-draft requires 'heliosFrom' (the Helios seed references)");
        }
        else if (assurance == ContentAssurance.AuthoredDraft && ContentReader.Has(root, "sources") && sources.Count == 0)
        {
            reader.Error("PARAMS-SOURCES-REQUIRED", "/sources", "assurance authored-draft requires at least one source");
        }

        // Without a readable sources array there is nothing to resolve a source against; the missing array is already reported.
        HashSet<string>? authorities = ContentReader.Has(root, "sources") ? new HashSet<string>(sources.Select(s => s.AuthorityCode), StringComparer.Ordinal) : null;

        var parameters = new List<ParametersDefinition>();
        if (reader.TryArray(root, string.Empty, "parameters", required: false, 1, 500, out var parameterArray))
        {
            var firstIndexByCode = new Dictionary<string, int>(StringComparer.Ordinal);
            var index = 0;
            foreach (var item in parameterArray.EnumerateArray())
            {
                var pointer = ContentReader.Child(ContentReader.Child(string.Empty, "parameters"), index);
                var parameter = ReadParameter(reader, item, pointer, authorities);
                parameters.Add(parameter);
                if (parameter.Code.Length > 0)
                {
                    if (firstIndexByCode.TryGetValue(parameter.Code, out var first))
                    {
                        reader.Error(
                            "PARAMS-DUPLICATE-CODE",
                            ContentReader.Child(pointer, "code"),
                            "parameter code '" + parameter.Code + "' is already defined at " + ContentReader.Child(ContentReader.Child(ContentReader.Child(string.Empty, "parameters"), first), "code"),
                            parameter.Code);
                    }
                    else
                    {
                        firstIndexByCode.Add(parameter.Code, index);
                    }
                }

                index++;
            }
        }

        var reminderSets = new List<ParametersReminderSet>();
        if (reader.TryArray(root, string.Empty, "reminderSets", required: false, 1, 100, out var setArray))
        {
            var firstIndexByCode = new Dictionary<string, int>(StringComparer.Ordinal);
            var index = 0;
            foreach (var item in setArray.EnumerateArray())
            {
                var pointer = ContentReader.Child(ContentReader.Child(string.Empty, "reminderSets"), index);
                var reminderSet = ReadReminderSet(reader, item, pointer);
                reminderSets.Add(reminderSet);
                if (reminderSet.Code.Length > 0)
                {
                    if (firstIndexByCode.TryGetValue(reminderSet.Code, out var first))
                    {
                        reader.Error(
                            "PARAMS-DUPLICATE-CODE",
                            ContentReader.Child(pointer, "code"),
                            "reminder set code '" + reminderSet.Code + "' is already defined at " + ContentReader.Child(ContentReader.Child(ContentReader.Child(string.Empty, "reminderSets"), first), "code"),
                            reminderSet.Code);
                    }
                    else
                    {
                        firstIndexByCode.Add(reminderSet.Code, index);
                    }
                }

                index++;
            }
        }

        if (!ContentReader.Has(root, "parameters") && !ContentReader.Has(root, "reminderSets"))
        {
            reader.Error("PARAMS-EMPTY", string.Empty, "a parameter set needs 'parameters', 'reminderSets', or both");
        }

        return new ParametersDocument(id, description, assurance, migratedFrom, heliosFrom, gaps, sources, parameters, reminderSets);
    }

    private static ParametersDefinition ReadParameter(ContentReader reader, JsonElement item, string pointer, HashSet<string>? authorities)
    {
        if (!reader.IsObject(item, pointer))
        {
            return new ParametersDefinition(string.Empty, default, null, []);
        }

        reader.Closed(item, pointer, "code", "valueType", "description", "values");
        var code = reader.String(item, pointer, "code", ContentPatterns.DottedCode, 1, 100);
        var valueType = reader.Enum<ParametersValueType>(item, pointer, "valueType");
        var description = reader.OptionalString(item, pointer, "description", null, 1, 2000);

        var values = new List<ParametersValue>();
        if (reader.TryArray(item, pointer, "values", required: true, 1, 1000, out var array))
        {
            var index = 0;
            foreach (var element in array.EnumerateArray())
            {
                values.Add(ReadValue(reader, element, ContentReader.Child(ContentReader.Child(pointer, "values"), index), valueType, code, authorities));
                index++;
            }

            CheckWindows(reader, values, pointer, code);
        }

        return new ParametersDefinition(code, valueType, description, values);
    }

    private static ParametersValue ReadValue(
        ContentReader reader, JsonElement element, string pointer, ParametersValueType valueType, string parameterCode, HashSet<string>? authorities)
    {
        var empty = new ParametersCodeValue(string.Empty);
        if (!reader.IsObject(element, pointer))
        {
            return new ParametersValue(string.Empty, new ContentEffective(default, null), empty, null, false);
        }

        reader.Closed(element, pointer, "office", "effectiveFrom", "effectiveTo", "value", "source", "provisional");
        var office = reader.String(element, pointer, "office", ContentPatterns.OfficeOrAny, 1, 3);
        var from = reader.Date(element, pointer, "effectiveFrom");
        var to = reader.OptionalDate(element, pointer, "effectiveTo");
        if (to is { } end && end < from)
        {
            reader.Error("WINDOW-INVERTED", ContentReader.Child(pointer, "effectiveTo"), "the window ends before it starts", parameterCode);
        }

        var typed = ReadTypedValue(reader, element, pointer, valueType) ?? empty;
        var authority = reader.OptionalString(element, pointer, "source", ContentPatterns.AuthorityCode, 1, 64);
        if (authority is not null && authorities is not null && !authorities.Contains(authority))
        {
            reader.Error(
                "PARAMS-UNKNOWN-SOURCE",
                ContentReader.Child(pointer, "source"),
                "source '" + authority + "' is not an authorityCode in this set's sources",
                parameterCode);
        }

        return new ParametersValue(office, new ContentEffective(from, to), typed, authority, reader.ConstTrueFlag(element, pointer, "provisional"));
    }

    private static ParametersTypedValue? ReadTypedValue(ContentReader reader, JsonElement element, string pointer, ParametersValueType valueType)
    {
        var valuePointer = ContentReader.Child(pointer, "value");
        if (!element.TryGetProperty("value", out var value))
        {
            reader.Error("REQUIRED-PROPERTY", valuePointer, "required property 'value' is missing");
            return null;
        }

        switch (valueType)
        {
            case ParametersValueType.Period:
                {
                    var text = reader.StringValue(value, valuePointer, null, 1, 16);
                    if (text is null)
                    {
                        return null;
                    }

                    if (ParametersPeriod.TryParse(text, out var period))
                    {
                        return new ParametersPeriodValue(period);
                    }

                    reader.Error("PATTERN", valuePointer, "'" + ContentReader.Truncate(text) + "' is not a " + ContentPatterns.Period.Name + " (P3Y6M, P6M or P30D)");
                    return null;
                }

            case ParametersValueType.Integer:
                return reader.IntegerValue(value, valuePointer, long.MinValue, long.MaxValue) is { } number ? new ParametersIntegerValue(number) : null;

            case ParametersValueType.Date:
                return reader.DateValue(value, valuePointer) is { } date ? new ParametersDateValue(date) : null;

            case ParametersValueType.Boolean:
                return reader.BooleanValue(value, valuePointer) is { } flag ? new ParametersBooleanValue(flag) : null;

            default:
                return reader.StringValue(value, valuePointer, ContentPatterns.Code, 1, 64) is { } code ? new ParametersCodeValue(code) : null;
        }
    }

    /// <summary>Windows for the same office must not overlap (parameters schema, "loader check"). An open end overlaps everything after it.</summary>
    private static void CheckWindows(ContentReader reader, List<ParametersValue> values, string pointer, string parameterCode)
    {
        foreach (var group in values.Select((v, i) => (Value: v, Index: i)).GroupBy(x => x.Value.Office, StringComparer.Ordinal))
        {
            LocalDate? latestEnd = null;
            var openEnded = false;
            var started = false;
            foreach (var (value, index) in group.OrderBy(x => x.Value.Effective.From).ThenBy(x => x.Index).Select(x => (x.Value, x.Index)))
            {
                if (started && (openEnded || (latestEnd is { } end && value.Effective.From <= end)))
                {
                    reader.Error(
                        "PARAMS-WINDOW-OVERLAP",
                        ContentReader.Child(ContentReader.Child(ContentReader.Child(pointer, "values"), index), "effectiveFrom"),
                        "office '" + value.Office + "' has two values in force on the same day for parameter '" + parameterCode + "'",
                        parameterCode);
                }

                started = true;
                if (value.Effective.To is null)
                {
                    openEnded = true;
                }
                else if (latestEnd is null || value.Effective.To.Value > latestEnd.Value)
                {
                    latestEnd = value.Effective.To;
                }
            }
        }
    }

    /// <summary>
    /// A reminder's recipient is one of task 421's assignee role codes (<see cref="RuleAssigneeRole"/>), spelled exactly: content names a role
    /// the engine reads from the record, never a label (RESPONSIBLE_ATTORNEY) (owner decision 2026-12-13, no translation table), or one of the closed
    /// notice team role codes (<see cref="RuleNoticeTeamRole"/>, task 407c: the settings map it to a notice group). No free text.
    /// </summary>
    private static string ReadRecipientRole(ContentReader reader, JsonElement reminder, string reminderPointer)
    {
        var text = reader.String(reminder, reminderPointer, "recipientRole", null, 1, 64);
        if (text.Length > 0 && !ContentEnumNames.TryParse<RuleAssigneeRole>(text, out _) && !ContentEnumNames.TryParse<RuleNoticeTeamRole>(text, out _))
        {
            reader.Error(
                "UNKNOWN-VALUE",
                ContentReader.Child(reminderPointer, "recipientRole"),
                "'" + text + "' is not a task assignee role code or a notice team role code; use one of: "
                + string.Join(", ", ContentEnumNames.AllNames<RuleAssigneeRole>().Concat(ContentEnumNames.AllNames<RuleNoticeTeamRole>())));
            return string.Empty;
        }

        return text;
    }

    private static ParametersReminderSet ReadReminderSet(ContentReader reader, JsonElement item, string pointer)
    {
        if (!reader.IsObject(item, pointer))
        {
            return new ParametersReminderSet(string.Empty, []);
        }

        reader.Closed(item, pointer, "code", "reminders");
        var code = reader.String(item, pointer, "code", ContentPatterns.HyphenCode, 1, 64);
        var reminders = new List<ParametersReminder>();
        if (reader.TryArray(item, pointer, "reminders", required: true, 1, 10, out var array))
        {
            var index = 0;
            foreach (var element in array.EnumerateArray())
            {
                var reminderPointer = ContentReader.Child(ContentReader.Child(pointer, "reminders"), index);
                if (reader.IsObject(element, reminderPointer))
                {
                    reader.Closed(element, reminderPointer, "before", "delivery", "recipientRole");
                    var beforeText = reader.String(element, reminderPointer, "before", ContentPatterns.Period, 1, 16);
                    ParametersPeriod.TryParse(beforeText, out var before);
                    var delivery = reader.Enum<ParametersDelivery>(element, reminderPointer, "delivery");
                    reminders.Add(new ParametersReminder(before, delivery, ReadRecipientRole(reader, element, reminderPointer)));
                }

                index++;
            }
        }

        return new ParametersReminderSet(code, reminders);
    }
}
