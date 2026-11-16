using A11y.Core.Analysis;
using A11y.Core.Models;

namespace A11y.Tests;

internal static class TestData
{
    public static RawRule Rule(string id, string? impact, int nodes, params string[] tags) => new(
        id,
        impact,
        $"Help for {id}",
        $"Description of {id}",
        $"https://example.test/rules/{id}",
        tags,
        Enumerable.Range(1, nodes).Select(n => new RawNode($"#{id}-{n}", $"<div id=\"{id}-{n}\"></div>", "Fix any of the following:\n  Something is wrong")).ToList());

    public static PageScan Page(string name, string url, IReadOnlyList<RawRule> violations, IReadOnlyList<RawRule>? incomplete = null, string? error = null) =>
        new(name, url, error, "4.10.2", violations, incomplete ?? Array.Empty<RawRule>());

    /// <summary>Two pages that share one rule, plus a rule that needs a person.</summary>
    public static ScanResult SampleScan() => ScanAggregator.Build(
        "Sample site",
        new DateTimeOffset(2026, 11, 16, 9, 30, 0, TimeSpan.FromHours(-5)),
        new[] { "wcag2a", "wcag2aa" },
        new[]
        {
            Page("Home", "https://example.test/", new[]
            {
                Rule("image-alt", "critical", 2, "cat.text-alternatives", "wcag2a", "wcag111"),
                Rule("color-contrast", "serious", 3, "cat.color", "wcag2aa", "wcag143"),
            }, new[] { Rule("color-contrast-enhanced", "serious", 1, "wcag2aaa", "wcag146") }),
            Page("Cart", "https://example.test/cart", new[]
            {
                Rule("image-alt", "critical", 1, "cat.text-alternatives", "wcag2a", "wcag111"),
                Rule("region", "moderate", 1, "cat.keyboard", "best-practice"),
            }),
        });
}
