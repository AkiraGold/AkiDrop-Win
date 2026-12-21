#if DEBUG
using System.Diagnostics;
using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace AkiDropWin;

/// <summary>
/// The whole app without a radio: a second engine on ::1 plays the iPhone.
/// AKIDROP_TEST=folder AKIDROP_DATA=folder\data
/// AKIDROP_ENGINE_ARGS="--loopback --port 8775 --peer [::1]:8776"
/// Writes result.txt and pictures of its own window to the folder.
/// </summary>
internal static class LoopbackTest
{
    private static readonly StringBuilder Log = new();
    private static readonly List<string> PhoneSaid = [];
    private static bool _failed;

    public static async Task Run(DropModel model, Window window, string dir)
    {
        Process? phone = null;
        try
        {
            string inbox = Directory.CreateDirectory(Path.Combine(dir, "inbox")).FullName;
            string phoneBox = Directory.CreateDirectory(Path.Combine(dir, "phone")).FullName;
            string big = Path.Combine(dir, "Holiday video.mov"), photo = Path.Combine(dir, "IMG_0042.HEIC");
            var random = new byte[60_000_000];
            Random.Shared.NextBytes(random);
            File.WriteAllBytes(big, random);
            File.WriteAllBytes(photo, random[..3_000_000]);

            await Shot(window, dir, "1-off");
            model.SetIdentity("Test PC", inbox);
            model.Settings.On = true;
            model.Apply();
            phone = Phone(dir, phoneBox);
            await Until("phone shows up", () => model.Peers.Any(p => p.Name == "Akira\u2019s iPhone"));
            await Shot(window, dir, "2-nearby");

            model.AddPending([big]);
            await Shot(window, dir, "3-picked");
            model.SendTo(model.Peers[0]);
            var sent = model.Transfers[0];
            await Until("sending started", () => sent.Percent > 0 || !sent.Active);
            await Shot(window, dir, "4-sending");
            await Until("sent", () => sent.Detail == "Sent");
            Check("sent file is identical", Same(big, Path.Combine(phoneBox, Path.GetFileName(big))));

            // The phone finds the PC under a name it chose itself.
            Say(phone, """{"do":"look","on":true}""");
            await Until("PC shows up on the phone", () => PhoneSees() is not null);
            SendFromPhone(phone, "p1", photo);
            await Until("asked", () => model.Asks.Count == 1);
            Check("ask text", model.Asks[0].Title == "Akira\u2019s iPhone wants to send IMG_0042.HEIC (3.0 MB)", model.Asks[0].Title);
            Check("nothing saved before the answer", Directory.GetFiles(inbox).Length == 0);
            await Shot(window, dir, "5-asked");
            model.Asks[0].Always = true;
            model.Answer(model.Asks[0], true);
            await Until("stored", () => File.Exists(Path.Combine(inbox, "IMG_0042.HEIC")) && !model.Transfers[0].Active);
            Check("received file is identical", Same(photo, Path.Combine(inbox, "IMG_0042.HEIC")));
            Check("marked as from elsewhere", File.Exists(Path.Combine(inbox, "IMG_0042.HEIC") + ":Zone.Identifier"));
            await Shot(window, dir, "6-received");

            model.Settings.Receive = ReceiveFrom.Allowed;
            model.Apply();
            SendFromPhone(phone, "p2", photo);
            await Until("allowed device needs no answer", () => Directory.GetFiles(inbox).Length == 2);

            model.Settings.Allowed.Clear();
            model.Apply();
            SendFromPhone(phone, "p3", photo);
            await Until("others are declined", () => PhoneState("p3") == "declined");
            Check("nothing saved", Directory.GetFiles(inbox).Length == 2);

            model.Settings.Receive = ReceiveFrom.Everyone;
            model.Apply();
            SendFromPhone(phone, "p4", photo);
            await Until("asked again", () => model.Asks.Count == 1);
            model.Answer(model.Asks[0], false);
            await Until("declined", () => PhoneState("p4") == "declined" && model.Asks.Count == 0);

            model.Settings.Receive = ReceiveFrom.Nobody;
            model.Apply();
            await Task.Delay(2500);
            SendFromPhone(phone, "p5", photo);
            await Task.Delay(4000);
            Check("hidden PC is never asked", PhoneState("p5") is "asking" or "failed" && model.Asks.Count == 0, PhoneState("p5") ?? "");
            Say(phone, """{"do":"cancel","id":"p5"}""");

            model.Settings.On = false;
            model.Settings.Receive = ReceiveFrom.Everyone;
            model.Settings.Allowed.Add("Akira's iPhone");
            model.Apply();
            var page = (MainPage)((Frame)((Grid)window.Content).Children[0]).Content;
            ((Expander)page.FindName("SettingsExpander")).IsExpanded = true;
            await Task.Delay(500);
            await Shot(window, dir, "7-settings");
        }
        catch (Exception ex)
        {
            _failed = true;
            Log.AppendLine($"STOPPED: {ex.Message}");
            Log.AppendLine("phone said:\n  " + string.Join("\n  ", PhoneSaid.TakeLast(12)));
            try { await Shot(window, dir, "stopped"); } catch { }
        }
        phone?.StandardInput.Close();
        Log.AppendLine(_failed ? "FAILED" : "ALL OK");
        File.WriteAllText(Path.Combine(dir, "result.txt"), Log.ToString());
        ((App)Application.Current).ExitApp();
    }

