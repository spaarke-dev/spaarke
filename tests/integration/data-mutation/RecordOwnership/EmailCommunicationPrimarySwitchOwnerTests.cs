// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/RecordOwnership/**`
//   - Justification: spaarkeai-word-add-in-r1 task 158 part 3e, item (b), ruled in part 3f (uac-r2 2026-12-07, round 129's
//     primary-parent rule): an email communication with parents in more than one business unit is owned by its PRIMARY record's
//     unit (the regarding pair), not by lineage order — on a re-file that makes another record primary, and on a switch of the
//     primary between two parents it already holds — so it and its email documents (which follow the pair) end in one unit. A
//     re-file that keeps the primary, and a secure parent, keep today's answer. Defect a (uac-r2 2026-12-07): a PLAIN writer's
//     change of the pair (EmailDocumentFilingMirror.AroundPlainWriteAsync, which every plain writer runs) re-decides the owner
//     through the one owner path, RecordOwnershipResolver.ReparentAsync; a pair move that keeps the first parent leaves it.
//     Defect b: a re-file whose owner write fails puts the pair back with the lookups. K7 (uac-r2 ruling, fix round 2): the
//     rule is one rule for every sprk_communication type (chat, ACS message, SMS, notification), not email only.
//
// The REAL filing route, the REAL resolver and the REAL mirror run over EmailFilingMirrorWorld (Dataverse and the caller's rights
// are the only doubles, ADR-038 §4).

