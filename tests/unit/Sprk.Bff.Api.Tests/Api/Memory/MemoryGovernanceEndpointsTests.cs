using Sprk.Bff.Api.Models.Memory;
using System.Security.Claims;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Sprk.Bff.Api.Api.Memory;
using Sprk.Bff.Api.Services.Ai.Audit;
using Sprk.Bff.Api.Services.Ai.Memory;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Tests.Integration.Seam.Ai.Memory;
using Xunit;

namespace Sprk.Bff.Api.Tests.Api.Memory;

/// <summary>
/// Handler tests for <see cref="MemoryGovernanceEndpoints"/> (task AIR2-052, FR-B-03). Exercises the
/// authorization + audit BEHAVIOR of the minimal governance surface against fake collaborators:
/// structural user-scope ownership, GDPR delete/erase with identifiers-only audit, and the INERT-field /
/// no-litigation-hold guarantees. (The record-memory read route was retired by uac-r2 task 166.)
/// </summary>
public class MemoryGovernanceEndpointsTests
{
    private const string CallerOid = "11111111-1111-1111-1111-111111111111";
    private const string TenantId = "tenant-1";
    private static readonly Guid SystemUserId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private const string SecretValue = "privileged settlement figure $1.2M";

    private static HttpContext Ctx(string? oid = CallerOid, string? tid = TenantId)
    {
        var claims = new List<Claim>();
        if (oid is not null) claims.Add(new Claim("oid", oid));
        if (tid is not null) claims.Add(new Claim("tid", tid));
        return new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "test")) };
    }

    private static MemoryItem UserItem(string key = "Drafting Style", string value = SecretValue,
        string? sensitivity = null, string? deletionPolicy = null) => new()
        {
            Version = MemoryItemContract.SchemaVersion,
            Scope = MemoryScope.User,
            UserId = SystemUserId.ToString(),
            Fact = new MemoryFact { Type = MemoryFactType.KeyFact, Key = key, Value = value, ConfirmedByUser = true },
            Source = MemoryOrigin.User,
            Sensitivity = sensitivity,
            DeletionPolicy = deletionPolicy,
        };

    // =====================================================================
    // User-initiated seed (FR-F3 / D-042-01) — source=user, keyed by the SERVER-RESOLVED
    // caller systemuserid, upsert-by-(factType,key), cross-user seeding impossible.
    // =====================================================================

    [Fact]
    public async Task SeedUserMemory_WritesUserScopeItem_KeyedByServerResolvedCallerSubject_SourceUser()
    {
        // Arrange — the caller's OWN subject is resolved server-side from the auth context.
        MemoryItem? captured = null;
        string? capturedTenant = null;
        var store = new Mock<IMemoryItemStore>();
        store.Setup(s => s.UpsertAsync(It.IsAny<MemoryItem>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback<MemoryItem, string, CancellationToken>((i, t, _) => { captured = i; capturedTenant = t; })
            .ReturnsAsync((MemoryItem i, string _, CancellationToken _) => i);
        var authorizer = new Mock<IMemoryAccessAuthorizer>();
        authorizer.Setup(a => a.ResolveCallerUserSubjectAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(SystemUserId);

        var request = new MemorySeedRequest("keyFact", "Assistant preferences", "Prefers concise, no legalese", null);

        // Act
        var result = await MemoryGovernanceEndpoints.SeedUserMemoryAsync(
            request, Ctx(), store.Object, authorizer.Object, SavedTexts.AllPass.Check, NullLogger<MemoryListResponse>.Instance, default);

        // Assert — persisted as a User-scope, source=user item keyed by the caller's own systemuserid.
        var ok = result.Should().BeOfType<Ok<MemoryItemDto>>().Subject;
        ok.Value!.Scope.Should().Be(MemoryScope.User);
        ok.Value.Source.Should().Be(MemoryOrigin.User);
        captured.Should().NotBeNull();
        captured!.Scope.Should().Be(MemoryScope.User);
        captured.UserId.Should().Be(SystemUserId.ToString());
        captured.Source.Should().Be(MemoryOrigin.User);
        captured.Fact.Source.Should().Be(MemoryOrigin.User);
        captured.Fact.ConfirmedByUser.Should().BeTrue();
        captured.Fact.Key.Should().Be("Assistant preferences");
        captured.Fact.Value.Should().Be("Prefers concise, no legalese");
        capturedTenant.Should().Be(TenantId);
    }

    [Fact]
    public async Task SeedUserMemory_IgnoresAnySubjectInBody_CannotSeedAnotherUsersMemory()
    {
        // Arrange — the resolver returns THIS caller's subject; the endpoint has no body field for a subject,
        // so no request can target another user's partition. We assert the store is keyed to the resolved
        // caller subject regardless of anything the caller could send.
        MemoryItem? captured = null;
        var store = new Mock<IMemoryItemStore>();
        store.Setup(s => s.UpsertAsync(It.IsAny<MemoryItem>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback<MemoryItem, string, CancellationToken>((i, _, _) => captured = i)
            .ReturnsAsync((MemoryItem i, string _, CancellationToken _) => i);
        var authorizer = new Mock<IMemoryAccessAuthorizer>();
        authorizer.Setup(a => a.ResolveCallerUserSubjectAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(SystemUserId);

        var request = new MemorySeedRequest("keyFact", "k", "v", null);

        // Act
        await MemoryGovernanceEndpoints.SeedUserMemoryAsync(
            request, Ctx(), store.Object, authorizer.Object, SavedTexts.AllPass.Check, NullLogger<MemoryListResponse>.Instance, default);

        // Assert — the persisted subject is the SERVER-RESOLVED caller systemuserid, full stop.
        captured!.UserId.Should().Be(SystemUserId.ToString());
        authorizer.Verify(a => a.ResolveCallerUserSubjectAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task SeedUserMemory_WhenCallerIsNotADataverseUser_Returns403_AndDoesNotWrite()
    {
        var store = new Mock<IMemoryItemStore>();
        var authorizer = new Mock<IMemoryAccessAuthorizer>();
        authorizer.Setup(a => a.ResolveCallerUserSubjectAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid?)null);

        var result = await MemoryGovernanceEndpoints.SeedUserMemoryAsync(
            new MemorySeedRequest("keyFact", "k", "v", null), Ctx(), store.Object, authorizer.Object, SavedTexts.AllPass.Check,
            NullLogger<MemoryListResponse>.Instance, default);

        result.Should().BeOfType<ProblemHttpResult>().Which.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
        store.Verify(s => s.UpsertAsync(It.IsAny<MemoryItem>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task SeedUserMemory_WhenValueMissing_Returns400_AndDoesNotWrite()
    {
        var store = new Mock<IMemoryItemStore>();
        var authorizer = new Mock<IMemoryAccessAuthorizer>();

        var result = await MemoryGovernanceEndpoints.SeedUserMemoryAsync(
            new MemorySeedRequest("keyFact", "Assistant preferences", "   ", null), Ctx(),
            store.Object, authorizer.Object, SavedTexts.AllPass.Check, NullLogger<MemoryListResponse>.Instance, default);

        result.Should().BeOfType<ProblemHttpResult>().Which.StatusCode.Should().Be(StatusCodes.Status400BadRequest);
        store.Verify(s => s.UpsertAsync(It.IsAny<MemoryItem>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData("refused", StatusCodes.Status422UnprocessableEntity)]
    [InlineData("not in full", StatusCodes.Status422UnprocessableEntity)]
    [InlineData("no answer", StatusCodes.Status503ServiceUnavailable)]
    public async Task SeedUserMemory_StoresNothing_WhenTheTextIsNotPassed(string answer, int status)
    {
        var store = new Mock<IMemoryItemStore>(MockBehavior.Strict);
        var authorizer = new Mock<IMemoryAccessAuthorizer>();
        authorizer.Setup(a => a.ResolveCallerUserSubjectAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(SystemUserId);

        var result = await MemoryGovernanceEndpoints.SeedUserMemoryAsync(
            new MemorySeedRequest("keyFact", "Assistant preferences", "Prefers bullet points", null), Ctx(), store.Object,
            authorizer.Object, SavedTexts.Answering(answer).Check, NullLogger<MemoryListResponse>.Instance, default);

        result.Should().BeOfType<ProblemHttpResult>().Which.StatusCode.Should().Be(status);
    }

    [Fact]
    public async Task SeedUserMemory_ReSeedSameKey_UpsertsSameSubject_ReportsSupersession()
    {
        // Arrange — the store reports supersession (UpdatedAt set) on a repeated (Type,Key) capture.
        var store = new Mock<IMemoryItemStore>();
        store.Setup(s => s.UpsertAsync(It.IsAny<MemoryItem>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((MemoryItem i, string _, CancellationToken _) => i with { UpdatedAt = DateTimeOffset.UtcNow });
        var authorizer = new Mock<IMemoryAccessAuthorizer>();
        authorizer.Setup(a => a.ResolveCallerUserSubjectAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(SystemUserId);

        var request = new MemorySeedRequest("keyFact", "Assistant preferences", "Prefers bullet points", null);

        // Act
        var result = await MemoryGovernanceEndpoints.SeedUserMemoryAsync(
            request, Ctx(), store.Object, authorizer.Object, SavedTexts.AllPass.Check, NullLogger<MemoryListResponse>.Instance, default);

        // Assert — the write is a single upsert (the store keys by (scope,Type,Key) so it supersedes, not dupes).
        var ok = result.Should().BeOfType<Ok<MemoryItemDto>>().Subject;
        ok.Value!.UpdatedAt.Should().NotBeNull();
        store.Verify(s => s.UpsertAsync(
            It.Is<MemoryItem>(i => i.UserId == SystemUserId.ToString() && i.Fact.Key == "Assistant preferences"),
            TenantId, It.IsAny<CancellationToken>()), Times.Once);
    }

    // The record-memory read (GET /api/memory/records/{entityLogicalName}/{id:guid}) and its three handler
    // tests were DELETED 2026-10-03 by unified-access-control-r2 task 166: the route had no caller and its
    // only check was an entity-type privilege that ignored the record id (finding S-42). Its ABSENCE is
    // asserted through the real mapper by tests/integration/regression/RouteAuthorization/
    // DeadRouteRetirementTests.cs.

    // =====================================================================
    // User review + delete + erase (GDPR, structural ownership, audit)
    // =====================================================================

    [Fact]
    public async Task ListUserMemory_ReturnsCallersMemory_IncludingInertGovernanceFields()
    {
        // Arrange — a confidential, "locked" item is still returned (sensitivity/deletionPolicy INERT)
        var store = new Mock<IMemoryItemStore>();
        store.Setup(s => s.GetForUserAsync(SystemUserId.ToString(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { UserItem(sensitivity: "confidential", deletionPolicy: "locked") });
        var authorizer = new Mock<IMemoryAccessAuthorizer>();
        authorizer.Setup(a => a.ResolveCallerUserSubjectAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(SystemUserId);

        // Act
        var result = await MemoryGovernanceEndpoints.ListUserMemoryAsync(
            Ctx(), store.Object, authorizer.Object, NullLogger<MemoryListResponse>.Instance, default);

        // Assert — the user sees their own memory; the INERT field is surfaced, not used to filter/deny
        var ok = result.Should().BeOfType<Ok<MemoryListResponse>>().Subject;
        ok.Value!.Count.Should().Be(1);
        ok.Value.Items[0].Sensitivity.Should().Be("confidential");
        ok.Value.Items[0].Value.Should().Be(SecretValue);
    }

    [Fact]
    public async Task ListUserMemory_WhenCallerIsNotADataverseUser_Returns403()
    {
        var authorizer = new Mock<IMemoryAccessAuthorizer>();
        authorizer.Setup(a => a.ResolveCallerUserSubjectAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid?)null);

        var result = await MemoryGovernanceEndpoints.ListUserMemoryAsync(
            Ctx(), Mock.Of<IMemoryItemStore>(), authorizer.Object, NullLogger<MemoryListResponse>.Instance, default);

        result.Should().BeOfType<ProblemHttpResult>().Which.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
    }

    [Fact]
    public async Task DeleteUserMemoryItem_DeletesFromCallerPartition_AndEmitsIdentifiersOnlyAudit()
    {
        // Arrange
        const string itemId = "mem_user_3_abc123";
        var store = new Mock<IMemoryItemStore>();
        var authorizer = new Mock<IMemoryAccessAuthorizer>();
        authorizer.Setup(a => a.ResolveCallerUserSubjectAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(SystemUserId);

        var audit = new Mock<IAuditLogService>();
        AuditEntry? captured = null;
        audit.Setup(a => a.LogInteractionAsync(It.IsAny<AuditEntry>(), It.IsAny<CancellationToken>()))
            .Callback<AuditEntry, CancellationToken>((e, _) => captured = e)
            .Returns(ValueTask.CompletedTask);

        // Act
        var result = await MemoryGovernanceEndpoints.DeleteUserMemoryItemAsync(
            itemId, Ctx(), store.Object, authorizer.Object, audit.Object, NullLogger<MemoryListResponse>.Instance, default);

        // Assert — deleted from the CALLER's own subject partition (structural ownership), audited by id only
        result.Should().BeOfType<NoContent>();
        store.Verify(s => s.DeleteItemAsync(SystemUserId.ToString(), itemId, It.IsAny<CancellationToken>()), Times.Once);
        captured.Should().NotBeNull();
        captured!.Action.Should().Be(MemoryAuditEvents.ActionDelete);
        captured.UserId.Should().Be(CallerOid);
        captured.DocumentsAccessed.Should().ContainSingle().Which.Should().Be(itemId);
        JsonSerializer.Serialize(captured).Should().NotContain(SecretValue);
    }

    [Fact]
    public async Task DeleteUserMemoryItem_ProceedsRegardlessOfDeletionPolicy_NoLitigationHold()
    {
        // The delete path never reads the item, so no deletionPolicy / litigation-hold can block it
        // (both DEFERRED / INERT per operator ruling 2026-07-09 + 2026-07-08). Erasability is absolute.
        var store = new Mock<IMemoryItemStore>();
        var authorizer = new Mock<IMemoryAccessAuthorizer>();
        authorizer.Setup(a => a.ResolveCallerUserSubjectAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(SystemUserId);

        var result = await MemoryGovernanceEndpoints.DeleteUserMemoryItemAsync(
            "mem_user_3_locked", Ctx(), store.Object, authorizer.Object, Mock.Of<IAuditLogService>(),
            NullLogger<MemoryListResponse>.Instance, default);

        result.Should().BeOfType<NoContent>();
        store.Verify(s => s.DeleteItemAsync(SystemUserId.ToString(), "mem_user_3_locked", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task EraseUserMemory_ErasesEntireSubject_AndAuditsCount()
    {
        // Arrange — two items exist; erase-all is the GDPR Art. 17 path
        var pins = new Mock<IPinnedContextRepository>();
        pins.Setup(p => p.GetByUserAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync([]);
        var store = new Mock<IMemoryItemStore>();
        store.Setup(s => s.GetForUserAsync(SystemUserId.ToString(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { UserItem(key: "A"), UserItem(key: "B") });
        var authorizer = new Mock<IMemoryAccessAuthorizer>();
        authorizer.Setup(a => a.ResolveCallerUserSubjectAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(SystemUserId);

        var audit = new Mock<IAuditLogService>();
        AuditEntry? captured = null;
        audit.Setup(a => a.LogInteractionAsync(It.IsAny<AuditEntry>(), It.IsAny<CancellationToken>()))
            .Callback<AuditEntry, CancellationToken>((e, _) => captured = e)
            .Returns(ValueTask.CompletedTask);

        // Act
        var result = await MemoryGovernanceEndpoints.EraseUserMemoryAsync(
            Ctx(), store.Object, pins.Object, authorizer.Object, audit.Object, NullLogger<MemoryListResponse>.Instance, default);

        // Assert
        result.Should().BeOfType<NoContent>();
        store.Verify(s => s.EraseSubjectAsync(SystemUserId.ToString(), It.IsAny<CancellationToken>()), Times.Once);
        captured.Should().NotBeNull();
        captured!.Action.Should().Be(MemoryAuditEvents.ActionErase);
        captured.DocumentsAccessed.Should().HaveCount(2);
        JsonSerializer.Serialize(captured).Should().NotContain(SecretValue);
    }

    [Fact]
    public async Task EraseUserMemory_ThatFailsHalfway_AuditsThePinsThatAreGone()
    {
        PinnedContextItem Pin(string id) => new()
        {
            Id = PinnedContextRepository.BuildDocumentId("t", id),
            DocumentType = PinnedContextRepository.DocumentTypeValue,
            TenantId = "t",
            UserId = "u",
            PinType = PinType.UserPreference,
            Title = "T",
            Content = SecretValue,
            CreatedBy = "u",
            CreatedAt = DateTimeOffset.UnixEpoch,
            UpdatedAt = DateTimeOffset.UnixEpoch,
        };
        var (gone, left) = (Pin("p1"), Pin("p2"));
        var pins = new Mock<IPinnedContextRepository>();
        pins.Setup(p => p.GetByUserAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync([gone, left]);
        pins.Setup(p => p.DeleteAsync(It.IsAny<string>(), "p2", It.IsAny<CancellationToken>())).ThrowsAsync(new HttpRequestException("no answer"));
        var store = new Mock<IMemoryItemStore>();
        store.Setup(s => s.GetForUserAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(new[] { UserItem(key: "A") });
        var authorizer = new Mock<IMemoryAccessAuthorizer>();
        authorizer.Setup(a => a.ResolveCallerUserSubjectAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<CancellationToken>())).ReturnsAsync(SystemUserId);
        var audit = new Mock<IAuditLogService>();

        var erase = () => MemoryGovernanceEndpoints.EraseUserMemoryAsync(
            Ctx(), store.Object, pins.Object, authorizer.Object, audit.Object, NullLogger<MemoryListResponse>.Instance, default);

        await erase.Should().ThrowAsync<HttpRequestException>();
        store.Verify(s => s.EraseSubjectAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        audit.Verify(a => a.LogInteractionAsync(
            It.Is<AuditEntry>(e => e.DocumentsAccessed!.Single() == gone.Id), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task EraseUserMemory_ThatFailsBetweenTheItems_AuditsTheItemsThatAreGone()
    {
        var (gone, left) = (UserItem(key: "A") with { Id = "item-a" }, UserItem(key: "B") with { Id = "item-b" });
        var pins = new Mock<IPinnedContextRepository>();
        pins.Setup(p => p.GetByUserAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync([]);
        var store = new Mock<IMemoryItemStore>();
        store.Setup(s => s.GetForUserAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(new[] { gone, left });
        store.Setup(s => s.DeleteItemAsync(It.IsAny<string>(), left.Id, It.IsAny<CancellationToken>())).ThrowsAsync(new HttpRequestException("no answer"));
        var authorizer = new Mock<IMemoryAccessAuthorizer>();
        authorizer.Setup(a => a.ResolveCallerUserSubjectAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<CancellationToken>())).ReturnsAsync(SystemUserId);
        var audit = new Mock<IAuditLogService>();

        var erase = () => MemoryGovernanceEndpoints.EraseUserMemoryAsync(
            Ctx(), store.Object, pins.Object, authorizer.Object, audit.Object, NullLogger<MemoryListResponse>.Instance, default);

        await erase.Should().ThrowAsync<HttpRequestException>();
        audit.Verify(a => a.LogInteractionAsync(
            It.Is<AuditEntry>(e => e.DocumentsAccessed.Single() == gone.Id), It.IsAny<CancellationToken>()), Times.Once);
    }
}
