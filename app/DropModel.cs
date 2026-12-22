using System.Collections.ObjectModel;
using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Dispatching;

namespace AkiDropWin;

public enum Phase { Off, Busy, Ready, Error }

public sealed record Peer(string Id, string Name, string Model);

/// <summary>Someone wants to send something and waits for an answer.</summary>
public sealed partial class Ask(string id, string sender, string what) : ObservableObject
{
    public string Id => id;
    public string Sender => sender;
    public string Title => $"{sender} wants to send {what}";
    public string What => what;
    [ObservableProperty] private bool _always;
}

public sealed partial class Transfer(string id, string title) : ObservableObject
{
    public string Id => id;
    public string Title => title;
    /// <summary>One this PC sends; otherwise one it receives.</summary>
    public bool Sending { get; init; }
    /// <summary>The other device's name.</summary>
    public string Who { get; init; } = "";
    /// <summary>What is sent ("photo.jpg", "3 items").</summary>
    public string What { get; init; } = "";
    /// <summary>What "Show" opens: received files, or a link.</summary>
    public string? Open { get; set; }
    [ObservableProperty] private string _detail = "";
    [ObservableProperty] private double _percent;
    [ObservableProperty] private bool _waiting = true;
    [ObservableProperty] private bool _active = true;
    [ObservableProperty] private string _action = "Cancel";
}

/// <summary>Everything the popup shows. Lives on the UI thread.</summary>
public sealed class DropModel
{
    private readonly DispatcherQueue _ui = DispatcherQueue.GetForCurrentThread();
    private readonly Engine _engine;
    private readonly ServiceClient _service;
    private readonly DispatcherQueueTimer _gameTimer;
    private readonly Dictionary<string, (string Sender, string[] Urls)> _accepted = [];
    /// <summary>Incoming transfers whose sound has played: once each, never again on arrival.</summary>
    private readonly HashSet<string> _rang = [];
    private bool _connected, _link, _look, _stopping, _checkingGame;
    private string _radio = "off", _radioDetail = "";
    private int _sends;
    private DateTime _engineStarted;

    public Settings Settings { get; } = Settings.Load();
    public ObservableCollection<Peer> Peers { get; } = [];
    public ObservableCollection<Ask> Asks { get; } = [];
    public ObservableCollection<Transfer> Transfers { get; } = [];
    public List<string> Files { get; } = [];
    public List<string> Links { get; } = [];
    public int Unwilling { get; private set; }
    public bool GameRunning { get; private set; }
    public string EngineProblem { get; private set; } = "";
    /// <summary>Why the engine didn't take the last name or folder.</summary>
    public string Refused { get; private set; } = "";

    public event Action? Changed;
    /// <summary>Something the user should see even though the popup is closed.</summary>
    public event Action? Attention;

    public DropModel()
    {
        _engine = new(e => _ui.TryEnqueue(() => OnEngine(e)), () => _ui.TryEnqueue(OnEngineExit));
        _service = new(c => _ui.TryEnqueue(() => OnConnected(c)), e => _ui.TryEnqueue(() => OnService(e)));
        _gameTimer = _ui.CreateTimer();
        _gameTimer.Interval = TimeSpan.FromSeconds(2);
        _gameTimer.Tick += (_, _) => _ = CheckGame();
    }

    public async void Start()
    {
        await CheckGame(); // before the card is asked for
        StartEngine();
        ApplyMode(); // sent once the service connects
        _service.Start();
        _gameTimer.Start();
    }

    public void Stop()
    {
        _stopping = true;
        _gameTimer.Stop();
        CloseAsks();
        _engine.Stop();
        _service.Quit();
    }

    // ---- status ----

    public bool SetUp => _connected && Engine.Installed;

    public Phase Phase =>
        EngineProblem.Length > 0 ? Phase.Error
        : !Settings.On ? Phase.Off
        : !SetUp ? (_link ? Phase.Ready : Phase.Error)
        : GameRunning ? Phase.Busy
        : _radio == "error" ? Phase.Error
        : _radio == "on" && _link ? Phase.Ready
        : Phase.Busy;

