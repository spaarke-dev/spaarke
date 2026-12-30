using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Sprk.Bff.Api.Api;
using Sprk.Bff.Api.Services.Ai;
using Xunit;

namespace Sprk.Bff.Api.Tests.Api.Ai;

/// <summary>
/// #3432: <see cref="ComposeTemplateEndpoints.NormalizeTemplateVariables"/> carried the same double-typed
/// <c>TryGetInt64 ? l : GetDouble()</c> conditional as the record read, so every number was a double and a 16-digit integer
/// rendered as <c>1.234567890123456E+15</c> (digits above 2^53 were lost). A whole number is now a long.
/// </summary>
public class ComposeTemplateVariablesTests
{
    private static Dictionary<string, JsonElement> Variables(string json) =>
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!;

    private static string Render(string template, Dictionary<string, object?> variables) =>
        new TemplateEngine(NullLogger<TemplateEngine>.Instance).Render(template, variables);

    [Fact]
    public void A_sixteen_digit_integer_renders_in_full()
    {
        var normalized = ComposeTemplateEndpoints.NormalizeTemplateVariables(Variables("{\"accountNumber\":1234567890123456}"))!;

        normalized["accountNumber"].Should().BeOfType<long>().Which.Should().Be(1234567890123456L);
        Render("Acct {{accountNumber}}", normalized).Should().Be("Acct 1234567890123456");
    }

    [Fact]
    public void A_fractional_number_still_renders_as_before()
    {
        var normalized = ComposeTemplateEndpoints.NormalizeTemplateVariables(Variables("{\"rate\":1500.25,\"name\":\"n\",\"ok\":true}"))!;

        normalized["rate"].Should().BeOfType<double>().Which.Should().Be(1500.25);
        normalized["name"].Should().Be("n");
        normalized["ok"].Should().Be(true);
        Render("{{rate}}", normalized).Should().Be("1500.25");
    }
}
