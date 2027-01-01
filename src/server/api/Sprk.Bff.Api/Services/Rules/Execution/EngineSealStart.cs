using System.Globalization;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip.Registration;

namespace Sprk.Bff.Api.Services.Rules.Execution;

/// <summary>
/// The moment sealing started in this environment (spaarke-rules-engine-r1 task 405h), read from the one value of the Dataverse environment variable
/// <see cref="DefinitionSchemaName"/>. <c>scripts/rules/Deploy-RulesEventSchema.ps1 -RecordSealStart</c> records it, once; the BFF only reads it. It names
/// how a row without a seal is reported (<see cref="EngineRowSeal.MissingSealKind"/>) and never makes a row trusted; the engine's own paths do not read it.
/// </summary>
/// <remarks>
/// <para><b>A valid start.</b> The script's rule, point by point: (1) one definition, of type text, with no default value; (2) one value row; (3) with the id
/// the script gives it; (4) never modified after it was created; (5) a UTC instant in the one form <c>yyyy-MM-ddTHH:mm:ssZ</c>; (6) not later than
/// Dataverse's own time; (7) at most one minute from the row's creation; (8) with no overridden creation date. Anything else is no start: logged as an error
/// under <see cref="NotRecordedCode"/>, and no row is then older than it.</para>
/// <para><b>Dataverse's own time</b> is asked of Dataverse, never of this server's clock: a value no later than the row's creation is not in the future, and
/// for a later one (point 7 allows a minute) Dataverse is asked whether that minute has passed.</para>
/// <para><b>A fault is a fault.</b> A read that throws is logged under <see cref="UnreadableCode"/> and thrown on: the caller classes nothing and retries.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <see cref="IpNumberSettings"/>, which reads an environment variable of its own
/// and falls back to a default. (2) Extension: this one has no default and checks the value row itself. Static, no DI (ADR-010). (3) Cost of doing nothing:
/// a row made before sealing started could not be told from one that lost its seal.</para>
/// </remarks>
internal sealed class EngineSealStart
{
    /// <summary>The environment variable's schema name.</summary>
    internal const string DefinitionSchemaName = "sprk_RulesSealStartedOn";

    /// <summary>No valid start is recorded.</summary>
    internal const string NotRecordedCode = "rules.seal_start.not_recorded";

    /// <summary>The start could not be read (a fault, never "not recorded").</summary>
    internal const string UnreadableCode = "rules.seal_start.unreadable";

    /// <summary>The id the script gives the one value row.</summary>
    internal static readonly Guid ValueRowId = Guid.Parse("405b5ea1-0000-4000-8000-000000000001");

    private const string TypeColumn = "type";
    private const int TextType = 100000000;
    private const string ModifiedOnColumn = "modifiedon";
    private const string InstantFormat = "yyyy-MM-dd'T'HH:mm:ss'Z'";
    private static readonly TimeSpan Tolerance = TimeSpan.FromMinutes(1);

    private EngineSealStart(DateTimeOffset? startedOn) => StartedOn = startedOn;

    /// <summary>When sealing started, or null when no valid start is recorded.</summary>
    internal DateTimeOffset? StartedOn { get; }

