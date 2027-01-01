using System.Diagnostics.Metrics;
using System.Text.Json;
using FluentAssertions;
using Sprk.Bff.Api.Api.Ai;
using Sprk.Bff.Api.Models.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.Memory;
using Sprk.Bff.Api.Services.Ai.Safety;
using Sprk.Bff.Api.Telemetry;
using Sprk.Bff.Api.Tests.TestSupport;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Ai;

/// <summary>
/// The check of sent texts (<see cref="SentTextCheck"/>) and of the texts that are saved (<see cref="SavedTextCheck"/>), and the closed
/// lists of the values that a page sends about itself.
/// </summary>
public class SentTextCheckTests
{
    public static TheoryData<PromptShieldResult, SentTextUse> Answers => new()
    {
        { PromptShieldResult.Safe(1), SentTextUse.Allowed },
        { new PromptShieldResult(true, PromptShieldBlockReason.DocumentInjection, "DocumentAttack", [0], 1), SentTextUse.Refused },
        { PromptShieldResult.FailOpenInputNotAccepted(1), SentTextUse.NotInFull },
        { PromptShieldResult.FailOpen(1), SentTextUse.NoAnswer },
    };

    [Theory]
    [MemberData(nameof(Answers))]
    public async Task EachAnswerOfTheServiceIsOneOutcome(PromptShieldResult answer, SentTextUse expected)
    {
        var shield = new FakeFileCheck { Answer = answer };

        (await FakeFileCheck.BuildSent(shield).CheckAsync(SentTextRoute.Refine, ["a text"], default)).Should().Be(expected);
        (await new SavedTextCheck(FakeFileCheck.BuildSent(shield)).CheckAsync("title", "content", default)).Should().Be(expected);
        shield.Checked.Should().HaveCount(2);
    }

    [Theory]
    [InlineData(true, SentTextUse.NoAnswer)]
    [InlineData(false, SentTextUse.Allowed)]
    public async Task WithoutTheService_TheSwitchDecides(bool isOn, SentTextUse expected) =>
        (await FakeFileCheck.BuildSent(null, isOn).CheckAsync(SentTextRoute.Dispatch, ["a text"], default)).Should().Be(expected);

    [Fact]
    public async Task SwitchedOff_NothingIsAsked()
    {
        var shield = new FakeFileCheck();

        (await FakeFileCheck.BuildSent(shield, isOn: false).CheckAsync(SentTextRoute.Refine, [FakeFileCheck.Marker], default))
            .Should().Be(SentTextUse.Allowed);

        shield.Checked.Should().BeEmpty();
    }

    [Fact]
    public async Task TheTextsGoInAsOneText_InTheOrderGiven()
    {
        var shield = new FakeFileCheck();

        await FakeFileCheck.BuildSent(shield).CheckAsync(SentTextRoute.Refine, ["one", null, "  ", "two", "three"], default);

        shield.Checked.Should().Equal("one\ntwo\nthree");
    }

    [Fact]
    public async Task WithoutATextNothingIsAsked()
    {
        var shield = new FakeFileCheck();

        (await FakeFileCheck.BuildSent(shield).CheckAsync(SentTextRoute.Dispatch, [null, " "], default)).Should().Be(SentTextUse.Allowed);

        shield.Checked.Should().BeEmpty();
    }

    [Fact]
    public async Task OnlyAnAllowedTextIsNotAskedAgain()
    {
        var shield = new FakeFileCheck();
        var check = FakeFileCheck.BuildSent(shield);

        for (var i = 0; i < 2; i++)
        {
            await check.CheckAsync(SentTextRoute.Dispatch, ["allowed"], default);
            await check.CheckAsync(SentTextRoute.Dispatch, [FakeFileCheck.Marker], default);
        }

        shield.Checked.Should().Equal("allowed", FakeFileCheck.Marker, FakeFileCheck.Marker);
    }

    [Fact]
    public void EachOutcomeHasItsSentence()
    {
        SentTextCheck.DetailOf(SentTextUse.Refused).Should().Be("This text cannot be used.");
        SentTextCheck.DetailOf(SentTextUse.NotInFull).Should().Be("This text is too long to be checked in full. Use a shorter part of it.");
        SentTextCheck.DetailOf(SentTextUse.NoAnswer).Should().Be("This text could not be checked right now. Try again shortly.");
        SavedTextCheck.DetailOf(SentTextUse.NotInFull).Should().Be(SavedTextCheck.NotInFullDetail)
            .And.NotContain("shortly");
    }

    [Fact]
    public async Task ChecksAreCountedByRouteAndOutcome()
    {
        var counted = new List<string>();
        var isOurs = false;
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, l) =>
        {
            // ReSharper disable once AccessToModifiedClosure — the instruments of this test are made on its own thread.
            if (isOurs && instrument.Name == "ai_safety_sent_text_checks_total")
            {
                l.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((_, value, tags, _) =>
            counted.Add($"{value} " + string.Join(' ', tags.ToArray().Select(t => $"{t.Key}={t.Value}"))));
        listener.Start();
        isOurs = true;
        using var telemetry = new PromptShieldTelemetry();
        isOurs = false;
        var check = FakeFileCheck.BuildSent(new FakeFileCheck(), telemetry: telemetry);

        await check.CheckAsync(SentTextRoute.Refine, ["a text"], default);
        await check.CheckAsync(SentTextRoute.Dispatch, [FakeFileCheck.Marker], default);
        await check.CheckAsync(SentTextRoute.Saved, [FakeFileCheck.NotInFullMarker], default);
        await FakeFileCheck.BuildSent(null, telemetry: telemetry).CheckAsync(SentTextRoute.Dispatch, ["a text"], default);

        counted.Should().Equal(
            "1 route=refine outcome=allowed",
            "1 route=dispatch outcome=refused",
            "1 route=saved outcome=not_in_full",
            "1 route=dispatch outcome=no_answer");
    }

    [Theory]
    [InlineData("email", "email")]
    [InlineData("document", "document")]
    [InlineData("Compose-Doc", "compose-doc")]
    [InlineData("matter-grid", "matter-grid")]
    [InlineData("dashboard", "dashboard")]
    [InlineData("calendar", "calendar")]
    [InlineData("something else", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void AContextTypeIsOneOfTheList_OrNone(string? sent, string? expected)
    {
        var body = JsonSerializer.Serialize(new { contextType = sent, activeContext = new { contextType = sent, tabId = "tab-1" } });

        var request = JsonSerializer.Deserialize<ChatSuggestRequest>(body, JsonSerializerOptions.Web)!;

        request.ContextType.Should().Be(expected ?? string.Empty);
        request.ActiveContext!.ContextType.Should().Be(expected);
        request.ActiveContext.TabId.Should().Be("tab-1");
    }

    [Theory]
    [InlineData("entityrecord", "entityrecord")]
    [InlineData("entitylist", "entitylist")]
    [InlineData("dashboard", "dashboard")]
    [InlineData("webresource", "webresource")]
    [InlineData("custom", "custom")]
    [InlineData("something else", "unknown")]
    [InlineData(" ", null)]
    [InlineData(null, null)]
    public void APageTypeIsOneOfTheList_OrUnknown(string? sent, string? expected)
    {
        var body = JsonSerializer.Serialize(new { entityType = "sprk_matter", entityId = "id-1", pageType = sent });

        JsonSerializer.Deserialize<ChatHostContext>(body, JsonSerializerOptions.Web)!.PageType.Should().Be(expected);
        (new ChatHostContext("sprk_matter", "id-1") with { PageType = sent }).PageType.Should().Be(expected);
    }
}
