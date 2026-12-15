using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Models.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.Chat;
using Sprk.Bff.Api.Tests.Infrastructure.Cache;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Ai.Chat;

/// <summary>
/// Unit tests for <see cref="AnalysisChatContextResolver"/>.
///
/// Verifies:
/// - <see cref="AnalysisChatContextResolver.ResolveAsync"/> returns cached value on cache hit
///   (Dataverse resolver is NOT called).
/// - <see cref="AnalysisChatContextResolver.ResolveAsync"/> calls Dataverse resolution on cache miss
///   and caches the result with a 30-minute absolute TTL (ADR-009).
/// - Cache key format: <c>tenant:{tenantId}:analysis-chat-context:{analysisId}:{entityType|none}:v2</c>
///   (GitHub #4309: the cached command catalog depends on the host entity type).
/// - The resolver reads <c>sprk_analysis</c> with exactly <see cref="AnalysisChatContextResolver.AnalysisContextColumns"/>
///   and never reads the record a host context names (GitHub #4309).
/// - Capability 100000004 (selection_revise) → <see cref="InlineActionInfo"/> with actionType='diff'.
/// - All 7 capabilities in <see cref="AnalysisChatContextResolver.CapabilityToActionMap"/> map to
///   the correct <see cref="PlaybookCapabilities"/> string and actionType.
/// - <see cref="AnalysisChatContextResolver.BuildCacheKey"/> produces the expected format.
/// </summary>
public class AnalysisChatContextResolverTests
{
    private const string AnalysisId = "11111111-2222-3333-4444-555555555555";
    private const string TenantId = "tenant-test-001";
    // Post-#4309 cache key format: tenant:{tenantId}:analysis-chat-context:{analysisId}:{entityType|none}:v2
    private const string CacheKeyPrefix = "tenant:";
    private const string CacheResource = "analysis-chat-context";
    private static readonly string NoEntityCacheId = $"{AnalysisId}:none";

    private readonly Mock<IGenericEntityService> _entityServiceMock;
    private readonly InMemoryTenantCache _cache;
    private readonly Mock<ILogger<AnalysisChatContextResolver>> _loggerMock;
    private readonly AnalysisChatContextResolver _sut;

