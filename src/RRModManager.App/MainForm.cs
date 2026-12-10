using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using RRModManager.Core;
using RRModManager.Core.Activities;
using RRModManager.Core.Application;
using RRModManager.Core.Games;
using RRModManager.Core.Nexus;
using RRModManager.Core.Protocol;
using RRModManager.Core.Serialization;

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
    private readonly bool selfTestJob;
    private readonly bool selfTestUpdate;
    private readonly bool selfTestDownload;
    private readonly string? route;
    private readonly string? selfTestGame;
    private readonly string? pendingLink;
    private bool linkHandled;
    private readonly WebView2 webView;
    private readonly string? selfTestLogPath;
    private RrmSession? session;

    public MainForm(
        string dataRoot,
        bool selfTest,
        string? route = null,
        bool selfTestJob = false,
        bool selfTestUpdate = false,
        string? pendingLink = null,
        bool selfTestDownload = false)
    {
        this.dataRoot = dataRoot;
        this.selfTest = selfTest;
        this.selfTestJob = selfTestJob;
        this.selfTestUpdate = selfTestUpdate;
        this.selfTestDownload = selfTestDownload;
        this.route = route;
        this.pendingLink = pendingLink;
        selfTestGame = ParseGameKey(route);
        selfTestLogPath = selfTest || selfTestJob || selfTestUpdate ? Path.Combine(dataRoot, "ui-self-test.log") : null;

        Text = "RRModManager";
        FormBorderStyle = FormBorderStyle.None;
        Width = 1200;
        Height = 800;
        MinimumSize = new Size(900, 600);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(17, 17, 19);
        Icon = null;
        DoubleBuffered = true;

        webView = new WebView2 { Dock = DockStyle.Fill };
        Controls.Add(webView);
        Load += async (_, _) => await OnLoadedAsync();
        HandleCreated += (_, _) => WindowChrome.Apply(this);
    }

    public int ExitCode { get; private set; }

    /// <summary>
    /// 无边框 + WS_THICKFRAME：让 Win11 给圆角/阴影/贴边布局，同时保留四边缩放。
    /// 标题栏由页面自己画，系统不会画出 caption。
    /// </summary>
    protected override CreateParams CreateParams
    {
        get
        {
            var parameters = base.CreateParams;
            parameters.Style |= 0x00040000; // WS_THICKFRAME
            return parameters;
        }
    }

    /// <summary>无边框时需要自己补四边缩放；其余消息交给默认处理。</summary>
    protected override void WndProc(ref Message message)
    {
        if (WindowChrome.IsResizeMessage(message))
        {
            var hit = WindowChrome.HitTestFromLParam(this, message.LParam);
            if (hit != 0)
            {
                message.Result = hit;
                return;
            }
        }

        base.WndProc(ref message);
    }

    /// <summary>注册窗口控制方法——属于宿主能力，不该塞进 Core 的 RPC 服务。</summary>
    private void RegisterWindowHandlers(JsonRpcDispatcher dispatcher)
    {
        dispatcher
            .On("window.minimize", _ =>
            {
                WindowState = FormWindowState.Minimized;
                return null;
            })
            .On("window.toggleMaximize", _ =>
            {
                WindowState = WindowState == FormWindowState.Maximized
                    ? FormWindowState.Normal
                    : FormWindowState.Maximized;
                return new { maximized = WindowState == FormWindowState.Maximized };
            })
            .On("window.close", _ =>
            {
                Close();
                return null;
            })
            .On("window.drag", _ =>
            {
                WindowChrome.BeginDrag(this);
                return null;
            })
            .On("window.state", _ => new { maximized = WindowState == FormWindowState.Maximized })
            .On("window.restart", _ =>
            {
                // 更新后由页面调用：起新进程（顺带清理 *.old），再关掉当前窗口。
                // 用 ArgumentList：安装目录以反斜杠结尾，拼字符串会让引号被逃逸。
                var startInfo = new ProcessStartInfo(Environment.ProcessPath!)
                {
                    UseShellExecute = false,
                };
                startInfo.ArgumentList.Add("--post-update-cleanup");
                startInfo.ArgumentList.Add(AppContext.BaseDirectory);

                Process.Start(startInfo);
                Close();
                return null;
            });
    }

    private static readonly Dictionary<string, string> IconCache = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>
    /// 左栏图标：直接取游戏目录里最大那个 exe 的关联图标（RE 系与 UE 都适用）。
    /// 没有 exe 或取不到图标时返回空，页面会退回首字母色块。
    /// </summary>
    private void RegisterGameHandlers(RrmSession session, JsonRpcDispatcher dispatcher)
    {
        dispatcher.On("games.icons", _ =>
        {
            var icons = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var game in session.Games.List())
            {
                var icon = TryReadGameIcon(game.GameDirectory);
                if (icon is not null)
                {
                    icons[game.Key] = icon;
                }
            }

            return icons;
        });
    }

    /// <summary>nxm:// 链接入口：解析 → 找已注册游戏 → 确认 → 下载导入并启用。</summary>
    internal void HandleNexusLink(string url)
    {
        BringToFrontForLink();

        if (session is null)
        {
            return;
        }

        if (!NexusLink.TryParse(url, out var link, out var error))
        {
            MessageBox.Show(this, error ?? "无法解析链接", "Nexus 链接", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var game = session.Games.List().FirstOrDefault(game =>
            !string.IsNullOrWhiteSpace(game.NexusDomain) &&
            game.NexusDomain.Equals(link.GameDomain, StringComparison.OrdinalIgnoreCase));

        if (game is null)
        {
            var supported = string.Join("、", GamePresets.All
                .Select(preset => preset.NexusDomain)
                .Where(domain => !string.IsNullOrWhiteSpace(domain)));

            MessageBox.Show(
                this,
                $"还没有注册 Nexus 域名 '{link.GameDomain}' 的游戏。\r\n" +
                $"当前支持：{supported}\r\n\r\n" +
                "其它游戏请用浏览器手动下载压缩包，再执行 rrm import <压缩包> --game <key> 导入。",
                "Nexus 链接",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        var filePart = link.FileId is null ? string.Empty : $"\r\n文件 id: {link.FileId}";
        var confirm = MessageBox.Show(
            this,
            $"从 Nexus 下载 mod {link.ModId} 到「{game.DisplayName}」？{filePart}\r\n\r\n" +
            "下载后会自动导入并加入启用集合；部署仍需在界面里确认。",
            "Nexus 下载",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Question);

        if (confirm == DialogResult.Yes)
        {
            _ = InstallFromLinkAsync(game, link);
        }
    }

    /// <summary>验证"左栏下载进度"链路：宿主推一条假进度，页面上必须出现进度条。</summary>
    private async Task RunDownloadNotificationSelfTestAsync()
    {
        // 故意从线程池调用：验证宿主把通知切回 UI 线程（否则会抛 CoreWebView2 UI thread 错误）。
        await Task.Run(() => PostDownloadProgress("selftest.zip", new OperationProgress(
            ActivityNames.Download, "download", 2 * 1024 * 1024, 4 * 1024 * 1024, "selftest.zip")));

        await Task.Delay(600);

        var present = await webView.ExecuteScriptAsync(
            "document.querySelector('[data-rrm-download]') !== null");
        var text = await webView.ExecuteScriptAsync(
            "(document.querySelector('[data-rrm-download]')?.textContent || '').trim()");

        PostDownloadFinished("selftest.zip", ok: true);
        Log($"download-ui present={present} text={text}");
        ExitCode = present == "true" && text.Contains("50", StringComparison.Ordinal) ? 0 : 1;
        Close();
    }

    /// <summary>把后台下载进度推给页面：左栏底部显示进度条与文件名。</summary>
    private void PostDownloadProgress(string label, OperationProgress progress)
    {
        if (IsDisposed)
        {
            return;
        }

        // 进度回调可能来自线程池（Core 里 Progress<T> 没捕获到 UI 上下文），必须切回 UI 线程。
        if (InvokeRequired)
        {
            BeginInvoke((Action)(() => PostDownloadProgress(label, progress)));
            return;
        }

        var core = webView.CoreWebView2;
        if (core is null)
        {
            return;
        }

        var message = JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0",
            method = "download.progress",
            @params = new
            {
                label = progress.Message is { Length: > 0 } name ? name : label,
                received = progress.Current ?? 0,
                total = progress.Total,
            },
        }, JsonIo.Compact);

        try
        {
            core.PostWebMessageAsJson(message);
        }
        catch (InvalidOperationException)
        {
            // 窗口正在关闭。
        }
    }

    private void PostDownloadFinished(string label, bool ok)
    {
        if (IsDisposed)
        {
            return;
        }

        if (InvokeRequired)
        {
            BeginInvoke((Action)(() => PostDownloadFinished(label, ok)));
            return;
        }

        var core = webView.CoreWebView2;
        if (core is null)
        {
            return;
        }

        var message = JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0",
            method = "download.done",
            @params = new { label, ok },
        }, JsonIo.Compact);

        try
        {
            core.PostWebMessageAsJson(message);
        }
        catch (InvalidOperationException)
        {
        }
    }

    private void HandlePendingLink()    {
        if (pendingLink is null || linkHandled)
        {
            return;
        }

        linkHandled = true;
        HandleNexusLink(pendingLink);
    }

    private async Task InstallFromLinkAsync(GameDefinition game, NexusLink link)
    {
        UseWaitCursor = true;
        try
        {
            var apiKey = new NexusCredentialStore(dataRoot).Load();
            if (string.IsNullOrWhiteSpace(apiKey))
            {
                // 顺手把界面切到设置页，用户点一下就能去填 key。
                if (webView.CoreWebView2 is not null)
                {
                    await webView.ExecuteScriptAsync("location.hash = '#/home/settings'");
                }

                MessageBox.Show(
                    this,
                    "还没有保存 Nexus API key。\r\n已帮你打开「设置 → Nexus 账号」，粘贴 key 保存后再点一次下载。",
                    "Nexus 下载",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
                return;
            }

            var client = new NexusClient(
                new HttpClient { Timeout = TimeSpan.FromMinutes(10) },
                apiKey,
                ReadVersion(),
                link.Key,
                link.Expires);

            var installer = new NexusInstaller(client, session!, Path.Combine(dataRoot, "tmp", "nexus"));
            var result = await installer.InstallAsync(
                game.Key,
                link.ModId,
                link.FileId,
                enable: true,
                progress: new PageProgress(this, $"Mod {link.ModId}"));
            PostDownloadFinished($"Mod {link.ModId}", true);

            if (webView.CoreWebView2 is not null)
            {
                await webView.ExecuteScriptAsync("window.dispatchEvent(new CustomEvent('rrm:changed'))");
            }

            var warningText = string.IsNullOrWhiteSpace(result.Warning)
                ? string.Empty
                : $"\r\n\r\n注意：{result.Warning}";

            MessageBox.Show(
                this,
                $"已导入 {result.Mod.Name}（{result.Mod.Files.Count} 个文件），并加入启用集合。{warningText}\r\n到 mod 库确认后点部署。",
                "Nexus 下载",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            PostDownloadFinished($"Mod {link.ModId}", false);
            MessageBox.Show(this, "下载失败：" + ex.Message, "Nexus 下载", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            UseWaitCursor = false;
        }
    }

    private sealed class PageProgress(MainForm form, string label) : IProgress<OperationProgress>
    {
        public void Report(OperationProgress value)
        {
            if (value.Operation == ActivityNames.Download && value.Stage == "download")
            {
                form.PostDownloadProgress(label, value);
            }
        }
    }

    /// <summary>浏览器把链接交过来时窗口可能在后面/最小化：先把它叫到前面，否则用户以为"没反应"。</summary>
    private void BringToFrontForLink()
    {
        if (WindowState == FormWindowState.Minimized)
        {
            WindowState = FormWindowState.Normal;
        }

        Show();
        Activate();
        WindowChrome.BringToForeground(Handle);
    }

    /// <summary>nxm:// 的注册状态与开关（HKCU，随时可撤销）。</summary>
    private static void RegisterProtocolHandlers(JsonRpcDispatcher dispatcher, string dataRoot)
    {
        dispatcher
            .On("protocol.status", _ => ProtocolStatus(dataRoot))
            .On("protocol.set", parameters =>
            {
                var enabled = RpcParams.GetBool(parameters, "enabled") ?? false;
                var executable = Environment.ProcessPath ?? Application.ExecutablePath;

                if (enabled)
                {
                    ProtocolRegistration.Register(executable, dataRoot);
                }
                else
                {
                    ProtocolRegistration.Unregister();
                }

                return ProtocolStatus(dataRoot);
            });
    }

    private static object ProtocolStatus(string dataRoot)
    {
        var executable = Environment.ProcessPath ?? Application.ExecutablePath;
        return new
        {
            registered = ProtocolRegistration.IsRegistered(),
            command = ProtocolRegistration.CommandFor(executable, dataRoot),
        };
    }

    private static string? TryReadGameIcon(string gameDirectory)
    {
        try
        {
            var executable = Directory
                .EnumerateFiles(gameDirectory, "*.exe", SearchOption.TopDirectoryOnly)
                .Select(path => new FileInfo(path))
                .OrderByDescending(file => file.Length)
                .FirstOrDefault();

            if (executable is null)
            {
                return null;
            }

            var cacheKey = $"{executable.FullName}|{executable.LastWriteTimeUtc.Ticks}";
            if (IconCache.TryGetValue(cacheKey, out var cached))
            {
                return cached;
            }

            using var icon = Icon.ExtractAssociatedIcon(executable.FullName);
            if (icon is null)
            {
                return null;
            }

            using var bitmap = icon.ToBitmap();
            using var buffer = new MemoryStream();
            bitmap.Save(buffer, System.Drawing.Imaging.ImageFormat.Png);

            var dataUrl = "data:image/png;base64," + Convert.ToBase64String(buffer.ToArray());
            IconCache[cacheKey] = dataUrl;
            return dataUrl;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>WebView2 拿不到本地文件路径，导入必须由宿主弹系统对话框。</summary>
    private void RegisterFileHandlers(JsonRpcDispatcher dispatcher)    {
        dispatcher
            .On("file.pickArchive", _ =>
            {
                using var dialog = new OpenFileDialog
                {
                    Title = "选择 mod 压缩包",
                    Filter = "mod 压缩包|*.zip;*.7z;*.rar;*.tar;*.gz;*.tgz;*.bz2;*.xz|所有文件|*.*",
                    CheckFileExists = true,
                };

                return dialog.ShowDialog(this) == DialogResult.OK ? dialog.FileName : null;
            })
            .On("file.pickFolder", _ =>
            {
                using var dialog = new FolderBrowserDialog
                {
                    Description = "选择已解包的 mod 目录",
                    UseDescriptionForTitle = true,
                };

                return dialog.ShowDialog(this) == DialogResult.OK ? dialog.SelectedPath : null;
            })
            .On("shell.openUrl", parameters =>
            {
                var url = RpcParams.RequireString(parameters, "url");
                if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
                    uri.Scheme is not ("http" or "https"))
                {
                    throw new UsageException("只允许打开 http/https 链接");
                }

                Process.Start(new ProcessStartInfo(uri.ToString()) { UseShellExecute = true });
                return null;
            });
    }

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

            var session = this.session = new RrmSession(dataRoot);
            var service = new RrmRpcService(session, new AppIdentity(
                ReadVersion(),
                ReadMetadata("Distribution") ?? "ui-dev",
                ReadCommit()));

            var dispatcher = service.Dispatcher;
            RegisterWindowHandlers(dispatcher);
            RegisterFileHandlers(dispatcher);

            var jobs = new JobRunner(webView, dispatcher);
            dispatcher.On("jobs.run", jobs.Start);
            RegisterGameHandlers(session, dispatcher);
            RegisterProtocolHandlers(dispatcher, session.DataRoot);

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

            core.NavigationCompleted += async (_, _) =>
            {
                await CompleteSelfTestAsync();
                HandlePendingLink();
            };

            core.Navigate($"http://{VirtualHost}/index.html{RouteHash()}");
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
        if (!selfTest && !selfTestJob && !selfTestUpdate && !selfTestDownload)
        {
            return;
        }

        for (var attempt = 0; attempt < 80; attempt++)
        {
            var ready = await webView.ExecuteScriptAsync("window.__rrmReady === true");
            if (ready == "true")
            {
                var error = await webView.ExecuteScriptAsync("window.__rrmError || ''");
                if (error is not "\"\"")
                {
                    Log("page-error: " + error);
                    ExitCode = 1;
                    Close();
                    return;
                }

                if (selfTestUpdate)
                {
                    await RunUpdateSelfTestAsync();
                    return;
                }

                if (selfTestDownload)
                {
                    await RunDownloadNotificationSelfTestAsync();
                    return;
                }

                if (selfTestJob)
                {
                    await RunJobSelfTestAsync();
                    return;
                }

                var controls = await webView.ExecuteScriptAsync(
                    "document.querySelector('[data-rrm-window-controls]') !== null");
                var icons = await webView.ExecuteScriptAsync(
                    "document.querySelectorAll('img[data-rrm-game-icon]').length");
                var version = await webView.ExecuteScriptAsync(
                    "(document.querySelector('[data-rrm-rail-version]')?.textContent || '').trim()");
                Log((controls == "true" ? "ready" : "window-controls-missing") + $" icons={icons} version={version}");
                ExitCode = controls == "true" ? 0 : 1;
                Close();
                return;
            }

            await Task.Delay(250);
        }

        Log("timeout");
        ExitCode = 1;
        Close();
    }

    /// <summary>
    /// 端到端验证后台任务：通过真实桥发起 deploy.run，确认进度通知与 job.done 都回来了。
    /// 需要页面已加载、且 --route 指向某个游戏。
    /// </summary>
    private async Task RunJobSelfTestAsync()
    {
        if (string.IsNullOrWhiteSpace(selfTestGame))
        {
            Log("job-missing-game");
            ExitCode = 1;
            Close();
            return;
        }

        var script = $$"""
            (() => {
              window.__rrmJobResult = 'running';
              window.__rrmJobProgress = null;
              window.chrome.webview.addEventListener('message', (e) => {
                const m = e.data || {};
                if (m.method === 'job.progress') window.__rrmJobProgress = m.params;
                if (m.method === 'job.done') window.__rrmJobResult = m.params;
              });
              window.chrome.webview.postMessage({
                jsonrpc: '2.0', id: 901, method: 'jobs.run',
                params: { method: 'deploy.run', params: { gameKey: '{{selfTestGame}}' } }
              });
            })();
            """;

        await webView.ExecuteScriptAsync(script);

        for (var attempt = 0; attempt < 80; attempt++)
        {
            var state = await webView.ExecuteScriptAsync(
                "window.__rrmJobResult === 'running' ? 'running' : JSON.stringify(window.__rrmJobResult)");
            var progress = await webView.ExecuteScriptAsync("JSON.stringify(window.__rrmJobProgress)");

            if (state is not "\"running\"")
            {
                var ok = state.Contains("written", StringComparison.Ordinal) &&
                         state.Contains("jobId", StringComparison.Ordinal) &&
                         progress is not null and not "null";
                Log($"job-done result={state} progress={progress}");
                ExitCode = ok ? 0 : 1;
                Close();
                return;
            }

            await Task.Delay(250);
        }

        Log($"job-timeout progress={await webView.ExecuteScriptAsync("JSON.stringify(window.__rrmJobProgress)")}");
        ExitCode = 1;
        Close();
    }

    private static string? ParseGameKey(string? route)
    {
        if (string.IsNullOrWhiteSpace(route))
        {
            return null;
        }

        var parts = route.TrimStart('#', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2 && parts[0].Equals("game", StringComparison.OrdinalIgnoreCase)
            ? parts[1]
            : null;
    }

    /// <summary>
    /// 端到端验证自更新：通过真实桥执行 update.apply（下载→校验→整目录替换）。
    /// 需要外部把 RRM_UPDATE_API 指向 mock/镜像源。
    /// </summary>
    private async Task RunUpdateSelfTestAsync()
    {
        var script = """
            (() => {
              window.__rrmUpdateResult = 'running';
              window.chrome.webview.addEventListener('message', (e) => {
                const m = e.data || {};
                if (m.method === 'job.done') window.__rrmUpdateResult = m.params;
              });
              window.chrome.webview.postMessage({
                jsonrpc: '2.0', id: 902, method: 'jobs.run',
                params: { method: 'update.apply', params: {} }
              });
            })();
            """;

        await webView.ExecuteScriptAsync(script);

        for (var attempt = 0; attempt < 120; attempt++)
        {
            var state = await webView.ExecuteScriptAsync(
                "window.__rrmUpdateResult === 'running' ? 'running' : JSON.stringify(window.__rrmUpdateResult)");

            if (state is not "\"running\"")
            {
                var ok = state.Contains("filesWritten", StringComparison.Ordinal) &&
                         !state.Contains("error", StringComparison.Ordinal);
                Log($"update-done result={state}");
                ExitCode = ok ? 0 : 1;
                Close();
                return;
            }

            await Task.Delay(250);
        }

        Log("update-timeout");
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

    /// <summary>把 --route /game/re4/mods 变成 #/game/re4/mods；没有就留在首页。</summary>
    private string RouteHash()
    {
        if (string.IsNullOrWhiteSpace(route))
        {
            return string.Empty;
        }

        var trimmed = route.Trim();
        return trimmed.StartsWith('#') ? trimmed : "#" + (trimmed.StartsWith('/') ? trimmed : "/" + trimmed);
    }

    private static string ReadVersion() =>
        typeof(MainForm).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    private static string? ReadCommit()
    {
        var informational = typeof(MainForm).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (informational is null)
        {
            return null;
        }

        var plus = informational.IndexOf('+');
        return plus >= 0 && plus + 1 < informational.Length ? informational[(plus + 1)..] : null;
    }

    private static string? ReadMetadata(string key) =>
        typeof(MainForm).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => attribute.Key.Equals(key, StringComparison.OrdinalIgnoreCase))
            ?.Value;
}
