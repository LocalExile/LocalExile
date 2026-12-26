using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Data.Ggpk;
using GameServer.Data.Terrain;
using GameServer.Modding;
using static Game;

/// <summary>Al-Hezmin's influenced map. Only the apparition is a combatant. The human actor, vipers and
/// acid emitters are retired with the encounter and never enter the boss reward path.</summary>
static class HunterCitadel
{
    const byte Ruleset = 100;
    const string Defeated = "AtlasCitadel.Hunter.Defeated";
    const string Hunter = "Metadata/Monsters/AtlasExiles/AtlasExile3";
    const string Apparition = Hunter + "ApparitionUber";
    const string Melee = Hunter + "BurrowingViperMelee", Ranged = Hunter + "BurrowingViperRanged";
    const string Daemon = Hunter + "AcidPitDaemon";
    const string Mechanics = "Metadata/Monsters/AtlasExiles/ArenaMechanics/";
    const string Blocker = Mechanics + "AtlasExileArenaBlocker";
    const string Pit = Mechanics + "AtlasExile3AcidPit";
    const string Table = "Metadata/MiscellaneousObjects/AtlasCitadelWatchstoneTable";
    const ushort Acid = 1447; // basilisk_acid_bbq_aura, base_chaos_damage_taken_per_minute
    static readonly RuleTable<InstanceState, Encounter> Runs = new();
    static readonly Lazy<RoomFile> Room = new(() => RoomFile.Parse(TerrainText.Decode(
        GamePack.Default.Read("metadata/terrain/endgame/mapatlasexiles_boss3/rooms/snake.arm"))));

    static bool Applies(Player player) => MapModsOf(player)?.Get(Stat.MapContainsCitadel) == 3;

    /// <summary>The Conqueror who is fought in this map's citadel, or null (the other three have no fight yet).</summary>
    internal static string? BossOf(Player player) => Applies(player) ? Apparition : null;

    // FUN_14174f490 consumes all nine bytes directly. The first byte is the completion flag.
    internal static byte[] Packet(bool complete) => InstanceRulesets.Data(Ruleset,
        new BlobWriter().U8(complete ? (byte)1 : (byte)0).F32(.001f).F32(.001f).ToArray());

    internal static (byte Row, byte? PreloadGroup)? Header(Player player) => Applies(player) ? (Ruleset, null) : null;

    internal static async Task Enter(Player player)
    {
        if (!Applies(player)) return;
        bool complete = player.Instance.HasState(Defeated);
        await Send(player, Packet(complete), "0x02c9 AtlasCitadelRules");
        if (!complete) Runs.GetOrCreateValue(player.Instance).Bind(player);
    }

    internal static Func<Player, double, Task>? ForArea(Player player) =>
        Applies(player) && !player.Instance.HasState(Defeated) ? Runs.GetOrCreateValue(player.Instance).Tick : null;

    internal static Task Leaving(Player player, string reason)
    {
        if (player.Instance is { } instance && Runs.TryGetValue(instance, out var encounter)) encounter.Leave(player);
        return Task.CompletedTask;
    }

    internal static void CleanupOnUnload()
    {
        foreach (var (instance, encounter) in Runs)
        {
            var area = instance.World.Area;
            if (area.Driven && !area.Owned) area.Defer(_ => encounter.Retire(instance.World));
            else encounter.Retire(instance.World);
        }
    }

    internal static void Kill(KillContext kill)
    {
        if (kill.Monster.Rarity != MonsterRarity.Unique || kill.Player.Instance is not { } instance
            || !Runs.TryGetValue(instance, out var encounter)) return;
        encounter.Killed(kill);
    }

    enum Phase { Map, Intro, Emerging, Combat, Complete }

    sealed class Encounter
    {
        Phase phase;
        (int X, int Y)? anchor;
        byte level;
        SpawnedMonster human = null!, boss = null!;
        readonly List<SpawnedMonster> vipers = [];
        readonly List<(int X, int Y)> acidCells = [];
        readonly List<uint> extras = [];
        readonly Dictionary<uint, ArenaHazards.Exposure> exposure = [];
        uint pit, blocker, table;
        IReadOnlySet<(int X, int Y)> barrier = new HashSet<(int, int)>();
        bool filled, stepping;
        double next;
        DamagePacket acidDamage = DamagePacket.Empty;
        uint perMinute;

        internal void Killed(KillContext kill)
        {
            if (phase != Phase.Map || kill.Monster.Variety is not { } variety
                || !CompletionBosses(kill.Player.Layout.Id).Contains(variety.Row)) return;
            anchor = kill.Monster.SpawnAnchor;
            level = kill.Monster.Level;
        }

