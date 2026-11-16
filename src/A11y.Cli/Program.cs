using System.Globalization;
using System.Text.Json;
using A11y.Core.Analysis;
using A11y.Core.Estimation;
using A11y.Core.Manual;
using A11y.Core.Models;
using A11y.Core.Reporting;
using A11y.Scanner;

namespace A11y.Cli;

public static class Program
{
    private const string Usage = """
        a11y: accessibility scan, estimate and report

        Usage:
          a11y scan --config <scan.json> --out <folder> [--manual <manual-review.json>]
              Scans the pages in the config with a real browser and axe-core, and writes
              scan.json, report.html and findings.csv into the folder.

          a11y report --scan <folder>/scan.json --out <folder> [--config <scan.json>] [--manual <manual-review.json>]
              Builds the report again from a saved scan, for example after the manual review file was filled in.
              No browser is needed.

          a11y manual-template --config <scan.json> --out <manual-review.json>
              Writes the checklist that a person fills in with a screen reader, one entry per page or flow.

        Scan only sites you own or have written permission to test.
        """;

    public static async Task<int> Main(string[] args)
    {
        // The same numbers and dates on every machine, so reports and logs can be compared.
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;

        try
        {
            if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
            {
                Console.WriteLine(Usage);
                return args.Length == 0 ? 2 : 0;
            }

            var options = ParseOptions(args.Skip(1).ToArray());
            return args[0] switch
            {
                "scan" => await ScanAsync(options),
                "report" => Report(options),
                "manual-template" => ManualTemplate(options),
                _ => Fail($"Unknown command '{args[0]}'.", showUsage: true),
            };
        }
        catch (Exception error) when (error is InvalidOperationException or IOException or JsonException or ArgumentException)
        {
            return Fail(error.Message);
        }
    }

    private static async Task<int> ScanAsync(Dictionary<string, string> options)
    {
        var config = ScanConfig.Load(Require(options, "config"));
        var outDir = Require(options, "out");
        var manual = options.TryGetValue("manual", out var manualPath) ? ManualReview.Load(manualPath) : null;

        var started = DateTimeOffset.Now;
        var pages = await BrowserScanner.ScanAsync(config, message => Console.WriteLine(message));
        var scan = ScanAggregator.Build(config.Name, started, config.Tags, pages);

        Directory.CreateDirectory(outDir);
        File.WriteAllText(Path.Combine(outDir, "scan.json"), JsonSerializer.Serialize(scan, ScanConfig.JsonOptions));
        WriteOutputs(scan, manual, config, outDir);
        return scan.Pages.All(page => page.Succeeded) ? 0 : 1;
    }

    private static int Report(Dictionary<string, string> options)
    {
        var scanPath = Require(options, "scan");
        var outDir = Require(options, "out");
        var config = options.TryGetValue("config", out var configPath) ? ScanConfig.Load(configPath) : new ScanConfig();
        var manual = options.TryGetValue("manual", out var manualPath) ? ManualReview.Load(manualPath) : null;

        using var stream = File.OpenRead(scanPath);
        var scan = JsonSerializer.Deserialize<ScanResult>(stream, ScanConfig.JsonOptions)
                   ?? throw new InvalidOperationException($"The file {scanPath} is empty.");

        Directory.CreateDirectory(outDir);
        WriteOutputs(scan, manual, config, outDir);
        return 0;
    }

    private static int ManualTemplate(Dictionary<string, string> options)
    {
        var config = ScanConfig.Load(Require(options, "config"));
        var outPath = Require(options, "out");
        ManualReview.CreateTemplate(config).Save(outPath);
        Console.WriteLine($"Checklist written to {outPath}: {config.Pages.Count} flow(s), {ManualReview.DefaultChecks().Count} checks each.");
        Console.WriteLine("Fill in status (pass, fail, notApplicable), notes and findings, then run the report command with --manual.");
        return 0;
    }

    private static void WriteOutputs(ScanResult scan, ManualReview? manual, ScanConfig config, string outDir)
    {
        var inputs = Estimator.FromFindings(scan.Findings).Concat(manual?.ToEstimateInputs() ?? Enumerable.Empty<EstimateInput>());
        var estimate = Estimator.Calculate(inputs, manual?.ReviewedFlows ?? 0, config.RateCard);

        var reportPath = Path.Combine(outDir, "report.html");
        var csvPath = Path.Combine(outDir, "findings.csv");
        File.WriteAllText(reportPath, ReportBuilder.Build(scan, estimate, manual, config));
        File.WriteAllText(csvPath, CsvExporter.Build(scan, config.MaxInstancesPerFinding));

        PrintSummary(scan, estimate, reportPath, csvPath);
    }

    // Plain lines, one fact each, so the output reads well with a screen reader.
    private static void PrintSummary(ScanResult scan, Estimate estimate, string reportPath, string csvPath)
    {
        Console.WriteLine();
        Console.WriteLine($"Scanned {scan.Pages.Count} page(s), {scan.Pages.Count(page => page.Succeeded)} without errors.");
        foreach (var page in scan.Pages.Where(page => !page.Succeeded))
        {
            Console.WriteLine($"Error on {page.Name}: {page.Error}");
        }

        Console.WriteLine($"Failed rules: {scan.Findings.Count}, in {scan.Findings.Sum(finding => finding.InstanceCount)} places.");
        foreach (var impact in new[] { Impact.Critical, Impact.Serious, Impact.Moderate, Impact.Minor })
        {
            var group = scan.Findings.Where(finding => finding.Impact == impact).ToList();
            Console.WriteLine($"  {impact.ToString().ToLowerInvariant()}: {group.Count} rules, {group.Sum(finding => finding.InstanceCount)} places");
        }

        Console.WriteLine($"Items for a person to review: {scan.NeedsReview.Count} rules.");
        Console.WriteLine($"Estimate: {estimate.HoursLow:0.0} to {estimate.HoursHigh:0.0} hours, {estimate.CostLow:0.00} to {estimate.CostHigh:0.00} {estimate.Currency} (rate card assumptions, not measurements).");
        Console.WriteLine("Top findings:");
        foreach (var finding in scan.Findings.Take(5))
        {
            Console.WriteLine($"  {finding.Impact.ToString().ToLowerInvariant()}: {finding.Help} ({finding.RuleId}), {finding.InstanceCount} places");
        }

        Console.WriteLine($"Report: {Path.GetFullPath(reportPath)}");
        Console.WriteLine($"Azure DevOps import file: {Path.GetFullPath(csvPath)}");
    }

    private static Dictionary<string, string> ParseOptions(string[] args)
    {
        var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--", StringComparison.Ordinal))
            {
                throw new ArgumentException($"Unexpected argument '{args[i]}'.");
            }

            if (i + 1 >= args.Length)
            {
                throw new ArgumentException($"The option {args[i]} needs a value.");
            }

            options[args[i][2..]] = args[++i];
        }

        return options;
    }

    private static string Require(Dictionary<string, string> options, string name) =>
        options.TryGetValue(name, out var value) ? value : throw new ArgumentException($"The option --{name} is required.");

    private static int Fail(string message, bool showUsage = false)
    {
        Console.Error.WriteLine($"Error: {message}");
        if (showUsage)
        {
            Console.Error.WriteLine();
            Console.Error.WriteLine(Usage);
        }

        return 2;
    }
}
