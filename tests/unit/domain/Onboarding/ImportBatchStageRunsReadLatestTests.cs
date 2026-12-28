using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Onboarding;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Onboarding;

/// <summary>
/// Which run of a stage was the last one (<see cref="ImportBatchStageRuns.ReadLatestAsync"/>, spaarke-data-onboarding-r1 task 034,
/// <c>notes/034-validation-design.md</c> section 2.5): the highest attempt number, or unclear. The run table in memory answers the query
/// as it is written: its conditions, its columns and its top count. No live Dataverse (ADR-038).
///
/// KEEP path: tests/unit/domain/** (ADR-038 — pure domain logic).
/// </summary>
public class ImportBatchStageRunsReadLatestTests
{
    private const string Stage = "map";

    private static readonly Guid BatchId = Guid.Parse("03400000-0000-4000-8000-0000000000b1");
    private static readonly Guid OtherBatch = Guid.Parse("03400000-0000-4000-8000-0000000000b2");

    private readonly Mock<IGenericEntityService> _entities = new(MockBehavior.Strict);
    private readonly List<Entity> _table = [];
    private bool _pageIsCut;

    public ImportBatchStageRunsReadLatestTests() =>
        _entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Returns((QueryExpression query, CancellationToken _) => Task.FromResult(Answer(query)));

    private Task<ImportBatchStageRunHistory> ReadAsync() =>
        new ImportBatchStageRuns(_entities.Object, new FakeTimeProvider(), NullLogger<ImportBatchStageRuns>.Instance)
            .ReadLatestAsync(BatchId, Stage, CancellationToken.None);

    private static Guid IdOf(int attempt) => ImportBatchStageRuns.RunIdFor(BatchId, Stage, attempt);

    private Entity Add(Guid id, int? status, Guid? batch = null, string stage = Stage, int jobType = ImportBatchStageRuns.JobType, string? key = null)
    {
        var row = new Entity("sprk_processingjob", id)
        {
            ["sprk_importbatch"] = new EntityReference("sprk_importbatch", batch ?? BatchId),
            ["sprk_jobtype"] = new OptionSetValue(jobType),
            ["sprk_currentstage"] = stage,
            ["sprk_idempotencykey"] = key ?? $"onboarding-stage-{id:N}",
        };
        if (status is { } value) row["sprk_status"] = new OptionSetValue(value);
        _table.Add(row);
        return row;
    }

    private Entity AddRun(int attempt, int? status = ImportBatchStageRuns.StatusCompleted) => Add(IdOf(attempt), status);

    private void TheAnswerIs(ImportBatchStageRunHistory read, int attempt, int status)
    {
        read.Code.Should().BeNull();
        read.Run.Should().Be(new ImportBatchLastStageRun(IdOf(attempt), attempt, status));
    }

    private static void IsUnclear(ImportBatchStageRunHistory read)
    {
        read.Code.Should().Be("ONBOARDING_STAGE_RUNS_UNCLEAR");
        read.Run.Should().BeNull();
    }

    [Fact]
    public async Task ReadLatest_NoRunOfTheStage_SaysNone()
    {
        var read = await ReadAsync();

        read.Should().Be(new ImportBatchStageRunHistory(null, null));
    }

    [Fact]
    public async Task ReadLatest_OneFinishedRun_IsTheLastRun()
    {
        AddRun(1);

        TheAnswerIs(await ReadAsync(), 1, ImportBatchStageRuns.StatusCompleted);
    }

    [Theory]
    [InlineData(ImportBatchStageRuns.StatusFailed)]
    [InlineData(ImportBatchStageRuns.StatusRunning)]
    [InlineData(ImportBatchStageRuns.StatusQueued)]
    public async Task ReadLatest_ALaterRunThatIsNotFinished_IsTheLastRun_NotTheFinishedOneBefore(int status)
    {
        AddRun(2, status); // returned first: the order of the rows says nothing
        AddRun(1);

        TheAnswerIs(await ReadAsync(), 2, status);
    }

    [Fact]
    public async Task ReadLatest_ARowThatFitsNoAttemptNumber_IsUnclear()
    {
        AddRun(2);
        Add(Guid.NewGuid(), ImportBatchStageRuns.StatusCompleted); // two rows, so run 2 is found as the highest; this one is no run of 1

        IsUnclear(await ReadAsync());
    }

