using System;
using System.Collections.Generic;
using System.Text;

namespace Shared
{
    public abstract record PipeMessage;

    public record CommandMessage(string Command) : PipeMessage;
    public record ResponseMessage(string Payload) : PipeMessage;
    public record PushMessage(string Payload) : PipeMessage;

    public static class PipeProtocol
    {
        public static string Serialize(PipeMessage msg) =>
            msg switch
            {
                PushMessage p => $"PUSH:{p.Payload}",
                ResponseMessage r => r.Payload,
                CommandMessage c => c.Command,
                _ => throw new InvalidOperationException()
            };

        public static PipeMessage Deserialize(string raw) =>
            raw.StartsWith("PUSH:", StringComparison.Ordinal)
                ? new PushMessage(raw[5..])
                : new ResponseMessage(raw);
    }
}
