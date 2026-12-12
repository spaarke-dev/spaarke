using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;

namespace Sprk.Bff.Api.Services.Rules.Execution;

/// <summary>
/// What recalculation may treat as a plan's Task (spaarke-rules-engine-r1 task 413a-3; uac-r2 pass 1 F1-1 and the K3 ruling): the read-only
/// predicates compute's selection and the engine writer's re-read (<see cref="EngineEventUpdate.RequireOpenWork"/>,
/// <see cref="EngineEventUpdate.ExpectedMatch"/>) both ask, defined once here so the two cannot drift apart. Not a write route: it reads
/// a row already read and writes nothing (<c>EngineEventWriterCallerGuardTests</c> guards the routes).
/// </summary>
/// <remarks>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <c>RecalculationService.IsMovable</c> and <c>IsCreateTaskRow</c>
/// (private, compute only), <c>RunRecorder.IntegrityOf</c> (the run row's writer check), <see cref="ClaimOnlyRow"/> (the same idiom for the
/// claim-only shape). (2) Extension: the writer must ask the same rules in its row-versioned read, and recalculation may not call the writer
/// type (the C1 caller guard), so the private predicates move here unchanged. (3) Cost of doing nothing: apply and rollback would move a Task
/// that was completed, re-pointed or person-created since compute (uac-r2 F1-1, F1-2 and the K3 ruling).</para>
/// </remarks>
internal static class EngineTaskRow
{
    /// <summary>
    /// A Task that is open work and not awaiting a person's confirmation: the only kind recalculation moves (task 413a-3, compute's movable
    /// check, and apply's and rollback's <see cref="EngineEventUpdate.RequireOpenWork"/>: one rule). Open work is
    /// <see cref="EventStatusCode.IsOpenWork"/> (THE definition: Draft, Open, On Hold, Reassigned) with statecode Active; Completed and Closed
    /// are Active but finished. A status that was not read is not open work (fail closed).
    /// </summary>
    internal static bool IsOpenWork(Entity row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return row.GetAttributeValue<OptionSetValue>(EventStateColumns.StateCode)?.Value == EventStatusCode.StateActive
               && row.GetAttributeValue<OptionSetValue>(EventStateColumns.StatusCode) is { } status && EventStatusCode.IsOpenWork(status.Value)
               && row.GetAttributeValue<OptionSetValue>(EngineEventColumns.ConfirmationState)?.Value != (int)EngineConfirmationState.Pending;
    }

    /// <summary>
    /// uac-r2 K3 ruling (413a-3): whether <paramref name="row"/> was created by this application (<paramref name="app"/>, its own systemuser) and
    /// not on anyone's behalf, the creator half of <c>RunRecorder.IntegrityOf</c>. <c>createdby</c> cannot be patched, while the engine stamp
    /// columns are writer-only on BFF paths only, so a stamped row a person created is not an engine row. Fail closed.
    /// </summary>
    internal static bool IsAppCreated(Entity row, Guid app)
    {
        ArgumentNullException.ThrowIfNull(row);
        return app != Guid.Empty
               && row.GetAttributeValue<EntityReference>(Evaluation.RunRecorder.CreatedByColumn)?.Id == app
               && row.GetAttributeValue<EntityReference>(Evaluation.RunRecorder.CreatedOnBehalfByColumn) is null;
    }

    /// <summary>
    /// A row recalculation may treat as a plan's Task of <paramref name="actionId"/> (task 413a-3; uac-r2 K3 ruling): an engine Task with a member
    /// key whose <c>sprk_intentkey</c> (the alternate key set at create) is the CreateTask intent id the engine derives for this Action, its rule
    /// key and member key, for some rule version from 1 up to its stamped one (the key is the creating version's and never rewritten; rule
    /// versions only grow; capped at <see cref="MaxRuleVersion"/>). A Task re-pointed at the Action through <c>sprk_sourceaction</c> keeps the
    /// key of the Action that created it, so it is not one. Compute's selection and apply's and rollback's re-read both ask this.
    /// </summary>
    internal static bool IsCreateTaskRowOf(Entity row, Guid actionId)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (!EngineEventColumns.IsEngineStamped(row)
            || row.GetAttributeValue<string>(EngineEventColumns.MemberKey) is not { Length: > 0 } member || string.IsNullOrWhiteSpace(member)
            || !int.TryParse(row.GetAttributeValue<string>(EngineEventColumns.RuleVersion), System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var version)
            || version < 1 || version > MaxRuleVersion
            || row.GetAttributeValue<string>(EngineEventColumns.IntentKey) is not { } intentKey)
        {
            return false;
        }

        try
        {
            var action = actionId.ToString("D");
            var ruleKey = row.GetAttributeValue<string>(EngineEventColumns.RuleKey);
            for (var v = version; v >= 1; v--)
            {
                if (string.Equals(intentKey,
                        Spaarke.Rules.Plans.IntentId.Compute(action, ruleKey, v, Spaarke.Rules.Plans.IntentKind.CreateTask, member), StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    /// <summary>The highest stamped rule version <see cref="IsCreateTaskRowOf"/> walks back from (a bound on the per-row hashing, never reached by real content).</summary>
    internal const int MaxRuleVersion = 1000;
}
