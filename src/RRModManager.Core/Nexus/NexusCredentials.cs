using System.Security.Cryptography;
using System.Text;
using RRModManager.Core.Serialization;

namespace RRModManager.Core.Nexus;

/// <summary>
/// Nexus API key 的本地保存：DPAPI（CurrentUser）加密后放数据目录，不落明文。
/// 代价是文件拷到别的机器/别的 Windows 用户下解不开——那时会提示重新设置。
/// </summary>
public sealed class NexusCredentialStore(string dataRoot)
{
    private const string Protection = "dpapi-current-user";

    public string CredentialPath { get; } = Path.Combine(dataRoot, "config", "nexus.json");

    public bool Exists => Io.Fs.FileExists(CredentialPath);

    public void Save(string apiKey)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new RrmException("Nexus 凭据加密依赖 Windows DPAPI，当前平台不支持");
        }

        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new UsageException("API key 不能为空");
        }

        var encrypted = ProtectedData.Protect(
            Encoding.UTF8.GetBytes(apiKey.Trim()),
            optionalEntropy: null,
            DataProtectionScope.CurrentUser);

        JsonIo.WriteFile(CredentialPath, new StoredCredential
        {
            Protection = Protection,
            Payload = Convert.ToBase64String(encrypted),
        });
    }

    public string? Load()
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new RrmException("Nexus 凭据加密依赖 Windows DPAPI，当前平台不支持");
        }

        var stored = JsonIo.ReadFile<StoredCredential>(CredentialPath);
        if (stored is null)
        {
            return null;
        }

        if (!stored.Protection.Equals(Protection, StringComparison.Ordinal) || string.IsNullOrEmpty(stored.Payload))
        {
            throw new RrmException("Nexus 凭据文件格式不认识，请重新执行 rrm nexus key <api-key>");
        }

        try
        {
            var bytes = ProtectedData.Unprotect(
                Convert.FromBase64String(stored.Payload),
                optionalEntropy: null,
                DataProtectionScope.CurrentUser);

            return Encoding.UTF8.GetString(bytes);
        }
        catch (CryptographicException)
        {
            throw new RrmException(
                "无法解密已保存的 Nexus API key（数据目录被拷到了别的机器或别的 Windows 用户）。" +
                "请重新执行 rrm nexus key <api-key>");
        }
    }

    public void Delete() => Io.Fs.DeleteFile(CredentialPath);

    private sealed class StoredCredential
    {
        public string Protection { get; set; } = NexusCredentialStore.Protection;
        public string Payload { get; set; } = string.Empty;
    }
}
