using System.Net;
using System.Security.Claims;
using System.Text;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Graph;
using Microsoft.Graph.Models.ODataErrors;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Models;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Communication;

/// <remarks>
/// 2026-05-31 (task 011 / P1.A2 verify+repair): trait-tagged per §6.2 taxonomy. Tests that
/// exercise the validation/sender-resolution paths (which short-circuit before the Dataverse
/// write) pass unchanged. Tests that exercise the happy-path of SendAsync now flow through the
/// IGenericEntityService writer (mocked via Mock.Of&lt;IGenericEntityService&gt;() — returns
/// Guid.Empty; CommunicationId assertions use Guid.Empty accordingly).
/// </remarks>
[Trait("status", "repaired")]
public class CommunicationServiceTests
{
    #region Test Infrastructure

    private readonly Mock<IGraphClientFactory> _graphClientFactoryMock;
    private readonly Mock<ILogger<CommunicationService>> _loggerMock;
    private readonly CommunicationService _sut;

    /// <summary>
    /// Default test setup: one approved sender configured, Graph client returns 202 Accepted.
    /// </summary>
    public CommunicationServiceTests()
    {
        _graphClientFactoryMock = new Mock<IGraphClientFactory>();
        _loggerMock = new Mock<ILogger<CommunicationService>>();

        var options = CreateDefaultOptions();
        var accountService = new CommunicationAccountService(
            Mock.Of<IDataverseService>(),
            Mock.Of<IDataverseService>(),
            Mock.Of<IDistributedCache>(),
            Mock.Of<ILogger<CommunicationAccountService>>());
        var senderValidator = new ApprovedSenderValidator(
            Options.Create(options),
            accountService,
            Mock.Of<IDistributedCache>(),
            Mock.Of<ILogger<ApprovedSenderValidator>>());

        // Default: ForApp() returns a mock Graph client that succeeds (202 Accepted)
        _graphClientFactoryMock
            .Setup(f => f.ForApp())
            .Returns(CreateMockGraphClient());

        // Issue #2033: a send as user needs the caller's enabled systemuser; every caller here resolves to one.
        var communicationDataverse = new Mock<ICommunicationDataverseService>();
        communicationDataverse
            .Setup(c => c.QuerySystemUserByAzureAdOidAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(EnabledSenderSystemUserId);

        _sut = new CommunicationService(
            CommunicationChannelTestFactory.CreateDispatcher(_graphClientFactoryMock.Object),
            senderValidator,
            communicationDataverse.Object,
            Mock.Of<IGenericEntityService>(),
            Mock.Of<IDocumentDataverseService>(),
            null!, // CommunicationAccountService — not tested here
            null!, // JobSubmissionService — not tested here
            Mock.Of<ICommunicationEnrichmentService>(),
            Options.Create(options),
            Sprk.Bff.Api.Tests.TestInfrastructure.CoreAncestorResolverFixtures.Inert(),
            new Sprk.Bff.Api.Tests.TestInfrastructure.RecordOwnershipResolverDouble(),
            _loggerMock.Object);
    }

    #endregion

    #region Test Data Builders

    private static CommunicationOptions CreateDefaultOptions() => new()
    {
        ApprovedSenders = new[]
        {
            new ApprovedSenderConfig
            {
                Email = "noreply@contoso.com",
                DisplayName = "Contoso Notifications",
                IsDefault = true
            },
            new ApprovedSenderConfig
            {
                Email = "support@contoso.com",
                DisplayName = "Contoso Support"
            }
        },
        DefaultMailbox = "noreply@contoso.com"
    };

    private static SendCommunicationRequest CreateValidRequest(
        string[]? to = null,
        string subject = "Test Subject",
        string body = "<p>Test body</p>",
        string? fromMailbox = null,
        string? correlationId = null) => new()
        {
            To = to ?? new[] { "recipient@example.com" },
            Subject = subject,
            Body = body,
            BodyFormat = BodyFormat.HTML,
            FromMailbox = fromMailbox,
            CommunicationType = CommunicationType.Email,
            CorrelationId = correlationId
        };

    private static GraphServiceClient CreateMockGraphClient(
        HttpStatusCode responseCode = HttpStatusCode.Accepted)
    {
        var handler = new MockHttpMessageHandler(responseCode);
        var httpClient = new HttpClient(handler);
        return new GraphServiceClient(httpClient);
    }

    private static GraphServiceClient CreateFailingGraphClient()
    {
        var errorJson = "{\"error\":{\"code\":\"Authorization_RequestDenied\",\"message\":\"Access denied\"}}";
        var handler = new MockHttpMessageHandler(HttpStatusCode.Forbidden, errorJson);
        var httpClient = new HttpClient(handler);
        return new GraphServiceClient(httpClient);
    }

    /// <summary>
    /// Creates a CommunicationService with a custom options configuration (e.g., no senders).
    /// </summary>
    private CommunicationService CreateServiceWithOptions(
        CommunicationOptions options,
        ICommunicationDataverseService? communicationDataverse = null,
        IGenericEntityService? genericEntityService = null)
    {
        var accountService = new CommunicationAccountService(
            Mock.Of<IDataverseService>(),
            Mock.Of<IDataverseService>(),
            Mock.Of<IDistributedCache>(),
            Mock.Of<ILogger<CommunicationAccountService>>());
        var senderValidator = new ApprovedSenderValidator(
            Options.Create(options),
            accountService,
            Mock.Of<IDistributedCache>(),
            Mock.Of<ILogger<ApprovedSenderValidator>>());
        return new CommunicationService(
            CommunicationChannelTestFactory.CreateDispatcher(_graphClientFactoryMock.Object),
            senderValidator,
            communicationDataverse ?? Mock.Of<ICommunicationDataverseService>(),
            genericEntityService ?? Mock.Of<IGenericEntityService>(),
            Mock.Of<IDocumentDataverseService>(),
            null!, // CommunicationAccountService — not tested here
            null!, // JobSubmissionService — not tested here
            Mock.Of<ICommunicationEnrichmentService>(),
            Options.Create(options),
            Sprk.Bff.Api.Tests.TestInfrastructure.CoreAncestorResolverFixtures.Inert(),
            new Sprk.Bff.Api.Tests.TestInfrastructure.RecordOwnershipResolverDouble(),
            _loggerMock.Object);
    }

    /// <summary>
    /// Mock HTTP handler that returns a configurable response for Graph SDK testing.
    /// </summary>
    private class MockHttpMessageHandler : HttpMessageHandler
    {
        private readonly HttpStatusCode _statusCode;
        private readonly string? _responseContent;

        public MockHttpMessageHandler(HttpStatusCode statusCode, string? responseContent = null)
        {
            _statusCode = statusCode;
            _responseContent = responseContent;
        }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(_statusCode);

            if (_responseContent is not null)
            {
                response.Content = new StringContent(_responseContent, Encoding.UTF8, "application/json");
            }

            return Task.FromResult(response);
        }
    }