    public string StatusText => Phase switch
    {
        Phase.Off => "Off",
        Phase.Ready => "Ready",
        Phase.Error => SetUp || EngineProblem.Length > 0 ? "Problem" : "Not set up",
        _ => GameRunning ? "Paused" : "Starting",
    };

    public string Message =>
        EngineProblem.Length > 0 ? EngineProblem
        : !Settings.On || Phase == Phase.Ready ? ""
        : !SetUp ? "AkiDrop's radio service isn't running. Run its setup, or restart the PC if you already did."
        : GameRunning ? "Paused while a Riot game is open, because Vanguard may refuse AkiDrop's Wi-Fi driver."
        : _radio != "error" ? ""
        : _radioDetail == "wifi-in-use" ? "This PC is online through Wi-Fi only. AkiDrop needs the Wi-Fi card for itself, so plug in a network cable first."
        : _radioDetail.Length > 0 ? $"The Wi-Fi card didn't start: {_radioDetail}" : "The Wi-Fi card didn't start.";

    // ---- settings ----

    public void Apply()
    {
        Settings.Save();
        ApplyMode();
        ApplyReceive();
        ApplyLook();
        Changed?.Invoke();
    }

    /// <summary>Saved once the engine has taken it ("settings").</summary>
    public void SetIdentity(string name, string folder) =>
        _engine.Send(new() { ["do"] = "set", ["name"] = name, ["folder"] = folder });

    private void ApplyMode() => _service.SetOn(Settings.On && !GameRunning);

    private void ApplyReceive() => _engine.Send(new()
    {
        ["do"] = "receive",
        ["on"] = Settings.On && Settings.Receive != ReceiveFrom.Nobody,
    });

    private async Task CheckGame()
    {
        if (_checkingGame) return;
        _checkingGame = true;
        bool running = await Task.Run(GameGuard.GameRunning);
        _checkingGame = false;
        if (running == GameRunning) return;
        AppLog.Write($"Riot game running: {running}");
        GameRunning = running;
        ApplyMode();
        Changed?.Invoke();
    }

    // ---- sending ----

    /// <summary>Nearby devices are only searched for while somebody looks at them.</summary>
    public void Look(bool on)
    {
        _look = on;
        ApplyLook();
    }

    private void ApplyLook() => _engine.Send(new() { ["do"] = "look", ["on"] = Settings.On && (_look || HasPending) });

    public bool HasPending => Files.Count + Links.Count > 0;

    public string PendingText =>
        Files.Count == 1 && Links.Count == 0 ? Path.GetFileName(Files[0].TrimEnd('\\'))
        : Files.Count == 0 && Links.Count == 1 ? Links[0]
        : $"{Files.Count + Links.Count} items";

    public void AddPending(IEnumerable<string> items)
    {
        foreach (var i in items)
        {
            if (IsWebLink(i)) { if (!Links.Contains(i)) Links.Add(i); }
            else if ((File.Exists(i) || Directory.Exists(i)) && !Files.Contains(i)) Files.Add(i);
        }
        ApplyLook();
        Changed?.Invoke();
    }

    public void ClearPending()
    {
        Files.Clear();
        Links.Clear();
        ApplyLook();
        Changed?.Invoke();
    }

    public void SendTo(Peer peer)
    {
        if (!HasPending) return;
        var t = new Transfer($"s{++_sends}", $"{PendingText} to {peer.Name}") { Detail = "Connecting", Sending = true, Who = peer.Name, What = PendingText };
        Transfers.Insert(0, t);
        _engine.Send(new()
        {
            ["do"] = "send",
            ["id"] = t.Id,
            ["peer"] = peer.Id,
            ["files"] = new JsonArray([.. Files.Select(f => JsonValue.Create(f))]),
            ["urls"] = new JsonArray([.. Links.Select(l => JsonValue.Create(l))]),
        });
        ClearPending();
    }

