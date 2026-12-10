using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Classification;
using Sprk.Bff.Api.Services.Ai.LinearConsumers;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Tests.Seam.Finance;
using Xunit;

namespace Sprk.Bff.Api.Tests.Seam.Intake;

/// <summary>
/// specialist-legal-agents-contracts-r2 task 022 (FR-19, FR-03): <see cref="IAgreementAi.ExtractKeyTermsAsync"/>, Action <c>agreement-key-terms</c>.
/// Same seam as <see cref="AgreementAiRedlineSummarySeamTests"/>: the PRODUCTION facade, <see cref="ActionResolver"/>, <see cref="ActionRunner"/> and
/// <see cref="PromptSchemaRenderer"/> with the REAL authored Action mirror; only the Binding table, the Action row's storage, the registry read and the model are
/// doubled. The agreement text is synthetic; no real agreement is read.
/// </summary>
public sealed class AgreementAiKeyTermsSeamTests
{
    private static readonly Guid ActionId = Guid.Parse("a0000000-0000-4000-8000-000000000122");
    private static readonly DateTimeOffset ReviewedAt = new(2026, 12, 10, 9, 30, 0, TimeSpan.Zero);

    private const string AgreementText =
        "SERVICES AGREEMENT\n1. Term. This Agreement starts on 1 March 2026 and continues for three (3) years.\n" +
        "9.2 Liability. Each party's total liability under this Agreement is limited to the fees paid in the twelve (12) months before the claim.\n" +
        "14. Notices. Notices must be given in writing.";

    private const string DateQuote = "This Agreement starts on 1 March 2026";

    private const string CapQuote = "Each party's total liability under this Agreement is limited to the fees paid in the twelve (12) months before the claim";

    private sealed class Rig
    {
        public readonly Mock<IConsumerRoutingService> Routing = new();
        public readonly Mock<IScopeResolverService> Catalog = new();
        public readonly Mock<IOpenAiClient> Model = new();
        public readonly List<string> Prompts = [];
        public readonly List<string?> Deployments = [];
        public readonly List<string> Schemas = [];
        public readonly ListLogger<AgreementAi> Logs = new();
        public AgreementAi Ai { get; }

