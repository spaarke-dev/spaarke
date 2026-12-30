using System.Security.Claims;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Core.Auth;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Infrastructure.Errors;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Documents;
using Sprk.Bff.Api.Services.Identity;
using Xunit;
using SpaarkeAuthorizationService = Spaarke.Core.Auth.IAuthorizationService;

namespace Sprk.Bff.Api.Tests.Filters;

/// <summary>
/// Direct unit tests of <see cref="DocumentEmailIdentityFilter"/> (spaarkeai-word-add-in-r1 tasks 120, 141, 143, 145; mutation
/// alert #1821). The filter is also covered by the route's contract tests, but the nightly mutation run leaves contract
/// tests out of its selection (<c>scripts/ci/run-stryker.sh</c>), so every mutant of this file was "NoCoverage". These tests
/// run the filter itself, with the Dataverse seam, the authorization service and the caller resolvers faked, and assert what a
/// caller can observe: the response, the route value and item the authorization filter reads, what <c>next</c> returned,
/// the checks that were made, and the warnings that were logged.
/// </summary>
public class DocumentEmailIdentityFilterTests
{
    private const string MessageId = "<CAF0-unit-1821@mail.example.com>";
    private const string ItemId = "AAMkAGI2unit1821itemid";
    private const string Oid = "0f1e2d3c-4b5a-4968-8777-665544332211";
    private const string Token = "unit-test-token";
    private const string TraceId = "trace-1821";
    private const string Downstream = "downstream-result";
    private const string InsufficientRights = "sdap.access.deny.insufficient_rights";

    private readonly Mock<IGenericEntityService> _entities = new(MockBehavior.Strict);
    private readonly Mock<IDocumentDataverseService> _documents = new(MockBehavior.Strict);
    private readonly Mock<SpaarkeAuthorizationService> _authorization = new(MockBehavior.Strict);
    private readonly Mock<ISystemUserIdentityResolver> _identity = new();
    private readonly Mock<ICallerSystemUserResolver> _caller = new();
    private readonly CapturingLogger<DocumentEmailIdentityFilter> _log = new();

    private readonly List<QueryExpression> _archiveQueries = new();
    private readonly List<QueryExpression> _standaloneQueries = new();
    private readonly List<CancellationToken> _standaloneTokens = new();
    private readonly List<AuthorizationContext> _checks = new();
    private readonly List<IReadOnlyCollection<Guid>> _narrowingCalls = new();

    private List<Entity> _archiveRows = new();
    private List<Entity> _standaloneRows = new();
    private readonly List<Entity> _sentWithRows = new();
    private Exception? _archiveFault;
    private Exception? _standaloneFault;
    private Func<Guid, AuthorizationResult> _decide = _ => Allow;
    private InternalRouteDocumentNarrowing? _narrowing;
    private int _nextCalls;

    // What the next filter (DocumentAuthorizationFilter in production) saw when it was called: it reads these, so they must be
    // written BEFORE next runs, not only by the time the filter returns.
    private object? _documentIdSeenByNext;
    private object? _resolutionSeenByNext;

    private static readonly AuthorizationResult Allow =
        new() { IsAllowed = true, ReasonCode = "sdap.access.allow.unit", RuleName = "Unit" };

