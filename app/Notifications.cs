using System.Security.Cryptography;
using System.Xml;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;

namespace AkiDropWin;

/// <summary>
/// Windows notifications: questions to answer, receiving progress, and finished transfers,
/// which stay in the Notification Center. Without them (switched off in Windows' settings)
/// the popup shows everything instead.
///
/// Every click opens an akidrop: link rather than Windows' notification COM activation: that
/// started a second process inside the package's container, and when it went away Windows took
/// the running app down with it. A link starts the app normally, as the Share window does, and
/// the second instance hands it to the running one.
/// </summary>
internal static class Notifications
{
    private const string AskGroup = "ask", TransferGroup = "transfer";
    private static bool _registered;
    // Toast arguments only carry an id: what a button opens is looked up here, so a crafted
    // activation can't make AkiDrop open a path it didn't receive itself.
    private static readonly Dictionary<string, string> Opens = [];
    private static readonly Dictionary<string, (uint Seq, DateTime At)> Progressed = [];
    /// <summary>New each run: a link without it is ignored, so a web page can't answer for the user.</summary>
    private static readonly string Key = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));

    /// <summary>A button or the notification itself was clicked; runs on a background thread.</summary>
    public static event Action<IDictionary<string, string>>? Invoked;

    public static void Register()
    {
        try
        {
            var m = AppNotificationManager.Default;
            m.NotificationInvoked += (_, a) =>
            {
                AppLog.Write($"notification clicked: {string.Join(", ", a.Arguments.Select(p => $"{p.Key}={p.Value}"))}");
                Invoked?.Invoke(a.Arguments);
            };
            m.Register();
            _registered = true;
            // Earlier runs' buttons carry an old key (or COM activation): they would do nothing.
            _ = m.RemoveAllAsync();
        }
        catch (Exception ex) { AppLog.Write($"notifications unavailable: {ex.Message}"); }
    }

    public static void Unregister()
    {
        if (_registered) try { AppNotificationManager.Default.Unregister(); } catch (Exception) { }
    }

    /// <summary>Checked each time: the user can switch them off in Windows' settings.</summary>
    public static bool On
    {
        get
        {
            try { return _registered && AppNotificationManager.Default.Setting == AppNotificationSetting.Enabled; }
            catch (Exception) { return false; }
        }
    }

    public static void Ask(Ask ask, bool silent) => Show(Linked(Quiet(new AppNotificationBuilder(), silent)
        .SetScenario(AppNotificationScenario.Reminder) // stays up until answered
        .AddArgument("ask", ask.Id)
        .AddText(ask.Sender)
        .AddText($"wants to send {ask.What}")
        .AddButton(new AppNotificationButton("Accept").AddArgument("ask", ask.Id).AddArgument("do", "accept"))
        .AddButton(new AppNotificationButton("Decline").AddArgument("ask", ask.Id).AddArgument("do", "decline"))
        .AddButton(new AppNotificationButton("Always accept").AddArgument("ask", ask.Id).AddArgument("do", "always"))
        .SetTag(Tag(ask.Id)).SetGroup(AskGroup),
        Link("ask", ask.Id), Link("ask", ask.Id, "accept"), Link("ask", ask.Id, "decline"), Link("ask", ask.Id, "always")));

    public static void CloseAsk(string id) => Remove(id, AskGroup);

    public static void Receiving(Transfer t)
    {
        var b = new AppNotificationBuilder()
            .AddArgument("open", "popup")
            .AddText($"Receiving from {t.Who}")
            .AddProgressBar(new AppNotificationProgressBar().BindValue().BindValueStringOverride().BindStatus())
            .MuteAudio()
            .SetTag(Tag(t.Id)).SetGroup(TransferGroup);
        var n = Linked(b, Link("open"));
        n.Progress = Data(t, 1);
        Progressed[t.Id] = (1, DateTime.UtcNow);
        Show(n);
    }

    /// <summary>At most twice a second: each update is a call into Windows.</summary>
    public static void Progress(Transfer t)
    {
        if (!Progressed.TryGetValue(t.Id, out var p) || (DateTime.UtcNow - p.At).TotalMilliseconds < 500) return;
        Progressed[t.Id] = (p.Seq + 1, DateTime.UtcNow);
        try { _ = AppNotificationManager.Default.UpdateAsync(Data(t, p.Seq + 1), Tag(t.Id), TransferGroup); }
        catch (Exception ex) { AppLog.Write($"notification update: {ex.Message}"); }
    }

    /// <summary>Replaces the progress one, and stays in the Notification Center.</summary>
    public static void Finished(Transfer t, bool ok, bool silent)
    {
        Progressed.Remove(t.Id);
        string head = (t.Sending, ok) switch
        {
            (true, true) => $"Sent to {t.Who}",
            (true, false) => $"Not sent to {t.Who}",
            (false, true) => $"Received from {t.Who}",
            _ => $"Not received from {t.Who}",
        };
        string body = !t.Sending ? t.Detail : ok ? t.What : $"{t.What}: {t.Detail}";
        var b = new AppNotificationBuilder().AddText(head).AddText(body);
        if (!t.Sending) b.SetTag(Tag(t.Id)).SetGroup(TransferGroup);
        Quiet(b, silent || t.Sending || !ok); // sending is always silent
        if (ok && t.Open is { } open)
        {
            Opens[t.Id] = open;
            bool link = DropModel.IsWebLink(open);
            b.AddArgument("transfer", t.Id);
            b.AddButton(new AppNotificationButton(link ? "Open link" : "Show in folder").AddArgument("transfer", t.Id));
            Show(Linked(b, Link("transfer", t.Id), Link("transfer", t.Id)));
        }
        else Show(Linked(b, Link("open")));
    }

    private static string Link(string what, string? id = null, string? act = null) =>
        $"akidrop:{what}?key={Key}" + (id is null ? "" : $"&id={Uri.EscapeDataString(id)}") + (act is null ? "" : $"&do={act}");

    /// <summary>
    /// The notification with the notification and each button (in order) opening a link. Tag and
    /// group aren't part of the XML, so they are carried over.
    /// </summary>
    private static AppNotification Linked(AppNotificationBuilder b, string body, params string[] buttons)
    {
        var built = b.BuildNotification();
        var doc = new XmlDocument();
        doc.LoadXml(built.Payload);
        var toast = doc.DocumentElement!;
        toast.SetAttribute("activationType", "protocol");
        toast.SetAttribute("launch", body);
        var actions = doc.SelectNodes("/toast/actions/action")!;
        if (actions.Count != buttons.Length) throw new InvalidOperationException("a button without a link");
        for (int i = 0; i < actions.Count; i++)
        {
            var a = (XmlElement)actions[i]!;
            a.SetAttribute("activationType", "protocol");
            a.SetAttribute("arguments", buttons[i]);
        }
        return new AppNotification(doc.OuterXml) { Tag = built.Tag, Group = built.Group };
    }

    /// <summary>A clicked akidrop: link as the arguments the app acts on; null without this run's key.</summary>
    public static Dictionary<string, string>? Parse(string link)
    {
        if (!Uri.TryCreate(link, UriKind.Absolute, out var uri) || uri.Scheme != "akidrop") return null;
        var q = uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Split('=', 2)).Where(p => p.Length == 2)
            .GroupBy(p => p[0]).ToDictionary(g => g.Key, g => Uri.UnescapeDataString(g.First()[1]));
        if (!q.TryGetValue("key", out var key)
            || !CryptographicOperations.FixedTimeEquals(System.Text.Encoding.ASCII.GetBytes(key), System.Text.Encoding.ASCII.GetBytes(Key)))
            return null;
        string what = uri.AbsolutePath.Trim('/');
        var args = new Dictionary<string, string>();
        if (what is "ask" or "transfer" && q.TryGetValue("id", out var id)) args[what] = id;
        if (what == "ask" && q.TryGetValue("do", out var act) && act is "accept" or "decline" or "always") args["do"] = act;
        return args;
    }

    /// <summary>What a received transfer's notification opens, if this run received it.</summary>
    public static string? OpenFor(string id) => Opens.GetValueOrDefault(id);

    private static AppNotificationBuilder Quiet(AppNotificationBuilder b, bool silent) => silent ? b.MuteAudio() : b;

    private static AppNotificationProgressData Data(Transfer t, uint seq) => new(seq)
    {
        Value = t.Waiting ? 0 : Math.Clamp(t.Percent / 100, 0, 1),
        ValueStringOverride = t.Detail,
        Status = "Receiving",
    };

    private static void Show(AppNotification n)
    {
        if (!On) return;
        try { AppNotificationManager.Default.Show(n); }
        catch (Exception ex) { AppLog.Write($"notification: {ex.Message}"); }
    }

    private static void Remove(string id, string group)
    {
        if (!_registered) return;
        try { _ = AppNotificationManager.Default.RemoveByTagAndGroupAsync(Tag(id), group); }
        catch (Exception ex) { AppLog.Write($"notification remove: {ex.Message}"); }
    }

    /// <summary>Tags are limited to 64 characters; engine ids are UUIDs.</summary>
    private static string Tag(string id) => id.Length <= 64 ? id : id[..64];
}
