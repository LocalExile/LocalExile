using System.Runtime.CompilerServices;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Data.Terrain.Generation;
using GameServer.Modding;
using Cell = (int X, int Y);

namespace GameServer.Modules.Heist;

static partial class HeistQuest
{
    const int Unbreakable = 8779, Nashta = 8784, Jamanra = 8790, Darnaw = 8791, Vic = 8796, Vinny = 8797;
    const string BossPath = "Metadata/Monsters/LeagueHeist/Boss/";

    // Keep every native effect in the Actor. Only the matching basic attack
    // belongs in the ordinary AI. Scripted actions choose one payload per event.
    static MonsterKitSkill[] ScriptedKit(Player p, MonsterCatalog.Variety type, byte level, int basic)
    {
        var kit = new List<MonsterKitSkill>();
        foreach (int effect in type.GrantedEffects ?? [])
        {
            ushort id = (ushort)(0x4000 + kit.Count);
            var hit = BossKits.ApplyNativeConversion(BossKits.AttackFor(p, type, level, effect, id));
            kit.Add(new(effect, hit with { Effect = effect }, 0) { ContinuationOnly = effect != basic });
        }
        return kit.ToArray();
    }

    // Keep the normal attacks on the AI. Geometry children and multi-stage casts
    // must not fire on their own. Each instance owns this array so the two weapon
    // sets can change independently without modifying a catalog template.
    static MonsterKitSkill[]? BossActions(Player p, MonsterCatalog.Variety type, byte level)
    {
        if (type.Row == Nashta) return ScriptedKit(p, type, level, 575);
        if (type.Row == Friedrich) return TarolloActions(p, type, level);
        int[] effects = type.Row switch
        {
            Unbreakable => [577, 11555, 11556, 11549, 11558, 11557],
            Jamanra => [426, 7213, 7214, 7215, 8194, 6217, 6218],
            Darnaw => [521, 11572, 11577, 11589, 11590, 11592, 11579, 11581, 11583, 11585, 11587],
            Vic => [519, 11623, 11626, 11646, 11647, 11610, 11614, 11612, 11633, 11618, 11619, 11620, 11621],
            Vinny => [521, 11623, 11626, 11646, 11647, 11611, 11614, 11613, 11632, 11618, 11619, 11620, 11622],
            _ => [],
        };
        if (effects.Length == 0) return null;
        var built = BossKits.Kit(p, type, level, unique: true);
        var kit = new MonsterKitSkill[effects.Length];
        for (int i = 0; i < effects.Length; i++)
        {
            int effect = effects[i];
            ushort id = (ushort)(0x4000 + i);
            var skill = built.FirstOrDefault(k => k.Effect == effect)
                ?? new MonsterKitSkill(effect, BossKits.ApplyNativeConversion(BossKits.AttackFor(p, type, level, effect, id)), 0);
            if (type.Row is Vic or Vinny) skill = TwinSkill(p, type, level, skill);
            kit[i] = skill with
            {
                Attack = Directed(p, type, skill) with { Effect = effect, SkillId = id },
                ContinuationOnly = effect is 11549 or 11555 or 11557 or 11558 or 6217 or 6218 or 11577 or 11579 or 11581 or 11583 or 11585 or 11587 or 11589 or 11590 or 11592
                    or (>= 11618 and <= 11622) or 11633 or 11632 or 11610 or 11611 or 11612 or 11613 or 11614 or 7214,
            };
        }
        return kit;
    }

    // The opening pose from MonsterVarieties must already be on the create.
    // A standalone stance update can arrive after the first animation.
    static byte OpeningStance(int row) => row switch { Nashta or Darnaw => 1, Vic or Vinny => 3, _ => 0 };

    static readonly ConditionalWeakTable<InstanceState, Dictionary<int, Fight>> Fights = new();

    public static void RegisterArenas(IModuleContext module)
    {
        module.Lifetime.Own(MonsterKitHooks.AddComboBindings(ArenaCombos));
        // A boss restored on an instance reload gets this same kit back, not one rebuilt from its bare effects.
        module.Lifetime.Own(MonsterKitHooks.AddOwnedKitProvider((p, type, level, _) =>
            HeistTables.IsMissionArea(p.Layout.Id, p.Layout.Hash) ? BossActions(p, type, level) : null));
        var stopping = module.Lifetime.Stopping;
        module.Lifetime.Own(MonsterKitHooks.AddContactOwner((p, id, m, attack) => OwnContact(p, id, m, attack, stopping)));
        module.Lifetime.Own(global::Game.AddCorpseCleanupGuard(p =>
            HeistTables.IsMissionArea(p.Layout.Id, p.Layout.Hash)
                ? static (_, m) => m.Variety?.Row is 8787 or 8788
                : null));
        GameEvents.AreaTick.Add(module.Manifest.Id, start => HeistTables.IsMissionArea(start.Layout.Id, start.Layout.Hash)
            ? (p, _) => ArenaTick(p, stopping) : null);
    }

