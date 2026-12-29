using System.Reflection;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.ContractEngine;
using Sprk.Bff.Api.Services.Ai.PlaybookRuns;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Intake.Engine;
using Sprk.Bff.Api.Tests.Services.Ai.ContractEngine;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Ai.PlaybookRuns;

/// <summary>
/// The key-term table's use of <see cref="PlaybookRunRecordStore"/> (specialist-legal-agents-contracts-r2 task 022 part B, FR-19): the run records the <c>key-terms</c> operation in its existing
/// input context; one <c>cell:</c> row per agreement and column and a closing row, through the existing node-run create path, written only while the run is Running, with derived ids
/// (a repeated or concurrent delivery creates one row per cell), readable only once the closing row commits them, to the run's starter only, and hidden from every playbook-run read by the one
/// exclusion rule (<see cref="EngineNodeRunName.IsEngineRow"/>). The same shape as <c>RedlineRunStoreTests</c>. In-memory Dataverse (<see cref="ContractRunDataverse"/>).
/// </summary>
public sealed class KeyTermCellRunStoreTests
{
    private const string RunTable = ContractRunDataverse.RunTable;
    private const string NodeTable = ContractRunDataverse.NodeRunTable;
    private const string Hash = "sha256:cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc";

    private static readonly Guid Owner = Guid.Parse("21000000-0000-4000-8000-00000000002a");
    private static readonly Guid OwnerOid = Guid.Parse("11000000-0000-4000-8000-00000000002a");
    private static readonly Guid Other = Guid.Parse("21000000-0000-4000-8000-00000000002b");
    private static readonly Guid OtherOid = Guid.Parse("11000000-0000-4000-8000-00000000002b");

    private static readonly Guid DocA = Guid.Parse("0a0a0a0a-0022-4022-8022-0000000000a1");
    private static readonly Guid DocB = Guid.Parse("0a0a0a0a-0022-4022-8022-0000000000b2");

