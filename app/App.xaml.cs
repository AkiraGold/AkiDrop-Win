using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using Windows.ApplicationModel.Activation;
using Windows.ApplicationModel.DataTransfer;

namespace AkiDropWin;

/// <summary>Tray-resident: window on demand; lives via OnExplicitShutdown until Quit.</summary>
public partial class App : Application
{
    private readonly DispatcherQueue _ui = DispatcherQueue.GetForCurrentThread();
    private TrayIcon? _tray;
    private MainWindow? _window;
    private Mutex? _mutex;
    private bool _popupVisible;
    private bool _passive; // shown by itself, not by the user
    private int _keepOpen;
    private DateTime _autoHiddenAt = DateTime.MinValue;
    private IntPtr _winEventHook;
    private DispatcherQueueTimer? _passiveTimer;

    private delegate void WinEventDelegate(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint threadId, uint eventTime);

    private static readonly WinEventDelegate WinEventProc = OnForegroundChanged;

    public DropModel Model { get; private set; } = null!;

    public App()
    {
        InitializeComponent();
        UnhandledException += (_, e) => AppLog.Write($"unhandled: {e.Exception}");
        AppDomain.CurrentDomain.UnhandledException += (_, e) => AppLog.Write($"unhandled (thread): {e.ExceptionObject}");
        AppDomain.CurrentDomain.ProcessExit += (_, _) => AppLog.Write($"process {Environment.ProcessId} exiting, code {Environment.ExitCode}");
    }

    internal static string Version { get; } =
        System.Reflection.CustomAttributeExtensions
            .GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>(typeof(App).Assembly)
            ?.InformationalVersion ?? "unknown";

    protected override async void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
    {
        _mutex = new Mutex(true, @"Local\AkiDropWin.SingleInstance", out bool first);
        AppLog.Write($"process {Environment.ProcessId} started{(first ? "" : ", another is running")}: {string.Join(' ', Environment.GetCommandLineArgs().Skip(1))}");
        Current.DispatcherShutdownMode = DispatcherShutdownMode.OnExplicitShutdown;
        var offered = await Offered();
        var link = ClickedLink();
        if (!first)
        {
            if (link is not null) TrayIcon.SendToExisting([link], TrayIcon.LinkKind);
            else if (offered.Count > 0) TrayIcon.SendToExisting(offered);
            else TrayIcon.ActivateExisting();
            Exit();
            return;
        }
#if DEBUG
        bool test = Environment.GetEnvironmentVariable("AKIDROP_TEST") is { Length: > 0 };
#else
        const bool test = false;
#endif
        // Once per user: register the package, then start again with its identity. Not while
        // something was handed over: that would be lost in the restart.
        if (!test && offered.Count == 0 && !Environment.GetCommandLineArgs().Contains("--registered")
            && await PackageIdentity.RegisterAsync())
        {
            _mutex.ReleaseMutex();
            _mutex.Dispose();
            _mutex = null;
            System.Diagnostics.Process.Start(Environment.ProcessPath!, "--registered")?.Dispose();
            Exit();
            return;
        }
        AppLog.Write($"package identity: {PackageIdentity.Has()}");
        if (link is not null) AppLog.Write("a notification from an earlier run was clicked: starting without acting on it");

        Model = new DropModel();
        Model.Attention += ShowPassively;
        try { _tray = new TrayIcon(); }
        catch (Exception ex) { AppLog.Write($"tray failed: {ex.Message}"); }
#if DEBUG
        if (Environment.GetEnvironmentVariable("AKIDROP_TEST") is { Length: > 0 } folder)
        {
            Model.Start();
            ShowPassively();
            _ = LoopbackTest.Run(Model, _window!, folder);
            return;
        }
#endif
        ShellIntegration.RegisterVerb();
        Notifications.Invoked += a => _ui.TryEnqueue(() => OnNotification(a));
        Notifications.Register();
        Model.Start();
        // Without a tray icon the window could never be opened.
        if (offered.Count > 0) Offer(offered);
        else if (_tray is null || !Model.Settings.On) ShowPopup();
    }

