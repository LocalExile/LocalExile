using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;
using static Program;

/// <summary>Suffering's Frost Bomb (<c>EssenceFrostBomb</c>): a frost crystal forms at the target, then discharges after its
/// windup — cold damage and −30% cold resistance (cold exposure) to the players still in its radius. Kept apart from the other
/// essence spells so a change here cannot disturb them. (Its on-death Arctic Golem summon is a separate mechanic.)</summary>
public static partial class MapEssences
{
    const string FrostBombCrystalArt = "Metadata/Effects/Spells/frost_bomb/ice_crystal_loop.ao";
    const string FrostBombExplosionArt = "Metadata/Effects/Spells/frost_bomb/ice_discharge.ao";

    static async Task CastFrostBomb(Player conn, SpawnedMonster monster, Player target, SpecialSpell spell)
    {
        var catalog = SkillsFor(conn);
        var stats = catalog.EffectStats(spell.Effect, catalog.MaxLevelAt(spell.Effect, monster.Level)).ToDictionary(s => s.Item1, s => s.Item2);
        int Get(uint key) => stats.GetValueOrDefault(key);
        double radius = Math.Max(1, SkillArea.Radius(Get(Stat.ActiveSkillBaseAreaOfEffectRadius), Get, true));
        double windup = Math.Max(.5, Get(Stat.BaseSecondarySkillEffectDuration) / 1000.0);
        double exposureSeconds = Math.Max(1, Get(Stat.BaseSkillEffectDuration) / 1000.0);
        int exposure = Get(Stat.BaseColdDamageResistancePct);
        var damage = catalog.HitDamage(spell.Effect, monster.Level);
        var at = target.Walk.Position(AreaTime(target));
        uint crystal = SpawnEffect(conn, at, FrostBombCrystalArt, 2f);
        await AreaDelay(conn, windup);
        RemoveEffect(conn, crystal);
        // A pause, a departure or the caster's death stops the bomb between its steps.
        if (conn.Closed || conn.LeavingArea || conn.Paused || monster.Dead || monster.Life <= 0) return;
        // The discharge reads at the skill's own area (24 base, +50% final = 36 cells); the art is scaled to match it, so
        // the burst covers what it hits instead of looking smaller than its reach.
        uint boom = SpawnEffect(conn, at, FrostBombExplosionArt, 1.5f);
        _ = RemovePulseLater(conn, boom, 1.0);
        foreach (var player in PlayersNear(conn, at, radius).ToArray())
        {
            if (player.Immune || InGracePeriod(player)) continue;
            int extraRolls = BoneFeederHitUnlucky(monster, AreaTime(player)) ? -1 : 0;
            int amount = (int)Math.Clamp(damage.Roll(Random.Shared, extraRolls).MinTotal, 0, int.MaxValue);
            if (amount > 0 && TrySyntheticEnemyHit(player, DamageType.Cold, amount, block: true, spell: true, suppress: true,
                out _, monster))
            {
                await SendWorldRecord(player, player.Id,
                    PlayerLifeUpdate(player), "essence frost bomb");
                await SendPlayerEnergyShield(player);
                if (player.PlayerLife == 0) { await PlayerDied(player, "death from an essence frost bomb"); continue; }
            }
            if (exposure != 0)
            {
                uint key = Stat.BaseColdDamageResistancePct;
                var effects = Effects.GetOrCreateValue(player);
                ushort buff = player.NextBuff++;
                lock (effects)
                {
                    effects.Debuffs.RemoveAll(d => d.Until <= AreaTime(player) || d.Key == key);
                    effects.Debuffs.Add((new Dictionary<uint, int> { [key] = exposure }, AreaTime(player) + exposureSeconds, buff, key));
                }
                await SendWorldRecord(player, player.Id, InstanceEntities.AddBuff(player.Id, buff, 746,
                    u68: BitConverter.SingleToUInt32Bits((float)exposureSeconds)), $"essence frost bomb cold exposure {exposure}%");
                await RefreshStats(player);
            }
        }
        Console.WriteLine($"[map-content] essence frost bomb by 0x{monster.ObjectId:x} at ({at.X}, {at.Y}), radius {radius:0}");
    }
}
