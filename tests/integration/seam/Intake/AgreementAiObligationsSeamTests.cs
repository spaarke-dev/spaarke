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
/// specialist-legal-agents-contracts-r2 task 023 part A (FR-20, FR-03): <see cref="IAgreementAi.ExtractObligationsAsync"/>, Action <c>agreement-obligations</c>.
/// Same seam as <see cref="AgreementAiKeyTermsSeamTests"/>: the PRODUCTION facade, <see cref="ActionResolver"/>, <see cref="ActionRunner"/> and
/// <see cref="PromptSchemaRenderer"/> with the REAL authored Action mirror; only the Binding table, the Action row's storage, the registry read and the model are
/// doubled. The agreement text is synthetic; no real agreement is read. The facade only proposes: no storage, event or job is involved, and none is doubled here.
/// </summary>
public sealed class AgreementAiObligationsSeamTests
{
    private static readonly Guid ActionId = Guid.Parse("a0000000-0000-4000-8000-000000000123");
    private static readonly DateTimeOffset ReviewedAt = new(2026, 12, 10, 9, 30, 0, TimeSpan.Zero);

    private const string AgreementText =
        "SERVICES AGREEMENT\n1. Term. This Agreement starts on 1 March 2026 and continues for three (3) years.\n" +
        "4.1 Fees. The Customer shall pay each invoice within thirty (30) days after receipt.\n" +
        "12.3 Renewal. Either party may give written notice of non-renewal not less than ninety (90) days before the end of the term.\n" +
        "15. Delivery. The Supplier shall deliver the Report by 31 March 2026.\n" +
        "16. Confidentiality. The Recipient shall keep the Discloser's information confidential.";

    private const string PayQuote = "The Customer shall pay each invoice within thirty (30) days after receipt";

    private const string NoticeQuote = "give written notice of non-renewal not less than ninety (90) days before the end of the term";

    private const string DeliverQuote = "The Supplier shall deliver the Report by 31 March 2026";

    private const string ConfidentialQuote = "The Recipient shall keep the Discloser's information confidential";

