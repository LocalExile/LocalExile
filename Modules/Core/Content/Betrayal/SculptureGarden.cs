using System.Text.Json;
using GameServer.Core;
using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Data.Ggpk;
using GameServer.Data.Terrain;
using GameServer.Data.Terrain.Generation;

namespace GameServer.Modules.Betrayal;

public sealed partial class BetrayalEncounter
{
    const string GardenKey = "Betrayal.Catarina.garden";
    const string Pillar = "Metadata/Monsters/LeagueBetrayal/BetrayalCatarinaPillarDaemon_";
    const string StaffObject = "Metadata/Monsters/LeagueBetrayal/CatarinaArenaObjects/StaffObject";
    // SpawnObject 14/15 -> MiscObjects 250/251. The ground also has Buffs before Animated.
    static readonly (string Type, byte Transition)[] StaffPieces = [(StaffObject, 3), (StaffObject + "GroundEffect", 4)];
    const string StaffSpark = "BetrayalCatarinaStaffSpark";
    const string PillarWave = "BetrayalCatarinaPillarWave";

    internal sealed record Corner(int X, int Y, uint Rune, uint Totem);
    readonly record struct Cemetery(int MinX, int MinY, int MaxX, int MaxY)
    {
        public bool Contains(int x, int y) => x >= MinX && x <= MaxX && y >= MinY && y <= MaxY;
    }

