using System.Text.Json;
using FluentAssertions;
using Sprk.Bff.Api.Services.Rules.Connectors;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Services.Rules.Intake.ReviewQueue;
using Sprk.Bff.Api.Tests.Services.Rules.Intake.Gate;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Intake.ReviewQueue;

// Task 500b: the cases a docketing administrator has to look at; task 502 adds the office answers that wait.
public sealed partial class ReviewQueueTests
{
    private CandidateCase Case(string kind = CandidateCaseKind.Deleted, Guid? candidate = null, Guid? right = null, string? reason = null)
    {
        var one = new CandidateCase(candidate ?? Guid.NewGuid(), kind, reason, right ?? Cand.Right);
        _store.RegisterCases.Add(one);
        return one;
    }

    private Task<AttentionPage?> AttentionAsync(int pageSize = 25, string? continuation = null, string person = "oid-a") =>
        Service().AttentionAsync(pageSize, continuation, Person(person), CancellationToken.None);

    [Fact(DisplayName = "500b must-fire: every kind of case of a readable right is listed with its id, kind, reason code and right, and nothing else")]
    public async Task Attention_ListsEveryKind()
    {
        CandidateCase[] cases =
        [
            Case(), Case(CandidateCaseKind.RowRefused, reason: "seal_mismatch"), Case(CandidateCaseKind.ReviewerCannotRead), Case(CandidateCaseKind.EventNotTold),
        ];
        var stopped = Cand.Candidate() with { State = CandidateState.Confirmed, StopReason = "right_closed" };
        _store.Put(stopped);

        var page = await AttentionAsync();

        page!.Cases.Should().BeEquivalentTo([.. cases, new CandidateCase(stopped.Id, "confirmationStopped", "right_closed", stopped.RightId)]);
        (page.NotAllShown, page.Continuation).Should().Be((false, null));
        JsonDocument.Parse(JsonSerializer.Serialize(page.Cases[0], JsonSerializerOptions.Web)).RootElement.EnumerateObject().Select(p => p.Name)
            .Should().BeEquivalentTo("candidateId", "kind", "reason", "rightId");
    }

    [Theory(DisplayName = "408b-2: a close that was not finished is a case with its Task, its right and a code, only for a person who can read the right; one of a record that cannot be read is said to be missing")]
    [InlineData("listed")]
    [InlineData("another right")]
    [InlineData("not whole")]
    [InlineData("unreadable")]
    public async Task Attention_ACloseThatWasNotFinished(string what)
    {
        var task = Guid.NewGuid();
        var close = new StoredCloseChoice(new RulesRunState
        {
            RightId = what == "another right" ? Cand.OtherRight : Cand.Right,
            CloseChoice = new RunCloseChoice { TaskId = task, CloseId = Guid.NewGuid(), Listed = true, Ended = "tries_spent", Tasks = [new RunLeftOutTask { MemberKey = "left-out-member" }] },
        }, "1");
        _runs.Page = () => what == "unreadable" ? throw new TimeoutException() : new CloseChoicePage([close], LeftOut: what == "not whole");
        _access.Walled.Add(Cand.OtherRight);

        var page = await AttentionAsync();

        var shown = what is "listed" or "not whole";
        page!.Cases.Should().BeEquivalentTo(shown ? [new CandidateCase(null, "closeNotFinished", "tries_spent", Cand.Right, task)] : Array.Empty<CandidateCase>());
        page.NotAllShown.Should().Be(what != "listed");
        JsonSerializer.Serialize(page, JsonSerializerOptions.Web).Should().NotContain("left-out-member");
    }

