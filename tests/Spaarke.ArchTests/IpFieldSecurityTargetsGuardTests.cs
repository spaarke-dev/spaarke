using System.Text.RegularExpressions;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-ip-module-r1 DEF-40: the field-security targets of <c>scripts/Set-IpFieldSecurity.ps1</c> and the BFF's create-rules registry say the same thing
/// about the IP columns only the application writes. The script reads its columns from <c>scripts/common/IpRenewalExpectedSecuredColumns.psd1</c>, one
/// block per target; this pins that file to <see cref="RecordTableRules"/> both ways:
/// <list type="number">
/// <item>a column of a target is <see cref="RecordTableRule.WriterOnlyColumns"/>, so no generic write can set it: such a write would fail once it is
/// secured. The one exception is pinned (<see cref="CreatedByTheApplication"/>);</item>
/// <item>every writer-only column of the targets' tables is in a target or in <see cref="NotSecured"/> with its reason; a stale entry fails;</item>
/// <item>the columns <c>-Verify</c> names when secured are the ones a change compares with the caller's own read
/// (<see cref="IpKeyChangePersonGuardTests.ComparedOnTheCallersRead"/>), and no target secures one.</item>
/// </list>
/// Enforced by: this guard (ArchTests, Stop hook and CI), with must-fire controls (a column generic writes may set; a writer-only column left out; a stale
/// reason) and the real list as the must-not-fire control.
/// </summary>
/// <remarks><b>Maintenance.</b> A new writer-only column on one of these tables fires until it is added to a block or to <see cref="NotSecured"/>. A column
/// joins a block with uac-r2's sign-off, and the deployed build that makes it writer-only is what the target's confirmation switch states.</remarks>
public class IpFieldSecurityTargetsGuardTests
{
    private static readonly string[] TargetNames = ["IpRenewalInstruction", "IpRenewalRow", "IpRightLastChangedBy", "IpRightStatus"];

