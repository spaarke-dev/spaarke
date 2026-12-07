// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/RecordOwnership/**`
//   - Justification: spaarkeai-word-add-in-r1 task 158 part 3e, item (b) — whether switching an email communication's PRIMARY
//     record between two ownership parents in different business units (the regarding pair alone; both lookups already held)
//     re-decides its owner, as a re-file that makes that record primary would. Verified: it does not, and neither does such a
//     re-file — a communication's owner never reads its pair — while its email documents follow the pair. Both tests are kept
//     SKIPPED with the reason (OwnerIgnoresThePair) until the owner rule is ruled on; they pass once it follows the pair.
//
// The REAL filing route, the REAL resolver and the REAL mirror run over EmailFilingMirrorWorld (Dataverse and the caller's rights
// are the only doubles, ADR-038 §4).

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
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Tests.DataMutation.Communication;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using static Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership.EmailFilingMirrorWorld;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

public sealed class EmailCommunicationPrimarySwitchOwnerTests
{
    private static readonly Guid MatterType = Guid.Parse("15415415-0000-4000-8000-000000000901");
    private static readonly Guid ProjectType = Guid.Parse("15415415-0000-4000-8000-000000000902");

    /// <summary>A project in the second business unit (BU2), owned by that unit's team; the old matter is in BU1.</summary>
    private static readonly Guid BuTwoProject = Guid.Parse("15415415-0000-4000-8000-000000000903");

    private static EntityReference CommunicationRef => new("sprk_communication", CommunicationId);

    private readonly EmailFilingMirrorWorld _world = new();

    public EmailCommunicationPrimarySwitchOwnerTests()
    {
        _world.AppOnly.AnsweringTheGuardFrom(q => _world.Directory.Answer(q));
        _world.Directory
            .WithRecord("sprk_recordtype_ref", MatterType, null,
                extra: new Dictionary<string, object> { ["sprk_recordlogicalname"] = "sprk_matter" })
            .WithRecord("sprk_recordtype_ref", ProjectType, null,
                extra: new Dictionary<string, object> { ["sprk_recordlogicalname"] = "sprk_project" })
            .WithRecord("sprk_project", BuTwoProject, OwnershipDirectory.CustomerChildBu, isSecure: false,
                owningTeam: OwnershipDirectory.CustomerChildTeam);
    }

    /// <summary>C (owned in BU1 like its primary, the old matter), holding <paramref name="holdsTheProject"/> the BU2 project too,
    /// and its email documents filed as C's filing gives them.</summary>
    private void Given(bool holdsTheProject)
    {
        var columns = new List<(string, object)>
        {
            ("sprk_regardingmatter", MatterRef(OldMatter)),
            ("sprk_regardingrecordid", OldMatter.ToString("D")),
            ("sprk_regardingrecordtype", new EntityReference("sprk_recordtype_ref", MatterType)),
        };
        if (holdsTheProject)
            columns.Add(("sprk_regardingproject", ProjectRef(BuTwoProject)));
        _world.EmailCommunication(columns.ToArray());

        var filing = holdsTheProject
            ? new (string, object)[] { ("sprk_matter", MatterRef(OldMatter)), ("sprk_relatedproject", ProjectRef(BuTwoProject)) }
            : [("sprk_matter", MatterRef(OldMatter))];
        _world.EmlArchive(filing);
        _world.Document(Attachment,
            filing.Append(("sprk_relatedcommunication", CommunicationRef)).Append(EmailAttachmentSource).ToArray());
    }

