// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/ExternalAccess/**`
//   - Justification: spaarkeai-word-add-in-r1 task 166 — the External Collaborators team's family walk decides which rows get and
//     lose that team's shares. The filing route asks one level's queries at the same time; these tests hold that the rows, their
//     order, the row cap, the truncated flag and a fault are exactly those of the walk that asks one at a time.
//
// The REAL ExternalTeamShareSynchronizer over SecureChildShareWorld (an in-memory Dataverse); Dataverse is the only double. Where a
// test needs to see which reads are in flight, the double answers when the test says so (no clock, no delay).

using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Tests.AccessControl;
using Xunit;

namespace Sprk.Bff.Api.Tests.DataMutation.ExternalAccess;

public sealed class ExternalTeamFamilyWalkTests
{
    private static readonly Guid Matter = Guid.Parse("16616600-0000-4000-8000-000000000001");
    private static readonly (string Table, Guid Id)[] Start = [("sprk_matter", Matter)];

    private static Guid RowId(int n) => Guid.Parse($"16616600-0000-4000-8000-{n:D12}");

    /// <summary>
    /// A matter with rows on several tables and three levels: events, documents and communications under the matter; a file version
    /// under each document; an attachment row under each communication; and a document linked to BOTH the matter and a
    /// communication (found at level one, met again at level two).
    /// </summary>
    private static SecureChildShareWorld Family()
    {
        var world = SecureChildShareWorld.Standard().OrdinaryRoot("sprk_matter", Matter);
        for (var i = 1; i <= 3; i++)
        {
            world.OrdinaryChild("sprk_event", RowId(100 + i), ("sprk_regardingmatter", "sprk_matter", Matter));
            world.OrdinaryChild("sprk_document", RowId(200 + i), ("sprk_matter", "sprk_matter", Matter));
            world.OrdinaryChild("sprk_communication", RowId(300 + i), ("sprk_regardingmatter", "sprk_matter", Matter));
            world.OrdinaryChild("sprk_invoice", RowId(400 + i), ("sprk_matter", "sprk_matter", Matter));
            world.OrdinaryChild("sprk_fileversion", RowId(500 + i), ("sprk_document", "sprk_document", RowId(200 + i)));
            world.OrdinaryChild("sprk_document", RowId(600 + i),
                ("sprk_relatedcommunication", "sprk_communication", RowId(300 + i)));
            world.OrdinaryChild("sprk_fileversion", RowId(700 + i), ("sprk_document", "sprk_document", RowId(600 + i)));
        }

        return world.OrdinaryChild("sprk_document", RowId(299),
            ("sprk_matter", "sprk_matter", Matter), ("sprk_relatedcommunication", "sprk_communication", RowId(301)));
    }

