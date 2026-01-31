using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ImageDealer.Services.BackgroundServices
{
    internal class StreamString
    {
        private readonly Stream _stream;
        private readonly Encoding _encoding = Encoding.Unicode;

        public StreamString(Stream stream)
        {
            _stream = stream ?? throw new ArgumentNullException(nameof(stream));
        }

        public async Task<string?> ReadStringAsync(CancellationToken cancellationToken = default)
        {
            int hi = _stream.ReadByte();
            if (hi < 0) return null;
            int lo = _stream.ReadByte();
            if (lo < 0) return null;

            int len = (hi << 8) + lo;
            if (len == 0) return string.Empty;

            var buffer = new byte[len];
            int read = 0;
            while (read < len)
            {
                int n = await _stream.ReadAsync(buffer, read, len - read, cancellationToken).ConfigureAwait(false);
                if (n == 0) break;
                read += n;
            }

            return _encoding.GetString(buffer, 0, read);
        }

        public async Task WriteStringAsync(string value, CancellationToken cancellationToken = default)
        {
            var buffer = _encoding.GetBytes(value ?? string.Empty);
            if (buffer.Length > ushort.MaxValue) throw new ArgumentException("String too long", nameof(value));

            byte hi = (byte)(buffer.Length / 256);
            byte lo = (byte)(buffer.Length & 255);

            await _stream.WriteAsync(new[] { hi, lo }, 0, 2, cancellationToken).ConfigureAwait(false);
            await _stream.WriteAsync(buffer, 0, buffer.Length, cancellationToken).ConfigureAwait(false);
            await _stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
