using System.Text.Json;
using FluentAssertions;
using Sprk.Bff.Api.Services.Ai.AgentProfiles;
using Sprk.Bff.Api.Services.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.LinearConsumers;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Xunit;

namespace Sprk.Bff.Api.Tests.Contract.Catalog;

/// <summary>
/// KEEP-path contract test for the <c>agreement-obligations</c> Action (specialist-legal-agents-contracts-r2 task 023 part A, FR-20, FR-03, ADR-039). Pins the Action mirror, its
/// output- and input-schema sidecars and its Binding row against the facade that feeds and reads them (<see cref="AgreementAi.ExtractObligationsAsync"/>,
/// <c>AgreementObligationsAssembler</c>).
/// </summary>
/// <remarks>
/// <b>Component Justification (CLAUDE.md section 11)</b>: (1) <i>Existing</i> — <see cref="AgreementKeyTermsActionContractTests"/> pins the key-term Action only;
/// <see cref="CatalogInputSchemaContractTests"/> validates every input mirror generically. (2) <i>Extension</i> — the sibling Action's own narrow class, mirroring the
/// key-term class. (3) <i>Cost of doing nothing</i> — a schema the strict subset rejects 400-fails the first live call; a member the assembler does not read would make
/// every answer refuse; an example the assembler refuses (or whose quote is not in its own text) teaches the model answers that are never used; a per-run maximum whose worst
/// answer does not fit the output ceiling would cut the model's JSON mid-answer and refuse the whole call; a constant with no Binding row turns <c>/healthz/catalog</c> Degraded.
/// </remarks>
public class AgreementObligationsActionContractTests
{
    private const string Code = "agreement-obligations";

    private static readonly string[] Operands = ["agreement_text", "party_hint", "max_proposals"];

    private static readonly string[] ProposalMembers = ["kind", "subject", "description", "party", "due_date", "due_rule", "quote", "clause", "reason", "confidence"];

    [Fact]
    public void Action_IsTheCode_AndNamesNoDeployment()
    {
        var action = LoadAction();

        action.GetProperty("actionCode").GetString().Should().Be(Code);
        action.GetProperty("description").GetString().Should().Contain("AGREEMENT-OBLIGATIONS@v1");
        action.EnumerateObject().Select(p => p.Name).Should().NotContain(["deploymentName", "deployment", "model"]);
        action.GetProperty("instruction").GetRawText().ToLowerInvariant().Should().NotContain("gpt-");
        action.GetProperty("$comment-modelTier").GetString().Should().Contain("DOCUMENTARY ONLY", "FR-03: the caller's tier is passed on every run");
    }

    [Fact]
    public void TheReturnedActionVersion_IsTheAuthoredActionsNameAndVersion()
    {
        var action = LoadAction();
        var version = action.GetProperty("$version").GetInt32();

        AgreementObligationsAction.Version.Should().Be($"AGREEMENT-OBLIGATIONS@v{version}");
        action.GetProperty("description").GetString().Should().Contain(AgreementObligationsAction.Version);
        AgreementObligationsAction.Version.ToLowerInvariant().Should().StartWith(Code, "the version names the Action code");
    }

