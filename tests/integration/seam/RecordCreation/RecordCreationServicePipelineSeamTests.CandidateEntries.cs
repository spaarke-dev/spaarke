using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Moq;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution.Intake;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Services.Rules.Intake.ReviewQueue;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Intake;
using Sprk.Bff.Api.Tests.Services.Rules.Intake.Gate;
using Xunit;

namespace Sprk.Bff.Api.Tests.Seam.RecordCreation;

// Task 500b: the Action of a confirmation that is not there any more, and a confirmation on a closed right.
public sealed partial class RecordCreationServicePipelineSeamTests
{
    /// <summary>A person deletes the Action; <paramref name="marked"/>: by the delete that leaves the mark.</summary>
    private async Task DeleteTheAction(Guid id, bool marked = true)
    {
        _creates.RemoveAll(c => c.Id == id);
        _candidates.Remove(id);
        if (marked)
        {
            var mark = new ActionDeletionMark(id, Cand.Right, null, [], Cand.Reviewer, NodaTime.Instant.FromDateTimeOffset(_clock.GetUtcNow()));
            await _candidates.Mock.Object.CreateAsync(RunRecorder.DeletionMarkRequest(mark, ofPeriod: false, CandidateWorld.SecureTeam).Target, CancellationToken.None);
        }
    }

    /// <summary>A confirmation whose Action was created, whose end was lost, and whose Action a person deleted since; an hour has passed.</summary>
    private async Task<DocketCandidate> WithADeletedAction(bool marked = true)
    {
        _candidateAccess.ReadableUsers.UnionWith([Cand.Person, Cand.Reviewer]);
        var candidate = await InterruptedAt("after the create");
        await DeleteTheAction(ActionIdOf(candidate.Id), marked);
        _clock.Advance(TimeSpan.FromHours(1));
        _evaluations.Clear();
        return candidate;
    }

    private async Task<DocketCandidate> Now(Guid id) => (await StoredCandidate(id))!;

    private Task<DispositionResult> CorrectTheDate(Guid id, int version, DateOnly date) => CandidateDispositionsOver(Recorder()).CorrectAsync(
        id, version, new CandidateCorrectionRequest(null, date, null), Cand.User(), Cand.Reviewer, "corr", CancellationToken.None);

    private void WaitsAgain(DocketCandidate stored, string reason, int entry = 1)
    {
        (stored.State, stored.StopReason, stored.ActionEntry, stored.DispositionedBy, stored.DispositionedAt, stored.ActionEventId)
            .Should().Be((CandidateState.Pending, reason, entry, null, null, null));
        stored.StoppedConfirmation!.By.Should().Be(Cand.Person);
        (ReviewQueueStatus.Of(stored), ReviewStopReason.Of(stored)).Should().Be((ReviewQueueStatus.Open, reason));
    }

    [Theory(DisplayName = "500b must-fire: an Action that a person deleted before its confirmation was finished is not recorded again by itself: the candidate waits again and says why, and its confirmer is told once")]
    [InlineData("the resumer")]
    [InlineData("a repeat of the confirm")]
    public async Task ADeletedAction_IsNotRecordedAgain(string by)
    {
        TheActionCanBeRecorded();
        var candidate = await WithADeletedAction();

        if (by == "the resumer")
        {
            (await Resume()).Should().Be(new CandidateResumeRun(1, 0, 1, 0, false));
        }
        else
        {
            var repeat = await Confirm(candidate.Id);
            (repeat.Outcome, repeat.Code).Should().Be((DispositionOutcome.Conflict, GateCodes.Conflict));
        }

        _creates.Should().BeEmpty();
        _evaluations.Should().BeEmpty();
        WaitsAgain(await Now(candidate.Id), "action_deleted");
        _recorderLog.Lines.Should().ContainSingle(l => l.StartsWith("Error ")).Which.Should().Contain(candidate.Id.ToString()).And.Contain(Cand.Person.ToString()).And.Contain("action_deleted");
        (await ActionStore().CasesAsync(CancellationToken.None)).Cases.Should()
            .Equal(new CandidateCase(candidate.Id, CandidateCaseKind.ConfirmationStopped, "action_deleted", Cand.Right));

        (await Resume()).Should().Be(new CandidateResumeRun(0, 0, 0, 0, false));
        (await Resume()).Should().Be(new CandidateResumeRun(0, 0, 0, 0, false));
        _candidates.Told.Should().Equal(Cand.Person);
    }

