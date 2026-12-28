using FluentAssertions;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Stages;
using Sprk.Onboarding.Job.Stages.Map;
using Sprk.Onboarding.Job.Stages.Validate;
using Sprk.Onboarding.Job.Staging;
using Xunit;
using static Sprk.Onboarding.Job.Tests.Stages.Validate.MappedRowsFixture;

namespace Sprk.Onboarding.Job.Tests.Stages.Validate;

/// <summary>The reader of mapped rows (task 034): every row with its position, and only when parts and rows are those of the summary.</summary>
public class MappedRowReaderTests
{
    private static Task<MappedRowsFixture> FiveRowsAsync() => WithAsync(2, Row("a"), Row("b"), Row("c"), Row("d"), Row("e"));

    private static ValueTask<List<MappedRow>> ReadAsync(MappedRowsFixture fixture) =>
        fixture.Reader.ReadAsync(Batch, fixture.Summary, Table, CancellationToken.None).ToListAsync();

    private static async Task RefusesAsync(MappedRowsFixture fixture)
    {
        var act = async () => await ReadAsync(fixture);

        (await act.Should().ThrowAsync<StageRefusedException>()).Which.Code.Should().Be("ONBOARDING_STAGED_ROWS_DIFFER");
    }

    [Fact]
    public async Task EveryRow_ComesInOrder_WithItsPartAndItsPlaceThereFromOne()
    {
        var rows = await ReadAsync(await FiveRowsAsync());

        rows.Select(row => ((string)row.Values["sprk_sourceid"]!, row.Position)).Should().Equal(
            ("a", new StagedRowPosition(0, 1)), ("b", new StagedRowPosition(0, 2)), ("c", new StagedRowPosition(1, 1)),
            ("d", new StagedRowPosition(1, 2)), ("e", new StagedRowPosition(2, 1)));
    }

    [Fact]
    public async Task ATableWithoutARow_GivesNone() => (await ReadAsync(await WithAsync(2))).Should().BeEmpty();

    [Theory]
    [InlineData(3, 4)]
    [InlineData(3, 6)]
    [InlineData(2, 5)]
    [InlineData(2, 4)]
    [InlineData(4, 5)]
    [InlineData(0, 0)]
    public async Task OtherPartsOrRowsThanTheSummaryStates_AreRefused(int parts, long rows)
    {
        var fixture = await FiveRowsAsync();
        fixture.State(parts, rows);

        await RefusesAsync(fixture);
    }

    [Fact]
    public async Task AMissingPart_IsRefused_BeforeARowOfTheNextOne()
    {
        var fixture = new MappedRowsFixture();
        var staged = StagingPaths.MappedTable(MapRun, Table);
        await fixture.Staging.WriteRowsAsync(Batch, StagingArea.Mapped, staged, 0, new[] { Row("a") }.ToAsyncEnumerable());
        await fixture.Staging.WriteRowsAsync(Batch, StagingArea.Mapped, staged, 2, new[] { Row("c"), Row("d") }.ToAsyncEnumerable());
        fixture.State(3, 3);
        var given = new List<object?>();

        var act = async () =>
        {
            await foreach (var row in fixture.Reader.ReadAsync(Batch, fixture.Summary, Table, CancellationToken.None))
            {
                given.Add(row.Values["sprk_sourceid"]);
            }
        };

        (await act.Should().ThrowAsync<StageRefusedException>()).Which.Code.Should().Be(StageCodes.StagedRowsDiffer);
        given.Should().Equal("a");
    }

    [Fact]
    public async Task RowsOfAnotherMapRun_AreNotRead()
    {
        var fixture = await FiveRowsAsync();
        var other = await new MappedRowWriter(fixture.Staging, Batch, Guid.NewGuid(), 10).WriteAsync(Table, new[] { Row("z") }.ToAsyncEnumerable(), CancellationToken.None);

        other.Rows.Should().Be(1);
        (await ReadAsync(fixture)).Should().HaveCount(5);
    }

    [Fact]
    public async Task ATableTheSummaryDoesNotState_AndAStoppedRun_AreRefused()
    {
        var fixture = await FiveRowsAsync();
        var stopped = fixture.Summary with { Tables = null, Stop = new MappingStop("ONBOARDING_USERS_UNDECIDED", [], new Dictionary<string, long>(), []) };

        FluentActions.Invoking(() => fixture.Reader.ReadAsync(Batch, fixture.Summary, "contact", CancellationToken.None)).Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => fixture.Reader.ReadAsync(Batch, stopped, Table, CancellationToken.None)).Should().Throw<ArgumentException>();
    }
}
