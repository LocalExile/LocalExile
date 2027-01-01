using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Modding;
using static Game;
using static Program;

namespace GameServer.Modules.Delirium;

/// <summary>
/// Vengeful Stalker (Mods <c>MonsterAfflictionHasTeleportAndExplodeOnDeathDaemon</c>): a monster of the fog that carries it
/// does not die of the hit that would kill it. It stays at 1 life, a daemon brings it beside a target, and there it
/// explodes (GrantedEffects <c>AfflictionDaemonTeleportExplodeKill</c>), which is its death.
/// <para>Measured in the official recordings (13 of them in two areas, frames of 33 ms): the daemon uses its skill 2 to 8
/// frames after the lethal hit; 13 frames later both stand 6 cells before the target on each axis, and no enemy can choose
/// the monster any more, which still walks and attacks, the daemon with it; 51 frames after the use the blast hits around
/// the place of arrival, not around the monster, and the monster is gone without a corpse. The radius is the client's own
/// (its action class: 20 cells).</para>
/// <para>Own choices, where the recordings do not say it: the target is the nearest player (the official daemon also takes
/// totems and minions) within 100 cells, re-picked at arrival if the first target is no longer eligible; with nobody there
/// it explodes where it stands; the death counts for the player who landed the lethal hit but is not their own hit; when
/// the encounter ends first, the monster dies without the blast.</para>
/// </summary>
static class DeliriumDeathStalker
{
    const string SkillEffect = "AfflictionDaemonTeleportExplodeKill", Daemon = "Metadata/Monsters/Daemon/AfflictionTeleportAndExplodeDaemon";
    const string HiddenStatsKey = "VengefulStalkerHidden";
    const ushort SkillId = DeliriumDeathDaemon.FirstSkill;
    const double Frame = .033, UseAfter = 4 * Frame, ArriveAfter = 13 * Frame, BurstAfter = 51 * Frame, Reach = 100;
    const int Beside = 6;

    static IModuleLifetime? lifetime;
    static bool cleared;
    static bool Active => !cleared && CurrentGameRules && (lifetime?.IsActive ?? true);

    /// <summary>Binds the current module generation so in-flight work stops on a Delirium-only reload.</summary>
    public static void Attach(IModuleLifetime module)
    {
        lifetime = module;
        cleared = false;
    }

    /// <summary>A monster that waits for its lethal hit, or is on its way to the blast (<see cref="Hold"/>).</summary>
    sealed class Carrier
    {
        public required Action<SpawnedMonster> Lethal;
        public StagedAttack? Hold;
        public double Until;
    }

    static readonly ConditionalWeakTable<SpawnedMonster, Carrier> Carriers = [];
    // The modifier's own stat: the body goes with the death.
    static readonly Dictionary<uint, int> NoCorpse = new() { [Stat.BaseMonsterWillBeDeletedOnDeath] = 1 };
    // The server-side targeting filters read Effects, not the client-only AreaStats packet.
    static readonly Dictionary<uint, int> Hidden = new() { [Stat.IgnoredByEnemyTargetSelection] = 1 };

    /// <summary>Catches the lethal hit of a carrier while it stands in the fog, unless something else already does (Einhar's
    /// net). Under the area's frame.</summary>
    public static void Watch(Player player, DeliriumMirrorEncounter.MirrorState state, uint id, SpawnedMonster monster, bool inFog, double now)
    {
        if (!Active) return;
        if (Carriers.TryGetValue(monster, out var carrier))
        {
            if (carrier.Hold is { } hold)
            {
                // Whoever the blast was timed for has left: the monster can be killed again.
                if (now > carrier.Until) hold.Dispose();
                return;
            }
            if (ReferenceEquals(monster.OnFirstLethal, carrier.Lethal))
            {
                if (!inFog) Release(monster);
                return;
            }
        }
        if (!inFog || monster.OnFirstLethal is not null || monster.Invulnerable || player.Instance is not { } instance) return;
        var area = player.Area;
        carrier = new() { Lethal = _ => Caught(player, instance, area, state, id, monster) };
        Carriers.AddOrUpdate(monster, carrier);
        monster.OnFirstLethal = carrier.Lethal;
    }