    [Fact(DisplayName = "500b must-fire: a notice about a candidate that waits again and that faulted is sent by a later run")]
    public async Task TheNoticeOfAWaitingCandidate_IsTriedAgain()
    {
        TheActionCanBeRecorded();
        await WithADeletedAction();
        _candidates.OutboxFaults.Add(Cand.Person);
        (await Resume()).NoticeFaults.Should().Be(1);
        _candidates.Told.Should().BeEmpty();

        _candidates.OutboxFaults.Clear();
        (await Resume()).NoticeFaults.Should().Be(0);

        _candidates.Told.Should().Equal(Cand.Person);
    }

    [Theory(DisplayName = "500b must-fire: whoever decides on the card that says the Action was deleted gets the next entry, once; the card from before decides nothing")]
    [InlineData("confirm")]
    [InlineData("correct")]
    [InlineData("reassign, then confirm")]
    public async Task ADecisionOnThatCard_RecordsTheNextEntry(string how)
    {
        TheActionCanBeRecorded();
        var candidate = await WithADeletedAction();
        await Resume();
        (await Confirm(candidate.Id)).Outcome.Should().Be(DispositionOutcome.Conflict, "the card from before");
        _creates.Should().BeEmpty();
        if (how.StartsWith("reassign"))
        {
            (await CandidateDispositionsOver(Recorder()).ReassignAsync(candidate.Id, (await Now(candidate.Id)).Version, Cand.Reviewer, Cand.User(), CancellationToken.None))
                .Outcome.Should().Be(DispositionOutcome.Applied);
            (await Now(candidate.Id)).StopReason.Should().Be("action_deleted");
        }

        var date = new DateOnly(2026, 12, 5);
        var result = how == "correct" ? await CorrectTheDate(candidate.Id, (await Now(candidate.Id)).Version, date) : await ConfirmNow(candidate.Id);

        (result.Outcome, result.ActionEventId).Should().Be((DispositionOutcome.Applied, ActionIdOf(candidate.Id, 2)));
        var fields = _creates.Should().ContainSingle().Which.Fields;
        StringOf(fields, "sprk_intentkey").Should().Be($"cand-action:{candidate.Id:N}", "the claim is the same for every entry");
        StringOf(fields, "sprk_basedate").Should().Be(how == "correct" ? "2026-12-05" : "2026-12-01");
        _evaluations.Should().ContainSingle();
        var stored = await Now(candidate.Id);
        (stored.ActionEntry, stored.StopReason, stored.StoppedConfirmation, stored.ActionBegun, stored.ActionEventId).Should().Be((2, null, null, null, ActionIdOf(candidate.Id, 2)));
        if (how == "correct")
            (stored.Original!.StopReason, stored.Original.StoppedConfirmation, stored.Original.ActionEntry).Should().Be((null, null, 1));
        (await ActionStore().CasesAsync(CancellationToken.None)).Cases.Should().BeEmpty();
        await Confirm(candidate.Id);
        _creates.Should().ContainSingle();
    }

    [Fact(DisplayName = "500b must-fire: a candidate that waits again because its Action was deleted can be dismissed; it is no case any more")]
    public async Task ACandidateThatWaitsAgain_CanBeDismissed()
    {
        TheActionCanBeRecorded();
        var candidate = await WithADeletedAction();
        await Resume();

        (await CandidateDispositionsOver(Recorder()).DismissAsync(candidate.Id, (await Now(candidate.Id)).Version, Cand.User(), Cand.Reviewer, CancellationToken.None))
            .Outcome.Should().Be(DispositionOutcome.Applied);

        var stored = await Now(candidate.Id);
        (stored.State, stored.StopReason, stored.StoppedConfirmation).Should().Be((CandidateState.Dismissed, null, null));
        (await ActionStore().CasesAsync(CancellationToken.None)).Cases.Should().BeEmpty();
        _creates.Should().BeEmpty();
    }

