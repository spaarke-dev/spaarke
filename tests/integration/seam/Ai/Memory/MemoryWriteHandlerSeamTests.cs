using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Spaarke.Core.Auth;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Models.Ai.Chat;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Handlers;
using Sprk.Bff.Api.Services.Ai.Memory;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Identity;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.Seam.Ai.Memory;

/// <summary>
/// Vertical-slice seam for AIR2-057 (FR-B-08): the AI-initiated <c>memory.write</c> handler →
/// generalized <see cref="IMemoryItemStore"/> → read-back. Exercises the handler over the REAL
/// store semantics (via <see cref="FakeMemoryItemStore"/>, which reuses the production
/// <see cref="MemoryItemStore.BuildItemId"/> supersession keying) — so provenance recording,
/// upsert-by-(Type,Key) supersession, scope isolation, and the deferred-governance posture are
/// asserted on the actual capture path, not a mock.
/// </summary>
public class MemoryWriteHandlerSeamTests
{
    private const string Tenant = "tenant-memory-057";
    private const string UserId = "9b0e6a1e-0000-4000-8000-000000000001"; // the Entra object id of the caller
    private const string SystemUserId = "5d2c7f10-0000-4000-8000-000000000001";

    // =====================================================================================
    // Provenance envelope recorded at capture time + surfaced on read (criteria 5 + 6)
    // =====================================================================================
    [Fact]
    public async Task RecordScopeCapture_RecordsAiDerivedProvenanceEnvelope_AndSurfacesItOnRead()
    {
        var store = new FakeMemoryItemStore();
        var matterId = Guid.NewGuid();
        var (handler, tool) = Build(store, Matter(matterId));
        var sessionId = Guid.NewGuid();
        var ctx = RecordContext(sessionId,
            Args("record", "keyFact", "Governing law", "New York"));

        var result = await handler.ExecuteChatAsync(ctx, tool, CancellationToken.None);

        result.Success.Should().BeTrue();

        var stored = await store.GetForRecordAsync("matter", matterId.ToString());
        var item = stored.Should().ContainSingle().Subject;

        // Provenance envelope (METADATA, not a gate) recorded at capture time:
        item.Source.Should().Be(MemoryOrigin.AiDerived, "memory.write is AI-initiated capture");
        item.BindingId.Should().Be(MemoryWriteHandler.LoopBindingId, "the reserved loop binding is the 'which action' provenance");
        item.SessionId.Should().Be(sessionId.ToString(), "the originating session is recorded");
        item.Fact.Source.Should().Be(MemoryOrigin.AiDerived);

        // And it is SURFACED on read so the FR-B-03 review/delete surface can act on it.
        item.Fact.Key.Should().Be("Governing law");
        item.Fact.Value.Should().Be("New York");
        item.Scope.Should().Be(MemoryScope.Record);
        item.SubjectType.Should().Be("matter");
        item.SubjectId.Should().Be(matterId.ToString());
    }

    // =====================================================================================
    // Upsert-by-(Type,Key) supersession — a repeated capture UPDATES, never duplicates (criterion 4)
    // =====================================================================================
    [Fact]
    public async Task RepeatedCaptureSameFactTypeAndKey_SupersedesTheFact_NoDuplicateAccumulation()
    {
        var store = new FakeMemoryItemStore(TimeProvider.System);
        var matterId = Guid.NewGuid();
        var (handler, tool) = Build(store, Matter(matterId));

        var first = await handler.ExecuteChatAsync(
            RecordContext(Guid.NewGuid(), Args("record", "keyFact", "Governing law", "New York")),
            tool, CancellationToken.None);
        first.Success.Should().BeTrue();

        var second = await handler.ExecuteChatAsync(
            RecordContext(Guid.NewGuid(), Args("record", "keyFact", "Governing law", "California")),
            tool, CancellationToken.None);
        second.Success.Should().BeTrue();

        var stored = await store.GetForRecordAsync("matter", matterId.ToString());
        var item = stored.Should().ContainSingle(
            "a repeated capture for the same (factType, key) SUPERSEDES the prior fact rather than accumulating duplicates").Subject;
        item.Fact.Value.Should().Be("California", "the superseding capture replaces the value");
        item.UpdatedAt.Should().NotBeNull("supersession stamps the update instant");

        var payload = second.GetData<MemoryWriteHandler.MemoryWritePayload>();
        payload!.Superseded.Should().BeTrue("the result reports the write UPDATED an existing fact");
    }

