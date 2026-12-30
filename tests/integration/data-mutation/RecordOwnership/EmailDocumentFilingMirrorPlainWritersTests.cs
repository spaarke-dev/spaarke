// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/RecordOwnership/**`
//   - Justification: spaarkeai-word-add-in-r1 task 158 (owner 2026-12-06, option A) — the writers that change a communication's
//     filing WITHOUT RecordOwnershipResolver.ReparentAsync (the association engine's plain write, the child-records PATCH that is
//     no re-file, the Office save's confirm, the inquiry disposition's confirm) run the email-document mirror's session around
//     their own write (EmailDocumentFilingMirror.AroundPlainWriteAsync), under uac-r2's binding conditions a–e.
//
// The REAL writers, the REAL resolver and the REAL mirror run over EmailFilingMirrorWorld (Dataverse, the index queue and the
// caller's rights are the only doubles, ADR-038 §4).

using System.Security.Claims;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Models.Office;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Office;
using Sprk.Bff.Api.Services.Signals.Actions;
using Sprk.Bff.Api.Tests.DataMutation.Communication;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using static Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership.EmailFilingMirrorWorld;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

public sealed class EmailDocumentFilingMirrorPlainWritersTests
{
    private static readonly Guid Organization = Guid.Parse("15415415-0000-4000-8000-000000000501");

    /// <summary>An email document of C filed to a record C was never filed to (filed on its own).</summary>
    private static readonly Guid OwnDocument = Guid.Parse("15415415-0000-4000-8000-000000000502");

    private static readonly Guid MatterType = Guid.Parse("15415415-0000-4000-8000-000000000503");
    private static readonly Guid Inquiry = Guid.Parse("15415415-0000-4000-8000-000000000504");

    private static EntityReference CommunicationRef => new("sprk_communication", CommunicationId);

    private static EntityReference OrganizationRef => new("sprk_organization", Organization);

    private readonly EmailFilingMirrorWorld _world = new();

