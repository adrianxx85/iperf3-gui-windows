namespace Iperf3Gui.Core;

internal static class Format
{
    static readonly string[] BitUnits = ["bit/s", "Kbit/s", "Mbit/s", "Gbit/s", "Tbit/s"];

    public static string Bitrate(double? bps)
    {
        if (bps is not double v || !double.IsFinite(v)) return "–";
        var i = 0;
        while (Math.Abs(v) >= 1000 && i < BitUnits.Length - 1) { v /= 1000; i++; }
        return $"{Number(v)} {BitUnits[i]}";
    }

    /// <summary>Achsenbeschriftung: eine Einheit für die ganze Achse (nach Maximum), Nachkommastellen nur bei Bedarf.</summary>
    public static Func<double, string> AxisBitrate(double max, double step)
    {
        if (!double.IsFinite(max) || max <= 0 || !double.IsFinite(step) || step <= 0)
            return v => v == 0 ? "0" : Bitrate(v);
        var i = 0;
        double div = 1;
        while (max / div >= 1000 && i < BitUnits.Length - 1) { div *= 1000; i++; }
        var unit = BitUnits[i];
        // So viele Nachkommastellen, wie die Schrittweite braucht (0,25 → 2, 0,5 → 1, 20 → 0)
        var decimals = 0;
        while (decimals < 3 && Math.Abs(step / div * Math.Pow(10, decimals) - Math.Round(step / div * Math.Pow(10, decimals))) > 1e-6) decimals++;
        var format = decimals == 0 ? "0" : "0." + new string('0', decimals);
        return v => v == 0 ? "0" : $"{(v / div).ToString(format)} {unit}";
    }

    public static string Percent(double? value) =>
        value is double v && double.IsFinite(v) ? v.ToString(Math.Abs(v) < 10 ? "0.00" : "0.0") + " %" : "–";

    public static string Milliseconds(double? value) =>
        value is double v && double.IsFinite(v) ? v.ToString(Math.Abs(v) < 1 ? "0.000" : "0.00") + " ms" : "–";

    /// <summary>Formatiert Host und Port; IPv6-Adressen werden in eckige Klammern gesetzt.</summary>
    public static string HostPort(string? host, int? port)
    {
        var h = (host ?? "").Trim();
        if (h.Contains(':') && !h.StartsWith('[')) h = $"[{h}]";
        return port is int p ? $"{h}:{p}" : h;
    }

    static string Number(double v) => Math.Abs(v) >= 100 ? v.ToString("0") : Math.Abs(v) >= 10 ? v.ToString("0.0") : v.ToString("0.00");
}
