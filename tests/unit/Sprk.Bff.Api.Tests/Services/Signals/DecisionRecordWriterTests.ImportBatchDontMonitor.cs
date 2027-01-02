using System.Text.Json;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Services.Signals.Actions;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Signals;

/// <summary>
/// spaarke-data-onboarding-r1 task 044: the one Decision Record that states how many records an import batch created with Don't Monitor
/// (<see cref="DecisionRecordWriter.WriteImportBatchDontMonitorDecisionAsync"/>).
/// </summary>
public sealed partial class DecisionRecordWriterTests
{
    private static readonly string DmPolicy = new('c', 64);

    private static ImportBatchDontMonitorRecordRequest Flagged(int matters = 3, int events = 4, string? policy = null, Guid? person = null) =>
        new(IbBatch, person ?? IbApprover, policy ?? DmPolicy, new Dictionary<string, int> { ["sprk_matter"] = matters, ["sprk_event"] = events });

    [Fact]
    public async Task TheDontMonitorCount_IsOneRecordUnderTheBatch_OwnedAsItsApproval()
    {
        var h = ImportBatchHarness();

        var written = await h.Writer.WriteImportBatchDontMonitorDecisionAsync(Flagged());

        written.AlreadyRecorded.Should().BeFalse();
        written.ConfirmedByUserId.Should().Be(IbApprover);
        var row = h.Row;
        row.Id.Should().Be(written.RecordId).And.NotBe(Guid.Empty);
        row.GetAttributeValue<string>("sprk_actioncode").Should().Be("onboarding.batch.dontmonitor");
        row.GetAttributeValue<EntityReference>("sprk_regardingimportbatch").Id.Should().Be(IbBatch);
        row.GetAttributeValue<EntityReference>("sprk_confirmedby").Id.Should().Be(IbApprover);

        await h.Writer.WriteImportBatchDecisionAsync(Approval());
        h.Created.Should().HaveCount(2);
        h.Created.Select(r => r.GetAttributeValue<EntityReference>("ownerid").Id).Distinct().Should().ContainSingle();
    }

    [Fact]
    public async Task TheDontMonitorCount_StatesTheBatchThePolicyAndCounts_AndNothingElse()
    {
        var h = ImportBatchHarness();

        await h.Writer.WriteImportBatchDontMonitorDecisionAsync(Flagged(events: 0, policy: DmPolicy.ToUpperInvariant()));

        using var snapshot = JsonDocument.Parse(h.Row.GetAttributeValue<string>("sprk_factsnapshot"));
        var facts = snapshot.RootElement.GetProperty("facts");
        facts.EnumerateObject().Select(fact => fact.Name).Should().BeEquivalentTo("batchId", "triggerPolicyHash", "flaggedByTable", "flaggedTotal");
        facts.GetProperty("triggerPolicyHash").GetString().Should().Be(DmPolicy);
        facts.GetProperty("flaggedByTable").GetRawText().Should().Be("""{"sprk_matter":3}""");
        facts.GetProperty("flaggedTotal").GetInt64().Should().Be(3);
    }

    [Fact]
    public async Task ARepeatOfTheDontMonitorCount_ByWhomever_WritesNoSecondRecord_AndAnotherPolicyIsAnotherRecord()
    {
        var h = ImportBatchHarness();
        var first = await h.Writer.WriteImportBatchDontMonitorDecisionAsync(Flagged());

        foreach (var repeat in new[] { Flagged(), Flagged(person: IbOtherApprover), Flagged(policy: DmPolicy.ToUpperInvariant()) })
        {
            var again = await h.Writer.WriteImportBatchDontMonitorDecisionAsync(repeat);

            again.AlreadyRecorded.Should().BeTrue();
            again.RecordId.Should().Be(first.RecordId);
            again.ConfirmedByUserId.Should().Be(IbApprover);
        }

        h.Created.Should().ContainSingle();
        await h.Writer.WriteImportBatchDontMonitorDecisionAsync(Flagged(policy: new string('d', 64)));
        h.Created.Select(row => row.Id).Should().HaveCount(2).And.OnlyHaveUniqueItems();
    }

