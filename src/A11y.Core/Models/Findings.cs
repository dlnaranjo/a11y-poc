namespace A11y.Core.Models;

/// <summary>How much an issue hurts people, using the four levels of axe-core.</summary>
public enum Impact
{
    Minor = 0,
    Moderate = 1,
    Serious = 2,
    Critical = 3,
}

/// <summary>One element on one page that failed a rule.</summary>
public sealed record Instance(string PageName, string PageUrl, string Selector, string Html, string FailureSummary);

/// <summary>One rule that failed on one or more pages, with every place where it failed.</summary>
public sealed record Finding(
    string RuleId,
    Impact Impact,
    string Help,
    string Description,
    string HelpUrl,
    IReadOnlyList<string> WcagCriteria,
    string? WcagLevel,
    bool BestPracticeOnly,
    IReadOnlyList<Instance> Instances)
{
    public int InstanceCount => Instances.Count;

    public int PageCount => Instances.Select(i => i.PageUrl).Distinct(StringComparer.Ordinal).Count();
}

/// <summary>A rule that the automatic engine could not decide: a person has to look at it.</summary>
public sealed record ReviewItem(string RuleId, string Help, string HelpUrl, int InstanceCount, IReadOnlyList<string> Pages);

/// <summary>What happened when one page was scanned.</summary>
public sealed record PageResult(
    string Name,
    string Url,
    bool Succeeded,
    string? Error,
    int ViolationRules,
    int ViolationInstances,
    int NeedsReviewRules,
    int Depth = 0,
    string? FoundOn = null);

/// <summary>The whole outcome of a scan, ready to be written to disk, estimated and turned into a report.</summary>
public sealed record ScanResult(
    string Name,
    DateTimeOffset StartedAt,
    IReadOnlyList<string> Tags,
    string? EngineVersion,
    IReadOnlyList<PageResult> Pages,
    IReadOnlyList<Finding> Findings,
    IReadOnlyList<ReviewItem> NeedsReview,
    A11y.Core.Analysis.WcagTarget? Target = null);

// ---- What the scanner hands to the core, free of any browser or axe type, so the core can be tested without a browser ----

/// <summary>One failing node as reported by the engine.</summary>
public sealed record RawNode(string Selector, string Html, string FailureSummary);

/// <summary>One rule result (violation or incomplete) as reported by the engine.</summary>
public sealed record RawRule(
    string RuleId,
    string? Impact,
    string Help,
    string Description,
    string HelpUrl,
    IReadOnlyList<string> Tags,
    IReadOnlyList<RawNode> Nodes);

/// <summary>
/// The raw outcome for one page. Depth is how many links the page is from a listed page (zero for a listed page) and FoundOn is the name
/// of the page whose link led to it; both are only set when the scan followed links.
/// </summary>
public sealed record PageScan(
    string Name,
    string Url,
    string? Error,
    string? EngineVersion,
    IReadOnlyList<RawRule> Violations,
    IReadOnlyList<RawRule> Incomplete,
    int Depth = 0,
    string? FoundOn = null);
