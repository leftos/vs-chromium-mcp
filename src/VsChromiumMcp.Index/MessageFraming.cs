using System.Globalization;
using System.Text;

namespace VsChromiumMcp.Index;

/// <summary>Reads and writes messages framed by a Content-Length header, as the Language Server Protocol does.</summary>
internal static class MessageFraming {
    private const string ContentLength = "Content-Length";

    /// <summary>Returns the header and the content as one block.</summary>
    public static byte[] Frame(ReadOnlySpan<byte> content) {
        var header = Encoding.ASCII.GetBytes(string.Create(CultureInfo.InvariantCulture, $"{ContentLength}: {content.Length}\r\n\r\n"));
        return [.. header, .. content];
    }

    /// <summary>Reads the content of the next message, or null when the stream ends between two messages.</summary>
    /// <exception cref="InvalidDataException">The headers are invalid.</exception>
    /// <exception cref="EndOfStreamException">The stream ended inside a message.</exception>
    public static async Task<byte[]?> ReadAsync(Stream stream) {
        var length = -1;
        var isFirstLine = true;
        while (await ReadLineAsync(stream) is { } line) {
            if (line.Length == 0) {
                return await ReadContentAsync(stream, length);
            }
            isFirstLine = false;
            length = ParseContentLength(line) ?? length;
        }
        return isFirstLine ? null : throw new EndOfStreamException("the stream ended inside the headers of a message");
    }

    private static async Task<byte[]> ReadContentAsync(Stream stream, int length) {
        if (length < 0) {
            throw new InvalidDataException($"a message has no valid {ContentLength} header");
        }
        var content = new byte[length];
        await stream.ReadExactlyAsync(content);
        return content;
    }

    private static int? ParseContentLength(string line) {
        var separator = line.IndexOf(':');
        if (separator < 0 || !line.AsSpan(0, separator).Trim().Equals(ContentLength, StringComparison.OrdinalIgnoreCase)) {
            return null;
        }
        var value = line.AsSpan(separator + 1).Trim();
        return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var length)
            ? length
            : throw new InvalidDataException($"invalid header \"{line}\"");
    }

    private static async Task<string?> ReadLineAsync(Stream stream) {
        var line = new StringBuilder();
        var buffer = new byte[1];
        while (await stream.ReadAsync(buffer) > 0) {
            var character = (char)buffer[0];
            if (character == '\n') {
                return line.ToString();
            }
            if (character != '\r') {
                line.Append(character);
            }
        }
        return line.Length == 0 ? null : throw new EndOfStreamException("the stream ended inside a header");
    }
}
