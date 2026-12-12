using Spaarke.Rules.Model;
using Spaarke.Rules.SignalMap;
using Xunit;
using static Spaarke.Rules.Tests.SignalMap.SignalTestData;

namespace Spaarke.Rules.Tests.SignalMap;

/// <summary>
/// Task 115 (spec FR-29, D-DK-29, design 9.0): the precedence chain code, then form, then title; the matchers; scope and effective
/// dates; trust; and an unmatched signal is Unresolved.
/// </summary>
public class SignalMapResolverTests
{
    // ── Precedence ────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "FR-29: a code match beats a title match")]
    public void CodeBeatsTitle()
    {
        var resolver = Resolver(
            Entry("US-PAT-0001", "CTNF", action: "US.PAT.OA.NONFINAL.MAILED"),
            Entry("US-PAT-0002", "Notice of Allowance", action: "US.PAT.NOA.MAILED", kind: SignalMapKind.TitlePhrase));

        var result = resolver.Resolve(new("US", Day, Code: "CTNF", Title: "Notice of Allowance"));

        Assert.True(result.IsResolved);
        Assert.Equal("US.PAT.OA.NONFINAL.MAILED", result.ActionTypeCode);
        Assert.Equal("US-PAT-0001", result.Entry!.Id);
        Assert.False(result.IsAmbiguous);
    }

    [Fact(DisplayName = "FR-29: a form match beats a title match")]
    public void FormBeatsTitle()
    {
        var resolver = Resolver(
            Entry("PCT-0001", "PCT/ISA/210", action: "WO.PAT.SEARCHREPORT.ISSUED", kind: SignalMapKind.FormNumber, offices: ["WO"]),
            Entry("PCT-0002", "International Search Report", action: "WO.PAT.OTHER", kind: SignalMapKind.TitlePhrase, offices: ["WO"]));

        var result = resolver.Resolve(new("WO", Day, FormNumber: "PCT/ISA/210", Title: "International Search Report"));

        Assert.Equal("WO.PAT.SEARCHREPORT.ISSUED", result.ActionTypeCode);
        Assert.Equal(SignalConfidence.Exact, result.Confidence);
    }

    [Fact(DisplayName = "FR-29: with no code or form the title phrase decides")]
    public void TitleDecidesWhenNothingElseMatches()
    {
        var resolver = Resolver(
            Entry("US-PAT-0001", "CTNF", action: "US.PAT.OA.NONFINAL.MAILED"),
            Entry("US-PAT-0002", "Notice of Allowance", action: "US.PAT.NOA.MAILED", kind: SignalMapKind.TitlePhrase));

        var result = resolver.Resolve(new("US", Day, Code: "UNKNOWN", Title: "Notice of Allowance"));

        Assert.Equal("US.PAT.NOA.MAILED", result.ActionTypeCode);
    }

    [Fact(DisplayName = "FR-29: a structured code beats a document code, and a code beats a form, whatever the order of the maps")]
    public void TierOrderHolds()
    {
        var structured = Entry("A-0001", "X1", action: "TIER.STRUCTURED", precedence: SignalMapPrecedence.StructuredCode);
        var document = Entry("A-0002", "X1", action: "TIER.DOCUMENT", precedence: SignalMapPrecedence.DocumentCode);
        var form = Entry("A-0003", "FORM-1", action: "TIER.FORM", kind: SignalMapKind.FormNumber);

        foreach (var entries in new[] { new[] { structured, document, form }, new[] { form, document, structured } })
        {
            var resolver = Resolver(entries);

            Assert.Equal("TIER.STRUCTURED", resolver.Resolve(new("US", Day, Code: "X1", FormNumber: "FORM-1")).ActionTypeCode);
            Assert.Equal("TIER.FORM", resolver.Resolve(new("US", Day, FormNumber: "FORM-1")).ActionTypeCode);
        }
    }

    [Fact(DisplayName = "FR-29: a lower tier does not override the winner and is not reported as a conflict")]
    public void LowerTierDisagreementIsNotAmbiguity()
    {
        var resolver = Resolver(
            Entry("US-PAT-0001", "CTNF", action: "A.CODE"),
            Entry("US-PAT-0002", "Some Title", action: "B.TITLE", kind: SignalMapKind.TitlePhrase));

        var result = resolver.Resolve(new("US", Day, Code: "CTNF", Title: "Some Title"));

        Assert.False(result.IsAmbiguous);
        Assert.Empty(result.AlternativeEntryIds);
        Assert.Empty(result.Diagnostics);
    }

