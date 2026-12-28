using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Tests.Services.Rules.Closures;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution;

/// <summary>
/// spaarke-rules-engine-r1 task 409b (design D2): the engine writer's confirmation. One conditional write of the Task's columns, its provenance and
/// Confirmed; and the refusals that keep a confirmation off the field-update and close routes, and a malformed or stale one off the write.
/// </summary>
public sealed class EngineEventWriterConfirmTests
{
    private static readonly Guid Run = Guid.Parse("40900000-0000-4000-8000-00000000c0de");
    private static readonly EngineRunRoute Route = new(EngineRunKind.Confirmation, Run);

    private readonly ClosureTestRig _rig = new();

    private static EngineEventStamp Stamp => new(EventOutcomeTestData.RuleKey, "3", "2027.Q1-full-draft", EventOutcomeTestData.ContentHash);

    private static TaskEffect TaskOf(DateOnly? due = null, DateOnly? bar = null) =>
        new(EventOutcomeTestData.RenewalTaskType, EventOutcomeTestData.RenewalTaskType, IsTask: true, BaseDate: null, DueDate: due ?? new DateOnly(2027, 3, 1), FinalDueDate: bar);

    private static EngineEventConfirm Confirm(TaskEffect? effect = null, Guid? person = null) =>
        new(ClosureTestRig.HeldItem, Stamp, ClosureTestRig.SourceAction, effect ?? TaskOf(bar: new DateOnly(2027, 5, 1)), person ?? ClosureTestRig.Person) { ExpectedRightId = ClosureTestRig.Right };

    [Fact(DisplayName = "409b D2: one conditional write carries the Task's columns, the first due date without a reschedule stamp, the assignee, Confirmed, and the confirmer in the provenance; no stamp or run id is rewritten")]
    public async Task Confirm_WritesTheTask_InOneWrite()
    {
        var result = await _rig.Writer().ConfirmAsync(Route, Confirm(), CancellationToken.None);

        result.Outcome.Should().Be(EngineEventWriteOutcome.Written);
        var fields = _rig.Writes.Should().ContainSingle().Subject.Should().ContainSingle().Subject.Fields;
        fields.Keys.Should().BeEquivalentTo(
            [CreateTaskHandler.NameColumn, CreateTaskHandler.TypeCodeColumn, EventStateColumns.DueDate, EngineEventColumns.FinalDueDate,
             "sprk_assignedto", EngineEventColumns.ConfirmationState, EngineEventColumns.FieldProvenance, EngineEventColumns.EngineSeal],
            "the identity stamps, the run id and the status are not rewritten by a confirmation; the seal is (task 405h: the type is sealed)");
        fields[EventStateColumns.DueDate].Should().Be(new DateTime(2027, 3, 1, 0, 0, 0, DateTimeKind.Unspecified));
        fields[EngineEventColumns.ConfirmationState].Should().Be(new OptionSetValue((int)EngineConfirmationState.Confirmed));
        ((string)fields[EngineEventColumns.FieldProvenance]).Should()
            .Contain("\"confirmedBy\":\"" + ClosureTestRig.Person.ToString("D")).And.Contain("\"source\":\"Human\"").And.Contain("\"source\":\"Engine\"")
            .And.Contain(Run.ToString("D"));
    }

    [Fact(DisplayName = "409b D2: a system Action's effect writes its base date and no assignee or due date")]
    public async Task ASystemActionEffect_WritesItsBaseDate()
    {
        var effect = new TaskEffect("TM.LAPSE", "TM.LAPSE", IsTask: false, BaseDate: new DateOnly(2027, 2, 2), DueDate: null, FinalDueDate: null);

        var result = await _rig.Writer().ConfirmAsync(Route, Confirm(effect), CancellationToken.None);

        result.Outcome.Should().Be(EngineEventWriteOutcome.Written);
        var fields = _rig.Writes.Single().Single().Fields;
        fields.Keys.Should().Contain(EngineEventColumns.BaseDate).And.NotContain(["sprk_assignedto", EventStateColumns.DueDate, EngineEventColumns.FinalDueDate]);
    }

    [Theory(DisplayName = "409b must-fire: the field-update route refuses the confirmation route, and the close route refuses it; nothing is written")]
    [InlineData("update")]
    [InlineData("close")]
    public async Task TheOtherRoutes_RefuseAConfirmationRoute(string which)
    {
        var writer = _rig.Writer();
        var result = which == "update"
            ? await writer.UpdateAsync(Route, new EngineEventUpdate(ClosureTestRig.HeldItem, Stamp), CancellationToken.None)
            : await writer.CloseAsync(Route, [new EngineEventUpdate(ClosureTestRig.TaskA, Stamp)], CancellationToken.None);

        result.Outcome.Should().Be(EngineEventWriteOutcome.Refused);
        result.ReasonCode.Should().Be(which == "update" ? EngineEventWriter.ConfirmRouteCode : EngineEventWriter.CloseRouteCode);
        _rig.Writes.Should().BeEmpty();
    }

    [Theory(DisplayName = "409b must-fire: a confirmation on any other route kind, or an unknown route, is refused; nothing is written")]
    [InlineData((int)EngineRunKind.Evaluation)]
    [InlineData((int)EngineRunKind.Closure)]
    [InlineData((int)EngineRunKind.HeldChangeAccept)]
    [InlineData((int)EngineRunKind.Unknown)]
    public async Task ConfirmRequiresItsOwnRoute(int kind)
    {
        var result = await _rig.Writer().ConfirmAsync(new EngineRunRoute((EngineRunKind)kind, Run), Confirm(), CancellationToken.None);

        result.Outcome.Should().Be(EngineEventWriteOutcome.Refused);
        result.ReasonCode.Should().Be(kind == (int)EngineRunKind.Unknown ? EngineEventWriter.RouteUnknownCode : EngineEventWriter.ConfirmRouteCode);
        _rig.Writes.Should().BeEmpty();
    }