    /// <summary>What Explorer (--send files) or Windows' Share window started us with.</summary>
    private static async Task<List<string>> Offered()
    {
        var args = Environment.GetCommandLineArgs();
        if (args.Length > 2 && args[1] == "--send") return [.. args.Skip(2)];
        List<string> items = [];
        try
        {
            if (AppInstance.GetCurrent().GetActivatedEventArgs() is { Kind: ExtendedActivationKind.ShareTarget } a
                && a.Data is IShareTargetActivatedEventArgs { ShareOperation: { } share })
            {
                if (share.Data.Contains(StandardDataFormats.StorageItems))
                    items.AddRange((await share.Data.GetStorageItemsAsync()).Select(i => i.Path).Where(p => p.Length > 0));
                if (share.Data.Contains(StandardDataFormats.WebLink))
                    items.Add((await share.Data.GetWebLinkAsync()).AbsoluteUri);
                share.ReportCompleted();
            }
        }
        catch (Exception ex) { AppLog.Write($"share: {ex.Message}"); }
        return items;
    }

    /// <summary>An akidrop: link from a notification, on the command line or as the activation.</summary>
    private static string? ClickedLink()
    {
        if (Environment.GetCommandLineArgs().Skip(1).FirstOrDefault(a => a.StartsWith("akidrop:", StringComparison.OrdinalIgnoreCase)) is { } arg)
            return arg;
        try
        {
            if (AppInstance.GetCurrent().GetActivatedEventArgs() is { Kind: ExtendedActivationKind.Protocol } a
                && a.Data is IProtocolActivatedEventArgs p)
                return p.Uri.OriginalString;
        }
        catch (Exception ex) { AppLog.Write($"activation: {ex.Message}"); }
        return null;
    }

    /// <summary>Handed over by the instance a notification click started.</summary>
    internal void OnLink(string link)
    {
        if (Notifications.Parse(link) is { } args) OnNotification(args);
        else AppLog.Write("ignored an akidrop: link without this run's key");
    }

    /// <summary>A notification's button, or the notification itself, was clicked.</summary>
    private void OnNotification(IDictionary<string, string> args)
    {
        if (args.TryGetValue("ask", out var id))
        {
            if (Model.Asks.FirstOrDefault(a => a.Id == id) is not { } ask) return; // answered already
            if (!args.TryGetValue("do", out var what)) { ShowPopup(); return; }
            if (what == "always") ask.Always = true;
            Model.Answer(ask, what != "decline");
        }
        else if (args.TryGetValue("transfer", out var t) && Notifications.OpenFor(t) is { } open) DropModel.Reveal(open);
        else ShowPopup();
    }

    /// <summary>Queues files and links, and lets the user pick who gets them.</summary>
    internal void Offer(IReadOnlyList<string> items)
    {
        Model.AddPending(items);
        if (Model.HasPending) Later(ShowPopup);
    }

    private static void Later(DispatcherQueueHandler action) => DispatcherQueue.GetForCurrentThread().TryEnqueue(action);

    /// <summary>Keeps the popup up while one of its own dialogs has the focus.</summary>
    internal IDisposable KeepOpen()
    {
        _keepOpen++;
        return new Release(() => _keepOpen--);
    }

    private sealed class Release(Action action) : IDisposable
    {
        public void Dispose() => action();
    }

    public void ShowPopup() => Show(true);

    /// <summary>Next to the tray without taking the keyboard: somebody may be typing or playing.</summary>
    private void ShowPassively()
    {
        if (!_popupVisible)
        {
            _passive = true;
            Show(false);
        }
        MessageBeep(0x40);
        _passiveTimer ??= DispatcherQueue.GetForCurrentThread().CreateTimer();
        _passiveTimer.Interval = TimeSpan.FromSeconds(10);
        _passiveTimer.IsRepeating = true;
        _passiveTimer.Tick -= HidePassive;
        _passiveTimer.Tick += HidePassive;
        _passiveTimer.Start();
    }

    private void HidePassive(DispatcherQueueTimer timer, object args)
    {
        if (_passive && Model.Asks.Count > 0) return; // still waiting for an answer
        timer.Stop();
        if (_passive) HidePopup();
    }

