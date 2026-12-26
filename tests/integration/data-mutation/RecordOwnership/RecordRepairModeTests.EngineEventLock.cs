using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

/// <summary>
/// spaarke-rules-engine-r1 task 408b (uac-r2 ruling 3): Repair is a generic update writer, so its one write asks
/// <see cref="EngineEventRegardingLock"/> on every column it sends. A matter → event rule that fills the event's type code
/// (<c>sprk_eventtypecode</c>) from the matter: on an engine (5) or system (1) event it is skipped with
/// <c>record_update.regarding_locked</c>; a fault of the origin read fails the row with the unavailable code; in both cases nothing is
/// written. A person's event (origin 0) is re-typed as before. Task 405ag: an Action deadlines were made from is skipped the same way, except that its
/// right's own family is filled.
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

    // ── Task 405ag: an Action deadlines were made from ──

    private static readonly Guid ActionRight = Guid.Parse("405a9000-0000-4000-8000-0000000e4e01");
    private static readonly Guid ActionFamily = Guid.Parse("405a9000-0000-4000-8000-0000000e4e02");

    [Fact]
    public async Task ARepair_OfAnActionWithEngineRows_IsSkipped()
    {
        var id = AnEventTheMatterRetypes(0);
        _world.ActionsWithAnEngineRow.Add(id);

        var outcome = await _world.RepairAsync("sprk_event", id);

        (outcome.Status, outcome.ReasonCode).Should().Be((RecordRepairStatus.Skipped, EngineEventRegardingLock.HasDeadlinesReasonCode));
        _world.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task ARepair_WithUnreadableEngineRows_Fails()
    {
        var id = AnEventTheMatterRetypes(0);
        _world.EngineRowsReadFault = new TimeoutException("Test: the read of the engine rows timed out.");

        var outcome = await _world.RepairAsync("sprk_event", id);

        (outcome.Status, outcome.ReasonCode).Should().Be((RecordRepairStatus.Failed, EngineEventRegardingLock.CheckUnavailable));
        _world.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task ARepair_ThatFillsTheRightsOwnFamily_IsWritten()
    {
        _world.ARightInAFamily(ActionRight, ActionFamily);
        var id = _world.APersonsEventUnder(ActionRight);
        _world.ActionsWithAnEngineRow.Add(id);

        var outcome = await _world.RepairAsync("sprk_event", id);

        outcome.ReasonCode.Should().BeNull();
        outcome.Status.Should().Be(RecordRepairStatus.Repaired);
        _world.Writes.Should().ContainSingle(w => w.Applied).Which.Fields["sprk_regardingipfamily"]
            .Should().BeOfType<EntityReference>().Which.Id.Should().Be(ActionFamily);
        _world.Log.Entries.Should().NotContain(e => e.EventId.Id == 50536, "the engine row was there before the change");
    }

    [Theory]
    [InlineData("a row", 50536)]
    [InlineData("a fault", 0)]
    [InlineData("nothing", null)]
    public async Task ARepair_LooksAtTheEngineRowsOnceMore_AndItsOutcomeStays(string during, int? logged)
    {
        var id = AnEventTheMatterRetypes(0);
        _world.AfterWrite = during switch
        {
            "a row" => () => _world.ActionsWithAnEngineRow.Add(id),
            "a fault" => () => _world.EngineRowsReadFault = new TimeoutException("Test: a client's words."),
            _ => null,
        };

        var outcome = await _world.RepairAsync("sprk_event", id);

        (outcome.Status, outcome.ReasonCode).Should().Be((RecordRepairStatus.Repaired, null));
        _world.Writes.Should().ContainSingle(w => w.Applied);
        var entries = _world.Log.Entries.Where(e => e.Level >= Microsoft.Extensions.Logging.LogLevel.Warning && e.Message.Contains("engine row", StringComparison.Ordinal)).ToList();
        entries.Select(e => (int?)e.EventId.Id).Should().Equal(logged is null ? [] : [logged]);
        entries.Should().NotContain(e => !e.Message.Contains(id.ToString("D")) || e.Message.Contains("words") || e.Exception != null);
    }

    [Fact]
    public async Task ARepairThatIsNotWritten_GivesNoSignal()
    {
        var id = AnEventTheMatterRetypes(0);
        _world.BeforeWrite = () => _world.ActionsWithAnEngineRow.Add(id);
        _world.WriteFault = new TimeoutException("Test: Dataverse did not answer.");

        var outcome = await _world.RepairAsync("sprk_event", id);

        outcome.Status.Should().Be(RecordRepairStatus.Failed);
        _world.Log.Entries.Should().NotContain(e => e.EventId.Id == 50536);
    }
}

internal sealed partial class RepairWorld
{
    /// <summary>rules-engine task 408b: when set, the engine-event lock's read of an event's origin throws it.</summary>
    public Exception? EngineEventLockReadFault { get; set; }

    /// <summary>uac-r2 pass 1 (F1-a): when set, the engine-event lock's read of an event's origin finds no row (gone since Repair read it).</summary>
    public bool EngineEventLockReadFindsNothing { get; set; }

    /// <summary>Task 405ag: when set, the read of an Action's engine rows throws it.</summary>
    public Exception? EngineRowsReadFault { get; set; }

    /// <summary>Task 405ag: the Actions an engine row names as its source.</summary>
    public HashSet<Guid> ActionsWithAnEngineRow { get; } = [];

    /// <summary>Task 405ag: an IP right and its family, as the ownership reads and the stamp reads find them.</summary>
    public void ARightInAFamily(Guid right, Guid family)
    {
        Directory.WithRecord("sprk_ipfamily", family, OwnershipDirectory.ChildBu, isSecure: false);
        Directory.WithRecord("sprk_ipright", right, OwnershipDirectory.ChildBu, isSecure: false, extra: new Dictionary<string, object>
        {
            ["sprk_familyid"] = new EntityReference("sprk_ipfamily", family),
            ["sprk_regardingipfamily"] = new EntityReference("sprk_ipfamily", family),
        });
        _stamps.WithColumn("sprk_event", "sprk_regardingipright").WithColumn("sprk_event", "sprk_regardingipfamily");
        _stamps.Row("sprk_ipright", right, [("sprk_familyid", "sprk_ipfamily", family), ("sprk_regardingipfamily", "sprk_ipfamily", family)]);
    }

    /// <summary>Task 405ag: a person's event filed under the right alone, with no family.</summary>
    public Guid APersonsEventUnder(Guid right)
    {
        var id = Guid.NewGuid();
        Directory.WithRecord("sprk_event", id, OwnershipDirectory.ChildBu, owningTeam: OwnershipDirectory.ChildTeam, extra: new Dictionary<string, object>
        {
            [EngineEventColumns.Source] = new OptionSetValue(0),
            ["sprk_regardingipright"] = new EntityReference("sprk_ipright", right),
            ["sprk_searchindexname"] = ChildIndexName,
            ["sprk_ai_search_index"] = new EntityReference("sprk_aisearchindex", ChildIndex),
        });
        return id;
    }

    private Task<EntityCollection>? EngineRowsReadAnswer(QueryExpression query)
    {
        if (query.EntityName != EngineEventColumns.Table || query.Criteria.Conditions is not [{ AttributeName: EngineEventColumns.SourceAction } source])
            return null;
        if (EngineRowsReadFault is { } fault)
            return Task.FromException<EntityCollection>(fault);
        return Task.FromResult(ActionsWithAnEngineRow.Contains((Guid)source.Values.Single())
            ? new EntityCollection(new List<Entity> { new(EngineEventColumns.Table, Guid.NewGuid()) })
            : new EntityCollection());
    }

    private Task<EntityCollection>? EngineEventLockReadAnswer(QueryExpression query) =>
        query.EntityName != EngineEventColumns.Table || !query.ColumnSet.Columns.Contains(EngineEventColumns.Source)
            ? EngineRowsReadAnswer(query)
            : EngineEventLockReadFault is { } fault
                ? Task.FromException<EntityCollection>(fault)
                : EngineEventLockReadFindsNothing
                    ? Task.FromResult(new EntityCollection())
                    : null;
}
