using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Decisions;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Documents;

namespace Sprk.Bff.Api.Api.Mcp.LegalOperations.CardTest;

// THROWAWAY (branch spike/mcp-card-marker): a dev test of what a card receives from Copilot. Never merged to master.

/// <summary>Made-up codes. No record, person or document is read or written by either tool.</summary>
internal static partial class CardTestCodes
{
    /// <summary>The key of the test code in the result's <c>_meta</c>.</summary>
    internal const string MetaKey = "spaarke/testMarker";

    internal static string New(string kind) => $"{kind}-{Convert.ToHexString(RandomNumberGenerator.GetBytes(6))}";

    /// <summary>A value that has the form of one of our codes, else "other": free text is never logged.</summary>
    internal static string ForLog(string? value) => value is not null && Form().IsMatch(value) ? value : "other";

    [GeneratedRegex("^(OPEN|CARD|FIRST|REPLY|TEST)-[0-9A-F]{12}\\z")]
    private static partial Regex Form();
}

/// <summary>Opens the test card: one code in the visible result, another only in the result's <c>_meta</c>.</summary>
[McpArea(McpEndpoints.LegalOperationsArea)]
[Authorize]
internal sealed class ShowCardTestTool : McpToolDefinition
{
    public const string Name = "spaarke_show_card_test";

    public override McpServerTool Create(IServiceProvider services)
    {
        var tool = McpServerTool.Create(
            Show,
            new McpServerToolCreateOptions
            {
                Services = services,
                Name = Name,
                Title = "Show the Spaarke card test",
                Description = "Use for: opening the Spaarke card test, when the user asks for the Spaarke card test. It returns made-up "
                    + "test codes and shows a card. It reads and changes nothing. Not for: any real Spaarke record, search or task.",
                ReadOnly = true,
                Idempotent = false,
                Destructive = false,
                OpenWorld = false,
                Meta = new JsonObject
                {
                    ["ui"] = new JsonObject
                    {
                        ["resourceUri"] = CardTestWidgetResource.Uri,
                        ["visibility"] = new JsonArray("model", "app"),
                    },
                },
            });
        tool.ProtocolTool.InputSchema = JsonSerializer.SerializeToElement(
            new JsonObject { ["type"] = "object", ["properties"] = new JsonObject(), ["additionalProperties"] = false });
        return tool;
    }

    private static CallToolResult Show(
        RequestContext<CallToolRequestParams> request, IHttpContextAccessor accessor, ILogger<ShowCardTestTool> logger)
    {
        var http = accessor.HttpContext;
        if (!PlanAndLookupToolSupport.HasCaller(http))
        {
            return McpToolResults.FromError(DocumentToolSupport.UserContextRequired, http?.TraceIdentifier);
        }

        if (request.Params?.Arguments is { Count: > 0 })
        {
            return DecisionToolCall.InvalidArgument($"{Name} takes no arguments.", http!.TraceIdentifier);
        }

        var open = CardTestCodes.New("OPEN");
        var card = CardTestCodes.New("CARD");
        logger.LogInformation("MCP card test: opened, open code {OpenCode}, card code {CardCode}, correlation {CorrelationId}.",
            open, card, http!.TraceIdentifier);

        var result = DecisionToolCall.Success($"The Spaarke card test is open. Open code: {open}.", new ShownBody(open));
        result.Meta = new JsonObject { [CardTestCodes.MetaKey] = card };
        return result;
    }

    internal sealed record ShownBody(string OpenCode);
}

/// <summary>The card's own read-only call (app-only): takes one code and answers with another.</summary>
[McpArea(McpEndpoints.LegalOperationsArea)]
[Authorize]
internal sealed class GetCardTestReplyTool : McpToolDefinition
{
    public const string Name = "spaarke_get_card_test_reply";
    internal const string ValueArgument = "value";

    public override McpServerTool Create(IServiceProvider services)
    {
        var tool = McpServerTool.Create(
            Reply,
            new McpServerToolCreateOptions
            {
                Services = services,
                Name = Name,
                Title = "Answer the Spaarke card test",
                Description = "Use for: the Spaarke card test's own button. It takes a made-up test code and returns another. It reads and "
                    + "changes nothing. Not for: any real Spaarke record, search or task.",
                ReadOnly = true,
                Idempotent = false,
                Destructive = false,
                OpenWorld = false,
                Meta = new JsonObject { ["ui"] = new JsonObject { ["visibility"] = new JsonArray("app") } },
            });
        tool.ProtocolTool.InputSchema = JsonSerializer.SerializeToElement(new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                [ValueArgument] = new JsonObject { ["type"] = "string", ["maxLength"] = 40, ["description"] = "A test code." },
            },
            ["required"] = new JsonArray(ValueArgument),
            ["additionalProperties"] = false,
        });
        return tool;
    }

    private static CallToolResult Reply(
        RequestContext<CallToolRequestParams> request, IHttpContextAccessor accessor, ILogger<GetCardTestReplyTool> logger)
    {
        var http = accessor.HttpContext;
        if (!PlanAndLookupToolSupport.HasCaller(http))
        {
            return McpToolResults.FromError(DocumentToolSupport.UserContextRequired, http?.TraceIdentifier);
        }

        if (request.Params?.Arguments is not { Count: 1 } arguments
            || !arguments.TryGetValue(ValueArgument, out var raw)
            || raw.ValueKind != JsonValueKind.String
            || raw.GetString() is not { Length: <= 40 } value)
        {
            return DecisionToolCall.InvalidArgument($"{Name} takes one text argument, '{ValueArgument}', of at most 40 characters.", http!.TraceIdentifier);
        }

        var reply = CardTestCodes.New("REPLY");
        logger.LogInformation("MCP card test: reply asked with {SentCode}, reply code {ReplyCode}, correlation {CorrelationId}.",
            CardTestCodes.ForLog(value), reply, http!.TraceIdentifier);
        return DecisionToolCall.Success("The Spaarke card test answered.", new ReplyBody(reply));
    }

    internal sealed record ReplyBody(string ReplyCode);
}
