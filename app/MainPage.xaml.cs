using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.Windows.Storage.Pickers;
using Windows.Foundation;

namespace AkiDropWin;

public sealed partial class MainPage : Page
{
    private readonly App _app = (App)Application.Current;
    private readonly DropModel _model = ((App)Application.Current).Model;
    private bool _updating;

    private static readonly SolidColorBrush GrayBrush = new(Microsoft.UI.Colors.Gray);
    private static readonly SolidColorBrush OrangeBrush = new(Microsoft.UI.Colors.Orange);
    private static readonly SolidColorBrush GreenBrush = new(Microsoft.UI.Colors.Green);
    private static readonly SolidColorBrush RedBrush = new(Microsoft.UI.Colors.Red);

    public MainPage()
    {
        InitializeComponent();
        AskList.ItemsSource = _model.Asks;
        PeerList.ItemsSource = _model.Peers;
        TransferList.ItemsSource = _model.Transfers;
        VersionText.Text = $"AkiDrop Win v{App.Version}";
        _model.Changed += UpdateUI;
        SettingsExpander.Expanding += (_, _) => DispatcherQueue.TryEnqueue(_app.RefitPopup);
        SettingsExpander.Collapsed += (_, _) => DispatcherQueue.TryEnqueue(_app.RefitPopup);
        UpdateUI();
    }

    public double MeasurePopupHeight()
    {
        UpdateLayout();
        RootPanel.Measure(new Size(_app.ContentWidthDip(), double.PositiveInfinity));
        return RootPanel.DesiredSize.Height;
    }

    /// <summary>"iPhone17,2" is no name anyone knows; its first letters are.</summary>
    public static string ModelName(string model)
    {
        var name = new string([.. model.TakeWhile(char.IsLetter)]);
        return name.Length == 0 ? "Device" : name.StartsWith("Mac") || name.StartsWith("iMac") ? "Mac" : name;
    }

    private static Visibility Show(bool on) => on ? Visibility.Visible : Visibility.Collapsed;

    private void UpdateUI()
    {
        _updating = true;
        var s = _model.Settings;
        var phase = _model.Phase;
        StatusPillText.Text = _model.StatusText;
        StatusPill.Background = phase switch
        {
            Phase.Ready => GreenBrush,
            Phase.Busy => OrangeBrush,
            Phase.Error => RedBrush,
            _ => GrayBrush,
        };
        OnSwitch.IsOn = s.On;
        MessageBar.Message = _model.Message;
        MessageBar.IsOpen = _model.Message.Length > 0;
        MessageBar.Severity = phase == Phase.Error ? InfoBarSeverity.Error : InfoBarSeverity.Informational;

        AskList.Visibility = Show(_model.Asks.Count > 0);
        bool ready = phase == Phase.Ready, pending = _model.HasPending;
        SendPanel.Visibility = Show(ready || pending);
        PendingText.Text = pending ? $"Send {_model.PendingText}" : "Send files";
        ClearButton.Visibility = Show(pending);
        ChooseButton.Content = pending ? "Add" : "Choose files";
        PeerList.Visibility = Show(_model.Peers.Count > 0);
        LookingRing.IsActive = ready;
        NearbyHint.Text = !ready ? "Turn AkiDrop on to see nearby devices."
            : _model.Peers.Count == 0 ? "Looking. An iPhone shows up when its AirDrop is set to Everyone and its screen is on."
            : _model.Unwilling > 0 ? $"{_model.Unwilling} more nearby can't be reached: set their AirDrop to Everyone."
            : pending ? "Choose a device to send to." : "";
        NearbyHint.Visibility = Show(NearbyHint.Text.Length > 0);
        TransferPanel.Visibility = Show(_model.Transfers.Count > 0);

        ReceiveBox.SelectedIndex = (int)s.Receive;
        AllowedPanel.Visibility = Show(s.Allowed.Count > 0 || s.Receive == ReceiveFrom.Allowed);
        if (AllowedList.ItemsSource is not List<string> shown || !shown.SequenceEqual(s.Allowed))
            AllowedList.ItemsSource = s.Allowed.ToList();
        AllowedHint.Text = s.Allowed.Count == 0
            ? "None yet. Choose \"Everyone\", and tick \"Always accept\" when a device sends something."
            : "Recognised by name. A stranger who knows the name could copy it.";
        if (NameBox.FocusState == FocusState.Unfocused) NameBox.Text = s.Name;
        NameBox.Description = _model.Refused.Length > 0 ? $"Not saved: {_model.Refused}" : null;
        FolderText.Text = s.Folder;
        AutostartSwitch.IsOn = s.Autostart;
        _updating = false;
        DispatcherQueue.TryEnqueue(_app.RefitPopup);
    }

