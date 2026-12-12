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
using Sprk.Bff.Api.Infrastructure.Dataverse;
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
    private static readonly Guid ContactType = Guid.Parse("33960000-0000-4000-8000-0000000000a5");
    private static readonly Guid EventType = Guid.Parse("33960000-0000-4000-8000-0000000000a6");
    private static readonly Guid WidgetType = Guid.Parse("33960000-0000-4000-8000-0000000000a7");
    private static readonly Guid MalformedNameType = Guid.Parse("33960000-0000-4000-8000-0000000000a8");

    private static readonly Guid LiveContact = Guid.Parse("33960000-0000-4000-8000-0000000000b3");
    private static readonly Guid LiveMemo = Guid.Parse("33960000-0000-4000-8000-0000000000b4");

    /// <summary>Every record type the resolver classifies as a root or an intermediate (its kind table, pinned literally).</summary>
    private static readonly string[] WalkableTables =
    [
        "email", "sprk_agreement", "sprk_analysis", "sprk_billingevent", "sprk_budget", "sprk_communication", "sprk_document",
        "sprk_event", "sprk_invoice", "sprk_matter", "sprk_memo", "sprk_project", "sprk_reportcard", "sprk_servicerequest",
        "sprk_todo", "sprk_workassignment",
        // spaarke-ip-module-r1 task 030: the IP family (a root) and the rows that hang off it (intermediates).
        "sprk_ipfamily", "sprk_ipinventorlink", "sprk_ipownership", "sprk_ipright", "sprk_iprightlink",
        // task 050: the right's trademark class and design item rows (intermediates under the right).
        "sprk_ipdesignitem", "sprk_iptrademarkclass",
    ];

    private static readonly Guid LiveMatter = Guid.Parse("33960000-0000-4000-8000-0000000000b1");
    private static readonly Guid LiveProject = Guid.Parse("33960000-0000-4000-8000-0000000000b2");
    private static readonly Guid DeletedMatter = Guid.Parse("33960000-0000-4000-8000-0000000000c1");

    private readonly Mock<IGenericEntityService> _dataverse = new(MockBehavior.Strict);
    private readonly Dictionary<string, List<Entity>> _pairRows = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<Guid>> _live = new(StringComparer.Ordinal);
    private readonly Dictionary<Guid, string> _typeNames = new();
    private readonly List<QueryExpression> _queries = [];
    private readonly HashSet<string> _failingTables = new(StringComparer.Ordinal);
    private readonly HashSet<string> _failingScans = new(StringComparer.Ordinal);
    private readonly List<string> _idColumnViolations = [];
    private Action<QueryExpression>? OnPairScan { get; set; }
    private readonly DanglingRegardingPairReportOptions _options = new() { Enabled = true };
    private readonly CapturingLogger _logger = new();

    public DanglingRegardingPairReportJobTests()
    {
        _typeNames[MatterType] = "sprk_matter";
        _typeNames[ProjectType] = "sprk_project";
        _typeNames[BlankType] = "  ";
        _typeNames[ContactType] = "contact";
        _typeNames[EventType] = "sprk_event";
        _typeNames[WidgetType] = "sprk_widget";
        _typeNames[MalformedNameType] = "sprk_matter; drop table";
        _live["sprk_matter"] = [LiveMatter];
        _live["sprk_project"] = [LiveProject];
        _live["contact"] = [LiveContact];
        _live["sprk_memo"] = [LiveMemo];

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
        line.Should().Contain($"table=sprk_todo row={row.Id} pair={DeletedMatter} type=sprk_matter category=target_missing targetKind=root")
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
        lines.Should().ContainSingle(l => l.Contains($"row={goneType.Id}") && l.Contains("category=type_unknown") && l.Contains($"typeId={GoneType}"));
        lines.Should().ContainSingle(l => l.Contains($"row={blankType.Id}") && l.Contains("category=type_unknown") && l.Contains($"typeId={BlankType}"));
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
    public async Task AnUntypedDocumentPair_IsLookedUpInEveryWalkableTable_AndIsTargetMissingOnlyWhenNoneHoldsIt()
    {
        var dangling = PairRow("sprk_document", DeletedMatter.ToString(), typeId: null);
        PairRow("sprk_document", LiveMatter.ToString(), typeId: null);

        // A memo is no link target of a document, but it is a walkable table: a pair naming a live memo is not dangling.
        PairRow("sprk_document", LiveMemo.ToString(), typeId: null);

        var result = await RunAsync();

        var line = FindingLines().Should().ContainSingle().Subject;
        line.Should().Contain($"table=sprk_document row={dangling.Id} pair={DeletedMatter} type=- category=target_missing targetKind=-")
            .And.Contain("untyped=True");
        Counts(result).GetProperty("byTable").GetProperty("sprk_document").GetProperty("target_missing").GetInt32().Should().Be(1);

        // Every root and intermediate table of the resolver's kind table, each once, and no party table.
        var looked = _queries.Where(q => !IsPairScan(q)).Select(q => q.EntityName).ToList();
        looked.Should().BeEquivalentTo(WalkableTables).And.OnlyHaveUniqueItems();
        looked.Should().NotContain(["contact", "account", "sprk_organization", "sprk_timekeeper"]);
        _queries.Single(q => q.EntityName == "email").ColumnSet.Columns.Should().Equal("activityid");
    }

    [Fact]
    public void TheWalkableTables_AreTheResolversRootAndIntermediateKinds()
    {
        var classified = RecordContainerResolver.ChildAncestorLinks.WalkedRegardingPairTables[0].ClassifiedTypes;
        classified.Where(t => t.Kind is RecordContainerResolver.ChildAncestorLinks.RecordKind.Root
                or RecordContainerResolver.ChildAncestorLinks.RecordKind.Intermediate)
            .Select(t => t.Type).Should().BeEquivalentTo(WalkableTables);
    }

    [Fact]
    public async Task APairNamingADeletedIntermediate_IsTargetMissing_WithTargetKindIntermediate()
    {
        var row = PairRow("sprk_todo", DeletedMatter.ToString(), EventType);

        await RunAsync();

        FindingLines().Should().ContainSingle().Which.Should()
            .Contain($"row={row.Id} pair={DeletedMatter} type=sprk_event category=target_missing targetKind=intermediate");
    }

    [Fact]
    public async Task APartyTypedPairWhoseTargetIsMissing_IsCountedOnly_NeverAFindingLine()
    {
        PairRow("sprk_event", DeletedMatter.ToString(), ContactType);
        PairRow("sprk_todo", LiveContact.ToString(), ContactType);

        var result = await RunAsync();

        FindingLines().Should().BeEmpty("a party adds nothing to the walk, so a missing one strands nothing");
        var counts = Counts(result);
        counts.GetProperty("partyTypeMissing").GetInt32().Should().Be(1);
        counts.GetProperty("findings").GetInt32().Should().Be(0);
        _logger.Lines.Should().ContainSingle(l => l.Contains(" summary ")).Which.Should().Contain("partyTypeMissing=1");
    }

    [Fact]
    public async Task AnUnclassifiedType_IsReportedTypeUnclassified_AndItsTableIsNeverQueried()
    {
        var row = PairRow("sprk_todo", DeletedMatter.ToString(), WidgetType);

        var result = await RunAsync();

        FindingLines().Should().ContainSingle().Which.Should()
            .Contain($"row={row.Id} pair={DeletedMatter} type=sprk_widget category=type_unclassified targetKind=-");
        _queries.Should().OnlyContain(q => IsPairScan(q) || q.EntityName == "sprk_recordtype_ref");
        Counts(result).GetProperty("byTable").GetProperty("sprk_todo").GetProperty("type_unclassified").GetInt32().Should().Be(1);
    }

    [Fact]
    public async Task ATypeNameThatIsNotALogicalName_IsLoggedAsADash_AndNeverQueried()
    {
        var row = PairRow("sprk_event", DeletedMatter.ToString(), MalformedNameType);

        await RunAsync();

        FindingLines().Should().ContainSingle().Which.Should()
            .Contain($"row={row.Id} pair={DeletedMatter} type=- category=type_unclassified").And.Contain($"typeId={MalformedNameType}");
        _logger.Lines.Should().NotContain(l => l.Contains("drop", StringComparison.OrdinalIgnoreCase));
        _queries.Should().OnlyContain(q => IsPairScan(q) || q.EntityName == "sprk_recordtype_ref");
    }

    [Theory]
    [InlineData("sprk_matter", "sprk_matter")]
    [InlineData("contact", "contact")]
    [InlineData("Sprk_Matter", "-")]
    [InlineData("sprk_matter; drop", "-")]
    [InlineData("1sprk", "-")]
    [InlineData("sprk_matter\n", "-")]
    [InlineData(null, "-")]
    public void LoggableTypeName_PassesOnlyAWellFormedLogicalName(string? name, string logged) =>
        DanglingRegardingPairReportJob.LoggableTypeName(name).Should().Be(logged);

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
    public async Task ATableWhoseExistenceQueryFails_IsReportedUncheckedPerRow_NeverMissing()
    {
        _failingTables.Add("sprk_matter");
        var row = PairRow("sprk_todo", DeletedMatter.ToString(), MatterType);

        var result = await RunAsync();

        FindingLines().Should().ContainSingle().Which.Should()
            .Contain($"table=sprk_todo row={row.Id} pair={DeletedMatter} type=sprk_matter category=unchecked");
        var counts = Counts(result);
        counts.GetProperty("unchecked").GetInt32().Should().Be(1);
        counts.GetProperty("findings").GetInt32().Should().Be(0, "an unchecked pair is not a finding");
        counts.GetProperty("byTable").GetProperty("sprk_todo").GetProperty("unchecked").GetInt32().Should().Be(1);
        result.Success.Should().BeTrue();
        result.ErrorMessage.Should().Contain("could not be checked");
    }

    [Fact]
    public async Task UncheckedLines_CountAgainstTheCap()
    {
        _options.MaxFindingLines = 1;
        _failingTables.Add("sprk_matter");
        PairRow("sprk_todo", DeletedMatter.ToString(), MatterType);
        PairRow("sprk_event", DeletedMatter.ToString(), MatterType);

        var result = await RunAsync();

        FindingLines().Should().ContainSingle().Which.Should().Contain("category=unchecked");
        var counts = Counts(result);
        counts.GetProperty("unchecked").GetInt32().Should().Be(2);
        counts.GetProperty("capped").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task OneTablesScanFailing_DoesNotAbortTheRun_TheOtherTablesAreStillScanned()
    {
        _failingScans.Add("sprk_event");
        PairRow("sprk_event", DeletedMatter.ToString(), MatterType);
        var todo = PairRow("sprk_todo", DeletedMatter.ToString(), MatterType);

        var result = await RunAsync();

        _queries.Where(IsPairScan).Select(q => q.EntityName).Should().Equal(
            RecordContainerResolver.ChildAncestorLinks.WalkedRegardingPairTables.Select(t => t.Table));
        FindingLines().Should().ContainSingle().Which.Should().Contain($"row={todo.Id}");
        var counts = Counts(result);
        counts.GetProperty("tablesFailed").GetInt32().Should().Be(1);
        counts.GetProperty("failedTables").EnumerateArray().Select(e => e.GetString()).Should().Equal("sprk_event");
        counts.GetProperty("tablesScanned").GetInt32().Should().Be(
            RecordContainerResolver.ChildAncestorLinks.WalkedRegardingPairTables.Length - 1);
        result.Success.Should().BeTrue();
        result.ErrorMessage.Should().Contain("1 tables could not be scanned (sprk_event)");
    }

    [Fact]
    public async Task Cancellation_Propagates_AndIsNotCountedAsAFailedTable()
    {
        using var cts = new CancellationTokenSource();
        PairRow("sprk_analysis", DeletedMatter.ToString(), MatterType);
        OnPairScan = _ => cts.Cancel();

        var act = async () => await RunAsync(cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        _queries.Where(IsPairScan).Should().ContainSingle("the run stops at the first table once cancelled");
        _logger.Lines.Should().NotContain(l => l.Contains("still scanned"));
        _logger.Lines.Should().ContainSingle(l => l.Contains("attempt") && l.Contains("failed=True"));
    }

    [Fact]
    public async Task ACancelledQuery_Propagates_RatherThanBeingCountedAFailedTable()
    {
        using var cts = new CancellationTokenSource();
        OnPairScan = _ =>
        {
            cts.Cancel();
            throw new OperationCanceledException(cts.Token);
        };

        var act = async () => await RunAsync(cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        _queries.Where(IsPairScan).Should().ContainSingle();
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
            OnPairScan?.Invoke(q);
            if (_failingScans.Contains(q.EntityName))
            {
                throw new InvalidOperationException("scan refused");
            }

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

        // Pinned here, not taken from the job: an email's id is activityid, every other table's is {table}id. Recorded rather
        // than thrown, because the job counts a query that throws as unchecked; RunAsync asserts none.
        var idColumn = q.EntityName == "email" ? "activityid" : q.EntityName + "id";
        if (condition.AttributeName != idColumn || !q.ColumnSet.Columns.SequenceEqual([idColumn]))
        {
            _idColumnViolations.Add($"{q.EntityName}: filtered on {condition.AttributeName}, selected {string.Join(",", q.ColumnSet.Columns)}");
        }

        if (_failingTables.Contains(q.EntityName))
        {
            throw new InvalidOperationException("query refused");
        }

        var live = _live.TryGetValue(q.EntityName, out var set) ? set : [];
        return new EntityCollection(ids.Where(live.Contains).Select(id => new Entity(q.EntityName, id)).ToList());
    }

    private async Task<JobRunResult> RunAsync(CancellationToken ct = default)
    {
        var services = new ServiceCollection();
        services.AddSingleton(_dataverse.Object);
        using var provider = services.BuildServiceProvider();

        var job = new DanglingRegardingPairReportJob(
            provider.GetRequiredService<IServiceScopeFactory>(),
            new StaticOptionsMonitor(_options),
            TimeProvider.System,
            _logger);

        var result = await job.ExecuteAsync(
            new JobRunContext(Guid.NewGuid(), "corr-3396", JobRunTrigger.ManualAdmin, new Dictionary<string, object>()),
            ct);
        _idColumnViolations.Should().BeEmpty("every existence query filters on and selects the table's primary id column");
        return result;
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
