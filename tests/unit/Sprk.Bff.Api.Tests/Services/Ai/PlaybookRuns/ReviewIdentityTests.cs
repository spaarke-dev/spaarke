using System.Security.Cryptography;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.PlaybookRuns;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Ai.PlaybookRuns;

/// <summary>
/// specialist-legal-agents-contracts-r2 task 012: <see cref="HeaderHasher"/> and <see cref="ReviewIdentityService"/> over the REAL
/// <see cref="PlaybookRunRecordStore"/> and a hand-written in-memory Dataverse (the store's IGenericEntityService seam, ADR-038). Data is
/// synthetic.
///
/// In scope: the same header value hashes identically across hasher instances (a restart) and differently under another key or another
/// header; an absent header is absent; no key means no hash and never an unkeyed one; one review is one run row carrying the new columns;
/// a row that cannot be written gives no identity and runs no gated side effect; a held gate decision runs nothing; an issued review id
/// and route code verify, and an invented, replayed (other conversation, other caller), stale or forged one does not; no raw
/// X-Microsoft-AI-* value reaches a row or a log.
/// </summary>
public class ReviewIdentityTests
{
    private const string ConversationRaw = "conv-RAW-7b0e4d2a-synthetic";
    private const string OtherConversationRaw = "conv-RAW-other-synthetic";
    private const string AgentRaw = "agent-RAW-91c3-synthetic";

    private static readonly Guid CallerUser = Guid.Parse("21000000-0000-4000-8000-0000000000a1");
    private static readonly Guid CallerOid = Guid.Parse("11000000-0000-4000-8000-0000000000a1");
    private static readonly Guid OtherUser = Guid.Parse("21000000-0000-4000-8000-0000000000b2");
    private static readonly Guid OtherOid = Guid.Parse("11000000-0000-4000-8000-0000000000b2");
    private static readonly Guid ProfileVersion = Guid.Parse("51000000-0000-4000-8000-000000000001");
    private static readonly string ProfileHash = "sha256:" + new string('a', 64);
    private static readonly byte[] Key = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();

    // =========================================================================================
    // HeaderHasher
    // =========================================================================================

    [Fact]
    public void Hash_SameValueAndKey_IsIdenticalAcrossInstances()
    {
        var first = new HeaderHasher(Key, NullLogger<HeaderHasher>.Instance);
        var afterRestart = new HeaderHasher(Key.ToArray(), NullLogger<HeaderHasher>.Instance);

        var a = first.Hash(HeaderHasher.ConversationIdHeader, ConversationRaw);
        var b = afterRestart.Hash(HeaderHasher.ConversationIdHeader, ConversationRaw);

        a.State.Should().Be(HeaderHashState.Hashed);
        a.Should().Be(b);
        a.Value.Should().MatchRegex("^h1:[0-9a-f]{64}$").And.NotContain(ConversationRaw);
    }

