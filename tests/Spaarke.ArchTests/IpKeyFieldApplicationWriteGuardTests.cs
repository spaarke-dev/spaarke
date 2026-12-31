using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.Ip;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-ip-module-r1: a key-field change that gives an IP right another family, parent, filing type or filing date is written by the application (<c>IpKeyFieldChange.ApplyAsync</c>). The
/// columns it can write are a closed set (<see cref="IpKeyFieldChange.ApplicationColumns"/>), pinned here literally: a further one needs a decision of its own.
/// Of these only the family with its stamp, the parent, the filing type, the filing date and the column that records the person may be field-secured in the solution source; the change asks the
/// same of the environment before it writes (<c>CallerMayMakeChangeAsync</c>), with the same list (<see cref="IpKeyFieldChange.DecidedHere"/>).
/// When the right's owner can't be settled after another parent or family was written, every column the change wrote on the right is put back with it, the person's alone excepted: the
/// list is the attributes of the row the transaction sends (<see cref="IpKeyFieldChange.AttachColumnsOf"/>), never a list of its own.
/// Another parent is checked against the rights below the right (<c>ParentChainRefusalAsync</c>), and another family against the first filing right of the one the right is in
/// (<c>FirstFilingRefusalAsync</c>), after the person's rights and before the change request and the write.
/// Enforced by: this guard (ArchTests, Stop hook and CI), with controls for a column that is added, one that is missing, one that is secured, a list of its own, and
/// a check of the new parent or of the first filing right that is missing, too late, too early or without effect.
/// </summary>
/// <remarks>That the write goes through the set, and that a column outside it has no row, is the behaviour tests' (<c>IpKeyFieldChangeTests.ApplicationWrite</c>).</remarks>
public class IpKeyFieldApplicationWriteGuardTests
{
    private static readonly string[] Expected =
    [
        "sprk_applicationnumber", "sprk_applicationnumbernorm", "sprk_entitysize", "sprk_familyid", "sprk_filingdate", "sprk_filingtypeid", "sprk_identitydiscriminator",
        "sprk_identitynumbernorm", "sprk_internationalnumber", "sprk_internationalnumbernorm", "sprk_iptype", "sprk_keychangebyid", "sprk_kindofmark", "sprk_markform",
        "sprk_officeid", "sprk_parentrightid", "sprk_priorityclaim", "sprk_regardingipfamily", "sprk_register",
    ];

    /// <summary>The columns of the set that may be field-secured.</summary>
    private static readonly string[] MayBeSecured =
        ["sprk_familyid", "sprk_filingdate", "sprk_filingtypeid", "sprk_keychangebyid", "sprk_parentrightid", "sprk_regardingipfamily"];

    private static readonly string EntityXml =
        Path.Combine(SourceScan.RepoRoot, "src", "dataverse", "solutions", "SpaarkeMaster", "Entities", "sprk_ipright", "Entity.xml");

    /// <summary>What <paramref name="columns"/> has beyond the list, and what it lacks of it.</summary>
    private static List<string> Differences(IEnumerable<string> columns, string[]? expected = null)
    {
        var set = columns.ToHashSet(StringComparer.Ordinal);
        return [.. set.Except(expected ?? Expected).Select(c => $"+ {c}"), .. (expected ?? Expected).Except(set).Select(c => $"- {c}")];
    }

    private static List<string> Secured(string entityXml) =>
        IpStageChangeFieldSecurityGuardTests.SecuredColumns(entityXml, [.. Expected.Except(MayBeSecured)]);

    private static string With(string column)
    {
        var document = XDocument.Parse(File.ReadAllText(EntityXml));
        document.Descendants("attribute").Single(a => (string?)a.Element("LogicalName") == column).Element("IsSecured")!.Value = "1";
        return document.ToString();
    }

    [Fact(DisplayName = "IP key-field change: the columns the application writes are exactly the reviewed ones")]
    public void TheColumnsAreAClosedSet()
    {
        var differences = Differences(IpKeyFieldChange.ApplicationColumns);
        Assert.True(differences.Count == 0,
            "The application writes these columns of a right for a person. A further one needs a decision of its own (what the person needs for it):\n  "
            + string.Join("\n  ", differences));
    }

    [Fact(DisplayName = "IP key-field change: of the columns the application writes only the ones it decides and the person may be field-secured in the solution source")]
    public void NoOtherColumnIsSecured()
    {
        Assert.Empty(Differences(IpKeyFieldChange.DecidedHere, MayBeSecured));
        var xml = File.ReadAllText(EntityXml);
        Assert.Empty(IpStageChangeFieldSecurityGuardTests.MissingColumns(xml, Expected));
        Assert.Empty(Secured(xml));
    }

