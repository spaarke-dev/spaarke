using System.Globalization;
using System.Text;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Invariants;
using Sprk.Onboarding.Job.Mapping;
using Sprk.Onboarding.Job.Mapping.Transforms;

namespace Sprk.Onboarding.Job.Stages.Validate.Dedupe;

/// <summary>A column of a dedupe key.</summary>
/// <param name="Column">The column.</param>
/// <param name="DateTimeBehavior">How it stores a date, or null when it holds none.</param>
internal readonly record struct DedupeKeyPart(string Column, string? DateTimeBehavior)
{
    /// <summary>The behaviour of a column that holds a day without a time.</summary>
    public const string DateOnly = "DateOnly";
}

/// <summary>
/// The key by which a <see cref="DedupeKey"/> finds duplicates, made in one way from a staged row and from a record of Dataverse.
/// </summary>
/// <remarks>
/// <para><b>Text</b> is compared without regard to case, to accents and other marks, to the form of a character, to punctuation and to the
/// number of spaces. An apostrophe, and a full stop after a letter, are left out; any other punctuation is a space, so that <c>12-3</c> and
/// <c>1-23</c> stay two keys. In a text without a space a full stop between two letters or digits stays, unless every part between full stops
/// is one letter, as in initials. An address, a word with an at sign, keeps its punctuation, also among others; a space, a comma, a semicolon,
/// a quotation mark or a bracket ends it.</para>
/// <para><b>Dates.</b> A column of days takes the day that the staged date shows, any other date column its moment, as in the load.</para>
/// <para><b>Blank.</b> A row or record with a blank part has no key.</para>
/// <para>Component justification (CLAUDE.md section 11): Existing: <see cref="RecordNumberCheck.FoldForCollation"/>, which it calls first.
/// Extension: it folds one number and keeps punctuation, spaces and case. Cost of doing nothing: the same firm in two spellings loads
/// twice.</para>
/// </remarks>
internal static class DedupeKeyBuilder
{
    /// <summary>The key over <paramref name="columns"/>, or null when a part is blank.</summary>
    public static string? KeyOf(IEnumerable<DedupeKeyPart> columns, Func<string, object?> valueOf)
    {
        var key = new StringBuilder();
        foreach (var column in columns)
        {
            var value = valueOf(column.Column);
            var part = column.DateTimeBehavior is { } behavior ? DateOf(value, behavior is DedupeKeyPart.DateOnly) : PartOf(value);
            if (part.Length == 0)
            {
                return null;
            }

            key.Append(part.Length).Append(':').Append(part); // with its length, so that two keys never run into each other
        }

        return key.ToString();
    }

    private static string DateOf(object? value, bool isDay)
    {
        var moment = value is DateTime stored ? new DateTimeOffset(DateTime.SpecifyKind(stored, DateTimeKind.Utc)) : TransformValues.Moment(value);
        return moment is not { } date ? string.Empty
            : isDay ? date.ToString("yyyyMMdd", CultureInfo.InvariantCulture)
            : date.UtcDateTime.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
    }

    private static string PartOf(object? value) => value switch
    {
        null => string.Empty,
        string text => Folded(text),
        OptionSetValue choice => TransformValues.Text(choice.Value)!,
        Money money => TransformValues.Text(money.Value)!,
        double number and > -1e28 and < 1e28 => TransformValues.Text((decimal)number)!,
        _ => TransformValues.Text(value)!,
    };

    private static string Folded(string text)
    {
        var folded = RecordNumberCheck.FoldForCollation(text).ToUpperInvariant();
        var isOneWord = !folded.Any(char.IsWhiteSpace);
        var keepsFullStops = isOneWord && !IsInitials(folded);
        var key = new StringBuilder(folded.Length);
        var isApart = false;
        var next = 0; // where the word at hand ends
        var end = 0; // the same without the full stops at its end
        var isAddress = false;
        for (var at = 0; at < folded.Length; at++)
        {
            var character = folded[at];
            if (at >= next)
            {
                (next, end) = EndOfWord(folded, at);
                isAddress = folded.AsSpan(at, end - at).IndexOf('@') is >= 0 and var sign && (isOneWord || (sign > 0 && at + sign + 1 < end));
            }

            var isKept = at < end
                && (isAddress || (keepsFullStops && character == '.' && at > 0 && at + 1 < folded.Length
                    && char.IsLetterOrDigit(folded[at - 1]) && char.IsLetterOrDigit(folded[at + 1])));
            if (isKept)
            {
                key.Append(isApart ? " " : string.Empty).Append(character);
                isApart = false;
                continue;
            }

            if (character is '\'' or '`' or '\u2018' or '\u2019' || (character == '.' && at > 0 && char.IsLetter(folded[at - 1])))
            {
                continue;
            }

            if (char.IsWhiteSpace(character) || char.IsPunctuation(character) || char.IsControl(character))
            {
                isApart = key.Length > 0;
                continue;
            }

            key.Append(isApart ? " " : string.Empty).Append(character);
            isApart = false;
        }

        return key.ToString();
    }

    /// <summary>Whether every part between full stops is one letter, with or without a full stop at the end.</summary>
    private static bool IsInitials(string text)
    {
        for (var at = 0; at < text.Length; at++)
        {
            if (at % 2 == 0 ? !char.IsLetter(text[at]) : text[at] != '.')
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Where the word that begins at <paramref name="start"/> ends, with and without the full stops at its end; <paramref name="start"/>
    /// itself when none begins there.</summary>
    private static (int Next, int End) EndOfWord(string text, int start)
    {
        var next = start;
        while (next < text.Length && !char.IsWhiteSpace(text[next]) && text[next] is not (',' or ';' or '<' or '>' or '(' or ')' or '[' or ']' or '"'))
        {
            next++;
        }

        var end = next;
        while (end > start && text[end - 1] == '.')
        {
            end--;
        }

        return (next, end);
    }
}
