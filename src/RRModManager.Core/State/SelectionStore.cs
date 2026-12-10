using RRModManager.Core.Serialization;

namespace RRModManager.Core.State;

/// <summary>启用集合：有序，靠后的 mod 在冲突时覆盖靠前的。</summary>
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

    /// <summary>调整加载顺序（靠后的覆盖靠前的），越界时不动。</summary>
    public bool Move(string gameKey, string modId, int offset)
    {
        var selection = Get(gameKey);
        var index = selection.ModIds.FindIndex(id => id.Equals(modId, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
        {
            return false;
        }

        var target = index + offset;
        if (target < 0 || target >= selection.ModIds.Count)
        {
            return false;
        }

        (selection.ModIds[index], selection.ModIds[target]) = (selection.ModIds[target], selection.ModIds[index]);
        Save(selection);
        return true;
    }
}
