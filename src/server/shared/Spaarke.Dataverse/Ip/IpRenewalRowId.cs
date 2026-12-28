using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Spaarke.Dataverse.Ip;

/// <summary>
/// spaarke-ip-module-r1: the ONE formula of a renewal row's id. The id is derived from the row's right, design item and period, so every
/// writer of the same period names the same row. A writer creates the row at this id with Create, never an upsert. The BFF's renewal
/// writer and an import host both call it, and <see cref="IpRenewalRowIdCheck"/> refuses a create at any other id.
/// </summary>
/// <remarks>
/// <para><b>Stored ids depend on it.</b> The input text and the byte steps never change: <c>IpRenewalRowIdTests</c> pins known ids.</para>
/// <para><b>One copy.</b> <c>IpRuleCoreGuardTests</c> fails when the formula's prefix appears in another C# file under <c>src</c>.
/// <c>scripts/Set-IpRenewalSchema.ps1</c> has its own PowerShell version, which its Pester test compares with this source.</para>
/// </remarks>
public static class IpRenewalRowId
{
    /// <summary>The highest period number the table takes (<c>sprk_periodnumber</c>, 1 to 200).</summary>
    public const int MaxPeriod = 200;

    /// <summary>
    /// The row id of (right, design item, period): version 8, RFC 9562; the creating-Action writer's derivation, under its own namespace
    /// text. <paramref name="designItemId"/> is <c>null</c> for a right that renews as a whole.
    /// </summary>
    public static Guid RowIdOf(Guid rightId, Guid? designItemId, int periodNumber)
    {
        var design = designItemId is { } d ? d.ToString("D") : "-";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(
            $"ip-renewal-period|{rightId:D}|{design}|{periodNumber.ToString(CultureInfo.InvariantCulture)}"));
        var bytes = hash[..16];
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x80);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes, bigEndian: true);
    }
}