    [Theory(DisplayName = "405as: an ordinary close that was not finished is a case of four values, only for a person who can read its right and its Task; without an answer the page says that not all is shown")]
    [InlineData("listed")]
    [InlineData("another right")]
    [InlineData("the Task is not readable")]
    [InlineData("the Task is not answered")]
    [InlineData("not whole")]
    [InlineData("unreadable")]
    public async Task Attention_AnOrdinaryCloseThatWasNotFinished(string what)
    {
        var task = Guid.NewGuid();
        var finish = new RunCloseFinish
        {
            TaskId = task,
            Close = "sha256:" + new string('a', 64),
            Listed = true,
            Ended = "closer_may_not",
        };
        var row = new StoredCloseFinish(finish, what == "another right" ? Cand.OtherRight : Cand.Right, "1", DateTime.UnixEpoch);
        _runs.Ordinary = () => what == "unreadable" ? throw new TimeoutException() : new CloseFinishPage([row], new HashSet<Guid>(), LeftOut: what == "not whole");
        _access.Walled.Add(Cand.OtherRight);
        if (what == "the Task is not readable")
            _access.WalledTasks.Add(task);
        if (what == "the Task is not answered")
            _access.UnansweredTasks.Add(task);

        var page = await AttentionAsync();

        var shown = what is "listed" or "not whole";
        page!.Cases.Should().BeEquivalentTo(shown ? [new CandidateCase(null, "closeNotFinished", "closer_may_not", Cand.Right, task)] : Array.Empty<CandidateCase>());
        page.NotAllShown.Should().Be(what != "listed");
        _access.TaskChecks.Should().HaveCount(what is "another right" or "unreadable" ? 0 : 1, "the Task is asked about only when the right is readable");
        var text = JsonSerializer.Serialize(page, JsonSerializerOptions.Web);
        text.Should().NotContain(finish.Close);
        if (shown)
        {
            JsonDocument.Parse(text).RootElement.GetProperty("cases")[0].EnumerateObject().Where(p => p.Value.ValueKind != JsonValueKind.Null).Select(p => p.Name)
                .Should().BeEquivalentTo("kind", "reason", "rightId", "taskId");
        }
    }

    [Fact(DisplayName = "408b-2: the record of a close that somebody changed is no case, and the page says that not all is shown")]
    public async Task Attention_ACloseWhoseRecordWasChanged()
    {
        var rig = await Closures.ListCloseRig.CreateAsync();
        await rig.CloseAsync(rig.TheFirst);
        var unchanged = await rig.Rows.Runs().CloseChoiceCasesAsync(CancellationToken.None);
        rig.RowOf(rig.Records.Single())["modifiedby"] = new Microsoft.Xrm.Sdk.EntityReference("systemuser", Closures.ClosureTestRig.Person);
        var changed = await rig.Rows.Runs().CloseChoiceCasesAsync(CancellationToken.None);

        foreach (var (records, notAllShown) in new[] { (unchanged, false), (changed, true) })
        {
            _runs.Page = () => records;
            var page = await AttentionAsync();
            page!.Cases.Should().BeEmpty();
            page.NotAllShown.Should().Be(notAllShown);
        }
    }

    [Theory(DisplayName = "500b must-fire: a case of a right the caller cannot read, or that nobody answered for, is only said to be there")]
    [InlineData(false, 1)]
    [InlineData(false, 3)]
    [InlineData(true, 1)]
    public async Task Attention_OfAnotherRight_IsOneFlag(bool faults, int hidden)
    {
        var shown = Case();
        for (var i = 0; i < hidden; i++)
            Case(right: Cand.OtherRight);
        if (faults)
            _access.FaultedRights.Add(Cand.OtherRight);
        else
            _access.Walled.Add(Cand.OtherRight);

        var page = await AttentionAsync();

        JsonSerializer.Serialize(page, JsonSerializerOptions.Web).Should()
            .Be(JsonSerializer.Serialize(new AttentionPage([shown], null, true), JsonSerializerOptions.Web), "the answer does not depend on how many there are");
    }

