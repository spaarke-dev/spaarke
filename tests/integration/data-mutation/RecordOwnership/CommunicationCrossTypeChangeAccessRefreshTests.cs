// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/RecordOwnership/**`
//   - Justification: spaarkeai-word-add-in-r1 task 157, rule 5 of the update planner, uac-r2 condition (e): the Outlook dialog's
//     cross-type Change (C filed to a matter moved to a project; the body sends the project's lookup, nulls the matter's and sends
//     the new pair id with NO type) goes through PATCH /api/communications/{id}/filing, has the project's type filled by the planner,
//     and runs the inherited Access Permission refresh: what C inherits follows the new project.
//     The full form of (e) is pinned too (#4311, merged): a C with no narrowing of its own follows the project down (the control),
//     while a C narrowed by hand keeps its Restricted and only the inherited part is dropped (a Restricted matter → a Standard
//     project). A hand-set narrowing is C's own record (sprk_accessinheritance, own Restricted), as the communication writers and
//     the re-file refresh store it (CommunicationOwnNarrowingRefileTests).
//
// The REAL filing route, the REAL planner, the REAL resolver, mirror and restamper run over EmailFilingMirrorWorld (Dataverse, the
// index queue and the caller's rights are the only doubles, ADR-038 §4), set up as EmailDocumentFilingMirrorPrimarySwitchTests.

using System.Security.Claims;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Tests.DataMutation.Communication;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using static Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership.EmailFilingMirrorWorld;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

[Trait("status", "task-157-word-add-in-r1")]
public sealed class CommunicationCrossTypeChangeAccessRefreshTests
{
    private static readonly Guid MatterType = Guid.Parse("15715715-0000-4000-8000-000000000701");
    private static readonly Guid ProjectType = Guid.Parse("15715715-0000-4000-8000-000000000702");

    private static EntityReference CommunicationRef => new("sprk_communication", CommunicationId);

    private readonly EmailFilingMirrorWorld _world = new();

    /// <summary>C (Resolved) filed to the old matter at <paramref name="matterLevel"/> by its lookup and its whole pair, its email
    /// documents filed with it, the project at <paramref name="projectLevel"/>; C's own value is the matter's.
    /// <paramref name="handNarrowedTo"/>: C was also narrowed by hand to this level, recorded as its own narrowing (#4311), and its
    /// stored value is the higher of that and the matter's.</summary>
    private void FiledToTheOldMatter(int matterLevel, int projectLevel, int? handNarrowedTo = null)
    {
        // The private-message write guard's read (fm task 056) answered from the world: C is an ordinary message.
        _world.AppOnly.AnsweringTheGuardFrom(q => _world.Directory.Answer(q));
        _world.Directory
            .WithRecord("sprk_recordtype_ref", MatterType, null,
                extra: new Dictionary<string, object> { ["sprk_recordlogicalname"] = "sprk_matter" })
            .WithRecord("sprk_recordtype_ref", ProjectType, null,
                extra: new Dictionary<string, object> { ["sprk_recordlogicalname"] = "sprk_project" });
        _world.EmailCommunication(
            ("sprk_regardingmatter", MatterRef(OldMatter)),
            ("sprk_regardingrecordid", OldMatter.ToString("D")),
            ("sprk_regardingrecordtype", new EntityReference("sprk_recordtype_ref", MatterType)));
        _world.EmlArchive(("sprk_matter", MatterRef(OldMatter)));
        _world.Document(Attachment, EmailAttachmentSource, ("sprk_relatedcommunication", CommunicationRef),
            ("sprk_matter", MatterRef(OldMatter)));
        _world.Document(SavedAttachment, ("sprk_parentdocument", new EntityReference("sprk_document", Eml)),
            ("sprk_matter", MatterRef(OldMatter)));
        _world.Stamps
            .Add("sprk_matter", OldMatter, ("sprk_accesspermission", new OptionSetValue(matterLevel)))
            .Add("sprk_project", Project, ("sprk_accesspermission", new OptionSetValue(projectLevel)));
        _world.Stamps.Set("sprk_communication", CommunicationId, "sprk_accesspermission",
            new OptionSetValue(Math.Max(matterLevel, handNarrowedTo ?? matterLevel)));
        _world.Stamps.CommunicationsHaveAccessRecordColumn = true;
        // C's access record, as #4311 stores it once a communication is filed: the matter's value as its floor, and its own
        // narrowing only when someone set one by hand. Without a record a stored Restricted reads as C's own (fail closed).
        _world.Stamps.Set("sprk_communication", CommunicationId, AccessInheritance.Column,
            new AccessInheritance([$"sprk_matter:{OldMatter:D}"], false, matterLevel, false, handNarrowedTo).Serialize());
    }

