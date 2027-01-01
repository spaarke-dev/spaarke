using System.Text.Json;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Invariants;
using Spaarke.Rules.Data;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Intake;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Tests.Services.Rules.Execution;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Sprk.Bff.Api.Tests.Shared.Ip;
using Xunit;
using static Sprk.Bff.Api.Tests.Shared.Ip.InMemoryEntityWorld;

namespace Sprk.Bff.Api.Tests.Services.Rules.PreviewRun;

/// <summary>
/// <see cref="RulesEventPageReader"/>: the Actions and Tasks about a page of ordinary rights. A row that is not ordinary is a number, its facts are never asked for, and a row that cannot be
/// judged without the BFF says so.
/// </summary>
public class RulesEventPageReaderTests
{
    private const string Events = "sprk_event";
    private const string Secret = "a text no one may see";

    private static readonly Guid Right = Id(1);
    private static readonly Guid Family = Id(2);
    private static readonly Guid SecondRight = Id(3);
    private static readonly Guid OutsideRight = Id(4);
    private static readonly Guid Action = Id(5);
    private static readonly Guid EngineTask = Id(6);
    private static readonly Guid Person = Id(7);
    private static readonly Guid OrdinaryTeam = Id(8);
    private static readonly Guid SecureTeam = Id(9);
    private static readonly Guid Unit = Id(10);
    private static readonly Guid ActionType = Id(11);
    private static readonly Guid TaskType = Id(12);
    private static readonly Guid Other = Id(13);

    private static Guid Id(int n) => Guid.Parse($"a414c3a0-0000-4000-8000-{n:D12}");

    // ── What is read ────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task AnActionAndItsTask_AreRead_WithWhatCanBeSaidOfThem()
    {
        var page = await ReadAsync(World());

        page.LeftOut.Should().Be(0);
        page.LeftOutPerRight.Should().BeEmpty();
        page.LeftOutPerAction.Should().BeEmpty();
        page.Rows.Select(r => r.Id).Should().Equal(Action, EngineTask);

        var action = page.Rows[0];
        action.Standing.Should().Be(RulesRowStanding.Person);
        (action.RightId, action.TypeCode, action.IsActionKind, action.BaseDate).Should().Be((Right, "ACTION", true, new LocalDate(2026, 3, 1)));

        var task = page.Rows[1];
        task.Standing.Should().Be(RulesRowStanding.EngineSealAndHoldNotChecked);
        (task.RightId, task.TypeCode, task.IsActionKind, task.SourceActionId, task.MemberKey).Should().Be((Right, "TASK", false, Action, "due"));
        (task.DueDate, task.StateCode, task.StatusCode).Should().Be((new LocalDate(2026, 6, 1), 0, EventStatusCode.Open));
        task.CreatedOn.Should().Be(Instant.FromUtc(2026, 3, 2, 0, 0));
        EngineRowVersion.CreatingVersionOf(task.IntentKey, Action, task.RuleKey, 1, task.MemberKey, IntentKind.CreateTask).Should().Be(1);
    }

    [Fact]
    public async Task ARightWithoutRows_HasNone_AndNothingIsLeftOut()
    {
        var w = World();
        w.RemoveWhere(Events, _ => true);

        var page = await ReadAsync(w);

        page.Rows.Should().BeEmpty();
        page.LeftOut.Should().Be(0);
    }

    [Fact]
    public async Task APageWithoutRights_AsksForNoEvent()
    {
        var w = World();

        (await (await ReaderAsync(w)).ReadAsync(new IpFactPage([], [], 0), CancellationToken.None)).Rows.Should().BeEmpty();

        w.Queried.Should().NotContain(Events);
    }

    [Fact]
    public async Task EveryPageOfAnAnswer_IsRead()
    {
        var w = World();
        w.PageSize = 1;

        (await ReadAsync(w)).Rows.Should().HaveCount(2);
    }

    public static TheoryData<string> EventQueries() => new(["restriction", "facts", "types"]);

    [Theory]
    [MemberData(nameof(EventQueries))]
    public async Task AnAnswerThatIsCutOff_IsNoAnswer(string which)
    {
        var w = World();
        w.AnswerFault = (query, answer) =>
        {
            if (Kind(query) == which)
                answer.MoreRecords = true;
            return answer;
        };

        await FluentActions.Awaiting(() => ReadAsync(w)).Should().ThrowAsync<IpFactsNotReadException>();
    }