    private void OnSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (_updating) return;
        _model.Settings.On = OnSwitch.IsOn;
        _model.Apply();
    }

    private void Accept_Click(object sender, RoutedEventArgs e) => _model.Answer((Ask)((Button)sender).Tag, true);
    private void Decline_Click(object sender, RoutedEventArgs e) => _model.Answer((Ask)((Button)sender).Tag, false);
    private void Clear_Click(object sender, RoutedEventArgs e) => _model.ClearPending();
    private void Quit_Click(object sender, RoutedEventArgs e) => _app.ExitApp();

    private async void Choose_Click(object sender, RoutedEventArgs e) => await Choose();

    private async Task Choose()
    {
        using var _ = _app.KeepOpen();
        var picker = new FileOpenPicker(XamlRoot.ContentIslandEnvironment.AppWindowId);
        picker.FileTypeFilter.Add("*");
        var files = await picker.PickMultipleFilesAsync();
        _model.AddPending(files.Select(f => f.Path));
    }

    private async void Peer_Click(object sender, ItemClickEventArgs e)
    {
        if (!_model.HasPending) await Choose();
        _model.SendTo((Peer)e.ClickedItem);
    }

    private void TransferButton_Click(object sender, RoutedEventArgs e)
    {
        var t = (Transfer)((Button)sender).Tag;
        if (t.Active) _model.Cancel(t);
        else if (t.Open is null) { _model.Transfers.Remove(t); UpdateUI(); }
        else if (DropModel.IsWebLink(t.Open)) _ = Windows.System.Launcher.LaunchUriAsync(new Uri(t.Open));
        // Only shown in its folder, never started: it came from another device.
        else Process.Start("explorer.exe", $"/select,\"{t.Open}\"")?.Dispose();
    }

    private void ReceiveBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updating || ReceiveBox.SelectedIndex < 0) return;
        _model.Settings.Receive = (ReceiveFrom)ReceiveBox.SelectedIndex;
        _model.Apply();
    }

    private void RemoveAllowed_Click(object sender, RoutedEventArgs e)
    {
        _model.Settings.Allowed.Remove((string)((Button)sender).Tag);
        _model.Apply();
    }

    private void NameBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter) SaveName();
    }

    private void NameBox_LostFocus(object sender, RoutedEventArgs e) => SaveName();

    private void SaveName()
    {
        string name = NameBox.Text.Trim();
        if (name.Length > 0 && name != _model.Settings.Name) _model.SetIdentity(name, _model.Settings.Folder);
    }

    private async void Folder_Click(object sender, RoutedEventArgs e)
    {
        using var _ = _app.KeepOpen();
        var picker = new FolderPicker(XamlRoot.ContentIslandEnvironment.AppWindowId);
        if (await picker.PickSingleFolderAsync() is not { } folder) return;
        _model.SetIdentity(_model.Settings.Name, folder.Path);
    }

    private void AutostartSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (_updating) return;
        _model.Settings.Autostart = AutostartSwitch.IsOn;
        ShellIntegration.SetAutostart(AutostartSwitch.IsOn);
        _model.Apply();
    }
}
