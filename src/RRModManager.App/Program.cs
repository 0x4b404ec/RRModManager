using RRModManager.Core;
using RRModManager.Core.State;

namespace RRModManager.App;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();

        var selfTest = args.Any(arg => arg.Equals("--self-test", StringComparison.OrdinalIgnoreCase));
        var selfTestJob = args.Any(arg => arg.Equals("--self-test-job", StringComparison.OrdinalIgnoreCase));
        var route = ReadOption(args, "--route");
        var dataRoot = ResolveDataRoot(args);

        DataRootLock? writeLock = null;
        try
        {
            // GUI 全程持有写锁：CLI 的写命令会明确提示"被占用"，而不是和界面抢 state。
            writeLock = DataRootLock.Acquire(dataRoot);

            using var form = new MainForm(dataRoot, selfTest || selfTestJob, route, selfTestJob);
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
