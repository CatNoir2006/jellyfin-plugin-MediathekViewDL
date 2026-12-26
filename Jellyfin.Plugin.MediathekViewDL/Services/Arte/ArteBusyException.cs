using System;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Arte;

/// <summary>
/// arte was asked too often. That says nothing about the programme, and the next question would get the same answer.
/// </summary>
public sealed class ArteBusyException : Exception
{
    /// <summary>
    /// Initializes a new instance of the <see cref="ArteBusyException"/> class.
    /// </summary>
    /// <param name="retryAfter">How long arte wants to be left alone.</param>
    public ArteBusyException(TimeSpan retryAfter)
        : base("arte was asked too often.") => RetryAfter = retryAfter;

    /// <summary>
    /// Gets how long arte wants to be left alone.
    /// </summary>
    public TimeSpan RetryAfter { get; }
}
