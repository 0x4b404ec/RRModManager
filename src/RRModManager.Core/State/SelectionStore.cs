using RRModManager.Core.Serialization;

namespace RRModManager.Core.State;

/// <summary>启用集合：按启用先后记录；同一合集选项后启用者覆盖先启用者的文件。</summary>
public sealed class Selection
{
    public string GameKey { get; set; } = string.Empty;
    public List<string> ModIds { get; set; } = [];
}

/// <summary><c>&lt;root&gt;/state/&lt;game&gt;/selection.json</c></summary>
public sealed class SelectionStore(string dataRoot)
{
    public string SelectionPath(string gameKey) => Path.Combine(dataRoot, "state", gameKey, "selection.json");

    public Selection Get(string gameKey) =>
        JsonIo.ReadFile<Selection>(SelectionPath(gameKey)) ?? new Selection { GameKey = gameKey };

    public void Save(Selection selection) => JsonIo.WriteFile(SelectionPath(selection.GameKey), selection);

    public void Enable(string gameKey, string modId)
    {
        var selection = Get(gameKey);
        if (!selection.ModIds.Contains(modId, StringComparer.OrdinalIgnoreCase))
        {
            selection.ModIds.Add(modId);
            Save(selection);
        }
    }

    public bool Disable(string gameKey, string modId)
    {
        var selection = Get(gameKey);
        var index = selection.ModIds.FindIndex(id => id.Equals(modId, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
        {
            return false;
        }

        selection.ModIds.RemoveAt(index);
        Save(selection);
        return true;
    }

    public void Clear(string gameKey)
    {
        var selection = Get(gameKey);
        selection.ModIds.Clear();
        Save(selection);
    }

    /// <summary>
    /// 批量应用启用/禁用集合：只读写一次 selection.json；先追加启用项（保持传入顺序），再移除禁用项。
    /// </summary>
    public bool Apply(string gameKey, IEnumerable<string> enable, IEnumerable<string> disable)
    {
        var selection = Get(gameKey);
        var changed = false;
        foreach (var modId in enable)
        {
            if (selection.ModIds.Contains(modId, StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            selection.ModIds.Add(modId);
            changed = true;
        }

        foreach (var modId in disable)
        {
            var index = selection.ModIds.FindIndex(id => id.Equals(modId, StringComparison.OrdinalIgnoreCase));
            if (index < 0)
            {
                continue;
            }

            selection.ModIds.RemoveAt(index);
            changed = true;
        }

        if (changed)
        {
            Save(selection);
        }

        return changed;
    }

    /// <summary>清掉 mod 库里已经不存在的 mod id（删除文件夹/外部清理后 selection 会留脏数据）。</summary>
    public bool PruneMissing(string gameKey, Func<string, bool> exists)
    {
        var selection = Get(gameKey);
        var kept = selection.ModIds.Where(exists).ToList();
        if (kept.Count == selection.ModIds.Count)
        {
            return false;
        }

        selection.ModIds = kept;
        Save(selection);
        return true;
    }
}
