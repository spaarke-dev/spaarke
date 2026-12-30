using System.Text.Json;
using FluentAssertions;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Services.Ai.Sessions;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Ai.Sessions;

/// <summary>What a save makes of the tabs already stored (<see cref="SessionTabMerge"/>).</summary>
public class SessionTabMergeTests
{
    private const string Document = "0f8fad5b-d9cb-469f-a165-70867728950e";

    private const string Other = "7c9e6679-7425-40de-944b-e07fc1f90ae7";

    [Fact]
    public void AStoredTabWithoutADraftThatIsAbsent_WasClosed() =>
        SessionTabMerge.Merge([Compose("a", $$"""{"sprkDocumentId":"{{Document}}"}"""), Empty("b")], [Empty("b")]).Select(t => t.Id).Should().Equal("b");

    [Fact]
    public void AnAbsentTabTheWindowDoesNotKnow_WasAddedByAnotherOne_AndIsKept() =>
        SessionTabMerge.Merge([Empty("a"), Empty("b")], [Empty("b")], knownTabIds: ["b"]).Should().Equal(Empty("b"), Empty("a"));

    [Fact]
    public void AnAbsentTabTheWindowKnows_WasClosed() =>
        SessionTabMerge.Merge([Empty("a"), Empty("b")], [Empty("b")], knownTabIds: ["a", "b"]).Should().Equal(Empty("b"));

    [Fact]
    public void AnAbsentTabNamedClosed_IsRemoved_AlsoWhenTheWindowDoesNotKnowIt() =>
        SessionTabMerge.Merge([Empty("a"), Empty("b")], [Empty("b")], closedTabIds: ["a"], knownTabIds: []).Should().Equal(Empty("b"));

    [Fact]
    public void AKeptTabWhoseIdAnotherTabOfTheSaveHas_GetsAHeldId()
    {
        var other = new StoredWorkspaceTab("a", "matters-list", null, "Matters");

        var merged = SessionTabMerge.Merge([Empty("a"), other], [Empty("a")], knownTabIds: []);

        merged.Should().Equal(Empty("a"), other with { Id = "a-held1" });
    }

    [Fact]
    public void AStoredDraftWhoseTabIsAbsent_IsKept_UnlessItsTabIsNamedClosed()
    {
        SessionTabMerge.Merge([Draft("a", "one"), Empty("b")], [Empty("b")]).Should().Equal(Empty("b"), Draft("a", "one"));
        SessionTabMerge.Merge([Draft("a", "one"), Empty("b")], [Empty("b")], closedTabIds: ["a"]).Should().Equal(Empty("b"));
        SessionTabMerge.Merge([Draft("a", "one"), Empty("b")], [Empty("b")], discardedDraftTabIds: ["a"]).Should().Equal(Empty("b"));
    }

    [Theory]
    [InlineData("document-viewer", "null")]
    [InlineData("compose", """{"compose":{"sprkDocumentId":"$OTHER"}}""")]
    [InlineData("compose", """{"compose":{"speDriveItemId":"01ABCDEFGHIJKLMNOPQRSTUVWXYZ234567"}}""")]
    [InlineData("compose", """{"compose":{"draft":{"ledgerRef":"loop@t9"}}}""")]
    [InlineData("compose", """{"compose":{"draft":{"html":"two"}}}""")]
    public void AnIdThatNamesOtherContentNow_KeepsTheStoredDraftInATabOfItsOwn(string widgetType, string data)
    {
        var sent = new StoredWorkspaceTab("a", widgetType, Parse(data.Replace("$OTHER", Other)), "x");

        var merged = SessionTabMerge.Merge([Draft("a", "one")], [sent]);

        merged.Select(t => (t.Id, t.WidgetType)).Should().Equal(("a", widgetType), ("a-held1", "compose"));
        SessionTabContentRules.DraftHtmlOf(merged[0]).Should().Be(data.Contains("two") ? "two" : null);
        SessionTabContentRules.DraftHtmlOf(merged[1]).Should().Be("one");
    }