    private static readonly string[] SevenQuotes = [PayQuote, NoticeQuote, DeliverQuote, ConfidentialQuote, "This Agreement starts on 1 March 2026", "continues for three (3) years", "Term. This Agreement starts on 1 March 2026 and continues"];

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
            Routing.Setup(r => r.ResolveActionAsync(ConsumerTypes.AgreementObligations, It.IsAny<string?>(), It.IsAny<IRoutingContext?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(ActionId);
            Catalog.Setup(s => s.GetActionAsync(ActionId, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new AnalysisAction
                {
                    Id = ActionId,
                    Name = "Agreement Obligations",
                    SystemPrompt = AuthoredActionMirror.SystemPrompt("agreement-obligations"),
                    OutputSchemaJson = AuthoredActionMirror.OutputSchema("agreement-obligations"),
                    Temperature = 0.1m,
                    ModelTier = AiModelTier.Reasoning, // the row's documentary tier; an obligation run must never use it (FR-03)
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

    // ── 1. The answer: kinds, dates, verified quotes ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ExtractObligations_ReturnsTheProposals_WithKindsDatesRulesAndVerifiedQuotes_InTheModelsOrder()
    {
        var rig = new Rig(_ => Answer(GoodProposals()));

        var result = await rig.Ai.ExtractObligationsAsync(RequestFor());

        result.ActionVersion.Should().Be(AgreementObligationsAction.Version);
        result.DroppedCount.Should().Be(0);
        result.Proposals.Should().HaveCount(4);
        result.Proposals[0].Should().Be(new AgreementObligationProposal("payment", "Pay each invoice", "", "Customer", "", "within thirty (30) days after receipt", PayQuote, "4.1", "", "high"));
        result.Proposals[1].Kind.Should().Be(AgreementObligationKinds.Notice);
        result.Proposals[1].DueRule.Should().Be("not less than ninety (90) days before the end of the term");
        result.Proposals[1].DueDate.Should().BeEmpty();
        result.Proposals[2].Should().Be(new AgreementObligationProposal("deadline", "Deliver the Report", "Delivery of the Report.", "Supplier", "2026-03-31", "", DeliverQuote, "15", "A stated date.", "high"));
        result.Proposals[3].Kind.Should().Be(AgreementObligationKinds.Obligation);
        result.Proposals[3].DueDate.Should().BeEmpty("an obligation needs no date or rule");
        result.Proposals[3].DueRule.Should().BeEmpty();
    }

    [Fact]
    public async Task ExtractObligations_AnAnswerWithNoProposals_IsAValidEmptyResult()
    {
        var rig = new Rig(_ => Answer([]));

        var result = await rig.Ai.ExtractObligationsAsync(RequestFor());

        result.Proposals.Should().BeEmpty();
        result.DroppedCount.Should().Be(0);
        result.ActionVersion.Should().Be(AgreementObligationsAction.Version);
    }

    [Fact]
    public async Task ExtractObligations_SendsTheTextTheTrimmedHintAndTheMaximum_ThroughTheSiblingAction()
    {
        var rig = new Rig(_ => Answer(GoodProposals()));

        await rig.Ai.ExtractObligationsAsync(RequestFor() with { PartyHint = "  the Customer  " });

        rig.Routing.Verify(r => r.ResolveActionAsync(ConsumerTypes.AgreementObligations, It.IsAny<string?>(), It.IsAny<IRoutingContext?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Once);
        rig.Prompts.Should().ContainSingle();
        rig.Prompts[0].Should().Contain("list the obligations and deadlines it actually states", "the Action's authored instruction reaches the model");
        rig.Schemas[0].Should().Contain("\"proposals\"", "the Action's output schema reaches the model");
        var input = AuthoredActionMirror.InputSection(rig.Prompts[0]);
        input.EnumerateObject().Select(p => p.Name).Should().Equal("agreement_text", "party_hint", "max_proposals");
        input.GetProperty("agreement_text").GetString().Should().Be(AgreementText);
        input.GetProperty("party_hint").GetString().Should().Be("the Customer");
        input.GetProperty("max_proposals").GetInt32().Should().Be(AgreementObligationsLimits.MaxProposalsPerRunLatin);
    }

    [Fact]
    public async Task ExtractObligations_WithNoPartyHint_SendsNull()
    {
        var rig = new Rig(_ => Answer(GoodProposals()));

        await rig.Ai.ExtractObligationsAsync(RequestFor() with { PartyHint = null });

        AuthoredActionMirror.InputSection(rig.Prompts[0]).GetProperty("party_hint").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Theory]
    [InlineData(AiModelTier.Fast, "dep-fast")]
    [InlineData(AiModelTier.Standard, "dep-standard")]
    [InlineData(AiModelTier.Reasoning, "dep-reasoning")]
    public async Task ExtractObligations_RunsOnTheCallersModelTier_NeverTheRowsTier(AiModelTier tier, string deployment)
    {
        var rig = new Rig(_ => Answer(GoodProposals()));

        await rig.Ai.ExtractObligationsAsync(RequestFor() with { ModelTier = tier });

        rig.Deployments.Should().Equal(deployment);
    }

    [Fact]
    public async Task ExtractObligations_WithAnUndefinedModelTier_Refuses_BeforeAnyActionIsResolved()
    {
        var rig = new Rig(_ => "{}");

        var act = () => rig.Ai.ExtractObligationsAsync(RequestFor() with { ModelTier = default });

        await act.Should().ThrowAsync<ArgumentException>();
        NothingRan(rig);
    }

    // ── 2. A candidate whose quote is not in the text is dropped, and counted ─────────────────────────────────────────────

    [Fact]
    public async Task ExtractObligations_ACandidateWhoseQuoteIsNotInTheText_IsDropped_Counted_AndNeverInTheResult()
    {
        var proposals = GoodProposals();
        proposals[1] = Proposal("notice", "Give notice of non-renewal", "Either party", "", "not less than sixty (60) days", "not less than sixty (60) days before the end of the term", "12.3");
        var rig = new Rig(_ => Answer(proposals));

        var result = await rig.Ai.ExtractObligationsAsync(RequestFor());

        result.DroppedCount.Should().Be(1);
        result.Proposals.Should().HaveCount(3);
        result.Proposals.Select(p => p.Quote).Should().NotContain("not less than sixty (60) days before the end of the term");
        result.Proposals.Select(p => p.Subject).Should().NotContain("Give notice of non-renewal");
        result.Proposals.Select(p => p.Kind).Should().Equal("payment", "deadline", "obligation");
    }

    [Fact]
    public async Task ExtractObligations_WhenEveryQuoteIsUnsupported_ReturnsNoProposals_AndCountsThemAll()
    {
        var proposals = GoodProposals().Select(p => { p["quote"] = "words that are nowhere in the agreement"; return p; }).ToList();
        var rig = new Rig(_ => Answer(proposals));

        var result = await rig.Ai.ExtractObligationsAsync(RequestFor());

        result.Proposals.Should().BeEmpty();
        result.DroppedCount.Should().Be(4);
    }

    [Fact]
    public async Task ExtractObligations_AQuoteWithSmartQuotesAndOtherWhitespace_Verifies_ByTheSharedQuoteRule_MustNotFire()
    {
        var proposals = GoodProposals();
        proposals[3]["quote"] = "The Recipient shall keep the Discloser’s  information\nconfidential";
        var rig = new Rig(_ => Answer(proposals));

        var result = await rig.Ai.ExtractObligationsAsync(RequestFor());

        result.DroppedCount.Should().Be(0);
        result.Proposals.Should().HaveCount(4);
    }

    [Fact]
    public async Task ExtractObligations_AQuoteWithNothingLeftToCheck_IsDropped_NotKeptAsUnchecked()
    {
        var proposals = GoodProposals();
        proposals[3]["quote"] = "...";
        var rig = new Rig(_ => Answer(proposals));

        var result = await rig.Ai.ExtractObligationsAsync(RequestFor());

        result.DroppedCount.Should().Be(1);
        result.Proposals.Should().HaveCount(3);
    }

    [Fact]
    public async Task ExtractObligations_TheClause_IsKept_WhenItsLabelIsInTheText_AndClearedWhenItIsNot()
    {
        var proposals = GoodProposals();
        proposals[0]["clause"] = "Schedule 7";
        proposals[3]["clause"] = "  FEES ";
        var rig = new Rig(_ => Answer(proposals));

        var result = await rig.Ai.ExtractObligationsAsync(RequestFor());

        result.Proposals.Select(p => p.Clause).Should().Equal("", "12.3", "15", "FEES");
        result.Proposals[0].Quote.Should().Be(PayQuote, "only the unsupported clause is cleared; the proposal stays");
    }

    // ── 3. A time-bound kind needs a date or a rule; a date is a real calendar date ──────────────────────────────────────

    [Theory]
    [InlineData("deadline")]
    [InlineData("notice")]
    [InlineData("renewal")]
    [InlineData("payment")]
    public async Task ExtractObligations_ATimeBoundKindWithNeitherADateNorARule_IsOutputInvalid(string kind)
    {
        var proposals = GoodProposals();
        proposals[2]["kind"] = kind;
        proposals[2]["due_date"] = "";
        proposals[2]["due_rule"] = "";
        var rig = new Rig(_ => Answer(proposals));

        var act = () => rig.Ai.ExtractObligationsAsync(RequestFor());

        var thrown = (await act.Should().ThrowAsync<AgreementAiException>()).Which;
        thrown.ReasonCode.Should().Be(AgreementAiException.OutputInvalid);
        thrown.Message.Should().Contain("$.proposals[2].due_date");
    }

    [Theory]
    [InlineData("deadline", "2026-03-31", "")]
    [InlineData("deadline", "", "within 10 days")]
    [InlineData("renewal", "2026-03-01", "")]
    [InlineData("obligation", "", "")]
    [InlineData("obligation", "2026-03-31", "")]
    public async Task ExtractObligations_ADateOrARuleSuffices_AndAnObligationNeedsNeither_MustNotFire(string kind, string date, string rule)
    {
        var proposals = GoodProposals();
        proposals[2]["kind"] = kind;
        proposals[2]["due_date"] = date;
        proposals[2]["due_rule"] = rule;
        var rig = new Rig(_ => Answer(proposals));

        var result = await rig.Ai.ExtractObligationsAsync(RequestFor());

        result.Proposals[2].Kind.Should().Be(kind);
        result.Proposals[2].DueDate.Should().Be(date);
    }

    [Theory]
    [InlineData("2026-02-30")]
    [InlineData("2026-13-01")]
    [InlineData("2026-00-10")]
    [InlineData("2025-02-29")]
    [InlineData("2026-2-3")]
    [InlineData("31/03/2026")]
    [InlineData("2026-03-31T00:00:00")]
    [InlineData("March 31 2026")]
    [InlineData("20260331")]
    public async Task ExtractObligations_ADueDateThatIsNotARealCalendarDateInTheFixedForm_IsOutputInvalid(string date)
    {
        var proposals = GoodProposals();
        proposals[2]["due_date"] = date;
        var rig = new Rig(_ => Answer(proposals));

        var act = () => rig.Ai.ExtractObligationsAsync(RequestFor());

        var thrown = (await act.Should().ThrowAsync<AgreementAiException>()).Which;
        thrown.ReasonCode.Should().Be(AgreementAiException.OutputInvalid);
        thrown.Message.Should().Contain("$.proposals[2].due_date");
    }

    [Theory]
    [InlineData("2026-02-28")]
    [InlineData("2026-12-31")]
    [InlineData("2026-01-01")]
    public async Task ExtractObligations_ALeapDayAndTheEdgesOfTheCalendar_AreRealDates_MustNotFire(string date)
    {
        var proposals = GoodProposals();
        proposals[2]["due_date"] = date;
        var rig = new Rig(_ => Answer(proposals));

        var result = await rig.Ai.ExtractObligationsAsync(RequestFor());

        result.Proposals[2].DueDate.Should().Be(date);
    }

    // ── 4. Request refusals: over a bound is refused before the model; at the bound is accepted ──────────────────────────

    [Theory]
    [InlineData("text")]
    [InlineData("hint")]
    public async Task ExtractObligations_OverALimit_IsRefusedBeforeTheModel_NeverTruncated(string limit)
    {
        var rig = new Rig(_ => "{}");

        var act = () => rig.Ai.ExtractObligationsAsync(OverOrAt(limit, over: true));

        await act.Should().ThrowAsync<ArgumentException>();
        NothingRan(rig);
    }

    [Theory]
    [InlineData("text")]
    [InlineData("hint")]
    public async Task ExtractObligations_ExactlyAtALimit_IsAccepted_MustNotFire(string limit)
    {
        var request = OverOrAt(limit, over: false);
        var rig = new Rig(_ => Answer(GoodProposals()));

        var result = await rig.Ai.ExtractObligationsAsync(request);

        result.Proposals.Should().HaveCount(4);
        rig.Prompts.Should().ContainSingle();
        if (limit == "text")
        {
            AuthoredActionMirror.InputSection(rig.Prompts[0]).GetProperty("agreement_text").GetString()!.Length.Should().Be(AgreementObligationsLimits.MaxAgreementTextChars, "the whole text is sent, not cut");
        }
        else
        {
            AuthoredActionMirror.InputSection(rig.Prompts[0]).GetProperty("party_hint").GetString()!.Length.Should().Be(AgreementObligationsLimits.MaxPartyHintChars);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("the Customer\nthe Supplier")]
    [InlineData("the \u0001 Customer")]
    public async Task ExtractObligations_ABlankOrMultiLinePartyHint_IsACallerBug_AndNothingRuns(string hint)
    {
        var rig = new Rig(_ => "{}");

        var act = () => rig.Ai.ExtractObligationsAsync(RequestFor() with { PartyHint = hint });

        await act.Should().ThrowAsync<ArgumentException>();
        NothingRan(rig);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  \n ")]
    public async Task ExtractObligations_AnEmptyText_IsACallerBug_AndNothingRuns(string text)
    {
        var rig = new Rig(_ => "{}");

        var act = () => rig.Ai.ExtractObligationsAsync(RequestFor() with { AgreementText = text });

        await act.Should().ThrowAsync<ArgumentException>();
        NothingRan(rig);
    }

    [Fact]
    public async Task ExtractObligations_ATextWithALoneSurrogate_IsRefused_BeforeTheModel()
    {
        var rig = new Rig(_ => "{}");

        var act = () => rig.Ai.ExtractObligationsAsync(RequestFor() with { AgreementText = AgreementText + "\ud800" });

        await act.Should().ThrowAsync<ArgumentException>();
        NothingRan(rig);
    }

    [Fact]
    public void TheLimits_AreTheAgreedNumbers()
    {
        AgreementObligationsLimits.MaxAgreementTextChars.Should().Be(AgreementKeyTermsLimits.MaxAgreementTextChars).And.Be(300_000);
        AgreementObligationsLimits.MaxTotalInputChars.Should().Be(AgreementKeyTermsLimits.MaxTotalInputChars).And.Be(360_000);
        AgreementObligationsLimits.MaxProposalsPerRunLatin.Should().Be(7);
        AgreementObligationsLimits.MaxProposalsPerRunAnyScript.Should().Be(1);
        (AgreementObligationsLimits.MaxSubjectChars, AgreementObligationsLimits.MaxDescriptionChars, AgreementObligationsLimits.MaxPartyChars, AgreementObligationsLimits.DueDateChars)
            .Should().Be((120, 300, 80, 10));
        (AgreementObligationsLimits.MaxDueRuleChars, AgreementObligationsLimits.MaxQuoteChars, AgreementObligationsLimits.MaxClauseChars, AgreementObligationsLimits.MaxReasonChars)
            .Should().Be((160, 300, 40, 160));
        AgreementObligationsLimits.MaxPartyHintChars.Should().Be(80);
        (AgreementObligationsLimits.MaxPartyHintChars + AgreementObligationsLimits.MaxAgreementTextChars).Should().BeLessThan(AgreementObligationsLimits.MaxTotalInputChars,
            "the combined bound cannot be reached today: the text bound binds first; it is kept so a later operand cannot lift the total unchecked");
    }

    // ── The per-run proposal bound follows the script of the text (the one shared classifier) ─────────────────────────────

    private static string CjkText(int letters) => new string((char)0x8A9E, letters);

    /// <summary>Exactly 100 letters of which <paramref name="beyondLatin"/> are CJK, with punctuation, digits and spaces mixed in (they are not letters and are not counted).</summary>
    private static string HundredLetters(int beyondLatin) => "1. " + new string('a', 100 - beyondLatin) + " , 2026 " + CjkText(beyondLatin) + ".";

    [Theory]
    [InlineData("", 7)]
    [InlineData("12345 2026-03-01 $1,000,000 (3) 4.5%", 7)]
    [InlineData("An ordinary English agreement with Français été and Straße, Łódź and ǎǐ (all within Latin Extended-B).", 7)]
    [InlineData("語語語語語語", 1)]
    [InlineData("العقد العقد", 1)]
    [InlineData("Договор поставки", 1)]
    [InlineData("\U00020000\U00020001\U00020002", 1)]
    public void MaxProposalsPerRunFor_ClassifiesTheTextByItsLetters(string text, int expected)
    {
        AgreementObligationsLimits.MaxProposalsPerRunFor(text).Should().Be(expected);
    }

    [Fact]
    public void MaxProposalsPerRunFor_AtExactlyFivePercentBeyondLatinExtendedB_IsLatin_AndOneMoreLetterIsNot_LikeTheKeyTermBound()
    {
        AgreementObligationsLimits.MaxProposalsPerRunFor(HundredLetters(5)).Should().Be(AgreementObligationsLimits.MaxProposalsPerRunLatin);
        AgreementObligationsLimits.MaxProposalsPerRunFor(HundredLetters(6)).Should().Be(AgreementObligationsLimits.MaxProposalsPerRunAnyScript);
        AgreementObligationsLimits.MaxProposalsPerRunFor("ɏ").Should().Be(7);
        AgreementObligationsLimits.MaxProposalsPerRunFor("ɏɐ").Should().Be(1);
        foreach (var text in new[] { HundredLetters(0), HundredLetters(5), HundredLetters(6), CjkText(40), "ɏɐ", "" })
        {
            (AgreementObligationsLimits.MaxProposalsPerRunFor(text) == AgreementObligationsLimits.MaxProposalsPerRunAnyScript)
                .Should().Be(AgreementKeyTermsLimits.MaxColumnsPerRunFor(text) == AgreementKeyTermsLimits.MaxColumnsPerRunAnyScript, "one classifier decides both bounds");
        }
    }

    [Fact]
    public async Task ExtractObligations_EnglishText_TakesSevenProposals_AndRefusesEight_AsOutputInvalid()
    {
        var seven = new Rig(_ => Answer(SevenQuotes.Select(q => Proposal("obligation", "Keep it confidential", "Recipient", "", "", q, "16"))));
        (await seven.Ai.ExtractObligationsAsync(RequestFor())).Proposals.Should().HaveCount(7);

        var eight = new Rig(_ => Answer(Enumerable.Range(0, 8).Select(_ => Proposal("obligation", "Keep it confidential", "Recipient", "", "", ConfidentialQuote, "16"))));
        var act = () => eight.Ai.ExtractObligationsAsync(RequestFor());
        var thrown = (await act.Should().ThrowAsync<AgreementAiException>()).Which;
        thrown.ReasonCode.Should().Be(AgreementAiException.OutputInvalid);
        thrown.Message.Should().Contain("$.proposals");
    }

    [Fact]
    public async Task ExtractObligations_MostlyCjkText_IsToldOne_TakesOneProposal_AndRefusesTwo()
    {
        var text = CjkText(300) + " " + ConfidentialQuote + ".";
        var one = new Rig(_ => Answer([Proposal("obligation", "Keep it confidential", "Recipient", "", "", ConfidentialQuote, "")]));
        (await one.Ai.ExtractObligationsAsync(RequestFor() with { AgreementText = text })).Proposals.Should().HaveCount(1);
        AuthoredActionMirror.InputSection(one.Prompts[0]).GetProperty("max_proposals").GetInt32().Should().Be(1);

        var two = new Rig(_ => Answer(Enumerable.Range(0, 2).Select(_ => Proposal("obligation", "Keep it confidential", "Recipient", "", "", ConfidentialQuote, ""))));
        var act = () => two.Ai.ExtractObligationsAsync(RequestFor() with { AgreementText = text });
        (await act.Should().ThrowAsync<AgreementAiException>()).Which.ReasonCode.Should().Be(AgreementAiException.OutputInvalid);
    }

    [Fact]
    public async Task ExtractObligations_TheBoundCountsTheModelsCandidates_NotTheOnesLeftAfterTheQuoteCheck()
    {
        // 8 candidates, every one unsupported: the answer is over its ceiling and is refused whole, not "dropped down" to an empty result.
        var rig = new Rig(_ => Answer(Enumerable.Range(0, 8).Select(_ => Proposal("obligation", "Unsupported", "", "", "", "words that are not in the agreement", ""))));

        var act = () => rig.Ai.ExtractObligationsAsync(RequestFor());

        (await act.Should().ThrowAsync<AgreementAiException>()).Which.ReasonCode.Should().Be(AgreementAiException.OutputInvalid);
    }

    // ── K1: a date the quote does not support is cleared ─────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ExtractObligations_ADateWhoseYearIsNotInTheQuote_IsCleared_AndTheRuleIsKept()
    {
        var proposals = new List<Dictionary<string, object?>>
        {
            Proposal("payment", "Pay each invoice", "Customer", "2026-04-30", "within thirty (30) days after receipt", PayQuote, "4.1"),
        };
        var rig = new Rig(_ => Answer(proposals));

        var result = await rig.Ai.ExtractObligationsAsync(RequestFor());

        var proposal = result.Proposals.Should().ContainSingle().Subject;
        proposal.DueDate.Should().BeEmpty("the quote has no year, so a worked-out date is not kept");
        proposal.DueRule.Should().Be("within thirty (30) days after receipt");
        result.UnsupportedDateCount.Should().Be(1);
        result.DroppedCount.Should().Be(0);
    }

    [Fact]
    public async Task ExtractObligations_ADateWhoseYearIsNotInTheQuote_WithNoRule_DropsATimeBoundProposal_ButKeepsAnObligation()
    {
        var proposals = new List<Dictionary<string, object?>>
        {
            Proposal("payment", "Pay each invoice", "Customer", "2026-04-30", "", PayQuote, "4.1"),
            Proposal("obligation", "Keep it confidential", "Recipient", "2026-04-30", "", ConfidentialQuote, "16"),
        };
        var rig = new Rig(_ => Answer(proposals));

        var result = await rig.Ai.ExtractObligationsAsync(RequestFor());

        result.Proposals.Should().ContainSingle().Which.Kind.Should().Be("obligation");
        result.Proposals[0].DueDate.Should().BeEmpty();
        result.DroppedCount.Should().Be(1, "the dropped payment is counted in DroppedCount");
        result.UnsupportedDateCount.Should().Be(2, "both dates were cleared");
    }

    [Fact]
    public async Task ExtractObligations_ADateWhoseYearIsInTheQuote_IsKept_MustNotFire()
    {
        var rig = new Rig(_ => Answer(GoodProposals()));

        var result = await rig.Ai.ExtractObligationsAsync(RequestFor());

        result.Proposals[2].DueDate.Should().Be("2026-03-31");
        result.UnsupportedDateCount.Should().Be(0);
    }

    // ── K2: a quote must be long enough and whole ──────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ExtractObligations_AQuoteShorterThanTwentyNormalisedCharacters_IsDropped_AndCounted_AtTwentyIsKept()
    {
        var proposals = GoodProposals();
        proposals[0]["quote"] = "shall pay each"; // 14, in the text
        proposals[1]["quote"] = "for three (3) years"; // 19, in the text
        proposals[3]["quote"] = "for three (3) years."; // 20 with the full stop: the edge strip makes the checked part shorter but the normalised quote is 20
        var rig = new Rig(_ => Answer(proposals));

        var result = await rig.Ai.ExtractObligationsAsync(RequestFor());

        result.DroppedCount.Should().Be(2);
        result.Proposals.Select(p => p.Kind).Should().Equal("deadline", "obligation");
    }

    [Theory]
    [InlineData("The Customer shall pay each invoice ... after receipt")]
    [InlineData("The Customer shall pay each invoice … after receipt")]
    [InlineData("The Customer shall pay [...] within thirty (30) days after receipt")]
    public async Task ExtractObligations_AQuoteWithAnEllipsis_IsDropped_AndCounted_EvenWhenItsPartsAreInTheText(string quote)
    {
        var proposals = GoodProposals();
        proposals[0]["quote"] = quote;
        var rig = new Rig(_ => Answer(proposals));

        var result = await rig.Ai.ExtractObligationsAsync(RequestFor());

        result.DroppedCount.Should().Be(1);
        result.Proposals.Should().HaveCount(3);
        result.Proposals.Select(p => p.Kind).Should().NotContain("payment");
    }

    // ── K6: duplicates ────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ExtractObligations_SevenIdenticalProposals_AreOneProposal_AndSixDuplicates()
    {
        var rig = new Rig(_ => Answer(Enumerable.Range(0, 7).Select(_ => Proposal("payment", "Pay each invoice", "Customer", "", "within thirty (30) days after receipt", PayQuote, "4.1"))));

        var result = await rig.Ai.ExtractObligationsAsync(RequestFor());

        result.Proposals.Should().ContainSingle();
        result.DuplicateCount.Should().Be(6);
        result.DroppedCount.Should().Be(0);
    }

    [Fact]
    public async Task ExtractObligations_TheSameQuoteWithAnotherKind_OrAnotherQuote_IsNotADuplicate_MustNotFire()
    {
        var proposals = new List<Dictionary<string, object?>>
        {
            Proposal("payment", "Pay each invoice", "Customer", "", "within thirty (30) days after receipt", PayQuote, "4.1"),
            Proposal("deadline", "Pay each invoice on time", "Customer", "", "within thirty (30) days after receipt", PayQuote.ToUpperInvariant(), "4.1"),
            Proposal("deadline", "Pay each invoice on time", "Customer", "", "within thirty (30) days after receipt", PayQuote, "4.1"),
        };
        var rig = new Rig(_ => Answer(proposals));

        var result = await rig.Ai.ExtractObligationsAsync(RequestFor());

        result.Proposals.Select(p => p.Kind).Should().Equal("payment", "deadline");
        result.DuplicateCount.Should().Be(1, "the upper-case twin has the same normalised quote and kind as the second; only the third differs by kind from the first");
    }

    // ── K7: a repeated top-level member ───────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ExtractObligations_ARepeatedTopLevelMember_IsOutputInvalid()
    {
        var rig = new Rig(_ => "{\"proposals\":[],\"proposals\":[]}");

        var act = () => rig.Ai.ExtractObligationsAsync(RequestFor());

        var thrown = (await act.Should().ThrowAsync<AgreementAiException>()).Which;
        thrown.ReasonCode.Should().Be(AgreementAiException.OutputInvalid);
        thrown.Message.Should().Contain("$.proposals");
    }

    // ── 5. Strict validation of the model's answer ─────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("unknown-kind", "$.proposals[0].kind")]
    [InlineData("kind-wrong-case", "$.proposals[0].kind")]
    [InlineData("unknown-confidence", "$.proposals[0].confidence")]
    [InlineData("confidence-wrong-case", "$.proposals[0].confidence")]
    [InlineData("long-subject", "$.proposals[0].subject")]
    [InlineData("empty-subject", "$.proposals[0].subject")]
    [InlineData("multi-line-subject", "$.proposals[0].subject")]
    [InlineData("long-description", "$.proposals[0].description")]
    [InlineData("long-party", "$.proposals[0].party")]
    [InlineData("long-due-rule", "$.proposals[0].due_rule")]
    [InlineData("multi-line-due-rule", "$.proposals[0].due_rule")]
    [InlineData("empty-quote", "$.proposals[0].quote")]
    [InlineData("long-quote", "$.proposals[0].quote")]
    [InlineData("long-clause", "$.proposals[0].clause")]
    [InlineData("long-reason", "$.proposals[0].reason")]
    [InlineData("due-date-not-a-string", "$.proposals[0].due_date")]
    [InlineData("extra-member", "$.proposals[0].priority")]
    [InlineData("missing-member", "$.proposals[0]")]
    [InlineData("proposal-not-an-object", "$.proposals[0]")]
    [InlineData("extra-top-level", "$.note")]
    [InlineData("no-proposals-member", "$.proposals")]
    [InlineData("proposals-not-an-array", "$.proposals")]
    [InlineData("not-an-object", "$")]
    public async Task ExtractObligations_WithAnInvalidAnswer_RefusesTheWholeResult_NamingNoText(string fault, string path)
    {
        var rig = new Rig(_ => Faulty(fault));

        var act = () => rig.Ai.ExtractObligationsAsync(RequestFor());

        var thrown = (await act.Should().ThrowAsync<AgreementAiException>()).Which;
        thrown.ReasonCode.Should().Be(AgreementAiException.OutputInvalid);
        thrown.Message.Should().Contain(path);
        thrown.Message.Should().NotContain("thirty (30) days", "ADR-015: a refusal names a JSON path, never the text");
    }

    [Fact]
    public async Task ExtractObligations_EveryMemberAtItsBound_IsAccepted_MustNotFire()
    {
        var proposals = GoodProposals();
        proposals[3] = Proposal(
            "renewal", new string('s', AgreementObligationsLimits.MaxSubjectChars), new string('p', AgreementObligationsLimits.MaxPartyChars), "2027-03-01",
            new string('r', AgreementObligationsLimits.MaxDueRuleChars), AgreementText[..AgreementObligationsLimits.MaxQuoteChars], new string('1', AgreementObligationsLimits.MaxClauseChars),
            description: new string('d', AgreementObligationsLimits.MaxDescriptionChars), reason: new string('n', AgreementObligationsLimits.MaxReasonChars));
        var rig = new Rig(_ => Answer(proposals));

        var result = await rig.Ai.ExtractObligationsAsync(RequestFor());

        result.DroppedCount.Should().Be(0);
        result.Proposals[3].Subject.Should().HaveLength(AgreementObligationsLimits.MaxSubjectChars);
        result.Proposals[3].Quote.Should().HaveLength(AgreementObligationsLimits.MaxQuoteChars);
        result.Proposals[3].Clause.Should().BeEmpty("the 40-character label is not in the text, so it is cleared");
    }

    [Theory]
    [InlineData("obligation")]
    [InlineData("deadline")]
    [InlineData("notice")]
    [InlineData("renewal")]
    [InlineData("payment")]
    public async Task ExtractObligations_EveryKindOfTheClosedSet_IsAccepted_MustNotFire(string kind)
    {
        var proposals = new List<Dictionary<string, object?>> { Proposal(kind, "A subject", "Supplier", "2026-03-31", "", DeliverQuote, "15") };
        var rig = new Rig(_ => Answer(proposals));

        var result = await rig.Ai.ExtractObligationsAsync(RequestFor());

        result.Proposals.Should().ContainSingle().Which.Kind.Should().Be(kind);
    }

    [Fact]
    public void TheClosedSets_AreExactlyTheAgreedOnes()
    {
        AgreementObligationKinds.All.Should().Equal("obligation", "deadline", "notice", "renewal", "payment");
        AgreementObligationKinds.TimeBound.Should().Equal("deadline", "notice", "renewal", "payment");
        AgreementObligationKinds.IsKnown("Obligation").Should().BeFalse();
        AgreementObligationKinds.IsKnown(null).Should().BeFalse();
        AgreementObligationKinds.IsTimeBound("obligation").Should().BeFalse();
        AgreementObligationConfidences.All.Should().Equal("high", "medium", "low");
        AgreementObligationConfidences.IsKnown("HIGH").Should().BeFalse();
    }

    // ── 7. Logs: counts, kinds and confidences only ────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ExtractObligations_Logs_CarryCountsOnly_NoSubjectDescriptionQuotePartyRuleHintOrAgreementText()
    {
        var proposals = GoodProposals();
        proposals[2]["description"] = "Delivery of the Report by the date.";
        proposals.Add(Proposal("obligation", "Unsupported subject", "Phantom Party", "", "phantom rule", "a quote that is not in the agreement at all", ""));
        var rig = new Rig(_ => Answer(proposals));

        await rig.Ai.ExtractObligationsAsync(RequestFor() with { PartyHint = "Customer, Hint Corp" });

        var logged = string.Join('\n', rig.Logs.Messages);
        logged.Should().NotBeEmpty();
        logged.Should().Contain("proposals=4").And.Contain("dropped=1").And.Contain("payment=1").And.Contain("notice=1").And.Contain("deadline=1").And.Contain("obligation=1");
        AssertNoContent(logged);
    }

    [Fact]
    public async Task ExtractObligations_Logs_OfARefusedAnswerAndOfAnUnroutedAction_CarryNoContentEither()
    {
        var bad = new Rig(_ => Faulty("unknown-kind"));
        var act = () => bad.Ai.ExtractObligationsAsync(RequestFor() with { PartyHint = "Hint Corp" });
        await act.Should().ThrowAsync<AgreementAiException>();

        AssertNoContent(string.Join('\n', bad.Logs.Messages));
        bad.Logs.Messages.Should().NotBeEmpty();

        var unrouted = new Rig(_ => "{}");
        unrouted.Routing.Setup(r => r.ResolveActionAsync(ConsumerTypes.AgreementObligations, It.IsAny<string?>(), It.IsAny<IRoutingContext?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("no binding: Hint Corp"));
        var act2 = () => unrouted.Ai.ExtractObligationsAsync(RequestFor() with { PartyHint = "Hint Corp" });
        (await act2.Should().ThrowAsync<AgreementAiException>()).Which.ReasonCode.Should().Be(AgreementAiException.BindingMissing);
        AssertNoContent(string.Join('\n', unrouted.Logs.Messages));
    }

    private static void AssertNoContent(string logged)
    {
        foreach (var forbidden in new[]
                 {
                     "2026-03-31", "Pay each invoice", "Give notice of non-renewal", "Deliver the Report", "Keep it confidential", "thirty (30) days", "ninety (90) days", "SERVICES AGREEMENT",
                     "Delivery of the Report", "Phantom Party", "phantom rule", "Unsupported subject", "Hint Corp", "Discloser", "shall deliver", "within thirty", "a quote that is not in the agreement",
                 })
        {
            logged.Should().NotContain(forbidden, "ADR-015: logs carry counts, kinds and confidences only");
        }
    }

    // ── 8. The Null peer behaves like its key-term counterpart ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task NullAgreementAi_ExtractObligations_ThrowsFeatureDisabledWithTheAgreementErrorCode_LikeExtractKeyTerms()
    {
        var sut = new NullAgreementAi(NullLogger<NullAgreementAi>.Instance);

        var obligations = await FluentActions.Awaiting(() => sut.ExtractObligationsAsync(RequestFor())).Should().ThrowAsync<Sprk.Bff.Api.Configuration.FeatureDisabledException>();
        var keyTerms = await FluentActions.Awaiting(() => sut.ExtractKeyTermsAsync(new AgreementKeyTermsRequest
        {
            AgreementText = AgreementText,
            Columns = [],
            ModelTier = AiModelTier.Standard,
        })).Should().ThrowAsync<Sprk.Bff.Api.Configuration.FeatureDisabledException>();

        obligations.Which.ErrorCode.Should().Be("ai.agreement.disabled").And.Be(keyTerms.Which.ErrorCode);
        obligations.Which.Message.Should().Be(keyTerms.Which.Message);
    }

    // ── Helpers ───────────────────────────────────────────────────────────────────────────────────────────────────────

    private static AgreementObligationsRequest RequestFor() => new()
    {
        AgreementText = AgreementText,
        ModelTier = AiModelTier.Standard,
        TenantId = "tenant-1",
        SubjectId = Guid.Parse("b0000000-0000-4000-8000-000000000123"),
        PartyHint = "the Customer",
    };

    /// <summary>A request exactly at (or one over) the named limit; every other member is well formed.</summary>
    private static AgreementObligationsRequest OverOrAt(string limit, bool over)
    {
        var delta = over ? 1 : 0;
        return limit == "text"
            // The quoted lines stay in the text, so a good answer still verifies.
            ? RequestFor() with { AgreementText = AgreementText + new string(' ', AgreementObligationsLimits.MaxAgreementTextChars - AgreementText.Length + delta - 1) + "." }
            : RequestFor() with { PartyHint = new string('h', AgreementObligationsLimits.MaxPartyHintChars + delta) };
    }

    private static Dictionary<string, object?> Proposal(
        string kind, string subject, string party, string dueDate, string dueRule, string quote, string clause,
        string description = "", string reason = "", string confidence = "high") =>
        new()
        {
            ["kind"] = kind,
            ["subject"] = subject,
            ["description"] = description,
            ["party"] = party,
            ["due_date"] = dueDate,
            ["due_rule"] = dueRule,
            ["quote"] = quote,
            ["clause"] = clause,
            ["reason"] = reason,
            ["confidence"] = confidence,
        };

    /// <summary>A well-formed answer: a payment with a rule, a notice with a rule, a deadline with a stated date and a plain obligation, all with quotes that are in the text.</summary>
    private static List<Dictionary<string, object?>> GoodProposals() =>
    [
        Proposal("payment", "Pay each invoice", "Customer", "", "within thirty (30) days after receipt", PayQuote, "4.1"),
        Proposal("notice", "Give notice of non-renewal", "Either party", "", "not less than ninety (90) days before the end of the term", NoticeQuote, "12.3", description: "Written notice that the Agreement will not renew."),
        Proposal("deadline", "Deliver the Report", "Supplier", "2026-03-31", "", DeliverQuote, "15", description: "Delivery of the Report.", reason: "A stated date."),
        Proposal("obligation", "Keep information confidential", "Recipient", "", "", ConfidentialQuote, "16", confidence: "medium"),
    ];

    private static string Answer(IEnumerable<Dictionary<string, object?>> proposals) => JsonSerializer.Serialize(new { proposals });

    private static string Faulty(string fault)
    {
        var good = GoodProposals();
        switch (fault)
        {
            case "unknown-kind":
                good[0]["kind"] = "milestone";
                break;
            case "kind-wrong-case":
                good[0]["kind"] = "Payment";
                break;
            case "unknown-confidence":
                good[0]["confidence"] = "certain";
                break;
            case "confidence-wrong-case":
                good[0]["confidence"] = "High";
                break;
            case "long-subject":
                good[0]["subject"] = new string('s', AgreementObligationsLimits.MaxSubjectChars + 1);
                break;
            case "empty-subject":
                good[0]["subject"] = "  ";
                break;
            case "multi-line-subject":
                good[0]["subject"] = "Pay\neach invoice";
                break;
            case "long-description":
                good[0]["description"] = new string('d', AgreementObligationsLimits.MaxDescriptionChars + 1);
                break;
            case "long-party":
                good[0]["party"] = new string('p', AgreementObligationsLimits.MaxPartyChars + 1);
                break;
            case "long-due-rule":
                good[0]["due_rule"] = new string('r', AgreementObligationsLimits.MaxDueRuleChars + 1);
                break;
            case "multi-line-due-rule":
                good[0]["due_rule"] = "within thirty\n(30) days";
                break;
            case "empty-quote":
                good[0]["quote"] = " ";
                break;
            case "long-quote":
                good[0]["quote"] = new string('q', AgreementObligationsLimits.MaxQuoteChars + 1);
                break;
            case "long-clause":
                good[0]["clause"] = new string('1', AgreementObligationsLimits.MaxClauseChars + 1);
                break;
            case "long-reason":
                good[0]["reason"] = new string('n', AgreementObligationsLimits.MaxReasonChars + 1);
                break;
            case "due-date-not-a-string":
                good[0]["due_date"] = 20260331;
                break;
            case "extra-member":
                good[0]["priority"] = "high";
                break;
            case "missing-member":
                good[0].Remove("reason");
                break;
            case "proposal-not-an-object":
                return "{\"proposals\":[\"x\"]}";
            case "extra-top-level":
                return JsonSerializer.Serialize(new { proposals = good, note = "x" });
            case "no-proposals-member":
                return "{}";
            case "proposals-not-an-array":
                return "{\"proposals\":{}}";
            case "not-an-object":
                return "[]";
        }

        return JsonSerializer.Serialize(new { proposals = good });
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
