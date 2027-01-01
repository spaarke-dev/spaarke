using System.Net;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Memory;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Models.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.Memory;
using Sprk.Bff.Api.Services.Ai.Safety;
using Sprk.Bff.Api.Tests.TestSupport;
using Xunit;

namespace Sprk.Bff.Api.Tests.Api.Memory;

/// <summary>
/// What the pins routes store: the text of the caller's own conversation when the request names a session, and only a text that the
/// prompt check passed.
/// </summary>
public partial class MemoryRecordAndPinAuthorizationContractTests
{
    private static readonly DateTimeOffset Created = new(2026, 12, 31, 9, 0, 0, TimeSpan.Zero);

    private static ChatMessage Message(ChatMessageRole role, string text, bool unanswered = false) =>
        new(Guid.NewGuid().ToString("N"), "s1", role, text, 1, Created, Unanswered: unanswered);

    private static ChatSession Conversation(string? owner, params ChatMessage[] messages) =>
        new("s1", PinAuthzTestAuthHandler.TenantId, null, null, Created, Created.AddMinutes(5), messages) { OwnerOid = owner };

    private static ChatSession OwnConversation(params ChatMessage[] messages) => Conversation(PinAuthzTestAuthHandler.CallerOid, messages);

    private static Dictionary<string, object?> SessionBody(Guid matterId, params (string Key, object? Value)[] changes)
    {
        var body = new Dictionary<string, object?>
        {
            ["title"] = "Conversation",
            ["sessionId"] = "s1",
            ["pinType"] = "matter-fact",
            ["matterId"] = matterId.ToString(),
        };
        foreach (var (key, value) in changes)
        {
            body[key] = value;
        }

        return body;
    }

    private static async Task<string?> CodeOf(HttpResponseMessage response) =>
        (string?)JsonNode.Parse(await response.Content.ReadAsStringAsync())!["errorCode"];

    private static async Task<(PinAuthHost Host, Guid MatterId)> HostWithMatterAsync(bool checkIsOn = true)
    {
        var host = await PinAuthHost.StartAsync(checkIsOn);
        var matterId = Guid.NewGuid();
        host.Probe.Grant(Matters, matterId, AccessRights.AppendTo);
        return (host, matterId);
    }

    [Fact]
    public async Task CreatePin_FromASession_StoresTheStoredMessagesOfThePersonAndTheAssistant()
    {
        var (host, matterId) = await HostWithMatterAsync();
        await using var _ = host;
        host.Sessions.Session = OwnConversation(
            Message(ChatMessageRole.System, "system words"),
            Message(ChatMessageRole.User, "First question"),
            Message(ChatMessageRole.Assistant, "First answer"),
            Message(ChatMessageRole.User, "left out", unanswered: true));

        var response = await host.SendAsync(Post(SessionBody(matterId)));

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        host.Store.Values.Should().ContainSingle().Which.Should().BeEquivalentTo(
            new { Title = "Conversation", Content = "U: First question\nA: First answer", MatterId = matterId.ToString() });
        host.Check.Checked.Should().Equal("Conversation\nU: First question\nA: First answer");
        host.Sessions.Asked.Should().Equal((PinAuthzTestAuthHandler.TenantId, "s1"));
    }

    public static TheoryData<string, object?> NotAllowedWithASession => new()
    {
        { "content", "typed" },
        { "content", "" },
        { "pinType", "user-preference" },
        { "pinType", "system-rule" },
        { "matterId", null },
        { "matterId", "not-an-id" },
        { "sessionId", " " },
    };

    [Theory]
    [MemberData(nameof(NotAllowedWithASession))]
    public async Task CreatePin_FromASession_WithAnotherShape_Is400_AndReadsNothing(string key, object? value)
    {
        var (host, matterId) = await HostWithMatterAsync();
        await using var _ = host;
        host.Sessions.Session = OwnConversation(Message(ChatMessageRole.User, "Question"));

        var response = await host.SendAsync(Post(SessionBody(matterId, (key, value))));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        host.Sessions.Asked.Should().BeEmpty();
        host.Probe.Calls.Should().BeEmpty();
        host.Store.Should().BeEmpty();
    }

