using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Services.Intake;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Intake;

/// <summary>
/// The intake settings rules of spaarke-intake-pipeline-r1 task 021c-5: the start-time bound on <c>IntakePipeline:MaxSubjectsPerRun</c>
/// (<see cref="IntakePipelineOptionsValidator"/>) and the Front Door's off-unless-enabled default (021a review finding 3), as the
/// settings bind from configuration.
/// </summary>
/// <remarks>Maintain-class (ADR-038): a cap above what the engine can name fails a run at its fourth subject's dispatch; a Front Door
/// that is on by default starts runs in an environment nobody switched it on in.</remarks>
public sealed class IntakePipelineOptionsValidatorTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(4)]
    [InlineData(int.MaxValue)]
    public void Validate_MaxSubjectsPerRunOutsideOneToThree_Fails_NamingTheSetting(int configured)
    {
        var result = new IntakePipelineOptionsValidator().Validate(null, new IntakePipelineOptions { MaxSubjectsPerRun = configured });

        result.Failed.Should().BeTrue();
        result.FailureMessage.Should().Contain("IntakePipeline:MaxSubjectsPerRun").And.Contain(configured.ToString());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Validate_MaxSubjectsPerRunWithinOneToThree_Succeeds(int configured)
    {
        new IntakePipelineOptionsValidator().Validate(null, new IntakePipelineOptions { MaxSubjectsPerRun = configured })
            .Succeeded.Should().BeTrue();
    }

    [Fact]
    public void Validate_TheDefaultSettings_Succeed()
    {
        new IntakePipelineOptionsValidator().Validate(null, new IntakePipelineOptions()).Succeeded.Should().BeTrue();
    }

    private static IntakePipelineOptions Bound(Dictionary<string, string?> settings)
    {
        var options = new IntakePipelineOptions();
        new ConfigurationBuilder().AddInMemoryCollection(settings).Build().GetSection(IntakePipelineOptions.SectionName).Bind(options);
        return options;
    }

    [Fact]
    public void IsDoorEnabled_WithNoFrontDoorSetting_IsOffForTheFrontDoorAndOnForAnyOtherDoor()
    {
        var options = Bound(new());

        options.IsDoorEnabled(FrontDoorIntake.DoorName).Should().BeFalse("the Front Door is off unless an environment switches it on");
        options.IsDoorEnabled("Email").Should().BeFalse("the email door ships off (task 040)");
        options.IsDoorEnabled("AnotherDoor").Should().BeTrue("every other door keeps absent = on");
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("false", false)]
    public void IsDoorEnabled_WithTheFrontDoorSet_FollowsTheSetting_InAnyCase(string value, bool expected)
    {
        var options = Bound(new() { [$"{IntakePipelineOptions.SectionName}:Doors:frontdoor"] = value });

        options.IsDoorEnabled(FrontDoorIntake.DoorName).Should().Be(expected);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("false", false)]
    [InlineData("true", true)]
    public void IsDoorEnabled_ForCopilot_IsOffUntilItsOwnSwitchTurnsItOn(string? value, bool expected)
    {
        var settings = new Dictionary<string, string?> { [$"{IntakePipelineOptions.SectionName}:Doors:Console"] = "true" };
        if (value is not null)
            settings[$"{IntakePipelineOptions.SectionName}:Doors:copilot"] = value;
        var options = Bound(settings);

        options.IsDoorEnabled(IntakeDocumentSubmit.DoorName).Should().Be(expected);
    }

    [Fact]
    public void IsDoorEnabled_WithNoConsoleSetting_IsOffForTheConsole_AndTheSwitchTurnsItOn()
    {
        // Task 022 (note 022-console-door.md, decision 11): the Console door ships off, like the Front Door, until an environment says so.
        Bound(new()).IsDoorEnabled("Console").Should().BeFalse("the Console door is off unless an environment switches it on");
        Bound(new() { [$"{IntakePipelineOptions.SectionName}:Doors:Console"] = "true" }).IsDoorEnabled("console").Should().BeTrue("the switch matches in any case");
        Bound(new() { [$"{IntakePipelineOptions.SectionName}:Doors:Console"] = "false" }).IsDoorEnabled("Console").Should().BeFalse();
        Bound(new() { [$"{IntakePipelineOptions.SectionName}:Doors:FrontDoor"] = "true" }).IsDoorEnabled("Console").Should().BeFalse("another door's switch does not turn the Console on");
    }

    [Theory]
    [InlineData(null, null, false)]
    [InlineData("JobBSuggest", "true", true)]
    [InlineData("jobbsuggest", "true", true)]
    [InlineData("JobBSuggest", "false", false)]
    [InlineData("Email", "true", false)]
    public void IsDoorEnabled_ForTheSubmitAsRequestSuggestion_IsOnOnlyWhenItsOwnSettingSaysSo(string? door, string? value, bool expected)
    {
        var options = Bound(door is null ? new() : new() { [$"{IntakePipelineOptions.SectionName}:Doors:{door}"] = value });

        options.IsDoorEnabled("JobBSuggest").Should().Be(expected);
    }

    [Fact]
    public void BoundReason_ALongNote_IsCutToTheStoredBound_AndABlankNoteIsNone()
    {
        IntakeRunState.BoundReason(new string('x', IntakeRunState.MaxStoredAssertionReasonLength + 50))
            .Should().HaveLength(IntakeRunState.MaxStoredAssertionReasonLength);
        IntakeRunState.BoundReason("  short note  ").Should().Be("short note");
        IntakeRunState.BoundReason("   ").Should().BeNull();
        IntakeRunState.BoundReason(null).Should().BeNull();
    }

    [Fact]
    public void BoundReason_ANoteThatEscapesInJson_StaysWithinTheBoundAsStored()
    {
        // Quotes and control characters grow when the state is serialized: the bound is on the stored (escaped) form.
        var bounded = IntakeRunState.BoundReason(new string('"', FrontDoorIntake.MaxAssertionReasonLength))!;

        var stored = new IntakeRunState { AssertionReasons = new() { [Guid.Empty] = bounded } }.Serialize();
        var escaped = stored.Length - new IntakeRunState { AssertionReasons = new() { [Guid.Empty] = string.Empty } }.Serialize().Length;
        escaped.Should().BeLessThanOrEqualTo(IntakeRunState.MaxStoredAssertionReasonLength);
        bounded.Should().NotBeEmpty();
    }
}
