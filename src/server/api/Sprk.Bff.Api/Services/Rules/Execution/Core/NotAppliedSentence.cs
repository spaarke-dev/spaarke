using Spaarke.Rules.Evaluation.Cycles;

namespace Sprk.Bff.Api.Services.Rules.Execution.Core;

/// <summary>
/// The sentence that an instruction of a related record was not applied to a renewal period (<see cref="InstructionWalk.NotAppliedText"/>) in a description that is there already
/// (spaarke-rules-engine-r1 task 405ap): put in once, or taken out again. Pure.
/// </summary>
/// <remarks>
/// <para><b>The rest of the text stays as it is</b>, to the last character. The sentence is put on a line of its own above it, and only a line that is the sentence and nothing else is taken
/// out, with one line end.</para>
/// <para><b>What a person changed stays.</b> A text that still has one of the two parts of the sentence, in whatever line, says it already, so it is not put in again; and a line that is not
/// exactly the sentence is not taken out. A sentence that a person deleted or wrote anew as a whole can't be told from one that was never there.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <see cref="HeldItemDates.Above"/> puts lines above a text, and <c>PlanExecutor.ClaimOf</c> composes a new one.
/// (2) Extension: neither knows whether a text says something already, or takes something out. (3) Cost of doing nothing: a Task that is there already never says that an instruction was not
/// applied, or says it after that stopped being so.</para>
/// </remarks>
internal static class NotAppliedSentence
{
    // Its two parts: the first ends at the first full stop.
    private static readonly int SecondAt = InstructionWalk.NotAppliedText.IndexOf(". ", StringComparison.Ordinal) + 2;
    private static readonly string[] Parts = [InstructionWalk.NotAppliedText[..(SecondAt - 1)], InstructionWalk.NotAppliedText[SecondAt..]];

    /// <summary>
    /// <paramref name="description"/> with the sentence when <paramref name="applies"/>, else without it; the same text when there is nothing to do. It may be longer than the column holds:
    /// the caller never cuts it.
    /// </summary>
    internal static string? TextOf(string? description, bool applies)
    {
        if (applies)
        {
            return string.IsNullOrEmpty(description) ? InstructionWalk.NotAppliedText
                : Parts.Any(part => description.Contains(part, StringComparison.Ordinal)) ? description
                : InstructionWalk.NotAppliedText + Environment.NewLine + description;
        }

        while (LineAt(description) is >= 0 and var at)
            description = Without(description!, at);
        return description;
    }

    /// <summary>Where the first line that is the sentence and nothing else starts; -1: there is none.</summary>
    private static int LineAt(string? text)
    {
        for (var at = text?.IndexOf(InstructionWalk.NotAppliedText, StringComparison.Ordinal) ?? -1; at >= 0;
             at = text!.IndexOf(InstructionWalk.NotAppliedText, at + 1, StringComparison.Ordinal))
        {
            var end = at + InstructionWalk.NotAppliedText.Length;
            if ((at == 0 || text![at - 1] is '\n' or '\r') && (end == text!.Length || text[end] is '\n' or '\r'))
                return at;
        }

        return -1;
    }

    /// <summary><paramref name="text"/> without the sentence at <paramref name="at"/> and the line end after it, or, when it is the last line, the one before it.</summary>
    private static string Without(string text, int at)
    {
        var end = at + InstructionWalk.NotAppliedText.Length;
        if (end < text.Length)
            end += text[end] == '\r' && end + 1 < text.Length && text[end + 1] == '\n' ? 2 : 1;
        else if (at > 0)
            at -= text[at - 1] == '\n' && at > 1 && text[at - 2] == '\r' ? 2 : 1;
        return text[..at] + text[end..];
    }
}
