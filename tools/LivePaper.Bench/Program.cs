using System.Diagnostics;
using System.Runtime.InteropServices;
using LivePaper.Core.Video;
using LivePaper.Core.Win32;

// LivePaper benchmark harness (PHASES.md Task 2.5): plays a video as the wallpaper and samples
// process CPU, per-process GPU engine utilization (PDH "GPU Engine"), and memory over a window,
// then reports averages/peaks against the Definition-of-Done targets (<2% CPU, <5% GPU).
// Usage: LivePaper.Bench <video.mp4> [--seconds 12] [--warmup 3] [--label 4K]

string? video = null;
int seconds = 12;
int warmup = 3;
string label = "";

for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--seconds" when i + 1 < args.Length: seconds = int.Parse(args[++i]); break;
        case "--warmup" when i + 1 < args.Length: warmup = int.Parse(args[++i]); break;
        case "--label" when i + 1 < args.Length: label = args[++i]; break;
        default: video ??= args[i]; break;
    }
}

if (video is null || !File.Exists(video))
{
    Console.Error.WriteLine("Usage: LivePaper.Bench <video.mp4> [--seconds N] [--warmup N] [--label S]");
    return 2;
}

Win32Native.SetThreadDpiAwarenessContext(Win32Native.DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);

using var host = new WallpaperWindowHost();
host.Start();
using IVideoPlayer player = host.CreateVideoPlayer();

using var opened = new ManualResetEventSlim(false);
string? failure = null;
player.MediaOpened += (_, _) => opened.Set();
player.MediaFailed += (_, e) => failure = e.Message;

player.Open(video);
host.SetVideoPlayer(player);
player.Play();

if (!opened.Wait(TimeSpan.FromSeconds(15)))
{
    Console.Error.WriteLine($"Media never opened: {failure ?? "timeout"}");
    return 3;
}

Console.WriteLine($"# LivePaper bench {(label.Length > 0 ? label + " " : "")}— {Path.GetFileName(video)}");
Console.WriteLine($"# source {player.NativeWidth}x{player.NativeHeight}, duration {player.Duration:hh\\:mm\\:ss}, " +
                  $"display {host.ScreenBounds.Width}x{host.ScreenBounds.Height}, fit={player.FitMode}");

if (warmup > 0)
{
    Thread.Sleep(TimeSpan.FromSeconds(warmup));
}

using var gpu = new GpuSampler(Environment.ProcessId);
gpu.Initialize();
Console.WriteLine($"# gpu engines tracked: {gpu.CounterCount}" + (gpu.CounterCount == 0 ? " (GPU sampling unavailable)" : string.Empty));

using var proc = Process.GetCurrentProcess();
proc.Refresh();
TimeSpan prevCpu = proc.TotalProcessorTime;
long prevTicks = Stopwatch.GetTimestamp();

var cpuSamples = new List<double>();
var gpuSamples = new List<double>();
var wsSamples = new List<double>();
var privSamples = new List<double>();
long peakWs = 0, peakPriv = 0;

for (int i = 0; i < seconds; i++)
{
    Thread.Sleep(1000);
    proc.Refresh();

    long nowTicks = Stopwatch.GetTimestamp();
    double wallMs = (nowTicks - prevTicks) * 1000.0 / Stopwatch.Frequency;
    double cpuPct = (proc.TotalProcessorTime - prevCpu).TotalMilliseconds / (wallMs * Environment.ProcessorCount) * 100.0;
    prevCpu = proc.TotalProcessorTime;
    prevTicks = nowTicks;

    double gpuPct = gpu.Sample();
    double wsMb = proc.WorkingSet64 / 1048576.0;
    double privMb = proc.PrivateMemorySize64 / 1048576.0;

    cpuSamples.Add(cpuPct);
    gpuSamples.Add(gpuPct);
    wsSamples.Add(wsMb);
    privSamples.Add(privMb);
    peakWs = Math.Max(peakWs, proc.WorkingSet64);
    peakPriv = Math.Max(peakPriv, proc.PrivateMemorySize64);

    Console.WriteLine($"  t+{i + 1,2}s cpu={cpuPct,5:F2}% gpu={gpuPct,5:F2}% ws={wsMb,7:F1}MB priv={privMb,7:F1}MB pos={player.Position:hh\\:mm\\:ss}");
}

host.SetVideoPlayer(null);

uint gdiObjects = Win32Native.GetGuiResources(proc.Handle, 0);
uint userObjects = Win32Native.GetGuiResources(proc.Handle, 1);

double CpuAvg() => cpuSamples.Average();
double GpuAvg() => gpuSamples.Count > 1 ? gpuSamples.Skip(1).Average() : gpuSamples.DefaultIfEmpty(0).Average();

Console.WriteLine();
Console.WriteLine($"RESULT label={label} file={Path.GetFileName(video)}");
Console.WriteLine($"  CPU   avg={CpuAvg():F2}%  peak={cpuSamples.Max():F2}%   (DoD <2%)  {(CpuAvg() < 2.0 ? "PASS" : "FAIL")}");
Console.WriteLine($"  GPU   avg={GpuAvg():F2}%  peak={gpuSamples.Skip(1).DefaultIfEmpty(0).Max():F2}%   (DoD <5%)  {(GpuAvg() < 5.0 ? "PASS" : "FAIL")}");
foreach ((string engineType, double average) in gpu.Breakdown().OrderByDescending(x => x.Average))
{
    if (average >= 0.05)
    {
        Console.WriteLine($"        engine {engineType,-16} avg={average,6:F2}%");
    }
}
Console.WriteLine($"  MEM   ws avg={wsSamples.Average():F1}MB peak={peakWs / 1048576.0:F1}MB | priv peak={peakPriv / 1048576.0:F1}MB");
Console.WriteLine($"  HANDLES gdi={gdiObjects} user={userObjects}");
Console.WriteLine($"  PLAYBACK pos={player.Position:hh\\:mm\\:ss} state={player.State}");
return 0;

