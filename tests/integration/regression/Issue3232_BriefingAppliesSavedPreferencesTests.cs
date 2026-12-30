// Regression test for GitHub #3232 (found by spaarkeai-mcp-bff-api-r2 task 034, D-034-2).
//
// The Spaarke Console reads the caller's own Daily Digest preference row (sprk_userpreferences, sprk_preferencetype 100000002) in the browser, sends
// its windows to POST /api/ai/daily-briefing/render and drops its disabled channels itself. spaarke_get_briefing never read that row, so a user with a
// narrower window or a switched-off section saw a different briefing in Copilot than in the Console.
//
// WHAT RUNS: the REAL BFF host (BriefingProgramHostFactory: Program, the MCP route, the real DailyBriefingEndpoints rules and the real
// DailyDigestPreferenceReader) over module-boundary doubles only: the coded composite, the systemuser lookup and the caller-context read seam
// (IImpersonatedCommunicationQuery, which answers the saved row of the user the read is made AS). The Console's own rules are pinned in
// src/client/shared/Spaarke.DailyBriefing.Components (preferencesService.ts, DailyBriefingApp.tsx).

using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Logging;
using Sprk.Bff.Api.Api.Ai;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Briefing;
using Sprk.Bff.Api.Services.Ai.Narrators;
using Sprk.Bff.Api.Tests.Api.Mcp.Briefing;
using Sprk.Bff.Api.Tests.Api.Mcp.Portfolio;
using Sprk.Bff.Api.Tests.TestInfrastructure.SharedHost;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.Regression;

