using RRModManager.Core.Steam;

namespace RRModManager.Core.Tests;

public class SteamAppLocatorTests
{
    [Fact]
    public void ReadsSteamAppIdFile()
    {
        using var workspace = new TempWorkspace();
        File.WriteAllText(Path.Combine(workspace.Path, "steam_appid.txt"), "2358720\n");

        Assert.Equal("2358720", SteamAppLocator.DetectAppId(workspace.Path, steamRoot: null));
    }

    [Fact]
    public void FindsAppIdFromLibraryManifest()
    {
        using var workspace = new TempWorkspace();
        var steamRoot = Path.Combine(workspace.Path, "Steam");
        var library = Path.Combine(workspace.Path, "Library2");
        var steamApps = Path.Combine(library, "steamapps");
        Directory.CreateDirectory(steamApps);

        // 库清单：默认库 + 一个额外库（VDF 里的反斜杠是双写的）
        Directory.CreateDirectory(Path.Combine(steamRoot, "steamapps"));
        File.WriteAllText(
            Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf"),
            $$"""
            "libraryfolders"
            {
                "0"
                {
                    "path"        "{{steamRoot.Replace("\\", "\\\\")}}"
                }
                "1"
                {
                    "path"        "{{library.Replace("\\", "\\\\")}}"
                }
            }
            """);

        File.WriteAllText(Path.Combine(steamApps, "appmanifest_2358720.acf"), """
            "AppState"
            {
                "appid"      "2358720"
                "installdir" "Black Myth Wukong"
            }
            """);

        var gameDirectory = Path.Combine(workspace.Path, "Black Myth Wukong");
        Directory.CreateDirectory(gameDirectory);

        Assert.Equal("2358720", SteamAppLocator.DetectAppId(gameDirectory, steamRoot));
    }

    [Fact]
    public void ReturnsNullWhenNothingMatches()
    {
        using var workspace = new TempWorkspace();
        Assert.Null(SteamAppLocator.DetectAppId(workspace.Path, steamRoot: null));
    }
}
