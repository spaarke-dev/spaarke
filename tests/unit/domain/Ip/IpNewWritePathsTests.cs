using System.Text.Json;
using FluentAssertions;
using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Ip.Registration;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Records;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Ip;

/// <summary>
/// spaarke-ip-module-r1: the IP tables on the write paths other projects add. The Copilot record tools and a bulk load take no IP table; the one
/// update service the chat tool and Copilot share (<see cref="RecordUpdateService"/>) refuses the columns of a right and of a renewal that only
/// their own routes change. Opening an IP table on one of these paths is a decision, so it fails here first.
/// </summary>
public class IpNewWritePathsTests
{
    private static readonly string[] IpTables =
    [
        .. RecordTableRules.All.Select(r => r.Table).Where(t => t.StartsWith("sprk_ip", StringComparison.OrdinalIgnoreCase)),
        .. IpInvariantRegistration.Entries.Select(e => e.TableLogicalName),
    ];

    [Fact]
    public void TheCopilotRecordTools_TakeNoIpTable_AndOfferNoIpField()
    {
        RecordFieldSets.All.Select(s => s.Table).Should().Equal("sprk_matter", "sprk_project");
        RecordFieldSets.All.SelectMany(s => s.Fields).Should().NotContain(f =>
            f.LogicalName.StartsWith("sprk_ip", StringComparison.OrdinalIgnoreCase) || f.LogicalName.StartsWith("sprk_regardingip", StringComparison.OrdinalIgnoreCase));
        foreach (var table in IpTables)
            RecordFieldSets.Get(table).Should().BeNull(table);
    }

    [Fact]
    public void ABulkLoad_TakesNoIpTable()
    {
        var registry = new RecordInvariantRegistry(RecordInvariants.Entries, []);

        IpTables.Should().Contain(["sprk_ipright", "sprk_ipfamily", "sprk_iprenewal"]);
        foreach (var table in IpTables)
        {
            // Closed by name when it is a landing table or has a rule (RecordInvariantRegistryTests pins that set). The others, the seeded
            // reference tables and the wizard's own run row, are refused as every table a load does not know.
            var expected = RecordInvariants.IpTablesClosedToLoads.Contains(table) ? RecordTableAdmission.RulesIncomplete : RecordTableAdmission.Unregistered;
            registry.GetTableAdmission(table).Should().Be(expected, table);
        }
    }

    public static TheoryData<string, string> ColumnsOfTheirOwnRoutes() => new()
    {
        { "sprk_ipright", IpIdentity.FilingTypeColumn },
        { "sprk_ipright", IpFamilyInvariant.FamilyColumn },
        { "sprk_ipright", IpClassificationRules.StageColumn },
        { "sprk_ipright", IpStatusRules.ClosedReasonColumn },
        { "sprk_ipright", IpBaseDateRule.BaseDateColumns.First() },
        { "sprk_ipright", IpFamilyValues.Column },
        { "sprk_ipright", IpKeyChangePerson.Column },
        { "sprk_ipright", "sprk_priorityclaim" },
        { "sprk_ipright", IpRenewalPeriodWriter.NextRenewalDateColumn },
        { "sprk_iprenewal", IpFamilyInvariant.StampColumn },
        { "sprk_iprenewal", IpRenewalPeriodWriter.OfficeZoneColumn },
    };

    [Theory]
    [MemberData(nameof(ColumnsOfTheirOwnRoutes))]
    public void TheSharedUpdateService_RefusesAColumnOnlyItsOwnRouteChanges(string table, string column)
    {
        RecordUpdateService.CheckColumns(table, Item(column)).Should().NotBeNull();
        RecordUpdateService.CheckColumns(table, Item($"{column}@odata.bind")).Should().NotBeNull("the bind form is the same column");
    }

    [Fact]
    public void TheSharedUpdateService_LeavesARightsOrdinaryColumnOpen() =>
        RecordUpdateService.CheckColumns("sprk_ipright", Item("sprk_title")).Should().BeNull();

    private static JsonElement Item(string column) =>
        JsonSerializer.SerializeToElement(new Dictionary<string, string> { [column] = "v" });
}
