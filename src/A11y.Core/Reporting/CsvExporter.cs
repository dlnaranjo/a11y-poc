using System.Net;
using System.Text;
using A11y.Core.Models;

namespace A11y.Core.Reporting;

/// <summary>
/// Writes the findings as a CSV file that Azure DevOps can import as Bugs (Boards, Import work items).
/// A file needs no credentials, so no token is ever stored. Column names follow the Agile bug template; rename them if your process differs.
/// </summary>
public static class CsvExporter
{
    public const string Header = "Work Item Type,Title,Repro Steps,Severity,Priority,Tags";

    public static string Build(ScanResult scan, int maxInstances = 5)
    {
        var csv = new StringBuilder();
        csv.AppendLine(Header);
        foreach (var finding in scan.Findings)
        {
            var (severity, priority) = Map(finding.Impact);
            csv.AppendLine(string.Join(',',
                Field("Bug"),
                Field($"[A11y] {finding.Help} ({finding.RuleId})"),
                Field(ReproSteps(finding, maxInstances)),
                Field(severity),
                Field(priority.ToString()),
                Field(Tags(finding))));
        }

        return csv.ToString();
    }

    public static (string Severity, int Priority) Map(Impact impact) => impact switch
    {
        Impact.Critical => ("1 - Critical", 1),
        Impact.Serious => ("2 - High", 2),
        Impact.Moderate => ("3 - Medium", 3),
        _ => ("4 - Low", 4),
    };

    private static string ReproSteps(Finding finding, int maxInstances)
    {
        var html = new StringBuilder();
        html.Append($"<p>{WebUtility.HtmlEncode(finding.Description)}</p>");
        html.Append($"<p>Impact: {finding.Impact.ToString().ToLowerInvariant()}. Places: {finding.InstanceCount} on {finding.PageCount} page(s).</p>");
        if (finding.WcagCriteria.Count > 0)
        {
            html.Append($"<p>WCAG: {WebUtility.HtmlEncode(string.Join(", ", finding.WcagCriteria))}.</p>");
        }

        html.Append("<ul>");
        foreach (var instance in finding.Instances.Take(Math.Max(maxInstances, 1)))
        {
            html.Append($"<li>{WebUtility.HtmlEncode(instance.PageName)}: {WebUtility.HtmlEncode(instance.Selector)}</li>");
        }

        html.Append("</ul>");
        if (!string.IsNullOrWhiteSpace(finding.HelpUrl))
        {
            html.Append($"<p>How to fix: {WebUtility.HtmlEncode(finding.HelpUrl)}</p>");
        }

        return html.ToString();
    }

    private static string Tags(Finding finding)
    {
        var tags = new List<string> { "accessibility", finding.RuleId };
        tags.AddRange(finding.WcagCriteria.Select(criterion => $"wcag-{criterion}"));
        return string.Join("; ", tags);
    }

    /// <summary>Quotes a field when it holds a comma, a quote or a line break, doubling the quotes inside.</summary>
    public static string Field(string value)
    {
        var needsQuotes = value.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0;
        return needsQuotes ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;
    }
}
