using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Spaarke.Core.Auth;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Models.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.Chat.Middleware;
using Sprk.Bff.Api.Services.Ai.Memory;
using Sprk.Bff.Api.Services.Ai.Safety;
using Sprk.Bff.Api.Services.Identity;

namespace Sprk.Bff.Api.Tests.Integration.Seam.Ai.Memory;

/// <summary>The real <see cref="SavedTextCheck"/> over a prompt check that answers what the test says.</summary>
internal sealed class SavedTexts : IPromptShieldService
{
    private readonly Func<string, PromptShieldResult> _answer;

    private SavedTexts(Func<string, PromptShieldResult> answer) => _answer = answer;

    /// <summary>Every text that was checked, in order.</summary>
    public List<string> Checked { get; } = [];

    public SavedTextCheck Check => new(SentCheck);

    /// <summary>A new check, as every request has its own.</summary>
    public SentTextCheck SentCheck => new(
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [PromptShieldChatMiddleware.ChatPipelineEnabledConfigKey] = "true",
        }).Build(),
        this);

    public static SavedTexts AllPass => new(_ => PromptShieldResult.Safe(1));

    public static SavedTexts Answering(string answer) => new(_ => ResultOf(answer));

    /// <summary>Refuses a text that holds the given words; every other text passes.</summary>
    public static SavedTexts Refusing(string words) => RefusingWhen(text => text.Contains(words, StringComparison.Ordinal));

    public static SavedTexts RefusingWhen(Func<string, bool> isRefused) =>
        new(text => isRefused(text) ? ResultOf("refused") : PromptShieldResult.Safe(1));

    /// <summary>Gives no answer until it is cancelled for the texts that <paramref name="isHeld"/> names; refuses every other one.</summary>
    public static SavedTexts NeverEnding(Func<string, bool> isHeld) => new(_ => ResultOf("refused")) { _isHeld = isHeld };

    private Func<string, bool> _isHeld = _ => false;

    private static PromptShieldResult ResultOf(string answer) => answer switch
    {
        "refused" => new PromptShieldResult(true, PromptShieldBlockReason.DocumentInjection, "DocumentAttack", [0], 1),
        "not in full" => PromptShieldResult.FailOpenInputNotAccepted(1),
        "no answer" => PromptShieldResult.FailOpen(1),
        _ => throw new ArgumentOutOfRangeException(nameof(answer), answer, null),
    };

    public async Task<PromptShieldResult> ScanAsync(PromptShieldRequest request, CancellationToken ct = default)
    {
        var text = string.Join('\n', request.Documents!);
        lock (Checked)
        {
            Checked.Add(text);
        }

        if (_isHeld(text))
        {
            await Task.Delay(Timeout.Infinite, ct);
        }

        return _answer(text);
    }
}

/// <summary>A stored chat about one record, or about none; it is found only by an id as chats have it (32 digits).</summary>
internal sealed class HostedSessions(ChatHostContext? host, bool cannotBeRead = false) : ChatSessionManager(
    Mock.Of<ITenantCache>(), Mock.Of<IChatDataverseRepository>(), NullLogger<ChatSessionManager>.Instance)
{
    internal override Task<ChatSession?> GetSessionReportingFaultsAsync(string tenantId, string sessionId, CancellationToken ct = default) =>
        cannotBeRead ? throw new InvalidOperationException("The store did not answer.")
        : Task.FromResult(!Guid.TryParseExact(sessionId, "N", out _) ? null : new ChatSession(
            sessionId, tenantId, DocumentId: null, PlaybookId: null, CreatedAt: DateTimeOffset.UnixEpoch,
            LastActivity: DateTimeOffset.UnixEpoch, Messages: [], HostContext: host));
}

/// <summary>Answers fixed rights, or none (null), and records each question.</summary>
internal sealed class FixedRights(AccessRights? rights) : CallerRecordAccessProbe(
    new HttpClient(), new ConfigurationBuilder().Build(), NullLogger<CallerRecordAccessProbe>.Instance)
{
    public AccessRights? Rights { get; set; } = rights;

    public List<(string? Token, string EntitySet, Guid RecordId)> Asked { get; } = [];

    public override Task<AccessRights?> GetCallerRightsForAuthorizationGateOrUnknownAsync(
        string? callerBearerToken, string entitySet, Guid recordId, CancellationToken ct = default)
    {
        Asked.Add((callerBearerToken, entitySet, recordId));
        return Task.FromResult(Rights);
    }

    /// <summary>Knows one person: the object id and the systemuserid that belongs to it.</summary>
    public static ISystemUserIdentityResolver Person(string objectId, string systemUserId) =>
        Mock.Of<ISystemUserIdentityResolver>(i =>
            i.ResolveSystemUserIdAsync(objectId, It.IsAny<CancellationToken>()) == Task.FromResult<Guid?>(Guid.Parse(systemUserId)));

    /// <summary>The request of a person whose token is "person".</summary>
    public static IHttpContextAccessor Request()
    {
        var http = new DefaultHttpContext();
        http.Request.Headers.Authorization = "Bearer person";
        return new HttpContextAccessor { HttpContext = http };
    }
}
