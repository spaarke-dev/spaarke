// TESTS ONLY (spaarkeai-mcp-bff-api-r2 task 040). The world the email tools' auth (and data-mutation) tests share.

using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Protocol;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Email;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Tests.Api.Communication;
using Sprk.Bff.Api.Tests.Api.Mcp.Tasks;

namespace Sprk.Bff.Api.Tests.Integration.Auth.Mcp.Email;

/// <summary>
/// The email tools over the REAL BFF host of the send route's contract tests (<see cref="CommunicationRecordAuthorizationHost"/>): the
/// real <c>CommunicationRecordAuthorizationFilter.AuthorizeSendAsCallerAsync</c>, the real <see cref="CommunicationService"/> (its
/// <c>SendAsync</c> is what the tool calls), the host's in-memory <c>ITenantCache</c> double (<c>InMemoryTenantCache</c>, cleared by the host's <c>Reset()</c>; same key format and atomic set-if-absent as production) and the real matter-document read. Substituted, as in
/// that host (ADR-038 module boundaries): the channel senders (<see cref="CommunicationRecordAuthorizationHost.EmailSender"/> records
/// what would go out; no Graph), the access data source behind the real AuthorizationService, the caller-rights probe's seams, the caller
/// resolver and <see cref="IDocumentDataverseService"/> (the matter's documents). No <c>Mock&lt;HttpMessageHandler&gt;</c>.
/// </summary>
/// <remarks>
/// <para>The tools' <c>RunAsync</c> is called with a request context built from the host's own request services (as the SDK passes
/// <c>IHttpContextAccessor.HttpContext</c>): a signed-in internal caller with the host's bearer token. The send's outcome seam is
/// <see cref="SendThrough"/>: <c>null</c> sends through the real <see cref="CommunicationService.SendAsync"/>; a test that needs the
/// service to fail sets it (for example to throw an <c>SdapProblemException</c> 4xx for a definite refusal, or a 5xx /
/// <c>HttpRequestException</c> for an unknown outcome) and the tool sees exactly that.</para>
/// <para>Every log line the tool writes (its own and McpIdempotency's) lands in <see cref="Logs"/>.</para>
/// </remarks>
internal sealed class EmailToolsWorld
{
    internal const string CorrelationId = "corr-040-email";
    internal const string CallerOid = "0a1b2c3d-0000-4000-8000-000000000161";

    internal const string MatterSet = "sprk_matters";

    public EmailToolsWorld(CommunicationRecordAuthorizationHost host)
    {
        Host = host;
        Host.Reset();
    }

    public CommunicationRecordAuthorizationHost Host { get; }

    public CapturingLoggerProvider Logs { get; } = new();

    /// <summary>When set, replaces <see cref="CommunicationService.SendAsync"/> (the outcome seam; see the class remarks).</summary>
    public Func<SendCommunicationRequest, HttpContext?, CancellationToken, Task<SendCommunicationResponse>>? SendThrough { get; set; }

    /// <summary>The cache the send tool keeps its retry entries and in-flight lock in; <c>null</c> is the host's own (real clock).</summary>
    public ITenantCache? Cache { get; set; }

    /// <summary>The clock the send tool's time limit runs on; <c>null</c> is the system clock. A test sets a <c>FakeTimeProvider</c> to drive the limit.</summary>
    public TimeProvider? Time { get; set; }

    /// <summary>How many times the tool handed a request to the send seam (the real service or <see cref="SendThrough"/>).</summary>
    public int SendCalls { get; private set; }

    /// <summary>The requests the tool handed to the send seam.</summary>
    public List<SendCommunicationRequest> SendRequests { get; } = new();

    /// <summary>
    /// A request context for the host's signed-in caller; <paramref name="withOid"/> false drops the oid, <paramref name="idtyp"/> adds
    /// one, <paramref name="sub"/> adds a <c>sub</c> claim, <paramref name="scp"/> a delegated scope, <paramref name="roles"/> an app role.
    /// </summary>
    public HttpContext CallerContext(bool withOid = true, string? idtyp = null, string? sub = null, string? scp = null, string? roles = null)
    {
        var claims = new List<Claim> { new("tid", "test-tenant-id") };
        if (withOid)
        {
            claims.Add(new Claim("oid", CallerOid));
        }

        if (idtyp is not null)
        {
            claims.Add(new Claim("idtyp", idtyp));
        }

        if (sub is not null)
        {
            claims.Add(new Claim("sub", sub));
        }

        if (scp is not null)
        {
            claims.Add(new Claim("scp", scp));
        }

        if (roles is not null)
        {
            claims.Add(new Claim("roles", roles));
        }

        var http = new DefaultHttpContext
        {
            RequestServices = Host.Services.CreateScope().ServiceProvider,
            User = new ClaimsPrincipal(new ClaimsIdentity(claims, "Test")),
            TraceIdentifier = CorrelationId,
        };
        http.Request.Headers.Authorization = "Bearer " + CommunicationRecordAuthorizationHost.CallerToken;
        return http;
    }

