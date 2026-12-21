using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AkiDropWin;

/// <summary>
/// AkiDropService, which runs the radio. It holds the Wi-Fi card only while this
/// connection is open and the mode is "concurrent".
/// </summary>
internal sealed class ServiceClient(Action<bool> onConnected, Action<JsonObject> onEvent)
{
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _write = new(1);
    private NamedPipeClientStream? _pipe;
    private volatile bool _on;

    public void Start() => _ = Task.Run(Run);

    private async Task Run()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeClientStream(".", "akidrop", PipeDirection.InOut, PipeOptions.Asynchronous);
                await pipe.ConnectAsync(500, _stop.Token);
                _pipe = pipe;
                await SendMode();
                await Send("""{"do":"client-open"}""");
                onConnected(true);
                using var reader = new StreamReader(pipe, Encoding.UTF8);
                while (await reader.ReadLineAsync(_stop.Token) is { } line)
                {
                    try { if (JsonNode.Parse(line) is JsonObject e) onEvent(e); }
                    catch (JsonException) { AppLog.Write("service sent no JSON"); }
                }
            }
            catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException or OperationCanceledException)
            {
                if (ex is UnauthorizedAccessException) AppLog.Write($"service pipe: {ex.Message}");
            }
            _pipe = null;
            onConnected(false);
            try { await Task.Delay(2000, _stop.Token); } catch (OperationCanceledException) { }
        }
    }

    public void SetOn(bool on)
    {
        if (_on == on) return;
        _on = on;
        _ = SendMode();
    }

    private Task SendMode() => Send(_on ? """{"do":"mode","mode":"concurrent"}""" : """{"do":"mode","mode":"off"}""");

    private async Task Send(string line)
    {
        await _write.WaitAsync();
        try
        {
            if (_pipe is { IsConnected: true } p) await p.WriteAsync(Encoding.UTF8.GetBytes(line + "\n"));
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            AppLog.Write($"service pipe: {ex.Message}");
        }
        finally { _write.Release(); }
    }

    /// <summary>Gives the Wi-Fi card back to Windows.</summary>
    public void Quit()
    {
        Send("""{"do":"client-quit"}""").Wait(1000);
        _stop.Cancel();
    }
}
