using Spaarke.Rules.Model;
using Spaarke.Rules.SignalMap;
using Spaarke.Rules.Tests.Canonical;
using Xunit;
using static Spaarke.Rules.Tests.SignalMap.SignalTestData;

namespace Spaarke.Rules.Tests.SignalMap;

/// <summary>
/// Task 115, CM-2 (task 102 schema gap): the signal-map schema allows two entries for one signal with overlapping scope and dates.
/// The resolver chooses by a fixed order (see <see cref="SignalMapResolver"/>), and when entries that tie on every rule map to
/// different Action types it says so (ambiguous, red) and still returns one, the same one on every run.
/// </summary>
public class SignalMapTieBreakTests
{
    [Fact(DisplayName = "CM-2: entries that tie on every rule and map to different Actions are ambiguous: lowest id returned, trust red, alternatives listed")]
    public void TiedEntriesWithDifferentActionsAreAmbiguous()
    {
        var resolver = Resolver(
            Entry("US-PAT-0010", "ACPA", action: "ACTION.CONTINUATION_FILED", trust: SignalMapTrust.Yellow),
            Entry("US-PAT-0011", "ACPA", action: "ACTION.RCE_FILED"),
            Entry("US-PAT-0012", "ACPA", action: "ACTION.CPA_FILED"));

        var result = resolver.Resolve(Code("ACPA"));

        Assert.True(result.IsResolved);
        Assert.True(result.IsAmbiguous);
        Assert.Equal("US-PAT-0010", result.Entry!.Id);
        Assert.Equal("ACTION.CONTINUATION_FILED", result.ActionTypeCode);
        Assert.Equal(SignalMapTrust.Red, result.Trust);
        Assert.Equal(["US-PAT-0011", "US-PAT-0012"], result.AlternativeEntryIds);
        var note = Assert.Single(result.Diagnostics);
        Assert.Equal("AMBIGUOUS", note.Id);
    }

    [Fact(DisplayName = "CM-2: the pick does not depend on the order of the entries or maps")]
    public void PickDoesNotDependOnInputOrder()
    {
        var a = Entry("US-PAT-0010", "ACPA", action: "ACTION.ONE");
        var b = Entry("US-PAT-0011", "ACPA", action: "ACTION.TWO");

        var forward = Resolver(a, b).Resolve(Code("ACPA"));
        var backward = Resolver(b, a).Resolve(Code("ACPA"));
        var splitMaps = new SignalMapResolver([Map(b), Map(a)]).Resolve(Code("ACPA"));

        Assert.Equal("US-PAT-0010", forward.Entry!.Id);
        Assert.Equal("US-PAT-0010", backward.Entry!.Id);
        Assert.Equal("US-PAT-0010", splitMaps.Entry!.Id);
        Assert.Equal(["US-PAT-0011"], backward.AlternativeEntryIds);
    }

    [Fact(DisplayName = "CM-2: ids are compared as ordinal text, not as numbers")]
    public void IdsAreComparedAsOrdinalText()
    {
        var resolver = Resolver(
            Entry("US-PAT-10000", "ACPA", action: "ACTION.LONG"),
            Entry("US-PAT-9999", "ACPA", action: "ACTION.SHORT"));

        Assert.Equal("US-PAT-10000", resolver.Resolve(Code("ACPA")).Entry!.Id);
    }

    [Fact(DisplayName = "CM-2: tied entries with the same effect (Action, base date, fiction, facts, trust cap) are not ambiguous")]
    public void TiedEntriesWithSameEffectAreNotAmbiguous()
    {
        var resolver = Resolver(
            Entry("US-PAT-0010", "NOA", action: "US.PAT.NOA.MAILED"),
            Entry("US-PAT-0011", "NOA", action: "US.PAT.NOA.MAILED"));

        var result = resolver.Resolve(Code("NOA"));

        Assert.False(result.IsAmbiguous);
        Assert.Equal("US-PAT-0010", result.Entry!.Id);
        Assert.Equal(SignalMapTrust.Yellow, result.Trust);
        Assert.Empty(result.AlternativeEntryIds);
    }

    [Fact(DisplayName = "CM-2: tied entries with the same Action but another base date are ambiguous (red), not silently the lower id")]
    public void TiedEntriesWithSameActionButOtherBaseDateAreAmbiguous()
    {
        var resolver = Resolver(
            Entry("US-PAT-0010", "CTNF", action: "US.PAT.NONFINAL", baseDate: SignalMapBaseDate.MailDate),
            Entry("US-PAT-0011", "CTNF", action: "US.PAT.NONFINAL", baseDate: SignalMapBaseDate.NotificationFiction, fiction: "EPO.R126"));

        var result = resolver.Resolve(Code("CTNF"));

        Assert.True(result.IsAmbiguous);
        Assert.Equal(SignalMapTrust.Red, result.Trust);
        Assert.Equal("US-PAT-0010", result.Entry!.Id);
        Assert.Equal(["US-PAT-0011"], result.AlternativeEntryIds);
        Assert.Contains("base date", Assert.Single(result.Diagnostics).Message, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "CM-2: tied entries with the same Action but another trust cap are ambiguous (red)")]
    public void TiedEntriesWithOtherTrustCapAreAmbiguous()
    {
        var resolver = Resolver(
            Entry("US-PAT-0010", "NOA", action: "US.PAT.NOA.MAILED", trust: SignalMapTrust.Yellow),
            Entry("US-PAT-0011", "NOA", action: "US.PAT.NOA.MAILED", trust: SignalMapTrust.Green));

        var result = resolver.Resolve(Code("NOA"));

        Assert.True(result.IsAmbiguous);
        Assert.Equal(SignalMapTrust.Red, result.Trust);
        Assert.Equal(["US-PAT-0011"], result.AlternativeEntryIds);
    }

