// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/RecordOwnership/**`
//   - Justification: spaarkeai-word-add-in-r1 task 156a, uac-r2 gate G2 (round 87 access floor): the delegated document re-file
//     moves or unfiles the communication C through the EXISTING reparent core. Moving C to a looser target, and unfiling C, never
//     lowers C's own stricter Secure flag or Access Permission; what C inherits follows the new parent. Pins the existing core
//     (no change to it); task 156's later parts rely on it. #4311: C records its own Access Permission narrowing, so a value set
//     stricter by hand stays on a re-file to a looser parent (it followed the parent under D7).
//
// The REAL resolver, mirror and restamper run over EmailFilingMirrorWorld (Dataverse, the index queue and the caller's rights are
// the only doubles, ADR-038 §4). After the reparent the test runs THE step the communication re-file route runs after the write
// (RefileCompletionStep.AfterWriteAsync, called by ChildRecordEndpoints.UpdateAsync), not a hand copy of its parts. Note: for an
// email C the mirror's session already refreshes C's Access Permission inside the reparent (review R1-K3,
// EmailDocumentFilingMirror AlignAsync), so the value asserted here is decided there; the step's own refresh repeats it (task 156
// review: with the step skipped for C these assertions still hold).

using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Access;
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

    /// <summary>The communication re-file route's steps for C: the reparent, then THE step the route runs after a committed write
    /// (<see cref="RefileCompletionStep.AfterWriteAsync"/>, as <c>ChildRecordEndpoints.UpdateAsync</c> calls it): the core-ancestor
    /// re-stamp, the inherited Access Permission refresh and the secure-child follow-up.</summary>
    private static async Task<RecordOwnerResolution> RefileCAsync(EmailFilingMirrorWorld world, RecordReparent request)
    {
        // Whether C was isolated is read BEFORE the write, from its owning team (as the route reads it from the row it fetched).
        var teamBefore = world.CommunicationRow.GetAttributeValue<EntityReference>("owningteam")?.Id;

        var answer = await world.RefileAsync(request);
        if (answer.IsRefused)
            return answer;

        var outcome = new OwnedChildWrite.RefileOutcome
        {
            Written = true,
            ParentsUnchanged = answer.ParentsUnchanged,
            SecureExitCaller = request.SecureExitCaller,
            Resolution = answer,
        };
        await RefileCompletionStep.AfterWriteAsync(
            "sprk_communication", CommunicationId, request.ParentChanges.Keys.ToArray(), outcome,
            async () => teamBefore is { } team && await world.Children.IsSecureOwnerTeamAsync(team, CancellationToken.None),
            world.Restamper, world.Children, NullLogger.Instance);
        return answer;
    }

    private static RecordReparent UnfileC(EmailFilingMirrorWorld world) =>
        RefileOf(world.Caller(ReadAndAppendTo), ("sprk_regardingmatter", null));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MovingAFiledCNarrowedByHand_ToALooserTarget_KeepsItsOwnRestricted(bool recordColumn)
    {
        // #4311 (owner decision 2026-12-15; replaces D7's "a filed communication's value equals its roots'"): a communication a user
        // set stricter by hand keeps that level when it is re-filed under a looser parent, as a document does. With the record
        // column (DEV since 2026-12-15) its narrowing is recorded as its own; without it the value is only raised, never lowered.
        var world = World(oldLevel: Standard, newLevel: Standard, communicationLevel: Restricted);
        world.Stamps.CommunicationsHaveAccessRecordColumn = recordColumn;

        var answer = await RefileCAsync(world, MoveTo(NewMatter, world.Caller(ReadAndAppendTo)));

        answer.IsRefused.Should().BeFalse(answer.Reason);
        Held(world.CommunicationRow, "sprk_regardingmatter").Should().Be(NewMatter);
        world.StampedAccess("sprk_communication", CommunicationId).Should().Be(Restricted, "a re-file never lowers C's own narrowing");
        world.Stamps.AccessPermissionWrites.Should().NotContain(
            w => w.Table == "sprk_communication" && w.Id == CommunicationId && w.Value != Restricted);
        if (recordColumn)
        {
            AccessInheritance.Parse(world.Stamps.ValueOf<string>("sprk_communication", CommunicationId, AccessInheritance.Column))
                .Value!.OwnPermission.Should().Be(Restricted, "the narrowing is recorded as C's own");
        }
    }

    [Fact]
    public async Task MovingCOffARestrictedRecord_ToAStandardOne_ItsInheritedValueFollowsTheNewParent()
    {
        // C is Restricted only because its matter is: an inherited value, which follows the new parent. #4311: its record says so
        // (floor Restricted, nothing of its own). A legacy C with no record reads that Restricted as its own and keeps it (the
        // accepted fail-closed limit, ParentLineage RecordTables), so the record is what lets it follow.
        var world = World(oldLevel: Restricted, newLevel: Standard, communicationLevel: Restricted);
        world.Stamps.CommunicationsHaveAccessRecordColumn = true;
        world.Stamps.Set("sprk_communication", CommunicationId, AccessInheritance.Column,
            new AccessInheritance([$"sprk_matter:{OldMatter:D}"], false, Restricted, false, null).Serialize());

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
