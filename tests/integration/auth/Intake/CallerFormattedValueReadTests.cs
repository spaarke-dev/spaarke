using System.Collections.Concurrent;
using System.Net;
using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Signals;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.Auth.Intake;

/// <summary>
/// spaarke-intake-pipeline-r1 task 025: the claimer's display name on a Work Item comes from the CALLER's own read with Dataverse's
/// formatted-value annotation. These tests run the REAL <see cref="DataverseUserClient"/> over a recording wire
/// (<see cref="RealCallerClientRig"/>) and prove the preference reaches Dataverse on that read only, with the caller's own token,
/// also through the two production decorators a request can put in front of the client (<see cref="CallerMetadataReadMemo"/> and
/// the decision commit's caller-client view). Without the preference Dataverse returns no display text and every "other" claim
/// would show no name.
/// </summary>
public sealed class CallerFormattedValueReadTests
{
    private const string Path = "sprk_servicerequests?$select=sprk_servicerequestid,_sprk_assignedtointernal_value";
    private const string FormattedValuePreference = "odata.include-annotations=\"OData.Community.Display.V1.FormattedValue\"";

    private readonly RealCallerClientRig _rig = RealCallerClientRig.Create();
    private readonly RecordingWire _wire = new();

    /// <summary>The caller's Dataverse wire: records each GET's Prefer values and Authorization header, answers an empty page.</summary>
    private sealed class RecordingWire : HttpMessageHandler
    {
        public ConcurrentQueue<(string Path, string[] Prefer, string? Authorization)> Gets { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var original = request.RequestUri!.OriginalString;
            var path = original[(original.IndexOf("/api/data/v9.2/", StringComparison.Ordinal) + "/api/data/v9.2/".Length)..];
            var prefer = request.Headers.TryGetValues("Prefer", out var values) ? values.ToArray() : [];
            Gets.Enqueue((path, prefer, request.Headers.Authorization?.ToString()));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"value\":[]}") });
        }
    }

    private static DefaultHttpContext AmbientRequest()
    {
        var http = RealCallerClientRig.Request();
        http.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("oid", "c0430000-0000-4000-8000-00000000a025")], "test"));
        new HttpContextAccessor().HttpContext = http;
        return http;
    }

    [Fact]
    public async Task GetWithFormattedValuesAsync_OnTheRealClient_SendsTheFormattedValuePreference_WithTheCallersToken()
    {
        AmbientRequest();

        (await _rig.NewClient(_wire).GetWithFormattedValuesAsync(Path, default)).IsSuccess.Should().BeTrue();

        var sent = _wire.Gets.Should().ContainSingle().Subject;
        sent.Path.Should().Be(Path);
        sent.Prefer.Should().ContainSingle().Which.Should().Be(FormattedValuePreference);
        sent.Authorization.Should().Be("Bearer " + RealCallerClientRig.DataverseTokenFor(), "it is the caller's own read, never app-only");
    }

    [Fact]
    public async Task GetAsync_OnTheRealClient_SendsNoPreference()
    {
        AmbientRequest();

        (await _rig.NewClient(_wire).GetAsync(Path, default)).IsSuccess.Should().BeTrue();

        _wire.Gets.Should().ContainSingle().Which.Prefer.Should().BeEmpty("only the display-text read asks for annotations");
    }

    [Fact]
    public async Task GetWithFormattedValuesAsync_ThroughTheMetadataMemo_StillSendsThePreference()
    {
        var scope = CallerMetadataReadMemo.RequestScope.Of(AmbientRequest());

        await CallerMetadataReadMemo.For(_rig.NewClient(_wire), scope).GetWithFormattedValuesAsync(Path, default);

        _wire.Gets.Should().ContainSingle().Which.Prefer.Should().Equal(FormattedValuePreference);
    }

    [Fact]
    public async Task GetWithFormattedValuesAsync_ThroughTheDecisionCommitsCallerClient_StillSendsThePreference()
    {
        var http = AmbientRequest();
        using var window = DecisionAccessWindow.Open(http, Guid.Parse("c0430000-0000-4000-8000-00000000a025"));
        var client = window.CallerClient(_rig.NewClient(_wire));
        client.Should().BeOfType<DecisionAccessWindowCallerClient>();

        await client.GetWithFormattedValuesAsync(Path, default);
        await client.GetWithFormattedValuesAsync(Path, default);

        _wire.Gets.Should().HaveCount(2, "a data read is never answered from the window's kept access answers")
            .And.OnlyContain(g => g.Prefer.Length == 1 && g.Prefer[0] == FormattedValuePreference);
    }
}
