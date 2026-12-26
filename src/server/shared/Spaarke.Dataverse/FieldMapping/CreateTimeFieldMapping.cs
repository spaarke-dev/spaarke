using System.Collections.Frozen;
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Invariants;

namespace Spaarke.Dataverse.FieldMapping;

/// <summary>
/// The pure half of create-time Field Mapping Framework application: given a profile's rules and the source record
/// already read, write each rule's value onto the new record's payload. No I/O — the calling creation service
/// (the BFF's <c>RecordCreationService</c>, step 3) owns the one profile read and the one
/// source read.
/// </summary>
/// <remarks>
/// <para><b>Moved to <c>Spaarke.Dataverse</c></b> from <c>Sprk.Bff.Api/Services/Dataverse/FieldMapping/</c> for the onboarding bulk
/// writer (spaarke-data-onboarding-r1 task 015 step 2), which lives in the job and cannot reference the BFF. The code is unchanged;
/// edits to it go to field-mapping-r1.</para>
///
/// <para>Extracted from the Office creation core (task 030 Step 9.5 review, CLAUDE.md §11.5; that core was deleted by
/// field mapping task 018c): the rule engine changes when the Field Mapping Framework changes, the creation service
/// changes when an entity's creation rules change — two reasons to change, so two files. Static, not a DI
/// registration (ADR-010). Public since task 015 step 2, so the BFF and the onboarding job can call it: no assembly boundary holds
/// the entry points any more; every call under <c>src/server/**</c> is held by <c>MappingSourceCallerMaskGuardTests</c>.</para>
///
/// <para><b>Semantics</b> mirror the former client engine (deleted in field-mapping-server-write-path-r1 task 035): rules in
/// <c>ExecutionOrder</c>; Copy (scalar + lookup), Default (literal), Concat / Template (one <c>{field}</c> resolver);
/// every failure a warning, never a throw; no <c>source == target</c> guard. <b>Server-side differences</b> (notes/030
/// §8), all because the SDK needs typed values where the client sends JSON: a Default literal is converted to the
/// target type's CLR type; a Copy into a Text/Memo target is rendered as text (option sets as their label, booleans
/// Yes/No, dates ISO-8601 — the push path's <c>TransformValue</c> conventions); a null source value is skipped rather
/// than copied as null (on a create that is the same outcome).</para>
///
/// <para><b>One entry point.</b> <see cref="ApplyFillOnly"/> is the FR-02 path: a column the caller supplied is never
/// overwritten (see <see cref="ApplyFillOnly"/> for the exact "not supplied" test), and a rule that targets the ADR-024
/// regarding pair or a resolver field is refused (FR-05(e), <see cref="RegardingPairAndResolverColumns"/>). It writes a
/// typed value — never a string — into a non-text target (DI-001 / #2124). The overwrite entry point (<c>Apply</c>, the
/// Office creation core's) went with that core (field mapping task 018c).</para>
/// </remarks>
public static class CreateTimeFieldMapping
{
    // Field Mapping Framework option-set integers (docs/architecture/SPAARKE-FIELD-MAPPING-FRAMEWORK.md).
    public const int MappingTypeCopy = 0;
    public const int MappingTypeDefault = 1;
    public const int MappingTypeConcat = 2;
    public const int MappingTypeTemplate = 3;
    public const int FieldTypeText = 0;
    public const int FieldTypeLookup = 1;
    public const int FieldTypeOptionSet = 2;
    public const int FieldTypeNumber = 3;
    public const int FieldTypeDateTime = 4;
    public const int FieldTypeBoolean = 5;
    public const int FieldTypeMemo = 6;

