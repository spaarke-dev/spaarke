using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip.Reading;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Communication.Access;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.ExternalAccess;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Services.Rules.Execution.Intake;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Tests.AccessControl;
using Sprk.Bff.Api.Tests.AccessControl.IdentityBinding;
using Sprk.Bff.Api.Tests.DataMutation.ExternalAccess;
using Sprk.Bff.Api.Tests.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Tests.Shared.RulesFacts;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Auth.Rules;

/// <summary>
/// spaarke-rules-engine-r1 task 500b: whether a named user may be the reviewer of a candidate (<see cref="FactResolverCandidateAccess.CanUserReadAsync"/>). It is
/// asked for that user, not for the caller. Dataverse is <see cref="SecureChildShareWorld"/>; the recipient check is a table of answers, and the real one in the
/// last test.
/// </summary>
public sealed class CandidateReviewerAuthTests
{
    private const string Right = "sprk_ipright";
    private const string Family = "sprk_ipfamily";
    private const string Read = "read";
    private const string List = "list";

    private static readonly Guid RightId = Cand.Right;
    private static readonly Guid User = Cand.Reviewer;
    private static readonly Guid OwnFamily = Guid.Parse("50000000-0000-4000-8000-0000000000f1");
    private static readonly Guid StampedFamily = Guid.Parse("50000000-0000-4000-8000-0000000000f2");
    private static readonly Guid ParentFamily = Guid.Parse("50000000-0000-4000-8000-0000000000f3");
    private static readonly Guid ParentStampedFamily = Guid.Parse("50000000-0000-4000-8000-0000000000f4");
    private static readonly Guid ParentRight = Guid.Parse("50000000-0000-4000-8000-0000000000b1");
    private static readonly Guid TopRight = Guid.Parse("50000000-0000-4000-8000-0000000000b2");

    /// <summary>The recipient check as a table: Allowed unless a test says otherwise. Every question is written down.</summary>
    private sealed class Answers() : NotificationRecipientAccess(null!, null!, null!, null!, null!, null!, null!, null!)
    {
        public Dictionary<(string Question, Guid Id), NotificationRecipientDecision> Given { get; } = [];

        public List<(Guid User, string Question, string? Table, Guid Id)> Asked { get; } = [];

        public override Task<NotificationRecipientDecision> CheckAsync(Guid recipientId, string? recordTable, Guid recordId, CancellationToken ct) =>
            Answer(recipientId, Read, recordTable, recordId);

        internal override Task<NotificationRecipientDecision> CheckNoAccessAsync(Guid recipientId, string? recordTable, Guid recordId, CancellationToken ct) =>
            Answer(recipientId, List, recordTable, recordId);

        private Task<NotificationRecipientDecision> Answer(Guid user, string question, string? table, Guid id)
        {
            Asked.Add((user, question, table, id));
            return Task.FromResult(Given.GetValueOrDefault((question, id), NotificationRecipientDecision.Allowed));
        }
    }

    private readonly Answers _answers = new();

    /// <summary>A right with two families, a parent right with two families of its own, and a right above that.</summary>
    private readonly SecureChildShareWorld _world = SecureChildShareWorld.Standard()
        .Add("systemuser", User, ("accessmode", new OptionSetValue(0)), ("sprk_isexternal", false))
        .Add(Family, OwnFamily).Add(Family, StampedFamily).Add(Family, ParentFamily).Add(Family, ParentStampedFamily)
        .Add(Right, RightId, ("sprk_familyid", Ref(Family, OwnFamily)), ("sprk_regardingipfamily", Ref(Family, StampedFamily)), ("sprk_parentrightid", Ref(Right, ParentRight)))
        .Add(Right, ParentRight, ("sprk_familyid", Ref(Family, ParentFamily)), ("sprk_regardingipfamily", Ref(Family, ParentStampedFamily)), ("sprk_parentrightid", Ref(Right, TopRight)))
        .Add(Right, TopRight, ("sprk_familyid", Ref(Family, OwnFamily)));

    private static EntityReference Ref(string table, Guid id) => new(table, id);

