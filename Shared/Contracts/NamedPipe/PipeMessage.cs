namespace Shared.Contracts.NamedPipe;

public sealed record PipeMessage
{
    public string? Id { get; init; }

    public PipeMessageType Type { get; init; }

    public string Payload { get; init; } = string.Empty;
}

public enum PipeMessageType
{
    Request,
    Response,
    Push
}