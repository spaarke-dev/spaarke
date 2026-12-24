// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `endpoint-contract`
//   - Path:     `tests/integration/contract/Api/Documents/**`
//   - Justification: POST /api/documents/{documentId}/analyze is how the Create wizards queue a new document's Document
//     Profile. spaarkeai-mcp-bff-api-r3 task 022 shares the route's job build with the server-side staged-file save, so this
//     pins what the route submits (characterization written BEFORE the build moved, unchanged after it).
//
// Doubles are module boundaries only (ADR-038 §4): IAccessDataSource (the caller's rights) under the REAL AuthorizationService
// and OperationAccessRule, the internal-route narrowing double (nothing hidden; the narrowing has its own suites), and
// JobSubmissionService at its virtual SubmitJobAsync (Service Bus is the boundary).

using System.Net;
using System.Net.Http.Headers;
using System.Threading.RateLimiting;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Spaarke.Core.Auth;
using Spaarke.Core.Auth.Rules;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Ai.Jobs;
using Xunit;

namespace Sprk.Bff.Api.Tests.Api.Documents;

public class DocumentProfileAnalyzeContractTests
{
    private static readonly Guid DocumentId = Guid.Parse("22a00000-0000-4000-8000-0000000000a1");

    [Fact]
    public async Task Analyze_CallerWithWrite_Is202_AndSubmitsOneDocumentProfileJobForTheDocument()
    {
        await using var host = await AnalyzeHost.StartAsync(AccessRights.Read | AccessRights.Write);

        var response = await host.PostAsync($"/api/documents/{DocumentId}/analyze");

        response.StatusCode.Should().Be(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        var job = host.Submitted.Should().ContainSingle().Subject;
        job.JobType.Should().Be(AppOnlyDocumentAnalysisJobHandler.JobTypeName);
        job.SubjectId.Should().Be(DocumentId.ToString());
        job.IdempotencyKey.Should().Be(AppOnlyDocumentAnalysisJobHandler.ProfileIdempotencyKey(DocumentId));
        job.Attempt.Should().Be(1);
        job.MaxAttempts.Should().Be(3);
        job.CorrelationId.Should().NotBeNullOrWhiteSpace();
        var payload = job.Payload!.RootElement;
        payload.GetProperty("DocumentId").GetGuid().Should().Be(DocumentId);
        payload.GetProperty("PlaybookName").GetString().Should().Be("Document Profile");
        payload.GetProperty("Source").GetString().Should().Be("MatterCreationWizard");
        payload.TryGetProperty("EnqueuedAt", out _).Should().BeTrue();
    }

    [Fact]
    public async Task Analyze_CallerWithoutWrite_Is403_AndSubmitsNothing()
    {
        await using var host = await AnalyzeHost.StartAsync(AccessRights.Read);

        var response = await host.PostAsync($"/api/documents/{DocumentId}/analyze");

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        host.Submitted.Should().BeEmpty();
    }

    /// <summary>A host over the REAL document-operations mapper, the caller holding <c>rights</c> on the document.</summary>
    private sealed class AnalyzeHost : IAsyncDisposable
    {
        private WebApplication? _app;
        private HttpClient? _client;

        private AnalyzeHost(AccessRights rights) => Rights = rights;

        public AccessRights Rights { get; }

        public List<JobContract> Submitted { get; } = new();

        public static async Task<AnalyzeHost> StartAsync(AccessRights rights)
        {
            var host = new AnalyzeHost(rights);
            await host.InitializeAsync();
            return host;
        }

        private async Task InitializeAsync()
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
            builder.Logging.ClearProviders();
            builder.Services
                .AddAuthentication(o =>
                {
                    o.DefaultAuthenticateScheme = AttachTestAuthHandler.SchemeName;
                    o.DefaultChallengeScheme = AttachTestAuthHandler.SchemeName;
                })
                .AddScheme<AuthenticationSchemeOptions, AttachTestAuthHandler>(AttachTestAuthHandler.SchemeName, _ => { });
            builder.Services.AddAuthorization();

            var access = new Mock<IAccessDataSource>(MockBehavior.Strict);
            access.Setup(a => a.GetUserAccessAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string userId, string resourceId, string? _, CancellationToken _) =>
                    new AccessSnapshot { UserId = userId, ResourceId = resourceId, AccessRights = Rights });
            builder.Services.AddSingleton(access.Object);
            builder.Services.AddScoped<IAuthorizationRule, OperationAccessRule>();
            builder.Services.AddScoped<AuthorizationService>();
            Sprk.Bff.Api.Tests.TestInfrastructure.AllVisibleDocumentNarrowing.UseAllVisibleDocumentNarrowing(builder.Services);

            var submitter = new Mock<JobSubmissionService>(
                MockBehavior.Loose,
                Options.Create(new Sprk.Bff.Api.Configuration.ServiceBusOptions
                {
                    QueueName = "test-jobs",
                    ConnectionString = "Endpoint=sb://test.servicebus.windows.net/;SharedAccessKeyName=k;SharedAccessKey=v",
                }),
                Mock.Of<ILogger<JobSubmissionService>>(),
                new Mock<Azure.Messaging.ServiceBus.ServiceBusClient>().Object);
            submitter.Setup(s => s.SubmitJobAsync(It.IsAny<JobContract>(), It.IsAny<CancellationToken>()))
                .Callback<JobContract, CancellationToken>((job, _) => Submitted.Add(job))
                .Returns(Task.CompletedTask);
            builder.Services.AddSingleton(submitter.Object);

            builder.WebHost.UseTestServer();
            _app = builder.Build();
            _app.UseRouting();
            _app.UseAuthentication();
            _app.UseAuthorization();
            _app.MapDocumentOperationsEndpoints();

            await _app.StartAsync();
            _client = _app.GetTestClient();
        }

        public Task<HttpResponseMessage> PostAsync(string url)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "caller-token");
            request.Headers.Add(AttachTestAuthHandler.CallerHeader, "present");
            return _client!.SendAsync(request);
        }

        public async ValueTask DisposeAsync()
        {
            _client?.Dispose();
            if (_app is not null)
            {
                await _app.StopAsync();
                await _app.DisposeAsync();
            }
        }
    }
}
