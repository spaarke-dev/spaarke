using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Azure.Core;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Services.Ai;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.Regression.Ai;

/// <summary>
/// #3731 (found by the uac-r2 access-check review for #3716): <see cref="PlaybookService.GetPlaybookAsync"/> asked its four N:N
/// lists, and <see cref="NodeService"/> each node's three, one after another. Driven through the REAL services over a fake Dataverse
/// wire that holds every relationship read until all reads of the same row have started, so a sequential load cannot pass. What a
/// failed relationship read answers (an empty list) is unchanged.
/// </summary>
public sealed class Issue3731_ConcurrentRelationshipReadsTests
{
    /// <summary>
    /// A Dataverse wire that answers a playbook row, a node list or a node row, and holds each relationship read
    /// (<c>{set}({id})/{relationship}</c>) until <c>expectedPerRow</c> reads of the same row have started, or <see cref="Hold"/> ran out
    /// (then that read answers 504). Each relationship answers one id of its own (<see cref="IdOf"/>), or 500 when it is in <see cref="Failing"/>.
    /// </summary>
    private sealed class HeldRelationshipWire(int expectedPerRow) : HttpMessageHandler
    {
        private static readonly Regex Relationship = new(@"\((?<id>[0-9a-fA-F-]{36})\)/(?<rel>[A-Za-z_]+)\?", RegexOptions.Compiled);
        private static readonly TimeSpan Hold = TimeSpan.FromSeconds(2);

        private readonly ConcurrentDictionary<string, (int Started, TaskCompletionSource Gate)> _rows = new();
        private int _inFlight;
        private int _maxInFlight;

        public Guid PlaybookId { get; init; }
        public Guid[] NodeIds { get; init; } = [];
        public HashSet<string> Failing { get; } = new(StringComparer.Ordinal);
        public int MaxInFlight => Volatile.Read(ref _maxInFlight);

        public static Guid IdOf(string relationship) =>
            new(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(relationship)).AsSpan(0, 16));

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var url = Uri.UnescapeDataString(request.RequestUri!.ToString());
            var match = Relationship.Match(url);
            if (!match.Success)
            {
                if (url.Contains("sprk_analysisplaybooks(", StringComparison.Ordinal))
                    return Json($"{{\"sprk_analysisplaybookid\":\"{PlaybookId}\",\"sprk_name\":\"P\",\"sprk_ispublic\":true}}");
                if (url.Contains("sprk_playbooknodes(", StringComparison.Ordinal))
                    return Json($"{{\"sprk_playbooknodeid\":\"{NodeIds[0]}\",\"sprk_name\":\"n\"}}");
                return Json("{\"value\":[" + string.Join(",", NodeIds.Select(n => $"{{\"sprk_playbooknodeid\":\"{n}\",\"sprk_name\":\"n\"}}")) + "]}");
            }

