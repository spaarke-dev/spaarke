using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Tests.Services.Communication;
using Xunit;

namespace Sprk.Bff.Api.Tests.DataMutation.Rules;

/// <summary>
/// spaarke-rules-engine-r1 task 405ag slice 4: after an accepted change of the right, family or type of a person's Action the writer reads the Action's engine
/// rows once more. A row there is now gives one warning with an event id of its own. The writer's answer and what it wrote stay the same, whatever that read says.
/// The routes over the re-file core are in <c>SecureChildOwnershipAiToolTests.EngineEventDeadlines</c>, Repair in <c>RecordRepairModeTests.EngineEventLock</c>.
/// </summary>
public partial class EngineEventRegardingLockPathTests
{
    private readonly CapturingLogger<DataverseUpdateHandler> _log = new();
    private Action? _duringTheWrite;

    private List<LogEntry> Signals => _log.Entries.Where(e => e.EventId == RulesExecutionEvents.ActionChangedWithEngineRow).ToList();

    private int ReadsOfTheRows => _stored.Asked.Count(read => read == "any row");

    /// <summary>Each writer of this file, by a write that files nothing and by one that files the event where it has both.</summary>
    public static TheoryData<string, string> WritersAndChanges() => new()
    {
        { "output mapping", "re-file right" }, { "output mapping", "re-file family" }, { "output mapping", "re-type code" }, { "output mapping", "re-type lookup" },
        { "update record", "re-file right" }, { "update record", "re-file family" }, { "update record", "re-type code" }, { "update record", "re-type lookup" },
        { "push", "re-type code" },
        { "re-file core", "re-file right" }, { "re-file core", "re-file family" },
    };

    public static TheoryData<string, string> Writers() => new()
    {
        { "output mapping", "re-type code" }, { "update record", "re-type code" }, { "push", "re-type code" }, { "re-file core", "re-file right" },
    };

    /// <summary>What the writer answers, in one text.</summary>
    private async Task<string> AnswerOf(string writer, string change)
    {
        _writes.Setup(w => w.UpdateExistingRecordFieldsAsync(
                Event, Row, It.IsAny<Dictionary<string, object?>>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                _duringTheWrite?.Invoke();
                return Task.CompletedTask;
            });

        switch (writer)
        {
            case "output mapping":
                await OutputMapping(ARealChange(change));
                return "no refusal";
            case "update record":
                await UpdateRecord(ARealChange(change));
                return "no refusal";
            case "push":
                var pushed = await PushTo([Row]);
                return JsonSerializer.Serialize(new { pushed.Updated, pushed.Failed, pushed.Skipped, pushed.Errors, pushed.FieldResults });
            default:
                TheCaller();
                var outcome = await RefileWith(ItemOf(change));
                return JsonSerializer.Serialize(new { outcome.Written, outcome.NotARefile, outcome.Denied, outcome.OwnerRefusal?.RefusalCode, Client = outcome.ClientFailure?.StatusCode });
        }
    }

    [Theory(DisplayName = "405ag must fire: an engine row made while the Action was changed gives one warning with its own event id; the writer's answer stays")]
    [MemberData(nameof(WritersAndChanges))]
    public async Task ARowMadeDuringTheChange_IsLogged_AndTheAnswerStays(string writer, string change)
    {
        APersonsAction(withRow: false);
        var usual = await AnswerOf(writer, change);
        _duringTheWrite = () => _stored.AnEngineRow(Row, OldRight);

        var answer = await AnswerOf(writer, change);

        answer.Should().Be(usual);
        var signal = Signals.Should().ContainSingle().Subject;
        (signal.Level, signal.EventId.Id, signal.Exception).Should().Be((LogLevel.Warning, 50536, null));
        signal.Message.Should().Contain(Row.ToString("D")).And.NotContain("US-PAT");
        foreach (var named in new[] { OldRight, OldFamily, Right, Family })
            signal.Message.Should().NotContain(named.ToString("D"));
        _stored.Events.Should().HaveCount(2, "nothing is repaired, and the row that was made stays");
    }

    [Theory(DisplayName = "405ag must not fire: no engine row after the change: the rows are read once more, and nothing is logged")]
    [MemberData(nameof(WritersAndChanges))]
    public async Task NoRow_LogsNothing(string writer, string change)
    {
        APersonsAction(withRow: false);
        var before = -1;
        _duringTheWrite = () => before = ReadsOfTheRows;

        await AnswerOf(writer, change);

        (before, ReadsOfTheRows).Should().Be((1, 2), "the lock reads them before the write, the writer once more after it");
        _log.Entries.Should().NotContain(e => e.Level >= LogLevel.Warning && e.Message.Contains("engine row"), "the writer's own warnings say nothing of one");
    }

