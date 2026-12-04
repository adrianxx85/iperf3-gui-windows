using Iperf3Gui.Core;

namespace Iperf3Gui.ViewModels;

public sealed class MainVm : ObservableObject
{
    public MainVm()
    {
        Settings = AppSettings.Load();
        Iperf = new IperfVm(this);
        History = new HistoryVm();
        Client = new ClientVm(this);
        Server = new ServerVm(this);
        // Wechselt die verwendete iperf3.exe (Update, eigener Pfad), gilt ggf. eine andere Firewall-Regel
        Iperf.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(IperfVm.Install)) _ = Server.CheckFirewallAsync();
        };
    }

    public AppSettings Settings { get; }
    public IperfVm Iperf { get; }
    public HistoryVm History { get; }
    public ClientVm Client { get; }
    public ServerVm Server { get; }

    public string AppVersion => typeof(MainVm).Assembly.GetName().Version?.ToString(3) ?? "";

    public bool AnyRunning => Client.IsRunning || Server.IsRunning;

    internal void OnRunningChanged()
    {
        OnPropertyChanged(nameof(AnyRunning));
        Iperf.OnRunningChanged();
    }

    public void SaveSettings() => Settings.Save();

    public async Task InitializeAsync()
    {
        await Iperf.RefreshAsync();
        if (Iperf.Install is null) _ = Server.CheckFirewallAsync(); // sonst schon über PropertyChanged angestoßen
        if (Settings.CheckUpdatesOnStart) await Iperf.CheckAsync(silent: true);
    }

    public void Shutdown()
    {
        Iperf.CancelInstall();
        Client.Stop();
        Server.Stop();
        History.FlushSave();
        SaveSettings();
    }
}
