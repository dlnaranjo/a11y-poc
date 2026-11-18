using System.Reflection;
using System.Text.Json;
using A11y.Core.Models;
using A11y.Scanner;
using A11y.Scanner.Cdp;

namespace A11y.Tests;

/// <summary>
/// A small driver for the tests of the web interface: open a page, click, fill, wait for a condition, read the page, and run axe on its current state.
/// It uses the same DevTools client as the scanner, so the tests need no other browser package.
/// </summary>
internal sealed class UiBrowser : IAsyncDisposable
{
    private static readonly string AxeSource = LoadAxe();

    private readonly BrowserProcess _process;
    private readonly CdpConnection _cdp;
    private readonly string _session;

    private UiBrowser(BrowserProcess process, CdpConnection cdp, string session)
    {
        _process = process;
        _cdp = cdp;
        _session = session;
    }

    public static async Task<UiBrowser> StartAsync()
    {
        var process = await BrowserProcess.LaunchAsync(new BrowserSpec { Channel = "", Headless = true }, CancellationToken.None);
        var cdp = new CdpConnection();
        await cdp.ConnectAsync(process.WebSocket, CancellationToken.None);
        var target = await cdp.SendAsync("Target.createTarget", new { url = "about:blank" });
        var attached = await cdp.SendAsync("Target.attachToTarget", new { targetId = target.GetProperty("targetId").GetString(), flatten = true });
        var session = attached.GetProperty("sessionId").GetString()!;
        await cdp.SendAsync("Page.enable", null, session);
        return new UiBrowser(process, cdp, session);
    }

    public async Task GoToAsync(string url)
    {
        var loaded = _cdp.ExpectEvent("Page.loadEventFired", _session);
        await _cdp.SendAsync("Page.navigate", new { url }, _session);
        await loaded.WaitAsync(TimeSpan.FromSeconds(20));
    }

    /// <summary>Evaluates JavaScript in the page and returns the result as text (a boolean comes back as "true" or "false").</summary>
    public async Task<string> EvalAsync(string expression)
    {
        var response = await _cdp.SendAsync(
            "Runtime.evaluate", new { expression, awaitPromise = true, returnByValue = true }, _session);
        if (response.TryGetProperty("exceptionDetails", out var details))
        {
            var text = details.TryGetProperty("exception", out var exception) && exception.TryGetProperty("description", out var description)
                ? description.GetString()
                : "script error";
            throw new InvalidOperationException($"Script error: {text}");
        }

        var result = response.GetProperty("result");
        if (!result.TryGetProperty("value", out var value))
        {
            return "";
        }

        return value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : value.GetRawText();
    }