    private SecureChildOwnershipAiToolTests.ScriptedUserClient User(bool holdsTheProject)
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
        if (holdsTheProject)
            user.RowValues[CommunicationId]["_sprk_regardingproject_value"] = BuTwoProject.ToString("D");
        user.RowValues[BuTwoProject] = new() { ["sprk_projectname"] = "Project Beta" };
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
        };
        return user;
    }

    private Task<IResult> FilingPatchAsync(SecureChildOwnershipAiToolTests.ScriptedUserClient user) =>
        CommunicationEndpoints.RefileCommunicationAsync(
            CommunicationId,
            JsonSerializer.SerializeToElement(new Dictionary<string, object?>
            {
                ["sprk_RegardingProject@odata.bind"] = $"/sprk_projects({BuTwoProject:D})",
                ["sprk_regardingrecordid"] = BuTwoProject.ToString("D"),
                ["sprk_RegardingRecordType@odata.bind"] = $"/sprk_recordtype_refs({ProjectType:D})",
            }),
            user, _world.Resolver, _world.Restamper, _world.Children,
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

    private static int? Status(IResult result) => ((IStatusCodeHttpResult)result).StatusCode;

    private static string Body(IResult result) =>
        result is ProblemHttpResult problem ? JsonSerializer.Serialize(problem.ProblemDetails) : string.Empty;

    private Guid? OwnerOf(string table, Guid id) => _world.Directory.Row(table, id).GetAttributeValue<EntityReference>("ownerid")?.Id;

    /// <summary>Task 158 part 3e item (b), verified 2026-12-06: NOT the case today. A communication's owner reads its parents in
    /// the table's lineage order alone (SecureChildLineage: the matter before the project); RecordOwnershipContext.SubjectColumnOf
    /// answers null for sprk_communication (not a host table of TodoRegardingBuilder.RegardingLookupsByHostTable), so the pair never
    /// orders them, and ReparentCoreAsync reads the pair as held before the change. Its email documents follow the pair
    /// (EmailDocumentFilingMap.GoverningOf), so after the switch C stays owned in BU1 and its documents move to BU2. The owner rule
    /// is RecordOwnershipResolver's, which uac-r2 relies on: reported, not changed here.</summary>
    private const string OwnerIgnoresThePair =
        "Task 158 part 3e (b): a communication's owner ignores its regarding pair (lineage order only), so a primary switch, or a "
        + "re-file that makes another record primary, keeps the owner of the first record in lineage order while the email "
        + "documents follow the pair. RecordOwnershipResolver behaviour (uac-r2): reported, awaiting a ruling.";

    [Fact(Skip = OwnerIgnoresThePair)]
    public async Task AReFileThatMakesTheBuTwoProjectPrimary_OwnsTheCommunicationInBuTwo()
    {
        // The yardstick the claim names: C holds the BU1 matter only; the same body files it to the BU2 project too, as its primary —
        // a parent change, so the owner is re-decided over C's parents. Today the matter still comes first (lineage order).
        Given(holdsTheProject: false);
        OwnerOf("sprk_communication", CommunicationId).Should().Be(OwnershipDirectory.ChildTeam);

        var result = await FilingPatchAsync(User(holdsTheProject: false));

        Status(result).Should().Be(StatusCodes.Status204NoContent, Body(result));
        OwnerOf("sprk_communication", CommunicationId).Should().Be(OwnershipDirectory.CustomerChildTeam,
            "the primary record governs the owner");
    }

    [Fact(Skip = OwnerIgnoresThePair)]
    public async Task SwitchingThePrimaryBetweenTwoHeldParentsInDifferentBusinessUnits_OwnsTheCommunicationLikeTheNewPrimary()
    {
        // Item (b): C already holds the BU2 project; the same body only makes it the primary (a re-bind, no parent moves). The
        // end state equals the control's, so the owner (and through the mirror, its documents') should be BU2's.
        Given(holdsTheProject: true);
        OwnerOf("sprk_communication", CommunicationId).Should().Be(OwnershipDirectory.ChildTeam);

        var result = await FilingPatchAsync(User(holdsTheProject: true));

        Status(result).Should().Be(StatusCodes.Status204NoContent, Body(result));
        _world.CommunicationRow.GetAttributeValue<string>("sprk_regardingrecordid").Should().Be(BuTwoProject.ToString("D"));
        Held(_world.Row(Eml), "sprk_project").Should().Be(BuTwoProject, "the mirror moved the governing column (part 3d)");
        OwnerOf("sprk_communication", CommunicationId).Should().Be(OwnershipDirectory.CustomerChildTeam,
            "the new primary governs the owner, as the control's re-file decides it");
        OwnerOf("sprk_document", Eml).Should().Be(OwnershipDirectory.CustomerChildTeam,
            "a document governed by the BU2 project is owned like it");
    }
}
