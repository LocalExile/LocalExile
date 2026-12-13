using System.Runtime.CompilerServices;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

namespace GameServer.Modules.Incursion;

/// <summary>The Omnitect stops at half life. Intercept the Energised Phantasms before they reach it.
/// The boss, gate, adds and area clock belong to the instance, including when the monster runner changes.</summary>
static class Omnitect
{
    public const string Boss = "Metadata/Monsters/LeagueIncursion/VaalSaucerBoss";
    const string Phantasm = "Metadata/Monsters/SummonedPhantasm/SummonedPhantasmIncursionExplodeBoss";
    const string Marker = "Metadata/Monsters/LeagueIncursion/VaalSaucerMovementMarker";
    const string Architect = "Metadata/Monsters/VaalArchitect/TempleVaalArchitect";
    const string Arena = "Metadata/Terrain/EndGame/MapAtziri/Objects/ArenaCenter";
    const string Atziri = "Metadata/Monsters/Atziri/AtziriIncursion";

    public static bool IsArchitect(string type) =>
        type.StartsWith(Architect, StringComparison.Ordinal) && type.Length > Architect.Length && char.IsAsciiDigit(type[Architect.Length]);

    sealed class Fight(uint id)
    {
        public readonly uint BossId = id;
        public readonly List<uint> Adds = [];
        public readonly OmnitectTurrets Turrets = new();
        public double Deadline;
        public int Joined;
        public bool Running;
        public bool Finished;
    }
    static readonly ConditionalWeakTable<GameArea, Fight> Fights = new();

    static Fight Find(GameArea area)
    {
        foreach (var (id, monster) in area.Monsters.Concat(area.DormantMonsters))
        {
            if (monster.Variety?.Id != Boss || monster.Dead) continue;
            monster.LifePhases ??= new([50]);
            var fight = new Fight(id);
            // A hot reload keeps the gate on the boss. Resume with surviving adds, never spawn a second wave.
            if (monster.LifePhases.Active)
                foreach (var add in area.Monsters)
                    if (add.Value.Variety?.Id == Phantasm && !add.Value.Dead) fight.Adds.Add(add.Key);
            return fight;
        }
        return new(0) { Finished = true };
    }

    public static async Task Entered(Player player)
    {
        if (!TempleRun.IsTemple(player) || player.Layout.Level is not { } level || MapRunOf(player) is not { } run) return;
        Fights.GetValue(player.Area, Find);
        foreach (var spot in level.RoomObjects)
        {
            if (spot.Type == Arena && QuestObjectTypes.Find(Arena) is { } marker && QuestObject.CanSerialize(marker.Components))
            {
                const string center = "Incursion.queen.center";
                if (!player.Instance.ContentState.TryAdd(center, "1")) continue;
                uint markerId = player.TakeObjectId();
                var obj = new QuestObject(spot.X, spot.Y, marker.Components, spot.Rotation, float.IsNaN(spot.Z) ? null : spot.Z);
                if (!await SendWorldCreate(player, markerId, () => InstanceEntities.CreateObject(markerId,
                    InstanceEntities.ObjectTypeHash(Arena), obj.Blob()), "Queen's arena center", wake: true, awaitBirth: false))
                    player.Instance.ContentState.TryRemove(center, out _);
                continue;
            }
            if (spot.Type != Atziri && !IsArchitect(spot.Type)) continue;
            string key = $"Incursion.resident.{spot.X}.{spot.Y}";
            if (Monsters.Find(spot.Type) is not { Supported: true } variety || !player.Instance.ContentState.TryAdd(key, "1")) continue;
            if (player.Area.Monsters.Values.Concat(player.Area.DormantMonsters.Values).Any(m => m.Variety?.Id == spot.Type
                && m.Walk.Position(AreaTime(player)) == (spot.X, spot.Y))) continue;
            uint id = await SpawnMonster(player, variety, (byte)run.Area.Level, MonsterRarity.Unique,
                spot.X, spot.Y, alone: false, rotation: spot.Rotation, placement: MonsterPlacement.Established);
            if (id == 0) player.Instance.ContentState.TryRemove(key, out _);
        }
        // Sadist's Den has one possession and no roaming modifier in Ruthless.
        // Its normal description says several spirits [ESTIMATE: two].
        int grips = run.Mods.Get(Stat.MapIncursionTormentedSpiritRandomPossess2) > 0 ? 2 :
            run.Mods.Get(Stat.MapIncursionTormentedSpiritRandomPossess) > 0 ? 1 : 0;
        if (grips > 0 || run.Mods.Get(Stat.MapSpawnExtraTormentSpirits) > 0)
            await MapTorment.EnterRoom(player, grips, static type => type == Boss || IsArchitect(type));
    }