    [Fact(DisplayName = "500b must-fire: two people who confirm again at once record one Action")]
    public async Task TwoConfirmAgain_RecordOneAction()
    {
        TheActionCanBeRecorded();
        var candidate = await WithADeletedAction();
        await Resume();
        var version = (await Now(candidate.Id)).Version;
        DispositionResult? other = null;
        _candidates.BeforeUpdate = () => other = Task.Run(() => Confirm(candidate.Id, version)).GetAwaiter().GetResult();

        var result = await Confirm(candidate.Id, version);

        other!.Outcome.Should().Be(DispositionOutcome.Applied);
        (result.Outcome, result.ActionEventId).Should().Be((DispositionOutcome.AlreadyDone, ActionIdOf(candidate.Id, 2)));
        _creates.Should().ContainSingle();
        (await Now(candidate.Id)).ActionEntry.Should().Be(2);
    }

    [Fact(DisplayName = "500b must-fire: a second entry that is interrupted is finished by the resumer; one that is deleted too waits for a person again, who gets the third")]
    public async Task ASecondEntry_IsTreatedLikeTheFirst()
    {
        TheActionCanBeRecorded();
        var candidate = await WithADeletedAction();
        await Resume();
        _submitFaults.Enqueue(new TimeoutException("down"));
        (await ConfirmNow(candidate.Id)).Outcome.Should().Be(DispositionOutcome.Unavailable);
        _creates.Should().ContainSingle().Which.Id.Should().Be(ActionIdOf(candidate.Id, 2));
        await DeleteTheAction(ActionIdOf(candidate.Id, 2));
        _clock.Advance(TimeSpan.FromHours(1));

        (await Resume()).Stopped.Should().Be(1);

        var stored = await Now(candidate.Id);
        (stored.State, stored.StopReason, stored.ActionEntry).Should().Be((CandidateState.Pending, "action_deleted", 2));
        _submitFaults.Enqueue(new TimeoutException("down"));
        await ConfirmNow(candidate.Id);
        _clock.Advance(TimeSpan.FromHours(1));
        (await Resume()).Finished.Should().Be(1);
        (await Now(candidate.Id)).ActionEventId.Should().Be(ActionIdOf(candidate.Id, 3));
        _creates.Should().ContainSingle();
    }

    [Fact(DisplayName = "500b must-fire: after the last entry a confirm creates nothing and stops again")]
    public async Task AfterTheLastEntry_NothingIsCreated()
    {
        TheActionCanBeRecorded();
        var candidate = _candidates.Seed(Cand.Candidate() with { StopReason = "action_deleted", ActionEntry = 20, StoppedConfirmation = new(Cand.Person, ConfirmedAt) });
        await DeleteTheAction(ActionIdOf(candidate.Id, 20));

        (await ConfirmNow(candidate.Id)).Outcome.Should().Be(DispositionOutcome.Conflict);

        _creates.Should().BeEmpty();
        WaitsAgain(await Now(candidate.Id), "action_deleted", 20);
    }

    [Fact(DisplayName = "500b must-fire: confirming again on a card with another reason, while the Action was deleted, creates nothing: the new reason is stored and the person reads it first")]
    public async Task AnotherReason_IsNoLeaveToRecordAgain()
    {
        TheActionCanBeRecorded();
        var candidate = _candidates.Seed(Confirmed(c => c with { FinishTries = CandidateResumer.Stop, StopReason = "tries_spent" }));
        await DeleteTheAction(ActionIdOf(candidate.Id));

        (await ConfirmNow(candidate.Id)).Outcome.Should().Be(DispositionOutcome.Conflict);

        _creates.Should().BeEmpty();
        WaitsAgain(await Now(candidate.Id), "action_deleted");
        (await ConfirmNow(candidate.Id)).ActionEventId.Should().Be(ActionIdOf(candidate.Id, 2));
    }

