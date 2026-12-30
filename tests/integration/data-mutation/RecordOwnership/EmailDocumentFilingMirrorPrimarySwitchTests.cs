// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/RecordOwnership/**`
//   - Justification: spaarkeai-word-add-in-r1 task 158 part 3d — a change of a communication's ADR-024 regarding pair alone
//     (another lookup the communication already holds made its PRIMARY record) moves its email documents' governing direct
//     column: the pair is a filing change for the email-document mirror's session (RecordReparent.RegardingPairWritten), through
//     the filing PATCH's re-file (RecordOwnershipResolver.ReparentAsync) and through a plain writer (OwnedChildWrite.PlainUpdateAsync),
//     and review M5 is asked against the NEW primary before anything is written.
//
// The REAL filing route, the REAL inbound engine, the REAL resolver and the REAL mirror run over EmailFilingMirrorWorld
// (Dataverse, the index queue and the caller's rights are the only doubles, ADR-038 §4).

using System.Security.Claims;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Tests.DataMutation.Communication;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using static Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership.EmailFilingMirrorWorld;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

public sealed class EmailDocumentFilingMirrorPrimarySwitchTests
{
    private static readonly Guid MatterType = Guid.Parse("15415415-0000-4000-8000-000000000701");
    private static readonly Guid ProjectType = Guid.Parse("15415415-0000-4000-8000-000000000702");

    /// <summary>An email document of C filed to a record C was never filed to (filed on its own).</summary>
    private static readonly Guid OwnDocument = Guid.Parse("15415415-0000-4000-8000-000000000703");

    private static EntityReference CommunicationRef => new("sprk_communication", CommunicationId);

    private readonly EmailFilingMirrorWorld _world = new();

    public EmailDocumentFilingMirrorPrimarySwitchTests()
    {
        // The private-message write guard's read (fm task 056) answered from the world: C is an ordinary message.
        _world.AppOnly.AnsweringTheGuardFrom(q => _world.Directory.Answer(q));
        _world.Directory
            .WithRecord("sprk_recordtype_ref", MatterType, null,
                extra: new Dictionary<string, object> { ["sprk_recordlogicalname"] = "sprk_matter" })
            .WithRecord("sprk_recordtype_ref", ProjectType, null,
                extra: new Dictionary<string, object> { ["sprk_recordlogicalname"] = "sprk_project" });

        // C filed to the old matter and the project (confirmed), the old matter its primary (the pair).
        _world.EmailCommunication(
            ("sprk_regardingmatter", MatterRef(OldMatter)),
            ("sprk_regardingproject", ProjectRef(Project)),
            ("sprk_regardingrecordid", OldMatter.ToString("D")),
            ("sprk_regardingrecordtype", new EntityReference("sprk_recordtype_ref", MatterType)));

        // C's email documents, each holding C's filing as the shared mapping gives it: the old matter (the governing record)
        // direct, the project in its related column.
        _world.EmlArchive(("sprk_matter", MatterRef(OldMatter)), ("sprk_relatedproject", ProjectRef(Project)));
        _world.Document(Attachment,
            ("sprk_relatedcommunication", CommunicationRef), EmailAttachmentSource,
            ("sprk_matter", MatterRef(OldMatter)), ("sprk_relatedproject", ProjectRef(Project)));
        _world.Document(SavedAttachment,
            ("sprk_parentdocument", new EntityReference("sprk_document", Eml)),
            ("sprk_matter", MatterRef(OldMatter)), ("sprk_relatedproject", ProjectRef(Project)));
    }

    /// <summary>Every column THE shared mapping gives C's filing as stored now, on <paramref name="document"/>.</summary>
    private void ShouldHoldTheCommunicationsFiling(Guid document)
    {
        var targets = EmailDocumentFilingMirror.TargetsOf(_world.CommunicationRow);
        targets.Should().NotBeNull("C's filing is confirmed");
        foreach (var (column, target) in targets!)
            Held(_world.Row(document), column).Should().Be(target?.Id, $"{column} of {document} holds C's filing");
    }

    /// <summary>The project, C's new primary, governs: direct; the old primary stays in its related column.</summary>
    private void ShouldBeGovernedByTheProject(Guid document)
    {
        Held(_world.Row(document), "sprk_project").Should().Be(Project, $"{document}'s direct column follows the new primary");
        Held(_world.Row(document), "sprk_matter").Should().BeNull($"{document}'s old governing record leaves the direct column");
        Held(_world.Row(document), "sprk_relatedmatter").Should().Be(OldMatter, $"{document} keeps the old primary as a related record");
        Held(_world.Row(document), "sprk_relatedproject").Should().BeNull();
        ShouldHoldTheCommunicationsFiling(document);
    }

