// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/RecordOwnership/**`
//   - Justification: spaarkeai-word-add-in-r1 task 158 round 4a — uac-r2's create-path conditions 1-7 and their follow-up rulings
//     (Q1 option A, limits 1-6; Q2): THE create-time helper (EmailDocumentFilingMirror.CreateFiling) every email-document create
//     path calls files a Resolved email's document in its create with the REAL resolver's owner for the document and the REAL
//     new-document Access Permission decision; when it cannot decide, the document is created unfiled and an "unfiled at
//     create" entry is put in C's marker, which ONLY the marked retry honours — once.
//
// The REAL resolver, mirror, restamper and reconciler over EmailFilingMirrorWorld (Dataverse, the index queue and the caller's
// rights are the only doubles, ADR-038 §4). A test that needs an undecidable owner uses the resolver double for the create alone.

using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Tests.Auth.Finance;
using Sprk.Bff.Api.Tests.DataMutation.ExternalAccess;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using static Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership.EmailFilingMirrorWorld;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

public sealed class EmailDocumentFilingCreatePathTests
{
    private static readonly Guid NewAttachment = Guid.Parse("15415415-0000-4000-8000-0000000004a1");
    private static readonly Guid OtherAttachment = Guid.Parse("15415415-0000-4000-8000-0000000004a2");

    private static EntityReference CommunicationRef => new("sprk_communication", CommunicationId);

    /// <summary>C filed to <see cref="OldMatter"/> (its primary) and <see cref="Project"/>, Resolved unless <paramref name="status"/>
    /// says otherwise; the records hold a Standard Access Permission. <paramref name="project"/>: C's project instead of
    /// <see cref="Project"/>; <see cref="Guid.Empty"/>: no project (the matter is C's only record).</summary>
    private static EmailFilingMirrorWorld World(int status = AssociationStatusCodes.Resolved, Guid? matter = null, Guid? project = null)
    {
        var world = new EmailFilingMirrorWorld();
        var primary = matter ?? OldMatter;
        var other = project ?? Project;
        var columns = new List<(string Column, object Value)> { ("sprk_regardingmatter", MatterRef(primary)) };
        if (other != Guid.Empty)
            columns.Add(("sprk_regardingproject", ProjectRef(other)));
        columns.Add(("sprk_regardingrecordid", primary.ToString()));
        columns.Add(("sprk_associationstatus", new OptionSetValue(status)));
        world.EmailCommunication(columns.ToArray());
        world.Stamps
            .Add("sprk_matter", OldMatter, ("sprk_accesspermission", new OptionSetValue(Standard)))
            .Add("sprk_matter", NewMatter, ("sprk_accesspermission", new OptionSetValue(Standard)))
            .Add("sprk_matter", SecureMatter, ("sprk_accesspermission", new OptionSetValue(Standard)))
            .Add("sprk_project", Project, ("sprk_accesspermission", new OptionSetValue(Standard)))
            .Add("sprk_project", OtherProject, ("sprk_accesspermission", new OptionSetValue(Standard)))
            .Add("sprk_project", SecureProject, ("sprk_accesspermission", new OptionSetValue(Standard)));
        return world;
    }

    /// <summary>An attachment document as a create path builds it: linked to C, Email Attachment, no filing.</summary>
    private static Entity NewAttachmentRow() => new("sprk_document")
    {
        ["sprk_relatedcommunication"] = CommunicationRef,
        ["sprk_sourcetype"] = new OptionSetValue(EmailDocumentClassifier.SourceTypeEmailAttachment),
        ["sprk_filename"] = "exhibit.pdf",
    };

