using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using NodaTime;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;
using Sprk.Bff.Api.Tests.Shared.Ip;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using static Sprk.Bff.Api.Tests.Shared.Ip.IpFactHarness;

namespace Sprk.Bff.Api.Tests.Auth.Ip;

/// <summary>
/// spaarke-ip-module-r1: the renewal facts of the fact document (<see cref="IpFactSource"/>) follow the caller's rights on the renewal rows. A person needs
/// Read on the table, on every row, on the reinstatement's Decision Records and on every field-secured column; without one of them the history is one that
/// cannot be read, whole. A question without an answer refuses the read. A background run is asked nothing.
/// </summary>
/// <remarks>Over the in-memory Dataverse boundary and the access probe double (ADR-038), as <c>IpRenewalReadAccessTests</c>.</remarks>
public class IpFactSourceRenewalRightsTests
{
    private static readonly Instant Now = Instant.FromUtc(2026, 12, 29, 9, 0);
    private static readonly Guid Right = IpFactsScenario.Open;
    private static readonly Guid Parent = IpFactsScenario.Walled;
    private static readonly Guid Caller = IpFactsScenario.CallerSystemUser;
    private const string RowSet = "sprk_iprenewals";
    private const string RecordSet = "sprk_decisionrecords";

    private const string NextRenewal = "2027-07-15";

    private static readonly string[] OfTheRight = ["renewal", "dates.nextRenewal"];
    private static readonly string[] OfTheParent = ["parent.lastPaidPeriod", "parent.lastPaidOn"];
    private static readonly string[] OfBoth = [.. OfTheRight, .. OfTheParent];

    public static TheoryData<string> UsedColumns => new(IpFactSource.RenewalColumns);

    /// <summary>The right with a parent, neither with a renewal row.</summary>
    private static IpFactsScenario WithoutRows()
    {
        var scenario = new IpFactsScenario();
        IpRenewalHistoryCases.StoreUsers(scenario.World);
        scenario.World.Row("sprk_ipright", Right)["sprk_parentrightid"] = InMemoryEntityWorld.Ref("sprk_ipright", Parent);
        return scenario;
    }

    /// <summary>The right is paid through period 2 and open in period 3; its parent is paid through period 5. Both have a next renewal date.</summary>
    private static IpFactsScenario WithRows()
    {
        var scenario = WithoutRows();
        scenario.World.Row("sprk_ipright", Right)["sprk_nextrenewaldate"] = InMemoryEntityWorld.Day(NextRenewal);
        scenario.World.Row("sprk_ipright", Parent)["sprk_nextrenewaldate"] = InMemoryEntityWorld.Day("2027-08-01");
        Store(scenario, IpRenewalHistoryCases.Row(Right, 2, IpFactCodes.OutcomePaid));
        Store(scenario, IpRenewalHistoryCases.Row(Right, 3));
        Store(scenario, IpRenewalHistoryCases.Row(Parent, 5, IpFactCodes.OutcomePaid));
        return scenario;
    }

    private static Guid Store(IpFactsScenario scenario, Entity row) =>
        scenario.World.Add(row.LogicalName, row.Id, row.Attributes.Select(a => (a.Key, (object?)a.Value)).ToArray()).Id;

    private static CallerRecordAccessProbeDouble WithoutTheTable(CallerRecordAccessProbeDouble probe)
    {
        probe.AppOnlyHeldPrivileges[(Caller, IpFactsScenario.ReadRenewals)] = false;
        return probe;
    }

    private static async Task<JsonElement> DocumentAsync(IpFactsScenario scenario, CallerRecordAccessProbeDouble probe, FactCaller? caller = null, ILogger<IpFactSource>? log = null)
    {
        var read = await SourceFor(scenario, _ => probe, log).Source.ReadAsync(Right, Now, caller ?? UserCaller());
        read.Status.Should().Be(IpFactReadStatus.Found);
        return read.Document!.Value;
    }

    private static IEnumerable<string> Unavailable(JsonElement document) =>
        document.TryGetProperty("unavailableFacts", out var facts) ? facts.EnumerateArray().Select(f => f.GetString()!) : [];

    /// <summary>The parts of the document that hold renewal facts, as text.</summary>
    private static string[] RenewalFacts(JsonElement document) =>
        [document.GetProperty("renewal").GetRawText(), document.GetProperty("dates").GetProperty("nextRenewal").GetRawText(), document.GetProperty("parent").GetRawText(), string.Join(",", Unavailable(document))];

