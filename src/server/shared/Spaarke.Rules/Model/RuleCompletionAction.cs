namespace Spaarke.Rules.Model;

/// <summary>
/// An Action that closes members of a closure group (schema $defs/closingAction). Extended with earliestOpen is the "extension
/// filed" step: the current tier closes as Extended and the next tier becomes the working date (FR-05).
/// </summary>
public sealed record RuleClosingAction
{
    public required string ActionTypeCode { get; init; }

    /// <summary>Completed, NotApplicable or Extended (validator rule). Completed and Extended take the Action's base date as the completion date.</summary>
    public required ContentCompletionOutcome CloseOutcome { get; init; }

    public required RuleClosingTarget Target { get; init; }
}

/// <summary>An Action that closes every open member of the whole block, for example abandonment (schema $defs/blockClosingAction).</summary>
public sealed record RuleBlockClosingAction
{
    public required string ActionTypeCode { get; init; }

    /// <summary>Completed or NotApplicable (validator rule).</summary>
    public required ContentCompletionOutcome CloseOutcome { get; init; }
}
