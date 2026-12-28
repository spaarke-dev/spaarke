using System.Collections.Frozen;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Invariants;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse.Invariants;

/// <summary>
/// Contract row 9 on the bulk path (<see cref="SearchIndexColumnsCheck"/>, data-onboarding task 015 slice 4c): the shared data
/// pinned against the BFF, the check's must-fire and must-not-fire cases, its place in <see cref="RecordInvariants.Entries"/>, and
/// parity with the single path: the BFF drop and the bulk refusal read the same <see cref="RecordColumnSets.SearchIndexColumns"/>,
/// and the BFF still drops and logs (<c>client_search_index_dropped</c>).
/// </summary>
/// <remarks>Pure functions, an in-memory registry and a capturing logger: <c>tests/unit/domain/**</c> (ADR-038 §2 path 6).</remarks>
public class SearchIndexColumnsCheckTests
{
    private static readonly string[] IndexedTables = ["sprk_document", "sprk_event", "sprk_matter", "sprk_project"];

    private static readonly InvariantWriteContext Context = RecordNumberFixture.Context;

    // ── Shared data, pinned ───────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void TheSearchIndexColumns_AreTheResolversTwoColumns_FrozenAndInAnyCase()
    {
        RecordColumnSets.SearchIndexColumns.Should().BeEquivalentTo(["sprk_ai_search_index", "sprk_searchindexname"]);
        RecordColumnSets.SearchIndexColumns.Comparer.Should().BeSameAs(StringComparer.OrdinalIgnoreCase);
        SearchIndexNameResolver.LookupColumn.Should().Be(RecordColumnSets.SearchIndexLookupColumn);
        SearchIndexNameResolver.LegacyTextColumn.Should().Be(RecordColumnSets.SearchIndexLegacyTextColumn);
        RecordColumnSets.SearchIndexColumns.Should().BeEquivalentTo(
            [SearchIndexNameResolver.LookupColumn, SearchIndexNameResolver.LegacyTextColumn]);
    }

    [Fact]
    public void TheR1SearchIndexedTables_AreTheBffsSearchIndexedTables_RestrictedToTheR1Tables()
    {
        var bff = RecordTableRules.All
            .Where(rule => rule.SearchIndexed && RecordColumnSets.R1TableColumnPolicies.ContainsKey(rule.Table))
            .Select(rule => rule.Table);

        RecordColumnSets.R1SearchIndexedTables.Should().BeEquivalentTo(bff);
        RecordColumnSets.R1SearchIndexedTables.Should().BeEquivalentTo(IndexedTables);
        foreach (var table in IndexedTables)
            RecordTableRules.OwnsSearchIndex(table).Should().BeTrue(table);
    }

    // ── Parity: one set, two behaviours ─────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void TheBffDrop_NamesExactlyTheSharedSet()
    {
        foreach (var column in RecordColumnSets.SearchIndexColumns)
        {
            RecordTableRules.SearchIndexColumnOf(column).Should().Be(column);
            RecordTableRules.SearchIndexColumnOf(column.ToUpperInvariant()).Should().Be(column);
            RecordTableRules.SearchIndexColumnOf("  " + column + "@odata.bind ").Should().Be(column);
            RecordTableRules.SearchIndexColumnOf(column + " @odata.bind").Should().Be(column);
            RecordTableRules.SearchIndexColumnOf("_" + column + "_value").Should().Be(column, "slice 4c: the read form too");
            RecordTableRules.SearchIndexColumnOf(" _" + column.ToUpperInvariant() + "_Value ").Should().Be(column);
            RecordTableRules.SearchIndexColumnOf(column + "@OData.Community.Display.V1.FormattedValue").Should().Be(column,
                "slice 4c: row 1's normaliser reads any suffix after an ASCII @");
            RecordTableRules.SearchIndexColumnOf(column).Should().Be(ServerOwnedColumnRule.NormalizeColumn("_" + column + "_value"),
                "the drop and row 9 read a key with the same normaliser");
        }

        RecordTableRules.SearchIndexColumnOf("sprk_AI_Search_Index").Should().Be(RecordColumnSets.SearchIndexLookupColumn, "the navigation property");
        RecordTableRules.SearchIndexColumnOf("sprk_searchindexed").Should().BeNull("a similar name is another column");
        RecordTableRules.SearchIndexColumnOf("_sprk_searchindexed_value").Should().BeNull();
        RecordTableRules.SearchIndexColumnOf("_value").Should().BeNull();
        RecordTableRules.SearchIndexColumnOf("sprk_name").Should().BeNull();
        RecordTableRules.SearchIndexColumnOf(" ").Should().BeNull();
    }

