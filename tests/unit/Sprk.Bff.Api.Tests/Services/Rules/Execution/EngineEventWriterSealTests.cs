using System.Data;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution;

/// <summary>
/// spaarke-rules-engine-r1 task 405h slice 3: the engine writer and the seal, over one stored row behind the real <see cref="EngineEventWriter"/>. A write
/// that changes a sealed value checks the old seal first, in the read its conditional write is bound to, and puts the new one in that same write; every other
/// write leaves the seal alone. The store applies a write whole, or not at all when the row has moved.
/// </summary>
public sealed class EngineEventWriterSealTests
{
    private static readonly Guid Row = Guid.Parse("405a0000-0000-4000-8000-000000000101");
    private static readonly Guid App = Guid.Parse("405a0000-0000-4000-8000-0000000001aa");
    private static readonly Guid Person = Guid.Parse("405a0000-0000-4000-8000-0000000001bb");
    private static readonly Guid Action = Guid.Parse("405a0000-0000-4000-8000-0000000001cc");
    private static readonly Guid Right = Guid.Parse("405a0000-0000-4000-8000-0000000001dd");
    private static readonly Guid Run = Guid.Parse("405a0000-0000-4000-8000-0000000001ee");
    private const string Rule = "US-PAT-RENEWAL";
    private const string Member = "period:3/due";
    private static readonly string Hash = "sha256:" + new string('a', 64);
    private static readonly EngineEventStamp Old = new(Rule, "3", "2027.Q1", Hash);
    private static readonly EngineEventStamp New = new(Rule, "4", "2027.Q2", "sha256:" + new string('b', 64));

    /// <summary>The five writes that change a sealed value (a rollback is a recalculation write of the earlier version).</summary>
    public static TheoryData<string> SealingWrites() => new(["update", "recalculation", "rollback", "accept", "confirm"]);

    /// <summary>The writes that change none.</summary>
    public static TheoryData<string> OtherWrites() => new(["close", "group close", "miss", "close by Action", "a sentence"]);

    public static TheoryData<string, string> SealingWritesOnUnverifiedRows()
    {
        var data = new TheoryData<string, string>();
        foreach (var write in new[] { "update", "recalculation", "rollback", "accept", "confirm", "close", "group close", "miss", "close by Action", "a sentence" })
        {
            foreach (var how in new[] { "block id", "rule version", "seal removed", "seal of another row" })
                data.Add(write, how);
        }

        return data;
    }

    [Theory(DisplayName = "405h: each write that changes a sealed value stores the new seal in the same conditional write, and the row verifies afterwards")]
    [MemberData(nameof(SealingWrites))]
    public async Task ASealingWrite_ResealsInTheSameWrite(string write)
    {
        var store = new Store(write);
        var before = store.Seal;

        var result = await store.WriteAsync(write);

        result.Outcome.Should().Be(EngineEventWriteOutcome.Written, result.ReasonCode);
        var fields = store.Writes.Should().ContainSingle("the values and their seal are one write").Subject;
        fields.Should().ContainKey("sprk_engineseal");
        store.Reason().Should().BeNull("the stored row carries the seal of what the write stored");
        if (write != "accept") // an acceptance keeps the rule stamp and here writes a date the seal does not cover
            store.Seal.Should().NotBe(before);
    }

