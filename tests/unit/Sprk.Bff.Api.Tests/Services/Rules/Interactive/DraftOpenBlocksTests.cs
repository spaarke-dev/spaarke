using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Interactive;
using Sprk.Bff.Api.Services.Rules.Timeline;
using Sprk.Bff.Api.Tests.Services.Rules.Evaluation;
using Sprk.Bff.Api.Tests.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Tests.Services.Rules.Timeline;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Interactive;

/// <summary>spaarke-rules-engine-r1 task 408b-2: the open blocks a person's draft uses are the ones of the person's own read, for a candidate and for the closing of a Task alike.</summary>
[Trait("Category", "Unit")]
public sealed class DraftOpenBlocksTests
{
    /// <summary>A rule of the committed release that has here, beside its Tasks, one that the Action <see cref="Filed"/> adds to its open blocks.</summary>
    private const string Rule = "US-PAT-OA-NONFINAL";
    private const string Filed = "US.PAT.IDS.FILED";
    private static readonly Guid Right = Cand.Right;
    private static readonly Guid Earlier = Guid.Parse("a1000000-0000-4000-8000-0000000408bf");
    private static readonly Guid Drafted = Guid.Parse("a2000000-0000-4000-8000-0000000408bf");
    private static readonly string Block = EngineOpenBlockReaderTests.BlockOf(Earlier, Rule);
    private static readonly string Added = BlockKeys.Remedy(Block, "report");
    private static readonly EvaluationAction Action = new() { ActionId = Drafted.ToString("D"), TypeCode = Filed, BaseDate = new LocalDate(2026, 12, 7) };

    private const string Fixture = "patent-us-continuation";

    private static Task<EvaluationRig> RigAsync() => EvaluationRig.CreateAsync(release: EngineLeftOutTaskReaderTests.ReleaseWithALaterMember());

    private static async Task<OpenChoiceDoor> CreateAsync(Action<CallerDocket>? docket = null, EvaluationRig? rig = null)
    {
        var open = OpenChoiceDoor.Over(rig ?? await RigAsync(), Fixture);
        docket?.Invoke(open.Docket);
        return open;
    }

    private static void OpenBlock(CallerDocket docket)
    {
        docket.Action(Right, Earlier, Cand.Code, "2026-12-01");
        docket.Task(Right, Earlier, Rule, "ssp", "2027-03-01");
    }

    private static Task<InteractiveResult<DraftedPlan>> DraftAsync(OpenChoiceDoor open) => open.Service.DraftAsync(Action, Right, Cand.User(), CancellationToken.None);

    private static CreateTaskIntent? AddedIn(DraftedPlan draft) => draft.Plan.Intents.OfType<CreateTaskIntent>().SingleOrDefault(t => t.MemberKey == Added);

    /// <summary>What a draft says: its plan, by hash, and the facts it names.</summary>
    private static (string Hash, string Facts) Said(DraftedPlan draft) => (PlanJson.Hash(draft.Plan), string.Join(",", draft.UnavailableFacts));

    private static async Task<(string Hash, string Facts)> SaidAsync(Action<CallerDocket>? docket) => Said((await DraftAsync(await CreateAsync(docket))).Value!);

    // The two doors, by name.
    private static Task<TaskChoicePreview?> PreviewAsync(OpenChoiceDoor open, string door) => door == "candidate"
        ? open.Door.PreviewAsync(Action, Right, Cand.User(), Cand.Person, CancellationToken.None)
        : open.Closing.PreviewClosingAsync(Action, Right, Cand.User(), Cand.Person, CancellationToken.None);

    private static Task<TaskChoiceDoorAnswer> CheckAsync(OpenChoiceDoor open, string door, LeaveOutRequest asked) => door == "candidate"
        ? open.Door.CheckAsync([asked], Action, Right, Cand.User(), Cand.Person, CancellationToken.None)
        : open.Closing.CheckClosingAsync([asked], Action, Right, Cand.User(), Cand.Person, CancellationToken.None);