    /// <summary>
    /// Slice 4c (coordinator): the single path's drop is stricter than before: the read form <c>_{column}_value</c> of either
    /// index column is dropped and logged too, on a dictionary payload and on a JSON body.
    /// </summary>
    [Theory]
    [InlineData("_sprk_ai_search_index_value", "sprk_ai_search_index")]
    [InlineData("_sprk_searchindexname_value", "sprk_searchindexname")]
    public void TheSinglePath_DropsAndLogsTheReadFormOfEitherIndexColumn(string key, string column)
    {
        foreach (var table in IndexedTables)
        {
            var logger = new CapturingLogger();
            var fields = new Dictionary<string, object?> { ["sprk_name"] = "n", [key] = "SECRET-INDEX" };

            var (droppedAny, emptied) = RecordTableRules.DropSearchIndexFromUpdate(
                table, Guid.NewGuid(), fields, RecordTableRules.SearchIndexOriginCaller, logger);

            droppedAny.Should().BeTrue("{0} names {1} on {2}", key, column, table);
            emptied.Should().BeFalse();
            fields.Keys.Should().Equal("sprk_name");
            logger.Messages.Should().ContainSingle(m => m.Contains("client_search_index_dropped") && m.Contains("column=" + column));

            var jsonLogger = new CapturingLogger();
            using var body = System.Text.Json.JsonDocument.Parse($$"""{"sprk_name":"n","{{key}}":"x"}""");
            var (rest, jsonDropped, _) = RecordTableRules.DropSearchIndexFromUpdate(
                table, Guid.NewGuid(), body.RootElement, RecordTableRules.SearchIndexOriginCaller, jsonLogger);

            jsonDropped.Should().BeTrue();
            rest.EnumerateObject().Select(p => p.Name).Should().Equal("sprk_name");
            jsonLogger.Messages.Should().ContainSingle(m => m.Contains("client_search_index_dropped") && m.Contains("column=" + column));
        }
    }

    [Theory]
    [InlineData("sprk_matter")]
    [InlineData("sprk_project")]
    [InlineData("sprk_event")]
    [InlineData("sprk_document")]
    public void EachSharedColumn_IsDroppedAndLoggedOnTheBffPath_AndRefusedOnTheBulkPath(string table)
    {
        foreach (var column in RecordColumnSets.SearchIndexColumns)
        {
            var logger = new CapturingLogger();
            var fields = new Dictionary<string, object?> { ["sprk_name"] = "n", [column] = "value" };

            var (droppedAny, emptied) = RecordTableRules.DropSearchIndexFromUpdate(
                table, Guid.NewGuid(), fields, RecordTableRules.SearchIndexOriginMapping, logger);

            droppedAny.Should().BeTrue("the BFF drops {0} on {1}", column, table);
            emptied.Should().BeFalse();
            fields.Keys.Should().Equal("sprk_name");
            logger.Messages.Should().ContainSingle(m => m.Contains("client_search_index_dropped") && m.Contains(column));

            var bulk = Check(table).Check(Create(table, column), Context, ReferenceSnapshot.Empty);
            bulk.Code.Should().Be(SearchIndexColumnsCheck.ServerOnlyCode, "the bulk path refuses {0} on {1}", column, table);
            bulk.Column.Should().Be(column);
        }
    }

    /// <summary>
    /// field-mapping-r1 (slice 4c): the BFF's mapping-origin drops (origin "mapping") name no search-index column of their own;
    /// each asks <c>RecordTableRules</c>, whose <c>SearchIndexColumnOf</c> reads <see cref="RecordColumnSets.SearchIndexColumns"/>.
    /// </summary>
    [Theory]
    [InlineData("src/server/api/Sprk.Bff.Api/Services/RecordCreation/RecordCreationService.cs")]
    [InlineData("src/server/api/Sprk.Bff.Api/Api/FieldMappings/FieldMappingEndpoints.cs")]
    [InlineData("src/server/api/Sprk.Bff.Api/Services/Dataverse/DataverseUpdateHandler.cs")]
    public void EachMappingOriginDropSite_ReadsTheSharedSetThroughRecordTableRules(string path)
    {
        var source = File.ReadAllText(Path.Combine(RecordNumberFixture.RepoRoot(), path));

        source.Should().Contain("SearchIndexOriginMapping", "{0} drops a mapped search-index value", path);
        source.Should().MatchRegex(@"RecordTableRules\s*\.\s*(SearchIndexColumnOf|WithoutSearchIndex|DropSearchIndexFromUpdate)\s*\(");
        foreach (var column in RecordColumnSets.SearchIndexColumns)
            source.Should().NotContain("\"" + column + "\"", "{0} must not name the column itself", path);
    }