    /// <summary>Not writer-only and still secured: every generic update refuses it, and the BFF's create sends it as the application.</summary>
    private static readonly IReadOnlyDictionary<string, string> CreatedByTheApplication = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["sprk_ipright.sprk_stageid"] = "Fixed after create; the create of a right takes the stage it starts in and writes it as the application (CallerWriteAuthorization.IsStageOfANewRight).",
    };

    private const string Landing = "Landing column: only the import writer writes it. Outside DEF-40's required list.";
    private const string ReferenceNumber = "Reference number: only the allocator writes it (FR-15). Outside DEF-40's required list.";
    private const string Compared = "Derived from the stage; a change compares it with the caller's own read, so it stays readable to the caller (IpKeyChangePerson).";

    /// <summary>The writer-only columns of the targets' tables that no target secures, each with the reason.</summary>
    internal static readonly IReadOnlyDictionary<string, string> NotSecured = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["sprk_ipfamily.sprk_importbatchid"] = Landing,
        ["sprk_ipfamily.sprk_referencenumberalias"] = ReferenceNumber,
        ["sprk_ipfamily.sprk_referencenumbernorm"] = ReferenceNumber,
        ["sprk_ipfamily.sprk_sourceasof"] = Landing,
        ["sprk_ipfamily.sprk_sourceetag"] = Landing,
        ["sprk_ipfamily.sprk_sourceid"] = Landing,
        ["sprk_ipfamily.sprk_sourcesystem"] = Landing,
        ["sprk_iprenewal.sprk_decisionreason"] = "The text a person gives with the decision, written with it; the Settled test does not read it. Outside DEF-40's required list.",
        ["sprk_iprenewal.sprk_importbatchid"] = Landing,
        ["sprk_iprenewal.sprk_sourceasof"] = Landing,
        ["sprk_iprenewal.sprk_sourceetag"] = Landing,
        ["sprk_iprenewal.sprk_sourceid"] = Landing,
        ["sprk_iprenewal.sprk_sourcesystem"] = Landing,
        ["sprk_ipright.sprk_filingbatchid"] = "The family wizard's run key: only the member writer writes it. Outside DEF-40's required list.",
        ["sprk_ipright.sprk_importbatchid"] = Landing,
        ["sprk_ipright.sprk_localfields"] = "The list of fields edited on the right itself (IpFieldOwnership). Outside DEF-40's required list.",
        ["sprk_ipright.sprk_nextrenewaldate"] = "A copy for lists: the renewal writer writes it with the period's row, which is the record. Outside DEF-40's required list.",
        ["sprk_ipright.sprk_referencenumber"] = ReferenceNumber,
        ["sprk_ipright.sprk_referencenumberalias"] = ReferenceNumber,
        ["sprk_ipright.sprk_referencenumbernorm"] = ReferenceNumber,
        ["sprk_ipright.sprk_sourceasof"] = Landing,
        ["sprk_ipright.sprk_sourceetag"] = Landing,
        ["sprk_ipright.sprk_sourceid"] = Landing,
        ["sprk_ipright.sprk_sourcesystem"] = Landing,
        ["sprk_ipright.sprk_st27stage"] = Compared,
        ["sprk_ipright.sprk_st27state"] = Compared,
        ["sprk_ipright.sprk_wizardmemberkey"] = "The family wizard's run key: only the member writer writes it. Outside DEF-40's required list.",
    };

    private static string Script(params string[] parts) => File.ReadAllText(Path.Combine([SourceScan.RepoRoot, "scripts", .. parts]));

    private static string ListText() => Script("common", "IpRenewalExpectedSecuredColumns.psd1");

    /// <summary>The columns ('table.column') of each block of the list.</summary>
    internal static IReadOnlyDictionary<string, IReadOnlySet<string>> Blocks(string psd1) =>
        Regex.Matches(psd1, @"^    (?<b>\w+)\s*=\s*@\{(?<body>.*?)^    \}", RegexOptions.Multiline | RegexOptions.Singleline)
            .ToDictionary(m => m.Groups["b"].Value, m => IpRenewalSettledColumnsFieldSecurityGuardTests.ExpectedColumns(m.Groups["body"].Value), StringComparer.Ordinal);

    /// <summary>Every difference between the targets and the registry, both ways.</summary>
    internal static List<string> Differences(IReadOnlyCollection<string> targeted, IReadOnlyDictionary<string, string> notSecured)
    {
        static (string Table, string Column) Split(string pair) => (pair.Split('.')[0], pair.Split('.')[1]);
        static bool WriterOnly(string pair) => RecordTableRules.Get(Split(pair).Table).WriterOnlyColumns.Contains(Split(pair).Column);

        var problems = targeted.Where(p => !WriterOnly(p) && !(CreatedByTheApplication.ContainsKey(p)
                                               && RecordTableRules.Get(Split(p).Table).FixedAfterCreateColumns.Contains(Split(p).Column)))
            .Select(p => $"{p} is secured by a target, but a generic write may still set it (not in RecordTableRules' WriterOnlyColumns)").ToList();
        problems.AddRange(targeted.Select(p => Split(p).Table).Distinct()
            .SelectMany(t => RecordTableRules.Get(t).WriterOnlyColumns.Select(c => $"{t}.{c}"))
            .Where(p => !targeted.Contains(p) && !notSecured.ContainsKey(p))
            .Select(p => $"{p} is writer-only, but in no target and without a reason in NotSecured"));
        problems.AddRange(notSecured.Keys.Where(p => targeted.Contains(p) || !WriterOnly(p))
            .Select(p => $"{p} is a stale NotSecured entry (now in a target, or no longer writer-only)"));
        return problems.Order(StringComparer.Ordinal).ToList();
    }

    private static List<string> Targeted(string psd1)
    {
        var blocks = Blocks(psd1);
        return TargetNames.SelectMany(t => blocks[t]).ToList();
    }

    [Fact(DisplayName = "IP field security: the targets' columns and the registry's writer-only columns agree, both ways")]
    public void TheTargetsMatchTheRegistry()
    {
        var targeted = Targeted(ListText());
        var problems = Differences(targeted, NotSecured);
        Assert.True(problems.Count == 0, "scripts/common/IpRenewalExpectedSecuredColumns.psd1 and RecordTableRules disagree:\n  " + string.Join("\n  ", problems));

        Assert.Equal(targeted.Count, targeted.Distinct(StringComparer.Ordinal).Count());
        Assert.All(NotSecured.Values.Concat(CreatedByTheApplication.Values), reason => Assert.False(string.IsNullOrWhiteSpace(reason)));
    }

    [Fact(DisplayName = "IP field security: the list holds the four targets and one column no target secures, which every generic write refuses")]
    public void TheListHoldsTheFourTargets()
    {
        var blocks = Blocks(ListText());

        Assert.Equal(TargetNames.Append("NoTarget").Order(StringComparer.Ordinal), blocks.Keys.Order(StringComparer.Ordinal));
        Assert.All(blocks.Values, b => Assert.NotEmpty(b));
        Assert.Equal(["sprk_ipclosedreason_ref.sprk_code"], blocks["NoTarget"]);
        Assert.Contains("sprk_code", RecordTableRules.Get("sprk_ipclosedreason_ref").FixedAfterCreateColumns);
    }

    [Fact(DisplayName = "IP field security: -Verify names exactly the columns compared on the caller's read, and no target secures one")]
    public void TheCallersReadListMatchesTheComparison()
    {
        var line = Regex.Match(ListText(), @"^    ComparedOnTheCallersRead\s*=\s*@\((?<c>[^)]*)\)", RegexOptions.Multiline);
        var listed = Regex.Matches(line.Groups["c"].Value, @"'(sprk_\w+)'").Select(m => m.Groups[1].Value).ToList();

        Assert.Equal(IpKeyChangePersonGuardTests.ComparedOnTheCallersRead.Order(StringComparer.Ordinal), listed.Order(StringComparer.Ordinal));
        Assert.Empty(listed.Select(c => $"sprk_ipright.{c}").Intersect(Targeted(ListText())));
    }

    [Fact(DisplayName = "IP field security: the one mechanism takes each target's columns from the list, and the entry script names the same targets")]
    public void TheScriptsReadTheList()
    {
        var engine = Script("Set-DocumentPointerFieldSecurity.ps1");
        Assert.Contains("$IpColumnList = Import-PowerShellDataFile -LiteralPath (Join-Path $PSScriptRoot 'common/IpRenewalExpectedSecuredColumns.psd1')", engine);
        Assert.Contains("foreach ($c in $IpColumnList.ComparedOnTheCallersRead)", engine);
        Assert.All(TargetNames, t => Assert.Matches($@"(?m)^    {t} = @\{{\s*Pairs = @\(Get-IpPair '{t}'\)", engine));

        var entry = Regex.Match(Script("Set-IpFieldSecurity.ps1"), @"\[ValidateSet\((?<t>[^)]*)\)\]\[string\]\$Target");
        Assert.Equal(TargetNames, Regex.Matches(entry.Groups["t"].Value, @"'(\w+)'").Select(m => m.Groups[1].Value).Order(StringComparer.Ordinal));
    }

    [Fact(DisplayName = "IP field security controls: a column generic writes may set, a writer-only column left out and a stale reason each fire")]
    public void Controls_MustFire()
    {
        var targeted = Targeted(ListText());

        // Payer is a person's column; the filing date is fixed after create but not an application-written create column.
        Assert.StartsWith("sprk_iprenewal.sprk_payer is secured by a target", Assert.Single(Differences([.. targeted, "sprk_iprenewal.sprk_payer"], NotSecured)));
        Assert.StartsWith("sprk_ipright.sprk_filingdate is secured by a target", Assert.Single(Differences([.. targeted, "sprk_ipright.sprk_filingdate"], NotSecured)));

        Assert.StartsWith("sprk_iprenewal.sprk_paidon is writer-only", Assert.Single(Differences([.. targeted.Where(p => p != "sprk_iprenewal.sprk_paidon")], NotSecured)));
        Assert.StartsWith("sprk_ipright.sprk_st27state is writer-only",
            Assert.Single(Differences(targeted, NotSecured.Where(n => n.Key != "sprk_ipright.sprk_st27state").ToDictionary(n => n.Key, n => n.Value))));

        var stale = new Dictionary<string, string>(NotSecured, StringComparer.Ordinal) { ["sprk_iprenewal.sprk_payer"] = "x", ["sprk_iprenewal.sprk_paidon"] = "x" };
        Assert.Equal(2, Differences(targeted, stale).Count(p => p.Contains("stale NotSecured entry", StringComparison.Ordinal)));
    }
}
