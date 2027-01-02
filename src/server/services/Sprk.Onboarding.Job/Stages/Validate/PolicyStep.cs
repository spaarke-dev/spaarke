using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Onboarding;
using Sprk.Onboarding.Job.Mapping;
using Sprk.Onboarding.Job.Mapping.CodeLists;
using Sprk.Onboarding.Job.Mapping.Transforms;
using Sprk.Onboarding.Job.Stages.Rows;

namespace Sprk.Onboarding.Job.Stages.Validate;

/// <summary>The trigger policy of a batch as validation finds it.</summary>
/// <param name="Policy">The expanded policy, or null when the request is missing or not valid.</param>
/// <param name="Content">The report section.</param>
internal sealed record PolicyOutcome(ImportTriggerPolicy? Policy, JsonObject Content);

/// <summary>What the trigger policy makes of an accepted row.</summary>
internal enum RowMonitoring
{
    Live,
    Baselined,
    DontMonitor,

    /// <summary>Not known: the row has a date whose stored value cannot be told, or names a reference row that has no text.</summary>
    Undecided,
}

/// <summary>
/// Makes the batch's trigger policy from the operator's request: a preset is expanded over the job's column catalog, and a custom document is
/// checked against it. Then the codes of its rules are bound to the environment (<see cref="TriggerPolicyCodeColumns.BindAsync"/>). It also
/// tells what the policy makes of a row.
/// </summary>
/// <remarks>Component justification (CLAUDE.md section 11): Existing: <see cref="TriggerPolicyRequest"/>, <see cref="TriggerPolicyPresets"/> and
/// <see cref="TriggerPolicyValidator"/>, which this calls. Extension: they know no report and no staged row. Cost of doing nothing: no batch
/// has a policy to approve.</remarks>
public sealed class PolicyStep(ITriggerPolicyColumnCatalog catalog, IGenericEntityService dataverse)
{
    /// <summary>Makes the policy of the request as the batch stores it.</summary>
    /// <param name="mapping">The batch's mapping version: its code lists say where the codes of a lookup are.</param>
    internal async Task<PolicyOutcome> DecideAsync(string? stored, MappingDefinition mapping, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(stored))
        {
            return new PolicyOutcome(null, new JsonObject { ["code"] = StageCodes.TriggerPolicyMissing });
        }

        var parsed = TriggerPolicyRequest.Parse(stored);
        if (parsed.Request is not { } request)
        {
            return new PolicyOutcome(null, new JsonObject { ["code"] = StageCodes.TriggerPolicyInvalid, ["invalidField"] = parsed.InvalidField });
        }

        var content = new JsonObject
        {
            ["preset"] = request.Preset,
            ["recordCutoff"] = request.RecordCutoff?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        };
        var (policy, errors) = Expand(request);
        if (policy is not null)
        {
            (policy, errors) = await TriggerPolicyCodeColumns.BindAsync(
                dataverse, policy, (table, column) => SourcesOf(mapping, table, column), ct).ConfigureAwait(false);
        }

        if (policy is null)
        {
            content["code"] = StageCodes.TriggerPolicyInvalid;
            content["errors"] = new JsonArray([.. errors.Select(error => (JsonNode)new JsonObject
            {
                ["code"] = error.Code,
                ["table"] = error.Table,
                ["rule"] = error.Rule,
                ["column"] = error.Column,
                ["reason"] = error.Message,
            })]);
        }