    static async Task ArenaTick(Player p, CancellationToken stop)
    {
        if (p.Paused || p.Closed || p.LeavingArea || !IsMonsterRunner(p) || stop.IsCancellationRequested
            || HeistTrip.Current(p) is not { BossRecord: > 0, Quest: { } q } plan) return;
        var instance = p.Instance;
        var fights = Fights.GetOrCreateValue(instance);
        if (fights.Count == 0)
            foreach (int row in Bosses(q))
                fights.Add(row, new(instance, row, p.Layout.Level!.Records[plan.BossRecord].Rooms));
        foreach (var fight in fights.Values)
        {
            if (stop.IsCancellationRequested || p.Instance != instance || p.Closed || p.LeavingArea) return;
            await fight.Tick(p, AreaTime(p), stop);
        }
    }

    // Timed contacts run on the shared area's clock. No delayed task holds a
    // departing player. Transient actors are retired on death or module reload.
    sealed partial class Fight
    {
        readonly InstanceState instance;
        readonly int row;
        readonly string key, temporary;
        readonly List<(Cell At, float Angle)> anchors = [];
        readonly List<uint> handles = [];
        readonly PriorityQueue<Func<Task>, double> pending = new();
        Player p = null!;
        SpawnedMonster boss = null!;
        CancellationToken stop;
        bool restored, ended, ticking;
        double now = double.NegativeInfinity;
        uint Id => boss.ObjectId;
        Cell Here => boss.Walk.Position(now);
        bool Current => p is not null && !stop.IsCancellationRequested && !p.LeavingArea && !p.Closed && p.Instance == instance;
        Player[] Party => p.Frames.MemberCount > 1 ? p.Frames.Players() : [p];

        public Fight(InstanceState instance, int row, IReadOnlyList<PlacedRoom> rooms)
        {
            this.instance = instance;
            this.row = row;
            key = Boss(row);
            temporary = key + ".effects";
            if (row == Friedrich) bloodRoom = new(rooms);
            string? type = row switch
            {
                Darnaw => BossPath + "AdmiralDarnawCannon",
                Unbreakable => BossPath + "UnbreakablePylon",
                Nashta => BossPath + "DanaiVolatileMarker",
                _ => null,
            };
            if (type == null) return;
            foreach (var room in rooms)
            foreach (var obj in room.Room.Doodads)
            {
                if (obj.Type != type) continue;
                var (x, y, angle) = AreaObjects.Place(room, obj.X, obj.Y, obj.Angle);
                anchors.Add(((x, y), angle));
            }
        }

        public async Task Tick(Player player, double time, CancellationToken token)
        {
            // Advance once per area frame. Throttling to 50ms misses an idle
            // frame between melee swings and can delay a phase indefinitely.
            if (ended || ticking || time <= now) return;
            uint actor = ObjectId(instance, key);
            if (actor == 0) return;
            ticking = true;
            p = player;
            stop = token;
            now = time;
            try
            {
                if (row == Friedrich) { await Tarollo(actor); return; }
                bool firstTick = !restored;
                if (firstTick)
                {
                    if (instance.ContentState.TryGetValue(temporary, out string? old))
                        foreach (string entry in old.Split(','))
                            if (uint.TryParse(entry, out uint id)) handles.Add(id);
                    await Clear();
                    restored = Current;
                    if (!restored) return;
                }
                if (!p.Area.Monsters.TryGetValue(actor, out var m) || m.Dead)
                {
                    await Clear();
                    ended = Current;
                    return;
                }
                boss = m;
                // The callback that redraws the sword at the end of the
                // tidal wave belongs to the old module after a reload.
                if (firstTick && row == Darnaw && instance.HasState(key + ".engaged") && !State("sword_drawn"))
                    await State("sword_drawn", 1);
                if (row is Vic or Vinny && await Execution()) return;
                if (ice.Count != 0)
                    foreach (var member in Party)
                        foreach (var (id, tile) in ice)
                            if (member.Instance == instance && member.StationaryPosition(id) is null)
                                HeistBarriers.Block(member, id, tile, 3, true);
                while (Current && !boss.Dead && pending.TryPeek(out _, out var due) && due <= now)
                    await pending.Dequeue()();
                if (!Current || boss.Dead || boss.Asleep || !boss.Aggro || MonsterActionFactor(m, now) == 0) return;
                if (props.Count == 0 && anchors.Count != 0 && row != Nashta) await Fixtures();
                if (!Current || boss.Dead || m.Busy(now) || m.FlinchUntil > now) return;
                if (instance.SetState(key + ".engaged"))
                {
                    await Engage();
                    return;
                }
                switch (row)
                {
                    case Darnaw: await Admiral(); break;
                    case Unbreakable: await Automaton(); break;
                    case Nashta: await Storm(); break;
                    case Jamanra: await Rage(); break;
                    case Vic or Vinny: await Twins(); break;
                }
            }
            finally { p = null!; ticking = false; }
        }

