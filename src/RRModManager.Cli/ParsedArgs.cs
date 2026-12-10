namespace RRModManager.Cli;

/// <summary>
/// 极简参数解析：够用、可测、零依赖。
/// 规则：<c>--key value</c>、<c>--key=value</c>、布尔开关（json/all/dry-run/allow-overwrite）。
/// </summary>
internal sealed class ParsedArgs
{
    public static readonly HashSet<string> SwitchOptions = new(StringComparer.OrdinalIgnoreCase)
    {
        "json", "all", "dry-run", "allow-overwrite", "help",
        "check", "no-restart", "no-enable", "delete", "list",
    };

    public List<string> Positionals { get; } = [];

    public Dictionary<string, string?> Options { get; } = new(StringComparer.OrdinalIgnoreCase);

    public static ParsedArgs Parse(IEnumerable<string> args)
    {
        var parsed = new ParsedArgs();
        var list = args.ToList();

        for (var index = 0; index < list.Count; index++)
        {
            var token = list[index];

            if (!token.StartsWith("--", StringComparison.Ordinal))
            {
                parsed.Positionals.Add(token);
                continue;
            }

            var name = token[2..];
            string? value = null;

            var equals = name.IndexOf('=');
            if (equals >= 0)
            {
                value = name[(equals + 1)..];
                name = name[..equals];
            }
            else if (!SwitchOptions.Contains(name) &&
                     index + 1 < list.Count &&
                     !list[index + 1].StartsWith("--", StringComparison.Ordinal))
            {
                value = list[++index];
            }

            parsed.Options[name] = value;
        }

        return parsed;
    }

    public bool Has(string name) => Options.ContainsKey(name);

    public string? Value(string name) => Options.TryGetValue(name, out var value) ? value : null;

    public string Require(string name) =>
        string.IsNullOrWhiteSpace(Value(name))
            ? throw new Core.UsageException($"缺少参数 --{name}")
            : Value(name)!;
}
