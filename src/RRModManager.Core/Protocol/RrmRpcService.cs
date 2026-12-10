using RRModManager.Core.Application;
using RRModManager.Core.Games;
using RRModManager.Core.Protocol;

namespace RRModManager.Core.Protocol;

public sealed record AppIdentity(string Version, string Distribution);

/// <summary>
/// UI 能调的方法集合。目前只有只读方法；写操作会在 P2 加进来，
/// 走同一套 dispatcher，并在宿主侧持有 DataRootLock。
/// </summary>
public static class RrmRpcService
{
    public static JsonRpcDispatcher Create(RrmSession session, AppIdentity identity)
    {
        var dispatcher = new JsonRpcDispatcher();

        dispatcher.On("app.info", _ => new
        {
            identity.Version,
            identity.Distribution,
            session.DataRoot,
            Presets = GamePresets.All.Select(p => new
            {
                p.Id,
                p.DisplayName,
                Mode = p.Mode.ToString(),
                p.NexusDomain,
            }),
        });

        dispatcher.On("games.list", _ => session.Games.List());

        dispatcher.On("mods.list", parameters =>
        {
            var gameKey = RpcParams.GetString(parameters, "gameKey");
            var enabled = gameKey is null
                ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                : new HashSet<string>(session.Selections.Get(gameKey).ModIds, StringComparer.OrdinalIgnoreCase);

            return session.Library.List().Select(mod => new
            {
                mod.Id,
                mod.Name,
                mod.Version,
                mod.Author,
                mod.SourcePath,
                mod.RootPath,
                mod.InstalledAt,
                Files = mod.Files,
                Warnings = mod.Warnings,
                Nexus = mod.Nexus,
                Enabled = enabled.Contains(mod.Id),
            });
        });

        dispatcher.On("status.get", parameters =>
            session.Status(RpcParams.RequireString(parameters, "gameKey")));

        dispatcher.On("plan.get", parameters =>
        {
            var plan = session.Plan(RpcParams.RequireString(parameters, "gameKey"));
            return new
            {
                Writes = plan.Writes.Select(w => new { w.Path, w.ModId, Kind = w.Kind.ToString() }),
                Removes = plan.Removes.Select(r => r.Path),
                Restores = plan.Restores.Select(r => r.Path),
                Conflicts = plan.Conflicts,
                Problems = plan.Problems,
                plan.Notes,
                plan.IsNoOp,
                plan.HasBlockers,
            };
        });

        return dispatcher;
    }
}
