// TESTS ONLY (spaarke-intake-pipeline-r1 task 044, status half). The host the request-status tool's contract and auth tests share.

using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Mcp;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Intake;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Intake;
using CapturingLoggerProvider = Sprk.Bff.Api.Tests.Api.Mcp.Tasks.CapturingLoggerProvider;

namespace Sprk.Bff.Api.Tests.Api.Mcp.Intake;

/// <summary>
/// The production MCP module serving <see cref="GetRequestStatusTool"/> on a real Kestrel listener behind a real JwtBearer scheme, over the
/// REAL <see cref="IntakeRunStatusService"/> and <see cref="IntakeRunStore"/> on <see cref="IntakeApprovalTestBed"/>'s in-memory Dataverse,
/// whose runs are brought to each state by the REAL orchestrator.
/// </summary>
/// <remarks>
/// SUBSTITUTED (module boundaries, ADR-038): the caller's Dataverse reads (<see cref="IDataverseUserClient"/>: the rows in
/// <see cref="Numbers"/>, with the two query shapes the tool sends) and the caller-rights probe (the bed's). <see cref="Reads"/> records
/// every path read as the caller.
/// </remarks>
internal sealed class RequestStatusToolHost : IAsyncDisposable
{
    internal const string EnvironmentUrl = "https://spaarke-test.crm.dynamics.com";
    internal const string Number = "RQST-0031";

    private static readonly SymmetricSecurityKey SigningKey = new(Encoding.UTF8.GetBytes("mcp-contract-test-signing-key-0123456789-0123456789"));

    private readonly WebApplication _app;
    private readonly HttpClient _client;

    private RequestStatusToolHost(WebApplication app, HttpClient client, IntakeApprovalTestBed bed, CapturingLoggerProvider logs)
    {
        _app = app;
        _client = client;
        Bed = bed;
        Logs = logs;
    }

    public IntakeApprovalTestBed Bed { get; }

    public CapturingLoggerProvider Logs { get; }

    /// <summary>The caller's token of every call: a valid workforce token for one user.</summary>
    public string Token { get; } = McpTestHost.MintToken(Guid.Parse("04400000-0000-4000-8000-0000000000aa"));

    /// <summary>The requests the caller's reads see, as (id, number).</summary>
    public List<(Guid Id, string Number)> Numbers { get; } = [(IntakeRunTestBed.RequestId, Number)];

    /// <summary>Every path read as the caller, in order.</summary>
    public List<string> Reads { get; } = [];

    /// <summary>When set, what a read as the caller answers instead of <see cref="Numbers"/> (null keeps the default for that path).</summary>
    public Func<string, DataverseUserResponse?>? ReadAnswer { get; set; }

