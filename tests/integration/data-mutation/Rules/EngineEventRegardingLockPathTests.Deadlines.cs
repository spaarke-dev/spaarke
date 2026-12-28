using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.FieldMappings;
using Sprk.Bff.Api.Api.FieldMappings.Dtos;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Models.FieldMapping;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.DataMutation.Rules;

/// <summary>
/// spaarke-rules-engine-r1 task 405ag slice 1: an Action deadlines were made from, on every generic update path family. The refusal carries
/// <c>record_update.regarding_locked.has_deadlines</c> and nothing is written; the stored value sent again is written; a caller who cannot read the
/// Action gets the answer they get for any event they cannot read. Only the re-file core writes the way back, on the row version the lock read.
/// </summary>
public partial class EngineEventRegardingLockPathTests
{
    private static readonly Guid OldRight = Guid.Parse("405a9000-0000-4000-8000-0000000e0e01");
    private static readonly Guid OldFamily = Guid.Parse("405a9000-0000-4000-8000-0000000e0e02");
    private static readonly Guid OtherChild = Guid.Parse("405a9000-0000-4000-8000-0000000e0e03");

    private readonly ActionLockReads _stored = new();
    private readonly Mock<IImpersonatedCommunicationQuery> _asPerson = new();

    /// <summary>A person's Action on the old right, and, when asked, an engine row made from it for that right.</summary>
    private void APersonsAction(bool withRow, Guid? right = null)
    {
        _stored.Rights[OldRight] = OldFamily;
        _stored.Rights[Right] = Family;
        _stored.AnAction(Row, right ?? OldRight, OldFamily, "US-PAT-OA", TaskType);
        if (withRow)
            _stored.AnEngineRow(Row, OldRight);
    }

    private static Dictionary<string, object?> StoredAgain(string change) => change switch
    {
        "re-file right" => new() { ["sprk_regardingipright@odata.bind"] = $"/sprk_iprights({OldRight:D})" },
        "re-file family" => new() { ["sprk_RegardingIpFamily@odata.bind"] = $"/sprk_ipfamilies({OldFamily:D})" },
        "re-type code" => new() { ["sprk_eventtypecode"] = "US-PAT-OA" },
        _ => new() { ["sprk_EventType_Ref@odata.bind"] = $"/sprk_eventtype_refs({TaskType:D})" },
    };

    /// <summary>A change of each column of the Action (its type lookup holds <see cref="TaskType"/>, so another one here).</summary>
    private static Dictionary<string, object?> ARealChange(string change) => change == "re-type lookup"
        ? new() { ["sprk_EventType_Ref@odata.bind"] = $"/sprk_eventtype_refs({OtherChild:D})" }
        : Change(change);

    /// <summary>What reading the Action as the person answers: a row, none, or a fault.</summary>
    private void ThePersonReads(string answer) =>
        _asPerson.Setup(q => q.QueryAsync("sprk_events", It.IsAny<string?>(), Caller, It.IsAny<CancellationToken>()))
            .Returns(() => answer switch
            {
                "row" => Task.FromResult<IReadOnlyList<Dictionary<string, JsonElement>>>([new Dictionary<string, JsonElement>()]),
                "none" => Task.FromResult<IReadOnlyList<Dictionary<string, JsonElement>>>([]),
                _ => Task.FromException<IReadOnlyList<Dictionary<string, JsonElement>>>(new TimeoutException("Test: down.")),
            });

    private static async Task<RecordOwnerUnresolvedException?> RefusalOf(Func<Task> write)
    {
        try
        {
            await write();
            return null;
        }
        catch (RecordOwnerUnresolvedException ex)
        {
            return ex;
        }
    }

    private void ShouldBeRefusedForDeadlines(RecordOwnerUnresolvedException? refusal)
    {
        refusal.Should().NotBeNull();
        refusal!.RefusalCode.Should().Be(EngineEventRegardingLock.HasDeadlinesReasonCode);
        refusal.Message.Should().Contain(EngineEventRegardingLock.HasDeadlinesReason).And.NotContain(OldRight.ToString("D"));
        Written.Should().BeFalse();
    }

