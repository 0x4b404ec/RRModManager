using System.Runtime.InteropServices;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace RRModManager.App;

/// <summary>
/// 更新重启后旧 WebView2 子进程可能还短暂占用用户数据目录；
/// 初始化失败时重试几次，避免首启直接停在空窗口。
/// </summary>
internal static class WebViewBootstrap
{
    private const int Attempts = 3;

    public static async Task EnsureAsync(WebView2 webView, string dataRoot, Action<string> log)
    {
        for (var attempt = 1; attempt <= Attempts; attempt++)
        {
            try
            {
                var environment = await CoreWebView2Environment.CreateAsync(
                    browserExecutableFolder: null,
                    userDataFolder: Path.Combine(dataRoot, "webview2"));
                log($"webview-env attempt={attempt}");

                await webView.EnsureCoreWebView2Async(environment);
                log($"webview-core attempt={attempt}");
                return;
            }
            catch (Exception ex) when (attempt < Attempts && IsTransient(ex))
            {
                log($"webview-retry attempt={attempt}: {ex.GetType().Name}: {ex.Message}");
                await Task.Delay(750 * attempt);
            }
        }
    }

    private static bool IsTransient(Exception ex) =>
        ex is COMException or InvalidOperationException or IOException or
            UnauthorizedAccessException or TimeoutException;
}
