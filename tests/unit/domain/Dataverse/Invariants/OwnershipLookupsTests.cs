using System.Xml.Linq;
using FluentAssertions;
using Spaarke.Dataverse.Invariants;
using Sprk.Bff.Api.Services.Dataverse;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse.Invariants;

/// <summary>
/// <see cref="OwnershipLookups"/> against the solution's schema and the BFF's <see cref="RecordOwnershipResolver"/> (data-onboarding
/// task 015 slice 4e): a new lookup to an ownership-parent table fails here until it is placed.
/// </summary>
/// <remarks>Pure data over the solution files: <c>tests/unit/domain/**</c> (ADR-038 §2 path 6).</remarks>
public class OwnershipLookupsTests
{
    /// <summary>Lookups to an ownership-parent table that no load may supply or change: the rules engine's stamps on an event.</summary>
    private static readonly (string Table, string Column)[] RefusedByALoad =
        [("sprk_event", "sprk_sourceaction"), ("sprk_event", "sprk_sourcedocument")];

    public static TheoryData<string> Tables() => new(RecordColumnSets.R1TableColumnPolicies.Keys.Order(StringComparer.Ordinal));

    [Theory]
    [MemberData(nameof(Tables))]
    public void TheList_IsEverySchemaLookupToAnOwnershipParent_LessTheCitationsAndWhatALoadRefuses(string table)
    {
        var expected = SchemaLookups(table)
            .Where(l => RecordOwnershipResolver.IsOwnershipParent(l.Target))
            .Where(l => !RecordOwnershipResolver.IsCitation(table, l.Column))
            .Where(l => l.Target != "sprk_importbatch")
            .Where(l => !RefusedByALoad.Contains((table, l.Column)));

        OwnershipLookups.ByTable[table].Should().BeEquivalentTo(expected);
    }

    [Theory]
    [MemberData(nameof(Tables))]
    public void TheSecureOnlyLookups_AreTheResolvers_AndEveryLookupOfAContact(string table)
    {
        // The resolver gives a contact the customer's team after the Secure decision, so none of its parents decides its owner.
        var isContact = table == RecordOwnershipResolver.ContactEntity;
        var resolvers = SchemaLookups(table).Where(l => RecordOwnershipResolver.IsSecureOnlyParent(table, l.Column)).ToList();

        OwnershipLookups.ByTable[table].Where(l => OwnershipLookups.IsSecureOnly(table, l.Column))
            .Should().BeEquivalentTo(isContact ? OwnershipLookups.ByTable[table] : resolvers);
        SchemaLookups(table).Where(l => OwnershipLookups.IsSecureOnly(table, l.Column)).Should().HaveCount(isContact || table == "sprk_document" ? 1 : 0);
        OwnershipLookups.IsSecureOnly("SPRK_Document", "sprk_CanonicalDocument").Should().BeTrue("in any case");
    }

    [Fact]
    public void TheLookupsLeftOut_AreInTheSchema_AndRefusedByALoad()
    {
        foreach (var (table, column) in RefusedByALoad)
        {
            SchemaLookups(table).Should().Contain(l => l.Column == column && RecordOwnershipResolver.IsOwnershipParent(l.Target));
            RecordColumnSets.R1TableColumnPolicies[table].WriterOnlyColumns.Should().Contain(column);
        }

        // The lookups a load does not take name ownership parents: they are in the list, and the stamp rule refuses the row.
        foreach (var (table, columns) in RecordColumnSets.R1UnsupportedRegardingLookups)
        {
            SchemaLookups(table).Where(l => columns.Contains(l.Column)).Should().HaveCount(columns.Count)
                .And.OnlyContain(l => RecordOwnershipResolver.IsOwnershipParent(l.Target));
            OwnershipLookups.ByTable[table].Select(l => l.Column).Should().Contain(columns);
        }

        RecordOwnershipResolver.IsOwnershipParent(RecordFilingLookups.ThreadTable).Should().BeFalse("a thread owns nothing");
    }

    [Fact]
    public void TheSchemaReader_FindsWhatItShould()
    {
        SchemaLookups("sprk_document").Should().Contain(("sprk_relatedservicerequest", "sprk_servicerequest"));
        SchemaLookups("contact").Should().Contain(("sprk_invoice", "sprk_invoice"));
        SchemaLookups("sprk_communication").Count(l => RecordOwnershipResolver.IsCitation("sprk_communication", l.Column))
            .Should().Be(3, "the private message references");
        OwnershipLookups.ByTable["SPRK_Matter"].Should().BeEmpty();
        OwnershipLookups.ByTable["sprk_project"].Should().BeEmpty();
    }

    /// <summary>Every lookup of <paramref name="table"/> the solution holds, with the table it names.</summary>
    private static List<(string Column, string Target)> SchemaLookups(string table)
    {
        var folder = Path.Combine(
            RecordNumberFixture.RepoRoot(), "src", "dataverse", "solutions", "SpaarkeMaster", "Other", "Relationships");
        string Of(XElement relationship, string name) => (relationship.Element(name)?.Value ?? string.Empty).Trim().ToLowerInvariant();

        return Directory.EnumerateFiles(folder, "*.xml")
            .SelectMany(file => XDocument.Load(file).Descendants("EntityRelationship"))
            .Where(r => Of(r, "ReferencingEntityName") == table)
            .Select(r => (Of(r, "ReferencingAttributeName"), Of(r, "ReferencedEntityName")))
            .Distinct()
            .ToList();
    }
}