    [Theory(DisplayName = "405ag must not fire: the stored value sent again on an Action with engine rows is no change, so the rows are not read again")]
    [MemberData(nameof(Changes))]
    public async Task TheSameValue_LogsNothing(string change)
    {
        APersonsAction(withRow: true);
        TheCaller();

        await OutputMapping(StoredAgain(change));
        await UpdateRecord(StoredAgain(change));
        await RefileWith(ItemOf(change, storedAgain: true));

        ReadsOfTheRows.Should().Be(0);
        Signals.Should().BeEmpty();
    }

    [Theory(DisplayName = "405ag: a second read that fails is logged as that, with no text of the fault; the writer's answer stays")]
    [MemberData(nameof(Writers))]
    public async Task AFailedSecondRead_IsLogged_AndTheAnswerStays(string writer, string change)
    {
        APersonsAction(withRow: false);
        var usual = await AnswerOf(writer, change);
        foreach (var fault in new Exception[] { new TimeoutException("Test: a client's words."), new TaskCanceledException("Test: a client's words.") })
        {
            _log.Entries.Clear();
            _stored.AnyRowFault = null;
            _duringTheWrite = () => _stored.AnyRowFault = fault;

            (await AnswerOf(writer, change)).Should().Be(usual);

            var entry = _log.Entries.Should().ContainSingle(e => e.Level >= LogLevel.Warning).Subject;
            entry.EventId.Should().NotBe(RulesExecutionEvents.ActionChangedWithEngineRow, "whether there is a row is not known");
            entry.Message.Should().Contain(Row.ToString("D")).And.Contain(fault.GetType().Name).And.NotContain("words");
            entry.Exception.Should().BeNull();
        }
    }

    [Theory(DisplayName = "405ag: the writer answers without waiting for the second read; a row that read finds later is still logged")]
    [MemberData(nameof(Writers))]
    public async Task ASecondReadThatTakesLong_DelaysNothing(string writer, string change)
    {
        APersonsAction(withRow: false);
        var usual = await AnswerOf(writer, change);
        var answered = new TaskCompletionSource();
        var logged = new TaskCompletionSource<(LogLevel, string)>(TaskCreationOptions.RunContinuationsAsynchronously);
        _duringTheWrite = () =>
        {
            _stored.AnyRowWaitsFor = answered.Task;
            _stored.AnEngineRow(Row, OldRight);
        };

        (await Task.Run(() => AnswerOf(writer, change)).WaitAsync(TimeSpan.FromSeconds(30))).Should().Be(usual);

        Signals.Should().BeEmpty("the read has given no answer yet");
        _log.Intercept = (level, message) => logged.TrySetResult((level, message));
        answered.SetResult();
        var (loggedAs, text) = await logged.Task.WaitAsync(TimeSpan.FromSeconds(30));
        loggedAs.Should().Be(LogLevel.Warning);
        text.Should().Contain(Row.ToString("D"));
    }

    [Theory(DisplayName = "405ag must not fire: a write that failed is no change, so the rows are not read again and nothing is said of one")]
    [MemberData(nameof(Writers))]
    public async Task AWriteThatFails_GivesNoSignal(string writer, string change)
    {
        APersonsAction(withRow: false);
        _duringTheWrite = () =>
        {
            _stored.AnEngineRow(Row, OldRight);
            throw new HttpRequestException("Test: Dataverse refused the write.");
        };

        try
        {
            await AnswerOf(writer, change);
        }
        catch (HttpRequestException)
        {
            // The writer's own answer to a write that failed; the push gives it as the child's entry.
        }

        ReadsOfTheRows.Should().Be(1, "the lock's read alone");
        Signals.Should().BeEmpty();
    }

    [Theory(DisplayName = "405ag: a type alone files the event nowhere, so the re-file core writes nothing and gives no signal; it hands the accepted change to the caller that writes")]
    [InlineData("re-type code")]
    [InlineData("re-type lookup")]
    public async Task RefileCore_ATypeAlone_IsHandedToTheCallerThatWrites(string change)
    {
        APersonsAction(withRow: false);
        TheCaller();

        var outcome = await RefileWith(ItemOf(change));

        outcome.NotARefile.Should().BeTrue();
        outcome.ActionChange!.Change!.Value.ActionId.Should().Be(Row);
        ReadsOfTheRows.Should().Be(1);
    }
}
