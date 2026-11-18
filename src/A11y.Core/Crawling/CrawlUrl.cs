using System.Text.RegularExpressions;

namespace A11y.Core.Crawling;

/// <summary>How the crawler tells addresses apart: which ones are the same page, the same site, and the same kind of page.</summary>
public static class CrawlUrl
{
    // A path segment that is only a number, a GUID or a long hex string is an id, so /news/12 and /news/13 are the same kind of page.
    private static readonly Regex IdSegment = new(
        @"^(\d+|[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}|(?=[0-9a-fA-F]*\d)[0-9a-fA-F]{8,})$",
        RegexOptions.Compiled);

    /// <summary>The address as an absolute http, https or file address, or null for anything else (mailto, javascript, a relative text).</summary>
    public static Uri? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || !Uri.TryCreate(text.Trim(), UriKind.Absolute, out var uri))
        {
            return null;
        }

        return uri.Scheme is "http" or "https" or "file" ? uri : null;
    }

    /// <summary>Scheme, host and port (the "site"). Every file address counts as one site, so pages on disk can be crawled in tests.</summary>
    public static string Origin(Uri uri) =>
        uri.Scheme == "file" ? "file://" : uri.GetLeftPart(UriPartial.Authority).ToLowerInvariant();

    /// <summary>The address without its fragment, so that page#top and page are the same page. The query stays: it can change the page.</summary>
    public static string Normalize(Uri uri) => uri.GetLeftPart(UriPartial.Path) + uri.Query;

    /// <summary>
    /// The kind of page an address is: the site, the path with ids replaced by a star, and the names (not the values) of the query.
    /// A site with a thousand products would otherwise fill the scan with the same page.
    /// </summary>
    public static string TemplateKey(Uri uri)
    {
        var segments = uri.AbsolutePath.Split('/').Select(segment => IdSegment.IsMatch(segment) ? "*" : segment.ToLowerInvariant());
        var queryNames = uri.Query.TrimStart('?')
            .Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(pair => pair.Split('=', 2)[0].ToLowerInvariant())
            .Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal);
        return $"{Origin(uri)}{string.Join('/', segments)}?{string.Join(',', queryNames)}";
    }

    /// <summary>A short, readable name for a discovered page: its path and query, with the host when it is not the first site.</summary>
    public static string DisplayName(Uri uri, bool includeHost)
    {
        var path = Uri.UnescapeDataString(uri.AbsolutePath) + Uri.UnescapeDataString(uri.Query);
        var name = includeHost && uri.Scheme != "file" ? uri.Host + path : path;
        if (name.Length > 100)
        {
            name = name[..99] + "…";
        }

        return name.Length == 0 ? "/" : name;
    }
}