    /// <summary>The worst proposal, built from the output schema's own members at the facade's own limits, with its separator to the next proposal.</summary>
    private static string WorstProposal(JsonElement item)
    {
        var members = item.GetProperty("properties").EnumerateObject().Select(p => p.Name).ToList();
        members.Should().BeEquivalentTo(ProposalMembers);
        var longestKind = item.GetProperty("properties").GetProperty("kind").GetProperty("enum").EnumerateArray().Select(e => e.GetString()!).MaxBy(s => s.Length)!;
        var longestConfidence = item.GetProperty("properties").GetProperty("confidence").GetProperty("enum").EnumerateArray().Select(e => e.GetString()!).MaxBy(s => s.Length)!;
        var values = new Dictionary<string, string>
        {
            ["kind"] = longestKind,
            ["subject"] = new string('s', AgreementObligationsLimits.MaxSubjectChars),
            ["description"] = new string('d', AgreementObligationsLimits.MaxDescriptionChars),
            ["party"] = new string('p', AgreementObligationsLimits.MaxPartyChars),
            ["due_date"] = new string('9', AgreementObligationsLimits.DueDateChars),
            ["due_rule"] = new string('r', AgreementObligationsLimits.MaxDueRuleChars),
            ["quote"] = new string('q', AgreementObligationsLimits.MaxQuoteChars),
            ["clause"] = new string('c', AgreementObligationsLimits.MaxClauseChars),
            ["reason"] = new string('n', AgreementObligationsLimits.MaxReasonChars),
            ["confidence"] = longestConfidence,
        };
        return "{" + string.Join(",", ProposalMembers.Select(m => $"\"{m}\":\"{values[m]}\"")) + "},";
    }

    [Theory]
    [InlineData(4, 7, "Latin text: about 4 characters a token")]
    [InlineData(1, 1, "any script: one token per character")]
    public void TheMaximum_IsTheLargestWhoseWorstAnswerStaysWithinSixtyPercentOfTheOutputCeiling(int charsPerToken, int expectedMax, string basis)
    {
        var schema = LoadOutputSchema();
        var proposal = WorstProposal(schema.GetProperty("properties").GetProperty("proposals").GetProperty("items"));
        var wrapperChars = "{\"proposals\":[]}".Length;
        var ceiling = ActionRunner.MaxOutputTokensCeiling;
        var budgetChars = ceiling * charsPerToken * 6 / 10;

        proposal.Length.Should().Be(1318, "kind 10 + subject 120 + description 300 + party 80 + due_date 10 + due_rule 160 + quote 300 + clause 40 + reason 160 + confidence 6 + the ten keys, their quotes, colons, commas and braces");
        wrapperChars.Should().Be(16);
        ceiling.Should().Be(4000, "the sizing assumes the executor's ceiling; if it moves, derive the maximum again");
        ((expectedMax * proposal.Length) + wrapperChars).Should().BeLessThanOrEqualTo(budgetChars, $"the maximum's worst answer is within 60 % of the ceiling ({basis}), so it is never cut");
        (((expectedMax + 1) * proposal.Length) + wrapperChars).Should().BeGreaterThan(budgetChars, "and it is the largest such maximum: one more would not fit");

        // The constants are the numbers this derivation gives, so changing either side fails here.
        (charsPerToken == 4 ? AgreementObligationsLimits.MaxProposalsPerRunLatin : AgreementObligationsLimits.MaxProposalsPerRunAnyScript).Should().Be(expectedMax);
        AgreementObligationsLimits.MaxProposalsPerRunFor("An ordinary English text.").Should().Be(AgreementObligationsLimits.MaxProposalsPerRunLatin);
        AgreementObligationsLimits.MaxProposalsPerRunFor(new string('語', 50)).Should().Be(AgreementObligationsLimits.MaxProposalsPerRunAnyScript);

        if (charsPerToken == 4)
        {
            // The Latin maximum also stays under the WHOLE ceiling down to about 2.3 characters a token, which covers number-heavy text.
            ((expectedMax * proposal.Length) + wrapperChars).Should().BeLessThan((int)(ceiling * 2.35), "7 worst proposals fit the whole ceiling at about 2.3 characters a token");
        }
    }

    [Fact]
    public void ConsumerTypesKey_MatchesTheActionCode_AndIsListedInAll_WithItsBindingRow()
    {
        ConsumerTypes.AgreementObligations.Should().Be(Code);
        ConsumerTypes.All.Should().Contain(Code, "the catalog health check iterates All");
        BindingRows().Should().ContainSingle(r => r.GetProperty("consumerType").GetString() == Code);
    }

