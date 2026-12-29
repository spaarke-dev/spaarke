using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Intake;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Tests.Services.Rules.Intake.Gate;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Intake;

// Task 500b: what CandidateRegisterCheck finds, and the cases the store names from it.
public sealed partial class CandidateRegisterTests
{
    [Fact(DisplayName = "500b must-fire: a stored candidate whose row is gone and has no Action was deleted before it was decided: recorded and logged once; a row that is back takes it back")]
    public async Task ADeletedCandidate_IsRecordedOnce()
    {
        var candidate = await SeedAsync(entry: c => c with { RefusedReviewer = Cand.Reviewer });
        _world.Remove(candidate.Id);

        (await CheckAsync()).Should().BeTrue();
        (await CheckAsync()).Should().BeTrue();

        _world.EntryOf(candidate.Id)!.Deleted.Should().BeTrue();
        _world.EntryOf(candidate.Id)!.RefusedReviewer.Should().BeNull();
        _world.IsOpen(candidate.Id).Should().BeTrue();
        Errors.Should().Be(1);
        _log.Lines.Single(l => l.StartsWith("Error ", StringComparison.Ordinal)).Should().Contain(candidate.Id.ToString()).And.Contain(candidate.RightId.ToString());
        _world.EventsRetrieved.Should().Equal(candidate.Id);
        (await _world.Store().CasesAsync(default)).Should().BeEquivalentTo(new CandidateCases([new(candidate.Id, "deleted", null, candidate.RightId)], false));

        _world.Seed(candidate);
        await CheckAsync();
        _world.EntryOf(candidate.Id)!.Deleted.Should().BeFalse();
    }

    [Theory(DisplayName = "500b must-not-fire: a candidate is not deleted because a read faults, finds the row the second time, or finds its Action")]
    [InlineData("the row is there", true)]
    [InlineData("the second read faults", true)]
    [InlineData("the look for the Action faults", true)]
    [InlineData("its Action is there", false)]
    public async Task WhatIsNotDeleted(string how, bool open)
    {
        var candidate = await SeedAsync();
        _world.Remove(candidate.Id);
        _world.OnEventRetrieve = _ =>
        {
            if (how == "the row is there")
                _world.Seed(candidate);
            if (how == "the second read faults")
                throw new TimeoutException("down");
            if (how == "the look for the Action faults")
                _world.BeforeEventRead = () => throw new TimeoutException("down");
        };
        if (how == "its Action is there")
        {
            _world.Put(new Entity("sprk_event", CreateOnlyRecordId.ForCandidateAction(candidate.Id, 2).Value)
            {
                ["createdby"] = new EntityReference("systemuser", CandidateWorld.App),
            });
        }

        (await CheckAsync()).Should().BeTrue();

        _world.EntryOf(candidate.Id)!.Deleted.Should().BeFalse();
        _world.EntryOf(candidate.Id)!.CheckedAt.Should().NotBeNull("the entry had its turn");
        _world.IsOpen(candidate.Id).Should().Be(open);
        Errors.Should().Be(0);
    }

    [Fact(DisplayName = "500b must-not-fire: a finished candidate whose row is deleted later is no case, also when the check read its entry before")]
    public async Task ADecidedCandidate_IsNotReported()
    {
        var candidate = await SeedAsync();
        var entry = (await _world.Register.ReadCandidateAsync(candidate.Id, default))!;
        (await _world.Store().ReplaceAsync(Dismissed(candidate), 1, default)).Outcome.Should().Be(CandidateStoreOutcome.Replaced);
        _world.Remove(candidate.Id);

        (await _world.Register.WriteCandidateAsync(entry, entry.Candidate with { Deleted = true }, true, default)).Should().BeFalse("the entry was closed since it was read");
        (await CheckAsync()).Should().BeTrue();

        _world.EntryOf(candidate.Id)!.Deleted.Should().BeFalse();
        Errors.Should().Be(0);
    }

    [Fact(DisplayName = "500b: an entry whose candidate was never created is counted in the log only, and finished without a case when no create can be under way any more")]
    public async Task AnEntryWithoutACandidate_IsCounted()
    {
        var id = Guid.NewGuid();
        await OpenAsync(id);

        await CheckAsync();
        _world.IsOpen(id).Should().BeTrue();
        _log.Lines.Should().Contain(l => l.Contains("1 without a stored candidate"));
        _world.Clock.Advance(CandidateRegisterCheck.StoredWithin + TimeSpan.FromMinutes(1));
        await CheckAsync();

        _world.IsOpen(id).Should().BeFalse();
        _log.Lines.Should().OnlyContain(l => l.StartsWith("Information ", StringComparison.Ordinal));
        _world.EventsRetrieved.Should().BeEmpty();
        _access.UserChecks.Should().BeEmpty();
        (await _world.Store().CasesAsync(default)).Should().BeEquivalentTo(new CandidateCases([], false));
    }

