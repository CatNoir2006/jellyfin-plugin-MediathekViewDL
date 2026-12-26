using System;

namespace Broadcasters.Api;

/// <summary>
/// The broadcaster only shows the programme at night, from 22 to 6 o'clock. By day it names no versions of it.
/// </summary>
public sealed class AgeRestrictionException : Exception
{
    /// <summary>
    /// Initializes a new instance of the <see cref="AgeRestrictionException"/> class.
    /// </summary>
    public AgeRestrictionException()
        : base("The programme is only shown from 22 to 6 o'clock.")
    {
    }
}
