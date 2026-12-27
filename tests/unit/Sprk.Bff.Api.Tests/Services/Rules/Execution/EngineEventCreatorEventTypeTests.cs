using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Rules.Bundles;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Rules.Catalog;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Services.Rules.Store;
using Sprk.Bff.Api.Tests.Services.Communication;
using Sprk.Bff.Api.Tests.Services.Rules.Catalog;
using Sprk.Bff.Api.Tests.Services.Rules.Closures;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution;

/// <summary>
/// spaarke-rules-engine-r1 task 411c R3 S2b (uac-r2 ruling 2026-12-15): the engine binds <c>sprk_eventtype_ref</c> at create, from the row's
/// <c>sprk_eventtypecode</c>, resolved app-only by the table's alternate key. A code with no row is created unbound and logged with a stable code;
/// the lookup is never written on an update; and for every catalog code the row the resolver finds has the code's own kind (so a Task reads as a
/// Task, not as an Event). The create through the one server create, and the by-version count of the row it makes, are
/// <c>RecordCreationServicePipelineSeamTests.EngineEventType</c>.
/// </summary>
public sealed class EngineEventCreatorEventTypeTests
{
    private static readonly Guid Run = Guid.Parse("411c0000-0000-4000-8000-00000000b0b0");
    private static readonly Guid Action = Guid.Parse("411c0000-0000-4000-8000-0000000a5502");
    private static readonly EngineRunRoute Route = new(EngineRunKind.Evaluation, Run);
    private static readonly EngineEventStamp Stamp = new("US-PAT-OA-NONFINAL", "7", "docketing/us/2027.Q1.1", "sha256:" + new string('a', 64));

    // ── The resolver: alternate key, app-only, one read ──

    [Fact(DisplayName = "411c S2b: the type row of a code is read by the alternate key (sprk_eventtypecode, no id literal), top 2, and its id is returned")]
    public async Task TheRowExists_ItIsFoundByTheAlternateKey()
    {
        var id = Guid.Parse("411c0000-0000-4000-8000-00000000d001");
        var table = new TypeLookup().With(id, "US.PAT.OA.RESPONSE");

        var result = await EngineEventCreator.ResolveEventTypeAsync(table.Mock.Object, "US.PAT.OA.RESPONSE", new CapturingLogger<EngineEventCreator>(), CancellationToken.None);

        result.Should().Be(new EventTypeResolution(id, null, (int)EventTypeCatalogKind.Task), "the row's catalog kind comes with it (K-b)");
        var query = table.Queries.Should().ContainSingle().Subject;
        query.EntityName.Should().Be("sprk_eventtype_ref");
        query.ColumnSet.Columns.Should().Contain("sprk_catalogkind");
        query.TopCount.Should().Be(2);
        var condition = query.Criteria.Conditions.Should().ContainSingle().Subject;
        (condition.AttributeName, condition.Operator, condition.Values.Single()).Should().Be(("sprk_eventtypecode", ConditionOperator.Equal, "US.PAT.OA.RESPONSE"));
    }

    [Fact(DisplayName = "411c S2b: the code is compared without case (the alternate key's rule), so a differently cased code finds the one row")]
    public async Task TheCodeIsComparedWithoutCase()
    {
        var id = Guid.Parse("411c0000-0000-4000-8000-00000000d002");
        var table = new TypeLookup().With(id, "US.PAT.OA.RESPONSE");

        var result = await EngineEventCreator.ResolveEventTypeAsync(table.Mock.Object, "us.pat.oa.response", new CapturingLogger<EngineEventCreator>(), CancellationToken.None);

        result.Id.Should().Be(id);
    }

