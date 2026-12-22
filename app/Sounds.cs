using System.Runtime.InteropServices;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace AkiDropWin;

/// <summary>
/// The sound for something coming in (sending is silent). The setting is "" for Windows'
/// own notification sound, "none", or the name of a file in %LOCALAPPDATA%\AkiDrop\Sounds.
/// Windows only plays sound files that ship inside an app's package with a notification,
/// so for a file of the user's own the notification stays silent and AkiDrop plays it.
/// </summary>
internal static class Sounds
{
    public const string Windows = "", None = "none";
    public static readonly string[] Types = [".wav", ".mp3", ".m4a", ".aac", ".flac", ".wma"];
    private const long MaxBytes = 5 << 20;
    public static readonly string Dir = Path.Combine(Settings.Dir, "Sounds");
    private static MediaPlayer? _player;
    private static CancellationTokenSource? _stop;

    public static List<string> List()
    {
        try
        {
            return [.. Directory.EnumerateFiles(Dir).Select(Path.GetFileName).OfType<string>()
                .Where(n => Types.Contains(Path.GetExtension(n).ToLowerInvariant()))
                .Order(StringComparer.OrdinalIgnoreCase)];
        }
        catch (Exception) { return []; }
    }

    /// <summary>The file a setting names, if it is one and still there. Names only, never paths.</summary>
    private static string? FileOf(string setting)
    {
        if (setting is Windows or None || Path.GetFileName(setting) != setting) return null;
        var path = Path.Combine(Dir, setting);
        return File.Exists(path) ? path : null;
    }

    /// <summary>Whether a notification for this setting should be silent: no sound, or AkiDrop plays its own.</summary>
    public static bool Silences(string setting) => setting == None || FileOf(setting) is not null;

    /// <summary>Copies a chosen file in, so it keeps working if the original moves. Returns its name.</summary>
    public static string Import(string path)
    {
        var info = new FileInfo(path);
        if (!Types.Contains(info.Extension.ToLowerInvariant())) throw new InvalidDataException($"{info.Extension} isn't a sound file AkiDrop can play.");
        if (info.Length > MaxBytes) throw new InvalidDataException("That file is over 5 MB: a notification sound should be a few seconds.");
        Directory.CreateDirectory(Dir);
        File.Copy(path, Path.Combine(Dir, info.Name), true);
        return info.Name;
    }

    /// <summary>Plays a custom sound, unless Windows is holding notifications back (a game, a presentation).</summary>
    public static void Play(string setting, bool preview = false)
    {
        if (FileOf(setting) is not { } path) return;
        if (!preview && !Accepting()) { AppLog.Write("sound skipped: Windows is holding notifications back"); return; }
        try
        {
            _stop?.Cancel();
            _player?.Dispose();
            _player = new MediaPlayer
            {
                AudioCategory = MediaPlayerAudioCategory.Alerts,
                Source = MediaSource.CreateFromUri(new Uri(path)),
            };
            _player.Play();
            // A long file is cut off: this is an alert, not music.
            var stop = _stop = new CancellationTokenSource();
            var player = _player;
            _ = Task.Delay(TimeSpan.FromSeconds(8), stop.Token).ContinueWith(_ => player.Pause(), TaskContinuationOptions.OnlyOnRanToCompletion);
        }
        catch (Exception ex) { AppLog.Write($"sound: {ex.Message}"); }
    }

    /// <summary>Windows' own alert, when there is no notification to carry Windows' sound.</summary>
    public static void Beep()
    {
        if (Accepting()) MessageBeep(0x40);
    }

    private static bool Accepting()
    {
        try { return SHQueryUserNotificationState(out int s) != 0 || s is 5 /* accepts */ or 7 /* app */; }
        catch (Exception) { return true; }
    }

    [DllImport("user32.dll")]
    private static extern bool MessageBeep(uint type);

    [DllImport("shell32.dll")]
    private static extern int SHQueryUserNotificationState(out int state);
}
