using System.Text.Json;
using FluentAssertions;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Services.Intake.Harnesses;
using Sprk.Bff.Api.Services.Signals;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Intake;

/// <summary>
/// spaarke-intake-pipeline-r1 task 015b (FR-09f): <see cref="IntakeRefusedEditsView"/> turns the run's stored refused edits into what the
/// intake approval item shows: index, closed reason code and topic id, an exact count, and nothing else (ADR-015). Pure.
/// </summary>
public sealed class IntakeRefusedEditsViewTests
{
    private static IntakeRunState StateWith(int count, params IntakeRefusedEdit[] edits) => new()
    {
        Outputs = new IntakePersistedOutputs(
            new Dictionary<string, Guid>(), new Dictionary<string, Guid>(), null, true, ["external"],
            RefusedEditCount: count, RefusedEdits: edits),
    };

    [Theory]
    [InlineData(false)] // no outputs yet
    [InlineData(true)]  // outputs with no refused edit
    public void From_ARunWithNothingLeftByHand_ShowsNoSection(bool withOutputs)
    {
        var state = withOutputs ? StateWith(0) : new IntakeRunState();

        IntakeRefusedEditsView.From(state).Should().BeNull();
        IntakeRefusedEditsView.From(null).Should().BeNull();
    }

    [Fact]
    public void From_ListsIndexCodeAndTopicOnly_FromBothSources_AndTheCountIsExact()
    {
        var state = StateWith(2,
            new IntakeRefusedEdit(IntakeRefusedEdit.Sources.Engine, 19, "not_found", "nda.oral-disclosure"),
            new IntakeRefusedEdit(IntakeRefusedEdit.Sources.Precheck, 20, "edit_invalid", string.Empty));

        var shown = IntakeRefusedEditsView.From(state)!;

        shown.Count.Should().Be(2);
        shown.Shown.Should().Be(2);
        shown.Edits.Should().Equal(new DecisionPlanRefusedEdit(19, "not_found", "nda.oral-disclosure"), new DecisionPlanRefusedEdit(20, "edit_invalid"));

        // Only index, code and topic id leave the run: the member names are the closed set (the source is not one of them).
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(shown, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        json.RootElement.EnumerateObject().Select(p => p.Name).Should().Equal("count", "shown", "edits");
        json.RootElement.GetProperty("edits")[0].EnumerateObject().Select(p => p.Name).Should().Equal("index", "code", "topicId");
        json.RootElement.GetProperty("edits")[1].EnumerateObject().Select(p => p.Name).Should().Equal("index", "code");
    }

    [Fact]
    public void From_ShowsTheListByIndex_AndARepeatedIndexOnce()
    {
        // Task 015b: one index space (the final plan's edits, then the edits outside it as Nf + i), so the index alone names an edit.
        var state = StateWith(3,
            new IntakeRefusedEdit(IntakeRefusedEdit.Sources.Precheck, 20, "not_found", "nda.housekeeping"),
            new IntakeRefusedEdit(IntakeRefusedEdit.Sources.Engine, 4, "not_unique", "nda.term"),
            new IntakeRefusedEdit(IntakeRefusedEdit.Sources.Precheck, 20, "not_found", "nda.housekeeping"));

        var shown = IntakeRefusedEditsView.From(state)!;

        shown.Edits.Should().Equal(new DecisionPlanRefusedEdit(4, "not_unique", "nda.term"), new DecisionPlanRefusedEdit(20, "not_found", "nda.housekeeping"));
        shown.Shown.Should().Be(2);
        shown.Count.Should().Be(3, "the count is the run's own");
    }

    [Fact]
    public void From_TwoSubjects_TheSameIndexInEachSubject_IsShownTwice_BySubjectThenIndex_EachNamingItsSubject()
    {
        // Task 021c-3: each subject numbers its edits from 0, so the same index in two subjects is two edits (they collapsed into one).
        var state = StateWith(4,
            new IntakeRefusedEdit(IntakeRefusedEdit.Sources.Engine, 3, "not_found", "nda.assignment", 1),
            new IntakeRefusedEdit(IntakeRefusedEdit.Sources.Engine, 3, "not_unique", "nda.term", 0),
            new IntakeRefusedEdit(IntakeRefusedEdit.Sources.Precheck, 1, "edit_invalid", "nda.term", 1),
            new IntakeRefusedEdit(IntakeRefusedEdit.Sources.Engine, 3, "not_found", "nda.assignment", 1));

        var shown = IntakeRefusedEditsView.From(state)!;

        shown.Edits.Should().Equal(
            new DecisionPlanRefusedEdit(3, "not_unique", "nda.term", 0),
            new DecisionPlanRefusedEdit(1, "edit_invalid", "nda.term", 1),
            new DecisionPlanRefusedEdit(3, "not_found", "nda.assignment", 1));
        shown.Shown.Should().Be(3, "a repeated (subject, index) pair is shown once");
        shown.Count.Should().Be(4);

        // The subject is a member only when the run stored one; a run with one subject serializes exactly as before (above).
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(shown, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        json.RootElement.GetProperty("edits")[0].EnumerateObject().Select(p => p.Name).Should().Equal("index", "code", "topicId", "subject");
        json.RootElement.GetProperty("edits")[0].GetProperty("subject").GetInt32().Should().Be(0);
    }

    [Fact]
    public void From_TheRunCapsTheStoredList_ButTheCountStaysExact_AndShownSaysSo()
    {
        var stored = Enumerable.Range(0, IntakePersistedOutputs.MaxStoredRefusedEdits)
            .Select(i => new IntakeRefusedEdit(IntakeRefusedEdit.Sources.Engine, i, "not_unique", $"nda.topic-{i}"))
            .ToArray();

        var shown = IntakeRefusedEditsView.From(StateWith(40, stored))!;

        shown.Count.Should().Be(40, "the run's count is exact even though the list is capped");
        shown.Shown.Should().Be(IntakePersistedOutputs.MaxStoredRefusedEdits);
        shown.Edits.Should().HaveCount(IntakePersistedOutputs.MaxStoredRefusedEdits);
    }

    [Fact]
    public void From_ACountSmallerThanTheList_NeverHidesAListedEdit()
    {
        var shown = IntakeRefusedEditsView.From(StateWith(0, new IntakeRefusedEdit(IntakeRefusedEdit.Sources.Engine, 1, "not_found", "nda.a")))!;

        shown.Count.Should().Be(1);
    }

    [Theory]
    [InlineData("the clause says the parties agree to keep this secret")]
    [InlineData("Not_Found")]
    [InlineData("")]
    public void From_AStoredCodeOutsideTheClosedShape_IsShownAsUnknown_NeverAsText(string code)
    {
        var shown = IntakeRefusedEditsView.From(StateWith(1, new IntakeRefusedEdit(IntakeRefusedEdit.Sources.Engine, 0, code, "nda.a")))!;

        shown.Edits.Single().Code.Should().Be(IntakeRefusedEditsView.UnknownCode);
    }

    [Theory]
    [InlineData("The company shall not disclose the plan to anyone")]
    [InlineData("")]
    public void From_AStoredTopicThatIsNotAnIdentifier_IsDropped(string topic)
    {
        var shown = IntakeRefusedEditsView.From(StateWith(1, new IntakeRefusedEdit(IntakeRefusedEdit.Sources.Engine, 0, "not_found", topic)))!;

        shown.Edits.Single().TopicId.Should().BeNull();
    }
}