    /// <summary>
    /// The ADR-024 polymorphic regarding association a mapping rule may never write: the pair
    /// (<c>sprk_regardingrecordid</c> + <c>sprk_regardingrecordtype</c>, <see cref="RecordColumnSets.RegardingPairIdColumn"/> /
    /// <see cref="RecordColumnSets.RegardingPairTypeColumn"/>, pinned equal to the BFF's <c>SecureRootInheritance</c> constants by a BFF test) and the denormalised display resolver fields ADR-024 lists beside
    /// them (name, url, number — the same three <c>OwnedChildWrite</c> treats as the pair's display columns). The caller
    /// sets the pair; <c>CallerWriteAuthorization</c> checks it; a mapping rule that aimed at it could corrupt the
    /// association and its security filing (#1617).
    /// </summary>
    public static readonly FrozenSet<string> RegardingPairAndResolverColumns = new[]
    {
        RecordColumnSets.RegardingPairIdColumn,
        RecordColumnSets.RegardingPairTypeColumn,
        "sprk_regardingrecordname",
        "sprk_regardingrecordurl",
        "sprk_regardingrecordnumber",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// spaarke-ip-module-r1 task 034 (FR-20, rules engine D-DK-23; owner and rules engine agreed 2026-12-08,
    /// <c>projects/spaarke-ip-module-r1/notes/purpose-key-proposal.md</c>): the closed list of purposes a creating flow may name.
    /// A profile's <c>sprk_purposekey</c> holds one of these, or is blank (the general profile for its pair). The spelling is
    /// the shared contract: the IP fact contract's <c>purpose</c> and the rules engine's <c>CreateFamilyMembers</c> use the
    /// same codes. Adding a purpose is a change here.
    /// </summary>
    public static readonly IReadOnlySet<string> KnownPurposes = new[]
    {
        "paris-filing",
        "pct-national-entry",
        "pct-regional-entry",
        "ep-validation",
        "unitary-effect",
        "madrid-designation",
        "hague-designation",
        "divisional",
        "continuation",
        "continuation-in-part",
    }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>
    /// Task 034: the purpose a flow named, as its code (trimmed, lower case), when it is on <see cref="KnownPurposes"/>.
    /// <see langword="false"/> for anything else, an empty or whitespace value included: a named purpose is never ignored.
    /// </summary>
    public static bool TryNormalizePurpose(string? purpose, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? code)
    {
        code = purpose?.Trim().ToLowerInvariant();
        if (code is not null && KnownPurposes.Contains(code))
            return true;

        code = null;
        return false;
    }

    /// <summary>
    /// Task 034: the profile a create applies when its flow names <paramref name="purposeCode"/> (a code from
    /// <see cref="TryNormalizePurpose"/>), from the pair's purpose read: the first profile whose purpose key is that code; else
    /// the first whose purpose key is blank; else none (nothing is mapped, as for a pair with no profile). A profile with any
    /// other purpose key is never chosen. A flow that names no purpose never comes here: it reads the blank profile only.
    /// </summary>
    public static FieldMappingProfileEntity? SelectProfile(IEnumerable<FieldMappingProfileEntity> candidates, string purposeCode)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        FieldMappingProfileEntity? blank = null;
        foreach (var profile in candidates)
        {
            var key = profile.PurposeKey?.Trim();
            if (string.Equals(key, purposeCode, StringComparison.OrdinalIgnoreCase))
                return profile;
            if (string.IsNullOrEmpty(key))
                blank ??= profile;
        }

        return blank;
    }

    /// <summary>The <c>{field}</c> placeholder token shared by Concat and Template (one resolver serves both).</summary>
    private static readonly Regex PlaceholderPattern =
        new(@"\{([^{}]+)\}", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>
    /// The source columns every rule needs — each Copy rule's source field plus every Concat/Template placeholder —
    /// so the caller reads the source record ONCE (never once per rule).
    /// </summary>
    public static IReadOnlyCollection<string> CollectSourceColumns(IEnumerable<FieldMappingRuleEntity> rules)
    {
        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rule in rules)
        {
            if (rule.MappingType == MappingTypeCopy && !string.IsNullOrWhiteSpace(rule.SourceField))
            {
                columns.Add(rule.SourceField.Trim());
            }
            else if (rule.MappingType is MappingTypeConcat or MappingTypeTemplate)
            {
                foreach (var field in ExtractPlaceholderFields(rule.Expression))
                {
                    columns.Add(field);
                }
            }
        }

        return columns;
    }

