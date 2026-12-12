using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Tests.Integration.Contract.Signals;
using Xunit;
using static Sprk.Bff.Api.Tests.Api.Communication.CommunicationRecordAuthorizationHost;

namespace Sprk.Bff.Api.Tests.Api.Communication;

/// <summary>
/// spaarkeai-mcp-bff-api-r2 task 040 (step 2, ADR-028 constraint): the frozen response bytes of <c>POST /api/communications/send</c>,
/// recorded on the code BEFORE the Send checks of <c>CommunicationAuthorizationFilter</c> and
/// <c>CommunicationRecordAuthorizationFilter</c> moved into one shared method (which <c>spaarke_send_email</c> also calls). Each case
/// pins status, Content-Type and the body bytes; the only normalisations are the per-request ids (<see cref="GoldenContract.VolatileFields"/>),
/// <c>sentAt</c>, and, on the success case only, generated GUIDs (the communication id is minted per run).
/// </summary>
/// <remarks>
/// <para>Runs through the REAL endpoint mapping and filter chain on <see cref="CommunicationRecordAuthorizationHost"/>, which substitutes
/// only module boundaries (the access data source behind the real AuthorizationService, the probe's virtual seams, the caller resolver,
/// the channel senders). A failing case here means the REST bytes changed: that is an escalation to the owner (POML 040 trigger), never a
/// reason to edit the expected text.</para>
/// <para>The expected bodies live in this file (not in golden files) so the contract and its proof are one reviewable diff.</para>
/// </remarks>
[Trait("Category", "Contract")]
public sealed class CommunicationSendContractBaselineTests : IClassFixture<CommunicationRecordAuthorizationHost>
{
    private const string SendRoute = "/api/communications/send";
    private const string MatterSet = "sprk_matters";
    private const string ProblemJson = "application/problem+json";

    // ── The frozen bodies (recorded 2026-12-02 on 82c75f0a70, before the extraction) ─────────────────────────

    /// <summary>
    /// The success body, re-recorded 2026-12-09 (bff-performance-r1 task 021, owner decision #d021): the ONE intended change is
    /// <c>archivalWarning</c>, from a string (the inline .eml archive's failure text on this host) to null. The host's queue now
    /// answers, as production's does, so the email's post-send work (the .eml archive among it) is queued: <c>archivedDocumentId</c>
    /// and <c>archivalWarning</c> are both null, meaning "archive pending". Every other member, value and the order are unchanged.
    /// </summary>
    private const string SentBody =
        """{"communicationId":"<guid-1>","graphMessageId":"<volatile>","status":659490002,"sentAt":"<volatile>","from":"noreply@contoso.com","correlationId":"<volatile>","archivedDocumentId":null,"archivalWarning":null,"attachmentCount":0,"attachmentRecordWarning":null}""";

    private const string NoRecipientBody =
        """{"type":"https://spaarke.com/errors/VALIDATION_ERROR","title":"Validation Error","detail":"At least one recipient (To) is required.","status":400,"correlationId":"<volatile>","extensions":{"code":"VALIDATION_ERROR","correlationId":"<volatile>"}}""";

    /// <summary>THE one record deny of the send route: every body-id deny and the caller preconditions answer exactly this.</summary>
    private const string SendDenyBody =
        """{"type":"https://tools.ietf.org/html/rfc9110#section-15.5.4","title":"Forbidden","status":403,"detail":"Access denied","reasonCode":"sdap.access.deny.communication.send","traceId":"<volatile>"}""";

    private const string AttachmentLimitBody =
        """{"type":"https://spaarke.com/errors/ATTACHMENT_LIMIT_EXCEEDED","title":"Too Many Attachments","detail":"Maximum 150 attachments allowed. Received 151.","status":400,"correlationId":"<volatile>","extensions":{"code":"ATTACHMENT_LIMIT_EXCEEDED","correlationId":"<volatile>"}}""";

    /// <summary>The identity filter's no-oid answer: no traceId member (ProblemDetailsHelper.Forbidden without one).</summary>
    private const string NoOidBody =
        """{"type":"https://tools.ietf.org/html/rfc9110#section-15.5.4","title":"Forbidden","status":403,"detail":"Access denied","reasonCode":"COMMUNICATION_NOT_AUTHORIZED"}""";

    /// <summary>An app-only caller (recorded 2026-12-02 on 0c20e1dfa0: the one intended change, D-040-4).</summary>
    private const string AppOnlyBody =
        """{"type":"https://tools.ietf.org/html/rfc9110#section-15.5.2","title":"Unauthorized","status":401,"detail":"Authentication required to send communications."}""";

    private static readonly Guid Matter = Guid.Parse("04004004-0400-4400-8400-000000000001");
    private static readonly Guid UnreadableDocument = Guid.Parse("04004004-0400-4400-8400-000000000002");

