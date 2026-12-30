// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/RecordOwnership/**`
//   - Justification: #4311 (owner decision 2026-12-15): a filed communication a user set stricter by hand keeps that level when
//     it is re-filed under a looser parent, as a document does; a re-file may raise it and never lowers it below its own
//     narrowing. The communication now records its own narrowing (sprk_accessinheritance) and is decided by the one document
//     decision (InheritedAccessPermission.DecideDocument). Where the record column is absent, its value is only raised.
//
// The REAL resolver, mirror and restamper run over EmailFilingMirrorWorld (Dataverse, the index queue and the caller's rights are
// the only doubles, ADR-038 §4). The steps are the ones the communication filing route (PATCH /api/communications/{id}/filing,
// CommunicationEndpoints.RefileCommunicationAsync -> ChildRecordEndpoints.UpdateAsync) runs: the reparent, the core-ancestor
// re-stamp, then the inherited Access Permission refresh.

using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Dataverse;
using Xunit;
using static Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership.EmailFilingMirrorWorld;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

public sealed class CommunicationOwnNarrowingRefileTests
{
    private const AccessRights ReadAndAppendTo = AccessRights.Read | AccessRights.AppendTo;
    private const int Limited = InheritedAccessPermission.Limited;

    /// <summary>C filed to <see cref="OldMatter"/> at <paramref name="oldLevel"/>, <see cref="NewMatter"/> at
    /// <paramref name="newLevel"/>, C's stored Access Permission <paramref name="communicationLevel"/>, with its standard email
    /// documents. <paramref name="recordColumn"/>: whether this environment's communications have the record column.</summary>
    private static EmailFilingMirrorWorld World(int oldLevel, int newLevel, int communicationLevel, bool recordColumn = true)
    {
        var world = new EmailFilingMirrorWorld();
        world.EmailCommunication(("sprk_regardingmatter", MatterRef(OldMatter)));
        world.StandardDocuments();
        world.Stamps.CommunicationsHaveAccessRecordColumn = recordColumn;
        world.Stamps
            .Add("sprk_matter", OldMatter, ("sprk_accesspermission", new OptionSetValue(oldLevel)))
            .Add("sprk_matter", NewMatter, ("sprk_accesspermission", new OptionSetValue(newLevel)));
        world.Stamps.Set("sprk_communication", CommunicationId, "sprk_accesspermission", new OptionSetValue(communicationLevel));
        return world;
    }

    /// <summary>The communication filing route's steps for C after its write: the reparent, then (as
    /// <c>ChildRecordEndpoints.UpdateAsync</c>) the core-ancestor re-stamp and the inherited Access Permission refresh.</summary>
    private static async Task<RecordOwnerResolution> RefileCAsync(EmailFilingMirrorWorld world, Guid matter)
    {
        var request = MoveTo(matter, world.Caller(ReadAndAppendTo));
        var answer = await world.RefileAsync(request);
        if (answer.IsRefused)
            return answer;

        await world.Restamper.AfterWriteAsync(
            "sprk_communication", CommunicationId, request.ParentChanges.Keys.ToArray(), CancellationToken.None);
        await world.Restamper.RefreshInheritedAccessPermissionAsync("sprk_communication", CommunicationId, CancellationToken.None);
        return answer;
    }

    /// <summary>A person's edit of C's value through the same route (it names the column, so the route refreshes after it).</summary>
    private static Task EditCAsync(EmailFilingMirrorWorld world, int value)
    {
        world.Stamps.Set("sprk_communication", CommunicationId, "sprk_accesspermission", new OptionSetValue(value));
        return world.Restamper.RefreshInheritedAccessPermissionAsync("sprk_communication", CommunicationId, CancellationToken.None);
    }

    private static AccessInheritance RecordOf(EmailFilingMirrorWorld world)
    {
        var (record, unreadable) = AccessInheritance.Parse(
            world.Stamps.ValueOf<string>("sprk_communication", CommunicationId, AccessInheritance.Column));
        unreadable.Should().BeFalse();
        record.Should().NotBeNull("the communication has a record");
        return record!;
    }

    [Fact]
    public async Task ARestrictedC_UnderAStandardMatter_RefiledToAnotherStandardRecord_StaysRestricted_WithItsRecordWritten()
    {
        // Must fire. Before #4311 the refresh wrote the new matter's Standard over C's own Restricted (D7).
        var world = World(oldLevel: Standard, newLevel: Standard, communicationLevel: Restricted);

        var answer = await RefileCAsync(world, NewMatter);

        answer.IsRefused.Should().BeFalse(answer.Reason);
        Held(world.CommunicationRow, "sprk_regardingmatter").Should().Be(NewMatter);
        world.StampedAccess("sprk_communication", CommunicationId).Should().Be(Restricted, "a re-file never lowers C's own narrowing");
        world.Stamps.AccessPermissionWrites.Should().NotContain(w => w.Table == "sprk_communication",
            "its value is already max(own, inherited)");
        var record = RecordOf(world);
        record.OwnPermission.Should().Be(Restricted, "the narrowing is recorded as C's own");
        record.FloorPermission.Should().Be(Standard);
        record.Parents.Should().Contain($"sprk_matter:{NewMatter:D}");
        record.Parents.Should().NotContain($"sprk_matter:{OldMatter:D}");
    }

