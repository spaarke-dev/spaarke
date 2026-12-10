// spaarke-intake-pipeline-r1 task 016: the LIST path of the reader gating for the intake triage Work Item (the same shape as the
// approval item of task 017: Decide lane, the service request is its own core record). The single-item read, the plan, the commit and
// the Decision Record are read through SignalCoreRecordAccess, which is policy-agnostic and pinned for sprk_servicerequest in
// tests/integration/auth/Intake/IntakeApprovalReaderGatingTests.cs; the worklist reads the core record itself, so it gets its rows here.
using FluentAssertions;
using Sprk.Bff.Api.Services.Signals;
using Xunit;

namespace Sprk.Bff.Api.IntegrationTests.Signals;

public sealed partial class SignalReadRouteTests
{
    /// <summary>An intake triage Work Item as the evaluation writes it. Alice reads the request; Bob, in the same business unit, reads the
    /// Signal but has no Read on the request.</summary>
    private static (World World, Guid Signal, Guid Request) IntakeTriageWorld()
    {
        var world = new World();
        var request = world.Record("sprk_servicerequest", readers: [Alice]);
        var signal = world.Signal(Decide, core: (ServiceRequestType, request), shortName: "Intake request needs triage");
        return (world, signal, request);
    }

    [Fact]
    public async Task IntakeTriage_ACallerWithoutReadOnTheRequest_GetsTheItem_NeitherInTheWorklist_NorFromTheSingleRowRead()
    {
        var (world, signal, request) = IntakeTriageWorld();

        var list = await ReadAsync(world, Bob, WorklistSet.Lanes);
        var one = await ReadOneAsync(world, Bob, signal);

        list.Outcome.Should().Be(SignalReadOutcome.Ok, list.Reason);
        RowsOf(list).Should().BeEmpty("a caller who cannot read the service request is not shown its triage item");
        Json(list.Response).Should().NotContain(signal.ToString("D")).And.NotContain(request.ToString("D"));
        one.Outcome.Should().Be(SignalReadOutcome.Ok, one.Reason);
        RowsOf(one).Should().BeEmpty();
    }

    [Fact]
    public async Task IntakeTriage_ACallerWithReadOnTheRequest_GetsTheItem_WithTheRequestAsItsCore()
    {
        var (world, signal, request) = IntakeTriageWorld();

        var result = await ReadAsync(world, Alice, WorklistSet.Lanes);

        result.Outcome.Should().Be(SignalReadOutcome.Ok, result.Reason);
        RowsOf(result).Should().ContainSingle().Which.SignalId.Should().Be(signal);
        var group = result.Response!.Lanes.Single(l => l.Lane == "Decide").Groups.Should().ContainSingle().Subject;
        group.Core!.RecordId.Should().Be(request);
        group.Core.RecordType.Should().Be("sprk_servicerequest");
    }
}