    private FactResolverCandidateAccess Access(IFactResolver? facts = null, NotificationRecipientAccess? recipients = null, IGenericEntityService? entities = null)
    {
        // The caller's own Dataverse client is strict: a read as the caller fails the test.
        var services = new ServiceCollection()
            .AddSingleton(new Mock<IDataverseUserClient>(MockBehavior.Strict).Object)
            .AddSingleton(entities ?? SecureChildShareWorld.EntitiesOver(() => _world).Object)
            .AddSingleton(recipients ?? _answers);
        if (facts is not null)
            services.AddSingleton(facts);
        return new FactResolverCandidateAccess(services.BuildServiceProvider(), TimeProvider.System);
    }

    private Task<bool> MayAsync(CancellationToken ct = default) => Access().CanUserReadAsync(RightId, User, ct);

    private Task CannotBeToldAsync(string because = "") =>
        FluentActions.Awaiting(() => MayAsync()).Should().ThrowAsync<CandidateUnavailableException>(because);

    [Fact]
    public async Task AUserWhoReadsTheRightAndItsFamily_AndWhomNothingAboveRefuses_MayReview()
    {
        (await MayAsync()).Should().BeTrue();

        _answers.Asked.Should().BeEquivalentTo(new (Guid, string, string?, Guid)[]
        {
            (User, Read, Right, RightId),
            (User, Read, Family, OwnFamily),
            (User, List, Family, StampedFamily),
            (User, List, Right, ParentRight),
            (User, List, Family, ParentFamily),
            (User, List, Family, ParentStampedFamily),
            (User, List, Right, TopRight),
        }, "each record is asked about once, for the named user");
    }

    [Theory]
    [InlineData("the right", Read)]
    [InlineData("its family", Read)]
    [InlineData("its stamped family", List)]
    [InlineData("the parent right", List)]
    [InlineData("the parent's family", List)]
    [InlineData("the parent's stamped family", List)]
    [InlineData("the right at the top", List)]
    public async Task ARefusalAnywhere_IsNo_AndAFaultThereCannotBeTold(string where, string question)
    {
        _answers.Given[(question, IdOf(where))] = NotificationRecipientDecision.Refused;
        (await MayAsync()).Should().BeFalse();

        _answers.Given[(question, IdOf(where))] = NotificationRecipientDecision.Unverified;
        await CannotBeToldAsync();
    }

    private static Guid IdOf(string where) => where switch
    {
        "the right" => RightId,
        "its family" => OwnFamily,
        "its stamped family" => StampedFamily,
        "the parent right" => ParentRight,
        "the parent's family" => ParentFamily,
        "the parent's stamped family" => ParentStampedFamily,
        _ => TopRight,
    };

    [Fact]
    public async Task ARefusal_IsNo_WhateverElseCouldNotBeAsked()
    {
        _answers.Given[(Read, RightId)] = NotificationRecipientDecision.Unverified;
        _answers.Given[(List, TopRight)] = NotificationRecipientDecision.Refused;

        (await MayAsync()).Should().BeFalse();
    }

    [Theory]
    [InlineData("external")]
    [InlineData("disabled")]
    [InlineData("an empty disabled flag")]
    [InlineData("an application")]
    [InlineData("a non-interactive user")]
    [InlineData("an empty access mode")]
    [InlineData("gone")]
    public async Task AUserWhoIsNotAnEnabledInternalPerson_MayNot_AndNothingElseIsAsked(string who)
    {
        switch (who)
        {
            case "external": _world.Set("systemuser", User, "sprk_isexternal", true); break;
            case "disabled": _world.Set("systemuser", User, "isdisabled", true); break;
            case "an empty disabled flag": _world.Set("systemuser", User, "isdisabled", null); break;
            case "an application": _world.Set("systemuser", User, "applicationid", Guid.NewGuid()); break;
            case "a non-interactive user": _world.Set("systemuser", User, "accessmode", new OptionSetValue(4)); break;
            case "an empty access mode": _world.Set("systemuser", User, "accessmode", null); break;
            default: _world.Remove("systemuser", User); break;
        }

        (await MayAsync()).Should().BeFalse();
        _answers.Asked.Should().BeEmpty();
    }

