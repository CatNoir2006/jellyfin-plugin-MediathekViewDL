using System;
using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Configuration.SubscriptionSettings;
using Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Models;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Jobs;

/// <summary>
/// What a job depends on besides the plan.
/// </summary>
public sealed record JobSettings
{
    /// <summary>
    /// Gets who wants the download. It decides on the default folders.
    /// </summary>
    public required DownloadContext Context { get; init; }

    /// <summary>
    /// Gets the settings for the quality of the video.
    /// </summary>
    public required BaseDownloadSettings Quality { get; init; }

    /// <summary>
    /// Gets a value indicating whether subtitles are downloaded.
    /// </summary>
    public bool DownloadSubtitles { get; init; }

    /// <summary>
    /// Gets a value indicating whether the subtitles are downloaded in every known format, not only in the best one.
    /// </summary>
    public bool AllSubtitleFormats { get; init; }

    /// <summary>
    /// Gets the folder and names chosen by the user, or null to use the usual ones.
    /// </summary>
    public CustomPaths? Paths { get; init; }

    /// <summary>
    /// Gets the settings of a subscription.
    /// </summary>
    /// <param name="subscription">The subscription.</param>
    /// <param name="downloadSubtitles">Whether subtitles are downloaded.</param>
    /// <returns>The settings.</returns>
    public static JobSettings ForSubscription(Subscription subscription, bool downloadSubtitles)
    {
        ArgumentNullException.ThrowIfNull(subscription);

        return new JobSettings
        {
            Context = DownloadContext.Subscription,
            Quality = subscription.Download,
            DownloadSubtitles = downloadSubtitles,
            AllSubtitleFormats = true,
        };
    }

    /// <summary>
    /// Gets the settings of a download by hand. The quality is the default one of new subscriptions.
    /// </summary>
    /// <param name="configuration">The plugin configuration.</param>
    /// <param name="downloadSubtitles">Whether the subtitle is downloaded.</param>
    /// <param name="paths">The folder and names chosen by the user, or null.</param>
    /// <returns>The settings.</returns>
    public static JobSettings ForManualDownload(PluginConfiguration configuration, bool downloadSubtitles, CustomPaths? paths = null)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        return new JobSettings
        {
            Context = DownloadContext.Manual,
            Quality = configuration.SubscriptionDefaults.DownloadSettings,
            DownloadSubtitles = downloadSubtitles,
            Paths = paths,
        };
    }
}
