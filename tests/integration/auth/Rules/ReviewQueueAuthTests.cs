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
using Sprk.Bff.Api.Api.Rules;
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Events;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Services.Rules.Intake.ReviewQueue;
using Sprk.Bff.Api.Services.Rules.Store;
using Sprk.Bff.Api.Tests.Api.Events;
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

    private static object? BodyFor(string verb) => verb switch
    {
        "correct" => new { officeDate = "2026-12-03" },
        "reassign" => new { ownerId = Cand.Reviewer },
        _ => null,
    };

    private Task<HttpResponseMessage> DispositionAsync(Guid id, string verb) => SendAsync("POST", $"{Queue}/{id:D}/{verb}", BodyFor(verb));

    private DocketCandidate Seed(
        Guid? right = null, ConfidenceBand band = ConfidenceBand.Yellow, Guid? owner = null, IReadOnlyList<ExtractedFact>? facts = null)
    {
        var candidate = Cand.Candidate(Cand.Signal(right: right, facts: facts)) with { Band = band, OwnerId = owner };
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
        foreach (var verb in new[] { "confirm", "correct" })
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
        { "POST", "/{id}/confirm" },
        { "POST", "/{id}/correct" },
        { "POST", "/{id}/reassign" },
        { "POST", "/{id}/dismiss" },
    };

    public static TheoryData<string> Verbs() => new() { "confirm", "correct", "reassign", "dismiss" };

    private Task<HttpResponseMessage> RouteAsync(string method, string route, Guid id, bool authenticated = true) =>
        SendAsync(method, Queue + route.Replace("{id}", id.ToString("D")), method == "POST" ? BodyFor(route[(route.LastIndexOf('/') + 1)..]) : null, authenticated);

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
        moved.StatusCode.Should().Be(HttpStatusCode.OK);
        (await JsonOf(moved)).GetProperty("ownerId").GetGuid().Should().Be(Cand.Reviewer);
        Store.All.Single().OwnerId.Should().Be(Cand.Reviewer);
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
        card.GetProperty("candidate").GetProperty("status").GetString().Should().Be("finishing");
        list.GetProperty("items").EnumerateArray().Single().GetProperty("status").GetString().Should().Be("finishing");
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

    [Fact(DisplayName = "501: a correction may type a value with no span; only the person who typed it sees it and may finish the candidate")]
    public async Task ATypedValue_IsTheTypistsOwn()
    {
        var candidate = Seed();
        Grant(candidate.RightId);
        Recorder.Force = new CandidateRecordResult(CandidateRecordState.Unavailable, null, GateCodes.Unavailable);

        var corrected = await SendAsync("POST", $"{Queue}/{candidate.Id:D}/correct", new { facts = new[] { new { name = "baseDate", value = "2026-11-30" } } });
        var typist = (await CardFactsAsync(candidate.Id)).Single();
        Recorder.Force = null;
        Caller = "colleague";
        var colleague = (await CardFactsAsync(candidate.Id)).Single();
        var refused = await DispositionAsync(candidate.Id, "confirm");
        Caller = "internal";
        var finished = await DispositionAsync(candidate.Id, "confirm");

        corrected.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable, "the correction is stored; the recording is what did not answer");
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

    [Fact(DisplayName = "501: the list's owner, band, office, age and page filters reach the store")]
    public async Task TheListFilters_ReachTheStore()
    {
        var response = await SendAsync("GET", $"{Queue}?ownerId={Cand.Reviewer:D}&band=RED&office=us&minAgeDays=0&pageSize=100");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var query = Store.Queries.Should().ContainSingle().Subject;
        query.Should().Match<CandidateQuery>(q => q.Scope == CandidateQueryScope.Open && q.OwnerId == Cand.Reviewer && q.Band == ConfidenceBand.Red
            && q.OfficeCode == "US" && q.PageSize == 100 && q.ReceivedOnOrBefore == DateOnly.FromDateTime(DateTime.UtcNow));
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
    [InlineData("correct", "{}", "rules.candidate.correction_invalid")]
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
