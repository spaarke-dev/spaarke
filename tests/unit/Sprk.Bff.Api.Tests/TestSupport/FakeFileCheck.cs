using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Models.Ai.Chat;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.Chat.Middleware;
using Sprk.Bff.Api.Services.Ai.Safety;
using Sprk.Bff.Api.Services.Ai.Sessions;

namespace Sprk.Bff.Api.Tests.TestSupport;

/// <summary>
/// A prompt check that refuses the texts with <see cref="Marker"/>, does not accept those with <see cref="NotInFullMarker"/> in
/// full, and remembers what it was asked.
/// </summary>
public sealed class FakeFileCheck : IPromptShieldService
{
    public const string Marker = "[refuse this text]";

    public const string NotInFullMarker = "[too long to be checked]";

    private readonly List<string> _checked = [];

    /// <summary>Takes the place of the answer when set.</summary>
    public PromptShieldResult? Answer { get; set; }

    public IReadOnlyList<string> Checked
    {
        get { lock (_checked) { return [.. _checked]; } }
    }

    /// <summary>What happens while a text is checked, before the answer.</summary>
    public Func<Task>? WhileChecking { get; set; }

    public async Task<PromptShieldResult> ScanAsync(PromptShieldRequest request, CancellationToken ct = default)
    {
        var text = string.Concat(request.Documents ?? []);
        lock (_checked)
        {
            _checked.Add(text);
        }

        if (WhileChecking is { } wait)
        {
            await wait().WaitAsync(ct);
        }

        return Answer ?? (text.Contains(Marker, StringComparison.Ordinal)
            ? new PromptShieldResult(true, PromptShieldBlockReason.DocumentInjection, "DocumentAttack", [0], 1)
            : text.Contains(NotInFullMarker, StringComparison.Ordinal) ? PromptShieldResult.FailOpenInputNotAccepted(1)
            : PromptShieldResult.Safe(1));
    }

    /// <summary>The file check as the server builds it, switched on or off.</summary>
    public static SessionFileTextCheck Build(
        IPromptShieldService? shield,
        ChatSessionManager? sessions = null,
        SessionFileRehydrationService? rehydration = null,
        RagIndexingPipeline? indexing = null,
        ITenantCache? cache = null,
        bool on = true,
        TimeProvider? time = null) => new(
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [PromptShieldChatMiddleware.ChatPipelineEnabledConfigKey] = on ? "true" : "false",
        }).Build(),
        shield,
        sessions ?? new SessionInMemory(null),
        rehydration,
        indexing,
        cache ?? Mock.Of<ITenantCache>(),
        NullLogger<SessionFileTextCheck>.Instance,
        time);

    /// <summary>The file check of a server where it is switched off.</summary>
    public static SessionFileTextCheck Off() => Build(null, on: false);

    /// <summary>A session store that holds one session.</summary>
    public sealed class SessionInMemory(ChatSession? session) : ChatSessionManager(
        Mock.Of<ITenantCache>(), Mock.Of<IChatDataverseRepository>(), NullLogger<ChatSessionManager>.Instance)
    {
        public ChatSession? Session { get; set; } = session;

        public override Task<ChatSession?> GetSessionAsync(string tenantId, string sessionId, CancellationToken ct = default) =>
            Task.FromResult(Session);

        internal override Task<ChatSession?> GetSessionReportingFaultsAsync(
            string tenantId, string sessionId, CancellationToken ct = default) => Task.FromResult(Session);

        internal override Task UpdateSessionCacheAsync(
            ChatSession session, CancellationToken ct = default, bool awaitCosmosWrite = false)
        {
            Session = session;
            return Task.CompletedTask;
        }
    }
}
