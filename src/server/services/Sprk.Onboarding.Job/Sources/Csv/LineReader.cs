using System.Text;

namespace Sprk.Onboarding.Job.Sources.Csv;

/// <summary>One line: its number from 1, its text and its end as written. A line over the limit has no text.</summary>
internal readonly record struct SourceLine(long Number, string Text, string Ending, bool TooLong);

/// <summary>Reads lines that end with LF, CRLF or CR, and never holds more of one than the limit.</summary>
internal sealed class LineReader(TextReader reader, int maxLength)
{
    private readonly char[] _buffer = new char[8192];
    private int _position;
    private int _count;
    private long _number;

    public async ValueTask<SourceLine?> ReadAsync(CancellationToken ct)
    {
        var text = new StringBuilder();
        var tooLong = false;
        var any = false;
        while (true)
        {
            if (_position == _count && !await FillAsync(ct).ConfigureAwait(false))
            {
                return any ? new SourceLine(++_number, text.ToString(), "", tooLong) : null;
            }

            any = true;
            var at = _buffer.AsSpan(_position, _count - _position).IndexOfAny('\r', '\n');
            var take = at < 0 ? _count - _position : at;
            if (!tooLong && text.Length + take > maxLength)
            {
                tooLong = true;
                text.Clear();
            }

            if (!tooLong)
            {
                text.Append(_buffer, _position, take);
            }

            _position += take;
            if (at < 0)
            {
                continue;
            }

            var ending = _buffer[_position++] == '\n' ? "\n" : "\r";
            if (ending == "\r" && (_position < _count || await FillAsync(ct).ConfigureAwait(false)) && _buffer[_position] == '\n')
            {
                _position++;
                ending = "\r\n";
            }

            return new SourceLine(++_number, text.ToString(), ending, tooLong);
        }
    }

    private async ValueTask<bool> FillAsync(CancellationToken ct)
    {
        _count = await reader.ReadAsync(_buffer.AsMemory(), ct).ConfigureAwait(false);
        _position = 0;
        return _count > 0;
    }
}