    [Fact(DisplayName = "500b must-fire: an Action that is there counts, whatever a mark says, also when it is closed")]
    public async Task ALivingAction_WinsOverAMark()
    {
        TheActionCanBeRecorded();
        var candidate = _candidates.Seed(Confirmed());
        await DeleteTheAction(ActionIdOf(candidate.Id));
        _candidates.Put(AnActionRow(ActionIdOf(candidate.Id), $"cand-action:{candidate.Id:N}", row => row["statecode"] = new OptionSetValue(1)));

        (await Confirm(candidate.Id)).ActionEventId.Should().Be(ActionIdOf(candidate.Id));

        _creates.Should().BeEmpty();
    }

    [Fact(DisplayName = "500b must-not-fire: a finished candidate whose Action is deleted stays finished, and a repeat of its confirm creates nothing")]
    public async Task AFinishedCandidate_StaysFinished()
    {
        TheActionCanBeRecorded();
        var candidate = _candidates.Seed(Cand.Candidate());
        await Confirm(candidate.Id);
        await DeleteTheAction(ActionIdOf(candidate.Id));

        (await Confirm(candidate.Id)).Outcome.Should().Be(DispositionOutcome.AlreadyDone);

        _creates.Should().BeEmpty();
        (await Now(candidate.Id)).IsFinished.Should().BeTrue();
    }

    [Theory(DisplayName = "500b must-fire: what cannot be told creates nothing and changes nothing")]
    [InlineData("the mark cannot be read")]
    [InlineData("the mark was changed")]
    [InlineData("the row cannot be read by its id")]
    [InlineData("the row is there by its id")]
    public async Task WhatIsNotKnown_ChangesNothing(string how)
    {
        TheActionCanBeRecorded();
        var candidate = await WithADeletedAction();
        switch (how)
        {
            case "the mark cannot be read":
                _candidates.OnRegister = use =>
                {
                    if (use is "read" or "query")
                        throw new TimeoutException("down");
                };
                break;
            case "the mark was changed": _candidates.Entries.Single(e => e.Id != RunRecorder.CandidateRunIdFor(candidate.Id))["modifiedby"] = new EntityReference("systemuser", Cand.Reviewer); break;
            case "the row cannot be read by its id": _candidates.OnEventRetrieve = _ => throw new TimeoutException("down"); break;
            case "the row is there by its id": _candidates.OnEventRetrieve = id => _candidates.Put(AnActionRow(id, null)); break;
        }

        var before = await Now(candidate.Id);
        (await Confirm(candidate.Id)).Outcome.Should().Be(DispositionOutcome.Unavailable);

        _creates.Should().BeEmpty();
        (await Now(candidate.Id)).Should().BeEquivalentTo(before);
    }

    [Theory(DisplayName = "500b must-fire: when it cannot be stored that the create begins, nothing is created")]
    [InlineData("faults")]
    [InlineData("changed")]
    public async Task WithoutTheBegin_NothingIsCreated(string how)
    {
        TheActionCanBeRecorded();
        var candidate = _candidates.Seed(Cand.Candidate());
        _candidates.BeforeUpdate = () => _candidates.BeforeUpdate = () =>
        {
            if (how == "faults")
                throw new TimeoutException("down");
            _candidates.Change(candidate.Id, _ => { });
        };

        (await Confirm(candidate.Id)).Outcome.Should().Be(DispositionOutcome.Unavailable);

        _createOnlyAttempts.Should().BeEmpty();
        _creates.Should().BeEmpty();
    }

    /// <summary>A confirm whose create faulted: it is not known whether it arrived.</summary>
    private async Task<DocketCandidate> WithAnUnknownCreate()
    {
        _candidateAccess.ReadableUsers.UnionWith([Cand.Person, Cand.Reviewer]);
        var candidate = _candidates.Seed(Cand.Candidate());
        _beforeCreateOnly.Enqueue(() => throw new TimeoutException("down"));
        (await Confirm(candidate.Id)).Outcome.Should().Be(DispositionOutcome.Unavailable);
        (await Now(candidate.Id)).ActionBegun.Should().Be(_clock.GetUtcNow());
        return candidate;
    }

