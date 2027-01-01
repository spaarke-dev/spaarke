using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Api.Rules;
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Events;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Services.Rules.Connectors;
using Sprk.Bff.Api.Services.Rules.Execution.Intake;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Services.Rules.Intake.ReviewQueue;
using Sprk.Bff.Api.Services.Rules.Interactive;
using Sprk.Bff.Api.Services.Rules.Store;
using Sprk.Bff.Api.Tests.Api.Events;
using Sprk.Bff.Api.Tests.Services.Rules.Connectors;
using Sprk.Bff.Api.Tests.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Tests.Services.Rules.Intake.ReviewQueue;
using Xunit;

namespace Sprk.Bff.Api.Tests.Auth.Rules;

/// <summary>
/// spaarke-rules-engine-r1 task 501 (ADR-008, ADR-003, ADR-019): the reviewer routes of <c>/api/rules/review-queue</c> over the real
/// <see cref="RulesEndpoints.MapRulesEndpoints"/>, the real filters, the real <see cref="CandidateDispositions"/> and the real module
/// registrations. The candidate store, the read check and the recorder are the intake's fakes, and the caller's rights a table behind the probe
/// seam, so "nothing was written" is a count. The labelled-example export is <see cref="ReviewQueueExportAuthTests"/>.
/// </summary>
public sealed class ReviewQueueAuthTests : IAsyncLifetime
{
    private const string Queue = "/api/rules/review-queue";
    private const string Rights = "sprk_iprights";

    private static readonly Guid Person = Guid.Parse("5b1c7a8e-2d4f-4e6a-9b3c-1f0e2d3c4b5a");
    private static readonly Guid Colleague = Guid.Parse("5b1c7a8e-2d4f-4e6a-9b3c-1f0e2d3c4b5b");

    private WebApplication? _app;
    private HttpClient _client = null!;

    private EventEndpointsAuthorizationContractTests.RecordingProbe Probe { get; } = new();

    private InMemoryCandidateStore Store { get; } = new();

    private FakeCandidateAccess Access { get; } = new();

    private FakeActionRecorder Recorder { get; } = new();

    private CandidateSourceWorld Sources { get; } = new();

    /// <summary>Who the caller is: internal, a colleague (another internal user), flagged external, a contact (no systemuser) or a lookup that faults.</summary>
    private string Caller { get; set; } = "internal";

    public Task InitializeAsync() => StartAsync(standIns: false);

    public async Task DisposeAsync()
    {
        _client?.Dispose();
        if (_app is not null)
        {
            await _app.DisposeAsync();
        }
    }

    /// <summary>More registrations of a test, made last.</summary>
    private Action<IServiceCollection>? MoreServices { get; set; }

