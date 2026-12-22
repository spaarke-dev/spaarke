// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/RecordOwnership/**`
//   - Justification: spaarkeai-word-add-in-r1 task 156c (invariant E-1; uac-r2 rulings G1, G4, Q3; owner answer D1) — the chat tool
//     dataverse.update_record re-files an email document through its communication C (the filing route's own path, as the
//     caller), never on its own; the checks run before any write, an identity link is refused, and no result names C. Closes the
//     tool's link-column gap, which is older than task 156.
//
// The REAL tool handler, gate, filing route handler, resolver and mirror run over EmailFilingMirrorWorld, inside the document-route
// host of EmailDocumentRefileDelegationPutTests (its caller's rights by token, its rights probe and scripted Dataverse). The tool runs
// in a request of that host, as it does in production (the chat request, or the confirm that resumes it).

using System.Security.Claims;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Handlers;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping;
using Sprk.Bff.Api.Tests.Integration.Workspace;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using static Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership.EmailFilingMirrorWorld;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

public sealed class EmailDocumentRefileDelegationChatToolTests : IClassFixture<EmailDocumentRefileDelegationPutFixture>
{
    private const string FullRights = "ReadAccess,WriteAccess,AppendToAccess";
    private const string NoAppendTo = "ReadAccess,WriteAccess";
    private const string OidClaim = "http://schemas.microsoft.com/identity/claims/objectidentifier";

    private static readonly Guid Contact = Guid.Parse("15615615-0000-4000-8000-000000000304");
    private static readonly Guid Standalone = Guid.Parse("15615615-0000-4000-8000-000000000302");
    private static readonly Guid OrdinaryParent = Guid.Parse("15615615-0000-4000-8000-000000000305");

    private readonly EmailDocumentRefileDelegationPutFixture _fixture;

    public EmailDocumentRefileDelegationChatToolTests(EmailDocumentRefileDelegationPutFixture fixture)
    {
        _fixture = fixture;
        _fixture.Fresh();
    }

    private EmailFilingMirrorWorld World => _fixture.World;

    private static EntityReference CommunicationRef => new("sprk_communication", CommunicationId);

    private static (string Column, JsonElement Value) Lookup(string column, string table, Guid id) =>
        (column, JsonSerializer.SerializeToElement(new { relatedTable = table, recordId = id }));

    private static (string Column, JsonElement Value) Value(string column, object? value) =>
        (column, JsonSerializer.SerializeToElement(value));