        public void Bind(Player player)
        {
            if (phase is not (Phase.Emerging or Phase.Combat)) return;
            player.DoorBarriers[blocker] = barrier;
            ArenaBarriers.Give(player, blocker, barrier);
            player.UpdateBarrier();
        }

        public void Leave(Player player)
        {
            if (exposure.Remove(player.Id) && boss is not null) player.Area.Buffs.Clear(player.Id, Acid, boss.ObjectId);
            if (blocker != 0 && player.DoorBarriers.TryGetValue(blocker, out var cells) && ReferenceEquals(cells, barrier))
            {
                ArenaBarriers.TakeBack(player, blocker);
                player.DoorBarriers.Remove(blocker);
                player.UpdateBarrier();
            }
        }

        void Drain(GameArea area)
        {
            filled = false;
            if (boss is not null)
                foreach (uint id in exposure.Keys) area.Buffs.Clear(id, Acid, boss.ObjectId);
            exposure.Clear();
        }

        public void Retire(InstanceWorld world)
        {
            if (phase == Phase.Complete) return;
            Drain(world.Area);
            if (blocker != 0) ArenaBarriers.Retire([blocker]);
            ArenaHazards.RetireObjects(world.Area, [.. new[] { blocker, pit, table }.Where(id => id != 0)]);
            CampaignBossHelpers.RetireMonsters(world.Area, world, extras);
            if (human is not null)
                CampaignBossHelpers.RetireMonsters(world.Area, world, [human.ObjectId]);
            if (boss is not null && boss.ScriptHeld)
                CampaignBossHelpers.RetireMonsters(world.Area, world, [boss.ObjectId]);
            human = null!;
            boss = null!;
            extras.Clear();
            vipers.Clear();
            acidCells.Clear();
            blocker = pit = table = 0;
        }

        public async Task Tick(Player player, double seconds)
        {
            if (stepping || phase == Phase.Complete || !IsMonsterRunner(player) || player.Paused || player.Closed || player.LeavingArea) return;
            stepping = true;
            try
            {
                if (phase == Phase.Map)
                {
                    // Wait for all map bosses (including twins), independent of which player or minion killed them.
                    if (anchor is not { } at || !CurrentMapBossesKilled(player, checkCurrentMonsters: true)) return;
                    try
                    {
                        if (!await Prepare(player, at)) return;
                        phase = Phase.Intro;
                    }
                    finally
                    {
                        if (phase == Phase.Map) Retire(player.Instance.World);
                    }
                }
                if (boss.Dead || boss.Life == 0)
                {
                    await Finish(player);
                    return;
                }
                double now = AreaTime(player);
                double clock = player.Area.Frame * (Program.FrameMs / 1000d);
                if (!player.AiEnabled || boss.Asleep) return;
                if (phase == Phase.Intro)
                {
                    if (CampaignBossHelpers.NearestLivingTarget(player, boss.SpawnAnchor, now, 85) is null) return;
                    phase = Phase.Emerging;
                    next = clock + Emerges.Seconds(boss.Variety!);
                    await Emerge(player, human);
                    await Emerge(player, boss);
                    await SendWorldRecord(player, blocker, InstanceEntities.TransitionableUpdate(blocker, 3, 2), null);
                    foreach (var peer in CampaignBossHelpers.ActivePlayers(player)) Bind(peer);
                    await SetMonsterStateAsync(player, human.ObjectId, human, "emerging", 1);
                    await SetMonsterStateAsync(player, boss.ObjectId, boss, "visible", 1);
                    await SetTable(player, false);
                    return;
                }
                if (phase == Phase.Emerging)
                {
                    if (clock < next) return;
                    await SetMonsterStateAsync(player, human.ObjectId, human, [("weapons", 0), ("visible", 0)]);
                    await SetMonsterStateAsync(player, boss.ObjectId, boss,
                        [("emerging", 1), ("ragdoll", 1), ("boss_life_bar", 1), ("global_first_aggro", 1), ("epk", 1)]);
                    boss.BossBarShown = true;
                    Release(boss, now);
                    phase = Phase.Combat;
                    next = clock + 6;
                    await Vipers(player, ranged: false, now);
                    return;
                }
                // The room supplies the hazard footprint. Cadence and damage scaling are provisional.
                if (clock >= next)
                {
                    if (filled) Drain(player.Area);
                    else filled = true;
                    next = clock + (filled ? 3 : 9);
                    await SetPit(player, filled);
                    await Vipers(player, filled, now);
                }
                if (filled) await AcidGround(player, now);
            }
            finally { stepping = false; }
        }

