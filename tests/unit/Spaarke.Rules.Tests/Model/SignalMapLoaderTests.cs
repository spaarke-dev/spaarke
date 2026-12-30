using Spaarke.Rules.Model;
using Xunit;

namespace Spaarke.Rules.Tests.Model;

/// <summary>
/// Task 102 (spec FR-29, design 9.0): a signal map loads from the task-001 examples; an unknown precedence tier fails to load; the
/// conditional rules between an entry's fields hold; and a map is checked against the release's catalog.
/// </summary>
public class SignalMapLoaderTests
{
    private const string UsPat = "signal-map.valid.us-pat.json";

    [Fact(DisplayName = "FR-29: the valid signal-map example loads, entry by entry")]
    public void ValidSignalMapLoads()
    {
        var result = SignalMapLoader.Load(CatalogExampleFiles.Read(UsPat), UsPat);

        Assert.True(result.Succeeded, string.Join("; ", result.Diagnostics));
        Assert.Empty(result.Diagnostics);
        var map = result.Value!;
        Assert.Equal("US-PAT", map.SignalMapId);
        Assert.Equal(4, map.Entries.Count);

        var ctnf = map.Entries[0];
        Assert.Equal("US-PAT-0001", ctnf.Id);
        Assert.Equal("USPTO_PATENTS", ctnf.Source);
        Assert.Equal(SignalMapKind.IfwDocumentCode, ctnf.SignalKind);
        Assert.Equal(SignalMapPrecedence.StructuredCode, ctnf.Precedence);
        Assert.Equal(SignalMapMatchMode.Exact, ctnf.MatchMode);
        Assert.Equal("CTNF", ctnf.Value);
        Assert.Equal("US.PAT.OA.NONFINAL.MAILED", ctnf.ActionTypeCode);
        Assert.Equal(SignalMapBaseDate.MailDate, ctnf.BaseDate);
        Assert.Equal(SignalMapTrust.Green, ctnf.MaxTrust);
        Assert.Equal(new NodaTime.LocalDate(2000, 1, 1), ctnf.Effective.From);
        Assert.Null(ctnf.Effective.To);
        Assert.Equal(["US"], ctnf.Scope.Offices);
        Assert.Equal(["us-pat/ctnf-001"], ctnf.Fixtures);
        var fact = Assert.Single(ctnf.Facts);
        Assert.Equal(("mailDate", "mailDate"), (fact.Name, fact.From));

        var noa = map.Entries[2];
        Assert.Equal(SignalMapPrecedence.DocumentCode, noa.Precedence);
        Assert.Equal([ContentIpType.Patent, ContentIpType.Design], noa.Scope.IpTypes);

        var phrase = map.Entries[3];
        Assert.Equal(SignalMapKind.TitlePhrase, phrase.SignalKind);
        Assert.Equal(SignalMapPrecedence.TitlePhrase, phrase.Precedence);
        Assert.Equal(SignalMapMatchMode.Phrase, phrase.MatchMode);
        Assert.Equal(SignalMapTrust.Yellow, phrase.MaxTrust);
        Assert.Equal(SignalMapBaseDate.DocumentDate, phrase.BaseDate);
    }

    [Fact(DisplayName = "FR-29: every valid signal-map example loads")]
    public void EveryValidExampleLoads()
    {
        var names = CatalogExampleFiles.Names("signal-map", "valid");

        Assert.NotEmpty(names);
        foreach (var name in names)
        {
            var result = SignalMapLoader.Load(CatalogExampleFiles.Read(name), name);
            Assert.True(result.Succeeded, name + ": " + string.Join("; ", result.Diagnostics));
        }
    }

    [Fact(DisplayName = "Design 9.0: precedence is ordered, structured code first, the AI interpreter has no tier")]
    public void PrecedenceOrder()
    {
        Assert.True(SignalMapPrecedence.StructuredCode < SignalMapPrecedence.DocumentCode);
        Assert.True(SignalMapPrecedence.DocumentCode < SignalMapPrecedence.TitlePhrase);
        Assert.Equal(["documentCode", "structuredCode", "titlePhrase"], ContentEnumNames.AllNames<SignalMapPrecedence>());
    }

    [Fact(DisplayName = "Negative: an unknown precedence kind fails to load, and the message lists the closed set")]
    public void UnknownPrecedenceKindFailsToLoad()
    {
        var file = "signal-map.invalid.unknown-precedence.json";

        var result = SignalMapLoader.Load(CatalogExampleFiles.Read(file), file);

        Assert.Null(result.Value);
        Assert.False(result.Succeeded);
        var error = Assert.Single(result.Errors);
        Assert.Equal("UNKNOWN-VALUE", error.Id);
        Assert.Equal("/entries/0/precedence", error.Pointer);
        Assert.Equal(file + "#/entries/0/precedence", error.Location);
        Assert.Contains("aiInterpreter", error.Message, StringComparison.Ordinal);
        Assert.Contains("structuredCode, titlePhrase", error.Message, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "Negative: precedence is matched exactly; a different case is an unknown kind too")]
    public void PrecedenceIsCaseSensitive()
    {
        var json = CatalogExampleFiles.Edit(CatalogExampleFiles.Read(UsPat), root => root["entries"]![0]!["precedence"] = "StructuredCode");

        var error = Assert.Single(SignalMapLoader.Load(json).Errors);

        Assert.Equal("UNKNOWN-VALUE", error.Id);
        Assert.Equal("/entries/0/precedence", error.Pointer);
    }

