using Microsoft.Win32;

namespace AkiDropWin;

/// <summary>Per-user registry entries: Explorer's "Send with AkiDrop" and starting with Windows.</summary>
internal static class ShellIntegration
{
    private const string Verb = @"shell\AkiDrop";
    private static readonly string[] Classes = [@"Software\Classes\*", @"Software\Classes\Directory"];

    /// <summary>Run at every start, so it follows the app when its folder moves.</summary>
    public static void RegisterVerb()
    {
        string exe = Environment.ProcessPath!;
        try
        {
            foreach (var c in Classes)
            {
                using var key = Registry.CurrentUser.CreateSubKey($@"{c}\{Verb}");
                key.SetValue("", "Send with AkiDrop");
                key.SetValue("Icon", exe);
                using var command = key.CreateSubKey("command");
                command.SetValue("", $"\"{exe}\" --send \"%1\"");
            }
        }
        catch (Exception ex) { AppLog.Write($"right-click entry: {ex.Message}"); }
    }

    public static void SetAutostart(bool on)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
            if (on) key.SetValue("AkiDropWin", $"\"{Environment.ProcessPath}\"");
            else key.DeleteValue("AkiDropWin", false);
        }
        catch (Exception ex) { AppLog.Write($"autostart: {ex.Message}"); }
    }
}
