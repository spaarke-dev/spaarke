using Microsoft.Extensions.AI;
using Sprk.Bff.Api.Services.Ai.Chat.Middleware;

namespace Sprk.Bff.Api.Services.Ai.Chat;

/// <summary>
/// A tool that does not run in a turn whose message check gave no answer: nothing of it runs, the model gets
/// <see cref="BindingCapabilityTool.NotStarted"/>, and the person is told by <see cref="PromptShieldChatMiddleware"/>. In every other
/// turn the inner tool runs as it is. The check's answer is read at each call, because it is set after the tools are made. Name,
/// description and schema are the inner tool's.
/// </summary>
internal sealed class UnansweredCheckAIFunction(
    AIFunction inner, SafetyPerimeterSignal safetyPerimeter, string sessionId, ILogger logger) : DelegatingAIFunction(inner)
{
    /// <inheritdoc />
    protected override ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
    {
        if (!safetyPerimeter.Degraded)
        {
            return base.InvokeCoreAsync(arguments, cancellationToken);
        }

        safetyPerimeter.MarkNotStarted();
        logger.LogInformation(
            "[agent-turn.tool] not started, the message check gave no answer — tool={ToolName} session={SessionId}", Name, sessionId);
        return ValueTask.FromResult<object?>(BindingCapabilityTool.NotStarted);
    }
}