    private void Show(bool activate)
    {
        try
        {
            if (_window is null)
            {
                _window = new MainWindow();
                _window.Closed += (_, _) => { _window = null; _popupVisible = false; };
                _window.Activated += (_, e) =>
                {
                    if (e.WindowActivationState != WindowActivationState.Deactivated) _passive = false;
                };
            }
            PositionPopup();
            _window.AppWindow.Show(activate);
            if (activate)
            {
                _passive = false;
                _window.Activate();
                SetForegroundWindow(PopupHwnd());
            }
            _popupVisible = true;
            _autoHiddenAt = DateTime.MinValue;
            Model.Look(true);
            RefitPopup();
            if (_winEventHook == IntPtr.Zero)
            {
                _winEventHook = SetWinEventHook(3, 3, IntPtr.Zero, WinEventProc, 0, 0, 0); // EVENT_SYSTEM_FOREGROUND
            }
        }
        catch (Exception ex)
        {
            AppLog.Write($"showpopup failed: {ex.GetType().Name} 0x{ex.HResult:X8} {ex.Message}");
            _popupVisible = false;
            _window = null;
        }
    }

    internal IntPtr PopupHwnd() => _window is null ? IntPtr.Zero : WinRT.Interop.WindowNative.GetWindowHandle(_window);

    private double Dpi()
    {
        uint dpi = PopupHwnd() is var h && h != IntPtr.Zero ? GetDpiForWindow(h) : 96;
        return dpi == 0 ? 96 : dpi;
    }

    internal double ContentWidthDip()
    {
        double w = _window is null ? 0 : _window.AppWindow.ClientSize.Width * 96.0 / Dpi();
        return w > 0 ? w : 460;
    }

    private double WantedHeight()
    {
        if (_window is null) return 0;
        double border = (_window.AppWindow.Size.Height - _window.AppWindow.ClientSize.Height) * 96.0 / Dpi();
        return _window.MeasureContentHeight() + border;
    }

    private void PositionPopup()
    {
        if (_window is null) return;
        int height = Math.Clamp((int)Math.Ceiling(WantedHeight()), 200, 4000);
        var (x, y, w, h) = TrayIcon.GetPopupPlacement(460, height);
        _window.AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(x, y, w, h));
        _window.ApplyPopupChrome();
    }

    internal void RefitPopup()
    {
        if (!_popupVisible || _window is null) return;
        if (Math.Abs(_window.AppWindow.Size.Height * 96.0 / Dpi() - WantedHeight()) > 1) PositionPopup();
    }

    public void TogglePopup()
    {
        if (_popupVisible && !_passive)
        {
            HidePopup();
            return;
        }
        if ((DateTime.UtcNow - _autoHiddenAt).TotalMilliseconds < 600)
        {
            // Tray click deactivated the popup itself; don't reopen.
            _autoHiddenAt = DateTime.MinValue;
            return;
        }
        ShowPopup();
    }

    public void HidePopup()
    {
        if (_window is null) return;
        _popupVisible = _passive = false;
        _window.AppWindow.Hide();
        Model.Look(false);
    }

    private static void OnForegroundChanged(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint threadId, uint eventTime)
    {
        var app = (App)Current;
        if (!app._popupVisible || app._passive || app._keepOpen > 0) return;
        var fg = GetForegroundWindow();
        if (fg == IntPtr.Zero || fg == app.PopupHwnd()) return;
        app._autoHiddenAt = DateTime.UtcNow;
        app.HidePopup();
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr hmod, WinEventDelegate lpfn, uint idProcess, uint idThread, uint flags);

    [DllImport("user32.dll")]
    private static extern bool UnhookWinEvent(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool MessageBeep(uint type);

    public void ExitApp()
    {
        AppLog.Write("quit");
        if (_winEventHook != IntPtr.Zero)
        {
            UnhookWinEvent(_winEventHook);
            _winEventHook = IntPtr.Zero;
        }
        // Gone from the screen first: giving the card back takes a moment.
        HidePopup();
        _tray?.Dispose();
        _tray = null;
        Model.Stop();
        Notifications.Unregister();
        _window?.Close();
        Exit();
    }
}