    // =====================================================================================
    // Scope isolation: user scope needs an authenticated user; record ≠ user partition (criterion 4/6)
    // =====================================================================================
    [Fact]
    public async Task UserScopeCapture_WithAuthenticatedUser_PersistsUnderUser_NotVisibleToRecordReads()
    {
        var store = new FakeMemoryItemStore();
        var (handler, tool) = Build(store);

        var ok = await handler.ExecuteChatAsync(
            UserContext(Guid.NewGuid(), UserId, Args("user", "keyFact", "Preferred citation style", "Bluebook")),
            tool, CancellationToken.None);
        ok.Success.Should().BeTrue();

        (await store.GetForUserAsync(SystemUserId)).Should().ContainSingle().Which.Fact.Value.Should().Be("Bluebook");
        (await store.GetForUserAsync(UserId)).Should().BeEmpty("nothing reads a person's facts by the object id");
        // Scope isolation: the user-scope fact never leaks into a record read.
        (await store.GetForRecordAsync("matter", SystemUserId)).Should().BeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UserScopeCapture_StoresNothing_WhenTheCallerIsNotResolved(bool noAnswer)
    {
        var store = new FakeMemoryItemStore();
        var identities = new Mock<ISystemUserIdentityResolver>();
        if (noAnswer)
        {
            identities.Setup(i => i.ResolveSystemUserIdAsync(UserId, It.IsAny<CancellationToken>()))
                .ThrowsAsync(new HttpRequestException("no answer"));
        }

        var (handler, tool) = Build(store, identities: identities.Object);

        var result = await handler.ExecuteChatAsync(
            UserContext(Guid.NewGuid(), UserId, Args("user", "keyFact", "Preferred citation style", "Bluebook")),
            tool, CancellationToken.None);

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Be(MemoryWriteHandler.UserNotResolvedDetail);
        store.All.Should().BeEmpty();
    }

    [Fact]
    public async Task UserScopeCapture_WithoutAuthenticatedUser_ReturnsHonestError_NothingStored()
    {
        var store = new FakeMemoryItemStore();
        var (handler, tool) = Build(store);

        var result = await handler.ExecuteChatAsync(
            UserContext(Guid.NewGuid(), userId: null, Args("user", "keyFact", "X", "Y")),
            tool, CancellationToken.None);

        result.Success.Should().BeFalse("user memory requires an authenticated user — never an LLM-supplied identity");
        result.ErrorMessage.Should().Contain("Authenticate");
        store.All.Should().BeEmpty("no user id ⇒ nothing captured");
    }

    [Fact]
    public async Task RecordScopeCapture_WithNoRecordInContextAndNoSubjectArgs_ReturnsHonestError_NothingStored()
    {
        var store = new FakeMemoryItemStore();
        var (handler, tool) = Build(store);

        // Record scope, but no MatterId in context and no subjectType/subjectId args.
        var ctx = new ChatInvocationContext
        {
            ChatSessionId = Guid.NewGuid(),
            TenantId = Tenant,
            ToolArgumentsJson = Args("record", "keyFact", "Plaintiff", "Acme"),
        };

        var result = await handler.ExecuteChatAsync(ctx, tool, CancellationToken.None);

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Be(MemoryWriteHandler.NoRecordDetail);
        store.All.Should().BeEmpty();
    }

    // =====================================================================================
    // Deferred governance: provenance NEVER blocks the write (criterion 7 boundary)
    // =====================================================================================
    [Fact]
    public async Task Capture_IsNotBlockedByProvenance_TrustLevelCarriedButInert()
    {
        var store = new FakeMemoryItemStore();
        var matterId = Guid.NewGuid();
        var (handler, tool) = Build(store, Matter(matterId));

        var result = await handler.ExecuteChatAsync(
            RecordContext(Guid.NewGuid(), Args("record", "party", "Opposing counsel", "Dewey Cheatem")),
            tool, CancellationToken.None);

        result.Success.Should().BeTrue("provenance is METADATA, not a gate — the write always proceeds (FR-B-08)");
        var item = (await store.GetForRecordAsync("matter", matterId.ToString())).Single();
        item.TrustLevel.Should().BeNull("trustLevel is carried, not acted on — enforcement is DEFERRED to the governance project");
    }

    // =====================================================================================
    // FR-B-01 passthrough: the store rejects a record fact that mirrors a live Dataverse field
    // =====================================================================================
    [Fact]
    public async Task RecordScopeCapture_WithDataverseFieldMirrorKey_RelaysHonestRejection_NothingStored()
    {
        var store = new FakeMemoryItemStore();
        var (handler, tool) = Build(store, Matter(Guid.NewGuid()));

        var result = await handler.ExecuteChatAsync(
            RecordContext(Guid.NewGuid(), Args("record", "keyFact", "sprk_matternumber", "M-1001")),
            tool, CancellationToken.None);

        result.Success.Should().BeFalse("record memory holds derived knowledge, not a raw Dataverse-field mirror (FR-B-01)");
        result.ErrorCode.Should().Be(ToolErrorCodes.ValidationFailed);
        store.All.Should().BeEmpty();
    }

    // =====================================================================================
    // Who may store a fact on a record, and on which: the record of the stored chat, with the person's AppendTo on it
    // =====================================================================================
    public static TheoryData<AccessRights?, string> NotEnough => new()
    {
        { AccessRights.Read, MemoryWriteHandler.RecordNotAllowedDetail },
        { AccessRights.None, MemoryWriteHandler.RecordNotAllowedDetail },
        { null, MemoryWriteHandler.RecordNotAnsweredDetail },
    };

    [Theory]
    [MemberData(nameof(NotEnough))]
    public async Task RecordScopeCapture_StoresNothing_WithoutTheRightOnTheRecord(AccessRights? rights, string detail)
    {
        var store = new FakeMemoryItemStore();
        var texts = SavedTexts.AllPass;
        var (handler, tool) = Build(store, Matter(Guid.NewGuid()), new FixedRights(rights), texts);

        var result = await handler.ExecuteChatAsync(
            RecordContext(Guid.NewGuid(), Args("record", "keyFact", "Governing law", "New York")), tool, CancellationToken.None);

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Be(detail);
        store.All.Should().BeEmpty();
        texts.Checked.Should().BeEmpty("the right is asked before the text is checked");
    }

    [Fact]
    public async Task RecordScopeCapture_SaysToTryAgain_WhenTheChatCannotBeRead()
    {
        var store = new FakeMemoryItemStore();
        var (handler, tool) = Build(store, sessionCannotBeRead: true);

        var result = await handler.ExecuteChatAsync(
            RecordContext(Guid.NewGuid(), Args("record", "keyFact", "Governing law", "New York")), tool, CancellationToken.None);

        result.ErrorMessage.Should().Be(MemoryWriteHandler.RecordNotAnsweredDetail);
        store.All.Should().BeEmpty();
    }

    [Theory]
    [InlineData("matter:22222222-2222-2222-2222-222222222222", true)]
    [InlineData("matter:33333333-3333-3333-3333-333333333333", false)]
    [InlineData("", false)] // the chat was about no record when the call was proposed
    [InlineData(null, true)] // not a confirmed call
    public async Task RecordScopeCapture_ConfirmedLater_StoresOnlyWhenTheChatIsStillAboutTheSameRecord(string? confirmedFor, bool isStored)
    {
        var store = new FakeMemoryItemStore();
        var (handler, tool) = Build(store, Matter(Guid.Parse("22222222-2222-2222-2222-222222222222")));

        var result = await handler.ExecuteChatAsync(
            RecordContext(Guid.NewGuid(), Args("record", "keyFact", "Governing law", "New York")) with { ConfirmedForRecord = confirmedFor },
            tool, CancellationToken.None);

        result.Success.Should().Be(isStored);
        store.All.Should().HaveCount(isStored ? 1 : 0);
        if (!isStored)
        {
            result.ErrorMessage.Should().Be(MemoryWriteHandler.RecordChangedDetail);
        }
    }

    [Fact]
    public async Task RecordScopeCapture_AsksAsThePersonOnTheRecordOfTheChat()
    {
        var project = Guid.NewGuid();
        var rights = new FixedRights(AccessRights.AppendTo);
        var store = new FakeMemoryItemStore();
        var (handler, tool) = Build(store, new ChatHostContext("sprk_project", project.ToString()), rights);

        var result = await handler.ExecuteChatAsync(
            RecordContext(Guid.NewGuid(), Args("record", "keyFact", "Stage", "Two")), tool, CancellationToken.None);

        result.Success.Should().BeTrue();
        rights.Asked.Should().Equal(("person", "sprk_projects", project));
        (await store.GetForRecordAsync(new ChatHostContext("sprk_project", project.ToString()).EntityType, project.ToString()))
            .Should().ContainSingle("the reader looks for it under the type of the chat");
    }

    [Fact]
    public async Task RecordScopeCapture_DoesNotReplaceAFact_WithoutTheRight()
    {
        var matterId = Guid.NewGuid();
        var rights = new FixedRights(AccessRights.AppendTo);
        var store = new FakeMemoryItemStore();
        var (handler, tool) = Build(store, Matter(matterId), rights);
        await handler.ExecuteChatAsync(
            RecordContext(Guid.NewGuid(), Args("record", "keyFact", "Governing law", "New York")), tool, CancellationToken.None);

        rights.Rights = AccessRights.Read;
        var second = await handler.ExecuteChatAsync(
            RecordContext(Guid.NewGuid(), Args("record", "keyFact", "Governing law", "California")), tool, CancellationToken.None);

        second.Success.Should().BeFalse();
        rights.Asked.Should().HaveCount(2, "the right is asked on every write");
        (await store.GetForRecordAsync("matter", matterId.ToString())).Should().ContainSingle().Which.Fact.Value.Should().Be("New York");
    }

    [Theory]
    [InlineData("matter", "11111111-1111-1111-1111-111111111111")]
    [InlineData("project", "22222222-2222-2222-2222-222222222222")]
    [InlineData("contact", "22222222-2222-2222-2222-222222222222")]
    [InlineData("project", null)]
    [InlineData(null, "11111111-1111-1111-1111-111111111111")]
    [InlineData(null, "no id")]
    public async Task RecordScopeCapture_StoresNothing_WhenTheArgumentsNameAnotherRecord(string? type, string? id)
    {
        var rights = new FixedRights(AccessRights.AppendTo);
        var store = new FakeMemoryItemStore();
        var (handler, tool) = Build(store, Matter(Guid.Parse("22222222-2222-2222-2222-222222222222")), rights);

        var result = await handler.ExecuteChatAsync(RecordContext(Guid.NewGuid(), ArgsNaming(type, id)), tool, CancellationToken.None);

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Be(MemoryWriteHandler.OtherRecordDetail);
        store.All.Should().BeEmpty();
        rights.Asked.Should().BeEmpty();
    }

    [Theory]
    [InlineData("matter", "{22222222-2222-2222-2222-22222222222A}")]
    [InlineData("sprk_matter", null)]
    public async Task RecordScopeCapture_Stores_WhenTheArgumentsNameTheRecordOfTheChat(string? type, string? id)
    {
        var store = new FakeMemoryItemStore();
        var (handler, tool) = Build(store, Matter(Guid.Parse("22222222-2222-2222-2222-22222222222a")));

        var result = await handler.ExecuteChatAsync(RecordContext(Guid.NewGuid(), ArgsNaming(type, id)), tool, CancellationToken.None);

        result.Success.Should().BeTrue();
        store.All.Should().ContainSingle();
    }

    [Theory]
    [InlineData("contact", "22222222-2222-2222-2222-222222222222")]
    [InlineData("sprk_analysisoutput", "22222222-2222-2222-2222-222222222222")]
    [InlineData("matter", "no id")]
    [InlineData("matter", "00000000-0000-0000-0000-000000000000")]
    public async Task RecordScopeCapture_StoresNothing_WhenTheChatIsNotAboutARecordThatKeepsFacts(string type, string id)
    {
        var store = new FakeMemoryItemStore();
        var (handler, tool) = Build(store, new ChatHostContext(type, id));

        var result = await handler.ExecuteChatAsync(
            RecordContext(Guid.NewGuid(), Args("record", "keyFact", "Governing law", "New York")), tool, CancellationToken.None);

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Be(MemoryWriteHandler.NoRecordDetail);
        store.All.Should().BeEmpty("it is not stored under the person instead");
    }

    [Theory]
    [InlineData("record", "refused", SavedTextCheck.RefusedDetail)]
    [InlineData("record", "not in full", SavedTextCheck.NotInFullDetail)]
    [InlineData("record", "no answer", SavedTextCheck.NoAnswerDetail)]
    [InlineData("user", "refused", SavedTextCheck.RefusedDetail)]
    [InlineData("user", "not in full", SavedTextCheck.NotInFullDetail)]
    [InlineData("user", "no answer", SavedTextCheck.NoAnswerDetail)]
    public async Task Capture_StoresNothing_WhenTheTextIsNotPassed(string scope, string answer, string detail)
    {
        var store = new FakeMemoryItemStore();
        var texts = SavedTexts.Answering(answer);
        var (handler, tool) = Build(store, Matter(Guid.NewGuid()), texts: texts);

        var result = await handler.ExecuteChatAsync(
            RecordContext(Guid.NewGuid(), Args(scope, "keyFact", "Governing law", "New York")), tool, CancellationToken.None);

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Be(detail);
        store.All.Should().BeEmpty();
        texts.Checked.Should().ContainSingle().Which.Should().ContainAll("Governing law", "New York");
    }

    // ── Helpers ──────────────────────────────────────────────────────────────────────

    private static ChatHostContext Matter(Guid id) => new("matter", id.ToString());

    private static (MemoryWriteHandler handler, AnalysisTool tool) Build(
        IMemoryItemStore store, ChatHostContext? host = null, FixedRights? rights = null, SavedTexts? texts = null,
        bool sessionCannotBeRead = false, ISystemUserIdentityResolver? identities = null)
    {
        var handler = new MemoryWriteHandler(
            store, new HostedSessions(host, sessionCannotBeRead), rights ?? new FixedRights(AccessRights.Read | AccessRights.AppendTo),
            FixedRights.Request(), identities ?? FixedRights.Person(UserId, SystemUserId), (texts ?? SavedTexts.AllPass).Check, TimeProvider.System, NullLogger<MemoryWriteHandler>.Instance);
        var tool = new AnalysisTool
        {
            Id = Guid.NewGuid(),
            Name = "SYS-Memory Write",
            Description = "test memory.write row",
            Type = ToolType.Custom,
            HandlerClass = nameof(MemoryWriteHandler),
            AvailableInContexts = ToolAvailabilityContext.Chat,
            JsonSchema = """{"type":"object","properties":{"scope":{"type":"string"}}}""",
            SideEffectClass = ToolSideEffectClass.Write,
        };
        return (handler, tool);
    }

    // Without a record, like the context of a call that was confirmed later: the record comes from the stored chat.
    private static ChatInvocationContext RecordContext(Guid sessionId, string argsJson) => new()
    {
        ChatSessionId = sessionId,
        TenantId = Tenant,
        UserId = UserId,
        ToolArgumentsJson = argsJson,
    };

    private static ChatInvocationContext UserContext(Guid sessionId, string? userId, string argsJson) => new()
    {
        ChatSessionId = sessionId,
        TenantId = Tenant,
        UserId = userId,
        ToolArgumentsJson = argsJson,
    };

    private static string ArgsNaming(string? subjectType, string? subjectId) => System.Text.Json.JsonSerializer.Serialize(
        new { scope = "record", factType = "keyFact", key = "Stage", value = "Two", subjectType, subjectId });

    private static string Args(string scope, string factType, string key, string value) =>
        $$"""{"scope":"{{scope}}","factType":"{{factType}}","key":"{{key}}","value":"{{value}}"}""";
}
