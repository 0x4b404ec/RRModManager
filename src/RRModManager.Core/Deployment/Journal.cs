using System.Text.Json;
using System.Text.Json.Serialization;
using RRModManager.Core.Serialization;

namespace RRModManager.Core.Deployment;

[JsonConverter(typeof(JsonStringEnumConverter<JournalOp>))]
public enum JournalOp
{
    Begin,
    Backup,
    Write,
    Remove,
    Restore,
    ManifestReplace,
}

/// <summary>事务日志的一行。字段全可空，按 <see cref="Op"/> 取需要的部分。</summary>
public sealed class JournalRecord
{
    public string Tx { get; set; } = string.Empty;
    public JournalOp Op { get; set; }
    public string? Path { get; set; }
    public string? Sha256 { get; set; }

    /// <summary>动作发生前该路径的内容哈希（可能为 null：文件原本不存在）。回滚时用来区分"我写的"和"别人的"。</summary>
    public string? PreviousSha256 { get; set; }

    public string? BackupName { get; set; }
    public bool? HadPrevious { get; set; }
    public string? Game { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
}

/// <summary>
/// 追加式事务日志（JSONL）。**先落盘、后动文件**：崩溃后任何时刻都能按日志逆序回滚。
/// 存在性即代表"上次部署没有正常收尾"。
/// </summary>
public sealed class JournalStore(string dataRoot)
{
    public string StateDirectory(string gameKey) => Path.Combine(dataRoot, "state", gameKey);

    public string JournalPath(string gameKey) => Path.Combine(StateDirectory(gameKey), "journal.jsonl");

    public string TransactionDirectory(string gameKey, string tx) =>
        Path.Combine(StateDirectory(gameKey), "tx", tx);

    public bool Exists(string gameKey) => Io.Fs.FileExists(JournalPath(gameKey));

    public void Begin(string gameKey, string tx)
    {
        Append(gameKey, new JournalRecord
        {
            Tx = tx,
            Op = JournalOp.Begin,
            Game = gameKey,
            StartedAt = DateTimeOffset.Now,
        });
    }

    public void Append(string gameKey, JournalRecord record)
    {
        var json = JsonSerializer.Serialize(record, JsonIo.Compact);
        Io.Fs.AppendLineFlushed(JournalPath(gameKey), json);
    }

    public IReadOnlyList<JournalRecord> Read(string gameKey)
    {
        var path = JournalPath(gameKey);
        if (!Io.Fs.FileExists(path))
        {
            return [];
        }

        var records = new List<JournalRecord>();
        foreach (var line in File.ReadLines(Io.Fs.Long(path)))
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            try
            {
                var record = JsonSerializer.Deserialize<JournalRecord>(line, JsonIo.Compact);
                if (record is not null)
                {
                    records.Add(record);
                }
            }
            catch (System.Text.Json.JsonException)
            {
                // 崩溃可能把最后一行写半截；忽略该行并把已完整的部分拿来回滚。
                break;
            }
        }

        return records;
    }

    public void Clear(string gameKey)
    {
        Io.Fs.DeleteFile(JournalPath(gameKey));
        Io.Fs.DeleteDirectory(Path.Combine(StateDirectory(gameKey), "tx"));
    }

    public void ClearTransaction(string gameKey, string tx) =>
        Io.Fs.DeleteDirectory(TransactionDirectory(gameKey, tx));
}
