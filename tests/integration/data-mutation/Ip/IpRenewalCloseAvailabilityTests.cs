using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Engine;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1, close a renewal period by hand (slice S4): <see cref="IpRenewalCloseAvailability"/> says yes only when every condition of the route is
/// a clear yes, and <see cref="IIpRenewalCloseInProgress"/>'s default never says "none".
/// </summary>
public sealed class IpRenewalCloseAvailabilityTests
{
    private const string OtherChannel = IpRenewalDecisionKey.OutcomePaidOtherChannel;
    private const string NotPayable = IpRenewalDecisionKey.OutcomeNotPayable;
    private static readonly Guid Me = Guid.Parse("06400000-0000-4000-8000-0000000000c1");

    private readonly Metadata _metadata = new();
    private readonly Mock<IGenericEntityService> _entities = new(MockBehavior.Strict);
    private readonly Mock<IIpRulesEngineGateway> _gateway = new(MockBehavior.Strict);
    private readonly IConfigurationRoot _configuration = new ConfigurationBuilder().AddInMemoryCollection().Build();
    private readonly IpCreatingActionRaiseTests.ListLogger<IpRenewalCloseAvailability> _log = new();
    private readonly HashSet<string> _readable = [.. IpRenewalDecisionRules.W5Columns];
    private IpRulesEngineCapabilities _engine = new(TakesClosedByMistake: true, TakesNotPayable: true);
    private Exception? _profileFault;

