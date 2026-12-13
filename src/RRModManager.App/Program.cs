using System.Diagnostics;
using System.Text;
using System.Threading;
using RRModManager.Core;
using RRModManager.Core.Io;
using RRModManager.Core.State;
using RRModManager.Core.Updates;

namespace RRModManager.App;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var dataRoot = ResolveDataRoot(args);
        var nxmLink = ReadOption(args, "--nxm");

        // 显式注册/注销 nxm://：给脚本与会话外的排错用，不需要开界面。
        // 放在单实例判定之前，避免"程序已经开着时注册命令被当作转发请求"。
        if (args.Any(arg => arg.Equals("--register-nxm", StringComparison.OrdinalIgnoreCase)))
        {
            ProtocolRegistration.Register(Environment.ProcessPath!, dataRoot);
            return 0;
        }

        if (args.Any(arg => arg.Equals("--unregister-nxm", StringComparison.OrdinalIgnoreCase)))
        {
            ProtocolRegistration.Unregister();
            return 0;
        }

        AppLog.Write(dataRoot, "process-start");

        // 更新后新进程会带这个参数启动：先等旧实例退出，删掉 *.old，再继续正常开界面。
        // 之前这里直接 return 0，导致点「重启生效」只清理文件、不启动新版本。
        if (ReadOption(args, "--post-update-cleanup") is { } cleanupTarget)
        {
            AppLog.Write(dataRoot, "post-update-cleanup-start");
            var oldProcessExited = WaitForProcessExit(ReadOption(args, "--wait-pid"));
            AppLog.Write(dataRoot, $"post-update-old-process-exited exited={oldProcessExited}");
            FolderReplacer.TryCleanup(cleanupTarget);
            TryCleanupUpdateStaging(dataRoot);
            AppLog.Write(dataRoot, "post-update-cleanup-done");
        }

        // 单实例判定放在 UI 初始化之前：浏览器拉起的第二个进程只做转发，不该加载 WinForms/WebView2。
        using var singleInstance = new SingleInstance(dataRoot);
        AppLog.Write(dataRoot, $"single-instance first={singleInstance.IsFirstInstance}");
        if (!singleInstance.IsFirstInstance)
        {
            if (nxmLink is not null)
            {
                SingleInstance.TrySend(dataRoot, nxmLink);
            }

            return 0;
        }

        ApplicationConfiguration.Initialize();

        var selfTest = args.Any(arg => arg.Equals("--self-test", StringComparison.OrdinalIgnoreCase));
        var selfTestJob = args.Any(arg => arg.Equals("--self-test-job", StringComparison.OrdinalIgnoreCase));
        var selfTestUpdate = args.Any(arg => arg.Equals("--self-test-update", StringComparison.OrdinalIgnoreCase));
        var selfTestDownload = args.Any(arg => arg.Equals("--self-test-download", StringComparison.OrdinalIgnoreCase));
        var route = ReadOption(args, "--route");
        var gamesRoot = ResolveGamesRoot(args, dataRoot);

        DataRootLock? writeLock = null;
        try
        {
            // GUI 全程持有写锁：CLI 的写命令会明确提示"被占用"，而不是和界面抢 state。
            writeLock = DataRootLock.Acquire(dataRoot);
            AppLog.Write(dataRoot, "data-lock-acquired");

            using var form = new MainForm(
                dataRoot,
                selfTest || selfTestJob || selfTestUpdate || selfTestDownload,
                route,
                selfTestJob,
                selfTestUpdate,
                nxmLink,
                selfTestDownload,
                gamesRoot);
            AppLog.Write(dataRoot, "main-form-created");

            singleInstance.MessageReceived += link => form.BeginInvoke(() => form.HandleNexusLink(link));

            Application.Run(form);
            var exitCode = form.ExitCode;
            AppLog.Write(dataRoot, $"application-exit code={exitCode}");

            // WebView2/NotifyIcon 的 Dispose 偶尔会卡住，窗口已经关闭但进程不退；
            // 给正常退出也挂一个后台看门狗，避免留下一个没有界面的 RRModManager.exe。
            var shutdownWatchdog = new Thread(() =>
            {
                Thread.Sleep(5000);
                Environment.Exit(exitCode);
            })
            { IsBackground = true };
            shutdownWatchdog.Start();

            form.Dispose();
            return exitCode;
        }
        catch (RrmException ex)
        {
            if (selfTest || selfTestJob || selfTestUpdate)
            {
                Console.Error.WriteLine(ex.Message);
            }
            else
            {
                MessageBox.Show(ex.Message, "RRModManager", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }

            return ex.ExitCode;
        }
        finally
        {
            writeLock?.Dispose();
        }
    }

    private static string ResolveDataRoot(string[] args)
    {
        var fromArgs = ReadOption(args, "--root");
        if (!string.IsNullOrWhiteSpace(fromArgs))
        {
            return Path.GetFullPath(fromArgs);
        }

        var fromEnvironment = Environment.GetEnvironmentVariable("RRM_ROOT");
        return string.IsNullOrWhiteSpace(fromEnvironment)
            ? Path.Combine(AppContext.BaseDirectory, "data")
            : Path.GetFullPath(fromEnvironment);
    }

    private static string ResolveGamesRoot(string[] args, string dataRoot)
    {
        var explicitGamesRoot = ReadOption(args, "--games-root");
        if (!string.IsNullOrWhiteSpace(explicitGamesRoot))
        {
            return Path.GetFullPath(explicitGamesRoot);
        }

        var explicitRoot = ReadOption(args, "--root");
        if (string.IsNullOrWhiteSpace(explicitRoot))
        {
            explicitRoot = Environment.GetEnvironmentVariable("RRM_ROOT");
        }

        // 默认与 exe 同级；显式 --root / RRM_ROOT 时保持 <root>/Games，方便整体搬移。
        return string.IsNullOrWhiteSpace(explicitRoot)
            ? Path.Combine(AppContext.BaseDirectory, "Games")
            : Path.Combine(dataRoot, "Games");
    }

    /// <summary>等旧实例释放单实例锁与数据目录锁，避免新进程把自己当成第二个实例直接退出。</summary>
    private static void TryCleanupUpdateStaging(string dataRoot)
    {
        try
        {
            Fs.DeleteDirectory(Path.Combine(dataRoot, "updates"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 更新已应用；残留临时包下次启动还能再清，不影响启动。
        }
    }

    private static bool WaitForProcessExit(string? pidText)
    {
        if (!int.TryParse(pidText, out var pid))
        {
            return true;
        }

        try
        {
            using var process = Process.GetProcessById(pid);
            return process.WaitForExit(15000);
        }
        catch (ArgumentException)
        {
            // 旧进程已经退出。
            return true;
        }
        catch (InvalidOperationException)
        {
            // 进程在查询期间退出。
            return true;
        }
    }

    private static string? ReadOption(string[] args, string name)
    {
        for (var index = 0; index < args.Length - 1; index++)
        {
            if (args[index].Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return args[index + 1];
            }
        }

        return null;
    }
}
