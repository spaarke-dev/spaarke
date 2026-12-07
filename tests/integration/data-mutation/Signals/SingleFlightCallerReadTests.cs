using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Signals;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Signals;

/// <summary>
/// Create-latency design 2026-12-07, item 1 (uac-r2 conditions, §5): single flight in <see cref="CallerMetadataReadMemo"/> and in
/// <see cref="DecisionAccessWindow.RouteGetAsync"/>. Concurrent identical reads share one request to Dataverse; only a successful
/// answer is kept; a fault or cancellation of the shared read reaches every waiter as a failure and is never kept; and one waiter's
/// own cancellation ends only its own wait, never the read the others wait on.
/// </summary>
/// <remarks>The inner client is a gate: each GET waits until the test releases it, so two asks are provably in flight together.</remarks>
public sealed class SingleFlightCallerReadTests
{
    private const string Metadata = "EntityDefinitions(LogicalName='sprk_matter')?$select=LogicalName,OwnershipType";

    private static readonly Guid Caller = Guid.Parse("c0430000-0000-4000-8000-00000000c001");
    private static readonly Guid Matter = Guid.Parse("c0430000-0000-4000-8000-00000000c0e1");

    private static readonly string RightsPath =
        $"systemusers({Caller:D})/Microsoft.Dynamics.CRM.RetrievePrincipalAccess(Target=@p1)?@p1=%7B%22%40odata.id%22%3A%22sprk_matters({Matter:D})%22%7D";

    private static readonly string PrivilegesPath =
        $"systemusers({Caller:D})/Microsoft.Dynamics.CRM.RetrieveUserSetOfPrivilegesByNames(PrivilegeNames=@p1)?@p1=%5B%22prvAppendTosprk_matter%22%5D";

    /// <summary>A caller client whose GETs wait for <see cref="Release"/> or <see cref="Fail"/>; counted, with the token each GET was given.</summary>
    private sealed class GatedClient : IDataverseUserClient
    {
        private TaskCompletionSource<DataverseUserResponse> _gate = NewGate();

        public int Gets;

        public List<CancellationToken> Tokens { get; } = new();

        private static TaskCompletionSource<DataverseUserResponse> NewGate() => new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Release(DataverseUserResponse? response = null)
        {
            var gate = _gate;
            _gate = NewGate();
            gate.SetResult(response ?? DataverseUserResponse.Ok(200, JsonSerializer.SerializeToElement(new { OwnershipType = "UserOwned" })));
        }

        public void Fail(Exception fault)
        {
            var gate = _gate;
            _gate = NewGate();
            gate.SetException(fault);
        }

        /// <summary>When true, each GET waits on its own gate, released by <see cref="ReleaseCall"/>, so each call can get its own answer.</summary>
        public bool GatePerCall { get; init; }

        private readonly List<TaskCompletionSource<DataverseUserResponse>> _calls = new();

        public void ReleaseCall(int call, DataverseUserResponse response) => _calls[call].SetResult(response);

        public Task<DataverseUserResponse> GetAsync(string relativePath, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Gets);
            lock (Tokens)
                Tokens.Add(cancellationToken);
            if (!GatePerCall)
                return _gate.Task;

            var own = NewGate();
            lock (_calls)
                _calls.Add(own);
            return own.Task;
        }

        public Task<DataverseUserResponse> PostAsync(string absoluteApiPath, string jsonBody, CancellationToken cancellationToken) =>
            Task.FromResult(DataverseUserResponse.Ok(204, null));

        public Task<DataverseUserResponse> PostAsync(string absoluteApiPath, string jsonBody, bool preferRepresentation, CancellationToken cancellationToken) =>
            Task.FromResult(DataverseUserResponse.Ok(204, null));

        public Task<DataverseUserResponse> PatchAsync(string relativePath, string jsonBody, CancellationToken cancellationToken) =>
            Task.FromResult(DataverseUserResponse.Ok(204, null));

        public Task<DataverseUserResponse> PatchAsync(string relativePath, string jsonBody, long expectedVersion, CancellationToken cancellationToken) =>
            Task.FromResult(DataverseUserResponse.Ok(204, null));

