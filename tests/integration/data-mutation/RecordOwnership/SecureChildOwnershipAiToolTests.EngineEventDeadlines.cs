using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Records;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using Directory = Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

/// <summary>
/// spaarke-rules-engine-r1 task 405ag slice 1: <c>PATCH /api/v1/events/{id}/filing</c> and the Assistant's update tool on an Action deadlines were made
/// from, and the type of an event, alone or with its filing, on that route.
/// </summary>
public sealed partial class SecureChildOwnershipAiToolTests
{
    private const string HasDeadlinesText =
        "Deadlines were already made from this Action, so its right, family and type can't be changed. Record a new Action on the right it belongs to.";

    private static readonly Guid OtherIpRight = Guid.Parse("405a9000-0000-4000-8000-0000000f3011");
    private static readonly Guid EventType = Guid.Parse("405a9000-0000-4000-8000-0000000f3013");

    /// <summary>What the lock reads of an Action (<see cref="EngineEventLockReader"/>).</summary>
    private readonly ActionLockReads _actions = new();

    /// <summary>A person's Action on <see cref="IpRight"/> and its family, with an engine row for <paramref name="rowsRight"/> when one is given.</summary>
    private void AnActionOnTheRight(Guid? rowsRight)
    {
        _world.WithRecord("sprk_event", Event, Directory.ChildBu, owningTeam: Directory.ChildTeam);
        _world.WithRecord("sprk_ipfamily", IpFamily, Directory.ChildBu, isSecure: false);
        _world.WithRecord("sprk_ipright", IpRight, Directory.ChildBu, isSecure: false);
        _world.WithRecord("sprk_ipright", OtherIpRight, Directory.ChildBu, isSecure: false);
        _actions.Rights[IpRight] = IpFamily;
        _actions.Rights[OtherIpRight] = null;
        _actions.AnAction(Event, IpRight, IpFamily, "US-PAT-OA");
        if (rowsRight is { } right)
            _actions.AnEngineRow(Event, right);
    }

    private static Dictionary<string, object?> ToTheOtherRight() => new() { ["sprk_RegardingIPRight@odata.bind"] = $"/sprk_iprights({OtherIpRight:D})" };

    private static string? Title(IResult result) => (result as ProblemHttpResult)?.ProblemDetails.Title;

    // ── The filing route ──

    [Fact(DisplayName = "405ag must fire: the filing route answers 409 for another right of an Action with engine rows, in the words a person reads; nothing is written")]
    public async Task EventFiling_AnActionWithEngineRows_Is409()
    {
        AnActionOnTheRight(rowsRight: IpRight);

        var result = await RefileEventWithTheLock(Event, ToTheOtherRight());

        (Status(result), ReasonCode(result), Detail(result), Title(result)).Should().Be(
            (StatusCodes.Status409Conflict, "record_update.regarding_locked.has_deadlines", HasDeadlinesText, "Action right and type are fixed"));
        _user.Patches.Should().BeEmpty();
        _world.Assignments.Should().BeEmpty();
    }

    [Theory(DisplayName = "405ag: a caller who cannot read the event, or may not file under the right, gets the route's usual answer")]
    [InlineData("event")]
    [InlineData("right")]
    public async Task EventFiling_ACallerWhoMayNotRead_GetsTheRoutesAnswer(string cannot)
    {
        AnActionOnTheRight(rowsRight: null);
        if (cannot == "event")
            _user.MissingRows.Add(Event);
        else
            _user.NoAppendTo.Add(OtherIpRight);
        var usual = await RefileEventWithTheLock(Event, ToTheOtherRight());
        _actions.AnEngineRow(Event, IpRight);

        var result = await RefileEventWithTheLock(Event, ToTheOtherRight());

        Status(usual).Should().BeOneOf(StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound, StatusCodes.Status400BadRequest);
        (Status(result), ReasonCode(result), Detail(result)).Should().Be((Status(usual), ReasonCode(usual), Detail(usual)));
        Detail(result).Should().NotContain("eadline");
        _user.Patches.Should().BeEmpty();
    }

