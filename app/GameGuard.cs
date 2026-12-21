using System.Diagnostics;

namespace AkiDropWin;

/// <summary>
/// Riot Vanguard blocks its games over Wi-Fi drivers it does not know (Riot's help page
/// "VAN: Incompatible OEM Driver"). AkiDrop's is one of those, so while such a game runs
/// the card goes back to Intel's driver.
/// </summary>
internal static class GameGuard
{
    private static readonly HashSet<string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        "vgc", "VALORANT", "VALORANT-Win64-Shipping", "LeagueClient", "LeagueClientUx", "League of Legends",
    };

    public static bool GameRunning()
    {
        bool found = false;
        foreach (var p in Process.GetProcesses())
        {
            using (p) found |= Names.Contains(p.ProcessName);
        }
        return found;
    }
}
