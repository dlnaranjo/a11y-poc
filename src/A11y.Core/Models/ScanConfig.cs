using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using A11y.Core.Estimation;

namespace A11y.Core.Models;

/// <summary>What to scan and how. Loaded from a JSON file.</summary>
public sealed class ScanConfig
{
    public string Name { get; set; } = "Accessibility scan";

    public List<PageSpec> Pages { get; set; } = new();

    /// <summary>axe-core tags to run. Add "best-practice" to also get items that are advice, not WCAG.</summary>
    public List<string> Tags { get; set; } = new() { "wcag2a", "wcag2aa", "wcag21a", "wcag21aa", "wcag22aa" };

    /// <summary>
    /// The WCAG version and level the scan was asked for. The tags above are what actually runs; this says what they were chosen for,
    /// so the report can name it. Null when the tags were chosen by hand.
    /// </summary>
    public A11y.Core.Analysis.WcagTarget? Target { get; set; }

    public BrowserSpec Browser { get; set; } = new();

    /// <summary>When set, the scan also follows the links of the pages it scans (same site only) and scans what it finds.</summary>
    public CrawlSpec? Crawl { get; set; }

    /// <summary>Pause between pages, to be polite with the scanned site.</summary>
    public int DelayMs { get; set; } = 500;

    public RateCard RateCard { get; set; } = new();

    /// <summary>How many failing elements per rule are listed in the report (all of them stay in scan.json).</summary>
    public int MaxInstancesPerFinding { get; set; } = 5;

    public static JsonSerializerOptions JsonOptions { get; } = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static ScanConfig Load(string path)
    {
        using var stream = File.OpenRead(path);
        var config = JsonSerializer.Deserialize<ScanConfig>(stream, JsonOptions)
                     ?? throw new InvalidOperationException($"The file {path} is empty.");
        config.Validate();
        return config;
    }

    public void Validate()
    {
        if (Pages.Count == 0)
        {
            throw new InvalidOperationException("The config has no pages to scan.");
        }

        foreach (var page in Pages)
        {
            if (string.IsNullOrWhiteSpace(page.Url))
            {
                throw new InvalidOperationException($"The page '{page.Name}' has no url.");
            }

            foreach (var step in page.Steps)
            {
                step.Validate(page.Name);
            }
        }

        if (Tags.Count == 0)
        {
            throw new InvalidOperationException("The config has no tags to run.");
        }

        Crawl?.Validate(Pages.Count);
    }
}

/// <summary>How far a scan may wander from the pages it was given.</summary>
public sealed class CrawlSpec
{
    /// <summary>Most pages the scan may have in total, counting the pages that were listed.</summary>
    public int MaxPages { get; set; } = 20;

    /// <summary>How many links away from a listed page the scan may go. One is the pages a listed page links to.</summary>
    public int MaxDepth { get; set; } = 2;

    /// <summary>How many pages of the same kind are scanned (for example two product pages out of a thousand). Pages of the same kind share their problems.</summary>
    public int MaxPagesPerTemplate { get; set; } = 2;

    /// <summary>Paths that must not be followed, as beginnings: "/admin" skips /admin and everything under it.</summary>
    public List<string> ExcludePaths { get; set; } = new();

    /// <summary>
    /// When true, only links inside the folder of a listed page are followed: from /docs/guide/start.html, only addresses that begin with
    /// /docs/guide/. Useful to scan one section, or a demo, of a big site instead of wandering through all of it.
    /// </summary>
    public bool StayInFolder { get; set; }

    /// <summary>
    /// Seconds after which no new page is started, so a long crawl ends with the pages it has instead of being cut off and losing them.
    /// Zero means no limit. The service sets it from its own time limit.
    /// </summary>
    public int TimeBudgetSeconds { get; set; }

    public void Validate(int listedPages)
    {
        if (MaxPages < Math.Max(listedPages, 1))
        {
            throw new InvalidOperationException("The crawl needs room for at least the pages that were listed.");
        }

        if (MaxDepth is < 1 or > 5)
        {
            throw new InvalidOperationException("The crawl depth must be between 1 and 5.");
        }

        if (MaxPagesPerTemplate < 1)
        {
            throw new InvalidOperationException("At least one page of each kind must be allowed.");
        }
    }
}

/// <summary>A page, or the start of a flow: open the url, run the steps, then scan.</summary>
public sealed class PageSpec
{
    public string Name { get; set; } = "";

