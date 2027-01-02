using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Access;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Services.Intake;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Communication;

/// <summary>
/// Behavior of the FR-17 ranked-exceptions queue-feed (task 032). Mirrors
/// <see cref="CommunicationThreadReadServiceTests"/>'s boundary-mock shape (ADR-038): the impersonated
/// <c>sprk_communications</c> read (<see cref="IImpersonatedCommunicationQuery"/>) and the caller resolver are
/// mocked; the REAL <see cref="CommunicationAccessFilter"/> runs (pure, cheap). The <c>sprk_emailreviewlog</c>
/// proposal read (<see cref="IGenericEntityService"/>) is mocked the same way task 030's seam tests model it.
/// </summary>
public class CommunicationQueueFeedServiceTests
{
    private static readonly Guid CallerSystemUserId = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private const string CommunicationSet = "sprk_communications";
    private const int PrivilegeNone = 100000000;

    // As-built sprk_emailreviewlog.sprk_action option-set integers (task 012 verification; mirrors the
    // production constants in CommunicationQueueFeedService / CommunicationEnrichmentService).
    private const int ActionProposed = 100000001;
    private const int ActionApproved = 100000002;
    private const int ActionDismissed = 100000004;
    private const int ActionApplied = 100000005;

    private readonly Mock<IImpersonatedCommunicationQuery> _query = new(MockBehavior.Strict);
    private readonly Mock<ICallerSystemUserResolver> _resolver = new();
    private readonly Mock<ISystemUserIdentityResolver> _identity = new();
    private readonly Mock<IGenericEntityService> _entityService = new(MockBehavior.Strict);