    public IpRenewalCloseAvailabilityTests()
    {
        _gateway.Setup(g => g.Capabilities).Returns(() => _engine);
        _configuration[IpRenewalsOptions.EnabledKey] = "true";
        _entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>())).ReturnsAsync((QueryExpression q, CancellationToken _) =>
            q.EntityName switch
            {
                _ when _profileFault is { } fault => throw fault,
                "systemuser" => new EntityCollection([new Entity("systemuser", Me)]),
                "role" => new EntityCollection(),
                "fieldpermission" => new EntityCollection(_readable.Select(c => new Entity("fieldpermission", Guid.NewGuid())
                {
                    ["attributelogicalname"] = c,
                    ["entityname"] = IpRenewalPeriodWriter.Table,
                }).ToList()),
                _ => throw new InvalidOperationException($"unexpected read of {q.EntityName}"),
            });
    }

    /// <summary>A new instance per call, as a request has.</summary>
    private Task<bool> Ask(IpRenewalCloseRoute route, string? outcome = null, CancellationToken ct = default) =>
        new IpRenewalCloseAvailability(_gateway.Object, _configuration, _metadata, _entities.Object, _log).IsAvailableAsync(route, outcome, ct);

    private static (string Route, string? Outcome)[] Every =>
    [
        ("Close", OtherChannel), ("StateMistake", null), ("TrueOutcome", IpRenewalDecisionKey.OutcomePaid), ("TrueOutcome", OtherChannel),
        ("TrueOutcome", IpRenewalDecisionKey.OutcomeAbandoned),
    ];

    /// <summary>The change of a decision raises nothing, so only its own answer of the engine opens it, and it opens nothing else.</summary>
    [Fact]
    public async Task ChangingADecision_NeedsItsOwnAnswerOfTheEngine_TheSwitchAndTheColumns()
    {
        var all = new IpRulesEngineCapabilities(true, true, true);
        string? Missing(IpRulesEngineCapabilities engine, bool switchedOn = true) =>
            IpRenewalCloseAvailability.MissingOf(IpRenewalCloseRoute.ChangeDecision, null, engine, switchedOn, "0.0");

        Missing(all).Should().Be(IpRenewalCloseAvailability.EngineCode);
        Missing(new(false, false, TakesDecisionChange: true)).Should().BeNull("neither another capability nor the contract is asked");
        Missing(new(false, false, TakesDecisionChange: true), switchedOn: false).Should().Be(IpRenewalCloseAvailability.SwitchCode);
        foreach (var route in Enum.GetValues<IpRenewalCloseRoute>().Where(r => r != IpRenewalCloseRoute.ChangeDecision))
        {
            IpRenewalCloseAvailability.MissingOf(route, OtherChannel, new(false, true, true, TakesDecisionChange: true), switchedOn: true, "99.0")
                .Should().Be(IpRenewalCloseAvailability.EngineCode, route.ToString());
        }

        _engine = new(false, false, TakesDecisionChange: true);
        (await Ask(IpRenewalCloseRoute.ChangeDecision)).Should().BeTrue();
        _metadata.Answers["sprk_decision"] = """[{"IsSecured":false}]""";
        (await Ask(IpRenewalCloseRoute.ChangeDecision)).Should().BeFalse();
        _log.Entries.Should().Contain(e => e.Level == LogLevel.Warning && e.Message.Contains(IpRenewalCloseAvailability.ColumnNotSecuredCode));
    }

    private async Task EveryRouteIsClosed(string condition)
    {
        foreach (var (route, outcome) in Every)
        {
            _log.Entries.Clear();
            (await Ask(Enum.Parse<IpRenewalCloseRoute>(route), outcome)).Should().BeFalse($"{route} {outcome}");
            _log.Entries.Should().Contain(e => e.Level == LogLevel.Warning && e.Message.Contains(condition) && e.Message.Contains(route));
        }
    }

    [Fact]
    public async Task WithEveryCondition_EveryRouteIsAvailable()
    {
        foreach (var (route, outcome) in Every)
            (await Ask(Enum.Parse<IpRenewalCloseRoute>(route), outcome)).Should().BeTrue($"{route} {outcome}");
    }

    [Fact]
    public async Task AnEngineThatDoesNotTakeTheRaises_ClosesEveryRoute()
    {
        _engine = _engine with { TakesClosedByMistake = false };

        await EveryRouteIsClosed(IpRenewalCloseAvailability.EngineCode);
        _metadata.Asked.Should().BeEmpty("nothing else has to be asked");
    }

    [Theory]
    [InlineData("false")]
    [InlineData(null)]
    [InlineData("maybe")]
    public async Task WithTheRenewalsSwitchOff_OnlyTheTrueOutcomeIsAvailable(string? value)
    {
        _configuration[IpRenewalsOptions.EnabledKey] = value;

        (await Ask(IpRenewalCloseRoute.Close, OtherChannel)).Should().BeFalse();
        (await Ask(IpRenewalCloseRoute.StateMistake)).Should().BeFalse();
        _log.Entries.Should().HaveCount(2).And.OnlyContain(e => e.Message.Contains(IpRenewalCloseAvailability.SwitchCode));
        foreach (var outcome in IpRenewalDecisionKey.TrueOutcomes.Where(o => o != NotPayable))
            (await Ask(IpRenewalCloseRoute.TrueOutcome, outcome)).Should().BeTrue(outcome);
    }

    [Fact]
    public async Task TheSwitch_IsReadEachTime()
    {
        var instance = new IpRenewalCloseAvailability(_gateway.Object, _configuration, _metadata, _entities.Object, _log);
        (await instance.IsAvailableAsync(IpRenewalCloseRoute.StateMistake, null, CancellationToken.None)).Should().BeTrue();

        _configuration[IpRenewalsOptions.EnabledKey] = "false";
        (await instance.IsAvailableAsync(IpRenewalCloseRoute.StateMistake, null, CancellationToken.None)).Should().BeFalse();

        _configuration[IpRenewalsOptions.EnabledKey] = "true";
        (await instance.IsAvailableAsync(IpRenewalCloseRoute.StateMistake, null, CancellationToken.None)).Should().BeTrue();
    }

    [Theory]
    [InlineData("Close", OtherChannel, false, "1.9.0", null)]
    [InlineData("TrueOutcome", OtherChannel, false, "1.9.0", null)]
    [InlineData("StateMistake", null, false, "1.9.0", null)]
    [InlineData("Close", NotPayable, false, "1.10.0", IpRenewalCloseAvailability.NotPayableCode)]
    [InlineData("TrueOutcome", NotPayable, false, "1.10.0", IpRenewalCloseAvailability.NotPayableCode)]
    [InlineData("Close", NotPayable, true, "1.9.0", IpRenewalCloseAvailability.ContractCode)]
    [InlineData("TrueOutcome", NotPayable, true, "1.9.0", IpRenewalCloseAvailability.ContractCode)]
    [InlineData("Close", NotPayable, true, "", IpRenewalCloseAvailability.ContractCode)]
    [InlineData("Close", NotPayable, true, "1.10.0", null)]
    [InlineData("TrueOutcome", NotPayable, true, "1.10.0", null)]
    [InlineData("Close", NotPayable, true, "1.11.2", null)]
    [InlineData("Close", NotPayable, true, "2.0.0", null)]
    public void NotPayable_AlsoNeedsTheEngineAndTheContract_AndNothingElseDoes(string route, string? outcome, bool takes, string contract, string? missing) =>
        IpRenewalCloseAvailability.MissingOf(
            Enum.Parse<IpRenewalCloseRoute>(route), outcome, _engine with { TakesNotPayable = takes }, switchedOn: true, contract).Should().Be(missing);

    [Fact]
    public async Task NotPayable_IsJudgedByTheVersionOfThisServersFactDocument() =>
        (await Ask(IpRenewalCloseRoute.Close, NotPayable)).Should()
            .Be(Version.Parse(IpFactReadModel.ContractVersion) >= IpRenewalCloseAvailability.NotPayableContract);

    public static TheoryData<string, string> ColumnProblems
    {
        get
        {
            var data = new TheoryData<string, string>();
            foreach (var column in IpRenewalDecisionRules.W5Columns)
            {
                foreach (var problem in new[] { "not secured", "no answer about security", "missing", "two definitions", "unreadable" })
                    data.Add(column, problem);
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(ColumnProblems))]
    public async Task OneColumnThatIsNotSecuredOnceAndReadable_ClosesEveryRoute(string column, string problem)
    {
        switch (problem)
        {
            case "unreadable": _readable.Remove(column); break;
            default:
                _metadata.Answers[column] = problem switch
                {
                    "not secured" => """[{"IsSecured":false}]""",
                    "no answer about security" => "[{}]",
                    "missing" => "[]",
                    _ => """[{"IsSecured":true},{"IsSecured":true}]""",
                };
                break;
        }

        await EveryRouteIsClosed(problem == "unreadable" ? IpRenewalCloseAvailability.ColumnUnreadableCode : IpRenewalCloseAvailability.ColumnNotSecuredCode);
    }

    [Fact]
    public async Task AReadThatFails_ClosesEveryRoute_AndIsNotKept()
    {
        _metadata.Fault = new HttpRequestException("scripted fault text");
        await EveryRouteIsClosed(IpRenewalCloseAvailability.FaultCode);
        _log.Messages.Should().NotContain(m => m.Contains("scripted fault text"));

        _metadata.Fault = null;
        _profileFault = new TimeoutException("scripted");
        await EveryRouteIsClosed(IpRenewalCloseAvailability.ColumnUnreadableCode);

        _profileFault = null;
        (await Ask(IpRenewalCloseRoute.StateMistake)).Should().BeTrue();
    }

    [Fact]
    public async Task TheCallersCancellation_IsNotAnAnswer()
    {
        using var canceled = new CancellationTokenSource();
        await canceled.CancelAsync();
        _metadata.Fault = new OperationCanceledException(canceled.Token);

        await FluentActions.Awaiting(() => Ask(IpRenewalCloseRoute.StateMistake, ct: canceled.Token)).Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task TheColumnsAreAskedOncePerInstance_OnTheRenewalTable()
    {
        var instance = new IpRenewalCloseAvailability(_gateway.Object, _configuration, _metadata, _entities.Object, _log);

        for (var i = 0; i < 2; i++)
            (await instance.IsAvailableAsync(IpRenewalCloseRoute.Close, OtherChannel, CancellationToken.None)).Should().BeTrue();

        _metadata.Asked.Should().BeEquivalentTo(
            IpRenewalDecisionRules.W5Columns.Select(c => ("EntityDefinitions(LogicalName='sprk_iprenewal')/Attributes", $"LogicalName eq '{c}'")));
    }

    [Fact]
    public async Task ACloseInProgress_CannotBeToldUntilTheEngineRegistersItsAnswer()
    {
        var services = new ServiceCollection();
        services.AddIpModule();
        using (var provider = services.BuildServiceProvider())
        {
            (await provider.GetRequiredService<IIpRenewalCloseInProgress>().ReadAsync(Guid.NewGuid(), Guid.NewGuid(), 4, CancellationToken.None))
                .Should().BeOfType<IpRenewalCloseInProgressAnswer.Unavailable>();
        }

        var engine = Mock.Of<IIpRenewalCloseInProgress>();
        services.Replace(ServiceDescriptor.Scoped(_ => engine));
        using var replaced = services.BuildServiceProvider();
        using var scope = replaced.CreateScope();
        scope.ServiceProvider.GetServices<IIpRenewalCloseInProgress>().Should().ContainSingle().Which.Should().BeSameAs(engine);
    }

    /// <summary>The real availability of a server whose engine has <paramref name="gateway"/>'s capabilities, with every other condition met: the switch is on and
    /// the eight columns are secured and readable. For the tests of the routes that ask it.</summary>
    internal static IpRenewalCloseAvailability Met(IIpRulesEngineGateway gateway, IConfiguration configuration, DataverseWebApiClient? metadata = null)
    {
        return new IpRenewalCloseAvailability(gateway, configuration, metadata ?? new Metadata(), Profiles(), NullLogger<IpRenewalCloseAvailability>.Instance);
    }

    /// <summary>A Dataverse whose application user may read the eight secured columns.</summary>
    internal static IGenericEntityService Profiles() => new IpRenewalCloseAvailabilityTests()._entities.Object;

    /// <summary>The attribute metadata of the renewal table, every column secured once unless a test says otherwise.</summary>
    internal sealed class Metadata() : DataverseWebApiClient(
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Dataverse:ServiceUrl"] = "https://test.crm.dynamics.com" }).Build(),
        NullLogger<DataverseWebApiClient>.Instance, Mock.Of<Azure.Core.TokenCredential>())
    {
        public Dictionary<string, string> Answers { get; } = [];

        public List<(string Set, string? Filter)> Asked { get; } = [];

        public Exception? Fault { get; set; }

        public override Task<List<T>> QueryAsync<T>(
            string entitySetName, string? filter = null, string? select = null, int? top = null, int? skip = null, CancellationToken cancellationToken = default)
        {
            Asked.Add((entitySetName, filter));
            if (Fault is { } fault)
                throw fault;
            var column = filter!.Split('\'')[1];
            return Task.FromResult(JsonSerializer.Deserialize<List<T>>(Answers.GetValueOrDefault(column, """[{"IsSecured":true}]"""))!);
        }
    }
}
