// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/RecordOwnership/**`
//   - Justification: spaarkeai-word-add-in-r1 task 156a, uac-r2 gate G2 (round 87 access floor): the delegated document re-file
//     moves or unfiles the communication C through the EXISTING reparent core. Moving C to a looser target, and unfiling C, never
//     lowers C's own stricter Secure flag or Access Permission; what C inherits follows the new parent. Pins the existing core
//     (no change to it); task 156's later parts rely on it.
//
// The REAL resolver, mirror and restamper run over EmailFilingMirrorWorld (Dataverse, the index queue and the caller's rights are
// the only doubles, ADR-038 §4). The steps are the ones the communication re-file route runs after the write
// (ChildRecordEndpoints.UpdateAsync): the reparent, the core-ancestor re-stamp, then the inherited Access Permission refresh.

using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Xunit;
using static Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership.EmailFilingMirrorWorld;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

public sealed class CommunicationRefileAccessFloorTests
{
    private const AccessRights ReadAndAppendTo = AccessRights.Read | AccessRights.AppendTo;

    /// <summary>C filed to <see cref="OldMatter"/> at <paramref name="oldLevel"/>, <see cref="NewMatter"/> at
    /// <paramref name="newLevel"/>, C's own stored Access Permission <paramref name="communicationLevel"/> and Secure flag
    /// <paramref name="secure"/>, with its standard email documents.</summary>
    private static EmailFilingMirrorWorld World(int oldLevel, int newLevel, int communicationLevel, bool secure = false)
    {
        var world = new EmailFilingMirrorWorld();
        world.EmailCommunication(("sprk_regardingmatter", MatterRef(OldMatter)), ("sprk_issecure", secure));
        world.StandardDocuments();
        world.Stamps
            .Add("sprk_matter", OldMatter, ("sprk_accesspermission", new OptionSetValue(oldLevel)))
            .Add("sprk_matter", NewMatter, ("sprk_accesspermission", new OptionSetValue(newLevel)));
        world.Stamps.Set("sprk_communication", CommunicationId, "sprk_accesspermission", new OptionSetValue(communicationLevel));
        return world;
    }

    /// <summary>The communication re-file route's steps for C: the reparent, then (as <c>ChildRecordEndpoints.UpdateAsync</c>) the
    /// core-ancestor re-stamp and the inherited Access Permission refresh.</summary>
    private static async Task<RecordOwnerResolution> RefileCAsync(EmailFilingMirrorWorld world, RecordReparent request)
    {
        var answer = await world.RefileAsync(request);
        if (answer.IsRefused)
            return answer;

        await world.Restamper.AfterWriteAsync(
            "sprk_communication", CommunicationId, request.ParentChanges.Keys.ToArray(), CancellationToken.None);
        await world.Restamper.RefreshInheritedAccessPermissionAsync("sprk_communication", CommunicationId, CancellationToken.None);
        return answer;
    }

    private static RecordReparent UnfileC(EmailFilingMirrorWorld world) =>
        RefileOf(world.Caller(ReadAndAppendTo), ("sprk_regardingmatter", null));

    [Fact]
    public async Task D7_MovingAFiledCToALooserTarget_ItsValueEqualsTheNewParents()
    {
        // Decision D7 (uac-r2, 2026-12-15): only sprk_document records its own narrowing; a FILED
        // communication's Access Permission equals what its roots give. A value set stricter by hand
        // on a filed C therefore follows the new parent on a re-file. This pins master's behaviour;
        // whether communications should keep their own narrowing is issue #4311 (owner decision).
        var world = World(oldLevel: Standard, newLevel: Standard, communicationLevel: Restricted);

        var answer = await RefileCAsync(world, MoveTo(NewMatter, world.Caller(ReadAndAppendTo)));

        answer.IsRefused.Should().BeFalse(answer.Reason);
        Held(world.CommunicationRow, "sprk_regardingmatter").Should().Be(NewMatter);
        world.StampedAccess("sprk_communication", CommunicationId).Should().Be(Standard,
            "D7: a filed communication's value equals its new parent's (#4311 tracks the alternative)");
    }

    [Fact]
    public async Task MovingCOffARestrictedRecord_ToAStandardOne_ItsInheritedValueFollowsTheNewParent()
    {
        // C is Restricted only because its matter is: an inherited value, which follows the new parent.
        var world = World(oldLevel: Restricted, newLevel: Standard, communicationLevel: Restricted);

        var answer = await RefileCAsync(world, MoveTo(NewMatter, world.Caller(ReadAndAppendTo)));

        answer.IsRefused.Should().BeFalse(answer.Reason);
        world.StampedAccess("sprk_communication", CommunicationId).Should().Be(Standard, "an inherited value follows the new parent");
    }

    [Fact]
    public async Task Control_MovingAStandardCToARestrictedRecord_RaisesItToRestricted()
    {
        var world = World(oldLevel: Standard, newLevel: Restricted, communicationLevel: Standard);

        var answer = await RefileCAsync(world, MoveTo(NewMatter, world.Caller(ReadAndAppendTo)));

        answer.IsRefused.Should().BeFalse(answer.Reason);
        world.StampedAccess("sprk_communication", CommunicationId).Should().Be(Restricted, "the inherited floor rises with the new parent");
    }

    [Fact]
    public async Task UnfilingC_NeverLowersItsAccessPermission()
    {
        var world = World(oldLevel: Standard, newLevel: Standard, communicationLevel: Restricted);

        var answer = await RefileCAsync(world, UnfileC(world));

        answer.IsRefused.Should().BeFalse(answer.Reason);
        Held(world.CommunicationRow, "sprk_regardingmatter").Should().BeNull("C is unfiled");
        world.StampedAccess("sprk_communication", CommunicationId).Should().Be(Restricted, "unfiling never lowers C's value");
        world.Stamps.AccessPermissionWrites.Should().NotContain(
            w => w.Table == "sprk_communication" && w.Id == CommunicationId && w.Value != Restricted);
    }

    [Fact]
    public async Task MovingCToAPlainTarget_OrUnfilingIt_NeverClearsItsSecureFlag()
    {
        var moved = World(oldLevel: Standard, newLevel: Standard, communicationLevel: Standard, secure: true);
        var unfiled = World(oldLevel: Standard, newLevel: Standard, communicationLevel: Standard, secure: true);

        var movedAnswer = await RefileCAsync(moved, MoveTo(NewMatter, moved.Caller(ReadAndAppendTo)));
        var unfiledAnswer = await RefileCAsync(unfiled, UnfileC(unfiled));

        movedAnswer.IsRefused.Should().BeFalse(movedAnswer.Reason);
        unfiledAnswer.IsRefused.Should().BeFalse(unfiledAnswer.Reason);
        moved.CommunicationRow.GetAttributeValue<bool?>("sprk_issecure").Should().BeTrue("a plain target never clears C's Secure flag");
        unfiled.CommunicationRow.GetAttributeValue<bool?>("sprk_issecure").Should().BeTrue("unfiling never clears C's Secure flag");
    }
}
