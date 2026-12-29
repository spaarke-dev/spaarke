using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Evaluation.Ip;
using Sprk.Bff.Api.Services.Rules.Execution.Intake;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Tests.Services.Rules.Intake.Gate;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Intake;

// Task 500b: the Action of a confirmed candidate that is not what was confirmed reaches an administrator, its confirmer and its reviewer.
public sealed partial class CandidateRegisterTests
{
    private const string Moved = "moved";
    private const string NotAsConfirmed = "not_as_confirmed";

    private static Guid ActionOf(DocketCandidate candidate) => CandidateActionRecorder.ActionIdOf(candidate.Id, candidate.ActionEntry);

    /// <summary>A finished candidate a person confirmed, its closed entry, and its Action as it was recorded, a day later. Both people may read the right.</summary>
    private async Task<DocketCandidate> AConfirmedOneAsync(Action<Entity>? change = null, Func<RunCandidate, RunCandidate>? entry = null, bool aDayLater = true, int actionEntry = 1)
    {
        _access.ReadableUsers.UnionWith([Cand.Person, Cand.Reviewer]);
        var candidate = Cand.Candidate() with { ActionEntry = actionEntry };
        candidate = await SeedAsync(candidate with
        {
            State = CandidateState.Confirmed,
            DispositionedBy = Cand.Person,
            DispositionedAt = _world.Clock.GetUtcNow(),
            OwnerId = Cand.Reviewer,
            ActionEventId = ActionOf(candidate),
        }, entry, open: false);
        var action = new Entity("sprk_event", ActionOf(candidate));
        AsConfirmed(action, candidate);
        change?.Invoke(action);
        _world.Put(action);
        if (aDayLater)
            ADayLater();
        return candidate;
    }

    private void ADayLater() => _world.Clock.Advance(CandidateRegisterCheck.ActionCheckedEvery + TimeSpan.FromHours(1));

    private static void AsConfirmed(Entity action, DocketCandidate candidate)
    {
        action["createdby"] = new EntityReference("systemuser", CandidateWorld.App);
        action["sprk_source"] = new OptionSetValue(EngineSystemSource);
        action["sprk_intentkey"] = CandidateActionRecorder.ClaimOf(candidate.Id);
        action["sprk_eventtypecode"] = candidate.Resolution.ActionTypeCode;
        action["sprk_basedate"] = candidate.OfficeDate.ToDateTime(TimeOnly.MinValue);
        action["sprk_regardingipright"] = new EntityReference("sprk_ipright", candidate.RightId);
    }

    private static int EngineSystemSource => Sprk.Bff.Api.Services.Rules.Execution.EngineEventRegardingLock.SystemSourceValue;

    private static void MoveIt(Entity action) => action["sprk_regardingipright"] = new EntityReference("sprk_ipright", Cand.OtherRight);

    private async Task CasesAre(params (DocketCandidate Candidate, string Reason)[] expected) =>
        (await _world.Store().CasesAsync(default)).Cases.Should().BeEquivalentTo(
            expected.Select(e => new CandidateCase(e.Candidate.Id, "actionNotAsConfirmed", e.Reason, e.Candidate.RightId)));

    [Theory(DisplayName = "500b must-fire: an Action that is not what was confirmed is a case under the right it was confirmed for, and the confirmer and the reviewer are told once")]
    [InlineData("another right", Moved)]
    [InlineData("no right", Moved)]
    [InlineData("the type", NotAsConfirmed)]
    [InlineData("the date", NotAsConfirmed)]
    [InlineData("no type", NotAsConfirmed)]
    [InlineData("no date", NotAsConfirmed)]
    [InlineData("a type whose date is on the right", NotAsConfirmed)]
    [InlineData("its claim", NotAsConfirmed)]
    [InlineData("its creator", NotAsConfirmed)]
    [InlineData("an engine stamp", NotAsConfirmed)]
    public async Task AChangedAction_ReachesThem(string how, string reason)
    {
        var candidate = await AConfirmedOneAsync(action =>
        {
            switch (how)
            {
                case "another right": MoveIt(action); break;
                case "no right": action.Attributes.Remove("sprk_regardingipright"); break;
                case "the type": action["sprk_eventtypecode"] = "US.PAT.OA.FINAL.MAILED"; break;
                case "the date": action["sprk_basedate"] = action.GetAttributeValue<DateTime>("sprk_basedate").AddDays(1); break;
                case "no type": action.Attributes.Remove("sprk_eventtypecode"); break;
                case "no date": action.Attributes.Remove("sprk_basedate"); break;
                case "a type whose date is on the right": action["sprk_eventtypecode"] = IpCreatingActionBaseDate.FilingCode; break;
                case "its claim": action["sprk_intentkey"] = CandidateActionRecorder.ClaimOf(Guid.NewGuid()); break;
                case "its creator": action["createdby"] = new EntityReference("systemuser", Cand.Person); break;
                case "an engine stamp": action["sprk_rulekey"] = "a rule"; break;
            }
        });

        (await CheckAsync()).Should().BeTrue();
        (await CheckAsync()).Should().BeTrue();

        await CasesAre((candidate, reason));
        _world.Told.Should().Equal(Cand.Person, Cand.Reviewer);
        _world.Outbox.Should().OnlyContain(row => (string)row["sprk_envelope"] ==
            $"{{\"kind\":\"rules-notice\",\"regardingRecordId\":\"{candidate.RightId:D}\",\"regardingRecordType\":\"sprk_ipright\",\"ruleKey\":\"\",\"outcomeKind\":\"candidate-action-changed\"}}");
        _access.UserChecks.Should().Equal(Cand.Person, Cand.Reviewer);
        _world.IsOpen(candidate.Id).Should().BeFalse();
    }