    // Each GraveyardRunes is in exactly one named cemetery. Its number is local to
    // boss_arena.arm, while the order of the channels is relative to the placed pillar.
    static Cemetery[] Cemeteries(PlacedRoom? room)
    {
        if (room == null || GamePack.Default.TryRead(room.Room.Path) is not { } data) return [];
        List<Cemetery> result = [];
        foreach (var line in TerrainText.Lines(TerrainText.Decode(data)))
        {
            if (!line.Contains("graveyard", StringComparison.Ordinal)) continue;
            var t = TerrainText.Tokenize(line);
            if (t.Count < 5 || t[0].Text is not ("graveyard1" or "graveyard2" or "graveyard3" or "graveyard4")) continue;
            var a = AreaObjects.Place(room, t[1].Int, t[2].Int, 0);
            var b = AreaObjects.Place(room, t[3].Int, t[4].Int, 0);
            result.Add(new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y)));
        }
        return [.. result];
    }

    internal sealed class GardenFight
    {
        public List<Corner> Corners { get; set; } = [];
        public int Active { get; set; } = -1;
        public double Charge { get; set; }
        public double NextAttack { get; set; }
        public double RemoveWaveAt { get; set; }
        public int Strike { get; set; }
        public int X { get; set; }
        public int Y { get; set; }
        public List<uint> Ground { get; set; } = [];
        public int OriginX { get; set; }
        public int OriginY { get; set; }
        int? markRadius;
        Cemetery[]? cemeteries;
        public int MarkRadius(Player p) => markRadius ??= CatarinaScript(SkillsFor(p), "BetrayalCatarinaBlackflameIgnite").Int("__col5");

        public bool InCemetery(Player p, Corner rune, (int X, int Y) at)
        {
            cemeteries ??= Cemeteries(p.Layout.Level?.RoomObjects.FirstOrDefault(o => o.Type == Pillar)?.SourceRoom);
            foreach (var area in cemeteries)
                if (area.Contains(rune.X, rune.Y)) return area.Contains(at.X, at.Y);
            // Custom layouts without named regions still need a playable rune.
            return Distance(at, (rune.X, rune.Y)) <= 18;
        }

        // Re-bind once on module reload. An empty arena never scans the instance per frame.
        List<uint>? skeletons;
        public List<uint> Skeletons(Player p) => skeletons ??= [.. p.Area.Monsters
            .Where(pair => pair.Value is { Dead: false, Scripted: true, Variety.Id: Volatile }).Select(pair => pair.Key)];

        public void Save(Player p) => p.Instance.ContentState[GardenKey] = JsonSerializer.Serialize(this);
    }

    // GraveyardTotem has the lamp's three Life pools and DelveLight, plus two states before Buffs.
    static readonly StateMachineData Totem = new([1, 0], 0, ["teal_mode", "fire_engaged"]);
    static readonly StateMachineData Runes = new([0, 0], 0, ["bbq_active", "fight_end"]);
    static byte[] TotemBody(PlacedTileObject totem)
    {
        var w = new BlobWriter().U8(0).U8(0)
            .Positioned(totem.X, totem.Y, totem.Rotation, scale: totem.Scale,
                fixedHeight: float.IsFinite(totem.Z) ? BlobWriter.FixedHeight(totem.Z) : null)
            .U8(0).U8(1).Stats([]).U32(0).U32(0).U8(0);
        Totem.Write(w);
        w.U16(0);
        for (int i = 0; i < 3; i++) w.U32(i == 0 ? 1u : 0u).U32(0).U16(0).U32(0).U32(0);
        return w.U8(0).F32(25).U32(0).U8(0).U8(0).U8(0).ToArray();
    }

    static bool Channeling(Player p) => p.Instance.ContentState.TryGetValue(GardenKey, out var data)
        && JsonSerializer.Deserialize<GardenFight>(data) is { Active: >= 0 };

    static async Task<GardenFight> GardenOf(Player p, Live live)
    {
        if (live.GardenState != null) return live.GardenState;
        if (p.Instance.ContentState.TryGetValue(GardenKey, out var data)
            && JsonSerializer.Deserialize<GardenFight>(data) is { } loaded)
            return live.GardenState = loaded;
        var fight = new GardenFight { NextAttack = AreaTime(p) + 3 };
        var objects = p.Layout.Level!.RoomObjects;
        var pillar = objects.FirstOrDefault(o => o.Type == Pillar);
        fight.OriginX = pillar?.X ?? live.Run.Plan.MemberCell.X;
        fight.OriginY = pillar?.Y ?? live.Run.Plan.MemberCell.Y;
        foreach (var rune in objects.Where(o => o.Type == "Metadata/Monsters/LeagueBetrayal/CatarinaArenaObjects/GraveyardRunes").OrderBy(o => Math.Atan2(o.Y - fight.OriginY, o.X - fight.OriginX)).Take(4))
        {
            var totem = objects.Where(o => o.Type == "Metadata/Monsters/LeagueBetrayal/CatarinaArenaObjects/GraveyardTotem").MinBy(o => double.Hypot(o.X - rune.X, o.Y - rune.Y));
            if (totem == null) continue;
            uint t = p.Instance.World.TakeObjectId(), r = p.Instance.World.TakeObjectId();
            var obj = new QuestObject(rune.X, rune.Y,
                ["Positioned", "Preload", "Buffs", "BaseEvents", "Animated", "Transitionable", "StateMachine", "Functions"],
                rune.Rotation) { StateMachine = Runes, Scale = rune.Scale };
            await SendWorldCreate(p, t, () => BetrayalWire.Create(t, totem.Type, TotemBody(totem)),
                $"0x02bb Graveyard totem at ({totem.X}, {totem.Y})", wake: true, awaitBirth: false);
            await SendWorldCreate(p, r, () => BetrayalWire.Create(r, rune.Type, obj.Blob()),
                $"0x02bb Graveyard rune at ({rune.X}, {rune.Y})", wake: true, awaitBirth: false);
            fight.Corners.Add(new(rune.X, rune.Y, r, t));
        }
        fight.Save(p);
        return live.GardenState = fight;
    }

    const string GraveyardGround = "Metadata/Monsters/LeagueBetrayal/CatarinaArenaObjects/GraveyardGroundSpawner";
    const string GraveyardTomb = "Metadata/Monsters/LeagueBetrayal/CatarinaArenaObjects/GraveyardTombSpawner";

    // boss_arena.arm has three groups of ground spawners around each rune and three
    // tombs. Assigning each one to its nearest rune and starting it at channel time
    // is encounter tuning. TableMonsterSpawners 198-201 own delay, count and variety.
    void RaiseGraves(Player player, Live live, GardenFight garden, int wave)
    {
        var points = new List<Wave>(live.Waves);
        var rng = AreaRng(player);
        double now = AreaTime(player);
        foreach (var point in player.Layout.Level!.RoomObjects)
        {
            if (point.Type is not (GraveyardGround or GraveyardGround + "2" or GraveyardGround + "Epic" or GraveyardTomb)) continue;
            if (garden.Corners.MinBy(c => double.Hypot(c.X - point.X, c.Y - point.Y)) != garden.Corners[wave]) continue;
            AddPoint(points, point.Type, live.Run.Level, (point.X, point.Y), now, rng);
        }
        live.Waves = [.. points];
        Persist(player, live);
    }

    // Pillar daemon 7358 uses GrantedEffects 9649, ExecuteGEAL id 16:
    // triggerer.AddBuff(catarina_blackflame_ignite, infinity, 1000). The buff's stat
    // is damage per minute. The separate ritual aura requires this mark at the rune.
    const ushort Blackflame = 1257, Ritual = 1260;
    static readonly object FlameHolder = new(), RitualHolder = new();
    static readonly Dictionary<uint, int> FlameStats = new() { [Stat.BaseFireDamageTakenPerMinute] = 1000 };
    static readonly Dictionary<uint, int> RitualStats = [];

    // Clear the two personal effects for this instance, including peers leaving during teardown.
    // The rune and totem state changes are broadcast once by the encounter.
    static Task ClearGardenRitual(InstanceState instance) => Task.WhenAll(instance.PlayersSnapshot
        .Where(player => ReferenceEquals(player.Instance, instance)).Select(ClearRitual));

    static Task ClearRitual(Player player)
    {
        if (!HasPlayerDebuff(player, Blackflame) && !HasPlayerDebuff(player, Ritual)) return Task.CompletedTask;
        return Task.WhenAll(ReleasePlayerDebuff(player, RitualHolder), ReleasePlayerDebuff(player, FlameHolder));
    }

    static async Task<bool> UpdateRitual(Player p, BetrayalRun run, GardenFight garden, Corner corner)
    {
        double now = AreaTime(p);
        bool charging = false;
        foreach (var player in Clients(p))
        {
            if (player.PlayerLife == 0 || InGracePeriod(player))
            {
                await ClearRitual(player);
                continue;
            }
            var at = player.Walk.Position(now);
            // GEAL gives the pillar's radius. Targeting every eligible entrant is local tuning.
            if (!HasPlayerDebuff(player, Blackflame) && Distance(at, (garden.OriginX, garden.OriginY)) <= garden.MarkRadius(p))
                await HoldPlayerDebuff(player, FlameHolder, Blackflame, run.Member, FlameStats);
            if (HasPlayerDebuff(player, Blackflame) && garden.InCemetery(p, corner, at))
            {
                if (!HasPlayerDebuff(player, Ritual))
                    await HoldPlayerDebuff(player, RitualHolder, Ritual, corner.Rune, RitualStats);
                charging |= HasPlayerDebuff(player, Ritual);
            }
            else if (HasPlayerDebuff(player, Ritual))
                await ReleasePlayerDebuff(player, RitualHolder);
        }
        return charging;
    }

    // BetrayalCatarinaFinal.act: root idle, stance2 flying, stance3 channel_totem,
    // stance4 idle_interrogate_01. The wire and the joiner's actor use zero-based indices.
    const byte GroundStance = 0, ChannelStance = 2, KneelStance = 3;
    static async Task Channel(Player p, BetrayalRun run, SpawnedMonster body, GardenFight garden, int wave)
    {
        var corner = garden.Corners[wave];
        garden.Active = wave;
        garden.Charge = 0;
        garden.Save(p);
        body.ScriptHeld = true;
        body.ActionGeneration++;
        body.Walk.StopAt(AreaTime(p));
        await SetMonsterStateAsync(p, run.Member, body, "totem_channel", 1);
        await ActorStance(p, run.Member, ChannelStance, "Catarina");
        await SendWorldRecord(p, corner.Rune, InstanceEntities.TransitionableUpdate(corner.Rune, 5, 2),
            $"0x02bc charge rune {wave + 1} at ({corner.X}, {corner.Y})");
        await SendWorldRecord(p, corner.Rune, InstanceEntities.StateMachineUpdate(corner.Rune, 6, Runes.Set("bbq_active", 1)),
            "0x02bc rune active");
        await UpdateRitual(p, run, garden, corner);
    }

    static async Task AdvanceChannel(Player p, BetrayalRun run, SpawnedMonster body, LifePhaseGate phases, GardenFight garden, double seconds)
    {
        var corner = garden.Corners[garden.Active];
        // The area runner owns the timer. A second player on the rune cannot double its charge rate.
        if (!await UpdateRitual(p, run, garden, corner)) return;
        garden.Charge += seconds;
        if (garden.Charge < 1.5)
        {
            garden.Save(p);
            return;
        }
        await ClearGardenRitual(p.Instance);
        await SendWorldRecord(p, corner.Totem, InstanceEntities.StateMachineUpdate(corner.Totem, 5, Totem.Set("fire_engaged", 1)),
            $"0x02bc Graveyard totem {garden.Active + 1} destroyed");
        await SetMonsterStateAsync(p, run.Member, body, "totem_channel", 0);
        await ActorStance(p, run.Member, GroundStance, "Catarina");
        using (ProjectileMutation(p))
        {
            body.ScriptHeld = false;
            phases.Finish();
        }
        p.Instance.ContentState[WaveKey] = phases.Completed.ToString();
        garden.Active = -1;
        garden.Save(p);
    }

    // GrantedEffects.SkillID names GeometryAttack.Id, which can differ from the row index.
    // As for SawBlades and GAMeteorOnFlaskUse, __col3 is delay in ms and __col6 is reach.
    static ClientRow Geometry(SkillCatalog catalog, int effect) =>
        ClientTables.Table("GeometryAttack").By("Id")[catalog.BehaviourVariation(effect)].Single();

    // Shape 3 (also used by LegionViperQuadCoreRectangle). Treat __col7 as full width.
    static bool InWave((int X, int Y) origin, (int X, int Y) aim, (int X, int Y) pos, int length, int width)
    {
        double dx = aim.X - origin.X, dy = aim.Y - origin.Y;
        double distance = double.Hypot(dx, dy);
        double x = pos.X - origin.X, y = pos.Y - origin.Y;
        double along = dx * x + dy * y;
        return distance > 0 && along >= 0 && along <= length * distance && 2 * Math.Abs(dx * y - dy * x) <= width * distance;
    }

    // Creating state 2 starts in the loop. Step from 1 so both the staff's start
    // (1s) and the ground's fadein (3s) play. Pairing them for one strike is inferred.
    static async Task<bool> ShowStaff(Player p, GardenFight garden)
    {
        foreach (var (type, transition) in StaffPieces)
        {
            if (QuestObjectTypes.Find(type) is not { States: 3 } info || !QuestObject.CanSerialize(info.Components)
                || QuestObject.TransitionableIndex(info.Components) != transition) return false;
            uint id = p.Instance.World.TakeObjectId();
            var obj = new QuestObject(garden.X, garden.Y, info.Components);
            if (!await SendWorldCreate(p, id, () => BetrayalWire.Create(id, type, obj.Blob()),
                $"0x02bb Catarina staff {type} at ({garden.X}, {garden.Y})", wake: true, awaitBirth: false,
                afterCreation: () => [InstanceEntities.TransitionableUpdate(id, transition, 2)])) return false;
            garden.Ground.Add(id);
        }
        return true;
    }

    // Alternate a strike under a living player with a wave from the pillar.
    // Wave direction, cadence and charge time are encounter tuning.
    static async Task AdvanceStaff(Player p, BetrayalRun run, SpawnedMonster body, GardenFight garden)
    {
        double now = AreaTime(p);
        bool pulse = garden.Strike % 2 != 0;
        bool staffPending = !pulse && garden.Ground.Count == StaffPieces.Length;
        // A delayed frame can cross both the daemon cue and the end of the clip.
        // Resolve the pending strike once before retiring its two objects.
        if (garden.RemoveWaveAt > 0 && now >= garden.RemoveWaveAt && (!staffPending || body.Dead))
        {
            await EndWarning(p, garden);
            garden.Save(p);
        }
        if (now < garden.NextAttack || body.Dead) return;
        var catalog = SkillsFor(p);
        int effect = catalog.EffectRow(pulse ? PillarWave : StaffSpark);
        if (effect < 0) return;
        var clients = Clients(p);
        var origin = (X: garden.OriginX, Y: garden.OriginY);
        if (garden.Ground.Count == 0)
        {
            garden.NextAttack = now + .5;
            var targets = clients.Where(c => c.PlayerLife > 0 && !InGracePeriod(c) && Distance(c.Walk.Position(now), origin) < 150).ToList();
            if (targets.Count == 0) return;
            (garden.X, garden.Y) = targets[garden.Strike % targets.Count].Walk.Position(now);
            if (pulse)
            {
                uint id = p.Instance.World.TakeObjectId();
                if ((garden.X, garden.Y) == origin) garden.Y--;
                var geometry = Geometry(catalog, effect);
                var art = ClientTables.Table("MiscAnimated")[geometry.Ints("Animation").Single()];
                var wave = new EffectObject(origin.X, origin.Y, art.Text("AOFile")!)
                {
                    Rotation = MathF.Atan2(garden.X - garden.OriginX, garden.OriginY - garden.Y),
                    Flags0 = EffectObject.FixedRotation,
                };
                if (!await SendWorldCreate(p, id, () => BetrayalWire.Create(id, EffectObject.TypePath, wave.Blob()),
                    $"0x02bb Catarina pillar wave from {origin} towards ({garden.X}, {garden.Y})", wake: true, awaitBirth: false)) return;
                garden.Ground.Add(id);
                garden.NextAttack = now + geometry.Int("__col3") / 1000d;
            }
            else
            {
                if (!await ShowStaff(p, garden))
                {
                    await EndWarning(p, garden);
                    return;
                }
                garden.NextAttack = now + 3;
            }
            await SetMonsterStateAsync(p, run.Member, body, "staff_empower", 0);
            await SetMonsterStateAsync(p, run.Member, body, "staff_pre_empower", 1);
        }
        else if (staffPending && garden.RemoveWaveAt == 0)
        {
            // Both end clips last 4s. BossCatarinaNew/ao/staff_summoned.ao has
            // "daemon" at 2.568s and flash_release at 2.620s. Use that event for
            // the StaffDaemon's Spark. The server's choice of loop duration is unknown.
            for (int i = 0; i < StaffPieces.Length; i++)
            {
                uint id = garden.Ground[i];
                await SendWorldRecord(p, id, InstanceEntities.TransitionableUpdate(id, StaffPieces[i].Transition, 3),
                    $"0x02bc Catarina staff release 0x{id:x}");
            }
            garden.NextAttack = now + 2.568;
            garden.RemoveWaveAt = now + 4;
        }
        else
        {
            var target = (garden.X, garden.Y);
            await SetMonsterStateAsync(p, run.Member, body, "staff_pre_empower", 0);
            await SetMonsterStateAsync(p, run.Member, body, "staff_empower", 1);
            var hit = BossKits.AttackFor(p, body.Variety!, body.Level, effect, 0) with { Effect = effect };
            if (!pulse)
            {
                LaunchStaffSpark(catalog, clients, run.Member, body, hit, effect, target);
                // A pre-reload, ground-only strike has no end animation pending.
                if (garden.RemoveWaveAt <= now) await EndWarning(p, garden);
            }
            else
            {
                var geometry = Geometry(catalog, effect);
                int length = geometry.Int("__col6"), width = geometry.Int("__col7");
                var art = ClientTables.Table("MiscAnimated")[geometry.Ints("Animation").Single()];
                garden.RemoveWaveAt = garden.NextAttack + (art.Int("__col4") - geometry.Int("__col3")) / 1000d;
                double factor = DamageToMinions(catalog, effect, body.Level);
                var instance = p.Instance;
                foreach (var c in clients)
                    await ArenaHazards.Hit(c, run.Member, body, hit, pos => InWave(origin, target, pos, length, width),
                        () => !body.Dead && ReferenceEquals(c.Instance, instance), factor);
            }
            garden.Strike++;
            garden.NextAttack = now + 3;
        }
        garden.Save(p);
    }

    static double DamageToMinions(SkillCatalog catalog, int effect, byte level)
    {
        var stats = catalog.EffectStats(effect, catalog.MaxLevelAt(effect, level));
        int penalty = stats.FirstOrDefault(s => s.Item1 == Stat.MonsterPenaltyAgainstMinionsDamagePlusPctFinalVsPlayerMinions).Item2;
        return Math.Max(0, 1 + penalty / 100d);
    }

    // The staff's Spark is independent of Catarina's current attack. The hostile runtime
    // tracks one player's contacts. Give every session the same seeded nova and publish
    // the flights only once to the shared area.
    static void LaunchStaffSpark(SkillCatalog catalog, List<Player> clients, uint id, SpawnedMonster body,
        MonsterAttack attack, int effect, (int X, int Y) origin)
    {
        if (catalog.SkillArtProjectile(effect) is not { } art) return;
        var stats = catalog.EffectStats(effect, catalog.MaxLevelAt(effect, body.Level));
        int Get(uint key) => stats.FirstOrDefault(s => s.Item1 == key).Item2;
        var shot = new SkillCatalog.MonsterProjectileInfo(art.Id, art.Speed, false, art.CollisionRadius)
        {
            Count = Math.Max(1, Get(Stat.BaseNumberOfProjectiles)) + Get(Stat.NumberOfAdditionalProjectiles),
            SpreadRadians = Math.Tau,
        };
        double life = Get(Stat.BaseSkillEffectDuration) / 1000d;
        int variation = Get(Stat.SparkRandomDurationPct);
        ushort sequence = body.NextSequence();
        var hit = attack with { Projectile = shot };
        var sessions = clients.Where(c => Current(c) && c.PlayerLife > 0 && !InGracePeriod(c)).Select(ProjectilesFor).ToArray();
        if (sessions.Length == 0) return;
        foreach (var session in sessions) session.Advance();
        long release = sessions.Max(s => s.Runtime.Now);
        int shown = 0;
        var party = new PartyShot();
        foreach (var session in sessions)
        {
            int epoch = session.Player.IncomingHitEpoch;
            session.Schedule(release, () => !body.Dead && body.Hostile && Current(session.Player)
                && session.Player.IncomingHitEpoch == epoch && session.Player.PlayerLife > 0, () =>
            {
                var use = MonsterProjectileUse(session, id, body, party.For(hit, session.Player), shot,
                    body.ActionGeneration,
                    orderedAim: (origin.X + 20, origin.Y), sequence: sequence, releasedFrom: origin,
                    hideVisual: Interlocked.Exchange(ref shown, 1) != 0);
                double speed = use.Profile.Speed;
                return use with
                {
                    Profile = use.Profile with
                    {
                        Legs = i => new SparkLegs(sequence, i, id, life, variation, speed),
                        LegLeash = 150,
                        HitRule = new(ProjectileHitScope.Emission, ProjectileRepeat.Window, ProjectileRuntime.Time(.66)),
                    },
                };
            });
        }
    }

    static async Task EndWarning(Player p, GardenFight garden)
    {
        foreach (uint id in garden.Ground) await SendWorldRemoval(p, id, "0x02bd Catarina staff strike");
        garden.Ground.Clear();
        garden.RemoveWaveAt = 0;
    }

    static async Task EndGarden(Player p, BetrayalRun run, SpawnedMonster body, GardenFight garden)
    {
        await ClearGardenRitual(p.Instance);
        garden.Active = -1;
        await EndWarning(p, garden);
        foreach (var c in garden.Corners)
            await SendWorldRecord(p, c.Rune, InstanceEntities.StateMachineUpdate(c.Rune, 6, Runes.Set("fight_end", 1)),
                "0x02bc extinguish rune");
        await SetMonsterStateAsync(p, run.Member, body, "staff_pre_empower", 0);
        await SetMonsterStateAsync(p, run.Member, body, "staff_empower", 0);
        garden.Save(p);
    }
}
