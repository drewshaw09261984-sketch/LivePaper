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

Thread.Sleep(750);
Log($"Position after 750ms: {player.Position}, state={player.State}");

Step("Dispose player (timer still active)", () => player.Dispose());
Step("host.SetVideoPlayer(null)", () => host.SetVideoPlayer(null));
Step("host.Dispose", () => host.Dispose());

Log("REPRO COMPLETE — no hang.");
Environment.Exit(0);
