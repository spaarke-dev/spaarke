using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Services.Intake.Engine;
using Sprk.Bff.Api.Services.Intake.Harnesses;
using Sprk.Bff.Api.Services.Intake.Harnesses.Nda;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Intake;
using Xunit;

namespace Sprk.Bff.Api.Tests.Seam.Intake;

/// <summary>
/// spaarke-intake-pipeline-r1 task 021 review F1: the run's state is stored compactly so a three-subject run fits a state column that is
/// not yet enlarged. A step reference to one of the run's own staged blobs is stored relative to the run's staging root (the run id is the
/// row's id); refused edits are stored grouped by subject and source; an empty collection the state always has is not written. In memory
/// nothing changes: a reference is the full path the engine contract compares against, and an edit carries its source and subject.
/// </summary>
/// <remarks>
/// Maintain-class (ADR-038): environments hold states written in the earlier form (full paths, flat refused edits, explicit empties), and a
/// run in flight across the deploy must read them and continue exactly as before; the grouped form must give back the same edits in the same
/// order, or the approval item would show other edits than the run left. Synthetic NDA fixtures only (NFR-10).
/// </remarks>
public sealed class IntakeRunStateStoredFormTests
{
    private static readonly JsonSerializerOptions WebIgnoringNull = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    // ── the earlier form on a run in flight ──────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ReadRun_AStateStoredWithFullPathReferences_ReadsTheSamePaths_AndTheRunContinuesToApproval()
    {
        var bed = new NdaBed("nda-01");
        var runId = await bed.RunToRedlineAsync();
        var segmentPrefix = new IntakeEngineDispatchId(runId, IntakeEngineOperations.Segment, 1).OutPrefix;

        // The new form on the row: the segment's result is stored relative to the run's staging root, and read back as the full path.
        var stored = RawState(bed, runId);
        stored["steps"]!["segment"]!["reference"]!.GetValue<string>().Should().Be("out/segment/1/");
        stored["steps"]![NdaIntakeHarness.EditPlanStep]!["reference"]!.GetValue<string>().Should().StartWith("in/nda/edit-plan-");
        var read = bed.Run.Run(runId).State;
        read.Steps["segment"].Reference.Should().Be(segmentPrefix);
        var planBlob = read.Steps[NdaIntakeHarness.EditPlanStep].Reference;
        planBlob.Should().StartWith($"{runId:D}/in/nda/edit-plan-");
        bed.Blobs.Get(EngineBed.Container, planBlob).Should().NotBeNull("the rebuilt path is the staged plan's own path");

        // The row as the earlier serializer wrote it: every reference a full path, the empty collections written out.
        RewriteRaw(bed, runId, node =>
        {
            node["steps"] = JsonSerializer.SerializeToNode(read.Steps, WebIgnoringNull);
            node["completed"] ??= new JsonArray();
            node["markers"] ??= new JsonObject();
            node["dispatchAttempts"] ??= new JsonObject();
        });
        RawState(bed, runId)["steps"]!["segment"]!["reference"]!.GetValue<string>().Should().Be(segmentPrefix, "the row holds the earlier form");

        var old = bed.Run.Run(runId).State;
        old.Steps.Should().BeEquivalentTo(read.Steps, "a full path is used as it is");

        // The run continues: the redline's completion matches the awaited step, the outputs step finds the redline's dispatch by its full
        // path (NdaIntakeHarness.EngineDispatch compares the stored reference with the dispatch's output prefix), and nothing is held.
        await bed.CompleteRedlineAsync(runId, check: "passed");
        (await bed.Advance(runId)).Status.Should().Be(JobStatus.Completed);
        var after = bed.Run.Run(runId).State;
        after.Held.Should().BeNull();
        after.Outputs.Should().NotBeNull();
        bed.Run.RequestStage().Should().Be(IntakeRequestStages.AwaitingApproval);
        var redlinePrefix = new IntakeEngineDispatchId(runId, IntakeEngineOperations.Redline, 1).OutPrefix;
        after.Steps[IntakeEngineOperations.Redline].Reference.Should().Be(redlinePrefix);
        after.Steps[NdaIntakeHarness.OutputsStep].Reference.Should().Be(redlinePrefix);
        after.Steps["segment"].Reference.Should().Be(segmentPrefix);
        after.Steps[NdaIntakeHarness.EditPlanStep].Reference.Should().Be(planBlob);
        NdaIntakeHarness.EngineDispatch(runId, after.Steps, NdaIntakeHarness.OutputsStep, NdaIntakeHarness.OutputsKind, IntakeEngineOperations.Redline)
            .Should().Be(new IntakeEngineDispatchId(runId, IntakeEngineOperations.Redline, 1));

        // The next write stored every reference in the new form again; the run id is no longer repeated in the state.
        RawState(bed, runId).ToJsonString().Should().NotContain($"\"{runId:D}/", "every staged reference is relative to the run's root");
    }

