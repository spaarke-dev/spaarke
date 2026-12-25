// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/ChildAccessPermission/**`
//   - Justification: spaarkeai-word-add-in-r1 task 155b-2 (#3879), uac-r2's conditions on the D3 fallback: an Outlook .eml whose Access
//     Permission could not be decided at its save is created fail-closed (own Restricted, PROVISIONAL, linked to C in the same create),
//     and the reconciler releases it to its parents' value once they can be read; a person's Restricted set after that stays. The .eml
//     is the one the REAL Office save created (EmailFilingSaveHost), carried into this job's world as created.

using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Tests.Integration.DataMutation.OfficeVersionSave;
using Xunit;

namespace Sprk.Bff.Api.Tests.DataMutation.ChildAccessPermission;

public partial class ChildAccessPermissionReconcileTests
{
    /// <summary>
    /// The .eml an Office save creates when its Access Permission cannot be decided (owner D3, the pick's parent read faults), as the
    /// REAL save created it: its value and its record, and its link to C, which in this world is <paramref name="communication"/>.
    /// </summary>
    private static async Task<Guid> SavedUndecidedEmlAsync(Harness job, Guid communication)
    {
        using var host = new EmailFilingSaveHost(existing: true);
        host.World.EmailFiling.FaultParentRead("sprk_matter", EmailFilingSaveHost.Y);
        var response = await host.SaveAsync();
        response.StatusCode.Should().Be(System.Net.HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        var created = host.World.CreatedDocumentRequests.Should().ContainSingle().Subject;
        created.RelatedCommunicationId.Should().Be(host.CommunicationId, "the save linked it to its C in the create");

        var document = job.Child("sprk_document", created.AccessPermission,
            ("sprk_relatedcommunication", "sprk_communication", communication));
        job.World.Set("sprk_document", document, Record, created.AccessInheritanceRecord);
        job.World.Modified("sprk_document", document, job.Now.UtcDateTime);
        return document;
    }

    [Fact]
    public async Task Task155_D3Fallback_TheUndecidedEml_IsCreatedProvisionalRestricted_AndOnePassWithReadableParentsReleasesItToTheFloor()
    {
        var job = new Harness();
        var (_, communication) = CommunicationUnder(job, Standard);
        var eml = await SavedUndecidedEmlAsync(job, communication);

        ValueOf(job, eml).Should().Be(Restricted, "fail closed at the save");
        RecordOf(job, eml).OwnProvisional.Should().BeTrue("the save's own Restricted is provisional");

        await job.RunAsync();

        ValueOf(job, eml).Should().Be(Standard, "C's parents are read now: the floor they give");
        var record = RecordOf(job, eml);
        record.OwnPermission.Should().BeNull("released");
        record.OwnProvisional.Should().BeFalse();
        record.FloorPermission.Should().Be(Standard);
    }

    [Fact]
    public async Task Task155_D3Fallback_ARestrictedSetByHandAfterTheRelease_StaysAfterTheNextPass()
    {
        var job = new Harness();
        var (_, communication) = CommunicationUnder(job, Standard);
        var eml = await SavedUndecidedEmlAsync(job, communication);
        RecordOf(job, eml).OwnProvisional.Should().BeTrue("the save created it provisional Restricted");
        await job.RunAsync();
        ValueOf(job, eml).Should().Be(Standard);

        job.World.Set("sprk_document", eml, Column, new OptionSetValue(Restricted)); // a person sets it
        job.World.Modified("sprk_document", eml, job.Now.UtcDateTime);
        await job.RunAsync();
        await job.RunAsync();

        ValueOf(job, eml).Should().Be(Restricted, "a person's Restricted is never released");
        RecordOf(job, eml).OwnPermission.Should().Be(Restricted);
        RecordOf(job, eml).OwnProvisional.Should().BeFalse();
    }
}
