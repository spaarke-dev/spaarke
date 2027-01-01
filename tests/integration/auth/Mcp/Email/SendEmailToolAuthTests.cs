// AUTH: spaarke_send_email is app-only and sends only what POST /api/communications/send would send, as the caller; spaarke_compose_email
// drafts, as the caller, and never names a document outside the matter (spaarkeai-mcp-bff-api-r2 task 040; spec FR-12, NFR-05, NFR-06;
// ADR-015, ADR-028, ADR-045). KEEP path: auth.
//
// WHAT RUNS: the tools' RunAsync over the REAL send authorization (CommunicationRecordAuthorizationFilter.AuthorizeSendAsCallerAsync), the
// REAL CommunicationService.SendAsync and the REAL matter-document read on the send route's contract host (EmailToolsWorld); the REAL BFF
// host's tools/list (McpProgramHostFactory) for visibility; McpToolAuthorization.ValidateTool on the real tool.

using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Api.Mcp;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Documents;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Email;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Tests.Api.Communication;
using Sprk.Bff.Api.Tests.Api.Mcp;
using Xunit;
using static Sprk.Bff.Api.Tests.Api.Communication.CommunicationRecordAuthorizationHost;

namespace Sprk.Bff.Api.Tests.Integration.Auth.Mcp.Email;

public sealed class SendEmailToolAuthTests : IClassFixture<CommunicationRecordAuthorizationHost>, IClassFixture<McpProgramHostFactory>
{
    // bff-test-host-sharing-r1 task 035: one host per harness. The send tests share the communication contract host
    // (CommunicationRecordAuthorizationHost, through _world); the tools/list test shares the real MCP host (McpProgramHostFactory, _mcpHost).
    // McpProgramHostFactory holds no per-test state (the test only reads the catalog the host registered at start-up), so it needs no reset.

    private const string SendRoute = "/api/communications/send";

    private static readonly Guid Matter = Guid.Parse("04004004-0400-4400-8400-0000000000a1");
    private static readonly Guid OtherMatter = Guid.Parse("04004004-0400-4400-8400-0000000000a2");
    private static readonly Guid MatterDocument = Guid.Parse("04004004-0400-4400-8400-0000000000b1");
    private static readonly Guid OtherMattersDocument = Guid.Parse("04004004-0400-4400-8400-0000000000b2");
    private static readonly Guid UnknownDocument = Guid.Parse("04004004-0400-4400-8400-0000000000b3");

    /// <summary>A document name the caller must never see from another matter.</summary>
    private const string ForeignName = "SECRET-FOREIGN-040.pdf";

    private readonly EmailToolsWorld _world;
    private readonly McpProgramHostFactory _mcpHost;

    public SendEmailToolAuthTests(CommunicationRecordAuthorizationHost host, McpProgramHostFactory mcpHost)
    {
        _world = new EmailToolsWorld(host);
        _mcpHost = mcpHost;
    }

    private static string Serialized(CallToolResult result) => JsonSerializer.Serialize(result, McpJsonUtilities.DefaultOptions);

    private static (string ReasonCode, int Status, string Message) ErrorOf(CallToolResult result)
    {
        result.IsError.Should().BeTrue(Serialized(result));
        var body = result.StructuredContent!.Value;
        return (body.GetProperty("reasonCode").GetString()!, body.GetProperty("status").GetInt32(), body.GetProperty("message").GetString()!);
    }

    // ---- visibility (NFR-06): the model can draft, never send ------------------------------------------------------------------

