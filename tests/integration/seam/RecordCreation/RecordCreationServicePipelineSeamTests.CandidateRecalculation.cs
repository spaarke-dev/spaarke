using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution.Intake;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Intake;
using Sprk.Bff.Api.Tests.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Tests.Services.Rules.Recalculation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Seam.RecordCreation;

// Task 500b: a recalculation compares the Action of a confirmed docket candidate with its candidate, as the evaluation does.
public sealed partial class RecordCreationServicePipelineSeamTests
{
    /// <summary>A confirmed candidate's Action whose Tasks are there, ready for a recalculation.</summary>
    private async Task<(DocketCandidate Candidate, Entity Action)> AnEvaluatedCandidatesAction()
    {
        var (candidate, action, job) = await AConfirmedCandidatesAction();
        (await Evaluate(job)).Status.Should().Be(JobStatus.Completed);
        ActionPlanEvaluatorTests.Rig.SupportRunSearch(_eval.Rows, []);
        _eval.Rows.Mock.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => AsksForClaims(q)), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression query, CancellationToken _) => new EntityCollection([.. _eval.Rows.Rows.Values.Where(row =>
                query.Criteria.Conditions.Single(c => c.AttributeName == "sprk_eventid").Values.Contains(row.Id)
                && row.GetAttributeValue<string>("sprk_intentkey")?.StartsWith("cand-action:", StringComparison.OrdinalIgnoreCase) == true)]));
        _eval.Rows.Mock.Invocations.Clear();
        return (candidate, action);
    }

    private static bool AsksForClaims(QueryExpression query) =>
        query.EntityName == "sprk_event" && query.Criteria.Conditions.Any(c => c is { AttributeName: "sprk_intentkey", Operator: ConditionOperator.BeginsWith });

    private Task<CandidateReader> Batch(params Guid[] actions) => CandidateActionCheck.ReadAllAsync(_eval.Rows.Service, NullLogger.Instance, actions, CancellationToken.None);

    private async Task<ActionPlanEvaluation> Recalculate(Guid action, CandidateReader? candidates = null)
    {
        var evaluator = new ActionPlanEvaluator(
            _eval.Rows.Service, _eval.Recorder, _eval.Store.Store, _eval.Time, new RenewalInputsDouble(_eval.Rows.Service), NullLogger<ActionPlanEvaluator>.Instance);
        var load = await evaluator.LoadReleaseAsync(CancellationToken.None);
        return await evaluator.EvaluateAsync(action, _eval.Facts, FactCaller.ForBackgroundRun(), load.Index!, CancellationToken.None, candidates);
    }

    [Theory(DisplayName = "500b must-fire: a candidate's Action that is as confirmed is recalculated, read alone or in a batch")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnUnchangedCandidatesAction_IsRecalculated(bool batch)
    {
        var (_, action) = await AnEvaluatedCandidatesAction();

        var evaluated = await Recalculate(action.Id, batch ? await Batch(action.Id) : null);

        (evaluated.Code, evaluated.RightId).Should().Be((null, _evaluatedRight));
        evaluated.Plan!.Intents.Should().HaveCountGreaterThan(1);
    }

    [Theory(DisplayName = "500b must-fire: a candidate's Action that is not as confirmed is not recalculated and gets a final code of its own; put back, it is")]
    [InlineData("the date", false)]
    [InlineData("the date", true)]
    [InlineData("the candidate is gone", false)]
    [InlineData("the candidate is gone", true)]
    [InlineData("the candidate waits", true)]
    public async Task AChangedCandidatesAction_IsNotRecalculated(string how, bool batch)
    {
        var (candidate, action) = await AnEvaluatedCandidatesAction();
        var confirmed = action["sprk_basedate"];
        switch (how)
        {
            case "the date": action["sprk_basedate"] = new DateTime(2026, 12, 10); break;
            case "the candidate is gone": _candidates.Remove(candidate.Id); break;
            default: Restate(candidate, c => c with { State = CandidateState.Pending, ActionEventId = null, DispositionedBy = null, DispositionedAt = null }); break;
        }

        var evaluated = await Recalculate(action.Id, batch ? await Batch(action.Id) : null);

        (evaluated.Plan, evaluated.Code).Should().Be((null, "rules.recalc.candidate_mismatch"));
        ActionEvaluationCodes.Final.Should().Contain(evaluated.Code!, "a recalculation counts it as an error");
        EvaluateActionJobHandler.RightNotToldReasons.Keys.Should().NotContain(evaluated.Code!, "its right is known");
        action["sprk_basedate"] = confirmed;
        Restate(candidate, c => c);
        (await Recalculate(action.Id, batch ? await Batch(action.Id) : null)).Code.Should().BeNull();
    }

    [Theory(DisplayName = "500b must-fire: a candidate that could not be read is a passing code, never a stored one; one the batch did not ask for is not taken for gone")]
    [InlineData("alone")]
    [InlineData("the claims")]
    [InlineData("the candidates")]
    [InlineData("the column is not secured")]
    [InlineData("not in the batch")]
    public async Task ACandidateThatCannotBeRead_IsPassing(string down)
    {
        var (_, action) = await AnEvaluatedCandidatesAction();
        if (down == "the claims")
        {
            _eval.Rows.Mock.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => AsksForClaims(q)), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new TimeoutException("down"));
        }
        else if (down is "alone" or "the candidates")
        {
            _eval.Rows.Mock.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => ReadsCandidates(q)), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new TimeoutException("down"));
        }
        else if (down == "the column is not secured")
        {
            _candidates.Metadata = () => CandidateWorld.Column(false);
        }

        var evaluated = await Recalculate(action.Id, down switch { "alone" => null, "not in the batch" => await Batch(Guid.NewGuid()), _ => await Batch(action.Id) });

        (evaluated.Plan, evaluated.Code).Should().Be((null, "rules.recalc.candidate_unavailable"));
        ActionEvaluationCodes.Final.Should().NotContain(evaluated.Code!);
        ActionEvaluationCodes.All.Should().Contain(evaluated.Code!);
    }

    [Fact(DisplayName = "500b: a batch reads the candidates of its Actions with one query for the claims and one for the candidates; without a candidate's Action it reads none")]
    public async Task ABatch_ReadsOnce()
    {
        var (_, action) = await AnEvaluatedCandidatesAction();

        await Batch(Guid.NewGuid(), Guid.NewGuid());
        CandidateReads().Should().Be(0);

        var batch = await Batch(action.Id, Guid.NewGuid(), action.Id);
        CandidateReads().Should().Be(2, "the metadata and the candidates");
        (await Recalculate(action.Id, batch)).Code.Should().BeNull();
        (await Recalculate(action.Id, batch)).Code.Should().BeNull();
        CandidateReads().Should().Be(2, "the evaluations read none themselves");
    }
}
