using System.Collections.Concurrent;
using System.Text.Json;
using Sprk.Bff.Api.Services.Ai.Chat.Middleware;
using Sprk.Bff.Api.Telemetry;

namespace Sprk.Bff.Api.Services.Ai.Safety;

/// <summary>
/// The prompt check of texts that a request sends for a model, outside the chat turn itself (<see cref="PromptShieldChatMiddleware"/>).
/// It runs under the switch of the chat turn's check (<see cref="PromptShieldChatMiddleware.IsChatPipelineEnabled"/>).
/// Only <see cref="SentTextUse.Allowed"/> lets a text go on.
/// </summary>
public sealed class SentTextCheck(IConfiguration configuration, IPromptShieldService? shield, PromptShieldTelemetry? telemetry = null)
{
    /// <summary>What the person is told of a refused text. The same for every text.</summary>
    public const string RefusedDetail = "This text cannot be used.";

    /// <summary>What the person is told when the text was not checked in full.</summary>
    public const string NotInFullDetail = "This text is too long to be checked in full. Use a shorter part of it.";

    /// <summary>What the person is told when the check gave no answer.</summary>
    public const string NoAnswerDetail = "This text could not be checked right now. Try again shortly.";

    private const char Separator = '\n';

    // The service lives as long as the request: a text that was allowed is not sent a second time in it.
    private readonly ConcurrentDictionary<string, byte> _allowed = new(StringComparer.Ordinal);

    /// <summary>The sentence for a text that does not go on.</summary>
    public static string DetailOf(SentTextUse use) => use switch
    {
        SentTextUse.Refused => RefusedDetail,
        SentTextUse.NotInFull => NotInFullDetail,
        SentTextUse.NoAnswer => NoAnswerDetail,
        _ => throw new ArgumentOutOfRangeException(nameof(use), use, null),
    };

    /// <summary>Every text in a JSON value, in its order; the names of an object's members are texts too.</summary>
    internal static IEnumerable<string?> TextsOf(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => [value.GetString()],
        JsonValueKind.Array => value.EnumerateArray().SelectMany(TextsOf),
        JsonValueKind.Object => value.EnumerateObject().SelectMany(member => TextsOf(member.Value).Prepend(member.Name)),
        _ => [],
    };

    /// <summary>
    /// Checks the texts of one model call as one text, in the order given: the order in which the model gets them. Never log them
    /// (ADR-015).
    /// </summary>
    public async Task<SentTextUse> CheckAsync(SentTextRoute route, IEnumerable<string?> texts, CancellationToken cancellationToken)
    {
        if (!PromptShieldChatMiddleware.IsChatPipelineEnabled(configuration))
        {
            return SentTextUse.Allowed;
        }

        var text = string.Join(Separator, texts.Where(t => !string.IsNullOrWhiteSpace(t)));
        if (text.Length == 0 || _allowed.ContainsKey(text))
        {
            return SentTextUse.Allowed;
        }

        var use = await AskAsync(text, cancellationToken).ConfigureAwait(false);
        telemetry?.RecordSentText(route, use);
        if (use == SentTextUse.Allowed)
        {
            _allowed.TryAdd(text, 0);
        }

        return use;
    }

    private async Task<SentTextUse> AskAsync(string text, CancellationToken cancellationToken)
    {
        if (shield is null)
        {
            return SentTextUse.NoAnswer;
        }

        // Sent as a document, not as a typed message: it gets the time limit of a stored text.
        var result = await shield.ScanAsync(new PromptShieldRequest(string.Empty, [text]), cancellationToken).ConfigureAwait(false);
        return result switch
        {
            { IsBlocked: true } => SentTextUse.Refused,
            { FailedOpen: false } => SentTextUse.Allowed,
            { InputNotAccepted: true } => SentTextUse.NotInFull,
            _ => SentTextUse.NoAnswer,
        };
    }
}

/// <summary>Whether a sent text may go to a model.</summary>
public enum SentTextUse
{
    /// <summary>The check gave no answer: the text does not go on now.</summary>
    NoAnswer = 0,

    /// <summary>The text may go on.</summary>
    Allowed,

    /// <summary>The text does not go on.</summary>
    Refused,

    /// <summary>The text is too long to be checked in full: it does not go on, a shorter one may.</summary>
    NotInFull,
}

/// <summary>Where a sent text came in; a tag of the counter.</summary>
public enum SentTextRoute
{
    /// <summary>A text that is saved for later prompts (<see cref="Memory.SavedTextCheck"/>).</summary>
    Saved,

    /// <summary>The refinement of a passage.</summary>
    Refine,

    /// <summary>The arguments of a dispatched capability, or of a call that is stored to wait.</summary>
    Dispatch,
}
