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

    public BrowserSpec Browser { get; set; } = new();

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

    public int TimeoutMs { get; set; } = 30000;

    /// <summary>Pause after the page and the steps finish, before scanning, for late rendering.</summary>
    public int SettleMs { get; set; } = 1000;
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
