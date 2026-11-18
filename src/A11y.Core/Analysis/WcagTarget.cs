using System.Text.Json.Serialization;

namespace A11y.Core.Analysis;

/// <summary>
/// The WCAG version and conformance level a scan is checked against, for example "2.2, AA". A level includes the lower ones (AA means A and AA)
/// and a version includes the earlier ones (2.2 means 2.0, 2.1 and 2.2), which is how the standard itself works. The target is turned into the
/// tags of axe-core, so the engine runs only the rules that belong to it.
/// </summary>
public sealed record WcagTarget(string Version, string Level)
{
    public static readonly IReadOnlyList<string> Versions = new[] { "2.0", "2.1", "2.2" };

    public static readonly IReadOnlyList<string> Levels = new[] { "A", "AA", "AAA" };

    /// <summary>What laws and public tenders ask for most often, and what the scans have always checked.</summary>
    public static WcagTarget Default { get; } = new("2.2", "AA");

    // The tags that axe-core 4.10.2 really has. It has no wcag21aaa, wcag22a or wcag22aaa tags: asking for a tag that does not exist is an error.
    private static readonly (string Tag, int Version, int Level)[] AxeTags =
    {
        ("wcag2a", 0, 0), ("wcag2aa", 0, 1), ("wcag2aaa", 0, 2),
        ("wcag21a", 1, 0), ("wcag21aa", 1, 1),
        ("wcag22aa", 2, 1),
    };

    [JsonIgnore]
    public int VersionIndex => IndexOf(Versions, Version);

    [JsonIgnore]
    public int LevelIndex => IndexOf(Levels, Level);

    /// <summary>The axe-core tags to run for this target.</summary>
    [JsonIgnore]
    public IReadOnlyList<string> Tags => AxeTags
        .Where(tag => tag.Version <= VersionIndex && tag.Level <= LevelIndex)
        .Select(tag => tag.Tag)
        .ToList();

    /// <summary>Returns null when the version and the level are known, otherwise the reason they are not. Case does not matter.</summary>
    public static string? Check(string? version, string? level)
    {
        if (version is null || !Versions.Contains(version.Trim(), StringComparer.Ordinal))
        {
            return $"The WCAG version must be one of {string.Join(", ", Versions)}.";
        }

        if (level is null || !Levels.Contains(level.Trim(), StringComparer.OrdinalIgnoreCase))
        {
            return $"The level must be one of {string.Join(", ", Levels)}.";
        }

        return null;
    }

    public static WcagTarget Create(string version, string level) => new(version.Trim(), level.Trim().ToUpperInvariant());

    /// <summary>
    /// The target that a list of tags amounts to, or null when it is a custom selection. Tags that are not about WCAG levels
    /// (best-practice, experimental, a category) are ignored.
    /// </summary>
    public static WcagTarget? FromTags(IEnumerable<string> tags)
    {
        var wanted = tags.Where(tag => AxeTags.Any(known => known.Tag == tag)).ToHashSet(StringComparer.Ordinal);
        foreach (var version in Versions)
        {
            foreach (var level in Levels)
            {
                var candidate = new WcagTarget(version, level);
                if (wanted.SetEquals(candidate.Tags))
                {
                    return candidate;
                }
            }
        }

        return null;
    }

    public override string ToString() => $"WCAG {Version} level {Level}";

    private static int IndexOf(IReadOnlyList<string> list, string value)
    {
        for (var i = 0; i < list.Count; i++)
        {
            if (string.Equals(list[i], value, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        throw new ArgumentException($"'{value}' is not a known WCAG version or level.");
    }
}
