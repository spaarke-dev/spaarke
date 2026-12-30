using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Fields;

/// <summary>
/// spaarke-rules-engine-r1 task 413a-1 (notes/task-413-design-escalation.md, D1(a) and the second escalation's points 3 and 7): the engine-only
/// working due date (<see cref="EngineEventUpdate.DueDate"/>, built by <see cref="EventStateColumns.AddDueDate"/>, ladder Human &gt; Engine &gt;
/// Default, which no rule can name) and the expected-current check (<see cref="EngineEventUpdate.ExpectedCurrent"/>, a mismatch held), through the
/// real writer, guard, handler and acceptance of <see cref="UpdateFieldHandlerTests"/>' in-memory world.
/// </summary>
public sealed partial class UpdateFieldHandlerTests
{
    private static readonly DateOnly Before = new(2027, 4, 15);

    // ── D1(a): the working due date under the trust order ──

    [Theory]
    [InlineData("a person's entry")]
    [InlineData("a person's edit after the engine wrote it (stale stamp)")]
    public async Task AManualDueDate_IsHeld_NotOverwritten_AndItsHeldChangeNamesTheDueDate(string how)
    {
        var row = how.StartsWith("a person's entry", StringComparison.Ordinal)
            ? Row(EventStateColumns.DueDate, Stored, FieldValueSource.Human)
            : Row(EventStateColumns.DueDate, Stored, FieldValueSource.Engine, stampedValue: new DateOnly(2027, 4, 1));
        var world = new World(row);

        var result = await world.Handler().WriteFieldAsync(Write(EventStateColumns.DueDate, Proposed), CancellationToken.None);

        result.Outcome.Should().Be(FieldWriteOutcome.Held);
        result.Code.Should().Be(FieldTrustOrder.ManualValueCode);
        world.Updates.Should().BeEmpty("a person's due date is never silently moved by a recalculation");
        world.Value(EventStateColumns.DueDate).Should().Be(Stored);

        var held = world.Creator.Rows.Should().ContainSingle().Subject;
        result.HeldChangeId.Should().Be(held.Id);
        HeldFieldChange.TryParseKey(held.GetAttributeValue<string>(EngineEventColumns.IntentKey))
            .Should().Be(new HeldFieldChangeKey(TaskId, EventStateColumns.DueDate, "2027-05-01", "2027-06-30"));
        held.GetAttributeValue<string>("sprk_description").Should().Contain("Field: sprk_duedate");
    }

