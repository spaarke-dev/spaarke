using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.FieldMappings;
using Sprk.Bff.Api.Api.FieldMappings.Dtos;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Models.FieldMapping;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.DataMutation.Rules;

/// <summary>
/// spaarke-rules-engine-r1 task 408b (uac-r2 ruling 2026-12-11): <see cref="EngineEventRegardingLock"/> on every generic update path
/// family. Per family: on a stored origin of 1 (System) and of 5 (Engine), a re-file (the right, the family) and a re-type (the code,
/// the type lookup) are refused with <c>record_update.regarding_locked</c> and nothing is written; a person's event (origin 0) is
/// re-filed and re-typed as before; a fault of the origin read refuses with <c>record_update.regarding_locked.check_unavailable</c> and
/// nothing is written. The re-file core (<see cref="OwnedChildWrite.RefileAsync"/>) is the path of the browser child routes and the chat
/// update tool. Repair is in <c>RecordRepairModeTests.EngineEventLock</c>; the guard's own rules in <c>EngineEventRegardingLockTests</c>.
/// Task 405ag, an Action deadlines were made from, is in <c>EngineEventRegardingLockPathTests.Deadlines.cs</c>.
/// </summary>
public partial class EngineEventRegardingLockPathTests
{
    private const string Event = EngineEventColumns.Table;
    private static readonly Guid Row = Guid.Parse("e408b000-0000-4000-8000-0000000e0e01");
    private static readonly Guid Caller = Guid.Parse("e408b000-0000-4000-8000-0000000e0eca");
    private static readonly Guid Right = Guid.Parse("e408b000-0000-4000-8000-0000000e0e11");
    private static readonly Guid Family = Guid.Parse("e408b000-0000-4000-8000-0000000e0e12");
    private static readonly Guid TaskType = Guid.Parse("e408b000-0000-4000-8000-0000000e0e13");

    private readonly Mock<IFieldMappingDataverseService> _writes = new();
    private int? _origin;
    private string? _seal;
    private Exception? _fault;
    private int _lockReads;

    private bool Written => _writes.Invocations.Any(i => i.Method.Name.StartsWith("Update", StringComparison.Ordinal));

    /// <summary>The changes the lock covers: a re-file (right, family) and a re-type (code, type lookup).</summary>
    public static TheoryData<string, int> LockedChanges()
    {
        var data = new TheoryData<string, int>();
        foreach (var origin in new[] { EngineEventRegardingLock.SystemSourceValue, EngineEventColumns.EngineSourceValue })
        {
            foreach (var change in new[] { "re-file right", "re-file family", "re-type code", "re-type lookup" })
                data.Add(change, origin);
        }

        return data;
    }

    private const string BaseDateChange = "base date";

    /// <summary>Task 405h: an engine row by its origin, and one by its seal alone.</summary>
    public static TheoryData<int, string?> EngineRows() => new() { { EngineEventColumns.EngineSourceValue, null }, { 0, "v1:sha256:x" } };

    /// <summary>Task 405h: a person's row and a System row keep an editable base date.</summary>
    public static TheoryData<int> OtherRows() => new() { 0, EngineEventRegardingLock.SystemSourceValue };

    public static TheoryData<string> Changes() => new() { "re-file right", "re-file family", "re-type code", "re-type lookup" };

    private static Dictionary<string, object?> Change(string change) => change switch
    {
        "re-file right" => new() { ["sprk_regardingipright@odata.bind"] = $"/sprk_iprights({Right:D})" },
        "re-file family" => new() { ["sprk_RegardingIpFamily@odata.bind"] = $"/sprk_ipfamilies({Family:D})" },
        "re-type code" => new() { ["sprk_eventtypecode"] = "US-PAT-OTHER" },
        BaseDateChange => new() { ["sprk_basedate"] = "2027-03-01" },
        _ => new() { ["sprk_EventType_Ref@odata.bind"] = $"/sprk_eventtype_refs({TaskType:D})" },
    };

