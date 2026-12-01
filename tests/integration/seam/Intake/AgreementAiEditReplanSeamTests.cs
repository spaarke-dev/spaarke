using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Json.Schema;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Classification;
using Sprk.Bff.Api.Services.Ai.LinearConsumers;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Tests.Seam.Finance;
using Xunit;

namespace Sprk.Bff.Api.Tests.Seam.Intake;

/// <summary>
/// ADR-043 vertical-slice seam for the one rewrite of refused NDA edits (spaarke-intake-pipeline-r1 task 015b, FR-09f): the PRODUCTION
/// <see cref="AgreementAi"/> facade (<see cref="IAgreementAi.ReplanRefusedEditsAsync"/>) → <see cref="ActionResolver"/> (resolving the Binding for
/// <see cref="ConsumerTypes.AgreementEditReplan"/>) → <see cref="ActionRunner"/> → <see cref="PromptSchemaRenderer"/> with the REAL authored
/// <c>agreement-edit-replan</c> and <c>agreement-edit-plan</c> Action mirrors, over the accelerator's segmentation of the synthetic nda-01. The
/// first pass runs through the same facade, so the refused edits (and their content) are the ones <c>BuildEditPlanAsync</c> really produces.
/// Only the Binding table, the Action rows' storage, the registry read and the model are doubled.
/// </summary>
/// <remarks>
/// <para>
/// <b>What the recorded model replies prove, and what they do not.</b> A reply is authored for the test: it proves everything the application owns
/// (the operand reaching the prompt, the same exact-match pre-check on every rewrite against the clause as the kept edits leave it, the merged
/// plan validating against the accelerator's <c>edit-plan.schema.json</c>, one model call, no edit text in logs). It does NOT prove a model writes
/// a rewrite that anchors: that needs the live run on dev, with the owner's OK (task notes 015b-2).
/// </para>
/// <para>
/// <b>Anti-stub.</b> The refused edit, its reason code, the kept edits and the topic positions are read back out of the rendered prompt's
/// <c>## Input</c> section. A rewrite that does not fit is NOT appended, whatever the model says. The synthetic corpus only (NFR-10).
/// </para>
/// </remarks>
public sealed class AgreementAiEditReplanSeamTests
{
    private const string Nda01 = "nda-01-bluefin-harbor-mutual";
    private const string TermKey = "9. Term. This";
    private const string AssignmentKey = "13. Assignment.";

    private static readonly Guid EditPlanActionId = Guid.Parse("a0000000-0000-4000-8000-000000000002");
    private static readonly Guid ReplanActionId = Guid.Parse("a0000000-0000-4000-8000-000000000003");
    private static readonly DateTimeOffset ReviewedAt = new(2026, 12, 1, 9, 30, 0, TimeSpan.Zero);

    // Text of the synthetic clause that the first pass gets wrong (a misquote) and the rewrite corrects. Distinctive fragments: none may reach a log.
    private const string MisquotedFind = "one (1) years from the Effective Date";
    private const string RewrittenFind = "one (1) year from the Effective Date";
    private const string RewrittenReplace = "two (2) years from each disclosure";
    private static readonly string[] EditTextFragments = ["one (1) years from", "two (2) years from each"];

    private sealed class Rig
    {
        public readonly Mock<IConsumerRoutingService> Routing = new();
        public readonly Mock<IScopeResolverService> Catalog = new();
        public readonly Mock<IOpenAiClient> Model = new();
        public readonly List<string> Prompts = [];
        public readonly List<string> Logs = [];
        public readonly List<string> FacadeLogs = [];
        private readonly Queue<Func<string, string>> _replies;

        public AgreementAi Ai { get; }