public sealed class Issue3232_BriefingAppliesSavedPreferencesTests
    : SharedHostTest<Issue3232_BriefingAppliesSavedPreferencesTests.Host>, IClassFixture<Issue3232_BriefingAppliesSavedPreferencesTests.Host>
{
    private static readonly Guid OidA = Guid.Parse("3232aaaa-0000-4000-8000-000000000001");
    private static readonly Guid OidB = Guid.Parse("3232bbbb-0000-4000-8000-000000000001");

    // The briefing factory carries the doubles and what they recorded; the host is the one the factory derives in the fixture.
    private readonly BriefingProgramHostFactory _factory;
    private readonly WebApplicationFactory<Program> _host;

    public Issue3232_BriefingAppliesSavedPreferencesTests(Host fixture)
        : base(fixture)
    {
        _factory = fixture.Briefing;
        _host = fixture.Server;
        _factory.Seed(OidA);
        _factory.Seed(OidB);
        _factory.Briefing = TwoChannelBriefing();
    }

    // ---- saved windows ----------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task SavedWindows_AreAppliedWhenTheCallGivesNone()
    {
        _factory.SavePreferences(_factory.SystemUserOf(OidA), """{"disabledChannels":[],"dueWithinDays":2,"timeWindow":"24h","autoPopup":false}""");
        using var client = _host.CreateClient();

        var result = await McpCall.CallAsync(client, GetBriefingTool.Name, null, BriefingProgramHostFactory.MintToken(OidA));

        result.TryGetProperty("isError", out _).Should().BeFalse();
        _factory.LastWindows.Should().BeEquivalentTo(new { DueWithinDays = 2, RecencyHours = 24 });
    }

    [Theory]
    [InlineData("12h", 12)]
    [InlineData("24h", 24)]
    [InlineData("48h", 48)]
    [InlineData("7d", 168)]
    [InlineData("a fortnight", 120)] // the Console's timeWindowToHours answer for a window it does not know
    public async Task SavedTimeWindow_MapsToHoursAsTheConsoleDoes(string timeWindow, int hours)
    {
        _factory.SavePreferences(_factory.SystemUserOf(OidA), $$"""{"timeWindow":"{{timeWindow}}"}""");
        using var client = _host.CreateClient();

        await McpCall.CallAsync(client, GetBriefingTool.Name, null, BriefingProgramHostFactory.MintToken(OidA));

        _factory.LastWindows!.RecencyHours.Should().Be(hours);
        _factory.LastWindows.DueWithinDays.Should().Be(5, "a property the row does not carry is the Console's default");
    }

    [Theory]
    [InlineData(99, 31)] // the render route clamps to 31, as it does for the Console
    [InlineData(0, 5)] // zero or less is the route's default
    [InlineData(-4, 5)]
    [InlineData(3, 3)]
    public async Task SavedDueWithinDays_IsClampedByTheRoutesRules(int saved, int expected)
    {
        _factory.SavePreferences(_factory.SystemUserOf(OidA), $$"""{"dueWithinDays":{{saved}}}""");
        using var client = _host.CreateClient();

        await McpCall.CallAsync(client, GetBriefingTool.Name, null, BriefingProgramHostFactory.MintToken(OidA));

        _factory.LastWindows!.DueWithinDays.Should().Be(expected);
    }

    [Fact]
    public async Task AnExplicitArgumentWins_PerWindow_OverTheSavedValue()
    {
        _factory.SavePreferences(_factory.SystemUserOf(OidA), """{"dueWithinDays":2,"timeWindow":"24h"}""");
        using var client = _host.CreateClient();
        var token = BriefingProgramHostFactory.MintToken(OidA);

        await McpCall.CallAsync(client, GetBriefingTool.Name, new { dueWithinDays = 9 }, token);
        _factory.LastWindows.Should().BeEquivalentTo(new { DueWithinDays = 9, RecencyHours = 24 }, "the omitted window is the saved one");

        await McpCall.CallAsync(client, GetBriefingTool.Name, new { recencyHours = 36 }, token);
        _factory.LastWindows.Should().BeEquivalentTo(new { DueWithinDays = 2, RecencyHours = 36 });

        await McpCall.CallAsync(client, GetBriefingTool.Name, new { dueWithinDays = 7, recencyHours = 48 }, token);
        _factory.LastWindows.Should().BeEquivalentTo(new { DueWithinDays = 7, RecencyHours = 48 });
    }

    // ---- disabled channels ------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task DisabledChannels_AreDroppedFromTheBriefing_ByTheConsolesKeys()
    {
        _factory.SavePreferences(_factory.SystemUserOf(OidA), """{"disabledChannels":["matters","not-a-channel",7]}""");
        using var client = _host.CreateClient();

        var result = await McpCall.CallAsync(client, GetBriefingTool.Name, null, BriefingProgramHostFactory.MintToken(OidA));

        var structured = result.GetProperty("structuredContent");
        structured.GetProperty("channelNarratives").EnumerateArray().Select(c => c.GetProperty("category").GetString())
            .Should().Equal("documents");
        result.GetProperty("content").EnumerateArray().Single().GetProperty("text").GetString()!
            .Should().Contain("1 section(s), 1 highlight(s)", "the model-visible counts are the filtered briefing's");
        structured.GetProperty("tldr").GetProperty("summary").GetString().Should().Be("Two things need you today.", "the Console filters only the channels");
    }

    [Fact]
    public async Task EveryChannelDisabled_IsAnEmptyBriefing_NotAnError()
    {
        _factory.SavePreferences(_factory.SystemUserOf(OidA), """{"disabledChannels":["matters","documents"]}""");
        using var client = _host.CreateClient();

        var result = await McpCall.CallAsync(client, GetBriefingTool.Name, null, BriefingProgramHostFactory.MintToken(OidA));

        result.TryGetProperty("isError", out _).Should().BeFalse();
        result.GetProperty("structuredContent").GetProperty("channelNarratives").GetArrayLength().Should().Be(0);
    }

    // ---- defaults ---------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task NoSavedRow_IsTheConsolesDefaults_AndEveryChannel()
    {
        using var client = _host.CreateClient();

        var result = await McpCall.CallAsync(client, GetBriefingTool.Name, null, BriefingProgramHostFactory.MintToken(OidA));

        _factory.LastWindows.Should().BeEquivalentTo(new { DueWithinDays = 5, RecencyHours = 168 });
        result.GetProperty("structuredContent").GetProperty("channelNarratives").GetArrayLength().Should().Be(2);
        _factory.PreferenceReads.Should().ContainSingle("the row was asked for, and there was none");
    }

    [Theory]
    [InlineData("{not json")]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("[1,2]")]
    [InlineData("\"text\"")]
    [InlineData("""{"dueWithinDays":"3","timeWindow":24,"disabledChannels":"matters"}""")] // every property the wrong type
    public async Task AnUnusableRow_IsTheConsolesDefaults_AndTheBriefingStillSucceeds(string saved)
    {
        _factory.SavePreferences(_factory.SystemUserOf(OidA), saved);
        using var client = _host.CreateClient();

        var result = await McpCall.CallAsync(client, GetBriefingTool.Name, null, BriefingProgramHostFactory.MintToken(OidA));

        result.TryGetProperty("isError", out _).Should().BeFalse();
        _factory.LastWindows.Should().BeEquivalentTo(new { DueWithinDays = 5, RecencyHours = 168 });
        result.GetProperty("structuredContent").GetProperty("channelNarratives").GetArrayLength().Should().Be(2);
    }

    [Fact]
    public async Task AFailedRead_IsTheDefaults_TheBriefingStillSucceeds_AndTheLogCarriesOnlyAnOutcomeCode()
    {
        const string leaky = "dataverse said: preferences of Jane Roe, dueWithinDays 2";
        _factory.SavePreferences(_factory.SystemUserOf(OidA), """{"dueWithinDays":2,"disabledChannels":["matters"]}""");
        _factory.PreferenceReadFault = new InvalidOperationException(leaky);
        var logs = Fixture.Logs;
        using var client = _host.CreateClient();

        var result = await McpCall.CallAsync(client, GetBriefingTool.Name, null, BriefingProgramHostFactory.MintToken(OidA));

        result.TryGetProperty("isError", out _).Should().BeFalse("a failed preference read never fails the briefing");
        _factory.LastWindows.Should().BeEquivalentTo(new { DueWithinDays = 5, RecencyHours = 168 });
        result.GetProperty("structuredContent").GetProperty("channelNarratives").GetArrayLength().Should().Be(2);
        result.GetRawText().Should().NotContain(leaky);
        logs.Messages.Should().Contain(m => m.Contains(DailyDigestPreferenceReader.OutcomeReadFailed, StringComparison.Ordinal));
        logs.Messages.Should().OnlyContain(m => !m.Contains("Jane Roe") && !m.Contains(leaky), "a log line carries an outcome code, never a name or a preference value");
    }

    // ---- as the caller ----------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ThePreferenceRead_RunsAsTheTokensCaller_AndEachCallerGetsTheirOwnRow()
    {
        var userA = _factory.SystemUserOf(OidA);
        var userB = _factory.SystemUserOf(OidB);
        _factory.SavePreferences(userA, """{"dueWithinDays":2,"disabledChannels":["matters"]}""");
        using var client = _host.CreateClient();

        var forA = await McpCall.CallAsync(client, GetBriefingTool.Name, null, BriefingProgramHostFactory.MintToken(OidA));
        var forB = await McpCall.CallAsync(client, GetBriefingTool.Name, null, BriefingProgramHostFactory.MintToken(OidB));

        _factory.PreferenceReads.Select(r => r.AsSystemUserId).Should().Equal(userA, userB);
        _factory.PreferenceReads.Should().OnlyContain(r => r.EntitySet == "sprk_userpreferences"
            && r.Query!.Contains("sprk_preferencetype eq 100000002", StringComparison.Ordinal));
        _factory.PreferenceReads[0].Query.Should().Contain(userA.ToString("D")).And.NotContain(userB.ToString("D"));
        _factory.RenderCalls.Select(c => c.Windows.DueWithinDays).Should().Equal(2, 5);
        forA.GetProperty("structuredContent").GetProperty("channelNarratives").GetArrayLength().Should().Be(1);
        forB.GetProperty("structuredContent").GetProperty("channelNarratives").GetArrayLength().Should().Be(2, "B never sees A's switched-off section");
    }

    [Fact]
    public async Task ACallerWithNoSpaarkeUser_ReadsNothing()
    {
        using var client = _host.CreateClient();

        var result = await McpCall.CallAsync(client, GetBriefingTool.Name, null, BriefingProgramHostFactory.MintToken(Guid.Parse("3232cccc-0000-4000-8000-000000000001")));

        result.GetProperty("isError").GetBoolean().Should().BeTrue();
        _factory.PreferenceReads.Should().BeEmpty("no systemuser, so there is no identity to read as: nothing falls back to another caller or to the app");
        _factory.RenderCalls.Should().BeEmpty();
    }

    // ---- the REST route is unchanged --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TheRestRoute_NeverReadsThePreference_NorFiltersChannels_NorChangesItsWindows()
    {
        _factory.SavePreferences(_factory.SystemUserOf(OidA), """{"dueWithinDays":2,"timeWindow":"24h","disabledChannels":["matters"]}""");
        using var client = _host.CreateClient();
        var token = BriefingProgramHostFactory.MintToken(OidA);

        // The Console sends its windows; the route uses them as given.
        using var withWindows = await client.SendAsync(Rest(token, new { dueWithinDays = 7, recencyHours = 48 }));
        var body = JsonDocument.Parse(await withWindows.Content.ReadAsStringAsync()).RootElement;
        _factory.LastWindows.Should().BeEquivalentTo(new { DueWithinDays = 7, RecencyHours = 48 });
        body.GetProperty("channelNarratives").GetArrayLength().Should().Be(2, "the Console drops disabled channels itself; the route returns them all");

        // An empty request keeps the route's own fixed defaults (5 days, the collector's 120 hours), not the saved row and not the tool's.
        using var empty = await client.SendAsync(Rest(token, null));
        empty.IsSuccessStatusCode.Should().BeTrue();
        _factory.LastWindows.Should().BeEquivalentTo(new { DueWithinDays = 5, RecencyHours = 120 });

        _factory.PreferenceReads.Should().BeEmpty("the route has no preference read");
    }

    // ---- the reader's parse, against the Console's mergeWithDefaults -------------------------------------------------------------------

    [Fact]
    public void TheToolsDefaults_AreTheReadersDefaults()
    {
        // The tool (Api/Mcp, which may not name Services/Ai: ADR-013) states the Console defaults as literals; the reader owns them. They must agree.
        GetBriefingTool.DefaultDueWithinDays.Should().Be(DailyDigestPreferences.Defaults.DueWithinDays);
        GetBriefingTool.DefaultRecencyHours.Should().Be(DailyDigestPreferences.Defaults.RecencyHours);
    }

    [Fact]
    public void Parse_ReadsTheConsolesProperties_AndIgnoresTheRest()
    {
        var parsed = DailyDigestPreferenceReader.Parse(
            """{"disabledChannels":["tasks-overdue","documents"],"dueWithinDays":3,"timeWindow":"48h","autoPopup":false,"aiConfidenceThreshold":0.5}""", out var outcome);

        parsed.DisabledChannels.Should().Equal("tasks-overdue", "documents");
        parsed.DueWithinDays.Should().Be(3);
        parsed.RecencyHours.Should().Be(48);
        outcome.Should().Be(DailyDigestPreferenceReader.OutcomeRead);
    }

    [Theory]
    [InlineData("", DailyDigestPreferenceReader.OutcomeEmptyValue)]
    [InlineData(null, DailyDigestPreferenceReader.OutcomeEmptyValue)]
    [InlineData("{oops", DailyDigestPreferenceReader.OutcomeInvalidJson)]
    [InlineData("[]", DailyDigestPreferenceReader.OutcomeInvalidJson)]
    public void Parse_AnythingUnusable_IsTheDefaults_WithAnOutcomeCode(string? raw, string expectedOutcome)
    {
        var parsed = DailyDigestPreferenceReader.Parse(raw, out var outcome);

        parsed.Should().Be(DailyDigestPreferences.Defaults);
        outcome.Should().Be(expectedOutcome);
    }

    // ---- helpers ----------------------------------------------------------------------------------------------------------------------

    private static HttpRequestMessage Rest(string token, object? body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/ai/daily-briefing/render");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null)
        {
            request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        }

        return request;
    }

    private static DailyBriefingNarrateResponse TwoChannelBriefing() => new()
    {
        Tldr = new TldrResult { Summary = "Two things need you today.", KeyTakeaways = ["Review the filing"] },
        ChannelNarratives =
        [
            new ChannelNarrationResult { Category = "matters", Bullets = [new NarrativeBulletDto { Narrative = "A hearing is tomorrow", PrimaryEntityName = "Matter" }] },
            new ChannelNarrationResult { Category = "documents", Bullets = [new NarrativeBulletDto { Narrative = "An agreement was revised", PrimaryEntityName = "Agreement" }] },
        ],
        GeneratedAtUtc = new DateTimeOffset(2026, 12, 6, 8, 0, 0, TimeSpan.Zero),
    };

    /// <summary>
    /// The class fixture (bff-test-host-sharing-r1 task 035): ONE host for every test, derived from the briefing factory with a
    /// capturing logger provider attached once (the old failed-read test derived a second host for it). <see cref="Briefing"/> is never
    /// started itself; the doubles it carries are the ones the host uses. The reset clears what a test leaves in them and the capture.
    /// </summary>
    public sealed class Host : SharedHostFixture, IDisposable
    {
        public Host()
        {
            Briefing = new BriefingProgramHostFactory();
            Logs = new CapturedLogs();
            Server = Briefing.WithWebHostBuilder(b => b.ConfigureLogging(l => l.AddProvider(Logs)));
            Register(Briefing.Reset);
            Register(Logs.Clear);
        }

        /// <summary>The factory whose doubles and records the tests read and set; its own host is never built. Never call CreateClient or Services on it; use <c>Server</c> or the doubles.</summary>
        public BriefingProgramHostFactory Briefing { get; }

        /// <summary>The one host, derived from <see cref="Briefing"/> in this constructor.</summary>
        public WebApplicationFactory<Program> Server { get; }

        /// <summary>The formatted text of every entry the host wrote since the current test began.</summary>
        public CapturedLogs Logs { get; }

        public void Dispose()
        {
            Server.Dispose();
            Briefing.Dispose();
        }
    }

    /// <summary>Collects the formatted text of every log entry the host writes, until <see cref="Clear"/>.</summary>
    public sealed class CapturedLogs : ILoggerProvider
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<string> _messages = new();

        public IReadOnlyCollection<string> Messages => _messages.ToArray();

        public void Clear() => _messages.Clear();

        public ILogger CreateLogger(string categoryName) => new Capture(_messages);

        public void Dispose()
        {
        }

        private sealed class Capture(System.Collections.Concurrent.ConcurrentQueue<string> sink) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                sink.Enqueue(formatter(state, exception));
        }
    }
}