    private readonly CommunicationRecordAuthorizationHost _host;

    public CommunicationSendContractBaselineTests(CommunicationRecordAuthorizationHost host)
    {
        _host = host;
        _host.Reset();
    }

    // ── success ──────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Send_AnAuthorizedEmailFiledToAMatter_Returns200WithTodaysBody()
    {
        _host.Probe.Grant(MatterSet, Matter, AccessRights.Read | AccessRights.AppendTo);

        var response = await _host.SendAsync(Request(HttpMethod.Post, SendRoute, SendBody(association: ("sprk_matter", Matter))));

        await AssertFrozenAsync(response, 200, "application/json; charset=utf-8", SentBody, generatedGuids: true);
        _host.EmailSender.Sent.Should().ContainSingle();
        _host.SubmittedJobs.Should().ContainSingle(j => j.JobType == CommunicationPostSendJobHandler.JobTypeName,
            "the body records the queued shape (task 021, #d021)");
    }

    // ── a 400 the service raises ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Send_NoRecipient_Returns400ValidationErrorFromTheService()
    {
        var response = await _host.SendAsync(Request(HttpMethod.Post, SendRoute, SendBody(to: Array.Empty<string>())));

        await AssertFrozenAsync(response, 400, ProblemJson, NoRecipientBody);
        _host.EmailSender.Sent.Should().BeEmpty();
    }

    // ── the record deny (sdap.access.deny.communication.send) ────────────────────────────────────────────────

    [Fact]
    public async Task Send_AnAttachmentTheCallerCannotRead_Returns403SendDeny()
    {
        await _host.SeedAttachmentAsync(UnreadableDocument, "b!drive-161", "item-denied");
        _host.Access.GrantDocument(UnreadableDocument, AccessRights.None);

        var response = await _host.SendAsync(Request(HttpMethod.Post, SendRoute,
            SendBody(attachments: new[] { UnreadableDocument.ToString() })));

        await AssertFrozenAsync(response, 403, ProblemJson, SendDenyBody);
        _host.EmailSender.Sent.Should().BeEmpty();
    }

    [Fact]
    public async Task Send_AnAssociationWithoutAppendTo_Returns403SendDeny()
    {
        _host.Probe.Grant(MatterSet, Matter, AccessRights.Read); // readable, not attachable

        var response = await _host.SendAsync(Request(HttpMethod.Post, SendRoute, SendBody(association: ("sprk_matter", Matter))));

        await AssertFrozenAsync(response, 403, ProblemJson, SendDenyBody);
        _host.EmailSender.Sent.Should().BeEmpty();
    }

    // ── the attachment-limit refusal ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Send_151Attachments_Returns400AttachmentLimitExceeded()
    {
        var ids = Enumerable.Range(1, 151)
            .Select(n => Guid.Parse("04004004-0400-4400-8400-" + n.ToString("D12", System.Globalization.CultureInfo.InvariantCulture)).ToString())
            .ToArray();

        var response = await _host.SendAsync(Request(HttpMethod.Post, SendRoute, SendBody(attachments: ids)));

        await AssertFrozenAsync(response, 400, ProblemJson, AttachmentLimitBody);
        _host.Access.DocumentCalls.Should().BeEmpty();
    }