    private async Task StartAsync(bool standIns)
    {
        await DisposeAsync();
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
        builder.Services.AddSingleton<IClaimsTransformation>(new CallerClaims(() => Caller));
        builder.Services.AddSingleton<CallerRecordAccessProbe>(Probe);
        builder.Services.AddRulesModule();
        builder.Services.AddSingleton(FeedWorld.NewCache()); // the office connectors' lists
        builder.Services.RemoveAll<Sprk.Bff.Api.Services.Rules.Evaluation.RunRecorder>(); // the closes that were not finished: none
        builder.Services.AddScoped<Sprk.Bff.Api.Services.Rules.Evaluation.RunRecorder>(
            sp => new Sprk.Bff.Api.Tests.Services.Rules.Intake.ReviewQueue.FakeCloseRecords(sp.GetService<Spaarke.Dataverse.IGenericEntityService>()));
        Sources.AddTo(builder.Services);

        if (!standIns)
        {
            builder.Services.RemoveAll<ICandidateStore>();
            builder.Services.AddSingleton<ICandidateStore>(Store);
            builder.Services.RemoveAll<ICandidateAccess>();
            builder.Services.AddSingleton<ICandidateAccess>(Access);
            builder.Services.RemoveAll<ICandidateActionRecorder>();
            builder.Services.AddSingleton<ICandidateActionRecorder>(Recorder);
        }

        var callers = new Mock<ICallerSystemUserResolver>(MockBehavior.Strict);
        callers.Setup(c => c.ResolveAsync(It.IsAny<ClaimsPrincipal?>(), It.IsAny<CancellationToken>()))
            .Returns(() => Caller switch
            {
                "contact" => Task.FromResult(CallerSystemUserResolution.Unresolved("no-matching-systemuser")),
                "fault" => Task.FromException<CallerSystemUserResolution>(new TaskCanceledException("the lookup timed out")),
                "colleague" => Task.FromResult(CallerSystemUserResolution.Resolved(Colleague.ToString("D"))),
                _ => Task.FromResult(CallerSystemUserResolution.Resolved(Person.ToString("D"))),
            });
        var identities = new Mock<ISystemUserIdentityResolver>(MockBehavior.Strict);
        identities.Setup(i => i.IsExternalAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(() => Caller == "external");
        builder.Services.RemoveAll<ICallerSystemUserResolver>();
        builder.Services.AddSingleton(callers.Object);
        builder.Services.RemoveAll<ISystemUserIdentityResolver>();
        builder.Services.AddSingleton(identities.Object);

        MoreServices?.Invoke(builder.Services);

        builder.WebHost.UseTestServer();
        _app = builder.Build();
        _app.UseRouting();
        _app.UseAuthentication();
        _app.UseAuthorization();
        _app.MapRulesEndpoints();
        await _app.StartAsync();
        _client = _app.GetTestClient();
    }

    private async Task<HttpResponseMessage> SendAsync(string method, string url, object? body = null, bool authenticated = true)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), url);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        if (authenticated)
        {
            request.Headers.Add(EventsAuthzTestAuthHandler.CallerHeader, "1");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "caller-token");
        }

        return await _client.SendAsync(request);
    }

    private static object BodyFor(string verb, string version) => verb switch
    {
        "correct" => new { officeDate = "2026-12-03", version },
        "reassign" => new { ownerId = Cand.Reviewer, version },
        _ => new { version },
    };

    /// <summary>The version a card that is opened now would give.</summary>
    private string VersionNow(Guid id) => (Store.All.SingleOrDefault(c => c.Id == id)?.Version ?? 1).ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>A disposition of the card opened just now, or of the one that gave <paramref name="version"/>.</summary>
    private Task<HttpResponseMessage> DispositionAsync(Guid id, string verb, string? version = null) =>
        SendAsync("POST", $"{Queue}/{id:D}/{verb}", BodyFor(verb, version ?? VersionNow(id)));

    private DocketCandidate Seed(
        Guid? right = null, ConfidenceBand band = ConfidenceBand.Yellow, Guid? owner = null, IReadOnlyList<ExtractedFact>? facts = null)
    {
        var candidate = Cand.Candidate(Cand.Signal(right: right, facts: facts)) with { Band = band, OwnerId = owner, Version = 1 };
        Store.Put(candidate);
        return candidate;
    }

    /// <summary>The caller's rights on the right; they also hold the Create privilege on events unless a test says otherwise.</summary>
    private void Grant(Guid right, AccessRights rights = AccessRights.Read | AccessRights.Write | AccessRights.AppendTo, bool createsEvents = true)
    {
        Probe.Grant(Rights, right, rights);
        if (createsEvents)
        {
            Probe.Hold(EventsCapability.CreateEventPrivilege);
        }
    }

    private static ExtractedFact[] TwoSourceFacts() =>
    [
        CandidateSourceWorld.EmailFact("assetNumber", "7654321"),
        CandidateSourceWorld.AttachmentFact("kindCode", "B2-SECRET"),
    ];

    private async Task<JsonElement[]> CardFactsAsync(Guid candidateId) =>
        (await JsonOf(await SendAsync("GET", $"{Queue}/{candidateId:D}"))).GetProperty("facts").EnumerateArray().ToArray();

    private async Task AssertConfirmAndCorrectRefusedAsync(Guid candidateId)
    {
        foreach (var verb in new[] { "confirm", "correct", "preview" })
        {
            var response = await DispositionAsync(candidateId, verb);

            response.StatusCode.Should().Be(HttpStatusCode.Forbidden, verb);
            (await ErrorCodeOf(response)).Should().Be("rules.review.source_withheld", verb);
        }

        NothingWritten();
    }

    private void NothingWritten()
    {
        Store.Replaces.Should().Be(0);
        Recorder.Calls.Should().Be(0);
    }

    private static async Task<JsonElement> JsonOf(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();

    private static async Task<string?> ErrorCodeOf(HttpResponseMessage response) =>
        (await JsonOf(response)).TryGetProperty("errorCode", out var code) ? code.GetString() : null;

    private static async Task<string> Normalised(HttpResponseMessage response)
    {
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
        body.Remove("correlationId");
        body.Remove("traceId");
        body.Remove("instance");
        return body.ToJsonString();
    }

    public static TheoryData<string, string> ReviewerRoutes() => new()
    {
        { "GET", "" },
        { "GET", "/{id}" },
        { "POST", "/{id}/preview" },
        { "POST", "/{id}/confirm" },
        { "POST", "/{id}/correct" },
        { "POST", "/{id}/reassign" },
        { "POST", "/{id}/dismiss" },
    };

    public static TheoryData<string> Verbs() => new() { "confirm", "correct", "reassign", "dismiss" };

    private Task<HttpResponseMessage> RouteAsync(string method, string route, Guid id, bool authenticated = true) =>
        SendAsync(method, Queue + route.Replace("{id}", id.ToString("D")), method == "POST" ? BodyFor(route[(route.LastIndexOf('/') + 1)..], VersionNow(id)) : null, authenticated);

    [Theory(DisplayName = "501 AC6: an anonymous caller is 401 on every reviewer route and nothing is read or written")]
    [MemberData(nameof(ReviewerRoutes))]
    public async Task Anonymous_Is401(string method, string route)
    {
        var candidate = Seed();

        var response = await RouteAsync(method, route, candidate.Id, authenticated: false);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        Store.Queries.Should().BeEmpty();
        Access.CallerChecks.Should().BeEmpty();
        NothingWritten();
    }

    [Theory(DisplayName = "501 AC6: a contact, an external caller or a caller lookup that faults is 403 on every reviewer route, before anything is read")]
    [MemberData(nameof(ReviewerRoutes))]
    public async Task ACallerWhoIsNotInternal_Is403(string method, string route)
    {
        var candidate = Seed();
        Grant(candidate.RightId);

        foreach (var caller in new[] { "contact", "external", "fault" })
        {
            Caller = caller;

            var response = await RouteAsync(method, route, candidate.Id);

            response.StatusCode.Should().Be(HttpStatusCode.Forbidden, caller);
        }

        Store.Queries.Should().BeEmpty();
        Access.CallerChecks.Should().BeEmpty();
        NothingWritten();
    }

    [Theory(DisplayName = "501: with no candidate store registered every reviewer route is 503 rules.candidate.unavailable, never an empty list")]
    [MemberData(nameof(ReviewerRoutes))]
    public async Task WithTheStandInStore_Is503(string method, string route)
    {
        await StartAsync(standIns: true);

        var response = await RouteAsync(method, route, Guid.NewGuid());

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await ErrorCodeOf(response)).Should().Be(GateCodes.Unavailable);
        (await response.Content.ReadAsStringAsync()).Should().NotContain("\"items\"");
    }

    [Theory(DisplayName = "501: an unreadable candidate and a missing one give the identical 404 on the card and every disposition; nothing is written")]
    [InlineData("GET", "/{id}")]
    [InlineData("POST", "/{id}/preview")]
    [InlineData("POST", "/{id}/confirm")]
    [InlineData("POST", "/{id}/correct")]
    [InlineData("POST", "/{id}/reassign")]
    [InlineData("POST", "/{id}/dismiss")]
    public async Task UnreadableAndMissing_GiveTheSame404(string method, string route)
    {
        var walled = Seed(right: Cand.OtherRight);
        Grant(Cand.OtherRight); // write rights do not open a candidate the caller cannot read
        Access.Walled.Add(Cand.OtherRight);

        var unreadable = await RouteAsync(method, route, walled.Id);
        var missing = await RouteAsync(method, route, Guid.NewGuid());
        Access.Faults = true;
        var faulted = await RouteAsync(method, route, walled.Id);

        unreadable.StatusCode.Should().Be(HttpStatusCode.NotFound);
        missing.StatusCode.Should().Be(HttpStatusCode.NotFound);
        faulted.StatusCode.Should().Be(HttpStatusCode.NotFound, "a read check that faults denies");
        var expected = await Normalised(missing);
        (await Normalised(unreadable)).Should().Be(expected);
        (await Normalised(faulted)).Should().Be(expected);
        NothingWritten();
    }

    [Theory(DisplayName = "501: a caller who reads the right but cannot write it is 403 on every disposition; nothing is written")]
    [MemberData(nameof(Verbs))]
    [InlineData("preview")]
    public async Task ReadWithoutWrite_Is403(string verb)
    {
        var candidate = Seed();
        Grant(candidate.RightId, AccessRights.Read);
        Access.ReadableUsers.Add(Cand.Reviewer);

        var response = await DispositionAsync(candidate.Id, verb);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        Probe.RightsCalls.Should().ContainSingle().Which.Should().Be((Rights, candidate.RightId, true));
        NothingWritten();
    }

    [Theory(DisplayName = "501: a write check that faults, or that answers no right at all, is the uniform 404 on every disposition; nothing is written")]
    [MemberData(nameof(Verbs))]
    [InlineData("preview")]
    public async Task AWriteCheckThatCannotAllow_Is404(string verb)
    {
        var candidate = Seed();
        Access.ReadableUsers.Add(Cand.Reviewer);

        var noRights = await DispositionAsync(candidate.Id, verb);
        Grant(candidate.RightId);
        Probe.ThrowOnEveryCall = new HttpRequestException("down");
        var faulted = await DispositionAsync(candidate.Id, verb);

        noRights.StatusCode.Should().Be(HttpStatusCode.NotFound);
        faulted.StatusCode.Should().Be(HttpStatusCode.NotFound);
        NothingWritten();
    }

    [Fact(DisplayName = "501 uac-r2: a caller who reads the email and not its attachment sees the email's values only; confirm and correct are refused, dismiss is not")]
    public async Task AnUnreadableAttachment_WithholdsItsValues()
    {
        var candidate = Seed(facts: TwoSourceFacts());
        Grant(candidate.RightId);
        Sources.ReadableDocuments.Clear();

        var card = await (await SendAsync("GET", $"{Queue}/{candidate.Id:D}")).Content.ReadAsStringAsync();
        var facts = await CardFactsAsync(candidate.Id);

        facts[0].GetProperty("value").GetString().Should().Be("7654321");
        facts[0].GetProperty("valueState").GetString().Should().Be("shown");
        facts[1].GetProperty("value").ValueKind.Should().Be(JsonValueKind.Null);
        facts[1].GetProperty("valueState").GetString().Should().Be("withheld");
        facts[1].GetProperty("grounding").ValueKind.Should().Be(JsonValueKind.Null);
        card.Should().NotContain("B2-SECRET").And.NotContain(CandidateSourceWorld.Attachment.ToString("D"));
        card.Should().Contain(candidate.Resolution.ActionTypeCode).And.Contain("\"status\":\"open\"", "a right's reader still sees the candidate");
        await AssertConfirmAndCorrectRefusedAsync(candidate.Id);

        (await DispositionAsync(candidate.Id, "dismiss")).StatusCode.Should().Be(HttpStatusCode.OK, "dismiss follows the write check only");
    }

    [Theory(DisplayName = "500b: the dispositions' own refusals reach the caller: 403 when they may not record, 409 with the Actions that are already there; nothing is written")]
    [InlineData("confirm")]
    [InlineData("correct")]
    public async Task TheDispositionsOwnRefusals_ReachTheCaller(string verb)
    {
        var candidate = Seed();
        Grant(candidate.RightId);
        Guid[] existing = [Guid.NewGuid(), Guid.NewGuid()];
        Access.Actions[RecordedKey(verb, candidate)] = existing;

        var there = await DispositionAsync(candidate.Id, verb);
        Access.NotRecordable.Add(candidate.RightId);
        var notPermitted = await DispositionAsync(candidate.Id, verb);

        there.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var body = await JsonOf(there);
        body.GetProperty("errorCode").GetString().Should().Be("rules.candidate.action_exists");
        IdsOf(body).Should().Equal(existing);
        notPermitted.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await ErrorCodeOf(notPermitted)).Should().Be("rules.candidate.not_permitted");
        NothingWritten();
    }

    [Fact(DisplayName = "408b-2 must-fire: the preview of a candidate is its Action's Tasks as leaveOut takes them, and says that none can be left out here yet; nothing is written")]
    public async Task ThePreview_IsTheTasksOfThePlan()
    {
        var open = await OpenChoiceDoor.CreateAsync();
        MoreServices = services =>
        {
            services.RemoveAll<InteractiveRulesService>();
            services.AddSingleton(open.Service);
            services.AddSingleton(open.Dataverse);
        };
        await StartAsync(standIns: false);
        var candidate = Seed();
        Grant(candidate.RightId);

        var response = await SendAsync("POST", $"{Queue}/{candidate.Id:D}/preview", new { version = VersionNow(candidate.Id) });
        var corrected = await SendAsync("POST", $"{Queue}/{candidate.Id:D}/preview", new { version = VersionNow(candidate.Id), officeDate = "2026-12-03" });
        var refused = await SendAsync("POST", $"{Queue}/{candidate.Id:D}/preview", new { version = VersionNow(candidate.Id), actionTypeCode = " " });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await JsonOf(response);
        body.EnumerateObject().Select(p => p.Name).Should().Equal("canLeaveOut", "tasks", "stays", "laterTasks", "unavailableFacts");
        body.GetProperty("canLeaveOut").GetBoolean().Should().BeFalse();
        var task = body.GetProperty("tasks").EnumerateArray().First();
        task.EnumerateObject().Select(p => p.Name).Should().Equal("taskId", "dueDate", "name", "taskClass", "canBeLeftOut", "reasonRequired", "alternative");
        var planned = (await open.TasksAsync(candidate))[0];
        (task.GetProperty("taskId").GetString(), task.GetProperty("dueDate").GetString()).Should().Be((planned.IntentId, OpenChoiceDoor.Ask(planned).DueDate));
        (await JsonOf(corrected)).GetProperty("tasks").EnumerateArray().First().GetProperty("dueDate").GetString()
            .Should().Be(OpenChoiceDoor.Ask((await open.TasksAsync(candidate, date: new DateOnly(2026, 12, 3)))[0]).DueDate);
        (refused.StatusCode, await ErrorCodeOf(refused)).Should().Be((HttpStatusCode.BadRequest, GateCodes.CorrectionInvalid));
        NothingWritten();
        open.Writes.Should().BeEmpty();
    }

    [Fact(DisplayName = "408b-2 must-fire: a plan that cannot be made now is one 503 with a stable code; a confirmed candidate is a 409")]
    public async Task ThePreview_WithoutAPlan_Is503()
    {
        var open = await OpenChoiceDoor.CreateAsync();
        MoreServices = services =>
        {
            services.RemoveAll<InteractiveRulesService>();
            services.AddSingleton(open.Service);
            services.AddSingleton(open.Dataverse);
        };
        await StartAsync(standIns: false);
        var candidate = Seed();
        Grant(candidate.RightId);

        open.Fault = new HttpRequestException("down");
        var faulted = await DispositionAsync(candidate.Id, "preview");
        open.Fault = null;
        open.NoRight = true;
        var notFound = await DispositionAsync(candidate.Id, "preview");
        Store.Mutate(candidate.Id, c => c with { State = CandidateState.Dismissed });
        var decided = await DispositionAsync(candidate.Id, "preview");

        faulted.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await ErrorCodeOf(faulted)).Should().Be("rules.candidate.choice_unavailable");
        (await Normalised(notFound)).Should().Be(await Normalised(faulted), "a right that is gone meanwhile is no other answer");
        (decided.StatusCode, await ErrorCodeOf(decided)).Should().Be((HttpStatusCode.Conflict, GateCodes.Dismissed));
        NothingWritten();
    }

    /// <summary>The key of the Action <see cref="DispositionAsync"/> records.</summary>
    private static CandidateKey RecordedKey(string verb, DocketCandidate candidate) =>
        verb == "confirm" ? candidate.Key : candidate.Key with { OfficeDate = new DateOnly(2026, 12, 3) };

    private static IEnumerable<Guid> IdsOf(JsonElement body) => body.GetProperty("actionEventIds").EnumerateArray().Select(id => id.GetGuid());

    private Task<HttpResponseMessage> RecordFurtherAsync(Guid id, string verb, params Guid[] known) => SendAsync("POST", $"{Queue}/{id:D}/{verb}",
        verb == "confirm"
            ? new { knownActionEventIds = known, version = VersionNow(id) }
            : new { officeDate = "2026-12-03", knownActionEventIds = known, version = VersionNow(id) });

    [Theory(DisplayName = "500b must-fire: the ids of the 409, sent back, record a further Action; a repeat is alreadyDone")]
    [InlineData("confirm")]
    [InlineData("correct")]
    public async Task TheIdsOfTheAnswer_RecordAFurtherAction(string verb)
    {
        var candidate = Seed();
        Grant(candidate.RightId);
        Access.Actions[RecordedKey(verb, candidate)] = [Guid.NewGuid(), Guid.NewGuid()];
        var named = IdsOf(await JsonOf(await DispositionAsync(candidate.Id, verb))).Reverse().ToArray();

        var further = await RecordFurtherAsync(candidate.Id, verb, named);
        var repeat = await RecordFurtherAsync(candidate.Id, verb, named);

        further.StatusCode.Should().Be(HttpStatusCode.OK);
        var answer = await JsonOf(further);
        answer.GetProperty("outcome").GetString().Should().Be("applied");
        named.Should().NotContain(answer.GetProperty("actionEventId").GetGuid());
        (await JsonOf(repeat)).GetProperty("outcome").GetString().Should().Be("alreadyDone");
        Recorder.Recorded.Should().ContainSingle();
        Store.All.Single().KnownActionEventIds.Should().BeEquivalentTo(named);
    }

    [Theory(DisplayName = "500b must-fire: an id of an Action of another right, or of one the caller cannot read, is answered as an id that does not exist, with the Actions they can read; nothing is written")]
    [InlineData("confirm", 0)]
    [InlineData("confirm", 1)]
    [InlineData("correct", 0)]
    [InlineData("correct", 1)]
    public async Task AnIdThatIsNotOneOfThem_IsAnsweredAlike(string verb, int readable)
    {
        var candidate = Seed();
        Grant(candidate.RightId);
        var key = RecordedKey(verb, candidate);
        var there = Enumerable.Range(0, readable).Select(_ => Guid.NewGuid()).ToArray();
        var ofAnotherRight = Guid.NewGuid();
        Access.Actions[key] = there;
        Access.Actions[key with { RightId = Cand.OtherRight }] = [ofAnotherRight];

        var bodies = new List<string>();
        foreach (var id in new[] { ofAnotherRight, Guid.NewGuid() })
        {
            var response = await RecordFurtherAsync(candidate.Id, verb, [.. there, id]);
            response.StatusCode.Should().Be(HttpStatusCode.Conflict);
            var body = await JsonOf(response);
            body.GetProperty("errorCode").GetString().Should().Be("rules.candidate.action_exists");
            IdsOf(body).Should().Equal(there);
            bodies.Add(await Normalised(response));
        }

        bodies.Distinct().Should().ContainSingle();
        NothingWritten();
    }

    [Fact(DisplayName = "501 uac-r2: a source that is gone withholds its values and refuses confirm and correct")]
    public async Task AGoneSource_WithholdsItsValues()
    {
        var candidate = Seed(facts: TwoSourceFacts());
        Grant(candidate.RightId);
        Sources.ReadableEmails.Clear();

        var facts = await CardFactsAsync(candidate.Id);

        facts[0].GetProperty("valueState").GetString().Should().Be("withheld");
        facts[1].GetProperty("valueState").GetString().Should().Be("shown");
        await AssertConfirmAndCorrectRefusedAsync(candidate.Id);
    }

    [Fact(DisplayName = "501 uac-r2: a source check that faults withholds the values and refuses confirm and correct")]
    public async Task AFaultedSourceCheck_WithholdsTheValues()
    {
        var candidate = Seed(facts: TwoSourceFacts());
        Grant(candidate.RightId);
        Sources.Faults = true;

        var facts = await CardFactsAsync(candidate.Id);

        facts.Select(f => f.GetProperty("valueState").GetString()).Should().Equal("withheld", "withheld");
        await AssertConfirmAndCorrectRefusedAsync(candidate.Id);
    }

    [Fact(DisplayName = "501 uac-r2: a fact with no source part is withheld and the candidate cannot be confirmed")]
    public async Task AFactWithNoSourcePart_IsWithheld()
    {
        var candidate = Seed(facts: [new ExtractedFact("assetNumber", "7654321")]);
        Grant(candidate.RightId);

        (await CardFactsAsync(candidate.Id)).Single().GetProperty("valueState").GetString().Should().Be("withheld");
        await AssertConfirmAndCorrectRefusedAsync(candidate.Id);
    }

    [Fact(DisplayName = "501 uac-r2: a caller who reads every source confirms; the card showed every value")]
    public async Task EveryReadableSource_Confirms()
    {
        var candidate = Seed(facts: TwoSourceFacts());
        Grant(candidate.RightId);

        (await CardFactsAsync(candidate.Id)).Select(f => f.GetProperty("value").GetString()).Should().Equal("7654321", "B2-SECRET");
        (await DispositionAsync(candidate.Id, "confirm")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact(DisplayName = "501 uac-r2: a correction that states a value against a part the caller cannot read is refused")]
    public async Task ACorrectionNamingAnUnreadablePart_IsRefused()
    {
        var candidate = Seed(facts: [CandidateSourceWorld.EmailFact("assetNumber", "7654321")]);
        Grant(candidate.RightId);
        Sources.ReadableDocuments.Clear();
        var fact = CandidateSourceWorld.AttachmentFact("assetNumber", "7654322");

        var response = await SendAsync("POST", $"{Queue}/{candidate.Id:D}/correct",
            new { facts = new[] { new { name = fact.Name, value = fact.Value, span = new { sourceRef = fact.Span!.SourceRef, start = 5, length = 7 } } } });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await ErrorCodeOf(response)).Should().Be("rules.review.source_withheld");
        NothingWritten();
    }

    [Theory(DisplayName = "501 uac-r2: confirm and correct need what creating an event under the right needs: Write on the right alone is not enough")]
    [InlineData(false, true, "sdap.access.deny.insufficient_privilege")]
    [InlineData(true, false, "sdap.access.deny.insufficient_rights")]
    public async Task ConfirmAndCorrect_NeedTheEventCreateCheck(bool createsEvents, bool appendTo, string reason)
    {
        var candidate = Seed();
        Grant(candidate.RightId,
            AccessRights.Read | AccessRights.Write | (appendTo ? AccessRights.AppendTo : AccessRights.None), createsEvents);

        foreach (var verb in new[] { "confirm", "correct" })
        {
            var response = await DispositionAsync(candidate.Id, verb);

            response.StatusCode.Should().Be(HttpStatusCode.Forbidden, verb);
            (await JsonOf(response)).GetProperty("reasonCode").GetString().Should().Be(reason, verb);
        }

        NothingWritten();
        (await DispositionAsync(candidate.Id, "dismiss")).StatusCode.Should().Be(HttpStatusCode.OK, "dismiss follows the write check only");
    }

    [Fact(DisplayName = "501: the card asks Read only; a caller without Write reads it")]
    public async Task TheCard_NeedsReadOnly()
    {
        var candidate = Seed();

        var response = await SendAsync("GET", $"{Queue}/{candidate.Id:D}");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        Probe.RightsCalls.Should().BeEmpty();
        (await JsonOf(response)).GetProperty("candidate").GetProperty("candidateId").GetGuid().Should().Be(candidate.Id);
    }

    [Fact(DisplayName = "501 AC3: confirm, in one call, records the Action once and answers its id (the evaluation creates the Tasks); a repeat is alreadyDone")]
    public async Task Confirm_RecordsOnce_AndAnswersTheActionId()
    {
        var candidate = Seed();
        Grant(candidate.RightId);

        var first = await DispositionAsync(candidate.Id, "confirm");
        var again = await DispositionAsync(candidate.Id, "confirm");

        first.StatusCode.Should().Be(HttpStatusCode.OK);
        var answer = await JsonOf(first);
        answer.GetProperty("outcome").GetString().Should().Be("applied");
        answer.GetProperty("status").GetString().Should().Be("confirmed");
        var action = answer.GetProperty("actionEventId").GetGuid();
        var repeat = await JsonOf(again);
        repeat.GetProperty("outcome").GetString().Should().Be("alreadyDone");
        repeat.GetProperty("actionEventId").GetGuid().Should().Be(action);
        Recorder.Recorded.Should().ContainSingle();
        Store.All.Single().DispositionedBy.Should().Be(Person);
    }

    [Fact(DisplayName = "501 AC4: correct keeps the original beside the correction (the labelled example) and confirms the corrected Action")]
    public async Task Correct_KeepsTheOriginal()
    {
        var candidate = Seed();
        Grant(candidate.RightId);

        var response = await DispositionAsync(candidate.Id, "correct");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await JsonOf(response)).GetProperty("status").GetString().Should().Be("corrected");
        var stored = Store.All.Single();
        stored.State.Should().Be(CandidateState.Corrected);
        stored.OfficeDate.Should().Be(new DateOnly(2026, 12, 3));
        stored.Original!.OfficeDate.Should().Be(Cand.OfficeDate);
        stored.Correction!.CorrectedBy.Should().Be(Person);
    }

    [Fact(DisplayName = "501: dismiss ends the candidate and records nothing; a confirm after it is 409 rules.candidate.dismissed")]
    public async Task Dismiss_ThenConfirm_Is409()
    {
        var candidate = Seed();
        Grant(candidate.RightId);

        var dismissed = await DispositionAsync(candidate.Id, "dismiss");
        var confirm = await DispositionAsync(candidate.Id, "confirm");

        dismissed.StatusCode.Should().Be(HttpStatusCode.OK);
        (await JsonOf(dismissed)).GetProperty("status").GetString().Should().Be("dismissed");
        confirm.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await ErrorCodeOf(confirm)).Should().Be(GateCodes.Dismissed);
        Recorder.Calls.Should().Be(0);
    }

    [Fact(DisplayName = "501 AC5: reassign gives a red candidate an owner who can read the right; an assignee who cannot is 422 and changes nothing")]
    public async Task Reassign_NeedsAnAssigneeWhoCanRead()
    {
        var candidate = Seed(band: ConfidenceBand.Red);
        Grant(candidate.RightId);

        var refused = await DispositionAsync(candidate.Id, "reassign");
        Store.Replaces.Should().Be(0);
        Access.ReadableUsers.Add(Cand.Reviewer);
        var moved = await DispositionAsync(candidate.Id, "reassign");

        refused.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await ErrorCodeOf(refused)).Should().Be(GateCodes.AssigneeInvalid);
        (await JsonOf(refused)).GetProperty("detail").GetString().Should().Be("That person cannot be made the reviewer of this candidate. Choose another person.");
        moved.StatusCode.Should().Be(HttpStatusCode.OK);
        (await JsonOf(moved)).GetProperty("ownerId").GetGuid().Should().Be(Cand.Reviewer);
        Store.All.Single().OwnerId.Should().Be(Cand.Reviewer);
    }

    [Fact(DisplayName = "500b must-fire: a reassign whose check of the person does not answer is 503 and changes nothing; one to the current reviewer who may no longer review is 422")]
    public async Task Reassign_AsksAboutThePersonEveryTime()
    {
        var candidate = Seed(owner: Cand.Reviewer);
        Grant(candidate.RightId);

        var current = await DispositionAsync(candidate.Id, "reassign");
        Access.UserCheckFaults = true;
        var untold = await DispositionAsync(candidate.Id, "reassign");

        current.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        untold.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await ErrorCodeOf(untold)).Should().Be(GateCodes.Unavailable);
        (await untold.Content.ReadAsStringAsync()).Should().Contain("not known whether this was applied");
        Store.Replaces.Should().Be(0);
    }

    [Theory(DisplayName = "500b must-fire: the card names the stored reviewer only when they may review it now; otherwise it needs one, or says that it is unknown; the stored value stays")]
    [InlineData(true, true, false, "assigned", false)]
    [InlineData(true, false, false, "none", true)]
    [InlineData(false, false, false, "none", true)]
    [InlineData(true, true, true, "unknown", false)]
    public async Task TheCard_ChecksTheStoredReviewer(bool stored, bool mayReview, bool faults, string state, bool needsOwner)
    {
        var candidate = Seed(owner: stored ? Cand.Reviewer : null);
        if (mayReview)
            Access.ReadableUsers.Add(Cand.Reviewer);
        Access.UserCheckFaults = faults;

        var card = await JsonOf(await SendAsync("GET", $"{Queue}/{candidate.Id:D}"));

        card.GetProperty("reviewerState").GetString().Should().Be(state);
        card.GetProperty("candidate").GetProperty("needsOwner").GetBoolean().Should().Be(needsOwner);
        var named = card.GetProperty("candidate").GetProperty("ownerId");
        (named.ValueKind == JsonValueKind.Null ? null : named.GetString()).Should().Be(state == "assigned" ? Cand.Reviewer.ToString("D") : null);
        if (state != "assigned")
            card.GetRawText().Should().NotContain(Cand.Reviewer.ToString("D"));
        Store.All.Single().OwnerId.Should().Be(stored ? Cand.Reviewer : null);
        Store.Replaces.Should().Be(0);
        Access.UserChecks.Should().HaveCount(stored ? 1 : 0);
    }

    private const string FeedRef = "feed-connector:7654321:event-code-1";

    /// <summary>What the store holds of a feed candidate: red for either cause, and yellow for none.</summary>
    private enum FeedCause
    {
        /// <summary>More than one right has the number.</summary>
        SharedNumber,

        /// <summary>The code's map entry is not trusted.</summary>
        UntrustedCode,

        None,
    }

    private static readonly FeedCause[] FeedCauses = Enum.GetValues<FeedCause>();

    /// <summary>A feed candidate. Each cause also has a recognition method of its own, and one of them a confidence.</summary>
    private DocketCandidate SeedFeed(FeedCause cause, int day = 2, Guid? id = null, IReadOnlyList<string>? failedChecks = null, IReadOnlyList<ExtractedFact>? facts = null,
        Guid? right = null)
    {
        var signal = Cand.Signal(
            signalRef: FeedRef,
            trust: cause == FeedCause.UntrustedCode ? SignalMapTrust.Red : SignalMapTrust.Green,
            match: cause == FeedCause.SharedNumber ? RightMatch.Weak : RightMatch.Exact,
            method: cause switch { FeedCause.SharedNumber => ResolutionMethod.Code, FeedCause.UntrustedCode => ResolutionMethod.Title, _ => ResolutionMethod.Ai },
            confidence: cause == FeedCause.None ? 0.95 : null, threshold: cause == FeedCause.None ? 0.9 : null,
            failedChecks: failedChecks, facts: facts, right: right);
        var candidate = Cand.Candidate(signal with { Source = signal.Source with { ReceivedOn = new DateOnly(2026, 12, day) } }, id) with { Version = 1 };
        string[] stored = cause switch { FeedCause.SharedNumber => [GateCodes.RightMatchWeak], FeedCause.UntrustedCode => [GateCodes.SignalTrustRed], _ => [] };
        if (failedChecks is { Count: > 0 })
            stored = [.. stored, GateCodes.PostCheckFailed];
        candidate.BandReasons.Should().BeEquivalentTo(stored, "the stored reasons stay as they are");
        candidate.Band.Should().Be(stored.Length == 0 ? ConfidenceBand.Yellow : ConfidenceBand.Red);
        Store.Put(candidate);
        return candidate;
    }

    /// <summary>The status and body of an answer, with the ids of the candidate, its right and its Action taken out; no feed reference and neither stored reason may be in it.</summary>
    private async Task<string> AnswerAsync(DocketCandidate candidate, Task<HttpResponseMessage> sending)
    {
        var response = await sending;
        var body = await Normalised(response);
        body.Should().NotContain("feed-connector").And.NotContain("event-code-1").And.NotContain(GateCodes.RightMatchWeak).And.NotContain(GateCodes.SignalTrustRed)
            .And.NotContainEquivalentOf("rightMatch");
        var action = Store.All.Single(c => c.Id == candidate.Id).ActionEventId;
        body = body.Replace(candidate.Id.ToString("D"), "{candidate}", StringComparison.OrdinalIgnoreCase)
            .Replace(candidate.RightId.ToString("D"), "{right}", StringComparison.OrdinalIgnoreCase);
        return $"{(int)response.StatusCode} {(action is { } made ? body.Replace(made.ToString("D"), "{action}", StringComparison.OrdinalIgnoreCase) : body)}";
    }

    [Fact(DisplayName = "500b must-fire: a candidate from an office feed is shown one way on the card and in the list: red, with the one reason code, without method or confidence")]
    public async Task AFeedCandidate_HasOneCardAndRow()
    {
        Grant(Cand.Right);
        foreach (var failed in new[] { Array.Empty<string>(), ["check_a", "zz_check"] })
        {
            var seeded = FeedCauses.Select(cause => SeedFeed(cause, failedChecks: failed, facts: [new ExtractedFact("assetNumber", "7654321")])).ToList();

            var cards = new List<string>();
            foreach (var candidate in seeded)
                cards.Add(await AnswerAsync(candidate, SendAsync("GET", $"{Queue}/{candidate.Id:D}")));
            var list = await SendAsync("GET", Queue);
            var rows = (await JsonOf(list)).GetProperty("items").EnumerateArray()
                .ToDictionary(i => i.GetProperty("candidateId").GetGuid(), i => i.GetRawText().Replace(i.GetProperty("candidateId").GetString()!, "{candidate}"));

            var reasons = failed.Length == 0 ? "\"bandReasons\":[\"rules.review.check_right_and_type\"]" : "\"bandReasons\":[\"rules.gate.post_check_failed\",\"rules.review.check_right_and_type\"]";
            cards.Distinct().Should().ContainSingle().Which.Should().StartWith("200 ").And.Contain("\"band\":\"red\"").And.Contain(reasons)
                .And.Contain("\"method\":null").And.Contain("\"confidence\":null").And.Contain("\"needsOwner\":true");
            seeded.Select(c => rows[c.Id]).Distinct().Should().ContainSingle().Which.Should().Contain("\"band\":\"red\"").And.Contain(reasons).And.Contain("\"needsOwner\":true");
            (await list.Content.ReadAsStringAsync()).Should().NotContain("feed-connector").And.NotContain("rules.gate.right").And.NotContain("rules.gate.signal");
        }
    }

    [Fact(DisplayName = "500b must-fire: the list's filters, order and pages treat every feed candidate alike: the red filter finds it, the yellow one never")]
    public async Task FeedCandidates_AreFilteredAndOrderedAlike()
    {
        // The causes go round against both the date and the id, so an order by cause would show.
        var seeded = Enumerable.Range(0, 8)
            .Select(i => SeedFeed(FeedCauses[(i < 4 ? i : 8 - i) % 3], day: 1 + (i / 4), id: Guid.Parse($"50000000-0000-4000-8000-0000000001{i:D2}")))
            .ToList();

        async Task<List<Guid>> IdsAsync(string query) =>
            (await JsonOf(await SendAsync("GET", Queue + query))).GetProperty("items").EnumerateArray().Select(i => i.GetProperty("candidateId").GetGuid()).ToList();

        (await IdsAsync("")).Should().Equal(seeded.Select(c => c.Id));
        (await IdsAsync("?band=red")).Should().Equal(seeded.Select(c => c.Id));
        (await IdsAsync("?band=yellow")).Should().BeEmpty();
        (await IdsAsync($"?ownerId={Cand.Reviewer:D}")).Should().BeEmpty();
        (await IdsAsync("?minAgeDays=0")).Should().Equal(await IdsAsync(""));
        (await IdsAsync("?pageSize=3")).Should().Equal(seeded.Take(3).Select(c => c.Id));
    }

    [Fact(DisplayName = "500b must-fire: the pages over a mix of feed and other candidates lose and repeat none, under any band filter; must-not-fire: a mail candidate keeps its band")]
    public async Task PagesOverAMix_LoseAndRepeatNothing()
    {
        Grant(Cand.Right);
        var expected = new Dictionary<string, List<Guid>> { [""] = [], ["&band=red"] = [], ["&band=yellow"] = [] };
        for (var i = 0; i < 15; i++)
        {
            var id = Guid.Parse($"50000000-0000-4000-8000-0000000002{i:D2}");
            var band = "&band=red";
            if (i % 5 < 3)
            {
                SeedFeed(FeedCauses[i % 5], day: 1 + (i / 4), id: id);
            }
            else
            {
                var signal = Cand.Signal(channel: CandidateChannel.Email, trust: i % 5 == 3 ? SignalMapTrust.Yellow : SignalMapTrust.Red);
                Store.Put(Cand.Candidate(signal with { Source = signal.Source with { ReceivedOn = new DateOnly(2026, 12, 1 + (i / 4)) } }, id));
                band = i % 5 == 3 ? "&band=yellow" : band;
            }

            expected[""].Add(id);
            expected[band].Add(id);
        }

        foreach (var (filter, ids) in expected)
        {
            foreach (var size in new[] { 1, 2, 4, 100 })
            {
                var seen = new List<Guid>();
                string? next = null;
                do
                {
                    var page = await JsonOf(await SendAsync("GET", $"{Queue}?pageSize={size}{filter}{(next is null ? "" : "&continuation=" + next)}"));
                    var items = page.GetProperty("items").EnumerateArray().ToList();
                    seen.AddRange(items.Select(item => item.GetProperty("candidateId").GetGuid()));
                    next = page.GetProperty("continuation").GetString();
                    if (next is not null)
                        items.Should().HaveCount(size, "only the last page may be short");
                }
                while (next is not null);

                seen.Should().Equal(ids, $"{filter}, {size} a page");
            }
        }
    }

    [Theory(DisplayName = "500b must-fire: confirm, correct, reassign and dismiss answer every feed candidate alike: done, repeated, refused and not permitted")]
    [MemberData(nameof(Verbs))]
    public async Task FeedCandidates_AreAnsweredAlike(string verb)
    {
        async Task<List<string>> AnswersAsync(FeedCause cause)
        {
            var answers = new List<string>();
            async Task AskAsync(DocketCandidate candidate) => answers.Add(await AnswerAsync(candidate, DispositionAsync(candidate.Id, verb)));

            // Each on a right of its own: a correction would otherwise take the key of the one before it.
            DocketCandidate SeedOwn(AccessRights rights, IReadOnlyList<ExtractedFact>? facts = null)
            {
                var candidate = SeedFeed(cause, facts: facts, right: Guid.NewGuid());
                Grant(candidate.RightId, rights);
                return candidate;
            }

            const AccessRights all = AccessRights.Read | AccessRights.Write | AccessRights.AppendTo;
            Access.ReadableUsers.Remove(Cand.Reviewer);
            await AskAsync(SeedOwn(AccessRights.Read));
            await AskAsync(SeedOwn(all, [new ExtractedFact("assetNumber", "7654321")]));
            Recorder.Force = new CandidateRecordResult(CandidateRecordState.Refused, null, GateCodes.RecordRefused);
            await AskAsync(SeedOwn(all));
            Recorder.Force = null;

            Access.ReadableUsers.Add(Cand.Reviewer);
            var done = SeedOwn(all);
            await AskAsync(done);
            await AskAsync(done);
            answers.Add(await AnswerAsync(done, SendAsync("GET", $"{Queue}/{done.Id:D}")));
            var stored = Store.All.Single(c => c.Id == done.Id);
            (stored.Band, stored.Resolution.Method, stored.Resolution.Confidence).Should().Be((done.Band, done.Resolution.Method, done.Resolution.Confidence));
            stored.BandReasons.Should().Equal(done.BandReasons, "the stored values do not change");
            return answers;
        }

        var shared = await AnswersAsync(FeedCause.SharedNumber);

        shared[0].Should().StartWith("403 ");
        shared[3].Should().StartWith("200 ");
        (await AnswersAsync(FeedCause.UntrustedCode)).Should().Equal(shared);
        (await AnswersAsync(FeedCause.None)).Should().Equal(shared);
    }

    [Fact(DisplayName = "501: a recorder that does not answer is 503 and the candidate shows finishing (not done) on the card and the list")]
    public async Task AnUnrecordedConfirm_ShowsFinishing()
    {
        var candidate = Seed();
        Grant(candidate.RightId);
        Recorder.Force = new CandidateRecordResult(CandidateRecordState.Unavailable, null, GateCodes.Unavailable);

        var confirm = await DispositionAsync(candidate.Id, "confirm");
        var card = await JsonOf(await SendAsync("GET", $"{Queue}/{candidate.Id:D}"));
        var list = await JsonOf(await SendAsync("GET", Queue));

        confirm.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await ErrorCodeOf(confirm)).Should().Be("rules.candidate.finishing");
        (await confirm.Content.ReadAsStringAsync()).Should().Contain("Do not enter it again").And.NotContain("Nothing was changed", "the confirmation is stored");
        card.GetProperty("candidate").GetProperty("status").GetString().Should().Be("finishing");
        list.GetProperty("items").EnumerateArray().Single().GetProperty("status").GetString().Should().Be("finishing");
    }

    [Theory(DisplayName = "500b: a candidate whose date is one of the right's own is 422 with its code and names the field; nothing is written")]
    [InlineData("ASSET.FILING.RECORDED", "filing date")]
    [InlineData("ASSET.NATIONAL_PHASE_ENTRY.RECORDED", "national phase entry date")]
    public async Task ADateOfTheRight_Is422(string code, string field)
    {
        var candidate = Seed();
        Store.Put(candidate with { Resolution = candidate.Resolution with { ActionTypeCode = code } });
        Grant(candidate.RightId);

        var confirm = await DispositionAsync(candidate.Id, "confirm");

        confirm.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await ErrorCodeOf(confirm)).Should().Be(GateCodes.DateOnRight);
        (await JsonOf(confirm)).GetProperty("detail").GetString().Should().Be($"This date is entered on the right itself, in its {field}, not confirmed here.");
        Store.All.Single().State.Should().Be(CandidateState.Pending);
        Recorder.Calls.Should().Be(0);
    }

    [Fact(DisplayName = "501: a recorder that refuses for good is 422 with its code and the candidate is open again")]
    public async Task ARefusedRecord_Is422()
    {
        var candidate = Seed();
        Grant(candidate.RightId);
        Recorder.Force = new CandidateRecordResult(CandidateRecordState.Refused, null, GateCodes.RecordRefused);

        var confirm = await DispositionAsync(candidate.Id, "confirm");

        confirm.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await ErrorCodeOf(confirm)).Should().Be(GateCodes.RecordRefused);
        Store.All.Single().State.Should().Be(CandidateState.Pending);
    }

    [Fact(DisplayName = "501 AC1: the list holds only candidates of rights the caller can read, returns no total, and a short page continues")]
    public async Task TheList_HoldsOnlyReadableCandidates()
    {
        var seeded = Enumerable.Range(0, 4)
            .Select(i => Seed(right: i % 2 == 0 ? Cand.Right : Cand.OtherRight, band: i == 3 ? ConfidenceBand.Red : ConfidenceBand.Yellow))
            .ToList();
        Access.Walled.Add(Cand.OtherRight);

        var all = await JsonOf(await SendAsync("GET", Queue));
        var page = await JsonOf(await SendAsync("GET", $"{Queue}?pageSize=1"));

        all.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("candidateId").GetGuid())
            .Should().BeEquivalentTo(seeded.Where(c => c.RightId == Cand.Right).Select(c => c.Id));
        all.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("band").GetString()).Should().OnlyContain(b => b == "yellow" || b == "red");
        all.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo("items", "continuation", "incomplete");
        page.GetProperty("continuation").GetString().Should().NotBeNullOrEmpty();
    }

    [Fact(DisplayName = "501: a read check that faults fails the whole list with 503; no row is shown")]
    public async Task AFaultedReadCheck_FailsTheList()
    {
        Seed();
        Access.Faults = true;

        var response = await SendAsync("GET", Queue);

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await response.Content.ReadAsStringAsync()).Should().NotContain("\"items\"");
    }

    [Fact(DisplayName = "501: a right whose read check faults is left out of the list, which says it is incomplete")]
    public async Task AFaultedRight_LeavesTheListIncomplete()
    {
        var mine = Seed();
        var faulted = Seed(right: Cand.OtherRight);
        Access.FaultedRights.Add(Cand.OtherRight);

        var response = await SendAsync("GET", Queue);
        var page = await JsonOf(response);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        page.GetProperty("items").EnumerateArray().Single().GetProperty("candidateId").GetGuid().Should().Be(mine.Id);
        page.GetProperty("incomplete").GetBoolean().Should().BeTrue();
        page.ToString().Should().NotContain(faulted.Id.ToString("D"));
    }

    [Fact(DisplayName = "501: a match the caller cannot read gives the same list body as no match")]
    public async Task AHiddenMatch_GivesTheSameList()
    {
        Seed(right: Cand.OtherRight, owner: Cand.Reviewer);
        Seed(right: Cand.OtherRight, owner: Cand.Reviewer);
        Access.Walled.Add(Cand.OtherRight);

        var hidden = await SendAsync("GET", $"{Queue}?pageSize=1&ownerId={Cand.Reviewer:D}");
        var none = await SendAsync("GET", $"{Queue}?pageSize=1&ownerId={Guid.NewGuid():D}");

        hidden.StatusCode.Should().Be(HttpStatusCode.OK);
        (await hidden.Content.ReadAsStringAsync()).Should().Be(await none.Content.ReadAsStringAsync());
    }

    [Fact(DisplayName = "501: a continuation is refused to another caller and under other filters")]
    public async Task AContinuation_IsTheCallersOwn()
    {
        Seed();
        Seed();
        var token = (await JsonOf(await SendAsync("GET", $"{Queue}?pageSize=1"))).GetProperty("continuation").GetString();
        var url = $"{Queue}?pageSize=1&continuation={token}";

        var own = await SendAsync("GET", url);
        var otherFilters = await SendAsync("GET", url + "&band=yellow");
        Caller = "colleague";
        var otherCaller = await SendAsync("GET", url);

        own.StatusCode.Should().Be(HttpStatusCode.OK);
        foreach (var refused in new[] { otherFilters, otherCaller })
        {
            refused.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            (await ErrorCodeOf(refused)).Should().Be("rules.review.invalid_continuation");
        }
    }

    [Fact(DisplayName = "501 uac-r2: the card names no source reference or document the caller cannot read, and no plan beside a withheld value")]
    public async Task TheCard_NamesOnlyReadableSources()
    {
        var emailRef = CandidateSourcePart.Email(CandidateSourceWorld.Email).ToRef();
        var candidate = Cand.Candidate(Cand.Signal(facts: TwoSourceFacts(), plan: new ProposedPlan("{}", "sha256:abc", "release-1"))) with
        {
            SourceDocumentId = CandidateSourceWorld.Attachment,
            Sources = [new CandidateSource(CandidateChannel.Email, emailRef, new DateOnly(2026, 12, 2))],
        };
        Store.Put(candidate);

        var readable = await JsonOf(await SendAsync("GET", $"{Queue}/{candidate.Id:D}"));
        Sources.ReadableEmails.Clear();
        Sources.ReadableDocuments.Clear();
        var withheld = await JsonOf(await SendAsync("GET", $"{Queue}/{candidate.Id:D}"));

        readable.GetProperty("sources")[0].GetProperty("signalRef").GetString().Should().Be(emailRef);
        readable.GetProperty("sourceDocumentId").GetGuid().Should().Be(CandidateSourceWorld.Attachment);
        readable.GetProperty("plan").GetProperty("planHash").GetString().Should().Be("sha256:abc");
        withheld.GetProperty("sources")[0].GetProperty("signalRef").ValueKind.Should().Be(JsonValueKind.Null);
        withheld.GetProperty("sources")[0].GetProperty("channel").GetString().Should().Be("Email");
        withheld.GetProperty("sourceDocumentId").ValueKind.Should().Be(JsonValueKind.Null);
        withheld.GetProperty("evidence").GetArrayLength().Should().Be(0);
        withheld.GetProperty("plan").GetProperty("planHash").ValueKind.Should().Be(JsonValueKind.Null);
        withheld.GetProperty("plan").GetProperty("planState").GetString().Should().Be("withheld");
    }

    [Fact(DisplayName = "501 uac-r2: a plan computed from an original value the caller cannot read is not shown")]
    public async Task ThePlan_NeedsTheOriginalsValuesToo()
    {
        var original = Cand.Candidate(Cand.Signal(facts: TwoSourceFacts()));
        var candidate = original with
        {
            Facts = [CandidateSourceWorld.EmailFact("assetNumber", "7654321")],
            Original = original,
            Plan = new ProposedPlan("{}", "sha256:abc", "release-1"),
        };
        Store.Put(candidate);
        Sources.ReadableDocuments.Clear();

        var card = await JsonOf(await SendAsync("GET", $"{Queue}/{candidate.Id:D}"));

        card.GetProperty("facts")[0].GetProperty("valueState").GetString().Should().Be("shown");
        card.GetProperty("plan").GetProperty("planState").GetString().Should().Be("withheld");
        card.GetProperty("plan").GetProperty("planHash").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact(DisplayName = "500b: a second correction with other values is told that the earlier one stands, while it is being finished and after")]
    public async Task ASecondCorrection_IsToldThatTheEarlierOneStands()
    {
        var candidate = Seed();
        Grant(candidate.RightId);
        Task<HttpResponseMessage> Correct(string date) => SendAsync("POST", $"{Queue}/{candidate.Id:D}/correct", new { officeDate = date, version = VersionNow(candidate.Id) });
        Recorder.Force = new CandidateRecordResult(CandidateRecordState.Unavailable, null, GateCodes.Unavailable);
        await Correct("2026-11-30");

        var finishing = await Correct("2026-12-01");
        Recorder.Force = null;
        var recorded = await Correct("2026-12-01");
        var same = await Correct("2026-11-30");

        finishing.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await finishing.Content.ReadAsStringAsync()).Should().Contain("rules.candidate.finishing").And.Contain("The values you just sent were not applied.");
        recorded.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await recorded.Content.ReadAsStringAsync()).Should().Contain("rules.candidate.earlier_correction").And.Contain("The values you just sent were not applied.");
        same.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Theory(DisplayName = "500b: a second correction that ends in a refusal of the earlier one is told that its values were not applied; a repeat of the first is not")]
    [InlineData("rules.candidate.action_exists", "2026-12-01", true)]
    [InlineData("rules.candidate.action_exists", "2026-11-30", false)]
    [InlineData("rules.candidate.date_on_right", "2026-12-01", true)]
    public async Task ASecondCorrection_WhenTheEarlierOneIsRefused_IsToldItsValuesWereNotApplied(string code, string date, bool told)
    {
        var candidate = Seed();
        Grant(candidate.RightId);
        Task<HttpResponseMessage> Correct(string officeDate) => SendAsync("POST", $"{Queue}/{candidate.Id:D}/correct", new { officeDate, version = VersionNow(candidate.Id) });
        Recorder.Force = new CandidateRecordResult(CandidateRecordState.Unavailable, null, GateCodes.Unavailable);
        await Correct("2026-11-30");
        Recorder.Force = new CandidateRecordResult(CandidateRecordState.Refused, null, code);

        var refused = await Correct(date);

        refused.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        var text = await refused.Content.ReadAsStringAsync();
        text.Should().Contain(code);
        text.Contains("The values you just sent were not applied.", StringComparison.Ordinal).Should().Be(told);
    }

    [Fact(DisplayName = "501: a correction may type a value with no span; only the person who typed it sees it and may finish the candidate")]
    public async Task ATypedValue_IsTheTypistsOwn()
    {
        var candidate = Seed();
        Grant(candidate.RightId);
        Recorder.Force = new CandidateRecordResult(CandidateRecordState.Unavailable, null, GateCodes.Unavailable);

        var corrected = await SendAsync("POST", $"{Queue}/{candidate.Id:D}/correct", new { facts = new[] { new { name = "baseDate", value = "2026-11-30" } }, version = "1" });
        var typist = (await CardFactsAsync(candidate.Id)).Single();
        Recorder.Force = null;
        Caller = "colleague";
        var colleague = (await CardFactsAsync(candidate.Id)).Single();
        var refused = await DispositionAsync(candidate.Id, "confirm");
        Caller = "internal";
        var finished = await DispositionAsync(candidate.Id, "confirm");

        corrected.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable, "the correction is stored; the recording is what did not answer");
        (await ErrorCodeOf(corrected)).Should().Be("rules.candidate.finishing");
        typist.GetProperty("value").GetString().Should().Be("2026-11-30");
        colleague.GetProperty("value").ValueKind.Should().Be(JsonValueKind.Null);
        colleague.GetProperty("valueState").GetString().Should().Be("withheld");
        refused.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await ErrorCodeOf(refused)).Should().Be("rules.review.source_withheld");
        finished.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Theory(DisplayName = "501: confirm and correct act on the version that was checked: a candidate changed since is 409 and nothing is written")]
    [InlineData("confirm")]
    [InlineData("correct")]
    public async Task AChangedCandidate_Is409(string verb)
    {
        var candidate = Seed();
        Grant(candidate.RightId);
        // The change lands after the route's filter has read the candidate.
        Store.AfterNextFind = store => store.Mutate(candidate.Id, c => c with { OwnerId = Cand.Reviewer });

        var response = await DispositionAsync(candidate.Id, verb);

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await ErrorCodeOf(response)).Should().Be(GateCodes.Conflict);
        NothingWritten();
    }

    // ── The version the person saw, and a stopped confirmation ───────────────────────────────────────────────

    private async Task<string> CardVersionAsync(Guid id) => (await JsonOf(await SendAsync("GET", $"{Queue}/{id:D}"))).GetProperty("version").GetString()!;

    [Theory(DisplayName = "500b must-fire: a decision on a card that is no longer what is stored is 409 and nothing is written; on the card as it is now it applies")]
    [MemberData(nameof(Verbs))]
    public async Task ADecision_AppliesOnlyToTheCardThatWasSeen(string verb)
    {
        var candidate = Seed();
        Grant(candidate.RightId);
        Access.ReadableUsers.Add(Cand.Reviewer);
        var seen = await CardVersionAsync(candidate.Id);
        var colleaguesChoice = Guid.NewGuid();
        Store.Mutate(candidate.Id, c => c with { OwnerId = colleaguesChoice });

        var stale = await DispositionAsync(candidate.Id, verb, seen);

        stale.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await ErrorCodeOf(stale)).Should().Be("rules.candidate.conflict");
        NothingWritten();
        Store.All.Single().OwnerId.Should().Be(colleaguesChoice);
        (await DispositionAsync(candidate.Id, verb, await CardVersionAsync(candidate.Id))).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Theory(DisplayName = "500b must-fire: a version the caller's checks were not made on is 409, also when it is the stored one by the time the decision is made")]
    [MemberData(nameof(Verbs))]
    [InlineData("preview")]
    public async Task AVersionThatWasNotChecked_Is409(string verb)
    {
        var candidate = Seed();
        Grant(candidate.RightId);
        Access.ReadableUsers.Add(Cand.Reviewer);
        Store.AfterNextFind = store => store.Mutate(candidate.Id, c => c with { Facts = TwoSourceFacts() });

        var response = await DispositionAsync(candidate.Id, verb, "2");

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        NothingWritten();
    }

    [Theory(DisplayName = "500b must-fire: a decision without a version, or with something that is not one, is 400 and nothing is written")]
    [MemberData(nameof(Verbs))]
    [InlineData("preview")]
    public async Task ADecisionWithoutAVersion_Is400(string verb)
    {
        var candidate = Seed();
        Grant(candidate.RightId);
        Access.ReadableUsers.Add(Cand.Reviewer);
        object without = verb switch
        {
            "correct" => new { officeDate = "2026-12-03" },
            "reassign" => new { ownerId = Cand.Reviewer },
            _ => new { },
        };

        var responses = new List<HttpResponseMessage>
        {
            await SendAsync("POST", $"{Queue}/{candidate.Id:D}/{verb}"),
            await SendAsync("POST", $"{Queue}/{candidate.Id:D}/{verb}", without),
        };
        foreach (var version in new[] { "", "0", "-1", " 1", "1.0", "x", "99999999999" })
            responses.Add(await DispositionAsync(candidate.Id, verb, version));

        foreach (var response in responses)
        {
            response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            (await ErrorCodeOf(response)).Should().Be("rules.review.invalid_request");
        }

        NothingWritten();
    }

    [Theory(DisplayName = "500b must-fire: a decision whose answer was lost, sent again from the same card, is alreadyDone although the candidate has another version now")]
    [MemberData(nameof(Verbs))]
    public async Task ARepeatFromTheSameCard_IsAlreadyDone(string verb)
    {
        var candidate = Seed();
        Grant(candidate.RightId);
        Access.ReadableUsers.Add(Cand.Reviewer);
        var seen = await CardVersionAsync(candidate.Id);
        (await DispositionAsync(candidate.Id, verb, seen)).StatusCode.Should().Be(HttpStatusCode.OK);
        var writes = Store.Replaces;

        var repeat = await DispositionAsync(candidate.Id, verb, seen);

        (await CardVersionAsync(candidate.Id)).Should().NotBe(seen);
        repeat.StatusCode.Should().Be(HttpStatusCode.OK);
        (await JsonOf(repeat)).GetProperty("outcome").GetString().Should().Be("alreadyDone");
        Store.Replaces.Should().Be(writes);
    }

    [Theory(DisplayName = "500b must-fire: a repeat from the same card finishes a confirmation that is being finished, also after the resumer has tried; the card gives no stop reason meanwhile")]
    [InlineData("confirm")]
    [InlineData("correct")]
    public async Task ARepeatFromTheSameCard_ResumesAFinishingOne(string verb)
    {
        var candidate = Seed();
        Grant(candidate.RightId);
        var seen = await CardVersionAsync(candidate.Id);
        Recorder.Force = new CandidateRecordResult(CandidateRecordState.Unavailable, null, GateCodes.Unavailable);
        await DispositionAsync(candidate.Id, verb, seen);
        Store.Mutate(candidate.Id, c => c with { FinishTries = 1 });
        Recorder.Force = null;
        var running = await JsonOf(await SendAsync("GET", $"{Queue}/{candidate.Id:D}"));

        var repeat = await DispositionAsync(candidate.Id, verb, seen);

        running.GetProperty("candidate").GetProperty("status").GetString().Should().Be("finishing");
        running.GetProperty("stopReason").ValueKind.Should().Be(JsonValueKind.Null);
        repeat.StatusCode.Should().Be(HttpStatusCode.OK);
        Recorder.Recorded.Should().ContainSingle();
    }

    [Theory(DisplayName = "500b must-fire: a confirm and a correct on a closed right are 422 with the stable code and write nothing")]
    [InlineData("confirm")]
    [InlineData("correct")]
    [InlineData("preview")]
    public async Task AClosedRight_Is422(string verb)
    {
        var candidate = Seed();
        Grant(candidate.RightId);
        Recorder.RightRefusal = GateCodes.RightClosed;

        var answer = await DispositionAsync(candidate.Id, verb);

        answer.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await ErrorCodeOf(answer)).Should().Be("rules.candidate.right_closed");
        Store.All.Single().Should().Be(candidate);
        Recorder.Calls.Should().Be(0);
    }

    [Theory(DisplayName = "500b must-fire: a candidate that waits again says why, on the card and in the list")]
    [InlineData("action_deleted")]
    [InlineData("action_not_found")]
    [InlineData("right_closed")]
    public async Task ACandidateThatWaitsAgain_SaysWhy(string reason)
    {
        var candidate = Seed();
        Grant(candidate.RightId);
        Store.Mutate(candidate.Id, c => c with { StopReason = reason, StoppedConfirmation = new StoppedConfirmation(Person, DateTimeOffset.UnixEpoch) });

        var card = await JsonOf(await SendAsync("GET", $"{Queue}/{candidate.Id:D}"));
        var row = (await JsonOf(await SendAsync("GET", Queue))).GetProperty("items").EnumerateArray().Single();

        card.GetProperty("stopReason").GetString().Should().Be(reason);
        (row.GetProperty("status").GetString(), row.GetProperty("stopReason").GetString()).Should().Be(("open", reason));
    }

    [Theory(DisplayName = "500b must-fire: the card says why a finishing was stopped; only a decision on that card takes the confirmation over")]
    [InlineData("confirm", "right_changed", "right_changed")]
    [InlineData("confirm", "right_closed", "right_closed")]
    [InlineData("confirm", "right_gone", "right_gone")]
    [InlineData("confirm", "tries_spent", "tries_spent")]
    [InlineData("confirm", "no_person", "no_person")]
    [InlineData("confirm", "a_reason_of_later", "stopped")]
    [InlineData("correct", "right_changed", "right_changed")]
    public async Task AStoppedConfirmation_IsTakenOverFromItsOwnCardOnly(string verb, string stored, string shown)
    {
        var candidate = Seed();
        Grant(candidate.RightId);
        var seen = await CardVersionAsync(candidate.Id);
        Recorder.Force = new CandidateRecordResult(CandidateRecordState.Unavailable, null, GateCodes.Unavailable);
        await DispositionAsync(candidate.Id, verb, seen);
        Recorder.Force = null;
        Store.Mutate(candidate.Id, c => c with { FinishTries = CandidateResumer.MaxTries + 1, StopReason = stored });
        Caller = "colleague";

        var card = await JsonOf(await SendAsync("GET", $"{Queue}/{candidate.Id:D}"));
        var stale = await DispositionAsync(candidate.Id, verb, seen);
        var confirmer = Store.All.Single().DispositionedBy;
        var again = await DispositionAsync(candidate.Id, verb, card.GetProperty("version").GetString());

        card.GetProperty("candidate").GetProperty("status").GetString().Should().Be("finishing");
        card.GetProperty("stopReason").GetString().Should().Be(shown);
        stale.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await ErrorCodeOf(stale)).Should().Be("rules.candidate.conflict");
        confirmer.Should().Be(Person);
        again.StatusCode.Should().Be(HttpStatusCode.OK);
        Store.All.Single().DispositionedBy.Should().Be(Colleague);
        (await JsonOf(await SendAsync("GET", $"{Queue}/{candidate.Id:D}"))).GetProperty("stopReason").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact(DisplayName = "501: the list's owner, band, office, age and page filters reach the store")]
    public async Task TheListFilters_ReachTheStore()
    {
        var response = await SendAsync("GET", $"{Queue}?ownerId={Cand.Reviewer:D}&band=RED&office=us&minAgeDays=0&pageSize=100");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var query = Store.Queries.Should().ContainSingle().Subject;
        query.Should().Match<CandidateQuery>(q => q.Scope == CandidateQueryScope.Open && q.OwnerId == Cand.Reviewer && q.Band == ConfidenceBand.Red
            && q.OfficeCode == "US" && q.PageSize == ReviewQueueService.ScanBudget && q.ReceivedOnOrBefore == DateOnly.FromDateTime(DateTime.UtcNow));
    }

    [Theory(DisplayName = "501: a list filter or page out of bounds is 400 with a stable code and the store is not asked")]
    [InlineData("pageSize=0", "rules.review.invalid_request")]
    [InlineData("pageSize=101", "rules.review.invalid_request")]
    [InlineData("pageSize=ten", "rules.review.invalid_request")]
    [InlineData("band=green", "rules.review.invalid_request")]
    [InlineData("office=USA", "rules.review.invalid_request")]
    [InlineData("minAgeDays=-1", "rules.review.invalid_request")]
    [InlineData("minAgeDays=36501", "rules.review.invalid_request")]
    [InlineData("ownerId=nobody", "rules.review.invalid_request")]
    public async Task ABadListQuery_Is400(string query, string code)
    {
        var response = await SendAsync("GET", $"{Queue}?{query}");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorCodeOf(response)).Should().Be(code);
        Store.Queries.Should().BeEmpty();
    }

    [Theory(DisplayName = "501: a continuation the store did not issue, or an oversized one, is 400 rules.review.invalid_continuation")]
    [InlineData(20)]
    [InlineData(4097)]
    public async Task ABadContinuation_Is400(int length)
    {
        var response = await SendAsync("GET", $"{Queue}?continuation={new string('x', length)}");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorCodeOf(response)).Should().Be("rules.review.invalid_continuation");
    }

    [Theory(DisplayName = "501: a correct or reassign request that says nothing usable is 400 and nothing is written")]
    [InlineData("correct", null, "rules.review.invalid_request")]
    [InlineData("correct", "{\"version\":\"1\"}", "rules.candidate.correction_invalid")]
    [InlineData("correct", "{\"facts\":[null]}", "rules.review.invalid_request")]
    [InlineData("correct", "{\"facts\":[{\"name\":\"Not A Name\",\"value\":\"x\",\"span\":{\"sourceRef\":\"email:50000000-0000-4000-8000-0000000000e1\",\"start\":0,\"length\":1}}]}", "rules.review.invalid_request")]
    [InlineData("reassign", "{}", "rules.review.invalid_request")]
    [InlineData("reassign", "{\"ownerId\":\"00000000-0000-0000-0000-000000000000\"}", "rules.review.invalid_request")]
    public async Task ABadDispositionBody_Is400(string verb, string? body, string code)
    {
        var candidate = Seed();
        Grant(candidate.RightId);
        var request = new HttpRequestMessage(HttpMethod.Post, $"{Queue}/{candidate.Id:D}/{verb}")
        {
            Content = body is null ? null : new StringContent(body, System.Text.Encoding.UTF8, "application/json"),
        };
        request.Headers.Add(EventsAuthzTestAuthHandler.CallerHeader, "1");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "caller-token");

        var response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorCodeOf(response)).Should().Be(code);
        NothingWritten();
    }
}