    [Theory(DisplayName = "500b must-fire: over this check, the responsible person on the matter reviews a new candidate only as an internal user who may read the right, and is asked about themselves")]
    [InlineData("internal", true)]
    [InlineData("external", false)]
    [InlineData("refused the right", false)]
    [InlineData("refused a family above", false)]
    [InlineData("cannot be told", false)]
    public async Task TheDefaultReviewer_IsHeldToThisCheck(string who, bool reviews)
    {
        var (matter, contact) = (Guid.NewGuid(), Guid.NewGuid());
        _world.Add("sprk_matter", matter, ("sprk_assignedtointernal", Ref("contact", contact)));
        _world.Set(Right, RightId, "sprk_matterid", Ref("sprk_matter", matter));
        _world.Set("systemuser", User, "sprk_isexternal", who == "external");
        if (who == "refused the right")
            _answers.Given[(Read, RightId)] = NotificationRecipientDecision.Refused;
        if (who == "refused a family above")
            _answers.Given[(List, ParentFamily)] = NotificationRecipientDecision.Refused;
        if (who == "cannot be told")
            _answers.Given[(Read, RightId)] = NotificationRecipientDecision.Unverified;
        var links = new AssignedAccessTestDoubles.FakeAssignedAccessStore();
        links.UsersByLink[contact] = [new AssignedLinkCandidate(User, contact, Guid.NewGuid(), IsDisabled: false, AccessMode: 0, ApplicationId: null, IsExternal: who == "external")];

        var reviewer = await new CandidateDefaultReviewer(
            SecureChildShareWorld.EntitiesOver(() => _world).Object, AssignedAccessTestDoubles.Representation(links), Access(),
            NullLogger<CandidateDefaultReviewer>.Instance).ForAsync(RightId, CancellationToken.None);

        reviewer.Should().Be(reviews ? User : null);
        _answers.Asked.Where(asked => asked.User != User).Should().BeEmpty();
    }

    [Fact]
    public async Task ARightThatIsGone_AndAnEmptyId_AreNo()
    {
        _world.Remove(Right, RightId);

        (await MayAsync()).Should().BeFalse();
        (await Access().CanUserReadAsync(Guid.Empty, User, CancellationToken.None)).Should().BeFalse();
        (await Access().CanUserReadAsync(RightId, Guid.Empty, CancellationToken.None)).Should().BeFalse();
        _answers.Asked.Should().BeEmpty();
    }

    [Theory]
    [InlineData("the user")]
    [InlineData("the right")]
    [InlineData("the parent rights")]
    [InlineData("the families")]
    public async Task AReadThatFaults_CannotBeTold(string read)
    {
        _ = read switch
        {
            "the user" => _world.FailingQueriesOf("systemuser"),
            "the right" => _world.FailingQueriesOf(Right),
            "the parent rights" => _world.FailingIdListReadsOf(Right, ParentRight),
            _ => _world.FailingQueriesOf(Family),
        };

        await CannotBeToldAsync();
    }

    [Fact]
    public async Task ATimeout_CannotBeTold_AndTheCallersOwnCancellationIsTheirs()
    {
        _world.QueryFault = () => new TaskCanceledException("timed out");
        _world.FailingQueriesOf("systemuser");
        await CannotBeToldAsync("a timeout is not the caller leaving");

        using var left = new CancellationTokenSource();
        await left.CancelAsync();
        await FluentActions.Awaiting(() => MayAsync(left.Token)).Should().ThrowAsync<OperationCanceledException>();
    }

    [Theory]
    [InlineData("a missing parent right")]
    [InlineData("a missing family")]
    [InlineData("a missing family of a parent")]
    [InlineData("a loop")]
    public async Task AWalkThatIsNotWhole_CannotBeTold(string how)
    {
        switch (how)
        {
            case "a missing parent right": _world.Remove(Right, TopRight); break;
            case "a missing family": _world.Remove(Family, OwnFamily); break;
            case "a missing family of a parent": _world.Remove(Family, ParentFamily); break;
            default: _world.Set(Right, TopRight, "sprk_parentrightid", Ref(Right, ParentRight)); break;
        }

        await CannotBeToldAsync();
    }

