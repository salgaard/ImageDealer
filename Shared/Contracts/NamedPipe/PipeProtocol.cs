using System;

namespace Shared.Contracts.NamedPipe
{
    public static class PipeProtocol
    {
        private const string PushPrefix = "PUSH:";

        public static string Push(string payload) => PushPrefix + payload;

        public static (string Payload, bool IsPush) Parse(string raw) =>
            raw.StartsWith(PushPrefix, StringComparison.Ordinal)
                ? (raw[PushPrefix.Length..], true)
                : (raw, false);
    }
}