    [Fact]
    public async Task ADocketCandidate_IsNeitherRead_NorCounted()
    {
        var w = World();
        foreach (var column in new[] { RulesEventColumns.EngineRight, RulesEventColumns.RegardingRight })
            Ordinary(w, Guid.NewGuid(), (RulesEventColumns.TypeCode, "SYS.DOCKET_CANDIDATE"), (column, Ref("sprk_ipright", Right)));

        var page = await ReadAsync(w);

        page.Rows.Should().HaveCount(2);
        page.LeftOut.Should().Be(0);
    }

    // ── Who may be read ─────────────────────────────────────────────────────────────────────────

    /// <summary>What makes the Action, or the Task, a row that is not ordinary.</summary>
    private static readonly Dictionary<string, Action<InMemoryEntityWorld, Entity>> NotOrdinary = new()
    {
        ["Limited"] = (_, r) => r["sprk_accesspermission"] = Opt(AccessPermissionLevels.Limited),
        ["Restricted"] = (_, r) => r["sprk_accesspermission"] = Opt(AccessPermissionLevels.Restricted),
        ["an unknown level"] = (_, r) => r["sprk_accesspermission"] = Opt(7),
        ["the secure team"] = (_, r) => r["owningteam"] = Ref("team", SecureTeam),
        ["no owner"] = (_, r) => r.Attributes.Remove("owningteam"),
        ["no version"] = (_, r) => r.Attributes.Remove("versionnumber"),
        ["a matter"] = (_, r) => r["sprk_regardingmatter"] = Ref("sprk_matter", Other),
        ["a service request"] = (_, r) => r["sprk_regardingservicerequest"] = Ref("sprk_servicerequest", Other),
        ["another family"] = (_, r) => r["sprk_regardingipfamily"] = Ref("sprk_ipfamily", Other),
        ["a right outside the page"] = (_, r) => r["sprk_regardingipright"] = Ref("sprk_ipright", OutsideRight),
        ["an engine right outside the page"] = (_, r) => r["sprk_engineright"] = Ref("sprk_ipright", OutsideRight),
        ["a missing event"] = (_, r) => r["sprk_regardingevent"] = Ref(Events, Other),
        ["a missing source Action"] = (_, r) => r["sprk_sourceaction"] = Ref(Events, Other),
        ["itself"] = (_, r) => r["sprk_regardingevent"] = r.ToEntityReference(),
        ["an event under a matter"] = (w, r) =>
        {
            Ordinary(w, Other, ("sprk_regardingmatter", Ref("sprk_matter", Guid.NewGuid())));
            r["sprk_regardingevent"] = Ref(Events, Other);
        },
        ["an event under a family alone"] = (w, r) =>
        {
            Ordinary(w, Other, ("sprk_regardingipfamily", Ref("sprk_ipfamily", Family)));
            r["sprk_regardingevent"] = Ref(Events, Other);
        },
        ["an event that is Restricted"] = (w, r) =>
        {
            Ordinary(w, Other, ("sprk_accesspermission", Opt(AccessPermissionLevels.Restricted)));
            r["sprk_regardingevent"] = Ref(Events, Other);
        },
        ["two events in a loop"] = (w, r) =>
        {
            Ordinary(w, Other, ("sprk_regardingevent", r.ToEntityReference()));
            r["sprk_regardingevent"] = Ref(Events, Other);
        },
        ["too many events above it"] = (w, r) => r["sprk_regardingevent"] = Ref(Events, Above(w, RulesEventPageReader.MaxEventsAbove + 1)),
    };

    public static TheoryData<string> EveryWayNotToBeOrdinary() => new(NotOrdinary.Keys);

    [Theory]
    [MemberData(nameof(EveryWayNotToBeOrdinary))]
    public async Task ATaskThatIsNotOrdinary_IsANumber_AndItsFactsAreNotAskedFor(string how)
    {
        var w = World();
        var task = w.Row(Events, EngineTask);
        task[RulesEventColumns.ClosureGroup] = Secret;
        NotOrdinary[how](w, task);

        var page = await ReadAsync(w);

        page.Rows.Select(r => r.Id).Should().Equal(Action);
        page.LeftOut.Should().Be(1);
        page.LeftOutPerAction.Should().BeEquivalentTo(how == "a missing source Action" ? [] : new Dictionary<Guid, int> { [Action] = 1 });
        page.LeftOutPerRight.Should().BeEquivalentTo(how == "an engine right outside the page" ? [] : new Dictionary<Guid, int> { [Right] = 1 });
        FactsAskedOf(w).Should().NotContain(EngineTask);
        JsonSerializer.Serialize(page).Should().NotContain(EngineTask.ToString()).And.NotContain(Secret).And.NotContain(OutsideRight.ToString());
    }

