using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Rules.Catalog;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Intake;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Intake;
using Sprk.Bff.Api.Tests.Services.Rules.Intake.Gate;
using Xunit;
using Directory = Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory;

namespace Sprk.Bff.Api.Tests.Seam.RecordCreation;

/// <summary>
/// spaarke-rules-engine-r1 task 500b: a confirmed docket candidate's Action through the real <c>RecordCreationService</c>, the candidate store and the
/// dispositions, and the resumer that finishes a confirmation whose recording was interrupted.
/// </summary>
public sealed partial class RecordCreationServicePipelineSeamTests
{
    private static readonly DateTimeOffset ConfirmedAt = new(2026, 12, 11, 9, 0, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider _clock = new(ConfirmedAt);
    private readonly List<JobContract> _evaluations = [];
    private readonly FakeCandidateAccess _candidateAccess = new();
    private readonly Sprk.Bff.Api.Tests.Services.Rules.Store.ListLogger<CandidateActionRecorder> _recorderLog = new();
    private readonly Sprk.Bff.Api.Tests.Services.Rules.Store.ListLogger<CandidateResumer> _resumerLog = new();
    private readonly Sprk.Bff.Api.Tests.Services.Rules.Store.ListLogger<DataverseCandidateStore> _storeLog = new();

    /// <summary>What the next submits to the job queue throw, one per submit; an empty queue takes the job.</summary>
    private readonly Queue<Exception> _submitFaults = new();

    /// <summary>What the next create-only writes do instead of landing, one per write.</summary>
    private readonly Queue<Action> _beforeCreateOnly = new();

    /// <summary>The right is there, the create-only write answers as Dataverse does, and the store sees what it wrote.</summary>
    private void TheActionCanBeRecorded(bool secure = false)
    {
        TheMatchedRight(secure);
        _candidates.Rights[Cand.Right] = new Entity("sprk_ipright", Cand.Right)
        {
            ["statecode"] = new OptionSetValue(0),
            ["modifiedon"] = ConfirmedAt.UtcDateTime.AddDays(-3),
        };
        _appOnly
            .Setup(a => a.CreateRecordFieldsOnlyAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object?>>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, Dictionary<string, object?> fields, CancellationToken _) =>
            {
                if (_beforeCreateOnly.TryDequeue(out var before))
                    before();
                if (_candidates.Rows.Any(r => r.Id == id) || _creates.Any(c => c.Id == id))
                    throw new RecordIdTakenException(table, id);
                if (_candidates.Rows.Any(r => r.GetAttributeValue<string>("sprk_intentkey") == StringOf(fields, "sprk_intentkey")))
                    throw NumberTaken();
                _createOnlyAttempts.Add((table, id));
                _creates.Add((table, id, fields));
                Materialize(table, id, fields);
                return Task.CompletedTask;
            });
        _readBack.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_event"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new EntityCollection([.. _candidates.Rows]));
    }

    private DataverseCandidateStore ActionStore()
    {
        _candidates.CreatedElsewhere = () => [.. _creates.Where(c => c.Table == "sprk_event").Select(c =>
            CandidateWorld.RowOf(c.Id, c.Fields.Where(f => !f.Key.StartsWith("ownerid", StringComparison.Ordinal)).ToDictionary()))];
        return _candidates.Store(logger: _storeLog);
    }

    /// <summary>The check of the Tasks to leave out: off, unless a test opens it.</summary>
    private TaskChoiceDoor _door = ClosedDoor.New();

    private CandidateActionRecorder Recorder()
    {
        var jobs = new Mock<JobSubmissionService>(MockBehavior.Strict,
            Options.Create(new Sprk.Bff.Api.Configuration.ServiceBusOptions { QueueName = "sdap-jobs" }), NullLogger<JobSubmissionService>.Instance,
            new Mock<Azure.Messaging.ServiceBus.ServiceBusClient>().Object);
        jobs.Setup(j => j.SubmitJobAsync(It.IsAny<JobContract>(), It.IsAny<CancellationToken>()))
            .Returns((JobContract job, CancellationToken _) =>
            {
                if (_submitFaults.TryDequeue(out var fault))
                    throw fault;
                lock (_evaluations)
                    _evaluations.Add(job);
                return Task.CompletedTask;
            });
        return new CandidateActionRecorder(Service(), _candidates.Mock.Object, ActionStore(), Runs(), jobs.Object, _candidates.Lease, _clock, _recorderLog);
    }

