using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Events;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Tests.Api.Events;
using Sprk.Bff.Api.Tests.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Tests.Shared.RulesFacts;
using Xunit;

namespace Sprk.Bff.Api.Tests.Auth.Rules;

/// <summary>
/// Record security of the docket candidate (spaarke-rules-engine-r1 task 500; ADR-003; unified-access-control-r2 absent-record rule): a caller who
/// cannot read the matched right cannot see the candidate and cannot dispose of it, and cannot tell it exists. The check is the fact resolver's own
/// (the IP facts service denies a user caller for a walled right), not a second mechanism.
/// </summary>
public sealed class CandidateAccessAuthTests
{
    private const string WalledFixture = "pct-family-us-national-phase";
    private const string OpenFixture = "trademark-us-application";

    private static readonly Guid Walled = RulesFactTestSupport.RightIdOf(WalledFixture);
    private static readonly Guid Open = RulesFactTestSupport.RightIdOf(OpenFixture);

    private readonly InMemoryCandidateStore _store = new();
    private readonly FakeActionRecorder _recorder = new();

    private CandidateDispositions Dispositions(FakeIpFactSource ip)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IFactResolver>(new IpFactResolver(ip, NullLogger<IpFactResolver>.Instance));
        var access = new FactResolverCandidateAccess(services.BuildServiceProvider(), new FakeTimeProvider(new DateTimeOffset(2026, 12, 11, 9, 0, 0, TimeSpan.Zero)));
        return new CandidateDispositions(_store, access, _recorder, ClosedDoor.New(), TimeProvider.System, NullLogger<CandidateDispositions>.Instance);
    }

    private static FakeIpFactSource Ip()
    {
        var ip = new FakeIpFactSource()
            .Serve(Walled, RulesFactTestSupport.Document(WalledFixture))
            .Serve(Open, RulesFactTestSupport.Document(OpenFixture));
        ip.Walled.Add(Walled);
        return ip;
    }

    private async Task<DocketCandidate> Seed(Guid right) =>
        (await new CandidateIntake(_store, NullLogger<CandidateIntake>.Instance)
            .SubmitAsync(Cand.Signal(right: right), CancellationToken.None)).Candidate!;

    [Fact]
    public async Task Get_CallerWhoCannotReadTheMatchedRight_SeesNothing_AndTheSameAsAMissingCandidate()
    {
        var hidden = await Seed(Walled);
        var dispositions = Dispositions(Ip());

        (await dispositions.GetAsync(hidden.Id, Cand.User(), CancellationToken.None)).Should().BeNull();
        (await dispositions.GetAsync(Guid.NewGuid(), Cand.User(), CancellationToken.None)).Should().BeNull("a missing candidate reads the same");
    }

    [Fact]
    public async Task Dispositions_CallerWhoCannotReadTheMatchedRight_AreNotFound_AndRecordNothing()
    {
        var hidden = await Seed(Walled);
        var dispositions = Dispositions(Ip());
        var caller = Cand.User();

        var results = new[]
        {
            await dispositions.ConfirmAsync(hidden.Id, hidden.Version, caller, Cand.Person, "c", CancellationToken.None),
            await dispositions.CorrectAsync(hidden.Id, hidden.Version, new CandidateCorrectionRequest("US.PAT.OA.FINAL.MAILED", null, null), caller, Cand.Person, "c", CancellationToken.None),
            await dispositions.DismissAsync(hidden.Id, hidden.Version, caller, Cand.Person, CancellationToken.None),
            await dispositions.ReassignAsync(hidden.Id, hidden.Version, Cand.Reviewer, caller, CancellationToken.None),
        };

        results.Should().OnlyContain(r => r.Outcome == DispositionOutcome.NotFound && r.Candidate == null);
        _recorder.Calls.Should().Be(0);
        _store.All.Single().State.Should().Be(CandidateState.Pending);
    }

    [Fact]
    public async Task Get_CallerWhoCanReadTheRight_SeesTheCandidate_AndOneRightDoesNotOpenAnother()
    {
        var visible = await Seed(Open);
        var hidden = await Seed(Walled);
        var ip = Ip();
        var dispositions = Dispositions(ip);
        var caller = Cand.User("user-c");

        (await dispositions.GetAsync(visible.Id, caller, CancellationToken.None))!.Id.Should().Be(visible.Id);
        (await dispositions.GetAsync(hidden.Id, caller, CancellationToken.None)).Should().BeNull();
        ip.Calls.Should().OnlyContain(c => c.Caller.Kind == FactCallerKind.User, "the check runs as the signed-in user, never upgraded to the background identity");
        ip.Calls.Select(c => c.Caller.User).Should().OnlyContain(u => ReferenceEquals(u, caller));
    }

    [Fact]
    public async Task TheAccessQuestion_NamesTheRightAlone_AndAFamilyThatCannotBeRead_IsNoAnswer()
    {
        var facts = new RecordingFacts();
        var access = new FactResolverCandidateAccess(new ServiceCollection().AddSingleton<IFactResolver>(facts).BuildServiceProvider(), TimeProvider.System);

        (await access.CanCallerReadAsync(Open, Cand.User(), CancellationToken.None)).Should().BeFalse("the test's premise: this resolver finds nothing");
        facts.Requests.Should().ContainSingle().Which.Should().Match<FactRequest>(r => r.RightId == Open && r.FamilyId == null);

        facts.Fault = new IpFamilyUnreadException();
        var ask = () => access.CanCallerReadAsync(Open, Cand.User(), CancellationToken.None);
        await ask.Should().ThrowAsync<IpFamilyUnreadException>("an unreadable family is neither \"may read\" nor \"may not\"");
    }

    // ── Task 500b: many rights, the recording check, an Action already there ─────────────────────────────────

    /// <summary>The caller's Dataverse: it answers a read by its entity set and writes each path down.</summary>
    private sealed class CallerReads
    {
        public CallerReads() =>
            Mock.Setup(c => c.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).Returns((string path, CancellationToken _) =>
            {
                Paths.Add(Uri.UnescapeDataString(path));
                return Task.FromResult(Answer(path[..path.IndexOf('?')]));
            });

        public Mock<IDataverseUserClient> Mock { get; } = new(MockBehavior.Strict);

        public List<string> Paths { get; } = [];

        public Func<string, DataverseUserResponse> Answer { get; set; } = _ => Rows("[]");

        public static DataverseUserResponse Rows(string rows, string more = "") =>
            DataverseUserResponse.Ok(200, JsonDocument.Parse($"{{\"value\":{rows}{more}}}").RootElement.Clone());
    }

    private static (FactResolverCandidateAccess Access, DefaultHttpContext Http) AccessOf(
        CallerReads reads, EventEndpointsAuthorizationContractTests.RecordingProbe? probe = null, bool request = true)
    {
        var services = new ServiceCollection().AddSingleton(reads.Mock.Object);
        if (probe is not null)
            services.AddSingleton<CallerRecordAccessProbe>(probe);
        var http = new DefaultHttpContext { User = Cand.User() };
        http.Request.Headers.Authorization = "Bearer caller-token";
        services.AddSingleton<IHttpContextAccessor>(new HttpContextAccessor { HttpContext = request ? http : null });
        var provider = services.BuildServiceProvider();
        http.RequestServices = provider;
        return (new FactResolverCandidateAccess(provider, TimeProvider.System), http);
    }

    private static readonly Guid Family = Guid.Parse("50000000-0000-4000-8000-0000000000fa");
    private static readonly Guid HiddenFamily = Guid.Parse("50000000-0000-4000-8000-0000000000fb");

    [Fact]
    public async Task ManyRights_AreReadTogetherAsTheCaller_AndARightCountsOnlyWithItsFamily()
    {
        var (inFamily, alone, inHiddenFamily, hidden) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var reads = new CallerReads
        {
            Answer = set => set == "sprk_iprights"
                ? CallerReads.Rows($"[{{\"sprk_iprightid\":\"{inFamily}\",\"_sprk_familyid_value\":\"{Family}\"}},{{\"sprk_iprightid\":\"{alone}\",\"_sprk_familyid_value\":null}}"
                    + $",{{\"sprk_iprightid\":\"{inHiddenFamily}\",\"_sprk_familyid_value\":\"{HiddenFamily}\"}}]")
                : CallerReads.Rows($"[{{\"sprk_ipfamilyid\":\"{Family}\"}}]"),
        };
        var (access, http) = AccessOf(reads);

        var answers = await access.CanCallerReadManyAsync([inFamily, alone, inHiddenFamily, hidden, alone], http.User, CancellationToken.None);

        answers.Should().BeEquivalentTo(new Dictionary<Guid, bool?> { [inFamily] = true, [alone] = true, [inHiddenFamily] = false, [hidden] = false });
        reads.Paths.Should().HaveCount(2);
        reads.Paths[0].Should().StartWith("sprk_iprights?$select=sprk_iprightid,_sprk_familyid_value&$filter=Microsoft.Dynamics.CRM.In(PropertyName='sprk_iprightid'").And.Contain($"'{hidden:D}'");
        reads.Paths[1].Should().StartWith("sprk_ipfamilies?$select=sprk_ipfamilyid&$filter=").And.Contain($"'{Family:D}'").And.Contain($"'{HiddenFamily:D}'");
    }

    [Fact]
    public async Task FiveHundredRights_TakeFiveReads()
    {
        var reads = new CallerReads();
        var (access, http) = AccessOf(reads);
        var rights = Enumerable.Range(0, 500).Select(_ => Guid.NewGuid()).ToArray();

        var answers = await access.CanCallerReadManyAsync(rights, http.User, CancellationToken.None);

        answers.Keys.Should().BeEquivalentTo(rights);
        answers.Values.Should().OnlyContain(a => a == false);
        reads.Paths.Should().HaveCount(5);
    }

    [Theory]
    [InlineData("a failure")]
    [InlineData("a throw")]
    [InlineData("no list")]
    [InlineData("a first page")]
    [InlineData("a row without its id")]
    [InlineData("a row without its family column")]
    [InlineData("no request")]
    [InlineData("another person's request")]
    public async Task ManyRights_WithoutAWholeAnswer_AreNotAnswered(string how)
    {
        var right = Guid.NewGuid();
        var row = $"[{{\"sprk_iprightid\":\"{right}\",\"_sprk_familyid_value\":null}}]";
        var reads = new CallerReads
        {
            Answer = _ => how switch
            {
                "a failure" => DataverseUserResponse.Fail(503, DataverseUserClientErrorCodes.RateLimited, "busy"),
                "a throw" => throw new HttpRequestException("down"),
                "no list" => DataverseUserResponse.Ok(200, null),
                "a first page" => CallerReads.Rows(row, ",\"@odata.nextLink\":\"next\""),
                "a row without its id" => CallerReads.Rows("[{\"_sprk_familyid_value\":null}]"),
                "a row without its family column" => CallerReads.Rows($"[{{\"sprk_iprightid\":\"{right}\"}}]"),
                _ => CallerReads.Rows(row),
            },
        };
        var (access, http) = AccessOf(reads, request: how != "no request");

        var answers = await access.CanCallerReadManyAsync([right], how == "another person's request" ? Cand.User("user-b") : http.User, CancellationToken.None);

        answers.Should().Equal(new Dictionary<Guid, bool?> { [right] = null });
    }

    [Fact]
    public async Task ManyRights_AFamilyReadWithoutAnAnswer_LeavesOnlyItsRightsOpen()
    {
        var (inFamily, alone) = (Guid.NewGuid(), Guid.NewGuid());
        var reads = new CallerReads
        {
            Answer = set => set == "sprk_iprights"
                ? CallerReads.Rows($"[{{\"sprk_iprightid\":\"{inFamily}\",\"_sprk_familyid_value\":\"{Family}\"}},{{\"sprk_iprightid\":\"{alone}\",\"_sprk_familyid_value\":null}}]")
                : DataverseUserResponse.Fail(503, DataverseUserClientErrorCodes.RateLimited, "busy"),
        };
        var (access, http) = AccessOf(reads);

        (await access.CanCallerReadManyAsync([inFamily, alone], http.User, CancellationToken.None))
            .Should().BeEquivalentTo(new Dictionary<Guid, bool?> { [inFamily] = null, [alone] = true });
    }

    [Theory]
    [InlineData("rows", true)]
    [InlineData("no Read on the table", false)]
    [InlineData("a failure", null)]
    [InlineData("a first page", null)]
    [InlineData("another person's request", null)]
    public async Task ManyTasks_AreReadTogetherAsTheCaller_AndWithoutAWholeAnswerNotAnswered(string how, bool? expected)
    {
        var (task, hidden) = (Guid.NewGuid(), Guid.NewGuid());
        var row = $"[{{\"sprk_eventid\":\"{task}\"}}]";
        var reads = new CallerReads
        {
            Answer = _ => how switch
            {
                "no Read on the table" => DataverseUserResponse.Fail(403, DataverseUserClientErrorCodes.AccessDenied, "no"),
                "a failure" => DataverseUserResponse.Fail(503, DataverseUserClientErrorCodes.RateLimited, "busy"),
                "a first page" => CallerReads.Rows(row, ",\"@odata.nextLink\":\"next\""),
                _ => CallerReads.Rows(row),
            },
        };
        var (access, http) = AccessOf(reads);

        var answers = await access.CanCallerReadTasksAsync([task, hidden, task], how == "another person's request" ? Cand.User("user-b") : http.User, CancellationToken.None);

        answers.Should().BeEquivalentTo(new Dictionary<Guid, bool?> { [task] = expected, [hidden] = expected is null ? null : false });
        if (how == "rows")
            reads.Paths.Should().ContainSingle().Which.Should().StartWith("sprk_events?$select=sprk_eventid&$filter=").And.Contain($"'{hidden:D}'");
    }

    [Fact]
    public async Task ManyRights_ACallerWithoutReadOnTheTable_ReadsNone()
    {
        var reads = new CallerReads { Answer = _ => DataverseUserResponse.Fail(403, DataverseUserClientErrorCodes.AccessDenied, "no") };
        var (access, http) = AccessOf(reads);
        var right = Guid.NewGuid();

        (await access.CanCallerReadManyAsync([right], http.User, CancellationToken.None))[right].Should().BeFalse();
    }

    [Theory]
    [InlineData("all", true)]
    [InlineData("no Create on events", false)]
    [InlineData("no AppendTo on the right", false)]
    [InlineData("no Read on the right", false)]
    [InlineData("a fault", false)]
    [InlineData("no token", false)]
    [InlineData("no request", false)]
    [InlineData("another person's request", false)]
    public async Task ToRecord_NeedsWhatTheOrdinaryCreateNeeds(string how, bool may)
    {
        var probe = new EventEndpointsAuthorizationContractTests.RecordingProbe();
        probe.Grant("sprk_iprights", Cand.Right, how switch
        {
            "no AppendTo on the right" => AccessRights.Read | AccessRights.Write,
            "no Read on the right" => AccessRights.AppendTo | AccessRights.Write,
            _ => AccessRights.Read | AccessRights.AppendTo,
        });
        if (how != "no Create on events")
            probe.Hold(EventsCapability.CreateEventPrivilege);
        if (how == "a fault")
            probe.ThrowOnEveryCall = new HttpRequestException("down");
        var (access, http) = AccessOf(new CallerReads(), probe, request: how != "no request");
        if (how == "no token")
            http.Request.Headers.Remove("Authorization");

        (await access.CanCallerRecordAsync(Cand.Right, how == "another person's request" ? Cand.User() : http.User, CancellationToken.None)).Should().Be(may);
        (await access.CanCallerRecordAsync(Guid.Empty, http.User, CancellationToken.None)).Should().BeFalse();
    }

    [Fact]
    public async Task TheActionsAlreadyThere_AreLookedForAsTheCaller()
    {
        Guid[] existing = [Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()];
        var reads = new CallerReads { Answer = _ => CallerReads.Rows(EventRows(existing)) };
        var (access, http) = AccessOf(reads);
        var key = new CandidateKey(Cand.Right, Cand.Code, Cand.OfficeDate);

        (await access.FindReadableActionsAsync(key, http.User, CancellationToken.None)).Should().Equal(existing);

        reads.Paths.Should().ContainSingle().Which.Should().StartWith("sprk_events?$select=sprk_eventid&")
            .And.Contain($"sprk_eventtypecode eq '{Cand.Code}'").And.Contain("sprk_basedate eq 2026-12-01")
            .And.Contain($"_sprk_regardingipright_value eq {Cand.Right:D}").And.Contain($"_sprk_engineright_value eq {Cand.Right:D}").And.Contain("statuscode ne 659490004")
            .And.EndWith("&$orderby=createdon,sprk_eventid&$top=51");
        reads.Answer = _ => CallerReads.Rows("[]");
        (await access.FindReadableActionsAsync(key, http.User, CancellationToken.None)).Should().BeEmpty();
        reads.Answer = _ => DataverseUserResponse.Fail(403, DataverseUserClientErrorCodes.AccessDenied, "no");
        (await access.FindReadableActionsAsync(key, http.User, CancellationToken.None)).Should().BeEmpty("a caller who reads no event is told of none");
        reads.Answer = _ => CallerReads.Rows($"[{{\"sprk_eventid\":\"{existing[0]}\"}},{{}}]");
        await FluentActions.Awaiting(() => access.FindReadableActionsAsync(key, http.User, CancellationToken.None)).Should().ThrowAsync<CandidateUnavailableException>("there are two");
        reads.Answer = _ => DataverseUserResponse.Fail(503, DataverseUserClientErrorCodes.RateLimited, "busy");
        await FluentActions.Awaiting(() => access.FindReadableActionsAsync(key, http.User, CancellationToken.None)).Should().ThrowAsync<CandidateUnavailableException>();
        await FluentActions.Awaiting(() => access.FindReadableActionsAsync(key, Cand.User(), CancellationToken.None)).Should().ThrowAsync<CandidateUnavailableException>();
        await FluentActions.Awaiting(() => access.FindReadableActionsAsync(key with { ActionTypeCode = "x' or 1 eq 1" }, http.User, CancellationToken.None)).Should().ThrowAsync<ArgumentException>();
    }

    private static string EventRows(IEnumerable<Guid> ids) => $"[{string.Join(',', ids.Select(id => $"{{\"sprk_eventid\":\"{id}\"}}"))}]";

    [Theory]
    [InlineData(FactResolverCandidateAccess.MaxActions, false, true)]
    [InlineData(FactResolverCandidateAccess.MaxActions + 1, false, false)]
    [InlineData(1, true, false)]
    public async Task TheActionsAlreadyThere_AreAnsweredWhole_OrNotAtAll(int count, bool more, bool answered)
    {
        var ids = Enumerable.Range(0, count).Select(_ => Guid.NewGuid()).ToArray();
        var (access, http) = AccessOf(new CallerReads { Answer = _ => CallerReads.Rows(EventRows(ids), more ? ",\"@odata.nextLink\":\"next\"" : "") });
        var look = () => access.FindReadableActionsAsync(new CandidateKey(Cand.Right, Cand.Code, Cand.OfficeDate), http.User, CancellationToken.None);

        if (answered)
            (await look()).Should().Equal(ids);
        else
            await look.Should().ThrowAsync<CandidateUnavailableException>();
    }

    private sealed class RecordingFacts : IFactResolver
    {
        public List<FactRequest> Requests { get; } = [];

        public Exception? Fault { get; set; }

        public Task<FactResolution> ResolveAsync(FactRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            return Fault is { } fault ? Task.FromException<FactResolution>(fault) : Task.FromResult(FactResolution.NotFound);
        }
    }

    [Fact]
    public async Task Reassign_ToAUserWhoCannotBeCheckedHere_IsUnavailable_AndNothingIsWritten()
    {
        var visible = await Seed(Open);

        var result = await Dispositions(Ip()).ReassignAsync(visible.Id, visible.Version, Cand.Reviewer, Cand.User(), CancellationToken.None);

        result.Outcome.Should().Be(DispositionOutcome.Unavailable, "this host has no reads of a user; CandidateReviewerAuthTests has them");
        _store.Replaces.Should().Be(0);
    }
}
