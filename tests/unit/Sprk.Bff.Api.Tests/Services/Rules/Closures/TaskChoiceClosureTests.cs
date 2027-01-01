using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Moq;
using NodaTime;
using Spaarke.Rules.Evaluation;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Rules.Closures;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Tests.Services.Rules.Evaluation;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Tests.Services.Rules.Recalculation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Closures;

/// <summary>Task 408b-2: a group close and the Tasks a person left out when recording the Action: they were never created, so they are not reported as left open.</summary>
public sealed class TaskChoiceClosureTests
{
    private static readonly Guid Person = Guid.Parse("40800000-0000-4000-8000-0000000000e1");
    private static readonly Guid ChoiceRow = RunRecorder.RunIdFor(ClosureTestRig.SourceAction, ClosureTestRig.Right, RunRecorder.TaskChoicePassKey);

    private readonly ClosureTestRig _rig = new();
    private readonly CapturedLog _log = new();

    public TaskChoiceClosureTests()
    {
        _rig.ServiceLogger = _log.For<ClosureService>();
        _rig.Rows.Remove(ClosureTestRig.SiblingB, out _).Should().BeTrue("the plan names the member, and no Task was created for it");
    }

    private async Task LeaveOutAsync(string member) =>
        (await _rig.Runs().RecordTaskChoiceAsync(ClosureTestRig.SourceAction, ClosureTestRig.Right, EventOutcomeTestData.RenewalFiled, Person,
            [TaskChoiceRowTests.Entry(ClosureTestRig.SourceAction, ClosureTestRig.Right, member, new LocalDate(2027, 3, 1), EventOutcomeTestData.RuleKey, 3)],
            RecordOwnerResolution.Owned(Guid.Parse("40800000-0000-4000-8000-0000000000d1")), CancellationToken.None)).Should().Be(TaskChoiceWriteOutcome.Stored);

    private async Task<(int Closed, int NotClosed, string? Code)> CloseAsync()
    {
        var result = await _rig.Service().CloseAsync(ClosureTestRig.TaskA, ClosureTestRig.Request() with { RightId = ClosureTestRig.Right }, _rig.Caller(), bulk: false, "corr-408b",
            CancellationToken.None);
        result.Refusal.Should().BeNull();
        return (result.Value!.SiblingsClosed, result.Value.SiblingsNotClosed, result.Value.SiblingsNotClosedCode);
    }

    [Fact(DisplayName = "A Task the Action's own trusted choice left out is not counted as not closed, and not logged as missing")]
    public async Task Close_TaskLeftOutByTrustedChoice_IsNotReported()
    {
        await LeaveOutAsync(ClosureTestRig.MemberB);

        (await CloseAsync()).Should().Be((0, 0, null));
        _log.Text.Should().NotContain(ClosureCodes.SiblingNotFound);
    }

    [Fact(DisplayName = "Another Task that is missing is still counted: the choice is only about the Tasks it names")]
    public async Task Close_AnotherTaskMissing_IsStillReported()
    {
        await LeaveOutAsync(ClosureTestRig.MemberB);
        _rig.Rows.Remove(ClosureTestRig.ClosedSiblingC, out _).Should().BeTrue();

        (await CloseAsync()).Should().Be((0, 1, ClosureCodes.SiblingNotFound));
        _log.Text.Should().Contain("1 member(s)").And.Contain(ClosureCodes.SiblingNotFound);
    }

    [Theory(DisplayName = "No choice, one that is not trusted and one that cannot be read: reported as not closed, as before")]
    [InlineData("none")]
    [InlineData("not trusted")]
    [InlineData("unavailable")]
    public async Task Close_NoChoiceToRelyOn_ReportsTheTask(string choice)
    {
        if (choice != "none")
            await LeaveOutAsync(ClosureTestRig.MemberB);
        if (choice == "not trusted")
            _rig.ConfirmRuns[ChoiceRow]["modifiedby"] = new EntityReference("systemuser", Person);
        if (choice == "unavailable")
        {
            _rig.Dataverse.Setup(d => d.RetrieveAsync(RunRecorder.RunEntity, ChoiceRow, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new TimeoutException("the read timed out"));
        }

        (await CloseAsync()).Should().Be((0, 1, ClosureCodes.SiblingNotFound));
        _log.Text.Should().Contain(ClosureCodes.SiblingNotFound);
    }
}
