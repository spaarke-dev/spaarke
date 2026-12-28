using System.Text.RegularExpressions;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// ontology-platform-r1 task 025b (owner decision D-122): a matter's or project's spend, budget and utilization have ONE definition,
/// <c>FinanceBaseValues</c>, used by the rollup that stores them (<c>FinanceRollupService</c>) and the Signal evaluator that judges a
/// Threshold rule from the base rows (<c>SignalEvaluator</c>). If either grew its own status set or its own percent formula, a Signal
/// would state a number the matter form does not show.
/// </summary>
/// <remarks>
/// Enforced by: this source scan (CI and the Stop hook); since task 165b-4 the three spend readers are also compared on one fixture
/// (<c>SpendServerWrittenSourcesTests</c>, O6 parity), which observes the figures but not a private copy of the status set or formula. Controls: <see cref="TheDetector_FiresOnAPrivateCopy"/>
/// and <see cref="TheDetector_StaysQuietOnTheSharedCall"/> prove the rule can fail and can pass.
/// </remarks>
public class FinanceBaseValuesSingleDefinitionGuardTests
{
    // ebilling-r1 task 015 (D-41, D-103): the counted set is statuscode Approved, Sent to AP, Paid (In Review is not counted). The
    // publisher-range values 659490000..659490004 are what a private copy would spell (a bare 1 is undetectable and is never spelled
    // alone). A private list built from the named constants (InvoiceStatusCodes.X) is the same copy by another spelling, so it is
    // flagged too: both consumers take the set from FinanceBaseValues.CountedInvoiceStatuses and name no status themselves.
    private static readonly Regex CountedStatusLiteral = new(@"\b65949000[0-4]\b", RegexOptions.Compiled);
    private static readonly Regex CountedStatusConstant = new(@"\bInvoiceStatusCodes\.", RegexOptions.Compiled);
    private static readonly Regex PercentFormula = new(@"\*\s*100m?\b", RegexOptions.Compiled);
    // ebilling-r1 049 (D-102, D-104): the held predicate (a blocked submission's status and reason code) is defined once, in
    // FinanceBaseValues.HeldSubmissionConditions. A consumer that spells the submission columns or the reason code has its own copy.
    private static readonly Regex HeldPredicateSpelling = new(@"sprk_processingstatus|sprk_outcomereasoncode|ebilling\.submission\.blocked", RegexOptions.Compiled);

    // ebilling-r1 D-130: the spend AMOUNT rule (approved total, else billed total) is defined once, in FinanceBaseValues.SpendAmount /
    // SumSpend / SpendAmountColumns. A consumer that names either amount column has its own copy (and would drift, e.g. back to the
    // billed total alone).
    private static readonly Regex AmountRuleSpelling = new(
        @"sprk_approvedtotal|sprk_totalamount|InvoiceApprovedTotal|InvoiceTotalAmount|Invoice_TotalAmount", RegexOptions.Compiled);

    internal static IReadOnlyList<string> Violations(string code)
    {
        var found = new List<string>();
        if (!code.Contains("FinanceBaseValues.", StringComparison.Ordinal)) found.Add("does not call FinanceBaseValues");
        if (CountedStatusLiteral.IsMatch(code)) found.Add("spells an invoice statuscode (659490000-659490004) instead of FinanceBaseValues.CountedInvoiceStatuses");
        if (CountedStatusConstant.IsMatch(code)) found.Add("names an InvoiceStatusCodes value instead of using FinanceBaseValues.CountedInvoiceStatuses");
        if (PercentFormula.IsMatch(code)) found.Add("multiplies by 100 itself instead of FinanceBaseValues.UtilizationPercent");
        if (HeldPredicateSpelling.IsMatch(code)) found.Add("spells the held-submission predicate instead of FinanceBaseValues.HeldSubmissionConditions");
        if (AmountRuleSpelling.IsMatch(code)) found.Add("names an invoice amount column instead of FinanceBaseValues.SpendAmount / SumSpend / SpendAmountColumns");
        return found;
    }

