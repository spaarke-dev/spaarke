using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 037b (slice b2c; uac-r2 2026-12-11, run token item 5, run-binding items 2-6, b1 review K2-K3): person B replays
/// person A's run token. B passes the full caller gate fresh BEFORE the token is read; the token binds to A's run for completion only (the
/// missing members, idempotent per run key); B's answer is rebuilt from B's reads (a member B cannot read is "already created" with no id);
/// nothing about A reaches B's answer or the logs; A stays the run's requester (the decider); a Completed run writes nothing; a Failed run is
/// the one generic refusal. KEEP path: tests/integration/data-mutation (ADR-038: the completion is a write path with retries; it reuses this
/// class's write-path harness, so the access cases of the completion sit with it).
/// </summary>
public sealed partial class IpFamilyWizardCommitTests
{
    private static readonly Guid UserB = Guid.Parse("037b2c00-0000-4000-8000-0000000000bb");

    /// <summary>The person the caller's token resolves to (the gate's check 5): A (<see cref="CallerId"/>) unless a test switches to B.</summary>
    private Guid _who = CallerId;

    /// <summary>Callers the family's secure wall stands against.</summary>
    private readonly HashSet<Guid> _walled = [];

    /// <summary>The run row's progress write times out (a stalled run: its members stand, its status stays Started).</summary>
    private bool _failProgress;

    private readonly List<string> _logs = [];

    private ILogger<T> Log<T>() => new CapturingLogger<T>(_logs, _gate);

