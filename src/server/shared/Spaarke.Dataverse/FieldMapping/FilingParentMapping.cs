using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Invariants;

namespace Spaarke.Dataverse.FieldMapping;

/// <summary>
/// What <see cref="FilingParentMapping.PlanFill"/> works from. Every member is required: a caller states each answer, and none has a
/// default that could stand in for a check it did not make.
/// </summary>
public sealed record FilingParentMappingInput
{
    /// <summary>The row's table.</summary>
    public required string Table { get; init; }

    /// <summary>The row as it is now (or, on a create, the row to be created). Never changed.</summary>
    public required Entity Row { get; init; }

    /// <summary>The source's table: some of its columns are never copied (<see cref="AccessModelSourceColumns.NeverCopied"/>).</summary>
    public required string SourceTable { get; init; }

    /// <summary>The source row as read, with at least the plan's copyable columns (<see cref="FilingParentMapping.PlanSource"/>).</summary>
    public required Entity Source { get; init; }

    /// <summary>The profile's active rules. <see cref="FilingParentMapping.PlanFill"/> puts each in normal form
    /// (<see cref="MappingColumnRules.NormalizedRule"/>).</summary>
    public required IReadOnlyList<FieldMappingRuleEntity> Rules { get; init; }

    /// <summary>The source table's column metadata.</summary>
    public required IReadOnlyDictionary<string, ColumnMetadata> SourceColumns { get; init; }

    /// <summary>The row's table's column metadata.</summary>
    public required IReadOnlyDictionary<string, ColumnMetadata> TargetColumns { get; init; }

    /// <summary>What the values are written with.</summary>
    public required MappedValueOperation Operation { get; init; }

    /// <summary>The columns the caller never fills, each with its reason. They add to the fixed floor; nothing takes a column out of
    /// it. An empty map is an answer; leaving the member out does not compile.</summary>
    public required IReadOnlyDictionary<string, string> AlsoNeverFill { get; init; }

    /// <summary>What the caller did about the columns that give somebody access: they are in <see cref="AlsoNeverFill"/>, or why they
    /// need not be. <see cref="FilingParentMapping.PlanFill"/> refuses to run when it does not fit the table and the operation, or when a
    /// column of the canonical list is missing that has to be there.</summary>
    public required ConferringColumns Conferring { get; init; }

    /// <summary>The columns the caller's own app-only refusal refuses, each with its code. Reported whether or not the row holds a
    /// value.</summary>
    public required IReadOnlyDictionary<string, string> AlsoRefused { get; init; }

    /// <summary>The columns that file a row of this table, beyond the shared lists.</summary>
    public required IReadOnlySet<string> AlsoFilingColumns { get; init; }

    /// <summary>Whether the row is an email document. A document whose own columns say it is one is one, whatever this says.</summary>
    public required bool IsEmailDocument { get; init; }

    /// <summary>Whether the source's data may be copied into the row (<see cref="MappingSourceCopyRule.Decide"/>).</summary>
    public required MappingSourceCopyDecision CopyDecision { get; init; }

    /// <summary>The source's Access Permission (<see cref="MappingSourceAccessRule.AccessOf"/>).</summary>
    public required MappingSourceAccess SourceAccess { get; init; }

    /// <summary>Whether the row is Restricted.</summary>
    public required bool RowIsRestricted { get; init; }
}

/// <summary>What happened to one rule target.</summary>
public enum MappedTargetState
{
    /// <summary>A value is to be filled (<see cref="FilingParentMappingResult.Fill"/>).</summary>
    Filled,

    /// <summary>The row holds a value already, and keeps it.</summary>
    AlreadyPresent,

    /// <summary>Nothing is filled (<see cref="MappedTargetOutcome.Reason"/>).</summary>
    LeftOut,
}

/// <summary>One rule target's outcome; <see cref="Reason"/> is set for <see cref="MappedTargetState.LeftOut"/> only.</summary>
public readonly record struct MappedTargetOutcome(string Column, MappedTargetState State, string? Reason = null);

/// <summary>A filled target whose rule read field-secured source columns. Never carries a value.</summary>
public sealed record SecuredSourceCopy(Guid RuleId, IReadOnlyList<string> SourceColumns, string TargetColumn);