    [Fact]
    public async Task ReadRun_RefusedEditsStoredFlat_ShowTheSameByHandListAndTheRunReturns()
    {
        var bed = new NdaBed("nda-02-refused")
        {
            FirstPass = "note-first",
            PrecheckRefused = [NdaIntakeHarnessSeamTests.NoteRefusal("nda-02-refused", "note-first", 3)],
        };
        bed.Replan = request => NdaIntakeHarnessSeamTests.Rewritten(bed, "repair-refused", request, 19);
        var runId = await bed.RunThroughRepairAsync("repair-refused");

        var state = bed.Run.Run(runId).State;
        var edits = state.Outputs!.RefusedEdits!;
        edits.Should().HaveCount(2);
        var shown = IntakeRefusedEditsView.From(state);
        RawState(bed, runId)["outputs"]!["refusedEdits"]!.ToJsonString().Should().NotContain("\"source\"", "the new form names each source once");

        // The earlier form: one object per edit with its source (a run with one subject has no subject).
        RewriteRaw(bed, runId, node => node["outputs"]!["refusedEdits"] = JsonSerializer.SerializeToNode(
            edits.Select(e => new { source = e.Source, edit = e.Edit, code = e.Code, topicId = e.TopicId, subject = e.Subject }), WebIgnoringNull));
        RawState(bed, runId)["outputs"]!["refusedEdits"]![0]!["source"]!.GetValue<string>().Should().Be(IntakeRefusedEdit.Sources.Engine);

        var old = bed.Run.Run(runId).State;
        old.Outputs!.RefusedEdits.Should().Equal(edits);
        IntakeRefusedEditsView.From(old).Should().BeEquivalentTo(shown, "the approval item shows the same edits");

        bed.Run.Approve(runId);
        (await bed.Advance(runId)).Status.Should().Be(JobStatus.Completed);
        bed.Run.RunStatus(runId).Should().Be((int)ProcessingJobStatus.Completed);
        bed.Run.Run(runId).State.Outputs!.RefusedEdits.Should().Equal(edits);
    }

    // ── the grouped form of refused edits ────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Serialize_RefusedEditsOfSeveralSubjects_GroupsThemBySubjectAndSource_AndReadsBackTheSameListInOrder()
    {
        IntakeRefusedEdit[] edits =
        [
            new(IntakeRefusedEdit.Sources.Engine, 1, AgreementRefusalCodes.NotFound, "nda.term", 0),
            new(IntakeRefusedEdit.Sources.Engine, 4, AgreementRefusalCodes.NotUnique, string.Empty, 0),
            new(IntakeRefusedEdit.Sources.Precheck, 20, AgreementRefusalCodes.ParaNotFound, "nda.housekeeping", 0),
            new(IntakeRefusedEdit.Sources.Engine, 2, AgreementRefusalCodes.WordBoundary, "nda.term", 0), // a source seen again: a new group
            new(IntakeRefusedEdit.Sources.Precheck, 21, AgreementRefusalCodes.NotFound, "nda.scope", 2),
            new(string.Empty, 7, "odd", "nda.term", 2), // a source that cannot be a property name: the flat form
            new("subject", 8, "odd", "nda.term", 2),
        ];

        var json = WithEdits(edits).Serialize();
        var stored = JsonNode.Parse(json)!["outputs"]!["refusedEdits"]!.AsArray();

        stored.Select(g => g!.ToJsonString()).Should().Equal(
            """{"subject":0,"engine":[{"edit":1,"code":"not_found","topicId":"nda.term"},{"edit":4,"code":"not_unique"}],"precheck":[{"edit":20,"code":"para_not_found","topicId":"nda.housekeeping"}]}""",
            """{"subject":0,"engine":[{"edit":2,"code":"word_boundary","topicId":"nda.term"}]}""",
            """{"subject":2,"precheck":[{"edit":21,"code":"not_found","topicId":"nda.scope"}]}""",
            """{"source":"","edit":7,"code":"odd","topicId":"nda.term","subject":2}""",
            """{"source":"subject","edit":8,"code":"odd","topicId":"nda.term","subject":2}""");
        IntakeRunState.Parse(json).Outputs!.RefusedEdits.Should().Equal(edits, "every field and the order come back");
    }

