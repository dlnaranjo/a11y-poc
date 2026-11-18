using System.Text.RegularExpressions;
using A11y.Core.Models;

namespace A11y.Core.Crawling;

/// <summary>A page the crawler found and still has to scan.</summary>
public sealed record CrawlItem(PageSpec Page, int Depth, string? FoundOn);

/// <summary>
/// Decides which of the links found on a page become pages of the scan. It holds no browser and no network, so every rule can be tested alone.
/// A link is followed only when it stays on the sites the client asked for, is a page and not a download, is not an action (sign out, delete),
/// is allowed by robots.txt, is not too far from a listed page, is not one more page of a kind that is already covered, and fits the limit.
/// </summary>
public sealed class CrawlFrontier
{
    private static readonly HashSet<string> NotPages = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pdf", ".zip", ".gz", ".tar", ".rar", ".7z", ".exe", ".msi", ".dmg", ".apk", ".iso",
        ".png", ".jpg", ".jpeg", ".gif", ".webp", ".svg", ".ico", ".bmp", ".avif",
        ".mp3", ".mp4", ".wav", ".avi", ".mov", ".webm", ".mkv",
        ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".csv", ".odt", ".ods", ".rtf",
        ".css", ".js", ".json", ".xml", ".rss", ".atom", ".woff", ".woff2", ".ttf", ".map",
    };

    // A link that does something when it is opened (some sites sign you out or delete with a plain link) must never be followed.
    private static readonly Regex Actions = new(
        @"(^|[/_.-])(log-?out|sign-?out|logoff|delete|remove|unsubscribe|deactivate)([/_.\-?]|$)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private readonly CrawlSpec _spec;
    private readonly Func<string, RobotsTxt> _robots;
    private readonly HashSet<string> _origins = new(StringComparer.Ordinal);
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _byTemplate = new(StringComparer.Ordinal);
    private readonly Queue<CrawlItem> _queue = new();
    private readonly HashSet<(string Origin, string Folder)> _folders = new();
    private string? _firstOrigin;
    private int _scheduled;

    /// <param name="spec">The limits.</param>
    /// <param name="seedOrigins">The sites of the pages the client listed. Only these sites are crawled.</param>
    /// <param name="robots">What each site's robots.txt says. It is asked for the origin of a link only after the origin was allowed.</param>
    public CrawlFrontier(CrawlSpec spec, IEnumerable<string> seedOrigins, Func<string, RobotsTxt> robots)
    {
        _spec = spec;
        _robots = robots;
        foreach (var origin in seedOrigins)
        {
            _origins.Add(origin);
            _firstOrigin ??= origin;
        }
    }

    public int Scheduled => _scheduled;

    /// <summary>Why links were not followed, with how many. Useful to explain why a scan has fewer pages than the site has.</summary>
    public Dictionary<string, int> Skipped { get; } = new(StringComparer.Ordinal);

    /// <summary>A site that a listed page redirected to (example.com to www.example.com) is the same site for the client.</summary>
    public void AllowOrigin(string origin)
    {
        _origins.Add(origin);
        _firstOrigin ??= origin;
    }

    public bool IsAllowedOrigin(string origin) => _origins.Contains(origin);

    /// <summary>True while found pages are waiting to be scanned.</summary>
    public bool HasPending => _queue.Count > 0;

    /// <summary>Registers a page the client listed. It is always scanned, but its kind counts, so a crawl does not add more of the same.</summary>
    public void AddSeed(Uri uri)
    {
        AllowFolderOf(uri);
        _seen.Add(CrawlUrl.Normalize(uri));
        var key = CrawlUrl.TemplateKey(uri);
        _byTemplate[key] = _byTemplate.GetValueOrDefault(key) + 1;
        _scheduled++;
    }

    /// <summary>Marks an address as already scanned (the address a redirect ended on), so it is not scanned a second time.</summary>
    public void MarkSeen(Uri uri) => _seen.Add(CrawlUrl.Normalize(uri));

    /// <summary>
    /// Remembers the folder of a listed page: /docs/guide/start.html is in /docs/guide/. It matters only when the crawl is asked to stay in the
    /// folder. The address a listed page redirected to counts too.
    /// </summary>
    public void AllowFolderOf(Uri uri)
    {
        var path = uri.AbsolutePath;
        _folders.Add((CrawlUrl.Origin(uri), path[..(path.LastIndexOf('/') + 1)]));
    }

    /// <summary>Looks at the links of a scanned page and queues the ones that qualify. Returns how many were queued.</summary>
    public int Offer(IEnumerable<string> links, int parentDepth, string foundOn)
    {
        var added = 0;
        foreach (var link in links)
        {
            var uri = CrawlUrl.Parse(link);
            if (uri is null)
            {
                Skip("not a web page address");
                continue;
            }

            var origin = CrawlUrl.Origin(uri);
            if (!_origins.Contains(origin))
            {
                Skip("another site");
                continue;
            }

            if (IsNotAPage(uri))
            {
                Skip("a file, not a page");
                continue;
            }

            if (Actions.IsMatch(uri.AbsolutePath))
            {
                Skip("an action (sign out, delete)");
                continue;
            }

            if (_spec.ExcludePaths.Any(prefix => uri.AbsolutePath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
            {
                Skip("excluded by the client");
                continue;
            }

            if (_spec.StayInFolder && !_folders.Any(folder => folder.Origin == origin && uri.AbsolutePath.StartsWith(folder.Folder, StringComparison.OrdinalIgnoreCase)))
            {
                Skip("outside the folder of the listed pages");
                continue;
            }

            var normalized = CrawlUrl.Normalize(uri);
            if (_seen.Contains(normalized))
            {
                continue;
            }

            if (parentDepth + 1 > _spec.MaxDepth)
            {
                Skip("too many clicks from a listed page");
                continue;
            }

            if (!_robots(origin).IsAllowed(uri.PathAndQuery))
            {
                Skip("robots.txt asks crawlers not to visit it");
                continue;
            }

            var key = CrawlUrl.TemplateKey(uri);
            if (_byTemplate.GetValueOrDefault(key) >= _spec.MaxPagesPerTemplate)
            {
                Skip("another page of a kind already scanned");
                continue;
            }

            if (_scheduled >= _spec.MaxPages)
            {
                Skip("page limit reached");
                continue;
            }

            _seen.Add(normalized);
            _byTemplate[key] = _byTemplate.GetValueOrDefault(key) + 1;
            _scheduled++;
            _queue.Enqueue(new CrawlItem(
                new PageSpec { Name = CrawlUrl.DisplayName(uri, origin != _firstOrigin), Url = uri.AbsoluteUri },
                parentDepth + 1,
                foundOn));
            added++;
        }

        return added;
    }

    public bool TryDequeue(out CrawlItem item) => _queue.TryDequeue(out item!);

    private static bool IsNotAPage(Uri uri)
    {
        var path = uri.AbsolutePath;
        var dot = path.LastIndexOf('.');
        return dot > path.LastIndexOf('/') && NotPages.Contains(path[dot..]);
    }

    private void Skip(string reason) => Skipped[reason] = Skipped.GetValueOrDefault(reason) + 1;
}
