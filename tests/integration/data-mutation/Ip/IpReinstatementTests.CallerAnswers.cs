using System.Net;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Auth;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// The questions about the caller on the three routes that use the stage change's check (the stage change on both its branches, the reinstatement and
/// its preview): a "no" about their rights on the right is the one 403, a question without an answer is 503, and nothing is written or raised.
/// </summary>
/// <remarks>The rights question is answered by the production probe over a scripted answer of Dataverse, so what each status means is the probe's own.</remarks>
public sealed partial class IpReinstatementTests
{
    private const string Preview064 = "the preview";
    private const string Reinstatement = "the reinstatement";
    private const string RoutineMove = "a routine stage change";
    private const string CloseWithARecord = "a close with a Decision Record";

    /// <summary>The right as the route needs it: closed as lapsed for a reinstatement, Planned for a routine move (which would raise the creating Action),
    /// active for a close.</summary>
    private void ReadyForTheRoute(string route)
    {
        Renewal(5);
        if (route == RoutineMove)
            StoreRight(Draft, Planned, closedReason: null, version: 7);
        if (route == CloseWithARecord)
            StoreRight(Granted, Active, closedReason: null, version: 7);
    }

    private Task<IResult> Call(string route, IpBaseDateChange.WriteAccess? access) => route switch
    {
        Preview064 => IpStageChange.PreviewReinstatementAsync(RightId, "2026-12-01", _caller, _appOnly.Object, access, Mistakes, _log, "trace-064",
            CancellationToken.None, new FakeTimeProvider(Now), () => _gateway.Object),
        Reinstatement => IpStageChange.ReinstateAsync(RightId, JsonSerializer.SerializeToElement(Body()), _caller, _appOnly.Object, access, Mistakes, _log,
            "trace-064", CancellationToken.None, new FakeTimeProvider(Now), _writer, Confirmed, () => _gateway.Object, _bffUsers.Keys.ToHashSet()),
        RoutineMove => StageTo(new { sprk_stageid = Granted.ToString("D") }, access),
        CloseWithARecord => StageTo(new { sprk_stageid = ClosedStage.ToString("D"), sprk_closedreasonid = Abandoned.ToString("D") }, access),
        _ => throw new ArgumentOutOfRangeException(nameof(route)),
    };

    private Task<IResult> StageTo(object body, IpBaseDateChange.WriteAccess? access) =>
        IpStageChange.ApplyAsync(RightId, JsonSerializer.SerializeToElement(body), _caller, _appOnly.Object, access, _log, "trace-064",
            CancellationToken.None, new FakeTimeProvider(Now), _writer, Confirmed, () => _gateway.Object);

    /// <summary>The access the route is given: the gate's question goes to the production probe, which gets <paramref name="status"/> from Dataverse.</summary>
    private IpBaseDateChange.WriteAccess RightsAnswered(HttpStatusCode status, string? token = "caller-token")
    {
        var wire = new RightsOverTheWire(status);
        _probe.Setup(p => p.GetCallerRightsForAuthorizationGateOrUnknownAsync(It.IsAny<string?>(), "sprk_iprights", RightId, It.IsAny<CancellationToken>()))
            .Returns((string? caller, string set, Guid id, CancellationToken ct) => wire.GetCallerRightsForAuthorizationGateOrUnknownAsync(caller, set, id, ct));
        return new IpBaseDateChange.WriteAccess(_probe.Object, token);
    }

    private void NoWriteAndNoRaise()
    {
        _transactions.Should().BeEmpty();
        NoOtherWriteOrRaise();
    }

    public static TheoryData<string> TheFourRoutes => new(Preview064, Reinstatement, RoutineMove, CloseWithARecord);

    /// <summary>The control of the theory below: with the rights answered, each route does its work.</summary>
    [Theory]
    [MemberData(nameof(TheFourRoutes))]
    public async Task TheRightsAnswered_TheRouteGoesOn(string route)
    {
        ReadyForTheRoute(route);

        var result = await Call(route, RightsAnswered(HttpStatusCode.OK));

        result.Should().NotBeOfType<ProblemHttpResult>();
        (_transactions.Count + _routineWrites.Count).Should().Be(route == Preview064 ? 0 : 1);
        _confirmedRaises.Should().Be(route is Reinstatement or RoutineMove ? 1 : 0);
    }

