// TESTS ONLY (spaarkeai-mcp-bff-api-r2 task 032a). The boundary doubles for the matter-summary read: the caller's Dataverse (the scripted
// IDataverseUserClient), the caller's rights probe (CallerRecordAccessProbe.GetCallerRightsAsync, its documented substitution point), the
// registry's TTL source (IDataverseService, the singleton Dataverse boundary behind TopicRegistryTtlLookup) and the clock. The REAL
// RecordTopicReader (the production read, envelope parse and freshness rule) runs over them, and the real tool runs over it.
// Task 032c adds the run seam the tool starts through (IPlaybookRunAi, scripted per matter: ScriptedRuns); the runner itself is proven in
// tests/integration/auth/Ai/DetachedBindingRunTests.cs.

using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Models.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Ai.Insights;
using Sprk.Bff.Api.Services.Ai.PublicContracts;

namespace Sprk.Bff.Api.Tests.Api.Mcp.MatterSummary;

internal sealed class MatterSummaryWorld
{
    internal static readonly DateTimeOffset Now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    internal const string TopicName = "matter-summary";

    internal const string Column = "sprk_recordsummary";

    /// <summary>The matter's table: the host entity the tool and a matter run read the topic for.</summary>
    internal const string MatterEntity = "sprk_matter";

