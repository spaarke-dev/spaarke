using Spaarke.Rules.Migration.Input;
using Spaarke.Rules.Migration.Tests.Support;

namespace Spaarke.Rules.Migration.Tests.Assemble;

/// <summary>
/// Builds invented legacy rule rows for the assembler tests: the fields, operators and row shapes of the
/// task-chain rules (subject tests, status writes, offsets from a base field). Invented data only.
/// </summary>
internal sealed class LegacyRows
{
    public const int FilingDate = 1;
    public const int BaseDate = 2;
    public const int DueDate = 3;
    public const int FinalDueDate = 4;
    public const int ActionType = 5;
    public const int DocumentCode = 6;
    public const int Subject = 7;
    public const int Status = 8;
    public const int CompletionDate = 9;
    public const int ActionDate = 10;
    public const int DocumentDate = 11;
    public const int Description = 12;

    public const int EqualTo = 1;
    public const int NotEqualTo = 2;
    public const int LessThan = 3;
    public const int Contains = 4;
    public const int DoesNotContains = 5;

    private const int ExactValue = 2;
    private const int Today = 4;

    private readonly List<object> _rules = [];
    private readonly List<object> _conditions = [];
    private readonly List<object> _outcomes = [];
    private int _nextCondition = 1;
    private int _nextOutcome = 1;

    /// <summary>Adds the task-chain fields and operators to the fixture's lookups.</summary>
    public static void Prepare(LegacyFixture fixture)
    {
        fixture.Write(AllowedTables.FieldMapping, new object[]
        {
            Field(FilingDate, "IPRight", "Filing Date"),
            Field(BaseDate, "Task/Action", "Base Date"),
            Field(DueDate, "Task/Action", "Due Date"),
            Field(FinalDueDate, "Task/Action", "Final Due Date"),
            Field(ActionType, "Action", "Action Type"),
            Field(DocumentCode, "Document", "Document Code"),
            Field(Subject, "Task/Action", "Subject"),
            Field(Status, "Task/Action", "Status"),
            Field(CompletionDate, "Task/Action", "Completion Date"),
            Field(ActionDate, "Action", "Action Date"),
            Field(DocumentDate, "Document", "Document Date"),
            Field(Description, "Document", "Description"),
        });
        fixture.Write(AllowedTables.Operators, new object[]
        {
            new { ID = EqualTo, Operator = "EqualTo" },
            new { ID = NotEqualTo, Operator = "NotEqualTo" },
            new { ID = LessThan, Operator = "LessThan" },
            new { ID = Contains, Operator = "Contains" },
            new { ID = DoesNotContains, Operator = "DoesNotContains" },
        });
    }

    public LegacyRows Rule(int id, string trigger, int ruleType = 2, string jurisdiction = "1")
    {
        _rules.Add(LegacyFixture.Rule(id, "Invented rule " + id, ruleType, trigger, jurisdiction: jurisdiction));
        return this;
    }

    public LegacyRows When(int rule, int field, string value, int op = EqualTo, int valueType = ExactValue)
    {
        _conditions.Add(LegacyFixture.Condition(_nextCondition++, rule, field, value, valueType, op));
        return this;
    }

    /// <summary>A T-MISS tier test: the previous Task is open past its due date.</summary>
    public LegacyRows WhenMissed(int rule, string previousLabel) =>
        When(rule, Subject, previousLabel).When(rule, DueDate, "Today", LessThan, Today).When(rule, CompletionDate, "Null");

    /// <summary>A New Task with base, due and final due offsets from <paramref name="baseField"/> (months; negative is before).</summary>
    public LegacyRows Task(int rule, string label, int baseField, int due, int final)
    {
        _outcomes.Add(LegacyFixture.Outcome(_nextOutcome++, rule, 2, label, BaseDate, "0", 1, baseField, 8));
        _outcomes.Add(LegacyFixture.Outcome(_nextOutcome++, rule, 3, label, DueDate, Math.Abs(due).ToString(System.Globalization.CultureInfo.InvariantCulture), 1, baseField, due < 0 ? 7 : 8));
        _outcomes.Add(LegacyFixture.Outcome(_nextOutcome++, rule, 3, label, FinalDueDate, Math.Abs(final).ToString(System.Globalization.CultureInfo.InvariantCulture), 1, baseField, final < 0 ? 7 : 8));
        return this;
    }

    public LegacyRows SetStatus(int rule, string label, string status)
    {
        _outcomes.Add(LegacyFixture.Outcome(_nextOutcome++, rule, 3, label, Status, status, ExactValue));
        return this;
    }

    public LegacyRows CompleteToday(int rule, string label)
    {
        _outcomes.Add(LegacyFixture.Outcome(_nextOutcome++, rule, 3, label, CompletionDate, "Today", Today));
        return this;
    }

    public LegacyRows NewAction(int rule, string name)
    {
        _outcomes.Add(LegacyFixture.Outcome(_nextOutcome++, rule, 1, name, ActionDate, "0", 1, DocumentDate, 6));
        return this;
    }

    public void ApplyTo(LegacyFixture fixture)
    {
        Prepare(fixture);
        fixture.SetRules(_rules.ToArray(), _conditions.ToArray(), _outcomes.ToArray());
    }

    private static object Field(int id, string objectName, string fieldName) =>
        new { ID = id, IPFolioObjectName = objectName, IPFolioFieldName = fieldName };
}
