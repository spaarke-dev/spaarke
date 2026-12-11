using FluentAssertions;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Rules.Intake.Extraction;
using Xunit;
using static Sprk.Bff.Api.Tests.Services.Rules.Extraction.DocketExtractionTestSupport;

namespace Sprk.Bff.Api.Tests.Services.Rules.Extraction;

/// <summary>
/// Task 506 (FR-32, design 9.0a step 4): the deterministic grounding check. A value is returned only with a span its quote occupies
/// verbatim in the source; everything else is dropped with a reason.
/// </summary>
public class DocketSpanVerifierTests
{
    private static DocketProposedValue BaseDate(string value = "2026-01-19", string? kind = "mailDate", string? quote = "Mail Date: January 19, 2026") =>
        new(DocketExtractionFields.BaseDate, [value], kind, quote);

    private static DocketProposedValue Number(string value = "17755427", string? kind = "applicationNumber", string? quote = "Application No.: 17/755,427") =>
        new(DocketExtractionFields.AssetNumber, [value], kind, quote);

    private static DocketProposedValue Fact(string name, string? quote, params string[] values) => new(name, values, null, quote);

    private static DocketExtractionResult Verify(
        DocketExtractionProposal proposal, DocketActionTypeDescriptor? type = null, IReadOnlyList<string>? numberKinds = null) =>
        DocketSpanVerifier.Verify(Parts(), type ?? ActionType(), proposal, numberKinds);

    private static DocketExtractionResult VerifyOne(DocketFactType type, string quote, string value, string text) =>
        DocketSpanVerifier.Verify(
            [new DocketSourcePart("document", text)],
            ActionType(new DocketFactDeclaration("fact", type, false)),
            new DocketExtractionProposal(null, null, [Fact("fact", quote, value)]));

    [Fact]
    public void AllGrounded_IsComplete_WithSpansThatSliceToTheQuote()
    {
        var result = Verify(new DocketExtractionProposal(BaseDate(), Number(),
            [Fact("responsePeriod", "within three (3) months of January 19, 2026", "P3M")]));

        result.Outcome.Should().Be(DocketExtractionOutcome.Complete);
        result.Rejected.Should().BeEmpty();
        result.Missing.Should().BeEmpty();
        result.Fields.Select(f => f.Name).Should().Equal(DocketExtractionFields.BaseDate, DocketExtractionFields.AssetNumber, "responsePeriod");

        var parts = Parts();
        foreach (var field in result.Fields)
        {
            var text = parts[field.Span.PartIndex].Text;
            field.Span.PartName.Should().Be(parts[field.Span.PartIndex].Name);
            text[field.Span.Start..field.Span.End].Should().NotBeEmpty();
        }

        var date = result.Find(DocketExtractionFields.BaseDate)!;
        parts[date.Span.PartIndex].Text[date.Span.Start..date.Span.End].Should().Be("Mail Date: January 19, 2026");
        date.Qualifier.Should().Be("mailDate");
        date.Confidence.Should().BeNull("no calibrated score exists before task 509; the model's self-report is never used");
    }

    [Fact]
    public void AFieldWhoseQuoteIsAbsentFromTheSource_IsDropped_AndNotReturned()
    {
        var result = Verify(new DocketExtractionProposal(BaseDate(), Number(),
            [Fact("responsePeriod", "within 3 months of the mail date", "P3M")]));

        result.Fields.Should().NotContain(f => f.Name == "responsePeriod");
        result.Rejected.Should().ContainSingle().Which.Should().Be(new DocketFieldRejection("responsePeriod", DocketRejectionReason.QuoteNotInSource));
        result.Missing.Should().Equal("responsePeriod");
        result.Outcome.Should().Be(DocketExtractionOutcome.Incomplete);
    }

