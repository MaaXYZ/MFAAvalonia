// 各平台截图/点击/输入方式的可选列表（单一事实源）。
// 原定义在 ConnectSettingsUserControlModel 中；抽到纯 BCL 文件供 GUI 与
// AgentNativeGuard 更新后校验共用，避免宿主校验另写一份枚举表造成漂移。
// 列表顺序即 GUI 展示顺序，也是更新后校验的候选顺序（"选择合法就不改"）。

using MaaFramework.Binding;

namespace MFAAvalonia.Extensions.MaaFW;

public static class ControllerMethodOptions
{
    public static readonly AdbScreencapMethods[] AdbScreencap =
    [
        AdbScreencapMethods.None, // GUI: "Default"（由 MaaFW 按设备能力自动选择）
        AdbScreencapMethods.RawWithGzip,
        AdbScreencapMethods.RawByNetcat,
        AdbScreencapMethods.Encode,
        AdbScreencapMethods.EncodeToFileAndPull,
        AdbScreencapMethods.MinicapDirect,
        AdbScreencapMethods.MinicapStream,
        AdbScreencapMethods.EmulatorExtras,
    ];

    public static readonly AdbInputMethods[] AdbInput =
    [
        AdbInputMethods.None, // GUI: "AutoDetect"（由 MaaFW 按设备能力自动选 MaaTouch/MiniTouch/AdbInput…）
        AdbInputMethods.MinitouchAndAdbKey,
        AdbInputMethods.Maatouch,
        AdbInputMethods.AdbShell,
        AdbInputMethods.EmulatorExtras,
    ];

    public static readonly Win32ScreencapMethods[] Win32Screencap =
    [
        Win32ScreencapMethods.FramePool,
        Win32ScreencapMethods.DXGI_DesktopDup,
        Win32ScreencapMethods.DXGI_DesktopDup_Window,
        Win32ScreencapMethods.PrintWindow,
        Win32ScreencapMethods.ScreenDC,
        Win32ScreencapMethods.GDI,
    ];

    public static readonly Win32InputMethod[] Win32Input =
    [
        Win32InputMethod.SendMessage,
        Win32InputMethod.Seize,
        Win32InputMethod.PostMessage,
        Win32InputMethod.LegacyEvent,
        Win32InputMethod.PostThreadMessage,
        Win32InputMethod.SendMessageWithCursorPos,
        Win32InputMethod.PostMessageWithCursorPos,
        Win32InputMethod.SendMessageWithWindowPos,
        Win32InputMethod.PostMessageWithWindowPos,
    ];

    public static readonly MacOSScreencapMethod[] MacOSScreencap = [MacOSScreencapMethod.ScreenCaptureKit];
    public static readonly MacOSInputMethod[] MacOSInput =
        [MacOSInputMethod.GlobalEvent, MacOSInputMethod.PostToPid];
}