/// <summary>
/// The reader's own read budget (review K2, #3232). A stalled preference read must fall back to the defaults within
/// <see cref="DailyDigestPreferenceReader.ReadTimeout"/> rather than spend the briefing's whole budget; the caller's own
/// cancellation still propagates.
/// </summary>
public sealed class Issue3232_PreferenceReadBudgetTests
{
    private sealed class StallingQuery : Sprk.Bff.Api.Services.Communication.IImpersonatedCommunicationQuery
    {
        public async Task<IReadOnlyList<Dictionary<string, JsonElement>>> QueryAsync(
            string entitySetName, string? odataQuery, Guid callerSystemUserId, CancellationToken ct)
        {
            await Task.Delay(Timeout.Infinite, ct);
            return [];
        }
    }

    [Fact]
    public async Task AStalledRead_GivesTheDefaults_WithinTheReadBudget()
    {
        var reader = new DailyDigestPreferenceReader(new StallingQuery(), Microsoft.Extensions.Logging.Abstractions.NullLogger<DailyDigestPreferenceReader>.Instance);
        var started = System.Diagnostics.Stopwatch.StartNew();

        var result = await reader.ReadAsync(Guid.NewGuid(), CancellationToken.None);

        result.Should().Be(DailyDigestPreferences.Defaults);
        started.Elapsed.Should().BeLessThan(DailyDigestPreferenceReader.ReadTimeout + TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task TheCallersOwnCancellation_StillPropagates()
    {
        var reader = new DailyDigestPreferenceReader(new StallingQuery(), Microsoft.Extensions.Logging.Abstractions.NullLogger<DailyDigestPreferenceReader>.Instance);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        var act = () => reader.ReadAsync(Guid.NewGuid(), cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }
}
