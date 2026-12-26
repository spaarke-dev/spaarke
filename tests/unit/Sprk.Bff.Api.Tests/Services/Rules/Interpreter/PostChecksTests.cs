using System.Text.Json;
using FluentAssertions;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Services.Rules.Intake.Interpreter;
using Xunit;
using static Sprk.Bff.Api.Tests.Services.Rules.Extraction.DocketExtractionTestSupport;
using static Sprk.Bff.Api.Tests.Services.Rules.Interpreter.InterpreterTestSupport;

namespace Sprk.Bff.Api.Tests.Services.Rules.Interpreter;

/// <summary>
/// Task 508 (FR-33): each deterministic check, alone. Every case starts from the answer that passes them all at a perfect score, changes one
/// thing, and must fail exactly that check and turn red.
/// </summary>
public class PostChecksTests
{
    private static void FailsOnly(DocketInterpretationResult result, string check)
    {
        result.FailedChecks.Should().Equal(check);
        result.Band.Should().Be(ConfidenceBand.Red);
    }

    [Fact]
    public void AnAnswerThatPassesEveryCheck_IsYellow_WithItsVerifiedFieldsAndSpans()
    {
        var result = Decide(Answer());

        result.FailedChecks.Should().BeEmpty();
        result.Band.Should().Be(ConfidenceBand.Yellow);
        result.ActionTypeCode.Should().Be(Code);
        Body[result.ActionTypeSpan!.Start..result.ActionTypeSpan.End].Should().Be(Quote);
        result.Fields.Select(f => f.Name).Should().Equal("baseDate", "assetNumber", "responsePeriod", "statutoryMax");
    }

    [Theory]
    [InlineData("actionTypeQuote")]
    [InlineData("baseDateQuote")]
    [InlineData("assetNumberQuote")]
    public void AQuoteThatIsNotInTheSource_IsRed(string field)
    {
        var result = Decide(Answer((field, "a passage the notice does not print")));

        result.FailedChecks.Should().Contain(PostCheckCodes.QuoteNotInSource);
        result.Band.Should().Be(ConfidenceBand.Red);
    }

    [Fact]
    public void AFactQuoteThatIsNotInTheSource_IsRed_EvenWhenTheFactIsOptional()
    {
        var answer = Answer(("facts", new System.Text.Json.Nodes.JsonArray(
            FactList("responsePeriod", "P3M", "within three (3) months of January 19, 2026")[0]!.DeepClone(),
            FactList("statutoryMax", "P6M", "six months, as amended")[0]!.DeepClone())));

        FailsOnly(Decide(answer), PostCheckCodes.QuoteNotInSource);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData(null)]
    public void AnActionTypeWithoutAQuote_IsRed(string? quote) =>
        FailsOnly(Decide(Answer(("actionTypeQuote", quote))), PostCheckCodes.QuoteMissing);

    [Fact]
    public void AQuoteJoinedFromTwoParts_IsRed() =>
        FailsOnly(Decide(Answer(("actionTypeQuote", "patent office\nHello,"))), PostCheckCodes.QuoteNotInSource);

    [Theory]
    [InlineData("actionTypeQuote")]
    [InlineData("baseDateQuote")]
    public void AnActionTypeOrDateQuoteThatIsInTwoParts_IsRed(string field) =>
        FailsOnly(Decide(Answer(), Repeated(Answer().GetProperty(field).GetString()!)), PostCheckCodes.QuoteInSeveralParts);

    [Fact]
    public void AFactQuoteThatIsInTwoParts_IsRed() =>
        FailsOnly(Decide(Answer(), Repeated(Answer().GetProperty("facts")[0].GetProperty("quote").GetString()!)), PostCheckCodes.QuoteInSeveralParts);

    [Fact]
    public void AnAssetNumberThatIsInTwoParts_IsYellow_AndKeepsItsFirstPlace()
    {
        var number = Answer().GetProperty("assetNumberQuote").GetString()!;

        var result = Decide(Answer(), Repeated(number));

        result.FailedChecks.Should().BeEmpty();
        result.Band.Should().Be(ConfidenceBand.Yellow);
        result.Fields.Single(f => f.Name == "assetNumber").Span.Should().Be(new DocketSourceSpan(0, "email.subject", "FW: ".Length, "FW: ".Length + number.Length));
    }

