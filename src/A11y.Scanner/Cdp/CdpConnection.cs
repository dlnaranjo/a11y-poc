using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text.Json;

namespace A11y.Scanner.Cdp;

/// <summary>
/// A small client for the Chrome DevTools Protocol, which every Chromium browser (Edge, Chrome) speaks over a local WebSocket.
/// It exists so the scanner needs no heavy dependency: the browser already installed on the machine is enough.
/// </summary>
internal sealed class CdpConnection : IAsyncDisposable
{
    private readonly ClientWebSocket _socket = new();
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonElement>> _pending = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonElement>> _events = new();
    private readonly CancellationTokenSource _stop = new();
    private Task? _receiver;
    private int _nextId;

    public async Task ConnectAsync(Uri uri, CancellationToken cancellationToken)
    {
        await _socket.ConnectAsync(uri, cancellationToken);
        _receiver = Task.Run(ReceiveLoopAsync);
    }

    /// <summary>Sends a command and waits for its answer. A protocol error becomes an exception.</summary>
    public async Task<JsonElement> SendAsync(string method, object? parameters = null, string? sessionId = null, CancellationToken cancellationToken = default)
    {
        var id = Interlocked.Increment(ref _nextId);
        var completion = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = completion;

        var message = new Dictionary<string, object?> { ["id"] = id, ["method"] = method };
        if (parameters is not null)
        {
            message["params"] = parameters;
        }

        if (sessionId is not null)
        {
            message["sessionId"] = sessionId;
        }

        try
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(message);
            await _socket.SendAsync(bytes, WebSocketMessageType.Text, true, cancellationToken);
            return await completion.Task.WaitAsync(cancellationToken);
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    /// <summary>Registers interest in an event before the command that causes it is sent, so the event cannot be missed.</summary>
    public Task<JsonElement> ExpectEvent(string method, string? sessionId)
    {
        var completion = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _events[EventKey(method, sessionId)] = completion;
        return completion.Task;
    }

    private static string EventKey(string method, string? sessionId) => $"{sessionId}|{method}";

    private async Task ReceiveLoopAsync()
    {
        var buffer = new byte[64 * 1024];
        using var message = new MemoryStream();
        try
        {
            while (_socket.State == WebSocketState.Open && !_stop.IsCancellationRequested)
            {
                message.SetLength(0);
                ValueWebSocketReceiveResult result;
                do
                {
                    result = await _socket.ReceiveAsync(buffer.AsMemory(), _stop.Token);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        return;
                    }

                    message.Write(buffer, 0, result.Count);
                }
                while (!result.EndOfMessage);

                using var document = JsonDocument.Parse(message.ToArray());
                Dispatch(document.RootElement.Clone());
            }
        }
        catch (Exception error) when (error is OperationCanceledException or WebSocketException or ObjectDisposedException)
        {
            // The browser closed or we are shutting down: nothing more will arrive.
        }
        finally
        {
            var closed = new InvalidOperationException("The browser connection was closed.");
            foreach (var pending in _pending.Values)
            {
                pending.TrySetException(closed);
            }

            foreach (var waiting in _events.Values)
            {
                waiting.TrySetException(closed);
            }
        }
    }

    private void Dispatch(JsonElement root)
    {
        if (root.TryGetProperty("id", out var idElement) && _pending.TryGetValue(idElement.GetInt32(), out var pending))
        {
            if (root.TryGetProperty("error", out var error))
            {
                var text = error.TryGetProperty("message", out var messageText) ? messageText.GetString() : "unknown error";
                pending.TrySetException(new InvalidOperationException($"The browser refused a command: {text}"));
            }
            else
            {
                pending.TrySetResult(root.TryGetProperty("result", out var result) ? result : default);
            }

            return;
        }

        if (root.TryGetProperty("method", out var methodElement))
        {
            var session = root.TryGetProperty("sessionId", out var sessionElement) ? sessionElement.GetString() : null;
            if (_events.TryRemove(EventKey(methodElement.GetString() ?? "", session), out var waiting))
            {
                waiting.TrySetResult(root.TryGetProperty("params", out var parameters) ? parameters : default);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        try
        {
            if (_socket.State == WebSocketState.Open)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "done", timeout.Token);
            }
        }
        catch (Exception error) when (error is OperationCanceledException or WebSocketException or ObjectDisposedException)
        {
        }

        if (_receiver is not null)
        {
            await Task.WhenAny(_receiver, Task.Delay(TimeSpan.FromSeconds(2)));
        }

        _socket.Dispose();
        _stop.Dispose();
    }
}
