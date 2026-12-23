using System;
using System.IO;
using System.Xml;
using System.Xml.Serialization;
using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Configuration.SubscriptionSettings;
using Xunit;

namespace Jellyfin.Plugin.MediathekViewDL.Tests
{
    public class PluginConfigurationTests
    {
        [Fact]
        public void Constructor_ShouldInitializeWizardCompletedAsFalse()
        {
            // Arrange / Act
            var config = new PluginConfiguration();

            // Assert
            Assert.False(config.WizardCompleted);
        }

        [Fact]
        public void WizardCompleted_ShouldBeSettableAndReadable()
        {
            // Arrange
            var config = new PluginConfiguration();

            // Act
            config.WizardCompleted = true;

            // Assert
            Assert.True(config.WizardCompleted);
        }

        [Fact]
        public void Constructor_ShouldInitializeEmptySubscriptionsCollection()
        {
            // Arrange / Act
            var config = new PluginConfiguration();

            // Assert
            Assert.NotNull(config.Subscriptions);
            Assert.Empty(config.Subscriptions);
        }

        [Fact]
        public void Constructor_ShouldInitializeSubscriptionDownloadSettingsWithProbingSkippedByDefault()
        {
            // Arrange / Act
            var config = new PluginConfiguration();

            // Assert
            Assert.True(config.SubscriptionDefaults.DownloadSettings.SkipVideoQualityProbing);
        }

        [Theory]
        [InlineData("", null)]
        [InlineData("<SearchArteLanguages>true</SearchArteLanguages>", true)]
        [InlineData("<SearchArteLanguages>false</SearchArteLanguages>", false)]
        public void Deserialize_ShouldNotAskArte_ForSubscriptionsFromBeforeTheSetting(string setting, bool? expected)
        {
            // Arrange
            var xml = $"<PluginConfiguration><Subscriptions><Subscription><Name>Karambolage</Name><Download>{setting}</Download></Subscription></Subscriptions></PluginConfiguration>";
            using var reader = XmlReader.Create(new StringReader(xml));

            // Act
            var config = (PluginConfiguration)new XmlSerializer(typeof(PluginConfiguration)).Deserialize(reader)!;

            // Assert
            var download = Assert.Single(config.Subscriptions).Download;
            Assert.Equal((expected, SubtitleLanguageSelection.GermanAndAudio), (download.SearchArteLanguages, download.SubtitleLanguages));
        }

        [Fact]
        public void Constructor_ShouldSearchDeepEnoughForLongSeriesByDefault()
        {
            // Arrange / Act
            var search = new PluginConfiguration().Search;

            // Assert: the settings page shows the same defaults
            Assert.Equal((500, 10), (search.PageSize, search.MaxPages));
        }

        [Fact]
        public void Deserialize_ShouldIgnoreSettingsThatNoLongerExist()
        {
            // Arrange: Jellyfin stores the configuration as XML, here from before the setting was removed
            var config = new PluginConfiguration();
            config.Subscriptions.Add(new Subscription { Name = "Tatort", Series = new SeriesSettings { EnforceSeriesParsing = true, SaveTrailers = false } });
            var serializer = new XmlSerializer(typeof(PluginConfiguration));
            using var writer = new StringWriter();
            serializer.Serialize(writer, config);
            var xml = writer.ToString().Replace("<SaveTrailers>", "<AllowAbsoluteEpisodeNumbering>true</AllowAbsoluteEpisodeNumbering><SaveTrailers>", StringComparison.Ordinal);
            Assert.Contains("AllowAbsoluteEpisodeNumbering", xml, StringComparison.Ordinal);

            // Act
            using var reader = XmlReader.Create(new StringReader(xml));
            var loaded = (PluginConfiguration)serializer.Deserialize(reader)!;

            // Assert
            var subscription = Assert.Single(loaded.Subscriptions);
            Assert.Equal(("Tatort", true, false), (subscription.Name, subscription.Series.EnforceSeriesParsing, subscription.Series.SaveTrailers));
        }
    }
}