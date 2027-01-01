using System.Runtime.CompilerServices;
using System.ServiceModel;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution.Intake;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Tests.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Tests.Services.Rules.Store;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Intake;

/// <summary>
/// spaarke-rules-engine-r1 task 500b: the register of docket candidates: what an entry holds and how it closes with the finished write. What the check finds is in
/// <c>CandidateRegisterTests.Check.cs</c>; opening an entry with a candidate's create is in <c>RecordCreationServicePipelineSeamTests.CandidateRegister</c>.
/// </summary>
public sealed partial class CandidateRegisterTests
{
    private readonly CandidateWorld _world = new();
    private readonly FakeCandidateAccess _access = new();
    private readonly ListLogger<CandidateRegisterCheck> _log = new();

    private Task<bool> CheckAsync()
    {
        var recorder = new CandidateActionRecorder(
            (RecordCreationService)RuntimeHelpers.GetUninitializedObject(typeof(RecordCreationService)), _world.Mock.Object, _world.Store(), _world.Register,
            (JobSubmissionService)RuntimeHelpers.GetUninitializedObject(typeof(JobSubmissionService)), _world.Lease, _world.Clock, NullLogger<CandidateActionRecorder>.Instance);
        return new CandidateRegisterCheck(_world.Store(), _world.Register, recorder, _access, _world.Notifier(_access), _world.Mock.Object, _world.Clock, _log).RunAsync(default);
    }

    /// <summary>A stored candidate with its entry.</summary>
    private async Task<DocketCandidate> SeedAsync(DocketCandidate? candidate = null, Func<RunCandidate, RunCandidate>? entry = null, bool open = true)
    {
        var seeded = _world.Seed(candidate ?? Cand.Candidate());
        await _world.RegisterAsync(seeded.Id, seeded.RightId, entry, open);
        return seeded;
    }

    private Task OpenAsync(Guid id) => _world.Register.OpenCandidateAsync(id, Cand.Right, ProcessingJobType.RulesEvaluation, CandidateWorld.Configuration, default);

    private static DocketCandidate Dismissed(DocketCandidate candidate) =>
        candidate with { State = CandidateState.Dismissed, DispositionedBy = Cand.Person, DispositionedAt = new DateTimeOffset(2026, 12, 11, 9, 0, 0, TimeSpan.Zero) };

    private int Errors => _log.Lines.Count(l => l.StartsWith("Error ", StringComparison.Ordinal));

    [Fact(DisplayName = "500b must-fire: an entry is one open run row, owned in its create by the Secure Record owner team, with ids and states only")]
    public async Task AnEntry_HoldsIdsAndStatesOnly()
    {
        var candidate = Cand.Candidate(Cand.Signal(facts: [Cand.Fact("assetNumber", "7654321")]));

        await OpenAsync(candidate.Id);

        var row = _world.Entries.Should().ContainSingle().Subject;
        row.GetAttributeValue<EntityReference>("ownerid").Should().Be(new EntityReference("team", CandidateWorld.SecureTeam));
        row.GetAttributeValue<OptionSetValue>("sprk_jobtype").Value.Should().Be(9);
        row["sprk_name"].Should().Be($"Rules candidate {candidate.Id:N}");
        _world.EntryOf(candidate.Id).Should().Be(new RunCandidate { CandidateId = candidate.Id });
        _world.EntryWrites.Should().Be(1, "the owner is in the create");
        row.Attributes.Values.OfType<EntityReference>().Select(r => r.LogicalName).Should().OnlyContain(t => t == "team" || t == "systemuser", "no lookup to the event or the right");
        row.Attributes.Keys.Should().BeEquivalentTo(
            "ownerid", "sprk_name", "sprk_jobtype", "sprk_status", "sprk_starteddate", "sprk_correlationid", "sprk_idempotencykey", "sprk_payload", "sprk_result",
            "createdby", "modifiedby", "modifiedon");
        string.Join(" ", row.Attributes.Values).Should().NotContain("7654321").And.NotContain(Cand.Code).And.NotContain("feed-1");
    }

    [Theory(DisplayName = "500b must-fire: without exactly one Secure Record owner team no entry is written")]
    [InlineData("no unit", RunRecorder.OwnerTeamNotFoundCode)]
    [InlineData("two units", RunRecorder.OwnerTeamAmbiguousCode)]
    [InlineData("no team", RunRecorder.OwnerTeamNotFoundCode)]
    [InlineData("two teams", RunRecorder.OwnerTeamAmbiguousCode)]
    public async Task WithoutOneOwner_NoEntry(string how, string code)
    {
        if (how == "no unit")
            _world.SecureUnits.Clear();
        if (how == "two units")
            _world.SecureUnits.Add(Guid.NewGuid());
        if (how == "no team")
            _world.SecureTeams.Clear();
        if (how == "two teams")
            _world.SecureTeams.Add(Guid.NewGuid());

        (await FluentActions.Awaiting(() => OpenAsync(Guid.NewGuid())).Should().ThrowAsync<RulesRunOwnerRefusedException>()).Which.RefusalCode.Should().Be(code);

        _world.Entries.Should().BeEmpty();
    }

