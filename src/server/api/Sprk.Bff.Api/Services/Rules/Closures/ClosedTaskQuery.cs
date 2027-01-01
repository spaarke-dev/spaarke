using System.Globalization;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;

namespace Sprk.Bff.Api.Services.Rules.Closures;

/// <summary>
/// The reads of <see cref="TaskRowCloseSource"/> (spaarke-rules-engine-r1 task 405as): closed Tasks the application made, a bounded page at a time, and the names of the start they are bounded by.
/// </summary>
/// <remarks>
/// <para><b>A page.</b> Keyset-paged on the row id, as <c>MissQuery.Page</c> is, because a row may leave the set while it is read. It asks for the outcomes a person's close can record an Action for,
/// and for none at all: what such a Task is, its provenance says. The filters only narrow the read; the source judges every row.</para>
/// <para><b>Modified since.</b> Nothing closed after a moment was last modified before it, so the start bounds the read. It does not decide: the moment of the close itself does.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <c>MissQuery</c>, the open Tasks that are overdue. (2) Extension: the two share no condition but the creator. Static, no DI.
/// (3) Cost of doing nothing: a close without a record of its own is found by nobody.</para>
/// </remarks>
internal static class ClosedTaskQuery
{
    /// <summary>The environment variable that holds the moment from which closes are finished. <c>scripts/rules/Deploy-RulesEventSchema.ps1 -RecordCloseFinishStart</c> records it, once; the BFF only reads it.</summary>
    internal const string StartVariable = "sprk_RulesCloseFinishStartedOn";

    /// <summary>The id the script gives the variable's one value row.</summary>
    internal static readonly Guid StartValueRowId = Guid.Parse("405a5c10-0000-4000-8000-000000000001");

    /// <summary>The rows of one page.</summary>
    internal const int PageSize = 250;

    /// <summary>The Tasks whose marks are read at once: the provenance can be long.</summary>
    internal const int MarksPerRead = 50;

    private const string IdColumn = EngineEventColumns.Table + "id";

    /// <summary>The outcomes of a person's close that can record an Action.</summary>
    internal static readonly IReadOnlyList<ContentCompletionOutcome> Outcomes =
        [ContentCompletionOutcome.Completed, ContentCompletionOutcome.Extended, ContentCompletionOutcome.Waived, ContentCompletionOutcome.Abandoned];

    private static readonly string[] PageColumns = EngineRowSeal.With(EventStateColumns.StatusCode, EngineEventColumns.CompletionOutcome, RunRecorder.ModifiedOnColumn);

    /// <summary>What a close is judged on, read at once: the marks of the close, who wrote the row last, and what the Task is filed under (<see cref="EngineTaskOrigin.LostItsAction"/>).</summary>
    internal static readonly string[] MarkColumns = EngineRowSeal.With(
    [
        .. TaskCloseRecord.Columns, EngineRowSeal.CreatedOnColumn, RunRecorder.ModifiedOnColumn, RunRecorder.ModifiedByColumn, RunRecorder.ModifiedOnBehalfByColumn,
        EngineEventCreator.RegardingEventColumn,
    ]);

    /// <summary>One page of closed Tasks that <paramref name="app"/> made for nobody, last modified in [<paramref name="from"/>, <paramref name="before"/>), after <paramref name="after"/> by id.</summary>
    internal static QueryExpression Page(DateTimeOffset from, DateTimeOffset before, Guid? after, Guid app)
    {
        if (app == Guid.Empty)
            throw new ArgumentException("The application's systemuser is required.", nameof(app));

        var query = new QueryExpression(EngineEventColumns.Table) { ColumnSet = new ColumnSet(PageColumns), TopCount = PageSize, NoLock = true };
        query.Criteria.AddCondition(EngineEventColumns.Source, ConditionOperator.Equal, EngineEventColumns.EngineSourceValue);
        query.Criteria.AddCondition(EngineEventColumns.RuleKey, ConditionOperator.NotNull);
        query.Criteria.AddCondition(RunRecorder.CreatedByColumn, ConditionOperator.Equal, app);
        query.Criteria.AddCondition(RunRecorder.CreatedOnBehalfByColumn, ConditionOperator.Null);
        query.Criteria.AddCondition(RecordCreatorPersonColumn.LogicalName, ConditionOperator.Null);
        query.Criteria.AddCondition(EventStateColumns.StatusCode, ConditionOperator.In, EventStatusCode.Completed, EventStatusCode.Closed);
        query.Criteria.AddCondition(RunRecorder.ModifiedOnColumn, ConditionOperator.GreaterEqual, from.UtcDateTime);
        query.Criteria.AddCondition(RunRecorder.ModifiedOnColumn, ConditionOperator.LessThan, before.UtcDateTime);
        var outcome = query.Criteria.AddFilter(LogicalOperator.Or);
        outcome.AddCondition(EngineEventColumns.CompletionOutcome, ConditionOperator.Null);
        outcome.AddCondition(EngineEventColumns.CompletionOutcome, ConditionOperator.In, [.. Outcomes.Select(o => (object)CompletionOutcomeChoice.Of(o))]);
        if (after is { } last)
            query.Criteria.AddCondition(IdColumn, ConditionOperator.GreaterThan, last);
        query.AddOrder(IdColumn, OrderType.Ascending);
        return query;
    }

    /// <summary>The Tasks <paramref name="ids"/> as a page has them, whatever their state is now.</summary>
    internal static QueryExpression ByIds(IReadOnlyCollection<Guid> ids) => ByIds(ids, PageColumns);

    /// <summary>The marks of the Tasks <paramref name="ids"/>.</summary>
    internal static QueryExpression Marks(IReadOnlyCollection<Guid> ids) => ByIds(ids, MarkColumns);

    private static QueryExpression ByIds(IReadOnlyCollection<Guid> ids, string[] columns)
    {
        ArgumentOutOfRangeException.ThrowIfZero(ids.Count);

        // One more than can be there, so that an answer that is not this query's shows.
        var query = new QueryExpression(EngineEventColumns.Table) { ColumnSet = new ColumnSet(columns), TopCount = ids.Count + 1 };
        query.Criteria.AddCondition(IdColumn, ConditionOperator.In, [.. ids.Select(id => (object)id)]);
        return query;
    }
}
