using System.Text;
using System.Text.RegularExpressions;

namespace A11y.Core.Analysis;

/// <summary>
/// Takes the text of a page out of what a scan keeps. A page that is only visible after signing in can show private data (names, amounts,
/// salaries), and two things of a finding quote the page: the snippet of HTML of each failing element and some messages of the engine.
/// The reports are stored and can be opened by everyone who has the key of the service, so for a signed-in scan they must keep the structure
/// (which element, which rule, which criterion) and lose the content.
///
/// Snippets keep every tag and every attribute name. The value of an attribute is kept only when it is a short, harmless word that explains the
/// problem (a role, a type, a tab index, a state such as aria-expanded), and is replaced by an ellipsis otherwise, which covers labels, titles,
/// alternative texts, addresses, identifiers and data attributes. Text between tags becomes one ellipsis.
/// </summary>
public static class Redactor
{
    public const string Mark = "\u2026";

    private static readonly HashSet<string> KeptValues = new(StringComparer.OrdinalIgnoreCase)
    {
        "role", "type", "tabindex", "lang", "dir", "scope", "colspan", "rowspan", "rel", "target", "method", "autocomplete",
        "aria-hidden", "aria-expanded", "aria-checked", "aria-selected", "aria-disabled", "aria-haspopup", "aria-pressed", "aria-live",
        "aria-required", "aria-invalid", "aria-modal", "aria-orientation", "aria-sort", "aria-current", "aria-multiselectable",
        "aria-readonly", "aria-busy", "aria-level", "aria-atomic", "aria-relevant", "aria-autocomplete",
        "disabled", "hidden", "readonly", "required", "checked", "selected", "multiple", "width", "height",
    };

    // A tag is read as a whole, with quoted values that may hold a ">" ("a > b"). A tag cut in half by the length limit of the snippet, or one with
    // a stray quote, does not match as a tag and becomes a single mark, so no part of its values can be read as an attribute name.
    private static readonly Regex Tokens = new(
        "<!--.*?-->|<(?:[^<>\"']|\"[^\"]*\"|'[^']*')*>|[^<]+|<[^>]*$|<", RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex Tag = new(@"^<(/?)([A-Za-z][A-Za-z0-9:_-]*)(.*?)(/?)>$", RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex Attribute = new(@"([^\s=/<>""']+)(?:\s*=\s*(""[^""]*""|'[^']*'|[^\s>""']+))?", RegexOptions.Compiled);
    private static readonly Regex HarmlessValue = new(@"^[\w .:+-]{0,40}$", RegexOptions.Compiled);
    private static readonly Regex DoubleQuoted = new("\"[^\"\\n]{0,300}\"", RegexOptions.Compiled);
    private static readonly Regex SingleQuoted = new(@"(?<![\p{L}\p{N}])'[^'\n]{0,300}'", RegexOptions.Compiled);

    /// <summary>A snippet of HTML with the text and the private attribute values removed and the structure kept.</summary>
    public static string Html(string? html)
    {
        if (string.IsNullOrEmpty(html))
        {
            return "";
        }

        var result = new StringBuilder(html.Length);
        foreach (Match token in Tokens.Matches(html))
        {
            var text = token.Value;
            if (text.StartsWith("<!--", StringComparison.Ordinal))
            {
                continue;
            }

            if (text.Length > 1 && text[0] == '<' && text[^1] == '>')
            {
                result.Append(RedactTag(text));
            }
            else if (text[0] == '<')
            {
                result.Append(Mark);   // a lone "<" or a tag cut in half by the length limit of the snippet
            }
            else if (!string.IsNullOrWhiteSpace(text))
            {
                result.Append(Mark);
            }
        }

        return result.ToString();
    }

    /// <summary>A message of the engine with whatever it quotes between quotation marks removed.</summary>
    public static string Summary(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return "";
        }

        var result = DoubleQuoted.Replace(text, "\"" + Mark + "\"");
        return SingleQuoted.Replace(result, "'" + Mark + "'");
    }

    private static string RedactTag(string tag)
    {
        var match = Tag.Match(tag);
        if (!match.Success)
        {
            return Mark;
        }

        var closing = match.Groups[1].Value;
        var name = match.Groups[2].Value;
        if (closing.Length > 0)
        {
            return $"</{name}>";
        }

        var builder = new StringBuilder("<").Append(name);
        foreach (Match attribute in Attribute.Matches(match.Groups[3].Value))
        {
            var attributeName = attribute.Groups[1].Value;
            builder.Append(' ').Append(attributeName);
            if (!attribute.Groups[2].Success)
            {
                continue;
            }

            var value = attribute.Groups[2].Value.Trim('"', '\'');
            var kept = KeptValues.Contains(attributeName) && HarmlessValue.IsMatch(value);
            builder.Append("=\"").Append(kept ? value : Mark).Append('"');
        }

        return builder.Append(match.Groups[4].Value).Append('>').ToString();
    }
}
