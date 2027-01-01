using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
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
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Signals.Actions;
using Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.DataMutation.Rules;

/// <summary>
/// spaarke-rules-engine-r1 task 405b (uac-r2 ruling 2026-12-22, on #4428): <see cref="RenewalTaskCloseGuard"/> on every generic update writer that can carry an
/// event's status. Per writer: a renewal due or grace Task set to Completed is refused with <c>rules.close.use_closure_route</c> and nothing is
/// written; another status of it, another engine Task and a person's event are written as before; a person who cannot read the Task gets
/// Dataverse's own answer; a failed check writes nothing. #4428: the same for an engine Task whose type records an Action when it is completed, in the release in force.
/// The complete route, the MCP tool and the External PATCH have their own suites.
/// </summary>
public sealed class RenewalTaskCloseGuardPathTests
{
    private const string Event = EngineEventColumns.Table;
    private static readonly Guid Row = Guid.Parse("40500000-0000-4000-8000-0000000e0e01");
    private static readonly Guid Person = Guid.Parse("40500000-0000-4000-8000-0000000e0eca");

    private readonly Mock<IFieldMappingDataverseService> _writes = new();
    private readonly Mock<IImpersonatedCommunicationQuery> _asPerson = new();
    private readonly Mock<IDataverseUserClient> _user = new();
    private readonly RenewalStampReads _stamps = new();

    private bool Written => _writes.Invocations.Any(i => i.Method.Name.StartsWith("Update", StringComparison.Ordinal));