    /// <summary>The next lethal hit kills the monster as any other.</summary>
    public static void Release(SpawnedMonster monster)
    {
        if (Carriers.TryGetValue(monster, out var carrier) && ReferenceEquals(monster.OnFirstLethal, carrier.Lethal))
            monster.OnFirstLethal = null;
        Carriers.Remove(monster);
    }

    /// <summary>An unloaded module must not catch a later hit. A monster on its way to the blast is let go by its hold.</summary>
    public static void Clear()
    {
        cleared = true;
        List<(SpawnedMonster Monster, Carrier Carrier)> entries = [];
        foreach (var pair in Carriers) entries.Add((pair.Key, pair.Value));
        foreach (var (monster, carrier) in entries)
        {
            if (ReferenceEquals(monster.OnFirstLethal, carrier.Lethal)) monster.OnFirstLethal = null;
            Carriers.Remove(monster);
            var hold = carrier.Hold;
            carrier.Hold = null;
            hold?.Dispose();
        }
    }

    // In the area's frame, under the hit's lock (TakeDamageLocked): the monster is at 1 life already.
    static void Caught(Player player, InstanceState instance, GameArea area, DeliriumMirrorEncounter.MirrorState state, uint id, SpawnedMonster monster)
    {
        if (!Active || !Carriers.TryGetValue(monster, out var carrier)
            || StagedAttack.Viewer(monster.LastHitBy ?? player, instance, area) is not { } killer) return;
        monster.DamageImmune = true;
        carrier.Until = area.Time + UseAfter + BurstAfter + 1;
        bool ended = false;
        StagedAttack? hold = null;
        hold = new(area, world =>
        {
            ended = true;
            if (ReferenceEquals(carrier.Hold, hold)) carrier.Hold = null;
            world.Stats.Set(id, Stat.IgnoredByEnemyTargetSelection, 0);
            world.Stats.Set(id, Stat.VirtualIsHiddenMonster, 0);
            if (monster.RemoveTemporaryStats(HiddenStatsKey)) monster.RebuildStats();
            if (monster.Dead) return;
            monster.DamageImmune = false;
        });
        if (!ended) carrier.Hold = hold;
        StagedAttack.After(killer, Frame, async () =>
        {
            bool left = false;
            try
            {
                if (!Active) return;
                left = await DeliriumDeathDaemon.Leave(killer, state, monster.Level, id, monster.Walk.Position(AreaTime(killer)), Daemon,
                    [SkillEffect], UseAfter - Frame, async daemon =>
                    {
                        using (hold)
                        {
                            if (!Active) return;
                            await Stalk(killer, daemon, id, monster);
                            if (Active) await End();
                        }
                    }, active: () => Active);
                if (!left && Active) await End();   // no daemon came, as when the encounter ended in this frame
            }
            finally
            {
                if (!left) hold.Dispose();
            }

            async Task End()
            {
                if (StagedAttack.Viewer(killer, instance, area) is { } viewer) await Die(viewer, area, id, monster);
            }
        });
    }

