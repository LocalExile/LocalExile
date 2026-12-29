using GameServer.Core;
using GameServer.Core.Diagnostics;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    public const string MartyrExplosionEffect = "MartyrExplosion";
    public const string MartyrTouchModId = "TormentTouchedMonsterMartyr";
    public const string DeadhandTalismanModId = "TalismanMonsterChaosDamageAmulet";
    public const string DeadhandBloodWormVariety = "Metadata/Monsters/BloodWorm/TalismanBloodWorm";
    const string DeadhandTalismanEffect = "TalismanDaemonSummonBloodWormsWhenHit";
    const int MartyrBaseRadius = 15;
    const double DeadhandTalismanCooldownSeconds = 1.0;

    sealed record MartyrBlast(InstanceState Instance, uint SourceId, SpawnedMonster Monster,
        (int X, int Y) At, int Radius, MonsterAttack Attack);

    sealed class MartyrBlastQueue { public readonly List<MartyrBlast> Pending = []; }
    static readonly RuleTable<InstanceState, MartyrBlastQueue> MartyrBlasts = new();
    static readonly RuleTable<SpawnedMonster, object> MartyrReceipts = new();

    sealed class TalismanWormState { public double NextAt; }
    sealed record TalismanWormSpawn(InstanceState Instance, uint ParentId, byte Level, (int X, int Y) At, int Count);
    sealed class TalismanWormQueue { public readonly List<TalismanWormSpawn> Pending = []; }
    static readonly RuleTable<SpawnedMonster, TalismanWormState> TalismanWormCooldowns = new();
    static readonly RuleTable<InstanceState, TalismanWormQueue> TalismanWormSpawns = new();

    /// <summary>Whether <paramref name="monster"/> carries Tormented Martyr's Touch (<c>TormentTouchedMonsterMartyr</c>).</summary>
    public static bool HasMartyrTouch(SpawnedMonster monster)
    {
        if (Items.Mods.ById(MartyrTouchModId) is not { } mod) return false;
        foreach (var applied in monster.Mods.Mods)
            if (applied.Hash == mod.Hash) return true;
        return false;
    }

    /// <summary>Whether <paramref name="monster"/> carries Deadhand Talisman (<c>TalismanMonsterChaosDamageAmulet</c>).</summary>
    public static bool HasDeadhandTalisman(SpawnedMonster monster)
    {
        if (monster.Mods.Mods.Count == 0 || Items.Mods.ById(DeadhandTalismanModId) is not { } mod) return false;
        foreach (var applied in monster.Mods.Mods)
            if (applied.Hash == mod.Hash) return true;
        return false;
    }

    // S-411 (MartyrExplosion): queues the fire death explosion and ally frenzy charge grant for Martyr-touched monsters.
    public static bool QueueMartyrExplosionLocked(Player player, uint id, SpawnedMonster monster, (int X, int Y) at)
    {
        if (!CurrentGameWork || !monster.Hostile || (!monster.Dead && monster.Life > 0)
            || player.Instance is not { } instance || !HasMartyrTouch(monster)
            || MartyrReceipts.TryGetValue(monster, out _))
            return false;

        MartyrReceipts.Add(monster, new object());
        double now = AreaTime(player);

        int frenzyDist = monster.Effects[Stat.MonsterGrantsFrenzyChargesToAlliesWithinDistanceOnDeath];
        if (frenzyDist > 0)
        {
            foreach (var (allyId, ally) in player.Area.Monsters)
            {
                if (allyId == id || !ally.Hostile || ally.Dead || ally.Life == 0) continue;
                if (Dist(at, ally.Walk.Position(now)) <= frenzyDist)
                    GrantMonsterChargeLocked(player.Area, allyId, ally, ChargeType.Frenzy, now);
            }
        }

        int effectRow = SkillsFor(player).EffectRow(MartyrExplosionEffect);
        int lifePct = 1;
        if (effectRow >= 0)
        {
            var stats = SkillsFor(player).EffectStats(effectRow, 1).ToDictionary(s => s.Item1, s => s.Item2);
            int pct = stats.GetValueOrDefault(Stat.SuicideExplosionPctOfDefaultMonsterLifeToDealAsFire);
            if (pct > 0) lifePct = pct;
        }

        int level = Math.Clamp((int)monster.Level, 1, 100);
        int defaultLife = ClientTables.Has("DefaultMonsterStats")
            ? ClientTables.Table("DefaultMonsterStats").Row(level - 1)?.Int("MonsterLife") ?? (int)Math.Max(1, monster.MaxLife)
            : (int)Math.Max(1, monster.MaxLife);
        int baseFire = Math.Max(1, (int)Math.Round(defaultLife * lifePct / 100.0));
        var damage = monster.Mods.Effects.Hit(DamagePacket.Of(DamageType.Fire, baseFire, baseFire));
        int radius = SkillArea.Radius(MartyrBaseRadius, k => monster.Effects[k], spell: true);
        var attack = new MonsterAttack(SkillCatalog.FirstSkillId, 1.0, radius, damage)
        {
            Spell = true,
            Secondary = true,
        };

        MartyrBlasts.GetOrCreateValue(instance).Pending.Add(new(instance, id, monster, at, radius, attack));
        return true;
    }

    // S-412 (TalismanDaemonSummonBloodWormsWhenHit): rolls 80% on hit damage taken to summon 2 Blood Worms.
    public static bool QueueTalismanBloodWormsOnHitLocked(Player player, uint id, SpawnedMonster monster,
        double now, Random random)
    {
        if (!CurrentGameWork || !monster.Hostile || monster.Dead || monster.Life == 0
            || player.Instance is not { } instance || !HasDeadhandTalisman(monster))
            return false;

        var state = TalismanWormCooldowns.GetOrCreateValue(monster);
        if (now < state.NextAt) return false;

        int effectRow = SkillsFor(player).EffectRow(DeadhandTalismanEffect);
        int chance = 80;
        int count = 2;
        if (effectRow >= 0)
        {
            var stats = SkillsFor(player).EffectStats(effectRow, 1).ToDictionary(s => s.Item1, s => s.Item2);
            if (stats.GetValueOrDefault(Stat.CastOnAnyDamageTakenPct) is > 0 and var c) chance = c;
            if (stats.GetValueOrDefault(Stat.NumberOfMonstersToSummon) is > 0 and var n) count = n;
        }
        if (chance < 100 && random.Next(100) >= chance) return false;

        state.NextAt = now + DeadhandTalismanCooldownSeconds;
        TalismanWormSpawns.GetOrCreateValue(instance).Pending
            .Add(new(instance, id, monster.Level, monster.Walk.Position(now), count));
        return true;
    }

    public static async Task TickMonsterModSkillTriggers(Player player)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.Paused
            || !IsMonsterRunner(player) || player.Instance is not { } instance)
            return;

        await TickArcaneNovas(player);
        // The runner may have gone during the nova's sends: leave the queues for whoever runs the instance next.
        if (!CurrentGameWork || player.Closed || player.LeavingArea || !ReferenceEquals(player.Instance, instance))
            return;
        if (MartyrBlasts.TryGetValue(instance, out var blasts) && blasts.Pending.Count > 0)
        {
            MartyrBlast[] due = [.. blasts.Pending];
            blasts.Pending.Clear();
            foreach (var blast in due)
            {
                var members = instance.PlayersExcept(player.Id).Prepend(player).Distinct().ToArray();
                foreach (var member in members)
                {
                    try
                    {
                        await ArenaHazards.Hit(member, blast.SourceId, blast.Monster, blast.Attack,
                            at => Dist(at, blast.At) <= blast.Radius,
                            () => CurrentGameWork && ReferenceEquals(member.Instance, blast.Instance));
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        Console.WriteLine(
                            $"[monsters] Martyr death explosion 0x{blast.SourceId:x}" +
                            $" on {Program.CharacterName(member)} failed: {ServerLog.Describe(ex)}");
                    }
                }
            }
        }

        if (TalismanWormSpawns.TryGetValue(instance, out var spawns) && spawns.Pending.Count > 0)
        {
            TalismanWormSpawn[] due = [.. spawns.Pending];
            spawns.Pending.Clear();
            if (Monsters.Find(DeadhandBloodWormVariety) is not { Supported: true } wormVariety) return;
            foreach (var spawn in due)
            {
                for (int i = 0; i < spawn.Count; i++)
                {
                    if (!CurrentGameWork || player.Closed || player.LeavingArea
                        || !ReferenceEquals(player.Instance, spawn.Instance))
                        return;
                    int ox = spawn.At.X + (i == 0 ? 4 : -4);
                    int oy = spawn.At.Y + (i == 0 ? 2 : -2);
                    if (!player.Layout.WalkableFor(ox, oy, 0)) (ox, oy) = spawn.At;
                    await SpawnMonster(player, wormVariety, spawn.Level, MonsterRarity.Normal,
                        ox, oy, alone: true, unrisen: false,
                        ownedAdmission: () => CurrentGameWork && !player.Closed && !player.LeavingArea
                            && ReferenceEquals(player.Instance, spawn.Instance),
                        owned: (_, worm) =>
                        {
                            worm.SummonerId = spawn.ParentId;
                            worm.NoRewards = true;
                            worm.Aggro = true;
                        });
                }
            }
        }
    }
}
