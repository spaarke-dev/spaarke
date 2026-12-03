using FluentAssertions;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Services.Intake.Engine;
using Xunit;

namespace Sprk.Bff.Api.Tests.Seam.Intake;

/// <summary>
/// The step model of an intake run that runs one engine operation in more than one step (spaarke-intake-pipeline-r1 task 015b-3a):
/// a step is named by its operation or by <c>operation.suffix</c> (<c>redline.repair</c> runs <c>redline</c>), numbers its dispatch
/// attempts across the run, and matches a completion or timeout only by operation AND attempt.
/// </summary>
public sealed class IntakeEngineStepModelTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("segment", "segment")]
    [InlineData("redline", "redline")]
    [InlineData("redline.repair", "redline")]
    [InlineData("segment.again", "segment")]
    [InlineData("redline.repair.twice", "redline")]
    [InlineData("outputs", null)]
    [InlineData("explode.repair", null)]
    [InlineData("redlines", null)]
    [InlineData(".repair", null)]
    [InlineData("redline.", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void OperationOfStep_IsTheStepNameOrThePrefixBeforeTheDot_WhenThatIsAKnownOperation(string? step, string? expected) =>
        IntakeEngineOperations.OperationOfStep(step).Should().Be(expected);

    [Fact]
    public void BeginExternalStep_ARepairStepTakesTheNextAttemptOfItsOperation_AndRunsWithoutOneAreUnchanged()
    {
        var state = new IntakeRunState();

        state.BeginExternalStep("segment", Now).Should().Be(1);
        state.BeginExternalStep("redline", Now).Should().Be(1, "different operations in one run share attempt 1");
        state.BeginExternalStep("redline.repair", Now).Should().Be(2, "a second step on the redline operation never repeats its key");
        state.DispatchAttempts.Should().Equal(new Dictionary<string, int> { ["segment"] = 1, ["redline"] = 1, ["redline.repair"] = 2 });

        // A restart of the same step keeps the earlier rule: the run's highest attempt + 1; a repeat of an unrecorded send keeps its attempt.
        state.Awaiting = null; // the wait ended (a hold) and the run was re-driven
        state.BeginExternalStep("redline.repair", Now).Should().Be(3);
        state.BeginExternalStep("redline.repair", Now).Should().Be(3, "a repeat of a start whose send was not recorded keeps its attempt");

        var plain = new IntakeRunState();
        plain.BeginExternalStep("segment", Now).Should().Be(1);
        plain.BeginExternalStep("redline", Now).Should().Be(1);
        plain.BeginExternalStep("segment", Now).Should().Be(2, "a restart takes the highest attempt + 1");
    }

    [Fact]
    public void StepRunsDispatch_NeedsTheOperation_AndForASuffixedStepItsOwnAttempt()
    {
        var run = Guid.Parse("01300000-0000-4000-8000-0000000000a9");
        var state = new IntakeRunState();
        state.BeginExternalStep("segment", Now);
        state.BeginExternalStep("redline", Now);
        state.BeginExternalStep("redline.repair", Now);

        state.StepRunsDispatch("redline.repair", new IntakeEngineDispatchId(run, "redline", 2)).Should().BeTrue();
        state.StepRunsDispatch("redline.repair", new IntakeEngineDispatchId(run, "redline", 1)).Should().BeFalse("attempt 1 is the redline step's");
        state.StepRunsDispatch("redline.repair", new IntakeEngineDispatchId(run, "segment", 2)).Should().BeFalse("another operation");
        state.StepRunsDispatch("redline", new IntakeEngineDispatchId(run, "redline", 1)).Should().BeTrue();
        state.StepRunsDispatch("redline", new IntakeEngineDispatchId(run, "segment", 1)).Should().BeFalse();
        state.StepRunsDispatch("outputs", new IntakeEngineDispatchId(run, "redline", 1)).Should().BeFalse("a step that is no operation runs no dispatch");
        state.StepRunsDispatch(null, new IntakeEngineDispatchId(run, "redline", 1)).Should().BeFalse();
    }
}