    public void Cancel(Transfer t) => _engine.Send(new() { ["do"] = "cancel", ["id"] = t.Id });

    // ---- receiving ----

    public void Answer(Ask ask, bool accept)
    {
        if (accept && ask.Always && !Settings.IsAllowed(ask.Sender))
        {
            Settings.Allowed.Add(Settings.Normalise(ask.Sender));
            Settings.Save();
        }
        Reply(ask.Id, accept);
        if (!accept) _rang.Remove(ask.Id);
        Asks.Remove(ask);
        Notifications.CloseAsk(ask.Id);
        Changed?.Invoke();
    }

    private void Reply(string id, bool accept) =>
        _engine.Send(new() { ["do"] = "answer", ["id"] = id, ["accept"] = accept });

    // ---- the two programs ----

    private void StartEngine()
    {
        if (!Engine.Installed) return;
        _engineStarted = DateTime.UtcNow;
        try { _engine.Start(Settings.Name, Settings.Folder); }
        catch (Exception ex)
        {
            EngineProblem = $"AirDrop couldn't start: {ex.Message}";
            Changed?.Invoke();
        }
    }

    private async void OnEngineExit()
    {
        if (_stopping) return;
        AppLog.Write("engine ended");
        _link = false;
        Peers.Clear();
        CloseAsks();
        foreach (var t in Transfers.Where(t => t.Active).ToList()) Finish(t, "Failed: AirDrop restarted");
        Changed?.Invoke();
        // One that ends at once would end again; a minute is enough to not busy the PC.
        await Task.Delay(DateTime.UtcNow - _engineStarted < TimeSpan.FromSeconds(10) ? 60_000 : 2_000);
        if (!_stopping) StartEngine();
    }

    private void OnConnected(bool connected)
    {
        if (_connected == connected) return;
        _connected = connected;
        if (!connected) _radio = "off";
        Changed?.Invoke();
    }

    private void OnService(JsonObject e)
    {
        if (Str(e, "event") != "state") return;
        var (radio, detail) = (Str(e, "radio"), Str(e, "detail"));
        if (radio == _radio && detail == _radioDetail) return;
        AppLog.Write($"radio {radio} {detail}");
        (_radio, _radioDetail) = (radio, detail);
        Changed?.Invoke();
    }

    private void OnEngine(JsonObject e)
    {
        string id = Str(e, "id");
        switch (Str(e, "event"))
        {
            case "ready":
                EngineProblem = "";
                ApplyReceive();
                ApplyLook();
                break;
            case "link":
                _link = (bool?)e["up"] == true;
                if (!_link) Peers.Clear();
                break;
            case "fatal":
                EngineProblem = $"AirDrop couldn't start: {Str(e, "detail")}";
                break;
            case "settings":
                Refused = string.Join(" ", (e["refused"] as JsonObject ?? []).Select(r => r.Value?.ToString()));
                (Settings.Name, Settings.Folder) = (Str(e, "name"), Str(e, "folder"));
                Settings.Save();
                break;
            case "receiving":
                AppLog.Write($"receiving: {e.ToJsonString()}");
                break;
            case "error":
                AppLog.Write($"engine: {Str(e, "reason")}");
                break;
            case "peer":
                var peer = new Peer(id, Str(e, "name"), Str(e, "model"));
                int at = IndexOf(Peers, p => p.Id == id);
                if (at < 0) Peers.Add(peer);
                else if (Peers[at] != peer) Peers[at] = peer;
                break;
            case "peer_gone":
                if (IndexOf(Peers, p => p.Id == id) is >= 0 and var gone) Peers.RemoveAt(gone);
                break;
            case "unwilling":
                Unwilling = (int?)e["count"] ?? 0;
                break;
            case "asked":
                OnAsked(id, e);
                break;
            case "answered":
                if (IndexOf(Asks, a => a.Id == id) is >= 0 and var answered) Asks.RemoveAt(answered);
                Notifications.CloseAsk(id);
                if (Str(e, "how") != "accepted") { _accepted.Remove(id); _rang.Remove(id); }
                break;
            case "incoming":
                var incoming = Incoming(id);
                Progress(incoming, e);
                Notifications.Progress(incoming);
                break;
            case "stored":
                OnStored(id, e);
                break;
            case "lost":
                if (_accepted.ContainsKey(id) || Transfers.Any(t => t.Id == id))
                    Finish(Incoming(id), $"Failed: {Str(e, "reason")}");
                break;
            case "send":
                OnSend(id, e);
                break;
            default:
                return;
        }
        Changed?.Invoke();
    }

