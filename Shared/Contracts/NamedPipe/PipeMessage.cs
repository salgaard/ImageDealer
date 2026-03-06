namespace Shared.Contracts.NamedPipe;

/// <summary>
/// Single frame in the named pipe protocol, carrying a type, optional
/// correlation id and JSON payload string.
/// </summary>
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