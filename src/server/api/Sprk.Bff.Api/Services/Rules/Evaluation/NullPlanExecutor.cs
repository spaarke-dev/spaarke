namespace Sprk.Bff.Api.Services.Rules.Evaluation;

/// <summary>
/// The executor until task 402 ships (Null Object, ADR-032): it applies nothing and says so, so the run record shows
/// <see cref="PlanExecutionState.NotExecuted"/> and keeps the plan. Registered with <c>TryAdd</c> in <c>RulesModule.Evaluation.cs</c>;
/// the real executor's registration replaces it.
/// </summary>
public sealed class NullPlanExecutor : IPlanExecutor
{
    /// <summary>The code a run records when nothing was executed because no executor is registered.</summary>
    public const string NoExecutorCode = "rules.exec.none";

    /// <inheritdoc />
    public Task<PlanExecutionResult> ExecuteAsync(PlanExecutionRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Task.FromResult(new PlanExecutionResult(PlanExecutionState.NotExecuted, NoExecutorCode));
    }
}