    [Fact(DisplayName = "500b must-not-fire: an Action that is as confirmed is no case; it is compared once a day, not in every run")]
    public async Task AnUnchangedAction_IsNoCase()
    {
        var candidate = await AConfirmedOneAsync(aDayLater: false);

        await CheckAsync();
        _world.EntryOf(candidate.Id)!.ActionCheckedAt.Should().BeNull("a day has not passed");
        ADayLater();
        await CheckAsync();
        var first = _world.EntryOf(candidate.Id)!.ActionCheckedAt;
        first.Should().NotBeNull();
        _world.Clock.Advance(TimeSpan.FromHours(1));
        await CheckAsync();
        _world.EntryOf(candidate.Id)!.ActionCheckedAt.Should().Be(first);

        await CasesAre();
        _world.Outbox.Should().BeEmpty();
    }

    [Fact(DisplayName = "500b must-fire: what an evaluation recorded is told by the next run, without waiting for the day")]
    public async Task WhatTheEvaluationFound_IsToldNext()
    {
        var candidate = await AConfirmedOneAsync(MoveIt, entry => entry with { ActionMismatch = Moved }, aDayLater: false);
        await CasesAre((candidate, Moved));

        (await CheckAsync()).Should().BeTrue();

        _world.Told.Should().Equal(Cand.Person, Cand.Reviewer);
    }

    [Fact(DisplayName = "500b must-fire: an Action that is as confirmed again ends the case, and a later difference is told anew; without that, each reason is told once")]
    public async Task ARestoredAction_EndsTheCase()
    {
        var candidate = await AConfirmedOneAsync(MoveIt);
        await CheckAsync();

        _world.Change(ActionOf(candidate), action => { AsConfirmed(action, candidate); action.Attributes.Remove("sprk_basedate"); });
        await CheckAsync();
        await CasesAre((candidate, NotAsConfirmed));
        _world.Outbox.Should().HaveCount(4);
        _world.Change(ActionOf(candidate), action => { AsConfirmed(action, candidate); MoveIt(action); });
        await CheckAsync();
        await CasesAre((candidate, Moved));
        _world.Outbox.Should().HaveCount(4, "both reasons were told, and it was never as confirmed in between");

        _world.Change(ActionOf(candidate), action => AsConfirmed(action, candidate));
        await CheckAsync();
        await CasesAre();
        _world.Outbox.Should().HaveCount(4);

        _world.Change(ActionOf(candidate), MoveIt);
        ADayLater();
        await CheckAsync();
        await CasesAre((candidate, Moved));
        _world.Outbox.Should().HaveCount(6);
    }