    [Fact(DisplayName = "FR-29: every invalid signal-map example fails to load")]
    public void EveryInvalidExampleFails()
    {
        var names = CatalogExampleFiles.Names("signal-map", "invalid");

        Assert.Equal(2, names.Count);
        foreach (var name in names)
        {
            var result = SignalMapLoader.Load(CatalogExampleFiles.Read(name), name);
            Assert.Null(result.Value);
            Assert.NotEmpty(result.Errors);
        }
    }

    [Fact(DisplayName = "Design 9.0: a title phrase cannot earn green")]
    public void TitlePhraseCannotBeGreen()
    {
        var file = "signal-map.invalid.title-phrase-green.json";

        var error = Assert.Single(SignalMapLoader.Load(CatalogExampleFiles.Read(file), file).Errors);

        Assert.Equal("SIGNALMAP-MAX-TRUST", error.Id);
        Assert.Equal("/entries/3/maxTrust", error.Pointer);
        Assert.Equal("US-PAT-0004", error.Code);
    }

    [Fact(DisplayName = "Negative: a duplicate entry id is a load error naming the id and both locations")]
    public void DuplicateEntryIdIsAnError()
    {
        var json = CatalogExampleFiles.Edit(CatalogExampleFiles.Read(UsPat), root => root["entries"]![1]!["id"] = "US-PAT-0001");

        var result = SignalMapLoader.Load(json, "signal-map/US-PAT.json");

        Assert.Null(result.Value);
        var error = Assert.Single(result.Errors);
        Assert.Equal("SIGNALMAP-DUPLICATE-ID", error.Id);
        Assert.Equal("US-PAT-0001", error.Code);
        Assert.Equal("signal-map/US-PAT.json#/entries/1/id", error.Location);
        Assert.Contains("/entries/0/id", error.Message, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "Design 9.0: a notification-fiction base date names its fiction, and no other base date does")]
    public void FictionRules()
    {
        var missing = CatalogExampleFiles.Edit(CatalogExampleFiles.Read(UsPat), root => root["entries"]![0]!["baseDate"] = "notificationFiction");
        var stray = CatalogExampleFiles.Edit(CatalogExampleFiles.Read(UsPat), root => root["entries"]![0]!["fiction"] = "EPO.R126");
        var good = CatalogExampleFiles.Edit(
            CatalogExampleFiles.Read(UsPat),
            root =>
            {
                root["entries"]![0]!["baseDate"] = "notificationFiction";
                root["entries"]![0]!["fiction"] = "EPO.R126";
            });

        Assert.Equal("SIGNALMAP-FICTION-REQUIRED", Assert.Single(SignalMapLoader.Load(missing).Errors).Id);
        var forbidden = Assert.Single(SignalMapLoader.Load(stray).Errors);
        Assert.Equal("SIGNALMAP-FICTION-FORBIDDEN", forbidden.Id);
        Assert.Equal("/entries/0/fiction", forbidden.Pointer);
        Assert.Equal("EPO.R126", SignalMapLoader.Load(good).Value!.Entries[0].Fiction);
    }

    [Fact(DisplayName = "Design 9.0: a code matches by exact or prefix, a phrase by exact or phrase, and a code value has no spaces")]
    public void MatchModeAndValueRules()
    {
        var prefix = CatalogExampleFiles.Edit(CatalogExampleFiles.Read(UsPat), root => root["entries"]![0]!["matchMode"] = "prefix");
        var codeAsPhrase = CatalogExampleFiles.Edit(CatalogExampleFiles.Read(UsPat), root => root["entries"]![0]!["matchMode"] = "phrase");
        var phraseAsPrefix = CatalogExampleFiles.Edit(CatalogExampleFiles.Read(UsPat), root => root["entries"]![3]!["matchMode"] = "prefix");
        var codeWithSpaces = CatalogExampleFiles.Edit(CatalogExampleFiles.Read(UsPat), root => root["entries"]![0]!["value"] = "Non Final");
        var phraseAsStructured = CatalogExampleFiles.Edit(CatalogExampleFiles.Read(UsPat), root => root["entries"]![3]!["precedence"] = "structuredCode");

        Assert.True(SignalMapLoader.Load(prefix).Succeeded);
        Assert.Equal("SIGNALMAP-MATCH-MODE", Assert.Single(SignalMapLoader.Load(codeAsPhrase).Errors).Id);
        Assert.Equal("SIGNALMAP-MATCH-MODE", Assert.Single(SignalMapLoader.Load(phraseAsPrefix).Errors).Id);
        Assert.Equal("PATTERN", Assert.Single(SignalMapLoader.Load(codeWithSpaces).Errors).Id);
        Assert.Equal("SIGNALMAP-PRECEDENCE", Assert.Single(SignalMapLoader.Load(phraseAsStructured).Errors).Id);
    }

