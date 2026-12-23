using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using Jellyfin.Plugin.MediathekViewDL.Services.Media;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Metadata;

/// <summary>
/// Default implementation of <see cref="INfoService"/>.
/// </summary>
public class NfoService : INfoService
{
    private readonly ILogger<NfoService> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="NfoService"/> class.
    /// </summary>
    /// <param name="logger">The logger.</param>
    public NfoService(ILogger<NfoService> logger)
    {
        _logger = logger;
    }

    /// <inheritdoc />
    public bool CreateNfo(NfoDTO item)
    {
        try
        {
            _logger.LogInformation("Creating NFO file at {Path}", item.FilePath);

            string rootElementName = item.IsEpisode ? "episodedetails" : "movie";
            var root = new XElement(rootElementName);

            // Title
            if (!string.IsNullOrWhiteSpace(item.Title))
            {
                root.Add(new XElement("title", item.Title));
            }

            // Show Title (Topic)
            if (!string.IsNullOrWhiteSpace(item.Show))
            {
                root.Add(new XElement("showtitle", item.Show));
            }

            // Plot / Description
            if (!string.IsNullOrWhiteSpace(item.Description))
            {
                root.Add(new XElement("plot", item.Description));
            }

            // Season
            if (item is { Season: not null, IsEpisode: true })
            {
                root.Add(new XElement("season", item.Season.Value));
            }

            // Episode
            if (item is { Episode: not null, IsEpisode: true })
            {
                root.Add(new XElement("episode", item.Episode.Value));
            }

            // Date Added
            try
            {
                if (item.AirDate.HasValue)
                {
                    // Format: yyyy-MM-dd HH:mm:ss
                    var dateAdded = item.AirDate.Value.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
                    root.Add(new XElement("dateadded", dateAdded));
                }
            }
            catch
            {
                // ignored
            }

            // Broadcast date: Jellyfin shows it as the episode's air date and sorts by it. The
            // timestamp is UTC; the date is taken in German time, so a programme shortly after
            // midnight does not get the previous day.
            if (item is { AirDate: not null, IsEpisode: true })
            {
                var airTime = BroadcastTime.ToGermanTime(new DateTimeOffset(DateTime.SpecifyKind(item.AirDate.Value, DateTimeKind.Utc)));
                root.Add(new XElement("aired", airTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
            }

            // Studio / Channel
            if (!string.IsNullOrWhiteSpace(item.Studio))
            {
                // We skip studio as it would prevent Jellyfin from setting this based on TMDB data
                // root.Add(new XElement("studio", item.Studio));
            }

            // Unique ID
            if (!string.IsNullOrWhiteSpace(item.Id) && !string.IsNullOrWhiteSpace(item.IdSource))
            {
                // default to default provider
                root.Add(new XElement("uniqueid", new XAttribute("type", item.IdSource), item.Id));
            }

            // Some descriptions contain control characters, which XML does not allow.
            foreach (var element in root.Elements())
            {
                element.Value = RemoveInvalidCharacters(element.Value);
            }

            Save(new XDocument(new XDeclaration("1.0", "UTF-8", "yes"), root), item.FilePath);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error creating NFO file for {Title}", item.Title);
            return false;
        }
    }

    private static string RemoveInvalidCharacters(string text) =>
        string.Concat(text.EnumerateRunes().Where(rune => !rune.IsBmp || XmlConvert.IsXmlChar((char)rune.Value)));

    /// <summary>
    /// Writes to a temporary file first: if the disk is full, half a file would be left, and an existing NFO file is
    /// never replaced.
    /// </summary>
    private static void Save(XDocument document, string path)
    {
        // Named like the other temporary files, so the cleanup task finds leftovers.
        var temporaryPath = Path.Combine(Path.GetDirectoryName(path) ?? string.Empty, $"{Guid.NewGuid()}.nfo.mvdl-tmp");
        try
        {
            using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                document.Save(stream);
            }

            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }
}
