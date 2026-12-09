using System.Text;

namespace RengaMcp.Bridge.Protocol;

/// <summary>Result of reading one protocol line.</summary>
public readonly record struct LineReadResult(string? Line, bool TooLong, bool EndOfStream);

/// <summary>
/// Reads newline-delimited UTF-8 messages with a hard size limit per line.
/// Unlike <see cref="StreamReader.ReadLine"/>, an oversized line never grows memory
/// without bound: the rest of it is skipped and reported as <c>TooLong</c>.
/// </summary>
public sealed class BoundedLineReader
{
    private readonly Stream stream;
    private readonly int maxBytes;
    private readonly byte[] buffer = new byte[64 * 1024];
    private int bufferLength;
    private int bufferPos;

    public BoundedLineReader(Stream stream, int maxBytes)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxBytes, 16);
        this.stream = stream;
        this.maxBytes = maxBytes;
    }

    public LineReadResult ReadLine()
    {
        using var line = new MemoryStream();
        var tooLong = false;
        while (true)
        {
            if (bufferPos >= bufferLength)
            {
                bufferLength = stream.Read(buffer, 0, buffer.Length);
                bufferPos = 0;
                if (bufferLength <= 0)
                {
                    if (tooLong)
                    {
                        return new LineReadResult(null, true, true);
                    }

                    return line.Length > 0
                        ? new LineReadResult(Decode(line), false, false)
                        : new LineReadResult(null, false, true);
                }
            }

            var newline = Array.IndexOf(buffer, (byte)'\n', bufferPos, bufferLength - bufferPos);
            var end = newline >= 0 ? newline : bufferLength;
            var count = end - bufferPos;
            if (!tooLong)
            {
                if (line.Length + count > maxBytes)
                {
                    tooLong = true;
                    line.SetLength(0);
                }
                else
                {
                    line.Write(buffer, bufferPos, count);
                }
            }

            bufferPos = end;
            if (newline >= 0)
            {
                bufferPos++; // skip '\n'
                return tooLong ? new LineReadResult(null, true, false) : new LineReadResult(Decode(line), false, false);
            }
        }
    }

    private static string Decode(MemoryStream ms)
    {
        var span = ms.GetBuffer().AsSpan(0, (int)ms.Length);
        if (span.Length > 0 && span[^1] == (byte)'\r')
        {
            span = span[..^1];
        }

        return Encoding.UTF8.GetString(span);
    }
}