    // ── A playbook's output mapping ──

    private Task OutputMapping(Dictionary<string, object?> fields, Guid? person = null) =>
        new DataverseUpdateHandler(_writes.Object, App(), new StampWorld().Restamper, new RecordOwnershipResolverDouble(),
                SecureRootFilingGateFixtures.NothingSecure(), _log,
                SecureChildReconcilerFixtures.OverEmptyWorld(), readAsPerson: _asPerson.Object)
            .UpdateAsync(Event, Row, fields, ConcurrencyMode.None, maxRetries: 1, CancellationToken.None, impersonateSystemUserId: person);

    [Theory(DisplayName = "405ag must fire: a playbook's output mapping does not change the right, family or type of an Action with engine rows; nothing is written")]
    [MemberData(nameof(Changes))]
    public async Task OutputMapping_APersonsActionWithEngineRows_IsRefused(string change)
    {
        APersonsAction(withRow: true);

        ShouldBeRefusedForDeadlines(await RefusalOf(() => OutputMapping(ARealChange(change))));
    }

    [Theory(DisplayName = "405ag must not fire: a playbook's output mapping changes an Action without engine rows")]
    [MemberData(nameof(Changes))]
    public async Task OutputMapping_APersonsActionWithoutEngineRows_IsWritten(string change)
    {
        APersonsAction(withRow: false);

        await OutputMapping(ARealChange(change));

        Written.Should().BeTrue();
    }

    [Theory(DisplayName = "405ag must not fire: a playbook's output mapping writes the stored value again on an Action with engine rows")]
    [MemberData(nameof(Changes))]
    public async Task OutputMapping_TheSameValue_IsWritten(string change)
    {
        APersonsAction(withRow: true);

        await OutputMapping(StoredAgain(change));

        Written.Should().BeTrue();
    }

    [Fact(DisplayName = "405ag fail closed: a playbook's output mapping writes nothing when the engine rows cannot be read")]
    public async Task OutputMapping_UnreadableEngineRows_WriteNothing()
    {
        APersonsAction(withRow: true);
        _stored.AnyRowFault = new TimeoutException("Test: down.");

        (await RefusalOf(() => OutputMapping(Change("re-type code"))))!.RefusalCode.Should().Be(EngineEventRegardingLock.CheckUnavailable);
        Written.Should().BeFalse();
    }

    [Theory(DisplayName = "405ag: an output mapping run as a person who cannot read the Action goes to Dataverse, which answers it; one who can is refused; a failed read writes nothing")]
    [InlineData("none", null)]
    [InlineData("row", EngineEventRegardingLock.HasDeadlinesReasonCode)]
    [InlineData("fault", EngineEventRegardingLock.CheckUnavailable)]
    public async Task OutputMapping_ACallerWhoMayNotRead_GetsTheUsualAnswer(string reads, string? code)
    {
        APersonsAction(withRow: true);
        ThePersonReads(reads);

        (await RefusalOf(() => OutputMapping(Change("re-type code"), Caller)))?.RefusalCode.Should().Be(code);
        Written.Should().Be(code is null);
    }

    [Fact(DisplayName = "405ag must fire: a playbook's output mapping does not write the way back")]
    public async Task OutputMapping_TheWayBack_IsRefused()
    {
        APersonsAction(withRow: true, right: Right);

        ShouldBeRefusedForDeadlines(await RefusalOf(() => OutputMapping(StoredAgain("re-file right"))));
    }

    // ── The Update Record node and a confirmed proposal ──

    private Task UpdateRecord(Dictionary<string, object?> fields, Guid? person = null) =>
        new UpdateRecordActionCore(
                _writes.Object,
                new ServiceCollection()
                    .AddSingleton(App())
                    .AddSingleton(new StampWorld().Restamper)
                    .AddSingleton(_asPerson.Object)
                    .AddSingleton<IRecordOwnershipResolver>(new RecordOwnershipResolverDouble())
                    .BuildServiceProvider()
                    .GetRequiredService<IServiceScopeFactory>(),
                _log)
            .UpdateAsync(
                new UpdateRecordActionInput(
                    Event, Row, FieldMappings: null, LegacyFields: fields.ToDictionary(f => f.Key, f => (string?)f.Value), Lookups: null,
                    ImpersonateSystemUserId: person, PayloadSource: person is null ? UpdateRecordPayloadSource.Configuration : UpdateRecordPayloadSource.ConfirmedProposal),
                CancellationToken.None);