    private string? PairHeld() => _world.CommunicationRow.GetAttributeValue<string>("sprk_regardingrecordid");

    private void OwnDocumentFiledElsewhere() =>
        _world.Document(OwnDocument, EmailAttachmentSource, ("sprk_relatedcommunication", CommunicationRef),
            ("sprk_project", ProjectRef(OtherProject)));

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // Through the filing PATCH (a person)
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>The caller's Dataverse: C as they read it (its pair and lookups), the catalog, and each PATCH landed on the world
    /// (its regarding pair included).</summary>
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
            ["_sprk_regardingproject_value"] = Project.ToString("D"),
        };
        user.RowValues[Project] = new() { ["sprk_projectname"] = "Project Alpha" };
        user.OnPatch = (path, body) =>
        {
            _world.Directory.ApplyPatch(path, body);
            // The pair lands too (the world's PATCH lands lookups, links, the status; the pair is a text column).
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

    private Task<IResult> FilingPatchAsync(SecureChildOwnershipAiToolTests.ScriptedUserClient user, Dictionary<string, object?> payload) =>
        CommunicationEndpoints.RefileCommunicationAsync(
            CommunicationId, JsonSerializer.SerializeToElement(payload), user, _world.Resolver, _world.Restamper, _world.Children,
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

    /// <summary>The client's switch (the review panel's "make primary"): the lookup C already holds, re-sent, with the pair.</summary>
    private static Dictionary<string, object?> MakeTheProjectPrimary() => new()
    {
        ["sprk_RegardingProject@odata.bind"] = $"/sprk_projects({Project:D})",
        ["sprk_regardingrecordid"] = Project.ToString("D"),
        ["sprk_RegardingRecordType@odata.bind"] = $"/sprk_recordtype_refs({ProjectType:D})",
    };

    /// <summary>The same switch as the pair alone (no lookup): no re-file, the caller's plain PATCH.</summary>
    private static Dictionary<string, object?> MakeTheProjectPrimaryByThePairAlone() => new()
    {
        ["sprk_regardingrecordid"] = Project.ToString("D"),
        ["sprk_RegardingRecordType@odata.bind"] = $"/sprk_recordtype_refs({ProjectType:D})",
    };

    private static int? Status(IResult result) => ((IStatusCodeHttpResult)result).StatusCode;

    private static string Body(IResult result) =>
        result is ProblemHttpResult problem ? JsonSerializer.Serialize(problem.ProblemDetails) : string.Empty;

    [Fact]
    public async Task TheFilingPatch_SwitchingThePrimary_MovesTheGoverningDirectColumn_AndKeepsTheOldPrimaryRelated()
    {
        // Must fire (gap 1): the re-sent project lookup is a re-bind that moves no parent, so before part 3d no session ran and
        // the documents' direct column stayed on the old matter.
        var result = await FilingPatchAsync(User(), MakeTheProjectPrimary());

        Status(result).Should().Be(StatusCodes.Status204NoContent, Body(result));
        PairHeld().Should().Be(Project.ToString("D"), "the communication's switch landed");
        foreach (var document in EmailDocuments)
            ShouldBeGovernedByTheProject(document);
        _world.MarkerWrites.Should().BeEmpty("a finished alignment marks nothing");
    }

    [Fact]
    public async Task TheFilingPatch_SwitchingThePrimary_LeavesADocumentFiledOnItsOwnUntouched()
    {
        // Must not fire: a document of C filed to a record C was never filed to does not follow C (uac-r2 gate F1).
        OwnDocumentFiledElsewhere();
        var own = _world.Directory.Version("sprk_document", OwnDocument);

        var result = await FilingPatchAsync(User(), MakeTheProjectPrimary());

        Status(result).Should().Be(StatusCodes.Status204NoContent, Body(result));
        ShouldBeGovernedByTheProject(Eml);
        _world.Directory.Version("sprk_document", OwnDocument).Should().Be(own, "no write of any kind reaches it");
        _world.DocumentWrites.Should().NotContain(w => w.Id == OwnDocument);
        Held(_world.Row(OwnDocument), "sprk_project").Should().Be(OtherProject);
        Held(_world.Row(OwnDocument), "sprk_relatedmatter").Should().BeNull();
    }

    [Fact]
    public async Task TheFilingPatch_SwitchingThePrimary_ByAPersonWithoutAppendToOnTheOldPrimary_Is404_AndNothingIsWritten()
    {
        // M5 on a switch (must fire): measured against the NEW governing record, the documents change (the old matter moves to its
        // related column), so the person needs Read and AppendTo on every record they will name — the old matter included, which
        // this PATCH does not name. Before part 3d the switch ran no session and was written (204).
        var user = User();
        user.NoAppendTo.Add(OldMatter);
        var communication = _world.Directory.Version("sprk_communication", CommunicationId);

        var result = await FilingPatchAsync(user, MakeTheProjectPrimary());

        Status(result).Should().Be(StatusCodes.Status404NotFound, Body(result));
        Body(result).Should().NotContain(OldMatter.ToString()).And.NotContain(Project.ToString());
        user.Patches.Should().BeEmpty("nothing is written, the communication included");
        _world.Directory.Version("sprk_communication", CommunicationId).Should().Be(communication);
        PairHeld().Should().Be(OldMatter.ToString("D"));
        _world.DocumentWrites.Should().BeEmpty();
        foreach (var document in EmailDocuments)
            Held(_world.Row(document), "sprk_matter").Should().Be(OldMatter);
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // Through a plain writer: the pair alone, the caller's own PATCH (OwnedChildWrite.PlainUpdateAsync)
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task APlainPatch_OfThePairAlone_MovesTheGoverningDirectColumn_AndNeverADocumentFiledOnItsOwn()
    {
        // Must fire: a body of the pair alone moves no lookup, so it is no re-file; before part 3d the plain PATCH ran no session.
        OwnDocumentFiledElsewhere();
        var own = _world.Directory.Version("sprk_document", OwnDocument);

        var result = await FilingPatchAsync(User(), MakeTheProjectPrimaryByThePairAlone());

        Status(result).Should().Be(StatusCodes.Status204NoContent, Body(result));
        PairHeld().Should().Be(Project.ToString("D"));
        foreach (var document in EmailDocuments)
            ShouldBeGovernedByTheProject(document);
        _world.Directory.Version("sprk_document", OwnDocument).Should().Be(own);
        _world.MarkerWrites.Should().BeEmpty();
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // Through the inbound engine's filing of an existing communication (a person, no AppendTo check of its own)
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    private IncomingAssociationResolver Engine() => new(
        [], Mock.Of<ICommunicationDataverseService>(), _world.AppOnly.Object,
        new AssociationStatusMapper(
            new AutoFileGate(Mock.Of<IOptionsMonitor<AutoFileOptions>>(m =>
                m.CurrentValue == new AutoFileOptions { Enabled = true, Threshold = 0.85 })),
            NullLogger<AssociationStatusMapper>.Instance),
        CoreAncestorResolverFixtures.Inert(), _world.Resolver, NullLogger<IncomingAssociationResolver>.Instance,
        threadResolver: null, scopes: _world.Scopes);

    /// <summary>A decision that files C to the project it already holds, as its primary (Resolved).</summary>
    private static AssociationDecision ProjectAsPrimary() => new()
    {
        Status = AssociationStatusCodes.Resolved,
        RegardingWrites = new Dictionary<string, EntityReference>(StringComparer.OrdinalIgnoreCase)
        {
            ["sprk_regardingproject"] = ProjectRef(Project),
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
            Candidates =
            [
                new CandidateTrace
                {
                    Field = "sprk_regardingproject",
                    TargetEntity = "sprk_project",
                    TargetId = Project.ToString("D"),
                    ReinforcedConfidence = 1,
                    DeterministicConfidence = 1,
                    Written = true,
                    Conflict = false,
                    Contributors = [],
                },
            ],
            Signals = [],
        },
    };

    /// <summary>A person holding Read and AppendTo on every record but <paramref name="noAppendTo"/>, and Write on each document.</summary>
    private SecureRemovalCaller PersonWithoutAppendToOn(Guid noAppendTo) => new(
        _ => Task.FromResult<Guid?>(OwnershipDirectory.CallerUserId),
        (_, _) => Task.FromResult(AccessRights.Read | AccessRights.Write | AccessRights.Append | AccessRights.AppendTo),
        (set, id, _) =>
        {
            if (set == "sprk_documents")
            {
                _world.DocumentRightsAsked.Add(id);
                return Task.FromResult(AccessRights.Read | AccessRights.Write);
            }

            _world.RightsAsked.Add((set, id));
            return Task.FromResult(id == noAppendTo ? AccessRights.Read : AccessRights.Read | AccessRights.AppendTo);
        });

    [Fact]
    public async Task TheEnginesFiling_MakingTheProjectPrimary_ByAPersonWithoutAppendToOnTheNewPrimary_IsRefused_AndNothingIsWritten()
    {
        // M5 on a switch (must fire): asked BEFORE the write against the NEW primary. The decision re-binds the project C holds (no
        // parent moves) and moves the pair; this writer asks no AppendTo of its own, so before part 3d the switch was written and
        // the documents were neither asked about nor moved.
        var communication = _world.Directory.Version("sprk_communication", CommunicationId);

        var apply = () => Engine().ApplyToExistingRecordAsync(
            CommunicationId, ProjectAsPrimary(), Project, PersonWithoutAppendToOn(Project), CancellationToken.None);

        await apply.Should().ThrowAsync<RecordOwnerUnresolvedException>();
        _world.RightsAsked.Should().Contain(("sprk_projects", Project));
        _world.Directory.Version("sprk_communication", CommunicationId).Should().Be(communication, "nothing is written to C");
        PairHeld().Should().Be(OldMatter.ToString("D"));
        _world.DocumentWrites.Should().BeEmpty();
        _world.MarkerWrites.Should().BeEmpty();
    }

    [Fact]
    public async Task TheEnginesFiling_MakingTheProjectPrimary_ByAPersonWithAppendTo_MovesTheGoverningDirectColumn()
    {
        // The control of the case above (must not fire): the same switch by a person who may file under both records is written,
        // and the documents that follow C take the new primary.
        await Engine().ApplyToExistingRecordAsync(
            CommunicationId, ProjectAsPrimary(), Project, PersonWithoutAppendToOn(Guid.Empty), CancellationToken.None);

        PairHeld().Should().Be(Project.ToString("D"));
        foreach (var document in EmailDocuments)
            ShouldBeGovernedByTheProject(document);
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // Must not fire: a change that touches no filing column and no pair (or writes the pair as held) runs no session
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AReparent_ThatMovesNoFilingAndNoPair_RunsNoSession(bool resendsThePairAsHeld)
    {
        // With the documents drifted off C's filing (the project missing), a session would ask the person's rights before the
        // write; none is asked, no document is written and no marker is set — the resolver's outcome is as before part 3d.
        _world.Directory.Write("sprk_document", Eml, new Dictionary<string, object?> { ["sprk_relatedproject"] = null });
        var eml = _world.Directory.Version("sprk_document", Eml);
        var payload = new Dictionary<string, object?> { ["sprk_regardingrecordname"] = null };
        if (resendsThePairAsHeld)
        {
            payload["sprk_regardingrecordid"] = OldMatter.ToString("D").ToUpperInvariant();
            payload["sprk_regardingrecordtype"] = new EntityReference("sprk_recordtype_ref", MatterType);
        }

        var answer = await _world.RefileAsync(
            RefileOf(_world.Caller(AccessRights.Read | AccessRights.AppendTo), ("sprk_regardingrecordname", null)) with
            {
                RegardingPairWritten = RecordReparent.RegardingPairWrittenIn("sprk_communication", payload),
            });

        answer.IsRefused.Should().BeFalse();
        answer.DocumentFilingUnfinished.Should().BeFalse();
        answer.ParentsUnchanged.Should().BeTrue();
        _world.RightsAsked.Should().BeEmpty("no session asked the person anything");
        _world.DocumentRightsAsked.Should().BeEmpty();
        _world.DocumentWrites.Should().BeEmpty();
        _world.MarkerWrites.Should().BeEmpty();
        _world.Directory.Version("sprk_document", Eml).Should().Be(eml);
    }

    [Fact]
    public async Task APlainWrite_ThatWritesNoFilingAndNoPair_RunsNoSession()
    {
        // Must not fire (AroundPlainWriteAsync): a request naming no filing column, no status and no pair runs the write alone —
        // C is not even read.
        var wrote = false;
        var answer = await _world.NewMirror().AroundPlainWriteAsync(
            new RecordReparent
            {
                EntityLogicalName = "sprk_communication",
                RecordId = CommunicationId,
                ParentChanges = new Dictionary<string, EntityReference?>(),
                RegardingPairWritten = RecordReparent.RegardingPairWrittenIn(
                    "sprk_communication", new Dictionary<string, object?> { ["sprk_subject"] = "Renamed" }),
                SecureExitCaller = _world.Caller(AccessRights.Read | AccessRights.AppendTo),
            },
            current: null,
            _ =>
            {
                wrote = true;
                return Task.FromResult(true);
            },
            CancellationToken.None);

        wrote.Should().BeTrue();
        answer.IsRefused.Should().BeFalse();
        _world.AppOnly.Verify(
            e => e.RetrieveAsync("sprk_communication", CommunicationId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()),
            Times.Never, "no session read C");
        _world.RightsAsked.Should().BeEmpty();
        _world.DocumentWrites.Should().BeEmpty();
    }
}
