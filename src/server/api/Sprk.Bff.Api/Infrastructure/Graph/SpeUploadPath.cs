namespace Sprk.Bff.Api.Infrastructure.Graph;

/// <summary>
/// The ONE filename sanitizer for every value that becomes a SharePoint Embedded upload path.
///
/// <para><b>The defect this exists to close.</b> <c>SpeFileStore.UploadSmallAsync</c> resolves to
/// <c>graphClient.Drives[id].Root.ItemWithPath(path).Content.PutAsync(...)</c>, and Graph creates EVERY
/// <c>'/'</c>-delimited segment of that path as a FOLDER, implicitly, as a side effect of the upload. A
/// server-side upload therefore has no "file name" concept at all — <b>the file name IS the whole path</b>.
/// On 2026-08-28 that turned the Word add-in's free-text "Document Name" box into a folder factory: a user
/// typed a DATE, <c>"New Word Document from Word Web Add In 8/24/2026"</c>, and Graph minted a folder
/// <c>…Add In 8</c> containing a folder <c>24</c> containing an extension-less file <c>2026</c>. That is the
/// origin of the mystery folders in SPE Admin — our own app-only upload, which is also why SPE Admin showed
/// no human creator and the folders looked externally created.</para>
///
/// <para><b>Why the character set is stated explicitly rather than inherited from the host OS.</b> The BFF
/// publishes <c>linux-x64</c>, where <c>Path.GetInvalidFileNameChars()</c> returns only
/// <c>{'\0', '/'}</c>. Two consequences, both load-bearing:</para>
/// <list type="bullet">
///   <item><description><c>'/'</c> IS stripped on Linux — the character that matters most, per above.</description></item>
///   <item><description><c>'\\'</c>, <c>'&lt;'</c>, <c>'&gt;'</c>, <c>':'</c>, <c>'"'</c>, <c>'|'</c>,
///     <c>'?'</c>, <c>'*'</c> are NOT stripped on Linux, so they survive into names SharePoint rejects or
///     that break on Windows clients (Outlook opens the .eml files this produces). <c>'\\'</c> also reads as
///     a separator to some SharePoint surfaces. A test asserting those chars are stripped therefore PASSES on
///     a Windows dev box and would have been wrong in production — exactly what
///     <c>GraphMessageToEmlConverterTests.ConvertToEml_FileName_ContainsSanitizedSubjectAndDate</c> was doing
///     before this consolidation.</description></item>
/// </list>
///
/// <para><b>Why here and not in the facade.</b> Sanitizing inside <c>SpeFileStore</c> would also rewrite
/// the OBO upload routes, whose <c>{*path}</c> is a wildcard where the caller may legitimately address a
/// sub-path inside the destination the SERVER resolved. That capability is
/// deliberate, so the facade stays path-transparent and sanitization happens at each site that knows its
/// value is a FILE NAME. <c>tests/Spaarke.ArchTests/SpeUploadPathIsFlatGuardTests.cs</c> is what stops a new
/// site from forgetting.</para>
///
/// <para><b>Why here and not in <c>Services/Office/OfficeEmailEnricher</c>, where the implementation used to
/// live.</b> Callers span <c>Api/</c>, <c>Services/Communication/</c>, <c>Services/Workspace/</c>,
/// <c>Services/Ai/</c>, <c>Services/Compose/</c> and <c>Workers/</c>. Reaching into <c>Services/Office</c>
/// from all of those is the inverted dependency that made four separate authors write their own private copy
/// instead (root CLAUDE.md §11 — one component that works, not five that overlap). <c>Infrastructure/Graph</c>
/// is where <c>SpeFileStore</c> lives, which is the thing whose contract this encodes.</para>
/// </summary>
public static class SpeUploadPath
{
    /// <summary>The default replacement when sanitizing removes everything.</summary>
    public const string DefaultFallback = "untitled";

    /// <summary>
    /// Windows reserves a stricter superset of invalid filename characters than Linux; this is that
    /// superset, unioned with whatever the host OS reports so nothing is lost on a Windows runner either.
    /// </summary>
    private static readonly HashSet<char> InvalidFileNameChars = new(
        Path.GetInvalidFileNameChars()
            .Concat(new[] { '<', '>', ':', '"', '/', '\\', '|', '?', '*' }));

