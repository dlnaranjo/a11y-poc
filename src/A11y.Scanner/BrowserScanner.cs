using System.Net.WebSockets;
using System.Reflection;
using System.Text.Json;
using A11y.Core.Models;
using A11y.Scanner.Cdp;

namespace A11y.Scanner;

/// <summary>
/// Opens each page in a real browser (the Edge or Chrome already installed), runs the configured steps,
/// and checks the result with axe-core. It talks to the browser through the DevTools protocol, so it needs no big dependency.
/// </summary>
public static class BrowserScanner
{
    /// <summary>True when an Edge or Chrome that can be driven was found, so tests can skip instead of failing on a machine without one.</summary>
    public static bool IsBrowserAvailable(BrowserSpec spec)
    {
        try
        {
            BrowserLocator.Find(spec);
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    /// <param name="envLookup">
    /// Where ${NAME} in urls and step values is read from. The default is the process environment (fine on your own machine).
    /// A service that scans on behalf of other people must pass a restricted lookup, or a step could type a server secret into a page.
    /// </param>
    public static async Task<IReadOnlyList<PageScan>> ScanAsync(
        ScanConfig config, Action<string>? log = null, CancellationToken cancellationToken = default, Func<string, string?>? envLookup = null)
    {
        var axeSource = LoadAxe();
        await using var browser = await BrowserProcess.LaunchAsync(config.Browser, cancellationToken);
        await using var cdp = new CdpConnection();
        await cdp.ConnectAsync(browser.WebSocket, cancellationToken);

        var results = new List<PageScan>();
        try
        {
            for (var index = 0; index < config.Pages.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var spec = config.Pages[index];
                var name = string.IsNullOrWhiteSpace(spec.Name) ? $"Page {index + 1}" : spec.Name;
                log?.Invoke($"Scanning {name}");
                results.Add(await ScanPageAsync(cdp, config, spec, name, axeSource, envLookup, cancellationToken));

                if (index < config.Pages.Count - 1 && config.DelayMs > 0)
                {
                    await Task.Delay(config.DelayMs, cancellationToken);
                }
            }

            return results;
        }
        finally
        {
            await CloseBrowserAsync(cdp);
        }
    }

    // Edge may leave its real process running after the one we started exits, so the browser is asked to close itself.
    private static async Task CloseBrowserAsync(CdpConnection cdp)
    {
        try
        {
            using var closing = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await cdp.SendAsync("Browser.close", null, null, closing.Token);
        }
        catch (Exception error) when (error is InvalidOperationException or OperationCanceledException or WebSocketException)
        {
            // The connection ends when the browser closes, which is what we want.
        }
    }

    private static async Task<PageScan> ScanPageAsync(
        CdpConnection cdp, ScanConfig config, PageSpec spec, string name, string axeSource, Func<string, string?>? envLookup,
        CancellationToken cancellationToken)
    {
        string url;
        try
        {
            url = EnvExpander.Expand(spec.Url, envLookup);
        }
        catch (InvalidOperationException error)
        {
            return Failed(name, spec.Url, error.Message);
        }

        var timeout = TimeSpan.FromMilliseconds(Math.Max(config.Browser.TimeoutMs, 1000));
        string? targetId = null;
        try
        {
            var target = await cdp.SendAsync("Target.createTarget", new { url = "about:blank" }, null, cancellationToken);
            targetId = target.GetProperty("targetId").GetString()!;
            var attached = await cdp.SendAsync("Target.attachToTarget", new { targetId, flatten = true }, null, cancellationToken);
            var session = attached.GetProperty("sessionId").GetString()!;

            await cdp.SendAsync("Page.enable", null, session, cancellationToken);
            // Axe is added to every document and every frame before the page runs, so frames are checked too.
            await cdp.SendAsync("Page.addScriptToEvaluateOnNewDocument", new { source = axeSource }, session, cancellationToken);

            var loaded = cdp.ExpectEvent("Page.loadEventFired", session);
            var navigation = await cdp.SendAsync("Page.navigate", new { url }, session, cancellationToken);
            if (navigation.TryGetProperty("errorText", out var errorText))
            {
                return Failed(name, url, $"Navigation failed: {errorText.GetString()}");
            }

            await loaded.WaitAsync(timeout, cancellationToken);

            foreach (var step in spec.Steps)
            {
                await RunStepAsync(cdp, session, step, timeout, envLookup, cancellationToken);
            }

            await SettleAsync(cdp, session, timeout, config.Browser.SettleMs, cancellationToken);

            if (!await EvaluateBoolAsync(cdp, session, "typeof axe !== 'undefined'", cancellationToken))
            {
                // The page was loaded before the script could be added (for example a page that was already open): add it now.
                await EvaluateAsync(cdp, session, axeSource, cancellationToken);
            }

            var json = await EvaluateAsync(cdp, session, AxeExpression(config.Tags), cancellationToken);
            var payload = JsonSerializer.Deserialize<AxePayload>(json, ScanConfig.JsonOptions)
                          ?? throw new InvalidOperationException("The engine returned nothing.");

            return new PageScan(
                name,
                url,
                null,
                payload.Version,
                payload.Violations.Select(ToRaw).ToList(),
                payload.Incomplete.Select(ToRaw).ToList());
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested
                                      && error is InvalidOperationException or TimeoutException or OperationCanceledException
                                          or JsonException or WebSocketException)
        {
            // One broken page must not stop the scan of the others. The message never includes step values.
            return Failed(name, url, FirstLine(error.Message));
        }
        finally
        {
            if (targetId is not null)
            {
                try
                {
                    using var closing = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                    await cdp.SendAsync("Target.closeTarget", new { targetId }, null, closing.Token);
                }
                catch (Exception error) when (error is InvalidOperationException or OperationCanceledException or WebSocketException)
                {
                }
            }
        }
    }

    private static async Task RunStepAsync(
        CdpConnection cdp, string session, StepSpec step, TimeSpan timeout, Func<string, string?>? envLookup, CancellationToken cancellationToken)
    {
        var selector = JsonSerializer.Serialize(step.Selector);
        await WaitForSelectorAsync(cdp, session, selector, step.Selector, timeout, cancellationToken);

        switch (step.Action.ToLowerInvariant())
        {
            case "waitfor":
                return;
            case "click":
                await EvaluateAsync(cdp, session,
                    $"(() => {{ const el = document.querySelector({selector}); el.scrollIntoView({{ block: 'center' }}); el.click(); return 'ok'; }})()",
                    cancellationToken);
                break;
            case "fill":
                // The value may name an environment variable, so a password never has to be written in the config file.
                var value = JsonSerializer.Serialize(EnvExpander.Expand(step.Value ?? "", envLookup));
                await EvaluateAsync(cdp, session, $$"""
                    (() => {
                      const el = document.querySelector({{selector}});
                      el.focus();
                      const proto = el instanceof HTMLTextAreaElement ? HTMLTextAreaElement.prototype : HTMLInputElement.prototype;
                      Object.getOwnPropertyDescriptor(proto, 'value').set.call(el, {{value}});
                      el.dispatchEvent(new Event('input', { bubbles: true }));
                      el.dispatchEvent(new Event('change', { bubbles: true }));
                      return 'ok';
                    })()
                    """, cancellationToken);
                break;
            case "press":
                await EvaluateAsync(cdp, session, $"(() => {{ document.querySelector({selector}).focus(); return 'ok'; }})()", cancellationToken);
                await PressKeyAsync(cdp, session, EnvExpander.Expand(step.Value ?? "", envLookup), cancellationToken);
                break;
        }

        // Let the page react (a click often starts a request or a route change).
        await Task.Delay(300, cancellationToken);
    }

    private static async Task WaitForSelectorAsync(
        CdpConnection cdp, string session, string selectorJson, string selectorText, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!await EvaluateBoolAsync(cdp, session, $"document.querySelector({selectorJson}) !== null", cancellationToken))
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException($"The element '{selectorText}' did not appear in time.");
            }

            await Task.Delay(100, cancellationToken);
        }
    }

    private static async Task PressKeyAsync(CdpConnection cdp, string session, string key, CancellationToken cancellationToken)
    {
        var (name, code, virtualKey, text) = key switch
        {
            "Enter" => ("Enter", "Enter", 13, "\r"),
            "Tab" => ("Tab", "Tab", 9, null),
            "Escape" => ("Escape", "Escape", 27, null),
            "ArrowDown" => ("ArrowDown", "ArrowDown", 40, null),
            "ArrowUp" => ("ArrowUp", "ArrowUp", 38, null),
            "ArrowLeft" => ("ArrowLeft", "ArrowLeft", 37, null),
            "ArrowRight" => ("ArrowRight", "ArrowRight", 39, null),
            "Space" or " " => (" ", "Space", 32, " "),
            { Length: 1 } => (key, "Key" + key.ToUpperInvariant(), (int)char.ToUpperInvariant(key[0]), key),
            _ => throw new InvalidOperationException($"The key '{key}' is not supported. Use Enter, Tab, Escape, an arrow key, Space or one character."),
        };

        var down = new Dictionary<string, object?>
        {
            ["type"] = text is null ? "rawKeyDown" : "keyDown",
            ["key"] = name,
            ["code"] = code,
            ["windowsVirtualKeyCode"] = virtualKey,
        };
        if (text is not null)
        {
            down["text"] = text;
        }

        await cdp.SendAsync("Input.dispatchKeyEvent", down, session, cancellationToken);
        await cdp.SendAsync("Input.dispatchKeyEvent",
            new { type = "keyUp", key = name, code, windowsVirtualKeyCode = virtualKey }, session, cancellationToken);
    }

    /// <summary>Waits until the document is complete and then a short pause for late rendering. Single page apps need it.</summary>
    private static async Task SettleAsync(CdpConnection cdp, string session, TimeSpan timeout, int settleMs, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!await EvaluateBoolAsync(cdp, session, "document.readyState === 'complete'", cancellationToken) && DateTime.UtcNow < deadline)
        {
            await Task.Delay(100, cancellationToken);
        }

        if (settleMs > 0)
        {
            await Task.Delay(settleMs, cancellationToken);
        }
    }

    private static async Task<string> EvaluateAsync(CdpConnection cdp, string session, string expression, CancellationToken cancellationToken)
    {
        var response = await cdp.SendAsync(
            "Runtime.evaluate",
            new { expression, awaitPromise = true, returnByValue = true },
            session,
            cancellationToken);

        if (response.TryGetProperty("exceptionDetails", out var details))
        {
            var description = details.TryGetProperty("exception", out var exception) && exception.TryGetProperty("description", out var text)
                ? text.GetString()
                : details.TryGetProperty("text", out var fallback) ? fallback.GetString() : "unknown error";
            throw new InvalidOperationException($"Script error in the page: {FirstLine(description ?? "unknown error")}");
        }

        var result = response.GetProperty("result");
        return result.TryGetProperty("value", out var value) ? value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : value.GetRawText() : "";
    }

    private static async Task<bool> EvaluateBoolAsync(CdpConnection cdp, string session, string expression, CancellationToken cancellationToken) =>
        await EvaluateAsync(cdp, session, expression, cancellationToken) == "true";

    private static string AxeExpression(IEnumerable<string> tags)
    {
        var tagList = JsonSerializer.Serialize(tags);
        return $$"""
            (async () => {
              const flat = target => Array.isArray(target) ? target.map(flat).join(' >> ') : String(target);
              const shape = rule => ({
                id: rule.id, impact: rule.impact, tags: rule.tags, description: rule.description, help: rule.help, helpUrl: rule.helpUrl,
                nodes: rule.nodes.map(node => ({ target: flat(node.target), html: (node.html || '').slice(0, 600), failureSummary: node.failureSummary || '' }))
              });
              const result = await axe.run(document, { runOnly: { type: 'tag', values: {{tagList}} }, resultTypes: ['violations', 'incomplete'] });
              return JSON.stringify({ version: axe.version, violations: result.violations.map(shape), incomplete: result.incomplete.map(shape) });
            })()
            """;
    }

    private static string LoadAxe()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("axe.min.js")
                           ?? throw new InvalidOperationException("The embedded axe-core script is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static RawRule ToRaw(AxeRuleDto rule) => new(
        rule.Id,
        rule.Impact,
        rule.Help ?? "",
        rule.Description ?? "",
        rule.HelpUrl ?? "",
        rule.Tags ?? new List<string>(),
        (rule.Nodes ?? new List<AxeNodeDto>()).Select(node => new RawNode(node.Target ?? "", node.Html ?? "", node.FailureSummary ?? "")).ToList());

    private static PageScan Failed(string name, string url, string message) =>
        new(name, url, message, null, Array.Empty<RawRule>(), Array.Empty<RawRule>());

    private static string FirstLine(string text) => text.Split('\n', 2)[0].Trim();

    private sealed class AxePayload
    {
        public string? Version { get; set; }

        public List<AxeRuleDto> Violations { get; set; } = new();

        public List<AxeRuleDto> Incomplete { get; set; } = new();
    }

    private sealed class AxeRuleDto
    {
        public string Id { get; set; } = "";

        public string? Impact { get; set; }

        public List<string>? Tags { get; set; }

        public string? Description { get; set; }

        public string? Help { get; set; }

        public string? HelpUrl { get; set; }

        public List<AxeNodeDto>? Nodes { get; set; }
    }

    private sealed class AxeNodeDto
    {
        public string? Target { get; set; }

        public string? Html { get; set; }

        public string? FailureSummary { get; set; }
    }
}