    [Theory(DisplayName = "405ag must fire: the Update Record node does not change the right, family or type of an Action with engine rows; nothing is written")]
    [MemberData(nameof(Changes))]
    public async Task UpdateRecord_APersonsActionWithEngineRows_IsRefused(string change)
    {
        APersonsAction(withRow: true);

        ShouldBeRefusedForDeadlines(await RefusalOf(() => UpdateRecord(ARealChange(change))));
    }

    [Theory(DisplayName = "405ag must not fire: the Update Record node changes an Action without engine rows")]
    [MemberData(nameof(Changes))]
    public async Task UpdateRecord_APersonsActionWithoutEngineRows_IsWritten(string change)
    {
        APersonsAction(withRow: false);

        await UpdateRecord(ARealChange(change));

        Written.Should().BeTrue();
    }

    [Theory(DisplayName = "405ag must not fire: the Update Record node writes the stored value again on an Action with engine rows")]
    [MemberData(nameof(Changes))]
    public async Task UpdateRecord_TheSameValue_IsWritten(string change)
    {
        APersonsAction(withRow: true);

        await UpdateRecord(StoredAgain(change));

        Written.Should().BeTrue();
    }

    [Fact(DisplayName = "405ag fail closed: the Update Record node writes nothing when the engine rows cannot be read")]
    public async Task UpdateRecord_UnreadableEngineRows_WriteNothing()
    {
        APersonsAction(withRow: true);
        _stored.AnyRowFault = new TimeoutException("Test: down.");

        (await RefusalOf(() => UpdateRecord(Change("re-type code"))))!.RefusalCode.Should().Be(EngineEventRegardingLock.CheckUnavailable);
        Written.Should().BeFalse();
    }

    [Fact(DisplayName = "405ag must fire: a confirmed proposal, written as its person, is refused on an Action with engine rows")]
    public async Task UpdateRecord_AConfirmedProposal_OnAnActionWithEngineRows_IsRefused()
    {
        APersonsAction(withRow: true);
        ThePersonReads("row");

        ShouldBeRefusedForDeadlines(await RefusalOf(() => UpdateRecord(Change("re-type code"), Caller)));
    }

    [Theory(DisplayName = "405ag: a confirmed proposal of a person who cannot read the Action goes to Dataverse, which answers it; a failed read writes nothing")]
    [InlineData("none", null)]
    [InlineData("fault", EngineEventRegardingLock.CheckUnavailable)]
    public async Task UpdateRecord_ACallerWhoMayNotRead_GetsTheUsualAnswer(string reads, string? code)
    {
        APersonsAction(withRow: true);
        ThePersonReads(reads);

        (await RefusalOf(() => UpdateRecord(Change("re-type code"), Caller)))?.RefusalCode.Should().Be(code);
        Written.Should().Be(code is null);
    }

    [Fact(DisplayName = "405ag must fire: the Update Record node does not write the way back")]
    public async Task UpdateRecord_TheWayBack_IsRefused()
    {
        APersonsAction(withRow: true, right: Right);

        ShouldBeRefusedForDeadlines(await RefusalOf(() => UpdateRecord(StoredAgain("re-file right"))));
    }

    // ── The field-mapping push ──

    private static readonly FieldMappingRuleDto RightRule = new()
    {
        SourceField = "sprk_ipright",
        TargetField = "sprk_regardingipright",
        SourceFieldType = "Lookup",
        TargetFieldType = "Lookup",
    };

