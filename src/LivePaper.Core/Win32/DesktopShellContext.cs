namespace LivePaper.Core.Win32;

/// <summary>
/// Identifies the Windows desktop shell window hierarchy topology on the running OS build.
/// </summary>
public enum DesktopShellTopology
{
    Unknown = 0,
    /// <summary>
    /// Windows 10 and Windows 11 (21H2-23H2): SHELLDLL_DefView is hosted inside a top-level WorkerW,
    /// and a sibling top-level WorkerW immediately behind it serves as the wallpaper host.
    /// </summary>
    ClassicSiblingWorkerW = 1,
    /// <summary>
    /// Windows 11 24H2+ ("raised desktop"): Progman (with WS_EX_NOREDIRECTIONBITMAP) keeps SHELLDLL_DefView
    /// as a child and spawns a child WorkerW behind SHELLDLL_DefView.
    /// </summary>
    RaisedProgmanChildWorkerW = 2,
    /// <summary>
    /// Fallback when SHELLDLL_DefView lives under Progman without a child WorkerW.
    /// </summary>
    ProgmanDirectBehindIcons = 3
}

/// <summary>
/// Captures the discovered handles and Z-order metadata for desktop WorkerW injection.
/// </summary>
public sealed record DesktopShellContext(
    IntPtr ProgmanHandle,
    IntPtr ShellHostHandle,
    IntPtr ShellDefViewHandle,
    IntPtr FolderListViewHandle,
    IntPtr TargetWorkerWHandle,
    DesktopShellTopology Topology,
    uint ExplorerProcessId,
    bool IsTargetBehindIcons,
    string? ErrorMessage = null)
{
    public bool IsValid =>
        ProgmanHandle != IntPtr.Zero &&
        ShellDefViewHandle != IntPtr.Zero &&
        TargetWorkerWHandle != IntPtr.Zero &&
        IsTargetBehindIcons &&
        string.IsNullOrEmpty(ErrorMessage);

    public string FormatSummary()
    {
        return $"Topology={Topology}, ExplorerPID={ExplorerProcessId}, " +
               $"Progman=0x{ProgmanHandle.ToInt64():X}, ShellHost=0x{ShellHostHandle.ToInt64():X}, " +
               $"DefView=0x{ShellDefViewHandle.ToInt64():X}, ListView=0x{FolderListViewHandle.ToInt64():X}, " +
               $"TargetWorkerW=0x{TargetWorkerWHandle.ToInt64():X}, BehindIcons={IsTargetBehindIcons}" +
               (string.IsNullOrEmpty(ErrorMessage) ? string.Empty : $", Error={ErrorMessage}");
    }
}

/// <summary>
/// Structured verification result proving a host window is validly injected behind desktop icons.
/// </summary>
public sealed record DesktopAttachmentVerification(
    IntPtr HostHandle,
    IntPtr ExpectedParentHandle,
    IntPtr ActualParentHandle,
    bool IsWindowValid,
    bool IsWindowVisible,
    bool HasChildStyle,
    bool LacksPopupStyle,
    bool HasInputTransparentExStyles,
    bool IsBehindDesktopIcons,
    Win32Native.RECT WindowRect,
    string Notes)
{
    public bool Passed =>
        IsWindowValid &&
        IsWindowVisible &&
        ExpectedParentHandle != IntPtr.Zero &&
        ActualParentHandle == ExpectedParentHandle &&
        HasChildStyle &&
        LacksPopupStyle &&
        HasInputTransparentExStyles &&
        IsBehindDesktopIcons;
}