    [Theory(DisplayName = "500b must-fire: a fault while the entry is opened is thrown")]
    [InlineData("team")]
    [InlineData("create")]
    public async Task AFault_IsThrown(string at)
    {
        _world.OnRegister = use =>
        {
            if (use == at)
                throw new TimeoutException("down");
        };

        await FluentActions.Awaiting(() => OpenAsync(Guid.NewGuid())).Should().ThrowAsync<TimeoutException>();

        _world.Entries.Should().BeEmpty();
    }

    [Theory(DisplayName = "500b must-fire: a row already at the entry's id is used when it is this candidate's own; another one is refused and left as it is")]
    [InlineData("own", null)]
    [InlineData("changed by a person", "ForeignModified")]
    [InlineData("created by a person", "ForeignCreated")]
    [InlineData("another job type", "job_type")]
    [InlineData("another right", "identity")]
    [InlineData("closed", "identity")]
    public async Task ARowAtTheId_IsJudged(string how, string? refused)
    {
        var id = Guid.NewGuid();
        await _world.Register.OpenCandidateAsync(id, how == "another right" ? Cand.OtherRight : Cand.Right, ProcessingJobType.RulesEvaluation, CandidateWorld.Configuration, default);
        var row = _world.EntryRowOf(id);
        if (how == "changed by a person")
            row["modifiedby"] = new EntityReference("systemuser", Cand.Person);
        if (how == "created by a person")
            row["createdby"] = new EntityReference("systemuser", Cand.Person);
        if (how == "another job type")
            row["sprk_jobtype"] = new OptionSetValue(7);
        if (how == "closed")
            (await _world.Register.WriteCandidateAsync((await _world.Register.ReadCandidateAsync(id, default))!, new RunCandidate { CandidateId = id }, false, default)).Should().BeTrue();
        var writes = _world.EntryWrites;

        if (refused is null)
            await OpenAsync(id);
        else
            (await FluentActions.Awaiting(() => OpenAsync(id)).Should().ThrowAsync<RulesRunRefusedException>()).Which.Reason.Should().Be(refused);

        _world.Entries.Should().ContainSingle();
        _world.EntryWrites.Should().Be(writes);
    }