    // ── Unresolved ────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "FR-29 negative: an unmatched signal returns Unresolved with NO-MATCH")]
    public void UnmatchedSignalIsUnresolved()
    {
        var resolver = Resolver(Entry("US-PAT-0001", "CTNF"));

        var result = resolver.Resolve(Code("ZZZZ"));

        Assert.False(result.IsResolved);
        Assert.Equal(SignalResolutionStatus.Unresolved, result.Status);
        Assert.Null(result.Entry);
        Assert.Null(result.ActionTypeCode);
        Assert.Null(result.Confidence);
        Assert.Equal(SignalMapTrust.Red, result.Trust);
        Assert.True(Has(result, "NO-MATCH"));
    }

    [Fact(DisplayName = "FR-29 negative: a signal with no code, form, title or fingerprint is Unresolved (NO-SIGNAL)")]
    public void EmptySignalIsUnresolved()
    {
        var resolver = Resolver(Entry("US-PAT-0001", "CTNF"));

        var result = resolver.Resolve(new("US", Day, Code: "  ", Title: ""));

        Assert.False(result.IsResolved);
        Assert.True(Has(result, "NO-SIGNAL"));
    }

    [Fact(DisplayName = "FR-29 negative: a signal with no office is Unresolved (OFFICE-REQUIRED), not an exception")]
    public void MissingOfficeIsUnresolved()
    {
        var resolver = Resolver(Entry("US-PAT-0001", "CTNF"));

        var result = resolver.Resolve(Code("CTNF", office: " "));

        Assert.False(result.IsResolved);
        Assert.True(Has(result, "OFFICE-REQUIRED"));
    }

    [Fact(DisplayName = "FR-29 negative: an empty resolver resolves nothing")]
    public void EmptyResolverResolvesNothing()
    {
        var result = new SignalMapResolver([]).Resolve(Code("CTNF"));

        Assert.False(result.IsResolved);
    }

    // ── Matchers ──────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "FR-29: an exact code matches the whole value, case-sensitively, after trimming the signal")]
    public void ExactCodeMatchesWholeValue()
    {
        var resolver = Resolver(Entry("US-PAT-0001", "CTNF", action: "A"));

        Assert.Equal("A", resolver.Resolve(Code("  CTNF ")).ActionTypeCode);
        Assert.False(resolver.Resolve(Code("ctnf")).IsResolved);
        Assert.False(resolver.Resolve(Code("CTNF.X")).IsResolved);
        Assert.False(resolver.Resolve(Code("CTN")).IsResolved);
    }

    [Fact(DisplayName = "FR-29: a prefix entry matches a longer code with Pattern confidence; the exact entry wins when both match")]
    public void PrefixMatchesWithPatternConfidence()
    {
        var resolver = Resolver(
            Entry("US-PAT-0001", "PET.DEC", action: "PREFIX", mode: SignalMapMatchMode.Prefix),
            Entry("US-PAT-0002", "PET.DEC.GRANT", action: "EXACT"));

        var prefixHit = resolver.Resolve(Code("PET.DEC.DENIED"));
        var exactHit = resolver.Resolve(Code("PET.DEC.GRANT"));

        Assert.Equal("PREFIX", prefixHit.ActionTypeCode);
        Assert.Equal(SignalConfidence.Pattern, prefixHit.Confidence);
        Assert.Equal("EXACT", exactHit.ActionTypeCode);
        Assert.Equal(SignalConfidence.Exact, exactHit.Confidence);
        Assert.False(exactHit.IsAmbiguous);
    }

    [Fact(DisplayName = "FR-29: the longer prefix wins over a shorter prefix")]
    public void LongerPrefixWins()
    {
        var resolver = Resolver(
            Entry("US-PAT-0001", "R3", action: "SHORT", mode: SignalMapMatchMode.Prefix),
            Entry("US-PAT-0002", "R3.73", action: "LONG", mode: SignalMapMatchMode.Prefix));

        var result = resolver.Resolve(Code("R3.73.X"));

        Assert.Equal("LONG", result.ActionTypeCode);
        Assert.False(result.IsAmbiguous);
    }