/// <summary>Gives the test host's caller the tenant claim, and a colleague their own object id.</summary>
file sealed class CallerClaims(Func<string> caller) : IClaimsTransformation
{
    public Task<ClaimsPrincipal> TransformAsync(ClaimsPrincipal principal)
    {
        var objectId = caller() == "colleague" ? "6f0c1a52-0000-4000-8000-000000000501" : principal.FindFirst("oid")?.Value;
        var claims = new[] { new Claim("oid", objectId!), new Claim("tid", "11111111-2222-3333-4444-555555555555") };
        return Task.FromResult(new ClaimsPrincipal(new ClaimsIdentity(claims, "test")));
    }
}

/// <summary>
/// spaarke-rules-engine-r1 task 501: <c>GET /api/rules/review-queue/labelled-examples</c> behind the real host: the "SystemAdmin" policy and the
/// docketing administrator marker (task 418).
/// </summary>
public sealed class ReviewQueueExportAuthTests : IClassFixture<RulesHostFixture>
{
    private const string Url = "/api/rules/review-queue/labelled-examples";

    private readonly RulesHostFixture _fixture;

    public ReviewQueueExportAuthTests(RulesHostFixture fixture)
    {
        _fixture = fixture;
        _fixture.ResetRules();
    }

    [Fact(DisplayName = "501 AC6: an anonymous caller is 401 on the export")]
    public async Task Anonymous_Is401()
    {
        using var client = _fixture.CreateAnonymous();

        var response = await client.GetAsync(Url);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact(DisplayName = "501 AC6: a caller who is not a platform administrator is 403 on the export")]
    public async Task AUser_Is403()
    {
        using var client = _fixture.CreateCaller(["User"]);

        var response = await client.GetAsync(Url);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact(DisplayName = "501: a platform administrator without the docketing privilege is 403 on the export")]
    public async Task AnAdministratorWithoutTheDocketingPrivilege_Is403()
    {
        _fixture.Probe.Answer = CallerPrivilegeAnswer.NotHeld;
        using var client = _fixture.CreateCaller(["SystemAdmin"]);

        var response = await client.GetAsync(Url);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await response.Content.ReadAsStringAsync()).Should().Contain(Sprk.Bff.Api.Services.Rules.Admin.DocketingAdminMarker.NotDocketingAdministrator);
    }

    [Fact(DisplayName = "501: a docketing administrator with no candidate store registered gets 503, never an empty export")]
    public async Task WithTheStandInStore_Is503()
    {
        using var client = _fixture.CreateCaller(["SystemAdmin"]);

        var response = await client.GetAsync(Url);

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        var body = await response.Content.ReadAsStringAsync();
        body.Should().Contain(GateCodes.Unavailable).And.NotContain("\"examples\"");
    }

    [Fact(DisplayName = "501 AC4: a docketing administrator exports the corrected candidates as labelled examples, in known words only")]
    public async Task ADocketingAdministrator_GetsTheExamples()
    {
        (await _fixture.Rig.ImportAsync()).Outcome.Should().Be(ReleaseImportOutcome.Applied);
        var candidate = Cand.Candidate(Cand.Signal(facts: [Cand.Fact("assetNumber", "7654321"), Cand.Fact("notDeclared", "x")]));
        var store = Corrected(candidate);
        _fixture.Candidates = store;
        using var client = _fixture.CreateCaller(["SystemAdmin"]);

        var response = await client.GetAsync(Url);
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        store.Queries.Should().ContainSingle("the export read the test's store");
        var example = JsonDocument.Parse(body).RootElement.GetProperty("examples").EnumerateArray().Should().ContainSingle().Subject;
        example.GetProperty("changedFields").EnumerateArray().Select(f => f.GetString()).Should().Equal("officeDate");
        example.GetProperty("actionTypeCode").GetString().Should().Be(Cand.Code);
        example.GetProperty("factNames").EnumerateArray().Select(f => f.GetString()).Should().Equal("assetNumber", "unknown");
        body.Should().NotContain("7654321").And.NotContain("notDeclared")
            .And.NotContain(candidate.Id.ToString("D")).And.NotContain(candidate.RightId.ToString("D"));
    }

    [Fact(DisplayName = "501: with no rules release to read the export is 503, never an unchecked one")]
    public async Task WithNoRelease_TheExportIs503()
    {
        var store = Corrected(Cand.Candidate());
        _fixture.Candidates = store;
        using var client = _fixture.CreateCaller(["SystemAdmin"]);

        var response = await client.GetAsync(Url);
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable, body);
        store.Queries.Should().ContainSingle("the export read the test's store");
        body.Should().Contain(GateCodes.Unavailable).And.NotContain("\"examples\"");
    }

    private static InMemoryCandidateStore Corrected(DocketCandidate candidate)
    {
        var store = new InMemoryCandidateStore();
        store.Put(candidate with
        {
            State = CandidateState.Corrected,
            Original = candidate,
            OfficeDate = candidate.OfficeDate.AddDays(1),
        });
        return store;
    }
}

