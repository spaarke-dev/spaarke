using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Sprk.Bff.Api.Models.Ai.Chat;
using Xunit;

namespace Sprk.Bff.Api.Tests.Api.Ai;

// Task 070 (2026-05-31) → Task 023 r2 (2026-06-01): class-level trait "repaired".
// GitHub #4309: the route is now {analysisId:guid} behind the analysis-read rule (the same rule as
// GET /api/ai/analysis/{analysisId:guid}). The non-GUID test seam (Analysis:UseStubResolver) can no longer be
// reached through HTTP, so the response-shape tests that relied on it now run against a GUID in the
// AnalysisAuthHost, with the read rule allowing the caller (as the GET analysis contract tests do).
[Trait("status", "repaired")]

/// <summary>
/// Tests for the GET /api/ai/chat/context-mappings/analysis/{analysisId:guid} endpoint.
///
/// Tests cover:
/// - Endpoint registration and route structure (ADR-001: Minimal API), through the real Program pipeline
/// - Authentication/authorization enforcement (ADR-008: endpoint filters)
/// - A caller the read rule allows gets 200 with <see cref="AnalysisChatContextResponse"/>
/// - Missing auth is not 200; a non-GUID id does not match the route
/// - Response model structure (inline actions, playbook info, analysis context)
///
/// The authorization decisions themselves (deny cases, uniform 404, withholding) are in
/// <c>AnalysisEndpointsAuthorizationContractTests</c> (#4309 region).
/// </summary>
public class AnalysisChatContextEndpointsTests : IClassFixture<CustomWebAppFactory>
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    private readonly HttpClient _client;

    public AnalysisChatContextEndpointsTests(CustomWebAppFactory factory)
    {
        _client = factory.CreateClient();
    }

    // =========================================================================
    // Authentication and routing through the real Program pipeline (ADR-001, ADR-008)
    // =========================================================================

    [Fact]
    public async Task GetAnalysisChatContext_WithoutAuth_ReturnsUnauthorized()
    {
        // Arrange — no Authorization header (FakeAuthHandler rejects unauthenticated requests)

        // Act
        var response = await _client.GetAsync($"/api/ai/chat/context-mappings/analysis/{Guid.NewGuid()}");

        // Assert
        response.StatusCode.Should().BeOneOf(
            [HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden, HttpStatusCode.InternalServerError],
            "endpoint requires authorization (ADR-008); unauthenticated requests must not return 200");
    }

    [Fact]
    public async Task GetAnalysisChatContext_WithAuth_IsRoutedToTheAnalysisReadRule()
    {
        // Arrange
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "test-token");

        // Act — an analysis the fixture's Dataverse cannot show the caller
        var response = await _client.GetAsync($"/api/ai/chat/context-mappings/analysis/{Guid.NewGuid()}");

        // Assert — the endpoint is registered and the read rule answered: the uniform 404 carries a reasonCode,
        // a route miss does not.
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        body["reasonCode"]!.GetValue<string>().Should().Be("sdap.access.deny.record_unavailable",
            "the analysis-read rule refuses with the uniform 404, so an unknown id and a refused id look alike");
    }

    [Fact]
    public async Task GetAnalysisChatContext_NonGuidId_DoesNotMatchTheRoute()
    {
        // Arrange
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "test-token");

        // Act — the former stub path (non-GUID id) is no longer reachable through HTTP
        var response = await _client.GetAsync("/api/ai/chat/context-mappings/analysis/analysis-stub-001");

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await response.Content.ReadAsStringAsync()).Should().BeEmpty("no endpoint matched, so nothing ran");
    }

    // =========================================================================
    // Successful Resolution Tests (200 OK) — a GUID the read rule allows
    // =========================================================================

    /// <summary>
    /// Starts an <see cref="AnalysisAuthHost"/> with an analysis on a document the caller may Read and no playbook
    /// (so the resolver falls back to all seven capabilities), and GETs its chat context.
    /// </summary>
    private static async Task<(HttpResponseMessage Response, Guid AnalysisId, AnalysisAuthHost Host)> GetAllowedAsync()
    {
        var host = await AnalysisAuthHost.StartAsync();
        var analysisId = Guid.NewGuid();
        var documentId = Guid.NewGuid();
        host.SeedAnalysis(analysisId, new() { ["sprk_documentid"] = ("sprk_document", documentId) });
        host.Access.Grant("sprk_documents", documentId, Spaarke.Dataverse.AccessRights.Read);

        var request = new HttpRequestMessage(HttpMethod.Get, $"/api/ai/chat/context-mappings/analysis/{analysisId}");
        request.Headers.Add(AnalysisAuthzTestAuthHandler.CallerHeader, "1");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "caller-token");
        return (await host.SendAsync(request), analysisId, host);
    }

    private static async Task<AnalysisChatContextResponse> ReadContextAsync(HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var context = JsonSerializer.Deserialize<AnalysisChatContextResponse>(
            await response.Content.ReadAsStringAsync(), JsonOptions);
        context.Should().NotBeNull("response should deserialize to AnalysisChatContextResponse");
        return context!;
    }

    [Fact]
    [Trait("status", "repaired")]
    public async Task GetAnalysisChatContext_AllowedReader_Returns200()
    {
        var (response, _, host) = await GetAllowedAsync();
        await using var hostScope = host;

        response.StatusCode.Should().Be(HttpStatusCode.OK,
            "a caller the analysis-read rule allows gets the resolved context");
    }

    [Fact]
    [Trait("status", "repaired")]
    public async Task GetAnalysisChatContext_AllowedReader_ResponseDeserializesTo_AnalysisChatContextResponse()
    {
        var (response, _, host) = await GetAllowedAsync();
        await using var hostScope = host;

        var context = await ReadContextAsync(response);

        context.AnalysisContext.Should().NotBeNull("response must include AnalysisContext");
        context.InlineActions.Should().NotBeNull("response must include InlineActions list");
    }

    [Fact]
    [Trait("status", "repaired")]
    public async Task GetAnalysisChatContext_AllowedReader_ResponseContainsAnalysisId()
    {
        var (response, analysisId, host) = await GetAllowedAsync();
        await using var hostScope = host;

        var context = await ReadContextAsync(response);

        context.AnalysisContext.AnalysisId.Should().Be(analysisId.ToString(),
            "AnalysisContext.AnalysisId must match the route parameter");
    }

    [Fact]
    [Trait("status", "repaired")]
    public async Task GetAnalysisChatContext_AllowedReader_ResponseHasNonEmptyDefaultPlaybookName()
    {
        var (response, _, host) = await GetAllowedAsync();
        await using var hostScope = host;

        var context = await ReadContextAsync(response);

        context.DefaultPlaybookName.Should().NotBeNullOrWhiteSpace(
            "DefaultPlaybookName must be present so the AnalysisWorkspace UI can display it");
    }

    [Fact]
    [Trait("status", "repaired")]
    public async Task GetAnalysisChatContext_AllowedReader_NoPlaybook_ContainsAllSevenInlineActions()
    {
        var (response, _, host) = await GetAllowedAsync();
        await using var hostScope = host;

        var context = await ReadContextAsync(response);

        context.InlineActions.Should().HaveCount(7,
            "an analysis with no playbook falls back to all 7 capability actions so the UI can render QuickActionChips");
    }

    [Fact]
    [Trait("status", "repaired")]
    public async Task GetAnalysisChatContext_AllowedReader_IncludesSelectionReviseWithDiffType()
    {
        var (response, _, host) = await GetAllowedAsync();
        await using var hostScope = host;

        var context = await ReadContextAsync(response);
        var selectionRevise = context.InlineActions
            .FirstOrDefault(a => a.Id == PlaybookCapabilities.SelectionRevise);

        selectionRevise.Should().NotBeNull("selection_revise action must be present");
        selectionRevise!.ActionType.Should().Be("diff",
            "selection_revise must be of actionType 'diff' to trigger DiffReviewPanel");
    }

    [Fact]
    [Trait("status", "repaired")]
    public async Task GetAnalysisChatContext_AllowedReader_ContentType_IsApplicationJson()
    {
        var (response, _, host) = await GetAllowedAsync();
        await using var hostScope = host;

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/json",
            "endpoint response must be application/json for JSON deserialization by the client");
    }
}

