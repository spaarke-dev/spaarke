using System.Data;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Engine;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// #4980: the Dataverse client can send the stage write once more by itself, so after a version conflict the stored right decides. It holds every
/// column written: the move is saved and is followed as after any save. It does not: 409. It cannot be read: 500, and a reopen is still signalled.
/// </summary>
public partial class IpStageChangeTests
{
    private const string NotConfirmedDetail = "The change could not be confirmed. Reload the record to see whether it was saved before trying again.";

    /// <summary>The application's reads of the columns a write set.</summary>
    private readonly List<(string[] Columns, CancellationToken Token)> _heldReads = [];
    private Dictionary<string, object>? _sent;

    /// <summary>What the right answers to that read; unless a test says otherwise, it holds nothing of what was sent.</summary>
    private Func<CancellationToken, Task<Entity>> _heldRow = _ => Task.FromResult(new Entity("sprk_ipright", RightId));

    private void TheRightIsReadAfterAConflict() =>
        _appOnly.Setup(e => e.RetrieveAsync("sprk_ipright", RightId, It.Is<string[]>(c => c.Contains("sprk_st27state")), It.IsAny<CancellationToken>()))
            .Returns((string _, Guid _, string[] columns, CancellationToken token) =>
            {
                _heldReads.Add((columns, token));
                return _heldRow(token);
            });

    /// <summary>The columns sent, as Dataverse answers them: an empty one is absent, and a lookup carries its name.</summary>
    private static Entity Holding(Dictionary<string, object> fields)
    {
        var row = new Entity("sprk_ipright", RightId);
        foreach (var (column, value) in fields)
        {
            if (value is not DBNull)
            {
                row[column] = value switch
                {
                    EntityReference reference => new EntityReference(reference.LogicalName, reference.Id) { Name = "A name" },
                    OptionSetValue option => new OptionSetValue(option.Value),
                    _ => value,
                };
            }
        }

        return row;
    }

    /// <summary>The write is answered with a version conflict. The right then holds what was sent, changed by <paramref name="byAnother"/>.</summary>
    private void TheWriteConflicts(Action<Entity>? byAnother = null, Action? meanwhile = null) =>
        _appOnly.Setup(e => e.UpdateIfRowVersionMatchesAsync(
                It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, string version, Dictionary<string, object> fields, CancellationToken _) =>
            {
                _sent = fields;
                var row = Holding(fields);
                if (byAnother is null)
                    _writes.Add((table, id, version, fields));
                else
                    byAnother(row);
                _heldRow = _ => Task.FromResult(row);
                meanwhile?.Invoke();
                return Task.FromException(new DBConcurrencyException("the row version moved"));
            });

    /// <summary>A stage change with both things that follow a save wired: the creating Action's raise and the reopen signal.</summary>
    private Task<IResult> ChangeAndFollow(Guid stage, CancellationToken ct = default, TimeProvider? clock = null)
    {
        GatewayAnswers(new IpRaiseOutcome(IpRaiseOutcomeKind.Enqueued, "test.enqueued"));
        var raiser = RaiserForStage();
        return IpStageChange.ApplyAsync(RightId, JsonSerializer.SerializeToElement(To(stage)), _caller, _appOnly.Object, Access, _reopenLog, "trace-4980",
            ct, clock ?? new FixedClock(Now), confirmed: new IpStageChange.ConfirmedRaise(() => raiser, RaiseToken),
            resolveGateway: () => _reopenGateway.Object);
    }

    private void NothingFollowedASave()
    {
        _raiseActions.Should().BeEmpty();
        _raiseEngine.Calls.Should().BeEmpty();
        _reopenLog.Messages.Should().NotContain(m => m.Contains("moved to stage"));
    }

    [Fact]
    public async Task Conflict_TheRightHoldsEveryColumnSent_Is204_AndTheMoveIsFollowedAsAfterAnySave()
    {
        StoredClosedAs(NotFiled);
        TheWriteConflicts();

        (await ChangeAndFollow(Granted)).Should().BeOfType<NoContent>();

        _sent!.Keys.Should().Contain(IpKeyChangePerson.Column, "the person is one of the columns compared");
        _heldReads.Should().ContainSingle().Which.Columns.Should().BeEquivalentTo(_sent.Keys);
        _raiseEngine.Calls.Should().ContainSingle().Which.ActingUserId.Should().Be(ActingUser);
        _reopens.Should().ContainSingle().Which.Should().Be((RightId, 7L, ActingUser, CancellationToken.None, 1));
        _reopenLog.Messages.Should().ContainSingle(m => m.Contains("moved to stage GRANTED") && m.Contains(ActingUser.ToString("D")));
        _reopenLog.Entries.Should().ContainSingle(e => e.Message.Contains(IpProcessingJobStore.LandedAfterFaultCode))
            .Which.Level.Should().Be(LogLevel.Warning);
        _reopenLog.Messages.Should().NotContain(m => m.Contains("refused at the write"));
        ReopenErrors.Should().BeEmpty();
    }