    /// <summary>The caller's Dataverse: C as they read it (its pair and lookup), the catalog, and each PATCH landed on the world —
    /// its lookups and pair on the row, and its lookups in the restamper's and reconciler's worlds (as <c>RefileAsync</c> lands them).</summary>
    private SecureChildOwnershipAiToolTests.ScriptedUserClient User()
    {
        var user = new SecureChildOwnershipAiToolTests.ScriptedUserClient(OwnershipDirectory.CallerUserId);
        user.RecordTypes[MatterType] = "sprk_matter";
        user.RecordTypes[ProjectType] = "sprk_project";
        user.RowValues[CommunicationId] = new()
        {
            ["sprk_regardingrecordid"] = OldMatter.ToString("D"),
            ["_sprk_regardingrecordtype_value"] = MatterType.ToString("D"),
            ["_sprk_regardingmatter_value"] = OldMatter.ToString("D"),
        };
        user.RowValues[Project] = new() { [RegardingRecordType.GetPrimaryNameField("sprk_project")!] = "Project Alpha" };
        user.OnPatch = (path, body) =>
        {
            _world.Directory.ApplyPatch(path, body);
            using var json = JsonDocument.Parse(body);
            if (json.RootElement.TryGetProperty("sprk_regardingrecordid", out var pair))
            {
                _world.Directory.Write("sprk_communication", CommunicationId, new Dictionary<string, object?>
                {
                    ["sprk_regardingrecordid"] = pair.ValueKind == JsonValueKind.String ? pair.GetString() : null,
                });
            }

            foreach (var column in new[] { "sprk_regardingmatter", "sprk_regardingproject" })
            {
                var held = _world.CommunicationRow.GetAttributeValue<EntityReference>(column);
                _world.Stamps.Set("sprk_communication", CommunicationId, column, held);
                _world.Shares.Set("sprk_communication", CommunicationId, column, held);
            }
        };
        return user;
    }

    /// <summary>The Outlook dialog's cross-type Change body (office-addins <c>buildMoveBody</c>, task 157 rule 5).</summary>
    private static Dictionary<string, object?> MatterToProjectWithNoType() => new()
    {
        ["sprk_RegardingProject@odata.bind"] = $"/sprk_projects({Project:D})",
        ["sprk_RegardingMatter@odata.bind"] = null,
        ["sprk_regardingrecordid"] = Project.ToString("D"),
    };

    private Task<IResult> PatchAsync(SecureChildOwnershipAiToolTests.ScriptedUserClient user, Dictionary<string, object?> body) =>
        CommunicationEndpoints.RefileCommunicationAsync(
            CommunicationId, JsonSerializer.SerializeToElement(body), user, _world.Resolver, _world.Restamper, _world.Children,
            new Mock<IGenericEntityService>().AnsweringTheGuardFrom(q => _world.Directory.Answer(q)).Object,
            signalTrigger: null, CallerContext(), NullLogger<Program>.Instance, CancellationToken.None);

    private HttpContext CallerContext() => new DefaultHttpContext
    {
        RequestServices = new ServiceCollection().AddSingleton(_world.NewMirror()).BuildServiceProvider(),
        User = new ClaimsPrincipal(new ClaimsIdentity(new[]
        {
            new Claim("oid", OwnershipDirectory.CallerOid.ToString()),
            new Claim("http://schemas.microsoft.com/identity/claims/objectidentifier", OwnershipDirectory.CallerOid.ToString()),
        }, "test")),
    };

    private static int Status(IResult result) => ((IStatusCodeHttpResult)result).StatusCode ?? 0;

    private static string Body(IResult result) =>
        result is ProblemHttpResult problem ? JsonSerializer.Serialize(problem.ProblemDetails) : string.Empty;

