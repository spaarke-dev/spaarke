using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;
using Sprk.Bff.Api.Tests.Services.Rules.Closures;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Fields;

/// <summary>spaarke-rules-engine-r1 task 408b-2: the id of a close with a list in the Task's provenance: read strictly, kept with what the version does not know, and written only in the shape of such a close.</summary>
public sealed class FieldProvenanceCloseIdTests
{
    private const string Id = "408b0000-0000-4000-8000-0000000000aa";
    private const string OtherId = "408b0000-0000-4000-8000-0000000000bb";
    private static readonly Guid Run = Guid.Parse(Id);

    private static string Text(string members, string column = EngineEventColumns.CompletionOutcome) =>
        "{\"v\":1,\"fields\":{\"" + column + "\":{\"source\":\"Human\",\"hash\":\"sha256:x\"" + members + "}}}";

    [Fact(DisplayName = "408b-2: the close id is read from the one entry on the outcome, and from nowhere else")]
    public void CloseId_IsReadStrictly()
    {
        FieldProvenance.CloseIdOf(Text($",\"closeId\":\"{Id}\"")).Should().Be(Run);

        string?[] none =
        [
            null, "", "not JSON", Text(""), Text(",\"closeId\":\"\""), Text(",\"closeId\":7"), Text($",\"closeId\":\"{Guid.Empty:D}\""), Text($",\"CloseId\":\"{Id}\""),
            Text($",\"closeId\":\"{Id.ToUpperInvariant()}\""), Text($",\"closeId\":\"{OtherId}\",\"closeId\":\"{Id}\""), Text($",\"CloseId\":\"{OtherId}\",\"closeId\":\"{Id}\""),
            Text($",\"closeId\":\"{Id}\"", EngineEventColumns.SourceAction), Text($",\"closeId\":\"{Id}\"").Replace("\"v\":1", "\"v\":2"),
        ];
        foreach (var text in none)
            FieldProvenance.CloseIdOf(text).Should().BeNull(text);
    }

    [Fact(DisplayName = "408b-2: a write of another entry keeps the close id, the moment of a decision and every member this version does not know, and makes no close id out of a text that gives none")]
    public void AnotherWrite_KeepsWhatIsThere()
    {
        var entry = (EngineEventColumns.BaseDate, FieldProvenanceEntry.For(FieldValueSource.Engine, new DateOnly(2027, 1, 1), Guid.Parse("408b0000-0000-4000-8000-0000000000bb")));
        var stored = Text($",\"closeId\":\"{Id}\",\"decidedOn\":\"2027-01-20T10:00:00Z\",\"later\":{{\"a\":[1,2]}}").Replace("\"v\":1", "\"v\":1,\"alsoLater\":\"b\"");

        var kept = FieldProvenance.With(stored, [entry]);

        FieldProvenance.CloseIdOf(kept).Should().Be(Run);
        FieldProvenance.DecidedOnOf(kept).Should().Be(new DateTime(2027, 1, 20, 10, 0, 0, DateTimeKind.Utc));
        kept.Should().Contain("\"later\":{\"a\":[1,2]}").And.Contain("\"alsoLater\":\"b\"").And.Contain(EngineEventColumns.BaseDate);

        var twice = FieldProvenance.With(Text($",\"closeId\":\"{OtherId}\",\"closeId\":\"{Id}\""), [entry]);
        FieldProvenance.CloseIdOf(twice).Should().BeNull();
        twice.Should().NotContain(Id);
    }

    private static readonly int Completed = CompletionOutcomeChoice.Of(ContentCompletionOutcome.Completed);

    private static EngineEventUpdate Close(Guid id, int outcome, Guid? closeId) => new(id, new EngineEventStamp(EventOutcomeTestData.RuleKey, "3", "2027.Q1-full-draft", EventOutcomeTestData.ContentHash))
    {
        CompletionOutcome = outcome,
        StatusCode = EngineEventWriter.ClosureStatusFor(outcome),
        CompletedDate = outcome == Completed ? new DateOnly(2027, 1, 15) : null,
        ClosedBy = ClosureTestRig.Person,
        ClosedOn = new DateOnly(2027, 1, 15),
        ExpectedSourceActionId = ClosureTestRig.SourceAction,
        ExpectedRightId = ClosureTestRig.Right,
        CloseId = closeId,
    };

    [Theory(DisplayName = "408b-2: a close id without the close record, with another run id, on a Task closed along with the person's, or on a field write is refused and nothing is written")]
    [InlineData("no record")]
    [InlineData("another run")]
    [InlineData("a sibling")]
    [InlineData("a field write")]
    public async Task ACloseIdOutOfPlace_IsRefused(string because)
    {
        var rig = new ClosureTestRig();
        var writer = rig.Writer();
        var record = new Microsoft.Xrm.Sdk.Messages.UpdateRequest
        {
            Target = new Entity(Sprk.Bff.Api.Services.Rules.Evaluation.RunRecorder.RunEntity, Run) { RowVersion = "1" },
            ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches,
        };
        var route = new EngineRunRoute(EngineRunKind.Closure, because == "another run" ? Guid.Parse(OtherId) : Run);
        var result = because switch
        {
            "a field write" => await writer.UpdateAsync(new EngineRunRoute(EngineRunKind.Evaluation, Run),
                new EngineEventUpdate(ClosureTestRig.TaskA, new EngineEventStamp(EventOutcomeTestData.RuleKey, "3", "r", EventOutcomeTestData.ContentHash)) { FinalDueDate = new DateOnly(2027, 6, 1), CloseId = Run },
                CancellationToken.None),
            "a sibling" => await writer.CloseAsync(route,
                [Close(ClosureTestRig.TaskA, Completed, Run), Close(ClosureTestRig.SiblingB, CompletionOutcomeChoice.ClosedByBlock, Run)], record, CancellationToken.None),
            _ => await writer.CloseAsync(route, [Close(ClosureTestRig.TaskA, Completed, Run)], because == "no record" ? null : record, CancellationToken.None),
        };

        result.Outcome.Should().Be(EngineEventWriteOutcome.Refused);
        rig.Writes.Should().BeEmpty();
    }
}