    // ── What counts ──

    [Theory(DisplayName = "408b-2 must-fire: a block that is open and readable is in the draft: the Task the Action adds to it is shown and can be left out, at both doors")]
    [InlineData("candidate")]
    [InlineData("closing")]
    public async Task AnOpenBlock_IsInTheDraft(string door)
    {
        var open = await CreateAsync(OpenBlock);

        var added = AddedIn((await DraftAsync(open)).Value!)!;

        var preview = (await PreviewAsync(open, door))!;

        var shown = preview.Tasks.Should().ContainSingle(t => t.TaskId == added.IntentId).Subject;
        (preview.CanLeaveOut, shown.CanBeLeftOut, shown.DueDate).Should().Be((true, true, "2026-12-21"));
        var answer = await CheckAsync(open, door, new LeaveOutRequest(shown.TaskId, shown.DueDate));
        answer.Outcome.Should().Be(TaskChoiceDoorOutcome.Accepted);
        answer.Entries.Should().ContainSingle().Which.Should().Match<TaskChoiceEntry>(e => e.BlockId == Block && e.MemberKey == Added);
        open.Docket.User.Writes.Should().BeEmpty();
        open.Writes.Should().BeEmpty();
    }

    [Theory(DisplayName = "408b-2 must-fire: the check reads the blocks again as the person: an entry that is not in the draft now has the one refusal of every entry that is not in it, at both doors")]
    [InlineData("candidate")]
    [InlineData("closing")]
    public async Task AnEntryThatIsNotInTheDraft_IsRefused(string door)
    {
        var task = Guid.Empty;
        var open = await CreateAsync(docket =>
        {
            docket.Action(Right, Earlier, Cand.Code, "2026-12-01");
            task = docket.Task(Right, Earlier, Rule, "ssp", "2027-03-01");
        });
        var shown = (await PreviewAsync(open, door))!.Tasks.Single(t => t.DueDate == "2026-12-21");
        open.Docket.Events.Unreadable.Add(task);

        var refused = await CheckAsync(open, door, new LeaveOutRequest(shown.TaskId, shown.DueDate));
        var unknown = await CheckAsync(open, door, new LeaveOutRequest("sha256:other", shown.DueDate));

        refused.Outcome.Should().Be(TaskChoiceDoorOutcome.NotAsPlanned);
        refused.Should().BeEquivalentTo(unknown);
        (await PreviewAsync(open, door))!.Tasks.Should().NotContain(t => t.TaskId == shown.TaskId);
    }

    [Theory(DisplayName = "408b-2 must-fire: the draft is made from the rows the person can read and from no other: with more rows stored it is the same plan, the same hash and the same named facts")]
    [InlineData("its only open Task")]
    [InlineData("the whole block")]
    [InlineData("one of two open Tasks")]
    public async Task TheDraft_IsOfTheReadableRows(string what)
    {
        void Docket(CallerDocket docket, bool there, bool readable)
        {
            var ids = new List<Guid>();
            docket.Action(Right, Earlier, Cand.Code, "2026-12-01");
            if (what == "one of two open Tasks" || what == "its only open Task")
                docket.Task(Right, Earlier, Rule, "ssp", "2027-03-01", what == "its only open Task" ? EventStatusCode.Completed : EventStatusCode.Open);
            else if (there)
                ids.Add(docket.Task(Right, Earlier, Rule, "ssp", "2027-03-01"));
            if (there)
                ids.Add(docket.Task(Right, Earlier, Rule, "bar", "2027-06-01"));
            if (!readable)
                docket.Events.Unreadable.UnionWith(ids);
        }

        var without = await SaidAsync(d => Docket(d, there: false, readable: true));
        var unread = await SaidAsync(d => Docket(d, there: true, readable: false));
        var read = await SaidAsync(d => Docket(d, there: true, readable: true));

        unread.Should().Be(without);
        if (what != "one of two open Tasks") // the block is open through the other one
            read.Hash.Should().NotBe(unread.Hash);
    }

