using FluentAssertions;
using Sprk.Bff.Api.Services.Dataverse.FieldMapping;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Seam.RecordCreation;

/// <summary>
/// field-mapping-server-write-path-r1 task 080 — create-time mapping never fills a record lookup of an EMAIL document
/// (<see cref="EmailDocumentMappingTargets"/>; decided from the payload being written), names each such column in a
/// <see cref="RecordCreationWarning.MappingRuleSkippedCode"/> warning, still maps the plain-data columns, still fills the same
/// lookup on a document that is not an email document, and never touches a lookup the caller supplied.
/// </summary>
public sealed partial class RecordCreationServiceMappingSeamTests
{
    /// <summary>The matter's project (<c>sprk_primaryproject</c>) into the document's project lookup, and a plain-data column.</summary>
    private void MatterToDocumentLinkProfile()
    {
        _user.Columns["sprk_document"]["sprk_project"] = ("Lookup", true);
        _user.Columns["sprk_document"]["sprk_isemailarchive"] = ("Boolean", true);
        foreach (var project in new[] { OtherProject, SourceProject })
        {
            _world.WithOrdinaryRoot("sprk_project", project);
            _stamps.Row("sprk_project", project);
            _shareWorld.OrdinaryRoot("sprk_project", project);
            _readable.Add(project);
        }

        Profile("sprk_matter", "sprk_document",
            Rule("sprk_primaryproject", "sprk_project", Lookup),
            Rule("sprk_matterdescription", "sprk_documentdescription", Memo));
    }

    private RecordCreationRequest EmailArchiveUnderMatter(bool? relatedProjectSupplied = null)
    {
        var body = new Dictionary<string, object?>
        {
            ["sprk_documentname"] = "Mail.eml",
            ["sprk_isemailarchive"] = true,
            ["sprk_Matter@odata.bind"] = $"/sprk_matters({OrdinaryMatter:D})",
        };
        if (relatedProjectSupplied == true)
            body["sprk_Project@odata.bind"] = $"/sprk_projects({SourceProject:D})";
        // Two filing lookups make the source ambiguous (FR-03), so the source is named.
        return Request("sprk_document", body, mapping: true,
            mappingSource: relatedProjectSupplied == true ? ("sprk_matter", OrdinaryMatter) : null);
    }

    private static bool NamesProject(string key) => Normalized(key).StartsWith("sprkproject", StringComparison.Ordinal);

    [Fact]
    public async Task CreateAsync_AnEmailDocument_DoesNotFillARecordLookupFromItsRule_NamesTheColumn_AndStillMapsPlainData()
    {
        MatterToDocumentLinkProfile();

        var outcome = await Service().CreateAsync(EmailArchiveUnderMatter(), AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        var fields = _creates.Should().ContainSingle().Subject.Fields;
        fields.Keys.Should().NotContain(k => NamesProject(k), "an email document's record lookups follow its email (must fire)");
        StringOf(fields, "sprk_documentdescription").Should().Be("From the matter", "plain data is still mapped (must not fire)");
        var warning = outcome.MappingWarnings.Should().ContainSingle().Subject;
        warning.Code.Should().Be(RecordCreationWarning.MappingRuleSkippedCode);
        warning.Column.Should().Be("sprk_project");
        warning.Detail.Should().Contain(EmailDocumentMappingTargets.ReasonCode);
        warning.Detail.Should().NotContain(OtherProject.ToString("D"), "the warning names the column, never a value");
    }

    [Fact]
    public async Task CreateAsync_ADocumentThatIsNotAnEmailDocument_StillFillsTheSameLookupFromItsRule()
    {
        MatterToDocumentLinkProfile();

        var outcome = await Service().CreateAsync(DocumentUnderMatter(), AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        var fields = _creates.Should().ContainSingle().Subject.Fields;
        StringOf(fields, "sprk_Project@odata.bind").Should().Be($"/sprk_projects({OtherProject:D})",
            "a non-email document is mapped as before (must not fire)");
        StringOf(fields, "sprk_documentdescription").Should().Be("From the matter");
        outcome.MappingWarnings.Should().BeEmpty();
    }

    [Fact]
    public async Task CreateAsync_AnEmailDocument_KeepsALookupTheCallerSupplied_AndNamesNothing()
    {
        MatterToDocumentLinkProfile();

        var outcome = await Service().CreateAsync(EmailArchiveUnderMatter(relatedProjectSupplied: true), AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        var fields = _creates.Should().ContainSingle().Subject.Fields;
        StringOf(fields, "sprk_Project@odata.bind").Should().Be($"/sprk_projects({SourceProject:D})",
            "a caller-supplied lookup is the caller's, never refused by the mapping rule (must not fire)");
        StringOf(fields, "sprk_documentdescription").Should().Be("From the matter", "the source resolved, so the rules ran");
        outcome.MappingWarnings.Should().BeEmpty("the rule would have filled nothing: the caller supplied the column");
    }
}
