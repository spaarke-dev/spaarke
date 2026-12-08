// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/RecordOwnership/**`
//   - Justification: spaarkeai-word-add-in-r1 task 155a — the create helper (EmailDocumentFilingMirror.CreateFiling, task 158) is the
//     ONE create-time filing decision. The Office save and the linkers need three of its parts as internal members rather than a
//     second implementation: the access-only decision (a document whose C is NOT Resolved still gets C's most restrictive Access
//     Permission, owner rule M6), the post-create steps, and the "unfiled at create" entry. These tests pin that they are callable
//     and decide exactly what the helper's own create decides; EmailDocumentFilingCreatePathTests (158) pins CreateAsync itself.
//
// The REAL resolver, mirror, restamper and reconciler over EmailFilingMirrorWorld (Dataverse, the index queue and the caller's
// rights are the only doubles, ADR-038 §4).

using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Moq;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Engine;
using Xunit;
using static Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership.EmailFilingMirrorWorld;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

public sealed class EmailDocumentFilingCreateContractTests
{
    private static readonly Guid Document = Guid.Parse("155a155a-0000-4000-8000-0000000004a1");

    private static EntityReference CommunicationRef => new("sprk_communication", CommunicationId);

    private static EmailFilingMirrorWorld World(int status = AssociationStatusCodes.Resolved, bool filed = true)
    {
        var world = new EmailFilingMirrorWorld();

        // A communication filed to nothing is a TOP of its own filing: the document's decision reads ITS stored Access Permission.
        // A filed one is decided by its roots, so a value set by hand on it is not read there.
        if (filed)
        {
            world.EmailCommunication(
                ("sprk_regardingmatter", MatterRef(OldMatter)),
                ("sprk_regardingproject", ProjectRef(Project)),
                ("sprk_regardingrecordid", OldMatter.ToString()),
                ("sprk_associationstatus", new OptionSetValue(status)));
        }
        else
        {
            world.EmailCommunication(("sprk_associationstatus", new OptionSetValue(status)));
        }

        world.Stamps
            .Add("sprk_matter", OldMatter, ("sprk_accesspermission", new OptionSetValue(Standard)))
            .Add("sprk_matter", NewMatter, ("sprk_accesspermission", new OptionSetValue(Standard)))
            .Add("sprk_project", Project, ("sprk_accesspermission", new OptionSetValue(Standard)));
        return world;
    }

    /// <summary>An attachment document as a create path builds it: linked to C, Email Attachment, filed to nothing.</summary>
    private static Entity UnfiledRow() => new("sprk_document")
    {
        ["sprk_relatedcommunication"] = CommunicationRef,
        ["sprk_sourcetype"] = new OptionSetValue(EmailDocumentClassifier.SourceTypeEmailAttachment),
        ["sprk_filename"] = "exhibit.pdf",
    };

    /// <summary>The document exists in the world (a create the CALLER made itself, as the Office save's typed create does).</summary>
    private static void TheCallersOwnCreate(EmailFilingMirrorWorld world, Entity row) =>
        world.Document(Document, row.Attributes.Where(a => a.Value is not null && a.Key != "ownerid").Select(a => (a.Key, a.Value!)).ToArray());

    // ── the access-only decision (M6): C is NOT Resolved, so there is no filing to copy, but the Access Permission still follows C ──

    [Fact]
    public async Task AccessOnly_AHandRestrictedC_MakesTheStagedDocumentRestricted_WithItsInheritanceRecord_EvenWhenCIsOnlySuggested()
    {
        var world = World(AssociationStatusCodes.Suggested, filed: false);
        world.Stamps.Set("sprk_communication", CommunicationId, "sprk_accesspermission", new OptionSetValue(Restricted));
        world.Directory.Update("sprk_communication", CommunicationId, new Dictionary<string, object> { ["sprk_accesspermission"] = new OptionSetValue(Restricted) });
        var staged = UnfiledRow();
        staged["sprk_matter"] = MatterRef(NewMatter); // the user's pick (D3: kept), a Standard record

        var plan = await world.NewMirror().AtCreate.PlanAsync(staged, CommunicationId, world.CommunicationRow, null, CancellationToken.None);
        var decision = await world.NewMirror().AtCreate.DecideAccessOnlyAsync(staged, CommunicationId, CancellationToken.None);

        plan.Outcome.Should().Be(EmailDocumentFilingMirror.CreateFilingOutcome.NotConfirmed, "the setup: nothing of C's filing applies");
        plan.Columns.Should().BeEmpty("and the plan carries no Access Permission either: that is the gap the new decision closes");
        decision.IsDecided.Should().BeTrue();
        decision.Permission.Should().Be(Restricted, "the most restrictive of C's stored value and the pick's");
        decision.Record.Should().NotBeNullOrWhiteSpace("a Restricted value is created with its own-narrowing record, never alone");
        staged.Attributes.Should().NotContainKey("sprk_accesspermission", "the decision does not change the staged row");
    }