using System.Security.Claims;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Tests.Services.Communication;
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

    /// <summary>C (owned in BU1 like its primary, <paramref name="matter"/>), holding <paramref name="holdsTheProject"/> the BU2
    /// project too, and its email documents filed as C's filing gives them.</summary>
    private void Given(bool holdsTheProject, Guid? matter = null, CommunicationType? type = null)
    {
        var primary = matter ?? OldMatter;
        var columns = new List<(string, object)>
        {
            ("sprk_regardingmatter", MatterRef(primary)),
            ("sprk_regardingrecordid", primary.ToString("D")),
            ("sprk_regardingrecordtype", new EntityReference("sprk_recordtype_ref", MatterType)),
        };
        if (holdsTheProject)
            columns.Add(("sprk_regardingproject", ProjectRef(BuTwoProject)));
        if (type is { } communicationType)
            columns.Add(("sprk_communicationtype", new OptionSetValue((int)communicationType)));
        _world.EmailCommunication(columns.ToArray());

        var filing = holdsTheProject
            ? new (string, object)[] { ("sprk_matter", MatterRef(primary)), ("sprk_relatedproject", ProjectRef(BuTwoProject)) }
            : [("sprk_matter", MatterRef(primary))];
        _world.EmlArchive(filing);
        _world.Document(Attachment,
            filing.Append(("sprk_relatedcommunication", CommunicationRef)).Append(EmailAttachmentSource).ToArray());
    }

    private SecureChildOwnershipAiToolTests.ScriptedUserClient User(bool holdsTheProject, Guid? matter = null)
    {
        var primary = matter ?? OldMatter;
        var user = new SecureChildOwnershipAiToolTests.ScriptedUserClient(OwnershipDirectory.CallerUserId);
        user.RecordTypes[MatterType] = "sprk_matter";
        user.RecordTypes[ProjectType] = "sprk_project";
        user.RowValues[CommunicationId] = new()
        {
            ["sprk_regardingrecordid"] = primary.ToString("D"),
            ["_sprk_regardingrecordtype_value"] = MatterType.ToString("D"),
            ["_sprk_regardingmatter_value"] = primary.ToString("D"),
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

    /// <summary>The BU2 project's lookup with the pair naming it: the project made C's primary.</summary>
    private static Dictionary<string, object?> MakeTheProjectPrimary() => new()
    {
        ["sprk_RegardingProject@odata.bind"] = $"/sprk_projects({BuTwoProject:D})",
        ["sprk_regardingrecordid"] = BuTwoProject.ToString("D"),
        ["sprk_RegardingRecordType@odata.bind"] = $"/sprk_recordtype_refs({ProjectType:D})",
    };

    /// <summary>The BU2 project's lookup alone: C is filed to it too, its pair (the old matter) kept.</summary>
    private static Dictionary<string, object?> AddTheProjectKeepingThePrimary() => new()
    {
        ["sprk_RegardingProject@odata.bind"] = $"/sprk_projects({BuTwoProject:D})",
    };

    private Task<IResult> FilingPatchAsync(
        SecureChildOwnershipAiToolTests.ScriptedUserClient user, Dictionary<string, object?>? payload = null) =>
        CommunicationEndpoints.RefileCommunicationAsync(
            CommunicationId,
            JsonSerializer.SerializeToElement(payload ?? MakeTheProjectPrimary()),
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

    /// <summary>C's email documents are owned in the same unit as C: the documents follow the pair, and so does C now.</summary>
    private void TheEmailAndItsDocumentsAreOwnedBy(Guid team, string because)
    {
        OwnerOf("sprk_communication", CommunicationId).Should().Be(team, because);
        foreach (var document in new[] { Eml, Attachment })
            OwnerOf("sprk_document", document).Should().Be(team, $"{document} is owned in the same unit as its email");
    }

    [Fact]
    public async Task AReFileThatMakesTheBuTwoProjectPrimary_OwnsTheCommunicationInBuTwo()
    {
        // Must fire. C holds the BU1 matter only; the body files it to the BU2 project too, as its primary — a parent change, so
        // the owner is re-decided over C's parents. Before part 3f the matter still came first (lineage order) and C stayed in BU1.
        Given(holdsTheProject: false);
        OwnerOf("sprk_communication", CommunicationId).Should().Be(OwnershipDirectory.ChildTeam);

        var result = await FilingPatchAsync(User(holdsTheProject: false));

        Status(result).Should().Be(StatusCodes.Status204NoContent, Body(result));
        TheEmailAndItsDocumentsAreOwnedBy(OwnershipDirectory.CustomerChildTeam, "the primary record governs the owner");
    }

    [Fact]
    public async Task SwitchingThePrimaryBetweenTwoHeldParentsInDifferentBusinessUnits_OwnsTheCommunicationLikeTheNewPrimary()
    {
        // Must fire. C already holds the BU2 project; the same body only makes it the primary (a re-bind, no parent moves). Before
        // part 3f the re-bind skipped the owner decision: C stayed in BU1 while its documents moved to BU2.
        Given(holdsTheProject: true);
        OwnerOf("sprk_communication", CommunicationId).Should().Be(OwnershipDirectory.ChildTeam);

        var result = await FilingPatchAsync(User(holdsTheProject: true));

        Status(result).Should().Be(StatusCodes.Status204NoContent, Body(result));
        _world.CommunicationRow.GetAttributeValue<string>("sprk_regardingrecordid").Should().Be(BuTwoProject.ToString("D"));
        Held(_world.Row(Eml), "sprk_project").Should().Be(BuTwoProject, "the mirror moved the governing column (part 3d)");
        TheEmailAndItsDocumentsAreOwnedBy(OwnershipDirectory.CustomerChildTeam,
            "the new primary governs the owner, as the control's re-file decides it");
    }

    [Fact]
    public async Task AReFileThatKeepsThePrimary_LeavesTheOwnerUnchanged()
    {
        // Must not fire. The body files C to the BU2 project too but keeps its pair on the BU1 matter: the matter is still the
        // primary, so C (and its documents, which follow the pair) stay in BU1.
        Given(holdsTheProject: false);

        var result = await FilingPatchAsync(User(holdsTheProject: false), AddTheProjectKeepingThePrimary());

        Status(result).Should().Be(StatusCodes.Status204NoContent, Body(result));
        _world.CommunicationRow.GetAttributeValue<EntityReference>("sprk_regardingproject")?.Id.Should().Be(BuTwoProject);
        _world.CommunicationRow.GetAttributeValue<string>("sprk_regardingrecordid").Should().Be(OldMatter.ToString("D"));
        TheEmailAndItsDocumentsAreOwnedBy(OwnershipDirectory.ChildTeam, "the primary is unchanged, so is the owner");
    }

    [Fact]
    public async Task SwitchingThePrimaryAwayFromASecureParent_KeepsTheSecureOwner()
    {
        // Must not fire. C holds a Secure matter (its primary, owned by the Secure Record owner team) and the BU2 project; making
        // the ordinary project primary does not take C out of isolation: a secure parent still wins (secure-if-any).
        Given(holdsTheProject: true, matter: SecureMatter);
        _world.Directory.Write("sprk_communication", CommunicationId, new Dictionary<string, object?>
        {
            ["ownerid"] = new EntityReference("team", OwnershipDirectory.SecureNamedTeam),
        });

        var result = await FilingPatchAsync(User(holdsTheProject: true, matter: SecureMatter));

        Status(result).Should().Be(StatusCodes.Status204NoContent, Body(result));
        _world.CommunicationRow.GetAttributeValue<string>("sprk_regardingrecordid").Should().Be(BuTwoProject.ToString("D"));
        OwnerOf("sprk_communication", CommunicationId).Should().Be(OwnershipDirectory.SecureNamedTeam,
            "C is still filed under the Secure matter");
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // K7 (uac-r2 ruling): the primary-unit owner rule is ONE rule for every sprk_communication type, not email only
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Theory]
    [InlineData(CommunicationType.TeamsMessage)]
    [InlineData(CommunicationType.SMS)]
    [InlineData(CommunicationType.Notification)]
    [InlineData(CommunicationType.Message)]
    public async Task ANonEmailCommunication_WithParentsInTwoUnits_IsOwnedByTheUnitOfItsPair(CommunicationType type)
    {
        // Must fire. C (a chat, ACS message, SMS or notification) holds the BU1 matter (its primary) and the BU2 project; the
        // re-file makes the project its pair, so C is owned by the project's unit, as an email is.
        Given(holdsTheProject: true, type: type);
        OwnerOf("sprk_communication", CommunicationId).Should().Be(OwnershipDirectory.ChildTeam);

        var result = await FilingPatchAsync(User(holdsTheProject: true));

        Status(result).Should().Be(StatusCodes.Status204NoContent, Body(result));
        _world.CommunicationRow.GetAttributeValue<string>("sprk_regardingrecordid").Should().Be(BuTwoProject.ToString("D"));
        OwnerOf("sprk_communication", CommunicationId).Should().Be(OwnershipDirectory.CustomerChildTeam,
            $"a {type} is owned by its primary record's unit, the one rule for every communication type");
    }

    [Theory]
    [InlineData(CommunicationType.TeamsMessage)]
    [InlineData(CommunicationType.Message)]
    public async Task ANonEmailCommunication_PlainPatchOfThePairAlone_IsOwnedByTheUnitOfItsPair(CommunicationType type)
    {
        // Must fire. The pair alone, through the plain write: the routed owner path runs for every type, not for email only.
        Given(holdsTheProject: true, type: type);

        var result = await FilingPatchAsync(User(holdsTheProject: true), MakeTheProjectPrimaryByThePairAlone());

        Status(result).Should().Be(StatusCodes.Status204NoContent, Body(result));
        OwnerOf("sprk_communication", CommunicationId).Should().Be(OwnershipDirectory.CustomerChildTeam,
            $"a {type}'s pair decides its owner, as an email's does");
    }

    [Theory]
    [InlineData(CommunicationType.TeamsMessage)]
    [InlineData(CommunicationType.Message)]
    public async Task ANonEmailCommunication_ReFiledKeepingItsPair_StaysInThePairsUnit(CommunicationType type)
    {
        // Must not fire. The project is added in BU2 but the pair stays on the BU1 matter: C stays in BU1 (lineage order would
        // give the same answer here; the must-fire tests above are the ones it would not).
        Given(holdsTheProject: false, type: type);

        var result = await FilingPatchAsync(User(holdsTheProject: false), AddTheProjectKeepingThePrimary());

        Status(result).Should().Be(StatusCodes.Status204NoContent, Body(result));
        _world.CommunicationRow.GetAttributeValue<string>("sprk_regardingrecordid").Should().Be(OldMatter.ToString("D"));
        OwnerOf("sprk_communication", CommunicationId).Should().Be(OwnershipDirectory.ChildTeam, "the pair is unchanged");
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // Defect a (uac-r2 2026-12-07): a PLAIN writer's change of the pair goes through the one owner path (ReparentAsync)
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>The pair alone, naming the BU2 project: no lookup moves, so the filing PATCH is no re-file.</summary>
    private static Dictionary<string, object?> MakeTheProjectPrimaryByThePairAlone() => new()
    {
        ["sprk_regardingrecordid"] = BuTwoProject.ToString("D"),
        ["sprk_RegardingRecordType@odata.bind"] = $"/sprk_recordtype_refs({ProjectType:D})",
    };

    [Fact]
    public async Task APlainPatchOfThePairAlone_MakingTheHeldBuTwoProjectPrimary_OwnsTheCommunicationInBuTwo()
    {
        // Must fire (OwnedChildWrite.PlainUpdateAsync). C holds the BU2 project; a body of the pair alone moves no lookup, so the
        // route answers it as no re-file and writes it plainly. Before defect a the plain write decided no owner: C stayed in BU1
        // while its documents moved to BU2 with the pair.
        Given(holdsTheProject: true);
        OwnerOf("sprk_communication", CommunicationId).Should().Be(OwnershipDirectory.ChildTeam);

        var result = await FilingPatchAsync(User(holdsTheProject: true), MakeTheProjectPrimaryByThePairAlone());

        Status(result).Should().Be(StatusCodes.Status204NoContent, Body(result));
        _world.CommunicationRow.GetAttributeValue<string>("sprk_regardingrecordid").Should().Be(BuTwoProject.ToString("D"));
        TheEmailAndItsDocumentsAreOwnedBy(OwnershipDirectory.CustomerChildTeam,
            "the plain write of the pair goes through the one owner path, which the new primary governs");
    }

    [Fact]
    public async Task APlainPatchOfThePairAlone_WhoseRoutedOwnerCannotSettle_Is409_NotThe500()
    {
        // Fix round 1 (finding 5): the pair-only body is no re-file, so the route writes it through PlainUpdateAsync, which routes
        // the pair move through ReparentAsync; an owner that cannot settle against a concurrent writer (RecordOwnerUnsettledException,
        // thrown after the change is written) was outside the route's catch and reached the global 500.
        Given(holdsTheProject: true);
        var unsettled = new RecordOwnershipResolverDouble
        {
            FaultAfterChange = new RecordOwnerUnsettledException("sprk_communication", CommunicationId, "test: unsettled"),
        };
        var mirror = new EmailDocumentFilingMirror(
            unsettled, _world.Restamper, _world.Children, _world.AppOnly.Object, _world.MirrorLog, _world.Indexing.Object);
        var context = CallerContext();
        context.RequestServices = new ServiceCollection().AddSingleton(mirror).BuildServiceProvider();

        var result = await CommunicationEndpoints.RefileCommunicationAsync(
            CommunicationId,
            JsonSerializer.SerializeToElement(MakeTheProjectPrimaryByThePairAlone()),
            User(holdsTheProject: true), _world.Resolver, _world.Restamper, _world.Children,
            new Mock<IGenericEntityService>().AnsweringTheGuardFrom(q => _world.Directory.Answer(q)).Object,
            signalTrigger: null, context, NullLogger<Program>.Instance, CancellationToken.None);

        Status(result).Should().Be(StatusCodes.Status409Conflict, Body(result));
        Body(result).Should().Contain(RecordOwnerUnsettledException.ReasonCode);
        unsettled.Reparents.Should().ContainSingle("the pair move was routed through the owner path");
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // Fix round 1 (finding 6): a confirm that re-sends the pair type C already holds aligns the documents that follow
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>C suggested to the old matter (its pair naming it), its email documents filed to nothing.</summary>
    private void SuggestedWithThePairAndItsDocumentsUnfiled()
    {
        _world.EmailCommunication(
            ("sprk_regardingmatter", MatterRef(OldMatter)),
            ("sprk_regardingrecordid", OldMatter.ToString("D")),
            ("sprk_regardingrecordtype", new EntityReference("sprk_recordtype_ref", MatterType)),
            ("sprk_associationstatus", new OptionSetValue(AssociationStatusCodes.Suggested)));
        _world.EmlArchive();
        _world.Document(Attachment, ("sprk_relatedcommunication", CommunicationRef), EmailAttachmentSource);
    }

    /// <summary>As Dataverse answers: an app-only read of the communication that names its columns holds only those (the row
    /// version too); a read that names none holds every column.</summary>
    private void ReadsOfTheCommunicationHoldOnlyTheColumnsAskedFor() =>
        _world.AppOnly
            .Setup(e => e.RetrieveAsync("sprk_communication", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, string[] columns, CancellationToken _) =>
            {
                var row = _world.Directory.Row(table, id);
                var copy = new Entity(row.LogicalName, row.Id) { RowVersion = row.RowVersion };
                foreach (var (column, value) in row.Attributes)
                {
                    if (columns is null || columns.Length == 0 || column == "versionnumber"
                        || columns.Contains(column, StringComparer.OrdinalIgnoreCase))
                    {
                        copy[column] = value;
                    }
                }

                return Task.FromResult(copy);
            });

    private void TheDocumentsFollowTheConfirmedFiling()
    {
        foreach (var document in new[] { Eml, Attachment })
            Held(_world.Row(document), "sprk_matter").Should().Be(OldMatter, $"{document} follows the confirmed filing");
    }

    [Fact]
    public async Task APlainConfirm_ThatReSendsThePairTypeCAlreadyHolds_AlignsTheDocumentsThatFollow()
    {
        // Before the fix the mirror read C without its pair type, so the unchanged type looked like a pair move: the write was
        // routed through ReparentAsync, which (reading the type) saw no move and ran no session, so nothing was aligned.
        SuggestedWithThePairAndItsDocumentsUnfiled();
        ReadsOfTheCommunicationHoldOnlyTheColumnsAskedFor();
        var payload = new Dictionary<string, object?>
        {
            ["sprk_regardingrecordtype"] = new EntityReference("sprk_recordtype_ref", MatterType),
        };

        var answer = await _world.NewMirror().AroundPlainWriteAsync(
            new RecordReparent
            {
                EntityLogicalName = "sprk_communication",
                RecordId = CommunicationId,
                ParentChanges = new Dictionary<string, EntityReference?>(StringComparer.OrdinalIgnoreCase),
                RegardingPairWritten = RecordReparent.RegardingPairWrittenIn("sprk_communication", payload),
                AssociationStatusSet = AssociationStatusCodes.Resolved,
                SecureExitCaller = _world.Caller(AccessRights.Read | AccessRights.AppendTo),
            },
            current: null,
            _ =>
            {
                _world.Directory.Write("sprk_communication", CommunicationId, new Dictionary<string, object?>
                {
                    ["sprk_associationstatus"] = new OptionSetValue(AssociationStatusCodes.Resolved),
                });
                return Task.FromResult(true);
            },
            CancellationToken.None);

        answer.IsRefused.Should().BeFalse(answer.Reason);
        answer.Reason.Should().Contain("no re-file of its owner", "a type C already holds is no pair move, so no owner is re-decided");
        answer.DocumentFilingUnfinished.Should().BeFalse();
        TheDocumentsFollowTheConfirmedFiling();
    }

    [Fact]
    public async Task AReFileThatOnlyConfirms_ThroughTheOwnerPath_AlignsTheDocumentsThatFollow()
    {
        // The status counts in the resolver's own decision to run the session: a change that moves no lookup and no pair but sets
        // Resolved runs it (before the fix it did not, so a routed confirm aligned nothing).
        SuggestedWithThePairAndItsDocumentsUnfiled();

        var answer = await _world.Resolver.ReparentAsync(
            new RecordReparent
            {
                EntityLogicalName = "sprk_communication",
                RecordId = CommunicationId,
                ParentChanges = new Dictionary<string, EntityReference?>(StringComparer.OrdinalIgnoreCase),
                AssociationStatusSet = AssociationStatusCodes.Resolved,
                WhenUnfiled = UnfiledOwnership.KeepCreator,
                SecureExitCaller = _world.Caller(AccessRights.Read | AccessRights.AppendTo),
            },
            _ =>
            {
                _world.Directory.Write("sprk_communication", CommunicationId, new Dictionary<string, object?>
                {
                    ["sprk_associationstatus"] = new OptionSetValue(AssociationStatusCodes.Resolved),
                });
                return Task.CompletedTask;
            },
            CancellationToken.None);

        answer.IsRefused.Should().BeFalse(answer.Reason);
        answer.DocumentFilingUnfinished.Should().BeFalse();
        TheDocumentsFollowTheConfirmedFiling();
    }

    [Fact]
    public async Task AReFileThatMovesNothingAndSetsNoStatus_RunsNoSession()
    {
        // Must-not-fire (the control of the test above, same state and request without the status): a re-file that moves no lookup,
        // no pair and sets no status runs no session, so C's documents are left where they are.
        SuggestedWithThePairAndItsDocumentsUnfiled();

        var answer = await _world.Resolver.ReparentAsync(
            new RecordReparent
            {
                EntityLogicalName = "sprk_communication",
                RecordId = CommunicationId,
                ParentChanges = new Dictionary<string, EntityReference?>(StringComparer.OrdinalIgnoreCase),
                WhenUnfiled = UnfiledOwnership.KeepCreator,
                SecureExitCaller = _world.Caller(AccessRights.Read | AccessRights.AppendTo),
            },
            _ => Task.CompletedTask,
            CancellationToken.None);

        answer.IsRefused.Should().BeFalse(answer.Reason);
        _world.DocumentWrites.Should().BeEmpty("no session ran, so no document moved");
        _world.MarkerWrites.Should().BeEmpty();
        _world.RightsAsked.Should().BeEmpty();
    }

    /// <summary>A decision that files C to the matter it already holds (its primary), with <paramref name="status"/>.</summary>
    private static AssociationDecision TheHeldMatterAsPrimary(int status) => TheBuTwoProjectAsPrimary() with
    {
        Status = status,
        RegardingWrites = new Dictionary<string, EntityReference>(StringComparer.OrdinalIgnoreCase)
        {
            ["sprk_regardingmatter"] = MatterRef(OldMatter),
        },
        PrimaryRegardingField = "sprk_regardingmatter",
        AutoFiled = status == AssociationStatusCodes.Resolved,
    };

    [Fact]
    public async Task TheInboundEngine_AReFileConfirmingTheMatterCHolds_RunsTheSession_AndAlignsTheDocuments()
    {
        // Task 158 review: the engine's reparent branch (an existing C re-filed by a decision) carries the decision's status. The
        // decision re-names the matter C already holds, so no parent moves; before the fix the request carried no status and the
        // mirror was skipped: C was saved Resolved with its email documents unfiled.
        SuggestedWithThePairAndItsDocumentsUnfiled();

        (await Engine().ApplyToExistingRecordAsync(
            CommunicationId, TheHeldMatterAsPrimary(AssociationStatusCodes.Resolved), OldMatter,
            _world.Caller(AccessRights.Read | AccessRights.AppendTo), CancellationToken.None)).Should().BeTrue();

        _world.CommunicationRow.GetAttributeValue<OptionSetValue>("sprk_associationstatus")?.Value
            .Should().Be(AssociationStatusCodes.Resolved);
        TheDocumentsFollowTheConfirmedFiling();
    }

    [Fact]
    public async Task TheInboundEngine_AReFileThatOnlySuggestsTheMatterCHolds_RunsNoSession()
    {
        // Must-not-fire: the same decision with a Suggested status carries Suggested, which does not confirm C.
        SuggestedWithThePairAndItsDocumentsUnfiled();

        (await Engine().ApplyToExistingRecordAsync(
            CommunicationId, TheHeldMatterAsPrimary(AssociationStatusCodes.Suggested), OldMatter,
            _world.Caller(AccessRights.Read | AccessRights.AppendTo), CancellationToken.None)).Should().BeTrue();

        _world.DocumentWrites.Should().BeEmpty("a suggestion confirms nothing, so no document moves");
        _world.RightsAsked.Should().BeEmpty();
    }

    private IncomingAssociationResolver Engine() => new(
        [], Mock.Of<ICommunicationDataverseService>(), _world.AppOnly.Object,
        new AssociationStatusMapper(
            new AutoFileGate(Mock.Of<IOptionsMonitor<AutoFileOptions>>(m =>
                m.CurrentValue == new AutoFileOptions { Enabled = true, Threshold = 0.85 })),
            NullLogger<AssociationStatusMapper>.Instance),
        CoreAncestorResolverFixtures.Inert(), _world.Resolver, NullLogger<IncomingAssociationResolver>.Instance,
        threadResolver: null, scopes: _world.Scopes);

    /// <summary>A Resolved decision filing C to the BU2 project, as its primary.</summary>
    private static AssociationDecision TheBuTwoProjectAsPrimary() => new()
    {
        Status = AssociationStatusCodes.Resolved,
        RegardingWrites = new Dictionary<string, EntityReference>(StringComparer.OrdinalIgnoreCase)
        {
            ["sprk_regardingproject"] = ProjectRef(BuTwoProject),
        },
        PrimaryRegardingField = "sprk_regardingproject",
        AutoFiled = true,
        Provenance = new AssociationProvenance
        {
            Direction = "Incoming",
            Decision = new AssociationDecisionTrace
            {
                Status = AssociationStatusCodes.Name(AssociationStatusCodes.Resolved),
                AutoFiled = false,
                KillSwitchEnabled = false,
                AutoFileThreshold = 0.85,
                TopDeterministicConfidence = 1,
                TopConfidence = 1,
                AiInvolved = false,
                Reason = "test",
            },
            RungsFired = ["ExplicitReference"],
            Candidates = [],
            Signals = [],
        },
    };

    /// <summary>The inbound processor over the REAL association engine, resolver and mirror (as
    /// <c>BudgetInquiryEmailFilingTests.Processor</c> composes it; only Dataverse is doubled).</summary>
    private IncomingCommunicationProcessor Processor(CapturingLogger<IncomingCommunicationProcessor> log) => new(
        graphClientFactory: null!, communicationService: Mock.Of<ICommunicationDataverseService>(),
        genericEntityService: _world.AppOnly.Object, accountService: null!, associationResolver: Engine(),
        messageNormalizer: new GraphMessageNormalizer(), emlConverter: null!, scopeFactory: null!, jobSubmissionService: null!,
        notificationService: null!, enrichmentService: null!, options: Options.Create(new CommunicationOptions()),
        textExtractor: null!, attachmentMatchOptions: Options.Create(new AttachmentMatchOptions { Enabled = false }),
        configuration: new ConfigurationBuilder().Build(), ownership: _world.Resolver, logger: log, threadResolver: null);

    /// <summary>A new inbound email as created when it keeps its creator (owned in BU1, filed to nothing, no status yet), with
    /// its .eml and an attachment filed to nothing.</summary>
    private void ANewEmailThatKeptItsCreator()
    {
        _world.EmailCommunication();
        _world.Directory.Write("sprk_communication", CommunicationId, new Dictionary<string, object?>
        {
            ["sprk_regardingmatter"] = null,
            ["sprk_associationstatus"] = null,
        });
        _world.EmlArchive();
        _world.Document(Attachment, ("sprk_relatedcommunication", CommunicationRef), EmailAttachmentSource);
    }

    private static NormalizedMessage AnInboundEmail() => new()
    {
        Direction = CommunicationDirection.Incoming,
        From = "counsel@firm.example",
        To = ["user@contoso.com"],
        Subject = "Project Beta",
        BodyText = "Filed by its tracking token.",
    };

    private Task FileTheNewEmailAsync(CapturingLogger<IncomingCommunicationProcessor> log) =>
        Processor(log).FileAndThreadNewRecordAsync(
            CommunicationId, AnInboundEmail(), "graph-158", TheBuTwoProjectAsPrimary(), filingFields: null, inquiryReply: false,
            CancellationToken.None);

    [Fact]
    public async Task TheInboundCreatePath_FilingANewEmailThatKeptItsCreator_OwnsItInItsPrimarysUnit()
    {
        // The REAL create path (IncomingCommunicationProcessor.FileAndThreadNewRecordAsync, step 4.5 for an email that kept its
        // creator): the decision writes the pair onto an empty row, so the change is a pair move, routed through ReparentAsync.
        // C ends Resolved and owned by its primary's (the BU2 project's) unit.
        //
        // Its documents filed to nothing (an archive linked to C before step 4.5) do NOT follow here: the inbound engine is a
        // writer with no person, and with no person only documents filed to exactly C's records before the write, or listed in
        // its marker, move (uac-r2 gate F-2/F-3; never an empty set). C was filed to nothing, so none is vouched: they are left
        // where they are and reported; the backfill (owner ruling 2, fill empty only) is what fills them.
        ANewEmailThatKeptItsCreator();
        OwnerOf("sprk_communication", CommunicationId).Should().Be(OwnershipDirectory.ChildTeam);
        var log = new CapturingLogger<IncomingCommunicationProcessor>();

        await FileTheNewEmailAsync(log);

        log.Entries.Should().NotContain(e => e.Level >= LogLevel.Warning, "the filing step succeeded");
        var row = _world.CommunicationRow;
        row.GetAttributeValue<string>("sprk_regardingrecordid").Should().Be(BuTwoProject.ToString("D"));
        Held(row, "sprk_regardingproject").Should().Be(BuTwoProject);
        row.GetAttributeValue<OptionSetValue>("sprk_associationstatus")?.Value.Should().Be(AssociationStatusCodes.Resolved);
        OwnerOf("sprk_communication", CommunicationId).Should().Be(OwnershipDirectory.CustomerChildTeam,
            "a new email is owned by its primary record's unit");
        foreach (var document in new[] { Eml, Attachment })
        {
            Held(_world.Row(document), "sprk_project").Should().BeNull($"{document} was vouched by no one, so it is left");
            OwnerOf("sprk_document", document).Should().Be(OwnershipDirectory.ChildTeam);
        }
        _world.MirrorLog.Entries.Should().Contain(e => e.Message.Contains("were left where they are"),
            "the documents left behind are reported");
    }

    [Fact]
    public async Task TheInboundCreatePath_WhoseRoutedOwnerMoveFails_LogsAnError_WithTheCommunicationIdOnly()
    {
        // The same create path; the routed pair move's owner write fails. The filing step stays non-fatal (the email exists),
        // but a new email left with a refused or failed owner move is logged at Error, naming the communication by id only.
        ANewEmailThatKeptItsCreator();
        _world.Directory.AssignmentFault = new InvalidOperationException("Test: missing prvAssignsprk_communication");
        var log = new CapturingLogger<IncomingCommunicationProcessor>();

        await FileTheNewEmailAsync(log);

        var entry = log.Entries.Should().ContainSingle(e => e.Level >= LogLevel.Warning).Subject;
        entry.Level.Should().Be(LogLevel.Error);
        entry.Field("CommunicationId").Should().Be(CommunicationId);
        entry.Fields.Keys.Where(k => k != "{OriginalFormat}").Should().BeEquivalentTo(["CommunicationId"], "ids only: the communication's");
        OwnerOf("sprk_communication", CommunicationId).Should().Be(OwnershipDirectory.ChildTeam, "the owner write failed");
    }

    /// <summary>A plain write of C's pair alone, naming <paramref name="pairId"/>, through the mirror's
    /// plain-writer entry every plain writer runs (no person: an app-context writer).</summary>
    private Task<RecordOwnerResolution> PlainPairWriteAsync(Guid pairId, Func<bool> write)
    {
        var payload = new Dictionary<string, object?>
        {
            ["sprk_regardingrecordid"] = pairId.ToString("D"),
            ["sprk_regardingrecordtype"] = new EntityReference("sprk_recordtype_ref", Guid.NewGuid()),
        };
        return _world.NewMirror().AroundPlainWriteAsync(
            new RecordReparent
            {
                EntityLogicalName = "sprk_communication",
                RecordId = CommunicationId,
                ParentChanges = new Dictionary<string, EntityReference?>(StringComparer.OrdinalIgnoreCase),
                RegardingPairWritten = RecordReparent.RegardingPairWrittenIn("sprk_communication", payload),
            },
            current: null,
            _ => Task.FromResult(write()),
            CancellationToken.None);
    }

    [Fact]
    public async Task APlainPairChange_ThatKeepsTheFirstParent_LeavesTheOwnerUnchanged()
    {
        // Must not fire. C holds the BU1 matter (its primary) and the BU2 project; the pair moves to a person, which is no
        // ownership parent, so the lineage order stands and the matter is still the first parent: the owner stays in BU1.
        Given(holdsTheProject: true);
        var person = Guid.Parse("15415415-0000-4000-8000-000000000904");

        var answer = await PlainPairWriteAsync(person, () =>
        {
            _world.Directory.Write("sprk_communication", CommunicationId, new Dictionary<string, object?>
            {
                ["sprk_regardingrecordid"] = person.ToString("D"),
            });
            return true;
        });

        answer.IsRefused.Should().BeFalse(answer.Reason);
        _world.CommunicationRow.GetAttributeValue<string>("sprk_regardingrecordid").Should().Be(person.ToString("D"));
        OwnerOf("sprk_communication", CommunicationId).Should().Be(OwnershipDirectory.ChildTeam,
            "the first parent (the matter) is unchanged, so is the owner");
    }

    [Fact]
    public async Task APlainPairChange_WhoseWriteIsRefused_WritesNothing_AndDecidesNoOwner()
    {
        // Must not fire: the plain writer's own change was refused (its write answers false), so nothing was written. The routed
        // re-file treats it as a caller's change not written: no owner is decided and the writer gets the plain answer.
        Given(holdsTheProject: true);
        var communication = _world.Directory.Version("sprk_communication", CommunicationId);

        var answer = await PlainPairWriteAsync(BuTwoProject, () => false);

        answer.IsRefused.Should().BeFalse();
        _world.Directory.Version("sprk_communication", CommunicationId).Should().Be(communication, "nothing is written to C");
        OwnerOf("sprk_communication", CommunicationId).Should().Be(OwnershipDirectory.ChildTeam);
        _world.MarkerWrites.Should().BeEmpty();
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // Defect b (uac-r2 2026-12-07): a failed owner write puts the regarding pair back with the lookups
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task AReFileMakingTheBuTwoProjectPrimary_WhoseOwnerWriteFails_PutsThePairBackWithTheLookup()
    {
        // Must fire. The re-file adds the BU2 project as C's primary (its lookup and the pair, with the pair's display columns);
        // the owner write to the BU2 team fails, so the change is put back. Before defect b only the lookup was put back: C was
        // left with the project as its primary (the pair) and filed under the matter alone, owned in BU1.
        Given(holdsTheProject: false);
        _world.Directory.Write("sprk_communication", CommunicationId, new Dictionary<string, object?>
        {
            ["sprk_regardingrecordname"] = "Matter One",
            ["sprk_regardingrecordurl"] = "/main.aspx?etn=sprk_matter&id=" + OldMatter.ToString("D"),
        });
        var failure = new InvalidOperationException("Test: missing prvAssignsprk_communication");
        _world.Directory.AssignmentFault = failure;
        var change = new Dictionary<string, object?>
        {
            ["sprk_regardingproject"] = ProjectRef(BuTwoProject),
            ["sprk_regardingrecordid"] = BuTwoProject.ToString("D"),
            ["sprk_regardingrecordtype"] = new EntityReference("sprk_recordtype_ref", ProjectType),
            ["sprk_regardingrecordname"] = "Project Beta",
            ["sprk_regardingrecordurl"] = "/main.aspx?etn=sprk_project&id=" + BuTwoProject.ToString("D"),
        };

        var act = () => _world.Resolver.ReparentAsync(
            new RecordReparent
            {
                EntityLogicalName = "sprk_communication",
                RecordId = CommunicationId,
                ParentChanges = new Dictionary<string, EntityReference?>(StringComparer.OrdinalIgnoreCase)
                {
                    ["sprk_regardingproject"] = ProjectRef(BuTwoProject),
                },
                RegardingPairWritten = RecordReparent.RegardingPairWrittenIn("sprk_communication", change),
                WhenUnfiled = UnfiledOwnership.KeepCreator,
                SecureExitCaller = _world.Caller(AccessRights.Read | AccessRights.AppendTo),
            },
            _ =>
            {
                _world.Directory.Write("sprk_communication", CommunicationId, change);
                return Task.CompletedTask;
            },
            CancellationToken.None);

        (await act.Should().ThrowAsync<InvalidOperationException>()).Which.Should().BeSameAs(failure);
        var row = _world.CommunicationRow;
        Held(row, "sprk_regardingproject").Should().BeNull("the lookup the change set is put back");
        row.GetAttributeValue<string>("sprk_regardingrecordid").Should().Be(OldMatter.ToString("D"), "the pair is put back too");
        Held(row, "sprk_regardingrecordtype").Should().Be(MatterType);
        row.GetAttributeValue<string>("sprk_regardingrecordname").Should().Be("Matter One");
        row.GetAttributeValue<string>("sprk_regardingrecordurl").Should().Be("/main.aspx?etn=sprk_matter&id=" + OldMatter.ToString("D"));
        OwnerOf("sprk_communication", CommunicationId).Should().Be(OwnershipDirectory.ChildTeam, "the owner write failed");
    }
}
