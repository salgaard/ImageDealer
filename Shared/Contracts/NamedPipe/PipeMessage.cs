namespace Shared.Contracts.NamedPipe;

/// <summary>
/// Every message sent over the pipe — in both directions — is wrapped in this envelope.
/// </summary>
public sealed record PipeMessage
{
    /// <summary>
    /// Unique ID set by the client on every Request.
    /// The server echoes the same ID back on the Response so the client can correlate them.
    /// Null for Push messages (server-initiated, no reply expected).
    /// </summary>
    public string? Id { get; init; }

    public PipeMessageType Type { get; init; }

    /// <summary>
    /// For Requests  : the command string (e.g. "status", "start-auto").
    /// For Responses : the JSON result payload.
    /// For Pushes    : the JSON status payload.
    /// </summary>
    public string Payload { get; init; } = string.Empty;
}

public enum PipeMessageType
{
    Request,
    Response,
    Push
}