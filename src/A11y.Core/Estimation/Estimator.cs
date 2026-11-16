using A11y.Core.Models;

namespace A11y.Core.Estimation;

/// <summary>Hours to fix one kind of problem: a fixed part (find the cause, fix the component) plus a small part for each place it appears.</summary>
public sealed record EffortRule(double BaseHours, double PerInstanceHours);

/// <summary>
/// The numbers behind an estimate. THE DEFAULTS ARE PLACEHOLDERS, not market data: they exist so the first report has figures,
/// and they are meant to be calibrated in the pilot by comparing the estimate with the hours really spent.
/// </summary>
public sealed class RateCard
{
    public decimal HourlyRate { get; set; } = 25m;

    public string Currency { get; set; } = "USD";

    /// <summary>The high end of the range is the total plus this percentage.</summary>
    public double ContingencyPercent { get; set; } = 30;

    /// <summary>Hours to check the fixes again, as a fraction of the hours to fix.</summary>
    public double RetestFraction { get; set; } = 0.2;

    /// <summary>A rule that fails in more than this many places does not keep growing the estimate (one shared component usually causes it).</summary>
    public int InstanceCap { get; set; } = 50;

    /// <summary>Hours to review one flow by hand with a screen reader.</summary>
    public double ManualReviewHoursPerFlow { get; set; } = 2.0;

    /// <summary>Default effort by impact: minor, moderate, serious, critical.</summary>
    public Dictionary<string, EffortRule> ByImpact { get; set; } = new(StringComparer.OrdinalIgnoreCase)
    {
        ["minor"] = new EffortRule(0.5, 0.10),
        ["moderate"] = new EffortRule(1.0, 0.15),
        ["serious"] = new EffortRule(1.5, 0.20),
        ["critical"] = new EffortRule(2.0, 0.25),
    };

    /// <summary>Effort for one specific rule id, when the default for its impact is wrong.</summary>
    public Dictionary<string, EffortRule> ByRule { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public EffortRule For(string key, Impact impact)
    {
        if (ByRule.TryGetValue(key, out var specific))
        {
            return specific;
        }

        return ByImpact.TryGetValue(impact.ToString(), out var byImpact)
            ? byImpact
            : new RateCard().ByImpact[impact.ToString()];
    }
}

/// <summary>One thing to be estimated: a rule that failed, or a finding written by a person.</summary>
public sealed record EstimateInput(string Key, string Title, Impact Impact, int Instances);

public sealed record EstimateLine(string Key, string Title, Impact Impact, int Instances, double Hours);

public sealed record Estimate(
    IReadOnlyList<EstimateLine> Lines,
    double FixHours,
    double RetestHours,
    double ManualReviewHours,
    double HoursLow,
    double HoursHigh,
    decimal CostLow,
    decimal CostHigh,
    string Currency);

public static class Estimator
{
    public static Estimate Calculate(IEnumerable<EstimateInput> inputs, int manualFlows, RateCard card)
    {
        var lines = inputs
            .Select(input =>
            {
                var rule = card.For(input.Key, input.Impact);
                var counted = Math.Min(Math.Max(input.Instances, 1), Math.Max(card.InstanceCap, 1));
                return new EstimateLine(input.Key, input.Title, input.Impact, input.Instances, Round(rule.BaseHours + rule.PerInstanceHours * counted));
            })
            .OrderByDescending(line => line.Hours)
            .ThenBy(line => line.Key, StringComparer.Ordinal)
            .ToList();

        var fix = Round(lines.Sum(line => line.Hours));
        var retest = Round(fix * card.RetestFraction);
        var manual = Round(manualFlows * card.ManualReviewHoursPerFlow);
        var low = Round(fix + retest + manual);
        var high = Round(low * (1 + card.ContingencyPercent / 100.0));

        return new Estimate(
            lines,
            fix,
            retest,
            manual,
            low,
            high,
            Math.Round((decimal)low * card.HourlyRate, 2),
            Math.Round((decimal)high * card.HourlyRate, 2),
            card.Currency);
    }

    public static IEnumerable<EstimateInput> FromFindings(IEnumerable<Finding> findings) =>
        findings.Select(finding => new EstimateInput(finding.RuleId, finding.Help, finding.Impact, finding.InstanceCount));

    private static double Round(double value) => Math.Round(value, 1, MidpointRounding.AwayFromZero);
}