    #endregion

    #region Validation Errors

    [Fact]
    public async Task SendAsync_WithNoRecipients_ThrowsValidationError()
    {
        // Arrange
        var request = CreateValidRequest(to: Array.Empty<string>());

        // Act
        var act = () => _sut.SendAsync(request);

        // Assert
        var ex = await act.Should().ThrowAsync<SdapProblemException>();
        ex.Which.Code.Should().Be("VALIDATION_ERROR");
        ex.Which.Detail.Should().Contain("recipient");
        ex.Which.StatusCode.Should().Be(400);
    }

    [Fact]
    public async Task SendAsync_WithBlankSubject_ThrowsValidationError()
    {
        // Arrange
        var request = CreateValidRequest(subject: "   ");

        // Act
        var act = () => _sut.SendAsync(request);

        // Assert
        var ex = await act.Should().ThrowAsync<SdapProblemException>();
        ex.Which.Code.Should().Be("VALIDATION_ERROR");
        ex.Which.Detail.Should().Contain("Subject");
        ex.Which.StatusCode.Should().Be(400);
    }

    [Fact]
    public async Task SendAsync_WithBlankBody_ThrowsValidationError()
    {
        // Arrange
        var request = CreateValidRequest(body: "");

        // Act
        var act = () => _sut.SendAsync(request);

        // Assert
        var ex = await act.Should().ThrowAsync<SdapProblemException>();
        ex.Which.Code.Should().Be("VALIDATION_ERROR");
        ex.Which.Detail.Should().Contain("Body");
        ex.Which.StatusCode.Should().Be(400);
    }