    [Fact(DisplayName = "500b must-fire: an entry that was not marked stored is marked when the check meets the candidate's row")]
    public async Task ACandidateThatWasNotMarked_IsMarked()
    {
        var candidate = _world.Seed(Cand.Candidate());
        await OpenAsync(candidate.Id);

        await CheckAsync();

        _world.EntryOf(candidate.Id)!.Stored.Should().BeTrue();
        _log.Lines.Should().Contain(l => l.Contains("0 without a stored candidate"));
    }

    [Fact(DisplayName = "500b must-fire: a run looks at a fixed number of entries, and the runs together reach every one, also when some cannot be checked")]
    public async Task EveryEntry_HasItsTurn()
    {
        var ids = Enumerable.Range(0, (2 * CandidateRegisterCheck.EntriesPerRun) + 10).Select(_ => Guid.NewGuid()).ToList();
        foreach (var id in ids)
            await _world.RegisterAsync(id, Cand.Right);
        _world.OnEventRetrieve = id =>
        {
            if (ids.IndexOf(id) % 2 == 0)
                throw new TimeoutException("down");
        };

        await CheckAsync();
        _world.EventsRetrieved.Should().HaveCount(CandidateRegisterCheck.EntriesPerRun);
        await CheckAsync();
        await CheckAsync();

        _world.EventsRetrieved.Distinct().Should().BeEquivalentTo(ids);
        ids.Should().OnlyContain(id => _world.EntryOf(id)!.Deleted == (ids.IndexOf(id) % 2 == 1));
    }