    [Theory(DisplayName = "408b-2 must-fire: only a Task the application verified as the engine's of this right makes a block open")]
    [InlineData("not the engine's")]
    [InlineData("of another right, linked to this one")]
    public async Task ARowThatIsNotVerifiedForThisRight_MakesNoBlock(string what)
    {
        var said = await SaidAsync(docket =>
        {
            docket.Action(Right, Earlier, Cand.Code, "2026-12-01");
            if (what == "not the engine's")
                docket.Task(Right, Earlier, Rule, "ssp", "2027-03-01", sealedAs: false);
            else
                docket.Task(Cand.OtherRight, Earlier, Rule, "ssp", "2027-03-01", linked: Right);
        });

        said.Should().Be(await SaidAsync(null));
    }

    // ── What cannot be told ──

    [Theory(DisplayName = "408b-2 must-fire: a read that fails makes no draft, never one without blocks: no preview and an 'unavailable' check, at both doors")]
    [InlineData("the person's read")]
    [InlineData("the person's read is refused")]
    [InlineData("no user context")]
    [InlineData("the application's question")]
    [InlineData("no reader")]
    public async Task AReadThatFails_MakesNoDraft(string what)
    {
        var open = await CreateAsync(OpenBlock);
        switch (what)
        {
            case "the person's read": open.Docket.User.OnGet = _ => throw new TimeoutException(); break;
            case "the person's read is refused": open.Docket.User.OnGet = _ => DataverseUserResponse.Fail(403, DataverseUserClientErrorCodes.AccessDenied, "x"); break;
            case "no user context": open.Docket.User.OnGet = _ => DataverseUserResponse.Fail(401, DataverseUserClientErrorCodes.UserContextRequired, "x"); break;
            case "the application's question": open.Docket.Rows.Fault = new TimeoutException(); break;
        }

        var refused = what == "no reader"
            ? await OpenChoiceDoor.WithoutADocket(await RigAsync(), Fixture).DraftAsync(Action, Right, Cand.User(), CancellationToken.None)
            : await DraftAsync(open);

        refused.Value.Should().BeNull();
        (refused.Refusal!.Status, refused.Refusal.ErrorCode).Should().Be((503, InteractiveCodes.OpenBlocksUnavailable));
        if (what == "no reader")
            return;
        foreach (var door in new[] { "candidate", "closing" })
        {
            (await PreviewAsync(open, door)).Should().BeNull();
            (await CheckAsync(open, door, new LeaveOutRequest("sha256:other", "2026-12-21"))).Outcome.Should().Be(TaskChoiceDoorOutcome.Unavailable);
        }
    }

    [Theory(DisplayName = "408b-2 must-fire: more events than one read takes: the draft is made without blocks and names a fact that is not known, at both doors")]
    [InlineData("candidate")]
    [InlineData("closing")]
    public async Task TooManyEvents_AreSaid(string door)
    {
        var open = await CreateAsync(OpenBlock);
        var none = (await PreviewAsync(await CreateAsync(), door))!;
        open.Docket.User.OnGet = _ => DataverseUserResponse.Ok(200, JsonDocument.Parse("""{"value":[],"@Microsoft.Dynamics.CRM.morerecords":true}""").RootElement.Clone());

        var preview = (await PreviewAsync(open, door))!;

        preview.UnavailableFacts.Should().BeEquivalentTo([.. none.UnavailableFacts, "block.baseDate"]);
        (preview with { UnavailableFacts = [] }).Should().BeEquivalentTo(none with { UnavailableFacts = [] });
    }

    // ── The blocks themselves ──

