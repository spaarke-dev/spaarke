using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Services.Dataverse;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse;

/// <summary>
/// #3396 (task 069): <see cref="DanglingRegardingPairReportJob"/> reports polymorphic regarding pairs that name a deleted record or are
/// malformed, and writes nothing. Dataverse is a STRICT mock answering only <c>RetrieveMultipleAsync(QueryExpression)</c> over an
/// in-memory set of rows: any other member (every create, update, upsert, delete, associate, transaction, single-row read) throws.
/// </summary>
public sealed class DanglingRegardingPairReportJobTests
{
    private static readonly Guid MatterType = Guid.Parse("33960000-0000-4000-8000-0000000000a1");
    private static readonly Guid ProjectType = Guid.Parse("33960000-0000-4000-8000-0000000000a2");
    private static readonly Guid BlankType = Guid.Parse("33960000-0000-4000-8000-0000000000a3");
    private static readonly Guid GoneType = Guid.Parse("33960000-0000-4000-8000-0000000000a4");

    private static readonly Guid LiveMatter = Guid.Parse("33960000-0000-4000-8000-0000000000b1");
    private static readonly Guid LiveProject = Guid.Parse("33960000-0000-4000-8000-0000000000b2");
    private static readonly Guid DeletedMatter = Guid.Parse("33960000-0000-4000-8000-0000000000c1");

    private readonly Mock<IGenericEntityService> _dataverse = new(MockBehavior.Strict);
    private readonly Dictionary<string, List<Entity>> _pairRows = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<Guid>> _live = new(StringComparer.Ordinal);
    private readonly Dictionary<Guid, string> _typeNames = new();
    private readonly List<QueryExpression> _queries = [];
    private readonly HashSet<string> _failingTables = new(StringComparer.Ordinal);
    private readonly DanglingRegardingPairReportOptions _options = new() { Enabled = true };
    private readonly CapturingLogger _logger = new();

