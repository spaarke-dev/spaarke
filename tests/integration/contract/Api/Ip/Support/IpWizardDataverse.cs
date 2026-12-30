using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;

namespace Sprk.Bff.Api.Tests.Shared.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 036: the caller's Dataverse client (<see cref="IDataverseUserClient"/>, the module boundary ADR-038 allows to
/// mock) over in-memory tables, for the family-wizard preview. It answers the list reads the preview sends (<c>$select</c> plus a
/// <c>$filter</c> of <c>and</c>-joined <c>eq</c>/<c>ne</c> clauses) the way Dataverse answers a caller: only the rows the caller can read
/// (<see cref="Hidden"/> is the rows they cannot). Every read waits <see cref="Latency"/> (a realistic round trip for the timing test).
/// Any write fails the test and is counted, so a test can prove the preview writes nothing.
/// </summary>
/// <remarks>Seeded from the real reference data (<c>scripts/seed-data/reference/</c>) so the filing types the preview proposes are the
/// production rules' answer.</remarks>
public sealed class IpWizardDataverse : IDataverseUserClient
{
    private static readonly Dictionary<string, string> IdColumns = new(StringComparer.Ordinal)
    {
        ["sprk_ipfilingtype_refs"] = "sprk_ipfilingtype_refid",
        ["sprk_countryregion_refs"] = "sprk_countryregion_refid",
        ["sprk_iplinktype_refs"] = "sprk_iplinktype_refid",
        ["sprk_iprights"] = "sprk_iprightid",
        ["sprk_iprightlinks"] = "sprk_iprightlinkid",
        ["sprk_ipinventorlinks"] = "sprk_ipinventorlinkid",
        ["sprk_ipownerships"] = "sprk_ipownershipid",
    };

    private readonly Dictionary<string, List<JsonObject>> _tables = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    private IpWizardDataverse()
    {
        foreach (var set in IdColumns.Keys)
            _tables[set] = [];
    }

    /// <summary>Every read path, in order.</summary>
    public List<string> Reads { get; } = [];

    /// <summary>Every write attempted (there must be none).</summary>
    public List<string> Writes { get; } = [];

    /// <summary>The ids of rows the caller cannot read (any table): left out of every answer, as Dataverse does.</summary>
    public HashSet<Guid> Hidden { get; } = [];

    /// <summary>Columns of a row, by their Web API names, that are empty in the caller's answer though they hold a value.</summary>
    public HashSet<(Guid Row, string Column)> EmptyForTheCaller { get; } = [];

    /// <summary>The table whose read as the application fails.</summary>
    public string? FailAppRead { get; set; }

    /// <summary>The wait before every answer.</summary>
    public TimeSpan Latency { get; set; } = TimeSpan.Zero;

    /// <summary>When set, a read of an entity set that starts with this answers with this failure.</summary>
    public (string EntitySet, DataverseUserResponse Answer)? FailRead { get; set; }

    /// <summary>A client over the seeded filing types, offices and link types, plus any extra office codes (national, PCT members).</summary>
    public static IpWizardDataverse WithSeed(params string[] extraNationalPctOffices)
    {
        var client = new IpWizardDataverse();
        var reference = Path.Combine(FindRoot(), "scripts", "seed-data", "reference");
        client._tables["sprk_ipfilingtype_refs"].AddRange(SeedRows(Path.Combine(reference, "sprk_ipfilingtype_ref.json")));
        client._tables["sprk_countryregion_refs"].AddRange(SeedRows(Path.Combine(reference, "sprk_countryregion_ref.json")));
        client._tables["sprk_iplinktype_refs"].AddRange(SeedRows(Path.Combine(reference, "sprk_iplinktype_ref.json")));
        foreach (var code in extraNationalPctOffices)
        {
            if (client.Rows("sprk_countryregion_refs").Any(r => r["sprk_st3code"]?.GetValue<string>() == code))
                continue;
            client.Add("sprk_countryregion_refs", new JsonObject
            {
                ["sprk_countryregion_refid"] = Guid.NewGuid().ToString(),
                ["sprk_st3code"] = code,
                ["sprk_officekind"] = 100000000,
                ["sprk_treatypct"] = true,
            });
        }

        return client;
    }

