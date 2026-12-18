using RRModManager.Core.Activities;
using RRModManager.Core.Archives;
using RRModManager.Core.Io;
using RRModManager.Core.Metadata;
using RRModManager.Core.Paths;

namespace RRModManager.Core.Library;

public sealed record ImportRequest(string SourcePath, string? DisplayName = null);

public sealed record ImportResult(StagedMod Mod, bool AlreadyStaged);

/// <summary>
/// 导入 = 解包到临时区 → 判定顶层目录 → 剥掉它 → 算逐文件哈希 → 原子搬进 staging 库。
/// 中途失败不会在库里留下半个 mod。
/// </summary>
public sealed class ModImporter(string dataRoot, ModLibrary library)
{
    public string TempDirectory { get; } = Path.Combine(dataRoot, "tmp");

    public ImportResult Import(
        ImportRequest request,
        IReadOnlyCollection<string> protectedRootNames,
        IReadOnlyCollection<string>? allowedPaths = null,
        IProgress<OperationProgress>? progress = null,
        IReadOnlyCollection<string>? rootHints = null)
    {
        var sourcePath = Path.GetFullPath(request.SourcePath);

        var isDirectory = Fs.DirectoryExists(sourcePath);
        if (!isDirectory)
        {
            if (!Fs.FileExists(sourcePath))
            {
                throw new RrmException($"导入源不存在: {sourcePath}");
            }

            if (!ArchiveExtractor.IsSupportedArchive(sourcePath))
            {
                throw new RrmException($"不支持的压缩格式: {Path.GetExtension(sourcePath)}（支持 zip/7z/rar/tar 等）");
            }

            return ImportArchive(sourcePath, request, protectedRootNames, allowedPaths, progress, rootHints);
        }

        var sourceName = new DirectoryInfo(sourcePath).Name;
        var sourceHash = HashDirectory(sourcePath);

        var workspace = Path.Combine(TempDirectory, "import-" + Guid.NewGuid().ToString("N"));
        var contentDirectory = Path.Combine(workspace, "content");
        var warnings = new List<string>();

        try
        {
            progress?.Report(new OperationProgress(ActivityNames.Import, "extract", null, null, sourceName));

            if (isDirectory)
            {
                CopyDirectory(sourcePath, contentDirectory);
            }
            else
            {
                var outcome = ArchiveExtractor.Extract(sourcePath, contentDirectory);
                if (outcome.Skipped.Count > 0)
                {
                    warnings.Add($"跳过 {outcome.Skipped.Count} 个非法路径条目（首个：{outcome.Skipped[0]}）");
                }
            }

            var allFiles = EnumerateRelativeFiles(contentDirectory);
            if (allFiles.Count == 0)
            {
                throw new RrmException("压缩包里没有可部署的文件");
            }

            progress?.Report(new OperationProgress(ActivityNames.Import, "analyze", allFiles.Count, allFiles.Count, "判定根目录"));

            var detection = RootDetector.Detect(
                allFiles, sourceName, protectedRootNames, rootHints ?? allowedPaths);
            warnings.AddRange(detection.Warnings);

            var modInfo = ReadModInfo(contentDirectory, detection.Root);
            var name = FirstNonEmpty(request.DisplayName, modInfo.Name, sourceName) ?? "mod";
            var id = ModIdFactory.Create(name, sourceHash);

            if (library.Exists(id))
            {
                return new ImportResult(library.Get(id)!, AlreadyStaged: true);
            }

            var files = CollectDeployableFiles(contentDirectory, detection.Root, warnings);
            KeepOnlyManagedFiles(files, allowedPaths, warnings);
            if (files.Count == 0)
            {
                throw new RrmException($"判定根目录 '{detection.Root}' 后没有可部署文件；请检查包结构或受管路径");
            }

            var mod = new StagedMod
            {
                Id = id,
                Name = name,
                Version = modInfo.Version,
                Author = modInfo.Author,
                Category = modInfo.Category ?? string.Empty,
                VariantName = string.IsNullOrWhiteSpace(modInfo.Name) ? string.Empty : modInfo.Name!.Trim(),
                SourcePath = sourcePath,
                SourceHash = sourceHash,
                RootKind = detection.Kind,
                RootPath = detection.Root,
                InstalledAt = DateTimeOffset.Now,
                Files = files,
                Warnings = warnings,
            };

            progress?.Report(new OperationProgress(ActivityNames.Import, "commit", files.Count, files.Count, name));
            Commit(workspace, contentDirectory, detection.Root, mod);
            return new ImportResult(mod, AlreadyStaged: false);
        }
        finally
        {
            Fs.DeleteDirectory(workspace);
        }
    }