    private static ActualEvent Row(Guid source, string member, string? block = null, int status = EventStatusCode.Open, bool? verified = true) => new(
        Guid.NewGuid(), Right, ActualEventKind.Task, "T", null, status, null, new LocalDate(2027, 3, 1), null, null, EngineStamped: true, Rule, 1, member, block ?? EngineOpenBlockReaderTests.BlockOf(source, Rule), source)
    { Verified = verified };

    private static ActualEvent ActionRow(Guid id, LocalDate date, bool? verified = null) => new(
        id, Right, ActualEventKind.Action, Cand.Code, null, EventStatusCode.Completed, date, null, null, null, false, null, null, null, null, null)
    { Verified = verified };

    [Theory(DisplayName = "408b-2: a block has the date of the Action that created it; not known when that Action cannot be read or is not verified, and never the date of a Task added to it later")]
    [InlineData("readable", true)]
    [InlineData("not_readable", false)]
    [InlineData("says it is the engine's and is not verified", false)]
    public void TheDateOfABlock_IsItsCreatingActions(string what, bool known)
    {
        var later = Guid.NewGuid();
        var events = new List<ActualEvent> { Row(later, Added, Block), ActionRow(later, new LocalDate(2026, 12, 7)), Row(Earlier, "ssp") };
        if (what != "not_readable")
            events.Add(ActionRow(Earlier, new LocalDate(2026, 12, 1), what == "readable" ? null : false));

        var block = InteractiveRulesService.OpenBlocksOf(events, Drafted).Should().ContainSingle().Subject;

        block.BaseDate.Should().Be(known ? new LocalDate(2026, 12, 1) : null);
        block.Members.Select(m => m.MemberKey).Should().BeEquivalentTo(Added, "ssp");
    }

    [Fact(DisplayName = "408b-2: what the drafted Action has created already is not there: its own blocks, and its own Tasks in other blocks, which still keep those open")]
    public void WhatTheDraftedActionCreated_IsNotThere()
    {
        var own = EngineOpenBlockReaderTests.BlockOf(Drafted, Rule);
        var blocks = InteractiveRulesService.OpenBlocksOf(
            [Row(Drafted, "ssp"), Row(Guid.NewGuid(), BlockKeys.Remedy(own, "report"), own), Row(Earlier, "ssp", status: EventStatusCode.Completed), Row(Drafted, Added, Block)], Drafted);

        blocks.Should().ContainSingle().Which.Should().Match<OpenBlock>(b => b.BlockId == Block && b.Members.Count == 1 && b.Members[0].MemberKey == "ssp");
    }

    [Fact(DisplayName = "408b-2: the module registers the reader the draft needs, for the request, as the drafting service is")]
    public void TheReader_IsRegistered()
    {
        var services = new ServiceCollection();

        services.AddRulesModule();

        foreach (var type in new[] { typeof(ActualEventReader), typeof(InteractiveRulesService) })
            services.Should().ContainSingle(d => d.ServiceType == type).Which.Lifetime.Should().Be(ServiceLifetime.Scoped);
        typeof(InteractiveRulesService).GetConstructors().Should().ContainSingle().Which.GetParameters().Should().Contain(p => p.ParameterType == typeof(ActualEventReader));
    }

    [Fact(DisplayName = "408b-2: the plan of a recorded Action is made without open blocks, and asks for no event")]
    public async Task ARecordedAction_AsksForNoEvent()
    {
        var rig = await RigAsync();
        rig.Rows.AddAction(Drafted, Filed, new DateTime(2026, 12, 7, 0, 0, 0, DateTimeKind.Utc));
        rig.Rows.LinkRight(Drafted, Right);
        var open = await CreateAsync(OpenBlock, rig);

        var preview = await open.Service.PreviewAsync(Drafted, new InteractivePreviewRequest(Right), Cand.User(), CancellationToken.None);

        preview.Value!.Intents.Should().NotContain(i => i.MemberKey == Added);
        open.Docket.User.Gets.Should().BeEmpty();
    }
}
