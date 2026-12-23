using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Jellyfin.Plugin.MediathekViewDL.Services.Planning;

namespace Jellyfin.Plugin.MediathekViewDL.Tests;

internal static class PlanningTestHelper
{
    /// <summary>
    /// Plans a video for a subscription and builds its paths.
    /// </summary>
    public static DownloadPaths GenerateDownloadPaths(this IFileNameBuilderService service, VideoInfo videoInfo, Subscription subscription, DownloadContext context) =>
        service.GenerateDownloadPaths(DownloadPlanner.CreatePlan(videoInfo, PlanSettings.Of(subscription)), context);
}
