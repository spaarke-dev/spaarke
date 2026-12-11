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
/// Task 512: the draft signal maps of the ten jurisdictions after the US (EP, WO, CN, JP, KR, DE, GB, CA, AU, EM) against the email
/// fixtures of <c>tests/fixtures/docketing/signals/email/{JUR}</c>. The fixtures hold the expected Action codes, so these tests are a golden over
/// the resolver, not a copy of the maps. The catalog files the maps need hold exact copies of task 203 draft Actions; a test proves none was invented.
/// The core reads no files; the tests do, and hand the text over.
/// </summary>
public class JurisdictionFixtureTests
{
    private const string MapDir = "content/docketing/signal-map";
    private const string CatalogDir = "content/docketing/catalog";
    private const string DraftCatalogDir = "content/docketing/drafts/catalog";
    private const string EmailDir = "tests/fixtures/docketing/signals/email";

    private static readonly string[] Jurisdictions = ["EP", "WO", "CN", "JP", "KR", "DE", "GB", "CA", "AU", "EM"];

    private static readonly string[] MapIds = ["EP-PAT", "WO-PAT", "CN-PAT", "JP-PAT", "KR-PAT", "DE-PAT", "GB-PAT", "CA-PAT", "AU-PAT", "AU-TM", "EM-TM"];

    private static readonly string[] NewCatalogIds = ["EP-PAT", "WO-PAT", "CN-PAT", "JP-PAT", "KR-PAT", "AU-TM", "EM-TM", "MULTI-PAT", "MULTI-TM"];

    private static readonly LocalDate Day = Date("2026-09-30");

    private static readonly string Root = RepoRoot();
    private static readonly Lazy<Release> Loaded = new(LoadRelease);

