using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using LokalDesk.Core.Transport;

namespace LokalDesk.Net;

/// <summary>
/// Internet-Freigabe: startet cloudflared als Tunnel ohne Konto («Quick Tunnel») zum eigenen
/// Webserver und meldet die öffentliche Adresse. Das Programm muss als cloudflared.exe neben
/// LokalDesk.exe liegen. LokalDesk lädt selbst nichts aus dem Internet nach.
///
/// Der Prozess hängt an einem Job-Objekt von Windows: Endet LokalDesk, egal wie, beendet Windows
/// auch cloudflared. So bleibt nach dem Schliessen nichts aktiv.
/// </summary>
internal sealed class CloudflareTunnel : IDisposable
{
    private readonly object _gate = new();
    private Process? _process;
    private IntPtr _job;
    private bool _hostReported;
    private bool _disposed;

    /// <summary>Die öffentliche Adresse steht fest. Kommt höchstens einmal, von einem Hintergrund-Thread.</summary>
    public event Action<string>? HostReady;

    /// <summary>cloudflared hat sich beendet, ohne dass LokalDesk es gestoppt hat.</summary>
    public event Action? Exited;

    public static string ExecutablePath => Path.Combine(AppContext.BaseDirectory, "cloudflared.exe");

    public static bool IsAvailable => File.Exists(ExecutablePath);

    /// <param name="localUrl">Adresse des eigenen Webservers, zum Beispiel http://192.168.1.20:51234</param>
    public void Start(string localUrl)
    {
        var info = new ProcessStartInfo
        {
            FileName = ExecutablePath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = AppContext.BaseDirectory,
        };
        info.ArgumentList.Add("tunnel");
        info.ArgumentList.Add("--no-autoupdate"); // kein selbständiges Nachladen neuer Versionen
        info.ArgumentList.Add("--url");
        info.ArgumentList.Add(localUrl);

        var process = new Process { StartInfo = info, EnableRaisingEvents = true };
        process.OutputDataReceived += (_, e) => OnLine(e.Data);
        process.ErrorDataReceived += (_, e) => OnLine(e.Data);
        process.Exited += (_, _) => OnExited();

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            process.Start();
            _process = process;
            _job = CreateKillOnCloseJob();
            if (_job != IntPtr.Zero)
            {
                AssignProcessToJobObject(_job, process.Handle);
            }
        }

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
    }

    public void Dispose()
    {
        Process? process;
        IntPtr job;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            process = _process;
            job = _job;
            _process = null;
            _job = IntPtr.Zero;
        }

        if (process is not null)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    process.WaitForExit(3000);
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // Schon beendet. Das Job-Objekt räumt notfalls auf.
            }

            process.Dispose();
        }

        if (job != IntPtr.Zero)
        {
            CloseHandle(job); // beendet alles, was noch im Job läuft
        }
    }

    private void OnLine(string? line)
    {
        var host = QuickTunnel.FindHost(line);
        if (host is null)
        {
            return;
        }

        lock (_gate)
        {
            if (_disposed || _hostReported)
            {
                return;
            }

            _hostReported = true;
        }

        HostReady?.Invoke(host);
    }

    private void OnExited()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }
        }

        Exited?.Invoke();
    }

    private static IntPtr CreateKillOnCloseJob()
    {
        var job = CreateJobObjectW(IntPtr.Zero, null);
        if (job == IntPtr.Zero)
        {
            return IntPtr.Zero;
        }

        var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
        info.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
        if (!SetInformationJobObject(job, JobObjectExtendedLimitInformation, ref info,
                Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>()))
        {
            CloseHandle(job);
            return IntPtr.Zero;
        }

        return job;
    }

    private const int JobObjectExtendedLimitInformation = 9;
    private const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x2000;

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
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
    private struct IO_COUNTERS
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateJobObjectW(IntPtr attributes, string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(IntPtr job, int infoClass,
        ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION info, int length);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);
}