    [Fact]
    public async Task AccessOnly_MustNotFire_AStandardC_AndAStandardPick_GiveNoRestriction()
    {
        var world = World(AssociationStatusCodes.Suggested);
        var staged = UnfiledRow();
        staged["sprk_matter"] = MatterRef(NewMatter);

        var decision = await world.NewMirror().AtCreate.DecideAccessOnlyAsync(staged, CommunicationId, CancellationToken.None);

        decision.IsDecided.Should().BeTrue();
        decision.Permission.Should().NotBe(Restricted);
    }

    [Fact]
    public async Task AccessOnly_AParentThatCannotBeDecided_IsUndecided_WithItsReasonCode_AndNeverThrows()
    {
        var world = World(AssociationStatusCodes.Suggested);
        var staged = UnfiledRow();
        staged["sprk_matter"] = MatterRef(Guid.Parse("155a155a-0000-4000-8000-0000000009ff")); // a record the world does not hold

        var decision = await world.NewMirror().AtCreate.DecideAccessOnlyAsync(staged, CommunicationId, CancellationToken.None);

        decision.IsDecided.Should().BeFalse("fail closed: the caller decides what an undecided Access Permission means");
        decision.ReasonCode.Should().NotBeNullOrEmpty();
    }

    // ── the post-create steps, for a create the caller made itself ────────────────────────────────────────────────────────────

    [Fact]
    public async Task AfterCreate_AReFileOfCBetweenThePlanAndTheCreate_MarksTheDocumentPending_ForACreateTheCallerMade()
    {
        var world = World();
        var helper = world.NewMirror().AtCreate;
        var planned = new Entity("sprk_communication", CommunicationId);
        foreach (var attribute in world.CommunicationRow.Attributes)
            planned[attribute.Key] = attribute.Value;
        var plan = await helper.PlanAsync(UnfiledRow(), CommunicationId, planned, null, CancellationToken.None);
        plan.Outcome.Should().Be(EmailDocumentFilingMirror.CreateFilingOutcome.Filed, "the setup");
        var row = UnfiledRow();
        foreach (var (column, value) in plan.Columns)
            row[column] = value;
        TheCallersOwnCreate(world, row);
        world.Directory.Write("sprk_communication", CommunicationId, new Dictionary<string, object?>
        {
            ["sprk_regardingmatter"] = MatterRef(NewMatter),
            ["sprk_regardingrecordid"] = NewMatter.ToString(),
        });
        world.Stamps.Set("sprk_communication", CommunicationId, "sprk_regardingmatter", MatterRef(NewMatter));

        var result = await helper.AfterCreateAsync(Document, CommunicationId, planned, plan);

        result.Outcome.Should().Be(EmailDocumentFilingMirror.CreateFilingOutcome.Filed);
        result.DocumentId.Should().Be(Document);
        var marker = EmailDocumentFilingPendingMarker.Parse(world.CommunicationRow.GetAttributeValue<string>(Marker));
        marker.Pending.Should().Equal(new[] { Document }, "the document is on C's earlier filing: the retry moves it");
    }

    [Fact]
    public async Task AddCreateEntry_PutsAnUnfiledDocumentOfAResolvedC_InCsMarker_ForTheRetry()
    {
        var world = World();
        TheCallersOwnCreate(world, UnfiledRow());

        var outcome = await world.NewMirror().AtCreate.AddCreateEntryAsync(CommunicationId, Document, raceCheck: false);

        outcome.Should().Be(EmailDocumentFilingMirror.CreateFiling.CreateEntryOutcome.Marked);
        var marker = EmailDocumentFilingPendingMarker.Parse(world.CommunicationRow.GetAttributeValue<string>(Marker));
        marker.Created.Should().ContainKey(Document).WhoseValue.Should().Be(
            EmailDocumentFilingMirror.CreateFiling.BindingOf(world.CommunicationRow));
    }

    [Fact]
    public async Task AddCreateEntry_MustNotFire_ForANonResolvedC()
    {
        var world = World(AssociationStatusCodes.Suggested);
        TheCallersOwnCreate(world, UnfiledRow());

        var outcome = await world.NewMirror().AtCreate.AddCreateEntryAsync(CommunicationId, Document, raceCheck: false);

        outcome.Should().Be(EmailDocumentFilingMirror.CreateFiling.CreateEntryOutcome.CommunicationNotResolved);
        world.MarkerWrites.Should().BeEmpty();
    }
}