    /// <summary>The matter's documents as <see cref="IDocumentDataverseService.GetDocumentsByMatterAsync"/> returns them.</summary>
    public void MatterHasDocuments(Guid matterId, params (Guid Id, string Name)[] documents) =>
        Host.Documents.Setup(d => d.GetDocumentsByMatterAsync(matterId, It.IsAny<Guid?>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(documents.Select(d => new DocumentEntity
            {
                Id = d.Id.ToString("D"),
                Name = d.Name,
                FileName = d.Name,
                MatterId = matterId.ToString("D"),
                ModifiedOn = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc),
            }).ToList());

    /// <summary>The same, with each document's stored file size (<c>null</c> is a document whose size Dataverse does not hold).</summary>
    public void MatterHasDocuments(Guid matterId, params (Guid Id, string Name, long? FileSize)[] documents) =>
        Host.Documents.Setup(d => d.GetDocumentsByMatterAsync(matterId, It.IsAny<Guid?>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(documents.Select(d => new DocumentEntity
            {
                Id = d.Id.ToString("D"),
                Name = d.Name,
                FileName = d.Name,
                FileSize = d.FileSize,
                MatterId = matterId.ToString("D"),
                ModifiedOn = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc),
            }).ToList());

    /// <summary>
    /// A document the caller may read (the download decision) whose own <c>MatterId</c> is <paramref name="matterId"/>, as
    /// <see cref="IDocumentDataverseService.GetDocumentAsync"/> returns it. It is NOT added to the matter's list
    /// (<see cref="MatterHasDocuments"/>): the same-matter check reads the document's own matter (D7, #3206), not list membership.
    /// </summary>
    public async Task DocumentOfMatterAsync(Guid documentId, Guid? matterId, string name = "brief.pdf")
    {
        var driveId = "b!drive-040";
        var itemId = "item-" + documentId.ToString("N");
        await Host.SeedAttachmentAsync(documentId, driveId, itemId);
        Host.Documents.Setup(d => d.GetDocumentAsync(documentId.ToString("D"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DocumentEntity
            {
                Id = documentId.ToString("D"),
                Name = name,
                FileName = name,
                MimeType = "application/pdf",
                GraphDriveId = driveId,
                GraphItemId = itemId,
                MatterId = matterId?.ToString("D"),
            });
        Host.Access.GrantDocument(documentId, AccessRights.Read);
    }

    /// <summary>Grants the caller rights on the matter (Read lets the documents be listed; AppendTo lets an email be filed to it).</summary>
    public void CallerMay(Guid matterId, AccessRights rights) => Host.Probe.Grant(MatterSet, matterId, rights);

    public Task<CallToolResult> SendAsync(HttpContext? http, object arguments, CancellationToken ct = default) =>
        SendEmailTool.RunAsync(
            ArgumentsOf(arguments),
            http,
            Cache ?? Host.Services.GetRequiredService<ITenantCache>(),
            async (request, context, token) =>
            {
                SendCalls++;
                SendRequests.Add(request);
                return SendThrough is { } through
                    ? await through(request, context, token)
                    : await Host.Services.GetRequiredService<CommunicationService>().SendAsync(request, context, token);
            },
            Host.Documents.Object,
            Logs.CreateLogger(nameof(SendEmailTool)),
            ct,
            Time);

    public Task<CallToolResult> ComposeAsync(HttpContext? http, object arguments, CancellationToken ct = default) =>
        ComposeEmailTool.RunAsync(
            ArgumentsOf(arguments), http, Host.Documents.Object, Host.Probe, Logs.CreateLogger(nameof(ComposeEmailTool)), ct);

    /// <summary>A send's arguments with the contract's defaults; override any by name.</summary>
    public static Dictionary<string, object?> SendArguments(Guid matterId, string key = "key-040", Guid[]? attachments = null) => new()
    {
        ["to"] = new[] { "recipient@outside.com" },
        ["cc"] = new[] { "copy@outside.com" },
        ["subject"] = "Re: the hearing date",
        ["body"] = "<p>Please see attached.</p>",
        ["bodyFormat"] = "HTML",
        ["regardingEntityType"] = "sprk_matter",
        ["regardingId"] = matterId.ToString("D"),
        ["attachmentDocumentIds"] = (attachments ?? []).Select(a => a.ToString("D")).ToArray(),
        ["idempotencyKey"] = key,
    };

    private static Dictionary<string, JsonElement> ArgumentsOf(object arguments) =>
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(JsonSerializer.Serialize(arguments))!;
}
