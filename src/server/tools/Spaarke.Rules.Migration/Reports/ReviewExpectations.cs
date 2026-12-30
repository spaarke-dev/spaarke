namespace Spaarke.Rules.Migration.Reports;

/// <summary>
/// The numbers the legacy review (<c>notes/review-legacy-rules-2026-12.md</c>) and the inventory note
/// state for the frozen input. <c>counts.md</c> sets each next to what this tool measured. Only the
/// rule count is a hard stop (task 003 escalation trigger); the rest are reported as MATCH or DIFFERS.
/// </summary>
public static class ReviewExpectations
{
    public const int Rules = 3415;

    /// <summary>Row count per table: review Q8.1 and the inventory's data-model table.</summary>
    public static IReadOnlyDictionary<string, int> TableRows { get; } = new SortedDictionary<string, int>(StringComparer.Ordinal)
    {
        ["tblRuleDefination"] = 3415,
        ["tblConditions"] = 5699,
        ["tblOutcomes"] = 9485,
        ["tblFieldMapping"] = 346,
        ["tblCountryMaster"] = 328,
        ["tblTreaties"] = 13,
        ["tblTreatyGroup"] = 733,
        ["tblMatterTypeMaster"] = 6,
        ["tblSubTypeMaster"] = 32,
        ["tblStageMaster"] = 6,
        ["tblRuleTypeMaster"] = 2,
        ["tblTriggerdBy"] = 5,
        ["tblTriggerCriteria"] = 3,
        ["tblOutcomeTypesMaster"] = 5,
        ["tblOperators"] = 12,
        ["tblValueTypes"] = 8,
        ["tblDocCodeMaster"] = 16,
        ["tblChecklistMaster"] = 11,
        ["tblLabelMaster"] = 22,
        ["tblExecutionMaster"] = 8,
        ["tblExecutionTypeMaster"] = 3,
        ["tblDateTypeMaster"] = 3,
        ["tblRuleDefination_20191122"] = 2619,
        ["tblRuleDefination_20200113"] = 2618,
        ["tblRuleDefination_20201002"] = 2824,
        ["tblRuleDefination_20210426"] = 2836,
        ["tblRuleDefination_20220418"] = 3019,
        ["tblConditions_20201002"] = 4598,
        ["tblOutcomes_20200703"] = 7626,
        ["tblOutcomes_20201002"] = 7752,
        ["rule_definition"] = 3,
        ["rule_condition"] = 3,
        ["rule_outcome"] = 3,
        ["rule_family_reference"] = 2,
        ["rule_family_membership"] = 2,
    };

    /// <summary>Review Q1.1.</summary>
    public static IReadOnlyDictionary<string, int> Kinds { get; } = new SortedDictionary<string, int>(StringComparer.Ordinal)
    {
        ["ACT-TASK"] = 857,
        ["IP-TASK"] = 621,
        ["DOC-ACTION"] = 602,
        ["IP-CYCLE1"] = 451,
        ["MANUAL-ACTION"] = 323,
        ["T-MISS"] = 110,
        ["DOC-TASK"] = 109,
        ["T-RECUR"] = 107,
        ["IP-DERIVE"] = 77,
        ["CLOSE"] = 70,
        ["T-EXT"] = 49,
        ["T-DONE-TASK"] = 13,
        ["T-CREATED"] = 8,
        ["IP-ACTION"] = 6,
        ["T-DONE-CLOSE"] = 6,
        ["ACT-ACTION"] = 4,
        ["T-DONE-ACTION"] = 1,
        ["T-OTHER"] = 0,
        ["EMPTY"] = 1,
    };

    /// <summary>Review Q1.2: all 3,415 rules.</summary>
    public static IReadOnlyDictionary<string, int> Verdicts { get; } = new SortedDictionary<string, int>(StringComparer.Ordinal)
    {
        ["A"] = 1807,
        ["B"] = 1414,
        ["C"] = 194,
    };

    /// <summary>Review Q1.3 (G0 is the one rule with no outcomes).</summary>
    public static IReadOnlyDictionary<string, int> Gaps { get; } = new SortedDictionary<string, int>(StringComparer.Ordinal)
    {
        ["G0"] = 1,
        ["G1"] = 24,
        ["G2"] = 33,
        ["G3"] = 8,
        ["G4"] = 4,
        ["G5"] = 5,
        ["G6"] = 7,
        ["G7"] = 8,
        ["G8"] = 20,
        ["G9"] = 94,
    };