    public AnalysisChatContextResolverTests()
    {
        _entityServiceMock = new Mock<IGenericEntityService>();
        _cache = new InMemoryTenantCache();
        _loggerMock = new Mock<ILogger<AnalysisChatContextResolver>>();

        // Default entity service mock: return a minimal sprk_analysis record
        // with no playbook reference (falls back to all-capabilities stub behaviour)
        var analysisEntity = new Entity("sprk_analysis", Guid.Parse(AnalysisId));
        _entityServiceMock
            .Setup(e => e.RetrieveAsync(
                "sprk_analysis",
                Guid.Parse(AnalysisId),
                It.IsAny<string[]>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(analysisEntity);

        // Default: scope query returns empty collection
        _entityServiceMock
            .Setup(e => e.RetrieveMultipleAsync(
                It.IsAny<QueryExpression>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection());

        _sut = new AnalysisChatContextResolver(_entityServiceMock.Object, _cache, _loggerMock.Object);
    }

    // =========================================================================
    // Cache Key Tests
    // =========================================================================

    [Fact]
    public void BuildCacheKey_ReturnsExpectedFormat()
    {
        // Act
        var key = AnalysisChatContextResolver.BuildCacheKey(TenantId, AnalysisId);

        // Assert — FR-05 on-wire format; no host entity type → the fixed "none" token (#4309)
        key.Should().Be($"tenant:{TenantId}:{CacheResource}:{AnalysisId}:none:v2");
    }

    [Theory]
    [InlineData("sprk_matter", "matter")]
    [InlineData("matter", "matter")]
    [InlineData("MATTER", "matter")]
    [InlineData("sprk_project", "project")]
    [InlineData("sprk_servicerequest", "sprk_servicerequest")]
    [InlineData(null, "none")]
    [InlineData("", "none")]
    [InlineData("   ", "none")]
    public void BuildCacheKey_CarriesTheNormalizedEntityType(string? entityType, string expectedToken)
    {
        // Act
        var key = AnalysisChatContextResolver.BuildCacheKey(TenantId, AnalysisId, entityType);

        // Assert — #4309: the cached command catalog depends on the host entity type
        key.Should().Be($"tenant:{TenantId}:{CacheResource}:{AnalysisId}:{expectedToken}:v2");
    }

    [Fact]
    public void BuildCacheKey_DiffersByEntityType()
    {
        var none = AnalysisChatContextResolver.BuildCacheKey(TenantId, AnalysisId);
        var matter = AnalysisChatContextResolver.BuildCacheKey(TenantId, AnalysisId, "sprk_matter");
        var project = AnalysisChatContextResolver.BuildCacheKey(TenantId, AnalysisId, "sprk_project");

        new[] { none, matter, project }.Should().OnlyHaveUniqueItems(
            "a response resolved for one host entity type must never be served for another");
    }

    [Fact]
    public void CacheVersion_IsBumpedForTheEntityTypeKey()
    {
        // #4309: v1 entries were keyed by analysis id alone; v2 keys carry the entity type.
        AnalysisChatContextResolver.CacheVersion.Should().Be(2);
    }

    [Theory]
    [InlineData("analysis-001")]
    [InlineData("11111111-2222-3333-4444-555555555555")]
    [InlineData("my-custom-key")]
    public void BuildCacheKey_AlwaysStartsWithPrefix(string id)
    {
        // Act
        var key = AnalysisChatContextResolver.BuildCacheKey(TenantId, id);

        // Assert — FR-05 key: tenant:{tid}:{resource}:{id}:{entityType|none}:v2
        key.Should().StartWith(CacheKeyPrefix);
        key.Should().Contain(id);
        key.Should().EndWith(":v2");
    }

    [Fact]
    public void CacheKeyPrefix_IsExpectedConstant()
    {
        // Assert — post-FR-05 the legacy alias constant is "tenant:"; resource is split off.
        AnalysisChatContextResolver.CacheKeyPrefix.Should().Be("tenant:");
    }

    // =========================================================================
    // Cache Hit Tests (ADR-009 — Redis-first)
    // =========================================================================

    [Fact]
    public async Task ResolveAsync_ReturnsCachedValue_OnCacheHit()
    {
        // Arrange — seed the FR-05 in-memory tenant cache with a known response
        var cachedResponse = BuildStubResponse(AnalysisId);
        await _cache.SetAsync<AnalysisChatContextResponse>(
            TenantId, CacheResource, NoEntityCacheId, AnalysisChatContextResolver.CacheVersion, cachedResponse);

        // Act
        var result = await _sut.ResolveAsync(AnalysisId, TenantId);

        // Assert
        result.Should().NotBeNull();
        result!.AnalysisContext.AnalysisId.Should().Be(AnalysisId);
        result.DefaultPlaybookName.Should().Be(cachedResponse.DefaultPlaybookName);
    }

    [Fact]
    public async Task ResolveAsync_DoesNotCallDataverseFetch_OnCacheHit()
    {
        // Arrange — seed cache; Dataverse mock would have been invoked on miss
        var cachedResponse = BuildStubResponse(AnalysisId);
        await _cache.SetAsync<AnalysisChatContextResponse>(
            TenantId, CacheResource, NoEntityCacheId, AnalysisChatContextResolver.CacheVersion, cachedResponse);

        // Act
        await _sut.ResolveAsync(AnalysisId, TenantId);

        // Assert — Dataverse RetrieveAsync should NOT be invoked on a cache hit
        _entityServiceMock.Verify(
            e => e.RetrieveAsync(
                It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    // =========================================================================
    // Cache Miss Tests (ADR-009 — cold path populates cache)
    // =========================================================================


    [Fact]
    public async Task ResolveAsync_CachesResultAfterDataverseFetch_OnCacheMiss()
    {
        // Arrange — empty cache (miss)

        // Act
        var result = await _sut.ResolveAsync(AnalysisId, TenantId);

        // Assert — entry was written to the FR-05 cache slot
        var cached = await _cache.GetAsync<AnalysisChatContextResponse>(
            TenantId, CacheResource, NoEntityCacheId, AnalysisChatContextResolver.CacheVersion);
        cached.Should().NotBeNull("the resolver must write the resolved context back to the cache");
        cached!.AnalysisContext.AnalysisId.Should().Be(AnalysisId);
    }

    [Fact]
    public void ResolveAsync_CachesResult_With30MinuteAbsoluteTtl()
    {
        // Assert — production constant is exposed and equals 30 minutes (ADR-009 absolute TTL).
        // (The InMemoryTenantCache honours the TTL but does not expose it for inspection; the
        // production service passes ContextCacheTtl to SetAsync. We assert the constant.)
        AnalysisChatContextResolver.ContextCacheTtl.Should().Be(TimeSpan.FromMinutes(30));
    }

    [Fact]
    public async Task ResolveAsync_ReturnsNonNull_WhenDataverseStubSucceeds()
    {
        // Act
        var result = await _sut.ResolveAsync(AnalysisId, TenantId);

        // Assert — stub resolver returns a well-formed response
        result.Should().NotBeNull();
        result!.AnalysisContext.AnalysisId.Should().Be(AnalysisId);
    }

    [Fact]
    public async Task ResolveAsync_CachedResult_ContainsCorrectAnalysisId()
    {
        // Act
        await _sut.ResolveAsync(AnalysisId, TenantId);

        // Assert — cached entry round-trips the AnalysisId
        var cached = await _cache.GetAsync<AnalysisChatContextResponse>(
            TenantId, CacheResource, NoEntityCacheId, AnalysisChatContextResolver.CacheVersion);
        cached.Should().NotBeNull();
        cached!.AnalysisContext.AnalysisId.Should().Be(AnalysisId);
    }

    // =========================================================================
    // GitHub #4309 — what the resolver reads
    // =========================================================================

    [Fact]
    public async Task ResolveAsync_RetrievesSprkAnalysis_WithExactlyTheThreeLiveColumns()
    {
        // Act
        await _sut.ResolveAsync(AnalysisId, TenantId);

        // Assert — the client sends the sprk_analysis id; the columns exist on sprk_analysis (spaarkedev1, 2026-12-15)
        _entityServiceMock.Verify(
            e => e.RetrieveAsync(
                "sprk_analysis",
                Guid.Parse(AnalysisId),
                It.Is<string[]>(c => c.SequenceEqual(new[] { "sprk_playbook", "sprk_documentid", "sprk_containerid" })),
                It.IsAny<CancellationToken>()),
            Times.Once);
        _entityServiceMock.Verify(
            e => e.RetrieveAsync("sprk_analysisoutput", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task ResolveAsync_MapsThePlaybookDocumentAndContainer_FromTheAnalysisRow()
    {
        // Arrange
        var playbookId = Guid.NewGuid();
        var documentId = Guid.NewGuid();
        var analysis = new Entity("sprk_analysis", Guid.Parse(AnalysisId))
        {
            ["sprk_playbook"] = new EntityReference("sprk_analysisplaybook", playbookId),
            ["sprk_documentid"] = new EntityReference("sprk_document", documentId),
            ["sprk_containerid"] = "container-4309",
        };
        _entityServiceMock
            .Setup(e => e.RetrieveAsync("sprk_analysis", Guid.Parse(AnalysisId), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(analysis);
        _entityServiceMock
            .Setup(e => e.RetrieveAsync("sprk_analysisplaybook", playbookId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Entity("sprk_analysisplaybook", playbookId)
            {
                ["sprk_name"] = "Clause Review",
                ["sprk_playbookcapabilities"] = new OptionSetValueCollection(new List<OptionSetValue> { new(100000004) }),
            });

        // Act
        var result = await _sut.ResolveAsync(AnalysisId, TenantId);

        // Assert
        result.Should().NotBeNull();
        result!.DefaultPlaybookId.Should().Be(playbookId.ToString());
        result.DefaultPlaybookName.Should().Be("Clause Review");
        result.InlineActions.Should().ContainSingle(a => a.Id == PlaybookCapabilities.SelectionRevise);
        result.AnalysisContext.SourceFileId.Should().Be(documentId.ToString());
        result.AnalysisContext.SourceContainerId.Should().Be("container-4309");
        result.AnalysisContext.AnalysisType.Should().BeNull("sprk_analysis has no string analysis-type column");
    }

    [Theory]
    [InlineData("sprk_matter")]
    [InlineData("matter")]
    [InlineData("sprk_project")]
    [InlineData("sprk_invoice")]
    public async Task ResolveAsync_HostContextWithEntityId_RetrievesNoEntityRecord(string entityType)
    {
        // Arrange — a record the old Step 3 would have read app-only and returned
        var entityId = Guid.NewGuid();
        _entityServiceMock
            .Setup(e => e.RetrieveAsync(It.IsNotIn("sprk_analysis"), entityId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Entity(entityType, entityId) { ["sprk_mattertype"] = "secret-type", ["sprk_practicearea"] = "secret-area" });

        // Act
        var result = await _sut.ResolveAsync(AnalysisId, TenantId, new ChatHostContext(entityType, entityId.ToString()));

        // Assert — #4309: no record named by the host context is read; MatterType/PracticeArea stay null
        result.Should().NotBeNull();
        result!.AnalysisContext.MatterType.Should().BeNull();
        result.AnalysisContext.PracticeArea.Should().BeNull();
        _entityServiceMock.Verify(
            e => e.RetrieveAsync(It.IsAny<string>(), entityId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task ResolveAsync_CachesPerEntityType_AndDoesNotServeAnotherEntityTypesEntry()
    {
        // Act — resolve for a matter host, then for a project host
        await _sut.ResolveAsync(AnalysisId, TenantId, new ChatHostContext("sprk_matter", Guid.NewGuid().ToString()));
        await _sut.ResolveAsync(AnalysisId, TenantId, new ChatHostContext("sprk_project", Guid.NewGuid().ToString()));

        // Assert — two cache entries, and each host type went to Dataverse (no cross-type cache hit)
        (await _cache.GetAsync<AnalysisChatContextResponse>(TenantId, CacheResource, $"{AnalysisId}:matter",
            AnalysisChatContextResolver.CacheVersion)).Should().NotBeNull();
        (await _cache.GetAsync<AnalysisChatContextResponse>(TenantId, CacheResource, $"{AnalysisId}:project",
            AnalysisChatContextResolver.CacheVersion)).Should().NotBeNull();
        (await _cache.GetAsync<AnalysisChatContextResponse>(TenantId, CacheResource, NoEntityCacheId,
            AnalysisChatContextResolver.CacheVersion)).Should().BeNull();
        _entityServiceMock.Verify(
            e => e.RetrieveAsync("sprk_analysis", Guid.Parse(AnalysisId), It.IsAny<string[]>(), It.IsAny<CancellationToken>()),
            Times.Exactly(2));
    }

    // =========================================================================
    // CapabilityToActionMap Tests — mapping correctness
    // =========================================================================

    [Fact]
    public void CapabilityToActionMap_ContainsAllSevenCapabilities()
    {
        // Assert — 7 defined capabilities in the spec
        AnalysisChatContextResolver.CapabilityToActionMap.Should().HaveCount(7);
    }

    [Fact]
    public void CapabilityToActionMap_AllOptionSetValues_ArePresent()
    {
        // Assert — all known Dataverse option set integer values are mapped
        var keys = AnalysisChatContextResolver.CapabilityToActionMap.Keys;
        keys.Should().Contain(100000000, "search capability");
        keys.Should().Contain(100000001, "analyze capability");
        keys.Should().Contain(100000002, "write_back capability");
        keys.Should().Contain(100000003, "reanalyze capability");
        keys.Should().Contain(100000004, "selection_revise capability");
        keys.Should().Contain(100000005, "web_search capability");
        keys.Should().Contain(100000006, "summarize capability");
    }

    [Theory]
    [InlineData(100000000, PlaybookCapabilities.Search, "chat")]
    [InlineData(100000001, PlaybookCapabilities.Analyze, "chat")]
    [InlineData(100000002, PlaybookCapabilities.WriteBack, "chat")]
    [InlineData(100000003, PlaybookCapabilities.Reanalyze, "chat")]
    [InlineData(100000004, PlaybookCapabilities.SelectionRevise, "diff")]
    [InlineData(100000005, PlaybookCapabilities.WebSearch, "chat")]
    [InlineData(100000006, PlaybookCapabilities.Summarize, "chat")]
    public void CapabilityToActionMap_EachEntry_HasCorrectIdAndActionType(
        int optionSetValue,
        string expectedId,
        string expectedActionType)
    {
        // Act
        var action = AnalysisChatContextResolver.CapabilityToActionMap[optionSetValue];

        // Assert
        action.Id.Should().Be(expectedId,
            $"option set value {optionSetValue} should map to capability id '{expectedId}'");
        action.ActionType.Should().Be(expectedActionType,
            $"option set value {optionSetValue} should have actionType '{expectedActionType}'");
    }

    [Fact]
    public void CapabilityToActionMap_Capability100000004_IsSelectionRevise_WithDiffActionType()
    {
        // Arrange — selection_revise is the only diff-type capability (opens DiffReviewPanel)
        var action = AnalysisChatContextResolver.CapabilityToActionMap[100000004];

        // Assert
        action.Id.Should().Be(PlaybookCapabilities.SelectionRevise);
        action.ActionType.Should().Be("diff",
            "selection_revise triggers DiffReviewPanel, not a chat response");
        action.Label.Should().NotBeNullOrWhiteSpace();
        action.Description.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void CapabilityToActionMap_AllChatTypeCapabilities_HaveActionTypeChat()
    {
        // Arrange — all entries except 100000004 (selection_revise) should be 'chat'
        var chatTypeEntries = AnalysisChatContextResolver.CapabilityToActionMap
            .Where(kvp => kvp.Key != 100000004)
            .ToList();

        // Assert
        chatTypeEntries.Should().AllSatisfy(kvp =>
            kvp.Value.ActionType.Should().Be("chat",
                $"capability {kvp.Key} ({kvp.Value.Id}) should route through the chat pipeline"));
    }

    [Fact]
    public void CapabilityToActionMap_AllEntries_HaveNonEmptyLabelsAndDescriptions()
    {
        // Assert — every entry is renderable in the UI (non-empty label and description)
        AnalysisChatContextResolver.CapabilityToActionMap.Should().AllSatisfy(kvp =>
        {
            kvp.Value.Label.Should().NotBeNullOrWhiteSpace(
                $"capability {kvp.Key} ({kvp.Value.Id}) must have a label for UI rendering");
            kvp.Value.Description.Should().NotBeNullOrWhiteSpace(
                $"capability {kvp.Key} ({kvp.Value.Id}) must have a description for tooltip/help text");
        });
    }

    [Fact]
    public void CapabilityToActionMap_AllIds_MapToKnownPlaybookCapabilityConstants()
    {
        // Arrange — collect all known constants
        var knownIds = PlaybookCapabilities.All.ToHashSet();

        // Assert — every mapped ID is a known PlaybookCapabilities constant
        AnalysisChatContextResolver.CapabilityToActionMap.Should().AllSatisfy(kvp =>
            knownIds.Should().Contain(kvp.Value.Id,
                $"capability {kvp.Key} maps to id '{kvp.Value.Id}' which should be in PlaybookCapabilities.All"));
    }

    // =========================================================================
    // PatentClaims Playbook Scenario Tests
    // (spec FR-06: search + analyze + selection_revise capabilities)
    // =========================================================================

    [Fact]
    public void CapabilityToActionMap_PatentClaimsCapabilities_ProduceExpectedInlineActions()
    {
        // Arrange — patent-claims playbook capabilities: search(100000000), analyze(100000001), selection_revise(100000004)
        var patentClaimsCapabilityValues = new[] { 100000000, 100000001, 100000004 };

        // Act — simulate what the resolver does when building inline actions from option set values
        var inlineActions = patentClaimsCapabilityValues
            .Select(v => AnalysisChatContextResolver.CapabilityToActionMap[v])
            .ToList();

        // Assert
        inlineActions.Should().HaveCount(3);
        inlineActions.Should().Contain(a => a.Id == PlaybookCapabilities.Search,
            "search capability (100000000) → prior-art-search inline action");
        inlineActions.Should().Contain(a => a.Id == PlaybookCapabilities.Analyze,
            "analyze capability (100000001) → extract-claims inline action");
        inlineActions.Should().Contain(a => a.Id == PlaybookCapabilities.SelectionRevise,
            "selection_revise capability (100000004) → claims diff inline action");
    }

    [Fact]
    public void CapabilityToActionMap_PatentClaimsSelectionRevise_IsDiffType()
    {
        // Assert — selection_revise in patent-claims context opens DiffReviewPanel (spec FR-06)
        var action = AnalysisChatContextResolver.CapabilityToActionMap[100000004];
        action.ActionType.Should().Be("diff",
            "patent-claims claims editing requires DiffReviewPanel (actionType='diff')");
    }

    [Fact]
    public void CapabilityToActionMap_PatentClaimsSearch_IsChatType()
    {
        // Assert — prior-art-search streams a chat response (not a diff)
        var action = AnalysisChatContextResolver.CapabilityToActionMap[100000000];
        action.Id.Should().Be(PlaybookCapabilities.Search);
        action.ActionType.Should().Be("chat");
    }

    [Fact]
    public void CapabilityToActionMap_PatentClaimsAnalyze_IsChatType()
    {
        // Assert — extract-claims streams a chat response
        var action = AnalysisChatContextResolver.CapabilityToActionMap[100000001];
        action.Id.Should().Be(PlaybookCapabilities.Analyze);
        action.ActionType.Should().Be("chat");
    }

    // =========================================================================
    // ContextCacheTtl Tests
    // =========================================================================

    [Fact]
    public void ContextCacheTtl_Is30Minutes()
    {
        // Assert — documented in class XML doc and ADR-009
        AnalysisChatContextResolver.ContextCacheTtl.Should().Be(TimeSpan.FromMinutes(30));
    }

    // =========================================================================
    // Helper Setup Methods
    // =========================================================================

    // Cache miss/set helpers no longer needed: the real InMemoryTenantCache provides
    // empty-by-default behaviour for misses and accepts SetAsync for writes.

    /// <summary>
    /// Builds a stub <see cref="AnalysisChatContextResponse"/> for use in cache-hit scenarios.
    /// Mirrors what the resolver returns from its current stub Dataverse path.
    /// </summary>
    private static AnalysisChatContextResponse BuildStubResponse(string analysisId)
        => new(
            DefaultPlaybookId: string.Empty,
            DefaultPlaybookName: "Default Analysis Playbook",
            AvailablePlaybooks: [],
            InlineActions: AnalysisChatContextResolver.CapabilityToActionMap.Values.ToList(),
            KnowledgeSources: [],
            AnalysisContext: new AnalysisContextInfo(
                AnalysisId: analysisId,
                AnalysisType: null,
                MatterType: null,
                PracticeArea: null,
                SourceFileId: null,
                SourceContainerId: null));
}
