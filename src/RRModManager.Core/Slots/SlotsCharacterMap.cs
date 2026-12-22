using System.Text.RegularExpressions;

namespace RRModManager.Core.Slots;

/// <summary>SF6 角色对应的 esfNNN 编号与 Slots Loader 的 costume_mods 角色目录名。</summary>
public sealed record SlotCharacterInfo(int Esf, string Code, string Character);

public static partial class SlotsCharacterMap
{
    private static readonly IReadOnlyList<SlotCharacterInfo> Characters =
    [
        new(1, "esf001", "Ryu"),
        new(2, "esf002", "Luke"),
        new(3, "esf003", "Kimberly"),
        new(4, "esf004", "Chun-Li"),
        new(5, "esf005", "Manon"),
        new(6, "esf006", "Zangief"),
        new(7, "esf007", "JP"),
        new(8, "esf008", "Dhalsim"),
        new(9, "esf009", "Cammy"),
        new(10, "esf010", "Ken"),
        new(11, "esf011", "Dee Jay"),
        new(12, "esf012", "Lily"),
        new(13, "esf013", "A.K.I"),
        new(14, "esf014", "Rashid"),
        new(15, "esf015", "Blanka"),
        new(16, "esf016", "Juri"),
        new(17, "esf017", "Marisa"),
        new(18, "esf018", "Guile"),
        new(19, "esf019", "Ed"),
        new(20, "esf020", "E. Honda"),
        new(21, "esf021", "Jamie"),
        new(22, "esf022", "Akuma"),
        new(25, "esf025", "Sagat"),
        new(26, "esf026", "M. Bison"),
        new(27, "esf027", "Terry"),
        new(28, "esf028", "Mai"),
        new(29, "esf029", "Elena"),
        new(30, "esf030", "C. Viper"),
        new(31, "esf031", "Alex"),
        new(32, "esf032", "Ingrid"),
        new(33, "esf033", "Yasmine"),
        new(34, "esf034", "Arjun"),
    ];

    private static readonly Dictionary<int, SlotCharacterInfo> ByEsf = Characters.ToDictionary(item => item.Esf);

    private static readonly Dictionary<string, SlotCharacterInfo> ByName = Characters.ToDictionary(
        item => item.Character,
        StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyList<SlotCharacterInfo> All => Characters;

    [GeneratedRegex(@"(?<![a-z0-9])esf(\d{3})(?![0-9])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EsfPattern();

    public static bool TryGetCharacter(int esf, out string character)
    {
        if (ByEsf.TryGetValue(esf, out var info))
        {
            character = info.Character;
            return true;
        }

        character = string.Empty;
        return false;
    }

    public static bool TryGetByCharacter(string? name, out SlotCharacterInfo info)
    {
        if (!string.IsNullOrWhiteSpace(name) && ByName.TryGetValue(name.Trim(), out var found))
        {
            info = found;
            return true;
        }

        info = null!;
        return false;
    }

    public static bool TryExtractEsf(string? path, out int esf)
    {
        esf = 0;
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var match = EsfPattern().Match(path.Replace('\\', '/'));
        if (!match.Success)
        {
            return false;
        }

        return int.TryParse(match.Groups[1].Value, out esf);
    }

    /// <summary>esf000 是多个角色共用的共享资源，不归属具体角色。</summary>
    public static bool IsNeutral(int esf) => esf == 0;
}