    [Fact]
    public void AnActionTypeQuoteInTheSubjectAndTheAttachmentThatHoldsTheDate_IsYellowAtMost_AndPointsAtTheAttachment()
    {
        var result = Decide(Answer(), Email($"FW: {Quote}", "Please see the attached notice.", ("attachment.0", "Cover sheet"), ("attachment.1", Body)));

        result.FailedChecks.Should().BeEmpty();
        result.Band.Should().Be(ConfidenceBand.Yellow, "even at a perfect score");
        var start = Body.IndexOf(Quote, StringComparison.Ordinal);
        result.ActionTypeSpan.Should().Be(new DocketSourceSpan(3, "attachment.1", start, start + Quote.Length));
    }

    [Fact]
    public void ThatRepeat_WithTheDateInTheBody_IsRed() =>
        FailsOnly(Decide(Answer(), Email($"FW: {Quote}", Body.Replace(Quote, ""), ("attachment.0", Quote))), PostCheckCodes.QuoteInSeveralParts);

    [Fact]
    public void ThatRepeat_WithTheDateInAnotherAttachment_IsRed() =>
        FailsOnly(
            Decide(Answer(), Email($"FW: {Quote}", "", ("attachment.0", Quote), ("attachment.1", Body.Replace(Quote, "")))), PostCheckCodes.QuoteInSeveralParts);

    [Fact]
    public void ThatRepeat_WithTheDateInTheSubjectToo_IsRed() =>
        FailsOnly(
            Decide(Answer(), Email($"FW: {Quote} {Answer().GetProperty("baseDateQuote").GetString()}", "", ("attachment.0", Body))), PostCheckCodes.QuoteInSeveralParts);

    [Fact]
    public void ThatRepeat_InASecondAttachment_IsRed() =>
        FailsOnly(Decide(Answer(), Email($"FW: {Quote}", "", ("attachment.0", Body), ("attachment.1", Quote))), PostCheckCodes.QuoteInSeveralParts);

    [Theory]
    [InlineData("FW: ")]
    [InlineData("FW: " + Quote)]
    public void ThatRepeat_InTheBody_IsRed(string subject) =>
        FailsOnly(Decide(Answer(), Email(subject, Quote, ("attachment.0", Body))), PostCheckCodes.QuoteInSeveralParts);

    [Fact]
    public void ThatRepeat_InAPartThatIsNoAttachment_IsRed() =>
        FailsOnly(Decide(Answer(), Email($"FW: {Quote}", "", ("document", Body))), PostCheckCodes.QuoteInSeveralParts);

    private static DocketInterpretationRequest Email(string subject, string body, params (string Name, string Text)[] others) => Item() with
    {
        Parts = [new("email.subject", subject), new("email.body", body), .. others.Select(o => new DocketSourcePart(o.Name, o.Text))],
    };

    /// <summary>The item with a passage of its body repeated in its subject, which comes first.</summary>
    private static DocketInterpretationRequest Repeated(string passage) =>
        Item() with { Parts = [new DocketSourcePart("email.subject", $"FW: {passage}"), new DocketSourcePart("email.body", Body)] };

    [Theory]
    [InlineData("Appl. No. 18/400,775.", true)]
    [InlineData("No. 18400775 of 2026", true)]
    [InlineData("no. us18/400,775b2, page 3", true)]
    [InlineData("18/400,775, 18/400,776", true)]
    [InlineData("18/400,7751", false)]
    [InlineData("118/400,775", false)]
    [InlineData("18/400,775,123", false)]
    [InlineData("PCT/18/400,775", true)]
    [InlineData("2/18/400,775", false)]
    [InlineData("18/400,7751 and 18/400,775", true)] // A longer number does not hide the whole one.
    public void ANumber_CountsAsPrinted_OnlyAsAWholeNumber(string text, bool printed) =>
        PostChecks.IsPrinted([new DocketSourcePart("email.body", text)], "18/400,775").Should().Be(printed);

    [Theory]
    [InlineData("US.PAT.OA.INVENTED")]
    [InlineData("us.pat.oa.nonfinal.mailed")]
    [InlineData(Code + " ")]
    [InlineData("none")]
    public void ACodeThatIsNotInTheCatalogList_IsRed_AndIsNotReturned(string code)
    {
        var result = Decide(Answer(("actionTypeCode", code)));

        FailsOnly(result, PostCheckCodes.CodeNotInCatalog);
        result.Outcome.Should().Be(DocketInterpretationOutcome.Unresolved);
        result.ActionTypeCode.Should().BeNull();
    }

