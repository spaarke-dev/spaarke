// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/RecordOwnership/**`
//   - Justification: spaarkeai-word-add-in-r1 task 157, rule 5 of the update planner, uac-r2 condition (e): the Outlook dialog's
//     cross-type Change (C filed to a matter moved to a project; the body sends the project's lookup, nulls the matter's and sends
//     the new pair id with NO type) goes through PATCH /api/communications/{id}/filing, has the project's type filled by the planner,
//     and runs the inherited Access Permission refresh: what C inherits follows the new project.
//     The full form of (e) — a hand-set narrowing kept, only the inherited part dropped (a Restricted matter → a Standard project)
//     — depends on #4311 (uac-r2, not merged): today a filed communication's value equals its new parent's (decision D7, pinned by
//     CommunicationRefileAccessFloorTests). That narrowing assertion lands with #4311.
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
    /// documents filed with it, the project at <paramref name="projectLevel"/>; C's own value is the matter's.</summary>
    private void FiledToTheOldMatter(int matterLevel, int projectLevel)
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
        _world.Stamps.Set("sprk_communication", CommunicationId, "sprk_accesspermission", new OptionSetValue(matterLevel));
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
        // Today (D7): C's value equals the new parent's. With #4311 a hand-set narrowing on C will be kept here and only the
        // inherited part dropped; that assertion lands with #4311.
        FiledToTheOldMatter(matterLevel: Restricted, projectLevel: Standard);
        var user = User();

        var result = await PatchAsync(user, MatterToProjectWithNoType());

        new[] { StatusCodes.Status204NoContent, StatusCodes.Status200OK }.Should().Contain(Status(result), Body(result));
        ShouldBeFiledToTheProjectWithItsType(user);
        _world.StampedAccess("sprk_communication", CommunicationId).Should().Be(Standard,
            "the inherited Restricted of the matter is dropped: C follows the Standard project");
    }
}
