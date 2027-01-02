using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Spaarke.Rules.Evaluation;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Tests.Domain.Ip;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;
using Sprk.Bff.Api.Tests.Shared.Ip;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Contract.Api.Ip;

/// <summary>
/// spaarke-ip-module-r1 (fact contract 1.7.0): the fact document (<see cref="IpFactSource.ReadAsync"/>), W3 (<see cref="IpRenewalPeriodWriter"/>)
/// and, for its one row, W5 (<see cref="IpRenewalDecisionWriter"/>) read the SAME stored renewal rows and judge them alike, as the shared cases
/// state (<see cref="IpRenewalHistoryCases"/>). The in-memory Dataverse
/// returns only the columns a query names, so a column either reader leaves out is seen here.
/// </summary>
public sealed partial class IpRenewalHistoryReadersTests
{
    private static readonly Guid Right = IpFactsScenario.Open;
    private static readonly Guid Parent = Guid.Parse("a0610000-0000-4000-8000-0000000000c9");
    private static readonly Instant Now = Instant.FromUtc(2026, 12, 13, 9, 0);
    private readonly IpCreatingActionRaiseTests.ListLogger<IpFactSource> _factLog = new();
    private readonly IpCreatingActionRaiseTests.ListLogger<IpRenewalPeriodWriter> _w3Log = new();

    public static TheoryData<string> CaseIds => new(IpRenewalHistoryCases.All.Select(c => c.Id));

    public static TheoryData<string> UnreadableIds => new(IpRenewalHistoryCases.All.Where(c => c.Reason is not null).Select(c => c.Id));

    private static IpFactsScenario Scenario()
    {
        var scenario = new IpFactsScenario();
        IpRenewalHistoryCases.StoreUsers(scenario.World);
        foreach (var right in new[] { Right, IpRenewalHistoryCases.OtherRight })
            scenario.World.Row("sprk_ipright", right)["statecode"] = InMemoryEntityWorld.Opt(0);
        return scenario;
    }

    private async Task<JsonElement> DocumentAsync(IpFactsScenario scenario, Guid? right = null)
    {
        var read = await Source(scenario).ReadAsync(right ?? Right, Now, FactCaller.ForBackgroundRun());
        read.Status.Should().Be(IpFactReadStatus.Found);
        IpFactDocument.Read(read.Document!.Value).ContractVersion.Should().Be("1.14.0", "the engine's reader reads it");
        return read.Document!.Value;
    }

    private IpFactSource Source(IpFactsScenario scenario) => new(
        scenario.World.Entities.Object, new CallerRecordAccessProbeDouble(),
        new IpWizardRunWriter(scenario.World.Entities.Object, new RecordOwnershipResolverDouble(), TimeProvider.System, NullLogger<IpWizardRunWriter>.Instance),
        IpReinstatementSamples.Reader(scenario.World.Entities.Object), _factLog);

    /// <summary>W3 over the scenario's rows. Its Dataverse takes no transaction, so an answer other than a fault says nothing was sent.</summary>
    private IpRenewalPeriodWriter Writer(IpFactsScenario scenario)
    {
        var lease = new ProcessLocalScheduledJobLease();
        return new IpRenewalPeriodWriter(scenario.World.Entities.Object, new RecordOwnershipResolverDouble(), lease, Decisions(scenario, lease),
            IpReinstatementSamples.Reader(scenario.World.Entities.Object), new Tests.Integration.DataMutation.CoreAncestorStamping.StampWorld().Restamper, _w3Log);
    }

    private static IpRenewalDecisionWriter Decisions(IpFactsScenario scenario, IScheduledJobLease lease) =>
        new(scenario.World.Entities.Object, lease, new NoEngineRenewalTaskConfirmation(),
            _ => throw new NotSupportedException(), (_, _) => throw new NotSupportedException(), IpPeriodCloseSamples.NoDecisionChange, TimeProvider.System,
            IpReinstatementSamples.Reader(scenario.World.Entities.Object), IpPeriodCloseSamples.MistakeReader(scenario.World.Entities.Object), NullLogger<IpRenewalDecisionWriter>.Instance);