    [Theory]
    [InlineData("2026-01-20", true)]
    [InlineData("2026-01-19", true)] // The day of receipt itself.
    [InlineData("2026-01-18", false)] // The office's date is after receipt.
    [InlineData("2027-01-19", true)] // 365 days old.
    [InlineData("2027-01-20", false)]
    public void TheBaseDate_IsOnOrBeforeReceipt_AndNotTooOld(string receivedOn, bool plausible)
    {
        var result = Decide(Answer(), Item() with { ReceivedOn = DateOnly.Parse(receivedOn, System.Globalization.CultureInfo.InvariantCulture) });

        if (plausible)
        {
            result.FailedChecks.Should().BeEmpty();
        }
        else
        {
            FailsOnly(result, PostCheckCodes.DateImplausible);
        }
    }

    [Theory]
    [InlineData("2026-02-30")]
    [InlineData("19 January 2026")]
    [InlineData("2026-01-20")] // A real date the quote does not print.
    public void ABaseDateThatDoesNotParseOrRestateItsQuote_IsRed(string value)
    {
        var result = Decide(Answer(("baseDateValue", value)));

        result.FailedChecks.Should().Equal(PostCheckCodes.ValueInvalid, PostCheckCodes.RequiredMissing);
        result.Band.Should().Be(ConfidenceBand.Red);
    }

    [Fact]
    public void ADateFactDecadesAway_IsRed()
    {
        var request = Item(null, new DocketFactDeclaration("priorityDate", DocketFactType.Date, Required: false));
        request = request with { Parts = [.. request.Parts, new DocketSourcePart("attachment.0", "Priority date: May 4, 1926")] };

        FailsOnly(Decide(Answer(("facts", FactList("priorityDate", "1926-05-04", "Priority date: May 4, 1926"))), request), PostCheckCodes.DateImplausible);
    }

    [Theory]
    [InlineData("applicationNumber", "18/400,777")]
    [InlineData("applicationNumber", "17/755,42")]
    public void ANumberThatIsNotTheRights_IsRed(string kind, string number) =>
        FailsOnly(Decide(Answer(), Item(Right() with { Numbers = [new DocketRightNumber(kind, number)] })), PostCheckCodes.NumberNotOfRight);

    [Fact]
    public void ANumberOfAnotherKind_IsRed()
    {
        // The right holds the same digits, but as a patent number; the notice prints them as an application number.
        var right = Right() with { Numbers = [new DocketRightNumber("applicationNumber", "18/400,777"), new DocketRightNumber("patentNumber", "17755427")] };

        FailsOnly(Decide(Answer(), Item(right)), PostCheckCodes.NumberNotOfRight);
    }

    [Fact]
    public void ARightWithoutNumbers_IsRed() =>
        FailsOnly(Decide(Answer(), Item(Right() with { Numbers = [] })), PostCheckCodes.NumberNotOfRight);

    [Fact]
    public void AMissingRequiredFact_IsRed() =>
        FailsOnly(Decide(Answer(("facts", new System.Text.Json.Nodes.JsonArray()))), PostCheckCodes.RequiredMissing);

    [Fact]
    public void AnUndeclaredFact_IsRed()
    {
        var facts = JsonSerializer.SerializeToNode(Answer().GetProperty("facts"))!.AsArray();
        facts.Add(FactList("claims", "1-6", "Claims 1-6")[0]!.DeepClone());

        FailsOnly(Decide(Answer(("facts", facts))), PostCheckCodes.ValueInvalid);
    }

    [Fact]
    public void AnEmptyProjectedPlan_IsRed() =>
        FailsOnly(Decide(Answer(), Item(Right() with { HasProjectedPlan = false, ExpectedNextCodes = [] })), PostCheckCodes.ProjectedPlanEmpty);

    [Fact]
    public void AnActionTheProjectionDoesNotExpect_IsRed() =>
        FailsOnly(Decide(Answer(), Item(Right() with { ExpectedNextCodes = [FinalCode] })), PostCheckCodes.UnexpectedForRight);
}
