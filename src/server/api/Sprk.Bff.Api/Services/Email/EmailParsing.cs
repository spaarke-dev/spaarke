using System.Text;
using MimeKit;

namespace Sprk.Bff.Api.Services.Email;

/// <summary>
/// How the BFF reads an email: one set of MIME options for every <c>.eml</c>, and the steps that turn an HTML body into text.
/// Each text step reads its input once, from start to end.
/// </summary>
internal static class EmailParsing
{
    /// <summary>
    /// Real email is a few levels deep; the parts of a deeper one are not read (<see cref="CountUnreadParts"/>). Every
    /// reader uses the same options, so they all see the same parts.
    /// </summary>
    internal static readonly ParserOptions MimeOptions = new() { MaxMimeDepth = 64 };

    /// <summary>
    /// How many parts were left unread because they lie deeper than <see cref="MimeOptions"/> allows (each may hold
    /// more parts). A reader that lists or stores what it found reports this number.
    /// </summary>
    internal static int CountUnreadParts(MimeMessage message)
    {
        return Count(message.Body, 0);

        // MimeKit gives a container at the limit as a plain part that still has the container's content type.
        static int Count(MimeEntity? entity, int depth) => entity switch
        {
            Multipart multipart => multipart.Sum(child => Count(child, depth + 1)),
            MessagePart embedded => Count(embedded.Message?.Body, depth + 1),
            MimePart part when depth >= MimeOptions.MaxMimeDepth
                && (part.ContentType.IsMimeType("multipart", "*") || Array.Exists(MessageTypes, type => part.ContentType.IsMimeType("message", type))) => 1,
            _ => 0,
        };
    }

    // The message types MimeKit opens, next to every multipart type.
    private static readonly string[] MessageTypes = ["rfc822", "global", "news", "rfc2822", "external-body"];

    private static readonly string[] HiddenBlocks = ["script", "style"];

    /// <summary>Replaces each <c>script</c> and <c>style</c> block, content included. A block without an end tag stays.</summary>
    internal static string ReplaceHiddenBlocks(string html, string replacement)
    {
        var withoutEnd = new bool[HiddenBlocks.Length];
        return Replace(html, replacement, start =>
        {
            var block = Array.FindIndex(HiddenBlocks, name => StartsWith(html, start + 1, name));
            if (block < 0 || withoutEnd[block])
            {
                return -1;
            }

            var tagEnd = html.IndexOf('>', start);
            var endTag = $"</{HiddenBlocks[block]}>";
            var end = tagEnd < 0 ? -1 : html.IndexOf(endTag, tagEnd + 1, StringComparison.OrdinalIgnoreCase);
            withoutEnd[block] = end < 0; // nor has any later block of this name
            return end < 0 ? -1 : end + endTag.Length;
        });
    }

    /// <summary>Replaces each start and end tag whose name begins with one of <paramref name="names"/>; every tag when none is given.</summary>
    internal static string ReplaceTags(string html, string replacement, params string[] names)
    {
        var lastTagEnd = html.LastIndexOf('>');
        return Replace(html, replacement, start =>
        {
            if (start > lastTagEnd)
            {
                return -1;
            }

            if (names.Length == 0)
            {
                return html[start + 1] == '>' ? -1 : html.IndexOf('>', start) + 1; // "<>" is no tag
            }

            var nameStart = html[start + 1] == '/' ? start + 2 : start + 1;
            return Array.Exists(names, name => StartsWith(html, nameStart, name)) ? html.IndexOf('>', nameStart) + 1 : -1;
        });
    }

    // findEnd: the position after what starts at a '<', or -1 to keep that '<' as it is.
    private static string Replace(string html, string replacement, Func<int, int> findEnd)
    {
        StringBuilder? text = null;
        var copied = 0;
        for (var start = html.IndexOf('<'); start >= 0; start = start < html.Length ? html.IndexOf('<', start) : -1)
        {
            var end = findEnd(start);
            if (end < 0)
            {
                start++;
                continue;
            }

            text ??= new StringBuilder(html.Length);
            text.Append(html, copied, start - copied).Append(replacement);
            copied = start = end;
        }

        return text is null ? html : text.Append(html, copied, html.Length - copied).ToString();
    }

    private static bool StartsWith(string html, int position, string name) =>
        string.Compare(html, position, name, 0, name.Length, StringComparison.OrdinalIgnoreCase) == 0;
}