        /// <summary>One reply per model call, in call order (the first-pass plan, then the rewrite).</summary>
        public Rig(params Func<string, string>[] replies)
        {
            _replies = new Queue<Func<string, string>>(replies);
            Routing.Setup(r => r.ResolveActionAsync(ConsumerTypes.AgreementEditPlan, It.IsAny<string?>(), It.IsAny<IRoutingContext?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(EditPlanActionId);
            Routing.Setup(r => r.ResolveActionAsync(ConsumerTypes.AgreementEditReplan, It.IsAny<string?>(), It.IsAny<IRoutingContext?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(ReplanActionId);
            Catalog.Setup(s => s.GetActionAsync(EditPlanActionId, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new AnalysisAction
                {
                    Id = EditPlanActionId,
                    Name = "Agreement Edit Plan",
                    SystemPrompt = AuthoredActionMirror.SystemPrompt("agreement-edit-plan"),
                    OutputSchemaJson = AuthoredActionMirror.OutputSchema("agreement-edit-plan"),
                    Temperature = 0.1m,
                });
            Catalog.Setup(s => s.GetActionAsync(ReplanActionId, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new AnalysisAction
                {
                    Id = ReplanActionId,
                    Name = "Agreement Edit Replan",
                    SystemPrompt = AuthoredActionMirror.SystemPrompt("agreement-edit-replan"),
                    OutputSchemaJson = AuthoredActionMirror.OutputSchema("agreement-edit-replan"),
                    Temperature = 0.1m,
                });
            Model.Setup(o => o.GetStructuredCompletionRawAsync(
                    It.IsAny<string>(), It.IsAny<BinaryData>(), It.IsAny<string>(), It.IsAny<string?>(),
                    It.IsAny<int?>(), It.IsAny<float?>(), It.IsAny<CancellationToken>()))
                .Returns((string prompt, BinaryData schema, string _, string? _, int? _, float? _, CancellationToken _) =>
                {
                    Prompts.Add(prompt);
                    return Task.FromResult(_replies.Dequeue()(prompt));
                });

            var resolver = new ActionResolver(Routing.Object, Catalog.Object, new CaptureLogger<ActionResolver>(Logs));
            var runner = new ActionRunner(Model.Object, new PromptSchemaRenderer(new CaptureLogger<PromptSchemaRenderer>(Logs)), new CaptureLogger<ActionRunner>(Logs));
            Ai = new AgreementAi(
                resolver, runner, Mock.Of<IAgreementTypeRegistryReader>(), new AgreementTypeRegistryPromptAssembler(),
                new FakeTimeProvider(ReviewedAt), new CaptureLogger<AgreementAi>(Logs, FacadeLogs));
        }

        /// <summary>The first pass: the real facade over nda-01 with the given edits as the model's reply.</summary>
        public Task<AgreementEditPlan> FirstPassAsync() =>
            Ai.BuildEditPlanAsync(new AgreementEditPlanRequest
            {
                SegmentationJson = Segmentation(),
                SubjectId = Guid.Parse("b0000000-0000-4000-8000-000000000015"),
                ReviewedAt = ReviewedAt,
            });

        public Task<AgreementReplanResult> ReplanAsync(AgreementEditPlan firstPass, params AgreementRefusedEdit[] refused) =>
            Ai.ReplanRefusedEditsAsync(new AgreementReplanRequest
            {
                SegmentationJson = Segmentation(),
                KeptPlanJson = firstPass.PlanJson,
                RefusedEdits = refused.Length == 0 ? firstPass.RefusedEdits : refused,
                SubjectId = Guid.Parse("b0000000-0000-4000-8000-000000000015"),
            });
    }

    // ── A valid rewrite passes the pre-check and is appended to the kept plan ───────────────────

    [Fact]
    public async Task Replan_ARewriteThatFitsTheClauseExactly_IsAppendedToTheKeptPlan_NumberedAfterIt_AndTheModelIsCalledExactlyOnce()
    {
        var rig = new Rig(_ => Edits(KeptAssignment(), RefusedTerm()), _ => Rewrites(Rewrite(1)));
        var firstPass = await rig.FirstPassAsync();
        firstPass.RefusedEdits.Should().Equal(new AgreementRefusedEdit(1, AgreementRefusalCodes.NotFound, "nda.term"));

        var result = await rig.ReplanAsync(firstPass);

        result.Replacements.Should().Equal(new AgreementEditReplacement(1, "nda.term"));
        result.StillRefused.Should().BeEmpty();
        result.EditCount.Should().Be(2);
        rig.Prompts.Should().HaveCount(2, "one call for the first pass and exactly one for the rewrite: the facade never asks again");

        using var plan = JsonDocument.Parse(result.PlanJson);
        ValidateAgainstAcceleratorSchema(plan.RootElement).Should().BeEmpty("the merged plan must satisfy src/accelerators/core/schemas/edit-plan.schema.json");
        var edits = plan.RootElement.GetProperty("edits").EnumerateArray().ToList();
        edits.Select(e => e.GetProperty("para").GetString()).Should().Equal([AssignmentKey, TermKey], "the rewrite is appended after the kept edit");
        edits[1].GetProperty("find").GetString().Should().Be(RewrittenFind);
        edits.Select(e => e.GetProperty("summary").GetProperty("n").GetInt32()).Should().Equal(1, 2);
        plan.RootElement.GetProperty("bookmarks").EnumerateObject().Select(b => b.Value.GetString()).Should().OnlyHaveUniqueItems().And.HaveCount(2);
        plan.RootElement.GetProperty("date").GetString().Should().Be("2026-12-01T09:30:00Z", "the kept plan's stamp is kept");
    }

    [Fact]
    public async Task Replan_SendsTheRefusedEditWithItsReason_TheKeptEdits_TheClosedParaKeyList_AndOnlyTheRefusedTopicsPosition()
    {
        var rig = new Rig(_ => Edits(KeptAssignment(), RefusedTerm()), _ => Rewrites());
        var firstPass = await rig.FirstPassAsync();

        await rig.ReplanAsync(firstPass);

        var input = AuthoredActionMirror.InputSection(rig.Prompts[1]);
        input.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(
            ["sections", "has_tracked_changes", "has_comments", "has_hidden_text", "standard", "topics", "kept_edits", "refused_edits"]);
        input.GetProperty("sections").GetArrayLength().Should().Be(19, "the whole closed para_key list is sent, as in the first pass");
        input.GetProperty("topics").EnumerateArray().Select(t => t.GetProperty("id").GetString()).Should().Equal(["nda.term"], "only the refused edit's topic");
        input.GetProperty("standard").GetProperty("version").GetString().Should().Be("1.2");

        var refused = input.GetProperty("refused_edits").EnumerateArray().Should().ContainSingle().Subject;
        refused.GetProperty("refused_index").GetInt32().Should().Be(1);
        refused.GetProperty("topic").GetString().Should().Be("nda.term");
        refused.GetProperty("reason").GetString().Should().Be("not_found");
        refused.GetProperty("original").GetProperty("find").GetString().Should().Be(MisquotedFind, "the edit as the model wrote it");
        refused.GetProperty("original").GetProperty("summaryRow").GetProperty("priority").GetString().Should().Be("High");

        var kept = input.GetProperty("kept_edits").EnumerateArray().Should().ContainSingle().Subject;
        kept.GetProperty("para").GetString().Should().Be(AssignmentKey);
        kept.GetProperty("replace").GetString().Should().Be("only with");

        rig.Prompts[1].Should().Contain("ONE replacement per refused edit", "the authored instruction reaches the model");
    }

    // ── Every rewrite goes through the SAME exact-match pre-check as a first-pass edit ──────────

    [Theory]
    [InlineData("Section 9 Term", RewrittenFind, null, null, "para_not_found")] // a para that is not in the closed list
    [InlineData("9. Term.", RewrittenFind, null, null, "para_not_found")] // a prefix of the key is not the key
    [InlineData(TermKey, "one (1) years from the Effective Date", null, null, "not_found")] // the same misquote again
    [InlineData(TermKey, "shall stay in effect for one year", null, null, "not_found")] // a paraphrase
    [InlineData("1. Confidential", "Confidential Information", null, null, "not_unique")] // more than once in the clause
    [InlineData(TermKey, "ne (1) year from the Effective Date", "ne (1) year", null, "word_boundary")] // starts inside a word
    [InlineData(TermKey, RewrittenFind, "two (2) years", null, "old_not_in_find")] // old is not in find
    [InlineData(TermKey, null, null, "the Recipient shall not", "not_found")] // an insertion anchor that is not in the text
    public async Task Replan_ARewriteWhoseAnchorDoesNotFitExactly_IsStillRefusedWithTheClosedCode_NeverAppended_AndNeverRetried(
        string para, string? find, string? old, string? after, string expectedCode)
    {
        var rewrite = after is null
            ? Edit("nda.term", para, find: find, old: old, replace: "x", comment: "c", summaryRow: Row())
            : Edit("nda.term", para, after: after, insert: " x", comment: "c", summaryRow: Row());
        var rig = new Rig(_ => Edits(KeptAssignment(), RefusedTerm()), _ => Rewrites(WithIndex(1, rewrite)));
        var firstPass = await rig.FirstPassAsync();

        var result = await rig.ReplanAsync(firstPass);

        result.Replacements.Should().BeEmpty();
        result.StillRefused.Should().Equal(new AgreementRefusedEdit(1, expectedCode, "nda.term"));
        result.StillRefused[0].Content!.EditJson.Should().Contain(MisquotedFind, "the original edit stays the content: it is what the caller marks by hand");
        result.EditCount.Should().Be(1, "the refused rewrite is never part of the plan");
        using var plan = JsonDocument.Parse(result.PlanJson);
        plan.RootElement.GetProperty("edits").GetArrayLength().Should().Be(1);
        result.PlanJson.Should().NotContain("Section 9 Term", "an anchor outside the closed list is never forwarded to the engine");
        rig.Prompts.Should().HaveCount(2, "a refused rewrite is returned to the caller; the facade never re-asks or re-matches on its own");
    }

    [Fact]
    public async Task Replan_ARewriteIsCheckedAgainstTheClauseAsTheKeptEditsLeaveIt_SoItCannotQuoteWordsAKeptEditReplaced()
    {
        // The kept edit replaces "one (1) year" in the Term clause; a refused edit in the same clause is rewritten twice over (two runs).
        var keptTerm = Edit("nda.term", TermKey, find: "one (1) year", replace: "two (2) years", comment: "c", summaryRow: Row());
        var misquote = Edit("nda.term", TermKey, find: "terminate upon expiry", replace: "continue", comment: "c", summaryRow: Row());
        var overlapping = WithIndex(1, Edit("nda.term", TermKey, find: "for one (1) year from the Effective Date", old: "the Effective Date", replace: "disclosure", comment: "c", summaryRow: Row()));
        var disjoint = WithIndex(1, Edit("nda.term", TermKey, find: "obligations shall terminate upon expiration", old: "terminate upon expiration", replace: "continue for two (2) years", comment: "c", summaryRow: Row()));

        var overlappingRig = new Rig(_ => Edits(keptTerm, misquote), _ => Rewrites(overlapping));
        var disjointRig = new Rig(_ => Edits(keptTerm, misquote), _ => Rewrites(disjoint));

        var refusedResult = await overlappingRig.ReplanAsync(await overlappingRig.FirstPassAsync());
        var acceptedResult = await disjointRig.ReplanAsync(await disjointRig.FirstPassAsync());

        refusedResult.StillRefused.Should().Equal([new AgreementRefusedEdit(1, AgreementRefusalCodes.NotFound, "nda.term")],
            "the kept edit replaced those words: they are no longer visible in the clause, so the engine would refuse the quote (live run D2)");
        acceptedResult.Replacements.Should().Equal([new AgreementEditReplacement(1, "nda.term")], "the control: words the kept edit did not touch fit");
    }

    [Fact]
    public async Task Replan_ARewriteForADifferentTopic_IsRefusedEditInvalid()
    {
        var wrongTopic = WithIndex(1, Edit("nda.assignment", TermKey, find: RewrittenFind, old: "one (1) year", replace: "x", comment: "c", summaryRow: Row()));
        var rig = new Rig(_ => Edits(KeptAssignment(), RefusedTerm()), _ => Rewrites(wrongTopic));

        var result = await rig.ReplanAsync(await rig.FirstPassAsync());

        result.Replacements.Should().BeEmpty();
        result.StillRefused.Should().Equal([new AgreementRefusedEdit(1, AgreementRefusalCodes.EditInvalid, "nda.term")], "a rewrite keeps the topic of the edit it replaces");
    }

    [Fact]
    public async Task Replan_AMalformedRewrite_IsRefusedOnItsOwn_AndTheOtherRewriteIsKept()
    {
        var refusedA = Edit("nda.term", TermKey, find: MisquotedFind, replace: "x", comment: "c", summaryRow: Row());
        var refusedB = Edit("nda.assignment", AssignmentKey, find: "without the consent of the other partyy", old: "without", replace: "only with", comment: "c", summaryRow: Row("§13 Assignment"));
        var malformed = WithIndex(0, """{"topic":"nda.term","para":"9. Term. This","find":"one (1) year","old":null,"replace":"x","after":null,"insert":null,"comment":null,"summaryRow":{"section":"s","issue":"i","revision":"r","priority":"High"}}""");
        var good = WithIndex(1, Edit("nda.assignment", AssignmentKey, find: "without the consent of the other party", old: "without", replace: "only with", comment: "c", summaryRow: Row("§13 Assignment")));
        var rig = new Rig(_ => Edits(refusedA, refusedB), _ => Rewrites(malformed, good));

        var result = await rig.ReplanAsync(await rig.FirstPassAsync());

        result.Replacements.Should().Equal(new AgreementEditReplacement(1, "nda.assignment"));
        result.StillRefused.Should().Equal([new AgreementRefusedEdit(0, AgreementRefusalCodes.EditInvalid, "nda.term")], "a summary row with no comment is malformed");
        result.EditCount.Should().Be(1);
    }

    // ── At most one replacement per refused edit; indexes nobody asked about are ignored ────────

    [Fact]
    public async Task Replan_TwoRewritesForOneIndex_KeepsTheFirst_AndARewriteForAnIndexThatWasNotRefusedIsDropped()
    {
        var first = Rewrite(1);
        var second = WithIndex(1, Edit("nda.term", TermKey, find: "terminate upon expiration", replace: "continue", comment: "c", summaryRow: Row()));
        var unasked = WithIndex(7, Edit("nda.assignment", AssignmentKey, find: "Either party may assign", old: "Either party", replace: "No party", comment: "c", summaryRow: Row("§13", priority: "Low")));
        var rig = new Rig(_ => Edits(KeptAssignment(), RefusedTerm()), _ => Rewrites(first, second, unasked));

        var result = await rig.ReplanAsync(await rig.FirstPassAsync());

        result.Replacements.Should().Equal(new AgreementEditReplacement(1, "nda.term"));
        result.EditCount.Should().Be(2, "one kept edit and one rewrite: the second and the unasked one are dropped");
        result.PlanJson.Should().Contain(RewrittenFind).And.NotContain("No party");
    }

    [Fact]
    public async Task Replan_WhenTheModelWritesNoRewrite_TheRefusalStandsWithItsOriginalCode_AfterExactlyOneCall()
    {
        var rig = new Rig(_ => Edits(KeptAssignment(), RefusedTerm()), _ => Rewrites());
        var firstPass = await rig.FirstPassAsync();

        var result = await rig.ReplanAsync(firstPass);

        result.Replacements.Should().BeEmpty();
        result.StillRefused.Should().Equal(new AgreementRefusedEdit(1, AgreementRefusalCodes.NotFound, "nda.term"));
        JsonNode.DeepEquals(JsonNode.Parse(result.PlanJson), JsonNode.Parse(firstPass.PlanJson)).Should().BeTrue("nothing was added to the kept plan");
        rig.Prompts.Should().HaveCount(2);
    }

    // ── An engine-refused edit takes the same path ──────────────────────────────────────────────

    [Fact]
    public async Task Replan_AnEngineRefusedEdit_BuiltFromItsPlanEdit_IsRewrittenAndReplacesIt_WithItsSummaryRowButNoNumberOrBookmarkSent()
    {
        var rig = new Rig(_ => Edits(KeptAssignment(), Edit("nda.term", TermKey, find: RewrittenFind, old: "one (1) year", replace: "x", comment: "c", summaryRow: Row())), _ => Rewrites(Rewrite(5)));
        var firstPass = await rig.FirstPassAsync();
        firstPass.RefusedEdits.Should().BeEmpty("the pre-check accepted both: the engine is the one that refused the Term edit");

        using var plan = JsonDocument.Parse(firstPass.PlanJson);
        var planEdits = plan.RootElement.GetProperty("edits").EnumerateArray().ToList();
        var engineRefused = new AgreementRefusedEdit(5, "not_found", "nda.term") { Content = AgreementEditContent.FromPlanEdit(planEdits[1]) };
        var kept = JsonNode.Parse(firstPass.PlanJson)!.AsObject();
        kept["edits"]!.AsArray().RemoveAt(1);

        var result = await rig.Ai.ReplanRefusedEditsAsync(new AgreementReplanRequest
        {
            SegmentationJson = Segmentation(),
            KeptPlanJson = kept.ToJsonString(),
            RefusedEdits = [engineRefused],
        });

        result.Replacements.Should().Equal(new AgreementEditReplacement(5, "nda.term"));
        using var merged = JsonDocument.Parse(result.PlanJson);
        merged.RootElement.GetProperty("edits").EnumerateArray().Select(e => e.GetProperty("para").GetString()).Should().Equal(AssignmentKey, TermKey);
        var original = AuthoredActionMirror.InputSection(rig.Prompts[1]).GetProperty("refused_edits")[0].GetProperty("original");
        original.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(["topic", "para", "find", "old", "replace", "after", "insert", "comment", "summaryRow"]);
        original.GetProperty("summaryRow").EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(["section", "issue", "revision", "priority"],
            "the engine's summary number and bookmark are not the model's to see or to write");
    }

    [Fact]
    public async Task Replan_RemovingAnEngineRefusedEditWithASummaryRow_LeavesTheMergedPlansSummaryRowsNumbered1ToKInPlanOrder()
    {
        // The engine refused the FIRST summarised edit (summary n=1): the kept plan keeps n=2 for the one that stays, and the rewrite would
        // follow it as n=3. The engine's summary table accepts only 1..k in plan order (exit 3 otherwise), so the merged plan is renumbered.
        var rig = new Rig(_ => Edits(Edit("nda.term", TermKey, find: RewrittenFind, old: "one (1) year", replace: "x", comment: "c", summaryRow: Row()), KeptAssignment()), _ => Rewrites(Rewrite(5)));
        var firstPass = await rig.FirstPassAsync();
        using var plan = JsonDocument.Parse(firstPass.PlanJson);
        var planEdits = plan.RootElement.GetProperty("edits").EnumerateArray().ToList();
        planEdits.Select(e => e.GetProperty("summary").GetProperty("n").GetInt32()).Should().Equal(1, 2);
        var engineRefused = new AgreementRefusedEdit(5, "not_found", "nda.term") { Content = AgreementEditContent.FromPlanEdit(planEdits[0]) };
        var kept = JsonNode.Parse(firstPass.PlanJson)!.AsObject();
        kept["edits"]!.AsArray().RemoveAt(0);
        kept["edits"]![0]!["summary"]!["n"]!.GetValue<int>().Should().Be(2, "the kept plan has the gap");

        var result = await rig.Ai.ReplanRefusedEditsAsync(new AgreementReplanRequest
        {
            SegmentationJson = Segmentation(),
            KeptPlanJson = kept.ToJsonString(),
            RefusedEdits = [engineRefused],
        });

        result.Replacements.Should().Equal(new AgreementEditReplacement(5, "nda.term"));
        using var merged = JsonDocument.Parse(result.PlanJson);
        var edits = merged.RootElement.GetProperty("edits").EnumerateArray().ToList();
        edits.Select(e => e.GetProperty("para").GetString()).Should().Equal(AssignmentKey, TermKey);
        edits.Select(e => e.GetProperty("summary").GetProperty("n").GetInt32()).Should().Equal(1, 2);
        ValidateAgainstAcceleratorSchema(merged.RootElement).Should().BeEmpty();
    }

    [Fact]
    public async Task Replan_NumbersOnlyTheEditsThatCarryASummaryRow_AnEditWithoutOneGetsNone()
    {
        var comment = Edit("nda.assignment", AssignmentKey, find: "without the consent of the other party", old: "without", replace: "only with", comment: "c");
        var rig = new Rig(_ => Edits(comment, RefusedTerm()), _ => Rewrites(Rewrite(1)));
        var firstPass = await rig.FirstPassAsync();
        firstPass.RefusedEdits.Should().ContainSingle();

        var result = await rig.ReplanAsync(firstPass);

        using var merged = JsonDocument.Parse(result.PlanJson);
        merged.RootElement.GetProperty("edits").EnumerateArray()
            .Select(e => e.TryGetProperty("summary", out var s) ? s.GetProperty("n").GetInt32() : (int?)null).Should().Equal(null, 1);
    }

    // ── Nothing to rewrite: no Action runs ──────────────────────────────────────────────────────

    [Fact]
    public async Task Replan_WithNothingTheModelCouldRewrite_MakesNoModelCall_AndReturnsThePlanAndTheRefusalsAsTheyWere()
    {
        var rig = new Rig(_ => Edits(KeptAssignment()));
        var firstPass = await rig.FirstPassAsync();
        var noContent = new AgreementRefusedEdit(3, AgreementRefusalCodes.NotFound, "nda.term"); // an engine refusal the caller kept no content for
        var unpinnedTopic = new AgreementRefusedEdit(4, AgreementRefusalCodes.EditInvalid, string.Empty) { Content = new AgreementEditContent("x", "{}") };

        var empty = await rig.ReplanAsync(firstPass, []);
        var unsendable = await rig.Ai.ReplanRefusedEditsAsync(new AgreementReplanRequest
        {
            SegmentationJson = Segmentation(),
            KeptPlanJson = firstPass.PlanJson,
            RefusedEdits = [unpinnedTopic, noContent],
        });

        rig.Prompts.Should().ContainSingle("only the first pass called the model");
        empty.StillRefused.Should().BeEmpty();
        unsendable.Replacements.Should().BeEmpty();
        unsendable.StillRefused.Should().Equal(noContent, unpinnedTopic).And.BeInAscendingOrder(r => r.Index);
        JsonNode.DeepEquals(JsonNode.Parse(unsendable.PlanJson), JsonNode.Parse(firstPass.PlanJson)).Should().BeTrue();
    }

    // ── Failures are classified like BuildEditPlanAsync's ───────────────────────────────────────

    [Fact]
    public async Task Replan_WhenTheBindingRoutesNoAction_ThrowsBindingMissing_AndTheModelIsNotCalledAgain()
    {
        var rig = new Rig(_ => Edits(KeptAssignment(), RefusedTerm()));
        var firstPass = await rig.FirstPassAsync();
        rig.Routing.Setup(r => r.ResolveActionAsync(ConsumerTypes.AgreementEditReplan, It.IsAny<string?>(), It.IsAny<IRoutingContext?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid?)null);

        var act = () => rig.ReplanAsync(firstPass);

        (await act.Should().ThrowAsync<AgreementAiException>()).Which.ReasonCode.Should().Be(AgreementAiException.BindingMissing);
        rig.Prompts.Should().ContainSingle();
    }

    [Fact]
    public async Task Replan_WhenTheModelCallFails_ThrowsCompletionFailed_AfterOneCall_AndNeverRetries()
    {
        var rig = new Rig(_ => Edits(KeptAssignment(), RefusedTerm()), _ => throw new HttpRequestException("upstream 500"));
        var firstPass = await rig.FirstPassAsync();

        var act = () => rig.ReplanAsync(firstPass);

        var ex = (await act.Should().ThrowAsync<AgreementAiException>()).Which;
        ex.ReasonCode.Should().Be(AgreementAiException.CompletionFailed);
        ex.ConsumerType.Should().Be(ConsumerTypes.AgreementEditReplan);
        rig.Prompts.Should().HaveCount(2, "the first pass and exactly one rewrite attempt");
    }

    [Theory]
    [InlineData("""{"edits":[{"refused_index":"1"}]}""")] // refused_index is not a number
    [InlineData("""{"edits":[{"topic":"nda.term"}]}""")] // no refused_index
    [InlineData("""{"edits":"none"}""")] // edits is not an array
    [InlineData("""[]""")] // not an object
    public async Task Replan_WhenTheOutputBreaksItsContract_ThrowsOutputInvalid_WithAPathAndNoText(string reply)
    {
        var rig = new Rig(_ => Edits(KeptAssignment(), RefusedTerm()), _ => reply);
        var firstPass = await rig.FirstPassAsync();

        var act = () => rig.ReplanAsync(firstPass);

        var ex = (await act.Should().ThrowAsync<AgreementAiException>()).Which;
        ex.ReasonCode.Should().Be(AgreementAiException.OutputInvalid);
        ex.Message.Should().StartWith("The rewrite of the refused edits").And.Contain("'$");
        EditTextFragments.Should().OnlyContain(f => !ex.Message.Contains(f, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Replan_WhenTheKeptPlanDoesNotFitTheSegmentation_ThrowsArgumentException_BeforeAnyModelCall_WithoutTheText()
    {
        var rig = new Rig(_ => Edits(KeptAssignment(), RefusedTerm()));
        var firstPass = await rig.FirstPassAsync();
        var kept = JsonNode.Parse(firstPass.PlanJson)!.AsObject();
        kept["edits"]![0]!["find"] = "a quote that is nowhere in the clause";

        var act = () => rig.Ai.ReplanRefusedEditsAsync(new AgreementReplanRequest
        {
            SegmentationJson = Segmentation(),
            KeptPlanJson = kept.ToJsonString(),
            RefusedEdits = firstPass.RefusedEdits,
        });

        var ex = (await act.Should().ThrowAsync<ArgumentException>()).Which;
        ex.Message.Should().Contain("Kept plan edit 0 does not fit the segmentation (not_found)").And.NotContain("nowhere in the clause");
        rig.Prompts.Should().ContainSingle("no rewrite was attempted");
    }

    [Fact]
    public async Task Replan_WithTwoRefusedEditsOfOneIndex_ThrowsArgumentException_BeforeAnyModelCall()
    {
        var rig = new Rig(_ => Edits(KeptAssignment(), RefusedTerm()));
        var firstPass = await rig.FirstPassAsync();

        var act = () => rig.ReplanAsync(firstPass, firstPass.RefusedEdits[0], firstPass.RefusedEdits[0]);

        await act.Should().ThrowAsync<ArgumentException>();
        rig.Prompts.Should().ContainSingle();
    }

    // ── ADR-015: no edit text in logs, messages, serialized state or ToString ───────────────────

    [Fact]
    public async Task Replan_NeverPutsEditTextInALog_AnExceptionMessage_OrAnySerializedOrPrintedRefusal()
    {
        // Success, a refused rewrite, a malformed rewrite and a failed call, each through the real facade, resolver, runner and renderer.
        var accepted = new Rig(_ => Edits(KeptAssignment(), RefusedTerm()), _ => Rewrites(Rewrite(1)));
        var refusedAgain = new Rig(_ => Edits(KeptAssignment(), RefusedTerm()), _ => Rewrites(WithIndex(1, Edit("nda.term", "Section 9 Term", find: RewrittenFind, replace: RewrittenReplace, comment: "c"))));
        var failing = new Rig(_ => Edits(KeptAssignment(), RefusedTerm()), _ => throw new HttpRequestException(RewrittenReplace));
        var firstPass = await accepted.FirstPassAsync();
        await refusedAgain.FirstPassAsync();
        await failing.FirstPassAsync();

        var okResult = await accepted.ReplanAsync(firstPass);
        var refusedResult = await refusedAgain.ReplanAsync(firstPass);
        var failure = await FluentActions.Awaiting(() => failing.ReplanAsync(firstPass)).Should().ThrowAsync<AgreementAiException>();

        var facade = string.Join('\n', accepted.FacadeLogs.Concat(refusedAgain.FacadeLogs).Concat(failing.FacadeLogs));
        facade.Should().Contain("Agreement refused edits rewritten", "the success line is logged: with counts only");
        facade.Should().Contain("Agreement AI capability failed", "the failure line is logged: with codes only");
        EditTextFragments.Should().OnlyContain(f => !facade.Contains(f, StringComparison.Ordinal),
            "the facade logs counts, codes and ids only, even when the failing call's own exception message carries the edit");
        var allLayers = string.Join('\n', accepted.Logs.Concat(refusedAgain.Logs));
        EditTextFragments.Should().OnlyContain(f => !allLayers.Contains(f, StringComparison.Ordinal), "no layer (resolver, runner, renderer) logs edit text");
        EditTextFragments.Should().OnlyContain(f => !failure.Which.Message.Contains(f, StringComparison.Ordinal));

        var refused = firstPass.RefusedEdits.Single();
        refused.Content.Should().NotBeNull();
        refused.Content!.Para.Should().Be(TermKey);
        refused.Content.EditJson.Should().Contain(MisquotedFind, "the caller can read the content explicitly to stage it for the rewrite");
        var surfaces = new[]
        {
            refused.ToString(),
            refused.Content.ToString(),
            JsonSerializer.Serialize(refused),
            JsonSerializer.Serialize(firstPass.RefusedEdits),
            JsonSerializer.Serialize(refusedResult.StillRefused),
            refusedResult.StillRefused[0].ToString(),
            okResult.Replacements[0].ToString(),
        };
        surfaces.Should().OnlyContain(s => !s.Contains("years from", StringComparison.Ordinal) && !s.Contains("Section 9", StringComparison.Ordinal));
        JsonSerializer.Serialize(refused).Should().NotContain("Content", "the content is never serialized by default");
    }

    [Fact]
    public void ARefusedEdit_IsEqualByIndexCodeAndTopicOnly_SoItsContentNeverTakesPartInAComparison()
    {
        var withContent = new AgreementRefusedEdit(2, "not_found", "nda.term") { Content = new AgreementEditContent("p", """{"find":"secret"}""") };
        var without = new AgreementRefusedEdit(2, "not_found", "nda.term");

        withContent.Should().Be(without);
        withContent.GetHashCode().Should().Be(without.GetHashCode());
        withContent.Should().NotBe(new AgreementRefusedEdit(2, "not_unique", "nda.term"));
        withContent.Should().NotBe(new AgreementRefusedEdit(3, "not_found", "nda.term"));
    }

    // ── What the first pass keeps for a rewrite ─────────────────────────────────────────────────

    [Fact]
    public async Task BuildEditPlan_KeepsTheRefusedEditsContent_ForAPinnedTopic_OfAMalformedEditToo_ButNotForATopicOutsideTheStandard()
    {
        var malformed = """{"topic":"nda.term","para":"9. Term. This","find":"one (1) year","old":null,"replace":"x","after":null,"insert":null,"comment":null,"summaryRow":{"section":"s","issue":"i","revision":"r","priority":"High"}}""";
        var unpinned = Edit("nda.invented-topic", TermKey, find: "one (1) year", replace: "x", comment: "c");
        var rig = new Rig(_ => Edits(RefusedTerm(), malformed, unpinned));

        var plan = await rig.FirstPassAsync();

        plan.RefusedEdits.Select(r => (r.Index, r.Code, r.TopicId)).Should().Equal(
            (0, "not_found", "nda.term"), (1, "edit_invalid", "nda.term"), (2, "edit_invalid", string.Empty));
        plan.RefusedEdits[0].Content!.EditJson.Should().Contain(MisquotedFind);
        plan.RefusedEdits[1].Content!.Para.Should().Be(TermKey, "a malformed edit travels as the model wrote it");
        plan.RefusedEdits[2].Content.Should().BeNull("a topic outside the pinned standard has nothing to rewrite on, and model text is never carried");
    }

    // ── Helpers ─────────────────────────────────────────────────────────────────────────────────

    /// <summary>A well-formed, well-anchored Assignment edit the first pass keeps.</summary>
    private static string KeptAssignment() =>
        Edit("nda.assignment", AssignmentKey, find: "without the consent of the other party", old: "without", replace: "only with", comment: "c", summaryRow: Row("§13 Assignment"));

    /// <summary>A Term edit the pre-check refuses (not_found): the misquote of the clause.</summary>
    private static string RefusedTerm() =>
        Edit("nda.term", TermKey, find: MisquotedFind, old: "one (1) years", replace: "two (2) years", comment: "c", summaryRow: Row());

    /// <summary>The corrected Term edit for refused index <paramref name="index"/>.</summary>
    private static string Rewrite(int index) =>
        WithIndex(index, Edit("nda.term", TermKey, find: RewrittenFind, old: "one (1) year", replace: RewrittenReplace, comment: "c", summaryRow: Row()));

    private static string Edit(
        string topic, string para, string? find = null, string? old = null, string? replace = null, string? after = null, string? insert = null,
        string? comment = "c", object? summaryRow = null) =>
        JsonSerializer.Serialize(new { topic, para, find, old, replace, after, insert, comment, summaryRow });

    /// <summary>Adds the rewrite Action's refused_index member to an edit item.</summary>
    private static string WithIndex(int index, string edit)
    {
        var node = JsonNode.Parse(edit)!.AsObject();
        var withIndex = new JsonObject { ["refused_index"] = index };
        foreach (var (name, value) in node.ToList())
        {
            node.Remove(name);
            withIndex[name] = value;
        }

        return withIndex.ToJsonString();
    }

    private static object Row(string section = "§9 Term", string issue = "i", string revision = "r", string priority = "High") =>
        new { section, issue, revision, priority };

    private static string Edits(params string[] edits) => "{\"edits\":[" + string.Join(',', edits) + "],\"unplaceable\":[]}";

    private static string Rewrites(params string[] edits) => "{\"edits\":[" + string.Join(',', edits) + "]}";

    private static string Segmentation() =>
        File.ReadAllText(Path.Combine(AuthoredActionMirror.RepoRoot(), "tests", "fixtures", "intake", "agreement-edit-plan", $"{Nda01}.segmentation.json"));

    /// <summary>Evaluates a plan against the accelerator's schema file (not the facade's embedded copy of it). Returns the failing instance locations (empty = valid).</summary>
    private static List<string> ValidateAgainstAcceleratorSchema(JsonElement plan)
    {
        // The $id is dropped so this copy never collides in the global schema registry with the facade's embedded copy of the same schema.
        var node = JsonNode.Parse(File.ReadAllText(Path.Combine(AuthoredActionMirror.RepoRoot(), "src", "accelerators", "core", "schemas", "edit-plan.schema.json")))!.AsObject();
        node.Remove("$id");
        var schema = JsonSchema.FromText(node.ToJsonString());
        var options = new EvaluationOptions { OutputFormat = OutputFormat.List, RequireFormatValidation = true };
        lock (SchemaLock)
        {
            var result = schema.Evaluate(plan, options);
            return result.IsValid
                ? []
                : result.Details.Where(d => !d.IsValid && d.Errors is not null).Select(d => d.InstanceLocation.ToString()).Distinct().ToList();
        }
    }

    private static readonly object SchemaLock = new();

    /// <summary>A real <see cref="ILogger"/> that records the formatted message, the structured values and the exception text of every entry.</summary>
    private sealed class CaptureLogger<T>(List<string> sink, List<string>? also = null) : ILogger<T>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var values = state is IEnumerable<KeyValuePair<string, object?>> pairs ? string.Join(' ', pairs.Select(p => $"{p.Key}={p.Value}")) : string.Empty;
            var line = $"{formatter(state, exception)} | {values} | {exception}";
            lock (sink)
            {
                sink.Add(line);
                also?.Add(line);
            }
        }
    }
}
