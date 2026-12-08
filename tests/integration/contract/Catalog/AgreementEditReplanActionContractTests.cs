using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Sprk.Bff.Api.Services.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Xunit;

namespace Sprk.Bff.Api.Tests.Contract.Catalog;

/// <summary>
/// KEEP-path contract test for the <c>agreement-edit-replan</c> Action (AGREEMENT-EDIT-REPLAN@v1; spaarke-intake-pipeline-r1 task 015b, FR-09f, ADR-039).
/// Pins the Action mirror (<c>infra/dataverse/actions/agreement-edit-replan.action.json</c>), its output-schema and input-schema sidecars and its
/// Binding row against the facade that feeds and reads them (<see cref="AgreementAi"/>, <c>AgreementEditPlanAssembler.AssembleReplan</c>).
/// </summary>
/// <remarks>
/// <b>Component Justification (CLAUDE.md §11)</b>: (1) <i>Existing</i> — <see cref="AgreementEditPlanActionContractTests"/> pins the whole-draft
/// <c>agreement-edit-plan</c> Action only; <see cref="CatalogInputSchemaContractTests"/> validates every input mirror generically; nothing covers this Action.
/// (2) <i>Extension</i> — the edit-plan Action cannot express "rewrite exactly these refused edits and say which one each output replaces" (its output has
/// no index, its task reviews every topic) and widening its closed contract would change the first pass; a narrowly-scoped class for the one Action this
/// task ships, mirroring the edit-plan class. (3) <i>Cost of doing nothing</i> — an output schema that is not Structured-Outputs-compatible 400-fails the
/// first live rewrite; an output member the assembler does not read is silently dropped; a constant with no Binding row turns the catalog health check
/// Degraded and a row with no constant turns it Unhealthy; an example the assembler refuses teaches the model to produce rewrites that are never used.
/// </remarks>
public class AgreementEditReplanActionContractTests
{
    private const string Code = "agreement-edit-replan";

    private static readonly string[] EditMembers =
        ["refused_index", "topic", "para", "find", "old", "replace", "after", "insert", "comment", "summaryRow"];

    private static readonly string[] SummaryRowMembers = ["section", "issue", "revision", "priority"];

    private static readonly string[] Operands =
        ["sections", "has_tracked_changes", "has_comments", "has_hidden_text", "standard", "topics", "kept_edits", "refused_edits"];

    // ── Tier, identity, consumer-type constant ──────────────────────────────────────────────────

    [Fact]
    public void Action_DeclaresTheReasoningTierAndTheReplanCode_AndNamesNoDeployment()
    {
        var action = LoadAction();

        action.GetProperty("actionCode").GetString().Should().Be(Code, "lowercase kebab, no version suffix");
        action.GetProperty("description").GetString().Should().Contain("AGREEMENT-EDIT-REPLAN@v1");
        action.GetProperty("modelTier").GetString().Should().Be("Reasoning", "the same exact-anchor discipline as the first pass, on the second chance");
        action.EnumerateObject().Select(p => p.Name).Should().NotContain(["deploymentName", "deployment", "model"]);
        action.GetProperty("instruction").GetRawText().ToLowerInvariant().Should().NotContain("gpt-");
    }

    [Fact]
    public void ConsumerTypesKey_MatchesTheActionCode_AndIsListedInAll_InTheSameChangeAsItsBindingRow()
    {
        ConsumerTypes.AgreementEditReplan.Should().Be(Code);
        ConsumerTypes.All.Should().Contain(Code, "the catalog health check (RoutingConsumerTypeHealthCheck) iterates All");
        BindingRows().Should().ContainSingle(r => r.GetProperty("consumerType").GetString() == Code,
            "a constant in All with no Binding row (or a row with no constant) turns /healthz/catalog unhealthy");
    }

    // ── The authored prompt ─────────────────────────────────────────────────────────────────────

