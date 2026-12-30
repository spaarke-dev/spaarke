using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Ip;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Tests.Shared.Ip;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Sprk.Bff.Api.Tests.TestInfrastructure.SharedHost;
using Xunit;

namespace Sprk.Bff.Api.Tests.Contract.Api.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 036 (FR-19, NFR-02): the family wizard's routes and preview service. The preview runs on the REAL seeded
/// reference data behind a fake of the caller's Dataverse client (<see cref="IpWizardDataverse"/>, the module boundary ADR-038 allows to
/// mock) and a mock of the mapping-profile read; the hosted cases run the production routes through <see cref="CustomWebAppFactory"/>:
/// 401 without a token, 403 for a caller who is not an internal user, the shape filter's 400, the family filter's 403 (the commit's gate refusal is the same body), and the commit's 201/200 answer (task 037b b2b).
/// </summary>
/// <remarks>
/// Scope (one justification line, per the task's test-scope criterion): the stated contract (no write, the 20-office timing, the run id,
/// the engine seam with and without an engine) and the named negatives (401, 403, 400), plus the hosted 200 (the routes reach the service
/// through DI) and a failing engine (the ownership split's "still succeeds" must also hold when the engine errors, not only when it is absent).
/// </remarks>
public class IpFamilyWizardEndpointsContractTests
    : SharedHostTest<IpFamilyWizardEndpointsContractTests.WizardHostFixture>, IClassFixture<IpFamilyWizardEndpointsContractTests.WizardHostFixture>
{
    private static readonly Guid Family = Guid.Parse("a0360000-0000-4000-8000-0000000000f1");
    private static readonly Guid Pct = Guid.Parse("a0360000-0000-4000-8000-0000000000f2");

    private readonly WizardHostFixture _factory;

    public IpFamilyWizardEndpointsContractTests(WizardHostFixture factory) : base(factory) => _factory = factory;

    /// <summary>One BFF host for the class (bff-test-host-sharing-r1): the caller's client and the access probe are slots each test sets.</summary>
    public sealed class WizardHostFixture : CustomWebAppFactory, ISharedHostFixture
    {
        public WizardHostFixture()
        {
            SharedHost = new SharedHostFixture(GetType());
            UserSlot = SharedHost.CreateSlot<IDataverseUserClient>();
            ProbeSlot = SharedHost.CreateSlot<CallerRecordAccessProbe>();
            AppSlot = SharedHost.CreateSlot<IGenericEntityService>();
            SharedHost.Register(() => CallerKind = StepZeroCallerKind.FlagFalse);
        }

        public SharedHostFixture SharedHost { get; }

        public Slot<IDataverseUserClient> UserSlot { get; }

        public Slot<CallerRecordAccessProbe> ProbeSlot { get; }

        /// <summary>The application's Dataverse (task 037b K7: the preview reads filing types and offices as the app).</summary>
        public Slot<IGenericEntityService> AppSlot { get; }

        /// <summary>Who the signed-in caller is, for the shared internal-caller filter; internal again before every test.</summary>
        public StepZeroCallerKind CallerKind { get; set; }

        /// <summary>The stated caller, with the lookups the filter made.</summary>
        public StatedCaller Caller { get; private set; } = null!;

        protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton<IDataverseUserClient>(UserSlot.Proxy);
                services.AddTransient<CallerRecordAccessProbe>(_ => ProbeSlot.Current);
                services.AddSingleton<IGenericEntityService>(AppSlot.Proxy);
                Caller = StatedCaller.Register(services, normaliseOid: true, kindSource: () => CallerKind);
            });
        }
    }

    // =====================================================================================
    // The routes as hosted: 401, 400, 403, 200; the commit's 201/200
    // =====================================================================================

    [Theory]
    [InlineData("/api/ip/family-wizard/preview")]
    [InlineData("/api/ip/family-wizard/commit")]
    public async Task BothRoutes_WithoutAuthentication_Return401(string url)
    {
        var response = await _factory.CreateClient().PostAsJsonAsync(url, Body("pct-national-phase", "US"));

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public void TheTwoRoutes_ArePostRoutes_InTheAuthorizedGroup()
    {
        var endpoints = _factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText!.StartsWith("/api/ip/family-wizard/", StringComparison.Ordinal)).ToList();

        endpoints.Select(e => e.RoutePattern.RawText).Should().BeEquivalentTo("/api/ip/family-wizard/preview", "/api/ip/family-wizard/commit");
        endpoints.Should().OnlyContain(e => e.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.SequenceEqual(new[] { "POST" })
                                            && e.Metadata.GetOrderedMetadata<IAuthorizeData>().Any());
    }

    [Theory]
    [InlineData(StepZeroCallerKind.FlagTrue)]
    [InlineData(StepZeroCallerKind.NoSystemUserRow)]
    [InlineData(StepZeroCallerKind.LookupFault)]
    public async Task BothRoutes_ForACallerWhoIsNotAnInternalUser_Return403_EvenForAMalformedRequest_AndNothingIsReadOrWritten(StepZeroCallerKind kind)
    {
        var user = Scenario();
        var probe = new CallerRecordAccessProbeDouble();
        probe.Answer("sprk_ipfamilies", Family, AccessRights.Read);
        var client = HostedClient(user, probe);
        _factory.CallerKind = kind;

        foreach (var route in new[] { "/api/ip/family-wizard/preview", "/api/ip/family-wizard/commit" })
        {
            foreach (var action in new[] { "pct-national-phase", "madrid-designation" })
                await _factory.Caller.AssertRefusedAsync(await client.PostAsJsonAsync(route, Body(action, "US")), kind, uniformNotFound: false);
        }

        user.Reads.Should().BeEmpty();
        user.AppReads.Should().BeEmpty();
        user.Writes.Should().BeEmpty();
        probe.Calls.Should().BeEmpty();

        _factory.CallerKind = StepZeroCallerKind.FlagFalse;
        (await client.PostAsJsonAsync("/api/ip/family-wizard/preview", Body("pct-national-phase", "US"))).StatusCode
            .Should().Be(HttpStatusCode.OK, "the control: an internal user's same request is answered");
    }

    [Fact]
    public async Task AnUnknownAction_Is400_BeforeAnyRead_EvenForACallerWhoCannotReadTheFamily()
    {
        var user = Scenario();
        var probe = new CallerRecordAccessProbeDouble();
        probe.Answer("sprk_ipfamilies", Family, AccessRights.None);
        var client = HostedClient(user, probe);

        var response = await client.PostAsJsonAsync("/api/ip/family-wizard/preview", Body("madrid-designation", "US"));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errorCode").GetString().Should().Be(IpErrorCodes.WizardRequestInvalid);
        user.Reads.Should().BeEmpty("the shape filter answers before the family filter reads the basis right");
    }

    [Fact]
    public async Task ACallerWhoCannotReadTheBasisRightsFamily_Gets403_TheSameAsForARightTheyCannotRead_AndNothingMoreIsRead()
    {
        var deniedFamily = Scenario();
        var familyProbe = new CallerRecordAccessProbeDouble();
        familyProbe.Answer("sprk_ipfamilies", Family, AccessRights.None);
        var deniedResponse = await HostedClient(deniedFamily, familyProbe).PostAsJsonAsync("/api/ip/family-wizard/preview", Body("pct-national-phase", "US"));

        var hiddenRight = Scenario();
        hiddenRight.Hidden.Add(Pct);
        var readProbe = new CallerRecordAccessProbeDouble();
        readProbe.Answer("sprk_ipfamilies", Family, AccessRights.Read);
        var hiddenResponse = await HostedClient(hiddenRight, readProbe).PostAsJsonAsync("/api/ip/family-wizard/preview", Body("pct-national-phase", "US"));

        deniedResponse.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        hiddenResponse.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var denied = await deniedResponse.Content.ReadFromJsonAsync<JsonElement>();
        var hidden = await hiddenResponse.Content.ReadFromJsonAsync<JsonElement>();
        denied.GetProperty("detail").GetString().Should().Be(hidden.GetProperty("detail").GetString(), "a denied family and an unreadable right are one answer");
        deniedFamily.Reads.Should().ContainSingle("only the filter's read of the basis right's family").Which.Should().StartWith("sprk_iprights?");
    }

    [Fact]
    public async Task TheCommit_ForACallerWhoCannotReadTheFamily_IsTheUniform403_TheGateRefusalsBody_AndWritesNothing()
    {
        // Task 037b b2b: the route filter's 403 and the commit's own gate refusal (IpWizardCallerGate.Refusal) are one answer.
        var user = Scenario();
        var probe = new CallerRecordAccessProbeDouble();
        probe.Answer("sprk_ipfamilies", Family, AccessRights.None);

        var response = await HostedClient(user, probe).PostAsJsonAsync("/api/ip/family-wizard/commit", Body("pct-national-phase", "US"));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        var gate = (IStatusCodeHttpResult)IpWizardCallerGate.Refusal("trace");
        gate.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
        var gateBody = JsonSerializer.SerializeToElement(((IValueHttpResult)IpWizardCallerGate.Refusal("trace")).Value);
        problem.GetProperty("detail").GetString().Should().Be(gateBody.GetProperty("detail").GetString());
        problem.GetProperty("title").GetString().Should().Be(gateBody.GetProperty("title").GetString());
        user.Writes.Should().BeEmpty();
    }

    [Fact]
    public void TheCommitsAnswer_Is201WhenThisCallCreatedAMember_200OtherwiseAndForAnAlreadyCreatedRun_AndARefusalAsItIs()
    {
        var run = Guid.NewGuid().ToString("D");
        var created = new IpFamilyWizardCommitResult(run, Family, IpWizardJobState.LinksPending,
            [new(0, run + "|k", IpWizardCommitMemberStatus.Created, Guid.NewGuid(), null), new(1, run + "|j", IpWizardCommitMemberStatus.Refused, null, IpErrorCodes.CheckFailed)]);
        var planned = created with { Members = [new(0, run + "|k", IpWizardCommitMemberStatus.Planned, Guid.NewGuid(), "ip_required_fact_missing")] };
        var again = created with { JobState = IpWizardJobState.Completed, Members = [new(0, run + "|k", IpWizardCommitMemberStatus.AlreadyCreated, Guid.NewGuid(), null)] };

        IpFamilyWizardEndpoints.ResultOf(created).Should().BeAssignableTo<IStatusCodeHttpResult>().Which.StatusCode.Should().Be(StatusCodes.Status201Created);
        IpFamilyWizardEndpoints.ResultOf(planned).Should().BeAssignableTo<IStatusCodeHttpResult>().Which.StatusCode.Should().Be(StatusCodes.Status201Created);
        IpFamilyWizardEndpoints.ResultOf(again).Should().BeOfType<Ok<IpFamilyWizardCommitResult>>();
        var refusal = IpWizardCallerGate.Refusal("trace");
        IpFamilyWizardEndpoints.ResultOf(IpFamilyWizardCommitResult.RefusedWith(refusal)).Should().BeSameAs(refusal);

        // The body: runId, familyId, jobState and members (index, runKey, status, rightId, errorCode); never the failure or run row content.
        var body = JsonSerializer.SerializeToElement(created, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        body.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo("runId", "familyId", "jobState", "members");
        body.GetProperty("members")[0].EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo("index", "runKey", "status", "rightId", "errorCode");
    }

    [Fact]
    public async Task ACallerWhoCanReadTheFamily_GetsThePreviewThroughTheHostedRoute()
    {
        var user = Scenario();
        var probe = new CallerRecordAccessProbeDouble();
        probe.Answer("sprk_ipfamilies", Family, AccessRights.Read);

        var response = await HostedClient(user, probe).PostAsJsonAsync("/api/ip/family-wizard/preview", Body("pct-national-phase", "US", "EP"));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("members").EnumerateArray().Select(m => m.GetProperty("filingTypeCode").GetString())
            .Should().Equal("US-PAT-NS", "EP-PAT-EPCT");
        user.Writes.Should().BeEmpty();
    }

    // =====================================================================================
    // The service: no write, NFR-02 timing, run id, the engine seam
    // =====================================================================================

    [Fact]
    public async Task TheTwentyOfficeFixturePreview_CompletesWithin3Seconds_WithRealisticReadLatency_AndWritesNothing()
    {
        var fixture = PctFixture();
        var offices = fixture["expectedMembers"]!.AsArray().Select(m => m!["office"]!.GetValue<string>()).ToArray();
        var user = Scenario(offices);
        user.Latency = TimeSpan.FromMilliseconds(150);
        var mappings = Mappings(TimeSpan.FromMilliseconds(150));

        var clock = Stopwatch.StartNew();
        var preview = Ok(await Service(user, mappings.Object).PreviewAsync(Request("pct-national-phase", offices), "trace-036", default));
        clock.Stop();

        clock.Elapsed.Should().BeLessThanOrEqualTo(TimeSpan.FromSeconds(3), "NFR-02: a preview of 20 members in 3 s");
        preview.Members.Should().HaveCount(20).And.OnlyContain(m => m.Status == IpWizardMemberStatus.Ready);
        preview.Members.Select(m => m.FilingTypeCode).Should().Equal(
            fixture["expectedMembers"]!.AsArray().Select(m => m!["filingType"]!.GetValue<string>()));
        preview.Members.Should().OnlyContain(m => m.Inventors.Count == 1 && m.Owners.Count == 1 && m.CopiedFields.Count == 1);
        user.Writes.Should().BeEmpty("the preview writes nothing");
        mappings.Invocations.Should().OnlyContain(i => i.Method.Name.StartsWith("Get", StringComparison.Ordinal), "the mapping read is a read");
    }

    [Fact]
    public async Task ThePreview_NamesNoFieldThatIsNeverCopiedFromARight()
    {
        var mappings = Mappings(also:
        [
            new() { Name = "flag", SourceField = "sprk_issecure", TargetField = "sprk_isdivisional" },
            new() { Name = "values", SourceField = " SPRK_FamilyValues", TargetField = "sprk_notes" },
            new() { Name = "stage", SourceField = "sprk_stageid", TargetField = "sprk_stagewas" },
        ]);

        var preview = Ok(await Service(Scenario(), mappings.Object).PreviewAsync(Request("pct-national-phase", "US"), "trace-036", default));

        preview.Members.Single().CopiedFields.Select(f => f.TargetColumn).Should().Equal("sprk_name", "sprk_stagewas");
    }

    [Fact]
    public async Task ThePreview_MintsTheRunId_IssuesARunToken_NeverEchoesAClientRunId_AndKeepsTheRunForItsOwnToken()
    {
        // Task 037b b2a (uac-r2 run token): the run id is the server's; a client-named run id is not read; the token binds the run.
        var user = Scenario();
        var service = Service(user, Mappings().Object);
        var given = Guid.NewGuid().ToString("D");

        var issued = Ok(await service.PreviewAsync(Request("pct-national-phase", "US"), "trace-036", default));
        var named = Ok(await service.PreviewAsync(Request("pct-national-phase", "US") with { RunId = given }, "trace-036", default));
        var again = Ok(await service.PreviewAsync(Request("pct-national-phase", "US"), "trace-036", default));
        var kept = Ok(await service.PreviewAsync(Request("pct-national-phase", "US") with { RunToken = issued.RunToken }, "trace-036", default));
        var forged = Ok(await service.PreviewAsync(Request("pct-national-phase", "US") with { RunToken = issued.RunToken[..^4] + "AAAA" }, "trace-036", default));

        Guid.TryParse(issued.RunId, out var run).Should().BeTrue();
        run.Should().NotBe(Guid.Empty);
        issued.RunToken.Should().NotBeNullOrWhiteSpace().And.NotContain(issued.RunId, "the token is opaque");
        again.RunId.Should().NotBe(issued.RunId, "each new run gets its own id");
        named.RunId.Should().NotBe(given, "a run id the client names is never authoritative");
        named.Members.Single().RunKey.Should().NotStartWith(given + "|");
        kept.RunId.Should().Be(issued.RunId, "a later preview of the run with its own token keeps the run");
        RunTokens.TryRead(kept.RunToken)!.RunId.Should().Be(run);
        forged.RunId.Should().NotBe(issued.RunId, "a tampered token binds nothing: a new run is minted");
    }

    [Fact]
    public async Task ThePreview_ARunTokenForTheSameFamilyBasisAndAction_ButChangedInputs_MintsANewRun()
    {
        // Task 037b, uac-r2 b2a review F1: the run id is kept only when the inputs hash is the token's too.
        var service = Service(Scenario(), Mappings().Object);
        var issued = Ok(await service.PreviewAsync(Request("pct-national-phase", "US"), "trace-036", default));

        var changed = Ok(await service.PreviewAsync(Request("pct-national-phase", "US", "CN") with { RunToken = issued.RunToken }, "trace-036", default));
        var otherFacts = Ok(await service.PreviewAsync(
            new IpFamilyWizardRequest(Pct, "pct-national-phase", [new IpFamilyWizardMemberRequest("US", new Dictionary<string, string?> { ["entitySize"] = "micro" })], RunToken: issued.RunToken),
            "trace-036", default));

        changed.RunId.Should().NotBe(issued.RunId, "another member is another run");
        changed.Members.Should().OnlyContain(m => m.RunKey!.StartsWith(changed.RunId + "|", StringComparison.Ordinal), "the members are keyed to the new run");
        otherFacts.RunId.Should().NotBe(issued.RunId, "another fact value is another run");
    }

    public static TheoryData<string> ForeignTokens() => new() { "another family", "another basis right", "another action" };

    [Theory]
    [MemberData(nameof(ForeignTokens))]
    public async Task ThePreview_AValidTokenForAnotherFamilyBasisOrAction_WithTheSameInputsHash_MintsANewRun(string because)
    {
        // Task 037b, uac-r2 b2a review F3.1: each comparison of the keep rule, on its own (the token's hash is the request's).
        var service = Service(Scenario(), Mappings().Object);
        var issued = Ok(await service.PreviewAsync(Request("pct-national-phase", "US"), "trace-036", default));
        var payload = RunTokens.TryRead(issued.RunToken)!;
        var foreign = because switch
        {
            "another family" => payload with { FamilyId = Guid.NewGuid() },
            "another basis right" => payload with { BasisRightId = Guid.NewGuid() },
            "another action" => payload with { Action = "divisional" },
            _ => throw new ArgumentOutOfRangeException(nameof(because)),
        };

        var preview = Ok(await service.PreviewAsync(Request("pct-national-phase", "US") with { RunToken = RunTokens.Issue(foreign).Token }, "trace-036", default));

        preview.RunId.Should().NotBe(issued.RunId, because);
    }

    [Fact]
    public async Task ThePreview_SaysWhenItsRunTokenStopsBinding_AboutAnHourOn()
    {
        // Task 037b, uac-r2 b2a review K6.
        var before = DateTimeOffset.UtcNow;

        var preview = Ok(await Service(Scenario(), Mappings().Object).PreviewAsync(Request("pct-national-phase", "US"), "trace-036", default));

        preview.RunTokenExpiresOn.Should().BeOnOrAfter(before + IpWizardRunTokenProtector.Lifetime)
            .And.BeOnOrBefore(DateTimeOffset.UtcNow + IpWizardRunTokenProtector.Lifetime);
    }

    [Fact]
    public async Task ThePreview_ReadsFilingTypesAndOffices_AsTheApplication_SoACallerWithoutReferenceReadGetsTheSameHash()
    {
        // Task 037b, uac-r2 b2a review K7: reference data that decides the inputs hash is read as the app.
        var full = Scenario();
        var limited = Scenario();
        foreach (var set in new[] { "sprk_ipfilingtype_refs", "sprk_countryregion_refs" })
        {
            foreach (var row in limited.Rows(set))
                limited.Hidden.Add(Guid.Parse(row[set == "sprk_ipfilingtype_refs" ? "sprk_ipfilingtype_refid" : "sprk_countryregion_refid"]!.GetValue<string>()));
        }

        var a = Ok(await Service(full, Mappings().Object).PreviewAsync(Request("pct-national-phase", "US", "EP"), "trace-036", default));
        var b = Ok(await Service(limited, Mappings().Object).PreviewAsync(Request("pct-national-phase", "US", "EP"), "trace-036", default));

        b.Members.Select(m => (m.FilingTypeId, m.MemberKey)).Should().Equal(a.Members.Select(m => (m.FilingTypeId, m.MemberKey)));
        RunTokens.TryRead(b.RunToken)!.InputsHash.Should().Be(RunTokens.TryRead(a.RunToken)!.InputsHash);
        limited.Reads.Should().NotContain(r => r.StartsWith("sprk_ipfilingtype_refs", StringComparison.Ordinal) || r.StartsWith("sprk_countryregion_refs", StringComparison.Ordinal),
            "the caller's client is not asked for reference data");
        limited.AppReads.Should().BeEquivalentTo(["sprk_ipfilingtype_ref", "sprk_countryregion_ref", "sprk_ipright"]);
    }

    /// <summary>The members are decided on the parent and the filing type each opened right of the family has stored: one the caller's read does not hold, or an
    /// application's read that fails, is a check that could not be completed, never a preview.</summary>
    [Theory]
    [InlineData("_sprk_parentrightid_value")]
    [InlineData("_sprk_filingtypeid_value")]
    [InlineData("the application's read fails")]
    [InlineData("none")]
    public async Task ThePreview_GoesByTheStoredParentAndFilingType_OfTheRightsTheCallerOpened(string what)
    {
        var user = Scenario();
        var there = user.AddRight(Family, "US-PAT-NS", "US", parentId: Pct, lifecycle: 659490001);
        if (what.StartsWith("_sprk", StringComparison.Ordinal))
            user.EmptyForTheCaller.Add((there, what));
        else if (what != "none")
            user.FailAppRead = "sprk_ipright";

        var result = await Service(user, Mappings().Object).PreviewAsync(Request("pct-national-phase", "CN"), "trace-036", default);

        if (what == "none")
        {
            Ok(result);
            return;
        }

        var problem = result.Should().BeOfType<ProblemHttpResult>().Subject;
        if (what.StartsWith("_sprk", StringComparison.Ordinal))
        {
            problem.StatusCode.Should().Be(StatusCodes.Status500InternalServerError);
            problem.ProblemDetails.Extensions["errorCode"].Should().Be(IpErrorCodes.CheckFailed);
        }
        else
        {
            problem.StatusCode.Should().Be(StatusCodes.Status503ServiceUnavailable, "as for every read of the preview that fails");
        }

        JsonSerializer.Serialize(problem.ProblemDetails).Should().NotContain(there.ToString("D"));
        user.Writes.Should().BeEmpty();
    }

    /// <summary>A right of the family the caller can't open changes nothing for them, whatever it has stored.</summary>
    [Fact]
    public async Task ThePreview_IsTheSame_WithAndWithoutARightTheCallerCantOpen()
    {
        var user = Scenario();
        var without = Ok(await Service(user, Mappings().Object).PreviewAsync(Request("pct-national-phase", "US"), "trace-036", default));
        user.Hidden.Add(user.AddRight(Family, "US-PAT-NS", "US", parentId: Pct, lifecycle: 659490001));

        var with = Ok(await Service(user, Mappings().Object).PreviewAsync(Request("pct-national-phase", "US"), "trace-036", default));

        with.Members.Single().Status.Should().Be(IpWizardMemberStatus.Ready);
        JsonSerializer.Serialize(with.Members.Select(m => m with { RunKey = null })).Should().Be(JsonSerializer.Serialize(without.Members.Select(m => m with { RunKey = null })));
    }

    [Fact]
    public async Task WithTheNoEngineDefault_EveryMemberShowsNoTasks_AndThePreviewSucceeds()
    {
        var preview = Ok(await Service(Scenario(), Mappings().Object, new NoEngineTasksPreview())
            .PreviewAsync(Request("pct-national-phase", "US", "CN"), "trace-036", default));

        preview.Members.Should().OnlyContain(m => m.Tasks.Count == 0 && m.Status == IpWizardMemberStatus.Ready);
        preview.Warnings.Should().BeEmpty();
    }

    [Fact]
    public async Task WithAnEngine_EachMemberShowsTheTasksTheEngineReturnsForIt_AndTheEngineCannotAddAMember()
    {
        var engine = new StubEngine();

        var preview = Ok(await Service(Scenario(), Mappings().Object, engine)
            .PreviewAsync(Request("pct-national-phase", "US", "CN", "WO"), "trace-036", default));

        engine.Asked.Should().BeEquivalentTo([$"{Pct:N}|pct-national-entry|US", $"{Pct:N}|pct-national-entry|CN"],
            "a member that cannot be created is not asked about");
        preview.Members[0].Tasks.Should().ContainSingle().Which.Code.Should().Be("PCT.NP.US");
        preview.Members[1].Tasks.Should().ContainSingle().Which.Code.Should().Be("PCT.NP.CN");
        preview.Members[2].Tasks.Should().BeEmpty();
        preview.Members.Should().HaveCount(3, "the engine's answer for a key it was not asked about is ignored");
    }

    [Fact]
    public async Task AnEngineThatFails_LeavesThePreviewStanding_WithAWarning()
    {
        var preview = Ok(await Service(Scenario(), Mappings().Object, new StubEngine { Throw = true })
            .PreviewAsync(Request("pct-national-phase", "US"), "trace-036", default));

        preview.Members.Single().Should().Match<IpFamilyWizardMemberPreview>(m => m.Status == IpWizardMemberStatus.Ready && m.Tasks.Count == 0);
        preview.Warnings.Should().ContainSingle().Which.Code.Should().Be(IpFamilyWizardService.EngineTasksUnavailableCode);
    }

    [Fact]
    public async Task OnlyAClaimedPriorityClaimsOutsideTarget_IsReadForAccess_AnotherLinksTargetCostsNoRead()
    {
        var user = Scenario();
        var claimedTarget = Guid.NewGuid();
        var relatedTarget = Guid.NewGuid();
        user.AddRight(Guid.NewGuid(), "US-PAT-PROV", "US", id: claimedTarget);
        user.AddRight(Guid.NewGuid(), "US-PAT-PROV", "US", id: relatedTarget);
        foreach (var (to, type) in new[] { (claimedTarget, "PRIORITY"), (relatedTarget, "RELATED_SUBJECT_MATTER") })
        {
            user.Add("sprk_iprightlinks", new JsonObject
            {
                ["sprk_iprightlinkid"] = Guid.NewGuid().ToString(),
                ["_sprk_fromrightid_value"] = Pct.ToString(),
                ["_sprk_torightid_value"] = to.ToString(),
                ["_sprk_linktypeid_value"] = user.IdOf("sprk_iplinktype_refs", "sprk_code", type).ToString(),
                ["sprk_claimed"] = true,
            });
        }

        var preview = Ok(await Service(user, Mappings().Object).PreviewAsync(Request("pct-national-phase", "CN"), "trace-036", default));

        user.Reads.Should().Contain(r => r.Contains(claimedTarget.ToString("D"), StringComparison.OrdinalIgnoreCase), "the carried claim's target is checked");
        user.Reads.Should().NotContain(r => r.Contains(relatedTarget.ToString("D"), StringComparison.OrdinalIgnoreCase),
            "a link no member carries is never read, so its failure cannot fail the preview");
        preview.Members.Single().Links.Should().ContainSingle().Which.ToRightId.Should().Be(claimedTarget);
    }

    [Fact]
    public async Task AFailedRead_KeepsTheCallersStatus_AndNeverReturnsAShorterPreview()
    {
        var user = Scenario();
        user.FailRead = ("sprk_ipownerships", DataverseUserResponse.Fail(403, DataverseUserClientErrorCodes.AccessDenied, "no prvReadsprk_ipownership"));

        var result = await Service(user, Mappings().Object).PreviewAsync(Request("pct-national-phase", "US"), "trace-036", default);

        result.Should().BeOfType<ProblemHttpResult>().Which.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
    }

    // =====================================================================================
    // Helpers
    // =====================================================================================

    private HttpClient HostedClient(IpWizardDataverse user, CallerRecordAccessProbe probe)
    {
        _factory.UserSlot.Set(user);
        _factory.ProbeSlot.Set(probe);
        _factory.AppSlot.Set(user.AsApp());
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "test-token");
        return client;
    }

    private static object Body(string action, params string[] offices) =>
        new { basisRightId = Pct, action, members = offices.Select(o => new { office = o }).ToArray() };

    private static IpFamilyWizardRequest Request(string action, params string[] offices) =>
        new(Pct, action, offices.Select(o => new IpFamilyWizardMemberRequest(o)).ToList());

    /// <summary>The PCT fixture's family: the PCT right, its family inventor link and ownership row, over the seeded reference data.</summary>
    private static IpWizardDataverse Scenario(params string[] extraOffices)
    {
        var user = IpWizardDataverse.WithSeed(extraOffices);
        user.AddRight(Family, "WO-PAT-PCT", "WO", lifecycle: 659490001, id: Pct);
        user.Add("sprk_ipinventorlinks", new JsonObject
        {
            ["sprk_ipinventorlinkid"] = Guid.NewGuid().ToString(),
            ["_sprk_familyid_value"] = Family.ToString(),
            ["_sprk_rightid_value"] = null,
            ["_sprk_inventorid_value"] = Guid.NewGuid().ToString(),
            ["sprk_sortorder"] = 1,
            ["sprk_asfiledname"] = "Fixture Inventor Four",
        });
        user.Add("sprk_ipownerships", new JsonObject
        {
            ["sprk_ipownershipid"] = Guid.NewGuid().ToString(),
            ["_sprk_familyid_value"] = Family.ToString(),
            ["_sprk_rightid_value"] = null,
            ["_sprk_organizationid_value"] = Guid.NewGuid().ToString(),
            ["sprk_ownershiprole"] = 659490000,
            ["sprk_sharepercent"] = 100,
            ["sprk_fromdate"] = "2025-01-15",
        });
        return user;
    }

    private static Mock<IFieldMappingDataverseService> Mappings(TimeSpan? latency = null, params FieldMappingRuleEntity[] also)
    {
        var mappings = new Mock<IFieldMappingDataverseService>(MockBehavior.Strict);
        mappings.Setup(m => m.GetFieldMappingProfilesForPurposeWithRulesAsync("sprk_ipright", "sprk_ipright", It.IsAny<string>(), true, It.IsAny<CancellationToken>()))
            .Returns(async (string _, string _, string purpose, bool _, CancellationToken ct) =>
            {
                if (latency is { } wait)
                    await Task.Delay(wait, ct);
                return
                [
                    new FieldMappingProfileEntity
                    {
                        Name = "IP " + purpose, SourceEntity = "sprk_ipright", TargetEntity = "sprk_ipright", PurposeKey = purpose, IsActive = true,
                        Rules = [new FieldMappingRuleEntity { Name = "title", SourceField = "sprk_name", TargetField = "sprk_name" }, .. also],
                    },
                ];
            });
        return mappings;
    }

    private static IpFamilyWizardService Service(IDataverseUserClient user, IFieldMappingDataverseService mappings, IIpEngineTasksPreview? engine = null) =>
        new(user, ((IpWizardDataverse)user).AsApp(), mappings, engine ?? new NoEngineTasksPreview(), RunTokens, null!, null!, null!,
            null!, null!, null!, NullLogger<IpFamilyWizardService>.Instance);

    /// <summary>One run-token protector over one in-memory key ring for the class (task 037b b2a).</summary>
    private static readonly IpWizardRunTokenProtector RunTokens =
        new(new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider(), TimeProvider.System);

    private static IpFamilyWizardPreview Ok(IResult result) =>
        result.Should().BeOfType<Ok<IpFamilyWizardPreview>>().Subject.Value!;

    private static JsonNode PctFixture() =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(IpWizardDataverse.FindRoot(), "tests", "fixtures", "ip-module", "pct-national-phase-20.json")))!;

    /// <summary>A rules engine that answers one task per member it is asked about (and one for a key it was not asked about).</summary>
    private sealed class StubEngine : IIpEngineTasksPreview
    {
        public bool Throw { get; init; }

        public List<string> Asked { get; } = [];

        public Task<IReadOnlyDictionary<string, IReadOnlyList<IpEngineTaskPreview>>> PreviewTasksAsync(
            Guid basisRightId, IReadOnlyList<IpEngineMemberQuery> members, CancellationToken ct)
        {
            if (Throw)
                throw new InvalidOperationException("engine down");
            Asked.AddRange(members.Select(m => m.MemberKey));
            var answer = members.ToDictionary(m => m.MemberKey,
                m => (IReadOnlyList<IpEngineTaskPreview>)[new IpEngineTaskPreview($"PCT.NP.{m.OfficeCode}", "National phase entry", new DateOnly(2027, 7, 15))]);
            answer["not-asked"] = [new IpEngineTaskPreview("X", "Not asked", null)];
            return Task.FromResult<IReadOnlyDictionary<string, IReadOnlyList<IpEngineTaskPreview>>>(answer);
        }
    }
}
