using System.Net;
using System.Text;
using RRModManager.Core.Steam;

namespace RRModManager.Core.Tests;

/// <summary>
/// 图标必须用 common.icon / common.clienticon 的方形图，不能用 header_image 横图。
/// 前者是 jpg，后者挂在 media.steampowered.com 的 community 图片路径下。
/// </summary>
public class SteamAppInfoTests
{
    [Fact]
    public async Task PrefersSquareIconOverClientIcon()
    {
        const string json = """
        {
          "data": {
            "1364780": {
              "common": {
                "name": "Street Fighter 6",
                "icon": "d8057ee15238077329f869c1610e257461ab3f76",
                "clienticon": "1bad0a68346084e54d68a802f20aeab68c951f05"
              }
            }
          }
        }
        """;

        var info = await Fetch(json, "1364780");

        Assert.NotNull(info);
        Assert.Equal("Street Fighter 6", info!.Name);
        Assert.Equal(
            "https://media.steampowered.com/steamcommunity/public/images/apps/1364780/d8057ee15238077329f869c1610e257461ab3f76.jpg",
            info.IconUrl);
        Assert.Equal(
            "https://media.steampowered.com/steamcommunity/public/images/apps/1364780/1bad0a68346084e54d68a802f20aeab68c951f05.ico",
            info.ClientIconUrl);
    }

    [Fact]
    public async Task UsesClientIconWhenIconMissing()
    {
        const string json = """
        {
          "data": {
            "730": {
              "common": {
                "name": "Counter-Strike 2",
                "clienticon": "324b323045b09bace182f928f4104dfcd93cb7f3"
              }
            }
          }
        }
        """;

        var info = await Fetch(json, "730");

        Assert.NotNull(info);
        Assert.Equal(
            "https://media.steampowered.com/steamcommunity/public/images/apps/730/324b323045b09bace182f928f4104dfcd93cb7f3.ico",
            info!.IconUrl);
        Assert.Equal(info.IconUrl, info.ClientIconUrl);
    }

    [Fact]
    public async Task ReturnsNullForNonNumericAppId()
    {
        using var http = new HttpClient(new StubHandler(_ => Json("{}")));
        Assert.Null(await new SteamAppInfoClient(http).FetchAsync("not-an-appid"));
    }

    private static async Task<SteamAppInfo?> Fetch(string json, string appId)
    {
        using var http = new HttpClient(new StubHandler(_ => Json(json)));
        return await new SteamAppInfoClient(http).FetchAsync(appId);
    }

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json"),
    };
}