    [Fact(DisplayName = "Negative: a bad entry id, an unknown source shape, an inverted window and a repeated fact are each reported")]
    public void FieldLevelErrors()
    {
        var badId = CatalogExampleFiles.Edit(CatalogExampleFiles.Read(UsPat), root => root["entries"]![0]!["id"] = "us-pat-1");
        var inverted = CatalogExampleFiles.Edit(CatalogExampleFiles.Read(UsPat), root => root["entries"]![0]!["effective"]!["to"] = "1999-12-31");
        var badDay = CatalogExampleFiles.Edit(CatalogExampleFiles.Read(UsPat), root => root["entries"]![0]!["effective"]!["from"] = "2001-02-30");
        var repeated = CatalogExampleFiles.Edit(
            CatalogExampleFiles.Read(UsPat),
            root => root["entries"]![0]!["facts"]!.AsArray().Add(System.Text.Json.Nodes.JsonNode.Parse("{\"name\":\"mailDate\",\"from\":\"documentBody\"}")));

        Assert.Contains(SignalMapLoader.Load(badId).Errors, e => e.Id == "PATTERN" && e.Pointer == "/entries/0/id");
        Assert.Contains(SignalMapLoader.Load(inverted).Errors, e => e.Id == "WINDOW-INVERTED" && e.Pointer == "/entries/0/effective/to");
        Assert.Contains(SignalMapLoader.Load(badDay).Errors, e => e.Id == "INVALID-DATE" && e.Pointer == "/entries/0/effective/from");
        Assert.Contains(SignalMapLoader.Load(repeated).Errors, e => e.Id == "SIGNALMAP-DUPLICATE-FACT" && e.Pointer == "/entries/0/facts/1/name");
    }

    [Fact(DisplayName = "SV-24: a signal map is checked against the catalog: unknown target Action types and undeclared facts are errors")]
    public void SignalMapIsCheckedAgainstTheCatalog()
    {
        var catalog = CatalogSet.Load([new CatalogSource("catalog/US-PAT.json", CatalogExampleFiles.Read("catalog.valid.us-pat.json"))]).Value!;
        var map = SignalMapLoader.Load(CatalogExampleFiles.Read(UsPat)).Value!;

        var diagnostics = SignalMapCatalogCheck.Check(map, catalog, "signal-map/US-PAT.json");

        // The catalog example is a slice: it has the non-final Action type, but not the final rejection or allowance ones.
        Assert.Equal(
            ["US.PAT.OA.FINAL.MAILED", "US.PAT.ALLOWANCE.MAILED", "US.PAT.ALLOWANCE.MAILED"],
            diagnostics.Where(d => d.Id == "SIGNALMAP-UNKNOWN-ACTION").Select(d => d.Code));
        Assert.Equal(3, diagnostics.Count);
        Assert.Equal("signal-map/US-PAT.json#/entries/1/actionTypeCode", diagnostics[0].Location);

        var otherDeclaredFact = CatalogExampleFiles.Edit(CatalogExampleFiles.Read(UsPat), root => root["entries"]![0]!["facts"]![0]!["name"] = "shortenedPeriod");
        var undeclaredFact = CatalogExampleFiles.Edit(CatalogExampleFiles.Read(UsPat), root => root["entries"]![0]!["facts"]![0]!["name"] = "stated");

        Assert.DoesNotContain(
            SignalMapCatalogCheck.Check(SignalMapLoader.Load(otherDeclaredFact).Value!, catalog),
            d => d.Id == "SIGNALMAP-UNDECLARED-FACT");
        var bad = Assert.Single(
            SignalMapCatalogCheck.Check(SignalMapLoader.Load(undeclaredFact).Value!, catalog),
            d => d.Id == "SIGNALMAP-UNDECLARED-FACT");
        Assert.Equal("stated", bad.Code);
        Assert.Equal("#/entries/0/facts/0/name", bad.Location);
    }

    [Fact(DisplayName = "500b must-fire: a map that writes an Action type's code in small letters does not load, so a signal always carries the catalog's own spelling")]
    public void ACodeInSmallLetters_DoesNotLoad()
    {
        var small = CatalogExampleFiles.Edit(CatalogExampleFiles.Read(UsPat), root =>
            root["entries"]![0]!["actionTypeCode"] = root["entries"]![0]!["actionTypeCode"]!.GetValue<string>().ToLowerInvariant());

        var error = Assert.Single(SignalMapLoader.Load(small).Errors);

        Assert.Equal(("PATTERN", "/entries/0/actionTypeCode"), (error.Id, error.Pointer));
    }
}
