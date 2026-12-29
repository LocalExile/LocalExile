using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;
using static Program;

/// <summary>The campaign Brine King. The map variants have separate encounters.</summary>
public static class BrineKing
{
    internal const string Area = "2_6_15";
    public const string Boss = "Metadata/Monsters/BrineKing/BrineKing";
    const string MapBoss = "Metadata/Monsters/BrineKing/BrineKingMap";
    const string GauntletBoss = "Metadata/Monsters/BrineKing/BrineKingGauntlet";
    const string StandaloneBoss = "Metadata/Monsters/BrineKing/BrineKingStandalone";
    const string ArenaMiddle = "Metadata/MiscellaneousObjects/ArenaMiddle";
    static readonly uint ArenaMiddleHash = InstanceEntities.ObjectTypeHash(ArenaMiddle);
    static readonly Store<InstanceState, ArenaMarker> ArenaMarkers = new();
    sealed class ArenaMarker
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public GameArea? Area;
        public uint Id;
    }
    const string Wave = "Metadata/Effects/Spells/monsters_effects/act6/Brine_King/tidal_wave/tidal_wave";
    const string Art = "Metadata/Effects/Spells/monsters_effects/act6/Brine_King/";
    const string PhaseKey = "BrineKing";
    /// <summary>The arena's teleport pad back to the island's landing (boss_1.arm, at its "telepad" point): the arena
    /// is an island no walkable cell joins, so this pad is the only way out on foot.</summary>
    const string ArenaExitModel = "/BrineKingArena_area_transition.ao";
    const string IntroKey = "BrineKing.Nessa";
    const double DialogueSeconds = 20, RushSpeed = 0.59;
    // Storm strikes (BrineKingFloodArena, 6361): three every two seconds (user's live tuning against retail,
    // 2026-12-23: one per second was too few, two per second too many), each warned by buildup.ao for StrikeWarning
    // seconds, so up to two warnings overlap. The skill has no radius stat, so StrikeRadius is the hit radius the
    // fight has always used for the strike.
    const double StrikeInterval = 2.0 / 3, StrikeWarning = 0.9, StrikeRadius = 5;
    static readonly int[] PhaseThresholds = [75, 50, 25];
    public const int MeleeEffect = 406;
    static readonly int[] Effects = [6354, 6359, 6670, 6668, 6361, MeleeEffect, 4365, 6759, 6761, 6360, 6355];
    static readonly Store<InstanceState, Fight> Fights = new();
    static readonly Store<Player, Tide> Tides = new();
    // Row 856 is not IsRecovery: its GrantedStats do not travel in 0x1c1 (11-skills.md §12).
    const ushort TideRow = 856;
    static readonly IReadOnlyDictionary<uint, int> MaimStats = new Dictionary<uint, int> { [Stat.MovementVelocityPlusPct] = -30 };
    sealed class Tide
    {
        public bool Active;
        public double Degen;
    }
    public static Dictionary<uint, int> PlayerStats(Player player, Dictionary<uint, int> sources)
    {
        if (Tides.TryGetValue(player, out var tide) && tide.Active && Stat.ActionSpeedMinusPct is var key)
            sources[key] = sources.GetValueOrDefault(key) + 30;
        return sources;
    }
    public static IDisposable CleanupOnUnload() => new Cleanup();
    sealed class Cleanup : IDisposable
    {
        public void Dispose()
        {
            foreach (var pair in Fights) pair.Value.Stop();
            foreach (var pair in Tides)
            {
                pair.Key.Degens[pair.Value] = 0;
                pair.Value.Degen = 0; pair.Value.Active = false;
                RemoveTideBuff(pair.Key, TideRow);
            }
        }
    }
    static void RemoveTideBuff(Player player, ushort row)
    {
        if (!player.Closed) player.Area.Buffs.Clear(player.Id, row);
    }
    /// <summary>The arena's pad refuses the player from the fight's start until the king dies (retail keeps the player
    /// in the arena). The island's pad into the arena stays open, and resurrecting at the checkpoint does not use the
    /// pad.</summary>
    public static bool ArenaGateLocked(Player player, AreaTransitionObject transition) =>
        player.Layout.Id == Area && IsArenaPad(transition)
        && player.Instance is { } instance && CampaignBossHelpers.IsStarted(instance, PhaseKey)
        && (Fights.TryGetValue(instance, out var fight) ? fight.Holds : LivingBossIn(player.Area));
    // A module reload clears Fights while the instance keeps its start: until the next Tick binds a Fight again,
    // the king himself tells whether the fight holds. Its callers (through Game.TransitionDisabled: the pad's use
    // message in Travel, and every send of the pad's disabled state) are game code, which runs on the area's frame
    // (AreaFrames): the only one that adds or removes a monster (MonsterTable), so the walk needs no lock.
    static bool LivingBossIn(GameArea area) =>
        area.Monsters.Any(p => IsBoss(p.Value.Variety) && !p.Value.Dead && p.Value.Life > 0);
    static bool IsArenaPad(AreaTransitionObject transition) =>
        transition.TeleportTo is not null
            && transition.Model?.EndsWith(ArenaExitModel, StringComparison.OrdinalIgnoreCase) == true;
    public static Task Leaving(Player player)
    {
        if (Fights.TryGetValue(player.Instance, out var fight))
            fight.DropViewer(player);
        return TideAt(player, false, 0);
    }
    // Tide, the boss's death cleanup and Leaving (an area change or a disconnect) all run on the area's frame
    // (AreaFrames), and nothing below awaits before the final snapshot: once LeavingArea or Closed is set, no later
    // call gives the tide, and a call already past the checks has set its state before Leaving can run and switch it
    // off.
    static async Task TideAt(Player player, bool active, double rawDps)
    {
        if (player.Closed)
        {
            // A closed connection cannot take the stat snapshot: only drop the tide's state.
            DropTide(player);
            return;
        }
        if (player.LeavingArea)
        {
            if (!Tides.TryGetValue(player, out _)) return;
            active = false;
        }
        var tide = Tides.GetValue(player, _ => new());
        bool changed;
        double dps = active ? rawDps * (1 - Math.Min(MaxResistance(player, DamageType.Cold), Resistance(player, DamageType.Cold)) / 100.0) : 0;
        player.Degens.Set(tide, DamageType.Cold, dps);
        tide.Degen = dps;
        changed = tide.Active != active;
        tide.Active = active;
        if (!changed) return;
        player.Pools = PoolsFor(player, player.Pools.Level);
        player.ApplyMovementSpeed();
        // Row 856 is not IsRecovery: its GrantedStats do not travel in 0x1c1 (11-skills.md §12).
        if (active) player.Area.Buffs.Set(player.Id, new(TideRow)); else RemoveTideBuff(player, TideRow);
        // The tide's action speed reaches stats through PlayerStatSources: without the mark a frame-built graph keeps the old values.
        MarkPlayerStats(player, PlayerStatStep.Sources);
        await SendPlayerStatSnapshot(player, () => PlayerStatsOffFrames(player), null);
    }
    static void DropTide(Player player)
    {
        if (Tides.TryGetValue(player, out var tide)) player.Degens[tide] = 0;
        Tides.Remove(player);
    }
    public static bool IsBoss(MonsterCatalog.Variety? variety) => variety?.Id == Boss;

    // BrineKingMap, BrineKingGauntlet and out-of-area BrineKing start untargetable (targetable = false until
    // rock_mode = 1). Only Act 6 (2_6_15) runs the scripted emergence for Metadata/Monsters/BrineKing/BrineKing.
    internal static MonsterObject EnsureTargetable(string areaId, MonsterCatalog.Variety variety, MonsterObject monster)
    {
        if ((variety.Id is not (MapBoss or GauntletBoss) && !(IsBoss(variety) && areaId != Area))
            || monster.StateMachine is not { } states)
            return monster;
        if (states.Names is null && variety.StateMachine?.Names is { } names && names.Count == states.SharedStates.Count)
            states = states with { Names = names };
        if (states.IndexOf("rock_mode") is int rockMode and >= 0
            && (states.SharedStates[rockMode] != 1 || !states.Overridden.Contains(rockMode)))
            return monster with { StateMachine = states.Set("rock_mode", 1) };
        return ReferenceEquals(states, monster.StateMachine) ? monster : monster with { StateMachine = states };
    }

    // BrineKingUpheaval (6359/6360) and BrineKingFloodArena/Map (6361/6362) query Metadata/MiscellaneousObjects/ArenaMiddle
    // on the client (FUN_141c75910, FUN_141c76a80) and emit [CRIT Client] when absent. Act 6 Fight.Bind owns it in 2_6_15;
    // create and retain it once per area for Reef and other non-campaign Brine King spawns. The client registers the
    // type only in areas whose rooms place it: anywhere else (the Maven's Crucible) the create is a fatal client
    // exception, "Unknown object type serialized by server".
    internal static async Task EnsureArenaMiddleAsync(Player player, MonsterCatalog.Variety variety)
    {
        if ((variety.Id is not (MapBoss or GauntletBoss or StandaloneBoss) && !(IsBoss(variety) && player.Layout.Id != Area))
            || player.Instance is not { } instance || player.Closed || player.LeavingArea || !CurrentGameWork)
            return;
        var area = player.Area;
        var marker = ArenaMarkers.GetValue(instance, _ => new());
        await marker.Gate.WaitAsync();
        try
        {
            if (!CurrentGameWork || player.Closed || player.LeavingArea
                || !ReferenceEquals(player.Instance, instance) || !ReferenceEquals(player.Area, area))
                return;
            if (marker.Id != 0 && ReferenceEquals(marker.Area, area)
                && (area.Objects.Has(marker.Id) || (area.Owned && area.Delta.HasCreateFor(marker.Id, player))))
                return;
            uint existing = area.Objects.SnapshotCreates().FirstOrDefault(o => o.TypeHash == ArenaMiddleHash).Id;
            if (existing != 0)
            {
                marker.Area = area;
                marker.Id = existing;
                return;
            }
            if (CampaignBossHelpers.AreaPlacements(player).Of(ArenaMiddle).FirstOrDefault() is not { } middle) return;
            var center = (middle.X, middle.Y);
            uint id = instance.World.TakeObjectId();
            bool created = await SendWorldCreate(player, id,
                () => InstanceEntities.CreateObject(id, ArenaMiddleHash,
                    new QuestObject(center.X, center.Y, ["Positioned", "BaseEvents"]).Blob()),
                $"[Brine King] arena middle at {center}",
                still: () => CurrentGameWork && ReferenceEquals(player.Instance, instance)
                    && ReferenceEquals(player.Area, area) && !player.Closed && !player.LeavingArea,
                wake: true, awaitBirth: false);
            if (created)
            {
                marker.Area = area;
                marker.Id = id;
            }
        }
        finally { marker.Gate.Release(); }
    }

    static ushort Skill(int effect) => (ushort)(0x4000 + Array.IndexOf(Effects, effect));
    public static StateMachineData? StartStates(MonsterCatalog.Variety variety) =>
        IsBoss(variety) ? variety.StateMachine?.Set("rock_mode", 0).Set("tide_rush", 0) : null;

    public static IReadOnlyList<GrantedSkill>? SkillsFor(Player player, MonsterCatalog.Variety variety, byte level, MonsterAttack attack)
    {
        if (!IsBoss(variety)) return null;
        var catalog = Game.SkillsFor(player);
        return [.. Effects.Select(effect =>
        {
            int effectLevel = catalog.MonsterEffectLevel(effect, level);
            var use = Attack(player, variety, level, effect);
            var own = Game.MonsterActionSkillStats(player, effect, effectLevel, use);
            var merged = new List<(uint, int)>(own);
            var seen = new HashSet<uint>(own.Select(static s => s.Item1));
            foreach (var (stat, value) in catalog.EffectStats(effect, effectLevel))
                if (seen.Add(stat)) merged.Add((stat, value));
            // BrineKingTideRush (FUN_141c763c0) reads skill_effect_duration (0x168) rather than base_skill_effect_duration.
            if (effect is 6354 or 6355 && seen.Add(Stat.SkillEffectDuration))
                merged.Add((Stat.SkillEffectDuration, 5000));
            return catalog.FindByRow(Skill(effect), effect, effectLevel, merged);
        }).OfType<GrantedSkill>()];
    }

    static MonsterAttack Attack(Player player, MonsterCatalog.Variety variety, byte level, int effect)
    {
        var catalog = Game.SkillsFor(player);
        var (min, max) = Monsters.BaseDamage(variety, level) ?? (1, 1);
        var stats = NativeMonsterSkillStats(catalog, effect, level);
        bool spell = catalog.IsSpell(effect);
        double seconds = effect switch
        {
            6670 => 3.333, // Emerge has its own clip, not a second GroundSlam.
            6668 => variety.AttackMs / 500d,
            4365 => 1.2,
            MeleeEffect or 6759 or 6761 => variety.AttackMs / 1000d,
            _ => Math.Max(0.5, catalog.CastTimeMs(effect) / 1000d),
        };
        // Rush is an attack with a flat cold hit. Flood supplies both the lightning strike and the wall's cold rate.
        var damage = effect switch
        {
            6355 => DamagePacket.Empty,
            6354 or 6359 or 6360 or 6361 => MonsterSpellBaseDamage(stats, min, max),
            _ => DamagePacket.Of(DamageType.Physical, min, max)
                .Scale(catalog.DamageCoefficients(effect, catalog.MonsterEffectLevel(effect, level)).Base / 10000d),
        };
        return new(Skill(effect), seconds, effect == MeleeEffect ? variety.AttackRange : 45, damage)
        { Spell = spell, Scripted = true, Effect = effect };
    }

    public static async Task Tick(Player player)
    {
        if (player.Layout.Id != Area || !player.Connection.PlayerSent || player.Closed || player.LeavingArea) return;
        (uint Id, SpawnedMonster Monster)? found;
        found = player.Area.Monsters.Where(p => IsBoss(p.Value.Variety)).Select(p => ((uint, SpawnedMonster)?)new(p.Key, p.Value)).FirstOrDefault();
        if (found is not { } && !Fights.TryGetValue(player.Instance, out _)) return;
        var fight = Fights.GetValue(player.Instance, _ => new(found!.Value.Id, found.Value.Monster, player));
        await fight.Gate.WaitAsync();
        try
        {
            if (found is { } current)
                fight.SyncBossReference(current.Id, current.Monster, player);
            await fight.Bind(player);
            if (IsMonsterRunner(player)) await fight.Step(player, AreaTime(player));
        }
        finally { fight.Gate.Release(); }
    }

    public sealed class Fight
    {
        public readonly SemaphoreSlim Gate = new(1);
        uint id;
        SpawnedMonster boss;
        GameArea area;
        double graceAt;
        readonly List<Player> players = [];
        // What each viewer's client was sent, under lock (viewers). A record is made when a field is first set, never
        // on a read; one with every field off reads as no record.
        sealed class Viewer
        {
            // Bind sent it the king's skills and states.
            public bool Bound;
            // Bind or the wall's rise registered the tidal wall object for it.
            public bool WaveShown;
            // Outside the arena its client has the bar hidden (Hidden: disable_life_bar 1): retail shows it only near
            // the fight.
            public bool BarHidden;
            // The stance its client was last sent (true = stance2), null before any. A stance change sent while the
            // boss sleeps for a viewer (dead, out of the wake zone) never reaches it, and its client keeps the old
            // stance after waking.
            public bool? Stance;
            // The arena pad's state its client was last sent (true = locked), null before any. A send skipped while
            // it was leaving (an area change that then failed) leaves no record, so Bind sends it again.
            public bool? PadLocked;
            // Monotonic token for in-flight SyncPad writes so a failed older send cannot clear a newer latch.
            public long PadGeneration;
        }
        readonly Dictionary<Player, Viewer> viewers = [];
        // The record to write a field to. A closed or leaving player's is not kept: Leaving (DropViewer) runs outside
        // the fight's Gate, so it can fall between a caller's check and its write. From then on sends to that player
        // are dropped, and a kept record would stand for what the client never got if the area change then fails.
        Viewer ViewerOf(Player player) =>
            viewers.TryGetValue(player, out var viewer) ? viewer
            : player.Closed || player.LeavingArea ? new() : viewers[player] = new();
        bool stance2;
        readonly List<(uint Id, double Ends)> effects = [];
        readonly record struct Hit(double At, (int X, int Y) Position, double Radius, MonsterAttack Attack, int? Generation,
            WaterLeg? Water = null);
        sealed record WaterLeg(double Start, (int X, int Y) From, float Facing)
        {
            public uint Indicator;
        }
        readonly List<Hit> hits = [];
        readonly (int X, int Y) center;
        readonly List<GlyphQuest.Placement> spawners;
        readonly double radius;
        // Where the arena ends for the life bar and the tide: twice the minion spawners' mean distance from its
        // middle (ours, not client data), which leaves a player at the checkpoint outside.
        double ArenaBound => radius * 2;
        double speed;
        double floodAt = double.NaN, nextSlam, nextCharge, nextUpheaval, nextRush, rushUntil, nextChase, nextStorm, nextOrb, nextWaveHit, expandUntil;
        double dialogueUntil, emergeUntil = double.NaN;
        double nextCleave, nextPulse, rushExitUntil;
        bool rightClaw;
        readonly double wallDps;
        int floodStep;
        // The active phase's flood is cast (Step sets floodStep 1 at the cast, 0 at Phases.Begin and at the flood's
        // end). Before the cast floodAt is NaN while the swing ends, then a time the walk back may still pass: the
        // water and the opening stay as they were until then.
        bool FloodCast => Phases.Active && floodStep > 0;
        // The water's stage: the floods completed, plus the one being cast.
        int Stage => Phases.Completed + (FloodCast ? 1 : 0);
        uint waveId, middleId, rushRing;
        byte waveState;
        ushort? immunity;
        bool cleaned;
        bool stopped;
        /// <summary>The fight is on: the king lives and the encounter still runs (see <see
        /// cref="ArenaGateLocked"/>).</summary>
        public bool Holds => !stopped && !cleaned && !boss.Dead && boss.Life > 0;
        LifePhaseGate Phases => boss.LifePhases!;

        public Fight(uint objectId, SpawnedMonster monster, Player player)
        {
            (id, boss, area) = (objectId, monster, player.Area);
            wallDps = (NativeMonsterSkillStats(Game.SkillsFor(player), 6361, monster.Level)
                ?.GetValueOrDefault(Stat.BaseColdDamageToDealPerMinute) ?? 0) / 60d;
            var placed = CampaignBossHelpers.AreaPlacements(player);
            var middle = placed.Of(ArenaMiddle).FirstOrDefault();
            center = middle is null ? boss.Walk.Position(AreaTime(player)) : (middle.X, middle.Y);
            spawners = placed.Of("Metadata/Monsters/BrineKing/Minion/BrineKingMinionSpawner");
            radius = spawners.Count == 0 ? 67 : spawners.Average(p => Distance((p.X, p.Y), center));
            speed = boss.Walk.Speed;
            // Sync SavedMonster re-entry against persisted InstanceState so completed floods & emerge never replay.
            CampaignBossHelpers.SyncSavedPhases(player.Instance, boss, PhaseKey, PhaseThresholds);
            if (!boss.EntranceGrace)
            {
                emergeUntil = 0;
                boss.States = boss.States?.Set("rock_mode", 1);
            }
            lock (player.QuestObjects)
                waveId = player.QuestObjects.Where(p => p.Value.Rule.ObjectType == Wave).Select(p => p.Key).FirstOrDefault();
            waveState = (byte)(Phases.Active ? 3 + 4 * Phases.Completed
                : Phases.Completed == 0 ? 1
                : Phases.Completed == 1 ? 5
                : Phases.Completed == 2 ? 9 : 11);
            double now = AreaTime(player);
            nextSlam = now + 2; nextCharge = now + 6; nextUpheaval = now + 5; nextRush = now + 8; nextStorm = now + 1; nextOrb = now + 2;
            Console.WriteLine($"[gateway] Brine King controller: arena {center}, radius {radius:0.0}, {spawners.Count} minion markers, completed phases {Phases.Completed}");
        }

        /// <summary>A locked arena pad shows disabled on the client (the model stays; no label, click or map icon), as
        /// in retail; Game.TransitionDisabled. Sends a viewer the pad's state when it differs from the last one sent.
        /// </summary>
        async Task SyncPad(Player player, string why)
        {
            if (player.Closed || player.LeavingArea) return;
            bool locked = Holds && player.Instance is { } instance && CampaignBossHelpers.IsStarted(instance, PhaseKey);
            // Recorded before the send, from the same state the send reads (no await in between): a record written
            // after it could hold a value older than a send that overtook it. If delivery fails or nothing was sent,
            // clear this attempt's latch (unless a newer call or replacement viewer replaced it) so later calls retry.
            Viewer viewer;
            long gen;
            lock (viewers)
            {
                viewer = ViewerOf(player);
                if (viewer.PadLocked == locked) return;
                viewer.PadLocked = locked;
                gen = ++viewer.PadGeneration;
            }
            bool delivered = false;
            try
            {
                delivered = await TryUpdateDisabledTransitions(player, IsArenaPad, why);
            }
            finally
            {
                if (!delivered)
                    lock (viewers)
                        if (viewers.TryGetValue(player, out var current)
                            && ReferenceEquals(current, viewer)
                            && current.PadGeneration == gen && current.PadLocked == locked)
                            current.PadLocked = null;
            }
        }
        async Task ArenaGateChanged(Player runner, string why)
        {
            foreach (var p in CampaignBossHelpers.ActivePlayers(runner)) await SyncPad(p, why);
        }

        public void DropViewer(Player player)
        {
            lock (viewers) viewers.Remove(player);
        }

        public void SyncBossReference(uint nextId, SpawnedMonster nextBoss, Player player)
        {
            if (nextId == id && ReferenceEquals(nextBoss, boss)) return;
            id = nextId;
            boss = nextBoss;
            speed = boss.Walk.Speed;
            CampaignBossHelpers.SyncSavedPhases(player.Instance, boss, PhaseKey, PhaseThresholds);
            if (!boss.EntranceGrace)
            {
                emergeUntil = 0;
                boss.States = boss.States?.Set("rock_mode", 1);
            }
            // Every viewer binds the new object again; Bind marks the bar (MarkBar) before its sync. stance2 is the
            // fight's phase, not the object's: Bind sends it to the new object, so it stays.
            lock (viewers)
                foreach (var viewer in viewers.Values)
                    { viewer.Bound = false; viewer.Stance = null; viewer.BarHidden = false; }
        }

        public async Task Bind(Player player)
        {
            if (!ReferenceEquals(area, player.Area)) area = player.Area;
            players.RemoveAll(p => p.Closed || p.LeavingArea || p.Layout.Id != Area);
            if (!players.Contains(player)) players.Add(player);
            // The pad's disabled flag in this client's create (SendPlayer) was read before PlayerSent: a fight that
            // started in between sent its lock to everyone else (ArenaGateChanged), so send this client the pad's
            // state.
            await SyncPad(player, "joining the Brine King's area");
            // The client looks up ArenaMiddle during Upheaval even though its placement is server-only.
            if (middleId == 0 && !boss.Dead && Awake(player))
            {
                middleId = player.TakeObjectId();
                await SendWorldCreate(player, middleId, () => InstanceEntities.CreateObject(middleId, InstanceEntities.ObjectTypeHash(ArenaMiddle),
                    new QuestObject(center.X, center.Y, ["Positioned", "BaseEvents"]).Blob()),
                    $"[Brine King] arena middle at {center}", wake: true, awaitBirth: false);
            }
            bool needSkillBind;
            lock (viewers)
            {
                foreach (var gone in viewers.Keys.Where(p => p.Closed || p.LeavingArea || p.Layout.Id != Area).ToList())
                    viewers.Remove(gone);
                needSkillBind = !boss.Dead && boss.Life > 0 && Awake(player)
                    && !(viewers.TryGetValue(player, out var bound) && bound.Bound);
                if (needSkillBind) ViewerOf(player).Bound = true;
            }
            // A joining client's first tick precedes SyncInstanceMonsters. Never update an Actor it has not
            // received yet, or one outside its wake zone; defer the rebind until that client can read it.
            if (needSkillBind)
            {
                CampaignBossHelpers.PublishBossBarProtection(area, id, boss, Phases.Active);
                var skills = SkillsFor(player, boss.Variety!, boss.Level,
                    boss.Attack ?? Attack(player, boss.Variety!, boss.Level, MeleeEffect))!;
                if (player.Instance.World.MonsterOrigins.TryGetValue(id, out var origin))
                    player.Instance.World.MonsterOrigins[id] = origin with
                        { Object = origin.Object with { Skills = skills, StateMachine = OriginStates() } };
                await Private(player, () => SendWorldRecord(player, id, InstanceEntities.PlayerSkillsChange(id, skills, []),
                    "[Brine King] full actor skill list"));
                if (boss.States is { } states && boss.Variety is { StateMachineComponentIndex: >= 0 and int smIdx }
                    && (boss.BossBarShown || !boss.EntranceGrace))
                {
                    if (boss.BossBarShown) MarkBar(player);
                    await Private(player, () => SendWorldRecord(player, id,
                        InstanceEntities.StateMachineUpdate(id, (byte)smIdx, ViewStates(player, states)),
                        "[Brine King] sync state machine"));
                }
                bool known;
                lock (viewers) known = viewers.TryGetValue(player, out var viewer) && viewer.Stance is not null;
                if (!known)
                {
                    if (stance2) await Basic(player, "ChangeToStance2", AreaTime(player), viewer: player);
                    else lock (viewers) ViewerOf(player).Stance = false;
                }
            }
            bool? seen = null;
            if (!boss.Dead && Awake(player))
                lock (viewers) seen = viewers.TryGetValue(player, out var viewer) ? viewer.Stance : null;
            if (seen is { } shown && shown != stance2)
                await Basic(player, stance2 ? "ChangeToStance2" : "ChangeToStance1", AreaTime(player), viewer: player);
            bool needWaveBind;
            lock (viewers)
            {
                needWaveBind = waveId != 0 && !(viewers.TryGetValue(player, out var wave) && wave.WaveShown);
                if (needWaveBind) ViewerOf(player).WaveShown = true;
            }
            if (needWaveBind)
            {
                bool exists;
                lock (player.QuestObjects) exists = player.QuestObjects.ContainsKey(waveId);
                if (exists)
                {
                    if (waveState != 1)
                        await Private(player, () => SendWorldRecord(player, waveId, InstanceEntities.TransitionableUpdate(waveId, 3, waveState), null));
                }
                else RegisterWaveObject(player, waveId);
            }
            await SyncBar(player);
        }

        // Under the viewers lock: hiding makes the record, showing only clears an existing one.
        void SetBarHidden(Player player, bool hidden)
        {
            if (hidden) ViewerOf(player).BarHidden = true;
            else if (viewers.TryGetValue(player, out var viewer)) viewer.BarHidden = false;
        }

        StateMachineData ViewStates(Player player, StateMachineData states)
        {
            lock (viewers)
                return viewers.TryGetValue(player, out var viewer) && viewer.BarHidden ? Hidden(states) : states;
        }

        // A joining client's create carries the bar hidden (SharedMonsters' create reads MonsterOrigins for every
        // viewer alike); Bind's sync then shows it to a client within the bound.
        StateMachineData? OriginStates() =>
            boss.BossBarShown && boss.States is { } states ? Hidden(states) : boss.States;

        // Where SyncBar would leave the bar for this player, without a send: the caller's own send carries ViewStates.
        void MarkBar(Player player)
        {
            bool near = Distance(player.Walk.Position(AreaTime(player)), center) <= ArenaBound;
            lock (viewers) SetBarHidden(player, !near);
        }

        // The fight's first bar, per viewer: ShowBossLifeBar's record goes to the whole area, so a client outside the
        // bound would see it for a moment before SyncBar hides it.
        async Task ShowBar()
        {
            if (boss.States is not { } states
                || boss.Variety is not { StateMachineComponentIndex: >= 0 and int smIdx }) return;
            boss.States = states = states.Set("boss_life_bar", 1).Set("aggro", 1);
            foreach (var p in players.Where(p => !p.Closed && !p.LeavingArea).ToArray())
            {
                if (!Awake(p))
                {
                    // ShowBar sends nothing to a client where the king is asleep or not shown, so its bar stays off:
                    // waking sends no create, and a later create carries the bar hidden (OriginStates). The mark keeps
                    // it off in State's later records to a bound viewer (ViewStates). Bind skips the state sync for a
                    // viewer already bound; the SyncBar at its end shows the bar once the player is near again.
                    lock (viewers) ViewerOf(p).BarHidden = true;
                    continue;
                }
                MarkBar(p);
                await Private(p, () => SendWorldRecord(p, id,
                    InstanceEntities.StateMachineUpdate(id, (byte)smIdx, ViewStates(p, states)),
                    $"0x02bc monster 0x{id:x} ({boss.Label}) StateMachine: boss_life_bar 1, aggro 1"
                    + $" for {p.Character.Name}"));
            }
        }

        // The fight's first bar, once, if the king has one. ShowBar always runs, also from the watchdog without a
        // target: it writes boss_life_bar 1 into boss.States, which SyncBar and a later Bind need to show the bar.
        // Then the origin's states follow.
        async Task FirstBar(Player player)
        {
            if (boss.BossBarShown || boss.Variety is not { BossHealthBar: true }
                || !(boss.States?.IndexOf("boss_life_bar") >= 0)) return;
            boss.BossBarShown = true;
            await ShowBar();
            SyncOriginStates(player);
        }

        // The fight's start, at the end of Emerge or from the watchdog: the instance's started flag, the arena pad's
        // lock, Phase 1's skill timers and the first life bar.
        async Task StartCombat(Player runner, Player player, double now)
        {
            graceAt = 0;
            CampaignBossHelpers.MarkStarted(runner.Instance, PhaseKey);
            await ArenaGateChanged(runner, "Brine King fight started: arena pad locked");
            // Anchor Phase 1 skill timers to combat start rather than zone entry so TidalRush does not
            // fire immediately on the emerge completion tick and lock out slams/upheaval/charge.
            nextSlam = now + 1.2;
            nextCleave = now + 4.5;
            nextCharge = now + 6.5;
            nextRush = now + 12.0;
            await FirstBar(player);
        }

        // BossLifeBar.ot keeps the bar on boss_life_bar 0; only disable_life_bar 1 takes it down (Kitava, Sirus).
        static StateMachineData Hidden(StateMachineData states) =>
            states.Set("boss_life_bar", 0).Set("disable_life_bar", 1);

        // The bar shows only while the player is within ArenaBound, where the tide ends too: a player resurrected
        // at the checkpoint or walking away loses it, and gets it back with the current life on return.
        async Task SyncBar(Player player)
        {
            if (!boss.BossBarShown || boss.Dead || boss.Life == 0 || boss.States is not { } states
                || boss.Variety is not { StateMachineComponentIndex: >= 0 and int smIdx } || !Awake(player)) return;
            double reach = Distance(player.Walk.Position(AreaTime(player)), center);
            bool near = reach <= ArenaBound;
            lock (viewers)
            {
                if (near != (viewers.TryGetValue(player, out var viewer) && viewer.BarHidden)) return;
                SetBarHidden(player, !near);
            }
            await Private(player, () => SendWorldRecord(player, id,
                InstanceEntities.StateMachineUpdate(id, (byte)smIdx,
                    near ? states.Set("disable_life_bar", 0) : Hidden(states)),
                $"[Brine King] boss bar {(near ? "shown" : "hidden")} for {player.Character.Name}, {reach:0} from the"
                + $" arena (bound {ArenaBound:0}), disable_life_bar at {states.IndexOf("disable_life_bar")}"));
        }

        public async Task Step(Player runner, double now)
        {
            if (stopped || !CurrentGameWork || runner.Paused) return;
            if (boss.Dead || boss.Life == 0)
            {
                if (!cleaned)
                {
                    cleaned = true;
                    CampaignBossHelpers.SetInvulnerable(runner, id, boss, false);
                    if (waveId != 0) { await WaveState(runner, 12); effects.Add((waveId, now + 3)); waveId = 0; }
                    if (middleId != 0) await All(middleId, [], remove: true);
                    if (rushRing != 0) await All(rushRing, [], remove: true);
                    await ClearHits();
                    // A closed or leaving player's tide is Leaving's to drop (a closed connection cannot take the stat
                    // snapshot).
                    foreach (var participant in players.Where(p => !p.Closed && !p.LeavingArea).ToArray())
                        await TideAt(participant, false, 0);
                    await ArenaGateChanged(runner, "Brine King slain: arena pad open");
                }
                await Expire(now);
                return;
            }
            await Expire(now);
            await Tide(now);
            var pos = boss.Walk.Position(now);
            // The runner owns the update loop, not the fight's target. A party can keep fighting while its
            // first entrant waits at the entrance or lies dead; only a client with the boss awake gets actions.
            var targetPlayer = players.Where(p => !p.Closed && !p.LeavingArea && p.Connection.PlayerSent && p.PlayerLife > 0
                    && !p.Paused && !InGracePeriod(p) && Awake(p))
                .MinBy(p => Distance(pos, p.Walk.Position(now)));
            bool hasTarget = targetPlayer is not null;
            var player = targetPlayer ?? runner;
            if (hasTarget) boss.Target = player;
            await LandHits(player, now);
            var playerAt = player.Walk.Position(now);
            if (!boss.Aggro && hasTarget) boss.Aggro = true;
            if (boss.EntranceGrace)
            {
                bool introStarted = dialogueUntil > 0 || !double.IsNaN(emergeUntil);
                if (introStarted)
                {
                    if (graceAt == 0) graceAt = now;
                    if (now - graceAt > 60)
                    {
                        // Watchdog: a leaked intro/grace hold must still end with the boss targetable and in combat.
                        if (hasTarget) await State(player, "rock_mode", 1);
                        else boss.States = boss.States?.Set("rock_mode", 1);
                        boss.EntranceGrace = false;
                        CampaignBossHelpers.ClearInvulnerableOnUnload(area, id, boss, 350);
                        await StartCombat(runner, player, now);
                        Console.WriteLine("[gateway] Brine King: stale EntranceGrace cleared by watchdog");
                        return;
                    }
                }
                else
                {
                    graceAt = 0;
                }

                // The mermaid is already attached to the disguised boss. Hold that pose for her line.
                if (dialogueUntil == 0 && !runner.Instance.HasState(IntroKey))
                {
                    if (!hasTarget || Distance(pos, playerAt) > 45) return;
                    runner.Instance.SetState(IntroKey);
                    dialogueUntil = now + DialogueSeconds;
                    graceAt = now;
                    await NessaIntro();
                }
                if (now < dialogueUntil) return;
                if (double.IsNaN(emergeUntil))
                {
                    if (dialogueUntil == 0 && !hasTarget) return;
                    if (graceAt == 0) graceAt = now;
                    // BrineKingBody/rig.amd: the native Emerge clip lasts 3333 ms.
                    emergeUntil = now + 3.333;
                    await Basic(player, "Emerge", now);
                    var impact = Attack(player, boss.Variety!, boss.Level, 6670);
                    hits.Add(new(now + 2.566, pos, 24, impact, boss.ActionGeneration));
                }
                if (now < emergeUntil) return;
                await State(player, "rock_mode", 1);
                boss.EntranceGrace = false;
                await StartCombat(runner, player, now);
                return;
            }
            await FirstBar(player);
            if (Phases.Begin(boss.Life, boss.MaxLife))
                CampaignBossHelpers.PublishBossBarProtection(area, id, boss, true);
            if (rushUntil > 0 && (now >= rushUntil || Phases.Active))
                await EndRush(player, now);
            if (rushExitUntil > 0)
            {
                if (now < rushExitUntil)
                {
                    if (!Phases.Active) await Hazards(player, now);
                    return;
                }
                rushExitUntil = 0;
            }
            if (Phases.Active && double.IsNaN(floodAt))
            {
                // A move issued during the preceding swing can be ignored by the client.
                if (now < boss.BusyUntil || now < boss.FlinchUntil) return;
                expandUntil = 0;
                await ClearHits();
                boss.Walk.SetSpeed(speed, now);
                boss.ActionGeneration++; boss.SwingGeneration = null;
                immunity = 1;
                CampaignBossHelpers.SetInvulnerable(player, id, boss, true);
                // A normal chase can wait behind an attack on the client. Give the return
                // to ArenaMiddle the same path and duration on both sides.
                boss.Walk.Cancel(now);
                double seconds = Distance(pos, center) / Math.Max(1, speed);
                player.Area.Buffs.Set(id, new(350, id, U68: Buff.Seconds(16 + seconds)));
                if (seconds > 0)
                {
                    boss.Walk.Slide(center.X, center.Y, seconds, now);
                    const uint run = 17; // BrineKingBody/rig.amd
                    await All(id, [.. MonsterNativeCombatCues.StartRigClipRecords(id, run, 1, pos, center),
                        InstanceProtocol.MoveTo(id, center.X, center.Y, (float)seconds,
                            InstanceProtocol.FollowTerrain)],
                        monster: true);
                }
                floodAt = now + seconds;
                floodStep = 0;
                Console.WriteLine($"[gateway] Brine King: flood {Phases.Completed + 1} at {Phases.NextPercent}% life");
            }
            if (Phases.Active)
            {
                if (floodStep == 0)
                {
                    if (now < floodAt || now < boss.Walk.ArrivesAt) return;
                    floodAt = now;
                    // The return to ArenaMiddle started the looping run clip. Replace it with siren_song before the
                    // cast: 6361's own clip covers it when the client plays it, and the run never loops in place.
                    const uint sirenSong = 18; // BrineKingBody/rig.amd
                    await All(id, MonsterNativeCombatCues.StartRigClipRecords(id, sirenSong, 1, center, playerAt),
                        monster: true);
                    await Cast(player, 6361, center, now);
                    await WaveState(runner, (byte)(2 + 4 * Phases.Completed));
                    // The siren_song clip has contact at 1.333s and an upheaval event at 4s.
                    nextStorm = now + 1.333;
                    nextOrb = now + 4;
                    floodStep = 1;
                }
                if (now >= floodAt + 3 && floodStep == 1)
                {
                    await Basic(player, "ChangeToStance2", now);
                    await WaveState(runner, (byte)(3 + 4 * Phases.Completed));
                    floodStep = 2;
                }
                if (now >= floodAt + 13)
                {
                    if (Phases.Completed < 2)
                    {
                        await WaveState(runner, (byte)(4 + 4 * Phases.Completed));
                        expandUntil = now + 3;
                    }
                    if (immunity is not null) player.Area.Buffs.Clear(id, 350, id);
                    immunity = null;
                    CampaignBossHelpers.SetInvulnerable(player, id, boss, false);
                    await Basic(player, "ChangeToStance1", now);
                    CampaignBossHelpers.MarkPhaseCompleted(runner.Instance, PhaseKey, Phases.Completed);
                    Phases.Finish();
                    CampaignBossHelpers.PublishBossBarProtection(area, id, boss, false);
                    floodAt = double.NaN;
                    floodStep = 0;
                    nextSlam = now + 1; nextRush = now + 8; nextCharge = now + 5;
                    nextUpheaval = now + 4; nextCleave = now + 2;
                    Console.WriteLine($"[gateway] Brine King: flood {Phases.Completed} finished, damage unlocked");
                }
                await Hazards(player, now);
                return;
            }
            if (expandUntil > 0 && now >= expandUntil)
            {
                await WaveState(runner, (byte)(Phases.Completed == 1 ? 5 : 9));
                expandUntil = 0;
            }
            await Hazards(player, now);
            if (rushUntil > now && now >= nextPulse)
            {
                nextPulse = now + 1;
                await Minion(player);
                var pulse = Attack(player, boss.Variety!, boss.Level, 6354);
                foreach (var peer in players.Where(p => !p.Closed && !p.LeavingArea).ToArray())
                    await HitArea(peer, pos, 24, pulse);
            }
            if (now < boss.BusyUntil || now < boss.FlinchUntil) return;
            if (!hasTarget) return;
            if (rushUntil <= now && Phases.Completed < 3 && now >= nextRush)
            {
                nextRush = now + 15; rushUntil = now + 5; Phases.DamageTakenPercent = 20;
                nextPulse = now + 0.333;
                await RushStance(player, now, true);
                return;
            }
            double distance = Distance(pos, playerAt);
            // Stand, then act (as MonsterPlanPhases' StandsToAct): every boss skill is bound in place
            // (skill_is_non_pathing), and the client's in-place action leaves a chase Move's pathing running, while
            // StopMovement only stops a MoveTo glide. A skill sent mid-walk played while the boss walked on. So a due
            // skill waits for the chase walk to end, with no new chase ordered in the meantime.
            bool walking = boss.Walk.Moving(now);
            if (rushUntil <= now && now >= nextCharge && distance is >= 18 and <= 65)
            {
                if (walking) return;
                nextCharge = now + 10;
                if (await Cast(player, 4365, playerAt, now) is { } generation)
                {
                    var attack = Attack(player, boss.Variety!, boss.Level, 4365);
                    boss.Walk.SetSpeed(speed * 2.2, now);
                    boss.Walk.Order(playerAt.X, playerAt.Y, now);
                    // The ACT maps the wind-up and landing to the one-second defensive clips.
                    double arrival = now + 1 + distance / Math.Max(1, speed * 2.2);
                    boss.BusyUntil = arrival + 1;
                    hits.Add(new(arrival, playerAt, 12, attack, generation));
                    return;
                }
            }
            if (rushUntil <= now && Phases.Completed > 0 && now >= nextUpheaval && distance is > 0 and <= 55)
            {
                if (walking) return;
                nextUpheaval = now + 6;
                if (await Cast(player, 6359, playerAt, now) is { } generation)
                    await Upheaval(player, pos, playerAt, now, 6359, generation);
                return;
            }
            if (rushUntil <= now && now >= nextCleave && distance <= 26)
            {
                if (walking) return;
                int effect = rightClaw ? 6761 : 6759;
                if (await Cast(player, effect, playerAt, now) is not { } generation) return;
                rightClaw = !rightClaw;
                nextCleave = now + 5;
                var attack = Attack(player, boss.Variety!, boss.Level, effect);
                // Both 2.5s clips sweep from 866 to 1066ms. Lock the arc to the windup direction.
                hits.Add(new(now + attack.Seconds * 0.966 / 2.5, playerAt, 26, attack, generation));
                return;
            }
            if (rushUntil <= now && now >= nextSlam && distance <= 48)
            {
                if (walking) return;
                nextSlam = now + 6;
                if (await Cast(player, 6668, playerAt, now) is not { } generation) return;
                var attack = Attack(player, boss.Variety!, boss.Level, 6668);
                hits.Add(new(now + attack.Seconds * 1.233 / 2, playerAt, 48, attack, generation));
                return;
            }
            if (distance <= boss.Variety!.AttackRange + 1)
            {
                if (walking) return;
                var attack = Attack(player, boss.Variety!, boss.Level, MeleeEffect);
                // A swing that would run past the Rush's end leaves the boss idling in place in its defensive stance
                // until the timer runs out. End the Rush now instead, so the exit clip follows the last swing.
                if (rushUntil > now && now + attack.Seconds + 0.2 + player.LockstepActionTail > rushUntil)
                {
                    await EndRush(player, now);
                    return;
                }
                if (await Cast(player, MeleeEffect, playerAt, now) is not { } generation) return;
                hits.Add(new(now + attack.Seconds * 0.5, playerAt, boss.Variety.AttackRange + 2, attack, generation));
            }
            else if (now >= nextChase)
            {
                nextChase = now + 0.75;
                boss.Walk.SetSpeed(rushUntil > now ? speed * RushSpeed : speed, now);
                double fraction = Math.Clamp((distance - boss.Variety.AttackRange + 1) / distance, 0, 1);
                var target = player.Layout.Validated(((int)Math.Round(pos.X + (playerAt.X - pos.X) * fraction), (int)Math.Round(pos.Y + (playerAt.Y - pos.Y) * fraction)));
                await Move(player, target);
            }
        }

        void SyncOriginStates(Player player)
        {
            if (boss.States is not null && player.Instance.World.MonsterOrigins.TryGetValue(id, out var origin))
                player.Instance.World.MonsterOrigins[id] = origin with
                    { Object = origin.Object with { StateMachine = OriginStates() } };
        }

        async Task EndRush(Player player, double now)
        {
            rushUntil = 0;
            Phases.DamageTakenPercent = 100;
            await RushStance(player, now, false);
            rushExitUntil = now + 1;
        }

        async Task RushStance(Player player, double now, bool active)
        {
            // The native 6354/6355 pair can toggle the ring backwards after Charge. Attach the
            // loop to the boss explicitly so an interrupted Rush also has a deterministic end.
            boss.Walk.Cancel(now);
            boss.Walk.SetSpeed(active ? speed * RushSpeed : speed, now);
            boss.BusyUntil = now + 1;
            boss.ActionGeneration++;
            await State(player, "tide_rush", active ? 1 : 0);
            await Basic(player, active ? "ChangeToStance2" : "ChangeToStance1", now);
            if (active)
            {
                var pos = boss.Walk.Position(now);
                rushRing = player.TakeObjectId();
                var ring = new EffectObject(pos.X, pos.Y, Art + "tidal_rush/tidal_rush.ao")
                    { Parent = id, AnimatedFlags = 9, AnimationId = 1 }; // rig.amd: end, loop, start
                await All(rushRing, InstanceEntities.CreateObject(rushRing, InstanceEntities.ObjectTypeHash(EffectObject.TypePath), ring.Blob()), create: true);
                await All(rushRing, InstanceProtocol.EnterWakeZone(rushRing));
            }
            else if (rushRing != 0)
            {
                await All(rushRing, [], remove: true);
                rushRing = 0;
            }
            Console.WriteLine($"[gateway] Brine King: Rush {(active ? "started" : "ended")}, phase {Phases.Completed}");
        }

        async Task<int?> Cast(Player player, int effect, (int X, int Y) target, double now)
        {
            var actor = CampaignBossHelpers.ActionActor(player);
            var attack = Attack(actor, boss.Variety!, boss.Level, effect);
            // Reset any prior BrineKingCharge speed boost and stop any active walk so non-pathing skills do not slide.
            boss.Walk.SetSpeed(rushUntil > now ? speed * RushSpeed : speed, now);
            bool wasMoving = now < boss.Walk.ArrivesAt;
            boss.Walk.Cancel(now);
            int generation = ++boss.ActionGeneration;
            boss.BusyUntil = now + attack.Seconds + 0.2 + actor.LockstepActionTail;
            // BrineKingCharge (4365, TargetTypes=[15]), Melee (406), and Cleaves (6759/6761) target the player entity.
            uint? targetObj = effect is 4365 or MeleeEffect or 6759 or 6761 ? player.Id : null;
            bool sent = await SendMonsterAction(actor, id, boss, generation, () =>
            {
                var cur = boss.Walk.Position(AreaTime(actor));
                // Native Upheaval picks a separate path on the client. Play its surfsup clip
                // and use the scheduled contact cells for both the warnings and the splashes.
                if (effect == 6359)
                    return [.. InstanceProtocol.StopMovement(id), .. MonsterNativeCombatCues.StartRigClip(id, 20, 1, cur, target)];
                ushort seq = NextMonsterMoveSequence(actor, boss);
                byte[] start = InstanceProtocol.ActionStarted(id, cur.X, cur.Y, target.X, target.Y,
                    Skill(effect), seq, actor.MonsterOrderFlags, targetObjectId: targetObj);
                byte[] end = InstanceProtocol.ActionEnded(id);
                return wasMoving
                    ? [.. InstanceProtocol.StopMovement(id), .. start, .. end]
                    : [.. start, .. end];
            }, $"[Brine King] skill {effect}, phase {Phases.Completed}");
            return sent ? generation : null;
        }

        async Task Move(Player player, (int X, int Y) target)
        {
            var actor = CampaignBossHelpers.ActionActor(player);
            int generation = ++boss.ActionGeneration;
            await SendMonsterAction(actor, id, boss, generation, () =>
            {
                var here = boss.Walk.Position(AreaTime(actor));
                if (actor.Connection.LockstepClient && !LockstepTakesMove(here, target)) return null;
                boss.Walk.Order(target.X, target.Y, AreaTime(actor));
                ushort seq = NextMonsterMoveSequence(actor, boss);
                return InstanceProtocol.ActionStarted(id, here.X, here.Y, target.X, target.Y, 0x2909, seq, actor.MonsterOrderFlags);
            }, "[Brine King] move");
        }

        async Task NessaIntro()
        {
            // NessaMermaidFightIntro1–7 are class variants. Each viewer of Emerge gets their own line.
            foreach (var peer in players)
            {
                if (peer.Closed || peer.LeavingArea || !peer.Connection.PlayerSent || peer.PlayerLife <= 0 || !Awake(peer)) continue;
                ushort line = Game.VisualClassRow(peer) switch
                {
                    0 => 1501, // Marauder
                    4 => 1502, // Duelist
                    6 => 1503, // Templar
                    5 => 1504, // Shadow
                    3 => 1505, // Ranger
                    1 => 1506, // Witch
                    2 => 1507, // Scion
                    _ => 0,
                };
                if (line != 0)
                    await Send(peer, InstanceNpcs.TextAudio(0, 205, line), $"[Brine King] Nessa NPCTextAudio {line}");
            }
        }

        async Task Basic(Player player, string action, double now, Player? viewer = null)
        {
            if (Game.SkillsFor(player).ActionSkillId(action) is not { } skill) return;
            var actor = CampaignBossHelpers.ActionActor(player);
            var at = boss.Walk.Position(now);
            var record = InstanceProtocol.ActionStartedNow(id, at.X, at.Y, at.X, at.Y, skill, actor.NextActionSequence(), 0x0800, id);
            bool? stance = action switch { "ChangeToStance2" => true, "ChangeToStance1" => false, _ => null };
            if (viewer is null)
            {
                if (stance is not { } next)
                {
                    await All(id, record, monster: true);
                    return;
                }
                stance2 = next;
                List<(Viewer Record, bool? Before)> marked = [];
                lock (viewers)
                    foreach (var p in players.Where(p => !p.Closed && !p.LeavingArea && Awake(p)))
                    {
                        var shown = ViewerOf(p);
                        marked.Add((shown, shown.Stance));
                        shown.Stance = next;
                    }
                // One broadcast through one sender: refused at its gate (the sender left or slept), no viewer got
                // it, so each takes back what it had and Bind resyncs it.
                if (await All(id, record, monster: true)) return;
                lock (viewers)
                    foreach (var (shown, before) in marked.Where(m => m.Record.Stance == next))
                        shown.Stance = before;
            }
            else
            {
                if (stance is { } next) lock (viewers) ViewerOf(viewer).Stance = next;
                await Private(viewer, () => SendWorldRecord(viewer, id, record, $"[Brine King] resync {action}"));
            }
        }

        async Task State(Player player, string name, int value)
        {
            if (boss.States is not { } states) return;
            boss.States = states.Set(name, value);
            if (player.Instance.World.MonsterOrigins.TryGetValue(id, out var origin))
                player.Instance.World.MonsterOrigins[id] = origin with
                    { Object = origin.Object with { StateMachine = OriginStates() } };
            int component = boss.Variety!.ComponentsOrBase.ToList().IndexOf("StateMachine");
            if (component < 0) return;
            // A stopped fight (module unload) still keeps the shared monster's state and origin right for the next
            // Fight; it only stops sending.
            if (stopped) return;
            // Only a client Bind has bound gets the change, each with its own view (ViewStates): one broadcast
            // would show the bar for a moment to whoever is outside the arena, and so would the full states to a
            // viewer whose bar Bind has not marked yet (the king has slept ever since that viewer joined, or the
            // king is a new object). That viewer gets the states with its create (MonsterOrigins) and Bind's sync.
            var current = boss.States;
            Player[] bound;
            lock (viewers) bound = [.. players.Where(p => viewers.TryGetValue(p, out var viewer) && viewer.Bound)];
            foreach (var p in bound.Where(p => !p.Closed && !p.LeavingArea && MonsterShown(p, id)))
                await Private(p, () => SendWorldRecord(p, id,
                    InstanceEntities.StateMachineUpdate(id, (byte)component, ViewStates(p, current)), null));
        }

        void RegisterWaveObject(Player player, uint id)
        {
            if (QuestObjectTypes.Find(Wave) is { } info)
                lock (player.QuestObjects)
                    player.QuestObjects[id] = (new Quests.ObjectRule(player.Layout.Id, Wave, null),
                        new(Wave, "", center.X, center.Y, 0, null, 0), info);
        }

        async Task WaveState(Player runner, byte state)
        {
            waveState = state;
            if (waveId == 0)
            {
                uint created = waveId = runner.TakeObjectId();
                // SendWorldCreate broadcasts once to every client currently in the instance. A refused create (the
                // runner left) reached nobody: the next WaveState creates the wall again, at its state then. The
                // create reads this call's id and state, not the fields a later call may change before its gate.
                if (!await SendWorldCreate(runner, created, () => InstanceEntities.CreateObject(created,
                    InstanceEntities.ObjectTypeHash(Wave), new QuestObject(center.X, center.Y,
                        ["Positioned", "BaseEvents", "Animated", "Transitionable"], TransitionState: state).Blob()),
                    $"[Brine King] tidal wall {state} at {center}", wake: true, awaitBirth: false))
                {
                    if (waveId == created) waveId = 0;
                    return;
                }
                foreach (var peer in players.Where(p => !p.Closed && !p.LeavingArea))
                {
                    RegisterWaveObject(peer, created);
                    lock (viewers) ViewerOf(peer).WaveShown = true;
                }
            }
            else await All(waveId, InstanceEntities.TransitionableUpdate(waveId, 3, state));
        }

        // Draw a chord through the aim point. A player beyond the tide must not send the
        // cascade out to sea. Leave one cell for rounding and avoid glancing the rim.
        static ((int X, int Y) Start, (int X, int Y) End) WavePath((int X, int Y) center,
            (int X, int Y) target, double opening, double angle)
        {
            double r = opening - 1;
            double dx = Math.Cos(angle), dy = Math.Sin(angle);
            double offset = (target.Y - center.Y) * dx - (target.X - center.X) * dy;
            offset = Math.Clamp(offset, -0.85 * r, 0.85 * r);
            double half = Math.Sqrt(r * r - offset * offset);
            (int X, int Y) Point(double along) =>
                (center.X + (int)Math.Round(along * dx - offset * dy),
                 center.Y + (int)Math.Round(along * dy + offset * dx));
            return (Point(-half), Point(half));
        }

        async Task Upheaval(Player player, (int X, int Y) from, (int X, int Y) target, double now, int effect, int? generation)
        {
            var stats = NativeMonsterSkillStats(Game.SkillsFor(player), effect, boss.Level);
            int count = stats?.GetValueOrDefault(Stat.UpheavalNumberOfSpikes) ?? 5;
            double span = (stats?.GetValueOrDefault(Stat.BaseSecondarySkillEffectDuration) ?? 2400) / 1000d;
            var attack = Attack(player, boss.Variety!, boss.Level, effect);
            double length = Math.Max(1, Distance(from, target));
            float facing = MathF.Atan2(target.X - from.X, from.Y - target.Y);
            var previous = from;
            double start = now;
            // These are impact points. Layout.Near deliberately offsets an already walkable cell.
            for (int step = 0; step < count; step++)
            {
                double progress = (double)step / Math.Max(1, count - 1);
                // The triggered cascade crosses the opening. The boss's own cast advances from his feet.
                double fraction = effect == 6360 ? progress : (step + 1) * 11 / length;
                var burst = ((int)Math.Round(from.X + (target.X - from.X) * fraction),
                    (int)Math.Round(from.Y + (target.Y - from.Y) * fraction));
                double at = now + 0.666 + span * progress;
                if (effect == 6359 && Distance(burst, center) > OpeningRadius(now)) continue;
                var leg = new WaterLeg(start, previous, facing);
                hits.Add(new(at, burst, 9, attack, generation, leg));
                if (start == now) await WarnWater(player, leg, burst, at - now);
                previous = burst;
                start = at;
            }
            // Keep the cast generation alive through its final burst.
            if (generation.HasValue) boss.BusyUntil = Math.Max(boss.BusyUntil, now + 0.666 + span);
        }

        async Task Hazards(Player player, double now)
        {
            int stage = Stage;
            if (stage == 0 || (Phases.Active && !FloodCast)) return;
            // Lightning falls during every flood (75%, 50%, 25%) and on through the last stage until the king dies
            // (user's retail read, 2026-12-23); water bolts fall from the first flood's cast until the second flood is
            // cast (stage 1).
            if ((Phases.Active || stage == 3) && now >= nextStorm)
            {
                nextStorm = now + StrikeInterval;
                // One strike at a random spot in the dry middle, never aimed at a player: its centre stays inside the
                // opening both while it warns and when it lands (the opening shrinks while the tide rises), while the
                // circle may reach over the water (user's retail read, 2026-12-23). One cell is left so the rounded
                // centre cell (up to 0.71 off) is still dry.
                double dry = Math.Min(OpeningRadius(now), OpeningRadius(now + StrikeWarning)) - 1;
                if (dry > 0)
                {
                    double angle = AreaRng(player).NextDouble() * Math.Tau;
                    double reach = dry * Math.Sqrt(AreaRng(player).NextDouble());
                    var at = ((int)Math.Round(center.X + Math.Cos(angle) * reach),
                        (int)Math.Round(center.Y + Math.Sin(angle) * reach));
                    await Effect(player, at, Art + "lightning_strike/buildup.ao", now + StrikeWarning);
                    hits.Add(new(now + StrikeWarning, at, StrikeRadius, Attack(player, boss.Variety!, boss.Level, 6361),
                        null));
                }
            }
            double opening = OpeningRadius(now);
            if (stage == 1 && now >= nextOrb)
            {
                nextOrb = now + 3;
                var path = WavePath(center, player.Walk.Position(now), opening, AreaRng(player).NextDouble() * Math.Tau);
                await Upheaval(player, path.Start, path.End, now, 6360, null);
            }
        }

        // The tide, per player, before the king's own steps: Step returns early while he walks back to the middle or
        // waits out a swing, and the water and a resurrection at the checkpoint must not wait for that.
        async Task Tide(double now)
        {
            if (now < nextWaveHit) return;
            nextWaveHit = now + 0.5;
            // No water before the first flood is cast (stage 0): the opening is the whole arena then.
            int stage = Stage;
            double opening = OpeningRadius(now);
            foreach (var peer in players.Where(p => !p.Closed && !p.LeavingArea).ToArray())
            {
                // The water fills the arena only, so a checkpoint elsewhere on the map stays dry, and a dead
                // player's tide ends at once instead of ticking on after the resurrection.
                double reach = Distance(peer.Walk.Position(now), center);
                await TideAt(peer, stage > 0 && peer.PlayerLife > 0 && reach > opening && reach <= ArenaBound, wallDps);
            }
        }

        double OpeningRadius(double now)
        {
            double open = 1 - 0.25 * Phases.Completed;
            if (FloodCast)
                open += (0.25 - open) * Math.Clamp((now - floodAt) / 3, 0, 1);
            else if (expandUntil > now)
                open = 0.25 + (open - 0.25) * (1 - (expandUntil - now) / 3);
            return radius * open;
        }

        // The indicator plays once. Start each leg at the last splash and glide for the
        // remaining time to contact so late ticks cannot push the warning past the hit.
        async Task WarnWater(Player player, WaterLeg leg, (int X, int Y) to, double duration)
        {
            leg.Indicator = await Effect(player, leg.From, Art + "surf_cascade_indicator/sc_indicator.ao", null, leg.Facing);
            if (leg.From != to)
                await All(leg.Indicator, InstanceProtocol.MoveTo(leg.Indicator, to.X, to.Y, (float)duration, InstanceProtocol.FollowTerrain));
        }

        async Task ClearHits()
        {
            foreach (var hit in hits)
                if (hit.Water is { Indicator: not 0 } water) await All(water.Indicator, [], remove: true);
            hits.Clear();
        }

        async Task LandHits(Player player, double now)
        {
            foreach (var hit in hits.Where(h => h.At <= now || h.Water is { } leg && leg.Start <= now).ToArray())
            {
                bool cancelled = hit.Generation is int generation && generation != boss.ActionGeneration;
                if (!cancelled && hit.At > now)
                {
                    if (hit.Water is { Indicator: 0 } leg) await WarnWater(player, leg, hit.Position, hit.At - now);
                    continue;
                }
                hits.Remove(hit);
                if (hit.Water is { Indicator: not 0 } water) await All(water.Indicator, [], remove: true);
                if (cancelled || hit.Generation.HasValue && MonsterActionFactor(boss, now) == 0) continue;
                string? art = hit.Attack.Effect switch
                {
                    6670 => "opening_animation/ground_slam/groundslam.ao",
                    6359 or 6360 => "surf_cascade/surf_cascade.ao",
                    6361 => "lightning_strike/lightning_strike.ao",
                    _ => null,
                };
                if (art != null) await Effect(player, hit.Position, Art + art, now + 1.5, hit.Water?.Facing);
                foreach (var peer in players.Where(p => !p.Closed && !p.LeavingArea).ToArray())
                    await HitArea(peer, hit.Position, hit.Radius, hit.Attack);
            }
        }

        async Task HitArea(Player player, (int X, int Y) centerPos, double hitRadius, MonsterAttack attack)
        {
            Game.MonsterHitOutcome? outcome = null;
            await SendWorldRecord(player, id, [], null, atGate: () =>
            {
                if (!CurrentGameWork || stopped || player.Closed || player.LeavingArea || player.Paused || InGracePeriod(player) || boss.Dead) return null;
                double now = Math.Max(ProjectileWorldTime(player), AreaTime(player));
                bool Inside((int X, int Y) at)
                {
                    var origin = boss.Walk.Position(now);
                    if (attack.Effect is 6759 or 6761 or 6668)
                    {
                        double reach = Distance(at, origin);
                        if (reach > hitRadius) return false;
                        double facing = Math.Atan2(centerPos.Y - origin.Y, centerPos.X - origin.X);
                        double angle = Math.Atan2(at.Y - origin.Y, at.X - origin.X) - facing;
                        // The two claw clips sweep outwards on opposite sides of the primary target.
                        double offset = attack.Effect switch { 6759 => 0.6, 6761 => -0.6, _ => 0 };
                        return reach <= 2 || Math.Cos(angle - offset) >= Math.Cos(attack.Effect == 6668 ? 0.48 : 1.05);
                    }
                    return Distance(at, centerPos) <= hitRadius
                        && (attack.Effect != MeleeEffect || Distance(at, origin) <= attack.Range + 2);
                }
                var stats = NativeMonsterSkillStats(Game.SkillsFor(player), attack.Effect ?? MeleeEffect, boss.Level);
                int penalty = stats?.GetValueOrDefault(Stat.MonsterPenaltyAgainstMinionsDamagePlusPctFinalVsPlayerMinions) ?? 0;
                var minionAttack = attack with { Damage = attack.Damage.Scale(1 + penalty / 100d) };
                foreach (var g in player.Golems.All.Values.Concat(player.Reservations.Fighters.Values).Concat(player.Summons.Fighters.Values).ToArray())
                    if (!g.Monster.Dead && Inside(g.Monster.Walk.Position(now)))
                        GolemTakeHitLocked(player, g, id, boss, minionAttack, now, area: true);
                if (player.PlayerLife == 0 || !Inside(player.Walk.Position(now))) return null;
                outcome = CommitMonsterHitLocked(player, id, boss, attack, now, player.Walk.Position(now), centerPos, false, player.NextActionSequence(), areaHit: attack.Effect != MeleeEffect);
                return outcome?.HitPacket;
            });
            if (outcome is not null)
            {
                await PresentMonsterHit(player, id, outcome);
                if (outcome.Damage > 0 && attack.SkillId is var skill && (skill == Skill(6759) || skill == Skill(6761)))
                    await AddPlayerDebuff(player, MaimedBuffRow, id, MaimStats, 4, endsOnDeath: true);
            }
        }

        async Task Minion(Player player)
        {
            var variety = Monsters.Find("Metadata/Monsters/BrineKing/BrineKingMinion_");
            if (variety is not { Supported: true }) return;
            if (player.Area.Monsters.Values.Count(m => m.SummonerId == id && !m.Dead && m.Life > 0) >= 20) return;
            var source = spawners.Count == 0 ? null : spawners[AreaRng(player).Next(spawners.Count)];
            var at = player.Layout.Near(source is null ? center : (source.X, source.Y));
            await SpawnMonster(player, variety, boss.Level, MonsterRarity.Normal, at.X, at.Y,
                instanceOwned: true,
                owned: (_, minion) => { minion.SummonerId = id; minion.NoRewards = true; minion.Aggro = true; },
                ownedCurrent: () => !stopped && !boss.Dead);
        }

        async Task<uint> Effect(Player player, (int X, int Y) at, string ao, double? expires, float? facing = null)
        {
            uint effect = player.TakeObjectId();
            var obj = new EffectObject(at.X, at.Y, ao)
            {
                Rotation = facing ?? 0,
                Flags0 = facing.HasValue ? EffectObject.FixedRotation : (byte)0,
            };
            await All(effect, InstanceEntities.CreateObject(effect, InstanceEntities.ObjectTypeHash(EffectObject.TypePath), obj.Blob()), create: true);
            await All(effect, InstanceProtocol.EnterWakeZone(effect));
            if (expires.HasValue) effects.Add((effect, expires.Value));
            return effect;
        }
        async Task Expire(double now)
        {
            foreach (var effect in effects.Where(e => e.Ends <= now).ToArray())
            {
                effects.Remove(effect);
                foreach (var player in players) lock (player.QuestObjects) player.QuestObjects.Remove(effect.Id);
                await All(effect.Id, [], remove: true);
            }
        }
        bool Awake(Player player)
        {
            return MonsterShown(player, id) && !MonsterAsleep(player, id);
        }
        // Whether the send was admitted: written or queued for its sender, not only past its still check.
        async Task<bool> All(uint target, byte[] bytes, bool monster = false, bool create = false, bool remove = false)
        {
            if (stopped) return false;
            if ((players.FirstOrDefault(p => !p.Closed && !p.LeavingArea && (!monster || Awake(p)) && p.PlayerLife > 0 && !p.Paused)
                ?? players.FirstOrDefault(p => !p.Closed && !p.LeavingArea && (!monster || Awake(p))))
                is not { } player) return false;
            // Send encrypts in place: every recipient needs its own plaintext, including wave/effect broadcasts.
            bool Current() => !stopped && !player.Closed && !player.LeavingArea && (!monster || Awake(player));
            if (create) return await SendWorldCreate(player, target, [.. bytes], still: Current);
            if (remove) return await TrySendWorldRemoval(player, target, still: Current);
            // The record overload that reports admission (the byte[] one returns no result).
            return await SendWorldRecord(player, target, () => [.. bytes], null, still: Current);
        }
        async Task<bool> All(uint target, byte[][] records, bool monster = false)
        {
            if (stopped) return false;
            if ((players.FirstOrDefault(p => !p.Closed && !p.LeavingArea && (!monster || Awake(p))
                && p.PlayerLife > 0 && !p.Paused)
                ?? players.FirstOrDefault(p => !p.Closed && !p.LeavingArea && (!monster || Awake(p))))
                is not { } player) return false;
            bool Current() => !stopped && !player.Closed && !player.LeavingArea && (!monster || Awake(player));
            return await SendWorldRecordsResult(player, target, () => [.. records.Select(r => (byte[])[.. r])],
                null, still: Current);
        }
        public void Stop()
        {
            stopped = true;
            Phases.DamageTakenPercent = 100;
            CampaignBossHelpers.ClearInvulnerableOnUnload(area, id, boss, 350);
            CampaignBossHelpers.ClearBossBarProtection(area, id);
            if (players.FirstOrDefault() is { } player)
                boss.Walk.SetSpeed(speed, AreaTime(player));
        }
        static double Distance((int X, int Y) a, (int X, int Y) b) => Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2));
    }
}
