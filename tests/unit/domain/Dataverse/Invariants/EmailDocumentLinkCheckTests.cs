using System.Collections.Frozen;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Invariants;
using Sprk.Bff.Api.Services.Communication;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse.Invariants;

/// <summary>
/// No load creates a document that comes from an email or a message yet (<see cref="EmailDocumentLinkCheck"/>,
/// data-onboarding task 015 slice 4d-3, uac-r2 ruling of 2026-12-23).
/// </summary>
/// <remarks>Pure functions, and the solution file read as text: <c>tests/unit/domain/**</c> (ADR-038 §2 path 6).</remarks>
public class EmailDocumentLinkCheckTests
{
    private const string Document = "sprk_document";
    private const string Link = "sprk_relatedcommunication";
    private const string SourceType = "sprk_sourcetype";

    private static readonly EntityReference Communication = new("sprk_communication", Guid.Parse("e0000000-0000-0000-0000-00000000000e"));

    [Fact]
    public void TheCodesAndOrder_AreStable_AndTheMarksAreTheSchemas()
    {
        EmailDocumentLinkCheck.NoCommunicationCode.Should().Be("invariant.email_document.no_communication");
        EmailDocumentLinkCheck.UndecidedCode.Should().Be("invariant.email_document.undecided");
        EmailDocumentLinkCheck.Order.Should().Be(190).And.BeLessThan(ServerOwnedColumnsCheck.Order);
        RecordInvariants.Entries.Where(e => e.Invariant is EmailDocumentLinkCheck).Select(e => e.TableLogicalName).Should().Equal(Document);

        EmailDocumentLinkCheck.EmailColumns.Should().BeEquivalentTo(RecordColumnSupplyTests.SchemaColumns(Document)
            .Where(c => c.StartsWith("sprk_email", StringComparison.Ordinal) || c == "sprk_isemailarchive"));
        EmailDocumentLinkCheck.ParentDocumentCode.Should().Be("invariant.email_document.parent_document");
    }

    [Fact]
    public void TheTypesThatMarkAnEmail_AreTheSchemasOptionsNamedSo()
    {
        var entity = RecordColumnSupplyTests.SolutionFile("Entities", "sprk_Document", "Entity.xml");
        var marked = Regex.Matches(entity, "<attribute PhysicalName=\"([^\"]+)\".*?</attribute>", RegexOptions.Singleline)
            .SelectMany(a => Options(a.Value).Select(o => (Column: a.Groups[1].Value.ToLowerInvariant(), o.Value, o.Label)))
            .Where(o => o.Label.StartsWith("Email", StringComparison.Ordinal) || o.Label.StartsWith("Message", StringComparison.Ordinal))
            .Select(o => (o.Column, o.Value));

        marked.Should().BeEquivalentTo(EmailDocumentLinkCheck.EmailSourceTypes.Select(t => (SourceType, t))
            .Append(("sprk_documenttype", EmailDocumentLinkCheck.EmailDocumentType)));
        EmailDocumentLinkCheck.EmailSourceTypes.Should().Contain(
        [
            EmailDocumentClassifier.SourceTypeEmailArchive, EmailDocumentClassifier.SourceTypeEmailAttachment,
            EmailDocumentClassifier.SourceTypeMessageAttachment,
        ]);
        Options(RecordColumnSupplyTests.SolutionFile("OptionSets", "sprk_relationshiptype.xml")).Should().Equal(
            [(100000000, "Email Attachment")], "every relationship type is a mark, so a new option of another kind needs a look here");
    }

