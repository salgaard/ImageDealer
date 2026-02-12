using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Shared.Contracts.NamedPipe
{
    public class StreamString
    {
        private readonly Stream _stream;
        private readonly Encoding _encoding = Encoding.Unicode;

        public StreamString(Stream stream)
        {
            _stream = stream ?? throw new ArgumentNullException(nameof(stream));
        }

        public async Task<string?> ReadStringAsync(CancellationToken cancellationToken = default)
        {
            var lengthBytes = new byte[2];
            int bytesRead = await ReadExactlyAsync(lengthBytes, cancellationToken).ConfigureAwait(false);
            if (bytesRead == 0) return null;

            int len = (lengthBytes[0] << 8) + lengthBytes[1];
            if (len == 0) return string.Empty;

            var buffer = new byte[len];
            bytesRead = await ReadExactlyAsync(buffer, cancellationToken).ConfigureAwait(false);

            return _encoding.GetString(buffer, 0, bytesRead);
        }

        public async Task WriteStringAsync(string value, CancellationToken cancellationToken = default)
        {
            var buffer = _encoding.GetBytes(value ?? string.Empty);
            if (buffer.Length > ushort.MaxValue) throw new ArgumentException("String too long", nameof(value));

            byte hi = (byte)(buffer.Length >> 8);
            byte lo = (byte)(buffer.Length & 0xFF);

            await _stream.WriteAsync(new[] { hi, lo }, 0, 2, cancellationToken).ConfigureAwait(false);
            await _stream.WriteAsync(buffer, 0, buffer.Length, cancellationToken).ConfigureAwait(false);
            await _stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }

        private async Task<int> ReadExactlyAsync(byte[] buffer, CancellationToken cancellationToken)
        {
            int offset = 0;
            int remaining = buffer.Length;

            while (remaining > 0)
            {
                int n = await _stream.ReadAsync(buffer, offset, remaining, cancellationToken).ConfigureAwait(false);
                if (n == 0) break;
                offset += n;
                remaining -= n;
            }

            return offset;
        }
    }

}
