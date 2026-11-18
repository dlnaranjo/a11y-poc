using A11y.Core.Models;

namespace A11y.Core.Analysis;

/// <summary>Turns what each page reported into one result: the same rule on many pages becomes one finding.</summary>
public static class ScanAggregator
{
    public static ScanResult Build(
        string name, DateTimeOffset startedAt, IReadOnlyList<string> tags, IReadOnlyList<PageScan> pages, WcagTarget? target = null)
    {
        var pageResults = new List<PageResult>();
        var byRule = new Dictionary<string, (RawRule Rule, List<Instance> Instances)>(StringComparer.Ordinal);
        var review = new Dictionary<string, (RawRule Rule, int Count, SortedSet<string> Pages)>(StringComparer.Ordinal);

        foreach (var page in pages)
        {
            foreach (var rule in page.Violations)
            {
                if (!byRule.TryGetValue(rule.RuleId, out var entry))
                {
                    entry = (rule, new List<Instance>());
                    byRule[rule.RuleId] = entry;
                }

                entry.Instances.AddRange(rule.Nodes.Select(node =>
                    new Instance(page.Name, page.Url, node.Selector, node.Html, node.FailureSummary)));
            }

            foreach (var rule in page.Incomplete)
            {
                review.TryGetValue(rule.RuleId, out var entry);
                var pageSet = entry.Pages ?? new SortedSet<string>(StringComparer.Ordinal);
                pageSet.Add(page.Name);
                review[rule.RuleId] = (entry.Rule ?? rule, entry.Count + rule.Nodes.Count, pageSet);
            }

            pageResults.Add(new PageResult(
                page.Name,
                page.Url,
                page.Error is null,
                page.Error,
                page.Violations.Count,
                page.Violations.Sum(rule => rule.Nodes.Count),
                page.Incomplete.Count,
                page.Depth,
                page.FoundOn));
        }

        var findings = byRule.Values
            .Select(entry => ToFinding(entry.Rule, entry.Instances))
            .OrderByDescending(finding => finding.Impact)
            .ThenByDescending(finding => finding.InstanceCount)
            .ThenBy(finding => finding.RuleId, StringComparer.Ordinal)
            .ToList();

        var needsReview = review.Values
            .Select(entry => new ReviewItem(entry.Rule.RuleId, entry.Rule.Help, entry.Rule.HelpUrl, entry.Count, entry.Pages.ToList()))
            .OrderByDescending(item => item.InstanceCount)
            .ThenBy(item => item.RuleId, StringComparer.Ordinal)
            .ToList();

        var engineVersion = pages.Select(page => page.EngineVersion).FirstOrDefault(version => !string.IsNullOrEmpty(version));
        return new ScanResult(name, startedAt, tags, engineVersion, pageResults, findings, needsReview, target ?? WcagTarget.FromTags(tags));
    }

    private static Finding ToFinding(RawRule rule, List<Instance> instances) => new(
        rule.RuleId,
        ParseImpact(rule.Impact),
        rule.Help,
        rule.Description,
        rule.HelpUrl,
        Wcag.Criteria(rule.Tags),
        Wcag.Level(rule.Tags),
        Wcag.IsBestPracticeOnly(rule.Tags),
        instances);

    public static Impact ParseImpact(string? impact) => impact?.ToLowerInvariant() switch
    {
        "critical" => Impact.Critical,
        "serious" => Impact.Serious,
        "moderate" => Impact.Moderate,
        _ => Impact.Minor,
    };
}