    [Fact(DisplayName = "500b must-fire: a create whose end is not known is not repeated: for five minutes it is being finished, then it is stopped, and after a day the candidate waits again; its confirmer is told once")]
    public async Task AnUnknownCreate_IsNotRepeated()
    {
        TheActionCanBeRecorded();
        var candidate = await WithAnUnknownCreate();
        _clock.Advance(TimeSpan.FromMinutes(4));
        (await Confirm(candidate.Id)).Outcome.Should().Be(DispositionOutcome.Unavailable);
        var early = await Now(candidate.Id);
        (early.IsFinishing, early.StopReason).Should().Be((true, null));

        _clock.Advance(TimeSpan.FromMinutes(20));
        (await Resume()).Should().Be(new CandidateResumeRun(1, 0, 1, 0, false));
        var stored = await Now(candidate.Id);
        (stored.State, stored.StopReason, stored.DispositionedBy).Should().Be((CandidateState.Confirmed, "action_not_found", Cand.Person));
        (ReviewQueueStatus.Of(stored), ReviewStopReason.Of(stored)).Should().Be((ReviewQueueStatus.Finishing, "action_not_found"));
        (await CandidateDispositionsOver(Recorder()).DismissAsync(candidate.Id, stored.Version, Cand.User(), Cand.Person, CancellationToken.None)).Code
            .Should().Be(GateCodes.AlreadyConfirmed, "a late row can still finish it");

        _clock.Advance(TimeSpan.FromHours(20));
        (await Resume()).Stopped.Should().Be(0);
        (await Now(candidate.Id)).Version.Should().Be(stored.Version, "nothing new is stored");
        _clock.Advance(TimeSpan.FromHours(4));
        (await Resume()).Stopped.Should().Be(1);

        WaitsAgain(await Now(candidate.Id), "action_not_found");
        await Resume();
        _candidates.Told.Should().Equal(Cand.Person);
        _creates.Should().BeEmpty();
        (await ConfirmNow(candidate.Id)).ActionEventId.Should().Be(ActionIdOf(candidate.Id, 2));
        _creates.Should().ContainSingle();
    }

    [Theory(DisplayName = "500b must-fire: only a create that Dataverse says it refused counts as not begun and is tried again; any other failure leaves its end unknown")]
    [InlineData(429, true)]
    [InlineData(403, true)]
    [InlineData(400, true)]
    [InlineData(408, false)]
    [InlineData(500, false)]
    [InlineData(503, false)]
    [InlineData(null, false)]
    public async Task ARefusalByDataverse_IsNoUnknownCreate(int? status, bool refused)
    {
        TheActionCanBeRecorded();
        var candidate = _candidates.Seed(Cand.Candidate());
        _beforeCreateOnly.Enqueue(() => throw new HttpRequestException("no", null, (System.Net.HttpStatusCode?)status));

        (await Confirm(candidate.Id)).Outcome.Should().Be(DispositionOutcome.Unavailable);

        var stored = await Now(candidate.Id);
        (stored.IsFinishing, stored.StopReason, stored.ActionBegun is null).Should().Be((true, null, refused));
        _clock.Advance(TimeSpan.FromHours(1));
        await Resume();
        stored = await Now(candidate.Id);
        (stored.StopReason, stored.ActionEntry, _creates.Count).Should().Be(refused ? (null, 1, 1) : ("action_not_found", 1, 0));
    }

    [Fact(DisplayName = "500b must-fire: a person who leaves while the create runs does not leave a create whose end is unknown")]
    public async Task TheCallersCancellation_DoesNotCutTheCreate()
    {
        TheActionCanBeRecorded();
        var candidate = _candidates.Seed(Cand.Candidate());
        using var gone = new CancellationTokenSource();

        await CandidateDispositionsOver(Recorder()).ConfirmAsync(candidate.Id, 1, Cand.User(), Cand.Person, "corr", gone.Token);

        _appOnly.Verify(a => a.CreateRecordFieldsOnlyAsync(
            "sprk_event", ActionIdOf(candidate.Id), It.IsAny<Dictionary<string, object?>>(), It.Is<CancellationToken>(t => !t.CanBeCanceled)), Times.Once);
    }