    [Fact]
    public async Task C_RefiledUnderARestrictedRecord_IsRestricted_ThenMovedBackUnderStandard_ItsInheritedPartFollows_AndItsOwnPartHolds()
    {
        // C's own narrowing is Limited. Under a Restricted record it is Restricted (the inherited part raises it); moved back
        // under a Standard one the inherited part falls away and its own Limited holds. Before #4311 it ended Standard.
        var world = World(oldLevel: Standard, newLevel: Restricted, communicationLevel: Limited);
        // The person's Limited was set through the route, which refreshes after an edit of the column: it is recorded as C's own.
        await EditCAsync(world, Limited);
        RecordOf(world).OwnPermission.Should().Be(Limited);

        (await RefileCAsync(world, NewMatter)).IsRefused.Should().BeFalse();
        world.StampedAccess("sprk_communication", CommunicationId).Should().Be(Restricted, "a re-file may raise it");
        RecordOf(world).OwnPermission.Should().Be(Limited, "its own part is kept under the stricter parent");

        (await RefileCAsync(world, OldMatter)).IsRefused.Should().BeFalse();
        world.StampedAccess("sprk_communication", CommunicationId).Should().Be(Limited,
            "the inherited Restricted follows the parent down; the own Limited holds");
        RecordOf(world).OwnPermission.Should().Be(Limited);
        RecordOf(world).FloorPermission.Should().Be(Standard);
    }

    [Fact]
    public async Task C_WithNoOwnNarrowing_MovedUnderARestrictedRecordAndBack_FollowsItsParentBothWays()
    {
        // Must not fire: an inherited value is not an own narrowing (the record says so), so it follows the parent down again.
        var world = World(oldLevel: Standard, newLevel: Restricted, communicationLevel: Standard);

        await RefileCAsync(world, NewMatter);
        world.StampedAccess("sprk_communication", CommunicationId).Should().Be(Restricted);
        await RefileCAsync(world, OldMatter);

        world.StampedAccess("sprk_communication", CommunicationId).Should().Be(Standard, "an inherited value follows the parent");
        RecordOf(world).OwnPermission.Should().BeNull();
    }

    [Fact]
    public async Task AUsersEdit_AtTheInheritedValue_RemovesCsOwnNarrowing()
    {
        // C's own Restricted is recorded by the re-file; a person then sets it to its parents' Standard. That removes the own
        // narrowing, so a later re-file and a parent's change no longer hold it up. Before #4311 C had no record at all.
        var world = World(oldLevel: Standard, newLevel: Standard, communicationLevel: Restricted);
        await RefileCAsync(world, NewMatter);
        RecordOf(world).OwnPermission.Should().Be(Restricted);

        await EditCAsync(world, Standard);

        world.StampedAccess("sprk_communication", CommunicationId).Should().Be(Standard);
        RecordOf(world).OwnPermission.Should().BeNull("an edit at or below the inherited value removes the own narrowing");

        world.Stamps.Set("sprk_matter", OldMatter, "sprk_accesspermission", new OptionSetValue(Restricted));
        await RefileCAsync(world, OldMatter);
        world.StampedAccess("sprk_communication", CommunicationId).Should().Be(Restricted);
        world.Stamps.Set("sprk_matter", OldMatter, "sprk_accesspermission", new OptionSetValue(Standard));
        await world.Restamper.RefreshInheritedAccessPermissionAsync("sprk_communication", CommunicationId, CancellationToken.None);
        world.StampedAccess("sprk_communication", CommunicationId).Should().Be(Standard, "it follows its parent: nothing of its own");
    }

    [Theory]
    [InlineData(Standard, Restricted, Restricted)] // must not fire: C's Restricted (maybe its own) is never lowered
    [InlineData(Restricted, Standard, Restricted)] // must fire: below the new parent's value, it is raised
    [InlineData(Standard, Limited, Limited)] // unchanged: at or above the floor, nothing is written
    public async Task WhenCommunicationsLackTheRecordColumn_CIsOnlyRaised_NeverLowered_AndNoRecordIsWritten(
        int newLevel, int communicationLevel, int expected)
    {
        // Fail closed before the schema exists: C's own narrowing cannot be read, so it is decided raise-only. The world refuses
        // any read or write of a communication that names the missing column. Before #4311 the first row was lowered to Standard.
        var world = World(oldLevel: Standard, newLevel: newLevel, communicationLevel: communicationLevel, recordColumn: false);

        var answer = await RefileCAsync(world, NewMatter);

        answer.IsRefused.Should().BeFalse(answer.Reason);
        world.StampedAccess("sprk_communication", CommunicationId).Should().Be(expected);
        world.Stamps.AccessRecordWrites.Should().NotContain(w => w.Table == "sprk_communication");
        if (expected == communicationLevel)
            world.Stamps.AccessPermissionWrites.Should().NotContain(w => w.Table == "sprk_communication");
    }
}
