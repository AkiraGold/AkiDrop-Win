using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.System;

namespace AkiDropWin;

/// <summary>Borderless tray popup; dismissal hides, never quits.</summary>
public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"));
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
            presenter.IsAlwaysOnTop = true;
        }
        ApplyPopupChrome();
        RootFrame.Navigate(typeof(MainPage));
        // Windows puts the frame back when the window is activated.
        Activated += (_, _) => ApplyPopupChrome();
        RootFrame.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Escape) ((App)Application.Current).HidePopup();
        };
    }

    /// <summary>No title bar, no border, no taskbar or Alt-Tab entry.</summary>
    internal void ApplyPopupChrome()
    {
        if (AppWindow.Presenter is OverlappedPresenter presenter) presenter.SetBorderAndTitleBar(false, false);
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        SetWindowLongPtr(hwnd, -20, (IntPtr)(GetWindowLongPtr(hwnd, -20) | 0x80)); // GWL_EXSTYLE |= WS_EX_TOOLWINDOW
        SetWindowLongPtr(hwnd, -16, (IntPtr)(GetWindowLongPtr(hwnd, -16) & ~0x00CF0000L)); // GWL_STYLE without the frame
        uint none = 0xFFFFFFFE; // DWMWA_COLOR_NONE
        DwmSetWindowAttribute(hwnd, 34, ref none, sizeof(uint)); // DWMWA_BORDER_COLOR
        SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0004 | 0x0020); // NOSIZE|NOMOVE|NOZORDER|FRAMECHANGED
        var margins = new WinMargins { Left = -1, Right = -1, Top = -1, Bottom = -1 };
        DwmExtendFrameIntoClientArea(hwnd, ref margins);
    }

    internal double MeasureContentHeight() => (RootFrame.Content as MainPage)?.MeasurePopupHeight() ?? 400;

    [StructLayout(LayoutKind.Sequential)]
    private struct WinMargins
    {
        public int Left;
        public int Right;
        public int Top;
        public int Bottom;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, uint attribute, ref uint pvAttribute, uint cbAttribute);

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref WinMargins margins);

    [DllImport("user32.dll")]
    private static extern long GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern long SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
}
