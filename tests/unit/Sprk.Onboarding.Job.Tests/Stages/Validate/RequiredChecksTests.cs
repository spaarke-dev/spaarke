using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Spaarke.Dataverse.Invariants;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Registry.QualityRules;
using Sprk.Onboarding.Job.Stages.Map;
using Sprk.Onboarding.Job.Stages.Validate;
using Xunit;

namespace Sprk.Onboarding.Job.Tests.Stages.Validate;

/// <summary>Task 034: what a report must hold, the rule that asks for a value, and the limits of the stage.</summary>
public class RequiredChecksTests
{
    private static readonly TableDescriptor Matters = new TableDescriptorRegistry(TableDescriptorFile.Embedded(), RecordInvariants.Entries).Find("sprk_matter")!;
    private static readonly RequiredRule Rule = new();

    [Fact]
    public void TheList_IsTheOneOfTheDesign()
    {
        RequiredChecks.Names.Should().Equal(
            "schema", "unmappedCodeValues", "unresolvedUsers", "volume", "triggerPolicy", "referential", "sourceKeys", "dedupe", "plausibility",
            "owners", "people", "invariants", "fieldMapping", "environment.role", "environment.automations");
        RequiredChecks.NotBlocking.Should().BeEquivalentTo(["environment.role", "environment.automations"]);
    }

    [Theory]
    [InlineData(new string[0], "it takes at least one column of the table")]
    [InlineData(new[] { "sprk_mattername", "sprk_nosuchcolumn" }, "the table has no column 'sprk_nosuchcolumn'")]
    [InlineData(new[] { "sprk_mattername", "sprk_mattertype" }, null)]
    public void Required_TakesColumnsOfTheTable(string[] arguments, string? problem) =>
        Rule.CheckArguments(Matters, arguments).Should().Equal(problem is null ? [] : [problem]);

    [Theory]
    [InlineData("a", true)]
    [InlineData(0L, true)]
    [InlineData(false, true)]
    [InlineData("", false)]
    [InlineData(" \t", false)]
    [InlineData(null, false)]
    public void Required_ABlankIsNoValue(object? value, bool passes)
    {
        var row = new Dictionary<string, object?> { ["sprk_mattername"] = value, ["sprk_matternumber"] = "M-1" };

        Rule.Judge(row, ["sprk_mattername", "sprk_matternumber"]).Should().Be(passes ? null : "There is no value for sprk_mattername.");
    }

    [Fact]
    public void Required_NamesEveryColumnWithoutAValue() =>
        Rule.Judge(new Dictionary<string, object?>(), ["sprk_mattername", "sprk_matternumber"]).Should().Be("There is no value for sprk_mattername, sprk_matternumber.");

    [Theory]
    [InlineData("DataverseChunkSize", null, 500)]
    [InlineData("DataverseChunkSize", "1", 1)]
    [InlineData("DataverseChunkSize", "2000", 2000)]
    [InlineData("DataverseChunkSize", "0", null)]
    [InlineData("DataverseChunkSize", "2001", null)]
    [InlineData("DataverseParallelism", null, 4)]
    [InlineData("DataverseParallelism", "52", 52)]
    [InlineData("DataverseParallelism", "0", null)]
    [InlineData("DataverseParallelism", "53", null)]
    [InlineData("MaxAnswerCalls", null, 200)]
    [InlineData("MaxAnswerCalls", "1", 1)]
    [InlineData("MaxAnswerCalls", "10000", 10000)]
    [InlineData("MaxAnswerCalls", "0", null)]
    [InlineData("MaxAnswerCalls", "10001", null)]
    public void WhatOneQueryAndOneRunAskOfDataverseAndTheBff_IsBounded(string option, string? configured, int? expected)
    {
        using var services = new ServiceCollection().AddOnboardingValidation(
            new ConfigurationBuilder().AddInMemoryCollection(configured is null ? [] : [new($"Validation:{option}", configured)]).Build()).BuildServiceProvider();

        var read = () => services.GetRequiredService<IOptions<ValidationOptions>>().Value;

        if (expected is null)
        {
            read.Should().Throw<OptionsValidationException>().WithMessage($"*Validation:{option} must be between*").Which.Message.Should().NotContain($" {configured}.");
        }
        else
        {
            var options = read();
            (option switch { "DataverseChunkSize" => options.DataverseChunkSize, "DataverseParallelism" => options.DataverseParallelism, _ => options.MaxAnswerCalls })
                .Should().Be(expected);
        }
    }

    [Theory]
    [InlineData("0", false)]
    [InlineData("-1", false)]
    [InlineData("1", true)]
    [InlineData(null, true)]
    public void TheMostRowsOfABatch_IsAtLeastOne(string? configured, bool isValid)
    {
        using var services = new ServiceCollection().AddOnboardingValidation(
            new ConfigurationBuilder().AddInMemoryCollection(configured is null ? [] : [new("Validation:MaxRowsPerBatch", configured)]).Build()).BuildServiceProvider();

        var read = () => services.GetRequiredService<IOptions<ValidationOptions>>().Value.MaxRowsPerBatch;

        if (isValid)
        {
            read().Should().Be(configured is null ? 10_000_000 : 1);
        }
        else
        {
            read.Should().Throw<OptionsValidationException>().WithMessage("*Validation:MaxRowsPerBatch*");
        }
    }
}
