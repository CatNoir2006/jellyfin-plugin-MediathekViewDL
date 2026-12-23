using System;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Configuration.Groups;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediathekViewDL.Services.Downloading.Clients;

/// <summary>
/// Sends the configured User-Agent with every request of an HTTP client.
/// </summary>
public class UserAgentHandler : DelegatingHandler
{
    private const string HeaderName = "User-Agent";

    private readonly IConfigurationProvider _configurationProvider;
    private readonly ILogger<UserAgentHandler> _logger;
    private string? _reportedUserAgent;

    /// <summary>
    /// Initializes a new instance of the <see cref="UserAgentHandler"/> class.
    /// </summary>
    /// <param name="configurationProvider">The configuration provider.</param>
    /// <param name="logger">The logger.</param>
    public UserAgentHandler(IConfigurationProvider configurationProvider, ILogger<UserAgentHandler> logger)
    {
        _configurationProvider = configurationProvider;
        _logger = logger;
    }

    /// <summary>
    /// Gets the User-Agent for requests to the broadcasters.
    /// </summary>
    /// <param name="configurationProvider">The configuration provider.</param>
    /// <returns>The configured value, or the default if there is none or it cannot be sent.</returns>
    internal static string GetUserAgent(IConfigurationProvider configurationProvider)
    {
        var userAgent = GetConfiguredUserAgent(configurationProvider);
        return CanBeSent(userAgent) ? userAgent : NetworkOptions.DefaultUserAgent;
    }

    /// <inheritdoc />
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        ReportUnusableUserAgent();
        request.Headers.Remove(HeaderName);
        request.Headers.TryAddWithoutValidation(HeaderName, GetUserAgent(_configurationProvider));
        return base.SendAsync(request, cancellationToken);
    }

    private static string GetConfiguredUserAgent(IConfigurationProvider configurationProvider) =>
        configurationProvider.ConfigurationOrNull?.Network.UserAgent?.Trim() ?? string.Empty;

    // A header may only contain printable ASCII characters, every request with others fails. Jellyfin writes the value
    // in quotes on a command line: a quote would end it too early, a backslash at the end would hide the closing quote.
    private static bool CanBeSent(string userAgent) => userAgent.Length > 0 && userAgent.All(c => c is >= ' ' and <= '~' and not ('"' or '\\'));

    // Every download starts with a check of its address, so this is also seen for what ffmpeg sends. Once is enough
    // for the few minutes a handler lives.
    private void ReportUnusableUserAgent()
    {
        var userAgent = GetConfiguredUserAgent(_configurationProvider);
        if (userAgent.Length == 0 || CanBeSent(userAgent) || userAgent == _reportedUserAgent)
        {
            return;
        }

        _reportedUserAgent = userAgent;
        _logger.LogWarning(
            "The configured user agent '{UserAgent}' contains characters that cannot be sent, using '{Default}' instead. Only letters without accents, digits and simple punctuation are allowed.",
            userAgent,
            NetworkOptions.DefaultUserAgent);
    }
}