    public string Url { get; set; } = "";

    public List<StepSpec> Steps { get; set; } = new();
}

/// <summary>One thing to do on the page before it is scanned.</summary>
public sealed class StepSpec
{
    private static readonly string[] Actions = { "click", "fill", "press", "waitFor" };

    /// <summary>click, fill, press or waitFor.</summary>
    public string Action { get; set; } = "";

    public string Selector { get; set; } = "";

    /// <summary>Text to type (fill) or key to press (press). May use ${ENV_NAME} so that secrets never live in the file.</summary>
    public string? Value { get; set; }

    public void Validate(string pageName)
    {
        if (!Actions.Contains(Action, StringComparer.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Page '{pageName}': unknown step action '{Action}'. Use click, fill, press or waitFor.");
        }

        if (string.IsNullOrWhiteSpace(Selector))
        {
            throw new InvalidOperationException($"Page '{pageName}': the step '{Action}' needs a selector.");
        }

        var needsValue = Action.Equals("fill", StringComparison.OrdinalIgnoreCase) || Action.Equals("press", StringComparison.OrdinalIgnoreCase);
        if (needsValue && Value is null)
        {
            throw new InvalidOperationException($"Page '{pageName}': the step '{Action}' needs a value.");
        }
    }
}

public sealed class BrowserSpec
{
    /// <summary>Installed browser to use ("msedge", "chrome"). Empty means the Chromium that Playwright downloads.</summary>
    public string Channel { get; set; } = "msedge";

    /// <summary>Full path of the browser, when it is not in a standard place.</summary>
    public string? ExecutablePath { get; set; }

    public bool Headless { get; set; } = true;

    /// <summary>
    /// Windows only. Start the browser on a desktop of its own that nobody is looking at, so its windows are not in Alt+Tab or the taskbar and a
    /// screen reader never has to follow them. On by default: a scanner opens and closes many windows and that can freeze a screen reader. Turn it off
    /// only to watch the browser work. Ignored on other systems and when Windows does not allow the desktop to be created.
    /// </summary>
    public bool HiddenDesktop { get; set; } = true;

    public int TimeoutMs { get; set; } = 30000;

    /// <summary>Pause after the page and the steps finish, before scanning, for late rendering.</summary>
    public int SettleMs { get; set; } = 1000;

    /// <summary>
    /// Added to the browser's own user agent so the scanned site can tell the scanner from a visitor and, if it wants, ask it to stay away
    /// (robots.txt matches the product name before the slash). Put contact details in it when scanning sites that are not yours.
    /// Empty means the browser's user agent is left alone.
    /// </summary>
    public string UserAgentSuffix { get; set; } = "A11yPoc/0.1";

    /// <summary>
    /// Operator only. The folder of a browser profile that keeps cookies and local storage from one scan to the next: a saved session, made by
    /// signing in once by hand (scripts/sign-in.ps1). Empty means every scan starts with a clean temporary profile that is deleted afterwards.
    /// </summary>
    public string? ProfileDir { get; set; }

    /// <summary>
    /// With a saved session: the hosts a page may end on. A page that ends on another host (the Microsoft sign-in page, for example) means the
    /// session is not signed in, and it is reported as such instead of being scanned.
    /// </summary>
    public List<string> AllowedFinalHosts { get; set; } = new();

    /// <summary>Takes the text of the page out of what the scan keeps (snippets and messages of the engine), because a signed-in page can show private data.</summary>
    public bool Redact { get; set; }

    /// <summary>With a saved session: seconds a page may take to end on one of its hosts, because a single page application can pass through the sign-in page and come back on its own.</summary>
    public int LandingSeconds { get; set; } = 45;
}

/// <summary>Replaces ${NAME} with the environment variable NAME. A missing variable is an error, never an empty string.</summary>
public static class EnvExpander
{
    private static readonly Regex Token = new(@"\$\{([A-Za-z_][A-Za-z0-9_]*)\}", RegexOptions.Compiled);

    public static string Expand(string text, Func<string, string?>? lookup = null)
    {
        lookup ??= Environment.GetEnvironmentVariable;
        return Token.Replace(text, match =>
        {
            var name = match.Groups[1].Value;
            return lookup(name) ?? throw new InvalidOperationException($"The environment variable {name} is not set.");
        });
    }
}
