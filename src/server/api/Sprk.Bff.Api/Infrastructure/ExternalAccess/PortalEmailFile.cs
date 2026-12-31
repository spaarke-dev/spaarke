using System.Text;

namespace Sprk.Bff.Api.Infrastructure.ExternalAccess;

/// <summary>
/// The file the portal gives for a document: an email file (.eml) without its blind-copy line, any other file as it is stored.
/// </summary>
/// <remarks>
/// <para>Only the message's own header block is read, at most <see cref="MaxHeaderBytes"/> of it. The <c>Bcc</c> and
/// <c>Resent-Bcc</c> fields are left out, folded lines included; every other byte, <c>To</c> and <c>Cc</c> among them, is passed on
/// unchanged, and the body is streamed, never parsed. A header block that cannot be read with certainty gives no file
/// (<see langword="null"/>): the caller answers its refusal. The stored file is not touched.</para>
/// <para>The answer for an email has no length (it is not seekable), so no size of the stored file goes out with it.</para>
/// <para>Not covered: an Outlook <c>.msg</c> file, and an email attached inside another email.</para>
/// <para>Every portal route that returns a document's bytes goes through <see cref="OpenAsync"/>
/// (enforced by <c>ExternalFileStoreRouteCensusTests</c>).</para>
/// </remarks>
internal static class PortalEmailFile
{
    /// <summary>The most header bytes read: far above a real message's header, small enough to hold in memory.</summary>
    internal const int MaxHeaderBytes = 1024 * 1024;

    private const int ReadSize = 16 * 1024;

    private static ReadOnlySpan<byte> Utf8Mark => [0xEF, 0xBB, 0xBF];

    /// <summary>
    /// The stream to send for <paramref name="document"/>, or <see langword="null"/> when it is an email whose header cannot be read.
    /// Takes over <paramref name="stored"/>: the returned stream disposes it, and it is disposed when none is returned.
    /// </summary>
    internal static async Task<Stream?> OpenAsync(
        ExternalDataService.DocumentScopeRead document, Stream stored, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(stored);
        return document.IsEmailFile ? await WithoutBlindCopyAsync(stored, ct) : stored;
    }

    /// <summary>Whether a file name is an email file's.</summary>
    internal static bool IsEmailName(string? name) =>
        name is not null && name.Trim().TrimEnd('.', ' ').EndsWith(".eml", StringComparison.OrdinalIgnoreCase);

    private static async Task<Stream?> WithoutBlindCopyAsync(Stream stored, CancellationToken ct)
    {
        var handedOver = false;
        try
        {
            var read = new byte[ReadSize];
            var length = 0;
            var headerEnd = -1;
            while (headerEnd < 0)
            {
                if (length == read.Length)
                {
                    if (length >= MaxHeaderBytes)
                        return null;
                    Array.Resize(ref read, Math.Min(read.Length * 2, MaxHeaderBytes));
                }

                var count = await stored.ReadAsync(read.AsMemory(length), ct);
                if (count == 0)
                {
                    headerEnd = length; // a message without a body
                    break;
                }

                headerEnd = EndOfHeader(read.AsSpan(0, length + count), Math.Max(0, length - 2));
                length += count;
            }

            if (WithoutBlindCopy(read.AsSpan(0, headerEnd)) is not { } header)
                return null;

            handedOver = true;
            return new JoinedStream(header, read.AsMemory(headerEnd, length - headerEnd), stored);
        }
        finally
        {
            if (!handedOver)
                await stored.DisposeAsync();
        }
    }

    /// <summary>Where the empty line that ends the header block starts, or -1. <paramref name="from"/>: where to look on from.</summary>
    private static int EndOfHeader(ReadOnlySpan<byte> bytes, int from)
    {
        for (var i = from; i < bytes.Length; i++)
        {
            if (bytes[i] != '\n')
                continue;
            if (i + 1 < bytes.Length && bytes[i + 1] == '\n')
                return i + 1;
            if (i + 2 < bytes.Length && bytes[i + 1] == '\r' && bytes[i + 2] == '\n')
                return i + 1;
        }

        return -1;
    }

    /// <summary>
    /// The header block without its blind-copy fields, or <see langword="null"/> when a line of it is not a header field, a folded line
    /// of one, or the mailbox line a stored message may start with.
    /// </summary>
    private static byte[]? WithoutBlindCopy(ReadOnlySpan<byte> header)
    {
        var kept = new MemoryStream(header.Length);
        var rest = header;
        if (rest.StartsWith(Utf8Mark))
        {
            kept.Write(Utf8Mark);
            rest = rest[Utf8Mark.Length..];
        }

        var first = true;
        var anyField = false;
        var dropping = false;
        while (!rest.IsEmpty)
        {
            var newLine = rest.IndexOf((byte)'\n');
            var line = newLine < 0 ? rest : rest[..(newLine + 1)];
            rest = rest[line.Length..];

            var text = line;
            if (text[^1] == '\n')
                text = text[..^1];
            if (!text.IsEmpty && text[^1] == '\r')
                text = text[..^1];

            // A lone carriage return or a zero byte: readers differ on what it means.
            if (text.IsEmpty || text.IndexOfAny((byte)'\r', (byte)0) >= 0)
                return null;

            if (text[0] is (byte)' ' or (byte)'\t')
            {
                if (!anyField)
                    return null; // nothing it could belong to
            }
            else if (FieldName(text) is { } name)
            {
                anyField = true;
                dropping = name.Equals("Bcc", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("Resent-Bcc", StringComparison.OrdinalIgnoreCase);
            }
            else if (!first || !text.StartsWith("From "u8))
            {
                return null;
            }

            first = false;
            if (!dropping)
                kept.Write(line);
        }

        return anyField ? kept.ToArray() : null;
    }

    /// <summary>The name of a header field line (blanks before the colon are allowed, as old mail has them), or <see langword="null"/>.</summary>
    private static string? FieldName(ReadOnlySpan<byte> line)
    {
        var colon = line.IndexOf((byte)':');
        if (colon < 0)
            return null;
        var name = line[..colon].TrimEnd(" \t"u8);
        if (name.IsEmpty)
            return null;
        foreach (var b in name)
        {
            if (b is <= 32 or >= 127)
                return null;
        }

        return Encoding.ASCII.GetString(name);
    }

    /// <summary>The kept header, what was read beyond it, and the rest of the stored file, read once from start to end.</summary>
    private sealed class JoinedStream(ReadOnlyMemory<byte> header, ReadOnlyMemory<byte> readAhead, Stream rest) : Stream
    {
        private ReadOnlyMemory<byte> _header = header;
        private ReadOnlyMemory<byte> _readAhead = readAhead;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(Span<byte> buffer)
        {
            var held = TakeHeld(buffer);
            return held > 0 || buffer.IsEmpty ? held : rest.Read(buffer);
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var held = TakeHeld(buffer.Span);
            return held > 0 || buffer.IsEmpty ? ValueTask.FromResult(held) : rest.ReadAsync(buffer, cancellationToken);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        private int TakeHeld(Span<byte> buffer)
        {
            ref var from = ref _readAhead;
            if (!_header.IsEmpty)
                from = ref _header;
            var count = Math.Min(from.Length, buffer.Length);
            from.Span[..count].CopyTo(buffer);
            from = from[count..];
            return count;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                rest.Dispose();
            base.Dispose(disposing);
        }

        public override async ValueTask DisposeAsync()
        {
            await rest.DisposeAsync();
            GC.SuppressFinalize(this);
        }
    }
}
