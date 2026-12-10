using System.Diagnostics;
using System.Reflection;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using RRModManager.Core;
using RRModManager.Core.Application;
using RRModManager.Core.Protocol;

namespace RRModManager.App;

/// <summary>
/// 极薄宿主：窗口 + WebView2 生命周期 + 消息转发。业务全在 Core，
/// 界面全在 web/，这里刻意不写任何 mod 相关逻辑。
/// </summary>
internal sealed class MainForm : Form
{
    private const string VirtualHost = "app.local";

    private readonly string dataRoot;
    private readonly bool selfTest;
    private readonly WebView2 webView;
    private readonly string? selfTestLogPath;

    public MainForm(string dataRoot, bool selfTest)
    {
        this.dataRoot = dataRoot;
        this.selfTest = selfTest;
        selfTestLogPath = selfTest ? Path.Combine(dataRoot, "ui-self-test.log") : null;

        Text = "RRModManager";
        Width = 1200;
        Height = 800;
        MinimumSize = new Size(900, 600);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(20, 20, 20);
        Icon = null;

        webView = new WebView2 { Dock = DockStyle.Fill };
        Controls.Add(webView);
        Load += async (_, _) => await OnLoadedAsync();
    }

    public int ExitCode { get; private set; }

    private async Task OnLoadedAsync()
    {
        try
        {
            var webRoot = Path.Combine(AppContext.BaseDirectory, "wwwroot");
            if (!Directory.Exists(webRoot))
            {
                ShowFatal("找不到前端资源：wwwroot。\n先在 web/ 目录执行 npm install && npm run build，再重新编译。");
                return;
            }

            var session = new RrmSession(dataRoot);
            var dispatcher = RrmRpcService.Create(session, new AppIdentity(
                ReadVersion(),
                ReadMetadata("Distribution") ?? "ui-dev"));

            // WebView2 的用户数据（缓存/Cookie）也放在数据目录里，保持便携、不写用户目录。
            var environment = await CoreWebView2Environment.CreateAsync(
                browserExecutableFolder: null,
                userDataFolder: Path.Combine(dataRoot, "webview2"));

            await webView.EnsureCoreWebView2Async(environment);
            var core = webView.CoreWebView2;

            core.SetVirtualHostNameToFolderMapping(
                VirtualHost,
                webRoot,
                CoreWebView2HostResourceAccessKind.Allow);

            core.WebMessageReceived += (_, eventArgs) =>
            {
                var reply = dispatcher.Dispatch(eventArgs.WebMessageAsJson);
                if (reply is not null)
                {
                    core.PostWebMessageAsJson(reply);
                }
            };

            core.NavigationCompleted += async (_, _) => await CompleteSelfTestAsync();

            core.Navigate($"http://{VirtualHost}/index.html");
            Log("navigating");
        }
        catch (Exception ex)
        {
            Log("failed: " + ex);
            ShowFatal("启动 WebView2 失败：" + ex.Message +
                      "\n\n如果系统缺少 WebView2 运行时，请安装 Microsoft Edge WebView2 Runtime 后重试。");
        }
    }

    /// <summary>
    /// --self-test：等页面把 __rrmReady 置为 true，确认桥接通了（页面首屏能拿到 games.list）。
    /// 结果写到数据目录的 ui-self-test.log，进程退出码 0/1。
    /// </summary>
    private async Task CompleteSelfTestAsync()
    {
        if (!selfTest)
        {
            return;
        }

        for (var attempt = 0; attempt < 80; attempt++)
        {
            var ready = await webView.ExecuteScriptAsync("window.__rrmReady === true");
            if (ready == "true")
            {
                var error = await webView.ExecuteScriptAsync("window.__rrmError || ''");
                var failed = error is not "\"\"";
                Log(failed ? "page-error: " + error : "ready");
                ExitCode = failed ? 1 : 0;
                Close();
                return;
            }

            await Task.Delay(250);
        }

        Log("timeout");
        ExitCode = 1;
        Close();
    }

    private void ShowFatal(string message)
    {
        Log("fatal: " + message.Replace(Environment.NewLine, " | "));

        if (selfTest)
        {
            ExitCode = 1;
            Close();
            return;
        }

        MessageBox.Show(this, message, "RRModManager", MessageBoxButtons.OK, MessageBoxIcon.Error);
        ExitCode = 2;
        Close();
    }

    private void Log(string message)
    {
        if (selfTestLogPath is null)
        {
            return;
        }

        try
        {
            File.AppendAllText(selfTestLogPath, $"{DateTime.Now:HH:mm:ss.fff} {message}{Environment.NewLine}");
        }
        catch (IOException)
        {
            // 自检日志写不进去不影响判定结果。
        }
    }

    private static string ReadVersion() =>
        typeof(MainForm).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    private static string? ReadMetadata(string key) =>
        typeof(MainForm).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => attribute.Key.Equals(key, StringComparison.OrdinalIgnoreCase))
            ?.Value;
}