/// <summary>
/// Sums the PDH "GPU Engine" Utilization Percentage counters belonging to one process across all
/// engine types (3D, Video Decode, Copy, ...), matching Task Manager's per-process GPU figure.
/// Instance names look like <c>pid_1234_luid_0x..._phys_0_eng_9_engtype_Video Decode 1</c>.
/// </summary>
internal sealed class GpuSampler : IDisposable
{
    private const uint PdhFmtDouble = 0x00000200;
    private const string WildcardPath = "\\GPU Engine(*)\\Utilization Percentage";

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhOpenQueryW(IntPtr reserved, UIntPtr userData, out IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhExpandWildCardPathW(
        string? machineName, string wildCardPath, char[]? expandedPathList, ref uint pathListLength);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhAddEnglishCounterW(IntPtr query, string counterPath, UIntPtr userData, out IntPtr counter);

    [DllImport("pdh.dll")]
    private static extern uint PdhCollectQueryData(IntPtr query);

    [DllImport("pdh.dll")]
    private static extern uint PdhGetFormattedCounterValue(
        IntPtr counter, uint format, IntPtr type, out PdhFmtCounterValueDouble value);

    [DllImport("pdh.dll")]
    private static extern uint PdhCloseQuery(IntPtr query);

    [StructLayout(LayoutKind.Sequential)]
    private struct PdhFmtCounterValueDouble
    {
        public uint CStatus;
        public double DoubleValue;
    }

    private readonly string _needle;
    private IntPtr _query;
    private readonly List<IntPtr> _counters = new();
    private readonly List<string> _engineTypes = new();
    private readonly Dictionary<string, List<double>> _perEngine = new();

    public int CounterCount => _counters.Count;

    public GpuSampler(int pid)
    {
        _needle = $"pid_{pid}_";
    }

    public bool Initialize()
    {
        if (PdhOpenQueryW(IntPtr.Zero, UIntPtr.Zero, out _query) != 0)
        {
            return false;
        }

        uint size = 0;
        PdhExpandWildCardPathW(null, WildcardPath, null, ref size);
        if (size == 0)
        {
            return false;
        }

        char[] buffer = new char[size];
        if (PdhExpandWildCardPathW(null, WildcardPath, buffer, ref size) != 0)
        {
            return false;
        }

        foreach (string path in SplitMultiString(buffer))
        {
            if (path.Contains(_needle, StringComparison.Ordinal) &&
                PdhAddEnglishCounterW(_query, path, UIntPtr.Zero, out IntPtr counter) == 0)
            {
                _counters.Add(counter);
                string engineType = ParseEngineType(path);
                _engineTypes.Add(engineType);
                _perEngine[engineType] = new List<double>();
            }
        }

        // Prime the query; the first collect only establishes baselines for rate counters.
        PdhCollectQueryData(_query);
        return _counters.Count > 0;
    }

    public double Sample()
    {
        if (_query == IntPtr.Zero || PdhCollectQueryData(_query) != 0)
        {
            return 0;
        }

        double sum = 0;
        for (int i = 0; i < _counters.Count; i++)
        {
            if (PdhGetFormattedCounterValue(_counters[i], PdhFmtDouble, IntPtr.Zero, out PdhFmtCounterValueDouble value) == 0)
            {
                sum += value.DoubleValue;
                _perEngine[_engineTypes[i]].Add(value.DoubleValue);
            }
        }

        return sum;
    }

    /// <summary>Average utilization per GPU engine type, for attributing where GPU time goes.</summary>
    public IEnumerable<(string EngineType, double Average)> Breakdown()
    {
        foreach (KeyValuePair<string, List<double>> entry in _perEngine)
        {
            if (entry.Value.Count > 0)
            {
                yield return (entry.Key, entry.Value.Average());
            }
        }
    }

    /// <summary>Extracts e.g. "Video Decode" from "...engtype_Video Decode 1)\Utilization Percentage".</summary>
    private static string ParseEngineType(string counterPath)
    {
        const string marker = "engtype_";
        int start = counterPath.LastIndexOf(marker, StringComparison.Ordinal);
        if (start < 0)
        {
            return "Unknown";
        }

        int nameStart = start + marker.Length;
        int close = counterPath.IndexOf(')', nameStart);
        string name = close > nameStart ? counterPath[nameStart..close] : counterPath[nameStart..];

        int lastSpace = name.LastIndexOf(' ');
        if (lastSpace > 0 && name.AsSpan(lastSpace + 1).IndexOfAnyExcept("0123456789") < 0)
        {
            name = name[..lastSpace];
        }

        return name;
    }

    private static IEnumerable<string> SplitMultiString(char[] buffer)
    {
        int start = 0;
        for (int i = 0; i < buffer.Length; i++)
        {
            if (buffer[i] != '\0')
            {
                continue;
            }

            if (i == start)
            {
                yield break;
            }

            yield return new string(buffer, start, i - start);
            start = i + 1;
        }
    }

    public void Dispose()
    {
        if (_query != IntPtr.Zero)
        {
            PdhCloseQuery(_query);
            _query = IntPtr.Zero;
        }
    }
}
