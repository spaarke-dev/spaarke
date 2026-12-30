using FluentAssertions;
using Microsoft.Xrm.Sdk;
using NodaTime;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Deletion;
using Sprk.Bff.Api.Services.Rules.Execution.Intake;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Intake;
using Sprk.Bff.Api.Tests.Services.Rules.Intake.Gate;
using Xunit;
using static Sprk.Bff.Api.Tests.Services.Rules.Execution.Deletion.DeletionDocket;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Deletion;

/// <summary>
/// spaarke-rules-engine-r1 task 405an beside task 500b: runs, marks "deleted by a person" and the register entries of docket candidates share one table, Actions and
/// candidates another. Each reader takes its own kind only.
/// </summary>
public sealed class DeletionBesideCandidatesTests
{
    private readonly DeletionDocket _docket = new DeletionDocket().ThreePeriods();
    private readonly CandidateWorld _world = new();

    [Fact(DisplayName = "405an, 500b: the open register entry of a candidate of the same right is no evaluation of an Action: it does not stop the read of a delete")]
    public async Task AnOpenRegisterEntry_IsNoRunningEvaluation()
    {
        var candidate = Guid.NewGuid();
        await _world.RegisterAsync(candidate, Right);
        var entry = _world.EntryRowOf(candidate);
        entry[RunRecorder.ModifiedOnColumn] = Now.UtcDateTime;
        _docket.Rows[entry.Id] = entry;
        entry.GetAttributeValue<OptionSetValue>(RunRecorder.StatusColumn).Value.Should().Be((int)ProcessingJobStatus.InProgress, "the premise: the entry is open");

        (await _docket.ReadAsync()).State.Should().Be(ActionDeletionReadState.Read);
    }

    [Fact(DisplayName = "405an, 500b: a mark is no register entry: the reads of the register answer none, no case and nothing left out")]
    public async Task AMark_IsNoRegisterEntry()
    {
        var mark = new ActionDeletionMark(First, Right, 1, [], Person, Instant.FromUtc(2026, 12, 26, 9, 0));
        foreach (var request in new[]
                 {
                     RunRecorder.DeletionMarkRequest(mark, ofPeriod: false, Team), RunRecorder.DeletionMarkRequest(mark, ofPeriod: true, Team),
                     RunRecorder.DeletionMarkRequest(mark with { Outcome = OutcomeOf(First, 1) }, ofPeriod: false, Team),
                 })
        {
            await _world.Mock.Object.CreateAsync(request.Target, CancellationToken.None);
        }

        foreach (var row in _world.Entries)
        {
            row[RunRecorder.StatusColumn] = new OptionSetValue((int)ProcessingJobStatus.InProgress);
            row["modifiedby"] = new EntityReference("systemuser", Person);
        }

        _world.Entries.Should().HaveCount(3);
        (await _world.Register.CandidatesToCheckAsync(10, CancellationToken.None)).Should().BeEmpty();
        var (entries, leftOut) = await _world.Register.CandidateCasesAsync(CancellationToken.None);
        entries.Should().BeEmpty();
        leftOut.Should().BeFalse();
    }

    [Fact(DisplayName = "405an, 500b: a docket candidate is no Action to delete: \"can't tell\", and nothing can be prepared from it")]
    public async Task ACandidate_IsNoActionToDelete()
    {
        Entity? row = null;
        var candidate = _world.Seed(Cand.Candidate(), r => row = r);
        row!["createdby"] = new EntityReference("systemuser", App);
        row["versionnumber"] = 1L;
        _docket.Rows[candidate.Id] = row;
        CandidateRow.HasCandidateStamps(row, App).Should().BeTrue("the premise: it is a candidate's own row");

        (await _docket.ReadAsync(candidate.Id)).Should().BeEquivalentTo(ActionDeletionRead.CannotTell(ActionDeletionCodes.RowUnproven));
    }

    [Fact(DisplayName = "405an, 500b: the Action recorded from a confirmed candidate is read and marked as a person's Action: its right, type and date, one mark, no outcome of the engine")]
    public async Task ACandidatesAction_IsReadAsAPersonsAction()
    {
        var candidate = Guid.NewGuid();
        var action = CandidateActionRecorder.ActionIdOf(candidate, 1);
        _docket.Rows[action] = Written(new Entity(EngineEventColumns.Table, action)
        {
            [CreateTaskHandler.TypeCodeColumn] = Cand.Code,
            [EngineEventColumns.BaseDate] = new DateTime(2026, 12, 1),
            [EngineEventColumns.Source] = new OptionSetValue(EngineEventRegardingLock.SystemSourceValue),
            [EngineEventColumns.IntentKey] = CandidateActionRecorder.ClaimOf(candidate),
            [EngineEventRegardingLock.RightColumn] = new EntityReference("sprk_ipright", Right),
            ["versionnumber"] = 7L,
        });
        var task = _docket.AddTask(action, "respond/final");

        var read = await _docket.ReadAsync(action);
        var prepared = await _docket.Deletion().PrepareAsync(read, ActionDeletionChoice.ThisAction, Person, CancellationToken.None);

        (read.State, read.Chosen?.RightId, read.Chosen?.TypeCode, read.Chosen?.BaseDate, read.Chosen?.Outcome)
            .Should().Be((ActionDeletionReadState.Read, Right, Cand.Code, new DateOnly(2026, 12, 1), (ActionDeletionOutcome?)null));
        read.Chosen!.Rows.Select(r => r.Id).Should().Equal(task.Id);
        prepared.Parts.Should().ContainSingle().Which.Requests.Select(r => r.Target.Id).Should().Equal(RunRecorder.DeletedActionMarkIdOf(action));
    }
}