    public DanglingRegardingPairReportJobTests()
    {
        _typeNames[MatterType] = "sprk_matter";
        _typeNames[ProjectType] = "sprk_project";
        _typeNames[BlankType] = "  ";
        _live["sprk_matter"] = [LiveMatter];
        _live["sprk_project"] = [LiveProject];

        _dataverse
            .Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression q, CancellationToken _) => Answer(q));
    }

    // ── acceptance: must fire / must not fire ────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Todo_PairNamingADeletedMatter_IsTargetMissing_PairOnly()
    {
        var row = PairRow("sprk_todo", DeletedMatter.ToString(), MatterType);

        var result = await RunAsync();

        var line = FindingLines().Should().ContainSingle().Subject;
        line.Should().Contain($"table=sprk_todo row={row.Id} pair={DeletedMatter} type=sprk_matter category=target_missing")
            .And.Contain("typedDisagrees=False pairOnly=True untyped=False");
        Counts(result).GetProperty("byTable").GetProperty("sprk_todo").GetProperty("target_missing").GetInt32().Should().Be(1);
        Counts(result).GetProperty("pairOnly").GetInt32().Should().Be(1);
    }

    [Fact]
    public async Task Communication_PairNamingADeletedMatter_WithALiveTypedProject_IsTargetMissing_TypedDisagrees()
    {
        var row = PairRow("sprk_communication", DeletedMatter.ToString(), MatterType, ("sprk_regardingproject", "sprk_project", LiveProject));

        var result = await RunAsync();

        var line = FindingLines().Should().ContainSingle().Subject;
        line.Should().Contain($"table=sprk_communication row={row.Id} pair={DeletedMatter} type=sprk_matter category=target_missing")
            .And.Contain("typedDisagrees=True pairOnly=False");
        Counts(result).GetProperty("typedDisagrees").GetInt32().Should().Be(1);
    }

    [Fact]
    public async Task APairWhoseTargetExists_IsNotReported_WhetherOrNotTypedLookupsAreSet()
    {
        PairRow("sprk_todo", LiveMatter.ToString(), MatterType);                                                        // pair only
        PairRow("sprk_event", LiveMatter.ToString(), MatterType, ("sprk_regardingproject", "sprk_project", LiveProject)); // disagrees, but live
        PairRow("sprk_event", LiveMatter.ToString(), MatterType, ("sprk_regardingmatter", "sprk_matter", LiveMatter));    // agrees by id
        PairRow("sprk_communication", LiveProject.ToString(), ProjectType);

        var result = await RunAsync();

        FindingLines().Should().BeEmpty();
        Counts(result).GetProperty("findings").GetInt32().Should().Be(0);
        result.ProcessedItems.Should().Be(4);
    }

    [Fact]
    public async Task APairAgreeingByIdWithATypedLink_IsNeitherReportedNorLookedUp_AsTheWalksRule3()
    {
        // The typed lookup names the same id: the walk takes it as agreement before reading the type, so even an id that this
        // fake does not hold as live is not reported and costs no existence query.
        PairRow("sprk_todo", DeletedMatter.ToString(), typeId: null, ("sprk_regardingmatter", "sprk_matter", DeletedMatter));
        PairRow("sprk_event", DeletedMatter.ToString(), MatterType, ("sprk_regardingcontact", "contact", DeletedMatter));

        await RunAsync();

        FindingLines().Should().BeEmpty();
        _queries.Should().OnlyContain(q => IsPairScan(q));
    }

    [Fact]
    public async Task TypeMissing_TypeUnknown_AndIdNotGuid_AreEachReported()
    {
        var noType = PairRow("sprk_todo", DeletedMatter.ToString(), typeId: null);
        var goneType = PairRow("sprk_event", DeletedMatter.ToString(), GoneType);
        var blankType = PairRow("sprk_memo", DeletedMatter.ToString(), BlankType);
        var notGuid = PairRow("sprk_analysis", "Acme v. Example (draft)", MatterType);
        var empty = PairRow("sprk_reportcard", Guid.Empty.ToString(), MatterType);

        var result = await RunAsync();

        var lines = FindingLines();
        lines.Should().HaveCount(5);
        lines.Should().ContainSingle(l => l.Contains($"row={noType.Id}") && l.Contains("category=type_missing") && l.Contains("type=-"));
        lines.Should().ContainSingle(l => l.Contains($"row={goneType.Id}") && l.Contains("category=type_unknown"));
        lines.Should().ContainSingle(l => l.Contains($"row={blankType.Id}") && l.Contains("category=type_unknown"));
        lines.Should().ContainSingle(l => l.Contains($"row={notGuid.Id}") && l.Contains("category=id_not_guid") && l.Contains("pair=-"));
        lines.Should().ContainSingle(l => l.Contains($"row={empty.Id}") && l.Contains("category=id_not_guid"));

        // A pair id that is not a GUID is a field value: it never reaches a log line.
        _logger.Lines.Should().NotContain(l => l.Contains("Acme"));
        var byTable = Counts(result).GetProperty("byTable");
        byTable.GetProperty("sprk_event").GetProperty("type_unknown").GetInt32().Should().Be(1);
        byTable.GetProperty("sprk_memo").GetProperty("type_unknown").GetInt32().Should().Be(1);
        byTable.GetProperty("sprk_todo").GetProperty("type_missing").GetInt32().Should().Be(1);
        byTable.GetProperty("sprk_analysis").GetProperty("id_not_guid").GetInt32().Should().Be(1);
    }

    [Fact]
    public async Task AnUntypedDocumentPair_MatchingNoWalkableTable_IsTargetMissingUntyped_AndOneMatchingALiveMatterIsNot()
    {
        var dangling = PairRow("sprk_document", DeletedMatter.ToString(), typeId: null);
        PairRow("sprk_document", LiveMatter.ToString(), typeId: null);

        var result = await RunAsync();

        var line = FindingLines().Should().ContainSingle().Subject;
        line.Should().Contain($"table=sprk_document row={dangling.Id} pair={DeletedMatter} type=- category=target_missing")
            .And.Contain("untyped=True");
        Counts(result).GetProperty("byTable").GetProperty("sprk_document").GetProperty("target_missing").GetInt32().Should().Be(1);

        // The id is looked up in every table the document's typed links can name, matter and project among them.
        var looked = _queries.Where(q => !IsPairScan(q)).Select(q => q.EntityName).ToList();
        looked.Should().Contain(["sprk_matter", "sprk_project", "sprk_workassignment", "sprk_invoice", "email"]);
    }

    [Fact]
    public async Task ThePerRunCap_StopsFindingLines_ButTheSummaryCountsEveryFinding()
    {
        _options.MaxFindingLines = 2;
        for (var i = 0; i < 5; i++)
        {
            PairRow("sprk_todo", Guid.NewGuid().ToString(), MatterType);
        }

        var result = await RunAsync();

        FindingLines().Should().HaveCount(2);
        var summary = _logger.Lines.Should().ContainSingle(l => l.Contains(" summary ")).Subject;
        summary.Should().Contain("findings=5 logged=2 capped=True").And.Contain("sprk_todo: target_missing=5");
        var counts = Counts(result);
        counts.GetProperty("findings").GetInt32().Should().Be(5);
        counts.GetProperty("findingLinesLogged").GetInt32().Should().Be(2);
        counts.GetProperty("byTable").GetProperty("sprk_todo").GetProperty("target_missing").GetInt32().Should().Be(5);
    }

    [Fact]
    public async Task Disabled_MakesNoDataverseCall()
    {
        _options.Enabled = false;
        PairRow("sprk_todo", DeletedMatter.ToString(), MatterType);

        var result = await RunAsync();

        result.Skipped.Should().BeTrue();
        result.Success.Should().BeTrue();
        _dataverse.Invocations.Should().BeEmpty();
        FindingLines().Should().BeEmpty();
    }

    [Fact]
    public async Task NoWriteMember_IsEverCalled_AndEveryCallIsAQuery()
    {
        PairRow("sprk_todo", DeletedMatter.ToString(), MatterType);
        PairRow("sprk_communication", DeletedMatter.ToString(), MatterType, ("sprk_regardingproject", "sprk_project", LiveProject));
        PairRow("sprk_event", DeletedMatter.ToString(), typeId: null);
        PairRow("sprk_memo", DeletedMatter.ToString(), GoneType);
        PairRow("sprk_analysis", "x", MatterType);
        PairRow("sprk_document", DeletedMatter.ToString(), typeId: null);

        var result = await RunAsync();

        result.Success.Should().BeTrue();
        FindingLines().Should().HaveCount(6);
        _dataverse.Invocations.Should().OnlyContain(i =>
            i.Method.Name == nameof(IGenericEntityService.RetrieveMultipleAsync)
            && i.Arguments[0] is QueryExpression);
    }

    [Fact]
    public async Task Existence_IsBatchedInQueriesOfAtMost100Ids_SelectingTheIdOnly_AndTheTypeMapIsReadOnce()
    {
        for (var i = 0; i < 150; i++)
        {
            PairRow(i % 2 == 0 ? "sprk_todo" : "sprk_event", Guid.NewGuid().ToString(), MatterType);
        }

        await RunAsync();

        FindingLines().Should().HaveCount(150);
        var typeReads = _queries.Where(q => q.EntityName == "sprk_recordtype_ref").ToList();
        typeReads.Should().ContainSingle();
        var matterReads = _queries.Where(q => q.EntityName == "sprk_matter").ToList();
        matterReads.Should().HaveCount(2);
        matterReads.Should().OnlyContain(q =>
            q.ColumnSet.Columns.SequenceEqual(new[] { "sprk_matterid" })
            && q.Criteria.Conditions.Single().Operator == ConditionOperator.In
            && q.Criteria.Conditions.Single().Values.Count <= DanglingRegardingPairReportJob.InBatchSize);
        matterReads.Sum(q => q.Criteria.Conditions.Single().Values.Count).Should().Be(150);
    }

    [Fact]
    public async Task ATableWhoseExistenceQueryFails_IsCountedUnchecked_NeverMissing()
    {
        _failingTables.Add("sprk_matter");
        PairRow("sprk_todo", DeletedMatter.ToString(), MatterType);

        var result = await RunAsync();

        FindingLines().Should().BeEmpty();
        Counts(result).GetProperty("unchecked").GetInt32().Should().Be(1);
        result.Success.Should().BeTrue();
        result.ErrorMessage.Should().Contain("could not be checked");
    }

    [Fact]
    public async Task PairRows_ArePagedWithThePagingCookie_AtPageSize()
    {
        for (var i = 0; i < DanglingRegardingPairReportJob.PageSize + 1; i++)
        {
            PairRow("sprk_todo", LiveMatter.ToString(), MatterType);
        }

        var result = await RunAsync();

        result.ProcessedItems.Should().Be(DanglingRegardingPairReportJob.PageSize + 1);
        var todoScans = _queries.Where(q => q.EntityName == "sprk_todo").ToList();
        todoScans.Should().HaveCount(2);
        todoScans[1].PageInfo.PageNumber.Should().Be(2);
        todoScans[1].PageInfo.PagingCookie.Should().Be("cookie-1");
    }

    [Fact]
    public async Task EveryWalkedTable_IsScanned_ForRowsWithAPairId_InAnyState()
    {
        await RunAsync();

        var scanned = _queries.Where(IsPairScan).Select(q => q.EntityName).ToList();
        scanned.Should().Equal(Sprk.Bff.Api.Infrastructure.Dataverse.RecordContainerResolver.ChildAncestorLinks.WalkedRegardingPairTables
            .Select(t => t.Table));
        _queries.Where(IsPairScan).Should().OnlyContain(q =>
            q.Criteria.Conditions.Count == 1
            && q.Criteria.Conditions[0].AttributeName == "sprk_regardingrecordid"
            && q.Criteria.Conditions[0].Operator == ConditionOperator.NotNull);
        _logger.Lines.Should().Contain(l => l.Contains("[REGARDING-PAIR] run=") && l.Contains(" summary "));
    }

    // ── harness ──────────────────────────────────────────────────────────────────────────────────────────────────

    private Entity PairRow(string table, string pairId, Guid? typeId, params (string Column, string Target, Guid Id)[] typed)
    {
        var row = new Entity(table, Guid.NewGuid());
        row["sprk_regardingrecordid"] = pairId;
        if (typeId is { } type)
        {
            row["sprk_regardingrecordtype"] = new EntityReference("sprk_recordtype_ref", type);
        }

        foreach (var link in typed)
        {
            row[link.Column] = new EntityReference(link.Target, link.Id);
        }

        if (!_pairRows.TryGetValue(table, out var rows))
        {
            _pairRows[table] = rows = [];
        }

        rows.Add(row);
        return row;
    }

    private static bool IsPairScan(QueryExpression q) =>
        q.Criteria.Conditions.Any(c => c.AttributeName == "sprk_regardingrecordid" && c.Operator == ConditionOperator.NotNull);

    private EntityCollection Answer(QueryExpression q)
    {
        // A copy: the job mutates its query's paging between pages.
        _queries.Add(new QueryExpression(q.EntityName)
        {
            ColumnSet = new ColumnSet(q.ColumnSet.Columns.ToArray()),
            Criteria = q.Criteria,
            PageInfo = q.PageInfo is null ? null : new PagingInfo { Count = q.PageInfo.Count, PageNumber = q.PageInfo.PageNumber, PagingCookie = q.PageInfo.PagingCookie },
        });

        if (IsPairScan(q))
        {
            var all = _pairRows.TryGetValue(q.EntityName, out var rows) ? rows : [];
            var size = q.PageInfo!.Count;
            var page = all.Skip((q.PageInfo.PageNumber - 1) * size).Take(size).ToList();
            var more = q.PageInfo.PageNumber * size < all.Count;
            return new EntityCollection(page) { MoreRecords = more, PagingCookie = more ? $"cookie-{q.PageInfo.PageNumber}" : null };
        }

        var condition = q.Criteria.Conditions.Single();
        condition.Operator.Should().Be(ConditionOperator.In);
        var ids = condition.Values.Cast<Guid>().ToList();

        if (q.EntityName == "sprk_recordtype_ref")
        {
            return new EntityCollection(ids
                .Where(_typeNames.ContainsKey)
                .Select(id => new Entity(q.EntityName, id) { ["sprk_recordlogicalname"] = _typeNames[id] })
                .ToList());
        }

        if (_failingTables.Contains(q.EntityName))
        {
            throw new InvalidOperationException("query refused");
        }

        var live = _live.TryGetValue(q.EntityName, out var set) ? set : [];
        return new EntityCollection(ids.Where(live.Contains).Select(id => new Entity(q.EntityName, id)).ToList());
    }

    private async Task<JobRunResult> RunAsync()
    {
        var services = new ServiceCollection();
        services.AddSingleton(_dataverse.Object);
        using var provider = services.BuildServiceProvider();

        var job = new DanglingRegardingPairReportJob(
            provider.GetRequiredService<IServiceScopeFactory>(),
            new StaticOptionsMonitor(_options),
            TimeProvider.System,
            _logger);

        return await job.ExecuteAsync(
            new JobRunContext(Guid.NewGuid(), "corr-3396", JobRunTrigger.ManualAdmin, new Dictionary<string, object>()),
            CancellationToken.None);
    }

    private List<string> FindingLines() =>
        _logger.Lines.Where(l => l.StartsWith("[REGARDING-PAIR] run=", StringComparison.Ordinal) && l.Contains(" category=")).ToList();

    private static JsonElement Counts(JobRunResult result) => JsonDocument.Parse(result.ResultJson!).RootElement;

    private sealed class StaticOptionsMonitor(DanglingRegardingPairReportOptions value) : IOptionsMonitor<DanglingRegardingPairReportOptions>
    {
        public DanglingRegardingPairReportOptions CurrentValue => value;

        public DanglingRegardingPairReportOptions Get(string? name) => value;

        public IDisposable? OnChange(Action<DanglingRegardingPairReportOptions, string?> listener) => null;
    }

    private sealed class CapturingLogger : ILogger<DanglingRegardingPairReportJob>
    {
        public List<string> Lines { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Lines.Add(formatter(state, exception));
    }
}