    [Fact]
    public void OneDraft_DoesNotMultiply_WhenTwoWindowsKeepSavingTheSameId()
    {
        List<StoredWorkspaceTab> stored = [Draft("a", "one")];
        for (var save = 0; save < 6; save++)
        {
            stored = SessionTabMerge.Merge(stored, [Draft("a", save % 2 == 0 ? "two" : "one")]);

            stored.Select(SessionTabContentRules.DraftHtmlOf).Should().BeEquivalentTo("one", "two");
            stored.Select(t => t.Id).Should().OnlyHaveUniqueItems();
        }

        var held = stored.Single(t => t.Id != "a").Id;
        SessionTabMerge.Merge(stored, [Draft("a", "one")], closedTabIds: [held]).Select(SessionTabContentRules.DraftHtmlOf).Should().Equal("one");
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("""{"compose":{}}""")]
    [InlineData("""{"compose":{"analysisId":"$OTHER"}}""")]
    [InlineData("""{"compose":{"sprkDocumentId":"$DOC","speDriveItemId":"01ZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZ"}}""")]
    [InlineData("""{"compose":{"sprkDocumentId":"$DOC","analysisId":"$OTHER","draft":{"html":"one"}}}""")]
    public void ADraftThatIsKept_KeepsEverythingItBelongsTo(string sentData)
    {
        var stored = Compose("a", $$$"""
            {"sprkDocumentId":"{{{Document}}}","speDriveItemId":"01ABCDEFGHIJKLMNOPQRSTUVWXYZ234567","speDriveId":"b!AbCdEfGhIjKlMnOpQrStUvWxYz0123456789-_AbCdEf","analysisId":"{{{Document}}}","draft":{"ledgerRef":"loop@t1","html":"one"}}
            """);

        var merged = SessionTabMerge.Merge(
            [stored], [new StoredWorkspaceTab("a", "compose", Parse(sentData.Replace("$OTHER", Other).Replace("$DOC", Document)), "Compose")]);

        JsonElement.DeepEquals(merged.Single().WidgetData!.Value, stored.WidgetData!.Value).Should().BeTrue(merged.Single().WidgetData!.Value.GetRawText());
    }

    [Fact]
    public void ASettingSentWithoutTheText_IsSavedBesideTheDraft()
    {
        var merged = SessionTabMerge.Merge([Draft("a", "one")], [Compose("a", """{"reviewDepth":"quick"}""")]);

        merged.Single().WidgetData!.Value.GetProperty("compose").GetProperty("reviewDepth").GetString().Should().Be("quick");
        SessionTabContentRules.DraftHtmlOf(merged.Single()).Should().Be("one");
    }

    [Fact]
    public void AnAnalysisIsAdded_OnlyWithTheDraftItself_AndNeverReplaced()
    {
        string? AnalysisOf(StoredWorkspaceTab stored, string sent) => SessionTabContentRules.ComposeOf(
            SessionTabMerge.Merge([stored], [Compose("a", sent)]).Single())?.AnalysisId?.ToString();

        AnalysisOf(Draft("a", "one"), $$$"""{"analysisId":"{{{Other}}}","draft":{"html":"one"}}""").Should().Be(Other);
        AnalysisOf(Draft("a", "one"), $$"""{"analysisId":"{{Other}}"}""").Should().BeNull();
        AnalysisOf(
            Compose("a", $$$"""{"analysisId":"{{{Document}}}","draft":{"html":"one"}}"""),
            $$$"""{"analysisId":"{{{Other}}}","draft":{"html":"one"}}""").Should().Be(Document);
    }

    [Theory]
    [InlineData(StoredWorkspaceTab.WithheldNow)]
    [InlineData(StoredWorkspaceTab.WithheldBefore)]
    public void AWithheldTabThatIsAbsent_IsKept_UnlessThePersonClosedIt(string withheld)
    {
        var tab = Draft("a", "one") with { Withheld = withheld };

        SessionTabMerge.Merge([tab], [Empty("b")]).Should().Equal(Empty("b"), tab);
        SessionTabMerge.Merge([tab], [Empty("b")], closedTabIds: ["a"]).Select(t => t.Id).Should().Equal("b");
    }

    [Fact]
    public void AWithheldTabSavedBackEmpty_KeepsItsDraft()
    {
        var tab = Draft("a", "one") with { Withheld = StoredWorkspaceTab.WithheldNow };

        SessionTabMerge.Merge([tab], [Empty("a")]).Should().Equal(tab);
    }

    [Fact]
    public void AWithheldTabThePersonPutSomethingElseIn_KeepsBoth()
    {
        var tab = Draft("a", "one") with { Withheld = StoredWorkspaceTab.WithheldNow };

        var merged = SessionTabMerge.Merge([tab], [Draft("a", "two")]);

        merged.Select(t => (t.Id, SessionTabContentRules.DraftHtmlOf(t), t.Withheld)).Should().Equal(
            ("a", "two", null), ("a-held1", "one", StoredWorkspaceTab.WithheldNow));
        SessionTabMerge.Merge(merged, [Draft("a", "two")]).Should().HaveCount(2, "the browser has not been given the second tab yet");
    }

