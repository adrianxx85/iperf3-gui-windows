using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Iperf3Gui.Core;

/// <summary>Startet iperf3 ohne Konsolenfenster und liefert stdout/stderr zeilenweise.</summary>
public sealed class IperfProcess : IDisposable
{
    readonly Process _process;


    public bool StopRequested { get; private set; }
    public Task<int> Completion { get; }

    IperfProcess(Process process)
    {
        _process = process;
        Completion = WaitAsync();
    }

    /// <param name="stdOut">Wird auf einem Hintergrund-Thread je Ausgabezeile aufgerufen.</param>
    /// <param name="stdErr">Wird auf einem Hintergrund-Thread je Fehlerzeile aufgerufen.</param>
    public static IperfProcess Start(string exe, IEnumerable<string> args, Action<string> stdOut, Action<string> stdErr)
    {
        var start = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = Path.GetDirectoryName(exe)!,
        };
        foreach (var a in args) start.ArgumentList.Add(a);

        var process = new Process { StartInfo = start, EnableRaisingEvents = true };
        process.OutputDataReceived += (_, e) => { if (e.Data is not null) stdOut(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) stdErr(e.Data); };
        if (!process.Start()) throw new InvalidOperationException("iperf3 konnte nicht gestartet werden.");
        ChildProcessJob.Add(process);
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return new IperfProcess(process);
    }

    async Task<int> WaitAsync()
    {
        // Wartet auch darauf, dass stdout/stderr vollständig gelesen sind
        await _process.WaitForExitAsync().ConfigureAwait(false);
        return _process.ExitCode;
    }

    public void Stop()
    {
        StopRequested = true;
        try
        {
            if (!_process.HasExited) _process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
    }

    public void Dispose() => _process.Dispose();
}

/// <summary>
/// Job-Objekt mit KILL_ON_JOB_CLOSE: Beendet sich die GUI (auch per Absturz), endet jedes von ihr gestartete iperf3.
/// </summary>
internal static class ChildProcessJob
{
    static readonly IntPtr Handle = Create();

    public static void Add(Process process)
    {
        if (Handle != IntPtr.Zero) AssignProcessToJobObject(Handle, process.Handle);
    }

    static IntPtr Create()
    {
        var job = CreateJobObject(IntPtr.Zero, null);
        if (job == IntPtr.Zero) return IntPtr.Zero;
        var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
        info.BasicLimitInformation.LimitFlags = 0x2000; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
        var size = Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
        var ptr = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(info, ptr, false);
            SetInformationJobObject(job, 9 /* JobObjectExtendedLimitInformation */, ptr, (uint)size);
        }
        finally { Marshal.FreeHGlobal(ptr); }
        return job;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct IO_COUNTERS
    {
        public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount;
        public ulong ReadTransferCount, WriteTransferCount, OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr CreateJobObject(IntPtr attributes, string? name);

    [DllImport("kernel32.dll")]
    static extern bool SetInformationJobObject(IntPtr job, int infoClass, IntPtr info, uint length);

    [DllImport("kernel32.dll")]
    static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
}
