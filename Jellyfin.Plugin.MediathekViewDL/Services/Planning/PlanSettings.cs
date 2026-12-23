using System;
using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Configuration.SubscriptionSettings;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Planning;

/// <summary>
/// The settings that decide how a video is saved.
/// </summary>
/// <param name="SeriesName">The name of the series.</param>
/// <param name="Series">The settings for episodes and extras.</param>
/// <param name="Metadata">The settings for titles and NFO files.</param>
/// <param name="Download">The settings for files and folders.</param>
public sealed record PlanSettings(string SeriesName, SeriesSettings Series, MetadataSettings Metadata, DownloadSettings Download)
{
    /// <summary>
    /// Gets the settings of a subscription.
    /// </summary>
    /// <param name="subscription">The subscription.</param>
    /// <returns>The settings.</returns>
    public static PlanSettings Of(Subscription subscription)
    {
        ArgumentNullException.ThrowIfNull(subscription);

        return new PlanSettings(subscription.Name, subscription.Series, subscription.Metadata, subscription.Download);
    }

    /// <summary>
    /// Gets the defaults, for a download without a subscription.
    /// </summary>
    /// <param name="seriesName">The name of the series.</param>
    /// <returns>The settings.</returns>
    public static PlanSettings Default(string seriesName) => new(seriesName, new SeriesSettings(), new MetadataSettings(), new DownloadSettings());
}
