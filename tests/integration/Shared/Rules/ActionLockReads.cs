using System.Globalization;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;

namespace Sprk.Bff.Api.Tests.TestInfrastructure;

/// <summary>
/// spaarke-rules-engine-r1 task 405ag: the app-only reads <c>EngineEventRegardingLock</c> makes of an Action, its engine rows, its run and a right,
/// answered at the module boundary as Dataverse answers them: only the columns asked for, only the rows the conditions keep, page by page. A condition
/// this double does not know throws, so a read that asks for something else is seen.
/// </summary>
internal sealed class ActionLockReads
{
    /// <summary>The application's own systemuser.</summary>
    public static readonly Guid App = Guid.Parse("405a9000-0000-4000-8000-0000000000aa");

    public const long Version = 4711;

    private const string Run = "sprk_processingjob";
    private const string RightTable = "sprk_ipright";
    private const string FamilyOfRight = "sprk_familyid";

    /// <summary>The stored <c>sprk_event</c> rows, in id order as they are read.</summary>
    public SortedDictionary<Guid, Entity> Events { get; } = [];

    /// <summary>The rights that exist, each with its family now.</summary>
    public Dictionary<Guid, Guid?> Rights { get; } = [];

    /// <summary>The run rows that exist.</summary>
    public HashSet<Guid> Runs { get; } = [];

    public Exception? ActionFault { get; set; }

    public Exception? AnyRowFault { get; set; }

    /// <summary>When set, the read of any row gives its answer only after this ends, on what is stored then.</summary>
    public Task? AnyRowWaitsFor { get; set; }

    public Exception? AllRowsFault { get; set; }

    public Exception? RunFault { get; set; }

    public Exception? RightFault { get; set; }

    public Guid Identity { get; set; } = App;

    /// <summary>How many rows a page of the read of all rows holds.</summary>
    public int RowsPerPage { get; set; } = int.MaxValue;

    /// <summary>What was read, in order: action, any row, all rows, run, right.</summary>
    public List<string> Asked { get; } = [];

    /// <summary>A person's Action, unless <paramref name="createdBy"/> says otherwise.</summary>
    public Entity AnAction(
        Guid id, Guid? right = null, Guid? family = null, string? typeCode = null, Guid? type = null, int? origin = 0, Guid? createdBy = null, Guid? onBehalfOf = null)
    {
        var row = new Entity(EngineEventColumns.Table, id) { ["versionnumber"] = Version, ["createdby"] = new EntityReference("systemuser", createdBy ?? Guid.NewGuid()) };
        if (origin is { } source)
            row[EngineEventColumns.Source] = new OptionSetValue(source);
        if (right is { } r)
            row["sprk_regardingipright"] = new EntityReference(RightTable, r);
        if (family is { } f)
            row["sprk_regardingipfamily"] = new EntityReference("sprk_ipfamily", f);
        if (typeCode is not null)
            row["sprk_eventtypecode"] = typeCode;
        if (type is { } t)
            row["sprk_eventtype_ref"] = new EntityReference("sprk_eventtype_ref", t);
        if (onBehalfOf is { } person)
            row["createdonbehalfby"] = new EntityReference("systemuser", person);
        return Events[id] = row;
    }

    /// <summary>An engine row made from <paramref name="action"/> for <paramref name="right"/>, with the engine's own seal.</summary>
    public Entity AnEngineRow(Guid action, Guid right, Guid? id = null, string memberKey = "response", int state = 0)
    {
        var rowId = id ?? Guid.NewGuid();
        var row = new Entity(EngineEventColumns.Table, rowId)
        {
            [EngineEventColumns.Source] = new OptionSetValue(EngineEventColumns.EngineSourceValue),
            [EngineEventColumns.IntentKey] = $"intent-{rowId:N}",
            [EngineEventColumns.RuleKey] = "rule",
            [EngineEventColumns.RuleVersion] = "1",
            [EngineEventColumns.ReleaseId] = "release",
            [EngineEventColumns.ContentHash] = "sha256:content",
            [EngineEventColumns.EngineRight] = new EntityReference(RightTable, right),
            [EngineEventColumns.SourceAction] = new EntityReference(EngineEventColumns.Table, action),
            [EngineEventColumns.MemberKey] = memberKey,
            ["createdby"] = new EntityReference("systemuser", App),
            ["statecode"] = new OptionSetValue(state),
            ["versionnumber"] = 1L,
        };
        return Events[rowId] = row.Sealed();
    }