    /// <summary>
    /// 压缩包不落 staging：把包收进 Mods，按 entry 名判定根目录并记录文件清单，
    /// 部署时由 Deployer 直接从包读取。
    /// </summary>
    private ImportResult ImportArchive(
        string sourcePath,
        ImportRequest request,
        IReadOnlyCollection<string> protectedRootNames,
        IReadOnlyCollection<string>? allowedPaths,
        IProgress<OperationProgress>? progress,
        IReadOnlyCollection<string>? rootHints)
    {
        var sourceName = Path.GetFileNameWithoutExtension(sourcePath);
        var sourceHash = Hashing.Sha256File(sourcePath);
        var warnings = new List<string>();

        string id;
        using (var probe = new PackageSource(sourcePath))
        {
            var names = probe.Entries.Select(entry => entry.Key).ToList();
            if (names.Count == 0)
            {
                throw new RrmException("压缩包里没有可部署的文件");
            }

            progress?.Report(new OperationProgress(
                ActivityNames.Import, "analyze", names.Count, names.Count, "判定根目录"));

            var detection = RootDetector.Detect(
                names, sourceName, protectedRootNames, rootHints ?? allowedPaths);
            warnings.AddRange(detection.Warnings);

            var modInfo = ReadModInfo(probe, detection.Root);
            var name = FirstNonEmpty(request.DisplayName, modInfo.Name, sourceName) ?? "mod";
            id = ModIdFactory.Create(name, sourceHash);

            if (library.Exists(id))
            {
                return new ImportResult(library.Get(id)!, AlreadyStaged: true);
            }

            var files = CollectPackageFiles(probe, detection.Root, warnings);
            KeepOnlyManagedFiles(files, allowedPaths, warnings);
            if (files.Count == 0)
            {
                throw new RrmException($"判定根目录 '{detection.Root}' 后没有可部署文件；请检查包结构或受管路径");
            }

            var packagePath = library.AdoptPackage(sourcePath);
            var mod = new StagedMod
            {
                Id = id,
                GameKey = library.GameKey,
                Name = name,
                Version = FluffyScanner.VersionFromFileName(sourcePath) ?? modInfo.Version,
                Author = modInfo.Author,
                Category = modInfo.Category ?? string.Empty,
                VariantName = string.IsNullOrWhiteSpace(modInfo.Name) ? string.Empty : modInfo.Name!.Trim(),
                SourcePath = sourcePath,
                SourceHash = sourceHash,
                RootKind = detection.Kind,
                RootPath = detection.Root,
                InstalledAt = DateTimeOffset.Now,
                Files = files,
                Warnings = warnings,
                PackagePath = packagePath,
                PackageRoot = detection.Root,
            };

            var preview = FluffyScanner.FindPackagePreview(probe, detection.Root, modInfo);
            if (preview is not null)
            {
                mod.PreviewFile = library.SavePreviewBytes(id, preview, probe.ReadBytes(preview));
            }

            progress?.Report(new OperationProgress(ActivityNames.Import, "commit", files.Count, files.Count, name));
            library.Save(mod);
            return new ImportResult(mod, AlreadyStaged: false);
        }
    }

