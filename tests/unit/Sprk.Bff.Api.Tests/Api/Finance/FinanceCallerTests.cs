using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Sprk.Bff.Api.Api.Finance;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Xunit;
using FinAuth = Sprk.Bff.Api.Tests.Api.Finance.FinanceEndpointsAuthorizationContractTests;

namespace Sprk.Bff.Api.Tests.Api.Finance;

/// <summary>#5028: what every billing route answers when it has no known caller. The routes' own tests show that each one uses it before any read.</summary>
public class FinanceCallerTests
{
    [Theory]
    [InlineData("not answered")]
    [InlineData("the probe throws")]
    [InlineData("a time-out of our own")]
    [InlineData("no probe")]
    public async Task WithoutAnAnswer_Is503_WithTheRoutesCode_AndAskingAgainIsAllItSays(string how)
    {
        var probe = how == "no probe" ? null : new FinAuth.RecordingPrivilegeProbe
        {
            CallerSystemUserId = Guid.NewGuid(),
            IdentityNotAnswered = how == "not answered",
            ThrowOnEveryCall = how switch
            {
                "the probe throws" => new InvalidOperationException("boom"),
                "a time-out of our own" => new TaskCanceledException(),
                _ => null,
            },
        };

        var (id, refusal) = await IdentifyAsync(probe, CancellationToken.None);

        id.Should().Be(Guid.Empty);
        var body = await BodyOf(refusal!);
        body["status"]!.GetValue<int>().Should().Be(503);
        body["errorCode"]!.GetValue<string>().Should().Be("not.answered");
        body["detail"]!.GetValue<string>().Should().Be("Your user could not be checked right now, so this request did nothing. Try again.");
    }

    [Fact]
    public async Task ThePersonIsUnknown_Is403_WithTheRoutesCodeAndSentence()
    {
        var (id, refusal) = await IdentifyAsync(new FinAuth.RecordingPrivilegeProbe { CallerSystemUserId = null }, CancellationToken.None);

        id.Should().Be(Guid.Empty);
        var body = await BodyOf(refusal!);
        body["status"]!.GetValue<int>().Should().Be(403);
        body["reasonCode"]!.GetValue<string>().Should().Be("no.user");
        body["detail"]!.GetValue<string>().Should().Be("No user.");
    }

    [Fact]
    public async Task AKnownCaller_IsTheirOwnId_WithNoRefusal()
    {
        var me = Guid.NewGuid();
        (await IdentifyAsync(new FinAuth.RecordingPrivilegeProbe { CallerSystemUserId = me }, CancellationToken.None)).Should().Be((me, (IResult?)null));
    }

    [Fact]
    public async Task TheCallersOwnCancellation_IsNotTurnedIntoAnAnswer()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var probe = new FinAuth.RecordingPrivilegeProbe { ThrowOnEveryCall = new OperationCanceledException(cts.Token) };

        await FluentActions.Awaiting(() => IdentifyAsync(probe, cts.Token)).Should().ThrowAsync<OperationCanceledException>();
    }

    private static Task<(Guid SystemUserId, IResult? Refusal)> IdentifyAsync(CallerRecordAccessProbe? probe, CancellationToken ct)
    {
        var services = new ServiceCollection().AddLogging();
        if (probe is not null)
        {
            services.AddSingleton(probe);
        }

        var http = new DefaultHttpContext { RequestServices = services.BuildServiceProvider() };
        http.Request.Headers.Authorization = "Bearer caller";
        return FinanceCaller.IdentifyAsync(http, "no.user", "No user.", "not.answered", ct);
    }

    private static async Task<JsonNode> BodyOf(IResult result)
    {
        var http = new DefaultHttpContext { RequestServices = new ServiceCollection().AddLogging().BuildServiceProvider() };
        http.Response.Body = new MemoryStream();
        await result.ExecuteAsync(http);
        http.Response.Body.Position = 0;
        return (await JsonNode.ParseAsync(http.Response.Body))!;
    }
}
