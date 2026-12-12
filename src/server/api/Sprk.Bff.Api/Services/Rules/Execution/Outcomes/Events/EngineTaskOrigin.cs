using System.Globalization;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Rules.Plans;

namespace Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;

/// <summary>
/// Whether an engine Task's link to its source Action is the engine's own, from values a person cannot forge alone (uac-r2 409a K3 ruling,
/// 2026-12-11): the engine stamp columns on <c>sprk_event</c> are writer-only on BFF paths only (<see cref="EngineEventColumns.WriterOnly"/>),
/// not field-secured, so a person with native Write on a row can re-point <c>sprk_sourceaction</c> or change <c>sprk_blockid</c>.
/// </summary>
/// <remarks>
/// <para><b>What is trusted.</b> The Task's own columns only (the source Action's creator and stamps are not asked; see (3)): <c>createdby</c> (Dataverse sets it; a person cannot) and <c>sprk_intentkey</c>, set at create as the
/// executor's alternate-key claim. The intent key of a Task the executor created is the CreateTask intent id of (source Action, rule key,
/// rule version, member key) (<see cref="IntentId.Compute(string, string, int, IntentKind, string)"/>), so a Task re-pointed at another
/// Action, or given another member key, no longer matches its own key.</para>
/// <para><b>The check.</b> (1) The Task was created by this application's own identity, never on behalf of anyone, and for nobody (no
/// <c>sprk_createdbyperson</c>: a row the BFF creates app-only for a person is that person's row). (2) Its intent key is a
/// CreateTask intent id of its source Action, its rule key and its member key, for its stamped rule version or an earlier one (the key is the
/// creating version's and is never rewritten; a recalculation may stamp a later version: the same derivation as the recalculation's
/// <c>IsCreateTaskRow</c>, task 413a-3). (3) The source Action row exists and is readable app-only. Its creator and its stamps are NOT
/// required (coordinator correction, 2026-12-11): source Actions include Actions a person records (FR-07, FR-19: docketed office actions,
/// confirm closures), and the intent key already binds the Task to the Action id it was created for. Anything else, or a column that could
/// not be read, fails (fail closed).</para>
/// <para><b>Known limits (until the next SpaarkeMaster after 1.3.9.0 field-secures the stamp columns).</b> <c>sprk_intentkey</c> is not
/// field-secured either, and the CreateTask intent id is computable, so a person with native Write on an app-created Task could re-point it
/// AND set a matching intent key. <c>createdby</c> cannot be forged and <c>sprk_createdbyperson</c> is field-secured, so a person's own
/// app-created rows (Office quick-create, the chat create, the child-records POST) are refused; app-created rows made for nobody (inbound mail,
/// background jobs, AI) and engine-created Tasks within the person's Write reach can still be converted. After this check that is an
/// integrity issue of rows the person could already write, not an escalation to rows they could not.</para>
/// <para><b>Fold-in.</b> <see cref="IsCreatedBy"/>, <see cref="IsCreateTaskRowOf"/> and <see cref="MaxRuleVersion"/> are the same predicates as
/// task 413a-3's <c>EngineTaskRow.IsAppCreated</c> (which takes the same <c>sprk_createdbyperson</c> rule separately), <c>IsCreateTaskRowOf</c>
/// and <c>MaxRuleVersion</c> (branch t413a3, not merged): when both
/// branches meet, these fold into <c>EngineTaskRow</c> and <see cref="RefusalAsync"/> calls it.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <see cref="EngineEventColumns.IsEngineStamped"/> (the
/// writer-only stamps, which a native write can set) and <c>RunRecorder.IntegrityOf</c> (the run row's writer). (2) Extension: neither ties a
/// Task to its Action; this composes them with the intent key derivation the executor uses. It lives beside
/// <see cref="CompletionActionEnqueuer"/>, its first caller, so the close (<c>ClosureService</c>) and the enqueue ask one rule. (3) Cost of
/// doing nothing: a Task natively re-pointed at another engine Action records and enqueues a completion Action under that Action.</para>
/// </remarks>
internal static class EngineTaskOrigin
{
    /// <summary>The row's creator (Dataverse sets it).</summary>
    internal const string CreatedByColumn = "createdby";

    /// <summary>Set when the row was created on behalf of another identity (impersonation): not this application's own create.</summary>
    internal const string CreatedOnBehalfByColumn = "createdonbehalfby";