    [Fact]
    public void Serialize_RefusedEditsOfARunWithOneSubject_WritesNoSubject_AndReadsNone()
    {
        IntakeRefusedEdit[] edits =
        [
            new(IntakeRefusedEdit.Sources.Engine, 19, AgreementRefusalCodes.NotFound, "nda.term"),
            new(IntakeRefusedEdit.Sources.Precheck, 20, AgreementRefusalCodes.NotFound, "nda.housekeeping"),
        ];

        var json = WithEdits(edits).Serialize();

        json.Should().NotContain("\"subject\"");
        IntakeRunState.Parse(json).Outputs!.RefusedEdits.Should().Equal(edits);
    }

    [Fact]
    public void Parse_RefusedEditsInTheFlatForm_ReadsEveryFieldIncludingAMissingTopic()
    {
        const string json = """
            {"outputs":{"documentIdsByRole":{},"resultIdsByKind":{},"approvalRequired":true,"returnDocumentRoles":[],"refusedEditCount":3,
             "refusedEdits":[{"source":"engine","edit":19,"code":"not_found","topicId":"nda.term","subject":1},
                             {"source":"precheck","edit":20,"code":"para_not_found","topicId":"","subject":1},
                             {"source":"precheck","edit":21,"code":"not_found"}]}}
            """;

        IntakeRunState.Parse(json).Outputs!.RefusedEdits.Should().Equal(
            new IntakeRefusedEdit(IntakeRefusedEdit.Sources.Engine, 19, AgreementRefusalCodes.NotFound, "nda.term", 1),
            new IntakeRefusedEdit(IntakeRefusedEdit.Sources.Precheck, 20, AgreementRefusalCodes.ParaNotFound, string.Empty, 1),
            new IntakeRefusedEdit(IntakeRefusedEdit.Sources.Precheck, 21, AgreementRefusalCodes.NotFound, string.Empty));
    }

    [Fact]
    public void Parse_ANoteStoredWithTheEarlierEncodersEscapes_ReadsTheSameText_AndIsWrittenWithoutThem()
    {
        // Rows written before the state's relaxed encoder hold an apostrophe, an ampersand and non-ASCII text as six-character escapes.
        const string json = "{\"assertionReasons\":{\"01500000-0000-4000-8000-0000000000d1\":\"don\\u0027t accept the 5-year term \\u0026 caf\\u00e9 \\u003Cat all\\u003E \\u002B\"}}";
        const string text = "don't accept the 5-year term & caf\u00e9 <at all> +";

        var state = IntakeRunState.Parse(json);

        state.AssertionReasons!.Values.Should().ContainSingle().Which.Should().Be(text);
        IntakeRunState.StoredReasonLength(text).Should().Be(text.Length, "an apostrophe, an ampersand, angle brackets, a plus and non-ASCII each take one stored character");
        state.Serialize().Should().Contain(text).And.NotContain("\\u0027");
        IntakeRunState.Parse(state.Serialize()).AssertionReasons.Should().BeEquivalentTo(state.AssertionReasons);
    }

    [Fact]
    public void StoredReasonLength_QuotesBackslashesAndControlCharacters_CostMoreThanOne()
    {
        IntakeRunState.StoredReasonLength("a\"b").Should().Be(4, "a quote is written as backslash and quote");
        IntakeRunState.StoredReasonLength("a\\b").Should().Be(4);
        IntakeRunState.StoredReasonLength("a\nb").Should().Be(4, "a line feed is written as backslash and n");
        IntakeRunState.StoredReasonLength("a\u0001b").Should().Be(8, "another control character is written as a six-character escape");
        IntakeRunState.StoredReasonLength("\U0001F600").Should().Be(12, "a character outside the Basic Multilingual Plane is written as two six-character escapes");
        IntakeRunState.BoundReason(new string('\'', 150)).Should().Be(new string('\'', 150), "an apostrophe is one stored character, so the bound never cuts it");
    }

    // ── empty collections and step references ────────────────────────────────────────────────────────────────────

    [Fact]
    public void Serialize_TheCollectionsEveryStateHasWhenEmpty_AreNotWritten_AndReadBackEmptyWithOrdinalKeys()
    {
        var json = new IntakeRunState().Serialize();

        foreach (var name in new[] { "completed", "contentDocumentIds", "steps", "dispatchAttempts", "markers" })
        {
            json.Should().NotContain($"\"{name}\"");
        }

        // Absent (the new form) and written empty (the earlier form) read the same: empty, writable, and keyed by exact case.
        foreach (var stored in new[] { json, """{"version":1,"completed":[],"contentDocumentIds":[],"steps":{},"dispatchAttempts":{},"markers":{}}""" })
        {
            var state = IntakeRunState.Parse(stored);
            state.Completed.Should().BeEmpty();
            state.ContentDocumentIds.Should().BeEmpty();
            state.Steps.Should().BeEmpty();
            state.DispatchAttempts.Should().BeEmpty();
            state.Markers.Should().BeEmpty();

            state.Markers["return"] = "a";
            state.Markers.ContainsKey("Return").Should().BeFalse("marker names are ordinal");
            state.Steps["redline"] = new IntakeHarnessResultReference { Kind = "k", Reference = "r" };
            state.Steps.ContainsKey("Redline").Should().BeFalse("step keys are ordinal");
            state.DispatchAttempts["segment"] = 1;
            state.DispatchAttempts.ContainsKey("SEGMENT").Should().BeFalse("step names are ordinal");
        }

        var written = new IntakeRunState { Completed = ["Receive"], Markers = { ["return"] = "a" } }.Serialize();
        written.Should().Contain("\"completed\":[\"Receive\"]").And.Contain("\"markers\":{\"return\":\"a\"}");
    }

