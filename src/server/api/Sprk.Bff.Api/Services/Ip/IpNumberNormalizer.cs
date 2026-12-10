namespace Sprk.Bff.Api.Services.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 020 (FR-10, FR-18; design §5.3) — the ONE office-number normaliser. The write path
/// (normalised columns and the identity number), the identity alternate key, the inbound office-mail rung and the import
/// all call this function, so a printed number reaches the same key on every path.
/// </summary>
/// <remarks>
/// <para><b>Rule.</b> Upper-case; keep ASCII letters and digits only (spaces, <c>/ , . - ( )</c> and every other separator
/// are removed); null, empty, whitespace-only and separator-only input return <c>null</c>. A leading <c>US</c>
/// label before the digits is dropped: a US number is plain digits in the
/// office's own format (fixtures <c>tests/fixtures/ip-module/</c>), so <c>US 17/123,456</c> and <c>17/123,456</c> must reach
/// the same key (FR-18). Letters that belong to the number are kept: the <c>EP</c> / <c>WO</c> / <c>CN</c> prefix, <c>PCT</c>
/// with its office (<c>PCT/US2025/000100</c> becomes <c>PCTUS2025000100</c>), the Hague <c>DM</c>. The function does not
/// know the office, so a number printed with and without its own prefix (<c>EP23123456.7</c> and <c>23123456.7</c>) gives two
/// strings: callers compare the form the office prints, as the fixtures store it. A Madrid number is digits; an <c>IR</c> label is kept.</para>
/// <para><b>Idempotent:</b> normalising a normalised value returns it unchanged.</para>
/// <para><b>Kind codes.</b> <see cref="Normalise"/> never removes a kind code. <see cref="Split"/> separates a trailing kind
/// code (one letter and an optional digit after a digit, <c>B1</c>, <c>A</c>, <c>A9</c>) and is for publication, registration
/// and patent numbers only; an application or international number carries none and is passed to <see cref="Normalise"/>.</para>
/// <para>Same pattern as the e-billing external identifier (<c>sprk_normalizedvalue</c>: upper-case, whitespace removed),
/// extended to the separators IP numbers print. A static pure function: no DI registration (ADR-010).</para>
/// </remarks>
public static class IpNumberNormalizer
{
    /// <summary>The number with the kind code separated; <see cref="KindCode"/> is null when the number carries none.</summary>
    public readonly record struct IpNumberParts(string Number, string? KindCode);

    /// <summary>Normalises a printed office number; null for null, empty, whitespace-only or separator-only input.</summary>
    public static string? Normalise(string? printed)
    {
        if (string.IsNullOrWhiteSpace(printed))
        {
            return null;
        }

        var buffer = new char[printed.Length];
        var length = 0;
        foreach (var c in printed)
        {
            if (char.IsAsciiLetterOrDigit(c))
            {
                buffer[length++] = char.ToUpperInvariant(c);
            }
        }

        if (length == 0)
        {
            return null;
        }

        var span = new ReadOnlySpan<char>(buffer, 0, length);
        if (length > 2 && IsLabel(span) && char.IsAsciiDigit(span[2]))
        {
            span = span[2..];
        }

        return new string(span);
    }

    /// <summary>
    /// Task 033 (FR-18; task 020 notes, office-aware comparison): the forms a printed number may be stored in at one office.
    /// <see cref="Normalise"/> does not know the office, so <c>EP23123456.7</c> and <c>23123456.7</c> give two strings and the
    /// stored one is whichever the office prints. This returns the <see cref="Normalise"/> result first, then the same number
    /// with the office's own two-letter prefix added (or removed when the number already carries it), and for <c>WO</c> the
    /// <c>PCT/</c> form (a PCT number printed without its <c>PCT/</c>). A <c>US</c> number is plain digits (<see cref="Normalise"/> drops the label), so it has one form. Empty
    /// for input <see cref="Normalise"/> returns null for. Still the ONE normaliser: every form is built from its result, and a
    /// caller matches a stored normalised column against any of them.
    /// </summary>
    /// <param name="officeSt3Code">The office's WIPO ST.3 code (two letters, any case); anything else yields the plain form only.</param>
    /// <param name="printed">The number as printed.</param>
    public static IReadOnlyList<string> NormaliseForOffice(string? officeSt3Code, string? printed)
    {
        var normalised = Normalise(printed);
        if (normalised is null)
        {
            return [];
        }

        var forms = new List<string>(3) { normalised };
        var office = officeSt3Code?.Trim().ToUpperInvariant();
        if (office is not { Length: 2 } || !char.IsAsciiLetter(office[0]) || !char.IsAsciiLetter(office[1]) || office == "US")
        {
            return forms;
        }

        if (normalised.Length > 2 && normalised.StartsWith(office, StringComparison.Ordinal) && char.IsAsciiDigit(normalised[2]))
        {
            forms.Add(normalised[2..]);
        }
        else
        {
            forms.Add(office + normalised);
        }

        // A PCT application number printed without its PCT/ (US2023/050012): Normalise drops a leading US label, so the form is
        // built from the printed text, which keeps the receiving-office letters.
        if (office == "WO" && !normalised.StartsWith("PCT", StringComparison.Ordinal) && Normalise("PCT/" + printed) is { } pct)
        {
            forms.Add(pct);
        }

        // DEF-27 (#4057): the identity form is always one of the forms, so a mail match finds a right by its identity number.
        if (IdentityNumber(office, printed) is { } identity && !forms.Contains(identity, StringComparer.Ordinal))
        {
            forms.Add(identity);
        }

        return forms;
    }

