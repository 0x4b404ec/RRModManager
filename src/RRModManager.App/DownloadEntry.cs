namespace RRModManager.App;

/// <summary>下载中心里的一条任务。状态：queued / running / done / failed。</summary>
internal sealed class DownloadEntry
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N")[..8];
    public string Label { get; set; } = string.Empty;
    public string GameKey { get; init; } = string.Empty;
    public string ModId { get; init; } = string.Empty;
    public string? FileId { get; init; }
    public string? Key { get; init; }
    public long? Expires { get; init; }
    public string Status { get; set; } = "queued";
    public bool PauseRequested { get; set; }
    public string? SavedArchive { get; set; }
    public long Received { get; set; }
    public long? Total { get; set; }
    public string? Error { get; set; }
    public string? Note { get; set; }
    public string? Version { get; set; }
}
