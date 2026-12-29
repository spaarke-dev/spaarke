using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Spaarke.Dataverse;
using Spaarke.Dataverse.FieldMapping;
using Spaarke.Dataverse.Invariants;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Stages.Rows;

namespace Sprk.Onboarding.Job.Stages.Validate.Checks;

/// <summary>
/// The section <c>fieldMapping</c>: what the rows get from their filing parents by the field-mapping rules, the rules that will not do what they
/// say, and the hash of the rules. It reads no row and rejects none: <see cref="InvariantCheck"/>, which stands before it, has judged them.
/// </summary>
/// <remarks>
/// <para><b>What blocks:</b> more than one active profile for a pair of tables, a rule on the Access Permission of a document or a communication
/// that does not copy the filing parent's own, and rules that could not be read. A profile that is not there is an answer.</para>
/// <para><b>What the section holds:</b> tables, columns, codes, counts, and the ids of profiles and rules. No value, no name and no id of a
/// record.</para>
/// <para>Component justification (CLAUDE.md section 11): Existing: <see cref="FilingParentFillSummary"/>, which counts. Extension: it knows no
/// report and no rule that fills nothing. Cost of doing nothing: a person approves a batch without seeing what the rules put into it.</para>
/// </remarks>
internal sealed class FieldMappingCheck(FieldMappingOfRun mapping, ILogger<FieldMappingCheck> logger) : IValidationCheck
{
    /// <summary>The kinds of a rule that will not do what it says.</summary>
    internal const string ReadsAccessColumn = "mapping_rule.reads_access_column";
    internal const string SameOrder = "mapping_rule.same_order";
    internal const string NoSourceColumn = "mapping_rule.no_source_column";
    internal const string SourceColumnMissing = "mapping_rule.source_column_missing";
    internal const string NeverFilled = "mapping_rule.never_filled";

    /// <summary>A rule that copies the filing parent's own Access Permission: the record gets it by inheritance, not by the rule.</summary>
    internal const string Inherited = "mapping_rule.inherited";

    public string SectionName => RequiredChecks.FieldMapping;

    /// <exception cref="StageRefusedException">The rows were not judged in this run.</exception>
    public Task<ValidationCheckResult> CheckAsync(ValidationContext context, Func<RowFinding, ValueTask> report, CancellationToken ct)
    {
        if (mapping.Take(context) is not { } found)
        {
            logger.LogError("The field mapping was not judged in this run. BatchId={BatchId} MapRunId={MapRunId}", context.BatchId, context.MapRunId);
            throw new StageRefusedException(StageCodes.RuleFactsUndecided);
        }

        return Task.FromResult(ResultOf(found));
    }

    internal static ValidationCheckResult ResultOf(JudgedFieldMapping found)
    {
        var blocks = found.Pairs.SelectMany(BlocksOf).ToList();
        return new ValidationCheckResult(
            new JsonObject
            {
                ["countsRejectedRows"] = true,
                ["codes"] = List(blocks.Select(block => block.Code).Distinct().Order(StringComparer.Ordinal), code => code),
                ["blocks"] = List(blocks, block => new JsonObject
                {
                    ["code"] = block.Code,
                    ["table"] = block.Pair.Target,
                    ["source"] = block.Pair.Source,
                    ["rule"] = block.Rule?.ToString("D"),
                }),
                ["rulesHash"] = FieldMappingRules.HashOf(found.Pairs),
                ["pairs"] = List(found.Pairs, pair => new JsonObject
                {
                    ["table"] = pair.Target,
                    ["source"] = pair.Source,
                    ["state"] = Text(pair.Plan.State),
                    ["profile"] = pair.Plan.ProfileId?.ToString("D"),
                    ["activeRules"] = pair.Plan.State is MappingPlanState.Found ? pair.Plan.Rules.Length : null,
                }),
                ["rules"] = List(found.Pairs.SelectMany(RulesOf), rule => new JsonObject
                {
                    ["table"] = rule.Pair.Target,
                    ["source"] = rule.Pair.Source,
                    ["rule"] = rule.Rule.Id.ToString("D"),
                    ["code"] = rule.Code,
                    ["column"] = Shown(rule.Rule.TargetField),
                    ["sourceColumn"] = Shown(rule.SourceColumn),
                    ["reason"] = rule.Reason,
                }),
                ["tables"] = new JsonObject(found.Tables.Select(table => KeyValuePair.Create(table.Key, (JsonNode?)TableOf(found, table.Key, table.Value)))),
            },
            Blocks: blocks.Count > 0);
    }

    private static JsonObject TableOf(JudgedFieldMapping found, string table, JudgedFieldMapping.JudgedRows rows)
    {
        var fills = found.Fills;
        return new JsonObject
        {
            ["judged"] = rows.Judged,
            ["waitsForParent"] = rows.Waiting,
            ["notReached"] = rows.NotReached,
            ["rows"] = Counts(fills.Rows.Where(line => line.Key.Table == table), key => [("state", Text(key.State)), ("reason", key.Reason)]),
            ["targets"] = Counts(fills.Targets.Where(line => line.Key.Table == table),
                key => [("column", Shown(key.Outcome.Column)), ("state", Text(key.Outcome.State)), ("reason", key.Outcome.Reason)]),
            ["securedCopies"] = Counts(fills.SecuredCopies.Where(line => line.Key.Table == table),
                key => [("rule", key.RuleId.ToString("D")), ("sourceColumn", Shown(key.SourceColumn)), ("column", Shown(key.TargetColumn))]),
            ["peopleAndFirms"] = Counts(fills.PeopleAndFirms.Where(line => line.Key.Table == table),
                key => [("column", Shown(key.Column)), ("table", key.PartyTable)]),
            ["refused"] = Counts(fills.Refused.Where(line => line.Key.Table == table),
                key => [("code", key.Code), ("column", Shown(key.Column)), ("sourceColumn", Shown(key.SourceColumn))]),
            ["warnings"] = Counts(fills.RuleWarnings.Where(line => line.Key.Table == table),
                key => [("rule", key.Warning.RuleId.ToString("D")), ("code", key.Warning.Code)]),
        };
    }

