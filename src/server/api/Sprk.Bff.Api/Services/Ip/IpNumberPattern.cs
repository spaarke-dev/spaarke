using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>Task 024 (FR-15, design 5.7): the dimension a family number's sequence runs in: the whole firm, one client or one IP type.</summary>
internal enum IpNumberScope
{
    /// <summary>One sequence for every family.</summary>
    Firm,

    /// <summary>One sequence per client.</summary>
    Client,

    /// <summary>One sequence per IP type.</summary>
    Type,
}

/// <summary>
/// spaarke-ip-module-r1 task 024 (FR-15, design 5.7): a family's number pattern: tokens <c>{client}</c>, <c>{type}</c>, <c>{yy}</c>,
/// <c>{yyyy}</c> and exactly one <c>{seq:n}</c> (n = 1 to 9 digits), plus literal text, with the <see cref="IpNumberScope"/> the
/// sequence runs in. Example: <c>{client}-{type}{yyyy}-{seq:4}</c> with <see cref="IpNumberScope.Client"/> renders
/// <c>ACME-P2027-0012</c> for the 12th family of client ACME in 2027. Pure: it parses, validates, renders and builds the match a
/// sequence read needs; it reads nothing.
/// </summary>
/// <remarks>
/// <para><b>What counts toward a sequence.</b> A row counts when its number matches the pattern with the scope's token fixed to
/// this family's value, a year token fixed to the creation year (so the sequence restarts each year when the pattern has one) and
/// every other token free: a <see cref="IpNumberScope.Client"/> sequence counts one client's families of every type, a
/// <see cref="IpNumberScope.Type"/> sequence one type's families of every client, a <see cref="IpNumberScope.Firm"/> sequence all.
/// A number a user typed that does not match the pattern is not counted, and still holds its place in the unique key.</para>
/// <para><b>Validation.</b> A scope other than firm must be visible in the number: <see cref="IpNumberScope.Client"/> needs
/// <c>{client}</c> and <see cref="IpNumberScope.Type"/> needs <c>{type}</c>; otherwise two clients' first families would render the
/// same number and the unique key would refuse the second. A pattern without <c>{seq:n}</c>, with two of them, with an unknown token
/// or an unbalanced brace is refused with the reason in <c>error</c>.</para>
/// <para>ADR-010: a static-style value type; no DI registration.</para>
/// </remarks>
internal sealed class IpNumberPattern
{
    /// <summary>The pattern a firm gets until it sets one: per type and year, firm-wide (<c>P2027-0012</c>).</summary>
    internal const string DefaultText = "{type}{yyyy}-{seq:4}";

    /// <summary>The scope a firm gets until it sets one.</summary>
    internal const IpNumberScope DefaultScope = IpNumberScope.Firm;

    /// <summary>The most characters a display number holds (<c>sprk_referencenumber</c>, Text 100).</summary>
    internal const int MaxNumberLength = 100;

    /// <summary>The widest sequence a pattern may ask for.</summary>
    internal const int MaxSequenceWidth = 9;

    private static readonly TimeSpan MatchTimeout = TimeSpan.FromSeconds(1);

    private enum Kind
    {
        Literal,
        Client,
        Type,
        ShortYear,
        Year,
        Sequence,
    }

    private readonly record struct Token(Kind Kind, string Text = "", int Width = 0);

    private readonly Token[] _tokens;

    private IpNumberPattern(string text, IpNumberScope scope, Token[] tokens, int sequenceIndex)
    {
        Text = text;
        Scope = scope;
        _tokens = tokens;
        SequenceIndex = sequenceIndex;
        SequenceWidth = tokens[sequenceIndex].Width;
    }

    /// <summary>The pattern as written.</summary>
    internal string Text { get; }

    /// <summary>The dimension the sequence runs in.</summary>
    internal IpNumberScope Scope { get; }

    /// <summary>The digits of the sequence (<c>{seq:n}</c>).</summary>
    internal int SequenceWidth { get; }

    /// <summary>Whether the pattern renders the client (<c>{client}</c>).</summary>
    internal bool UsesClient => _tokens.Any(t => t.Kind == Kind.Client);

