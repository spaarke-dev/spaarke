using System.Xml.Linq;
using Spaarke.Dataverse.Ip;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-ip-module-r1 task 063b (owner decision 2026-12-17, question A; uac-r2 ruling 2026-12-17 (3)): the user update of
/// <c>sprk_iprenewal</c> is a CLOSED allow-list (<see cref="IpRenewalRules.UserEditableColumns"/>), exactly the payer, money, agent
/// confirmation and basis-fact columns, and every column of the table is classified: either on that list or refused with its reason
/// (<see cref="IpRenewalRules.NotUserEditableColumns"/>, and here <see cref="ServerAndPlatformColumns"/>).
/// </summary>
/// <remarks>
/// <para><b>The table's columns</b> are read from the solution source (<c>Entities/sprk_iprenewal/Entity.xml</c>) plus the columns the deploy
/// scripts add before the task 067 source sync (<see cref="ScriptOnlyColumns"/>). A new column in either is unclassified until it is put on one
/// side, so it cannot land without a decision.</para>
/// <para>Enforced by: this guard (ArchTests in CI and the Stop hook), with must-fire controls (a column added to the allow-list; a new column
/// left unclassified) and must-not-fire controls (the real lists).</para>
/// </remarks>
public class IpRenewalUserEditableColumnsGuardTests
{
    /// <summary>THE owner's list (2026-12-17), spelled out here so a change to the code's list fails until this one changes with it.</summary>
    internal static readonly IReadOnlyDictionary<string, string[]> ExpectedGroups = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["payer"] = ["sprk_payerkind", "sprk_payerreference"],
        ["money"] = ["sprk_officialfee", "sprk_servicefee", "sprk_surcharge", "sprk_amountbasis", "transactioncurrencyid", "sprk_quoteurl", "sprk_orderurl"],
        ["agent confirmation"] = ["sprk_agentconfirmation", "sprk_agentconfirmedby", "sprk_agentconfirmedon"],
        ["basis facts"] = ["sprk_entitysizeapplied", "sprk_claimscount", "sprk_classordesigncount"],
    };

    /// <summary>
    /// The columns classified here rather than in <see cref="IpRenewalRules.NotUserEditableColumns"/>, so the BFF type names none of them (the
    /// landing and creator-person guards): the creator-person stamp, onboarding's landing columns, and the platform columns.
    /// </summary>
    internal static IReadOnlyDictionary<string, string> ServerAndPlatformColumns()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [RecordCreatorPerson.Column] = "server stamp: the creator person (RecordCreatorPerson)",
            ["sprk_officialfee_base"] = "platform: base-currency arithmetic",
            ["sprk_servicefee_base"] = "platform: base-currency arithmetic",
            ["sprk_surcharge_base"] = "platform: base-currency arithmetic",
            ["sprk_iprenewalid"] = "platform: the primary key",
        };
        foreach (var column in IpLanding.Columns)
            map[column] = "landing: onboarding's import writer only (writer-only and mapping-protected in the registry)";
        foreach (var column in new[]
                 {
                     "createdby", "createdon", "createdonbehalfby", "modifiedby", "modifiedon", "modifiedonbehalfby", "overriddencreatedon",
                     "importsequencenumber", "ownerid", "owningbusinessunit", "owningteam", "owninguser", "statecode", "statuscode",
                     "exchangerate", "timezoneruleversionnumber", "utcconversiontimezonecode",
                 })
        {
            map[column] = "platform: owner, state, audit or currency arithmetic";
        }

        return map;
    }

    /// <summary>Every refused column with its reason: the BFF's list and <see cref="ServerAndPlatformColumns"/>.</summary>
    internal static IReadOnlyDictionary<string, string> AllRefused() =>
        IpRenewalRules.NotUserEditableColumns.Concat(ServerAndPlatformColumns())
            .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);

    /// <summary>Columns a deploy script creates that the solution source does not hold yet (task 067 syncs them).</summary>
    internal static readonly string[] ScriptOnlyColumns = ["sprk_createdbyperson"];

    private static string EntityXmlPath => Path.Combine(
        SourceScan.RepoRoot, "src", "dataverse", "solutions", "SpaarkeMaster", "Entities", "sprk_iprenewal", "Entity.xml");

    /// <summary>Every column of the table: the Entity.xml attributes and the script-only columns (lower-cased).</summary>
    internal static IReadOnlyList<string> TableColumns() =>
        XDocument.Load(EntityXmlPath).Descendants("attribute")
            .Select(a => ((string?)a.Element("LogicalName") ?? (string?)a.Attribute("PhysicalName"))!.ToLowerInvariant())
            .Concat(ScriptOnlyColumns)
            .Distinct(StringComparer.Ordinal)
            .ToList();

    /// <summary>The columns neither on the allow-list nor classified as refused (pure).</summary>
    internal static IReadOnlyList<string> Unclassified(
        IEnumerable<string> columns, IReadOnlySet<string> allowed, IReadOnlyDictionary<string, string> refused) =>
        columns.Where(c => !allowed.Contains(c) && !refused.ContainsKey(c)).Order(StringComparer.Ordinal).ToList();

    /// <summary>How <paramref name="allowed"/> differs from the owner's four groups (pure): "+col" added, "-col" missing.</summary>
    internal static IReadOnlyList<string> AllowListDifference(IReadOnlySet<string> allowed)
    {
        var expected = ExpectedGroups.Values.SelectMany(c => c).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return allowed.Where(c => !expected.Contains(c)).Select(c => "+" + c)
            .Concat(expected.Where(c => !allowed.Contains(c)).Select(c => "-" + c))
            .Order(StringComparer.Ordinal).ToList();
    }

    [Fact(DisplayName = "063b: the renewal's user-editable columns are exactly the payer, money, agent confirmation and basis-fact groups")]
    public void TheAllowList_IsExactlyTheFourGroups()
    {
        var difference = AllowListDifference(IpRenewalRules.UserEditableColumns);
        Assert.True(difference.Count == 0,
            "IpRenewalRules.UserEditableColumns differs from the owner's four groups (2026-12-17): " + string.Join(", ", difference));

        Assert.Equal(ExpectedGroups["payer"], IpRenewalRules.PayerColumns);
        Assert.Equal(ExpectedGroups["money"], IpRenewalRules.MoneyColumns);
        Assert.Equal(ExpectedGroups["agent confirmation"], IpRenewalRules.AgentConfirmationColumns);
        Assert.Equal(ExpectedGroups["basis facts"], IpRenewalRules.BasisFactColumns);
    }

    [Fact(DisplayName = "063b: every column of sprk_iprenewal is on the allow-list or classified as refused, never both, and every classified column exists")]
    public void EveryColumn_IsClassified()
    {
        var columns = TableColumns();
        Assert.True(columns.Count >= 60, $"Entity.xml gave only {columns.Count} columns; the scan is stale.");

        var unclassified = Unclassified(columns, IpRenewalRules.UserEditableColumns, AllRefused());
        Assert.True(unclassified.Count == 0,
            "Columns of sprk_iprenewal that are neither user-editable nor classified (IpRenewalRules.NotUserEditableColumns or ServerAndPlatformColumns): " + string.Join(", ", unclassified));

        var both = IpRenewalRules.UserEditableColumns.Where(AllRefused().ContainsKey).ToList();
        Assert.True(both.Count == 0, "Columns on both sides: " + string.Join(", ", both));

        var stale = AllRefused().Keys.Concat(IpRenewalRules.UserEditableColumns)
            .Where(c => !columns.Contains(c, StringComparer.OrdinalIgnoreCase)).ToList();
        Assert.True(stale.Count == 0, "Classified columns the table does not have: " + string.Join(", ", stale));
    }

    [Fact(DisplayName = "063b: the refusal reads the allow-list alone, the right, decision, outcome, pipeline, paid date, invoice, stamps and landing columns are refused, and the registry declares the rest")]
    public void TheNamedColumns_AreRefused_AndTheRegistryAgrees()
    {
        foreach (var column in new[]
                 {
                     "sprk_rightid", "sprk_designitemid", "sprk_decidedbyid", "sprk_regardingipfamily", "sprk_createdbyperson", "sprk_decision",
                     "sprk_outcome", "sprk_pipeline", "sprk_paidon", "sprk_invoiceid", "sprk_periodnumber", "sprk_periodscovered", "sprk_duedate",
                     "sprk_nextrenewaldate", "ownerid", "statecode", "sprk_somefuturecolumn",
                 }.Concat(IpLanding.Columns))
        {
            Assert.Equal(IpRefusalCodes.RenewalColumnNotUserEditable, IpRenewalRules.RefuseNotUserEditable("sprk_iprenewal", [column])?.RefusalCode);
        }

        foreach (var column in IpRenewalRules.UserEditableColumns)
            Assert.Null(IpRenewalRules.RefuseNotUserEditable("sprk_iprenewal", [column]));

        var rule = RecordTableRules.Get("sprk_iprenewal");
        Assert.Contains("sprk_rightid", rule.FixedAfterCreateColumns);
        Assert.True(rule.GenericCreateRefused && rule.GenericDeleteRefused && !rule.CreatedOnlyByItsWriter,
            "the generic create and delete are refused; the update stays open for the allow-list");
    }

    [Fact(DisplayName = "063b controls: a column added to the allow-list, and a new column left unclassified, are reported (must fire); the real lists are not (must not fire)")]
    public void ControlsFireAndStaySilent()
    {
        Assert.Empty(AllowListDifference(IpRenewalRules.UserEditableColumns));
        Assert.Empty(Unclassified(TableColumns(), IpRenewalRules.UserEditableColumns, AllRefused()));

        var widened = IpRenewalRules.UserEditableColumns.Append("sprk_outcome").ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.Equal(["+sprk_outcome"], AllowListDifference(widened));
        var narrowed = IpRenewalRules.UserEditableColumns.Where(c => c != "sprk_claimscount").ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.Equal(["-sprk_claimscount"], AllowListDifference(narrowed));

        Assert.Equal(["sprk_newenginedate"],
            Unclassified(TableColumns().Append("sprk_newenginedate"), IpRenewalRules.UserEditableColumns, AllRefused()));
    }
}
