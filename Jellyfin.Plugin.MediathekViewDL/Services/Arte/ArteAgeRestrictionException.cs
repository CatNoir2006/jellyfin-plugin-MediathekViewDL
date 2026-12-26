using System;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Arte;

/// <summary>
/// arte only shows the programme at night, from 22 to 6 o'clock. By day it names no versions of it.
/// </summary>
public sealed class ArteAgeRestrictionException : Exception
{
    /// <summary>
    /// Initializes a new instance of the <see cref="ArteAgeRestrictionException"/> class.
    /// </summary>
    public ArteAgeRestrictionException()
        : base("arte only shows the programme from 22 to 6 o'clock.")
    {
    }
}