    [Fact]
    public void TheMappingOriginDrop_OfAMappedItem_RemovesEachSharedColumn()
    {
        foreach (var column in RecordColumnSets.SearchIndexColumns)
        {
            var dropped = new List<RecordTableRules.DroppedSearchIndexValue>();
            using var body = System.Text.Json.JsonDocument.Parse($$"""{"sprk_name":"n","{{column}}":"value"}""");

            var rest = RecordTableRules.WithoutSearchIndex(body.RootElement, RecordTableRules.SearchIndexOriginMapping, dropped);

            rest.EnumerateObject().Select(p => p.Name).Should().Equal("sprk_name");
            dropped.Should().ContainSingle(d => d.Column == column && d.Origin == RecordTableRules.SearchIndexOriginMapping);
        }
    }

    // ── Must fire: each column, each form, Create and Update, each table ──────────────────────────────────────────────────

    public static TheoryData<string, string, string> EveryForm()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var table in IndexedTables)
        {
            foreach (var column in RecordColumnSets.SearchIndexColumns.Order(StringComparer.Ordinal))
            {
                foreach (var form in new[]
                         {
                             column, column.ToUpperInvariant(), "  " + column + "  ", column + "@odata.bind",
                             char.ToUpperInvariant(column[0]) + column[1..] + "@OData.Bind",
                             "_" + column + "_value", " _" + column.ToUpperInvariant() + "_Value ",
                         })
                {
                    data.Add(table, column, form);
                }
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(EveryForm))]
    public void AnyFormOfASearchIndexColumn_IsRefused_OnCreateAndUpdate(string table, string column, string key)
    {
        var create = Check(table).Check(Create(table, key), Context, ReferenceSnapshot.Empty);
        var update = Check(table).Check(Update(table, key), Context, ReferenceSnapshot.Empty);

        foreach (var result in new[] { create, update })
        {
            result.IsAccepted.Should().BeFalse("'{0}' names {1}", key, column);
            result.Code.Should().Be(SearchIndexColumnsCheck.ServerOnlyCode);
            result.Column.Should().Be(column, "the column is the normalised name");
            result.Reason.Should().Contain(column).And.NotContain("SECRET");
        }
    }

    [Fact]
    public void ADeclaredSearchIndexColumnTheRowDoesNotCarry_IsJudgedToo()
    {
        var row = new InvariantRow(new Entity("sprk_matter") { ["sprk_name"] = "n" }, InvariantOperation.Create)
        {
            SuppliedColumns = new[] { "sprk_name", "sprk_searchindexname" }.ToFrozenSet(StringComparer.OrdinalIgnoreCase),
        };

        Check("sprk_matter").Check(row, Context, ReferenceSnapshot.Empty).Column.Should().Be("sprk_searchindexname");
    }

    // ── Must not fire ─────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("sprk_matter", "sprk_description")]
    [InlineData("sprk_project", "sprk_searchindexed")]
    [InlineData("sprk_event", "sprk_eventname")]
    [InlineData("sprk_document", "sprk_searchindexedon")]
    [InlineData("sprk_document", "sprk_aisearchindex")]
    public void AnOrdinaryColumn_IsAccepted(string table, string column)
    {
        Check(table).Check(Create(table, column), Context, ReferenceSnapshot.Empty).IsAccepted.Should().BeTrue();
        Check(table).Check(Update(table, column), Context, ReferenceSnapshot.Empty).IsAccepted.Should().BeTrue();
    }

    [Fact]
    public void AnUpdate_WhoseStoredRowHoldsTheIndex_ButWhosePayloadDoesNot_IsAccepted()
    {
        var stored = new Entity("sprk_document", Guid.NewGuid())
        {
            ["sprk_searchindexname"] = "idx",
            ["sprk_ai_search_index"] = new EntityReference("sprk_aisearchindex", Guid.NewGuid()),
        };
        var row = new InvariantRow(new Entity("sprk_document") { ["sprk_name"] = "n" }, InvariantOperation.Update(stored));

        Check("sprk_document").Check(row, Context, ReferenceSnapshot.Empty).IsAccepted.Should().BeTrue();
    }

    // ── Through the registry over RecordInvariants.Entries ─────────────────────────────────────────────────────────────

    [Fact]
    public void RowNine_IsRegisteredAfterRowTwo_ForExactlyTheSearchIndexedTables()
    {
        SearchIndexColumnsCheck.Order.Should().Be(220).And.BeGreaterThan(AccessColumnsCheck.Order);
        SearchIndexColumnsCheck.ServerOnlyCode.Should().Be("invariant.I-5.search_index_server_only");
        RecordInvariants.Entries.Where(e => e.Invariant is SearchIndexColumnsCheck).Select(e => e.TableLogicalName)
            .Should().BeEquivalentTo(IndexedTables);
        RecordInvariants.Entries.GroupBy(e => (e.TableLogicalName, e.Kind, e.Order)).Should().OnlyContain(g => g.Count() == 1);
    }

    [Theory]
    [InlineData("sprk_matter")]
    [InlineData("sprk_project")]
    [InlineData("sprk_event")]
    [InlineData("sprk_document")]
    public async Task ThroughTheRegistry_ACanonicalIndexColumn_IsRefused_OnCreateAndUpdate(string table)
    {
        foreach (var column in RecordColumnSets.SearchIndexColumns)
        {
            var create = RecordNumberFixture.WithOwnerBind(RecordNumberFixture.WithLegacyNumber(Create(table, column)));

            var decisions = await RecordNumberFixture.Registry.EvaluateAsync(table, [create, OwnerFixture.AsLoaded(Update(table, column))], Context);

            decisions.Should().AllSatisfy(d =>
            {
                d.Code.Should().Be(SearchIndexColumnsCheck.ServerOnlyCode);
                d.Column.Should().Be(column);
            });
        }
    }

    [Theory]
    [InlineData("sprk_matter")]
    [InlineData("sprk_event")]
    [InlineData("sprk_document")]
    public async Task ThroughTheRegistry_RowOneAnswersBeforeRowNine_AndRowNineBeforeRowTen(string table)
    {
        var both = RecordNumberFixture.WithOwnerBind(Create(table, "createdon", "sprk_ai_search_index"));
        var indexNoNumber = RecordNumberFixture.WithOwnerBind(Create(table, "sprk_searchindexname"));

        var decisions = await RecordNumberFixture.Registry.EvaluateAsync(table, [both, indexNoNumber], Context);

        decisions[0].Code.Should().Be(ServerOwnedColumnRule.BlockedColumnCode, "row 1 runs first");
        decisions[0].Column.Should().Be("createdon");
        decisions[1].Code.Should().Be(SearchIndexColumnsCheck.ServerOnlyCode, "row 9 runs before row 10's number_required");
    }

    [Fact]
    public async Task ThroughTheRegistry_ANonCanonicalIndexKey_IsRefusedOnItsShapeFirst()
    {
        var row = RecordNumberFixture.WithOwnerBind(RecordNumberFixture.WithLegacyNumber(Create("sprk_matter", "sprk_ai_search_index@odata.bind")));

        var decision = (await RecordNumberFixture.Registry.EvaluateAsync("sprk_matter", [row], Context)).Single();

        decision.Code.Should().Be(RecordInvariantRegistry.NonCanonicalColumnCode, "never accepted: the shape refusal precedes every check");
    }

    [Fact]
    public async Task ThroughTheRegistry_ARowOfAnIndexedTable_WithoutTheIndex_IsAccepted()
    {
        var decisions = await RecordNumberFixture.Registry.EvaluateAsync(
            "sprk_document",
            [RecordNumberFixture.WithOwnerBind(Create("sprk_document", "sprk_description")), OwnerFixture.AsLoaded(Update("sprk_document", "sprk_description"))],
            Context);

        decisions.Should().AllSatisfy(d => d.IsAccepted.Should().BeTrue());
    }

    // ── Helpers ───────────────────────────────────────────────────────────────────────────────────────────────────────

    private static SearchIndexColumnsCheck Check(string table) => new(table);

    private static InvariantRow Create(string table, params string[] columns)
    {
        var row = new Entity(table) { ["sprk_name"] = "n" };
        foreach (var column in columns)
            row[column] = "SECRET-INDEX";
        return new InvariantRow(row, InvariantOperation.Create)
        {
            SuppliedColumns = row.Attributes.Keys.ToFrozenSet(StringComparer.OrdinalIgnoreCase),
        };
    }

    private static InvariantRow Update(string table, string column)
    {
        var stored = new Entity(table, Guid.NewGuid()) { ["sprk_name"] = "stored" };
        return new InvariantRow(new Entity(table) { ["sprk_name"] = "n", [column] = "SECRET-INDEX" }, InvariantOperation.Update(stored));
    }

    private sealed class CapturingLogger : ILogger
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Messages.Add(formatter(state, exception));
    }
}