    [Theory(DisplayName = "500b must-fire: a begun create is judged before the right: closed or changed since, the candidate still says what became of its Action")]
    [InlineData("closed", true)]
    [InlineData("closed", false)]
    [InlineData("changed", true)]
    [InlineData("gone", true)]
    public async Task ABegunCreate_IsJudgedBeforeTheRight(string how, bool marked)
    {
        TheActionCanBeRecorded();
        var candidate = await WithADeletedAction(marked);
        if (how == "changed")
            _candidates.Rights[Cand.Right]["modifiedon"] = _clock.GetUtcNow().UtcDateTime;
        else
            TheRightIs(how);

        (await Resume()).Stopped.Should().Be(1);

        _creates.Should().BeEmpty();
        (await Now(candidate.Id)).StopReason.Should().Be(marked ? "action_deleted" : "action_not_found");
    }

    [Fact(DisplayName = "500b must-fire: a stopped confirmation whose create had begun is judged by its Action too when its right is closed: it says that the Action was deleted")]
    public async Task AStoppedBegunCreate_OnAClosedRight_SaysWhatBecameOfIt()
    {
        TheActionCanBeRecorded();
        var candidate = _candidates.Seed(Confirmed(c => c with { FinishTries = CandidateResumer.Stop, StopReason = "tries_spent", ActionBegun = _clock.GetUtcNow() }));
        await DeleteTheAction(ActionIdOf(candidate.Id));
        TheRightIs("closed");
        _clock.Advance(TimeSpan.FromHours(1));

        (await Resume()).Stopped.Should().Be(1);

        WaitsAgain(await Now(candidate.Id), "action_deleted");
        _creates.Should().BeEmpty();
    }

    [Fact(DisplayName = "500b must-fire: a stopped candidate whose Action id another row holds since goes back to waiting, and the run counts it and logs it")]
    public async Task AHeldId_AfterTheStop_IsCounted()
    {
        TheActionCanBeRecorded();
        var candidate = await WithAnUnknownCreate();
        _clock.Advance(TimeSpan.FromHours(1));
        await Resume();
        _candidates.Put(AnActionRow(ActionIdOf(candidate.Id), null, row => row["createdby"] = new EntityReference("systemuser", Cand.Person)));

        (await Resume()).Stopped.Should().Be(1);

        (await Now(candidate.Id)).State.Should().Be(CandidateState.Pending);
        _resumerLog.Lines.Should().Contain(l => l.StartsWith("Error ") && l.Contains(GateCodes.ActionIdHeld));
    }

    [Theory(DisplayName = "500b must-fire: an Action deleted without a mark counts as not found, and confirming again records the next entry")]
    [InlineData("the resumer")]
    [InlineData("a repeat of the confirm")]
    public async Task AnActionDeletedWithoutAMark_IsNotFound(string by)
    {
        TheActionCanBeRecorded();
        var candidate = await WithADeletedAction(marked: false);

        if (by == "the resumer")
            (await Resume()).Stopped.Should().Be(1);
        else
            (await Confirm(candidate.Id)).Outcome.Should().Be(DispositionOutcome.Conflict);

        _creates.Should().BeEmpty();
        (await Now(candidate.Id)).StopReason.Should().Be("action_not_found");
        (await ConfirmNow(candidate.Id)).ActionEventId.Should().Be(ActionIdOf(candidate.Id, 2));
    }

    [Fact(DisplayName = "500b must-fire: a row that turns up after the stop finishes the candidate, whatever the right says since; the stop is gone")]
    public async Task ALateRow_FinishesTheCandidate()
    {
        TheActionCanBeRecorded();
        var candidate = await WithAnUnknownCreate();
        _clock.Advance(TimeSpan.FromHours(1));
        await Resume();
        _candidates.Put(AnActionRow(ActionIdOf(candidate.Id), $"cand-action:{candidate.Id:N}"));
        _candidates.Rights[Cand.Right]["statecode"] = new OptionSetValue(1);

        (await Resume()).Finished.Should().Be(1);

        var stored = await Now(candidate.Id);
        (stored.State, stored.ActionEventId, stored.StopReason, stored.ActionBegun).Should().Be((CandidateState.Confirmed, ActionIdOf(candidate.Id), null, null));
        _creates.Should().BeEmpty();
        _evaluations.Should().ContainSingle();
    }