    /// <summary>The create call: the helper creates through the app-only service the world holds (Q1 limit 1: it takes no create of
    /// its own); the row lands in the world under <paramref name="id"/>, and every create is recorded.</summary>
    private static void CreateIn(EmailFilingMirrorWorld world, Guid id, List<Entity> creates) =>
        world.AppOnly.Setup(e => e.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .Returns<Entity, CancellationToken>((row, _) =>
            {
                creates.Add(row);
                world.Document(id, row.Attributes.Where(a => a.Value is not null && a.Key != "ownerid").Select(a => (a.Key, a.Value!)).ToArray());
                if (row.GetAttributeValue<EntityReference>("ownerid") is { } owner)
                {
                    world.Directory.Update("sprk_document", id, new Dictionary<string, object> { ["ownerid"] = owner });
                    if (owner.LogicalName == "team")
                        world.Shares.Set("sprk_document", id, "owningteam", owner); // one Dataverse: the reconciler reads the same owner
                }
                return Task.FromResult(id);
            });

    /// <summary>The helper with an owner that is never decided (a refusal): condition 5.</summary>
    private static EmailDocumentFilingMirror.CreateFiling UndecidableOwner(EmailFilingMirrorWorld world, ILogger logger) =>
        new(new RecordOwnershipResolverDouble { TeamId = null }, world.Restamper, world.AppOnly.Object, logger);

    private static EmailDocumentFilingPendingMarker.ParsedMarker StoredMarker(EmailFilingMirrorWorld world) =>
        EmailDocumentFilingPendingMarker.Parse(world.CommunicationRow.GetAttributeValue<string>(Marker));

    /// <summary>Creates <paramref name="id"/> unfiled under C through condition 5 (its entry written by the helper alone).</summary>
    private static async Task CreateUnfiledAsync(EmailFilingMirrorWorld world, Guid id)
    {
        CreateIn(world, id, []);
        var result = await UndecidableOwner(world, world.MirrorLog)
            .CreateAsync(NewAttachmentRow(), CommunicationId, null, null, CancellationToken.None);
        result.Outcome.Should().Be(EmailDocumentFilingMirror.CreateFilingOutcome.CreatedUnfiled);
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // Conditions 1-4: a Resolved C's document is created filed exactly like C, in the one create
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task MustFire_AResolvedEmailsDocument_IsCreatedFiledLikeIt_OwnedInItsUnit_InOneCreate()
    {
        var world = World();
        var creates = new List<Entity>();
        CreateIn(world, NewAttachment, creates);

        var result = await world.NewMirror().AtCreate.CreateAsync(NewAttachmentRow(), CommunicationId, null, null, CancellationToken.None);

        result.Outcome.Should().Be(EmailDocumentFilingMirror.CreateFilingOutcome.Filed);
        var created = creates.Should().ContainSingle("one create").Subject;
        Held(created, "sprk_matter").Should().Be(OldMatter, "C's primary, in the direct lookup (option A)");
        Held(created, "sprk_relatedproject").Should().Be(Project, "C's other record, in its related column");
        var expected = await world.Resolver.ResolveOwnerAsync(RecordOwnershipContext.ForChild(world.Row(NewAttachment)), CancellationToken.None);
        expected.IsOwned.Should().BeTrue();
        Held(created, "ownerid").Should().Be(expected.OwningTeamId, "the resolver's answer for the DOCUMENT (Q2)");
        Held(created, "ownerid").Should().Be(Held(world.CommunicationRow, "ownerid"), "so it lands in C's unit");
        created.GetAttributeValue<OptionSetValue>("sprk_accesspermission")?.Value.Should().Be(Standard, "decided in the create");
        world.DocumentWrites.Should().BeEmpty("no write after the create");
        world.MarkerWrites.Should().BeEmpty();
    }

    [Fact]
    public async Task Idempotence_AMirrorPassAndABackfillPass_OverTheCreatedDocument_PlanNothing()
    {
        var world = World();
        CreateIn(world, NewAttachment, []);
        await world.NewMirror().AtCreate.CreateAsync(NewAttachmentRow(), CommunicationId, null, null, CancellationToken.None);
        var version = world.Directory.Version("sprk_document", NewAttachment);

        EmailDocumentFilingMirror.Aligned(world.Row(NewAttachment), EmailDocumentFilingMirror.TargetsOf(world.CommunicationRow)!)
            .Should().BeTrue("the mirror's plan for it is empty");
        var backfill = await world.NewMirror().BackfillAsync(CommunicationId, apply: false, CancellationToken.None);
        (backfill.WouldFill + backfill.WouldReshape + backfill.Filled + backfill.Reshaped).Should().Be(0);
        backfill.LeftEqual.Should().Be(1, "the backfill plans 0 changes: it already holds C's filing");
        var reparent = await world.Resolver.ResolveOwnerAsync(RecordOwnershipContext.ForChild(world.Row(NewAttachment)), CancellationToken.None);
        reparent.OwningTeamId.Should().Be(Held(world.Row(NewAttachment), "ownerid"), "a re-file asks the same question: same owner");
        world.Directory.Version("sprk_document", NewAttachment).Should().Be(version);
        world.DocumentWrites.Should().BeEmpty();
    }

    [Fact]
    public async Task ASecureEmail_ItsDocumentIsCreatedOwnedByTheSecureTeam()
    {
        var world = World(matter: SecureMatter);
        var creates = new List<Entity>();
        CreateIn(world, NewAttachment, creates);

        var result = await world.NewMirror().AtCreate.CreateAsync(NewAttachmentRow(), CommunicationId, null, null, CancellationToken.None);

        result.Outcome.Should().Be(EmailDocumentFilingMirror.CreateFilingOutcome.Filed);
        Held(creates.Single(), "sprk_matter").Should().Be(SecureMatter);
        var expected = await world.Resolver.ResolveOwnerAsync(RecordOwnershipContext.ForChild(world.Row(NewAttachment)), CancellationToken.None);
        expected.IsSecureOwner.Should().BeTrue("secure-if-any: the Secure Record Owners team");
        Held(creates.Single(), "ownerid").Should().Be(expected.OwningTeamId);
    }

    // ── round 5b item 6: a document created filed under a secure C is shared with C's secure record's people at once ──────

    private static readonly Guid UserA = Guid.Parse("15415415-0000-4000-8000-0000000005a1");
    private const int Collaborate = 262167;

    [Fact]
    public async Task ASecureEmail_ItsDocumentCreatedFiled_IsSharedAtOnceWithThePeopleOfTheSecureRecord()
    {
        var world = World(matter: SecureMatter);
        world.ShareTable.Seed("sprk_matter", SecureMatter, DataversePrincipalRef.User(UserA), Collaborate);
        world.Shares.OrdinaryRoot("sprk_project", Project); // C's other record, as the reconciler reads it
        CreateIn(world, NewAttachment, []);

        var result = await world.NewMirror().AtCreate.CreateAsync(NewAttachmentRow(), CommunicationId, null, null, CancellationToken.None);

        result.Outcome.Should().Be(EmailDocumentFilingMirror.CreateFilingOutcome.Filed);
        world.ShareTable.MaskOf("sprk_document", NewAttachment, DataversePrincipalRef.User(UserA))
            .Should().NotBeNull("a person who reaches the secure record through a share sees its new document at once, not at the */2 reconcile");
    }

    [Fact]
    public async Task ASecureEmail_AFailedShareeMirror_IsLoggedWithIdsOnly_AndDoesNotFailTheCreate()
    {
        var world = World(matter: SecureMatter);
        var log = new CapturingLogger<EmailDocumentFilingMirror>();
        var creates = new List<Entity>();
        CreateIn(world, NewAttachment, creates);
        // A synchronizer whose every Dataverse read faults: its mirror answers Failed.
        var faulting = new SecureChildShareSynchronizer(
            new Mock<IGenericEntityService>(MockBehavior.Strict).Object, world.ShareTable, SecureChildShareWorld.NobodyWalled(),
            SecureChildShareWorld.Configuration(), Microsoft.Extensions.Logging.Abstractions.NullLogger<SecureChildShareSynchronizer>.Instance);
        var filing = new EmailDocumentFilingMirror.CreateFiling(world.Resolver, world.Restamper, world.AppOnly.Object, log, faulting);

        var result = await filing.CreateAsync(NewAttachmentRow(), CommunicationId, null, null, CancellationToken.None);

        result.Outcome.Should().Be(EmailDocumentFilingMirror.CreateFilingOutcome.Filed, "the create stands");
        Held(creates.Should().ContainSingle().Subject, "sprk_matter").Should().Be(SecureMatter);
        log.Entries.Should().Contain(e => e.Level == LogLevel.Warning
            && e.Message.Contains(NewAttachment.ToString()) && e.Message.Contains(CommunicationId.ToString()));
        log.Entries.Should().NotContain(e => e.Level >= LogLevel.Error);
        world.MarkerWrites.Should().BeEmpty("it is filed: nothing for the retry");
    }

    [Fact]
    public async Task AHelperComposedWithNoShareeMirror_LogsOneWarningWithIdsOnly_NeverSilent_AndTheCreateStands()
    {
        // Round 5c item 6b: a host that composes no synchronizer (the registration tests pin that both production paths do).
        var world = World(matter: SecureMatter);
        var log = new CapturingLogger<EmailDocumentFilingMirror>();
        var creates = new List<Entity>();
        CreateIn(world, NewAttachment, creates);
        var filing = new EmailDocumentFilingMirror.CreateFiling(world.Resolver, world.Restamper, world.AppOnly.Object, log);

        var result = await filing.CreateAsync(NewAttachmentRow(), CommunicationId, null, null, CancellationToken.None);

        result.Outcome.Should().Be(EmailDocumentFilingMirror.CreateFilingOutcome.Filed, "the create stands");
        creates.Should().ContainSingle();
        var warning = log.Entries.Where(e => e.Level == LogLevel.Warning).Should().ContainSingle().Subject;
        warning.Message.Should().Contain(NewAttachment.ToString()).And.Contain(CommunicationId.ToString())
            .And.NotContain("exhibit.pdf", "ids only");
        log.Entries.Should().NotContain(e => e.Level >= LogLevel.Error);
    }

    [Theory]
    [InlineData(AssociationStatusCodes.Suggested)]
    [InlineData(AssociationStatusCodes.PendingReview)]
    public async Task MustNotFire_AnUnresolvedEmailsDocument_IsCreatedAsToday_AndNothingIsMarked(int status)
    {
        var world = World(status);
        var creates = new List<Entity>();
        CreateIn(world, NewAttachment, creates);

        var result = await world.NewMirror().AtCreate.CreateAsync(NewAttachmentRow(), CommunicationId, null, null, CancellationToken.None);

        result.Outcome.Should().Be(EmailDocumentFilingMirror.CreateFilingOutcome.NotConfirmed);
        creates.Single().Attributes.Keys.Should().BeEquivalentTo(NewAttachmentRow().Attributes.Keys, "nothing is written");
        world.MarkerWrites.Should().BeEmpty();
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // Round 5b item 1 (owner ruling 2026-10-06, outbound archive option A; uac-r2's twins): the copy of a SECURE source is left
    // as built — it keeps the source's secure placement only, and a later re-file of C leaves it there
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    private const AccessRights ReadAndAppendTo = AccessRights.Read | AccessRights.AppendTo;

    /// <summary>An outbound attachment copy of a secure source, as the send builds it: <see cref="NewAttachmentRow"/> plus the
    /// source's secure record link (CommunicationService.SecureCopyOwnershipOf stages it before the create).</summary>
    private static Entity SecureSourceCopyRow(string column, EntityReference secureRecord)
    {
        var row = NewAttachmentRow();
        row[column] = secureRecord;
        return row;
    }

    [Theory]
    [InlineData("sprk_matter", "sprk_matter")] // C's primary is a matter too: the same column
    [InlineData("sprk_project", "sprk_project")] // C's project is in sprk_relatedproject, the copy's in sprk_project: another column
    public async Task MustNotFire_ACopyOfASecureSource_IsLeftAsBuilt_NotFiledLikeC_NotMarked_AndAReFileOfCLeavesItOnItsSecureRecord(
        string column, string table)
    {
        var world = World();
        var log = world.MirrorLog;
        var creates = new List<Entity>();
        CreateIn(world, NewAttachment, creates);
        var secure = new EntityReference(table, table == "sprk_matter" ? SecureMatter : SecureProject);
        var built = SecureSourceCopyRow(column, secure);
        var builtKeys = built.Attributes.Keys.ToList();

        var result = await world.NewMirror().AtCreate.CreateAsync(built, CommunicationId, null, null, CancellationToken.None);

        result.Outcome.Should().Be(EmailDocumentFilingMirror.CreateFilingOutcome.LeftAsBuilt);
        result.ReasonCode.Should().BeNull();
        var created = creates.Should().ContainSingle().Subject;
        created.Attributes.Keys.Should().BeEquivalentTo(builtKeys, "nothing of C's filing, owner or Access Permission is added");
        Held(created, column).Should().Be(secure.Id, "the source's secure record only");
        world.MarkerWrites.Should().BeEmpty("no \"unfiled at create\" entry: it is not undecided");
        world.CommunicationRow.GetAttributeValue<string>(Marker).Should().BeNull();
        log.Entries.Should().NotContain(e => e.Level >= LogLevel.Error, "no false \"created unfiled\" Error");
        log.Entries.Should().Contain(e => e.Level == LogLevel.Information
            && e.Message.Contains(NewAttachment.ToString()) && e.Message.Contains(CommunicationId.ToString()));

        // C is re-filed afterwards: the copy is filed on its own (its secure record is none of C's), so it stays where it is.
        var version = world.Directory.Version("sprk_document", NewAttachment);
        var answer = await world.RefileAsync(MoveTo(NewMatter, world.Caller(ReadAndAppendTo)));

        answer.IsRefused.Should().BeFalse(answer.Reason);
        world.Directory.Version("sprk_document", NewAttachment).Should().Be(version, "the re-file never writes the copy");
        Held(world.Row(NewAttachment), column).Should().Be(secure.Id, "still on its secure record");
        foreach (var other in EmailDocumentFilingMap.OwnedColumns.Where(c => c != column))
            Held(world.Row(NewAttachment), other).Should().BeNull($"{other}: never C's old or new record");
        world.DocumentWrites.Should().NotContain(w => w.Id == NewAttachment);
    }

    [Fact]
    public async Task MustFire_ACopyOfANonSecureSource_IsFiledLikeC_AndFollowsAReFileOfC()
    {
        // The twin: a non-secure source's copy carries no record link of its own (option A: it goes where C's content goes), so
        // it is created filed like C and follows C's next re-file.
        var world = World();
        var creates = new List<Entity>();
        CreateIn(world, NewAttachment, creates);

        var result = await world.NewMirror().AtCreate.CreateAsync(NewAttachmentRow(), CommunicationId, null, null, CancellationToken.None);

        result.Outcome.Should().Be(EmailDocumentFilingMirror.CreateFilingOutcome.Filed);
        Held(creates.Single(), "sprk_matter").Should().Be(OldMatter);
        Held(creates.Single(), "sprk_relatedproject").Should().Be(Project);

        var answer = await world.RefileAsync(MoveTo(NewMatter, world.Caller(ReadAndAppendTo)));

        answer.IsRefused.Should().BeFalse(answer.Reason);
        Held(world.Row(NewAttachment), "sprk_matter").Should().Be(NewMatter, "it follows C");
        Held(world.Row(NewAttachment), "sprk_relatedproject").Should().Be(Project);
    }

    // ── round 5d item 6 (uac-r2, option a): stamped means left as built, whatever C's records are ─────────────────────────

    /// <summary>A caller who holds Full Access (Write and Delete) on every record and Write on every email document (as
    /// EmailDocumentFilingMirrorFloorAndSecureTests): one whom C's gate lets take C off a secure record.</summary>
    private static SecureRemovalCaller FullAccessCaller() => new(
        _ => Task.FromResult<Guid?>(OwnershipDirectory.CallerUserId),
        (_, _) => Task.FromResult(AccessRights.Read | AccessRights.Write | AccessRights.Delete | AccessRights.Append | AccessRights.AppendTo),
        (set, _, _) => Task.FromResult(set == "sprk_documents" ? ReadAndAppendTo | AccessRights.Write : ReadAndAppendTo));

    /// <summary>C filed to <see cref="SecureMatter"/> only, its .eml filed like it, and the copy of a secure source stamped with
    /// that same secure matter and owned by the team the resolver answers for it there (as the send's secure-copy staging
    /// builds it), created through the helper: left as built. Returns the copy's secure owner.</summary>
    private static async Task<Guid?> CopyOfASecureSourceUnderCsOnlySecureRecordAsync(EmailFilingMirrorWorld world)
    {
        world.EmlArchive(("sprk_matter", MatterRef(SecureMatter)));
        CreateIn(world, NewAttachment, []);
        var built = SecureSourceCopyRow("sprk_matter", MatterRef(SecureMatter));
        var secureOwner = await world.Resolver.ResolveOwnerAsync(RecordOwnershipContext.ForChild(built), CancellationToken.None);
        secureOwner.IsSecureOwner.Should().BeTrue("the copy is owned like its secure source");
        built["ownerid"] = new EntityReference("team", secureOwner.OwningTeamId!.Value);

        var result = await world.NewMirror().AtCreate.CreateAsync(built, CommunicationId, null, null, CancellationToken.None);

        result.Outcome.Should().Be(EmailDocumentFilingMirror.CreateFilingOutcome.LeftAsBuilt, "stamped: left as built at create");
        world.MarkerWrites.Should().BeEmpty();
        return secureOwner.OwningTeamId;
    }

    [Fact]
    public async Task Item6_CopiesOfASecureSource_FollowAPersonsReFileOfTheirEmail_AsTheEmlDoes_TheirOwnerDecidedAgain()
    {
        // (1a, uac-r2 2026-12-07, option a) C's only record is the secure matter. Left as built at create, the copy is filed to
        // exactly C's records, so a person's re-file of C that C's gate lets through moves it with the .eml (rule B), and the
        // resolver decides its owner again for the new record: it is not left with the secure team. Pins existing behaviour.
        var world = World(matter: SecureMatter, project: Guid.Empty);
        var secureTeam = await CopyOfASecureSourceUnderCsOnlySecureRecordAsync(world);

        var answer = await world.RefileAsync(MoveTo(NewMatter, FullAccessCaller()));

        answer.IsRefused.Should().BeFalse(answer.Reason);
        Held(world.Row(Eml), "sprk_matter").Should().Be(NewMatter, "the .eml follows C");
        Held(world.Row(NewAttachment), "sprk_matter").Should().Be(NewMatter, "the copy follows C, as the .eml does");
        var expected = await world.Resolver.ResolveOwnerAsync(RecordOwnershipContext.ForChild(world.Row(NewAttachment)), CancellationToken.None);
        expected.IsSecureOwner.Should().BeFalse();
        Held(world.Row(NewAttachment), "ownerid").Should().Be(expected.OwningTeamId, "decided again for the new record");
        Held(world.Row(NewAttachment), "ownerid").Should().NotBe(secureTeam!.Value, "not left with the secure team");
    }

    [Fact]
    public async Task Item6_CopiesOfASecureSource_FollowOnlyAReFileCsGateLetsThrough_ARefusedReFileMovesNeitherItNorTheEml()
    {
        // (1b) The same copy and .eml; the person may not take C off the secure matter (no Full Access, not the creator): C's
        // gate refuses the re-file, and neither document moves. Pins existing behaviour.
        var world = World(matter: SecureMatter, project: Guid.Empty);
        await CopyOfASecureSourceUnderCsOnlySecureRecordAsync(world);
        var copyVersion = world.Directory.Version("sprk_document", NewAttachment);
        var emlVersion = world.Directory.Version("sprk_document", Eml);

        var answer = await world.RefileAsync(MoveTo(NewMatter, world.Caller(ReadAndAppendTo)));

        answer.IsRefused.Should().BeTrue("C's gate keeps C on its secure record");
        world.Directory.Version("sprk_document", NewAttachment).Should().Be(copyVersion);
        world.Directory.Version("sprk_document", Eml).Should().Be(emlVersion);
        Held(world.Row(NewAttachment), "sprk_matter").Should().Be(SecureMatter);
        Held(world.Row(Eml), "sprk_matter").Should().Be(SecureMatter);
        world.DocumentWrites.Should().BeEmpty();
    }

    [Theory]
    [InlineData("secure-primary")] // C = the secure matter (primary) + an ordinary project; the copy holds the secure matter
    [InlineData("secure-other")] // C = an ordinary matter (primary) + the secure project; the copy holds the secure project, direct
    public async Task Item6_ACopyStampedWithCsSecureRecord_BesideAnOrdinaryOne_IsLeftAsBuilt_WithNoEntry_NoError_AndNoRetryLoop(
        string shape)
    {
        // (2) C holds the secure record plus an ordinary one: the copy is left as built (no Undecided, no entry, no Error), and
        // the */2 retry has nothing of it to retry.
        var secureOther = shape == "secure-other";
        var world = secureOther ? World(project: SecureProject) : World(matter: SecureMatter);
        var log = world.MirrorLog;
        var creates = new List<Entity>();
        CreateIn(world, NewAttachment, creates);
        var built = secureOther
            ? SecureSourceCopyRow("sprk_project", ProjectRef(SecureProject))
            : SecureSourceCopyRow("sprk_matter", MatterRef(SecureMatter));
        var builtKeys = built.Attributes.Keys.ToList();

        var result = await world.NewMirror().AtCreate.CreateAsync(built, CommunicationId, null, null, CancellationToken.None);

        result.Outcome.Should().Be(EmailDocumentFilingMirror.CreateFilingOutcome.LeftAsBuilt);
        result.ReasonCode.Should().BeNull("never undecided (no filing_conflict)");
        creates.Should().ContainSingle().Which.Attributes.Keys.Should().BeEquivalentTo(builtKeys, "nothing of C's filing is added");
        world.MarkerWrites.Should().BeEmpty("no \"unfiled at create\" entry");
        world.CommunicationRow.GetAttributeValue<string>(Marker).Should().BeNull();
        log.Entries.Should().NotContain(e => e.Level >= LogLevel.Error, "no \"created unfiled\" Error");

        var version = world.Directory.Version("sprk_document", NewAttachment);
        var outcome = await world.NewMirror().RetryMarkedAsync(CommunicationId, CancellationToken.None);

        outcome.Should().Be(EmailDocumentFilingMirror.MarkerRetryOutcome.Aligned, "nothing is marked: nothing to retry");
        world.Directory.Version("sprk_document", NewAttachment).Should().Be(version);
        log.Entries.Should().NotContain(e => e.Level >= LogLevel.Error);
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // Round 5 item 2: a re-file of C that lands during the create never leaves the new document on C's old filing for good
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>C is moved to <paramref name="matter"/> (its primary) in every world, as a re-file whose own pass missed the
    /// new document would leave it.</summary>
    private static void ReFile(EmailFilingMirrorWorld world, Guid matter)
    {
        world.Directory.Write("sprk_communication", CommunicationId, new Dictionary<string, object?>
        {
            ["sprk_regardingmatter"] = MatterRef(matter),
            ["sprk_regardingrecordid"] = matter.ToString(),
        });
        world.Stamps.Set("sprk_communication", CommunicationId, "sprk_regardingmatter", MatterRef(matter));
        world.Shares.Set("sprk_communication", CommunicationId, "sprk_regardingmatter", MatterRef(matter));
    }

    /// <summary>The double: C is read for the plan as it was, and re-filed to <paramref name="matter"/> just before its SECOND
    /// read (the helper's read right after the create: C's row version and marker with its filing) — a re-file that landed between
    /// the plan and the create.</summary>
    private static void ReFiledDuringTheCreate(EmailFilingMirrorWorld world, Guid matter)
    {
        var fired = false;
        world.AppOnly
            .Setup(e => e.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, string[] columns, CancellationToken _) =>
            {
                if (!fired && table == "sprk_communication" && columns.Contains("versionnumber") && columns.Contains("sprk_regardingrecordid"))
                {
                    fired = true;
                    ReFile(world, matter);
                }

                return Task.FromResult(Copy(world.Directory.Row(table, id)));
            });
    }

    [Fact]
    public async Task MustFire_AReFileOfCDuringTheCreate_MarksTheDocumentPendingWithThePlansFilingAsPrior_AndTheRetryMovesIt()
    {
        var world = World();
        var creates = new List<Entity>();
        CreateIn(world, NewAttachment, creates);
        ReFiledDuringTheCreate(world, NewMatter);

        var result = await world.NewMirror().AtCreate.CreateAsync(NewAttachmentRow(), CommunicationId, null, null, CancellationToken.None);

        result.Outcome.Should().Be(EmailDocumentFilingMirror.CreateFilingOutcome.Filed);
        Held(creates.Single(), "sprk_matter").Should().Be(OldMatter, "created with the plan's filing");
        var marker = StoredMarker(world);
        marker.State.Should().Be(EmailDocumentFilingPendingMarker.MarkerState.Valid);
        marker.Overflow.Should().BeFalse();
        marker.Prior.Select(r => (r.LogicalName, r.Id)).Should().BeEquivalentTo(
            new[] { ("sprk_matter", OldMatter), ("sprk_project", Project) }, "the plan's filing");
        marker.Pending.Should().Equal(NewAttachment);
        marker.Created.Should().BeEmpty("a pending re-file, not an entry");

        var outcome = await world.NewMirror().RetryMarkedAsync(CommunicationId, CancellationToken.None);

        outcome.Should().Be(EmailDocumentFilingMirror.MarkerRetryOutcome.Aligned);
        Held(world.Row(NewAttachment), "sprk_matter").Should().Be(NewMatter, "the next retry moves it to C's new filing");
        Held(world.Row(NewAttachment), "sprk_relatedproject").Should().Be(Project);
        world.CommunicationRow.GetAttributeValue<string>(Marker).Should().BeNull();
    }

    // ── round 6 item 1 (uac-r2): an Undo that lands between the plan and the create ───────────────────────────────────────

    /// <summary>The panel's Undo on C: its filing cleared first, then its status (every reader sees it).</summary>
    private static void Undo(EmailFilingMirrorWorld world)
    {
        world.Directory.Write("sprk_communication", CommunicationId, new Dictionary<string, object?>
        {
            ["sprk_regardingmatter"] = null,
            ["sprk_regardingproject"] = null,
            ["sprk_regardingrecordid"] = null,
            ["sprk_associationstatus"] = null,
        });
        world.Stamps.Set("sprk_communication", CommunicationId, "sprk_regardingmatter", null);
        world.Shares.Set("sprk_communication", CommunicationId, "sprk_regardingmatter", null);
    }

    [Fact]
    public async Task Round6_Item1_AnUndoBetweenThePlanAndTheCreate_UnfilesTheDocument_WithNoPendingEntry_AndItsOwnerKept()
    {
        var world = World();
        var creates = new List<Entity>();
        CreateIn(world, NewAttachment, creates);
        OnTheReadAfterTheCreate(world, () => Undo(world));

        var result = await world.NewMirror().AtCreate.CreateAsync(NewAttachmentRow(), CommunicationId, null, null, CancellationToken.None);

        result.Outcome.Should().Be(EmailDocumentFilingMirror.CreateFilingOutcome.Filed, "C was Resolved for the plan");
        Held(creates.Single(), "sprk_matter").Should().Be(OldMatter, "created with the plan's filing");
        var row = world.Row(NewAttachment);
        Held(row, "sprk_matter").Should().BeNull("Undo's own rule: un-filed, as the Undo's pass would have");
        Held(row, "sprk_relatedproject").Should().BeNull();
        Held(row, "ownerid").Should().Be(Held(creates.Single(), "ownerid"), "no person: the owner is kept (never loosened)");
        world.DocumentWrites.Should().ContainSingle(w => w.Id == NewAttachment, "one conditional per-document write");
        world.MarkerWrites.Should().BeEmpty("no pending entry for it");
        world.CommunicationRow.GetAttributeValue<string>(Marker).Should().BeNull();
        world.MirrorLog.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning && e.Message.Contains("was un-filed")
                && e.Message.Contains(NewAttachment.ToString()) && e.Message.Contains(CommunicationId.ToString()))
            .Which.Message.Should().NotContain("exhibit.pdf", "ids only");
    }

    [Fact]
    public async Task Round6_Item1And3_AnUndoOfCOnARestrictedMatter_DuringTheCreate_HoldsTheDocumentOnTheMatter_ForAPerson()
    {
        // Round 6 item 3 (uac-r2 ruling): an un-file with no person off an effectively Restricted record waits for a person, as a
        // secure exit does. One Dataverse: the matter is Restricted for the create's decision AND for the item 3 check.
        var world = World(project: Guid.Empty);
        world.Stamps.Set("sprk_matter", OldMatter, "sprk_accesspermission", new OptionSetValue(Restricted));
        world.Directory.Update("sprk_matter", OldMatter, new Dictionary<string, object> { ["sprk_accesspermission"] = new OptionSetValue(Restricted) });
        var creates = new List<Entity>();
        CreateIn(world, NewAttachment, creates);
        OnTheReadAfterTheCreate(world, () => Undo(world));

        var result = await world.NewMirror().AtCreate.CreateAsync(NewAttachmentRow(), CommunicationId, null, null, CancellationToken.None);

        result.Outcome.Should().Be(EmailDocumentFilingMirror.CreateFilingOutcome.Filed, "C was Resolved for the plan");
        Held(world.Row(NewAttachment), "sprk_matter").Should().Be(OldMatter, "held: un-filing it off a Restricted matter needs a person");
        Held(world.Row(NewAttachment), "ownerid").Should().Be(Held(creates.Single(), "ownerid"), "owner unchanged");
        world.DocumentWrites.Should().NotContain(w => w.Id == NewAttachment, "nothing written after the create");
        world.MarkerWrites.Should().BeEmpty("no pending entry: an un-confirmed C is never retried");
        world.MirrorLog.Entries.Should().Contain(e => e.Level == LogLevel.Warning && e.Message.Contains("stays on its Restricted record")
            && e.Message.Contains(NewAttachment.ToString()) && e.Message.Contains(CommunicationId.ToString()));
        var coded = world.MirrorLog.Entries
            .Where(e => e.Level == LogLevel.Warning && e.Message.Contains(EmailDocumentFilingMirror.RestrictedExitNeedsPersonReasonCode))
            .ToList();
        coded.Should().Contain(e => e.Message.Contains(NewAttachment.ToString()) && e.Message.Contains(CommunicationId.ToString()),
            "the reason code, found by the ids");
        world.MirrorLog.Entries.Should().NotContain(e => e.Message.Contains("exhibit.pdf"), "ids only");
    }

    [Fact]
    public async Task Round6_Item1_AnUndoOfCOnAStandardMatter_UnfilesTheDocument_ButItKeepsItsOwnRestrictedAccessPermission()
    {
        // Undo condition 2: un-filing never loosens. The matter is Standard (no hold); the document's own stored value is Restricted
        // (raised on it after the create), and the un-file keeps it.
        var world = World(project: Guid.Empty);
        var creates = new List<Entity>();
        CreateIn(world, NewAttachment, creates);
        OnTheReadAfterTheCreate(world, () =>
        {
            world.Stamps.Set("sprk_document", NewAttachment, "sprk_accesspermission", new OptionSetValue(Restricted));
            Undo(world);
        });

        await world.NewMirror().AtCreate.CreateAsync(NewAttachmentRow(), CommunicationId, null, null, CancellationToken.None);

        creates.Single().GetAttributeValue<OptionSetValue>("sprk_accesspermission")?.Value.Should().NotBe(Restricted, "the setup: a Standard matter");
        Held(world.Row(NewAttachment), "sprk_matter").Should().BeNull("un-filed: the matter is not Restricted, so no hold");
        world.StampedAccess("sprk_document", NewAttachment).Should().Be(Restricted, "its stored Access Permission is kept");
        world.Stamps.AccessPermissionWrites.Should().NotContain(w => w.Id == NewAttachment && w.Value != Restricted, "never lowered");
        world.MarkerWrites.Should().BeEmpty();
        world.MirrorLog.Entries.Should().NotContain(e => e.Message.Contains(EmailDocumentFilingMirror.RestrictedExitNeedsPersonReasonCode));
    }

    [Fact]
    public async Task Round6_Item1_AnUndoOfASecureC_DuringTheCreate_LeavesTheDocumentOnItsSecureRecord_FailClosed_WithAWarning_AndNoEntry()
    {
        // No person: the move off a secure record needs F3 rights, so it is held (the document stays protected) and said.
        var world = World(matter: SecureMatter, project: Guid.Empty);
        var creates = new List<Entity>();
        CreateIn(world, NewAttachment, creates);
        OnTheReadAfterTheCreate(world, () => Undo(world));

        var result = await world.NewMirror().AtCreate.CreateAsync(NewAttachmentRow(), CommunicationId, null, null, CancellationToken.None);

        result.Outcome.Should().Be(EmailDocumentFilingMirror.CreateFilingOutcome.Filed);
        Held(world.Row(NewAttachment), "sprk_matter").Should().Be(SecureMatter, "held: un-filing it needs a person");
        Held(world.Row(NewAttachment), "ownerid").Should().Be(Held(creates.Single(), "ownerid"), "still the Secure Record Owners team");
        world.MarkerWrites.Should().BeEmpty("no pending entry: a parked C is never retried");
        world.MirrorLog.Entries.Should().Contain(e => e.Level == LogLevel.Warning && e.Message.Contains("stays on its secure record")
            && e.Message.Contains(NewAttachment.ToString()) && e.Message.Contains(CommunicationId.ToString()));
    }

    [Fact]
    public async Task Round6_Item1_MustNotFire_AReCheckThatStillSeesCResolved_WritesNothingAfterTheCreate()
    {
        var world = World();
        CreateIn(world, NewAttachment, []);
        OnTheReadAfterTheCreate(world, () => { }); // C unchanged: still Resolved, same binding

        var result = await world.NewMirror().AtCreate.CreateAsync(NewAttachmentRow(), CommunicationId, null, null, CancellationToken.None);

        result.Outcome.Should().Be(EmailDocumentFilingMirror.CreateFilingOutcome.Filed);
        Held(world.Row(NewAttachment), "sprk_matter").Should().Be(OldMatter, "filed like C, as today");
        world.DocumentWrites.Should().BeEmpty("never un-filed");
        world.MarkerWrites.Should().BeEmpty();
    }

    [Fact]
    public async Task AReFileOfCDuringTheCreate_OverAMarkerCAlreadyHolds_MergesByTheMarkerSetsRule()
    {
        // C already holds a marker: a re-file pending on OtherProject's old document and an "unfiled at create" entry.
        var world = World();
        var since = new DateTime(2026, 12, 5, 10, 0, 0, DateTimeKind.Utc);
        var entry = new Dictionary<Guid, string> { [OtherAttachment] = EmailDocumentFilingMirror.CreateFiling.BindingOf(world.CommunicationRow) };
        world.Directory.Write("sprk_communication", CommunicationId, new Dictionary<string, object?>
        {
            [Marker] = EmailDocumentFilingPendingMarker.Serialize(since, [ProjectRef(OtherProject)], [Eml], entry).Value,
        });
        CreateIn(world, NewAttachment, []);
        ReFiledDuringTheCreate(world, NewMatter);

        await world.NewMirror().AtCreate.CreateAsync(NewAttachmentRow(), CommunicationId, null, null, CancellationToken.None);

        var marker = StoredMarker(world);
        marker.Since.Should().Be(since, "kept: when it was first set");
        marker.Prior.Select(r => r.Id).Should().BeEquivalentTo(new[] { OtherProject, OldMatter, Project }, "unioned");
        marker.Pending.Should().BeEquivalentTo(new[] { Eml, NewAttachment }, "unioned");
        marker.Created.Should().ContainKey(OtherAttachment, "its entries are kept");
    }

    [Fact]
    public async Task AReFileOfCOntoASecureRecordDuringTheCreate_TheRetryReDecidesTheOwner_TheSecureTeam()
    {
        var world = World();
        var creates = new List<Entity>();
        CreateIn(world, NewAttachment, creates);
        ReFiledDuringTheCreate(world, SecureMatter);

        await world.NewMirror().AtCreate.CreateAsync(NewAttachmentRow(), CommunicationId, null, null, CancellationToken.None);

        Held(creates.Single(), "ownerid").Should().Be(Held(world.CommunicationRow, "ownerid"), "created with the plan's owner");
        StoredMarker(world).Pending.Should().Equal(NewAttachment);

        await world.NewMirror().RetryMarkedAsync(CommunicationId, CancellationToken.None);

        Held(world.Row(NewAttachment), "sprk_matter").Should().Be(SecureMatter);
        var expected = await world.Resolver.ResolveOwnerAsync(RecordOwnershipContext.ForChild(world.Row(NewAttachment)), CancellationToken.None);
        expected.IsSecureOwner.Should().BeTrue("secure-if-any: the Secure Record Owners team");
        Held(world.Row(NewAttachment), "ownerid").Should().Be(expected.OwningTeamId, "re-decided through the resolver, not the old unit kept");
    }

    [Fact]
    public async Task Item5_AReFileOfASecureCOntoAnotherRecordDuringTheCreate_NeverSharesTheDocumentWithTheOldSecureRecordsPeople()
    {
        // Round 5d item 5: C is on the secure matter when the plan is decided and is re-filed onto an ordinary matter during the
        // create. The document is marked pending, and is not shared with the old secure record's sharee by the create (the
        // retry's move re-syncs it). The normal filed create still shares at once:
        // ASecureEmail_ItsDocumentCreatedFiled_IsSharedAtOnceWithThePeopleOfTheSecureRecord.
        var world = World(matter: SecureMatter);
        world.ShareTable.Seed("sprk_matter", SecureMatter, DataversePrincipalRef.User(UserA), Collaborate);
        world.Shares.OrdinaryRoot("sprk_project", Project);
        world.Shares.OrdinaryRoot("sprk_matter", NewMatter);
        CreateIn(world, NewAttachment, []);
        ReFiledDuringTheCreate(world, NewMatter);

        var result = await world.NewMirror().AtCreate.CreateAsync(NewAttachmentRow(), CommunicationId, null, null, CancellationToken.None);

        result.Outcome.Should().Be(EmailDocumentFilingMirror.CreateFilingOutcome.Filed);
        StoredMarker(world).Pending.Should().Equal(NewAttachment);
        world.ShareTable.MaskOf("sprk_document", NewAttachment, DataversePrincipalRef.User(UserA))
            .Should().BeNull("never shared with the people of the secure record C has left");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Round5e_Item3_AReFileOfASecureCDuringTheCreate_OverAnOverflowMarker_StillSharesTheDocumentAtCreate(
        bool markerRecordsTheSecureRecord)
    {
        // Round 5e item 3: C (on the secure matter) already holds an OVERFLOW marker and is re-filed during the create. An overflow
        // marker names no document, so the no-person retry moves nothing on it: the document is not "marked" by it, and its sharee
        // sync runs at the create (as for any filed create) instead of waiting for the reconcile. Both shapes: the marker already
        // records the secure record (left as it is) and it does not (an overflow marker is written again).
        var world = World(matter: SecureMatter);
        world.ShareTable.Seed("sprk_matter", SecureMatter, DataversePrincipalRef.User(UserA), Collaborate);
        world.Shares.OrdinaryRoot("sprk_project", Project);
        world.Shares.OrdinaryRoot("sprk_matter", NewMatter);
        var since = new DateTime(2026, 12, 5, 10, 0, 0, DateTimeKind.Utc);
        EntityReference[] prior = markerRecordsTheSecureRecord ? [MatterRef(SecureMatter), ProjectRef(Project)] : [ProjectRef(OtherProject)];
        world.Directory.Write("sprk_communication", CommunicationId, new Dictionary<string, object?>
        {
            [Marker] = EmailDocumentFilingPendingMarker.Serialize(since, prior, pending: null).Value,
        });
        StoredMarker(world).Overflow.Should().BeTrue("the setup: C holds an overflow marker");
        CreateIn(world, NewAttachment, []);
        ReFiledDuringTheCreate(world, NewMatter);

        var result = await world.NewMirror().AtCreate.CreateAsync(NewAttachmentRow(), CommunicationId, null, null, CancellationToken.None);

        result.Outcome.Should().Be(EmailDocumentFilingMirror.CreateFilingOutcome.Filed);
        StoredMarker(world).Overflow.Should().BeTrue("still overflow: it names no document");
        world.ShareTable.MaskOf("sprk_document", NewAttachment, DataversePrincipalRef.User(UserA))
            .Should().NotBeNull("an overflow marker does not hold the document, so it is shared at create, not left unshared until the reconcile");

        // Round 5e (log wording): the create's log says what happens, never that the document was marked.
        var said = world.MirrorLog.Entries
            .Where(e => e.Message.Contains("re-filed while document") && e.Message.Contains(NewAttachment.ToString()))
            .Should().ContainSingle().Subject;
        said.Level.Should().Be(LogLevel.Warning);
        said.Message.Should().NotContain("marked for the alignment pass")
            .And.Contain("overflow").And.Contain("not marked").And.Contain("stays on the earlier filing")
            .And.Contain(CommunicationId.ToString()).And.NotContain("exhibit.pdf");
    }

    [Fact]
    public async Task Round5e_TheRetryThatCannotTakeAPendingDocumentOffASecureRecord_LeavesIt_AndSaysSoInAWarningWithTheIds()
    {
        // Round 5e item 1 (uac-r2: a known limit that fails closed, never silent). A secure C is re-filed onto an ordinary matter
        // during a document's create: the document is created on the secure matter and marked pending. The */2 retry has no
        // person, so the core refuses the secure exit (F3): the document stays where it is, the marker stays pending, and the
        // mirror's per-document Warning (EmailDocumentFilingMirror.WriteDocumentAsync, "was not re-filed ({Code})") names the
        // document and C, ids and the refusal code only. Pins existing behaviour (no second Warning is added).
        var world = World(matter: SecureMatter);
        world.Shares.OrdinaryRoot("sprk_project", Project);
        world.Shares.OrdinaryRoot("sprk_matter", NewMatter);
        CreateIn(world, NewAttachment, []);
        ReFiledDuringTheCreate(world, NewMatter);
        await world.NewMirror().AtCreate.CreateAsync(NewAttachmentRow(), CommunicationId, null, null, CancellationToken.None);
        StoredMarker(world).Pending.Should().Equal(NewAttachment);
        var version = world.Directory.Version("sprk_document", NewAttachment);

        var outcome = await world.NewMirror().RetryMarkedAsync(CommunicationId, CancellationToken.None);

        outcome.Should().Be(EmailDocumentFilingMirror.MarkerRetryOutcome.StillPending, "fails closed: unfinished, never cleared");
        world.Directory.Version("sprk_document", NewAttachment).Should().Be(version, "never written");
        Held(world.Row(NewAttachment), "sprk_matter").Should().Be(SecureMatter, "left on the secure record");
        StoredMarker(world).Pending.Should().Contain(NewAttachment, "still pending");
        var left = world.MirrorLog.Entries
            .Where(e => e.Level == LogLevel.Warning && e.Message.Contains("was not re-filed")
                        && e.Message.Contains(NewAttachment.ToString()) && e.Message.Contains(CommunicationId.ToString()))
            .ToList();
        left.Should().NotBeEmpty("never silent: the case can be found by the ids (one per attempt of the run)");
        left.Should().OnlyContain(e => e.Message.Contains(SecureDesignationRemoval.PermissionUnverifiableReasonCode),
            "the code says why: the secure exit needs a person (F3)");
        left.Should().OnlyContain(e => !e.Message.Contains("exhibit.pdf"), "ids only");
    }

    [Theory]
    [InlineData("sprk_matter", "sprk_matter")]
    [InlineData("sprk_project", "sprk_project")]
    public async Task MustNotFire_ACopyOfASecureSource_WithAReFileOfCDuringTheCreate_StaysOnItsSecureRecord_AndIsNeverMarked(
        string column, string table)
    {
        var world = World();
        CreateIn(world, NewAttachment, []);
        ReFiledDuringTheCreate(world, NewMatter);
        var secure = new EntityReference(table, table == "sprk_matter" ? SecureMatter : SecureProject);

        var result = await world.NewMirror().AtCreate.CreateAsync(
            SecureSourceCopyRow(column, secure), CommunicationId, null, null, CancellationToken.None);
        ReFile(world, NewMatter); // whether or not the helper read C again, the re-file has landed now

        result.Outcome.Should().Be(EmailDocumentFilingMirror.CreateFilingOutcome.LeftAsBuilt);
        world.MarkerWrites.Should().BeEmpty("never marked pending");
        world.CommunicationRow.GetAttributeValue<string>(Marker).Should().BeNull();

        var outcome = await world.NewMirror().RetryMarkedAsync(CommunicationId, CancellationToken.None);

        outcome.Should().Be(EmailDocumentFilingMirror.MarkerRetryOutcome.Aligned, "nothing is marked");
        Held(world.Row(NewAttachment), column).Should().Be(secure.Id, "still on its secure record");
        world.DocumentWrites.Should().NotContain(w => w.Id == NewAttachment, "never moved off it");
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // Condition 5 and the Q1 amendment (limits 1-6)
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task Condition5_AnUndecidableOwner_CreatesItUnfiled_MarksC_AndLogsAnErrorWithIdsAndAReasonCode()
    {
        var world = World();
        var log = new CapturingLogger<EmailDocumentFilingMirror>();
        var creates = new List<Entity>();
        CreateIn(world, NewAttachment, creates);

        var result = await UndecidableOwner(world, log).CreateAsync(NewAttachmentRow(), CommunicationId, null, null, CancellationToken.None);

        result.Outcome.Should().Be(EmailDocumentFilingMirror.CreateFilingOutcome.CreatedUnfiled);
        result.ReasonCode.Should().Be(EmailDocumentFilingMirror.CreateFiling.OwnerRefused);
        creates.Single().Attributes.Keys.Should().BeEquivalentTo(NewAttachmentRow().Attributes.Keys, "created unfiled, as before");
        var marker = StoredMarker(world);
        marker.State.Should().Be(EmailDocumentFilingPendingMarker.MarkerState.Valid);
        marker.Created.Should().ContainKey(NewAttachment)
            .WhoseValue.Should().Be(EmailDocumentFilingMirror.CreateFiling.BindingOf(world.CommunicationRow), "bound to C's filing");
        marker.Pending.Should().BeEmpty("the entry, not the pending list, names it");
        log.Entries.Should().Contain(e => e.Level == LogLevel.Error
            && e.Message.Contains(NewAttachment.ToString()) && e.Message.Contains(CommunicationId.ToString())
            && e.Message.Contains(EmailDocumentFilingMirror.CreateFiling.OwnerRefused));
    }

    [Fact]
    public async Task Condition5_AnUnexpectedFaultInThePlan_DoesNotAbortTheCreate_ItIsCreatedUnfiled_Marked_AndLogged()
    {
        var world = World();
        var log = world.MirrorLog;
        var creates = new List<Entity>();
        CreateIn(world, NewAttachment, creates);
        // A malformed row (a lookup column holding text) makes the staging throw: not one of the planned refusals.
        var row = NewAttachmentRow();
        row["sprk_matter"] = "not-a-lookup";
        // Dataverse never stores text in a lookup column: the row the entry write reads back holds none there (round 5d item 2
        // reads the document before writing its entry).
        OnTheReadAfterTheCreate(world, () => world.Directory.Write(
            "sprk_document", NewAttachment, new Dictionary<string, object?> { ["sprk_matter"] = null }));

        var result = await world.NewMirror().AtCreate.CreateAsync(row, CommunicationId, null, null, CancellationToken.None);

        result.Outcome.Should().Be(EmailDocumentFilingMirror.CreateFilingOutcome.CreatedUnfiled);
        result.ReasonCode.Should().Be(EmailDocumentFilingMirror.CreateFiling.PlanFault);
        creates.Should().ContainSingle("the document is created, as before");
        StoredMarker(world).Created.Should().ContainKey(NewAttachment, "C is marked for the retry");
        log.Entries.Should().Contain(e => e.Level == LogLevel.Error
            && e.Message.Contains(NewAttachment.ToString()) && e.Message.Contains(CommunicationId.ToString())
            && e.Message.Contains(EmailDocumentFilingMirror.CreateFiling.PlanFault));
    }

    // ── round 5d item 2: the entry is bound to C as the entry write reads it, and written only for a Resolved C ────────────

    /// <summary>The double: <paramref name="change"/> runs just before the helper's FIRST read of C after the create (the read with
    /// C's row version and pair: the entry write's, or the not-confirmed create's look, or the re-filed-meanwhile check); every
    /// read answers the world's row as it is then.</summary>
    private static void OnTheReadAfterTheCreate(EmailFilingMirrorWorld world, Action change)
    {
        var fired = false;
        world.AppOnly
            .Setup(e => e.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, string[] columns, CancellationToken _) =>
            {
                if (!fired && table == "sprk_communication" && columns.Contains("versionnumber") && columns.Contains("sprk_regardingrecordid"))
                {
                    fired = true;
                    change();
                }

                return Task.FromResult(Copy(world.Directory.Row(table, id)));
            });
    }

    private static void SetStatus(EmailFilingMirrorWorld world, int status) =>
        world.Directory.Write("sprk_communication", CommunicationId, new Dictionary<string, object?>
        {
            ["sprk_associationstatus"] = new OptionSetValue(status),
        });

    /// <summary>A person files the new document to <see cref="OtherProject"/> (every world sees it).</summary>
    private static void APersonFilesIt(EmailFilingMirrorWorld world)
    {
        world.Directory.Write("sprk_document", NewAttachment, new Dictionary<string, object?> { ["sprk_project"] = ProjectRef(OtherProject) });
        world.Stamps.Set("sprk_document", NewAttachment, "sprk_project", ProjectRef(OtherProject));
        world.Shares.Set("sprk_document", NewAttachment, "sprk_project", ProjectRef(OtherProject));
    }

    [Fact]
    public async Task Item2_CReFiledBetweenThePlanAndTheEntryWrite_TheEntryIsBoundToTheNewBinding_AndTheRetryFilesTheDocumentThere()
    {
        var world = World();
        CreateIn(world, NewAttachment, []);
        OnTheReadAfterTheCreate(world, () => ReFile(world, NewMatter));

        var result = await UndecidableOwner(world, world.MirrorLog)
            .CreateAsync(NewAttachmentRow(), CommunicationId, null, null, CancellationToken.None);

        result.Outcome.Should().Be(EmailDocumentFilingMirror.CreateFilingOutcome.CreatedUnfiled);
        StoredMarker(world).Created.Should().ContainKey(NewAttachment)
            .WhoseValue.Should().Be(EmailDocumentFilingMirror.CreateFiling.BindingOf(world.CommunicationRow), "C as the entry write read it");

        var outcome = await world.NewMirror().RetryMarkedAsync(CommunicationId, CancellationToken.None);

        outcome.Should().Be(EmailDocumentFilingMirror.MarkerRetryOutcome.Aligned);
        Held(world.Row(NewAttachment), "sprk_matter").Should().Be(NewMatter, "filed to C's new filing");
        Held(world.Row(NewAttachment), "sprk_relatedproject").Should().Be(Project);
        world.CommunicationRow.GetAttributeValue<string>(Marker).Should().BeNull();
    }

    [Fact]
    public async Task Item2_CUnConfirmedBetweenThePlanAndTheEntryWrite_NoEntry_AndTheErrorSaysLeftUnfiled_CNotResolved()
    {
        var world = World();
        var log = new CapturingLogger<EmailDocumentFilingMirror>();
        CreateIn(world, NewAttachment, []);
        OnTheReadAfterTheCreate(world, () => SetStatus(world, AssociationStatusCodes.Suggested));

        var result = await UndecidableOwner(world, log).CreateAsync(NewAttachmentRow(), CommunicationId, null, null, CancellationToken.None);

        result.Outcome.Should().Be(EmailDocumentFilingMirror.CreateFilingOutcome.CreatedUnfiled);
        world.MarkerWrites.Should().BeEmpty("no entry");
        world.CommunicationRow.GetAttributeValue<string>(Marker).Should().BeNull();
        var error = log.Entries.Where(e => e.Level == LogLevel.Error).Should().ContainSingle().Subject;
        error.Message.Should().Contain(NewAttachment.ToString()).And.Contain(CommunicationId.ToString())
            .And.Contain("left unfiled").And.Contain("C not resolved").And.NotContain("marked for the alignment pass")
            .And.NotContain("exhibit.pdf", "ids and reasons only");
    }

    [Theory]
    [InlineData("no pair", "C has no regarding pair")]
    [InlineData("not an email", "C is not an email")]
    public async Task Round5e_Item4_CStillResolvedButNoLongerAResolvedEmailWithAPair_TheErrorGivesItsOwnReason(string change, string reason)
    {
        // Round 5e item 4: C is still Resolved at the entry write, but has lost its regarding pair, or is no email: each is
        // logged with its own reason, never "C not resolved".
        var world = World();
        var log = new CapturingLogger<EmailDocumentFilingMirror>();
        CreateIn(world, NewAttachment, []);
        OnTheReadAfterTheCreate(world, () => world.Directory.Write("sprk_communication", CommunicationId,
            change == "no pair"
                ? new Dictionary<string, object?> { ["sprk_regardingrecordid"] = null }
                : new Dictionary<string, object?> { ["sprk_communicationtype"] = new OptionSetValue((int)Sprk.Bff.Api.Services.Communication.Models.CommunicationType.TeamsMessage) }));

        var result = await UndecidableOwner(world, log).CreateAsync(NewAttachmentRow(), CommunicationId, null, null, CancellationToken.None);

        result.Outcome.Should().Be(EmailDocumentFilingMirror.CreateFilingOutcome.CreatedUnfiled);
        world.MarkerWrites.Should().BeEmpty("no entry");
        var error = log.Entries.Where(e => e.Level == LogLevel.Error).Should().ContainSingle().Subject;
        error.Message.Should().Contain(NewAttachment.ToString()).And.Contain(CommunicationId.ToString())
            .And.Contain("left unfiled").And.Contain(reason).And.NotContain("C not resolved")
            .And.NotContain("exhibit.pdf", "ids and reasons only");
    }

    [Fact]
    public async Task Item2_APersonFiledTheDocumentBeforeTheEntryWrite_NoEntry_ItIsLeftAlone_AndTheErrorSaysDocumentAlreadyFiled()
    {
        var world = World();
        var log = new CapturingLogger<EmailDocumentFilingMirror>();
        CreateIn(world, NewAttachment, []);
        OnTheReadAfterTheCreate(world, () => APersonFilesIt(world));

        await UndecidableOwner(world, log).CreateAsync(NewAttachmentRow(), CommunicationId, null, null, CancellationToken.None);

        world.MarkerWrites.Should().BeEmpty("no entry");
        Held(world.Row(NewAttachment), "sprk_project").Should().Be(OtherProject, "left as the person filed it");
        log.Entries.Should().ContainSingle(e => e.Level == LogLevel.Error).Which.Message
            .Should().Contain("left unfiled").And.Contain("document already filed").And.Contain(NewAttachment.ToString());
    }

    // ── round 5d item 1 (uac-r2, option A): a confirm that lands between the plan and the create ─────────────────────────

    [Fact]
    public async Task Item1_MustFire_AConfirmBetweenThePlanAndTheCreate_TheNextRetryFilesTheDocument()
    {
        var world = World(AssociationStatusCodes.Suggested);
        var log = world.MirrorLog;
        var creates = new List<Entity>();
        CreateIn(world, NewAttachment, creates);
        OnTheReadAfterTheCreate(world, () => SetStatus(world, AssociationStatusCodes.Resolved));

        var result = await world.NewMirror().AtCreate.CreateAsync(NewAttachmentRow(), CommunicationId, null, null, CancellationToken.None);

        result.Outcome.Should().Be(EmailDocumentFilingMirror.CreateFilingOutcome.NotConfirmed, "C was not Resolved for the plan");
        creates.Single().Attributes.Keys.Should().BeEquivalentTo(NewAttachmentRow().Attributes.Keys, "created unfiled");
        StoredMarker(world).Created.Should().ContainKey(NewAttachment)
            .WhoseValue.Should().Be(EmailDocumentFilingMirror.CreateFiling.BindingOf(world.CommunicationRow), "bound to C as confirmed");
        log.Entries.Should().Contain(e => e.Level == LogLevel.Warning && e.Message.Contains(NewAttachment.ToString()));

        var outcome = await world.NewMirror().RetryMarkedAsync(CommunicationId, CancellationToken.None);

        outcome.Should().Be(EmailDocumentFilingMirror.MarkerRetryOutcome.Aligned);
        Held(world.Row(NewAttachment), "sprk_matter").Should().Be(OldMatter, "the next */2 run files it");
        Held(world.Row(NewAttachment), "sprk_relatedproject").Should().Be(Project);
        world.CommunicationRow.GetAttributeValue<string>(Marker).Should().BeNull();
    }

    [Fact]
    public async Task Item1_MustNotFire_CStillNotConfirmedAtTheLookAfterTheCreate_NoEntry()
    {
        var world = World(AssociationStatusCodes.Suggested);
        CreateIn(world, NewAttachment, []);

        var result = await world.NewMirror().AtCreate.CreateAsync(NewAttachmentRow(), CommunicationId, null, null, CancellationToken.None);

        result.Outcome.Should().Be(EmailDocumentFilingMirror.CreateFilingOutcome.NotConfirmed);
        world.MarkerWrites.Should().BeEmpty("no entry");
        world.MirrorLog.Entries.Should().NotContain(e => e.Level >= LogLevel.Warning);
    }

    [Fact]
    public async Task Item1_MustNotFire_CConfirmedButAPersonFiledTheDocumentFirst_ItIsUntouched_NoEntry()
    {
        var world = World(AssociationStatusCodes.Suggested);
        CreateIn(world, NewAttachment, []);
        OnTheReadAfterTheCreate(world, () =>
        {
            SetStatus(world, AssociationStatusCodes.Resolved);
            APersonFilesIt(world);
        });

        await world.NewMirror().AtCreate.CreateAsync(NewAttachmentRow(), CommunicationId, null, null, CancellationToken.None);
        var version = world.Directory.Version("sprk_document", NewAttachment);

        world.MarkerWrites.Should().BeEmpty("no entry");
        await world.NewMirror().RetryMarkedAsync(CommunicationId, CancellationToken.None);
        world.Directory.Version("sprk_document", NewAttachment).Should().Be(version, "untouched");
        Held(world.Row(NewAttachment), "sprk_project").Should().Be(OtherProject);
        Held(world.Row(NewAttachment), "sprk_matter").Should().BeNull();
    }

    [Fact]
    public async Task Round5e_Item5b_ACreateRowHoldingAnEmptyIdLookup_InOneOfCsColumns_IsCreatedUnfiled_FilingConflict()
    {
        // Round 5e item 5(b): after round 5d item 6 (stamped means left as built), FilingConflict is reached only for a lookup
        // that names no record (an empty id: FiledRecordsOf does not count it). The row is not decided: C's record is never
        // written over the caller's lookup, and the document is created unfiled with its reason code (condition 5).
        var world = World();
        var log = new CapturingLogger<EmailDocumentFilingMirror>();
        var creates = new List<Entity>();
        CreateIn(world, NewAttachment, creates);
        var row = NewAttachmentRow();
        row["sprk_matter"] = new EntityReference("sprk_matter", Guid.Empty);

        var result = await new EmailDocumentFilingMirror.CreateFiling(world.Resolver, world.Restamper, world.AppOnly.Object, log)
            .CreateAsync(row, CommunicationId, null, null, CancellationToken.None);

        result.Outcome.Should().Be(EmailDocumentFilingMirror.CreateFilingOutcome.CreatedUnfiled);
        result.ReasonCode.Should().Be(EmailDocumentFilingMirror.CreateFiling.FilingConflict);
        var created = creates.Should().ContainSingle().Subject;
        created.GetAttributeValue<EntityReference>("sprk_matter")!.Id.Should().Be(Guid.Empty, "C's record is never written over it");
        created.Attributes.Should().NotContainKey("sprk_relatedproject", "no column of C's filing is written");
        log.Entries.Should().Contain(e => e.Level == LogLevel.Error
            && e.Message.Contains(NewAttachment.ToString()) && e.Message.Contains(CommunicationId.ToString())
            && e.Message.Contains(EmailDocumentFilingMirror.CreateFiling.FilingConflict));
    }

    [Theory]
    [InlineData("sprk_matter")] // the copy's column is the one C's primary goes in
    [InlineData("sprk_project")] // C's project goes in sprk_relatedproject, the copy's in sprk_project
    public async Task Round5e_Item5a_ACopyOfASecureSource_CreatedWhileCIsNotResolved_ThenCConfirmedDuringTheCreate_GetsNoEntry_AndStaysAsBuilt(
        string table)
    {
        // Round 5e item 5(a), pins behaviour (passes before): the plan sees C not Resolved (NotYetConfirmed, decided before the
        // stamped check), C is confirmed during the create, and the one look after the create reads the document as stamped with
        // its secure record: DocumentAlreadyFiled, so no "unfiled at create" entry, and the copy stays on its secure record.
        var world = World(AssociationStatusCodes.Suggested);
        CreateIn(world, NewAttachment, []);
        OnTheReadAfterTheCreate(world, () => SetStatus(world, AssociationStatusCodes.Resolved));
        var secure = new EntityReference(table, table == "sprk_matter" ? SecureMatter : SecureProject);

        var result = await world.NewMirror().AtCreate.CreateAsync(
            SecureSourceCopyRow(table, secure), CommunicationId, null, null, CancellationToken.None);
        var version = world.Directory.Version("sprk_document", NewAttachment);

        result.Outcome.Should().Be(EmailDocumentFilingMirror.CreateFilingOutcome.NotConfirmed, "C was not Resolved for the plan");
        world.MarkerWrites.Should().BeEmpty("no entry: the document is already filed (DocumentAlreadyFiled)");
        world.CommunicationRow.GetAttributeValue<string>(Marker).Should().BeNull();
        world.MirrorLog.Entries.Should().NotContain(e => e.Level >= LogLevel.Warning && e.Message.Contains(NewAttachment.ToString()),
            "no entry, so no 'marked' Warning, and no Error or Critical");

        var outcome = await world.NewMirror().RetryMarkedAsync(CommunicationId, CancellationToken.None);

        outcome.Should().Be(EmailDocumentFilingMirror.MarkerRetryOutcome.Aligned, "nothing is marked");
        world.Directory.Version("sprk_document", NewAttachment).Should().Be(version, "never written");
        Held(world.Row(NewAttachment), table).Should().Be(secure.Id, "stays as built, on its secure record");

        // Round 5f item 3: the columns C's filing sets (World(): its primary OldMatter in sprk_matter, its Project in
        // sprk_relatedproject) never hold C's records.
        Held(world.Row(NewAttachment), "sprk_matter").Should().NotBe(OldMatter, "C's primary never added");
        Held(world.Row(NewAttachment), "sprk_relatedproject").Should().BeNull("C's project never added");
    }

    [Fact]
    public async Task Item1_CConfirmedThenReFiledBeforeTheRetry_TheEntryIsVoid_AndTheDocumentIsNotMovedByIt()
    {
        var world = World(AssociationStatusCodes.Suggested);
        CreateIn(world, NewAttachment, []);
        OnTheReadAfterTheCreate(world, () => SetStatus(world, AssociationStatusCodes.Resolved));
        await world.NewMirror().AtCreate.CreateAsync(NewAttachmentRow(), CommunicationId, null, null, CancellationToken.None);
        StoredMarker(world).Created.Should().ContainKey(NewAttachment);
        // C is re-filed afterwards (another writer): the entry is bound to the binding the look after the create read.
        world.Directory.Write("sprk_communication", CommunicationId, new Dictionary<string, object?>
        {
            ["sprk_regardingmatter"] = MatterRef(NewMatter),
            ["sprk_regardingrecordid"] = NewMatter.ToString(),
        });
        var version = world.Directory.Version("sprk_document", NewAttachment);

        await world.NewMirror().RetryMarkedAsync(CommunicationId, CancellationToken.None);

        world.Directory.Version("sprk_document", NewAttachment).Should().Be(version, "a void entry moves nothing");
        Held(world.Row(NewAttachment), "sprk_matter").Should().BeNull();
        StoredMarker(world).Created.Should().BeEmpty("consumed");
    }

    [Fact]
    public async Task Q1_MustFire_UnfiledAtCreate_ThenFiledByTheNextRetry_AndTheEntryIsConsumed()
    {
        var world = World();
        await CreateUnfiledAsync(world, NewAttachment);

        var outcome = await world.NewMirror().RetryMarkedAsync(CommunicationId, CancellationToken.None);

        outcome.Should().Be(EmailDocumentFilingMirror.MarkerRetryOutcome.Aligned);
        Held(world.Row(NewAttachment), "sprk_matter").Should().Be(OldMatter);
        Held(world.Row(NewAttachment), "sprk_relatedproject").Should().Be(Project);
        world.CommunicationRow.GetAttributeValue<string>(Marker).Should().BeNull("consumed, and nothing is pending");
    }

    [Fact]
    public async Task Q1_MustNotFire_AHandUnfiledOrHandLinkedDocument_WithNoEntry_IsNotReFiled()
    {
        var world = World();
        world.Document(OtherAttachment, ("sprk_relatedcommunication", CommunicationRef), EmailAttachmentSource); // unfiled by hand
        world.Document(HandLinked, ("sprk_relatedcommunication", CommunicationRef)); // linked by hand, filed to nothing
        var otherVersion = world.Directory.Version("sprk_document", OtherAttachment);
        var handVersion = world.Directory.Version("sprk_document", HandLinked);
        await CreateUnfiledAsync(world, NewAttachment);

        await world.NewMirror().RetryMarkedAsync(CommunicationId, CancellationToken.None);

        Held(world.Row(NewAttachment), "sprk_matter").Should().Be(OldMatter, "the entry's document is filed");
        world.Directory.Version("sprk_document", OtherAttachment).Should().Be(otherVersion, "no entry: rule B leaves it");
        world.Directory.Version("sprk_document", HandLinked).Should().Be(handVersion, "hand-linked documents never follow");
        world.DocumentWrites.Should().NotContain(w => w.Id == OtherAttachment || w.Id == HandLinked);
    }

    [Fact]
    public async Task Q1_AVoidEntry_AfterCChanged_IsNotHonoured_AndIsConsumed()
    {
        var world = World();
        await CreateUnfiledAsync(world, NewAttachment);
        // C is re-filed afterwards (another writer): the entry is bound to the filing it had at create time.
        world.Directory.Write("sprk_communication", CommunicationId, new Dictionary<string, object?>
        {
            ["sprk_regardingmatter"] = MatterRef(NewMatter),
            ["sprk_regardingrecordid"] = NewMatter.ToString(),
        });
        var version = world.Directory.Version("sprk_document", NewAttachment);

        await world.NewMirror().RetryMarkedAsync(CommunicationId, CancellationToken.None);

        world.Directory.Version("sprk_document", NewAttachment).Should().Be(version, "a void entry falls back to rule B");
        Held(world.Row(NewAttachment), "sprk_matter").Should().BeNull();
        StoredMarker(world).Created.Should().BeEmpty("void entries are consumed too");
        world.MirrorLog.Entries.Should().ContainSingle(e => e.Level == LogLevel.Error && e.Message.Contains("left for the backfill")
                && e.Message.Contains(NewAttachment.ToString()) && e.Message.Contains("entry_void"),
            "round 6 item 2: voided by C's change and consumed unfiled, never silent");
    }

    [Fact]
    public async Task Q1_ADocumentAPersonFiledInBetween_IsLeftAlone()
    {
        var world = World();
        await CreateUnfiledAsync(world, NewAttachment);
        // A person files it to another project (every world sees it, so its owner and Access Permission could be decided).
        world.Directory.Write("sprk_document", NewAttachment, new Dictionary<string, object?> { ["sprk_project"] = ProjectRef(OtherProject) });
        world.Stamps.Set("sprk_document", NewAttachment, "sprk_project", ProjectRef(OtherProject));
        world.Shares.Set("sprk_document", NewAttachment, "sprk_project", ProjectRef(OtherProject));
        var version = world.Directory.Version("sprk_document", NewAttachment);

        await world.NewMirror().RetryMarkedAsync(CommunicationId, CancellationToken.None);

        world.Directory.Version("sprk_document", NewAttachment).Should().Be(version, "filed by someone since: left alone (limit 4)");
        Held(world.Row(NewAttachment), "sprk_project").Should().Be(OtherProject);
        world.MirrorLog.Entries.Should().NotContain(e => e.Message.Contains("not filed by the retry either"),
            "it is left by limit 4, never by an undecided retry plan");
        StoredMarker(world).Created.Should().BeEmpty();
    }

    [Fact]
    public async Task Q1_APassOtherThanTheRetry_LeavesAValidEntry_AndTheNextRetryFilesTheDocument()
    {
        var world = World();
        await CreateUnfiledAsync(world, NewAttachment);

        // A plain writer's pass over C that leaves its filing and status as they are (limit 1: only the retry honours an entry).
        var answer = await world.NewMirror().AroundPlainWriteAsync(
            new RecordReparent
            {
                EntityLogicalName = "sprk_communication",
                RecordId = CommunicationId,
                ParentChanges = new Dictionary<string, EntityReference?>(StringComparer.OrdinalIgnoreCase),
                AssociationStatusSet = AssociationStatusCodes.Resolved,
                SecureExitCaller = null,
            },
            current: null,
            _ =>
            {
                world.Directory.Write("sprk_communication", CommunicationId, new Dictionary<string, object?>
                {
                    ["sprk_associationstatus"] = new OptionSetValue(AssociationStatusCodes.Resolved),
                });
                return Task.FromResult(true);
            },
            CancellationToken.None);

        answer.IsRefused.Should().BeFalse(answer.Reason);
        Held(world.Row(NewAttachment), "sprk_matter").Should().BeNull("only the retry honours an entry");
        StoredMarker(world).Created.Should().ContainKey(NewAttachment, "a pass other than the retry never consumes a valid entry");

        await world.NewMirror().RetryMarkedAsync(CommunicationId, CancellationToken.None);

        Held(world.Row(NewAttachment), "sprk_matter").Should().Be(OldMatter, "the next */2 run files it");
        world.CommunicationRow.GetAttributeValue<string>(Marker).Should().BeNull();
    }

    [Fact]
    public async Task Q1_APassOtherThanTheRetry_DropsAVoidEntry_AndLeavesTheDocumentToRuleB()
    {
        var world = World();
        await CreateUnfiledAsync(world, NewAttachment);
        var version = world.Directory.Version("sprk_document", NewAttachment);

        // C is re-filed (a pass with its own session): the entry, bound to C's filing at create, is void now (limit 2).
        var answer = await world.RefileAsync(MoveTo(NewMatter));

        answer.IsRefused.Should().BeFalse(answer.Reason);
        StoredMarker(world).Created.Should().BeEmpty("a void entry may be dropped by any pass");
        world.Directory.Version("sprk_document", NewAttachment).Should().Be(version, "unfiled, it follows nothing (rule B)");
    }

    // ── round 5 item 4: a pass whose documents could not be listed keeps C's marker (and its entries) as it is ─────────────

    /// <summary>C's columns as the mirror's alignment reads them (<c>CommunicationColumns</c>): the K1 read and each attempt's.</summary>
    private static readonly string[] AlignmentRead = RegardingFieldMap.AllRegardingFields
        .Append("sprk_regardingrecordid").Append("sprk_regardingrecordtype").Append("sprk_communicationtype")
        .Append("sprk_associationstatus").ToArray();

    /// <summary>The <paramref name="nth"/> (1-based) read of C with the alignment's columns faults; every other read is the
    /// world's.</summary>
    private static void FaultAlignmentRead(EmailFilingMirrorWorld world, int nth)
    {
        var seen = 0;
        world.AppOnly
            .Setup(e => e.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, string[] columns, CancellationToken _) =>
            {
                if (table == "sprk_communication" && columns.SequenceEqual(AlignmentRead) && ++seen == nth)
                    return Task.FromException<Entity>(new InvalidOperationException("Test: C could not be read."));
                return Task.FromResult(Copy(world.Directory.Row(table, id)));
            });
    }

    private static Entity Copy(Entity row)
    {
        var copy = new Entity(row.LogicalName, row.Id) { RowVersion = row.RowVersion };
        foreach (var (column, value) in row.Attributes)
            copy[column] = value;
        return copy;
    }

    [Fact]
    public async Task Q1_ARetryThatFaultsBeforeItsPassesRun_KeepsTheMarkerAsItIs_AndTheNextRetryFilesTheDocument()
    {
        var world = World();
        await CreateUnfiledAsync(world, NewAttachment);
        var marker = world.CommunicationRow.GetAttributeValue<string>(Marker);
        var writes = world.MarkerWrites.Count;
        FaultAlignmentRead(world, nth: 1); // the retry's K1 read of C, before its passes

        var first = await world.NewMirror().RetryMarkedAsync(CommunicationId, CancellationToken.None);

        first.Should().Be(EmailDocumentFilingMirror.MarkerRetryOutcome.StillPending);
        world.CommunicationRow.GetAttributeValue<string>(Marker).Should().Be(marker, "byte for byte: no overflow marker, entry kept");
        world.MarkerWrites.Should().HaveCount(writes, "nothing written");
        Held(world.Row(NewAttachment), "sprk_matter").Should().BeNull();

        FaultAlignmentRead(world, nth: 0); // no fault any more
        var second = await world.NewMirror().RetryMarkedAsync(CommunicationId, CancellationToken.None);

        second.Should().Be(EmailDocumentFilingMirror.MarkerRetryOutcome.Aligned);
        Held(world.Row(NewAttachment), "sprk_matter").Should().Be(OldMatter, "the kept entry is honoured by the next run");
        world.CommunicationRow.GetAttributeValue<string>(Marker).Should().BeNull();
    }

    [Fact]
    public async Task Q1_APassOtherThanTheRetry_WhoseDocumentsCannotBeRead_KeepsTheMarkerAndItsEntryAsTheyAre()
    {
        var world = World();
        await CreateUnfiledAsync(world, NewAttachment);
        var marker = world.CommunicationRow.GetAttributeValue<string>(Marker);
        FaultAlignmentRead(world, nth: 2); // the first attempt's read of C, inside the passes

        // A plain writer's pass that leaves C's filing and status as they are.
        var answer = await world.NewMirror().AroundPlainWriteAsync(
            new RecordReparent
            {
                EntityLogicalName = "sprk_communication",
                RecordId = CommunicationId,
                ParentChanges = new Dictionary<string, EntityReference?>(StringComparer.OrdinalIgnoreCase),
                AssociationStatusSet = AssociationStatusCodes.Resolved,
                SecureExitCaller = null,
            },
            current: null,
            _ => Task.FromResult(true),
            CancellationToken.None);

        answer.IsRefused.Should().BeFalse(answer.Reason);
        world.CommunicationRow.GetAttributeValue<string>(Marker).Should().Be(marker,
            "the overflow marker would drop the entry and add nothing: the marker is left as it is");
        StoredMarker(world).Created.Should().ContainKey(NewAttachment);
    }

    [Fact]
    public async Task Q1_MustNotFire_AReFileThatMovedC_AndCannotReadItsDocuments_StillRecordsTheOldRecordInTheOverflowMarker()
    {
        var world = World();
        await CreateUnfiledAsync(world, NewAttachment);
        FaultAlignmentRead(world, nth: 1); // the re-file's K1 read of C after its write

        var answer = await world.RefileAsync(MoveTo(NewMatter, world.Caller(ReadAndAppendTo)));

        answer.IsRefused.Should().BeFalse(answer.Reason);
        var stored = StoredMarker(world);
        stored.State.Should().Be(EmailDocumentFilingPendingMarker.MarkerState.Valid);
        stored.Overflow.Should().BeTrue("the documents are unknown and the pass moved C: its old record must stay recorded");
        stored.Prior.Select(r => r.Id).Should().Contain(OldMatter);
    }

    [Fact]
    public async Task Item3_AReFileThatCannotReadItsDocuments_OverAMarkerThisMirrorCannotRead_NeverOverwritesIt()
    {
        // Round 5d item 3 (uac-r2 gate K-2): C carries a marker another writer wrote that this mirror cannot read; a re-file that
        // moved C faults on its K1 read. It must not write the overflow marker over the unreadable one.
        var world = World();
        const string unreadable = "{ this is no marker this mirror can read";
        world.Directory.Write("sprk_communication", CommunicationId, new Dictionary<string, object?> { [Marker] = unreadable });
        StoredMarker(world).State.Should().Be(EmailDocumentFilingPendingMarker.MarkerState.Invalid);
        FaultAlignmentRead(world, nth: 1); // the re-file's K1 read of C after its write

        var answer = await world.RefileAsync(MoveTo(NewMatter, world.Caller(ReadAndAppendTo)));

        answer.IsRefused.Should().BeFalse(answer.Reason);
        Held(world.CommunicationRow, "sprk_regardingmatter").Should().Be(NewMatter, "C itself was re-filed");
        world.CommunicationRow.GetAttributeValue<string>(Marker).Should().Be(unreadable, "byte for byte: never overwritten");
        world.MarkerWrites.Should().BeEmpty();
        world.MirrorLog.Entries.Should().Contain(e => e.Level == LogLevel.Critical && e.Message.Contains(CommunicationId.ToString())
            && e.Message.Contains("cannot read"));
    }

    // ── round 5 item 9 (uac-r2): an entry never widens the retry beyond its own document ─────────────────────────────────────

    /// <summary>An older follower of C in the legacy shape: filed to exactly C's records, the project in its DIRECT column (the
    /// create-path shape puts it in <c>sprk_relatedproject</c>), so a full pass with no person would reshape it.</summary>
    private static void OlderLegacyFollower(EmailFilingMirrorWorld world) =>
        world.Document(OtherAttachment, ("sprk_relatedcommunication", CommunicationRef), EmailAttachmentSource,
            ("sprk_matter", MatterRef(OldMatter)), ("sprk_project", ProjectRef(Project)));

    [Fact]
    public async Task Q1_AnEntryOnlyMarker_TheRetryMovesOnlyTheEntrysDocument_AnOlderLegacyFollowerIsByteForByteUnchanged()
    {
        var world = World();
        OlderLegacyFollower(world);
        var before = Copy(world.Row(OtherAttachment));
        var version = world.Directory.Version("sprk_document", OtherAttachment);
        await CreateUnfiledAsync(world, NewAttachment);
        StoredMarker(world).Prior.Should().BeEmpty("an entry-only marker");
        StoredMarker(world).Pending.Should().BeEmpty();

        var outcome = await world.NewMirror().RetryMarkedAsync(CommunicationId, CancellationToken.None);

        outcome.Should().Be(EmailDocumentFilingMirror.MarkerRetryOutcome.Aligned);
        Held(world.Row(NewAttachment), "sprk_matter").Should().Be(OldMatter, "the entry's document is filed");
        Held(world.Row(NewAttachment), "sprk_relatedproject").Should().Be(Project);
        world.Directory.Version("sprk_document", OtherAttachment).Should().Be(version, "never written: it waits for the backfill");
        world.Row(OtherAttachment).Attributes.Should().BeEquivalentTo(before.Attributes, "byte for byte unchanged");
        world.DocumentWrites.Should().NotContain(w => w.Id == OtherAttachment);
        world.CommunicationRow.GetAttributeValue<string>(Marker).Should().BeNull("nothing pending: cleared");
    }

    [Fact]
    public async Task Q1_AMarkerWithARealPendingReFileAndAnEntry_RunsTheFullPass_TheLegacyFollowerAndTheEntrysDocumentBothMove()
    {
        // C moved NewMatter → OldMatter some time ago; its .eml was left pending on NewMatter. Then a document was created unfiled.
        var world = World();
        OlderLegacyFollower(world);
        world.EmlArchive(("sprk_matter", MatterRef(NewMatter)));
        await CreateUnfiledAsync(world, NewAttachment);
        var entry = StoredMarker(world).Created;
        world.Directory.Write("sprk_communication", CommunicationId, new Dictionary<string, object?>
        {
            [Marker] = EmailDocumentFilingPendingMarker.Serialize(
                new DateTime(2026, 12, 5, 10, 0, 0, DateTimeKind.Utc), [MatterRef(NewMatter)], [Eml], entry).Value,
        });

        var outcome = await world.NewMirror().RetryMarkedAsync(CommunicationId, CancellationToken.None);

        outcome.Should().Be(EmailDocumentFilingMirror.MarkerRetryOutcome.Aligned);
        Held(world.Row(Eml), "sprk_matter").Should().Be(OldMatter, "the pending document moves");
        Held(world.Row(NewAttachment), "sprk_matter").Should().Be(OldMatter, "the entry is still honoured");
        Held(world.Row(OtherAttachment), "sprk_relatedproject").Should().Be(Project, "the full pass reshapes it, as today");
        Held(world.Row(OtherAttachment), "sprk_project").Should().BeNull();
        world.CommunicationRow.GetAttributeValue<string>(Marker).Should().BeNull();
    }

    [Fact]
    public async Task Q1_TheEntryIsConsumedAfterOneRun_EvenWhenThatRunCouldNotFileIt()
    {
        var world = World();
        await CreateUnfiledAsync(world, NewAttachment);
        world.BeforeDocumentWrite = id => world.Directory.Write(
            "sprk_document", id, new Dictionary<string, object?> { ["sprk_documentdescription"] = Guid.NewGuid().ToString() });

        var first = await world.NewMirror().RetryMarkedAsync(CommunicationId, CancellationToken.None);

        first.Should().Be(EmailDocumentFilingMirror.MarkerRetryOutcome.StillPending);
        StoredMarker(world).Created.Should().BeEmpty("one shot: consumed whether it filed the document or not");
        // Round 6 item 2: consumed without its document filed is never silent — the refused branch's Error, ids and a reason only.
        var left = world.MirrorLog.Entries
            .Where(e => e.Level == LogLevel.Error && e.Message.Contains("left for the backfill") && e.Message.Contains(NewAttachment.ToString()))
            .Should().ContainSingle("one Error for the one document consumed unfiled").Subject;
        left.Message.Should().Contain(CommunicationId.ToString()).And.Contain("not_written")
            .And.NotContain("exhibit.pdf", "ids and reasons only");
        world.BeforeDocumentWrite = null;
        var version = world.Directory.Version("sprk_document", NewAttachment);

        await world.NewMirror().RetryMarkedAsync(CommunicationId, CancellationToken.None);

        world.Directory.Version("sprk_document", NewAttachment).Should().Be(version, "no entry any more: rule B leaves it for the backfill");
        Held(world.Row(NewAttachment), "sprk_matter").Should().BeNull();
    }
}
