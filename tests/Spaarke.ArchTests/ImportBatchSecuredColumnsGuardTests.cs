using System.Reflection;
using System.Text.RegularExpressions;
using Spaarke.Dataverse.Onboarding;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-data-onboarding-r1 task 049 (uac-r2 DEF-45): the columns that decide whether an import batch may load are named once in code
/// (<see cref="ImportBatchSecuredColumns"/>) and field-secured per environment by <c>scripts/dataverse/Setup-OnboardingBatchSecurity.ps1</c>.
/// Two properties are pinned: (a) every column <see cref="ImportBatchStateMachine.ApprovedFieldsMatch"/> compares, and every one the store
/// holds against the approval's Decision Record, is in the lists; (b) the lists equal the script's.
/// </summary>
/// <remarks>
/// <para><b>Signal and limits.</b> (a) derives each column from the method's parameter names by the table's naming rule (<c>sprk_</c> plus the
/// name in lower case, a lookup's <c>Id</c> suffix dropped), so a new compared value must be listed before the build passes. For the
/// Decision Record it derives them, by the same rule, from the batch values the store's two "as written" methods read (IL). (b) reads the
/// script's four top-level assignments as text; any form other than a plain list of quoted names, or a second assignment, fails.
/// What the script then does with the lists is its own Pester suite's. Enforced by: this guard (ArchTests in CI and the Stop hook).</para>
/// </remarks>
public class ImportBatchSecuredColumnsGuardTests
{
    private const string Script = "scripts/dataverse/Setup-OnboardingBatchSecurity.ps1";

    /// <summary>The column a compared parameter stands for.</summary>
    internal static string ColumnOf(string parameterName)
    {
        var name = parameterName.EndsWith("Id", StringComparison.Ordinal) ? parameterName[..^2] : parameterName;
        return "sprk_" + name.ToLowerInvariant();
    }

    /// <summary>The names the script assigns to <c>$<paramref name="variable"/></c>, or null when it is not one plain top-level assignment.</summary>
    internal static List<string>? ListIn(string script, string variable)
    {
        var assignments = Regex.Matches(script, $@"\$(?:script:|global:)?{variable}\s*(?:\+=|=(?!=))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var match = Regex.Match(
            script, $@"^\${variable}\s*=\s*(?:@\((?<list>[^()]*)\)|(?<list>'[^'\r\n]*'))[ \t]*\r?$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Multiline);
        if (assignments.Count != 1 || !match.Success)
        {
            return null;
        }

        var list = match.Groups["list"].Value;
        return Regex.IsMatch(list, @"^\s*'[a-z0-9_]+'(?:\s*,\s*'[a-z0-9_]+')*\s*$", RegexOptions.CultureInvariant)
            ? Regex.Matches(list, "'([^']+)'").Select(m => m.Groups[1].Value).ToList()
            : null;
    }

    private static void AssertSameColumns(IEnumerable<string> code, List<string>? script, string variable)
    {
        Assert.True(script is not null, $"{Script}: ${variable} is not one plain top-level list of quoted names, so it cannot be compared.");
        Assert.True(
            script.Order(StringComparer.Ordinal).SequenceEqual(code.Order(StringComparer.Ordinal), StringComparer.Ordinal),
            $"{Script}: ${variable} is [{string.Join(", ", script)}] but ImportBatchSecuredColumns names [{string.Join(", ", code)}].");
    }

    [Fact(DisplayName = "Task 049 (a): every column ApprovedFieldsMatch compares is a secured column")]
    public void EveryComparedColumn_IsListed()
    {
        var compared = typeof(ImportBatchStateMachine).GetMethod(nameof(ImportBatchStateMachine.ApprovedFieldsMatch))!
            .GetParameters().Select(p => ColumnOf(p.Name!)).ToList();

        Assert.Equal(9, compared.Distinct(StringComparer.Ordinal).Count()); // a value is compared or dropped: check the lists, then this count
        Assert.Empty(compared.Except(ImportBatchSecuredColumns.All, StringComparer.Ordinal));
    }

    /// <summary>The columns behind the batch values that the bodies of <paramref name="methods"/> read from an <see cref="ImportBatchSnapshot"/>.</summary>
    internal static List<string> SnapshotColumnsReadBy(IEnumerable<MethodBase> methods) =>
        methods.SelectMany(IlCallScan.ReferencedMethods)
            .Where(m => m.DeclaringType == typeof(ImportBatchSnapshot) && m.Name.StartsWith("get_", StringComparison.Ordinal))
            .Select(m => ColumnOf(m.Name["get_".Length..]))
            .Distinct(StringComparer.Ordinal)
            .ToList();

    private static MethodInfo StoreMethod(string name) =>
        typeof(ImportBatchStore).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static)
        ?? throw new InvalidOperationException($"ImportBatchStore.{name} moved or was renamed: re-point this test.");

