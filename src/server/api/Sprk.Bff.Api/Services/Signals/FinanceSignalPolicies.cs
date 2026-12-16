using System.Globalization;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Finance;

namespace Sprk.Bff.Api.Services.Signals;

// =====================================================================================================================
// ebilling-r1 task 201 (ontology-r1 answer 2, 2026-12-15): THE one definition of "a finance alert policy".
//
// PLACEMENT JUSTIFICATION (CLAUDE.md section 10). A static helper inside Services/Signals: no package, no DI registration, no endpoint,
// no background work. Its reads are app-only configuration metadata (sprk_policy, sprk_policyversion), as the worklist configuration row
// is; nothing it reads is ever returned unless the caller's own Signal read admitted a row of that policy.
//
// COMPONENT JUSTIFICATION (CLAUDE.md section 11).
//   Existing: SignalReevaluationJob.ReadEnabledPoliciesAsync (the enabled-policy query) and SignalReevaluationJob.RollupSubjectOf (the
//     base-derived Threshold on a matter or project: the finance roll-up test, task 232); PolicyVersionValidator.TryPrepareForRead
//     (the read-side entry of the one gate to a compiled predicate: no log, no meter).
//   Extension: the job's query and its roll-up test are MOVED here, and the job calls them (no second copy); the compile goes through the
//     validator unchanged.
//   Cost of doing nothing: a matter-scoped finance alert read has no way to know which Signals are spend, budget or utilization alerts
//     without hard-coded policy ids (ontology-r1 condition 2 forbids them), and the job and the read would hold two definitions.
// =====================================================================================================================

/// <summary>
/// Which policies are finance alerts, found at read time (ontology-r1 condition 2): the enabled, active Ontology policies whose current
/// version is in force, is a Threshold, and compiles (through <see cref="PolicyVersionValidator.TryPrepareForRead"/>) to a
/// base-derived comparison (<see cref="ThresholdComparison.BaseDerived"/>) on a matter or project: spend, budget or utilization
/// (<see cref="FinanceBaseValues.SpendColumn"/>, <see cref="FinanceBaseValues.BudgetColumn"/>, <see cref="FinanceBaseValues.UtilizationColumn"/>).
/// No hard-coded ids and no config list.
/// </summary>
internal static class FinanceSignalPolicies
{
    /// <summary>Policy version ids per batched read.</summary>
    internal const int VersionIdChunk = 100;

    /// <summary>
    /// One finance alert policy: the column its Threshold compares, the entity the Threshold is on (a matter or a project) and the matter the
    /// policy is limited to (null: tenant-wide). The alert read keeps only the policies that can raise a Signal on its matter
    /// (<see cref="AppliesToMatter"/>).
    /// </summary>
    internal sealed record FinancePolicy(string ComparedField, string SubjectEntity, Guid? MatterId)
    {
        /// <summary>True when the policy's Threshold is on a matter and the policy is tenant-wide or limited to <paramref name="matterId"/>.</summary>
        internal bool AppliesToMatter(Guid matterId) =>
            SubjectEntity == FinanceBaseValues.MatterEntity && (MatterId is null || MatterId == matterId);
    }

    /// <summary>
    /// Task 232 (D-230), moved here from <see cref="SignalReevaluationJob.RollupSubjectOf"/>: a Threshold whose compared column is derived
    /// from the invoice and budget rows (<paramref name="derivedThresholdField"/> non-null) on a matter or project is a finance Threshold
    /// (spend, budget or utilization). The job recalculates that subject's roll-up on a raise; the finance alert read lists its Signals.
    /// </summary>
    internal static bool IsFinanceThreshold(string? subjectEntity, string? derivedThresholdField) =>
        derivedThresholdField is not null && subjectEntity is FinanceBaseValues.MatterEntity or FinanceBaseValues.ProjectEntity;

    /// <summary>
    /// Every enabled, active Ontology policy (moved here from the nightly job; <see cref="SignalReevaluationJob.ReadEnabledPoliciesAsync"/>
    /// calls it). The same filter as <see cref="PolicyScopeResolver"/>: <c>sprk_enabled</c> and <c>statecode</c> Active, so a disabled or
    /// Retired policy is not read; <c>sprk_domain</c> empty or Ontology, in the query and again per row (<see cref="RuleDomains"/>). Read by
    /// the shared id-cursor reader (<see cref="SignalClosureService.ReadPolicyPagesAsync"/>, #2982): a read that faults or runs past
    /// <paramref name="maxPages"/> pages comes back incomplete, with the policies read so far. Sorted by code, ordinal, case-insensitive.
    /// </summary>
    internal static async Task<SignalReevaluationJob.EnabledPolicies> ReadEnabledPoliciesAsync(
        IGenericEntityService entities, ILogger logger, CancellationToken ct,
        int pageSize = SignalClosureService.NotInForcePageSize, int maxPages = SignalEvaluator.MaxPages)
    {
        var read = await SignalClosureService.ReadPolicyPagesAsync(
            entities, logger, "enabled policies",
            new ColumnSet("sprk_policycode", "sprk_lane", "sprk_severity", "sprk_shortname", "sprk_name",
                "sprk_currentversion", "sprk_tenant", "sprk_matter", "sprk_countstowardsuppression", RuleDomains.PolicyDomainColumn),
            query =>
            {
                query.Criteria.AddCondition("sprk_enabled", ConditionOperator.Equal, true);
                query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
                RuleDomains.AddOntologyPolicyAllowlist(query);
            },
            pageSize, maxPages, ct).ConfigureAwait(false);

        var policies = read.Rows.Where(RuleDomains.IsOntologyPolicy).Select(SignalReevaluationJob.ToPolicyRow)
            .OrderBy(p => p.Code, StringComparer.OrdinalIgnoreCase).ToList();
        return new SignalReevaluationJob.EnabledPolicies(policies, read.IsComplete);
    }

