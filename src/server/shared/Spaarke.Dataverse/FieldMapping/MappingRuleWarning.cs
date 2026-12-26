namespace Spaarke.Dataverse.FieldMapping;

/// <summary>What the engine warned about one rule, as the rule and a code (<see cref="MappingRuleWarningCode"/>). Never a value.</summary>
/// <remarks><b>Component justification (CLAUDE.md §11).</b> Existing: the engine's warning texts, which a person reads. Extension: a report
/// that counts per rule would have to parse them. Cost of doing nothing: a load could not list the rules that cannot work.</remarks>
public readonly record struct MappingRuleWarning(Guid RuleId, string Code);

/// <summary>The codes of <see cref="MappingRuleWarning"/>, one per warning of <see cref="CreateTimeFieldMapping.ApplyFillOnly"/> but the one
/// about a protected target.</summary>
public static class MappingRuleWarningCode
{
    /// <summary>The rule names no target column.</summary>
    public const string NoTarget = "mapping_rule.no_target";

    /// <summary>The target is part of the regarding association, which no rule sets.</summary>
    public const string TargetIsRegarding = "mapping_rule.target_is_regarding";

    /// <summary>The rule's mapping type is none the engine knows.</summary>
    public const string UnknownMappingType = "mapping_rule.unknown_mapping_type";

    /// <summary>A Copy onto a lookup whose source value is not a lookup.</summary>
    public const string SourceIsNoLookup = "mapping_rule.source_is_no_lookup";

    /// <summary>A Default without a value.</summary>
    public const string NoDefaultValue = "mapping_rule.no_default_value";

    /// <summary>A Default whose value does not convert to the target's type.</summary>
    public const string DefaultDoesNotConvert = "mapping_rule.default_does_not_convert";

    /// <summary>A Concat or a Template onto a lookup.</summary>
    public const string ExpressionOntoLookup = "mapping_rule.expression_onto_lookup";

    /// <summary>A Concat or a Template without an expression.</summary>
    public const string NoExpression = "mapping_rule.no_expression";

    /// <summary>A part of the expression had no value on this source and was left blank. It says something of the source, not of the
    /// rule.</summary>
    public const string BlankPart = "mapping_rule.blank_part";

    /// <summary>An expression whose result does not convert to the target's type.</summary>
    public const string ResultDoesNotConvert = "mapping_rule.result_does_not_convert";

    /// <summary>The rule failed.</summary>
    public const string Failed = "mapping_rule.failed";
}