    [Theory(DisplayName = "405ag: the filing route writes the way back on the row version read; one that moved on is 503 and nothing is written")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EventFiling_TheWayBack(bool unchanged)
    {
        AnActionOnTheRight(rowsRight: OtherIpRight);
        _user.RowVersion = unchanged ? ActionLockReads.Version : ActionLockReads.Version + 1;

        var result = await RefileEventWithTheLock(Event, ToTheOtherRight());

        Status(result).Should().Be(unchanged ? StatusCodes.Status204NoContent : StatusCodes.Status503ServiceUnavailable, Detail(result));
        _user.ConditionalPatches.Should().Equal(ActionLockReads.Version);
        _user.Patches.Should().HaveCount(unchanged ? 1 : 0);
        if (!unchanged)
            ReasonCode(result).Should().Be(EngineEventRegardingLock.CheckUnavailable);
    }

    [Theory(DisplayName = "405ag: the filing route takes the type of an event: the code, the lookup, alone and with the filing")]
    [InlineData("code")]
    [InlineData("lookup")]
    [InlineData("both, other casing")]
    [InlineData("with the filing")]
    public async Task EventFiling_TakesTheType(string shape)
    {
        AnActionOnTheRight(rowsRight: null);
        Dictionary<string, object?> payload = shape switch
        {
            "code" => new() { ["sprk_eventtypecode"] = "US-PAT-OTHER" },
            "lookup" => new() { ["sprk_EventType_Ref@odata.bind"] = $"/sprk_eventtype_refs({EventType:D})" },
            "both, other casing" => new() { ["sprk_EventTypeCode"] = "US-PAT-OTHER", ["sprk_eventtype_ref@odata.bind"] = $"/sprk_eventtype_refs({EventType:D})" },
            _ => new(ToTheOtherRight()) { ["sprk_eventtypecode"] = "US-PAT-OTHER" },
        };

        var result = await RefileEventWithTheLock(Event, payload);

        Status(result).Should().Be(StatusCodes.Status204NoContent, Detail(result));
        var body = _user.Patches.Should().ContainSingle().Which.Body;
        foreach (var name in payload.Keys)
            body.ToLowerInvariant().Should().Contain(name.ToLowerInvariant());
    }

    [Theory(DisplayName = "405ag must fire: the filing route answers 409 for the type of an Action with engine rows, alone and with the way back; nothing is written")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EventFiling_ATypeOfAnActionWithEngineRows_Is409_AndNothingIsWritten(bool withTheWayBack)
    {
        AnActionOnTheRight(rowsRight: OtherIpRight);
        var payload = withTheWayBack ? ToTheOtherRight() : new();
        payload["sprk_eventtypecode"] = "US-PAT-OTHER";

        var result = await RefileEventWithTheLock(Event, payload);

        (Status(result), ReasonCode(result)).Should().Be((StatusCodes.Status409Conflict, EngineEventRegardingLock.HasDeadlinesReasonCode));
        _user.Patches.Should().BeEmpty();
        _user.ConditionalPatches.Should().BeEmpty();
    }

    [Theory(DisplayName = "405ag: the filing route still takes no other column of an event, beside a type or alone; nothing is written")]
    [InlineData("sprk_eventname")]
    [InlineData("sprk_basedate")]
    [InlineData("statuscode")]
    [InlineData("sprk_eventtypecodes")]
    public async Task EventFiling_AnotherColumn_IsStill400(string column)
    {
        AnActionOnTheRight(rowsRight: null);

        foreach (var payload in new Dictionary<string, object?>[] { new() { [column] = "x" }, new() { ["sprk_eventtypecode"] = "US-PAT-OTHER", [column] = "x" } })
        {
            var result = await RefileEventWithTheLock(Event, payload);

            (Status(result), ReasonCode(result)).Should().Be((StatusCodes.Status400BadRequest, ChildRecordEndpoints.NotFilingCode));
            Detail(result).Should().Contain("its type").And.EndWith("Nothing was saved.");
        }

        _user.Patches.Should().BeEmpty();
    }

    [Theory(DisplayName = "405ag: the filing of a communication takes no type")]
    [InlineData("""{ "sprk_eventtypecode": "US-PAT-OA" }""")]
    [InlineData("""{ "sprk_eventtype_ref@odata.bind": "/sprk_eventtype_refs(405a9000-0000-4000-8000-0000000f3013)" }""")]
    public void CommunicationFiling_AType_IsStill400(string json)
    {
        using var document = JsonDocument.Parse(json);

        var problem = ChildRecordEndpoints.FilingShapeProblem(document.RootElement.Clone(), "sprk_communication");

        problem.Should().NotBeNull();
        (Status(problem!), ReasonCode(problem!)).Should().Be((StatusCodes.Status400BadRequest, ChildRecordEndpoints.NotFilingCode));
        Detail(problem!).Should().NotContain("its type");
    }

    // ── The Assistant's update tool ──

    /// <summary>The other right, as the tool takes a lookup.</summary>
    private static readonly object TheOtherRight = new { relatedTable = "sprk_ipright", recordId = OtherIpRight };

    [Fact(DisplayName = "405ag must fire: the update tool words the refusal as the lock's, never as an owner question; nothing is written")]
    public async Task UpdateTool_AnActionWithEngineRows_IsWordedAsTheLock()
    {
        AnActionOnTheRight(rowsRight: IpRight);

        var result = await ChatUpdateOfAnEvent(Event, "sprk_regardingipright", TheOtherRight);

        result.Success.Should().BeFalse();
        result.ErrorCode.Should().Be(EngineEventRegardingLock.HasDeadlinesReasonCode);
        result.ErrorMessage.Should().Be($"The update was NOT written: {EngineEventRegardingLock.HasDeadlinesReason} ({EngineEventRegardingLock.HasDeadlinesReasonCode}).");
        _user.Patches.Should().BeEmpty();
    }

    [Fact(DisplayName = "405ag must fire: the update tool does not change the type alone; the stored type sent again is written")]
    public async Task UpdateTool_ATypeAlone_IsRefused()
    {
        AnActionOnTheRight(rowsRight: IpRight);

        (await ChatUpdateOfAnEvent(Event, "sprk_eventtypecode", "US-PAT-OTHER")).ErrorCode.Should().Be(EngineEventRegardingLock.HasDeadlinesReasonCode);
        _user.Patches.Should().BeEmpty();

        var same = await ChatUpdateOfAnEvent(Event, "sprk_eventtypecode", "US-PAT-OA");
        same.Success.Should().BeTrue(same.ErrorMessage);
        _user.Patches.Should().ContainSingle();
    }

    [Theory(DisplayName = "405ag: a caller who cannot read the Action gets the update tool's usual answer")]
    [InlineData("sprk_eventtypecode")]
    [InlineData("sprk_regardingipright")]
    public async Task UpdateTool_ACallerWhoMayNotRead_GetsTheUsualAnswer(string column)
    {
        var value = column == "sprk_eventtypecode" ? "US-PAT-OTHER" : TheOtherRight;
        AnActionOnTheRight(rowsRight: null);
        _user.MissingRows.Add(Event);
        var usual = await ChatUpdateOfAnEvent(Event, column, value);
        _actions.AnEngineRow(Event, IpRight);

        var result = await ChatUpdateOfAnEvent(Event, column, value);

        result.ErrorCode.Should().Be(DataverseUserClientErrorCodes.NotFound);
        (result.Success, result.ErrorCode, result.ErrorMessage).Should().Be((usual.Success, usual.ErrorCode, usual.ErrorMessage));
        _user.Patches.Should().BeEmpty();
    }

    [Fact(DisplayName = "405ag must not fire: the update tool writes the way back on the row version read")]
    public async Task UpdateTool_TheWayBack_IsWrittenOnTheVersionRead()
    {
        AnActionOnTheRight(rowsRight: OtherIpRight);
        _user.RowVersion = ActionLockReads.Version;

        var result = await ChatUpdateOfAnEvent(Event, "sprk_regardingipright", TheOtherRight);

        result.Success.Should().BeTrue(result.ErrorMessage);
        _user.ConditionalPatches.Should().Equal(ActionLockReads.Version);
    }

    // ── Slice 4: a row made while the Action was changed ──

    /// <summary>
    /// The filing route or the update tool changes the right or the type, while <paramref name="during"/> happens in the write: its answer in one text, and
    /// what was logged at Warning or above of the Action's engine rows.
    /// </summary>
    private async Task<(string Answer, List<(int Id, string Message)> Logged)> ChangeOverTheRoute(string route, string change, Action? during)
    {
        _user.OnPatch = (path, body) =>
        {
            _world.ApplyPatch(path, body);
            during?.Invoke();
        };
        var log = new Sprk.Bff.Api.Tests.Services.Communication.CapturingLogger<Program>();
        var toolLog = new Sprk.Bff.Api.Tests.Services.Communication.CapturingLogger<Sprk.Bff.Api.Services.Ai.Handlers.DataverseUpdateRecordHandler>();
        string answer;
        if (route == "filing route")
        {
            var result = await RefileEventWithTheLock(Event, change == "right" ? ToTheOtherRight() : new() { ["sprk_eventtypecode"] = "US-PAT-OTHER" }, log);
            answer = $"{Status(result)} {ReasonCode(result)} {Detail(result)}";
        }
        else
        {
            var result = change == "right"
                ? await ChatUpdateOfAnEvent(Event, "sprk_regardingipright", TheOtherRight, toolLog)
                : await ChatUpdateOfAnEvent(Event, "sprk_eventtypecode", "US-PAT-OTHER", toolLog);
            answer = $"{result.Success} {result.ErrorCode} {result.ErrorMessage}";
        }

        return (answer, log.Entries.Concat(toolLog.Entries)
            .Where(e => e.Level >= Microsoft.Extensions.Logging.LogLevel.Warning && e.Message.Contains("engine row", StringComparison.Ordinal))
            .Select(e => (e.EventId.Id, e.Message)).ToList());
    }

    public static TheoryData<string, string> RoutesAndChanges() => new()
    {
        { "filing route", "right" }, { "filing route", "type" }, { "update tool", "right" }, { "update tool", "type" },
    };

    [Theory(DisplayName = "405ag must fire: an engine row made while the Action was changed gives one warning; the route and the update tool answer as without one")]
    [MemberData(nameof(RoutesAndChanges))]
    public async Task ARoute_ARowMadeDuringTheChange_IsLogged_AndTheAnswerStays(string route, string change)
    {
        AnActionOnTheRight(rowsRight: null);
        var usual = await ChangeOverTheRoute(route, change, during: null);
        usual.Answer.Should().StartWith(route == "filing route" ? "204" : "True");
        usual.Logged.Should().BeEmpty();

        var (answer, logged) = await ChangeOverTheRoute(route, change, during: () => _actions.AnEngineRow(Event, IpRight));

        answer.Should().Be(usual.Answer);
        var signal = logged.Should().ContainSingle().Subject;
        signal.Id.Should().Be(50536);
        signal.Message.Should().Contain(Event.ToString("D")).And.NotContain(IpRight.ToString("D")).And.NotContain(OtherIpRight.ToString("D")).And.NotContain("US-PAT");
        _user.Patches.Should().HaveCount(2, "one for each change, and nothing is repaired");
    }

    [Theory(DisplayName = "405ag: when the engine rows cannot be read again, that is logged without the event id of a row; the route and the update tool answer as before")]
    [MemberData(nameof(RoutesAndChanges))]
    public async Task ARoute_AFailedSecondRead_IsLogged_AndTheAnswerStays(string route, string change)
    {
        AnActionOnTheRight(rowsRight: null);
        var usual = await ChangeOverTheRoute(route, change, during: null);

        var (answer, logged) = await ChangeOverTheRoute(route, change, during: () => _actions.AnyRowFault = new TimeoutException("Test: a client's words."));

        answer.Should().Be(usual.Answer);
        var entry = logged.Should().ContainSingle().Subject;
        entry.Id.Should().NotBe(50536);
        entry.Message.Should().Contain(nameof(TimeoutException)).And.NotContain("words");
    }

    [Theory(DisplayName = "405ag must not fire: a change that Dataverse did not take gives no signal, on the route and in the update tool")]
    [MemberData(nameof(RoutesAndChanges))]
    public async Task ARoute_AWriteThatFails_GivesNoSignal(string route, string change)
    {
        AnActionOnTheRight(rowsRight: null);
        var reads = 0;

        try
        {
            await ChangeOverTheRoute(route, change, during: () =>
            {
                reads = _actions.Asked.Count;
                throw new HttpRequestException("Test: Dataverse did not take the write.");
            });
        }
        catch (HttpRequestException)
        {
            // The route's own way with a write that failed.
        }

        reads.Should().BeGreaterThan(0);
        _actions.Asked.Skip(reads).Should().NotContain("any row");
    }

    [Fact(DisplayName = "405ag must not fire: the way back of an Action with engine rows gives no signal: the rows were there before")]
    public async Task ARoute_TheWayBack_GivesNoSignal()
    {
        AnActionOnTheRight(rowsRight: OtherIpRight);
        _user.RowVersion = ActionLockReads.Version;

        var (answer, logged) = await ChangeOverTheRoute("filing route", "right", during: null);

        answer.Should().StartWith("204");
        logged.Should().BeEmpty();
    }

    [Fact(DisplayName = "405ag: the record tools of the Copilot connector update no event, so they need not ask the lock")]
    public void TheRecordTools_HoldNoEvent() =>
        RecordFieldSets.All.Select(set => set.Table).Should().NotBeEmpty().And.NotContain(EngineEventColumns.Table);

    internal sealed partial class ScriptedUserClient
    {
        /// <summary>The row version a conditional PATCH must name.</summary>
        public long RowVersion { get; set; }

        /// <summary>The row version of each conditional PATCH, written or not.</summary>
        public List<long> ConditionalPatches { get; } = [];

        public Task<DataverseUserResponse> PatchAsync(string relativePath, string jsonBody, long expectedVersion, CancellationToken cancellationToken)
        {
            ConditionalPatches.Add(expectedVersion);
            return expectedVersion == RowVersion
                ? PatchAsync(relativePath, jsonBody, cancellationToken)
                : Task.FromResult(DataverseUserResponse.Fail(412, "test_changed", "The version of the existing record doesn't match."));
        }
    }
}
