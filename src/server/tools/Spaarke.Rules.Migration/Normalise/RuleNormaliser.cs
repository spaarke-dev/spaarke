using System.Globalization;

namespace Spaarke.Rules.Migration.Normalise;

/// <summary>A signed offset read from the outcome rows: months (<c>M</c>) or days (<c>D</c>) from a base field. Negative means before the base.</summary>
public sealed record Offset(string? BaseField, char Unit, long Amount);

/// <summary>A condition with its names resolved from the lookups.</summary>
public sealed record NormalisedCondition(long Id, string Field, string Operator, string? Value, string ValueType)
{
    /// <summary>True for the literal null in any of its legacy spellings (<c>Null</c>, <c>NULL</c>, <c>null</c>).</summary>
    public bool IsNullLiteral => Value is "Null" or "NULL" or "null";

    /// <summary>True for the two spellings the legacy rules compare with (<c>Null</c>, <c>NULL</c>).</summary>
    public bool IsNullLiteralStrict => Value is "Null" or "NULL";
}

/// <summary>
/// One record per legacy rule (spike plan step 1): trigger, tests, the labels it creates, the base,
/// due and final-due offsets with units, status writes and the free text kept for pattern checks.
/// Offsets come from <c>tblOutcomes</c>, the only complete source; <c>CalcCode</c> is parsed
/// separately as a cross-check (<see cref="CalcCodeCrossCheck"/>).
/// </summary>
public sealed class NormalisedRule
{
    public required LegacyRule Rule { get; init; }

    public long Id => Rule.Id;

    public required IReadOnlySet<long> Triggers { get; init; }

    public required IReadOnlyList<NormalisedCondition> Conditions { get; init; }

    public required ParsedConditionFormat Format { get; init; }

    public required IReadOnlyList<LegacyOutcome> Outcomes { get; init; }

    /// <summary>Outcome type 2.</summary>
    public required IReadOnlyList<LegacyOutcome> NewTasks { get; init; }

    /// <summary>Outcome type 1.</summary>
    public required IReadOnlyList<LegacyOutcome> NewActions { get; init; }

    /// <summary>Outcome type 3.</summary>
    public required IReadOnlyList<LegacyOutcome> Updates { get; init; }

    /// <summary>Outcome type 5.</summary>
    public required IReadOnlyList<LegacyOutcome> IpUpdates { get; init; }

    /// <summary>Update-task outcomes on a label the rule does not itself create (they act on another task).</summary>
    public required IReadOnlyList<LegacyOutcome> OtherUpdates { get; init; }

    /// <summary>The cleaned labels of the tasks this rule creates.</summary>
    public required IReadOnlySet<string> CreatedLabels { get; init; }

    public Offset? Base { get; init; }

    public Offset? Due { get; init; }

    public Offset? Final { get; init; }

    /// <summary>The offset of each Update IPRight outcome (null where the row carries no numeric offset).</summary>
    public required IReadOnlyList<Offset?> IpUpdateOffsets { get; init; }

    /// <summary>Lower-cased notes plus literal outcome values. In memory only: never written to a report.</summary>
    public required string FreeText { get; init; }

    public IReadOnlyList<string> ConditionFields { get; init; } = [];
}

/// <summary>Builds the <see cref="NormalisedRule"/> records (spike plan step 1).</summary>
public static class RuleNormaliser
{
    public const long OutcomeNewAction = 1;
    public const long OutcomeNewTask = 2;
    public const long OutcomeUpdateTask = 3;
    public const long OutcomeUpdateIpRight = 5;

    public const long ValueTypeExactField = 1;
    public const long ValueTypeExactValue = 2;
    public const long ValueTypeToday = 4;

