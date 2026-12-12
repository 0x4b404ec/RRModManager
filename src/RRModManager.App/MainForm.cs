using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using RRModManager.Core;
using RRModManager.Core.Activities;
using RRModManager.Core.Application;
using RRModManager.Core.Archives;
using RRModManager.Core.Games;
using RRModManager.Core.Io;
using RRModManager.Core.Library;
using RRModManager.Core.Nexus;
using RRModManager.Core.Protocol;
using RRModManager.Core.Serialization;
using RRModManager.Core.State;
using RRModManager.Core.Steam;

namespace RRModManager.App;

/// <summary>
/// 极薄宿主：窗口 + WebView2 生命周期 + 消息转发。业务全在 Core，
/// 界面全在 web/，这里刻意不写任何 mod 相关逻辑。
/// </summary>
internal sealed class MainForm : Form
{
    private const string VirtualHost = "app.local";

    private readonly string dataRoot;
    private readonly string? gamesRoot;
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
    private readonly Stopwatch startupClock = Stopwatch.StartNew();
    private bool closeToTray;
    private bool allowExit;
    private NotifyIcon? trayIcon;
    private readonly List<DownloadEntry> downloads = [];
    private readonly Dictionary<string, CancellationTokenSource> downloadTokens = [];
    private bool pumpingDownloads;

    /// <summary>后台刷新"游戏是否运行"，UI 轮询只读缓存，不扫进程。</summary>
    private System.Threading.Timer? gameProcessTimer;

    public MainForm(
        string dataRoot,
        bool selfTest,
        string? route = null,
        bool selfTestJob = false,
        bool selfTestUpdate = false,
        string? pendingLink = null,
        bool selfTestDownload = false,
        string? gamesRoot = null)
    {
        this.dataRoot = dataRoot;
        this.gamesRoot = gamesRoot;
        this.selfTest = selfTest;
        this.selfTestJob = selfTestJob;
        this.selfTestUpdate = selfTestUpdate;
        this.selfTestDownload = selfTestDownload;
        this.route = route;
        this.pendingLink = pendingLink;
        selfTestGame = ParseGameKey(route);
        selfTestLogPath = selfTest || selfTestJob || selfTestUpdate ? Path.Combine(dataRoot, "ui-self-test.log") : null;

        var initialTheme = new UiSettingsStore(dataRoot).Get().Theme;
        var initialDark = ResolveDarkTheme(initialTheme);

        Text = "RRModManager";
        FormBorderStyle = FormBorderStyle.None;
        Width = 1200;
        Height = 800;
        MinimumSize = new Size(1100, 700);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = initialDark ? Color.FromArgb(17, 17, 19) : Color.FromArgb(246, 243, 241);
        Icon = LoadAppIcon();
        DoubleBuffered = true;

        webView = new WebView2 { Dock = DockStyle.Fill };
        splash = new SplashScreen(ReadVersion(), initialDark);
        Controls.Add(webView);
        Controls.Add(splash);
        splash.BringToFront();

        // 外部拖入交给 WebView2 处理；打开/下载时宿主拦截，拿到真实路径。
        webView.AllowExternalDrop = true;

        Load += async (_, _) => await OnLoadedAsync();
        HandleCreated += (_, _) => WindowChrome.Apply(this);
    }

    private readonly SplashScreen splash;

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
            parameters.Style |= 0x00020000; // WS_MINIMIZEBOX：任务栏按钮靠它判断能否"收起"
            parameters.Style |= 0x00080000; // WS_SYSMENU：系统菜单/任务栏收起所需的窗口语义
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
                startInfo.ArgumentList.Add("--wait-pid");
                startInfo.ArgumentList.Add(Environment.ProcessId.ToString());
                startInfo.ArgumentList.Add("--root");
                startInfo.ArgumentList.Add(dataRoot);
                if (!string.IsNullOrWhiteSpace(gamesRoot))
                {
                    startInfo.ArgumentList.Add("--games-root");
                    startInfo.ArgumentList.Add(gamesRoot);
                }

                try
                {
                    Process.Start(startInfo);
                    // close-to-tray can cancel Close(); restart must really exit.
                    allowExit = true;
                    Close();
                }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
                {
                    MessageBox.Show(
                        this,
                        "Restart failed: " + ex.Message + Environment.NewLine + "Close the app and open it again.",
                        "RRModManager",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Error);
                }

