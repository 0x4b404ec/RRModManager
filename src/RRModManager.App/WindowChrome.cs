using System.Runtime.InteropServices;

namespace RRModManager.App;

/// <summary>
/// 无边框窗口的原生细节：可拖拽标题栏、四边可缩放、Win11 圆角与深色边框。
/// 这些都必须在宿主做——WebView2 没有 Electron 的 -webkit-app-region。
/// </summary>
internal static class WindowChrome
{
    private const int WmNcHitTest = 0x0084;
    private const int WmNcLButtonDown = 0x00A1;
    private const int HtCaption = 2;
    private const int HtLeft = 10;
    private const int HtRight = 11;
    private const int HtTop = 12;
    private const int HtTopLeft = 13;
    private const int HtTopRight = 14;
    private const int HtBottom = 15;
    private const int HtBottomLeft = 16;
    private const int HtBottomRight = 17;

    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwcpRound = 2;
    private const int ResizeBorder = 6;

    [StructLayout(LayoutKind.Sequential)]
    private struct Margins
    {
        public int Left;
        public int Right;
        public int Top;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr window, ref Margins margins);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr window);

    /// <summary>浏览器把链接交过来时把窗口拉到前台；系统可能拒绝，失败也无所谓。</summary>
    internal static void BringToForeground(IntPtr window) => SetForegroundWindow(window);

    /// <summary>由网页标题栏调用：把鼠标按下转成"拖动标题栏"，交给系统移动窗口。</summary>
    internal static void BeginDrag(Form form)
    {
        ReleaseCapture();
        SendMessage(form.Handle, WmNcLButtonDown, HtCaption, IntPtr.Zero);
    }

    /// <summary>无边框窗口的四边缩放命中测试；不在边缘时返回 0，走默认处理。</summary>
    internal static int ResizeHitTest(Form form, int screenX, int screenY)
    {
        var point = form.PointToClient(new Point(screenX, screenY));
        var left = point.X <= ResizeBorder;
        var right = point.X >= form.ClientSize.Width - ResizeBorder;
        var top = point.Y <= ResizeBorder;
        var bottom = point.Y >= form.ClientSize.Height - ResizeBorder;

        return (left, right, top, bottom) switch
        {
            (true, _, true, _) => HtTopLeft,
            (_, true, true, _) => HtTopRight,
            (true, _, _, true) => HtBottomLeft,
            (_, true, _, true) => HtBottomRight,
            (true, _, _, _) => HtLeft,
            (_, true, _, _) => HtRight,
            (_, _, true, _) => HtTop,
            (_, _, _, true) => HtBottom,
            _ => 0,
        };
    }

    internal static bool IsResizeMessage(Message message) => message.Msg == WmNcHitTest;

    internal static int HitTestFromLParam(Form form, IntPtr lParam)
    {
        // 低 16 位是屏幕 X，高 16 位是屏幕 Y（有符号）
        var x = (short)(lParam.ToInt64() & 0xFFFF);
        var y = (short)((lParam.ToInt64() >> 16) & 0xFFFF);
        return ResizeHitTest(form, x, y);
    }

    /// <summary>Win11 圆角 + 深色边框；Win10 上这些调用会被忽略，不影响功能。</summary>
    internal static void Apply(Form form)
    {
        var dark = 1;
        DwmSetWindowAttribute(form.Handle, DwmwaUseImmersiveDarkMode, ref dark, sizeof(int));

        var corner = DwmwcpRound;
        DwmSetWindowAttribute(form.Handle, DwmwaWindowCornerPreference, ref corner, sizeof(int));

        // 1px 的 DWM 边框：保留系统阴影，同时不露出可见的标题栏。
        var margins = new Margins { Left = 1, Right = 1, Top = 1, Bottom = 1 };
        DwmExtendFrameIntoClientArea(form.Handle, ref margins);
    }
}
