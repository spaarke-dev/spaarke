using System.Text.RegularExpressions;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-ip-module-r1 task 064 (uac-r2 ruling on PeriodStanding, switch-on condition 2): a renewal period judged Settled gets no Tasks, so
/// every stored column that judgement reads must be field-secured before the engine is switched on. This pins the list: what
/// <c>IpRenewalDecisionRules.IsSettled</c> reads (IL, followed through the methods and computed properties it calls) equals
/// <c>IpRenewalDecisionRules.SettledColumns</c>, and each of those is in the expected list
/// <c>scripts/common/IpRenewalExpectedSecuredColumns.psd1</c>. The whole classification (<c>PeriodStandingOf</c>) reads nothing outside that list
/// and <c>OpenOnlyColumns</c>, the gates that can only keep the answer Open. The second way to Settled, a standing Abandon that is kept although its
/// look-up ends (task 064c-4), has its own list, <c>KeptAbandonColumns</c>, pinned in the same way; so has what the standing decision, and with it the
/// end of the look-up, is derived from, <c>StandingDerivationColumns</c>.
/// </summary>
/// <remarks>
/// <para><b>A requirement list.</b> This guard and that file state which columns must be secured; securing them is a separate live step.
/// Securing <c>sprk_ipright.sprk_lifecycle</c> and <c>sprk_closedreasonid</c> requires the stage change to check the caller's field access
/// first (<see cref="IpStageChangeFieldSecurityGuardTests"/>).</para>
/// <para><b>Maintenance.</b> A new stored value in the Settled test fails here until its column is added to <see cref="ColumnsOfProperty"/>,
/// to <c>SettledColumns</c> and to the expected list, with uac-r2's sign-off.</para>
/// Enforced by: this guard (ArchTests, Stop hook and CI), with must-fire controls (an unmapped read; an extra read; a column dropped from the
/// expected list) and must-not-fire controls (the real method and list).
/// </remarks>
public class IpRenewalSettledColumnsFieldSecurityGuardTests
{
    private const string RowType = "Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalDecisionRow";
    private const string RightType = "Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalRightStatus";

    private const string FactsType = "Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalStandingFacts";

    /// <summary>The trust check reads the row through this interface: those reads are the row's.</summary>
    private const string RowInterface = "Spaarke.Rules.Data.IIpRenewalHistoryRow";