    [Fact]
    public async Task ANewDocumentWithAnyMark_IsRefused_ThroughTheRegistry_WithACommunicationOrWithout()
    {
        var marks = EmailDocumentLinkCheck.EmailColumns.Select(c => (c, (object)(c == "sprk_isemailarchive" ? true : "v")))
            .Concat(EmailDocumentLinkCheck.EmailSourceTypes.Select(t => (SourceType, (object)new OptionSetValue(t))))
            .Append((SourceType, 659490004)).Append(("sprk_documenttype", new OptionSetValue(100000006)))
            .Append(("sprk_relationshiptype", new OptionSetValue(100000000))).Append(("sprk_relationshiptype", new OptionSetValue(1)))
            .Append(("sprk_emaildate", new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc)))
            .Append(("sprk_email", new EntityReference("email", Guid.NewGuid()))).ToList();
        foreach (var (column, value) in marks)
        {
            foreach (var row in new[]
                     {
                         new Entity(Document) { ["sprk_name"] = "n", [column] = value },
                         new Entity(Document) { ["sprk_name"] = "n", [column] = value, [Link] = Communication },
                     })
            {
                var refused = await Decide(row);
                (refused.Code, refused.Column).Should().Be((EmailDocumentLinkCheck.NoCommunicationCode, column));
                refused.Reason.Should().Contain("leave this document out of the file").And.NotContainAny("omit", "name it", Link);
            }
        }
    }

    [Fact]
    public async Task ACommunicationOrAParentDocumentAlone_KeepsTheDocumentOut_NeverOmitIt()
    {
        (await Decide(new Entity(Document) { ["sprk_name"] = "n" })).Code.Should().BeNull();
        var named = await Decide(new Entity(Document) { ["sprk_name"] = "n", [Link] = Communication });
        (named.Code, named.Column).Should().Be((EmailDocumentLinkCheck.NoCommunicationCode, Link));
        named.Reason.Should().Contain("leave this document out of the file").And.NotContain("omit");

        // Row 2 refuses this column too, and would say to omit it.
        var under = await Decide(new Entity(Document) { ["sprk_name"] = "n", ["sprk_parentdocument"] = new EntityReference(Document, Guid.NewGuid()) });
        (under.Code, under.Column).Should().Be((EmailDocumentLinkCheck.ParentDocumentCode, "sprk_parentdocument"));
        under.Reason.Should().Contain("under another document").And.Contain("leave this document out of the file").And.NotContain("omit");
    }

    [Theory]
    [InlineData("SPRK_RelatedCommunication")]
    [InlineData("sprk_RelatedCommunication@odata.bind")]
    [InlineData("_sprk_parentdocument_value")]
    [InlineData(" sprk_RelationshipType ")]
    public async Task AnotherFormOfTheName_IsRefusedByTheRegistry_BeforeAnyRowSaysOmitIt(string key)
    {
        var decision = await Decide(new Entity(Document) { ["sprk_name"] = "n", [key] = "v" });

        (decision.Code, decision.Column).Should().Be((RecordInvariantRegistry.NonCanonicalColumnCode, key));
        decision.Reason.Should().NotContain("omit");
    }

    [Fact]
    public void AnyOtherDocument_IsNotJudged()
    {
        var row = new Entity(Document)
        {
            ["sprk_name"] = "n",
            ["sprk_isemailarchive"] = false,
            ["sprk_emailfrom"] = " ",
            ["sprk_emailto"] = null,
            [SourceType] = new OptionSetValue(659490000),
            ["sprk_documenttype"] = new OptionSetValue(100000007),
            ["sprk_filename"] = "message.eml",
        };

        Check(row, InvariantOperation.Create).IsAccepted.Should().BeTrue();
    }

    [Fact]
    public void AnUpdate_CountsTheStoredCommunication_AndAnUnreadOneRefuses()
    {
        var mark = new Entity(Document) { ["sprk_emailfrom"] = "a" };

        Check(mark, InvariantOperation.Update(new Entity(Document) { [Link] = Communication }, StoredColumns.All)).IsAccepted.Should().BeTrue();
        var under = new Entity(Document) { ["sprk_emailfrom"] = "a", ["sprk_parentdocument"] = new EntityReference(Document, Guid.NewGuid()) };
        Check(under, InvariantOperation.Update(new Entity(Document) { [Link] = Communication }, StoredColumns.All)).Code
            .Should().Be(EmailDocumentLinkCheck.ParentDocumentCode);
        Check(mark, InvariantOperation.Update(new Entity(Document), StoredColumns.All)).Code.Should().Be(EmailDocumentLinkCheck.NoCommunicationCode);
        var unread = Check(mark, InvariantOperation.Update(new Entity(Document), StoredColumns.Of("sprk_name")));
        (unread.Code, unread.Column).Should().Be((EmailDocumentLinkCheck.UndecidedCode, Link));
        Check(new Entity(Document) { ["sprk_name"] = "n" }, InvariantOperation.Update(new Entity(Document), StoredColumns.Of("sprk_name")))
            .IsAccepted.Should().BeTrue("the payload marks nothing");
    }

    private static List<(int Value, string Label)> Options(string xml) =>
        Regex.Matches(xml, "<option value=\"(\\d+)\"[^>]*>\\s*<labels>\\s*<label description=\"([^\"]*)\"")
            .Select(m => (int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture), m.Groups[2].Value)).ToList();

    /// <summary>Through every registered entry, as the writer hands a new row in; its communication gives it Standard.</summary>
    private static async Task<InvariantRowDecision> Decide(Entity row)
    {
        var handed = RecordNumberFixture.WithOwnerBind(new InvariantRow(row, InvariantOperation.Create)
        {
            SuppliedColumns = row.Attributes.Keys.ToFrozenSet(StringComparer.OrdinalIgnoreCase),
        });
        return (await new RecordInvariantRegistry(RecordInvariants.Entries, [new CommunicationGivesStandard(), .. OwnerFixture.Loaders()])
            .EvaluateAsync(Document, [handed], RecordNumberFixture.Context)).Single();
    }

    private sealed class CommunicationGivesStandard : ReferenceFactLoader<InheritedPermissionKey, InheritedPermission>
    {
        public override ReferenceFactKind<InheritedPermissionKey, InheritedPermission> Kind => InheritedPermission.Fact;

        protected override Task<IReadOnlyDictionary<InheritedPermissionKey, InheritedPermission>> LoadAsync(
            IReadOnlyCollection<InheritedPermissionKey> keys, InvariantWriteContext context, CancellationToken ct) =>
            Task.FromResult<IReadOnlyDictionary<InheritedPermissionKey, InheritedPermission>>(
                keys.ToDictionary(k => k, _ => InheritedPermission.FromTops([100000000])));
    }

    private static CheckResult Check(Entity row, InvariantOperation operation) =>
        new EmailDocumentLinkCheck().Check(new InvariantRow(row, operation), RecordNumberFixture.Context, ReferenceSnapshot.Empty);
}