    [Fact]
    public void SerializeForRun_OnlyTheRunsOwnStagedBlobsAreRelative_AndParseForRunRestoresExactlyThem()
    {
        var runId = Guid.Parse("021f1000-0000-4000-8000-000000000001");
        var otherRun = Guid.Parse("021f1000-0000-4000-8000-000000000002");
        var state = new IntakeRunState();
        state.Steps["segment"] = Ref("engine-segment", $"{runId:D}/out/segment/1/");
        state.Steps["edit-plan"] = Ref("nda-edit-plan", $"{runId:D}/in/nda/edit-plan-{new string('a', 64)}.json");
        state.Steps["target"] = Ref("nda-target", "doc=01300000-0000-4000-8000-0000000000d1;from=request;drive=drive%3Ax");
        state.Steps["repair"] = Ref("engine-repair-skipped", "repair_skipped:timeout");
        state.Steps["foreign"] = Ref("engine-segment", $"{otherRun:D}/out/segment/1/");
        state.Steps["elsewhere"] = Ref("engine-segment", $"{runId:D}/scratch/1/");

        var json = state.Serialize(runId);
        var steps = JsonNode.Parse(json)!["steps"]!;

        steps["segment"]!["reference"]!.GetValue<string>().Should().Be("out/segment/1/");
        steps["edit-plan"]!["reference"]!.GetValue<string>().Should().Be($"in/nda/edit-plan-{new string('a', 64)}.json");
        steps["target"]!["reference"]!.GetValue<string>().Should().Be(state.Steps["target"].Reference, "a target is not a staged blob");
        steps["repair"]!["reference"]!.GetValue<string>().Should().Be("repair_skipped:timeout", "a token is not a staged blob");
        steps["foreign"]!["reference"]!.GetValue<string>().Should().Be($"{otherRun:D}/out/segment/1/", "another run's path is kept whole");
        steps["elsewhere"]!["reference"]!.GetValue<string>().Should().Be($"{runId:D}/scratch/1/", "only in/ and out/ are the staging folders");
        state.Steps["segment"].Reference.Should().Be($"{runId:D}/out/segment/1/", "the state in memory is not changed by writing it");

        IntakeRunState.Parse(json, runId).Steps.Should().BeEquivalentTo(state.Steps);
        IntakeRunState.Parse(state.Serialize(), runId).Steps.Should().BeEquivalentTo(state.Steps, "the full-path form reads the same");
    }

    private static IntakeHarnessResultReference Ref(string kind, string reference) => new() { Kind = kind, Reference = reference };

    private static IntakeRunState WithEdits(IReadOnlyList<IntakeRefusedEdit> edits) => new()
    {
        Outputs = new IntakePersistedOutputs(
            new Dictionary<string, Guid>(), new Dictionary<string, Guid>(), null, true, [], RefusedEditCount: edits.Count, RefusedEdits: edits),
    };

    private static JsonObject RawState(NdaBed bed, Guid runId) =>
        JsonNode.Parse(bed.Run.Dataverse.Get(IntakeRunStore.RunEntity, runId).GetAttributeValue<string>(IntakeRunStore.RunState))!.AsObject();

    /// <summary>Replaces the row's stored state JSON as an earlier writer left it (no store involved: the column as it is on an environment).</summary>
    private static void RewriteRaw(NdaBed bed, Guid runId, Action<JsonObject> change)
    {
        var row = bed.Run.Dataverse.Get(IntakeRunStore.RunEntity, runId);
        var node = RawState(bed, runId);
        change(node);
        var copy = new Microsoft.Xrm.Sdk.Entity(row.LogicalName, row.Id);
        foreach (var attribute in row.Attributes)
        {
            copy[attribute.Key] = attribute.Value;
        }

        copy[IntakeRunStore.RunState] = node.ToJsonString();
        bed.Run.Dataverse.Seed(copy);
    }
}