    private CandidateDispositions CandidateDispositionsOver(CandidateActionRecorder recorder) =>
        new(ActionStore(), _candidateAccess, recorder, _door, _clock, NullLogger<CandidateDispositions>.Instance);

    private Task<DispositionResult> Confirm(Guid id, int version = 1) =>
        CandidateDispositionsOver(Recorder()).ConfirmAsync(id, version, Cand.User(), Cand.Person, "corr", CancellationToken.None);

    /// <summary>Confirms the candidate as it is stored now.</summary>
    private async Task<DispositionResult> ConfirmNow(Guid id) => await Confirm(id, (await StoredCandidate(id))!.Version);

    private Task<CandidateResumeRun> Resume()
    {
        var recorder = Recorder();
        return new CandidateResumer(ActionStore(), CandidateDispositionsOver(recorder), recorder, _candidates.Notifier(_candidateAccess), _clock, _resumerLog)
            .RunAsync("run", CancellationToken.None);
    }

    private static DocketCandidate Confirmed(Func<DocketCandidate, DocketCandidate>? change = null)
    {
        var candidate = Cand.Candidate() with { State = CandidateState.Confirmed, DispositionedBy = Cand.Person, DispositionedAt = ConfirmedAt };
        return change?.Invoke(candidate) ?? candidate;
    }

    private static Guid ActionIdOf(Guid candidate, int entry = 1) => CreateOnlyRecordId.ForCandidateAction(candidate, entry).Value;

    /// <summary>A row as this application records a candidate's Action about the matched right, changed by <paramref name="change"/>.</summary>
    private static Entity AnActionRow(Guid id, string? claim, Action<Entity>? change = null)
    {
        var row = new Entity("sprk_event", id)
        {
            ["createdby"] = new EntityReference("systemuser", CandidateWorld.App),
            ["sprk_source"] = new OptionSetValue(1),
            ["sprk_regardingipright"] = new EntityReference("sprk_ipright", Cand.Right),
        };
        if (claim is not null)
            row["sprk_intentkey"] = claim;
        change?.Invoke(row);
        return row;
    }

    private Task<DocketCandidate?> StoredCandidate(Guid id) => ActionStore().FindAsync(id, CancellationToken.None);

    private void OneActionFor(Guid candidate, int evaluations = 1)
    {
        _creates.Should().ContainSingle().Which.Id.Should().Be(ActionIdOf(candidate));
        _evaluations.Should().HaveCount(evaluations);
        _evaluations.Select(j => j.IdempotencyKey).Distinct().Should().ContainSingle();
    }

    // ── The recorder ─────────────────────────────────────────────────────────