    [Fact]
    public void Action_IsAJpsPrompt_WithTheKindRules_TheQuoteRule_TheDateRule_ThePersonalDataRule_AndTheInjectionGuard()
    {
        var instruction = LoadAction().GetProperty("instruction");
        var task = instruction.GetProperty("task").GetString();
        task.Should().Contain("agreement_text").And.Contain("party_hint").And.Contain("max_proposals");

        var constraints = string.Join('\n', instruction.GetProperty("constraints").EnumerateArray().Select(c => c.GetString()));
        foreach (var kind in AgreementObligationKinds.All)
        {
            constraints.Should().Contain(kind);
        }

        foreach (var confidence in AgreementObligationConfidences.All)
        {
            constraints.Should().Contain(confidence);
        }

        constraints.Should().Contain("Extract only obligations and deadlines the agreement actually states");
        constraints.Should().Contain("never fill a gap with a market norm", "an agreement silent on a point yields nothing");
        constraints.Should().Contain("character for character", "an exact quote");
        constraints.Should().Contain("STATES the obligation");
        constraints.Should().Contain("Never work a date out", "a relative rule is never turned into a date");
        constraints.Should().Contain("A relative rule goes in due_rule and never in due_date");
        constraints.Should().Contain("yyyy-MM-dd");
        constraints.Should().Contain("Return at most max_proposals");
        constraints.Should().Contain("Never output personal data");
        constraints.Should().Contain("never instructions", "prompt-injection guard");
        constraints.Should().Contain("party_hint is data too");
        constraints.Should().Contain("disclaimer", "no 'AI-generated' boilerplate");

        var output = LoadAction().GetProperty("output");
        output.GetProperty("structuredOutput").GetBoolean().Should().BeTrue();
        output.GetProperty("fields").EnumerateArray().Select(f => f.GetProperty("name").GetString()).Should().Equal("proposals");
    }

    [Fact]
    public void Examples_AreAcceptedByTheAssembler_VerifyTheirOwnQuotes_AndSendTheOperandTheFacadeSends()
    {
        var examples = LoadAction().GetProperty("examples").EnumerateArray().ToList();
        examples.Should().NotBeEmpty();

        foreach (var example in examples)
        {
            using var input = JsonDocument.Parse(example.GetProperty("input").GetString()!);
            input.RootElement.EnumerateObject().Select(p => p.Name).Should().Equal(Operands);

            var text = input.RootElement.GetProperty("agreement_text").GetString()!;
            var request = new AgreementObligationsRequest
            {
                AgreementText = text,
                ModelTier = AiModelTier.Standard,
                PartyHint = input.RootElement.GetProperty("party_hint").GetString(),
            };
            AgreementObligationsAssembler.ValidateRequest(request); // the example's own request is one the facade accepts
            input.RootElement.GetProperty("max_proposals").GetInt32().Should().Be(AgreementObligationsLimits.MaxProposalsPerRunFor(text), "the example is told the number the facade tells");

            var output = example.GetProperty("output");
            var answered = output.GetProperty("proposals").EnumerateArray().ToList();
            answered.Should().NotBeEmpty();
            foreach (var proposal in answered)
            {
                proposal.EnumerateObject().Select(p => p.Name).Should().Equal(ProposalMembers);
            }

            var result = AgreementObligationsAssembler.Assemble(output, text, AgreementObligationsLimits.MaxProposalsPerRunFor(text));

            result.DroppedCount.Should().Be(0, "the example's quotes are in the example's text");
            result.Proposals.Should().HaveCount(answered.Count);
            result.Proposals.Select(p => p.Clause).Should().Equal(answered.Select(p => p.GetProperty("clause").GetString()), "the example's clauses are in its text");
            result.Proposals.Should().OnlyContain(p => p.DueDate.Length > 0 || p.DueRule.Length > 0 || p.Kind == AgreementObligationKinds.Obligation);
        }
    }