    /// <summary>Whether the pattern renders the IP type (<c>{type}</c>).</summary>
    internal bool UsesType => _tokens.Any(t => t.Kind == Kind.Type);

    private int SequenceIndex { get; }

    /// <summary>The default pattern in the default scope.</summary>
    internal static IpNumberPattern Default { get; } = Parse(DefaultText, DefaultScope, out var pattern, out _) ? pattern! : throw new InvalidOperationException("the default numbering pattern is invalid");

    /// <summary>The scope a stored word names (<c>firm</c>, <c>client</c> or <c>type</c>, any case); <c>null</c> when it names none.</summary>
    internal static IpNumberScope? ParseScope(string? word) => word?.Trim().ToLowerInvariant() switch
    {
        "firm" => IpNumberScope.Firm,
        "client" => IpNumberScope.Client,
        "type" => IpNumberScope.Type,
        _ => null,
    };

    /// <summary>The word stored for <paramref name="scope"/>.</summary>
    internal static string ScopeWord(IpNumberScope scope) => scope.ToString().ToLowerInvariant();

    /// <summary>
    /// Parses <paramref name="text"/> in <paramref name="scope"/>. <c>false</c> with the reason in <paramref name="error"/> when the
    /// pattern is blank, has an unknown token, an unbalanced brace, no or several <c>{seq:n}</c>, a scope its tokens do not show
    /// (see the type remarks), or renders more than <see cref="MaxNumberLength"/> characters at its widest.
    /// </summary>
    internal static bool Parse(string? text, IpNumberScope scope, out IpNumberPattern? pattern, out string? error)
    {
        pattern = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            error = "the numbering pattern is empty";
            return false;
        }

