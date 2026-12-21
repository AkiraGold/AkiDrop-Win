using Windows.Management.Deployment;

namespace AkiDropWin;

/// <summary>
/// The AkiDrop package (setup\sparse) gives this exe an identity: without one Windows won't
/// list it in the Share window, and notification buttons can't reach it. Windows registers
/// packages only from the user's own desktop session, so the app does it for each user.
/// </summary>
internal static class PackageIdentity
{
    private static readonly string Msix = Path.Combine(AppContext.BaseDirectory, "package", "AkiDrop.msix");

    public static bool Has()
    {
        try { return Windows.ApplicationModel.Package.Current is not null; }
        catch (InvalidOperationException) { return false; }
    }

    /// <summary>Registers the package; true when the app should restart to run with it.</summary>
    public static async Task<bool> RegisterAsync()
    {
        if (Has() || !File.Exists(Msix)) return false;
        try
        {
            var pm = new PackageManager();
            // One left from an earlier install (another certificate) would block this one.
            foreach (var old in pm.FindPackagesForUser("").Where(p => p.Id.Name == "AkiDrop"))
            {
                AppLog.Write($"removing package {old.Id.FullName}");
                await pm.RemovePackageAsync(old.Id.FullName);
            }
            var r = await pm.AddPackageByUriAsync(new Uri(Msix),
                new AddPackageOptions { ExternalLocationUri = new Uri(AppContext.BaseDirectory) });
            if (r.ExtendedErrorCode is { HResult: not 0 } e)
            {
                AppLog.Write($"package not registered: 0x{e.HResult:X8} {r.ErrorText}");
                return false;
            }
            AppLog.Write("package registered");
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Write($"package not registered: {ex.Message}");
            return false;
        }
    }
}
