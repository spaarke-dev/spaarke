using Spaarke.Rules.Model;
using Spaarke.Rules.SignalMap;
using Xunit;
using static Spaarke.Rules.Tests.SignalMap.SignalTestData;

namespace Spaarke.Rules.Tests.SignalMap;

/// <summary>Task 115: title matching is a normalised whole-phrase match, never fuzzy (project constraint; design 9.0).</summary>
public class SignalPhraseTests
{
    private const string Authored = "Notice of Allowance and Fee(s) Due";

    [Theory(DisplayName = "FR-29: case, whitespace and typographic punctuation are folded for a title phrase")]
    [InlineData("Notice of Allowance and Fee(s) Due")]
    [InlineData("NOTICE OF ALLOWANCE AND FEE(S) DUE")]
    [InlineData("notice of allowance and fee(s) due")]
    [InlineData("  Notice   of\tAllowance\r\nand  Fee(s)   Due  ")]
    [InlineData("Notice of Allowance and Fee(s) Due")]
    [InlineData("Notice of Allow​ance and Fee(s) Due")]
    public void FoldedTitleMatches(string title)
    {
        var resolver = Resolver(Entry("US-PAT-0001", Authored, action: "US.PAT.NOA.MAILED", kind: SignalMapKind.TitlePhrase, mode: SignalMapMatchMode.Phrase));

        var result = resolver.Resolve(Title(title));

        Assert.Equal("US.PAT.NOA.MAILED", result.ActionTypeCode);
        Assert.Equal(SignalConfidence.Exact, result.Confidence);
    }

    [Fact(DisplayName = "FR-29: curly apostrophes and en or em dashes fold to their ASCII forms on both sides")]
    public void TypographicPunctuationFolds()
    {
        var resolver = Resolver(
            Entry("US-TM-0001", "Examiner's Amendment", action: "EXAMINERS", kind: SignalMapKind.TitlePhrase, offices: ["US"], ipTypes: [ContentIpType.Trademark]),
            Entry("US-TM-0002", "Office Action – Final", action: "FINAL", kind: SignalMapKind.TitlePhrase, offices: ["US"], ipTypes: [ContentIpType.Trademark]));

        Assert.Equal("EXAMINERS", resolver.Resolve(Title("Examiner’s Amendment", ipType: ContentIpType.Trademark)).ActionTypeCode);
        Assert.Equal("FINAL", resolver.Resolve(Title("Office Action - Final", ipType: ContentIpType.Trademark)).ActionTypeCode);
        Assert.Equal("FINAL", resolver.Resolve(Title("Office Action — Final", ipType: ContentIpType.Trademark)).ActionTypeCode);
    }

    [Fact(DisplayName = "FR-29: an exact-mode title entry is matched as a normalised phrase too")]
    public void ExactModeTitleIsAlsoFolded()
    {
        var resolver = Resolver(Entry("US-TM-0001", "Examiner's Amendment", action: "EXAMINERS", kind: SignalMapKind.TitlePhrase, mode: SignalMapMatchMode.Exact));

        Assert.Equal("EXAMINERS", resolver.Resolve(Title("EXAMINER'S   AMENDMENT")).ActionTypeCode);
    }

    [Theory(DisplayName = "FR-29 negative: a title is matched as a whole phrase, never by containment, a missing word or a typo (that is the AI layer)")]
    [InlineData("Notice of Allowance and Fee(s) Due - Withdrawn")]
    [InlineData("Re: Notice of Allowance and Fee(s) Due")]
    [InlineData("Notice of Allowance and Fees Due")]
    [InlineData("Notice of Allowence and Fee(s) Due")]
    [InlineData("Notice of Allowance")]
    [InlineData("Notice of Allowance and Fee(s)Due")]
    public void NearMissTitleDoesNotMatch(string title)
    {
        var resolver = Resolver(Entry("US-PAT-0001", Authored, action: "US.PAT.NOA.MAILED", kind: SignalMapKind.TitlePhrase));

        var result = resolver.Resolve(Title(title));

        Assert.False(result.IsResolved);
        Assert.True(Has(result, "NO-MATCH"));
    }

    [Fact(DisplayName = "FR-29: a title entry's text is folded the same way as the signal (extra spaces and case as authored)")]
    public void AuthoredEntryTextIsFolded()
    {
        var resolver = Resolver(Entry("US-PAT-0001", "  NOTICE   of ALLOWANCE ", action: "A", kind: SignalMapKind.TitlePhrase));

        Assert.True(resolver.Resolve(Title("Notice of Allowance")).IsResolved);
    }
}