        static void Hold(SpawnedMonster monster)
        {
            monster.ScriptHeld = monster.EntranceGrace = true;
            monster.BusyUntil = double.PositiveInfinity;
            monster.RestoreAtEntry = true;
        }

        static void Release(SpawnedMonster monster, double now)
        {
            monster.ScriptHeld = monster.EntranceGrace = false;
            monster.BusyUntil = now;
            MonsterBrains.SetAggro(monster, true);
            MonsterBrains.Wake(monster, now);
        }

        static Task Emerge(Player player, SpawnedMonster m)
        {
            var (x, y) = m.Walk.Position(AreaTime(player));
            return SendWorldRecord(player, m.ObjectId, InstanceProtocol.ActionStartedNow(m.ObjectId, x, y, x, y,
                0x0101, m.NextSequence(), 0x0800, m.ObjectId), null);
        }

        async Task<bool> Prepare(Player player, (int X, int Y) at)
        {
            var room = Room.Value;
            var origin = room.Points.First(p => p.Name == "mapboss1");
            var door = room.Doodads.First(d => d.Type == Blocker);
            var pool = room.Doodads.First(d => d.Type == Pit);
            var altar = room.Points.First(p => p.Name == Table);
            // Anchor the room at its pool when present, otherwise overlay the cleared map boss room.
            var placed = player.Layout.Level?.RoomObjects.FirstOrDefault(o => o.Type == Pit);
            float turn = placed is null ? 0 : placed.Rotation - pool.Angle;
            double cos = Math.Cos(turn), sin = Math.Sin(turn);
            (int X, int Y) Place(float x, float y)
            {
                double dx = x - (placed is null ? origin.X : pool.X), dy = y - (placed is null ? origin.Y : pool.Y);
                return ((placed?.X ?? at.X) + (int)Math.Round(dx * cos - dy * sin),
                    (placed?.Y ?? at.Y) + (int)Math.Round(dx * sin + dy * cos));
            }
            var spawn = CampaignBossHelpers.WalkableNear(player, Place(origin.X, origin.Y));
            var gate = Place(door.X, door.Y);
            var basin = Place(pool.X, pool.Y);
            var stone = Place(altar.X, altar.Y);
            // The blocker rig has no walk hull. Use the same rotated rectangle as a model-less arena door.
            var (halfX, halfY) = LabyrinthTrials.DoorHull(door.Model);
            barrier = LabyrinthTrials.HullCells(gate.X, gate.Y, door.Angle + turn, halfX, halfY).ToHashSet();
            blocker = await Fixture(player, Blocker, new(gate.X, gate.Y, QuestObjectTypes.Find(Blocker)!.Components,
                door.Angle + turn, Model: door.Model) { Scale = door.Scale });
            pit = await Fixture(player, Pit, new(basin.X, basin.Y, QuestObjectTypes.Find(Pit)!.Components, pool.Angle + turn)
                { Scale = pool.Scale, StateMachine = new([0], 0) });
            table = await Fixture(player, Table, new(stone.X, stone.Y, QuestObjectTypes.Find(Table)!.Components)
                { StateMachine = new(new int[10], 0) });

            if (blocker == 0 || pit == 0 || table == 0) return false;
            if (await SpawnMonster(player, Monsters.Find(Hunter)!, level, MonsterRarity.Unique, spawn.X, spawn.Y,
                scripted: true, nonBlocking: true, alone: false, unrisen: false,
                shape: o => o with { StateMachine = o.StateMachine?.Set("encounter", 5).Set("intro", 1) },
                owned: (_, m) =>
                {
                    human = m;
                    Hold(m);
                    m.NoRewards = m.ExcludedFromRemaining = true;
                }) == 0) return false;
            if (await SpawnMonster(player, Monsters.Find(Apparition)!, level, MonsterRarity.Unique, spawn.X, spawn.Y,
                alone: false, unrisen: false, shape: o => o with { StateMachine = o.StateMachine?.Set("visible", 0) },
                owned: (_, m) => { boss = m; Hold(m); }) == 0) return false;
            var damage = Monsters.BaseDamage(boss.Variety!, level) ?? (1, 1);
            double dps = (damage.Min + damage.Max) / 2d;
            perMinute = (uint)Math.Round(60 * dps);
            acidDamage = DamagePacket.Empty.Add(DamageType.Chaos, new(dps, dps));

            foreach (var spot in room.Points)
            {
                if (spot.Name is not (Melee or Ranged or Daemon)) continue;
                var point = Place(spot.X, spot.Y);
                bool daemon = spot.Name == Daemon;
                if (daemon) acidCells.Add(point);
                else point = CampaignBossHelpers.WalkableNear(player, point);
                if (!player.Layout.WalkableFor(point.X, point.Y, 0)) continue;
                await SpawnMonster(player, Monsters.Find(spot.Name)!, level, MonsterRarity.Normal, point.X, point.Y,
                    alone: false, unrisen: false, rotation: spot.Angle + turn, log: false, nonBlocking: true,
                    scripted: daemon, bulk: true, owned: (id, m) =>
                    {
                        Hold(m);
                        m.SummonerId = boss.ObjectId;
                        m.NoRewards = m.ExcludedFromRemaining = true;
                        extras.Add(id);
                        if (!daemon) vipers.Add(m);
                    });
            }
            return !player.Closed && !player.LeavingArea;
        }

