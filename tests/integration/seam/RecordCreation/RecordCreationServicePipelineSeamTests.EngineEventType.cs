using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Rules.Catalog;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;
using Sprk.Bff.Api.Services.Rules.Provenance;
using Xunit;

namespace Sprk.Bff.Api.Tests.Seam.RecordCreation;

/// <summary>
/// spaarke-rules-engine-r1 task 411c R3 S2b (uac-r2 ruling 2026-12-15): the engine create binds <c>sprk_eventtype_ref</c> through the one server
/// create when the row's type code has a row, creates it unbound (and says so with a stable code, ids only) when it has none, never blocks on a
/// missing row, and is retried when the row cannot be read. A Task created this way is counted by <see cref="ReportByVersionService"/>.
/// </summary>
public sealed partial class RecordCreationServicePipelineSeamTests
{
    private const string TaskTypeCode = "US.PAT.OA.RESPONSE";
    private static readonly Guid TaskTypeRow = Guid.Parse("a0130000-0000-4000-8000-0000000411d1");

    private sealed class ListLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception)));
    }

    /// <summary>The app-only reader of <c>sprk_eventtype_ref</c> by code: <paramref name="rows"/> maps a code (without case) to the row ids that hold it.</summary>
    private static Mock<IGenericEntityService> TypeRows(params (string Code, Guid Id)[] rows) => TypeRowsOfKind(EventTypeCatalogKind.Task, rows);

    /// <summary>As <see cref="TypeRows"/>, every row of catalog kind <paramref name="kind"/>; any other query (the assignee reads) finds nothing.</summary>
    private static Mock<IGenericEntityService> TypeRowsOfKind(EventTypeCatalogKind kind, params (string Code, Guid Id)[] rows)
    {
        var reads = new Mock<IGenericEntityService>();
        reads.Setup(r => r.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression query, CancellationToken _) =>
            {
                if (query.EntityName != "sprk_eventtype_ref")
                    return new EntityCollection();

                var code = (string)query.Criteria.Conditions.Single(c => c.AttributeName == "sprk_eventtypecode").Values.Single();
                return new EntityCollection(rows.Where(r => string.Equals(r.Code, code, StringComparison.OrdinalIgnoreCase))
                    .Select(r => new Entity("sprk_eventtype_ref", r.Id) { ["sprk_catalogkind"] = new OptionSetValue((int)kind) }).ToList());
            });
        return reads;
    }

    /// <summary>A typed engine row: a rule Task by default (Task-kind type row expected); <paramref name="isTask"/> false is a system Action (Action-kind row expected).</summary>
    private static EngineEventCreate TheTypedTask(string code, string intentKey = EngineIntentKey, bool isTask = true) =>
        TheTask(new Dictionary<string, object?> { ["sprk_eventname"] = "Respond to Office Action", ["sprk_eventtypecode"] = code }) with { IntentKey = intentKey, IsTask = isTask };

    private static EngineEventCreator CreatorOver(RecordCreationService service, Mock<IGenericEntityService> reads, ILogger<EngineEventCreator> logger) =>
        new(service, reads.Object, logger);

    [Fact(DisplayName = "411c S2b: an engine create whose type code has a row binds sprk_eventtype_ref through the one server create; the row is still filed under its source Action only, and the code stays as text")]
    public async Task EngineCreate_BindsTheTypeLookup_WhenTheRowExists()
    {
        TheSourceActionUnder(OrdinaryMatter);
        var reads = TypeRows((TaskTypeCode, TaskTypeRow));

        var result = await CreatorOver(Service(), reads, new ListLogger<EngineEventCreator>())
            .CreateAsync(EngineRoute, TheTypedTask(TaskTypeCode), FixedCorrelation, CancellationToken.None);

        result.Outcome.Should().Be(EngineEventCreateOutcome.Created, result.Code);
        var (_, _, fields) = _creates.Should().ContainSingle().Subject;
        Bind(fields, EngineEventCreator.EventTypeBind).Should().Be($"/sprk_eventtype_refs({TaskTypeRow:D})");
        StringOf(fields, "sprk_eventtypecode").Should().Be(TaskTypeCode);
        fields.Keys.Where(k => k.StartsWith("sprk_Regarding", StringComparison.Ordinal))
            .Should().OnlyContain(k => k == "sprk_RegardingEvent@odata.bind", "the type is a reference lookup, never a filing lookup");
    }

    [Fact(DisplayName = "411c S2b: a type code with no row creates the row unbound, logs the stable code with ids only (no code text), and never blocks; a SYS.* code logs at Information, any other at Warning")]
    public async Task EngineCreate_IsUnboundAndCoded_WhenTheRowIsMissing()
    {
        TheSourceActionUnder(OrdinaryMatter);
        var logger = new ListLogger<EngineEventCreator>();
        var creator = CreatorOver(Service(), TypeRows(), logger);

        var catalogCode = await creator.CreateAsync(EngineRoute, TheTypedTask(TaskTypeCode), FixedCorrelation, CancellationToken.None);
        var systemCode = await creator.CreateAsync(EngineRoute, TheTypedTask("SYS.HELD_FIELD_CHANGE", EngineIntentKey + "-2"), FixedCorrelation, CancellationToken.None);

        catalogCode.Outcome.Should().Be(EngineEventCreateOutcome.Created, "a missing type row never blocks docketing");
        systemCode.Outcome.Should().Be(EngineEventCreateOutcome.Created);
        _creates.Should().HaveCount(2).And.OnlyContain(c => !c.Fields.Keys.Any(k => k.Contains("EventType_Ref", StringComparison.OrdinalIgnoreCase)));
        var coded = logger.Entries.Where(e => e.Message.Contains(EngineEventCreator.EventTypeNotFoundCode)).ToList();
        coded.Should().HaveCount(2);
        coded.Select(e => e.Level).Should().Equal(LogLevel.Warning, LogLevel.Information);
        coded.Should().OnlyContain(e => e.Message.Contains(EngineRunId.ToString("D")) && e.Message.Contains(ParentEvent.ToString("D"))
                                         && !e.Message.Contains(TaskTypeCode) && !e.Message.Contains("SYS.HELD_FIELD_CHANGE"));
    }

    [Fact(DisplayName = "411c S2b: two rows holding one code bind neither (a Task is never bound to the wrong kind), and say so with the ambiguous code")]
    public async Task EngineCreate_IsUnbound_WhenTwoRowsHoldTheCode()
    {
        TheSourceActionUnder(OrdinaryMatter);
        var logger = new ListLogger<EngineEventCreator>();

        var result = await CreatorOver(Service(), TypeRows((TaskTypeCode, TaskTypeRow), (TaskTypeCode, Guid.NewGuid())), logger)
            .CreateAsync(EngineRoute, TheTypedTask(TaskTypeCode), FixedCorrelation, CancellationToken.None);

        result.Outcome.Should().Be(EngineEventCreateOutcome.Created);
        _creates.Single().Fields.Keys.Should().NotContain(EngineEventCreator.EventTypeBind);
        logger.Entries.Should().Contain(e => e.Message.Contains(EngineEventCreator.EventTypeAmbiguousCode));
    }

    [Fact(DisplayName = "411c S2b: a fault reading the type row writes nothing and is Unavailable (retryable): the lookup is locked after create, so an unbound row would stay unbound")]
    public async Task EngineCreate_IsUnavailable_WhenTheTypeRowCannotBeRead()
    {
        TheSourceActionUnder(OrdinaryMatter);
        var reads = new Mock<IGenericEntityService>();
        reads.Setup(r => r.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidOperationException("down"));

        var result = await CreatorOver(Service(), reads, new ListLogger<EngineEventCreator>())
            .CreateAsync(EngineRoute, TheTypedTask(TaskTypeCode), FixedCorrelation, CancellationToken.None);

        result.Outcome.Should().Be(EngineEventCreateOutcome.Unavailable);
        result.Code.Should().Be(EngineEventCreator.EventTypeReadFailedCode);
        _creates.Should().BeEmpty();
    }

    [Fact(DisplayName = "411c S2b: a row with no type code in its columns (a claim-only row, a held item) reads no type row and binds none")]
    public async Task EngineCreate_ReadsNoTypeRow_WhenTheRowHasNoTypeCode()
    {
        TheSourceActionUnder(OrdinaryMatter);
        var reads = TypeRows((TaskTypeCode, TaskTypeRow));

        var result = await CreatorOver(Service(), reads, new ListLogger<EngineEventCreator>())
            .CreateAsync(EngineRoute, TheTask(), FixedCorrelation, CancellationToken.None);

        result.Outcome.Should().Be(EngineEventCreateOutcome.Created);
        _creates.Single().Fields.Keys.Should().NotContain(EngineEventCreator.EventTypeBind);
        reads.Verify(r => r.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()), Times.Never());
    }

    [Fact(DisplayName = "411c S2b: one creator reads a type code once, however many rows it creates (the row, found or not, is kept for the delivery); a fault is not kept")]
    public async Task EngineCreate_ReadsEachTypeCodeOnce()
    {
        TheSourceActionUnder(OrdinaryMatter);
        var reads = TypeRows((TaskTypeCode, TaskTypeRow));
        var creator = CreatorOver(Service(), reads, new ListLogger<EngineEventCreator>());

        await creator.CreateAsync(EngineRoute, TheTypedTask(TaskTypeCode), FixedCorrelation, CancellationToken.None);
        await creator.CreateAsync(EngineRoute, TheTypedTask(TaskTypeCode.ToLowerInvariant(), EngineIntentKey + "-2"), FixedCorrelation, CancellationToken.None);
        await creator.CreateAsync(EngineRoute, TheTypedTask("NO.ROW", EngineIntentKey + "-3"), FixedCorrelation, CancellationToken.None);
        await creator.CreateAsync(EngineRoute, TheTypedTask("NO.ROW", EngineIntentKey + "-4"), FixedCorrelation, CancellationToken.None);

        reads.Verify(r => r.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
        _creates.Select(c => c.Fields.ContainsKey(EngineEventCreator.EventTypeBind)).Should().Equal(true, true, false, false);
    }

    [Fact(DisplayName = "411c S2b pass 2 F3: a fault reading the type row is not kept: the first create is Unavailable, the retry reads again and binds (2 reads)")]
    public async Task EngineCreate_AFaultIsNotKept_TheRetryReadsAgainAndBinds()
    {
        TheSourceActionUnder(OrdinaryMatter);
        var calls = 0;
        var reads = new Mock<IGenericEntityService>();
        reads.Setup(r => r.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Returns((QueryExpression query, CancellationToken _) =>
            {
                if (query.EntityName != "sprk_eventtype_ref")
                    return Task.FromResult(new EntityCollection());
                if (++calls == 1)
                    throw new InvalidOperationException("down");
                return Task.FromResult(new EntityCollection([new Entity("sprk_eventtype_ref", TaskTypeRow) { ["sprk_catalogkind"] = new OptionSetValue((int)EventTypeCatalogKind.Task) }]));
            });
        var creator = CreatorOver(Service(), reads, new ListLogger<EngineEventCreator>());

        var first = await creator.CreateAsync(EngineRoute, TheTypedTask(TaskTypeCode), FixedCorrelation, CancellationToken.None);
        var second = await creator.CreateAsync(EngineRoute, TheTypedTask(TaskTypeCode), FixedCorrelation, CancellationToken.None);

        first.Outcome.Should().Be(EngineEventCreateOutcome.Unavailable);
        second.Outcome.Should().Be(EngineEventCreateOutcome.Created, second.Code);
        calls.Should().Be(2, "the fault was not cached");
        Bind(_creates.Should().ContainSingle().Subject.Fields, EngineEventCreator.EventTypeBind).Should().Be($"/sprk_eventtype_refs({TaskTypeRow:D})");
    }

    [Theory(DisplayName = "411c S2b pass 2 K-b must-fire: a type row of the other kind than the create is not bound (a Task create over an Action row, an Action create over a Task row); coded, ids only, never blocked")]
    [InlineData(true, EventTypeCatalogKind.Action)]
    [InlineData(false, EventTypeCatalogKind.Task)]
    public async Task EngineCreate_IsUnbound_WhenTheTypeRowIsOfAnotherKind(bool isTask, EventTypeCatalogKind rowKind)
    {
        TheSourceActionUnder(OrdinaryMatter);
        var logger = new ListLogger<EngineEventCreator>();

        var result = await CreatorOver(Service(), TypeRowsOfKind(rowKind, (TaskTypeCode, TaskTypeRow)), logger)
            .CreateAsync(EngineRoute, TheTypedTask(TaskTypeCode, isTask: isTask), FixedCorrelation, CancellationToken.None);

        result.Outcome.Should().Be(EngineEventCreateOutcome.Created, "a wrong-kind row never blocks docketing");
        _creates.Single().Fields.Keys.Should().NotContain(EngineEventCreator.EventTypeBind);
        var coded = logger.Entries.Should().ContainSingle(e => e.Message.Contains(EngineEventCreator.EventTypeKindMismatchCode)).Subject;
        coded.Level.Should().Be(LogLevel.Warning);
        coded.Message.Should().Contain(EngineRunId.ToString("D")).And.Contain(ParentEvent.ToString("D")).And.NotContain(TaskTypeCode);
    }

    [Fact(DisplayName = "411c S2b pass 2 K-b: the type row is asked for its catalog kind in the same one read (no second read)")]
    public async Task EngineCreate_SelectsTheCatalogKind_InTheOneRead()
    {
        TheSourceActionUnder(OrdinaryMatter);
        var reads = TypeRows((TaskTypeCode, TaskTypeRow));
        var asked = new List<QueryExpression>();
        reads.Setup(r => r.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_eventtype_ref"), It.IsAny<CancellationToken>()))
            .Callback((QueryExpression q, CancellationToken _) => asked.Add(q))
            .ReturnsAsync(new EntityCollection([new Entity("sprk_eventtype_ref", TaskTypeRow) { ["sprk_catalogkind"] = new OptionSetValue((int)EventTypeCatalogKind.Task) }]));

        await CreatorOver(Service(), reads, new ListLogger<EngineEventCreator>())
            .CreateAsync(EngineRoute, TheTypedTask(TaskTypeCode), FixedCorrelation, CancellationToken.None);

        asked.Should().ContainSingle().Which.ColumnSet.Columns.Should().Contain("sprk_catalogkind");
    }

    // ── The by-version report counts a Task created through the creator ──

    private static readonly Guid Reporter = Guid.Parse("a0130000-0000-4000-8000-0000000411f1");

    /// <summary>The report as the caller reads it: each created row as Dataverse returns it, its type bind expanded to the row's catalog kind (null when unbound).</summary>
    private static async Task<IReadOnlyList<RuleVersionCount>> ReportOfAsync(IEnumerable<IReadOnlyDictionary<string, object?>> created, IReadOnlyDictionary<Guid, int> kindOfRow)
    {
        var rows = created.Select(fields =>
        {
            int? kind = Bind(fields, EngineEventCreator.EventTypeBind) is { } bind && Guid.TryParse(bind[(bind.IndexOf('(') + 1)..^1], out var id) && kindOfRow.TryGetValue(id, out var k) ? k : null;
            return new Dictionary<string, object?>
            {
                ["sprk_rulekey"] = StringOf(fields, EngineEventColumns.RuleKey),
                ["sprk_eventtypecode"] = StringOf(fields, "sprk_eventtypecode"),
                ["sprk_ruleversion"] = StringOf(fields, EngineEventColumns.RuleVersion),
                ["sprk_releaseid"] = StringOf(fields, EngineEventColumns.ReleaseId),
                ["statuscode"] = EventStatusCode.Draft,
                ["sprk_EventType_Ref"] = kind is { } value ? new Dictionary<string, object?> { ["sprk_catalogkind"] = value } : null,
            };
        });
        var body = JsonSerializer.SerializeToElement(new { value = rows });
        var user = new Mock<IDataverseUserClient>(MockBehavior.Strict);
        user.Setup(u => u.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DataverseUserResponse { StatusCode = 200, IsSuccess = true, Body = body });

        var report = await new ReportByVersionService(user.Object, Microsoft.Extensions.Logging.Abstractions.NullLogger<ReportByVersionService>.Instance)
            .ReportAsync(null, CancellationToken.None);

        report.Outcome.Should().Be(ReportOutcome.Ok);
        return report.Report!.Versions;
    }

    [Fact(DisplayName = "411c S2b: ReportByVersionService counts a Task the creator made when its type row exists (Task kind); the same create with no type row is counted zero, as before")]
    public async Task TheByVersionReport_CountsAnEngineTask_CreatedThroughTheCreator()
    {
        TheSourceActionUnder(OrdinaryMatter);
        var kinds = new Dictionary<Guid, int> { [TaskTypeRow] = (int)EventTypeCatalogKind.Task };

        await CreatorOver(Service(), TypeRows((TaskTypeCode, TaskTypeRow)), new ListLogger<EngineEventCreator>())
            .CreateAsync(EngineRoute, TheTypedTask(TaskTypeCode), FixedCorrelation, CancellationToken.None);
        var bound = await ReportOfAsync(_creates.Select(c => (IReadOnlyDictionary<string, object?>)c.Fields), kinds);

        bound.Should().ContainSingle().Which.Should().Be(new RuleVersionCount(EngineStamp.RuleKey, 7, EngineStamp.ReleaseId, 1, 1));

        _creates.Clear();
        await CreatorOver(Service(), TypeRows(), new ListLogger<EngineEventCreator>())
            .CreateAsync(EngineRoute, TheTypedTask(TaskTypeCode, EngineIntentKey + "-2"), FixedCorrelation, CancellationToken.None);
        var unbound = await ReportOfAsync(_creates.Select(c => (IReadOnlyDictionary<string, object?>)c.Fields), kinds);

        unbound.Should().BeEmpty("an unbound row has no type, so it reads as no Task (the S2 stop: engine Tasks counted zero)");
    }

    [Fact(DisplayName = "411c S2b pass 2 F2-1: a held-change row (SYS.HELD_FIELD_CHANGE), bound to its Task-kind row, is not counted as a rule Task; a rule Task created beside it is")]
    public async Task TheByVersionReport_DoesNotCount_AHeldChangeRow_ButCountsARuleTask()
    {
        TheSourceActionUnder(OrdinaryMatter);
        var heldRow = Guid.Parse("a0130000-0000-4000-8000-0000000411d3");
        var creator = CreatorOver(Service(), TypeRows((TaskTypeCode, TaskTypeRow), ("SYS.HELD_FIELD_CHANGE", heldRow)), new ListLogger<EngineEventCreator>());

        await creator.CreateAsync(EngineRoute, TheTypedTask(TaskTypeCode), FixedCorrelation, CancellationToken.None);
        await creator.CreateAsync(EngineRoute, TheTypedTask("SYS.HELD_FIELD_CHANGE", EngineIntentKey + "-held"), FixedCorrelation, CancellationToken.None);

        _creates.Should().HaveCount(2).And.OnlyContain(c => c.Fields.ContainsKey(EngineEventCreator.EventTypeBind), "both are bound to Task-kind rows");
        var kinds = new Dictionary<Guid, int> { [TaskTypeRow] = (int)EventTypeCatalogKind.Task, [heldRow] = (int)EventTypeCatalogKind.Task };
        (await ReportOfAsync(_creates.Select(c => (IReadOnlyDictionary<string, object?>)c.Fields), kinds))
            .Should().ContainSingle().Which.Should().Be(new RuleVersionCount(EngineStamp.RuleKey, 7, EngineStamp.ReleaseId, 1, 1), "only the rule Task is counted");
    }

    [Fact(DisplayName = "411c S2b: a type row of the Action kind is not counted as a Task (a system Action stays out of the report)")]
    public async Task TheByVersionReport_DoesNotCount_ARowBoundToAnActionType()
    {
        TheSourceActionUnder(OrdinaryMatter);
        var actionRow = Guid.Parse("a0130000-0000-4000-8000-0000000411d2");

        // A system Action (not a Task) bound to its own Action-kind row: bound, and not counted by the report.
        await CreatorOver(Service(), TypeRowsOfKind(EventTypeCatalogKind.Action, ("US.PAT.OA.MAILED", actionRow)), new ListLogger<EngineEventCreator>())
            .CreateAsync(EngineRoute, TheTypedTask("US.PAT.OA.MAILED", isTask: false), FixedCorrelation, CancellationToken.None);
        _creates.Single().Fields.Should().ContainKey(EngineEventCreator.EventTypeBind);

        (await ReportOfAsync(_creates.Select(c => (IReadOnlyDictionary<string, object?>)c.Fields), new Dictionary<Guid, int> { [actionRow] = (int)EventTypeCatalogKind.Action }))
            .Should().BeEmpty();
    }
}
