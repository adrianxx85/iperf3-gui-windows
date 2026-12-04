using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using Iperf3Gui.Core;

namespace Iperf3Gui.ViewModels;

public sealed class HistoryVm : ObservableObject
{
    readonly object _saveLock = new();
    Task _saveTask = Task.CompletedTask;
    TestResult? _selected;

    public HistoryVm()
    {
        Items = new ObservableCollection<TestResult>(HistoryStore.Load());
        Items.CollectionChanged += (_, _) => OnPropertyChanged(nameof(IsEmpty), nameof(HasItems));
        _selected = Items.FirstOrDefault();
    }

    public ObservableCollection<TestResult> Items { get; }
    public bool IsEmpty => Items.Count == 0;
    public bool HasItems => Items.Count > 0;

    public TestResult? Selected
    {
        get => _selected;
        set
        {
            Set(ref _selected, value);
            OnPropertyChanged(nameof(HasSelection), nameof(SelectedDuration));
        }
    }

    public bool HasSelection => Selected is not null;
    public double SelectedDuration => Selected is null ? 10 : Selected.Options.Duration + Selected.Options.Omit;

    public void Add(TestResult result)
    {
        Items.Insert(0, result);
        while (Items.Count > HistoryStore.MaxEntries) Items.RemoveAt(Items.Count - 1);
        Selected = result;
        Save();
    }

    public void Delete(TestResult result)
    {
        var index = Items.IndexOf(result);
        if (index < 0) return;
        Items.RemoveAt(index);
        Selected = Items.Count == 0 ? null : Items[Math.Min(index, Items.Count - 1)];
        Save();
    }

    public void Clear()
    {
        Items.Clear();
        Selected = null;
        Save();
    }

    void Save()
    {
        var snapshot = Items.Take(HistoryStore.MaxEntries).ToList();
        lock (_saveLock)
        {
            _saveTask = _saveTask.ContinueWith(_ => HistoryStore.Save(snapshot), TaskScheduler.Default);
        }
    }

    public void FlushSave()
    {
        Task pending;
        lock (_saveLock) pending = _saveTask;
        try { pending.Wait(TimeSpan.FromSeconds(5)); } catch (AggregateException) { }
    }

    /// <summary>CSV mit Semikolon und lokalem Dezimaltrennzeichen – öffnet sich in deutschem Excel direkt korrekt.</summary>
    public static void ExportCsv(TestResult r, string path)
    {
        var c = CultureInfo.CurrentCulture;
        var sb = new StringBuilder();
        sb.AppendLine($"# {r.Command}");
        sb.AppendLine($"# {r.WhenText} · {r.ModeText} · {r.StatusText}");
        sb.AppendLine("Start (s);Ende (s);Upload (Mbit/s);Download (Mbit/s);Retransmits;Jitter (ms);Verlust (%);Omit");
        foreach (var s in r.Intervals)
        {
            sb.AppendLine(string.Join(';',
                s.Start.ToString("0.000", c),
                s.End.ToString("0.000", c),
                Mbit(s.UpBps),
                Mbit(s.DownBps),
                s.Retransmits?.ToString(c) ?? "",
                s.JitterMs?.ToString("0.000", c) ?? "",
                s.LostPercent?.ToString("0.000", c) ?? "",
                s.Omitted ? "ja" : ""));
        }
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        string Mbit(double? bps) => bps is double v ? (v / 1e6).ToString("0.000", c) : "";
    }

    public static string SummaryText(TestResult r)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"iperf3-Test {r.WhenText} – {r.Title}");
        sb.AppendLine(r.ModeText);
        if (r.UpBps is not null) sb.AppendLine("Upload:   " + Format.Bitrate(r.UpBps));
        if (r.DownBps is not null) sb.AppendLine("Download: " + Format.Bitrate(r.DownBps));
        sb.AppendLine(r.QualityText);
        if (r.Error is not null) sb.AppendLine("Fehler: " + r.Error);
        else if (r.Aborted) sb.AppendLine("(abgebrochen)");
        sb.AppendLine(r.Command);
        return sb.ToString();
    }
}