    private Task<(int Updated, int Failed, int Skipped, PushFieldMappingsError[] Errors, FieldMappingResultDto[] FieldResults)> PushTo(
        Guid[] children, string code = "US-PAT-OTHER", string reads = "row")
    {
        ThePersonReads(reads);
        return FieldMappingEndpoints.ApplyMappingsToChildRecordsAsync(
            Sprk.Bff.Api.Tests.Domain.Dataverse.FieldMapping.PermissivePushSourceGate.AllowingEveryChild(),
            _writes.Object, new StampWorld().Restamper, [TypeCodeRule], new Dictionary<string, object?> { ["sprk_name"] = code },
            Event, children, Caller, _log, CancellationToken.None,
            appOnlyEntities: App(), callerQuery: _asPerson.Object);
    }

    [Fact(DisplayName = "405ag must fire: the field-mapping push does not re-type an Action with engine rows; its entry says why, in the words a person reads")]
    public async Task Push_APersonsActionWithEngineRows_IsRefused()
    {
        APersonsAction(withRow: true);

        var (updated, failed, _, errors, _) = await PushTo([Row]);

        (updated, failed).Should().Be((0, 1));
        errors.Should().ContainSingle().Which.Should().Match<PushFieldMappingsError>(e =>
            e.ReasonCode == EngineEventRegardingLock.HasDeadlinesReasonCode && e.Error.Contains(EngineEventRegardingLock.HasDeadlinesReason));
        Written.Should().BeFalse();
    }

    [Fact(DisplayName = "405ag must not fire: the field-mapping push re-types an Action without engine rows")]
    public async Task Push_APersonsActionWithoutEngineRows_IsWritten()
    {
        APersonsAction(withRow: false);

        (await PushTo([Row])).Updated.Should().Be(1);
        Written.Should().BeTrue();
    }

    [Fact(DisplayName = "405ag must not fire: the field-mapping push writes the stored type again on an Action with engine rows")]
    public async Task Push_TheSameValue_IsWritten()
    {
        APersonsAction(withRow: true);

        (await PushTo([Row], "US-PAT-OA")).Updated.Should().Be(1);
        Written.Should().BeTrue();
    }

    [Fact(DisplayName = "405ag fail closed: the field-mapping push writes nothing for a child whose engine rows cannot be read")]
    public async Task Push_UnreadableEngineRows_WriteNothing()
    {
        APersonsAction(withRow: true);
        _stored.AnyRowFault = new TimeoutException("Test: down.");

        (await PushTo([Row])).Errors.Should().ContainSingle().Which.ReasonCode.Should().Be(EngineEventRegardingLock.CheckUnavailable);
        Written.Should().BeFalse();
    }

    [Theory(DisplayName = "405ag: the field-mapping push of a caller who cannot read the Action goes to Dataverse, which answers it; a failed read writes nothing")]
    [InlineData("none", null)]
    [InlineData("row", EngineEventRegardingLock.HasDeadlinesReasonCode)]
    [InlineData("fault", EngineEventRegardingLock.CheckUnavailable)]
    public async Task Push_ACallerWhoMayNotRead_GetsTheUsualAnswer(string reads, string? code)
    {
        APersonsAction(withRow: true);

        (await PushTo([Row], reads: reads)).Errors.Select(e => e.ReasonCode).Should().Equal(code is null ? [] : [code]);
        Written.Should().Be(code is null);
    }

    [Fact(DisplayName = "405ag: a refused child does not stop the push: the next child is written")]
    public async Task Push_ARefusedChild_DoesNotStopTheNext()
    {
        APersonsAction(withRow: true);
        _stored.AnAction(OtherChild, OldRight, OldFamily, "US-PAT-OA", TaskType);

        var (updated, failed, _, errors, _) = await PushTo([Row, OtherChild]);

        (updated, failed).Should().Be((1, 1));
        errors.Should().ContainSingle().Which.ReasonCode.Should().Be(EngineEventRegardingLock.HasDeadlinesReasonCode);
        _writes.Invocations.Where(i => i.Method.Name.StartsWith("Update", StringComparison.Ordinal))
            .Should().OnlyContain(i => i.Arguments.Contains(OtherChild) && !i.Arguments.Contains(Row));
    }

