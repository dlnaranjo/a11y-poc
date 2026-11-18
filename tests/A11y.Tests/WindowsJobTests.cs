using System.Diagnostics;
using System.Runtime.Versioning;
using A11y.Core.Models;
using A11y.Scanner.Cdp;

namespace A11y.Tests;

/// <summary>Runs a test only on Windows, where the browser is started inside a job object; elsewhere it is skipped, not failed.</summary>
public sealed class WindowsOnlyFactAttribute : FactAttribute
{
    public WindowsOnlyFactAttribute()
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip = "The job object is a Windows feature.";
        }
    }
}

/// <summary>
/// The browser of a scan is started inside a Windows job that is set to kill everything in it when it is closed, so no browser process is ever
/// left running after a scan, after the service stops, or after the program dies in the middle of a scan. These tests follow only the process
/// ids of their own job, so they cannot be disturbed by a browser that another test or the user has open.
/// </summary>
public class WindowsJobTests
{
    private static bool IsRunning(int id)
    {
        try
        {
            using var process = Process.GetProcessById(id);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    [SupportedOSPlatform("windows")]
    // cmd starts ping as a child, so the job has two processes and the test can show that the child is stopped too.
    private static Process StartSleeper(WindowsJob job) =>
        job.Start(Path.Combine(Environment.SystemDirectory, "cmd.exe"), new[] { "/c", "ping -n 60 127.0.0.1 > nul" });

    [SupportedOSPlatform("windows")]
    private static int[] WaitForChildren(WindowsJob job)
    {
        int[] ids = Array.Empty<int>();
        SpinWait.SpinUntil(() => (ids = job.ProcessIds().ToArray()).Length >= 2, 10000);
        return ids;
    }

    [WindowsOnlyFact]
    [SupportedOSPlatform("windows")]
    public void Closing_the_job_stops_the_program_and_what_it_started()
    {
        var job = WindowsJob.Create();
        try
        {
            var process = StartSleeper(job);
            var ids = WaitForChildren(job);

            Assert.True(ids.Length >= 2, "The program and the child it started should both be in the job.");
            Assert.Contains(process.Id, ids);
            // Proves the check below can fail: while the job is open, everything in it is running.
            Assert.All(ids, id => Assert.True(IsRunning(id), $"Process {id} should be running while the job is open."));

            job.Dispose();

            Assert.True(SpinWait.SpinUntil(() => ids.All(id => !IsRunning(id)), 10000), "Every process of the job should be stopped when it is closed.");
        }
        finally
        {
            job.Dispose();
        }
    }

    [WindowsOnlyFact]
    [SupportedOSPlatform("windows")]
    public void Closing_the_job_twice_is_harmless_and_an_empty_job_lists_nothing()
    {
        var job = WindowsJob.Create();
        Assert.Empty(job.ProcessIds());

        job.Dispose();
        job.Dispose();

        Assert.Empty(job.ProcessIds());
    }

    [WindowsOnlyFact]
    [SupportedOSPlatform("windows")]
    public void A_program_that_does_not_exist_is_an_error_and_leaves_nothing_in_the_job()
    {
        var job = WindowsJob.Create();
        try
        {
            Assert.Throws<InvalidOperationException>(() => job.Start(Path.Combine(Path.GetTempPath(), "a11y-poc-no-such-program.exe"), Array.Empty<string>()));
            Assert.Empty(job.ProcessIds());
        }
        finally
        {
            job.Dispose();
        }
    }

    [BrowserFact]
    public async Task A_browser_leaves_no_process_behind_when_it_is_disposed()
    {
        var browser = await BrowserProcess.LaunchAsync(new BrowserSpec { Channel = "" }, CancellationToken.None);
        int[] ids;
        try
        {
            ids = browser.ProcessIds.ToArray();
            Assert.NotEmpty(ids);
            Assert.All(ids, id => Assert.True(IsRunning(id), $"Browser process {id} should be running."));
            if (OperatingSystem.IsWindows())
            {
                Assert.True(ids.Length > 1, "A browser is a main process plus helpers; the job should list them all.");
            }
        }
        finally
        {
            await browser.DisposeAsync();
        }

        Assert.True(SpinWait.SpinUntil(() => ids.All(id => !IsRunning(id)), 15000), "No process of the browser should be left running.");
    }
}
