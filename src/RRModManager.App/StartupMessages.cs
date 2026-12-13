namespace RRModManager.App;

internal static class StartupMessages
{
    public const string PageNotReady =
        "界面加载超时，窗口内容没有准备好。\n\n" +
        "请点「重试」；如果仍然空白，关闭程序后重新打开，或删除 data/logs 旁边的 data/webview2 缓存再试。\n" +
        "启动日志：data/logs/ui.log";
}