    [Theory(DisplayName = "500b must-fire: entries somebody else changed do not take the places of the others in a run")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EntriesChangedByOthers_TakeNoPlaceInARun(bool onBehalf)
    {
        for (var i = 0; i < CandidateRegisterCheck.EntriesPerRun; i++)
        {
            var changed = Guid.NewGuid();
            await _world.RegisterAsync(changed, Cand.Right);
            _world.ChangeEntry(changed, row =>
            {
                if (onBehalf)
                    (row["modifiedby"], row["modifiedonbehalfby"]) = (row["createdby"], new EntityReference("systemuser", Cand.Person));
            });
        }

        var id = Guid.NewGuid();
        await _world.RegisterAsync(id, Cand.Right);

        await CheckAsync();

        _world.EventsRetrieved.Should().Contain(id).And.OnlyContain(read => read == id);
    }

    [Theory(DisplayName = "500b must-fire: a row that fails the check is kept with its reason, open or finished, and the reason goes when the row passes again")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARefusedRow_IsKeptWithItsReason(bool finished)
    {
        var candidate = Cand.Candidate();
        candidate = await SeedAsync(finished ? Dismissed(candidate) : candidate, open: !finished);
        var seal = _world.Rows.Single()["sprk_engineseal"];
        _world.Change(candidate.Id, row =>
        {
            row["sprk_engineseal"] = "v1:sha256:" + new string('0', 64);
            row["modifiedon"] = DateTime.UtcNow;
        });

        (await _world.Store().CasesAsync(default)).Should().BeEquivalentTo(new CandidateCases([], true), "the row is known to be refused, its right is not");
        await CheckAsync();

        var refused = (await _world.Store().SurveyAsync(default)).Refused.Should().ContainSingle().Subject;
        refused.Should().Be(new KeyValuePair<Guid, string>(candidate.Id, EngineRowSeal.SealMismatch));
        (await _world.Store().CasesAsync(default)).Should()
            .BeEquivalentTo(new CandidateCases([new(candidate.Id, "rowRefused", EngineRowSeal.SealMismatch, candidate.RightId)], false));
        await CheckAsync();
        _world.IsOpen(candidate.Id).Should().Be(!finished);

        _world.Change(candidate.Id, row => row["sprk_engineseal"] = seal);
        await CheckAsync();
        (await _world.Store().CasesAsync(default)).Should().BeEquivalentTo(new CandidateCases([], false));
    }

    [Fact(DisplayName = "500b must-fire: a refused row whose entry cannot be used is not named, only said to be there")]
    public async Task ARefusedRowWithoutAnEntry_IsNotNamed()
    {
        var candidate = await SeedAsync();
        _world.Change(candidate.Id, row => row.Attributes.Remove("sprk_engineseal"));
        _world.RemoveEntry(candidate.Id);

        await CheckAsync();

        (await _world.Store().CasesAsync(default)).Should().BeEquivalentTo(new CandidateCases([], true));
        _log.Lines.Should().Contain(l => l.StartsWith("Warning ", StringComparison.Ordinal) && l.Contains("1 refused candidate rows"));
    }

    [Fact(DisplayName = "500b: an emptied payload is a refused row while others have theirs; when none has one, nothing is concluded")]
    public async Task AnEmptiedPayload_IsJudgedOverAllRows()
    {
        var candidate = await SeedAsync();
        _world.Change(candidate.Id, row => row.Attributes.Remove("sprk_candidatepayload"));

        (await CheckAsync()).Should().BeFalse();
        _world.EntryOf(candidate.Id)!.RefusedReason.Should().BeNull();

        await SeedAsync(Cand.Candidate(Cand.Signal(right: Cand.OtherRight)));
        (await CheckAsync()).Should().BeTrue();
        (await CheckAsync()).Should().BeTrue();
        _world.EntryOf(candidate.Id)!.RefusedReason.Should().Be(CandidateRow.PayloadMissing);
    }

    [Fact(DisplayName = "500b must-fire: a stored reviewer who cannot read the right is a case until they can, or another person is the reviewer")]
    public async Task AReviewerWhoCannotRead_IsACase()
    {
        var candidate = await SeedAsync(Cand.Candidate() with { OwnerId = Cand.Reviewer });
        await SeedAsync(Cand.Candidate(Cand.Signal(right: Cand.OtherRight)));

        await CheckAsync();
        _access.UserChecks.Should().Equal(Cand.Reviewer);
        (await _world.Store().CasesAsync(default)).Should()
            .BeEquivalentTo(new CandidateCases([new(candidate.Id, "reviewerCannotRead", null, candidate.RightId)], false));

        _access.ReadableUsers.Add(Cand.Reviewer);
        await CheckAsync();
        _world.EntryOf(candidate.Id)!.RefusedReviewer.Should().BeNull();

        _access.ReadableUsers.Clear();
        await CheckAsync();
        _world.EntryOf(candidate.Id)!.RefusedReviewer.Should().Be(Cand.Reviewer);
        _access.ReadableUsers.Add(Cand.Person);
        (await _world.Store().ReplaceAsync(candidate with { OwnerId = Cand.Person }, 1, default)).Outcome.Should().Be(CandidateStoreOutcome.Replaced);
        await CheckAsync();
        (await _world.Store().CasesAsync(default)).Cases.Should().BeEmpty();
    }

    [Theory(DisplayName = "500b must-not-fire: a check of the reviewer that does not answer is no case; an earlier no stays for the same person only")]
    [InlineData("none", false)]
    [InlineData("same", true)]
    [InlineData("another", false)]
    public async Task ACheckThatDoesNotAnswer_IsNoCase(string earlier, bool stays)
    {
        Guid? before = earlier switch { "same" => Cand.Reviewer, "another" => Cand.Person, _ => null };
        var candidate = await SeedAsync(Cand.Candidate() with { OwnerId = Cand.Reviewer }, c => c with { RefusedReviewer = before });
        _access.UserCheckFaults = true;

        (await CheckAsync()).Should().BeTrue();

        _world.EntryOf(candidate.Id)!.RefusedReviewer.Should().Be(stays ? Cand.Reviewer : null);
        _log.Lines.Should().Contain(l => l.Contains("1 not known this time"));
    }

    [Theory(DisplayName = "500b must-fire: a run whose register or rows cannot be read says so and writes nothing")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARunThatCannotRead_SaysSo(bool register)
    {
        var candidate = await SeedAsync();
        var writes = _world.EntryWrites;
        if (register)
            _world.OnRegister = _ => throw new TimeoutException("down");
        else
            _world.BeforeEventRead = () => throw new TimeoutException("down");

        (await CheckAsync()).Should().BeFalse();

        _world.EntryWrites.Should().Be(writes);
        _world.EntryOf(candidate.Id)!.Deleted.Should().BeFalse();
        await FluentActions.Awaiting(() => _world.Store().CasesAsync(default)).Should().ThrowAsync<TimeoutException>();
    }

    [Fact(DisplayName = "500b must-fire: the cases are the stopped confirmations and every kind an entry holds; more than one of a candidate stay apart")]
    public async Task TheCases_NameEveryKind()
    {
        var confirmed = Cand.Candidate() with { State = CandidateState.Confirmed, DispositionedBy = Cand.Person, DispositionedAt = DateTimeOffset.UnixEpoch };
        var stopped = await SeedAsync(confirmed with { FinishTries = 6, StopReason = "right_closed" }, c => c with { RefusedReviewer = Cand.Reviewer });
        await SeedAsync(Cand.Candidate(Cand.Signal(right: Cand.OtherRight)) with
        {
            State = CandidateState.Confirmed,
            DispositionedBy = Cand.Person,
            DispositionedAt = DateTimeOffset.UnixEpoch,
            FinishTries = 3,
        });
        var decided = await SeedAsync(
            Dismissed(Cand.Candidate(Cand.Signal(officeDate: new DateOnly(2026, 11, 1)))), c => c with { EventNotTold = true }, open: false);

        var cases = await _world.Store().CasesAsync(default);

        cases.Should().BeEquivalentTo(new CandidateCases(
        [
            new(stopped.Id, "confirmationStopped", "right_closed", stopped.RightId),
            new(stopped.Id, "reviewerCannotRead", null, stopped.RightId),
            new(decided.Id, "eventNotTold", null, decided.RightId),
        ], false));
        await CheckAsync();
        await CheckAsync();
        _world.EntryOf(decided.Id)!.EventNotTold.Should().BeTrue("the check does not take it back");
    }

    [Theory(DisplayName = "500b must-fire: an open candidate without an entry that can be used is counted in the log and sets the one flag, without a case; must-not-fire: one with its own open entry")]
    [InlineData("its own", 0)]
    [InlineData("gone", 1)]
    [InlineData("renamed", 1)]
    [InlineData("another type", 1)]
    [InlineData("closed", 1)]
    public async Task AnOpenCandidateWithoutAnEntry_IsNoticed(string entry, int without)
    {
        var candidate = await SeedAsync();
        await SeedAsync(Cand.Candidate(Cand.Signal(right: Cand.OtherRight)));
        if (entry == "gone")
            _world.RemoveEntry(candidate.Id);
        if (entry == "renamed")
            _world.ChangeEntry(candidate.Id, row => row["sprk_name"] = "something else");
        if (entry == "another type")
            _world.ChangeEntry(candidate.Id, row => row["sprk_jobtype"] = new OptionSetValue(7));
        if (entry == "closed")
            (await _world.Register.WriteCandidateAsync((await _world.Register.ReadCandidateAsync(candidate.Id, default))!, new RunCandidate { CandidateId = candidate.Id }, false, default)).Should().BeTrue();

        (await _world.Store().CasesAsync(default)).Should().BeEquivalentTo(new CandidateCases([], without > 0));
        (await CheckAsync()).Should().BeTrue();

        _log.Lines.Should().ContainSingle(l => l.Contains($"{without} open candidates without an entry that can be used"))
            .Which.Should().NotContain(candidate.Id.ToString()).And.NotContain(candidate.RightId.ToString());
    }

    [Theory(DisplayName = "500b must-not-fire: a candidate that is created, finished or deleted between the reads of the rows and of the entries is not taken for one without an entry")]
    [InlineData("created")]
    [InlineData("finished")]
    [InlineData("deleted")]
    public async Task ACandidateThatChangesBetweenTheReads_IsNotCounted(string how)
    {
        var candidate = how == "created" ? Cand.Candidate() : await SeedAsync();
        if (how == "created")
        {
            _world.BeforeEventRead = () =>
            {
                _world.BeforeEventRead = null;
                SeedAsync(candidate).GetAwaiter().GetResult();
            };
        }
        else
        {
            _world.OnRegister = _ =>
            {
                // The rows were read, the entries are not yet.
                _world.OnRegister = null;
                if (how == "finished")
                {
                    _world.Store().ReplaceAsync(Dismissed(candidate), 1, default).GetAwaiter().GetResult().Outcome.Should().Be(CandidateStoreOutcome.Replaced);
                    return;
                }

                _world.Remove(candidate.Id);
                _world.RemoveEntry(candidate.Id);
            };
        }

        (await _world.Store().CasesAsync(default)).Should().BeEquivalentTo(new CandidateCases([], false));

        (_world.OnRegister, _world.BeforeEventRead).Should().Be((null, null), "it happened between the reads");
    }

    [Fact(DisplayName = "500b must-fire: entries whose write always faults, as many as a run writes, are logged and make the run not successful; two runs reach all the others")]
    public async Task EntriesThatCannotBeWritten_HoldNobodyUp()
    {
        var stuck = Enumerable.Range(0, CandidateRegisterCheck.EntriesPerRun).Select(_ => Guid.NewGuid()).ToList();
        var others = Enumerable.Range(0, CandidateRegisterCheck.EntriesPerRun + 10).Select(_ => Guid.NewGuid()).ToList();
        foreach (var id in stuck.Concat(others))
            await _world.RegisterAsync(id, Cand.Right);
        _world.UnwritableEntries.UnionWith(stuck);

        (await CheckAsync()).Should().BeFalse();
        _log.Lines.Where(l => l.StartsWith("Error ", StringComparison.Ordinal) && l.Contains("could not be written (TimeoutException)", StringComparison.Ordinal))
            .Should().HaveCount(stuck.Count).And.Contain(l => l.Contains(stuck[0].ToString(), StringComparison.Ordinal));
        (await CheckAsync()).Should().BeFalse();

        others.Should().OnlyContain(id => _world.EntryOf(id)!.Deleted);
        stuck.Should().OnlyContain(id => !_world.EntryOf(id)!.Deleted);
    }

    [Fact(DisplayName = "500b must-fire: one entry whose write always faults, the oldest, leaves all the others their turn over two runs")]
    public async Task OneEntryThatCannotBeWritten_LeavesTheOthersTheirTurn()
    {
        var ids = Enumerable.Range(0, (2 * CandidateRegisterCheck.EntriesPerRun) + 1).Select(_ => Guid.NewGuid()).ToList();
        foreach (var id in ids)
            await _world.RegisterAsync(id, Cand.Right);
        _world.UnwritableEntries.Add(ids[0]);

        (await CheckAsync()).Should().BeFalse();
        (await CheckAsync()).Should().BeFalse();

        ids.Skip(1).Should().OnlyContain(id => _world.EntryOf(id)!.Deleted);
    }

    [Fact(DisplayName = "500b must-fire: a refused row whose entry cannot be written is logged and makes the run not successful; the other refused rows and the entries behind get theirs")]
    public async Task ARefusalThatCannotBeWritten_LeavesTheOthersTheirs()
    {
        var stuck = await SeedAsync();
        var other = await SeedAsync(Cand.Candidate(Cand.Signal(right: Cand.OtherRight)));
        foreach (var id in new[] { stuck.Id, other.Id })
            _world.Change(id, row => row.Attributes.Remove("sprk_engineseal"));
        var gone = Guid.NewGuid();
        await _world.RegisterAsync(gone, Cand.Right);
        _world.UnwritableEntries.Add(stuck.Id);

        (await CheckAsync()).Should().BeFalse();

        _world.EntryOf(stuck.Id)!.RefusedReason.Should().BeNull();
        _world.EntryOf(other.Id)!.RefusedReason.Should().Be(EngineRowSeal.SealMissing);
        _world.EntryOf(gone)!.Deleted.Should().BeTrue();
        _log.Lines.Should().Contain(l => l.StartsWith("Error ", StringComparison.Ordinal) && l.Contains(stuck.Id.ToString(), StringComparison.Ordinal));
    }

    [Fact(DisplayName = "500b must-fire: feed candidates stored red for different causes, or yellow, give the same cases, entries and log lines apart from their ids")]
    public async Task FeedCandidates_AreTreatedAlike()
    {
        CandidateSignal[] signals = [Cand.Signal(trust: SignalMapTrust.Red), Cand.Signal(match: RightMatch.Weak), Cand.Signal()];
        var seen = new List<string>();
        foreach (var signal in signals)
        {
            var one = new CandidateRegisterTests();
            var candidate = await one.SeedAsync(Cand.Candidate(signal) with { OwnerId = Cand.Reviewer });
            await one.CheckAsync();
            var refused = await one._world.Store().CasesAsync(default);
            one._world.Remove(candidate.Id);
            await one.CheckAsync();
            var gone = await one._world.Store().CasesAsync(default);
            string[] lines =
            [
                .. refused.Cases.Select(c => c.ToString()), .. gone.Cases.Select(c => c.ToString()), .. one._log.Lines,
                (string)one._world.EntryRowOf(candidate.Id)["sprk_result"],
            ];
            seen.Add(string.Join("\n", lines)
                .Replace(candidate.Id.ToString("D"), "{candidate}").Replace(candidate.Id.ToString("N"), "{candidate}")
                .Replace(RunRecorder.CandidateRunIdFor(candidate.Id).ToString("D"), "{entry}"));
        }

        seen.Distinct().Should().ContainSingle().Which.Should().Contain("reviewerCannotRead").And.Contain("deleted");
    }
}