    #endregion

    #region Sender Resolution Errors

    [Fact]
    public async Task SendAsync_WithInvalidSender_ThrowsInvalidSenderError()
    {
        // Arrange
        var request = CreateValidRequest(fromMailbox: "unauthorized@evil.com");

        // Act
        var act = () => _sut.SendAsync(request);

        // Assert
        var ex = await act.Should().ThrowAsync<SdapProblemException>();
        ex.Which.Code.Should().Be("INVALID_SENDER");
        ex.Which.StatusCode.Should().Be(400);
    }

    [Fact]
    public async Task SendAsync_WithNoDefaultSender_ThrowsNoDefaultSenderError()
    {
        // Arrange — service with no approved senders configured
        var emptyOptions = new CommunicationOptions
        {
            ApprovedSenders = Array.Empty<ApprovedSenderConfig>()
        };
        var service = CreateServiceWithOptions(emptyOptions);
        var request = CreateValidRequest(fromMailbox: null);

        // Act
        var act = () => service.SendAsync(request);

        // Assert
        var ex = await act.Should().ThrowAsync<SdapProblemException>();
        ex.Which.Code.Should().Be("NO_DEFAULT_SENDER");
        ex.Which.StatusCode.Should().Be(400);
    }

    // bff-performance-r1 task 023: a refused sender (or a sender at its daily limit) is answered before any attachment is read.
    // The probes are the first two things the attachment download touches: the scope it opens and the document row it loads.
    private (CommunicationService Sut, Mock<IServiceScopeFactory> Scopes, Mock<IDocumentDataverseService> Documents) CreateServiceWithAttachmentProbes(
        CommunicationAccountService accountService)
    {
        var options = CreateDefaultOptions();
        var senderValidator = new ApprovedSenderValidator(
            Options.Create(options),
            accountService,
            Mock.Of<IDistributedCache>(),
            Mock.Of<ILogger<ApprovedSenderValidator>>());
        var scopes = new Mock<IServiceScopeFactory>();
        scopes.Setup(f => f.CreateScope()).Throws(new InvalidOperationException("attachment download reached"));
        var documents = new Mock<IDocumentDataverseService>();

        var sut = new CommunicationService(
            CommunicationChannelTestFactory.CreateDispatcher(_graphClientFactoryMock.Object),
            senderValidator,
            Mock.Of<ICommunicationDataverseService>(),
            Mock.Of<IGenericEntityService>(),
            documents.Object,
            accountService,
            null!, // JobSubmissionService — not reached
            Mock.Of<ICommunicationEnrichmentService>(),
            Options.Create(options),
            Sprk.Bff.Api.Tests.TestInfrastructure.CoreAncestorResolverFixtures.Inert(),
            new Sprk.Bff.Api.Tests.TestInfrastructure.RecordOwnershipResolverDouble(),
            _loggerMock.Object,
            scopeFactory: scopes.Object);
        return (sut, scopes, documents);
    }

    private static CommunicationAccountService CreateAccountService(Mock<IDataverseService> dataverse) => new(
        dataverse.Object,
        dataverse.Object,
        Mock.Of<IDistributedCache>(),
        Mock.Of<ILogger<CommunicationAccountService>>());

