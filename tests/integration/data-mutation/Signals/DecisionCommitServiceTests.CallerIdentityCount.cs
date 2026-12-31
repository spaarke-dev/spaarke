using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Auth;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Signals;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Signals;

/// <summary>
/// Ontology task 170 (D-196): one decision commit asks Dataverse who the caller is ONCE. The REAL commit service runs against
/// the SHIPPED <see cref="CallerRecordAccessProbe"/> with only its wire steps answered in memory and counted (the OBO exchange,
/// <c>WhoAmI()</c>, <c>RetrievePrincipalAccess</c>), inside a request set the way the host sets it. Every rights question the
/// probe is asked still reaches Dataverse: the probe remembers no access result (ISS-010 part C's per-commit access window, above
/// the probe, decides which questions reach it).
/// </summary>
public sealed partial class DecisionCommitServiceTests
{
    [Fact]
    [Trait("status", "new")]
    public async Task T170_OneCommit_AsksWhoAmIOnce_AndAsksEveryRightsQuestion()
    {
        var rig = new Rig();
        var probe = new WireCountingProbe(Caller);
        rig.ProbeOverride = probe;
        var http = Http();
        new HttpContextAccessor().HttpContext = http;

        var result = await rig.CommitAsync(PathBReview(), http: http);

        result.Status.Should().Be(DecisionCommitStatus.Recorded, result.Detail);
        rig.Record.GetAttributeValue<Microsoft.Xrm.Sdk.EntityReference>("sprk_confirmedby").Id.Should().Be(Caller,
            "the remembered answer is the caller's own systemuserid");
        probe.CallerQuestions.Should().BeGreaterThan(1, "the commit asks the probe about the caller more than once");
        probe.WhoAmIs.Should().Be(1, "who the caller is is asked once per request");
        probe.RightsAsked.Should().BeGreaterThan(0).And.Be(probe.RightsQuestions,
            "every rights question still reaches Dataverse (FR-51 is unchanged)");
        probe.PrincipalsAskedAbout.Should().OnlyContain(p => p == Caller);
    }

