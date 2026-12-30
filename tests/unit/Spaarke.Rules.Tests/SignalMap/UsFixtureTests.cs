using System.Text.Json;
using NodaTime;
using Spaarke.Rules.Explanation;
using Spaarke.Rules.Model;
using Spaarke.Rules.SignalMap;
using Spaarke.Rules.Validation;
using Xunit;
using static Spaarke.Rules.Tests.SignalMap.SignalTestData;

namespace Spaarke.Rules.Tests.SignalMap;

/// <summary>
/// Task 209: the curated US signal maps (<c>content/docketing/signal-map/US-PAT.json</c>, <c>US-TM.json</c>) against the fixtures of
/// <c>tests/fixtures/docketing/signals</c> (ODP, TSDR and email signals, each with its expected Action code) and the task 012
/// labelled notice corpus. The fixtures hold the expected codes, so these tests are a golden over the resolver, not a copy of the map.
/// The core reads no files; the tests do, and hand the text over.
/// </summary>
public class UsFixtureTests
{
    private const string PatPath = "content/docketing/signal-map/US-PAT.json";
    private const string TmPath = "content/docketing/signal-map/US-TM.json";
    private const string SignalsDir = "tests/fixtures/docketing/signals";
    private const string NoticesDir = "tests/fixtures/docketing/notices";

    private static readonly string Root = RepoRoot();
    private static readonly Lazy<Release> Loaded = new(LoadRelease);

