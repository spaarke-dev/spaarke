using Sprk.Bff.Api.Tests.TestInfrastructure;
using System.Globalization;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Rules.Catalog;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Evaluation;

/// <summary>
/// spaarke-rules-engine-r1 task 411c R3 S3: the engine's open-block reader. App-only, by <c>sprk_engineright</c>; every row K3-checked; the
/// block id recomputed, never trusted as stored; the timeline's grouping; whole or nothing (uac-r2 condition 4).
/// </summary>
public class EngineOpenBlockReaderTests
{
    internal static readonly Guid App = Guid.Parse("a99a0000-0000-4000-8000-0000000411c3");
    internal static readonly Guid Person = Guid.Parse("bee00000-0000-4000-8000-0000000411c3");
    internal static readonly Guid Right = Guid.Parse("41000000-0000-4000-8000-0000000411c3");
    private static readonly Guid OtherRight = Guid.Parse("42000000-0000-4000-8000-0000000411c3");
    private static readonly Guid EvaluatedAction = Guid.Parse("ac000000-0000-4000-8000-0000000411c3");
    private static readonly Guid PersonAction = Guid.Parse("ac100000-0000-4000-8000-0000000411c3");
    private const string RuleKey = "US.PAT.OA.RESPONSE";

    /// <summary>
    /// An engine block member as the engine creates it: stamps, the right, the recomputed block id, the CreateTask intent key of its source Action,
    /// created by the app for nobody.
    /// </summary>
    internal static Entity Member(
        Guid sourceAction, string member = "respond", int status = EventStatusCode.Open, Guid? right = null, string ruleKey = RuleKey, int version = 1,
        string? blockId = null, Guid? createdBy = null, DateTime? createdOn = null, DateTime? due = null, Guid? id = null)
    {
        var row = Stamped(id ?? Guid.NewGuid(), right ?? Right, ruleKey, version, createdBy);
        row[EngineEventColumns.SourceAction] = new EntityReference(EngineEventColumns.Table, sourceAction);
        row[EngineEventColumns.BlockId] = blockId ?? BlockOf(sourceAction, ruleKey, version);
        row[EngineEventColumns.MemberKey] = member;
        row[EngineEventColumns.IntentKey] = IntentId.Compute(sourceAction.ToString("D", CultureInfo.InvariantCulture), ruleKey, version, IntentKind.CreateTask, member);
        row[EventStateColumns.StatusCode] = new OptionSetValue(status);
        if (createdOn is { } created)
            row["createdon"] = created;
        if (due is { } d)
            row[EventStateColumns.DueDate] = d;
        return row.Sealed();
    }

    /// <summary>An engine Action (no block stamps) with its base date.</summary>
    internal static Entity EngineAction(Guid id, DateTime baseDate, Guid? right = null, Guid? createdBy = null)
    {
        var row = Stamped(id, right ?? Right, "SYS.COMPLETION", 1, createdBy);
        row[EngineEventColumns.BaseDate] = baseDate;
        return row.Sealed();
    }

    internal static string BlockOf(Guid action, string ruleKey = RuleKey, int version = 1) =>
        BlockKeys.BlockId(action.ToString("D", CultureInfo.InvariantCulture), ruleKey, version);

    private static Entity Stamped(Guid id, Guid right, string ruleKey, int version, Guid? createdBy)
    {
        var row = new Entity(EngineEventColumns.Table, id);
        row[EngineEventColumns.Source] = new OptionSetValue(EngineEventColumns.EngineSourceValue);
        row[EngineEventColumns.RuleKey] = ruleKey;
        row[EngineEventColumns.RuleVersion] = version.ToString(CultureInfo.InvariantCulture);
        row[EngineEventColumns.ReleaseId] = "2027.Q1-draft2";
        row[EngineEventColumns.ContentHash] = "sha256:abc";
        row[EngineEventColumns.EngineRight] = new EntityReference(EngineEventColumns.EngineRightTable, right);
        row[RunRecorder.CreatedByColumn] = new EntityReference("systemuser", createdBy ?? App);
        return row;
    }

    private sealed class Store
    {
        public List<Entity> Rows { get; } = [];

        public List<QueryExpression> Queries { get; } = [];

        public int? PageSizeOverride { get; set; }

        public Func<QueryExpression, Exception?>? Fault { get; set; }

        public Mock<IGenericEntityService> Mock { get; } = new(MockBehavior.Strict);

        public Mock<ILogger<EngineOpenBlockReader>> Logger { get; } = new();