    // ── the identity refusals ────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Send_Unauthenticated_Returns401()
    {
        // DEFERRED, not FR-05 (task 036 notes): this test keeps a second host only because CommunicationRecordAuthorizationHost's test
        // auth handler (RecordAuthTestAuthHandler) has no anonymous mode, and that file is outside task 036's file list (it is also the
        // host of the send-email, private-message, thread and route-budget classes). A header the handler honours, like NoOidHeader, would
        // let this test use the class host; that edit needs the owner's OK.
        using var anonymous = _host.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddAuthentication().AddScheme<AuthenticationSchemeOptions, AnonymousAuthHandler>(AnonymousAuthHandler.SchemeName, _ => { });
            services.PostConfigure<AuthenticationOptions>(o =>
            {
                o.DefaultAuthenticateScheme = AnonymousAuthHandler.SchemeName;
                o.DefaultChallengeScheme = AnonymousAuthHandler.SchemeName;
            });
        }));
        using var client = anonymous.CreateClient();

        var response = await client.SendAsync(Request(HttpMethod.Post, SendRoute, SendBody(), withToken: false));

        await AssertFrozenAsync(response, 401, string.Empty, string.Empty);
        _host.EmailSender.Sent.Should().BeEmpty();
    }

    [Fact]
    public async Task Send_NoOidClaim_Returns403CommunicationNotAuthorized()
    {
        var response = await _host.SendAsync(Request(HttpMethod.Post, SendRoute, SendBody(), withOid: false));

        await AssertFrozenAsync(response, 403, ProblemJson, NoOidBody);
        _host.EmailSender.Sent.Should().BeEmpty();
    }

    /// <summary>
    /// An app-only token (sub == oid, an app role, no scp, no idtyp: the shape this tenant issues) is refused as a missing user. This is
    /// the ONE intended change to the route's bytes in task 040 (uac-r2 review: the shared send method refuses
    /// <c>CallerIdentity.IsApplication</c>; before, such a caller reached the record checks and, with no records to check, was allowed).
    /// Recorded 2026-12-02 on 0c20e1dfa0; <c>notes/040-decisions.md</c> D-040-4.
    /// </summary>
    [Fact]
    public async Task Send_AnAppOnlyToken_Returns401UserContextRequired_AndSendsNothing()
    {
        _host.Probe.Grant(MatterSet, Matter, AccessRights.Read | AccessRights.AppendTo);

        var response = await _host.SendAsync(Request(HttpMethod.Post, SendRoute, SendBody(association: ("sprk_matter", Matter)), appShaped: true));

        await AssertFrozenAsync(response, 401, ProblemJson, AppOnlyBody);
        _host.EmailSender.Sent.Should().BeEmpty();
        _host.Probe.Calls.Should().BeEmpty("refused from the principal, before any Dataverse call");
    }

    // ── no bearer token / no resolvable caller → the route deny ──────────────────────────────────────────────

    [Fact]
    public async Task Send_NoBearerToken_Returns403SendDeny()
    {
        var response = await _host.SendAsync(Request(HttpMethod.Post, SendRoute, SendBody(), withToken: false));

        await AssertFrozenAsync(response, 403, ProblemJson, SendDenyBody);
        _host.EmailSender.Sent.Should().BeEmpty();
    }

    [Fact]
    public async Task Send_CallerNotResolvedToASystemUser_Returns403SendDeny()
    {
        _host.Callers.Reset();
        _host.Callers.Setup(r => r.ResolveAsync(It.IsAny<ClaimsPrincipal?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CallerSystemUserResolution.Unresolved("no systemuser"));

        var response = await _host.SendAsync(Request(HttpMethod.Post, SendRoute, SendBody()));

        await AssertFrozenAsync(response, 403, ProblemJson, SendDenyBody);
        _host.EmailSender.Sent.Should().BeEmpty();
    }

    // ── helpers ──────────────────────────────────────────────────────────────────────────────────────────────

    private static object SendBody(
        string[]? to = null,
        string[]? attachments = null,
        (string Type, Guid Id)? association = null) => new
        {
            to = to ?? new[] { "recipient@outside.com" },
            subject = "Re: the matter",
            body = "<p>Please see attached.</p>",
            communicationType = "Email",
            sendMode = "SharedMailbox",
            attachmentDocumentIds = attachments,
            associations = association is { } a ? new object[] { new { entityType = a.Type, entityId = a.Id } } : null,
        };

    /// <summary>
    /// Success-body members whose VALUE changes per run, beyond <see cref="GoldenContract.VolatileFields"/>: <c>sentAt</c> (the clock),
    /// <c>graphMessageId</c> (the per-request correlation id: Graph sendMail returns no message id). Task 021 (#d021): <c>archivalWarning</c>
    /// left this set; with the archive queued its value is a fixed null, so it is pinned like every other member. The members
    /// themselves, their order and every other value stay pinned.
    /// </summary>
    private static readonly Regex VolatileSuccessMembers = new(
        "(\"(?:sentAt|graphMessageId)\"\\s*:\\s*)\"[^\"]*\"", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>Status, Content-Type and the normalised body, exactly.</summary>
    private static async Task AssertFrozenAsync(
        HttpResponseMessage response, int status, string contentType, string body, bool generatedGuids = false)
    {
        var observed = await GoldenContract.ObserveAsync(response);
        var actualBody = VolatileSuccessMembers.Replace(
            GoldenContract.Normalize(observed.Body, generatedGuids), "$1\"" + GoldenContract.VolatilePlaceholder + "\"");

        (observed.Status == status && observed.ContentType == contentType && actualBody == body).Should().BeTrue(
            $"the REST bytes of POST {SendRoute} are frozen (task 040).{Environment.NewLine}"
            + $"  expected: {status} {contentType}{Environment.NewLine}{body}{Environment.NewLine}"
            + $"  actual:   {observed.Status} {observed.ContentType}{Environment.NewLine}{actualBody}");
    }

    /// <summary>Authenticates nobody: the route's own authentication challenge answers.</summary>
    private sealed class AnonymousAuthHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string SchemeName = "SendContractAnonymous";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync() => Task.FromResult(AuthenticateResult.NoResult());
    }
}
