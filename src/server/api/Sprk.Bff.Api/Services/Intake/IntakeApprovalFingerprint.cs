using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.WebUtilities;

namespace Sprk.Bff.Api.Services.Intake;

/// <summary>
/// What an approval was given for, as one short value stored on the run (task 043): the first 128 bits of a SHA-256, base64url. The Return
/// computes it again from the rows as they are then; a different value is not what was approved.
/// </summary>
internal static class IntakeApprovalFingerprint
{
    private const int Bytes = 16;

    /// <summary>The files: every approved document with its drive id and item id, in document id order.</summary>
    public static string OfFiles(IEnumerable<(Guid DocumentId, string DriveId, string ItemId)> files) =>
        Of(["files", .. files.OrderBy(f => f.DocumentId).SelectMany(f => new[] { f.DocumentId.ToString("N"), f.DriveId, f.ItemId })]);

    /// <summary>The recipient: the requester contact and its address, trimmed and without regard to case. The address itself is never stored.</summary>
    public static string OfRecipient(Guid contactId, string? address) =>
        Of(["recipient", contactId.ToString("N"), (address ?? string.Empty).Trim().ToUpperInvariant()]);

    /// <summary>Each part is written after its length, so no two lists of parts read the same.</summary>
    private static string Of(IEnumerable<string> parts)
    {
        var text = new StringBuilder();
        foreach (var part in parts)
        {
            text.Append(part.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(part).Append('\n');
        }

        return WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())), 0, Bytes);
    }
}