        public Store()
        {
            Mock.Setup(e => e.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(App);
            Mock.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
                .Returns((QueryExpression q, CancellationToken _) =>
                {
                    Queries.Add(q);
                    if (Fault?.Invoke(q) is { } fault)
                        return Task.FromException<EntityCollection>(fault);

                    var matched = Rows.Where(r => q.Criteria.Conditions.All(c => Satisfies(r, c))).OrderBy(r => r.Id).ToList();
                    if (q.PageInfo is { Count: > 0 } paging)
                    {
                        var size = PageSizeOverride ?? paging.Count;
                        var page = matched.Skip((paging.PageNumber - 1) * size).Take(size).ToList();
                        return Task.FromResult(new EntityCollection(page) { MoreRecords = paging.PageNumber * size < matched.Count, PagingCookie = "c" });
                    }

                    return Task.FromResult(new EntityCollection(matched));
                });
        }

        private static bool Satisfies(Entity row, ConditionExpression condition) => (condition.Operator, condition.AttributeName) switch
        {
            (ConditionOperator.NotNull, _) => row.Attributes.TryGetValue(condition.AttributeName, out var value) && value is not null,
            (_, "sprk_eventid") => condition.Values.Contains(row.Id),
            _ => row.GetAttributeValue<EntityReference>(condition.AttributeName) is { } reference && condition.Values.Contains(reference.Id),
        };

        public EngineOpenBlockReader Reader() => new(Mock.Object, Logger.Object);

        public Task<EngineOpenBlocksResult> ReadAsync(Guid? evaluated = null, Instant? createdBefore = null, params Guid[] rights) =>
            Reader().ReadAsync(rights.Length == 0 ? [Right] : rights, evaluated ?? EvaluatedAction, createdBefore, CancellationToken.None);

        public IEnumerable<string> LoggedText() => Logger.Invocations
            .Where(i => i.Method.Name == nameof(ILogger.Log))
            .Select(i => i.Arguments[2]?.ToString() ?? "");
    }

    /// <summary>A person's Action: no engine stamp; its right is its <c>sprk_regardingipright</c> (none when <paramref name="right"/> is Guid.Empty).</summary>
    private static Entity PersonActionRow(Guid id, DateTime baseDate, Guid? right = null)
    {
        var row = new Entity(EngineEventColumns.Table, id);
        row[EngineEventColumns.BaseDate] = baseDate;
        row[RunRecorder.CreatedByColumn] = new EntityReference("systemuser", Person);
        if ((right ?? Right) is var r && r != Guid.Empty)
            row[EngineEventRegardingLock.RightColumn] = new EntityReference("sprk_ipright", r);
        return row;
    }

    [Fact(DisplayName = "411c S3: a block with an open trusted member is listed with its members, rule and the creating Action's base date; a finished block is not")]
    public async Task OpenBlocks_AreGroupedAsTheTimelineGroups()
    {
        var store = new Store();
        var finishedAction = Guid.NewGuid();
        store.Rows.AddRange([
            Member(PersonAction, "respond", due: new DateTime(2027, 3, 1)),
            Member(PersonAction, "extend", EventStatusCode.Completed),
            Member(finishedAction, "respond", EventStatusCode.Completed),
            Member(finishedAction, "extend", EventStatusCode.Cancelled),
            PersonActionRow(PersonAction, new DateTime(2026, 12, 1)),
        ]);

        var read = await store.ReadAsync();

        read.Outcome.Should().Be(EngineOpenBlocksOutcome.Ok);
        read.Excluded.Should().BeEmpty();
        var block = read.Blocks.Should().ContainSingle().Subject;
        block.BlockId.Should().Be(BlockOf(PersonAction));
        block.RuleKey.Should().Be(RuleKey);
        block.RuleVersion.Should().Be(1);
        block.BaseDate.Should().Be(new LocalDate(2026, 12, 1), "a person's creating Action is read by id for its base date");
        block.Members.Select(m => m.MemberKey).Should().Equal("extend", "respond");
        block.Members.Single(m => m.MemberKey == "respond").DueDate.Should().Be(new LocalDate(2027, 3, 1));
    }

    [Fact(DisplayName = "411c S3: the rows are read by sprk_engineright only (never sprk_regardingipright), with the K3 and block columns, paged in id order")]
    public async Task TheRead_IsByTheEngineStamp()
    {
        var store = new Store();
        store.Rows.Add(Member(PersonAction));

        await store.ReadAsync(rights: [Right, OtherRight]);

        var query = store.Queries.First();
        query.EntityName.Should().Be(EngineEventColumns.Table);
        query.Criteria.Conditions.Should().HaveCount(2);
        var condition = query.Criteria.Conditions.Single(c => c.AttributeName == EngineEventColumns.EngineRight);
        condition.Operator.Should().Be(ConditionOperator.In);
        condition.Values.Should().BeEquivalentTo(new object[] { Right, OtherRight });
        query.Criteria.Conditions.Should().ContainSingle(c => c.AttributeName == EngineEventColumns.BlockId && c.Operator == ConditionOperator.NotNull);
        query.ColumnSet.Columns.Should().Contain(EngineEventColumns.EngineRightReadColumns)
            .And.Contain([EngineEventColumns.BlockId, EngineEventColumns.MemberKey, EngineEventColumns.SourceAction, EngineEventColumns.IntentKey, EventStateColumns.StatusCode])
            .And.Contain(EngineRowSeal.ReadColumns, "task 405h: the check's columns, the regarding right among them");
        var type = query.LinkEntities.Should().ContainSingle().Subject;
        (type.LinkToEntityName, type.LinkFromAttributeName, type.JoinOperator, type.EntityAlias).Should().Be((EventTypeColumns.Table, EventTypeColumns.Table, JoinOperator.LeftOuter, EngineOpenBlockReader.TypeAlias));
        type.Columns.Columns.Should().Equal(EventTypeColumns.Kind);
        query.PageInfo.Count.Should().Be(EngineOpenBlockReader.PageSize);
        query.Orders.Should().ContainSingle(o => o.AttributeName == "sprk_eventid");
        store.Queries.SelectMany(q => q.Criteria.Conditions).Should().NotContain(c => c.AttributeName == EngineEventRegardingLock.RightColumn);
    }