    [Fact]
    public void Hash_FromConfiguration_MatchesTheSameKeyBytes()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [HeaderHasher.KeyConfigKey] = Convert.ToBase64String(Key) })
            .Build();

        var fromConfig = new HeaderHasher(configuration, NullLogger<HeaderHasher>.Instance);

        fromConfig.IsConfigured.Should().BeTrue();
        fromConfig.Hash(HeaderHasher.ConversationIdHeader, ConversationRaw)
            .Should().Be(new HeaderHasher(Key, NullLogger<HeaderHasher>.Instance).Hash(HeaderHasher.ConversationIdHeader, ConversationRaw));
    }

    [Fact]
    public void Hash_AnotherKey_GivesAnotherHash()
    {
        var other = RandomNumberGenerator.GetBytes(32);

        new HeaderHasher(Key, NullLogger<HeaderHasher>.Instance).Hash(HeaderHasher.ConversationIdHeader, ConversationRaw)
            .Should().NotBe(new HeaderHasher(other, NullLogger<HeaderHasher>.Instance).Hash(HeaderHasher.ConversationIdHeader, ConversationRaw));
    }

    [Fact]
    public void Hash_SameValueInTheTwoHeaders_GivesDifferentHashes()
    {
        var hasher = new HeaderHasher(Key, NullLogger<HeaderHasher>.Instance);

        hasher.Hash(HeaderHasher.ConversationIdHeader, "same-id").Value
            .Should().NotBe(hasher.Hash(HeaderHasher.AgentIdHeader, "same-id").Value);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Hash_AbsentValue_IsAbsent(string? raw)
    {
        new HeaderHasher(Key, NullLogger<HeaderHasher>.Instance).Hash(HeaderHasher.AgentIdHeader, raw).Should().Be(HeaderHash.Absent);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(16)]
    public void Hash_NoUsableKey_IsUnavailableNeverAnUnkeyedHash(int? keyLength)
    {
        var logs = new ListLogger<HeaderHasher>();
        var hasher = new HeaderHasher(keyLength is { } n ? new byte[n] : null, logs);

        var first = hasher.Hash(HeaderHasher.ConversationIdHeader, ConversationRaw);
        var second = hasher.Hash(HeaderHasher.ConversationIdHeader, ConversationRaw);

        hasher.IsConfigured.Should().BeFalse();
        first.Should().Be(HeaderHash.Unavailable);
        second.Should().Be(HeaderHash.Unavailable);
        logs.Messages.Should().ContainSingle(m => m.Contains("header_hash_key_missing"));
        logs.Messages.Should().NotContain(m => m.Contains(ConversationRaw));
    }

    [Fact]
    public void HashRequest_AgentHeaderMissing_RecordsAgentAsAbsent()
    {
        var headers = new HeaderDictionary { [HeaderHasher.ConversationIdHeader] = ConversationRaw };

        var hashes = new HeaderHasher(Key, NullLogger<HeaderHasher>.Instance).HashRequest(headers);

        hashes.Conversation.State.Should().Be(HeaderHashState.Hashed);
        hashes.Agent.Should().Be(HeaderHash.Absent);
    }

    // =========================================================================================
    // Issue: one review is one row with the new columns
    // =========================================================================================

    [Fact]
    public async Task IssueAsync_WritesOneRowWithTheReviewColumns()
    {
        var rig = new Rig();

        var issue = await rig.Service.IssueAsync(rig.Start(agent: AgentRaw), CancellationToken.None);

        issue.IsIssued.Should().BeTrue();
        var row = rig.Data.Runs.Should().ContainSingle().Subject;
        row.Id.Should().Be(issue.Identity!.RunId);
        row.GetAttributeValue<EntityReference>("sprk_profileversion").Should().Be(new EntityReference("sprk_agentprofileversion", ProfileVersion));
        row.GetAttributeValue<string>("sprk_profilehash").Should().Be(ProfileHash);
        row.GetAttributeValue<string>("sprk_routecode").Should().Be(issue.Identity.RouteCode).And.MatchRegex("^SPK-C-[0-9A-HJKMNP-TV-Z]{4}$");
        row.GetAttributeValue<string>("sprk_reviewref").Should().Be(issue.Identity.ReviewRef).And.Be("spk-rv-" + issue.Identity.RunId.ToString("N"));
        row.GetAttributeValue<string>("sprk_conversationhash").Should().Be(rig.Hasher.Hash(HeaderHasher.ConversationIdHeader, ConversationRaw).Value);
        row.GetAttributeValue<string>("sprk_agenthash").Should().Be(rig.Hasher.Hash(HeaderHasher.AgentIdHeader, AgentRaw).Value);
        row.GetAttributeValue<EntityReference>("sprk_triggeredby").Id.Should().Be(CallerUser);
        issue.Identity.RouteCodeDisplay.Should().Be("⟨" + issue.Identity.RouteCode.Replace('-', '·') + "⟩");
    }

    [Fact]
    public async Task IssueAsync_NoAgentHeader_LeavesTheAgentColumnEmpty()
    {
        var rig = new Rig();

        await rig.Service.IssueAsync(rig.Start(agent: null), CancellationToken.None);

        rig.Data.Runs.Single().Contains("sprk_agenthash").Should().BeFalse();
    }

    [Fact]
    public async Task IssueGateAndComplete_StayOneRowAndKeepTheGateDecision()
    {
        var rig = new Rig();
        var identity = (await rig.Service.IssueAsync(rig.Start(), CancellationToken.None)).Identity!;

        await rig.Service.RunGatedAsync(identity, GateOutcome.Execute, _ => Task.FromResult(1), CancellationToken.None);
        (await rig.Service.CompleteAsync(identity, PlaybookRunState.Completed, null, CancellationToken.None)).Should().BeTrue();

        var row = rig.Data.Runs.Should().ContainSingle().Subject;
        row.GetAttributeValue<string>("sprk_gatedecision").Should().Be("Execute");
        row.GetAttributeValue<OptionSetValue>("sprk_status").Value.Should().Be(PlaybookRunRecordStore.ToRunOption(PlaybookRunState.Completed));
    }

    [Fact]
    public async Task IssueAsync_RowWriteFails_GivesNoIdentity()
    {
        var rig = new Rig();
        rig.Data.FailWrites = true;

        var issue = await rig.Service.IssueAsync(rig.Start(), CancellationToken.None);

        issue.IsIssued.Should().BeFalse();
        issue.FailureCode.Should().Be(ReviewIdentityCodes.RunRecordUnavailable);
    }

    // =========================================================================================
    // Fail closed: a gated side effect runs only after its row write
    // =========================================================================================

    [Fact]
    public async Task RunGatedAsync_GateDecisionWriteFails_SideEffectDoesNotRun()
    {
        var rig = new Rig();
        var identity = (await rig.Service.IssueAsync(rig.Start(), CancellationToken.None)).Identity!;
        rig.Data.FailWrites = true;
        var ran = false;

        var result = await rig.Service.RunGatedAsync(identity, GateOutcome.Execute, _ => { ran = true; return Task.FromResult(1); }, CancellationToken.None);

        ran.Should().BeFalse();
        result.Ran.Should().BeFalse();
        result.NotRunCode.Should().Be(ReviewIdentityCodes.RunRecordUnavailable);
    }

    [Theory]
    [InlineData(GateOutcome.ConfirmDialog)]
    [InlineData(GateOutcome.Elicit)]
    [InlineData(GateOutcome.HonestBlock)]
    [InlineData((GateOutcome)99)]
    public async Task RunGatedAsync_DecisionThatIsNotExecute_SideEffectDoesNotRun(GateOutcome decision)
    {
        var rig = new Rig();
        var identity = (await rig.Service.IssueAsync(rig.Start(), CancellationToken.None)).Identity!;
        var ran = false;

        var result = await rig.Service.RunGatedAsync(identity, decision, _ => { ran = true; return Task.FromResult(1); }, CancellationToken.None);

        ran.Should().BeFalse();
        result.NotRunCode.Should().Be(ReviewIdentityCodes.GateHeld);
    }

    [Theory]
    [InlineData(GateOutcome.Execute)]
    [InlineData(GateOutcome.ExecuteWithUndo)]
    public async Task RunGatedAsync_ExecuteDecisionAndRowWritten_RunsTheSideEffect(GateOutcome decision)
    {
        var rig = new Rig();
        var identity = (await rig.Service.IssueAsync(rig.Start(), CancellationToken.None)).Identity!;

        var result = await rig.Service.RunGatedAsync(identity, decision, _ => Task.FromResult(42), CancellationToken.None);

        result.Ran.Should().BeTrue();
        result.Value.Should().Be(42);
        rig.Data.Runs.Single().GetAttributeValue<string>("sprk_gatedecision").Should().Be(decision.ToString());
    }

    [Fact]
    public async Task CompleteAsync_WriteFails_ReturnsFalseAndDoesNotThrow()
    {
        var rig = new Rig();
        var identity = (await rig.Service.IssueAsync(rig.Start(), CancellationToken.None)).Identity!;
        rig.Data.FailWrites = true;

        (await rig.Service.CompleteAsync(identity, PlaybookRunState.Failed, "X", CancellationToken.None)).Should().BeFalse();
    }

    // =========================================================================================
    // Verify by lookup
    // =========================================================================================

    [Fact]
    public async Task VerifyAsync_IssuedRouteCodeInAnyAcceptedForm_IsValid()
    {
        var rig = new Rig();
        var identity = (await rig.Service.IssueAsync(rig.Start(), CancellationToken.None)).Identity!;
        var suffix = identity.RouteCode["SPK-C-".Length..];

        foreach (var form in new[]
                 {
                     identity.RouteCodeDisplay, identity.RouteCode, $"SPK·C·{suffix}", $"spk-c-{suffix.ToLowerInvariant()}", $"SPK C {suffix}",
                     $"〈SPK∙C∙{suffix}〉", $"<SPK–C–{suffix}>", $"[SPK・C・{suffix}]",
                 })
        {
            var result = await rig.Service.VerifyAsync(form, rig.Check(), CancellationToken.None);
            result.IsValid.Should().BeTrue(form);
            result.RunId.Should().Be(identity.RunId);
        }
    }

    [Fact]
    public async Task VerifyAsync_IssuedReviewId_IsValid()
    {
        var rig = new Rig();
        var identity = (await rig.Service.IssueAsync(rig.Start(), CancellationToken.None)).Identity!;

        (await rig.Service.VerifyAsync(identity.ReviewRef, rig.Check(), CancellationToken.None)).IsValid.Should().BeTrue();
    }

    [Fact]
    public async Task VerifyAsync_InventedRouteCode_IsNotFound()
    {
        var rig = new Rig();
        var identity = (await rig.Service.IssueAsync(rig.Start(), CancellationToken.None)).Identity!;
        var invented = Enumerable.Range(0, 64)
            .Select(_ => ReviewIdentityService.DeriveRouteCode(Guid.NewGuid()))
            .First(code => code != identity.RouteCode);

        var result = await rig.Service.VerifyAsync(invented, rig.Check(), CancellationToken.None);

        result.IsValid.Should().BeFalse();
        result.FailureCode.Should().Be(ReviewIdentityCodes.NotFound);
    }

    [Fact]
    public async Task VerifyAsync_InventedReviewId_IsNotFound()
    {
        var rig = new Rig();
        await rig.Service.IssueAsync(rig.Start(), CancellationToken.None);

        var result = await rig.Service.VerifyAsync("spk-rv-" + Guid.NewGuid().ToString("N"), rig.Check(), CancellationToken.None);

        result.FailureCode.Should().Be(ReviewIdentityCodes.NotFound);
    }

    [Fact]
    public async Task VerifyAsync_ReviewIdOfARunThatIsNotAReview_IsNotFound()
    {
        var rig = new Rig();
        var otherRun = Guid.NewGuid();
        rig.Data.AddRun(new Entity("sprk_playbookrun", otherRun)
        {
            ["sprk_triggeredby"] = new EntityReference("systemuser", CallerUser),
            ["sprk_startedon"] = rig.Time.GetUtcNow().UtcDateTime,
        });

        var result = await rig.Service.VerifyAsync("spk-rv-" + otherRun.ToString("N"), rig.Check(), CancellationToken.None);

        result.FailureCode.Should().Be(ReviewIdentityCodes.NotFound);
    }

    [Fact]
    public async Task VerifyAsync_RouteCodeWrittenOnARowItWasNotDerivedFrom_IsNotFound()
    {
        var rig = new Rig();
        var identity = (await rig.Service.IssueAsync(rig.Start(), CancellationToken.None)).Identity!;
        rig.Data.AddRun(new Entity("sprk_playbookrun", Guid.NewGuid())
        {
            ["sprk_routecode"] = "SPK-C-ZZZZ",
            ["sprk_conversationhash"] = identity.Record.ConversationHash,
            ["sprk_triggeredby"] = new EntityReference("systemuser", CallerUser),
            ["sprk_startedon"] = rig.Time.GetUtcNow().UtcDateTime,
        });

        var result = await rig.Service.VerifyAsync("SPK-C-ZZZZ", rig.Check(), CancellationToken.None);

        result.IsValid.Should().BeFalse("a code is valid only on the run it was derived from");
    }

    [Fact]
    public async Task Store_RouteCodeLookup_FindsTheCallersRowBehindTenNewerRowsOfOtherCallers_InOneCall()
    {
        var rig = new Rig();
        var now = rig.Time.GetUtcNow().UtcDateTime;
        var mine = Guid.NewGuid();
        rig.Data.AddRun(ReviewRow(mine, CallerUser, "SPK-C-ABCD", now.AddMinutes(-30)));
        for (var i = 0; i < 11; i++)
        {
            rig.Data.AddRun(ReviewRow(Guid.NewGuid(), OtherUser, "SPK-C-ABCD", now.AddMinutes(-i)));
        }

        var found = await rig.Store.FindOwnedReviewRunsByRouteCodeAsync("SPK-C-ABCD", CallerOid.ToString("D"), CancellationToken.None);

        found.Select(r => r.RunId).Should().Equal(mine);
        rig.Data.Queries.Should().ContainSingle("the owner rule runs inside the one query, with no per-row user read")
            .Which.EntityName.Should().Be("sprk_playbookrun");
    }

    [Fact]
    public async Task Store_ConversationLookup_FindsTheCallersRowBehindTenNewerRowsOfOtherCallers()
    {
        var rig = new Rig();
        var now = rig.Time.GetUtcNow().UtcDateTime;
        var mine = Guid.NewGuid();
        rig.Data.AddRun(ReviewRow(mine, CallerUser, "SPK-C-AAAA", now.AddMinutes(-30), conversationHash: "h1:chat"));
        for (var i = 0; i < 11; i++)
        {
            rig.Data.AddRun(ReviewRow(Guid.NewGuid(), OtherUser, "SPK-C-BBBB", now.AddMinutes(-i), conversationHash: "h1:chat"));
        }

        var found = await rig.Store.FindOwnedReviewRunsInConversationAsync(
            "h1:chat", CallerOid.ToString("D"), rig.Time.GetUtcNow(), CancellationToken.None);

        found.Select(r => r.RunId).Should().Equal(mine);
    }

    [Fact]
    public async Task Store_GetOwnedReviewRun_OfAnOrdinaryRun_IsNull()
    {
        var rig = new Rig();
        var ordinary = Guid.NewGuid();
        rig.Data.AddRun(new Entity("sprk_playbookrun", ordinary)
        {
            ["sprk_triggeredby"] = new EntityReference("systemuser", CallerUser),
            ["sprk_startedon"] = rig.Time.GetUtcNow().UtcDateTime,
        });

        var run = await rig.Store.GetOwnedReviewRunAsync(ordinary, CallerOid.ToString("D"), CancellationToken.None);

        run.Should().BeNull("a run with no review ref is not a review run");
    }

    [Fact]
    public async Task Store_ReviewReads_WithANonGuidCaller_ReadNothing()
    {
        var rig = new Rig();
        var identity = (await rig.Service.IssueAsync(rig.Start(), CancellationToken.None)).Identity!;
        rig.Data.Queries.Clear();

        (await rig.Store.GetOwnedReviewRunAsync(identity.RunId, "not-a-guid", CancellationToken.None)).Should().BeNull();
        (await rig.Store.FindOwnedReviewRunsByRouteCodeAsync(identity.RouteCode, "", CancellationToken.None)).Should().BeEmpty();
        rig.Data.Queries.Should().BeEmpty();
    }

    [Theory]
    [InlineData(nameof(PlaybookRunRecord.RouteCode), 51)]
    [InlineData(nameof(PlaybookRunRecord.ReviewRef), 101)]
    [InlineData(nameof(PlaybookRunRecord.ConversationHash), 129)]
    [InlineData(nameof(PlaybookRunRecord.AgentHash), 129)]
    [InlineData(nameof(PlaybookRunRecord.ProfileHash), 129)]
    public async Task Store_OverLengthIdentityValue_IsRefusedNotTruncated(string member, int length)
    {
        var rig = new Rig();
        var value = new string('x', length - 3) + "end";
        var run = new PlaybookRunRecord
        {
            RunId = Guid.NewGuid(),
            Kind = PlaybookRunKind.Prompted,
            State = PlaybookRunState.Running,
            StartedAt = rig.Time.GetUtcNow(),
            TriggeredBy = CallerUser,
            RouteCode = member == nameof(PlaybookRunRecord.RouteCode) ? value : null,
            ReviewRef = member == nameof(PlaybookRunRecord.ReviewRef) ? value : null,
            ConversationHash = member == nameof(PlaybookRunRecord.ConversationHash) ? value : null,
            AgentHash = member == nameof(PlaybookRunRecord.AgentHash) ? value : null,
            ProfileHash = member == nameof(PlaybookRunRecord.ProfileHash) ? value : null,
        };

        var write = () => rig.Store.WriteRunAsync(run, CancellationToken.None);

        (await write.Should().ThrowAsync<ArgumentException>()).Which.Message.Should().NotContain(value);
        rig.Data.Runs.Should().BeEmpty("nothing is written when an identity value is too long");
    }

    [Fact]
    public async Task Store_GateDecision_IsStillTruncated()
    {
        var rig = new Rig();
        var identity = (await rig.Service.IssueAsync(rig.Start(), CancellationToken.None)).Identity!;
        var run = identity.Record with { GateDecision = new string('g', 150) };

        await rig.Store.WriteRunAsync(run, CancellationToken.None);

        rig.Data.Runs.Single()["sprk_gatedecision"].Should().BeOfType<string>().Which.Length.Should().Be(100);
    }

    private static Entity ReviewRow(Guid runId, Guid startedBy, string routeCode, DateTime startedOn, string? conversationHash = null) =>
        new("sprk_playbookrun", runId)
        {
            ["sprk_routecode"] = routeCode,
            ["sprk_reviewref"] = "spk-rv-" + runId.ToString("N"),
            ["sprk_conversationhash"] = conversationHash ?? "h1:other",
            ["sprk_triggeredby"] = new EntityReference("systemuser", startedBy),
            ["sprk_startedon"] = startedOn,
        };

    [Fact]
    public async Task VerifyAsync_CodeReplayedInAnotherConversation_IsAConversationMismatch()
    {
        var rig = new Rig();
        var identity = (await rig.Service.IssueAsync(rig.Start(), CancellationToken.None)).Identity!;

        var result = await rig.Service.VerifyAsync(identity.RouteCode, rig.Check(conversation: OtherConversationRaw), CancellationToken.None);

        result.FailureCode.Should().Be(ReviewIdentityCodes.ConversationMismatch);
    }

    [Fact]
    public async Task VerifyAsync_CodePresentedByAnotherCaller_IsNotFound()
    {
        var rig = new Rig();
        var identity = (await rig.Service.IssueAsync(rig.Start(), CancellationToken.None)).Identity!;

        var byCode = await rig.Service.VerifyAsync(identity.RouteCode, rig.Check(callerOid: OtherOid), CancellationToken.None);
        var byId = await rig.Service.VerifyAsync(identity.ReviewRef, rig.Check(callerOid: OtherOid), CancellationToken.None);

        byCode.FailureCode.Should().Be(ReviewIdentityCodes.NotFound);
        byId.FailureCode.Should().Be(ReviewIdentityCodes.NotFound);
    }

    /// <summary>Issue #1576: a disabled systemuser keeps its oid, so the owner join also requires an enabled user (fail closed).</summary>
    [Fact]
    public async Task VerifyAsync_WhenTheStartersSystemUserIsDisabled_IsNotFound()
    {
        var rig = new Rig();
        var identity = (await rig.Service.IssueAsync(rig.Start(), CancellationToken.None)).Identity!;
        rig.Data.DisableUser(CallerUser);

        var byCode = await rig.Service.VerifyAsync(identity.RouteCode, rig.Check(), CancellationToken.None);
        var byId = await rig.Service.VerifyAsync(identity.ReviewRef, rig.Check(), CancellationToken.None);

        byCode.FailureCode.Should().Be(ReviewIdentityCodes.NotFound);
        byId.FailureCode.Should().Be(ReviewIdentityCodes.NotFound);
    }

    [Fact]
    public async Task VerifyAsync_CodeRepeatedLaterFromChatHistory_IsStale()
    {
        var rig = new Rig();
        var identity = (await rig.Service.IssueAsync(rig.Start(), CancellationToken.None)).Identity!;
        rig.Time.Advance(ReviewIdentityService.DefaultMaxAge + TimeSpan.FromSeconds(1));

        var result = await rig.Service.VerifyAsync(identity.RouteCodeDisplay, rig.Check(), CancellationToken.None);

        result.FailureCode.Should().Be(ReviewIdentityCodes.Stale);
    }

    [Fact]
    public async Task VerifyAsync_OlderRunsCodeRepeatedAfterANewerReviewInTheSameChat_IsStale()
    {
        var rig = new Rig();
        var older = (await rig.Service.IssueAsync(rig.Start(), CancellationToken.None)).Identity!;
        rig.Time.Advance(TimeSpan.FromMinutes(1));
        var newer = (await rig.Service.IssueAsync(rig.Start(), CancellationToken.None)).Identity!;
        rig.Time.Advance(TimeSpan.FromSeconds(20));

        var olderResult = await rig.Service.VerifyAsync(older.RouteCodeDisplay, rig.Check(), CancellationToken.None);
        var newerResult = await rig.Service.VerifyAsync(newer.RouteCodeDisplay, rig.Check(), CancellationToken.None);

        olderResult.FailureCode.Should().Be(ReviewIdentityCodes.Stale, "a reply belongs to the newest review run of the chat");
        newerResult.IsValid.Should().BeTrue();
    }

    [Fact]
    public async Task VerifyAsync_LongRunCheckedSoonAfterItCompleted_IsValid()
    {
        var rig = new Rig();
        var identity = (await rig.Service.IssueAsync(rig.Start(), CancellationToken.None)).Identity!;
        rig.Time.Advance(TimeSpan.FromMinutes(20));
        await rig.Service.CompleteAsync(identity, PlaybookRunState.Completed, null, CancellationToken.None);
        rig.Time.Advance(TimeSpan.FromMinutes(1));

        (await rig.Service.VerifyAsync(identity.RouteCode, rig.Check(), CancellationToken.None)).IsValid
            .Should().BeTrue("freshness is measured from the run's completion");
    }

    [Fact]
    public async Task VerifyAsync_ReplyTimeWithinClockSkewBeforeTheRun_IsValid()
    {
        var rig = new Rig();
        var identity = (await rig.Service.IssueAsync(rig.Start(), CancellationToken.None)).Identity!;

        var result = await rig.Service.VerifyAsync(
            identity.RouteCode, rig.Check() with { AsOf = rig.Time.GetUtcNow() - TimeSpan.FromSeconds(10) }, CancellationToken.None);

        result.IsValid.Should().BeTrue();
    }

    [Fact]
    public async Task IssueWithoutKey_RecordsTheUnavailableMarkerAndNeverVerifiesWithoutAHeader()
    {
        var rig = new Rig(noKey: true);
        var identity = (await rig.Service.IssueAsync(rig.Start(agent: AgentRaw), CancellationToken.None)).Identity!;

        var row = rig.Data.Runs.Single();
        row.GetAttributeValue<string>("sprk_conversationhash").Should().Be(HeaderHasher.UnavailableMarker);
        row.GetAttributeValue<string>("sprk_agenthash").Should().Be(HeaderHasher.UnavailableMarker, "a sent header is not recorded as absent");

        var noHeader = await rig.Service.VerifyAsync(
            identity.RouteCode, new ReviewCheckContext(CallerOid.ToString("D"), HeaderHash.Absent, rig.Time.GetUtcNow()), CancellationToken.None);
        noHeader.IsValid.Should().BeFalse();
        noHeader.FailureCode.Should().Be(ReviewIdentityCodes.ConversationMismatch);
    }

    [Fact]
    public async Task VerifyAsync_ReplyDatedBeforeTheRun_IsStale()
    {
        var rig = new Rig();
        var identity = (await rig.Service.IssueAsync(rig.Start(), CancellationToken.None)).Identity!;

        var result = await rig.Service.VerifyAsync(
            identity.RouteCode, rig.Check() with { AsOf = rig.Time.GetUtcNow() - TimeSpan.FromMinutes(1) }, CancellationToken.None);

        result.FailureCode.Should().Be(ReviewIdentityCodes.Stale);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("SPK-C-7F2")]
    [InlineData("SPK-C-7F2KX")]
    [InlineData("SPK-D-7F2K")]
    [InlineData("SPK-C-7F2U")]
    [InlineData("spk-rv-nothex")]
    [InlineData("a Spaarke review")]
    public async Task VerifyAsync_Malformed_IsMalformed(string? presented)
    {
        var rig = new Rig();

        (await rig.Service.VerifyAsync(presented, rig.Check(), CancellationToken.None)).FailureCode.Should().Be(ReviewIdentityCodes.Malformed);
    }

    [Fact]
    public async Task VerifyAsync_NoHashKeyForTheCurrentConversation_IsUnverifiable()
    {
        var rig = new Rig();
        var identity = (await rig.Service.IssueAsync(rig.Start(), CancellationToken.None)).Identity!;

        var result = await rig.Service.VerifyAsync(identity.RouteCode, rig.Check() with { Conversation = HeaderHash.Unavailable }, CancellationToken.None);

        result.FailureCode.Should().Be(ReviewIdentityCodes.ConversationUnverifiable);
    }

    [Fact]
    public async Task VerifyAsync_StoreFails_IsLookupFailedNotValid()
    {
        var rig = new Rig();
        var identity = (await rig.Service.IssueAsync(rig.Start(), CancellationToken.None)).Identity!;
        rig.Data.FailReads = true;

        var result = await rig.Service.VerifyAsync(identity.RouteCode, rig.Check(), CancellationToken.None);

        result.IsValid.Should().BeFalse();
        result.FailureCode.Should().Be(ReviewIdentityCodes.LookupFailed);
    }

    // =========================================================================================
    // NFR-02: no raw header value in rows or logs
    // =========================================================================================

    [Fact]
    public async Task FullFlow_NoRawHeaderValueInAnyRowOrLog()
    {
        var logs = new ListLogger<ReviewIdentityService>();
        var hasherLogs = new ListLogger<HeaderHasher>();
        var rig = new Rig(logs, hasherLogs);

        var identity = (await rig.Service.IssueAsync(rig.Start(agent: AgentRaw), CancellationToken.None)).Identity!;
        await rig.Service.RunGatedAsync(identity, GateOutcome.Execute, _ => Task.FromResult(0), CancellationToken.None);
        await rig.Service.CompleteAsync(identity, PlaybookRunState.Completed, null, CancellationToken.None);
        await rig.Service.VerifyAsync(identity.RouteCode, rig.Check(), CancellationToken.None);
        rig.Data.FailWrites = true;
        await rig.Service.IssueAsync(rig.Start(agent: AgentRaw), CancellationToken.None);

        var rowText = string.Join("|", rig.Data.Runs.SelectMany(r => r.Attributes.Select(a => a.Value?.ToString())));
        foreach (var raw in new[] { ConversationRaw, AgentRaw })
        {
            rowText.Should().NotContain(raw);
            logs.Messages.Concat(hasherLogs.Messages).Should().NotContain(m => m.Contains(raw));
        }
    }

    [Fact]
    public void DeriveRouteCode_IsDeterministicAndInTheCrockfordAlphabet()
    {
        var runId = Guid.Parse("0f1e2d3c-4b5a-4968-8776-a5b4c3d2e1f0");

        ReviewIdentityService.DeriveRouteCode(runId).Should().Be(ReviewIdentityService.DeriveRouteCode(runId));
        ReviewIdentityService.DeriveRouteCode(runId).Should().MatchRegex("^SPK-C-[0-9A-HJKMNP-TV-Z]{4}$");
        ReviewIdentityService.TryNormalizeRouteCode("⟨spk·c·o1il⟩").Should().Be("SPK-C-0111");
    }

    // =========================================================================================
    // Rig
    // =========================================================================================

    private sealed class Rig
    {
        public Rig(ILogger<ReviewIdentityService>? logger = null, ILogger<HeaderHasher>? hasherLogger = null, bool noKey = false)
        {
            Data.AddUser(CallerUser, CallerOid);
            Data.AddUser(OtherUser, OtherOid);
            Hasher = new HeaderHasher(noKey ? null : Key, hasherLogger ?? NullLogger<HeaderHasher>.Instance);
            Store = new PlaybookRunRecordStore(Data.Service);
            Service = new ReviewIdentityService(Store, logger ?? NullLogger<ReviewIdentityService>.Instance, Time);
        }

        public RunDataverse Data { get; } = new();

        public PlaybookRunRecordStore Store { get; }

        public FakeTimeProvider Time { get; } = new(new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero));

        public HeaderHasher Hasher { get; }

        public ReviewIdentityService Service { get; }

        public ReviewRunStart Start(string? agent = null) => new()
        {
            TriggeredBy = CallerUser,
            ActionId = Guid.Parse("61000000-0000-4000-8000-000000000001"),
            ProfileVersionId = ProfileVersion,
            ProfileHash = ProfileHash,
            Headers = Hasher.HashRequest(Headers(ConversationRaw, agent)),
        };

        public ReviewCheckContext Check(string conversation = ConversationRaw, Guid? callerOid = null) =>
            new((callerOid ?? CallerOid).ToString("D"), Hasher.Hash(HeaderHasher.ConversationIdHeader, conversation), Time.GetUtcNow());

        private static HeaderDictionary Headers(string conversation, string? agent)
        {
            var headers = new HeaderDictionary { [HeaderHasher.ConversationIdHeader] = conversation };
            if (agent is not null)
            {
                headers[HeaderHasher.AgentIdHeader] = agent;
            }

            return headers;
        }
    }

    /// <summary>
    /// An in-memory Dataverse for <c>sprk_playbookrun</c> and <c>systemuser</c>: upsert merges the written columns into the row (as
    /// Dataverse does), and a query is answered by its Equal conditions and column set.
    /// </summary>
    private sealed class RunDataverse
    {
        private readonly Dictionary<Guid, Entity> _runs = [];
        private readonly Dictionary<Guid, Guid> _userOids = [];
        private readonly HashSet<Guid> _disabledUsers = [];

        public RunDataverse()
        {
            var mock = new Mock<IGenericEntityService>();
            mock.Setup(d => d.UpsertAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((Entity entity, CancellationToken _) => Upsert(entity));
            mock.Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((QueryExpression query, CancellationToken _) => Query(query));
            Service = mock.Object;
        }

        public IGenericEntityService Service { get; }

        public bool FailWrites { get; set; }

        public bool FailReads { get; set; }

        public IReadOnlyList<Entity> Runs => _runs.Values.ToList();

        public void AddUser(Guid systemUserId, Guid oid) => _userOids[systemUserId] = oid;

        public void DisableUser(Guid systemUserId) => _disabledUsers.Add(systemUserId);

        public void AddRun(Entity row) => _runs[row.Id] = row;

        private (Guid, bool) Upsert(Entity entity)
        {
            if (FailWrites)
            {
                throw new InvalidOperationException("synthetic write failure");
            }

            var created = !_runs.TryGetValue(entity.Id, out var row);
            row ??= new Entity(entity.LogicalName, entity.Id);
            foreach (var attribute in entity.Attributes)
            {
                row[attribute.Key] = attribute.Value;
            }

            _runs[entity.Id] = row;
            return (entity.Id, created);
        }

        private EntityCollection Query(QueryExpression query)
        {
            if (FailReads)
            {
                throw new InvalidOperationException("synthetic read failure");
            }

            Queries.Add(query);
            if (query.EntityName == "systemuser")
            {
                var id = (Guid)query.Criteria.Conditions.Single(c => c.AttributeName == "systemuserid").Values[0];
                return new EntityCollection(_userOids.TryGetValue(id, out var oid)
                    ? [new Entity("systemuser", id) { ["azureactivedirectoryobjectid"] = oid }]
                    : []);
            }

            var matches = _runs.Values.Where(r => query.Criteria.Conditions.All(c => Matches(r, c)) && JoinsStarter(r, query));
            if (query.Orders.SingleOrDefault() is { } order)
            {
                matches = order.OrderType == OrderType.Descending
                    ? matches.OrderByDescending(r => r.GetAttributeValue<DateTime?>(order.AttributeName))
                    : matches.OrderBy(r => r.GetAttributeValue<DateTime?>(order.AttributeName));
            }

            return new EntityCollection(matches.Take(query.TopCount ?? int.MaxValue).Select(r => Project(r, query)).ToList());
        }

        /// <summary>Every query the store sent, run rows and system users alike.</summary>
        public List<QueryExpression> Queries { get; } = [];

        /// <summary>An inner join from <c>sprk_triggeredby</c> to <c>systemuser</c>, filtered by its Equal link criteria.</summary>
        private bool JoinsStarter(Entity row, QueryExpression query)
        {
            foreach (var link in query.LinkEntities)
            {
                if (link.LinkToEntityName != "systemuser" || link.LinkFromAttributeName != "sprk_triggeredby"
                    || link.JoinOperator != JoinOperator.Inner)
                {
                    throw new NotSupportedException("The in-memory Dataverse joins only sprk_triggeredby to systemuser.");
                }

                if (row.GetAttributeValue<EntityReference>("sprk_triggeredby") is not { } user
                    || !_userOids.TryGetValue(user.Id, out var oid)
                    || !link.LinkCriteria.Conditions.All(c => c.Operator == ConditionOperator.Equal && c.AttributeName switch
                    {
                        "azureactivedirectoryobjectid" => Equals(oid, c.Values[0]),
                        "isdisabled" => Equals(_disabledUsers.Contains(user.Id), c.Values[0]),
                        _ => throw new NotSupportedException($"The in-memory Dataverse does not join on {c.AttributeName}."),
                    }))
                {
                    return false;
                }
            }

            return true;
        }

        private static bool Matches(Entity row, ConditionExpression condition)
        {
            if (condition.AttributeName == "sprk_playbookrunid")
            {
                return condition.Operator == ConditionOperator.Equal && row.Id.Equals(condition.Values[0]);
            }

            var value = row.Contains(condition.AttributeName) ? row[condition.AttributeName] : null;
            return condition.Operator switch
            {
                ConditionOperator.Equal => value is not null && Equals(value, condition.Values[0]),
                ConditionOperator.NotNull => value is not null,
                ConditionOperator.LessEqual => value is DateTime at && at <= (DateTime)condition.Values[0],
                _ => throw new NotSupportedException($"The in-memory Dataverse does not evaluate {condition.Operator}."),
            };
        }

        private Entity Project(Entity row, QueryExpression query)
        {
            var projected = new Entity(row.LogicalName, row.Id);
            foreach (var name in query.ColumnSet.Columns.Where(row.Contains))
            {
                projected[name] = row[name];
            }

            foreach (var link in query.LinkEntities.Where(l => l.Columns.Columns.Contains("azureactivedirectoryobjectid")))
            {
                var user = row.GetAttributeValue<EntityReference>("sprk_triggeredby")!;
                projected[$"{link.EntityAlias}.azureactivedirectoryobjectid"] =
                    new AliasedValue("systemuser", "azureactivedirectoryobjectid", _userOids[user.Id]);
            }

            return projected;
        }
    }

    private sealed class ListLogger<T> : ILogger<T>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Messages.Add(formatter(state, exception) + (exception is null ? string.Empty : " " + exception));
    }
}