    /// <summary>The highest rule version the intent key derivation walks down from (the recalculation's bound, task 413a-3).</summary>
    internal const int MaxRuleVersion = 1000;

    /// <summary>The Task columns <see cref="RefusalAsync"/> reads (besides the stamps <see cref="EngineEventColumns.IsEngineStamped"/> reads).</summary>
    internal static readonly IReadOnlyList<string> TaskColumns =
    [
        EngineEventColumns.Source, EngineEventColumns.RuleKey, EngineEventColumns.RuleVersion, EngineEventColumns.ReleaseId, EngineEventColumns.ContentHash,
        EngineEventColumns.MemberKey, EngineEventColumns.IntentKey, EngineEventColumns.SourceAction, CreatedByColumn, CreatedOnBehalfByColumn,
        RecordCreatorPersonColumn.LogicalName,
    ];

    /// <summary>Why a Task's link to its source Action is not the engine's (a fixed word for the log, never content).</summary>
    internal static class Reasons
    {
        internal const string TaskCreator = "task_creator";
        internal const string TaskIntent = "task_intent";
        internal const string ActionMissing = "action_missing";
    }

    /// <summary>
    /// True when <paramref name="row"/> was created by <paramref name="app"/> itself, never on behalf of anyone, and FOR nobody. Fail closed.
    /// </summary>
    /// <remarks>
    /// uac-r2 finding (after the lone-member close): the BFF also creates <c>sprk_event</c> app-only FOR a person (Office quick-create, the
    /// chat create, the child-records POST). Those rows carry the application as <c>createdby</c>, no <c>createdonbehalfby</c>, and the
    /// person in <c>sprk_createdbyperson</c> (<see cref="RecordCreatorPersonColumn"/>; field-secured, written only by the BFF). The engine
    /// creates its Tasks as the system principal with no requester (<c>EngineEventCreator</c>, <c>RecordCreationPrincipal.ForSystem()</c>), so
    /// its rows never carry it. A row that names a person there is a person's own row, however it is stamped.
    /// </remarks>
    internal static bool IsCreatedBy(Entity row, Guid app)
    {
        ArgumentNullException.ThrowIfNull(row);
        return app != Guid.Empty
               && row.GetAttributeValue<EntityReference>(CreatedByColumn)?.Id is { } creator && creator == app
               && row.GetAttributeValue<EntityReference>(CreatedOnBehalfByColumn) is null
               && row.GetAttributeValue<EntityReference>(RecordCreatorPersonColumn.LogicalName) is null;
    }

