namespace Spaarke.Dataverse.Invariants;

/// <summary>
/// Contract row 9 on the bulk path (spaarke-data-onboarding-r1 task 015 slice 4c): a row of a search-indexed table whose source
/// names a search-index column (<see cref="RecordColumnSets.SearchIndexColumns"/>) is rejected, on Create and Update alike.
/// </summary>
/// <remarks>
/// <para><b>Refuse, where the single path drops (agreed with uac-r2 and field-mapping-r1, 2026-12-21).</b> The BFF's single path
/// drops a client or mapped value for these columns and logs <c>client_search_index_dropped</c>; it reads the same set
/// (<c>RecordTableRules.SearchIndexColumnOf</c>). The registry has no drop (checks never change a row), and on a migration a
/// value can only reach these columns through a mapping rule that targets them, so a silent drop would hide a wrong mapping.
/// Refusing it at validate or preview, where nothing is written, surfaces it once, and the mapping is fixed.</para>
/// <para><b>Every key form.</b> Each judged column is normalised with <see cref="ServerOwnedColumnRule.NormalizeColumn"/>, the
/// normaliser row 1 uses, then trimmed: the plain name, the navigation property's <c>@odata.bind</c>
/// (<c>sprk_AI_Search_Index@odata.bind</c>), the read form <c>_sprk_ai_search_index_value</c>, any case and any padding all name
/// the column. (Through the registry a non-canonical key is refused on its shape first,
/// <see cref="RecordInvariantRegistry.NonCanonicalColumnCode"/>; this check refuses every form on its own too.)</para>
/// <para><b>What it judges.</b> The columns row 1 judges (<see cref="InvariantRow.JudgedColumns"/>, or
/// <see cref="ServerOwnedColumnsCheck.JudgedColumnsOf"/> outside the registry): the payload's keys in payload order, then any
/// declared column the row does not carry, in ordinal order. An Update is judged on its payload: the stored row's index is the
/// indexing pipeline's and is not this write's. A key a derivation proposed is not the source's, so the registry refuses it itself,
/// with this check's code, whatever the derivation declares (<see cref="RecordInvariantRegistry"/>, slice 4d-1).</para>
/// <para><b>The mapping rule is not known here.</b> The decision names the column only. The onboarding job attaches the mapping
/// rule that produced the value from the row's lineage when it reports the refusal.</para>
/// <para><b>Order.</b> <see cref="Order"/> 220, after rows 1 (200) and 2 (210): a column an earlier row refuses keeps its code.</para>
/// <para><b>Code.</b> <see cref="ServerOnlyCode"/>, with the normalised column. The reason names the column, never a value.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: the BFF's drop (<c>RecordTableRules.WithoutSearchIndex</c> and
/// its siblings) and <see cref="ServerOwnedColumnsCheck"/> (row 1, whose shape this copies). Extension: the drop changes the row and
/// lives in the BFF, which the job cannot reference; row 1's rule is the BFF's step 2 and does not hold these columns. Cost of doing
/// nothing: the bulk path would write the index columns the single path never lets a client or a mapping write.</para>
/// </remarks>
public sealed class SearchIndexColumnsCheck : IRowCheck
{
    /// <summary>The invariant's name (contract §4 row 9, "the search index has no client writer").</summary>
    public const string InvariantName = "SearchIndexServerOnly";

    /// <summary>Its position among a table's checks: after row 2 (<see cref="AccessColumnsCheck.Order"/>).</summary>
    public const int Order = 220;

    /// <summary>The refusal code for a row naming a search-index column.</summary>
    public const string ServerOnlyCode = "invariant.I-5.search_index_server_only";

    private readonly string _table;

    /// <summary>The check for <paramref name="table"/>, a search-indexed table.</summary>
    /// <param name="table">The table the check is registered for.</param>
    public SearchIndexColumnsCheck(string table)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        _table = table;
    }

    /// <inheritdoc />
    public string Name => InvariantName;

    /// <inheritdoc />
    public CheckResult Check(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs)
    {
        ArgumentNullException.ThrowIfNull(row);

        foreach (var column in JudgedInOrder(row))
        {
            var normalized = ServerOwnedColumnRule.NormalizeColumn(column).Trim();
            if (RecordColumnSets.SearchIndexColumns.Contains(normalized))
            {
                return CheckResult.Reject(ServerOnlyCode, normalized,
                    $"Column '{normalized}' of a {_table} is set only by Spaarke's indexing; remove the mapping that targets it.", isLasting: true);
            }
        }

        return CheckResult.Accept;
    }

    /// <summary>
    /// The columns to judge, in order: <see cref="InvariantRow.JudgedColumns"/> (or <see cref="ServerOwnedColumnsCheck.JudgedColumnsOf"/>
    /// outside the registry), those the row carries first in payload order, then any it does not carry, in ordinal order.
    /// </summary>
    private static List<string> JudgedInOrder(InvariantRow row)
    {
        var judged = row.JudgedColumns ?? ServerOwnedColumnsCheck.JudgedColumnsOf(row);
        var named = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in row.Row.Attributes.Keys)
        {
            if (key?.Trim() is { Length: > 0 } trimmed && judged.Contains(trimmed) && seen.Add(trimmed))
            {
                named.Add(trimmed);
            }
        }

        named.AddRange(judged.Where(column => !seen.Contains(column)).Order(StringComparer.Ordinal));
        return named;
    }
}
