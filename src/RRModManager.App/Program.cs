using RRModManager.Core;
using RRModManager.Core.State;

namespace RRModManager.App;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();

        // 更新后新进程会带这个参数启动：先删旧文件，再正常开界面。
        // 必须在拿数据目录锁之前——旧实例可能还没释放。
        if (ReadOption(args, "--post-update-cleanup") is { } cleanupTarget)
        {
            Core.Updates.FolderReplacer.TryCleanup(cleanupTarget);
            return 0;
        }

        var selfTest = args.Any(arg => arg.Equals("--self-test", StringComparison.OrdinalIgnoreCase));
        var selfTestJob = args.Any(arg => arg.Equals("--self-test-job", StringComparison.OrdinalIgnoreCase));
        var selfTestUpdate = args.Any(arg => arg.Equals("--self-test-update", StringComparison.OrdinalIgnoreCase));
        var route = ReadOption(args, "--route");
        var dataRoot = ResolveDataRoot(args);

        DataRootLock? writeLock = null;
        try
        {
            // GUI 全程持有写锁：CLI 的写命令会明确提示"被占用"，而不是和界面抢 state。
            writeLock = DataRootLock.Acquire(dataRoot);

            using var form = new MainForm(dataRoot, selfTest || selfTestJob || selfTestUpdate, route, selfTestJob, selfTestUpdate);
            Application.Run(form);
            return form.ExitCode;
        }
        catch (RrmException ex)
        {
            if (selfTest)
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
