using System.Net;
using A11y.Core.Crawling;

namespace A11y.Scanner.Crawling;

/// <summary>
/// Reads the robots.txt of a site. It uses a plain HTTP request, not the browser. Following a redirect is limited to the sites the client
/// asked for, so a robots.txt that redirects somewhere else cannot make the service open an address nobody asked for.
/// </summary>
public static class RobotsFetcher
{
    private const int MaxRedirects = 5;
    private const int MaxBytes = 512 * 1024;

    /// <param name="origin">Scheme, host and port of the site.</param>
    /// <param name="userAgent">Sent with the request, so the site can see who is asking.</param>
    /// <param name="agentToken">The product name that robots.txt groups are matched against.</param>
    /// <param name="mayFollow">True for a redirect target that is on one of the sites the client asked for.</param>
    public static async Task<RobotsTxt> FetchAsync(
        string origin, string userAgent, string agentToken, Func<Uri, bool> mayFollow, CancellationToken cancellationToken)
    {
        if (origin.StartsWith("file:", StringComparison.Ordinal))
        {
            return RobotsTxt.AllowAll;
        }

        using var handler = new HttpClientHandler { AllowAutoRedirect = false };
        using var client = new HttpClient(handler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(10) };

        var uri = new Uri(origin + "/robots.txt");
        try
        {
            for (var hop = 0; hop <= MaxRedirects; hop++)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                request.Headers.TryAddWithoutValidation("User-Agent", userAgent);
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

                if (response.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther
                    or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
                {
                    var target = response.Headers.Location is { } location ? (location.IsAbsoluteUri ? location : new Uri(uri, location)) : null;
                    if (target is null || !mayFollow(target))
                    {
                        // A redirect we may not follow is not permission: wait for a robots.txt we can read.
                        return RobotsTxt.DisallowAll;
                    }

                    uri = target;
                    continue;
                }

                if ((int)response.StatusCode is >= 400 and < 500)
                {
                    return RobotsTxt.AllowAll; // The site has no robots.txt.
                }

                if (!response.IsSuccessStatusCode)
                {
                    return RobotsTxt.DisallowAll; // The server is in trouble: do not add to it.
                }

                await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
                var buffer = new byte[MaxBytes];
                var read = 0;
                while (read < buffer.Length)
                {
                    var count = await stream.ReadAsync(buffer.AsMemory(read), cancellationToken);
                    if (count == 0)
                    {
                        break;
                    }

                    read += count;
                }

                return RobotsTxt.Parse(System.Text.Encoding.UTF8.GetString(buffer, 0, read), agentToken);
            }

            return RobotsTxt.DisallowAll;
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return RobotsTxt.DisallowAll;
        }
    }
}
