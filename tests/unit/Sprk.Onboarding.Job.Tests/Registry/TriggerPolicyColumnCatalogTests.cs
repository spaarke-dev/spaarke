using FluentAssertions;
using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Onboarding;
using Sprk.Onboarding.Job.Registry;
using Xunit;

namespace Sprk.Onboarding.Job.Tests.Registry;

/// <summary>Task 030 (owner D-ON-23): the trigger-policy catalog states what the descriptors state, and task 040's presets build from it.</summary>
public class TriggerPolicyColumnCatalogTests
{
    private static readonly TableDescriptorRegistry Descriptors = new(TableDescriptorFile.Embedded(), RecordInvariants.Entries);
    private static readonly TriggerPolicyColumnCatalog Catalog = new(Descriptors);

    [Fact]
    public void ColumnsOf_ATable_GivesEachPolicyColumnItsKind() =>
        Catalog.ColumnsOf("sprk_communication").Should().BeEquivalentTo(new Dictionary<string, TriggerPolicyColumnKind>
        {
            ["statuscode"] = TriggerPolicyColumnKind.Status,
            ["sprk_communicationtype"] = TriggerPolicyColumnKind.Code,
            ["sprk_direction"] = TriggerPolicyColumnKind.Code,
            ["sprk_privilegeclassification"] = TriggerPolicyColumnKind.Code,
            ["sprk_sentat"] = TriggerPolicyColumnKind.Date,
            ["sprk_receiveddate"] = TriggerPolicyColumnKind.Date,
        });

    [Theory]
    [InlineData("sprk_nosuchtable")]
    [InlineData("SPRK_MATTER")]
    public void ColumnsOf_ANameNoDescriptorHas_IsNull(string table)
    {
        Catalog.ColumnsOf(table).Should().BeNull();
        Catalog.PresetDefaults(table).Should().BeNull();
    }

    [Fact]
    public void ColumnsOf_ATableWithoutAPolicyBlock_IsKnownAndHasNoColumns()
    {
        var catalog = new TriggerPolicyColumnCatalog(new TableDescriptorRegistry(
            [new TableDescriptorFile("plain.json", """
                { "table": "sprk_plain", "entitySet": "sprk_plains", "primaryKey": "sprk_plainid", "alternateKeyName": "sprk_plain_sourcekey", "columns": ["sprk_name"] }
                """)],
            []));

        catalog.Tables.Should().Equal("sprk_plain");
        catalog.ColumnsOf("sprk_plain").Should().BeEmpty();
        catalog.PresetDefaults("sprk_plain").Should().BeNull();
        TriggerPolicyPresets.Delta(catalog).Tables["sprk_plain"].LiveWhen.Should().ContainSingle();
    }

    [Fact]
    public void PresetDefaults_AMatter_LeavesAClosedMatterInNeitherList()
    {
        var defaults = Catalog.PresetDefaults("sprk_matter")!;

        defaults.RecordDateColumn.Should().Be("sprk_openeddate");
        defaults.ActiveStatusCodes.Should().BeEquivalentTo("1", "659490001", "659490002", "659490006", "659490007");
        defaults.InactiveStatusCodes.Should().BeEquivalentTo("2", "659490003", "659490004");
    }

    [Fact]
    public void InitialImport_BuiltFromTheCatalog_IsLiveOnlyWhereATableHasAStatusAndADate()
    {
        var policy = TriggerPolicyPresets.InitialImport(new DateOnly(2026, 1, 1), Catalog); // throws when it does not validate

        policy.Tables.Keys.Should().BeEquivalentTo(Descriptors.Tables);
        policy.Tables.Where(t => t.Value.LiveWhen.Count > 0).Select(t => t.Key).Should().BeEquivalentTo(
            "sprk_matter", "sprk_project", "sprk_event", "sprk_communication", "sprk_document");
        TriggerPolicyValidator.Validate(policy.ToCanonicalJson(), Catalog).Errors.Should().BeEmpty();
    }

    [Fact]
    public void InitialImport_StampsDontMonitor_OnlyOnTheLoadedTablesThatHoldTheColumn()
    {
        // Written out on purpose: task 012's list for sprk_dontmonitor, less the tables no descriptor loads. The shared column policies
        // state it too, and the two are equal.
        string[] holdTheColumn = ["sprk_matter", "sprk_project", "sprk_communication", "sprk_event"];

        RecordColumnSets.R1TableColumnPolicies
            .Where(p => p.Value.WriterOnlyColumns.Contains(RecordColumnSets.MonitoringFlagColumn)).Select(p => p.Key)
            .Should().BeEquivalentTo(holdTheColumn);
        RecordColumnSets.R1TableColumnPolicies
            .Where(p => p.Value.TableOwnedColumns.Contains(RecordColumnSets.MonitoringFlagColumn)).Select(p => p.Key)
            .Should().BeEquivalentTo(holdTheColumn);

        var policy = TriggerPolicyPresets.InitialImport(new DateOnly(2026, 1, 1), Catalog);

        policy.Tables.Where(t => t.Value.DontMonitorWhen.Count > 0).Select(t => t.Key).Should().BeEquivalentTo(holdTheColumn);
        Descriptors.All.Where(d => d.TriggerPolicy?.InactiveStatusCodes.Count > 0).Select(d => d.Table).Should().BeEquivalentTo(holdTheColumn);
    }

    [Fact]
    public void Delta_BuiltFromTheCatalog_MakesEveryTableLive()
    {
        var policy = TriggerPolicyPresets.Delta(Catalog);

        policy.Tables.Keys.Should().BeEquivalentTo(Descriptors.Tables);
        policy.Tables.Values.Should().OnlyContain(t => t.LiveWhen.Count == 1);
        TriggerPolicyValidator.Validate(policy.ToCanonicalJson(), Catalog).Errors.Should().BeEmpty();
    }
}
