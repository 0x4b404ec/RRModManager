using System.Text;
using RRModManager.Core;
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

        // 更新后新进程会带这个参数启动：先删旧文件，再正常开界面。
        // 必须在拿数据目录锁之前——旧实例可能还没释放。
        if (ReadOption(args, "--post-update-cleanup") is { } cleanupTarget)
        {
            FolderReplacer.TryCleanup(cleanupTarget);
            return 0;
        }

        // 单实例判定放在 UI 初始化之前：浏览器拉起的第二个进程只做转发，不该加载 WinForms/WebView2。
        using var singleInstance = new SingleInstance(dataRoot);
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

            using var form = new MainForm(
                dataRoot,
                selfTest || selfTestJob || selfTestUpdate || selfTestDownload,
                route,
                selfTestJob,
                selfTestUpdate,
                nxmLink,
                selfTestDownload,
                gamesRoot);

            singleInstance.MessageReceived += link => form.BeginInvoke(() => form.HandleNexusLink(link));

            Application.Run(form);
            return form.ExitCode;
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
