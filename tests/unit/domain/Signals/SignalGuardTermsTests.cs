using System.Xml.Linq;
using FluentAssertions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Onboarding;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Signals;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Signals;

/// <summary>
/// spaarke-data-onboarding-r1 task 041: which tables the two guard terms cover, and where <see cref="PredicateCompiler"/> writes them: on the
/// subject and inside every <c>exists</c> link, never for <c>notExists</c>.
/// </summary>
public class SignalGuardTermsTests
{
    private static readonly Guid Batch = Guid.Parse("04100000-0000-4000-8000-0000000000b1");
    private static readonly Guid OtherBatch = Guid.Parse("04100000-0000-4000-8000-0000000000b2");

    private static readonly XElement FlagTerm = XElement.Parse(
        """<filter type="or"><condition attribute="sprk_dontmonitor" operator="null" /><condition attribute="sprk_dontmonitor" operator="ne" value="1" /></filter>""");

    private static readonly XElement NoBatchTerm = XElement.Parse(
        """<filter type="or"><condition attribute="sprk_importbatch" operator="null" /></filter>""");

    private static readonly XElement BatchTerm = XElement.Parse(
        $"""<filter type="or"><condition attribute="sprk_importbatch" operator="null" /><condition attribute="sprk_importbatch" operator="in"><value>{Batch:D}</value></condition></filter>""");

    private const string RelatedBody = """
        {"type":"Existence","subject":"sprk_matter","when":{},"all":[
          {"exists":"sprk_communication","path":"sprk_regardingmatter","filter":{"sprk_receiveddate":{">=":"now-30d"}}},
          {"exists":"sprk_budgetrevision","path":"sprk_matter","filter":{"sprk_revisedon":{">=":"now-30d"}}},
          {"notExists":"sprk_communication","path":"sprk_regardingmatter","filter":{"sprk_receiveddate":{">=":"now-9d"}}},
          {"notExists":"sprk_budgetrevision","path":"sprk_matter","filter":{"sprk_revisedon":{">=":"now-9d"}}}]}
        """;

    private static CompiledPredicate Compile(string body, params Guid[] released)
    {
        var schema = new RuleBodySchemaValidator();
        return new PredicateCompiler(schema, new FakeTimeProvider(new DateTimeOffset(2026, 12, 31, 3, 0, 0, TimeSpan.Zero)))
            .Compile(body, null, RuleType.Existence, released);
    }

    private static XElement Entity(CompiledPredicate compiled) => XElement.Parse(compiled.FetchXml).Element("entity")!;

    private static List<XElement> GuardFilters(XElement owner) =>
        (owner.Element("filter")?.Elements("filter") ?? [])
        .Where(f => f.Descendants("condition").Any(c => (string?)c.Attribute("attribute") is "sprk_dontmonitor" or "sprk_importbatch")).ToList();

    private static void ShouldBe(IReadOnlyList<XElement> found, params XElement[] expected) =>
        found.Select(f => f.ToString(SaveOptions.DisableFormatting)).Should().Equal(expected.Select(e => e.ToString(SaveOptions.DisableFormatting)));

    [Fact]
    public void TheFlagsTables_AreTheTablesWhoseRuleRefusesTheFlag()
    {
        var refusing = RecordTableRules.All
            .Where(r => r.WriterOnlyColumns.Contains(SignalGuardTerms.FlagColumn) && r.TableServerOwnedColumns.Contains(SignalGuardTerms.FlagColumn))
            .Select(r => r.Table);

        SignalGuardTerms.FlagTables.Should().BeEquivalentTo(refusing).And.HaveCount(10);
    }

    [Fact]
    public void TheBatchsTables_AreTheLandingTablesARuleCanRead() =>
        SignalGuardTerms.BatchTables.Should().BeEquivalentTo(
            PredicateCompiler.EvaluatorGlobalReadableEntities.Where(MigrationGuard.LandingTables.Contains)).And.HaveCount(5);

    public static TheoryData<string> ReadableTables() => new(PredicateCompiler.EvaluatorGlobalReadableEntities.Order());

    [Theory]
    [MemberData(nameof(ReadableTables))]
    public void ASubject_GetsTheTermsOfItsTable(string table)
    {
        var body = $$"""{"type":"Existence","subject":"{{table}}","when":{"statecode":0},"all":[]}""";
        var flag = table == "sprk_memo" ? Array.Empty<XElement>() : [FlagTerm];
        var hasBatch = table is "sprk_matter" or "sprk_project" or "sprk_communication" or "sprk_event" or "sprk_invoice";

        ShouldBe(GuardFilters(Entity(Compile(body))), [.. flag, .. hasBatch ? new[] { NoBatchTerm } : []]);
        ShouldBe(GuardFilters(Entity(Compile(body, Batch))), [.. flag, .. hasBatch ? new[] { BatchTerm } : []]);
    }

    [Fact]
    public void AnExistsLink_GetsTheTermsOfItsTable_AndANotExistsLinkGetsNone()
    {
        var links = Entity(Compile(RelatedBody, Batch)).Elements("link-entity").ToList();

        links.Select(l => (string?)l.Attribute("link-type")).Should().Equal("inner", "inner", "outer", "outer");
        ShouldBe(GuardFilters(links[0]), FlagTerm, BatchTerm);
        ShouldBe(GuardFilters(links[1]), FlagTerm);
        links.Skip(2).SelectMany(l => l.Descendants("condition")).Should()
            .NotContain(c => (string?)c.Attribute("attribute") == "sprk_dontmonitor" || (string?)c.Attribute("attribute") == "sprk_importbatch",
                "a flagged or unreleased related row still answers that there is one");
    }

    [Fact]
    public void TheTermsColumns_AreNotTheRules()
    {
        var compiled = Compile(RelatedBody, Batch);

        compiled.ReadColumns!.Select(c => c.Column).Should().NotContain(["sprk_dontmonitor", "sprk_importbatch"]);
        compiled.TemplateEligibleFields.Should().NotContain(["sprk_dontmonitor", "sprk_importbatch"]);
    }

    [Theory]
    [InlineData("sprk_matter", null, null, false)]
    [InlineData("sprk_matter", false, "released", false)]
    [InlineData("sprk_matter", true, null, true)]
    [InlineData("sprk_matter", true, "released", true)]
    [InlineData("sprk_matter", null, "other", true)]
    [InlineData("sprk_todo", null, null, false)]
    [InlineData("sprk_todo", true, null, true)]
    public void ARowReadById_IsJudgedAsInTheQuery(string table, bool? flag, string? batch, bool leftOut)
    {
        var row = new Entity(table, Guid.NewGuid());
        if (flag is { } value) row[SignalGuardTerms.FlagColumn] = value;
        if (batch is not null) row[SignalGuardTerms.BatchColumn] = new EntityReference("sprk_importbatch", batch == "released" ? Batch : OtherBatch);

        SignalGuardTerms.LeavesOut(row, new HashSet<Guid> { Batch }).Should().Be(leftOut);
    }
}
