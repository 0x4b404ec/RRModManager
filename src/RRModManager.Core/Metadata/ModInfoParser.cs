namespace RRModManager.Core.Metadata;

/// <summary>
/// modinfo.ini 里我们关心的字段。缺省字段为 null；未知字段不丢，塞进 <see cref="Extra"/> 以便将来用。
/// </summary>
public sealed record ModInfo(
    string? Name = null,
    string? Version = null,
    string? Author = null,
    string? Homepage = null,
    string? Description = null,
    string? Category = null,
    IReadOnlyDictionary<string, string>? Extra = null)
{
    public static readonly ModInfo Empty = new();

    public bool IsEmpty => Name is null && Version is null && Author is null && Description is null;

    /// <summary>Fluffy 的 AddonFor：这个条目挂在哪个父条目下（父条目的 name）。</summary>
    public string? AddonFor => ReadExtra("AddonFor");

    /// <summary>Dummymod=True 的条目只用于组织菜单，本身没有可部署文件。</summary>
    public bool IsDummy =>
        bool.TryParse(ReadExtra("Dummymod"), out var value) && value;

    private string? ReadExtra(string key) =>
        Extra is not null && Extra.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value)
            ? value.Trim()
            : null;
}

/// <summary>
/// Fluffy 的 modinfo.ini 是极简 key=value：
/// <code>
/// name=HD Alice
/// version=1.2
/// author=someone
/// </code>
/// 这里只做容错读取，不校验、不写回——写回由 M2 的编辑器负责。
/// </summary>
public static class ModInfoParser
{
    private const string FileName = "modinfo.ini";

    public const string ModInfoFileName = FileName;

    public static ModInfo ParseFile(string modRootDirectory)
    {
        var path = Path.Combine(modRootDirectory, FileName);
        if (!File.Exists(path))
        {
            return ModInfo.Empty;
        }

        using var reader = new StreamReader(path, detectEncodingFromByteOrderMarks: true);
        return Parse(ReadAllLines(reader));
    }

    private static IEnumerable<string> ReadAllLines(StreamReader reader)
    {
        var lines = new List<string>();
        while (reader.ReadLine() is { } line)
        {
            lines.Add(line);
        }

        return lines;
    }

    public static ModInfo Parse(IEnumerable<string> lines)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var extra = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith(';') || line.StartsWith('#'))
            {
                continue;
            }

            var separator = line.IndexOf('=');
            if (separator <= 0)
            {
                continue;
            }

            var key = line[..separator].Trim();
            var value = line[(separator + 1)..].Trim().Trim('"', '\'');

            if (key.Length == 0)
            {
                continue;
            }

            switch (key.ToLowerInvariant())
            {
                case "name":
                    values[key] = value;
                    break;
                case "version":
                    values[key] = value;
                    break;
                case "author":
                    values[key] = value;
                    break;
                case "homepage":
                    values[key] = value;
                    break;
                case "description":
                    values[key] = value;
                    break;
                case "category":
                    values[key] = value;
                    break;
                default:
                    extra[key] = value;
                    break;
            }
        }

        string? Get(string key) => values.TryGetValue(key, out var value) && value.Length > 0 ? value : null;

        return new ModInfo(
            Name: Get("name"),
            Version: Get("version"),
            Author: Get("author"),
            Homepage: Get("homepage"),
            Description: Get("description"),
            Category: Get("category"),
            Extra: extra.Count == 0 ? null : extra);
    }
}
