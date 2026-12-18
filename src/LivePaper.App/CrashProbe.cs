using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace LivePaper.App;

/// <summary>
/// TEMP-DIAG: last-chance crash probe. When LIVEPAPER_CRASHPROBE=1, installs an unhandled-exception
/// filter that dumps the managed stack and native return addresses (module+offset) to
/// %TEMP%\livepaper-crash.txt so a native fault inside Microsoft.UI.Xaml.dll can be attributed.
/// </summary>
internal static class CrashProbe
{
    private delegate IntPtr FilterDelegate(IntPtr exceptionPointers);

    [DllImport("kernel32.dll")]
    private static extern IntPtr SetUnhandledExceptionFilter(FilterDelegate lpTopLevelExceptionFilter);

    [DllImport("kernel32.dll")]
    private static extern ushort CaptureStackBackTrace(uint framesToSkip, uint framesToCapture, ulong[] backTrace, out uint backTraceHash);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetModuleHandleExW(uint dwFlags, IntPtr lpModuleName, out IntPtr hModule);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern uint GetModuleFileNameW(IntPtr hModule, StringBuilder lpFilename, uint nSize);

    private const uint GetModuleHandleExFromAddress = 0x4;
    private const uint GetModuleHandleExUnchangedRefcount = 0x2;

    private static readonly ulong[] Frames = new ulong[48];
    private static FilterDelegate? _filter;

    [ModuleInitializer]
    internal static void Install()
    {
        if (Environment.GetEnvironmentVariable("LIVEPAPER_CRASHPROBE") is null)
        {
            return;
        }

        _filter = Filter;
        SetUnhandledExceptionFilter(_filter);
    }

    private static IntPtr Filter(IntPtr exceptionPointers)
    {
        try
        {
            var sb = new StringBuilder();
            sb.AppendLine("=== MANAGED STACK (crashing thread) ===");
            sb.AppendLine(Environment.StackTrace);
            sb.AppendLine("=== NATIVE FRAMES ===");
            ushort count = CaptureStackBackTrace(0, (uint)Frames.Length, Frames, out _);
            for (int i = 0; i < count; i++)
            {
                ulong address = Frames[i];
                string module = "?";
                ulong moduleBase = 0;
                if (GetModuleHandleExW(GetModuleHandleExFromAddress | GetModuleHandleExUnchangedRefcount, (IntPtr)address, out IntPtr hModule))
                {
                    var name = new StringBuilder(512);
                    if (GetModuleFileNameW(hModule, name, (uint)name.Capacity) > 0)
                    {
                        module = Path.GetFileName(name.ToString());
                    }

                    moduleBase = (ulong)hModule;
                }

                sb.AppendLine($"  {i,2}: {module}+0x{address - moduleBase:X}");
            }

            File.WriteAllText(Path.Combine(Path.GetTempPath(), "livepaper-crash.txt"), sb.ToString());
        }
        catch
        {
            // Never fault inside the fault handler.
        }

        return IntPtr.Zero; // EXCEPTION_CONTINUE_SEARCH
    }
}