    /// <summary>The repository root (the folder holding <c>scripts/seed-data/reference</c>).</summary>
    public static string FindRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "scripts", "seed-data", "reference")))
                return dir.FullName;
        }

        throw new DirectoryNotFoundException("scripts/seed-data/reference not found above " + AppContext.BaseDirectory);
    }

    public List<JsonObject> Rows(string entitySet) => _tables[entitySet];

    public void Add(string entitySet, JsonObject row) => _tables[entitySet].Add(row);

    /// <summary>The id of the row of <paramref name="entitySet"/> whose <paramref name="column"/> is <paramref name="value"/>.</summary>
    public Guid IdOf(string entitySet, string column, string value) =>
        Guid.Parse(_tables[entitySet].Single(r => r[column]?.ToString() == value)[IdColumns[entitySet]]!.GetValue<string>());

    /// <summary>Adds a right and returns its id.</summary>
    public Guid AddRight(
        Guid familyId, string filingTypeCode, string officeCode, Guid? parentId = null, long lifecycle = 659490001, string? filingBatch = null,
        string? memberKey = null, Guid? id = null)
    {
        var rightId = id ?? Guid.NewGuid();
        Add("sprk_iprights", new JsonObject
        {
            ["sprk_iprightid"] = rightId.ToString(),
            ["sprk_name"] = "A confidential invention title",
            ["sprk_applicationnumber"] = "PCT/US2026/000200",
            ["_sprk_familyid_value"] = familyId.ToString(),
            ["_sprk_filingtypeid_value"] = IdOf("sprk_ipfilingtype_refs", "sprk_code", filingTypeCode).ToString(),
            ["_sprk_officeid_value"] = IdOf("sprk_countryregion_refs", "sprk_st3code", officeCode).ToString(),
            ["_sprk_parentrightid_value"] = parentId?.ToString(),
            ["sprk_iptype"] = 659490000,
            ["sprk_lifecycle"] = lifecycle,
            ["sprk_filingbatchid"] = filingBatch,
            ["sprk_wizardmemberkey"] = memberKey,
        });
        return rightId;
    }

    /// <summary>Every reference-data read the application made (task 037b K7: filing types and offices are read as the app), by table.</summary>
    public List<string> AppReads { get; } = [];

    /// <summary>
    /// Task 037b (uac-r2 b2a review K7): the APPLICATION's Dataverse over the same in-memory reference tables. It answers the preview's
    /// reference reads (a <see cref="QueryExpression"/> of the filing-type or office table with Equal and NotNull conditions) with every
    /// matching row, <see cref="Hidden"/> or not: the application is not the caller. Numbers come back as <see cref="long"/>, yes/no as
    /// <see cref="bool"/>, text as <see cref="string"/>. Anything else it is asked answers as the default (Moq, loose).
    /// </summary>
    public IGenericEntityService AsApp()
    {
        var app = new Mock<IGenericEntityService>(MockBehavior.Loose);
        app.Setup(a => a.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression query, CancellationToken _) =>
            {
                var set = query.EntityName + "s";
                lock (_gate)
                    AppReads.Add(query.EntityName);
                if (FailRead is { } fail && set.StartsWith(fail.EntitySet, StringComparison.Ordinal))
                    throw new InvalidOperationException("The application's read failed (test).");
                if (query.EntityName == FailAppRead)
                    throw new InvalidOperationException("The application's read failed (test).");
                var idColumn = IdColumns[set];
                var answer = new EntityCollection();
                List<JsonObject> snapshot;
                lock (_gate)
                    snapshot = [.. _tables[set]];
                foreach (var row in snapshot.Where(r => query.Criteria.Conditions.All(c => AppMatches(r, c))))
                {
                    var entity = new Entity(query.EntityName, Guid.Parse(row[idColumn]!.GetValue<string>()));
                    foreach (var column in query.ColumnSet.Columns)
                    {
                        if (row[column] is JsonValue value)
                            entity[column] = ClrOf(value);
                        else if (row[$"_{column}_value"] is JsonValue lookup)
                            entity[column] = new EntityReference(column, Guid.Parse(lookup.GetValue<string>()));
                    }

                    answer.Entities.Add(entity);
                }

                return answer;
            });
        return app.Object;
    }

    private static bool AppMatches(JsonObject row, ConditionExpression condition)
    {
        var actual = row[condition.AttributeName] ?? row[$"_{condition.AttributeName}_value"];
        if (condition.AttributeName == "statecode" && actual is null)
            actual = 0;
        return condition.Operator switch
        {
            ConditionOperator.NotNull => actual is not null,
            ConditionOperator.Equal => actual is not null && actual.ToString() == Convert.ToString(condition.Values.Single(), System.Globalization.CultureInfo.InvariantCulture),
            _ => throw new InvalidOperationException($"The fake application reads only Equal and NotNull conditions: {condition.Operator}"),
        };
    }

    private static object? ClrOf(JsonValue value) => value.GetValueKind() switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Number => decimal.Parse(value.ToJsonString(), System.Globalization.CultureInfo.InvariantCulture) is var n && n == decimal.Truncate(n) ? (object)(long)n : n,
        JsonValueKind.String => value.GetValue<string>(),
        _ => null,
    };

    public Task<DataverseUserResponse> GetAsync(string relativePath, CancellationToken cancellationToken) =>
        AnswerAsync(relativePath, cancellationToken);

    private async Task<DataverseUserResponse> AnswerAsync(string relativePath, CancellationToken ct)
    {
        lock (_gate)
            Reads.Add(relativePath);
        if (Latency > TimeSpan.Zero)
            await Task.Delay(Latency, ct).ConfigureAwait(false);

        var set = relativePath.Split('?')[0];
        if (FailRead is { } fail && set.StartsWith(fail.EntitySet, StringComparison.Ordinal))
            return fail.Answer;

        var filter = Regex.Match(relativePath, @"\$filter=(.*?)(?:&\$|$)") is { Success: true } f ? f.Groups[1].Value : null;
        var select = Regex.Match(relativePath, @"\$select=(.*?)(?:&\$|$)").Groups[1].Value.Split(',', StringSplitOptions.RemoveEmptyEntries);
        var idColumn = IdColumns[set];

        var rows = new JsonArray();
        List<JsonObject> snapshot;
        lock (_gate)
            snapshot = [.. _tables[set]];
        foreach (var row in snapshot.Where(r => !Hidden.Contains(Guid.Parse(r[idColumn]!.GetValue<string>()))
                                                && (filter is null || Matches(r, filter))))
        {
            var shaped = new JsonObject { [idColumn] = row[idColumn]!.GetValue<string>() };
            foreach (var column in select)
            {
                if (row.ContainsKey(column))
                    shaped[column] = EmptyForTheCaller.Contains((Guid.Parse(row[idColumn]!.GetValue<string>()), column)) ? null : row[column]?.DeepClone();
            }

            rows.Add(shaped);
        }

        var body = new JsonObject { ["value"] = rows };
        return DataverseUserResponse.Ok(200, JsonDocument.Parse(body.ToJsonString()).RootElement.Clone());
    }

    private static bool Matches(JsonObject row, string filter)
    {
        foreach (var clause in filter.Split(" and ", StringSplitOptions.TrimEntries))
        {
            var m = Regex.Match(clause, @"^(\w+) (eq|ne) (.+)$");
            if (!m.Success)
                throw new InvalidOperationException($"The fake reads only eq and ne clauses: {clause}");
            var actual = row[m.Groups[1].Value];
            if (m.Groups[1].Value == "statecode" && actual is null)
                actual = 0;
            var raw = m.Groups[3].Value.Trim();
            var equal = raw switch
            {
                "null" => actual is null,
                _ when raw.StartsWith('\'') => actual?.ToString() == raw.Trim('\''),
                _ when Guid.TryParse(raw, out var guid) => string.Equals(actual?.ToString(), guid.ToString("D"), StringComparison.OrdinalIgnoreCase),
                _ => actual is not null && actual.ToString() == raw,
            };
            if (m.Groups[2].Value == "eq" ? !equal : equal)
                return false;
        }

        return true;
    }

    private static List<JsonObject> SeedRows(string path) =>
        JsonNode.Parse(File.ReadAllText(path))!["rows"]!.AsArray().Select(r => (JsonObject)r!.AsObject().DeepClone()).ToList();

    private Task<DataverseUserResponse> Refuse(string what)
    {
        lock (_gate)
            Writes.Add(what);
        throw new InvalidOperationException("The family-wizard preview must not write: " + what);
    }

    public Task<DataverseUserResponse> PostAsync(string absoluteApiPath, string jsonBody, CancellationToken cancellationToken) =>
        Refuse("POST " + absoluteApiPath);

    public Task<DataverseUserResponse> PostAsync(string absoluteApiPath, string jsonBody, bool preferRepresentation, CancellationToken cancellationToken) =>
        Refuse("POST " + absoluteApiPath);

    public Task<DataverseUserResponse> PatchAsync(string relativePath, string jsonBody, CancellationToken cancellationToken) =>
        Refuse("PATCH " + relativePath);

    public Task<DataverseUserResponse> DeleteAsync(string relativePath, CancellationToken cancellationToken) =>
        Refuse("DELETE " + relativePath);
}