    /// <summary>W5's answer for one row, through its outcome entry. Past the row it is <see cref="IpRenewalDecisionRules.TaskUnconfirmedCode"/>:
    /// no Task is confirmed here.</summary>
    private static Task<IpRenewalWriteResult> W5Async(IpFactsScenario scenario, Guid row) =>
        Decisions(scenario, new ProcessLocalScheduledJobLease()).RecordOutcomeAsync(
            IpRenewalDecisionInput.ForOutcome(row, new DateOnly(2026, 5, 20), Guid.NewGuid(), new DateTimeOffset(2026, 5, 20, 0, 0, 0, TimeSpan.Zero)),
            CancellationToken.None);

    private async Task<string> W3Async(IpFactsScenario scenario, int period, Guid? right = null) =>
        await Writer(scenario).WouldCreateAsync(IpRenewalSamples.Period(period, right: right ?? Right), CancellationToken.None) switch
        {
            IpRenewalWouldCreate.Yes => IpRenewalPeriodRules.WrittenCode,
            IpRenewalWouldCreate.No no => no.Code,
            IpRenewalWouldCreate.Unavailable unavailable => unavailable.Code,
            var other => throw new InvalidOperationException(other.ToString()),
        };

    private async Task AssertW3Refuses(IpFactsScenario scenario, Guid right)
    {
        foreach (var number in new[] { 3, 4, 5 })
        {
            (await W3Async(scenario, number, right)).Should().Be(IpRenewalPeriodRules.HistoryUnreadableCode, $"period {number}");
            var written = await Writer(scenario).WriteFreshAsync(IpRenewalSamples.Period(number, right: right), CancellationToken.None);
            (written.Outcome, written.Code).Should().Be((IpRenewalWriteOutcome.Refused, IpRenewalPeriodRules.HistoryUnreadableCode), $"period {number}");
        }
    }

    private static IEnumerable<string> Unavailable(JsonElement doc) =>
        doc.TryGetProperty("unavailableFacts", out var facts) ? facts.EnumerateArray().Select(f => f.GetString()!) : [];

    [Theory]
    [MemberData(nameof(CaseIds))]
    public async Task TheDocumentAndW3_JudgeTheSameRowsAlike(string id)
    {
        var c = IpRenewalHistoryCases.ById(id);
        var scenario = Scenario();
        var rows = IpRenewalHistoryCases.Store(scenario.World, c, Right);

        var doc = await DocumentAsync(scenario);

        if (c.Reason is { } reason)
        {
            doc.TryGetProperty("renewal", out _).Should().BeFalse("absent, never null");
            Unavailable(doc).Should().Equal("renewal");
            await AssertW3Refuses(scenario, Right);
            var warning = _factLog.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning).Subject.Message;
            warning.Should().Contain(Right.ToString("D")).And.Contain(IpRenewalPeriodRules.HistoryUnreadableCode).And.Contain($"{rows[^1].Id:D}={reason}")
                .And.NotContain(rows[0].Id.ToString("D"), "only the rows that cannot be read are named");
            var refused = await W5Async(scenario, rows[^1].Id);
            (refused.Outcome, refused.Code, refused.PeriodStanding).Should().Be(
                (IpRenewalWriteOutcome.Refused, IpRenewalPeriodRules.HistoryUnreadableCode, IpRenewalPeriodStanding.Open), "W5 judges the row itself alike");
            return;
        }

        Unavailable(doc).Should().BeEmpty();
        if (c.ReportsPersonRow)
            AssertPersonRowsWarning(_factLog.Entries, Right, (rows[^1].Id,
                rows[^1].GetAttributeValue<EntityReference>("createdonbehalfby").Id == IpRenewalHistoryCases.MissingUser ? "NotKnown" : "Application"));
        else
            _factLog.Entries.Should().NotContain(e => e.Level >= LogLevel.Warning);
        var renewal = doc.GetProperty("renewal");
        renewal.ValueKind.Should().Be(c.AnyRow ? JsonValueKind.Object : JsonValueKind.Null);
        if (c.AnyRow)
        {
            (Number(renewal, "lastPaidPeriod"), Number(renewal, "openPeriodNumber")).Should().Be((c.LastPaid, c.Open));
        }