    [Fact(DisplayName = "FR-29: a code kind given by the channel keeps entries of another code kind out")]
    public void CodeKindSeparatesCodeSpaces()
    {
        var resolver = Resolver(
            Entry("US-PAT-0001", "ABN", action: "IFW", kind: SignalMapKind.IfwDocumentCode),
            Entry("US-PAT-0002", "ABN", action: "TXN", kind: SignalMapKind.TransactionCode));

        Assert.Equal("TXN", resolver.Resolve(new("US", Day, Code: "ABN", CodeKind: SignalMapKind.TransactionCode)).ActionTypeCode);
        Assert.Equal("IFW", resolver.Resolve(new("US", Day, Code: "ABN", CodeKind: SignalMapKind.IfwDocumentCode)).ActionTypeCode);
        Assert.True(resolver.Resolve(new("US", Day, Code: "ABN")).IsAmbiguous);
    }

    [Fact(DisplayName = "FR-29: a fingerprint matches only the fingerprint field, never the title")]
    public void FingerprintMatchesItsOwnField()
    {
        var resolver = Resolver(Entry("US-PAT-0001", "TPL-77", action: "FP", kind: SignalMapKind.TemplateFingerprint));

        Assert.Equal("FP", resolver.Resolve(new("US", Day, TemplateFingerprint: "tpl-77")).ActionTypeCode);
        Assert.False(resolver.Resolve(Title("TPL-77")).IsResolved);
    }

    // ── Scope and dates ───────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "FR-29: office, source, IP type and filing type must fit the entry's scope")]
    public void ScopeMustFit()
    {
        var resolver = Resolver(Entry("US-PAT-0001", "CTNF", offices: ["US"], ipTypes: [ContentIpType.Patent, ContentIpType.Design]));

        Assert.True(resolver.Resolve(Code("CTNF", ipType: ContentIpType.Design)).IsResolved);
        Assert.True(resolver.Resolve(Code("CTNF", ipType: null)).IsResolved);
        Assert.True(resolver.Resolve(new("us", Day, Code: "CTNF")).IsResolved);

        var otherOffice = resolver.Resolve(Code("CTNF", office: "EP"));
        Assert.False(otherOffice.IsResolved);
        Assert.True(Has(otherOffice, "ENTRY-OUT-OF-SCOPE"));
        Assert.False(resolver.Resolve(Code("CTNF", ipType: ContentIpType.Trademark)).IsResolved);
        Assert.False(resolver.Resolve(new("US", Day, Source: "USPTO_TRADEMARKS", Code: "CTNF")).IsResolved);
        Assert.True(resolver.Resolve(new("US", Day, Source: "USPTO_PATENTS", Code: "CTNF")).IsResolved);
    }

    [Fact(DisplayName = "FR-29: an ANY-office entry fits every office")]
    public void AnyOfficeFitsEveryOffice()
    {
        var resolver = Resolver(Entry("X-0001", "FORM-9", kind: SignalMapKind.FormNumber, offices: ["ANY"]));

        Assert.True(resolver.Resolve(new("EP", Day, FormNumber: "FORM-9")).IsResolved);
        Assert.True(resolver.Resolve(new("US", Day, FormNumber: "FORM-9")).IsResolved);
    }

    [Fact(DisplayName = "FR-29: an entry that lists filing types needs a signal that names one of them (fail closed)")]
    public void FilingTypeRestrictionFailsClosed()
    {
        var resolver = Resolver(Entry("US-PAT-0001", "CTNF", filingTypes: ["US-UTILITY"]));

        Assert.True(resolver.Resolve(new("US", Day, FilingTypeCode: "US-UTILITY", Code: "CTNF")).IsResolved);
        Assert.False(resolver.Resolve(new("US", Day, FilingTypeCode: "US-DESIGN", Code: "CTNF")).IsResolved);
        Assert.False(resolver.Resolve(Code("CTNF")).IsResolved);
    }

    [Fact(DisplayName = "FR-29: an entry must be in force on the signal date; the end date is inclusive and a retired code stays mapped for history")]
    public void EffectiveWindowIsRespected()
    {
        var resolver = Resolver(Entry("US-PAT-0001", "OLD", action: "OLD.ACTION", from: "2010-01-01", to: "2020-12-31"));

        SignalInput On(string iso) => new("US", Date(iso), Code: "OLD");

        Assert.False(resolver.Resolve(On("2009-12-31")).IsResolved);
        Assert.True(resolver.Resolve(On("2010-01-01")).IsResolved);
        Assert.True(resolver.Resolve(On("2020-12-31")).IsResolved);
        var retired = resolver.Resolve(On("2021-01-01"));
        Assert.False(retired.IsResolved);
        Assert.True(Has(retired, "ENTRY-NOT-IN-FORCE"));
        Assert.Equal("US-PAT-0001", retired.Diagnostics.Single(d => d.Id == "ENTRY-NOT-IN-FORCE").EntryId);
    }