    [Fact]
    public async Task Conflict_TheRightHoldsTheStampedApproval_Is204()
    {
        TheWriteConflicts();

        (await ChangeAndFollow(ApprovedToFile)).Should().BeOfType<NoContent>();

        _sent!.Should().ContainKey("sprk_approvedtofileon").And.ContainKey("sprk_approvedbyuserid");
        _heldReads.Should().ContainSingle();
    }

    [Theory]
    [InlineData("another stage")]
    [InlineData("the same stage by another person")]
    [InlineData("the same stage by nobody named")]
    [InlineData("another lifecycle")]
    [InlineData("a closed reason the write clears")]
    public async Task Conflict_TheRightHoldsSomethingElse_Is409_AndNothingFollows(string held)
    {
        StoredClosedAs(NotFiled);
        TheWriteConflicts(row =>
        {
            switch (held)
            {
                case "another stage": row["sprk_stageid"] = new EntityReference("sprk_ipstage_ref", Filed); break;
                case "the same stage by another person": row[IpKeyChangePerson.Column] = new EntityReference("systemuser", OtherUser); break;
                case "the same stage by nobody named": row.Attributes.Remove(IpKeyChangePerson.Column); break;
                case "another lifecycle": row["sprk_lifecycle"] = new OptionSetValue((int)Pending); break;
                default: row["sprk_closedreasonid"] = new EntityReference("sprk_ipclosedreason_ref", NotFiled); break;
            }
        });

        Problem(await ChangeAndFollow(Granted), StatusCodes.Status409Conflict, IpErrorCodes.ChangeConflict).ProblemDetails.Detail.Should().Be(
            "The record changed while this change was being checked, so nothing was changed. Reload it and try again.");

        _heldReads.Should().ContainSingle();
        _reopens.Should().BeEmpty();
        NothingFollowedASave();
        _reopenLog.Messages.Should().NotContain(m => m.Contains(IpProcessingJobStore.LandedAfterFaultCode));
    }

    [Theory]
    [InlineData("the read fails")]
    [InlineData("the read finds no row")]
    public async Task Conflict_TheRightCannotBeRead_Is500NotConfirmed_AndAReopenIsSignalled(string read)
    {
        StoredClosedAs(NotFiled);
        TheWriteConflicts(meanwhile: () =>
        {
            NowStoredAt(Granted, InForce, version: 8);
            _heldRow = _ => read == "the read fails"
                ? Task.FromException<Entity>(new TimeoutException("scripted fault text"))
                : Task.FromResult<Entity>(null!);
        });

        Problem(await ChangeAndFollow(Granted), StatusCodes.Status500InternalServerError, IpErrorCodes.SaveNotConfirmed)
            .ProblemDetails.Detail.Should().Be(NotConfirmedDetail);

        _reopens.Should().ContainSingle();
        ReopenErrors.Should().ContainSingle(m => m.Contains("the write faulted"));
        NothingFollowedASave();
        _reopenLog.Messages.Should().NotContain(m => m.Contains("scripted fault text"));
    }

    [Fact]
    public async Task Conflict_TheReadDoesNotEnd_Is500NotConfirmed_AfterItsTimeLimit()
    {
        StoredClosedAs(NotFiled);
        var clock = new FakeTimeProvider(Now);
        var asked = new TaskCompletionSource();
        TheWriteConflicts(meanwhile: () =>
        {
            NowStoredAt(Granted, InForce, version: 8);
            // A read that does not end, not even with its token.
            _heldRow = _ =>
            {
                asked.SetResult();
                return new TaskCompletionSource<Entity>().Task;
            };
        });

        var change = ChangeAndFollow(Granted, clock: clock);
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(10));
        clock.Advance(IpProcessingJobStore.MaxLandingRead - TimeSpan.FromSeconds(1));
        change.IsCompleted.Should().BeFalse();
        clock.Advance(TimeSpan.FromSeconds(1));

        Problem(await change.WaitAsync(TimeSpan.FromSeconds(10)), StatusCodes.Status500InternalServerError, IpErrorCodes.SaveNotConfirmed);
        _heldReads.Should().ContainSingle().Which.Token.IsCancellationRequested.Should().BeTrue();
        _reopens.Should().ContainSingle();
        NothingFollowedASave();
    }

    [Fact]
    public async Task Conflict_TheCallerGoneMeanwhile_DoesNotStopTheRead()
    {
        using var request = new CancellationTokenSource();
        TheWriteConflicts(meanwhile: () =>
        {
            var row = Holding(_sent!);
            _heldRow = token =>
            {
                token.ThrowIfCancellationRequested();
                return Task.FromResult(row);
            };
            request.Cancel();
        });

        (await ChangeAndFollow(Filed, request.Token)).Should().BeOfType<NoContent>();

        request.IsCancellationRequested.Should().BeTrue();
        _heldReads.Should().ContainSingle().Which.Token.Should().NotBe(request.Token);
        _raiseEngine.Calls.Should().ContainSingle();
    }

    [Fact]
    public async Task ASaveWithoutAConflict_DoesNotReadTheRightAgain()
    {
        (await ChangeAndFollow(Filed)).Should().BeOfType<NoContent>();

        _writes.Should().ContainSingle();
        _heldReads.Should().BeEmpty();
    }
}