        public Rig(Func<string, string> reply)
        {
            Routing.Setup(r => r.ResolveActionAsync(ConsumerTypes.AgreementKeyTerms, It.IsAny<string?>(), It.IsAny<IRoutingContext?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(ActionId);
            Catalog.Setup(s => s.GetActionAsync(ActionId, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new AnalysisAction
                {
                    Id = ActionId,
                    Name = "Agreement Key Terms",
                    SystemPrompt = AuthoredActionMirror.SystemPrompt("agreement-key-terms"),
                    OutputSchemaJson = AuthoredActionMirror.OutputSchema("agreement-key-terms"),
                    Temperature = 0.1m,
                    ModelTier = AiModelTier.Reasoning, // the row's documentary tier; a key-term run must never use it (FR-03)
                });
            Model.Setup(o => o.GetStructuredCompletionRawAsync(
                    It.IsAny<string>(), It.IsAny<BinaryData>(), It.IsAny<string>(), It.IsAny<string?>(),
                    It.IsAny<int?>(), It.IsAny<float?>(), It.IsAny<CancellationToken>()))
                .Returns((string prompt, BinaryData schema, string _, string? deployment, int? _, float? _, CancellationToken _) =>
                {
                    Prompts.Add(prompt);
                    Schemas.Add(schema.ToString());
                    Deployments.Add(deployment);
                    return Task.FromResult(reply(prompt));
                });

            var resolver = new ActionResolver(Routing.Object, Catalog.Object, NullLogger<ActionResolver>.Instance);
            var options = Microsoft.Extensions.Options.Options.Create(new Sprk.Bff.Api.Configuration.DocumentIntelligenceOptions
            {
                FastModel = "dep-fast",
                StandardModel = "dep-standard",
                ReasoningModel = "dep-reasoning",
            });
            var runner = new ActionRunner(Model.Object, new PromptSchemaRenderer(NullLogger<PromptSchemaRenderer>.Instance), NullLogger<ActionRunner>.Instance, options);
            Ai = new AgreementAi(
                resolver, runner, Mock.Of<IAgreementTypeRegistryReader>(), new AgreementTypeRegistryPromptAssembler(),
                new FakeTimeProvider(ReviewedAt), Logs);
        }
    }

    // ── 1. The answer: cells, states, quotes, ratings ─────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ExtractKeyTerms_ReturnsOneCellPerColumn_InOrder_WithStatesQuotesAndRatings_AllVerified()
    {
        var request = RequestFor();
        var rig = new Rig(_ => Answer(GoodCells(request)));

        var result = await rig.Ai.ExtractKeyTermsAsync(request);

        result.ActionVersion.Should().Be(AgreementKeyTermsAction.Version);
        result.Cells.Select(c => c.ColumnId).Should().Equal("effective-date", "liability-cap", "audit-right");
        result.Cells[0].Should().Be(new AgreementKeyTermCell("effective-date", "found", "2026-03-01", DateQuote, "1", null, "", AgreementKeyTermQuoteChecks.Verified));
        result.Cells[1].Should().Be(new AgreementKeyTermCell("liability-cap", "found", "Fees paid in the 12 months before the claim; mutual", CapQuote, "9.2", "GREEN", "", AgreementKeyTermQuoteChecks.Verified));
        result.Cells[2].State.Should().Be("not-stated");
    }

    [Fact]
    public async Task ExtractKeyTerms_SendsTheTextAndTheColumns_ThroughTheSiblingAction_WithoutTheCategory()
    {
        var request = RequestFor();
        var rig = new Rig(_ => Answer(GoodCells(request)));

        await rig.Ai.ExtractKeyTermsAsync(request);

        rig.Routing.Verify(r => r.ResolveActionAsync(ConsumerTypes.AgreementKeyTerms, It.IsAny<string?>(), It.IsAny<IRoutingContext?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Once);
        rig.Prompts.Should().ContainSingle();
        rig.Prompts[0].Should().Contain("fill in a table of its key terms", "the Action's authored instruction reaches the model");
        rig.Schemas[0].Should().Contain("\"cells\"", "the Action's output schema reaches the model");
        var input = AuthoredActionMirror.InputSection(rig.Prompts[0]);
        input.EnumerateObject().Select(p => p.Name).Should().Equal("agreement_text", "columns");
        input.GetProperty("agreement_text").GetString().Should().Be(AgreementText);
        var columns = input.GetProperty("columns").EnumerateArray().ToList();
        columns.Select(c => c.GetProperty("id").GetString()).Should().Equal("effective-date", "liability-cap", "audit-right");
        columns[1].EnumerateObject().Select(p => p.Name).Should().Equal("id", "label", "capture", "type", "values", "multiple", "topic", "position_text");
        columns[1].GetProperty("topic").GetString().Should().Be("msa.liability-cap");
        columns[1].GetProperty("position_text").GetString().Should().Be("Liability is capped at twelve months of fees and the cap is mutual.");
        columns[0].GetProperty("topic").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Theory]
    [InlineData(AiModelTier.Fast, "dep-fast")]
    [InlineData(AiModelTier.Standard, "dep-standard")]
    [InlineData(AiModelTier.Reasoning, "dep-reasoning")]
    public async Task ExtractKeyTerms_RunsOnTheCallersModelTier_NeverTheRowsTier(AiModelTier tier, string deployment)
    {
        var request = RequestFor() with { ModelTier = tier };
        var rig = new Rig(_ => Answer(GoodCells(request)));

        await rig.Ai.ExtractKeyTermsAsync(request);

        rig.Deployments.Should().Equal(deployment);
    }

    [Fact]
    public async Task ExtractKeyTerms_WithAnUndefinedModelTier_Refuses_BeforeAnyActionIsResolved()
    {
        var rig = new Rig(_ => "{}");

        var act = () => rig.Ai.ExtractKeyTermsAsync(RequestFor() with { ModelTier = default });

        await act.Should().ThrowAsync<ArgumentException>();
        NothingRan(rig);
    }

    // ── 2. A cell that is not stated is a finding, never blank or dropped ────────────────────────────────────────────────

    [Fact]
    public async Task ExtractKeyTerms_ANotStatedCell_IsReturnedAsNotStated_WithNoQuote_Unchecked_NeverBlankOrDropped()
    {
        var request = RequestFor();
        var rig = new Rig(_ => Answer(GoodCells(request)));

        var result = await rig.Ai.ExtractKeyTermsAsync(request);

        var cell = result.Cells.Should().ContainSingle(c => c.ColumnId == "audit-right").Subject;
        cell.State.Should().Be(AgreementKeyTermStates.NotStated);
        cell.Quote.Should().BeEmpty();
        cell.QuoteCheck.Should().Be(AgreementKeyTermQuoteChecks.Unchecked);
        result.Cells.Should().HaveCount(request.Columns.Count);
    }

    [Fact]
    public async Task ExtractKeyTerms_ANotStatedTopicCell_KeepsItsRating_AsAMissingTopicRating()
    {
        var request = RequestFor();
        var cells = GoodCells(request);
        cells[1] = Cell("liability-cap", "not-stated", rating: "RED", note: "No liability cap is stated.");
        var rig = new Rig(_ => Answer(cells));

        var result = await rig.Ai.ExtractKeyTermsAsync(request);

        result.Cells[1].Should().Be(new AgreementKeyTermCell("liability-cap", "not-stated", "", "", "", "RED", "No liability cap is stated.", AgreementKeyTermQuoteChecks.Unchecked));
    }

    // ── 3. Personal-data columns are refused before any model call ──────────────────────────────────────────────────────

    [Theory]
    [InlineData(AgreementKeyTermCategories.IdentityNumber)]
    [InlineData(AgreementKeyTermCategories.BankDetails)]
    [InlineData(AgreementKeyTermCategories.HomeAddress)]
    [InlineData(AgreementKeyTermCategories.DateOfBirth)]
    [InlineData(AgreementKeyTermCategories.Pay)]
    [InlineData(AgreementKeyTermCategories.Health)]
    public async Task ExtractKeyTerms_APersonalDataColumn_IsRefusedBeforeAnyModelCall_NamingTheColumnId(string category)
    {
        var rig = new Rig(_ => "{}");
        var request = RequestFor();
        var columns = request.Columns.ToList();
        columns[2] = columns[2] with { Id = "personal-column", Label = "A neutral label", Category = category };

        var act = () => rig.Ai.ExtractKeyTermsAsync(request with { Columns = columns });

        var thrown = (await act.Should().ThrowAsync<ArgumentException>()).Which;
        thrown.Message.Should().Contain("personal-column");
        thrown.Message.Should().NotContain("A neutral label", "the refusal names the id, never the label");
        NothingRan(rig);
        rig.Model.Invocations.Should().BeEmpty("the model records zero calls");
    }

    [Fact]
    public async Task ExtractKeyTerms_EveryPersonalDataColumn_IsNamed_InOneRefusal()
    {
        var rig = new Rig(_ => "{}");
        var request = RequestFor();
        var columns = request.Columns.ToList();
        columns[0] = columns[0] with { Category = AgreementKeyTermCategories.Pay };
        columns[2] = columns[2] with { Category = AgreementKeyTermCategories.Health };

        var act = () => rig.Ai.ExtractKeyTermsAsync(request with { Columns = columns });

        var thrown = (await act.Should().ThrowAsync<ArgumentException>()).Which;
        thrown.Message.Should().Contain("effective-date").And.Contain("audit-right").And.NotContain("liability-cap");
        NothingRan(rig);
    }

    [Theory]
    [InlineData("Home address", "A party's home address as written in the notices clause.")]
    [InlineData("Date of birth", "Birth date of the contracting individual.")]
    [InlineData("Salary", "The salary stated for the engagement.")]
    public async Task ExtractKeyTerms_AContractTermColumn_WithAPersonalLookingLabel_IsNotRefused_NothingIsInferredFromText_MustNotFire(string label, string capture)
    {
        var request = RequestFor();
        var columns = request.Columns.ToList();
        columns[2] = columns[2] with { Label = label, Capture = capture, Category = AgreementKeyTermCategories.ContractTerm };
        var withLabel = request with { Columns = columns };
        var rig = new Rig(_ => Answer(GoodCells(withLabel)));

        var result = await rig.Ai.ExtractKeyTermsAsync(withLabel);

        result.Cells.Should().HaveCount(3);
        rig.Prompts.Should().ContainSingle("the column went to the model");
    }

    [Theory]
    [InlineData("")]
    [InlineData("personal")]
    [InlineData("Contract-Term")]
    [InlineData(null)]
    public async Task ExtractKeyTerms_AnUnknownCategory_IsRefused_BeforeAnyModelCall(string? category)
    {
        var rig = new Rig(_ => "{}");
        var request = RequestFor();
        var columns = request.Columns.ToList();
        columns[0] = columns[0] with { Category = category! };

        var act = () => rig.Ai.ExtractKeyTermsAsync(request with { Columns = columns });

        await act.Should().ThrowAsync<ArgumentException>();
        NothingRan(rig);
    }

    [Fact]
    public void Categories_AreExactlyContractTermAndTheSixPersonalDataOnes()
    {
        AgreementKeyTermCategories.All.Should().Equal("contract-term", "identity-number", "bank-details", "home-address", "date-of-birth", "pay", "health");
        AgreementKeyTermCategories.PersonalData.Should().HaveCount(6).And.NotContain(AgreementKeyTermCategories.ContractTerm);
        AgreementKeyTermCategories.IsPersonalData(AgreementKeyTermCategories.ContractTerm).Should().BeFalse();
        AgreementKeyTermCategories.IsPersonalData("bank-details").Should().BeTrue();
        AgreementKeyTermCategories.IsKnown("bank-details").Should().BeTrue();
        AgreementKeyTermCategories.IsKnown("bank_details").Should().BeFalse();
        AgreementKeyTermCategories.IsKnown(null).Should().BeFalse();
    }

    // ── Other request refusals: before any Action is resolved ───────────────────────────────────────────────────────────

    [Theory]
    [InlineData("empty-columns")]
    [InlineData("blank-text")]
    [InlineData("bad-id")]
    [InlineData("long-id")]
    [InlineData("duplicate-id")]
    [InlineData("duplicate-label")]
    [InlineData("duplicate-label-other-case")]
    [InlineData("blank-label")]
    [InlineData("blank-capture")]
    [InlineData("unknown-type")]
    [InlineData("choice-without-values")]
    [InlineData("choice-one-value")]
    [InlineData("choice-duplicate-values")]
    [InlineData("choice-too-many-values")]
    [InlineData("values-on-text")]
    [InlineData("multiple-on-text")]
    [InlineData("bad-topic")]
    [InlineData("duplicate-topic")]
    [InlineData("position-without-topic")]
    [InlineData("blank-position")]
    public async Task ExtractKeyTerms_WithAMalformedRequest_IsACallerBug_AndNothingRuns(string fault)
    {
        var rig = new Rig(_ => "{}");
        var request = RequestFor();
        var columns = request.Columns.ToList();
        switch (fault)
        {
            case "empty-columns":
                columns.Clear();
                break;
            case "blank-text":
                request = request with { AgreementText = "  " };
                break;
            case "bad-id":
                columns[0] = columns[0] with { Id = "Effective_Date" };
                break;
            case "long-id":
                columns[0] = columns[0] with { Id = new string('a', AgreementKeyTermsLimits.MaxLabelChars + 1) };
                break;
            case "duplicate-id":
                columns[2] = columns[2] with { Id = columns[0].Id };
                break;
            case "duplicate-label":
                columns[2] = columns[2] with { Label = columns[0].Label };
                break;
            case "duplicate-label-other-case":
                columns[2] = columns[2] with { Label = columns[0].Label.ToUpperInvariant() };
                break;
            case "blank-label":
                columns[0] = columns[0] with { Label = " " };
                break;
            case "blank-capture":
                columns[0] = columns[0] with { Capture = "" };
                break;
            case "unknown-type":
                columns[0] = columns[0] with { Type = "number" };
                break;
            case "choice-without-values":
                columns[0] = columns[0] with { Type = "choice", Values = null };
                break;
            case "choice-one-value":
                columns[0] = columns[0] with { Type = "choice", Values = ["a"] };
                break;
            case "choice-duplicate-values":
                columns[0] = columns[0] with { Type = "choice", Values = ["a", "a"] };
                break;
            case "choice-too-many-values":
                columns[0] = columns[0] with { Type = "choice", Values = Enumerable.Range(1, AgreementKeyTermsLimits.MaxChoiceValues + 1).Select(i => "v" + i).ToList() };
                break;
            case "values-on-text":
                columns[0] = columns[0] with { Type = "text", Values = ["a", "b"] };
                break;
            case "multiple-on-text":
                columns[0] = columns[0] with { Type = "text", Multiple = true };
                break;
            case "bad-topic":
                columns[1] = columns[1] with { Topic = "Liability Cap" };
                break;
            case "duplicate-topic":
                columns[2] = columns[2] with { Topic = columns[1].Topic };
                break;
            case "position-without-topic":
                columns[0] = columns[0] with { PositionText = "Some position." };
                break;
            default:
                columns[1] = columns[1] with { PositionText = "  " };
                break;
        }

        var act = () => rig.Ai.ExtractKeyTermsAsync(request with { Columns = columns });

        await act.Should().ThrowAsync<ArgumentException>();
        NothingRan(rig);
    }

    [Fact]
    public async Task ExtractKeyTerms_AWellFormedChoiceColumn_IsSentWithItsValues()
    {
        var request = RequestFor();
        var columns = request.Columns.ToList();
        columns[2] = columns[2] with { Id = "governing-law", Label = "Governing law", Type = "choice", Values = ["England and Wales", "New York"], Multiple = true };
        var withChoice = request with { Columns = columns };
        var rig = new Rig(_ => Answer(GoodCells(withChoice)));

        await rig.Ai.ExtractKeyTermsAsync(withChoice);

        var sent = AuthoredActionMirror.InputSection(rig.Prompts[0]).GetProperty("columns").EnumerateArray().ToList()[2];
        sent.GetProperty("values").EnumerateArray().Select(v => v.GetString()).Should().Equal("England and Wales", "New York");
        sent.GetProperty("multiple").GetBoolean().Should().BeTrue();
    }

    // ── 7. Limits: over is refused before the model, at the limit is accepted ───────────────────────────────────────────

    [Theory]
    [InlineData("text")]
    [InlineData("columns")]
    [InlineData("position")]
    [InlineData("capture")]
    [InlineData("label")]
    public async Task ExtractKeyTerms_OverALimit_IsRefusedBeforeTheModel_NeverTruncated(string limit)
    {
        var rig = new Rig(_ => "{}");

        var act = () => rig.Ai.ExtractKeyTermsAsync(OverOrAt(limit, over: true));

        await act.Should().ThrowAsync<ArgumentException>();
        NothingRan(rig);
    }

    [Theory]
    [InlineData("text")]
    [InlineData("columns")]
    [InlineData("position")]
    [InlineData("capture")]
    [InlineData("label")]
    public async Task ExtractKeyTerms_ExactlyAtALimit_IsAccepted_MustNotFire(string limit)
    {
        var request = OverOrAt(limit, over: false);
        var rig = new Rig(_ => Answer(GoodCells(request)));

        var result = await rig.Ai.ExtractKeyTermsAsync(request);

        result.Cells.Should().HaveCount(request.Columns.Count);
        rig.Prompts.Should().ContainSingle();
        if (limit == "text")
        {
            AuthoredActionMirror.InputSection(rig.Prompts[0]).GetProperty("agreement_text").GetString()!.Length.Should().Be(AgreementKeyTermsLimits.MaxAgreementTextChars, "the whole text is sent, not cut");
        }
    }

    [Fact]
    public void TheLimits_AreTheAgreedNumbers()
    {
        AgreementKeyTermsLimits.MaxColumnsPerRunLatin.Should().Be(10);
        AgreementKeyTermsLimits.MaxColumnsPerRunAnyScript.Should().Be(2);
        AgreementKeyTermsLimits.MaxTotalInputChars.Should().Be(360_000);
        (AgreementKeyTermsLimits.MaxValueChars, AgreementKeyTermsLimits.MaxQuoteChars, AgreementKeyTermsLimits.MaxNoteChars, AgreementKeyTermsLimits.MaxClauseChars).Should().Be((200, 300, 160, 40));
        AgreementKeyTermsLimits.MaxPositionTextChars.Should().Be(4_000);
        AgreementKeyTermsLimits.MaxCaptureChars.Should().Be(600);
        AgreementKeyTermsLimits.MaxLabelChars.Should().Be(80);
        AgreementKeyTermsLimits.MaxAgreementTextChars.Should().Be(300_000);
    }

    // ── 4. A found cell whose quote is not in the text becomes needs-review ─────────────────────────────────────────────

    [Theory]
    [InlineData("found")]
    [InlineData("unclear")]
    public async Task ExtractKeyTerms_ACellWhoseQuoteIsNotInTheText_BecomesNeedsReview_ValueCleared_WithANote_NeverDropped(string state)
    {
        var request = RequestFor();
        var cells = GoodCells(request);
        cells[1] = Cell("liability-cap", state, "Fees paid in the 24 months before the claim", "Each party's total liability is limited to the fees paid in the twenty-four (24) months", "9.2", "GREEN");
        var rig = new Rig(_ => Answer(cells));

        var result = await rig.Ai.ExtractKeyTermsAsync(request);

        result.Cells.Should().HaveCount(3);
        var cell = result.Cells[1];
        cell.State.Should().Be(AgreementKeyTermStates.NeedsReview);
        cell.Value.Should().BeEmpty();
        cell.QuoteCheck.Should().Be(AgreementKeyTermQuoteChecks.NotFound);
        cell.Note.Should().Contain("Quote not found in the agreement text");
        cell.Clause.Should().BeEmpty("the quote did not verify, so the clause is not kept");
        cell.Rating.Should().Be("N/A", "the rating rested on a value the text does not support");
        cell.Quote.Should().NotBeEmpty("the quote is kept so a reviewer can see what the model claimed");
        result.Cells[0].State.Should().Be(AgreementKeyTermStates.Found, "the other cells are untouched");
    }

    [Fact]
    public async Task ExtractKeyTerms_AFoundCellWithNoQuote_BecomesNeedsReview()
    {
        var request = RequestFor();
        var cells = GoodCells(request);
        cells[0] = Cell("effective-date", "found", "2026-03-01", "", "1");
        var rig = new Rig(_ => Answer(cells));

        var result = await rig.Ai.ExtractKeyTermsAsync(request);

        result.Cells[0].State.Should().Be(AgreementKeyTermStates.NeedsReview);
        result.Cells[0].Value.Should().BeEmpty();
        result.Cells[0].QuoteCheck.Should().Be(AgreementKeyTermQuoteChecks.Unchecked);
        result.Cells[0].Rating.Should().BeNull("a column with no topic has no rating, converted or not");
    }

    [Fact]
    public async Task ExtractKeyTerms_AQuoteWithSmartQuotesAndOtherWhitespace_Verifies_ByTheSharedQuoteRule()
    {
        var request = RequestFor();
        var cells = GoodCells(request);
        cells[1] = Cell("liability-cap", "found", "12 months of fees", "Each party’s  total liability under this Agreement is limited\nto the fees paid ... before the claim", "9.2", "GREEN");
        var rig = new Rig(_ => Answer(cells));

        var result = await rig.Ai.ExtractKeyTermsAsync(request);

        result.Cells[1].State.Should().Be(AgreementKeyTermStates.Found);
        result.Cells[1].QuoteCheck.Should().Be(AgreementKeyTermQuoteChecks.Verified);
    }

    [Fact]
    public async Task ExtractKeyTerms_TheNoteOfAConvertedCell_StaysWithinItsBound_AndKeepsTheFacadesSentence()
    {
        var request = RequestFor();
        var cells = GoodCells(request);
        cells[1] = Cell("liability-cap", "found", "x", "a quote that is not in the agreement", "", "RED", new string('n', AgreementKeyTermsLimits.MaxNoteChars));
        var rig = new Rig(_ => Answer(cells));

        var result = await rig.Ai.ExtractKeyTermsAsync(request);

        result.Cells[1].Note.Length.Should().BeLessThanOrEqualTo(AgreementKeyTermsLimits.MaxNoteChars);
        result.Cells[1].Note.Should().EndWith("Quote not found in the agreement text; value cleared.");
    }

    // ── Choice values: the value is built from the column's own values ───────────────────────────────────────────────────

    private static (AgreementKeyTermsRequest Request, List<Dictionary<string, object?>> Cells) ChoiceCase(bool multiple, string value, string state = "found")
    {
        var request = RequestFor();
        var columns = request.Columns.ToList();
        columns[2] = columns[2] with { Id = "governing-law", Label = "Governing law", Type = "choice", Values = ["a", "b", "c"], Multiple = multiple };
        var withChoice = request with { Columns = columns };
        var cells = GoodCells(withChoice);
        cells[2] = Cell("governing-law", state, value, "Notices must be given in writing", "14");
        return (withChoice, cells);
    }

    [Theory]
    [InlineData(false, "b", "found")]
    [InlineData(false, "b; only when x", "found")]
    [InlineData(false, "c", "unclear")]
    [InlineData(true, "a + b; only when x", "found")]
    [InlineData(true, "c + a", "found")]
    [InlineData(true, "a", "found")]
    public async Task ExtractKeyTerms_AChoiceValueBuiltFromTheColumnsValues_IsKept_MustNotFire(bool multiple, string value, string state)
    {
        var (request, cells) = ChoiceCase(multiple, value, state);
        var rig = new Rig(_ => Answer(cells));

        var result = await rig.Ai.ExtractKeyTermsAsync(request);

        result.Cells[2].State.Should().Be(state);
        result.Cells[2].Value.Should().Be(value);
    }

    [Theory]
    [InlineData(false, "z", "an invalid value")]
    [InlineData(false, "B", "the match is exact, not case-insensitive")]
    [InlineData(false, "a + b", "two parts on a non-multiple column")]
    [InlineData(false, "", "no value at all on a found cell is refused earlier, so use a qualifier only")]
    [InlineData(true, "a + a", "a repeated part")]
    [InlineData(true, "a + z", "one part outside the values")]
    [InlineData(true, "a + b + a; only when x", "a repeated part with a qualifier")]
    public async Task ExtractKeyTerms_AChoiceValueThatFitsNoneOfTheValues_BecomesNeedsReview_NeverThrowsNeverDropped(bool multiple, string value, string why)
    {
        if (value.Length == 0)
        {
            value = "; only when x";
        }

        var (request, cells) = ChoiceCase(multiple, value);
        var rig = new Rig(_ => Answer(cells));

        var result = await rig.Ai.ExtractKeyTermsAsync(request);

        result.Cells.Should().HaveCount(3, why);
        var cell = result.Cells[2];
        cell.State.Should().Be(AgreementKeyTermStates.NeedsReview, why);
        cell.Value.Should().BeEmpty();
        cell.Note.Should().Contain("fits none of the column's values");
        cell.QuoteCheck.Should().Be(AgreementKeyTermQuoteChecks.Verified, "the quote itself was sound");
    }

    [Fact]
    public async Task ExtractKeyTerms_AChoiceValueThatFitsNone_OnATopicColumn_GetsRatingNotApplicable()
    {
        var request = RequestFor();
        var columns = request.Columns.ToList();
        columns[1] = columns[1] with { Type = "choice", Values = ["a", "b"] };
        var withChoice = request with { Columns = columns };
        var cells = GoodCells(withChoice);
        cells[1]["value"] = "z";
        var rig = new Rig(_ => Answer(cells));

        var result = await rig.Ai.ExtractKeyTermsAsync(withChoice);

        result.Cells[1].State.Should().Be(AgreementKeyTermStates.NeedsReview);
        result.Cells[1].Rating.Should().Be("N/A");
    }
    // ── The per-run column bound follows the script of the text ───────────────────────────────────────────────────────────

    private static string CjkText(int letters) => new string((char)0x8A9E, letters);

    /// <summary>Exactly 100 letters of which <paramref name="beyondLatin"/> are CJK, with punctuation, digits and spaces mixed in (they are not letters and are not counted).</summary>
    private static string HundredLetters(int beyondLatin) => "1. " + new string('a', 100 - beyondLatin) + " , 2026 " + CjkText(beyondLatin) + ".";

    private static AgreementKeyTermsRequest GenericRequest(string text, int columns) => RequestFor() with
    {
        AgreementText = text,
        Columns = Enumerable.Range(1, columns)
            .Select(i => new AgreementKeyTermColumn { Id = "col-" + i, Label = "Column " + i, Capture = "Anything.", Type = "text", Category = AgreementKeyTermCategories.ContractTerm })
            .ToList(),
    };

    private static string GenericAnswer(AgreementKeyTermsRequest request) => Answer(request.Columns.Select(c => Cell(c.Id, "not-stated")));

    [Theory]
    [InlineData("", 10)]
    [InlineData("12345 2026-03-01 $1,000,000 (3) 4.5%", 10)]
    [InlineData("An ordinary English agreement with Fran\u00e7ais \u00e9t\u00e9 and Stra\u00dfe, \u0141\u00f3d\u017a and \u01ce\u01d0 (all within Latin Extended-B).", 10)]
    [InlineData("\u8A9E\u8A9E\u8A9E\u8A9E\u8A9E\u8A9E", 2)]
    [InlineData("\u0627\u0644\u0639\u0642\u062F \u0627\u0644\u0639\u0642\u062F", 2)]
    [InlineData("\u0414\u043E\u0433\u043E\u0432\u043E\u0440 \u043F\u043E\u0441\u0442\u0430\u0432\u043A\u0438", 2)]
    [InlineData("\U00020000\U00020001\U00020002", 2)]
    public void MaxColumnsPerRunFor_ClassifiesTheTextByItsLetters(string text, int expected)
    {
        AgreementKeyTermsLimits.MaxColumnsPerRunFor(text).Should().Be(expected);
    }

    [Fact]
    public void MaxColumnsPerRunFor_AtExactlyFivePercentBeyondLatinExtendedB_IsLatin_AndOneMoreLetterIsNot()
    {
        AgreementKeyTermsLimits.MaxColumnsPerRunFor(HundredLetters(5)).Should().Be(AgreementKeyTermsLimits.MaxColumnsPerRunLatin, "5 of 100 letters is 5 %, not more than 5 %");
        AgreementKeyTermsLimits.MaxColumnsPerRunFor(HundredLetters(6)).Should().Be(AgreementKeyTermsLimits.MaxColumnsPerRunAnyScript);
        AgreementKeyTermsLimits.MaxColumnsPerRunFor(HundredLetters(0)).Should().Be(AgreementKeyTermsLimits.MaxColumnsPerRunLatin);
        AgreementKeyTermsLimits.MaxColumnsPerRunFor("\u024F\u0250").Should().Be(2, "U+024F is Latin Extended-B and the last Latin letter; U+0250 is past it, and 1 of 2 is over 5 %");
        AgreementKeyTermsLimits.MaxColumnsPerRunFor("\u024F").Should().Be(10);
    }

    [Fact]
    public async Task ExtractKeyTerms_EnglishText_TakesTenColumns_AndRefusesEleven()
    {
        var ten = GenericRequest(AgreementText, 10);
        var rig = new Rig(_ => GenericAnswer(ten));
        (await rig.Ai.ExtractKeyTermsAsync(ten)).Cells.Should().HaveCount(10);

        var refused = new Rig(_ => "{}");
        var act = () => refused.Ai.ExtractKeyTermsAsync(GenericRequest(AgreementText, 11));
        await act.Should().ThrowAsync<ArgumentException>();
        NothingRan(refused);
    }

    [Fact]
    public async Task ExtractKeyTerms_MostlyCjkText_TakesTwoColumns_AndRefusesThree()
    {
        var text = CjkText(300) + " Term 2026";
        var two = GenericRequest(text, 2);
        var rig = new Rig(_ => GenericAnswer(two));
        (await rig.Ai.ExtractKeyTermsAsync(two)).Cells.Should().HaveCount(2);

        var refused = new Rig(_ => "{}");
        var act = () => refused.Ai.ExtractKeyTermsAsync(GenericRequest(text, 3));
        await act.Should().ThrowAsync<ArgumentException>();
        NothingRan(refused);
    }

    [Fact]
    public async Task ExtractKeyTerms_AtTheFivePercentBoundary_TheLatinSideTakesTen_AndTheOtherSideRefusesThree()
    {
        var latin = GenericRequest(HundredLetters(5), 10);
        var rig = new Rig(_ => GenericAnswer(latin));
        (await rig.Ai.ExtractKeyTermsAsync(latin)).Cells.Should().HaveCount(10);

        var other = new Rig(_ => "{}");
        var act = () => other.Ai.ExtractKeyTermsAsync(GenericRequest(HundredLetters(6), 3));
        await act.Should().ThrowAsync<ArgumentException>();
        NothingRan(other);

        var two = GenericRequest(HundredLetters(6), 2);
        var accepted = new Rig(_ => GenericAnswer(two));
        (await accepted.Ai.ExtractKeyTermsAsync(two)).Cells.Should().HaveCount(2);
    }
    // ── F2: a topic column with no position is rated N/A ─────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ExtractKeyTerms_ATopicColumnWithNoPosition_IsRatedNotApplicable_WhateverTheModelReturned_WithANote_MustFire()
    {
        var request = RequestFor();
        var columns = request.Columns.ToList();
        columns[1] = columns[1] with { PositionText = null };
        var noPosition = request with { Columns = columns };
        var cells = GoodCells(noPosition);
        cells[1]["rating"] = "RED";
        var rig = new Rig(_ => Answer(cells));

        var result = await rig.Ai.ExtractKeyTermsAsync(noPosition);

        result.Cells[1].State.Should().Be(AgreementKeyTermStates.Found, "only the rating is replaced");
        result.Cells[1].Rating.Should().Be("N/A");
        result.Cells[1].Note.Should().Be("No position to rate against; rating set to N/A.");
    }

    [Fact]
    public async Task ExtractKeyTerms_ATopicColumnWithNoPosition_WhoseModelRatingIsAlreadyNA_GetsNoNote()
    {
        var request = RequestFor();
        var columns = request.Columns.ToList();
        columns[1] = columns[1] with { PositionText = null };
        var noPosition = request with { Columns = columns };
        var cells = GoodCells(noPosition);
        cells[1]["rating"] = "N/A";
        var rig = new Rig(_ => Answer(cells));

        var result = await rig.Ai.ExtractKeyTermsAsync(noPosition);

        result.Cells[1].Rating.Should().Be("N/A");
        result.Cells[1].Note.Should().BeEmpty();
    }

    [Fact]
    public async Task ExtractKeyTerms_ATopicColumnWithAPosition_KeepsTheModelsRating_MustNotFire()
    {
        var request = RequestFor();
        var cells = GoodCells(request);
        cells[1]["rating"] = "RED";
        var rig = new Rig(_ => Answer(cells));

        var result = await rig.Ai.ExtractKeyTermsAsync(request);

        result.Cells[1].Rating.Should().Be("RED");
        result.Cells[1].Note.Should().BeEmpty();
    }

    // ── K1: a choice value must not contain the cell's own separators ────────────────────────────────────────────────────

    [Theory]
    [InlineData("a; b")]
    [InlineData("a + b")]
    public async Task ExtractKeyTerms_AChoiceValueContainingASeparator_IsAMalformedColumn_AndNothingRuns(string badValue)
    {
        var rig = new Rig(_ => "{}");
        var request = RequestFor();
        var columns = request.Columns.ToList();
        columns[2] = columns[2] with { Type = "choice", Values = [badValue, "c"] };

        var act = () => rig.Ai.ExtractKeyTermsAsync(request with { Columns = columns });

        await act.Should().ThrowAsync<ArgumentException>();
        NothingRan(rig);
    }

    // ── K2: the combined input bound ─────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Maximum-width columns (label, capture, 20 values, position text) and a text sized so the combined input is exactly <see cref="AgreementKeyTermsLimits.MaxTotalInputChars"/> plus <paramref name="extra"/>.</summary>
    private static AgreementKeyTermsRequest WideRequest(int extra)
    {
        var n = AgreementKeyTermsLimits.MaxColumnsPerRunLatin;
        var columns = Enumerable.Range(1, n)
            .Select(i => new AgreementKeyTermColumn
            {
                Id = "col-" + i,
                Label = $"L{i:00}".PadRight(AgreementKeyTermsLimits.MaxLabelChars, 'l'),
                Capture = new string('c', AgreementKeyTermsLimits.MaxCaptureChars),
                Type = "choice",
                Values = Enumerable.Range(1, AgreementKeyTermsLimits.MaxChoiceValues).Select(v => $"v{i:00}-{v:00}".PadRight(AgreementKeyTermsLimits.MaxLabelChars, 'x')).ToList(),
                Topic = "msa.t" + i,
                PositionText = new string('p', AgreementKeyTermsLimits.MaxPositionTextChars),
                Category = AgreementKeyTermCategories.ContractTerm,
            })
            .ToList();
        var columnChars = n * (AgreementKeyTermsLimits.MaxLabelChars + AgreementKeyTermsLimits.MaxCaptureChars + (AgreementKeyTermsLimits.MaxChoiceValues * AgreementKeyTermsLimits.MaxLabelChars) + AgreementKeyTermsLimits.MaxPositionTextChars);
        var textChars = AgreementKeyTermsLimits.MaxTotalInputChars - columnChars + extra;
        textChars.Should().BeLessThanOrEqualTo(AgreementKeyTermsLimits.MaxAgreementTextChars, "the combined bound is reachable within the text bound");
        return RequestFor() with { AgreementText = AgreementText + new string(' ', textChars - AgreementText.Length - 1) + ".", Columns = columns };
    }

    [Fact]
    public async Task ExtractKeyTerms_TextAndColumnsExactlyAtTheCombinedBound_AreAccepted_MustNotFire()
    {
        var request = WideRequest(0);
        var rig = new Rig(_ => Answer(GoodCells(request)));

        var result = await rig.Ai.ExtractKeyTermsAsync(request);

        result.Cells.Should().HaveCount(AgreementKeyTermsLimits.MaxColumnsPerRunLatin);
    }

    [Fact]
    public async Task ExtractKeyTerms_TextAndColumnsOneOverTheCombinedBound_AreRefusedBeforeTheModel()
    {
        var rig = new Rig(_ => "{}");

        var act = () => rig.Ai.ExtractKeyTermsAsync(WideRequest(1));

        (await act.Should().ThrowAsync<ArgumentException>()).Which.Message.Should().Contain("together");
        NothingRan(rig);
    }

    // ── K5: the facade's notes are never cut ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ExtractKeyTerms_AMaximumLengthModelNote_PlusTwoFacadeNotes_KeepsBothFacadeSentencesWhole()
    {
        var (request, cells) = ChoiceCase(multiple: false, value: "z");
        cells[2]["clause"] = "Schedule 7"; // the quote verifies, the value fits none of the values, and the clause label is not in the text: two facade sentences
        cells[2]["note"] = new string('n', AgreementKeyTermsLimits.MaxNoteChars);
        var rig = new Rig(_ => Answer(cells));

        var result = await rig.Ai.ExtractKeyTermsAsync(request);

        var note = result.Cells[2].Note;
        note.Length.Should().BeLessThanOrEqualTo(AgreementKeyTermsLimits.MaxNoteChars);
        note.Should().EndWith("Value fits none of the column's values; value cleared. Clause label not found in the agreement text; cleared.");
        note.Should().StartWith("nnn").And.Contain("…");
        result.Cells[2].State.Should().Be(AgreementKeyTermStates.NeedsReview);
    }

    [Fact]
    public void ComposeNote_NeverCutsAFacadeSentence_AndDropsTheModelNoteBeforeIt()
    {
        var additions = new[] { new string('a', 100), new string('b', 59) };

        var note = AgreementKeyTermsAssembler.ComposeNote(new string('n', 200), additions);

        note.Should().Be(string.Join(' ', additions), "no room is left for the model's note, so it gives way entirely");
        AgreementKeyTermsAssembler.ComposeNote("short", ["Fact."]).Should().Be("short Fact.");
        AgreementKeyTermsAssembler.ComposeNote("short", []).Should().Be("short");
    }

    // ── K6: a yes-no value starts with exactly yes or no ─────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("found", "yes")]
    [InlineData("found", "no")]
    [InlineData("found", "yes; customer may audit once a year")]
    [InlineData("unclear", "no; but see clause 9")]
    public async Task ExtractKeyTerms_AYesNoValueWithAYesOrNoHead_IsKept_MustNotFire(string state, string value)
    {
        var request = RequestFor();
        var cells = GoodCells(request);
        cells[2] = Cell("audit-right", state, value, "Notices must be given in writing", "14");
        var rig = new Rig(_ => Answer(cells));

        var result = await rig.Ai.ExtractKeyTermsAsync(request);

        result.Cells[2].State.Should().Be(state);
        result.Cells[2].Value.Should().Be(value);
    }

    [Theory]
    [InlineData("maybe")]
    [InlineData("Yes")]
    [InlineData("yes + no")]
    [InlineData("true")]
    [InlineData("; yes")]
    public async Task ExtractKeyTerms_AYesNoValueThatIsNotYesOrNo_BecomesNeedsReview_WithTheNote(string value)
    {
        var request = RequestFor();
        var cells = GoodCells(request);
        cells[2] = Cell("audit-right", "found", value, "Notices must be given in writing", "14");
        var rig = new Rig(_ => Answer(cells));

        var result = await rig.Ai.ExtractKeyTermsAsync(request);

        result.Cells.Should().HaveCount(3);
        result.Cells[2].State.Should().Be(AgreementKeyTermStates.NeedsReview);
        result.Cells[2].Value.Should().BeEmpty();
        result.Cells[2].Note.Should().Be("Value is not yes or no; value cleared.");
    }

    [Fact]
    public async Task ExtractKeyTerms_ANotYesNoValue_OnATopicColumn_GetsRatingNotApplicable_AsTheChoiceCheckDoes()
    {
        var request = RequestFor();
        var columns = request.Columns.ToList();
        columns[1] = columns[1] with { Type = "yes-no" };
        var yesNo = request with { Columns = columns };
        var cells = GoodCells(yesNo);
        cells[1]["value"] = "maybe";
        var rig = new Rig(_ => Answer(cells));

        var result = await rig.Ai.ExtractKeyTermsAsync(yesNo);

        result.Cells[1].State.Should().Be(AgreementKeyTermStates.NeedsReview);
        result.Cells[1].Rating.Should().Be("N/A");
    }
    // ── 5. The clause is kept only when the quote verified and the label is in the text ─────────────────────────────────

    [Fact]
    public async Task ExtractKeyTerms_TheClause_IsKept_WhenTheQuoteVerifiedAndTheLabelIsInTheText()
    {
        var request = RequestFor();
        var rig = new Rig(_ => Answer(GoodCells(request)));

        var result = await rig.Ai.ExtractKeyTermsAsync(request);

        result.Cells.Select(c => c.Clause).Should().Equal("1", "9.2", "");
    }

    [Fact]
    public async Task ExtractKeyTerms_TheClause_IsCleared_WithANote_WhenTheQuoteVerifiedButTheLabelIsNotInTheText()
    {
        var request = RequestFor();
        var cells = GoodCells(request);
        cells[1] = Cell("liability-cap", "found", "Fees paid in the 12 months before the claim; mutual", CapQuote, "Schedule 7", "GREEN");
        var rig = new Rig(_ => Answer(cells));

        var result = await rig.Ai.ExtractKeyTermsAsync(request);

        result.Cells[1].State.Should().Be(AgreementKeyTermStates.Found, "the value is sound; only the clause label is unsupported");
        result.Cells[1].Clause.Should().BeEmpty();
        result.Cells[1].Note.Should().Contain("Clause label not found");
        result.Cells[1].Rating.Should().Be("GREEN");
    }

    [Fact]
    public async Task ExtractKeyTerms_TheClause_IsCleared_WhenTheQuoteDidNotVerify_EvenIfTheLabelIsInTheText()
    {
        var request = RequestFor();
        var cells = GoodCells(request);
        cells[1] = Cell("liability-cap", "found", "x", "not in the agreement at all", "9.2", "GREEN");
        var rig = new Rig(_ => Answer(cells));

        var result = await rig.Ai.ExtractKeyTermsAsync(request);

        result.Cells[1].Clause.Should().BeEmpty();
        result.Cells[1].Note.Should().NotContain("Clause label", "one note is enough for a cell already sent to review");
    }

    [Fact]
    public async Task ExtractKeyTerms_AClauseLabel_IsComparedInTheSharedNormalisedForm()
    {
        var request = RequestFor();
        var cells = GoodCells(request);
        cells[1] = Cell("liability-cap", "found", "Fees paid in the 12 months before the claim; mutual", CapQuote, "  LIABILITY ", "GREEN");
        var rig = new Rig(_ => Answer(cells));

        var result = await rig.Ai.ExtractKeyTermsAsync(request);

        result.Cells[1].Clause.Should().Be("LIABILITY", "the model's clause is trimmed and compared case-insensitively against the normalised text");
    }

    // ── 6. Strict validation of the model's answer ─────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("missing-column", "$.cells")]
    [InlineData("duplicate-column", "$.cells[1].column_id")]
    [InlineData("unknown-id", "$.cells[1].column_id")]
    [InlineData("unknown-state", "$.cells[0].state")]
    [InlineData("rating-on-non-topic", "$.cells[0].rating")]
    [InlineData("missing-rating-on-topic", "$.cells[1].rating")]
    [InlineData("unknown-rating", "$.cells[1].rating")]
    [InlineData("rating-not-a-string", "$.cells[1].rating")]
    [InlineData("found-without-value", "$.cells[0].value")]
    [InlineData("not-stated-with-value", "$.cells[2].value")]
    [InlineData("needs-review-with-value", "$.cells[2].value")]
    [InlineData("not-stated-with-quote", "$.cells[2].quote")]
    [InlineData("long-value", "$.cells[0].value")]
    [InlineData("multi-line-value", "$.cells[0].value")]
    [InlineData("long-quote", "$.cells[0].quote")]
    [InlineData("long-clause", "$.cells[0].clause")]
    [InlineData("long-note", "$.cells[0].note")]
    [InlineData("extra-member", "$.cells[0].category")]
    [InlineData("missing-member", "$.cells[0]")]
    [InlineData("extra-top-level", "$.note")]
    [InlineData("no-cells-member", "$.cells")]
    [InlineData("not-an-object", "$")]
    public async Task ExtractKeyTerms_WithAnInvalidAnswer_RefusesTheWholeResult_NamingNoText(string fault, string path)
    {
        var request = RequestFor();
        var rig = new Rig(_ => Faulty(request, fault));

        var act = () => rig.Ai.ExtractKeyTermsAsync(request);

        var thrown = (await act.Should().ThrowAsync<AgreementAiException>()).Which;
        thrown.ReasonCode.Should().Be(AgreementAiException.OutputInvalid);
        thrown.Message.Should().Contain(path);
        thrown.Message.Should().NotContain("twelve (12) months", "ADR-015: a refusal names a JSON path, never the text");
    }

    [Fact]
    public async Task ExtractKeyTerms_EveryMemberAtItsBound_IsAccepted_MustNotFire()
    {
        var request = RequestFor();
        var cells = GoodCells(request);
        cells[0] = Cell("effective-date", "unclear", new string('v', AgreementKeyTermsLimits.MaxValueChars), AgreementText, "", null, new string('n', AgreementKeyTermsLimits.MaxNoteChars));
        var rig = new Rig(_ => Answer(cells));

        var result = await rig.Ai.ExtractKeyTermsAsync(request);

        result.Cells.Should().HaveCount(3);
        result.Cells[0].Value.Should().HaveLength(AgreementKeyTermsLimits.MaxValueChars);
    }

    // ── 8. Logs: counts, states and ratings only ───────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ExtractKeyTerms_Logs_CarryCountsOnly_NoValueQuoteLabelOrAgreementText()
    {
        var request = RequestFor();
        var cells = GoodCells(request);
        cells[2] = Cell("audit-right", "found", "yes; customer may audit once a year", "Notices must be given in writing", "14", null, "Quoted from the notices clause.");
        var rig = new Rig(_ => Answer(cells));

        await rig.Ai.ExtractKeyTermsAsync(request);

        var logged = string.Join('\n', rig.Logs.Messages);
        logged.Should().NotBeEmpty();
        logged.Should().Contain("columns=3").And.Contain("found=3").And.Contain("green=1");
        AssertNoContent(logged);
    }

    [Fact]
    public async Task ExtractKeyTerms_Logs_OfARefusedAnswerAndOfAnUnroutedAction_CarryNoContentEither()
    {
        var request = RequestFor();
        var bad = new Rig(_ => Faulty(request, "unknown-state"));
        var act = () => bad.Ai.ExtractKeyTermsAsync(request);
        await act.Should().ThrowAsync<AgreementAiException>();

        AssertNoContent(string.Join('\n', bad.Logs.Messages));
        bad.Logs.Messages.Should().NotBeEmpty();

        var unrouted = new Rig(_ => "{}");
        unrouted.Routing.Setup(r => r.ResolveActionAsync(ConsumerTypes.AgreementKeyTerms, It.IsAny<string?>(), It.IsAny<IRoutingContext?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("no binding: " + request.Columns[1].Label));
        var act2 = () => unrouted.Ai.ExtractKeyTermsAsync(request);
        (await act2.Should().ThrowAsync<AgreementAiException>()).Which.ReasonCode.Should().Be(AgreementAiException.BindingMissing);
        AssertNoContent(string.Join('\n', unrouted.Logs.Messages));
    }

    private static void AssertNoContent(string logged)
    {
        foreach (var forbidden in new[]
                 {
                     "2026-03-01", DateQuote, "twelve (12) months", "Fees paid in the 12 months", "Liability cap", "Effective date", "Audit right", "Notices must be given", "SERVICES AGREEMENT",
                     "customer may audit", "Quoted from the notices clause", "capped at twelve months of fees", "limited to the fees",
                 })
        {
            logged.Should().NotContain(forbidden, "ADR-015: logs carry counts, states and ratings only");
        }
    }

    // ── 9. The Null peer behaves like its redline counterpart ──────────────────────────────────────────────────────────

    [Fact]
    public async Task NullAgreementAi_ExtractKeyTerms_ThrowsFeatureDisabledWithTheAgreementErrorCode_LikeSummarizeRedline()
    {
        var sut = new NullAgreementAi(NullLogger<NullAgreementAi>.Instance);

        var keyTerms = await FluentActions.Awaiting(() => sut.ExtractKeyTermsAsync(RequestFor())).Should().ThrowAsync<Sprk.Bff.Api.Configuration.FeatureDisabledException>();
        var redline = await FluentActions.Awaiting(() => sut.SummarizeRedlineAsync(new AgreementRedlineSummaryRequest
        {
            ContractType = "msa",
            PartySide = "customer",
            Positions = [],
            Changes = [],
            ModelTier = AiModelTier.Standard,
            ProfileVersion = "sha256:x",
        })).Should().ThrowAsync<Sprk.Bff.Api.Configuration.FeatureDisabledException>();

        keyTerms.Which.ErrorCode.Should().Be("ai.agreement.disabled").And.Be(redline.Which.ErrorCode);
    }

    // ── Helpers ───────────────────────────────────────────────────────────────────────────────────────────────────────

    private static AgreementKeyTermsRequest RequestFor() => new()
    {
        AgreementText = AgreementText,
        Columns =
        [
            new AgreementKeyTermColumn
            {
                Id = "effective-date", Label = "Effective date", Capture = "The date the agreement takes effect, as an ISO date.", Type = "date",
                Category = AgreementKeyTermCategories.ContractTerm,
            },
            new AgreementKeyTermColumn
            {
                Id = "liability-cap", Label = "Liability cap", Capture = "The general cap, as a fixed sum or a formula, and whether it is mutual.", Type = "amount",
                Topic = "msa.liability-cap", PositionText = "Liability is capped at twelve months of fees and the cap is mutual.", Category = AgreementKeyTermCategories.ContractTerm,
            },
            new AgreementKeyTermColumn
            {
                Id = "audit-right", Label = "Audit right", Capture = "Whether the customer may audit the supplier.", Type = "yes-no",
                Category = AgreementKeyTermCategories.ContractTerm,
            },
        ],
        ModelTier = AiModelTier.Standard,
        TenantId = "tenant-1",
        SubjectId = Guid.Parse("b0000000-0000-4000-8000-000000000122"),
    };

    /// <summary>A request one step over (or exactly at) the named limit; every other member is well formed.</summary>
    private static AgreementKeyTermsRequest OverOrAt(string limit, bool over)
    {
        var request = RequestFor();
        var delta = over ? 1 : 0;
        var columns = request.Columns.ToList();
        switch (limit)
        {
            case "text":
                // The quoted lines stay in the text, so a good answer still verifies.
                return request with { AgreementText = AgreementText + new string(' ', AgreementKeyTermsLimits.MaxAgreementTextChars - AgreementText.Length + delta - 1) + "." };
            case "columns":
                var many = Enumerable.Range(1, AgreementKeyTermsLimits.MaxColumnsPerRunFor(AgreementText) + delta - 3)
                    .Select(i => new AgreementKeyTermColumn
                    {
                        Id = "col-" + i,
                        Label = "Column " + i,
                        Capture = "Anything.",
                        Type = "text",
                        Category = AgreementKeyTermCategories.ContractTerm,
                    });
                return request with { Columns = [.. columns, .. many] };
            case "position":
                columns[1] = columns[1] with { PositionText = new string('p', AgreementKeyTermsLimits.MaxPositionTextChars + delta) };
                return request with { Columns = columns };
            case "capture":
                columns[0] = columns[0] with { Capture = new string('c', AgreementKeyTermsLimits.MaxCaptureChars + delta) };
                return request with { Columns = columns };
            default:
                columns[0] = columns[0] with { Label = new string('l', AgreementKeyTermsLimits.MaxLabelChars + delta) };
                return request with { Columns = columns };
        }
    }

    private static Dictionary<string, object?> Cell(
        string id, string state, string value = "", string quote = "", string clause = "", string? rating = null, string note = "") =>
        new() { ["column_id"] = id, ["state"] = state, ["value"] = value, ["quote"] = quote, ["clause"] = clause, ["rating"] = rating, ["note"] = note };

    /// <summary>A well-formed answer: the date and the cap found with quotes that are in the text, everything else not stated (a topic column is rated as a missing topic).</summary>
    private static List<Dictionary<string, object?>> GoodCells(AgreementKeyTermsRequest request)
    {
        var cells = new List<Dictionary<string, object?>>();
        foreach (var column in request.Columns)
        {
            cells.Add(column.Id switch
            {
                "effective-date" => Cell("effective-date", "found", "2026-03-01", DateQuote, "1"),
                "liability-cap" => Cell("liability-cap", "found", "Fees paid in the 12 months before the claim; mutual", CapQuote, "9.2", "GREEN"),
                "audit-right" => Cell("audit-right", "not-stated"),
                _ => Cell(column.Id, "not-stated", rating: column.Topic is null ? null : "RED"),
            });
        }

        return cells;
    }

    private static string Answer(IEnumerable<Dictionary<string, object?>> cells) => JsonSerializer.Serialize(new { cells });

    private static string Faulty(AgreementKeyTermsRequest request, string fault)
    {
        var good = GoodCells(request);
        switch (fault)
        {
            case "missing-column":
                good.RemoveAt(2);
                break;
            case "duplicate-column":
                good[1]["column_id"] = good[0]["column_id"];
                break;
            case "unknown-id":
                good[1]["column_id"] = "invented-column";
                break;
            case "unknown-state":
                good[0]["state"] = "maybe";
                break;
            case "rating-on-non-topic":
                good[0]["rating"] = "GREEN";
                break;
            case "missing-rating-on-topic":
                good[1]["rating"] = null;
                break;
            case "unknown-rating":
                good[1]["rating"] = "AMBER";
                break;
            case "rating-not-a-string":
                good[1]["rating"] = 3;
                break;
            case "found-without-value":
                good[0]["value"] = "";
                break;
            case "not-stated-with-value":
                good[2]["value"] = "no";
                break;
            case "needs-review-with-value":
                good[2]["state"] = "needs-review";
                good[2]["value"] = "no";
                break;
            case "not-stated-with-quote":
                good[2]["quote"] = "Notices must be given in writing";
                break;
            case "long-value":
                good[0]["value"] = new string('v', AgreementKeyTermsLimits.MaxValueChars + 1);
                break;
            case "multi-line-value":
                good[0]["value"] = "2026-03-01\n2027-03-01";
                break;
            case "long-quote":
                good[0]["quote"] = new string('q', AgreementKeyTermsLimits.MaxQuoteChars + 1);
                break;
            case "long-clause":
                good[0]["clause"] = new string('1', AgreementKeyTermsLimits.MaxClauseChars + 1);
                break;
            case "long-note":
                good[0]["note"] = new string('n', AgreementKeyTermsLimits.MaxNoteChars + 1);
                break;
            case "extra-member":
                good[0]["category"] = "contract-term";
                break;
            case "missing-member":
                good[0].Remove("note");
                break;
            case "extra-top-level":
                return JsonSerializer.Serialize(new { cells = good, note = "x" });
            case "no-cells-member":
                return "{}";
            case "not-an-object":
                return "[]";
        }

        return JsonSerializer.Serialize(new { cells = good });
    }

    private static void NothingRan(Rig rig)
    {
        rig.Routing.Invocations.Should().BeEmpty("the request is refused before any Action is resolved");
        rig.Model.Invocations.Should().BeEmpty("no model call");
    }

    /// <summary>A logger that keeps every rendered message (and its structured values), so a test can assert what a log line does NOT carry.</summary>
    private sealed class ListLogger<T> : ILogger<T>
    {
        private readonly List<string> _messages = [];

        public IReadOnlyList<string> Messages
        {
            get
            {
                lock (_messages)
                {
                    return _messages.ToList();
                }
            }
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var values = state is IEnumerable<KeyValuePair<string, object?>> kvs ? string.Join(' ', kvs.Select(kv => $"{kv.Key}={kv.Value}")) : string.Empty;
            lock (_messages)
            {
                _messages.Add(formatter(state, exception) + ' ' + values);
            }
        }
    }
}