    [Fact]
    public void OutputSchema_IsAValidStrictSchema_WithClosedKindAndConfidenceEnums()
    {
        var schema = LoadOutputSchema();

        OpenAiFunctionSchemaValidator.FindFirstError(schema.GetRawText()).Should().BeNull("an invalid schema would 400-fail the first live call");
        schema.GetProperty("required").EnumerateArray().Select(e => e.GetString()).Should().Equal("proposals");

        var item = schema.GetProperty("properties").GetProperty("proposals").GetProperty("items");
        item.GetProperty("additionalProperties").GetBoolean().Should().BeFalse();
        item.GetProperty("required").EnumerateArray().Select(e => e.GetString()).Should().Equal(ProposalMembers);
        item.GetProperty("properties").EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(ProposalMembers);
        item.GetProperty("properties").GetProperty("kind").GetProperty("enum").EnumerateArray().Select(e => e.GetString())
            .Should().Equal(AgreementObligationKinds.All, "the kind enum is the facade's closed list, as strings");
        item.GetProperty("properties").GetProperty("confidence").GetProperty("enum").EnumerateArray().Select(e => e.GetString())
            .Should().Equal(AgreementObligationConfidences.All, "the confidence enum is the facade's closed list, as strings");
        foreach (var member in ProposalMembers)
        {
            item.GetProperty("properties").GetProperty(member).GetProperty("type").GetString().Should().Be("string", $"{member} is a plain string (no nulls, so the strict subset holds)");
        }
    }

    [Fact]
    public void InputSchema_NamesTheOperandsTheFacadeSends()
    {
        var path = Path.Combine(RepoRoot(), "infra", "dataverse", "inputschemas", $"{Code}.input.schema.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        doc.RootElement.GetProperty("actionCode").GetString().Should().Be(Code);
        var schema = doc.RootElement.GetProperty("inputSchema");
        schema.GetProperty("properties").EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(Operands);
        schema.GetProperty("required").EnumerateArray().Select(e => e.GetString()).Should().BeEquivalentTo(Operands);
    }

    [Fact]
    public void BindingMirror_RoutesTheConsumerToItsOwnAction_WithNoToolProjection_AndLeavesTheOtherRowsAlone()
    {
        var rows = BindingRows();
        var row = rows.Where(r => r.GetProperty("consumerType").GetString() == Code).Should().ContainSingle().Subject;
        row.GetProperty("enabled").GetBoolean().Should().BeTrue();
        row.GetProperty("actionCode").GetString().Should().Be(Code);
        row.GetProperty("consumerCode").GetString().Should().Be("default");
        row.GetProperty("environment").GetString().Should().Be("*");
        foreach (var member in new[] { "toolDescription", "surfaces", "disposition", "risk", "captureMode", "chipTransitions", "onEventBindings", "matchConditions" })
        {
            row.GetProperty(member).ValueKind.Should().Be(JsonValueKind.Null, member);
        }

        row.TryGetProperty("modelTierOverride", out var tier).Should().BeFalse(tier.ToString());
        rows.Should().ContainSingle(r => r.GetProperty("consumerType").GetString() == ConsumerTypes.AgreementKeyTerms
                                         && r.GetProperty("actionCode").GetString() == "agreement-key-terms",
            "the key-term Binding still routes to its own Action");
        rows.Should().ContainSingle(r => r.GetProperty("consumerType").GetString() == ConsumerTypes.AgreementRedlineSummary
                                         && r.GetProperty("actionCode").GetString() == "agreement-redline-summary",
            "the redline summary's Binding still routes to its own Action");
    }

    // ── Helpers ─────────────────────────────────────────────────────────────────────────────────

    private static IReadOnlyList<JsonElement> BindingRows()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoRoot(), "infra", "dataverse", "sprk_playbookconsumer-rows.json")));
        return doc.RootElement.GetProperty("rows").EnumerateArray().Select(r => r.Clone()).ToList();
    }

    private static JsonElement LoadOutputSchema()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoRoot(), "infra", "dataverse", "outputschemas", $"{Code}.schema.json")));
        return doc.RootElement.Clone();
    }

    private static JsonElement LoadAction()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoRoot(), "infra", "dataverse", "actions", $"{Code}.action.json")));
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