    [Theory]
    [InlineData("the right")]
    [InlineData("the parent right")]
    [InlineData("the right at the top")]
    public async Task ARightOfTheWalkWithoutAFamily_CannotBeTold_AndARefusalIsStillNo(string where)
    {
        _world.Set(Right, IdOf(where), "sprk_familyid", null);
        await CannotBeToldAsync();

        _answers.Given[(List, ParentStampedFamily)] = NotificationRecipientDecision.Refused;
        (await MayAsync()).Should().BeFalse();
    }

    [Theory]
    [InlineData("the right")]
    [InlineData("the parent right")]
    public async Task ARightWithoutAStampedFamily_IsToldByItsFamily(string where)
    {
        _world.Set(Right, IdOf(where), "sprk_regardingipfamily", null);

        (await MayAsync()).Should().BeTrue();
    }

    [Theory]
    [InlineData(IpRightParents.MaxParentRights, true)]
    [InlineData(IpRightParents.MaxParentRights + 1, false)]
    public async Task ParentRights_AreFollowedUpToTheBound(int parents, bool told)
    {
        var chain = Enumerable.Range(1, parents).Select(i => Guid.Parse($"50000000-0000-4000-8000-0000000c{i:D4}")).ToList();
        _world.Set(Right, RightId, "sprk_parentrightid", Ref(Right, chain[0]));
        for (var i = 0; i < parents; i++)
            _world.Add(Right, chain[i], i + 1 < parents ? [("sprk_familyid", Ref(Family, OwnFamily)), ("sprk_parentrightid", Ref(Right, chain[i + 1]))] : [("sprk_familyid", Ref(Family, OwnFamily))]);

        if (told)
            (await MayAsync()).Should().BeTrue();
        else
            await CannotBeToldAsync();

        // The last right within the bound refuses in either case.
        _answers.Given[(List, chain[IpRightParents.MaxParentRights - 1])] = NotificationRecipientDecision.Refused;
        (await MayAsync()).Should().BeFalse();
    }

    // ── Through reassign: the caller and the named user are two questions ────────────────────────────────────

    private readonly InMemoryCandidateStore _store = new();

    private async Task<DispositionResult> ReassignAsync(bool callerReads, Guid? current = null)
    {
        const string fixture = "trademark-us-application";
        var right = RulesFactTestSupport.RightIdOf(fixture);
        if (!_world.Has(Right, right))
            _world.Add(Right, right, ("sprk_familyid", Ref(Family, OwnFamily)));
        var ip = new FakeIpFactSource().Serve(right, RulesFactTestSupport.Document(fixture));
        if (!callerReads)
            ip.Walled.Add(right);
        var candidate = Cand.Candidate(Cand.Signal(right: right)) with { OwnerId = current };
        _store.Put(candidate);
        return await new CandidateDispositions(_store, Access(new IpFactResolver(ip, NullLogger<IpFactResolver>.Instance)), new FakeActionRecorder(), ClosedDoor.New(), TimeProvider.System,
            NullLogger<CandidateDispositions>.Instance).ReassignAsync(candidate.Id, candidate.Version, User, Cand.User(), CancellationToken.None);
    }

