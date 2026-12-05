using GameServer.Core.Protocol.Instance;
using static Game;

/// <summary>Final Gasp on Nightmare maps (stat <c>map_rare_monsters_have_final_gasp</c>, "Rare monsters in area Temporarily
/// Revive on death"). Client data: monster mod 33251 FromMapModFinalGasp (stat 7563 retaliation_godmode_ghost_duration_ms
/// 5000, 1940 corpse_cannot_be_destroyed, 1941 cannot_be_dominated), buff 1053 godmode_ghost (damage immune, cannot die, hidden
/// monster), daemon variety 6705 GodmodeGhostNovaDaemon with GrantedEffects 2797 GodmodeGhostProjectileBlack (8 projectiles,
/// cast 1200 ms, cooldown 1500 ms).
/// A rare spawned in such a map is armed (<see cref="SpawnedMonster.OnFirstLethal"/>): the first lethal hit of any kind leaves it
/// at 1 life, makes it damage-immune with buff 1053 for the window while a daemon casts the nova every 1.5 s, then the monster
/// dies once through the ordinary kill path (loot, experience, kill counters, on-death mods), credited to the player who struck
/// the lethal hit. Nothing here runs on a hit except the one null check in <c>TakeDamageLocked</c>.
/// ESTIMATED: the buff's own stats (the client table gives none), the AI cadence beyond the 1.5 s cooldown, the nova's reach
/// and the width of a projectile (the ghost's skill is drawn by the client, the hit is the server's).</summary>
public static class MapFinalGasp
{
    /// <summary>BuffDefinitions 1053 godmode_ghost.</summary>
    public const ushort GhostBuffRow = 1053;
    /// <summary>The window, seconds: mod 33251's retaliation_godmode_ghost_duration_ms (5000).</summary>
    public const double WindowSeconds = 5;

    /// <summary>Whether a rare spawned for this player's map carries Final Gasp. Decided once at spawn.</summary>
    public static bool Applies(Player player, MonsterRarity rarity, bool friendly, bool scripted) =>
        rarity == MonsterRarity.Rare && !friendly && !scripted
        && MapModsOf(player)?.Get(Stat.MapRareMonstersHaveFinalGasp) > 0;

    /// <summary>Arms the rare: its first lethal hit starts the ghost window.</summary>
    public static void Arm(Player player, uint id, SpawnedMonster monster) =>
        monster.OnFirstLethal = target => Begin(player, id, target);

    // In the area's frame, under the hit's lock: the monster is at 1 life already.
    static void Begin(Player spawner, uint id, SpawnedMonster m)
    {
        var instance = spawner.Instance;
        var area = spawner.Area;
        var killer = m.LastHitBy is { Closed: false, LeavingArea: false } by && ReferenceEquals(by.Instance, instance) ? by : spawner;
        double now = AreaTime(killer);
        m.DamageImmune = true;
        m.Aggro = false;
        m.BusyUntil = now + WindowSeconds;
        m.ActionGeneration++;
        area.Buffs.Set(id, new Buff(GhostBuffRow, killer.Id, U68: Buff.Seconds(WindowSeconds)));
        Console.WriteLine($"[map-content] final gasp: {m.Label} 0x{id:x} becomes a ghost for {WindowSeconds:0.#} s (killer {CharacterName(killer)})");
        _ = AreaFrames.Start(() => Run(spawner, killer, id, m, instance, area));
    }

    static async Task Run(Player spawner, Player killer, uint id, SpawnedMonster m, InstanceState? instance, GameArea area)
    {
        try
        {
            Player? Runner()
            {
                if (!CurrentGameWork) return null;
                bool Here(Player p) => !p.Closed && !p.LeavingArea && ReferenceEquals(p.Instance, instance) && ReferenceEquals(p.Area, area);
                if (Here(killer)) return killer;
                if (Here(spawner)) return spawner;
                return instance is null ? null : instance.PlayersExcept(0).FirstOrDefault(Here);
            }
            bool Present() => !m.Dead && ReferenceEquals(area.Monsters.GetValueOrDefault(id), m);
            double elapsed = 0;
            const double cast = 1.2, cycle = 1.5;
            while (elapsed + cast <= WindowSeconds)
            {
                if (Runner() is not { } caster || !Present()) return;
                var at = m.Walk.Position(AreaTime(caster));
                await MapStrongboxes.CastGhostNova(caster, at);
                elapsed += cycle;
                if (Runner() is not { } waiter) return;
                await AreaDelay(waiter, cycle - cast);
            }
            if (Runner() is not { } last) return;
            if (elapsed < WindowSeconds) await AreaDelay(last, WindowSeconds - elapsed);
            if (Runner() is not { } finisher || !Present()) return;
            await Die(finisher, id, m);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[map-content] final gasp failed: {ex.GetType().Name}: {ex.Message}");
        }
    }

    // The real death: the buff ends and the monster is killed through the ordinary path, once.
    static async Task Die(Player runner, uint id, SpawnedMonster m)
    {
        using (ProjectileMutation(runner))
        {
            if (!CurrentGameWork || m.Dead || runner.Area.Monsters.GetValueOrDefault(id) != m) return;
            m.DamageImmune = false;
            runner.Area.Buffs.ClearRow(id, GhostBuffRow);
            m.Life = 0;
            m.Aggro = false;
            m.Dead = true;
            m.ActionGeneration++;
            CleanupDeadMonsterLocked(runner.Area, id, m);
            CollectVaalSoulAtDeathLocked(runner, m);
        }
        SetStats(runner, id, [(Stat.HideMiniLifeBar, 1)]);
        await SendWorldRecord(runner, id, InstanceProtocol.LifeUpdate(id, 0), $"0x01b1 monster 0x{id:x} ({m.Label}) final gasp ends");
        await MonsterKilled(runner, id, m, byHit: false);
    }
}
