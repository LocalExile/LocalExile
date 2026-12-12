using GameServer.Core.Protocol.Instance;
using GearCast = GameServer.Modules.Betrayal.BetrayalRun.GearCast;

namespace GameServer.Modules.Betrayal;

public sealed partial class BetrayalEncounter
{
    // BetrayalElreonRelic.ot. The stationary relic's only skill is a SuicideExplosion.
    // It emerges, casts once, then dies. A killed or dismissed relic cannot detonate.
    static readonly MonsterModSet RelicMods = new([], [], MonsterModEffects.None.Plus(Stat.MonsterRarityDamagePlusPctFinal, -70));

    static async Task<GearCast> AdvanceRelics(Player p, BetrayalRun run, MonsterCatalog.Variety variety, GearCast cast, double now)
    {
        var catalog = SkillsFor(p);
        int effect = catalog.EffectRow("BetrayalRelicExplosion");
        var next = new GearCast(cast.Effect, Math.Max(now, cast.Expires), []);
        if (effect < 0 || catalog.MonsterContactPool(variety.Id, "SpellAreaOfEffect")?.FirstOrDefault() is not { } clip)
        {
            await Retire(p, run, cast);
            return next;
        }
        int duration = catalog.CastTimeMs(effect);
        var instance = p.Instance;
        foreach (uint id in cast.Summons)
        {
            if (p.Area.Monsters.GetValueOrDefault(id) is not { Dead: false, Life: > 0 } relic
                || relic.SummonerId != run.Member || relic.Variety?.Row != variety.Row) continue;
            if (!cast.Pending)
            {
                await SendWorldRecord(p, id, InstanceProtocol.AnimationUpdate(id, 0, clip.Index, (float)clip.LengthMs / duration),
                    $"0x01b2 Unholy Relic 0x{id:x} prepares to explode");
                continue;
            }
            var origin = relic.Walk.Position(now);
            using (ProjectileMutation(p))
            {
                if (relic.Dead || relic.Life == 0) continue;
                relic.Dead = relic.DeathSkillsTriggered = true;
                relic.Life = 0;
                relic.ActionGeneration++;
                CleanupDeadMonsterLocked(p.Area, id, relic);
            }
            await SendWorldRecord(p, id, InstanceProtocol.LifeUpdate(id, 0), $"0x01b1 Unholy Relic 0x{id:x} explodes");
            if (relic.Attack is not { } explosion || explosion.Effect != effect) continue;
            double radius = SkillArea.Radius(15, key => relic.Effects[key], spell: true);
            double factor = DamageToMinions(catalog, effect, run.Level);
            foreach (var peer in Clients(p))
                await ArenaHazards.Hit(peer, id, relic, explosion, pos => Distance(pos, origin) <= radius,
                    () => ReferenceEquals(peer.Instance, instance), factor);
        }
        return cast.Pending ? next : cast with { Ready = now + duration * (clip.ContactFraction ?? 1) / 1000d, Pending = true };
    }
}