    /// <summary>
    /// Sanitizes a value for use as a filename AND, because a filename is the whole SPE upload path, as a
    /// single safe path segment: every path separator is removed, so the result can never cause Graph to
    /// implicitly create a folder.
    /// </summary>
    /// <param name="name">The raw name. May be null/blank — the fallback is returned.</param>
    /// <param name="maxLength">
    /// Optional cap on the sanitized result, applied AFTER stripping. <c>0</c> (the default) means no cap.
    /// The .eml/transcript generators pass 50 because they compose <c>{subject}_{timestamp}.eml</c> and a
    /// long subject would otherwise dominate the name.
    /// </param>
    /// <param name="fallback">
    /// Returned when the input is blank or sanitizes to nothing. Never return an empty string here: an empty
    /// upload path makes the Graph PUT target the drive ROOT itself rather than an item in it.
    /// </param>
    public static string SanitizeFileName(string? name, int maxLength = 0, string fallback = DefaultFallback)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return fallback;
        }

        var sanitized = new string(name.Where(c => !InvalidFileNameChars.Contains(c)).ToArray()).Trim();

        if (maxLength > 0 && sanitized.Length > maxLength)
        {
            sanitized = sanitized[..maxLength].TrimEnd();
        }

        return string.IsNullOrWhiteSpace(sanitized) ? fallback : sanitized;
    }

    /// <summary>
    /// THE rule that keeps several files stored under one owner id (<c>{ownerId:N}_{name}</c>) apart when their names repeat:
    /// <paramref name="safeName"/> itself when it is not in <paramref name="used"/> yet, else the first free
    /// <c>"{stem} (n){extension}"</c> for n = 2, 3, …. Records the name it returns in <paramref name="used"/>.
    /// </summary>
    /// <remarks>
    /// <para>Moved here from <c>CommunicationService</c>'s outbound archive (spaarkeai-word-add-in-r1 task 145), so the
    /// outbound archive, the inbound mailbox capture and the Office email save use ONE rule rather than three.
    /// <c>UploadSmallAsync</c> is a path-keyed PUT that replaces silently, so two attachments of one email that share a name
    /// must not share a path.</para>
    /// <para>A name that occurs once gets no suffix, so its stored path is exactly the path it had before this rule. The
    /// suffix depends only on the order the names are recorded in, so a caller that records the same names in the same
    /// order (a retry) gets the same names back. Pass a set built with <see cref="StringComparer.OrdinalIgnoreCase"/>: SPE
    /// paths are case-insensitive.</para>
    /// </remarks>
    /// <param name="safeName">A name ALREADY sanitized by <see cref="SanitizeFileName"/> at the call site (the flat-upload-path
    /// guard reads the sanitizer there). The suffix adds no separator, so the result stays one flat segment.</param>
    /// <param name="used">The names already taken under the same owner id.</param>
    public static string UniqueFileName(string safeName, ISet<string> used)
    {
        ArgumentNullException.ThrowIfNull(used);
        if (used.Add(safeName))
        {
            return safeName;
        }

        var stem = Path.GetFileNameWithoutExtension(safeName);
        var extension = Path.GetExtension(safeName);
        for (var n = 2; ; n++)
        {
            var candidate = RepeatCandidate(stem, n, extension);
            if (used.Add(candidate))
            {
                return candidate;
            }
        }
    }

    /// <summary>
    /// <c>"{stem} ({n}){extension}"</c>, or <c>"({n}){extension}"</c> for an empty stem (a name that is only an extension, such as
    /// <c>.pdf</c>). Review K1 (task 146): a leading space is trimmed by <see cref="SanitizeFileName"/>, which every upload applies
    /// again, so <c>" (2).pdf"</c> would be stored as <c>"(2).pdf"</c> — another attachment's name. Every candidate is therefore
    /// unchanged by the sanitizer: <paramref name="stem"/> and <paramref name="extension"/> come from a sanitized name.
    /// </summary>
    private static string RepeatCandidate(string stem, int n, string extension) =>
        stem.Length == 0 ? $"({n}){extension}" : $"{stem} ({n}){extension}";

    /// <summary>The text before the number in <see cref="RepeatCandidate"/>'s shape for <paramref name="stem"/>.</summary>
    private static string RepeatPrefix(string stem) => stem.Length == 0 ? "(" : stem + " (";

    /// <summary>
    /// The name the DOCUMENT of an attachment carries (<c>sprk_documentname</c>): the attachment's own name, unsanitized and
    /// unprefixed, with the SAME <c>" (n)"</c> its stored file got from <see cref="UniqueFileName"/> when the own name repeats
    /// among the email's attachments: <c>exhibit1.pdf</c>, <c>exhibit1 (2).pdf</c>, <c>exhibit1 (3).pdf</c>
    /// (spaarkeai-word-add-in-r1 task 146, owner 2026-11-30).
    /// </summary>
    /// <remarks>
    /// <para>The number is READ from <paramref name="storedName"/>, the one decision <see cref="UniqueFileName"/> made, never
    /// counted again here, so the two cannot disagree (an add to a saved <c>.eml</c> whose <c>" (2)"</c> is already taken stores
    /// and names the new file <c>" (3)"</c>).</para>
    /// <para>A name that does not repeat keeps exactly its own name, even when its stored name got a suffix because a DIFFERENT
    /// name sanitizes to the same stored name (<c>a?.pdf</c> and <c>a.pdf</c>). <c>sprk_filename</c> stays the own name: the
    /// saved-name matches read it back with <see cref="IsRepeatSuffixedName"/>.</para>
    /// </remarks>
    /// <param name="ownName">The attachment's own name, as the email has it.</param>
    /// <param name="storedName">The name <see cref="UniqueFileName"/> returned for it (without the owner-id prefix).</param>
    /// <param name="ownNameRepeats">Whether another attachment of the same email has the same own name (case-insensitive).</param>
    /// <param name="maxLength">The length the caller truncates the document name to (<c>0</c> = none). A suffixed name longer
    /// than that is NOT returned: truncating it would cut the suffix and leave a name no saved-name match recognises, so the
    /// own name (the pre-task-146 name) is returned instead and the caller truncates it as before.</param>
    public static string AttachmentDocumentName(string ownName, string storedName, bool ownNameRepeats, int maxLength = 0)
    {
        ArgumentNullException.ThrowIfNull(ownName);
        if (!ownNameRepeats || storedName is null)
        {
            return ownName;
        }

        var n = RepeatNumberOf(SanitizeFileName(ownName), storedName);
        if (n < 2)
        {
            return ownName;
        }

        var suffixed = WithRepeatSuffix(ownName, n);
        return maxLength > 0 && suffixed.Length > maxLength ? ownName : suffixed;
    }

    /// <summary>
    /// True when <paramref name="documentName"/> is exactly <paramref name="fileName"/> with <c>" (n)"</c> (n ≥ 2) inserted
    /// before its extension — the shape <see cref="AttachmentDocumentName"/> writes for a repeated attachment name, whose
    /// <c>sprk_filename</c> is the attachment's own name (task 146). Ordinal: the two are written from one value.
    /// </summary>
    public static bool IsRepeatSuffixedName(string? documentName, string? fileName)
    {
        if (string.IsNullOrEmpty(documentName) || string.IsNullOrEmpty(fileName))
        {
            return false;
        }

        var (stem, extension) = SplitExtension(fileName);
        var prefix = RepeatPrefix(stem);
        var suffix = ")" + extension;
        if (documentName.Length <= prefix.Length + suffix.Length
            || !documentName.StartsWith(prefix, StringComparison.Ordinal)
            || !documentName.EndsWith(suffix, StringComparison.Ordinal))
        {
            return false;
        }

        return ParseRepeatNumber(documentName.AsSpan(prefix.Length, documentName.Length - prefix.Length - suffix.Length)) >= 2;
    }

    /// <summary>The n of <paramref name="storedName"/> = <c>"{stem} ({n}){extension}"</c> of <paramref name="safeName"/>, exactly
    /// as <see cref="UniqueFileName"/> builds it; 0 when it is <paramref name="safeName"/> itself or not of that shape.</summary>
    private static int RepeatNumberOf(string safeName, string storedName)
    {
        if (string.Equals(storedName, safeName, StringComparison.Ordinal))
        {
            return 0;
        }

        var prefix = RepeatPrefix(Path.GetFileNameWithoutExtension(safeName));
        var suffix = ")" + Path.GetExtension(safeName);
        if (storedName.Length <= prefix.Length + suffix.Length
            || !storedName.StartsWith(prefix, StringComparison.Ordinal)
            || !storedName.EndsWith(suffix, StringComparison.Ordinal))
        {
            return 0;
        }

        return ParseRepeatNumber(storedName.AsSpan(prefix.Length, storedName.Length - prefix.Length - suffix.Length));
    }

    /// <summary>The digits <see cref="UniqueFileName"/> writes (an int, no sign, no leading zero), else 0.</summary>
    private static int ParseRepeatNumber(ReadOnlySpan<char> digits)
    {
        if (digits.IsEmpty || digits[0] == '0')
        {
            return 0;
        }

        foreach (var ch in digits)
        {
            if (ch is < '0' or > '9')
            {
                return 0;
            }
        }

        return int.TryParse(digits, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n)
            ? n
            : 0;
    }

    /// <summary><paramref name="ownName"/> with <c>" (n)"</c> before its extension, as <see cref="UniqueFileName"/> places it.</summary>
    private static string WithRepeatSuffix(string ownName, int n)
    {
        var (stem, extension) = SplitExtension(ownName);
        return RepeatCandidate(stem, n, extension);
    }

    /// <summary>
    /// A raw name's stem and extension, the way <see cref="Path.GetExtension(string?)"/> splits a file name (the last <c>'.'</c>
    /// that is not the last character), but over the WHOLE raw name: an attachment's own name may hold <c>'/'</c> or
    /// <c>'\\'</c>, which the <see cref="Path"/> helpers would read as a folder and drop. A <c>'.'</c> before such a character
    /// is not an extension.
    /// </summary>
    private static (string Stem, string Extension) SplitExtension(string name)
    {
        var dot = name.LastIndexOf('.');
        var separator = name.LastIndexOfAny(new[] { '/', '\\' });
        return dot > separator && dot < name.Length - 1
            ? (name[..dot], name[dot..])
            : (name, string.Empty);
    }

    /// <summary>
    /// True when <paramref name="segment"/> is usable as ONE segment of an SPE path: non-blank, not a
    /// relative-navigation token, and free of every character that is invalid in a name.
    /// </summary>
    /// <remarks>
    /// <para>The sibling of <see cref="SanitizeFileName"/> for the one surface that cannot simply strip:
    /// the OBO upload routes (record-keyed, record-less, and upload-session), whose <c>{*path}</c> is a
    /// wildcard where the caller MAY legitimately address a location inside the destination. Silently rewriting a
    /// caller's path would change where their bytes land without telling them, so that route REJECTS
    /// (400 ValidationProblem) instead of sanitizing — which is why this returns a verdict rather than a
    /// cleaned string.</para>
    ///
    /// <para><c>'/'</c> is excluded from the check because it is the SEPARATOR the caller splits on; the
    /// caller must split first and validate each segment. That split is what preserves the sub-path
    /// capability while still closing unsafe segments.</para>
    /// </remarks>
    public static bool IsSafeSegment(string? segment)
    {
        if (string.IsNullOrWhiteSpace(segment))
        {
            return false;
        }

        // "." and ".." are relative navigation, never names. Graph's behaviour for either is not something
        // to find out in production.
        if (segment is "." or "..")
        {
            return false;
        }

        foreach (var ch in segment)
        {
            if (ch != '/' && InvalidFileNameChars.Contains(ch))
            {
                return false;
            }
        }

        return true;
    }
}