    private CommunicationQueueFeedService Sut(bool isExternalCaller = false)
    {
        _resolver
            .Setup(r => r.ResolveAsync(It.IsAny<ClaimsPrincipal?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CallerSystemUserResolution.Resolved(CallerSystemUserId.ToString("D")));
        _identity
            .Setup(i => i.IsExternalAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(isExternalCaller);

        return new CommunicationQueueFeedService(
            _query.Object,
            new CommunicationAccessFilter(Mock.Of<ILogger<CommunicationAccessFilter>>()),
            _resolver.Object,
            _identity.Object,
            _entityService.Object,
            Mock.Of<ILogger<CommunicationQueueFeedService>>());
    }

    private static ClaimsPrincipal Caller() =>
        new(new ClaimsIdentity(new[] { new Claim("oid", Guid.NewGuid().ToString()) }, "test"));

    private static readonly Guid OpenThread = Guid.Parse("0a0a0a0a-0000-0000-0000-000000000001");
    private static readonly Guid PrivateThread = Guid.Parse("0a0a0a0a-0000-0000-0000-000000000002");
    private static readonly Guid BlankThread = Guid.Parse("0a0a0a0a-0000-0000-0000-000000000003");
    private const int PrivacyOpen = 100000000;
    private const int PrivacyPrivate = 100000001;
    private string _lastCandidateSelect = string.Empty;
    private string _lastCandidateQuery = string.Empty;

    private void SetupCandidates(params Dictionary<string, JsonElement>[] rows) =>
        _query.Setup(q => q.QueryAsync(
                  CommunicationSet, It.Is<string>(odata => !odata.Contains("sprk_attachmentcount")), CallerSystemUserId, It.IsAny<CancellationToken>()))
              .Callback<string, string, Guid, CancellationToken>((_, odata, _, _) => (_lastCandidateSelect, _lastCandidateQuery) = (odata.Split('&')[0], odata))
              .ReturnsAsync(rows);

    /// <summary>Answers the impersonated batched thread-privacy read for the listed threads (a null privacy = no value).</summary>
    private void SetupThreadPrivacy(params (Guid Id, int? Privacy)[] threads) =>
        _query.Setup(q => q.QueryAsync("sprk_communicationthreads", It.IsAny<string>(), CallerSystemUserId, It.IsAny<CancellationToken>()))
              .ReturnsAsync((string _, string odata, Guid _, CancellationToken _) => threads
                  .Where(t => odata.Contains(t.Id.ToString()))
                  .Select(t =>
                  {
                      var row = new Dictionary<string, JsonElement> { ["sprk_communicationthreadid"] = El(t.Id.ToString()) };
                      if (t.Privacy is { } p) row["sprk_privacystate"] = El(p);
                      return row;
                  })
                  .ToList());

    private void SetupReviewLog(params Entity[] rows) =>
        _entityService
            .Setup(s => s.RetrieveMultipleAsync(
                It.Is<QueryExpression>(q => q.EntityName == "sprk_emailreviewlog"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection(rows.ToList()));

    // ─────────────────────────── (a) ranked feed: pending proposal + Suggested/Ambiguous associations ──────

    [Fact]
    public async Task GetQueueFeedAsync_ScopeWithProposalAndAssociationExceptions_ReturnsBothKindsExcludingResolved()
    {
        var suggestedId = Guid.NewGuid();
        var ambiguousId = Guid.NewGuid();
        var resolvedNoProposalId = Guid.NewGuid(); // Resolved + no open proposal — must NOT appear
        var proposalCommId = Guid.NewGuid(); // Resolved BUT carries an open Job B proposal — must appear as pending-proposal

        SetupCandidates(
            CandidateRow(suggestedId, "Suggested email", AssociationStatusCodes.Suggested, priority: 100000001, riConfidence: 0.7),
            CandidateRow(ambiguousId, "Ambiguous email", AssociationStatusCodes.Ambiguous, priority: 100000000, riConfidence: 0.9),
            CandidateRow(resolvedNoProposalId, "Resolved email", AssociationStatusCodes.Resolved, priority: 100000002, riConfidence: 0.5),
            CandidateRow(proposalCommId, "Proposal email", AssociationStatusCodes.Resolved, priority: 100000001, riConfidence: 0.6));

        SetupReviewLog(ProposedRow(
            proposalCommId, "sprk_matter", "sprk_closingdate", confidence: 0.9m,
            suggestionJson: """
                {"fieldType":"DateTime","oldValue":"2026-01-01","newValue":"2026-08-15",
                 "citation":{"source":"body","locator":"body: sentence 1","quotedText":"moved to August 15"},
                 "reason":"date change","requireConfirm":true,"privilegeFlagged":false}
                """));

        var result = await Sut().GetQueueFeedAsync(regarding: null, top: null, Caller(), CancellationToken.None);

        result.Items.Should().HaveCount(3);
        result.Items.Select(i => i.CommunicationId).Should().Contain(new[] { suggestedId, ambiguousId, proposalCommId });
        result.Items.Select(i => i.CommunicationId).Should().NotContain(resolvedNoProposalId);

        var proposalItem = result.Items.Single(i => i.CommunicationId == proposalCommId);
        proposalItem.Kind.Should().Be(QueueFeedItemKinds.PendingProposal);
        proposalItem.AssociationStatus.Should().BeNull();
        proposalItem.TargetEntity.Should().Be("sprk_matter");
        proposalItem.TargetField.Should().Be("sprk_closingdate");
        proposalItem.OldValue.Should().Be("2026-01-01");
        proposalItem.NewValue.Should().Be("2026-08-15");
        proposalItem.CitationQuotedText.Should().Be("moved to August 15");
        proposalItem.RequireConfirm.Should().BeTrue();

        var ambiguousItem = result.Items.Single(i => i.CommunicationId == ambiguousId);
        ambiguousItem.Kind.Should().Be(QueueFeedItemKinds.AssociationException);
        ambiguousItem.AssociationStatus.Should().Be("Ambiguous");
        ambiguousItem.ReviewLogId.Should().BeNull();

        var suggestedItem = result.Items.Single(i => i.CommunicationId == suggestedId);
        suggestedItem.AssociationStatus.Should().Be("Suggested");
    }

    [Fact]
    public async Task GetQueueFeedAsync_ProposedRowWithLaterTerminalRow_IsExcludedAsClosed()
    {
        // The "open" definition (030): a Proposed row with a LATER terminal row (Approved/Applied/Dismissed/
        // Overriden) for the same (communication, targetEntity, targetField) is CLOSED — must not surface.
        var commId = Guid.NewGuid();
        SetupCandidates(CandidateRow(commId, "Closed proposal email", AssociationStatusCodes.Resolved, priority: 100000001, riConfidence: 0.6));

        // Chronological order: Proposed opens, Approved closes it (mock supplies rows already createdon-ascending,
        // matching what the real AddOrder(createdon, Ascending) query would return).
        SetupReviewLog(
            ProposedRow(commId, "sprk_matter", "sprk_closingdate", confidence: 0.9m, suggestionJson: "{}", createdOn: new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc)),
            TerminalRow(commId, "sprk_matter", "sprk_closingdate", ActionApproved, createdOn: new DateTime(2026, 7, 2, 0, 0, 0, DateTimeKind.Utc)));

        var result = await Sut().GetQueueFeedAsync(regarding: null, top: null, Caller(), CancellationToken.None);

        result.Items.Should().BeEmpty("the proposal was approved (closed) after being proposed — it is no longer open");
    }

    [Fact]
    public async Task GetQueueFeedAsync_ReProposedAfterDismissal_ReopensAsPending()
    {
        // A NEW Proposed row after a Dismissed terminal row (append-only re-propose) re-opens the tuple.
        var commId = Guid.NewGuid();
        SetupCandidates(CandidateRow(commId, "Re-proposed email", AssociationStatusCodes.Resolved, priority: 100000001, riConfidence: 0.6));

        SetupReviewLog(
            ProposedRow(commId, "sprk_matter", "sprk_closingdate", confidence: 0.8m, suggestionJson: "{\"newValue\":\"2026-08-01\"}", createdOn: new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc)),
            TerminalRow(commId, "sprk_matter", "sprk_closingdate", ActionDismissed, createdOn: new DateTime(2026, 7, 2, 0, 0, 0, DateTimeKind.Utc)),
            ProposedRow(commId, "sprk_matter", "sprk_closingdate", confidence: 0.95m, suggestionJson: "{\"newValue\":\"2026-08-15\"}", createdOn: new DateTime(2026, 7, 3, 0, 0, 0, DateTimeKind.Utc)));

        var result = await Sut().GetQueueFeedAsync(regarding: null, top: null, Caller(), CancellationToken.None);

        var item = result.Items.Should().ContainSingle().Which;
        item.Kind.Should().Be(QueueFeedItemKinds.PendingProposal);
        item.NewValue.Should().Be("2026-08-15", "the re-proposed (latest, currently-open) row must win, not the dismissed one");
    }

    // ─────────────────────────── (b) ranking reuses existing priority + RI-confidence (no 2nd scheme) ─────

    [Fact]
    public async Task GetQueueFeedAsync_RanksByExistingTriagePriorityThenRiConfidence_NoSecondScheme()
    {
        var urgentId = Guid.NewGuid();
        var highId = Guid.NewGuid();
        var mediumId = Guid.NewGuid();

        SetupCandidates(
            // Deliberately supplied out of urgency order, and the Medium item has the HIGHEST riconfidence, to
            // prove priority (the existing signal) is the primary key and riconfidence is only the tiebreaker —
            // not a recomputed/blended second score.
            CandidateRow(mediumId, "Medium", AssociationStatusCodes.Suggested, priority: 100000002, riConfidence: 0.95),
            CandidateRow(urgentId, "Urgent", AssociationStatusCodes.Suggested, priority: 100000000, riConfidence: 0.10),
            CandidateRow(highId, "High", AssociationStatusCodes.Suggested, priority: 100000001, riConfidence: 0.50));
        SetupReviewLog(); // no proposals in scope

        var result = await Sut().GetQueueFeedAsync(regarding: null, top: null, Caller(), CancellationToken.None);

        result.Items.Select(i => i.CommunicationId).Should().ContainInOrder(urgentId, highId, mediumId);

        // The values ride through UNCHANGED off the already-persisted row — no re-scoring, no new formula (D-08).
        var urgentItem = result.Items.Single(i => i.CommunicationId == urgentId);
        urgentItem.TriagePriority.Should().Be(100000000);
        urgentItem.RiConfidence.Should().Be(0.10);
    }

    [Fact]
    public async Task GetQueueFeedAsync_PendingProposalItem_RanksOnParentCommunicationSignalsNotItsOwnConfidence()
    {
        // D-08: a pending-proposal item's rank inputs are the PARENT communication's triage priority + RI-confidence
        // — never its own extraction confidence (sprk_confidence), which is display-only (ProposalConfidence).
        var commId = Guid.NewGuid();
        SetupCandidates(CandidateRow(commId, "Low priority but proposal", AssociationStatusCodes.Resolved, priority: 100000003, riConfidence: 0.2));
        SetupReviewLog(ProposedRow(commId, "sprk_matter", "sprk_closingdate", confidence: 0.99m, suggestionJson: "{}"));

        var result = await Sut().GetQueueFeedAsync(regarding: null, top: null, Caller(), CancellationToken.None);

        var item = result.Items.Should().ContainSingle().Which;
        item.TriagePriority.Should().Be(100000003, "the rank input is the PARENT communication's priority");
        item.RiConfidence.Should().Be(0.2, "the rank input is the PARENT communication's RI-confidence");
        item.ProposalConfidence.Should().Be(0.99, "the proposal's own confidence is exposed for display only");
    }

    // ─────────────────────────── (c) NEGATIVE: no over-disclosure ─────────────────────────────────────────

    [Fact]
    public async Task GetQueueFeedAsync_InternalOnlyCommunicationForExternalCaller_IsAbsentFromFeedEvenWithAnOpenProposal()
    {
        // The SAME shared CommunicationAccessFilter every other communication read uses: an sprk_isinternalonly
        // row is hidden from a non-internal (external) caller. The proposal riding on that hidden communication
        // must ALSO be absent — a caller who cannot see the communication must not see a proposal about it either.
        var hiddenId = Guid.NewGuid();
        var visibleId = Guid.NewGuid();

        SetupCandidates(
            CandidateRow(hiddenId, "Internal-only email", AssociationStatusCodes.Suggested, priority: 100000000, riConfidence: 0.9, internalOnly: true),
            CandidateRow(visibleId, "Visible email", AssociationStatusCodes.Suggested, priority: 100000001, riConfidence: 0.5,
                threadId: OpenThread));
        SetupThreadPrivacy((OpenThread, PrivacyOpen));
        SetupReviewLog(ProposedRow(hiddenId, "sprk_matter", "sprk_closingdate", confidence: 0.9m, suggestionJson: "{}"));

        var result = await Sut(isExternalCaller: true).GetQueueFeedAsync(regarding: null, top: null, Caller(), CancellationToken.None);

        result.Items.Should().ContainSingle();
        result.Items.Single().CommunicationId.Should().Be(visibleId);
        result.Items.Select(i => i.CommunicationId).Should().NotContain(hiddenId);
    }

    [Fact]
    public async Task GetQueueFeedAsync_ExternalCaller_SeesOnlyItemsInAnExplicitlyOpenThread_D7()
    {
        // Owner decision D7 (task 065 fix round 5): a non-internal caller sees a row only when its thread reads EXPLICITLY
        // Open at read time: a Private thread, a thread with no privacy value, an unreadable thread and no thread all hide it.
        var inOpen = Guid.NewGuid();
        var inPrivate = Guid.NewGuid();
        var inBlank = Guid.NewGuid();
        var inUnreadable = Guid.NewGuid();
        var noThread = Guid.NewGuid();

        SetupCandidates(
            CandidateRow(inOpen, "Open", AssociationStatusCodes.Suggested, 100000001, 0.5, threadId: OpenThread),
            CandidateRow(inPrivate, "Private", AssociationStatusCodes.Suggested, 100000001, 0.5, threadId: PrivateThread),
            CandidateRow(inBlank, "No value", AssociationStatusCodes.Suggested, 100000001, 0.5, threadId: BlankThread),
            CandidateRow(inUnreadable, "Unreadable", AssociationStatusCodes.Suggested, 100000001, 0.5, threadId: Guid.NewGuid()),
            CandidateRow(noThread, "No thread", AssociationStatusCodes.Suggested, 100000001, 0.5));
        SetupThreadPrivacy((OpenThread, PrivacyOpen), (PrivateThread, PrivacyPrivate), (BlankThread, null));
        SetupReviewLog();

        var result = await Sut(isExternalCaller: true).GetQueueFeedAsync(regarding: null, top: null, Caller(), CancellationToken.None);

        result.Items.Select(i => i.CommunicationId).Should().Equal(inOpen);
        // The thread lookup is selected for an external caller only (an internal caller's query is unchanged).
        _lastCandidateSelect.Should().Contain("_sprk_communicationthread_value");
    }

    [Fact]
    public async Task GetQueueFeedAsync_InternalCaller_StillSeesItemsInAPrivateThread_AndReadsNoThread()
    {
        var inPrivate = Guid.NewGuid();
        SetupCandidates(CandidateRow(inPrivate, "Private", AssociationStatusCodes.Suggested, 100000001, 0.5, threadId: PrivateThread));
        SetupReviewLog();

        var result = await Sut().GetQueueFeedAsync(regarding: null, top: null, Caller(), CancellationToken.None);

        result.Items.Select(i => i.CommunicationId).Should().Equal(inPrivate);
        _lastCandidateSelect.Should().NotContain("_sprk_communicationthread_value");
        // _query is strict: any thread read would have thrown.
    }

    [Fact]
    public async Task GetQueueFeedAsync_UnresolvedCaller_ThrowsForbiddenAndNeverQueries()
    {
        _resolver
            .Setup(r => r.ResolveAsync(It.IsAny<ClaimsPrincipal?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CallerSystemUserResolution.Unresolved("no-matching-systemuser"));

        var sut = new CommunicationQueueFeedService(
            _query.Object,
            new CommunicationAccessFilter(Mock.Of<ILogger<CommunicationAccessFilter>>()),
            _resolver.Object,
            _identity.Object,
            _entityService.Object,
            Mock.Of<ILogger<CommunicationQueueFeedService>>());

        var act = () => sut.GetQueueFeedAsync(regarding: null, top: null, Caller(), CancellationToken.None);

        (await act.Should().ThrowAsync<SdapProblemException>()).Which.StatusCode.Should().Be(403);
        _query.Verify(q => q.QueryAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()),
            Times.Never, "an unresolved caller must never issue a query (fail closed, no app-only fallback)");
    }

    // ─────────────────────────── (d) dual-use DTO — one shape, no surface fork ────────────────────────────

    [Fact]
    public void QueueFeedItem_DualUseShape_ExposesBothAssociationAndProposalFieldGroupsOnOneType()
    {
        // D-10: ONE dual-use DTO both r5 surfaces render — Kind discriminates which group of fields is populated,
        // but both groups live on the SAME record type (no per-kind subtype / no surface fork).
        var propertyNames = typeof(QueueFeedItem).GetProperties().Select(p => p.Name).ToList();

        propertyNames.Should().Contain(new[] { "Kind", "AssociationStatus" }); // association-exception fields
        propertyNames.Should().Contain(new[]
        {
            "ReviewLogId", "TargetEntity", "TargetField", "OldValue", "NewValue", "ProposalConfidence",
        }); // pending-proposal fields
        propertyNames.Should().Contain(new[] { "TriagePriority", "RiConfidence" }); // shared ranking inputs
    }

    [Fact]
    public async Task GetQueueFeedAsync_AssociationExceptionAndPendingProposal_ShareOneListOfTheSameRuntimeType()
    {
        var associationId = Guid.NewGuid();
        var proposalId = Guid.NewGuid();
        SetupCandidates(
            CandidateRow(associationId, "Suggested", AssociationStatusCodes.Suggested, priority: 100000000, riConfidence: 0.9),
            CandidateRow(proposalId, "Resolved w/ proposal", AssociationStatusCodes.Resolved, priority: 100000001, riConfidence: 0.6));
        SetupReviewLog(ProposedRow(proposalId, "sprk_matter", "sprk_closingdate", confidence: 0.9m, suggestionJson: "{}"));

        var result = await Sut().GetQueueFeedAsync(regarding: null, top: null, Caller(), CancellationToken.None);

        result.Items.Should().HaveCount(2);
        result.Items.Should().AllBeOfType<QueueFeedItem>();
        result.Items.Select(i => i.Kind).Should().BeEquivalentTo(new[]
        {
            QueueFeedItemKinds.AssociationException, QueueFeedItemKinds.PendingProposal,
        });
    }

    // ─────────────────────────── (e) create-task discriminator (task 034 / FR-D5) ────────────────────────

    [Fact]
    public async Task GetQueueFeedAsync_OpenCreateTaskProposal_EmitsCreateTaskItemWithTaskFields()
    {
        // A Job C create-task proposal is an OPEN Proposed row keyed by the __create_task__ sentinel targetfield. It
        // must surface as Kind="create-task" with the extracted task name/description/due-date, the regarding record
        // (sprk_targetentity/sprk_targetrecordid) carried through, and the sentinel NOT surfaced as a real field.
        var commId = Guid.NewGuid();
        SetupCandidates(CandidateRow(commId, "Discovery email", AssociationStatusCodes.Resolved, priority: 100000001, riConfidence: 0.6));

        SetupReviewLog(ProposedRow(
            commId, "sprk_matter", "__create_task__:abcd1234", confidence: 0.8m,
            suggestionJson: """
                {"kind":"create-task","subject":"Follow up on discovery","description":"Prepare and file discovery responses",
                 "dueDate":"2026-09-01","regardingObjectType":"sprk_matter",
                 "citation":{"source":"body","locator":"body: sentence 2","quotedText":"file discovery"},
                 "reason":"the email asks counsel to file discovery","confidence":0.8,"requireConfirm":true}
                """));

        var result = await Sut().GetQueueFeedAsync(regarding: null, top: null, Caller(), CancellationToken.None);

        var item = result.Items.Should().ContainSingle().Which;
        item.Kind.Should().Be(QueueFeedItemKinds.CreateTask);
        item.TaskName.Should().Be("Follow up on discovery");
        item.TaskDescription.Should().Be("Prepare and file discovery responses");
        item.TaskDueDate.Should().Be(new DateOnly(2026, 9, 1));
        item.TargetEntity.Should().Be("sprk_matter", "the regarding record the task attaches to (NFR-10)");
        item.TargetField.Should().BeNull("the __create_task__ sentinel is an internal key, never a real field");
        item.CitationQuotedText.Should().Be("file discovery");
        item.RequireConfirm.Should().BeTrue();

        // Ranking still rides the PARENT communication's signals (D-08) — never the sentinel or the proposal itself.
        item.TriagePriority.Should().Be(100000001);
        item.RiConfidence.Should().Be(0.6);
    }

    [Fact]
    public async Task GetQueueFeedAsync_ClosedCreateTaskProposal_IsExcludedAsResolved()
    {
        // A create-task proposal closed by a later Applied row (the create-task apply endpoint, task 034) must NOT
        // resurface — the same open/closed walk that governs Job B proposals governs the create-task sentinel.
        var commId = Guid.NewGuid();
        SetupCandidates(CandidateRow(commId, "Applied create-task email", AssociationStatusCodes.Resolved, priority: 100000001, riConfidence: 0.6));

        SetupReviewLog(
            ProposedRow(commId, "sprk_matter", "__create_task__:abcd1234", confidence: 0.8m, suggestionJson: "{\"kind\":\"create-task\",\"subject\":\"x\"}", createdOn: new DateTime(2026, 8, 1, 0, 0, 0, DateTimeKind.Utc)),
            TerminalRow(commId, "sprk_matter", "__create_task__:abcd1234", ActionApplied, createdOn: new DateTime(2026, 8, 2, 0, 0, 0, DateTimeKind.Utc)));

        var result = await Sut().GetQueueFeedAsync(regarding: null, top: null, Caller(), CancellationToken.None);

        result.Items.Should().BeEmpty("the create-task proposal was applied (closed) — it is no longer open");
    }

    [Fact]
    public async Task GetQueueFeedAsync_OpenTaskFoundInAnAttachment_IsACreateTaskItemToo()
    {
        var commId = Guid.NewGuid();
        SetupCandidates(CandidateRow(commId, "Notice", AssociationStatusCodes.Resolved, priority: 100000001, riConfidence: 0.6));
        SetupReviewLog(ProposedRow(commId, "sprk_matter", "__attach_action__:abcd1234", confidence: 0.8m, suggestionJson: AttachmentTaskJson));

        var result = await Sut().GetQueueFeedAsync(regarding: null, top: null, Caller(), CancellationToken.None);

        var item = result.Items.Should().ContainSingle().Which;
        item.Kind.Should().Be(QueueFeedItemKinds.CreateTask);
        item.TaskName.Should().Be("Countersign the agreement");
        item.TaskDueDate.Should().BeNull();
        item.TargetField.Should().BeNull();
        item.CitationLocator.Should().Be("agreement.pdf p.2");
    }

    [Theory]
    [InlineData("__attach_action__:abcd1234", ",\"fromEmailAlone\":false")]
    [InlineData("__create_task__:abcd1234", ",\"fromEmailAlone\":false")]
    [InlineData("sprk_closingdate", ",\"fromEmailAlone\":false")]
    [InlineData("__create_task__:abcd1234", "")] // stored before the mark existed
    public async Task GetQueueFeedAsync_ExternalCaller_GetsOnlyProposalsMarkedAsFromTheEmailAlone(string targetField, string mark)
    {
        var commId = Guid.NewGuid();
        SetupCandidates(CandidateRow(commId, "Notice", AssociationStatusCodes.Resolved, priority: 100000001, riConfidence: 0.6, threadId: OpenThread));
        SetupThreadPrivacy((OpenThread, PrivacyOpen));
        SetupReviewLog(
            ProposedRow(commId, "sprk_matter", targetField, confidence: 0.8m,
                suggestionJson: $$"""{"subject":"Other","newValue":"x","citation":{"source":"body","quotedText":"q"}{{mark}}}"""),
            ProposedRow(commId, "sprk_matter", "__create_task__:eeee1234", confidence: 0.8m,
                suggestionJson: "{\"kind\":\"create-task\",\"subject\":\"From the email\",\"citation\":{\"source\":\"body\"},\"fromEmailAlone\":true}"));

        var result = await Sut(isExternalCaller: true).GetQueueFeedAsync(regarding: null, top: null, Caller(), CancellationToken.None);

        result.Items.Should().ContainSingle().Which.TaskName.Should().Be("From the email");
    }

    private const string AttachmentTaskJson = """
        {"kind":"attachment-action","subject":"Countersign the agreement","description":"Return it signed","dueDate":null,
         "citation":{"source":"attachment","attachmentFileName":"agreement.pdf","page":2,"locator":"agreement.pdf p.2","quotedText":"Please countersign"},
         "reason":"the attachment asks for it","confidence":0.8,"requireConfirm":true}
        """;

    // ─────────────────────────── (f) "Submit as request" (intake-pipeline-r1 task 041) ──────────────────────

    private const string SubmitRequestSuggestion = """{"kind":"submit-as-request","requireConfirm":true}""";

    [Fact]
    public async Task GetQueueFeedAsync_OpenSubmitAsRequestSuggestion_EmitsItsOwnKindWithoutTheMarker()
    {
        // The email is filed to no record, so its association is an item of its own beside the suggestion.
        var commId = Guid.NewGuid();
        SetupCandidates(CandidateRow(commId, "Please review", AssociationStatusCodes.Unresolved, priority: 100000001, riConfidence: 0.6));
        var row = SubmitRequestRow(commId);
        SetupReviewLog(row);

        var result = await Sut().GetQueueFeedAsync(regarding: null, top: null, Caller(), CancellationToken.None);

        result.Items.Select(i => i.Kind).Should().BeEquivalentTo("association-exception", "submit-as-request");
        var item = result.Items.Single(i => i.Kind == "submit-as-request");
        item.CommunicationId.Should().Be(commId);
        item.ReviewLogId.Should().Be(row.Id);
        item.TargetEntity.Should().Be("sprk_servicerequest");
        item.RequireConfirm.Should().BeTrue();
        item.TriagePriority.Should().Be(100000001);
        new object?[] { item.TargetField, item.TargetRecordId, item.NewValue, item.ProposalConfidence, item.CitationQuotedText, item.Reason }
            .Should().OnlyContain(v => v == null, "the marker is an internal key and the suggestion names no value, source or record");
    }

    [Theory]
    [InlineData(ActionDismissed)]
    [InlineData(ActionApplied)]
    public async Task GetQueueFeedAsync_ResolvedSubmitAsRequestSuggestion_IsExcluded(int action)
    {
        var commId = Guid.NewGuid();
        SetupCandidates(CandidateRow(commId, "Please review", AssociationStatusCodes.Resolved, priority: 100000001, riConfidence: 0.6));
        SetupReviewLog(
            SubmitRequestRow(commId),
            TerminalRow(commId, "sprk_servicerequest", "__submit_request__:email", action, new DateTime(2026, 7, 21, 0, 0, 0, DateTimeKind.Utc)));

        var result = await Sut().GetQueueFeedAsync(regarding: null, top: null, Caller(), CancellationToken.None);

        result.Items.Should().BeEmpty();
    }

    private static Entity SubmitRequestRow(Guid communicationId)
    {
        var row = ProposedRow(communicationId, "sprk_servicerequest", "__submit_request__:email", confidence: 0m, SubmitRequestSuggestion);
        row.Attributes.Remove("sprk_confidence");
        row["sprk_targetrecordid"] = string.Empty;
        return row;
    }

    // ─────────────────────────── (g) the feed of one communication ────────────────────────────────────────

    [Fact]
    public async Task GetQueueFeedAsync_ForOneCommunication_NarrowsTheCallersOwnRead()
    {
        // The read stays the one run AS the caller: _query is strict and answers for the caller's id only.
        var commId = Guid.NewGuid();
        var matterId = Guid.NewGuid();
        SetupCandidates(CandidateRow(commId, "Please review", AssociationStatusCodes.Resolved, priority: 100000001, riConfidence: 0.6));
        SetupReviewLog(SubmitRequestRow(commId));

        var result = await Sut().GetQueueFeedAsync(regarding: null, top: null, Caller(), CancellationToken.None, communicationId: commId);

        result.Items.Should().ContainSingle().Which.CommunicationId.Should().Be(commId);
        _lastCandidateQuery.Split('&').Should().Contain($"$filter=sprk_communicationid eq {commId}");

        await Sut().GetQueueFeedAsync($"sprk_matter:{matterId}", top: null, Caller(), CancellationToken.None, communicationId: commId);

        _lastCandidateQuery.Split('&').Should().Contain($"$filter=_sprk_regardingmatter_value eq {matterId} and sprk_communicationid eq {commId}");
    }

    [Fact]
    public async Task GetQueueFeedAsync_ForOneCommunicationTheCallerMaySeeNothingOf_IsEmptyAndReadsNoProposal()
    {
        // No row comes back from the caller's own read, and an internal-only row is dropped by the shared filter for an external caller.
        var commId = Guid.NewGuid();
        SetupCandidates();
        (await Sut().GetQueueFeedAsync(regarding: null, top: null, Caller(), CancellationToken.None, communicationId: commId))
            .Items.Should().BeEmpty();

        SetupCandidates(CandidateRow(commId, "Internal", AssociationStatusCodes.Suggested, 100000001, 0.5, internalOnly: true, threadId: OpenThread));
        SetupThreadPrivacy((OpenThread, PrivacyOpen));
        (await Sut(isExternalCaller: true).GetQueueFeedAsync(regarding: null, top: null, Caller(), CancellationToken.None, communicationId: commId))
            .Items.Should().BeEmpty();
        // _entityService is strict: a read of the review log would have thrown.
    }

    [Fact]
    public async Task GetQueueFeedAsync_ForAnEmptyCommunicationId_IsRefused()
    {
        var act = () => Sut().GetQueueFeedAsync(regarding: null, top: null, Caller(), CancellationToken.None, communicationId: Guid.Empty);

        (await act.Should().ThrowAsync<SdapProblemException>()).Which.StatusCode.Should().Be(400);
    }

    // ─────────────────────────── (h) what the "Submit as request" card shows beside its suggestion ───────────
    // The REAL feed over SubmitAsRequestWorld: one stored email, two attachment documents and its open suggestion.

    private const string AttachmentSet = "sprk_communicationattachments";
    private const string DocumentSet = "sprk_documents";

    private CommunicationQueueFeedService Feed(SubmitAsRequestWorld world, WorldQuery query, bool isExternalCaller = false)
    {
        Sut(isExternalCaller); // sets the caller up
        return new CommunicationQueueFeedService(
            query,
            new CommunicationAccessFilter(Mock.Of<ILogger<CommunicationAccessFilter>>()),
            _resolver.Object,
            _identity.Object,
            world.Dataverse.Object,
            Mock.Of<ILogger<CommunicationQueueFeedService>>());
    }

    private async Task<QueueFeedItem> SuggestionItemAsync(SubmitAsRequestWorld world, WorldQuery query) =>
        (await Feed(world, query).GetQueueFeedAsync(regarding: null, top: null, Caller(), CancellationToken.None))
            .Items.Single(i => i.Kind == QueueFeedItemKinds.SubmitAsRequest);

    private static SubmitAsRequestWorld WorldWithNamedAttachments()
    {
        var world = new SubmitAsRequestWorld();
        world.Set(SubmitAsRequestWorld.Communication, SubmitAsRequestWorld.Email, "sprk_attachmentcount", 3);
        foreach (var row in world.Dataverse.All(SubmitAsRequestWorld.Attachment))
        {
            var first = row.GetAttributeValue<EntityReference>("sprk_document").Id == SubmitAsRequestWorld.FirstDocument;
            world.Set(SubmitAsRequestWorld.Attachment, row.Id, "sprk_name", first ? "row-first.docx" : "row-second.pdf");
            world.Set(SubmitAsRequestWorld.Attachment, row.Id, "createdon", new DateTime(2026, 1, first ? 1 : 2, 0, 0, 0, DateTimeKind.Utc));
        }

        return world;
    }

    private static int RequestQueries(SubmitAsRequestWorld world) => world.Dataverse.Mock.Invocations.Count(
        i => i.Method.Name == nameof(IGenericEntityService.RetrieveMultipleAsync)
             && ((QueryExpression)i.Arguments[0]).EntityName == "sprk_servicerequest");

    [Fact]
    public async Task GetQueueFeedAsync_SubmitAsRequestItem_CarriesStoredFileNamesCountAndNoRequest_OtherKindsCarryNone()
    {
        var world = WorldWithNamedAttachments();
        world.Set(SubmitAsRequestWorld.Communication, SubmitAsRequestWorld.Email, "sprk_associationstatus", new OptionSetValue(AssociationStatusCodes.Unresolved));
        var query = new WorldQuery(world);

        var result = await Feed(world, query).GetQueueFeedAsync(regarding: null, top: null, Caller(), CancellationToken.None);

        var item = result.Items.Single(i => i.Kind == QueueFeedItemKinds.SubmitAsRequest);
        item.AttachmentNames.Should().Equal(SubmitAsRequestWorld.FirstName, SubmitAsRequestWorld.SecondName);
        item.AttachmentCount.Should().Be(3);
        item.RequestExists.Should().BeFalse();
        var other = result.Items.Single(i => i.Kind == QueueFeedItemKinds.AssociationException);
        item.HasUnstoredAttachment.Should().BeFalse();
        new object?[] { other.AttachmentNames, other.AttachmentCount, other.RequestExists, other.HasUnstoredAttachment }
            .Should().OnlyContain(v => v == null);
    }

    [Fact]
    public async Task GetQueueFeedAsync_SubmitAsRequestItem_NamesOnlyWhatTheCallersOwnReadsReturn()
    {
        // WorldQuery answers for the caller's id only. The caller may not read the first document, nor the second attachment row.
        var world = WorldWithNamedAttachments();
        var query = new WorldQuery(world);
        query.Hidden.Add(SubmitAsRequestWorld.FirstDocument);
        query.Hidden.Add(world.Dataverse.All(SubmitAsRequestWorld.Attachment)
            .Single(a => a.GetAttributeValue<EntityReference>("sprk_document").Id == SubmitAsRequestWorld.SecondDocument).Id);

        var item = await SuggestionItemAsync(world, query);

        item.AttachmentNames.Should().Equal("row-first.docx");
    }

    [Fact]
    public async Task GetQueueFeedAsync_SubmitAsRequestItem_ListsEachStoredDocumentOnce_AndNoRowWithoutOne()
    {
        var world = WorldWithNamedAttachments();
        foreach (var document in new Guid?[] { SubmitAsRequestWorld.FirstDocument, null })
        {
            var row = new Entity(SubmitAsRequestWorld.Attachment, Guid.NewGuid())
            {
                ["sprk_communication"] = new EntityReference("sprk_communication", SubmitAsRequestWorld.Email),
                ["sprk_name"] = "extra.bin",
                ["createdon"] = new DateTime(2026, 1, 3, 0, 0, 0, DateTimeKind.Utc),
            };
            if (document is { } id) row["sprk_document"] = new EntityReference("sprk_document", id);
            world.Dataverse.Seed(row);
        }

        var item = await SuggestionItemAsync(world, new WorldQuery(world));

        item.AttachmentNames.Should().Equal(SubmitAsRequestWorld.FirstName, SubmitAsRequestWorld.SecondName);
    }

    public enum RowKind
    {
        Plain,
        Inactive,
        AnotherAttachmentType,
    }

    // The refusal of Accept and the field must agree, whatever else the row without a document says.
    [Theory]
    [InlineData(RowKind.Plain)]
    [InlineData(RowKind.Inactive)]
    [InlineData(RowKind.AnotherAttachmentType)]
    public async Task GetQueueFeedAsync_AttachmentRowWithoutADocument_IsReported_AndAcceptIsRefused(RowKind kind)
    {
        var world = WorldWithNamedAttachments();
        var row = new Entity(SubmitAsRequestWorld.Attachment, Guid.NewGuid())
        {
            ["sprk_communication"] = new EntityReference("sprk_communication", SubmitAsRequestWorld.Email),
            ["sprk_name"] = "not-stored.bin",
        };
        if (kind == RowKind.Inactive) row["statecode"] = new OptionSetValue(1);
        if (kind == RowKind.AnotherAttachmentType) row["sprk_attachmenttype"] = new OptionSetValue(100000001);
        world.Dataverse.Seed(row);
        var other = Guid.NewGuid();
        world.Dataverse.Seed(new Entity(SubmitAsRequestWorld.Communication, other));
        world.Dataverse.Seed(SubmitRequestRow(other));
        var query = new WorldQuery(world);

        var items = (await Feed(world, query).GetQueueFeedAsync(regarding: null, top: null, Caller(), CancellationToken.None)).Items;

        var item = items.Single(i => i.CommunicationId == SubmitAsRequestWorld.Email);
        item.HasUnstoredAttachment.Should().BeTrue();
        item.AttachmentNames.Should().Equal(SubmitAsRequestWorld.FirstName, SubmitAsRequestWorld.SecondName);
        items.Single(i => i.CommunicationId == other).HasUnstoredAttachment.Should().BeFalse("it is told per email");
        query.Calls.Count(c => c.Set == AttachmentSet).Should().Be(1, "the rows are read once");
        (await SubmitAsRequestProposalTests.RefusalOf(() => world.AcceptAsync())).Code.Should().Be(SubmitAsRequestAccept.FilesRefusedCode);
    }

    [Fact]
    public async Task GetQueueFeedAsync_SubmitAsRequestItemWhoseRequestExists_SaysSo()
    {
        var world = WorldWithNamedAttachments();
        await world.LeaveARequestWithoutARunAsync();

        var item = await SuggestionItemAsync(world, new WorldQuery(world));

        item.RequestExists.Should().BeTrue();
    }

    [Theory]
    [InlineData(IntakeChannels.Email)]
    [InlineData(null)]
    public async Task GetQueueFeedAsync_OpenSuggestionWhoseRequestAnotherDoorMade_IsNotReturned(int? channel)
    {
        var world = WorldWithNamedAttachments();
        var request = new Entity("sprk_servicerequest", SubmitAsRequestWorld.RequestId);
        if (channel is { } value)
            request["sprk_intakechannel"] = new OptionSetValue(value);
        world.Dataverse.Seed(request);
        var other = Guid.NewGuid();
        world.Dataverse.Seed(new Entity(SubmitAsRequestWorld.Communication, other));
        world.Dataverse.Seed(SubmitRequestRow(other));

        var result = await Feed(world, new WorldQuery(world)).GetQueueFeedAsync(regarding: null, top: null, Caller(), CancellationToken.None);

        result.Items.Should().ContainSingle().Which.CommunicationId.Should().Be(other);
        result.Count.Should().Be(1);
    }

    [Fact]
    public async Task GetQueueFeedAsync_OpenSuggestionWhoseRequestAnotherDoorMade_LeavesItsPlaceToTheNextItem()
    {
        var world = WorldWithNamedAttachments();
        world.Dataverse.Seed(new Entity("sprk_servicerequest", SubmitAsRequestWorld.RequestId)
        {
            ["sprk_intakechannel"] = new OptionSetValue(IntakeChannels.Email),
        });
        world.Set(SubmitAsRequestWorld.Communication, SubmitAsRequestWorld.Email, "sprk_triagepriority", new OptionSetValue(100000000));
        var next = Guid.NewGuid();
        world.Dataverse.Seed(new Entity(SubmitAsRequestWorld.Communication, next));
        world.Dataverse.Seed(SubmitRequestRow(next));

        var result = await Feed(world, new WorldQuery(world)).GetQueueFeedAsync(regarding: null, top: 1, Caller(), CancellationToken.None);

        var item = result.Items.Should().ContainSingle().Which;
        item.CommunicationId.Should().Be(next);
        item.RequestExists.Should().BeFalse("the item that takes the place was asked too");
        RequestQueries(world).Should().Be(1);
    }

    [Fact]
    public async Task GetQueueFeedAsync_OpenSuggestionWhoseRequestByAnotherDoorCannotBeRead_Stays()
    {
        var world = WorldWithNamedAttachments();
        world.Dataverse.Seed(new Entity("sprk_servicerequest", SubmitAsRequestWorld.RequestId)
        {
            ["sprk_intakechannel"] = new OptionSetValue(IntakeChannels.Email),
        });
        world.Unlisted("sprk_servicerequest");

        var item = await SuggestionItemAsync(world, new WorldQuery(world));

        item.RequestExists.Should().BeNull();
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, null)]
    public async Task GetQueueFeedAsync_SubmitAsRequestItemWithNoStoredCount_IsZeroUnlessTheEmailSaysItHasAttachments(
        bool hasAttachments, int? expected)
    {
        var world = new SubmitAsRequestWorld();
        world.Set(SubmitAsRequestWorld.Communication, SubmitAsRequestWorld.Email, "sprk_hasattachments", hasAttachments);

        var item = await SuggestionItemAsync(world, new WorldQuery(world));

        item.AttachmentCount.Should().Be(expected);
    }

    [Theory]
    [InlineData("attachments", false, true, true)]
    [InlineData("documents", false, true, true)]
    [InlineData("count", true, false, true)]
    [InlineData("request", true, true, false)]
    public async Task GetQueueFeedAsync_SubmitAsRequestFactThatCannotBeRead_IsNullAndTheRestStands(
        string fault, bool hasNames, bool hasCount, bool hasRequest)
    {
        var world = WorldWithNamedAttachments();
        var query = new WorldQuery(world)
        {
            Fails = (set, odata) => fault switch
            {
                "attachments" => set == AttachmentSet,
                "documents" => set == DocumentSet,
                "count" => odata.Contains("sprk_attachmentcount"),
                _ => false,
            },
        };
        if (fault == "request") world.Unlisted("sprk_servicerequest");

        var item = await SuggestionItemAsync(world, query);

        item.ReviewLogId.Should().Be(SubmitAsRequestWorld.Suggestion);
        (item.AttachmentNames is not null).Should().Be(hasNames);
        item.HasUnstoredAttachment.Should().Be(hasNames ? false : null);
        item.AttachmentCount.Should().Be(hasCount ? 3 : null);
        item.RequestExists.Should().Be(hasRequest ? false : null);
    }

    [Fact]
    public async Task GetQueueFeedAsync_CancelledWhileReadingTheFacts_IsNotTurnedIntoNotKnown()
    {
        var world = WorldWithNamedAttachments();
        using var cancel = new CancellationTokenSource();
        var query = new WorldQuery(world)
        {
            Fails = (set, _) =>
            {
                if (set != AttachmentSet) return false;
                cancel.Cancel();
                cancel.Token.ThrowIfCancellationRequested();
                return false;
            },
        };

        var act = () => Feed(world, query).GetQueueFeedAsync(regarding: null, top: null, Caller(), cancel.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task GetQueueFeedAsync_PageWithoutASubmitAsRequestItem_ReadsNothingExtra()
    {
        // The suggestion exists but ranks below the page: the urgent association exception takes its one place.
        var world = WorldWithNamedAttachments();
        var urgent = Guid.NewGuid();
        world.Dataverse.Seed(new Entity(SubmitAsRequestWorld.Communication, urgent)
        {
            ["sprk_associationstatus"] = new OptionSetValue(AssociationStatusCodes.Unresolved),
            ["sprk_triagepriority"] = new OptionSetValue(100000000),
        });
        var query = new WorldQuery(world);

        var result = await Feed(world, query).GetQueueFeedAsync(regarding: null, top: 1, Caller(), CancellationToken.None);

        result.Items.Should().ContainSingle().Which.Kind.Should().Be(QueueFeedItemKinds.AssociationException);
        query.Calls.Should().ContainSingle("only the candidate read runs");
        RequestQueries(world).Should().Be(0);
    }

    [Fact]
    public async Task GetQueueFeedAsync_ManySubmitAsRequestItems_ReadsTheFactsInBatches()
    {
        var world = WorldWithNamedAttachments();
        var emails = Enumerable.Range(0, 51).Select(_ => Guid.NewGuid()).ToList();
        foreach (var email in emails)
        {
            world.Dataverse.Seed(new Entity(SubmitAsRequestWorld.Communication, email));
            var row = SubmitRequestRow(email);
            world.Dataverse.Seed(row);
        }

        var query = new WorldQuery(world);

        var result = await Feed(world, query).GetQueueFeedAsync(regarding: null, top: 200, Caller(), CancellationToken.None);

        result.Items.Should().HaveCount(52).And.OnlyContain(i => i.AttachmentNames != null && i.AttachmentCount != null && i.RequestExists == false);
        query.Calls.Count(c => c.Set == AttachmentSet).Should().Be(2, "52 emails are two chunks, not 52 reads");
        query.Calls.Count(c => c.OData.Contains("sprk_attachmentcount")).Should().Be(2);
        query.Calls.Where(c => c.OData.Contains("$filter=")).Should().OnlyContain(c => c.OData.Split(" or ", StringSplitOptions.None).Length <= 50);
        RequestQueries(world).Should().Be(1);
    }

    [Fact]
    public async Task GetQueueFeedAsync_ExternalCaller_GetsNoneOfTheFacts()
    {
        var world = WorldWithNamedAttachments();
        world.Set(SubmitAsRequestWorld.Communication, SubmitAsRequestWorld.Email, "sprk_isinternalonly", false);
        world.Set(SubmitAsRequestWorld.Communication, SubmitAsRequestWorld.Email, "sprk_communicationthread", new EntityReference("sprk_communicationthread", OpenThread));
        world.Dataverse.Seed(new Entity("sprk_communicationthread", OpenThread) { ["sprk_privacystate"] = new OptionSetValue(PrivacyOpen) });
        var query = new WorldQuery(world);

        var result = await Feed(world, query, isExternalCaller: true).GetQueueFeedAsync(regarding: null, top: null, Caller(), CancellationToken.None);

        var item = result.Items.Single(i => i.Kind == QueueFeedItemKinds.SubmitAsRequest);
        new object?[] { item.AttachmentNames, item.AttachmentCount, item.RequestExists, item.HasUnstoredAttachment }
            .Should().OnlyContain(v => v == null);
        query.Calls.Should().NotContain(c => c.Set == AttachmentSet || c.Set == DocumentSet || c.OData.Contains("sprk_attachmentcount"));
        RequestQueries(world).Should().Be(0);
    }

    // ── a dismissed suggestion whose request Accept can still finish ────────────────────────────────────────

    /// <summary>A dismissal lands between Accept's last question and its create, and the attempt stops: a request, no run, "Dismissed".</summary>
    private static async Task<SubmitAsRequestWorld> DismissedWhileBeingAcceptedAsync()
    {
        var world = WorldWithNamedAttachments();
        world.BeforeTheRequestIsCreated = () => world.DismissAsync(SubmitAsRequestWorld.Robin);
        await world.LeaveARequestWithoutARunAsync();
        world.Decisions.Should().ContainSingle();
        return world;
    }

    private async Task<IReadOnlyList<QueueFeedItem>> ItemsAsync(SubmitAsRequestWorld world) =>
        (await Feed(world, new WorldQuery(world)).GetQueueFeedAsync(regarding: null, top: null, Caller(), CancellationToken.None)).Items;

    [Fact]
    public async Task GetQueueFeedAsync_DismissedSuggestionWhoseRequestCanStillBeFinished_StaysUntilAcceptFinishesIt()
    {
        var world = await DismissedWhileBeingAcceptedAsync();
        var other = Guid.NewGuid();
        world.Dataverse.Seed(new Entity(SubmitAsRequestWorld.Communication, other));
        world.Dataverse.Seed(SubmitRequestRow(other));
        var before = RequestQueries(world);

        var items = await ItemsAsync(world);

        var item = items.Single(i => i.CommunicationId == SubmitAsRequestWorld.Email);
        item.Kind.Should().Be(QueueFeedItemKinds.SubmitAsRequest);
        item.ReviewLogId.Should().Be(SubmitAsRequestWorld.Suggestion, "Accept is posted to the suggestion itself");
        item.RequestExists.Should().BeTrue();
        item.AttachmentNames.Should().Equal(SubmitAsRequestWorld.FirstName, SubmitAsRequestWorld.SecondName);
        item.AttachmentCount.Should().Be(3);
        items.Single(i => i.CommunicationId == other).RequestExists.Should().BeFalse("the open suggestion of another email is asked too");
        var reads = world.Dataverse.Mock.Invocations
            .Where(i => i.Method.Name == nameof(IGenericEntityService.RetrieveMultipleAsync))
            .Select(i => (QueryExpression)i.Arguments[0])
            .Where(q => q.EntityName == "sprk_servicerequest")
            .Skip(before)
            .ToList();
        reads.Should().HaveCount(2, "one for the dismissed suggestions, one for the open ones; no email is asked twice");
        reads[0].ColumnSet.Columns.Should().BeEquivalentTo("sprk_intakechannel", "sprk_intakestage", "statecode");
        reads[1].Criteria.Conditions.Single().Values.Should().Equal(IntakeRequestSubmitService.MailRequestIdFor(other));

        await world.AcceptAsync(SubmitAsRequestWorld.Alex);

        (await ItemsAsync(world)).Should().NotContain(i => i.CommunicationId == SubmitAsRequestWorld.Email);
    }

    public enum NothingToFinish
    {
        NoRequest,
        NoRequestAndTheReadFails,
        TheReadFails,
        TheRequestIsInactive,
        TheRequestIsClosed,
        TheRequestIsOfTheEmailDoor,
        AppliedToo,
    }

    [Theory]
    [InlineData(NothingToFinish.NoRequest)]
    [InlineData(NothingToFinish.NoRequestAndTheReadFails)]
    [InlineData(NothingToFinish.TheReadFails)]
    [InlineData(NothingToFinish.TheRequestIsInactive)]
    [InlineData(NothingToFinish.TheRequestIsClosed)]
    [InlineData(NothingToFinish.TheRequestIsOfTheEmailDoor)]
    [InlineData(NothingToFinish.AppliedToo)]
    public async Task GetQueueFeedAsync_DismissedSuggestionWithNothingToFinish_StaysGone(NothingToFinish why)
    {
        SubmitAsRequestWorld world;
        if (why is NothingToFinish.NoRequest or NothingToFinish.NoRequestAndTheReadFails)
        {
            world = WorldWithNamedAttachments();
            await world.DismissAsync();
        }
        else
        {
            world = await DismissedWhileBeingAcceptedAsync();
        }

        switch (why)
        {
            case NothingToFinish.NoRequestAndTheReadFails or NothingToFinish.TheReadFails:
                world.Unlisted("sprk_servicerequest");
                break;
            case NothingToFinish.TheRequestIsInactive:
                world.EndTheRequest();
                break;
            case NothingToFinish.TheRequestIsClosed:
                world.Set("sprk_servicerequest", SubmitAsRequestWorld.RequestId, "sprk_intakestage", new OptionSetValue(IntakeRequestStages.Closed));
                break;
            case NothingToFinish.TheRequestIsOfTheEmailDoor:
                world.Set("sprk_servicerequest", SubmitAsRequestWorld.RequestId, "sprk_intakechannel", new OptionSetValue(IntakeChannels.Email));
                break;
            case NothingToFinish.AppliedToo:
                // An Accept that finished just before the dismissal's row was written: Applied, then Dismissed.
                world.Dataverse.Seed(new Entity(SubmitAsRequestWorld.ReviewLog, Guid.NewGuid())
                {
                    ["sprk_communication"] = new EntityReference("sprk_communication", SubmitAsRequestWorld.Email),
                    ["sprk_action"] = new OptionSetValue(ActionApplied),
                    ["sprk_targetentity"] = SubmitAsRequest.TargetEntity,
                    ["sprk_targetfield"] = SubmitAsRequest.TargetField,
                    ["createdon"] = new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc),
                });
                break;
        }

        var items = await ItemsAsync(world);

        items.Should().NotContain(i => i.Kind == QueueFeedItemKinds.SubmitAsRequest);
    }

    [Fact]
    public async Task GetQueueFeedAsync_SuggestionProposedAgainAfterADismissal_IsTheNewRow()
    {
        var world = await DismissedWhileBeingAcceptedAsync();
        var again = SubmitRequestRow(SubmitAsRequestWorld.Email);
        again["createdon"] = DateTime.UtcNow.AddDays(1);
        world.Dataverse.Seed(again);

        var items = await ItemsAsync(world);

        items.Single(i => i.Kind == QueueFeedItemKinds.SubmitAsRequest).ReviewLogId.Should().Be(again.Id);
    }

    [Fact]
    public async Task GetQueueFeedAsync_DismissedFieldProposal_StaysGone_AndAsksForNoRequest()
    {
        var world = WorldWithNamedAttachments();
        await world.LeaveARequestWithoutARunAsync();
        world.Dataverse.Seed(new Entity(SubmitAsRequestWorld.ReviewLog, Guid.NewGuid())
        {
            ["sprk_communication"] = new EntityReference("sprk_communication", SubmitAsRequestWorld.Email),
            ["sprk_action"] = new OptionSetValue(ActionApplied),
            ["sprk_targetentity"] = SubmitAsRequest.TargetEntity,
            ["sprk_targetfield"] = SubmitAsRequest.TargetField,
            ["createdon"] = new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc),
        });
        foreach (var (action, day) in new[] { (ActionProposed, 3), (ActionDismissed, 4) })
        {
            world.Dataverse.Seed(new Entity(SubmitAsRequestWorld.ReviewLog, Guid.NewGuid())
            {
                ["sprk_communication"] = new EntityReference("sprk_communication", SubmitAsRequestWorld.Email),
                ["sprk_action"] = new OptionSetValue(action),
                ["sprk_targetentity"] = "sprk_matter",
                ["sprk_targetfield"] = "sprk_closingdate",
                ["createdon"] = new DateTime(2026, 1, day, 0, 0, 0, DateTimeKind.Utc),
            });
        }

        var before = RequestQueries(world);

        var items = await ItemsAsync(world);

        items.Should().BeEmpty();
        RequestQueries(world).Should().Be(before);
    }

    [Fact]
    public async Task GetQueueFeedAsync_ExternalCaller_GetsNoDismissedSuggestionBack()
    {
        var world = await DismissedWhileBeingAcceptedAsync();
        world.Set(SubmitAsRequestWorld.Communication, SubmitAsRequestWorld.Email, "sprk_isinternalonly", false);
        world.Set(SubmitAsRequestWorld.Communication, SubmitAsRequestWorld.Email, "sprk_communicationthread", new EntityReference("sprk_communicationthread", OpenThread));
        world.Dataverse.Seed(new Entity("sprk_communicationthread", OpenThread) { ["sprk_privacystate"] = new OptionSetValue(PrivacyOpen) });
        var before = RequestQueries(world);

        var result = await Feed(world, new WorldQuery(world), isExternalCaller: true).GetQueueFeedAsync(regarding: null, top: null, Caller(), CancellationToken.None);

        result.Items.Should().NotContain(i => i.Kind == QueueFeedItemKinds.SubmitAsRequest);
        RequestQueries(world).Should().Be(before);
    }

    /// <summary>
    /// The impersonated reads over the in-memory world: the caller's id only, the <c>$select</c>ed columns only, an <c>$filter</c> of
    /// <c>column eq id</c> terms joined by <c>or</c>, and <c>$orderby=createdon asc</c>. <see cref="Hidden"/> rows are ones the caller may not read.
    /// </summary>
    private sealed class WorldQuery(SubmitAsRequestWorld world) : IImpersonatedCommunicationQuery
    {
        public HashSet<Guid> Hidden { get; } = new();
        public Func<string, string, bool>? Fails { get; init; }
        public List<(string Set, string OData)> Calls { get; } = new();

        public Task<IReadOnlyList<Dictionary<string, JsonElement>>> QueryAsync(
            string entitySetName, string? odataQuery, Guid callerSystemUserId, CancellationToken ct)
        {
            callerSystemUserId.Should().Be(CallerSystemUserId, "every read runs as the caller");
            var odata = odataQuery ?? string.Empty;
            Calls.Add((entitySetName, odata));
            if (Fails?.Invoke(entitySetName, odata) == true) throw new TimeoutException("down");

            var parts = odata.Split('&').Select(p => p.Split('=', 2)).ToDictionary(p => p[0], p => p[1]);
            var terms = parts.TryGetValue("$filter", out var filter)
                ? filter.Split(" or ").Select(t => t.Split(" eq ")).Select(t => (Column: t[0], Id: Guid.Parse(t[1]))).ToList()
                : null;
            var rows = world.Dataverse.All(entitySetName[..^1])
                .Where(row => !Hidden.Contains(row.Id))
                .OrderBy(row => row.GetAttributeValue<DateTime?>("createdon"))
                .Select(row => AsOData(row))
                .Where(row => terms is null || terms.Any(t => row.TryGetValue(t.Column, out var v) && v.GetGuid() == t.Id))
                .Select(row => parts["$select"].Split(',').Where(row.ContainsKey).ToDictionary(column => column, column => row[column]))
                .ToList();
            return Task.FromResult<IReadOnlyList<Dictionary<string, JsonElement>>>(rows);
        }

        private static Dictionary<string, JsonElement> AsOData(Entity row)
        {
            var result = new Dictionary<string, JsonElement> { [row.LogicalName + "id"] = El(row.Id) };
            foreach (var (column, value) in row.Attributes)
            {
                switch (value)
                {
                    case EntityReference reference: result[$"_{column}_value"] = El(reference.Id); break;
                    case OptionSetValue option: result[column] = El(option.Value); break;
                    case string or bool or int or long or DateTime: result[column] = JsonSerializer.SerializeToElement(value, value.GetType()); break;
                }
            }

            return result;
        }
    }

    // ─────────────────────────── row builders ──────────────────────────────────────────────────────────

    private static Dictionary<string, JsonElement> CandidateRow(
        Guid id, string subject, int? associationStatus, int? priority, double? riConfidence,
        bool internalOnly = false, int privilege = PrivilegeNone, Guid? threadId = null)
    {
        var row = new Dictionary<string, JsonElement>
        {
            ["sprk_communicationid"] = El(id.ToString()),
            ["createdon"] = El("2026-07-16T12:00:00Z"),
            ["sprk_isinternalonly"] = El(internalOnly),
            ["sprk_privilegeclassification"] = El(privilege),
            ["sprk_subject"] = El(subject),
        };
        if (threadId is { } thread) row["_sprk_communicationthread_value"] = El(thread.ToString());
        if (associationStatus is not null) row["sprk_associationstatus"] = El(associationStatus.Value);
        if (priority is not null) row["sprk_triagepriority"] = El(priority.Value);
        if (riConfidence is not null) row["sprk_riconfidence"] = El(riConfidence.Value);
        return row;
    }

    private static Entity ProposedRow(
        Guid communicationId, string targetEntity, string targetField, decimal confidence, string suggestionJson,
        DateTime? createdOn = null) =>
        new("sprk_emailreviewlog", Guid.NewGuid())
        {
            ["sprk_communication"] = new EntityReference("sprk_communication", communicationId),
            ["sprk_action"] = new OptionSetValue(ActionProposed),
            ["sprk_targetentity"] = targetEntity,
            ["sprk_targetrecordid"] = Guid.NewGuid().ToString(),
            ["sprk_targetfield"] = targetField,
            ["sprk_confidence"] = confidence,
            ["sprk_aisuggestion"] = suggestionJson,
            ["createdon"] = createdOn ?? new DateTime(2026, 7, 20, 0, 0, 0, DateTimeKind.Utc),
        };

    private static Entity TerminalRow(
        Guid communicationId, string targetEntity, string targetField, int action, DateTime createdOn) =>
        new("sprk_emailreviewlog", Guid.NewGuid())
        {
            ["sprk_communication"] = new EntityReference("sprk_communication", communicationId),
            ["sprk_action"] = new OptionSetValue(action),
            ["sprk_targetentity"] = targetEntity,
            ["sprk_targetfield"] = targetField,
            ["createdon"] = createdOn,
        };

    private static JsonElement El<T>(T value) => JsonSerializer.SerializeToElement(value);
}