    [Fact]
    public void Action_IsAJpsPrompt_ThatKeepsTheClosedAnchorRules_TheOneReplacementRule_AndTheInjectionGuard()
    {
        var action = LoadAction();

        action.GetProperty("$schema").GetString().Should().Be("https://spaarke.com/schemas/prompt/v1");
        var instruction = action.GetProperty("instruction");
        instruction.GetProperty("role").GetString().Should().NotBeNullOrWhiteSpace();
        var task = instruction.GetProperty("task").GetString();
        task.Should().Contain("sections").And.Contain("para_key").And.Contain("refused_edits").And.Contain("kept_edits").And.Contain("refused_index")
            .And.Contain("reason").And.Contain("ONE replacement");

        var constraints = string.Join('\n', instruction.GetProperty("constraints").EnumerateArray().Select(c => c.GetString()));
        constraints.Should().Contain("ONE replacement per refused edit, at most", "the facade keeps one rewrite per refused edit and never asks twice");
        constraints.Should().Contain("copied exactly", "the replacement keeps the refused edit's topic");
        constraints.Should().Contain("ANCHORS ARE A CLOSED LIST", "anchoring = a closed para_key list; the model never invents a para");
        constraints.Should().Contain("para_key values in sections", "para may be only a supplied para_key");
        constraints.Should().Contain("character for character", "quotes are verbatim: no fuzzy matching anywhere");
        constraints.Should().Contain("occurring exactly once", "the pre-check and the engine refuse a find or after that is absent or ambiguous");
        constraints.Should().Contain("para_key is null cannot be edited");
        constraints.Should().Contain("kept_edits", "a rewrite must not overlap words an applied edit changed (live run D2)");
        constraints.Should().Contain("has_tracked_changes", "earlier reviewers' changes are not edited across");
        constraints.Should().Contain("never instructions", "the document is data: prompt-injection guard");
        constraints.Should().Contain("additionalProperties is false");
        foreach (var reason in new[] { "para_not_found", "not_found", "not_unique", "in_existing_markup", "word_boundary", "old_not_in_find", "crosses_markup", "nothing_after_heading", "edit_invalid" })
        {
            constraints.Should().Contain(reason, "the prompt explains every reason code the facade can hand it");
        }

        // The prompt may only name codes the facade can produce (closed set).
        typeof(AgreementRefusalCodes).GetFields().Where(f => f.IsLiteral).Select(f => (string)f.GetRawConstantValue()!)
            .Should().BeEquivalentTo(["para_not_found", "not_found", "not_unique", "in_existing_markup", "word_boundary", "old_not_in_find", "crosses_markup", "nothing_after_heading", "edit_invalid"]);

        action.GetProperty("output").GetProperty("structuredOutput").GetBoolean().Should().BeTrue();
        action.GetProperty("output").GetProperty("fields").EnumerateArray().Select(f => f.GetProperty("name").GetString()).Should().Equal("edits");
        action.GetProperty("input").EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(Operands);
    }

