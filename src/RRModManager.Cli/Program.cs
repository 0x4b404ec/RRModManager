using System.Text;

namespace RRModManager.Cli;

public static class Program
{
    public static int Main(string[] args)
    {
        try
        {
            Console.OutputEncoding = Encoding.UTF8;
        }
        catch (IOException)
        {
            // 重定向到无控制台的环境时可能失败，不影响功能。
        }

        return CliRunner.Run(args, Console.Out, Console.Error);
    }
}
