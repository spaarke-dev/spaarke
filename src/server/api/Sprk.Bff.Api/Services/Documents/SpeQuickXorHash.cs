namespace Sprk.Bff.Api.Services.Documents;

/// <summary>
/// SharePoint Embedded's <c>quickXorHash</c> content identity (the value Graph returns as <c>file.hashes.quickXorHash</c>),
/// computed locally over bytes that have not been uploaded yet. Microsoft's published algorithm: a 160-bit block into which
/// byte <c>i</c> is XORed at bit <c>(11 * i) mod 160</c>, wrapping round the block; the total length (64-bit, little-endian)
/// is XORed into the last 8 bytes; the result is Base64.
/// </summary>
/// <remarks>
/// <para>Task 162 (#4105): an editable Office save finds the byte-identical canonical it copies by this hash
/// (<see cref="ContentDedupDetector"/>). SPE computes it only after an upload, which is too late to choose a secure
/// canonical's container; computing the same value over the exact bytes about to be uploaded lets the save decide before
/// anything is written. Pinned against the published test vectors (<c>tests/unit/domain/Documents</c>). A wrong value here
/// can only miss a canonical, and the save's post-upload identity read (SPE's own value) stays the backstop.</para>
/// <para>Bit <c>n</c> of the block is bit <c>n % 8</c> of byte <c>n / 8</c>: the layout of the reference implementation's
/// three little-endian cells (64 + 64 + 32 bits). 160 is a multiple of 8, so a byte that straddles a byte boundary spills
/// into the next byte, and the last byte spills into the first.</para>
/// </remarks>
public static class SpeQuickXorHash
{
    private const int WidthInBytes = 20; // 160 bits
    private const int WidthInBits = WidthInBytes * 8;
    private const int Shift = 11;

    /// <summary>The Base64 <c>quickXorHash</c> of <paramref name="content"/>.</summary>
    public static string Compute(ReadOnlySpan<byte> content)
    {
        Span<byte> block = stackalloc byte[WidthInBytes];
        block.Clear();

        var bitOffset = 0;
        foreach (var value in content)
        {
            var byteIndex = bitOffset / 8;
            var bitInByte = bitOffset % 8;
            block[byteIndex] ^= (byte)(value << bitInByte);
            if (bitInByte != 0)
            {
                block[(byteIndex + 1) % WidthInBytes] ^= (byte)(value >> (8 - bitInByte));
            }

            bitOffset = (bitOffset + Shift) % WidthInBits;
        }

        var length = (ulong)content.Length;
        for (var i = 0; i < 8; i++)
        {
            block[WidthInBytes - 8 + i] ^= (byte)(length >> (8 * i));
        }

        return Convert.ToBase64String(block);
    }
}
