using System.Text.RegularExpressions;

namespace Spaarke.DurableHost.Trial;

// The whole vocabulary between the host and the BFF. Every string is a token or a code (Tokens.IsToken): no text, name or content can cross.

/// <summary>One step as the host sees it. <paramref name="PerBranch"/>: runs once per branch of the fan-out just before it.</summary>
public sealed record StepDef(string Name, bool PerBranch = false);

/// <summary>BFF to host: run these steps in order.</summary>
public sealed record StartRun(Guid RunId, string Workflow, IReadOnlyList<StepDef> Steps, int MaxParallel = 5, int StepTimeoutSeconds = 600, int MaxAttempts = 1, int MaxSends = 20);

/// <summary>Host to BFF: run one step. <paramref name="NotCompleted"/> is set on the step after a per-branch step (the join).</summary>
public sealed record StepMessage(Guid RunId, string Workflow, string Step, string? Branch, int Attempt, IReadOnlyList<NotCompleted>? NotCompleted = null)
{
    /// <summary>The queue's duplicate-detection key: the same dispatch sent twice is one message.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string MessageId => $"{RunId:N}:{Step}:{Branch}:{Attempt}";
}

/// <summary>A branch the run could not complete, and why (a code).</summary>
public sealed record NotCompleted(string Branch, string Code);

public enum SignalKind { StepEnded, WaitEnded, Cancel, Redrive }

public enum OutcomeKind { Completed, Waiting, Held, FanOut, WaitUntil, Declined }

/// <summary>
/// BFF to host: a step ended, a wait ended, or a person cancelled or re-drove the run. A wait's end names its step and attempt as well as the
/// external id: a decision's id may be the run's id, which two steps of one run would share.
/// </summary>
public sealed record Signal(
    SignalKind Kind, string? Step = null, string? Branch = null, int Attempt = 1, OutcomeKind Outcome = OutcomeKind.Completed,
    string? Code = null, string? ExternalId = null, IReadOnlyList<string>? Branches = null, DateTimeOffset? Until = null);

public enum RunStatus { Completed, Held, Cancelled, Declined }

/// <summary>Host to BFF: the run ended, or is held for an administrator. The BFF writes the run record from it.</summary>
public sealed record RunNotice(Guid RunId, RunStatus Status, string? Step, string? Code, int BranchesCompleted, IReadOnlyList<NotCompleted> NotCompleted);

/// <summary>The way out of the host. On Azure: the dedicated BFF queue.</summary>
public interface IBffQueue
{
    Task SendStepAsync(StepMessage message);
    Task SendNoticeAsync(RunNotice notice);
}

public static partial class Tokens
{
    public const int MaxBranches = 1000;

    // Lower case, digits and hyphens or underscores: a step name, a code or a job's id fits; a file name, a person's name or a sentence does not.
    [GeneratedRegex(@"^[a-z0-9][a-z0-9_\-]{0,63}$")]
    private static partial Regex Token();

    public static bool IsToken(string? value) => value is not null && Token().IsMatch(value);

    private static bool IsTokenOrNull(string? value) => value is null || IsToken(value);

    // Step names come from a workflow's code and may have dots ("redline.repair").
    [GeneratedRegex(@"^[a-z0-9][a-z0-9_.\-]{0,63}$")]
    private static partial Regex StepName();

    public static bool IsStep(string? value) => value is not null && StepName().IsMatch(value);

    /// <summary>A branch is a record id and nothing else, so a document's name cannot be used as one.</summary>
    public static bool IsBranch(string? value) => Guid.TryParseExact(value, "D", out var id) && id != Guid.Empty;

    public static bool IsBranchOrNull(string? value) => value is null || IsBranch(value);

    /// <summary>What the host lets into a run's history. Free text is refused here, before the scheduler stores it.</summary>
    public static bool IsClean(Signal s) =>
        (s.Step is null || IsStep(s.Step)) && IsBranchOrNull(s.Branch) && IsTokenOrNull(s.Code) && IsTokenOrNull(s.ExternalId)
        && (s.Branches is null || (s.Branches.Count <= MaxBranches && s.Branches.All(IsBranch) && s.Branches.Distinct(StringComparer.Ordinal).Count() == s.Branches.Count));

    public static bool IsClean(StartRun r) =>
        r.RunId != Guid.Empty && IsToken(r.Workflow) && r.Steps is { Count: > 0 and <= 100 } && r.Steps.All(s => s is not null && IsStep(s.Name))
        && r.Steps.Select(s => s.Name).Distinct(StringComparer.Ordinal).Count() == r.Steps.Count
        && r.MaxParallel is >= 1 and <= 50 && r.StepTimeoutSeconds is >= 1 and <= 86400 && r.MaxAttempts is >= 1 and <= 5 && r.MaxSends is >= 1 and <= 100;
}