    [Theory(DisplayName = "500b must-fire: when the id is taken while the entry is created, the row there is judged, and without one the fault is thrown")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnIdTakenMeanwhile_IsReadAgain(bool there)
    {
        var id = Guid.NewGuid();
        var once = true;
        _world.OnRegister = use =>
        {
            if (use != "create" || !once)
                return;
            once = false;
            if (there)
                OpenAsync(id).GetAwaiter().GetResult();
            else
                throw CandidateWorld.IdTaken();
        };

        var open = FluentActions.Awaiting(() => OpenAsync(id));

        if (there)
            await open.Should().NotThrowAsync();
        else
            await open.Should().ThrowAsync<FaultException<OrganizationServiceFault>>();
        _world.Entries.Should().HaveCount(there ? 1 : 0);
    }

    [Theory(DisplayName = "500b must-fire: an entry somebody else created or changed is not used; must-not-fire: the application's own is")]
    [InlineData("own", true)]
    [InlineData("modified", false)]
    [InlineData("modified on behalf", false)]
    [InlineData("created", false)]
    [InlineData("another candidate's", false)]
    public async Task OnlyTheApplicationsOwnEntry_IsUsed(string who, bool used)
    {
        var id = Guid.NewGuid();
        await _world.RegisterAsync(id, Cand.Right, c => c with { Deleted = true });
        var app = new EntityReference("systemuser", CandidateWorld.App);
        if (who == "another candidate's")
        {
            _world.EntryRowOf(id)["sprk_result"] =
                ((string)_world.EntryRowOf(id)["sprk_result"]).Replace(id.ToString("D"), Guid.NewGuid().ToString("D"), StringComparison.OrdinalIgnoreCase);
        }
        else if (who != "own")
        {
            _world.ChangeEntry(id, row =>
            {
                if (who == "modified on behalf")
                    (row["modifiedby"], row["modifiedonbehalfby"]) = (app, new EntityReference("systemuser", Cand.Person));
                if (who == "created")
                    (row["modifiedby"], row["createdby"]) = (app, new EntityReference("systemuser", Cand.Person));
            });
        }

        ((await _world.Register.ReadCandidateAsync(id, default)) is not null).Should().Be(used);
        (await _world.Register.ReadCandidatesAsync([id], default)).Should().HaveCount(used ? 1 : 0);
        (await _world.Register.CandidatesToCheckAsync(10, default)).Should().HaveCount(used ? 1 : 0);
        var (cases, leftOut) = await _world.Register.CandidateCasesAsync(default);
        cases.Should().HaveCount(used ? 1 : 0);
        leftOut.Should().Be(!used && who != "created", "a row a person created is no entry");
        (await _world.Register.ChangeCandidateAsync(id, c => c with { EventNotTold = true }, default)).Should().Be(used);
    }

    [Theory(DisplayName = "500b: a change of an entry is made on what is stored when it is written, open or closed")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AChange_IsMadeOnTheStoredEntry(bool open)
    {
        var id = Guid.NewGuid();
        await _world.RegisterAsync(id, Cand.Right, open: open);
        var other = true;
        _world.OnRegister = use =>
        {
            if (use != "update" || !other)
                return;
            other = false;
            _world.Register.ChangeCandidateAsync(id, c => c with { RefusedReviewer = Cand.Reviewer }, default).GetAwaiter().GetResult();
        };

        (await _world.Register.ChangeCandidateAsync(id, c => c with { EventNotTold = true }, default)).Should().BeTrue();

        _world.EntryOf(id)!.RefusedReviewer.Should().Be(Cand.Reviewer);
        _world.EntryOf(id)!.EventNotTold.Should().BeTrue();
        _world.IsOpen(id).Should().Be(open);
    }

    [Fact(DisplayName = "500b must-fire: the finished write closes the entry in the same transaction; must-not-fire: another write does not touch the register")]
    public async Task TheFinishedWrite_ClosesTheEntry()
    {
        var candidate = await SeedAsync(entry: c => c with { RefusedReviewer = Cand.Reviewer, EventNotTold = true });
        var store = _world.Store();
        var writes = _world.EntryWrites;

        var reassigned = (await store.ReplaceAsync(candidate with { OwnerId = Cand.Reviewer }, 1, default)).Candidate!;
        (_world.EntryWrites, _world.Transactions.Count).Should().Be((writes, 0));

        var finished = await store.ReplaceAsync(Dismissed(reassigned), 2, default);

        finished.Outcome.Should().Be(CandidateStoreOutcome.Replaced);
        _world.Transactions.Should().ContainSingle().Which.Should().Equal("sprk_event", "sprk_processingjob");
        _world.IsOpen(candidate.Id).Should().BeFalse();
        _world.EntryOf(candidate.Id).Should().Be(new RunCandidate { CandidateId = candidate.Id, Stored = true, EventNotTold = true }, "what nobody was told stays");
        (await store.FindAsync(candidate.Id, default))!.IsFinished.Should().BeTrue();
    }

    [Theory(DisplayName = "500b must-fire: an entry that cannot take part does not hold a decision up: the candidate is written alone, and the check closes the entry")]
    [InlineData("unreadable")]
    [InlineData("changed before")]
    [InlineData("changed in between")]
    [InlineData("deleted in between")]
    public async Task AnEntryInTheWay_DoesNotHoldTheDecisionUp(string how)
    {
        var candidate = await SeedAsync();
        if (how == "unreadable")
        {
            _world.OnRegister = use =>
            {
                if (use == "read")
                    throw new TimeoutException("down");
            };
        }

        if (how == "changed before")
            _world.ChangeEntry(candidate.Id, _ => { });
        if (how == "changed in between")
        {
            _world.BeforeTransaction = () =>
                _world.Register.ChangeCandidateAsync(candidate.Id, c => c with { RefusedReviewer = Cand.Reviewer }, default).GetAwaiter().GetResult();
        }

        if (how == "deleted in between")
            _world.BeforeTransaction = () => _world.RemoveEntry(candidate.Id);

        (await _world.Store().ReplaceAsync(Dismissed(candidate), 1, default)).Outcome.Should().Be(CandidateStoreOutcome.Replaced);

        (await _world.Store().FindAsync(candidate.Id, default))!.State.Should().Be(CandidateState.Dismissed);
        if (how is not ("unreadable" or "changed in between"))
            return;

        _world.OnRegister = null;
        _world.IsOpen(candidate.Id).Should().BeTrue();
        (await CheckAsync()).Should().BeTrue();
        _world.IsOpen(candidate.Id).Should().BeFalse();
        _world.EntryOf(candidate.Id)!.RefusedReviewer.Should().BeNull();
    }

    [Theory(DisplayName = "500b must-fire: a candidate that changed or is gone is neither finished nor closed in the register")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARefusedFinishedWrite_LeavesTheEntryOpen(bool gone)
    {
        var candidate = await SeedAsync();
        _world.BeforeTransaction = () =>
        {
            if (gone)
                _world.Remove(candidate.Id);
            else
                _world.Change(candidate.Id, _ => { });
        };

        (await _world.Store().ReplaceAsync(Dismissed(candidate), 1, default)).Outcome
            .Should().Be(gone ? CandidateStoreOutcome.NotFound : CandidateStoreOutcome.Conflict);

        _world.IsOpen(candidate.Id).Should().BeTrue();
        _world.Updates.Should().BeEmpty();
    }

    [Fact(DisplayName = "500b must-fire: a finished write whose outcome is not known is thrown, and is not sent again alone")]
    public async Task AnUnknownOutcome_IsThrown()
    {
        var candidate = await SeedAsync();
        _world.BeforeTransaction = () => throw new DataverseTransactionException("no answer", null, true, new TimeoutException());

        await FluentActions.Awaiting(() => _world.Store().ReplaceAsync(Dismissed(candidate), 1, default)).Should().ThrowAsync<DataverseTransactionException>();

        _world.Updates.Should().BeEmpty();
    }
}