    /// <summary>
    /// The finance alert policies now: each policy id with its <see cref="FinancePolicy"/> (the column its Threshold compares, <see cref="FinanceBaseValues.SpendColumn"/>,
    /// <see cref="FinanceBaseValues.BudgetColumn"/> or <see cref="FinanceBaseValues.UtilizationColumn"/>). Empty when there are none.
    /// Null when the enabled-policy read was incomplete (a page fault or the page bound): the caller must say "not available", never "none".
    /// A read fault throws. A version that is not in force (<c>sprk_inforceto</c> at or before now), not a Threshold, missing, or that the
    /// validator refuses is skipped. This is the per-request read path (the Copilot tool), so it prepares through
    /// <see cref="PolicyVersionValidator.TryPrepareForRead"/> (no <c>PolicyVersionInvalid</c> log, no <c>ontology.policy.invalid</c> meter: the
    /// nightly job already logs and meters each refusal) and logs at most ONE aggregate line, at Debug: a count, never an id or a code.
    /// </summary>
    internal static async Task<IReadOnlyDictionary<Guid, FinancePolicy>?> ReadAsync(
        IGenericEntityService entities, PolicyVersionValidator validator, TimeProvider clock, ILogger logger, CancellationToken ct)
    {
        var enabled = await ReadEnabledPoliciesAsync(entities, logger, ct).ConfigureAwait(false);
        if (!enabled.IsComplete)
        {
            logger.LogDebug("Finance alert policies: the enabled-policy read was incomplete ({Read} read); not available.", enabled.Policies.Count);
            return null;
        }

        var byVersion = enabled.Policies.Where(p => p.CurrentVersionId is not null)
            .GroupBy(p => p.CurrentVersionId!.Value).ToDictionary(g => g.Key, g => g.First());
        var now = clock.GetUtcNow().UtcDateTime;
        var found = new Dictionary<Guid, FinancePolicy>();
        var skipped = 0;
        foreach (var chunk in byVersion.Keys.Chunk(VersionIdChunk))
        {
            var query = new QueryExpression("sprk_policyversion")
            {
                ColumnSet = new ColumnSet("sprk_ruletype", "sprk_rulebody", "sprk_messagetemplate", "sprk_inforceto"),
            };
            query.Criteria.AddCondition("sprk_policyversionid", ConditionOperator.In, chunk.Cast<object>().ToArray());
            var versions = await entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
            foreach (var version in versions.Entities.Where(v => byVersion.ContainsKey(v.Id)))
            {
                var policy = byVersion[version.Id];
                if (version.GetAttributeValue<DateTime?>("sprk_inforceto") is { } inForceTo && inForceTo <= now)
                {
                    skipped++;
                    continue;
                }

                if (version.GetAttributeValue<OptionSetValue>("sprk_ruletype") is not { Value: (int)RuleType.Threshold } ruleType)
                {
                    continue;
                }

                var snapshot = new PolicyVersionSnapshot(
                    version.Id, policy.Code, ruleType.Value.ToString(CultureInfo.InvariantCulture),
                    version.GetAttributeValue<string>("sprk_rulebody"), version.GetAttributeValue<string>("sprk_messagetemplate"));
                if (!validator.TryPrepareForRead(snapshot, out var compiled))
                {
                    skipped++;
                    continue;
                }

                var derivedField = compiled.Threshold is { BaseDerived: true } comparison ? comparison.Field : null;
                if (IsFinanceThreshold(compiled.SubjectEntity, derivedField))
                {
                    found[policy.Id] = new FinancePolicy(derivedField!, compiled.SubjectEntity!, policy.MatterId);
                }
            }
        }

        if (skipped > 0)
        {
            logger.LogDebug("Finance alert policies: {Skipped} enabled policy version(s) not in force or refused were skipped.", skipped);
        }

        return found;
    }
}