    [Fact]
    public async Task CreatePin_FromAnUnknownSessionAndAnotherPersons_AreTheSame404_AndNothingElseIsAsked()
    {
        var (host, matterId) = await HostWithMatterAsync();
        await using var _ = host;

        var unknown = await host.SendAsync(Post(SessionBody(matterId)));
        host.Sessions.Session = Conversation("someone-else-oid", Message(ChatMessageRole.User, "Question"));
        var others = await host.SendAsync(Post(SessionBody(matterId)));
        host.Sessions.Session = Conversation(null, Message(ChatMessageRole.User, "Question"));
        var unowned = await host.SendAsync(Post(SessionBody(matterId)));

        unknown.StatusCode.Should().Be(HttpStatusCode.NotFound);
        var expected = Normalize(await unknown.Content.ReadAsStringAsync());
        foreach (var response in new[] { others, unowned })
        {
            response.StatusCode.Should().Be(HttpStatusCode.NotFound);
            Normalize(await response.Content.ReadAsStringAsync()).Should().Be(expected);
        }

        host.Probe.Calls.Should().BeEmpty();
        host.Check.Checked.Should().BeEmpty();
        host.Store.Should().BeEmpty();
    }

    [Fact]
    public async Task CreatePin_FromASessionThatCannotBeRead_Is503()
    {
        var (host, matterId) = await HostWithMatterAsync();
        await using var _ = host;
        host.Sessions.Fault = new HttpRequestException("store");

        var response = await host.SendAsync(Post(SessionBody(matterId)));

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        host.Probe.Calls.Should().BeEmpty();
        host.Store.Should().BeEmpty();
    }

    [Fact]
    public async Task CreatePin_FromASession_WithoutAppendToOnTheMatter_Is403_AndChecksNoText()
    {
        await using var host = await PinAuthHost.StartAsync();
        var matterId = Guid.NewGuid();
        host.Probe.Grant(Matters, matterId, AccessRights.Read);
        host.Sessions.Session = OwnConversation(Message(ChatMessageRole.User, "Question"));

        var response = await host.SendAsync(Post(SessionBody(matterId)));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        host.Check.Checked.Should().BeEmpty();
        host.Store.Should().BeEmpty();
    }

    [Fact]
    public async Task CreatePin_FromASessionWithNothingToSave_SaysSo()
    {
        var (host, matterId) = await HostWithMatterAsync();
        await using var _ = host;

        host.Sessions.Session = OwnConversation(Message(ChatMessageRole.User, "Question", unanswered: true));
        var unansweredOnly = await host.SendAsync(Post(SessionBody(matterId)));
        host.Sessions.Session = OwnConversation(Message(ChatMessageRole.System, "matter marker"));
        var systemOnly = await host.SendAsync(Post(SessionBody(matterId)));
        host.Sessions.Session = OwnConversation();
        var withoutMessages = await host.SendAsync(Post(SessionBody(matterId)));

        foreach (var response in new[] { unansweredOnly, systemOnly, withoutMessages })
        {
            response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
            (await CodeOf(response)).Should().Be(PinnedMemoryEndpoints.ConversationEmptyCode);
        }

        host.Store.Should().BeEmpty();
    }

