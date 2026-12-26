using System.Globalization;
using System.Text.Json;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Ip;
using Spaarke.Dataverse.Ip.Registration;
using Sprk.Bff.Api.Infrastructure.Dataverse;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 022 (FR-08; design §5.4), task 028, split out of <see cref="IpFilingTypeReader"/> in task 029f: the
/// BFF's caller-side filing-type list read, over the caller's own Web API client (<see cref="IDataverseUserClient"/>). The parsing and the
/// by-id reads stay in <c>Spaarke.Dataverse</c> (<see cref="IpFilingTypeReader"/>), where a registry host's loaders use them.
/// </summary>
/// <remarks>
/// <b>Component justification (CLAUDE.md §11).</b> Existing: <see cref="IpFilingTypeReader"/> (moved, pure). Extension: this half needs
/// the BFF's user client, so it cannot move with it. Cost of doing nothing: the shared library would reference the BFF.
/// ADR-010: a static class; no DI registration. ADR-015: nothing here logs.
/// </remarks>
internal static class IpCallerFilingTypeReads
{
    /// <summary>The Web API entity set of the filing-type table (the list read below asks it directly).</summary>
    private const string FilingTypeEntitySet = "sprk_ipfilingtype_refs";

    private const string FilingTypeIdColumn = "sprk_ipfilingtype_refid";

    /// <summary>
    /// <see cref="IpFilingTypeReader.FilingTypeSiblings"/> as the caller (<paramref name="user"/>'s own client): one query of the filing-type table for
    /// the rows with this IP type, route and filing kind and a code that does not start with <see cref="IpFilingType.GenericPrefix"/>.
    /// Values come back in the caller reader's text form (a number or a yes/no as its invariant text). A failed or malformed answer is
    /// <c>null</c>. The rows' activity, hiddenness and office are decided in memory by <see cref="IpClassificationRules.GenericShadowed"/>.
    /// </summary>
    internal static IpFilingTypeReader.FilingTypeSiblings CallerSiblings(IDataverseUserClient user)
    {
        ArgumentNullException.ThrowIfNull(user);
        return async (ipType, route, filingKind, ct) =>
        {
            var url = $"{FilingTypeEntitySet}?$select={string.Join(",", IpFilingTypeReader.FilingTypeColumns)}"
                      + $"&$filter=sprk_iptype eq {ipType.ToString(CultureInfo.InvariantCulture)}"
                      + $" and sprk_route eq {route.ToString(CultureInfo.InvariantCulture)}"
                      + $" and sprk_filingkind eq {filingKind.ToString(CultureInfo.InvariantCulture)}"
                      + $" and not startswith(sprk_code,'{IpFilingType.GenericPrefix}')";
            var answer = await user.GetAsync(url, ct).ConfigureAwait(false);
            if (!answer.IsSuccess
                || answer.Body is not { ValueKind: JsonValueKind.Object } body
                || !body.TryGetProperty("value", out var rows) || rows.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            return ToEntities(rows, IpNumbering.FilingTypeTable, FilingTypeIdColumn, IpFilingTypeReader.FilingTypeColumns);
        };
    }

    /// <summary>
    /// Task 028: the rows of a caller's Web API list answer (<paramref name="rows"/>, the <c>value</c> array) as entities in the caller
    /// reader's text form: <paramref name="columns"/> only, a number or a yes/no as its invariant text, a lookup under its
    /// <c>_column_value</c> key. <c>null</c> when a row is malformed (no id): the caller fails closed. One conversion for the sibling
    /// read and the lookup endpoints, so the text form is defined once.
    /// </summary>
    internal static List<Entity>? ToEntities(JsonElement rows, string table, string idColumn, IEnumerable<string> columns)
    {
        var columnList = columns as IReadOnlyCollection<string> ?? columns.ToArray();
        var result = new List<Entity>();
        foreach (var row in rows.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object
                || !row.TryGetProperty(idColumn, out var idValue) || !Guid.TryParse(idValue.GetString(), out var id))
            {
                return null;
            }

            var entity = new Entity(table, id);
            foreach (var column in columnList)
            {
                entity[column] = row.TryGetProperty(column, out var value)
                    ? value.ValueKind switch
                    {
                        JsonValueKind.String => value.GetString(),
                        JsonValueKind.Number => value.GetRawText(),
                        JsonValueKind.True => "true",
                        JsonValueKind.False => "false",
                        _ => null,
                    }
                    : null;
            }

            result.Add(entity);
        }

        return result;
    }
}
