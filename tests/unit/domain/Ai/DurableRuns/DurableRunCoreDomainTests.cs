using FluentAssertions;
using Sprk.Bff.Api.Services.Ai.DurableWorkflows.Runner;
using Sprk.Bff.Api.Services.Intake;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Ai.DurableRuns;

/// <summary>
/// The runner core's pure parts (spaarke-ai-platform-consolidation-r1 task 063b; design notes/task-063-design.md §2.1, §2.3): the
/// deterministic ids, the claim rules and the state codec's size cap. Each is pinned to intake's current behaviour, which task 063c makes
/// delegate here (golden vectors, intake-r1's condition, design §9 item 1).
/// </summary>
public sealed class DurableRunCoreDomainTests
{
    private static readonly Guid RequestId = Guid.Parse("01300000-0000-4000-8000-0000000000a1");

    // ── Ids ─────────────────────────────────────────────────────────────────────────────────────────────────────────────

    public static TheoryData<string, string> GoldenNames => new()
    {
        // Computed independently (SHA-256 of the UTF-8 name, first 16 bytes in Guid byte order, version 5 and RFC 4122 variant bits).
        { "intake-run|013000000000400080000000000000a1|front-door", "77fc958a-4e23-5432-8f40-748db79eeb90" },
        { "durable-run|contracts.export-playbook|idem-1", "0aaf82f9-8597-5cb0-b801-5a9ad35fe255" },
        { "x", "4216712d-26b7-54b0-8162-7ca9fbac32f5" },
        { "é-ünïcødé|名前", "89312138-3987-59c3-b66d-063a4b1dddbf" },
    };

    [Theory(DisplayName = "063b: NameGuid gives the golden id for each fixed name, and the same id as intake's NameGuid")]
    [MemberData(nameof(GoldenNames))]
    public void NameGuid_GoldenVectors_MatchIntakesHelper(string name, string expected)
    {
        DurableRunIds.NameGuid(name).Should().Be(Guid.Parse(expected));
        DurableRunIds.NameGuid(name).Should().Be(IntakeRunStore.NameGuid(name), "063c moves intake's copy here with no change in output");
    }

    [Fact(DisplayName = "063b: intake's RunIdFor is NameGuid over its own name, so the move keeps every intake run id")]
    public void NameGuid_OverIntakesRunName_IsRunIdFor() =>
        DurableRunIds.NameGuid($"intake-run|{RequestId:N}|front-door").Should().Be(IntakeRunStore.RunIdFor(RequestId, "front-door"));

    [Fact(DisplayName = "063b: a generic run id is NameGuid(durable-run|{key}|{idempotency}), stable, and distinct per key and per idempotency key")]
    public void For_IsDeterministicAndKeyed()
    {
        var id = DurableRunIds.For("contracts.export-playbook", "idem-1");

        id.Should().Be(Guid.Parse("0aaf82f9-8597-5cb0-b801-5a9ad35fe255"));
        DurableRunIds.For("contracts.export-playbook", "idem-1").Should().Be(id, "a replayed start names the same run");
        DurableRunIds.For("contracts.export-playbook", "idem-2").Should().NotBe(id);
        DurableRunIds.For("contracts.compare", "idem-1").Should().NotBe(id);
        id.Should().NotBe(IntakeRunStore.RunIdFor(RequestId, "idem-1"), "the prefix keeps generic ids apart from intake's");
    }

