using GameServer.Core;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Ultimatum;

public sealed partial class UltimatumModule
{
    async Task SpawnStalker(Player p, Live live, UltimatumTables.DaemonConfig config, ushort hash, (int X, int Y) at, double now)
    {
        string[] effects = config.Rank switch
        {
            1 => ["UltimatumMeleeApplyRuin"],
            2 => ["UltimatumMeleeApplyRuin", "MPSPhantasmBasicRuin"],
            3 => ["UltimatumMeleeApplyRuin", "MPSPhantasmBasicRuin", "MPSRevenantRuinSpray", "MPSUltimatumRevanantRuinSpray2"],
            _ => ["MPSPhantasmBasicRuin", "MPSRevenantRuinSpray", "MPSUltimatumRevanantRuinSpray2", "EAAUltimatumRevenantTeleport"],
        };
        var native = config.Variety.GrantedEffects!.Where(e => effects.Contains(SkillsFor(p).EffectId(e))).ToArray();
        var mods = WaveModifiers(p, live);
        var kit = BossKits.KitFromEffects(p, config.Variety, live.Level, native, mods.Effects);
        if (kit.Count == 0) throw new InvalidDataException("Stalking Ruin has no native skill executor");
        uint id = await SpawnMonster(p, config.Variety, live.Level, MonsterRarity.Normal, at.X, at.Y,
            ownedKit: kit, extraMods: mods, instanceOwned: true,
            owned: (admitted, body) =>
            {
                live.Members.TryAdd(admitted, 0); body.NoRewards = true; body.DamageImmune = true;
                // The native shade's own Ruin skills supply their hit stat. Tier speed is server calibration.
                body.SetTemporaryStats("Ultimatum/Stalker", new Dictionary<uint, int>
                { [Stat.BaseMovementVelocityPlusPct] = (config.Rank - 1) * 20 });
            });
        if (id == 0) throw new InvalidDataException("Stalking Ruin could not be spawned");
        await SetMonsterStateAsync(p, id, p.Area.Monsters[id], "ruinous", 1);
        lock (live.Checkpoint)
        {
            live.Members.TryAdd(id, 0); live.Daemons.Add(new(id, hash, now));
        }
        Keep(p, live, defer: true);
    }
}