    /// <summary>Reads the start as the application. A fault is thrown.</summary>
    internal static async Task<EngineSealStart> ReadAsync(IGenericEntityService dataverse, ILogger logger, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dataverse);
        ArgumentNullException.ThrowIfNull(logger);
        try
        {
            var (startedOn, problem) = await JudgeAsync(dataverse, DefinitionSchemaName, ValueRowId, ct).ConfigureAwait(false);
            if (problem is not null)
                logger.LogError("[RULES-SEAL] No valid start of sealing is recorded in this environment ({Code}, {Reason}).", NotRecordedCode, problem);
            return new EngineSealStart(startedOn);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogError("[RULES-SEAL] The start of sealing could not be read ({Code}, {ExceptionType}).", UnreadableCode, ex.GetType().Name);
            throw;
        }
    }

    /// <summary>A Dataverse time as UTC (it is UTC whatever its kind says).</summary>
    internal static DateTimeOffset Utc(DateTime stored) => new(DateTime.SpecifyKind(stored, DateTimeKind.Utc));

    /// <summary>
    /// The check itself, for a start that is recorded in this way: the one value of the environment variable <paramref name="schemaName"/>, in the row <paramref name="valueRowId"/>. Exactly one of
    /// the two is given: the start, or why there is none. A fault is thrown.
    /// </summary>
    internal static async Task<(DateTimeOffset? StartedOn, string? Problem)> JudgeAsync(IGenericEntityService dataverse, string schemaName, Guid valueRowId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dataverse);
        ArgumentException.ThrowIfNullOrWhiteSpace(schemaName);
        var definitions = new QueryExpression(IpNumberSettings.DefinitionTable)
        {
            ColumnSet = new ColumnSet(IpNumberSettings.DefinitionIdColumn, TypeColumn, IpNumberSettings.DefaultValueColumn),
            TopCount = 2,
        };
        definitions.Criteria.AddCondition(IpNumberSettings.SchemaNameColumn, ConditionOperator.Equal, schemaName);
        var found = await RowsAsync(dataverse, definitions, ct).ConfigureAwait(false);
        if (found.Count != 1)
            return (null, found.Count == 0 ? "no_definition" : "definitions");
        if (found[0].GetAttributeValue<OptionSetValue>(TypeColumn)?.Value != TextType || !string.IsNullOrEmpty(found[0].GetAttributeValue<string>(IpNumberSettings.DefaultValueColumn)))
            return (null, "definition_shape");

        var values = ValuesOf(found[0].Id);
        values.ColumnSet = new ColumnSet(IpNumberSettings.ValueColumn, EngineRowSeal.CreatedOnColumn, ModifiedOnColumn, EngineRowSeal.OverriddenCreatedOnColumn);
        var rows = await RowsAsync(dataverse, values, ct).ConfigureAwait(false);
        if (rows.Count != 1)
            return (null, rows.Count == 0 ? "no_value" : "values");

        var row = rows[0];
        if (row.Id != valueRowId)
            return (null, "value_row_id");
        if (row.GetAttributeValue<DateTime?>(EngineRowSeal.CreatedOnColumn) is not { } createdOn || row.GetAttributeValue<DateTime?>(ModifiedOnColumn) != createdOn)
            return (null, "value_row_modified");
        if (row.GetAttributeValue<DateTime?>(EngineRowSeal.OverriddenCreatedOnColumn) is not null)
            return (null, "value_row_created_overridden");
        if (!DateTimeOffset.TryParseExact(row.GetAttributeValue<string>(IpNumberSettings.ValueColumn), InstantFormat, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var startedOn))
        {
            return (null, "value_form");
        }

        var created = Utc(createdOn);
        if ((startedOn - created).Duration() > Tolerance)
            return (null, "value_not_at_creation");
        if (startedOn > created && !await IsPastAsync(dataverse, found[0].Id, ct).ConfigureAwait(false))
            return (null, "value_in_the_future");
        return (startedOn, null);
    }

    /// <summary>Whether, by Dataverse's own time, the value row is old enough that a start within <see cref="Tolerance"/> of its creation has passed.</summary>
    private static async Task<bool> IsPastAsync(IGenericEntityService dataverse, Guid definitionId, CancellationToken ct)
    {
        var old = ValuesOf(definitionId);
        old.ColumnSet = new ColumnSet(false);
        old.Criteria.AddCondition(EngineRowSeal.CreatedOnColumn, ConditionOperator.OlderThanXMinutes, (int)Tolerance.TotalMinutes + 1);
        return (await RowsAsync(dataverse, old, ct).ConfigureAwait(false)).Count == 1;
    }

    private static QueryExpression ValuesOf(Guid definitionId)
    {
        var query = new QueryExpression(IpNumberSettings.ValueTable) { TopCount = 2 };
        query.Criteria.AddCondition(IpNumberSettings.DefinitionIdColumn, ConditionOperator.Equal, definitionId);
        return query;
    }

    private static async Task<DataCollection<Entity>> RowsAsync(IGenericEntityService dataverse, QueryExpression query, CancellationToken ct) =>
        (await dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)
         ?? throw new InvalidOperationException($"The read of {query.EntityName} gave no answer.")).Entities;
}
