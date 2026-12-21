using System.Text.Json;
using Windows.Storage;

namespace AkiDropWin;

public enum ReceiveFrom { Everyone, Allowed, Nobody }

/// <summary>%LOCALAPPDATA%\AkiDrop\settings.json</summary>
public sealed class Settings
{
    public bool On { get; set; }
    public ReceiveFrom Receive { get; set; } = ReceiveFrom.Everyone;
    public List<string> Allowed { get; set; } = [];
    public string Name { get; set; } = Environment.MachineName;
    public string Folder { get; set; } = "";
    public bool Autostart { get; set; }
    /// <summary>See <see cref="Sounds"/>: "" is Windows' sound.</summary>
    public string AskSound { get; set; } = "";
    public string ReceivedSound { get; set; } = "";

    internal static readonly string Dir =
#if DEBUG
        Environment.GetEnvironmentVariable("AKIDROP_DATA") ??
#endif
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AkiDrop");
    private static readonly string FilePath = Path.Combine(Dir, "settings.json");

    public static Settings Load()
    {
        Settings s;
        try { s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new(); }
        catch (Exception ex)
        {
            if (File.Exists(FilePath)) AppLog.Write($"settings unreadable, using defaults: {ex.Message}");
            s = new();
        }
        if (!Directory.Exists(s.Folder)) s.Folder = UserDataPaths.GetDefault().Downloads;
        return s;
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            var tmp = FilePath + ".new";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this));
            File.Move(tmp, FilePath, true);
        }
        catch (Exception ex) { AppLog.Write($"settings not saved: {ex.Message}"); }
    }

    /// <summary>iPhones write "Akira’s iPhone" with a curly apostrophe, keyboards a straight one.</summary>
    public static string Normalise(string name) =>
        name.Replace('\u2019', '\'').Replace('\u00a0', ' ').Trim();

    public bool IsAllowed(string sender) =>
        Allowed.Any(a => string.Equals(Normalise(a), Normalise(sender), StringComparison.OrdinalIgnoreCase));
}
