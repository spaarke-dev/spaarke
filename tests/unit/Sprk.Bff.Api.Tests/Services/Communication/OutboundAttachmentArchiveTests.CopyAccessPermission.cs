// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: unit (module-boundary doubles only, ADR-038 §4)
//   - Justification: spaarkeai-word-add-in-r1 task 172 — the separate copy of a sent attachment takes over its OWN source document's
//     Access Permission in its create (with its record), and the most restrictive of that and what its filing
//     gives wins, also for a copy that is not filed like its communication. Where a test passes a RefreshWorld,
//     the REAL CoreAncestorResolver decides.

using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Communication.Models;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Communication;

public partial class OutboundAttachmentArchiveTests
{
    private const int Limited = 100000001;

    [Theory]
    [InlineData(SendMode.SharedMailbox, Restricted, Restricted)]
    [InlineData(SendMode.SharedMailbox, Limited, Limited)]
    [InlineData(SendMode.SharedMailbox, Standard, null)]
    [InlineData(SendMode.SharedMailbox, null, null)]
    [InlineData(SendMode.SharedMailbox, 999, Restricted)]
    [InlineData(SendMode.User, Restricted, Restricted)]
    public async Task TheCopyOfASentAttachment_TakesOverItsSourcesAccessPermission(SendMode mode, int? source, int? expected)
    {
        var exhibit = Doc("drive-bu-north", "item-exhibit", "exhibit.pdf");
        var h = await BuildAsync([exhibit], (world, _) => WithAccessPermission(world, exhibit, source));

        await h.Sut.SendAsync(Filed(Request(mode, exhibit)), UserContext());

        ShouldCarryItsOwn(CopyOf(h, "exhibit.pdf"), expected);
    }

    [Fact]
    public async Task TheCopyOfASentAttachment_WhoseSourcesAccessCannotBeRead_IsRestricted()
    {
        var unknown = Doc("drive-bu-north", "item-unknown", "unknown.pdf");
        var h = await BuildAsync([unknown], (world, _) => world.RetrieveFault = (entity, columns) =>
            entity == "sprk_document" && columns.Contains("sprk_accesspermission")
                ? new InvalidOperationException("Dataverse unavailable")
                : null);

        await h.Sut.SendAsync(Filed(Request(SendMode.SharedMailbox, unknown)));

        ShouldCarryItsOwn(CopyOf(h, "unknown.pdf"), Restricted);
    }

    [Fact]
    public async Task EachCopy_FollowsItsOwnSource_NotTheMostRestrictiveOfTheEmail()
    {
        var plain = Doc("drive-bu-north", "item-plain", "plain.pdf");
        var limited = Doc("drive-bu-north", "item-limited", "limited.pdf");
        var secret = Doc("drive-bu-north", "item-secret", "secret.pdf");
        var h = await BuildAsync([plain, limited, secret], (world, _) =>
        {
            WithAccessPermission(world, plain, Standard);
            WithAccessPermission(world, limited, Limited);
            WithAccessPermission(world, secret, Restricted);
        });

        await h.Sut.SendAsync(Filed(Request(SendMode.SharedMailbox, plain, limited, secret)));

        ShouldCarryItsOwn(CopyOf(h, "plain.pdf"), null);
        ShouldCarryItsOwn(CopyOf(h, "limited.pdf"), Limited);
        ShouldCarryItsOwn(CopyOf(h, "secret.pdf"), Restricted);
        AccessPermissionOf(h.ArchivedEmls.Should().ContainSingle().Subject.Entity).Should().Be(Restricted, "the .eml carries all three");
    }

    [Theory]
    [InlineData(Limited, Restricted, Restricted, Limited)]
    [InlineData(Restricted, Limited, Restricted, Restricted)]
    [InlineData(Standard, Limited, Limited, null)]
    public async Task TheMostRestrictiveWins_AndOnlyTheSourcesIsRecordedAsItsOwn(int source, int matter, int expected, int? own)
    {
        // Filed like its Resolved email: the matter the email is filed to is narrowed.
        var exhibit = Doc("drive-bu-north", "item-exhibit", "exhibit.pdf");
        var refresh = new RefreshWorld();
        refresh.Rows[("sprk_matter", FiledMatterId)] = Narrowed("sprk_matter", FiledMatterId, matter);
        var h = await BuildAsync([exhibit], (world, communicationId) =>
        {
            WithAccessPermission(world, exhibit, source);
            refresh.Rows[("sprk_communication", communicationId)] = FiledToTheMatter(communicationId);
        }, refresh: refresh);

        await h.Sut.SendAsync(Filed(Request(SendMode.SharedMailbox, exhibit)));

        ShouldHold(CopyOf(h, "exhibit.pdf"), expected, own);
    }