    /// <summary>#5004, over the shipped probe, with the access window on and off: only an answer from Dataverse about the caller is a 403
    /// (a denied record, one that does not exist); no answer is a 503. Neither writes anything.</summary>
    [Theory]
    [InlineData("429", false, true)]
    [InlineData("429", false, false)]
    [InlineData("503", false, true)]
    [InlineData("503", false, false)]
    [InlineData("exchange", false, true)]
    [InlineData("throws", false, true)]
    [InlineData("throws", false, false)]
    [InlineData("403", true, true)]
    [InlineData("403", true, false)]
    [InlineData("404", true, true)]
    [InlineData("404", true, false)]
    public async Task I5004_OnTheWire_OnlyAnAnswerAboutTheCallerIsForbidden(string wire, bool answered, bool window)
    {
        var rig = new Rig
        {
            ProbeOverride = new WireCountingProbe(Caller) { Wire = wire },
            Configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Signals:DecisionAccessWindow:Enabled"] = window ? "true" : "false",
            }).Build(),
        };

        var result = await rig.CommitAsync(PathBReview());

        result.Status.Should().Be(answered ? DecisionCommitStatus.Forbidden : DecisionCommitStatus.Unavailable);
        StatusOf(result).Should().Be(answered ? StatusCodes.Status403Forbidden : StatusCodes.Status503ServiceUnavailable);
        result.ReasonCode.Should().Be(answered ? DecisionCommitReasons.NotAuthorized : DecisionCommitReasons.AccessNotChecked);
        rig.Writes.Should().BeEmpty();
        rig.Records.Should().BeEmpty();
    }

    /// <summary>#5028, over the shipped probe: no answer to "who is the caller" is a 503 that can be sent again under the same review id;
    /// only Dataverse's refusal of the person is the single 403. Neither reads a right or writes anything.</summary>
    [Theory]
    [InlineData("429", false)]
    [InlineData("503", false)]
    [InlineData("throws", false)]
    [InlineData("exchange", false)]
    [InlineData("200", false)]
    [InlineData("401", false)]
    [InlineData("403", true)]
    [InlineData("404", true)]
    public async Task I5028_OnTheWire_OnlyAnAnswerAboutTheCallerIsUnresolved(string who, bool answered)
    {
        var probe = new WireCountingProbe(Caller) { WhoWire = who };
        var rig = new Rig { ProbeOverride = probe };
        var review = PathBReview();

        var result = await rig.CommitAsync(review);

        result.Status.Should().Be(answered ? DecisionCommitStatus.CallerUnresolved : DecisionCommitStatus.Unavailable);
        StatusOf(result).Should().Be(answered ? StatusCodes.Status403Forbidden : StatusCodes.Status503ServiceUnavailable);
        result.ReasonCode.Should().Be(answered ? null : DecisionCommitReasons.AccessNotChecked);
        probe.RightsQuestions.Should().Be(0);
        rig.Writes.Should().BeEmpty();
        rig.Records.Should().BeEmpty();

        probe.WhoWire = null;
        (await rig.CommitAsync(review)).Status.Should().Be(DecisionCommitStatus.Recorded, "the review id is free again");
        rig.Records.Should().ContainSingle();
    }

    /// <summary>The shipped probe with its wire steps answered in memory and counted; every record is granted.</summary>
    private sealed class WireCountingProbe : CallerRecordAccessProbe
    {
        private readonly Guid _caller;
        private int _whoAmIs;
        private int _rightsAsked;
        private int _callerQuestions;
        private int _rightsQuestions;

        public WireCountingProbe(Guid caller)
            : base(
                new HttpClient(),
                new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["AzureAd:TenantId"] = "00000000-0000-0000-0000-0000000000aa",
                    ["AzureAd:ClientId"] = "00000000-0000-0000-0000-0000000000bb",
                    ["Dataverse:ServiceUrl"] = "https://test.crm.dynamics.com",
                }).Build(),
                NullLogger<CallerRecordAccessProbe>.Instance,
                new OrderedCredentialClientProvider(
                    Options.Create(new CredentialSelectionOptions { Order = new List<string> { "ManagedIdentityFederated" } }),
                    new ConfigurationBuilder().Build(),
                    NullLogger<OrderedCredentialClientProvider>.Instance))
        {
            _caller = caller;
        }

        /// <summary>#5004: how the rights question is answered: null (granted), an HTTP status, "throws", or "exchange" (the token exchange fails).</summary>
        /// <remarks>"exchange" fails after the first one: the commit resolves who the caller is before it asks any right.</remarks>
        public string? Wire { get; init; }

        /// <summary>#5028: how "who is the caller" is answered: null (the caller), an HTTP status (200 without an id), "throws", or
        /// "exchange" (every token exchange fails).</summary>
        public string? WhoWire { get; set; }

        private int _exchanges;

        public int WhoAmIs => Volatile.Read(ref _whoAmIs);

        public int RightsAsked => Volatile.Read(ref _rightsAsked);

        /// <summary>How many times the commit asked the probe anything that needs the caller's identity.</summary>
        public int CallerQuestions => Volatile.Read(ref _callerQuestions);

        public int RightsQuestions => Volatile.Read(ref _rightsQuestions);

        public ConcurrentBag<Guid> PrincipalsAskedAbout { get; } = new();

        public override Task<Guid?> GetCallerSystemUserIdAsync(string? callerBearerToken, CancellationToken ct = default)
        {
            Interlocked.Increment(ref _callerQuestions);
            return base.GetCallerSystemUserIdAsync(callerBearerToken, ct);
        }

        public override Task<CallerIdentityAnswer> GetCallerIdentityAsync(string? callerBearerToken, CancellationToken ct = default)
        {
            Interlocked.Increment(ref _callerQuestions);
            return base.GetCallerIdentityAsync(callerBearerToken, ct);
        }

        public override Task<AccessRights> GetCallerRightsAsync(string? callerBearerToken, string entitySet, Guid recordId, CancellationToken ct = default)
        {
            Interlocked.Increment(ref _callerQuestions);
            Interlocked.Increment(ref _rightsQuestions);
            return base.GetCallerRightsAsync(callerBearerToken, entitySet, recordId, ct);
        }

        /// <summary>FR-51 and the executors ask this form (an unknown
        /// answer is kept apart, so it is never remembered). Counted like <see cref="GetCallerRightsAsync"/>: one per record.</summary>
        public override Task<AccessRights?> GetCallerRightsForAuthorizationGateOrUnknownAsync(
            string? callerBearerToken, string entitySet, Guid recordId, CancellationToken ct = default)
        {
            Interlocked.Increment(ref _callerQuestions);
            Interlocked.Increment(ref _rightsQuestions);
            return base.GetCallerRightsForAuthorizationGateOrUnknownAsync(callerBearerToken, entitySet, recordId, ct);
        }

        protected override Task<string?> ExchangeForDataverseTokenAsync(string callerBearerToken, string context, CancellationToken ct) =>
            Task.FromResult(WhoWire == "exchange" || Wire == "exchange" && Interlocked.Increment(ref _exchanges) > 1 ? null : $"{callerBearerToken}-dv");

        protected override Task DelayAsync(TimeSpan delay, CancellationToken ct) => Task.CompletedTask;

        protected override Task<(HttpStatusCode Status, string Body)> SendWhoAmIRequestAsync(string dataverseToken, CancellationToken ct)
        {
            Interlocked.Increment(ref _whoAmIs);
            if (WhoWire == "throws")
                throw new HttpRequestException("no answer");
            if (int.TryParse(WhoWire, out var status))
                return Task.FromResult(((HttpStatusCode)status, "{}"));
            return Task.FromResult((HttpStatusCode.OK, JsonSerializer.Serialize(new { UserId = _caller.ToString("D") })));
        }

        protected override Task<(HttpStatusCode Status, string Body)> SendPrincipalAccessRequestAsync(
            string url, string dataverseToken, CancellationToken ct)
        {
            Interlocked.Increment(ref _rightsAsked);
            PrincipalsAskedAbout.Add(Guid.Parse(url[(url.IndexOf("systemusers(", StringComparison.Ordinal) + "systemusers(".Length)..][..36]));
            if (Wire == "throws")
                throw new HttpRequestException("no answer");
            if (int.TryParse(Wire, out var status))
                return Task.FromResult(((HttpStatusCode)status, "{}"));
            return Task.FromResult((HttpStatusCode.OK,
                "{\"AccessRights\":\"ReadAccess, WriteAccess, AppendAccess, AppendToAccess, CreateAccess, DeleteAccess, ShareAccess, AssignAccess\"}"));
        }
    }
}