    [Fact]
    public async Task Reassign_ToAUserWhoCanRead_IsDone()
    {
        var result = await ReassignAsync(callerReads: true);

        result.Outcome.Should().Be(DispositionOutcome.Applied);
        _store.All.Single().OwnerId.Should().Be(User);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Reassign_TheCallerReadsButTheUserDoesNot_IsRefused_AlsoForTheCurrentReviewer(bool current)
    {
        _answers.Given[(Read, OwnFamily)] = NotificationRecipientDecision.Refused;

        var result = await ReassignAsync(callerReads: true, current ? User : null);

        (result.Outcome, result.Code).Should().Be((DispositionOutcome.Refused, GateCodes.AssigneeInvalid));
        _store.Replaces.Should().Be(0);
    }

    [Fact]
    public async Task Reassign_TheUserReadsButTheCallerDoesNot_IsNotFound_AndNothingIsAskedOfTheUser()
    {
        var result = await ReassignAsync(callerReads: false);

        result.Outcome.Should().Be(DispositionOutcome.NotFound);
        _answers.Asked.Should().BeEmpty();
        _store.Replaces.Should().Be(0);
    }

    [Fact]
    public async Task Reassign_WhenItCannotBeTold_IsUnavailable_AndNothingIsWritten()
    {
        _answers.Given[(Read, OwnFamily)] = NotificationRecipientDecision.Unverified;

        var result = await ReassignAsync(callerReads: true);

        result.Outcome.Should().Be(DispositionOutcome.Unavailable);
        _store.Replaces.Should().Be(0);
    }

    // ── Over the real recipient check ────────────────────────────────────────────────────────────────────────

    /// <summary>The real check, over the same world: its probe, its lists and its identities are the stand-ins of its own tests.</summary>
    private sealed class RealCheck
    {
        public HashSet<Guid> Unreadable { get; } = [];

        public int RightsAsked { get; private set; }

        public NotificationRecipientAccess Over(IGenericEntityService entities)
        {
            var identity = new InMemoryContactIdentityStore();
            identity.AddSystemUser(User, oid: null, email: null);
            var probe = new Mock<CallerRecordAccessProbe>(
                new HttpClient(), new ConfigurationBuilder().Build(), NullLogger<CallerRecordAccessProbe>.Instance, null!, null!);
            probe.Setup(p => p.GetPrincipalRightsAppOnlyOrUnknownAsync(User, It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .Returns((Guid _, string _, Guid id, CancellationToken _) =>
                {
                    RightsAsked++;
                    return Task.FromResult<AccessRights?>(Unreadable.Contains(id) ? AccessRights.None : AccessRights.Read);
                });
            return new NotificationRecipientAccess(
                probe.Object,
                new SecureShareNoAccessGuard(
                    new GrantPolicyTestDoubles.FlagStubParticipationService(defaultFlags: RootRecordFlags.None), new GrantPolicyTestDoubles.SeamNoAccessListReader(), identity, entities, NullLogger<SecureShareNoAccessGuard>.Instance),
                new CoreAncestorResolver(entities, CoreAncestorResolverFixtures.ProbeReturning(CoreAncestorResolverFixtures.AllRootColumns), NullLogger<CoreAncestorResolver>.Instance),
                NotificationRecipientAccessDoubles.InternalIdentities(), new ExternalVisibilitySeamStub().Seam, Mock.Of<IDirectThreadAccessService>(), entities,
                NullLogger<NotificationRecipientAccess>.Instance);
        }
    }

    [Fact]
    public async Task OverTheRealCheck_TheRightAndItsFamilyMustBeReadable()
    {
        // As the records are: the stamped family is the family.
        _world.Set(Right, RightId, "sprk_regardingipfamily", Ref(Family, OwnFamily));
        _world.Set(Right, ParentRight, "sprk_regardingipfamily", Ref(Family, ParentFamily));
        var check = new RealCheck();
        var entities = SecureChildShareWorld.EntitiesOver(() => _world);
        entities.Setup(e => e.GetEntitySetNameAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync((string table, CancellationToken _) => table + "s");
        Task<bool> May() => Access(recipients: check.Over(entities.Object), entities: entities.Object).CanUserReadAsync(RightId, User, CancellationToken.None);

        (await May()).Should().BeTrue();
        // One check of a right with two families and two parent rights: a fixed number of reads, whoever is named.
        check.RightsAsked.Should().Be(2, "the right and its family");
        (_world.Queries.Count + _world.RowReads).Should().Be(ReadsOfOneCheck, "read: {0}; rows by id: {1}", string.Join(",", _world.QueriedTables), _world.RowReads);

        // A right that names two different families: the real check cannot tell what governs it.
        _world.Set(Right, RightId, "sprk_regardingipfamily", Ref(Family, StampedFamily));
        await FluentActions.Awaiting(May).Should().ThrowAsync<CandidateUnavailableException>();
        _world.Set(Right, RightId, "sprk_regardingipfamily", Ref(Family, OwnFamily));

        foreach (var hidden in new[] { OwnFamily, RightId })
        {
            check.Unreadable.Clear();
            check.Unreadable.Add(hidden);
            (await May()).Should().BeFalse();
        }
    }

    private const int ReadsOfOneCheck = 9;
}