        var tokens = new List<Token>();
        var literal = new StringBuilder();
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '}')
            {
                error = "the numbering pattern has a closing brace with no opening brace";
                return false;
            }

            if (c != '{')
            {
                literal.Append(c);
                continue;
            }

            var close = text.IndexOf('}', i + 1);
            if (close < 0)
            {
                error = "the numbering pattern has an opening brace that is never closed";
                return false;
            }

            if (literal.Length > 0)
            {
                tokens.Add(new Token(Kind.Literal, literal.ToString()));
                literal.Clear();
            }

            var name = text[(i + 1)..close].Trim().ToLowerInvariant();
            switch (name)
            {
                case "client":
                    tokens.Add(new Token(Kind.Client));
                    break;
                case "type":
                    tokens.Add(new Token(Kind.Type));
                    break;
                case "yy":
                    tokens.Add(new Token(Kind.ShortYear));
                    break;
                case "yyyy":
                    tokens.Add(new Token(Kind.Year));
                    break;
                default:
                    if (name.StartsWith("seq:", StringComparison.Ordinal)
                        && int.TryParse(name.AsSpan(4), NumberStyles.None, CultureInfo.InvariantCulture, out var width)
                        && width is >= 1 and <= MaxSequenceWidth)
                    {
                        tokens.Add(new Token(Kind.Sequence, Width: width));
                        break;
                    }

                    error = $"the numbering pattern has an unknown token '{{{name}}}' (use {{client}}, {{type}}, {{yy}}, {{yyyy}} and {{seq:1}} to {{seq:{MaxSequenceWidth}}})";
                    return false;
            }

            i = close;
        }

        if (literal.Length > 0)
            tokens.Add(new Token(Kind.Literal, literal.ToString()));

        var sequences = tokens.Count(t => t.Kind == Kind.Sequence);
        if (sequences != 1)
        {
            error = sequences == 0
                ? "the numbering pattern has no {seq:n} token"
                : "the numbering pattern has more than one {seq:n} token";
            return false;
        }

        if (scope == IpNumberScope.Client && tokens.All(t => t.Kind != Kind.Client))
        {
            error = "a client-scoped sequence needs {client} in the pattern, or two clients would get the same number";
            return false;
        }

        if (scope == IpNumberScope.Type && tokens.All(t => t.Kind != Kind.Type))
        {
            error = "a type-scoped sequence needs {type} in the pattern, or two IP types would get the same number";
            return false;
        }

        var parsed = new IpNumberPattern(text.Trim(), scope, [.. tokens], tokens.FindIndex(t => t.Kind == Kind.Sequence));
        var widest = parsed.Render(new string('X', 40), "X", 2000, long.Parse(new string('9', parsed.SequenceWidth), CultureInfo.InvariantCulture));
        if (widest.Length > MaxNumberLength)
        {
            error = $"the numbering pattern can render more than {MaxNumberLength} characters (a client number is counted as 40)";
            return false;
        }

        pattern = parsed;
        error = null;
        return true;
    }

    /// <summary>
    /// The number for <paramref name="sequence"/>. <paramref name="client"/> and <paramref name="type"/> are the family's client
    /// number and type letter; a pattern that uses neither ignores it. A sequence wider than <see cref="SequenceWidth"/> keeps all
    /// its digits.
    /// </summary>
    internal string Render(string? client, string? type, int year, long sequence)
    {
        var sb = new StringBuilder();
        foreach (var token in _tokens)
            sb.Append(Piece(token, client, type, year, sequence));
        return sb.ToString();
    }

    /// <summary>
    /// What a sequence read needs for a family of <paramref name="client"/>, <paramref name="type"/> and <paramref name="year"/>: the
    /// leading text every counted number starts with (for an index-friendly prefix filter; empty when the pattern starts with a free
    /// token) and the match that picks the sequence out of a number (the group <c>seq</c>). See the type remarks for what counts.
    /// </summary>
    internal (string LeadingLiteral, Regex Match) SequenceMatch(string? client, string? type, int year)
    {
        var lead = new StringBuilder();
        var leading = true;
        var regex = new StringBuilder("^");
        foreach (var token in _tokens)
        {
            bool free = token.Kind switch
            {
                Kind.Client => Scope != IpNumberScope.Client,
                Kind.Type => Scope != IpNumberScope.Type,
                _ => false,
            };

            if (token.Kind == Kind.Sequence)
            {
                regex.Append("(?<seq>[0-9]{").Append(token.Width).Append(",})");
                leading = false;
            }
            else if (free)
            {
                regex.Append(".+?");
                leading = false;
            }
            else
            {
                var fixedText = Piece(token, client, type, year, 0);
                regex.Append(Regex.Escape(fixedText));
                if (leading)
                    lead.Append(fixedText);
            }
        }

        regex.Append('$');
        return (lead.ToString(), new Regex(regex.ToString(), RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, MatchTimeout));
    }

    /// <summary>
    /// The key copy of a display number (<c>sprk_referencenumbernorm</c>, design 5.3 and 5.7): letters and digits in upper case, each
    /// run of any other character (a slash, a space, a dot, a dash) one dash, no dash at either end. A slash breaks key retrieval in
    /// the Web API, so the key never holds one. Two numbers that differ only in such separators are the same number to the key.
    /// Empty when <paramref name="number"/> holds no letter or digit.
    /// </summary>
    internal static string Normalize(string? number)
    {
        if (string.IsNullOrWhiteSpace(number))
            return string.Empty;

        var sb = new StringBuilder(number.Length);
        var pendingSeparator = false;
        foreach (var c in number)
        {
            if (char.IsLetterOrDigit(c))
            {
                if (pendingSeparator && sb.Length > 0)
                    sb.Append('-');
                pendingSeparator = false;
                sb.Append(char.ToUpperInvariant(c));
            }
            else
            {
                pendingSeparator = true;
            }
        }

        return sb.ToString();
    }

    private static string Piece(Token token, string? client, string? type, int year, long sequence) => token.Kind switch
    {
        Kind.Literal => token.Text,
        Kind.Client => client ?? string.Empty,
        Kind.Type => type ?? string.Empty,
        Kind.ShortYear => (year % 100).ToString("D2", CultureInfo.InvariantCulture),
        Kind.Year => year.ToString("D4", CultureInfo.InvariantCulture),
        _ => sequence.ToString("D" + token.Width, CultureInfo.InvariantCulture),
    };
}
