using Shared.Serialization;
using System.Text.Json;

namespace Shared.Contracts.NamedPipe;

/// <summary>
/// Factory for constructing strongly typed <see cref="PipeMessage"/> frames
/// (request/response/push) used between the service and UI over named pipes.
/// </summary>
public static class PipeProtocol
{
    public static PipeMessage Request(string command) => new()
    {
        Id = Guid.NewGuid().ToString("N"),
        Type = PipeMessageType.Request,
        Payload = command,
    };

    public static PipeMessage Response(string requestId, string jsonPayload) => new()
    {
        Id = requestId,
        Type = PipeMessageType.Response,
        Payload = jsonPayload,
    };

    public static PipeMessage Push(string jsonPayload) => new()
    {
        Type = PipeMessageType.Push,
        Payload = jsonPayload,
    };
}