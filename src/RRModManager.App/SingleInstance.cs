using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;

namespace RRModManager.App;

/// <summary>
/// 单实例 + 命令行转发：第二个进程（浏览器拉起的 nxm://）把参数通过命名管道
/// 交给已经在跑的实例，然后自己退出。管道名按数据目录哈希，互不串台。
/// </summary>
internal sealed class SingleInstance : IDisposable
{
    private readonly Mutex mutex;
    private readonly string pipeName;
    private readonly CancellationTokenSource shutdown = new();

    public SingleInstance(string dataRoot)
    {
        var hash = Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(dataRoot.ToLowerInvariant())))[..16];
        pipeName = $"RRModManager-{hash}";

        mutex = new Mutex(initiallyOwned: true, name: $@"Local\{pipeName}", out var createdNew);
        IsFirstInstance = createdNew;

        if (IsFirstInstance)
        {
            _ = Task.Run(() => ServeAsync(shutdown.Token));
        }
    }

    public bool IsFirstInstance { get; }

    public event Action<string>? MessageReceived;

    /// <summary>把一行文本交给已运行的实例；连不上（没有实例）返回 false。</summary>
    public static bool TrySend(string dataRoot, string message, int timeoutMilliseconds = 4000)
    {
        var hash = Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(dataRoot.ToLowerInvariant())))[..16];

        try
        {
            using var client = new NamedPipeClientStream(".", $"RRModManager-{hash}", PipeDirection.Out);
            client.Connect(timeoutMilliseconds);
            using var writer = new StreamWriter(client, new UTF8Encoding(false)) { AutoFlush = true };
            writer.WriteLine(message);
            return true;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private async Task ServeAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await using var server = new NamedPipeServerStream(
                    pipeName,
                    PipeDirection.In,
                    maxNumberOfServerInstances: 1,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous);

                await server.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);

                using var reader = new StreamReader(server, Encoding.UTF8);
                var line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(line))
                {
                    MessageReceived?.Invoke(line);
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (IOException)
            {
                // 客户端提前断开：继续等下一条。
            }
        }
    }

    public void Dispose()
    {
        shutdown.Cancel();
        try
        {
            if (IsFirstInstance)
            {
                mutex.ReleaseMutex();
            }
        }
        finally
        {
            mutex.Dispose();
            shutdown.Dispose();
        }
    }
}