/// <summary>What <see cref="FilingParentMapping.PlanFill"/> answered.</summary>
/// <param name="Fill">The values to fill, each in the type its column takes.</param>
/// <param name="Targets">Each distinct rule target's outcome, in ordinal order.</param>
/// <param name="SecuredCopies">The filled targets copied from a field-secured source column, in rule order.</param>
/// <param name="AccessModelColumns">The access-model source columns the rules name, which are not copied.</param>
/// <param name="FaultedTargets">The target of every rule that faulted (the empty string for a rule with no target).</param>
public sealed record FilingParentMappingResult(
    IReadOnlyDictionary<string, object> Fill,
    IReadOnlyList<MappedTargetOutcome> Targets,
    IReadOnlyList<SecuredSourceCopy> SecuredCopies,
    IReadOnlyList<string> AccessModelColumns,
    IReadOnlySet<string> FaultedTargets)
{
    /// <summary>The value of each target left out because its column does not take it (<see cref="MappedValueFit"/>), as the rules made
    /// it. A load asks whether a part of the metadata that was not stated is the only reason; Repair does not read it. Never logged.</summary>
    internal IReadOnlyDictionary<string, object> Misfits { get; init; } = new Dictionary<string, object>();

    /// <summary>The engine's warnings as rule and code, beside the texts <see cref="FilingParentMapping.PlanFill"/> adds.</summary>
    internal IReadOnlyList<MappingRuleWarning> RuleWarnings { get; init; } = [];
}

/// <summary>Which source columns a mapping may read and copy.</summary>
/// <param name="Copyable">The columns to read and copy, or <c>null</c> when the metadata does not say whether
/// <paramref name="UnknownColumn"/> is field-secured: nothing is mapped.</param>
/// <param name="CopiedSecured">Those of <paramref name="Copyable"/> that are field-secured.</param>
/// <param name="AccessModelColumns">The access-model columns the rules name; neither read nor copied.</param>
/// <param name="AccessModelTargets">The targets of the rules that name one, in ordinal order.</param>
/// <param name="AppliedRules">The rules to apply: every rule but those that read a column that is never copied from the source's table.</param>
/// <param name="UnknownColumn">The column the metadata does not describe, or <c>null</c>.</param>
public sealed record FilingParentSourcePlan(
    IReadOnlyList<string>? Copyable,
    IReadOnlyList<string> CopiedSecured,
    IReadOnlyList<string> AccessModelColumns,
    IReadOnlyList<string> AccessModelTargets,
    IReadOnlyList<FieldMappingRuleEntity> AppliedRules,
    string? UnknownColumn);