    [Theory]
    [MemberData(nameof(EveryWayNotToBeOrdinary))]
    public async Task AnActionThatIsNotOrdinary_TakesItsTaskWithIt(string how)
    {
        var w = World();
        NotOrdinary[how](w, w.Row(Events, Action));

        var page = await ReadAsync(w);

        page.Rows.Should().BeEmpty();
        page.LeftOut.Should().Be(how == "a right outside the page" ? 1 : 2, "an Action about another right is not asked for; only its Task is");
        page.LeftOutPerAction.Should().BeEmpty("the Action is not in the page, and its id is not named");
        page.LeftOutPerRight.Keys.Should().Equal(Right);
        FactsAskedOf(w).Should().BeEmpty();
    }

    /// <summary>Both rights are in the page. Neither may look complete, so the row counts for both.</summary>
    [Theory]
    [InlineData("sprk_engineright", "sprk_regardingipright")]
    [InlineData("sprk_regardingipright", "sprk_engineright")]
    public async Task ATaskThatNamesTwoRightsOfThePage_IsLeftOut_AndCountsForBoth(string first, string second)
    {
        var w = World();
        var task = w.Row(Events, EngineTask);
        (task[first], task[second]) = (Ref("sprk_ipright", Right), Ref("sprk_ipright", SecondRight));

        var page = await ReadAsync(w);

        page.Rows.Select(r => r.Id).Should().Equal(Action);
        page.LeftOut.Should().Be(1);
        page.LeftOutPerRight.Should().BeEquivalentTo(new Dictionary<Guid, int> { [Right] = 1, [SecondRight] = 1 });
        FactsAskedOf(w).Should().NotContain(EngineTask);
    }

    [Fact]
    public async Task ATaskThatNamesASecondRightOfThePageNow_IsNotStored_AndCountsForBoth()
    {
        var w = World();
        var reader = await ReaderAsync(w);
        var page = await reader.ReadAsync(Rights(), CancellationToken.None);
        w.Row(Events, EngineTask)["sprk_regardingipright"] = Ref("sprk_ipright", SecondRight);

        var toStore = await reader.StillOrdinaryAsync(page, ToStore(Rights()), CancellationToken.None);

        toStore.Rows.Select(r => r.Id).Should().Equal(Action);
        toStore.LeftOut.Should().Be(1);
        toStore.LeftOutPerRight.Should().BeEquivalentTo(new Dictionary<Guid, int> { [Right] = 1, [SecondRight] = 1 });
    }

    /// <summary>The row's own rule holds too, whoever asks it.</summary>
    [Fact]
    public void AnEngineRowWithAnotherRightBesideIt_IsNotCheckedByItsOwnRule()
    {
        var w = World();
        var task = w.Row(Events, EngineTask);
        RulesEventRow.StandingOf(task, isActionKind: false, InMemoryEntityWorld.ApplicationIdentity).Should().Be(RulesRowStanding.EngineSealAndHoldNotChecked);

        task["sprk_regardingipright"] = Ref("sprk_ipright", SecondRight);

        RulesEventRow.StandingOf(task, isActionKind: false, InMemoryEntityWorld.ApplicationIdentity).Should().Be(RulesRowStanding.NotChecked);
    }

    /// <summary>A second link to a right that the shared list gets later is not compared with the page, so it is refused even where it names a right of the page.</summary>
    [Theory]
    [InlineData("sprk_regardingipright", true)]
    [InlineData("sprk_anotheripright", false)]
    public void OnlyTheKnownLinkToARight_MayStand(string column, bool stands) =>
        RulesEventPageReader.MayStand((column, "sprk_ipright"), Right, [Right], new Dictionary<Guid, Guid?> { [Right] = Family }).Should().Be(stands);

    public static TheoryData<string> EveryWayToStayOrdinary() => new(StillFine.Keys);

