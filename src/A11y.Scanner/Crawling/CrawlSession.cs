using A11y.Core.Crawling;
using A11y.Core.Models;

namespace A11y.Scanner.Crawling;

/// <summary>
/// The state of one crawling scan: which sites it may visit, what each site's robots.txt says, and the frontier that decides which links
/// become pages. The browser part of the scan asks it what to scan next and tells it what each page linked to.
/// </summary>
internal sealed class CrawlSession
{
    private static readonly TimeSpan LongestPause = TimeSpan.FromSeconds(10);

    private readonly Dictionary<string, RobotsTxt> _robots = new(StringComparer.Ordinal);
    private readonly string _userAgent;
    private readonly string _agentToken;

    private CrawlSession(CrawlSpec spec, string userAgent, string agentToken)
    {
        Spec = spec;
        _userAgent = userAgent;
        _agentToken = agentToken;
        Frontier = new CrawlFrontier(spec, Array.Empty<string>(), origin => _robots.GetValueOrDefault(origin, RobotsTxt.DisallowAll));
    }

    public CrawlSpec Spec { get; }

    public CrawlFrontier Frontier { get; }

    public static async Task<CrawlSession> StartAsync(
        ScanConfig config, string? userAgent, Func<string, string?>? envLookup, CancellationToken cancellationToken)
    {
        var suffix = config.Browser.UserAgentSuffix.Trim();
        var token = (suffix.Split('/', ' ')[0] is { Length: > 0 } product ? product : "a11ypoc").ToLowerInvariant();
        var session = new CrawlSession(config.Crawl!, userAgent ?? "A11yPoc", token);

        var seeds = new List<Uri>();
        foreach (var page in config.Pages)
        {
            try
            {
                if (CrawlUrl.Parse(EnvExpander.Expand(page.Url, envLookup)) is { } uri)
                {
                    seeds.Add(uri);
                }
            }
            catch (InvalidOperationException)
            {
                // A page whose address cannot be built fails on its own when it is scanned.
            }
        }

        foreach (var origin in seeds.Select(CrawlUrl.Origin).Distinct(StringComparer.Ordinal))
        {
            session.Frontier.AllowOrigin(origin);
            await session.EnsureRobotsAsync(origin, cancellationToken);
        }

        foreach (var uri in seeds)
        {
            session.Frontier.AddSeed(uri);
        }

        return session;
    }

    /// <summary>The pause to leave between two pages of this site: the site's own request, when it asks for more than the service's default.</summary>
    public TimeSpan PauseFor(string url, TimeSpan serviceDefault)
    {
        var uri = CrawlUrl.Parse(url);
        var asked = uri is not null && _robots.TryGetValue(CrawlUrl.Origin(uri), out var robots) ? robots.CrawlDelay : null;
        if (asked is null)
        {
            return serviceDefault;
        }

        var pause = asked.Value > LongestPause ? LongestPause : asked.Value;
        return pause > serviceDefault ? pause : serviceDefault;
    }

    /// <summary>Called after a page was scanned: the address it ended on and every link it had.</summary>
    public async Task PageScannedAsync(CrawlItem item, string? finalUrl, IReadOnlyList<string> links, CancellationToken cancellationToken)
    {
        var final = CrawlUrl.Parse(finalUrl);
        if (final is null)
        {
            return;
        }

        Frontier.MarkSeen(final);
        if (item.Depth == 0)
        {
            Frontier.AllowFolderOf(final);
        }

        var finalOrigin = CrawlUrl.Origin(final);
        if (!Frontier.IsAllowedOrigin(finalOrigin))
        {
            // A listed page that redirects to another host (example.com to www.example.com) is the client's site.
            // A page found by following links that leaves the site is not followed any further.
            if (item.Depth != 0)
            {
                return;
            }

            Frontier.AllowOrigin(finalOrigin);
            await EnsureRobotsAsync(finalOrigin, cancellationToken);
        }

        Frontier.Offer(links, item.Depth, item.Page.Name);
    }

    private async Task EnsureRobotsAsync(string origin, CancellationToken cancellationToken)
    {
        if (_robots.ContainsKey(origin))
        {
            return;
        }

        var host = origin.StartsWith("file:", StringComparison.Ordinal) ? "" : new Uri(origin).Host;
        _robots[origin] = await RobotsFetcher.FetchAsync(
            origin,
            _userAgent,
            _agentToken,
            target => Frontier.IsAllowedOrigin(CrawlUrl.Origin(target)) || target.Host.Equals(host, StringComparison.OrdinalIgnoreCase),
            cancellationToken);
    }
}