    /// <summary>One line for each key, in ordinal order of its members.</summary>
    private static JsonArray Counts<TKey>(IEnumerable<KeyValuePair<TKey, int>> counts, Func<TKey, (string Name, string? Value)[]> membersOf) =>
        [.. counts.Select(count => (Members: membersOf(count.Key), Rows: count.Value))
            .OrderBy(line => string.Join('\n', line.Members.Select(member => member.Value)), StringComparer.Ordinal)
            .Select(line => (JsonNode)new JsonObject(
            [
                .. line.Members.Select(member => KeyValuePair.Create(member.Name, (JsonNode?)member.Value)), KeyValuePair.Create("rows", (JsonNode?)line.Rows),
            ]))];

    private static JsonArray List<T>(IEnumerable<T> items, Func<T, JsonNode> entry) => [.. items.Select(entry)];

    private static string Text<T>(T state)
        where T : struct, Enum => JsonNamingPolicy.CamelCase.ConvertName(state.ToString());

    /// <summary>A column as a report shows it: a rule may name one that is none.</summary>
    private static string? Shown(string? column) => ShownColumnName.Of(column);

    /// <summary>Why the pair holds the batch back.</summary>
    private static IEnumerable<(string Code, FieldMappingPair Pair, Guid? Rule)> BlocksOf(FieldMappingPair pair) => pair.Plan.State switch
    {
        MappingPlanState.NoProfile => [],
        MappingPlanState.SeveralProfiles => [(StageCodes.FieldMappingProfilesNotUnique, pair, null)],
        MappingPlanState.Found => pair.Plan.Rules.Where(rule => IsOnInheritedAccess(pair, rule) && !CopiesTheParentsOwn(pair, rule))
            .Select(rule => (StageCodes.FieldMappingSetsAccess, pair, (Guid?)rule.Id)),
        _ => [(StageCodes.FieldMappingUndecided, pair, null)],
    };

    /// <summary>The rules of a pair that will not do what they say.</summary>
    private static IEnumerable<(FieldMappingPair Pair, FieldMappingRuleEntity Rule, string Code, string? SourceColumn, string? Reason)> RulesOf(FieldMappingPair pair)
    {
        var plan = pair.Plan;
        var derivation = FieldMappingRules.Derivations[pair.Target];
        var orders = plan.Rules.CountBy(rule => (rule.TargetField, rule.ExecutionOrder)).ToDictionary();
        foreach (var rule in plan.Rules)
        {
            var hasTarget = !string.IsNullOrEmpty(rule.TargetField); // one without a target is a warning of the engine
            if (IsOnInheritedAccess(pair, rule))
            {
                if (CopiesTheParentsOwn(pair, rule))
                {
                    yield return (pair, rule, Inherited, rule.SourceField, null);
                }
            }
            else if (hasTarget && derivation.WhyNeverFilled(rule.TargetField, plan) is { } reason)
            {
                yield return (pair, rule, NeverFilled, null, reason);
            }

            if (hasTarget && orders[(rule.TargetField, rule.ExecutionOrder)] > 1)
            {
                yield return (pair, rule, SameOrder, null, null);
            }

            if (rule.MappingType is CreateTimeFieldMapping.MappingTypeCopy)
            {
                if (string.IsNullOrEmpty(rule.SourceField))
                {
                    yield return (pair, rule, NoSourceColumn, null, null);
                }
                else if (!plan.SourceColumns.ContainsKey(rule.SourceField))
                {
                    yield return (pair, rule, SourceColumnMissing, rule.SourceField, null);
                }
            }
            else if (rule.MappingType is CreateTimeFieldMapping.MappingTypeConcat or CreateTimeFieldMapping.MappingTypeTemplate)
            {
                foreach (var column in CreateTimeFieldMapping.CollectSourceColumns([rule])
                             .Where(column => AccessModelSourceColumns.Contains(column) || AccessModelSourceColumns.IsNeverCopied(pair.Source, column))
                             .Order(StringComparer.Ordinal))
                {
                    yield return (pair, rule, ReadsAccessColumn, column, null);
                }
            }
        }
    }

    /// <summary>Whether the rule is on the Access Permission of a table whose rows take theirs from the record they are filed under.</summary>
    private static bool IsOnInheritedAccess(FieldMappingPair pair, FieldMappingRuleEntity rule) =>
        rule.TargetField == RecordColumnSets.AccessPermissionColumn && RecordColumnSets.NarrowingRecordTables.Contains(pair.Target);

    private static bool CopiesTheParentsOwn(FieldMappingPair pair, FieldMappingRuleEntity rule) =>
        rule.MappingType is CreateTimeFieldMapping.MappingTypeCopy && rule.SourceField == RecordColumnSets.AccessPermissionColumn
        && pair.Plan.SourceColumns.ContainsKey(RecordColumnSets.AccessPermissionColumn);
}