    private static readonly string ParentMove =
        Path.Combine(SourceScan.RepoRoot, "src", "server", "api", "Sprk.Bff.Api", "Services", "Ip", "IpKeyFieldChange.ParentMove.cs");

    /// <summary>What is wrong with where <paramref name="code"/> takes the put-back list from: it must be the row of the transaction it sends.</summary>
    private static List<string> ListProblems(string code)
    {
        List<string> problems = [];
        if (Regex.Matches(code, @"\bAttachColumns\s*=").Count != 1 || !Regex.IsMatch(code, @"\bAttachColumns\s*=\s*AttachColumnsOf\(right\)\s*,"))
            problems.Add("AttachColumns is not AttachColumnsOf(right), once");
        if (Regex.Matches(code, @"\bright\s*=(?!=)").Count != 1 || !code.Contains("var right = ((UpdateRequest)change.Requests[0]).Target;", StringComparison.Ordinal))
            problems.Add("right is not the row of the transaction's first request");
        if (Regex.Matches(code, @"\bExecuteTransactionAsync\(").Count != 1 || !code.Contains("ExecuteTransactionAsync(change.Requests,", StringComparison.Ordinal))
            problems.Add("what is sent is not change.Requests");
        return problems;
    }

    [Fact(DisplayName = "IP key-field change: what is put back with the parent or the family is every other column the change writes on the right but the person")]
    public void ThePutBackListIsWhatIsWritten()
    {
        static Entity Row(IEnumerable<string> columns)
        {
            var row = new Entity("sprk_ipright", Guid.NewGuid());
            foreach (var column in columns)
                row[column] = null;
            return row;
        }

        string[] left = ["sprk_familyid", "sprk_keychangebyid", "sprk_parentrightid", "sprk_regardingipfamily"];
        Assert.Empty(Differences(IpKeyFieldChange.AttachColumnsOf(Row(Expected)), [.. Expected.Except(left)]));
        Assert.Equal(["sprk_filingdate"], IpKeyFieldChange.AttachColumnsOf(Row(["sprk_filingdate", .. left])));
        Assert.Contains("sprk_later", IpKeyFieldChange.AttachColumnsOf(Row([.. Expected, "sprk_later"])));

        var code = SourceScan.CodeText(SourceScan.ReadLines(ParentMove));
        Assert.Empty(ListProblems(code));
        Assert.Single(ListProblems(code.Replace("AttachColumnsOf(right)", "[\"sprk_filingdate\"]", StringComparison.Ordinal)));
        Assert.Single(ListProblems(code.Replace("change.Requests[0]", "change.Requests[1]", StringComparison.Ordinal)));
        Assert.Single(ListProblems(code.Replace("ExecuteTransactionAsync(change.Requests,", "ExecuteTransactionAsync(others,", StringComparison.Ordinal)));
    }

    private static readonly string Change =
        Path.Combine(SourceScan.RepoRoot, "src", "server", "api", "Sprk.Bff.Api", "Services", "Ip", "IpKeyFieldChange.cs");

    /// <summary>The check of the new parent, with its condition and its return: asked of another parent only, and its refusal ends the change.</summary>
    private static readonly Regex ParentCheck = new(
        @"if \(Changed\(change, stored\.Values, IpClassificationRules\.ParentColumn\) && change\[IpClassificationRules\.ParentColumn\] is Guid newParent\s*"
        + @"&& await ParentChainRefusalAsync\(id, newParent, [^)]*\)\.ConfigureAwait\(false\) is \{ \} notPossible\)\s*\{\s*return notPossible;\s*\}",
        RegexOptions.CultureInvariant);

    /// <summary>The check of the first filing right of the family the right is in: asked of another family only, and its refusal ends the change.</summary>
    private static readonly Regex FirstFilingCheck = new(
        @"if \(moved == IpFamilyInvariant\.FamilyColumn && stored\.Values\.GetValueOrDefault\(moved\) is Guid earlierFamily\s*"
        + @"&& await FirstFilingRefusalAsync\(id, earlierFamily, [^)]*\)\.ConfigureAwait\(false\) is \{ \} firstFiling\)\s*\{\s*return firstFiling;\s*\}",
        RegexOptions.CultureInvariant);