        public Task<DataverseUserResponse> DeleteAsync(string relativePath, CancellationToken cancellationToken) =>
            Task.FromResult(DataverseUserResponse.Ok(204, null));
    }

    private readonly GatedClient _inner = new();

    private static DecisionAccessWindow OpenWindow() => DecisionAccessWindow.Open(new DefaultHttpContext(), Caller);

    // ── CallerMetadataReadMemo ────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task MetadataMemo_TwoConcurrentIdenticalReads_ReachTheInnerClientOnce()
    {
        var memo = new CallerMetadataReadMemo(_inner);

        var first = memo.GetAsync(Metadata, default);
        var second = memo.GetAsync(Metadata, default);
        _inner.Release();
        var answers = await Task.WhenAll(first, second);

        _inner.Gets.Should().Be(1, "the second ask joins the read in flight");
        answers.Should().OnlyContain(a => a.IsSuccess && a.Body!.Value.GetProperty("OwnershipType").GetString() == "UserOwned");
        (await memo.GetAsync(Metadata, default)).IsSuccess.Should().BeTrue();
        _inner.Gets.Should().Be(1, "the success is kept");
    }

    [Fact]
    public async Task MetadataMemo_AFaultedSharedRead_FailsEveryWaiter_AndTheNextReadAsksAgain()
    {
        var memo = new CallerMetadataReadMemo(_inner);

        var first = memo.GetAsync(Metadata, default);
        var second = memo.GetAsync(Metadata, default);
        _inner.Fail(new HttpRequestException("transport fault"));

        await FluentActions.Awaiting(() => first).Should().ThrowAsync<HttpRequestException>();
        await FluentActions.Awaiting(() => second).Should().ThrowAsync<HttpRequestException>("a fault reaches every waiter as a failure");
        _inner.Gets.Should().Be(1);

        var third = memo.GetAsync(Metadata, default);
        _inner.Release();
        (await third).IsSuccess.Should().BeTrue();
        _inner.Gets.Should().Be(2, "a fault is never kept: the next read asks again");
    }

    [Fact]
    public async Task MetadataMemo_ACancelledSharedRead_FailsEveryWaiter_AndIsNeverKept()
    {
        var memo = new CallerMetadataReadMemo(_inner);

        var first = memo.GetAsync(Metadata, default);
        var second = memo.GetAsync(Metadata, default);
        _inner.Fail(new TaskCanceledException("the client's own timeout"));

        await FluentActions.Awaiting(() => first).Should().ThrowAsync<OperationCanceledException>();
        await FluentActions.Awaiting(() => second).Should().ThrowAsync<OperationCanceledException>();

        var third = memo.GetAsync(Metadata, default);
        _inner.Release();
        (await third).IsSuccess.Should().BeTrue();
        _inner.Gets.Should().Be(2);
    }

    [Fact]
    public async Task MetadataMemo_ARefusedSharedRead_ReachesEveryWaiter_AndIsNeverKept()
    {
        var memo = new CallerMetadataReadMemo(_inner);

        var first = memo.GetAsync(Metadata, default);
        var second = memo.GetAsync(Metadata, default);
        _inner.Release(DataverseUserResponse.Fail(403, DataverseUserClientErrorCodes.AccessDenied, "denied"));

        (await first).IsSuccess.Should().BeFalse();
        (await second).IsSuccess.Should().BeFalse();
        var third = memo.GetAsync(Metadata, default);
        _inner.Release();
        (await third).IsSuccess.Should().BeTrue();
        _inner.Gets.Should().Be(2, "only a success is kept");
    }

    /// <summary>The cancellation choice: the shared read runs on its own token, so a waiter that leaves ends only its own wait.</summary>
    [Fact]
    public async Task MetadataMemo_AWaitersOwnCancellation_EndsOnlyItsWait_NotTheSharedRead()
    {
        var memo = new CallerMetadataReadMemo(_inner);
        using var leaving = new CancellationTokenSource();

        var leaver = memo.GetAsync(Metadata, leaving.Token);
        var stayer = memo.GetAsync(Metadata, default);
        leaving.Cancel();
        stayer.IsCompleted.Should().BeFalse("the read the other waiter waits on goes on");
        _inner.Release(); // the answer arrives only after the leaver left

        await FluentActions.Awaiting(() => leaver).Should().ThrowAsync<OperationCanceledException>();
        (await stayer).IsSuccess.Should().BeTrue();
        _inner.Gets.Should().Be(1);
        _inner.Tokens.Should().ContainSingle().Which.IsCancellationRequested.Should().BeFalse("one waiter leaving never cancels the read another waits on");
    }

    [Fact]
    public async Task MetadataMemo_WhenEveryWaiterLeaves_TheSharedReadIsCancelled_AndTheNextAskerStartsANewRead()
    {
        var memo = new CallerMetadataReadMemo(_inner);
        using var first = new CancellationTokenSource();
        using var second = new CancellationTokenSource();

        var a = memo.GetAsync(Metadata, first.Token);
        var b = memo.GetAsync(Metadata, second.Token);
        first.Cancel();
        _inner.Tokens[0].IsCancellationRequested.Should().BeFalse("one waiter is still waiting");
        second.Cancel();

        await FluentActions.Awaiting(() => a).Should().ThrowAsync<OperationCanceledException>();
        await FluentActions.Awaiting(() => b).Should().ThrowAsync<OperationCanceledException>();
        _inner.Tokens[0].IsCancellationRequested.Should().BeTrue("a read nobody waits on is cancelled, as a lone read was");

        var next = memo.GetAsync(Metadata, default);
        _inner.Gets.Should().Be(2, "the cancelled read is never joined");
        _inner.Release();
        (await next).IsSuccess.Should().BeTrue();
    }

    // ── DecisionAccessWindow.RouteGetAsync ─────────────────────────────────────────────────────────────────────────────

    [Theory]
    [MemberData(nameof(KeptPaths))]
    public async Task Window_TwoConcurrentIdenticalRouteReads_ReachTheInnerClientOnce(string path)
    {
        using var window = OpenWindow();

        var first = window.RouteGetAsync(_inner, path, default);
        var second = window.RouteGetAsync(_inner, path, default);
        _inner.Release();
        (await Task.WhenAll(first, second)).Should().OnlyContain(a => a.IsSuccess);

        _inner.Gets.Should().Be(1);
        (await window.RouteGetAsync(_inner, path, default)).IsSuccess.Should().BeTrue();
        _inner.Gets.Should().Be(1, "the success is kept within the window");
    }

    public static TheoryData<string> KeptPaths() => new() { RightsPath, PrivilegesPath };

    [Fact]
    public async Task Window_AFaultedSharedRouteRead_FailsEveryWaiter_AndIsNeverAnAllowOrADeny()
    {
        using var window = OpenWindow();

        var first = window.RouteGetAsync(_inner, RightsPath, default);
        var second = window.RouteGetAsync(_inner, RightsPath, default);
        _inner.Fail(new HttpRequestException("transport fault"));

        await FluentActions.Awaiting(() => first).Should().ThrowAsync<HttpRequestException>();
        await FluentActions.Awaiting(() => second).Should().ThrowAsync<HttpRequestException>();

        var third = window.RouteGetAsync(_inner, RightsPath, default);
        _inner.Release(DataverseUserResponse.Fail(403, DataverseUserClientErrorCodes.AccessDenied, "denied"));
        (await third).IsSuccess.Should().BeFalse("the fault was not kept, so Dataverse answered again");
        _inner.Gets.Should().Be(2);
    }

    [Fact]
    public async Task Window_AWaitersOwnCancellation_EndsOnlyItsWait_NotTheSharedRead()
    {
        using var window = OpenWindow();
        using var leaving = new CancellationTokenSource();

        var leaver = window.RouteGetAsync(_inner, RightsPath, leaving.Token);
        var stayer = window.RouteGetAsync(_inner, RightsPath, default);
        leaving.Cancel();
        _inner.Release(); // the answer arrives only after the leaver left

        await FluentActions.Awaiting(() => leaver).Should().ThrowAsync<OperationCanceledException>();
        (await stayer).IsSuccess.Should().BeTrue();
        _inner.Gets.Should().Be(1);
        _inner.Tokens.Should().ContainSingle().Which.IsCancellationRequested.Should().BeFalse();
    }

    /// <remarks>
    /// Each read gets its own answer, and the pre-write read answers LAST, so a missing generation check would let its answer
    /// overwrite the post-write one. The pre-write answer is a success (a 2xx with other rights): a 403 is never kept whatever
    /// the generation, so it could not tell the check's presence apart.
    /// </remarks>
    [Fact]
    public async Task Window_ARecordAccessReadInFlightAcrossAWrite_IsNeitherJoinedNorKept()
    {
        var inner = new GatedClient { GatePerCall = true };
        using var window = OpenWindow();

        var before = window.RouteGetAsync(inner, RightsPath, default);
        window.ForgetRecordAccess(); // a write through the caller's client, or the end of a step
        var after = window.RouteGetAsync(inner, RightsPath, default);
        inner.Gets.Should().Be(2, "a read started before the write is not joined after it");

        inner.ReleaseCall(1, Rights("ReadAccess, AppendToAccess"));
        (await after).Body!.Value.GetProperty("AccessRights").GetString().Should().Be("ReadAccess, AppendToAccess");
        inner.ReleaseCall(0, Rights("ReadAccess"));
        (await before).Body!.Value.GetProperty("AccessRights").GetString().Should().Be("ReadAccess", "its own waiter still gets its own answer");

        var third = await window.RouteGetAsync(inner, RightsPath, default);
        inner.Gets.Should().Be(2, "the read started after the write is kept");
        third.Body!.Value.GetProperty("AccessRights").GetString().Should().Be(
            "ReadAccess, AppendToAccess", "the read started before the write is not kept over the post-write answer");
    }

    private static DataverseUserResponse Rights(string rights) =>
        DataverseUserResponse.Ok(200, JsonSerializer.SerializeToElement(new { AccessRights = rights }));

    [Fact]
    public async Task Window_ASuspendedOrClosedWindow_SharesNoRead()
    {
        var window = OpenWindow();
        window.Close();

        var first = window.RouteGetAsync(_inner, RightsPath, default);
        var second = window.RouteGetAsync(_inner, RightsPath, default);
        _inner.Gets.Should().Be(2, "a closed window keeps and shares nothing");
        _inner.Release();
        _inner.Release();
        await Task.WhenAll(first, second);
    }
}