    private IGenericEntityService App()
    {
        var app = new Mock<IGenericEntityService>();
        app.Setup(a => a.RetrieveAsync(Event, Row, It.IsAny<string[]>(), It.IsAny<CancellationToken>())).ReturnsAsync(new Entity(Event, Row));
        app.Setup(a => a.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>())).ReturnsAsync(new EntityCollection());
        app.Setup(a => a.GetEntitySetNameAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string table, CancellationToken _) => EntitySetNameFixtures.SetOf(table));
        _stamps.On(app);
        return app.Object;
    }

    /// <summary>What reading the Task as the person answers: a row, none (they cannot read it), or a fault.</summary>
    private void ThePersonReads(string answer) =>
        _asPerson.Setup(q => q.QueryAsync("sprk_events", It.IsAny<string?>(), Person, It.IsAny<CancellationToken>()))
            .Returns(() => answer switch
            {
                "row" => Task.FromResult<IReadOnlyList<Dictionary<string, JsonElement>>>([new Dictionary<string, JsonElement>()]),
                "none" => Task.FromResult<IReadOnlyList<Dictionary<string, JsonElement>>>([]),
                _ => Task.FromException<IReadOnlyList<Dictionary<string, JsonElement>>>(new TimeoutException("down")),
            });

    /// <summary>Each write: the stored Task's member key (null: a person's event), the status written, and whether it is refused.</summary>
    public static TheoryData<string?, int, bool> Writes() => new()
    {
        { RenewalStampReads.RenewalDue, EventStatusCode.Completed, true },
        { RenewalStampReads.RenewalGrace, EventStatusCode.Completed, true },
        { RenewalStampReads.RenewalDue, EventStatusCode.OnHold, false },
        { RenewalStampReads.RenewalInstruction, EventStatusCode.Completed, false },
        { RenewalStampReads.BlockMember, EventStatusCode.Completed, false },
        { null, EventStatusCode.Completed, false },
    };

    private void Stored(string? member)
    {
        if (member is not null)
            _stamps.MemberKeys[Row] = member;
    }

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

    private void Judge(RecordOwnerUnresolvedException? refusal, bool refused)
    {
        refusal?.RefusalCode.Should().Be(RenewalTaskCloseGuard.UseClosureRouteCode);
        refusal?.Message.Should().NotContain(Row.ToString("D"));
        (refusal is not null).Should().Be(refused);
        Written.Should().Be(!refused);
    }

    // ── A playbook's output mapping: DataverseUpdateHandler ──

    private Task OutputMapping(object? status, Guid? person = null) =>
        new DataverseUpdateHandler(_writes.Object, App(), new StampWorld().Restamper, new RecordOwnershipResolverDouble(),
                SecureRootFilingGateFixtures.NothingSecure(), NullLogger<DataverseUpdateHandler>.Instance,
                SecureChildReconcilerFixtures.OverEmptyWorld(), readAsPerson: _asPerson.Object, renewals: _stamps.Renewals, releases: _stamps.Releases)
            .UpdateAsync(Event, Row, new Dictionary<string, object?> { ["statuscode"] = status }, ConcurrencyMode.None, maxRetries: 1, CancellationToken.None,
                impersonateSystemUserId: person);

    [Theory(DisplayName = "405b: a playbook's output mapping cannot complete a renewal due or grace Task; anything else is written")]
    [MemberData(nameof(Writes))]
    public async Task OutputMapping_Rows(string? member, int status, bool refused)
    {
        Stored(member);

        Judge(await RefusalOf(() => OutputMapping(status)), refused);
    }

    [Theory(DisplayName = "405b: an output mapping run as a person: a readable renewal Task is refused; one they cannot read goes to Dataverse as before; a failed read writes nothing")]
    [InlineData("row", RenewalTaskCloseGuard.UseClosureRouteCode)]
    [InlineData("none", null)]
    [InlineData("fault", RenewalTaskCloseGuard.CheckUnavailableCode)]
    public async Task OutputMapping_AsAPerson(string reads, string? code)
    {
        Stored(RenewalStampReads.RenewalDue);
        ThePersonReads(reads);

        (await RefusalOf(() => OutputMapping(EventStatusCode.Completed, Person)))?.RefusalCode.Should().Be(code);

        Written.Should().Be(code is null);
    }

    [Fact(DisplayName = "405b fail closed: an output mapping whose stamp read faults writes nothing; a write that completes no event reads no stamp")]
    public async Task OutputMapping_AFault_WritesNothing()
    {
        await OutputMapping(EventStatusCode.OnHold);
        _stamps.Asked.Should().BeEmpty();
        _writes.Invocations.Clear();
        _stamps.Fault = new TimeoutException("down");

        (await RefusalOf(() => OutputMapping(EventStatusCode.Completed)))!.RefusalCode.Should().Be(RenewalTaskCloseGuard.CheckUnavailableCode);

        Written.Should().BeFalse();
    }

    // ── The Update Record node and the action seam: UpdateRecordActionCore ──

    private Task UpdateRecord(int status, Guid? person = null) =>
        new UpdateRecordActionCore(
                _writes.Object,
                new ServiceCollection()
                    .AddSingleton(App())
                    .AddSingleton(new StampWorld().Restamper)
                    .AddSingleton(_asPerson.Object)
                    .AddSingleton(_stamps.Renewals)
                    .AddSingleton(_stamps.Releases)
                    .AddSingleton<IRecordOwnershipResolver>(new RecordOwnershipResolverDouble())
                    .BuildServiceProvider()
                    .GetRequiredService<IServiceScopeFactory>(),
                NullLogger.Instance)
            .UpdateAsync(
                new UpdateRecordActionInput(Event, Row, FieldMappings: null,
                    LegacyFields: new Dictionary<string, string?> { ["statuscode"] = status.ToString(System.Globalization.CultureInfo.InvariantCulture) },
                    Lookups: null, ImpersonateSystemUserId: person,
                    PayloadSource: person is null ? UpdateRecordPayloadSource.Configuration : UpdateRecordPayloadSource.ConfirmedProposal),
                CancellationToken.None);

    [Theory(DisplayName = "405b: the Update Record node cannot complete a renewal due or grace Task; anything else is written")]
    [MemberData(nameof(Writes))]
    public async Task UpdateRecord_Rows(string? member, int status, bool refused)
    {
        Stored(member);

        Judge(await RefusalOf(() => UpdateRecord(status)), refused);
    }

    [Theory(DisplayName = "405b: a confirmed proposal written as its person: a readable renewal Task is refused; one they cannot read goes to Dataverse as before; a failed read writes nothing")]
    [InlineData("row", RenewalTaskCloseGuard.UseClosureRouteCode)]
    [InlineData("none", null)]
    [InlineData("fault", RenewalTaskCloseGuard.CheckUnavailableCode)]
    public async Task UpdateRecord_AsAPerson(string reads, string? code)
    {
        Stored(RenewalStampReads.RenewalDue);
        ThePersonReads(reads);

        (await RefusalOf(() => UpdateRecord(EventStatusCode.Completed, Person)))?.RefusalCode.Should().Be(code);

        Written.Should().Be(code is null);
    }

    // ── The field-mapping push ──

    [Theory(DisplayName = "405b: the field-mapping push cannot complete a renewal due or grace Task; that child is reported, anything else is written")]
    [MemberData(nameof(Writes))]
    public async Task Push_Rows(string? member, int status, bool refused)
    {
        Stored(member);

        var (updated, failed, codes) = await Push(status);

        (updated, failed).Should().Be(refused ? (0, 1) : (1, 0));
        codes.Should().Equal(refused ? [RenewalTaskCloseGuard.UseClosureRouteCode] : []);
        Written.Should().Be(!refused);
    }

    private async Task<(int Updated, int Failed, IReadOnlyList<string?> Codes)> Push(int status)
    {
        var (updated, failed, errors) = await PushErrorsAsync(status);
        return (updated, failed, errors.Select(e => e.ReasonCode).ToList());
    }

    private async Task<(int Updated, int Failed, IReadOnlyList<PushFieldMappingsError> Errors)> PushErrorsAsync(int status)
    {
        var (updated, failed, _, errors, _) = await FieldMappingEndpoints.ApplyMappingsToChildRecordsAsync(
            Sprk.Bff.Api.Tests.Domain.Dataverse.FieldMapping.PermissivePushSourceGate.AllowingEveryChild(),
            _writes.Object, new StampWorld().Restamper,
            [new FieldMappingRuleDto { SourceField = "statuscode", TargetField = "statuscode", SourceFieldType = "OptionSet", TargetFieldType = "OptionSet" }],
            new Dictionary<string, object?> { ["statuscode"] = status },
            Event, new[] { Row }, Person, NullLogger.Instance, CancellationToken.None, appOnlyEntities: App(), renewals: _stamps.Renewals, releases: _stamps.Releases);
        return (updated, failed, errors.ToList());
    }

    // ── The re-file core: the browser child routes and the Assistant's update tool ──

    private Task<OwnedChildWrite.RefileOutcome> Refile(string body, IGenericEntityService? app) =>
        OwnedChildWrite.RefileAsync(_user.Object, Mock.Of<IRecordOwnershipResolver>(), Event, Row, "sprk_events", "sprk_eventid",
            new DataverseWriteItemMapper.MappedItem(body, ["statuscode"]), Person, CancellationToken.None, app, logger: NullLogger.Instance, renewals: _stamps.Renewals, releases: _stamps.Releases);

    private void TheCallerReads(int status) =>
        _user.Setup(u => u.GetAsync(It.Is<string>(p => p.StartsWith($"sprk_events({Row:D})", StringComparison.Ordinal)), It.IsAny<CancellationToken>()))
            .ReturnsAsync(status == 200 ? DataverseUserResponse.Ok(200, JsonDocument.Parse("{}").RootElement.Clone()) : DataverseUserResponse.Fail(status, "test", "test"));

    [Theory(DisplayName = "405b: the re-file core (child routes, the Assistant's update tool) cannot complete a renewal due or grace Task; anything else goes on to the caller's own PATCH")]
    [MemberData(nameof(Writes))]
    public async Task RefileCore_Rows(string? member, int status, bool refused)
    {
        Stored(member);
        TheCallerReads(200);

        var outcome = await Refile($$"""{ "statuscode": {{status}} }""", App());

        outcome.OwnerRefusal?.RefusalCode.Should().Be(RenewalTaskCloseGuard.UseClosureRouteCode);
        (outcome.OwnerRefusal is not null).Should().Be(refused);
        outcome.NotARefile.Should().Be(!refused, "an unrefused status change is the caller's own PATCH");
        outcome.Written.Should().BeFalse();
    }

    [Theory(DisplayName = "405b: the re-file core lets a renewal Task the caller cannot read go on to their own PATCH, so Dataverse answers it as before; a failed read refuses")]
    [InlineData(404, null)]
    [InlineData(403, null)]
    [InlineData(503, RenewalTaskCloseGuard.CheckUnavailableCode)]
    public async Task RefileCore_AnUnreadableTask(int read, string? code)
    {
        Stored(RenewalStampReads.RenewalDue);
        TheCallerReads(read);

        var outcome = await Refile($$"""{ "statuscode": {{EventStatusCode.Completed}} }""", App());

        outcome.OwnerRefusal?.RefusalCode.Should().Be(code);
        outcome.NotARefile.Should().Be(code is null);
    }

    [Fact(DisplayName = "405b fail closed: the re-file core with no app-only reader refuses a completion")]
    public async Task RefileCore_NoReader_Refuses() =>
        (await Refile($$"""{ "statuscode": {{EventStatusCode.Completed}} }""", app: null)).OwnerRefusal!.RefusalCode
            .Should().Be(RenewalTaskCloseGuard.CheckUnavailableCode);

    [Theory(DisplayName = "405b: the child-record update core hands the host's own switch to the check: on, a renewal Task set to Completed is refused; off, it is the caller's own PATCH")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ChildRecordUpdate_FollowsTheHostsSwitch(bool renewalsOn)
    {
        Stored(RenewalStampReads.RenewalDue);
        _stamps.RenewalsOn = renewalsOn;

        var (status, patched) = await UpdateChildAsync();

        (status, patched).Should().Be(renewalsOn ? (409, false) : (204, true));
        _stamps.Asked.Should().ContainSingle();
    }

    [Theory(DisplayName = "#4428: the child-record update core hands the host's own release in force to the check: a Task whose type records an Action is refused, one whose type records none is the caller's own PATCH")]
    [InlineData(RenewalStampReads.RecordsAnAction, true)]
    [InlineData(RenewalStampReads.RecordsNothing, false)]
    public async Task ChildRecordUpdate_FollowsTheHostsRelease(string type, bool refused)
    {
        AnOrdinaryTask(type);

        var (status, patched) = await UpdateChildAsync();

        (status, patched).Should().Be(refused ? (409, false) : (204, true));
        _stamps.ReleaseReads.Should().Be(1);
    }

    /// <summary>A child route's update of the event to Completed: its status, and whether the caller's own PATCH was sent.</summary>
    private async Task<(int Status, bool Patched)> UpdateChildAsync()
    {
        _user.Setup(u => u.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string path, CancellationToken _) => Ok(path.StartsWith("EntityDefinitions(LogicalName='sprk_event')?", StringComparison.Ordinal)
                ? """{ "EntitySetName": "sprk_events", "PrimaryIdAttribute": "sprk_eventid" }"""
                : """{ "value": [] }"""));
        _user.Setup(u => u.PatchAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(Ok("{}"));
        var http = new DefaultHttpContext
        {
            RequestServices = new ServiceCollection()
                .AddLogging()
                .AddSingleton(_user.Object)
                .AddSingleton(Mock.Of<IRecordOwnershipResolver>())
                .AddSingleton(new StampWorld().Restamper)
                .AddSingleton(SecureChildReconcilerFixtures.OverEmptyWorld())
                .AddSingleton(App())
                .AddSingleton(_stamps.Renewals)
                .AddSingleton(_stamps.Releases)
                .BuildServiceProvider(),
        };

        var reply = await new DecisionRouteCores().UpdateChildAsync(
            http, Event, Row, JsonSerializer.SerializeToElement(new { statuscode = EventStatusCode.Completed }), CancellationToken.None);

        return (reply.Status, _user.Invocations.Any(i => i.Method.Name == nameof(IDataverseUserClient.PatchAsync) && ((string)i.Arguments[0]).StartsWith($"sprk_events({Row:D})", StringComparison.Ordinal)));

        static DataverseUserResponse Ok(string json) => DataverseUserResponse.Ok(200, JsonDocument.Parse(json).RootElement.Clone());
    }

    // ── The switch (uac-r2, 2026-12-22) ──

    [Theory(DisplayName = "405b switch off: every generic writer completes a renewal due or grace Task as before; its stamps are read once, for whether it is a notice on a right (task 405d)")]
    [InlineData("output mapping", RenewalStampReads.RenewalDue)]
    [InlineData("output mapping", RenewalStampReads.RenewalGrace)]
    [InlineData("update record", RenewalStampReads.RenewalDue)]
    [InlineData("update record", RenewalStampReads.RenewalGrace)]
    [InlineData("push", RenewalStampReads.RenewalDue)]
    [InlineData("push", RenewalStampReads.RenewalGrace)]
    [InlineData("re-file core", RenewalStampReads.RenewalDue)]
    [InlineData("re-file core", RenewalStampReads.RenewalGrace)]
    public async Task SwitchOff_CompletesAsBefore(string writer, string member)
    {
        Stored(member);
        TheCallerReads(200);
        _stamps.RenewalsOn = false;

        switch (writer)
        {
            case "output mapping": await OutputMapping(EventStatusCode.Completed); break;
            case "update record": await UpdateRecord(EventStatusCode.Completed); break;
            case "push": (await Push(EventStatusCode.Completed)).Updated.Should().Be(1); break;
            default:
                var outcome = await Refile($$"""{ "statuscode": {{EventStatusCode.Completed}} }""", App());
                (outcome.OwnerRefusal, outcome.NotARefile).Should().Be((null, true), "the change goes on to the caller's own PATCH");
                break;
        }

        if (writer != "re-file core")
            Written.Should().BeTrue();
        _stamps.Asked.Should().ContainSingle();
    }

    [Fact(DisplayName = "405b: a path that was given no switch checks as if renewals were on")]
    public async Task NoSwitch_Checks()
    {
        Stored(RenewalStampReads.RenewalDue);

        (await RenewalTaskCloseGuard.RefuseCompletionAsync(App(), renewals: null, _stamps.Releases, Row, NullLogger.Instance, CancellationToken.None))!
            .RefusalCode.Should().Be(RenewalTaskCloseGuard.UseClosureRouteCode);
    }

    [Fact(DisplayName = "405b: the refusal says where the Task is completed")]
    public async Task TheRefusal_SaysWhere()
    {
        Stored(RenewalStampReads.RenewalDue);

        (await RefusalOf(() => OutputMapping(EventStatusCode.Completed)))!.Message.Should().Contain("docket task list").And.Contain("Close");
    }

    [Theory(DisplayName = "405b must-fire (uac-r2, 2026-12-23): a renewal Task whose Action was deleted is never sent to the docket task list, which refuses it too: every writer says that it can't be closed any more and who can delete it, under the same code; nothing is written")]
    [InlineData("output mapping")]
    [InlineData("update record")]
    [InlineData("push")]
    [InlineData("re-file core")]
    public async Task ATaskWhoseActionIsGone_IsNotSentOn(string writer)
    {
        Stored(RenewalStampReads.RenewalGrace);
        _stamps.ActionGone.Add(Row);
        TheCallerReads(200);

        var (code, text) = writer switch
        {
            "output mapping" => Of(await RefusalOf(() => OutputMapping(EventStatusCode.Completed))),
            "update record" => Of(await RefusalOf(() => UpdateRecord(EventStatusCode.Completed))),
            "push" => await PushedAsync(),
            _ => await RefiledAsync(),
        };

        code.Should().Be(RenewalTaskCloseGuard.UseClosureRouteCode);
        text.Should().Contain("no longer names the Action it came from (deleted or removed)").And.Contain("can't be closed any more")
            .And.Contain("someone who may delete records can delete it").And.NotContain("docket task list");
        Written.Should().BeFalse();

        static (string?, string?) Of(RecordOwnerUnresolvedException? refusal) => (refusal?.RefusalCode, refusal?.Message);
        async Task<(string?, string?)> RefiledAsync() =>
            (await Refile($$"""{ "statuscode": {{EventStatusCode.Completed}} }""", App())).OwnerRefusal is { } refusal ? (refusal.RefusalCode, refusal.Reason) : default;
        async Task<(string?, string?)> PushedAsync() => (await PushErrorsAsync(EventStatusCode.Completed)).Errors.Select(e => (e.ReasonCode, e.Error)).Single();
    }

    // ── The HTTP answer of a writer's refusal ──

    [Theory(DisplayName = "405b: a refused completion is 409 and a failed check 503, each with its code and a title that is not about an owner; the failed check's title speaks of a Task of any kind")]
    [InlineData(RenewalTaskCloseGuard.UseClosureRouteCode, 409, "Renewal task")]
    [InlineData(RenewalTaskCloseGuard.CheckUnavailableCode, 503, "Task check unavailable")]
    public void HttpAnswer(string code, int status, string title)
    {
        var problem = Sprk.Bff.Api.Infrastructure.Errors.ProblemDetailsHelper.RecordOwnerRefused(code, "a reason", "event")
            .Should().BeOfType<Microsoft.AspNetCore.Http.HttpResults.ProblemHttpResult>().Subject.ProblemDetails;

        problem.Status.Should().Be(status);
        problem.Title.Should().Be(title);
        problem.Extensions.Values.Should().Contain(code);
    }

    // ── A notice on a right (task 405d) ──

    private const string NoticeMember = "notice:sample-a:s1";

    private Task<RecordOwnerResolution?> RefuseAsync(bool? renewalsOn)
    {
        if (renewalsOn is { } on)
            _stamps.RenewalsOn = on;
        return RenewalTaskCloseGuard.RefuseCompletionAsync(App(), renewalsOn is null ? null : _stamps.Renewals, _stamps.Releases, Row, NullLogger.Instance, CancellationToken.None);
    }

    [Theory(DisplayName = "405d must-fire: a notice on a right is completed on the closure route only, in both positions of the renewal switch, with a code, title and words of its own that do not speak of a renewal")]
    [InlineData(true)]
    [InlineData(false)]
    [InlineData(null)]
    public async Task ANotice_IsRefused(bool? renewalsOn)
    {
        Stored(NoticeMember);

        var refusal = (await RefuseAsync(renewalsOn))!;

        refusal.RefusalCode.Should().Be("rules.close.use_closure_route.notice");
        refusal.Reason.Should().Contain("docket task list").And.Contain("Close").And.NotContainEquivalentOf("renewal");
        var problem = Sprk.Bff.Api.Infrastructure.Errors.ProblemDetailsHelper.RecordOwnerRefused(refusal.RefusalCode, refusal.Reason, "event")
            .Should().BeOfType<Microsoft.AspNetCore.Http.HttpResults.ProblemHttpResult>().Subject.ProblemDetails;
        (problem.Status, problem.Title).Should().Be((409, "Task closed in the docket"));
        _stamps.ReleaseReads.Should().Be(0, "its kind says how it is closed, never a release");
    }

    [Fact(DisplayName = "405ad must-fire: the correction Task of a renewal closed by mistake is refused with the list that production has, in both positions of the switch")]
    public async Task TheCorrectionTask_IsRefused()
    {
        Stored(RightNotice.MemberKeyOf(RightNoticeKinds.ClosedByMistake, Guid.NewGuid().ToString("D"))!);

        foreach (var on in new[] { true, false })
            (await RefuseAsync(on))!.RefusalCode.Should().Be(RenewalTaskCloseGuard.UseClosureRouteNoticeCode);
    }

    [Fact(DisplayName = "405d must-fire: a notice of a kind that is not in the list is refused too")]
    public async Task ANoticeOfAnotherKind_IsRefused()
    {
        Stored("notice:sample-z:s1");

        (await RefuseAsync(false))!.RefusalCode.Should().Be(RenewalTaskCloseGuard.UseClosureRouteNoticeCode);
    }

    [Fact(DisplayName = "405d must-fire: a notice whose Action was deleted is never sent to the docket task list, which refuses it too")]
    public async Task ANoticeWhoseActionIsGone_IsNotSentOn()
    {
        Stored(NoticeMember);
        _stamps.ActionGone.Add(Row);

        var refusal = (await RefuseAsync(false))!;

        RenewalTaskCloseGuard.ActionIsGone(refusal).Should().BeTrue();
        refusal.Reason.Should().Contain("can't be closed any more").And.NotContain("docket task list").And.NotContainEquivalentOf("renewal");
    }

    [Theory(DisplayName = "405d must-not-fire: with the switch off, a renewal due or grace Task, another engine Task and a person's event are completed as before, with one read of the event")]
    [InlineData(RenewalStampReads.RenewalDue)]
    [InlineData(RenewalStampReads.RenewalGrace)]
    [InlineData(RenewalStampReads.BlockMember)]
    [InlineData(null)]
    public async Task SwitchOff_EveryOtherTask_IsCompletedAsBefore(string? member)
    {
        Stored(member);

        (await RefuseAsync(false)).Should().BeNull();
        _stamps.Asked.Should().ContainSingle();
    }

    [Fact(DisplayName = "405d fail closed: with the switch off, a stamp read that faults refuses the completion")]
    public async Task SwitchOff_AFault_Refuses()
    {
        _stamps.Fault = new TimeoutException("down");

        (await RefuseAsync(false))!.RefusalCode.Should().Be(RenewalTaskCloseGuard.CheckUnavailableCode);
    }

    [Fact(DisplayName = "405d: with the switch on, every generic writer refuses a notice under its own code and writes nothing")]
    public async Task EveryWriter_RefusesANotice()
    {
        Stored(NoticeMember);
        TheCallerReads(200);

        (await RefusalOf(() => OutputMapping(EventStatusCode.Completed)))!.RefusalCode.Should().Be(RenewalTaskCloseGuard.UseClosureRouteNoticeCode);
        (await RefusalOf(() => UpdateRecord(EventStatusCode.Completed)))!.RefusalCode.Should().Be(RenewalTaskCloseGuard.UseClosureRouteNoticeCode);
        (await Push(EventStatusCode.Completed)).Codes.Should().Equal(RenewalTaskCloseGuard.UseClosureRouteNoticeCode);
        (await Refile($$"""{ "statuscode": {{EventStatusCode.Completed}} }""", App())).OwnerRefusal!.RefusalCode.Should().Be(RenewalTaskCloseGuard.UseClosureRouteNoticeCode);

        Written.Should().BeFalse();
    }

    // ── Any other engine Task, by what its type records in the release in force (#4428) ──

    private const string CloseWords = "this task is completed in the docket task list with Close, so that its next steps are started";

    private static readonly string[] Writers = ["output mapping", "update record", "push", "re-file core"];

    /// <summary>An engine Task that is neither a renewal due or grace Task nor a notice, of <paramref name="type"/> (null: of none).</summary>
    private void AnOrdinaryTask(string? type, string member = RenewalStampReads.BlockMember)
    {
        Stored(member);
        _stamps.TypeCodes[Row] = type;
    }

    /// <summary>The Task set to Completed by <paramref name="writer"/>: the refusal's code and words, or none when it was written (the re-file core: left to the caller's own PATCH).</summary>
    private async Task<(string? Code, string? Text)> CompleteBy(string writer)
    {
        switch (writer)
        {
            case "output mapping": return Of(await RefusalOf(() => OutputMapping(EventStatusCode.Completed)));
            case "update record": return Of(await RefusalOf(() => UpdateRecord(EventStatusCode.Completed)));
            case "push": return (await PushErrorsAsync(EventStatusCode.Completed)).Errors.Select(e => (e.ReasonCode, (string?)e.Error)).SingleOrDefault();
            default:
                TheCallerReads(200);
                return (await Refile($$"""{ "statuscode": {{EventStatusCode.Completed}} }""", App())).OwnerRefusal is { } refusal ? (refusal.RefusalCode, refusal.Reason) : default;
        }

        static (string?, string?) Of(RecordOwnerUnresolvedException? refusal) => (refusal?.RefusalCode, refusal?.Message);
    }

    public static TheoryData<string, bool> WritersAndSwitch()
    {
        var data = new TheoryData<string, bool>();
        foreach (var writer in Writers)
        {
            data.Add(writer, true);
            data.Add(writer, false);
        }

        return data;
    }

    [Theory(DisplayName = "#4428 must-fire: an engine Task whose type records an Action when it is completed is completed on the closure route only, in both positions of the renewals switch: every writer says where, names neither the Action nor the type, and writes nothing")]
    [MemberData(nameof(WritersAndSwitch))]
    public async Task ATaskWhoseTypeRecordsAnAction_IsRefused(string writer, bool renewalsOn)
    {
        AnOrdinaryTask(RenewalStampReads.RecordsAnAction);
        _stamps.RenewalsOn = renewalsOn;

        var (code, text) = await CompleteBy(writer);

        code.Should().Be(RenewalTaskCloseGuard.UseClosureRouteCode);
        text.Should().Contain(CloseWords).And.NotContain(RenewalStampReads.TheAction).And.NotContain(RenewalStampReads.RecordsAnAction).And.NotContainEquivalentOf("renewal")
            .And.NotContainEquivalentOf("release").And.NotContain(RenewalStampReads.TheReleaseId).And.NotContain(Row.ToString("D"));
        Written.Should().BeFalse();
    }

    [Theory(DisplayName = "#4428 must-not-fire: an engine Task whose type records nothing when it is completed is completed as before by every writer, with one read of the release in force")]
    [MemberData(nameof(WritersAndSwitch))]
    public async Task ATaskWhoseTypeRecordsNothing_IsCompleted(string writer, bool renewalsOn)
    {
        AnOrdinaryTask(RenewalStampReads.RecordsNothing);
        _stamps.RenewalsOn = renewalsOn;

        (await CompleteBy(writer)).Should().Be(default((string?, string?)));

        if (writer != "re-file core")
            Written.Should().BeTrue();
        _stamps.ReleaseReads.Should().Be(1);
    }

    [Theory(DisplayName = "#4428: what the release in force says decides: the outcome asked is Completed, a type the release does not know records nothing, and a renewal instruction Task is judged like any other Task")]
    [InlineData(RenewalStampReads.RecordsAnAction, RenewalStampReads.BlockMember, true)]
    [InlineData(RenewalStampReads.RecordsAnAction, RenewalStampReads.RenewalInstruction, true)]
    [InlineData(RenewalStampReads.RecordsNothing, RenewalStampReads.RenewalInstruction, false)]
    [InlineData(RenewalStampReads.RecordsOnlyWhenAbandoned, RenewalStampReads.BlockMember, false)]
    [InlineData("PAT.UNKNOWN.TEST", RenewalStampReads.BlockMember, false)]
    public async Task TheReleaseDecides(string type, string member, bool refused)
    {
        AnOrdinaryTask(type, member);

        (await RefuseAsync(false))?.RefusalCode.Should().Be(RenewalTaskCloseGuard.UseClosureRouteCode);
        ((await RefuseAsync(false)) is not null).Should().Be(refused);
    }

    [Theory(DisplayName = "#4428 must-not-fire: a person's Task, a missing row, a renewal due or grace Task and a notice cost no read of the release in force, whatever it would say")]
    [InlineData(null, true)]
    [InlineData(null, false)]
    [InlineData(RenewalStampReads.RenewalDue, true)]
    [InlineData(RenewalStampReads.RenewalDue, false)]
    [InlineData(RenewalStampReads.RenewalGrace, true)]
    [InlineData(RenewalStampReads.RenewalGrace, false)]
    [InlineData(NoticeMember, true)]
    [InlineData(NoticeMember, false)]
    public async Task OtherRows_ReadNoRelease(string? member, bool renewalsOn)
    {
        Stored(member);
        _stamps.TypeCodes[Row] = RenewalStampReads.RecordsAnAction;
        _stamps.Release = RenewalStampReads.ReleaseRead.Faults;

        var refusal = await RefuseAsync(renewalsOn);

        refusal?.RefusalCode.Should().Be(member == NoticeMember ? RenewalTaskCloseGuard.UseClosureRouteNoticeCode : RenewalTaskCloseGuard.UseClosureRouteCode);
        (refusal is not null).Should().Be(member == NoticeMember || member is not null && renewalsOn);
        _stamps.ReleaseReads.Should().Be(0);

        _stamps.Missing.Add(Row);
        (await RefuseAsync(renewalsOn)).Should().BeNull();
        _stamps.ReleaseReads.Should().Be(0);
    }

    public static TheoryData<string> EachWriter() => new(Writers);

    [Theory(DisplayName = "#4428: a Task without a Task type is refused, as the closure route refuses it, and is not sent there; nothing is written")]
    [MemberData(nameof(EachWriter))]
    public async Task ATaskWithoutAType_IsRefused(string writer)
    {
        AnOrdinaryTask(type: null);

        var (code, text) = await CompleteBy(writer);

        code.Should().Be(RenewalTaskCloseGuard.UseClosureRouteCode);
        text.Should().Contain("this task has no task type, so it can't be completed").And.NotContain("docket task list");
        Written.Should().BeFalse();
    }

    /// <summary>An engine row of <paramref name="type"/> (null: of none) with the confirmation state <paramref name="state"/> (null: with none).</summary>
    private void ARowAt(int? state, string? type = null)
    {
        AnOrdinaryTask(type);
        if (state is { } value)
            _stamps.ConfirmationStates[Row] = value;
    }

    [Theory(DisplayName = "#4428 must-not-fire: a row without a Task type that awaits a person's confirmation is a held item, not a Task: every writer writes it, in both positions of the renewals switch, and the release in force is not read")]
    [MemberData(nameof(WritersAndSwitch))]
    public async Task AHeldItem_IsNotATask(string writer, bool renewalsOn)
    {
        ARowAt((int)EngineConfirmationState.Pending);
        _stamps.RenewalsOn = renewalsOn;
        _stamps.Release = RenewalStampReads.ReleaseRead.Faults;

        (await CompleteBy(writer)).Should().Be(default((string?, string?)));

        if (writer != "re-file core")
            Written.Should().BeTrue();
        _stamps.ReleaseReads.Should().Be(0);
    }

    [Theory(DisplayName = "#4428 must-fire: a row without a Task type that has no confirmation state, or another one than awaiting a person, is refused, in both positions of the renewals switch")]
    [InlineData(null, true)]
    [InlineData(null, false)]
    [InlineData((int)EngineConfirmationState.Confirmed, true)]
    [InlineData((int)EngineConfirmationState.Confirmed, false)]
    [InlineData((int)EngineConfirmationState.AutoCreated, true)]
    [InlineData((int)EngineConfirmationState.AutoCreated, false)]
    [InlineData(100000002, true)] // a value the engine does not write
    [InlineData(100000002, false)]
    public async Task ARowWithoutAType_ThatIsNotHeld_IsRefused(int? state, bool renewalsOn)
    {
        ARowAt(state);

        var refusal = (await RefuseAsync(renewalsOn))!;

        refusal.RefusalCode.Should().Be(RenewalTaskCloseGuard.UseClosureRouteCode);
        RenewalTaskCloseGuard.HasNoTaskType(refusal).Should().BeTrue();
    }

    [Theory(DisplayName = "#4428 must-fire: a row that awaits a person's confirmation and has a Task type is judged by its type, in both positions of the renewals switch")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task APendingRowWithAType_IsJudgedByItsType(bool renewalsOn)
    {
        ARowAt((int)EngineConfirmationState.Pending, RenewalStampReads.RecordsAnAction);

        var refusal = (await RefuseAsync(renewalsOn))!;

        refusal.RefusalCode.Should().Be(RenewalTaskCloseGuard.UseClosureRouteCode);
        refusal.Reason.Should().Be(CloseWords);
        _stamps.ReleaseReads.Should().Be(1);
    }

    [Theory(DisplayName = "#4428 fail closed: with no release in force, a fault of its read or no reader of it, an engine Task is not completed (503) and nothing is written; the answer tells nothing of the fault")]
    [InlineData(RenewalStampReads.ReleaseRead.None)]
    [InlineData(RenewalStampReads.ReleaseRead.Faults)]
    public async Task WithoutARelease_NothingIsCompleted(RenewalStampReads.ReleaseRead release)
    {
        AnOrdinaryTask(RenewalStampReads.RecordsNothing);
        _stamps.Release = release;

        foreach (var writer in Writers)
        {
            var (code, text) = await CompleteBy(writer);
            code.Should().Be(RenewalTaskCloseGuard.CheckUnavailableCode, writer);
            text.Should().Contain("could not be checked; try again").And.NotContain("secret-detail");
        }

        Written.Should().BeFalse();
        (await RenewalTaskCloseGuard.RefuseCompletionAsync(App(), _stamps.Renewals, releases: null, Row, NullLogger.Instance, CancellationToken.None))!
            .RefusalCode.Should().Be(RenewalTaskCloseGuard.CheckUnavailableCode);
    }

    [Fact(DisplayName = "#4428: a Task whose Action was deleted is not sent to the docket task list, which refuses it too; one whose type records nothing is completed as before")]
    public async Task AnOrdinaryTaskWhoseActionIsGone()
    {
        _stamps.ActionGone.Add(Row);
        AnOrdinaryTask(RenewalStampReads.RecordsAnAction);

        var refusal = (await RefuseAsync(true))!;

        RenewalTaskCloseGuard.ActionIsGone(refusal).Should().BeTrue();
        refusal.Reason.Should().Contain("can't be closed any more").And.NotContain("docket task list").And.NotContainEquivalentOf("renewal");
        Title(refusal).Should().Be("Task can't be completed here");

        AnOrdinaryTask(RenewalStampReads.RecordsNothing);
        (await RefuseAsync(true)).Should().BeNull();
    }

    [Theory(DisplayName = "#4428: a writer that runs as a person refuses a readable Task; one they cannot read goes to Dataverse as before, so the refusal tells them nothing")]
    [InlineData("row", RenewalTaskCloseGuard.UseClosureRouteCode)]
    [InlineData("none", null)]
    [InlineData("fault", RenewalTaskCloseGuard.CheckUnavailableCode)]
    public async Task AnOrdinaryTask_AsAPerson(string reads, string? code)
    {
        AnOrdinaryTask(RenewalStampReads.RecordsAnAction);
        ThePersonReads(reads);

        (await RefusalOf(() => OutputMapping(EventStatusCode.Completed, Person)))?.RefusalCode.Should().Be(code);
        (await RefusalOf(() => UpdateRecord(EventStatusCode.Completed, Person)))?.RefusalCode.Should().Be(code);
        Written.Should().Be(code is null);

        TheCallerReads(reads switch { "row" => 200, "none" => 404, _ => 503 });
        var outcome = await Refile($$"""{ "statuscode": {{EventStatusCode.Completed}} }""", App());
        (outcome.OwnerRefusal?.RefusalCode, outcome.NotARefile).Should().Be((code, code is null));
    }

    [Fact(DisplayName = "#4428: the HTTP answer of an ordinary Task is 409 with a title that does not speak of a renewal; a renewal Task keeps its own")]
    public async Task AnOrdinaryTask_HasItsOwnTitle()
    {
        AnOrdinaryTask(RenewalStampReads.RecordsAnAction);
        Title((await RefuseAsync(true))!).Should().Be("Task can't be completed here");

        AnOrdinaryTask(type: null);
        Title((await RefuseAsync(true))!).Should().Be("Task can't be completed here");

        Stored(RenewalStampReads.RenewalDue);
        Title((await RefuseAsync(true))!).Should().Be("Renewal task");
    }

    private static string? Title(RecordOwnerResolution refusal)
    {
        var problem = Sprk.Bff.Api.Infrastructure.Errors.ProblemDetailsHelper.RecordOwnerRefused(refusal.RefusalCode, refusal.Reason, "event")
            .Should().BeOfType<Microsoft.AspNetCore.Http.HttpResults.ProblemHttpResult>().Subject.ProblemDetails;
        problem.Status.Should().Be(409);
        return problem.Title;
    }

    // ── What counts as a completion ──

    public static TheoryData<string, object?, bool> Values() => new()
    {
        { "statuscode", EventStatusCode.Completed, true },
        { "StatusCode", EventStatusCode.Completed, true },
        { " statuscode ", EventStatusCode.Completed, true },
        { "statuscode", (long)EventStatusCode.Completed, true },
        { "statuscode", "659490002", true },
        { "statuscode", " 659490002 ", true },
        { "statuscode", "659490002.0", true },
        { "statuscode", new OptionSetValue(EventStatusCode.Completed), true },
        { "statuscode", JsonDocument.Parse("659490002").RootElement, true },
        { "statuscode", JsonDocument.Parse("659490002.0").RootElement, true },
        { "statuscode", "Completed", true }, // not a number: what it would write is unknown
        { "statuscode", JsonDocument.Parse("""{ "Value": 659490002 }""").RootElement, true },
        { "statuscode", EventStatusCode.Open, false },
        { "statuscode", "659490001", false },
        { "statuscode", null, false },
        { "statuscode", JsonDocument.Parse("null").RootElement, false },
        { "sprk_priority", EventStatusCode.Completed, false },
    };

    [Theory(DisplayName = "405b: every form of the status column and of the Completed value counts; a value of a form no status is written in counts too")]
    [MemberData(nameof(Values), DisableDiscoveryEnumeration = true)]
    public void SetsCompleted(string column, object? value, bool completes)
    {
        RenewalTaskCloseGuard.SetsCompleted(Event, [new(column, value)]).Should().Be(completes);
        RenewalTaskCloseGuard.SetsCompleted("sprk_todo", [new(column, value)]).Should().BeFalse();
    }
}
