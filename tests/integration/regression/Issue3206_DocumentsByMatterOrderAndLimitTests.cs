// Regression anchor for GitHub issue #3206: IDocumentDataverseService.GetDocumentsByMatterAsync (DataverseServiceClientImpl
// .GetDocumentsByLookupAsync) read TopCount 50 with no order, so a matter with more documents listed 50 arbitrary ones, the cut changed
// between calls, and spaarke_list_documents said hasMore at exactly 50 rows without knowing.
//
// PINNED:
//   - the documents-by-record query orders by modifiedon descending, then sprk_documentid ascending (stable under ties), and takes the
//     limit asked for (default 50, the limit every caller had);
//   - spaarke_list_documents reads one row more than it lists: more than 50 documents lists the newest 50 with hasMore true; exactly 50
//     lists all 50 with hasMore false;
//   - (must-not-fire) a document the external narrowing hides is never named, also when the matter holds more than the limit.
//
// WHAT RUNS: the production query builder (pure, InternalsVisibleTo) and ListDocumentsTool.RunAsync over the module-boundary doubles of
// DocumentToolsWorld, whose IDocumentDataverseService double answers the service contract (newest first, then the id, at most the limit).

using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Documents;
using Sprk.Bff.Api.Tests.Api.Mcp.Documents;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.Regression;

public sealed class Issue3206_DocumentsByMatterOrderAndLimitTests
{
    private static readonly Guid Crowded = Guid.Parse("32060000-0000-4000-8000-0000000000c1");

    [Fact]
    public void BuildDocumentsByLookupQuery_AnyRecord_OrdersByModifiedOnDescendingThenIdAndTakesTheLimit()
    {
        var matterId = Guid.Parse("32060000-0000-4000-8000-000000000001");

        var query = DataverseServiceClientImpl.BuildDocumentsByLookupQuery("sprk_matter", matterId, excludeDocumentId: null, limit: 51);

        query.Orders.Select(o => (o.AttributeName, o.OrderType)).Should().Equal(
            [("modifiedon", OrderType.Descending), ("sprk_documentid", OrderType.Ascending)],
            "newest first, and the id breaks ties so the order and the cut are the same on every call");
        query.TopCount.Should().Be(51, "the caller's limit is the query's row cap");
        query.Criteria.Conditions.Should().ContainSingle(c =>
            c.AttributeName == "sprk_matter" && c.Operator == ConditionOperator.Equal && Equals(c.Values.Single(), matterId));
    }