    [Fact]
    public async Task ReadLatest_ANumberMissingBelowTheHighest_IsUnclear()
    {
        AddRun(1);
        AddRun(3);

        IsUnclear(await ReadAsync());
    }

    [Fact]
    public async Task ReadLatest_AsManyRunsAsTheCap_ReadsTheHighest()
    {
        foreach (var attempt in Enumerable.Range(1, 500)) AddRun(attempt);

        TheAnswerIs(await ReadAsync(), 500, ImportBatchStageRuns.StatusCompleted);
    }

    [Fact]
    public async Task ReadLatest_MoreRunsThanTheCap_IsUnclear()
    {
        foreach (var attempt in Enumerable.Range(1, 501)) AddRun(attempt);

        IsUnclear(await ReadAsync());
    }

    [Fact]
    public async Task ReadLatest_APageTheServerCut_IsUnclear()
    {
        AddRun(1);
        _pageIsCut = true;

        IsUnclear(await ReadAsync());
    }

    [Fact]
    public async Task ReadLatest_ALastRunWithoutAStatus_IsUnclear()
    {
        AddRun(1);
        AddRun(2, status: null);

        IsUnclear(await ReadAsync());
    }

    [Fact]
    public async Task ReadLatest_ASignalClaimBesideTheRun_IsNotTakenForARun()
    {
        AddRun(1);
        // A claim is a row of the same job type and batch; its key tells it apart, whatever its stage says.
        Add(Guid.NewGuid(), ImportBatchStageRuns.StatusRunning, key: $"onb-sig:{BatchId:N}:loaded");

        TheAnswerIs(await ReadAsync(), 1, ImportBatchStageRuns.StatusCompleted);
    }

    [Fact]
    public async Task ReadLatest_RowsOfAnotherBatchStageOrJobType_AreNotTaken()
    {
        AddRun(1);
        Add(ImportBatchStageRuns.RunIdFor(OtherBatch, Stage, 2), ImportBatchStageRuns.StatusRunning, batch: OtherBatch);
        Add(ImportBatchStageRuns.RunIdFor(BatchId, "extract", 2), ImportBatchStageRuns.StatusRunning, stage: "extract");
        Add(Guid.NewGuid(), ImportBatchStageRuns.StatusRunning, jobType: 0);

        TheAnswerIs(await ReadAsync(), 1, ImportBatchStageRuns.StatusCompleted);
    }

    private EntityCollection Answer(QueryExpression query)
    {
        query.EntityName.Should().Be("sprk_processingjob");
        var found = _table.Where(row => Matches(row, query.Criteria));
        if (query.TopCount is { } top) found = found.Take(top);

        var rows = found.Select(row =>
        {
            var read = new Entity(row.LogicalName, row.Id);
            foreach (var column in query.ColumnSet.Columns.Where(row.Contains)) read[column] = row[column];
            return read;
        });
        return new EntityCollection(rows.ToList()) { MoreRecords = _pageIsCut };
    }

    private static bool Matches(Entity row, FilterExpression filter)
    {
        var parts = filter.Conditions.Select(condition => Matches(row, condition))
            .Concat(filter.Filters.Select(inner => Matches(row, inner)))
            .ToList();
        return filter.FilterOperator == LogicalOperator.And ? parts.All(part => part) : parts.Any(part => part);
    }

    private static bool Matches(Entity row, ConditionExpression condition)
    {
        var value = row.Contains(condition.AttributeName) ? row[condition.AttributeName] : null;
        value = value switch
        {
            EntityReference reference => reference.Id,
            OptionSetValue option => option.Value,
            _ => value,
        };
        return condition.Operator switch
        {
            ConditionOperator.Equal => Equals(value, condition.Values[0]),
            ConditionOperator.Null => value is null,
            ConditionOperator.DoesNotBeginWith => value is string text && !text.StartsWith((string)condition.Values[0], StringComparison.Ordinal),
            _ => throw new NotSupportedException($"The run table does not answer {condition.Operator}."),
        };
    }
}
