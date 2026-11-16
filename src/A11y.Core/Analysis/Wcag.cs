using System.Text.RegularExpressions;

namespace A11y.Core.Analysis;

/// <summary>Reads the WCAG facts that axe-core puts in its tags.</summary>
public static class Wcag
{
    // "wcag143" is success criterion 1.4.3; "wcag1410" is 1.4.10. The first digit is the principle, the second the guideline, the rest the criterion.
    private static readonly Regex CriterionTag = new(@"^wcag(\d)(\d)(\d+)$", RegexOptions.Compiled);

    // "wcag2a", "wcag21aa", "wcag22aa", "wcag2aaa": the WCAG version and the conformance level.
    private static readonly Regex LevelTag = new(@"^wcag\d+(a{1,3})$", RegexOptions.Compiled);

    public static IReadOnlyList<string> Criteria(IEnumerable<string> tags) =>
        tags.Select(tag => CriterionTag.Match(tag))
            .Where(match => match.Success)
            .Select(match => $"{match.Groups[1].Value}.{match.Groups[2].Value}.{match.Groups[3].Value}")
            .Distinct(StringComparer.Ordinal)
            .OrderBy(SortKey, StringComparer.Ordinal)
            .ToList();

    /// <summary>The lowest conformance level among the tags (A, AA or AAA), or null when the rule is not tied to WCAG.</summary>
    public static string? Level(IEnumerable<string> tags)
    {
        var levels = tags.Select(tag => LevelTag.Match(tag))
            .Where(match => match.Success)
            .Select(match => match.Groups[1].Value.Length)
            .ToList();
        return levels.Count == 0 ? null : new string('A', levels.Min());
    }

    /// <summary>True for rules that are advice and not part of any WCAG success criterion.</summary>
    public static bool IsBestPracticeOnly(IEnumerable<string> tags)
    {
        var list = tags.ToList();
        return list.Contains("best-practice", StringComparer.Ordinal)
               && !list.Any(tag => CriterionTag.IsMatch(tag) || LevelTag.IsMatch(tag));
    }

    private static string SortKey(string criterion) =>
        string.Join('.', criterion.Split('.').Select(part => part.PadLeft(3, '0')));
}