    public static IReadOnlyList<NormalisedRule> Normalise(LegacyDataSet data)
    {
        var conditionsByRule = data.Conditions.GroupBy(c => c.RuleId).ToDictionary(g => g.Key, g => g.OrderBy(c => c.Id).ToArray());
        var outcomesByRule = data.Outcomes.GroupBy(o => o.RuleId).ToDictionary(g => g.Key, g => g.OrderBy(o => o.Id).ToArray());
        var lookups = data.Lookups;

        var rules = new List<NormalisedRule>(data.Rules.Count);
        foreach (var rule in data.Rules)
        {
            var conditions = conditionsByRule.GetValueOrDefault(rule.Id) ?? [];
            var outcomes = outcomesByRule.GetValueOrDefault(rule.Id) ?? [];

            var normalisedConditions = conditions
                .Select(c => new NormalisedCondition(
                    c.Id, lookups.FieldName(c.FieldId), lookups.OperatorName(c.OperatorId), c.Value, lookups.ValueTypeName(c.ValueTypeId)))
                .ToArray();

            var newTasks = outcomes.Where(o => o.OutcomeTypeId == OutcomeNewTask).ToArray();
            var newActions = outcomes.Where(o => o.OutcomeTypeId == OutcomeNewAction).ToArray();
            var updates = outcomes.Where(o => o.OutcomeTypeId == OutcomeUpdateTask).ToArray();
            var ipUpdates = outcomes.Where(o => o.OutcomeTypeId == OutcomeUpdateIpRight).ToArray();
            var created = newTasks.Select(o => Text.Clean(o.Label)).ToHashSet(StringComparer.Ordinal);
            var otherUpdates = updates.Where(o => !created.Contains(Text.Clean(o.Label))).ToArray();

            Offset? baseOffset = null;
            Offset? dueOffset = null;
            Offset? finalOffset = null;
            foreach (var outcome in outcomes)
            {
                if (outcome.FieldId is null or 0)
                {
                    continue;
                }

                if (outcome.OutcomeTypeId is not (OutcomeNewTask or OutcomeUpdateTask))
                {
                    continue;
                }

                var target = lookups.FieldName(outcome.FieldId).Split('.')[^1];
                switch (target)
                {
                    case "Base Date" when baseOffset is null:
                        baseOffset = OffsetOf(outcome, lookups);
                        break;
                    case "Due Date" when dueOffset is null:
                        dueOffset = OffsetOf(outcome, lookups);
                        break;
                    case "Final Due Date" when finalOffset is null:
                        finalOffset = OffsetOf(outcome, lookups);
                        break;
                }
            }

            var literalValues = outcomes.Where(o => o.ValueTypeId == ValueTypeExactValue).Select(o => Text.Clean(o.Value));
            var freeText = Text.Clean((rule.Notes ?? string.Empty) + " " + string.Join(' ', literalValues)).ToLowerInvariant();

            rules.Add(new NormalisedRule
            {
                Rule = rule,
                Triggers = new SortedSet<long>(rule.TriggerIds),
                Conditions = normalisedConditions,
                Format = ParsedConditionFormat.Parse(rule.ConditionFormat, conditions.Length),
                Outcomes = outcomes,
                NewTasks = newTasks,
                NewActions = newActions,
                Updates = updates,
                IpUpdates = ipUpdates,
                OtherUpdates = otherUpdates,
                CreatedLabels = created,
                Base = baseOffset,
                Due = dueOffset,
                Final = finalOffset,
                IpUpdateOffsets = ipUpdates.Select(o => OffsetOf(o, lookups)).ToArray(),
                FreeText = freeText,
                ConditionFields = normalisedConditions.Select(c => c.Field).ToArray(),
            });
        }

        return rules;
    }

    /// <summary>
    /// The offset in an outcome row, or null. Only "Exact Field" rows carry one: the value is the
    /// number and <c>BaseFieldValueType</c> gives the unit and direction (8 next months, 6 next days,
    /// 7 last months, 5 last days). Years are always written as months in the legacy data.
    /// </summary>
    public static Offset? OffsetOf(LegacyOutcome outcome, LegacyLookups lookups)
    {
        if (outcome.ValueTypeId != ValueTypeExactField)
        {
            return null;
        }

        (char Unit, int Sign)? unit = outcome.BaseFieldValueTypeId switch
        {
            8 => ('M', 1),
            6 => ('D', 1),
            7 => ('M', -1),
            5 => ('D', -1),
            _ => null,
        };

        var first = (outcome.Value ?? string.Empty)
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault();
        if (first is null
            || !long.TryParse(first, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number)
            || unit is null)
        {
            return null;
        }

        var baseField = outcome.BaseFieldId is { } id and not 0 ? lookups.FieldName(id) : null;
        return new Offset(baseField, unit.Value.Unit, number * unit.Value.Sign);
    }
}
