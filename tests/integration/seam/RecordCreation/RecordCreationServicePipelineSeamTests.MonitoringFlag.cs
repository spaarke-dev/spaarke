using FluentAssertions;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Xunit;

namespace Sprk.Bff.Api.Tests.Seam.RecordCreation;

/// <summary>
/// spaarke-data-onboarding-r1 task 041: the one server create refuses a payload naming the Don't Monitor flag (<c>sprk_dontmonitor</c>) on each
/// of its ten tables, for the system principal and for the engine's own route, and creates nothing.
/// </summary>
public sealed partial class RecordCreationServicePipelineSeamTests
{
    private const string MonitoringFlag = "sprk_dontmonitor";

    /// <summary>The ten tables, written out, each with the flag set and cleared.</summary>
    public static TheoryData<string, bool> MonitoringFlagCreates()
    {
        var data = new TheoryData<string, bool>();
        foreach (var table in new[]
                 {
                     "sprk_matter", "sprk_project", "sprk_communication", "sprk_event", "sprk_todo", "sprk_workassignment", "sprk_invoice",
                     "sprk_servicerequest", "sprk_budget", "sprk_budgetrevision",
                 })
        {
            data.Add(table, true);
            data.Add(table, false);
        }

        return data;
    }

    /// <summary>A create of <paramref name="table"/> as a system writer hands it in: an ordinary column and the flag.</summary>
    private static RecordCreationRequest FlagCreate(string table, bool value) =>
        new(table, new RecordCreationPayload.Mapped(new DataverseWriteItemMapper.MappedItem(
            $$"""{"sprk_description":"x","{{MonitoringFlag}}":{{(value ? "true" : "false")}}}""", ["sprk_description", MonitoringFlag])));

    [Theory(DisplayName = "041 must fire: the system principal's create naming the Don't Monitor flag is refused on each table, and nothing is created")]
    [MemberData(nameof(MonitoringFlagCreates))]
    public async Task SystemCreate_NamingTheMonitoringFlag_IsRefused_AndNothingIsCreated(string table, bool value)
    {
        var outcome = await Service().CreateAsync(FlagCreate(table, value), RecordCreationPrincipal.ForSystem(), CancellationToken.None);

        outcome.Succeeded.Should().BeFalse();
        outcome.Refusal.Should().NotBeNull();
        if (table != "sprk_budgetrevision") // refused whole: only its writer creates one
        {
            outcome.Refusal!.Kind.Should().Be(RecordCreationRefusalKind.BlockedColumn);
            outcome.Refusal.Detail.Should().Contain(MonitoringFlag);
        }

        _createAttempts.Should().BeEmpty();
    }

    [Theory(DisplayName = "041 must fire: the engine route lifts its own stamps only: an engine create naming the Don't Monitor flag is refused")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EngineRouteCreate_NamingTheMonitoringFlag_IsRefused_AndNothingIsCreated(bool value)
    {
        TheSourceActionUnder(OrdinaryMatter);
        var request = FlagCreate("sprk_event", value) with { EngineRoute = EngineRoute };

        var outcome = await Service().CreateAsync(request, RecordCreationPrincipal.ForSystem(), CancellationToken.None);

        outcome.Refusal!.Kind.Should().Be(RecordCreationRefusalKind.BlockedColumn);
        outcome.Refusal.Detail.Should().Contain(MonitoringFlag);
        _createAttempts.Should().BeEmpty();

        // The writer-only check alone, whatever the server-owned check before it answers: the flag stays asked beside a lifted stamp.
        foreach (var key in new[] { MonitoringFlag, " SPRK_DontMonitor " })
        {
            var asked = RecordCreationService.WriterOnlyColumnsAsked("sprk_event", request, [EngineEventColumns.RuleKey, key]).ToList();
            asked.Should().Equal(key);
            RecordTableRules.RefuseWriterOnlyColumns("sprk_event", asked)!.RefusalCode
                .Should().Be(RecordTableRules.ChangedOnlyByItsWriterColumnReasonCode);
        }
    }
}