    [Fact(DisplayName = "063b negative: a blank key, a blank idempotency key, and a workflow key with the separator are refused")]
    public void For_RefusesAmbiguousOrBlankKeys()
    {
        FluentActions.Invoking(() => DurableRunIds.For(" ", "idem")).Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => DurableRunIds.For("wf", "")).Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => DurableRunIds.For("a|b", "c")).Should().Throw<ArgumentException>("'a|b'+'c' and 'a'+'b|c' would name one run");
        FluentActions.Invoking(() => DurableRunIds.NameGuid("")).Should().Throw<ArgumentException>();
    }

    [Fact(DisplayName = "063b: a generic run's harness key is wf:{key}; an intake harness key never reads as one")]
    public void HarnessKey_HasTheWorkflowPrefix()
    {
        DurableRunIds.HarnessKeyFor("contracts.export-playbook").Should().Be("wf:contracts.export-playbook");
        DurableRunIds.IsWorkflowHarnessKey("wf:contracts.export-playbook").Should().BeTrue();
        DurableRunIds.IsWorkflowHarnessKey("nda").Should().BeFalse();
        DurableRunIds.IsWorkflowHarnessKey(null).Should().BeFalse();
    }

    // ── Claim rules ─────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "063b: the claim lease, takeover age and heartbeat bounds are intake's values")]
    public void ClaimRules_AreIntakesValues()
    {
        DurableRunClaims.ClaimLease.Should().Be(IntakeRunStore.ClaimLease);
        DurableRunClaims.OwnerTakeoverAge.Should().Be(IntakeRunStore.OwnerTakeoverAge);
        DurableRunClaims.MinHeartbeat.Should().Be(IntakeRunStore.MinClaimHeartbeat);
        DurableRunClaims.MaxHeartbeat.Should().Be(IntakeRunStore.MaxClaimHeartbeat);
        foreach (var seconds in new[] { int.MinValue, -1, 0, 1, 4, 5, 6, 19, 20, 21, 60, int.MaxValue })
        {
            DurableRunClaims.Heartbeat(seconds).Should().Be(IntakeRunStore.ClaimHeartbeat(seconds), $"{seconds} s");
        }
    }

    [Fact(DisplayName = "063b: the same job takes a claim over after one minute, another job only after the fifteen-minute lease")]
    public void CanTakeOver_SameJobAfterTakeoverAge_OtherJobAfterLease()
    {
        var job = Guid.NewGuid();
        var at = new DateTimeOffset(2026, 12, 11, 9, 0, 0, TimeSpan.Zero);
        var held = new DurableRunClaim(DurableRunClaims.OwnerFor(job), at);
        var sameJob = DurableRunClaims.OwnerFor(job);
        var otherJob = DurableRunClaims.OwnerFor(Guid.NewGuid());

        sameJob.Should().NotBe(held.Owner, "each delivery has its own nonce");
        DurableRunClaims.JobOf(sameJob).Should().Be(job.ToString("N"));
        DurableRunClaims.CanTakeOver(held, sameJob, at + TimeSpan.FromSeconds(59)).Should().BeFalse();
        DurableRunClaims.CanTakeOver(held, sameJob, at + TimeSpan.FromMinutes(1)).Should().BeTrue();
        DurableRunClaims.CanTakeOver(held, otherJob, at + TimeSpan.FromMinutes(14)).Should().BeFalse();
        DurableRunClaims.CanTakeOver(held, otherJob, at + TimeSpan.FromMinutes(15)).Should().BeTrue();
    }

    [Fact(DisplayName = "063b: Completed, Failed and Cancelled are terminal; Pending, In progress and no status are not (intake's rule)")]
    public void IsTerminalStatus_IsIntakesRule()
    {
        foreach (var status in new int?[] { null, 0, 1, 2, 3, 4, 5 })
        {
            DurableRunClaims.IsTerminalStatus(status).Should().Be(IntakeRunStore.IsTerminalStatus(status), $"status {status}");
        }

        DurableRunClaims.IsTerminalStatus(2).Should().BeTrue();
        DurableRunClaims.IsTerminalStatus(1).Should().BeFalse();
    }

    // ── Codec ───────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "063b: the codec writes the state's own form and refuses one over the cap with intake's text, never cutting it")]
    public void Codec_WritesTheStatesOwnForm_AndRefusesOverTheCap()
    {
        var runId = Guid.NewGuid();
        var codec = new DurableRunStateCodec<TestState>((json, id) => new TestState(json ?? string.Empty), (s, id) => s.Json, maxLength: 10);

        codec.Serialize(new TestState("0123456789"), runId).Should().Be("0123456789");
        codec.Parse("abc", runId).Json.Should().Be("abc");
        codec.MaxLength.Should().Be(10);
        FluentActions.Invoking(() => codec.Serialize(new TestState("01234567890"), runId))
            .Should().Throw<InvalidOperationException>().WithMessage("The run state is 11 characters; the column holds 10.");
        FluentActions.Invoking(() => new DurableRunStateCodec<TestState>((j, _) => new TestState(j!), (s, _) => s.Json, 0))
            .Should().Throw<ArgumentOutOfRangeException>();
    }

    private sealed class TestState(string json) : IDurableRunState
    {
        public string Json { get; } = json;
        public DurableRunClaim? Claim { get; set; }
        public DurableRunHold? Held { get; set; }
        public DurableRunAwaiting? Awaiting { get; set; }
        public IDictionary<string, string> Markers { get; } = new Dictionary<string, string>(StringComparer.Ordinal);
        public IReadOnlyList<string> Completed { get; } = [];
        public IReadOnlyCollection<string> Steps { get; } = [];
        public IReadOnlyDictionary<string, int> DispatchAttempts { get; } = new Dictionary<string, int>();
        public bool HasStepResult(string step) => false;
    }
}