    private sealed class CapturingLogger<T>(List<string> sink, object gate) : ILogger<T>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var values = state is IEnumerable<KeyValuePair<string, object?>> pairs ? string.Join(" ", pairs.Select(p => $"{p.Key}={p.Value}")) : string.Empty;
            lock (gate)
                sink.Add($"{logLevel} {formatter(state, exception)} {values} {exception}");
        }
    }

    /// <summary>
    /// A's run, stalled: A previewed XA, XB and XC; the member at <paramref name="missing"/> (if any) was not created and A's progress write
    /// timed out, so the row is Started with the other members created by A.
    /// </summary>
    private async Task<(IpFamilyWizardRequest Request, string Token, IpFamilyWizardPreview Preview)> StalledRunOfAAsync(int? missing)
    {
        var previewed = await PreviewedAsync(
            new IpFamilyWizardMemberRequest("XA"), new IpFamilyWizardMemberRequest("XB"), new IpFamilyWizardMemberRequest("XC"));
        if (missing is { } index)
            _members.Failing.Add(previewed.Preview.Members[index].MemberKey!);
        _failProgress = true;
        (await CommitAsync(previewed.Request)).Failure.Should().BeNull();
        _failProgress = false;
        _members.Failing.Clear();
        ((OptionSetValue)_runs.Single()["sprk_status"]).Value.Should().Be((int)IpWizardRunStatus.Started, "A's progress was never recorded");
        return previewed;
    }

    private Guid RightOf(IpFamilyWizardPreview preview, int index) =>
        Guid.Parse(RunRights(preview.RunId).Single(r => r["sprk_wizardmemberkey"]!.GetValue<string>() == preview.Members[index].MemberKey)["sprk_iprightid"]!.GetValue<string>());

    private (int Events, int Bodies, int Rights, string? RowVersion) Written(string runId) =>
        (_events.Count, _members.Bodies.Count, RunRights(runId).Count, _runs.SingleOrDefault()?.RowVersion);

    // =====================================================================================
    // Must fire: B completes A's run (uac-r2 run-binding item 6, must-not-fire there)
    // =====================================================================================

    [Fact]
    public async Task Completion_BCompletesAStalledRunOfA_CreatesOnlyTheMissingMember_AndAnswersOnlyWhatBReads()
    {
        var (request, _, preview) = await StalledRunOfAAsync(missing: 2);
        var xb = RightOf(preview, 1);
        _user.Hidden.Add(xb);
        var bodies = _members.Bodies.Count;
        _who = UserB;

        var result = await CommitAsync(request);

        result.Failure.Should().BeNull();
        result.JobState.Should().Be(IpWizardJobState.LinksPending);
        result.Members.Select(m => (m.Index, m.Status)).Should().Equal(
            (0, IpWizardCommitMemberStatus.AlreadyCreated), (1, IpWizardCommitMemberStatus.AlreadyCreated), (2, IpWizardCommitMemberStatus.Created));
        result.Members[0].RightId.Should().Be(RightOf(preview, 0), "B reads XA");
        result.Members[1].RightId.Should().BeNull("B cannot read XB: already created, with no id (uac-r2 run-binding item 4)");
        result.Members[2].RightId.Should().Be(RightOf(preview, 2));
        _members.Bodies.Skip(bodies).Should().ContainSingle("only the missing member is created; XB is never created again")
            .Which.GetProperty("sprk_wizardmemberkey").GetString().Should().Be(preview.Members[2].MemberKey);
        RunRights(preview.RunId).GroupBy(r => r["sprk_wizardmemberkey"]!.GetValue<string>()).Should().HaveCount(3).And.OnlyContain(g => g.Count() == 1);

        var run = _runs.Single();
        ((OptionSetValue)run["sprk_status"]).Value.Should().Be((int)IpWizardRunStatus.Completing);
        run["sprk_createdcount"].Should().Be(3);
        ((EntityReference)run["sprk_createdbyperson"]).Id.Should().Be(CallerId, "the starter stays the run's requester: the decider is A, never B");
        // uac-r2 b2c pass 1 (F4-1, ruling c): B is kept as the PENDING completer; the writer stamps B as the completer only when the run
        // reaches Completed (the b3 job), so the run is not Completed and carries no completion time.
        ((EntityReference)run["sprk_completedbyid"]).Id.Should().Be(UserB, "B is the pending completer, apart from the decider A");
        run.Contains("sprk_completedon").Should().BeFalse("the completer is stamped only when the run reaches Completed (b3)");
        ((string)run["sprk_members"]).Should().Contain(xb.ToString(), "the row keeps every right of the run for the b3 job");
    }

    [Fact]
    public async Task Completion_BRetriesAStalledCompletingRun_WritesOnlyTheProgress_AndNeverTheRequester()
    {
        var (request, _, preview) = await PreviewedAsync();
        (await CommitAsync(request)).JobState.Should().Be(IpWizardJobState.LinksPending);
        var xa = RightOf(preview, 0);
        _user.Hidden.Add(xa);
        _events.Clear();
        _members.Bodies.Clear();
        _who = UserB;

        var result = await CommitAsync(request);

        result.Failure.Should().BeNull();
        result.JobState.Should().Be(IpWizardJobState.LinksPending);
        result.Members.Select(m => (m.Status, m.RightId)).Should().Equal(
            (IpWizardCommitMemberStatus.AlreadyCreated, (Guid?)null), (IpWizardCommitMemberStatus.AlreadyCreated, RightOf(preview, 1)));
        _members.Bodies.Should().BeEmpty("nothing was missing");
        _events.Should().Equal("run-progress");
        var run = _runs.Single();
        ((OptionSetValue)run["sprk_status"]).Value.Should().Be((int)IpWizardRunStatus.Completing);
        ((EntityReference)run["sprk_createdbyperson"]).Id.Should().Be(CallerId);
        ((EntityReference)run["sprk_completedbyid"]).Id.Should().Be(UserB, "B's progress keeps B as the pending completer (F4-1)");
        run.Contains("sprk_completedon").Should().BeFalse();
        ((string)run["sprk_members"]).Should().Contain(xa.ToString(), "a member B cannot read keeps its right on the row");
    }

    [Fact]
    public async Task Completion_AMemberAConcurrentRequestCreated_ThatBCannotRead_IsAlreadyCreated_NotAFault()
    {
        var (request, _, preview) = await StalledRunOfAAsync(missing: 1);
        var xb = preview.Members[1];
        var concurrent = Guid.NewGuid();
        // A's own retry creates XB, as a right B cannot read, between B's settling read and B's create: the run key refuses B's create.
        _members.BeforeCreate = () =>
        {
            _user.Add("sprk_iprights", new JsonObject
            {
                ["sprk_iprightid"] = concurrent.ToString(),
                ["_sprk_familyid_value"] = Family.ToString(),
                ["_sprk_officeid_value"] = xb.OfficeId.ToString(),
                ["_sprk_filingtypeid_value"] = xb.FilingTypeId.ToString(),
                ["_sprk_parentrightid_value"] = xb.ParentRightId?.ToString(),
                ["sprk_filingbatchid"] = preview.RunId,
                ["sprk_wizardmemberkey"] = xb.MemberKey,
                ["sprk_lifecycle"] = 659490000L,
            });
            _user.Hidden.Add(concurrent);
        };
        _who = UserB;

        var result = await CommitAsync(request);

        result.JobState.Should().Be(IpWizardJobState.LinksPending, "a member of this run B cannot read is not a fault");
        result.Members[1].Status.Should().Be(IpWizardCommitMemberStatus.AlreadyCreated);
        result.Members[1].RightId.Should().BeNull();
        ((OptionSetValue)_runs.Single()["sprk_status"]).Value.Should().Be((int)IpWizardRunStatus.Completing);
        ((string)_runs.Single()["sprk_members"]).Should().Contain(concurrent.ToString());
        RunRights(preview.RunId).Count(r => r["sprk_wizardmemberkey"]!.GetValue<string>() == xb.MemberKey).Should().Be(1);
    }

    [Fact]
    public async Task Completion_ATokenForACompletedRun_WritesNothing_AndAnswersAlreadyCreated_FilteredForB()
    {
        var (request, _, preview) = await PreviewedAsync();
        await CommitAsync(request);
        _runs.Single()["sprk_status"] = new OptionSetValue((int)IpWizardRunStatus.Completed);
        var xb = RightOf(preview, 1);
        _user.Hidden.Add(xb);
        _events.Clear();
        _members.Bodies.Clear();
        _who = UserB;

        var result = await CommitAsync(request);

        result.JobState.Should().Be(IpWizardJobState.Completed);
        result.Members.Select(m => (m.Status, m.RightId)).Should().Equal(
            (IpWizardCommitMemberStatus.AlreadyCreated, RightOf(preview, 0)), (IpWizardCommitMemberStatus.AlreadyCreated, (Guid?)null));
        _events.Should().BeEmpty("a completed run is final");
        _members.Bodies.Should().BeEmpty();
        JsonSerializer.Serialize(result).Should().NotContain(xb.ToString());
    }

    // =====================================================================================
    // Must fire: refused, nothing written
    // =====================================================================================

    [Theory]
    [InlineData("no Write on the family")]
    [InlineData("no AppendTo on the basis right")]
    [InlineData("no Read on the basis right")]
    [InlineData("walled from the family")]
    public async Task Completion_BFailingTheGate_WithAValidToken_GetsTheGateAnswer_NothingWritten(string because)
    {
        var (request, token, preview) = await StalledRunOfAAsync(missing: 1);
        _tokens.TryRead(token).Should().NotBeNull("the token itself is valid");
        var before = Written(preview.RunId);
        _who = UserB;
        switch (because)
        {
            case "no Write on the family":
                _rights[("sprk_ipfamilies", Family)] = AccessRights.Read | AccessRights.AppendTo;
                break;
            case "no AppendTo on the basis right":
                _rights[("sprk_iprights", Pct)] = AccessRights.Read;
                break;
            case "no Read on the basis right":
                _rights[("sprk_iprights", Pct)] = AccessRights.AppendTo;
                break;
            default:
                _walled.Add(UserB);
                break;
        }

        var result = await CommitAsync(request);

        result.Failure.Should().Match<IResult?>(r => IsGateRefusal(r), because);
        Written(preview.RunId).Should().Be(before, "nothing is written: " + because);
        ((OptionSetValue)_runs.Single()["sprk_status"]).Value.Should().Be((int)IpWizardRunStatus.Started);
    }

    [Theory]
    [InlineData("another office")]
    [InlineData("an extra member")]
    [InlineData("a fact")]
    [InlineData("a target filing date")]
    public async Task Completion_BsInputsDrift_IsTheGenericRefusal_NothingWritten(string because)
    {
        var (request, _, preview) = await StalledRunOfAAsync(missing: 2);
        var before = Written(preview.RunId);
        _who = UserB;
        IReadOnlyList<IpFamilyWizardMemberRequest> members = because switch
        {
            "another office" => [new("XA"), new("XB"), new("XD")],
            "an extra member" => [new("XA"), new("XB"), new("XC"), new("XC")],
            "a fact" => [new("XA"), new("XB"), new("XC", new Dictionary<string, string?> { ["entitySize"] = "small" })],
            _ => [new("XA"), new("XB"), new("XC", TargetFilingDate: new DateOnly(2027, 1, 4))],
        };

        var result = await CommitAsync(request with { Members = members });

        result.Failure.Should().Match<IResult?>(r => IsGateRefusal(r), because);
        Written(preview.RunId).Should().Be(before, "B cannot change the run's inputs: " + because);
    }

    [Fact]
    public async Task Completion_BOnAFailedRun_IsTheGenericRefusal_NothingWritten_WhileItsStarterStillRedrivesIt()
    {
        var (request, _, preview) = await PreviewedAsync();
        _members.Failing.Add(preview.Members[1].MemberKey!);
        (await CommitAsync(request)).JobState.Should().Be(IpWizardJobState.Failed);
        _members.Failing.Clear();
        var before = Written(preview.RunId);
        _who = UserB;

        var b = await CommitAsync(request);

        b.Failure.Should().Match<IResult?>(r => IsGateRefusal(r), "the refusal for an unreachable family, byte for byte: no existence oracle");
        Written(preview.RunId).Should().Be(before);

        _who = CallerId;
        var a = await CommitAsync(request);
        a.JobState.Should().Be(IpWizardJobState.LinksPending, "the starter re-drives a Failed run (unchanged)");
        a.Members.Select(m => m.Status).Should().Equal(IpWizardCommitMemberStatus.AlreadyCreated, IpWizardCommitMemberStatus.Created);
    }

    [Theory]
    [InlineData("tampered")]
    [InlineData("expired")]
    public async Task Completion_BWithATamperedOrExpiredToken_IsTheGenericRefusal_NothingWritten(string because)
    {
        var (request, token, preview) = await StalledRunOfAAsync(missing: 1);
        var before = Written(preview.RunId);
        _who = UserB;
        var replayed = token;
        if (because == "tampered")
            replayed = token[..20] + (token[20] == 'A' ? 'B' : 'A') + token[21..];
        else
            _clock.Advance(IpWizardRunTokenProtector.Lifetime + TimeSpan.FromMinutes(1));

        var result = await CommitAsync(request with { RunToken = replayed });

        result.Failure.Should().Match<IResult?>(r => IsGateRefusal(r), because);
        Written(preview.RunId).Should().Be(before);
    }

    // =====================================================================================
    // Guard: nothing about A beyond what B reads, in B's answer or the logs
    // =====================================================================================

    [Fact]
    public async Task Completion_NoRunRowContentOrStarterIdentity_ReachesBsAnswerOrTheLogs()
    {
        var (request, token, preview) = await StalledRunOfAAsync(missing: 2);
        var xb = RightOf(preview, 1);
        _user.Hidden.Add(xb);
        var inputs = (string)_runs.Single()["sprk_inputs"];
        lock (_gate)
            _logs.Clear();
        _writerLog.Invocations.Clear();
        _who = UserB;

        var result = await CommitAsync(request);

        result.JobState.Should().Be(IpWizardJobState.LinksPending);
        var answer = JsonSerializer.Serialize(result, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        string logged;
        lock (_gate)
            logged = string.Join("\n", _logs) + "\n" + string.Join("\n", _writerLog.Invocations.SelectMany(i => i.Arguments).Select(a => a?.ToString()));
        logged.Should().Contain("cannot read are already created", "the completion's own path ran (the guard is not vacuous)");
        ((string)_runs.Single()["sprk_members"]).Should().Contain(xb.ToString(), "the row content the guard looks for exists");
        foreach (var (what, text) in new[] { ("B's answer", answer), ("the logs", logged) })
        {
            text.Should().NotContain(CallerId.ToString(), $"A's id never reaches {what}");
            text.Should().NotContain(xb.ToString(), $"a right B cannot read never reaches {what}");
            text.Should().NotContain(inputs, $"the run row's inputs never reach {what}");
            text.Should().NotContain(token, $"the run token never reaches {what}");
        }

        JsonDocument.Parse(answer).RootElement.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo("runId", "familyId", "jobState", "members");
        answer.Should().NotContain("sprk_").And.NotContain("memberKey").And.NotContain("inputs").And.NotContain("requestedBy");
    }

    // =====================================================================================
    // uac-r2 b2c pass 1: the confirm read, the row's member list, the fixed already-created shape
    // =====================================================================================

    /// <summary>
    /// A's run of XA, XB and XC in <paramref name="state"/>, with XB hidden from B: Started (stalled, XC never created), Completing (every
    /// member created), or Completed.
    /// </summary>
    private async Task<(IpFamilyWizardRequest Request, string Token, IpFamilyWizardPreview Preview)> RunOfAAsync(string state)
    {
        (IpFamilyWizardRequest Request, string Token, IpFamilyWizardPreview Preview) run;
        if (state == "Started")
        {
            run = await StalledRunOfAAsync(missing: 2);
        }
        else
        {
            run = await PreviewedAsync(new IpFamilyWizardMemberRequest("XA"), new IpFamilyWizardMemberRequest("XB"), new IpFamilyWizardMemberRequest("XC"));
            (await CommitAsync(run.Request)).JobState.Should().Be(IpWizardJobState.LinksPending);
            if (state == "Completed")
                _runs.Single()["sprk_status"] = new OptionSetValue((int)IpWizardRunStatus.Completed);
        }

        _user.Hidden.Add(RightOf(run.Preview, 1));
        return run;
    }

    /// <summary>The application's read of this run's rights (the completion's confirm read): the only right read filtered on the run id.</summary>
    private void ConfirmRead(Func<QueryExpression, Task<EntityCollection>> answer) =>
        _app.Setup(a => a.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_ipright"
                && q.Criteria.Conditions.Any(c => c.AttributeName == "sprk_filingbatchid")), It.IsAny<CancellationToken>()))
            .Returns((QueryExpression q, CancellationToken _) => answer(q));

    private IReadOnlyList<string> RowRightIds() =>
        _runs.Single().GetAttributeValue<string>("sprk_members") is { } json
            ? [.. JsonDocument.Parse(json).RootElement.EnumerateArray().Select(m => m.GetProperty("rightId")).Where(r => r.ValueKind == JsonValueKind.String).Select(r => r.GetString()!)]
            : [];

    [Theory]
    [InlineData("faults", "Started")]
    [InlineData("faults", "Completing")]
    [InlineData("faults", "Completed")]
    [InlineData("mismatches", "Started")]
    [InlineData("mismatches", "Completing")]
    [InlineData("mismatches", "Completed")]
    public async Task Completion_WhenTheConfirmReadFaultsOrMismatches_IsTheGenericRefusal_NothingWritten_TheStatusUnchanged(string confirm, string state)
    {
        // uac-r2 b2c pass 1 (F1-1): the whole completion is refused before the Completed answer and before any create; the run is never
        // demoted to Failed and no member is carried on one by one (the probe: XB refused and retried, XC created, the run Failed).
        var (request, token, preview) = await RunOfAAsync(state);
        var xb = RightOf(preview, 1);
        if (confirm == "faults")
            ConfirmRead(_ => throw new HttpRequestException("confirm read down"));
        else
            RunRights(preview.RunId).Single(r => r["sprk_iprightid"]!.GetValue<string>() == xb.ToString())["_sprk_officeid_value"] = preview.Members[0].OfficeId.ToString();
        var before = Written(preview.RunId);
        var status = ((OptionSetValue)_runs.Single()["sprk_status"]).Value;
        var inputs = (string)_runs.Single()["sprk_inputs"];
        lock (_gate)
            _logs.Clear();
        _writerLog.Invocations.Clear();
        _who = UserB;

        var result = await CommitAsync(request);

        result.Failure.Should().Match<IResult?>(r => IsGateRefusal(r), $"the confirm read {confirm} on a {state} run");
        Written(preview.RunId).Should().Be(before, "nothing is written: no member, no progress");
        ((OptionSetValue)_runs.Single()["sprk_status"]).Value.Should().Be(status, "the run's status is unchanged");
        _runs.Single().Contains("sprk_completedbyid").Should().BeFalse("a refused completer is never recorded");

        // The no-leak guard over the fault path's logs: no run-row content and nothing of A.
        string logged;
        lock (_gate)
            logged = string.Join("\n", _logs) + "\n" + string.Join("\n", _writerLog.Invocations.SelectMany(i => i.Arguments).Select(a => a?.ToString()));
        logged.Should().Contain(IpFamilyWizardService.CompletionConfirmFailedReason, "the refusal's own path ran (the guard is not vacuous)");
        foreach (var text in new[] { logged, JsonSerializer.Serialize(result) })
        {
            text.Should().NotContain(CallerId.ToString(), "A's id never reaches B's answer or the logs");
            text.Should().NotContain(xb.ToString(), "a right B cannot read never reaches B's answer or the logs");
            text.Should().NotContain(inputs, "the run row's inputs never reach B's answer or the logs");
            text.Should().NotContain(token, "the run token never reaches B's answer or the logs");
        }
    }

    [Theory]
    [InlineData("does not find it")]
    [InlineData("faults")]
    public async Task Completion_ARunKeyRefusalTheConfirmReadCannotSettle_IsTheGenericRefusal_AndNeverFailsTheRun(string because)
    {
        // uac-r2 b2c pass 1 (F1-1, post-create): B's create of XB meets the run key, B's re-read does not show the right, and the application's
        // confirm read does not settle it. B gets the one generic refusal; no progress is written, so the run is never Failed on B's account.
        var (request, _, preview) = await StalledRunOfAAsync(missing: 1);
        var xb = preview.Members[1];
        var confirmDown = false;
        ConfirmRead(q => confirmDown ? throw new HttpRequestException("confirm read down") : Task.FromResult(RightsAsTheApp(q)));
        var planted = Guid.NewGuid();
        _members.BeforeCreate = () =>
        {
            // A right under XB's run key that B cannot read: in another family (the confirm read, filtered on this family, cannot find it),
            // or in this family while the confirm read is down.
            _user.Add("sprk_iprights", new JsonObject
            {
                ["sprk_iprightid"] = planted.ToString(),
                ["_sprk_familyid_value"] = (because == "faults" ? Family : Guid.NewGuid()).ToString(),
                ["_sprk_officeid_value"] = xb.OfficeId.ToString(),
                ["_sprk_filingtypeid_value"] = xb.FilingTypeId.ToString(),
                ["_sprk_parentrightid_value"] = xb.ParentRightId?.ToString(),
                ["sprk_filingbatchid"] = preview.RunId,
                ["sprk_wizardmemberkey"] = xb.MemberKey,
                ["sprk_lifecycle"] = 659490000L,
            });
            _user.Hidden.Add(planted);
            confirmDown = because == "faults";
        };
        var version = _runs.Single().RowVersion;
        var events = _events.Count;
        _who = UserB;

        var result = await CommitAsync(request);

        result.Failure.Should().Match<IResult?>(r => IsGateRefusal(r), "the confirm read " + because);
        _members.BeforeCreate.Should().BeNull("B's create of XB ran and met the run key");
        ((OptionSetValue)_runs.Single()["sprk_status"]).Value.Should().Be((int)IpWizardRunStatus.Started, "never Failed on B's account");
        _runs.Single().RowVersion.Should().Be(version, "no progress is written");
        _events.Should().HaveCount(events, "no member was created and no progress written");
        _runs.Single().Contains("sprk_completedbyid").Should().BeFalse();
        JsonSerializer.Serialize(result).Should().NotContain(planted.ToString());
    }

    [Theory]
    [InlineData("a member hidden from B")]
    [InlineData("a member hidden from B behind a readable open duplicate")]
    public async Task Completion_NeverShrinksTheRunRowsMemberList_OrItsCreatedCount(string because)
    {
        // uac-r2 b2c pass 1 (F2-1): a member hidden from B may compose, for B, as anything but already created (here a refused duplicate of
        // an open right D that B reads, with the member's own parent, office and filing type). It is still settled from the application's
        // rows, so it stays on the run row's list and in its count (the probe: rowHadXb=True, rowHasXb=False, count=1).
        var (request, _, preview) = await PreviewedAsync();
        (await CommitAsync(request)).JobState.Should().Be(IpWizardJobState.LinksPending);
        var xb = preview.Members[1];
        var xbId = RightOf(preview, 1);
        _user.Hidden.Add(xbId);
        if (because.EndsWith("duplicate", StringComparison.Ordinal))
        {
            _user.Add("sprk_iprights", new JsonObject
            {
                ["sprk_iprightid"] = Guid.NewGuid().ToString(),
                ["_sprk_familyid_value"] = Family.ToString(),
                ["_sprk_officeid_value"] = xb.OfficeId.ToString(),
                ["_sprk_filingtypeid_value"] = xb.FilingTypeId.ToString(),
                ["_sprk_parentrightid_value"] = xb.ParentRightId?.ToString(),
                ["sprk_lifecycle"] = 659490000L,
            });
        }

        var rowBefore = RowRightIds();
        var countBefore = (int)_runs.Single()["sprk_createdcount"];
        rowBefore.Should().Contain(xbId.ToString());
        _who = UserB;

        var result = await CommitAsync(request);

        result.Failure.Should().BeNull();
        result.JobState.Should().Be(IpWizardJobState.LinksPending);
        RowRightIds().Should().Contain(rowBefore, "a completion never drops a member of the run from the row");
        ((int)_runs.Single()["sprk_createdcount"]).Should().BeGreaterThanOrEqualTo(countBefore, "nor lowers its created count");
        result.Members[1].Should().Be(new IpFamilyWizardCommitMember(1, xb.RunKey, IpWizardCommitMemberStatus.AlreadyCreated, null, null));
        _members.Bodies.Should().HaveCount(2, "A's two creates only: XB is never created again");
    }

    [Theory]
    [InlineData("Started")]
    [InlineData("Completing")]
    [InlineData("Completed")]
    public async Task Completion_AMemberBCannotRead_IsOneFixedShape_AlreadyCreated_WithNoIdCodeOrOtherDetail(string state)
    {
        // uac-r2 b2c pass 1 (K2, accepted): whatever the run's state, a member B cannot read is answered "already created" in one fixed shape:
        // its index and the run key B sent (B's own inputs), no right id, no code, nothing of the row.
        var (request, _, preview) = await RunOfAAsync(state);
        _who = UserB;

        var result = await CommitAsync(request);

        result.Failure.Should().BeNull();
        var fixedShape = new IpFamilyWizardCommitMember(1, preview.Members[1].RunKey, IpWizardCommitMemberStatus.AlreadyCreated, null, null);
        result.Members[1].Should().Be(fixedShape);
        var web = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        JsonSerializer.Serialize(result.Members[1], web).Should().Be(JsonSerializer.Serialize(fixedShape, web));
    }

    // =====================================================================================
    // uac-r2 b2c pass 1 rulings, round 2: the completer never fails the starter's run; no reader shows a pending completer
    // =====================================================================================

    private void ClearLogs()
    {
        lock (_gate)
            _logs.Clear();
        _writerLog.Invocations.Clear();
    }

    private string Logged()
    {
        lock (_gate)
            return string.Join("\n", _logs) + "\n" + string.Join("\n", _writerLog.Invocations.SelectMany(i => i.Arguments).Select(a => a?.ToString()));
    }

    /// <summary>The no-leak guard: nothing of A, no right B cannot read, no run-row content and no token in B's answer or the logs.</summary>
    private void NothingOfAReaches(IpFamilyWizardCommitResult result, string token, string inputs, params Guid[] hidden)
    {
        var logged = Logged();
        foreach (var (what, text) in new[] { ("B's answer", JsonSerializer.Serialize(result)), ("the logs", logged) })
        {
            text.Should().NotContain(CallerId.ToString(), $"A's id never reaches {what}");
            text.Should().NotContain(inputs, $"the run row's inputs never reach {what}");
            text.Should().NotContain(token, $"the run token never reaches {what}");
            foreach (var id in hidden)
                text.Should().NotContain(id.ToString(), $"a right B cannot read never reaches {what}");
        }
    }

    [Theory]
    [InlineData("Started", "a right B reads")]
    [InlineData("Completing", "a right B reads")]
    [InlineData("Completed", "a right B reads")]
    [InlineData("Started", "a right B cannot read")]
    [InlineData("Completing", "a right B cannot read")]
    [InlineData("Completed", "a right B cannot read")]
    public async Task Completion_ARunKeyRightThatIsNotTheMember_IsTheGenericRefusal_WhateverBCanSee_TheStatusUnchanged_NothingWritten(string state, string visibility)
    {
        // Round 2, point 2: when B's OWN reads show a right under a member's run key that is not the member (b2b F4(a): here XA's right
        // with another office), B gets the one generic refusal, the same as when the application's confirm read finds such a right B cannot
        // read (XB's). Nothing is written, no progress, and the run's status is unchanged: B never fails A's run.
        var (request, token, preview) = await RunOfAAsync(state);
        var (moved, office) = visibility == "a right B reads" ? (0, 1) : (1, 0);
        RunRights(preview.RunId).Single(r => r["sprk_iprightid"]!.GetValue<string>() == RightOf(preview, moved).ToString())["_sprk_officeid_value"] =
            preview.Members[office].OfficeId.ToString();
        var before = Written(preview.RunId);
        var events = _events.Count;
        var status = ((OptionSetValue)_runs.Single()["sprk_status"]).Value;
        var inputs = (string)_runs.Single()["sprk_inputs"];
        ClearLogs();
        _who = UserB;

        var result = await CommitAsync(request);

        result.Failure.Should().Match<IResult?>(r => IsGateRefusal(r), $"{visibility} on a {state} run: the one refusal, whatever B can see");
        Written(preview.RunId).Should().Be(before, "nothing is written: no member, no progress");
        _events.Should().HaveCount(events, "no member was created and no progress written");
        ((OptionSetValue)_runs.Single()["sprk_status"]).Value.Should().Be(status, "the run's status is unchanged; never Failed on B's account");
        _runs.Single().Contains("sprk_completedbyid").Should().BeFalse("a refused completer is never recorded");
        Logged().Should().Contain(IpFamilyWizardService.CompletionConfirmFailedReason, "the refusal's own path ran (the guard is not vacuous)");
        NothingOfAReaches(result, token, inputs, RightOf(preview, 1));
    }

    [Fact]
    public async Task Completion_ARunKeyRightThatIsNotTheMember_InBsReReadAfterTheCreate_IsTheGenericRefusal_AndNeverFailsTheRun()
    {
        // Round 2, point 2 (post-create): B's create of XB meets the run key, and B's own re-read shows the right under XB's key with another
        // office. B gets the one generic refusal; no progress is written, so the run stays Started (b2b would have failed it).
        var (request, token, preview) = await StalledRunOfAAsync(missing: 1);
        var xb = preview.Members[1];
        var planted = Guid.NewGuid();
        _members.BeforeCreate = () => _user.Add("sprk_iprights", new JsonObject
        {
            ["sprk_iprightid"] = planted.ToString(),
            ["_sprk_familyid_value"] = Family.ToString(),
            ["_sprk_officeid_value"] = preview.Members[0].OfficeId.ToString(),
            ["_sprk_filingtypeid_value"] = xb.FilingTypeId.ToString(),
            ["_sprk_parentrightid_value"] = xb.ParentRightId?.ToString(),
            ["sprk_filingbatchid"] = preview.RunId,
            ["sprk_wizardmemberkey"] = xb.MemberKey,
            ["sprk_lifecycle"] = 659490000L,
        });
        var version = _runs.Single().RowVersion;
        var inputs = (string)_runs.Single()["sprk_inputs"];
        ClearLogs();
        _who = UserB;

        var result = await CommitAsync(request);

        result.Failure.Should().Match<IResult?>(r => IsGateRefusal(r));
        _members.BeforeCreate.Should().BeNull("B's create of XB ran and met the run key");
        ((OptionSetValue)_runs.Single()["sprk_status"]).Value.Should().Be((int)IpWizardRunStatus.Started, "never Failed on B's account");
        _runs.Single().RowVersion.Should().Be(version, "no progress is written");
        _events.Should().NotContain("run-progress");
        _runs.Single().Contains("sprk_completedbyid").Should().BeFalse();
        Logged().Should().Contain(IpFamilyWizardService.CompletionConfirmFailedReason, "the refusal's own path ran (the guard is not vacuous)");
        NothingOfAReaches(result, token, inputs);
    }

    [Theory]
    [InlineData("A")]
    [InlineData("B")]
    public async Task Completion_AMemberCreateThatFaults_IsTheGenericRefusal_NeverFailsTheRun_AndTheNextCommitSettlesWhatBCreated(string next)
    {
        // Round 2, point 2 (the sweep: the one other way B's progress could still be Failed) and K1. A's run is stalled with only XA created.
        // B creates XB, and B's create of XC faults (a transient answer): B gets the one generic refusal and no progress is written, so the
        // run stays Started and is never Failed on B's account. XB stands, an ordinary right of the run that the row does not list yet; the
        // next commit, by A or by B, settles it onto the row (never created twice).
        var (request, token, preview) = await PreviewedAsync(
            new IpFamilyWizardMemberRequest("XA"), new IpFamilyWizardMemberRequest("XB"), new IpFamilyWizardMemberRequest("XC"));
        _members.Failing.UnionWith([preview.Members[1].MemberKey!, preview.Members[2].MemberKey!]);
        _failProgress = true;
        (await CommitAsync(request)).Failure.Should().BeNull();
        _failProgress = false;
        _members.Failing.Clear();
        ((OptionSetValue)_runs.Single()["sprk_status"]).Value.Should().Be((int)IpWizardRunStatus.Started);
        _members.Failing.Add(preview.Members[2].MemberKey!);
        var version = _runs.Single().RowVersion;
        var inputs = (string)_runs.Single()["sprk_inputs"];
        ClearLogs();
        _who = UserB;

        var b = await CommitAsync(request);

        b.Failure.Should().Match<IResult?>(r => IsGateRefusal(r), "a faulted create on a completion is the one refusal");
        ((OptionSetValue)_runs.Single()["sprk_status"]).Value.Should().Be((int)IpWizardRunStatus.Started, "never Failed on B's account");
        _runs.Single().RowVersion.Should().Be(version, "no progress is written");
        _runs.Single().Contains("sprk_completedbyid").Should().BeFalse("a refused completer is never recorded");
        var xb = RightOf(preview, 1);
        _runs.Single().GetAttributeValue<string>("sprk_members").Should().BeNull("K1: the right B created is not on the row until a commit settles it");
        Logged().Should().Contain(IpFamilyWizardService.MemberCreateFailedReason, "the refusal's own path ran (the guard is not vacuous)");
        NothingOfAReaches(b, token, inputs);

        _members.Failing.Clear();
        _who = next == "A" ? CallerId : UserB;
        var settledBy = await CommitAsync(request);

        settledBy.Failure.Should().BeNull();
        settledBy.JobState.Should().Be(IpWizardJobState.LinksPending);
        settledBy.Members[1].Should().Be(new IpFamilyWizardCommitMember(1, preview.Members[1].RunKey, IpWizardCommitMemberStatus.AlreadyCreated, xb, null),
            "the right B created is this run's, read by " + next);
        RowRightIds().Should().Contain(xb.ToString(), $"the next commit (by {next}) lists the right B created");
        ((int)_runs.Single()["sprk_createdcount"]).Should().Be(3);
        ((OptionSetValue)_runs.Single()["sprk_status"]).Value.Should().Be((int)IpWizardRunStatus.Completing);
        RunRights(preview.RunId).GroupBy(r => r["sprk_wizardmemberkey"]!.GetValue<string>()).Should().HaveCount(3).And.OnlyContain(g => g.Count() == 1);
    }

    [Fact]
    public async Task Completion_NoAnswerOfTheCommitShowsACompleter_PendingOrCompleted()
    {
        // Round 2, point 1: the commit's answer (runId, familyId, jobState, members) carries no completer. B's own completion leaves B the
        // PENDING completer on the row (Completing); neither that answer nor any later answer on the Completed run names B or A.
        var (request, _, _) = await StalledRunOfAAsync(missing: 2);
        _who = UserB;
        var completing = await CommitAsync(request);
        ((EntityReference)_runs.Single()["sprk_completedbyid"]).Id.Should().Be(UserB, "the pending completer the answer must not show");
        _runs.Single()["sprk_status"] = new OptionSetValue((int)IpWizardRunStatus.Completed);
        var completedForB = await CommitAsync(request);
        _who = CallerId;
        var completedForA = await CommitAsync(request);

        completing.JobState.Should().Be(IpWizardJobState.LinksPending);
        completedForB.JobState.Should().Be(IpWizardJobState.Completed);
        completedForA.JobState.Should().Be(IpWizardJobState.Completed);
        var web = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        foreach (var answer in new[] { completing, completedForB, completedForA }.Select(r => JsonSerializer.Serialize(r, web)))
        {
            JsonDocument.Parse(answer).RootElement.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo("runId", "familyId", "jobState", "members");
            answer.Should().NotContain(UserB.ToString()).And.NotContain(CallerId.ToString()).And.NotContainEquivalentOf("completed" + "By");
        }
    }

    // =====================================================================================
    // Must not fire: the starter's own completion is unchanged
    // =====================================================================================

    [Fact]
    public async Task Completion_TheStartersOwnRetryOfAStalledRun_CreatesTheMissingMember_AndStampsNoCompleter()
    {
        var (request, _, preview) = await StalledRunOfAAsync(missing: 1);
        var bodies = _members.Bodies.Count;

        var result = await CommitAsync(request);

        result.JobState.Should().Be(IpWizardJobState.LinksPending);
        result.Members.Select(m => (m.Status, m.RightId)).Should().Equal(
            (IpWizardCommitMemberStatus.AlreadyCreated, RightOf(preview, 0)), (IpWizardCommitMemberStatus.Created, RightOf(preview, 1)),
            (IpWizardCommitMemberStatus.AlreadyCreated, RightOf(preview, 2)));
        _members.Bodies.Should().HaveCount(bodies + 1);
        var run = _runs.Single();
        ((EntityReference)run["sprk_createdbyperson"]).Id.Should().Be(CallerId);
        run.Contains("sprk_completedbyid").Should().BeFalse("the starter is never a completer");
    }
}
