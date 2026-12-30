using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Tests.Services.Rules.Closures;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution;

/// <summary>
/// spaarke-rules-engine-r1 task 409a (design D1): the engine writer's close. One all-or-nothing conditional write of the outcome, the status triple
/// built by its owner (<see cref="EventStateColumns.AddStatus"/>), the close's run id and the closer in the provenance; the status mapping; and the
/// refusals that keep a close off the field-update route and a field update off the close.
/// </summary>
public sealed class EngineEventWriterCloseTests
{
    private static readonly Guid Run = Guid.Parse("40900000-0000-4000-8000-00000000707a");
    private static readonly EngineRunRoute Route = new(EngineRunKind.Closure, Run);
    private static readonly int Completed = CompletionOutcomeChoice.Of(ContentCompletionOutcome.Completed);

    private readonly ClosureTestRig _rig = new();

    private static EngineEventStamp Stamp => new(EventOutcomeTestData.RuleKey, "3", "2027.Q1-full-draft", EventOutcomeTestData.ContentHash);

    private static EngineEventUpdate Close(Guid id, int outcome, DateOnly? date = null) => new(id, Stamp)
    {
        CompletionOutcome = outcome,
        StatusCode = EngineEventWriter.ClosureStatusFor(outcome),
        CompletedDate = EngineEventWriter.ClosureStatusFor(outcome) == EventStatusCode.Completed ? date ?? new DateOnly(2027, 1, 15) : null,
        ClosedBy = ClosureTestRig.Person,
        ClosedOn = date ?? new DateOnly(2027, 1, 15),
        ExpectedSourceActionId = ClosureTestRig.SourceAction,
        ExpectedRightId = ClosureTestRig.Right,
    };

    [Theory(DisplayName = "409a D1: Completed maps to statuscode Completed; every other outcome, Closed by block included, to Closed")]
    [InlineData(ContentCompletionOutcome.Completed, EventStatusCode.Completed)]
    [InlineData(ContentCompletionOutcome.Extended, EventStatusCode.Closed)]
    [InlineData(ContentCompletionOutcome.Waived, EventStatusCode.Closed)]
    [InlineData(ContentCompletionOutcome.Abandoned, EventStatusCode.Closed)]
    [InlineData(ContentCompletionOutcome.Missed, EventStatusCode.Closed)]
    [InlineData(ContentCompletionOutcome.NotApplicable, EventStatusCode.Closed)]
    public void StatusMapping(ContentCompletionOutcome outcome, int status)
    {
        EngineEventWriter.ClosureStatusFor(CompletionOutcomeChoice.Of(outcome)).Should().Be(status);
        EngineEventWriter.ClosureStatusFor(CompletionOutcomeChoice.ClosedByBlock).Should().Be(EventStatusCode.Closed);
    }

    [Fact(DisplayName = "409a D1: one conditional write carries the outcome, the owner-built status triple (SDK values), the run id only, and the closer in the provenance")]
    public async Task Close_WritesTheOutcomeStatusRunAndCloser_InOneWrite()
    {
        var result = await _rig.Writer().CloseAsync(Route, [Close(ClosureTestRig.TaskA, Completed, new DateOnly(2027, 1, 15))], CancellationToken.None);

        result.Outcome.Should().Be(EngineEventWriteOutcome.Written);
        var fields = _rig.Writes.Should().ContainSingle().Subject.Should().ContainSingle().Subject.Fields;
        fields.Keys.Should().BeEquivalentTo(
            [EventStateColumns.StatusCode, EventStateColumns.StateCode, EventStateColumns.CompletedDate, EngineEventColumns.CompletionOutcome,
             EngineEventColumns.RunId, EngineEventColumns.FieldProvenance],
            "no rule stamp is rewritten by a person's close (decision 4)");
        fields[EventStateColumns.StatusCode].Should().Be(new OptionSetValue(EventStatusCode.Completed));
        fields[EventStateColumns.StateCode].Should().Be(new OptionSetValue(EventStatusCode.StateActive));
        fields[EventStateColumns.CompletedDate].Should().Be(new DateTime(2027, 1, 15, 0, 0, 0, DateTimeKind.Unspecified));
        fields[EngineEventColumns.CompletionOutcome].Should().Be(new OptionSetValue(Completed));
        fields[EngineEventColumns.RunId].Should().Be(Run.ToString("D"));
        ((string)fields[EngineEventColumns.FieldProvenance]).Should().Contain("\"closedBy\":\"" + ClosureTestRig.Person.ToString("D")).And.Contain("\"source\":\"Human\"").And.Contain("\"closedOn\":\"2027-01-15\"");
    }

    [Fact(DisplayName = "409a D1/D3: a row that is not open work refuses the whole close; nothing is written")]
    public async Task NotOpenRow_RefusesTheWholeClose()
    {
        var result = await _rig.Writer().CloseAsync(Route,
            [Close(ClosureTestRig.TaskA, Completed), Close(ClosureTestRig.ClosedSiblingC, CompletionOutcomeChoice.ClosedByBlock)], CancellationToken.None);

        result.Should().BeEquivalentTo(EngineEventWriteResult.Refused(EngineEventWriter.NotOpenCode));
        _rig.Writes.Should().BeEmpty();
    }