    /// <summary>
    /// True when <paramref name="intentKey"/> is the CreateTask intent id of (<paramref name="action"/>, <paramref name="ruleKey"/>,
    /// <paramref name="memberKey"/>) for <paramref name="version"/> or an earlier version (see the class remarks). False for any blank value,
    /// a version outside 1 to <see cref="MaxRuleVersion"/>, or a value the id cannot be computed from.
    /// </summary>
    internal static bool IsCreateTaskIntentOf(string? intentKey, Guid action, string? ruleKey, int version, string? memberKey)
    {
        if (string.IsNullOrWhiteSpace(intentKey) || action == Guid.Empty || string.IsNullOrWhiteSpace(ruleKey) || string.IsNullOrWhiteSpace(memberKey)
            || version < 1 || version > MaxRuleVersion)
        {
            return false;
        }

        try
        {
            var source = action.ToString("D", CultureInfo.InvariantCulture);
            for (var v = version; v >= 1; v--)
            {
                if (string.Equals(intentKey, IntentId.Compute(source, ruleKey, v, IntentKind.CreateTask, memberKey), StringComparison.Ordinal))
                    return true;
            }

            return false;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    /// <summary>
    /// True when <paramref name="task"/> is a Task the executor created under <paramref name="action"/>: engine-stamped, with a member key and a
    /// stamped rule version, and an intent key that is a CreateTask intent id of that Action, rule and member (<see cref="IsCreateTaskIntentOf"/>).
    /// </summary>
    internal static bool IsCreateTaskRowOf(Entity task, Guid action)
    {
        ArgumentNullException.ThrowIfNull(task);
        return EngineEventColumns.IsEngineStamped(task)
               && int.TryParse(task.GetAttributeValue<string>(EngineEventColumns.RuleVersion), NumberStyles.None, CultureInfo.InvariantCulture, out var version)
               && IsCreateTaskIntentOf(
                   task.GetAttributeValue<string>(EngineEventColumns.IntentKey), action, task.GetAttributeValue<string>(EngineEventColumns.RuleKey), version,
                   task.GetAttributeValue<string>(EngineEventColumns.MemberKey));
    }

    /// <summary>
    /// The rule version <paramref name="task"/>'s intent key binds: the version, from its stamped one down to 1, whose CreateTask intent id of
    /// (<paramref name="action"/>, rule key, member key) is its intent key (the creating version; a recalculation may stamp a later one). Null
    /// when there is none (the same conditions as <see cref="IsCreateTaskRowOf"/>, which is true exactly when this is not null).
    /// </summary>
    internal static int? OwnVersionOf(Entity task, Guid action)
    {
        ArgumentNullException.ThrowIfNull(task);
        if (!IsCreateTaskRowOf(task, action)
            || !int.TryParse(task.GetAttributeValue<string>(EngineEventColumns.RuleVersion), NumberStyles.None, CultureInfo.InvariantCulture, out var stamped))
        {
            return null;
        }

        var intentKey = task.GetAttributeValue<string>(EngineEventColumns.IntentKey);
        var ruleKey = task.GetAttributeValue<string>(EngineEventColumns.RuleKey)!;
        var memberKey = task.GetAttributeValue<string>(EngineEventColumns.MemberKey)!;
        var source = action.ToString("D", CultureInfo.InvariantCulture);
        for (var v = stamped; v >= 1; v--)
        {
            if (string.Equals(intentKey, IntentId.Compute(source, ruleKey, v, IntentKind.CreateTask, memberKey), StringComparison.Ordinal))
                return v;
        }

        return null;
    }

    /// <summary>
    /// Null when <paramref name="task"/>'s link to <paramref name="action"/> is the engine's (see the class remarks); otherwise why not
    /// (<see cref="Reasons"/>). <paramref name="app"/> is this application's own identity (<see cref="IGenericEntityService.GetCurrentIdentityIdAsync"/>).
    /// Reads the Action row app-only, for its existence only (a person-recorded Action is a valid source); a fault is thrown (the caller fails
    /// closed).
    /// </summary>
    internal static async Task<string?> RefusalAsync(IGenericEntityService dataverse, Entity task, Guid action, Guid app, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dataverse);
        ArgumentNullException.ThrowIfNull(task);
        if (!IsCreatedBy(task, app))
            return Reasons.TaskCreator;
        if (!IsCreateTaskRowOf(task, action))
            return Reasons.TaskIntent;

        var query = new QueryExpression(EngineEventColumns.Table) { ColumnSet = new ColumnSet($"{EngineEventColumns.Table}id"), TopCount = 1 };
        query.Criteria.AddCondition($"{EngineEventColumns.Table}id", ConditionOperator.Equal, action);
        var exists = (await dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities.Count > 0;
        return exists ? null : Reasons.ActionMissing;
    }

    /// <summary>
    /// Task 409b (uac-r2 F2-1: ONE test, applied by the service before it records anyone and by the writer on the read its write is bound to): a held item awaiting a person's confirmation, in the read the write is bound to: Pending, the Confirm gate's Yellow band (a Manual
    /// item is Red: a person does it, it is not confirmed here), open work, and none of the columns a confirmation writes (no Task type, no date).
    /// A status that was not read is not open (fail closed).
    /// </summary>
    internal static bool IsHeldItem(Entity row) =>
        row.GetAttributeValue<OptionSetValue>(EngineEventColumns.ConfirmationState)?.Value == (int)EngineConfirmationState.Pending
        && row.GetAttributeValue<OptionSetValue>(EngineEventColumns.ConfidenceBand)?.Value == (int)EngineConfidenceBand.Yellow
        && row.GetAttributeValue<OptionSetValue>(EventStateColumns.StateCode)?.Value == EventStatusCode.StateActive
        && row.GetAttributeValue<OptionSetValue>(EventStateColumns.StatusCode) is { } status && EventStatusCode.IsOpenWork(status.Value)
        && string.IsNullOrWhiteSpace(row.GetAttributeValue<string>(CreateTaskHandler.TypeCodeColumn))
        && row.GetAttributeValue<DateTime?>(EventStateColumns.DueDate) is null
        && row.GetAttributeValue<DateTime?>(EngineEventColumns.FinalDueDate) is null
        && row.GetAttributeValue<DateTime?>(EngineEventColumns.BaseDate) is null;
}
