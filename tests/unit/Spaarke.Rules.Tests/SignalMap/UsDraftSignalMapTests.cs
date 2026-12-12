using System.Text.Json;
using Spaarke.Rules.Model;
using Spaarke.Rules.SignalMap;
using Xunit;
using static Spaarke.Rules.Tests.SignalMap.SignalTestData;

namespace Spaarke.Rules.Tests.SignalMap;

/// <summary>
/// Task 115: the precedence is table-tested over the task 004 draft US signal map (416 entries) and over the task 012 notice corpus
/// signals. The core reads no files; the tests do, and hand the text over.
/// </summary>
public class UsDraftSignalMapTests
{
    private const string MapPath = "content/docketing/drafts/spike/signal-map/US.json";
    private const string NoticesPath = "tests/fixtures/docketing/notices";

    private static readonly Lazy<SignalMapDocument> Draft = new(LoadDraft);

    private static SignalMapDocument LoadDraft()
    {
        var result = SignalMapLoader.Load(File.ReadAllText(Path.Combine(RepoRoot(), MapPath)), MapPath);
        Assert.True(result.Succeeded, string.Join("; ", result.Diagnostics));
        return result.Value!;
    }

    private static string RepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, MapPath)))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException(MapPath + " was not found above " + AppContext.BaseDirectory);
    }

    private static SignalInput InputFor(SignalMapEntry entry) => new(
        entry.Scope.Offices[0],
        Day,
        Source: entry.Source,
        IpType: entry.Scope.IpTypes[0],
        Code: entry.SignalKind is SignalMapKind.TitlePhrase or SignalMapKind.TemplateFingerprint ? null : entry.Value,
        Title: entry.SignalKind == SignalMapKind.TitlePhrase ? entry.Value : null);

    /// <summary>
    /// The non-prefix entries a signal built from <paramref name="entry"/> can match: the same kind, source and value whose scope
    /// holds the IP type <see cref="InputFor"/> uses. An independent count of the CM-2 overlaps, by plain grouping.
    /// </summary>
    private static List<SignalMapEntry> Peers(IEnumerable<SignalMapEntry> entries, SignalMapEntry entry) =>
        entries
            .Where(e => e.MatchMode != SignalMapMatchMode.Prefix
                && e.SignalKind == entry.SignalKind && e.Source == entry.Source && e.Value == entry.Value
                && e.Scope.IpTypes.Contains(entry.Scope.IpTypes[0]))
            .ToList();

    private static bool HasOneAction(List<SignalMapEntry> peers) => peers.Select(p => p.ActionTypeCode).Distinct(StringComparer.Ordinal).Count() == 1;

    [Fact(DisplayName = "FR-29: the draft map builds a resolver with nothing left out")]
    public void DraftMapBuilds()
    {
        var resolver = new SignalMapResolver([Draft.Value]);

        Assert.Empty(resolver.BuildDiagnostics);
        Assert.True(Draft.Value.Entries.Count > 400);
    }

    [Fact(DisplayName = "FR-29: every draft entry resolves from its own signal; a duplicate signal with different Actions is ambiguous, red, and picks the lowest id")]
    public void EveryDraftEntryResolvesFromItsOwnSignal()
    {
        var entries = Draft.Value.Entries;
        var resolver = new SignalMapResolver([Draft.Value]);
        var ambiguous = 0;

        foreach (var entry in entries.Where(e => e.MatchMode != SignalMapMatchMode.Prefix))
        {
            var result = resolver.Resolve(InputFor(entry));
            var peers = Peers(entries, entry);

            Assert.True(result.IsResolved, entry.Id);
            Assert.Equal(SignalConfidence.Exact, result.Confidence);
            Assert.Equal(peers.Select(p => p.Id).Order(StringComparer.Ordinal).First(), result.Entry!.Id);
            if (HasOneAction(peers))
            {
                Assert.False(result.IsAmbiguous, entry.Id);
                Assert.Equal(SignalMapTrust.Yellow, result.Trust);
                Assert.Empty(result.AlternativeEntryIds);
            }
            else
            {
                ambiguous++;
                Assert.True(result.IsAmbiguous, entry.Id);
                Assert.Equal(SignalMapTrust.Red, result.Trust);
                var others = peers.Where(p => p.ActionTypeCode != result.ActionTypeCode).Select(p => p.Id).Order(StringComparer.Ordinal).ToList();
                Assert.Equal(others, result.AlternativeEntryIds);
            }
        }

        // The draft map has duplicate signals with different Actions (the legacy rules mapped one code twice): CM-2 is real.
        Assert.True(ambiguous >= 10, "ambiguous " + ambiguous);
    }

    [Fact(DisplayName = "FR-29: over the draft map a code match beats a title match, whichever entries are paired")]
    public void CodeBeatsTitleOverTheDraftMap()
    {
        var entries = Draft.Value.Entries;
        var resolver = new SignalMapResolver([Draft.Value]);
        var codes = entries.Where(e => e.SignalKind == SignalMapKind.IfwDocumentCode && e.MatchMode == SignalMapMatchMode.Exact
            && e.Scope.IpTypes[0] == ContentIpType.Patent && Peers(entries, e) is { Count: 1 }).ToList();
        var titles = entries.Where(e => e.SignalKind == SignalMapKind.TitlePhrase && e.Scope.IpTypes[0] == ContentIpType.Patent
            && Peers(entries, e) is { Count: 1 }).ToList();
        var checkedPairs = 0;

        foreach (var code in codes)
        {
            var title = titles.FirstOrDefault(t => t.ActionTypeCode != code.ActionTypeCode);
            if (title is null)
            {
                continue;
            }

            var both = resolver.Resolve(new("US", Day, IpType: ContentIpType.Patent, Code: code.Value, Title: title.Value));
            var titleOnly = resolver.Resolve(new("US", Day, IpType: ContentIpType.Patent, Title: title.Value));

            Assert.Equal(code.Id, both.Entry!.Id);
            Assert.Equal(title.Id, titleOnly.Entry!.Id);
            checkedPairs++;
        }

        Assert.True(checkedPairs > 100, "paired " + checkedPairs);
    }

    [Fact(DisplayName = "FR-29: the draft map's prefix entries match a longer code with Pattern confidence")]
    public void DraftPrefixEntriesMatchLongerCodes()
    {
        var resolver = new SignalMapResolver([Draft.Value]);
        var prefixes = Draft.Value.Entries.Where(e => e.MatchMode == SignalMapMatchMode.Prefix).ToList();
        Assert.NotEmpty(prefixes);

        foreach (var prefix in prefixes)
        {
            var result = resolver.Resolve(new("US", Day, IpType: prefix.Scope.IpTypes[0], Code: prefix.Value + ".ZZ-UNLISTED"));

            Assert.Equal(prefix.Id, result.Entry!.Id);
            Assert.Equal(SignalConfidence.Pattern, result.Confidence);
        }
    }

    [Fact(DisplayName = "FR-29 negative: a patent code does not resolve as a trademark, and an unknown code resolves to nothing")]
    public void DraftScopeAndUnknownCodes()
    {
        var resolver = new SignalMapResolver([Draft.Value]);

        Assert.True(resolver.Resolve(new("US", Day, IpType: ContentIpType.Patent, Code: "CTNF")).IsResolved);
        Assert.False(resolver.Resolve(new("US", Day, IpType: ContentIpType.Trademark, Code: "CTNF")).IsResolved);
        Assert.False(resolver.Resolve(new("EP", Day, IpType: ContentIpType.Patent, Code: "CTNF")).IsResolved);
        Assert.False(resolver.Resolve(new("US", Day, Code: "NOT-A-REAL-CODE")).IsResolved);
        Assert.False(resolver.Resolve(new("US", Day, Title: "A letter from a client about lunch")).IsResolved);
    }

    [Fact(DisplayName = "FR-29: the notice-corpus codes that the draft map lists resolve to the corpus label's Action type")]
    public void CorpusCodesResolveToTheLabelledAction()
    {
        var resolver = new SignalMapResolver([Draft.Value]);
        var root = Path.Combine(RepoRoot(), NoticesPath);
        var resolved = 0;
        var unlisted = 0;

        foreach (var file in Directory.GetFiles(root, "NTC-*.json", SearchOption.AllDirectories).Where(f => !f.Contains("_negatives", StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            using var document = JsonDocument.Parse(File.ReadAllText(file));
            var label = document.RootElement.GetProperty("label");
            var expected = label.GetProperty("actionTypeCode").GetString()!;
            var date = Date(label.GetProperty("baseDate").GetProperty("value").GetString()!);
            foreach (var signal in label.GetProperty("recognition").GetProperty("signals").EnumerateArray())
            {
                if (signal.GetProperty("kind").GetString() != "ifwDocumentCode")
                {
                    continue;
                }

                var result = resolver.Resolve(new("US", date, IpType: ContentIpType.Patent, Code: signal.GetProperty("value").GetString()));
                if (!result.IsResolved)
                {
                    unlisted++;
                    continue;
                }

                Assert.True(expected == result.ActionTypeCode, Path.GetFileName(file) + ": expected " + expected + " got " + result.ActionTypeCode);
                resolved++;
            }
        }

        // CTNF, CTFR, CTRS, NOA and ISSUE.NTF are in the draft map; ADVS, ABN5 and FLRCPT.O are not (task 209 adds them).
        Assert.True(resolved >= 15, "resolved " + resolved);
        Assert.True(unlisted >= 8, "unlisted " + unlisted);
    }
}
