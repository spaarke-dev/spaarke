using System.Security.Claims;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Spaarke.Core.Auth;
using Spaarke.Core.Auth.Rules;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Ai.LinearConsumers;
using Sprk.Bff.Api.Services.Ai.Workflows;
using Sprk.Bff.Api.Services.Finance;
using Sprk.Bff.Api.Tests.Api.Finance;
using Xunit;
using static Sprk.Bff.Api.Tests.Api.Finance.FinanceEndpointsAuthorizationContractTests;

namespace Sprk.Bff.Api.Tests.Auth.Ai;

/// <summary>
/// spaarkeai-mcp-bff-api-r2 task 032 review (F2): the finance section of <see cref="MatterSummaryWorkflow"/> for a SIGNED-IN internal
/// caller. Every other finance case in the suite runs with no signed-in user, so a wrong or empty matter id handed to the finance check
/// or to the finance service would have passed them. Here the caller's rights come from the REAL <see cref="FinanceAuthorizationFilter"/>
/// (step 0 over the real resolvers, <see cref="AuthorizationService"/> and <see cref="OperationAccessRule"/>), substituted only at the
/// Dataverse seams, and the access source grants Read on the summarized matter ONLY: any other id has no rights.
/// </summary>
public sealed class MatterSummaryFinanceAuthorizationTests
{
    private static readonly Guid MatterId = Guid.Parse("6d2b1f0e-4a77-4c1e-9b5a-1a2b3c4d5e6f");

    private const string ValidOutput =
        """{"tldr":["Matter is active"],"summary":"The matter is active.","keywords":"matter","entities":{"organizations":[],"persons":[]}}""";