        void After(double delay, Func<Task> action) => pending.Enqueue(action, now + delay);
        bool State(string name) => boss.States?.TryGet(name, out int value) == true && value != 0;
        Task State(string name, int value) => SetMonsterStateAsync(p, Id, boss, name, value);

        void Allow(bool active, params int[] effects)
        {
            if (boss.Kit is not MonsterKitSkill[] kit) return;
            for (int i = 0; i < kit.Length; i++)
                if (effects.Contains(kit[i].Effect) && kit[i].ContinuationOnly == active)
                    kit[i] = kit[i] with { ContinuationOnly = !active };
        }

        double Cast(int effect) => SkillsFor(p).CastTimeMs(effect) / 1000d;
        double Cooldown(int effect)
        {
            var skills = SkillsFor(p);
            return skills.CooldownMs(effect, skills.MaxLevelAt(effect, boss.Level)) / 1000d;
        }
        bool Ready(int effect) => now >= boss.KitReadyAt.GetValueOrDefault(effect);
        void Delay(int effect, double seconds) => boss.KitReadyAt[effect] = now + seconds;

        Task Perform(ushort skill, double duration, Cell at)
        {
            if (!Current || boss.Dead || skill == 0) return Task.CompletedTask;
            var from = Here;
            boss.Walk.Teleport(from.X, from.Y, now);
            boss.ActionGeneration++;
            boss.BusyUntil = now + duration;
            return SendWorldRecord(p, Id, InstanceProtocol.ActionStartedNow(Id, from.X, from.Y, at.X, at.Y,
                skill, boss.NextSequence(), 0, 0), $"Heist {boss.Label} uses 0x{skill:x}");
        }

        // The ACT names start at stance1 but the Actor byte is zero based.
        // Update the shared create as well as the current viewers' stance.
        Task Pose(byte index)
        {
            // World actions precede stance updates inside a frame. Leave the
            // next action to a later frame, including on a delayed area tick.
            boss.BusyUntil = Math.Max(boss.BusyUntil, now + .033);
            if (instance.World.MonsterOrigins.TryGetValue(Id, out var origin))
                instance.World.MonsterOrigins[Id] = origin with { Object = origin.Object with { ActorStance = index } };
            return SendWorldRecord(p, Id, InstanceProtocol.SetStance(Id, index, InstanceProtocol.WorldOrderKey(Id), 0xa001),
                $"Heist {boss.Label} stance {index + 1}");
        }

        Task Stance(int stance, double seconds)
        {
            After(seconds, () => Pose((byte)(stance - 1)));
            return Perform(SkillsFor(p).ActionSkillId($"ChangeToStance{stance}") ?? 0, seconds + .066, Here);
        }

        Task Start(int effect, Cell at)
        {
            Delay(effect, Cooldown(effect));
            return Perform(boss.SkillIds.FirstOrDefault(s => s.Effect == effect).Id, Cast(effect), at);
        }

        Cell Target()
        {
            var here = Here;
            return Party.Where(member => member.Instance == instance && !member.LeavingArea && !member.Closed && member.PlayerLife > 0)
                .Select(member => member.Walk.Position(now)).DefaultIfEmpty(here).MinBy(at => Dist(here, at));
        }

        static Cell Offset(Cell at, double angle, double distance) =>
            (at.X + (int)Math.Round(Math.Cos(angle) * distance), at.Y + (int)Math.Round(Math.Sin(angle) * distance));

        async Task Hit(int effect, Func<Cell, bool> inside, double minion = 1, SpawnedMonster? source = null)
        {
            var caster = source ?? boss;
            var hit = BossKits.ApplyNativeConversion(BossKits.AttackFor(p, caster.Variety!, caster.Level, effect, 0x4000)) with { Effect = effect };
            foreach (var member in Party)
                await ArenaHazards.Hit(member, caster.ObjectId, caster, hit, inside,
                    () => Current && member.Instance == instance && !boss.Dead && !caster.Dead, minion);
        }

        Task Blast(int effect, Cell at, double radius, double minion = 1, SpawnedMonster? source = null) =>
            Hit(effect, pos => Dist(pos, at) <= radius, minion, source);

        void Save()
        {
            if (handles.Count == 0) instance.ContentState.TryRemove(temporary, out _);
            else instance.ContentState[temporary] = string.Join(',', handles);
        }

        async Task Clear()
        {
            pending.Clear();
            ice.Clear();
            while (Current && handles.Count > 0) await Remove(handles[^1]);
        }

        async Task Remove(uint id)
        {
            if (!Current || !handles.Remove(id)) return;
            if (row == Vinny)
                foreach (var member in Party)
                    if (member.Instance == instance) member.RemoveBlocker(id);
            Save();
            if (p.Area.Monsters.TryGetValue(id, out var summon))
            {
                if (!summon.Dead) await RemoveSummon(p, summon);
                return;
            }
            await SendWorldRemoval(p, id, "Heist arena effect expired");
        }
    }
}