    private void OnAsked(string id, JsonObject e)
    {
        string sender = Clean(Str(e, "sender"));
        if (sender.Length == 0) sender = "An unnamed device";
        var urls = Strings(e["urls"]);
        var names = (e["files"] as JsonArray ?? []).OfType<JsonObject>().Select(f => Clean(Str(f, "name"))).ToList();
        string what = names.Count == 0 && urls.Length == 1 ? $"a link: {Clean(urls[0])}"
            : names.Count == 1 && urls.Length == 0 ? names[0]
            : $"{names.Count + urls.Length} items";
        if ((long?)e["total"] is > 0 and var total) what += $" ({Size(total)})";

        _accepted[id] = (sender, urls);
        bool allowed = Settings.IsAllowed(sender);
        if (allowed || Settings.Receive == ReceiveFrom.Allowed)
        {
            AppLog.Write(allowed ? "accepted, always allowed" : "declined, not an allowed device");
            Reply(id, allowed);
            return;
        }
        var ask = new Ask(id, sender, what);
        Asks.Add(ask);
        bool ring = Ring(id);
        if (Notifications.On) Notifications.Ask(ask, silent: !ring || Sounds.Silences(Settings.ReceivedSound));
        else Attention?.Invoke();
    }

    /// <summary>
    /// The incoming sound, once per transfer: when it asks, or when it arrives if nothing asked
    /// (a device that's always accepted). Sending never makes a sound. Returns whether this is the
    /// moment, so a notification carrying Windows' own sound knows to play it.
    /// </summary>
    private bool Ring(string id)
    {
        if (!_rang.Add(id)) return false;
        var sound = Settings.ReceivedSound;
        if (Sounds.Silences(sound)) Sounds.Play(sound); // AkiDrop's own file, or nothing
        else if (!Notifications.On) Sounds.Beep();      // Windows' sound, with no notification to carry it
        return true;
    }

    private void OnStored(string id, JsonObject e)
    {
        var t = Incoming(id);
        var names = Strings(e["names"]);
        var urls = _accepted.TryGetValue(id, out var a) ? a.Urls : [];
        t.Open = urls.Length == 1 && IsWebLink(urls[0]) ? urls[0]
            : names.Length > 0 ? Path.Combine(Str(e, "folder"), names[0]) : Str(e, "folder");
        t.Percent = 100;
        _accepted.Remove(id);
        bool shown = Notifications.On;
        bool ring = Ring(id);
        Finish(t, names.Length == 1 ? Clean(names[0]) : $"{names.Length} items", IsWebLink(t.Open) ? "Open" : "Show", ok: true, ring: ring);
        if (!shown) Attention?.Invoke();
    }

    private void OnSend(string id, JsonObject e)
    {
        if (Transfers.FirstOrDefault(t => t.Id == id) is not { } t) return;
        switch (Str(e, "state"))
        {
            case "asking":
                t.Detail = "Waiting for an answer";
                break;
            case "sending":
                Progress(t, e);
                break;
            case "finishing":
                (t.Detail, t.Waiting) = ("Finishing", true);
                break;
            case "sent":
                t.Percent = 100;
                Finish(t, "Sent", ok: true);
                break;
            case "declined" or "refused":
                Finish(t, "Declined");
                break;
            case "cancelled":
                Finish(t, "Cancelled");
                break;
            case "failed":
                AppLog.Write($"send failed: {Str(e, "reason")} {Str(e, "detail")}");
                Finish(t, Str(e, "reason") switch
                {
                    "gone" => "Failed: the device is no longer nearby",
                    "unreachable" => "Failed: the device can't be reached",
                    "no_answer" => "Failed: no answer",
                    "stalled" => "Failed: the connection stalled",
                    "receiver_changed" => "Failed: another device answered",
                    _ => "Failed: the connection broke",
                });
                break;
        }
    }