    [Fact(DisplayName = "409a D3: a row changed between the read and the write is a Conflict and no row is written")]
    public async Task ChangedRow_IsAConflict_AndNothingIsWritten()
    {
        _rig.ChangeBeforeWrite = ClosureTestRig.SiblingB;

        var result = await _rig.Writer().CloseAsync(Route,
            [Close(ClosureTestRig.TaskA, Completed), Close(ClosureTestRig.SiblingB, CompletionOutcomeChoice.ClosedByBlock)], CancellationToken.None);

        result.Outcome.Should().Be(EngineEventWriteOutcome.Conflict);
        _rig.Writes.Should().BeEmpty();
        _rig.Status(ClosureTestRig.TaskA).Should().Be(EventStatusCode.Open);
    }

    private static readonly Dictionary<string, Func<EngineEventUpdate, EngineEventUpdate>> Malformed = new()
    {
        ["no person"] = c => c with { ClosedBy = null },
        ["an empty person"] = c => c with { ClosedBy = Guid.Empty },
        ["no outcome"] = c => c with { CompletionOutcome = null },
        ["an outcome outside the choice"] = c => c with { CompletionOutcome = 42 },
        ["a status that is not the outcome's"] = c => c with { StatusCode = EventStatusCode.Closed },
        ["a Completed status without a date"] = c => c with { CompletedDate = null },
        ["a field member"] = c => c with { FinalDueDate = new DateOnly(2027, 6, 30) },
        ["an acceptance person"] = c => c with { AcceptedBy = ClosureTestRig.Person },
        ["no expected source Action"] = c => c with { ExpectedSourceActionId = null },
        ["an empty expected source Action"] = c => c with { ExpectedSourceActionId = Guid.Empty },
        ["no expected right"] = c => c with { ExpectedRightId = null },
        ["an empty expected right"] = c => c with { ExpectedRightId = Guid.Empty },
        ["no close date"] = c => c with { ClosedOn = null },
        ["a completed date that is not the close date"] = c => c with { ClosedOn = new DateOnly(2027, 1, 14) },
    };

    public static TheoryData<string> MalformedCloses() => new(Malformed.Keys);

    [Theory(DisplayName = "409a: a malformed close is refused before any read or write")]
    [MemberData(nameof(MalformedCloses))]
    public async Task MalformedClose_IsRefused(string because)
    {
        var mutate = Malformed[because];
        var result = await _rig.Writer().CloseAsync(Route, [mutate(Close(ClosureTestRig.TaskA, Completed))], CancellationToken.None);

        result.Should().BeEquivalentTo(EngineEventWriteResult.Refused(EngineEventWriter.CloseShapeCode), because);
        _rig.Writes.Should().BeEmpty();
    }

    [Fact(DisplayName = "409a: a Closed status with a completed date, and the same row twice, are refused")]
    public async Task DateWithClosed_AndRepeatedRow_AreRefused()
    {
        var withDate = Close(ClosureTestRig.TaskA, CompletionOutcomeChoice.ClosedByBlock) with { CompletedDate = new DateOnly(2027, 1, 15) };
        (await _rig.Writer().CloseAsync(Route, [withDate], CancellationToken.None)).ReasonCode.Should().Be(EngineEventWriter.CloseShapeCode);

        var twice = Close(ClosureTestRig.TaskA, Completed);
        (await _rig.Writer().CloseAsync(Route, [twice, twice], CancellationToken.None)).ReasonCode.Should().Be(EngineEventWriter.CloseShapeCode);
        _rig.Writes.Should().BeEmpty();
    }

    [Fact(DisplayName = "405an: the kind of the mark \"deleted by a person\" writes no engine event: an update and a close on it are refused, and nothing is written")]
    public async Task TheKindOfADeletionMark_WritesNoEvent()
    {
        var route = new EngineRunRoute(EngineRunKind.ActionDeleted, Run);

        (await _rig.Writer().UpdateAsync(route, new EngineEventUpdate(ClosureTestRig.TaskA, Stamp) { FinalDueDate = new DateOnly(2027, 6, 30) }, CancellationToken.None)).ReasonCode
            .Should().Be(EngineEventWriter.CloseRouteCode);
        (await _rig.Writer().CloseAsync(route, [Close(ClosureTestRig.TaskA, Completed)], CancellationToken.None)).ReasonCode.Should().Be(EngineEventWriter.CloseRouteCode);
        _rig.Writes.Should().BeEmpty();
    }

    [Theory(DisplayName = "409a: a close on any route but Closure is refused; a close or closure member on the field-update route is refused")]
    [InlineData((int)EngineRunKind.Evaluation)]
    [InlineData((int)EngineRunKind.HeldChangeAccept)]
    public async Task Routes_AreKeptApart(int kind)
    {
        var other = new EngineRunRoute((EngineRunKind)kind, Run);

        (await _rig.Writer().CloseAsync(other, [Close(ClosureTestRig.TaskA, Completed)], CancellationToken.None)).ReasonCode
            .Should().Be(EngineEventWriter.CloseRouteCode);
        (await _rig.Writer().UpdateAsync(Route, new EngineEventUpdate(ClosureTestRig.TaskA, Stamp) { FinalDueDate = new DateOnly(2027, 6, 30) }, CancellationToken.None)).ReasonCode
            .Should().Be(EngineEventWriter.CloseRouteCode);
        (await _rig.Writer().UpdateAsync(other, Close(ClosureTestRig.TaskA, Completed), CancellationToken.None)).ReasonCode
            .Should().Be(EngineEventWriter.CloseRouteCode);
        _rig.Writes.Should().BeEmpty();
    }
}