    public static Task Tick(Player player, double seconds)
    {
        if (!TempleRun.IsTemple(player) || player.Paused || player.Closed || player.LeavingArea || !IsMonsterRunner(player))
            return Task.CompletedTask;
        var fight = Fights.GetValue(player.Area, Find);
        if (!player.Area.Monsters.TryGetValue(fight.BossId, out var boss))
            return player.Area.DormantMonsters.ContainsKey(fight.BossId) ? Task.CompletedTask : fight.Turrets.Stop(player);
        var turrets = fight.Turrets.Tick(player, fight.BossId, boss);
        if (!turrets.IsCompletedSuccessfully) return AfterTurrets(player, fight, boss, turrets);
        return Phase(player, fight, boss);
    }

    static async Task AfterTurrets(Player player, Fight fight, SpawnedMonster boss, Task turrets)
    {
        await turrets;
        if (IsMonsterRunner(player) && MonsterPresent(player, fight.BossId, boss)) await Phase(player, fight, boss);
    }

    static Task Phase(Player player, Fight fight, SpawnedMonster boss)
    {
        if (fight.Finished || fight.Running || boss.LifePhases is not { } gate || gate.Completed != 0) return Task.CompletedTask;
        if (!gate.Active && !gate.Begin(boss.Life, boss.MaxLife)) return Task.CompletedTask;
        return Advance(player, fight, boss, gate);
    }

    static async Task Advance(Player player, Fight fight, SpawnedMonster boss, LifePhaseGate gate)
    {
        fight.Running = true;
        try
        {
            double now = AreaTime(player);
            if (fight.Deadline == 0)
            {
                // [ESTIMATE] One wave from the eight native ring markers. A blocked add times out without
                // contributing shield. The normal recharge restriction applies again after the phase.
                fight.Deadline = now + 12;
                bool resume = boss.ScriptHeld;
                boss.ScriptHeld = true;
                boss.BusyUntil = double.PositiveInfinity;
                boss.ActionGeneration++;
                boss.Walk.Cancel(now);
                if (!resume) await SpawnWave(player, fight, boss);
            }
            var target = boss.Walk.Position(now);
            int reach = (boss.Variety?.ObjectSize ?? 1) + 3;
            for (int i = fight.Adds.Count - 1; i >= 0; i--)
            {
                uint id = fight.Adds[i];
                if (!player.Area.Monsters.TryGetValue(id, out var add) || add.Dead || add.Life == 0)
                {
                    fight.Adds.RemoveAt(i);
                    continue;
                }
                var at = add.Walk.Position(now);
                bool arrived = double.Hypot(at.X - target.X, at.Y - target.Y) <= reach;
                if (!arrived && now < fight.Deadline && !boss.Dead) continue;
                fight.Adds.RemoveAt(i);
                if (!IncursionEncounter.DetachRoomMonster(player, id)) continue;
                if (arrived && !boss.Dead)
                {
                    // [ESTIMATE] One eighth of maximum ES per arrival. Alternate rounding to avoid losing 4%.
                    RestoreMonsterEnergyShieldLocked(player.Area, fight.BossId, boss, ++fight.Joined % 2 == 0 ? 13 : 12);
                }
                await SendWorldRemoval(player, id, arrived ? "Energised Phantasm reaches the Omnitect" : "Energised Phantasm expires");
            }
            if (fight.Adds.Count != 0) return;
            boss.ScriptHeld = false;
            boss.BusyUntil = now;
            gate.Finish();
            fight.Finished = true;
            Console.WriteLine($"[gateway] Omnitect 0x{fight.BossId:x}: {fight.Joined} Energised Phantasms restored shield, combat resumes");
        }
        finally { fight.Running = false; }
    }

    static async Task SpawnWave(Player player, Fight fight, SpawnedMonster boss)
    {
        if (Monsters.Find(Phantasm) is not { Supported: true } variety || player.Layout.Level is not { } level) return;
        foreach (var spot in level.RoomObjects.Where(o => o.Type == Marker))
        {
            uint id = await SpawnMonster(player, variety, boss.Level, MonsterRarity.Normal,
                spot.X, spot.Y, alone: false, unrisen: false, nonBlocking: true);
            if (id == 0 || !player.Area.Monsters.TryGetValue(id, out var add)) continue;
            fight.Adds.Add(id);
            double now = AreaTime(player);
            var from = add.Walk.Position(now);
            var to = boss.Walk.Position(now);
            add.BusyUntil = double.PositiveInfinity;
            add.ActionGeneration++;
            add.Walk.Order(to.X, to.Y, now);
            await SendWorldRecord(player, id, InstanceProtocol.ActionStarted(id, from.X, from.Y, to.X, to.Y,
                0x2909, 0xffff, player.MonsterOrderFlags), "Energised Phantasm approaches the Omnitect");
        }
    }
}
