using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.FieldMappings;
using Sprk.Bff.Api.Api.FieldMappings.Dtos;
using Sprk.Bff.Api.Models.FieldMapping;
using Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping;
using Xunit;

namespace Sprk.Bff.Api.Tests.Api.FieldMappings;

/// <summary>
/// DI-045 (#2098) — the child loop's time budget (<see cref="FieldMappingEndpoints.ApplyMappingsToChildRecordsAsync"/>) and the
/// budget setting (<see cref="FieldMappingEndpoints.ResolveChildWriteBudget"/>), driven directly.
/// </summary>
public class FieldMappingPushTimeBudgetTests
{
    private static readonly Guid[] Children =
    [
        Guid.Parse("04500000-aaaa-4000-8000-000000000001"),
        Guid.Parse("04500000-bbbb-4000-8000-000000000002"),
        Guid.Parse("04500000-cccc-4000-8000-000000000003"),
    ];

    private static readonly Guid CallerId = Guid.Parse("04500000-0000-4000-8000-0000000000ca");

    private static Task<(int Updated, int Failed, int Skipped, PushFieldMappingsError[] Errors, FieldMappingResultDto[] FieldResults)> Apply(
        List<Guid> written, Func<bool>? budgetSpent, ICollection<Guid>? notAttempted)
    {
        var writer = new Mock<IFieldMappingDataverseService>();
        writer.Setup(w => w.UpdateExistingRecordFieldsAsync(
                It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object?>>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .Callback((string _, Guid id, Dictionary<string, object?> _, Guid? _, CancellationToken _) => written.Add(id))
            .Returns(Task.CompletedTask);
        var rule = new FieldMappingRuleDto
        {
            Id = Guid.NewGuid(),
            SourceField = "sprk_source",
            SourceFieldType = "Text",
            TargetField = "sprk_target",
            TargetFieldType = "Text",
            Priority = 1,
            MappingType = "Copy",
        };

        return FieldMappingEndpoints.ApplyMappingsToChildRecordsAsync(
            Sprk.Bff.Api.Tests.Domain.Dataverse.FieldMapping.PermissivePushSourceGate.AllowingEveryChild(),
            writer.Object,
            new StampWorld().Restamper,
            [rule],
            new Dictionary<string, object?> { ["sprk_source"] = "value" },
            "sprk_event",
            Children,
            CallerId,
            NullLogger.Instance,
            CancellationToken.None,
            budgetSpent: budgetSpent,
            notAttemptedChildIds: notAttempted);
    }

    [Fact]
    public async Task WhenTheBudgetIsSpentAfterTheFirstChild_TheRestAreNotStartedAndAreReturned()
    {
        var written = new List<Guid>();
        var notAttempted = new List<Guid>();
        var asked = 0;

        var (updated, failed, skipped, errors, _) = await Apply(written, () => ++asked >= 1, notAttempted);

        (updated, failed, skipped).Should().Be((1, 0, 0));
        errors.Should().BeEmpty();
        written.Should().Equal([Children[0]]);
        notAttempted.Should().Equal([Children[1], Children[2]]);
        asked.Should().Be(1, "the budget is asked between children, and stops the loop the first time it is spent");
    }

    [Fact]
    public async Task WhenTheBudgetRunsOutPartWay_OnlyTheChildrenNotYetStartedAreReturned()
    {
        var written = new List<Guid>();
        var notAttempted = new List<Guid>();
        var asked = 0;

        var (updated, _, _, _, _) = await Apply(written, () => ++asked >= 2, notAttempted);

        updated.Should().Be(2);
        written.Should().Equal([Children[0], Children[1]]);
        notAttempted.Should().Equal([Children[2]]);
    }

    [Fact]
    public async Task WhenTheBudgetIsSpentFromTheStart_TheFirstChildIsStillAttemptedAndTheBudgetIsNotAskedBeforeIt()
    {
        var written = new List<Guid>();
        var notAttempted = new List<Guid>();

        var (updated, _, _, _, _) = await Apply(written, () => true, notAttempted);

        updated.Should().Be(1);
        written.Should().Equal([Children[0]]);
        notAttempted.Should().Equal([Children[1], Children[2]]);
    }

    [Fact]
    public async Task WithNoBudget_EveryChildIsAttempted_AsBefore()
    {
        var written = new List<Guid>();
        var notAttempted = new List<Guid>();

        var (updated, _, _, _, _) = await Apply(written, budgetSpent: null, notAttempted);

        updated.Should().Be(3);
        written.Should().Equal(Children);
        notAttempted.Should().BeEmpty();
    }

    [Fact]
    public async Task ASpentBudgetWithNowhereToReport_StillStopsTheLoop()
    {
        var written = new List<Guid>();

        var (updated, _, _, _, _) = await Apply(written, () => true, notAttempted: null);

        updated.Should().Be(1, "the stop does not depend on the caller collecting the ids");
    }

    // ───────────────────────── the setting ─────────────────────────

    private static IConfiguration Settings(string? value) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(value is null
                ? new Dictionary<string, string?>()
                : new Dictionary<string, string?> { [FieldMappingEndpoints.ChildWriteBudgetConfigKey] = value })
            .Build();

    [Fact]
    public void TheBudgetSettingIsNamedAndDefaultsTo150Seconds()
    {
        FieldMappingEndpoints.ChildWriteBudgetConfigKey.Should().Be("FieldMappingPush:ChildWriteBudgetSeconds");
        FieldMappingEndpoints.ResolveChildWriteBudget(Settings(null)).Should().Be(TimeSpan.FromSeconds(150));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-30")]
    [InlineData("")]
    [InlineData("soon")]
    [InlineData("1.5")]
    public void AnInvalidBudgetSetting_FallsBackToTheDefault(string value) =>
        FieldMappingEndpoints.ResolveChildWriteBudget(Settings(value)).Should().Be(TimeSpan.FromSeconds(150));

    [Theory]
    [InlineData("1", 1)]
    [InlineData("60", 60)]
    [InlineData("200", 200)]
    public void AValidBudgetSetting_IsUsed(string value, int seconds) =>
        FieldMappingEndpoints.ResolveChildWriteBudget(Settings(value)).Should().Be(TimeSpan.FromSeconds(seconds));
}