    /// <summary>The renewal facts named are left out, never null; the others are what <see cref="WithRows"/> holds.</summary>
    private static void AssertLeftOut(JsonElement document, params string[] expected)
    {
        Unavailable(document).Should().Equal(expected);
        document.TryGetProperty("renewal", out var renewal).Should().Be(!expected.Contains("renewal"), "left out, never null");
        if (!expected.Contains("renewal"))
            renewal.GetProperty("lastPaidPeriod").GetInt32().Should().Be(2);
        document.GetProperty("dates").GetProperty("nextRenewal").GetString().Should().Be(expected.Contains("dates.nextRenewal") ? null : NextRenewal);
        var parent = document.GetProperty("parent");
        parent.GetProperty("rightId").GetString().Should().Be(Parent.ToString("D"), "the rest of the parent stays");
        parent.TryGetProperty("lastPaidOn", out _).Should().Be(!expected.Contains("parent.lastPaidOn"));
        parent.TryGetProperty("lastPaidPeriod", out var paid).Should().Be(!expected.Contains("parent.lastPaidPeriod"));
        if (!expected.Contains("parent.lastPaidPeriod"))
            paid.GetInt32().Should().Be(5);
    }

    [Fact(DisplayName = "Renewal rights (control): a person with Read on the table, every row and every column has the renewal facts of a background run")]
    public async Task WithEveryRight_TheDocumentIsWhole()
    {
        var scenario = WithRows();

        var document = await DocumentAsync(scenario, scenario.Insider());

        AssertLeftOut(document);
        document.GetProperty("renewal").GetProperty("openPeriodNumber").GetInt32().Should().Be(3);
        RenewalFacts(document).Should().Equal(RenewalFacts(await DocumentAsync(scenario, new CallerRecordAccessProbeDouble(), FactCaller.ForBackgroundRun())));
    }

    // ── The table ──

    [Fact(DisplayName = "Renewal rights: without Read on the table the answer is the same, byte for byte, whatever rows there are, and none is read")]
    public async Task WithoutReadOnTheTable_TheAnswerIsTheSame_WithAndWithoutRows()
    {
        var reinstated = WithRows();
        IpReinstatementSamples.Store(reinstated.World, IpReinstatementSamples.Record(IpReinstatementSamples.Facts(Right, 3)));
        IpReinstatementSamples.Store(reinstated.World, IpReinstatementSamples.ChangedForAPerson(IpReinstatementSamples.Record(IpReinstatementSamples.Facts(Parent, 5))));
        var unreadable = WithRows();
        Store(unreadable, IpRenewalHistoryCases.Row(Right, 4, creator: IpRenewalHistoryCases.OtherApplication));
        var creatorUnread = WithRows();
        Store(creatorUnread, IpRenewalHistoryCases.Row(Right, 4, creator: IpRenewalHistoryCases.Person));
        creatorUnread.World.UnreadableUsers.Add(IpRenewalHistoryCases.Person);

        var answers = new List<string>();
        foreach (var scenario in new[] { WithoutRows(), WithRows(), reinstated, unreadable, creatorUnread })
        {
            var document = await DocumentAsync(scenario, WithoutTheTable(scenario.Insider()));
            AssertLeftOut(document, OfBoth);
            answers.Add(document.GetRawText());
            scenario.World.Queried.Should().NotContain(["sprk_iprenewal", "sprk_decisionrecord"]);
            scenario.World.UsersRead.Should().BeEmpty();
        }

        answers.Distinct().Should().ContainSingle();
    }

    [Fact(DisplayName = "Renewal rights: the answer and its log line are those of a history that cannot be read")]
    public async Task TheAnswer_IsThatOfAHistoryThatCannotBeRead()
    {
        var unreadable = WithoutRows();
        foreach (var right in new[] { Right, Parent })
            Store(unreadable, IpRenewalHistoryCases.Row(right, 4, creator: IpRenewalHistoryCases.OtherApplication));
        var expectedLog = new IpCreatingActionRaiseTests.ListLogger<IpFactSource>();
        var expected = await DocumentAsync(unreadable, unreadable.Insider(), log: expectedLog);

        var scenario = WithRows();
        var log = new IpCreatingActionRaiseTests.ListLogger<IpFactSource>();
        var document = await DocumentAsync(scenario, WithoutTheTable(scenario.Insider()), log: log);

        document.GetRawText().Should().Be(expected.GetRawText());
        static IEnumerable<string> Lines(IpCreatingActionRaiseTests.ListLogger<IpFactSource> from) =>
            from.Entries.Where(e => e.Level >= LogLevel.Warning).Select(e => $"{e.Level} {e.Message[..e.Message.IndexOf("Rows:", StringComparison.Ordinal)]}");
        Lines(log).Should().HaveCount(2).And.Equal(Lines(expectedLog));
        foreach (var row in scenario.World.IdsOf("sprk_iprenewal"))
            log.Messages.Should().NotContain(m => m.Contains(row.ToString("D"), StringComparison.OrdinalIgnoreCase));
    }