    [Fact]
    public void BuildDocumentsByLookupQuery_TheDefaultLimit_IsTheFiftyRowsEveryCallerHadBefore()
    {
        var query = DataverseServiceClientImpl.BuildDocumentsByLookupQuery(
            "sprk_project", Guid.NewGuid(), excludeDocumentId: null, IDocumentDataverseService.DocumentsByRecordDefaultLimit);

        query.TopCount.Should().Be(50);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(IDocumentDataverseService.DocumentsByRecordMaxLimit + 1)]
    public void BuildDocumentsByLookupQuery_ALimitOutsideOneToTheQueryMaximum_Throws(int limit)
    {
        var build = () => DataverseServiceClientImpl.BuildDocumentsByLookupQuery("sprk_matter", Guid.NewGuid(), null, limit);

        build.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public async Task ListDocuments_MoreDocumentsThanTheLimit_ListsTheNewestFiftyNewestFirstAndSaysHasMore()
    {
        var world = CrowdedMatter(ListDocumentsTool.ServiceRowLimit + 5);

        var body = Body(await ListAsync(world));

        body.GetProperty("count").GetInt32().Should().Be(ListDocumentsTool.ServiceRowLimit);
        body.GetProperty("hasMore").GetBoolean().Should().BeTrue("the matter holds more documents than the list shows");
        Ids(body).Should().Equal(
            Enumerable.Range(0, ListDocumentsTool.ServiceRowLimit).Select(IdOf),
            "the newest fifty, newest first: never an arbitrary fifty");
        world.MatterReadLimits.Should().Equal([ListDocumentsTool.ServiceRowLimit + 1], "one row more than is listed, so 'more' is known");
    }

    [Fact]
    public async Task ListDocuments_ExactlyTheLimit_ListsThemAllAndSaysNoMore()
    {
        var world = CrowdedMatter(ListDocumentsTool.ServiceRowLimit);

        var body = Body(await ListAsync(world));

        body.GetProperty("count").GetInt32().Should().Be(ListDocumentsTool.ServiceRowLimit);
        body.GetProperty("hasMore").GetBoolean().Should().BeFalse("the matter holds exactly the documents listed");
    }

    [Fact]
    public async Task ListDocuments_TwoCallsOverTheSameMatter_ListTheSameDocumentsInTheSameOrder()
    {
        var world = CrowdedMatter(ListDocumentsTool.ServiceRowLimit + 5);

        var first = Ids(Body(await ListAsync(world)));
        var second = Ids(Body(await ListAsync(world)));

        second.Should().Equal(first, "the cut and the order do not change between calls");
    }

    [Fact]
    public async Task ListDocuments_ADocumentTheNarrowingHides_IsNeverNamed_WhenTheMatterHoldsMoreThanTheLimit()
    {
        var world = CrowdedMatter(ListDocumentsTool.ServiceRowLimit + 5);
        world.CallerIsExternal = true;
        world.HiddenByNarrowing.Add(Guid.Parse(IdOf(0)));

        var result = await ListAsync(world);

        var raw = Raw(result);
        raw.Should().NotContain(IdOf(0), "a document the caller may not see is not named, anywhere in the result");
        var body = Body(result);
        body.GetProperty("count").GetInt32().Should().Be(ListDocumentsTool.ServiceRowLimit - 1);
        Ids(body).Should().NotContain(IdOf(ListDocumentsTool.ServiceRowLimit), "a hidden row is not back-filled from beyond the newest fifty");
    }

    // ---- helpers ---------------------------------------------------------------------------------------------------

    /// <summary>The id of the crowded matter's <paramref name="rank"/>-th newest document (0 = newest).</summary>
    private static string IdOf(int rank) => $"32060000-0000-4000-8000-{rank + 1000:D12}";

    /// <summary>A matter the caller may read, holding <paramref name="count"/> documents, added OLDEST first so the double's own
    /// insertion order is the reverse of the order the list must show.</summary>
    private static DocumentToolsWorld CrowdedMatter(int count)
    {
        var world = new DocumentToolsWorld();
        world.ReadableMatters.Add(Crowded);
        for (var rank = count - 1; rank >= 0; rank--)
        {
            world.Add(
                DocumentToolsWorld.Document(IdOf(rank), $"Document {rank:D3}.pdf", 1_000, DocumentToolsWorld.Newest.AddMinutes(-rank)),
                Crowded,
                readable: true);
        }

        return world;
    }

    private static Task<CallToolResult> ListAsync(DocumentToolsWorld world)
    {
        var services = new ServiceCollection();
        world.Register(services);
        var provider = services.BuildServiceProvider();
        var arguments = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(
            $$"""{"regardingEntityType":"sprk_matter","regardingId":"{{Crowded}}"}""")!;
        return ListDocumentsTool.RunAsync(
            arguments, DocumentToolsWorld.RequestFor(provider), world.Documents.Object, world.Probe, NullLogger.Instance, CancellationToken.None);
    }

    private static JsonElement Body(CallToolResult result)
    {
        result.IsError.Should().NotBe(true, Raw(result));
        return result.StructuredContent!.Value;
    }

    private static string Raw(CallToolResult result) =>
        $"{string.Concat(result.Content.OfType<TextContentBlock>().Select(c => c.Text))}|{result.StructuredContent?.GetRawText()}";

    private static List<string> Ids(JsonElement body) =>
        body.GetProperty("documents").EnumerateArray().Select(d => d.GetProperty("id").GetString()!).ToList();
}
