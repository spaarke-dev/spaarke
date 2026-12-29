using System.Text.Json;
using System.Text.Json.Serialization;
using NodaTime.Text;

namespace Spaarke.Rules.Model;

/// <summary>
/// Reads and writes the <c>cycle</c> object of a CycleSchedule rule as task 102's <see cref="ParametersCycleSchedule"/>, so the
/// engine has ONE cycle type (the 14 Helios parameters as typed members).
/// </summary>
/// <remarks>
/// <para><b>Read.</b> The object is handed to <see cref="ParametersCycleScheduleLoader"/>, which checks the closed object, every type
/// and range, and the rules the schema states between the cycle's fields (a base's fields follow its kind, <c>period</c> xor
/// <c>instalments</c>, the instruction trio, <c>decisionFlow</c> with a decision close mode, <c>termCount</c> only for
/// <c>byTerms</c>, a roll calendar unless the mode is <c>none</c>). Any error is thrown as a <see cref="RuleModelException"/> that
/// names the first finding's JSON pointer (relative to the rule file: <c>/cycle/until</c>) and lists all of them. So a rule with a
/// malformed cycle does not load, like a rule with an unknown property anywhere else; the cycle's conditional rules are enforced
/// here once, by the loader, not a second time by the validator (task 105).</para>
/// <para><b>Write.</b> Exactly the members the document had: a property that is absent is omitted (null, an empty list), the two
/// flags are written only when true, <c>endOfMonth</c> is always written. For a valid document the canonical bytes equal those of the
/// JSON it was read from (tested for every 001 example), which is what makes the content hash of the model equal the hash of the file.</para>
/// </remarks>
internal sealed class RuleCycleConverter : JsonConverter<ParametersCycleSchedule>
{
    // The cycle sits at /cycle of a rule document, and nowhere else.
    private const string Pointer = "/cycle";

    public override ParametersCycleSchedule Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var document = JsonDocument.ParseValue(ref reader);
        var result = ParametersCycleScheduleLoader.Load(document.RootElement, string.Empty, Pointer);
        if (result.Value is { } cycle)
        {
            return cycle;
        }