    [Theory]
    [InlineData(Limited, Restricted, Restricted, Limited)]
    [InlineData(Restricted, Limited, Restricted, Restricted)]
    [InlineData(Standard, Restricted, Restricted, null)]
    public async Task TheCopyOfASecureSource_NotFiledLikeTheEmail_StillTakesTheMostRestrictive(int source, int emailsMatter, int expected, int? own)
    {
        var secureMatter = Guid.NewGuid();
        var privileged = Doc("drive-secure-m1", "item-privileged", "privileged.docx");
        var refresh = new RefreshWorld();
        var h = await BuildAsync([privileged], (world, communicationId) =>
        {
            SecureMatter(world, secureMatter, "drive-secure-m1");
            FiledTo(world, privileged, secureMatter);
            world.Rows[("sprk_document", privileged.Id)]["sprk_accesspermission"] = new OptionSetValue(source);
            refresh.Rows[("sprk_matter", secureMatter)] = Narrowed("sprk_matter", secureMatter, Standard);
            refresh.Rows[("sprk_matter", FiledMatterId)] = Narrowed("sprk_matter", FiledMatterId, emailsMatter);
            refresh.Rows[("sprk_communication", communicationId)] = FiledToTheMatter(communicationId);
        }, refresh: refresh);

        await h.Sut.SendAsync(Filed(Request(SendMode.SharedMailbox, privileged)));

        var copy = CopyOf(h, "privileged.docx");
        copy.GetAttributeValue<EntityReference>("sprk_matter").Id.Should().Be(secureMatter, "the precondition: left as built");
        ShouldHold(copy, expected, own);
    }

    [Theory]
    [InlineData(Limited, Limited)]
    [InlineData(Standard, null)]
    public async Task WhenWhatItsFilingGivesCannotBeDecided_TheCopyKeepsItsOwnLevelOnly_AndNeverRestrictedAsItsOwn(int source, int? own)
    {
        // The matter does not come back from the read. The reconciler's half: ChildAccessPermissionReconcileTests,
        // Run_AnAttachmentCopyCreatedWithItsOwnLevelOnly_TakesWhatItsFilingGives.
        var exhibit = Doc("drive-bu-north", "item-exhibit", "exhibit.pdf");
        var refresh = new RefreshWorld();
        refresh.Rows.Remove(("sprk_matter", FiledMatterId));
        var h = await BuildAsync([exhibit], (world, communicationId) =>
        {
            WithAccessPermission(world, exhibit, source);
            refresh.Rows[("sprk_communication", communicationId)] = FiledToTheMatter(communicationId);
        }, refresh: refresh);

        await h.Sut.SendAsync(Filed(Request(SendMode.SharedMailbox, exhibit)));

        ShouldCarryItsOwn(CopyOf(h, "exhibit.pdf"), own);
    }

    /// <summary>The email is filed to nothing and is in no thread, so its own level is the one at the top of the copy's filing.</summary>
    [Fact]
    public async Task TheCopyOfAnUnfiledEmailsAttachment_StillTakesTheMostRestrictive()
    {
        var exhibit = Doc("drive-bu-north", "item-exhibit", "exhibit.pdf");
        var refresh = new RefreshWorld();
        var h = await BuildAsync([exhibit], (world, communicationId) =>
        {
            WithAccessPermission(world, exhibit, Standard);
            refresh.Rows[("sprk_communication", communicationId)] = Narrowed("sprk_communication", communicationId, Restricted);
        }, refresh: refresh);

        await h.Sut.SendAsync(Request(SendMode.SharedMailbox, exhibit));

        ShouldHold(CopyOf(h, "exhibit.pdf"), Restricted, own: null);
    }

    private static Entity Narrowed(string table, Guid id, int level) =>
        new(table, id) { ["sprk_accesspermission"] = new OptionSetValue(level) };

    private static Entity FiledToTheMatter(Guid communicationId) =>
        new("sprk_communication", communicationId) { ["sprk_regardingmatter"] = new EntityReference("sprk_matter", FiledMatterId) };

    private static Entity CopyOf(Harness h, string fileName) =>
        h.ArchivedAttachments.Should().ContainSingle(a => a.Entity.GetAttributeValue<string>("sprk_filename") == fileName).Subject.Entity;

    private static void ShouldCarryItsOwn(Entity copy, int? own)
    {
        if (own is { } level)
        {
            ShouldHold(copy, level, level);
        }
        else
        {
            copy.Attributes.Should().NotContainKeys("sprk_accesspermission", AccessInheritance.Column);
        }
    }

    private static void ShouldHold(Entity copy, int level, int? own)
    {
        AccessPermissionOf(copy).Should().Be(level);
        var (record, unreadable) = AccessInheritance.Parse(copy.GetAttributeValue<string>(AccessInheritance.Column));
        unreadable.Should().BeFalse();
        record.Should().NotBeNull();
        record!.OwnPermission.Should().Be(own);
    }
}