    // ── Trust and fiction ─────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "FR-29: trust is the entry's cap, held to yellow for a title phrase or fingerprint")]
    public void TrustIsCapped()
    {
        var resolver = Resolver(
            Entry("US-PAT-0001", "CTNF", trust: SignalMapTrust.Green),
            Entry("US-PAT-0002", "Hand Built Title", kind: SignalMapKind.TitlePhrase, trust: SignalMapTrust.Green),
            Entry("US-PAT-0003", "FP-1", kind: SignalMapKind.TemplateFingerprint, trust: SignalMapTrust.Green),
            Entry("US-PAT-0004", "RED1", trust: SignalMapTrust.Red));

        Assert.Equal(SignalMapTrust.Green, resolver.Resolve(Code("CTNF")).Trust);
        Assert.Equal(SignalMapTrust.Yellow, resolver.Resolve(Title("Hand Built Title")).Trust);
        Assert.Equal(SignalMapTrust.Yellow, resolver.Resolve(new("US", Day, TemplateFingerprint: "FP-1")).Trust);
        Assert.Equal(SignalMapTrust.Red, resolver.Resolve(Code("RED1")).Trust);
    }

    [Fact(DisplayName = "FR-29: a notification-fiction base date carries its fiction to the result")]
    public void FictionIsCarried()
    {
        var resolver = Resolver(Entry("EP-0001", "R71-3", offices: ["EP"], baseDate: SignalMapBaseDate.NotificationFiction, fiction: "EP-10-DAY-RULE"));

        var result = resolver.Resolve(Code("R71-3", office: "EP"));

        Assert.Equal(SignalMapBaseDate.NotificationFiction, result.Entry!.BaseDate);
        Assert.Equal("EP-10-DAY-RULE", result.Entry.Fiction);
    }

    [Fact(DisplayName = "FR-29: an entry whose fiction does not fit its base date is left out and reported, never matched")]
    public void InconsistentFictionEntryIsLeftOut()
    {
        var missing = Entry("EP-0001", "R71-3", offices: ["EP"], baseDate: SignalMapBaseDate.NotificationFiction, fiction: null);
        var stray = Entry("EP-0002", "R71-4", offices: ["EP"], baseDate: SignalMapBaseDate.MailDate, fiction: "EP-10-DAY-RULE");

        var resolver = Resolver(missing, stray);

        Assert.Equal(["EP-0001", "EP-0002"], resolver.BuildDiagnostics.Where(d => d.Id == "ENTRY-INVALID").Select(d => d.EntryId).Order(StringComparer.Ordinal));
        Assert.False(resolver.Resolve(Code("R71-3", office: "EP")).IsResolved);
        Assert.False(resolver.Resolve(Code("R71-4", office: "EP")).IsResolved);
    }

    [Fact(DisplayName = "FR-29: a match mode that does not fit the signal kind is left out and reported")]
    public void WrongMatchModeEntryIsLeftOut()
    {
        var resolver = Resolver(
            Entry("US-PAT-0001", "CTNF", mode: SignalMapMatchMode.Phrase),
            Entry("US-PAT-0002", "Some Title", kind: SignalMapKind.TitlePhrase, mode: SignalMapMatchMode.Prefix));

        Assert.Equal(2, resolver.BuildDiagnostics.Count(d => d.Id == "ENTRY-INVALID"));
        Assert.False(resolver.Resolve(Code("CTNF")).IsResolved);
    }

    [Fact(DisplayName = "FR-29: a retired status survives: the same code resolves to the newer entry after the cut-over date")]
    public void SameCodeDifferentEditionsByDate()
    {
        var resolver = Resolver(
            Entry("US-PAT-0001", "FORM-5", action: "OLD.ED", from: "2000-01-01", to: "2019-12-31"),
            Entry("US-PAT-0002", "FORM-5", action: "NEW.ED", from: "2020-01-01"));

        Assert.Equal("OLD.ED", resolver.Resolve(new("US", Date("2019-12-31"), Code: "FORM-5")).ActionTypeCode);
        Assert.Equal("NEW.ED", resolver.Resolve(new("US", Date("2020-01-01"), Code: "FORM-5")).ActionTypeCode);
    }
}
