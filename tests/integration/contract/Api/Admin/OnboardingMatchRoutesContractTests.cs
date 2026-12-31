using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Onboarding;
using Sprk.Bff.Api.Tests.Finance.Files;
using Xunit;

namespace Sprk.Bff.Api.Tests.Api.Admin;

/// <summary>The real BFF host for the two routes about matches, with the capability decision and the service doubled.</summary>
public sealed class OnboardingMatchHostFixture : AdminJobsTestFixture
{
    public OnboardingCapabilityDecision Decision { get; set; } = new(null, OnboardingCapabilityReason.NotAMember);

    public MatchCallOutcome Outcome { get; set; }

    /// <summary>The answer to a request that is not whole, which the service gives after it judged the caller.</summary>
    public MatchCallOutcome Refusal => Outcome == MatchCallOutcome.NotFound ? Outcome : MatchCallOutcome.Invalid;

    public List<string> Calls { get; } = [];

    public List<(Guid Batch, OnboardingCapability Capability)> Asked { get; } = [];

    public void Reset(OnboardingCapabilityDecision decision, MatchCallOutcome outcome = MatchCallOutcome.Ok)
    {
        (Decision, Outcome) = (decision, outcome);
        Calls.Clear();
        Asked.Clear();
    }

    private sealed class Matches(OnboardingMatchHostFixture fixture)
        : MatchConfirmationService(null!, null!, null!, null!, null!, null!, null!, null!, null!, NullLogger<MatchConfirmationService>.Instance)
    {
        public override Task<(MatchCallOutcome Outcome, MatchPairsPage? Page)> ListAsync(
            Guid batchId, int? skip, Guid person, ClaimsPrincipal? principal, string? bearerToken, CancellationToken ct)
        {
            if (skip is null) return Task.FromResult((fixture.Refusal, (MatchPairsPage?)null));
            fixture.Calls.Add($"list {batchId} {skip} {person} {principal?.Identity?.IsAuthenticated} {bearerToken is not null}");
            var pair = new MatchShownPair(
                person, ["record"], "contact", "email", "P-1", "Quill", null, null, batchId, [new("emailaddress1", "a", null, false)], null, "record-not-available");
            return Task.FromResult((fixture.Outcome, fixture.Outcome == MatchCallOutcome.Ok ? new MatchPairsPage(new string('f', 64), 1, [pair]) : null));
        }

        public override Task<(MatchCallOutcome Outcome, IReadOnlyList<MatchConfirmed>? Pairs)> ConfirmAsync(
            Guid batchId, string? file, IReadOnlyList<MatchToConfirm>? asked, Guid person, ClaimsPrincipal? principal, string? bearerToken, CancellationToken ct)
        {
            if (asked is null) return Task.FromResult((fixture.Refusal, (IReadOnlyList<MatchConfirmed>?)null));
            fixture.Calls.Add($"confirm {batchId} {file} {asked.Count} {person} {principal?.Identity?.IsAuthenticated} {bearerToken is not null}");
            return Task.FromResult((fixture.Outcome, fixture.Outcome == MatchCallOutcome.Ok
                ? (IReadOnlyList<MatchConfirmed>?)[.. asked.Select((one, i) => new MatchConfirmed(one.PairId, i == 0, i == 0 ? null : "changed"))] : null));
        }
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<OnboardingCapabilityAuthority>();
            services.AddScoped(_ =>
            {
                var authority = new Mock<OnboardingCapabilityAuthority>(MockBehavior.Strict, new RecordingRightsProbe(),
                    Mock.Of<IGenericEntityService>(), new ConfigurationBuilder().Build(), NullLogger<OnboardingCapabilityAuthority>.Instance);
                authority.Setup(a => a.DecideForBatchAsync(It.IsAny<string?>(), It.IsAny<OnboardingCapability>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync((string? _, OnboardingCapability capability, Guid batch, CancellationToken _) =>
                    {
                        Asked.Add((batch, capability));
                        return Decision;
                    });
                return authority.Object;
            });
            services.RemoveAll<MatchConfirmationService>();
            services.AddScoped<MatchConfirmationService>(_ => new Matches(this));
        });
    }
}

/// <summary>
/// The wire contract of <c>GET …/batches/{batchId}/match-pairs</c> and <c>POST …/batches/{batchId}/match-confirmations</c>
/// (spaarke-data-onboarding-r1 task 034, slice 10): who is let in, what a request may hold, the answers, and that nothing is cached.
/// </summary>
public sealed class OnboardingMatchRoutesContractTests(OnboardingMatchHostFixture fixture) : IClassFixture<OnboardingMatchHostFixture>
{
    private static readonly Guid Batch = Guid.Parse("00340000-0000-4000-8000-0000000000b1");
    private static readonly Guid Caller = Guid.Parse("00340000-0000-4000-8000-0000000000a1");
    private static readonly OnboardingCapabilityDecision Granted = new(Caller, OnboardingCapabilityReason.Granted);
    private static readonly string File = new('f', 64);
    private static readonly string Hash = new('a', 64);

