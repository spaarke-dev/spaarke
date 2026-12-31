using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Telemetry;
using Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Sprk.Bff.Api.Tests.Services.Communication;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Signals;

/// <summary>
/// #4948 (with #1872): a Signal this writer created runs the same after-create step, which gives a Signal filed under an intermediate record its
/// first stamp. The step writes the stamp and nothing else, runs only for a created row, and never changes the write's result.
/// </summary>
public partial class SignalWriterTests
{
    private static readonly Guid AfterCreateNewMatter = Guid.Parse("49480000-0000-4000-8000-0000000000a2");

    private static (FakeOrganizationService Org, FakeSysadminClient Sysadmin, StampWorld World) CommunicationRefiledDuringTheCreate()
    {
        var world = new StampWorld().Row(
            "sprk_communication", CommunicationId, [("sprk_regardingmatter", "sprk_matter", AfterCreateNewMatter)]);
        var org = new FakeOrganizationService { OnCreated = row => world.Store(row, row.Id) };
        var sysadmin = new FakeSysadminClient().WithMatterBusinessUnit(MatterId, BusinessUnitId).Stub(
            new Entity("sprk_communication", CommunicationId) { ["sprk_regardingmatter"] = new EntityReference("sprk_matter", MatterId) });
        return (org, sysadmin, world);
    }

    [Fact]
    public async Task AfterCreate_ASignalUnderACommunication_TakesTheCommunicationsCurrentRoot_AndNothingElseIsWritten()
    {
        var (org, sysadmin, world) = CommunicationRefiledDuringTheCreate();

        var result = await Build(org, sysadmin, new FakeTimeProvider(FirstRun), restamp: world.AfterWriteRestamp)
            .WriteAsync(CommunicationSubjectRequest());

        result.Created.Should().BeTrue();
        var created = world.Created.Single();
        created.Contains("sprk_regardingmatter").Should().BeFalse("the first stamp is the step's (#1872)");
        created.Attributes.Keys.Should().Contain(["sprk_corerecordtype", "sprk_corerecordid", "sprk_matter", "ownerid", "sprk_factsnapshot"]);

        var stored = world.RowOf("sprk_signal", result.SignalId);
        stored.GetAttributeValue<EntityReference>("sprk_regardingmatter").Id.Should().Be(AfterCreateNewMatter);
        stored.GetAttributeValue<EntityReference>("sprk_matter").Id.Should().Be(MatterId, "the matter as the Signal was detected");
        AfterCreateSteps.BesidesTheStamp(stored).Should().BeEquivalentTo(AfterCreateSteps.BesidesTheStamp(created));
    }

    [Fact]
    public async Task AfterCreate_AnOwnerReadBackThatThrows_FindsTheStampAlreadyWritten()
    {
        var (org, sysadmin, world) = CommunicationRefiledDuringTheCreate();
        org.ThrowOnVerifyRetrieve = true;

        var act = () => Build(org, sysadmin, new FakeTimeProvider(FirstRun), restamp: world.AfterWriteRestamp).WriteAsync(CommunicationSubjectRequest());

        (await act.Should().ThrowAsync<SignalWriterEscalationException>()).Which.Reason.Should().Be(OntologyWriterFailureReason.OwnerReadBackFailed);
        world.Lookup("sprk_signal", org.Rows.Keys.Single(), "sprk_regardingmatter").Should().Be(AfterCreateNewMatter);
    }

    [Fact]
    public async Task AfterCreate_ASignalAboutACoreRecord_IsNotWrittenAgain()
    {
        var world = new StampWorld();
        var org = new FakeOrganizationService { OnCreated = row => world.Store(row, row.Id) };
        var sysadmin = new FakeSysadminClient().WithMatterBusinessUnit(MatterId, BusinessUnitId);

        await Build(org, sysadmin, new FakeTimeProvider(FirstRun), restamp: world.AfterWriteRestamp).WriteAsync(MatterSubjectRequest());

        world.Created.Should().ContainSingle();
        world.Patches.Should().BeEmpty();
    }

    [Fact]
    public async Task AfterCreate_ASignalThatExistsAlready_RunsNoStep()
    {
        var (org, sysadmin, world) = CommunicationRefiledDuringTheCreate();
        var request = CommunicationSubjectRequest();
        var key = SignalWriter.BuildDedupeKey(
            request.PolicyCode, "sprk_communication", CommunicationId.ToString("D").ToLowerInvariant(), 1);
        var existing = org.SeedExisting(key, new Entity("sprk_signal")
        {
            ["sprk_corerecordid"] = MatterId.ToString("D"),
            ["sprk_signalstatus"] = new OptionSetValue(100000000),
            ["ownerid"] = new EntityReference("team", DefaultTeamId),
            ["sprk_regardingcommunication"] = new EntityReference("sprk_communication", CommunicationId),
        });
        world.Store(org.Rows[existing], existing);
        org.ThrowDuplicateOnNextCreate = true;

        var result = await Build(org, sysadmin, new FakeTimeProvider(SecondRun), restamp: world.AfterWriteRestamp).WriteAsync(request);

        result.Created.Should().BeFalse();
        result.SignalId.Should().Be(existing);
        world.Patches.Should().BeEmpty("the step belongs to a create");
    }

    [Theory]
    [InlineData(AfterCreateSteps.Throws, "InvalidOperationException")]
    [InlineData(AfterCreateSteps.Fails, "failures=1")]
    [InlineData(AfterCreateSteps.DoesNotEnd, "TimeoutException")]
    public async Task AfterCreate_AStepThatDoesNotFinish_LeavesTheResultAsItIs_WithOneWarning(string state, string named)
    {
        var org = new FakeOrganizationService();
        var log = new CapturingLogger<SignalWriter>();

        var result = await Build(org, new FakeSysadminClient().WithMatterBusinessUnit(MatterId, BusinessUnitId), new FakeTimeProvider(FirstRun),
            log, restamp: AfterCreateSteps.Of(state)).WriteAsync(MatterSubjectRequest());

        result.Created.Should().BeTrue();
        org.Rows.Keys.Should().Equal(result.SignalId);
        org.CreateCallCount.Should().Be(1);
        log.Entries.Where(e => e.Message.Contains("core-ancestor stamp")).Should().ContainSingle()
            .Which.Should().Match<LogEntry>(e => e.Level == LogLevel.Warning
                && e.Message.Contains(named) && e.Message.Contains(result.SignalId.ToString()) && !e.Message.Contains(AfterCreateSteps.FaultText));
    }
}
