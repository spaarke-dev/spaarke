using System.Text.Json;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse.Ip;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 024 (FR-15, design 5.7; decision recorded in <c>notes/decisions.md</c>): where the family numbering
/// pattern and scope are stored, and the read of them. One Dataverse environment variable, <see cref="DefinitionSchemaName"/>,
/// holds both as one JSON value, <c>{"pattern":"{client}-{type}{yyyy}-{seq:4}","scope":"client"}</c>, so the pair is read and
/// written together and is never half set. A firm that has set nothing gets <see cref="IpNumberPattern.Default"/>.
/// </summary>
/// <remarks>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: Dataverse environment variables (platform tables
/// <c>environmentvariabledefinition</c> and <c>environmentvariablevalue</c>) already hold the platform's per-environment settings;
/// no IP table holds a firm setting, and <c>sprk_ebillingsetting</c> is eBilling's. Extension: one new definition on that mechanism,
/// not a new table or column (the task's escalation trigger), written by task 027's admin endpoint and read here. Cost of doing
/// nothing: the pattern would be fixed in code, and a firm could never set its own docket numbering (FR-15).</para>
/// <para><b>Resolution.</b> The value row's <c>value</c> when it has one, else the definition's <c>defaultvalue</c>, else the code
/// default (no definition at all). A stored value that does not parse is an <see cref="Error"/>: the create is refused rather than
/// numbered by a pattern nobody chose, since a number never changes afterwards.</para>
/// <para>ADR-010: a static class; no DI registration. No live definition exists until the owner approves creating it (task 027's
/// set, or an import); until then every firm uses the default.</para>
/// </remarks>
internal static class IpNumberSettings
{
    /// <summary>The environment variable definition's schema name.</summary>
    internal const string DefinitionSchemaName = "sprk_IpFamilyNumbering";

    internal const string DefinitionTable = "environmentvariabledefinition";
    internal const string DefinitionIdColumn = "environmentvariabledefinitionid";
    internal const string SchemaNameColumn = "schemaname";
    internal const string DefaultValueColumn = "defaultvalue";
    internal const string ValueTable = "environmentvariablevalue";
    internal const string ValueColumn = "value";

    /// <summary>What a read came to: the pattern to number by, or why it could not be known (never both).</summary>
    internal readonly record struct Result(IpNumberPattern? Pattern, string? Error);

    /// <summary>Reads the firm's pattern and scope, or the default when none is set.</summary>
    internal static async Task<Result> ReadAsync(IpNumberReads reads, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(reads);

        var definitions = new QueryExpression(DefinitionTable) { ColumnSet = new ColumnSet(DefinitionIdColumn, DefaultValueColumn), TopCount = 1 };
        definitions.Criteria.AddCondition(SchemaNameColumn, ConditionOperator.Equal, DefinitionSchemaName);
        var found = await reads.Query(definitions, ct).ConfigureAwait(false);
        if (found?.Entities is not { Count: > 0 } rows)
            return new Result(IpNumberPattern.Default, null);

        var definition = rows[0];
        var definitionId = definition.Id != Guid.Empty ? definition.Id : definition.GetAttributeValue<Guid>(DefinitionIdColumn);
        var values = new QueryExpression(ValueTable) { ColumnSet = new ColumnSet(ValueColumn), TopCount = 1 };
        values.Criteria.AddCondition(DefinitionIdColumn, ConditionOperator.Equal, definitionId);
        var stored = (await reads.Query(values, ct).ConfigureAwait(false))?.Entities is { Count: > 0 } valueRows
            ? valueRows[0].GetAttributeValue<string>(ValueColumn)
            : null;

        var json = !string.IsNullOrWhiteSpace(stored) ? stored : definition.GetAttributeValue<string>(DefaultValueColumn);
        return string.IsNullOrWhiteSpace(json) ? new Result(IpNumberPattern.Default, null) : Parse(json);
    }

    /// <summary>Parses a stored value (<c>{"pattern":"…","scope":"firm|client|type"}</c>; a missing scope is the default scope).</summary>
    internal static Result Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return new Result(null, "the stored numbering setting is not a JSON object");

            string? pattern = null;
            string? scopeWord = null;
            foreach (var property in doc.RootElement.EnumerateObject())
            {
                if (property.Value.ValueKind != JsonValueKind.String)
                    continue;
                if (string.Equals(property.Name, "pattern", StringComparison.OrdinalIgnoreCase))
                    pattern = property.Value.GetString();
                else if (string.Equals(property.Name, "scope", StringComparison.OrdinalIgnoreCase))
                    scopeWord = property.Value.GetString();
            }

            var scope = scopeWord is null ? IpNumberPattern.DefaultScope : IpNumberPattern.ParseScope(scopeWord);
            if (scope is null)
                return new Result(null, $"the stored numbering scope '{scopeWord}' is not firm, client or type");

            return IpNumberPattern.Parse(pattern, scope.Value, out var parsed, out var error)
                ? new Result(parsed, null)
                : new Result(null, error);
        }
        catch (JsonException)
        {
            return new Result(null, "the stored numbering setting is not valid JSON");
        }
    }

    /// <summary>The stored value for <paramref name="pattern"/>: what <see cref="Parse"/> reads back (task 027 writes it).</summary>
    internal static string ToJson(IpNumberPattern pattern)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        return JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["pattern"] = pattern.Text,
            ["scope"] = IpNumberPattern.ScopeWord(pattern.Scope),
        });
    }
}
