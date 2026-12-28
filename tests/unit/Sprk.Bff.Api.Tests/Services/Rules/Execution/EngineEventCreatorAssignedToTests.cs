using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Tests.Services.Communication;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution;

/// <summary>
/// spaarke-rules-engine-r1 task 404 (owner decision 2026-12-10: "Tasks should follow the 'Assigned To' that we use for other Event tasks";
/// uac-r2 conditions in <c>notes/task-404-field-writes.md</c>, "Engine Task assignee"): the engine creator decides <c>sprk_assignedto</c> once,
/// by <see cref="AssignedToDefaults.ApplyAsync"/>, from the source Action the row is filed under, with no triggering person (a rules run
/// carries none). The full create through the one server create is <c>RecordCreationServicePipelineSeamTests.EngineCreate</c>.
/// </summary>
public sealed class EngineEventCreatorAssignedToTests
{
    private static readonly Guid Action = Guid.Parse("40400000-0000-4000-8000-0000000a5501");
    private static readonly Guid Internal = Guid.Parse("40400000-0000-4000-8000-0000000c0001");
    private static readonly Guid Attorney = Guid.Parse("40400000-0000-4000-8000-0000000c0002");
    private static readonly Guid MatterContact = Guid.Parse("40400000-0000-4000-8000-0000000c0003");
    private static readonly Guid Matter = Guid.Parse("40400000-0000-4000-8000-0000000a7701");
    private static readonly EngineRunRoute Route = new(EngineRunKind.Evaluation, Guid.Parse("40400000-0000-4000-8000-0000000e0e7a"));
    private static readonly EngineEventStamp Stamp = new("US-PAT-OA-NONFINAL", "7", "docketing/us/2027.Q1.1", "sha256:" + new string('a', 64));

    private readonly Mock<IGenericEntityService> _dataverse = new(MockBehavior.Strict);
    private readonly CapturingLogger<EngineEventCreator> _logger = new();

    private void TheSourceAction(Guid? assignedToInternal, Guid? attorney1, Guid? coreMatter = null)
    {
        var row = new Entity(EngineEventColumns.Table, Action);
        if (assignedToInternal is { } a)
            row["sprk_assignedtointernal"] = new EntityReference("contact", a);
        if (attorney1 is { } b)
            row["sprk_assignedattorney1"] = new EntityReference("contact", b);
        if (coreMatter is { } m)
            row["sprk_regardingmatter"] = new EntityReference("sprk_matter", m);
        _dataverse.Setup(d => d.RetrieveAsync(EngineEventColumns.Table, Action, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(row);
    }

    private Task<Guid?> Decide() => EngineEventCreator.DecideAssigneeAsync(_dataverse.Object, Action, _logger, CancellationToken.None);

    [Fact]
    public async Task AssignedTo_IsTheSourceActionsInternalContact_WhenItNamesOne()
    {
        TheSourceAction(Internal, Attorney);

        (await Decide()).Should().Be(Internal, "sprk_assignedtointernal comes first (AssignedToDefaults precedence)");
        _dataverse.Verify(d => d.RetrieveAsync(EngineEventColumns.Table, Action,
            It.Is<string[]>(c => c.SequenceEqual(AssignedToDefaults.ResponsibleContactColumns)), It.IsAny<CancellationToken>()), Times.Once());
        _dataverse.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task AssignedTo_IsTheSourceActionsAttorney1_WhenItHasNoInternalContact()
    {
        TheSourceAction(null, Attorney);

        (await Decide()).Should().Be(Attorney);
    }

    [Fact]
    public async Task AssignedTo_IsBlank_WhenTheSourceActionNamesNoOne_AndTheCoreMatterIsNotRead_AsAssignedToDefaultsDefines()
    {
        // AssignedToDefaults: a direct parent that carries the two columns (sprk_event does) is the only candidate; the core record is
        // consulted only for a parent without them. The source Action is always an sprk_event, so the matter is never read here.
        TheSourceAction(null, null, coreMatter: Matter);
        _dataverse.Setup(d => d.RetrieveAsync("sprk_matter", Matter, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Entity("sprk_matter", Matter) { ["sprk_assignedtointernal"] = new EntityReference("contact", MatterContact) });

        (await Decide()).Should().BeNull();
        _dataverse.Verify(d => d.RetrieveAsync("sprk_matter", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()), Times.Never());
    }

    [Fact]
    public async Task AssignedTo_IsBlank_WithTheTodoUnassignedWarning_WhenNoOneCanBeNamed()
    {
        TheSourceAction(null, null);

        (await Decide()).Should().BeNull("blank is valid: a warning, never a retry or a failure (uac-r2 condition 5)");
        _logger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning && e.Message.Contains("todo_unassigned"));
    }

    [Fact]
    public async Task AssignedTo_IsBlank_WhenTheSourceActionReadFails_AndNothingIsThrown()
    {
        _dataverse.Setup(d => d.RetrieveAsync(EngineEventColumns.Table, Action, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("dataverse down"));

        (await Decide()).Should().BeNull();
        _logger.Entries.Should().Contain(e => e.Level == LogLevel.Warning && e.Message.Contains("parent_read_failed"));
    }

    [Fact]
    public async Task AssignedTo_IsNeverDecided_ForARowWithNoSourceAction_AndNothingIsRead()
    {
        // uac-r2 condition 1: an engine row is always filed; a row that could not be filed gets no assignee (and BodyOf refuses it).
        var act = () => EngineEventCreator.DecideAssigneeAsync(_dataverse.Object, Guid.Empty, _logger, CancellationToken.None);

        await act.Should().ThrowAsync<ArgumentException>();
        var body = () => EngineEventCreator.BodyOf(Route, new EngineEventCreate(Guid.Empty, Guid.NewGuid(), "intent-1", Stamp, EngineConfirmationState.Pending, EngineConfidenceBand.Yellow));
        body.Should().Throw<ArgumentException>();
        _dataverse.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("sprk_assignedto")]
    [InlineData("SPRK_AssignedTo")]
    [InlineData("sprk_AssignedTo@odata.bind")]
    [InlineData("_sprk_assignedto_value")]
    public void AnOutcomeNamingTheAssignee_IsRefused_AsTheCreatorsToDecide(string key)
    {
        // uac-r2 condition 4 (F4, must fire): OutcomeColumns stays lookup-free; the assignee is the creator's, from the source Action.
        var act = () => EngineEventCreator.BodyOf(Route, new EngineEventCreate(Action, Guid.NewGuid(), "intent-1", Stamp, EngineConfirmationState.Pending, EngineConfidenceBand.Yellow)
        {
            Columns = new Dictionary<string, object?> { ["sprk_eventname"] = "Respond", [key] = $"/contacts({Internal:D})" },
        });

        act.Should().Throw<ArgumentException>().WithMessage("*the assignee*");
        EngineEventCreator.OutcomeColumns.Should().NotContain(c => c.StartsWith("sprk_assigned", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void TheCreator_TakesNoNotifier()
    {
        // uac-r2 condition 3: no email, no bell from this path. The creator's only dependencies are the one server create, the app-only reader
        // and its logger.
        var parameters = typeof(EngineEventCreator).GetConstructors().Should().ContainSingle().Subject.GetParameters().Select(p => p.ParameterType);

        parameters.Should().BeEquivalentTo(
            [typeof(Sprk.Bff.Api.Services.RecordCreation.RecordCreationService), typeof(IGenericEntityService), typeof(ILogger<EngineEventCreator>)]);
    }
}