    public static TheoryData<string, string, int, string> EachAnswerAboutTheRights
    {
        get
        {
            var data = new TheoryData<string, string, int, string>();
            foreach (var route in new[] { Preview064, Reinstatement, RoutineMove, CloseWithARecord })
            {
                data.Add(route, "404", 403, IpStageChange.RightDeniedCode);
                data.Add(route, "403", 403, IpStageChange.RightDeniedCode);
                data.Add(route, "429", 503, IpStageChange.RightUnknownCode);
                data.Add(route, "500", 503, IpStageChange.RightUnknownCode);
                data.Add(route, "503", 503, IpStageChange.RightUnknownCode);
                data.Add(route, "no token", 503, IpStageChange.RightUnknownCode);
                data.Add(route, "an exception", 503, IpStageChange.RightFaultedCode);
                data.Add(route, "nobody to ask", 503, IpStageChange.RightUnknownCode);
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(EachAnswerAboutTheRights))]
    public async Task TheRightsQuestion_ANoIsTheOne403_AndNoAnswerIs503(string route, string answer, int status, string why)
    {
        ReadyForTheRoute(route);
        IpBaseDateChange.WriteAccess? access = answer switch
        {
            "nobody to ask" => null,
            "no token" => RightsAnswered(HttpStatusCode.OK, token: null),
            "an exception" => RightsAnswered(HttpStatusCode.OK),
            _ => RightsAnswered((HttpStatusCode)int.Parse(answer, System.Globalization.CultureInfo.InvariantCulture)),
        };
        if (answer == "an exception")
        {
            _probe.Setup(p => p.GetCallerRightsForAuthorizationGateOrUnknownAsync("caller-token", "sprk_iprights", RightId, It.IsAny<CancellationToken>()))
                .ThrowsAsync(new HttpRequestException("scripted"));
        }

        var result = await Call(route, access);

        Problem(result, status, status == StatusCodes.Status403Forbidden ? RecordCreationRefusal.DeniedCode : RecordCreationRefusal.UpstreamCode);
        _log.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning && e.Message.Contains($"Access: {why} |", StringComparison.Ordinal));
        _applicationQueries.Should().BeEmpty("no record and no renewal is read for a caller who is not confirmed");
        NoWriteAndNoRaise();
    }

    [Theory]
    [InlineData(Preview064)]
    [InlineData(Reinstatement)]
    public async Task WhoTheCallerIs_Answered503_Is503_AndNothingIsWritten(string route)
    {
        ReadyForTheRoute(route);
        _caller.OnGet = path => path == "WhoAmI()" ? DataverseUserResponse.Fail(503, DataverseUserClientErrorCodes.ServiceError, "Scripted.") : null;

        var result = await Call(route, new IpBaseDateChange.WriteAccess(_probe.Object, "caller-token"));

        Problem(result, StatusCodes.Status503ServiceUnavailable, RecordCreationRefusal.UpstreamCode);
        _applicationQueries.Should().BeEmpty();
        NoWriteAndNoRaise();
    }

    /// <summary>The production probe over an answer of Dataverse from memory: the rights with a 2xx, else the status. Its waits are not waited.</summary>
    private sealed class RightsOverTheWire(HttpStatusCode status) : CallerRecordAccessProbe(
        new HttpClient(),
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["AzureAd:TenantId"] = "00000000-0000-0000-0000-0000000000aa",
            ["AzureAd:ClientId"] = "00000000-0000-0000-0000-0000000000bb",
            ["Dataverse:ServiceUrl"] = "https://test.crm.dynamics.com",
        }).Build(),
        NullLogger<CallerRecordAccessProbe>.Instance,
        // Never asked for a client: the exchange is answered below.
        new OrderedCredentialClientProvider(
            Options.Create(new CredentialSelectionOptions { Order = ["ManagedIdentityFederated"] }), new ConfigurationBuilder().Build(),
            NullLogger<OrderedCredentialClientProvider>.Instance))
    {
        protected override Task<string?> ExchangeForDataverseTokenAsync(string callerBearerToken, string context, CancellationToken ct) =>
            Task.FromResult<string?>("dataverse-token");

        protected override Task<Guid?> ResolveCallerSystemUserIdAsync(string dataverseToken, CancellationToken ct) => Task.FromResult<Guid?>(ActingUser);

        protected override Task<(HttpStatusCode Status, string Body)> SendPrincipalAccessRequestAsync(string url, string dataverseToken, CancellationToken ct) =>
            Task.FromResult((status, status == HttpStatusCode.OK ? "{\"AccessRights\":\"ReadAccess, WriteAccess, AppendAccess\"}" : "{}"));

        protected override Task DelayAsync(TimeSpan delay, CancellationToken ct) => Task.CompletedTask;
    }
}