/// <summary>
/// spaarke-rules-engine-r1 task 500b: <c>GET /api/rules/review-queue/attention</c> behind the real host: gated like the labelled examples, and each case by the
/// caller's access to its right.
/// </summary>
public sealed class ReviewQueueAttentionAuthTests : IClassFixture<RulesHostFixture>
{
    private const string Url = "/api/rules/review-queue/attention";

    private readonly RulesHostFixture _fixture;

    public ReviewQueueAttentionAuthTests(RulesHostFixture fixture)
    {
        _fixture = fixture;
        _fixture.ResetRules();
    }

    [Theory(DisplayName = "500b must-fire: only a platform administrator with the docketing privilege opens the attention list")]
    [InlineData("anonymous", HttpStatusCode.Unauthorized)]
    [InlineData("user", HttpStatusCode.Forbidden)]
    [InlineData("administrator without the privilege", HttpStatusCode.Forbidden)]
    public async Task OnlyADocketingAdministrator_OpensIt(string who, HttpStatusCode expected)
    {
        var store = new InMemoryCandidateStore();
        var candidate = Guid.NewGuid();
        store.RegisterCases.Add(new CandidateCase(candidate, CandidateCaseKind.Deleted, null, Cand.Right));
        _fixture.Candidates = store;
        if (who == "administrator without the privilege")
            _fixture.Probe.Answer = CallerPrivilegeAnswer.NotHeld;
        using var client = who switch
        {
            "anonymous" => _fixture.CreateAnonymous(),
            "user" => _fixture.CreateCaller(["User"]),
            _ => _fixture.CreateCaller(["SystemAdmin"]),
        };

        var response = await client.GetAsync(Url);

        response.StatusCode.Should().Be(expected);
        (await response.Content.ReadAsStringAsync()).Should().NotContain(candidate.ToString("D"));
    }