    [Theory(DisplayName = "500b must-fire: when the first row arrives late, after the person confirmed again, it is the one Action")]
    [InlineData("before the look")]
    [InlineData("during the create")]
    public async Task ALateRow_IsTheOneAction(string when)
    {
        TheActionCanBeRecorded();
        var candidate = await WithAnUnknownCreate();
        _clock.Advance(TimeSpan.FromHours(1));
        await Resume();
        var late = AnActionRow(ActionIdOf(candidate.Id), $"cand-action:{candidate.Id:N}");
        if (when == "before the look")
            _candidates.BeforeUpdate = () => _candidates.Put(late);
        else
            _beforeCreateOnly.Enqueue(() => _candidates.Put(late));

        (await ConfirmNow(candidate.Id)).ActionEventId.Should().Be(late.Id);

        _creates.Should().BeEmpty();
        (await Now(candidate.Id)).ActionEventId.Should().Be(late.Id);
    }

    // ── A closed right ───────────────────────────────────────────────────────

    private void TheRightIs(string how)
    {
        var right = _candidates.Rights.GetValueOrDefault(Cand.Right);
        switch (how)
        {
            case "inactive": right!["statecode"] = new OptionSetValue(1); break;
            case "closed": right!["sprk_lifecycle"] = new OptionSetValue((int)Spaarke.Dataverse.Ip.IpStatus.ClosedLifecycle); break;
            case "gone": _candidates.Rights.Clear(); break;
            case "without a state": right!.Attributes.Remove("statecode"); break;
            case "not readable": _candidates.BeforeRightRead = () => throw new TimeoutException("down"); break;
        }
    }

    public static TheoryData<string, string> ClosedRights()
    {
        var data = new TheoryData<string, string>();
        foreach (var how in new[] { "inactive", "closed", "gone", "without a state", "not readable" })
        {
            foreach (var what in new[] { "confirm", "correct", "confirm again" })
                data.Add(how, what);
        }

        return data;
    }

    [Theory(DisplayName = "500b must-fire: on a right that is closed, gone or cannot be read since the card was opened, a confirm and a correct store nothing and create nothing; dismiss still works")]
    [MemberData(nameof(ClosedRights))]
    public async Task OnAClosedRight_NothingIsRecorded(string how, string what)
    {
        TheActionCanBeRecorded();
        var candidate = _candidates.Seed(what == "confirm again" ? Confirmed(c => c with { StopReason = "tries_spent" }) : Cand.Candidate());
        TheRightIs(how);

        var result = what == "correct" ? await CorrectTheDate(candidate.Id, 1, new DateOnly(2026, 12, 5)) : await Confirm(candidate.Id);

        (result.Outcome, result.Code).Should().Be(how switch
        {
            "inactive" or "closed" => (DispositionOutcome.Refused, GateCodes.RightClosed),
            "gone" => (DispositionOutcome.NotFound, GateCodes.NotFound),
            _ => (DispositionOutcome.Unavailable, GateCodes.Unavailable),
        });
        _candidates.Updates.Should().BeEmpty();
        _creates.Should().BeEmpty();
        if (what == "confirm")
        {
            (await CandidateDispositionsOver(Recorder()).DismissAsync(candidate.Id, 1, Cand.User(), Cand.Person, CancellationToken.None))
                .Outcome.Should().Be(DispositionOutcome.Applied);
        }
    }