    private static readonly Dictionary<string, Action<InMemoryEntityWorld, Entity>> StillFine = new()
    {
        ["Standard"] = (_, r) => r["sprk_accesspermission"] = Opt(AccessPermissionLevels.Standard),
        ["a user as its owner"] = (_, r) =>
        {
            r.Attributes.Remove("owningteam");
            r["owninguser"] = Ref("systemuser", Person);
        },
        ["the right's own family"] = (_, r) => r["sprk_regardingipfamily"] = Ref("sprk_ipfamily", Family),
        ["an ordinary event"] = (w, r) =>
        {
            Ordinary(w, Other);
            r["sprk_regardingevent"] = Ref(Events, Other);
        },
        ["as many events above it as may be"] = (w, r) => r["sprk_regardingevent"] = Ref(Events, Above(w, RulesEventPageReader.MaxEventsAbove - 1)),
    };

    [Theory]
    [MemberData(nameof(EveryWayToStayOrdinary))]
    public async Task ARowThatIsOrdinary_IsRead(string how)
    {
        var w = World();
        StillFine[how](w, w.Row(Events, Action));

        (await ReadAsync(w)).Rows.Select(r => r.Id).Should().Equal(Action, EngineTask);
    }

    [Fact]
    public async Task ATaskOfTheAction_AboutARightOutsideThePage_IsOnlyCounted_ByItsAction()
    {
        var w = World();
        var elsewhere = Ordinary(w, Id(40), (RulesEventColumns.EngineRight, Ref("sprk_ipright", OutsideRight)), (RulesEventColumns.SourceAction, Ref(Events, Action)));

        var page = await ReadAsync(w);

        page.Rows.Should().HaveCount(2);
        (page.LeftOut, page.LeftOutPerAction[Action]).Should().Be((1, 1));
        page.LeftOutPerRight.Should().BeEmpty();
        FactsAskedOf(w).Should().NotContain(elsewhere.Id);
    }

    [Fact]
    public async Task ARowThatChangesBetweenTheTwoReads_IsLeftOut()
    {
        var w = World();
        w.QueryFault = query =>
        {
            if (Kind(query) == "facts")
                w.Row(Events, EngineTask)["versionnumber"] = 99L;
        };

        var page = await ReadAsync(w);

        page.Rows.Select(r => r.Id).Should().Equal(Action);
        page.LeftOut.Should().Be(1);
        w.Questions.Last(q => q.Table == Events).Rows.Should().Equal([Action], "the query itself asks for the version, so the changed facts are not even sent");
    }

    /// <summary>The event above the Task is read first, and a second time as a row the Action caused.</summary>
    [Fact]
    public async Task AnEventThatChangesAfterItWasJudged_IsNotReadAtItsNewVersion()
    {
        var w = World();
        var above = Ordinary(w, Other, ("sprk_regardingipright", Ref("sprk_ipright", Right)), ("sprk_sourceaction", Ref(Events, Action)));
        w.Row(Events, EngineTask)["sprk_regardingevent"] = above.ToEntityReference();
        w.QueryFault = query =>
        {
            if (query.Criteria.Conditions.Any(c => c.AttributeName == "sprk_sourceaction"))
                (above["sprk_accesspermission"], above["versionnumber"]) = (Opt(AccessPermissionLevels.Restricted), 2L);
        };

        var page = await ReadAsync(w);

        above["versionnumber"].Should().Be(2L);
        page.Rows.Select(r => r.Id).Should().NotContain(Other);
        w.Questions.Where(q => q.Columns.Contains(RulesEventColumns.IntentKey)).SelectMany(q => q.Rows).Should().NotContain(Other);
    }

    /// <summary>An event without a type is neither an Action nor a Task, unless the engine's own link names the right.</summary>
    [Fact]
    public async Task AnEventWithoutAType_IsNeitherRead_NorCounted_WhenOnlyAPersonFiledIt()
    {
        var w = World();
        Ordinary(w, Other, ("sprk_regardingipright", Ref("sprk_ipright", Right)));

        var page = await ReadAsync(w);

        page.Rows.Should().HaveCount(2);
        page.LeftOut.Should().Be(0);
    }

    [Fact]
    public async Task AnActionThatChangesBetweenTheTwoReads_TakesItsTaskWithIt()
    {
        var w = World();
        w.QueryFault = query =>
        {
            if (Kind(query) == "facts")
                w.Row(Events, Action)["versionnumber"] = 99L;
        };

        var page = await ReadAsync(w);

        page.Rows.Should().BeEmpty();
        page.LeftOut.Should().Be(2);
    }

