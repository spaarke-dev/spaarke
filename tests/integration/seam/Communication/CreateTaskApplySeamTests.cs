using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Communication.Models;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.Seam.Communication;

/// <summary>
/// Seam tests for Job C APPLY (<see cref="CommunicationCreateTaskApplyService"/>, task 034 / FR-D5). Exercises the
/// security-critical create-task apply contract end-to-end across its module boundaries (caller resolver, Dataverse
/// generic entity seam, the blessed <see cref="IActionSeam"/> write core, envelope reader) with boundary mocks only
/// (ADR-038 — no <c>Mock&lt;HttpMessageHandler&gt;</c>, no class-under-test collaborator mocking). The properties
/// under test are non-negotiable: the task is CREATED via the facade and its FR-E5 fields are PATCHed UNDER THE
/// CONFIRMING USER'S impersonation (Path B, ADR-013), an unresolved caller fails closed (403), a non-create-task or
/// unverifiable-citation or already-resolved proposal is refused, and every successful apply writes exactly one
/// append-only audit row. Also covers Job C AD-HOC create (<see cref="CommunicationCreateTaskApplyService.CreateAdHocAsync"/>,
/// task 056b / FR-E5 "+ New task"): a reviewer-authored task (no proposal, no citation) is created via the SAME
/// facade + impersonated FR-E5 PATCH + ONE Applied audit row, supports create-and-complete inline, requires a subject
/// + regarding (422 otherwise), fails closed on an unresolved caller (403), and surfaces a post-create PATCH failure
/// loudly (422) while still auditing the create.
/// </summary>
public sealed class CreateTaskApplySeamTests
{
    private static readonly Guid CallerSystemUserId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid ReviewLogId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid CommunicationId = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid RegardingRecordId = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly Guid CreatedTaskId = Guid.Parse("55555555-5555-5555-5555-555555555555");
    private static readonly Guid AuditLogId = Guid.Parse("66666666-6666-6666-6666-666666666666");
    private static readonly Guid AssignedToUserId = Guid.Parse("77777777-7777-7777-7777-777777777777");

    private const string TargetEntity = "sprk_matter";
    private const string SentinelField = "__create_task__:abcd1234";
    private const string QuotedText = "file the discovery responses by September 1";
    private const string Body = "Counsel — please file the discovery responses by September 1. Thanks.";

    private const int ActionProposed = 100000001;
    private const int ActionApplied = 100000005;
    private const int ActionDismissed = 100000004;
    private const int ActorTypeHuman = 100000001;
    // Task 066 (D-28): the LIVE sprk_event.statuscode values (Spaarke.Dataverse.EventStatusCode), not the deprecated 0-7 set.
    private const int EventStatusOpen = 659490001;
    private const int EventStatusCompleted = 659490002;
    private const int EventStatusCancelled = 659490004;

    private readonly Mock<ICallerSystemUserResolver> _callerResolver = new(MockBehavior.Strict);
    private readonly Mock<IGenericEntityService> _generic = new(MockBehavior.Strict);
    private readonly Mock<IActionSeam> _actionSeam = new(MockBehavior.Strict);
    private readonly Mock<ICommunicationEnvelopeReader> _envelopeReader = new(MockBehavior.Strict);

    private string _bodyText = Body;
    private string _targetField = SentinelField;
    private string? _dueDate = "2026-09-01";
    private EntityCollection _reviewLogWalk = new(new List<Entity> { ProposedRow(SentinelField) });
    private bool _auditThrows;
    private CreateTaskResult _createResult = new(true, CreatedTaskId, null);

    /// <summary>The text of the email's attachments as the caller may read them; null = the caller may read none.</summary>
    private string? _attachmentText;
    private int _attachmentReads;

    private Task<CommunicationAttachmentTextResponse> ReadAttachments(Guid communicationId, CancellationToken ct)
    {
        communicationId.Should().Be(CommunicationId);
        _attachmentReads++;
        return Task.FromResult(new CommunicationAttachmentTextResponse
        {
            Attachments =
            [
                new() { AttachmentId = Guid.NewGuid(), FileName = "other.pdf", Extractable = true, Text = "Something else." },
                new() { AttachmentId = Guid.NewGuid(), FileName = "notice.pdf", Extractable = _attachmentText is not null, Text = _attachmentText },
            ],
        });
    }

    private static ApplyCreateTaskRequest DefaultRequest() => new()
    {
        BaseDate = new DateOnly(2026, 8, 1),
        FinalDueDate = new DateOnly(2026, 9, 15),
        StatusCode = EventStatusOpen,
        AssignedTo = AssignedToUserId,
    };

