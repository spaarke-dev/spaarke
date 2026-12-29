using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Rules.Catalog;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Intake;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Intake;
using Sprk.Bff.Api.Tests.Services.Rules.Intake.Gate;
using Xunit;
using Directory = Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory;

namespace Sprk.Bff.Api.Tests.Seam.RecordCreation;

/// <summary>
/// spaarke-rules-engine-r1 task 500b: a docket candidate's create through the real <c>RecordCreationService</c>, and the store over what that create wrote.
/// </summary>
public sealed partial class RecordCreationServicePipelineSeamTests
{
    private readonly CandidateWorld _candidates = new();
    private readonly Sprk.Bff.Api.Tests.Services.Rules.Store.ListLogger<CandidateEventCreator> _creatorLog = new();

    private static readonly Guid CandidateFamily = Guid.Parse("500b0000-0000-4000-8000-0000000000fa");

    /// <summary>The matched right, in an ordinary or a secure family.</summary>
    private void TheMatchedRight(bool secure = false)
    {
        _world.WithRecord("sprk_ipfamily", CandidateFamily, secure ? Directory.SecureBu : Directory.ChildBu, isSecure: secure,
            owningTeam: secure ? Directory.SecureNamedTeam : Directory.ChildTeam);
        _world.WithRecord("sprk_ipright", Cand.Right, Directory.ChildBu, isSecure: false, owningTeam: Directory.ChildTeam, extra: new()
        {
            ["sprk_familyid"] = new EntityReference("sprk_ipfamily", CandidateFamily),
            ["sprk_regardingipfamily"] = new EntityReference("sprk_ipfamily", CandidateFamily),
        });
        _stamps.WithColumn("sprk_event", "sprk_regardingipright").WithColumn("sprk_event", "sprk_regardingipfamily");
        _stamps.Row("sprk_ipright", Cand.Right, [("sprk_familyid", "sprk_ipfamily", CandidateFamily), ("sprk_regardingipfamily", "sprk_ipfamily", CandidateFamily)]);
    }

    private DataverseCandidateStore CandidateStore(FakeCandidateAccess? access = null)
    {
        _candidates.CreatedElsewhere = () =>
        {
            lock (_creates)
                return [.. _creates.Where(c => c.Table == "sprk_event").Select(c => CandidateWorld.RowOf(c.Id, c.Fields.Where(f => !f.Key.StartsWith("ownerid", StringComparison.Ordinal)).ToDictionary()))];
        };
        return _candidates.Store(new CandidateEventCreator(Service(), _candidates.Mock.Object, _candidates.Register, CandidateWorld.Configuration, _creatorLog),
            reviewer: access is null ? null : _candidates.Reviewers(access));
    }

