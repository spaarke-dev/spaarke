namespace Sprk.Bff.Api.Services.Ai.Chat.Middleware;

/// <summary>
/// The parts of a turn's composed message, for <see cref="PromptShieldChatMiddleware"/>: what the person typed is scanned as the
/// prompt, everything else that was joined to it as documents.
/// </summary>
/// <param name="ComposedMessage">
/// The message as the agent gets it. The parts are used only for exactly this message; any other one is scanned whole, as the prompt.
/// </param>
/// <param name="TypedMessage">What the person typed.</param>
/// <param name="Documents">Everything else in <paramref name="ComposedMessage"/> that did not come from our own code. Never logged (ADR-015).</param>
public sealed record ChatTurnScanInput(string ComposedMessage, string TypedMessage, IReadOnlyList<string> Documents);