    // ── What can be said of a row ───────────────────────────────────────────────────────────────

    /// <summary>A change to the engine Task, and whether the BFF still takes the row for the engine's when its seal is right.</summary>
    private static readonly Dictionary<string, (Action<Entity> Change, bool BffTrusts)> Changes = new()
    {
        ["made on behalf of a person"] = (r => r["createdonbehalfby"] = Ref("systemuser", Person), false),
        ["made for a person"] = (r => r["sprk_createdbyperson"] = Ref("systemuser", Person), false),
        ["made by a person"] = (r => r["createdby"] = Ref("systemuser", Person), false),
        ["another origin"] = (r => r["sprk_source"] = Opt(0), false),
        ["no rule key"] = (r => r.Attributes.Remove("sprk_rulekey"), false),
        ["no rule version"] = (r => r.Attributes.Remove("sprk_ruleversion"), false),
        ["no release"] = (r => r.Attributes.Remove("sprk_releaseid"), false),
        ["an empty content hash"] = (r => r["sprk_contenthash"] = " ", false),
        ["no type code"] = (r => r.Attributes.Remove("sprk_eventtypecode"), true),
        ["no member key"] = (r => r.Attributes.Remove("sprk_memberkey"), true),
        ["no type"] = (r => r.Attributes.Remove("sprk_eventtype_ref"), true),
        ["a type of another code"] = (r => r["sprk_eventtype_ref"] = Ref("sprk_eventtype_ref", ActionType), true),
        ["a type that is not there"] = (r => r["sprk_eventtype_ref"] = Ref("sprk_eventtype_ref", Other), true),
        ["the type of an Action"] = (r => (r["sprk_eventtypecode"], r["sprk_eventtype_ref"]) = ("ACTION", Ref("sprk_eventtype_ref", ActionType)), true),
        ["only a claim"] = (r => new[] { "sprk_eventtypecode", "sprk_eventtype_ref", "sprk_memberkey", "sprk_blockid", "sprk_duedate" }.ToList().ForEach(c => r.Attributes.Remove(c)), true),
        ["no intent key"] = (r => r.Attributes.Remove("sprk_intentkey"), true),
        ["the key of an Action from a candidate"] = (r => r["sprk_intentkey"] = "cand-action:0123", true),
        ["the key of a candidate"] = (r => r["sprk_intentkey"] = "cand:0123", true),
        ["the key of a candidate, in capitals"] = (r => r["sprk_intentkey"] = "CAND:0123", true),
        ["the key of an Action from a candidate, in capitals"] = (r => r["sprk_intentkey"] = "CAND-ACTION:0123", true),
        ["the same right beside it"] = (r => r["sprk_regardingipright"] = Ref("sprk_ipright", Right), true),
    };

    public static TheoryData<string> EveryChange() => new(Changes.Keys);

    [Theory]
    [MemberData(nameof(EveryChange))]
    public async Task AnEngineRow_IsTheEngines_OnlyWhereTheBffTakesItForThat(string what)
    {
        var w = World();
        var (change, bffTrusts) = Changes[what];
        var row = w.Row(Events, EngineTask);
        change(row);

        var task = (await ReadAsync(w)).Rows.Single(r => r.Id == EngineTask);

        EngineRowSeal.Verify(Copy(row).Sealed(), InMemoryEntityWorld.ApplicationIdentity).Verified.Should().Match<VerifiedEngineRow?>(v => (v != null) == bffTrusts);
        task.Standing.Should().Be(what == "the same right beside it" ? RulesRowStanding.EngineSealAndHoldNotChecked : RulesRowStanding.NotChecked);
    }