    [Fact]
    public void AnOcrCorrectedQuote_IsRejected_AsNotInSource()
    {
        var parts = new[] { new DocketSourcePart("document", "Mail Date: January 19, 2026. Pay tl1e 3.5 year fee.") };
        var type = ActionType(new DocketFactDeclaration("feeStage", DocketFactType.Code, false, ["3.5", "7.5", "11.5"]));

        var result = DocketSpanVerifier.Verify(parts, type, new DocketExtractionProposal(null, null,
            [Fact("feeStage", "Pay the 3.5 year fee.", "3.5")]));

        result.Rejected.Should().Equal(new DocketFieldRejection("feeStage", DocketRejectionReason.QuoteNotInSource));
        result.Fields.Should().BeEmpty();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void AValueWithoutAQuote_IsDropped(string? quote)
    {
        var result = Verify(new DocketExtractionProposal(BaseDate(quote: quote), Number(), []));

        result.Rejected.Should().Equal(new DocketFieldRejection(DocketExtractionFields.BaseDate, DocketRejectionReason.MissingQuote));
        result.Missing.Should().Contain(DocketExtractionFields.BaseDate);
    }

    [Fact]
    public void AnUndeclaredFact_IsDropped()
    {
        var result = Verify(new DocketExtractionProposal(BaseDate(), Number(),
            [Fact("claimsRejected", "Claims 1-6 are refused.", "1-6")]));

        result.Rejected.Should().Equal(new DocketFieldRejection("claimsRejected", DocketRejectionReason.UndeclaredField));
    }

    [Fact]
    public void ADuplicateFactWithTheSameValue_KeepsTheFirstVerifiedEntry()
    {
        var result = Verify(new DocketExtractionProposal(BaseDate(), Number(),
        [
            Fact("responsePeriod", "within three (3) months of January 19, 2026", "P3M"),
            Fact("responsePeriod", "within three (3) months", "P3M"),
        ]));

        result.Fields.Where(f => f.Name == "responsePeriod").Should().ContainSingle().Which.Values.Should().Equal("P3M");
        result.Rejected.Should().Equal(new DocketFieldRejection("responsePeriod", DocketRejectionReason.DuplicateField));
        result.Outcome.Should().Be(DocketExtractionOutcome.Complete);
    }

    [Fact]
    public void ADuplicateFactWithAnotherValue_DropsBoth_AndARequiredFactBecomesMissing()
    {
        var result = Verify(new DocketExtractionProposal(BaseDate(), Number(),
        [
            Fact("responsePeriod", "within three (3) months of January 19, 2026", "P3M"),
            Fact("responsePeriod", "no later than six (6) months", "P6M"),
            Fact("responsePeriod", "within three (3) months", "P3M"),
        ]));

        result.Find("responsePeriod").Should().BeNull("two different values for one fact: neither is trusted");
        result.Rejected.Should().Equal(
            new DocketFieldRejection("responsePeriod", DocketRejectionReason.DuplicateField),
            new DocketFieldRejection("responsePeriod", DocketRejectionReason.DuplicateField));
        result.Missing.Should().Equal("responsePeriod");
        result.Outcome.Should().Be(DocketExtractionOutcome.Incomplete);
    }

    [Fact]
    public void AnUndeclaredFactWhoseNameIsNotAFactName_IsRejectedUnderAToken_NeverTheModelsText()
    {
        var result = Verify(new DocketExtractionProposal(BaseDate(), Number(),
            [Fact("Lindenmoor Aerospace Components Ltd", "Claims 1-6 are refused.", "x")]));

        result.Rejected.Should().Equal(new DocketFieldRejection(DocketSpanVerifier.UndeclaredFieldToken, DocketRejectionReason.UndeclaredField));
    }

    [Fact]
    public void ARejectedFirstEntry_DoesNotBlockAVerifiedSecond()
    {
        var result = Verify(new DocketExtractionProposal(BaseDate(), Number(),
        [
            Fact("responsePeriod", "not in the text", "P3M"),
            Fact("responsePeriod", "within three (3) months of January 19, 2026", "P3M"),
        ]));

        result.Find("responsePeriod").Should().NotBeNull();
        result.Rejected.Should().Equal(new DocketFieldRejection("responsePeriod", DocketRejectionReason.QuoteNotInSource));
    }

    [Theory]
    [InlineData(DocketFactType.Date, "2026-1-19")]
    [InlineData(DocketFactType.Date, "2026-02-30")]
    [InlineData(DocketFactType.Date, "January 19, 2026")]
    [InlineData(DocketFactType.Period, "3 months")]
    [InlineData(DocketFactType.Period, "P3M2D")]
    [InlineData(DocketFactType.Period, "P0M")]
    [InlineData(DocketFactType.Integer, "six")]
    [InlineData(DocketFactType.Integer, "-6")]
    [InlineData(DocketFactType.Boolean, "yes")]
    [InlineData(DocketFactType.Code, "SMALL")]
    public void AValueWithoutItsTypesFormat_IsDropped(DocketFactType type, string value)
    {
        var declaration = new DocketFactDeclaration("fact", type, false, type == DocketFactType.Code ? ["LARGE", "MICRO"] : null);

        var result = Verify(new DocketExtractionProposal(null, null, [Fact("fact", "Entity status: SMALL.", value)]), ActionType(declaration));

        result.Rejected.Should().Equal(new DocketFieldRejection("fact", DocketRejectionReason.InvalidValue));
    }

    [Theory]
    [InlineData(DocketFactType.Date, "2026-01-19", "Mail Date: January 19, 2026")]
    [InlineData(DocketFactType.Period, "P3M", "within three (3) months")]
    [InlineData(DocketFactType.Integer, "6", "Claims 1-6 are refused.")]
    [InlineData(DocketFactType.Boolean, "true", "Entity status: SMALL.")]
    [InlineData(DocketFactType.Code, "SMALL", "Entity status: SMALL.")]
    public void AValueWithItsTypesFormat_ThatItsQuoteStates_IsKept(DocketFactType type, string value, string quote)
    {
        var declaration = new DocketFactDeclaration("fact", type, false, type == DocketFactType.Code ? ["SMALL", "LARGE"] : null);

        var result = Verify(new DocketExtractionProposal(null, null, [Fact("fact", quote, value)]), ActionType(declaration));

        result.Find("fact").Should().NotBeNull();
        result.Rejected.Should().BeEmpty();
    }

    // Review F1: a well-formed value with a real quote is not enough; the value must be what the quote prints.
    [Theory]
    [InlineData("2026-01-21", "Mail Date: January 19, 2026")] // the email's sent date, quoting the office date
    [InlineData("2026-01-19", "We received the letter below on January 21, 2026.")]
    [InlineData("2025-01-19", "Mail Date: January 19, 2026")]
    [InlineData("2026-02-19", "Mail Date: January 19, 2026")]
    [InlineData("2026-04-19", "within three (3) months of January 19, 2026")] // a computed due date
    public void ABaseDateItsQuoteDoesNotPrint_IsDropped(string value, string quote)
    {
        var result = Verify(new DocketExtractionProposal(BaseDate(value, quote: quote), Number(), []));

        result.Find(DocketExtractionFields.BaseDate).Should().BeNull();
        result.Rejected.Should().Equal(new DocketFieldRejection(DocketExtractionFields.BaseDate, DocketRejectionReason.InvalidValue));
        result.Outcome.Should().Be(DocketExtractionOutcome.Incomplete);
    }

    [Theory]
    [InlineData("2026-01-19", "Mail Date: January 19, 2026")]
    [InlineData("2026-01-19", "Mail Date: Jan. 19, 2026")]
    [InlineData("2026-09-02", "Date Mailed: Sept 2nd, 2026")]
    [InlineData("2026-01-19", "Notification date: 19 January 2026")]
    [InlineData("2026-01-19", "dated the 19th of January, 2026")]
    [InlineData("2026-03-25", "Mail Date: 03/25/2026")]
    [InlineData("2026-03-04", "Mail Date: 03/04/2026")]
    [InlineData("2026-03-25", "Date: 25.03.2026")]
    [InlineData("2026-01-19", "Transaction date 2026-01-19")]
    [InlineData("2026-01-19", "MAIL DATE:\nJANUARY  19,  2026")]
    public void ADateItsQuotePrints_IsGrounded_InTheFormsOfficesUse(string value, string quote) =>
        VerifyOne(DocketFactType.Date, quote, value, quote).Find("fact").Should().NotBeNull();

    [Theory]
    [InlineData("P6M", "within three (3) months of January 19, 2026")]
    [InlineData("P3M", "no later than six (6) months")]
    [InlineData("P3D", "within three (3) months")]
    [InlineData("P3M", "within thirty-three months")]
    [InlineData("P30D", "within three (3) months")]
    public void APeriodItsQuoteDoesNotState_IsDropped(string value, string quote)
    {
        var result = VerifyOne(DocketFactType.Period, quote, value, quote);

        result.Rejected.Should().Equal(new DocketFieldRejection("fact", DocketRejectionReason.InvalidValue));
    }

    [Theory]
    [InlineData("P3M", "within THREE MONTHS of the mail date")]
    [InlineData("P30D", "within 30 days")]
    [InlineData("P45D", "within forty-five days")]
    [InlineData("P1M", "within a month")]
    [InlineData("P1Y", "within one (1) year")]
    [InlineData("P2W", "two weeks")]
    public void APeriodItsQuoteStates_IsGrounded(string value, string quote) =>
        VerifyOne(DocketFactType.Period, quote, value, quote).Find("fact").Should().NotBeNull();

    [Theory]
    [InlineData("7", "Claims 1-6 are refused.")]
    [InlineData("1", "Claims 10-16 are refused.")]
    public void AnIntegerItsQuoteDoesNotState_IsDropped(string value, string quote) =>
        VerifyOne(DocketFactType.Integer, quote, value, quote).Rejected
            .Should().Equal(new DocketFieldRejection("fact", DocketRejectionReason.InvalidValue));

    [Fact]
    public void AnIntegerInWords_IsGrounded() =>
        VerifyOne(DocketFactType.Integer, "twenty claims", "20", "twenty claims").Find("fact").Should().NotBeNull();

    [Fact]
    public void ACodeFactWithoutAVocabulary_IsDropped()
    {
        var declaration = new DocketFactDeclaration("entitySize", DocketFactType.Code, false);

        var result = Verify(new DocketExtractionProposal(null, null, [Fact("entitySize", "Entity status: SMALL.", "SMALL")]), ActionType(declaration));

        result.Rejected.Should().Equal(new DocketFieldRejection("entitySize", DocketRejectionReason.InvalidValue));
    }

    [Fact]
    public void ACodeList_KeepsSeveralValues_AndASingleValueTypeRefusesTwo()
    {
        var type = ActionType(
            new DocketFactDeclaration("sizes", DocketFactType.CodeList, false, ["SMALL", "LARGE"]),
            new DocketFactDeclaration("period", DocketFactType.Period, false));

        var result = Verify(new DocketExtractionProposal(null, null,
        [
            Fact("sizes", "Entity status: SMALL.", "SMALL", "LARGE"),
            Fact("period", "no later than six (6) months", "P6M", "P3M"),
        ]), type);

        result.Find("sizes")!.Values.Should().Equal("SMALL", "LARGE");
        result.Rejected.Should().Equal(new DocketFieldRejection("period", DocketRejectionReason.InvalidValue));
    }

    [Theory]
    [InlineData("17755428")]
    [InlineData("17/755,427")]
    [InlineData("99999999")]
    [InlineData("1775542")] // review F1: a dropped digit
    [InlineData("755427")]
    [InlineData("17755")]
    [InlineData("No17")]
    [InlineData("Application")]
    [InlineData("ApplicationNo17755427")]
    [InlineData("No17755427")]
    public void ANumberThatIsNotInItsQuote_IsDropped(string number)
    {
        var result = Verify(new DocketExtractionProposal(BaseDate(), Number(number), []));

        result.Rejected.Should().Equal(new DocketFieldRejection(DocketExtractionFields.AssetNumber, DocketRejectionReason.InvalidValue));
    }

    [Theory]
    [InlineData("17755427", "Application No.: 17/755,427")]
    [InlineData("17755427", "APPLICATION NO. 17 755 427")]
    [InlineData("PCTUS2023012345", "International Application No. PCT/US2023/012345")]
    [InlineData("EP4123456", "European patent application EP 4 123 456")]
    public void ANumberEqualToWholeRunsOfItsQuote_IsGrounded(string number, string quote)
    {
        var result = DocketSpanVerifier.Verify([new DocketSourcePart("document", quote)], ActionType(),
            new DocketExtractionProposal(null, Number(number, quote: quote), []));

        result.Find(DocketExtractionFields.AssetNumber)!.Values.Should().Equal(number);
    }

    [Fact]
    public void ANumberOfAKindTheCallerDidNotAllow_IsDropped()
    {
        var rejected = Verify(new DocketExtractionProposal(BaseDate(), Number(kind: "registrationNumber"), []), numberKinds: ["applicationNumber"]);
        var allowed = Verify(new DocketExtractionProposal(BaseDate(), Number(kind: "applicationNumber"), []), numberKinds: ["applicationNumber"]);
        var anyKind = Verify(new DocketExtractionProposal(BaseDate(), Number(kind: "registrationNumber"), []));

        rejected.Rejected.Should().Equal(new DocketFieldRejection(DocketExtractionFields.AssetNumber, DocketRejectionReason.InvalidValue));
        allowed.Find(DocketExtractionFields.AssetNumber).Should().NotBeNull();
        anyKind.Find(DocketExtractionFields.AssetNumber).Should().NotBeNull("no number kinds given means any kind");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("NONE")]
    [InlineData("dueDate")]
    public void ABaseDateWithoutAnOfficeDateKind_IsDropped(string? kind)
    {
        var result = Verify(new DocketExtractionProposal(BaseDate(kind: kind), Number(), []));

        result.Rejected.Should().Equal(new DocketFieldRejection(DocketExtractionFields.BaseDate, DocketRejectionReason.InvalidValue));
    }

    [Fact]
    public void AnEmptyProposal_IsIncomplete_WithEveryRequiredFieldMissing_AndNoRejections()
    {
        var result = Verify(new DocketExtractionProposal(null, null, [Fact("statutoryMax", "x")]));

        result.Outcome.Should().Be(DocketExtractionOutcome.Incomplete);
        result.IsLowConfidence.Should().BeTrue();
        result.Fields.Should().BeEmpty();
        result.Rejected.Should().BeEmpty("an omitted value is missing, not rejected");
        result.Missing.Should().Equal(DocketExtractionFields.BaseDate, DocketExtractionFields.AssetNumber, "responsePeriod");
    }

    [Fact]
    public void AnOptionalFactMissing_StillCompletes()
    {
        var result = Verify(new DocketExtractionProposal(BaseDate(), Number(),
            [Fact("responsePeriod", "within three (3) months of January 19, 2026", "P3M")]));

        result.Find("statutoryMax").Should().BeNull();
        result.Outcome.Should().Be(DocketExtractionOutcome.Complete);
        result.IsLowConfidence.Should().BeFalse();
    }

    [Fact]
    public void FindSpan_ReturnsTheFirstOccurrenceInPartOrder()
    {
        var parts = new[] { new DocketSourcePart("a", "no match"), new DocketSourcePart("b", "x 17/755,427 y 17/755,427") };

        var span = DocketSpanVerifier.FindSpan(parts, "17/755,427");

        span.Should().Be(new DocketSourceSpan(1, "b", 2, 12));
        span!.Length.Should().Be(10);
    }

    [Fact]
    public void FindSpan_IsOrdinal_CaseSensitive_AndNullSafe()
    {
        var parts = new[] { new DocketSourcePart("a", null!), new DocketSourcePart("b", "Mail Date") };

        DocketSpanVerifier.FindSpan(parts, "mail date").Should().BeNull();
        DocketSpanVerifier.FindSpan(parts, "Mail Date").Should().NotBeNull();
        DocketSpanVerifier.FindSpan(parts, null).Should().BeNull();
    }
}