    private static string RepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, MapDir, "EP-PAT.json")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException(MapDir + "/EP-PAT.json was not found above " + AppContext.BaseDirectory);
    }

    private sealed record Release(CatalogSet Catalog, IReadOnlyList<SignalMapDocument> Maps, IReadOnlyList<SignalMapDocument> All);

    private static string Read(string relative) => File.ReadAllText(Path.Combine(Root, relative));

    private static JsonDocument Json(string relative) => JsonDocument.Parse(Read(relative));

    private static Release LoadRelease()
    {
        var sources = Directory.GetFiles(Path.Combine(Root, CatalogDir), "*.json").Order(StringComparer.Ordinal)
            .Select(file => new CatalogSource(Path.GetFileName(file), File.ReadAllText(file))).ToList();
        var catalog = CatalogSet.Load(sources);
        Assert.True(catalog.Succeeded, string.Join("; ", catalog.Diagnostics));

        SignalMapDocument Map(string file)
        {
            var result = SignalMapLoader.Load(File.ReadAllText(file), file);
            Assert.True(result.Succeeded, string.Join("; ", result.Diagnostics));
            return result.Value!;
        }

        var all = Directory.GetFiles(Path.Combine(Root, MapDir), "*.json").Order(StringComparer.Ordinal).Select(Map).ToList();
        var mine = MapIds.Select(id => all.Single(m => m.SignalMapId == id)).ToList();
        return new Release(catalog.Value!, mine, all);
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

    // ---------- email fixtures ----------

    private sealed record EmailCase(string Jurisdiction, string FixtureId, SignalInput Input, string? ExpectedCode, string? ExpectedBaseDate, string? ExpectedConfidence, string? Reason);

    private static List<EmailCase> EmailCases()
    {
        var cases = new List<EmailCase>();
        foreach (var jurisdiction in Jurisdictions)
        {
            var file = "email-signals-" + jurisdiction.ToLowerInvariant();
            using var document = Json(EmailDir + "/" + jurisdiction + "/" + file + ".json");
            Assert.Equal(jurisdiction, document.RootElement.GetProperty("jurisdiction").GetString());
            foreach (var item in document.RootElement.GetProperty("cases").EnumerateArray())
            {
                var signal = item.GetProperty("signal");
                string? Text(string name) => signal.TryGetProperty(name, out var value) ? value.GetString() : null;
                var expect = item.GetProperty("expect");
                cases.Add(new EmailCase(
                    jurisdiction,
                    "email/" + jurisdiction + "/" + file + "/" + item.GetProperty("id").GetString(),
                    new SignalInput(
                        jurisdiction,
                        Date(item.GetProperty("asOf").GetString()!),
                        Source: Text("source"),
                        IpType: IpType(item.GetProperty("ipType").GetString()!),
                        FormNumber: Text("formNumber"),
                        Title: Text("title")),
                    expect.GetProperty("actionTypeCode").ValueKind == JsonValueKind.Null ? null : expect.GetProperty("actionTypeCode").GetString(),
                    expect.TryGetProperty("baseDate", out var baseDate) ? baseDate.GetString() : null,
                    expect.TryGetProperty("confidence", out var confidence) ? confidence.GetString() : null,
                    expect.TryGetProperty("reason", out var reason) ? reason.GetString() : null));
            }
        }

        return cases;
    }

    /// <summary>What a fixture's expectation says the resolver must do, checked against <paramref name="resolver"/>; empty when it does.</summary>
    private static List<string> Failures(IEnumerable<EmailCase> cases, SignalMapResolver resolver)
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

    // ---------- catalog copies ----------

    private static string Describe(JsonElement action)
    {
        static string List(JsonElement element) => string.Join(",", element.EnumerateArray().Select(e => e.ToString()));
        var scope = action.GetProperty("scope");
        return string.Join(
            "|",
            action.GetProperty("code").GetString(),
            action.GetProperty("label").GetString(),
            action.GetProperty("kind").GetString(),
            List(scope.GetProperty("offices")),
            List(scope.GetProperty("ipTypes")),
            action.TryGetProperty("migratedFrom", out var migrated) ? List(migrated) : "-",
            action.TryGetProperty("facts", out _) ? "facts" : "-",
            action.TryGetProperty("recordsFact", out _) ? "records" : "-");
    }

    /// <summary>The task 203 draft Actions by code, with the area (PAT, TM, DES, UM) of the draft catalog that holds each.</summary>
    private static Dictionary<string, (string Area, string Description, JsonElement Element)> DraftActions()
    {
        var drafts = new Dictionary<string, (string Area, string Description, JsonElement Element)>(StringComparer.Ordinal);
        foreach (var file in Directory.GetFiles(Path.Combine(Root, DraftCatalogDir), "MIGRATED-*.json").Order(StringComparer.Ordinal))
        {
            var area = Path.GetFileNameWithoutExtension(file)["MIGRATED-".Length..];
            var root = JsonDocument.Parse(File.ReadAllText(file)).RootElement.Clone();
            foreach (var action in root.GetProperty("actionTypes").EnumerateArray())
            {
                drafts[action.GetProperty("code").GetString()!] = (area, Describe(action), action);
            }
        }

        return drafts;
    }

    // ---------- tests ----------

    [Fact(DisplayName = "FR-29: the eleven jurisdiction maps load, name only catalog Actions, extract no undeclared fact and leave no overlap with each other or the US maps")]
    public void MapsLoadAndCheckAgainstTheCatalogs()
    {
        var release = Loaded.Value;

        Assert.Equal(11, release.Maps.Count);
        Assert.True(release.All.Count >= 13, "maps in the release " + release.All.Count);
        foreach (var map in release.Maps)
        {
            Assert.Empty(SignalMapCatalogCheck.Check(map, release.Catalog));
        }

        var report = ContentReleaseValidator.CheckSignalMaps(
            release.Catalog,
            release.All.Select(m => new KeyValuePair<string, SignalMapDocument>(m.SignalMapId, m)).ToList());
        Assert.Empty(report.Diagnostics);
        Assert.Empty(ResolverOver(release.All).BuildDiagnostics);
    }

    [Fact(DisplayName = "ADR-015: the maps are drafts: not counsel-verified, authored-draft, capped at yellow, one office per map, a fixture for every entry")]
    public void MapsAreDraftsCappedAtYellow()
    {
        var release = Loaded.Value;

        foreach (var map in release.Maps)
        {
            Assert.Equal(ContentAssurance.AuthoredDraft, map.Assurance);
            Assert.StartsWith(AssuranceText.NotVerified, AssuranceText.For(map.Assurance), StringComparison.Ordinal);
            Assert.StartsWith(AssuranceText.NotVerified, map.Description!, StringComparison.OrdinalIgnoreCase);
            Assert.NotEmpty(map.Entries);
            var jurisdiction = map.SignalMapId[..2];
            Assert.Contains(jurisdiction, Jurisdictions);
            Assert.All(map.Entries, entry =>
            {
                Assert.Equal(SignalMapTrust.Yellow, entry.MaxTrust);
                Assert.Empty(entry.Facts);
                Assert.StartsWith(map.SignalMapId + "-", entry.Id, StringComparison.Ordinal);
                Assert.NotEmpty(entry.Fixtures);
                Assert.Equal(jurisdiction, Assert.Single(entry.Scope.Offices));
                Assert.Single(entry.Scope.IpTypes);
            });
        }

        Assert.Equal(Jurisdictions.Order(StringComparer.Ordinal), release.Maps.Select(m => m.SignalMapId[..2]).Distinct().Order(StringComparer.Ordinal));
        Assert.All(release.Maps.Where(m => m.SignalMapId.EndsWith("-TM", StringComparison.Ordinal)).SelectMany(m => m.Entries), e => Assert.Equal(ContentIpType.Trademark, e.Scope.IpTypes[0]));
        Assert.All(release.Maps.Where(m => m.SignalMapId.EndsWith("-PAT", StringComparison.Ordinal)).SelectMany(m => m.Entries), e => Assert.Equal(ContentIpType.Patent, e.Scope.IpTypes[0]));
    }

    [Fact(DisplayName = "FR-29: every jurisdiction has at least 5 email fixtures that resolve to their codes, and fixtures that must resolve to nothing, each with a reason")]
    public void EveryJurisdictionHasFiveResolvingFixtures()
    {
        var cases = EmailCases();

        foreach (var jurisdiction in Jurisdictions)
        {
            var mine = cases.Where(c => c.Jurisdiction == jurisdiction).ToList();
            Assert.True(mine.Count(c => c.ExpectedCode is not null) >= 5, jurisdiction + ": resolving fixtures " + mine.Count(c => c.ExpectedCode is not null));
            Assert.True(mine.Count(c => c.ExpectedCode is null) >= 1, jurisdiction + ": fixtures that must resolve to nothing");
        }

        Assert.All(cases.Where(c => c.ExpectedCode is null), c => Assert.False(string.IsNullOrWhiteSpace(c.Reason), c.FixtureId));
        Assert.Equal(cases.Count, cases.Select(c => c.FixtureId).Distinct().Count());
    }

    [Fact(DisplayName = "FR-29: every email fixture resolves to its labelled Action code, base date and exact confidence at yellow, or to nothing where it says so")]
    public void FixturesResolveToTheirLabelledCodes()
    {
        var failures = Failures(EmailCases(), ResolverOver(Loaded.Value.All));

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Fact(DisplayName = "FR-29 control: the fixture check fails when an entry is removed or points at another Action, and passes again unchanged")]
    public void FixtureCheckFiresOnABrokenMap()
    {
        var release = Loaded.Value;
        var cases = EmailCases();
        var ep = release.All.Single(m => m.SignalMapId == "EP-PAT");
        var others = release.All.Where(m => m.SignalMapId != "EP-PAT").ToList();

        var withoutForm = ep with { Entries = ep.Entries.Where(e => e.Value != "2004").ToList() };
        Assert.Contains(Failures(cases, ResolverOver([withoutForm, .. others])), f => f.StartsWith("email/EP/", StringComparison.Ordinal) && f.Contains("ANNEX_TO_EPO_FORM_2004", StringComparison.Ordinal));

        var redirected = ep with { Entries = ep.Entries.Select(e => e.Value == "2061" ? e with { ActionTypeCode = "ACTION.DECISION_TO_REFUSE_APPLICATION" } : e).ToList() };
        Assert.Contains(Failures(cases, ResolverOver([redirected, .. others])), f => f.Contains("expected ACTION.DECISION_TO_REFUSE_THE_EUROPEAN_PATENT_APPLICATION_ART_97_2", StringComparison.Ordinal));

        // must-not-fire: a prefix entry next to a fixture that must resolve to nothing places it
        var prefixed = ep with { Entries = [.. ep.Entries, Entry("EP-PAT-9999", "200", "ACTION.DECISION_TO_REFUSE_APPLICATION", SignalMapKind.FormNumber, mode: SignalMapMatchMode.Prefix, offices: ["EP"], ipTypes: [ContentIpType.Patent], source: "EPO")] };
        Assert.Contains(Failures(cases, ResolverOver([prefixed, .. others])), f => f.Contains("expected nothing", StringComparison.Ordinal));

        var clean = Failures(cases, ResolverOver(release.All));
        Assert.True(clean.Count == 0, string.Join(Environment.NewLine, clean));
    }

    [Fact(DisplayName = "FR-29: each fixture an entry lists resolves to that entry")]
    public void EntryFixturesResolveToTheEntry()
    {
        var release = Loaded.Value;
        var resolver = ResolverOver(release.All);
        var feed = EmailCases().ToDictionary(c => c.FixtureId, StringComparer.Ordinal);

        foreach (var entry in release.Maps.SelectMany(m => m.Entries))
        {
            foreach (var fixtureId in entry.Fixtures)
            {
                Assert.True(feed.TryGetValue(fixtureId, out var fixture), entry.Id + " lists the unknown fixture " + fixtureId);
                Assert.Equal(entry.Id, resolver.Resolve(fixture!.Input).Entry?.Id);
            }
        }

        var listed = release.Maps.SelectMany(m => m.Entries).SelectMany(e => e.Fixtures).ToHashSet(StringComparer.Ordinal);
        Assert.All(feed.Values.Where(c => c.ExpectedCode is not null), c => Assert.Contains(c.FixtureId, listed));
    }

    [Fact(DisplayName = "FR-29: a signal of one office never resolves from another office's map")]
    public void OfficesStayApart()
    {
        var resolver = ResolverOver(Loaded.Value.All);

        Assert.True(resolver.Resolve(new("EP", Day, FormNumber: "2004")).IsResolved);
        Assert.False(resolver.Resolve(new("US", Day, FormNumber: "2004")).IsResolved);
        Assert.False(resolver.Resolve(new("CN", Day, FormNumber: "2004")).IsResolved);
        Assert.True(resolver.Resolve(new("CN", Day, Title: "驳回决定")).IsResolved);
        Assert.False(resolver.Resolve(new("JP", Day, Title: "驳回决定")).IsResolved);
        Assert.False(resolver.Resolve(new("EP", Day, IpType: ContentIpType.Trademark, FormNumber: "2004")).IsResolved);
        Assert.False(resolver.Resolve(new("EM", Day, IpType: ContentIpType.Patent, FormNumber: "L124")).IsResolved);
        Assert.True(resolver.Resolve(new("EM", Day, IpType: ContentIpType.Trademark, FormNumber: "L124")).IsResolved);
    }

    [Fact(DisplayName = "task 512: no Action was invented: every catalog Action of the new files is an exact copy of a task 203 draft Action, and no US file or GENERIC code is redefined")]
    public void CatalogFilesAreExactCopiesOfTheDrafts()
    {
        var drafts = DraftActions();
        var copied = 0;

        foreach (var id in NewCatalogIds)
        {
            using var document = Json(CatalogDir + "/" + id + ".json");
            var root = document.RootElement;
            Assert.Equal(id, root.GetProperty("catalogId").GetString());
            Assert.Equal("migrated-draft", root.GetProperty("assurance").GetString());
            Assert.StartsWith(AssuranceText.NotVerified, root.GetProperty("description").GetString()!, StringComparison.OrdinalIgnoreCase);
            foreach (var action in root.GetProperty("actionTypes").EnumerateArray())
            {
                var code = action.GetProperty("code").GetString()!;
                Assert.True(drafts.TryGetValue(code, out var draft), id + " defines " + code + ", which the task 203 draft catalog does not");
                Assert.Equal(draft.Description, Describe(action));
                copied++;
            }
        }

        Assert.True(copied >= 150, "copied Actions " + copied);

        var used = Loaded.Value.Maps.SelectMany(m => m.Entries).Select(e => e.ActionTypeCode).ToHashSet(StringComparer.Ordinal);
        Assert.All(used, code => Assert.NotNull(Loaded.Value.Catalog.FindActionType(code)));
        Assert.All(used, code => Assert.True(drafts.ContainsKey(code), code + " is not a task 203 draft Action"));
    }

    [Fact(DisplayName = "FR-06 / G512-04: every task 203 draft Action of the covered offices is reached by an entry or listed as unreachable with its reason, both ways")]
    public void EveryDraftActionIsReachableOrListed()
    {
        var drafts = DraftActions();
        var reached = Loaded.Value.Maps.SelectMany(m => m.Entries).Select(e => e.ActionTypeCode).ToHashSet(StringComparer.Ordinal);

        // The area an office's single-office Actions are listed for: the patent catalog for the patent offices and WO, the trademark catalog for EM, both for AU.
        static bool InScope(string office, string area) => office switch
        {
            "EM" => area == "TM",
            "AU" => area is "PAT" or "TM",
            _ => area == "PAT",
        };

        using var listing = Json(EmailDir + "/unreachable-notices.json");
        var expected = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var office in new[] { "EP", "WO", "CN", "JP", "KR", "CA", "AU", "EM" })
        {
            foreach (var (code, draft) in drafts)
            {
                var offices = draft.Element.GetProperty("scope").GetProperty("offices").EnumerateArray().Select(e => e.GetString()).ToList();
                if (code.StartsWith("ACTION.", StringComparison.Ordinal) && offices.Count == 1 && offices[0] == office && InScope(office, draft.Area) && !reached.Contains(code))
                {
                    expected.Add(office + ":" + code);
                }
            }
        }

        var listed = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var office in listing.RootElement.GetProperty("unreachable").EnumerateObject())
        {
            foreach (var item in office.Value.EnumerateArray())
            {
                var code = item.GetProperty("actionTypeCode").GetString()!;
                Assert.False(string.IsNullOrWhiteSpace(item.GetProperty("reason").GetString()), code);
                Assert.True(drafts.ContainsKey(code), code + " is not a task 203 draft Action");
                listed.Add(office.Name + ":" + code);
            }
        }

        Assert.Equal(expected, listed);
        Assert.True(listed.Count >= 50, "listed unreachable Actions " + listed.Count);
    }
}