    private CommunicationCreateTaskApplyService BuildSut()
    {
        _callerResolver
            .Setup(r => r.ResolveAsync(It.IsAny<ClaimsPrincipal?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CallerSystemUserResolution.Resolved(CallerSystemUserId.ToString("D")));

        _generic
            .Setup(g => g.RetrieveAsync("sprk_emailreviewlog", ReviewLogId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => ProposedRow(_targetField, _dueDate));

        _generic
            .Setup(g => g.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_emailreviewlog"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _reviewLogWalk);

        _generic
            .Setup(g => g.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .Returns(() => _auditThrows
                ? Task.FromException<Guid>(new InvalidOperationException("audit store unavailable"))
                : Task.FromResult(AuditLogId));

        _actionSeam
            .Setup(s => s.CreateTaskAsync(It.IsAny<CreateTaskRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _createResult);

        _actionSeam
            .Setup(s => s.UpdateRecordAsync(It.IsAny<UpdateRecordRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UpdateRecordResult(true, new[] { "sprk_basedate", "sprk_finalduedate", "statuscode", "statecode" }, null));

        _envelopeReader
            .Setup(r => r.ReconstructEnvelopeAsync(CommunicationId, It.IsAny<CancellationToken>()))
            .Returns(() => Task.FromResult((new NormalizedMessage { Direction = CommunicationDirection.Incoming, Subject = "Discovery", BodyText = _bodyText }, new AssociationContext())));

        return new CommunicationCreateTaskApplyService(
            _callerResolver.Object, _generic.Object, _actionSeam.Object, _envelopeReader.Object,
            new Sprk.Bff.Api.Tests.TestInfrastructure.RecordOwnershipResolverDouble(),
            NullLogger<CommunicationCreateTaskApplyService>.Instance);
    }

    /// <summary>#4448: the apply step reads a STORED HTML email, rebuilt by the real <see cref="CommunicationService"/>.</summary>
    private void TheStoredEmailIsHtml(string html)
    {
        var stored = new Entity("sprk_communication", CommunicationId)
        {
            ["sprk_subject"] = "Weekly update",
            ["sprk_body"] = html,
            ["sprk_bodyformat"] = new OptionSetValue((int)BodyFormat.HTML),
        };
        var rows = new Mock<IGenericEntityService>();
        rows.Setup(r => r.RetrieveAsync("sprk_communication", CommunicationId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(stored);
        var service = Sprk.Bff.Api.Tests.Services.Communication.SuggestAssociationsTests.BuildService(rows.Object);
        _envelopeReader
            .Setup(r => r.ReconstructEnvelopeAsync(CommunicationId, It.IsAny<CancellationToken>()))
            .Returns((Guid id, CancellationToken ct) => service.ReconstructEnvelopeAsync(id, ct));
    }

    [Theory]
    [InlineData("__attach_action__:abcd1234")] // found in one attachment
    [InlineData(SentinelField)] // found in the email step, quoting an attachment
    public async Task ApplyAsync_WhenTheQuoteIsInAnAttachmentTheCallerMayRead_CreatesTheTask_AndClosesTheSameProposal(string targetField)
    {
        var sut = BuildSut();
        _targetField = targetField;
        _reviewLogWalk = new(new List<Entity> { ProposedRow(targetField) });
        _bodyText = "Please see the attached notice.";
        _attachmentText = "NOTICE\nPlease file the discovery\n responses by September 1.";

        await sut.ApplyAsync(ReviewLogId, DefaultRequest(), new ClaimsPrincipal(), ReadAttachments, CancellationToken.None);

        _actionSeam.Verify(s => s.CreateTaskAsync(
            It.Is<CreateTaskRequest>(r => r.Description!.Contains($"Provenance: source communication {CommunicationId:D};")),
            It.IsAny<CancellationToken>()), Times.Once);
        _generic.Verify(g => g.CreateAsync(
            It.Is<Entity>(e => e.LogicalName == "sprk_emailreviewlog" && (string)e["sprk_targetfield"] == targetField
                && ((OptionSetValue)e["sprk_action"]).Value == ActionApplied),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ApplyAsync_WhenTheProposalIsResolvedWhileTheAttachmentsAreRead_Returns409_AndCreatesNothing()
    {
        var sut = BuildSut();
        _targetField = "__attach_action__:abcd1234";
        _reviewLogWalk = new(new List<Entity> { ProposedRow(_targetField) });
        _bodyText = "Please see the attached notice.";
        _attachmentText = "Please file the discovery responses by September 1.";

        var act = () => sut.ApplyAsync(ReviewLogId, DefaultRequest(), new ClaimsPrincipal(), (id, ct) =>
        {
            _reviewLogWalk = new(new List<Entity>());
            return ReadAttachments(id, ct);
        }, CancellationToken.None);

        (await act.Should().ThrowAsync<SdapProblemException>()).Which.Code.Should().Be("PROPOSAL_ALREADY_RESOLVED");
        _actionSeam.Verify(s => s.CreateTaskAsync(It.IsAny<CreateTaskRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(null, "ATTACHMENT_UNREADABLE")] // the caller may not read it, or its text could not be taken
    [InlineData("Another text.", "CITATION_NOT_FOUND")]
    public async Task ApplyAsync_WhenNoReadableAttachmentHoldsTheQuote_Returns422_AndCreatesNothing(string? attachmentText, string code)
    {
        var sut = BuildSut();
        _targetField = "__attach_action__:abcd1234";
        _reviewLogWalk = new(new List<Entity> { ProposedRow(_targetField) });
        _bodyText = "Please see the attached notice.";
        _attachmentText = attachmentText;

        var act = () => sut.ApplyAsync(ReviewLogId, DefaultRequest(), new ClaimsPrincipal(), ReadAttachments, CancellationToken.None);

        (await act.Should().ThrowAsync<SdapProblemException>()).Which.Code.Should().Be(code);
        _actionSeam.Verify(s => s.CreateTaskAsync(It.IsAny<CreateTaskRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ApplyAsync_WhenTheEmailItselfHoldsTheQuote_ReadsNoAttachment()
    {
        await BuildSut().ApplyAsync(ReviewLogId, DefaultRequest(), new ClaimsPrincipal(), ReadAttachments, CancellationToken.None);

        _attachmentReads.Should().Be(0);
    }

    [Fact]
    public async Task ApplyAsync_WhenTheQuoteIsInTheBodyOfAStoredHtmlEmail_CreatesTheTask()
    {
        var sut = BuildSut();
        TheStoredEmailIsHtml("<html><body><p>Please <b>file</b> the discovery responses&nbsp;by <i>September 1</i></p></body></html>");

        await sut.ApplyAsync(ReviewLogId, DefaultRequest(), new ClaimsPrincipal(), ReadAttachments, CancellationToken.None);

        _actionSeam.Verify(s => s.CreateTaskAsync(It.IsAny<CreateTaskRequest>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ApplyAsync_WhenTheQuoteIsNotInTheStoredHtmlEmail_Refuses422AndNeverCreates()
    {
        var sut = BuildSut();
        TheStoredEmailIsHtml("<html><body><p>The discovery responses were filed.</p></body></html>");

        _attachmentText = "Another text."; // every attachment was read, and none holds the quote

        var act = () => sut.ApplyAsync(ReviewLogId, DefaultRequest(), new ClaimsPrincipal(), ReadAttachments, CancellationToken.None);

        (await act.Should().ThrowAsync<SdapProblemException>()).Which.Code.Should().Be("CITATION_NOT_FOUND");
        _actionSeam.Verify(s => s.CreateTaskAsync(It.IsAny<CreateTaskRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // (success) — the task is CREATED via the facade; its FR-E5 fields are PATCHed UNDER the confirming user's
    // impersonation (Path B); exactly one append-only Applied audit row is written (actor = the confirming human).
    [Fact]
    public async Task ApplyAsync_WhenConfirmedCreateTaskProposal_CreatesTaskThenPatchesUnderImpersonationAndWritesOneAuditRow()
    {
        var sut = BuildSut();
        CreateTaskRequest? created = null;
        UpdateRecordRequest? patched = null;
        _actionSeam
            .Setup(s => s.CreateTaskAsync(It.IsAny<CreateTaskRequest>(), It.IsAny<CancellationToken>()))
            .Callback<CreateTaskRequest, CancellationToken>((r, _) => created = r)
            .ReturnsAsync(new CreateTaskResult(true, CreatedTaskId, null));
        _actionSeam
            .Setup(s => s.UpdateRecordAsync(It.IsAny<UpdateRecordRequest>(), It.IsAny<CancellationToken>()))
            .Callback<UpdateRecordRequest, CancellationToken>((r, _) => patched = r)
            .ReturnsAsync(new UpdateRecordResult(true, new[] { "sprk_basedate", "sprk_finalduedate", "statuscode", "statecode" }, null));

        var result = await sut.ApplyAsync(ReviewLogId, DefaultRequest(), new ClaimsPrincipal(), ReadAttachments, CancellationToken.None);

        // The create went through the blessed write core with the extracted subject + the confirmed association +
        // the human-supplied owner. (App-only create is intentional — the facade exposes no impersonated create and
        // ADR-013 forbids widening it; the confirming user rides on ownerid + the PATCH + the audit row.)
        created.Should().NotBeNull();
        created!.Subject.Should().Be("Follow up on discovery");
        created.RegardingObjectType.Should().Be(TargetEntity);
        created.RegardingObjectId.Should().Be(RegardingRecordId);
        created.OwnerId.Should().Be(AssignedToUserId);
        created.ActingUserId.Should().Be(AssignedToUserId,
            "UAC-r2 task 152: the task is FOR the user the confirmer assigned it to — their linked contact names it");
        created.DueDate.Should().NotBeNull("the extracted deadline is carried to the created task");

        // The FR-E5 fields PATCH ran AS the confirming user (never app-only), against the newly-created sprk_event.
        patched.Should().NotBeNull();
        patched!.ImpersonateSystemUserId.Should().Be(CallerSystemUserId);
        patched.EntityLogicalName.Should().Be("sprk_event");
        patched.RecordId.Should().Be(CreatedTaskId);
        patched.FieldMappings.Should().Contain(m => m.Field == "sprk_basedate")
            .And.Contain(m => m.Field == "sprk_finalduedate")
            .And.Contain(m => m.Field == "statuscode" && m.Value == "659490001")
            .And.Contain(m => m.Field == "statecode" && m.Value == "0")
            .And.NotContain(m => m.Field == "sprk_eventstatus");

        // Exactly one append-only Applied audit row (actor = the confirming human), keyed by the sentinel so the
        // create-task proposal is closed.
        _generic.Verify(g => g.CreateAsync(
            It.Is<Entity>(e =>
                e.LogicalName == "sprk_emailreviewlog"
                && ((OptionSetValue)e["sprk_action"]).Value == ActionApplied
                && ((OptionSetValue)e["sprk_actortype"]).Value == ActorTypeHuman
                && (string)e["sprk_actor"] == CallerSystemUserId.ToString()
                && (string)e["sprk_targetfield"] == SentinelField),
            It.IsAny<CancellationToken>()),
            Times.Once);

        result.CreatedTaskId.Should().Be(CreatedTaskId);
        result.AuditLogId.Should().Be(AuditLogId);
        result.RegardingEntity.Should().Be(TargetEntity);
        result.RegardingRecordId.Should().Be(RegardingRecordId);
    }

    // No FR-E5 overrides supplied → the task is still created, but NO impersonated PATCH is issued (nothing to set),
    // and exactly one audit row is written.
    [Fact]
    public async Task ApplyAsync_WhenNoFieldOverrides_CreatesTaskWithoutPatchAndWritesOneAuditRow()
    {
        var sut = BuildSut();

        var result = await sut.ApplyAsync(ReviewLogId, request: null, new ClaimsPrincipal(), ReadAttachments, CancellationToken.None);

        _actionSeam.Verify(s => s.CreateTaskAsync(It.IsAny<CreateTaskRequest>(), It.IsAny<CancellationToken>()), Times.Once);
        _actionSeam.Verify(s => s.UpdateRecordAsync(It.IsAny<UpdateRecordRequest>(), It.IsAny<CancellationToken>()), Times.Never);
        _generic.Verify(g => g.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()), Times.Once);
        result.CreatedTaskId.Should().Be(CreatedTaskId);
    }

    // UAC-r2 task 152 (verifier round 1 item 8): with no assignee chosen, the task is FOR the confirming user.
    [Fact]
    public async Task ApplyAsync_WhenNoAssigneeChosen_TheConfirmingUserNamesTheTask()
    {
        var sut = BuildSut();
        CreateTaskRequest? created = null;
        _actionSeam
            .Setup(s => s.CreateTaskAsync(It.IsAny<CreateTaskRequest>(), It.IsAny<CancellationToken>()))
            .Callback<CreateTaskRequest, CancellationToken>((r, _) => created = r)
            .ReturnsAsync(new CreateTaskResult(true, CreatedTaskId, null));

        await sut.ApplyAsync(ReviewLogId, DefaultRequest() with { AssignedTo = null }, new ClaimsPrincipal(), ReadAttachments, CancellationToken.None);

        created!.OwnerId.Should().BeNull();
        created.ActingUserId.Should().Be(CallerSystemUserId);
    }

    // NEGATIVE — auth: an unresolved caller fails closed (403); nothing is ever created/patched/audited.
    [Fact]
    public async Task ApplyAsync_WhenCallerUnresolved_Returns403AndNeverWrites()
    {
        var sut = BuildSut();
        _callerResolver
            .Setup(r => r.ResolveAsync(It.IsAny<ClaimsPrincipal?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CallerSystemUserResolution.Unresolved("no oid"));

        var act = () => sut.ApplyAsync(ReviewLogId, DefaultRequest(), new ClaimsPrincipal(), ReadAttachments, CancellationToken.None);

        (await act.Should().ThrowAsync<SdapProblemException>()).Which.StatusCode.Should().Be(403);
        _actionSeam.Verify(s => s.CreateTaskAsync(It.IsAny<CreateTaskRequest>(), It.IsAny<CancellationToken>()), Times.Never);
        _generic.Verify(g => g.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // Task 066 F2-A: the field was renamed status -> statusCode. An old client's `status` (deprecated 0-7 vocabulary; its 1 and 2
    // are valid statuscodes too, so a value check cannot catch it) is refused 422 STATUS_FIELD_RETIRED before anything is read
    // or written; the new shape binds. The JSON goes through the same System.Text.Json web defaults the endpoint binds with.
    private static readonly System.Text.Json.JsonSerializerOptions WebJson = new(System.Text.Json.JsonSerializerDefaults.Web);

    [Theory]
    [InlineData("{\"status\":2}")]                       // old Completed = statuscode No Further Action
    [InlineData("{\"Status\":1,\"baseDate\":\"2026-08-01\"}") // old Open = statuscode Draft (any casing)
    ]
    public async Task ApplyAsync_WithTheRetiredStatusField_Refuses422_AndWritesNothing(string oldBody)
    {
        var sut = BuildSut();
        var request = System.Text.Json.JsonSerializer.Deserialize<ApplyCreateTaskRequest>(oldBody, WebJson);

        var act = () => sut.ApplyAsync(ReviewLogId, request, new ClaimsPrincipal(), ReadAttachments, CancellationToken.None);

        var ex = (await act.Should().ThrowAsync<SdapProblemException>()).Which;
        ex.StatusCode.Should().Be(422);
        ex.Code.Should().Be("STATUS_FIELD_RETIRED");
        _actionSeam.Verify(s => s.CreateTaskAsync(It.IsAny<CreateTaskRequest>(), It.IsAny<CancellationToken>()), Times.Never);
        _actionSeam.Verify(s => s.UpdateRecordAsync(It.IsAny<UpdateRecordRequest>(), It.IsAny<CancellationToken>()), Times.Never);
        _generic.Verify(g => g.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task CreateAdHocAsync_WithTheRetiredStatusField_Refuses422_AndWritesNothing()
    {
        var sut = BuildSut();
        var request = System.Text.Json.JsonSerializer.Deserialize<CreateAdHocTaskRequest>(
            "{\"subject\":\"x\",\"regardingEntity\":\"sprk_matter\",\"regardingRecordId\":\"" + Guid.NewGuid() + "\",\"status\":2}", WebJson)!;

        var act = () => sut.CreateAdHocAsync(CommunicationId, request, new ClaimsPrincipal(), CancellationToken.None);

        var ex = (await act.Should().ThrowAsync<SdapProblemException>()).Which;
        ex.StatusCode.Should().Be(422);
        ex.Code.Should().Be("STATUS_FIELD_RETIRED");
        _actionSeam.Verify(s => s.CreateTaskAsync(It.IsAny<CreateTaskRequest>(), It.IsAny<CancellationToken>()), Times.Never);
        _generic.Verify(g => g.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public void TheStatusCodeWireField_Binds_AndLeavesNoRetiredField()
    {
        var request = System.Text.Json.JsonSerializer.Deserialize<ApplyCreateTaskRequest>("{\"statusCode\":659490002}", WebJson)!;

        request.StatusCode.Should().Be(659490002);
        request.ExtensionData.Should().BeNull();
        CommunicationCreateTaskApplyService.RejectRetiredStatusField(request.ExtensionData); // does not throw
    }

    // NEGATIVE — wrong endpoint: a Job B field-update proposal (real targetfield, not the __create_task__ sentinel)
    // POSTed here is refused (422); nothing is created.
    [Fact]
    public async Task ApplyAsync_WhenProposalIsNotCreateTask_Refuses422AndNeverCreates()
    {
        _targetField = "sprk_closingdate"; // a Job B field-update row, not a create-task sentinel
        var sut = BuildSut();

        var act = () => sut.ApplyAsync(ReviewLogId, DefaultRequest(), new ClaimsPrincipal(), ReadAttachments, CancellationToken.None);

        (await act.Should().ThrowAsync<SdapProblemException>()).Which.StatusCode.Should().Be(422);
        _actionSeam.Verify(s => s.CreateTaskAsync(It.IsAny<CreateTaskRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // NEGATIVE — citation: a proposal whose cited text no longer exists in the message is refused (NFR-06); no task.
    [Fact]
    public async Task ApplyAsync_WhenCitedTextNoLongerExists_Refuses422AndNeverCreates()
    {
        _bodyText = "This message no longer contains the quoted sentence at all.";
        var sut = BuildSut();

        var act = () => sut.ApplyAsync(ReviewLogId, DefaultRequest(), new ClaimsPrincipal(), ReadAttachments, CancellationToken.None);

        (await act.Should().ThrowAsync<SdapProblemException>()).Which.StatusCode.Should().Be(422);
        _actionSeam.Verify(s => s.CreateTaskAsync(It.IsAny<CreateTaskRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // NEGATIVE — double-apply guard: a proposal already closed by a later terminal (Applied) row is refused (409);
    // no task is created and no second audit row is written (sequential re-apply protection).
    [Fact]
    public async Task ApplyAsync_WhenProposalAlreadyResolved_Refuses409AndNeverCreates()
    {
        var terminal = new Entity("sprk_emailreviewlog") { Id = Guid.NewGuid() };
        terminal["sprk_action"] = new OptionSetValue(ActionApplied);
        terminal["sprk_targetentity"] = TargetEntity;
        terminal["sprk_targetfield"] = SentinelField;
        _reviewLogWalk = new EntityCollection(new List<Entity> { ProposedRow(SentinelField), terminal });
        var sut = BuildSut();

        var act = () => sut.ApplyAsync(ReviewLogId, DefaultRequest(), new ClaimsPrincipal(), ReadAttachments, CancellationToken.None);

        (await act.Should().ThrowAsync<SdapProblemException>()).Which.StatusCode.Should().Be(409);
        _actionSeam.Verify(s => s.CreateTaskAsync(It.IsAny<CreateTaskRequest>(), It.IsAny<CancellationToken>()), Times.Never);
        _generic.Verify(g => g.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // NEGATIVE — degraded create: if the blessed write core reports a failed/degraded create, refuse (422) and write
    // NO audit row (nothing was mutated).
    [Fact]
    public async Task ApplyAsync_WhenCreateTaskDegraded_Refuses422AndWritesNoAuditRow()
    {
        _createResult = new CreateTaskResult(true, Guid.Empty, "Dataverse rejected the create");
        var sut = BuildSut();

        var act = () => sut.ApplyAsync(ReviewLogId, DefaultRequest(), new ClaimsPrincipal(), ReadAttachments, CancellationToken.None);

        (await act.Should().ThrowAsync<SdapProblemException>()).Which.StatusCode.Should().Be(422);
        _generic.Verify(g => g.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // NEGATIVE — deadline integrity (ADR-015): if the FR-E5 field PATCH fails AFTER the task was created, the failure
    // is surfaced loudly (422) — never a silent dropped deadline field — but the mutation IS audited (create + the
    // patch failure both recorded in the ONE Applied audit row before the 422).
    [Fact]
    public async Task ApplyAsync_WhenFieldPatchFails_Returns422ButStillWritesAuditRow()
    {
        var sut = BuildSut();
        _actionSeam
            .Setup(s => s.UpdateRecordAsync(It.IsAny<UpdateRecordRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UpdateRecordResult(false, Array.Empty<string>(), "statuscode: value '99' is not a valid option."));

        var act = () => sut.ApplyAsync(ReviewLogId, DefaultRequest(), new ClaimsPrincipal(), ReadAttachments, CancellationToken.None);

        (await act.Should().ThrowAsync<SdapProblemException>()).Which.StatusCode.Should().Be(422);
        _actionSeam.Verify(s => s.CreateTaskAsync(It.IsAny<CreateTaskRequest>(), It.IsAny<CancellationToken>()), Times.Once, "the task was created before the field PATCH");
        _generic.Verify(g => g.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()), Times.Once, "the create is audited even when the follow-on PATCH fails (no mutate-without-audit)");
    }

    // NEGATIVE — audit integrity: if the audit-row write fails AFTER the task was created, surface 500 (never a silent
    // mutate-without-audit). The create DID run — asserted by CreateTaskAsync running exactly once before the 500.
    [Fact]
    public async Task ApplyAsync_WhenAuditRowWriteFails_Returns500AfterTaskCreated()
    {
        _auditThrows = true;
        var sut = BuildSut();

        var act = () => sut.ApplyAsync(ReviewLogId, DefaultRequest(), new ClaimsPrincipal(), ReadAttachments, CancellationToken.None);

        (await act.Should().ThrowAsync<SdapProblemException>()).Which.StatusCode.Should().Be(500);
        _actionSeam.Verify(s => s.CreateTaskAsync(It.IsAny<CreateTaskRequest>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    private static CreateAdHocTaskRequest AdHocRequest() => new()
    {
        Subject = "Call the client about the filing",
        Description = "Follow up re: the September filing",
        RegardingEntity = TargetEntity,
        RegardingRecordId = RegardingRecordId,
        DueDate = new DateOnly(2026, 9, 1),
        BaseDate = new DateOnly(2026, 8, 1),
        FinalDueDate = new DateOnly(2026, 9, 15),
        StatusCode = EventStatusOpen,
        AssignedTo = AssignedToUserId,
    };

    // FR-E5 (task 056b) — AD-HOC: a reviewer-authored task (no proposal) is CREATED via the facade with the confirmed
    // record as the regarding, its FR-E5 fields PATCHed UNDER the confirming user's impersonation, and ONE append-only
    // Applied audit row written (marked ad-hoc via the __create_task__:adhoc sentinel). No proposal-load / citation /
    // open-walk is touched (asserted by the strict envelope-reader + RetrieveAsync mocks never being called).
    [Fact]
    public async Task CreateAdHocAsync_WhenValid_CreatesTaskPatchesUnderImpersonationAndWritesOneAdHocAuditRow()
    {
        var sut = BuildSut();
        CreateTaskRequest? created = null;
        UpdateRecordRequest? patched = null;
        _actionSeam
            .Setup(s => s.CreateTaskAsync(It.IsAny<CreateTaskRequest>(), It.IsAny<CancellationToken>()))
            .Callback<CreateTaskRequest, CancellationToken>((r, _) => created = r)
            .ReturnsAsync(new CreateTaskResult(true, CreatedTaskId, null));
        _actionSeam
            .Setup(s => s.UpdateRecordAsync(It.IsAny<UpdateRecordRequest>(), It.IsAny<CancellationToken>()))
            .Callback<UpdateRecordRequest, CancellationToken>((r, _) => patched = r)
            .ReturnsAsync(new UpdateRecordResult(true, new[] { "sprk_basedate", "sprk_finalduedate", "statuscode", "statecode" }, null));

        var result = await sut.CreateAdHocAsync(CommunicationId, AdHocRequest(), new ClaimsPrincipal(), CancellationToken.None);

        created.Should().NotBeNull();
        created!.Subject.Should().Be("Call the client about the filing");
        created.RegardingObjectType.Should().Be(TargetEntity);
        created.RegardingObjectId.Should().Be(RegardingRecordId);
        created.OwnerId.Should().Be(AssignedToUserId);
        created.ActingUserId.Should().Be(AssignedToUserId, "UAC-r2 task 152: the chosen assignee is who the task is FOR");

        patched.Should().NotBeNull();
        patched!.ImpersonateSystemUserId.Should().Be(CallerSystemUserId);
        patched.EntityLogicalName.Should().Be("sprk_event");
        patched.RecordId.Should().Be(CreatedTaskId);

        // Exactly one append-only Applied audit row (actor = the confirming human), marked ad-hoc via the sentinel.
        _generic.Verify(g => g.CreateAsync(
            It.Is<Entity>(e =>
                e.LogicalName == "sprk_emailreviewlog"
                && ((OptionSetValue)e["sprk_action"]).Value == ActionApplied
                && ((OptionSetValue)e["sprk_actortype"]).Value == ActorTypeHuman
                && (string)e["sprk_actor"] == CallerSystemUserId.ToString()
                && (string)e["sprk_targetfield"] == "__create_task__:adhoc"
                && ((string)e["sprk_aisuggestion"]).Contains("\"adhoc\":true")),
            It.IsAny<CancellationToken>()),
            Times.Once);

        // No proposal path was touched — ad-hoc has no proposal to load or citation to verify.
        _generic.Verify(g => g.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()), Times.Never);
        _envelopeReader.Verify(r => r.ReconstructEnvelopeAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);

        result.CreatedTaskId.Should().Be(CreatedTaskId);
        result.AuditLogId.Should().Be(AuditLogId);
        result.RegardingEntity.Should().Be(TargetEntity);
        result.RegardingRecordId.Should().Be(RegardingRecordId);
    }

    // FR-E5 (task 056b) — CREATE-AND-COMPLETE inline: status=Completed + completed date flow through the SAME
    // impersonated PATCH on the created task (no separate silent complete call).
    [Fact]
    public async Task CreateAdHocAsync_WhenCreateAndComplete_PatchesStatusCompletedAndCompletedDate()
    {
        var sut = BuildSut();
        UpdateRecordRequest? patched = null;
        _actionSeam
            .Setup(s => s.UpdateRecordAsync(It.IsAny<UpdateRecordRequest>(), It.IsAny<CancellationToken>()))
            .Callback<UpdateRecordRequest, CancellationToken>((r, _) => patched = r)
            .ReturnsAsync(new UpdateRecordResult(true, new[] { "statuscode", "statecode", "sprk_completeddate" }, null));

        var request = AdHocRequest() with { StatusCode = EventStatusCompleted, CompletedDate = new DateOnly(2026, 8, 7) };
        await sut.CreateAdHocAsync(CommunicationId, request, new ClaimsPrincipal(), CancellationToken.None);

        patched.Should().NotBeNull();
        patched!.FieldMappings.Should().Contain(m => m.Field == "statuscode" && m.Value == "659490002")
            .And.Contain(m => m.Field == "statecode" && m.Value == "0") // Completed is an ACTIVE status
            .And.Contain(m => m.Field == "sprk_completeddate");
        _generic.Verify(g => g.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    // UAC-r2 task 152 (verifier round 1 item 8): an ad-hoc task with no assignee is FOR the confirming user.
    [Fact]
    public async Task CreateAdHocAsync_WhenNoAssigneeChosen_TheConfirmingUserNamesTheTask()
    {
        var sut = BuildSut();
        CreateTaskRequest? created = null;
        _actionSeam
            .Setup(s => s.CreateTaskAsync(It.IsAny<CreateTaskRequest>(), It.IsAny<CancellationToken>()))
            .Callback<CreateTaskRequest, CancellationToken>((r, _) => created = r)
            .ReturnsAsync(new CreateTaskResult(true, CreatedTaskId, null));

        await sut.CreateAdHocAsync(CommunicationId, AdHocRequest() with { AssignedTo = null }, new ClaimsPrincipal(), CancellationToken.None);

        created!.ActingUserId.Should().Be(CallerSystemUserId);
    }

    // FR-E5 (task 056b) NEGATIVE — auth: an unresolved caller fails closed (403); nothing created/audited.
    [Fact]
    public async Task CreateAdHocAsync_WhenCallerUnresolved_Returns403AndNeverCreates()
    {
        var sut = BuildSut();
        _callerResolver
            .Setup(r => r.ResolveAsync(It.IsAny<ClaimsPrincipal?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CallerSystemUserResolution.Unresolved("no oid"));

        var act = () => sut.CreateAdHocAsync(CommunicationId, AdHocRequest(), new ClaimsPrincipal(), CancellationToken.None);

        (await act.Should().ThrowAsync<SdapProblemException>()).Which.StatusCode.Should().Be(403);
        _actionSeam.Verify(s => s.CreateTaskAsync(It.IsAny<CreateTaskRequest>(), It.IsAny<CancellationToken>()), Times.Never);
        _generic.Verify(g => g.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // FR-E5 (task 056b) NEGATIVE — a blank subject is refused (422); nothing created.
    [Fact]
    public async Task CreateAdHocAsync_WhenSubjectBlank_Refuses422AndNeverCreates()
    {
        var sut = BuildSut();
        var request = AdHocRequest() with { Subject = "   " };

        var act = () => sut.CreateAdHocAsync(CommunicationId, request, new ClaimsPrincipal(), CancellationToken.None);

        (await act.Should().ThrowAsync<SdapProblemException>()).Which.StatusCode.Should().Be(422);
        _actionSeam.Verify(s => s.CreateTaskAsync(It.IsAny<CreateTaskRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // FR-E5 (task 056b) NEGATIVE — a missing regarding is refused (422): an ad-hoc task must attach to the confirmed
    // record (NFR-10); it is never created record-less.
    [Fact]
    public async Task CreateAdHocAsync_WhenRegardingMissing_Refuses422AndNeverCreates()
    {
        var sut = BuildSut();
        var request = AdHocRequest() with { RegardingRecordId = null };

        var act = () => sut.CreateAdHocAsync(CommunicationId, request, new ClaimsPrincipal(), CancellationToken.None);

        (await act.Should().ThrowAsync<SdapProblemException>()).Which.StatusCode.Should().Be(422);
        _actionSeam.Verify(s => s.CreateTaskAsync(It.IsAny<CreateTaskRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // FR-E5 (task 056b) NEGATIVE — deadline integrity (ADR-015): a post-create FR-E5 PATCH failure is surfaced loudly
    // (422) — never a silent dropped field — but the create IS audited (create + failure in the ONE Applied row).
    [Fact]
    public async Task CreateAdHocAsync_WhenFieldPatchFails_Returns422ButStillWritesAuditRow()
    {
        var sut = BuildSut();
        _actionSeam
            .Setup(s => s.UpdateRecordAsync(It.IsAny<UpdateRecordRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UpdateRecordResult(false, Array.Empty<string>(), "statuscode: value '99' is not a valid option."));

        var act = () => sut.CreateAdHocAsync(CommunicationId, AdHocRequest(), new ClaimsPrincipal(), CancellationToken.None);

        (await act.Should().ThrowAsync<SdapProblemException>()).Which.StatusCode.Should().Be(422);
        _actionSeam.Verify(s => s.CreateTaskAsync(It.IsAny<CreateTaskRequest>(), It.IsAny<CancellationToken>()), Times.Once);
        _generic.Verify(g => g.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()), Times.Once, "the create is audited even when the follow-on PATCH fails");
    }

    // B2.2 UNDO — soft-cancels a just-created task (statuscode=Cancelled=659490004, statecode=Inactive) UNDER THE CALLER'S impersonation
    // (never app-only — impersonation gates the write to the caller, so there is no "cancel any event by id" hole),
    // and writes ONE append-only compensating (Dismissed) audit row tying the cancel to the communication.
    [Fact]
    public async Task UndoCreateTaskAsync_WhenCalled_SoftCancelsEventUnderImpersonationAndWritesOneAuditRow()
    {
        var sut = BuildSut();
        UpdateRecordRequest? cancelled = null;
        _actionSeam
            .Setup(s => s.UpdateRecordAsync(It.IsAny<UpdateRecordRequest>(), It.IsAny<CancellationToken>()))
            .Callback<UpdateRecordRequest, CancellationToken>((r, _) => cancelled = r)
            .ReturnsAsync(new UpdateRecordResult(true, new[] { "statuscode", "statecode" }, null));

        var result = await sut.UndoCreateTaskAsync(CommunicationId, CreatedTaskId, new ClaimsPrincipal(), CancellationToken.None);

        cancelled.Should().NotBeNull();
        cancelled!.ImpersonateSystemUserId.Should().Be(CallerSystemUserId);
        cancelled.EntityLogicalName.Should().Be("sprk_event");
        cancelled.RecordId.Should().Be(CreatedTaskId);
        cancelled.FieldMappings.Should().HaveCount(2)
            .And.Contain(m => m.Field == "statuscode" && m.Type == ActionFieldType.Number && m.Value == "659490004")
            .And.Contain(m => m.Field == "statecode" && m.Type == ActionFieldType.Number && m.Value == "1");

        // Exactly one append-only compensating audit row (Dismissed, actor = the caller), tying the cancel to the
        // communication + the cancelled task via a distinct sentinel field (never collides with a proposal open-walk).
        _generic.Verify(g => g.CreateAsync(
            It.Is<Entity>(e =>
                e.LogicalName == "sprk_emailreviewlog"
                && ((OptionSetValue)e["sprk_action"]).Value == ActionDismissed
                && ((OptionSetValue)e["sprk_actortype"]).Value == ActorTypeHuman
                && (string)e["sprk_actor"] == CallerSystemUserId.ToString()
                && ((EntityReference)e["sprk_communication"]).Id == CommunicationId
                && (string)e["sprk_targetentity"] == "sprk_event"
                && (string)e["sprk_targetrecordid"] == CreatedTaskId.ToString()
                && (string)e["sprk_targetfield"] == "__undo_task__"),
            It.IsAny<CancellationToken>()),
            Times.Once);

        result.TaskId.Should().Be(CreatedTaskId);
        result.NewStatus.Should().Be(EventStatusCancelled);
    }

    // B2.2 UNDO NEGATIVE — auth: an unresolved caller fails closed (403); no cancel write + no audit row run.
    [Fact]
    public async Task UndoCreateTaskAsync_WhenCallerUnresolved_Returns403AndNeverWrites()
    {
        var sut = BuildSut();
        _callerResolver
            .Setup(r => r.ResolveAsync(It.IsAny<ClaimsPrincipal?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CallerSystemUserResolution.Unresolved("no oid"));

        var act = () => sut.UndoCreateTaskAsync(CommunicationId, CreatedTaskId, new ClaimsPrincipal(), CancellationToken.None);

        (await act.Should().ThrowAsync<SdapProblemException>()).Which.StatusCode.Should().Be(403);
        _actionSeam.Verify(s => s.UpdateRecordAsync(It.IsAny<UpdateRecordRequest>(), It.IsAny<CancellationToken>()), Times.Never);
        _generic.Verify(g => g.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // B2.2 UNDO NEGATIVE — a failed cancel write (caller lacks access to the event, or it no longer exists) surfaces
    // 422, and NO audit row is written (nothing was mutated).
    [Fact]
    public async Task UndoCreateTaskAsync_WhenWriteFails_Returns422AndWritesNoAuditRow()
    {
        var sut = BuildSut();
        _actionSeam
            .Setup(s => s.UpdateRecordAsync(It.IsAny<UpdateRecordRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UpdateRecordResult(false, Array.Empty<string>(), "no access"));

        var act = () => sut.UndoCreateTaskAsync(CommunicationId, CreatedTaskId, new ClaimsPrincipal(), CancellationToken.None);

        (await act.Should().ThrowAsync<SdapProblemException>()).Which.StatusCode.Should().Be(422);
        _generic.Verify(g => g.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // #4448: a task with no due date found in a sent message waits for approval, so an undated proposal must be approvable.
    [Fact]
    public async Task ApplyAsync_ForAnUndatedProposal_CreatesTheTaskWithoutADueDate()
    {
        _dueDate = null;
        var sut = BuildSut();

        await sut.ApplyAsync(ReviewLogId, DefaultRequest(), new ClaimsPrincipal(), ReadAttachments, CancellationToken.None);

        _actionSeam.Verify(s => s.CreateTaskAsync(
            It.Is<CreateTaskRequest>(r => r.Subject == "Follow up on discovery" && r.DueDate == null),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    // B2.2 UNDO NEGATIVE — audit integrity: if the compensating audit write fails AFTER the cancel, surface 500
    // (never a silent mutate-without-audit). The cancel write DID run once before the failure.
    [Fact]
    public async Task UndoCreateTaskAsync_WhenAuditRowWriteFails_Returns500AfterCancel()
    {
        _auditThrows = true;
        var sut = BuildSut();

        var act = () => sut.UndoCreateTaskAsync(CommunicationId, CreatedTaskId, new ClaimsPrincipal(), CancellationToken.None);

        (await act.Should().ThrowAsync<SdapProblemException>()).Which.StatusCode.Should().Be(500);
        _actionSeam.Verify(s => s.UpdateRecordAsync(It.IsAny<UpdateRecordRequest>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    private static Entity ProposedRow(string targetField, string? dueDate = "2026-09-01")
    {
        var row = new Entity("sprk_emailreviewlog") { Id = ReviewLogId };
        row["sprk_communication"] = new EntityReference("sprk_communication", CommunicationId);
        row["sprk_action"] = new OptionSetValue(ActionProposed);
        row["sprk_targetentity"] = TargetEntity;
        row["sprk_targetrecordid"] = RegardingRecordId.ToString();
        row["sprk_targetfield"] = targetField;
        row["sprk_confidence"] = 0.85m;
        row["sprk_aisuggestion"] = SuggestionJson(dueDate);
        return row;
    }

    private static string SuggestionJson(string? dueDate) => JsonSerializer.Serialize(new
    {
        kind = "create-task",
        subject = "Follow up on discovery",
        description = "Prepare and file discovery responses",
        dueDate,
        regardingObjectType = TargetEntity,
        regardingObjectId = RegardingRecordId,
        citation = new { source = "body", locator = "body: sentence 1", quotedText = QuotedText },
        reason = "the email asks counsel to file discovery",
        confidence = 0.85,
        requireConfirm = true,
    });
}