    /// <summary>
    /// The FR-02 fill-only entry point: applies every rule, in <c>ExecutionOrder</c>, onto <paramref name="target"/>, but a
    /// mapped value is written only to a column the caller did not supply. A faulting rule never escapes (it becomes a
    /// warning); the supplied-column snapshot taken first is not guarded, which holds because every caller passes a plain
    /// set. <paramref name="target"/> is the
    /// caller's payload; what it holds when this method is
    /// entered is "supplied" (snapshotted once, so one rule's output never blocks another rule, and rules aimed at the
    /// same column keep their last-rule-wins order). "Not supplied" means exactly:
    /// <list type="bullet">
    /// <item>scalars (Text, Memo, Number, DateTime): absent, null, or an empty/whitespace string — the whitespace string is
    /// normalised to null (removed from the payload) so an unmapped column does not keep it;</item>
    /// <item>lookups: no bind — absent, null, or an <see cref="EntityReference"/> with an empty id;</item>
    /// <item>booleans and option sets: absent only — <c>false</c> and option value <c>0</c> are supplied.</item>
    /// </list>
    /// A supplied column is skipped silently (an expected outcome, never a warning). The target-type test uses the
    /// rule's <c>TargetFieldType</c>. A rule targeting the regarding pair or a resolver field is refused with one warning
    /// (FR-05(e)); a rule targeting one of <paramref name="protectedAttributes"/> is skipped with a warning.
    /// </summary>
    /// <param name="source">The source record, or null when it could not be read (Copy/Concat/Template then skip
    /// silently — the caller already recorded the single read-failure warning).</param>
    /// <param name="moneyAttributes">Target columns the caller knows are currency columns, or null. The rule's
    /// "Number" type cannot say Money (whole number, decimal and money are one type), and the SDK rejects a decimal in a
    /// money column, so a Default / Concat / Template into a Number target listed here is written as a
    /// <see cref="Money"/>.</param>
    /// <param name="mappedColumns">When given, every target column a rule WROTE is added to it (the rule's trimmed target
    /// field) — the explicit origin set the unified create carries from step 3 to its caller checks (task 014, FR-08): a
    /// column in it is "mapped", every other column of <paramref name="target"/> is the caller's. A supplied, guarded or
    /// skipped column is never added.</param>
    /// <param name="faultedColumns">When given, the target column of every rule that faulted is added to it (the empty string for a
    /// rule with no target), as <see cref="ApplyCopyOverwrite"/> does. The caller decides what a faulted rule means.</param>
    /// <param name="ruleWarnings">When given, receives each warning as the rule and a code (<see cref="MappingRuleWarningCode"/>), for a
    /// caller that reports rules and not texts. A protected target is not in it: what became of it is the caller's own answer.</param>
    /// <param name="writtenBy">When given, the id of the rule whose value each written column holds, by target column: the last one
    /// that wrote it (#4673).</param>
    public static void ApplyFillOnly(
        IEnumerable<FieldMappingRuleEntity> rules,
        Entity target,
        Entity? source,
        IReadOnlySet<string> protectedAttributes,
        List<string> warnings,
        ILogger logger,
        IReadOnlySet<string>? moneyAttributes = null,
        ISet<string>? mappedColumns = null,
        ISet<string>? faultedColumns = null,
        ICollection<MappingRuleWarning>? ruleWarnings = null,
        IDictionary<string, Guid>? writtenBy = null)
    {
        var ordered = InOrder(rules).ToList(); // the snapshot asks the rules in turn, so it follows the same order
        var callerSupplied = SnapshotSuppliedColumns(ordered, target, protectedAttributes);
        ApplyAll(ordered, target, source, protectedAttributes, warnings, logger, moneyAttributes, callerSupplied, mappedColumns, faultedColumns,
            ruleWarnings, writtenBy);
    }

