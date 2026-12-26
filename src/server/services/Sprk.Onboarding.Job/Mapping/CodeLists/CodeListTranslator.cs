using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Onboarding.Job.Mapping.Transforms;

namespace Sprk.Onboarding.Job.Mapping.CodeLists;

/// <summary>One target of a code list that Dataverse does not have. It holds a value of the definition: for the report, never a log.</summary>
/// <param name="List">The list's name.</param>
/// <param name="Target">The target value, or null when the fault is the list's target column.</param>
/// <param name="Reason">The reason in words, without the value.</param>
public sealed record CodeListError(string List, object? Target, string Reason);

/// <summary>A code list with its targets as a row takes them: a choice's <see cref="long"/>, or a reference row's id as text.</summary>
internal sealed record TranslatedCodeList(CodeList List, IReadOnlyDictionary<string, object> Values, object? Default);

/// <summary>
/// Checks the code lists of a definition against Dataverse and translates their targets, before any row is mapped (spec FR-07). It only
/// reads (FR-01). One definition per process: the job runs one stage and ends.
/// </summary>
public sealed class CodeListTranslator(IGenericEntityService dataverse, ILogger<CodeListTranslator> logger)
{
    private const int PageSize = 5000;

    private Dictionary<string, TranslatedCodeList>? _lists;

    /// <summary>Reads what the lists that a rule uses need. With one error no list is ready, so no row is mapped.</summary>
    /// <returns>Every error of every list; empty when the lists are ready.</returns>
    public async Task<IReadOnlyList<CodeListError>> PrepareAsync(MappingDefinition definition, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(definition);

        _lists = null;
        var errors = new List<CodeListError>();
        var tables = new Dictionary<string, IReadOnlyDictionary<string, ColumnMetadata>>(StringComparer.Ordinal);
        var lists = new Dictionary<string, TranslatedCodeList>(StringComparer.Ordinal);
        var used = definition.Entities.SelectMany(entity => entity.Fields)
            .Where(field => field.Rule.Function == CodeListFunction.FunctionName)
            .Select(field => (string)field.Rule.Arguments[1].Constant!)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal);

        foreach (var list in used.Select(name => definition.CodeLists[name]))
        {
            if (!tables.TryGetValue(list.Target.Table, out var columns))
            {
                tables[list.Target.Table] = columns = await dataverse.GetColumnMetadataAsync(list.Target.Table, ct).ConfigureAwait(false);
            }

            var targets = list.Values.Values.Append(list.Default).OfType<object>().Distinct().ToList();
            var translated = !columns.TryGetValue(list.Target.Column, out var column)
                ? Refused(list, $"The table '{list.Target.Table}' has no column '{list.Target.Column}'.")
                : list.Target.Kind == CodeListKind.Choice
                    ? Choices(list, column, targets, errors)
                    : await RowsAsync(list, column.LogicalName, targets, errors, ct).ConfigureAwait(false);

            lists[list.Name] = new TranslatedCodeList(
                list,
                list.Values.Where(value => translated.ContainsKey(value.Value))
                    .ToDictionary(value => value.Key, value => translated[value.Value], CodeList.KeyComparer(list.IgnoreCase)),
                list.Default is { } fallback ? translated.GetValueOrDefault(fallback) : null);
        }

        if (errors.Count > 0)
        {
            logger.LogWarning("Code lists refused: {ErrorCount} error(s) in {Lists}.",
                errors.Count, string.Join(", ", errors.Select(error => error.List).Distinct(StringComparer.Ordinal)));
            return errors;
        }

        _lists = lists;
        logger.LogInformation("Code lists ready: {ListCount} ({Lists}).", lists.Count, string.Join(", ", lists.Keys));
        return errors;

        Dictionary<object, object> Refused(CodeList list, string reason)
        {
            errors.Add(new CodeListError(list.Name, null, reason));
            return [];
        }
    }

    /// <summary>The list as a row takes it.</summary>
    /// <exception cref="InvalidOperationException"><see cref="PrepareAsync"/> has not made it ready.</exception>
    internal TranslatedCodeList Translated(string name) => _lists?.GetValueOrDefault(name)
        ?? throw new InvalidOperationException($"The code list '{name}' is used before it was checked against Dataverse.");

    private static Dictionary<object, object> Choices(CodeList list, ColumnMetadata column, List<object> targets, List<CodeListError> errors)
    {
        var translated = new Dictionary<object, object>();
        if (column.OptionValues is not { } options)
        {
            errors.Add(new CodeListError(list.Name, null, $"The column '{list.Target.Column}' of '{list.Target.Table}' has no option values."));
            return translated;
        }

        foreach (var target in targets)
        {
            if (target is long code && options.Any(option => option == code))
            {
                translated[target] = code;
            }
            else
            {
                errors.Add(new CodeListError(list.Name, target, target is long
                    ? $"A target of the list is no option of '{list.Target.Table}.{list.Target.Column}'."
                    : "A target of a choice list must be a whole number without quotes."));
            }
        }

        return translated;
    }

    /// <summary>Each target's one row. Inactive rows count: a record of the past may name a value that is no longer offered.</summary>
    private async Task<Dictionary<object, object>> RowsAsync(
        CodeList list, string column, List<object> targets, List<CodeListError> errors, CancellationToken ct)
    {
        var translated = new Dictionary<object, object>();
        if (targets.Count == 0)
        {
            return translated;
        }

        // Dataverse compares text without regard to case, so the rows are matched to the targets the same way.
        var rows = new Dictionary<string, List<Guid>>(StringComparer.OrdinalIgnoreCase);
        var query = new QueryExpression(list.Target.Table)
        {
            ColumnSet = new ColumnSet(column),
            PageInfo = new PagingInfo { PageNumber = 1, Count = PageSize },
        };
        query.Criteria.AddCondition(
            column, ConditionOperator.In, [.. targets.Select(target => TransformValues.Text(target)!).Distinct(StringComparer.OrdinalIgnoreCase)]);

        while (true)
        {
            var page = await dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
            foreach (var row in page.Entities)
            {
                if (row.GetAttributeValue<object>(column) is (string or IFormattable) and var value)
                {
                    var key = TransformValues.Text(value)!;
                    if (!rows.TryGetValue(key, out var ids))
                    {
                        rows[key] = ids = [];
                    }

                    ids.Add(row.Id);
                }
            }

            if (!page.MoreRecords)
            {
                break;
            }

            query.PageInfo.PageNumber++;
            query.PageInfo.PagingCookie = page.PagingCookie;
        }

        foreach (var target in targets)
        {
            var found = rows.GetValueOrDefault(TransformValues.Text(target)!);
            if (found is [var id])
            {
                translated[target] = id.ToString("D"); // ADR-044: bare and lower case
            }
            else
            {
                errors.Add(new CodeListError(list.Name, target,
                    $"{(found is null ? "No row" : "More than one row")} of '{list.Target.Table}' has a target of the list in '{column}'."));
            }
        }

        return translated;
    }
}