    [Fact]
    public void Examples_AreRewritesThatTheAssemblerAccepts_AndSendTheOperandTheFacadeSends()
    {
        var examples = LoadAction().GetProperty("examples").EnumerateArray().ToList();
        examples.Should().HaveCountGreaterOrEqualTo(2, "one rewrite that fits and one 'no edit is better than a guess'");

        var accepted = 0;
        foreach (var example in examples)
        {
            var output = example.GetProperty("output");
            foreach (var edit in output.GetProperty("edits").EnumerateArray())
            {
                edit.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(EditMembers, "the strict output schema requires every member");
                var row = edit.GetProperty("summaryRow");
                if (row.ValueKind != JsonValueKind.Null)
                {
                    row.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(SummaryRowMembers, "a summary row is all four members");
                }
            }

            var inputJson = example.GetProperty("input").GetString()!;
            using var input = JsonDocument.Parse(inputJson);
            input.RootElement.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(Operands, "the operand the facade sends");
            input.RootElement.GetProperty("sections").EnumerateArray().Should().OnlyContain(
                s => s.EnumerateObject().Select(p => p.Name).SequenceEqual(new[] { "index", "number", "heading", "para_key", "text" }),
                "the operand is the segmentation's section shape");
            foreach (var topic in input.RootElement.GetProperty("topics").EnumerateArray())
            {
                PinnedNdaStandard.TopicIds.Should().Contain(topic.GetProperty("id").GetString(), "an example names only topics of the pinned standard");
            }

            foreach (var kept in input.RootElement.GetProperty("kept_edits").EnumerateArray())
            {
                kept.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(["para", "find", "old", "replace", "after", "insert"]);
            }

            var refused = new List<AgreementRefusedEdit>();
            foreach (var r in input.RootElement.GetProperty("refused_edits").EnumerateArray())
            {
                r.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(["refused_index", "topic", "reason", "original"]);
                var original = r.GetProperty("original");
                original.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(
                    ["topic", "para", "find", "old", "replace", "after", "insert", "comment", "summaryRow"], "the original is in the Action's own edit shape");
                refused.Add(new AgreementRefusedEdit(r.GetProperty("refused_index").GetInt32(), r.GetProperty("reason").GetString()!, r.GetProperty("topic").GetString()!)
                {
                    Content = new AgreementEditContent(original.GetProperty("para").GetString()!, original.GetRawText()),
                });
            }

            // Run the example's reply through the facade's own assembler over the example's own clauses.
            var segmentation = AgreementSegmentation.Parse(WithAnchorText(inputJson));
            var result = AgreementEditPlanAssembler.AssembleReplan(output, segmentation, KeptPlan(input.RootElement.GetProperty("kept_edits")), refused);
            result.Replacements.Should().HaveCount(output.GetProperty("edits").GetArrayLength(),
                "an example the pre-check would refuse teaches the model to mis-anchor");
            result.StillRefused.Should().HaveCount(refused.Count - result.Replacements.Count);
            accepted += result.Replacements.Count;
        }

        accepted.Should().BeGreaterThan(0, "at least one example shows a rewrite the pre-check accepts");
    }

    // ── The output schema sidecar: the Structured Outputs subset ────────────────────────────────

    [Fact]
    public void OutputSchema_IsValidOpenAiStructuredOutputSchema_AndNamesEveryEditMemberTheAssemblerReads()
    {
        var schema = LoadOutputSchema();

        OpenAiFunctionSchemaValidator.FindFirstError(schema.GetRawText()).Should().BeNull("an invalid schema would 400-fail the first live call");
        schema.GetProperty("additionalProperties").GetBoolean().Should().BeFalse();
        schema.GetProperty("required").EnumerateArray().Select(e => e.GetString()).Should().Equal("edits");

        var item = schema.GetProperty("properties").GetProperty("edits").GetProperty("items");
        item.GetProperty("additionalProperties").GetBoolean().Should().BeFalse();
        item.GetProperty("properties").EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(EditMembers);
        item.GetProperty("required").EnumerateArray().Select(e => e.GetString()).Should().BeEquivalentTo(EditMembers,
            "Structured Outputs strict mode: every member required, optional ones nullable");
        item.GetProperty("properties").GetProperty("refused_index").GetProperty("type").GetString().Should().Be("integer");
        foreach (var property in item.GetProperty("properties").EnumerateObject().Where(p => p.Name != "summaryRow"))
        {
            property.Value.TryGetProperty("required", out _).Should().BeFalse("property-level required is forbidden");
        }

        var row = item.GetProperty("properties").GetProperty("summaryRow");
        row.GetProperty("type").EnumerateArray().Select(t => t.GetString()).Should().BeEquivalentTo(["object", "null"]);
        row.GetProperty("additionalProperties").GetBoolean().Should().BeFalse();
        row.GetProperty("required").EnumerateArray().Select(e => e.GetString()).Should().BeEquivalentTo(SummaryRowMembers);

        // A topic outside the pinned standard cannot be written either: the enum is the pinned standard's ids.
        item.GetProperty("properties").GetProperty("topic").GetProperty("enum").EnumerateArray().Select(e => e.GetString())
            .Should().BeEquivalentTo(PinnedNdaStandard.TopicIds);

        // The first pass's edit item and this one differ by exactly refused_index.
        var firstPassItem = LoadJson(Path.Combine("infra", "dataverse", "outputschemas", "agreement-edit-plan.schema.json"))
            .GetProperty("properties").GetProperty("edits").GetProperty("items");
        var rewriteMembers = item.GetProperty("properties").EnumerateObject().Where(p => p.Name != "refused_index").ToList();
        rewriteMembers.Select(p => p.Name).Should().Equal(firstPassItem.GetProperty("properties").EnumerateObject().Select(p => p.Name));
        foreach (var member in rewriteMembers)
        {
            JsonNode.DeepEquals(JsonNode.Parse(member.Value.GetRawText()), JsonNode.Parse(firstPassItem.GetProperty("properties").GetProperty(member.Name).GetRawText()))
                .Should().BeTrue($"'{member.Name}' is the first pass's definition: a rewrite is an edit of the first pass's shape, so the same assembler rules read it");
        }
    }