    /// <summary>
    /// The push entry point (field-mapping-server-write-path-r1 task 040, FR-23): applies the COPY rules, in
    /// <c>ExecutionOrder</c>, onto <paramref name="target"/>, OVERWRITING what it holds — a push is the deliberate re-sync, so
    /// there is no supplied-column snapshot. It is the same <c>ApplyRule</c> the fill-only path runs, so a Copy value is
    /// computed by the same code on a create and on a push (the parity test pins it): the regarding pair and resolver
    /// fields and <paramref name="protectedAttributes"/> are refused with the same warnings, a null source value is skipped,
    /// a lookup source is copied as a reference, a Text/Memo target is rendered as text (option set label, Yes/No, ISO-8601).
    /// A rule of any other mapping type (Default, Concat, Template) is never applied: it is counted, not warned about and
    /// never an error. A faulting rule becomes a warning and never escapes.
    /// </summary>
    /// <param name="rules">The profile's rules; the caller has already chosen the sync mode it pushes.</param>
    /// <param name="target">The record being written; what it holds is overwritten by a mapped value.</param>
    /// <param name="source">The source record (typed), or null when it could not be read.</param>
    /// <param name="protectedAttributes">Target columns a rule may not write; such a rule is skipped with a warning.</param>
    /// <param name="warnings">Receives one warning per refused or failed rule (no exception text).</param>
    /// <param name="logger">Receives a faulting rule's detail.</param>
    /// <param name="mappedColumns">When given, every target column a rule WROTE (the rule's trimmed target field).</param>
    /// <param name="faultedColumns">When given, every target column whose rule THREW (logged to <paramref name="logger"/>), so a
    /// caller can tell a fault from a refusal.</param>
    /// <returns>How many rules were NOT Copy rules and so were not applied.</returns>
    public static int ApplyCopyOverwrite(
        IEnumerable<FieldMappingRuleEntity> rules,
        Entity target,
        Entity? source,
        IReadOnlySet<string> protectedAttributes,
        List<string> warnings,
        ILogger logger,
        ISet<string>? mappedColumns = null,
        ISet<string>? faultedColumns = null)
    {
        var notCopy = 0;
        var copyRules = new List<FieldMappingRuleEntity>();
        foreach (var rule in rules)
        {
            if (rule.MappingType == MappingTypeCopy)
                copyRules.Add(rule);
            else
                notCopy++;
        }

        ApplyAll(copyRules, target, source, protectedAttributes, warnings, logger, moneyAttributes: null,
            callerSupplied: new HashSet<string>(StringComparer.OrdinalIgnoreCase), written: mappedColumns, faulted: faultedColumns);
        return notCopy;
    }

    /// <summary>DI-071 (#4657): by Execution Order, then by rule id, so which rule counts does not follow the order they were read in.
    /// The push and its preview (FieldMappingEndpoints, FieldMappingPushFamily) and a bulk load sort the same way.</summary>
    private static IEnumerable<FieldMappingRuleEntity> InOrder(IEnumerable<FieldMappingRuleEntity> rules) =>
        rules.OrderBy(r => r.ExecutionOrder).ThenBy(r => r.Id);