    [Theory(DisplayName = "500b must-not-fire: a deleted Action is neither a case nor a notice, and ends the case it had")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ADeletedAction_IsNeither(bool hadACase)
    {
        var candidate = await AConfirmedOneAsync(entry: entry => entry with { ActionMismatch = hadACase ? Moved : null });
        _world.Remove(ActionOf(candidate));

        (await CheckAsync()).Should().BeTrue();

        await CasesAre();
        _world.Outbox.Should().BeEmpty();
        _world.EntryOf(candidate.Id)!.ActionRestored.Should().Be(0, "gone is not as confirmed");
        _world.EventsRetrieved.Should().Equal(hadACase ? [ActionOf(candidate)] : []);
    }

    [Theory(DisplayName = "500b must-not-fire: what is not known neither ends a case nor makes one")]
    [InlineData("the Action is not found, and the read by id faults", true)]
    [InlineData("the Action is not found, and the read by id finds it", true)]
    [InlineData("the candidate is not read whole", true)]
    [InlineData("the candidate is not read whole", false)]
    [InlineData("the candidate is not found, and the read by id faults", false)]
    [InlineData("the application is not known", true)]
    [InlineData("the application is not known", false)]
    public async Task WhatIsNotKnown_ChangesNothing(string how, bool hadACase)
    {
        var candidate = await AConfirmedOneAsync(hadACase ? null : MoveIt, entry => entry with { ActionMismatch = hadACase ? NotAsConfirmed : null });
        switch (how)
        {
            case "the Action is not found, and the read by id faults":
                _world.Remove(ActionOf(candidate));
                _world.OnEventRetrieve = _ => throw new TimeoutException("down");
                break;
            case "the Action is not found, and the read by id finds it":
                _world.Remove(ActionOf(candidate));
                _world.OnEventRetrieve = id => _world.Put(new Entity("sprk_event", id));
                break;
            case "the candidate is not read whole":
                _world.Change(candidate.Id, row => row.Attributes.Remove("sprk_candidatepayload"));
                break;
            case "the candidate is not found, and the read by id faults":
                _world.Remove(candidate.Id);
                _world.OnEventRetrieve = _ => throw new TimeoutException("down");
                break;
        }

        if (how == "the application is not known")
        {
            var entries = _world.EntryWrites;
            _world.Identity = Guid.Empty;
            await CheckAsync();
            _world.Identity = CandidateWorld.App;
            _world.EntryWrites.Should().Be(entries);
        }
        else
        {
            await CheckAsync();
            _log.Lines.Should().Contain(l => l.Contains("1 not known this time") && l.Contains("confirmed Actions"));
        }

        var after = _world.EntryOf(candidate.Id)!;
        (after.ActionMismatch, after.ActionRestored, after.ActionCheckedAt).Should().Be((hadACase ? NotAsConfirmed : null, 0, null));
        _world.Outbox.Should().BeEmpty();
    }

    [Fact(DisplayName = "500b must-fire: an Action whose candidate is gone is a case; nobody else is known, so nobody is told")]
    public async Task AnActionWithoutItsCandidate_IsACase()
    {
        var candidate = await AConfirmedOneAsync();
        _world.Remove(candidate.Id);

        (await CheckAsync()).Should().BeTrue();

        await CasesAre((candidate, NotAsConfirmed));
        _world.Outbox.Should().BeEmpty();
    }

    [Fact(DisplayName = "500b must-fire: a refused row and a changed Action of one candidate are two cases, and the second ends when the Action is as confirmed")]
    public async Task ARefusedRow_DoesNotHideTheOther()
    {
        var candidate = await AConfirmedOneAsync(entry: entry => entry with { ActionMismatch = Moved, RefusedReason = "seal" });
        (await _world.Store().CasesAsync(default)).Cases.Select(c => (c.Kind, c.Reason)).Should().BeEquivalentTo([("rowRefused", "seal"), ("actionNotAsConfirmed", Moved)]);

        await CheckAsync();

        await CasesAre();
        _world.EntryOf(candidate.Id)!.ActionRestored.Should().Be(1);
    }

    [Fact(DisplayName = "500b must-fire: the Action of a refused row has its turn a day after it was compared, although every run writes the entry; must-not-fire: before that day")]
    public async Task ARefusedRow_KeepsItsTurn()
    {
        var candidate = await AConfirmedOneAsync();
        await CheckAsync();
        _world.EntryOf(candidate.Id)!.ActionCheckedAt.Should().NotBeNull();
        _world.Change(candidate.Id, row =>
        {
            row["sprk_engineseal"] = "v1:sha256:" + new string('0', 64);
            row["modifiedon"] = DateTime.UtcNow;
        });
        _world.Change(ActionOf(candidate), MoveIt);

        for (var run = 0; run < 3; run++)
        {
            _world.Clock.Advance(TimeSpan.FromHours(7));
            await CheckAsync();
            _world.EntryOf(candidate.Id)!.RefusedReason.Should().NotBeNull();
            _world.EntryOf(candidate.Id)!.ActionMismatch.Should().BeNull("a day has not passed since it was compared");
        }

        _world.Clock.Advance(TimeSpan.FromHours(7));
        await CheckAsync();

        (await _world.Store().CasesAsync(default)).Cases.Select(c => c.Kind).Should().BeEquivalentTo("rowRefused", "actionNotAsConfirmed");
        _world.EntryOf(candidate.Id)!.ActionMismatch.Should().Be(NotAsConfirmed, "a refused row does not say which right was confirmed");
    }

    [Theory(DisplayName = "500b must-fire: the Action of a later entry is compared like the first one, also when the row that names it is refused")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheActionOfALaterEntry_IsCompared(bool refused)
    {
        var candidate = await AConfirmedOneAsync(actionEntry: 3);
        await CheckAsync();
        await CasesAre();
        _world.EntryOf(candidate.Id)!.ActionCheckedAt.Should().NotBeNull();

        _world.Change(ActionOf(candidate), MoveIt);
        if (refused)
            _world.Change(candidate.Id, row => (row["sprk_engineseal"], row["modifiedon"]) = ("v1:sha256:" + new string('0', 64), DateTime.UtcNow));
        ADayLater();
        await CheckAsync();

        _world.EntryOf(candidate.Id)!.ActionMismatch.Should().Be(refused ? NotAsConfirmed : Moved);

        // Once it is gone, at every id it could have, the case ends.
        _world.Remove(ActionOf(candidate));
        await CheckAsync();
        _world.EntryOf(candidate.Id)!.ActionMismatch.Should().BeNull();
    }

    [Fact(DisplayName = "500b must-fire: however many refused rows wait, half of a run's turns are the other finished candidates'")]
    public async Task RefusedRows_DoNotTakeEveryTurn()
    {
        for (var i = 0; i < CandidateRegisterCheck.EntriesPerRun + 5; i++)
        {
            var refused = await AConfirmedOneAsync(aDayLater: false);
            _world.Change(refused.Id, row => (row["sprk_engineseal"], row["modifiedon"]) = ("v1:sha256:" + new string('0', 64), DateTime.UtcNow));
        }

        await CheckAsync();
        await CheckAsync(); // a run records a limited number of refusals
        var others = new List<DocketCandidate>();
        for (var i = 0; i < 5; i++)
            others.Add(await AConfirmedOneAsync(MoveIt, aDayLater: false));
        ADayLater();

        await CheckAsync();

        others.Should().OnlyContain(c => _world.EntryOf(c.Id)!.ActionMismatch == Moved);
    }

    [Fact(DisplayName = "500b must-fire: a notice that faults makes the run not successful, and a later run sends it")]
    public async Task AFaultedNotice_IsTriedAgain()
    {
        await AConfirmedOneAsync(MoveIt);
        _world.OutboxFaults.Add(Cand.Reviewer);

        (await CheckAsync()).Should().BeFalse();
        _world.OutboxFaults.Clear();
        (await CheckAsync()).Should().BeTrue();

        _world.Told.Should().Equal(Cand.Person, Cand.Reviewer);
    }

    [Fact(DisplayName = "500b must-fire: a person who may not read the right is not told; the case stays")]
    public async Task WhoMayNotReadTheRight_IsNotTold()
    {
        var candidate = await AConfirmedOneAsync(MoveIt);
        _access.ReadableUsers.Remove(Cand.Person);

        (await CheckAsync()).Should().BeTrue();

        _world.Told.Should().Equal(Cand.Reviewer);
        await CasesAre((candidate, Moved));
    }

    [Fact(DisplayName = "500b must-fire: the longest unchecked are compared first, a fixed number in a run, all of them in turn; the log says how old the oldest is")]
    public async Task EveryAction_HasItsTurn()
    {
        var candidates = new List<DocketCandidate>();
        for (var i = 0; i < CandidateRegisterCheck.EntriesPerRun + 5; i++)
            candidates.Add(await AConfirmedOneAsync(aDayLater: false));
        ADayLater();

        await CheckAsync();
        candidates.Select(c => _world.EntryOf(c.Id)!.ActionCheckedAt is not null).Should().Equal(candidates.Select((_, i) => i < CandidateRegisterCheck.EntriesPerRun));
        _log.Lines.Should().Contain(l => l.Contains("50 compared") && l.Contains("compared 25 hours ago"));

        await CheckAsync();
        candidates.Should().OnlyContain(c => _world.EntryOf(c.Id)!.ActionCheckedAt != null);
    }
}
