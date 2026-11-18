using System.Reflection;
using System.Text.Json;
using A11y.Core.Analysis;
using A11y.Core.Models;

namespace A11y.Core.Guide;

/// <summary>How much of a criterion the automatic engine can decide. The values are the ones used in the guide file.</summary>
public static class Coverage
{
    /// <summary>The engine has rules that decide most of the criterion. A person still looks at what it marks "needs review".</summary>
    public const string Engine = "engine";

    /// <summary>The engine only checks that something exists (an alt attribute, a caption track); whether it is good is for a person.</summary>
    public const string Partial = "partial";

    /// <summary>No rule. A tool that clicks, tabs and resizes the page could check it; today it is by hand.</summary>
    public const string Exploration = "exploration";

    /// <summary>No rule. It needs a person's judgment about meaning or quality.</summary>
    public const string Judgment = "judgment";

    /// <summary>No rule. It needs several pages compared, or a whole process followed.</summary>
    public const string Multipage = "multipage";

    public static readonly IReadOnlyList<string> All = new[] { Engine, Partial, Exploration, Judgment, Multipage };

    public static bool HasAutomaticRule(string coverage) => coverage is Engine or Partial;

    public static string Label(string coverage) => coverage switch
    {
        Engine => "The engine decides most of it",
        Partial => "The engine only checks that something exists",
        Exploration => "No automatic rule: a tool that explores the page could check it",
        Judgment => "No automatic rule: needs a person's judgment",
        Multipage => "No automatic rule: needs several pages or a whole process",
        _ => coverage,
    };
}

/// <summary>One WCAG success criterion with the way to test it by hand.</summary>
public sealed class GuideCriterion
{
    public string Id { get; set; } = "";

    public string Name { get; set; } = "";

    /// <summary>A, AA or AAA.</summary>
    public string Level { get; set; } = "";

    /// <summary>The WCAG version that introduced the criterion.</summary>
    public string Since { get; set; } = "2.0";

    /// <summary>The first version in which the criterion no longer exists (4.1.1 Parsing left in 2.2), or null.</summary>
    public string? RemovedIn { get; set; }

    public string Coverage { get; set; } = "";

    /// <summary>page (one page at a time), flow (a process with several steps) or site (several pages compared).</summary>
    public string Scope { get; set; } = "page";

    public string Intent { get; set; } = "";

    public List<string> HowToTest { get; set; } = new();

    public List<string> Tools { get; set; } = new();

    public string PassWhen { get; set; } = "";

    public string FailWhen { get; set; } = "";

    public string Principle => Id.Length == 0 ? "" : Id[0] switch
    {
        '1' => "Perceivable",
        '2' => "Operable",
        '3' => "Understandable",
        '4' => "Robust",
        _ => "",
    };

    public string Guideline => WcagGuide.GuidelineName(Id);

    public bool HasAutomaticRule => A11y.Core.Guide.Coverage.HasAutomaticRule(Coverage);
}

/// <summary>What the guide says for a target: how many criteria are in scope and how many of them the engine can touch.</summary>
public sealed record GuideSummary(
    WcagTarget Target,
    int OfficialCriteria,
    int InGuide,
    int NotInGuide,
    int WithAutomaticRule,
    int ByHandOnly,
    IReadOnlyDictionary<string, int> ByCoverage,
    IReadOnlyList<GuideCriterion> Criteria);

/// <summary>The manual test guide: loaded once from the file that travels inside the assembly.</summary>
public static class WcagGuide
{
    /// <summary>What to write down for every failure, so that another person can find it, see it and fix it.</summary>
    public const string Evidence = "The page and its state, the steps you took, what you saw or heard (what the screen reader announced), and what was expected.";

    // The official number of success criteria per version and level: 2.0 has 61, 2.1 has 78, 2.2 has 86 (4.1.1 Parsing was removed in 2.2).
    private static readonly Dictionary<string, int[]> OfficialCounts = new(StringComparer.Ordinal)
    {
        ["2.0"] = new[] { 25, 13, 23 },
        ["2.1"] = new[] { 30, 20, 28 },
        ["2.2"] = new[] { 31, 24, 31 },
    };

    private static readonly Dictionary<string, string> Guidelines = new(StringComparer.Ordinal)
    {
        ["1.1"] = "Text Alternatives",
        ["1.2"] = "Time-based Media",
        ["1.3"] = "Adaptable",
        ["1.4"] = "Distinguishable",
        ["2.1"] = "Keyboard Accessible",
        ["2.2"] = "Enough Time",
        ["2.3"] = "Seizures and Physical Reactions",
        ["2.4"] = "Navigable",
        ["2.5"] = "Input Modalities",
        ["3.1"] = "Readable",
        ["3.2"] = "Predictable",
        ["3.3"] = "Input Assistance",
        ["4.1"] = "Compatible",
    };

    private static readonly Lazy<IReadOnlyList<GuideCriterion>> Loaded = new(Load);

    /// <summary>Every criterion in the guide (levels A and AA), in the order of the standard.</summary>
    public static IReadOnlyList<GuideCriterion> All => Loaded.Value;

    public static string GuidelineName(string criterionId)
    {
        var parts = criterionId.Split('.');
        var key = parts.Length >= 2 ? $"{parts[0]}.{parts[1]}" : criterionId;
        return Guidelines.TryGetValue(key, out var name) ? $"{key} {name}" : key;
    }

    /// <summary>The criteria that apply to a target: introduced in that version or before, not removed by it, and at that level or below.</summary>
    public static IReadOnlyList<GuideCriterion> For(WcagTarget target) => All
        .Where(criterion => IndexOfVersion(criterion.Since) <= target.VersionIndex
                            && (criterion.RemovedIn is null || IndexOfVersion(criterion.RemovedIn) > target.VersionIndex)
                            && IndexOfLevel(criterion.Level) <= target.LevelIndex)
        .ToList();

    public static GuideSummary Summarize(WcagTarget target)
    {
        var criteria = For(target);
        var official = OfficialCounts[target.Version].Take(target.LevelIndex + 1).Sum();
        var byCoverage = Coverage.All.ToDictionary(name => name, name => criteria.Count(criterion => criterion.Coverage == name), StringComparer.Ordinal);
        var automatic = criteria.Count(criterion => criterion.HasAutomaticRule);
        return new GuideSummary(target, official, criteria.Count, Math.Max(official - criteria.Count, 0), automatic, criteria.Count - automatic, byCoverage, criteria);
    }

    private static int IndexOfVersion(string version) => WcagTarget.Versions.ToList().IndexOf(version);

    private static int IndexOfLevel(string level) => WcagTarget.Levels.ToList().IndexOf(level);

    private static IReadOnlyList<GuideCriterion> Load()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("wcag-guide.json")
                           ?? throw new InvalidOperationException("The manual test guide is missing from the assembly.");
        var file = JsonSerializer.Deserialize<GuideFile>(stream, ScanConfig.JsonOptions)
                   ?? throw new InvalidOperationException("The manual test guide is empty.");
        return file.Criteria
            .OrderBy(criterion => SortKey(criterion.Id), StringComparer.Ordinal)
            .ToList();
    }

    // 1.4.10 comes after 1.4.5: compare the numbers, not the text.
    private static string SortKey(string id) => string.Join('.', id.Split('.').Select(part => part.PadLeft(3, '0')));

    private sealed class GuideFile
    {
        public string? Note { get; set; }

        public List<GuideCriterion> Criteria { get; set; } = new();
    }
}