    private static object Pair(Guid? id = null, string? hash = null) => new { pairId = id ?? Guid.NewGuid(), shownHash = hash ?? Hash };

    private static object Body(params object[] pairs) => new { file = File, pairs = pairs.Length == 0 ? [Pair()] : pairs };

    private static async Task<(HttpResponseMessage Response, JsonElement Body)> SendAsync(HttpClient client, bool confirm, object? body = null, string query = "")
    {
        var route = $"/api/admin/onboarding/batches/{Batch}/{(confirm ? "match-confirmations" : "match-pairs")}{query}";
        var response = confirm
            ? await client.PostAsync(route, new StringContent(body as string ?? JsonSerializer.Serialize(body ?? Body()), Encoding.UTF8, "application/json"))
            : await client.GetAsync(route);
        var text = await response.Content.ReadAsStringAsync();
        return (response, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NoToken_Is401_AndNothingRuns(bool confirm)
    {
        fixture.Reset(Granted);
        using var client = fixture.CreateUnauthenticatedClient();

        (await SendAsync(client, confirm)).Response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        fixture.Asked.Should().BeEmpty();
        fixture.Calls.Should().BeEmpty();
    }

    [Theory]
    [InlineData(false, OnboardingCapabilityReason.NotAMember, HttpStatusCode.NotFound)]
    [InlineData(true, OnboardingCapabilityReason.NotAMember, HttpStatusCode.NotFound)]
    [InlineData(false, OnboardingCapabilityReason.BatchUnknownOrNotOwned, HttpStatusCode.NotFound)]
    [InlineData(true, OnboardingCapabilityReason.BatchUnknownOrNotOwned, HttpStatusCode.NotFound)]
    [InlineData(false, OnboardingCapabilityReason.ReadFault, HttpStatusCode.Forbidden)]
    [InlineData(true, OnboardingCapabilityReason.ReadFault, HttpStatusCode.Forbidden)]
    public async Task WhoeverMayNotApproveTheBatch_IsRefused_AndNothingRuns(bool confirm, OnboardingCapabilityReason reason, HttpStatusCode expected)
    {
        fixture.Reset(new OnboardingCapabilityDecision(Caller, reason));
        using var client = fixture.CreateNonAdminClient();

        (await SendAsync(client, confirm)).Response.StatusCode.Should().Be(expected);

        fixture.Asked.Should().Equal((Batch, OnboardingCapability.ApproveBatch));
        fixture.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task ThePairs_AreAskedForAsTheResolvedCaller_AndNeverCached()
    {
        fixture.Reset(Granted);
        using var client = fixture.CreateNonAdminClient();

        var (response, body) = await SendAsync(client, confirm: false, query: "?skip=50");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.CacheControl!.NoStore.Should().BeTrue();
        fixture.Calls.Should().Equal($"list {Batch} 50 {Caller} True True");
        body.GetRawText().Should().Be(JsonSerializer.Serialize(new
        {
            file = File,
            total = 1,
            pairs = new[]
            {
                new
                {
                    pairId = Caller, kinds = new[] { "record" }, table = "contact", rule = "email", rowSourceId = "P-1", rowName = "Quill",
                    standingSourceId = (string?)null, standingName = (string?)null, recordId = Batch,
                    columns = new[] { new { column = "emailaddress1", row = "a", standing = (string?)null, standingIsReadable = false } },
                    shownHash = (string?)null, code = "record-not-available",
                },
            },
        }));
    }

    [Fact]
    public async Task AConfirmation_NamesTheResolvedCaller_AndAnswersEveryPair()
    {
        fixture.Reset(Granted);
        using var client = fixture.CreateNonAdminClient();
        var (first, second) = (Guid.NewGuid(), Guid.NewGuid());

        var (response, body) = await SendAsync(client, confirm: true, Body(Pair(first), Pair(second)));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.CacheControl!.NoStore.Should().BeTrue();
        fixture.Calls.Should().Equal($"confirm {Batch} {File} 2 {Caller} True True");
        body.GetRawText().Should().Be(
            $$"""{"batchId":"{{Batch}}","pairs":[{"pairId":"{{first}}","confirmed":true,"code":null},{"pairId":"{{second}}","confirmed":false,"code":"changed"}]}""");
    }

    [Theory]
    [InlineData("?skip=-1")]
    [InlineData("?skip=x")]
    [InlineData("?skip=")]
    [InlineData("?skip=1&skip=2")]
    [InlineData("?skip=99999999999")]
    public async Task ASkipThatIsNoNumber_Is400(string query)
    {
        fixture.Reset(Granted);
        using var client = fixture.CreateNonAdminClient();

        var (response, body) = await SendAsync(client, confirm: false, query: query);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        body.GetProperty("errorCode").GetString().Should().Be("ONBOARDING_MATCH_INVALID_REQUEST");
        fixture.Calls.Should().BeEmpty();
    }

    public static TheoryData<string> WrongBodies()
    {
        var id = Guid.NewGuid();
        return new()
        {
            "", "null", "[]", "{", "{}",
            JsonSerializer.Serialize(new { file = File }),
            JsonSerializer.Serialize(new { file = File, pairs = Array.Empty<object>() }),
            JsonSerializer.Serialize(new { file = File, pairs = new object?[] { null } }),
            JsonSerializer.Serialize(new { file = new string('F', 64), pairs = new[] { Pair() } }),
            JsonSerializer.Serialize(new { pairs = new[] { Pair() } }),
            JsonSerializer.Serialize(new { file = File, pairs = new[] { Pair() }, confirmedBy = id }),
            JsonSerializer.Serialize(new { file = File, pairs = new[] { new { pairId = id, shownHash = Hash, table = "contact" } } }),
            JsonSerializer.Serialize(Body(Pair(hash: "abc"))),
            JsonSerializer.Serialize(Body(Pair(Guid.Empty))),
            JsonSerializer.Serialize(Body(Pair(id), Pair(id))),
            JsonSerializer.Serialize(Body([.. Enumerable.Range(0, 51).Select(_ => Pair())])),
        };
    }

    [Theory]
    [MemberData(nameof(WrongBodies))]
    public async Task ABodyThatIsNotWhole_Is400_AndNothingRuns(string body)
    {
        fixture.Reset(Granted);
        using var client = fixture.CreateNonAdminClient();

        var (response, problem) = await SendAsync(client, confirm: true, body);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        problem.GetProperty("errorCode").GetString().Should().Be("ONBOARDING_MATCH_INVALID_REQUEST");
        fixture.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task ACallerWhoMayNotSeeTheBatch_IsNotToldThatTheirRequestIsWrong()
    {
        fixture.Reset(Granted, MatchCallOutcome.NotFound);
        using var client = fixture.CreateNonAdminClient();

        (await SendAsync(client, confirm: false, query: "?skip=x")).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await SendAsync(client, confirm: true, "{")).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task FiftyPairs_AreTaken()
    {
        fixture.Reset(Granted);
        using var client = fixture.CreateNonAdminClient();

        (await SendAsync(client, confirm: true, Body([.. Enumerable.Range(0, 50).Select(_ => Pair())]))).Response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData(MatchCallOutcome.NotFound, HttpStatusCode.NotFound, "ONBOARDING_BATCH_NOT_FOUND")]
    [InlineData(MatchCallOutcome.WrongState, HttpStatusCode.Conflict, "ONBOARDING_BATCH_WRONG_STATE")]
    [InlineData(MatchCallOutcome.Changed, HttpStatusCode.Conflict, "ONBOARDING_MATCH_PAIRS_CHANGED")]
    [InlineData(MatchCallOutcome.LastRunFailed, HttpStatusCode.Conflict, "ONBOARDING_LAST_STAGE_RUN_FAILED")]
    [InlineData(MatchCallOutcome.RunOpen, HttpStatusCode.Conflict, "ONBOARDING_STAGE_ALREADY_RUNNING")]
    [InlineData(MatchCallOutcome.RunsUnclear, HttpStatusCode.Conflict, "ONBOARDING_STAGE_RUNS_UNCLEAR")]
    [InlineData(MatchCallOutcome.StagerUnknown, HttpStatusCode.Conflict, "ONBOARDING_STAGER_UNKNOWN")]
    [InlineData(MatchCallOutcome.FourEyesRequired, HttpStatusCode.Forbidden, "ONBOARDING_FOUR_EYES_REQUIRED")]
    [InlineData(MatchCallOutcome.Unavailable, HttpStatusCode.ServiceUnavailable, "ONBOARDING_MATCH_UNAVAILABLE")]
    public async Task ARefusal_HasItsCode(MatchCallOutcome outcome, HttpStatusCode expected, string code)
    {
        fixture.Reset(Granted, outcome);
        using var client = fixture.CreateNonAdminClient();
        foreach (var confirm in new[] { false, true })
        {
            var (response, body) = await SendAsync(client, confirm);

            response.StatusCode.Should().Be(expected);
            body.GetProperty("errorCode").GetString().Should().Be(code);
            body.GetProperty("correlationId").GetString().Should().NotBeNullOrEmpty();
        }
    }
}