    private static void ApplyAll(
        IEnumerable<FieldMappingRuleEntity> rules,
        Entity target,
        Entity? source,
        IReadOnlySet<string> protectedAttributes,
        List<string> warnings,
        ILogger logger,
        IReadOnlySet<string>? moneyAttributes,
        IReadOnlySet<string> callerSupplied,
        ISet<string>? written,
        ISet<string>? faulted = null,
        ICollection<MappingRuleWarning>? ruleWarnings = null,
        IDictionary<string, Guid>? writtenBy = null)
    {
        foreach (var rule in InOrder(rules))
        {
            var wrote = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                ApplyRule(rule, target, source, protectedAttributes, warnings, moneyAttributes, callerSupplied, wrote, ruleWarnings);
            }
            catch (Exception ex)
            {
                // One bad rule never aborts the rest and never escapes. The user-facing warning deliberately
                // carries no exception text; the detail goes to the log.
                logger.LogWarning(ex,
                    "[RECORD-CREATE] Field-mapping rule {RuleId} ({SourceField} -> {TargetField}) threw; skipped.",
                    rule.Id, rule.SourceField, rule.TargetField);
                warnings.Add($"Field-mapping rule \"{rule.SourceField}\" -> \"{rule.TargetField}\" failed and was skipped.");
                ruleWarnings?.Add(new MappingRuleWarning(rule.Id, MappingRuleWarningCode.Failed));
                faulted?.Add(rule.TargetField?.Trim() ?? string.Empty);
            }

            foreach (var column in wrote)
            {
                written?.Add(column);
                if (writtenBy is not null)
                    writtenBy[column] = rule.Id;
            }
        }
    }

    /// <summary>
    /// The columns the caller supplied, per the FR-02 "not supplied" definition, among the columns the rules target.
    /// Whitespace-only scalar strings are removed from <paramref name="target"/> (normalised to null). Guarded targets
    /// (pair, resolver, protected) are left untouched — those rules are refused whatever the caller sent.
    /// </summary>
    private static HashSet<string> SnapshotSuppliedColumns(
        IReadOnlyList<FieldMappingRuleEntity> rules, Entity target, IReadOnlySet<string> protectedAttributes)
    {
        var supplied = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rule in rules)
        {
            var column = rule.TargetField?.Trim();
            if (string.IsNullOrWhiteSpace(column)
                || RegardingPairAndResolverColumns.Contains(column)
                || protectedAttributes.Contains(column)
                || !target.Attributes.TryGetValue(column, out var value))
            {
                continue; // blank/guarded target, or the column is absent: not supplied
            }

            switch (rule.TargetFieldType)
            {
                case FieldTypeLookup:
                    if (value is EntityReference { Id: var id } && id != Guid.Empty)
                    {
                        supplied.Add(column);
                    }

                    break;

                case FieldTypeOptionSet:
                case FieldTypeBoolean:
                    supplied.Add(column); // absent only: a present false / 0 is a value the caller chose
                    break;

                default: // Text, Memo, Number, DateTime
                    if (value is string text && string.IsNullOrWhiteSpace(text))
                    {
                        target.Attributes.Remove(column); // empty/whitespace → null → not supplied
                    }
                    else if (value is not null)
                    {
                        supplied.Add(column);
                    }

                    break;
            }
        }

        return supplied;
    }

    private static void ApplyRule(
        FieldMappingRuleEntity rule,
        Entity target,
        Entity? source,
        IReadOnlySet<string> protectedAttributes,
        List<string> warnings,
        IReadOnlySet<string>? moneyAttributes,
        IReadOnlySet<string> callerSupplied,
        ISet<string>? written,
        ICollection<MappingRuleWarning>? ruleWarnings)
    {
        // Rule fields come off the Dataverse wire through a mapper, so `required` is not a runtime guarantee here.
        var targetField = rule.TargetField?.Trim();
        if (string.IsNullOrWhiteSpace(targetField))
        {
            warnings.Add($"Field-mapping rule \"{rule.Name}\" has no target field; skipped.");
            ruleWarnings?.Add(new MappingRuleWarning(rule.Id, MappingRuleWarningCode.NoTarget));
            return;
        }

        // The unified service (task 014) takes the pair from the caller; the Office adapter derives it before the create.
        if (RegardingPairAndResolverColumns.Contains(targetField))
        {
            // FR-05(e) / ADR-024: the regarding pair and resolver fields are the caller's to set and the write path's to
            // check. One warning per refused rule, naming the rule and the target; refused even if the caller supplied it.
            warnings.Add(
                $"Field-mapping rule \"{rule.Name}\" targeting \"{targetField}\" was skipped: that field is part of the "
                + "regarding association and is set by the caller, never by a field-mapping rule.");
            ruleWarnings?.Add(new MappingRuleWarning(rule.Id, MappingRuleWarningCode.TargetIsRegarding));
            return;
        }

        if (protectedAttributes.Contains(targetField))
        {
            // Deliberately does NOT claim the server sets the field: it does not set either number (both are left to
            // the planned on-create numbering component), so "is set by the server when a record is created" was
            // false for precisely the load-bearing attribute. "Managed by" is true of all three protected targets.
            warnings.Add(
                $"Field-mapping rule targeting \"{targetField}\" was skipped: that field is managed by the server and "
                + "cannot be set by a field-mapping rule.");
            return;
        }

        if (callerSupplied.Contains(targetField))
        {
            return; // fill-only: the caller's value wins — an expected outcome, no warning
        }

        var isMoney = moneyAttributes is not null && moneyAttributes.Contains(targetField);

        switch (rule.MappingType)
        {
            case MappingTypeCopy:
                ApplyCopy(rule, targetField, target, source, warnings, written, ruleWarnings);
                return;

            case MappingTypeDefault:
                ApplyDefault(rule, targetField, target, warnings, isMoney, written, ruleWarnings);
                return;

            case MappingTypeConcat:
            case MappingTypeTemplate:
                ApplyExpression(rule, targetField, target, source, warnings, isMoney, written, ruleWarnings);
                return;

            default:
                warnings.Add(
                    $"Field-mapping rule for \"{targetField}\" has an unknown mapping type ({rule.MappingType}); skipped.");
                ruleWarnings?.Add(new MappingRuleWarning(rule.Id, MappingRuleWarningCode.UnknownMappingType));
                return;
        }
    }

    private static void ApplyCopy(
        FieldMappingRuleEntity rule, string targetField, Entity target, Entity? source, List<string> warnings, ISet<string>? written,
        ICollection<MappingRuleWarning>? ruleWarnings)
    {
        var sourceField = rule.SourceField?.Trim();
        if (source is null || string.IsNullOrEmpty(sourceField))
        {
            return; // no source read (its single warning is already recorded) or a rule with no source field
        }

        // The SDK omits null attributes, so "absent" means "the source record has no value" — the normal case (e.g.
        // only one attorney assigned). Nothing to copy; skip silently, as the client does for an empty lookup.
        if (!source.Attributes.TryGetValue(sourceField, out var value) || value is null)
        {
            return;
        }

        if (rule.TargetFieldType == FieldTypeLookup)
        {
            if (value is EntityReference reference && reference.Id != Guid.Empty)
            {
                target[targetField] = new EntityReference(reference.LogicalName, reference.Id);
                written?.Add(targetField);
                return;
            }

            warnings.Add($"Copy rule \"{sourceField}\" -> \"{targetField}\" skipped: the source value is not a lookup.");
            ruleWarnings?.Add(new MappingRuleWarning(rule.Id, MappingRuleWarningCode.SourceIsNoLookup));
            return;
        }

        target[targetField] = rule.TargetFieldType is FieldTypeText or FieldTypeMemo
            ? ToText(value, source, sourceField)
            : value;
        written?.Add(targetField);
    }

    private static void ApplyDefault(
        FieldMappingRuleEntity rule, string targetField, Entity target, List<string> warnings, bool isMoney, ISet<string>? written,
        ICollection<MappingRuleWarning>? ruleWarnings)
    {
        if (string.IsNullOrEmpty(rule.DefaultValue))
        {
            warnings.Add($"Default rule for \"{targetField}\" skipped: it has no default value.");
            ruleWarnings?.Add(new MappingRuleWarning(rule.Id, MappingRuleWarningCode.NoDefaultValue));
            return;
        }

        if (!TryConvertLiteral(rule.DefaultValue, rule.TargetFieldType, isMoney, out var converted))
        {
            warnings.Add($"Default rule for \"{targetField}\" skipped: its value cannot be written to a field of that type.");
            ruleWarnings?.Add(new MappingRuleWarning(rule.Id, MappingRuleWarningCode.DefaultDoesNotConvert));
            return;
        }

        target[targetField] = converted;
        written?.Add(targetField);
    }

    private static void ApplyExpression(
        FieldMappingRuleEntity rule, string targetField, Entity target, Entity? source, List<string> warnings, bool isMoney,
        ISet<string>? written, ICollection<MappingRuleWarning>? ruleWarnings)
    {
        var label = rule.MappingType == MappingTypeConcat ? "Concat" : "Template";

        if (rule.TargetFieldType == FieldTypeLookup)
        {
            warnings.Add($"{label} rule for \"{targetField}\" skipped: a format string cannot set a lookup.");
            ruleWarnings?.Add(new MappingRuleWarning(rule.Id, MappingRuleWarningCode.ExpressionOntoLookup));
            return;
        }

        if (string.IsNullOrEmpty(rule.Expression))
        {
            warnings.Add($"{label} rule for \"{targetField}\" skipped: it has no expression.");
            ruleWarnings?.Add(new MappingRuleWarning(rule.Id, MappingRuleWarningCode.NoExpression));
            return;
        }

        if (ExtractPlaceholderFields(rule.Expression).Count > 0 && source is null)
        {
            return; // the single source-read warning is already recorded
        }

        var unresolved = new List<string>();
        var resolved = PlaceholderPattern.Replace(rule.Expression, match =>
        {
            var field = match.Groups[1].Value.Trim();
            if (source is not null && source.Attributes.TryGetValue(field, out var value) && value is not null)
            {
                return ToText(value, source, field);
            }

            unresolved.Add(field);
            return string.Empty; // never leave the literal token in the record
        });

        foreach (var field in unresolved)
        {
            warnings.Add(
                $"{label} rule for \"{targetField}\": \"{{{field}}}\" has no value on the related record and was left blank.");
            ruleWarnings?.Add(new MappingRuleWarning(rule.Id, MappingRuleWarningCode.BlankPart));
        }

        if (rule.TargetFieldType is FieldTypeText or FieldTypeMemo)
        {
            target[targetField] = resolved;
            written?.Add(targetField);
            return;
        }

        // DI-001 / #2124: a non-text, non-lookup target needs the SDK's typed value, never the resolved string. Same
        // conversion (and same conventions) as a Default literal; a result that does not convert is skipped with one
        // warning rather than written as a string Dataverse would reject at create.
        if (!TryConvertLiteral(resolved, rule.TargetFieldType, isMoney, out var converted))
        {
            warnings.Add($"{label} rule for \"{targetField}\" skipped: its result cannot be written to a field of that type.");
            ruleWarnings?.Add(new MappingRuleWarning(rule.Id, MappingRuleWarningCode.ResultDoesNotConvert));
            return;
        }

        target[targetField] = converted;
        written?.Add(targetField);
    }

    private static IReadOnlyList<string> ExtractPlaceholderFields(string? expression)
    {
        if (string.IsNullOrEmpty(expression))
        {
            return Array.Empty<string>();
        }

        return PlaceholderPattern.Matches(expression)
            .Select(match => match.Groups[1].Value.Trim())
            .Where(field => field.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    /// <summary>
    /// Text rendering for Text/Memo targets and placeholders — the push path's <c>TransformValue</c> conventions
    /// (ISO-8601 dates, Yes/No booleans), with option sets rendered as their label when Dataverse returned one.
    /// </summary>
    private static string ToText(object value, Entity source, string field)
    {
        if (value is OptionSetValue or OptionSetValueCollection
            && source.FormattedValues.TryGetValue(field, out var label)
            && !string.IsNullOrEmpty(label))
        {
            return label;
        }

        return value switch
        {
            string text => text,
            OptionSetValue option => option.Value.ToString(CultureInfo.InvariantCulture),
            Money money => money.Value.ToString(CultureInfo.InvariantCulture),
            EntityReference reference => reference.Name ?? reference.Id.ToString("D"),
            DateTime date => date.ToString("o", CultureInfo.InvariantCulture),
            bool flag => flag ? "Yes" : "No",
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString() ?? string.Empty
        };
    }

    /// <summary>
    /// Converts a Default-rule literal (or a Concat/Template result bound for a non-text target) to the CLR type the
    /// SDK requires for the target field type. Returns false
    /// (the rule is skipped with a warning) rather than writing a value Dataverse would reject.
    /// </summary>
    private static bool TryConvertLiteral(string literal, int targetFieldType, bool money, out object? converted)
    {
        var trimmed = literal.Trim();
        converted = null;

        switch (targetFieldType)
        {
            case FieldTypeLookup:
                return false; // a literal cannot bind a lookup

            case FieldTypeOptionSet:
                if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var option))
                {
                    converted = new OptionSetValue(option);
                    return true;
                }

                return false;

            case FieldTypeNumber:
                if (money)
                {
                    // A currency column takes a Money (the SDK rejects a decimal there); it has no whole-number form.
                    if (decimal.TryParse(trimmed, NumberStyles.Number, CultureInfo.InvariantCulture, out var amount))
                    {
                        converted = new Money(amount);
                        return true;
                    }

                    return false;
                }

                if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var whole))
                {
                    converted = whole;
                    return true;
                }

                if (decimal.TryParse(trimmed, NumberStyles.Number, CultureInfo.InvariantCulture, out var fractional))
                {
                    converted = fractional;
                    return true;
                }

                return false;

            case FieldTypeDateTime:
                if (DateTime.TryParse(
                        trimmed,
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal,
                        out var date))
                {
                    converted = date;
                    return true;
                }

                return false;

            case FieldTypeBoolean:
                if (bool.TryParse(trimmed, out var flag))
                {
                    converted = flag;
                    return true;
                }

                if (trimmed is "1" || trimmed.Equals("yes", StringComparison.OrdinalIgnoreCase))
                {
                    converted = true;
                    return true;
                }

                if (trimmed is "0" || trimmed.Equals("no", StringComparison.OrdinalIgnoreCase))
                {
                    converted = false;
                    return true;
                }

                return false;

            default: // Text, Memo, and any unrecognised type → the literal as written (client behaviour)
                converted = literal;
                return true;
        }
    }
}