/// <summary>
/// The pure middle of filling a row's empty columns from the record it is filed under: the engine
/// (<see cref="CreateTimeFieldMapping.ApplyFillOnly"/>) and every rule about what of its answer may be written. Moved from Repair's
/// mapping step (<c>RecordCreationService.RepairMappingAsync</c>), which reads, calls this and turns the answer into its report,
/// warnings and logs (data-onboarding task 015 slice 4d-4).
/// </summary>
/// <remarks>
/// <para><b>What the caller owns.</b> Every read; that the source is the row's own filing parent, one of the parents its owner was
/// decided over; and the answers in <see cref="FilingParentMappingInput"/>. A secure source and a Restricted one map nothing here
/// too, whatever the caller did before.</para>
/// <para><b>The fixed floor</b> (<see cref="MappingFloor"/>) is inside: a caller can add columns that are never filled, and cannot take
/// one out.</para>
/// <para><b>No I/O, and no value is ever logged.</b> The logger is the engine's (one line per faulted rule: ids and column names).</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: <c>RepairMappingAsync</c>, in the BFF and bound to one stored row at a
/// time. Extension: its decisions move here and it stays the reader and reporter. Cost of doing nothing: the bulk load would carry a
/// second set of mapping write rules.</para>
/// </remarks>
public static class FilingParentMapping
{
    /// <summary>
    /// The source columns to read and copy. The source is the row's own filing parent, so a field-secured column of it is copied too,
    /// except an access-model column (<see cref="AccessModelSourceColumns"/>), field-secured or not (#4409). A column the table does not
    /// have is left out. Metadata that does not say whether a mapped column is secured maps nothing. A rule that reads a column that is never
    /// copied from <paramref name="sourceTable"/> is not applied; the other rules are planned without it.
    /// </summary>
    public static FilingParentSourcePlan PlanSource(
        string sourceTable, IReadOnlyList<FieldMappingRuleEntity> rules, IReadOnlyDictionary<string, ColumnMetadata> sourceColumns)
    {
        ArgumentNullException.ThrowIfNull(sourceTable);
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(sourceColumns);

        var (applied, refused) = AccessModelSourceColumns.SplitNeverCopied(sourceTable, rules);
        var answer = MappingColumnRules.CopyableSourceColumns(sourceColumns, CreateTimeFieldMapping.CollectSourceColumns(applied));
        if (answer.Copyable is not { } copyable)
            return new FilingParentSourcePlan(null, [], [], [], applied, answer.UnknownColumn);

        var notCopied = copyable.Concat(answer.Secured).Where(AccessModelSourceColumns.Contains)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var copiedSecured = answer.Secured.Where(c => !AccessModelSourceColumns.Contains(c)).ToArray();
        var copiedUnsecured = copyable.Where(c => !AccessModelSourceColumns.Contains(c)).ToArray();
        var notCopiedSet = new HashSet<string>(notCopied, StringComparer.OrdinalIgnoreCase);
        var targets = AccessModelSourceColumns.TargetsOf(
            refused.Concat(applied.Where(r => CreateTimeFieldMapping.CollectSourceColumns([r]).Any(notCopiedSet.Contains))));
        var neverCopied = CreateTimeFieldMapping.CollectSourceColumns(refused).Where(c => AccessModelSourceColumns.IsNeverCopied(sourceTable, c));
        return new FilingParentSourcePlan(
            [.. copiedUnsecured, .. copiedSecured], copiedSecured, [.. notCopied, .. neverCopied], targets, applied, null);
    }

