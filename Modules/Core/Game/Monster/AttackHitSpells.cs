using System.Collections.Concurrent;
using GameServer.Core.World;

/// <summary>
/// The spells a monster casts when an attack of its hits (monster_cast_spell_%_on_attack_hit): the Beyond demons' Flame and
/// Frost Calls, Morgrants' three Calls, the Mutated Chieftain's and Terese Napora's, the Storm Call of Izaro's Lieutenant of
/// the Mace, Glace's Ice Nova. They are no moves the monster picks: each unblocked attack hit on a player, a minion or a
/// companion rolls each one's chance at the effect's level, off its own cooldown. A nova goes off round the monster, any
/// other at the cell that was struck.
/// </summary>
public static partial class Game
{
    static readonly RuleTable<SkillCatalog, ConcurrentDictionary<int, bool>> AttackHitSpellCache = new();
    const string GlaceIceNovaArt = "Metadata/Effects/Spells/icenova_02/ice_nova.ao";

    internal static bool IsAttackHitSpell(SkillCatalog catalog, int effect)
    {
        if (effect < 0) return false;
        var known = AttackHitSpellCache.GetValue(catalog, static _ => new ConcurrentDictionary<int, bool>());
        return known.TryGetValue(effect, out bool casts) ? casts : known[effect] =
            catalog.EffectStats(effect, 1).Any(stat => stat is (Stat.MonsterCastSpellPctOnAttackHit, > 0));
    }

    static IReadOnlyList<int>? RollAttackHitSpellsLocked(Player player, SpawnedMonster m, double now)
    {
        if (m.Variety?.GrantedEffects is not { } effects) return null;
        var catalog = SkillsFor(player);
        List<int>? cast = null;
        foreach (int effect in effects)
        {
            if (!IsAttackHitSpell(catalog, effect) || m.KitReadyAt.GetValueOrDefault(effect) > now) continue;
            int chance = GolemData.Skill(catalog, effect, m.Level).Stats.GetValueOrDefault(Stat.MonsterCastSpellPctOnAttackHit);
            if (!RandomRolls.Chance(chance, 100, player.IncomingHitRandom)) continue;
            if (MonsterKits.NativeCooldown(player, effect, m.Level) is > 0 and var cooldown)
                m.KitReadyAt[effect] = now + cooldown / Math.Max(.01, 1 + m.Effects[Stat.BaseCooldownSpeedPlusPct] / 100d);
            (cast ??= []).Add(effect);
        }
        return cast;
    }

    static void QueueAttackHitSpellsLocked(Player player, uint id, SpawnedMonster m, MonsterAttack attack,
        (int X, int Y) struck, double now)
    {
        if (m.Hostile && !attack.Spell && !attack.Secondary && m.Variety is { } variety
            && RollAttackHitSpellsLocked(player, m, now) is { } spells)
            ProjectilesFor(player).Enqueue(() => CastAttackHitSpells(player, id, m, variety, spells, struck));
    }

    static async Task CastAttackHitSpells(Player player, uint id, SpawnedMonster m, MonsterCatalog.Variety variety,
        IReadOnlyList<int> effects, (int X, int Y) struck)
    {
        foreach (int effect in effects)
        {
            if (!MonsterPresent(player, id, m)) return;
            var raw = BossKits.AttackFor(player, variety, m.Level, effect, 0x4000);
            if (BossKits.Shaped(player, variety, m.Level, effect, raw) is not { AreaRadius: > 0 } shaped) continue;
            var spell = shaped with
            {
                Effect = effect,
                // The mods' own hit: MonsterTemporaryHit adds the temporary stats when it lands.
                Damage = m.Mods.Effects.Hit(shaped.Damage, m.Level, shaped.SkillPhysicalToFire, shaped.SkillPhysicalToCold,
                    shaped.SkillPhysicalToLightning),
                AreaRadius = shaped.AreaRadius * m.Effects.AreaScaleFactor,
            };
            var strike = shaped.Strike ?? new(0, null, effect == BossKits.GlaceIceNovaEffect ? GlaceIceNovaArt : null, 1, false);
            await PlaceMonsterMarker(player, id, m, spell, strike, spell.AreaAtSelf ? m.Walk.Position(AreaTime(player)) : struck);
        }
    }
}
