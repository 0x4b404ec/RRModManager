namespace RRModManager.Core.Slots;

/// <summary>RRM 固定分发的官方 Slots Loader 包；改版本/文件/哈希就是换更新契约。</summary>
public sealed record SlotsLoaderPackage(
    string Version,
    string Release,
    string FileName,
    long Size,
    string Sha256,
    string DownloadUrl)
{
    public static SlotsLoaderPackage Pinned { get; } = new(
        "1.42.0.1",
        "v1.73.5",
        "SF6_SlotsLoader_v1.42.0.zip",
        7_195_748,
        "601308a195d738b943482dd9254cf1820fdc01fd6c8b7d582598ef67666c8cb6",
        "https://github.com/Wael3rd/SF6-ModSuite/releases/download/v1.73.5/SF6_SlotsLoader_v1.42.0.zip");
}

public sealed class SlotsLoaderFileRecord
{
    public string Path { get; set; } = string.Empty;
    public string Sha256 { get; set; } = string.Empty;
    public long Size { get; set; }
}

public sealed class SlotsLoaderState
{
    public int Version { get; set; } = 1;
    public string LoaderVersion { get; set; } = string.Empty;
    public string PackageSha256 { get; set; } = string.Empty;
    public DateTimeOffset InstalledAt { get; set; }
    public string? BackupDirectory { get; set; }
    public List<SlotsLoaderFileRecord> Files { get; set; } = [];
}

public sealed record SlotsLoaderStatus(
    bool Installed,
    string? InstalledVersion,
    string PinnedVersion,
    string PackageName,
    long PackageSize,
    string Sha256,
    bool UpdateAvailable,
    bool GameRunning,
    bool ReframeworkInstalled,
    IReadOnlyList<string> ModifiedFiles);

public sealed record SlotsLoaderInstallResult(
    bool Installed,
    bool NeedsConfirmation,
    IReadOnlyList<string> Conflicts,
    string? Version,
    int FilesWritten,
    string? BackupDirectory);

public sealed record SlotsLoaderUninstallResult(
    IReadOnlyList<string> RemovedFiles,
    IReadOnlyList<string> PreservedFiles);

public enum OutfitSlotState
{
    Loaded,
    PendingRestart,
    NotInLastResult,
    Modified,
}

public sealed record SlotCharacterOption(string Character, string CharacterCode, int FileCount);

public sealed record SlotInspectionResult(
    string DefaultName,
    IReadOnlyList<SlotCharacterOption> Characters,
    IReadOnlyList<string> Warnings);

public sealed class SlotFileRecord
{
    public string Path { get; set; } = string.Empty;
    public string Sha256 { get; set; } = string.Empty;
    public long Size { get; set; }
}

public sealed class OutfitSlotRecord
{
    public string Id { get; set; } = string.Empty;
    public string GameKey { get; set; } = string.Empty;
    public string Character { get; set; } = string.Empty;
    public string CharacterCode { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string RelativeSource { get; set; } = string.Empty;
    public string SourceKind { get; set; } = string.Empty;
    public string SourceId { get; set; } = string.Empty;
    public string SourceName { get; set; } = string.Empty;
    public List<string> SelectedModIds { get; set; } = [];
    public List<string> OptionNames { get; set; } = [];
    public DateTimeOffset InstalledAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public List<SlotFileRecord> Files { get; set; } = [];
}

public sealed class OutfitSlotsState
{
    public int Version { get; set; } = 1;
    public List<OutfitSlotRecord> Slots { get; set; } = [];
}

public sealed record OutfitSlotView(
    string Id,
    string Character,
    string CharacterCode,
    string Name,
    string RelativeSource,
    string SourceKind,
    string SourceId,
    string SourceName,
    IReadOnlyList<string> OptionNames,
    DateTimeOffset InstalledAt,
    DateTimeOffset UpdatedAt,
    int FileCount,
    long TotalBytes,
    OutfitSlotState State,
    string? LoaderLabel,
    IReadOnlyList<string> Warnings);

public sealed record SlotsStatusReport(
    SlotsLoaderStatus Loader,
    IReadOnlyList<OutfitSlotView> Slots);

public sealed record SlotInstallResult(
    OutfitSlotView Slot,
    bool Updated,
    IReadOnlyList<string> Warnings,
    int FilesWritten);

public sealed record SlotUninstallResult(
    string SlotId,
    bool Removed,
    IReadOnlyList<string> RemovedFiles);

public sealed record SlotBulkUninstallResult(
    IReadOnlyList<string> RemovedSlotIds,
    IReadOnlyList<string> PreservedSlotIds,
    IReadOnlyList<string> Warnings)
{
    public int RemovedCount => RemovedSlotIds.Count;
    public int PreservedCount => PreservedSlotIds.Count;
}
