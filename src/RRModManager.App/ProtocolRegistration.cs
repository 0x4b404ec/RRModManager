using Microsoft.Win32;
using RRModManager.Core;

namespace RRModManager.App;

/// <summary>
/// 把 nxm:// 注册到当前用户（HKCU，不需要管理员）：注册后 Nexus 的
/// "Mod manager download" 按钮会直接拉起本程序并带上 mod/文件/下载键参数。
/// </summary>
internal static class ProtocolRegistration
{
    private const string Scheme = "nxm";
    private const string Root = @"Software\Classes\" + Scheme;

    public static string CommandFor(string executablePath, string? dataRoot = null) =>
        string.IsNullOrWhiteSpace(dataRoot)
            ? $"\"{executablePath}\" --nxm \"%1\""
            : $"\"{executablePath}\" --root \"{dataRoot}\" --nxm \"%1\"";

    public static bool IsRegistered()
    {
        try
        {
            using var command = Registry.CurrentUser.OpenSubKey(Root + @"\shell\open\command");
            var value = command?.GetValue(null) as string;
            return value is not null && value.Contains("--nxm", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
        {
            return false;
        }
    }

    public static void Register(string executablePath, string? dataRoot = null)
    {
        using var root = Registry.CurrentUser.CreateSubKey(Root);
        root.SetValue(null, "URL:NXM Protocol");
        root.SetValue("URL Protocol", string.Empty);

        using var icon = root.CreateSubKey("DefaultIcon");
        icon.SetValue(null, $"\"{executablePath}\",0");

        using var command = root.CreateSubKey(@"shell\open\command");
        command.SetValue(null, CommandFor(executablePath, dataRoot));
    }

    public static void Unregister()
    {
        try
        {
            Registry.CurrentUser.DeleteSubKeyTree(Root, throwOnMissingSubKey: false);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
        {
            throw new RrmException("无法删除 nxm:// 注册项：" + ex.Message);
        }
    }
}