    [Theory(DisplayName = "411c S3 K3: a row a person created, one created on someone's behalf or for a person, or with no engine right is left out and counted; it never opens a block")]
    [InlineData("person")]
    [InlineData("onbehalf")]
    [InlineData("forperson")]
    [InlineData("noright")]
    [InlineData("notstamped")]
    [InlineData("notverified")] // task 405h: one changed stamp
    public async Task UntrustedRows_AreLeftOutAndCounted(string forgery)
    {
        var store = new Store();
        var closedAction = Guid.NewGuid();
        store.Rows.Add(Member(closedAction, "respond", EventStatusCode.Completed));
        var forged = Member(closedAction, "extend", EventStatusCode.Open, createdBy: forgery == "person" ? Person : null);
        switch (forgery)
        {
            case "onbehalf": forged[RunRecorder.CreatedOnBehalfByColumn] = new EntityReference("systemuser", Person); break;
            case "forperson": forged[RecordCreatorPersonColumn.LogicalName] = new EntityReference("systemuser", Person); break;
            case "notverified": forged[EngineEventColumns.ReleaseId] = "another-release"; break;
            case "notstamped": forged[EngineEventColumns.Source] = new OptionSetValue(0); break;
        }

        store.Rows.Add(forged);
        if (forgery == "noright")
        {
            // A trusted row with no right is not returned by the query; the store ignoring the condition must not widen the set.
            forged.Attributes.Remove(EngineEventColumns.EngineRight);
            forged.Sealed();
            store.Mock.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new EntityCollection([forged, store.Rows[0]]));
        }

        var read = await store.ReadAsync();

        read.Outcome.Should().Be(EngineOpenBlocksOutcome.Ok);
        read.Blocks.Should().BeEmpty("the only open member is untrusted, and an untrusted row never makes a block open");
        read.Excluded.Should().Equal(new Dictionary<string, int> { [forgery == "notverified" ? Sprk.Bff.Api.Services.Rules.Execution.Core.ExecutorCodes.SealRefused : EngineOpenBlockCodes.Untrusted] = 1 });
    }