    private Transfer Incoming(string id)
    {
        if (Transfers.FirstOrDefault(t => t.Id == id) is { } known) return known;
        string from = _accepted.TryGetValue(id, out var a) ? a.Sender : "a device";
        var t = new Transfer(id, $"From {from}") { Who = from };
        Transfers.Insert(0, t);
        if (Notifications.On) Notifications.Receiving(t);
        return t;
    }

    private static void Progress(Transfer t, JsonObject e)
    {
        long done = (long?)e["done"] ?? 0, total = (long?)e["total"] ?? 0;
        t.Waiting = total <= 0;
        t.Percent = total > 0 ? 100.0 * done / total : 0;
        t.Detail = total > 0 ? $"{Size(done)} of {Size(total)}" : Size(done);
    }

    /// <summary>
    /// A finished transfer leaves the popup and goes to the Notification Center. Only with
    /// notifications switched off does the popup keep the last few.
    /// </summary>
    private void Finish(Transfer t, string detail, string action = "Clear", bool ok = false, bool ring = false)
    {
        (t.Detail, t.Action, t.Waiting, t.Active) = (detail, action, false, false);
        _rang.Remove(t.Id);
        if (Notifications.On)
        {
            if (detail != "Cancelled") Notifications.Finished(t, ok, silent: !ring || Sounds.Silences(Settings.ReceivedSound));
            Transfers.Remove(t);
            return;
        }
        while (Transfers.Count(x => !x.Active) > 5) Transfers.Remove(Transfers.Last(x => !x.Active));
    }

    private void CloseAsks()
    {
        foreach (var a in Asks) Notifications.CloseAsk(a.Id);
        Asks.Clear();
    }

    /// <summary>Opens a received link, or shows a received file in its folder; never starts a file.</summary>
    public static void Reveal(string open)
    {
        if (IsWebLink(open)) _ = Windows.System.Launcher.LaunchUriAsync(new Uri(open));
        else if (File.Exists(open) || Directory.Exists(open))
            System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{open}\"")?.Dispose();
    }

    private static int IndexOf<T>(ObservableCollection<T> list, Predicate<T> match)
    {
        for (int i = 0; i < list.Count; i++) if (match(list[i])) return i;
        return -1;
    }

    private static string Str(JsonObject o, string key) => o[key] is JsonValue v && v.TryGetValue(out string? s) ? s : "";

    private static string[] Strings(JsonNode? n) =>
        n is JsonArray a ? [.. a.OfType<JsonValue>().Select(v => v.TryGetValue(out string? s) ? s : "").Where(s => s.Length > 0)] : [];

    internal static bool IsWebLink(string s) =>
        Uri.TryCreate(s, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps);

    /// <summary>Names come from strangers: no line breaks, no text-direction tricks, no endless lines.</summary>
    private static string Clean(string s)
    {
        s = string.Concat(s.Where(c => !char.IsControl(c) && char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format)).Trim();
        if (s.Length <= 80) return s;
        int cut = char.IsHighSurrogate(s[78]) ? 78 : 79; // never half an emoji
        return s[..cut] + "…";
    }

    private static string Size(long b) => b switch
    {
        >= 1_000_000_000 => $"{b / 1e9:0.0} GB",
        >= 1_000_000 => $"{b / 1e6:0.0} MB",
        >= 1_000 => $"{b / 1e3:0} KB",
        _ => $"{b} bytes",
    };
}
