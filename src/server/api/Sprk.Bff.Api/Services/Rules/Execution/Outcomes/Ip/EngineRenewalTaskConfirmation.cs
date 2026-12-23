using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;

namespace Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;

/// <summary>
/// spaarke-rules-engine-r1 task 405b: the engine's answer to IP's question "was this renewal Task closed as paid?" (<see cref="IIpRenewalTaskConfirmation"/>;
/// W5's outcome entry asks it and trusts nothing its caller says). It replaces IP's stub, which confirms nothing.
/// </summary>
/// <remarks>
/// <para><b>Known</b> needs all of: the renewals switch on; a Task this application created for nobody, whose intent key binds it to its source Action
/// (<see cref="EngineTaskOrigin"/>); its engine right the given right; the member key that intent key binds the due or grace key of the given
/// period; the Task closed Completed with that outcome; and a Completed closure record of this application's own
/// (<see cref="RunRecorder.ReadClosureAsync"/>) for that Task, right, member key and outcome. The Task's own columns are not enough.
/// Anything else, a record that is not trusted included, is NotKnown.</para>
/// <para><b>A fault is thrown</b>, and W5 answers Unavailable: never NotKnown, which W5 treats as final.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: the stub, and <c>EngineRunConfirmation</c> (a run, not a Task). (2)
/// Extension: IP owns the interface and asks the engine for an implementation of it. (3) Cost of doing nothing: W5 refuses every close, so no renewal is ever
/// recorded as paid from its Task.</para>
/// </remarks>
internal sealed class EngineRenewalTaskConfirmation(
    IGenericEntityService dataverse, RunRecorder runs, IOptions<IpRenewalsOptions> options, ILogger<EngineRenewalTaskConfirmation> logger)
    : IIpRenewalTaskConfirmation
{
    private static readonly string[] TaskColumns =
        [.. EngineTaskOrigin.TaskColumns.Union(EngineEventColumns.OwnerCheckColumns, StringComparer.Ordinal), EngineEventColumns.CompletionOutcome, EventStateColumns.StatusCode];

    /// <inheritdoc />
    public async Task<IpRenewalTaskConfirmationAnswer> VerifyAsync(Guid taskEventId, Guid rightId, int periodNumber, CancellationToken ct)
    {
        var refusal = options.Value.Enabled ? await RefusalAsync(taskEventId, rightId, periodNumber, ct).ConfigureAwait(false) : "switched_off";
        if (refusal is null)
            return IpRenewalTaskConfirmationAnswer.Known;

        logger.LogWarning("[RULES-RENEWAL] Task {TaskId}: not confirmed as closed for its renewal period ({Reason}).", taskEventId, refusal);
        return IpRenewalTaskConfirmationAnswer.NotKnown;
    }

    /// <summary>Null when every check passes; otherwise which one did not (a fixed word for the log). A fault is thrown.</summary>
    private async Task<string?> RefusalAsync(Guid taskEventId, Guid rightId, int periodNumber, CancellationToken ct)
    {
        if (taskEventId == Guid.Empty || rightId == Guid.Empty)
            return "arguments";

        var query = new QueryExpression(EngineEventColumns.Table) { ColumnSet = new ColumnSet(TaskColumns), TopCount = 1 };
        query.Criteria.AddCondition($"{EngineEventColumns.Table}id", ConditionOperator.Equal, taskEventId);
        if ((await dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities.FirstOrDefault() is not { } task)
            return "task_missing";

        var app = await dataverse.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        if (!EngineEventColumns.IsTrustedRowAbout(task, app, rightId))
            return "right";
        if (task.GetAttributeValue<EntityReference>(EngineEventColumns.SourceAction)?.Id is not { } action)
            return "source_action";
        if (await EngineTaskOrigin.RefusalAsync(dataverse, task, action, app, ct).ConfigureAwait(false) is { } origin)
            return origin;

        // The intent key binds the member key (above), so this period is the one the Task was created for.
        var memberKey = task.GetAttributeValue<string>(EngineEventColumns.MemberKey);
        if (RenewalTaskMember.DueOrGracePeriodOf(memberKey) != periodNumber)
            return "period";

        var completed = CompletionOutcomeChoice.Of(ContentCompletionOutcome.Completed);
        if (task.GetAttributeValue<OptionSetValue>(EventStateColumns.StatusCode)?.Value != EventStatusCode.Completed
            || task.GetAttributeValue<OptionSetValue>(EngineEventColumns.CompletionOutcome)?.Value != completed)
        {
            return "not_completed";
        }

        try
        {
            return await runs.ReadClosureAsync(action, rightId, taskEventId, ct).ConfigureAwait(false) is { IsCompleted: true, Closure: var closure }
                   && string.Equals(closure.MemberKey, memberKey, StringComparison.Ordinal)
                   && string.Equals(closure.Outcome, nameof(ContentCompletionOutcome.Completed), StringComparison.Ordinal)
                ? null
                : "closure_record";
        }
        catch (RulesRunRefusedException)
        {
            return "closure_record_untrusted";
        }
    }
}