    /// <summary>The Action the engine records when a Task is completed: it has a type code and no member key.</summary>
    [Theory]
    [InlineData("as it is", true)]
    [InlineData("a member key", false)]
    [InlineData("a block", false)]
    [InlineData("the key of an Action from a candidate", false)]
    [InlineData("a type without a kind", false)]
    [InlineData("a type of an unknown kind", false)]
    public async Task AnActionOfTheEngine_IsTheEngines_WithoutAMemberKeyAndABlock(string what, bool engines)
    {
        var w = World();
        var row = w.Row(Events, EngineTask);
        (row["sprk_eventtypecode"], row["sprk_eventtype_ref"]) = ("ACTION", Ref("sprk_eventtype_ref", ActionType));
        row.Attributes.Remove("sprk_memberkey");
        row.Attributes.Remove("sprk_blockid");
        switch (what)
        {
            case "a member key": row["sprk_memberkey"] = "due"; break;
            case "a block": row["sprk_blockid"] = "block"; break;
            case "the key of an Action from a candidate": row["sprk_intentkey"] = "cand-action:0123"; break;
            case "a type without a kind": w.Row("sprk_eventtype_ref", ActionType).Attributes.Remove("sprk_catalogkind"); break;
            case "a type of an unknown kind": w.Row("sprk_eventtype_ref", ActionType)["sprk_catalogkind"] = Opt(7); break;
        }

        (await ReadAsync(w)).Rows.Single(r => r.Id == EngineTask).Standing.Should()
            .Be(engines ? RulesRowStanding.EngineSealAndHoldNotChecked : RulesRowStanding.NotChecked);
    }

    /// <summary>The list is made from the two shared ones in code: a column that one of them gets later is asked for and proven too.</summary>
    [Fact]
    public async Task EveryColumnThatFilesAnEvent_IsAskedForFirst_AndProven()
    {
        var w = World();
        await ReadAsync(w);
        var shared = RecordFilingLookups.ByTable[Events].Select(f => f.Column).Concat(CoreAncestorTaxonomy.CoreAncestorLookups.Select(l => l.LookupAttribute)).Distinct().ToList();

        shared.Should().Contain("sprk_regardingservicerequest").And.Contain("sprk_regardingmatter");
        IpFactReadList.ByTable[Events].Should().Contain(shared);
        w.Questions.First(q => q.Table == Events).Columns.Should().Contain(shared);
    }

    [Theory]
    [InlineData("sprk_rulekey")]
    [InlineData("sprk_memberkey")]
    [InlineData("sprk_blockid")]
    [InlineData("sprk_closuregroup")]
    [InlineData("sprk_intentkey")]
    [InlineData("sprk_engineversion")]
    [InlineData("sprk_calendarversion")]
    [InlineData("sprk_ruleversion")]
    [InlineData("sprk_releaseid")]
    [InlineData("sprk_contenthash")]
    public async Task APersonsRow_WithATraceOfTheEngine_IsNotAPersons(string column)
    {
        var w = World();
        w.Row(Events, Action)[column] = "x";

        (await ReadAsync(w)).Rows.Single(r => r.Id == Action).Standing.Should().Be(RulesRowStanding.NotChecked);
    }

    [Theory]
    [InlineData("the engine's origin")]
    [InlineData("the engine's link to the right")]
    [InlineData("a source Action")]
    public async Task APersonsRow_WithAnotherTraceOfTheEngine_IsNotAPersons(string trace)
    {
        var w = World();
        Ordinary(w, Other, ("sprk_regardingipright", Ref("sprk_ipright", Right)), ("sprk_eventtypecode", "ACTION"));
        var row = w.Row(Events, Action);
        switch (trace)
        {
            case "the engine's origin": row["sprk_source"] = Opt(5); break;
            case "the engine's link to the right": row["sprk_engineright"] = Ref("sprk_ipright", Right); break;
            case "a source Action": row["sprk_sourceaction"] = Ref(Events, Other); break;
        }

        (await ReadAsync(w)).Rows.Single(r => r.Id == Action).Standing.Should().Be(RulesRowStanding.NotChecked);
    }

    [Fact]
    public async Task WhereThisReaderSaysPerson_TheBffSeesNoClaimOfTheEngine()
    {
        var w = World();

        (await ReadAsync(w)).Rows.Single(r => r.Id == Action).Standing.Should().Be(RulesRowStanding.Person);
        EvaluateActionJobHandler.ClaimsEngine(w.Row(Events, Action)).Should().BeFalse();
    }

    [Fact]
    public async Task ATypeWithoutAKind_IsNotAnAnswer()
    {
        var w = World();
        w.Row("sprk_eventtype_ref", ActionType).Attributes.Remove("sprk_catalogkind");
        w.Row(Events, EngineTask).Attributes.Remove("sprk_eventtype_ref");

        (await ReadAsync(w)).Rows.Should().HaveCount(2).And.OnlyContain(r => r.IsActionKind == null);
    }