            var rel = match.Groups["rel"].Value;
            var now = Interlocked.Increment(ref _inFlight);
            int seen;
            do { seen = Volatile.Read(ref _maxInFlight); } while (now > seen && Interlocked.CompareExchange(ref _maxInFlight, now, seen) != seen);
            try
            {
                var row = _rows.AddOrUpdate(
                    match.Groups["id"].Value,
                    _ => (1, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)),
                    (_, r) => (r.Started + 1, r.Gate));
                if (row.Started >= expectedPerRow)
                    row.Gate.TrySetResult();
                if (await Task.WhenAny(row.Gate.Task, Task.Delay(Hold, ct)) != row.Gate.Task)
                    return new HttpResponseMessage(HttpStatusCode.GatewayTimeout);
                if (Failing.Contains(rel))
                    return new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent("{}") };

                var field = rel[(rel.LastIndexOf('_') + 1)..] switch
                {
                    "action" => "sprk_analysisactionid",
                    "skill" => "sprk_analysisskillid",
                    "knowledge" => "sprk_analysisknowledgeid",
                    _ => "sprk_analysistoolid",
                };
                return Json($"{{\"value\":[{{\"{field}\":\"{IdOf(rel)}\"}}]}}");
            }
            finally
            {
                Interlocked.Decrement(ref _inFlight);
            }
        }

        private static HttpResponseMessage Json(string body) =>
            new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }

    private static IConfiguration Config() => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { ["Dataverse:ServiceUrl"] = "https://org.example.crm.dynamics.com" })
        .Build();

    private static TokenCredential Credential()
    {
        var credential = new Mock<TokenCredential>();
        credential.Setup(c => c.GetTokenAsync(It.IsAny<TokenRequestContext>(), It.IsAny<CancellationToken>()))
            .Returns(new ValueTask<AccessToken>(new AccessToken("t", DateTimeOffset.UtcNow.AddHours(1))));
        return credential.Object;
    }

    private static PlaybookService PlaybookServiceOver(HttpMessageHandler wire) =>
        new(new HttpClient(wire), Config(), Credential(), NullLogger<PlaybookService>.Instance, new Mock<ITenantCache>().Object);

    private static NodeService NodeServiceOver(HttpMessageHandler wire) =>
        new(new HttpClient(wire), Config(), Credential(), NullLogger<NodeService>.Instance);

    [Fact]
    public async Task GetPlaybook_AsksItsFourRelationshipReadsTogether_AndEachListKeepsItsOwnAnswer()
    {
        var wire = new HeldRelationshipWire(expectedPerRow: 4) { PlaybookId = Guid.NewGuid() };

        var playbook = await PlaybookServiceOver(wire).GetPlaybookAsync(wire.PlaybookId);

        wire.MaxInFlight.Should().Be(4, "#3731: the four N:N reads are asked together");
        playbook!.ActionIds.Should().Equal(HeldRelationshipWire.IdOf("sprk_analysisplaybook_action"));
        playbook.SkillIds.Should().Equal(HeldRelationshipWire.IdOf("sprk_playbook_skill"));
        playbook.KnowledgeIds.Should().Equal(HeldRelationshipWire.IdOf("sprk_playbook_knowledge"));
        playbook.ToolIds.Should().Equal(HeldRelationshipWire.IdOf("sprk_playbook_tool"));
        playbook.IsPublic.Should().BeTrue();
    }

    [Fact]
    public async Task GetPlaybook_ARelationshipReadThatFails_AnswersAnEmptyList_AsBefore_AndTheOthersKeepTheirs()
    {
        // GetRelatedIdsAsync answered an empty list on a failed read before #3731 and still does: running the reads together
        // changes when they are asked, not what a failure answers.
        var wire = new HeldRelationshipWire(expectedPerRow: 4) { PlaybookId = Guid.NewGuid() };
        wire.Failing.Add("sprk_playbook_skill");

        var playbook = await PlaybookServiceOver(wire).GetPlaybookAsync(wire.PlaybookId);

        playbook!.SkillIds.Should().BeEmpty();
        playbook.ActionIds.Should().Equal(HeldRelationshipWire.IdOf("sprk_analysisplaybook_action"));
        playbook.KnowledgeIds.Should().Equal(HeldRelationshipWire.IdOf("sprk_playbook_knowledge"));
        playbook.ToolIds.Should().Equal(HeldRelationshipWire.IdOf("sprk_playbook_tool"));
    }

    [Fact]
    public async Task GetNode_AsksItsThreeRelationshipReadsTogether()
    {
        var wire = new HeldRelationshipWire(expectedPerRow: 3) { NodeIds = [Guid.NewGuid()] };

        var node = await NodeServiceOver(wire).GetNodeAsync(wire.NodeIds[0]);

        wire.MaxInFlight.Should().Be(3, "#3731: a node's three N:N reads are asked together");
        node!.SkillIds.Should().Equal(HeldRelationshipWire.IdOf("sprk_playbooknode_skill"));
        node.KnowledgeIds.Should().Equal(HeldRelationshipWire.IdOf("sprk_playbooknode_knowledge"));
        node.ToolIds.Should().Equal(HeldRelationshipWire.IdOf("sprk_playbooknode_tool"));
    }

    [Fact]
    public async Task GetNodes_MapsTheNodesOneAfterAnother_SoAtMostThreeReadsAreInFlight()
    {
        var wire = new HeldRelationshipWire(expectedPerRow: 3) { NodeIds = [Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()] };
        wire.Failing.Add("sprk_playbooknode_tool");

        var nodes = await NodeServiceOver(wire).GetNodesAsync(Guid.NewGuid());

        nodes.Should().HaveCount(3);
        wire.MaxInFlight.Should().Be(3, "the fan-out is bounded by one node's three reads, however many nodes the playbook has");
        nodes.Should().OnlyContain(n => n.SkillIds.Length == 1 && n.KnowledgeIds.Length == 1 && n.ToolIds.Length == 0,
            "a failed relationship read still answers an empty list, as before");
    }
}