    private void ShouldBeFiledToTheProjectWithItsType(SecureChildOwnershipAiToolTests.ScriptedUserClient user)
    {
        Held(_world.CommunicationRow, "sprk_regardingproject").Should().Be(Project);
        Held(_world.CommunicationRow, "sprk_regardingmatter").Should().BeNull("the old matter's lookup is nulled");
        _world.CommunicationRow.GetAttributeValue<string>("sprk_regardingrecordid").Should().Be(Project.ToString("D"));
        user.Patches.Should().Contain(p => p.Body.Contains($"/sprk_recordtype_refs({ProjectType:D})", StringComparison.Ordinal),
            "rule 5 filled the project's type");
    }

    [Fact]
    public async Task ACrossTypeChange_ToARestrictedProject_RunsTheInheritedRefresh_CRisesToRestricted()
    {
        FiledToTheOldMatter(matterLevel: Standard, projectLevel: Restricted);
        var user = User();

        var result = await PatchAsync(user, MatterToProjectWithNoType());

        new[] { StatusCodes.Status204NoContent, StatusCodes.Status200OK }.Should().Contain(Status(result), Body(result));
        ShouldBeFiledToTheProjectWithItsType(user);
        _world.StampedAccess("sprk_communication", CommunicationId).Should().Be(Restricted,
            "the inherited Access Permission refresh ran on the cross-type move: C follows the Restricted project");
    }

    [Fact]
    public async Task ACrossTypeChange_FromARestrictedMatterToAStandardProject_ItsInheritedValueFollowsTheProject()
    {
        // The control: C has no narrowing of its own, its Restricted is only the matter's, so it follows the project to Standard.
        FiledToTheOldMatter(matterLevel: Restricted, projectLevel: Standard);
        var user = User();

        var result = await PatchAsync(user, MatterToProjectWithNoType());

        new[] { StatusCodes.Status204NoContent, StatusCodes.Status200OK }.Should().Contain(Status(result), Body(result));
        ShouldBeFiledToTheProjectWithItsType(user);
        _world.StampedAccess("sprk_communication", CommunicationId).Should().Be(Standard,
            "the inherited Restricted of the matter is dropped: C follows the Standard project");
        // uac-r2 pass 2 (optional): C's access record says the same — the floor is the Standard project's, and no own value.
        var (record, unreadable) = AccessInheritance.Parse(
            _world.Stamps.ValueOf<string>("sprk_communication", CommunicationId, AccessInheritance.Column));
        unreadable.Should().BeFalse();
        record.Should().NotBeNull();
        record!.FloorPermission.Should().Be(Standard, "the floor followed the Standard project");
        record.OwnPermission.Should().BeNull("C was never narrowed by hand");
        record.Parents.Should().Contain($"sprk_project:{Project:D}").And.NotContain($"sprk_matter:{OldMatter:D}");
    }

    [Fact]
    public async Task ACrossTypeChange_OfACNarrowedByHand_ToAStandardProject_KeepsItsOwnRestricted_OnlyTheInheritedPartIsDropped()
    {
        // C was narrowed to Restricted by hand (its own record) and is filed to a Restricted matter. Moved to a Standard project the
        // matter's inherited Restricted falls away, but C's own Restricted holds (#4311: a re-file never lowers an own narrowing).
        FiledToTheOldMatter(matterLevel: Restricted, projectLevel: Standard, handNarrowedTo: Restricted);
        var user = User();

        var result = await PatchAsync(user, MatterToProjectWithNoType());

        new[] { StatusCodes.Status204NoContent, StatusCodes.Status200OK }.Should().Contain(Status(result), Body(result));
        ShouldBeFiledToTheProjectWithItsType(user);
        _world.StampedAccess("sprk_communication", CommunicationId).Should().Be(Restricted,
            "C's own hand-set Restricted is kept across the cross-type move");
        var (record, unreadable) = AccessInheritance.Parse(
            _world.Stamps.ValueOf<string>("sprk_communication", CommunicationId, AccessInheritance.Column));
        unreadable.Should().BeFalse();
        record.Should().NotBeNull();
        record!.OwnPermission.Should().Be(Restricted, "the narrowing stays recorded as C's own");
        record.FloorPermission.Should().Be(Standard, "only the inherited part followed the project down");
        record.Parents.Should().Contain($"sprk_project:{Project:D}").And.NotContain($"sprk_matter:{OldMatter:D}");
    }
}