    /// <summary>
    /// Fills the row's empty columns from the source, by the rules. Fill-only: a value the row holds is never replaced.
    /// </summary>
    /// <remarks>
    /// Per rule target, in this order: the app-only refusal; an email document's record link; a column that is never filled; a value
    /// that would file the row; a blank text; a value its column cannot take; else filled. An error the engine catches faults one rule;
    /// any other propagates, and the caller then maps nothing.
    /// </remarks>
    /// <param name="input">What the caller read and decided.</param>
    /// <param name="warnings">Receives the engine's warnings.</param>
    /// <param name="logger">The engine's logger.</param>
    /// <exception cref="InvalidOperationException">The caller left an access-conferring column out where it may not
    /// (<see cref="ConferringColumns"/>). Nothing was read or mapped; the message names the table and the columns.</exception>
    public static FilingParentMappingResult PlanFill(FilingParentMappingInput input, List<string> warnings, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(warnings);
        ArgumentNullException.ThrowIfNull(logger);

        // Names are compared with the row's and the floor's, so they are put in their logical form here, whoever calls.
        input = input with
        {
            Table = input.Table.Trim().ToLowerInvariant(),
            Rules = [.. input.Rules.Select(MappingColumnRules.NormalizedRule)],
        };

        if (!input.Conferring.Fits(input.Table, input.Operation))
        {
            throw new InvalidOperationException(
                $"The columns that give access must be named to map into a {input.Table} with this operation; nothing was mapped.");
        }

        if (input.Conferring.MissingFrom(input.Table, input.AlsoNeverFill.Keys) is { Count: > 0 } missing)
        {
            throw new InvalidOperationException(
                $"The columns of a {input.Table} that are never filled do not name {string.Join(", ", missing)}, which give access; nothing "
                + "was mapped.");
        }

        var columns = input.Rules
            .Select(r => r.TargetField?.Trim())
            .Where(c => !string.IsNullOrEmpty(c))
            .Select(c => c!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.Ordinal)
            .ToArray();

        var plan = PlanSource(input.SourceTable, input.Rules, input.SourceColumns);
        if (plan.Copyable is not { } copyable)
            return NothingMapped(columns, FieldMappingReason.SourceMetadataUnavailable, plan);
        if (input.CopyDecision.Verdict != MappingSourceCopyVerdict.Allowed)
            return NothingMapped(columns, FieldMappingReason.SourceSecure, plan);
        if (!MappingSourceAccessRule.MayCopyInto(input.SourceAccess, input.RowIsRestricted))
            return NothingMapped(columns, FieldMappingReason.SourceRestricted, plan);

        var target = new Entity(input.Table, input.Row.Id);
        foreach (var (column, value) in input.Row.Attributes)
            target[column] = value;

        // The caller's columns and reasons first, then the floor: nothing the caller passes takes a floor column out.
        var neverFilled = new Dictionary<string, string>(input.AlsoNeverFill, StringComparer.OrdinalIgnoreCase);
        foreach (var column in columns)
        {
            if (MappingFloor.ProtectedReason(input.Table, column) is { } reason)
                neverFilled.TryAdd(column, reason);
        }

        // Only the columns that may be copied reach the engine. #2124: the row's Money columns, so a Default or an expression into one
        // is written as a Money.
        var written = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var faulted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ruleWarnings = new List<MappingRuleWarning>();
        var writtenBy = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
        CreateTimeFieldMapping.ApplyFillOnly(
            plan.AppliedRules, target, MappingColumnRules.CopyableSource(input.Source, copyable),
            new HashSet<string>(neverFilled.Keys, StringComparer.OrdinalIgnoreCase), warnings, logger,
            moneyAttributes: MappingColumnRules.MoneyColumns(input.TargetColumns), mappedColumns: written, faultedColumns: faulted,
            ruleWarnings: ruleWarnings, writtenBy: writtenBy);

        var refused = new Dictionary<string, string>(input.AlsoRefused, StringComparer.OrdinalIgnoreCase);
        var isEmailDocument = input.IsEmailDocument || EmailDocumentMappingRule.IsEmailDocument(input.Row);
        var fill = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        var misfits = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        var outcomes = new List<MappedTargetOutcome>(columns.Length);
        foreach (var column in columns)
        {
            // Fill-only does not make a refused write safe (filling an empty document link changes who sees the document), so this is
            // the answer even where the row holds a value.
            if ((refused.TryGetValue(column, out var code) ? code : MappingFloor.Refusal(input.Table, column)) is { } refusal)
            {
                outcomes.Add(new MappedTargetOutcome(column, MappedTargetState.LeftOut, refusal));
                continue;
            }

            if (EmailDocumentMappingRule.Refuses(input.Table, column, isEmailDocument))
            {
                outcomes.Add(PresentOr(input.Row, column, FieldMappingReason.ValueEmailDocumentLink));
                continue;
            }

            if (neverFilled.TryGetValue(column, out var never))
            {
                outcomes.Add(PresentOr(input.Row, column, never));
                continue;
            }

            if (!written.Contains(column) || !target.Attributes.TryGetValue(column, out var value) || value is null)
            {
                outcomes.Add(PresentOr(input.Row, column, FieldMappingReason.NoValue));
                continue;
            }

            if (WouldFileTheRow(input.Table, column, value, input.AlsoFilingColumns.Contains(column)))
            {
                outcomes.Add(new MappedTargetOutcome(column, MappedTargetState.LeftOut, FieldMappingReason.ValueWouldRefile));
                continue;
            }

            if (value is string text && string.IsNullOrWhiteSpace(text))
            {
                // NFR-03: a blank mapped string is no value; written, it would read as unset again.
                outcomes.Add(new MappedTargetOutcome(column, MappedTargetState.LeftOut, FieldMappingReason.NoValue));
                continue;
            }

            var (unfit, columnValue) = MappedValueFit.Check(input.TargetColumns, column, value, input.Operation);
            if (unfit is not null || columnValue is null)
            {
                // A value Dataverse would refuse is left out, so it cannot fail the whole write.
                misfits[column] = value;
                outcomes.Add(new MappedTargetOutcome(
                    column, MappedTargetState.LeftOut, unfit ?? FieldMappingReason.ValueTypeMismatch));
                continue;
            }

            fill[column] = columnValue;
            outcomes.Add(new MappedTargetOutcome(column, MappedTargetState.Filled));
        }

        return new FilingParentMappingResult(
            fill, outcomes, SecuredCopiesOf(plan.AppliedRules, plan.CopiedSecured, fill, writtenBy), plan.AccessModelColumns, faulted)
        { Misfits = misfits, RuleWarnings = ruleWarnings };
    }

