using System.Diagnostics;
using LivePaper.Core.Video;
using LivePaper.Core.Win32;

var video = Environment.GetEnvironmentVariable("LIVEPAPER_TEST_VIDEO")
    ?? throw new InvalidOperationException("Set LIVEPAPER_TEST_VIDEO.");

var sw = Stopwatch.StartNew();
void Log(string msg) => Console.WriteLine($"[{sw.Elapsed.TotalSeconds,7:F2}s] {msg}");

// Watchdog: if we hang, report the last step every 10s so the blocked stage is visible in output.
string lastStep = "startup";
var watchdog = new Thread(() =>
{
    string seen = "";
    while (true)
    {
        Thread.Sleep(10_000);
        if (lastStep != seen)
        {
            seen = lastStep;
            Log($"WATCHDOG: stuck at or after '{lastStep}' for 10s+");
        }
    }
}) { IsBackground = true };
watchdog.Start();

void Step(string name, Action action)
{
    lastStep = name;
    Log($"BEGIN {name}");
    action();
    Log($"END   {name}");
}

Win32Native.SetThreadDpiAwarenessContext(Win32Native.DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);

WallpaperWindowHost host = null!;
Step("host.Start", () =>
{
    host = new WallpaperWindowHost();
    host.Start();
});
Log($"UsesDxgiPresenter={host.UsesDxgiPresenter} SupportsVideoPlayback={host.SupportsVideoPlayback}");

IVideoPlayer player = null!;
Step("CreateVideoPlayer", () => player = host.CreateVideoPlayer());

using var opened = new ManualResetEventSlim(false);
player.MediaOpened += (_, _) => { Log("EVENT MediaOpened"); opened.Set(); };
player.MediaFailed += (_, e) => Log($"EVENT MediaFailed: {e.Message}");

Step("Open", () => player.Open(video));
Step("SetVideoPlayer", () => host.SetVideoPlayer(player));
Step("Play", () => player.Play());

Log($"Waiting for MediaOpened (state={player.State})...");
bool got = opened.Wait(TimeSpan.FromSeconds(15));
Log($"MediaOpened fired={got}, state={player.State}, size={player.NativeWidth}x{player.NativeHeight}");

// Reflection probes into the internal engine (MediaFoundationNative is internal).
var asm = typeof(MediaEngineVideoPlayer).Assembly;
var native = asm.GetType("LivePaper.Core.Video.MediaFoundationNative")!;
var engineField = typeof(MediaEngineVideoPlayer).GetField("_engine",
    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
IntPtr EnginePtr() => (IntPtr)engineField.GetValue(player)!;
ushort ReadyState() => (ushort)native.GetMethod("EngineGetReadyState")!.Invoke(null, new object[] { EnginePtr() })!;
bool IsPaused() => (bool)native.GetMethod("EngineIsPaused")!.Invoke(null, new object[] { EnginePtr() })!;
double Duration() => (double)native.GetMethod("EngineGetDuration")!.Invoke(null, new object[] { EnginePtr() })!;
double CurTime() => (double)native.GetMethod("EngineGetCurrentTime")!.Invoke(null, new object[] { EnginePtr() })!;

for (int i = 0; i < 4; i++)
{
    Thread.Sleep(250);
    Log($"t+{(i + 1) * 250}ms: pos={player.Position.TotalSeconds:F3}s curTime={CurTime():F3}s dur={Duration():F3}s " +
        $"ready={ReadyState()} paused={IsPaused()} state={player.State}");
}

// Drive TransferVideoFrame explicitly through the presenter backbuffer to see its success flag.
var presenterField = typeof(WallpaperWindowHost).GetField("_presenter",
    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
object presenter = presenterField.GetValue(host)!;
var renderMethod = presenter.GetType().GetMethod("Render")!;
for (int i = 0; i < 6; i++)
{
    renderMethod.Invoke(presenter, new object[]
    {
        (Action<IntPtr, int, int>)((bb, w, h) =>
        {
            var rect = new Win32Native.RECT(0, 0, w, h);
            bool ok = player.RenderFrame(bb, rect);
            Log($"Manual RenderFrame ok={ok} curTime={CurTime():F3}s");
        })
    });
    Thread.Sleep(300);
}
Log($"Final: pos={player.Position.TotalSeconds:F3}s ready={ReadyState()} paused={IsPaused()}");

Step("Dispose player (timer still active)", () => player.Dispose());
Step("host.SetVideoPlayer(null)", () => host.SetVideoPlayer(null));
Step("host.Dispose", () => host.Dispose());

Log("REPRO COMPLETE — no hang.");
Environment.Exit(0);