        (await W3Async(scenario, 4), await W3Async(scenario, 5)).Should().Be(c.W3);
        foreach (var row in rows)
        {
            (await W5Async(scenario, row.Id)).Code.Should().Be(
                row.GetAttributeValue<EntityReference>("createdby").Id == IpRenewalHistoryCases.Me
                    ? IpRenewalDecisionRules.TaskUnconfirmedCode : IpRenewalDecisionRules.NotFoundCode, "W5 takes the application's rows, and no person's");
        }
    }

    /// <summary>One Warning, for <paramref name="right"/>, that names exactly these rows by id, and what each one's on-behalf-of user is.</summary>
    private static void AssertPersonRowsWarning(IEnumerable<(LogLevel Level, string Message)> log, Guid right, params (Guid Id, string OnBehalfOf)[] rows) =>
        log.Where(e => e.Level >= LogLevel.Warning && e.Message.Contains(right.ToString("D"), StringComparison.Ordinal)).Should().ContainSingle()
            .Which.Message.Should().Contain(IpRenewalHistorySource.PersonRowsWithApplicationCode)
            .And.EndWith("Rows: " + string.Join(", ", rows.Select(r => $"{r.Id:D}={r.OnBehalfOf}")));

    [Fact]
    public async Task PersonRowsWithAnApplication_AreOneWarningForEachJudgedRight_WithTheirIds_AndW3sAnswerIsUnchanged()
    {
        var scenario = Scenario();
        scenario.World.Row("sprk_ipright", Right)["sprk_parentrightid"] = InMemoryEntityWorld.Ref("sprk_ipright", Parent);
        scenario.AddRight(Parent, IpFactsScenario.FamilyId, "2020-01-01");
        var before = (await W3Async(scenario, 4), await W3Async(scenario, 5));
        _w3Log.Entries.Should().NotContain(e => e.Level >= LogLevel.Warning, "there is nothing to report");
        (Guid, string) Reported(Guid right, int period, Guid onBehalfOf, string kind) =>
            (Store(scenario, IpRenewalHistoryCases.With(IpRenewalHistoryCases.Row(right, period, creator: IpRenewalHistoryCases.Person),
                "createdonbehalfby", InMemoryEntityWorld.Ref("systemuser", onBehalfOf))).Id, kind);
        var unreadable = Guid.NewGuid();
        scenario.World.UnreadableUsers.Add(unreadable);
        var ofRight = new[]
        {
            Reported(Right, 7, unreadable, "NotKnown"), Reported(Right, 8, IpRenewalHistoryCases.OtherApplication, "Application"),
            Reported(Right, 9, IpRenewalHistoryCases.MissingUser, "NotKnown"),
        };
        var ofParent = Reported(Parent, 8, IpRenewalHistoryCases.OtherApplication, "Application");
        Store(scenario, IpRenewalHistoryCases.Row(Right, 10, creator: IpRenewalHistoryCases.Person)); // a person's alone: not reported

        var doc = await DocumentAsync(scenario);

        doc.GetProperty("renewal").ValueKind.Should().Be(JsonValueKind.Null, "the rows stay ignored");
        _factLog.Entries.Count(e => e.Level >= LogLevel.Warning).Should().Be(2);
        AssertPersonRowsWarning(_factLog.Entries, Right, ofRight);
        AssertPersonRowsWarning(_factLog.Entries, Parent, ofParent);

        var four = await W3Async(scenario, 4);
        AssertPersonRowsWarning(_w3Log.Entries, Right, ofRight);
        (four, await W3Async(scenario, 5)).Should().Be(before);
    }

    private static Entity Store(IpFactsScenario scenario, Entity row)
    {
        scenario.World.Add(row.LogicalName, row.Id, row.Attributes.Select(a => (a.Key, (object?)a.Value)).ToArray()).RowVersion = "1";
        return row;
    }

    private static int? Number(JsonElement renewal, string name) =>
        renewal.GetProperty(name) is { ValueKind: JsonValueKind.Number } n ? n.GetInt32() : null;

    [Theory]
    [MemberData(nameof(UnreadableIds))]
    public async Task AnUnreadableHistoryOfTheParent_LeavesOutItsTwoFactsAlone(string id)
    {
        var scenario = Scenario();
        scenario.World.Row("sprk_ipright", Right)["sprk_parentrightid"] = InMemoryEntityWorld.Ref("sprk_ipright", Parent);
        scenario.AddRight(Parent, IpFactsScenario.FamilyId, "2020-01-01");
        IpRenewalHistoryCases.Store(scenario.World, IpRenewalHistoryCases.ById(id), Parent);

        var doc = await DocumentAsync(scenario);

        Unavailable(doc).Should().Equal("parent.lastPaidPeriod", "parent.lastPaidOn");
        doc.GetProperty("renewal").ValueKind.Should().Be(JsonValueKind.Null, "the right itself has no row");
        doc.GetProperty("parent").GetProperty("rightId").GetString().Should().Be(Parent.ToString("D"));
        doc.GetProperty("parent").TryGetProperty("lastPaidPeriod", out _).Should().BeFalse();
        doc.GetProperty("parent").TryGetProperty("lastPaidOn", out _).Should().BeFalse();
        _factLog.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning).Which.Message.Should().Contain(Parent.ToString("D"));

        // Nothing else of the child's document changes.
        scenario.World.RemoveWhere("sprk_iprenewal", _ => true);
        var readable = JsonNode.Parse((await DocumentAsync(scenario)).GetRawText())!.AsObject();
        readable["parent"]!.AsObject().Remove("lastPaidPeriod").Should().BeTrue();
        readable["parent"]!.AsObject().Remove("lastPaidOn").Should().BeTrue();
        var rest = JsonNode.Parse(doc.GetRawText())!.AsObject();
        rest.Remove("unavailableFacts");
        rest.ToJsonString().Should().Be(readable.ToJsonString());
    }

    [Fact]
    public async Task AMovedRow_MakesBothRightsUnreadable_ForBothReaders_AndNotAThird()
    {
        var scenario = Scenario();
        var other = IpRenewalHistoryCases.OtherRight;
        IpRenewalHistoryCases.Store(scenario.World, IpRenewalHistoryCases.ById("our row moved to another right"), Right);
        scenario.World.Row("sprk_ipright", IpFactsScenario.WalledTarget)["statecode"] = InMemoryEntityWorld.Opt(0);

        foreach (var right in new[] { Right, other })
        {
            Unavailable(await DocumentAsync(scenario, right)).Should().Equal("renewal");
            await AssertW3Refuses(scenario, right);
        }

        (await DocumentAsync(scenario, IpFactsScenario.WalledTarget)).GetProperty("renewal").ValueKind.Should().Be(JsonValueKind.Null);
        (await W3Async(scenario, 4, IpFactsScenario.WalledTarget)).Should().Be(IpRenewalPeriodRules.WrittenCode);
    }

    [Fact]
    public async Task AMovedRowOfTheLastPeriod_IsFoundFromTheRightItCameFrom()
    {
        var scenario = Scenario();
        scenario.World.Row("sprk_ipright", Right)["sprk_parentrightid"] = InMemoryEntityWorld.Ref("sprk_ipright", Parent);
        scenario.AddRight(Parent, IpFactsScenario.FamilyId, "2020-01-01")["statecode"] = InMemoryEntityWorld.Opt(0);
        IpRenewalRowId.MaxPeriod.Should().Be(200);
        Entity Moved(Guid from) => Store(scenario, IpRenewalHistoryCases.With(
            IpRenewalHistoryCases.Row(from, IpRenewalRowId.MaxPeriod), "sprk_rightid", IpRenewalHistoryCases.Right(IpRenewalHistoryCases.OtherRight)));

        Moved(Parent);
        Unavailable(await DocumentAsync(scenario)).Should().Equal("parent.lastPaidPeriod", "parent.lastPaidOn");
        await AssertW3Refuses(scenario, Parent);
        (await W3Async(scenario, 4)).Should().Be(IpRenewalPeriodRules.WrittenCode, "the right itself has no row");

        Moved(Right);
        Unavailable(await DocumentAsync(scenario)).Should().Equal("renewal", "parent.lastPaidPeriod", "parent.lastPaidOn");
        await AssertW3Refuses(scenario, Right);
    }

    [Fact]
    public async Task AHistoryOfMoreThanFiftyRows_IsJudgedWhole()
    {
        var scenario = Scenario();
        for (var period = 1; period <= 60; period++)
            Store(scenario, IpRenewalHistoryCases.Row(Right, period, 100000000));

        var renewal = (await DocumentAsync(scenario)).GetProperty("renewal");
        (Number(renewal, "lastRecordedPeriod"), Number(renewal, "lastPaidPeriod")).Should().Be((60, 60));
        (await W3Async(scenario, 61)).Should().Be(IpRenewalPeriodRules.WrittenCode);

        Store(scenario, IpRenewalHistoryCases.Row(Right, 61, creator: IpRenewalHistoryCases.OtherApplication));
        Unavailable(await DocumentAsync(scenario)).Should().Equal("renewal");
        await AssertW3Refuses(scenario, Right);
    }

    [Fact]
    public async Task EveryRowByAnotherApplication_MakesEveryRightUnreadable()
    {
        // The application's identity changed: every earlier row names the former one.
        var scenario = Scenario();
        var other = IpRenewalHistoryCases.OtherRight;
        foreach (var (right, period) in new[] { (Right, 3), (Right, 4), (other, 1) })
        {
            var row = IpRenewalHistoryCases.Row(right, period, 100000000, creator: IpRenewalHistoryCases.OtherApplication);
            scenario.World.Add(row.LogicalName, row.Id, row.Attributes.Select(a => (a.Key, (object?)a.Value)).ToArray()).RowVersion = "1";
        }

        foreach (var right in new[] { Right, other })
        {
            Unavailable(await DocumentAsync(scenario, right)).Should().Equal("renewal");
            await AssertW3Refuses(scenario, right);
        }
    }

    [Fact]
    public async Task ACreatorThatCannotBeRead_FailsTheRead_AndTheRetryAsksAgain()
    {
        var scenario = Scenario();
        IpRenewalHistoryCases.Store(scenario.World, IpRenewalHistoryCases.ById("a person's row at another id"), Right);
        scenario.World.UnreadableUsers.Add(IpRenewalHistoryCases.Person);

        var read = async () => await Source(scenario).ReadAsync(Right, Now, FactCaller.ForBackgroundRun());
        await read.Should().ThrowAsync<InvalidOperationException>("no document says anything about a history that was not judged");
        (await W3Async(scenario, 4)).Should().Be(IpRenewalPeriodRules.UnavailableCode);

        scenario.World.UnreadableUsers.Clear();
        (await DocumentAsync(scenario)).GetProperty("renewal").ValueKind.Should().Be(JsonValueKind.Null);
        (await W3Async(scenario, 4)).Should().Be(IpRenewalPeriodRules.WrittenCode);
    }

    [Fact]
    public async Task AnOnBehalfOfUserThatCannotBeRead_NeverFailsTheRead_InAnyReader()
    {
        var scenario = Scenario();
        var row = Store(scenario, IpRenewalHistoryCases.With(IpRenewalHistoryCases.Row(Right, 9, creator: IpRenewalHistoryCases.Person),
            "createdonbehalfby", InMemoryEntityWorld.Ref("systemuser", IpRenewalHistoryCases.OtherApplication)));
        scenario.World.UnreadableUsers.Add(IpRenewalHistoryCases.OtherApplication);

        (await DocumentAsync(scenario)).GetProperty("renewal").ValueKind.Should().Be(JsonValueKind.Null, "the row stays ignored");
        (await W3Async(scenario, 4)).Should().Be(IpRenewalPeriodRules.WrittenCode);
        var refused = await W5Async(scenario, row.Id);
        (refused.Outcome, refused.Code).Should().Be((IpRenewalWriteOutcome.Refused, IpRenewalDecisionRules.NotFoundCode), "a person's row, final");
        _factLog.Entries.Count(e => e.Level >= LogLevel.Warning).Should().Be(1, "the fault has no line of its own");
        AssertPersonRowsWarning(_factLog.Entries, Right, (row.Id, "NotKnown"));
        AssertPersonRowsWarning(_w3Log.Entries, Right, (row.Id, "NotKnown"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ACancellationTheCallerAskedFor_EndsTheReadOfTheCreators(bool atTheCreator)
    {
        using var cancel = new CancellationTokenSource();
        var onBehalfOf = Guid.NewGuid();
        var entities = new Mock<Spaarke.Dataverse.IGenericEntityService>(MockBehavior.Strict);
        entities.Setup(e => e.RetrieveAsync("systemuser", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, Guid id, string[] _, CancellationToken ct) =>
            {
                if (atTheCreator || id == onBehalfOf)
                    cancel.Cancel();
                ct.ThrowIfCancellationRequested();
                return new Entity("systemuser", id);
            });
        var row = new IpRenewalRow { Id = Guid.NewGuid(), CreatedBy = IpRenewalHistoryCases.Person, CreatedOnBehalfBy = onBehalfOf };

        var read = () => IpRenewalHistorySource.CreatorKindsAsync(entities.Object, [row], IpRenewalHistoryCases.Me, _w3Log, cancel.Token);

        await read.Should().ThrowAsync<OperationCanceledException>();
        _w3Log.Entries.Should().BeEmpty();
    }

    [Fact]
    public async Task ACreatorThatCannotBeRead_IsLoggedByItsIdOnly()
    {
        var scenario = Scenario();
        scenario.World.UnreadableUsers.Add(IpRenewalHistoryCases.Person);
        var log = new Mock<ILogger>();
        var row = new IpRenewalRow { Id = Guid.NewGuid(), CreatedBy = IpRenewalHistoryCases.Person };

        var read = () => IpRenewalHistorySource.CreatorKindsAsync(scenario.World.Entities.Object, [row], IpRenewalHistoryCases.Me, log.Object, CancellationToken.None);

        var thrown = (await read.Should().ThrowAsync<InvalidOperationException>()).Which;
        thrown.InnerException.Should().BeNull();
        thrown.Message.Should().NotContain(InMemoryEntityWorld.UserFaultText);
        var line = log.Invocations.Should().ContainSingle().Subject.Arguments;
        line[0].Should().Be(LogLevel.Warning);
        line[2].ToString().Should().Be($"[IP-RENEWAL] renewal row's creator not read | UserId: {IpRenewalHistoryCases.Person:D}");
        line[3].Should().BeNull("the fault, which carries its text, is not handed to the log");
    }

    [Fact]
    public async Task ACreatorIsReadOnce_AndNoneWhenEveryRowIsTheApplications()
    {
        var scenario = Scenario();
        IpRenewalHistoryCases.Store(scenario.World, IpRenewalHistoryCases.ById("our intact rows"), Right);
        await DocumentAsync(scenario);
        await W3Async(scenario, 4);
        scenario.World.UsersRead.Should().BeEmpty();

        foreach (var period in new[] { 8, 9 })
        {
            var row = IpRenewalHistoryCases.Row(Right, period, creator: IpRenewalHistoryCases.Person);
            scenario.World.Add(row.LogicalName, row.Id, row.Attributes.Select(a => (a.Key, (object?)a.Value)).ToArray()).RowVersion = "1";
        }

        await DocumentAsync(scenario);
        scenario.World.UsersRead.Should().Equal(IpRenewalHistoryCases.Person);
    }

    [Fact]
    public async Task TheRenewalRowsOfTheRightAndItsParent_AreOneQuery()
    {
        var scenario = Scenario();
        scenario.World.Row("sprk_ipright", Right)["sprk_parentrightid"] = InMemoryEntityWorld.Ref("sprk_ipright", Parent);
        scenario.AddRight(Parent, IpFactsScenario.FamilyId, "2020-01-01");

        await DocumentAsync(scenario);

        scenario.World.Queried.Count(t => t == "sprk_iprenewal").Should().Be(1);
    }

    [Fact]
    public async Task RowsThatDoNotFitInOnePage_FailTheRead()
    {
        var entities = new Mock<Spaarke.Dataverse.IGenericEntityService>(MockBehavior.Strict);
        entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<Microsoft.Xrm.Sdk.Query.QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection { MoreRecords = true });

        var read = () => IpRenewalHistorySource.ReadRowsAsync(entities.Object, [Right], IpRenewalHistorySource.Columns, CancellationToken.None);

        await read.Should().ThrowAsync<InvalidOperationException>("a part of the rows is not the history");
    }

    [Fact]
    public void EveryReadersColumns_HoldTheOnesTheJudgeNeeds()
    {
        IpRenewalHistorySource.Columns.Should().BeEquivalentTo(
            "sprk_rightid", "sprk_designitemid", "sprk_periodnumber", "sprk_periodscovered", "sprk_outcome", "createdby", "createdonbehalfby");
        foreach (var columns in new[] { IpFactSource.RenewalColumns, IpRenewalPeriodWriter.RowColumns, IpRenewalDecisionWriter.RowColumns })
            columns.Should().Contain(IpRenewalHistorySource.Columns).And.OnlyHaveUniqueItems();
        IpRenewalDecisionWriter.RowColumns.Should().NotContain(["createdon", "sprk_decisionreason"]);
        IpRenewalDecisionWriter.PersonCloseRowColumns.Should().Equal(
            [.. IpRenewalDecisionWriter.RowColumns, "createdon", "sprk_decisionreason"], "only a period closed by hand needs them");
    }

    [Fact(DisplayName = "A block payment: the row W5 reads carries the stored number of periods, and is paid through the same period as the document says")]
    public async Task ABlockPayment_IsPaidThroughTheSamePeriod_InW5sRowAndInTheDocument()
    {
        var scenario = Scenario();
        var stored = IpRenewalHistoryCases.With(IpRenewalHistoryCases.With(
            IpRenewalHistoryCases.Row(Right, 4, IpFactCodes.OutcomePaid), "sprk_periodscovered", 3), "sprk_paidon", InMemoryEntityWorld.Day("2026-05-20"));
        scenario.World.Add(stored.LogicalName, stored.Id, stored.Attributes.Select(a => (a.Key, (object?)a.Value)).ToArray());

        var read = await IpRenewalHistorySource.ReadRowAsync(scenario.World.Entities.Object, stored.Id, IpRenewalDecisionWriter.RowColumns, CancellationToken.None);
        var row = IpRenewalDecisionWriter.RowOf(read!);

        (row.PeriodNumber, row.PeriodsCovered, row.DesignItemId).Should().Be((4, 3, null));
        var history = IpRenewalHistory.Judge([row], Right, IpRenewalHistoryCases.Me, new Dictionary<Guid, IpRenewalCreatorKind>(), skippedThroughPeriod: null)
            .Should().BeOfType<IpRenewalJudgedHistory<IpRenewalDecisionRow>.Readable>().Subject;
        IpRenewalHistory.LastPaid(history, null, r => r.PaidOn)!.Value.Period.Should().Be(6);
        (await DocumentAsync(scenario)).GetProperty("renewal").GetProperty("lastPaidPeriod").GetInt32().Should().Be(6);
    }

    [Fact(DisplayName = "The one-row read asks for the judge's columns and the caller's, and tells no row from no answer")]
    public async Task TheOneRowRead_AsksForTheJudgesColumnsToo_AndNoAnswerIsNotNoRow()
    {
        var id = IpRenewalRowId.RowIdOf(Right, null, 4);
        QueryExpression? asked = null;
        EntityCollection? answer = new([new Entity("sprk_iprenewal", id)]);
        var entities = new Mock<IGenericEntityService>(MockBehavior.Strict);
        entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Callback((QueryExpression q, CancellationToken _) => asked = q).ReturnsAsync(() => answer!);
        var read = () => IpRenewalHistorySource.ReadRowAsync(entities.Object, id, ["sprk_paidon", "sprk_outcome"], CancellationToken.None);

        (await read())!.Id.Should().Be(id);
        asked!.ColumnSet.Columns.Should().BeEquivalentTo(IpRenewalHistorySource.Columns.Append("sprk_paidon"));
        asked.Criteria.Conditions.Should().ContainSingle().Which.Values.Should().Equal(id);

        answer = new EntityCollection();
        (await read()).Should().BeNull();
        answer = null;
        await read.Should().ThrowAsync<InvalidOperationException>();
    }
}