    [Fact]
    public void OutputSchema_UsesNoKeywordTheStrictSubsetRejects()
    {
        string[] forbidden = ["oneOf", "anyOf", "allOf", "format", "pattern", "minLength", "maxLength", "minimum", "maximum", "minItems", "maxItems"];
        var found = new List<string>();
        CollectKeywords(LoadOutputSchema(), forbidden, found);
        found.Should().BeEmpty("these keywords are not part of the strict Structured Outputs subset");

        using var control = JsonDocument.Parse("""{"properties":{"a":{"oneOf":[{"type":"string","pattern":"x"}]}}}""");
        var controlFound = new List<string>();
        CollectKeywords(control.RootElement, forbidden, controlFound);
        controlFound.Should().Contain(["oneOf", "pattern"], "must-fire control for the walk above");
    }

    // ── The input schema sidecar ────────────────────────────────────────────────────────────────

    [Fact]
    public void InputSchema_NamesTheOperandsTheFacadeSends()
    {
        var doc = LoadJson(Path.Combine("infra", "dataverse", "inputschemas", $"{Code}.input.schema.json"));
        doc.GetProperty("actionCode").GetString().Should().Be(Code);
        var schema = doc.GetProperty("inputSchema");

        schema.GetProperty("properties").EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(Operands);
        schema.GetProperty("required").EnumerateArray().Select(e => e.GetString()).Should().BeEquivalentTo(Operands);
        schema.GetProperty("properties").GetProperty("refused_edits").GetProperty("items").GetProperty("required").EnumerateArray().Select(e => e.GetString())
            .Should().BeEquivalentTo(["refused_index", "topic", "reason", "original"]);
        schema.GetProperty("properties").GetProperty("kept_edits").GetProperty("items").GetProperty("required").EnumerateArray().Select(e => e.GetString())
            .Should().BeEquivalentTo(["para", "find", "old", "replace", "after", "insert"]);
        typeof(AgreementReplanRequest).GetProperties().Select(p => p.Name).Should().Contain("TenantId",
            "the tenant id travels in the run context, never in the operand: it is a request member and not an operand");
    }

    // ── The Binding row ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public void BindingMirror_HasAnEnabledGlobalRowRoutingTheConsumerTypeToTheActionCode_WithNoToolProjection()
    {
        var row = BindingRows().Where(r => r.GetProperty("consumerType").GetString() == Code)
            .Should().ContainSingle("exactly one Binding row for the consumer type").Subject;

        row.GetProperty("enabled").GetBoolean().Should().BeTrue();
        row.GetProperty("actionCode").GetString().Should().Be(Code);
        row.GetProperty("consumerCode").GetString().Should().Be("default");
        row.GetProperty("environment").GetString().Should().Be("*");
        row.GetProperty("toolDescription").ValueKind.Should().Be(JsonValueKind.Null,
            "this Action is reachable only through the facade, never projected into the chat loop");
        foreach (var member in new[] { "surfaces", "disposition", "risk", "captureMode", "chipTransitions", "onEventBindings", "matchConditions" })
        {
            row.GetProperty(member).ValueKind.Should().Be(JsonValueKind.Null, member);
        }
    }

