using System.Collections.Concurrent;
using System.Threading.Channels;
using A11y.Core.Analysis;
using A11y.Core.Estimation;
using A11y.Core.Manual;
using A11y.Core.Models;
using A11y.Core.Reporting;
using A11y.Scanner;

namespace A11y.Api;

public enum ScanStatus
{
    Queued,
    Running,
    Completed,
    Failed,
}

/// <summary>One scan asked for through the API and what became of it.</summary>
public sealed class ScanJob
{
    public ScanJob(string id, ScanConfig config, string folder)
    {
        Id = id;
        Config = config;
        Folder = folder;
        CreatedAt = DateTimeOffset.UtcNow;
    }

    public string Id { get; }

    /// <summary>Kept in memory only. It can hold step values (for example a test account password), so it is never written to disk.</summary>
    public ScanConfig Config { get; }

    public string Folder { get; }

    public DateTimeOffset CreatedAt { get; }

    public ScanStatus Status { get; set; } = ScanStatus.Queued;

    public DateTimeOffset? StartedAt { get; set; }

    public DateTimeOffset? FinishedAt { get; set; }

    public string? Error { get; set; }

    public ScanResult? Result { get; set; }

    public ManualReview? Manual { get; set; }

    public Estimate? Estimate { get; set; }
}

public sealed class ScanStore
{
    private readonly ConcurrentDictionary<string, ScanJob> _jobs = new(StringComparer.Ordinal);
    private readonly string _dataDir;
    private readonly int _maxStored;

    public ScanStore(string dataDir, int maxStored = 200)
    {
        _dataDir = Path.GetFullPath(dataDir);
        _maxStored = Math.Max(maxStored, 1);
        Directory.CreateDirectory(_dataDir);
    }

    /// <summary>The id is random, and it is the only thing used to build a folder name: no part of a request becomes a path.</summary>
    public ScanJob Create(ScanConfig config)
    {
        EvictOldFinished();
        var id = Guid.NewGuid().ToString("N");
        var job = new ScanJob(id, config, Path.Combine(_dataDir, id));
        _jobs[id] = job;
        return job;
    }

    // Without a limit a service that runs for months would fill its memory and its disk with old results.
    private void EvictOldFinished()
    {
        var finished = _jobs.Values
            .Where(job => job.Status is ScanStatus.Completed or ScanStatus.Failed)
            .OrderBy(job => job.CreatedAt)
            .ToList();

        foreach (var job in finished.Take(Math.Max(finished.Count - _maxStored + 1, 0)))
        {
            _jobs.TryRemove(job.Id, out _);
            try
            {
                if (Directory.Exists(job.Folder))
                {
                    Directory.Delete(job.Folder, recursive: true);
                }
            }
            catch (IOException)
            {
                // The result is already forgotten; a folder that cannot be deleted now is left for the operator.
            }
        }
    }

    public bool TryGet(string id, out ScanJob job) => _jobs.TryGetValue(id, out job!);

    /// <summary>The newest scans first.</summary>
    public IReadOnlyList<ScanJob> List(int max) =>
        _jobs.Values.OrderByDescending(job => job.CreatedAt).Take(Math.Max(max, 1)).ToList();

    public void Remove(string id) => _jobs.TryRemove(id, out _);
}

public sealed class ScanQueue
{
    private readonly Channel<string> _channel;

    public ScanQueue(int capacity) =>
        _channel = Channel.CreateBounded<string>(new BoundedChannelOptions(Math.Max(capacity, 1)) { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });

    public bool TryEnqueue(string id) => _channel.Writer.TryWrite(id);

    public ChannelReader<string> Reader => _channel.Reader;
}

/// <summary>Runs the pages of a scan. The API depends on this interface so that tests can use a fake and need no browser.</summary>
public interface IScanRunner
{
    Task<IReadOnlyList<PageScan>> RunAsync(ScanConfig config, CancellationToken cancellationToken);
}

/// <summary>
/// Step values and urls may say ${NAME}. For a service that scans on behalf of other people this must NOT read any variable: a client could
/// type the API key or any other server secret into a page it controls. Only variables that start with A11Y_STEP_ are readable, and the operator
/// creates those on purpose (for example for a test account).
/// </summary>
public static class StepEnvironment
{
    public const string Prefix = "A11Y_STEP_";

    public static string? Lookup(string name) =>
        name.StartsWith(Prefix, StringComparison.Ordinal) ? Environment.GetEnvironmentVariable(name) : null;
}

public sealed class BrowserScanRunner : IScanRunner
{
    public Task<IReadOnlyList<PageScan>> RunAsync(ScanConfig config, CancellationToken cancellationToken) =>
        BrowserScanner.ScanAsync(config, null, cancellationToken, StepEnvironment.Lookup);
}

/// <summary>Takes scans from the queue one at a time (a browser is heavy) and writes their results.</summary>
public sealed class ScanWorker : BackgroundService
{
    private readonly ScanQueue _queue;
    private readonly ScanStore _store;
    private readonly IScanRunner _runner;
    private readonly ApiOptions _options;
    private readonly ILogger<ScanWorker> _logger;

    public ScanWorker(ScanQueue queue, ScanStore store, IScanRunner runner, ApiOptions options, ILogger<ScanWorker> logger)
    {
        _queue = queue;
        _store = store;
        _runner = runner;
        _options = options;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var id in _queue.Reader.ReadAllAsync(stoppingToken))
        {
            if (_store.TryGet(id, out var job))
            {
                await ProcessAsync(job, stoppingToken);
            }
        }
    }

    private async Task ProcessAsync(ScanJob job, CancellationToken stoppingToken)
    {
        job.Status = ScanStatus.Running;
        job.StartedAt = DateTimeOffset.UtcNow;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        limit.CancelAfter(TimeSpan.FromSeconds(_options.MaxScanSeconds));

        try
        {
            var pages = await _runner.RunAsync(job.Config, limit.Token);
            var scan = ScanAggregator.Build(job.Config.Name, job.StartedAt.Value, job.Config.Tags, pages, job.Config.Target);
            var files = OutputWriter.Write(scan, job.Manual, job.Config, job.Folder);
            job.Result = scan;
            job.Estimate = files.Estimate;
            job.Status = ScanStatus.Completed;
        }
        catch (OperationCanceledException)
        {
            job.Error = stoppingToken.IsCancellationRequested ? "The service was stopped before the scan finished." : "The scan took too long and was stopped.";
            job.Status = ScanStatus.Failed;
        }
        catch (UserFacingException error)
        {
            // Said by the scanner in words meant for the person who asked (for example that the saved session is open in another window).
            job.Error = error.Message;
            job.Status = ScanStatus.Failed;
        }
        catch (Exception error)
        {
            // The details go to the log of the operator; the client only gets a generic message (paths and internals stay private).
            _logger.LogError(error, "Scan {ScanId} failed", job.Id);
            job.Error = "The scan failed. The operator can see the details in the service log.";
            job.Status = ScanStatus.Failed;
        }
        finally
        {
            job.FinishedAt = DateTimeOffset.UtcNow;
        }
    }
}