    /// <summary>What is wrong with where <paramref name="code"/> makes <paramref name="check"/>: once, after the person's rights, before the change request and the reparent.</summary>
    private static List<string> CheckProblems(string code, Regex check)
    {
        var checks = check.Matches(code);
        if (checks.Count != 1)
            return ["it is not checked once"];

        int Only(string call) => code.IndexOf(call, StringComparison.Ordinal) is >= 0 and var at && code.IndexOf(call, at + 1, StringComparison.Ordinal) < 0 ? at : -1;
        List<string> problems = [];
        var at = checks[0].Index;
        if (Only("await CallerMayMakeChangeAsync(") is var asked && (asked < 0 || asked > at))
            problems.Add("it is not checked after the person's rights");
        foreach (var later in (string[])["await IpBaseDateChange.ChangeRowAsync(", "await MoveParentAsync("])
        {
            if (Only(later) < at)
                problems.Add($"it is not checked before {later}");
        }

        return problems;
    }

    [Fact(DisplayName = "IP key-field change: a new parent is checked against the rights below the right, after the person's rights and before the change request and the reparent")]
    public void TheNewParentIsCheckedBeforeTheReparent() => IsCheckedAtItsPlace(ParentCheck, "return notPossible;");

    [Fact(DisplayName = "IP key-field change: another family is checked against the first filing right of the one it replaces, after the person's rights and before the change request and the reparent")]
    public void TheFirstFilingRightIsCheckedBeforeTheReparent() => IsCheckedAtItsPlace(FirstFilingCheck, "return firstFiling;");

    private static void IsCheckedAtItsPlace(Regex checkedBy, string refuses)
    {
        var code = SourceScan.CodeText(SourceScan.ReadLines(Change));
        Assert.Empty(CheckProblems(code, checkedBy));

        // Must fire: the check is missing, asked twice, without effect, after the change request, after the reparent, or before the person's rights.
        var check = checkedBy.Match(code).Value;
        var without = code.Replace(check, string.Empty, StringComparison.Ordinal);
        string Before(string statement) => without.Replace(statement, check + "\n" + statement, StringComparison.Ordinal);
        const string rights = "if (await CallerMayMakeChangeAsync(", request = "var (changeRow, rowRefusal) = await IpBaseDateChange.ChangeRowAsync(",
            transaction = "asApplication = [new UpdateRequest", written = "written = DataverseUserResponse.Ok(";
        Assert.All([rights, request, transaction, written], s => Assert.Equal(2, without.Split(s).Length));
        Assert.Single(CheckProblems(without, checkedBy));
        Assert.Single(CheckProblems(code.Replace(check, check + "\n" + check, StringComparison.Ordinal), checkedBy));
        Assert.Single(CheckProblems(code.Replace(refuses, "logger.LogWarning(\"x\");", StringComparison.Ordinal), checkedBy));
        Assert.Single(CheckProblems(Before(transaction), checkedBy));
        Assert.Equal(2, CheckProblems(Before(written), checkedBy).Count);
        Assert.Single(CheckProblems(Before(rights), checkedBy));

        // Must not fire: the check at the same place after another statement, and laid out on other lines.
        Assert.Empty(CheckProblems(Before(request), checkedBy));
        Assert.Empty(CheckProblems(code.Replace(check, "_ = traceId;\n" + check, StringComparison.Ordinal), checkedBy));
        Assert.Empty(CheckProblems(code.Replace(check, Regex.Replace(check, @"\s*&& await", "\n && await"), StringComparison.Ordinal), checkedBy));
    }

    [Fact(DisplayName = "IP key-field change controls: an added, a missing and a secured column fire; a secured one it decides does not")]
    public void Controls()
    {
        Assert.Equal(["+ sprk_stageid"], Differences([.. Expected, "sprk_stageid"]));
        Assert.Equal(["- sprk_register"], Differences(Expected.Except(["sprk_register"])));
        Assert.Empty(Differences(Expected));
        Assert.Equal(["+ sprk_officeid"], Differences([.. MayBeSecured, "sprk_officeid"], MayBeSecured));
        Assert.Equal(["- sprk_parentrightid"], Differences(MayBeSecured.Except(["sprk_parentrightid"]), MayBeSecured));
        Assert.Equal(["sprk_officeid"], Secured(With("sprk_officeid")));
        Assert.Equal(["sprk_identitynumbernorm"], Secured(With("sprk_identitynumbernorm")));
        Assert.All(MayBeSecured, c => Assert.Empty(Secured(With(c))));
    }
}
