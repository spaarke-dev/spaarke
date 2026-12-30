using System.Text.Json;
using Spaarke.Rules.Migration.Input;
using Spaarke.Rules.Migration.Normalise;

namespace Spaarke.Rules.Migration.Tests.Support;

/// <summary>
/// A synthetic legacy folder: every allow-listed table exists (empty unless set), with the small set of
/// lookups the tool needs and two rules that exercise the pipeline. Invented data only; the real legacy
/// folder is never used by a test.
/// </summary>
internal sealed class LegacyFixture : IDisposable
{
    public const string NonFinalNotes = "Applicant must respond within three months of the notification date.";
    public const string NonFinalReference = "Internal procedure note NF-1 (confidential)";

    private readonly string _root;

    public LegacyFixture()
    {
        _root = Path.Combine(Path.GetTempPath(), "rules-migration-tests-" + Guid.NewGuid().ToString("N"));
        Folder = Path.Combine(_root, "legacy-json");
        Output = Path.Combine(_root, "out");
        Directory.CreateDirectory(Folder);

        foreach (var table in AllowedTables.All)
        {
            Write(table.FileName, Array.Empty<object>());
        }

        WriteLookups();
        WriteRules();
    }

    public string Folder { get; }

    public string Output { get; }

    public void Write(string fileName, object rows) =>
        File.WriteAllText(Path.Combine(Folder, fileName), JsonSerializer.Serialize(rows));

    public void Delete(string fileName) => File.Delete(Path.Combine(Folder, fileName));

    public string[] OutputFiles() =>
        Directory.Exists(Output)
            ? Directory.GetFiles(Output).Select(f => Path.GetFileName(f)).Order(StringComparer.Ordinal).ToArray()
            : [];

    public string ReadOutput(string fileName) => File.ReadAllText(Path.Combine(Output, fileName));

    /// <summary>Replaces the two default rules with the given rows (built with <see cref="Rule"/>, <see cref="Condition"/> and <see cref="Outcome"/>).</summary>
    public void SetRules(object[] rules, object[] conditions, object[] outcomes)
    {
        Write(AllowedTables.RuleDefinition, rules);
        Write(AllowedTables.Conditions, conditions);
        Write(AllowedTables.Outcomes, outcomes);
    }