    [Theory(DisplayName = "500b must-fire: a caller who cannot read the right, or may not record on it, gets that answer and not the state of the right")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheCallersOwnChecks_ComeFirst(bool walled)
    {
        TheActionCanBeRecorded();
        var candidate = _candidates.Seed(Cand.Candidate());
        TheRightIs("closed");
        (walled ? _candidateAccess.Walled : _candidateAccess.NotRecordable).Add(Cand.Right);

        (await Confirm(candidate.Id)).Code.Should().Be(walled ? GateCodes.NotFound : GateCodes.NotPermitted);
        (await CorrectTheDate(candidate.Id, 1, new DateOnly(2026, 12, 5))).Code.Should().Be(walled ? GateCodes.NotFound : GateCodes.NotPermitted);
    }

    [Theory(DisplayName = "500b must-fire: a right that is closed between the confirm and the create gets no Action: the candidate waits again, or is stopped when the right is gone; once the right is reopened, confirming again records the one Action")]
    [InlineData("closed", "right_closed", false)]
    [InlineData("gone", "right_gone", true)]
    [InlineData("not readable", null, true)]
    public async Task ClosedBeforeTheCreate_CreatesNothing(string how, string? reason, bool finishing)
    {
        TheActionCanBeRecorded();
        var candidate = _candidates.Seed(Cand.Candidate());
        var right = _candidates.Rights[Cand.Right];
        _candidates.BeforeUpdate = () => TheRightIs(how);

        var result = await Confirm(candidate.Id);

        result.Outcome.Should().Be(how switch
        {
            "closed" => DispositionOutcome.Refused,
            "gone" => DispositionOutcome.NotFound,
            _ => DispositionOutcome.Unavailable,
        });
        _creates.Should().BeEmpty();
        var stored = await Now(candidate.Id);
        (stored.IsFinishing, stored.StopReason, stored.ActionBegun).Should().Be((finishing, reason, null));

        right.Attributes.Remove("sprk_lifecycle");
        _candidates.Rights[Cand.Right] = right;
        _candidates.BeforeRightRead = null;
        (await ConfirmNow(candidate.Id)).Outcome.Should().Be(DispositionOutcome.Applied);
        OneActionFor(candidate.Id);
    }

    [Theory(DisplayName = "500b must-fire: whenever its right was closed, a confirmation without an Action waits again: its confirmer is told once, and it can be dismissed")]
    [InlineData(null)]
    [InlineData("tries_spent")]
    [InlineData("right_changed")]
    public async Task OnAClosedRight_AConfirmationWithoutAnAction_WaitsAgain(string? stopped)
    {
        TheActionCanBeRecorded();
        _candidateAccess.ReadableUsers.UnionWith([Cand.Person, Cand.Reviewer]);
        var candidate = _candidates.Seed(Confirmed(c => stopped is null ? c : c with { FinishTries = CandidateResumer.Stop, StopReason = stopped }));
        _clock.Advance(TimeSpan.FromHours(1));
        if (stopped is not null)
        {
            await Resume();
            (await Now(candidate.Id)).StopReason.Should().Be(stopped, "the right is open");
        }

        TheRightIs("closed");
        (await Resume()).Stopped.Should().Be(1);
        await Resume();

        var stored = await Now(candidate.Id);
        WaitsAgain(stored, "right_closed");
        _candidates.Told.Should().Equal(Cand.Person);
        _creates.Should().BeEmpty();
        (await CandidateDispositionsOver(Recorder()).DismissAsync(candidate.Id, stored.Version, Cand.User(), Cand.Reviewer, CancellationToken.None))
            .Outcome.Should().Be(DispositionOutcome.Applied);
        (await ActionStore().CasesAsync(CancellationToken.None)).Cases.Should().BeEmpty();
    }

    [Fact(DisplayName = "500b must-not-fire: a stopped confirmation whose Action is there is not handed back when its right is closed")]
    public async Task OnAClosedRight_AStoppedConfirmationWithAnAction_IsLeft()
    {
        TheActionCanBeRecorded();
        var candidate = _candidates.Seed(Confirmed(c => c with { FinishTries = CandidateResumer.Stop, StopReason = "tries_spent" }));
        _candidates.Put(AnActionRow(ActionIdOf(candidate.Id), $"cand-action:{candidate.Id:N}"));
        TheRightIs("closed");
        _clock.Advance(TimeSpan.FromHours(1));

        (await Resume()).Stopped.Should().Be(0);

        (await Now(candidate.Id)).IsFinishing.Should().BeTrue();
    }

    [Fact(DisplayName = "500b must-not-fire: on a closed right a confirmation whose Action is there is still finished, and a finished one keeps its answer")]
    public async Task OnAClosedRight_ARecordedActionIsKept()
    {
        TheActionCanBeRecorded();
        var candidate = await InterruptedAt("after the create");
        TheRightIs("closed");

        (await Confirm(candidate.Id)).Outcome.Should().Be(DispositionOutcome.Applied);
        TheRightIs("not readable");
        (await Confirm(candidate.Id)).Outcome.Should().Be(DispositionOutcome.AlreadyDone);

        OneActionFor(candidate.Id);
    }
}