    public static async Task<RequestStatusToolHost> StartAsync(IntakeApprovalTestBed bed)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0));
        builder.Logging.ClearProviders();
        var logs = new CapturingLoggerProvider();
        builder.Logging.AddProvider(logs);
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Mcp:Enabled"] = "true",
            ["AzureAd:TenantId"] = McpTestHost.TenantId,
            ["AzureAd:ClientId"] = McpTestHost.BffClientId,
        });

        builder.Services.AddHttpContextAccessor();
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services
            .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(options => options.TokenValidationParameters = new TokenValidationParameters
            {
                ValidIssuer = $"https://login.microsoftonline.com/{McpTestHost.TenantId}/v2.0",
                ValidAudience = McpTestHost.BffClientId,
                IssuerSigningKey = SigningKey,
            });
        builder.Services.AddAuthorization();
        builder.Services.AddRateLimitingModule();
        builder.Services.AddMcpModule(builder.Configuration, [typeof(GetRequestStatusTool)]);
        builder.Services.Configure<DataverseOptions>(o => o.EnvironmentUrl = EnvironmentUrl);

        RequestStatusToolHost host = null!;
        var user = new Mock<IDataverseUserClient>(MockBehavior.Strict);
        user.Setup(u => u.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns((string path, CancellationToken _) => Task.FromResult(host.Answer(path)));
        builder.Services.AddSingleton(user.Object);
        builder.Services.AddSingleton(sp => new IntakeRunStatusService(
            bed.Run.Store, bed.Probe.Object, sp.GetRequiredService<ILogger<IntakeRunStatusService>>()));

        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseRateLimiter();
        app.MapMcpEndpoints();
        await app.StartAsync();

        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        host = new RequestStatusToolHost(app, new HttpClient { BaseAddress = new Uri(address) }, bed, logs);
        return host;
    }

    private DataverseUserResponse Answer(string path)
    {
        lock (Reads)
        {
            Reads.Add(path);
        }

        if (ReadAnswer?.Invoke(path) is { } answer)
        {
            return answer;
        }

        var byNumber = Regex.Match(path, @"^sprk_servicerequests\?.*\$filter=sprk_servicerequestnumber eq '(?<literal>.*)'&\$top=2$");
        if (byNumber.Success)
        {
            var wanted = Uri.UnescapeDataString(byNumber.Groups["literal"].Value).Replace("''", "'");
            return Rows(Numbers.Where(r => string.Equals(r.Number, wanted, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray());
        }

        var byId = Regex.Match(path, @"^sprk_servicerequests\((?<id>[0-9a-f-]{36})\)\?\$select=sprk_servicerequestnumber$");
        byId.Success.Should().BeTrue($"the tool reads only these two shapes, not '{path}'");
        var row = Numbers.FirstOrDefault(r => r.Id == Guid.Parse(byId.Groups["id"].Value));
        return row.Number is null
            ? DataverseUserResponse.Fail(404, DataverseUserClientErrorCodes.NotFound, "not found")
            : Ok(new { sprk_servicerequestnumber = row.Number });
    }

    internal static DataverseUserResponse Rows(params (Guid Id, string Number)[] rows) =>
        Ok(new { value = rows.Select(r => new { sprk_servicerequestid = r.Id, sprk_servicerequestnumber = r.Number }).ToArray() });

    internal static DataverseUserResponse Ok(object body) => DataverseUserResponse.Ok(200, JsonSerializer.SerializeToElement(body));

    /// <summary>The output document's row: active and filed on the request.</summary>
    public void SeedOutputDocument() =>
        Bed.Run.Dataverse.Seed(new Entity(IntakeRunStore.DocumentEntity, IntakeRunTestBed.OutputDocumentId)
        {
            ["statecode"] = new OptionSetValue(0),
            [IntakeRunStore.DocumentRequest] = new EntityReference(IntakeRunStore.RequestEntity, IntakeRunTestBed.RequestId),
        });

    /// <summary>The caller's rights on every output document; null is "Dataverse gave no answer".</summary>
    public void RightsOnOutputs(AccessRights? rights) =>
        Bed.Probe.Setup(p => p.GetCallerRightsForRecordsOrUnknownAsync(
                It.IsAny<string?>(), It.IsAny<IReadOnlyList<(string EntitySet, Guid RecordId)>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string? token, IReadOnlyList<(string EntitySet, Guid RecordId)> targets, CancellationToken _) =>
            {
                token.Should().Be(Token, "the rights are asked as the caller");
                return targets.Select(_ => rights).ToList();
            });

    /// <summary><c>tools/call</c> of the status tool; returns the <c>result</c>.</summary>
    public async Task<JsonElement> CallAsync(object arguments) =>
        await RpcAsync("tools/call", new { name = GetRequestStatusTool.ToolName, arguments });

    public async Task<JsonElement> RpcAsync(string method, object parameters)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, McpEndpoints.LegalOperationsRoute)
        {
            Content = new StringContent(
                JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 1, method, @params = parameters }), Encoding.UTF8, "application/json"),
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);

        using var response = await _client.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();
        response.IsSuccessStatusCode.Should().BeTrue(body);
        var json = body.TrimStart().StartsWith('{')
            ? body
            : string.Join("\n", body.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.StartsWith("data:", StringComparison.Ordinal)).Select(l => l[5..].TrimStart()));
        using var doc = JsonDocument.Parse(json.Split('\n').First(l => l.Contains("\"result\"") || l.Contains("\"error\"")));
        doc.RootElement.TryGetProperty("error", out var error).Should().BeFalse($"a JSON-RPC error is a transport failure, not a domain result: {error}");
        return doc.RootElement.GetProperty("result").Clone();
    }

    public static bool IsError(JsonElement result) => result.TryGetProperty("isError", out var flag) && flag.GetBoolean();

    public static string TextOf(JsonElement result) => result.GetProperty("content")[0].GetProperty("text").GetString()!;

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}
