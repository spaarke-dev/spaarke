using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using NodaTime;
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
/// spaarke-ip-module-r1 (fact contract 1.7.0): the fact document (<see cref="IpFactSource.ReadAsync"/>) and W3 (<see cref="IpRenewalPeriodWriter"/>)
/// read the SAME stored renewal rows and judge them alike, as the shared cases state (<see cref="IpRenewalHistoryCases"/>). The in-memory Dataverse
/// returns only the columns a query names, so a column either reader leaves out is seen here.
/// </summary>
public sealed class IpRenewalHistoryReadersTests
{
    private static readonly Guid Right = IpFactsScenario.Open;
    private static readonly Guid Parent = Guid.Parse("a0610000-0000-4000-8000-0000000000c9");
    private static readonly Instant Now = Instant.FromUtc(2026, 12, 13, 9, 0);
    private readonly IpCreatingActionRaiseTests.ListLogger<IpFactSource> _factLog = new();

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
        IpFactDocument.Read(read.Document!.Value).ContractVersion.Should().Be("1.7.0", "the engine's reader reads it");
        return read.Document!.Value;
    }

    private IpFactSource Source(IpFactsScenario scenario) => new(
        scenario.World.Entities.Object, new CallerRecordAccessProbeDouble(),
        new IpWizardRunWriter(scenario.World.Entities.Object, new RecordOwnershipResolverDouble(), TimeProvider.System, NullLogger<IpWizardRunWriter>.Instance),
        _factLog);

    /// <summary>W3 over the scenario's rows. Its Dataverse takes no transaction, so an answer other than a fault says nothing was sent.</summary>
    private static IpRenewalPeriodWriter Writer(IpFactsScenario scenario)
    {
        var lease = new ProcessLocalScheduledJobLease();
        var decisions = new IpRenewalDecisionWriter(scenario.World.Entities.Object, lease, Mock.Of<IIpRenewalTaskConfirmation>(),
            _ => throw new NotSupportedException(), (_, _) => throw new NotSupportedException(), TimeProvider.System, NullLogger<IpRenewalDecisionWriter>.Instance);
        return new IpRenewalPeriodWriter(scenario.World.Entities.Object, new RecordOwnershipResolverDouble(), lease, decisions, NullLogger<IpRenewalPeriodWriter>.Instance);
    }

    private static async Task<string> W3Async(IpFactsScenario scenario, int period, Guid? right = null) =>
        await Writer(scenario).WouldCreateAsync(IpRenewalSamples.Period(period, right: right ?? Right), CancellationToken.None) switch
        {
            IpRenewalWouldCreate.Yes => IpRenewalPeriodRules.WrittenCode,
            IpRenewalWouldCreate.No no => no.Code,
            IpRenewalWouldCreate.Unavailable unavailable => unavailable.Code,
            var other => throw new InvalidOperationException(other.ToString()),
        };

    private static async Task AssertW3Refuses(IpFactsScenario scenario, Guid right)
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
            return;
        }

        Unavailable(doc).Should().BeEmpty();
        _factLog.Entries.Should().NotContain(e => e.Level >= LogLevel.Warning);
        var renewal = doc.GetProperty("renewal");
        renewal.ValueKind.Should().Be(c.AnyRow ? JsonValueKind.Object : JsonValueKind.Null);
        if (c.AnyRow)
        {
            (Number(renewal, "lastPaidPeriod"), Number(renewal, "openPeriodNumber")).Should().Be((c.LastPaid, c.Open));
        }

        (await W3Async(scenario, 4), await W3Async(scenario, 5)).Should().Be(c.W3);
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
        // A world that does not hold the user answers its read with a fault.
        var scenario = Scenario();
        IpRenewalHistoryCases.Store(scenario.World, IpRenewalHistoryCases.ById("a person's row at another id"), Right);
        scenario.World.Remove("systemuser", IpRenewalHistoryCases.Person);

        var read = async () => await Source(scenario).ReadAsync(Right, Now, FactCaller.ForBackgroundRun());
        await read.Should().ThrowAsync<InvalidOperationException>("no document says anything about a history that was not judged");
        (await W3Async(scenario, 4)).Should().Be(IpRenewalPeriodRules.UnavailableCode);

        scenario.World.Add("systemuser", IpRenewalHistoryCases.Person);
        (await DocumentAsync(scenario)).GetProperty("renewal").ValueKind.Should().Be(JsonValueKind.Null);
        (await W3Async(scenario, 4)).Should().Be(IpRenewalPeriodRules.WrittenCode);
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
    }
}