                return null;
            });
    }

    private static readonly Dictionary<string, string> IconCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 图标下载共用连接池：media.steampowered.com 在部分网络下握手要几秒，
    /// 每次新建 HttpClient 会把 TLS 握手重复一遍，启动时经常等不到图。
    /// </summary>
    private static readonly HttpClient IconHttpClient = CreateIconHttpClient();

    private static HttpClient CreateIconHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("RRModManager/1.0");
        return client;
    }

    private static readonly string[] IconHosts =
    [
        "media.steampowered.com",
        "cdn.cloudflare.steamstatic.com",
    ];

    /// <summary>Steam 安装根（注册表里的 SteamPath；取不到就用默认安装目录）。</summary>
    private static string? SteamRoot()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            if (key?.GetValue("SteamPath") is string path && !string.IsNullOrWhiteSpace(path))
            {
                return path;
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
        {
            // 读不到注册表就退回默认路径。
        }

        var fallback = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam");
        return Directory.Exists(fallback) ? fallback : null;
    }

    private static string SteamIconCacheDirectory(string dataRoot) =>
        Path.Combine(dataRoot, "cache", "steam");

    /// <summary>
    /// 找已缓存的商店方形图标。文件名带 <c>-icon</c>，与旧版缓存的横版头图
    /// <c>&lt;appid&gt;.jpg</c> 区分开，避免继续把横图塞进 72px 左栏。
    /// </summary>
    private static string? FindSteamIcon(string dataRoot, string appId)
    {
        var directory = SteamIconCacheDirectory(dataRoot);
        foreach (var extension in new[] { ".jpg", ".png", ".ico" })
        {
            var path = Path.Combine(directory, appId + "-icon" + extension);
            if (Fs.FileExists(path))
            {
                return path;
            }
        }

        return null;
    }

    /// <summary>按 URL 的真实扩展名落盘：icon 是 jpg，clienticon 是 ico。</summary>
    private static string SteamIconCachePath(string dataRoot, string appId, string url)
    {
        var extension = Path.GetExtension(new Uri(url).AbsolutePath).ToLowerInvariant();
        if (extension is not (".jpg" or ".png" or ".ico"))
        {
            extension = ".jpg";
        }

        return Path.Combine(SteamIconCacheDirectory(dataRoot), appId + "-icon" + extension);
    }

    /// <summary>先取 icon（jpg），失败再退 clienticon（ico）；两者都失败就留给 exe 图标。</summary>
    private static bool TryCacheSteamIcon(SteamAppInfo? info, string dataRoot, string appId)
    {
        if (info is null)
        {
            return false;
        }

        foreach (var url in new[] { info.IconUrl, info.ClientIconUrl })
        {
            foreach (var candidate in AlternateIconUrls(url))
            {
                if (TryCacheImage(candidate, SteamIconCachePath(dataRoot, appId, candidate)))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>主 CDN 被墙/超时时换一个镜像域名，路径不变。</summary>
    private static IEnumerable<string> AlternateIconUrls(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            yield break;
        }

        yield return url;

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            !uri.Host.Equals(IconHosts[0], StringComparison.OrdinalIgnoreCase))
        {
            yield break;
        }

        foreach (var host in IconHosts.Skip(1))
        {
            yield return $"https://{host}{uri.AbsolutePath}";
        }
    }

    /// <summary>识别 Steam AppID，抓一次商店头图缓存起来（左栏图标优先用它）。</summary>
    private void RegisterSteamHandlers(RrmSession session, JsonRpcDispatcher dispatcher)
    {
        dispatcher.On("steam.detect", parameters =>
        {
            var game = session.Games.GetRequired(RpcParams.RequireString(parameters, "gameKey"));
            var appId = SteamAppLocator.DetectAppId(game.GameDirectory, SteamRoot())
                        ?? game.SteamAppId
                        ?? GamePresets.Find(game.PresetId ?? string.Empty)?.SteamAppId;

            if (string.IsNullOrWhiteSpace(appId))
            {
                return new { found = false, appId = (string?)null, name = (string?)null, hasIcon = false };
            }

            game.SteamAppId = appId;
            session.Games.Save(game);

            SteamAppInfo? info;
            try
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
                info = new SteamAppInfoClient(http).FetchAsync(appId).GetAwaiter().GetResult();
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                info = null;
            }

            var hasIcon = TryCacheSteamIcon(info, session.DataRoot, appId);

            return new
            {
                found = true,
                appId,
                name = info?.Name,
                hasIcon,
            };
        });
    }

    /// <summary>启动时补全 Steam AppID 与方形图标（已识别的跳过，失败静默）。</summary>
    private async Task AutoDetectSteamAsync()
    {
        if (session is null)
        {
            return;
        }

        var changed = false;
        var games = session.Games.List();

        foreach (var game in games)
        {
            var appId = game.SteamAppId;

            if (string.IsNullOrWhiteSpace(appId))
            {
                appId = SteamAppLocator.DetectAppId(game.GameDirectory, SteamRoot())
                        ?? GamePresets.Find(game.PresetId ?? string.Empty)?.SteamAppId;

                if (string.IsNullOrWhiteSpace(appId))
                {
                    continue;
                }

                game.SteamAppId = appId;
                session.Games.Save(game);
                changed = true;
            }
        }

        // 各游戏并行取图：慢网络下单张就要几秒，串行会让最后一张等上十几秒。
        var pending = games
            .Where(game => !string.IsNullOrWhiteSpace(game.SteamAppId) &&
                           FindSteamIcon(session.DataRoot, game.SteamAppId!) is null)
            .Select(game => CacheSteamIconAsync(game.SteamAppId!))
            .ToList();

        if (pending.Count > 0)
        {
            var results = await Task.WhenAll(pending);
            changed |= results.Any(cached => cached);
        }

        if (changed && webView.CoreWebView2 is not null && !IsDisposed)
        {
            BeginInvoke((Action)(() => webView.ExecuteScriptAsync("window.dispatchEvent(new CustomEvent('rrm:changed'))")));
        }
    }

    private async Task<bool> CacheSteamIconAsync(string appId)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            var info = await new SteamAppInfoClient(http).FetchAsync(appId).ConfigureAwait(false);
            return TryCacheSteamIcon(info, session!.DataRoot, appId);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            // 网络失败就保持 exe 图标，下次启动再试。
            return false;
        }
    }

    /// <summary>
    /// 启动时检查已注册游戏的目录。换盘/移动目录后不静默失败，而是当场让用户重选；
    /// 选「否」只保留配置，部署时仍会以 game-directory-missing 阻塞。
    /// </summary>
    private void PromptMissingGameDirectories(RrmSession session)
    {
        foreach (var game in session.Games.List())
        {
            if (Directory.Exists(game.GameDirectory))
            {
                continue;
            }

            var choice = MessageBox.Show(
                this,
                $"游戏「{game.DisplayName}」的目录不存在：{Environment.NewLine}" +
                $"{game.GameDirectory}{Environment.NewLine}{Environment.NewLine}" +
                "是否现在重新选择游戏目录？" + Environment.NewLine +
                "选择「否」会保留配置，但该游戏暂时无法部署。",
                "游戏目录缺失",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning);

            if (choice == DialogResult.Yes)
            {
                PromptForGameDirectory(session, game);
            }
        }
    }

    private bool PromptForGameDirectory(RrmSession session, GameDefinition game)
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = $"选择「{game.DisplayName}」的游戏目录",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = false,
        };

        if (Directory.Exists(game.GameDirectory))
        {
            dialog.SelectedPath = game.GameDirectory;
        }

        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return false;
        }

        try
        {
            session.SetGameDirectory(game.Key, dialog.SelectedPath);
            return true;
        }
        catch (Exception ex) when (ex is RrmException or IOException or ArgumentException)
        {
            MessageBox.Show(this, ex.Message, "无法使用该目录", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
    }

    private void NotifyPage(string eventName, object detail)
    {
        if (IsDisposed || webView.CoreWebView2 is null)
        {
            return;
        }

        var json = JsonSerializer.Serialize(detail, JsonIo.Compact);
        _ = webView.ExecuteScriptAsync(
            $"window.dispatchEvent(new CustomEvent('{eventName}', {{ detail: {json} }}))");
    }

    private static bool TryGetLocalPath(string uriText, out string path)
    {
        path = string.Empty;
        if (!Uri.TryCreate(uriText, UriKind.Absolute, out var uri) || !uri.IsFile)
        {
            return false;
        }

        path = uri.LocalPath;
        return path.Length > 0;
    }

    private void HandleDroppedPath(string path)
    {
        if (!Fs.DirectoryExists(path) &&
            !(Fs.FileExists(path) && ArchiveExtractor.IsSupportedArchive(path)))
        {
            return;
        }

        NotifyPage("rrm:drop", new { paths = new[] { path } });
    }

    private static bool TryCacheImage(string url, string destination)
    {
        try
        {
            if (Fs.FileExists(destination))
            {
                return true;
            }

            Fs.EnsureDirectory(Path.GetDirectoryName(destination)!);
            var bytes = IconHttpClient.GetByteArrayAsync(url).GetAwaiter().GetResult();
            if (bytes.Length == 0)
            {
                return false;
            }

            var temp = destination + ".tmp";
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, destination, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException)
        {
            return false;
        }
    }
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
                // 有 Steam 方形图标缓存就优先用，否则退到 exe 图标。
                if (!string.IsNullOrWhiteSpace(game.SteamAppId))
                {
                    var cached = FindSteamIcon(session.DataRoot, game.SteamAppId);
                    if (cached is not null)
                    {
                        // icon 是 JPEG、clienticon 是 ICO：data URL 的 MIME 必须配套，否则解码失败退回字母块。
                        var mime = Path.GetExtension(cached).ToLowerInvariant() switch
                        {
                            ".png" => "image/png",
                            ".ico" => "image/x-icon",
                            _ => "image/jpeg",
                        };
                        icons[game.Key] = $"data:{mime};base64," +
                                          Convert.ToBase64String(File.ReadAllBytes(cached));
                        continue;
                    }
                }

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
            "任务会进入下载中心，按顺序执行；完成后可在 mod 库确认并部署。",
            "Nexus 下载",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Question);

        if (confirm == DialogResult.Yes)
        {
            downloads.Add(new DownloadEntry
            {
                Label = $"Mod {link.ModId}",
                GameKey = game.Key,
                ModId = link.ModId,
                FileId = link.FileId,
                Key = link.Key,
                Expires = link.Expires,
            });

            PostDownloadsState();
            _ = PumpDownloadsAsync();
        }
    }

    private void HandlePendingLink()
    {
        if (pendingLink is null || linkHandled)
        {
            return;
        }

        linkHandled = true;
        HandleNexusLink(pendingLink);
    }

    /// <summary>顺序执行下载队列；进度与状态通过 downloads.state 推给页面。</summary>
    private async Task PumpDownloadsAsync()    {
        if (pumpingDownloads)
        {
            return;
        }

        pumpingDownloads = true;
        try
        {
            while (downloads.FirstOrDefault(entry => entry.Status == "queued") is { } entry)
            {
                entry.Status = "running";
                PostDownloadsState();

                var cancellation = new CancellationTokenSource();
                downloadTokens[entry.Id] = cancellation;

                try
                {
                    var apiKey = new NexusCredentialStore(dataRoot).Load();
                    if (string.IsNullOrWhiteSpace(apiKey))
                    {
                        throw new RrmException("还没有保存 Nexus API key（设置 → Nexus 账号）");
                    }

                    var client = new NexusClient(
                        new HttpClient { Timeout = TimeSpan.FromMinutes(10) },
                        apiKey,
                        ReadVersion(),
                        entry.Key,
                        entry.Expires);

                    var installer = new NexusInstaller(client, session!, Path.Combine(dataRoot, "tmp", "nexus"));
                    var result = await installer.InstallAsync(
                        entry.GameKey,
                        entry.ModId,
                        entry.FileId,
                        enable: true,
                        progress: new EntryProgress(this, entry),
                        cancellationToken: cancellation.Token);

                    entry.Status = "done";
                    entry.Version = result.Version.Version;
                    entry.Note = result.Warning;
                    entry.Received = entry.Total ?? entry.Received;
                    entry.SavedArchive = result.SavedArchivePath;

                    if (webView.CoreWebView2 is not null)
                    {
                        await webView.ExecuteScriptAsync("window.dispatchEvent(new CustomEvent('rrm:changed'))");
                    }
                }
                catch (OperationCanceledException)
                {
                    if (entry.PauseRequested)
                    {
                        entry.Status = "paused";
                        entry.Error = null;
                    }
                    else
                    {
                        entry.Status = "cancelled";
                        entry.Error = "已取消并清理未完成的文件";
                        CleanupPartialDownloads();
                    }
                }
                catch (Exception ex)
                {
                    entry.Status = "failed";
                    entry.Error = ex.Message;
                }
                finally
                {
                    downloadTokens.Remove(entry.Id);
                    cancellation.Dispose();
                    entry.PauseRequested = false;
                }

                PostDownloadsState();
            }
        }
        finally
        {
            pumpingDownloads = false;
            PostDownloadsState();
        }
    }

    private void PostDownloadsState()
    {
        if (IsDisposed)
        {
            return;
        }

        if (InvokeRequired)
        {
            BeginInvoke((Action)PostDownloadsState);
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
            method = "downloads.state",
            @params = new { items = DownloadsDto() },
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

    private object[] DownloadsDto() => downloads.Select(entry => (object)new
    {
        entry.Id,
        entry.Label,
        entry.GameKey,
        entry.Status,
        entry.Received,
        entry.Total,
        entry.Error,
        entry.Note,
        entry.Version,
        entry.SavedArchive,
    }).ToArray();

    /// <summary>在资源管理器里打开数据目录/游戏目录下的路径（只允许这两个范围）。</summary>
    private void RegisterShellHandlers(RrmSession session, JsonRpcDispatcher dispatcher)
    {
        bool Allowed(string fullPath) =>
            fullPath.StartsWith(Path.GetFullPath(session.DataRoot), StringComparison.OrdinalIgnoreCase) ||
            session.Games.List().Any(game =>
                fullPath.StartsWith(Path.GetFullPath(game.GameDirectory), StringComparison.OrdinalIgnoreCase));

        void Reveal(string path)
        {
            var full = Path.GetFullPath(path);
            if (!Allowed(full))
            {
                throw new UsageException("只允许打开数据目录或游戏目录下的路径");
            }

            if (Fs.DirectoryExists(full))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{full}\"") { UseShellExecute = false });
            }
            else if (Fs.FileExists(full))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{full}\"") { UseShellExecute = false });
            }
        }

        dispatcher
            .On("shell.openPath", parameters =>
            {
                Reveal(RpcParams.RequireString(parameters, "path"));
                return null;
            })
            .On("shell.openModFiles", parameters =>
            {
                var gameKey = RpcParams.RequireString(parameters, "gameKey");
                var library = session.LibraryFor(gameKey);
                var modId = session.ResolveModId(gameKey, RpcParams.RequireString(parameters, "modId"));
                var mod = library.Get(modId);

                // 懒加载包没有 staging files 目录：直接定位到来源压缩包。
                if (mod?.PackagePath is { Length: > 0 } package)
                {
                    if (Fs.DirectoryExists(package))
                    {
                        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{package}\"") { UseShellExecute = false });
                        return null;
                    }

                    if (Fs.FileExists(package))
                    {
                        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{package}\"") { UseShellExecute = false });
                        return null;
                    }
                }

                Reveal(library.FilesDirectory(modId));
                return null;
            })
            .On("shell.openDownloads", parameters =>
            {
                var gameKey = RpcParams.GetString(parameters, "gameKey");
                var path = string.IsNullOrWhiteSpace(gameKey)
                    ? session.GamesDirectory
                    : session.LibraryFor(gameKey).ModsDirectory;

                Dir2Create(path);
                Reveal(path);
                return null;
            })
            .On("shell.openGameFolder", parameters =>
            {
                Reveal(session.Games.GetRequired(RpcParams.RequireString(parameters, "gameKey")).GameDirectory);
                return null;
            })
            .On("shell.launchGame", parameters =>
            {
                var game = session.Games.GetRequired(RpcParams.RequireString(parameters, "gameKey"));
                var appId = game.SteamAppId;
                if (string.IsNullOrWhiteSpace(appId))
                {
                    appId = SteamAppLocator.DetectAppId(game.GameDirectory, SteamRoot())
                            ?? GamePresets.Find(game.PresetId ?? string.Empty)?.SteamAppId;
                }

                if (string.IsNullOrWhiteSpace(appId) || !appId.All(char.IsDigit))
                {
                    throw new UsageException("没有识别到有效的 Steam AppID，请先在游戏页点「识别 Steam」");
                }

                try
                {
                    // 交给 Steam 启动，确保 Steam 的覆盖层、云存档和 DRM 正常生效。
                    Process.Start(new ProcessStartInfo($"steam://rungameid/{appId}")
                    {
                        UseShellExecute = true,
                    });
                }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
                {
                    throw new RrmException("无法通过 Steam 启动游戏: " + ex.Message);
                }

                return null;
            })
            .On("shell.openModPage", parameters =>
            {
                var gameKey = RpcParams.RequireString(parameters, "gameKey");
                var modId = session.ResolveModId(gameKey, RpcParams.RequireString(parameters, "modId"));
                var nexus = session.LibraryFor(gameKey).Get(modId)?.Nexus
                            ?? throw new UsageException("这个 mod 是手动导入的，没有 Nexus 资源页");

                var scopedId = string.IsNullOrWhiteSpace(nexus.GameScopedId) ? nexus.ModId : nexus.GameScopedId;
                var url = $"https://www.nexusmods.com/{nexus.GameDomain}/mods/{scopedId}";

                // 只允许打开 Nexus 页面：来源字段是可手改的 JSON，不能让它变成任意命令/网址跳板。
                if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
                    !uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase) ||
                    !uri.Host.Equals("www.nexusmods.com", StringComparison.OrdinalIgnoreCase))
                {
                    throw new UsageException("Nexus 资源地址不合法");
                }

                Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
                return null;
            })
            .On("shell.openNexusSearch", parameters =>
            {
                var game = session.Games.GetRequired(RpcParams.RequireString(parameters, "gameKey"));
                var query = RpcParams.RequireString(parameters, "query");
                if (string.IsNullOrWhiteSpace(game.NexusDomain))
                {
                    throw new UsageException("这个游戏没有配置 Nexus 域名，无法打开资源页");
                }

                var url = $"https://www.nexusmods.com/{Uri.EscapeDataString(game.NexusDomain)}/search/?gsearch={Uri.EscapeDataString(query)}";
                if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
                    !uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase) ||
                    !uri.Host.Equals("www.nexusmods.com", StringComparison.OrdinalIgnoreCase))
                {
                    throw new UsageException("Nexus 搜索地址不合法");
                }

                Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
                return null;
            });
    }

    private static void Dir2Create(string path)
    {
        if (!Fs.DirectoryExists(path))
        {
            Fs.EnsureDirectory(path);
        }
    }

    private void RegisterDownloadHandlers(JsonRpcDispatcher dispatcher)
    {
        dispatcher
            .On("downloads.list", _ => new { items = DownloadsDto() })
            .On("downloads.pause", parameters =>
            {
                var id = RpcParams.RequireString(parameters, "id");
                var entry = downloads.FirstOrDefault(item => item.Id == id);
                if (entry is not null)
                {
                    entry.PauseRequested = true;
                    if (entry.Status == "running" && downloadTokens.TryGetValue(id, out var token))
                    {
                        token.Cancel();
                    }
                    else if (entry.Status == "queued")
                    {
                        entry.Status = "paused";
                    }
                }

                PostDownloadsState();
                return new { items = DownloadsDto() };
            })
            .On("downloads.resume", parameters =>
            {
                var id = RpcParams.RequireString(parameters, "id");
                var entry = downloads.FirstOrDefault(item => item.Id == id);
                if (entry is not null && entry.Status is "paused" or "cancelled" or "failed")
                {
                    entry.Status = "queued";
                    entry.Error = null;
                    PostDownloadsState();
                    _ = PumpDownloadsAsync();
                }

                return new { items = DownloadsDto() };
            })
            .On("downloads.cancel", parameters =>
            {
                var id = RpcParams.RequireString(parameters, "id");
                var entry = downloads.FirstOrDefault(item => item.Id == id);
                if (entry is null)
                {
                    return new { items = DownloadsDto() };
                }

                if (entry.Status == "queued")
                {
                    entry.Status = "cancelled";
                    entry.Error = "已取消（尚未开始下载）";
                }
                else if (entry.Status == "running" && downloadTokens.TryGetValue(id, out var token))
                {
                    token.Cancel();
                }

                PostDownloadsState();
                return new { items = DownloadsDto() };
            })
            .On("downloads.clear", _ =>
            {
                downloads.RemoveAll(entry => entry.Status is "done" or "failed" or "cancelled");
                PostDownloadsState();
                return new { items = DownloadsDto() };
            });
    }

    /// <summary>取消后清掉没下完的片段，避免下次误续传一份被放弃的文件。</summary>
    private void CleanupPartialDownloads()
    {
        try
        {
            var temp = Path.Combine(dataRoot, "tmp", "nexus");
            if (!Fs.DirectoryExists(temp))
            {
                return;
            }

            foreach (var file in Directory.EnumerateFiles(Fs.Long(temp), "*.part", SearchOption.TopDirectoryOnly))
            {
                Fs.DeleteFile(file);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 清理失败不影响主流程。
        }
    }

    /// <summary>验证下载中心链路：塞一条假任务并推状态，页面应出现左栏下载图标。</summary>
    private async Task RunDownloadNotificationSelfTestAsync()
    {
        downloads.Add(new DownloadEntry
        {
            Label = "selftest.zip",
            GameKey = "selftest",
            ModId = "0",
            Status = "running",
            Received = 2 * 1024 * 1024,
            Total = 4 * 1024 * 1024,
        });

        await Task.Run(PostDownloadsState);
        await Task.Delay(600);

        var icon = await webView.ExecuteScriptAsync(
            "document.querySelector('[data-rrm-download-icon]') !== null");
        var text = await webView.ExecuteScriptAsync(
            "(document.querySelector('[data-rrm-download-icon]')?.getAttribute('title') || '')");

        downloads.Clear();
        PostDownloadsState();
        Log($"download-ui icon={icon} title={text}");
        ExitCode = icon == "true" ? 0 : 1;
        Close();
    }

    private sealed class EntryProgress(MainForm form, DownloadEntry entry) : IProgress<OperationProgress>
    {
        private DateTime lastPost;

        public void Report(OperationProgress value)
        {
            if (value.Operation != ActivityNames.Download)
            {
                return;
            }

            if (value.Stage == "download")
            {
                entry.Received = value.Current ?? entry.Received;
                entry.Total = value.Total ?? entry.Total;
            }
            else if (value.Message is { Length: > 0 } name)
            {
                entry.Label = name;
            }

            // 进度回调很密，限制到 ~7 次/秒；状态变化由 Pump 单独推。
            if (DateTime.UtcNow - lastPost >= TimeSpan.FromMilliseconds(150))
            {
                lastPost = DateTime.UtcNow;
                form.PostDownloadsState();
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

    /// <summary>托盘：关闭到托盘后从这里恢复，或真正退出。</summary>
    private void SetupTray()
    {
        if (trayIcon is not null)
        {
            return;
        }

        var icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ?? SystemIcons.Application;
        var menu = new ContextMenuStrip();
        menu.Items.Add("打开 RRModManager", null, (_, _) => RestoreFromTray());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("退出", null, (_, _) =>
        {
            allowExit = true;
            Close();
        });

        trayIcon = new NotifyIcon
        {
            Icon = icon,
            Text = "RRModManager",
            Visible = true,
            ContextMenuStrip = menu,
        };

        trayIcon.DoubleClick += (_, _) => RestoreFromTray();
        trayIcon.MouseClick += (_, args) =>
        {
            // 托盘只负责"叫回来"，不做显示/隐藏切换；切换由任务栏按钮负责。
            if (args.Button == MouseButtons.Left)
            {
                RestoreFromTray();
            }
        };
    }

    private void RestoreFromTray()
    {
        Show();
        if (WindowState == FormWindowState.Minimized)
        {
            WindowState = FormWindowState.Normal;
        }

        Activate();
        WindowChrome.BringToForeground(Handle);
    }

    /// <summary>关闭按钮：按设置决定缩到托盘还是退出。托盘菜单的"退出"会绕过这个判断。</summary>
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!allowExit && e.CloseReason == CloseReason.UserClosing && closeToTray)
        {
            e.Cancel = true;
            Hide();
            trayIcon?.ShowBalloonTip(1500, "RRModManager", "已最小化到托盘，单击图标可恢复。", ToolTipIcon.Info);
            return;
        }

        base.OnFormClosing(e);
    }

    private void RefreshGameProcesses()
    {
        try
        {
            if (session is { } current)
            {
                GameProcessGuard.Refresh(current.Games.List());
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // 进程枚举是尽力而为：失败时保留上一次快照，下一次 tick 再试。
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            gameProcessTimer?.Dispose();
            gameProcessTimer = null;
            trayIcon?.Dispose();
            trayIcon = null;
        }

        base.Dispose(disposing);
    }

    /// <summary>页面切换"关闭到托盘"时同步给宿主。</summary>
    private void RegisterTrayHandlers(JsonRpcDispatcher dispatcher)
    {
        dispatcher.On("window.setCloseBehavior", parameters =>
        {
            closeToTray = RpcParams.GetBool(parameters, "closeToTray") ?? false;

            if (session is not null)
            {
                var settings = session.UiSettings.Get();
                settings.CloseToTray = closeToTray;
                session.UiSettings.Save(settings);
            }

            return new { closeToTray };
        });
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
            })
            .On("window.setTheme", parameters =>
            {
                var dark = RpcParams.GetBool(parameters, "dark") ?? true;
                BackColor = dark
                    ? Color.FromArgb(17, 17, 19)
                    : Color.FromArgb(246, 243, 241);
                return null;
            });
    }

    private async Task OnLoadedAsync()
    {
        try
        {
            splash.SetStep("准备运行环境");
            var webRoot = Path.Combine(AppContext.BaseDirectory, "wwwroot");
            if (!Directory.Exists(webRoot))
            {
                ShowFatal("找不到前端资源：wwwroot。\n先在 web/ 目录执行 npm install && npm run build，再重新编译。");
                return;
            }

            var session = this.session = new RrmSession(dataRoot, gamesRoot);
            closeToTray = session.UiSettings.Get().CloseToTray;
            gameProcessTimer = new System.Threading.Timer(
                _ => RefreshGameProcesses(),
                null,
                dueTime: TimeSpan.FromSeconds(1),
                period: TimeSpan.FromSeconds(3));
            SetupTray();
            FluffyScanner.CleanTemp(session.DataRoot);
            PromptMissingGameDirectories(session);
            Log($"stage session {startupClock.ElapsedMilliseconds}ms");

            // 旧版本卸载后可能留下空目录；启动时按受管路径清理一次（只删空目录）。
            foreach (var game in session.Games.List())
            {
                if (Directory.Exists(game.GameDirectory))
                {
                    session.PruneEmptyGameDirectories(game.Key);
                }
            }

            splash.SetStep("整理 mod 库");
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
            RegisterSteamHandlers(session, dispatcher);
            RegisterProtocolHandlers(dispatcher, session.DataRoot);
            RegisterTrayHandlers(dispatcher);
            RegisterDownloadHandlers(dispatcher);
            RegisterShellHandlers(session, dispatcher);

            // WebView2 的用户数据（缓存/Cookie）也放在数据目录里，保持便携、不写用户目录。
            splash.SetStep("加载界面");
            var environment = await CoreWebView2Environment.CreateAsync(
                browserExecutableFolder: null,
                userDataFolder: Path.Combine(dataRoot, "webview2"));
            Log($"stage webview-env {startupClock.ElapsedMilliseconds}ms");

            await webView.EnsureCoreWebView2Async(environment);
            Log($"stage webview-core {startupClock.ElapsedMilliseconds}ms");
            var core = webView.CoreWebView2;

            // 默认右键菜单是浏览器的（刷新/另存为/检查），在桌面应用里既突兀又容易误导：
            // 关掉它，由页面自己提供 mod 行的右键菜单。
            core.Settings.AreDefaultContextMenusEnabled = false;

            // 拖入文件：WebView2 会尝试打开/下载，拦下来拿真实路径。
            core.NewWindowRequested += (_, args) =>
            {
                if (TryGetLocalPath(args.Uri, out var path))
                {
                    args.Handled = true;
                    HandleDroppedPath(path);
                }
            };

            core.DownloadStarting += (_, args) =>
            {
                if (TryGetLocalPath(args.DownloadOperation.Uri, out var path))
                {
                    args.Cancel = true;
                    HandleDroppedPath(path);
                }
            };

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
                _ = HideSplashWhenReadyAsync();
                await CompleteSelfTestAsync();
                HandlePendingLink();
            };

            // 自检时把页面异常记到日志，避免只看到 timeout。
            if (selfTest || selfTestJob || selfTestUpdate || selfTestDownload)
            {
                core.ProcessFailed += (_, args) => Log($"process-failed: {args.ProcessFailedKind}");
            }

            // 页面首帧前注入主题，避免浅色模式先闪一下深色。
            var initialTheme = session.UiSettings.Get().Theme;
            await core.AddScriptToExecuteOnDocumentCreatedAsync(
                $"window.__rrmInitialTheme={JsonSerializer.Serialize(initialTheme)};");

            core.Navigate($"http://{VirtualHost}/index.html{RouteHash()}");
            splash.SetStep("读取游戏库");
            Log($"stage navigate {startupClock.ElapsedMilliseconds}ms");

            // 已注册但还没有 Steam 信息的游戏：后台自动识别一次，图标会自己升级。
            _ = Task.Run(AutoDetectSteamAsync);

            // Mods 里直接放入的压缩包：启动时后台识别一次，进入库时已就绪。
            _ = Task.Run(() =>
            {
                try
                {
                    var recognized = session.RecognizeModsAll();
                    var imported = recognized.Sum(item => item.Imported);
                    var removed = recognized.Sum(item => item.Removed);
                    if (imported > 0 || removed > 0)
                    {
                        Log($"recognize imported={imported} removed={removed}");
                        BeginInvoke((Action)(() =>
                        {
                            if (!webView.IsDisposed && webView.CoreWebView2 is { } coreForEvent)
                            {
                                _ = coreForEvent.ExecuteScriptAsync(
                                    "window.dispatchEvent(new Event('rrm:changed'))");
                            }
                        }));
                    }
                }
                catch (Exception ex) when (ex is RrmException or IOException or UnauthorizedAccessException)
                {
                    Log("recognize failed: " + ex.Message);
                }
            });
        }
        catch (Exception ex)
        {
            Log("failed: " + ex);
            ShowFatal("启动 WebView2 失败：" + ex.Message +
                      "\n\n如果系统缺少 WebView2 运行时，请安装 Microsoft Edge WebView2 Runtime 后重试。");
        }
    }

    private async Task HideSplashWhenReadyAsync()
    {
        var started = Stopwatch.StartNew();
        try
        {
            while (started.Elapsed < TimeSpan.FromSeconds(3))
            {
                var ready = await webView.ExecuteScriptAsync("window.__rrmReady === true");
                if (ready == "true")
                {
                    break;
                }

                await Task.Delay(50);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
            // 页面/宿主正在关闭：直接走淡出，不再查询。
        }

        splash.SetStep("完成");
        var remaining = 250 - (int)started.ElapsedMilliseconds;
        if (remaining > 0)
        {
            await Task.Delay(remaining);
        }

        await splash.FadeOutAsync();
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
                var timings = await webView.ExecuteScriptAsync(
                    "JSON.stringify(window.__rrmTimings || {})");
                Log((controls == "true" ? "ready" : "window-controls-missing") +
                    $" startupMs={startupClock.ElapsedMilliseconds} timings={timings} icons={icons} version={version}");
                ExitCode = controls == "true" ? 0 : 1;
                Close();
                return;
            }

            await Task.Delay(250);
        }

        Log("timeout " + await webView.ExecuteScriptAsync(
            "JSON.stringify({error: window.__rrmRuntimeError || null, text: (document.body.innerText||'').slice(0,300)})"));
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

        if (!splash.IsDisposed)
        {
            splash.ShowError(
                message,
                retry: () => Application.Restart(),
                exit: () =>
                {
                    ExitCode = 2;
                    Close();
                });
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

    private static bool ResolveDarkTheme(string? theme)
    {
        if (theme?.Equals("dark", StringComparison.OrdinalIgnoreCase) == true)
        {
            return true;
        }

        if (theme?.Equals("light", StringComparison.OrdinalIgnoreCase) == true)
        {
            return false;
        }

        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is not int light || light == 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    private static Icon? LoadAppIcon()
    {
        try
        {
            var executable = Environment.ProcessPath;
            return string.IsNullOrWhiteSpace(executable)
                ? null
                : Icon.ExtractAssociatedIcon(executable);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException)
        {
            return null;
        }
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
