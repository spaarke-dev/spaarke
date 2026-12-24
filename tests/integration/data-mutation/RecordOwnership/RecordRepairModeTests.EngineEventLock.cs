using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

/// <summary>
/// spaarke-rules-engine-r1 task 408b (uac-r2 ruling 3): Repair is a generic update writer, so its one write asks
/// <see cref="EngineEventRegardingLock"/> on every column it sends. A matter → event rule that fills the event's type code
/// (<c>sprk_eventtypecode</c>) from the matter: on an engine (5) or system (1) event it is skipped with
/// <c>record_update.regarding_locked</c>; a fault of the origin read fails the row with the unavailable code; in both cases nothing is
/// written. A person's event (origin 0) is re-typed as before.
/// </summary>
public sealed partial class RecordRepairModeTests
{
    private const string TypeCode = "sprk_eventtypecode";

    /// <summary>An event under the matter with the given stored origin, and a rule that copies the matter's client name into its type code.</summary>
    private Guid AnEventTheMatterRetypes(int origin)
    {
        _world.Map("sprk_matter", "sprk_event", RepairWorld.Copy("sprk_clientname", TypeCode, 1));
        var id = _world.EventUnderTheMatter(clientName: null, practiceArea: null, priority: null, indexed: true);
        _world.Directory.Row("sprk_event", id)[EngineEventColumns.Source] = new OptionSetValue(origin);
        return id;
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    public async Task AnEngineOrSystemEvent_WhoseRepairWouldRetypeIt_IsSkipped_AndNothingIsWritten(int origin)
    {
        var id = AnEventTheMatterRetypes(origin);

        var outcome = await _world.RepairAsync("sprk_event", id);

        outcome.Status.Should().Be(RecordRepairStatus.Skipped);
        outcome.ReasonCode.Should().Be(EngineEventRegardingLock.LockedReasonCode);
        _world.Writes.Should().BeEmpty();
        _world.Directory.Row("sprk_event", id).Attributes.Should().NotContainKey(TypeCode);
    }

    [Fact]
    public async Task AnOriginReadFault_FailsTheRow_AndNothingIsWritten()
    {
        var id = AnEventTheMatterRetypes(0);
        _world.EngineEventLockReadFault = new TimeoutException("Test: the origin read timed out.");

        var outcome = await _world.RepairAsync("sprk_event", id);

        outcome.Status.Should().Be(RecordRepairStatus.Failed);
        outcome.ReasonCode.Should().Be(EngineEventRegardingLock.CheckUnavailable);
        _world.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task AnEventTheLockDoesNotFind_IsRepairsUsualNotFound_AsAMissingId_AndNothingIsWritten()
    {
        // uac-r2 pass 1 (F1-a): a row gone between Repair's read and the lock's read is Repair's own not-found answer (the answer
        // of an id that names no row), never the unavailable code's Failed.
        var id = AnEventTheMatterRetypes(0);
        _world.EngineEventLockReadFindsNothing = true;

        var outcome = await _world.RepairAsync("sprk_event", id);
        var missing = await _world.RepairAsync("sprk_event", Guid.Parse("e408b000-0000-4000-8000-0000000f1a99"));

        missing.ReasonCode.Should().Be(RecordRepairReason.RowNotFound);
        (outcome.Status, outcome.ReasonCode).Should().Be((missing.Status, missing.ReasonCode));
        _world.Writes.Should().BeEmpty();
    }

    [Theory]
    [InlineData(5, false)]
    [InlineData(1, true)]
    [InlineData(0, true)]
    public async Task ARepairThatFillsTheBaseDate_IsSkippedOnAnEngineEventOnly(int origin, bool written)
    {
        // Task 405h: the base date of an engine event is the engine's; a System event's and a person's are repaired as before.
        _world.Map("sprk_matter", "sprk_event", RepairWorld.Copy("sprk_clientname", EngineEventColumns.BaseDate, 1));
        var id = _world.EventUnderTheMatter(clientName: null, practiceArea: null, priority: null, indexed: true);
        _world.Directory.Row("sprk_event", id)[EngineEventColumns.Source] = new OptionSetValue(origin);

        var outcome = await _world.RepairAsync("sprk_event", id);

        outcome.Status.Should().Be(written ? RecordRepairStatus.Repaired : RecordRepairStatus.Skipped);
        if (!written)
            outcome.ReasonCode.Should().Be(EngineEventRegardingLock.BaseDateReasonCode);
        _world.Writes.Any(w => w.Fields.ContainsKey(EngineEventColumns.BaseDate)).Should().Be(written);
    }

    [Fact]
    public async Task APersonsEvent_IsRetyped()
    {
        // Must not fire: the same repair of a person's event is written.
        var id = AnEventTheMatterRetypes(0);

        var outcome = await _world.RepairAsync("sprk_event", id);

        outcome.Status.Should().Be(RecordRepairStatus.Repaired);
        _world.Writes.Should().ContainSingle(w => w.Applied && w.Fields.ContainsKey(TypeCode));
    }
}

internal sealed partial class RepairWorld
{
    /// <summary>rules-engine task 408b: when set, the engine-event lock's read of an event's origin throws it.</summary>
    public Exception? EngineEventLockReadFault { get; set; }

    /// <summary>uac-r2 pass 1 (F1-a): when set, the engine-event lock's read of an event's origin finds no row (gone since Repair read it).</summary>
    public bool EngineEventLockReadFindsNothing { get; set; }

    private Task<EntityCollection>? EngineEventLockReadAnswer(QueryExpression query) =>
        query.EntityName != EngineEventColumns.Table || !query.ColumnSet.Columns.Contains(EngineEventColumns.Source)
            ? null
            : EngineEventLockReadFault is { } fault
                ? Task.FromException<EntityCollection>(fault)
                : EngineEventLockReadFindsNothing
                    ? Task.FromResult(new EntityCollection())
                    : null;
}