        static async Task<uint> Fixture(Player player, string path, QuestObject obj)
        {
            uint id = player.TakeObjectId();
            return await SendWorldCreate(player, id, () => InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(path),
                obj.Blob()), wake: true) ? id : 0;
        }

        Task SetPit(Player player, bool active) => SendWorldRecord(player, pit,
            InstanceEntities.StateMachineUpdate(pit, 3, new([active ? 1 : 0], 0)), null);

        Task SetTable(Player player, bool visible) => SendWorldRecord(player, table, InstanceEntities.StateMachineUpdate(table,
            4, new([1, 1, 1, 1, visible ? 1 : 0, 5, 0, 0, 1, 0], 0)), null);

        async Task Vipers(Player player, bool ranged, double now)
        {
            foreach (var snake in vipers)
            {
                if (snake.Dead || snake.Life == 0) continue;
                bool active = (snake.Variety!.Id == Ranged) == ranged;
                if (active == !snake.ScriptHeld) continue;
                if (active)
                {
                    await Emerge(player, snake);
                    Release(snake, now + Emerges.Seconds(snake.Variety));
                }
                else
                {
                    snake.ActionGeneration++;
                    CancelMonsterAction(player.Area, snake);
                    Hold(snake);
                }
                await SetMonsterStateAsync(player, snake.ObjectId, snake, "idling", active ? 1 : 0);
            }
        }

        bool InPit((int X, int Y) at) => acidCells.Any(cell => ArenaHazards.Distance(cell, at) <= 9);

        async Task AcidGround(Player player, double now)
        {
            foreach (var peer in CampaignBossHelpers.ActivePlayers(player))
            {
                if (!exposure.TryGetValue(peer.Id, out var contact)) exposure[peer.Id] = contact = new();
                if (peer.PlayerLife > 0 && !InGracePeriod(peer) && InPit(peer.Walk.Position(now)))
                    peer.Area.Buffs.Set(peer.Id, new(Acid, boss.ObjectId, Values: [perMinute]));
                else peer.Area.Buffs.Clear(peer.Id, Acid, boss.ObjectId);
                await ArenaHazards.Ground(peer, contact, now, (at, _) => InPit(at) ? acidDamage : DamagePacket.Empty,
                    () => filled && !boss.Dead);
            }
        }

        async Task Finish(Player player)
        {
            phase = Phase.Complete;
            player.Instance.SetState(Defeated);
            Drain(player.Area);
            ArenaBarriers.Retire([blocker]);
            foreach (var peer in CampaignBossHelpers.ActivePlayers(player))
                await Send(peer, Packet(true), "0x02c9 AtlasCitadelRules complete");
            await SetMonsterStateAsync(player, boss.ObjectId, boss, [("boss_life_bar", 0), ("epk", 0), ("ragdoll", 0)]);
            await SetPit(player, false);
            await SetTable(player, true);
            await SendWorldRecord(player, blocker, InstanceEntities.TransitionableUpdate(blocker, 3, 1), null);
            await SendWorldRemoval(player, blocker);
            await SetMonsterStateAsync(player, human.ObjectId, human, "visible", 1);
            human.Life = 0;
            if (player.Instance.World.MonsterOrigins.TryGetValue(human.ObjectId, out var origin))
                player.Instance.World.MonsterOrigins[human.ObjectId] = origin with { Object = origin.Object with { Life = 0 } };
            await SendWorldRecord(player, human.ObjectId, InstanceProtocol.LifeUpdate(human.ObjectId, 0), null);
            await CampaignBossHelpers.RetireMonsters(player, extras);
            extras.Clear();
            vipers.Clear();
            acidCells.Clear();
            blocker = 0;
            Runs.Remove(player.Instance);
        }
    }
}
