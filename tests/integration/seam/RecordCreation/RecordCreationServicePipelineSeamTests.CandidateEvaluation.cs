using System.Collections.Concurrent;
using System.Globalization;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Evaluation.Ip;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Intake;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Tests.Services.Rules.Evaluation;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Intake;
using Sprk.Bff.Api.Tests.Shared.RulesFacts;
using Sprk.Bff.Api.Tests.Services.Rules.Intake.Gate;
using Xunit;
using Directory = Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory;

namespace Sprk.Bff.Api.Tests.Seam.RecordCreation;

/// <summary>
/// spaarke-rules-engine-r1 task 500b: from the confirmation of a docket candidate to the Tasks of its Action. The Action is the row the real recorder and
/// create pipeline write, the job is the one the recorder submits, and the real evaluate job runs it over the committed release, the fact fixtures and the real plan
/// executor. The table is in memory.
/// </summary>
public sealed partial class RecordCreationServicePipelineSeamTests
{
    private EvaluationRig _eval = null!;
    private readonly TaskClaims _tasks = new();
    private readonly ListLogger<EvaluateActionJobHandler> _evaluationLog = new();
    private Guid _evaluatedRight;
    private string _evaluatedCode = "";

    /// <summary>A right and an Action type of no date of the right whose plan is Tasks only, two or more, with the candidate and the evaluation reading one table.</summary>
    private async Task TheActionCanBeEvaluated()
    {
        TheActionCanBeRecorded();
        _eval = await EvaluationRig.CreateAsync();
        var (fixture, trigger) = await _eval.FindAsync(plan => plan.Intents.Count > 1 && plan.Intents.All(i => i.Kind == IntentKind.CreateTask),
                code => IpCreatingActionBaseDate.RightDateColumnOf(code) is null)
            ?? throw new InvalidOperationException("The release plans no Action of Tasks only.");
        _evaluatedRight = RulesFactTestSupport.RightIdOf(fixture);
        _evaluatedCode = trigger;
        _candidates.Rights[_evaluatedRight] = new Entity("sprk_ipright", _evaluatedRight) { ["statecode"] = new OptionSetValue(0), ["modifiedon"] = ConfirmedAt.UtcDateTime.AddDays(-3) };

        _world.WithRecord("sprk_ipright", _evaluatedRight, Directory.ChildBu, isSecure: false, owningTeam: Directory.ChildTeam, extra: new()
        {
            ["sprk_familyid"] = new EntityReference("sprk_ipfamily", CandidateFamily),
            ["sprk_regardingipfamily"] = new EntityReference("sprk_ipfamily", CandidateFamily),
        });
        _stamps.Row("sprk_ipright", _evaluatedRight, [("sprk_familyid", "sprk_ipfamily", CandidateFamily), ("sprk_regardingipfamily", "sprk_ipfamily", CandidateFamily)]);

        _eval.Rows.Identity = CandidateWorld.App;
        _eval.Rows.Mock.Setup(e => e.GetColumnMetadataAsync("sprk_event", It.IsAny<CancellationToken>()))
            .Returns((string table, CancellationToken ct) => _candidates.Mock.Object.GetColumnMetadataAsync(table, ct));
        _eval.Rows.Mock.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => ReadsCandidates(q)), It.IsAny<CancellationToken>()))
            .Returns((QueryExpression query, CancellationToken ct) => _candidates.Mock.Object.RetrieveMultipleAsync(query, ct));
    }

    private static bool ReadsCandidates(QueryExpression query) => query.EntityName == "sprk_event" && query.ColumnSet.Columns.Contains("sprk_candidatepayload");

    private DocketCandidate AWaitingCandidate(DateOnly? officeDate = null) =>
        _candidates.Seed(Cand.Candidate(Cand.Signal(right: _evaluatedRight, code: _evaluatedCode, officeDate: officeDate ?? new DateOnly(2026, 12, 9))));

    /// <summary>The Action the recorder created, as the evaluation reads it. <paramref name="change"/> is what happened to it since.</summary>
    private Entity TheEvaluatedAction(Guid candidate, Action<Entity>? change = null, int entry = 1)
    {
        var (_, id, fields) = _creates.Single(c => c.Id == ActionIdOf(candidate, entry));
        var row = CandidateWorld.RowOf(id, fields.Where(f => !f.Key.StartsWith("ownerid", StringComparison.Ordinal)).ToDictionary());
        row["sprk_basedate"] = DateTime.ParseExact(row.GetAttributeValue<string>("sprk_basedate"), "yyyy-MM-dd", CultureInfo.InvariantCulture);
        change?.Invoke(row);
        _eval.Rows.Rows[id] = row;
        _eval.Rows.Versions[id] = 1;
        return row;
    }

    /// <summary>The candidates' register is in the other table of this test: the evaluation's own recorder, with that register.</summary>
    private sealed class WithTheRegister(CandidateWorld candidates, EvaluationRig rig)
        : RunRecorder(rig.Rows.Service, rig.Owners.Object, rig.Time, NullLogger<RunRecorder>.Instance)
    {
        internal override Task<bool> ChangeCandidateAsync(Guid candidateId, Func<RunCandidate, RunCandidate> change, CancellationToken ct) =>
            candidates.Register.ChangeCandidateAsync(candidateId, change, ct);
    }

    /// <summary>One delivery of <paramref name="job"/> to the real evaluate job and the real plan executor.</summary>
    private Task<JobOutcome> Evaluate(JobContract job)
    {
        var services = new ServiceCollection()
            .AddSingleton(_eval.Rows.Service)
            .AddSingleton<RenewalInputsReader>(new RenewalInputsDouble(_eval.Rows.Service))
            .AddSingleton<RunRecorder>(new WithTheRegister(_candidates, _eval))
            .AddSingleton(_eval.Store.Store)
            .AddSingleton(_eval.Facts)
            .AddSingleton<IPlanExecutor>(RenewalGuards.Executor(new OutcomeHandlerRegistry([new CreateTaskHandler()]), _tasks))
            .BuildServiceProvider();
        return _eval.Handler(services, _evaluationLog).ProcessAsync(job, CancellationToken.None);
    }

    [Fact(DisplayName = "500b must-fire, the whole way: a person confirms a candidate, its Action is recorded and evaluated, and every Task of its plan is there once, also after a second delivery")]
    public async Task Confirm_ToTasks()
    {
        await TheActionCanBeEvaluated();
        var candidate = AWaitingCandidate();

        (await Confirm(candidate.Id)).Outcome.Should().Be(DispositionOutcome.Applied);
        TheEvaluatedAction(candidate.Id);
        var job = _evaluations.Should().ContainSingle().Subject;
        var outcome = await Evaluate(job);

        outcome.Status.Should().Be(JobStatus.Completed, outcome.ErrorMessage);
        _tasks.Rows.Should().HaveCountGreaterThan(1);
        _tasks.Rows.Values.Should().OnlyContain(t => t.Create.SourceActionId == ActionIdOf(candidate.Id) && t.Create.EngineRightId == _evaluatedRight);

        var made = _tasks.Creates;
        (await Evaluate(job)).Status.Should().Be(JobStatus.Completed);
        _tasks.Creates.Should().Be(made);
    }

    [Fact(DisplayName = "500b must-fire, the whole way: an Action that was deleted and recorded again is evaluated like the first one")]
    public async Task ASecondEntry_ToTasks()
    {
        await TheActionCanBeEvaluated();
        var candidate = AWaitingCandidate();
        _submitFaults.Enqueue(new TimeoutException("down"));
        (await Confirm(candidate.Id)).Outcome.Should().Be(DispositionOutcome.Unavailable);
        await DeleteTheAction(ActionIdOf(candidate.Id));
        (await Confirm(candidate.Id)).Outcome.Should().Be(DispositionOutcome.Conflict);

        (await ConfirmNow(candidate.Id)).ActionEventId.Should().Be(ActionIdOf(candidate.Id, 2));
        TheEvaluatedAction(candidate.Id, entry: 2);
        var outcome = await Evaluate(_evaluations.Should().ContainSingle().Subject);

        outcome.Status.Should().Be(JobStatus.Completed, outcome.ErrorMessage);
        _tasks.Rows.Should().HaveCountGreaterThan(1);
        _tasks.Rows.Values.Should().OnlyContain(t => t.Create.SourceActionId == ActionIdOf(candidate.Id, 2));
    }

    // ── Whose Action it is ───────────────────────────────────────────────────

    /// <summary>A confirmed candidate, its recorded Action changed by <paramref name="change"/>, and the evaluation the recorder enqueued.</summary>
    private async Task<(DocketCandidate Candidate, Entity Action, JobContract Job)> AConfirmedCandidatesAction(Action<Entity>? change = null)
    {
        await TheActionCanBeEvaluated();
        var candidate = AWaitingCandidate();
        (await Confirm(candidate.Id)).Outcome.Should().Be(DispositionOutcome.Applied);
        var action = TheEvaluatedAction(candidate.Id, change);
        _candidates.Mock.Invocations.Clear();
        return ((await StoredCandidate(candidate.Id))!, action, _evaluations.Single());
    }

    private JobContract EvaluationOf(Guid action, Guid right) => EvaluationRig.Job(new EvaluateActionPayload(action, right));

    private void NothingIsPlanned() => _tasks.Creates.Should().Be(0);

    /// <summary>The reads of a candidate's payload, and of the metadata that says it is field-secured, since the Action was confirmed.</summary>
    private int CandidateReads() => _eval.Rows.Mock.Invocations.Count(i => i.Method.Name == "GetColumnMetadataAsync"
        || (i.Method.Name == "RetrieveMultipleAsync" && ReadsCandidates((QueryExpression)i.Arguments[0])));

    [Theory(DisplayName = "500b must-fire: an Action this application created that misses one part of the proof is checked as IP's, as before; no candidate is read")]
    [InlineData("another id")]
    [InlineData("another origin")]
    [InlineData("on a person's behalf")]
    [InlineData("no claim")]
    [InlineData("the claim in capitals")]
    [InlineData("the claim with dashes")]
    [InlineData("a longer claim")]
    [InlineData("an empty candidate")]
    [InlineData("another prefix")]
    public async Task AMissingProof_IsCheckedAsIps(string missing)
    {
        var (candidate, action, job) = await AConfirmedCandidatesAction();
        var claim = $"cand-action:{candidate.Id:N}";
        switch (missing)
        {
            case "another id":
                var copy = new Entity("sprk_event", Guid.NewGuid());
                foreach (var (column, value) in action.Attributes)
                    copy[column] = value;
                _eval.Rows.Rows[copy.Id] = copy;
                job = EvaluationOf(copy.Id, _evaluatedRight);
                break;
            case "another origin": action["sprk_source"] = new OptionSetValue(2); break;
            case "on a person's behalf": action["createdonbehalfby"] = new EntityReference("systemuser", Cand.Person); break;
            case "no claim": action.Attributes.Remove("sprk_intentkey"); break;
            case "the claim in capitals": action["sprk_intentkey"] = $"cand-action:{candidate.Id.ToString("N").ToUpperInvariant()}"; break;
            case "the claim with dashes": action["sprk_intentkey"] = $"cand-action:{candidate.Id:D}"; break;
            case "a longer claim": action["sprk_intentkey"] = claim + " "; break;
            case "an empty candidate": action["sprk_intentkey"] = $"cand-action:{Guid.Empty:N}"; break;
            case "another prefix": action["sprk_intentkey"] = $"cand:{candidate.Id:N}"; break;
        }

        var outcome = await Evaluate(job);

        (outcome.Status, outcome.ErrorMessage).Should().Be((JobStatus.Poisoned, EvaluateActionJobHandler.BaseDateMismatchCode));
        CandidateReads().Should().Be(0);
        NothingIsPlanned();
    }

    [Fact(DisplayName = "500b: an Action a person created with a candidate's claim is a person's Action, as before; no candidate is read")]
    public async Task APersonsAction_WithACandidatesClaim_IsAPersons()
    {
        var (_, action, job) = await AConfirmedCandidatesAction(row => row["createdby"] = new EntityReference("systemuser", Cand.Person));

        (await Evaluate(job)).Status.Should().Be(JobStatus.Completed);

        CandidateReads().Should().Be(0);
        CandidateActionCheck.CandidateOf(action, EvaluateActionJobHandler.ClaimsEngineReadColumns, CandidateWorld.App).Should().BeNull();
    }

    [Theory(DisplayName = "500b must-fire: a column of the proof that the caller did not read proves nothing: the Action is checked as IP's and no candidate is read")]
    [InlineData("createdby")]
    [InlineData("createdonbehalfby")]
    [InlineData("sprk_source")]
    [InlineData("sprk_intentkey")]
    [InlineData("every one")]
    public async Task AColumnThatWasNotRead_ProvesNothing(string column)
    {
        var (_, action, _) = await AConfirmedCandidatesAction();
        string[] columns = ["createdby", "createdonbehalfby", "sprk_source", "sprk_intentkey"];
        IReadOnlyCollection<string>? selected = column == "every one" ? null : [.. columns.Where(c => c != column)];

        (await CheckTheAction(action, columns)).Should().Be(IpBaseDateResult.NotIpAction, "with every column it is the candidate's");
        _eval.Rows.Mock.Invocations.Clear();

        (await CheckTheAction(action, selected)).Should().Be(IpBaseDateResult.Mismatch);
        CandidateReads().Should().Be(0);
    }

    private Task<IpBaseDateResult> CheckTheAction(Entity? row, IReadOnlyCollection<string>? columns, bool withReader = true, string? code = null) =>
        IpActionEntry.CheckBaseDateAsync(_eval.Rows.Service, _evaluations[0].Payload!.RootElement.GetProperty("actionEventId").GetGuid(), row, code ?? _evaluatedCode,
            _evaluatedRight, new NodaTime.LocalDate(2026, 12, 9), CancellationToken.None, columns, withReader ? CandidateActionCheck.ReaderOver(_eval.Rows.Service, NullLogger.Instance) : null);

    [Fact(DisplayName = "500b must-fire: a caller that hands over no reader of candidates gets a mismatch for a candidate's Action that is as confirmed, and reads no candidate")]
    public async Task WithoutAReader_ACandidatesActionIsRefused()
    {
        await AConfirmedCandidatesAction();

        (await CheckTheAction(null, null)).Should().Be(IpBaseDateResult.NotIpAction, "the check reads the row and every column of the proof itself");
        _eval.Rows.Mock.Invocations.Clear();

        (await CheckTheAction(null, null, withReader: false)).Should().Be(IpBaseDateResult.Mismatch);
        CandidateReads().Should().Be(0);
    }

    // ── What it is compared with ─────────────────────────────────────────────

    [Fact(DisplayName = "500b: a candidate's Action costs its evaluation one metadata read and one query more; the right is not read for the check")]
    public async Task TheComparison_IsOneQuery()
    {
        var (_, _, job) = await AConfirmedCandidatesAction();

        (await Evaluate(job)).Status.Should().Be(JobStatus.Completed);

        CandidateReads().Should().Be(2);
        _eval.Rows.Mock.Invocations.Should().NotContain(i => i.Method.Name == "RetrieveAsync" && Equals(i.Arguments[0], IpCreatingActionColumns.RightTable)
            && ((string[])i.Arguments[2]).Contains(IpCreatingActionColumns.RightFilingType));
    }

    private void IsRefused(JobOutcome outcome, Guid action, string reason, Guid? right = null)
    {
        (outcome.Status, outcome.ErrorMessage).Should().Be((JobStatus.Poisoned, EvaluateActionJobHandler.CandidateMismatchCode));
        var state = _eval.StoredState(EvaluationRig.RunId(new EvaluateActionPayload(action, right ?? _evaluatedRight)));
        state.ErrorCode.Should().Be(EvaluateActionJobHandler.CandidateMismatchCode);
        var item = state.Diagnostics.Should().ContainSingle().Subject;
        (item.Kind, item.Severity, item.Code).Should().Be((RunDiagnostics.CandidateActionChangedKind, RunDiagnosticSeverity.Review, reason));
        item.RowIds.Should().Equal(action);
        NothingIsPlanned();
    }

    [Fact(DisplayName = "500b must-fire: an Action moved to another right is refused for both rights and plans nothing for either; moved back, every Task is there once")]
    public async Task AMovedAction_IsRefused_UntilItIsMovedBack()
    {
        var (_, action, job) = await AConfirmedCandidatesAction(row => row["sprk_regardingipright"] = new EntityReference("sprk_ipright", Cand.OtherRight));

        (await Evaluate(job)).ErrorMessage.Should().Be(EvaluateActionJobHandler.RightMismatchCode, "the job names the right it was confirmed for");
        IsRefused(await Evaluate(EvaluationOf(action.Id, Cand.OtherRight)), action.Id, EvaluateActionJobHandler.CandidateMovedReason, Cand.OtherRight);

        action["sprk_regardingipright"] = new EntityReference("sprk_ipright", _evaluatedRight);
        (await Evaluate(job)).Status.Should().Be(JobStatus.Completed);
        (await Evaluate(job)).Status.Should().Be(JobStatus.Completed);
        _tasks.Creates.Should().Be(_tasks.Rows.Count).And.BeGreaterThan(1);
        _tasks.Rows.Values.Should().OnlyContain(t => t.Create.EngineRightId == _evaluatedRight);
    }

    [Theory(DisplayName = "500b must-fire: an evaluation that refuses a changed Action puts it on the administrators' list at once, under the right it was confirmed for")]
    [InlineData(true, EvaluateActionJobHandler.CandidateMovedReason)]
    [InlineData(false, EvaluateActionJobHandler.CandidateNotAsConfirmedReason)]
    public async Task ARefusedEvaluation_IsOnTheListAtOnce(bool moved, string reason)
    {
        var (candidate, action, job) = await AConfirmedCandidatesAction(row =>
        {
            if (moved)
                row["sprk_regardingipright"] = new EntityReference("sprk_ipright", Cand.OtherRight);
            else
                row["sprk_basedate"] = new DateTime(2026, 12, 10);
        });
        await _candidates.RegisterAsync(candidate.Id, candidate.RightId, open: false);

        await Evaluate(moved ? EvaluationOf(action.Id, Cand.OtherRight) : job);

        (await _candidates.Store().CasesAsync(default)).Cases.Should().Equal(new CandidateCase(candidate.Id, "actionNotAsConfirmed", reason, _evaluatedRight));
    }

    [Fact(DisplayName = "500b must-fire: when the change cannot be recorded for the list, the evaluation is tried again, and then it is on the list and refused for good")]
    public async Task AChangeThatIsNotRecorded_IsTriedAgain()
    {
        var (candidate, action, job) = await AConfirmedCandidatesAction(row => row["sprk_basedate"] = new DateTime(2026, 12, 10));
        await _candidates.RegisterAsync(candidate.Id, candidate.RightId, open: false);
        _candidates.UnwritableEntries.Add(candidate.Id);

        var first = await Evaluate(job);
        (first.Status, first.ErrorMessage).Should().Be((JobStatus.Failed, EvaluateActionJobHandler.CandidateUnavailableCode));
        NothingIsPlanned();

        _candidates.UnwritableEntries.Clear();
        IsRefused(await Evaluate(job), action.Id, EvaluateActionJobHandler.CandidateNotAsConfirmedReason);
        _candidates.EntryOf(candidate.Id)!.ActionMismatch.Should().Be(EvaluateActionJobHandler.CandidateNotAsConfirmedReason);
    }

    [Theory(DisplayName = "500b must-fire: an Action whose type or date is not the confirmed one is refused; put back, it is evaluated")]
    [InlineData("the type")]
    [InlineData("the date")]
    public async Task AnEditedAction_IsRefused_UntilItIsPutBack(string edited)
    {
        var (_, action, job) = await AConfirmedCandidatesAction();
        var column = edited == "the type" ? "sprk_eventtypecode" : "sprk_basedate";
        var confirmed = action[column];
        action[column] = edited == "the type" ? "US.PAT.OA.FINAL.MAILED" : new DateTime(2026, 12, 10);

        IsRefused(await Evaluate(job), action.Id, EvaluateActionJobHandler.CandidateNotAsConfirmedReason);

        action[column] = confirmed;
        (await Evaluate(job)).Status.Should().Be(JobStatus.Completed);
        _tasks.Creates.Should().Be(_tasks.Rows.Count).And.BeGreaterThan(1);
    }

    [Theory(DisplayName = "500b must-fire: a candidate's Action of a type whose date is the right's own is refused, also when the candidate says the same; no candidate is read")]
    [InlineData(IpCreatingActionBaseDate.FilingCode)]
    [InlineData(IpCreatingActionBaseDate.NationalPhaseEntryCode)]
    public async Task ATypeOfTheRightsOwnDate_IsRefused(string code)
    {
        var (candidate, action, job) = await AConfirmedCandidatesAction(row => row["sprk_eventtypecode"] = code);
        Restate(candidate, c => c with { Resolution = c.Resolution with { ActionTypeCode = code } });

        IsRefused(await Evaluate(job), action.Id, EvaluateActionJobHandler.CandidateNotAsConfirmedReason);

        CandidateReads().Should().Be(0);
        (await CheckTheAction(null, null, withReader: false, code)).Check.Should().Be(IpBaseDateCheck.Mismatch);
    }

    /// <summary>Stores <paramref name="change"/> of the candidate as the store would, then lets <paramref name="row"/> alter the row.</summary>
    private void Restate(DocketCandidate candidate, Func<DocketCandidate, DocketCandidate> change, Action<Entity>? row = null) => _candidates.Seed(change(candidate), row);

    [Theory(DisplayName = "500b must-fire: an Action whose candidate is not a person's confirmation of it is refused")]
    [InlineData("gone")]
    [InlineData("waiting")]
    [InlineData("dismissed")]
    [InlineData("confirmed by nobody")]
    [InlineData("another Action")]
    [InlineData("the copy says confirmed, the payload waiting")]
    [InlineData("not this application's row")]
    [InlineData("not its seal")]
    public async Task ACandidateThatDoesNotConfirmIt_IsAMismatch(string how)
    {
        var (candidate, action, job) = await AConfirmedCandidatesAction();
        DocketCandidate Waiting(DocketCandidate c) => c with { State = CandidateState.Pending, ActionEventId = null, DispositionedBy = null, DispositionedAt = null };
        switch (how)
        {
            case "gone": _candidates.Remove(candidate.Id); break;
            case "waiting": Restate(candidate, Waiting); break;
            case "dismissed": Restate(candidate, c => c with { State = CandidateState.Dismissed, ActionEventId = null }); break;
            case "confirmed by nobody": Restate(candidate, c => c with { ActionEventId = null, DispositionedBy = null }); break;
            case "another Action": Restate(candidate, c => c with { ActionEventId = Guid.NewGuid() }); break;
            case "the copy says confirmed, the payload waiting":
                Restate(candidate, Waiting, row => row["sprk_confirmationstate"] = new OptionSetValue((int)CandidateState.Confirmed));
                break;
            case "not this application's row": _candidates.Change(candidate.Id, row => row["createdby"] = new EntityReference("systemuser", Cand.Person)); break;
            case "not its seal": _candidates.Change(candidate.Id, row => row["sprk_engineseal"] = "v1:sha256:" + new string('0', 64)); break;
        }

        IsRefused(await Evaluate(job), action.Id, EvaluateActionJobHandler.CandidateNotAsConfirmedReason);
    }

    [Theory(DisplayName = "500b must-fire: the payload alone says that a candidate was confirmed: another state in its column is logged and the evaluation goes on")]
    [InlineData((int)CandidateState.Pending)]
    [InlineData((int)CandidateState.Dismissed)]
    [InlineData(null)]
    public async Task AStateColumnThatDiffers_IsLoggedOnly(int? copy)
    {
        var (candidate, _, job) = await AConfirmedCandidatesAction();
        _candidates.Change(candidate.Id, row => row["sprk_confirmationstate"] = copy is { } state ? new OptionSetValue(state) : null);

        (await Evaluate(job)).Status.Should().Be(JobStatus.Completed);

        _tasks.Creates.Should().BeGreaterThan(1);
        _evaluationLog.Entries.Should().ContainSingle(e => e.Message.Contains("the payload counts") && e.Message.Contains(candidate.Id.ToString()));
    }

    [Fact(DisplayName = "500b must-fire: a corrected candidate's Action is compared with the corrected type and date")]
    public async Task ACorrectedCandidatesAction_IsEvaluated()
    {
        await TheActionCanBeEvaluated();
        var candidate = _candidates.Seed(Cand.Candidate(Cand.Signal(right: _evaluatedRight, officeDate: new DateOnly(2026, 12, 1))));
        (await CandidateDispositionsOver(Recorder()).CorrectAsync(candidate.Id, 1, new CandidateCorrectionRequest(_evaluatedCode, new DateOnly(2026, 12, 9), null),
            Cand.User(), Cand.Person, "corr", CancellationToken.None)).Outcome.Should().Be(DispositionOutcome.Applied);
        TheEvaluatedAction(candidate.Id);

        (await Evaluate(_evaluations.Single())).Status.Should().Be(JobStatus.Completed);
        _tasks.Creates.Should().BeGreaterThan(1);
    }

    [Fact(DisplayName = "500b must-fire: an evaluation that runs before the Action's id is kept on its candidate goes on; the resumer's second one makes no Task again")]
    public async Task TheRunBetweenTheRecordersTwoWrites_GoesOn()
    {
        await TheActionCanBeEvaluated();
        var candidate = AWaitingCandidate();
        _candidates.BeforeUpdate = () => _candidates.BeforeUpdate = () => _candidates.BeforeUpdate = () => throw new TimeoutException("down");
        (await Confirm(candidate.Id)).Outcome.Should().NotBe(DispositionOutcome.Applied);
        _candidates.BeforeUpdate = null;
        (await StoredCandidate(candidate.Id))!.ActionEventId.Should().BeNull();
        TheEvaluatedAction(candidate.Id);

        (await Evaluate(_evaluations.Single())).Status.Should().Be(JobStatus.Completed);
        var made = _tasks.Creates;
        made.Should().BeGreaterThan(1);

        _clock.Advance(TimeSpan.FromHours(1));
        (await Resume()).Finished.Should().Be(1);
        (await Evaluate(_evaluations[^1])).Status.Should().Be(JobStatus.Completed);
        _tasks.Creates.Should().Be(made);
    }

    [Theory(DisplayName = "500b must-fire: while the candidate cannot be read, the evaluation is retried and says so; read again, it goes on")]
    [InlineData("the row")]
    [InlineData("the metadata")]
    [InlineData("a column is not secured")]
    [InlineData("no payload came with it")]
    public async Task AnUnreadableCandidate_IsRetried(string down)
    {
        var (candidate, action, job) = await AConfirmedCandidatesAction();
        var payload = _candidates.Rows.Single(r => r.Id == candidate.Id)["sprk_candidatepayload"];
        switch (down)
        {
            case "the row": _candidates.BeforeEventRead = () => throw new TimeoutException("down"); break;
            case "the metadata": _candidates.Metadata = () => throw new TimeoutException("down"); break;
            case "a column is not secured": _candidates.Metadata = () => CandidateWorld.Column(false); break;
            case "no payload came with it": _candidates.Change(candidate.Id, row => row.Attributes.Remove("sprk_candidatepayload")); break;
        }

        var outcome = await Evaluate(job);

        (outcome.Status, outcome.ErrorMessage).Should().Be((JobStatus.Failed, EvaluateActionJobHandler.CandidateUnavailableCode));
        var state = _eval.StoredState(EvaluationRig.RunId(new EvaluateActionPayload(action.Id, _evaluatedRight)));
        (state.ErrorCode, state.Diagnostics).Should().Be((EvaluateActionJobHandler.CandidateUnavailableCode, null));
        NothingIsPlanned();

        _candidates.BeforeEventRead = null;
        _candidates.Metadata = () => CandidateWorld.Column(true);
        _candidates.Change(candidate.Id, row => row["sprk_candidatepayload"] = payload);
        (await Evaluate(job)).Status.Should().Be(JobStatus.Completed);
        _tasks.Creates.Should().Be(_tasks.Rows.Count).And.BeGreaterThan(1);
    }

    [Fact(DisplayName = "500b: the candidate codes are distinct and fit sprk_errorcode (50); each reason has its own words")]
    public void TheCandidateCodes_FitTheColumn()
    {
        EvaluateActionJobHandler.CandidateCodes.Should().OnlyContain(c => c.Length <= 50 && c.StartsWith("rules.evaluate.", StringComparison.Ordinal)).And.OnlyHaveUniqueItems();
        EvaluateActionJobHandler.CandidateMismatchText(EvaluateActionJobHandler.CandidateMovedReason).Should().Contain("Move the Action back").And.NotContain("Delete");
        EvaluateActionJobHandler.CandidateMismatchText(EvaluateActionJobHandler.CandidateNotAsConfirmedReason).Should().Contain("Delete the Action").And.Contain("record it by hand");
        EvaluateActionJobHandler.CandidateMismatchText(null).Should().Be(EvaluateActionJobHandler.CandidateNotAsConfirmedText);
    }

    // ── Dates that are entered on the right ──────────────────────────────────

    [Fact(DisplayName = "500b must-fire: a stored confirmation of a type whose date is the right's own records no Action and waits for a person again")]
    public async Task TheRecorder_RefusesATypeOfTheRightsOwnDate()
    {
        TheActionCanBeRecorded();
        var candidate = _candidates.Seed(Cand.Candidate(Cand.Signal(code: IpCreatingActionBaseDate.FilingCode)) with
        {
            State = CandidateState.Confirmed,
            DispositionedBy = Cand.Person,
            DispositionedAt = ConfirmedAt,
        });
        _clock.Advance(TimeSpan.FromHours(2));

        (await Resume()).Should().Be(new CandidateResumeRun(1, 0, 1, 0, false), "it waits for a person, so it is not overdue");

        _creates.Should().BeEmpty();
        _evaluations.Should().BeEmpty();
        (await StoredCandidate(candidate.Id))!.State.Should().Be(CandidateState.Pending);
    }

    // ── Confirmations that stay without an Action ────────────────────────────

    [Fact(DisplayName = "500b must-fire: a confirmation without an Action after the resumer's normal time is counted in every run, the stopped one too, until it is finished")]
    public async Task AnOverdueConfirmation_IsCounted()
    {
        TheActionCanBeRecorded();
        var candidate = _candidates.Seed(Confirmed());
        var right = _candidates.Rights[Cand.Right];
        _candidates.Rights.Clear();

        _clock.SetUtcNow(ConfirmedAt + CandidateResumer.NormalTime - TimeSpan.FromSeconds(1));
        (await Resume()).Should().Be(new CandidateResumeRun(1, 0, 1, 0, false, Overdue: 0));

        _clock.SetUtcNow(ConfirmedAt + CandidateResumer.NormalTime);
        (await Resume()).Should().Be(new CandidateResumeRun(1, 0, 0, 0, false, Overdue: 1));
        (await Resume()).Overdue.Should().Be(1);

        _candidates.Rights[Cand.Right] = right;
        (await ConfirmNow(candidate.Id)).Outcome.Should().Be(DispositionOutcome.Applied);
        (await Resume()).Should().Be(new CandidateResumeRun(0, 0, 0, 0, false, Overdue: 0));
    }

    [Fact(DisplayName = "500b: a try that finishes an old confirmation leaves nothing overdue; one that fails does not")]
    public async Task AnOldConfirmation_IsOverdueOnlyWhileItIsNotFinished()
    {
        TheActionCanBeRecorded();
        _candidates.Seed(Confirmed());
        _clock.Advance(TimeSpan.FromHours(2));
        _candidates.Lease.Fails = true;

        (await Resume()).Should().Be(new CandidateResumeRun(1, 0, 0, 1, false, Overdue: 1));

        _candidates.Lease.Fails = false;
        (await Resume()).Should().Be(new CandidateResumeRun(1, 1, 0, 0, false, Overdue: 0));
    }

    /// <summary>The engine's creates: one row per claim key.</summary>
    private sealed class TaskClaims : IEngineEventCreator
    {
        private int _creates;

        public ConcurrentDictionary<string, (Guid Id, Guid Run, EngineEventCreate Create)> Rows { get; } = new();

        public int Creates => _creates;

        /// <summary>Runs before each create.</summary>
        public Action? BeforeCreate { get; set; }

        public Task<EngineEventCreateResult> CreateAsync(EngineRunRoute route, EngineEventCreate create, string? correlationId, CancellationToken ct)
        {
            BeforeCreate?.Invoke();
            var id = Guid.NewGuid();
            if (!Rows.TryAdd(create.IntentKey, (id, route.RunId, create)))
                return Task.FromResult(new EngineEventCreateResult(EngineEventCreateOutcome.ClaimHeld, Rows[create.IntentKey].Id));
            Interlocked.Increment(ref _creates);
            return Task.FromResult(new EngineEventCreateResult(EngineEventCreateOutcome.Created, id));
        }

        public Task<EngineClaimHolder?> FindClaimAsync(string intentKey, CancellationToken ct) => Task.FromResult(
            Rows.TryGetValue(intentKey, out var row) ? new EngineClaimHolder(row.Id, row.Run.ToString("D"), null) { Verified = true, Resumable = true } : null);

        public Task<bool> ReleaseClaimAsync(EngineRunRoute route, Guid eventId, string intentKey, CancellationToken ct) =>
            Task.FromResult(Rows.TryGetValue(intentKey, out var row) && row.Id == eventId && row.Run == route.RunId && Rows.TryRemove(intentKey, out _));
    }
}
