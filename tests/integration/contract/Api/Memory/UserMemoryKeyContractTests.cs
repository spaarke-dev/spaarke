using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Sprk.Bff.Api.Models.Ai.Chat;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Ai.Handlers;
using Sprk.Bff.Api.Tests.Integration.Seam.Ai.Memory;
using Xunit;
using PinAuthHost = Sprk.Bff.Api.Tests.Api.Memory.MemoryRecordAndPinAuthorizationContractTests.PinAuthHost;

namespace Sprk.Bff.Api.Tests.Api.Memory;

/// <summary>
/// A fact about the user has one key, the caller's systemuserid: the <c>memory.write</c> tool stores under it, and the recall and the
/// real <c>/api/memory/user</c> routes find, delete and erase the same item. The Dataverse lookup is the substituted boundary.
/// </summary>
public sealed class UserMemoryKeyContractTests : IAsyncLifetime
{
    private const string Route = "/api/memory/user";
    private const string Oid = PinAuthzTestAuthHandler.CallerOid;
    private static readonly Guid SystemUser = Guid.Parse("5d2c7f10-0000-4000-8000-000000000166");

    private PinAuthHost _host = null!;

    public async Task InitializeAsync()
    {
        _host = await PinAuthHost.StartAsync();
        Resolve(SystemUser);
    }

    public async Task DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public async Task WhatTheToolStores_IsRecalledListedAndDeleted()
    {
        (await WriteAsync("Citation style")).Success.Should().BeTrue();

        var caller = await new CallerSystemUserResolver(_host.Identities.Object, NullLogger<CallerSystemUserResolver>.Instance)
            .ResolveAsync(new ClaimsPrincipal(new ClaimsIdentity([new Claim("oid", Oid)], "test")), default);
        (await _host.Items.ToUserPromptFragmentAsync(caller.SystemUserId!)).Should().Contain("Citation style");
        var id = (await ListAsync()).Should().ContainSingle().Subject;

        (await SendAsync(HttpMethod.Delete, $"{Route}/{id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await ListAsync()).Should().BeEmpty();
        _host.Items.All.Should().BeEmpty();
    }

    [Fact]
    public async Task Erase_RemovesTheItemsAndThePinsOfTheCaller_AndNobodyElses()
    {
        await WriteAsync("Citation style");
        await WriteAsync("Working language");
        _host.SeedPin(Oid);
        _host.SeedPin(Oid);
        var othersPin = _host.SeedPin("someone-else-oid");

        (await SendAsync(HttpMethod.Delete, Route)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        _host.Items.All.Should().BeEmpty();
        _host.Store.Keys.Should().Equal(othersPin);
    }

    [Theory]
    [InlineData(false, HttpStatusCode.Forbidden)]
    [InlineData(true, HttpStatusCode.ServiceUnavailable)]
    public async Task WithoutTheKey_NothingIsReadOrWritten_AndTheCallerIsTold(bool noAnswer, HttpStatusCode expected)
    {
        await WriteAsync("Citation style");
        var pin = _host.SeedPin(Oid);
        if (noAnswer)
        {
            _host.Identities.Setup(i => i.ResolveSystemUserIdAsync(Oid, It.IsAny<CancellationToken>()))
                .ThrowsAsync(new HttpRequestException("no answer"));
        }
        else
        {
            Resolve(null);
        }

        (await WriteAsync("Working language")).ErrorMessage.Should().Be(MemoryWriteHandler.UserNotResolvedDetail);
        foreach (var (method, route, body) in new (HttpMethod, string, object?)[]
                 {
                     (HttpMethod.Get, Route, null),
                     (HttpMethod.Post, $"{Route}/seed", new { key = "Role", value = "Paralegal" }),
                     (HttpMethod.Delete, $"{Route}/{_host.Items.All.Single().Id}", null),
                     (HttpMethod.Delete, Route, null),
                 })
        {
            var response = await SendAsync(method, route, body);

            response.StatusCode.Should().Be(expected, $"{method} {route}");
            (await response.Content.ReadAsStringAsync()).Should().NotContain("Citation style");
        }

        _host.Items.All.Should().ContainSingle().Which.Fact.Key.Should().Be("Citation style");
        _host.Store.Keys.Should().Equal(pin);
    }

    private void Resolve(Guid? systemUser) =>
        _host.Identities.Setup(i => i.ResolveSystemUserIdAsync(Oid, It.IsAny<CancellationToken>())).ReturnsAsync(systemUser);

    private Task<ToolResult> WriteAsync(string key) =>
        new MemoryWriteHandler(
            _host.Items, new HostedSessions(null, false), new FixedRights(null), FixedRights.Request(), _host.Identities.Object,
            SavedTexts.AllPass.Check, TimeProvider.System, NullLogger<MemoryWriteHandler>.Instance)
        .ExecuteChatAsync(
            new ChatInvocationContext
            {
                ChatSessionId = Guid.NewGuid(),
                TenantId = PinAuthzTestAuthHandler.TenantId,
                UserId = Oid,
                ToolArgumentsJson = JsonSerializer.Serialize(new { scope = "user", factType = "keyFact", key, value = "as stated" }),
            },
            new AnalysisTool { Id = Guid.NewGuid(), Name = "memory.write", HandlerClass = nameof(MemoryWriteHandler) },
            CancellationToken.None);

    private async Task<IReadOnlyList<string>> ListAsync()
    {
        var response = await SendAsync(HttpMethod.Get, Route);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return JsonNode.Parse(await response.Content.ReadAsStringAsync())!["items"]!.AsArray().Select(i => i!["id"]!.GetValue<string>()).ToList();
    }

    private Task<HttpResponseMessage> SendAsync(HttpMethod method, string route, object? body = null)
    {
        var request = new HttpRequestMessage(method, route);
        request.Headers.Add(PinAuthzTestAuthHandler.CallerHeader, "1");
        request.Content = body is null ? null : JsonContent.Create(body);
        return _host.SendAsync(request);
    }
}