    [Fact]
    public async Task CreatePin_WhileTheLastTurnIsBeingStored_Is503_AndTheMarkIsAskedBeforeTheSession()
    {
        var (host, matterId) = await HostWithMatterAsync();
        await using var _ = host;
        host.Sessions.Session = OwnConversation(Message(ChatMessageRole.User, "Question"));
        host.Sessions.TurnIsBeingStored = true;

        var response = await host.SendAsync(Post(SessionBody(matterId)));

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await CodeOf(response)).Should().Be(PinnedMemoryEndpoints.ConversationNotStoredYetCode);
        host.Sessions.SessionReadsBeforeTheMark.Should().Be(0);
        host.Store.Should().BeEmpty();
    }

    public static TheoryData<string, HttpStatusCode, string, string> NotStored => new()
    {
        { "refused", HttpStatusCode.UnprocessableEntity, PinnedMemoryEndpoints.TextRefusedCode, SavedTextCheck.RefusedDetail },
        { "not in full", HttpStatusCode.UnprocessableEntity, PinnedMemoryEndpoints.TextTooLongToCheckCode, SavedTextCheck.NotInFullDetail },
        { "no answer", HttpStatusCode.ServiceUnavailable, PinnedMemoryEndpoints.TextNotCheckedCode, SavedTextCheck.NoAnswerDetail },
    };

    private static PromptShieldResult AnswerOf(string name) => name switch
    {
        "refused" => new PromptShieldResult(true, PromptShieldBlockReason.DocumentInjection, "DocumentAttack", [0], 1),
        "not in full" => PromptShieldResult.FailOpenInputNotAccepted(1),
        _ => PromptShieldResult.FailOpen(1),
    };

    [Theory]
    [MemberData(nameof(NotStored))]
    public async Task ATextThatTheCheckDidNotPass_IsNotStored(string answer, HttpStatusCode status, string code, string detail)
    {
        var (host, matterId) = await HostWithMatterAsync();
        await using var _ = host;
        host.Check.Answer = AnswerOf(answer);
        host.Sessions.Session = OwnConversation(Message(ChatMessageRole.User, "Question"));
        var pinId = host.SeedPin(PinAuthzTestAuthHandler.CallerOid);

        var responses = new[]
        {
            await host.SendAsync(Post(PinBody("user-preference"))),
            await host.SendAsync(Post(SessionBody(matterId))),
            await host.SendAsync(Put(pinId, PinBody(matterId: matterId.ToString()))),
        };

        foreach (var response in responses)
        {
            response.StatusCode.Should().Be(status);
            (await CodeOf(response)).Should().Be(code);
            (await response.Content.ReadAsStringAsync()).Should().Contain(detail);
        }

        host.Store.Should().ContainSingle().Which.Value.Should().BeEquivalentTo(new { Title = "Seeded", MatterId = (string?)null });
    }

    [Fact]
    public async Task UpdatePin_ChecksTheTextAlsoWhenOnlyTheMatterChanges()
    {
        var (host, matterId) = await HostWithMatterAsync();
        await using var _ = host;
        var pinId = host.SeedPin(PinAuthzTestAuthHandler.CallerOid);

        var response = await host.SendAsync(Put(pinId,
            new { title = "Seeded", content = "Seeded content", pinType = "matter-fact", matterId = matterId.ToString() }));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        host.Check.Checked.Should().Equal("Seeded\nSeeded content");
    }

    [Fact]
    public async Task UpdatePin_DoesNotTakeASession()
    {
        var (host, matterId) = await HostWithMatterAsync();
        await using var _ = host;
        host.Sessions.Session = OwnConversation(Message(ChatMessageRole.User, "Question"));
        var pinId = host.SeedPin(PinAuthzTestAuthHandler.CallerOid);

        var response = await host.SendAsync(Put(pinId, SessionBody(matterId)));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        host.Sessions.Asked.Should().BeEmpty();
        host.Store[pinId].Title.Should().Be("Seeded");
    }

    [Fact]
    public async Task WhileTheCheckIsSwitchedOff_ATextIsStoredAndNotSent()
    {
        var (host, matterId) = await HostWithMatterAsync(checkIsOn: false);
        await using var _ = host;
        host.Check.Answer = AnswerOf("refused");

        var response = await host.SendAsync(Post(PinBody(matterId: matterId.ToString())));

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        host.Check.Checked.Should().BeEmpty();
    }

    /// <summary>A session store with one session, or one that cannot be read; remembers what it was asked.</summary>
    internal sealed class PinSessions() : ChatSessionManager(
        Mock.Of<ITenantCache>(), Mock.Of<IChatDataverseRepository>(), NullLogger<ChatSessionManager>.Instance)
    {
        public ChatSession? Session { get; set; }

        public Exception? Fault { get; set; }

        public List<(string TenantId, string SessionId)> Asked { get; } = [];

        public bool TurnIsBeingStored { get; set; }

        /// <summary>Null until the mark was asked.</summary>
        public int? SessionReadsBeforeTheMark { get; private set; }

        internal override Task<bool> IsTurnBeingStoredAsync(string tenantId, string sessionId, CancellationToken ct)
        {
            SessionReadsBeforeTheMark ??= Asked.Count;
            return Task.FromResult(TurnIsBeingStored);
        }

        internal override Task<ChatSession?> GetSessionReportingFaultsAsync(
            string tenantId, string sessionId, CancellationToken ct = default)
        {
            Asked.Add((tenantId, sessionId));
            return Fault is null ? Task.FromResult(Session) : Task.FromException<ChatSession?>(Fault);
        }
    }
}