    /// <summary>Review Q1.4.</summary>
    public static IReadOnlyDictionary<string, int> Transforms { get; } = new SortedDictionary<string, int>(StringComparer.Ordinal)
    {
        ["needs milestone Action as trigger"] = 684,
        ["pair with recurrence rule"] = 451,
        ["null-tolerant not-in test"] = 212,
        ["enumerate text match as codes"] = 166,
        ["merge tier rules into one family"] = 159,
        ["document -> Action type, then rule"] = 109,
        ["merge into CycleSchedule"] = 107,
        ["closure group / closedByAction"] = 79,
        ["split OR across fields"] = 56,
        ["completion Action"] = 20,
        ["whichever in text only"] = 16,
        ["rewrite as latestOf/earliestOf"] = 4,
    };

    /// <summary>Inventory section B (multi-type rules counted in each type).</summary>
    public static IReadOnlyDictionary<string, int> IpTypes { get; } = new SortedDictionary<string, int>(StringComparer.Ordinal)
    {
        ["PATENT"] = 1923,
        ["DESIGN"] = 900,
        ["TRADEMARK"] = 811,
        ["UTILITY_MODEL"] = 282,
        ["DOMAIN_NAMES"] = 59,
        ["SPECIAL_PROCEEDING"] = 38,
    };

    /// <summary>Review Q2.1 (TriggerdBy comma lists).</summary>
    public static IReadOnlyDictionary<string, int> Triggers { get; } = new SortedDictionary<string, int>(StringComparer.Ordinal)
    {
        ["1"] = 1147,
        ["5"] = 1142,
        ["2"] = 760,
        ["4"] = 231,
        ["1,5"] = 65,
        ["1,4"] = 63,
        ["3,5"] = 5,
        ["2,5"] = 2,
    };

    /// <summary>Review Q2.1 (TriggerCriteria).</summary>
    public static IReadOnlyDictionary<string, int> TriggerCriteria { get; } = new SortedDictionary<string, int>(StringComparer.Ordinal)
    {
        ["2"] = 3301,
        ["3"] = 111,
        ["1"] = 3,
    };

    /// <summary>Inventory section B: rules per office, by the country master abbreviation.</summary>
    public static IReadOnlyDictionary<string, int> RulesPerOffice { get; } = new SortedDictionary<string, int>(StringComparer.Ordinal)
    {
        ["US"] = 794,
        ["EP"] = 419,
        ["WO"] = 374,
        ["CN"] = 353,
        ["KR"] = 346,
        ["JP"] = 342,
    };

    public const int ActionRules = 998;
    public const int TaskRules = 2417;
    public const int SingleJurisdictionRules = 2741;
    public const int SharedJurisdictionRules = 267;
    public const int DistinctJurisdictions = 327;

    /// <summary>Review §1 item 5: 602 document to Action rules plus 323 manual Action rules are not rules.</summary>
    public const int NotRules = 925;

    public const int CalcCodeEmpty = 1058;
    public const int CalcCodeCaret = 1257;
    public const int CalcCodeSlash = 1055;
    public const int CalcCodeUnparsed = 45;
    public const int CalcCodeCompared = 2014;
    public const int CalcCodeNumberConflicts = 40;
    public const int CalcCodeUnitConflicts = 9;

    public const int ActionNames = 769;
    public const int TaskLabels = 932;
    public const int DocumentCodeValues = 792;
    public const int DocumentDescriptions = 50;
    public const int StatusValues = 5;
    public const int RelationshipPicklist = 16;
    public const int ProcedurePicklist = 15;
    public const int LabelsMergedByWhitespaceOrCase = 52;
    public const int DocCodeMasterUnused = 4;

    public const int SubjectReferences = 297;
    public const int SubjectResolved = 288;
    public const int SubjectAmbiguous = 111;
    public const int SubjectDangling = 6;
    public const int SubjectOtherJurisdiction = 3;
    public const int ActionTypeResolved = 917;
    public const int ActionTypeDangling = 34;
    public const int ActionTypeOtherJurisdiction = 20;
    public const int DistinctDanglingActionNames = 24;

    /// <summary>Review Q7.2: distinct document values by office (US, EP, WO, EM), plus three single-office values.</summary>
    public static IReadOnlyDictionary<string, int> DocumentCodesByOffice { get; } = new SortedDictionary<string, int>(StringComparer.Ordinal)
    {
        ["US"] = 436,
        ["EP"] = 208,
        ["WO"] = 110,
        ["EM"] = 35,
    };
}
