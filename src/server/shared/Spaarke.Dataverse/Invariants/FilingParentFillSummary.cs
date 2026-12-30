using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.FieldMapping;

namespace Spaarke.Dataverse.Invariants;

/// <summary>Rows a load refuses for their field mapping, by why. For a rule that writes a choice or a linked record as text whose label or
/// name was not there, <paramref name="SourceColumn"/> names that column of the source and <paramref name="Column"/> is null, so the rows are
/// one group per source column.</summary>
public readonly record struct FilingParentRefusal(string Table, string Code, string? Column, string? SourceColumn);

/// <summary>
/// Adds up <see cref="FilingParentFill"/>s for a report: before the approval, after a load, and when a batch is verified
/// (spaarke-data-onboarding-r1 task 015 slice 4d-4). It holds counts by table, column, rule and code: no value and no record's id.
/// </summary>
/// <remarks>
/// <para>Pure, and for one caller at a time.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: <see cref="FilingParentFill"/>, one row's answer, which holds values.
/// Extension: a report must not keep one per row. Cost of doing nothing: three reports would each add up the same answers.</para>
/// </remarks>
public sealed class FilingParentFillSummary
{
    /// <summary>The tables of people and firms.</summary>
    private static readonly HashSet<string> PartyTables =
        new(["contact", "sprk_organization", "account", "systemuser"], StringComparer.OrdinalIgnoreCase);

    private readonly Dictionary<(string, FilingParentFillState, string?), int> _rows = [];
    private readonly Dictionary<(string, MappedTargetOutcome), int> _targets = [];
    private readonly Dictionary<(string, Guid, string, string), int> _securedCopies = [];
    private readonly Dictionary<FilingParentRefusal, int> _refused = [];
    private readonly Dictionary<(string, string, string), int> _parties = [];
    private readonly Dictionary<(string, MappingRuleWarning), int> _ruleWarnings = [];

    /// <summary>Every row, by what its mapping came to and, when it gets nothing, why.</summary>
    public IReadOnlyDictionary<(string Table, FilingParentFillState State, string? Reason), int> Rows => _rows;

    /// <summary>What became of each target column: filled, already present, or left out, by reason. Refused rows are not in it.</summary>
    public IReadOnlyDictionary<(string Table, MappedTargetOutcome Outcome), int> Targets => _targets;

    /// <summary>The values copied from a field-secured column of the source.</summary>
    public IReadOnlyDictionary<(string Table, Guid RuleId, string SourceColumn, string TargetColumn), int> SecuredCopies => _securedCopies;

    /// <summary>The refused rows.</summary>
    public IReadOnlyDictionary<FilingParentRefusal, int> Refused => _refused;

    /// <summary>The people and firms the rows get, by column and the table they are of: every filled lookup to a contact, an organization, an
    /// account or a user, whatever its column is called.</summary>
    public IReadOnlyDictionary<(string Table, string Column, string PartyTable), int> PeopleAndFirms => _parties;

    /// <summary>What the engine warned about each rule.</summary>
    public IReadOnlyDictionary<(string Table, MappingRuleWarning Warning), int> RuleWarnings => _ruleWarnings;

    /// <summary>Adds what one row of <paramref name="table"/> gets.</summary>
    public void Add(string table, FilingParentFill fill)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        ArgumentNullException.ThrowIfNull(fill);
        table = table.Trim().ToLowerInvariant();
        Count(_rows, (table, fill.State, fill.Reason));
        foreach (var warning in fill.RuleWarnings.Distinct())
        {
            Count(_ruleWarnings, (table, warning));
        }

        if (FieldMappingFromFilingParentCheck.CodeOf(fill.State) is { } code)
        {
            Count(_refused, new FilingParentRefusal(
                table, code, fill.SourceColumnWithoutText is null ? fill.Column : null, fill.SourceColumnWithoutText));
            return;
        }

        foreach (var outcome in fill.Targets)
        {
            Count(_targets, (table, outcome));
        }

        foreach (var copy in fill.SecuredCopies)
        {
            foreach (var column in copy.SourceColumns)
            {
                Count(_securedCopies, (table, copy.RuleId, column, copy.TargetColumn));
            }
        }

        foreach (var (column, value) in fill.Fill)
        {
            if (value is EntityReference party && PartyTables.Contains(party.LogicalName))
            {
                Count(_parties, (table, column, party.LogicalName.ToLowerInvariant()));
            }
        }
    }

    private static void Count<TKey>(Dictionary<TKey, int> counts, TKey key)
        where TKey : notnull => counts[key] = counts.GetValueOrDefault(key) + 1;
}