    /// <summary>The chat tool's update of document <paramref name="document"/>, inside one request of the host, as the caller.</summary>
    private async Task<ToolResult> UpdateAsync(Guid document, string rights, params (string Column, JsonElement Value)[] item)
    {
        using var scope = _fixture.Services.CreateScope();
        var request = new DefaultHttpContext
        {
            RequestServices = scope.ServiceProvider,
            TraceIdentifier = EmailDocumentRefileDelegationPutFixture.FixedTraceId,
            User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(OidClaim, WorkspaceTestConstants.TestUserId), new Claim("tid", "00000000-0000-0000-0000-0000000000t1")],
                "Test")),
        };
        request.Request.Headers.Authorization = $"Bearer rights={rights}";

        var handler = new DataverseUpdateRecordHandler(
            _fixture.User, new StampWorld().AfterWriteRestamp, NullLogger<DataverseUpdateRecordHandler>.Instance,
            RouteRecordingResolver.Over(World.Resolver, _fixture.RouteReparents), SecureRootFilingGateFixtures.NothingSecure(),
            scopes: _fixture.Services.GetRequiredService<IServiceScopeFactory>(),
            appOnlyEntities: World.AppOnly.Object,
            requests: new HttpContextAccessor { HttpContext = request });
        return await handler.ExecuteChatAsync(
            new ChatInvocationContext
            {
                ChatSessionId = Guid.NewGuid(),
                TenantId = "tenant-156c",
                DecisionId = Guid.NewGuid(),
                RequestedToolName = "dataverse.update_record",
                ToolArgumentsJson = JsonSerializer.Serialize(new
                {
                    tablename = "sprk_document",
                    recordId = document,
                    item = item.ToDictionary(i => i.Column, i => i.Value),
                }),
                UserId = WorkspaceTestConstants.TestUserId,
            },
            new AnalysisTool { Id = Guid.NewGuid(), Name = nameof(DataverseUpdateRecordHandler), Type = ToolType.Custom },
            CancellationToken.None);
    }

    private Task<ToolResult> MoveAsync(Guid document, string rights = FullRights) =>
        UpdateAsync(document, rights, Lookup("sprk_matter", "sprk_matter", NewMatter));

    /// <summary>Nothing was written anywhere: no PATCH as the caller (C included), no document write by the mirror.</summary>
    private void NothingWritten(long communicationVersion)
    {
        _fixture.User.Patches.Should().BeEmpty("nothing is written, the communication included");
        World.Directory.Version("sprk_communication", CommunicationId).Should().Be(communicationVersion);
        Held(World.CommunicationRow, "sprk_regardingmatter").Should().Be(OldMatter);
        World.DocumentWrites.Should().BeEmpty();
        foreach (var document in EmailDocuments)
            Held(World.Row(document), "sprk_matter").Should().Be(OldMatter);
    }

    private static void NamesNoCommunication(ToolResult result)
    {
        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().NotContainEquivalentOf("communication");
        result.ErrorMessage.Should().NotContain(CommunicationId.ToString()).And.NotContain(CommunicationId.ToString("N"));
        result.ErrorCode.Should().NotContainEquivalentOf("communication");
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // Delegation
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Theory]
    [InlineData("eml")]
    [InlineData("attachment")]
    [InlineData("saved-attachment")]
    public async Task AnEmailDocument_ReFilesItsCommunication_AndEveryEmailDocumentEndsOnTheTarget(string which)
    {
        World.StandardDocuments();
        var document = which switch { "eml" => Eml, "attachment" => Attachment, _ => SavedAttachment };
        var handLinked = World.Directory.Version("sprk_document", HandLinked);

        var result = await MoveAsync(document);

        result.Success.Should().BeTrue(result.ErrorMessage);
        Held(World.CommunicationRow, "sprk_regardingmatter").Should().Be(NewMatter, "the communication was re-filed");
        foreach (var emailDocument in EmailDocuments)
            Held(World.Row(emailDocument), "sprk_matter").Should().Be(NewMatter, "the mirror moved every email document");
        World.Directory.Version("sprk_document", HandLinked).Should().Be(handLinked, "a hand-linked document is not the email's");
        _fixture.User.Patches.Should().ContainSingle().Which.Path.Should().Contain(CommunicationId.ToString("D"),
            "the only write as the caller is the communication's re-file");
        _fixture.RouteReparents.Should().OnlyContain(r => r.Table == "sprk_communication",
            "the email document is moved by the mirror, never reparented on its own");
    }

    /// <summary>The mirror places C's governing record in its table's DIRECT column (EmailDocumentFilingMap) and clears the related
    /// twin, so a request naming the related column ends with the record direct. Must fire: before the fix the re-read looked only
    /// at the column the request named and answered the unfinished failure after a re-file that finished.</summary>
    [Theory]
    [InlineData("related-matter")]
    [InlineData("related-project")]
    [InlineData("direct-and-related")]
    public async Task AReFileNamingARelatedColumn_EndsInSuccess_WhenTheMirrorFiledTheRecordDirect(string which)
    {
        World.StandardDocuments();
        var (item, column, expected) = which switch
        {
            "related-matter" => (new[] { Lookup("sprk_relatedmatter", "sprk_matter", NewMatter) }, "sprk_matter", NewMatter),
            "related-project" => (new[] { Lookup("sprk_relatedproject", "sprk_project", Project) }, "sprk_project", Project),
            _ => (new[] { Lookup("sprk_matter", "sprk_matter", NewMatter), Lookup("sprk_relatedmatter", "sprk_matter", NewMatter) },
                "sprk_matter", NewMatter),
        };

        var result = await UpdateAsync(Eml, FullRights, item);

        result.Success.Should().BeTrue(result.ErrorMessage);
        result.ErrorCode.Should().NotBe(EmailDocumentFilingMirror.UnfinishedReasonCode);
        foreach (var emailDocument in EmailDocuments)
            Held(World.Row(emailDocument), column).Should().Be(expected, "the mirror filed every email document on the record");
    }

    [Fact]
    public async Task D1_AnUnconfirmedCommunication_IsMovedAndResolved_AndItsDocumentsFollow()
    {
        World.EmailCommunication(
            ("sprk_regardingmatter", MatterRef(OldMatter)),
            ("sprk_associationstatus", new OptionSetValue(AssociationStatusCodes.Suggested)));
        World.EmlArchive();
        World.Document(Attachment, EmailAttachmentSource, ("sprk_relatedcommunication", CommunicationRef));

        var result = await MoveAsync(Eml);

        result.Success.Should().BeTrue(result.ErrorMessage);
        Held(World.CommunicationRow, "sprk_regardingmatter").Should().Be(NewMatter);
        World.CommunicationRow.GetAttributeValue<OptionSetValue>("sprk_associationstatus").Value
            .Should().Be(AssociationStatusCodes.Resolved, "a person's re-file of an email document confirms its communication (D1)");
        Held(World.Row(Eml), "sprk_matter").Should().Be(NewMatter);
        Held(World.Row(Attachment), "sprk_matter").Should().Be(NewMatter);
        _fixture.User.Patches.Should().HaveCount(2, "the move, then the status, both as the caller");
    }

    // ── G4 ────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task G4_AMirrorThatCannotFinish_IsTheUnfinishedFailure_NamingNoRecord()
    {
        World.StandardDocuments();
        World.BeforeDocumentWrite = id => World.Directory.Write(
            "sprk_document", id, new Dictionary<string, object?> { ["sprk_documentdescription"] = Guid.NewGuid().ToString() });

        var result = await MoveAsync(Eml);

        result.ErrorCode.Should().Be(EmailDocumentFilingMirror.UnfinishedReasonCode);
        NamesNoCommunication(result);
        result.ErrorMessage.Should().NotContain(NewMatter.ToString()).And.NotContain(Eml.ToString());
        Held(World.CommunicationRow, "sprk_regardingmatter").Should().Be(NewMatter, "the communication's change stands");
    }

    [Fact]
    public async Task G4_AStatusWriteThatFailsAfterTheMove_IsTheUnfinishedFailure_AndTheMoveStands()
    {
        World.EmailCommunication(
            ("sprk_regardingmatter", MatterRef(OldMatter)),
            ("sprk_associationstatus", new OptionSetValue(AssociationStatusCodes.Suggested)));
        World.EmlArchive();
        _fixture.User.OnPatch = (path, body) =>
        {
            World.Directory.ApplyPatch(path, body);
            _fixture.User.PatchStatus = StatusCodes.Status500InternalServerError;
        };

        var result = await MoveAsync(Eml);

        result.ErrorCode.Should().Be(EmailDocumentFilingMirror.UnfinishedReasonCode);
        NamesNoCommunication(result);
        Held(World.CommunicationRow, "sprk_regardingmatter").Should().Be(NewMatter, "the move is never undone");
    }

    // ── G1: every check, as the caller, before any write ──────────────────────────────────────────────────────────

    [Fact]
    public async Task G1_NoWriteOnTheDocument_IsRefused_AndNothingIsWritten()
    {
        World.StandardDocuments();
        var version = World.Directory.Version("sprk_communication", CommunicationId);
        _fixture.Probe.Rights[Eml] = AccessRights.Read | AccessRights.AppendTo;

        var result = await MoveAsync(Eml);

        NamesNoCommunication(result);
        NothingWritten(version);
    }

    [Fact]
    public async Task G1_NoWriteOnTheCommunication_IsRefused_AndNothingIsWritten()
    {
        World.StandardDocuments();
        var version = World.Directory.Version("sprk_communication", CommunicationId);
        _fixture.Probe.Rights[CommunicationId] = AccessRights.Read | AccessRights.AppendTo;

        var result = await MoveAsync(Eml);

        NamesNoCommunication(result);
        NothingWritten(version);
        _fixture.Probe.Asked.Should().Contain(("sprk_communications", CommunicationId), "Write on C is asked as the caller");
    }

    [Fact]
    public async Task G1_AFaultAskingWriteOnTheCommunication_Denies_AndNothingIsWritten()
    {
        World.StandardDocuments();
        var version = World.Directory.Version("sprk_communication", CommunicationId);
        _fixture.Probe.FaultOn = CommunicationId;

        var result = await MoveAsync(Eml);

        NamesNoCommunication(result);
        NothingWritten(version);
    }

    [Fact]
    public async Task G1_NoAppendToOnTheTarget_IsRefused_AndNothingIsWritten()
    {
        World.StandardDocuments();
        var version = World.Directory.Version("sprk_communication", CommunicationId);

        var result = await MoveAsync(Eml, NoAppendTo);

        NamesNoCommunication(result);
        NothingWritten(version);
    }

    [Fact]
    public async Task G1_NoF3ForAMoveOutOfASecureRecord_IsRefused_AndNothingIsWritten()
    {
        World.EmailCommunication(("sprk_regardingmatter", MatterRef(SecureMatter)));
        World.EmlArchive(("sprk_matter", MatterRef(SecureMatter)));
        var version = World.Directory.Version("sprk_communication", CommunicationId);

        var result = await MoveAsync(Eml);

        NamesNoCommunication(result);
        _fixture.User.Patches.Should().BeEmpty();
        World.Directory.Version("sprk_communication", CommunicationId).Should().Be(version);
        World.DocumentWrites.Should().BeEmpty();
    }

    [Fact]
    public async Task G1_TheMirrorsM5PreCheckSaysNo_IsRefused_AndNothingIsWritten()
    {
        World.StandardDocuments();
        _fixture.User.NoAppendTo.Add(Contact);
        var version = World.Directory.Version("sprk_communication", CommunicationId);

        var result = await UpdateAsync(Eml, FullRights, Lookup("sprk_relatedcontact", "contact", Contact));

        NamesNoCommunication(result);
        result.ErrorMessage.Should().NotContain(Contact.ToString());
        NothingWritten(version);
    }

    [Fact]
    public async Task Q3_NoWriteOnTheCommunication_ReadsAsTheSameRefusalOfAnOrdinaryDocumentWithoutAppendTo()
    {
        World.StandardDocuments();
        _fixture.User.NoAppendTo.Add(NewMatter);
        var ordinary = await MoveAsync(HandLinked);
        _fixture.User.NoAppendTo.Clear();
        _fixture.Probe.Rights[CommunicationId] = AccessRights.Read | AccessRights.AppendTo;

        var delegated = await MoveAsync(Eml);

        ordinary.Success.Should().BeFalse();
        delegated.ErrorMessage.Should().Be(ordinary.ErrorMessage);
        delegated.ErrorCode.Should().Be(ordinary.ErrorCode);
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // The tool's own path
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task AnOrdinaryDocument_KeepsTheToolsOwnReFile()
    {
        World.StandardDocuments();
        var version = World.Directory.Version("sprk_communication", CommunicationId);

        var result = await MoveAsync(HandLinked);

        result.Success.Should().BeTrue(result.ErrorMessage);
        _fixture.RouteReparents.Should().Contain(("sprk_document", HandLinked));
        World.Directory.Version("sprk_communication", CommunicationId).Should().Be(version, "the communication is not re-filed");
        Held(World.Row(HandLinked), "sprk_matter").Should().Be(NewMatter);
    }

    [Fact]
    public async Task ARename_OfAnEmailDocument_IsUnchanged()
    {
        World.StandardDocuments();
        var version = World.Directory.Version("sprk_communication", CommunicationId);

        var result = await UpdateAsync(Eml, FullRights, Value("sprk_documentname", "renamed.eml"));

        result.Success.Should().BeTrue(result.ErrorMessage);
        World.Directory.Version("sprk_communication", CommunicationId).Should().Be(version);
        Held(World.Row(Eml), "sprk_matter").Should().Be(OldMatter);
    }

    [Fact]
    public async Task AReFileWithOtherChanges_OfAnEmailDocument_IsRefused_AndNothingIsWritten()
    {
        World.StandardDocuments();
        var version = World.Directory.Version("sprk_communication", CommunicationId);

        var result = await UpdateAsync(
            Eml, FullRights, Lookup("sprk_matter", "sprk_matter", NewMatter), Value("sprk_documentname", "renamed.eml"));

        result.ErrorCode.Should().Be(ToolErrorCodes.ValidationFailed);
        NamesNoCommunication(result);
        NothingWritten(version);
    }

    [Theory]
    [InlineData("eml")]
    [InlineData("ordinary")]
    public async Task AColumnNamedTwice_IsRefused_AndNothingIsWritten(string which)
    {
        // Task 156 review: one value per column. The tool's mapper refuses a column named twice (two spellings of one key) before
        // the gate is asked; a plain key beside an @odata.bind never reaches it (the mapper accepts no annotation).
        World.StandardDocuments();
        var version = World.Directory.Version("sprk_communication", CommunicationId);

        foreach (var second in new[] { "SPRK_MATTER", "sprk_matter@odata.bind" })
        {
            var result = await UpdateAsync(which == "eml" ? Eml : HandLinked, FullRights,
                Lookup("sprk_matter", "sprk_matter", NewMatter), Value(second, $"/sprk_matters({NewMatter:D})"));

            result.Success.Should().BeFalse();
            result.ErrorCode.Should().Be(ToolErrorCodes.ValidationFailed, result.ErrorMessage);
        }

        NothingWritten(version);
        Held(World.Row(HandLinked), "sprk_matter").Should().Be(OldMatter);
    }

    [Fact]
    public async Task AnUnfileOfAnEmailDocument_IsRefused_AndNothingIsWritten()
    {
        World.StandardDocuments();
        var version = World.Directory.Version("sprk_communication", CommunicationId);

        var result = await UpdateAsync(Eml, FullRights, Value("sprk_matter", null));

        NamesNoCommunication(result);
        result.ErrorCode.Should().Be(Sprk.Bff.Api.Infrastructure.Dataverse.DataverseUserClientErrorCodes.AccessDenied);
        result.ErrorMessage.Should().Be(Sprk.Bff.Api.Services.RecordCreation.RecordCreationService.NotAvailableToFileUnder);
        NothingWritten(version);
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // Identity links and the parent-document rule
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Theory]
    [InlineData("sprk_isemailarchive")]
    [InlineData("sprk_relatedcommunication")]
    [InlineData("sprk_emailmessageid")]
    public async Task AnIdentityLink_IsRefusedOnAnyDocument_AndNothingIsWritten(string column)
    {
        World.StandardDocuments();
        var version = World.Directory.Version("sprk_communication", CommunicationId);

        foreach (var document in new[] { HandLinked, Eml })
        {
            var result = await UpdateAsync(document, FullRights, column switch
            {
                "sprk_isemailarchive" => Value(column, true),
                "sprk_emailmessageid" => Value(column, "<a1-message-key@example.test>"),
                _ => Lookup(column, "sprk_communication", Guid.NewGuid()),
            });

            result.Success.Should().BeFalse();
            result.ErrorCode.Should().Be(Sprk.Bff.Api.Api.DocumentPutEmailRefile.IdentityLinkRefusedReasonCode, result.ErrorMessage);
            result.ErrorMessage.Should().Contain(column);
        }

        _fixture.User.Patches.Should().BeEmpty();
        World.Directory.Version("sprk_communication", CommunicationId).Should().Be(version);
    }

    [Theory]
    [InlineData("attachment-to-user-upload")]
    [InlineData("hand-linked-to-email-attachment")]
    public async Task ASourceTypeChange_ThatWouldReclassifyADocument_IsRefused_AndNothingIsWritten(string which)
    {
        // Must fire (task 156 review): before the fix sprk_sourcetype was no trigger column. Re-typing the attachment made it
        // linked-only, so its next re-file was its own, away from its communication; typing the hand-linked document an email
        // attachment made it move with the communication from then on.
        World.StandardDocuments();
        var (document, value) = which.StartsWith("attachment", StringComparison.Ordinal)
            ? (Attachment, 659490000)
            : (HandLinked, EmailDocumentClassifier.SourceTypeEmailAttachment);

        var result = await UpdateAsync(document, FullRights, Value("sprk_sourcetype", value));

        result.Success.Should().BeFalse();
        result.ErrorCode.Should().Be(Sprk.Bff.Api.Api.DocumentPutEmailRefile.IdentityLinkRefusedReasonCode, result.ErrorMessage);
        result.ErrorMessage.Should().Contain("sprk_sourcetype");
        NamesNoCommunication(result);
        _fixture.User.Patches.Should().BeEmpty("nothing is written");
    }

    [Fact]
    public async Task Message3880_AMessageAttachmentsReFile_ReFilesItsMessage_AndTheAttachmentFollows()
    {
        World.MessageWithAttachment();

        var result = await MoveAsync(MessageAttachment);

        result.Success.Should().BeTrue(result.ErrorMessage);
        Held(World.CommunicationRow, "sprk_regardingmatter").Should().Be(NewMatter, "the Message was re-filed");
        Held(World.Row(MessageAttachment), "sprk_matter").Should().Be(NewMatter, "the mirror moved the Message's attachment");
        _fixture.User.Patches.Should().ContainSingle().Which.Path.Should().Contain(CommunicationId.ToString("D"));
        _fixture.RouteReparents.Should().OnlyContain(r => r.Table == "sprk_communication");
    }

    [Theory]
    [InlineData("message-attachment-to-user-upload")]
    [InlineData("message-attachment-cleared")]
    [InlineData("hand-linked-to-message-attachment")]
    public async Task Message3880_ASourceTypeChangeToOrFromMessageAttachment_IsRefused_AndNothingIsWritten(string which)
    {
        // Must fire (#3880 integration): before it the gate's source-type rule knew only Email Archive and Email Attachment, so
        // re-typing a Message Attachment made it linked-only (its next re-file its own, away from its Message), and typing a
        // hand-linked document a Message Attachment made it move with its communication from then on.
        World.StandardDocuments().MessageWithAttachment();
        var (document, value) = which switch
        {
            "message-attachment-to-user-upload" => (MessageAttachment, (int?)659490000),
            "message-attachment-cleared" => (MessageAttachment, null),
            _ => (HandLinked, EmailDocumentClassifier.SourceTypeMessageAttachment),
        };

        var result = await UpdateAsync(document, FullRights, Value("sprk_sourcetype", value));

        result.Success.Should().BeFalse();
        result.ErrorCode.Should().Be(Sprk.Bff.Api.Api.DocumentPutEmailRefile.IdentityLinkRefusedReasonCode, result.ErrorMessage);
        result.ErrorMessage.Should().Contain("sprk_sourcetype");
        NamesNoCommunication(result);
        _fixture.User.Patches.Should().BeEmpty("nothing is written");
    }

    [Fact]
    public async Task ASourceTypeChange_ThatKeepsAnOrdinaryDocumentOrdinary_IsWritten()
    {
        World.StandardDocuments();

        var result = await UpdateAsync(HandLinked, FullRights, Value("sprk_sourcetype", 659490000));

        result.Success.Should().BeTrue(result.ErrorMessage);
        _fixture.User.Patches.Should().ContainSingle().Which.Path.Should().Contain(HandLinked.ToString("D"));
    }

    // ── Task 156c: the tool's own re-file of an ordinary document refreshes its inherited Access Permission ─────────

    /// <summary>An ordinary document on <see cref="OldMatter"/>, both matters at the given levels in the stamp world, the document
    /// inheriting <paramref name="oldLevel"/> (its record says so), and the caller's PATCH landing in the stamp world too.</summary>
    private void OrdinaryDocumentBetween(int oldLevel, int newLevel)
    {
        World.Document(Standalone, ("sprk_matter", MatterRef(OldMatter)));
        World.Stamps
            .Add("sprk_matter", OldMatter, ("sprk_accesspermission", new OptionSetValue(oldLevel)))
            .Add("sprk_matter", NewMatter, ("sprk_accesspermission", new OptionSetValue(newLevel)));
        World.Stamps.Set("sprk_document", Standalone, "sprk_accesspermission", new OptionSetValue(oldLevel));
        World.Stamps.Set("sprk_document", Standalone, Sprk.Bff.Api.Services.Access.AccessInheritance.Column,
            new Sprk.Bff.Api.Services.Access.AccessInheritance([], false, oldLevel, false, null).Serialize());
        _fixture.User.OnPatch = (path, body) =>
        {
            World.Directory.ApplyPatch(path, body);
            if (path.Contains(Standalone.ToString("D"), StringComparison.OrdinalIgnoreCase))
                World.Stamps.Set("sprk_document", Standalone, "sprk_matter", MatterRef(NewMatter));
        };
    }

    [Theory]
    [InlineData(Standard, Restricted)]
    [InlineData(Restricted, Standard)]
    public async Task AnOrdinaryDocumentsOwnReFile_TakesTheAccessPermissionOfItsNewParent(int oldLevel, int newLevel)
    {
        // Must fire: before task 156c the tool's own re-file never refreshed it, so the document kept its old parent's value.
        OrdinaryDocumentBetween(oldLevel, newLevel);

        var result = await MoveAsync(Standalone);

        result.Success.Should().BeTrue(result.ErrorMessage);
        Held(World.Row(Standalone), "sprk_matter").Should().Be(NewMatter);
        World.StampedAccess("sprk_document", Standalone).Should().Be(newLevel, "an inherited value follows the new parent");
    }

    [Fact]
    public async Task B6_ADocumentNarrowedByHand_ReFiledByTheTool_ToAStandardMatter_StaysRestricted()
    {
        // Must not loosen: the tool's own re-file refreshes through the step, which keeps the document's own narrowing.
        OrdinaryDocumentBetween(Standard, Standard);
        World.NarrowedByHand(Standalone, OldMatter);

        var result = await MoveAsync(Standalone);

        result.Success.Should().BeTrue(result.ErrorMessage);
        Held(World.Row(Standalone), "sprk_matter").Should().Be(NewMatter);
        World.StampedAccess("sprk_document", Standalone).Should().Be(Restricted, "its own narrowing is never loosened");
        World.OwnNarrowingRecorded(Standalone).Should().Be(Restricted, "the own narrowing is still recorded");
        World.Stamps.AccessPermissionWrites.Should().NotContain(w => w.Table == "sprk_document" && w.Id == Standalone && w.Value != Restricted);
    }

    [Fact]
    public async Task B6_AnEmailAttachmentNarrowedByHand_MovedWithItsCommunicationByTheTool_StaysRestricted()
    {
        World.StandardDocuments();
        World.Stamps
            .Add("sprk_matter", OldMatter, ("sprk_accesspermission", new OptionSetValue(Standard)))
            .Add("sprk_matter", NewMatter, ("sprk_accesspermission", new OptionSetValue(Standard)));
        World.NarrowedByHand(Attachment, OldMatter);

        var result = await MoveAsync(Eml);

        result.Success.Should().BeTrue(result.ErrorMessage);
        Held(World.CommunicationRow, "sprk_regardingmatter").Should().Be(NewMatter, "the communication was re-filed");
        foreach (var document in EmailDocuments)
            Held(World.Row(document), "sprk_matter").Should().Be(NewMatter);
        World.StampedAccess("sprk_document", Attachment).Should().Be(Restricted, "its own narrowing is never loosened");
        World.OwnNarrowingRecorded(Attachment).Should().Be(Restricted);
        World.Stamps.AccessPermissionWrites.Should().NotContain(w => w.Table == "sprk_document" && w.Id == Attachment && w.Value != Restricted);
    }

    private void OrdinaryDocuments()
    {
        World.StandardDocuments();
        World.Document(Standalone, ("sprk_matter", MatterRef(OldMatter)));
        World.Document(OrdinaryParent, ("sprk_matter", MatterRef(OldMatter)));
    }

    private void ParentRefused(ToolResult result)
    {
        result.Success.Should().BeFalse();
        result.ErrorCode.Should().Be(Sprk.Bff.Api.Api.DocumentPutEmailRefile.IdentityLinkRefusedReasonCode, result.ErrorMessage);
        NamesNoCommunication(result);
        _fixture.User.Patches.Should().BeEmpty("nothing is written");
    }

    [Fact]
    public async Task ParentRule_AnOrdinaryDocumentToAnOrdinaryParent_KeepsTheToolsOwnPath()
    {
        OrdinaryDocuments();

        var result = await UpdateAsync(Standalone, FullRights, Lookup("sprk_parentdocument", "sprk_document", OrdinaryParent));

        result.Success.Should().BeTrue(result.ErrorMessage);
        Held(World.Row(Standalone), "sprk_parentdocument").Should().Be(OrdinaryParent);
    }

    [Theory]
    [InlineData("archive")]
    [InlineData("archive-child")]
    public async Task ParentRule_AnOrdinaryDocumentUnderAnEmailDocument_IsRefused(string which)
    {
        OrdinaryDocuments();

        ParentRefused(await UpdateAsync(
            Standalone, FullRights, Lookup("sprk_parentdocument", "sprk_document", which == "archive" ? Eml : SavedAttachment)));
        Held(World.Row(Standalone), "sprk_parentdocument").Should().BeNull();
    }

    [Theory]
    [InlineData("eml")]
    [InlineData("attachment")]
    [InlineData("saved-attachment")]
    public async Task ParentRule_AnEmailDocumentToAnyParent_IsRefused(string which)
    {
        OrdinaryDocuments();
        var document = which switch { "eml" => Eml, "attachment" => Attachment, _ => SavedAttachment };

        ParentRefused(await UpdateAsync(document, FullRights, Lookup("sprk_parentdocument", "sprk_document", OrdinaryParent)));
    }

    [Fact]
    public async Task ParentRule_AClassifierFault_IsRefused_NeverTheToolsOwnPath()
    {
        OrdinaryDocuments();
        World.AppOnly
            .Setup(e => e.RetrieveAsync("sprk_document", OrdinaryParent, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Test: Dataverse faulted."));

        ParentRefused(await UpdateAsync(Standalone, FullRights, Lookup("sprk_parentdocument", "sprk_document", OrdinaryParent)));
        _fixture.RouteReparents.Should().BeEmpty("the tool's own re-file never ran");
    }

    [Fact]
    public async Task ParentRule_AParentTheCallerMayNotFileUnder_AnswersTheToolsAppendToDenial_NotTheIdentityRefusal()
    {
        OrdinaryDocuments();
        _fixture.User.NoAppendTo.Add(Eml);

        var result = await UpdateAsync(Standalone, FullRights, Lookup("sprk_parentdocument", "sprk_document", Eml));

        result.Success.Should().BeFalse();
        result.ErrorCode.Should().Be(Sprk.Bff.Api.Infrastructure.Dataverse.DataverseUserClientErrorCodes.AccessDenied);
        result.ErrorMessage.Should().Be("You do not have permission to file this record under the sprk_document it names.");
        _fixture.User.Patches.Should().BeEmpty();
    }
    [Fact]
    public async Task A3_AParentTheCallerMayNotFileUnder_IsTheToolsAppendToDenial_AndTheGateIsNeverAsked()
    {
        // Uac-r2 review A3 (2026-12-15): the caller's AppendTo on the new parent answers BEFORE the gate, so the gate's app-only
        // reads (which differ for a hidden email archive, a hidden ordinary document and a missing row) never happen.
        OrdinaryDocuments();
        var missing = Guid.Parse("15615615-0000-4000-8000-000000000406");
        var messages = new List<string?>();
        foreach (var parent in new[] { Eml, OrdinaryParent, missing })
        {
            _fixture.User.NoAppendTo.Add(parent);
            World.AppOnly.Invocations.Clear();

            var result = await UpdateAsync(Standalone, FullRights, Lookup("sprk_parentdocument", "sprk_document", parent));

            result.Success.Should().BeFalse();
            result.ErrorCode.Should().Be(Sprk.Bff.Api.Infrastructure.Dataverse.DataverseUserClientErrorCodes.AccessDenied);
            messages.Add(result.ErrorMessage);
            World.AppOnly.Invocations
                .Where(i => i.Method.Name == nameof(IGenericEntityService.RetrieveAsync)
                            && i.Arguments.OfType<Guid>().Any(id => id == Standalone || id == parent))
                .Should().BeEmpty($"the gate is never asked about the document or its new parent ({parent})");
        }

        messages.Should().OnlyContain(m => m == "You do not have permission to file this record under the sprk_document it names.");
        _fixture.User.Patches.Should().BeEmpty();
    }
}