    /// <summary>The app-only reader: the stored origin for the lock's read, nothing else filed.</summary>
    private IGenericEntityService App()
    {
        var app = new Mock<IGenericEntityService>();
        app.Setup(a => a.RetrieveAsync(Event, Row, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Entity(Event, Row));
        app.Setup(a => a.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Returns((QueryExpression query, CancellationToken _) =>
            {
                if (_stored.Events.Count > 0 && ActionLockReads.IsOne(query))
                    return _stored.Answer(query);
                if (query.EntityName != Event || !query.ColumnSet.Columns.Contains(EngineEventColumns.Source))
                    return Task.FromResult(new EntityCollection());
                _lockReads++;
                if (_fault is not null)
                    throw _fault;
                if (_missing)
                    return Task.FromResult(new EntityCollection());
                var row = new Entity(Event, Row);
                if (_origin is { } origin)
                    row[EngineEventColumns.Source] = new OptionSetValue(origin);
                if (_seal is not null)
                    row[EngineEventColumns.EngineSeal] = _seal;
                return Task.FromResult(new EntityCollection(new List<Entity> { row }));
            });
        app.Setup(a => a.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(ActionLockReads.App);
        app.Setup(a => a.GetEntitySetNameAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string table, CancellationToken _) => EntitySetNameFixtures.SetOf(table));
        return app.Object;
    }

    private void AFault() => _fault = new TimeoutException("Test: Dataverse unavailable.");

    // ── uac-r2 pass 1 (F1-a): a missing row ────────────────────────────────────────────────────────────────────────

    private bool _missing;

    /// <summary>The row does not exist: the lock's read finds nothing, and the update-only write answers 404 (KeyNotFoundException).</summary>
    private void TheRowIsMissing()
    {
        _missing = true;
        _writes.Setup(w => w.UpdateExistingRecordFieldsAsync(
                Event, Row, It.IsAny<Dictionary<string, object?>>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new KeyNotFoundException("Test: the row does not exist."));
    }

    /// <summary>An update naming no locked column (the lock reads nothing; the write itself finds no row).</summary>
    private static Dictionary<string, object?> AnOrdinaryChange() => new() { ["sprk_description"] = "client called" };

    private bool LockedWriteAttempted => _writes.Invocations.Any(i =>
        i.Method.Name.StartsWith("Update", StringComparison.Ordinal)
        && i.Arguments.OfType<Dictionary<string, object?>>().Any(f => f.ContainsKey("sprk_eventtypecode")));

    // ── A playbook's output mapping: DataverseUpdateHandler ───────────────────────────────────────────────────────────

    private DataverseUpdateHandler Handler() =>
        new(_writes.Object, App(), new StampWorld().Restamper, new RecordOwnershipResolverDouble(),
            SecureRootFilingGateFixtures.NothingSecure(), NullLogger<DataverseUpdateHandler>.Instance,
            SecureChildReconcilerFixtures.OverEmptyWorld());

    private Task HandlerUpdate(Dictionary<string, object?> fields) =>
        Handler().UpdateAsync(Event, Row, fields, ConcurrencyMode.None, maxRetries: 1, CancellationToken.None);

    [Theory(DisplayName = "408b must fire: a playbook's output mapping cannot re-file or re-type an engine or system event; nothing is written")]
    [MemberData(nameof(LockedChanges))]
    public async Task OutputMapping_ALockedEvent_IsRefused(string change, int origin)
    {
        _origin = origin;

        var act = () => HandlerUpdate(Change(change));

        var refused = (await act.Should().ThrowAsync<RecordOwnerUnresolvedException>()).Which;
        refused.RefusalCode.Should().Be(EngineEventRegardingLock.LockedReasonCode);
        refused.Message.Should().Contain("was not updated");
        Written.Should().BeFalse();
        _lockReads.Should().Be(1);
    }

    [Theory(DisplayName = "408b must not fire: a playbook's output mapping re-files and re-types a person's event")]
    [MemberData(nameof(Changes))]
    public async Task OutputMapping_APersonsEvent_IsWritten(string change)
    {
        _origin = 0;

        await HandlerUpdate(Change(change));

        Written.Should().BeTrue();
        _lockReads.Should().Be(1);
    }

    [Fact(DisplayName = "408b fail closed: a playbook's output mapping whose origin read faults writes nothing")]
    public async Task OutputMapping_AFault_WritesNothing()
    {
        AFault();

        var act = () => HandlerUpdate(Change("re-file right"));

        (await act.Should().ThrowAsync<RecordOwnerUnresolvedException>()).Which.RefusalCode.Should().Be(EngineEventRegardingLock.CheckUnavailable);
        Written.Should().BeFalse();
    }

    [Fact(DisplayName = "408b F1-a: a playbook's output mapping answers a missing id naming a locked column as one naming none (RecordMissing, not retryable)")]
    public async Task OutputMapping_AMissingRow_GetsTheUsualNotFound()
    {
        TheRowIsMissing();

        var withLocked = (await ((Func<Task>)(() => HandlerUpdate(Change("re-type code")))).Should().ThrowAsync<RecordOwnerUnresolvedException>()).Which;
        var without = (await ((Func<Task>)(() => HandlerUpdate(AnOrdinaryChange()))).Should().ThrowAsync<RecordOwnerUnresolvedException>()).Which;

        without.RefusalCode.Should().Be(RecordOwnerRefusal.RecordMissing);
        (withLocked.RefusalCode, withLocked.Message).Should().Be((without.RefusalCode, without.Message));
        LockedWriteAttempted.Should().BeFalse("the lock refused before the write");
    }

    // ── The Update Record node and the action seam's confirmed proposal: UpdateRecordActionCore ─────────────────────────

    private UpdateRecordActionCore Core() => new(
        _writes.Object,
        new ServiceCollection()
            .AddSingleton(App())
            .AddSingleton(new StampWorld().Restamper)
            .AddSingleton<IRecordOwnershipResolver>(new RecordOwnershipResolverDouble())
            .BuildServiceProvider()
            .GetRequiredService<IServiceScopeFactory>(),
        NullLogger.Instance);

    private Task CoreUpdate(Dictionary<string, object?> fields, UpdateRecordPayloadSource source = UpdateRecordPayloadSource.Configuration) =>
        Core().UpdateAsync(
            new UpdateRecordActionInput(
                Event, Row, FieldMappings: null, LegacyFields: fields.ToDictionary(f => f.Key, f => (string?)f.Value), Lookups: null,
                ImpersonateSystemUserId: source == UpdateRecordPayloadSource.ConfirmedProposal ? Caller : null, PayloadSource: source),
            CancellationToken.None);

    [Theory(DisplayName = "408b must fire: the Update Record node cannot re-file or re-type an engine or system event; nothing is written")]
    [MemberData(nameof(LockedChanges))]
    public async Task UpdateRecord_ALockedEvent_IsRefused(string change, int origin)
    {
        _origin = origin;

        var act = () => CoreUpdate(Change(change));

        (await act.Should().ThrowAsync<RecordOwnerUnresolvedException>()).Which.RefusalCode.Should().Be(EngineEventRegardingLock.LockedReasonCode);
        Written.Should().BeFalse();
        _lockReads.Should().Be(1);
    }

    [Fact(DisplayName = "408b must fire: a confirmed proposal written AS its person cannot re-type an engine event either")]
    public async Task UpdateRecord_AConfirmedProposal_IsRefusedToo()
    {
        _origin = EngineEventColumns.EngineSourceValue;

        var act = () => CoreUpdate(Change("re-type code"), UpdateRecordPayloadSource.ConfirmedProposal);

        (await act.Should().ThrowAsync<RecordOwnerUnresolvedException>()).Which.RefusalCode.Should().Be(EngineEventRegardingLock.LockedReasonCode);
        Written.Should().BeFalse();
    }

    [Theory(DisplayName = "408b must not fire: the Update Record node re-files and re-types a person's event")]
    [MemberData(nameof(Changes))]
    public async Task UpdateRecord_APersonsEvent_IsWritten(string change)
    {
        _origin = 0;

        await CoreUpdate(Change(change));

        Written.Should().BeTrue();
        _lockReads.Should().Be(1);
    }

    [Fact(DisplayName = "408b: the Update Record node does no lock read for an update naming no locked column, even on an engine event")]
    public async Task UpdateRecord_AnOrdinaryColumn_DoesNoLockRead()
    {
        _origin = EngineEventColumns.EngineSourceValue;

        await CoreUpdate(new Dictionary<string, object?> { ["sprk_description"] = "client called" });

        Written.Should().BeTrue();
        _lockReads.Should().Be(0);
    }

    [Fact(DisplayName = "408b fail closed: the Update Record node whose origin read faults writes nothing")]
    public async Task UpdateRecord_AFault_WritesNothing()
    {
        AFault();

        var act = () => CoreUpdate(Change("re-type lookup"));

        (await act.Should().ThrowAsync<RecordOwnerUnresolvedException>()).Which.RefusalCode.Should().Be(EngineEventRegardingLock.CheckUnavailable);
        Written.Should().BeFalse();
    }

    [Fact(DisplayName = "408b F1-a: the Update Record node answers a missing id naming a locked column as one naming none (RecordMissing, not retryable)")]
    public async Task UpdateRecord_AMissingRow_GetsTheUsualNotFound()
    {
        TheRowIsMissing();

        var withLocked = (await ((Func<Task>)(() => CoreUpdate(Change("re-type code")))).Should().ThrowAsync<RecordOwnerUnresolvedException>()).Which;
        var without = (await ((Func<Task>)(() => CoreUpdate(AnOrdinaryChange()))).Should().ThrowAsync<RecordOwnerUnresolvedException>()).Which;

        without.RefusalCode.Should().Be(RecordOwnerRefusal.RecordMissing);
        (withLocked.RefusalCode, withLocked.Message).Should().Be((without.RefusalCode, without.Message));
        LockedWriteAttempted.Should().BeFalse("the lock refused before the write");
    }

    // ── The field-mapping push (per child) ─────────────────────────────────────────────────────────────────────────

    private static readonly FieldMappingRuleDto TypeCodeRule =
        new() { SourceField = "sprk_name", TargetField = "sprk_eventtypecode", SourceFieldType = "Text", TargetFieldType = "Text" };

    private static readonly FieldMappingRuleDto DescriptionRule =
        new() { SourceField = "sprk_name", TargetField = "sprk_description", SourceFieldType = "Text", TargetFieldType = "Text" };

    private Task<(int Updated, int Failed, int Skipped, PushFieldMappingsError[] Errors, FieldMappingResultDto[] FieldResults)> Push(
        FieldMappingRuleDto? rule = null) =>
        FieldMappingEndpoints.ApplyMappingsToChildRecordsAsync(
            Sprk.Bff.Api.Tests.Domain.Dataverse.FieldMapping.PermissivePushSourceGate.AllowingEveryChild(),
            _writes.Object, new StampWorld().Restamper, [rule ?? TypeCodeRule],
            new Dictionary<string, object?> { ["sprk_name"] = "US-PAT-OTHER" },
            Event, new[] { Row }, Caller, NullLogger.Instance, CancellationToken.None,
            appOnlyEntities: App());

    [Theory(DisplayName = "408b must fire: the field-mapping push cannot re-type an engine or system event; that child is not written")]
    [InlineData(1)]
    [InlineData(5)]
    public async Task Push_ALockedEvent_IsRefused(int origin)
    {
        _origin = origin;

        var (updated, failed, _, errors, _) = await Push();

        (updated, failed).Should().Be((0, 1));
        errors.Should().ContainSingle().Which.ReasonCode.Should().Be(EngineEventRegardingLock.LockedReasonCode);
        errors[0].Error.Should().Contain("engine or system event").And.Contain(EngineEventRegardingLock.LockedReasonCode);
        Written.Should().BeFalse();
    }

    [Fact(DisplayName = "408b must not fire: the field-mapping push re-types a person's event")]
    public async Task Push_APersonsEvent_IsWritten()
    {
        _origin = 0;

        var (updated, failed, _, errors, _) = await Push();

        errors.Should().BeEmpty();
        (updated, failed).Should().Be((1, 0));
        Written.Should().BeTrue();
    }

    [Fact(DisplayName = "408b fail closed: the field-mapping push whose origin read faults writes nothing for that child")]
    public async Task Push_AFault_WritesNothing()
    {
        AFault();

        var (updated, failed, _, errors, _) = await Push();

        (updated, failed).Should().Be((0, 1));
        errors.Should().ContainSingle().Which.ReasonCode.Should().Be(EngineEventRegardingLock.CheckUnavailable);
        Written.Should().BeFalse();
    }

    [Fact(DisplayName = "408b F1-a: the field-mapping push answers a missing child naming a locked column as one naming none (its not-found entry)")]
    public async Task Push_AMissingRow_GetsTheUsualNotFound()
    {
        TheRowIsMissing();

        var withLocked = await Push();
        var without = await Push(DescriptionRule);

        (without.Updated, without.Failed).Should().Be((0, 1));
        without.Errors.Should().ContainSingle().Which.Error.Should().Contain(RecordOwnerRefusal.RecordMissing);
        (withLocked.Updated, withLocked.Failed).Should().Be((without.Updated, without.Failed));
        withLocked.Errors.Should().ContainSingle();
        (withLocked.Errors[0].Error, withLocked.Errors[0].ReasonCode).Should().Be((without.Errors[0].Error, without.Errors[0].ReasonCode));
        LockedWriteAttempted.Should().BeFalse("the lock refused before the write");
    }

    // ── The re-file core: the browser child routes (ChildRecordEndpoints.UpdateAsync) and the chat update tool ───────────

    private static DataverseWriteItemMapper.MappedItem Item(string change) => change switch
    {
        "re-file right" => new("{}", ["sprk_regardingipright"])
        {
            Lookups = [new DataverseWriteItemMapper.MappedLookup("sprk_regardingipright", "sprk_ipright", "sprk_iprights", Right)],
        },
        "re-file family" => new("{}", ["sprk_regardingipfamily"])
        {
            Lookups = [new DataverseWriteItemMapper.MappedLookup("sprk_regardingipfamily", "sprk_ipfamily", "sprk_ipfamilies", Family)],
        },
        "re-type code" => new("{}", ["sprk_eventtypecode"]),
        BaseDateChange => new("{}", ["sprk_basedate"]),
        _ => new("{}", ["sprk_eventtype_ref"])
        {
            Lookups = [new DataverseWriteItemMapper.MappedLookup("sprk_eventtype_ref", "sprk_eventtype_ref", "sprk_eventtype_refs", TaskType)],
        },
    };

    private readonly Mock<IDataverseUserClient> _user = new();
    private readonly Mock<IRecordOwnershipResolver> _ownership = new();

    private Task<OwnedChildWrite.RefileOutcome> Refile(string change, IGenericEntityService? app) =>
        OwnedChildWrite.RefileAsync(
            _user.Object, _ownership.Object, Event, Row, "sprk_events", "sprk_eventid", Item(change), Caller, CancellationToken.None,
            app, logger: NullLogger.Instance);

    [Theory(DisplayName = "408b must fire: the re-file core (child routes, chat update tool) refuses an engine or system event's re-file or re-type before anything is read as the caller or written")]
    [MemberData(nameof(LockedChanges))]
    public async Task RefileCore_ALockedEvent_IsRefused(string change, int origin)
    {
        _origin = origin;

        var outcome = await Refile(change, App());

        outcome.OwnerRefusal.Should().NotBeNull();
        outcome.OwnerRefusal!.RefusalCode.Should().Be(EngineEventRegardingLock.LockedReasonCode);
        outcome.Written.Should().BeFalse();
        outcome.NotARefile.Should().BeFalse();
        _user.Invocations.Should().BeEmpty("nothing is read or written as the caller");
        _ownership.Invocations.Should().BeEmpty();
    }

    [Theory(DisplayName = "408b must not fire: the re-file core lets a person's event be re-typed (no ownership parent, so the caller's own PATCH follows)")]
    [InlineData("re-type code")]
    [InlineData("re-type lookup")]
    public async Task RefileCore_APersonsEvent_ReTyped_GoesOn(string change)
    {
        _origin = 0;

        var outcome = await Refile(change, App());

        outcome.OwnerRefusal.Should().BeNull();
        outcome.NotARefile.Should().BeTrue("neither column is an ownership parent, so the caller's own PATCH follows");
        _lockReads.Should().Be(1);
        _user.Invocations.Should().BeEmpty("no caller read is needed for a change that files nothing");
    }

    [Theory(DisplayName = "408b must not fire: the re-file core lets a person's event be re-filed; the IP right and family are ownership parents, so it takes the reparent path (the caller's WhoAmI first)")]
    [InlineData("re-file right")]
    [InlineData("re-file family")]
    public async Task RefileCore_APersonsEvent_ReFiled_TakesTheReparentPath(string change)
    {
        _origin = 0;
        var unavailable = DataverseUserResponse.Fail(503, "test_whoami_unavailable", "Test: WhoAmI is unavailable.");
        _user.Setup(u => u.GetAsync("WhoAmI()", It.IsAny<CancellationToken>())).ReturnsAsync(unavailable);

        var outcome = await Refile(change, App());

        outcome.OwnerRefusal.Should().BeNull("the lock does not refuse a person's event");
        outcome.NotARefile.Should().BeFalse("the right and the family are ownership parents, so this is a re-file, not an ordinary update");
        outcome.ClientFailure.Should().BeSameAs(unavailable, "the reparent path asks WhoAmI as the caller before anything else, and answers its failure");
        _user.Verify(u => u.GetAsync("WhoAmI()", It.IsAny<CancellationToken>()), Times.Once());
        _user.Invocations.Should().ContainSingle("nothing else is read or written as the caller once WhoAmI fails");
        _lockReads.Should().Be(1);
    }

    [Fact(DisplayName = "408b fail closed: the re-file core refuses when the origin read faults or there is no app-only reader")]
    public async Task RefileCore_AFaultOrNoReader_Refuses()
    {
        AFault();
        (await Refile("re-type code", App())).OwnerRefusal!.RefusalCode.Should().Be(EngineEventRegardingLock.CheckUnavailable);

        (await Refile("re-file right", app: null)).OwnerRefusal!.RefusalCode.Should().Be(EngineEventRegardingLock.CheckUnavailable);
        _user.Invocations.Should().BeEmpty();
    }

    [Fact(DisplayName = "408b F1-a: the re-file core answers a row the lock does not find with not_found (its callers' usual not-found), never check_unavailable")]
    public async Task RefileCore_AMissingRow_IsNotFound()
    {
        _missing = true;

        var outcome = await Refile("re-file right", App());

        outcome.OwnerRefusal!.RefusalCode.Should().Be(EngineEventRegardingLock.NotFound);
        outcome.Written.Should().BeFalse();
        _user.Invocations.Should().BeEmpty("nothing is written as the caller");
    }

    // ── Task 405h: the base date, on each of these paths ──

    [Theory(DisplayName = "405h must fire: no generic update path changes the base date of an engine row; each refuses with the base date's own code and writes nothing")]
    [MemberData(nameof(EngineRows))]
    public async Task ABaseDate_OfAnEngineRow_IsRefusedOnEachPath(int origin, string? seal)
    {
        (_origin, _seal) = (origin, seal);

        (await ((Func<Task>)(() => HandlerUpdate(Change(BaseDateChange)))).Should().ThrowAsync<RecordOwnerUnresolvedException>())
            .Which.RefusalCode.Should().Be(EngineEventRegardingLock.BaseDateReasonCode, "a playbook's output mapping");
        foreach (var source in new[] { UpdateRecordPayloadSource.Configuration, UpdateRecordPayloadSource.ConfirmedProposal })
        {
            (await ((Func<Task>)(() => CoreUpdate(Change(BaseDateChange), source))).Should().ThrowAsync<RecordOwnerUnresolvedException>())
                .Which.RefusalCode.Should().Be(EngineEventRegardingLock.BaseDateReasonCode, $"the Update Record node ({source})");
        }

        var push = await Push(BaseDateRule);
        (push.Updated, push.Failed).Should().Be((0, 1));
        push.Errors.Should().ContainSingle().Which.Should().Match<PushFieldMappingsError>(e =>
            e.ReasonCode == EngineEventRegardingLock.BaseDateReasonCode && e.Error.Contains("base date"), "the field-mapping push");

        (await Refile(BaseDateChange, App())).OwnerRefusal!.RefusalCode.Should().Be(EngineEventRegardingLock.BaseDateReasonCode, "the child routes and the chat update tool");

        Written.Should().BeFalse();
        _user.Invocations.Should().BeEmpty();
    }

    [Theory(DisplayName = "405h must not fire: each generic update path changes the base date of a person's row and of a System row")]
    [MemberData(nameof(OtherRows))]
    public async Task ABaseDate_OfAnotherRow_IsWrittenOnEachPath(int origin)
    {
        _origin = origin;
        int Writes() => _writes.Invocations.Count(i => i.Method.Name.StartsWith("Update", StringComparison.Ordinal));

        await HandlerUpdate(Change(BaseDateChange));
        Writes().Should().Be(1);
        await CoreUpdate(Change(BaseDateChange));
        Writes().Should().Be(2);
        (await Push(BaseDateRule)).Updated.Should().Be(1);
        Writes().Should().Be(3);

        var outcome = await Refile(BaseDateChange, App());
        outcome.OwnerRefusal.Should().BeNull();
        outcome.NotARefile.Should().BeTrue("the caller's own PATCH follows");
    }

    private static readonly FieldMappingRuleDto BaseDateRule =
        new() { SourceField = "sprk_name", TargetField = "sprk_basedate", SourceFieldType = "Text", TargetFieldType = "Text" };

    // ── The work-product persister: shape only ──────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "408b: the work-product persister's shape-only refusal covers every locked column of an event and nothing else")]
    public void WorkProductPersister_ShapeOnly()
    {
        foreach (var column in EngineEventRegardingLock.LockedColumns)
        {
            EngineEventRegardingLock.RefuseLockedColumns(Event, [column])!.RefusalCode.Should().Be(EngineEventRegardingLock.LockedReasonCode);
        }

        EngineEventRegardingLock.RefuseLockedColumns(Event, ["sprk_description"]).Should().BeNull();
        EngineEventRegardingLock.RefuseLockedColumns("sprk_matter", ["sprk_recordsummary"]).Should().BeNull();
    }
}