    /// <summary>
    /// Whether writing <paramref name="value"/> to <paramref name="column"/> would file the row under a record: a filing or ownership
    /// lookup of the table, an I-1 stamp column, or a lookup to an ownership-parent table that does not merely cite it.
    /// </summary>
    /// <param name="table">The row's table.</param>
    /// <param name="column">The column.</param>
    /// <param name="value">The value.</param>
    /// <param name="isFilingColumn">Whether the caller's own lists say the column files the row. It adds to the shared lists.</param>
    public static bool WouldFileTheRow(string table, string column, object value, bool isFilingColumn)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(column);
        return isFilingColumn
               || IsFilingColumn(table, column)
               || CoreAncestorTaxonomy.CoreAncestorLookups.Any(
                   l => string.Equals(l.LookupAttribute, column, StringComparison.OrdinalIgnoreCase))
               || (value is EntityReference reference
                   && OwnershipParents.Contains(reference.LogicalName)
                   && !OwnershipParents.IsCitation(table, column, reference.LogicalName));
    }

    /// <summary>Whether the shared lists say <paramref name="column"/> files a row of an onboarding table; false for another table.</summary>
    internal static bool IsFilingColumn(string table, string column) =>
        (RecordFilingLookups.ByTable.TryGetValue(table, out var filing) && Names(filing, column))
        || (OwnershipLookups.ByTable.TryGetValue(table, out var ownership)
            && Names(ownership, column)
            && !OwnershipLookups.IsSecureOnly(table, column))
        || (string.Equals(table, RecordColumnSets.DocumentTable, StringComparison.OrdinalIgnoreCase)
            && string.Equals(column, RecordFilingLookups.DocumentCurrentVersionColumn, StringComparison.OrdinalIgnoreCase));

    private static bool Names(IReadOnlyList<(string Column, string Target)> lookups, string column) =>
        lookups.Any(l => string.Equals(l.Column, column, StringComparison.OrdinalIgnoreCase));

    private static FilingParentMappingResult NothingMapped(string[] columns, string reason, FilingParentSourcePlan plan) =>
        new(new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase),
            [.. columns.Select(c => new MappedTargetOutcome(c, MappedTargetState.LeftOut, reason))],
            [], plan.AccessModelColumns, new HashSet<string>(StringComparer.OrdinalIgnoreCase));

    private static MappedTargetOutcome PresentOr(Entity row, string column, string reason) =>
        HoldsValue(row, column)
            ? new MappedTargetOutcome(column, MappedTargetState.AlreadyPresent)
            : new MappedTargetOutcome(column, MappedTargetState.LeftOut, reason);

    /// <summary>FR-02 "supplied", for the outcome: a value that is not blank text and not an unbound lookup. Public: Repair asks the same
    /// question of an IP right's columns (spaarke-ip-module-r1 DEF-31).</summary>
    public static bool HoldsValue(Entity row, string column) =>
        row.Attributes.TryGetValue(column, out var value) && value switch
        {
            null => false,
            string text => !string.IsNullOrWhiteSpace(text),
            EntityReference reference => reference.Id != Guid.Empty,
            _ => true,
        };

    /// <summary>Task 067 (C7): each filled target copied from a field-secured column, by the rule whose value it holds (#4673).</summary>
    private static List<SecuredSourceCopy> SecuredCopiesOf(
        IReadOnlyList<FieldMappingRuleEntity> rules, IReadOnlyList<string> copiedSecured, Dictionary<string, object> fill,
        Dictionary<string, Guid> writtenBy)
    {
        var copies = new List<SecuredSourceCopy>();
        if (copiedSecured.Count == 0)
            return copies;

        var securedColumns = new HashSet<string>(copiedSecured, StringComparer.OrdinalIgnoreCase);
        foreach (var rule in rules)
        {
            if (rule.TargetField?.Trim() is not { Length: > 0 } targetColumn || !fill.ContainsKey(targetColumn)
                || !writtenBy.TryGetValue(targetColumn, out var writer) || writer != rule.Id)
            {
                continue;
            }

            var secured = CreateTimeFieldMapping.CollectSourceColumns([rule]).Where(securedColumns.Contains).ToArray();
            if (secured.Length > 0)
                copies.Add(new SecuredSourceCopy(rule.Id, secured, targetColumn));
        }

        return copies;
    }
}