    /// <summary>Reads the fixture folder the way the tool does and returns the typed model and the normalised rules.</summary>
    public (LegacyDataSet Data, IReadOnlyList<NormalisedRule> Rules) Load()
    {
        var reader = new LegacyTableReader(Folder);
        var tables = AllowedTables.All.ToDictionary(
            t => t.FileName,
            t => reader.Read(t.FileName, t.Role is TableRole.Rules or TableRole.Lookup),
            StringComparer.Ordinal);
        var data = LegacyDataSetLoader.Load(tables);
        return (data, RuleNormaliser.Normalise(data));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // A temp folder left behind is harmless.
        }
    }

    private void WriteLookups()
    {
        Write(AllowedTables.FieldMapping, new object[]
        {
            Field(1, "IPRight", "Filing Date"),
            Field(2, "Task/Action", "Base Date"),
            Field(3, "Task/Action", "Due Date"),
            Field(4, "Task/Action", "Final Due Date"),
            Field(5, "Action", "Action Type"),
            Field(6, "Document", "Document Code"),
        });
        Write(AllowedTables.Operators, new object[] { new { ID = 1, Operator = "EqualTo" }, new { ID = 2, Operator = "NotEqualTo" } });
        Write(AllowedTables.ValueTypes, new object[] { new { ID = 1, ValueTypeOption = "Exact Field" }, new { ID = 2, ValueTypeOption = "Exact Value" }, new { ID = 4, ValueTypeOption = "Today" } });
        Write(AllowedTables.OutcomeTypesMaster, new object[] { new { ID = 1, OutcomeType = "New Action" }, new { ID = 2, OutcomeType = "New Task" }, new { ID = 3, OutcomeType = "Update Task" }, new { ID = 5, OutcomeType = "Update IPRight" } });
        Write(AllowedTables.MatterTypeMaster, new object[] { new { ID = 1, MaterType = "Patent" } });
        Write(AllowedTables.StageMaster, new object[] { new { ID = 1, Stage = "Prosecution" } });
        Write(AllowedTables.TriggerdBy, new object[] { new { ID = 1, TriggerOption = "IP Right" }, new { ID = 2, TriggerOption = "Document" }, new { ID = 5, TriggerOption = "Action" } });
        Write(AllowedTables.CountryMaster, new object[] { new { Id = 1, Name = "United States", Abbreviation = "US" }, new { Id = 2, Name = "European Patent Office", Abbreviation = "EP" } });
        Write(AllowedTables.DocCodeMaster, new object[] { new { DocCode = "CTNF" }, new { DocCode = "NOA" } });
    }

    /// <summary>Rule 100 answers a rejection (ACT-TASK); rule 101 turns the document CTNF into that Action (DOC-ACTION).</summary>
    private void WriteRules()
    {
        Write(AllowedTables.RuleDefinition, new object[]
        {
            // CalcCode says 6 months; the outcome rows say 3. The outcome rows win and the disagreement is reported.
            Rule(100, "Respond to rejection", ruleType: 2, trigger: "5", notes: NonFinalNotes, reference: NonFinalReference, calcCode: "0^6^0"),
            Rule(101, "Rejection document received", ruleType: 1, trigger: "2"),
        });
        Write(AllowedTables.Conditions, new object[]
        {
            new { ID = 1, Rule = 100, Field = 5, Operator = 1, Value = "Non-Final Rejection Received", ValueType = 2 },
            new { ID = 2, Rule = 101, Field = 6, Operator = 1, Value = "CTNF", ValueType = 2 },
        });
        Write(AllowedTables.Outcomes, new object[]
        {
            new { ID = 1, Rule = 100, OutcomeType = 2, Label = "Respond to Non-Final Rejection", Field = (int?)null, Value = (string?)null, ValueType = (int?)null, BaseField = (int?)null, BaseFieldValueType = (int?)null },
            new { ID = 2, Rule = 100, OutcomeType = 2, Label = "Respond to Non-Final Rejection", Field = (int?)3, Value = "3", ValueType = (int?)1, BaseField = (int?)1, BaseFieldValueType = (int?)8 },
            new { ID = 3, Rule = 101, OutcomeType = 1, Label = "Non-Final Rejection Received", Field = (int?)null, Value = (string?)null, ValueType = (int?)null, BaseField = (int?)null, BaseFieldValueType = (int?)null },
        });
    }

    private static object Field(int id, string objectName, string fieldName) =>
        new { ID = id, IPFolioObjectName = objectName, IPFolioFieldName = fieldName };

    public static object Rule(int id, string activity, int ruleType, string trigger, string? notes = null, string? reference = null, string? calcCode = null, string jurisdiction = "1") =>
        new
        {
            ID = id,
            Activity = activity,
            RuleType = ruleType,
            MatterType = "1",
            Stage = 1,
            Jurisdiction = jurisdiction,
            SubType = "",
            TriggerdBy = trigger,
            ConditionFormat = (string?)null,
            TriggerCriteria = 2,
            CalcCode = calcCode,
            Active = 1,
            Notes = notes,
            Reference = reference,
            ReferenceLink = (string?)null,
            versionNotes = (string?)null,
        };

    public static object Condition(int id, int rule, int field, string? value, int valueType = 2, int op = 1) =>
        new { ID = id, Rule = rule, Field = field, Operator = op, Value = value, ValueType = valueType };

    /// <summary>An outcome row. A due offset is <c>field: 3, value: "3", valueType: 1, baseField: 1, baseFieldValueType: 8</c> (3 months after the filing date).</summary>
    public static object Outcome(
        int id,
        int rule,
        int outcomeType,
        string? label,
        int? field = null,
        string? value = null,
        int? valueType = null,
        int? baseField = null,
        int? baseFieldValueType = null) =>
        new { ID = id, Rule = rule, OutcomeType = outcomeType, Label = label, Field = field, Value = value, ValueType = valueType, BaseField = baseField, BaseFieldValueType = baseFieldValueType };
}
