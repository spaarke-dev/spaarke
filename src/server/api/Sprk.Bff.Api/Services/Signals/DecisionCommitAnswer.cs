using System.Text.RegularExpressions;
using Sprk.Bff.Api.Services.Signals.Actions;

namespace Sprk.Bff.Api.Services.Signals;

/// <summary>
/// What a decision commit tells its caller (#4478): the one place between the commit's full result and any answer, for every exit of
/// <see cref="DecisionCommitService.CommitAsync"/> and for the failure in <see cref="DecisionCommitService.ReadUnfinishedAsync(Microsoft.AspNetCore.Http.HttpContext, Guid, CancellationToken)"/>.
/// REST and MCP map the result it returns.
/// </summary>
/// <remarks>
/// <para><b>An internal systemuser</b> gets the result as it is, without the writer marks.</para>
/// <para><b>A narrowed caller</b> (<see cref="NarrowedCaller"/>) gets a new result, built only from what it may see: statuses and codes as
/// they are; a record's entity and id only when the caller's own token wrote it (<see cref="DecisionRefWriter.Caller"/>), otherwise
/// <see cref="DecisionCommitRef.Withheld"/>; and one fixed text for every detail, unless the result states a
/// <see cref="DecisionCommitResult.NarrowedDetail"/>. The Decision Record's own id stays, as in
/// <see cref="WorklistDecisionRecord.ForNarrowedCaller"/>.</para>
/// <para><b>Lazy.</b> Who the caller is is asked only when the result names a record or carries text.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> Existing: <c>DecisionResultMapper</c> shapes the result for REST and MCP, and
/// is synchronous and does not know the caller; the commit has some thirty exits. Extension: the rule stated in either would be stated twice
/// or at every exit. Cost of doing nothing: the plan and the worklist follow the reader rule and the commit's answer does not. Pure; not a
/// DI registration.</para>
/// </remarks>
internal static partial class DecisionCommitAnswer
{
    /// <summary>What a narrowed caller reads in place of a detail. True of a refusal, a failure and a finished step alike.</summary>
    internal const string WithheldDetail = "The details are not shown here.";

    /// <summary>The one detail a Recorded result carries.</summary>
    internal const string AlreadyRecordedDetail = "This decision was already recorded.";

    /// <summary>What a narrowed caller gets in place of a warning that is not a code.</summary>
    internal const string WithheldWarning = "warning_not_shown";

    /// <summary><paramref name="result"/> as the caller may read it. Never throws: a writes-landed outcome is always answered.</summary>
    /// <param name="narrowed"><see cref="NarrowedCaller.Narrowed"/> of the operation.</param>
    public static async Task<DecisionCommitResult> ForCallerAsync(DecisionCommitResult result, Lazy<Task<bool>> narrowed)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(narrowed);
        return HasSomethingToNarrow(result) && await IsNarrowedAsync(narrowed).ConfigureAwait(false) ? Narrow(result) : WithoutWriters(result);
    }

    private static async Task<bool> IsNarrowedAsync(Lazy<Task<bool>> narrowed)
    {
        try
        {
            return await narrowed.Value.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // The caller went away before it was known who it is. The outcome stands (its writes landed), so it is answered, narrowed.
            return true;
        }
    }

    private static bool HasSomethingToNarrow(DecisionCommitResult r) =>
        r.Detail is not null
        || r.Landed.Count > 0
        || r.PossiblyLanded.Count > 0
        || r.FollowOns.Count > 0
        || r.Steps.Any(s => s.Detail is not null || s.Written.Count > 0 || s.PossiblyWritten.Count > 0 || !IsCode(s.Warning))
        || r.Signals.Any(s => !IsCode(s.Warning))
        || r.Warnings.Any(w => !IsCode(w));

    /// <summary>An allow-list: a member added to the result is absent here until it is added on purpose.</summary>
    private static DecisionCommitResult Narrow(DecisionCommitResult r) =>
        new()
        {
            Status = r.Status,
            ReviewId = r.ReviewId,
            ReasonCode = r.ReasonCode,
            Detail = r.Detail is null ? null : r.Status == DecisionCommitStatus.Recorded ? AlreadyRecordedDetail : r.NarrowedDetail ?? WithheldDetail,
            ActionCode = r.ActionCode,
            DecisionRecordId = r.DecisionRecordId,
            RecordClass = r.RecordClass,
            GateTier = r.GateTier,
            Steps = r.Steps.Select(Narrow).ToList(),
            FollowOns = Narrow(r.FollowOns),
            Signals = r.Signals.Select(s => new DecisionCommitSignal(s.SignalId, s.State, Narrow(s.Warning))).ToList(),
            FailedStep = r.FailedStep,
            Landed = Narrow(r.Landed),
            PossiblyLanded = Narrow(r.PossiblyLanded),
            RecordMayExist = r.RecordMayExist,
            SentButNotRecorded = r.SentButNotRecorded,
            Resumable = r.Resumable,
            SendChoiceRequired = r.SendChoiceRequired,
            Warnings = r.Warnings.Select(w => Narrow(w)!).ToList(),
            Replayed = r.Replayed,
        };

    private static DecisionCommitStep Narrow(DecisionCommitStep s) =>
        new(s.Key, s.Code, s.Phase, s.Status, Narrow(s.Written), Narrow(s.PossiblyWritten), s.ReasonCode,
            s.Detail is null ? null : WithheldDetail, Narrow(s.Warning));

    private static List<DecisionCommitRef> Narrow(IReadOnlyList<DecisionCommitRef> refs) =>
        refs.Select(r => r.Writer == DecisionRefWriter.Caller ? WithoutWriter(r) : DecisionCommitRef.Withheld).ToList();

    /// <summary>A warning is a stable code and stays; anything else is text and does not.</summary>
    private static string? Narrow(string? warning) => IsCode(warning) ? warning : WithheldWarning;

    private static bool IsCode(string? warning) => warning is null || WarningCode().IsMatch(warning);

    [GeneratedRegex(@"\A[a-z0-9]+(?:[_.][a-z0-9]+)+\z", RegexOptions.CultureInvariant)]
    private static partial Regex WarningCode();

    private static DecisionCommitResult WithoutWriters(DecisionCommitResult r) =>
        r with
        {
            Steps = r.Steps.Select(s => s with { Written = WithoutWriters(s.Written), PossiblyWritten = WithoutWriters(s.PossiblyWritten) }).ToList(),
            FollowOns = WithoutWriters(r.FollowOns),
            Landed = WithoutWriters(r.Landed),
            PossiblyLanded = WithoutWriters(r.PossiblyLanded),
        };

    private static List<DecisionCommitRef> WithoutWriters(IReadOnlyList<DecisionCommitRef> refs) => refs.Select(WithoutWriter).ToList();

    private static DecisionCommitRef WithoutWriter(DecisionCommitRef r) => r with { Writer = DecisionRefWriter.Unknown };
}
