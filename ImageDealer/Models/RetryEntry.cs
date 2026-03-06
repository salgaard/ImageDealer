namespace ImageDealer.Models;

/// <summary>
/// Tracks retry attempts and last retry timestamp for time-based cooldown reset.
/// </summary>
public record RetryEntry(int Attempts, DateTime LastRetryUtc);