    [Fact(DisplayName = "405ag must fire: the field-mapping push does not write the way back")]
    public async Task Push_TheWayBack_IsRefused()
    {
        APersonsAction(withRow: true, right: Right);
        ThePersonReads("row");

        var (updated, _, _, errors, _) = await FieldMappingEndpoints.ApplyMappingsToChildRecordsAsync(
            Sprk.Bff.Api.Tests.Domain.Dataverse.FieldMapping.PermissivePushSourceGate.AllowingEveryChild(),
            _writes.Object, new StampWorld().Restamper, [RightRule],
            new Dictionary<string, object?> { ["sprk_ipright"] = new SourceLookupValue(OldRight, "sprk_ipright", "A right") },
            Event, [Row], Caller, NullLogger.Instance, CancellationToken.None, appOnlyEntities: App(), callerQuery: _asPerson.Object,
            lookupBinds: new Dictionary<FieldMappingRuleDto, LookupBindPlan>
            {
                [RightRule] = new("sprk_RegardingIPRight@odata.bind", $"/sprk_iprights({OldRight:D})", null),
            });

        updated.Should().Be(0);
        errors.Should().ContainSingle().Which.ReasonCode.Should().Be(EngineEventRegardingLock.HasDeadlinesReasonCode);
        Written.Should().BeFalse();
    }

    // ── The re-file core: the browser child routes and the Assistant's update tool ──

    private static DataverseWriteItemMapper.MappedItem ItemOf(string change, bool storedAgain = false) => change switch
    {
        "re-type code" => new($$"""{ "sprk_eventtypecode": "{{(storedAgain ? "US-PAT-OA" : "US-PAT-OTHER")}}" }""", ["sprk_eventtypecode"]),
        "re-type lookup" => ALookup("sprk_eventtype_ref", "sprk_eventtype_ref", "sprk_eventtype_refs", storedAgain ? TaskType : OtherChild),
        "re-file family" => ALookup("sprk_regardingipfamily", "sprk_ipfamily", "sprk_ipfamilies", storedAgain ? OldFamily : Family),
        _ => ALookup("sprk_regardingipright", "sprk_ipright", "sprk_iprights", storedAgain ? OldRight : Right),
    };

    private static DataverseWriteItemMapper.MappedItem ALookup(string column, string table, string set, Guid id) =>
        new($$"""{ "{{column}}@odata.bind": "/{{set}}({{id:D}})" }""", [column])
        {
            Lookups = [new DataverseWriteItemMapper.MappedLookup(column, table, set, id)],
        };

    private readonly List<long?> _patchedOn = [];

    private static DataverseUserResponse Ok(object body) => DataverseUserResponse.Ok(200, JsonSerializer.SerializeToElement(body));