    [Fact(DisplayName = "032 review F2: an internal caller with Read on the matter gets the finance section; the finance service is called once, with the matter's id")]
    public async Task ExecuteAsync_InternalCallerWithReadOnTheMatter_ReadsFinanceOnceForTheMatter()
    {
        var world = new SignedInWorld();
        world.Access.Grant(FinanceAuthorizationFilter.MatterEntitySet, MatterId, AccessRights.Read);
        world.Finance
            .Setup(f => f.GetSummaryAsync(MatterId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new FinanceSummaryDto { MatterId = MatterId, CurrentSpend = 1200m, Budget = 5000m });

        await world.RunAsync();

        world.Finance.Verify(f => f.GetSummaryAsync(MatterId, It.IsAny<CancellationToken>()), Times.Once());
        world.Finance.Invocations.Should().ContainSingle("the service is called exactly once, for the matter and no other id");
        world.Access.Calls.Should().ContainSingle()
            .Which.Should().Be(new AccessCall(AccessPath.Record, FinanceAuthorizationFilter.MatterEntitySet, MatterId, HasToken: true),
                "the one rights question is Record on the summarized matter, with the caller's token");

        var finance = world.NarratorInput.GetProperty("finance");
        finance.GetProperty("available").GetBoolean().Should().BeTrue();
        finance.GetProperty("currentSpend").GetDecimal().Should().Be(1200m);
        finance.GetProperty("budget").GetDecimal().Should().Be(5000m);
    }

    [Fact(DisplayName = "032 review F2: an internal caller refused on the matter gets no finance section; the finance service is never called")]
    public async Task ExecuteAsync_InternalCallerRefusedOnTheMatter_NeverCallsFinanceAndSectionIsUnavailable()
    {
        var world = new SignedInWorld();
        // Rights on some other matter, none on this one: the finance rule must refuse for MatterId.
        world.Access.Grant(FinanceAuthorizationFilter.MatterEntitySet, Guid.NewGuid(), AccessRights.Read);

        await world.RunAsync();

        world.Finance.Invocations.Should().BeEmpty("a refused finance check never reaches the service");
        world.Access.Calls.Should().ContainSingle()
            .Which.Should().Be(new AccessCall(AccessPath.Record, FinanceAuthorizationFilter.MatterEntitySet, MatterId, HasToken: true));

        var finance = world.NarratorInput.GetProperty("finance");
        finance.GetProperty("available").GetBoolean().Should().BeFalse();
        finance.TryGetProperty("currentSpend", out _).Should().BeFalse("no finance figure reaches the narrator");
    }

    // ---- ebilling-r1 task 201 (design D5): the caller's alerts reach the narrator as type and severity only, and only from a successful read ----

    [Fact(DisplayName = "201: a signed-in caller's alerts are read for the matter, as that caller, and the narrator gets each alert's type and severity only")]
    public async Task ExecuteAsync_SignedInCaller_PassesTheCallersAlerts_TypeAndSeverityOnly()
    {
        var world = new SignedInWorld();
        world.Access.Grant(FinanceAuthorizationFilter.MatterEntitySet, MatterId, AccessRights.Read);
        world.Finance.Setup(f => f.GetSummaryAsync(MatterId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new FinanceSummaryDto { MatterId = MatterId, CurrentSpend = 1500m, Budget = 1000m, BudgetVariance = -500m });
        world.Alerts.Setup(a => a.ReadAsync(MatterId, world.User, It.IsAny<CancellationToken>())).ReturnsAsync(new MatterFinanceAlerts(
            MatterFinanceAlertOutcome.Ok,
            [new SpendSignalDto { SignalType = "Spend", Severity = "Critical", Message = "SECRET sentence", GeneratedAt = DateTime.UtcNow }]));

        await world.RunAsync();

        world.Alerts.Verify(a => a.ReadAsync(MatterId, world.User, It.IsAny<CancellationToken>()), Times.Once());
        var signals = world.NarratorInput.GetProperty("finance").GetProperty("activeSignals");
        signals.GetRawText().Should().Be("""[{"type":"Spend","severity":"Critical"}]""");
        world.NarratorInput.GetRawText().Should().NotContain("SECRET", "the narrator never gets the sentence");
    }

    [Fact(DisplayName = "201: alerts that could not be read are passed as nothing, so the narrator says nothing about alerts")]
    public async Task ExecuteAsync_AlertsNotAvailable_PassesNoAlertList()
    {
        var world = new SignedInWorld();
        world.Access.Grant(FinanceAuthorizationFilter.MatterEntitySet, MatterId, AccessRights.Read);
        world.Finance.Setup(f => f.GetSummaryAsync(MatterId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new FinanceSummaryDto { MatterId = MatterId, CurrentSpend = 1500m, Budget = 1000m, BudgetVariance = -500m });

        await world.RunAsync();

        var finance = world.NarratorInput.GetProperty("finance");
        finance.GetProperty("available").GetBoolean().Should().BeTrue("the figures are still there");
        finance.TryGetProperty("activeSignals", out _).Should().BeFalse("not available is never \"no alerts\"");
    }

    /// <summary>
    /// The workflow over its boundary doubles, with a request context as the host holds it: a signed-in internal caller and request
    /// services carrying the REAL finance rule's dependencies over a recording rights source.
    /// </summary>
    private sealed class SignedInWorld
    {
        private readonly Mock<IDataverseUserClient> _userClient = new(MockBehavior.Strict);
        private readonly Mock<IActionRunner> _runner = new(MockBehavior.Strict);
        private readonly Mock<AnalysisActionService> _actions;
        private readonly MatterSummaryWorkflow _workflow;
        private JsonElement? _captured;

        public SignedInWorld()
        {
            Access = new RecordingAccessDataSource();
            var services = new ServiceCollection().AddLogging();
            StatedCaller.Register(services, StepZeroCallerKind.FlagFalse);
            services.AddSingleton<IAccessDataSource>(Access);
            services.AddScoped<IAuthorizationRule, OperationAccessRule>();
            services.AddScoped<AuthorizationService>();
            services.AddSingleton<CallerRecordAccessProbe>(new RecordingPrivilegeProbe());

            var http = new DefaultHttpContext
            {
                RequestServices = services.BuildServiceProvider().CreateScope().ServiceProvider,
                User = new ClaimsPrincipal(new ClaimsIdentity(
                    [new Claim("oid", FinanceAuthzTestAuthHandler.CallerObjectId)], "Test")),
            };
            http.Request.Headers.Authorization = "Bearer caller-token";

            _actions = new Mock<AnalysisActionService>(MockBehavior.Loose,
                new HttpClient { BaseAddress = new Uri("https://example.crm.dynamics.com/api/data/v9.2/") },
                new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Dataverse:ServiceUrl"] = "https://example.crm.dynamics.com/api/data/v9.2/",
                }).Build(),
                new NoopTokenCredential(),
                NullLogger<AnalysisActionService>.Instance);
            _actions.Setup(a => a.GetActionByCodeAsync(MatterSummaryWorkflow.NarrateActionCode, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new AnalysisAction
                {
                    Id = Guid.NewGuid(),
                    Name = MatterSummaryWorkflow.NarrateActionCode,
                    SystemPrompt = "Summarize the matter in ## Input.",
                    OutputSchemaJson = "{}",
                });

            // The caller's own reads: the matter row, and nothing else (events and documents come back empty, lookups unresolved).
            _userClient
                .Setup(c => c.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string path, CancellationToken _) => path.StartsWith("sprk_matters(", StringComparison.Ordinal)
                    ? DataverseUserResponse.Ok(200, JsonSerializer.SerializeToElement(new Dictionary<string, object?>
                    {
                        ["sprk_mattername"] = "Acme v. Globex",
                        ["sprk_matternumber"] = "M-0042",
                        ["statecode"] = 0,
                    }))
                    : DataverseUserResponse.Ok(200, JsonSerializer.SerializeToElement(new { value = Array.Empty<object>() })));

            _runner
                .Setup(r => r.RunAsync(It.IsAny<AnalysisAction>(), It.IsAny<BoundInputs>(), It.IsAny<LinearRunContext>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((AnalysisAction _, BoundInputs inputs, LinearRunContext _, CancellationToken _) =>
                {
                    _captured = inputs.Operand.Input;
                    using var doc = JsonDocument.Parse(ValidOutput);
                    return doc.RootElement.Clone();
                });

            Alerts.Setup(a => a.ReadAsync(It.IsAny<Guid>(), It.IsAny<ClaimsPrincipal?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(MatterFinanceAlerts.NotAvailable);
            User = http.User;
            _workflow = new MatterSummaryWorkflow(
                _userClient.Object, _actions.Object, _runner.Object, Finance.Object, Alerts.Object,
                new HttpContextAccessor { HttpContext = http }, NullLogger<MatterSummaryWorkflow>.Instance);
        }

        public RecordingAccessDataSource Access { get; }

        public Mock<IFinanceSummaryService> Finance { get; } = new(MockBehavior.Strict);

        /// <summary>ebilling-r1 task 201: the caller's alerts; "not available" unless a case states otherwise.</summary>
        public Mock<IMatterFinanceAlertReader> Alerts { get; } = new(MockBehavior.Strict);

        /// <summary>The signed-in caller of the request.</summary>
        public ClaimsPrincipal User { get; }

        /// <summary>What the narrator was given (the collected facts as JSON).</summary>
        public JsonElement NarratorInput => _captured ?? throw new InvalidOperationException("The narrator was never run.");

        public Task<object?> RunAsync() => _workflow.ExecuteAsync(
            new CodedWorkflowContext { HostRecord = new CodedWorkflowHostRecord("matter", MatterId) }, CancellationToken.None);
    }

    private sealed class NoopTokenCredential : Azure.Core.TokenCredential
    {
        public override Azure.Core.AccessToken GetToken(Azure.Core.TokenRequestContext c, CancellationToken ct) =>
            new("test-token", DateTimeOffset.UtcNow.AddHours(1));

        public override ValueTask<Azure.Core.AccessToken> GetTokenAsync(Azure.Core.TokenRequestContext c, CancellationToken ct) =>
            new(new Azure.Core.AccessToken("test-token", DateTimeOffset.UtcNow.AddHours(1)));
    }
}
