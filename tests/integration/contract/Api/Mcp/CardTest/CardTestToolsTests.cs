// THROWAWAY (branch spike/mcp-card-marker): the dev card test's two tools and its page on the real registration.
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Sprk.Bff.Api.Api.Mcp;
using Xunit;

namespace Sprk.Bff.Api.Tests.Api.Mcp.CardTest;

public sealed class CardTestToolsTests(McpProgramHostFactory factory) : IClassFixture<McpProgramHostFactory>
{
    private async Task<JsonElement> Rpc(string method, object parameters)
    {
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, McpEndpoints.LegalOperationsRoute)
        {
            Content = new StringContent(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 1, method, @params = parameters }), Encoding.UTF8, "application/json"),
        };
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Accept.ParseAdd("text/event-stream");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", McpProgramHostFactory.MintToken(Guid.Parse("66666666-7777-4888-9999-eeeeeeeeeeef")));
        using var response = await client.SendAsync(request);
        var body = (await response.Content.ReadAsStringAsync()).Trim();
        var json = body.StartsWith('{') ? body : body.Split('\n').Single(l => l.StartsWith("data:", StringComparison.Ordinal))[5..];
        return JsonDocument.Parse(json).RootElement.GetProperty("result").Clone();
    }

    [Fact]
    public async Task Show_PutsTheCardCodeOnlyInMeta_AndANewOneEachTime()
    {
        var first = await Rpc("tools/call", new { name = "spaarke_show_card_test", arguments = new { } });
        var second = await Rpc("tools/call", new { name = "spaarke_show_card_test", arguments = new { } });

        var card = first.GetProperty("_meta").GetProperty("spaarke/testMarker").GetString()!;
        card.Should().MatchRegex("^CARD-[0-9A-F]{12}$");
        first.GetProperty("content").GetRawText().Should().NotContain(card).And.Contain("OPEN-");
        first.GetProperty("structuredContent").GetRawText().Should().NotContain(card);
        first.GetProperty("structuredContent").GetProperty("openCode").GetString().Should().StartWith("OPEN-");
        second.GetProperty("_meta").GetProperty("spaarke/testMarker").GetString().Should().NotBe(card);
    }

    [Fact]
    public async Task Reply_IsAppOnly_AnswersACode_AndRefusesOtherArguments()
    {
        var tools = (await Rpc("tools/list", new { })).GetProperty("tools").EnumerateArray().ToList();
        var ui = tools.Single(t => t.GetProperty("name").GetString() == "spaarke_get_card_test_reply").GetProperty("_meta").GetProperty("ui");

        var ok = await Rpc("tools/call", new { name = "spaarke_get_card_test_reply", arguments = new { value = "FIRST-0123456789AB" } });
        var bad = await Rpc("tools/call", new { name = "spaarke_get_card_test_reply", arguments = new { value = new string('x', 41) } });

        ui.GetProperty("visibility").GetRawText().Should().Be("[\"app\"]");
        ok.GetProperty("structuredContent").GetProperty("replyCode").GetString().Should().StartWith("REPLY-");
        bad.GetProperty("isError").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task ThePage_IsServed_WithNoNetworkOrigins()
    {
        var page = (await Rpc("resources/read", new { uri = "ui://spaarke/card-test.html" })).GetProperty("contents")[0];

        page.GetProperty("text").GetString().Should().Contain("ui/initialize").And.NotContain("http://").And.NotContain("https://");
        page.GetProperty("_meta").GetProperty("ui").GetProperty("csp").EnumerateObject().Should().BeEmpty();
    }
}