    /// <summary>These texts are stored in rows, so none of them may change.</summary>
    [Fact]
    public void TheTextsOfADocketCandidate_AreTheStoredOnes()
    {
        DocketCandidate.TypeCode.Should().Be("SYS.DOCKET_CANDIDATE");
        CandidateKey.ClaimPrefix.Should().Be("cand:");
        CandidateActionRecorder.ClaimPrefix.Should().Be("cand-action:");
        DataverseWebApiService.NoDocketCandidates.Should().Contain($"'{DocketCandidate.TypeCode}'", "it holds the code as text");
    }

    // ── Before a result is stored ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task WhatDidNotChange_MayBeStored()
    {
        var w = World();
        var reader = await ReaderAsync(w);
        var page = await reader.ReadAsync(Rights(), CancellationToken.None);

        var toStore = await reader.StillOrdinaryAsync(page, ToStore(Rights()), CancellationToken.None);

        toStore.Rows.Should().Equal(page.Rows);
        toStore.LeftOut.Should().Be(0);
    }

    [Theory]
    [MemberData(nameof(EveryWayNotToBeOrdinary))]
    public async Task AnActionThatIsNotOrdinaryNow_IsNotStored_AndNeitherIsItsTask(string how)
    {
        var w = World();
        var reader = await ReaderAsync(w);
        var page = await reader.ReadAsync(Rights(), CancellationToken.None);
        NotOrdinary[how](w, w.Row(Events, Action));

        var toStore = await reader.StillOrdinaryAsync(page, ToStore(Rights()), CancellationToken.None);

        toStore.Rows.Should().BeEmpty();
        (toStore.LeftOut, toStore.LeftOutPerRight[Right]).Should().Be((2, 2));
    }

    [Theory]
    [InlineData("changed")]
    [InlineData("gone")]
    public async Task ATaskThatIsNotAsItWas_IsNotStored(string how)
    {
        var w = World();
        var reader = await ReaderAsync(w);
        var page = await reader.ReadAsync(Rights(), CancellationToken.None);
        if (how == "gone")
            w.Remove(Events, EngineTask);
        else
            w.Row(Events, EngineTask)["versionnumber"] = 99L;

        var toStore = await reader.StillOrdinaryAsync(page, ToStore(Rights()), CancellationToken.None);

        toStore.Rows.Select(r => r.Id).Should().Equal(Action);
        toStore.LeftOutPerAction.Should().BeEquivalentTo(new Dictionary<Guid, int> { [Action] = 1 });
    }

    [Fact]
    public async Task AnActionThatChanged_IsNotStored_AndNeitherIsItsTask()
    {
        var w = World();
        var reader = await ReaderAsync(w);
        var page = await reader.ReadAsync(Rights(), CancellationToken.None);
        w.Row(Events, Action)["versionnumber"] = 99L;

        var toStore = await reader.StillOrdinaryAsync(page, ToStore(Rights()), CancellationToken.None);

        toStore.Rows.Should().BeEmpty();
        toStore.LeftOut.Should().Be(2);
    }

    [Fact]
    public async Task ARightThatMayNotBeStored_TakesItsRowsWithIt()
    {
        var w = World();
        var reader = await ReaderAsync(w);
        var page = await reader.ReadAsync(Rights(), CancellationToken.None);

        (await reader.StillOrdinaryAsync(page, new IpFactPageToStore([], [], 1), CancellationToken.None)).Rows.Should().BeEmpty();
    }

    [Fact]
    public async Task WithoutTheApplicationsOwnUser_ThereIsNoReader()
    {
        var proof = await IpFactProofWorld.OverAsync(World().Entities);

        FluentActions.Invoking(() => new RulesEventPageReader(proof, Guid.Empty, Team())).Should().Throw<ArgumentException>();
    }

    // ── The world ───────────────────────────────────────────────────────────────────────────────

    private static InMemoryEntityWorld World()
    {
        var w = new InMemoryEntityWorld();
        w.Add("businessunit", Unit, ("name", "Unit"));
        w.Add("team", SecureTeam, ("name", "Team"), ("businessunitid", Ref("businessunit", Unit)), ("teamtype", Opt(0)), ("isdefault", false));
        w.Add("sprk_eventtype_ref", ActionType, ("sprk_eventtypecode", "ACTION"), ("sprk_catalogkind", Opt(100000000)));
        w.Add("sprk_eventtype_ref", TaskType, ("sprk_eventtypecode", "TASK"), ("sprk_catalogkind", Opt(100000001)));
        AddActionAndTask(w);
        return w;
    }