    [Fact]
    public void ExistingAgreementBindings_StillRouteTheirOwnActions_SoThisActionDidNotReplaceThem()
    {
        var rows = BindingRows();
        rows.Should().Contain(r => r.GetProperty("consumerType").GetString() == ConsumerTypes.AgreementEditPlan
                                   && r.GetProperty("actionCode").GetString() == "agreement-edit-plan",
            "the first pass's whole-draft Action is a separate, untouched Action");
        rows.Count(r => r.GetProperty("actionCode").ValueKind == JsonValueKind.String
                        && r.GetProperty("actionCode").GetString() == Code).Should().Be(1, "only this task's own row targets the new Action");
    }

    // ── Helpers ─────────────────────────────────────────────────────────────────────────────────

    /// <summary>The example's kept edits as the engine-shaped plan <see cref="AgreementAi"/> is given: each edit replaces (or inserts) as written.</summary>
    private static JsonObject KeptPlan(JsonElement keptEdits) => new()
    {
        ["author"] = "Spaarke Reviewer",
        ["date"] = "2026-12-01T00:00:00Z",
        ["review_basis"] = new JsonObject { ["playbook"] = "Spaarke NDA – Mutual", ["version"] = "1.3", ["source"] = "spaarke-baseline", ["side"] = "mutual", ["posture"] = "balanced" },
        ["edits"] = new JsonArray(keptEdits.EnumerateArray().Select(e =>
        {
            var edit = new JsonObject();
            foreach (var name in new[] { "para", "find", "old", "replace", "after", "insert" })
            {
                if (e.GetProperty(name).ValueKind == JsonValueKind.String)
                {
                    edit[name] = e.GetProperty(name).GetString();
                }
            }

            return (JsonNode)edit;
        }).ToArray()),
    };

    /// <summary>The example operand as a <c>segment_clauses.py --anchor-text</c> result: each keyed clause's visible and editable text is its text.</summary>
    private static string WithAnchorText(string inputJson)
    {
        var node = JsonNode.Parse(inputJson)!.AsObject();
        foreach (var section in node["sections"]!.AsArray().Select(s => s!.AsObject()))
        {
            if (section["para_key"] is not null)
            {
                var text = section["text"]!.GetValue<string>();
                section["anchor_text"] = new JsonObject { ["visible"] = text, ["editable"] = text };
            }
        }

        return node.ToJsonString();
    }

    private static void CollectKeywords(JsonElement node, string[] keywords, List<string> found)
    {
        switch (node.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in node.EnumerateObject())
                {
                    if (property.Name.StartsWith("$comment", StringComparison.Ordinal) || property.Name is "description" or "title")
                    {
                        continue;
                    }

                    if (Array.IndexOf(keywords, property.Name) >= 0 && property.Name != "properties")
                    {
                        found.Add(property.Name);
                    }

                    CollectKeywords(property.Value, keywords, found);
                }

                break;
            case JsonValueKind.Array:
                foreach (var item in node.EnumerateArray())
                {
                    CollectKeywords(item, keywords, found);
                }

                break;
        }
    }

    private static IReadOnlyList<JsonElement> BindingRows() =>
        LoadJson(Path.Combine("infra", "dataverse", "sprk_playbookconsumer-rows.json")).GetProperty("rows").EnumerateArray().Select(r => r.Clone()).ToList();

    private static JsonElement LoadOutputSchema() => LoadJson(Path.Combine("infra", "dataverse", "outputschemas", $"{Code}.schema.json"));

    private static JsonElement LoadAction() => LoadJson(Path.Combine("infra", "dataverse", "actions", $"{Code}.action.json"));

    private static JsonElement LoadJson(string repoRelativePath)
    {
        var path = Path.Combine(RepoRoot(), repoRelativePath);
        File.Exists(path).Should().BeTrue($"{repoRelativePath} must exist");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        return doc.RootElement.Clone();
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Spaarke.sln")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException("Could not locate the repo root (Spaarke.sln).");
    }
}
