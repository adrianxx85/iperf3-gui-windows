using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Navigation;
using Iperf3Gui.Core;
using Iperf3Gui.ViewModels;
using Microsoft.Win32;

namespace Iperf3Gui;

public partial class MainWindow : Window
{
    const int MaxLogChars = 400_000;
    readonly MainVm _vm = new();

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _vm;

        _vm.Client.LogLine += line => AppendLog(ClientLog, line);
        _vm.Client.LogCleared += () => ClientLog.Clear();
        _vm.Server.LogLine += line => AppendLog(ServerLog, line);
        _vm.Server.LogCleared += () => ServerLog.Clear();

        Loaded += async (_, _) =>
        {
            HostBox.Focus();
            await _vm.InitializeAsync();
        };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        DarkTitleBar.Apply(this);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_vm.AnyRunning &&
            MessageBox.Show(this, "Ein Test oder der Server läuft noch. Trotzdem beenden?", "iperf3 GUI",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            e.Cancel = true;
            return;
        }
        _vm.Shutdown();
        base.OnClosing(e);
    }

    static void AppendLog(TextBox box, string line)
    {
        var atEnd = box.VerticalOffset + box.ViewportHeight >= box.ExtentHeight - 4;
        if (box.Text.Length > MaxLogChars) box.Text = box.Text[^(MaxLogChars / 2)..];
        box.AppendText(line + Environment.NewLine);
        if (atEnd) box.ScrollToEnd();
    }

    static bool HasValidationError(DependencyObject root)
    {
        if (Validation.GetHasError(root)) return true;
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            if (HasValidationError(VisualTreeHelper.GetChild(root, i))) return true;
        }
        return false;
    }

    static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = name.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            if (Array.IndexOf(invalid, chars[i]) >= 0) chars[i] = '_';
        }
        return new string(chars);
    }

    void ShowError(string message) =>
        MessageBox.Show(this, message, "iperf3 GUI", MessageBoxButton.OK, MessageBoxImage.Warning);

    // ---------------- Client ----------------

    void ClientStart_Click(object sender, RoutedEventArgs e)
    {
        // Ausstehende Eingaben in Textfeldern übernehmen (Enter löst IsDefault aus)
        (Keyboard.FocusedElement as TextBox)?.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        if (HasValidationError(ClientForm))
        {
            ShowError("Bitte gültige Zahlenwerte in allen rot markierten Feldern eingeben.");
            return;
        }
        if (_vm.Client.Start() is string error) ShowError(error);
    }

    void ClientStop_Click(object sender, RoutedEventArgs e) => _vm.Client.Stop();

    void RecentHost_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Content: string host }) _vm.Client.Options.Host = host;
    }

    void CopyClientCommand_Click(object sender, RoutedEventArgs e) => CopyText(_vm.Client.CommandPreview);
    void CopyClientLog_Click(object sender, RoutedEventArgs e) => CopyText(ClientLog.Text);
    void ClearClientLog_Click(object sender, RoutedEventArgs e) => _vm.Client.ClearLog();

    // ---------------- Server ----------------

    void ServerStart_Click(object sender, RoutedEventArgs e)
    {
        (Keyboard.FocusedElement as TextBox)?.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        if (HasValidationError(ServerForm))
        {
            ShowError("Bitte eine gültige Portnummer eingeben.");
            return;
        }
        if (_vm.Server.Start() is string error) ShowError(error);
    }

    void ServerStop_Click(object sender, RoutedEventArgs e) => _vm.Server.Stop();
    void RefreshAddresses_Click(object sender, RoutedEventArgs e) => _vm.Server.RefreshAddresses();
    void CopyServerLog_Click(object sender, RoutedEventArgs e) => CopyText(ServerLog.Text);
    void ClearServerLog_Click(object sender, RoutedEventArgs e) => _vm.Server.ClearLog();

    async void Firewall_Click(object sender, RoutedEventArgs e)
    {
        if (await _vm.Server.AllowFirewallAsync() is string error) ShowError(error);
    }

    // ---------------- Verlauf ----------------

    void Rerun_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.History.Selected is not TestResult r) return;
        if (_vm.Client.IsRunning) { ShowError("Es läuft bereits ein Test."); return; }
        _vm.Client.Options.CopyFrom(r.Options);
        Tabs.SelectedItem = ClientTab;
        if (_vm.Client.Start() is string error) ShowError(error);
    }

    void ExportCsv_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.History.Selected is not TestResult r) return;
        var dialog = new SaveFileDialog
        {
            Filter = "CSV-Datei (*.csv)|*.csv",
            FileName = $"iperf3_{SanitizeFileName(r.Options.Host)}_{r.Timestamp.ToLocalTime():yyyy-MM-dd_HH-mm-ss}.csv",
        };
        if (dialog.ShowDialog(this) != true) return;
        try { HistoryVm.ExportCsv(r, dialog.FileName); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ShowError("Export fehlgeschlagen: " + ex.Message); }
    }

    void CopySummary_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.History.Selected is TestResult r) CopyText(HistoryVm.SummaryText(r));
    }

    void DeleteHistory_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.History.Selected is TestResult r) _vm.History.Delete(r);
    }

    void ClearHistory_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "Alle gespeicherten Testergebnisse löschen?", "iperf3 GUI",
                MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            _vm.History.Clear();
    }

    // ---------------- iperf3 ----------------

    void VersionPill_Click(object sender, RoutedEventArgs e) => Tabs.SelectedItem = IperfTab;

    async void CheckIperf_Click(object sender, RoutedEventArgs e) => await _vm.Iperf.CheckAsync(silent: false);

    async void InstallIperf_Click(object sender, RoutedEventArgs e)
    {
        if (await _vm.Iperf.InstallLatestAsync() is string error) ShowError(error);
    }

    void CancelInstall_Click(object sender, RoutedEventArgs e) => _vm.Iperf.CancelInstall();

    void OpenIperfFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.Iperf.OpenFolder() is string error) ShowError(error);
    }

    async void ChooseIperf_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "iperf3 (iperf3.exe)|iperf3.exe|Programme (*.exe)|*.exe", Title = "iperf3.exe auswählen" };
        if (dialog.ShowDialog(this) != true) return;
        if (!string.Equals(Path.GetFileName(dialog.FileName), "iperf3.exe", StringComparison.OrdinalIgnoreCase))
        {
            ShowError("Bitte eine Datei namens iperf3.exe auswählen.");
            return;
        }
        if (await _vm.Iperf.SetCustomPathAsync(dialog.FileName) is string error) ShowError(error);
    }

    async void ResetIperf_Click(object sender, RoutedEventArgs e)
    {
        if (await _vm.Iperf.SetCustomPathAsync(null) is string error) ShowError(error);
    }

    void Hyperlink_RequestNavigate(object sender, RequestNavigateEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true }); }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            ShowError("Link konnte nicht geöffnet werden: " + ex.Message);
        }
        e.Handled = true;
    }

    void CopyText(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        try { Clipboard.SetText(text); }
        catch (System.Runtime.InteropServices.COMException) { }
    }
}
