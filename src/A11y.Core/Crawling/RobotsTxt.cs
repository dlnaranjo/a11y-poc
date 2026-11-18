using System.Globalization;
using System.Text.RegularExpressions;

namespace A11y.Core.Crawling;

/// <summary>
/// What a site says about which of its pages a crawler may visit (robots.txt, RFC 9309). The rules of the group that names our crawler win;
/// without one, the group for every crawler ("*") applies. The longest matching rule decides, and Allow wins a tie.
/// </summary>
public sealed class RobotsTxt
{
    private readonly List<(bool Allow, Regex Pattern, int Length)> _rules;

    private RobotsTxt(List<(bool Allow, Regex Pattern, int Length)> rules, TimeSpan? crawlDelay)
    {
        _rules = rules;
        CrawlDelay = crawlDelay;
    }

    /// <summary>The site has no robots.txt (a 4xx answer): anything may be visited.</summary>
    public static RobotsTxt AllowAll { get; } = new(new List<(bool, Regex, int)>(), null);

    /// <summary>The robots.txt could not be read (a server error or no answer): nothing may be visited until it can.</summary>
    public static RobotsTxt DisallowAll { get; } = new(new List<(bool, Regex, int)> { (false, Compile("/"), 1) }, null);

    /// <summary>Seconds the site asks to wait between visits, when it says so.</summary>
    public TimeSpan? CrawlDelay { get; }

    /// <param name="content">The text of the file.</param>
    /// <param name="agentToken">The product name of our crawler in lower case, for example "a11ypoc".</param>
    public static RobotsTxt Parse(string content, string agentToken)
    {
        var token = agentToken.Trim().ToLowerInvariant();
        var groups = new List<Group>();
        Group? current = null;
        var lastWasAgent = false;

        foreach (var raw in content.Split('\n'))
        {
            var line = raw.Split('#', 2)[0].Trim();
            var colon = line.IndexOf(':');
            if (colon <= 0)
            {
                continue;
            }

            var field = line[..colon].Trim().ToLowerInvariant();
            var value = line[(colon + 1)..].Trim();
            if (field == "user-agent")
            {
                // Several user-agent lines in a row share the rules that follow them.
                if (!lastWasAgent || current is null)
                {
                    current = new Group();
                    groups.Add(current);
                }

                current.Agents.Add(value.ToLowerInvariant());
                lastWasAgent = true;
            }
            else if (current is not null && field is "allow" or "disallow" or "crawl-delay")
            {
                current.Lines.Add((field, value));
                lastWasAgent = false;
            }
        }

        var named = groups.Where(group => group.Agents.Contains(token)).ToList();
        var chosen = named.Count > 0 ? named : groups.Where(group => group.Agents.Contains("*")).ToList();

        var rules = new List<(bool, Regex, int)>();
        TimeSpan? delay = null;
        foreach (var group in chosen)
        {
            foreach (var (field, value) in group.Lines)
            {
                if (field == "crawl-delay")
                {
                    if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) && seconds >= 0)
                    {
                        delay = TimeSpan.FromSeconds(seconds);
                    }

                    continue;
                }

                // An empty Disallow means "nothing is forbidden", and an empty Allow says nothing.
                if (value.Length > 0)
                {
                    rules.Add((field == "allow", Compile(value), value.Length));
                }
            }
        }

        return new RobotsTxt(rules, delay);
    }

    /// <summary>True when the path (with its query, as in /page?x=1) may be visited.</summary>
    public bool IsAllowed(string pathAndQuery)
    {
        var best = (Allow: true, Length: -1);
        foreach (var (allow, pattern, length) in _rules)
        {
            if (pattern.IsMatch(pathAndQuery) && (length > best.Length || (length == best.Length && allow)))
            {
                best = (allow, length);
            }
        }

        return best.Allow;
    }

    private sealed class Group
    {
        public List<string> Agents { get; } = new();

        public List<(string Field, string Value)> Lines { get; } = new();
    }

    // "*" matches anything and a final "$" means "the address ends here". Everything else is literal and starts at the beginning.
    private static Regex Compile(string pattern)
    {
        var anchored = pattern.EndsWith('$');
        var body = anchored ? pattern[..^1] : pattern;
        var regex = "^" + Regex.Escape(body).Replace("\\*", ".*", StringComparison.Ordinal) + (anchored ? "$" : "");
        return new Regex(regex, RegexOptions.Compiled | RegexOptions.CultureInvariant);
    }
}
