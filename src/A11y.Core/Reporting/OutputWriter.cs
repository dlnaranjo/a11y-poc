using System.Text.Json;
using A11y.Core.Estimation;
using A11y.Core.Manual;
using A11y.Core.Models;

namespace A11y.Core.Reporting;

public sealed record OutputFiles(string ScanPath, string ReportPath, string CsvPath, Estimate Estimate);

/// <summary>Turns a scan (and an optional manual review) into the files a customer gets. The command line and the API both use it.</summary>
public static class OutputWriter
{
    public const string ScanFile = "scan.json";
    public const string ReportFile = "report.html";
    public const string CsvFile = "findings.csv";

    /// <summary>Automatic findings plus the findings of the manual review, with the manual flows counted as hours of review.</summary>
    public static Estimate Estimate(ScanResult scan, ManualReview? manual, ScanConfig config)
    {
        var inputs = Estimator.FromFindings(scan.Findings).Concat(manual?.ToEstimateInputs() ?? Enumerable.Empty<EstimateInput>());
        return Estimator.Calculate(inputs, manual?.ReviewedFlows ?? 0, config.RateCard);
    }

    public static OutputFiles Write(ScanResult scan, ManualReview? manual, ScanConfig config, string folder)
    {
        Directory.CreateDirectory(folder);
        var estimate = Estimate(scan, manual, config);

        var scanPath = Path.Combine(folder, ScanFile);
        var reportPath = Path.Combine(folder, ReportFile);
        var csvPath = Path.Combine(folder, CsvFile);
        File.WriteAllText(scanPath, JsonSerializer.Serialize(scan, ScanConfig.JsonOptions));
        File.WriteAllText(reportPath, ReportBuilder.Build(scan, estimate, manual, config));
        File.WriteAllText(csvPath, CsvExporter.Build(scan, config.MaxInstancesPerFinding));
        return new OutputFiles(scanPath, reportPath, csvPath, estimate);
    }
}
