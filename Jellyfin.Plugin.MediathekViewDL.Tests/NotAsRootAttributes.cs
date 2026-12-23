namespace Jellyfin.Plugin.MediathekViewDL.Tests;

/// <summary>
/// A test that needs a folder without write permission. That does not stop root, so it is skipped there.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class NotAsRootFactAttribute : FactAttribute
{
    internal const string Reason = "Root can write to every folder.";

    public NotAsRootFactAttribute()
    {
        Skip = IsRoot ? Reason : null;
    }

    // An administrator on Windows is no exception: there, the tests lock the file itself.
    internal static bool IsRoot => !OperatingSystem.IsWindows() && Environment.IsPrivilegedProcess;
}

/// <inheritdoc cref="NotAsRootFactAttribute"/>
[AttributeUsage(AttributeTargets.Method)]
public sealed class NotAsRootTheoryAttribute : TheoryAttribute
{
    public NotAsRootTheoryAttribute()
    {
        Skip = NotAsRootFactAttribute.IsRoot ? NotAsRootFactAttribute.Reason : null;
    }
}