    [Theory(DisplayName = "500b: the flag is set when the store left something out, and is not set otherwise")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Attention_SaysWhatTheStoreSays(bool leftOut)
    {
        _store.CasesLeftOut = leftOut;

        (await AttentionAsync()).Should().BeEquivalentTo(new AttentionPage([], null, leftOut));
    }

    [Fact(DisplayName = "500b must-fire: the pages hold every case once, a candidate's cases together, by candidate, with the same flag on each")]
    public async Task Attention_IsPagedByCandidate()
    {
        var ids = Enumerable.Range(0, 5).Select(_ => Guid.NewGuid()).ToList();
        foreach (var id in ids)
        {
            Case(CandidateCaseKind.ReviewerCannotRead, id);
            Case(CandidateCaseKind.EventNotTold, id);
        }

        Case(right: Cand.OtherRight);
        _access.Walled.Add(Cand.OtherRight);
        var pages = new List<AttentionPage>();
        string? continuation = null;
        do
        {
            pages.Add((await AttentionAsync(2, continuation))!);
            continuation = pages[^1].Continuation;
        }
        while (continuation is not null && pages.Count < 10);

        pages.Select(p => p.Cases.Count).Should().Equal(4, 4, 2);
        pages.Should().OnlyContain(p => p.NotAllShown);
        pages.SelectMany(p => p.Cases).Select(c => (c.CandidateId, c.Kind)).Should()
            .Equal(ids.Order().SelectMany(id => new[] { ((Guid?)id, CandidateCaseKind.EventNotTold), (id, CandidateCaseKind.ReviewerCannotRead) }));
    }

    [Fact(DisplayName = "500b must-fire: a continuation of the attention list belongs to its caller and to this list")]
    public async Task Attention_ContinuationIsBound()
    {
        Case();
        Case();
        var own = (await AttentionAsync(1))!.Continuation!;

        (await AttentionAsync(1, own, "oid-b")).Should().BeNull();
        (await Service().LabelledExamplesAsync(1, own, Person(), CancellationToken.None)).Should().BeNull();
        (await ListAsync(Filter(1, own))).Should().BeNull();
        (await AttentionAsync(1, own))!.Cases.Should().ContainSingle();
    }

    [Fact(DisplayName = "500b must-fire: when no read check answers the list is unavailable, never empty")]
    public async Task Attention_WithoutAnyAnswer_IsUnavailable()
    {
        Case();
        _access.Faults = true;

        await FluentActions.Awaiting(() => AttentionAsync()).Should().ThrowAsync<CandidateUnavailableException>();
    }

    private const string Odp = "uspto-odp";
    private const string Tsdr = "uspto-tsdr";
    private const string NumberHash = "0123456789abcdef";

    /// <summary>A right whose office answer could not be written since <paramref name="days"/> days ago, in the list of one connector.</summary>
    private async Task WaitsAsync(Guid right, int days, string connector = Odp)
    {
        var lists = new ConnectorCursorStore(_cache);
        List<ConnectorUnwritten> now = [.. await lists.ReadUnwrittenAsync(connector, CancellationToken.None), new ConnectorUnwritten(right, NumberHash, Today.AddDays(-days))];
        await lists.WriteUnwrittenAsync(connector, now, CancellationToken.None);
    }

    private static CandidateCase Waiting(Guid right) => new(null, "officeAnswerWaiting", null, right);

    [Theory(DisplayName = "502: a right whose office answer could not be written is listed when more than seven days have passed since the first one")]
    [InlineData(Odp, 7, false)]
    [InlineData(Odp, 8, true)]
    [InlineData(Tsdr, 7, false)]
    [InlineData(Tsdr, 8, true)]
    public async Task Attention_ListsAnOfficeAnswerThatWaits_AfterSevenDays(string connector, int days, bool isListed)
    {
        await WaitsAsync(Cand.Right, days, connector);

        var page = await AttentionAsync();

        page.Should().BeEquivalentTo(new AttentionPage(isListed ? [Waiting(Cand.Right)] : [], null, false));
        JsonSerializer.Serialize(page, JsonSerializerOptions.Web).Should().NotContain(connector).And.NotContain(NumberHash).And.NotContain($"{Today.AddDays(-days):yyyy-MM-dd}");
    }

    [Fact(DisplayName = "502: a right that waits in the lists of both connectors is one case, beside the cases of its candidates")]
    public async Task Attention_ListsARightOfBothConnectorsOnce()
    {
        await WaitsAsync(Cand.Right, 8);
        await WaitsAsync(Cand.Right, 30, Tsdr);
        var other = Case();

        (await AttentionAsync())!.Cases.Should().BeEquivalentTo([other, Waiting(Cand.Right)]);
    }

    [Theory(DisplayName = "502 must-not-fire: an office answer that waits for a right the caller cannot read, or that has no answer to the check, is only said to be there")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Attention_OfAnotherRightsOfficeAnswer_IsOneFlag(bool faults)
    {
        await WaitsAsync(Cand.Right, 8);
        await WaitsAsync(Cand.OtherRight, 8);
        (faults ? _access.FaultedRights : _access.Walled).Add(Cand.OtherRight);

        (await AttentionAsync()).Should().BeEquivalentTo(new AttentionPage([Waiting(Cand.Right)], null, true));
    }

    [Theory(DisplayName = "502 must-fire: when a connector's list cannot be read the other cases are shown, the flag is set and the log has the exception's type only")]
    [InlineData(Odp, Tsdr)]
    [InlineData(Tsdr, Odp)]
    public async Task Attention_WhenAListCannotBeRead_ShowsTheOthers(string failing, string other)
    {
        var shown = Case();
        await WaitsAsync(Cand.Right, 8, other);
        await WaitsAsync(Cand.OtherRight, 8, failing);
        _cache.FailGet = key => key.StartsWith(failing, StringComparison.Ordinal);

        var page = await AttentionAsync();

        page!.Cases.Should().BeEquivalentTo([shown, Waiting(Cand.Right)]);
        page.NotAllShown.Should().BeTrue();
        _log.Lines.Should().ContainSingle().Which.Should().Contain(nameof(TimeoutException)).And.NotContain(failing);
    }

    [Theory(DisplayName = "502 must-fire: while a connector's list is full the flag says that there may be others")]
    [InlineData(1_999, false)]
    [InlineData(2_000, true)]
    public async Task Attention_WhenAListIsFull_SaysThatThereMayBeOthers(int listed, bool mayBeMore)
    {
        List<ConnectorUnwritten> list = [.. Enumerable.Range(0, listed).Select(_ => new ConnectorUnwritten(Guid.NewGuid(), NumberHash, Today))];
        await new ConnectorCursorStore(_cache).WriteUnwrittenAsync(Odp, list, CancellationToken.None);

        (await AttentionAsync()).Should().BeEquivalentTo(new AttentionPage([], null, mayBeMore));
    }

    [Fact(DisplayName = "502 must-fire: the pages go on from a candidate's case to a right's and back, each once")]
    public async Task Attention_PagesAcrossCandidatesAndRights()
    {
        // In the order of the list: a candidate, a right, a candidate, a right.
        var ids = Enumerable.Range(0, 4).Select(_ => Guid.NewGuid()).Order().ToList();
        Case(CandidateCaseKind.EventNotTold, ids[0]);
        await WaitsAsync(ids[1], 8);
        Case(CandidateCaseKind.EventNotTold, ids[2]);
        await WaitsAsync(ids[3], 8, Tsdr);
        var pages = new List<AttentionPage>();
        do
            pages.Add((await AttentionAsync(1, pages.LastOrDefault()?.Continuation))!);
        while (pages[^1].Continuation is not null && pages.Count < 10);

        pages.Select(p => p.Cases.Single()).Select(c => (c.CandidateId ?? c.RightId, c.CandidateId is null)).Should()
            .Equal((ids[0], false), (ids[1], true), (ids[2], false), (ids[3], true));
    }
}