    [Fact]
    public async Task OtherDontMonitorCounts_UnderTheSamePolicy_AreRefused()
    {
        var h = ImportBatchHarness();
        await h.Writer.WriteImportBatchDontMonitorDecisionAsync(Flagged());

        var other = await h.Writer.Invoking(w => w.WriteImportBatchDontMonitorDecisionAsync(Flagged(matters: 5)))
            .Should().ThrowAsync<DecisionRecordRefusedException>();

        other.Which.Reason.Should().Be(DecisionRecordRefusalReason.ReviewInvalid);
        h.Created.Should().ContainSingle();
    }

    [Theory]
    [InlineData("nothing flagged")]
    [InlineData("no table")]
    [InlineData("no counts")]
    [InlineData("negative")]
    [InlineData("another table")]
    [InlineData("a table twice")]
    [InlineData("a table twice, once without a row")]
    [InlineData("no batch")]
    [InlineData("no person")]
    [InlineData("no policy")]
    public async Task ADontMonitorCountThatIsNotWhole_IsRefused(string wrong)
    {
        var h = ImportBatchHarness();
        var request = wrong switch
        {
            "nothing flagged" => Flagged(0, 0),
            "no table" => Flagged() with { FlaggedByTable = new Dictionary<string, int>() },
            "no counts" => Flagged() with { FlaggedByTable = null! },
            "negative" => Flagged(-1, 4),
            "another table" => Flagged() with { FlaggedByTable = new Dictionary<string, int> { ["sprk_matter"] = 1, ["sprk_memo"] = 1 } },
            "a table twice" => Flagged() with { FlaggedByTable = new Dictionary<string, int> { ["sprk_matter"] = 1, ["SPRK_Matter"] = 1 } },
            "a table twice, once without a row" => Flagged() with { FlaggedByTable = new Dictionary<string, int> { ["sprk_matter"] = 1, ["SPRK_Matter"] = 0 } },
            "no batch" => Flagged() with { BatchId = Guid.Empty },
            "no person" => Flagged() with { ConfirmedByUserId = Guid.Empty },
            _ => Flagged() with { TriggerPolicyHash = " " },
        };

        var refused = await h.Writer.Invoking(w => w.WriteImportBatchDontMonitorDecisionAsync(request)).Should().ThrowAsync<DecisionRecordRefusedException>();

        refused.Which.Reason.Should().Be(DecisionRecordRefusalReason.ReviewInvalid);
        h.Created.Should().BeEmpty();
    }

    [Fact]
    public async Task WhenTheDontMonitorLookupFails_NothingIsWritten()
    {
        var h = ImportBatchHarness();
        h.LookupFault = new TimeoutException("throttled");

        var refused = await h.Writer.Invoking(w => w.WriteImportBatchDontMonitorDecisionAsync(Flagged())).Should().ThrowAsync<DecisionRecordRefusedException>();

        refused.Which.Reason.Should().Be(DecisionRecordRefusalReason.ImportBatchLookupFailed);
        h.Created.Should().BeEmpty();
    }

    [Fact]
    public void TheDontMonitorCountsCode_IsAnOnboardingCodeOnly()
    {
        const string code = DecisionActionCatalog.ImportBatchDontMonitorCode;

        DecisionActionCatalog.TryGetOnboarding(code, out var definition).Should().BeTrue();
        definition.Gate.Should().NotBeNull();
        DecisionActionCatalog.TryGet(code, out _).Should().BeFalse();
        DecisionActionCatalog.TryGetBilling(code, out _).Should().BeFalse();
        DecisionActionCatalog.TryGetRecordProcedure(code, out _).Should().BeFalse();
        DecisionActionCatalog.TryGetMonitoring(code, out _).Should().BeFalse();
    }
}
