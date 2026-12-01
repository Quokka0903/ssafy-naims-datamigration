using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace RawCollectMigrator.Infrastructure;

/// <summary>
/// [찾기:다크제목줄] 시스템 창틀을 쓰는 창(주 창)의 제목줄을 어둡게 그린다.
/// 이 도구는 다크 단일 테마라, 밝은 기본 제목줄이 화면 위에 흰 띠로 남지 않게 한다.
/// Windows 10 1809 이상 · Windows 11 의 DWM 속성(DWMWA_USE_IMMERSIVE_DARK_MODE)만 쓴다 — 외부 구성요소 없음.
/// 지원하지 않는 OS 에서는 호출이 실패하고 그대로 밝은 제목줄로 남는다(동작에는 영향 없음).
/// 팝업 창은 <c>Popup.Window</c> 스타일(WindowChrome)로 제목줄을 직접 그리므로 이것이 필요 없다.
/// </summary>
internal static class DarkTitleBar
{
    private const int DwmwaUseImmersiveDarkMode = 20;        // Windows 10 20H1 이후 · Windows 11
    private const int DwmwaUseImmersiveDarkModeLegacy = 19;  // Windows 10 1809 ~ 1909

    /// <summary>창 핸들이 생긴 뒤(SourceInitialized) 부른다.</summary>
    public static void Apply(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero)
            return;

        int on = 1;
        if (DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref on, sizeof(int)) != 0)
            _ = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkModeLegacy, ref on, sizeof(int));
    }

    // LibraryImport 는 csproj 에 AllowUnsafeBlocks 를 요구한다 — 빌드 설정을 늘리지 않으려고 DllImport 를 쓴다.
#pragma warning disable SYSLIB1054
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
#pragma warning restore SYSLIB1054
}
