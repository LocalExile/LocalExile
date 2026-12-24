using System.Collections.Concurrent;
using GameServer.Core.World;

/// <summary>
/// The spells a monster's Cyclone casts (cast_on_cyclone_contact_%): Chayula's projectiles, the Sandworn Slaves' sand sparks, the
/// Aspect of Destruction's Storm Call, the Forged Cage Mauler's chaos projectile, Lunaris' glaive. They are no moves the monster
/// picks: each contact of the spin (the clip's contact keyframe, which is also when the spin deals its damage) rolls the chance,
/// whether it touches anybody or not. A projectile leaves the monster toward its target, a strike marks the target's cell.
/// </summary>
public static partial class Game
{
    static readonly RuleTable<SkillCatalog, ConcurrentDictionary<int, bool>> CycloneSpellCache = new();

    internal static bool IsCycloneSpell(SkillCatalog catalog, int effect)
    {
        if (effect < 0) return false;
        var known = CycloneSpellCache.GetValue(catalog, static _ => new ConcurrentDictionary<int, bool>());
        return known.TryGetValue(effect, out bool casts) ? casts : known[effect] =
            catalog.EffectStats(effect, 1).Any(stat => stat is (Stat.CastOnCycloneContactPct, > 0));
    }

    internal static async Task CastCycloneSpells(Player player, uint id, SpawnedMonster m, int action, ushort sequence)
    {
        if (m.Variety is not { GrantedEffects: { } effects } variety) return;
        var catalog = SkillsFor(player);
        foreach (int effect in effects)
        {
            if (!IsCycloneSpell(catalog, effect)
                || !RandomRolls.Chance(GolemData.Skill(catalog, effect, m.Level).Stats.GetValueOrDefault(Stat.CastOnCycloneContactPct), 100, AreaRng(player)))
                continue;
            var raw = BossKits.AttackFor(player, variety, m.Level, effect, 0x4000);
            if (BossKits.Shaped(player, variety, m.Level, effect, raw) is not { } shaped) continue;
            var spell = shaped with
            {
                Effect = effect,
                // The mods' own hit: MonsterTemporaryHit adds the temporary stats when it lands.
                Damage = m.Mods.Effects.Hit(shaped.Damage, m.Level, shaped.SkillPhysicalToFire, shaped.SkillPhysicalToCold,
                    shaped.SkillPhysicalToLightning),
                AreaRadius = shaped.AreaRadius * m.Effects.AreaScaleFactor,
            };
            double now = AreaTime(player);
            var aim = player.Walk.Position(now);
            if (spell.Projectile is { } projectile)
                ReleaseSharedVolley(player, id, m, spell, projectile, action, aim, sequence);
            else if (spell.AreaRadius > 0)
                await PlaceMonsterMarker(player, id, m, spell, spell.Strike ?? new(0, null, null, 1, false),
                    spell.AreaAtSelf ? m.Walk.Position(now) : aim);
        }
    }
}