    [Fact]
    public async Task SendAsync_WithInvalidSenderAndAttachments_RefusesBeforeReadingAnyAttachment()
    {
        // Arrange — an unapproved From mailbox on a send that names attachments
        var (sut, scopes, documents) = CreateServiceWithAttachmentProbes(CreateAccountService(new Mock<IDataverseService>()));
        var request = CreateValidRequest(fromMailbox: "unauthorized@evil.com") with
        {
            AttachmentDocumentIds = new[] { Guid.NewGuid().ToString(), Guid.NewGuid().ToString() }
        };

        // Act
        var act = () => sut.SendAsync(request);

        // Assert — refused as an invalid sender; nothing was downloaded
        var ex = await act.Should().ThrowAsync<SdapProblemException>();
        ex.Which.Code.Should().Be("INVALID_SENDER");
        ex.Which.StatusCode.Should().Be(400);
        scopes.Verify(f => f.CreateScope(), Times.Never, "the attachment download opens a scope first");
        documents.Verify(d => d.GetDocumentAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task SendAsync_WithSenderAtDailyLimitAndAttachments_RefusesBeforeReadingAnyAttachment()
    {
        // Arrange — the approved default sender has sent its whole daily allowance
        var account = new Microsoft.Xrm.Sdk.Entity("sprk_communicationaccount") { Id = Guid.NewGuid() };
        account["sprk_emailaddress"] = "noreply@contoso.com";
        account["sprk_name"] = "Contoso Notifications";
        account["sprk_sendenabled"] = true;
        account["sprk_isdefaultsender"] = true;
        account["sprk_sendstoday"] = 5;
        account["sprk_dailysendlimit"] = 5;
        var dataverse = new Mock<IDataverseService>();
        dataverse
            .Setup(d => d.QueryCommunicationAccountsAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { account });
        var (sut, scopes, documents) = CreateServiceWithAttachmentProbes(CreateAccountService(dataverse));
        var request = CreateValidRequest(fromMailbox: "noreply@contoso.com") with
        {
            AttachmentDocumentIds = new[] { Guid.NewGuid().ToString() }
        };

        // Act
        var act = () => sut.SendAsync(request);

        // Assert — refused at the limit; nothing was downloaded
        var ex = await act.Should().ThrowAsync<SdapProblemException>();
        ex.Which.Code.Should().Be("DAILY_SEND_LIMIT_REACHED");
        ex.Which.StatusCode.Should().Be(429);
        scopes.Verify(f => f.CreateScope(), Times.Never, "the attachment download opens a scope first");
        documents.Verify(d => d.GetDocumentAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task SendAsync_UserModeCallerNotEnabledWithAttachments_RefusesBeforeReadingAnyAttachment()
    {
        // Arrange — a send-as-user email with attachments whose caller has no enabled Dataverse user (the sender read answers null)
        var (sut, scopes, documents) = CreateServiceWithAttachmentProbes(CreateAccountService(new Mock<IDataverseService>()));
        var request = CreateValidRequest() with
        {
            SendMode = SendMode.User,
            AttachmentDocumentIds = new[] { Guid.NewGuid().ToString() }
        };

        // Act
        var act = () => sut.SendAsync(request, CreateMockHttpContext(oid: SenderOid));

        // Assert — refused as a disabled sender; nothing was downloaded
        var ex = await act.Should().ThrowAsync<SdapProblemException>();
        ex.Which.Code.Should().Be("sdap.communication.sender_disabled");
        ex.Which.StatusCode.Should().Be(403);
        scopes.Verify(f => f.CreateScope(), Times.Never, "the attachment download opens a scope first");
        documents.Verify(d => d.GetDocumentAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    #endregion

    #region Graph Client Errors

    [Fact]
    public async Task SendAsync_WhenGraphClientThrows_ThrowsGraphSendFailedError()
    {
        // Arrange — Graph client returns 403 Forbidden with OData error body
        _graphClientFactoryMock
            .Setup(f => f.ForApp())
            .Returns(CreateFailingGraphClient());

        var request = CreateValidRequest();

        // Act
        var act = () => _sut.SendAsync(request);

        // Assert
        var ex = await act.Should().ThrowAsync<SdapProblemException>();
        ex.Which.Code.Should().Be("GRAPH_SEND_FAILED");
        ex.Which.Title.Should().Be("Email Send Failed");
    }

    #endregion

    #region Successful Send

    [Fact]
    public async Task SendAsync_WithValidRequest_ReturnsSuccessResponse()
    {
        // Arrange
        var request = CreateValidRequest(
            to: new[] { "user@example.com" },
            subject: "Hello",
            body: "<p>World</p>",
            correlationId: "test-corr-123");

        // Act
        var response = await _sut.SendAsync(request);

        // Assert
        response.Should().NotBeNull();
        response.Status.Should().Be(CommunicationStatus.Send);
        response.From.Should().Be("noreply@contoso.com");
        response.CorrelationId.Should().Be("test-corr-123");
        response.GraphMessageId.Should().Be("test-corr-123");
        response.SentAt.Should().BeCloseTo(DateTimeOffset.UtcNow, TimeSpan.FromSeconds(5));
        response.CommunicationId.Should().Be(Guid.Empty, "Mock.Of<IGenericEntityService>().CreateAsync returns Guid.Empty");
    }

    #endregion

    #region Correlation ID Handling

    [Fact]
    public async Task SendAsync_SetsCorrectCorrelationId_WhenProvided()
    {
        // Arrange
        var request = CreateValidRequest(correlationId: "my-custom-correlation-id");

        // Act
        var response = await _sut.SendAsync(request);

        // Assert
        response.CorrelationId.Should().Be("my-custom-correlation-id");
    }

    [Fact]
    public async Task SendAsync_GeneratesCorrelationId_WhenNotProvided()
    {
        // Arrange
        var request = CreateValidRequest(correlationId: null);

        // Act
        var response = await _sut.SendAsync(request);

        // Assert
        response.CorrelationId.Should().NotBeNullOrWhiteSpace();
        response.CorrelationId!.Length.Should().Be(32, "auto-generated correlation IDs use Guid.ToString(\"N\") which produces 32 hex chars");
    }

    #endregion

    #region Phase 7: Individual Send (User Mode)

    private static HttpContext CreateMockHttpContext(string email = "user@contoso.com", string? oid = SenderOid)
    {
        var claims = new List<Claim>
        {
            new Claim("preferred_username", email)
        };
        if (oid != null) claims.Add(new Claim("oid", oid));
        var identity = new ClaimsIdentity(claims, "test");
        var principal = new ClaimsPrincipal(identity);
        var httpContext = new DefaultHttpContext { User = principal };
        return httpContext;
    }

    [Fact]
    public async Task SendAsync_UserMode_SkipsApprovedSenderValidator()
    {
        // Arrange — Use an invalid fromMailbox that would fail ApprovedSenderValidator.
        // If validator runs, this will throw INVALID_SENDER. In User mode, it should be skipped.
        var request = new SendCommunicationRequest
        {
            To = new[] { "recipient@example.com" },
            Subject = "Test Subject",
            Body = "<p>Test body</p>",
            BodyFormat = BodyFormat.HTML,
            CommunicationType = CommunicationType.Email,
            SendMode = SendMode.User,
            FromMailbox = "unauthorized@evil.com" // would fail if validator runs
        };

        var httpContext = CreateMockHttpContext();

        _graphClientFactoryMock
            .Setup(f => f.ForUserAsync(It.IsAny<HttpContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateMockGraphClient());

        // Act
        var response = await _sut.SendAsync(request, httpContext);

        // Assert — Should succeed without INVALID_SENDER error (validator was skipped)
        response.Should().NotBeNull();
        response.Status.Should().Be(CommunicationStatus.Send);
        response.From.Should().Be("user@contoso.com", "User mode resolves sender from claims, not from ApprovedSenderValidator");
    }

    [Fact]
    public async Task SendAsync_UserMode_UsesForUserAsync()
    {
        // Arrange
        var request = new SendCommunicationRequest
        {
            To = new[] { "recipient@example.com" },
            Subject = "Test Subject",
            Body = "<p>Test body</p>",
            BodyFormat = BodyFormat.HTML,
            CommunicationType = CommunicationType.Email,
            SendMode = SendMode.User
        };

        var httpContext = CreateMockHttpContext();

        _graphClientFactoryMock
            .Setup(f => f.ForUserAsync(It.IsAny<HttpContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateMockGraphClient());

        // Act
        await _sut.SendAsync(request, httpContext);

        // Assert — ForUserAsync called (not ForApp)
        _graphClientFactoryMock.Verify(
            f => f.ForUserAsync(httpContext, It.IsAny<CancellationToken>()),
            Times.Once,
            "User mode must use ForUserAsync for OBO flow");

        _graphClientFactoryMock.Verify(
            f => f.ForApp(),
            Times.Never,
            "User mode must NOT call ForApp");
    }

    [Fact]
    public async Task SendAsync_SharedMailboxMode_IsUnchanged()
    {
        // Arrange — Explicit SharedMailbox mode (default path)
        var request = new SendCommunicationRequest
        {
            To = new[] { "recipient@example.com" },
            Subject = "Test Subject",
            Body = "<p>Test body</p>",
            BodyFormat = BodyFormat.HTML,
            CommunicationType = CommunicationType.Email,
            SendMode = SendMode.SharedMailbox
        };

        // Act
        var response = await _sut.SendAsync(request);

        // Assert — Uses ForApp (shared mailbox path), response reflects approved sender
        _graphClientFactoryMock.Verify(
            f => f.ForApp(),
            Times.AtLeastOnce,
            "SharedMailbox mode must use ForApp for app-only auth");

        _graphClientFactoryMock.Verify(
            f => f.ForUserAsync(It.IsAny<HttpContext>(), It.IsAny<CancellationToken>()),
            Times.Never,
            "SharedMailbox mode must NOT call ForUserAsync");

        response.Should().NotBeNull();
        response.Status.Should().Be(CommunicationStatus.Send);
        response.From.Should().Be("noreply@contoso.com", "SharedMailbox mode uses approved sender from config");
    }

    [Fact]
    public async Task SendAsync_DefaultSendMode_IsSharedMailbox()
    {
        // Arrange — Request without explicit SendMode (should default to SharedMailbox)
        var request = CreateValidRequest();

        // Act
        var response = await _sut.SendAsync(request);

        // Assert — Default behavior is SharedMailbox (ForApp)
        request.SendMode.Should().Be(SendMode.SharedMailbox, "SendMode should default to SharedMailbox");

        _graphClientFactoryMock.Verify(
            f => f.ForApp(),
            Times.AtLeastOnce,
            "Default send mode should use ForApp (SharedMailbox path)");

        _graphClientFactoryMock.Verify(
            f => f.ForUserAsync(It.IsAny<HttpContext>(), It.IsAny<CancellationToken>()),
            Times.Never,
            "Default send mode should NOT call ForUserAsync");

        response.Should().NotBeNull();
        response.Status.Should().Be(CommunicationStatus.Send);
        response.From.Should().Be("noreply@contoso.com");
    }

    [Fact]
    public async Task SendAsync_UserMode_ResolvesUserEmailFromClaims()
    {
        // Arrange — HttpContext with a specific preferred_username claim
        var expectedEmail = "jane.doe@lawfirm.com";
        var httpContext = CreateMockHttpContext(email: expectedEmail, oid: "aad-object-id-123");

        var request = new SendCommunicationRequest
        {
            To = new[] { "client@example.com" },
            Subject = "Legal Update",
            Body = "<p>Status update on your matter.</p>",
            BodyFormat = BodyFormat.HTML,
            CommunicationType = CommunicationType.Email,
            SendMode = SendMode.User,
            CorrelationId = "corr-user-email-test"
        };

        _graphClientFactoryMock
            .Setup(f => f.ForUserAsync(It.IsAny<HttpContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateMockGraphClient());

        // Act
        var response = await _sut.SendAsync(request, httpContext);

        // Assert — From address should be the user's email from claims
        response.Should().NotBeNull();
        response.From.Should().Be(expectedEmail, "User mode must resolve sender email from HttpContext claims");
        response.CorrelationId.Should().Be("corr-user-email-test");
        response.Status.Should().Be(CommunicationStatus.Send);
    }

    [Fact]
    public async Task SendAsync_UserMode_WithoutHttpContext_ThrowsOboContextRequired()
    {
        // Arrange — User mode but no HttpContext provided
        var request = new SendCommunicationRequest
        {
            To = new[] { "recipient@example.com" },
            Subject = "Test Subject",
            Body = "<p>Test body</p>",
            BodyFormat = BodyFormat.HTML,
            CommunicationType = CommunicationType.Email,
            SendMode = SendMode.User
        };

        // Act
        var act = () => _sut.SendAsync(request, httpContext: null);

        // Assert
        var ex = await act.Should().ThrowAsync<SdapProblemException>();
        ex.Which.Code.Should().Be("OBO_CONTEXT_REQUIRED");
        ex.Which.StatusCode.Should().Be(400);
        ex.Which.Detail.Should().Contain("HttpContext");
    }

    [Fact]
    public async Task SendAsync_UserMode_WithNoEmailClaim_ThrowsUserEmailNotFound()
    {
        // Arrange — HttpContext with no email-related claims
        var identity = new ClaimsIdentity(new[] { new Claim("name", "Some User") }, "test");
        var principal = new ClaimsPrincipal(identity);
        var httpContext = new DefaultHttpContext { User = principal };

        var request = new SendCommunicationRequest
        {
            To = new[] { "recipient@example.com" },
            Subject = "Test Subject",
            Body = "<p>Test body</p>",
            BodyFormat = BodyFormat.HTML,
            CommunicationType = CommunicationType.Email,
            SendMode = SendMode.User
        };

        // Act
        var act = () => _sut.SendAsync(request, httpContext);

        // Assert
        var ex = await act.Should().ThrowAsync<SdapProblemException>();
        ex.Which.Code.Should().Be("USER_EMAIL_NOT_FOUND");
        ex.Which.StatusCode.Should().Be(400);
        ex.Which.Detail.Should().Contain("email");
    }

    [Fact]
    public async Task SendAsync_UserMode_WhenGraphFails_ThrowsGraphSendFailedWithUserSendMode()
    {
        // Arrange — OBO Graph client returns 403 Forbidden
        var request = new SendCommunicationRequest
        {
            To = new[] { "recipient@example.com" },
            Subject = "Test Subject",
            Body = "<p>Test body</p>",
            BodyFormat = BodyFormat.HTML,
            CommunicationType = CommunicationType.Email,
            SendMode = SendMode.User
        };

        var httpContext = CreateMockHttpContext();

        _graphClientFactoryMock
            .Setup(f => f.ForUserAsync(It.IsAny<HttpContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateFailingGraphClient());

        // Act
        var act = () => _sut.SendAsync(request, httpContext);

        // Assert
        var ex = await act.Should().ThrowAsync<SdapProblemException>();
        ex.Which.Code.Should().Be("GRAPH_SEND_FAILED");
        ex.Which.Title.Should().Be("Email Send Failed");
    }

    #endregion

    #region Issue #2033: a send-as-user email needs the caller's ENABLED Dataverse user (fail closed)

    // Owner decision: a user disabled in Dataverse but still active in Entra is REFUSED, not allowed-and-recorded. The read is
    // the existing oid -> systemuserid resolution, which excludes a disabled user (#1576), so "no enabled systemuser" refuses.

    private const string SenderOid = "20330000-0000-0000-0000-000000000001";
    private static readonly Guid EnabledSenderSystemUserId = Guid.Parse("20330000-0000-0000-0000-000000000002");

    private static SendCommunicationRequest UserModeEmail() => CreateValidRequest() with { SendMode = SendMode.User };

    private (CommunicationService Service, Mock<ICommunicationDataverseService> Comm, Mock<IGenericEntityService> Writes) UserModeService(
        Action<Mock<ICommunicationDataverseService>> configureSenderRead)
    {
        _graphClientFactoryMock
            .Setup(f => f.ForUserAsync(It.IsAny<HttpContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateMockGraphClient());

        var comm = new Mock<ICommunicationDataverseService>();
        configureSenderRead(comm);
        var writes = new Mock<IGenericEntityService>();
        return (CreateServiceWithOptions(CreateDefaultOptions(), comm.Object, writes.Object), comm, writes);
    }

    private void AssertNothingSentOrWritten(Mock<ICommunicationDataverseService> comm, Mock<IGenericEntityService> writes)
    {
        _graphClientFactoryMock.Verify(
            f => f.ForUserAsync(It.IsAny<HttpContext>(), It.IsAny<CancellationToken>()), Times.Never, "no mail is sent");
        _graphClientFactoryMock.Verify(f => f.ForApp(), Times.Never, "no mail is sent");
        writes.Invocations.Should().BeEmpty("no record is read for, or written by, a refused send");
        comm.Invocations.Where(i => i.Method.Name != nameof(ICommunicationDataverseService.QuerySystemUserByAzureAdOidAsync))
            .Should().BeEmpty("the sender read is the only Dataverse call before the refusal");
    }

    [Fact]
    public async Task SendAsync_UserMode_CallerDisabledInDataverse_Refuses403AndSendsAndWritesNothing()
    {
        // The existing resolution answers null for a disabled systemuser (isdisabled = false filter).
        var (service, comm, writes) = UserModeService(c => c
            .Setup(x => x.QuerySystemUserByAzureAdOidAsync(SenderOid, It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid?)null));

        var act = () => service.SendAsync(UserModeEmail(), CreateMockHttpContext(oid: SenderOid));

        var ex = await act.Should().ThrowAsync<SdapProblemException>();
        ex.Which.StatusCode.Should().Be(403);
        ex.Which.Code.Should().Be("sdap.communication.sender_disabled");
        AssertNothingSentOrWritten(comm, writes);
    }

    [Fact]
    public async Task SendAsync_UserMode_SenderReadFaults_Refuses503AndSendsAndWritesNothing()
    {
        var (service, comm, writes) = UserModeService(c => c
            .Setup(x => x.QuerySystemUserByAzureAdOidAsync(SenderOid, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("dataverse unavailable")));

        var act = () => service.SendAsync(UserModeEmail(), CreateMockHttpContext(oid: SenderOid));

        var ex = await act.Should().ThrowAsync<SdapProblemException>();
        ex.Which.StatusCode.Should().Be(503);
        ex.Which.Code.Should().Be("sdap.communication.sender_status_unavailable");
        AssertNothingSentOrWritten(comm, writes);
    }

    [Fact]
    public async Task SendAsync_UserMode_CallerWithoutObjectId_Refuses401AndSendsAndWritesNothing()
    {
        // No oid: the sender's Dataverse user cannot be read, so it cannot be confirmed enabled (CallerResolution: null is 401).
        var (service, comm, writes) = UserModeService(_ => { });

        var act = () => service.SendAsync(UserModeEmail(), CreateMockHttpContext(oid: null));

        var ex = await act.Should().ThrowAsync<SdapProblemException>();
        ex.Which.StatusCode.Should().Be(401);
        ex.Which.Code.Should().Be("sdap.communication.sender_unidentified");
        AssertNothingSentOrWritten(comm, writes);
        comm.Invocations.Should().BeEmpty();
    }

    [Fact]
    public async Task SendAsync_UserMode_CallerEnabled_SendsAsBeforeAndStampsSentBy()
    {
        // Must-not-fire: an enabled caller sends, and the record names them in sprk_sentby.
        var (service, _, writes) = UserModeService(c => c
            .Setup(x => x.QuerySystemUserByAzureAdOidAsync(SenderOid, It.IsAny<CancellationToken>()))
            .ReturnsAsync(EnabledSenderSystemUserId));
        Microsoft.Xrm.Sdk.Entity? created = null;
        writes.Setup(w => w.CreateAsync(It.IsAny<Microsoft.Xrm.Sdk.Entity>(), It.IsAny<CancellationToken>()))
            .Callback<Microsoft.Xrm.Sdk.Entity, CancellationToken>((e, _) => created = e)
            .ReturnsAsync(Guid.NewGuid());

        var response = await service.SendAsync(UserModeEmail(), CreateMockHttpContext(oid: SenderOid));

        response.Status.Should().Be(CommunicationStatus.Send);
        _graphClientFactoryMock.Verify(
            f => f.ForUserAsync(It.IsAny<HttpContext>(), It.IsAny<CancellationToken>()), Times.Once);
        created.Should().NotBeNull();
        created!.GetAttributeValue<Microsoft.Xrm.Sdk.EntityReference>("sprk_sentby")!.Id.Should().Be(EnabledSenderSystemUserId);
    }

    [Fact]
    public async Task SendAsync_SharedMailbox_CallerDisabledInDataverse_IsUnchanged()
    {
        // Out of scope by decision: a shared-mailbox send is not the caller sending as themselves. It still goes out, unstamped.
        var (service, _, _) = UserModeService(c => c
            .Setup(x => x.QuerySystemUserByAzureAdOidAsync(SenderOid, It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid?)null));

        var response = await service.SendAsync(CreateValidRequest(), CreateMockHttpContext(oid: SenderOid));

        response.Status.Should().Be(CommunicationStatus.Send);
        _graphClientFactoryMock.Verify(f => f.ForApp(), Times.AtLeastOnce);
    }

    #endregion
}