    [Fact]
    public async Task ToolsList_AsTheModelSeesIt_HasComposeAndNotSend_AndSendIsAppOnly()
    {
        using var client = _mcpHost.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, McpEndpoints.LegalOperationsRoute)
        {
            Content = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"tools/list","params":{}}""", Encoding.UTF8, "application/json"),
        };
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Accept.ParseAdd("text/event-stream");
        request.Headers.Authorization = new("Bearer", McpProgramHostFactory.MintToken(Guid.Parse("04004004-0400-4400-8400-0000000000c1")));

        using var response = await client.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        var json = body.TrimStart().StartsWith('{')
            ? body
            : string.Join("\n", body.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.StartsWith("data:", StringComparison.Ordinal)).Select(l => l[5..].TrimStart()));
        using var doc = JsonDocument.Parse(json);
        var tools = doc.RootElement.GetProperty("result").GetProperty("tools").EnumerateArray().ToList();

        // MCP Apps: a tool with no _meta.ui.visibility is visible to the model and the app; the host lists to the model only what names "model".
        static string[] VisibilityOf(JsonElement tool) =>
            tool.TryGetProperty("_meta", out var meta) && meta.TryGetProperty("ui", out var ui) && ui.TryGetProperty("visibility", out var v)
                ? v.EnumerateArray().Select(x => x.GetString()!).ToArray()
                : ["model", "app"];
        var modelSees = tools.Where(t => VisibilityOf(t).Contains("model")).Select(t => t.GetProperty("name").GetString()).ToList();

        modelSees.Should().Contain(ComposeEmailTool.ToolName).And.NotContain(SendEmailTool.ToolName);
        var send = tools.Single(t => t.GetProperty("name").GetString() == SendEmailTool.ToolName);
        VisibilityOf(send).Should().Equal("app");
        send.GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean().Should().BeFalse();
        send.GetProperty("annotations").GetProperty("destructiveHint").GetBoolean().Should().BeTrue();
        send.GetProperty("annotations").GetProperty("idempotentHint").GetBoolean().Should().BeTrue();
        var compose = tools.Single(t => t.GetProperty("name").GetString() == ComposeEmailTool.ToolName);
        compose.GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean().Should().BeTrue();
        compose.GetProperty("_meta").GetProperty("ui").GetProperty("resourceUri").GetString().Should().Be("ui://spaarke/email-compose.html");
    }

    [Fact]
    public void ValidateTool_SendDeclaredModelVisible_RefusesStartup()
    {
        var services = new ServiceCollection().BuildServiceProvider();

        var asBuilt = new SendEmailTool().Create(services);
        var accept = () => McpToolAuthorization.ValidateTool(asBuilt, typeof(SendEmailTool));
        accept.Should().NotThrow();
        McpToolAuthorization.ModelCallableWrites.Should().NotContain(SendEmailTool.ToolName, "the send is never a model-callable write");

        foreach (var meta in new JsonObject?[]
                 {
                     new() { ["ui"] = new JsonObject { ["visibility"] = new JsonArray("model", "app") } },
                     new() { ["ui"] = new JsonObject { ["visibility"] = new JsonArray("model") } },
                     new() { ["ui"] = new JsonObject() },
                     null,
                 })
        {
            var tool = new SendEmailTool().Create(services);
            tool.ProtocolTool.Meta = meta;
            var refuse = () => McpToolAuthorization.ValidateTool(tool, typeof(SendEmailTool));
            refuse.Should().Throw<InvalidOperationException>(meta?.ToJsonString() ?? "null");
        }
    }

    // ---- every REST refusal, mirrored: same reasonCode and status, nothing sent ------------------------------------------------

    [Fact]
    public async Task SendEmail_NoCaller_IsUserContextRequiredLikeTheSharedMethod_AndNothingIsSent()
    {
        var method = await CommunicationRecordAuthorizationFilter.AuthorizeSendAsCallerAsync(null, SendRequest(), CancellationToken.None);

        var result = await _world.SendAsync(null, EmailToolsWorld.SendArguments(Matter));

        var (code, status, _) = ErrorOf(result);
        method.Outcome.Should().Be(CommunicationSendAccessOutcome.UserContextRequired);
        (code, status).Should().Be((method.ReasonCode!, method.Status));
        code.Should().Be(DataverseUserClientErrorCodes.UserContextRequired);
        status.Should().Be(StatusCodes.Status401Unauthorized);
        _world.SendCalls.Should().Be(0);
        _world.Host.Probe.Calls.Should().BeEmpty("no caller, no Dataverse call");
        _world.Host.Access.DocumentCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task SendEmail_NoOid_IsRestsCommunicationNotAuthorized403_AndNothingIsSent()
    {
        var rest = await RestAsync(RestBody(), withOid: false);

        var result = await _world.SendAsync(_world.CallerContext(withOid: false), EmailToolsWorld.SendArguments(Matter));

        var (code, status, _) = ErrorOf(result);
        (code, status).Should().Be((rest.ReasonCode, rest.Status));
        code.Should().Be(CommunicationAuthorizationFilter.NotAuthorizedReasonCode);
        status.Should().Be(StatusCodes.Status403Forbidden);
        _world.SendCalls.Should().Be(0);
        _world.Host.EmailSender.Sent.Should().BeEmpty();
    }

    [Fact]
    public async Task SendEmail_AnAttachmentTheCallerCannotRead_IsRestsSendDeny403_AndNothingIsSent()
    {
        // The document IS the matter's; the caller may not read it, so the shared method refuses (it runs before the same-matter check).
        _world.CallerMay(Matter, AccessRights.Read | AccessRights.AppendTo);
        await _world.DocumentOfMatterAsync(MatterDocument, Matter);
        _world.Host.Access.GrantDocument(MatterDocument, AccessRights.None);
        var rest = await RestAsync(RestBody(attachments: [MatterDocument], association: Matter));
        _world.Host.Access.DocumentCalls.Clear();
        _world.Host.Documents.Invocations.Clear();

        var result = await _world.SendAsync(_world.CallerContext(), EmailToolsWorld.SendArguments(Matter, attachments: [MatterDocument]));

        var (code, status, _) = ErrorOf(result);
        (code, status).Should().Be((rest.ReasonCode, rest.Status));
        code.Should().Be(CommunicationRecordAuthorizationFilter.SendDenyReasonCode);
        status.Should().Be(StatusCodes.Status403Forbidden);
        _world.Host.Access.DocumentCalls.Should().Contain(MatterDocument, "the refusal is the shared method's document-read check");
        _world.Host.Documents.Invocations.Should().BeEmpty("the document is never read for the same-matter check once the shared method refused");
        _world.SendCalls.Should().Be(0);
        _world.Host.EmailSender.Sent.Should().BeEmpty();
    }

    [Fact]
    public async Task SendEmail_AMatterWithoutAppendTo_IsRestsSendDeny403_AndNothingIsSent()
    {
        _world.CallerMay(Matter, AccessRights.Read); // readable, not attachable
        var rest = await RestAsync(RestBody(association: Matter));

        var result = await _world.SendAsync(_world.CallerContext(), EmailToolsWorld.SendArguments(Matter));

        var (code, status, _) = ErrorOf(result);
        (code, status).Should().Be((rest.ReasonCode, rest.Status));
        code.Should().Be(CommunicationRecordAuthorizationFilter.SendDenyReasonCode);
        _world.SendCalls.Should().Be(0);
        _world.Host.EmailSender.Sent.Should().BeEmpty();
    }

    [Fact]
    public async Task SendEmail_151Attachments_IsRestsAttachmentLimitExceeded400_BeforeAnyQuery()
    {
        var ids = Enumerable.Range(1, 151)
            .Select(n => Guid.Parse("04004004-0400-4400-8401-" + n.ToString("D12", System.Globalization.CultureInfo.InvariantCulture)))
            .ToArray();
        var rest = await RestAsync(RestBody(attachments: ids));
        _world.Host.Access.DocumentCalls.Clear();
        _world.Host.Probe.Calls.Clear();

        var result = await _world.SendAsync(_world.CallerContext(), EmailToolsWorld.SendArguments(Matter, attachments: ids));

        var (code, status, _) = ErrorOf(result);
        (code, status).Should().Be((rest.ReasonCode, rest.Status));
        code.Should().Be("ATTACHMENT_LIMIT_EXCEEDED");
        status.Should().Be(StatusCodes.Status400BadRequest);
        _world.Host.Access.DocumentCalls.Should().BeEmpty();
        _world.Host.Probe.Calls.Should().BeEmpty("the limit is answered before any query, as over REST");
        _world.SendCalls.Should().Be(0);
    }

    // ---- the same-matter check: the document's own matter (task 011 D4; decision D7, #3206) ------------------------------------
    // It runs AFTER the shared send authorization, so it never tells a caller anything about a document they cannot read.

    [Fact]
    public async Task SendEmail_AMatterDocumentBeyondTheFirst50ListRows_IsAcceptedAndSent()
    {
        // The matter's list source returns at most 50 rows in no useful order (#3206): the attachment is the matter's but is not among them.
        _world.CallerMay(Matter, AccessRights.Read | AccessRights.AppendTo);
        var listed = Enumerable.Range(1, 50)
            .Select(n => (Guid.Parse("04004004-0400-4400-8403-" + n.ToString("D12", System.Globalization.CultureInfo.InvariantCulture)), $"listed-{n}.pdf"))
            .ToArray();
        _world.MatterHasDocuments(Matter, listed);
        await _world.DocumentOfMatterAsync(MatterDocument, Matter);
        // The send seam is stubbed: this test is about what reaches the service (the attachment id), not the service's own container checks.
        _world.SendThrough = (_, _, _) => Task.FromResult(new SendCommunicationResponse
        {
            CommunicationId = Guid.Parse("04004004-0400-4400-8400-0000000000d1"),
            GraphMessageId = "graph-040",
            Status = CommunicationStatus.Send,
            SentAt = new DateTimeOffset(2026, 12, 2, 9, 0, 0, TimeSpan.Zero),
            From = "shared@firm.test",
        });

        var result = await _world.SendAsync(_world.CallerContext(), EmailToolsWorld.SendArguments(Matter, attachments: [MatterDocument]));

        result.IsError.Should().NotBe(true, Serialized(result));
        _world.SendCalls.Should().Be(1);
        _world.SendRequests.Single().AttachmentDocumentIds.Should().Equal(MatterDocument.ToString("D"));
    }

    [Theory]
    [InlineData("another matter's document")]
    [InlineData("a document with no matter")]
    public async Task SendEmail_AReadableAttachmentOfAnotherMatterOrNone_IsOneNeutralRefusal_AndNothingIsSent(string which)
    {
        _world.CallerMay(Matter, AccessRights.Read | AccessRights.AppendTo);
        await _world.DocumentOfMatterAsync(MatterDocument, Matter);
        // Readable (the shared method allows it): only the same-matter check can refuse it.
        await _world.DocumentOfMatterAsync(OtherMattersDocument, which == "a document with no matter" ? null : OtherMatter, ForeignName);

        var result = await _world.SendAsync(
            _world.CallerContext(), EmailToolsWorld.SendArguments(Matter, attachments: [MatterDocument, OtherMattersDocument]));

        var (code, status, message) = ErrorOf(result);
        code.Should().Be(SendEmailTool.AttachmentNotInMatterReasonCode);
        status.Should().Be(StatusCodes.Status400BadRequest);
        Serialized(result).Should().NotContain(OtherMattersDocument.ToString("D")).And.NotContain(ForeignName, "the refusal never says which id");
        message.Should().Be(SendEmailTool.AttachmentNotInMatter.Message);
        _world.SendCalls.Should().Be(0);
        _world.Host.EmailSender.Sent.Should().BeEmpty();
    }

    [Fact]
    public async Task SendEmail_AnUnknownAttachmentId_IsRefusedByTheSharedMethod_BeforeTheDocumentIsRead_AndNothingIsSent()
    {
        _world.CallerMay(Matter, AccessRights.Read | AccessRights.AppendTo);
        await _world.DocumentOfMatterAsync(MatterDocument, Matter);

        // UnknownDocument is not granted to the caller: the shared method's document-read check refuses it (REST's 403 deny), not the same-matter check.
        var result = await _world.SendAsync(
            _world.CallerContext(), EmailToolsWorld.SendArguments(Matter, attachments: [MatterDocument, UnknownDocument]));

        var (code, status, message) = ErrorOf(result);
        code.Should().Be(CommunicationRecordAuthorizationFilter.SendDenyReasonCode);
        status.Should().Be(StatusCodes.Status403Forbidden);
        message.Should().NotContain(UnknownDocument.ToString("D"));
        Serialized(result).Should().NotContain(UnknownDocument.ToString("D"));
        _world.Host.Documents.Invocations.Should().BeEmpty("the same-matter check never ran");
        _world.SendCalls.Should().Be(0);
        _world.Host.EmailSender.Sent.Should().BeEmpty();
    }

    [Fact]
    public async Task SendEmail_AReadableAttachmentWithNoDocumentRow_IsOneNeutralRefusal_AndNothingIsSent()
    {
        _world.CallerMay(Matter, AccessRights.Read | AccessRights.AppendTo);
        await _world.DocumentOfMatterAsync(MatterDocument, Matter);
        _world.Host.Access.GrantDocument(UnknownDocument, AccessRights.Read); // readable per the access source; GetDocumentAsync answers null

        var result = await _world.SendAsync(
            _world.CallerContext(), EmailToolsWorld.SendArguments(Matter, attachments: [MatterDocument, UnknownDocument]));

        var (code, status, message) = ErrorOf(result);
        code.Should().Be(SendEmailTool.AttachmentNotInMatterReasonCode);
        status.Should().Be(StatusCodes.Status400BadRequest);
        message.Should().NotContain(UnknownDocument.ToString("D"));
        _world.SendCalls.Should().Be(0);
        _world.Host.EmailSender.Sent.Should().BeEmpty();
    }

    [Fact]
    public async Task SendEmail_AFaultReadingTheAttachmentDocument_IsTheUniformFault_AndNothingIsSent()
    {
        _world.CallerMay(Matter, AccessRights.Read | AccessRights.AppendTo);
        await _world.DocumentOfMatterAsync(MatterDocument, Matter);
        _world.Host.Documents.Setup(d => d.GetDocumentAsync(MatterDocument.ToString("D"), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("secret-fault-text 04004004"));

        var result = await _world.SendAsync(_world.CallerContext(), EmailToolsWorld.SendArguments(Matter, attachments: [MatterDocument]));

        var (code, status, message) = ErrorOf(result);
        (code, status, message).Should().Be((DocumentToolSupport.Unavailable.ReasonCode, DocumentToolSupport.Unavailable.Status, DocumentToolSupport.Unavailable.Message));
        Serialized(result).Should().NotContain("secret-fault-text");
        string.Join("\n", _world.Logs.Lines).Should().Contain(nameof(InvalidOperationException)).And.NotContain("secret-fault-text");
        _world.SendCalls.Should().Be(0);
        _world.Host.EmailSender.Sent.Should().BeEmpty();
    }

    // ---- paths only a non-REST caller reaches (uac-r2 review of task 040) ------------------------------------------------------

    [Fact]
    public async Task AuthorizeSendAsCallerAsync_NullContext_IsUserContextRequired_WithNoDataverseCall()
    {
        var access = await CommunicationRecordAuthorizationFilter.AuthorizeSendAsCallerAsync(null, SendRequest(), CancellationToken.None);

        access.Outcome.Should().Be(CommunicationSendAccessOutcome.UserContextRequired);
        access.Status.Should().Be(StatusCodes.Status401Unauthorized);
        access.ReasonCode.Should().Be(DataverseUserClientErrorCodes.UserContextRequired);
        access.Detail.Should().Be("Authentication required to send communications.");
        _world.Host.Probe.Calls.Should().BeEmpty();
        _world.Host.Access.DocumentCalls.Should().BeEmpty();
        _world.Host.CommunicationData.Invocations.Should().BeEmpty();
    }

    [Fact]
    public async Task AuthorizeSendAsCallerAsync_AnAppToken_IsUserContextRequired_BeforeAnyDataverseCall()
    {
        _world.CallerMay(Matter, AccessRights.Read | AccessRights.AppendTo); // would be allowed for a user
        var http = _world.CallerContext(idtyp: "app");

        var access = await CommunicationRecordAuthorizationFilter.AuthorizeSendAsCallerAsync(http, SendRequest(association: Matter), CancellationToken.None);

        access.Outcome.Should().Be(CommunicationSendAccessOutcome.UserContextRequired);
        access.Status.Should().Be(StatusCodes.Status401Unauthorized);
        access.ReasonCode.Should().Be(DataverseUserClientErrorCodes.UserContextRequired);
        _world.Host.Probe.Calls.Should().BeEmpty("refused from the principal, before any Dataverse call");
        _world.Host.Callers.Invocations.Should().BeEmpty();
        _world.Host.CommunicationData.Invocations.Should().BeEmpty();

        // Control (must-not-fire): the same request with a user token is allowed.
        var user = await CommunicationRecordAuthorizationFilter.AuthorizeSendAsCallerAsync(
            _world.CallerContext(idtyp: "user"), SendRequest(association: Matter), CancellationToken.None);
        user.IsAllowed.Should().BeTrue();
    }

    [Fact]
    public async Task AuthorizeSendAsCallerAsync_AnAppShapedTokenWithNoIdtyp_IsUserContextRequired_BeforeAnyDataverseCall()
    {
        // idtyp is an optional claim this deployment does not configure: a real app-only token carries sub == oid, an app role and no
        // scp. Classified by CallerIdentity's structural rule, it is refused as a missing user (uac-r2 review of task 040).
        _world.CallerMay(Matter, AccessRights.Read | AccessRights.AppendTo);
        var http = _world.CallerContext(sub: EmailToolsWorld.CallerOid, roles: "Mail.Send");

        var access = await CommunicationRecordAuthorizationFilter.AuthorizeSendAsCallerAsync(http, SendRequest(association: Matter), CancellationToken.None);

        access.Outcome.Should().Be(CommunicationSendAccessOutcome.UserContextRequired);
        access.Status.Should().Be(StatusCodes.Status401Unauthorized);
        _world.Host.Probe.Calls.Should().BeEmpty("refused from the principal, before any Dataverse call");
        _world.Host.Callers.Invocations.Should().BeEmpty();
        _world.Host.CommunicationData.Invocations.Should().BeEmpty();
    }

    [Fact]
    public async Task AuthorizeSendAsCallerAsync_ADelegatedUserToken_ScpAndOidWithADifferentSub_IsAllowed()
    {
        // Control (must-not-fire): a normal delegated user token is not mistaken for an application.
        _world.CallerMay(Matter, AccessRights.Read | AccessRights.AppendTo);
        var http = _world.CallerContext(sub: "pairwise-subject-not-the-oid", scp: "user_impersonation");

        var access = await CommunicationRecordAuthorizationFilter.AuthorizeSendAsCallerAsync(http, SendRequest(association: Matter), CancellationToken.None);

        access.IsAllowed.Should().BeTrue();
    }

    [Fact]
    public async Task SendEmail_AnAppShapedTokenWithNoIdtyp_IsUserContextRequired_AndNothingIsSentOrRead()
    {
        _world.CallerMay(Matter, AccessRights.Read | AccessRights.AppendTo);
        await _world.DocumentOfMatterAsync(MatterDocument, Matter);
        _world.Host.Documents.Invocations.Clear();

        var result = await _world.SendAsync(
            _world.CallerContext(sub: EmailToolsWorld.CallerOid, roles: "Mail.Send"),
            EmailToolsWorld.SendArguments(Matter, attachments: [MatterDocument]));

        var (code, status, _) = ErrorOf(result);
        code.Should().Be(DataverseUserClientErrorCodes.UserContextRequired);
        status.Should().Be(StatusCodes.Status401Unauthorized);
        _world.Host.Probe.Calls.Should().BeEmpty();
        _world.Host.Documents.Invocations.Should().BeEmpty();
        _world.SendCalls.Should().Be(0);
        _world.Host.EmailSender.Sent.Should().BeEmpty();
    }

    [Fact]
    public async Task SendEmail_AnAppToken_IsUserContextRequired_AndNothingIsSent()
    {
        _world.CallerMay(Matter, AccessRights.Read | AccessRights.AppendTo);

        var result = await _world.SendAsync(_world.CallerContext(idtyp: "app"), EmailToolsWorld.SendArguments(Matter));

        var (code, status, _) = ErrorOf(result);
        code.Should().Be(DataverseUserClientErrorCodes.UserContextRequired);
        status.Should().Be(StatusCodes.Status401Unauthorized);
        _world.SendCalls.Should().Be(0);
        _world.Host.EmailSender.Sent.Should().BeEmpty();
    }

    [Fact]
    public async Task SendEmail_AnAppTokenWithAttachments_IsUserContextRequired_BeforeAnyMatterProbeOrDocumentRead()
    {
        _world.CallerMay(Matter, AccessRights.Read | AccessRights.AppendTo);
        _world.MatterHasDocuments(Matter, (MatterDocument, "brief.pdf"));
        await _world.DocumentOfMatterAsync(MatterDocument, Matter);
        _world.Host.Documents.Invocations.Clear();

        var result = await _world.SendAsync(_world.CallerContext(idtyp: "app"), EmailToolsWorld.SendArguments(Matter, attachments: [MatterDocument]));

        var (code, status, _) = ErrorOf(result);
        code.Should().Be(DataverseUserClientErrorCodes.UserContextRequired);
        status.Should().Be(StatusCodes.Status401Unauthorized);
        _world.Host.Probe.Calls.Should().BeEmpty("the app token is refused before the matter is probed");
        _world.Host.Documents.Invocations.Should().BeEmpty("no document or matter-document read happens for an app token");
        _world.Host.Access.DocumentCalls.Should().BeEmpty();
        _world.SendCalls.Should().Be(0);
        _world.Host.EmailSender.Sent.Should().BeEmpty();
    }

    public static TheoryData<string> Refusals => new() { "user-context-required", "send-deny", "attachment-limit", "not-authorized" };

    [Theory]
    [MemberData(nameof(Refusals))]
    public async Task SendEmail_EachRefusalOfTheSharedMethod_CarriesItsStatusReasonCodeAndDetail(string refusal)
    {
        var (expectedStatus, expectedCode, expectedDetail) = refusal switch
        {
            "user-context-required" => (StatusCodes.Status401Unauthorized, DataverseUserClientErrorCodes.UserContextRequired, "Authentication required to send communications."),
            "send-deny" => (StatusCodes.Status403Forbidden, CommunicationRecordAuthorizationFilter.SendDenyReasonCode, "Access denied"),
            "attachment-limit" => (StatusCodes.Status400BadRequest, "ATTACHMENT_LIMIT_EXCEEDED", "Maximum 150 attachments allowed. Received 151."),
            _ => (StatusCodes.Status403Forbidden, CommunicationAuthorizationFilter.NotAuthorizedReasonCode, "Access denied"),
        };
        _world.CallerMay(Matter, AccessRights.Read); // no AppendTo: the send deny
        var attachments = refusal == "attachment-limit"
            ? Enumerable.Range(1, 151).Select(n => Guid.Parse("04004004-0400-4400-8402-" + n.ToString("D12", System.Globalization.CultureInfo.InvariantCulture))).ToArray()
            : [];
        HttpContext http = refusal switch
        {
            "user-context-required" => _world.CallerContext(idtyp: "app"),
            "not-authorized" => _world.CallerContext(withOid: false),
            _ => _world.CallerContext(),
        };
        var arguments = EmailToolsWorld.SendArguments(Matter, attachments: attachments);

        var access = await CommunicationRecordAuthorizationFilter.AuthorizeSendAsCallerAsync(
            http, SendEmailTool.RequestOf(Input(attachments), http), CancellationToken.None);
        var result = await _world.SendAsync(http, arguments);

        access.IsAllowed.Should().BeFalse();
        (access.Status, access.ReasonCode, access.Detail).Should().Be((expectedStatus, expectedCode, expectedDetail));
        var (code, status, message) = ErrorOf(result);
        (code, status, message).Should().Be((access.ReasonCode!, access.Status, access.Detail!));
        _world.SendCalls.Should().Be(0);
    }

    // ---- compose: as the caller, never naming a document outside the matter ----------------------------------------------------

    [Fact]
    public async Task ComposeEmail_SuggestedIdsOutsideTheMatter_AreDroppedUnnamed()
    {
        _world.CallerMay(Matter, AccessRights.Read);
        _world.CallerMay(OtherMatter, AccessRights.Read);
        _world.MatterHasDocuments(Matter, (MatterDocument, "brief.pdf"));
        _world.MatterHasDocuments(OtherMatter, (OtherMattersDocument, ForeignName));

        var result = await _world.ComposeAsync(_world.CallerContext(), new
        {
            matterId = Matter.ToString("D"),
            subject = "Hearing date",
            body = "Dear client,\nThe hearing <moved>.\n\nRegards",
            suggestedDocumentIds = new[] { OtherMattersDocument.ToString("D"), MatterDocument.ToString("D"), UnknownDocument.ToString("D"), "not-a-guid" },
        });

        result.IsError.Should().NotBe(true, Serialized(result));
        var draft = result.StructuredContent!.Value.GetProperty("draft");
        draft.GetProperty("suggestedDocuments").EnumerateArray().Select(d => (d.GetProperty("id").GetString(), d.GetProperty("name").GetString()))
            .Should().Equal((MatterDocument.ToString("D"), "brief.pdf"));
        draft.GetProperty("regarding").GetProperty("entityType").GetString().Should().Be("sprk_matter");
        draft.GetProperty("regarding").GetProperty("id").GetString().Should().Be(Matter.ToString("D"));
        draft.GetProperty("bodyFormat").GetString().Should().Be("HTML");
        draft.GetProperty("body").GetString().Should().Be("<p>Dear client,<br>The hearing &lt;moved&gt;.</p><p>Regards</p>");
        var serialized = Serialized(result);
        serialized.Should().NotContain(OtherMattersDocument.ToString("D")).And.NotContain(UnknownDocument.ToString("D")).And.NotContain(ForeignName);
        _world.SendCalls.Should().Be(0);
        _world.Host.EmailSender.Sent.Should().BeEmpty("compose never sends");
    }

    [Fact]
    public async Task ComposeEmail_AnUnreadableMatter_IsTheDocumentToolsUniformNotFound()
    {
        _world.MatterHasDocuments(OtherMatter, (OtherMattersDocument, ForeignName)); // never granted

        var result = await _world.ComposeAsync(_world.CallerContext(), new
        {
            matterId = OtherMatter.ToString("D"),
            suggestedDocumentIds = new[] { OtherMattersDocument.ToString("D") },
        });

        var (code, status, message) = ErrorOf(result);
        (code, status, message).Should().Be((DocumentToolSupport.NotFound.ReasonCode, DocumentToolSupport.NotFound.Status, DocumentToolSupport.NotFound.Message));
        Serialized(result).Should().NotContain(ForeignName).And.NotContain(OtherMattersDocument.ToString("D"));
    }

    // ---- compose: the result stays under 64 KiB (NFR-02, task 042) --------------------------------------------------------------

    [Theory]
    [InlineData('語')]
    [InlineData('"')]
    public async Task ComposeEmail_ABodyWithinTheCharacterLimitThatEncodesPast64KiB_IsRefusedWithTheFix(char expensive)
    {
        _world.CallerMay(Matter, AccessRights.Read);
        _world.MatterHasDocuments(Matter, (MatterDocument, "brief.pdf"));

        var result = await _world.ComposeAsync(_world.CallerContext(), new
        {
            matterId = Matter.ToString("D"),
            body = new string(expensive, ComposeEmailTool.BodyMaxLength),
        });

        var (code, status, message) = ErrorOf(result);
        (code, status, message).Should().Be((DocumentToolSupport.InvalidArgumentReasonCode, StatusCodes.Status400BadRequest, ComposeEmailTool.DraftTooLong));
        ComposeEmailTool.WireBytes(result).Should().BeLessThan(DocumentToolSupport.ResultLimitBytes);
        _world.Host.EmailSender.Sent.Should().BeEmpty("compose never sends");
    }

    [Fact]
    public async Task ComposeEmail_APlainBodyAtTheCharacterLimit_OpensUnder64KiB()
    {
        _world.CallerMay(Matter, AccessRights.Read);
        _world.MatterHasDocuments(Matter, (MatterDocument, "brief.pdf"));
        var paragraph = "Please review the indemnity clause and the limitation of liability, and confirm the wording.\n\n";
        var body = string.Concat(Enumerable.Repeat(paragraph, ComposeEmailTool.BodyMaxLength / paragraph.Length + 1))[..ComposeEmailTool.BodyMaxLength];

        var result = await _world.ComposeAsync(_world.CallerContext(), new
        {
            matterId = Matter.ToString("D"),
            to = Enumerable.Range(0, 20).Select(i => $"person{i}@example.test").ToArray(),
            subject = "Master services agreement: next steps",
            body,
            suggestedDocumentIds = new[] { MatterDocument.ToString("D") },
        });

        result.IsError.Should().NotBe(true, Serialized(result));
        ComposeEmailTool.WireBytes(result).Should().BeLessThan(DocumentToolSupport.ResultLimitBytes);
    }

    [Fact]
    public async Task ComposeEmail_AtThe64KiBBoundary_OpensJustUnderAndRefusesAtTheLimit()
    {
        _world.CallerMay(Matter, AccessRights.Read);
        _world.MatterHasDocuments(Matter, (MatterDocument, "brief.pdf"));
        Task<CallToolResult> ComposeQuotes(int count) =>
            _world.ComposeAsync(_world.CallerContext(), new { matterId = Matter.ToString("D"), body = new string('"', count) });

        // The smallest body of quote marks (each about a dozen wire bytes) that is refused.
        int low = 1, high = ComposeEmailTool.BodyMaxLength;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if ((await ComposeQuotes(middle)).IsError == true) { high = middle; } else { low = middle + 1; }
        }

        var refused = await ComposeQuotes(low);
        var opened = await ComposeQuotes(low - 1);

        ErrorOf(refused).Should().Be((DocumentToolSupport.InvalidArgumentReasonCode, StatusCodes.Status400BadRequest, ComposeEmailTool.DraftTooLong));
        ComposeEmailTool.DraftTooLong.Should().Contain(
            ComposeEmailTool.BodyMaxLength.ToString("N0", System.Globalization.CultureInfo.InvariantCulture), "the refusal states the real character limit");
        opened.IsError.Should().NotBe(true, "one quote mark fewer fits");
        var openedBytes = Encoding.UTF8.GetByteCount(Serialized(opened));
        openedBytes.Should().BeLessThan(DocumentToolSupport.ResultLimitBytes)
            .And.BeGreaterThan(DocumentToolSupport.ResultLimitBytes - 16, "the guard refuses only at the 64 KiB limit, not well below it");
    }

    [Fact]
    public async Task ComposeEmail_ARecipientLongerThanAnEmailAddressCanBe_IsRefusedAsAWrongArgument()
    {
        _world.CallerMay(Matter, AccessRights.Read);

        var result = await _world.ComposeAsync(_world.CallerContext(), new
        {
            matterId = Matter.ToString("D"),
            to = new[] { new string('a', ComposeEmailTool.ItemMaxLength - 7) + "@x.test", new string('b', ComposeEmailTool.ItemMaxLength) + "@x.test" },
        });

        var (code, status, _) = ErrorOf(result);
        (code, status).Should().Be((DocumentToolSupport.InvalidArgumentReasonCode, StatusCodes.Status400BadRequest));
        _world.Host.EmailSender.Sent.Should().BeEmpty("compose never sends");
    }

    // ---- logs (NFR-05) ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task SendAndCompose_CapturedLogs_CarryNoAddressSubjectOrBody()
    {
        _world.CallerMay(Matter, AccessRights.Read | AccessRights.AppendTo);
        _world.MatterHasDocuments(Matter, (MatterDocument, "brief.pdf"));
        var arguments = EmailToolsWorld.SendArguments(Matter, key: "log-key-040");

        var sent = await _world.SendAsync(_world.CallerContext(), arguments);
        var replayed = await _world.SendAsync(_world.CallerContext(), arguments);
        var refused = await _world.SendAsync(_world.CallerContext(), EmailToolsWorld.SendArguments(Matter, key: "log-key-2", attachments: [UnknownDocument]));
        var composed = await _world.ComposeAsync(_world.CallerContext(), new
        {
            matterId = Matter.ToString("D"),
            to = new[] { "recipient@outside.com" },
            subject = "Re: the hearing date",
            body = "Please see attached.",
        });

        sent.IsError.Should().NotBe(true, Serialized(sent));
        replayed.IsError.Should().NotBe(true);
        refused.IsError.Should().BeTrue();
        composed.IsError.Should().NotBe(true);
        _world.Host.EmailSender.Sent.Should().ContainSingle("the replay sent nothing");
        var lines = string.Join("\n", _world.Logs.Lines);
        lines.Should().Contain(SendEmailTool.ToolName).And.Contain("recipient(s)").And.Contain(EmailToolsWorld.CorrelationId);
        foreach (var secret in new[] { "recipient@outside.com", "copy@outside.com", "outside.com", "the hearing date", "Please see attached", "log-key" })
        {
            lines.Should().NotContain(secret);
        }
    }

    // ---- #3534: a retry of a sent email replays before the authorization, for its own caller only ------------------------------
    // The tool ran the shared send authorization and the attachment checks BEFORE it read the retry key, so the retry of an email that
    // had already gone answered 403 (the caller lost access since) or the authorization's fault instead of "already sent", and the user
    // could send it again with a new key. Now a finished entry with the same payload is replayed first; it is the caller's own (oid).

    public static TheoryData<string> AuthorizationNowRefuses => new() { "access lost since the send", "the authorization faults" };

    [Theory]
    [MemberData(nameof(AuthorizationNowRefuses))]
    public async Task SendEmail_ARetryOfASentEmail_WhenTheAuthorizationWouldNowRefuse_ReplaysTheCommunicationId_WithoutAuthorizationOrDocumentReads(string why)
    {
        _world.CallerMay(Matter, AccessRights.Read | AccessRights.AppendTo);
        await _world.DocumentOfMatterAsync(MatterDocument, Matter);
        _world.SendThrough = (_, _, _) => Task.FromResult(Sent());
        var arguments = EmailToolsWorld.SendArguments(Matter, Guid.NewGuid().ToString("N"), [MatterDocument]);
        var first = await _world.SendAsync(_world.CallerContext(), arguments);
        first.IsError.Should().NotBe(true, Serialized(first));

        if (why == "access lost since the send")
        {
            _world.CallerMay(Matter, AccessRights.Read);
            _world.Host.Access.GrantDocument(MatterDocument, AccessRights.None);
        }
        else
        {
            _world.Host.Probe.ThrowOnEveryCall = new HttpRequestException("RetrievePrincipalAccess unavailable");
        }

        var http = _world.CallerContext();
        var control = await CommunicationRecordAuthorizationFilter.AuthorizeSendAsCallerAsync(
            http, SendEmailTool.RequestOf(Input([MatterDocument]), http), CancellationToken.None);
        control.IsAllowed.Should().BeFalse("control: the shared authorization would refuse this send now");
        _world.Host.Probe.Calls.Clear();
        _world.Host.Access.DocumentCalls.Clear();
        _world.Host.Documents.Invocations.Clear();

        var retry = await _world.SendAsync(_world.CallerContext(), arguments);

        retry.IsError.Should().NotBe(true, Serialized(retry));
        retry.StructuredContent!.Value.GetProperty("communicationId").GetString().Should().Be(SentCommunicationId.ToString("D"));
        retry.Content.OfType<TextContentBlock>().Single().Text.Should().Be(SendEmailTool.ReplayedText);
        _world.Host.Probe.Calls.Should().BeEmpty("the replay does not run the shared authorization");
        _world.Host.Access.DocumentCalls.Should().BeEmpty("nor its attachment-read check");
        _world.Host.Documents.Invocations.Should().BeEmpty("nor the same-matter document reads");
        _world.SendCalls.Should().Be(1, "nothing was sent again");
    }

    [Fact]
    public async Task SendEmail_AnotherCallerWithTheSameKeyAndPayload_DoesNotSeeTheEntry_AndIsRefusedByTheAuthorization()
    {
        // Must-not-fire: the early replay reads the caller's own entry (tid + oid + key hash), as RunOnceAsync does.
        _world.CallerMay(Matter, AccessRights.Read | AccessRights.AppendTo);
        _world.SendThrough = (_, _, _) => Task.FromResult(Sent());
        var arguments = EmailToolsWorld.SendArguments(Matter, Guid.NewGuid().ToString("N"));
        var first = await _world.SendAsync(_world.CallerContext(), arguments);
        first.IsError.Should().NotBe(true, Serialized(first));
        _world.CallerMay(Matter, AccessRights.Read); // the fake now refuses the send (no AppendTo)
        _world.Host.Probe.Calls.Clear();

        var other = _world.CallerContext();
        other.User = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim("tid", "test-tenant-id"), new Claim("oid", "0a1b2c3d-0000-4000-8000-000000000999")],
            "Test"));
        var result = await _world.SendAsync(other, arguments);

        var (code, status, _) = ErrorOf(result);
        (code, status).Should().Be((CommunicationRecordAuthorizationFilter.SendDenyReasonCode, StatusCodes.Status403Forbidden));
        _world.Host.Probe.Calls.Should().NotBeEmpty("another caller's call goes through the shared authorization");
        _world.SendCalls.Should().Be(1);
    }

    [Fact]
    public async Task SendEmail_AnAppShapedTokenWithTheUsersOidAndAStoredSend_IsStillUserContextRequired_NotAReplay()
    {
        // Must-not-fire: the early replay is only for a principal the shared method takes as a signed-in user. An app-shaped token
        // (sub == oid, a role, no scope) carrying an oid that has a stored send under the key is refused as before, not answered.
        _world.CallerMay(Matter, AccessRights.Read | AccessRights.AppendTo);
        _world.SendThrough = (_, _, _) => Task.FromResult(Sent());
        var arguments = EmailToolsWorld.SendArguments(Matter, Guid.NewGuid().ToString("N"));
        var first = await _world.SendAsync(_world.CallerContext(), arguments);
        first.IsError.Should().NotBe(true, Serialized(first));

        var result = await _world.SendAsync(_world.CallerContext(sub: EmailToolsWorld.CallerOid, roles: "Mail.Send"), arguments);

        var (code, status, _) = ErrorOf(result);
        (code, status).Should().Be((DataverseUserClientErrorCodes.UserContextRequired, StatusCodes.Status401Unauthorized));
        _world.SendCalls.Should().Be(1);
    }

    // ---- helpers -----------------------------------------------------------------------------------------------------------

    private static readonly Guid SentCommunicationId = Guid.Parse("04004004-0400-4400-8400-0000000000d2");

    private static SendCommunicationResponse Sent() => new()
    {
        CommunicationId = SentCommunicationId,
        GraphMessageId = "graph-040",
        Status = CommunicationStatus.Send,
        SentAt = new DateTimeOffset(2026, 12, 2, 9, 0, 0, TimeSpan.Zero),
        From = "shared@firm.test",
    };

    private static SendCommunicationRequest SendRequest(Guid? association = null) => new()
    {
        To = ["recipient@outside.com"],
        Subject = "Re: the hearing date",
        Body = "<p>Please see attached.</p>",
        Associations = association is { } id ? [new CommunicationAssociation { EntityType = "sprk_matter", EntityId = id }] : null,
    };

    private static SendEmailTool.SendInput Input(Guid[] attachments) => new(
        ["recipient@outside.com"], ["copy@outside.com"], "Re: the hearing date", "<p>Please see attached.</p>", BodyFormat.HTML, Matter, attachments, "key-040", []);

    private static object RestBody(Guid[]? attachments = null, Guid? association = null) => new
    {
        to = new[] { "recipient@outside.com" },
        cc = new[] { "copy@outside.com" },
        subject = "Re: the hearing date",
        body = "<p>Please see attached.</p>",
        bodyFormat = "HTML",
        communicationType = "Email",
        sendMode = "SharedMailbox",
        archiveToSpe = true,
        associations = association is { } id ? new[] { new { entityType = "sprk_matter", entityId = id } } : null,
        attachmentDocumentIds = attachments?.Select(a => a.ToString("D")).ToArray(),
    };

    /// <summary>The REST route's answer for the same input: its status and the reasonCode its problem body carries.</summary>
    private async Task<(string ReasonCode, int Status)> RestAsync(object body, bool withOid = true)
    {
        using var response = await _world.Host.SendAsync(Request(HttpMethod.Post, SendRoute, body, withOid: withOid));
        var json = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        var code = json["reasonCode"]?.GetValue<string>() ?? json["extensions"]?["code"]?.GetValue<string>() ?? json["code"]?.GetValue<string>();
        _world.Host.EmailSender.Sent.Should().BeEmpty("the REST control refuses too");
        return (code!, (int)response.StatusCode);
    }
}