    /// <summary>The stored values the Settled test may read, and the column(s) each comes from (W5's row and right-status reads).</summary>
    private static readonly IReadOnlyDictionary<string, string[]> ColumnsOfProperty = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        [RowType + ".Outcome"] = ["sprk_iprenewal.sprk_outcome"],
        [RowType + ".Decision"] = ["sprk_iprenewal.sprk_decision"],
        [RowType + ".DecisionActor"] = ["sprk_iprenewal.sprk_decisionactor"],
        [RowType + ".Pipeline"] = ["sprk_iprenewal.sprk_pipeline"],
        [RightType + ".Lifecycle"] = ["sprk_ipright.sprk_lifecycle"],
        [RightType + ".ClosedReasonCode"] = ["sprk_ipright.sprk_closedreasonid", "sprk_ipclosedreason_ref.sprk_code"],
    };

    /// <summary>What the classification's gates read on top of the Settled test. The row id is its primary key, which nothing can change.</summary>
    private static readonly IReadOnlyDictionary<string, string[]> ColumnsOfGateProperty = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        [RowType + ".Id"] = [],
        [RowType + ".CreatedBy"] = ["sprk_iprenewal.createdby"],
        [RowType + ".CreatedOnBehalfBy"] = ["sprk_iprenewal.createdonbehalfby"],
        [RowType + ".RightId"] = ["sprk_iprenewal.sprk_rightid"],
        [RowType + ".DesignItemId"] = ["sprk_iprenewal.sprk_designitemid"],
        [RowType + ".PeriodNumber"] = ["sprk_iprenewal.sprk_periodnumber"],
        [RightType + ".Active"] = ["sprk_ipright.statecode"],
    };

    /// <summary>What <c>RightLapsed</c>, a value the reader puts on the row, comes from: the test holds this to what <c>LapsedForDecisions</c> reads.</summary>
    private static readonly string[] ColumnsOfRightLapsed = ["sprk_ipright.sprk_lifecycle", "sprk_ipright.sprk_closedreasonid", "sprk_ipclosedreason_ref.sprk_code"];

    /// <summary>What the judgement of a kept standing Abandon reads besides: the dates, the zone, the series and whether the right has lapsed.</summary>
    private static readonly IReadOnlyDictionary<string, string[]> ColumnsOfKeptAbandonProperty = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        [RowType + ".DecidedOn"] = ["sprk_iprenewal.sprk_decidedon"],
        [RowType + ".DueDate"] = ["sprk_iprenewal.sprk_duedate"],
        [RowType + ".GraceEnd"] = ["sprk_iprenewal.sprk_graceperiodend"],
        [RowType + ".OfficeZoneId"] = ["sprk_iprenewal.sprk_officetimezone"],
        [RowType + ".PeriodsCovered"] = ["sprk_iprenewal.sprk_periodscovered"],
        [RowType + ".RightLapsed"] = ColumnsOfRightLapsed,
    };

    /// <summary>What the standing derivation reads, and the column each value comes from (<c>StandingFactsAsync</c>). A level that was not found is told by
    /// the look-up that names it.</summary>
    private static readonly IReadOnlyDictionary<string, string[]> ColumnsOfStandingFacts = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        [FactsType + ".RightInstruction"] = ["sprk_ipright.sprk_renewalinstruction"],
        [FactsType + ".RightFromPeriod"] = ["sprk_ipright.sprk_renewalinstructionfromperiod"],
        [FactsType + ".RightServiceStart"] = ["sprk_ipright.sprk_renewalservicestartdate"],
        [FactsType + ".RightScope"] = ["sprk_ipright.sprk_renewalscope"],
        [FactsType + ".ParentInstruction"] = ["sprk_ipright.sprk_renewalinstruction"],
        [FactsType + ".ParentFromPeriod"] = ["sprk_ipright.sprk_renewalinstructionfromperiod"],
        [FactsType + ".ParentServiceStart"] = ["sprk_ipright.sprk_renewalservicestartdate"],
        [FactsType + ".ParentUnread"] = ["sprk_ipright.sprk_parentrightid"],
        [FactsType + ".FamilyInstruction"] = ["sprk_ipfamily.sprk_renewalinstruction"],
        [FactsType + ".FamilyFromPeriod"] = ["sprk_ipfamily.sprk_renewalinstructionfromperiod"],
        [FactsType + ".FamilyServiceStart"] = ["sprk_ipfamily.sprk_renewalservicestartdate"],
        [FactsType + ".FamilyScope"] = ["sprk_ipfamily.sprk_renewalscope"],
        [FactsType + ".FamilyUnread"] = ["sprk_ipright.sprk_familyid"],
    };

    /// <summary>The columns of the derivation that no target covers, each with its reason.</summary>
    private static readonly IReadOnlyDictionary<string, string> KeyFieldsOfTheDerivation = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["sprk_ipright.sprk_familyid"] = "How a right's family is changed is decided before the renewal switch goes on.",
    };

    private static List<string> DerivationColumnsNotRequired(string psd1)
    {
        var expected = ExpectedColumns(psd1);
        return IpRenewalDecisionRules.StandingDerivationColumns.Where(c => !KeyFieldsOfTheDerivation.ContainsKey(c) && !expected.Contains(c)).ToList();
    }

    private static readonly string[] SetByDataverse = ["sprk_iprenewal.createdby", "sprk_iprenewal.createdonbehalfby"];

    /// <summary>The methods that decide it, in the writer's one judgement (<c>JudgedPeriodStandingAsync</c>).</summary>
    private static readonly (Type Type, string Method)[] KeptAbandonJudgement =
    [
        (typeof(IpRenewalDecisionRules), nameof(IpRenewalDecisionRules.HoldsEndedStandingDecision)),
        (typeof(IpRenewalDecisionRules), nameof(IpRenewalDecisionRules.LapseDateMissing)),
        (typeof(IpRenewalDecisionRules), nameof(IpRenewalDecisionRules.AbandonStays)),
        (typeof(IpRenewalHistory), nameof(IpRenewalHistory.Judge)),
    ];

    private static (IReadOnlySet<string> Columns, IReadOnlyList<string> Unmapped) KeptAbandonReads(params string[] unmap)
    {
        var map = ColumnsOfProperty.Concat(ColumnsOfGateProperty).Concat(ColumnsOfKeptAbandonProperty)
            .Where(p => !unmap.Contains(p.Key)).ToDictionary(p => p.Key, p => p.Value);
        var reads = KeptAbandonJudgement.Select(m => ReadsOf(MethodOf(m.Type, m.Method), map)).ToList();
        return (reads.SelectMany(r => r.Columns).ToHashSet(StringComparer.Ordinal), reads.SelectMany(r => r.Unmapped).Distinct().ToList());
    }

    private static List<string> KeptAbandonColumnsNotRequired(string psd1)
    {
        var expected = ExpectedColumns(psd1);
        return IpRenewalDecisionRules.KeptAbandonColumns.Except(SetByDataverse).Where(c => !expected.Contains(c)).ToList();
    }

    private static readonly string[] LoadedButNotRead = ["sprk_iprenewal.sprk_periodscovered"];

    private static string ExpectedListPath => Path.Combine(SourceScan.RepoRoot, "scripts", "common", "IpRenewalExpectedSecuredColumns.psd1");

    private static readonly Regex ListEntry = new(@"^\s*(?<t>sprk_\w+)\s*=\s*@\((?<c>[^)]*)\)\s*$", RegexOptions.Multiline);

    internal static IReadOnlySet<string> ExpectedColumns(string psd1) => ListEntry.Matches(psd1)
        .SelectMany(m => Regex.Matches(m.Groups["c"].Value, @"'(sprk_\w+)'").Select(c => $"{m.Groups["t"].Value}.{c.Groups[1].Value}"))
        .ToHashSet(StringComparer.Ordinal);

    /// <summary>The columns <paramref name="start"/> reads, and every stored value it reads that <paramref name="columnsOf"/> does not map.</summary>
    internal static (IReadOnlySet<string> Columns, IReadOnlyList<string> Unmapped) ReadsOf(
        MethodDefinition start, IReadOnlyDictionary<string, string[]> columnsOf)
    {
        var columns = new HashSet<string>(StringComparer.Ordinal);
        var unmapped = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<MethodDefinition>([start]);
        while (pending.TryPop(out var method))
        {
            if (!seen.Add(method.FullName) || !method.HasBody)
                continue;
            foreach (var instruction in method.Body.Instructions)
            {
                switch (instruction.Operand)
                {
                    case MethodReference called when IsFollowed(called.DeclaringType):
                        var type = called.DeclaringType.FullName;
                        if (type == RowInterface)
                            type = RowType;
                        if (type is RowType or RightType or FactsType && called.Name.StartsWith("get_", StringComparison.Ordinal))
                        {
                            var key = $"{type}.{called.Name[4..]}";
                            if (columnsOf.TryGetValue(key, out var mapped))
                                columns.UnionWith(mapped);
                            else if (called.Resolve() is not { HasBody: true } getter || IsStored(getter))
                                unmapped.Add(key);
                            else
                                pending.Push(called.Resolve()); // a computed property: what it reads counts
                        }
                        else if (called.Resolve() is { } body)
                        {
                            pending.Push(body);
                        }

                        break;

                    case FieldReference field when instruction.OpCode == OpCodes.Ldfld && field.DeclaringType.FullName is RowType or RightType or FactsType
                                                   && !method.IsGetter:
                        unmapped.Add($"{field.DeclaringType.FullName}.{field.Name} (field read)");
                        break;
                }
            }
        }

        return (columns, unmapped);
    }

    /// <summary>The BFF's code and the library's: the judgement of a renewal history is in <c>Spaarke.Rules.Data</c>.</summary>
    private static bool IsFollowed(TypeReference type) =>
        type.FullName.StartsWith("Sprk.Bff.Api.", StringComparison.Ordinal) || type.FullName.StartsWith(RulesDataLibrary.Name + ".", StringComparison.Ordinal);

    /// <summary>An auto-property's getter: it returns its backing field, a stored value.</summary>
    private static bool IsStored(MethodDefinition getter) =>
        getter.Body.Instructions.Any(i => i.Operand is FieldReference f && f.Name.EndsWith("k__BackingField", StringComparison.Ordinal));

    private static MethodDefinition MethodOf(Type type, string name)
    {
        var resolver = new DefaultAssemblyResolver();
        resolver.AddSearchDirectory(Path.GetDirectoryName(typeof(IpRenewalDecisionRules).Assembly.Location)!);
        resolver.AddSearchDirectory(Path.GetDirectoryName(type.Assembly.Location)!);
        var module = ModuleDefinition.ReadModule(type.Assembly.Location, new ReaderParameters { AssemblyResolver = resolver });
        return module.GetType(type.FullName!.Replace('+', '/')).Methods.Single(m => m.Name == name);
    }

    private static (IReadOnlySet<string> Columns, IReadOnlyList<string> Unmapped) RealReads(IReadOnlyDictionary<string, string[]>? columnsOf = null) =>
        ReadsOf(MethodOf(typeof(IpRenewalDecisionRules), nameof(IpRenewalDecisionRules.IsSettled)), columnsOf ?? ColumnsOfProperty);

    [Fact(DisplayName = "IP renewal Settled: SettledColumns is exactly what the Settled test reads")]
    public void ThePinnedList_IsWhatTheSettledTestReads()
    {
        var (columns, unmapped) = RealReads();

        Assert.Empty(unmapped);
        Assert.Equal(columns.Order(StringComparer.Ordinal), IpRenewalDecisionRules.SettledColumns.Order(StringComparer.Ordinal));
    }

    [Fact(DisplayName = "IP renewal Settled: every column the Settled test reads is in the required field-security list, and exists")]
    public void EveryReadColumn_IsInTheExpectedFieldSecurityList()
    {
        var expected = ExpectedColumns(File.ReadAllText(ExpectedListPath));

        var missing = IpRenewalDecisionRules.SettledColumns.Where(c => !expected.Contains(c)).ToList();
        Assert.True(missing.Count == 0,
            "A column the Settled test reads is not in scripts/common/IpRenewalExpectedSecuredColumns.psd1:\n  " + string.Join("\n  ", missing));
        foreach (var table in expected.GroupBy(c => c.Split('.')[0]))
        {
            var xml = File.ReadAllText(Path.Combine(
                SourceScan.RepoRoot, "src", "dataverse", "solutions", "SpaarkeMaster", "Entities", table.Key, "Entity.xml"));
            Assert.Empty(IpStageChangeFieldSecurityGuardTests.MissingColumns(xml, table.Select(c => c.Split('.')[1])));
        }
    }

    [Fact(DisplayName = "IP renewal field security: the further columns ruled secured are in the required list")]
    public void TheFurtherSecuredColumns_AreInTheExpectedList()
    {
        var expected = ExpectedColumns(File.ReadAllText(ExpectedListPath));
        var further = new[] { "sprk_ipfamily", "sprk_ipright" }
            .SelectMany(table => IpRenewalDecisionWriter.InstructionColumns.Select(column => $"{table}.{column}"))
            .Concat(
            [
                "sprk_iprenewal.sprk_periodscovered", "sprk_iprenewal.sprk_rightid", "sprk_iprenewal.sprk_designitemid",
                "sprk_iprenewal.sprk_periodnumber",
            ]);

        Assert.Empty(further.Where(c => !expected.Contains(c)));
    }

    [Fact(DisplayName = "IP renewal Settled: the whole classification reads only the Settled columns and the columns that can only keep it Open")]
    public void TheClassification_ReadsOnlyTheTwoPinnedLists()
    {
        var all = ColumnsOfProperty.Concat(ColumnsOfGateProperty).ToDictionary(p => p.Key, p => p.Value);
        var (columns, unmapped) = ReadsOf(MethodOf(typeof(IpRenewalDecisionRules), nameof(IpRenewalDecisionRules.PeriodStandingOf)), all);

        Assert.Empty(unmapped);
        Assert.Empty(IpRenewalDecisionRules.SettledColumns.Intersect(IpRenewalDecisionRules.OpenOnlyColumns));
        Assert.Subset(IpRenewalDecisionRules.OpenOnlyColumns.ToHashSet(StringComparer.Ordinal), LoadedButNotRead.ToHashSet(StringComparer.Ordinal));
        Assert.Equal(
            IpRenewalDecisionRules.SettledColumns.Concat(IpRenewalDecisionRules.OpenOnlyColumns).Except(LoadedButNotRead).Order(StringComparer.Ordinal),
            columns.Order(StringComparer.Ordinal));

        // Must fire: without the mapping, the creator read made through the row's interface is reported.
        all.Remove(RowType + ".CreatedBy");
        Assert.Equal([RowType + ".CreatedBy"],
            ReadsOf(MethodOf(typeof(IpRenewalDecisionRules), nameof(IpRenewalDecisionRules.PeriodStandingOf)), all).Unmapped);
    }

    [Fact(DisplayName = "IP renewal Settled: KeptAbandonColumns is exactly what the judgement of a kept standing Abandon reads, and each is in the required field-security list; controls fire")]
    public void TheKeptAbandonList_IsWhatItsJudgementReads_AndIsRequired()
    {
        var (columns, unmapped) = KeptAbandonReads();
        Assert.Empty(unmapped);
        Assert.Equal(columns.Order(StringComparer.Ordinal), IpRenewalDecisionRules.KeptAbandonColumns.Order(StringComparer.Ordinal));
        var lapsed = ReadsOf(MethodOf(typeof(IpRenewalRightStatus), "get_" + nameof(IpRenewalRightStatus.LapsedForDecisions)), ColumnsOfProperty);
        Assert.Empty(lapsed.Unmapped);
        Assert.Equal(ColumnsOfRightLapsed.Order(StringComparer.Ordinal), lapsed.Columns.Order(StringComparer.Ordinal));

        var text = File.ReadAllText(ExpectedListPath);
        Assert.Empty(KeptAbandonColumnsNotRequired(text));

        // Must fire: a read with no mapping, and each column dropped from the required list.
        Assert.Equal([RowType + ".GraceEnd"], KeptAbandonReads(RowType + ".GraceEnd").Unmapped);
        Assert.All(IpRenewalDecisionRules.KeptAbandonColumns.Except(SetByDataverse), column =>
            Assert.Contains(column, KeptAbandonColumnsNotRequired(text.Replace($"'{column.Split('.')[1]}'", "'sprk_other'", StringComparison.Ordinal))));
    }

    [Fact(DisplayName = "IP renewal standing decision: StandingDerivationColumns is exactly what the derivation reads, and each but the right's family is in the required field-security list; controls fire")]
    public void TheStandingDerivation_ReadsThePinnedList_AndItIsRequired()
    {
        var start = MethodOf(typeof(IpRenewalDecisionRules), nameof(IpRenewalDecisionRules.StandingDecisionOf));
        var (columns, unmapped) = ReadsOf(start, ColumnsOfStandingFacts);
        Assert.Empty(unmapped);
        Assert.Equal(columns.Order(StringComparer.Ordinal), IpRenewalDecisionRules.StandingDerivationColumns.Order(StringComparer.Ordinal));
        Assert.Subset(columns.ToHashSet(StringComparer.Ordinal), KeyFieldsOfTheDerivation.Keys.ToHashSet(StringComparer.Ordinal));

        var text = File.ReadAllText(ExpectedListPath);
        Assert.Empty(DerivationColumnsNotRequired(text));
        Assert.Empty(KeyFieldsOfTheDerivation.Keys.Intersect(ExpectedColumns(text))); // a column that a target covers is no exception

        // Must fire: a read with no mapping, and each column dropped from the required list.
        var withoutParent = ColumnsOfStandingFacts.Where(p => p.Key != FactsType + ".ParentUnread").ToDictionary(p => p.Key, p => p.Value);
        Assert.Equal([FactsType + ".ParentUnread"], ReadsOf(start, withoutParent).Unmapped.Distinct());
        Assert.All(IpRenewalDecisionRules.StandingDerivationColumns.Except(KeyFieldsOfTheDerivation.Keys), column =>
            Assert.Contains(column, DerivationColumnsNotRequired(text.Replace($"'{column.Split('.')[1]}'", "'sprk_other'", StringComparison.Ordinal))));
    }

    [Fact(DisplayName = "IP renewal Settled control (must fire): a column dropped from the expected list, and a read with no mapping, are reported")]
    public void Controls_MustFire()
    {
        var text = File.ReadAllText(ExpectedListPath).Replace("'sprk_decisionactor', ", string.Empty, StringComparison.Ordinal);
        Assert.Equal(["sprk_iprenewal.sprk_decisionactor"],
            IpRenewalDecisionRules.SettledColumns.Where(c => !ExpectedColumns(text).Contains(c)));

        var withoutActor = ColumnsOfProperty.Where(p => p.Key != RowType + ".DecisionActor").ToDictionary(p => p.Key, p => p.Value);
        Assert.Equal([RowType + ".DecisionActor"], RealReads(withoutActor).Unmapped);

        // A Settled test that reads one more stored value, and a computed right property, is reported.
        var (columns, unmapped) = ReadsOf(MethodOf(typeof(Fixtures), nameof(Fixtures.ReadsMore)), ColumnsOfProperty);
        Assert.Equal([RowType + ".PaidOn"], unmapped);
        Assert.Contains("sprk_ipright.sprk_lifecycle", columns);
        Assert.Contains("sprk_ipclosedreason_ref.sprk_code", columns);
    }

    [Fact(DisplayName = "IP renewal Settled control (must fire): a value read inside the library Spaarke.Rules.Data, by code a BFF method calls, is seen; without its mapping it is reported")]
    public void AReadInsideTheLibrary_IsSeen()
    {
        var all = ColumnsOfProperty.Concat(ColumnsOfGateProperty).ToDictionary(p => p.Key, p => p.Value);
        var start = MethodOf(typeof(Fixtures), nameof(Fixtures.AsksTheLibrary));

        var (columns, unmapped) = ReadsOf(start, all);
        Assert.Empty(unmapped);
        Assert.Contains("sprk_iprenewal.sprk_periodnumber", columns);
        Assert.Contains("sprk_iprenewal.createdonbehalfby", columns);
        all.Remove(RowType + ".PeriodNumber");
        Assert.Equal([RowType + ".PeriodNumber"], ReadsOf(start, all).Unmapped.Distinct());
    }

    private static class Fixtures
    {
        /// <summary>Reads no value itself: the library method it calls does, through the row's interface.</summary>
        internal static int? AsksTheLibrary(IpRenewalDecisionRow row, Guid me) => IpRenewalHistory.CountedPeriod(row, me);

        internal static bool ReadsMore(IpRenewalDecisionRow row, IpRenewalRightStatus right) => row.PaidOn is not null || right.LapseRead;
    }
}