    [Theory]
    [InlineData("own earlier value")]
    [InlineData("empty value")]
    public async Task TheEngine_MovesItsOwnDueDate_WithTheOwnersRescheduleStamp_AndKeepsItTheEngines(string stored)
    {
        var world = new World(stored == "empty value" ? Row() : Row(EventStateColumns.DueDate, Stored, FieldValueSource.Engine));
        var before = DateTime.UtcNow.AddSeconds(-1);

        var result = await world.Handler().WriteFieldAsync(Write(EventStateColumns.DueDate, Proposed), CancellationToken.None);

        result.Outcome.Should().Be(FieldWriteOutcome.Written);
        world.Value(EventStateColumns.DueDate).Should().Be(Proposed);
        world.Provenance(EventStateColumns.DueDate).Should().Be(new StoredProvenance(StoredProvenanceKind.Known, FieldValueSource.Engine));

        // The SDK values of the owner's payload: a calendar date (Unspecified, midnight) and the reschedule time in UTC; no contact (the engine is none).
        var update = world.Updates.Should().ContainSingle().Subject;
        update[EventStateColumns.DueDate].Should().Be(Proposed.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified))
            .And.Subject.As<DateTime>().Kind.Should().Be(DateTimeKind.Unspecified);
        var rescheduled = update[EventStateColumns.RescheduledDate].Should().BeOfType<DateTime>().Subject;
        rescheduled.Kind.Should().Be(DateTimeKind.Utc);
        rescheduled.Should().BeOnOrAfter(before).And.BeOnOrBefore(DateTime.UtcNow);
        update.Keys.Should().NotContain(k => k.Contains("rescheduledby", StringComparison.OrdinalIgnoreCase) || k.Contains('@', StringComparison.Ordinal),
            "the engine is no contact, and an SDK update carries no Web API bind");
        world.Creator.Rows.Should().BeEmpty();
    }

    [Fact]
    public async Task AnUnchangedDueDate_IsNotRescheduled()
    {
        var world = new World(Row(EventStateColumns.DueDate, Proposed, FieldValueSource.Engine));
        var provenance = world.Target.GetAttributeValue<string>(EngineEventColumns.FieldProvenance);

        var result = await world.Handler().WriteFieldAsync(Write(EventStateColumns.DueDate, Proposed), CancellationToken.None);

        result.Outcome.Should().Be(FieldWriteOutcome.Written);
        world.Updates.Single().Keys.Should().NotContain([EventStateColumns.DueDate, EventStateColumns.RescheduledDate, EngineEventColumns.FieldProvenance],
            "the same date is no reschedule, and an unchanged value keeps its provenance");
        world.Target.GetAttributeValue<string>(EngineEventColumns.FieldProvenance).Should().Be(provenance);
    }

    [Fact]
    public async Task ADueDateHeldChange_IsAccepted_ThroughTheWriteLookup_AsThePersonsOverride_WithARescheduleStamp()
    {
        var world = new World(Row(EventStateColumns.DueDate, Stored, FieldValueSource.Human));
        var held = await world.Handler().WriteFieldAsync(Write(EventStateColumns.DueDate, Proposed), CancellationToken.None);

        var accepted = await world.Accept().AcceptAsync(held.HeldChangeId!.Value, TaskId, Person, null, CancellationToken.None);

        accepted.Should().Be(new FieldWriteResult(FieldWriteOutcome.Written, null, EventStateColumns.DueDate));
        world.Value(EventStateColumns.DueDate).Should().Be(Proposed);
        world.Updates.Single().Keys.Should().BeEquivalentTo(
            [EventStateColumns.DueDate, EventStateColumns.RescheduledDate, EngineEventColumns.FieldProvenance, EngineEventColumns.RunId, EngineEventColumns.EngineSeal]);
        var entry = FieldProvenance.Read(world.Target.GetAttributeValue<string>(EngineEventColumns.FieldProvenance))![EventStateColumns.DueDate];
        entry.Source.Should().Be(nameof(FieldValueSource.Human));
        entry.Override.Should().BeTrue();
        entry.AcceptedBy.Should().Be(Person.ToString("D"));

        // The accepted date is the person's: the next recalculation is held over it.
        var later = await world.Handler().WriteFieldAsync(Write(EventStateColumns.DueDate, new DateOnly(2027, 7, 31)), CancellationToken.None);
        later.Outcome.Should().Be(FieldWriteOutcome.Held);
        world.Value(EventStateColumns.DueDate).Should().Be(Proposed);
    }

    [Fact]
    public void TheDueDate_IsEngineOnly_RulesCannotNameIt()
    {
        FieldAllowList.Find(EventStateColumns.DueDate).Should().BeNull("the rule-facing lookup never returns an engine-only field");
        FieldAllowList.Fields.Select(f => f.Key).Should().NotContain(EventStateColumns.DueDate);

        var field = FieldAllowList.FindForWrite(EventStateColumns.DueDate)!;
        field.Target.Should().Be(FieldTarget.EngineEvent);
        field.Ladder.Should().Equal(FieldValueSource.Human, FieldValueSource.Engine, FieldValueSource.Default);
        FieldAllowList.FindForWrite("SPRK_DueDate").Should().BeNull("ordinal, as Find");
        FieldAllowList.FindForWrite(EngineEventColumns.FinalDueDate).Should().BeSameAs(FieldAllowList.Find(EngineEventColumns.FinalDueDate));
    }

    [Fact]
    public void AnEngineCreate_RecordsItsWorkingDueDate_AsTheEngines()
    {
        var body = EngineEventCreator.BodyOf(Route, new EngineEventCreate(Action, Guid.NewGuid(), "intent-1", Stamp, EngineConfirmationState.AutoCreated, EngineConfidenceBand.Green)
        {
            Columns = new Dictionary<string, object?> { ["sprk_eventname"] = "t", [EventStateColumns.DueDate] = DataverseDateOnly.Format(Proposed) },
        });

        var row = new Entity(EngineEventColumns.Table, TaskId) { [EngineEventColumns.FieldProvenance] = body[EngineEventColumns.FieldProvenance] };
        FieldProvenance.Of(row, EventStateColumns.DueDate, Proposed).Should().Be(new StoredProvenance(StoredProvenanceKind.Known, FieldValueSource.Engine));
        FieldProvenance.Of(row, EventStateColumns.DueDate, Stored).EffectiveSource.Should().Be(FieldValueSource.Human,
            "a person's later edit of the created due date reads as manual");
    }

    // ── Point 3: the expected-current check ──

    [Fact]
    public async Task AnExpectedValue_ThatStillHolds_IsWritten()
    {
        var world = new World(Row(EventStateColumns.DueDate, Stored, FieldValueSource.Engine));

        var result = await world.Handler().WriteFieldAsync(Write(EventStateColumns.DueDate, Proposed) with { ExpectedCurrent = new(Stored) }, CancellationToken.None);

        result.Outcome.Should().Be(FieldWriteOutcome.Written);
        world.Value(EventStateColumns.DueDate).Should().Be(Proposed);
    }

    [Theory]
    [InlineData("an engine value moved since")]
    [InlineData("expected empty, a value now")]
    [InlineData("expected a value, empty now")]
    public async Task AnExpectedValue_ThatNoLongerHolds_IsHeld_AndRaisesAHeldChangeOverTheCurrentValue(string kind)
    {
        // The field is the engine's (the guard alone would write it): only the expectation holds it.
        var (row, expected, current) = kind switch
        {
            "an engine value moved since" => (Row(EventStateColumns.DueDate, Stored, FieldValueSource.Engine), (DateOnly?)Before, "2027-05-01"),
            "expected empty, a value now" => (Row(EventStateColumns.DueDate, Stored, FieldValueSource.Engine), null, "2027-05-01"),
            _ => (Row(), Before, (string?)null),
        };
        var world = new World(row);

        var result = await world.Handler().WriteFieldAsync(Write(EventStateColumns.DueDate, Proposed) with { ExpectedCurrent = new(expected) }, CancellationToken.None);

        result.Outcome.Should().Be(FieldWriteOutcome.Held);
        result.Code.Should().Be(EngineEventWriter.ChangedSinceCode);
        world.Updates.Should().BeEmpty("a field changed since the caller read it is never written over");
        var held = world.Creator.Rows.Should().ContainSingle().Subject;
        result.HeldChangeId.Should().Be(held.Id);
        HeldFieldChange.TryParseKey(held.GetAttributeValue<string>(EngineEventColumns.IntentKey))
            .Should().Be(new HeldFieldChangeKey(TaskId, EventStateColumns.DueDate, current, "2027-06-30"));
    }

    [Fact]
    public async Task AnExpectedValue_OnARepeat_ThatFindsItsOwnProposal_IsWritten_AndChangesNothing()
    {
        // A repeat apply (or rollback) finds the value it proposed already written: no hold, no reschedule.
        var world = new World(Row(EventStateColumns.DueDate, Proposed, FieldValueSource.Engine));

        var result = await world.Handler().WriteFieldAsync(Write(EventStateColumns.DueDate, Proposed) with { ExpectedCurrent = new(Stored) }, CancellationToken.None);

        result.Outcome.Should().Be(FieldWriteOutcome.Written);
        world.Updates.Single().Keys.Should().NotContain(EventStateColumns.DueDate);
        world.Creator.Rows.Should().BeEmpty();
    }

    [Fact]
    public async Task AnExpectedValueMismatch_OnARestrictedTarget_GoesThroughTheK3Check_AndRaisesNothing()
    {
        var row = Row(EngineEventColumns.FinalDueDate, Stored, FieldValueSource.Engine);
        row[InheritedAccessPermission.Column] = new OptionSetValue(InheritedAccessPermission.Restricted);
        var world = new World(row);

        var result = await world.Handler().WriteFieldAsync(Write(EngineEventColumns.FinalDueDate, Proposed) with { ExpectedCurrent = new(Before) }, CancellationToken.None);

        result.Should().Be(new FieldWriteResult(FieldWriteOutcome.Refused, UpdateFieldHandler.HeldSecureWaitingCode, EngineEventColumns.FinalDueDate));
        world.Creator.Creates.Should().BeEmpty();
        world.Updates.Should().BeEmpty();
    }

    [Fact]
    public async Task AnExpectedValue_OnTheAcceptanceRoute_IsRefused_AndWritesNothing()
    {
        var world = new World(Row(EventStateColumns.DueDate, Stored, FieldValueSource.Human));

        var result = await world.Writer().UpdateAsync(new EngineRunRoute(EngineRunKind.HeldChangeAccept, Run),
            new EngineEventUpdate(TaskId, Stamp) { DueDate = Proposed, AcceptedBy = Person, RaisedOver = Stored, ExpectedCurrent = new(Stored) },
            CancellationToken.None);

        result.ReasonCode.Should().Be(EngineEventWriter.ExpectedOnAcceptCode);
        world.Updates.Should().BeEmpty();
    }
}