    /// <summary>The Action's evaluation run for <paramref name="right"/>.</summary>
    public void ARun(Guid action, Guid right) => Runs.Add(RunRecorder.RunIdFor(action, right, "evaluate"));

    /// <summary>Answers the reads on <paramref name="entities"/>, and nothing else.</summary>
    public ActionLockReads On(Mock<IGenericEntityService> entities)
    {
        entities.Setup(e => e.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(() => Identity);
        entities.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => IsOne(q)), It.IsAny<CancellationToken>()))
            .Returns((QueryExpression query, CancellationToken _) => Answer(query));
        return this;
    }

    public static bool IsOne(QueryExpression query) => query.EntityName is Run or RightTable
        || (query.EntityName == EngineEventColumns.Table && query.Criteria.Conditions is [var only, ..]
            && ((only.AttributeName == EngineEventColumns.SourceAction && only.Operator == ConditionOperator.Equal)
                || (query.ColumnSet.Columns.Contains(EngineEventColumns.EngineSeal) && !query.ColumnSet.Columns.Contains(EngineEventColumns.MemberKey))));

    public Task<EntityCollection> Answer(QueryExpression query) =>
        AnyRowWaitsFor is { } wait && query.TopCount == 1 && query.Criteria.Conditions[0].AttributeName == EngineEventColumns.SourceAction
            ? AnswerAfterAsync(wait, query)
            : AnswerNow(query);

    private async Task<EntityCollection> AnswerAfterAsync(Task wait, QueryExpression query)
    {
        await wait.ConfigureAwait(false);
        return await AnswerNow(query).ConfigureAwait(false);
    }

    private Task<EntityCollection> AnswerNow(QueryExpression query)
    {
        try
        {
            return Task.FromResult(query.EntityName switch
            {
                Run => Read("run", RunFault, query, Runs.Select(id => new Entity(Run, id))),
                RightTable => Read("right", RightFault, query, Rights.Select(right => new Entity(RightTable, right.Key)
                {
                    [FamilyOfRight] = right.Value is { } family ? new EntityReference("sprk_ipfamily", family) : null,
                })),
                _ when query.Criteria.Conditions[0].AttributeName == EngineEventColumns.SourceAction => query.TopCount == 1
                    ? Read("any row", AnyRowFault, query, Events.Values)
                    : Read("all rows", AllRowsFault, query, Events.Values),
                _ => Read("action", ActionFault, query, Events.Values),
            });
        }
        catch (Exception ex)
        {
            return Task.FromException<EntityCollection>(ex);
        }
    }

    private EntityCollection Read(string name, Exception? fault, QueryExpression query, IEnumerable<Entity> stored)
    {
        Asked.Add(name);
        if (fault is not null)
            throw fault;
        if (query.LinkEntities.Count > 0 || query.Criteria.Filters.Count > 0)
            throw new NotSupportedException("This double reads one table by plain conditions.");

        var kept = stored.Where(row => query.Criteria.Conditions.All(c => Holds(row, c))).ToList();
        if (query.TopCount is { } top)
            return new EntityCollection(kept.Take(top).Select(row => row.To(query.ColumnSet)).ToList());

        var skip = query.PageInfo.PagingCookie is { } cookie ? int.Parse(cookie, CultureInfo.InvariantCulture) : 0;
        var size = Math.Min(RowsPerPage, query.PageInfo.Count);
        return new EntityCollection(kept.Skip(skip).Take(size).Select(row => row.To(query.ColumnSet)).ToList())
        {
            MoreRecords = kept.Count > skip + size,
            PagingCookie = (skip + size).ToString(CultureInfo.InvariantCulture),
        };
    }

    private static bool Holds(Entity row, ConditionExpression condition)
    {
        if (condition.Operator != ConditionOperator.Equal)
            throw new NotSupportedException($"This double does not know {condition.Operator}.");
        var value = condition.AttributeName == row.LogicalName + "id" ? row.Id : (row.Contains(condition.AttributeName) ? row[condition.AttributeName] : null) switch
        {
            EntityReference reference => reference.Id,
            OptionSetValue option => option.Value,
            var other => other,
        };
        return Equals(value, condition.Values.Single());
    }
}