    public EmailDocumentFilingMirrorPlainWritersTests()
    {
        _world.Directory.WithRecord("sprk_organization", Organization, OwnershipDirectory.ChildBu);

        // The private-message write guard's read (fm task 056) answered from the world: C is an ordinary message.
        _world.AppOnly.AnsweringTheGuardFrom(q => _world.Directory.Answer(q));
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // THE shared expectation: what 154's mirror writes after a parent move is what each plain writer leaves
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// The one expectation every case here asserts: <paramref name="document"/> holds C's filing as THE shared mapping gives it
    /// (<see cref="EmailDocumentFilingMirror.TargetsOf"/> of C as stored now, over <c>EmailDocumentFilingMap</c>), column by column.
    /// </summary>
    private void ShouldHoldTheCommunicationsFiling(Guid document)
    {
        var targets = EmailDocumentFilingMirror.TargetsOf(_world.CommunicationRow);
        targets.Should().NotBeNull("C's filing is confirmed");
        foreach (var (column, target) in targets!)
            Held(_world.Row(document), column).Should().Be(target?.Id, $"{column} of {document} holds C's filing");
    }

    /// <summary>Every attempt to write <paramref name="documents"/> meets another writer's change first: they are never filed.</summary>
    private void CannotBeFiled(params Guid[] documents) =>
        _world.BeforeDocumentWrite = id =>
        {
            if (documents.Contains(id))
            {
                _world.Directory.Write(
                    "sprk_document", id, new Dictionary<string, object?> { ["sprk_documentdescription"] = Guid.NewGuid().ToString() });
            }
        };

    private EmailDocumentFilingPendingMarker.ParsedMarker StoredMarker() =>
        EmailDocumentFilingPendingMarker.Parse(_world.CommunicationRow.GetAttributeValue<string>(Marker));

    private void OwnDocumentFiledElsewhere() =>
        _world.Document(OwnDocument, EmailAttachmentSource, ("sprk_relatedcommunication", CommunicationRef), ("sprk_project", ProjectRef(OtherProject)));

    private void OwnDocumentIsUntouched(long version)
    {
        _world.Directory.Version("sprk_document", OwnDocument).Should().Be(version, "no write of any kind reaches it");
        _world.DocumentWrites.Should().NotContain(w => w.Id == OwnDocument);
        Held(_world.Row(OwnDocument), "sprk_project").Should().Be(OtherProject);
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // Writer 1: the association engine's plain write (no person)
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    private IncomingAssociationResolver Engine() => new(
        [], Mock.Of<ICommunicationDataverseService>(), _world.AppOnly.Object,
        new AssociationStatusMapper(
            new AutoFileGate(Mock.Of<IOptionsMonitor<AutoFileOptions>>(m =>
                m.CurrentValue == new AutoFileOptions { Enabled = true, Threshold = 0.85 })),
            NullLogger<AssociationStatusMapper>.Instance),
        CoreAncestorResolverFixtures.Inert(), _world.Resolver, NullLogger<IncomingAssociationResolver>.Instance,
        threadResolver: null, scopes: _world.Scopes);

    private static AssociationDecision Decision(int status, params (string Field, EntityReference Target)[] writes) => new()
    {
        Status = status,
        RegardingWrites = writes.ToDictionary(w => w.Field, w => w.Target, StringComparer.OrdinalIgnoreCase),
        AutoFiled = status == AssociationStatusCodes.Resolved,
        Provenance = new AssociationProvenance
        {
            Direction = "Incoming",
            Decision = new AssociationDecisionTrace
            {
                Status = AssociationStatusCodes.Name(status),
                AutoFiled = false,
                KillSwitchEnabled = false,
                AutoFileThreshold = 0.85,
                TopDeterministicConfidence = 1,
                TopConfidence = 1,
                AiInvolved = false,
                Reason = "test",
            },
            RungsFired = ["ExplicitReference"],
            Candidates = writes.Select(w => new CandidateTrace
            {
                Field = w.Field,
                TargetEntity = w.Target.LogicalName,
                TargetId = w.Target.Id.ToString("D"),
                ReinforcedConfidence = 1,
                DeterministicConfidence = 1,
                Written = true,
                Conflict = false,
                Contributors = [],
            }).ToList(),
            Signals = [],
        },
    };

    private static AssociationDecision OrganizationAlone() =>
        Decision(AssociationStatusCodes.Resolved, ("sprk_regardingorganization", OrganizationRef));

    [Fact]
    public async Task TheEnginesPlainWrite_OfAnOrganizationAlone_RefilesEachFollowingDocument_ToWhatAParentMoveLeaves()
    {
        _world.StandardDocuments();
        var handLinked = _world.Directory.Version("sprk_document", HandLinked);

        await Engine().ApplyToNewRecordAsync(CommunicationId, OrganizationAlone(), CancellationToken.None);

        Held(_world.CommunicationRow, "sprk_regardingorganization").Should().Be(Organization);
        foreach (var document in EmailDocuments)
        {
            ShouldHoldTheCommunicationsFiling(document);
            Held(_world.Row(document), "sprk_relatedorganization").Should().Be(Organization);
            Held(_world.Row(document), "sprk_matter").Should().Be(OldMatter);
        }

        _world.Directory.Version("sprk_document", HandLinked).Should().Be(handLinked, "a hand-linked document is not the email's");
        _world.MarkerWrites.Should().BeEmpty("uac-r2 condition b, must not fire: a finished alignment marks nothing");

        // The same expectation after 154's own parent move (a re-file through ReparentAsync): one mapping for both writers.
        var moved = await _world.RefileAsync(MoveTo(NewMatter));
        moved.DocumentFilingUnfinished.Should().BeFalse();
        foreach (var document in EmailDocuments)
        {
            ShouldHoldTheCommunicationsFiling(document);
            Held(_world.Row(document), "sprk_matter").Should().Be(NewMatter);
        }
    }

    [Fact]
    public async Task TheEnginesPlainWrite_WhenTheAlignmentIsUnfinished_StillWritesTheCommunication_AndMarksIt()
    {
        // Uac-r2 condition b (must fire): with no person, an unfinished alignment is never fatal — the email's own write lands, and
        // the mirror leaves its marker naming the document it could not move.
        _world.StandardDocuments();
        CannotBeFiled(Attachment);

        var apply = () => Engine().ApplyToNewRecordAsync(CommunicationId, OrganizationAlone(), CancellationToken.None);

        await apply.Should().NotThrowAsync();
        Held(_world.CommunicationRow, "sprk_regardingorganization").Should().Be(Organization, "the email's own write landed");
        _world.CommunicationRow.GetAttributeValue<OptionSetValue>("sprk_associationstatus").Value
            .Should().Be(AssociationStatusCodes.Resolved);
        StoredMarker().State.Should().Be(EmailDocumentFilingPendingMarker.MarkerState.Valid);
        StoredMarker().Pending.Should().Equal(Attachment);
        ShouldHoldTheCommunicationsFiling(Eml);
    }

    [Fact]
    public async Task TheEnginesPlainWrite_NeverWritesADocumentFiledOnItsOwn()
    {
        _world.StandardDocuments();
        OwnDocumentFiledElsewhere();
        var version = _world.Directory.Version("sprk_document", OwnDocument);

        await Engine().ApplyToNewRecordAsync(CommunicationId, OrganizationAlone(), CancellationToken.None);

        OwnDocumentIsUntouched(version);
        ShouldHoldTheCommunicationsFiling(Eml);
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // Writer 2: the child-records PATCH that is no re-file (a person)
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    private SecureChildOwnershipAiToolTests.ScriptedUserClient User()
    {
        var user = new SecureChildOwnershipAiToolTests.ScriptedUserClient(OwnershipDirectory.CallerUserId);
        user.OnPatch = _world.Directory.ApplyPatch;
        return user;
    }

    private Task<IResult> FilingPatchAsync(SecureChildOwnershipAiToolTests.ScriptedUserClient user, Dictionary<string, object?> payload) =>
        CommunicationEndpoints.RefileCommunicationAsync(
            CommunicationId, JsonSerializer.SerializeToElement(payload), user, _world.Resolver, _world.Restamper, _world.Children,
            new Mock<IGenericEntityService>().AnsweringTheGuardFrom(q => _world.Directory.Answer(q)).Object,
            signalTrigger: null, CallerContext(), NullLogger<Program>.Instance, CancellationToken.None);

    private HttpContext CallerContext()
    {
        var mirror = _world.NewMirror();
        return new DefaultHttpContext
        {
            RequestServices = new ServiceCollection().AddSingleton(mirror).BuildServiceProvider(),
            User = new ClaimsPrincipal(new ClaimsIdentity(new[]
            {
                new Claim("oid", OwnershipDirectory.CallerOid.ToString()),
                new Claim("http://schemas.microsoft.com/identity/claims/objectidentifier", OwnershipDirectory.CallerOid.ToString()),
            }, "test")),
        };
    }

    private static Dictionary<string, object?> LinkOrganization() =>
        new() { ["sprk_RegardingOrganization@odata.bind"] = $"/sprk_organizations({Organization:D})" };

    private static int? Status(IResult result) => ((IStatusCodeHttpResult)result).StatusCode;

    private static string Body(IResult result) =>
        result is ProblemHttpResult problem ? JsonSerializer.Serialize(problem.ProblemDetails) : string.Empty;

    [Fact]
    public async Task TheFilingPatch_OfAnOrganizationAlone_RefilesEachFollowingDocument_AndNeverOneFiledOnItsOwn()
    {
        _world.StandardDocuments();
        OwnDocumentFiledElsewhere();
        var own = _world.Directory.Version("sprk_document", OwnDocument);
        var user = User();

        var result = await FilingPatchAsync(user, LinkOrganization());

        Status(result).Should().Be(StatusCodes.Status204NoContent, Body(result));
        Held(_world.CommunicationRow, "sprk_regardingorganization").Should().Be(Organization);
        foreach (var document in EmailDocuments)
        {
            ShouldHoldTheCommunicationsFiling(document);
            Held(_world.Row(document), "sprk_relatedorganization").Should().Be(Organization);
        }

        OwnDocumentIsUntouched(own);
        _world.MarkerWrites.Should().BeEmpty();
    }

    [Fact]
    public async Task TheFilingPatch_ByAPersonWithoutAppendToOnARecordTheDocumentsWouldName_IsTheFilingPatchsOwnRefusal_AndWritesNothing()
    {
        // Uac-r2 condition c: the same answer the filing PATCH gives a re-file (OwnedChildWrite.RefusalOf, task 154 M5: a record
        // that is not available to file under), and nothing is written — the communication included.
        _world.StandardDocuments();
        var user = User();
        user.NoAppendTo.Add(OldMatter);
        var communicationVersion = _world.Directory.Version("sprk_communication", CommunicationId);

        var result = await FilingPatchAsync(user, LinkOrganization());

        Status(result).Should().Be(StatusCodes.Status404NotFound, Body(result));
        Body(result).Should().NotContain(OldMatter.ToString()).And.NotContain(Organization.ToString());
        user.Patches.Should().BeEmpty("nothing is written, the communication included");
        _world.Directory.Version("sprk_communication", CommunicationId).Should().Be(communicationVersion);
        _world.CommunicationRow.Attributes.ContainsKey("sprk_regardingorganization").Should().BeFalse();
        _world.DocumentWrites.Should().BeEmpty();
    }

    [Fact]
    public async Task TheFilingPatch_WhenTheAlignmentIsUnfinished_IsThe409OfARefile()
    {
        _world.StandardDocuments();
        CannotBeFiled(Attachment);

        var result = await FilingPatchAsync(User(), LinkOrganization());

        Status(result).Should().Be(StatusCodes.Status409Conflict, Body(result));
        var problem = ((ProblemHttpResult)result).ProblemDetails;
        problem.Title.Should().Be(EmailDocumentFilingMirror.UnfinishedTitle);
        problem.Detail.Should().Be(EmailDocumentFilingMirror.UnfinishedMessage);
        problem.Extensions["reasonCode"].Should().Be(EmailDocumentFilingMirror.UnfinishedReasonCode);
        CommunicationEndpoints.IsRefileUnfinished(result).Should().BeTrue();
        Held(_world.CommunicationRow, "sprk_regardingorganization").Should().Be(Organization, "the communication's change stands");
        StoredMarker().Pending.Should().Equal(Attachment);
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // Writer 3: the Office save's confirm of a Suggested filing (a person) — uac-r2 condition d
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>C filed to the old matter alone as a suggestion (its typed lookup, its pair and the pair's type), an .eml and an
    /// attachment filed to nothing (a Suggested filing writes none).</summary>
    private void SuggestedOnTheOldMatter()
    {
        _world.Directory.WithRecord("sprk_recordtype_ref", MatterType, null,
            extra: new Dictionary<string, object> { ["sprk_recordlogicalname"] = "sprk_matter" });
        _world.EmailCommunication(
            ("sprk_regardingmatter", MatterRef(OldMatter)),
            ("sprk_regardingrecordid", OldMatter.ToString("D")),
            ("sprk_regardingrecordtype", new EntityReference("sprk_recordtype_ref", MatterType)),
            ("sprk_associationstatus", new OptionSetValue(AssociationStatusCodes.Suggested)));
        _world.EmlArchive();
        _world.Document(Attachment, EmailAttachmentSource, ("sprk_relatedcommunication", CommunicationRef));
    }

    private Mock<CallerRecordAccessProbe> Probe(AccessRights onTheMatter)
    {
        var probe = new Mock<CallerRecordAccessProbe>(
            new HttpClient(), new ConfigurationBuilder().Build(), NullLogger<CallerRecordAccessProbe>.Instance, null!, null!)
        { CallBase = false };
        probe.Setup(p => p.GetCallerRightsAsync(It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Returns((string? _, string set, Guid id, CancellationToken _) =>
            {
                _world.RightsAsked.Add((set, id));
                return Task.FromResult(set switch
                {
                    "sprk_communications" => AccessRights.Read | AccessRights.Write,
                    "sprk_documents" => AccessRights.Read | AccessRights.Write,
                    _ => onTheMatter,
                });
            });
        return probe;
    }

    private Task<ReconciledFilingResult> ConfirmAsync(AccessRights onTheMatter)
    {
        var filing = new ReconciledEmailFiling(
            Engine(), _world.AppOnly.Object, Probe(onTheMatter).Object, _world.Children, _world.Restamper,
            NullLogger<ReconciledEmailFiling>.Instance, signalTrigger: null, mirror: _world.NewMirror());
        var save = new SaveRequest
        {
            ContentType = SaveContentType.Email,
            TargetEntity = new SaveEntityReference { EntityType = "matter", EntityId = OldMatter },
        };
        var capture = new EmailCaptureOutcome(
            CommunicationId, ReconciledToExisting: true,
            Decision(AssociationStatusCodes.Suggested, ("sprk_regardingmatter", MatterRef(OldMatter))));
        return filing.FileIfUnfiledAsync(save, capture, "caller-token", CancellationToken.None);
    }

    [Fact]
    public async Task APersonsConfirm_OfASuggestedFiling_FilesTheDocumentsFiledToNothing()
    {
        // Condition d (must not fire): the person holds Read and AppendTo on C's matter and Write on each document, so the documents
        // filed to nothing follow C's confirmed filing (∅ ⊆ any prior; SuggestedBefore). Condition e must not fire: a person vouches.
        SuggestedOnTheOldMatter();
        OwnDocumentFiledElsewhere();
        var own = _world.Directory.Version("sprk_document", OwnDocument);

        var result = await ConfirmAsync(AccessRights.Read | AccessRights.AppendTo);

        result.Should().Be(ReconciledFilingResult.Confirmed);
        _world.CommunicationRow.GetAttributeValue<OptionSetValue>("sprk_associationstatus").Value
            .Should().Be(AssociationStatusCodes.Resolved);
        ShouldHoldTheCommunicationsFiling(Eml);
        ShouldHoldTheCommunicationsFiling(Attachment);
        Held(_world.Row(Attachment), "sprk_matter").Should().Be(OldMatter);
        _world.RightsAsked.Should().Contain(("sprk_matters", OldMatter));
        OwnDocumentIsUntouched(own);
    }

    [Fact]
    public async Task APersonsConfirm_WithoutAppendToOnTheRecord_IsRefusedBeforeTheWrite_AndWritesNothing()
    {
        // Condition d (must fire): asked BEFORE the write (the status rides on the request), so a "no" leaves C unconfirmed —
        // answered as this path answers a caller who may not confirm (FiledUnconfirmed to the save) — and moves no document.
        SuggestedOnTheOldMatter();
        var version = _world.Directory.Version("sprk_communication", CommunicationId);

        var result = await ConfirmAsync(AccessRights.Read);

        result.Should().Be(ReconciledFilingResult.ConfirmNotPermitted);
        _world.Directory.Version("sprk_communication", CommunicationId).Should().Be(version, "nothing is written to C");
        _world.CommunicationRow.GetAttributeValue<OptionSetValue>("sprk_associationstatus").Value
            .Should().Be(AssociationStatusCodes.Suggested);
        _world.DocumentWrites.Should().BeEmpty();
        _world.MarkerWrites.Should().BeEmpty();
    }

    [Fact]
    public async Task APersonsConfirm_WithNoDrift_WritesNoDocument_AndAsksNoRightOnTheRecord()
    {
        // The documents already hold what C's confirmed filing gives them: the confirm writes C's status and nothing else, and —
        // nothing to move — asks no right on C's record, so even a person without AppendTo there confirms.
        SuggestedOnTheOldMatter();
        _world.Directory.Write("sprk_document", Eml, new Dictionary<string, object?> { ["sprk_matter"] = MatterRef(OldMatter) });
        _world.Directory.Write("sprk_document", Attachment, new Dictionary<string, object?> { ["sprk_matter"] = MatterRef(OldMatter) });

        var result = await ConfirmAsync(AccessRights.Read);

        result.Should().Be(ReconciledFilingResult.Confirmed);
        _world.DocumentWrites.Should().BeEmpty();
        _world.RightsAsked.Should().NotContain(("sprk_matters", OldMatter));
        _world.MarkerWrites.Should().BeEmpty();
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // Writer 4: the inquiry disposition's confirm (as the caller, fix round 2 K5) — uac-r2 conditions b and d
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>The caller's Dataverse the disposition reads and writes: the reply (Suggested, inbound, filed to the inquiry), the
    /// inquiry, and every PATCH landed on the world's rows. <c>WhoAmI</c> names <paramref name="caller"/> (null: it fails).</summary>
    private sealed class DispositionUser(EmailFilingMirrorWorld world, Guid? caller) : IDataverseUserClient
    {
        public List<string> Patches { get; } = [];

        private static JsonElement J(string json) => JsonDocument.Parse(json).RootElement.Clone();

        public Task<DataverseUserResponse> GetAsync(string p, CancellationToken ct)
        {
            var path = Uri.UnescapeDataString(p);
            if (path.StartsWith("WhoAmI", StringComparison.Ordinal))
            {
                return Task.FromResult(caller is { } id
                    ? DataverseUserResponse.Ok(200, J($"{{\"UserId\":\"{id:D}\",\"BusinessUnitId\":\"{OwnershipDirectory.ChildBu:D}\"}}"))
                    : DataverseUserResponse.Fail(401, "caller_unresolved", "No user context."));
            }

            if (path.StartsWith("sprk_communications(", StringComparison.Ordinal))
            {
                return Task.FromResult(DataverseUserResponse.Ok(200, J(
                    $"{{\"sprk_direction\":100000000,\"_sprk_regardingservicerequest_value\":\"{Inquiry}\",\"sprk_associationstatus\":{AssociationStatusCodes.Suggested}}}")));
            }

            return Task.FromResult(DataverseUserResponse.Ok(200, J(
                "{\"sprk_direction\":100000001,\"sprk_disposition\":null,\"statecode\":0,\"versionnumber\":42}")));
        }

        public Task<DataverseUserResponse> PatchAsync(string p, string j, CancellationToken ct)
        {
            Patches.Add(p);
            if (p.StartsWith("sprk_communications(", StringComparison.Ordinal)
                && JsonDocument.Parse(j).RootElement.TryGetProperty("sprk_associationstatus", out var status))
            {
                world.Directory.Write("sprk_communication", CommunicationId,
                    new Dictionary<string, object?> { ["sprk_associationstatus"] = new OptionSetValue(status.GetInt32()) });
            }

            return Task.FromResult(DataverseUserResponse.Ok(204, null));
        }

        public Task<DataverseUserResponse> PatchAsync(string p, string j, long version, CancellationToken ct) =>
            Task.FromResult(DataverseUserResponse.Ok(204, null));

        public Task<DataverseUserResponse> PostAsync(string a, string j, CancellationToken ct) => throw new InvalidOperationException();

        public Task<DataverseUserResponse> PostAsync(string a, string j, bool p, CancellationToken ct) => throw new InvalidOperationException();

        public Task<DataverseUserResponse> DeleteAsync(string p, CancellationToken ct) => throw new InvalidOperationException();
    }

    /// <summary>The systemuser ids the mirror asked rights for (the person it was given).</summary>
    private readonly List<Guid> _rightsAskedFor = [];

    /// <summary>The share service the disposition builds its person from: <paramref name="onTheMatter"/> on C's records, Write on
    /// every document; each question records the person it names.</summary>
    private Sprk.Bff.Api.Services.Access.IDataverseRecordShareService Shares(AccessRights onTheMatter)
    {
        var shares = new Mock<Sprk.Bff.Api.Services.Access.IDataverseRecordShareService>();
        shares
            .Setup(s => s.GetPrincipalRightsAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Returns((Guid person, string set, Guid id, CancellationToken _) =>
            {
                _rightsAskedFor.Add(person);
                if (set == "sprk_documents")
                {
                    _world.DocumentRightsAsked.Add(id);
                    return Task.FromResult(AccessRights.Read | AccessRights.Write);
                }

                _world.RightsAsked.Add((set, id));
                return Task.FromResult(onTheMatter);
            });
        return shares.Object;
    }

    private Task<InquiryResolutionResult> RecordDispositionAsync(
        AccessRights onTheMatter = AccessRights.Read | AccessRights.AppendTo, bool callerKnown = true) =>
        new InquiryDispositionService(
                new DispositionUser(_world, callerKnown ? OwnershipDirectory.CallerUserId : null), TimeProvider.System,
                NullLogger<InquiryDispositionService>.Instance,
                Sprk.Bff.Api.Tests.Domain.Signals.FilingSignalDoubles.Trigger(true).Object, _world.NewMirror(), Shares(onTheMatter))
            .RecordDispositionAsync(Inquiry, CommunicationId, (int)InquiryDisposition.NoAction, CancellationToken.None);

    [Fact]
    public async Task TheDispositionsConfirm_WithNoPerson_LeavesTheDocumentsFiledToNothing_AndCountsThem()
    {
        // Condition e (must fire): an empty set is never vouched with no person (NoPersonScope.Vouched), so the documents filed to
        // nothing stay where they are, never pending; the confirm itself is written. (Must not fire: a person's confirm moves them,
        // APersonsConfirm_OfASuggestedFiling_FilesTheDocumentsFiledToNothing.)
        SuggestedOnTheOldMatter();
        var mirror = _world.NewMirror();
        var answer = await mirror.AroundPlainWriteAsync(
            new Sprk.Bff.Api.Services.Dataverse.RecordReparent
            {
                EntityLogicalName = "sprk_communication",
                RecordId = CommunicationId,
                ParentChanges = new Dictionary<string, EntityReference?>(),
                AssociationStatusSet = AssociationStatusCodes.Resolved,
            },
            current: null,
            _ =>
            {
                _world.Directory.Write("sprk_communication", CommunicationId,
                    new Dictionary<string, object?> { ["sprk_associationstatus"] = new OptionSetValue(AssociationStatusCodes.Resolved) });
                return Task.FromResult(true);
            },
            CancellationToken.None);

        answer.IsRefused.Should().BeFalse();
        answer.DocumentFilingUnfinished.Should().BeFalse();
        answer.EmailDocumentsNotMovedWithoutPerson.Should().BeEquivalentTo(new[] { Eml, Attachment });
        _world.DocumentWrites.Should().BeEmpty();
        _world.MarkerWrites.Should().BeEmpty("a document no person vouched for is never pending");

        _world.CommunicationRow.GetAttributeValue<OptionSetValue>("sprk_associationstatus").Value
            .Should().Be(AssociationStatusCodes.Resolved);
    }

    [Fact]
    public async Task TheDispositionsConfirm_RunsTheMirrorAsTheCaller_AndFilesTheDocumentsFiledToNothing()
    {
        // Fix round 2, K5 (uac-r2 ruling): the confirm is the caller's own write, so the mirror runs with that person. Condition d:
        // the person holds Read/AppendTo on C's matter and Write on each document, so the documents filed to nothing follow C's
        // confirmed filing. Before the fix the mirror ran with no person: they were left (condition e).
        SuggestedOnTheOldMatter();
        OwnDocumentFiledElsewhere();
        var own = _world.Directory.Version("sprk_document", OwnDocument);

        var result = await RecordDispositionAsync();

        result.Outcome.Should().Be(InquiryResolutionOutcome.Resolved);
        _world.CommunicationRow.GetAttributeValue<OptionSetValue>("sprk_associationstatus").Value
            .Should().Be(AssociationStatusCodes.Resolved);
        ShouldHoldTheCommunicationsFiling(Eml);
        ShouldHoldTheCommunicationsFiling(Attachment);
        _rightsAskedFor.Should().NotBeEmpty().And.OnlyContain(id => id == OwnershipDirectory.CallerUserId,
            "the mirror asks the rights of the person the confirm runs as");
        _world.DocumentRightsAsked.Should().Contain([Eml, Attachment]);
        _world.RightsAsked.Should().Contain(("sprk_matters", OldMatter));
        OwnDocumentIsUntouched(own);
    }

    [Fact]
    public async Task TheDispositionsConfirm_ForACallerWithoutAppendToOnTheRecord_IsNotWritten_AndTheDispositionStands()
    {
        // The person's check refuses (M5: no AppendTo on C's matter): nothing is written to C, the reply stays Suggested, no
        // document moves; the disposition itself is already recorded and stands.
        SuggestedOnTheOldMatter();

        var result = await RecordDispositionAsync(onTheMatter: AccessRights.Read);

        result.Outcome.Should().Be(InquiryResolutionOutcome.Resolved);
        _world.CommunicationRow.GetAttributeValue<OptionSetValue>("sprk_associationstatus").Value
            .Should().Be(AssociationStatusCodes.Suggested);
        _world.DocumentWrites.Should().BeEmpty();
        _world.MarkerWrites.Should().BeEmpty();
    }

    [Fact]
    public async Task TheDispositionsConfirm_ForACallerWhoCannotBeIdentified_IsNotWritten_NeverWithNoPerson()
    {
        // WhoAmI as the caller fails: the confirm is not made for an unnamed caller (never with no person, K5), and the
        // disposition stands.
        SuggestedOnTheOldMatter();

        var result = await RecordDispositionAsync(callerKnown: false);

        result.Outcome.Should().Be(InquiryResolutionOutcome.Resolved);
        _world.CommunicationRow.GetAttributeValue<OptionSetValue>("sprk_associationstatus").Value
            .Should().Be(AssociationStatusCodes.Suggested);
        _world.DocumentWrites.Should().BeEmpty();
        _rightsAskedFor.Should().BeEmpty();
    }

    [Fact]
    public async Task TheDispositionsConfirm_WhenTheAlignmentIsUnfinished_StillResolvesTheInquiryAndConfirmsTheReply()
    {
        // Condition b (must fire): the marker lists the attachment as pending, and it cannot be filed: the alignment is unfinished,
        // and the disposition and the reply's confirm are written as before; the marker stays.
        SuggestedOnTheOldMatter();
        _world.Directory.Write("sprk_communication", CommunicationId, new Dictionary<string, object?>
        {
            [Marker] = EmailDocumentFilingPendingMarker.Serialize(
                new DateTime(2026, 12, 6, 9, 0, 0, DateTimeKind.Utc), [MatterRef(OldMatter)], [Attachment]).Value,
        });
        CannotBeFiled(Attachment);

        var result = await RecordDispositionAsync();

        result.Outcome.Should().Be(InquiryResolutionOutcome.Resolved);
        _world.CommunicationRow.GetAttributeValue<OptionSetValue>("sprk_associationstatus").Value
            .Should().Be(AssociationStatusCodes.Resolved, "the reply's confirm landed");
        StoredMarker().Pending.Should().Contain(Attachment);
        _world.DocumentWrites.Should().Contain(w => w.Id == Attachment && !w.Applied, "the pending document was tried");
    }
}
