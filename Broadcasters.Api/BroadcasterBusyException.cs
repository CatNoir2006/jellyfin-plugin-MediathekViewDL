using System;

namespace Broadcasters.Api;

/// <summary>
/// A broadcaster was asked too often. That says nothing about the programme, and the next question would get the same answer.
/// </summary>
public sealed class BroadcasterBusyException : Exception
{
    // What arte asks for itself.
    private static readonly TimeSpan _defaultRetryAfter = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Initializes a new instance of the <see cref="BroadcasterBusyException"/> class.
    /// </summary>
    /// <param name="retryAfter">How long the broadcaster wants to be left alone, null if it does not say so.</param>
    public BroadcasterBusyException(TimeSpan? retryAfter)
        : base("The broadcaster was asked too often.") => RetryAfter = retryAfter > TimeSpan.Zero ? retryAfter.Value : _defaultRetryAfter;

    /// <summary>
    /// Gets how long the broadcaster wants to be left alone.
    /// </summary>
    public TimeSpan RetryAfter { get; }
}
