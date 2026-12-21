using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;

namespace AkiDropWin;

/// <summary>
/// The AirDrop engine, a separate program next to the app: one JSON object per line
/// each way. It ends by itself when its input closes, so it never outlives the app.
/// </summary>
internal sealed class Engine(Action<JsonObject> onEvent, Action onExit)
{
    private static readonly string Exe = Path.Combine(AppContext.BaseDirectory, "engine", "nekodrop-airdrop.exe");
    private readonly object _gate = new();
    private Process? _process;

    public static bool Installed => File.Exists(Exe);

    public void Start(string name, string folder)
    {
        var psi = new ProcessStartInfo(Exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in new[] { "--name", name, "--outdir", folder, "--keys", Path.Combine(Settings.Dir, "keys") })
            psi.ArgumentList.Add(a);
#if DEBUG
        // Trying the app without a radio: "--loopback --peer [::1]:8771"
        foreach (var a in (Environment.GetEnvironmentVariable("AKIDROP_ENGINE_ARGS") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries))
            psi.ArgumentList.Add(a);
#endif
        var p = Process.Start(psi) ?? throw new InvalidOperationException("the AirDrop engine did not start");
        lock (_gate) _process = p;
        p.ErrorDataReceived += (_, e) => { if (e.Data is not null) AppLog.Write("engine: " + e.Data); };
        p.BeginErrorReadLine();
        _ = Task.Run(() => Read(p));
    }

    private void Read(Process p)
    {
        try
        {
            while (p.StandardOutput.ReadLine() is { } line)
            {
                JsonObject? e = null;
                try { e = JsonNode.Parse(line) as JsonObject; }
                catch (System.Text.Json.JsonException) { AppLog.Write("engine sent no JSON: " + line); }
                if (e is not null) onEvent(e);
            }
        }
        catch (IOException ex) { AppLog.Write($"engine output: {ex.Message}"); }
        lock (_gate) if (_process == p) _process = null;
        p.Dispose();
        onExit();
    }

    public void Send(JsonObject command)
    {
        lock (_gate)
        {
            if (_process is null) return;
            try
            {
                _process.StandardInput.WriteLine(command.ToJsonString());
                _process.StandardInput.Flush();
            }
            catch (IOException ex) { AppLog.Write($"engine input: {ex.Message}"); }
        }
    }

    public void Stop() => Send(new() { ["do"] = "quit" });
}