    [Fact(DisplayName = "409b must-fire: no person, a Task with no due date, a system Action with no base date, or an over-long name is a malformed confirmation; nothing is written")]
    public async Task MalformedConfirmations_AreRefused()
    {
        var writer = _rig.Writer();
        var noPerson = Confirm(person: Guid.Empty);
        var noDue = Confirm(new TaskEffect("T", "T", IsTask: true, BaseDate: null, DueDate: null, FinalDueDate: null));
        var noBase = Confirm(new TaskEffect("T", "T", IsTask: false, BaseDate: null, DueDate: null, FinalDueDate: null));
        var longName = Confirm(new TaskEffect(new string('x', CreateTaskHandler.NameMaxLength + 1), "T", IsTask: true, BaseDate: null, DueDate: new DateOnly(2027, 3, 1), FinalDueDate: null));
        var noType = Confirm(new TaskEffect("T", " ", IsTask: true, BaseDate: null, DueDate: new DateOnly(2027, 3, 1), FinalDueDate: null));

        foreach (var confirm in new[] { noPerson, noDue, noBase, longName, noType })
        {
            var result = await writer.ConfirmAsync(Route, confirm, CancellationToken.None);
            result.ReasonCode.Should().Be(EngineEventWriter.ConfirmShapeCode);
        }

        (await writer.ConfirmAsync(Route, Confirm() with { Stamp = new EngineEventStamp("", "3", "r", "h") }, CancellationToken.None)).ReasonCode
            .Should().Be(EngineEventWriter.StampIncompleteCode);
        _rig.Writes.Should().BeEmpty();
    }

    [Fact(DisplayName = "409b must-fire: a stamp naming another rule key is refused; a row that is not engine-stamped is refused; an absent row is NotFound")]
    public async Task IdentityChecks()
    {
        var writer = _rig.Writer();
        (await writer.ConfirmAsync(Route, Confirm() with { Stamp = new EngineEventStamp("US-TM-OTHER", "3", "r", EventOutcomeTestData.ContentHash) }, CancellationToken.None))
            .ReasonCode.Should().Be(EngineEventWriter.RuleKeyMismatchCode);

        (await writer.ConfirmAsync(Route, Confirm() with { EventId = Guid.Parse("40900000-0000-4000-8000-0000000000ff") }, CancellationToken.None))
            .Outcome.Should().Be(EngineEventWriteOutcome.NotFound);

        _rig.Rows[ClosureTestRig.HeldItem].Attributes.Remove(EngineEventColumns.ContentHash);
        (await writer.ConfirmAsync(Route, Confirm(), CancellationToken.None)).ReasonCode.Should().Be(EngineEventWriter.NotEngineEventCode);
        _rig.Writes.Should().BeEmpty();
    }

    [Theory(DisplayName = "409b must-fire: a row that is not a held item in the read the write is bound to (not Pending, not Yellow, not open, or already carrying a value) is refused")]
    [InlineData("confirmed")]
    [InlineData("red")]
    [InlineData("closed")]
    [InlineData("inactive")]
    [InlineData("has-type")]
    [InlineData("has-due")]
    [InlineData("has-bar")]
    [InlineData("has-base")]
    public async Task NotAHeldItem_IsRefused(string how)
    {
        var row = _rig.Rows[ClosureTestRig.HeldItem];
        switch (how)
        {
            case "confirmed":
                row[EngineEventColumns.ConfirmationState] = new OptionSetValue((int)EngineConfirmationState.Confirmed);
                break;
            case "red":
                row[EngineEventColumns.ConfidenceBand] = new OptionSetValue((int)EngineConfidenceBand.Red);
                break;
            case "closed":
                row[EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Closed);
                break;
            case "inactive":
                row[EventStateColumns.StateCode] = new OptionSetValue(1);
                break;
            case "has-type":
                row[CreateTaskHandler.TypeCodeColumn] = "SOMETHING.ELSE";
                row.Sealed();
                break;
            case "has-due":
                row[EventStateColumns.DueDate] = new DateTime(2027, 6, 1);
                break;
            case "has-bar":
                row[EngineEventColumns.FinalDueDate] = new DateTime(2027, 6, 1);
                break;
            default:
                row[EngineEventColumns.BaseDate] = new DateTime(2027, 6, 1);
                row.Sealed();
                break;
        }

        var result = await _rig.Writer().ConfirmAsync(Route, Confirm(), CancellationToken.None);

        result.Outcome.Should().Be(EngineEventWriteOutcome.Refused);
        result.ReasonCode.Should().Be(EngineEventWriter.NotHeldItemCode);
        _rig.Writes.Should().BeEmpty();
    }

    [Fact(DisplayName = "409b: a change between the read and the write is a Conflict and nothing is written")]
    public async Task AChangeInBetween_IsAConflict()
    {
        _rig.ChangeBeforeWrite = ClosureTestRig.HeldItem;

        var result = await _rig.Writer().ConfirmAsync(Route, Confirm(), CancellationToken.None);

        result.Outcome.Should().Be(EngineEventWriteOutcome.Conflict);
        _rig.Writes.Should().BeEmpty();
    }
}
