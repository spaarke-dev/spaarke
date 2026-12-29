using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Sprk.Bff.Api.Tests.Api.Platform;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.Contract.Api.Onboarding;

/// <summary>
/// The rate of the two answer routes (data-onboarding task 034, ruling U4), on the module's real limiter: 60 calls a minute for both
/// together and 4 at once, per application id, for the import application's own token. Every other caller has the policy it had.
/// </summary>
/// <remarks>A window starts with a partition's first call and each test has a host of its own, so back-to-back calls are in one window.</remarks>
public sealed class AnswerRoutesRateLimitContractTests
{
    private const int CallsPerMinute = 60;
    private const int CallsAtOnce = 4;
    private const int OtherCallersPerMinute = 10;
    private const int OtherCallersWaiting = 2;

    [Fact]
    public async Task TheImportApplication_AsksBothRoutesSixtyTimes_TheNextCallIsRefusedOnEachWithRetryAfter()
    {
        await using var host = await new PersonAnswersWorld().StartAsync(withRatePolicies: true);
        // One application under two object ids: the count is the application's.
        var clients = new[] { Client(host, oid: Guid.NewGuid()), Client(host, oid: Guid.NewGuid()) };

        var statuses = new List<HttpStatusCode>();
        for (var call = 0; call < CallsPerMinute; call++)
        {
            using var response = await AskAsync(host, clients[call / 2 % 2], persons: call % 2 == 0);
            statuses.Add(response.StatusCode);
        }

        statuses.Should().NotContain(HttpStatusCode.TooManyRequests);
        foreach (var persons in new[] { true, false })
        {
            using var refused = await AskAsync(host, clients[0], persons);
            refused.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
            refused.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
            refused.Headers.RetryAfter!.Delta.Should().BePositive().And.BeLessThanOrEqualTo(TimeSpan.FromMinutes(1));
        }
    }

    [Fact]
    public async Task TheImportApplication_IsRefused_AnotherApplicationAndAPersonAreNot()
    {
        await using var host = await new PersonAnswersWorld().StartAsync(withRatePolicies: true);
        var import = Client(host);
        for (var call = 0; call < CallsPerMinute; call++)
        {
            (await AskAsync(host, import, persons: true)).Dispose();
        }

        using var refused = await AskAsync(host, import, persons: false);
        using var other = await AskAsync(host, Client(host, application: "another-app-id"), persons: false);
        // The same application id and object id in a token that acts for a person.
        var person = host.Owner.Client(roles: null, scope: "user_impersonation", idtyp: null);
        using var asked = await AskAsync(host, person, persons: false);

        refused.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        other.StatusCode.Should().NotBe(HttpStatusCode.TooManyRequests);
        asked.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Theory]
    [InlineData(null, null, "app", null, null)] // no role
    [InlineData("Another.Role", null, "app", null, null)]
    [InlineData("Onboarding.OwnerAnswers", "user_impersonation", null, null, null)] // acts for a person
    [InlineData("Onboarding.OwnerAnswers", null, "app", "api://another-api", null)]
    [InlineData("Onboarding.OwnerAnswers", null, "app", null, "another-tenant")]
    public async Task ACallerThatIsNotTheImportApplication_HasThePolicyItHad(
        string? roles, string? scope, string? idtyp, string? audience, string? tenant)
    {
        await using var host = await new PersonAnswersWorld().StartAsync(withRatePolicies: true);
        var caller = host.Owner.Client(roles, scope, idtyp, audience, tenant);

        await IsHeldToTheCallersPolicyAsync(ct => AskAsync(host, caller, persons: true, ct));
    }

    [Fact]
    public async Task TheImportApplication_OnAnotherRouteOfThePolicy_HasThePolicyOfEveryCaller()
    {
        await using var host = await new PersonAnswersWorld().StartAsync(withRatePolicies: true);
        var import = Client(host);

        await IsHeldToTheCallersPolicyAsync(ct => import.GetAsync(PersonAnswersWorld.OtherRoute, ct));
    }

    [Fact]
    public async Task TheImportApplication_AsksFiveTimesAtOnce_OneCallIsRefusedAndTheOthersAreAnswered()
    {
        await using var host = await new PersonAnswersWorld().StartAsync(withRatePolicies: true);
        var import = Client(host);
        var release = new TaskCompletionSource();
        var calls = Enumerable.Range(0, CallsAtOnce + 1)
            .Select(call => import.PostAsync(PathOf(persons: call % 2 == 0), new HeldBody(release.Task)))
            .ToList();

        var first = await Task.WhenAny(calls);
        using var refused = await first;
        refused.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        calls.Where(call => call != first).Should().OnlyContain(call => !call.IsCompleted);

        release.SetResult();
        var others = await Task.WhenAll(calls.Where(call => call != first));
        using var next = await AskAsync(host, import, persons: true);

        others.Append(next).Should().OnlyContain(response => response.StatusCode != HttpStatusCode.TooManyRequests);
    }

    /// <summary>Ten calls a minute, two more wait for the next minute, and the one after those is refused.</summary>
    private static async Task IsHeldToTheCallersPolicyAsync(Func<CancellationToken, Task<HttpResponseMessage>> callAsync)
    {
        for (var call = 0; call < OtherCallersPerMinute; call++)
        {
            using var response = await callAsync(CancellationToken.None);
            response.StatusCode.Should().NotBe(HttpStatusCode.TooManyRequests);
        }

        using var stop = new CancellationTokenSource();
        var more = Enumerable.Range(0, OtherCallersWaiting + 1).Select(_ => callAsync(stop.Token)).ToList();
        using var refused = await await Task.WhenAny(more);
        refused.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        await stop.CancelAsync();
    }

    private static HttpClient Client(PersonAnswersHost host, string? application = null, Guid? oid = null)
    {
        var client = host.Owner.Client();
        if (application is not null) client.DefaultRequestHeaders.Add(KeylessProofFakeAuthHandler.ApplicationHeader, application);
        if (oid is not null) client.DefaultRequestHeaders.Add(KeylessProofFakeAuthHandler.ObjectIdHeader, oid.ToString());
        return client;
    }

    private static string PathOf(bool persons) =>
        string.Format(persons ? PersonAnswersWorld.Path : OwnerAnswersWorld.Path, OwnerAnswersWorld.Batch);

    private static Task<HttpResponseMessage> AskAsync(PersonAnswersHost host, HttpClient client, bool persons, CancellationToken ct = default) =>
        client.PostAsync(PathOf(persons), JsonContent.Create(persons ? PersonAnswersHost.ValidBody : OwnerAnswersHost.ValidBody), ct);

    /// <summary>A body that ends when the test says so: the call is in progress until then.</summary>
    private sealed class HeldBody(Task release) : HttpContent
    {
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            await stream.WriteAsync("{"u8.ToArray());
            await stream.FlushAsync();
            await release;
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }
}