    private static ExternalTeamShareSynchronizer Engine(
        IGenericEntityService entities, FakeRecordShareTable? shares = null, ILogger<ExternalTeamShareSynchronizer>? logger = null) => new(
        entities, shares ?? new FakeRecordShareTable(),
        (_, _) => throw new InvalidOperationException("Test: the walk asks no visibility decision."),
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["SecureRecord:BusinessUnitName"] = SecureChildShareWorld.SecureBuName,
            ["SecureRecord:OwnerTeamName"] = SecureChildShareWorld.SecureOwnerTeamName,
            [ExternalTeamShareSynchronizer.WritesEnabledConfigKey] = "true",
        }).Build(),
        logger ?? NullLogger<ExternalTeamShareSynchronizer>.Instance);

    private static ExternalTeamShareSynchronizer EngineOver(SecureChildShareWorld world) =>
        Engine(SecureChildShareWorld.EntitiesOver(() => world).Object);

    private static Task<(IReadOnlyList<(string Table, Guid Id)> Rows, bool Truncated)> Walk(
        SecureChildShareWorld world, bool parallel, int maxRows = 1000) =>
        EngineOver(world).DescendantsAsync(Start, CancellationToken.None, maxRows, parallel);

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // The same answer
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task DescendantsAsync_AskingALevelTogether_FindsTheSameRowsInTheSameOrder()
    {
        var serial = await Walk(Family(), parallel: false);
        var parallel = await Walk(Family(), parallel: true);

        serial.Rows.Should().HaveCount(22, "three levels, and the document met twice is listed once");
        parallel.Rows.Should().Equal(serial.Rows);
        parallel.Truncated.Should().BeFalse();
        serial.Truncated.Should().BeFalse();
    }

    [Fact]
    public async Task DescendantsAsync_WithAnswersOverSeveralPages_FindsTheSameRowsInTheSameOrder()
    {
        var paged = Family();
        paged.MaxRowsPerPage = 1;
        var pagedParallel = Family();
        pagedParallel.MaxRowsPerPage = 1;

        var serial = await Walk(paged, parallel: false);
        var parallel = await Walk(pagedParallel, parallel: true);

        serial.Rows.Should().HaveCount(22);
        parallel.Rows.Should().Equal(serial.Rows);
    }

    [Fact]
    public async Task DescendantsAsync_AtEveryRowCap_StopsAtTheSameRowWithTheSameTruncatedFlag()
    {
        for (var cap = 1; cap <= 23; cap++)
        {
            var serial = await Walk(Family(), parallel: false, cap);
            var parallel = await Walk(Family(), parallel: true, cap);

            parallel.Rows.Should().Equal(serial.Rows, "cap {0}", cap);
            parallel.Truncated.Should().Be(serial.Truncated, "cap {0}", cap);
            serial.Truncated.Should().Be(cap <= 22, "cap {0}", cap);
            serial.Rows.Should().HaveCount(Math.Min(cap, 22));
        }
    }

    [Theory]
    [InlineData("sprk_event")]
    [InlineData("sprk_document")]
    [InlineData("sprk_communication")]
    [InlineData("sprk_fileversion")]
    public async Task DescendantsAsync_WhenOneTableCannotBeRead_FaultsTheWholeWalkWithTheSameFault(string table)
    {
        var serial = () => Walk(Family().FailingQueriesOf(table), parallel: false);
        var parallel = () => Walk(Family().FailingQueriesOf(table), parallel: true);

        var expected = (await serial.Should().ThrowAsync<InvalidOperationException>()).Which.Message;
        (await parallel.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Be(expected).And.Contain(table);
    }

    [Fact]
    public async Task DescendantsAsync_WhenTwoTablesOfOneLevelCannotBeRead_FaultsWithTheFirstOnesFault()
    {
        // The queries of one level are merged in their order, so the fault the caller sees is the one the serial walk meets first.
        var message = (await FluentActions.Awaiting(() => Walk(Broken(), parallel: false))
            .Should().ThrowAsync<InvalidOperationException>()).Which.Message;

        (await FluentActions.Awaiting(() => Walk(Broken(), parallel: true))
            .Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Be(message);

        static SecureChildShareWorld Broken()
        {
            var world = Family();
            foreach (var table in new[] { "sprk_event", "sprk_document", "sprk_communication", "sprk_invoice" })
                world.FailingQueriesOf(table);
            return world;
        }
    }

    [Fact]
    public async Task DescendantsAsync_WhenTheCapIsReachedBeforeTheUnreadableTable_IsTruncatedNotFaulted_AtEveryCap()
    {
        for (var cap = 1; cap <= 22; cap++)
        {
            var serial = await Outcome(cap, parallel: false);
            var parallel = await Outcome(cap, parallel: true);
            parallel.Should().Be(serial, "cap {0}", cap);
        }

        (await Outcome(1, parallel: true)).Should().StartWith("truncated", "a row is found before the unreadable table is merged");
        (await Outcome(22, parallel: true)).Should().StartWith("fault");

        static async Task<string> Outcome(int cap, bool parallel)
        {
            try
            {
                var (rows, truncated) = await Walk(Family().FailingQueriesOf("sprk_invoice"), parallel, cap);
                return (truncated ? "truncated " : "complete ") + string.Join(",", rows);
            }
            catch (InvalidOperationException ex)
            {
                return "fault " + ex.Message;
            }
        }
    }

    /// <summary>
    /// The cap and a fault in ONE group of queries asked together, in both orders. The rows' query merged first: the cap ends the
    /// walk, as it ends the serial walk, and the fault it did not need is only logged. The unreadable query merged first: the fault
    /// is raised, whatever a later query of the group found.
    /// </summary>
    [Theory]
    [InlineData("sprk_document", "sprk_event", false)]
    [InlineData("sprk_event", "sprk_document", true)]
    public async Task DescendantsAsync_WhenTheCapAndAFaultAreInOneGroup_TheFirstOfThemInTheQueriesOrderDecides(
        string found, string unreadable, bool faults)
    {
        var log = new List<(LogLevel Level, string Text, Exception? Fault)>();
        var gate = new GatedDataverse(World());
        var walk = Engine(gate.Service, logger: new ListLogger(log)).DescendantsAsync(Start, CancellationToken.None, 1, parallelProbes: true);
        while (!gate.InFlight.Any(q => q.Table == found))
        {
            gate.InFlight.Should().NotBeEmpty("the walk asks {0}", found);
            gate.AnswerLast();
        }

        var group = gate.InFlight.Select(q => q.Table).ToList();
        group.Should().Contain(unreadable, "the two queries are asked together, or this proves nothing about their order");
        (group.IndexOf(unreadable) < group.IndexOf(found)).Should().Be(faults);
        while (gate.InFlight.Count > 0)
            gate.AnswerLast();

        var serial = () => Walk(World(), parallel: false, maxRows: 1);
        if (faults)
        {
            var expected = (await serial.Should().ThrowAsync<InvalidOperationException>()).Which.Message;
            (await FluentActions.Awaiting(() => walk).Should().ThrowAsync<InvalidOperationException>())
                .Which.Message.Should().Be(expected).And.Contain(unreadable);
            log.Should().BeEmpty("the fault is raised");
            return;
        }

        var (rows, truncated) = await walk;
        rows.Should().Equal((await serial()).Rows).And.ContainSingle().Which.Table.Should().Be(found);
        truncated.Should().BeTrue();
        var line = log.Should().ContainSingle("the fault that is not raised is logged once").Which;
        line.Level.Should().Be(LogLevel.Warning);
        line.Text.Should().Contain(unreadable).And.Contain(nameof(InvalidOperationException));
        line.Text.Should().NotContain(Matter.ToString(), "the table and the fault's type only");
        line.Fault.Should().BeNull("a fault's own text can name records");

        SecureChildShareWorld World() => SecureChildShareWorld.Standard().OrdinaryRoot("sprk_matter", Matter)
            .OrdinaryChild("sprk_document", RowId(201), ("sprk_matter", "sprk_matter", Matter))
            .OrdinaryChild("sprk_event", RowId(101), ("sprk_regardingmatter", "sprk_matter", Matter))
            .FailingQueriesOf(unreadable);
    }

    /// <summary>
    /// #1821: a walk that stops at its cap logs only the queries that FAULTED. The ones asked at the same time that answered are not
    /// reported, or a capped walk of the filing route would warn about faults that did not happen.
    /// </summary>
    [Fact]
    public async Task DescendantsAsync_WhenTheCapEndsTheWalk_AndEveryQueryAnswered_LogsNoFault()
    {
        const string found = "sprk_document";
        var log = new List<(LogLevel Level, string Text, Exception? Fault)>();
        var gate = new GatedDataverse(SecureChildShareWorld.Standard().OrdinaryRoot("sprk_matter", Matter)
            .OrdinaryChild(found, RowId(201), ("sprk_matter", "sprk_matter", Matter)));
        var walk = Engine(gate.Service, logger: new ListLogger(log)).DescendantsAsync(Start, CancellationToken.None, 1, parallelProbes: true);
        while (!gate.InFlight.Any(q => q.Table == found))
        {
            gate.InFlight.Should().NotBeEmpty("the walk asks {0}", found);
            gate.AnswerLast();
        }

        gate.InFlight[^1].Table.Should().NotBe(found, "a query after the one that reaches the cap must be in flight, or this proves nothing");
        while (gate.InFlight.Count > 0)
            gate.AnswerLast();

        var (rows, truncated) = await walk;
        truncated.Should().BeTrue();
        rows.Should().ContainSingle().Which.Table.Should().Be(found);
        log.Should().BeEmpty("every query answered");
    }

    [Theory]
    [InlineData(1000)]
    [InlineData(451)] // one row into the second query of the versions
    public async Task DescendantsAsync_WhenALevelNeedsMoreThanOneQueryPerTable_FindsTheSameRowsInTheSameOrder(int cap)
    {
        const int documents = ExternalTeamShareSynchronizer.Chunk + 50;
        var world = Large();

        var serial = await Walk(Large(), parallel: false, cap);
        var parallel = await Walk(world, parallel: true, cap);

        world.Queries.Count(q => q.EntityName == "sprk_fileversion").Should().BeGreaterThan(1, "the level is asked in more than one query");
        serial.Rows.Should().HaveCount(Math.Min(cap, documents * 2));
        parallel.Rows.Should().Equal(serial.Rows);
        parallel.Truncated.Should().Be(serial.Truncated).And.Be(cap < documents * 2);

        static SecureChildShareWorld Large()
        {
            var world = SecureChildShareWorld.Standard().OrdinaryRoot("sprk_matter", Matter);
            for (var i = 1; i <= documents; i++)
            {
                world.OrdinaryChild("sprk_document", RowId(10_000 + i), ("sprk_matter", "sprk_matter", Matter));
                world.OrdinaryChild("sprk_fileversion", RowId(20_000 + i), ("sprk_document", "sprk_document", RowId(10_000 + i)));
            }

            return world;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SyncFamilyAsync_WhenTheWalkFaults_IsIncompleteAndWritesNoShare(bool parallelProbes)
    {
        var world = Family().FailingQueriesOf("sprk_communication");
        var shares = new FakeRecordShareTable();

        var result = await Engine(SecureChildShareWorld.EntitiesOver(() => world).Object, shares).SyncFamilyAsync(
            "sprk_matter", Matter, "test", CancellationToken.None, parallelProbes: parallelProbes);

        result.Status.Should().Be(ExternalTeamShareStatus.Incomplete, result.Detail);
        shares.WriteLog.Should().BeEmpty();
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // How it asks
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task DescendantsAsync_AskingALevelTogether_NeverHasMoreThanFourReadsInFlight_AndFinishesALevelBeforeTheNext()
    {
        var gate = new GatedDataverse(Family());
        var walk = Engine(gate.Service).DescendantsAsync(Start, CancellationToken.None, 1000, parallelProbes: true);

        // Each round answers what is in flight, last asked first: an answer's arrival must not decide the order.
        while (!walk.IsCompleted)
        {
            gate.InFlight.Should().NotBeEmpty();
            gate.InFlight.Count.Should().BeLessThanOrEqualTo(ExternalTeamShareSynchronizer.MaxParallelProbes);
            gate.InFlight.Select(q => q.Level).Distinct().Should().ContainSingle("the next level is asked only when this one is merged");
            gate.AnswerLast();
        }

        (await walk).Rows.Should().Equal((await Walk(Family(), parallel: false)).Rows);
        gate.MostInFlight.Should().Be(4, "one level's queries are asked together");
        ExternalTeamShareSynchronizer.MaxParallelProbes.Should().Be(4);
    }

    /// <summary>
    /// #1821: every query of the walk asks for ids alone, with <c>NoLock</c> as every read here. That pins the query as sent;
    /// Dataverse documents the setting as no longer needed.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DescendantsAsync_AsksForIdsOnly_WithNoLock(bool parallel)
    {
        var world = Family();

        await Walk(world, parallel);

        world.Queries.Should().NotBeEmpty()
            .And.OnlyContain(q => q.NoLock && !q.ColumnSet.AllColumns && q.ColumnSet.Columns.Count == 0);
    }

    [Fact]
    public async Task DescendantsAsync_ByDefault_AsksOneAtATime()
    {
        var gate = new GatedDataverse(Family());
        var walk = Engine(gate.Service).DescendantsAsync(Start, CancellationToken.None);

        while (!walk.IsCompleted)
        {
            gate.InFlight.Should().ContainSingle();
            gate.AnswerLast();
        }

        (await walk).Rows.Should().HaveCount(22);
        gate.MostInFlight.Should().Be(1, "only the filing route opts in; the two-minute job keeps its serial walk");
    }

    [Fact]
    public async Task DescendantsAsync_WhenAReadFaults_WaitsForTheReadsItStartedBeforeItThrows()
    {
        var gate = new GatedDataverse(Family());
        var walk = Engine(gate.Service).DescendantsAsync(Start, CancellationToken.None, 1000, parallelProbes: true);
        gate.InFlight.Should().HaveCount(4);

        gate.FaultFirst(new InvalidOperationException("Test: the first read faulted."));
        for (var left = 3; left > 0; left--)
        {
            walk.IsCompleted.Should().BeFalse("{0} started read(s) are still in flight", left);
            gate.AnswerLast();
        }

        (await FluentActions.Awaiting(() => walk).Should().ThrowAsync<InvalidOperationException>())
            .Which.Message.Should().Be("Test: the first read faulted.");
        gate.InFlight.Should().BeEmpty("nothing is asked after a fault");
    }

    private sealed class ListLogger(List<(LogLevel Level, string Text, Exception? Fault)> lines) : ILogger<ExternalTeamShareSynchronizer>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            lines.Add((logLevel, formatter(state, exception), exception));
    }

    /// <summary>
    /// The world's Dataverse, answering a query only when the test says so. Continuations run inline (a plain
    /// <see cref="TaskCompletionSource{TResult}"/>), so after an answer the walk has taken its next step when the call returns.
    /// </summary>
    private sealed class GatedDataverse
    {
        private readonly SecureChildShareWorld _world;
        private readonly List<(QueryExpression Query, int Level, TaskCompletionSource<EntityCollection> Answer)> _waiting = new();
        private readonly Dictionary<Guid, int> _levelOf = new() { [Matter] = 0 };

        public GatedDataverse(SecureChildShareWorld world)
        {
            _world = world;
            var entities = new Mock<IGenericEntityService>(MockBehavior.Strict);
            entities
                .Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
                .Returns((QueryExpression query, CancellationToken _) =>
                {
                    var answer = new TaskCompletionSource<EntityCollection>();
                    _waiting.Add((query, LevelOf(query), answer));
                    MostInFlight = Math.Max(MostInFlight, _waiting.Count);
                    return answer.Task;
                });
            Service = entities.Object;
        }

        public IGenericEntityService Service { get; }

        public int MostInFlight { get; private set; }

        public IReadOnlyList<(string Table, int Level)> InFlight => _waiting.Select(w => (w.Query.EntityName, w.Level)).ToList();

        public void AnswerLast()
        {
            var (query, level, answer) = _waiting[^1];
            _waiting.RemoveAt(_waiting.Count - 1);
            EntityCollection rows;
            try
            {
                rows = _world.Answer(query);
            }
            catch (InvalidOperationException fault)
            {
                Inline(() => answer.SetException(fault));
                return;
            }

            foreach (var row in rows.Entities)
                _levelOf.TryAdd(row.Id, level + 1);
            Inline(() => answer.SetResult(rows));
        }

        public void FaultFirst(Exception fault)
        {
            var answer = _waiting[0].Answer;
            _waiting.RemoveAt(0);
            Inline(() => answer.SetException(fault));
        }

        /// <summary>A continuation runs inline only where there is no synchronization context, and the test runner has one.</summary>
        private static void Inline(Action complete)
        {
            var context = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(null);
            try
            {
                complete();
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(context);
            }
        }

        /// <summary>The level a query asks below: the deepest level any parent it names was found at.</summary>
        private int LevelOf(QueryExpression query) => query.Criteria.Filters
            .SelectMany(f => f.Conditions)
            .SelectMany(c => c.Values)
            .Select(v => v is Guid id ? id : Guid.TryParse(v?.ToString(), out var parsed) ? parsed : Guid.Empty)
            .Where(_levelOf.ContainsKey)
            .Select(id => _levelOf[id])
            .DefaultIfEmpty(-1)
            .Max();
    }
}