    [Theory(DisplayName = "405h: a rule update that sets the base date seals the new date; when the date is held back, the stored one stays sealed with the new rule stamp")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ABaseDate_IsSealedAsStored(bool held)
    {
        var store = new Store("update") { HoldColumn = held ? "sprk_basedate" : null };

        var result = await store.Writer().UpdateAsync(new EngineRunRoute(EngineRunKind.Recalculation, Run),
            new EngineEventUpdate(Row, New) { BaseDate = new DateOnly(2027, 2, 2), FinalDueDate = new DateOnly(2027, 8, 1) }, CancellationToken.None);

        result.Outcome.Should().Be(EngineEventWriteOutcome.Written);
        result.Held.Select(h => h.Column).Should().Equal(held ? ["sprk_basedate"] : []);
        store.Reason().Should().BeNull();
        var verified = store.Current.Verified(App);
        verified.BaseDate.Should().Be(held ? new DateOnly(2027, 1, 1) : new DateOnly(2027, 2, 2));
        verified.RuleVersion.Should().Be("4");
    }

    [Fact(DisplayName = "405h: a write whose every field is held writes nothing, the seal included")]
    public async Task AWriteHeldWhole_WritesNoSeal()
    {
        var store = new Store("update") { HoldColumn = "sprk_finalduedate" };
        var before = store.Seal;

        (await store.WriteAsync("update")).Outcome.Should().Be(EngineEventWriteOutcome.Held);

        store.Writes.Should().BeEmpty();
        store.Seal.Should().Be(before);
    }

    [Theory(DisplayName = "405h, the leading condition: a write to a row whose stamps do not match its seal is refused with the seal code; nothing is written and the old seal stays")]
    [MemberData(nameof(SealingWritesOnUnverifiedRows))]
    public async Task ARowThatIsNotVerified_IsWrittenNothing(string write, string how)
    {
        var store = new Store(write);
        switch (how)
        {
            case "block id": store.Current["sprk_blockid"] = "another"; break;
            case "rule version": store.Current["sprk_ruleversion"] = "9"; break;
            case "seal removed": store.Current.Attributes.Remove("sprk_engineseal"); break;
            default:
                var other = store.Current.To(EngineRowSeal.ReadColumns);
                other.Id = Guid.NewGuid();
                store.Current["sprk_engineseal"] = EngineSeals.Of(other);
                break;
        }

        var before = store.Snapshot();

        var result = await store.WriteAsync(write);

        result.Outcome.Should().Be(EngineEventWriteOutcome.Refused);
        result.ReasonCode.Should().Be(ExecutorCodes.SealRefused);
        store.Writes.Should().BeEmpty();
        store.Snapshot().Should().BeEquivalentTo(before);
    }

    [Theory(DisplayName = "405h: a row that changed between the read and the write is a Conflict and gets no seal")]
    [MemberData(nameof(SealingWrites))]
    public async Task ARowChangedInBetween_GetsNoSeal(string write)
    {
        var store = new Store(write);
        store.BeforeWrite = row =>
        {
            row["sprk_memberkey"] = "changed";
            row.RowVersion = "43";
            row["versionnumber"] = 43L;
        };
        var before = store.Seal;

        var result = await store.WriteAsync(write);

        result.Outcome.Should().Be(EngineEventWriteOutcome.Conflict);
        store.Writes.Should().BeEmpty();
        store.Seal.Should().Be(before);
        store.Reason().Should().Be(EngineRowSeal.SealMismatch, "the change is not sealed by the write it stopped");
    }

    [Theory(DisplayName = "405h must-fire: the write is bound to the version that was verified: a change right after the first read, before the write is sent, is a Conflict and nothing is written")]
    [MemberData(nameof(SealingWrites))]
    public async Task ARowChangedAfterItWasVerified_IsWrittenNothing(string write)
    {
        var store = new Store(write);
        store.AfterFirstRead = row =>
        {
            row["sprk_memberkey"] = "changed";
            row.RowVersion = "43";
            row["versionnumber"] = 43L;
        };
        var before = store.Seal;

        var result = await store.WriteAsync(write);

        (result.Outcome, result.ReasonCode).Should().Be((EngineEventWriteOutcome.Conflict, "engine_write.row_changed"));
        store.VersionsSent.Should().Equal("42");
        store.Writes.Should().BeEmpty();
        store.Seal.Should().Be(before);
        store.Reason().Should().Be(EngineRowSeal.SealMismatch, "the change is not sealed");
    }

    [Theory(DisplayName = "405h: a close, a group close, a miss, a close by Action and the sentence of an instruction that was not applied (405ap) write no seal and no sealed value, and the row still verifies")]
    [MemberData(nameof(OtherWrites))]
    public async Task AWriteOfNoSealedValue_LeavesTheSeal(string write)
    {
        var store = new Store(write);
        var before = store.Seal;

        var result = await store.WriteAsync(write);

        result.Outcome.Should().Be(EngineEventWriteOutcome.Written, result.ReasonCode);
        store.Writes.Should().NotBeEmpty();
        foreach (var fields in store.Writes)
            fields.Keys.Should().NotIntersectWith([.. EngineRowSeal.SealedColumns, "sprk_engineseal"]);
        store.Seal.Should().Be(before);
        store.Reason().Should().BeNull();
    }

    /// <summary>Every write that sets the provenance of a stored row.</summary>
    public static TheoryData<string> ProvenanceWrites() =>
        new(["update", "recalculation", "rollback", "accept", "confirm", "a hold", "close", "group close", "miss", "close by Action"]);

    [Theory(DisplayName = "405h (uac-r2 2026-12-23): each write that sets the provenance keeps the source Action's id as it is, and its entry whole")]
    [MemberData(nameof(ProvenanceWrites))]
    public async Task AWrite_KeepsTheSourceActionsId(string write)
    {
        var entry = FieldProvenanceEntry.For(FieldValueSource.Engine, Action.ToString("D"), Run) with { SourceAction = Action.ToString("D") };
        var store = new Store(write) { HoldColumn = write == "a hold" ? "sprk_basedate" : null };
        store.Current["sprk_fieldprovenance"] = FieldProvenance.With(null, [("sprk_sourceaction", entry)]);

        var result = await store.WriteAsync(write);

        result.Outcome.Should().Be(EngineEventWriteOutcome.Written, result.ReasonCode);
        store.Writes.Should().Contain(w => w.ContainsKey("sprk_fieldprovenance"), "the test's premise");
        var after = store.Current.GetAttributeValue<string>("sprk_fieldprovenance");
        FieldProvenance.SourceActionIdOf(after).Should().Be(Action);
        FieldProvenance.Read(after)!["sprk_sourceaction"].Should().Be(entry);
    }

    [Theory(DisplayName = "405h (uac-r2 2026-12-23): no write adds the source Action's id to a row that has none, or takes one of two for it")]
    [MemberData(nameof(ProvenanceWrites))]
    public async Task AWrite_NeverAddsTheSourceActionsId(string write)
    {
        var one = $$"""{"source":"Engine","hash":"x","sourceAction":"{{Action:D}}"}""";
        foreach (var stored in new[] { null, "{\"v\":1,\"fields\":{\"sprk_sourceaction\":" + one + ",\"sprk_sourceaction\":" + one + "}}" })
        {
            var store = new Store(write) { HoldColumn = write == "a hold" ? "sprk_basedate" : null };
            store.Current["sprk_fieldprovenance"] = stored;

            (await store.WriteAsync(write)).Outcome.Should().Be(EngineEventWriteOutcome.Written);

            FieldProvenance.SourceActionIdOf(store.Current.GetAttributeValue<string>("sprk_fieldprovenance")).Should().BeNull();
        }
    }

    [Fact(DisplayName = "405h: a person's reschedule, reassignment and re-filing leave the row verified")]
    public void OrdinaryEdits_LeaveTheRowVerified()
    {
        var store = new Store("update");
        store.Current["sprk_duedate"] = new DateTime(2027, 12, 1);
        store.Current["sprk_assignedto"] = new EntityReference("contact", Person);
        store.Current["ownerid"] = new EntityReference("team", Person);
        store.Current["sprk_regardingevent"] = new EntityReference("sprk_event", Person);
        store.Current["sprk_regardingmatter"] = new EntityReference("sprk_matter", Person);
        store.Reason().Should().BeNull();
    }

    /// <summary>One stored engine Task, or the held item a confirmation is given, and the sibling of a group close.</summary>
    private sealed class Store : IEngineManualValueGuard
    {
        private static readonly Guid Sibling = Guid.Parse("405a0000-0000-4000-8000-000000000102");
        private readonly Dictionary<Guid, Entity> _rows = [];

        internal Store(string write)
        {
            _rows[Row] = Make(Row, Member, held: write == "confirm");
            _rows[Sibling] = Make(Sibling, "period:3/grace", held: false);
        }

        internal Entity Current => _rows[Row];

        internal string? Seal => Current.GetAttributeValue<string>("sprk_engineseal");

        internal string? HoldColumn { get; init; }

        internal Action<Entity>? BeforeWrite { get; set; }

        /// <summary>Runs once, when the row has been read for the first time and its answer is on its way.</summary>
        internal Action<Entity>? AfterFirstRead { get; set; }

        /// <summary>The row version each write was made conditional on.</summary>
        internal List<string> VersionsSent { get; } = [];

        internal List<Dictionary<string, object>> Writes { get; } = [];

        internal string? Reason() => EngineRowSeal.Verify(Current, App).Reason;

        internal Dictionary<string, object> Snapshot() => Current.Attributes.ToDictionary(a => a.Key, a => a.Value);

        public Task<EngineFieldDecision> DecideAsync(EngineFieldWrite write, CancellationToken ct) =>
            Task.FromResult(write.Column == HoldColumn ? EngineFieldDecision.Hold("test.held") : EngineFieldDecision.Write);

        private static Entity Make(Guid id, string member, bool held)
        {
            var row = new Entity("sprk_event", id)
            {
                RowVersion = "42",
                ["versionnumber"] = 42L,
                ["createdby"] = new EntityReference("systemuser", App),
                ["sprk_source"] = new OptionSetValue(5),
                ["sprk_intentkey"] = IntentId.Compute(Action.ToString("D"), Rule, 3, IntentKind.CreateTask, member),
                ["sprk_rulekey"] = Rule,
                ["sprk_ruleversion"] = "3",
                ["sprk_releaseid"] = "2027.Q1",
                ["sprk_contenthash"] = Hash,
                ["sprk_engineright"] = new EntityReference("sprk_ipright", Right),
                ["sprk_sourceaction"] = new EntityReference("sprk_event", Action),
                ["sprk_memberkey"] = member,
                ["sprk_blockid"] = "block-1",
                ["sprk_closuregroup"] = "group-1",
                ["sprk_runid"] = Run.ToString("D"),
                ["sprk_eventname"] = "Pay the renewal",
                ["statecode"] = new OptionSetValue(0),
                ["sprk_eventstatus"] = new OptionSetValue(EventStatusCode.Open),
                ["sprk_confirmationstate"] = new OptionSetValue((int)(held ? EngineConfirmationState.Pending : EngineConfirmationState.AutoCreated)),
                ["sprk_confidenceband"] = new OptionSetValue((int)(held ? EngineConfidenceBand.Yellow : EngineConfidenceBand.Green)),
            };
            row[EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Open);
            if (!held)
            {
                row["sprk_eventtypecode"] = "PAT.RENEWAL.PAY";
                row["sprk_basedate"] = new DateTime(2027, 1, 1);
                row["sprk_duedate"] = new DateTime(2027, 6, 1);
            }

            return row.Sealed();
        }

        internal EngineEventWriter Writer()
        {
            var dataverse = new Mock<IGenericEntityService>();
            dataverse.Setup(d => d.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(App);
            dataverse.Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>())).Returns<QueryExpression, CancellationToken>((query, _) =>
            {
                var id = query.Criteria.Conditions.SelectMany(c => c.Values).OfType<Guid>().Single();
                var answer = new EntityCollection(_rows.TryGetValue(id, out var row) ? [row.To(query.ColumnSet)] : []);
                if (id == Row && AfterFirstRead is { } change)
                {
                    AfterFirstRead = null;
                    change(Current);
                }

                return Task.FromResult(answer);
            });
            dataverse.Setup(d => d.RetrieveAsync("sprk_event", Action, It.IsAny<string[]>(), It.IsAny<CancellationToken>())).ReturnsAsync(new Entity("sprk_event", Action));
            dataverse.Setup(d => d.UpdateIfRowVersionMatchesAsync("sprk_event", Row, It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
                .Returns<string, Guid, string, Dictionary<string, object>, CancellationToken>((_, id, version, fields, _) => Apply([(id, fields, long.Parse(version))]));
            dataverse.Setup(d => d.BulkUpdateIfRowVersionsMatchAsync(
                    "sprk_event", It.IsAny<List<(Guid id, Dictionary<string, object> fields, long rowVersion)>>(), It.IsAny<CancellationToken>()))
                .Returns<string, List<(Guid id, Dictionary<string, object> fields, long rowVersion)>, CancellationToken>((_, updates, _) => Apply(updates));
            return new EngineEventWriter(dataverse.Object, this, NullLogger<EngineEventWriter>.Instance);
        }

        private Task Apply(List<(Guid Id, Dictionary<string, object> Fields, long Version)> updates)
        {
            VersionsSent.AddRange(updates.Select(u => u.Version.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            BeforeWrite?.Invoke(Current);
            if (updates.Any(u => _rows[u.Id].RowVersion != u.Version.ToString(System.Globalization.CultureInfo.InvariantCulture)))
                throw new DBConcurrencyException("changed");
            foreach (var (id, fields, _) in updates)
            {
                Writes.Add(fields);
                foreach (var (column, value) in fields)
                    _rows[id][column] = value;
            }

            return Task.CompletedTask;
        }

        internal Task<EngineEventWriteResult> WriteAsync(string write)
        {
            var writer = Writer();
            var due = new DateOnly(2027, 8, 1);
            EngineEventUpdate Close(Guid id) => new(id, Old)
            {
                CompletionOutcome = CompletionOutcomeChoice.Of(ContentCompletionOutcome.Completed),
                StatusCode = EventStatusCode.Completed,
                CompletedDate = new DateOnly(2027, 5, 1),
                ClosedBy = Person,
                ClosedOn = new DateOnly(2027, 5, 1),
                ExpectedSourceActionId = Action,
                ExpectedRightId = Right,
            };
            return write switch
            {
                "update" => writer.UpdateAsync(new(EngineRunKind.Evaluation, Run), new EngineEventUpdate(Row, New) { FinalDueDate = due }, default),
                "a hold" => writer.UpdateAsync(new(EngineRunKind.Recalculation, Run),
                    new EngineEventUpdate(Row, New) { BaseDate = new DateOnly(2027, 2, 2), FinalDueDate = due }, default),
                "recalculation" => writer.UpdateAsync(new(EngineRunKind.Recalculation, Run),
                    new EngineEventUpdate(Row, New) { DueDate = due, ExpectedMatch = (Action, Member) }, default),
                "rollback" => writer.UpdateAsync(new(EngineRunKind.Recalculation, Run),
                    new EngineEventUpdate(Row, Old with { RuleVersion = "2", ReleaseId = "2026.Q4" }) { DueDate = due }, default),
                "accept" => writer.UpdateAsync(new(EngineRunKind.HeldChangeAccept, Run), new EngineEventUpdate(Row, New) { FinalDueDate = due, AcceptedBy = Person }, default),
                "confirm" => writer.ConfirmAsync(new(EngineRunKind.Confirmation, Run),
                    new EngineEventConfirm(Row, Old, Action, new TaskEffect("Pay the renewal", "PAT.RENEWAL.PAY", IsTask: true, BaseDate: null, DueDate: due, FinalDueDate: null), Person)
                    {
                        ExpectedRightId = Right,
                    }, default),
                "close" => writer.CloseAsync(new(EngineRunKind.Closure, Run), [Close(Row)], default),
                "group close" => writer.CloseAsync(new(EngineRunKind.Closure, Run), [Close(Row), Close(Sibling)], default),
                "miss" => writer.MarkMissedAsync(new(EngineRunKind.Miss, Run), new EngineEventMiss(Row, Old, new DateOnly(2027, 6, 1), new DateOnly(2027, 6, 2)), default),
                "close by Action" => writer.CloseByActionAsync(new(EngineRunKind.ActionClose, Run),
                    new EngineEventActionClose(Row, Old, Action, ContentCompletionOutcome.Completed, new DateOnly(2027, 5, 1), 42), default),
                "a sentence" => writer.SetNotAppliedTextAsync(new(EngineRunKind.Evaluation, Run), new EngineEventNotAppliedText(Row, Rule, Action, Right, Member, "42", Applies: true), default),
                _ => throw new ArgumentOutOfRangeException(nameof(write)),
            };
        }
    }
}