    private static string CodeOf(string relativePath)
    {
        var path = Path.Combine(SourceScan.RepoRoot, "src", "server", "api", "Sprk.Bff.Api", relativePath.Replace('/', Path.DirectorySeparatorChar));
        return string.Join('\n', SourceScan.ReadLines(path)
            .Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal) && !l.TrimStart().StartsWith("*", StringComparison.Ordinal)));
    }

    [Theory(DisplayName = "Task 025b: the rollup and the Signal evaluator share ONE definition of spend, budget and utilization")]
    [InlineData("Services/Finance/FinanceRollupService.cs")]
    [InlineData("Services/Signals/SignalEvaluator.cs")]
    public void RollupAndEvaluator_UseFinanceBaseValues_AndKeepNoPrivateCopy(string relativePath) =>
        Assert.True(Violations(CodeOf(relativePath)).Count == 0,
            relativePath + ": " + string.Join("; ", Violations(CodeOf(relativePath))));

    // The AI tool handler totals spend with the same amount rule (D-130). It keeps its own utilization arithmetic (not in scope here), so
    // only the amount rule is guarded for it. Task 165b-4: it reads the invoices through the shared counted reader (the approve-record
    // filter) and sums them with SumSpend (SpendAmount per row).
    [Fact(DisplayName = "ebilling-r1 D-130: the financial calculation tool handler takes the spend amount from FinanceBaseValues, with no copy of the rule")]
    public void TheToolHandler_UsesTheSharedAmountRule()
    {
        var code = CodeOf("Services/Finance/Tools/FinancialCalculationToolHandler.cs");
        Assert.DoesNotMatch(AmountRuleSpelling, code);
        Assert.True(code.Contains("FinanceBaseValues.SpendAmount(", StringComparison.Ordinal) || code.Contains("FinanceBaseValues.SumSpend(", StringComparison.Ordinal),
            "the tool sums with FinanceBaseValues.SpendAmount / SumSpend");
        Assert.Contains("FinanceBaseValues.ReadCountedInvoicesAsync(", code, StringComparison.Ordinal);
    }

    // ebilling-r1 task 198 (ISS-063, #3832): the matter finance summary reports the rollup's counted spend. It reads the invoices through the
    // shared counted reader and computes with the rollup's own figures, and keeps no copy of the status set, the formula or the held
    // predicate. Its recent-invoices listing names the billed total (AmountColumnBaseline), so the amount-rule check is not applied to it.
    // It no longer reads the retired spend snapshot or spend signal tables.
    [Fact(DisplayName = "ebilling-r1 198: the finance summary reads counted spend through the shared reader and the rollup's figures, with no copy and no snapshot read")]
    public void TheFinanceSummary_UsesTheSharedCountedReader_AndReadsNoSnapshot()
    {
        var code = CodeOf("Services/Finance/FinanceSummaryService.cs");
        Assert.Contains("FinanceBaseValues.ReadCountedInvoicesAsync(", code, StringComparison.Ordinal);
        Assert.Contains("FinanceRollupService.ComputeSpendFigures(", code, StringComparison.Ordinal);
        Assert.Contains("FinanceRollupService.QueryBudgetAsync(", code, StringComparison.Ordinal);
        var violations = Violations(code).Where(v => !v.StartsWith("names an invoice amount column", StringComparison.Ordinal)).ToList();
        Assert.True(violations.Count == 0, "Services/Finance/FinanceSummaryService.cs: " + string.Join("; ", violations));
        Assert.DoesNotContain("sprk_spendsnapshot", code, StringComparison.Ordinal);
        Assert.DoesNotContain("sprk_spendsignal", code, StringComparison.Ordinal);
    }

    // ebilling-r1 task 198 (ADR-015, NFR-05; review round 1 F2): finance logs carry ids and counts only, never money. Every logger call
    // (`.Log(`, `.LogTrace(` … `.LogCritical(`) in the BFF's Services/Finance/** and Api/Finance/** is read whole, across lines, with the string
    // constants of its file that it names; a message-template placeholder whose name contains Spend, Amount, Budget, Total, Billed, Variance,
    // Utilization or Velocity (any case) fails, unless the name is a count, an id or a size (AllowedPlaceholder). Comment lines are ignored.
    // Enforced by: this source scan (CI and the Stop hook); TheSpendLogScan_FiresOnMoney_AndStaysQuietOnCountsIdsAndSizes is its control.
    private static readonly Regex MoneyWord = new("spend|amount|budget|total|billed|variance|utilization|velocity", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex LoggerCall = new(@"\.Log(?:Trace|Debug|Information|Warning|Error|Critical)?\s*\(", RegexOptions.Compiled);
    private static readonly Regex StringLiteral = new(@"""(?:[^""\\]|\\.)*""", RegexOptions.Compiled);
    private static readonly Regex StringConstant = new(@"const\s+string\s+(\w+)\s*=\s*((?:""(?:[^""\\]|\\.)*""\s*\+?\s*)+);", RegexOptions.Compiled);
    private static readonly Regex Placeholder = new(@"(?<!\{)\{([A-Za-z_]\w*)(?:[,:][^}]*)?\}", RegexOptions.Compiled);

    /// <summary>True for a placeholder name that holds no money: a count (*Count: InvoiceCount, BudgetCount, TotalCount), an id (*Id: BudgetId),
    /// a duration (*Ms) or a size in megabytes (*Mb: BudgetMb, the supporting-documents size limit). No other name in scope needs an
    /// exception today; add one here only with its reason.</summary>
    internal static bool AllowedPlaceholder(string name) =>
        name.EndsWith("Count", StringComparison.OrdinalIgnoreCase) || name.EndsWith("Id", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith("Ms", StringComparison.OrdinalIgnoreCase) || name.EndsWith("Mb", StringComparison.OrdinalIgnoreCase);

    /// <summary>"path: {Name}" for every money placeholder in a logger call's template, in path order.</summary>
    internal static IReadOnlyList<string> MoneyLogPlaceholders(IEnumerable<(string Path, string Code)> sources)
    {
        var found = new List<string>();
        foreach (var (path, raw) in sources)
        {
            var code = StripComments(raw);
            // A file can declare the same constant name twice (nested types); the scan reads every value of a named constant.
            var constants = StringConstant.Matches(code)
                .GroupBy(m => m.Groups[1].Value, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => string.Concat(g.SelectMany(m => StringLiteral.Matches(m.Groups[2].Value)).Select(l => l.Value)), StringComparer.Ordinal);
            foreach (Match call in LoggerCall.Matches(code))
            {
                var span = CallArguments(code, call.Index + call.Length);
                var text = string.Concat(StringLiteral.Matches(span).Select(l => l.Value))
                    + string.Concat(constants.Where(c => Regex.IsMatch(span, @"\b" + c.Key + @"\b")).Select(c => c.Value));
                found.AddRange(Placeholder.Matches(text).Select(p => p.Groups[1].Value)
                    .Where(n => MoneyWord.IsMatch(n) && !AllowedPlaceholder(n)).Select(n => path + ": {" + n + "}"));
            }
        }

        return found.Distinct(StringComparer.Ordinal).OrderBy(f => f, StringComparer.Ordinal).ToList();
    }

    /// <summary>The text from <paramref name="start"/> (just after a call's opening parenthesis) to its closing one, skipping string literals.</summary>
    private static string CallArguments(string code, int start)
    {
        var depth = 1;
        var i = start;
        while (i < code.Length && depth > 0)
        {
            var c = code[i];
            if (c == '"')
            {
                i++;
                while (i < code.Length && code[i] != '"') i += code[i] == '\\' ? 2 : 1;
            }
            else if (c == '(') depth++;
            else if (c == ')') depth--;
            i++;
        }

        return code[start..Math.Min(i, code.Length)];
    }

    private static IEnumerable<(string Path, string Code)> FinanceLogScanScope()
    {
        var bff = Path.Combine(SourceScan.RepoRoot, "src", "server", "api", "Sprk.Bff.Api");
        var roots = new[] { Path.Combine(bff, "Services", "Finance"), Path.Combine(bff, "Api", "Finance") };
        return SourceScan.ServerSourceFiles()
            .Where(f => roots.Any(r => f.StartsWith(r + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
            .Select(f => (RelativeToBff(f), SourceScan.ReadText(f)));
    }

    [Fact(DisplayName = "ebilling-r1 198 (ADR-015): no finance log template names money (spend, amount, budget, total, billed, variance, utilization, velocity)")]
    public void NoFinanceLogTemplate_NamesASpendAmount()
    {
        var scope = FinanceLogScanScope().ToList();
        Assert.NotEmpty(scope);
        var found = MoneyLogPlaceholders(scope);
        Assert.True(found.Count == 0,
            "logs money (ADR-015: ids and counts only; drop the placeholder and its argument, or, if it is a count, id or size, name it so): "
            + string.Join(", ", found));
    }

    [Fact(DisplayName = "ebilling-r1 198 control: the money-log scan fires on money placeholders (multi-line, constants) and stays quiet on counts, ids, sizes and comments")]
    public void TheSpendLogScan_FiresOnMoney_AndStaysQuietOnCountsIdsAndSizes()
    {
        var found = MoneyLogPlaceholders(new[]
        {
            ("A.cs", "_logger.LogInformation(\"Done {EntityId}: TotalSpend={TotalSpend:C}\", id, total);"),
            ("B.cs", "_logger.LogDebug(\n    \"Budget {Budget} spend {Spend:C}\",\n    budget, spend);"),
            ("C.cs", "logger.LogWarning(\n  \"Invoice {InvoiceId} billed {Billed} pending {PendingSpend}\", id, b, p);"),
            ("D.cs", "private const string M = \"Variance {BudgetVariance}\"; void F() { _logger.Log(LogLevel.Information, M, v); }"),
            ("E.cs", "_logger.LogInformation(\"Done {EntityId}: {InvoiceCount} invoices, {BudgetCount} budgets, budget {BudgetId}, {BudgetMb} MB\", id, n, m, b, s);"),
            ("F.cs", "// _logger.LogInformation(\"once logged {TotalSpend:C}\", t);\nvar subject = $\"AP export: {total}\";"),
            ("G.cs", "_logger.LogInformation(\"Rule {{feeTotal}} {RuleId}\", id);"),
        });

        Assert.Equal(new[] { "A.cs: {TotalSpend}", "B.cs: {Budget}", "B.cs: {Spend}", "C.cs: {Billed}", "C.cs: {PendingSpend}", "D.cs: {BudgetVariance}" }, found);
    }

    // ebilling-r1 D-130 (ontology-r1 review): widened from the three named consumers to ALL of src/server/**. A new reader that names an
    // invoice amount column can be a second copy of the spend rule (and drift back to the billed total). The files below already name a
    // column and are NOT spend sums (reasons from projects/ebilling-r1/notes/049-spend-approved-total.md "Paths left alone"); FinanceBaseValues
    // itself is the definition. This is a RATCHET: a file not listed that names a column fails; a listed file that no longer does fails, so
    // the baseline only shrinks. Comment lines are ignored (as in CodeOf).
    private static readonly IReadOnlyDictionary<string, string> AmountColumnBaseline = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Infrastructure/DI/ExternalAccessModule.cs"] = "column allow-list for the external SPA's invoice detail; no sum",
        ["Services/Finance/ApExportService.cs"] = "AP export (task 150): writes each invoice's own approved total as the ApprovedTotal column and sums them for the batch total (the amount payable); not a spend rollup",
        ["Services/Finance/FinanceSummaryService.cs"] = "recent-invoices listing: each invoice's own billed total, not a spend sum (DTO contract)",
        ["Services/Finance/InvoiceReviewService.cs"] = "holds the sprk_invoice column-name constants the submission persister writes (050a: it no longer writes an invoice); no sum",
        ["Services/Finance/InvoiceTotalsService.cs"] = "writes sprk_totalamount / sprk_approvedtotal (the source of the amount)",
        ["Services/Insights/LiveFacts/InvoiceLiveFactResolver.cs"] = "per-invoice fact documented as the billed total; not an aggregate",
        // customer-provisioning-orchestration-r1 task 268 (L2 control plane, outside the BFF): H7b S26 names the seven EB-D-200 columns
        // to verify their field-security lock (ebilling task 166). It reads metadata and profile grants, never an amount.
        ["../../services/Sprk.Provisioning.ControlPlane.Core/Handlers/SecureRecordSetup/SecureRecordSetupProcedure.cs"] =
            "H7b S26 (task 268): the column names whose field-security lock it verifies; reads no amount, no sum",
        ["../../services/Sprk.Provisioning.ControlPlane.Tests/Handlers/SecureRecordSetup/SecureRecordSetupProcedureTests.cs"] =
            "tests of H7b S26 (task 268): seed and break the lock on named columns; no amount, no sum",
        ["../../services/Sprk.Provisioning.ControlPlane.Tests/Handlers/SecureRecordSetup/H7bSecureRecordSetupHandlerTests.cs"] =
            "test of H7b S26 (task 268): unsecures a named column; no amount, no sum",
        // spaarke-SPA-external-access-platform-r4 D-25 (#2960): H12b seeds the external record Invoices grid configuration, whose Total
        // column displays each invoice's own sprk_totalamount. It writes a configuration row; it reads no amount and sums nothing.
        ["../../services/Sprk.Provisioning.ControlPlane.Core/Handlers/AppConfigSeed/ExternalRecordInvoicesGridConfiguration.cs"] =
            "D-25: the external Invoices grid configuration's Total column (each invoice's own total, displayed); no read, no sum",
        ["../../services/Sprk.Provisioning.ControlPlane.Tests/Handlers/ExternalRecordInvoicesGridConfigurationTests.cs"] =
            "tests of the D-25 Invoices grid configuration: assert the configured column list; no amount read, no sum",
    };

    private static string RelativeToBff(string file) =>
        Path.GetRelativePath(Path.Combine(SourceScan.RepoRoot, "src", "server", "api", "Sprk.Bff.Api"), file).Replace('\\', '/');

    internal static IReadOnlyList<string> FilesNamingAnAmountColumn(IEnumerable<(string Path, string Code)> sources) =>
        sources.Where(s => AmountRuleSpelling.IsMatch(StripComments(s.Code))).Select(s => s.Path).OrderBy(p => p, StringComparer.Ordinal).ToList();

    private static string StripComments(string code) => string.Join('\n', code.Split('\n')
        .Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal) && !l.TrimStart().StartsWith("*", StringComparison.Ordinal)));

    [Fact(DisplayName = "ebilling-r1 D-130: no source under src/server/** outside FinanceBaseValues and the baselined non-spend files names an invoice amount column")]
    public void NoServerSource_OutsideTheBaseline_NamesAnInvoiceAmountColumn()
    {
        var named = FilesNamingAnAmountColumn(SourceScan.ServerSourceFiles().Select(f => (RelativeToBff(f), SourceScan.ReadText(f))))
            .Where(p => p != "Services/Finance/FinanceBaseValues.cs").ToList();

        Assert.True(named.Except(AmountColumnBaseline.Keys).Count() == 0,
            "names an invoice amount column (a possible second copy of the D-130 spend rule); use FinanceBaseValues.SpendAmount / SumSpend / SpendAmountColumns, "
            + "or, if it is not a spend sum, add it to AmountColumnBaseline with the reason: " + string.Join(", ", named.Except(AmountColumnBaseline.Keys)));
        Assert.True(AmountColumnBaseline.Keys.Except(named).Count() == 0,
            "baseline entries that no longer name an amount column (remove them, the ratchet only shrinks): " + string.Join(", ", AmountColumnBaseline.Keys.Except(named)));
    }

    [Fact(DisplayName = "ebilling-r1 D-130 control: the widened scan fires on a new file that names an amount column, and stays quiet on a comment and on the shared call")]
    public void TheWidenedScan_FiresOnANewFile_AndStaysQuietOnACommentAndTheSharedCall()
    {
        var found = FilesNamingAnAmountColumn(new[]
        {
            ("Services/Reports/SpendReport.cs", "var a = row.GetAttributeValue<Money>(\"sprk_approvedtotal\");"),
            ("Services/Reports/Commented.cs", "// sprk_approvedtotal is read by FinanceBaseValues\n/// <c>sprk_totalamount</c>\nvar t = FinanceBaseValues.SumSpend(rows);"),
        });

        Assert.Equal(new[] { "Services/Reports/SpendReport.cs" }, found);
    }

    [Fact(DisplayName = "Task 025b control: the detector fires on a private copy of the status set and the formula")]
    public void TheDetector_FiresOnAPrivateCopy()
    {
        var copy = "var u = spend / budget * 100m; var s = new[] { 1, 659490000, 659490001, 659490002 };";
        Assert.Equal(3, Violations(copy).Count);
    }

    [Fact(DisplayName = "ebilling-r1 015 control: the detector fires on a private list of InvoiceStatusCodes constants")]
    public void TheDetector_FiresOnAPrivateListOfNamedStatusConstants()
    {
        var copy = "var s = new[] { InvoiceStatusCodes.Approved, InvoiceStatusCodes.SentToAp, InvoiceStatusCodes.Paid }; var c = FinanceBaseValues.X;";
        Assert.Equal(new[] { "names an InvoiceStatusCodes value instead of using FinanceBaseValues.CountedInvoiceStatuses" }, Violations(copy));
    }

    [Fact(DisplayName = "ebilling-r1 049 control: the detector fires on a private copy of the held predicate")]
    public void TheDetector_FiresOnAPrivateHeldPredicate()
    {
        var copy = "var c = FinanceBaseValues.X; q.AddCondition(\"sprk_outcomereasoncode\", ConditionOperator.Equal, \"ebilling.submission.blocked\");";
        Assert.Equal(new[] { "spells the held-submission predicate instead of FinanceBaseValues.HeldSubmissionConditions" }, Violations(copy));
    }

    [Fact(DisplayName = "ebilling-r1 049 control: the detector stays quiet on the shared held predicate")]
    public void TheDetector_StaysQuietOnTheSharedHeldPredicate() =>
        Assert.Empty(Violations("foreach (var (column, value) in FinanceBaseValues.HeldSubmissionConditions) { link.AddCondition(column, ConditionOperator.Equal, value); }"));

    [Fact(DisplayName = "ebilling-r1 D-130 control: the detector fires on a private copy of the spend amount rule")]
    public void TheDetector_FiresOnAPrivateAmountRule()
    {
        var copy = "var c = FinanceBaseValues.X; var a = e.GetAttributeValue<Money>(\"sprk_approvedtotal\")?.Value ?? e.GetAttributeValue<Money>(Invoice_TotalAmount)?.Value ?? 0m;";
        Assert.Equal(new[] { "names an invoice amount column instead of FinanceBaseValues.SpendAmount / SumSpend / SpendAmountColumns" }, Violations(copy));
    }

    [Fact(DisplayName = "ebilling-r1 D-130 control: the detector stays quiet on the shared amount rule")]
    public void TheDetector_StaysQuietOnTheSharedAmountRule() =>
        Assert.Empty(Violations("var total = FinanceBaseValues.SumSpend(invoices); var one = FinanceBaseValues.SpendAmount(invoice); var cols = FinanceBaseValues.SpendAmountColumns;"));

    [Fact(DisplayName = "Task 025b control: the detector stays quiet on the shared call")]
    public void TheDetector_StaysQuietOnTheSharedCall() =>
        Assert.Empty(Violations("var u = FinanceBaseValues.UtilizationPercent(spend, budget);"));

    [Fact(DisplayName = "ebilling-r1 015 control: the detector stays quiet on the shared status set, and on a name that only resembles the constants")]
    public void TheDetector_StaysQuietOnTheSharedStatusSet() =>
        Assert.Empty(Violations("var s = FinanceBaseValues.CountedInvoiceStatuses.Cast<object>().ToArray(); var t = MyInvoiceStatusCodes.X;"));
}