    // Everything up to and with the blast. It ends early with the encounter, or when something else took the monster.
    static async Task Stalk(Player player, DeliriumDeathDaemon daemon, uint id, SpawnedMonster monster)
    {
        if (!Active || daemon.Viewer(player) is not { } first || daemon.Monster.Variety is not { } variety) return;
        double start = AreaTime(first);
        Player? target = MonsterPerception.NearestLiving(first, first.Frames.Players(), daemon.At, start, Reach, peer => StagedAttack.Eligible(peer, daemon.Instance));
        var aim = target?.Walk.Position(start) ?? daemon.At;
        if (!Active) return;
        await SendWorldRecord(first, daemon.Id, InstanceProtocol.ActionStartedNow(daemon.Id, daemon.At.X, daemon.At.Y, aim.X, aim.Y, SkillId,
            daemon.Monster.NextSequence(), first.MonsterOrderFlags, target?.Id ?? 0), $"0x01ab Vengeful Stalker 0x{daemon.Id:x}");

        if (!await Follow(start + ArriveAfter) || daemon.Viewer(player) is not { } there) return;
        double now = AreaTime(there);
        if (target is null || !StagedAttack.Eligible(target, daemon.Instance))
            target = MonsterPerception.NearestLiving(there, there.Frames.Players(), daemon.At, now, Reach, peer => StagedAttack.Eligible(peer, daemon.Instance));
        if (target is not null) aim = target.Walk.Position(now);
        var at = target is null ? monster.Walk.Position(now) : CampaignBossHelpers.WalkableNear(there, (aim.X - Beside, aim.Y - Beside));
        if (target is not null)
        {
            monster.Walk.Teleport(at.X, at.Y, now);
            await SendWorldRecord(there, id, InstanceProtocol.Teleport(id, at.X, at.Y, worldZ: InstanceProtocol.FollowTerrainZ),
                $"0x01b7 Vengeful Stalker monster 0x{id:x} at ({at.X}, {at.Y})");
        }
        monster.SetTemporaryStats(HiddenStatsKey, Hidden);
        monster.RebuildStats();
        SetStats(there, id, [(Stat.IgnoredByEnemyTargetSelection, 1), (Stat.VirtualIsHiddenMonster, 1)]);

        if (!await Follow(start + BurstAfter) || daemon.Viewer(player) is not { } viewer) return;
        if (target is null) at = monster.Walk.Position(AreaTime(viewer));
        var skills = SkillsFor(viewer);
        int effect = skills.EffectRow(SkillEffect);
        if (BossKits.AreaRadius(skills, effect, daemon.Monster.Level) is not { } radius) return;
        await StagedAttack.HitPlayers(daemon.Instance, daemon.Id, daemon.Monster, BossKits.TriggeredHit(viewer, daemon.Monster, variety, effect, SkillId),
            cell => Dist(at, cell) <= radius, () => Active && daemon.Viewer(player) is not null);

        // The daemon goes where the monster goes, each frame.
        async Task<bool> Follow(double time)
        {
            while (Active && daemon.Viewer(player) is { } present && ReferenceEquals(present.Area.Monsters.GetValueOrDefault(id), monster) && !monster.Dead)
            {
                double next = AreaTime(present);
                await daemon.Move(present, monster.Walk.Position(next));
                if (!Active) return false;
                if (time - next <= .001) return true;
                if (!await daemon.Until(player, Math.Min(time, next + Frame), lifetime?.Stopping ?? default)) return false;
            }
            return false;
        }
    }

    // The same commit a lethal hit reaches (lethal state captured, life 0, MonsterKilled), once, as Final Gasp's end.
    static async Task Die(Player killer, GameArea area, uint id, SpawnedMonster monster)
    {
        if (!Active) return;
        using (ProjectileMutation(killer))
        {
            if (!CurrentGameWork || monster.Dead || !ReferenceEquals(area.Monsters.GetValueOrDefault(id), monster)) return;
            Carriers.Remove(monster);
            CaptureLethalStateLocked(killer, monster);
            monster.Life = 0;
            monster.Aggro = false;
            monster.Dead = true;
            monster.ActionGeneration++;
            monster.SetTemporaryStats("VengefulStalker", NoCorpse);
            monster.RebuildStats();   // the cleanup reads it at once
            CleanupDeadMonsterLocked(area, id, monster);
            if (killer.Instance?.World is { } instanceWorld && ReferenceEquals(instanceWorld.Frames.Area, area))
                area.Defer(world =>
                {
                    if (ReferenceEquals(instanceWorld.Frames.Area, world) && !world.Monsters.ContainsKey(id))
                        instanceWorld.MonsterOrigins.TryRemove(id, out _);
                });
            CollectVaalSoulAtDeathLocked(killer, monster);
        }
        SetStats(killer, id, [(Stat.HideMiniLifeBar, 1)]);
        await SendWorldRecord(killer, id, InstanceProtocol.LifeUpdate(id, 0), $"0x01b1 monster 0x{id:x} ({monster.Label}) Vengeful Stalker ends");
        await MonsterKilled(killer, id, monster, byMinion: true, byHit: false, skillStats: null, meleeKill: false);
    }
}