    // ── The rows ──

    /// <summary>A row the history of <paramref name="right"/> is judged from, of every kind, those it ignores included.</summary>
    private static Entity RowOf(string kind, Guid right) => kind switch
    {
        "a paid row" => IpRenewalHistoryCases.Row(right, 1, IpFactCodes.OutcomePaid),
        "an open row" => IpRenewalHistoryCases.Row(right, 7),
        "a design item's row" => IpRenewalHistoryCases.Row(right, 1, item: IpRenewalHistoryCases.Item),
        "a person's row" => IpRenewalHistoryCases.Row(right, 9, creator: IpRenewalHistoryCases.Person),
        "a row that names another right now" => IpRenewalHistoryCases.With(IpRenewalHistoryCases.Row(right, 9, creator: IpRenewalHistoryCases.Person),
            "sprk_rightid", IpRenewalHistoryCases.Right(IpRenewalHistoryCases.OtherRight)),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    public static TheoryData<string, bool> OneRow
    {
        get
        {
            var data = new TheoryData<string, bool>();
            foreach (var kind in new[] { "a paid row", "an open row", "a design item's row", "a person's row", "a row that names another right now" })
            {
                data.Add(kind, false);
                data.Add(kind, true);
            }

            return data;
        }
    }

    [Theory(DisplayName = "Renewal rights: without Read on one row, no renewal fact of its right is given; those of the other right stay")]
    [MemberData(nameof(OneRow))]
    public async Task WithoutReadOnOneRow_TheWholeHistoryIsLeftOut(string kind, bool ofTheParent)
    {
        var scenario = WithRows();
        var row = Store(scenario, RowOf(kind, ofTheParent ? Parent : Right));

        AssertLeftOut(await DocumentAsync(scenario, scenario.Insider()));
        AssertLeftOut(await DocumentAsync(scenario, scenario.Insider().AnswerAppOnly(Caller, RowSet, row, AccessRights.Write)), ofTheParent ? OfTheParent : OfTheRight);
    }

    [Fact(DisplayName = "Renewal rights: a row the person may not read cannot fail the read: its creator is not looked up")]
    public async Task ARowThatIsNotReadable_CannotFailTheRead()
    {
        var scenario = WithRows();
        var row = Store(scenario, RowOf("a person's row", Right));
        scenario.World.UnreadableUsers.Add(IpRenewalHistoryCases.Person);

        AssertLeftOut(await DocumentAsync(scenario, scenario.Insider().AnswerAppOnly(Caller, RowSet, row, AccessRights.None)), OfTheRight);

        scenario.World.UsersRead.Should().BeEmpty();
        var allowed = () => DocumentAsync(scenario, scenario.Insider());
        await allowed.Should().ThrowAsync<InvalidOperationException>("the control: for a person who may read the row, it is a failed read");
    }

    // ── The columns ──

    [Theory(DisplayName = "Renewal rights: without Read on one field-secured column that is used, no renewal fact is given, with and without rows")]
    [MemberData(nameof(UsedColumns))]
    public async Task WithoutReadOnASecuredColumn_NoRenewalFactIsGiven(string column)
    {
        foreach (var scenario in new[] { WithRows(), WithoutRows() })
        {
            scenario.World.SecuredRenewalColumns.Add(column);
            AssertLeftOut(await DocumentAsync(scenario, scenario.Insider()), OfBoth);
        }

        var granted = WithRows();
        granted.World.SecuredRenewalColumns.Add(column);
        granted.World.ColumnGrants.Add((Caller, "sprk_iprenewal", column, false));
        AssertLeftOut(await DocumentAsync(granted, granted.Insider()));
    }

    [Theory(DisplayName = "Renewal rights: every field-secured column has to be granted to this person on this table, by a profile of their own or of a team, or by the administrator role")]
    [InlineData("their own profile", true)]
    [InlineData("a team's profile", true)]
    [InlineData("one column by each", true)]
    [InlineData("the administrator role", true)]
    [InlineData("one column only", false)]
    [InlineData("another person", false)]
    [InlineData("another table", false)]
    [InlineData("another administrator", false)]
    public async Task ASecuredColumn_IsReadableByItsGrant(string how, bool readable)
    {
        const string outcome = "sprk_outcome";
        const string paidOn = "sprk_paidon";
        var scenario = WithRows();
        scenario.World.SecuredRenewalColumns.UnionWith([outcome, paidOn]);
        void Grant(string column, bool throughTeam = false, Guid? user = null, string table = "sprk_iprenewal") =>
            scenario.World.ColumnGrants.Add((user ?? Caller, table, column, throughTeam));
        switch (how)
        {
            case "their own profile": Grant(outcome); Grant(paidOn); break;
            case "a team's profile": Grant(outcome, true); Grant(paidOn, true); break;
            case "one column by each": Grant(outcome); Grant(paidOn, true); break;
            case "the administrator role": scenario.World.Administrators.Add(Caller); break;
            case "one column only": Grant(outcome); break;
            case "another person": Grant(outcome, user: IpRenewalHistoryCases.Person); Grant(paidOn, user: IpRenewalHistoryCases.Person); break;
            case "another table": Grant(outcome, table: "sprk_ipright"); Grant(paidOn, table: "sprk_ipright"); break;
            case "another administrator": scenario.World.Administrators.Add(IpRenewalHistoryCases.Person); break;
        }

        AssertLeftOut(await DocumentAsync(scenario, scenario.Insider()), readable ? [] : OfBoth);
    }

    [Theory(DisplayName = "Renewal rights: a column the metadata does not say is open counts as field-secured")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AColumnWhoseSecurityIsNotStated_CountsAsSecured(bool named)
    {
        var scenario = WithRows();
        scenario.World.Entities.Setup(e => e.GetColumnMetadataAsync("sprk_iprenewal", It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => IpFactSource.RenewalColumns.Where(c => named || c != "sprk_paidon")
                .ToDictionary(c => c, c => new ColumnMetadata(c, null, null, c == "sprk_paidon" ? null : false, null)));

        AssertLeftOut(await DocumentAsync(scenario, scenario.Insider()), OfBoth);

        scenario.World.ColumnGrants.Add((Caller, "sprk_iprenewal", "sprk_paidon", false));
        AssertLeftOut(await DocumentAsync(scenario, scenario.Insider()));
    }

    [Theory(DisplayName = "Renewal rights: the next renewal date, field-secured, is given only to a person who may read that column; the renewal facts stay")]
    [InlineData("nobody", false)]
    [InlineData("another person", false)]
    [InlineData("another table", false)]
    [InlineData("their own profile", true)]
    [InlineData("a team's profile", true)]
    [InlineData("the administrator role", true)]
    public async Task TheNextRenewalDate_HasItsOwnQuestion(string how, bool readable)
    {
        var scenario = WithRows();
        scenario.World.NextRenewalDateIsSecured = true;
        if (how == "the administrator role")
            scenario.World.Administrators.Add(Caller);
        else if (how != "nobody")
            scenario.World.ColumnGrants.Add((how == "another person" ? IpRenewalHistoryCases.Person : Caller,
                how == "another table" ? "sprk_iprenewal" : "sprk_ipright", "sprk_nextrenewaldate", how == "a team's profile"));

        var document = await DocumentAsync(scenario, scenario.Insider());

        AssertLeftOut(document, readable ? [] : ["dates.nextRenewal"]);
        scenario.World.Row("sprk_ipright", Right).Attributes.Remove("sprk_nextrenewaldate");
        var withoutADate = await DocumentAsync(scenario, scenario.Insider());
        (withoutADate.GetRawText() == document.GetRawText()).Should().Be(!readable, "without Read the document is the same with and without a date");
        (await DocumentAsync(scenario, scenario.Insider(), FactCaller.ForBackgroundRun())).TryGetProperty("unavailableFacts", out _).Should().BeFalse("a background run is not asked");
    }

    [Theory(DisplayName = "Renewal rights: the next renewal date goes with the right's own renewal facts, with the same document whether or not there is a date")]
    [InlineData("the table")]
    [InlineData("a row")]
    [InlineData("a column")]
    [InlineData("the reinstatement")]
    [InlineData("a history that cannot be read")]
    public async Task TheNextRenewalDate_GoesWithTheRenewalFacts(string without)
    {
        var answers = new List<string>();
        foreach (var hasDate in new[] { true, false })
        {
            var scenario = WithRows();
            if (!hasDate)
                scenario.World.Row("sprk_ipright", Right).Attributes.Remove("sprk_nextrenewaldate");
            var record = IpReinstatementSamples.Store(scenario.World, IpReinstatementSamples.Record(IpReinstatementSamples.Facts(Right, 3))).Id;
            if (without == "a history that cannot be read")
                Store(scenario, IpRenewalHistoryCases.Row(Right, 4, creator: IpRenewalHistoryCases.OtherApplication));
            var probe = scenario.Insider();
            switch (without)
            {
                case "the table": WithoutTheTable(probe); break;
                case "a row": probe.AnswerAppOnly(Caller, RowSet, IpRenewalHistoryCases.Row(Right, 3).Id, AccessRights.None); break;
                case "a column": scenario.World.SecuredRenewalColumns.Add("sprk_outcome"); break;
                case "the reinstatement": probe.AnswerAppOnly(Caller, RecordSet, record, AccessRights.None); break;
            }

            var document = await DocumentAsync(scenario, probe);

            Unavailable(document).Should().StartWith(OfTheRight).And.OnlyHaveUniqueItems();
            document.GetProperty("dates").GetProperty("nextRenewal").ValueKind.Should().Be(JsonValueKind.Null);
            answers.Add(document.GetRawText());
        }

        answers.Distinct().Should().ContainSingle();
    }

    // ── The reinstatement ──

    [Theory(DisplayName = "Renewal rights: without Read on a reinstatement's Decision Record the right's renewal facts are left out whole, and the reinstatement is not named")]
    [InlineData("the one record", false)]
    [InlineData("the one record", true)]
    [InlineData("the one record, not trusted", false)]
    [InlineData("the latest of two", false)]
    [InlineData("the older of two", false)]
    [InlineData("the one record, no row", false)]
    public async Task WithoutReadOnTheReinstatement_TheWholeRenewalIsLeftOut(string which, bool ofTheParent)
    {
        var scenario = which.EndsWith("no row", StringComparison.Ordinal) ? WithoutRows() : WithRows();
        var right = ofTheParent ? Parent : Right;
        var latest = IpReinstatementSamples.Record(IpReinstatementSamples.Facts(right, 3, "2026-12-01", "2"), "2026-12-02");
        var record = IpReinstatementSamples.Store(scenario.World, which.EndsWith("not trusted", StringComparison.Ordinal) ? IpReinstatementSamples.ChangedForAPerson(latest) : latest).Id;
        if (which.EndsWith("of two", StringComparison.Ordinal))
        {
            var older = IpReinstatementSamples.Store(scenario.World, IpReinstatementSamples.Record(IpReinstatementSamples.Facts(right, 2, "2026-11-01", "1"), "2026-11-02")).Id;
            record = which.StartsWith("the older", StringComparison.Ordinal) ? older : record;
        }

        var allowed = await DocumentAsync(scenario, scenario.Insider());
        Unavailable(allowed).Should().Equal(which.EndsWith("not trusted", StringComparison.Ordinal) ? [IpFactReadModel.ReinstatementPath] : []);
        allowed.GetProperty("renewal").TryGetProperty("reinstatement", out _).Should().Be(!ofTheParent && !which.EndsWith("not trusted", StringComparison.Ordinal));

        var document = await DocumentAsync(scenario, scenario.Insider().AnswerAppOnly(Caller, RecordSet, record, AccessRights.None));

        Unavailable(document).Should().Equal(ofTheParent ? OfTheParent : OfTheRight);
        document.TryGetProperty("renewal", out _).Should().Be(ofTheParent);
        document.GetRawText().Should().NotContain("einstatement").And.NotContain(record.ToString("D"));
    }

    [Theory(DisplayName = "Renewal rights: a reinstatement's Decision Record is checked only for a right whose records the person may read")]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task ARecordThePersonMayNotRead_IsNotChecked(bool lookupFault, bool ofTheParent)
    {
        var scenario = WithRows();
        var record = IpReinstatementSamples.StoreUndecidable(scenario.World, IpReinstatementSamples.Facts(ofTheParent ? Parent : Right, 3), lookupFault).Id;
        var log = new IpCreatingActionRaiseTests.ListLogger<IpFactSource>();
        IpFactSource Source(CallerRecordAccessProbeDouble probe) =>
            SourceFor(scenario, _ => probe, log, IpReinstatementSamples.BffIds(lookupFault)).Source;
        var without = scenario.Insider().AnswerAppOnly(Caller, RecordSet, record, AccessRights.None);

        AssertLeftOut((await Source(without).ReadAsync(Right, Now, UserCaller())).Document!.Value, ofTheParent ? OfTheParent : OfTheRight);
        AssertLeftOut((await Source(without).ReadAfterAccessCheckAsync(Right, Now, RouteContext(Right), CancellationToken.None)).Document!.Value, ofTheParent ? OfTheParent : OfTheRight);
        log.Messages.Should().NotContain(m => m.Contains("[IP-REINSTATE]", StringComparison.Ordinal));

        foreach (var caller in new[] { UserCaller(), FactCaller.ForBackgroundRun() })
        {
            var read = () => Source(scenario.Insider()).ReadAsync(Right, Now, caller);
            (await read.Should().ThrowAsync<InvalidOperationException>()).WithInnerException<IpReinstatementUnreadException>();
        }
    }

    // ── How often, and how many at once ──

    [Fact(DisplayName = "Renewal rights: a batch asks about the table and the columns once, whatever its rights and their parents are")]
    public async Task ABatch_AsksAboutTheTableAndTheColumnsOnce()
    {
        var other = IpFactsScenario.ReadableTarget;
        var scenario = WithRows();
        scenario.World.Row("sprk_ipright", other)["sprk_parentrightid"] = InMemoryEntityWorld.Ref("sprk_ipright", Parent);
        Store(scenario, IpRenewalHistoryCases.Row(other, 1, IpFactCodes.OutcomePaid));
        scenario.World.SecuredRenewalColumns.Add("sprk_outcome");
        scenario.World.ColumnGrants.Add((Caller, "sprk_iprenewal", "sprk_outcome", false));
        scenario.World.NextRenewalDateIsSecured = true;
        scenario.World.ColumnGrants.Add((Caller, "sprk_ipright", "sprk_nextrenewaldate", false));
        var probe = scenario.Insider();

        var batch = await SourceFor(scenario, _ => probe).Source.ReadManyAsync([Right, other, Parent], Now, UserCaller());

        batch.Should().HaveCount(3);
        batch.Should().OnlyContain(b => !Unavailable(b.Document).Any() && b.Document.GetProperty("renewal").GetProperty("lastPaidPeriod").ValueKind == JsonValueKind.Number);
        probe.AppOnlyPrivilegeCalls.Should().Equal((Caller, IpFactsScenario.ReadRenewals));
        scenario.World.Entities.Verify(e => e.GetColumnMetadataAsync("sprk_iprenewal", It.IsAny<CancellationToken>()), Times.Once);
        scenario.World.Entities.Verify(e => e.GetColumnMetadataAsync("sprk_ipright", It.IsAny<CancellationToken>()), Times.Once);
        scenario.World.Queried.Count(t => t == "fieldpermission").Should().Be(2, "one for each table");
    }

    [Fact(DisplayName = "Renewal rights: a question of a batch keeps its answer, no answer included; a cancelled question is asked again")]
    public async Task AQuestionOfABatch_KeepsItsAnswer()
    {
        foreach (var answer in new bool?[] { true, false, null })
        {
            var asked = 0;
            var question = new IpFactSource.OneAnswer(RowSet, _ => Task.FromResult(++asked == 1 ? answer : true));
            for (var i = 0; i < 3; i++)
            {
                var get = () => question.GetAsync(CancellationToken.None);
                if (answer is { } known)
                    (await get()).Should().Be(known);
                else
                    await get.Should().ThrowAsync<IpFactAccessUnansweredException>();
            }

            asked.Should().Be(1);
        }

        var times = 0;
        var cancelled = new IpFactSource.OneAnswer(RowSet, _ => ++times == 1 ? throw new OperationCanceledException() : Task.FromResult<bool?>(true));
        var first = () => cancelled.GetAsync(CancellationToken.None);
        await first.Should().ThrowAsync<OperationCanceledException>();
        (await cancelled.GetAsync(CancellationToken.None)).Should().BeTrue();
        times.Should().Be(2);
    }

    [Fact(DisplayName = "Renewal rights: each row is asked about once in a read, a few at a time")]
    public async Task EachRow_IsAskedOnce_AFewAtATime()
    {
        var scenario = WithRows();
        for (var period = 10; period < 20; period++)
            Store(scenario, IpRenewalHistoryCases.Row(Right, period, IpFactCodes.OutcomePaid));
        // At the id of a row of the right, and naming its parent: a row of both histories.
        Store(scenario, IpRenewalHistoryCases.With(IpRenewalHistoryCases.Row(Right, 9, creator: IpRenewalHistoryCases.Person), "sprk_rightid", IpRenewalHistoryCases.Right(Parent)));
        var probe = scenario.Insider();
        probe.AppOnlyAnswerDelay = TimeSpan.FromMilliseconds(40);

        await DocumentAsync(scenario, probe);

        probe.AppOnlyCalls.Where(c => c.EntitySet == RowSet).Select(c => c.RecordId).Should().BeEquivalentTo(scenario.World.IdsOf("sprk_iprenewal"));
        probe.MaxAppOnlyInFlight.Should().BeInRange(2, 4);
    }

    [Theory(DisplayName = "Renewal rights: no answer about one row refuses the read whatever the answer about another is, in any order")]
    [InlineData(2, 3)]
    [InlineData(3, 2)]
    public async Task NoAnswer_WinsOverNo(int unanswered, int refused)
    {
        var scenario = WithRows();
        var probe = scenario.Insider()
            .AnswerAppOnly(Caller, RowSet, IpRenewalHistoryCases.Row(Right, unanswered).Id, null)
            .AnswerAppOnly(Caller, RowSet, IpRenewalHistoryCases.Row(Right, refused).Id, AccessRights.None);
        var source = SourceFor(scenario, _ => probe).Source;

        (await source.ReadAsync(Right, Now, UserCaller())).Should().BeSameAs(IpFactReadResult.Forbidden);
        var batch = () => source.ReadManyAsync([Right], Now, UserCaller());
        await batch.Should().ThrowAsync<IpFactAccessUnansweredException>();
    }

    // ── A question without an answer ──

    [Theory(DisplayName = "Renewal rights: a question without an answer refuses a single read and fails a batch whole")]
    [InlineData("the table")]
    [InlineData("a row")]
    [InlineData("a row of the parent")]
    [InlineData("the reinstatement")]
    [InlineData("the columns' metadata")]
    [InlineData("no column in the metadata")]
    [InlineData("the column permissions")]
    [InlineData("the administrator role")]
    [InlineData("the metadata of the next renewal date")]
    [InlineData("the permissions of the next renewal date")]
    public async Task AQuestionWithoutAnAnswer_RefusesTheRead(string question)
    {
        var scenario = WithRows();
        var record = IpReinstatementSamples.Store(scenario.World, IpReinstatementSamples.Record(IpReinstatementSamples.Facts(Right, 3))).Id;
        var probe = scenario.Insider();
        (await DocumentAsync(scenario, probe)).GetProperty("renewal").ValueKind.Should().Be(JsonValueKind.Object, "the control");
        switch (question)
        {
            case "the table": probe.PrivilegeUnansweredAppOnly(Caller, IpFactsScenario.ReadRenewals); break;
            case "a row": probe.AnswerAppOnly(Caller, RowSet, IpRenewalHistoryCases.Row(Right, 3).Id, null); break;
            case "a row of the parent": probe.AnswerAppOnly(Caller, RowSet, IpRenewalHistoryCases.Row(Parent, 5).Id, null); break;
            case "the reinstatement": probe.AnswerAppOnly(Caller, RecordSet, record, null); break;
            case "the columns' metadata":
                scenario.World.Entities.Setup(e => e.GetColumnMetadataAsync("sprk_iprenewal", It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException("dataverse"));
                break;
            case "no column in the metadata":
                scenario.World.Entities.Setup(e => e.GetColumnMetadataAsync("sprk_iprenewal", It.IsAny<CancellationToken>())).ReturnsAsync(new Dictionary<string, ColumnMetadata>());
                break;
            case "the metadata of the next renewal date":
                scenario.World.Entities.Setup(e => e.GetColumnMetadataAsync("sprk_ipright", It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException("dataverse"));
                break;
            default:
                if (question == "the permissions of the next renewal date")
                    scenario.World.NextRenewalDateIsSecured = true;
                else
                    scenario.World.SecuredRenewalColumns.Add("sprk_outcome");
                var table = question == "the administrator role" ? "role" : "fieldpermission";
                scenario.World.QueryFault = query =>
                {
                    if (query.EntityName == table)
                        throw new TimeoutException("dataverse");
                };
                break;
        }

        var log = new IpCreatingActionRaiseTests.ListLogger<IpFactSource>();
        var (source, _) = SourceFor(scenario, _ => probe, log);

        (await source.ReadAsync(Right, Now, UserCaller())).Should().BeSameAs(IpFactReadResult.Forbidden);
        (await source.ReadAfterAccessCheckAsync(Right, Now, RouteContext(Right), CancellationToken.None)).Should().BeSameAs(IpFactReadResult.Forbidden);
        var batch = () => source.ReadManyAsync([IpFactsScenario.ReadableTarget, Right], Now, UserCaller());
        await batch.Should().ThrowAsync<IpFactAccessUnansweredException>();
        log.Messages.Should().NotContain(m => m.Contains("dataverse", StringComparison.Ordinal), "ids and codes only");
        (await source.ReadAsync(Right, Now, FactCaller.ForBackgroundRun())).Status.Should().Be(IpFactReadStatus.Found, "a background run is not asked");
    }

    [Fact(DisplayName = "Renewal rights: a read the caller cancels at the column question is cancelled, not refused")]
    public async Task ACancellationAtTheColumnQuestion_IsACancellation()
    {
        using var cancel = new CancellationTokenSource();
        var scenario = WithRows();
        scenario.World.Entities.Setup(e => e.GetColumnMetadataAsync("sprk_iprenewal", It.IsAny<CancellationToken>()))
            .Returns((string _, CancellationToken ct) =>
            {
                cancel.Cancel();
                return Task.FromException<IReadOnlyDictionary<string, ColumnMetadata>>(new OperationCanceledException(ct));
            });

        var read = () => SourceFor(scenario, s => s.Insider()).Source.ReadAsync(Right, Now, UserCaller(), cancel.Token);

        await read.Should().ThrowAsync<OperationCanceledException>();
    }

    // ── A batch, and a background run ──

    [Fact(DisplayName = "Renewal rights: a batch keeps a right whose renewal facts are left out, and each right has its own answer")]
    public async Task ABatch_AnswersEachRightByItsOwnRows()
    {
        var other = IpFactsScenario.ReadableTarget;
        var scenario = WithRows();
        Store(scenario, IpRenewalHistoryCases.Row(other, 1, IpFactCodes.OutcomePaid));
        var probe = scenario.Insider().AnswerAppOnly(Caller, RowSet, IpRenewalHistoryCases.Row(Right, 3).Id, AccessRights.None);

        var batch = await SourceFor(scenario, _ => probe).Source.ReadManyAsync([Right, other], Now, UserCaller());

        batch.Select(b => b.RightId).Should().Equal(Right, other);
        AssertLeftOut(batch[0].Document, OfTheRight);
        Unavailable(batch[1].Document).Should().BeEmpty();
        batch[1].Document.GetProperty("renewal").GetProperty("lastPaidPeriod").GetInt32().Should().Be(1);
    }

    [Fact(DisplayName = "Renewal rights: a background run asks none of the questions and reads what it read, whatever anyone's rights are")]
    public async Task ABackgroundRun_IsAskedNothing()
    {
        var scenario = WithRows();
        IpReinstatementSamples.Store(scenario.World, IpReinstatementSamples.Record(IpReinstatementSamples.Facts(Right, 3)));
        var whole = await DocumentAsync(scenario, scenario.Insider());
        scenario.World.SecuredRenewalColumns.UnionWith(IpFactSource.RenewalColumns);
        scenario.World.NextRenewalDateIsSecured = true;
        scenario.World.Entities.Invocations.Clear();
        scenario.World.Queried.Clear();
        var probe = new CallerRecordAccessProbeDouble();

        var document = await DocumentAsync(scenario, probe, FactCaller.ForBackgroundRun());

        RenewalFacts(document).Should().Equal(RenewalFacts(whole));
        document.GetProperty("renewal").GetProperty("reinstatement").GetProperty("skippedThroughPeriod").GetInt32().Should().Be(3);
        probe.AppOnlyCalls.Should().BeEmpty();
        probe.AppOnlyPrivilegeCalls.Should().BeEmpty();
        scenario.World.Queried.Should().NotContain(["fieldpermission", "role"]);
        scenario.World.Entities.Verify(e => e.GetColumnMetadataAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        scenario.World.Queried.Count(t => t is "sprk_iprenewal").Should().Be(1);
        scenario.World.Queried.Count(t => t is "sprk_decisionrecord").Should().Be(1);

        Store(scenario, IpRenewalHistoryCases.Row(Right, 4, creator: IpRenewalHistoryCases.OtherApplication));
        var unreadable = await DocumentAsync(scenario, probe, FactCaller.ForBackgroundRun());
        Unavailable(unreadable).Should().Equal("renewal");
        unreadable.GetProperty("dates").GetProperty("nextRenewal").GetString().Should().Be(NextRenewal, "a background run has the stored date, whatever the history is");
    }

    // ── The access question of the engine's intake ──

    [Theory(DisplayName = "Renewal rights: a caller who may read the right is still one who can read it for a candidate, whatever their rights on its renewal rows")]
    [InlineData("the table")]
    [InlineData("a row")]
    [InlineData("a column")]
    [InlineData("the reinstatement")]
    public async Task TheCandidateAccess_IsStillResolved(string without)
    {
        var scenario = WithRows();
        var record = IpReinstatementSamples.Store(scenario.World, IpReinstatementSamples.Record(IpReinstatementSamples.Facts(Right, 3))).Id;
        var probe = scenario.Insider();
        switch (without)
        {
            case "the table": WithoutTheTable(probe); break;
            case "a row": probe.AnswerAppOnly(Caller, RowSet, IpRenewalHistoryCases.Row(Right, 3).Id, AccessRights.None); break;
            case "a column": scenario.World.SecuredRenewalColumns.Add("sprk_outcome"); break;
            case "the reinstatement": probe.AnswerAppOnly(Caller, RecordSet, record, AccessRights.None); break;
        }

        var (source, _) = SourceFor(scenario, _ => probe);
        var access = new FactResolverCandidateAccess(
            new ServiceCollection().AddSingleton<IFactResolver>(new IpFactResolver(source, NullLogger<IpFactResolver>.Instance)).BuildServiceProvider(), TimeProvider.System);

        Unavailable(await DocumentAsync(scenario, probe)).Should().Contain("renewal", "the test's premise");
        (await access.CanCallerReadAsync(Right, UserPrincipal(), CancellationToken.None)).Should().BeTrue();
        (await access.CanCallerReadAsync(IpFactsScenario.Unknown, UserPrincipal(), CancellationToken.None)).Should().BeFalse("the control: a right they cannot read");
    }
}