    [Theory(DisplayName = "500b must-fire: a candidate is one create, filed under and owned through its right, with origin Engine, its key, its seal and no rule stamp")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CandidateCreate_IsFiledUnderItsRight(bool secure)
    {
        TheMatchedRight(secure);
        var candidate = Cand.Candidate(Cand.Signal(facts: [Cand.Fact("claims", "a-value-from-the-source")])) with { SourceDocumentId = Guid.NewGuid() };

        var result = await CandidateStore().CreateAsync(candidate, CancellationToken.None);

        result.Outcome.Should().Be(CandidateStoreOutcome.Created);
        var (_, id, fields) = _creates.Should().ContainSingle("the row and its seal are one write").Subject;
        result.Candidate.Should().BeEquivalentTo(candidate with { Id = id, Version = 1 });
        (Owner(fields) == Directory.SecureNamedTeam).Should().Be(secure, "the owner follows the right");
        Owner(fields).Should().NotBeEmpty();
        Bind(fields, "sprk_RegardingIPRight@odata.bind").Should().Be($"/sprk_iprights({Cand.Right:D})");
        Bind(fields, "sprk_EngineRight@odata.bind").Should().Be($"/sprk_iprights({Cand.Right:D})");
        _stamps.Lookup("sprk_event", id, "sprk_regardingipfamily").Should().Be(CandidateFamily, "the row reaches the right's family");
        fields.Keys.Should().NotContain(k => k.StartsWith("sprk_RegardingMatter", StringComparison.OrdinalIgnoreCase));
        IntOf(fields, "sprk_source").Should().Be(5);
        StringOf(fields, "sprk_eventtypecode").Should().Be("SYS.DOCKET_CANDIDATE");
        StringOf(fields, "sprk_intentkey").Should().Be(candidate.Key.ToClaimKey());
        StringOf(fields, "sprk_eventname").Should().Be("Docket candidate");
        StringOf(fields, "sprk_engineseal").Should().StartWith("v1:sha256:");
        $"{fields["sprk_candidatefinished"]}".Should().Be("False", "a new candidate is not finished");
        fields.Keys.Should().NotContain(
            ["sprk_rulekey", "sprk_ruleversion", "sprk_releaseid", "sprk_contenthash", "sprk_runid", "sprk_SourceAction@odata.bind", "sprk_memberkey", "sprk_blockid", "sprk_basedate"]);
        fields.Where(f => f.Key != "sprk_candidatepayload").Should().NotContain(f => $"{f.Value}".Contains("a-value-from-the-source", StringComparison.Ordinal));
        fields.Keys.Should().NotContain(k => k.StartsWith("sprk_SourceDocument", StringComparison.OrdinalIgnoreCase) || k.StartsWith("sprk_AssignedTo", StringComparison.OrdinalIgnoreCase));

        (await CandidateStore().FindAsync(id, CancellationToken.None)).Should().BeEquivalentTo(result.Candidate, "the store accepts its own row");
    }

    private static readonly Guid CandidateSharee = Guid.Parse("500b0000-0000-4000-8000-0000000000fb");
    private static readonly Guid CandidateParentRight = Guid.Parse("500b0000-0000-4000-8000-0000000000fc");
    private static readonly Guid CandidateParentFamily = Guid.Parse("500b0000-0000-4000-8000-0000000000fd");

    /// <summary>A family with a level and, when it is secure, a person it is shared with; in every world of the pipeline.</summary>
    private void AFamily(Guid id, bool isSecure, int level)
    {
        _world.WithRecord("sprk_ipfamily", id, isSecure ? Directory.SecureBu : Directory.ChildBu, isSecure: isSecure,
            owningTeam: isSecure ? Directory.SecureNamedTeam : Directory.ChildTeam);
        _stamps.Row("sprk_ipfamily", id).Set("sprk_ipfamily", id, InheritedAccessPermission.Column, new OptionSetValue(level));
        if (!isSecure)
        {
            _shareWorld.OrdinaryRoot("sprk_ipfamily", id);
            return;
        }

        _shareWorld.SecureRoot("sprk_ipfamily", id);
        _shareTable.Seed("sprk_ipfamily", id, DataversePrincipalRef.User(CandidateSharee), CollaborateMask);
    }

    /// <summary>A right with the level of its family; in every world of the pipeline.</summary>
    private void ARight(Guid id, Guid family, bool isSecure, int level, Guid? parent = null)
    {
        List<(string Column, string Target, Guid Id)> filed =
            [("sprk_familyid", "sprk_ipfamily", family), ("sprk_regardingipfamily", "sprk_ipfamily", family)];
        if (parent is { } above)
            filed.Add(("sprk_parentrightid", "sprk_ipright", above));
        _world.WithRecord("sprk_ipright", id, isSecure ? Directory.SecureBu : Directory.ChildBu, isSecure: false,
            owningTeam: isSecure ? Directory.SecureNamedTeam : Directory.ChildTeam,
            extra: filed.ToDictionary(f => f.Column, f => (object)new EntityReference(f.Target, f.Id)));
        _stamps.Row("sprk_ipright", id, [.. filed]).Set("sprk_ipright", id, InheritedAccessPermission.Column, new OptionSetValue(level));
        if (isSecure)
            _shareWorld.SecureChild("sprk_ipright", id, [.. filed]);
        else
            _shareWorld.OrdinaryChild("sprk_ipright", id, [.. filed]);
    }

    [Theory(DisplayName = "502 must fire: a candidate's row has the owner and the Access Permission of its right, and the share step ran for it")]
    [InlineData("an ordinary right", false, InheritedAccessPermission.Standard)]
    [InlineData("a right the secure team owns", true, InheritedAccessPermission.Standard)]
    [InlineData("a Restricted right", false, InheritedAccessPermission.Restricted)]
    [InlineData("a right of a secure family", true, InheritedAccessPermission.Restricted)]
    [InlineData("a right below a parent right of a secure family", true, InheritedAccessPermission.Restricted)]
    public async Task CandidateCreate_HasTheOwnerTheLevelAndTheSharesOfItsRight(string where, bool isSecure, int level)
    {
        var isBelowAParent = where.Contains("parent right", StringComparison.Ordinal);
        var isShared = where.EndsWith("secure family", StringComparison.Ordinal);
        _stamps.WithColumn("sprk_event", "sprk_regardingipright").WithColumn("sprk_event", "sprk_regardingipfamily");
        AFamily(CandidateFamily, isSecure: isShared && !isBelowAParent, isBelowAParent ? InheritedAccessPermission.Standard : level);
        if (isBelowAParent)
        {
            AFamily(CandidateParentFamily, isSecure: true, level);
            ARight(CandidateParentRight, CandidateParentFamily, isSecure: true, level);
        }

        ARight(Cand.Right, CandidateFamily, isSecure, level, isBelowAParent ? CandidateParentRight : null);

        var result = await CandidateStore().CreateAsync(Cand.Candidate(), CancellationToken.None);

        result.Outcome.Should().Be(CandidateStoreOutcome.Created);
        var (_, id, fields) = _creates.Should().ContainSingle().Subject;
        Owner(fields).Should().Be(isSecure ? Directory.SecureNamedTeam : Directory.ChildTeam);
        (_stamps.RowOf("sprk_event", id).GetAttributeValue<OptionSetValue>(InheritedAccessPermission.Column)?.Value
            ?? (fields.ContainsKey(InheritedAccessPermission.Column) ? IntOf(fields, InheritedAccessPermission.Column) : null)).Should().Be(level);
        Journal().Should().ContainInOrder("owner", "create", "mirror");
        _shareTable.MaskOf("sprk_event", id, DataversePrincipalRef.User(CandidateSharee)).Should().Be(isShared ? CollaborateMask : null);
    }

    [Theory(DisplayName = "500b: the row names its event type when the catalog holds it as a Task type; while the catalog cannot be read, nothing is written")]
    [InlineData("a Task type", true)]
    [InlineData("an Action type", false)]
    [InlineData("unreadable", false)]
    public async Task CandidateCreate_NamesItsEventType(string catalog, bool named)
    {
        TheMatchedRight();
        var type = Guid.NewGuid();
        _candidates.EventTypes = () => catalog == "unreadable"
            ? throw new TimeoutException("down")
            : new EntityCollection([new Entity("sprk_eventtype_ref", type)
            {
                ["sprk_catalogkind"] = new OptionSetValue((int)(named ? EventTypeCatalogKind.Task : EventTypeCatalogKind.Action)),
            }]);
        var create = () => CandidateStore().CreateAsync(Cand.Candidate(), CancellationToken.None);

        if (catalog == "unreadable")
        {
            await create.Should().ThrowAsync<CandidateUnavailableException>();
            _creates.Should().BeEmpty();
            return;
        }

        (await create()).Outcome.Should().Be(CandidateStoreOutcome.Created);
        Bind(_creates.Should().ContainSingle().Subject.Fields, "sprk_EventType_Ref@odata.bind").Should().Be(named ? $"/sprk_eventtype_refs({type:D})" : null);
    }

    [Theory(DisplayName = "500b must-fire: a right that is gone or cannot be read: nothing is written, and the store is unavailable")]
    [InlineData("gone")]
    [InlineData("unreadable")]
    public async Task CandidateCreate_WithoutItsRight_WritesNothing(string how)
    {
        if (how == "unreadable")
        {
            TheMatchedRight();
            _resolverFault = new TimeoutException("down");
        }

        await FluentActions.Awaiting(() => CandidateStore().CreateAsync(Cand.Candidate(), CancellationToken.None)).Should().ThrowAsync<CandidateUnavailableException>();
        _creates.Should().BeEmpty();
    }

    [Theory(DisplayName = "502 must-fire: while the row's owner is not decided nothing is written, no register entry is opened however often it is tried, and one code is logged and answered")]
    [InlineData("the owner is refused")]
    [InlineData("the owner cannot be read")]
    public async Task CandidateCreate_WithoutAnOwner_LeavesNothing(string why)
    {
        var isRefused = why == "the owner is refused";
        TheMatchedRight();
        if (isRefused)
            _world.WithRecord("sprk_ipfamily", CandidateFamily, Directory.ChildBu, isSecure: true, owningTeam: Directory.ChildTeam);
        else
            _resolverFault = new TimeoutException("down");
        var code = isRefused ? CandidateEventCreator.OwnerNotDecidedCode : RecordCreationRefusal.OwnerUnavailableCode;

        for (var attempt = 0; attempt < 2; attempt++)
        {
            (await FluentActions.Awaiting(() => CandidateStore().CreateAsync(Cand.Candidate(), CancellationToken.None)).Should().ThrowAsync<CandidateUnavailableException>())
                .Which.Message.Should().Contain(code).And.NotContain("record_owner_");
        }

        _creates.Should().BeEmpty();
        _candidates.Entries.Should().BeEmpty();
        _logger.Entries.Should().Contain(e => e.Message.Contains(isRefused ? RecordOwnerRefusal.SecureParentNotIsolated : code), "the create itself says why");
        _creatorLog.Lines.Should().HaveCount(2).And.OnlyContain(l => l.Contains(code) && l.Contains(Cand.Right.ToString()) && !l.Contains("record_owner_"));
    }

    [Fact(DisplayName = "502 must-fire: a refusal that is not about the owner is still the create's own, after the register entry")]
    public async Task CandidateCreate_RefusedForAnotherReason_IsTheCreatesOwnAnswer()
    {
        TheMatchedRight();
        WithTestRule(_ => null); // a pre-write rule is a caller's only, so a system create is refused

        (await FluentActions.Awaiting(() => CandidateStore().CreateAsync(Cand.Candidate(), CancellationToken.None)).Should().ThrowAsync<CandidateUnavailableException>())
            .Which.Message.Should().Contain(RecordCreationRefusal.SystemPrincipalUnsupportedCode);

        _creates.Should().BeEmpty();
        _candidates.Entries.Should().ContainSingle();
    }

    [Fact(DisplayName = "500b must-fire: an id that is another table's record is not a right: nothing is written")]
    public async Task CandidateCreate_ForAnotherTablesRecord_WritesNothing()
    {
        TheMatchedRight();
        await FluentActions.Awaiting(() => CandidateStore().CreateAsync(Cand.Candidate(Cand.Signal(right: OrdinaryMatter)), CancellationToken.None))
            .Should().ThrowAsync<CandidateUnavailableException>();
        await FluentActions.Awaiting(() => CandidateStore().CreateAsync(Cand.Candidate() with { RightId = Guid.Empty }, CancellationToken.None))
            .Should().ThrowAsync<ArgumentException>();
        _creates.Should().BeEmpty();
    }

    [Fact(DisplayName = "500b must-fire: a second channel's report is merged into the first, and the same report again writes nothing")]
    public async Task Intake_OfOneEventTwice_StoresOneCandidate()
    {
        TheMatchedRight();
        CandidateIntake Intake() => new(CandidateStore(), NullLogger<CandidateIntake>.Instance);

        var first = await Intake().SubmitAsync(Cand.Signal(), CancellationToken.None);
        var second = await Intake().SubmitAsync(Cand.Signal(CandidateChannel.Email, "mail-1"), CancellationToken.None);
        var again = await Intake().SubmitAsync(Cand.Signal(CandidateChannel.Email, "mail-1"), CancellationToken.None);

        (first.State, second.State, again.State).Should().Be((IntakeState.Created, IntakeState.Merged, IntakeState.Unchanged));
        again.Candidate!.Id.Should().Be(first.Candidate!.Id);
        _creates.Should().ContainSingle();
        _candidates.Updates.Should().ContainSingle();
    }

    [Theory(DisplayName = "500b must-fire: a new candidate is stored with its reviewer, in the row and in the register; without one, or when that cannot be told, it is stored all the same")]
    [InlineData("found")]
    [InlineData("nobody")]
    [InlineData("may not see the right")]
    [InlineData("unreadable")]
    public async Task CandidateCreate_KeepsItsReviewer(string how)
    {
        TheMatchedRight();
        var person = Guid.NewGuid();
        var access = new FakeCandidateAccess { UserCheckFaults = how == "unreadable" };
        if (how != "may not see the right")
            access.ReadableUsers.Add(person);
        _candidates.PutRight(Cand.Right, how == "nobody" ? null : _candidates.PutMatter(inHouse: _candidates.PutContact(person)));

        var result = await new CandidateIntake(CandidateStore(access), NullLogger<CandidateIntake>.Instance).SubmitAsync(Cand.Signal(), CancellationToken.None);

        Guid? expected = how == "found" ? person : null;
        result.State.Should().Be(IntakeState.Created);
        result.Candidate!.OwnerId.Should().Be(expected);
        (await CandidateStore().FindAsync(result.Candidate.Id, CancellationToken.None))!.OwnerId.Should().Be(expected);
        (_candidates.EntryOf(result.Candidate.Id)!.Stored, _candidates.EntryOf(result.Candidate.Id)!.Reviewer).Should().Be((true, expected));
        var fields = _creates.Should().ContainSingle().Subject.Fields;
        fields.Where(f => how != "found" || f.Key != "sprk_candidatepayload").Should().NotContain(
            f => $"{f.Value}".Contains(person.ToString()), "the reviewer is in the payload only, and one who was passed over is nowhere");
        Owner(fields).Should().NotBeEmpty().And.NotBe(person, "the row is owned like any record of its right");
        _candidates.Updates.Should().BeEmpty("being the reviewer changes no owner and shares nothing");
    }

    [Fact(DisplayName = "500b must-fire: the reviewer is looked up for a new candidate only: a candidate that names one keeps it, and an event that joins changes none")]
    public async Task TheReviewer_IsLookedUpOnce()
    {
        TheMatchedRight();
        var (person, other) = (Guid.NewGuid(), Guid.NewGuid());
        var access = new FakeCandidateAccess();
        access.ReadableUsers.UnionWith([person, other]);
        _candidates.PutRight(Cand.Right, _candidates.PutMatter(inHouse: _candidates.PutContact(person)));

        var first = await CandidateStore(access).CreateAsync(Cand.Candidate() with { OwnerId = other }, CancellationToken.None);
        var joined = await new CandidateIntake(CandidateStore(access), NullLogger<CandidateIntake>.Instance)
            .SubmitAsync(Cand.Signal(CandidateChannel.Email, "mail-1"), CancellationToken.None);

        first.Candidate!.OwnerId.Should().Be(other);
        (joined.State, joined.Candidate!.OwnerId).Should().Be((IntakeState.Merged, other));
        access.UserChecks.Should().BeEmpty();
    }

    [Fact(DisplayName = "500b must-fire: two channels that report one event at once make one candidate; the other is told who holds the key, or to try again")]
    public async Task TwoChannelsAtOnce_MakeOneCandidate()
    {
        TheMatchedRight();
        // The second channel comes while the first holds the lease: after the first one's read, before its create.
        var first = CandidateStore();
        CandidateStoreResult? other = null;
        Exception? refused = null;
        _candidates.Lease.BeforeNextRenew = async () =>
        {
            try
            {
                other = await CandidateStore().CreateAsync(Cand.Candidate(), CancellationToken.None);
            }
            catch (CandidateUnavailableException ex)
            {
                refused = ex;
            }
        };

        (await first.CreateAsync(Cand.Candidate(), CancellationToken.None)).Outcome.Should().Be(CandidateStoreOutcome.Created);

        other.Should().BeNull();
        refused.Should().NotBeNull("the lease of the right was held");
        _creates.Should().ContainSingle();
        var retry = await CandidateStore().CreateAsync(Cand.Candidate(), CancellationToken.None);
        (retry.Outcome, retry.Candidate!.Id).Should().Be((CandidateStoreOutcome.KeyHeld, _creates[0].Id));
        _creates.Should().ContainSingle();
    }

    [Fact(DisplayName = "500b must-fire: a report of a corrected event, by its corrected or its first key, finds the candidate and makes no second one")]
    public async Task AReportOfACorrectedEvent_MakesNoSecondCandidate()
    {
        TheMatchedRight();
        var store = CandidateStore();
        var stored = (await store.CreateAsync(Cand.Candidate(), CancellationToken.None)).Candidate!;
        const string corrected = "US.PAT.OA.FINAL.MAILED";
        (await store.ReplaceAsync(stored with { Resolution = new CandidateResolution(corrected, ResolutionMethod.Code), State = CandidateState.Corrected, Original = stored }, 1, CancellationToken.None))
            .Outcome.Should().Be(CandidateStoreOutcome.Replaced);

        foreach (var code in new[] { corrected, Cand.Code })
        {
            var result = await CandidateStore().CreateAsync(Cand.Candidate(Cand.Signal(code: code)), CancellationToken.None);
            (result.Outcome, result.Candidate!.Id).Should().Be((CandidateStoreOutcome.KeyHeld, stored.Id), code);
        }

        _creates.Should().ContainSingle();
    }

    [Theory(DisplayName = "500b must-fire: a key held by a row that is not a candidate is not taken over: the store is unavailable, and a row that was there before leaves no register entry")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AKeyHeldByAnotherRow_IsUnavailable(bool thereBefore)
    {
        TheMatchedRight();
        var candidate = Cand.Candidate();
        if (thereBefore)
            _candidates.Seed(Cand.Candidate(), row => row["createdby"] = new EntityReference("systemuser", Caller));
        _createFaults.Enqueue(NumberTaken());
        _readBack.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_event"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection([new Entity("sprk_event", Guid.NewGuid())]));

        await FluentActions.Awaiting(() => CandidateStore().CreateAsync(candidate, CancellationToken.None)).Should().ThrowAsync<CandidateUnavailableException>();
        _creates.Should().BeEmpty();
        _createAttempts.Should().HaveCount(thereBefore ? 0 : 1);
        _candidates.Entries.Should().HaveCount(thereBefore ? 0 : 1);
    }
}