    [Fact(DisplayName = "411c S3: a trusted row whose engine right is not asked for (the store ignored the condition) is left out and counted")]
    public async Task ARowOfAnotherRight_IsLeftOut()
    {
        var store = new Store();
        var other = Member(PersonAction, right: OtherRight);
        store.Mock.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>())).ReturnsAsync(new EntityCollection([other]));

        var read = await store.ReadAsync();

        read.Blocks.Should().BeEmpty();
        read.Excluded.Should().Equal(new Dictionary<string, int> { [EngineOpenBlockCodes.OtherRight] = 1 });
    }

    [Fact(DisplayName = "411c S3: sprk_blockid is recomputed, never trusted as stored: a mismatch is left out and counted, and opens no block")]
    public async Task AStoredBlockIdThatIsNotTheRecomputedOne_IsLeftOut()
    {
        var store = new Store();
        var closedAction = Guid.NewGuid();
        store.Rows.Add(Member(closedAction, "respond", EventStatusCode.Completed));

        // An open row naming the finished block, with its own source Action, rule and version: its stored id is not BlockId of its stamps.
        store.Rows.Add(Member(PersonAction, "respond", EventStatusCode.Open, blockId: BlockOf(closedAction)));

        // An open row whose stored id was edited to another value.
        store.Rows.Add(Member(Guid.NewGuid(), "respond", EventStatusCode.Open, blockId: "edited"));

        var read = await store.ReadAsync();

        read.Blocks.Should().BeEmpty();
        read.Excluded.Should().Equal(new Dictionary<string, int> { [EngineOpenBlockCodes.BlockIdMismatch] = 2 });
    }

    [Fact(DisplayName = "411c S3: a remedy member is kept in the block a recomputed member anchors, with that block's base date; an unanchored one is left out and counted")]
    public async Task RemedyMembers_AreAnchoredByTheirBlock()
    {
        var store = new Store();
        var later = Guid.NewGuid();
        var block = BlockOf(PersonAction);
        store.Rows.Add(Member(PersonAction, "respond", EventStatusCode.Completed));
        store.Rows.Add(PersonActionRow(PersonAction, new DateTime(2026, 11, 2)));

        // The remedy is filed under the Action that activated it (later), so its block id is not BlockId(later, ...): it is anchored instead.
        store.Rows.Add(Member(later, BlockKeys.Remedy(block, "extend"), EventStatusCode.Open, blockId: block));

        // A remedy naming a block with no member: left out.
        var orphan = BlockOf(Guid.NewGuid());
        store.Rows.Add(Member(later, BlockKeys.Remedy(orphan, "extend"), EventStatusCode.Open, blockId: orphan));

        var read = await store.ReadAsync();

        var open = read.Blocks.Should().ContainSingle().Subject;
        open.BlockId.Should().Be(block);
        open.BaseDate.Should().Be(new LocalDate(2026, 11, 2), "the block's base date is its creating Action's, not the remedy's");
        open.Members.Select(m => m.MemberKey).Should().Equal("respond", BlockKeys.Remedy(block, "extend"));
        read.Excluded.Should().Equal(new Dictionary<string, int> { [EngineOpenBlockCodes.RemedyUnanchored] = 1 });
    }

    [Theory(DisplayName = "411c S3: a trusted row with a block id and no member key, an unreadable version or no source Action is left out and counted")]
    [InlineData("nomember")]
    [InlineData("version")]
    [InlineData("nosource")]
    public async Task UnreadableRows_AreLeftOut(string shape)
    {
        var store = new Store();
        var row = Member(PersonAction);
        switch (shape)
        {
            case "nomember": row.Attributes.Remove(EngineEventColumns.MemberKey); break;
            case "version": row[EngineEventColumns.RuleVersion] = "1.0"; break;
            case "nosource": row.Attributes.Remove(EngineEventColumns.SourceAction); break;
        }

        store.Rows.Add(row.Sealed());

        var read = await store.ReadAsync();

        read.Blocks.Should().BeEmpty();
        read.Excluded.Should().Equal(new Dictionary<string, int> { [EngineOpenBlockCodes.Unreadable] = 1 });
    }

    [Fact(DisplayName = "411c S3: a trusted engine creating Action of the right gives its block's base date, read by id with its K3 columns")]
    public async Task AnEngineCreatingAction_GivesTheBaseDate()
    {
        var store = new Store();
        var engineAction = Guid.NewGuid();
        store.Rows.Add(EngineAction(engineAction, new DateTime(2027, 1, 15)));
        store.Rows.Add(Member(engineAction));

        var read = await store.ReadAsync();

        read.Blocks.Single().BaseDate.Should().Be(new LocalDate(2027, 1, 15));
        read.Excluded.Should().BeEmpty("an Action has no block id: it is not a member candidate");
        var byId = store.Queries.Should().HaveCount(2).And.Subject.Last();
        byId.Criteria.Conditions.Should().ContainSingle(c => c.AttributeName == "sprk_eventid" && c.Operator == ConditionOperator.In);
        byId.ColumnSet.Columns.Should().Contain(EngineEventColumns.EngineRightReadColumns).And.Contain([EngineEventColumns.BaseDate, EngineEventRegardingLock.RightColumn]);
    }

    [Theory(DisplayName = "411c S3: a creating Action of no asked right (an untrusted or other-right engine Action; a person's Action on another right or none) gives no base date, counted")]
    [InlineData("person")]
    [InlineData("otherright")]
    [InlineData("personotherright")]
    [InlineData("personnoright")]
    [InlineData("notverified")] // task 405h: the base date changed
    public async Task AnUntrustedCreatingAction_GivesNoBaseDate(string shape)
    {
        var store = new Store();
        var creating = Guid.NewGuid();
        store.Rows.Add(shape switch
        {
            "person" => EngineAction(creating, new DateTime(2027, 1, 15), createdBy: Person),
            "otherright" => EngineAction(creating, new DateTime(2027, 1, 15), right: OtherRight),
            "personotherright" => PersonActionRow(creating, new DateTime(2027, 1, 15), OtherRight),
            _ => PersonActionRow(creating, new DateTime(2027, 1, 15), Guid.Empty),
        });
        if (shape == "notverified")
        {
            store.Rows[0] = EngineAction(creating, new DateTime(2027, 1, 15));
            store.Rows[0][EngineEventColumns.BaseDate] = new DateTime(2027, 2, 15);
        }

        store.Rows.Add(Member(creating));

        var read = await store.ReadAsync();

        read.Blocks.Single().BaseDate.Should().BeNull("an untrusted base date is never used; the remedy that needs it reports the missing fact");
        read.Excluded.Should().Equal(new Dictionary<string, int> { [EngineOpenBlockCodes.BaseDateUntrusted] = 1 });
        store.LoggedText().Count(l => l.StartsWith("[RULES-SEAL]", StringComparison.Ordinal) && l.Contains(creating.ToString())).Should().Be(shape == "notverified" ? 1 : 0);
    }

    [Fact(DisplayName = "411c S3: a listed block whose creating Action is not found by id has no base date, counted; a closed block's creating Action is not read")]
    public async Task AMissingCreatingAction_IsCounted()
    {
        var store = new Store();
        var gone = Guid.NewGuid();
        store.Rows.Add(Member(gone));
        store.Rows.Add(Member(Guid.NewGuid(), status: EventStatusCode.Completed)); // a finished block whose Action is gone too: not listed, not read

        var read = await store.ReadAsync();

        read.Blocks.Single().BaseDate.Should().BeNull();
        read.Excluded.Should().Equal(new Dictionary<string, int> { [EngineOpenBlockCodes.CreatingActionMissing] = 1 });
        store.Queries.Last().Criteria.Conditions.Single(c => c.AttributeName == "sprk_eventid").Values.Should().Equal(gone);
    }

    [Fact(DisplayName = "411c S3: claim rows (a member key, no block id) and an Action-kind row carrying a block id are not members, and not counted")]
    public async Task RowsThatAreNotMembers_AreNotReadOrCounted()
    {
        var store = new Store();
        store.Rows.Add(PersonActionRow(PersonAction, new DateTime(2026, 11, 30)));
        store.Rows.Add(Member(PersonAction));

        var claim = Member(Guid.NewGuid(), "close:respond");
        claim.Attributes.Remove(EngineEventColumns.BlockId);
        store.Rows.Add(claim);

        // A watch's lapse Action: carries its block's id, filed under the TaskMissed Action, of an Action-kind event type.
        var lapse = Member(Guid.NewGuid(), "US.PAT.LAPSE", blockId: BlockOf(PersonAction));
        lapse[EngineOpenBlockReader.KindColumn] = new AliasedValue(EventTypeColumns.Table, EventTypeColumns.Kind, new OptionSetValue((int)EventTypeCatalogKind.Action));
        store.Rows.Add(lapse);

        var read = await store.ReadAsync();

        read.Blocks.Single().Members.Select(m => m.MemberKey).Should().Equal("respond");
        read.Excluded.Should().BeEmpty();
    }

    [Fact(DisplayName = "411c S3 condition 4: an open member Task a person re-typed to an Action-kind type still keeps its block open")]
    public async Task AReTypedMemberTask_KeepsItsBlockOpen()
    {
        var store = new Store();
        store.Rows.Add(Member(PersonAction, "respond", EventStatusCode.Completed));
        var retyped = Member(PersonAction, "extend");
        retyped[EngineOpenBlockReader.KindColumn] = new AliasedValue(EventTypeColumns.Table, EventTypeColumns.Kind, new OptionSetValue((int)EventTypeCatalogKind.Action));
        store.Rows.Add(retyped);

        var read = await store.ReadAsync();

        read.Blocks.Single().Members.Select(m => m.MemberKey).Should().Equal("extend", "respond");
    }

    [Fact(DisplayName = "411c S3 (uac-r2 pass 1 F2): a block held open only by the evaluated Action's own remedy stays listed without it, and its re-evaluation plans that remedy with the Task's own key (recalculation matches it, never Superseded)")]
    public async Task ABlockHeldOpenByTheOwnRemedy_StaysListed_AndTheRemedyIsPlannedAgain()
    {
        const string nonFinal = "US-PAT-OA-NONFINAL";
        var store = new Store();
        var block = BlockOf(PersonAction, nonFinal);
        store.Rows.Add(Member(PersonAction, "ssp", EventStatusCode.Completed, ruleKey: nonFinal));
        store.Rows.Add(PersonActionRow(PersonAction, new DateTime(2026, 11, 30)));
        var ownRemedy = Member(EvaluatedAction, BlockKeys.Remedy(block, "report"), ruleKey: nonFinal, blockId: block,
            createdOn: new DateTime(2027, 1, 10, 9, 0, 1, DateTimeKind.Utc));
        store.Rows.Add(ownRemedy);

        // As recalculation reads it: as at the Action's run, whose instant is taken before its plan created the remedy (uac-r2 pass 2).
        var read = await store.ReadAsync(createdBefore: Instant.FromUtc(2027, 1, 10, 9, 0));

        var open = read.Blocks.Should().ContainSingle("the evaluated Action's own open remedy holds the block open, though created after the run").Subject;
        open.BlockId.Should().Be(block);
        open.Members.Select(m => m.MemberKey).Should().Equal(["ssp"], "the Action's own remedy is not listed as already there");

        var plan = Evaluator.Evaluate(new EvaluationContext
        {
            Action = new EvaluationAction
            {
                ActionId = EvaluatedAction.ToString("D", CultureInfo.InvariantCulture),
                TypeCode = "US.PAT.INTERVIEW.HELD",
                BaseDate = new LocalDate(2027, 1, 10),
                Facts = FactSnapshot.Empty,
            },
            Facts = FactSnapshot.Create([
                new KeyValuePair<string, FactValue>("asset.office.st3Code", FactValue.OfText("US")),
                new KeyValuePair<string, FactValue>("asset.ipType", FactValue.OfText("PATENT"))]),
            Rules = [CompiledRule.Compile(RuleJson.Parse(NonFinalWithInterviewReport()))],
            Settings = new EvaluationSettings { EngineVersion = "1.0.0", Release = "test-release.1" },
            AsOf = new LocalDate(2027, 1, 10),
            CalendarKnownAt = Instant.FromUtc(2027, 1, 10, 0, 0),
            OpenBlocks = read.Blocks,
        });

        // RecalculationService matches a planned CreateTask to the Action's Task by (rule key, member key), and claims by intent id.
        var remedy = plan.Intents.OfType<CreateTaskIntent>().Should().ContainSingle().Subject;
        (remedy.Rule.RuleKey, remedy.MemberKey).Should().Be((nonFinal, BlockKeys.Remedy(block, "report")));
        remedy.IntentId.Should().Be(ownRemedy.GetAttributeValue<string>(EngineEventColumns.IntentKey));
    }

    [Fact(DisplayName = "411c-3 H-1 (must fire): a TaskMissed Action's regarded member keeps its block listed though the sweep closed it, and its on-missed remedy is planned for that block only")]
    public async Task TheRegardedMissedMember_KeepsItsBlock_AndItsRemedyFiresThereOnly()
    {
        const string nonFinal = "US-PAT-OA-NONFINAL";
        var store = new Store();
        var otherAction = Guid.NewGuid();
        var missedBlock = BlockOf(PersonAction, nonFinal);
        var otherBlock = BlockOf(otherAction, nonFinal);

        // The missed ssp Task, closed as missed by the sweep (its block's only member), and another block's ssp, still open.
        var missed = Member(PersonAction, "ssp", EventStatusCode.Closed, ruleKey: nonFinal, due: new DateTime(2027, 3, 9));
        store.Rows.AddRange([
            missed,
            Member(otherAction, "ssp", EventStatusCode.Open, ruleKey: nonFinal, due: new DateTime(2027, 5, 1)),
            PersonActionRow(PersonAction, new DateTime(2026, 12, 9)),
            PersonActionRow(otherAction, new DateTime(2027, 2, 1)),
        ]);

        var unregarded = await store.ReadAsync();
        unregarded.Blocks.Select(b => b.BlockId).Should().Equal([otherBlock], "read as stored, the closed missed Task opens nothing");

        var read = await store.Reader().ReadAsync([Right], EvaluatedAction, null, missed.Id, CancellationToken.None);

        read.Outcome.Should().Be(EngineOpenBlocksOutcome.Ok);
        read.Blocks.Select(b => b.BlockId).Should().BeEquivalentTo([missedBlock, otherBlock]);
        read.Blocks.Single(b => b.BlockId == missedBlock).Members.Select(m => m.MemberKey).Should().Equal(["ssp"]);
        read.Regarded.Should().Be(new EngineRegardedMember(missedBlock, "ssp"), "the regarding is the read's own classification of the member");
        unregarded.Regarded.Should().BeNull("none was asked");

        var regarding = new ActionRegarding { BlockId = missedBlock, MemberKey = "ssp", Outcome = ContentCompletionOutcome.Missed };
        var plan = EvaluateTaskMissed(read.Blocks, regarding);
        var remedy = plan.Intents.OfType<CreateTaskIntent>().Should().ContainSingle("the remedy fires for the missed member's block only").Subject;
        remedy.MemberKey.Should().Be(BlockKeys.Remedy(missedBlock, "revival"));
        remedy.DueDate.Should().Be(new LocalDate(2027, 5, 9), "anchored on the missed member's own due date (2027-03-09 + 2 months)");

        EvaluateTaskMissed(read.Blocks, regarding: null).Intents.OfType<CreateTaskIntent>().Should().BeEmpty("with no regarding nothing fires (H-1 before)");
        EvaluateTaskMissed(unregarded.Blocks, regarding).Intents.OfType<CreateTaskIntent>().Should().BeEmpty("without the regarded read the block is not there to remedy");
    }

    [Fact(DisplayName = "411c-3 H-1 (must not fire): a regarded id that is not a trusted member (a person's row) opens nothing")]
    public async Task ARegardedUntrustedRow_OpensNothing()
    {
        var store = new Store();
        var forged = Member(PersonAction, "ssp", EventStatusCode.Closed, createdBy: Person);
        store.Rows.AddRange([forged, PersonActionRow(PersonAction, new DateTime(2026, 12, 9))]);

        var read = await store.Reader().ReadAsync([Right], EvaluatedAction, null, forged.Id, CancellationToken.None);

        read.Blocks.Should().BeEmpty();
        read.Regarded.Should().BeNull("a row the read leaves out is never regarded");
    }

    private static OutcomePlan EvaluateTaskMissed(IReadOnlyList<OpenBlock> blocks, ActionRegarding? regarding) => Evaluator.Evaluate(new EvaluationContext
    {
        Action = new EvaluationAction
        {
            ActionId = EvaluatedAction.ToString("D", CultureInfo.InvariantCulture),
            TypeCode = "SYS.TASK.MISSED",
            BaseDate = new LocalDate(2027, 3, 9),
            Regarding = regarding,
            Facts = FactSnapshot.Empty,
        },
        Facts = FactSnapshot.Create([
            new KeyValuePair<string, FactValue>("asset.office.st3Code", FactValue.OfText("US")),
            new KeyValuePair<string, FactValue>("asset.ipType", FactValue.OfText("PATENT"))]),
        Rules = [CompiledRule.Compile(RuleJson.Parse(NonFinalWithMissedRevival()))],
        Settings = new EvaluationSettings { EngineVersion = "1.0.0", Release = "test-release.1" },
        AsOf = new LocalDate(2027, 3, 10),
        CalendarKnownAt = Instant.FromUtc(2027, 3, 10, 0, 0),
        OpenBlocks = blocks,
    });

    /// <summary>The spike non-final rule with an on-missed remedy anchored on the missed member's due date (the schema example's shape).</summary>
    private static string NonFinalWithMissedRevival()
    {
        var rule = JsonNode.Parse(NonFinalWithInterviewReport())!.AsObject();
        rule["members"]!.AsArray().Add(JsonNode.Parse("""
            { "key": "revival", "taskType": "PAT.REVIVAL.REVIEW", "class": "Recommended", "closureGroup": "RESPONSE", "closeMode": "quick",
              "activation": { "on": "missed", "member": "ssp" }, "gate": "Auto",
              "formula": [ { "op": "anchor", "kind": "memberDate", "member": "ssp", "date": "due", "basis": "rolled" }, { "op": "plus", "period": "P2M" }, { "op": "roll", "mode": "none" } ] }
            """));
        return rule.ToJsonString();
    }

    /// <summary>The spike non-final rule with an on-action remedy (the shape <c>RemedyAndFictionTests</c> uses).</summary>
    private static string NonFinalWithInterviewReport()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, ".git")) && !File.Exists(Path.Combine(dir.FullName, ".git")))
            dir = dir.Parent;
        var rule = JsonNode.Parse(File.ReadAllText(Path.Combine(dir!.FullName, "content", "docketing", "drafts", "spike", "US", "US-PAT-OA-NONFINAL.json")))!.AsObject();
        rule["members"]!.AsArray().Add(JsonNode.Parse("""
            { "key": "report", "taskType": "PAT.REPORT.CLIENT", "class": "Optional", "closureGroup": "RESPONSE", "closeMode": "quick",
              "activation": { "on": "action", "actionTypeCode": "US.PAT.INTERVIEW.HELD" }, "gate": "Auto",
              "formula": [ { "op": "anchor", "kind": "actionBaseDate" }, { "op": "plus", "period": "P14D" }, { "op": "roll", "mode": "none" } ] }
            """));
        return rule.ToJsonString();
    }

    [Fact(DisplayName = "411c S3: a Task whose rule version recalculation re-stamped keeps its block, by the version that created it (intent key)")]
    public async Task AReStampedTask_KeepsItsBlock()
    {
        var store = new Store();
        store.Rows.Add(PersonActionRow(PersonAction, new DateTime(2026, 11, 30)));
        store.Rows.Add(Member(PersonAction, "respond", EventStatusCode.Completed));
        var moved = Member(PersonAction, "extend");
        moved[EngineEventColumns.RuleVersion] = "2"; // recalculation re-stamps the version; never the block id or the intent key
        moved.Sealed();
        store.Rows.Add(moved);

        var read = await store.ReadAsync();

        var block = read.Blocks.Should().ContainSingle().Subject;
        (block.BlockId, block.RuleVersion).Should().Be((BlockOf(PersonAction), 1));
        block.Members.Select(m => m.MemberKey).Should().Equal("extend", "respond");
        read.Excluded.Should().BeEmpty();
    }

    [Fact(DisplayName = "411c S3: a row whose intent key is not its source Action's CreateTask id for any version is left out and counted")]
    public async Task AnIntentKeyThatIsNotTheRowsOwn_IsLeftOut()
    {
        var store = new Store();
        var row = Member(PersonAction);
        row[EngineEventColumns.IntentKey] = "sha256:edited";
        store.Rows.Add(row.Sealed());

        var read = await store.ReadAsync();

        read.Blocks.Should().BeEmpty();
        read.Excluded.Should().Equal(new Dictionary<string, int> { [EngineOpenBlockCodes.IdentityMismatch] = 1 });
    }

    [Fact(DisplayName = "411c S3: a remedy the evaluated Action filed in another block (created after its run, as its own plan creates it) is not that block's member for its evaluation; another Action's remedy created after createdBefore is not either")]
    public async Task RemediesFiledByTheEvaluatedActionOrLater_AreNotMembers()
    {
        var store = new Store();
        var block = BlockOf(PersonAction);
        store.Rows.Add(PersonActionRow(PersonAction, new DateTime(2026, 11, 1)));
        store.Rows.Add(Member(PersonAction, "respond", createdOn: new DateTime(2026, 11, 1, 10, 0, 0, DateTimeKind.Utc)));

        // The evaluated Action's run instant is 2026-12-01 12:00; its plan creates its remedy after that.
        store.Rows.Add(Member(EvaluatedAction, BlockKeys.Remedy(block, "extend"), blockId: block, createdOn: new DateTime(2026, 12, 1, 12, 0, 1, DateTimeKind.Utc)));
        var later = Guid.NewGuid();
        store.Rows.Add(Member(later, BlockKeys.Remedy(block, "petition"), blockId: block, createdOn: new DateTime(2026, 12, 20, 10, 0, 0, DateTimeKind.Utc)));

        var own = await store.ReadAsync();
        own.Blocks.Single().Members.Select(m => m.MemberKey).Should().Equal("respond", BlockKeys.Remedy(block, "petition"));

        var asOfRun = await store.ReadAsync(createdBefore: Instant.FromUtc(2026, 12, 1, 12, 0));
        asOfRun.Blocks.Single().Members.Select(m => m.MemberKey).Should().Equal("respond");

        var another = await store.ReadAsync(evaluated: later);
        another.Blocks.Single().Members.Select(m => m.MemberKey).Should().Equal("respond", BlockKeys.Remedy(block, "extend"));
    }

    [Fact(DisplayName = "411c S3: the blocks the evaluated Action created are not its open blocks; createdBefore leaves out blocks created at or after it")]
    public async Task TheEvaluationScope_LeavesOutOwnAndLaterBlocks()
    {
        var store = new Store();
        var earlier = Guid.NewGuid();
        var later = Guid.NewGuid();
        store.Rows.Add(Member(EvaluatedAction, createdOn: new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc)));
        store.Rows.Add(Member(earlier, createdOn: new DateTime(2026, 11, 1, 10, 0, 0, DateTimeKind.Utc)));
        store.Rows.Add(Member(later, createdOn: new DateTime(2026, 12, 20, 10, 0, 0, DateTimeKind.Utc)));

        var all = await store.ReadAsync();
        all.Blocks.Select(b => b.BlockId).Should().BeEquivalentTo([BlockOf(earlier), BlockOf(later)], "the Action's own block is never its open block");

        var asOfRun = await store.ReadAsync(createdBefore: Instant.FromUtc(2026, 12, 1, 12, 0));
        asOfRun.Blocks.Select(b => b.BlockId).Should().Equal(BlockOf(earlier));
    }

    [Fact(DisplayName = "411c S3: the pages are read whole and combined, in id order")]
    public async Task Pages_AreCombined()
    {
        var store = new Store { PageSizeOverride = 2 };
        for (var i = 0; i < 5; i++)
            store.Rows.Add(Member(Guid.NewGuid()));

        var read = await store.ReadAsync();

        read.Outcome.Should().Be(EngineOpenBlocksOutcome.Ok);
        read.Blocks.Should().HaveCount(5);
        store.Queries.Where(q => q.PageInfo is { Count: > 0 }).Select(q => q.PageInfo.PageNumber).Should().Equal(1, 2, 3);
        store.Queries.Skip(1).Where(q => q.PageInfo is { Count: > 0 }).Should().OnlyContain(q => q.PageInfo.PagingCookie == "c");
    }

    [Fact(DisplayName = "411c S3 condition 4: more than MaxRows engine rows is refused whole (TooLarge, no blocks), never a partial list")]
    public async Task MoreThanMaxRows_IsRefusedWhole()
    {
        var store = new Store();
        for (var i = 0; i <= EngineOpenBlockReader.MaxRows; i++)
            store.Rows.Add(Member(Guid.NewGuid()));

        var read = await store.ReadAsync();

        read.Outcome.Should().Be(EngineOpenBlocksOutcome.TooLarge);
        read.RefusalCode.Should().Be(EngineOpenBlockCodes.TooLarge);
        read.Blocks.Should().BeEmpty();
    }

    [Theory(DisplayName = "411c S3 condition 4: a fault in either read, no result, or an empty page that announces more is refused whole (Unavailable)")]
    [InlineData("rows")]
    [InlineData("actions")]
    [InlineData("null")]
    [InlineData("emptymore")]
    public async Task AReadThatCannotAnswer_IsRefusedWhole(string failure)
    {
        var store = new Store();
        store.Rows.Add(Member(PersonAction));
        switch (failure)
        {
            case "rows": store.Fault = q => q.PageInfo is { Count: > 0 } ? new TimeoutException("throttled") : null; break;
            case "actions": store.Fault = q => q.PageInfo is { Count: > 0 } ? null : new TimeoutException("throttled"); break;
            case "null":
                store.Mock.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>())).ReturnsAsync((EntityCollection)null!);
                break;
            case "emptymore":
                store.Mock.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync(new EntityCollection([]) { MoreRecords = true });
                break;
        }

        var read = await store.ReadAsync();

        read.Outcome.Should().Be(EngineOpenBlocksOutcome.Unavailable);
        read.RefusalCode.Should().Be(EngineOpenBlockCodes.Unavailable);
        read.Blocks.Should().BeEmpty();
    }

    [Fact(DisplayName = "411c S3: the caller's cancellation propagates; it is not an Unavailable answer")]
    public async Task Cancellation_Propagates()
    {
        var store = new Store();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        store.Mock.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new OperationCanceledException(cts.Token));

        var act = () => store.Reader().ReadAsync([Right], EvaluatedAction, null, cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact(DisplayName = "411c S3: the rights must be distinct and non-empty")]
    public async Task Rights_AreRequired()
    {
        var reader = new Store().Reader();
        await reader.Invoking(r => r.ReadAsync([], EvaluatedAction, null, CancellationToken.None)).Should().ThrowAsync<ArgumentException>();
        await reader.Invoking(r => r.ReadAsync([Guid.Empty], EvaluatedAction, null, CancellationToken.None)).Should().ThrowAsync<ArgumentException>();
        await reader.Invoking(r => r.ReadAsync([Right, Right], EvaluatedAction, null, CancellationToken.None)).Should().ThrowAsync<ArgumentException>();
    }

    [Fact(DisplayName = "411c S3: the logs carry ids, counts and codes only, never a block id, rule key or member key")]
    public async Task Logs_CarryIdsOnly()
    {
        var store = new Store();
        store.Rows.Add(Member(PersonAction));
        store.Rows.Add(Member(PersonAction, "extend", blockId: "edited"));

        await store.ReadAsync();

        var text = string.Join("\n", store.LoggedText());
        text.Should().Contain(EngineOpenBlockCodes.BlockIdMismatch).And.Contain(EvaluatedAction.ToString());
        text.Should().NotContain(RuleKey).And.NotContain(BlockOf(PersonAction)).And.NotContain("respond").And.NotContain("edited");
    }
}
