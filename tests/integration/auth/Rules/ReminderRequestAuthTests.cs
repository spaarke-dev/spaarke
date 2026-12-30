using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Rules;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Services.Rules.Provenance;
using Sprk.Bff.Api.Services.Rules.Store;
using Sprk.Bff.Api.Services.Rules.Sweeps.Reminder;
using Sprk.Bff.Api.Tests.Api.Events;
using Sprk.Bff.Api.Tests.Services.Rules.Sweeps.Miss;
using Sprk.Bff.Api.Tests.Services.Rules.Sweeps.Reminder;
using Xunit;

namespace Sprk.Bff.Api.Tests.Auth.Rules;

/// <summary>
/// spaarke-rules-engine-r1 #4473: <c>PUT /api/rules/tasks/{taskId}/reminders/{offset}/snooze|suppress|override</c> over the real
/// <see cref="RulesEndpoints.MapRulesEndpoints"/>, the real filters and the real <see cref="ReminderRequestService"/> over the in-memory reminder
/// table (<see cref="ReminderWorld"/>), so "nothing was written" is a count. Snooze needs the caller's Read on the Task (owner ruling
/// 2026-12-23), suppress and override their Write. What each request then does: ReminderRequestTests.
/// </summary>
public sealed class ReminderRequestAuthTests : IAsyncLifetime
{
    private static readonly DateOnly Due = new(2027, 3, 11);
    private static readonly DateTimeOffset Now = new(2027, 3, 4, 17, 0, 0, TimeSpan.Zero);
    private const string Until = "2027-03-06T12:00:00-05:00";

    private readonly ReminderWorld _world = new();
    private readonly RightsProbe _probe = new();
    private Entity _task = null!;
    private WebApplication _app = null!;
    private HttpClient _client = null!;

    /// <summary>Who the caller is: internal, flagged external, a contact (no systemuser) or a lookup that faults.</summary>
    private string Caller { get; set; } = "internal";

    public async Task InitializeAsync()
    {
        _task = _world.AddTask(Due);
        var callers = new Mock<ICallerSystemUserResolver>(MockBehavior.Strict);
        callers.Setup(c => c.ResolveAsync(It.IsAny<ClaimsPrincipal?>(), It.IsAny<CancellationToken>()))
            .Returns(() => Caller switch
            {
                "contact" => Task.FromResult(CallerSystemUserResolution.Unresolved("no-matching-systemuser")),
                "fault" => Task.FromException<CallerSystemUserResolution>(new TaskCanceledException("the lookup timed out")),
                _ => Task.FromResult(CallerSystemUserResolution.Resolved(MissWorld.UserP.ToString("D"))),
            });
        var identities = new Mock<ISystemUserIdentityResolver>(MockBehavior.Strict);
        identities.Setup(i => i.IsExternalAsync(MissWorld.UserP, It.IsAny<CancellationToken>())).ReturnsAsync(() => Caller == "external");

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.Logging.ClearProviders();
        builder.Services
            .AddAuthentication(o =>
            {
                o.DefaultAuthenticateScheme = EventsAuthzTestAuthHandler.SchemeName;
                o.DefaultChallengeScheme = EventsAuthzTestAuthHandler.SchemeName;
            })
            .AddScheme<AuthenticationSchemeOptions, EventsAuthzTestAuthHandler>(EventsAuthzTestAuthHandler.SchemeName, _ => { });
        builder.Services.AddAuthorization();
        builder.Services.AddSingleton<CallerRecordAccessProbe>(_probe);
        builder.Services.AddSingleton(callers.Object);
        builder.Services.AddSingleton(identities.Object);
        // The aggregator maps every Rules area; the other areas' handlers only need their parameters to be services (never built here).
        builder.Services.AddScoped<ReleaseImporter>(_ => throw new NotSupportedException("not under test"));
        builder.Services.AddScoped<RuleStore>(_ => throw new NotSupportedException("not under test"));
        builder.Services.AddScoped<ReleaseRulesReader>(_ => throw new NotSupportedException("not under test"));
        builder.Services.AddScoped<ProvenanceService>(_ => throw new NotSupportedException("not under test"));
        builder.Services.AddScoped<ReportByVersionService>(_ => throw new NotSupportedException("not under test"));
        builder.Services.AddScoped(_ => _world.Services(new FakeTimeProvider(Now)).GetRequiredService<ReminderRequestService>());
        builder.WebHost.UseTestServer();
        _app = builder.Build();
        _app.UseRouting();
        _app.UseAuthentication();
        _app.UseAuthorization();
        _app.MapRulesEndpoints();
        await _app.StartAsync();
        _client = _app.GetTestClient();
    }

    public async Task DisposeAsync()
    {
        _client?.Dispose();
        if (_app is not null)
            await _app.DisposeAsync();
    }