    [Fact(DisplayName = "411c S2b must-fire: no row is NotFound (never an id guessed from the code); two rows are Ambiguous (none bound); a fault is ReadFailed with the exception type only")]
    public async Task NoRow_TwoRows_AndAFault_AreNeverAnId()
    {
        var logger = new CapturingLogger<EngineEventCreator>();
        var missing = await EngineEventCreator.ResolveEventTypeAsync(new TypeLookup().Mock.Object, "NOPE", logger, CancellationToken.None);
        var twice = await EngineEventCreator.ResolveEventTypeAsync(
            new TypeLookup().With(Guid.NewGuid(), "DUP").With(Guid.NewGuid(), "DUP").Mock.Object, "DUP", logger, CancellationToken.None);
        var faulted = await EngineEventCreator.ResolveEventTypeAsync(new TypeLookup { Fault = new InvalidOperationException("secret-column-name") }.Mock.Object, "ANY", logger, CancellationToken.None);

        missing.Should().Be(new EventTypeResolution(null, EngineEventCreator.EventTypeNotFoundCode));
        twice.Should().Be(new EventTypeResolution(null, EngineEventCreator.EventTypeAmbiguousCode));
        faulted.Should().Be(new EventTypeResolution(null, EngineEventCreator.EventTypeReadFailedCode));
        logger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning && e.Message.Contains(EngineEventCreator.EventTypeReadFailedCode) && e.Message.Contains("InvalidOperationException"))
            .Which.Message.Should().NotContain("secret-column-name", "a fault is logged by its type, never its text (ADR-015)");
    }

    [Fact(DisplayName = "411c S2b: a cancelled read is cancelled, not a ReadFailed resolution")]
    public async Task ACancelledRead_Propagates()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var table = new TypeLookup { Fault = new OperationCanceledException(cts.Token) };

        var act = () => EngineEventCreator.ResolveEventTypeAsync(table.Mock.Object, "ANY", new CapturingLogger<EngineEventCreator>(), cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    // ── Who may name the lookup ──

    [Theory(DisplayName = "411c S2b must-fire: an outcome's columns naming the type lookup, in any key form, are refused as the creator's own; the body carries no bind (the bind is made by CreateAsync from the type code)")]
    [InlineData("sprk_eventtype_ref")]
    [InlineData("SPRK_EventType_Ref")]
    [InlineData("sprk_EventType_Ref@odata.bind")]
    [InlineData("_sprk_eventtype_ref_value")]
    public void AnOutcomeNamingTheTypeLookup_IsRefused(string key)
    {
        var create = new EngineEventCreate(Action, Guid.NewGuid(), "intent-1", Stamp, EngineConfirmationState.Pending, EngineConfidenceBand.Yellow)
        {
            Columns = new Dictionary<string, object?> { ["sprk_eventname"] = "Respond", [key] = "/sprk_eventtype_refs(" + Guid.NewGuid().ToString("D") + ")" },
        };

        var act = () => EngineEventCreator.BodyOf(Route, create);

        act.Should().Throw<ArgumentException>().WithMessage("*event type lookup*");
        EngineEventCreator.OutcomeColumns.Should().NotContain(c => c.Contains("eventtype_ref", StringComparison.OrdinalIgnoreCase), "the allow-list stays lookup-free");
    }

    [Fact(DisplayName = "411c S2b: a body made from an outcome with a type code carries the code as text and no lookup bind (the code stays the rules' key)")]
    public void TheBodyCarriesTheCodeAsText_AndNoBind()
    {
        var body = EngineEventCreator.BodyOf(Route, new EngineEventCreate(Action, Guid.NewGuid(), "intent-1", Stamp, EngineConfirmationState.AutoCreated, EngineConfidenceBand.Green)
        {
            Columns = new Dictionary<string, object?> { ["sprk_eventname"] = "Respond", ["sprk_eventtypecode"] = "US.PAT.OA.RESPONSE" },
        });

        body["sprk_eventtypecode"].Should().Be("US.PAT.OA.RESPONSE");
        body.Keys.Should().NotContain(EngineEventCreator.EventTypeBind);
    }

    // ── Never on an update ──

    [Fact(DisplayName = "411c S2b: the confirmation (the one engine update that writes sprk_eventtypecode) writes the code as text and never the type lookup, in any key form")]
    public async Task TheConfirmWrite_NeverNamesTheTypeLookup()
    {
        var rig = new ClosureTestRig();
        var effect = new TaskEffect("US.PAT.OA.RESPONSE", "US.PAT.OA.RESPONSE", IsTask: true, BaseDate: null, DueDate: new DateOnly(2027, 3, 1), FinalDueDate: null);

        var result = await rig.Writer().ConfirmAsync(
            new EngineRunRoute(EngineRunKind.Confirmation, Run),
            new EngineEventConfirm(ClosureTestRig.HeldItem, new EngineEventStamp(EventOutcomeTestData.RuleKey, "3", "2027.Q1-full-draft", EventOutcomeTestData.ContentHash),
                ClosureTestRig.SourceAction, effect, ClosureTestRig.Person)
            { ExpectedRightId = ClosureTestRig.Right },
            CancellationToken.None);

        result.Outcome.Should().Be(EngineEventWriteOutcome.Written);
        var fields = rig.Writes.Should().ContainSingle().Subject.Should().ContainSingle().Subject.Fields;
        fields.Keys.Should().Contain("sprk_eventtypecode");
        fields.Keys.Should().NotContain(k => k.Contains("eventtype_ref", StringComparison.OrdinalIgnoreCase),
            "the lookup is locked after create (EngineEventRegardingLock) and the confirm path stays unbound by ruling");
    }

    // ── The catalog's kinds ──

    [Fact(DisplayName = "411c S2b: for every code of every committed release's catalog, the row the resolver finds is of the code's kind (a Task type's row is Task, an Action type's row is Action); the engine's own SYS codes have a row exactly when the release lists them")]
    public async Task EveryCatalogCode_ResolvesToARowOfItsOwnKind()
    {
        var bundles = FindCommittedBundles();
        bundles.Should().NotBeEmpty("the repository commits at least the 2027.Q1-draft release");
        var seeded = SeededHandMadeRows();
        seeded.Should().NotBeEmpty("the reference seed has the hand-maintained type rows (Task, Approval, ...)");

        var sawSystemCode = false;
        foreach (var path in bundles)
        {
            var content = ReleaseBundleReader.Read(await File.ReadAllBytesAsync(path)).Content;
            content.Should().NotBeNull(path);
            var sync = new EventTypeTableFake { ServerPageLimit = 400 };
            foreach (var (id, code, name) in seeded)
                sync.AddHandMade(name, code, id);
            (await sync.NewSync().SyncAsync(content!.ReleaseId, content.Catalog, CancellationToken.None)).Rejected.Should().Be(0, path);

            var table = new TypeLookup(sync.Rows);
            var catalog = content.Catalog.TaskTypes.Select(t => (t.Code, Kind: PlanEventKind.Task))
                .Concat(content.Catalog.ActionTypes.Select(a => (a.Code, Kind: PlanEventKind.SystemAction)))
                .ToList();
            catalog.Should().NotBeEmpty(path);

            var disagreements = await DisagreementsAsync(table, catalog);

            disagreements.Should().BeEmpty(path);
            // The engine's own types are catalog Task types from release draft2 on (content/docketing/catalog/GENERIC.json): a row exists exactly when
            // the applied release lists the code, and an older release (or a sync not yet run) leaves the row created unbound.
            foreach (var system in new[] { HeldFieldChange.TypeCode, DocketCandidate.TypeCode })
            {
                var listed = content.Catalog.TaskTypes.Any(t => t.Code == system);
                var resolved = await EngineEventCreator.ResolveEventTypeAsync(table.Mock.Object, system, new CapturingLogger<EngineEventCreator>(), CancellationToken.None);
                resolved.Id.HasValue.Should().Be(listed, path + ": " + system);
                sawSystemCode |= listed;
            }
        }

        sawSystemCode.Should().BeTrue("a committed release lists the engine's own SYS types, so the check above is armed");
    }

    [Fact(DisplayName = "411c S2b control (must fire): a Task code whose row is an Action row, and an Action code whose row is a Task row, are disagreements; a code with no row is none (it is created unbound)")]
    public async Task TheKindCheck_MustFire_OnAMismatch_AndNotOnAMissingRow()
    {
        var sync = new EventTypeTableFake();
        sync.AddCatalogRow(EventTypeCatalogKind.Action, "T.CODE", "x", "r1"); // a Task code held by an Action row
        sync.AddCatalogRow(EventTypeCatalogKind.Task, "A.CODE", "y", "r1");   // an Action code held by a Task row
        sync.AddCatalogRow(EventTypeCatalogKind.Task, "OK.TASK", "z", "r1");
        var table = new TypeLookup(sync.Rows);

        var disagreements = await DisagreementsAsync(table,
            [("T.CODE", PlanEventKind.Task), ("A.CODE", PlanEventKind.SystemAction), ("OK.TASK", PlanEventKind.Task), ("NO.ROW", PlanEventKind.Task)]);

        disagreements.Should().BeEquivalentTo(["T.CODE", "A.CODE"]);
    }

    private static async Task<List<string>> DisagreementsAsync(TypeLookup table, IEnumerable<(string Code, PlanEventKind Kind)> catalog)
    {
        var found = new List<string>();
        foreach (var (code, kind) in catalog)
        {
            var type = await EngineEventCreator.ResolveEventTypeAsync(table.Mock.Object, code, new CapturingLogger<EngineEventCreator>(), CancellationToken.None);
            if (type.Id is not { } id)
                continue;

            var wanted = kind == PlanEventKind.Task ? EventTypeCatalogKind.Task : EventTypeCatalogKind.Action;
            if (table.KindOf(id) != (int)wanted)
                found.Add(code);
        }

        return found;
    }

    private static List<(Guid Id, string Code, string Name)> SeededHandMadeRows()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var seed = Path.Combine(directory.FullName, "scripts", "seed-data", "reference", "sprk_eventtype_ref.json");
            if (File.Exists(seed))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(seed));
                return doc.RootElement.GetProperty("rows").EnumerateArray()
                    .Select(r => (Guid.Parse(r.GetProperty("sprk_eventtype_refid").GetString()!), r.GetProperty("sprk_eventtypecode").GetString()!, r.GetProperty("sprk_name").GetString()!))
                    .ToList();
            }

            directory = directory.Parent;
        }

        return [];
    }

    private static List<string> FindCommittedBundles()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var releases = Path.Combine(directory.FullName, "content", "docketing", "releases");
            if (Directory.Exists(releases))
                return Directory.GetDirectories(releases).Select(d => Path.Combine(d, "bundle.json")).Where(File.Exists).ToList();

            directory = directory.Parent;
        }

        return [];
    }

    /// <summary>An in-memory <c>sprk_eventtype_ref</c> behind the app-only reader: answers the creator's one query (a code, equal, without case).</summary>
    private sealed class TypeLookup
    {
        private readonly List<Entity> _rows = [];

        public TypeLookup(IEnumerable<Entity>? rows = null)
        {
            if (rows is not null)
                _rows.AddRange(rows);

            Mock = new Mock<IGenericEntityService>(MockBehavior.Strict);
            Mock.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
                .Returns((QueryExpression query, CancellationToken _) =>
                {
                    Queries.Add(query);
                    if (Fault is { } fault)
                        throw fault;

                    var code = (string)query.Criteria.Conditions.Single(c => c.AttributeName == "sprk_eventtypecode" && c.Operator == ConditionOperator.Equal).Values.Single();
                    var hits = _rows.Where(r => string.Equals(r.GetAttributeValue<string>("sprk_eventtypecode"), code, StringComparison.OrdinalIgnoreCase))
                        .Take(query.TopCount ?? int.MaxValue).Select(r => new Entity(r.LogicalName, r.Id)
                        {
                            ["sprk_catalogkind"] = r.GetAttributeValue<OptionSetValue>("sprk_catalogkind"),
                        }).ToList();
                    return Task.FromResult(new EntityCollection(hits) { EntityName = "sprk_eventtype_ref" });
                });
        }

        public Mock<IGenericEntityService> Mock { get; }

        public List<QueryExpression> Queries { get; } = [];

        public Exception? Fault { get; set; }

        public TypeLookup With(Guid id, string code, EventTypeCatalogKind kind = EventTypeCatalogKind.Task)
        {
            _rows.Add(new Entity("sprk_eventtype_ref", id) { ["sprk_eventtypecode"] = code, ["sprk_catalogkind"] = new OptionSetValue((int)kind) });
            return this;
        }

        public int? KindOf(Guid id) => _rows.Single(r => r.Id == id).GetAttributeValue<OptionSetValue>("sprk_catalogkind")?.Value;
    }
}