    /// <summary>
    /// The caller's Dataverse: who they are, their rights on the right they name, the Action as they read it, and a PATCH on a row version that
    /// <paramref name="storedVersion"/> decides.
    /// </summary>
    private void TheCaller(int reads = 200, bool appendTo = true, long storedVersion = ActionLockReads.Version)
    {
        _user.Setup(u => u.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync((string path, CancellationToken _) => path switch
        {
            "WhoAmI()" => Ok(new { UserId = Caller }),
            _ when path.Contains("RetrievePrincipalAccess", StringComparison.Ordinal) =>
                Ok(new { AccessRights = appendTo ? "ReadAccess, WriteAccess, AppendToAccess" : "ReadAccess" }),
            _ when path.StartsWith($"sprk_events({Row:D})", StringComparison.Ordinal) =>
                reads == 200 ? Ok(new { }) : DataverseUserResponse.Fail(reads, "test", "The usual answer."),
            _ => DataverseUserResponse.Fail(404, "test", "Not found."),
        });
        _user.Setup(u => u.PatchAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<long>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, string _, long version, CancellationToken _) =>
            {
                _patchedOn.Add(version);
                return version == storedVersion ? DataverseUserResponse.Ok(204, null) : DataverseUserResponse.Fail(412, "test_changed", "Changed.");
            });
        _user.Setup(u => u.PatchAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                _patchedOn.Add(null);
                _duringTheWrite?.Invoke();
                return DataverseUserResponse.Ok(204, null);
            });
        _ownership.Setup(o => o.ReparentAsync(It.IsAny<RecordReparent>(), It.IsAny<Func<CancellationToken, Task>>(), It.IsAny<CancellationToken>()))
            .Returns(async (RecordReparent _, Func<CancellationToken, Task> apply, CancellationToken ct) =>
            {
                await apply(ct);
                return RecordOwnerResolution.Unchanged("Test: the owner stays.");
            });
    }

    private Task<OwnedChildWrite.RefileOutcome> RefileWith(DataverseWriteItemMapper.MappedItem item) =>
        OwnedChildWrite.RefileAsync(
            _user.Object, _ownership.Object, Event, Row, "sprk_events", "sprk_eventid", item, Caller, CancellationToken.None, App(), logger: _log);

    [Theory(DisplayName = "405ag must fire: the re-file core does not change the right, family or type of an Action with engine rows; nothing is written")]
    [MemberData(nameof(Changes))]
    public async Task RefileCore_APersonsActionWithEngineRows_IsRefused(string change)
    {
        APersonsAction(withRow: true);
        TheCaller();

        var outcome = await RefileWith(ItemOf(change));

        outcome.OwnerRefusal!.RefusalCode.Should().Be(EngineEventRegardingLock.HasDeadlinesReasonCode);
        outcome.OwnerRefusal.Reason.Should().Be(EngineEventRegardingLock.HasDeadlinesReason);
        (outcome.Written, outcome.NotARefile).Should().Be((false, false));
        _patchedOn.Should().BeEmpty();
    }

    [Theory(DisplayName = "405ag must not fire: the re-file core changes an Action without engine rows, with the caller's ordinary PATCH")]
    [MemberData(nameof(Changes))]
    public async Task RefileCore_APersonsActionWithoutEngineRows_IsWritten(string change)
    {
        APersonsAction(withRow: false);
        TheCaller();

        var outcome = await RefileWith(ItemOf(change));

        outcome.OwnerRefusal.Should().BeNull();
        ShouldBeWrittenOnNoVersion(outcome, change);
    }

    [Theory(DisplayName = "405ag must not fire: the re-file core writes the stored value again on an Action with engine rows, on no row version")]
    [MemberData(nameof(Changes))]
    public async Task RefileCore_TheSameValue_IsWritten(string change)
    {
        APersonsAction(withRow: true);
        TheCaller();

        var outcome = await RefileWith(ItemOf(change, storedAgain: true));

        outcome.OwnerRefusal.Should().BeNull();
        ShouldBeWrittenOnNoVersion(outcome, change);
    }

    private void ShouldBeWrittenOnNoVersion(OwnedChildWrite.RefileOutcome outcome, string change)
    {
        if (change.StartsWith("re-type", StringComparison.Ordinal))
        {
            outcome.NotARefile.Should().BeTrue("a type files the event nowhere, so the caller's own PATCH follows");
            return;
        }

        outcome.Written.Should().BeTrue();
        _patchedOn.Should().Equal(new long?[] { null });
    }

    [Fact(DisplayName = "405ag fail closed: the re-file core writes nothing when the engine rows cannot be read")]
    public async Task RefileCore_UnreadableEngineRows_WriteNothing()
    {
        APersonsAction(withRow: true);
        TheCaller();
        _stored.AnyRowFault = new TimeoutException("Test: down.");

        (await RefileWith(ItemOf("re-type code"))).OwnerRefusal!.RefusalCode.Should().Be(EngineEventRegardingLock.CheckUnavailable);
        _patchedOn.Should().BeEmpty();
    }

    [Theory(DisplayName = "405ag: a caller who cannot read the Action gets the same answer from the re-file core as for an Action without engine rows")]
    [InlineData("re-file right", 404)]
    [InlineData("re-file right", 403)]
    [InlineData("re-type code", 404)]
    [InlineData("re-type code", 403)]
    public async Task RefileCore_ACallerWhoMayNotRead_GetsTheUsualAnswer(string change, int reads)
    {
        TheCaller(reads);
        APersonsAction(withRow: false);
        var usual = await RefileWith(ItemOf(change));
        _stored.AnEngineRow(Row, OldRight);

        var outcome = await RefileWith(ItemOf(change));

        outcome.OwnerRefusal.Should().BeNull();
        (outcome.NotARefile, outcome.ClientFailure?.StatusCode, outcome.Denied).Should().Be((usual.NotARefile, usual.ClientFailure?.StatusCode, usual.Denied));
        _patchedOn.Should().BeEmpty();
    }

    [Fact(DisplayName = "405ag fail closed: the re-file core writes nothing when the caller's own read of the Action gives no answer")]
    public async Task RefileCore_ACallersReadThatFails_WritesNothing()
    {
        APersonsAction(withRow: true);
        TheCaller(reads: 503);

        (await RefileWith(ItemOf("re-type code"))).OwnerRefusal!.RefusalCode.Should().Be(EngineEventRegardingLock.CheckUnavailable);
        _patchedOn.Should().BeEmpty();
    }

    [Fact(DisplayName = "405ag: the answer the caller got before the lock's own stands, so an access that changes in between writes nothing")]
    public async Task RefileCore_TheCallersAnswer_IsNotAskedAgain()
    {
        APersonsAction(withRow: true);
        TheCaller();
        var reads = 0;
        _user.Setup(u => u.GetAsync(It.Is<string>(p => p.StartsWith($"sprk_events({Row:D})", StringComparison.Ordinal)), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => ++reads == 1 ? DataverseUserResponse.Fail(404, "test", "The usual answer.") : Ok(new { }));

        var outcome = await RefileWith(ItemOf("re-file right"));

        (outcome.Written, outcome.ClientFailure?.StatusCode).Should().Be((false, 404));
        _patchedOn.Should().BeEmpty();
    }

    [Fact(DisplayName = "405ag fail closed: a column the item names without a value counts as a change")]
    public async Task RefileCore_AColumnWithoutAValue_IsRefused()
    {
        APersonsAction(withRow: true);
        TheCaller();

        (await RefileWith(new("{}", ["sprk_eventtypecode"]))).OwnerRefusal!.RefusalCode.Should().Be(EngineEventRegardingLock.HasDeadlinesReasonCode);
    }

    [Theory(DisplayName = "405ag: a caller who may not file under the right gets the usual answer, for the right the rows are sealed to and for another one")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RefileCore_AWrongAccessToTheRight_GetsTheUsualAnswer(bool wayBack)
    {
        APersonsAction(withRow: true, right: wayBack ? Right : OldRight);
        TheCaller(appendTo: false);

        var outcome = await RefileWith(ItemOf("re-file right", storedAgain: wayBack));

        outcome.OwnerRefusal.Should().BeNull();
        outcome.Denied.Should().Be("You do not have permission to file this record under the sprk_ipright it names.");
        outcome.ParentUnavailable.Should().BeTrue();
        _patchedOn.Should().BeEmpty();
    }

    [Fact(DisplayName = "405ag must not fire: the re-file core writes the way back, as the caller and on the row version the lock read")]
    public async Task RefileCore_TheWayBack_IsWrittenOnTheVersionRead()
    {
        APersonsAction(withRow: true, right: Right);
        TheCaller();

        var outcome = await RefileWith(ItemOf("re-file right", storedAgain: true));

        outcome.OwnerRefusal.Should().BeNull();
        outcome.Written.Should().BeTrue();
        _patchedOn.Should().Equal(ActionLockReads.Version);
    }

    [Fact(DisplayName = "405ag fail closed: the Action changed after the lock read it: the way back writes nothing and is try again")]
    public async Task RefileCore_AnActionChangedSinceTheRead_WritesNothing()
    {
        APersonsAction(withRow: true, right: Right);
        TheCaller(storedVersion: ActionLockReads.Version + 1);

        var outcome = await RefileWith(ItemOf("re-file right", storedAgain: true));

        (outcome.Written, outcome.OwnerRefusal?.RefusalCode).Should().Be((false, EngineEventRegardingLock.CheckUnavailable));
        _patchedOn.Should().Equal([ActionLockReads.Version], "one attempt, on the version read, and no other");
    }
}