        return new PolicyOutcome(policy, content);
    }

    /// <summary>
    /// What <paramref name="policy"/> makes of a row of <paramref name="table"/>. Only a row that becomes a new record is stamped. A date is the
    /// day of the value the load writes, which the column's behaviour decides (<see cref="RowBinder.DateOf"/>).
    /// </summary>
    /// <param name="columns">The table's column metadata.</param>
    /// <param name="texts">The texts of the reference rows that the row names (<see cref="ReferencesOf"/>).</param>
    /// <returns><see cref="RowMonitoring.Undecided"/> when a date column has a value of which it is not known what the load writes, or a tested
    /// lookup has one whose text is not known.</returns>
    internal static RowMonitoring MonitoringOf(
        ImportTriggerPolicy policy, string table, AcceptedRow row, IReadOnlyDictionary<string, ColumnMetadata> columns, ReferenceTexts texts)
    {
        var kinds = policy.Columns.ColumnsOf(table) ?? new Dictionary<string, TriggerPolicyColumnKind>();
        var values = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (column, kind) in kinds)
        {
            var value = row.Values.GetValueOrDefault(column);
            var text = TransformValues.Trimmed(value);
            if (kind is not TriggerPolicyColumnKind.Date || text is null)
            {
                values[column] = policy.CodeColumnOf(table, column) is { } source && Guid.TryParse(text, out var id)
                    ? new EntityReference(source.Table, id)
                    : text;
            }
            else if (columns.GetValueOrDefault(column) is { AttributeType: "DateTime" } metadata
                && TransformValues.Moment(value) is { } moment
                && RowBinder.DateOf(moment, metadata.DateTimeBehavior) is { } written)
            {
                values[column] = written;
            }
            else
            {
                return RowMonitoring.Undecided;
            }
        }

        RowFacts facts;
        try
        {
            facts = RowFacts.FromValues(policy, table, kinds, values.GetValueOrDefault, texts, column => new NoFactException($"{table}.{column}"));
        }
        catch (NoFactException)
        {
            return RowMonitoring.Undecided;
        }

        return row.RecordId is null && policy.DecideDontMonitorStamp(table, facts).Stamp ? RowMonitoring.DontMonitor
            : policy.IsLive(table, facts).IsLive ? RowMonitoring.Live
            : RowMonitoring.Baselined;
    }

    /// <summary>The reference rows that <paramref name="row"/> names in the lookups of <c>codeColumns</c>.</summary>
    internal static IEnumerable<(TriggerPolicyCodeColumn Source, Guid Id)> ReferencesOf(ImportTriggerPolicy policy, string table, AcceptedRow row) =>
        policy.CodeColumns.Where(entry => entry.Table == table)
            .Where(entry => Guid.TryParse(TransformValues.Trimmed(row.Values.GetValueOrDefault(entry.Column)), out _))
            .Select(entry => (entry.Source, Guid.Parse(TransformValues.Trimmed(row.Values[entry.Column])!)));

    /// <summary>Where the code lists that fill the column find their rows, by the column's logical name: a mapping may write it in any letter
    /// case.</summary>
    private static TriggerPolicyCodeColumn[] SourcesOf(MappingDefinition mapping, string table, string column) =>
    [
        .. mapping.Entities.Where(entity => entity.Table == table)
            .SelectMany(entity => entity.Fields)
            .Where(field => field.Column == column && field.Rule.Function == CodeListFunction.FunctionName)
            .Select(field => mapping.CodeLists[(string)field.Rule.Arguments[1].Constant!].Target)
            .Where(target => target.Kind is CodeListKind.Reference)
            .Select(target => new TriggerPolicyCodeColumn(target.Table, target.Column.ToLowerInvariant()))
            .Distinct(),
    ];

    private (ImportTriggerPolicy? Policy, IReadOnlyList<TriggerPolicyError> Errors) Expand(TriggerPolicyRequest request)
    {
        try
        {
            switch (request.Preset)
            {
                case TriggerPolicyPresets.InitialImportName:
                    return (TriggerPolicyPresets.InitialImport(request.RecordCutoff!.Value, catalog), []);
                case TriggerPolicyPresets.DeltaName:
                    return (TriggerPolicyPresets.Delta(catalog), []);
                default:
                    var result = TriggerPolicyValidator.Validate(request.Document!.ToCanonicalJson(), catalog);
                    return (result.Policy, result.Errors);
            }
        }
        catch (TriggerPolicyException ex)
        {
            return (null, ex.Errors);
        }
    }

    private sealed class NoFactException(string column) : Exception($"{column} has no fact.");
}
