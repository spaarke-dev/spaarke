// CONTRACT — the read-only rules tools on POST /mcp/legal-operations (spaarke-rules-engine-r1 task 604; FR-38; ADR-015, ADR-028 A10).
// KEEP path: endpoint-contract.
//
// WHAT RUNS: the REAL BFF host (Program through McpProgramHostFactory: production AddMcpModule, AddRulesModule, the A10 route filter, the catalog's
// attribute discovery). tools/list must publish the three tools read-only, idempotent, closed-world, with a closed input schema and a "Use for /
// Not for" description; tools/call must bind each handler's parameters from the production container (an argument refused before anything is read
// proves the SDK found every service). NOT HERE: the decisions, the answers and "nothing is written" (RulesToolsAuthTests).

using System.Text.Json;
using FluentAssertions;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Rules;
using Sprk.Bff.Api.Tests.Api.Mcp.Portfolio;
using Xunit;

namespace Sprk.Bff.Api.Tests.Api.Mcp.Rules;

public sealed class RulesToolsContractTests : IClassFixture<McpProgramHostFactory>
{
    private static readonly Guid Caller = Guid.Parse("06040000-0000-4000-8000-000000000604");

    private readonly McpProgramHostFactory _factory;

    public RulesToolsContractTests(McpProgramHostFactory factory) => _factory = factory;

    public static TheoryData<string, string[], string[]> Tools() => new()
    {
        { ComputeDeadlinesTool.ToolName, ["actionId", "asOfDate", "familyId", "rightId"], ["actionId", "rightId"] },
        { ListApplicableRulesTool.ToolName, ["actionId", "asOfDate", "familyId", "rightId"], ["actionId", "rightId"] },
        { ExplainDeadlineTool.ToolName, ["taskId"], ["taskId"] },
    };

    [Theory(DisplayName = "604 AC4: tools/list publishes each rules tool read-only, idempotent, closed-world, with a closed schema and a use-for/not-for description")]
    [MemberData(nameof(Tools))]
    public async Task ToolsList_PublishesTheTool_ReadOnly_WithAClosedSchema(string name, string[] arguments, string[] required)
    {
        using var client = _factory.CreateClient();

        var tools = await McpCall.ListToolsAsync(client, McpProgramHostFactory.MintToken(Caller));

        tools.Should().ContainKey(name);
        var tool = tools[name];
        tool.GetProperty("title").GetString().Should().NotBeNullOrWhiteSpace();
        var description = tool.GetProperty("description").GetString()!;
        description.Length.Should().BeLessThanOrEqualTo(1024);
        description.Should().Contain("Use for:").And.Contain("Not for:");
        var annotations = tool.GetProperty("annotations");
        annotations.GetProperty("readOnlyHint").GetBoolean().Should().BeTrue();
        annotations.GetProperty("destructiveHint").GetBoolean().Should().BeFalse();
        annotations.GetProperty("idempotentHint").GetBoolean().Should().BeTrue();
        annotations.GetProperty("openWorldHint").GetBoolean().Should().BeFalse();
        (tool.TryGetProperty("_meta", out var meta) && meta.TryGetProperty("ui", out _)).Should().BeFalse("FR-38: no widget; model-visible");

        var schema = tool.GetProperty("inputSchema");
        schema.GetProperty("additionalProperties").GetBoolean().Should().BeFalse();
        schema.GetProperty("properties").EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(arguments);
        schema.GetProperty("required").EnumerateArray().Select(r => r.GetString()).Should().BeEquivalentTo(required);
    }

    [Theory(DisplayName = "604: tools/call binds each rules tool from the production container; a malformed id is the tool's invalid_id error, with no value echoed")]
    [MemberData(nameof(Tools))]
    public async Task ToolsCall_BindsFromTheProductionContainer(string name, string[] arguments, string[] required)
    {
        _ = arguments;
        using var client = _factory.CreateClient();
        var args = required.ToDictionary(a => a, _ => (object)"not-a-guid");

        var result = await McpCall.CallAsync(client, name, args, McpProgramHostFactory.MintToken(Caller));

        result.GetProperty("isError").GetBoolean().Should().BeTrue();
        var error = result.GetProperty("structuredContent");
        error.GetProperty("reasonCode").GetString().Should().Be("invalid_id");
        error.GetProperty("status").GetInt32().Should().Be(400);
        result.GetRawText().Should().NotContain("not-a-guid");
    }
}
