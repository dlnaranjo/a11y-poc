using System.Runtime.Versioning;
using A11y.Core.Models;
using A11y.Scanner.Cdp;

namespace A11y.Tests;

/// <summary>
/// The browser of a scan runs on a Windows desktop of its own, so its windows are never on the desktop of the person who is working (not in Alt+Tab,
/// not in the taskbar, and a screen reader that follows the visible desktop never hears about them). These tests follow only the processes of their
/// own job, so a browser that the user has open cannot disturb them. The program that is started in them is winver.exe, a classic Windows dialog.
/// </summary>
public class HiddenDesktopTests
{
    [WindowsOnlyFact]
    [SupportedOSPlatform("windows")]
    public void Two_desktops_have_different_names_and_start_with_no_windows()
    {
        using var first = HiddenDesktop.TryCreate();
        using var second = HiddenDesktop.TryCreate();

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.NotEqual(first!.FullName, second!.FullName);
        Assert.Contains("\\", first.FullName);
        Assert.Empty(first.WindowOwnerIds());
        Assert.Empty(second.WindowOwnerIds());
    }

    [WindowsOnlyFact]
    [SupportedOSPlatform("windows")]
    public void Closing_a_desktop_twice_is_harmless()
    {
        var desktop = HiddenDesktop.TryCreate();
        Assert.NotNull(desktop);

        desktop!.Dispose();
        desktop.Dispose();

        Assert.Empty(desktop.WindowOwnerIds());
    }

    [WindowsOnlyFact]
    [SupportedOSPlatform("windows")]
    public void A_program_started_on_the_hidden_desktop_opens_its_window_there_and_not_on_the_visible_desktop()
    {
        using var desktop = HiddenDesktop.TryCreate();
        Assert.NotNull(desktop);
        var job = WindowsJob.Create();
        try
        {
            var process = job.Start(Path.Combine(Environment.SystemDirectory, "winver.exe"), Array.Empty<string>(), desktop!.FullName);

            Assert.True(SpinWait.SpinUntil(() => desktop.WindowOwnerIds().Contains(process.Id), 20000), "The program should open a window on the hidden desktop.");

            var jobIds = job.ProcessIds();
            var visible = HiddenDesktop.VisibleDesktopWindowOwnerIds();
            Assert.DoesNotContain(visible, id => jobIds.Contains(id));
        }
        finally
        {
            job.Dispose();
        }
    }

    [BrowserFact]
    public async Task A_browser_on_the_hidden_desktop_has_no_window_on_the_visible_desktop()
    {
        var browser = await BrowserProcess.LaunchAsync(new BrowserSpec { Channel = "" }, CancellationToken.None);
        try
        {
            if (OperatingSystem.IsWindows())
            {
                Assert.True(browser.OnHiddenDesktop, "On Windows the browser should run on its own desktop.");

                // Windows come and go while a page loads, so look for a while instead of once.
                var seen = new HashSet<int>();
                for (var sample = 0; sample < 20; sample++)
                {
                    var browserIds = browser.ProcessIds;
                    foreach (var id in HiddenDesktop.VisibleDesktopWindowOwnerIds())
                    {
                        if (browserIds.Contains(id))
                        {
                            seen.Add(id);
                        }
                    }

                    await Task.Delay(100);
                }

                Assert.Empty(seen);
            }
            else
            {
                Assert.False(browser.OnHiddenDesktop);
            }
        }
        finally
        {
            await browser.DisposeAsync();
        }
    }

    [Fact]
    public void The_hidden_desktop_is_on_by_default_in_the_browser_settings()
    {
        Assert.True(new BrowserSpec().HiddenDesktop);
    }
}