    [Theory(DisplayName = "500b must-fire: a confirmed candidate records one Action: origin System, under the right and owned through it, with its claim and its creator person; its evaluation is enqueued")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Confirm_RecordsTheActionOfTheCandidate(bool secure)
    {
        TheActionCanBeRecorded(secure);
        var candidate = _candidates.Seed(Cand.Candidate(Cand.Signal(facts: [Cand.Fact("claims", "a-value-from-the-source")])));
        var type = Guid.NewGuid();
        _candidates.EventTypes = () => new EntityCollection([new Entity("sprk_eventtype_ref", type) { ["sprk_catalogkind"] = new OptionSetValue((int)EventTypeCatalogKind.Action) }]);

        var result = await Confirm(candidate.Id);

        result.Outcome.Should().Be(DispositionOutcome.Applied);
        OneActionFor(candidate.Id);
        var (_, id, fields) = _creates[0];
        result.ActionEventId.Should().Be(id);
        (Owner(fields) == Directory.SecureNamedTeam).Should().Be(secure, "the owner follows the right");
        Bind(fields, "sprk_RegardingIPRight@odata.bind").Should().Be($"/sprk_iprights({Cand.Right:D})");
        Bind(fields, "sprk_EventType_Ref@odata.bind").Should().Be($"/sprk_eventtype_refs({type:D})");
        Bind(fields, "sprk_CreatedByPerson@odata.bind").Should().Be($"/systemusers({Cand.Person:D})");
        IntOf(fields, "sprk_source").Should().Be(1);
        StringOf(fields, "sprk_eventtypecode").Should().Be(Cand.Code);
        StringOf(fields, "sprk_basedate").Should().Be("2026-12-01");
        StringOf(fields, "sprk_intentkey").Should().Be($"cand-action:{candidate.Id:N}");
        fields.Keys.Should().NotContain(k => k.StartsWith("sprk_rule", StringComparison.Ordinal) || k.StartsWith("sprk_candidate", StringComparison.Ordinal)
            || k == "sprk_engineseal" || k == "sprk_runid" || k == "sprk_EngineRight@odata.bind");
        fields.Values.Should().NotContain(v => $"{v}".Contains("a-value-from-the-source", StringComparison.Ordinal));

        _evaluations[0].JobType.Should().Be(EvaluateActionJobHandler.JobTypeName);
        _evaluations[0].IdempotencyKey.Should().Be(EvaluateActionJobHandler.CreateJob(new EvaluateActionPayload(id, Cand.Right), "any").IdempotencyKey);
        (await StoredCandidate(candidate.Id))!.ActionEventId.Should().Be(id);
        _candidates.Lease.Asked.Should().Equal(["rules-candidate-right:" + Cand.Right.ToString("D")], "it takes the candidate lease of the right and no other");
    }

    [Fact(DisplayName = "500b must-fire: confirms at the same time record one Action")]
    public async Task ConcurrentConfirms_RecordOneActionInDataverse()
    {
        TheActionCanBeRecorded();
        var candidate = _candidates.Seed(Cand.Candidate());
        // While the first confirm holds the lease, before its create, two others run to their end.
        List<DispositionResult> others = [];
        _candidates.Lease.BeforeNextRenew = async () =>
        {
            others.Add(await Confirm(candidate.Id));
            others.Add(await Confirm(candidate.Id));
        };

        var first = await Confirm(candidate.Id);
        var last = await Confirm(candidate.Id);

        first.Outcome.Should().Be(DispositionOutcome.Applied);
        others.Should().HaveCount(2).And.OnlyContain(r => r.Outcome == DispositionOutcome.Unavailable, "the lease of the right was held");
        (last.Outcome, last.ActionEventId).Should().Be((DispositionOutcome.AlreadyDone, first.ActionEventId));
        OneActionFor(candidate.Id);
    }

    [Theory(DisplayName = "500b must-fire: a row is taken for the Action only when it has the derived id and this application made it for nobody, of origin System, about the same right; any other at the id or the claim refuses the candidate and is logged as an error")]
    [InlineData("id", "own", true)]
    [InlineData("claim", "own", false)]
    [InlineData("id", "a person's", false)]
    [InlineData("claim", "a person's", false)]
    [InlineData("id", "on behalf of a person", false)]
    [InlineData("claim", "on behalf of a person", false)]
    [InlineData("id", "another right", false)]
    [InlineData("claim", "another right", false)]
    [InlineData("id", "no right", false)]
    [InlineData("id", "another origin", false)]
    [InlineData("claim", "another origin", false)]
    [InlineData("id", "no origin", false)]
    public async Task ARowAtTheIdOrTheClaim_IsJudged(string at, string whose, bool own)
    {
        TheActionCanBeRecorded();
        foreach (var arrives in new[] { "before", "during" })
        {
            var candidate = _candidates.Seed(Cand.Candidate(Cand.Signal(officeDate: new DateOnly(2026, 11, arrives == "before" ? 1 : 2))));
            var holder = AnActionRow(at == "id" ? ActionIdOf(candidate.Id) : Guid.NewGuid(), at == "claim" ? $"cand-action:{candidate.Id:N}" : null, row =>
            {
                switch (whose)
                {
                    case "a person's": row["createdby"] = new EntityReference("systemuser", Cand.Person); break;
                    case "on behalf of a person": row["createdonbehalfby"] = new EntityReference("systemuser", Cand.Person); break;
                    case "another right": row["sprk_regardingipright"] = new EntityReference("sprk_ipright", Cand.OtherRight); break;
                    case "no right": row.Attributes.Remove("sprk_regardingipright"); break;
                    case "another origin": row["sprk_source"] = new OptionSetValue(5); break;
                    case "no origin": row.Attributes.Remove("sprk_source"); break;
                }
            });
            if (arrives == "before")
                _candidates.Put(holder);
            else
                _beforeCreateOnly.Enqueue(() => _candidates.Put(holder));
            _evaluations.Clear();
            _recorderLog.Lines.Clear();

            var result = await Confirm(candidate.Id);

            _creates.Should().BeEmpty(arrives);
            var stored = (await StoredCandidate(candidate.Id))!;
            if (own)
            {
                (result.Outcome, result.ActionEventId, stored.ActionEventId).Should().Be((DispositionOutcome.Applied, holder.Id, holder.Id), arrives);
                _evaluations.Should().ContainSingle();
            }
            else
            {
                (result.Outcome, result.Code).Should().Be((DispositionOutcome.Refused, GateCodes.ActionIdHeld), arrives);
                (stored.State, stored.ActionEventId, stored.DispositionedBy).Should().Be((CandidateState.Pending, null, null), arrives);
                _evaluations.Should().BeEmpty();
                _recorderLog.Lines.Should().ContainSingle(l => l.StartsWith("Error "))
                    .Which.Should().Contain(candidate.Id.ToString()).And.Contain(holder.Id.ToString()).And.Contain(GateCodes.ActionIdHeld);
            }
        }
    }

    [Fact(DisplayName = "500b must-fire: the Action at the derived id is found also when another row holds the claim")]
    public async Task TheRowAtTheDerivedId_CountsWhoeverHoldsTheClaim()
    {
        TheActionCanBeRecorded();
        var candidate = _candidates.Seed(Cand.Candidate());
        _candidates.Put(AnActionRow(Guid.NewGuid(), $"cand-action:{candidate.Id:N}"));
        _candidates.Put(AnActionRow(ActionIdOf(candidate.Id), null));

        var result = await Confirm(candidate.Id);

        (result.Outcome, result.ActionEventId).Should().Be((DispositionOutcome.Applied, ActionIdOf(candidate.Id)));
        _creates.Should().BeEmpty();
    }

    [Theory(DisplayName = "500b must-fire: without the lease of the right, or once it is lost, nothing is created and the candidate stays finishing")]
    [InlineData("held")]
    [InlineData("lost")]
    [InlineData("down")]
    public async Task WithoutTheLease_NothingIsRecorded(string how)
    {
        TheActionCanBeRecorded();
        var candidate = _candidates.Seed(Cand.Candidate());
        _candidates.Lease.Refuses = how == "held";
        _candidates.Lease.Loses = how == "lost";
        _candidates.Lease.Fails = how == "down";

        var result = await Confirm(candidate.Id);

        result.Outcome.Should().Be(DispositionOutcome.Unavailable);
        _creates.Should().BeEmpty();
        _evaluations.Should().BeEmpty();
        (await StoredCandidate(candidate.Id))!.IsFinishing.Should().BeTrue();
    }

    [Theory(DisplayName = "500b must-fire: the recorder reads the confirmation again under the lease: a candidate that is not confirmed, names no person or has changed records nothing")]
    [InlineData("pending")]
    [InlineData("dismissed")]
    [InlineData("no person")]
    [InlineData("changed")]
    [InlineData("gone")]
    public async Task ACandidateThatIsNotTheConfirmation_RecordsNothing(string how)
    {
        TheActionCanBeRecorded();
        var asked = Confirmed();
        _candidates.Seed(how switch
        {
            "pending" => asked with { State = CandidateState.Pending, DispositionedBy = null, DispositionedAt = null },
            "dismissed" => asked with { State = CandidateState.Dismissed },
            "no person" => asked with { DispositionedBy = null },
            "changed" => asked with { Version = asked.Version + 1 },
            _ => asked,
        });
        if (how == "gone")
            _candidates.Remove(asked.Id);

        var result = await Recorder().RecordAsync(asked, "corr", CancellationToken.None);

        result.Should().Be(new CandidateRecordResult(CandidateRecordState.Unavailable, null, GateCodes.Unavailable));
        _creates.Should().BeEmpty();
        _evaluations.Should().BeEmpty();
    }

    [Fact(DisplayName = "500b: a create the server refuses leaves the candidate finishing, and the retry records it")]
    public async Task ARefusedCreate_IsRetried()
    {
        TheActionCanBeRecorded();
        var candidate = _candidates.Seed(Cand.Candidate());
        _resolverFault = new TimeoutException("down");

        (await Confirm(candidate.Id)).Outcome.Should().Be(DispositionOutcome.Unavailable);
        _creates.Should().BeEmpty();
        (await StoredCandidate(candidate.Id))!.ActionBegun.Should().BeNull("a refused create created nothing");

        _resolverFault = null;
        (await Confirm(candidate.Id)).Outcome.Should().Be(DispositionOutcome.Applied);
        OneActionFor(candidate.Id);
    }

    // ── The resumer ──────────────────────────────────────────────────────────

    /// <summary>Interrupts one confirm at <paramref name="step"/> and brings everything back up.</summary>
    private async Task<DocketCandidate> InterruptedAt(string step)
    {
        var candidate = _candidates.Seed(Cand.Candidate());
        switch (step)
        {
            case "after the mark": _candidates.Lease.Fails = true; break;
            case "before the create": // the second write says that the create begins
                _candidates.BeforeUpdate = () => _candidates.BeforeUpdate = () => throw new TimeoutException("down");
                break;
            case "after the create": _submitFaults.Enqueue(new TimeoutException("down")); break;
            case "after the enqueue":
                _candidates.BeforeUpdate = () => _candidates.BeforeUpdate = () => _candidates.BeforeUpdate = () => throw new TimeoutException("down");
                break;
        }

        (await Confirm(candidate.Id)).Outcome.Should().NotBe(DispositionOutcome.Applied);
        _candidates.Lease.Fails = false;
        _candidates.BeforeUpdate = null;
        (await StoredCandidate(candidate.Id))!.IsFinishing.Should().BeTrue(step);
        return candidate;
    }

    public static TheoryData<string, int, int> Interruptions() => new()
    {
        { "after the mark", 0, 1 },
        { "before the create", 0, 1 },
        { "after the create", 1, 1 },
        { "after the enqueue", 1, 2 },
    };

    [Theory(DisplayName = "500b must-fire: a confirm interrupted at any step is finished by the resumer with the one Action and its evaluation enqueued; the next run has nothing to do")]
    [MemberData(nameof(Interruptions))]
    public async Task TheResumer_FinishesAnInterruptedConfirm(string step, int actionsBefore, int evaluations)
    {
        TheActionCanBeRecorded();
        var candidate = await InterruptedAt(step);
        _creates.Should().HaveCount(actionsBefore);
        _clock.Advance(TimeSpan.FromHours(1));

        var run = await Resume();

        run.Should().Be(new CandidateResumeRun(1, 1, 0, 0, false));
        OneActionFor(candidate.Id, evaluations);
        Bind(_creates[0].Fields, "sprk_CreatedByPerson@odata.bind").Should().Be($"/systemusers({Cand.Person:D})", "the person who confirmed");
        var stored = (await StoredCandidate(candidate.Id))!;
        (stored.State, stored.ActionEventId, stored.DispositionedBy).Should().Be((CandidateState.Confirmed, ActionIdOf(candidate.Id), Cand.Person));
        _candidateAccess.CallerChecks.Should().ContainSingle("only the confirm itself asked what its caller can read");
        (await Resume()).Should().Be(new CandidateResumeRun(0, 0, 0, 0, false));
        OneActionFor(candidate.Id, evaluations);
    }

    [Fact(DisplayName = "500b must-fire: an interrupted confirmation of a further Action is finished by the resumer without asking again; the row keeps the ids it named")]
    public async Task TheResumer_FinishesAFurtherAction_WithoutAskingAgain()
    {
        TheActionCanBeRecorded();
        var candidate = _candidates.Seed(Cand.Candidate());
        Guid[] there = [Guid.NewGuid(), Guid.NewGuid()];
        _candidateAccess.Actions[candidate.Key] = there;
        _candidates.Lease.Fails = true;
        await CandidateDispositionsOver(Recorder()).ConfirmAsync(candidate.Id, 1, Cand.User(), Cand.Person, "corr", CancellationToken.None, there);
        _candidates.Lease.Fails = false;
        _candidateAccess.ActionReadFaults = true;
        _clock.Advance(TimeSpan.FromHours(1));

        (await Resume()).Should().Be(new CandidateResumeRun(1, 1, 0, 0, false));

        OneActionFor(candidate.Id);
        _candidateAccess.ActionLooks.Should().Be(1, "only the confirm itself asked");
        var stored = (await StoredCandidate(candidate.Id))!;
        stored.KnownActionEventIds.Should().Equal(there);
        (stored.State, stored.ActionEventId, stored.DispositionedBy).Should().Be((CandidateState.Confirmed, ActionIdOf(candidate.Id), Cand.Person));
    }

    [Fact(DisplayName = "500b must-fire: a correction with a value the person typed is finished by the resumer without a question about who can read it")]
    public async Task TheResumer_FinishesACorrectionWithATypedValue()
    {
        TheActionCanBeRecorded();
        var candidate = _candidates.Seed(Cand.Candidate(Cand.Signal(facts: [Cand.Fact("months", "3")])));
        _candidates.Lease.Fails = true;
        await CandidateDispositionsOver(Recorder()).CorrectAsync(
            candidate.Id, 1, new CandidateCorrectionRequest(null, null, [new ExtractedFact("months", "2")]), Cand.User(), Cand.Person, "corr", CancellationToken.None);
        _candidates.Lease.Fails = false;
        _candidateAccess.Faults = true;
        _candidateAccess.NotRecordable.Add(Cand.Right);
        _clock.Advance(TimeSpan.FromHours(1));

        (await Resume()).Should().Be(new CandidateResumeRun(1, 1, 0, 0, false));

        OneActionFor(candidate.Id);
        var stored = (await StoredCandidate(candidate.Id))!;
        (stored.State, stored.Facts.Single().Value, stored.ActionEventId).Should().Be((CandidateState.Corrected, "2", ActionIdOf(candidate.Id)));
    }

    [Theory(DisplayName = "500b must-fire: a person who confirms again also finishes an interrupted confirm with the one Action")]
    [MemberData(nameof(Interruptions))]
    public async Task ASecondConfirm_FinishesAnInterruptedConfirm(string step, int actionsBefore, int evaluations)
    {
        TheActionCanBeRecorded();
        var candidate = await InterruptedAt(step);
        _creates.Should().HaveCount(actionsBefore);

        (await Confirm(candidate.Id)).Outcome.Should().Be(DispositionOutcome.Applied);

        OneActionFor(candidate.Id, evaluations);
    }

    [Fact(DisplayName = "500b must-fire: the resumer leaves waiting, dismissed and finished candidates and a confirmation that was just made alone")]
    public async Task TheResumer_LeavesOthersAlone()
    {
        TheActionCanBeRecorded();
        var day = 1;
        DocketCandidate Seed(Func<DocketCandidate, DocketCandidate> with) =>
            _candidates.Seed(with(Cand.Candidate(Cand.Signal(officeDate: new DateOnly(2026, 10, day++))) with { DispositionedBy = Cand.Person, DispositionedAt = ConfirmedAt }));
        Seed(c => c with { DispositionedBy = null, DispositionedAt = null });
        Seed(c => c with { State = CandidateState.Dismissed });
        Seed(c => c with { State = CandidateState.Confirmed, ActionEventId = Guid.NewGuid() });
        Seed(c => c with { State = CandidateState.Confirmed, DispositionedAt = ConfirmedAt.AddHours(1).AddMinutes(-4) });
        // The state column says Confirmed; the payload says Pending.
        var byHand = Seed(c => c with { DispositionedBy = null, DispositionedAt = null });
        _candidates.Change(byHand.Id, row => row[EngineEventColumns.ConfirmationState] = new OptionSetValue((int)CandidateState.Confirmed));
        _clock.Advance(TimeSpan.FromHours(1));

        var run = await Resume();

        (run.Finishing, run.Finished, run.Stopped, run.Failed).Should().Be((1, 0, 0, 0), "only the confirmation that was just made is finishing");
        (await _candidates.Store().QueryAsync(new CandidateQuery(CandidateQueryScope.Finishing, 10), CancellationToken.None)).Items
            .Should().ContainSingle("the store lists no other").Which.State.Should().Be(CandidateState.Confirmed);
        _candidates.Updates.Should().BeEmpty();
        _creates.Should().BeEmpty();
        _evaluations.Should().BeEmpty();
    }

    [Theory(DisplayName = "500b must-fire: the resumer reads the right again: gone, closed, inactive or changed since the confirmation ends the tries, with one error that names it; with a closed one the candidate waits again")]
    [InlineData("gone", "right_gone", true)]
    [InlineData("closed", "right_closed", false)]
    [InlineData("inactive", "right_closed", false)]
    [InlineData("changed", "right_changed", true)]
    [InlineData("no date", "right_changed", true)]
    public async Task TheResumer_ReadsTheRightAgain(string how, string reason, bool finishing)
    {
        TheActionCanBeRecorded();
        var candidate = _candidates.Seed(Confirmed());
        var right = _candidates.Rights[Cand.Right];
        switch (how)
        {
            case "gone": _candidates.Rights.Clear(); break;
            case "closed": right["sprk_lifecycle"] = new OptionSetValue(659490003); break;
            case "inactive": right["statecode"] = new OptionSetValue(1); break;
            case "changed": right["modifiedon"] = ConfirmedAt.UtcDateTime.AddSeconds(1); break;
            case "no date": right.Attributes.Remove("modifiedon"); break;
        }

        _clock.Advance(TimeSpan.FromHours(1));

        (await Resume()).Should().Be(new CandidateResumeRun(1, 0, 1, 0, false));
        (await Resume()).Should().Be(new CandidateResumeRun(finishing ? 1 : 0, 0, 0, 0, false));

        _creates.Should().BeEmpty();
        _evaluations.Should().BeEmpty();
        _resumerLog.Lines.Should().ContainSingle(l => l.StartsWith("Error "))
            .Which.Should().Contain(candidate.Id.ToString()).And.Contain(Cand.Right.ToString()).And.Contain(reason);
        (await StoredCandidate(candidate.Id))!.IsFinishing.Should().Be(finishing);
        (await ActionStore().CasesAsync(CancellationToken.None)).Cases.Should()
            .Equal(new CandidateCase(candidate.Id, CandidateCaseKind.ConfirmationStopped, reason, Cand.Right));

        // The right is open again, and a person decides again, on the card as it is now: the one from before the stop does not take the confirmation over.
        (right["statecode"], right["sprk_lifecycle"]) = (new OptionSetValue(0), null);
        _candidates.Rights[Cand.Right] = right;
        (await Confirm(candidate.Id)).Outcome.Should().Be(DispositionOutcome.Conflict);
        _creates.Should().BeEmpty();
        (await ConfirmNow(candidate.Id)).Outcome.Should().Be(DispositionOutcome.Applied);
        OneActionFor(candidate.Id);
        (await ActionStore().CasesAsync(CancellationToken.None)).Cases.Should().BeEmpty();
    }

    [Fact(DisplayName = "500b: an Action that is already recorded is kept on its candidate although the right has changed since")]
    public async Task ARecordedAction_IsKept_WhateverTheRightSays()
    {
        TheActionCanBeRecorded();
        var candidate = await InterruptedAt("after the create");
        _candidates.Rights.Clear();
        _clock.Advance(TimeSpan.FromHours(1));

        (await Resume()).Should().Be(new CandidateResumeRun(1, 1, 0, 0, false));

        OneActionFor(candidate.Id);
    }

    [Theory(DisplayName = "500b must-fire: a confirmation is tried five times, then stopped with one error; the tries are kept with the candidate")]
    [InlineData("the lease")]
    [InlineData("the right's read")]
    [InlineData("the queue")]
    public async Task TheResumer_StopsAfterItsTries(string down)
    {
        TheActionCanBeRecorded();
        var candidate = _candidates.Seed(Confirmed());
        _candidates.Lease.Fails = down == "the lease";
        _candidates.BeforeRightRead = down == "the right's read" ? () => throw new TimeoutException("down") : null;
        for (var i = 0; down == "the queue" && i < 20; i++)
            _submitFaults.Enqueue(new TimeoutException("down"));
        _clock.Advance(TimeSpan.FromHours(1));

        for (var i = 1; i <= CandidateResumer.MaxTries; i++)
        {
            (await Resume()).Should().Be(new CandidateResumeRun(1, 0, 0, 1, false));
            (await StoredCandidate(candidate.Id))!.FinishTries.Should().Be(i);
        }

        _resumerLog.Lines.Should().NotContain(l => l.StartsWith("Error "));
        (await Resume()).Should().Be(new CandidateResumeRun(1, 0, 1, 0, false));
        (await Resume()).Should().Be(new CandidateResumeRun(1, 0, 0, 0, false));
        _resumerLog.Lines.Should().ContainSingle(l => l.StartsWith("Error ")).Which.Should().Contain(candidate.Id.ToString()).And.Contain("tries_spent");
        _evaluations.Should().BeEmpty();
        _creates.Should().HaveCount(down == "the queue" ? 1 : 0);
    }

    [Fact(DisplayName = "500b must-fire: a confirmation that names no person is stopped and records nothing")]
    public async Task AConfirmationWithoutAPerson_IsStopped()
    {
        TheActionCanBeRecorded();
        var candidate = _candidates.Seed(Confirmed(c => c with { DispositionedBy = null }));
        _clock.Advance(TimeSpan.FromHours(1));

        (await Resume()).Should().Be(new CandidateResumeRun(1, 0, 1, 0, false));

        _creates.Should().BeEmpty();
        _resumerLog.Lines.Should().ContainSingle(l => l.StartsWith("Error ")).Which.Should().Contain(candidate.Id.ToString()).And.Contain("no_person");
    }

    [Fact(DisplayName = "500b must-fire: a person who confirms a stopped candidate again is the one it is recorded for, and its tries begin again when that is interrupted")]
    public async Task ConfirmingAStoppedCandidateAgain_BeginsItsTriesAgain()
    {
        TheActionCanBeRecorded();
        var candidate = _candidates.Seed(Confirmed(c => c with { DispositionedBy = Cand.Reviewer, FinishTries = CandidateResumer.MaxTries + 1, StopReason = "tries_spent" }));
        _clock.Advance(TimeSpan.FromHours(1));
        _submitFaults.Enqueue(new TimeoutException("down"));

        (await Confirm(candidate.Id)).Outcome.Should().NotBe(DispositionOutcome.Applied);

        var stored = (await StoredCandidate(candidate.Id))!;
        (stored.IsFinishing, stored.StopReason, stored.FinishTries, stored.DispositionedBy).Should().Be((true, null, 0, Cand.Person));
        (await ActionStore().CasesAsync(CancellationToken.None)).Cases.Should().BeEmpty();
        _clock.Advance(TimeSpan.FromHours(1));
        (await Resume()).Finished.Should().Be(1);
        OneActionFor(candidate.Id);
    }

    [Theory(DisplayName = "500b must-fire: a marker that says finished while the payload does not is met by the resumer: the row is refused, logged and left alone")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AWrongFinishedMarker_IsRefused(bool marked)
    {
        TheActionCanBeRecorded();
        var candidate = _candidates.Seed(
            marked ? Confirmed() : Confirmed(c => c with { ActionEventId = Guid.NewGuid() }),
            row =>
            {
                row["sprk_candidatefinished"] = marked;
                row["modifiedon"] = DateTime.UtcNow.AddDays(-1);
            });
        _clock.Advance(TimeSpan.FromHours(1));

        var run = await Resume();

        run.Should().Be(new CandidateResumeRun(0, 0, 0, 0, true));
        _creates.Should().BeEmpty();
        _candidates.Updates.Should().BeEmpty();
        _storeLog.Lines.Should().Contain(l => l.Contains(candidate.Id.ToString()) && l.Contains(CandidateRow.FinishedMismatch));
    }

    [Fact(DisplayName = "500b must-fire: a candidate whose Action id is held by another row goes back to waiting, and the next run does not touch it")]
    public async Task TheResumer_HandsARefusedCandidateBack()
    {
        TheActionCanBeRecorded();
        var candidate = _candidates.Seed(Confirmed());
        _candidates.Put(AnActionRow(ActionIdOf(candidate.Id), null, row => row["createdby"] = new EntityReference("systemuser", Cand.Person)));
        _clock.Advance(TimeSpan.FromHours(1));

        (await Resume()).Should().Be(new CandidateResumeRun(1, 0, 1, 0, false));
        (await Resume()).Should().Be(new CandidateResumeRun(0, 0, 0, 0, false));

        var stored = (await StoredCandidate(candidate.Id))!;
        (stored.State, stored.FinishTries).Should().Be((CandidateState.Pending, 0));
        _creates.Should().BeEmpty();
        _resumerLog.Lines.Should().ContainSingle(l => l.StartsWith("Error ")).Which.Should().Contain(GateCodes.ActionIdHeld);
    }

    [Fact(DisplayName = "500b must-fire: two resumers at once make one try: the one that loses the write leaves the candidate alone")]
    public async Task TwoResumers_MakeOneTry()
    {
        TheActionCanBeRecorded();
        var candidate = _candidates.Seed(Confirmed());
        _clock.Advance(TimeSpan.FromHours(1));
        CandidateResumeRun? other = null;
        _candidates.BeforeUpdate = () => other = Task.Run(Resume).GetAwaiter().GetResult();

        var run = await Resume();

        other.Should().Be(new CandidateResumeRun(1, 1, 0, 0, false));
        run.Should().Be(new CandidateResumeRun(1, 0, 0, 0, false));
        OneActionFor(candidate.Id);
    }

    [Fact(DisplayName = "500b: the logs of the recorder and the resumer carry ids and codes, and no value of the candidate")]
    public async Task TheLogs_CarryIdsAndCodesOnly()
    {
        TheActionCanBeRecorded();
        _candidates.Seed(Confirmed(c => c with { Facts = [Cand.Fact("claims", "a-value-from-the-source")] }));
        _submitFaults.Enqueue(new InvalidOperationException("a-value-from-the-source"));
        _clock.Advance(TimeSpan.FromHours(1));

        await Resume();
        await Resume();

        _recorderLog.Lines.Concat(_resumerLog.Lines).Should().NotBeEmpty()
            .And.NotContain(l => l.Contains("a-value-from-the-source") || l.Contains(Cand.Code) || l.Contains("2026-12-01"));
    }
}