    /// <summary>Waits until a JavaScript condition is true. A page that is still changing may fail a try; that is not an error until the time is up.</summary>
    public async Task WaitUntilAsync(string condition, int seconds = 15)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        Exception? last = null;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                if (await EvalAsync(condition) == "true")
                {
                    return;
                }
            }
            catch (Exception error) when (error is InvalidOperationException or TimeoutException)
            {
                last = error;
            }

            await Task.Delay(100);
        }

        var url = await SafeEvalAsync("location.href");
        var body = await SafeEvalAsync("document.body ? document.body.innerText.slice(0, 600) : ''");
        throw new TimeoutException($"The condition was not met in {seconds} seconds: {condition}\nPage: {url}\nText: {body}\nLast error: {last?.Message}");
    }

    private async Task<string> SafeEvalAsync(string expression)
    {
        try
        {
            return await EvalAsync(expression);
        }
        catch (Exception error) when (error is InvalidOperationException or TimeoutException)
        {
            return "(not readable)";
        }
    }

    private static string Quote(string text) => JsonSerializer.Serialize(text);

    public Task ClickAsync(string selector) =>
        EvalAsync($"(() => {{ const el = document.querySelector({Quote(selector)}); if (!el) throw new Error('No element ' + {Quote(selector)}); el.click(); return 'ok'; }})()");

    public Task FillAsync(string selector, string value) => EvalAsync($$"""
        (() => {
          const el = document.querySelector({{Quote(selector)}});
          if (!el) throw new Error('No element ' + {{Quote(selector)}});
          el.focus();
          const proto = el instanceof HTMLTextAreaElement ? HTMLTextAreaElement.prototype : el instanceof HTMLSelectElement ? HTMLSelectElement.prototype : HTMLInputElement.prototype;
          Object.getOwnPropertyDescriptor(proto, 'value').set.call(el, {{Quote(value)}});
          el.dispatchEvent(new Event('input', { bubbles: true }));
          el.dispatchEvent(new Event('change', { bubbles: true }));
          return 'ok';
        })()
        """);

    public Task<string> TextAsync(string selector) =>
        EvalAsync($"(() => {{ const el = document.querySelector({Quote(selector)}); return el ? el.innerText : ''; }})()");

    public Task<string> ActiveIdAsync() => EvalAsync("document.activeElement ? document.activeElement.id : ''");

    public Task<string> UrlAsync() => EvalAsync("location.href");

    public async Task<string> ScanIdAsync() =>
        (await EvalAsync("new URLSearchParams(location.search).get('id') || ''"));

    /// <summary>Runs axe on the current state of the page. Returns an empty string when it finds nothing, otherwise one line per failed rule.</summary>
    public async Task<string> AxeProblemsAsync(bool includeBestPractice = true)
    {
        if (await EvalAsync("typeof axe !== 'undefined'") != "true")
        {
            await EvalAsync(AxeSource);
        }

        var tags = new List<string> { "wcag2a", "wcag2aa", "wcag21a", "wcag21aa", "wcag22aa" };
        if (includeBestPractice)
        {
            tags.Add("best-practice");
        }

        var json = await EvalAsync($$"""
            (async () => {
              const flat = t => Array.isArray(t) ? t.map(flat).join(' >> ') : String(t);
              const result = await axe.run(document, { runOnly: { type: 'tag', values: {{JsonSerializer.Serialize(tags)}} }, resultTypes: ['violations'] });
              return JSON.stringify(result.violations.map(v => ({ id: v.id, impact: v.impact, nodes: v.nodes.slice(0, 3).map(n => flat(n.target) + ' => ' + (n.failureSummary || '').split('\n').slice(0, 3).join(' ')) })));
            })()
            """);

        using var document = JsonDocument.Parse(json);
        return string.Join(
            "\n",
            document.RootElement.EnumerateArray().Select(rule =>
                $"{rule.GetProperty("id").GetString()} ({rule.GetProperty("impact").GetString()}): {string.Join(" | ", rule.GetProperty("nodes").EnumerateArray().Select(n => n.GetString()))}"));
    }

    /// <summary>The rules the engine has, with their tags, as the engine itself lists them.</summary>
    public async Task<IReadOnlyList<(string Id, string[] Tags)>> AxeRulesAsync()
    {
        if (await EvalAsync("typeof axe !== 'undefined'") != "true")
        {
            await EvalAsync(AxeSource);
        }

        var json = await EvalAsync("JSON.stringify(axe.getRules().map(r => ({ id: r.ruleId, tags: r.tags })))");
        using var document = JsonDocument.Parse(json);
        return document.RootElement.EnumerateArray()
            .Select(rule => (rule.GetProperty("id").GetString()!, rule.GetProperty("tags").EnumerateArray().Select(tag => tag.GetString()!).ToArray()))
            .ToList();
    }

    private static string LoadAxe()
    {
        using var stream = typeof(BrowserScanner).Assembly.GetManifestResourceStream("axe.min.js")
                           ?? throw new InvalidOperationException("The embedded axe-core script is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            using var closing = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await _cdp.SendAsync("Browser.close", null, null, closing.Token);
        }
        catch (Exception error) when (error is InvalidOperationException or OperationCanceledException)
        {
        }

        await _cdp.DisposeAsync();
        await _process.DisposeAsync();
    }
}