/// <summary>
/// Model validation and serialization tests for <see cref="AnalysisChatContextResponse"/>
/// and related record types.
///
/// These tests validate the response model structure without requiring the full web application
/// stack — no HTTP pipeline, no DI, pure type testing.
/// </summary>
public class AnalysisChatContextResponseModelTests
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    [Fact]
    public void AnalysisChatContextResponse_CanBeCreated_WithAllFields()
    {
        // Arrange & Act
        var response = new AnalysisChatContextResponse(
            DefaultPlaybookId: "playbook-001",
            DefaultPlaybookName: "Patent Claims Analysis",
            AvailablePlaybooks:
            [
                new AnalysisPlaybookInfo("playbook-001", "Patent Claims Analysis", "Analyzes patent claims"),
            ],
            InlineActions:
            [
                new InlineActionInfo(PlaybookCapabilities.Search, "Search", "chat", "Search knowledge sources"),
                new InlineActionInfo(PlaybookCapabilities.SelectionRevise, "Revise Selection", "diff", "Revise selected text"),
            ],
            KnowledgeSources:
            [
                new AnalysisKnowledgeSourceInfo("rag_index", "ks-001", "Patent Index"),
            ],
            AnalysisContext: new AnalysisContextInfo(
                AnalysisId: "analysis-001",
                AnalysisType: "patent_claims",
                MatterType: "ip_litigation",
                PracticeArea: "intellectual_property",
                SourceFileId: "file-001",
                SourceContainerId: "container-001"));

        // Assert
        response.DefaultPlaybookId.Should().Be("playbook-001");
        response.DefaultPlaybookName.Should().Be("Patent Claims Analysis");
        response.AvailablePlaybooks.Should().HaveCount(1);
        response.InlineActions.Should().HaveCount(2);
        response.KnowledgeSources.Should().HaveCount(1);
        response.AnalysisContext.AnalysisId.Should().Be("analysis-001");
        response.AnalysisContext.AnalysisType.Should().Be("patent_claims");
    }

    [Fact]
    public void AnalysisChatContextResponse_SerializesToJson_WithCamelCase()
    {
        // Arrange
        var response = new AnalysisChatContextResponse(
            DefaultPlaybookId: "playbook-001",
            DefaultPlaybookName: "Test Playbook",
            AvailablePlaybooks: [],
            InlineActions: [new InlineActionInfo("search", "Search", "chat")],
            KnowledgeSources: [],
            AnalysisContext: new AnalysisContextInfo(
                AnalysisId: "analysis-001",
                AnalysisType: null,
                MatterType: null,
                PracticeArea: null,
                SourceFileId: null,
                SourceContainerId: null));

        // Act
        var json = JsonSerializer.Serialize(response, JsonOptions);

        // Assert
        json.Should().Contain("\"defaultPlaybookId\"");
        json.Should().Contain("\"defaultPlaybookName\"");
        json.Should().Contain("\"availablePlaybooks\"");
        json.Should().Contain("\"inlineActions\"");
        json.Should().Contain("\"knowledgeSources\"");
        json.Should().Contain("\"analysisContext\"");
    }

    [Fact]
    public void AnalysisChatContextResponse_RoundTrips_ThroughJsonSerialization()
    {
        // Arrange
        var original = new AnalysisChatContextResponse(
            DefaultPlaybookId: "playbook-abc",
            DefaultPlaybookName: "Claims Review",
            AvailablePlaybooks:
            [
                new AnalysisPlaybookInfo("playbook-abc", "Claims Review", null),
            ],
            InlineActions:
            [
                new InlineActionInfo(PlaybookCapabilities.Analyze, "Analyze", "chat", "Extract claims"),
                new InlineActionInfo(PlaybookCapabilities.SelectionRevise, "Revise", "diff", "Edit claims"),
            ],
            KnowledgeSources: [],
            AnalysisContext: new AnalysisContextInfo(
                AnalysisId: "analysis-round-trip",
                AnalysisType: "claims_review",
                MatterType: null,
                PracticeArea: "intellectual_property",
                SourceFileId: "file-xyz",
                SourceContainerId: null));

        // Act
        var json = JsonSerializer.Serialize(original, JsonOptions);
        var deserialized = JsonSerializer.Deserialize<AnalysisChatContextResponse>(json, JsonOptions);

        // Assert
        deserialized.Should().NotBeNull();
        deserialized!.DefaultPlaybookId.Should().Be(original.DefaultPlaybookId);
        deserialized.DefaultPlaybookName.Should().Be(original.DefaultPlaybookName);
        deserialized.AvailablePlaybooks.Should().HaveCount(1);
        deserialized.InlineActions.Should().HaveCount(2);
        deserialized.AnalysisContext.AnalysisId.Should().Be(original.AnalysisContext.AnalysisId);
        deserialized.AnalysisContext.PracticeArea.Should().Be("intellectual_property");
    }

    [Fact]
    public void InlineActionInfo_SelectionRevise_HasDiffActionType()
    {
        // Arrange & Act
        var action = new InlineActionInfo(
            PlaybookCapabilities.SelectionRevise,
            "Revise Selection",
            "diff",
            "Revise selected text and show diff");

        // Assert
        action.Id.Should().Be(PlaybookCapabilities.SelectionRevise);
        action.ActionType.Should().Be("diff");
        action.Label.Should().Be("Revise Selection");
    }

    [Fact]
    public void InlineActionInfo_ChatActions_HaveChatActionType()
    {
        // Arrange & Act
        var search = new InlineActionInfo(PlaybookCapabilities.Search, "Search", "chat");
        var analyze = new InlineActionInfo(PlaybookCapabilities.Analyze, "Analyze", "chat");

        // Assert
        search.ActionType.Should().Be("chat");
        analyze.ActionType.Should().Be("chat");
    }

    [Fact]
    public void AnalysisContextInfo_SupportsNullableFields()
    {
        // Arrange & Act — nullable fields are optional per spec
        var context = new AnalysisContextInfo(
            AnalysisId: "analysis-nullable",
            AnalysisType: null,
            MatterType: null,
            PracticeArea: null,
            SourceFileId: null,
            SourceContainerId: null);

        // Assert
        context.AnalysisId.Should().Be("analysis-nullable");
        context.AnalysisType.Should().BeNull();
        context.MatterType.Should().BeNull();
        context.PracticeArea.Should().BeNull();
        context.SourceFileId.Should().BeNull();
        context.SourceContainerId.Should().BeNull();
    }

    [Fact]
    public void AnalysisPlaybookInfo_NullDescription_IsValid()
    {
        // Arrange & Act
        var playbook = new AnalysisPlaybookInfo("playbook-001", "My Playbook", null);

        // Assert
        playbook.Id.Should().Be("playbook-001");
        playbook.Name.Should().Be("My Playbook");
        playbook.Description.Should().BeNull();
    }

    [Fact]
    public void AnalysisKnowledgeSourceInfo_NullLabel_IsValid()
    {
        // Arrange & Act
        var ks = new AnalysisKnowledgeSourceInfo("rag_index", "ks-001");

        // Assert
        ks.Type.Should().Be("rag_index");
        ks.Id.Should().Be("ks-001");
        ks.Label.Should().BeNull();
    }
}
