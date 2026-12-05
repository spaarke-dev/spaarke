namespace Sprk.Bff.Api.Services.Communication.Engine.Rungs;

/// <summary>
/// Shared formatting for the quote-delimited values in the rungs' provenance mini-format (e.g. the affinity rung's
/// <c>reason="…"</c> and the id-reverse-lookup rung's <c>value="…"</c>), parsed by the CommunicationConnections review
/// UI (<c>provenance.ts</c>) with key-anchored regexes.
/// </summary>
/// <remarks>
/// <para>
/// The review-UI parser extracts each quote-delimited value with the key-anchored regex
/// <c>key="([^"]*)"</c> and has NO unescape step. A raw double-quote inside an interpolated
/// VALUE would therefore prematurely close its segment or inject a spurious key.
/// </para>
/// <para>
/// We neutralize the delimiter by replacing an embedded <c>"</c> with a single quote before
/// interpolation. This is deliberately SERVER-SIDE ONLY (no backslash escaping) so the existing
/// shipped PCF parser keeps working unchanged — a backslash escape would need a matching
/// client-side unescape + PCF rebundle.
/// </para>
/// <para>
/// Provenance stores ids, not display values: the name/number-match and attachment-document rungs no longer write
/// candidate names, record numbers or file names into provenance (names are resolved for the reader at display time).
/// Values escaped here come from the email itself or are engine-generated.
/// </para>
/// </remarks>
internal static class RungProvenanceFormat
{
    /// <summary>
    /// Makes <paramref name="value"/> safe to embed inside a double-quote-delimited provenance
    /// segment by replacing embedded double-quotes with single quotes. Null/empty → empty string.
    /// </summary>
    public static string EscapeValue(string? value) =>
        string.IsNullOrEmpty(value) ? string.Empty : value.Replace('"', '\'');
}