    [Fact(DisplayName = "Task 049 (a): every column the store holds against the approval's Decision Record is a secured column")]
    public void EveryColumnHeldAgainstTheDecisionRecord_IsListed()
    {
        var read = SnapshotColumnsReadBy([StoreMethod("ApprovalBindingAsWritten"), StoreMethod("ApprovalIdAsWritten")]);
        var bound = typeof(ImportBatchStore).GetNestedType("ApprovalBinding", BindingFlags.NonPublic)!
            .GetProperties(BindingFlags.Public | BindingFlags.Instance).Length;

        Assert.Contains(ImportBatchStore.StatusChangedOnColumn, read); // the scan reads the bodies
        Assert.Equal(bound + 1, read.Count); // each bound value, and the approval link, comes from a column this test sees
        Assert.Empty(read.Except(ImportBatchSecuredColumns.All, StringComparer.Ordinal));
    }

    [Fact(DisplayName = "Task 049 guard control: a read of an unlisted batch value is seen, and a method that reads none gives none")]
    public void Control_SnapshotReads_AreSeen()
    {
        const BindingFlags own = BindingFlags.NonPublic | BindingFlags.Static;

        Assert.Equal(["sprk_failurecode"], SnapshotColumnsReadBy([typeof(ImportBatchSecuredColumnsGuardTests).GetMethod(nameof(ReadsAFailureCode), own)!]));
        Assert.DoesNotContain("sprk_failurecode", ImportBatchSecuredColumns.All);
        Assert.Empty(SnapshotColumnsReadBy([typeof(ImportBatchSecuredColumnsGuardTests).GetMethod(nameof(ReadsNothing), own)!]));
    }

    private static string? ReadsAFailureCode(ImportBatchSnapshot snapshot) => snapshot.FailureCode;

    private static int ReadsNothing(ImportBatchSnapshot snapshot) => snapshot.GetHashCode();

    [Fact(DisplayName = "Task 049: a column is in one list only")]
    public void TheLists_DoNotOverlap() =>
        Assert.Equal(ImportBatchSecuredColumns.All.Count, ImportBatchSecuredColumns.All.Distinct(StringComparer.Ordinal).Count());

    [Fact(DisplayName = "Task 049 (b): the security script secures exactly the columns the code lists")]
    public void TheScriptsLists_EqualTheCodes()
    {
        var path = Path.Combine(SourceScan.RepoRoot, Script);
        Assert.True(File.Exists(path), $"{Script} is missing: the listed columns are secured by no script.");
        var script = File.ReadAllText(path);

        AssertSameColumns(ImportBatchSecuredColumns.Approval, ListIn(script, "ApprovalColumns"), "ApprovalColumns");
        AssertSameColumns(ImportBatchSecuredColumns.Shared, ListIn(script, "SharedColumns"), "SharedColumns");
        AssertSameColumns([ImportBatchSecuredColumns.LoadedBy], ListIn(script, "LoadedByColumn"), "LoadedByColumn");
        AssertSameColumns(ImportBatchSecuredColumns.FallbackTeam, ListIn(script, "FallbackTeamColumns"), "FallbackTeamColumns");
    }

    [Fact(DisplayName = "Task 049 guard control (must fire): a missing, extra or renamed column, and an assignment that is not a plain list, are seen")]
    public void Control_ADifferentScript_Fails()
    {
        string[] code = ["sprk_a", "sprk_b"];

        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AssertSameColumns(code, ListIn("$X = @('sprk_a')", "X"), "X"));
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AssertSameColumns(code, ListIn("$X = @('sprk_a', 'sprk_b', 'sprk_c')", "X"), "X"));
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AssertSameColumns(code, ListIn("$X = @('sprk_a', 'sprk_c')", "X"), "X"));
        Assert.Null(ListIn("", "X"));
        Assert.Null(ListIn("# $X = @('sprk_a', 'sprk_b')", "X"));
        Assert.Null(ListIn("$X = @('sprk_a', $Other)", "X"));
        Assert.Null(ListIn("$X = @('sprk_a', 'sprk_b')\n$X += 'sprk_c'", "X"));
        Assert.Null(ListIn("$X = @('sprk_a', 'sprk_b')\n$script:X = @()", "X"));
        Assert.DoesNotContain(ColumnOf("someNewValue"), ImportBatchSecuredColumns.All);
    }

    [Fact(DisplayName = "Task 049 guard control (must not fire): the same columns in another order or over several lines, a use of the variable, and the naming rule")]
    public void Control_TheSameColumns_Pass()
    {
        AssertSameColumns(["sprk_a", "sprk_b"], ListIn("$X = @('sprk_b','sprk_a')\r\nforeach ($c in $X) { if ($X -eq 1) { } }\r\n", "X"), "X");
        AssertSameColumns(["sprk_a", "sprk_b"], ListIn("$X = @(\n    'sprk_a',\n    'sprk_b'\n)\n", "X"), "X");
        AssertSameColumns(["sprk_a"], ListIn("$X = 'sprk_a'\r\n$Xs = 'other'\r\n", "X"), "X");
        Assert.Equal(ImportBatchStore.ApprovedMappingVersionColumn, ColumnOf("approvedMappingVersion"));
        Assert.Equal(ImportBatchStore.ApprovalColumn, ColumnOf("approvalId"));
    }
}
