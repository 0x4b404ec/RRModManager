using System.Reflection;
using RRModManager.Core.Activities;

namespace RRModManager.Core.Updates;

/// <summary>
/// 更新门面：CLI 只跟它打交道。仓库地址、当前版本、分发形态都从这里读，
/// 便于以后换下载源或加签名而不改命令层。
/// </summary>
public sealed class UpdateService
{
    public const string DefaultRepository = "0x4b404ec/RRModManager";
    public const string RepositoryOverrideVariable = "RRM_UPDATE_REPO";
    public const string ApiBaseOverrideVariable = "RRM_UPDATE_API";

    public UpdateService(string dataRoot, string? repository = null, HttpClient? http = null)
    {
        DataRoot = dataRoot;
        Repository = ResolveRepository(repository);
        ApiBase = ResolveApiBase();
        Distribution = ReadMetadata("Distribution") ?? UpdateAssets.Development;
        VersionText = ReadVersion();
        Commit = ReadCommit();
        Http = http ?? CreateHttpClient();
    }

    public string DataRoot { get; }
    public string Repository { get; }

    /// <summary>默认 api.github.com；自建/镜像源可用 <c>RRM_UPDATE_API</c> 覆盖。</summary>
    public string ApiBase { get; }
    public string Distribution { get; }
    public string VersionText { get; }
    public string? Commit { get; }
    public HttpClient Http { get; }

    public SemanticVersion CurrentVersion =>
        SemanticVersion.TryParse(VersionText, out var version)
            ? version
            : new SemanticVersion(0, 0, 0);

    /// <summary>能不能自更新：必须是发布版（有分发形态），且进程本身是 exe（不是 dotnet run 的 dll）。</summary>
    public bool CanSelfUpdate =>
        UpdateAssets.IsKnownDistribution(Distribution) &&
        Environment.ProcessPath is { } path &&
        path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);

    public string StagingDirectory => Path.Combine(DataRoot, "updates");

    public Task<UpdateCheckResult> CheckAsync(CancellationToken cancellationToken = default) =>
        new UpdateChecker(Http, Repository, ApiBase).CheckAsync(CurrentVersion, cancellationToken);

    public Task<StagedUpdate> StageAsync(
        UpdateCheckResult check,
        CancellationToken cancellationToken = default,
        IProgress<OperationProgress>? progress = null) =>
        new UpdateDownloader(Http).StageAsync(check, Distribution, StagingDirectory, cancellationToken, progress);

    /// <summary>CLI 包替换单文件；UI 包替换整个安装目录（跳过 data/）。</summary>
    public AppliedUpdate Apply(StagedUpdate staged, IProgress<OperationProgress>? progress = null)
    {
        if (!CanSelfUpdate)
        {
            throw new RrmException(
                "当前不是发布版（或是通过 dotnet run 启动的），不能自更新。" +
                "请手动下载 Release 里的压缩包替换。");
        }

        if (staged.IsFolder)
        {
            return FolderReplacer.Apply(staged.PayloadDirectory, AppContext.BaseDirectory, progress);
        }

        progress?.Report(new OperationProgress("update", "替换", 1, 1, staged.ExecutablePath));
        var backup = ExeReplacer.Replace(Environment.ProcessPath!, staged.ExecutablePath);
        return new AppliedUpdate(backup, 1, 1, IsFolder: false);
    }

    private string ResolveRepository(string? explicitRepository)
    {
        var repository = explicitRepository;
        if (string.IsNullOrWhiteSpace(repository))
        {
            repository = Environment.GetEnvironmentVariable(RepositoryOverrideVariable);
        }

        if (string.IsNullOrWhiteSpace(repository))
        {
            repository = DefaultRepository;
        }

        if (!repository.Contains('/'))
        {
            throw new RrmException($"仓库名必须是 owner/repo 形式: {repository}");
        }

        return repository;
    }

    private static string ResolveApiBase()
    {
        var value = Environment.GetEnvironmentVariable(ApiBaseOverrideVariable);
        return string.IsNullOrWhiteSpace(value) ? "https://api.github.com" : value.TrimEnd('/');
    }

    private static HttpClient CreateHttpClient()
    {
        // 不用 HttpClient.Timeout 限制整个请求：70MB+ 更新包在慢网下会被总时长误杀。
        // API 请求与下载的连接/无进度超时由 UpdateChecker / UpdateDownloader 分别控制。
        var client = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("RRModManager");
        return client;
    }

    private static Assembly TargetAssembly =>
        Assembly.GetEntryAssembly() ?? typeof(UpdateService).Assembly;

    private static string ReadVersion()
    {
        var assembly = TargetAssembly;
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        var version = assembly.GetName().Version?.ToString(3) ?? "0.0.0";

        // InformationalVersion 形如 1.2.3+abc1234：取数字部分，提交号另有去处。
        var text = string.IsNullOrWhiteSpace(informational) ? version : informational;
        var plus = text.IndexOf('+');
        return plus >= 0 ? text[..plus] : text;
    }

    private static string? ReadCommit()
    {
        var informational = TargetAssembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (informational is null)
        {
            return null;
        }

        var plus = informational.IndexOf('+');
        return plus >= 0 && plus + 1 < informational.Length ? informational[(plus + 1)..] : null;
    }

    private static string? ReadMetadata(string key) =>
        TargetAssembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => attribute.Key.Equals(key, StringComparison.OrdinalIgnoreCase))
            ?.Value;
}
