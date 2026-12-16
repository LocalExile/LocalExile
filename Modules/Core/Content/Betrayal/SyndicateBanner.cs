using System.Collections.Frozen;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Betrayal;

/// <summary>BetrayalSummonBanner grants alternate_minion 373. Its variety has an
/// InvisibleAura id but the actor type and both aura effects are the Blackguard banner.</summary>
internal sealed class SyndicateBanner
{
    const string Aura = "BetrayalBannerAuraMod";
    internal const int Variety = 4873;

    static readonly (int Radius, FrozenDictionary<uint, int> Stats) buff = ReadBuff();
    static (int, FrozenDictionary<uint, int>) ReadBuff()
    {
        if (ClientTables.TableOrEmpty("Mods").First("Id", Aura) is not { } mod
            || mod.IntOrNull("BuffTemplate1") is not int row
            || ClientTables.TableOrEmpty("BuffTemplates").Row(row) is not { } template) return (0, FrozenDictionary<uint, int>.Empty);
        var stats = new Dictionary<uint, int>();
        for (int i = 1; i <= 3; i++)
            stats[(uint)mod.Int($"StatsKey{i}") + 1] = mod.Int($"Stat{i}Min");
        return (template.Int("AuraRadius"), stats.ToFrozenDictionary());
    }

    internal static StateMachineData? Initial(MonsterCatalog.Variety variety, StateMachineData? current) =>
        variety.Row == Variety ? current?.Set("banner_state", 1) : current;

    int version = -1;
    double next;
    readonly List<(int X, int Y)> banners = [];

    internal bool NeedsTick(GameArea area) => banners.Count != 0 || area.MonstersVersion != version;

    // One area runner. Rebuild on spawn/removal, then only sample movement while
    // a banner lives. The first scan after a module reload also removes stale buffs.
    internal void Step(GameArea area, double now)
    {
        if (!NeedsTick(area) || (now < next && area.MonstersVersion == version)) return;
        bool clear = banners.Count != 0 || version == -1;
        banners.Clear();
        version = area.MonstersVersion;
        next = now + .15;
        var living = area.SyncLivingMonsters();
        foreach (var (_, body) in living)
            if (body.Variety?.Row == Variety)
            {
                body.Attack = null; // NoAi.ais, zero granted effects
                if (body.Hostile) banners.Add(body.Walk.Position(now));
            }
        if (banners.Count == 0 && !clear) return;
        foreach (var (_, target) in living)
        {
            bool covered = false;
            if (banners.Count > 0 && target.Hostile && target.Variety?.Row != Variety && !target.ScriptHeld)
            {
                var at = target.Walk.Position(now);
                foreach (var point in banners)
                    if (double.Hypot(at.X - point.X, at.Y - point.Y) <= buff.Radius)
                    {
                        covered = true;
                        break;
                    }
            }
            if (!covered) target.RemoveTemporaryStats(Aura);
            else if (target.TemporaryStats.GetValueOrDefault(Aura) != buff.Stats)
                target.SetTemporaryStats(Aura, buff.Stats);
        }
    }
}