    public DocumentEmailIdentityFilterTests()
    {
        // The archive (saved .eml) lookup is the only query with a TopCount; the standalone-attachment lookup has none.
        _entities
            .Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Returns((QueryExpression q, CancellationToken ct) =>
            {
                // Task 157a: the email's communication lookup (also TopCount 1) finds none.
                if (q.EntityName == "sprk_communication")
                    return Task.FromResult(new EntityCollection());

                if (q.EntityName == "sprk_communicationattachment")
                    return Task.FromResult(new EntityCollection(_sentWithRows));

                if (q.TopCount == 1)
                {
                    _archiveQueries.Add(q);
                    if (_archiveFault is not null) throw _archiveFault;
                    return Task.FromResult(new EntityCollection(_archiveRows));
                }

                _standaloneQueries.Add(q);
                _standaloneTokens.Add(ct);
                if (_standaloneFault is not null) throw _standaloneFault;
                return Task.FromResult(new EntityCollection(_standaloneRows));
            });

        _authorization
            .Setup(a => a.AuthorizeAsync(It.IsAny<AuthorizationContext>(), It.IsAny<CancellationToken>()))
            .Returns((AuthorizationContext c, CancellationToken _) =>
            {
                _checks.Add(c);
                return Task.FromResult(_decide(Guid.Parse(c.ResourceId)));
            });

        // An internal systemuser by default: the external document narrowing makes no call.
        _caller
            .Setup(r => r.ResolveAsync(It.IsAny<ClaimsPrincipal?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CallerSystemUserResolution.Resolved("14114114-0141-4141-8141-0000000005e1"));
        _identity
            .Setup(r => r.IsExternalAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);
    }

    // ── InvokeAsync: the route guard ─────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("id")]
    [InlineData("documentId")]
    public async Task ARouteThatBindsADocumentKey_IsRefused_BeforeAnythingIsLookedUp(string key)
    {
        var http = Http();
        http.Request.RouteValues[key] = "11111111-1111-1111-1111-111111111111";

        var act = async () => await Invoke(http, new ResolveEmailIdentityRequest(MessageId));

        await act.Should().ThrowAsync<InvalidOperationException>();
        _nextCalls.Should().Be(0);
        _archiveQueries.Should().BeEmpty();
        _standaloneQueries.Should().BeEmpty();
    }

    // ── InvokeAsync: the keys ────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(null, null, "internet_message_id_required")]
    [InlineData("", null, "internet_message_id_required")]
    [InlineData("   ", "item", "internet_message_id_required")]
    public async Task AMissingMessageId_Is400_AndNothingElseRuns(string? messageId, string? itemId, string code)
    {
        var http = Http();

        var act = async () => await Invoke(http, new ResolveEmailIdentityRequest(messageId, itemId));

        var problem = (await act.Should().ThrowAsync<SdapProblemException>()).Which;
        problem.StatusCode.Should().Be(400);
        problem.Code.Should().Be(code);
        _nextCalls.Should().Be(0);
        _archiveQueries.Should().BeEmpty();
    }

    [Fact]
    public async Task NoRequestBody_Is400_AndNothingElseRuns()
    {
        var http = Http();

        var act = async () => await Invoke(http, request: null);

        (await act.Should().ThrowAsync<SdapProblemException>()).Which.StatusCode.Should().Be(400);
        _nextCalls.Should().Be(0);
        _archiveQueries.Should().BeEmpty();
    }

    [Theory]
    [InlineData(true, "internet_message_id_too_long")]
    [InlineData(false, "exchange_item_id_too_long")]
    public async Task AnOverLongKey_Is400_AndTheValueIsNotEchoed(bool messageIdTooLong, string code)
    {
        var tooLong = new string('x', DocumentUrlIdentityResolution.MaxEmailKeyLength + 1);
        var request = messageIdTooLong
            ? new ResolveEmailIdentityRequest(tooLong)
            : new ResolveEmailIdentityRequest(MessageId, tooLong);

        var act = async () => await Invoke(Http(), request);

        var problem = (await act.Should().ThrowAsync<SdapProblemException>()).Which;
        problem.StatusCode.Should().Be(400);
        problem.Code.Should().Be(code);
        problem.Detail.Should().NotContain(tooLong);
        _archiveQueries.Should().BeEmpty();
    }

    [Fact]
    public async Task TheRequestIsFoundAmongOtherArguments_AndItsKeysReachTheLookupTrimmed()
    {
        var http = Http();
        var context = new DefaultEndpointFilterInvocationContext(
            http, "not-the-request", new ResolveEmailIdentityRequest($"  {MessageId}  ", $" {ItemId} "));

        await new DocumentEmailIdentityFilter().InvokeAsync(context, Next());

        var archive = _archiveQueries.Should().ContainSingle().Subject;
        var anyKey = archive.Criteria.Filters.Should().ContainSingle().Subject;
        // The Message-ID twice (the document's own key, then the communication's) and the Exchange item id between them.
        anyKey.Conditions.Select(c => (string)c.Values[0]).Should().Equal(MessageId, ItemId, MessageId);
        anyKey.Conditions.Select(c => c.AttributeName).Should()
            .Equal("sprk_emailmessageid", "sprk_emailmessageid", "sprk_internetmessageid");
    }

    [Fact]
    public async Task ADuplicateExchangeItemId_IsDroppedFromTheLookup()
    {
        var http = Http();

        await Invoke(http, new ResolveEmailIdentityRequest(MessageId, MessageId));

        var anyKey = _archiveQueries.Should().ContainSingle().Subject.Criteria.Filters.Should().ContainSingle().Subject;
        anyKey.Conditions.Should().HaveCount(2);
    }

    [Fact]
    public async Task ADataverseFaultOnTheSavedEmailLookup_Is503_NotNotSaved()
    {
        _archiveFault = new InvalidOperationException("dataverse is down");

        var act = async () => await Invoke(Http(), new ResolveEmailIdentityRequest(MessageId));

        var problem = (await act.Should().ThrowAsync<SdapProblemException>()).Which;
        problem.StatusCode.Should().Be(503);
        problem.Code.Should().Be("identity_resolution_unavailable");
        _nextCalls.Should().Be(0);
        _standaloneQueries.Should().BeEmpty();
    }

    // ── InvokeAsync: no match ────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task NoMatch_Answers200NotSaved_WithoutIdentityOrAttachmentFields_AndNeverReachesAuthorization()
    {
        var http = Http();

        var result = await Invoke(http, new ResolveEmailIdentityRequest(MessageId));

        AssertPlainNotSaved(result);
        _nextCalls.Should().Be(0, "with nothing resolved there is nothing for the authorization filter to decide");
        http.Request.RouteValues.Should().NotContainKey("documentId");
        http.Items.Should().NotContainKey(DocumentUrlIdentityFilter.ResolutionItemKey);
        _checks.Should().BeEmpty("no standalone attachment exists, so there is nothing to check");
        _log.Warnings.Should().BeEmpty();
    }

    [Fact]
    public async Task NoMatch_ReadsTheStandaloneAttachmentsOfTheEmail_ByItsMessageId_WithTheRequestsToken()
    {
        using var cts = new CancellationTokenSource();
        var http = Http();
        http.RequestAborted = cts.Token;
        _standaloneRows = new() { Attachment(1, "A.pdf", "A.pdf") };

        await Invoke(http, new ResolveEmailIdentityRequest(MessageId, ItemId));

        var query = _standaloneQueries.Should().ContainSingle().Subject;
        var link = query.LinkEntities.Should().ContainSingle().Subject;
        link.LinkCriteria.Conditions.Should().ContainSingle()
            .Which.Values[0].Should().Be(MessageId, "the standalone attachments are linked by the RFC Message-ID alone");
        _standaloneTokens.Should().Equal(cts.Token);
    }

    // ── InvokeAsync: a match ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task AMatch_WritesTheCanonicalIdForTheAuthorizationFilter_AndPassesNextsResultThrough()
    {
        var emlId = Id(0xE1);
        _archiveRows = new() { Eml(emlId) };
        var http = Http();

        var result = await Invoke(http, new ResolveEmailIdentityRequest(MessageId), downstream: () => Downstream);

        http.Request.RouteValues["documentId"].Should().Be(emlId.ToString("D"));
        http.Items[DocumentUrlIdentityFilter.ResolutionItemKey]
            .Should().BeOfType<DocumentUrlIdentityResolution.Resolution>()
            .Which.DocumentId.Should().Be(emlId);
        _nextCalls.Should().Be(1);
        _documentIdSeenByNext.Should().Be(emlId.ToString("D"), "the authorization filter runs next and reads the id then");
        _resolutionSeenByNext.Should().BeOfType<DocumentUrlIdentityResolution.Resolution>().Which.DocumentId.Should().Be(emlId);
        result.Should().BeSameAs(Downstream);
        _standaloneQueries.Should().BeEmpty("a readable match answers from the handler, which reads no standalone attachments here");
        _checks.Should().BeEmpty();
    }

    [Fact]
    public async Task AMatch_WhoseNextAnswers403_IsAnsweredExactlyLikeNoMatch()
    {
        _standaloneRows = new() { Attachment(1, "A.pdf", "A.pdf"), Attachment(2, "B.pdf", null) };

        var noMatch = await Invoke(Http(), new ResolveEmailIdentityRequest(MessageId));

        _archiveRows = new() { Eml(Id(0xE1)) };
        var http = Http();
        var refused = await Invoke(http, new ResolveEmailIdentityRequest(MessageId),
            downstream: () => ProblemDetailsHelper.Forbidden(InsufficientRights));

        var expected = noMatch.Should().BeOfType<Ok<DocumentIdentityResponse>>().Subject.Value!;
        expected.SavedAttachmentNames.Should().Equal("A.pdf", "B.pdf");
        var actual = refused.Should().BeOfType<Ok<DocumentIdentityResponse>>().Subject.Value!;
        actual.Should().BeEquivalentTo(expected);
        actual.Resolved.Should().BeFalse();
        actual.Reason.Should().Be("not_saved");
        actual.DocumentId.Should().BeNull();
        actual.DocumentName.Should().BeNull();
        actual.FileName.Should().BeNull();
        actual.RelatedRecord.Should().BeNull();
        _nextCalls.Should().Be(1);
        // The identity was resolved first, so the authorization filter had its id to decide on.
        http.Request.RouteValues["documentId"].Should().Be(Id(0xE1).ToString("D"));
        _documentIdSeenByNext.Should().Be(Id(0xE1).ToString("D"), "the authorization filter decided on the resolved id");
    }

    [Fact]
    public async Task AMatch_WhoseNextAnswers403_NeverListsTheRefusedEmlAmongTheAttachments()
    {
        var emlId = Id(0xE1);
        _archiveRows = new() { Eml(emlId) };
        // An archive is never a standalone attachment; the lookup is told so, and this keeps it true whatever it answers.
        _standaloneRows = new() { Attachment(0xE1, "RE_ Discovery.eml", "RE_ Discovery.eml"), Attachment(2, "B.pdf", "B.pdf") };

        var result = await Invoke(Http(), new ResolveEmailIdentityRequest(MessageId),
            downstream: () => ProblemDetailsHelper.Forbidden(InsufficientRights));

        var response = result.Should().BeOfType<Ok<DocumentIdentityResponse>>().Subject.Value!;
        response.SavedAttachmentNames.Should().Equal("B.pdf");
        response.SavedAttachmentCounts.Should().ContainSingle().Which.Key.Should().Be("B.pdf");
        _checks.Select(c => c.ResourceId).Should().Equal(Id(2).ToString());
    }

    [Fact]
    public async Task ARefusedMatch_WhoseStandaloneLookupFaults_StillAnswers200NotSaved()
    {
        _archiveRows = new() { Eml(Id(0xE1)) };
        _standaloneFault = new InvalidOperationException("standalone lookup down");

        var result = await Invoke(Http(), new ResolveEmailIdentityRequest(MessageId),
            downstream: () => ProblemDetailsHelper.Forbidden(InsufficientRights));

        AssertPlainNotSaved(result);
    }

    // ── InvokeAsync: what a 403 is, and what it is not ───────────────────────────────────────────────

    [Fact]
    public async Task AMatch_WhoseNextAnswers403_WithTheSystemFailureReasonCodeAsAString_Is503Unavailable()
    {
        _archiveRows = new() { Eml(Id(0xE1)) };
        _standaloneRows = new() { Attachment(1, "A.pdf", "A.pdf") };

        var act = async () => await Invoke(Http(), new ResolveEmailIdentityRequest(MessageId),
            downstream: () => ProblemDetailsHelper.Forbidden(AuthorizationResult.SystemFailureReasonCode));

        await AssertUnavailable(act);
        _standaloneQueries.Should().BeEmpty("an outage is not an answer about attachments");
    }

    [Fact]
    public async Task AMatch_WhoseNextAnswers403_WithTheSystemFailureReasonCodeAsAJsonElement_Is503Unavailable()
    {
        _archiveRows = new() { Eml(Id(0xE1)) };

        var act = async () => await Invoke(Http(), new ResolveEmailIdentityRequest(MessageId),
            downstream: () => ProblemWith(403, "reasonCode", JsonString(AuthorizationResult.SystemFailureReasonCode)));

        await AssertUnavailable(act);
    }

    [Fact]
    public async Task AMatch_WhoseNextAnswers403_WithAnUntypedProblemResult_ReadsItsReasonCode()
    {
        _archiveRows = new() { Eml(Id(0xE1)) };
        var problem = new ProblemDetails { Status = 403 };
        problem.Extensions["reasonCode"] = AuthorizationResult.SystemFailureReasonCode;

        var act = async () => await Invoke(Http(), new ResolveEmailIdentityRequest(MessageId),
            downstream: () => new UntypedValueResult(403, problem));

        await AssertUnavailable(act);
    }

    public static IEnumerable<object[]> RefusalsThatAreDecisions()
    {
        var upper = AuthorizationResult.SystemFailureReasonCode.ToUpperInvariant();
        yield return new object[] { "a decision's reason code", (Func<object?>)(() => ProblemDetailsHelper.Forbidden(InsufficientRights)) };
        yield return new object[] { "the hidden-document reason code", (Func<object?>)(() => ProblemDetailsHelper.Forbidden(InternalPlaneDocumentNarrowing.HiddenReasonCode)) };
        yield return new object[] { "a bare 403 with no body", (Func<object?>)(() => Results.StatusCode(403)) };
        yield return new object[] { "a 403 problem with no reason code", (Func<object?>)(() => ProblemWith(403, "traceId", "t")) };
        yield return new object[] { "a reason code of another case", (Func<object?>)(() => ProblemDetailsHelper.Forbidden(upper)) };
        yield return new object[] { "a reason code under another key", (Func<object?>)(() => ProblemWith(403, "ReasonCode", AuthorizationResult.SystemFailureReasonCode)) };
        yield return new object[] { "a reason code that is not a string", (Func<object?>)(() => ProblemWith(403, "reasonCode", 42)) };
        yield return new object[] { "a JsonElement reason code that is not a string", (Func<object?>)(() => ProblemWith(403, "reasonCode", JsonDocument.Parse("42").RootElement)) };
        yield return new object[] { "a null reason code", (Func<object?>)(() => ProblemWith(403, "reasonCode", null)) };
        yield return new object[] { "a 403 whose value is not a problem", (Func<object?>)(() => new UntypedValueResult(403, "forbidden")) };
    }

    [Theory]
    [MemberData(nameof(RefusalsThatAreDecisions))]
    public async Task AMatch_WhoseNextAnswers403_WithAnythingButTheSystemFailureCode_IsNotSaved(string _, Func<object?> downstream)
    {
        _archiveRows = new() { Eml(Id(0xE1)) };

        var result = await Invoke(Http(), new ResolveEmailIdentityRequest(MessageId), downstream);

        AssertPlainNotSaved(result);
        _nextCalls.Should().Be(1);
    }

    [Theory]
    [InlineData(400)]
    [InlineData(401)]
    [InlineData(404)]
    [InlineData(500)]
    [InlineData(503)]
    public async Task AMatch_WhoseNextAnswersAnotherStatus_PassesItThroughUnchanged_EvenWithTheSystemFailureCode(int status)
    {
        _archiveRows = new() { Eml(Id(0xE1)) };
        _standaloneRows = new() { Attachment(1, "A.pdf", "A.pdf") };
        var answer = ProblemWith(status, "reasonCode", AuthorizationResult.SystemFailureReasonCode);

        var result = await Invoke(Http(), new ResolveEmailIdentityRequest(MessageId), downstream: () => answer);

        result.Should().BeSameAs(answer);
        _standaloneQueries.Should().BeEmpty();
        _checks.Should().BeEmpty();
    }

    [Fact]
    public async Task AMatch_WhoseNextAnswersABareStatusOtherThan403_PassesItThroughUnchanged()
    {
        _archiveRows = new() { Eml(Id(0xE1)) };
        var answer = Results.StatusCode(401);

        var result = await Invoke(Http(), new ResolveEmailIdentityRequest(MessageId), downstream: () => answer);

        result.Should().BeSameAs(answer);
    }

    // ── not_saved: the attachments the caller may read ───────────────────────────────────────────────

    [Fact]
    public async Task NotSaved_NamesTheReadableStandaloneAttachments_AndCountsThemPerName()
    {
        using var cts = new CancellationTokenSource();
        var http = Http();
        http.RequestAborted = cts.Token;
        _standaloneRows = new()
        {
            Attachment(1, "Report.pdf", "Report.pdf"),
            Attachment(2, "report.PDF", "report.PDF"),       // the same name in another case: one name, count 2
            Attachment(3, "", "Fallback.docx"),              // no document name: counted under its file name
            Attachment(4, "Doc.pdf", "doc_stored.pdf"),      // two names, but ONE document counted under its document name
        };

        var result = await Invoke(http, new ResolveEmailIdentityRequest(MessageId));

        var response = result.Should().BeOfType<Ok<DocumentIdentityResponse>>().Subject.Value!;
        response.Resolved.Should().BeFalse();
        response.Reason.Should().Be("not_saved");
        response.SavedAttachmentNames.Should().Equal("Report.pdf", "Fallback.docx", "Doc.pdf", "doc_stored.pdf");
        var counts = response.SavedAttachmentCounts!;
        counts.Keys.Should().BeEquivalentTo("Report.pdf", "Fallback.docx", "Doc.pdf");
        counts["Report.pdf"].Should().Be(2);
        counts["REPORT.PDF"].Should().Be(2, "the counts are keyed case-insensitively");
        counts["Fallback.docx"].Should().Be(1);
        counts["Doc.pdf"].Should().Be(1);
        counts.Should().NotContainKey("doc_stored.pdf");

        // The all-at-once check: one read per document, as the caller, with their own token.
        _checks.Select(c => c.ResourceId).Should().Equal(Id(1).ToString(), Id(2).ToString(), Id(3).ToString(), Id(4).ToString());
        _checks.Should().OnlyContain(c => c.UserId == Oid && c.Operation == "read" && c.UserAccessToken == Token && c.CorrelationId == TraceId);
        _log.Warnings.Should().BeEmpty();
    }

    [Fact]
    public async Task NotSaved_ADocumentListedTwice_IsCheckedAndCountedOnce()
    {
        _standaloneRows = new() { Attachment(1, "A.pdf", "A.pdf"), Attachment(1, "A.pdf", "A.pdf") };

        var result = await Invoke(Http(), new ResolveEmailIdentityRequest(MessageId));

        var response = result.Should().BeOfType<Ok<DocumentIdentityResponse>>().Subject.Value!;
        response.SavedAttachmentNames.Should().Equal("A.pdf");
        response.SavedAttachmentCounts!["A.pdf"].Should().Be(1);
        _checks.Should().ContainSingle();
    }

    [Fact]
    public async Task NotSaved_WhenTheAllAtOnceCheckDenies_EachDocumentIsCheckedOnItsOwn_AndOnlyTheAllowedAreKept()
    {
        _standaloneRows = new() { Attachment(1, "A.pdf", "A.pdf"), Attachment(2, "B.pdf", "B.pdf"), Attachment(3, "C.pdf", "C.pdf") };
        _decide = id => id == Id(2) ? Deny(InsufficientRights) : Allow;

        var result = await Invoke(Http(), new ResolveEmailIdentityRequest(MessageId));

        var response = result.Should().BeOfType<Ok<DocumentIdentityResponse>>().Subject.Value!;
        response.SavedAttachmentNames.Should().Equal("A.pdf", "C.pdf");
        response.SavedAttachmentCounts!.Keys.Should().BeEquivalentTo("A.pdf", "C.pdf");
        // The all-at-once call stops at the first deny (A, B); then A, B and C one at a time.
        _checks.Select(c => c.ResourceId).Should().Equal(
            Id(1).ToString(), Id(2).ToString(), Id(1).ToString(), Id(2).ToString(), Id(3).ToString());
        _checks.Should().OnlyContain(c => c.UserId == Oid && c.Operation == "read" && c.UserAccessToken == Token && c.CorrelationId == TraceId,
            "each document is checked on its own exactly as the all-at-once call checks it");
        _log.Warnings.Should().BeEmpty("an ordinary deny is a decision, not a fault");
    }

    [Fact]
    public async Task NotSaved_WhenEveryDocumentIsDenied_TheAnswerIsTheOrdinaryNotSaved()
    {
        _standaloneRows = new() { Attachment(1, "A.pdf", "A.pdf"), Attachment(2, "B.pdf", "B.pdf") };
        _decide = _ => Deny(InsufficientRights);

        var result = await Invoke(Http(), new ResolveEmailIdentityRequest(MessageId));

        AssertPlainNotSaved(result);
    }

    [Fact]
    public async Task NotSaved_WhenTheAllAtOnceCheckAnswersTheSystemFailureDeny_TheFieldIsOmitted_AndTheDocumentsAreNotCheckedAgain()
    {
        _standaloneRows = new() { Attachment(1, "A.pdf", "A.pdf"), Attachment(2, "B.pdf", "B.pdf") };
        _decide = id => id == Id(2) ? Deny(AuthorizationResult.SystemFailureReasonCode) : Allow;

        var result = await Invoke(Http(), new ResolveEmailIdentityRequest(MessageId));

        AssertPlainNotSaved(result);
        _checks.Select(c => c.ResourceId).Should().Equal(Id(1).ToString(), Id(2).ToString());
        _log.Warnings.Should().ContainSingle().Which.Message.Should().Contain("access check of the saved attachments of the email faulted");
    }

    [Fact]
    public async Task NotSaved_WhenOneDocumentsOwnCheckAnswersTheSystemFailureDeny_TheFieldIsOmitted()
    {
        _standaloneRows = new() { Attachment(1, "A.pdf", "A.pdf"), Attachment(2, "B.pdf", "B.pdf"), Attachment(3, "C.pdf", "C.pdf") };
        // The all-at-once call stops at B (an ordinary deny); on its own, C answers that its check faulted.
        _decide = id => id == Id(2) ? Deny(InsufficientRights)
            : id == Id(3) ? Deny(AuthorizationResult.SystemFailureReasonCode)
            : Allow;

        var result = await Invoke(Http(), new ResolveEmailIdentityRequest(MessageId));

        AssertPlainNotSaved(result);
        _checks.Select(c => c.ResourceId).Should().Equal(
            Id(1).ToString(), Id(2).ToString(), Id(1).ToString(), Id(2).ToString(), Id(3).ToString());
        _checks.Should().OnlyContain(c => c.UserId == Oid && c.Operation == "read" && c.UserAccessToken == Token);
        _log.Warnings.Should().ContainSingle().Which.Message
            .Should().Contain(Id(3).ToString()).And.Contain("faulted");
    }

    [Fact]
    public async Task NotSaved_WhenTheStandaloneLookupThrows_TheFieldIsOmitted_AndTheAnswerIsStill200NotSaved()
    {
        _standaloneFault = new InvalidOperationException("standalone lookup down");

        var result = await Invoke(Http(), new ResolveEmailIdentityRequest(MessageId));

        AssertPlainNotSaved(result);
        var warning = _log.Warnings.Should().ContainSingle().Subject;
        warning.Exception.Should().BeSameAs(_standaloneFault);
        warning.Message.Should().Contain("could not be read");
        warning.Message.Should().NotContain(MessageId, "the message id identifies a message in the caller's mailbox");
        _checks.Should().BeEmpty();
    }

    [Fact]
    public async Task NotSaved_WhenTheAuthorizationServiceThrows_TheFieldIsOmitted()
    {
        _standaloneRows = new() { Attachment(1, "A.pdf", "A.pdf") };
        _decide = _ => throw new InvalidOperationException("authorization is down");

        var result = await Invoke(Http(), new ResolveEmailIdentityRequest(MessageId));

        AssertPlainNotSaved(result);
        _log.Warnings.Should().ContainSingle();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NotSaved_WithoutACallerObjectId_TheFieldIsOmitted_AndNothingIsLookedUpOrChecked(bool anonymousPrincipal)
    {
        var http = Http(withObjectId: false);
        if (anonymousPrincipal) http.User = new ClaimsPrincipal();
        _standaloneRows = new() { Attachment(1, "A.pdf", "A.pdf") };

        var result = await Invoke(http, new ResolveEmailIdentityRequest(MessageId));

        AssertPlainNotSaved(result);
        _standaloneQueries.Should().BeEmpty();
        _checks.Should().BeEmpty();
        _log.Warnings.Should().BeEmpty("having no caller to check for is not a fault");
    }

    [Fact]
    public async Task NotSaved_WithNoStandaloneAttachments_ChecksNothing_AndAnswersWithoutTheFields()
    {
        _standaloneRows = new();

        var result = await Invoke(Http(), new ResolveEmailIdentityRequest(MessageId));

        AssertPlainNotSaved(result);
        _standaloneQueries.Should().ContainSingle();
        _checks.Should().BeEmpty();
    }

    [Fact]
    public async Task NotSaved_WhenNoReadableDocumentHasAName_AnswersWithoutTheFields()
    {
        _standaloneRows = new() { Attachment(1, "", null), Attachment(2, null, "") };

        var result = await Invoke(Http(), new ResolveEmailIdentityRequest(MessageId));

        AssertPlainNotSaved(result);
        _checks.Should().HaveCount(2, "they were found and checked; they just carry no name to list");
    }

    [Fact]
    public async Task NotSaved_ANamelessDocumentAmongNamedOnes_AddsNoCountEntry()
    {
        _standaloneRows = new() { Attachment(1, "A.pdf", "A.pdf"), Attachment(2, "", null) };

        var result = await Invoke(Http(), new ResolveEmailIdentityRequest(MessageId));

        var response = result.Should().BeOfType<Ok<DocumentIdentityResponse>>().Subject.Value!;
        response.SavedAttachmentNames.Should().Equal("A.pdf");
        response.SavedAttachmentCounts!.Keys.Should().Equal("A.pdf");
    }

    [Fact]
    public async Task NotSaved_ForAnExternalCaller_ADocumentTheNarrowingHides_IsLeftOut()
    {
        _caller
            .Setup(r => r.ResolveAsync(It.IsAny<ClaimsPrincipal?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CallerSystemUserResolution.Unresolved("no-matching-systemuser"));
        var hidden = Id(2);
        _narrowing = (ids, _) =>
        {
            _narrowingCalls.Add(ids);
            var decided = ids.ToDictionary(
                id => new DocumentNarrowingRow(id, DocumentPermission.NotNarrowed, Guid.Empty, Guid.Empty),
                id => id == hidden ? DocumentNarrowingReason.OwnRestricted : DocumentNarrowingReason.Visible);
            return Task.FromResult(new DocumentNarrowingResult(decided, faulted: false));
        };
        _standaloneRows = new() { Attachment(1, "A.pdf", "A.pdf"), Attachment(2, "B.pdf", "B.pdf"), Attachment(3, "C.pdf", "C.pdf") };

        var result = await Invoke(Http(), new ResolveEmailIdentityRequest(MessageId));

        var response = result.Should().BeOfType<Ok<DocumentIdentityResponse>>().Subject.Value!;
        response.SavedAttachmentNames.Should().Equal("A.pdf", "C.pdf");
        response.SavedAttachmentCounts!.Keys.Should().BeEquivalentTo("A.pdf", "C.pdf");
        _narrowingCalls.Should().HaveCount(4, "one call over all three, then one per document");
        _narrowingCalls[0].Should().BeEquivalentTo(new[] { Id(1), Id(2), Id(3) });

        // Both checks name this surface in the narrowing log line, so an operator can tell which caller hid the
        // documents: the all-at-once check (1 of 3 hidden), then the hidden document's own check (1 of 1).
        _log.Entries.Select(e => e.Message).Should().Contain(
            m => m.StartsWith("[DOC-NARROWING] email-identity:saved-attachments: 1 of 3 document(s) hidden", StringComparison.Ordinal));
        _log.Entries.Select(e => e.Message).Should().Contain(
            m => m.StartsWith("[DOC-NARROWING] email-identity:saved-attachments: 1 of 1 document(s) hidden", StringComparison.Ordinal));
    }

    // ── ReadSavedAttachmentsAsync called directly ────────────────────────────────────────────────────

    [Fact]
    public async Task ReadSaved_WithASavedEml_ListsItsChildrenAndTheStandaloneOnes_NeverTheEmlItself()
    {
        var emlId = Id(0xE1);
        _documents
            .Setup(d => d.GetDocumentsByParentAsync(emlId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[]
            {
                Doc(emlId.ToString("D"), "RE_ Discovery.eml"),   // the lookup may answer the .eml itself
                Doc(Id(1).ToString("D"), "Child.pdf"),
                Doc("not-a-guid", "Garbage.pdf"),
                Doc(Guid.Empty.ToString("D"), "Empty.pdf"),
            });
        _standaloneRows = new() { Attachment(2, "Standalone.pdf", "Standalone.pdf"), Attachment(1, "Child.pdf", "Child.pdf") };
        var http = Http();

        var saved = await DocumentEmailIdentityFilter.ReadSavedAttachmentsAsync(
            emlId, excludedDocumentId: null, new DocumentUrlIdentityResolution.EmailKeys(MessageId, null), http, _log, CancellationToken.None);

        saved.Should().NotBeNull();
        saved!.Names.Should().Equal("Child.pdf", "Standalone.pdf");
        saved.Counts.Should().HaveCount(2);
        saved.Counts["Child.pdf"].Should().Be(1, "listed by both lookups, it is one document");
        _checks.Select(c => c.ResourceId).Should().Equal(Id(1).ToString(), Id(2).ToString());
        _documents.Verify(d => d.GetDocumentsByParentAsync(emlId, It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>
    /// Task 171: archiving a sent email also saves a copy of each attachment, so one attachment can be found twice. The sizes are those of
    /// the copies saved under the .eml (0: none recorded) and of the documents the email was sent with, all named the same.
    /// </summary>
    [Theory]
    [InlineData(new[] { 100 }, new[] { 100 }, 1, "the copy has the size of the document it was sent from")]
    [InlineData(new[] { 0 }, new[] { 100 }, 1, "a copy of unknown size stands for the document")]
    [InlineData(new[] { 200 }, new[] { 100 }, 2, "a file of another size is another file")]
    [InlineData(new[] { 100 }, new[] { 100, 100 }, 2, "one copy stands for one document only")]
    [InlineData(new[] { 0 }, new[] { 100, 300 }, 2, "one copy of unknown size stands for one document only")]
    [InlineData(new int[0], new[] { 100 }, 1, "a document sent with the email and not copied is saved")]
    public async Task ReadSaved_AnAttachmentFoundAsACopyAndAsTheDocumentItWasSentFrom_CountsOnce(
        int[] copies, int[] sentWith, int expected, string because)
    {
        var (emlId, communication) = (Id(0xE1), Id(0xC1));
        _documents
            .Setup(d => d.GetDocumentsByParentAsync(emlId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(copies.Select((size, i) => new DocumentEntity
            {
                Id = Id(0x10 + i).ToString("D"),
                Name = "A.pdf",
                FileSize = size == 0 ? null : size,
            }).ToList());
        _sentWithRows.AddRange(sentWith.Select((size, i) => new Entity("sprk_communicationattachment", Id(0x30 + i))
        {
            ["sprk_name"] = "A.pdf",
            ["sprk_document"] = new EntityReference("sprk_document", Id(0x20 + i)),
            ["doc.sprk_filesize"] = new AliasedValue("sprk_document", "sprk_filesize", size),
        }));

        var saved = await DocumentEmailIdentityFilter.ReadSavedAttachmentsAsync(
            emlId, excludedDocumentId: null, new DocumentUrlIdentityResolution.EmailKeys(MessageId, null), Http(), _log, CancellationToken.None,
            communication);

        saved!.Counts.Should().ContainKey("A.pdf", because).WhoseValue.Should().Be(expected, because);
        _log.Warnings.Should().BeEmpty();
    }

    [Fact]
    public async Task ReadSaved_WithoutASavedEml_NeverReadsTheChildrenOfAnEml()
    {
        _standaloneRows = new() { Attachment(2, "Standalone.pdf", "Standalone.pdf") };

        var saved = await DocumentEmailIdentityFilter.ReadSavedAttachmentsAsync(
            savedEmlId: null, excludedDocumentId: null, new DocumentUrlIdentityResolution.EmailKeys(MessageId, null), Http(), _log, CancellationToken.None);

        saved!.Names.Should().Equal("Standalone.pdf");
        _documents.Verify(d => d.GetDocumentsByParentAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ReadSaved_AnExcludedDocumentIsNeverListedOrChecked()
    {
        _standaloneRows = new() { Attachment(2, "Excluded.pdf", "Excluded.pdf"), Attachment(3, "Kept.pdf", "Kept.pdf") };

        var saved = await DocumentEmailIdentityFilter.ReadSavedAttachmentsAsync(
            savedEmlId: null, excludedDocumentId: Id(2), new DocumentUrlIdentityResolution.EmailKeys(MessageId, null), Http(), _log, CancellationToken.None);

        saved!.Names.Should().Equal("Kept.pdf");
        _checks.Select(c => c.ResourceId).Should().Equal(Id(3).ToString());
    }

    [Fact]
    public async Task ReadSaved_WithNothingToList_ReturnsEmptyNamesAndCounts_NotNull_AndChecksNothing()
    {
        var saved = await DocumentEmailIdentityFilter.ReadSavedAttachmentsAsync(
            savedEmlId: null, excludedDocumentId: null, new DocumentUrlIdentityResolution.EmailKeys(MessageId, null), Http(), _log, CancellationToken.None);

        saved.Should().NotBeNull();
        saved!.Names.Should().BeEmpty();
        saved.Counts.Should().BeEmpty();
        _checks.Should().BeEmpty();
    }

    [Fact]
    public async Task ReadSaved_WhenTheChildReadThrows_ReturnsNull_AndLogsTheSavedEmlId()
    {
        var emlId = Id(0xE1);
        var fault = new InvalidOperationException("children unreadable");
        _documents
            .Setup(d => d.GetDocumentsByParentAsync(emlId, It.IsAny<CancellationToken>()))
            .ThrowsAsync(fault);

        var saved = await DocumentEmailIdentityFilter.ReadSavedAttachmentsAsync(
            emlId, excludedDocumentId: null, new DocumentUrlIdentityResolution.EmailKeys(MessageId, null), Http(), _log, CancellationToken.None);

        saved.Should().BeNull();
        var warning = _log.Warnings.Should().ContainSingle().Subject;
        warning.Exception.Should().BeSameAs(fault);
        warning.Message.Should().Contain(emlId.ToString());
        _standaloneQueries.Should().BeEmpty("the standalone lookup does not run once the child read has failed");
    }

    [Fact]
    public async Task ReadSaved_WhenTheCallersOwnCancellationIsRequested_AFaultPropagates_NotSwallowed()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        _standaloneFault = new InvalidOperationException("cancelled mid-read");

        var act = async () => await DocumentEmailIdentityFilter.ReadSavedAttachmentsAsync(
            savedEmlId: null, excludedDocumentId: null, new DocumentUrlIdentityResolution.EmailKeys(MessageId, null), Http(), _log, cts.Token);

        await act.Should().ThrowAsync<InvalidOperationException>();
        _log.Warnings.Should().BeEmpty();
    }

    [Fact]
    public async Task ReadSaved_WithoutABearerToken_ChecksAreMadeWithANullToken()
    {
        _standaloneRows = new() { Attachment(1, "A.pdf", "A.pdf") };
        var http = Http(bearer: null);

        await DocumentEmailIdentityFilter.ReadSavedAttachmentsAsync(
            savedEmlId: null, excludedDocumentId: null, new DocumentUrlIdentityResolution.EmailKeys(MessageId, null), http, _log, CancellationToken.None);

        _checks.Should().ContainSingle().Which.UserAccessToken.Should().BeNull();
    }

    // ── helpers ──────────────────────────────────────────────────────────────────────────────────────

    private DefaultHttpContext Http(bool withObjectId = true, string? bearer = Token)
    {
        var services = new ServiceCollection()
            .AddSingleton(_entities.Object)
            .AddSingleton(_documents.Object)
            .AddSingleton(_authorization.Object)
            .AddSingleton(_identity.Object)
            .AddSingleton(_caller.Object)
            .AddSingleton<ILogger<DocumentEmailIdentityFilter>>(_log);
        if (_narrowing is not null)
        {
            services.AddSingleton(_narrowing);
        }

        var http = new DefaultHttpContext { RequestServices = services.BuildServiceProvider(), TraceIdentifier = TraceId };
        if (withObjectId)
        {
            http.User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("oid", Oid) }, "unit-test"));
        }

        if (bearer is not null)
        {
            http.Request.Headers.Authorization = $"Bearer {bearer}";
        }

        return http;
    }

    private EndpointFilterDelegate Next(Func<object?>? downstream = null) => context =>
    {
        _nextCalls++;
        _documentIdSeenByNext = context.HttpContext.Request.RouteValues["documentId"];
        _resolutionSeenByNext = context.HttpContext.Items[DocumentUrlIdentityFilter.ResolutionItemKey];
        return ValueTask.FromResult(downstream is null ? Downstream : downstream());
    };

    private ValueTask<object?> Invoke(HttpContext http, ResolveEmailIdentityRequest? request, Func<object?>? downstream = null) =>
        new DocumentEmailIdentityFilter().InvokeAsync(new DefaultEndpointFilterInvocationContext(http, request), Next(downstream));

    private static void AssertPlainNotSaved(object? result)
    {
        var response = result.Should().BeOfType<Ok<DocumentIdentityResponse>>().Subject.Value!;
        response.Should().Be(DocumentIdentityResponse.NoIdentity("not_saved"));
        response.SavedAttachmentNames.Should().BeNull();
        response.SavedAttachmentCounts.Should().BeNull();
    }

    private static async Task AssertUnavailable(Func<Task> act)
    {
        var problem = (await act.Should().ThrowAsync<SdapProblemException>()).Which;
        problem.StatusCode.Should().Be(503);
        problem.Code.Should().Be("identity_resolution_unavailable");
        problem.Detail.Should().Be(DocumentUrlIdentityResolution.EmailLookupUnavailable().Detail);
    }

    private static Guid Id(int n) => new($"00000000-0000-0000-0000-{n:x12}");

    private static AuthorizationResult Deny(string reasonCode) =>
        new() { IsAllowed = false, ReasonCode = reasonCode, RuleName = "Unit" };

    private static Entity Eml(Guid id) => new("sprk_document", id)
    {
        ["sprk_documentname"] = "RE: Discovery schedule",
        ["sprk_filename"] = "RE_ Discovery schedule.eml",
    };

    private static Entity Attachment(int n, string? name, string? fileName)
    {
        var row = new Entity("sprk_document", Id(n));
        if (name is not null) row["sprk_documentname"] = name;
        if (fileName is not null) row["sprk_filename"] = fileName;
        return row;
    }

    private static DocumentEntity Doc(string id, string name) => new() { Id = id, Name = name };

    private static JsonElement JsonString(string value) => JsonDocument.Parse(JsonSerializer.Serialize(value)).RootElement;

    private static IResult ProblemWith(int status, string key, object? value)
    {
        var problem = new ProblemDetails { Status = status };
        problem.Extensions[key] = value;
        return TypedResults.Problem(problem);
    }

    /// <summary>A result that offers its status and an UNTYPED value only, as a custom result might.</summary>
    private sealed class UntypedValueResult(int status, object? value) : IResult, IStatusCodeHttpResult, IValueHttpResult
    {
        public int? StatusCode => status;
        public object? Value => value;
        public Task ExecuteAsync(HttpContext httpContext) => Task.CompletedTask;
    }

    private sealed record LogEntry(LogLevel Level, string Message, Exception? Exception);

    private sealed class CapturingLogger<T> : ILogger<T>
    {
        private readonly List<LogEntry> _entries = new();

        public IEnumerable<LogEntry> Warnings => _entries.Where(e => e.Level == LogLevel.Warning).ToList();

        public IEnumerable<LogEntry> Entries => _entries.ToList();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            _entries.Add(new LogEntry(logLevel, formatter(state, exception), exception));
    }
}
