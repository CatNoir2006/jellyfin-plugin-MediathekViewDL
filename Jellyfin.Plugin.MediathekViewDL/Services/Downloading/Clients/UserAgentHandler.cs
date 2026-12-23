using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Configuration.Groups;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;

/// <summary>
/// Sends the configured User-Agent with every request of an HTTP client.
/// </summary>
public class UserAgentHandler : DelegatingHandler
{
    private const string HeaderName = "User-Agent";

    private readonly IConfigurationProvider _configurationProvider;

    /// <summary>
    /// Initializes a new instance of the <see cref="UserAgentHandler"/> class.
    /// </summary>
    /// <param name="configurationProvider">The configuration provider.</param>
    public UserAgentHandler(IConfigurationProvider configurationProvider)
    {
        _configurationProvider = configurationProvider;
    }

    /// <summary>
    /// Gets the User-Agent for requests to the broadcasters.
    /// </summary>
    /// <param name="configurationProvider">The configuration provider.</param>
    /// <returns>The configured value, or the default if there is none.</returns>
    internal static string GetUserAgent(IConfigurationProvider configurationProvider)
    {
        var userAgent = configurationProvider.ConfigurationOrNull?.Network.UserAgent;
        return string.IsNullOrWhiteSpace(userAgent) ? NetworkOptions.DefaultUserAgent : userAgent.Trim();
    }

    /// <inheritdoc />
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        request.Headers.Remove(HeaderName);
        request.Headers.TryAddWithoutValidation(HeaderName, GetUserAgent(_configurationProvider));
        return base.SendAsync(request, cancellationToken);
    }
}
