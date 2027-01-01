namespace Sprk.Bff.Api.Services.Ai.DurableWorkflows.Runner;

/// <summary>The switches of the workflow runner (ADR-032), by workflow key. A workflow that is not named here is off.</summary>
public sealed class DurableRunnerOptions
{
    public const string SectionName = "DurableRunner";

    /// <summary>The workflows by key (<c>DurableWorkflowDefinition.Key</c>, any letter case).</summary>
    public Dictionary<string, DurableWorkflowSwitch> Workflows { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether <paramref name="workflowKey"/> may run now.</summary>
    public bool IsEnabled(string workflowKey) => Workflows.TryGetValue(workflowKey, out var workflow) && workflow is { Enabled: true };
}

/// <summary>One workflow's switch.</summary>
public sealed class DurableWorkflowSwitch
{
    /// <summary>Whether its runs go on. Read before every step; a run that finds it off is held, not ended. Default off.</summary>
    public bool Enabled { get; set; }
}
