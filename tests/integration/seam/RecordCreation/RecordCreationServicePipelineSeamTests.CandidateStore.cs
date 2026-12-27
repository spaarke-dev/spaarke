using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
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

    private DataverseCandidateStore CandidateStore()
    {
        _candidates.CreatedElsewhere = () =>
        {
            lock (_creates)
                return [.. _creates.Where(c => c.Table == "sprk_event").Select(c => CandidateWorld.RowOf(c.Id, c.Fields.Where(f => !f.Key.StartsWith("ownerid", StringComparison.Ordinal)).ToDictionary()))];
        };
        return _candidates.Store(new CandidateEventCreator(Service(), _candidates.Mock.Object, _candidates.Register, CandidateWorld.Configuration, _creatorLog));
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
