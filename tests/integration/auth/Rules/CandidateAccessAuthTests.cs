using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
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
        return new CandidateDispositions(_store, access, _recorder, TimeProvider.System, NullLogger<CandidateDispositions>.Instance);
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
            await dispositions.DismissAsync(hidden.Id, caller, Cand.Person, CancellationToken.None),
            await dispositions.ReassignAsync(hidden.Id, Cand.Reviewer, caller, CancellationToken.None),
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
    public async Task Reassign_ToAUserWhoseAccessCannotBeProven_IsRefused_ForNow()
    {
        var visible = await Seed(Open);

        var result = await Dispositions(Ip()).ReassignAsync(visible.Id, Cand.Reviewer, Cand.User(), CancellationToken.None);

        result.Outcome.Should().Be(DispositionOutcome.Refused);
        result.Code.Should().Be(GateCodes.AssigneeInvalid);
    }
}