    private static ModInfo ReadModInfo(PackageSource source, string root)
    {
        foreach (var key in new[]
                 {
                     PackageSource.CombineEntry(root, ModInfoParser.ModInfoFileName),
                     ModInfoParser.ModInfoFileName,
                 })
        {
            var text = source.ReadText(key);
            if (!string.IsNullOrWhiteSpace(text))
            {
                return ModInfoParser.Parse(text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'));
            }
        }

        return ModInfo.Empty;
    }

    private static List<StagedFile> CollectPackageFiles(
        PackageSource source,
        string root,
        List<string> warnings)
    {
        var prefix = root == "." ? string.Empty : root.TrimEnd('/') + "/";
        var result = new List<StagedFile>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in source.Entries)
        {
            if (prefix.Length > 0 &&
                !entry.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var deployable = prefix.Length == 0 ? entry.Key : entry.Key[prefix.Length..];
            if (deployable.Length == 0 ||
                RootDetector.IsJunk(deployable) ||
                RootDetector.IsLooseMetadata(deployable))
            {
                continue;
            }

            if (!PathNormalizer.TryNormalize(deployable, out var normalized, out var error))
            {
                warnings.Add($"跳过非法路径 '{deployable}'：{error}");
                continue;
            }

            if (!seen.Add(normalized))
            {
                warnings.Add($"大小写冲突：'{normalized}' 重复出现，只保留第一个");
                continue;
            }

            result.Add(new StagedFile
            {
                Path = normalized,
                Sha256 = source.Sha256(entry.Key),
                Size = entry.Size,
            });
        }

        return result;
    }

    private void Commit(string workspace, string contentDirectory, string root, StagedMod mod)
    {
        var filesDirectory = library.FilesDirectory(mod.Id);
        var staging = Path.Combine(workspace, "staging");

        var source = root == "." ? contentDirectory : Path.Combine(contentDirectory, root.Replace('/', Path.DirectorySeparatorChar));
        Directory.Move(Fs.Long(source), Fs.Long(staging));
        Fs.EnsureDirectory(Path.GetDirectoryName(filesDirectory)!);
        Directory.Move(Fs.Long(staging), Fs.Long(filesDirectory));

        library.Save(mod);
    }

    private static ModInfo ReadModInfo(string contentDirectory, string root)
    {
        var rootDirectory = root == "." ? contentDirectory : Path.Combine(contentDirectory, root.Replace('/', Path.DirectorySeparatorChar));

        // 有些包 modinfo.ini 在压缩包根、文件却在剥出来的子目录里：两处都找一次。
        var candidates = new List<string>();
        if (root != ".")
        {
            candidates.Add(Path.Combine(rootDirectory, ModInfoParser.ModInfoFileName));
        }

        candidates.Add(Path.Combine(contentDirectory, ModInfoParser.ModInfoFileName));

        var file = candidates.FirstOrDefault(Fs.FileExists);
        if (file is null)
        {
            return ModInfo.Empty;
        }

        var lines = File.ReadAllLines(file);
        return ModInfoParser.Parse(lines);
    }

    private static void KeepOnlyManagedFiles(
        List<StagedFile> files,
        IReadOnlyCollection<string>? allowedPaths,
        List<string> warnings)
    {
        if (allowedPaths is null || allowedPaths.Count == 0)
        {
            return;
        }

        var managedKeys = allowedPaths.Select(PathNormalizer.ToKey).ToList();
        var ignored = files
            .Where(file => !managedKeys.Any(managed => PathNormalizer.MatchesManaged(PathNormalizer.ToKey(file.Path), managed)))
            .ToList();

        if (ignored.Count == 0)
        {
            return;
        }

        if (ignored.Count == files.Count)
        {
            // 受管路径完全没命中（例如 pak 被放在子目录里）：不要直接判死，
            // 保留全部文件并在部署计划里暴露越界问题，让用户决定是改路径还是放弃。
            warnings.Add(
                "压缩包内的文件都不在受管路径内，已保留全部文件；" +
                "部署前请确认目标路径，或在游戏配置里扩大受管路径");
            return;
        }

        // mod 里常带 README / 截图 / 说明文件：落在受管路径外的不入库，避免部署时整单被阻塞。
        warnings.Add(
            $"忽略 {ignored.Count} 个受管路径之外的文件（首个：{ignored[0].Path}）；" +
            "如确需部署，请在游戏配置里扩大受管路径");

        files.RemoveAll(file => ignored.Contains(file));
    }

    private static List<StagedFile> CollectDeployableFiles(string contentDirectory, string root, List<string> warnings)
    {
        var result = new List<StagedFile>();
        var seen = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var relative in EnumerateRelativeFiles(contentDirectory))
        {
            if (root != "." && !relative.StartsWith(root + "/", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var deployable = root == "." ? relative : relative[(root.Length + 1)..];

            // 元数据不参与部署：modinfo.ini、根目录截图/说明（含 1.jpg 这类预览图）只用于列表展示。
            if (RootDetector.IsLooseMetadata(deployable))
            {
                continue;
            }

            if (!PathNormalizer.TryNormalize(deployable, out var normalized, out var error))
            {
                warnings.Add($"跳过非法路径 '{deployable}'：{error}");
                continue;
            }

            var full = Path.Combine(contentDirectory, relative.Replace('/', Path.DirectorySeparatorChar));
            if (seen.TryGetValue(normalized, out var previous))
            {
                warnings.Add($"大小写冲突：'{normalized}' 覆盖了 '{previous}'");
            }

            seen[normalized] = normalized;
            result.Add(new StagedFile
            {
                Path = normalized,
                Sha256 = Hashing.Sha256File(full),
                Size = Fs.FileLength(full),
            });
        }

        return result;
    }

    private static IReadOnlyList<string> EnumerateRelativeFiles(string directory)
    {
        if (!Fs.DirectoryExists(directory))
        {
            return [];
        }

        var root = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar);
        var files = new List<string>();

        foreach (var file in Directory.EnumerateFiles(Fs.Long(root), "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (RootDetector.IsJunk(relative))
            {
                continue;
            }

            files.Add(relative);
        }

        return files;
    }

    private static string HashDirectory(string directory)
    {
        var root = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar);
        var files = EnumerateRelativeFiles(directory)
            .Select(relative => (relative, Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar))));
        return Hashing.Sha256TreeOfFiles(files);
    }

    private static void CopyDirectory(string source, string destination)
    {
        var root = Path.GetFullPath(source).TrimEnd(Path.DirectorySeparatorChar);
        Fs.EnsureDirectory(destination);

        foreach (var relative in EnumerateRelativeFiles(source))
        {
            var from = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
            var to = Path.Combine(destination, relative.Replace('/', Path.DirectorySeparatorChar));
            Fs.Copy(from, to, overwrite: true);
        }
    }

    private static string? FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim();
}