    private async Task<HttpResponseMessage> PutAsync(string verb, Guid? task = null, string? body = null, bool anonymous = false)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, $"/api/rules/tasks/{task ?? _task.Id}/reminders/P7D/{verb}")
        {
            Content = new StringContent(body ?? (verb == "snooze" ? $"{{\"until\":\"{Until}\"}}" : "{}"), Encoding.UTF8, "application/json"),
        };
        if (!anonymous)
            request.Headers.Add(EventsAuthzTestAuthHandler.CallerHeader, "1");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "caller-token");
        return await _client.SendAsync(request);
    }

    private void NothingHappened()
    {
        _world.Rows.Should().BeEmpty("nothing was written");
        _world.RowReads.Should().Be(0, "nothing was read behind the gate");
    }

    [Theory(DisplayName = "4473 401: an anonymous caller is refused on every route, and nothing is asked or read")]
    [InlineData("snooze")]
    [InlineData("suppress")]
    [InlineData("override")]
    public async Task Anonymous_Is401(string verb)
    {
        _probe.Rights[_task.Id] = AccessRights.Read | AccessRights.Write;
        (await PutAsync(verb, anonymous: true)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        _probe.Asked.Should().BeEmpty();
        NothingHappened();
    }

    [Theory(DisplayName = "4473 403: an external user, a contact and a caller who cannot be resolved are refused, whatever their rights on the Task")]
    [InlineData("snooze", "external")]
    [InlineData("snooze", "contact")]
    [InlineData("snooze", "fault")]
    [InlineData("suppress", "external")]
    [InlineData("suppress", "contact")]
    [InlineData("suppress", "fault")]
    [InlineData("override", "external")]
    [InlineData("override", "contact")]
    [InlineData("override", "fault")]
    public async Task NotAnInternalUser_Is403(string verb, string caller)
    {
        _probe.Rights[_task.Id] = AccessRights.Read | AccessRights.Write;
        Caller = caller;
        (await PutAsync(verb)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        NothingHappened();
    }

    [Theory(DisplayName = "4473 404: a Task the caller cannot read, an absent one and a failed access check get one answer")]
    [InlineData("snooze")]
    [InlineData("suppress")]
    [InlineData("override")]
    public async Task NoRead_IsTheUniform404(string verb)
    {
        var bodies = new List<string>();
        foreach (var why in new[] { "unreadable", "absent", "fault" })
        {
            _probe.Faults = why == "fault";
            var response = await PutAsync(verb, why == "absent" ? Guid.NewGuid() : null);
            response.StatusCode.Should().Be(HttpStatusCode.NotFound, why);
            var problem = JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
            foreach (var perRequest in new[] { "traceId", "correlationId", "instance" })
                problem.Remove(perRequest);
            bodies.Add(problem.ToJsonString());
        }

        bodies.Distinct().Should().ContainSingle();
        NothingHappened();
    }

    [Fact(DisplayName = "4473 (owner ruling): Read on the Task is enough to snooze your own reminder")]
    public async Task Read_MaySnooze()
    {
        _probe.Rights[_task.Id] = AccessRights.Read;
        var response = await PutAsync("snooze");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        body["kind"]!.GetValue<string>().Should().Be("snooze");
        body["dueDate"]!.GetValue<string>().Should().Be("2027-03-11");
        _world.Rows.Should().ContainSingle().Which.GetAttributeValue<string>(ReminderStore.RecipientKeyColumn).Should().Be(MissWorld.UserP.ToString("D"));
        _probe.Asked.Should().OnlyContain(a => a.Set == "sprk_events" && a.Id == _task.Id);
    }

    [Theory(DisplayName = "4473 403: Read without Write may not suppress or override; Write may")]
    [InlineData("suppress")]
    [InlineData("override")]
    public async Task ReadOnly_MayNotChangeTheTasksReminders(string verb)
    {
        _probe.Rights[_task.Id] = AccessRights.Read;
        (await PutAsync(verb)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        NothingHappened();

        _probe.Rights[_task.Id] = AccessRights.Read | AccessRights.Write;
        (await PutAsync(verb)).StatusCode.Should().Be(HttpStatusCode.OK);
        _world.Rows.Should().ContainSingle();
    }

    [Fact(DisplayName = "4473: the person comes from the caller's token; one named in the body or the query is ignored")]
    public async Task ThePerson_IsTheCaller()
    {
        _probe.Rights[_task.Id] = AccessRights.Read;
        var other = MissWorld.UserB;
        var response = await PutAsync("snooze",
            body: $"{{\"until\":\"{Until}\",\"person\":\"{other}\",\"recipientKey\":\"{other}\",\"systemUserId\":\"{other}\",\"createdByPerson\":\"{other}\"}}");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var row = _world.Rows.Should().ContainSingle().Subject;
        row.GetAttributeValue<string>(ReminderStore.RecipientKeyColumn).Should().Be(MissWorld.UserP.ToString("D"));
        row.GetAttributeValue<EntityReference>("sprk_createdbyperson").Id.Should().Be(MissWorld.UserP);
    }

    [Fact(DisplayName = "4473: a refusal is ProblemDetails with a stable errorCode; an empty body is a 400, not a fault")]
    public async Task ARefusal_IsProblemDetails()
    {
        _probe.Rights[_task.Id] = AccessRights.Read | AccessRights.Write;
        foreach (var body in new[] { "", "{}" })
        {
            var response = await PutAsync("snooze", body: body);
            response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
            JsonNode.Parse(await response.Content.ReadAsStringAsync())!["errorCode"]!.GetValue<string>().Should().Be("rules.reminder.invalid_request");
        }

        _world.Enabled = false;
        (await PutAsync("suppress")).StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        _world.Rows.Should().BeEmpty();
    }

    /// <summary>The caller's own rights per record; a record not in the table is no access, as an absent one is.</summary>
    private sealed class RightsProbe()
        : CallerRecordAccessProbe(new HttpClient(), new ConfigurationBuilder().Build(), NullLogger<CallerRecordAccessProbe>.Instance)
    {
        public Dictionary<Guid, AccessRights> Rights { get; } = [];

        public List<(string Set, Guid Id)> Asked { get; } = [];

        public bool Faults { get; set; }

        public override Task<AccessRights> GetCallerRightsAsync(string? callerBearerToken, string entitySet, Guid recordId, CancellationToken ct = default)
        {
            Asked.Add((entitySet, recordId));
            return Faults
                ? Task.FromException<AccessRights>(new TimeoutException("Simulated probe fault"))
                : Task.FromResult(Rights.GetValueOrDefault(recordId, AccessRights.None));
        }
    }
}