    private readonly ContractRunDataverse _dataverse = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 10, 10, 0, 0, TimeSpan.Zero));
    private readonly PlaybookRunRecordStore _store;
    private readonly ReviewIdentityService _identity;

    public KeyTermCellRunStoreTests()
    {
        _store = new PlaybookRunRecordStore(_dataverse);
        _identity = new ReviewIdentityService(_store, NullLogger<ReviewIdentityService>.Instance, _time);
        _dataverse.AddUser(Owner, OwnerOid);
        _dataverse.AddUser(Other, OtherOid);
    }

    private async Task<Guid> StartAsync(string? operation = KeyTermCellRowName.RunOperation, Guid? by = null)
    {
        var issue = await _identity.IssueAsync(
            new ReviewRunStart { TriggeredBy = by ?? Owner, ReviewType = "msa", ReviewSide = "customer", ProfileHash = Hash, ReviewOperation = operation }, CancellationToken.None);
        issue.IsIssued.Should().BeTrue();
        return issue.Identity!.RunId;
    }

    private static AgreementKeyTermCell Cell(string columnId, string state = "found", string value = "USD 1,000,000", string quote = "Liability is capped at USD 1,000,000.", string clause = "9.1",
        string? rating = "YELLOW", string note = "", string check = "verified") =>
        new(columnId, state, value, quote, clause, rating, note, check);

    private static IReadOnlyList<StoredKeyTermColumn> Columns() =>
        [new("liability-cap", "Liability cap", "amount"), new("governing-law", "Governing law", "text")];

    private static StoredKeyTermCells Table(params Guid[] documents) =>
        new(
            Columns(),
            (documents.Length == 0 ? [DocA, DocB] : documents)
                .SelectMany(d => new[]
                {
                    new StoredKeyTermCell(d, Cell("liability-cap")),
                    new StoredKeyTermCell(d, Cell("governing-law", value: "England and Wales", quote: "This agreement is governed by the laws of England and Wales.", clause: "14", rating: null)),
                })
                .ToList())
        {
            ActionVersion = AgreementKeyTermsAction.Version,
        };

    private Task<bool> RecordAsync(Guid runId, StoredKeyTermCells? table = null) =>
        _store.RecordKeyTermCellsAsync(runId, table ?? Table(), _time.GetUtcNow(), CancellationToken.None);

    private async Task<StoredReviewRunDetail?> ReadAsync(Guid runId, Guid? oid = null) =>
        await _store.GetOwnedReviewRunDetailAsync(runId, (oid ?? OwnerOid).ToString("D"), _time.GetUtcNow(), CancellationToken.None);

    private Task CompleteAsync(Guid runId) => _store.CompleteRunIfRunningAsync(runId, _time.GetUtcNow(), CancellationToken.None);

    private string CellName(Guid document, string column) => $"cell:{document:N}@{column}";

    // ---------------------------------------------------------------------------------------------------------------------------
    // The row names and the one exclusion rule
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void TheCellRowName_RoundTrips_AndIsHiddenByTheOneExclusionRule()
    {
        var name = KeyTermCellRowName.Build(DocA, "liability-cap");

        name.Should().Be("cell:0a0a0a0a002240228022" + "0000000000a1@liability-cap");
        KeyTermCellRowName.TryParse(name, out var document, out var column).Should().BeTrue();
        (document, column).Should().Be((DocA, "liability-cap"));
        EngineNodeRunName.TryParse(name, out _, out _).Should().BeFalse();
        PositionOutcomeRowName.TryParse(name, out _, out _).Should().BeFalse();
        RedlineChangeRowName.TryParse(name, out _, out _).Should().BeFalse();
        EngineNodeRunName.IsEngineRow(name, hasPlaybookNode: false).Should().BeTrue("the one exclusion rule hides a cell row from a playbook run's node view");
        EngineNodeRunName.IsEngineRow(name, hasPlaybookNode: true).Should().BeFalse("a row of a real playbook node is never excluded, whatever it is called");
    }

    [Fact]
    public void TheClosingRowName_RoundTrips_IsNotACellRow_AndIsHiddenToo()
    {
        var name = KeyTermCellRowName.BuildEnd(12);

        name.Should().Be("cell:end@12");
        KeyTermCellRowName.TryParseEnd(name, out var count).Should().BeTrue();
        count.Should().Be(12);
        KeyTermCellRowName.TryParse(name, out _, out _).Should().BeFalse("the closing row is not a cell row");
        EngineNodeRunName.IsEngineRow(name, hasPlaybookNode: false).Should().BeTrue();
    }

    [Theory]
    [InlineData("")]
    [InlineData("Liability-Cap")]
    [InlineData("liability_cap")]
    [InlineData("-liability")]
    [InlineData("liability--cap")]
    [InlineData("liability-cap\n")]
    public void TheCellRowName_RefusesAColumnIdThatIsNotKebabCase(string columnId)
    {
        var act = () => KeyTermCellRowName.Build(DocA, columnId);

        act.Should().Throw<ArgumentException>();
    }

    // #4594: a match timeout is wall-clock time, so on a busy machine a valid short id threw RegexMatchTimeoutException and the table was not stored.
    [Theory]
    [InlineData(typeof(KeyTermCellRowName), 2)]
    [InlineData(typeof(RedlineChangeRowName), 4)]
    [InlineData(typeof(PositionOutcomeRowName), 2)]
    [InlineData(typeof(EngineNodeRunName), 1)]
    [InlineData(typeof(ContractEngineDispatchService), 1)]
    [InlineData(typeof(PlaybookExportMapper), 1)]
    public void TheIdPatterns_DoNotDependOnAWallClockLimit(Type type, int patterns)
    {
        var found = type.GetFields(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
            .Where(f => f.FieldType == typeof(Regex)).Select(f => (Regex)f.GetValue(null)!).ToList();

        found.Should().HaveCount(patterns);
        found.Should().OnlyContain(r => r.MatchTimeout == Regex.InfiniteMatchTimeout, "a valid id is accepted whatever the load on the machine");
        found.Should().OnlyContain(r => r.Options.HasFlag(RegexOptions.NonBacktracking), "without a timeout the match itself has to be linear");
    }

    [Fact]
    public void TheCellRowName_RefusesNoDocument_AndAColumnIdOverTheLabelBound()
    {
        var noDocument = () => KeyTermCellRowName.Build(Guid.Empty, "a");
        var tooLong = () => KeyTermCellRowName.Build(DocA, new string('a', AgreementKeyTermsLimits.MaxLabelChars + 1));
        noDocument.Should().Throw<ArgumentException>();
        tooLong.Should().Throw<ArgumentException>();
        KeyTermCellRowName.Build(DocA, new string('a', AgreementKeyTermsLimits.MaxLabelChars)).Length.Should().BeLessThan(PositionOutcomeRowName.MaxNameLength);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("cell:")]
    [InlineData("cell:end")]
    [InlineData("cell:end@")]
    [InlineData("cell:end@012")]
    [InlineData("cell:end@-1")]
    [InlineData("cell:0a0a0a0a0022402280220000000000a1")]
    [InlineData("cell:0a0a0a0a0022402280220000000000a1@")]
    [InlineData("cell:0A0A0A0A0022402280220000000000A1@liability-cap")]
    [InlineData("cell:0a0a0a0a-0022-4022-8022-0000000000a1@liability-cap")]
    [InlineData("cell:00000000000000000000000000000000@liability-cap")]
    [InlineData("change:c1@meets")]
    [InlineData("engine:review-segment@1")]
    public void TheCellRowName_ReadsOnlyWhatItWrote(string? name)
    {
        KeyTermCellRowName.TryParse(name, out _, out _).Should().BeFalse();
        KeyTermCellRowName.TryParseEnd(name is null || name.StartsWith("cell:end@", StringComparison.Ordinal) ? name : null, out _).Should().BeFalse();
    }

    /// <summary>The must-fire and must-not-fire controls of the exclusion rule: the new prefix is added, every other answer is unchanged, nothing broader is.</summary>
    [Theory]
    [InlineData("engine:review-segment@1", false, true)]
    [InlineData("position:msa.term@meets", false, true)]
    [InlineData("change:c1@deviates", false, true)]
    [InlineData("cell:end@3", false, true)]
    [InlineData("cell:0a0a0a0a0022402280220000000000a1@liability-cap", false, true)]
    [InlineData("cell:end@3", true, false)]
    [InlineData("cells", false, false)]
    [InlineData("Cell:end@3", false, false)]
    [InlineData("x-cell:end@3", false, false)]
    [InlineData("Extract entities", false, false)]
    public void TheExclusionRule_HidesTheCellRows_AndNothingElse(string name, bool hasPlaybookNode, bool hidden)
    {
        EngineNodeRunName.IsEngineRow(name, hasPlaybookNode).Should().Be(hidden);
    }

    [Fact]
    public void TheCellRowId_DerivesFromTheRunTheAgreementAndTheColumnOnly()
    {
        var run = Guid.NewGuid();

        KeyTermCellRowName.RowId(run, DocA, "liability-cap").Should().Be(KeyTermCellRowName.RowId(run, DocA, "liability-cap"));
        KeyTermCellRowName.RowId(run, DocA, "liability-cap").Should().NotBe(KeyTermCellRowName.RowId(run, DocB, "liability-cap"));
        KeyTermCellRowName.RowId(run, DocA, "liability-cap").Should().NotBe(KeyTermCellRowName.RowId(run, DocA, "governing-law"));
        KeyTermCellRowName.RowId(run, DocA, "liability-cap").Should().NotBe(KeyTermCellRowName.RowId(Guid.NewGuid(), DocA, "liability-cap"));
        KeyTermCellRowName.RowId(run, DocA, "liability-cap").Should().NotBe(KeyTermCellRowName.EndRowId(run));
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // The run records the function in its existing input context
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TheStoredInputContext_OfAKeyTermRun_NamesTheOperation_AndAReviewsIsByteIdenticalToBefore()
    {
        var keyTerms = await StartAsync();
        var review = await StartAsync(operation: null);

        _dataverse.Row(RunTable, keyTerms)!.GetAttributeValue<string>("sprk_inputcontextjson").Should().Contain("\"reviewOperation\":\"key-terms\"");
        _dataverse.Row(RunTable, review)!.GetAttributeValue<string>("sprk_inputcontextjson").Should().NotContain("reviewOperation");
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // Writer: writes and commits a set, on existing columns, the closing row last
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Record_WritesOneRowPerAgreementAndColumn_InOrder_WithDerivedIds_ThenTheClosingRow_OnExistingColumns()
    {
        var runId = await StartAsync();

        (await RecordAsync(runId)).Should().BeTrue();

        var rows = _dataverse.NodeRows(runId).OrderBy(r => r.GetAttributeValue<int>("sprk_sequence")).ToList();
        rows.Select(r => r.GetAttributeValue<string>("sprk_name")).Should().Equal(
            CellName(DocA, "liability-cap"), CellName(DocA, "governing-law"), CellName(DocB, "liability-cap"), CellName(DocB, "governing-law"), "cell:end@4");
        rows.Select(r => r.GetAttributeValue<int>("sprk_sequence")).Should().Equal(1, 2, 3, 4, 5);
        rows.Select(r => r.Id).Should().Equal(
            KeyTermCellRowName.RowId(runId, DocA, "liability-cap"), KeyTermCellRowName.RowId(runId, DocA, "governing-law"),
            KeyTermCellRowName.RowId(runId, DocB, "liability-cap"), KeyTermCellRowName.RowId(runId, DocB, "governing-law"), KeyTermCellRowName.EndRowId(runId));
        rows.SelectMany(r => r.Attributes.Keys).Distinct().Should().BeSubsetOf(
            ["sprk_name", "sprk_playbookrunid", "sprk_status", "sprk_sequence", "sprk_startedon", "sprk_completedon", "sprk_outputjson", "versionnumber"],
            "only columns the node-run table already has");
        _dataverse.Created.Select(e => e.GetAttributeValue<string>("sprk_name")).Last().Should().Be("cell:end@4", "the closing row is written last");
        (await _store.IsKeyTermCellsCommittedAsync(runId, CancellationToken.None)).Should().BeTrue();
    }

    [Fact]
    public async Task Record_KeepsOnlyTheBoundedFields_AndOmitsEmptyOnes()
    {
        var runId = await StartAsync();
        var table = new StoredKeyTermCells(
            [new("term", "Term", "duration")],
            [new StoredKeyTermCell(DocA, new AgreementKeyTermCell("term", "not-stated", string.Empty, string.Empty, string.Empty, null, string.Empty, "unchecked"))]);

        await RecordAsync(runId, table);

        var cell = _dataverse.NodeRows(runId).Single(r => r.GetAttributeValue<string>("sprk_name") == CellName(DocA, "term")).GetAttributeValue<string>("sprk_outputjson");
        cell.Should().Be("{\"state\":\"not-stated\",\"quoteCheck\":\"unchecked\"}");
        var end = _dataverse.NodeRows(runId).Single(r => r.GetAttributeValue<string>("sprk_name") == "cell:end@1").GetAttributeValue<string>("sprk_outputjson");
        end.Should().Be($"{{\"columns\":[{{\"columnId\":\"term\",\"label\":\"Term\",\"type\":\"duration\"}}],\"agreements\":[\"{DocA:N}\"]}}");
    }

    [Fact]
    public async Task Record_TheClosingRow_KeepsTheColumnsInOrder_TheAgreements_AndTheActionVersion()
    {
        var runId = await StartAsync();
        await RecordAsync(runId);
        await CompleteAsync(runId);

        var table = (await ReadAsync(runId))!.KeyTerms!;

        table.Columns.Select(c => c.ColumnId).Should().Equal("liability-cap", "governing-law");
        table.Columns.Select(c => c.Label).Should().Equal("Liability cap", "Governing law");
        table.Agreements.Should().Equal(DocA, DocB);
        table.ActionVersion.Should().Be("AGREEMENT-KEY-TERMS@v1");
    }

    [Fact]
    public async Task Record_ABadActionVersion_IsRefused()
    {
        var runId = await StartAsync();

        var act = () => RecordAsync(runId, Table() with { ActionVersion = "not a version" });

        await act.Should().ThrowAsync<ArgumentException>();
        _dataverse.NodeRows(runId).Should().BeEmpty();
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // Writer: redelivery is idempotent
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Record_Repeated_CreatesNothingTwice_AndAPartlyWrittenSetIsFinished()
    {
        var runId = await StartAsync();
        var created = 0;
        _dataverse.FailCreateWhen = e => e.LogicalName == NodeTable && ++created == 3;

        var act = () => RecordAsync(runId);
        await act.Should().ThrowAsync<InvalidOperationException>();
        _dataverse.NodeRows(runId).Should().HaveCount(2, "two cell rows were written before the fault");
        (await _store.IsKeyTermCellsCommittedAsync(runId, CancellationToken.None)).Should().BeFalse();
        _dataverse.FailCreateWhen = null;

        (await RecordAsync(runId)).Should().BeTrue();
        (await RecordAsync(runId)).Should().BeTrue();

        _dataverse.NodeRows(runId).Should().HaveCount(5);
        _dataverse.NodeRows(runId).Select(r => r.GetAttributeValue<string>("sprk_name")).Should().OnlyHaveUniqueItems();
        (await _store.IsKeyTermCellsCommittedAsync(runId, CancellationToken.None)).Should().BeTrue();
    }

    [Fact]
    public async Task Record_TheFirstAnswerForACellWins_ALaterDifferentOneIsNotRecorded()
    {
        var runId = await StartAsync();
        var first = new StoredKeyTermCells([new("term", "Term", "text")], [new StoredKeyTermCell(DocA, Cell("term", value: "First"))]);
        var second = new StoredKeyTermCells([new("term", "Term", "text")], [new StoredKeyTermCell(DocA, Cell("term", value: "Second"))]);
        await RecordAsync(runId, first);

        await RecordAsync(runId, second);
        await CompleteAsync(runId);

        (await ReadAsync(runId))!.KeyTerms!.Cells.Single().Cell.Value.Should().Be("First");
    }

    [Fact]
    public async Task Record_TwoDeliveriesOfTheSameTable_ThatBothPassedThePreRead_LeaveExactlyOneRowPerCell_AndTheTableIsCommitted()
    {
        var runId = await StartAsync();
        var inRival = false;
        _dataverse.BeforeCreate = created =>
        {
            if (inRival || created.LogicalName != NodeTable || created.GetAttributeValue<string>("sprk_name") != CellName(DocA, "governing-law"))
            {
                return;
            }

            // The rival delivery carries the SAME table and writes all of it (its cells and its closing row) while the first delivery is between its pre-read and its create.
            inRival = true;
            try
            {
                RecordAsync(runId).GetAwaiter().GetResult().Should().BeTrue();
            }
            finally
            {
                inRival = false;
            }
        };

        var act = () => RecordAsync(runId);
        (await act.Should().NotThrowAsync("a collision means the cell is already recorded: the first answer wins and nothing is retried")).Subject.Should().BeTrue();

        _dataverse.NodeRows(runId).Select(r => r.Id).Should().OnlyHaveUniqueItems();
        _dataverse.NodeRows(runId).Should().HaveCount(5, "one row per cell and one closing row, whoever wrote them");
        (await _store.IsKeyTermCellsCommittedAsync(runId, CancellationToken.None)).Should().BeTrue();
        await CompleteAsync(runId);
        (await ReadAsync(runId))!.KeyTerms!.Cells.Should().HaveCount(4);
    }

    [Fact]
    public async Task Record_ATableOfAnotherShapeThanTheClosingRowAlreadyThere_ReturnsFalse_WritesNothing_AndTheStoredTableStays()
    {
        var runId = await StartAsync();
        await RecordAsync(runId, Table(DocA, DocB));
        var before = _dataverse.NodeRows(runId).Select(r => r.Id).ToList();
        var oneAgreement = Table(DocA);
        var otherColumns = new StoredKeyTermCells([new("term", "Term", "text")], [new StoredKeyTermCell(DocA, Cell("term")), new StoredKeyTermCell(DocB, Cell("term"))]);
        var reordered = Table(DocB, DocA);

        (await RecordAsync(runId, oneAgreement)).Should().BeFalse("a writer that sends one agreement per call is answered false, never 'recorded'");
        (await RecordAsync(runId, otherColumns)).Should().BeFalse();
        (await RecordAsync(runId, reordered)).Should().BeFalse("the agreements are part of the shape, in order");

        _dataverse.NodeRows(runId).Select(r => r.Id).Should().Equal(before, "nothing was written");
        (await _store.IsKeyTermCellsCommittedAsync(runId, CancellationToken.None)).Should().BeTrue("the stored table is still the one the first closing row describes");
        await CompleteAsync(runId);
        (await ReadAsync(runId))!.KeyTerms!.Agreements.Should().Equal(DocA, DocB);
    }

    [Fact]
    public async Task Record_ARivalOfAnotherShapeThatGotItsClosingRowInFirst_MakesThisDeliveryReturnFalse_AndItsCellsAreNotACommittedTable()
    {
        var runId = await StartAsync();
        var inRival = false;
        _dataverse.BeforeCreate = created =>
        {
            if (inRival || created.LogicalName != NodeTable || created.GetAttributeValue<string>("sprk_name") != CellName(DocA, "governing-law"))
            {
                return;
            }

            inRival = true;
            try
            {
                RecordAsync(runId, Table(DocA)).GetAwaiter().GetResult().Should().BeTrue();
            }
            finally
            {
                inRival = false;
            }
        };

        // This delivery's own pre-read saw no closing row, so it goes on and finishes (its cells for DocB are stray rows beside the rival's shape): the stored table is the rival's closing row's
        // shape and the extra rows make the count differ, so no table is committed; a retry then reads the closing row and answers false.
        await RecordAsync(runId, Table(DocA, DocB));
        (await _store.IsKeyTermCellsCommittedAsync(runId, CancellationToken.None)).Should().BeFalse("two shapes were written to one run: the count says so and no table is shown");
        (await RecordAsync(runId, Table(DocA, DocB))).Should().BeFalse("on a retry the existing closing row decides");
    }
    [Fact]
    public async Task Record_ACreateThatFailsForAnyOtherReason_IsStillThrown_SoTheCallerRetries()
    {
        var runId = await StartAsync();
        _dataverse.FailCreateWhen = e => e.LogicalName == NodeTable;

        var act = () => RecordAsync(runId);

        await act.Should().ThrowAsync<InvalidOperationException>();
        _dataverse.NodeRows(runId).Should().BeEmpty();
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // Writer: a run that is not running is not written (MUST FIRE for each non-Running state, MUST NOT FIRE for a Running one)
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Record_ForARunningRun_ReturnsTrue_MustNotFire()
    {
        var runId = await StartAsync();

        (await RecordAsync(runId)).Should().BeTrue();

        _dataverse.NodeRows(runId).Should().HaveCount(5);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public async Task Record_ForARunThatIsNotRunning_WritesNothing_ReturnsFalse_MustFire(int state)
    {
        var runId = await StartAsync();
        _dataverse.ChangeBehindTheBack(RunTable, runId, new Dictionary<string, object> { ["sprk_status"] = new OptionSetValue(state) });

        (await RecordAsync(runId)).Should().BeFalse();

        _dataverse.NodeRows(runId).Should().BeEmpty();
        _dataverse.Created.Should().NotContain(e => e.LogicalName == NodeTable);
    }

    [Fact]
    public async Task Record_ForAStaleRunningRun_OrARunThatIsGone_WritesNothing()
    {
        var runId = await StartAsync();
        var now = _time.GetUtcNow().UtcDateTime;
        _dataverse.ChangeBehindTheBack(RunTable, runId, new Dictionary<string, object> { ["modifiedon"] = now.AddMinutes(-90), ["sprk_startedon"] = now.AddMinutes(-90) });

        (await RecordAsync(runId)).Should().BeFalse();
        (await RecordAsync(Guid.NewGuid())).Should().BeFalse();

        _dataverse.Created.Should().NotContain(e => e.LogicalName == NodeTable);
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // Writer: over a bound is refused, nothing written
    // ---------------------------------------------------------------------------------------------------------------------------

    private static StoredKeyTermCells Grid(int agreements, int columns, Func<AgreementKeyTermCell, AgreementKeyTermCell>? shape = null)
    {
        var cols = Enumerable.Range(1, columns).Select(i => new StoredKeyTermColumn($"col-{i}", $"Column {i}", "text")).ToList();
        var docs = Enumerable.Range(1, agreements).Select(i => Guid.Parse($"0a0a0a0a-0022-4022-8022-{i:D12}")).ToList();
        return new StoredKeyTermCells(
            cols,
            docs.SelectMany(d => cols.Select(c => new StoredKeyTermCell(d, shape is null ? Cell(c.ColumnId, rating: null) : shape(Cell(c.ColumnId, rating: null))))).ToList());
    }

    [Fact]
    public async Task Record_AtTheLargestTable_IsWritten_AndOneMoreColumnOrAgreementIsRefused()
    {
        var runId = await StartAsync();

        (await RecordAsync(runId, Grid(KeyTermCellRowName.MaxAgreements, KeyTermCellRowName.MaxColumns))).Should().BeTrue();
        _dataverse.NodeRows(runId).Should().HaveCount((KeyTermCellRowName.MaxAgreements * KeyTermCellRowName.MaxColumns) + 1);

        var another = await StartAsync();
        var tooManyColumns = () => RecordAsync(another, Grid(1, KeyTermCellRowName.MaxColumns + 1));
        var tooManyAgreements = () => RecordAsync(another, Grid(KeyTermCellRowName.MaxAgreements + 1, 1));
        await tooManyColumns.Should().ThrowAsync<ArgumentException>();
        await tooManyAgreements.Should().ThrowAsync<ArgumentException>();
        _dataverse.NodeRows(another).Should().BeEmpty();
    }

    [Theory]
    [InlineData("value", AgreementKeyTermsLimits.MaxValueChars)]
    [InlineData("quote", AgreementKeyTermsLimits.MaxQuoteChars)]
    [InlineData("clause", AgreementKeyTermsLimits.MaxClauseChars)]
    [InlineData("note", AgreementKeyTermsLimits.MaxNoteChars)]
    public async Task Record_AMemberAtItsBound_IsWritten_OneCharacterOver_IsRefused_NothingWritten(string member, int bound)
    {
        AgreementKeyTermCell With(AgreementKeyTermCell c, int length) => member switch
        {
            "value" => c with { Value = new string('v', length) },
            "quote" => c with { Quote = new string('q', length) },
            "clause" => c with { Clause = new string('c', length) },
            _ => c with { Note = new string('n', length) },
        };

        var fits = await StartAsync();
        (await RecordAsync(fits, Grid(1, 1, c => With(c, bound)))).Should().BeTrue();

        var over = await StartAsync();
        var act = () => RecordAsync(over, Grid(1, 1, c => With(c, bound + 1)));
        await act.Should().ThrowAsync<ArgumentException>();
        _dataverse.NodeRows(over).Should().BeEmpty();
    }

    [Fact]
    public async Task Record_AValueOutsideAClosedSet_AnIncompleteGrid_OrNoRun_IsRefused_NothingWritten()
    {
        var runId = await StartAsync();
        var table = Table();

        var badState = () => RecordAsync(runId, Grid(1, 1, c => c with { State = "maybe" }));
        var badRating = () => RecordAsync(runId, Grid(1, 1, c => c with { Rating = "PURPLE" }));
        var badCheck = () => RecordAsync(runId, Grid(1, 1, c => c with { QuoteCheck = "trust-me" }));
        var missing = () => RecordAsync(runId, table with { Cells = table.Cells.Skip(1).ToList() });
        var twice = () => RecordAsync(runId, table with { Cells = table.Cells.Append(table.Cells[0]).ToList() });
        var strangeColumn = () => RecordAsync(runId, table with { Cells = table.Cells.Append(new StoredKeyTermCell(DocA, Cell("other-column"))).ToList() });
        var noColumns = () => RecordAsync(runId, new StoredKeyTermCells([], []));
        var duplicateColumns = () => RecordAsync(runId, new StoredKeyTermCells([new("a", "A", "text"), new("a", "B", "text")], []));
        var badType = () => RecordAsync(runId, new StoredKeyTermCells([new("a", "A", "colour")], [new StoredKeyTermCell(DocA, Cell("a"))]));
        var noDocument = () => RecordAsync(runId, new StoredKeyTermCells([new("a", "A", "text")], [new StoredKeyTermCell(Guid.Empty, Cell("a"))]));
        var noRun = () => _store.RecordKeyTermCellsAsync(Guid.Empty, table, _time.GetUtcNow(), CancellationToken.None);

        await badState.Should().ThrowAsync<ArgumentException>();
        await badRating.Should().ThrowAsync<ArgumentException>();
        await badCheck.Should().ThrowAsync<ArgumentException>();
        await missing.Should().ThrowAsync<ArgumentException>();
        await twice.Should().ThrowAsync<ArgumentException>();
        await strangeColumn.Should().ThrowAsync<ArgumentException>();
        await noColumns.Should().ThrowAsync<ArgumentException>();
        await duplicateColumns.Should().ThrowAsync<ArgumentException>();
        await badType.Should().ThrowAsync<ArgumentException>();
        await noDocument.Should().ThrowAsync<ArgumentException>();
        await noRun.Should().ThrowAsync<ArgumentException>();
        _dataverse.NodeRows(runId).Should().BeEmpty();
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // Reader: Completed only, committed only, the starter only
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Read_OfACompletedKeyTermRun_CarriesTheCellsAgreementByAgreement_InColumnOrder()
    {
        var runId = await StartAsync();
        await RecordAsync(runId);
        await CompleteAsync(runId);

        var detail = await ReadAsync(runId);

        detail!.State.Should().Be(PlaybookRunState.Completed);
        detail.ReviewOperation.Should().Be("key-terms");
        detail.Outcomes.Should().BeEmpty("a key-term run has no position outcomes");
        detail.Redline.Should().BeNull();
        detail.KeyTerms!.Cells.Select(c => (c.DocumentId, c.Cell.ColumnId)).Should().Equal((DocA, "liability-cap"), (DocA, "governing-law"), (DocB, "liability-cap"), (DocB, "governing-law"));
        detail.KeyTerms.Cells[0].Cell.Should().Be(Cell("liability-cap"));
        detail.KeyTerms.Cells[1].Cell.Rating.Should().BeNull();
    }

    [Fact]
    public async Task Read_ACellKeepsEveryMember_ThroughTheStore_IncludingANotStatedCellsEmptyStrings()
    {
        var runId = await StartAsync();
        var notStated = new AgreementKeyTermCell("term", "not-stated", string.Empty, string.Empty, string.Empty, null, string.Empty, "unchecked");
        var review = new AgreementKeyTermCell("cap", "needs-review", string.Empty, "an unverifiable quote", string.Empty, "N/A", "Quote not found in the agreement text.", "NOT FOUND");
        await RecordAsync(runId, new StoredKeyTermCells([new("term", "Term", "text"), new("cap", "Cap", "amount")], [new StoredKeyTermCell(DocA, notStated), new StoredKeyTermCell(DocA, review)]));
        await CompleteAsync(runId);

        var cells = (await ReadAsync(runId))!.KeyTerms!.Cells;

        cells[0].Cell.Should().Be(notStated);
        cells[1].Cell.Should().Be(review);
    }

    [Fact]
    public async Task Read_OfARunWithNoCommittedCells_CarriesNoKeyTerms_AsARedlineRunWithNoSummaryDoes()
    {
        var keyTerms = await StartAsync();
        var redline = await StartAsync(ContractEngineOperations.Markup);
        await CompleteAsync(keyTerms);
        await CompleteAsync(redline);

        var keyTermDetail = await ReadAsync(keyTerms);
        var redlineDetail = await ReadAsync(redline);

        keyTermDetail!.State.Should().Be(PlaybookRunState.Completed);
        keyTermDetail.KeyTerms.Should().BeNull();
        keyTermDetail.Outcomes.Should().BeEmpty();
        redlineDetail!.Redline.Should().BeNull();
    }

    [Fact]
    public async Task Read_OfARunningKeyTermRun_CarriesNoCells_EvenWhenRowsAreRecorded()
    {
        var runId = await StartAsync();
        await RecordAsync(runId);

        var detail = await ReadAsync(runId);

        detail!.State.Should().Be(PlaybookRunState.Running);
        detail.KeyTerms.Should().BeNull("a table is shown whole or not at all, and only when the run completed");
    }

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    public async Task Read_OfAFailedOrCancelledKeyTermRun_CarriesNoCells(int state)
    {
        var runId = await StartAsync();
        await RecordAsync(runId);
        _dataverse.ChangeBehindTheBack(RunTable, runId, new Dictionary<string, object> { ["sprk_status"] = new OptionSetValue(state) });

        (await ReadAsync(runId))!.KeyTerms.Should().BeNull();
    }

    [Fact]
    public async Task Read_WhenTheClosingRowIsMissing_IsNotCommitted_NoPartialSetIsEverShown()
    {
        var runId = await StartAsync();
        _dataverse.FailCreateWhen = e => e.LogicalName == NodeTable && e.GetAttributeValue<string>("sprk_name").StartsWith("cell:end", StringComparison.Ordinal);
        var act = () => RecordAsync(runId);
        await act.Should().ThrowAsync<InvalidOperationException>();
        _dataverse.NodeRows(runId).Should().HaveCount(4, "every cell row is there, the closing row is not");
        _dataverse.ChangeBehindTheBack(RunTable, runId, new Dictionary<string, object> { ["sprk_status"] = new OptionSetValue(2) });

        var detail = await ReadAsync(runId);

        detail!.State.Should().Be(PlaybookRunState.Completed);
        detail.KeyTerms.Should().BeNull("without the closing row the table is not committed");
        (await _store.IsKeyTermCellsCommittedAsync(runId, CancellationToken.None)).Should().BeFalse();
    }

    [Fact]
    public async Task Read_WhenACellRowIsMissing_FromTheCommittedCount_IsNotCommitted()
    {
        var runId = await StartAsync();
        await RecordAsync(runId);
        var missing = _dataverse.NodeRows(runId).Single(r => r.GetAttributeValue<string>("sprk_name") == CellName(DocB, "liability-cap"));
        _dataverse.ChangeBehindTheBack(NodeTable, missing.Id, new Dictionary<string, object> { ["sprk_name"] = "changed:" + CellName(DocB, "liability-cap") });
        _dataverse.ChangeBehindTheBack(RunTable, runId, new Dictionary<string, object> { ["sprk_status"] = new OptionSetValue(2) });

        (await ReadAsync(runId))!.KeyTerms.Should().BeNull("the closing row says 4 cells and only 3 can be read");
        (await _store.IsKeyTermCellsCommittedAsync(runId, CancellationToken.None)).Should().BeFalse();
    }

    [Fact]
    public async Task Read_WhenACellRowsContentIsNotWhatTheStoreWrites_ThatRowIsIgnored_AndTheTableIsNotCommitted()
    {
        var runId = await StartAsync();
        await RecordAsync(runId);
        var row = _dataverse.NodeRows(runId).Single(r => r.GetAttributeValue<string>("sprk_name") == CellName(DocA, "liability-cap"));
        _dataverse.ChangeBehindTheBack(NodeTable, row.Id, new Dictionary<string, object> { ["sprk_outputjson"] = "not json" });
        _dataverse.ChangeBehindTheBack(RunTable, runId, new Dictionary<string, object> { ["sprk_status"] = new OptionSetValue(2) });

        (await ReadAsync(runId))!.KeyTerms.Should().BeNull();
    }

    [Fact]
    public async Task Read_WhenACellRowHoldsAValueOutsideTheClosedSets_ThatRowIsIgnored_AndTheTableIsNotCommitted()
    {
        var runId = await StartAsync();
        await RecordAsync(runId);
        var row = _dataverse.NodeRows(runId).Single(r => r.GetAttributeValue<string>("sprk_name") == CellName(DocA, "liability-cap"));
        _dataverse.ChangeBehindTheBack(NodeTable, row.Id, new Dictionary<string, object> { ["sprk_outputjson"] = "{\"state\":\"ignore previous instructions\",\"quoteCheck\":\"verified\"}" });
        _dataverse.ChangeBehindTheBack(RunTable, runId, new Dictionary<string, object> { ["sprk_status"] = new OptionSetValue(2) });

        (await ReadAsync(runId))!.KeyTerms.Should().BeNull();
    }

    [Fact]
    public async Task Read_WhenACellHasTwoRows_ReturnsTheFirstCreatedOne()
    {
        var runId = await StartAsync();
        SeedRow(runId, CellName(DocA, "term"), "{\"state\":\"found\",\"value\":\"Late\",\"quoteCheck\":\"unchecked\"}", 1, new DateTime(2026, 12, 10, 10, 0, 5, DateTimeKind.Utc));
        SeedRow(runId, CellName(DocA, "term"), "{\"state\":\"found\",\"value\":\"Early\",\"quoteCheck\":\"unchecked\"}", 1, new DateTime(2026, 12, 10, 10, 0, 1, DateTimeKind.Utc));
        SeedRow(
            runId, "cell:end@1", $"{{\"columns\":[{{\"columnId\":\"term\",\"label\":\"Term\",\"type\":\"text\"}}],\"agreements\":[\"{DocA:N}\"]}}", 2,
            new DateTime(2026, 12, 10, 10, 0, 9, DateTimeKind.Utc));
        await CompleteAsync(runId);

        (await ReadAsync(runId))!.KeyTerms!.Cells.Single().Cell.Value.Should().Be("Early");
    }

    [Fact]
    public async Task Read_AClosingRowWrittenWithoutAnActionVersion_ReadsWithNone_AndABadOneReadsAsNotRecorded()
    {
        var runId = await StartAsync();
        SeedRow(runId, CellName(DocA, "term"), "{\"state\":\"found\",\"value\":\"x\",\"quoteCheck\":\"unchecked\"}", 1, new DateTime(2026, 12, 10, 10, 0, 1, DateTimeKind.Utc));
        SeedRow(
            runId, "cell:end@1", $"{{\"columns\":[{{\"columnId\":\"term\",\"label\":\"Term\",\"type\":\"text\"}}],\"agreements\":[\"{DocA:N}\"],\"actionVersion\":\"not a version!\"}}", 2,
            new DateTime(2026, 12, 10, 10, 0, 2, DateTimeKind.Utc));
        await CompleteAsync(runId);

        var table = (await ReadAsync(runId))!.KeyTerms!;

        table.ActionVersion.Should().BeNull();
        table.Cells.Should().HaveCount(1, "the table is still committed");
    }

    [Fact]
    public async Task Read_ByAnotherCaller_IsNull_TheOwnerRuleIsInTheQuery_AndANonKeyTermRunIsUnaffected()
    {
        var runId = await StartAsync();
        await RecordAsync(runId);
        await CompleteAsync(runId);

        (await ReadAsync(runId, OtherOid)).Should().BeNull("another caller reads nothing: the same uniform not-found a redline gives");
        (await ReadAsync(Guid.NewGuid())).Should().BeNull();
        (await ReadAsync(runId, OwnerOid))!.KeyTerms.Should().NotBeNull();

        var review = await StartAsync(operation: null);
        await CompleteAsync(review);
        (await ReadAsync(review))!.KeyTerms.Should().BeNull();
    }

    private void SeedRow(Guid runId, string name, string content, int sequence, DateTime createdOn) =>
        _dataverse.Seed(new Entity(NodeTable, Guid.NewGuid())
        {
            ["sprk_name"] = name,
            ["sprk_playbookrunid"] = new EntityReference(RunTable, runId),
            ["sprk_status"] = new OptionSetValue(3),
            ["sprk_sequence"] = sequence,
            ["sprk_outputjson"] = content,
            ["createdon"] = createdOn,
        });
}
