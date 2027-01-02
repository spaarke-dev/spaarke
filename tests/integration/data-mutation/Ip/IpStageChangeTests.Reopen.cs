using System.Data;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Engine;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// Rules-engine task 405d: a move from Closed to an active stage through this route tells the rules engine once, with the version the write was conditional on
/// (<see cref="IpReopenRaise"/>). No other move does. The person's answer never depends on it, and a signal that was not taken, or a write whose outcome is
/// not known, always leaves an Error.
/// </summary>
public partial class IpStageChangeTests
{
    private readonly Mock<IIpRulesEngineGateway> _reopenGateway = new(MockBehavior.Strict);
    private readonly List<(Guid Right, long Version, Guid Person, CancellationToken Token, int WritesBefore)> _reopens = [];
    private readonly IpCreatingActionRaiseTests.ListLogger<IpStageChangeTests> _reopenLog = new();

    private void GatewayAnswers(IpRaiseOutcome outcome) =>
        _reopenGateway.Setup(g => g.RaiseReopenedAsync(It.IsAny<Guid>(), It.IsAny<long>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Returns((Guid right, long version, Guid person, CancellationToken token) =>
            {
                _reopens.Add((right, version, person, token, _writes.Count));
                return Task.FromResult(outcome);
            });

    private Task<IResult> ChangeAndSignal(object body, Func<IIpRulesEngineGateway?>? resolve = null, CancellationToken ct = default)
    {
        if (!_reopenGateway.Setups.Any())
            GatewayAnswers(new IpRaiseOutcome(IpRaiseOutcomeKind.Enqueued, "test.enqueued"));
        return IpStageChange.ApplyAsync(RightId, JsonSerializer.SerializeToElement(body), _caller, _appOnly.Object, Access, _reopenLog, "trace-405d",
            ct, new FixedClock(Now), _records, resolveGateway: resolve ?? (() => _reopenGateway.Object));
    }

    private void StoredClosedAs(Guid reason)
    {
        StoredAt(ClosedStage, Closed);
        _caller.Rows[$"sprk_iprights({RightId:D})"]["_sprk_closedreasonid_value"] = reason.ToString("D");
    }

    /// <summary>The write faults with no answer, and Dataverse holds what <paramref name="stored"/> leaves.</summary>
    private void TheWriteHasNoKnownOutcome(Action stored) => TheWriteFaults(new TimeoutException("scripted"), stored);

    /// <summary>Either write of the right: the application's, or the writer's transaction.</summary>
    private void TheWriteFaults(Exception fault, Action stored)
    {
        _appOnly.Setup(e => e.UpdateIfRowVersionMatchesAsync(
                It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                stored();
                return Task.FromException(fault);
            });
        TheTransactionFaults(fault is DBConcurrencyException ? Fault(VersionMoved) : fault, _ => stored());
    }

    private void NowStoredAt(Guid stage, long lifecycle, long version)
    {
        StoredAt(stage, lifecycle);
        _caller.Rows[$"sprk_iprights({RightId:D})"]["versionnumber"] = version;
    }

    private IEnumerable<string> ReopenErrors => _reopenLog.Entries.Where(e => e.Level == LogLevel.Error).Select(e => e.Message);

    public static TheoryData<Guid> ReasonsARoutineReopenLeaves => new() { NotFiled, Abandoned };

    [Theory]
    [MemberData(nameof(ReasonsARoutineReopenLeaves))]
    public async Task Reopen_FromClosed_IsSignalledOnce_AfterTheWrite_WithItsVersionAndThePerson(Guid reason)
    {
        StoredClosedAs(reason);
        using var request = new CancellationTokenSource();

        (await ChangeAndSignal(To(Granted), ct: request.Token)).Should().BeOfType<NoContent>();

        _writes.Should().ContainSingle().Which.Version.Should().Be("7");
        _reopens.Should().ContainSingle().Which.Should().Be((RightId, 7L, ActingUser, CancellationToken.None, 1));
        ReopenErrors.Should().BeEmpty();
        _reopenLog.Messages.Should().Contain(m => m.Contains("test.enqueued") && m.Contains(RightId.ToString("D")));
    }

    [Theory]
    [InlineData("from Planned")]
    [InlineData("from no stage")]
    [InlineData("from an active stage")]
    [InlineData("closed to closed")]
    [InlineData("closed to Planned")]
    public async Task AMoveThatIsNoReopen_IsNotSignalled(string move)
    {
        object body = To(Granted);
        switch (move)
        {
            case "from no stage": NoStage(); break;
            case "from an active stage": StoredAt(Filed, Pending); break;
            case "closed to closed":
                StoredClosedAs(NotFiled);
                body = new { sprk_stageid = ClosedStage.ToString("D"), sprk_closedreasonid = NationalPhaseFiled.ToString("D") };
                break;
            case "closed to Planned":
                StoredClosedAs(NotFiled);
                body = To(Draft);
                break;
        }

        (await ChangeAndSignal(body)).Should().BeOfType<NoContent>();

        _writes.Should().ContainSingle();
        _reopens.Should().BeEmpty();
        ReopenErrors.Should().BeEmpty();
    }

    [Theory]
    [InlineData("refused by a rule")]
    [InlineData("the caller may not write")]
    [InlineData("the version moved")]
    public async Task AReopenThatIsNotWritten_IsNotSignalled(string why)
    {
        StoredClosedAs(NotFiled);
        var status = StatusCodes.Status409Conflict;
        switch (why)
        {
            case "refused by a rule":
                _caller.Rows[$"sprk_iprights({RightId:D})"]["sprk_filingdate"] = null;
                status = StatusCodes.Status400BadRequest;
                break;
            case "the caller may not write":
                _rightsOnRight = AccessRights.Read;
                status = StatusCodes.Status403Forbidden;
                break;
            default:
                // Someone else moved the right on: its version is not the one this write was conditional on.
                TheWriteFaults(new DBConcurrencyException("the row version moved"), () => NowStoredAt(Granted, InForce, version: 8));
                break;
        }

        (await ChangeAndSignal(To(Granted))).Should().BeOfType<ProblemHttpResult>().Which.StatusCode.Should().Be(status);

        _writes.Should().BeEmpty();
        _recorded.Should().HaveCount(why == "the version moved" ? 1 : 0, "a refused change is not sent");
        _reopens.Should().BeEmpty();
        ReopenErrors.Should().BeEmpty();
    }

    [Fact]
    public async Task TheSameRequestAgain_IsNotSignalledAgain()
    {
        StoredClosedAs(NotFiled);
        await ChangeAndSignal(To(Granted));
        NowStoredAt(Granted, InForce, version: 8);
        _caller.Rows[$"sprk_iprights({RightId:D})"]["_sprk_closedreasonid_value"] = null;

        (await ChangeAndSignal(To(Granted))).Should().BeOfType<NoContent>();

        _reopens.Should().ContainSingle();
    }

    [Fact]
    public async Task ASecondReopen_IsSignalledWithItsOwnVersion()
    {
        StoredClosedAs(NotFiled);
        await ChangeAndSignal(To(Granted));
        NowStoredAt(ClosedStage, Closed, version: 9);

        await ChangeAndSignal(To(Granted));

        _reopens.Select(r => r.Version).Should().Equal(7, 9);
    }

    // =====================================================================================
    // The gateway's answer: never the person's
    // =====================================================================================

    public static TheoryData<string, LogLevel, string> SignalAnswers => new()
    {
        { "no engine", LogLevel.Information, IpRaiseOutcome.NoEngineCode },
        { "not taken yet", LogLevel.Information, RulesEngineIpGateway.ReopenNotTakenCode },
        { "enqueued", LogLevel.Information, RulesEngineIpGateway.EnqueuedCode },
        { "already enqueued", LogLevel.Information, RulesEngineIpGateway.AlreadyEnqueuedCode },
        { "refused", LogLevel.Error, "test.refused" },
        { "unavailable", LogLevel.Error, "test.unavailable" },
        { "it throws", LogLevel.Error, IpReopenRaise.FaultCode },
        { "it cannot be built", LogLevel.Error, IpReopenRaise.FaultCode },
        { "it is not registered", LogLevel.Error, IpReopenRaise.NotWiredCode },
    };

    [Theory]
    [MemberData(nameof(SignalAnswers))]
    public async Task WhateverTheGatewayDoes_TheMoveIs204_AndASignalThatWasNotTaken_IsOneError(string answer, LogLevel level, string code)
    {
        StoredClosedAs(NotFiled);
        Func<IIpRulesEngineGateway?>? resolve = null;
        switch (answer)
        {
            case "it throws":
                _reopenGateway.Setup(g => g.RaiseReopenedAsync(It.IsAny<Guid>(), It.IsAny<long>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                    .ThrowsAsync(new InvalidOperationException("scripted fault text"));
                break;
            case "it cannot be built": resolve = () => throw new InvalidOperationException("scripted fault text"); break;
            case "it is not registered": resolve = () => null; break;
            default:
                GatewayAnswers(new IpRaiseOutcome(answer switch
                {
                    "enqueued" => IpRaiseOutcomeKind.Enqueued,
                    "already enqueued" => IpRaiseOutcomeKind.AlreadyEnqueued,
                    "refused" => IpRaiseOutcomeKind.Refused,
                    "unavailable" => IpRaiseOutcomeKind.Unavailable,
                    _ => IpRaiseOutcomeKind.NoEngine,
                }, code));
                break;
        }

        (await ChangeAndSignal(To(Granted), resolve)).Should().BeOfType<NoContent>();

        var line = _reopenLog.Entries.Should().ContainSingle(e => e.Message.Contains(code)).Which;
        line.Level.Should().Be(level);
        line.Message.Should().Contain(RightId.ToString("D"));
        line.Message.Contains(IpReopenRaise.FailedCode).Should().Be(level == LogLevel.Error);
        ReopenErrors.Should().HaveCount(level == LogLevel.Error ? 1 : 0);
        _reopenLog.Messages.Should().NotContain(m => m.Contains("scripted fault text"));
    }

    [Fact]
    public async Task ACreatingActionRaiseThatFaults_DoesNotStopTheSignal()
    {
        StoredClosedAs(NotFiled);
        GatewayAnswers(IpRaiseOutcome.NoEngine);

        var result = await IpStageChange.ApplyAsync(RightId, JsonSerializer.SerializeToElement(To(Granted)), _caller, _appOnly.Object, Access, _reopenLog,
            "trace-405d", CancellationToken.None, new FixedClock(Now), _records,
            confirmed: new IpStageChange.ConfirmedRaise(() => throw new InvalidOperationException("scripted"), CallerToken),
            resolveGateway: () => _reopenGateway.Object);

        result.Should().BeOfType<NoContent>();
        _reopens.Should().ContainSingle();
    }

    // =====================================================================================
    // A write whose outcome is not known
    // =====================================================================================

    /// <summary>Whether the move's Decision Record is stored cannot be read either. The right is read again: the move is there (signalled), the version is still the conditional one (not signalled), or it cannot be told
    /// (signalled, with its own Error). The answer is the same 500, and an Error is always logged.</summary>
    [Theory]
    [InlineData("the move landed", true, false)]
    [InlineData("the write did not land", false, false)]
    [InlineData("it was moved on to another stage", true, true)]
    [InlineData("it was closed again", true, true)]
    [InlineData("the second read fails", true, true)]
    [InlineData("the second read finds no row", true, true)]
    [InlineData("the second read has no version", true, true)]
    public async Task Reopen_WithNoKnownOutcome_IsSignalledUnlessTheWriteDidNotLand(string found, bool signalled, bool cannotTell)
    {
        StoredClosedAs(NotFiled);
        _recordRead = (_, _) => Task.FromException<EntityCollection>(new TimeoutException("scripted"));
        var secondRead = new List<CancellationToken>();
        TheWriteHasNoKnownOutcome(() =>
        {
            switch (found)
            {
                case "the move landed": NowStoredAt(Granted, InForce, version: 8); break;
                case "it was moved on to another stage": NowStoredAt(Filed, Pending, version: 9); break;
                case "it was closed again": NowStoredAt(ClosedStage, Closed, version: 9); break;
            }

            _appOnly.Setup(e => e.RetrieveAsync("sprk_ipright", RightId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .Returns((string table, Guid id, string[] columns, CancellationToken token) =>
                {
                    secondRead.Add(token);
                    return found switch
                    {
                        "the second read fails" => Task.FromException<Entity>(new TimeoutException("scripted")),
                        "the second read finds no row" => Task.FromResult<Entity>(null!),
                        "the second read has no version" => Task.FromResult(new Entity(table, id)),
                        _ => Task.FromResult(IpKeyFieldChangeTests.StoredAsApplication(_caller, table, id, columns)),
                    };
                });
        });
        using var request = new CancellationTokenSource();

        var result = await ChangeAndSignal(To(Granted), ct: request.Token);

        Problem(result, StatusCodes.Status500InternalServerError, IpErrorCodes.SaveNotConfirmed).ProblemDetails.Detail.Should().Be(
            "The change could not be confirmed. Reload the record to see whether it was saved before trying again.");
        secondRead.Should().Equal(CancellationToken.None);
        _reopens.Should().HaveCount(signalled ? 1 : 0);
        if (signalled)
            _reopens.Single().Should().Be((RightId, 7L, ActingUser, CancellationToken.None, 0));
        _h.Log.Entries.Should().ContainSingle(e => e.Level == LogLevel.Error, "the writer always leaves an Error")
            .Which.Message.Should().Contain(_recorded.Should().ContainSingle().Subject.Requests.OfType<CreateRequest>().Single().Target.Id.ToString());
        ReopenErrors.Count(m => m.Contains(IpStageChange.ReopenOutcomeUnknownCode) && m.Contains(RightId.ToString("D"))).Should().Be(cannotTell ? 1 : 0);
        _reopenLog.Messages.Should().NotContain(m => m.Contains("moved to stage"), "the move is not known");
    }

    [Fact]
    public async Task AnotherMove_WithNoKnownOutcome_IsNotReadAgain_AndNotSignalled()
    {
        StoredAt(Filed, Pending);
        var reads = 0;
        TheWriteHasNoKnownOutcome(() => reads = _caller.Reads.Count);

        Problem(await ChangeAndSignal(To(Granted)), StatusCodes.Status500InternalServerError, IpErrorCodes.SaveNotConfirmed);

        _caller.Reads.Should().HaveCount(reads);
        _reopens.Should().BeEmpty();
    }
}
