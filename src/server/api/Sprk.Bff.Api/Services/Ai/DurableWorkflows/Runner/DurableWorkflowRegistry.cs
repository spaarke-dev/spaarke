using Sprk.Bff.Api.Services.Ai.PublicContracts;

namespace Sprk.Bff.Api.Services.Ai.DurableWorkflows.Runner;

/// <summary>
/// The workflows the BFF runner runs, by <see cref="DurableWorkflowDefinition.Key"/>: every registered <see cref="IDurableWorkflow"/> whose
/// host is <see cref="WorkflowHost.BffRunner"/>; another host's workflow is not one of them. Pattern: <c>IntakeHarnessRegistry</c>.
/// </summary>
/// <remarks>
/// Construction fails for a key that is not a plain token, for two workflows with one key (any letter case), and for a workflow that declares a
/// text or a record id argument: a run reads its arguments from its run record, which keeps only the length of a text, and a run covers its
/// documents and no other record.
/// <para>§11: <i>Existing</i> - <c>IntakeHarnessRegistry</c> and <c>ICodedWorkflow</c>'s lookup hold other types. <i>Extension</i> - neither
/// knows an <see cref="IDurableWorkflow"/>. <i>Cost of doing nothing</i> - a run row's harness key names no code.</para>
/// </remarks>
public sealed class DurableWorkflowRegistry
{
    private readonly Dictionary<string, IDurableWorkflow> _workflows = new(StringComparer.OrdinalIgnoreCase);

    public DurableWorkflowRegistry(IEnumerable<IDurableWorkflow> workflows)
    {
        ArgumentNullException.ThrowIfNull(workflows);
        foreach (var workflow in workflows.Where(w => w.Definition.Host == WorkflowHost.BffRunner))
        {
            var definition = workflow.Definition;
            if (!RunArgumentNames.IsWellFormed(definition.Key))
            {
                throw new InvalidOperationException($"{workflow.GetType().Name}: a workflow key is a letter, then letters, digits, '_', '.' or '-', at most 64 characters.");
            }

            if (definition.Arguments.Arguments.FirstOrDefault(a => a.Type is RunArgumentType.Text or RunArgumentType.RecordId) is { } argument)
            {
                throw new InvalidOperationException(
                    $"{workflow.GetType().Name}: the argument '{argument.Name}' is declared as {argument.Type}; a workflow of the BFF runner takes tokens, whole numbers, booleans and dates.");
            }

            if (!_workflows.TryAdd(definition.Key, workflow))
            {
                throw new InvalidOperationException(
                    $"Duplicate workflow key '{definition.Key}': {_workflows[definition.Key].GetType().Name} and {workflow.GetType().Name}.");
            }
        }
    }

    /// <summary>The workflow whose runs carry <paramref name="harnessKey"/> (<see cref="DurableRunIds.HarnessKeyFor"/>, exactly); null when there is none.</summary>
    public IDurableWorkflow? Find(string? harnessKey) =>
        DurableRunIds.IsWorkflowHarnessKey(harnessKey)
        && _workflows.TryGetValue(harnessKey![DurableRunIds.WorkflowHarnessKeyPrefix.Length..], out var workflow)
        && DurableRunIds.HarnessKeyFor(workflow.Definition.Key) == harnessKey
            ? workflow
            : null;
}
