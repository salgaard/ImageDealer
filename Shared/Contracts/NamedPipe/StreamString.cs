using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Shared.Contracts.NamedPipe;

/// <summary>
/// Helper around a bidirectional <see cref="Stream"/> that sends and receives
/// length-prefixed UTF‑8 strings for the named pipe protocol.
/// </summary>
public sealed class StreamString
{
    private static readonly Encoding Encoding = Encoding.UTF8;

    private readonly Stream _stream;

    public StreamString(Stream stream)
    {
        _stream = stream ?? throw new ArgumentNullException(nameof(stream));
    }

    public async Task<string> ReadStringAsync(CancellationToken ct = default)
    {
        var header = new byte[2];
        await _stream.ReadExactlyAsync(header, ct).ConfigureAwait(false);

        int length = BinaryPrimitives.ReadUInt16BigEndian(header);
        if (length == 0) return string.Empty;

        var body = new byte[length];
        await _stream.ReadExactlyAsync(body, ct).ConfigureAwait(false);

        return Encoding.GetString(body);
    }

    public async Task WriteStringAsync(string value, CancellationToken ct = default)
    {
        var body = Encoding.GetBytes(value ?? string.Empty);

        if (body.Length > ushort.MaxValue)
            throw new ArgumentException($"Encoded string exceeds maximum frame size of {ushort.MaxValue} bytes.", nameof(value));

        var frame = new byte[2 + body.Length];
        BinaryPrimitives.WriteUInt16BigEndian(frame, (ushort)body.Length);
        body.CopyTo(frame, 2);

        await _stream.WriteAsync(frame, ct).ConfigureAwait(false);
        await _stream.FlushAsync(ct).ConfigureAwait(false);
    }
}