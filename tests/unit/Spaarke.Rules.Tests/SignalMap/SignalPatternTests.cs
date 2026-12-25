using Spaarke.Rules.Model;
using Spaarke.Rules.SignalMap;
using Xunit;
using static Spaarke.Rules.Tests.SignalMap.SignalTestData;

namespace Spaarke.Rules.Tests.SignalMap;

/// <summary>
/// Task 115: every regular expression in the resolver runs under a match timeout (ReDoS guard). A timeout is an unresolved result
/// with a diagnostic, never an exception and never a hang; a pattern that does not compile is left out and reported.
/// </summary>
public class SignalPatternTests
{
    private const string Catastrophic = "^(a+)+$";

    // Backtracking .NET regex: 'a' x 40 then '!' makes (a+)+ try about 2^40 ways to fail.
    private static readonly string Poison = new string('a', 40) + "!";

    private static SignalPatternRule Rule(string id, string pattern, string action = "US.PAT.PATTERN", SignalMapKind kind = SignalMapKind.FormNumber) =>
        new(Entry(id, "label", action: action, kind: kind, offices: ["WO"]), pattern);

    [Fact(DisplayName = "FR-29: a pattern rule matches a code family with Pattern confidence")]
    public void PatternRuleMatches()
    {
        var resolver = new SignalMapResolver([], [Rule("PCT-0001", @"^PCT/ISA/2[0-9]{2}\z")]);

        var hit = resolver.Resolve(new("WO", Day, FormNumber: "PCT/ISA/237"));
        var miss = resolver.Resolve(new("WO", Day, FormNumber: "PCT/ISA/2370"));

        Assert.Equal("US.PAT.PATTERN", hit.ActionTypeCode);
        Assert.Equal(SignalConfidence.Pattern, hit.Confidence);
        Assert.False(miss.IsResolved);
        Assert.Empty(resolver.BuildDiagnostics);
    }

    [Fact(DisplayName = "FR-29: an exact entry beats a pattern rule of the same tier, and a higher tier beats a better match")]
    public void ExactBeatsPatternWithinATierAndTierBeatsConfidence()
    {
        var exact = Entry("PCT-0002", "PCT/ISA/237", action: "EXACT", kind: SignalMapKind.FormNumber, offices: ["WO"]);
        var titleExact = Entry("PCT-0003", "Written Opinion", action: "TITLE", kind: SignalMapKind.TitlePhrase, offices: ["WO"]);
        var resolver = new SignalMapResolver([Map(exact, titleExact)], [Rule("PCT-0001", @"^PCT/ISA/2[0-9]{2}\z")]);

        Assert.Equal("EXACT", resolver.Resolve(new("WO", Day, FormNumber: "PCT/ISA/237")).ActionTypeCode);

        // The title entry is an exact phrase match, but the form pattern is in the better tier.
        Assert.Equal("US.PAT.PATTERN", resolver.Resolve(new("WO", Day, FormNumber: "PCT/ISA/238", Title: "Written Opinion")).ActionTypeCode);
    }

    [Fact(DisplayName = "FR-29 negative: a catastrophic pattern times out to Unresolved with a diagnostic, without a hang or an exception")]
    public async Task CatastrophicPatternTimesOutToUnresolved()
    {
        var resolver = new SignalMapResolver([], [Rule("PCT-0001", Catastrophic)], TimeSpan.FromMilliseconds(50));

        var task = Task.Run(() => resolver.Resolve(new("WO", Day, FormNumber: Poison)));

        // WaitAsync throws TimeoutException when the resolver hangs, i.e. when the match timeout is not applied.
        var result = await task.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.False(result.IsResolved);
        Assert.Equal(SignalResolutionStatus.Unresolved, result.Status);
        Assert.Equal(SignalMapTrust.Red, result.Trust);
        var note = Assert.Single(result.Diagnostics);
        Assert.Equal("PATTERN-TIMEOUT", note.Id);
        Assert.Equal("PCT-0001", note.EntryId);
    }

    [Fact(DisplayName = "FR-29: the catastrophic pattern is harmless on an input it does not choke on, so only the timeout caused the failure")]
    public void CatastrophicPatternOnBenignInputResolves()
    {
        var resolver = new SignalMapResolver([], [Rule("PCT-0001", Catastrophic)], TimeSpan.FromMilliseconds(50));

        var result = resolver.Resolve(new("WO", Day, FormNumber: "aaaa"));

        Assert.True(result.IsResolved);
        Assert.Empty(result.Diagnostics);
    }

    [Fact(DisplayName = "FR-29: a timeout fails the whole resolution closed, even when an exact entry also matches")]
    public void TimeoutFailsClosedEvenWithAnExactMatch()
    {
        var exact = Entry("PCT-0002", Poison, action: "EXACT", kind: SignalMapKind.FormNumber, offices: ["WO"]);
        var resolver = new SignalMapResolver([Map(exact)], [Rule("PCT-0001", Catastrophic)], TimeSpan.FromMilliseconds(50));

        var result = resolver.Resolve(new("WO", Day, FormNumber: Poison));

        Assert.False(result.IsResolved);
        Assert.Equal("PATTERN-TIMEOUT", Assert.Single(result.Diagnostics).Id);
    }

    [Fact(DisplayName = "FR-29: a pattern rule runs only against the field its entry's kind reads")]
    public void PatternRunsOnlyAgainstItsField()
    {
        var resolver = new SignalMapResolver([], [Rule("PCT-0001", Catastrophic)], TimeSpan.FromMilliseconds(50));

        // The poison is in the title; the rule reads the form number, which is absent.
        var result = resolver.Resolve(new("WO", Day, Title: Poison));

        Assert.False(result.IsResolved);
        Assert.Equal("NO-MATCH", result.Diagnostics[0].Id);
    }

    [Fact(DisplayName = "FR-29: a pattern that does not compile is left out and reported; the other rules still work")]
    public void InvalidPatternIsLeftOut()
    {
        var resolver = new SignalMapResolver([], [Rule("PCT-0001", "(unclosed"), Rule("PCT-0002", @"^OK\z", action: "FINE"), Rule("PCT-0003", "")]);

        Assert.Equal(["PCT-0001", "PCT-0003"], resolver.BuildDiagnostics.Where(d => d.Id == "PATTERN-INVALID").Select(d => d.EntryId).Order(StringComparer.Ordinal));
        Assert.Equal("FINE", resolver.Resolve(new("WO", Day, FormNumber: "OK")).ActionTypeCode);
    }

    [Theory(DisplayName = "FR-29: the pattern timeout must be positive and at most a minute")]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(61_000)]
    public void BadTimeoutIsRejected(int milliseconds)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new SignalMapResolver([], null, TimeSpan.FromMilliseconds(milliseconds)));
    }

    [Fact(DisplayName = "FR-29: a pattern rule follows the same scope and date rules as an entry")]
    public void PatternRuleFollowsScopeAndDates()
    {
        var entry = Entry("PCT-0001", "label", kind: SignalMapKind.FormNumber, offices: ["WO"], from: "2020-01-01");
        var resolver = new SignalMapResolver([], [new SignalPatternRule(entry, @"^F[0-9]+\z")]);

        Assert.True(resolver.Resolve(new("WO", Day, FormNumber: "F12")).IsResolved);
        Assert.False(resolver.Resolve(new("EP", Day, FormNumber: "F12")).IsResolved);
        Assert.False(resolver.Resolve(new("WO", Date("2019-12-31"), FormNumber: "F12")).IsResolved);
    }
}