    [Fact(DisplayName = "500b: a docketing administrator with no candidate store registered gets 503, never an empty list")]
    public async Task WithTheStandInStore_Is503()
    {
        using var client = _fixture.CreateCaller(["SystemAdmin"]);

        var response = await client.GetAsync(Url);

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await response.Content.ReadAsStringAsync()).Should().Contain(GateCodes.Unavailable).And.NotContain("\"cases\"");
    }

    [Fact(DisplayName = "502: an office answer that waits is answered with its candidate id written as null, and with the kind and the right only")]
    public async Task AnOfficeAnswerThatWaits_HasANullCandidateId()
    {
        _fixture.Candidates = new InMemoryCandidateStore();
        _fixture.CandidateAccess = new FakeCandidateAccess();
        var right = Guid.NewGuid();
        using var client = _fixture.CreateCaller(["SystemAdmin"]);
        await using var scope = _fixture.Services.CreateAsyncScope();
        var lists = scope.ServiceProvider.GetRequiredService<ConnectorCursorStore>();
        await lists.WriteUnwrittenAsync("uspto-odp", [new ConnectorUnwritten(right, "0123456789abcdef", DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-9))], CancellationToken.None);
        try
        {
            var response = await client.GetAsync(Url);
            var body = await response.Content.ReadAsStringAsync();

            response.StatusCode.Should().Be(HttpStatusCode.OK, body);
            JsonDocument.Parse(body).RootElement.GetProperty("cases").GetRawText().Should()
                .Be($"[{{\"candidateId\":null,\"kind\":\"officeAnswerWaiting\",\"reason\":null,\"rightId\":\"{right:D}\"}}]");
        }
        finally
        {
            await lists.WriteUnwrittenAsync("uspto-odp", [], CancellationToken.None);
        }
    }

    [Theory(DisplayName = "500b must-fire: a page size or continuation the route does not take is 400")]
    [InlineData("?pageSize=0")]
    [InlineData("?pageSize=101")]
    [InlineData("?continuation=not-one-of-ours")]
    public async Task ABadPage_Is400(string query)
    {
        _fixture.Candidates = new InMemoryCandidateStore();
        using var client = _fixture.CreateCaller(["SystemAdmin"]);

        (await client.GetAsync(Url + query)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact(DisplayName = "500b: a docketing administrator with nothing to look at gets an empty list")]
    public async Task ADocketingAdministrator_GetsTheList()
    {
        _fixture.Candidates = new InMemoryCandidateStore();
        using var client = _fixture.CreateCaller(["SystemAdmin"]);

        var response = await client.GetAsync(Url);
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        JsonDocument.Parse(body).RootElement.GetProperty("cases").EnumerateArray().Should().BeEmpty();
        JsonDocument.Parse(body).RootElement.GetProperty("notAllShown").GetBoolean().Should().BeFalse();
    }
}