    private static Process Phone(string dir, string inbox)
    {
        var psi = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "engine", "nekodrop-airdrop.exe"))
        {
            CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8,
        };
        foreach (var a in new[] { "--name", "Akira\u2019s iPhone", "--model", "iPhone17,2", "--outdir", inbox, "--take-all", "--loopback",
                     "--port", "8776", "--peer", "[::1]:8775", "--keys", Path.Combine(dir, "phonekeys") })
            psi.ArgumentList.Add(a);
        var p = Process.Start(psi)!;
        p.OutputDataReceived += (_, e) => { if (e.Data is not null) lock (PhoneSaid) PhoneSaid.Add(e.Data); };
        p.ErrorDataReceived += (_, _) => { };
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        Say(p, """{"do":"receive","on":true}""");
        return p;
    }

    private static void Say(Process p, string line) { p.StandardInput.WriteLine(line); p.StandardInput.Flush(); }

    private static string? Said(Func<System.Text.Json.Nodes.JsonNode, bool> match, string field)
    {
        lock (PhoneSaid)
            return PhoneSaid.Select(l => System.Text.Json.Nodes.JsonNode.Parse(l)!).LastOrDefault(match)?[field]?.ToString();
    }

    private static string? PhoneSees() => Said(e => (string?)e["event"] == "peer", "id");
    private static string? PhoneState(string id) => Said(e => (string?)e["event"] == "send" && (string?)e["id"] == id, "state");

    private static void SendFromPhone(Process phone, string id, string file) =>
        Say(phone, $$"""{"do":"send","id":"{{id}}","peer":{{System.Text.Json.JsonSerializer.Serialize(PhoneSees())}},"files":[{{System.Text.Json.JsonSerializer.Serialize(file)}}]}""");

    private static bool Same(string a, string b) => File.Exists(b) && File.ReadAllBytes(a).AsSpan().SequenceEqual(File.ReadAllBytes(b));

    private static void Check(string what, bool ok, string detail = "")
    {
        _failed |= !ok;
        Log.AppendLine($"{(ok ? "ok  " : "FAIL")} {what} {(ok ? "" : detail)}");
    }

    private static async Task Until(string what, Func<bool> condition)
    {
        var clock = Stopwatch.StartNew();
        while (!condition())
        {
            if (clock.ElapsedMilliseconds > 15_000) throw new TimeoutException($"waited 15 s for: {what}");
            await Task.Delay(20);
        }
        Log.AppendLine($"ok   {what} ({clock.ElapsedMilliseconds} ms)");
    }

    private static async Task Shot(Window window, string dir, string name)
    {
        await Task.Delay(350);
        var target = new RenderTargetBitmap();
        await target.RenderAsync(window.Content);
        var pixels = (await target.GetPixelsAsync()).ToArray();
        using var stream = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, (uint)target.PixelWidth, (uint)target.PixelHeight, 96, 96, pixels);
        await encoder.FlushAsync();
        using var file = File.Create(Path.Combine(dir, name + ".png"));
        await stream.AsStreamForRead().CopyToAsync(file);
    }
}
#endif