    internal MatterSummaryWorld(int registryTtlMinutes = 60)
    {
        Clock = new FakeTimeProvider(Now);
        Dataverse = new ScriptedUserClient();
        Probe = new RecordingProbe();

        var registry = new Mock<IDataverseService>();
        registry
            .Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                var row = new Entity("sprk_aitopicregistry", Guid.NewGuid());
                row["sprk_playbookname"] = TopicName;
                row["sprk_cachettlminutes"] = registryTtlMinutes;
                return new EntityCollection([row]);
            });
        var ttl = new TopicRegistryTtlLookup(
            registry.Object, new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            NullLogger<TopicRegistryTtlLookup>.Instance, Clock);

        Reader = new RecordTopicReader(Dataverse, ttl, Probe, Clock, NullLogger<RecordTopicReader>.Instance);
        Insights = new ReadOnlyInsights(Reader);
    }

    internal FakeTimeProvider Clock { get; }

    internal ScriptedUserClient Dataverse { get; }

    internal RecordingProbe Probe { get; }

    internal RecordTopicReader Reader { get; }

    /// <summary>The facade as the tool sees it: the real read over this world; every other member is not part of the read.</summary>
    internal IInsightsAi Insights { get; }

    /// <summary>032c: the run seam the tool starts the matter-summary run through (scripted per matter).</summary>
    internal ScriptedRuns Runs { get; } = new();

    /// <summary>
    /// 032c: <see cref="IPlaybookRunAi"/> as the tool sees it. A first start of a matter is Started with a running run; a second start of
    /// the same matter is AlreadyRunning with that run (as the runner's dedupe answers); <see cref="Script"/> sets another answer per matter.
    /// </summary>
    internal sealed class ScriptedRuns : IPlaybookRunAi
    {
        internal const string ConsoleLink = "https://console.spaarke.test/console";

        private readonly ConcurrentDictionary<Guid, PlaybookRunView> _running = new();
        private readonly ConcurrentDictionary<Guid, PlaybookRunStartResult> _scripted = new();

        internal ConcurrentQueue<(string ConsumerType, string ConsumerCode, string HostEntity, Guid RecordId)> Starts { get; } = new();

        internal void Script(Guid matterId, PlaybookRunStartResult answer) => _scripted[matterId] = answer;

        internal int StartsOf(Guid matterId) => Starts.Count(s => s.RecordId == matterId);

        internal static PlaybookRunView Running(Guid runId) =>
            new(runId, Guid.Empty, PlaybookRunPhase.Running, null, 0, 0, 0, null, Now, null, FromDurableRecord: false);

        public Task<PlaybookRunStartResult> StartBindingRunAsCallerAsync(
            HttpContext http, string bindingConsumerType, string bindingConsumerCode, string hostEntity, Guid recordId, RunArguments? arguments, CancellationToken cancellationToken)
        {
            Starts.Enqueue((bindingConsumerType, bindingConsumerCode, hostEntity, recordId));
            if (_scripted.TryGetValue(recordId, out var scripted))
            {
                return Task.FromResult(scripted);
            }

            if (_running.TryGetValue(recordId, out var existing))
            {
                return Task.FromResult(new PlaybookRunStartResult(PlaybookRunStartOutcome.AlreadyRunning, null, existing));
            }

            var run = _running.GetOrAdd(recordId, _ => Running(Guid.NewGuid()));
            return Task.FromResult(new PlaybookRunStartResult(PlaybookRunStartOutcome.Started, null, run));
        }

        public Task<PlaybookRunView?> ReadAsCallerAsync(HttpContext http, Guid runId, CancellationToken cancellationToken) =>
            Task.FromResult(_running.Values.FirstOrDefault(r => r.RunId == runId));

        public string? RunConsoleLink(HttpContext http, Guid? documentId) => ConsoleLink;

        public Task<PlaybookRunStartResult> StartAsCallerAsync(
            HttpContext http, Guid playbookId, Guid[] documentIds, RunArguments? arguments, string? userContext, CancellationToken cancellationToken) =>
            throw new NotSupportedException("The matter-summary tool never starts an engine run.");

        public Task<PlaybookRunResults?> ReadResultsAsCallerAsync(HttpContext http, Guid runId, CancellationToken cancellationToken) =>
            throw new NotSupportedException("The matter-summary tool never reads run results.");

        // Task 013 (FR-04): the facade's cancel member; the matter-summary tool never cancels.
        public Task<PlaybookRunCancelResult?> CancelAsCallerAsync(HttpContext http, Guid runId, CancellationToken cancellationToken) =>
            throw new NotSupportedException("The matter-summary tool never cancels a run.");
    }

    /// <summary>The work-product envelope the persister writes (the members the read uses, plus the ones it ignores), as the column holds it.</summary>
    internal static string Envelope(DateTimeOffset generatedAt, string summary, params string[] tldr) =>
        JsonSerializer.Serialize(new
        {
            schemaVersion = "1.0",
            ledgerKey = "05618e5d-ab79-f111-ab0e-7ced8ddc4cc6@t1",
            bindingId = "05618e5d-ab79-f111-ab0e-7ced8ddc4cc6",
            ucId = "UC-A-1",
            turn = 1,
            disposition = "work_product",
            generatedAt,
            payload = new { tldr, summary, keywords = "k1, k2", entities = new { organizations = Array.Empty<string>(), persons = Array.Empty<string>() } },
        });

    /// <summary>A successful Dataverse answer with this JSON body (the registry read's response).</summary>
    internal static DataverseUserResponse Rows(string json) => DataverseUserResponse.Ok(200, JsonDocument.Parse(json).RootElement.Clone());

    /// <summary>An <see cref="HttpContext"/> for a signed-in caller carrying a bearer token (what the real request carries).</summary>
    internal static DefaultHttpContext CallerContext(string token = "caller-token")
    {
        var context = new DefaultHttpContext();
        context.User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
            [new System.Security.Claims.Claim("oid", Guid.NewGuid().ToString())], "test"));
        context.Request.Headers.Authorization = "Bearer " + token;
        return context;
    }

    /// <summary>The caller's own Dataverse, scripted by path: metadata, the registry row and one answer per matter id.</summary>
    internal sealed class ScriptedUserClient : IDataverseUserClient
    {
        private readonly Dictionary<Guid, Func<DataverseUserResponse>> _matters = new();
        private readonly List<string> _paths = new();
        private readonly object _gate = new();

        /// <summary>When set, the registry read answers with this response instead of the row.</summary>
        internal DataverseUserResponse? RegistryOverride { get; set; }

        internal IReadOnlyList<string> Paths
        {
            get
            {
                lock (_gate)
                {
                    return _paths.ToList();
                }
            }
        }

        internal void Matter(Guid id, string? column) =>
            _matters[id] = () => DataverseUserResponse.Ok(200, Json(column is null ? "{}" : JsonSerializer.Serialize(new Dictionary<string, string> { [Column] = column })));

        internal void MatterAnswers(Guid id, int status) =>
            _matters[id] = () => DataverseUserResponse.Fail(status, status == 404 ? "DATAVERSE_NOT_FOUND" : "DATAVERSE_ERROR", "SECRET dataverse message");

        public Task<DataverseUserResponse> GetAsync(string relativePath, CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                _paths.Add(relativePath);
            }

            if (relativePath.StartsWith("EntityDefinitions(LogicalName='sprk_aitopicregistry')", StringComparison.Ordinal))
            {
                return Task.FromResult(DataverseUserResponse.Ok(200, Json("""{"EntitySetName":"sprk_aitopicregistries"}""")));
            }

            if (relativePath.StartsWith("EntityDefinitions(LogicalName='sprk_matter')", StringComparison.Ordinal))
            {
                return Task.FromResult(DataverseUserResponse.Ok(200, Json("""{"EntitySetName":"sprk_matters"}""")));
            }

            if (relativePath.StartsWith("sprk_aitopicregistries?", StringComparison.Ordinal))
            {
                return Task.FromResult(RegistryOverride ?? DataverseUserResponse.Ok(200, Json(
                    $$"""{"value":[{"sprk_topicname":"{{TopicName}}","sprk_hostentity":"sprk_matter","sprk_targetfield":"{{Column}}"}]}""")));
            }

            if (relativePath.StartsWith("sprk_matters(", StringComparison.Ordinal))
            {
                var id = Guid.Parse(relativePath["sprk_matters(".Length..relativePath.IndexOf(')')]);
                return Task.FromResult(_matters.TryGetValue(id, out var answer)
                    ? answer()
                    : DataverseUserResponse.Fail(404, "DATAVERSE_NOT_FOUND", "does not exist"));
            }

            throw new InvalidOperationException("Unscripted Dataverse read: " + relativePath);
        }

        public Task<DataverseUserResponse> PostAsync(string absoluteApiPath, string jsonBody, CancellationToken cancellationToken) =>
            throw new NotSupportedException("The matter-summary read writes nothing.");

        public Task<DataverseUserResponse> PostAsync(string absoluteApiPath, string jsonBody, bool preferRepresentation, CancellationToken cancellationToken) =>
            throw new NotSupportedException("The matter-summary read writes nothing.");

        public Task<DataverseUserResponse> PatchAsync(string relativePath, string jsonBody, CancellationToken cancellationToken) =>
            throw new NotSupportedException("The matter-summary read writes nothing.");

        public Task<DataverseUserResponse> DeleteAsync(string relativePath, CancellationToken cancellationToken) =>
            throw new NotSupportedException("The matter-summary read writes nothing.");

        private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();
    }

    /// <summary>The rights probe's substitution point: answers a scripted right per record and records each question.</summary>
    internal sealed class RecordingProbe()
        : CallerRecordAccessProbe(new HttpClient(), new ConfigurationBuilder().Build(), NullLogger<CallerRecordAccessProbe>.Instance)
    {
        private readonly Dictionary<Guid, AccessRights> _rights = new();
        private readonly List<(string? Token, string EntitySet, Guid RecordId)> _questions = new();
        private readonly object _gate = new();

        internal void Grant(Guid recordId, AccessRights rights) => _rights[recordId] = rights;

        internal IReadOnlyList<(string? Token, string EntitySet, Guid RecordId)> Questions
        {
            get
            {
                lock (_gate)
                {
                    return _questions.ToList();
                }
            }
        }

        public override Task<AccessRights> GetCallerRightsAsync(string? callerBearerToken, string entitySet, Guid recordId, CancellationToken ct = default)
        {
            lock (_gate)
            {
                _questions.Add((callerBearerToken, entitySet, recordId));
            }

            return Task.FromResult(_rights.TryGetValue(recordId, out var rights) ? rights : AccessRights.None);
        }
    }

    /// <summary>
    /// <see cref="IInsightsAi"/> for the tool's tests: the production <see cref="RecordTopicReader"/> behind the read member. The other
    /// members are not reached by this tool.
    /// </summary>
    private sealed class ReadOnlyInsights(RecordTopicReader reader) : IInsightsAi
    {
        public Task<RecordTopicReadResult> ReadRecordTopicAsCallerAsync(
            HttpContext http, string topicName, string hostEntity, Guid recordId, CancellationToken cancellationToken = default) =>
            reader.ReadAsync(http, topicName, hostEntity, recordId, cancellationToken);

        public Task<InsightsAgentResult> AnswerQuestionAsync(InsightsAgentRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<InsightsIngestResult> RunIngestAsync(InsightsIngestRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<ReadOnlyMemory<float>> EmbedTextAsync(string text, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<InsightsSearchFacadeResult> SearchAsync(InsightsSearchFacadeRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<AssistantQueryFacadeResult> AssistantQueryAsync(AssistantQueryFacadeRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public IAsyncEnumerable<AssistantQueryChunk> AssistantQueryStreamAsync(AssistantQueryFacadeRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