    /// <summary>
    /// DEF-27 (#4057; FR-10): the office-canonical identity number of a right at <paramref name="officeSt3Code"/>, so one
    /// application number typed two ways keys one right. The identity alternate key, the create's duplicate confirmation and
    /// onboarding's in-batch duplicate check all use this; the printed and the <see cref="Normalise"/> columns are unchanged.
    /// </summary>
    /// <remarks>
    /// <para><b>Rules</b>, applied to the <see cref="Normalise"/> result (null input stays null, so a right with no number is not keyed):</para>
    /// <list type="number">
    /// <item><b>The right's own office prefix is removed.</b> When the number starts with the office's two-letter ST.3 code followed by a
    /// digit, the code is removed (<c>EP</c>: <c>EP23123456.7</c> and <c>23123456.7</c> both give <c>231234567</c>). A prefix of a
    /// DIFFERENT office is never removed (<c>DE…</c> at <c>EP</c> stays <c>DE…</c>). <c>US</c> needs nothing more: <see cref="Normalise"/>
    /// already drops it.</item>
    /// <item><b>At <c>WO</c>, the <c>PCT</c> marker is removed</b> and the receiving office kept: <c>PCT/US2023/050012</c> and
    /// <c>US2023/050012</c> both give <c>US2023050012</c> (built from the printed text, because <see cref="Normalise"/> would drop the
    /// <c>US</c> receiving office of the bare form). A marker with no receiving office (<c>PCT/2023/050012</c>) gives the bare digits,
    /// as <c>2023/050012</c> does. Then rule 1 (a leading <c>WO</c> is removed).</item>
    /// <item><b>No office</b> (null, or not two ASCII letters): the <see cref="Normalise"/> result, unchanged.</item>
    /// </list>
    /// <para>Idempotent per office. The result is always one of the forms <see cref="NormaliseForOffice"/> returns for the same office
    /// and number. Pure; no I/O.</para>
    /// </remarks>
    /// <param name="officeSt3Code">The right's office, as its WIPO ST.3 code (two letters, any case).</param>
    /// <param name="printed">The number as printed.</param>
    public static string? IdentityNumber(string? officeSt3Code, string? printed)
    {
        var normalised = Normalise(printed);
        if (normalised is null)
        {
            return null;
        }

        var office = officeSt3Code?.Trim().ToUpperInvariant();
        if (office is not { Length: 2 } || !char.IsAsciiLetter(office[0]) || !char.IsAsciiLetter(office[1]))
        {
            return normalised;
        }

        if (office == "WO")
        {
            // The PCT form of the number, built from the printed text when it carries no PCT marker (keeps a US receiving office).
            var pct = normalised.StartsWith("PCT", StringComparison.Ordinal) ? normalised : Normalise("PCT/" + printed)!;
            if (pct.Length > 3 && char.IsAsciiDigit(pct[3]))
            {
                normalised = pct[3..];
            }
            else if (pct.Length > 5 && char.IsAsciiLetter(pct[3]) && char.IsAsciiLetter(pct[4]) && char.IsAsciiDigit(pct[5]))
            {
                normalised = pct[3..];
            }
        }

        return normalised.Length > 2 && normalised.StartsWith(office, StringComparison.Ordinal) && char.IsAsciiDigit(normalised[2])
            ? normalised[2..]
            : normalised;
    }

    /// <summary>
    /// Normalises a printed publication, registration or patent number and separates a trailing kind code
    /// (<c>EP1234567B1</c> gives <c>EP1234567</c> and <c>B1</c>). Null for input <see cref="Normalise"/> returns null for.
    /// </summary>
    public static IpNumberParts? Split(string? printed)
    {
        var normalised = Normalise(printed);
        if (normalised is null)
        {
            return null;
        }

        // The number must end in a digit before the kind code, so a bare letter suffix is never taken for one and a
        // number of only letters and a trailing digit (DM1) is never split. A bare trailing X is the check character of a
        // Chinese number (ZL202580001234.X), not a kind code, so it stays in the number.
        var end = normalised.Length;
        var kindStart = end;
        if (char.IsAsciiDigit(normalised[end - 1]) && end >= 2 && char.IsAsciiLetter(normalised[end - 2]))
        {
            kindStart = end - 2;
        }
        else if (char.IsAsciiLetter(normalised[end - 1]) && normalised[end - 1] != 'X')
        {
            kindStart = end - 1;
        }

        if (kindStart == end || kindStart == 0 || !char.IsAsciiDigit(normalised[kindStart - 1]))
        {
            return new IpNumberParts(normalised, null);
        }

        return new IpNumberParts(normalised[..kindStart], normalised[kindStart..]);
    }

    private static bool IsLabel(ReadOnlySpan<char> span) =>
        span[0] == 'U' && span[1] == 'S';
}