    /// <summary>A person's Action about <see cref="Right"/>, and the Task the engine made from it.</summary>
    internal static void AddActionAndTask(InMemoryEntityWorld w)
    {
        Ordinary(w, Action, ("sprk_regardingipright", Ref("sprk_ipright", Right)), ("sprk_eventtypecode", "ACTION"), ("sprk_eventtype_ref", Ref("sprk_eventtype_ref", ActionType)),
            ("sprk_basedate", Day("2026-03-01")), ("sprk_source", Opt(0)), ("createdby", Ref("systemuser", Person)), ("createdon", Day("2026-03-01")));
        Ordinary(w, EngineTask, ("sprk_engineright", Ref("sprk_ipright", Right)), ("sprk_eventtypecode", "TASK"), ("sprk_eventtype_ref", Ref("sprk_eventtype_ref", TaskType)),
            ("sprk_source", Opt(5)), ("sprk_rulekey", "rule"), ("sprk_ruleversion", "1"), ("sprk_releaseid", "release"), ("sprk_contenthash", "hash"),
            ("sprk_sourceaction", Ref(Events, Action)), ("sprk_regardingevent", Ref(Events, Action)), ("sprk_memberkey", "due"), ("sprk_blockid", "block"),
            ("sprk_intentkey", IntentId.Compute(Action.ToString("D"), "rule", 1, IntentKind.CreateTask, "due")), ("sprk_duedate", Day("2026-06-01")),
            ("statecode", Opt(0)), ("statuscode", Opt(EventStatusCode.Open)), ("createdby", Ref("systemuser", InMemoryEntityWorld.ApplicationIdentity)), ("createdon", Day("2026-03-02")));
    }

    private static Entity Ordinary(InMemoryEntityWorld w, Guid id, params (string Column, object? Value)[] values)
    {
        var row = w.Add(Events, id, values);
        row["versionnumber"] = 1L;
        row["owningteam"] = Ref("team", OrdinaryTeam);
        return row;
    }

    /// <summary>So many events, one above the other; the lowest of them.</summary>
    private static Guid Above(InMemoryEntityWorld w, int count)
    {
        Guid? above = null;
        for (var i = 0; i < count; i++)
            above = Ordinary(w, Id(100 + i), ("sprk_regardingevent", above is { } id ? Ref(Events, id) : null)).Id;
        return above!.Value;
    }

    private static Entity Copy(Entity row)
    {
        var copy = new Entity(row.LogicalName, row.Id);
        foreach (var (column, value) in row.Attributes)
            copy[column] = value;
        return copy;
    }

    private static IpSecureTeamStatement Team() => new IpSecureTeamStatement.Team(Unit, "Unit", SecureTeam, "Team");

    private static IpFactPage Rights() => new([Item(Right, Family), Item(SecondRight, null)], [], 0);

    private static IpFactPageToStore ToStore(IpFactPage page) => new(page.Items, [], 0);

    private static IpFactPageItem Item(Guid right, Guid? family) => new(right, default, new HashSet<Guid> { right }, null, family);

    private static async Task<RulesEventPageReader> ReaderAsync(InMemoryEntityWorld w) => new(await IpFactProofWorld.OverAsync(w.Entities), InMemoryEntityWorld.ApplicationIdentity, Team());

    private static async Task<RulesEventPage> ReadAsync(InMemoryEntityWorld w) => await (await ReaderAsync(w)).ReadAsync(Rights(), CancellationToken.None);

    private static string Kind(QueryExpression query) => query.EntityName == "sprk_eventtype_ref" ? "types"
        : query.EntityName != Events ? "other"
        : query.ColumnSet.Columns.Contains(RulesEventColumns.IntentKey) ? "facts" : "restriction";

    /// <summary>The rows whose facts were asked for.</summary>
    private static IReadOnlyList<Guid> FactsAskedOf(InMemoryEntityWorld w) =>
        [.. w.Questions.Where(q => q.Table == Events && q.Columns.Contains(RulesEventColumns.IntentKey)).SelectMany(q => q.Named)];
}