    [Fact]
    public void ADraftThePersonDiscarded_IsRemoved_AndItsTabStays()
    {
        var withheld = Draft("a", "one") with { Withheld = StoredWorkspaceTab.WithheldNow };

        SessionTabContentRules.DraftHtmlOf(SessionTabMerge.Merge([withheld], [Empty("a")], discardedDraftTabIds: ["a"]).Single()).Should().BeNull();
        SessionTabContentRules.DraftHtmlOf(SessionTabMerge.Merge([withheld], [], discardedDraftTabIds: ["a"]).Single()).Should().BeNull();
    }

    [Fact]
    public void ADraftThatWasSavedAsADocument_IsRemoved_WhenItsTabIsNamedDiscarded()
    {
        var document = Compose("a", $$"""{"sprkDocumentId":"{{Document}}"}""");

        var saved = SessionTabMerge.Merge([Draft("a", "one")], [document], discardedDraftTabIds: ["a"]).Single();
        saved.WidgetData!.Value.GetRawText().Should().Be(document.WidgetData!.Value.GetRawText());
        SessionTabMerge.Merge([Draft("a", "one")], [document]).Select(SessionTabContentRules.DraftHtmlOf).Should().Equal(null, "one");
    }

    [Fact]
    public void ADraftOfASavedDocument_WhichIsNeverReturned_StaysStored()
    {
        var stored = Compose("a", $$$"""{"sprkDocumentId":"{{{Document}}}","draft":{"html":"one"}}""");

        var merged = SessionTabMerge.Merge([stored], [Compose("a", $$"""{"sprkDocumentId":"{{Document}}"}""")]);

        SessionTabContentRules.DraftHtmlOf(merged.Single()).Should().Be("one");
    }

    [Fact]
    public void ATypeWithoutARow_IsNotStored_AndDoesNotReplaceWhatIs()
    {
        var unknown = new StoredWorkspaceTab("a", "not-a-widget", null, "Acme");

        SessionTabMerge.Merge([], [unknown]).Should().BeEmpty();
        SessionTabMerge.Merge([Draft("a", "one")], [unknown]).Should().Equal(Draft("a", "one"));
    }

    [Fact]
    public void ADraftOverTheLimit_FailsTheSave_UnlessThatDraftIsAlreadyStored()
    {
        var html = new string('x', SessionTabMerge.MaxDraftHtmlBytes + 1);

        var save = () => SessionTabMerge.Merge([], [Draft("a", html)]);

        save.Should().Throw<SdapProblemException>().Which.Code.Should().Be("session.tab-draft-too-large");
        SessionTabContentRules.DraftHtmlOf(SessionTabMerge.Merge([Draft("a", html)], [Draft("a", html)]).Single()).Should().Be(html);
        SessionTabMerge.Merge([], [Draft("a", html[1..])]).Should().ContainSingle();
    }

    [Fact]
    public void ASaveMayAddFiftyTabs_BesideAnyNumberThatIsStored()
    {
        StoredWorkspaceTab[] Lists(string prefix, int count) =>
            Enumerable.Range(1, count).Select(n => new StoredWorkspaceTab($"{prefix}{n}", "matters-list", null, "Matters")).ToArray();
        var stored = Lists("s", 60);

        SessionTabMerge.Merge(stored, [.. stored, .. Lists("n", 50)]).Should().HaveCount(110);
        var save = () => SessionTabMerge.Merge(stored, [.. stored, .. Lists("n", 51)]);

        save.Should().Throw<SdapProblemException>().Which.Code.Should().Be("session.too-many-tabs");
    }

    private static JsonElement? Parse(string data) => data == "null" ? null : JsonDocument.Parse(data).RootElement;

    private static StoredWorkspaceTab Empty(string id) => new(id, "compose", null, "Compose");

    private static StoredWorkspaceTab Draft(string id, string html) =>
        Compose(id, JsonSerializer.Serialize(new { draft = new { html } }));

    private static readonly Dictionary<string, JsonElement> Parsed = [];

    /// <summary>One parsed element per text, so that two equal tabs are equal records.</summary>
    private static StoredWorkspaceTab Compose(string id, string compose)
    {
        lock (Parsed)
        {
            if (!Parsed.TryGetValue(compose, out var data))
            {
                Parsed[compose] = data = JsonDocument.Parse("{\"compose\":" + compose + "}").RootElement;
            }

            return new StoredWorkspaceTab(id, "compose", data, "Compose");
        }
    }
}
