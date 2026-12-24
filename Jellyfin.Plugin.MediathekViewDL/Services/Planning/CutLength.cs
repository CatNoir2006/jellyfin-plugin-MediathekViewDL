using System;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Planning;

/// <summary>
/// Compares the lengths of two versions. The sound of one only fits to the picture of the other if they are the same cut.
/// </summary>
internal static class CutLength
{
    // The lengths are rounded.
    private static readonly TimeSpan _tolerance = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Tells whether two versions are equally long.
    /// </summary>
    /// <param name="first">The length of one version.</param>
    /// <param name="second">The length of the other one.</param>
    /// <returns>Null if one of them is unknown.</returns>
    public static bool? IsSame(TimeSpan first, TimeSpan second) =>
        first > TimeSpan.Zero && second > TimeSpan.Zero ? (first - second).Duration() <= _tolerance : null;
}