    [Fact(DisplayName = "CM-2: an entry that names the office beats an ANY-office entry, without ambiguity")]
    public void NamedOfficeBeatsAny()
    {
        var resolver = Resolver(
            Entry("A-0001", "X", action: "ANY.ACTION", offices: ["ANY"]),
            Entry("A-0002", "X", action: "US.ACTION", offices: ["US"]));

        var result = resolver.Resolve(Code("X"));

        Assert.Equal("US.ACTION", result.ActionTypeCode);
        Assert.False(result.IsAmbiguous);
    }

    [Fact(DisplayName = "CM-2: an entry restricted to the signal's filing type beats an unrestricted entry, without ambiguity")]
    public void FilingTypeRestrictionBeatsUnrestricted()
    {
        var resolver = Resolver(
            Entry("A-0001", "X", action: "GENERAL"),
            Entry("A-0002", "X", action: "UTILITY.ONLY", filingTypes: ["US-UTILITY"]));

        var named = resolver.Resolve(new("US", Day, FilingTypeCode: "US-UTILITY", Code: "X"));
        var unnamed = resolver.Resolve(Code("X"));

        Assert.Equal("UTILITY.ONLY", named.ActionTypeCode);
        Assert.False(named.IsAmbiguous);
        Assert.Equal("GENERAL", unnamed.ActionTypeCode);
        Assert.False(unnamed.IsAmbiguous);
    }

    [Fact(DisplayName = "CM-2: the entry in force since the later date beats the earlier one, without ambiguity")]
    public void NewerEditionBeatsOlder()
    {
        var resolver = Resolver(
            Entry("A-0001", "X", action: "OLD", from: "1900-01-01"),
            Entry("A-0002", "X", action: "NEW", from: "2015-06-01"));

        var result = resolver.Resolve(Code("X"));

        Assert.Equal("NEW", result.ActionTypeCode);
        Assert.False(result.IsAmbiguous);
    }

    [Fact(DisplayName = "CM-2: a rank step decides before the id, so the lower id does not win over a better-ranked entry")]
    public void RankBeatsId()
    {
        var resolver = Resolver(
            Entry("A-0001", "X", action: "LOW.ID.ANY", offices: ["ANY"]),
            Entry("A-0009", "X", action: "HIGH.ID.US"));

        Assert.Equal("HIGH.ID.US", resolver.Resolve(Code("X")).ActionTypeCode);
    }

    [Fact(DisplayName = "FR-01: the same input gives the same resolution in tr-TR and invariant cultures, and on repeat")]
    public void ResultDoesNotDependOnCultureOrRepetition()
    {
        var resolver = Resolver(
            Entry("A-0001", "INFO", action: "ASCII.UPPER"),
            Entry("A-0002", "Title Of Notice", action: "TITLE", kind: SignalMapKind.TitlePhrase),
            Entry("A-0003", "X", action: "TWO", mode: SignalMapMatchMode.Prefix),
            Entry("A-0004", "X1", action: "THREE", mode: SignalMapMatchMode.Prefix));
        var inputs = new[] { Code("INFO"), Code("info"), Title("TITLE OF NOTICE"), Title("title of notice"), Code("X1Y") };

        var invariant = inputs.Select(i => Describe(resolver.Resolve(i))).ToList();
        var turkish = CultureScope.Run("tr-TR", () => inputs.Select(i => Describe(resolver.Resolve(i))).ToList());
        var again = inputs.Select(i => Describe(resolver.Resolve(i))).ToList();

        Assert.Equal(invariant, turkish);
        Assert.Equal(invariant, again);
        Assert.Equal("ASCII.UPPER", invariant[0].Split('|')[0]);
        Assert.Equal("none", invariant[1].Split('|')[0]);
        Assert.Equal("TITLE", invariant[2].Split('|')[0]);
        Assert.Equal("TITLE", invariant[3].Split('|')[0]);
        Assert.Equal("THREE", invariant[4].Split('|')[0]);
    }

    private static string Describe(SignalResolution r) =>
        (r.ActionTypeCode ?? "none") + "|" + r.Confidence + "|" + r.Trust + "|" + r.IsAmbiguous + "|" + string.Join(",", r.Diagnostics.Select(d => d.Id));
}
