using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Invariants;
using Sprk.Bff.Api.Services.Communication;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse.Invariants;

/// <summary>
/// A document that comes from an email or a message is loaded only with its communication (<see cref="EmailDocumentLinkCheck"/>,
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
    public void TheCodesAndOrder_AreStable_AndTheMarksAreTheSchemasAndTheBffs()
    {
        EmailDocumentLinkCheck.NoCommunicationCode.Should().Be("invariant.email_document.no_communication");
        EmailDocumentLinkCheck.UndecidedCode.Should().Be("invariant.email_document.undecided");
        EmailDocumentLinkCheck.Order.Should().Be(290);
        RecordInvariants.Entries.Where(e => e.Invariant is EmailDocumentLinkCheck).Select(e => e.TableLogicalName).Should().Equal(Document);

        EmailDocumentLinkCheck.EmailColumns.Should().BeEquivalentTo(RecordColumnSupplyTests.SchemaColumns(Document)
            .Where(c => c.StartsWith("sprk_email", StringComparison.Ordinal) || c == "sprk_isemailarchive"));
        EmailDocumentLinkCheck.EmailSourceTypes.Should().BeEquivalentTo(
        [
            EmailDocumentClassifier.SourceTypeEmailArchive, EmailDocumentClassifier.SourceTypeEmailAttachment,
            EmailDocumentClassifier.SourceTypeMessageAttachment,
        ]);
    }

    [Fact]
    public void EveryMark_NeedsTheCommunication()
    {
        var marks = EmailDocumentLinkCheck.EmailColumns.Select(c => (c, (object)(c == "sprk_isemailarchive" ? true : "v")))
            .Concat(EmailDocumentLinkCheck.EmailSourceTypes.Select(t => (SourceType, (object)new OptionSetValue(t))))
            .Append((SourceType, 659490004)).ToList();
        foreach (var (column, value) in marks)
        {
            var refused = Check(new Entity(Document) { [column] = value }, InvariantOperation.Create);
            (refused.Code, refused.Column).Should().Be((EmailDocumentLinkCheck.NoCommunicationCode, column));

            Check(new Entity(Document) { [column] = value, [Link] = Communication }, InvariantOperation.Create).IsAccepted.Should().BeTrue(column);
        }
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
        };

        Check(row, InvariantOperation.Create).IsAccepted.Should().BeTrue();
    }

    [Fact]
    public void AnUpdate_CountsTheStoredCommunication_AndAnUnreadOneRefuses()
    {
        var mark = new Entity(Document) { ["sprk_emailfrom"] = "a" };

        Check(mark, InvariantOperation.Update(new Entity(Document) { [Link] = Communication }, StoredColumns.All)).IsAccepted.Should().BeTrue();
        Check(mark, InvariantOperation.Update(new Entity(Document), StoredColumns.All)).Code.Should().Be(EmailDocumentLinkCheck.NoCommunicationCode);
        var unread = Check(mark, InvariantOperation.Update(new Entity(Document), StoredColumns.Of("sprk_name")));
        (unread.Code, unread.Column).Should().Be((EmailDocumentLinkCheck.UndecidedCode, Link));
        Check(new Entity(Document) { ["sprk_name"] = "n" }, InvariantOperation.Update(new Entity(Document), StoredColumns.Of("sprk_name")))
            .IsAccepted.Should().BeTrue("the payload marks nothing");
    }

    private static CheckResult Check(Entity row, InvariantOperation operation) =>
        new EmailDocumentLinkCheck().Check(new InvariantRow(row, operation), RecordNumberFixture.Context, ReferenceSnapshot.Empty);
}