    private static string RepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, PatPath)))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException(PatPath + " was not found above " + AppContext.BaseDirectory);
    }

    private sealed record Release(CatalogSet Catalog, SignalMapDocument Pat, SignalMapDocument Tm)
    {
        public IReadOnlyList<SignalMapDocument> Maps => [Pat, Tm];
    }

    private static string Read(string relative) => File.ReadAllText(Path.Combine(Root, relative));

    private static JsonDocument Json(string relative) => JsonDocument.Parse(Read(relative));

    private static Release LoadRelease()
    {
        var catalogDirectory = Path.Combine(Root, "content/docketing/catalog");
        var sources = Directory.GetFiles(catalogDirectory, "*.json").Order(StringComparer.Ordinal)
            .Select(file => new CatalogSource(Path.GetFileName(file), File.ReadAllText(file))).ToList();
        var catalog = CatalogSet.Load(sources);
        Assert.True(catalog.Succeeded, string.Join("; ", catalog.Diagnostics));

        SignalMapDocument Map(string path)
        {
            var result = SignalMapLoader.Load(Read(path), path);
            Assert.True(result.Succeeded, string.Join("; ", result.Diagnostics));
            return result.Value!;
        }

        return new Release(catalog.Value!, Map(PatPath), Map(TmPath));
    }

    private static SignalMapResolver ResolverOver(IEnumerable<SignalMapDocument> maps) => new(maps.ToList());

    private static string BaseDateName(SignalMapBaseDate baseDate) => baseDate switch
    {
        SignalMapBaseDate.MailDate => "mailDate",
        SignalMapBaseDate.NotificationDate => "notificationDate",
        SignalMapBaseDate.DocumentDate => "documentDate",
        SignalMapBaseDate.TransactionDate => "transactionDate",
        _ => baseDate.ToString(),
    };

    private static ContentIpType IpType(string name) => Enum.Parse<ContentIpType>(name, ignoreCase: true);

    // ---------- feed fixtures ----------

    /// <summary>One feed or email fixture: the signal as the channel adapter builds it, and the expectation written in the fixture.</summary>
    private sealed record FeedCase(string FixtureId, SignalInput Input, string? ExpectedCode, string? ExpectedBaseDate, string? ExpectedConfidence, string? Reason);

    private static LocalDate DateOf(string text) => Date(text[..10]);

    private static List<FeedCase> FeedCases()
    {
        var cases = new List<FeedCase>();

        FeedCase Make(string fixtureId, SignalInput input, JsonElement expect) => new(
            fixtureId,
            input,
            expect.GetProperty("actionTypeCode").ValueKind == JsonValueKind.Null ? null : expect.GetProperty("actionTypeCode").GetString(),
            expect.TryGetProperty("baseDate", out var baseDate) ? baseDate.GetString() : null,
            expect.TryGetProperty("confidence", out var confidence) ? confidence.GetString() : null,
            expect.TryGetProperty("reason", out var reason) ? reason.GetString() : null);

        void Feed(string file, string codeProperty, string dateProperty, SignalMapKind kind, string source, string channelPath)
        {
            using var document = Json(SignalsDir + "/" + file);
            foreach (var item in document.RootElement.GetProperty("items").EnumerateArray())
            {
                var id = item.GetProperty("id").GetString()!;
                var payload = item.GetProperty("payload");
                cases.Add(Make(
                    channelPath + "/" + id,
                    new SignalInput("US", DateOf(payload.GetProperty(dateProperty).GetString()!), Source: source, IpType: IpType(item.GetProperty("ipType").GetString()!),
                        FilingTypeCode: item.GetProperty("filingTypeCode").GetString(), Code: payload.GetProperty(codeProperty).GetString(), CodeKind: kind),
                    item.GetProperty("expect")));
            }
        }

        Feed("odp/odp-documents-us-pat.json", "documentCode", "officialDate", SignalMapKind.IfwDocumentCode, "USPTO_PATENTS", "odp/odp-documents-us-pat");
        Feed("odp/odp-transactions-us-pat.json", "eventCode", "eventDate", SignalMapKind.TransactionCode, "USPTO_PATENTS", "odp/odp-transactions-us-pat");

        using (var tsdr = Json(SignalsDir + "/tsdr/tsdr-prosecution-history-us-tm.json"))
        {
            foreach (var item in tsdr.RootElement.GetProperty("items").EnumerateArray())
            {
                var id = item.GetProperty("id").GetString()!;
                var payload = item.GetProperty("payload");
                cases.Add(Make(
                    "tsdr/tsdr-prosecution-history-us-tm/" + id,
                    new SignalInput("US", DateOf(payload.GetProperty("entryDate").GetString()!), Source: "USPTO_TRADEMARKS", IpType: IpType(item.GetProperty("ipType").GetString()!),
                        FilingTypeCode: item.GetProperty("filingTypeCode").GetString(), Title: payload.GetProperty("entryDescription").GetString()),
                    item.GetProperty("expect")));
            }
        }

        using (var email = Json(SignalsDir + "/email/email-signals-us.json"))
        {
            foreach (var item in email.RootElement.GetProperty("cases").EnumerateArray())
            {
                var signal = item.GetProperty("signal");
                string? Text(string name) => signal.TryGetProperty(name, out var value) ? value.GetString() : null;
                var code = Text("code");
                cases.Add(Make(
                    "email/email-signals-us/" + item.GetProperty("id").GetString(),
                    new SignalInput(
                        "US",
                        DateOf(item.GetProperty("asOf").GetString()!),
                        Source: Text("source"),
                        IpType: IpType(item.GetProperty("ipType").GetString()!),
                        FilingTypeCode: item.TryGetProperty("filingTypeCode", out var filingType) ? filingType.GetString() : null,
                        Code: code,
                        CodeKind: code is null ? null : SignalMapKind.IfwDocumentCode,
                        FormNumber: Text("formNumber"),
                        Title: Text("title")),
                    item.GetProperty("expect")));
            }
        }

        return cases;
    }

    /// <summary>What a fixture's expectation says the resolver must do, checked against <paramref name="resolver"/>; empty when it does.</summary>
    private static List<string> Failures(IEnumerable<FeedCase> cases, SignalMapResolver resolver)
    {
        var failures = new List<string>();
        foreach (var fixture in cases)
        {
            var result = resolver.Resolve(fixture.Input);
            if (fixture.ExpectedCode is null)
            {
                if (result.IsResolved)
                {
                    failures.Add(fixture.FixtureId + ": expected nothing (" + fixture.Reason + "), got " + result.ActionTypeCode + " from " + result.Entry!.Id);
                }

                continue;
            }

            if (!result.IsResolved || result.ActionTypeCode != fixture.ExpectedCode)
            {
                failures.Add(fixture.FixtureId + ": expected " + fixture.ExpectedCode + ", got " + (result.ActionTypeCode ?? "nothing"));
            }
            else if (BaseDateName(result.Entry!.BaseDate) != fixture.ExpectedBaseDate)
            {
                failures.Add(fixture.FixtureId + ": expected base date " + fixture.ExpectedBaseDate + ", got " + BaseDateName(result.Entry.BaseDate));
            }
            else if (result.Confidence.ToString() != fixture.ExpectedConfidence || result.IsAmbiguous || result.Trust != SignalMapTrust.Yellow)
            {
                failures.Add(fixture.FixtureId + ": expected " + fixture.ExpectedConfidence + " and yellow, got " + result.Confidence + " " + result.Trust + (result.IsAmbiguous ? " ambiguous" : string.Empty));
            }
        }

        return failures;
    }

    // ---------- corpus ----------

    private sealed record CorpusItem(string Folder, string Id, JsonElement Root);

    private static List<CorpusItem> Corpus()
    {
        var items = new List<CorpusItem>();
        foreach (var file in Directory.GetFiles(Path.Combine(Root, NoticesDir), "NTC-*.json", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            var root = JsonDocument.Parse(File.ReadAllText(file)).RootElement.Clone();
            items.Add(new CorpusItem(Path.GetFileName(Path.GetDirectoryName(file))!, root.GetProperty("id").GetString()!, root));
        }

        return items;
    }

    private static IEnumerable<string> TextParts(JsonElement item)
    {
        if (item.TryGetProperty("email", out var email))
        {
            yield return email.GetProperty("subject").GetString()!;
            yield return email.GetProperty("body").GetString()!;
        }

        if (item.TryGetProperty("attachments", out var attachments))
        {
            foreach (var attachment in attachments.EnumerateArray())
            {
                yield return attachment.GetProperty("text").GetString()!;
            }
        }

        if (item.TryGetProperty("document", out var document))
        {
            yield return document.GetProperty("text").GetString()!;
        }
    }

    /// <summary>
    /// Every signal a detector could lift from a text: each non-empty line as a title (the subject too), and the value after a
    /// "Document Code:" label as a code. The map must place none of them for an item that carries no code and no standard title.
    /// </summary>
    private static List<SignalInput> Candidates(JsonElement item, ContentIpType? ipType)
    {
        var inputs = new List<SignalInput>();
        var asOf = Date("2026-09-30");
        foreach (var part in TextParts(item))
        {
            foreach (var raw in part.Split('\n'))
            {
                var line = raw.Trim();
                if (line.Length == 0)
                {
                    continue;
                }

                inputs.Add(new SignalInput("US", asOf, IpType: ipType, Title: line));
                const string label = "Document Code:";
                if (line.StartsWith(label, StringComparison.Ordinal))
                {
                    inputs.Add(new SignalInput("US", asOf, IpType: ipType, Code: line[label.Length..].Trim(), CodeKind: SignalMapKind.IfwDocumentCode));
                }
            }
        }

        return inputs;
    }

    private static SignalInput InputOf(JsonElement signal, ContentIpType ipType, LocalDate asOf) => signal.GetProperty("kind").GetString() == "ifwDocumentCode"
        ? new SignalInput("US", asOf, IpType: ipType, Code: signal.GetProperty("value").GetString(), CodeKind: SignalMapKind.IfwDocumentCode)
        : new SignalInput("US", asOf, IpType: ipType, Title: signal.GetProperty("value").GetString());

    // ---------- tests ----------

    [Fact(DisplayName = "FR-29: both US maps load, name only catalog Actions, extract no undeclared fact and leave no overlap")]
    public void MapsLoadAndCheckAgainstTheCatalogs()
    {
        var release = Loaded.Value;

        Assert.Equal("US-PAT", release.Pat.SignalMapId);
        Assert.Equal("US-TM", release.Tm.SignalMapId);
        foreach (var map in release.Maps)
        {
            Assert.Empty(SignalMapCatalogCheck.Check(map, release.Catalog));
            Assert.Empty(ResolverOver([map]).BuildDiagnostics);
        }

        var report = ContentReleaseValidator.CheckSignalMaps(
            release.Catalog,
            [new(PatPath, release.Pat), new(TmPath, release.Tm)]);
        Assert.Empty(report.Diagnostics);
        Assert.Empty(ResolverOver(release.Maps).BuildDiagnostics);
    }

    [Fact(DisplayName = "ADR-015: the maps are drafts: labelled not counsel-verified, capped at yellow, no extracted facts, one source per file")]
    public void MapsAreDraftsCappedAtYellow()
    {
        var release = Loaded.Value;

        foreach (var map in release.Maps)
        {
            Assert.StartsWith(AssuranceText.NotVerified, AssuranceText.For(map.Assurance), StringComparison.Ordinal);
            Assert.StartsWith(AssuranceText.NotVerified, map.Description!, StringComparison.OrdinalIgnoreCase);
            Assert.NotEmpty(map.Entries);
            Assert.All(map.Entries, entry =>
            {
                Assert.Equal(SignalMapTrust.Yellow, entry.MaxTrust);
                Assert.Empty(entry.Facts);
                Assert.StartsWith(map.SignalMapId + "-", entry.Id, StringComparison.Ordinal);
                Assert.NotEmpty(entry.Fixtures);
            });
        }

        Assert.All(release.Pat.Entries, entry => Assert.Equal("USPTO_PATENTS", entry.Source));
        Assert.All(release.Tm.Entries, entry => Assert.Contains(entry.Source, new[] { "USPTO_TRADEMARKS", "WIPO_MADRID" }));
        Assert.All(release.Tm.Entries, entry =>
        {
            Assert.Single(entry.Scope.IpTypes);
            Assert.Equal(ContentIpType.Trademark, entry.Scope.IpTypes[0]);
        });
        Assert.All(release.Pat.Entries, entry => Assert.DoesNotContain(ContentIpType.Trademark, entry.Scope.IpTypes));
    }

    [Fact(DisplayName = "FR-29: every ODP, TSDR and email fixture resolves to its labelled code with exact confidence, or to nothing where it says so")]
    public void FeedFixturesResolveToTheirLabelledCodes()
    {
        var cases = FeedCases();
        var failures = Failures(cases, ResolverOver(Loaded.Value.Maps));

        Assert.Empty(failures);
        Assert.True(cases.Count(c => c.FixtureId.StartsWith("odp/odp-documents", StringComparison.Ordinal)) >= 30);
        Assert.True(cases.Count(c => c.FixtureId.StartsWith("odp/odp-transactions", StringComparison.Ordinal)) >= 15);
        Assert.True(cases.Count(c => c.FixtureId.StartsWith("tsdr/", StringComparison.Ordinal)) >= 10);
        Assert.True(cases.Count(c => c.FixtureId.StartsWith("email/", StringComparison.Ordinal)) >= 15);
        Assert.True(cases.Count(c => c.ExpectedCode is not null) >= 55, "resolved fixtures");
        Assert.True(cases.Count(c => c.ExpectedCode is null) >= 40, "fixtures that must resolve to nothing");
        Assert.All(cases.Where(c => c.ExpectedCode is null), c => Assert.False(string.IsNullOrWhiteSpace(c.Reason), c.FixtureId));
    }

    [Fact(DisplayName = "FR-29 control: the fixture check fails when an entry is removed or points at another Action")]
    public void FeedFixtureCheckFiresOnABrokenMap()
    {
        var release = Loaded.Value;
        var cases = FeedCases();

        var withoutCtnf = release.Pat with { Entries = release.Pat.Entries.Where(e => e.Value != "CTNF").ToList() };
        var missing = Failures(cases, ResolverOver([withoutCtnf, release.Tm]));
        Assert.Contains(missing, f => f.StartsWith("odp/odp-documents-us-pat/", StringComparison.Ordinal) && f.Contains("US.PAT.OA.NONFINAL.MAILED", StringComparison.Ordinal));

        var redirected = release.Pat with { Entries = release.Pat.Entries.Select(e => e.Value == "CTFR" ? e with { ActionTypeCode = "US.PAT.OA.NONFINAL.MAILED" } : e).ToList() };
        Assert.Contains(Failures(cases, ResolverOver([redirected, release.Tm])), f => f.Contains("expected US.PAT.OA.FINAL.MAILED", StringComparison.Ordinal));

        var rebased = release.Tm with { Entries = release.Tm.Entries.Select(e => e.Value == "PUBLISHED FOR OPPOSITION" ? e with { BaseDate = SignalMapBaseDate.NotificationDate } : e).ToList() };
        Assert.Contains(Failures(cases, ResolverOver([release.Pat, rebased])), f => f.Contains("expected base date transactionDate", StringComparison.Ordinal));

        // must-not-fire: the unmapped code of a fixture is not placed because a neighbouring entry exists
        var prefixed = release.Pat with { Entries = [.. release.Pat.Entries, Entry("US-PAT-9999", "CTA", "US.PAT.OA.FINAL.MAILED", mode: SignalMapMatchMode.Prefix, ipTypes: [ContentIpType.Patent])] };
        Assert.Contains(Failures(cases, ResolverOver([prefixed, release.Tm])), f => f.StartsWith("odp/odp-documents-us-pat/", StringComparison.Ordinal) && f.Contains("expected nothing", StringComparison.Ordinal));

        Assert.Empty(Failures(cases, ResolverOver(release.Maps)));
    }

    [Fact(DisplayName = "FR-29: each fixture an entry lists resolves to that entry, and every code the corpus labels is placed or listed")]
    public void EntryFixturesResolveToTheEntry()
    {
        var release = Loaded.Value;
        var resolver = ResolverOver(release.Maps);
        var feed = FeedCases().ToDictionary(c => c.FixtureId, StringComparer.Ordinal);
        var corpus = Corpus().ToDictionary(c => "notices/" + c.Folder + "/" + c.Id, StringComparer.Ordinal);

        foreach (var entry in release.Maps.SelectMany(m => m.Entries))
        {
            foreach (var fixtureId in entry.Fixtures)
            {
                List<SignalInput> inputs;
                if (feed.TryGetValue(fixtureId, out var feedCase))
                {
                    inputs = [feedCase.Input];
                }
                else
                {
                    Assert.True(corpus.TryGetValue(fixtureId, out var item), entry.Id + " lists the unknown fixture " + fixtureId);
                    var label = item!.Root.GetProperty("label");
                    var ipType = IpType(label.GetProperty("ipType").GetString()!);
                    var asOf = Date(label.GetProperty("baseDate").GetProperty("value").GetString()!);
                    inputs = label.GetProperty("recognition").GetProperty("signals").EnumerateArray().Select(s => InputOf(s, ipType, asOf)).ToList();
                }

                Assert.True(inputs.Any(input => resolver.Resolve(input).Entry?.Id == entry.Id), entry.Id + " (" + entry.Value + ") is not proven by " + fixtureId);
            }
        }
    }

    [Fact(DisplayName = "FR-29 / task 012: every corpus positive resolves to its labelled Action type (translated to the catalog) or is listed as unresolved with a reason")]
    public void CorpusPositivesResolveOrAreListed()
    {
        var release = Loaded.Value;
        var resolver = ResolverOver(release.Maps);
        using var expectations = Json(SignalsDir + "/email/corpus-expectations.json");
        var translation = expectations.RootElement.GetProperty("actionTypes").EnumerateArray()
            .ToDictionary(e => e.GetProperty("corpusCode").GetString()!, e => e.TryGetProperty("noSignal", out _) ? null : e.GetProperty("catalogCode").GetString(), StringComparer.Ordinal);
        var unresolvedTitles = expectations.RootElement.GetProperty("unresolvedTitles").EnumerateArray().Select(e => e.GetProperty("title").GetString()!).ToHashSet(StringComparer.Ordinal);
        var failures = new List<string>();
        int placed = 0, listedNoAction = 0, listedTitle = 0, interpreter = 0;

        foreach (var item in Corpus().Where(c => c.Root.GetProperty("label").GetProperty("kind").GetString() == "positive"))
        {
            var label = item.Root.GetProperty("label");
            var corpusCode = label.GetProperty("actionTypeCode").GetString()!;
            Assert.True(translation.TryGetValue(corpusCode, out var catalogCode), "the corpus code " + corpusCode + " is not in corpus-expectations.json");
            var ipType = IpType(label.GetProperty("ipType").GetString()!);
            var asOf = Date(label.GetProperty("baseDate").GetProperty("value").GetString()!);
            var expectedBaseDate = label.GetProperty("baseDate").GetProperty("kind").GetString();
            var recognition = label.GetProperty("recognition");

            if (recognition.GetProperty("expected").GetString() == "interpreter")
            {
                interpreter++;
                foreach (var input in Candidates(item.Root, ipType).Concat(Candidates(item.Root, null)))
                {
                    var result = resolver.Resolve(input);
                    if (result.IsResolved)
                    {
                        failures.Add(item.Id + ": an interpreter-only item resolved from '" + (input.Title ?? input.Code) + "' to " + result.ActionTypeCode);
                    }
                }

                continue;
            }

            foreach (var signal in recognition.GetProperty("signals").EnumerateArray())
            {
                var value = signal.GetProperty("value").GetString()!;
                var isTitle = signal.GetProperty("kind").GetString() == "titlePhrase";
                var result = resolver.Resolve(InputOf(signal, ipType, asOf));
                var mustStayUnresolved = catalogCode is null || (isTitle && unresolvedTitles.Contains(value));
                if (mustStayUnresolved)
                {
                    if (result.IsResolved)
                    {
                        failures.Add(item.Id + ": '" + value + "' must stay unresolved but resolved to " + result.ActionTypeCode);
                    }
                    else if (catalogCode is null) { listedNoAction++; } else { listedTitle++; }

                    continue;
                }

                if (!result.IsResolved || result.ActionTypeCode != catalogCode || result.Confidence != SignalConfidence.Exact)
                {
                    failures.Add(item.Id + ": '" + value + "' expected " + catalogCode + " (exact), got " + (result.ActionTypeCode ?? "nothing"));
                }
                else if (BaseDateName(result.Entry!.BaseDate) != expectedBaseDate)
                {
                    failures.Add(item.Id + ": '" + value + "' base date " + BaseDateName(result.Entry.BaseDate) + ", the corpus label says " + expectedBaseDate);
                }
                else
                {
                    placed++;
                }
            }
        }

        Assert.Empty(failures);
        Assert.Equal(36, interpreter);
        Assert.True(placed >= 60, "placed " + placed);
        Assert.True(listedNoAction >= 20, "no-catalog-Action signals " + listedNoAction);
        Assert.True(listedTitle >= 10, "shared or date-gap titles " + listedTitle);
    }

    [Fact(DisplayName = "task 012 ratchet: a corpus code without a catalog Action stays listed only while no catalog defines it, and one without a signal only while no map names it; a translated code is a catalog Action")]
    public void CorpusTranslationMatchesTheCatalogs()
    {
        var catalog = Loaded.Value.Catalog;
        using var expectations = Json(SignalsDir + "/email/corpus-expectations.json");
        var corpusCodes = Corpus().Select(c => c.Root.GetProperty("label")).Where(l => l.GetProperty("kind").GetString() == "positive")
            .Select(l => l.GetProperty("actionTypeCode").GetString()!).ToHashSet(StringComparer.Ordinal);
        var listed = expectations.RootElement.GetProperty("actionTypes").EnumerateArray().ToList();

        Assert.Equal(corpusCodes.Order(StringComparer.Ordinal), listed.Select(e => e.GetProperty("corpusCode").GetString()!).Order(StringComparer.Ordinal));
        foreach (var entry in listed)
        {
            var corpusCode = entry.GetProperty("corpusCode").GetString()!;
            if (entry.GetProperty("catalogCode").ValueKind == JsonValueKind.Null)
            {
                Assert.Null(catalog.FindActionType(corpusCode));
                Assert.False(string.IsNullOrWhiteSpace(entry.GetProperty("reason").GetString()), corpusCode);
            }
            else
            {
                var catalogCode = entry.GetProperty("catalogCode").GetString();
                Assert.NotNull(catalog.FindActionType(catalogCode));
                if (entry.TryGetProperty("noSignal", out var noSignal))
                {
                    Assert.False(string.IsNullOrWhiteSpace(noSignal.GetString()), corpusCode);
                    Assert.DoesNotContain(Loaded.Value.Maps.SelectMany(m => m.Entries), e => e.ActionTypeCode == catalogCode);
                }
            }
        }
    }

    [Fact(DisplayName = "FR-29 negative: no corpus negative resolves to an Action type, whichever line or code is read from it, with or without an IP type")]
    public void CorpusNegativesNeverResolve()
    {
        var resolver = ResolverOver(Loaded.Value.Maps);
        var negatives = Corpus().Where(c => c.Root.GetProperty("label").GetProperty("kind").GetString() == "negative").ToList();
        var resolved = new List<string>();

        foreach (var item in negatives)
        {
            foreach (var ipType in new ContentIpType?[] { null, ContentIpType.Patent, ContentIpType.Trademark })
            {
                foreach (var input in Candidates(item.Root, ipType))
                {
                    var result = resolver.Resolve(input);
                    if (result.IsResolved)
                    {
                        resolved.Add(item.Id + ": '" + (input.Title ?? input.Code) + "' resolved to " + result.ActionTypeCode);
                    }
                }
            }
        }

        Assert.Empty(resolved);
        Assert.Equal(40, negatives.Count);
    }

    [Fact(DisplayName = "FR-29 control: the negative check fires on a map that carries an email subject as a title")]
    public void NegativeCheckFiresOnABroadTitle()
    {
        var release = Loaded.Value;
        var broad = release.Tm with { Entries = [.. release.Tm.Entries, Entry("US-TM-9999", "Notice of Electronic Filing: summons returned executed", "US.TM.OA.ISSUED", SignalMapKind.TitlePhrase, ipTypes: [ContentIpType.Trademark], source: "USPTO_TRADEMARKS")] };
        var resolver = ResolverOver([release.Pat, broad]);
        var court = Corpus().First(c => c.Id == "NTC-NEG-COURT-001");

        Assert.Contains(Candidates(court.Root, null), input => resolver.Resolve(input).IsResolved);
        Assert.DoesNotContain(Candidates(court.Root, null), input => ResolverOver(release.Maps).Resolve(input).IsResolved);
    }

    [Fact(DisplayName = "FR-06: every Action type a US rule triggers on is reachable from a signal, or listed as unreachable with its reason, both ways")]
    public void EveryTriggerIsReachableOrListed()
    {
        var release = Loaded.Value;
        var triggers = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var file in Directory.GetFiles(Path.Combine(Root, "content/docketing/rules/US"), "*.json", SearchOption.AllDirectories))
        {
            using var rule = JsonDocument.Parse(File.ReadAllText(file));
            if (rule.RootElement.TryGetProperty("match", out var match) && match.TryGetProperty("trigger", out var trigger))
            {
                triggers.UnionWith(trigger.ValueKind == JsonValueKind.Array ? trigger.EnumerateArray().Select(code => code.GetString()!) : [trigger.GetString()!]);
            }
        }

        using var listing = Json(SignalsDir + "/unreachable-triggers.json");
        var listed = listing.RootElement.GetProperty("unreachable").EnumerateArray().ToList();
        var listedCodes = listed.Select(e => e.GetProperty("actionTypeCode").GetString()!).ToHashSet(StringComparer.Ordinal);
        var reachable = release.Maps.SelectMany(m => m.Entries).Select(e => e.ActionTypeCode).ToHashSet(StringComparer.Ordinal);

        Assert.NotEmpty(triggers);
        Assert.Equal(triggers.Where(t => !reachable.Contains(t)).Order(StringComparer.Ordinal), listedCodes.Order(StringComparer.Ordinal));
        Assert.All(listed, e =>
        {
            Assert.NotNull(release.Catalog.FindActionType(e.GetProperty("actionTypeCode").GetString()));
            Assert.False(string.IsNullOrWhiteSpace(e.GetProperty("reason").GetString()));
        });
        Assert.True(triggers.Count(t => reachable.Contains(t)) >= 17, "reachable triggers " + triggers.Count(t => reachable.Contains(t)));
    }

    [Fact(DisplayName = "FR-29: a design signal never resolves to a patent milestone, and a patent right never receives a design-only Action")]
    public void DesignAndPatentScopesStayApart()
    {
        var resolver = ResolverOver(Loaded.Value.Maps);

        Assert.Equal("US.DES.CPA.FILED", resolver.Resolve(new("US", Day, IpType: ContentIpType.Design, Code: "ACPA")).ActionTypeCode);
        Assert.False(resolver.Resolve(new("US", Day, IpType: ContentIpType.Patent, Code: "ACPA")).IsResolved);
        Assert.DoesNotContain(Loaded.Value.Maps.SelectMany(m => m.Entries), e => e.ActionTypeCode is "US.PAT.GRANTED" or "US.DES.GRANTED" or "ASSET.FILING.RECORDED" or "ASSET.NATIONAL_PHASE_ENTRY.RECORDED");
        Assert.All(Loaded.Value.Maps.SelectMany(m => m.Entries).Where(e => e.ActionTypeCode.StartsWith("US.PAT.", StringComparison.Ordinal)), e => Assert.DoesNotContain(ContentIpType.Trademark, e.Scope.IpTypes));
    }
}