        var errors = result.Errors.ToList();
        var detail = string.Join(" ", errors.Select(e => "[" + e.Id + "] " + e.Pointer + ": " + e.Message + "."));
        throw new RuleModelException(errors.Count > 0 ? errors[0].Pointer : Pointer, detail);
    }

    public override void Write(Utf8JsonWriter writer, ParametersCycleSchedule value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WriteString("periodKind", ContentEnumNames.ToSchemaName(value.PeriodKind));
        writer.WriteString("granularity", ContentEnumNames.ToSchemaName(value.Granularity));

        writer.WriteStartObject("base");
        writer.WriteString("kind", ContentEnumNames.ToSchemaName(value.Base.Kind));
        WriteOptional(writer, "fact", value.Base.Fact);
        WriteOptional(writer, "orElse", value.Base.OrElse);
        WriteOptional(writer, "shiftDays", value.Base.ShiftDays);
        writer.WriteEndObject();

        writer.WriteNumber("firstTermNumber", value.FirstTermNumber);
        WriteOptional(writer, "firstTermOnOrAfter", value.FirstTermOnOrAfter);
        writer.WriteString("firstPeriod", value.FirstPeriod.Text);
        WriteOptional(writer, "period", value.Period);

        if (value.Instalments.Count > 0)
        {
            writer.WriteStartArray("instalments");
            foreach (var instalment in value.Instalments)
            {
                writer.WriteStartObject();
                writer.WriteNumber("term", instalment.Term);
                writer.WriteString("offset", instalment.Offset.Text);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        }

        writer.WriteStartObject("until");
        writer.WriteString("kind", ContentEnumNames.ToSchemaName(value.Until.Kind));
        WriteOptional(writer, "count", value.Until.Count);
        WriteOptional(writer, "fact", value.Until.Fact);
        WriteOptional(writer, "period", value.Until.Period);
        writer.WriteEndObject();

        if (value.Grace is { } grace)
        {
            writer.WriteStartObject("grace");
            writer.WriteString("period", grace.Period.Text);
            writer.WriteBoolean("asTier", grace.AsTier);
            writer.WriteEndObject();
        }

        WriteOptional(writer, "windowOpenBefore", value.WindowOpenBefore);
        if (value.GraceAndWindowFrom is { } origin)
        {
            writer.WriteString("graceAndWindowFrom", ContentEnumNames.ToSchemaName(origin));
        }

        writer.WriteBoolean("endOfMonth", value.EndOfMonth);

        writer.WriteStartObject("roll");
        writer.WriteString("mode", ContentEnumNames.ToSchemaName(value.Roll.Mode));
        WriteOptional(writer, "calendar", value.Roll.Calendar);
        writer.WriteEndObject();

        if (value.StartStageCodes.Count > 0)
        {
            writer.WriteStartArray("startStageCodes");
            foreach (var code in value.StartStageCodes)
            {
                writer.WriteStringValue(code);
            }

            writer.WriteEndArray();
        }

        if (value.AccumulatedAtGrant is { } accumulated)
        {
            writer.WriteStartObject("accumulatedAtGrant");
            writer.WriteString("mode", ContentEnumNames.ToSchemaName(accumulated.Mode));
            writer.WriteString("dueOffset", accumulated.DueOffset.Text);
            WriteOptional(writer, "termCount", accumulated.TermCount);
            if (accumulated.Through is { } through)
            {
                writer.WriteString("through", ContentEnumNames.ToSchemaName(through));
            }

            if (accumulated.EndOfMonth)
            {
                writer.WriteBoolean("endOfMonth", true);
            }

            writer.WriteEndObject();
        }

        WriteOptional(writer, "termsPerBlock", value.TermsPerBlock);

        if (value.FeeDependsOn.Count > 0)
        {
            writer.WriteStartArray("feeDependsOn");
            foreach (var factor in value.FeeDependsOn)
            {
                writer.WriteStringValue(ContentEnumNames.ToSchemaName(factor));
            }

            writer.WriteEndArray();
        }

        // The two flags are "present means true": a false is never written (the schema allows only the const true).
        if (value.InheritPaidTermsFromParent)
        {
            writer.WriteBoolean("inheritPaidTermsFromParent", true);
        }

        if (value.PaidOtherChannelBeforeServiceStart)
        {
            writer.WriteBoolean("paidOtherChannelBeforeServiceStart", true);
        }

        if (value.AppliesWhenCycleDate is { } range)
        {
            writer.WriteStartObject("appliesWhenCycleDate");
            if (range.From is { } from)
            {
                writer.WriteString("from", LocalDatePattern.Iso.Format(from));
            }

            if (range.To is { } to)
            {
                writer.WriteString("to", LocalDatePattern.Iso.Format(to));
            }

            writer.WriteEndObject();
        }

        writer.WriteString("dueTaskType", value.DueTaskType);
        WriteOptional(writer, "instructionTaskType", value.InstructionTaskType);
        WriteOptional(writer, "instructionLead", value.InstructionLead);
        if (value.InstructionCloseMode is { } instructionCloseMode)
        {
            writer.WriteString("instructionCloseMode", ContentEnumNames.ToSchemaName(instructionCloseMode));
        }

        writer.WriteString("class", ContentEnumNames.ToSchemaName(value.Class));
        writer.WriteString("gate", ContentEnumNames.ToSchemaName(value.Gate));
        writer.WriteString("closeMode", ContentEnumNames.ToSchemaName(value.CloseMode));
        WriteOptional(writer, "decisionFlow", value.DecisionFlow);
        WriteOptional(writer, "reminders", value.Reminders);
        if (value.Assignees is { } assignees)
        {
            writer.WriteStartObject("assignees");
            WriteOptional(writer, "assignedTo", assignees.AssignedTo);
            WriteOptional(writer, "assignedTo1", assignees.AssignedTo1);
            WriteOptional(writer, "assignedTo2", assignees.AssignedTo2);
            writer.WriteEndObject();
        }

        writer.WriteEndObject();
    }

    private static void WriteOptional(Utf8JsonWriter writer, string name, RuleAssigneeRole? value)
    {
        if (value is { } role)
        {
            writer.WriteString(name, ContentEnumNames.ToSchemaName(role));
        }
    }

    private static void WriteOptional(Utf8JsonWriter writer, string name, string? value)
    {
        if (value is not null)
        {
            writer.WriteString(name, value);
        }
    }

    private static void WriteOptional(Utf8JsonWriter writer, string name, int? value)
    {
        if (value is { } number)
        {
            writer.WriteNumber(name, number);
        }
    }

    private static void WriteOptional(Utf8JsonWriter writer, string name, ParametersPeriod? value)
    {
        if (value is { } period)
        {
            writer.WriteString(name, period.Text);
        }
    }
}
