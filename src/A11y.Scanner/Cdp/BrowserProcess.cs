using System.Diagnostics;
using A11y.Core.Models;

namespace A11y.Scanner.Cdp;

/// <summary>Finds an installed Chromium browser (Edge or Chrome) on this machine.</summary>
internal static class BrowserLocator
{
    public static string Find(BrowserSpec spec)
    {
        if (!string.IsNullOrWhiteSpace(spec.ExecutablePath))
        {
            return File.Exists(spec.ExecutablePath)
                ? spec.ExecutablePath
                : throw new InvalidOperationException($"The browser executable was not found: {spec.ExecutablePath}");
        }

        var channel = (spec.Channel ?? "").Trim().ToLowerInvariant();
        var wantEdge = channel is "" or "msedge" or "edge";
        var wantChrome = channel is "" or "chrome";
        var candidates = new List<string>();

        if (OperatingSystem.IsWindows())
        {
            var roots = new[]
            {
                Environment.GetEnvironmentVariable("ProgramFiles(x86)"),
                Environment.GetEnvironmentVariable("ProgramFiles"),
                Environment.GetEnvironmentVariable("LocalAppData"),
            }.Where(root => !string.IsNullOrEmpty(root));

            foreach (var root in roots)
            {
                if (wantEdge)
                {
                    candidates.Add(Path.Combine(root!, "Microsoft", "Edge", "Application", "msedge.exe"));
                }

                if (wantChrome)
                {
                    candidates.Add(Path.Combine(root!, "Google", "Chrome", "Application", "chrome.exe"));
                }
            }
        }
        else if (OperatingSystem.IsMacOS())
        {
            if (wantEdge)
            {
                candidates.Add("/Applications/Microsoft Edge.app/Contents/MacOS/Microsoft Edge");
            }

            if (wantChrome)
            {
                candidates.Add("/Applications/Google Chrome.app/Contents/MacOS/Google Chrome");
            }
        }
        else
        {
            var names = new List<string>();
            if (wantEdge)
            {
                names.AddRange(new[] { "microsoft-edge", "microsoft-edge-stable" });
            }

            if (wantChrome)
            {
                names.AddRange(new[] { "google-chrome", "google-chrome-stable", "chromium", "chromium-browser" });
            }

            var path = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
            candidates.AddRange(names.SelectMany(name => path.Select(folder => Path.Combine(folder, name))));
        }

        // Automatic choice (no channel named): Chrome before Edge. Edge can hand the titles of its tabs to the Windows Alt+Tab list, and a scanner opens
        // and closes many pages, so it is the browser more likely to leave entries there. Naming a channel still picks exactly that browser.
        var ordered = channel == ""
            ? candidates.OrderBy(path => Path.GetFileName(path).Contains("edge", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
            : candidates.AsEnumerable();
        return ordered.FirstOrDefault(File.Exists)
               ?? throw new InvalidOperationException(
                   "No supported browser was found. Install Microsoft Edge or Google Chrome, or set browser.executablePath in the config.");
    }
}

/// <summary>
/// A browser started with a local debugging port. By default its profile is clean and temporary, and it is deleted on dispose. With a saved
/// session (<see cref="BrowserSpec.ProfileDir"/>) the profile is the operator's folder, which keeps the cookies and the local storage of a sign-in
/// made by hand, and it is never deleted.
/// </summary>
internal sealed class BrowserProcess : IAsyncDisposable
{
    private readonly Process _process;
    private readonly string _profile;
    private readonly bool _ownsProfile;
    private readonly IDisposable? _job;
    private readonly IDisposable? _desktop;

    private BrowserProcess(Process process, string profile, bool ownsProfile, Uri webSocket, IDisposable? job, IDisposable? desktop)
    {
        _process = process;
        _profile = profile;
        _ownsProfile = ownsProfile;
        WebSocket = webSocket;
        _job = job;
        _desktop = desktop;
    }

    /// <summary>
    /// True when another browser has this profile folder open right now (for example the window where the session was signed in, still open).
    /// Two browsers cannot share a profile: the second one would hand its page to the first and exit. Only Windows can tell, through the lock
    /// file Chrome and Edge hold while they run; elsewhere this is always false.
    /// </summary>
    internal static bool ProfileInUse(string profile)
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        var lockFile = Path.Combine(profile, "lockfile");
        if (!File.Exists(lockFile))
        {
            return false;
        }

        try
        {
            // The browser holds the file for writing and lets others only read it, so opening it for writing fails while it runs.
            using var stream = new FileStream(lockFile, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
            return false;
        }
        catch (IOException)
        {
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return true;
        }
    }

    private static void PrepareSavedProfile(string profile)
    {
        Directory.CreateDirectory(profile);
        if (ProfileInUse(profile))
        {
            throw new UserFacingException(
                "The saved session is open in another browser window right now. Close that window and try again.");
        }

        // A browser that was killed leaves the file with the port of its last run, and the next start would read it instead of waiting for its own.
        try
        {
            File.Delete(Path.Combine(profile, "DevToolsActivePort"));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new UserFacingException("The saved session folder is locked by another program. Close it and try again.");
        }
    }

    /// <summary>True when the browser runs on a desktop of its own, so its windows are never on the desktop of the person who is working.</summary>
    public bool OnHiddenDesktop => _desktop != null;

    /// <summary>The ids of the processes of this browser that own a window on its own desktop, visible or not. For diagnosis and tests.</summary>
    public IReadOnlyList<int> WindowOwnerIds =>
        OperatingSystem.IsWindows() && _desktop is HiddenDesktop desktop ? desktop.WindowOwnerIds() : Array.Empty<int>();

    /// <summary>The address of the browser-wide DevTools endpoint, local to this machine.</summary>
    public Uri WebSocket { get; }

    /// <summary>The process id of the browser that was started.</summary>
    public int ProcessId => _process.Id;

    /// <summary>
    /// The ids of every process of this browser, helpers included: on Windows the ones in its job, elsewhere only the one that was started.
    /// For diagnosis and tests.
    /// </summary>
    public IReadOnlyList<int> ProcessIds =>
        OperatingSystem.IsWindows() && _job is WindowsJob job ? job.ProcessIds() : new[] { _process.Id };

    public static async Task<BrowserProcess> LaunchAsync(BrowserSpec spec, CancellationToken cancellationToken)
    {
        var executable = BrowserLocator.Find(spec);
        var saved = !string.IsNullOrWhiteSpace(spec.ProfileDir);
        string profile;
        if (saved)
        {
            profile = Path.GetFullPath(spec.ProfileDir!);
            PrepareSavedProfile(profile);
        }
        else
        {
            profile = Path.Combine(Path.GetTempPath(), "a11y-poc-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(profile);
        }

        var arguments = new List<string>();
        if (spec.Headless)
        {
            arguments.Add("--headless=new");
        }

        arguments.AddRange(new[]
        {
            $"--user-data-dir={profile}",
            "--remote-debugging-port=0",
            "--no-first-run",
            "--no-default-browser-check",
            "--disable-extensions",
            "--disable-background-networking",
            "--disable-sync",
            "about:blank",
        });

        Process process;
        IDisposable? job = null;
        IDisposable? desktop = null;
        try
        {
            if (OperatingSystem.IsWindows())
            {
                // Every process of the browser goes in a job that Windows closes for us, so none is ever left running after the scan.
                var windows = WindowsJob.Create();
                job = windows;
                // And on a desktop of its own, so the windows of the scan never reach the desktop of the person who is working.
                var hidden = spec.HiddenDesktop ? HiddenDesktop.TryCreate() : null;
                desktop = hidden;
                process = windows.Start(executable, arguments, hidden?.FullName);
            }
            else
            {
                var start = new ProcessStartInfo(executable)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };
                foreach (var argument in arguments)
                {
                    start.ArgumentList.Add(argument);
                }

                process = Process.Start(start) ?? throw new InvalidOperationException("The browser could not be started.");
                process.OutputDataReceived += (_, _) => { };
                process.ErrorDataReceived += (_, _) => { };
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
            }
        }
        catch
        {
            job?.Dispose();
            desktop?.Dispose();
            if (!saved)
            {
                TryDelete(profile);
            }

            throw;
        }

        try
        {
            var webSocket = await WaitForEndpointAsync(profile, process, cancellationToken);
            return new BrowserProcess(process, profile, !saved, webSocket, job, desktop);
        }
        catch
        {
            Kill(process);
            job?.Dispose();
            desktop?.Dispose();
            if (!saved)
            {
                TryDelete(profile);
            }

            throw;
        }
    }

    // The browser writes the port and the path of its endpoint to this file in the profile folder when it is ready.
    // Edge may start a second process and let the first one exit, so an exit alone is not a failure: only an exit with no file is.
    private static async Task<Uri> WaitForEndpointAsync(string profile, Process process, CancellationToken cancellationToken)
    {
        var file = Path.Combine(profile, "DevToolsActivePort");
        var started = DateTime.UtcNow;
        var deadline = started.AddSeconds(30);
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (process.HasExited && !File.Exists(file) && DateTime.UtcNow - started > TimeSpan.FromSeconds(5))
            {
                throw new InvalidOperationException("The browser closed before it was ready.");
            }

            if (File.Exists(file))
            {
                try
                {
                    var lines = await File.ReadAllLinesAsync(file, cancellationToken);
                    if (lines.Length >= 2 && int.TryParse(lines[0], out var port))
                    {
                        return new Uri($"ws://127.0.0.1:{port}{lines[1].Trim()}");
                    }
                }
                catch (IOException)
                {
                    // The browser is still writing the file.
                }
            }

            await Task.Delay(100, cancellationToken);
        }

        throw new InvalidOperationException("The browser did not become ready in 30 seconds.");
    }

    /// <summary>The browser is closed through the protocol before this runs; this only makes sure nothing is left behind.</summary>
    public async ValueTask DisposeAsync()
    {
        if (!_ownsProfile)
        {
            // A saved session lives in the profile: the browser needs a moment to write its cookies and storage when it closes by itself
            // (it was asked to through the protocol), and killing it in the middle could lose a sign-in that was just renewed.
            try
            {
                using var patience = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                await _process.WaitForExitAsync(patience.Token);
            }
            catch (Exception error) when (error is OperationCanceledException or InvalidOperationException)
            {
            }
        }

        Kill(_process);
        // Closing the job kills every other process the browser started, so none is left behind.
        _job?.Dispose();
        await Task.Delay(500);
        _desktop?.Dispose();
        if (_ownsProfile)
        {
            TryDelete(_profile);
        }

        _process.Dispose();
    }

    private static void Kill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(5000);
            }
        }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
        }
    }

    private static void TryDelete(string folder)
    {
        // Edge keeps helper processes (crash reporter, utility) alive for a few seconds after it closes, and they hold files of the profile.
        for (var attempt = 0; attempt < 40; attempt++)
        {
            try
            {
                if (Directory.Exists(folder))
                {
                    Directory.Delete(folder, recursive: true);
                }

                return;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(400);
            }
        }
    }
}
