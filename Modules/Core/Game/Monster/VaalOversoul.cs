using System.Text.Json;
using System.Collections.Concurrent;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;
using static Program;

/// <summary>The Act 2 Oversoul and Atziri's twin Vessels share the three-arm rig.</summary>
// The boss, its area and its two instance flags are in VaalOversoul.Table.cs.
public static partial class VaalOversoul
{
    internal const double LaserContactFraction = .499 / 2.666;
    public const int Slam = 1118, Summon = 1122, Laser = 1125, Travel = 1130, Ice = 1132, Cold = 1135, Rocks = 1137, RockHit = 1139;
    static readonly int[] Effects = [Rocks, Ice, Travel, Slam, Summon, Laser, RockHit, Cold];
    // Same arm slots as Effects. The meat arm rains ice, the claw fires Ball Lightning.
    const int VesselStorm = 1419, VesselSpray = 2489, VesselTravel = 1131, VesselSlam = 1121, VesselSummon = 1123, VesselLaser = 1128;
    static readonly int[] VesselEffects = [VesselStorm, VesselSpray, VesselTravel, VesselSlam, VesselSummon, VesselLaser];
    static bool Vessel(MonsterCatalog.Variety? v) => v?.Row == 3438;
    static int[] Rows(MonsterCatalog.Variety? v) => Vessel(v) ? VesselEffects : Effects;
    const string Art = "Metadata/Effects/Spells/monsters_effects/act2/inca_boss/";
    static readonly Store<InstanceState, Arena> Fights = new();
    sealed class Arena
    {
        public readonly SemaphoreSlim Gate = new(1);
        public readonly Dictionary<uint, Fight> Fights = [];
    }
    static readonly Store<Player, GroundExposure> Exposures = new();
    static readonly RuleTable<SkillCatalog, ConcurrentDictionary<(int Effect, int Level), IReadOnlyDictionary<uint, int>>> SkillStats = new();
    sealed class GroundExposure { public double Dps; }
    public static bool IsBoss(MonsterCatalog.Variety? v) => v?.Id == Boss || Vessel(v);
    // The controller schedules the rig's actions by their Act 2 effects. Only the rows
    // bound to those slots and the storm and spray payloads differ between the rigs.
    static ushort Skill(int effect) => (ushort)(0x4000 + Array.IndexOf(Effects, effect));
    public static int Level(SkillCatalog catalog, int effect, int monsterLevel) => catalog.MaxLevelAt(effect, monsterLevel);
    static int Duration(Player player, int row, int level) =>
        Stat(player, row, level, global::Stat.BaseSkillEffectDuration);
    public static int Stat(Player player, int effect, int level, uint name)
    {
        var catalog = Game.SkillsFor(player);
        var values = SkillStats.GetValue(catalog, _ => new()).GetOrAdd((effect, level), pair =>
            catalog.EffectStats(pair.Effect, Level(catalog, pair.Effect, pair.Level)).ToDictionary(p => p.Item1, p => p.Item2));
        return name is var key ? values.GetValueOrDefault(key) : 0;
    }
    internal static MonsterAttack Attack(Player player, MonsterCatalog.Variety v, byte level, int effect)
    {
        var catalog = Game.SkillsFor(player);
        int row = Vessel(v) ? VesselEffects[Array.IndexOf(Effects, effect)] : effect;
        int skillLevel = Level(catalog, row, level);
        var damage = catalog.HitDamage(row, skillLevel);
        if (effect == Slam)
        {
            var (min, max) = Monsters.BaseDamage(v, level) ?? (1, 1);
            damage = DamagePacket.Of(DamageType.Physical, min, max)
                .Scale(Math.Max(0, 1 + Stat(player, row, level, global::Stat.ActiveSkillDamagePlusPctFinal) / 100d));
            if (row == VesselSlam) damage = damage.Scale(catalog.DamageCoefficients(row, skillLevel).Base / 10000d);
            var physical = damage[DamageType.Physical];
            damage = DamagePacket.Of(DamageType.Physical, physical.Min / 2, physical.Max / 2)
                .Add(DamageType.Fire, physical.Scale(.5));
        }
        double seconds = Math.Max(.1, catalog.CastTimeMs(row) / 1000d);
        if (effect is Summon or Laser)
            seconds /= 1 + Stat(player, row, level, global::Stat.ActiveSkillCastSpeedPlusPctFinal) / 100d;
        return new(Skill(effect), seconds, 105, row is Travel or VesselTravel or Ice ? DamagePacket.Empty : damage)
        {
            Spell = true, Scripted = true, Effect = row,
            Ailments = IncomingAilmentSettings(name => Stat(player, row, level, name)),
        };
    }
    public static IReadOnlyList<GrantedSkill>? SkillsFor(Player player, MonsterCatalog.Variety v, byte level,
        SpawnedMonster? monster = null)
    {
        if (!IsBoss(v)) return null;
        var catalog = Game.SkillsFor(player);
        return [.. Rows(v).Select((row, index) =>
        {
            int effect = Effects[index];
            var attack = Attack(player, v, level, effect);
            var stats = (monster is null ? attack : Scale(monster, attack)).SkillStats().ToList();
            // The controller aims each of the three shots separately; the geometry must not repeat each shot again.
            if (effect == Laser) stats.Add((global::Stat.SkillRepeatCount, 0));
            // IncaBossTravel reads the final skill duration when it hides the model underground.
            if (effect == Travel || row is VesselStorm or VesselSpray)
                stats.Add((global::Stat.SkillEffectDuration, Duration(player, row, level)));
            if (row == VesselStorm)
                stats.Add((global::Stat.FireStormFireballDelayMs, Stat(player, row, level, global::Stat.FireStormFireballDelayMs)));
            return catalog.FindByRow(Skill(effect), row, Level(catalog, row, level), Game.WithBehaviourVariation(player, row, stats));
        }).OfType<GrantedSkill>()];
    }
    static MonsterAttack Scale(SpawnedMonster m, MonsterAttack attack) => !Vessel(m.Variety) ? attack : attack with
    {
        Seconds = m.Effects.CastSeconds(attack.Seconds), Damage = m.Effects.Hit(attack.Damage, m.Level),
    };
    public static bool CannotCrit(SpawnedMonster m, MonsterAttack attack) => IsBoss(m.Variety) && attack.SkillId == Skill(Slam);

    public static async Task Tick(Player player)
    {
        if (player.Layout.Id is not (Area or "MapAtziri1" or "MapAtziri2")
            || !player.Connection.PlayerSent || player.Closed || player.LeavingArea) return;
        var arena = Fights.GetValue(player.Instance, _ => new());
        await arena.Gate.WaitAsync();
        try
        {
            // Each altar wakes separately. Once the instance has its actors, no recurring
            // scan of the map's monsters is needed. Stepping can itself add summons.
            var fights = arena.Fights;
            bool twins = player.Layout.Id != Area;
            if (fights.Count < (twins ? 2 : 1))
                foreach (var (id, monster) in player.Area.Monsters)
                    if ((twins ? Vessel(monster.Variety) : monster.Variety?.Id == Boss) && !fights.ContainsKey(id))
                        fights.Add(id, new Fight(id, monster, player));
            bool runner = IsMonsterRunner(player);
            bool lostTwin = twins && fights.Values.Any(static fight => fight.Dead);
            foreach (var fight in fights.Values)
            {
                await fight.Bind(player);
                if (runner) await fight.Step(player, AreaTime(player), lostTwin);
            }
        }
        finally { arena.Gate.Release(); }
    }
    public static Task Leaving(Player player) { ClearExposure(player); return Task.CompletedTask; }
    static void ClearExposure(Player player)
    {
        if (!Exposures.TryGetValue(player, out var exposure)) return;
        player.Degens[exposure] = 0; exposure.Dps = 0;
    }
    public static IDisposable CleanupOnUnload() => new Cleanup();
    sealed class Cleanup : IDisposable
    {
        public void Dispose()
        {
            foreach (var pair in Fights)
                foreach (var fight in pair.Value.Fights.Values) fight.Stop(pair.Key);
            foreach (var pair in Exposures) ClearExposure(pair.Key);
        }
    }

    sealed class Fight
    {
        readonly uint id;
        readonly SpawnedMonster boss;
        readonly bool vessel;
        readonly int summonLimit;
        bool enraged;
        // Keep the active phase on Game reload. The original area clock and monster survive.
        sealed record VesselPhase(int X, int Y, int Stance, bool Rising, double? Ready, double? Summon,
            bool Underground, double Surface, int ToX, int ToY);
        string PhaseKey => $"VaalVessel.{id}";
        public bool Dead => boss.Dead || boss.Life == 0;
        string Label => vessel ? $"Vessel 0x{id:x}" : "Vaal Oversoul";
        MonsterAttack Move(Player p, int role) => Scale(boss, Attack(p, boss.Variety!, boss.Level, role));
        readonly (int X, int Y) centre;
        readonly List<Player> players = [];
        readonly HashSet<Player> bound = [];
        readonly List<(uint Id, double Ends)> effects = [];
        readonly List<(double At, int Generation, int Kind, (int X, int Y) Aim, int Index)> events = [];
        readonly List<(double At, (int X, int Y) Aim, int Effect, double Radius, int? Generation)> hits = [];
        readonly List<(uint Id, (int X, int Y) At, double Ends)> cold = [];
        readonly Dictionary<uint, double> minionDotCarry = [];
        double readyAt, surfaceAt, nextSummon, nextGround, nextChaseAt;
        double lastTick;
        int stance = 1, pending, laserLeft;
        bool rising, burrowing, stopped, dead, exitOpened;
        (int X, int Y) destination;
        public Fight(uint objectId, SpawnedMonster monster, Player player)
        {
            (id, boss) = (objectId, monster);
            vessel = Vessel(boss.Variety);
            summonLimit = vessel ? Stat(player, VesselSummon, boss.Level, global::Stat.NumberOfIncaMinionsAllowed) : 8;
            centre = boss.Walk.Position(AreaTime(player));
            rising = boss.EntranceGrace;
            readyAt = rising ? double.NaN : AreaTime(player);
            nextSummon = readyAt;
            lastTick = AreaTime(player);
            if (!vessel) return;
            enraged = boss.TemporaryStats.ContainsKey(EnrageKey);
            if (player.Instance.ContentState.TryRemove(PhaseKey, out var text)
                && JsonSerializer.Deserialize<VesselPhase>(text) is { } phase)
            {
                centre = (phase.X, phase.Y);
                stance = phase.Stance;
                rising = phase.Rising;
                readyAt = phase.Ready ?? double.NaN;
                nextSummon = phase.Summon ?? double.NaN;
                burrowing = phase.Underground;
                surfaceAt = phase.Surface;
                destination = (phase.ToX, phase.ToY);
                boss.EntranceGrace = rising || burrowing;
            }
        }
        bool Awake(Player c) { return MonsterShown(c, id) && !MonsterAsleep(c, id); }
        public async Task Bind(Player player)
        {
            players.RemoveAll(p => p.Closed || p.LeavingArea);
            bound.RemoveWhere(p => p.Closed || p.LeavingArea || !Awake(p));
            if (!players.Contains(player)) players.Add(player);
            if (boss.Dead || !Awake(player) || !bound.Add(player)) return;
            // What this player's own view of the fight needs is written to that player alone, as a world record of the
            // boss (0x02bc is not an EntityMessage, so a raw send would overtake the frame's queued records).
            var previousView = Program.ViewOf.Value;
            Program.ViewOf.Value = player;
            try
            {
                await SendWorldRecord(player, id, InstanceEntities.PlayerSkillsChange(id, SkillsFor(player, boss.Variety!, boss.Level, boss)!,
                    boss.Attack is { } attack && (uint)(attack.SkillId - 0x4000) >= Rows(boss.Variety).Length ? [attack.SkillId] : []), "[Vaal Oversoul] native skill list");
                if (!rising) await SendWorldRecord(player, id,
                    InstanceEntities.TransitionableUpdate(id, TransitionIndex(), 2), "[Vaal Oversoul] targetable actor");
                if (!burrowing || vessel) await SendWorldRecord(player, id, ModelScale(burrowing ? 0 : 1), $"[{Label}] model scale");
                if (vessel && stance != 1)
                    await SendWorldRecord(player, id, InstanceProtocol.SetStance(id, (byte)(stance - 1),
                        InstanceProtocol.WorldOrderKey(id), 0xa001), $"[{Label}] restore stance {stance}");
            }
            finally { Program.ViewOf.Value = previousView; }
        }
        // vaal_twin_enrage (BuffDefinitions 307) names the stats. [ESTIMATE] magnitudes and altar reach.
        const string EnrageKey = "vaal_twin_enrage";
        static readonly IReadOnlyDictionary<uint, int> Enrage = new Dictionary<uint, int>
        {
            [global::Stat.AttackSpeedPlusPct] = 100, [global::Stat.BaseCastSpeedPlusPct] = 100,
            [global::Stat.DamagePlusPct] = 50, [global::Stat.BaseMovementVelocityPlusPct] = 100,
        };

        public async Task Step(Player runner, double now, bool lostTwin)
        {
            if (stopped || !CurrentGameWork || dead && (vessel || exitOpened)) return;
            if (runner.Paused)
            {
                bool anyUnpaused = false;
                foreach (var p in players)
                    if (!p.Closed && !p.LeavingArea && !p.Paused && p.PlayerLife > 0) { anyUnpaused = true; break; }
                if (!anyUnpaused) return;
            }
            if (!rising && !burrowing && boss.BusyUntil > lastTick)
            {
                double shift = Math.Max(0, now - lastTick) * (1 - MonsterActionFactor(boss, now));
                boss.ExtendBusy(boss.BusyUntil + shift);
                for (int i = 0; i < events.Count; i++)
                    if (events[i].Generation == boss.ActionGeneration) events[i] = events[i] with { At = events[i].At + shift };
                for (int i = 0; i < hits.Count; i++)
                    if (hits[i].Generation == boss.ActionGeneration) hits[i] = hits[i] with { At = hits[i].At + shift };
            }
            lastTick = now;
            await Expire(now);
            if (Dead)
            {
                if (!dead)
                {
                    dead = true; events.Clear(); hits.Clear(); cold.Clear();
                    if (enraged) runner.Area.Buffs.Clear(id, 307, id);
                    readyAt = now + 20; // All three native death clips last 20 seconds.
                    foreach (var p in players) ClearExposure(p);
                    foreach (var fx in effects.ToArray()) await All(InstanceProtocol.RemoveObject(fx.Id));
                    effects.Clear();
                }
                if (!vessel && !exitOpened && now >= readyAt)
                {
                    exitOpened = true;
                    runner.Instance.SetState(Defeated);
                    foreach (var p in players.Where(p => !p.Closed && !p.LeavingArea))
                    {
                        ClearExposure(p);
                        await UpdateQuestObjectStates(p, [Defeated]);
                        await UpdateShownTransitions(p, "Vaal Oversoul defeated in this instance");
                    }
                    Console.WriteLine("[gateway] Vaal Oversoul: death sequence finished");
                }
                return;
            }
            if (vessel && lostTwin && !enraged)
            {
                enraged = true;
                boss.SetTemporaryStats(EnrageKey, Enrage);
                boss.RebuildStats();
                runner.Area.Buffs.Set(id, new(307, id));
                await All(InstanceEntities.PlayerSkillsChange(id, SkillsFor(runner, boss.Variety!, boss.Level, boss)!, []), true);
                Console.WriteLine($"[gateway] {Label}: twin slain, enraged");
            }
            if (rising && double.IsNaN(readyAt))
            {
                // Vessel altars are woken by any living awake player in the arena, not only one inside 60 of the
                // fixed altar point; the plain Oversoul can use its living action actor.
                Player? opener = null;
                double openerDist = double.PositiveInfinity;
                foreach (var p in players)
                {
                    if (p.Closed || p.LeavingArea || p.PlayerLife == 0 || p.Paused || InGracePeriod(p) || !Awake(p)) continue;
                    double d = Distance(centre, p.Walk.Position(now));
                    if (d < openerDist) { openerDist = d; opener = p; }
                }
                if (vessel)
                {
                    if (opener is null) return;
                }
                else if (opener is null)
                    opener = CampaignBossHelpers.ActionActor(runner);
                if (opener is null || opener.PlayerLife == 0) return;
                await Basic(opener, 0x0101, now, 27);
                readyAt = now + 27;
                Console.WriteLine($"[gateway] {Label}: 27 s awakening");
            }
            var actionActor = CampaignBossHelpers.ActionActor(runner);
            await Events(actionActor, now);
            await LandHits(actionActor, now);
            await Ground(now);
            if (rising)
            {
                if (now < readyAt) return;
                rising = false; boss.EntranceGrace = false; nextSummon = now;
                await All(ModelScale(), true);
                UpdateOriginTransition(runner, 2);
                await All(InstanceEntities.TransitionableUpdate(id, TransitionIndex(), 2), true);
                Console.WriteLine($"[gateway] {Label}: awakened, damage enabled");
            }
            if (burrowing)
            {
                if (now < surfaceAt) return;
                burrowing = false;
                if (vessel) boss.EntranceGrace = false;
                boss.Walk.Teleport(destination.X, destination.Y, now);
                await All(InstanceProtocol.Teleport(id, destination.X, destination.Y, worldZ: InstanceProtocol.FollowTerrainZ), true);
                await All(ModelScale(), true);
                readyAt = now + .8;
                Console.WriteLine($"[gateway] {Label}: re-emerged at {destination}");
            }
            if (now < readyAt || now < boss.BusyUntil || now < boss.FlinchUntil || MonsterActionFactor(boss, now) == 0) return;
            if (vessel)
            {
                bool anyAi = false;
                foreach (var p in players)
                    if (!p.Closed && !p.LeavingArea && p.PlayerLife > 0 && p.AiEnabled) { anyAi = true; break; }
                if (!anyAi) return;
            }
            boss.EntranceGrace = false;
            var pos = boss.Walk.Position(now);
            var target = players.Where(p => !p.Closed && !p.LeavingArea && p.PlayerLife > 0 && !p.Paused && p.AiEnabled && !InGracePeriod(p) && Awake(p))
                .MinBy(p => Distance(pos, p.Walk.Position(now)));
            if (target is null) return;
            boss.Target = target; boss.Aggro = true;
            if (!boss.BossBarShown)
            {
                boss.BossBarShown = true;
                await ShowBossLifeBar(id, boss, target);
            }
            var targetPos = target.Walk.Position(now);
            if (Distance(pos, targetPos) > 60 && now >= nextChaseAt)
            {
                nextChaseAt = now + 0.8;
                if (await Act6To8Driver.MoveToward(runner, id, boss, targetPos, now, stopRange: 24, requireArrival: true))
                {
                    readyAt = now + 0.55;
                    return;
                }
            }
            if (pending != 0) { int effect = pending; pending = 0; if (effect == Laser) laserLeft = 2; await Cast(target, effect, now); return; }
            if (laserLeft > 0) { laserLeft--; await Cast(target, Laser, now); return; }
            int minions;
            minions = runner.Area.Monsters.Values.Count(m => m.SummonerId == id && !m.Dead && m.Life > 0);
            int selected;
            if (now >= nextSummon && minions < summonLimit) selected = Summon;
            else
            {
                int roll = AreaRng(runner).Next(100);
                selected = Distance(pos, target.Walk.Position(now)) < 20 && roll < 40 ? Slam : roll < 55 ? Laser : roll < 78 ? Ice : Rocks;
            }
            int required = selected == Summon ? 1 : selected is Slam or Rocks ? 2 : 3;
            if (stance != required)
            {
                stance = required; pending = selected;
                await Basic(target, (ushort)(required == 1 ? 5831 : required == 2 ? 5828 : 5829), now, 1.133);
                return;
            }
            if (selected == Laser) laserLeft = 2;
            await Cast(target, selected, now);
        }
        async Task Basic(Player c, ushort skill, double now, double seconds)
        {
            var actor = CampaignBossHelpers.ActionActor(c);
            int generation;
            generation = ++boss.ActionGeneration; boss.SwingGeneration = null; boss.BusyUntil = now + seconds + actor.LockstepActionTail;
            ushort seq = NextMonsterMoveSequence(actor, boss);
            await SendMonsterAction(actor, id, boss, generation, () =>
            { var p = boss.Walk.Position(AreaTime(actor)); return [.. InstanceProtocol.ActionStarted(id, p.X, p.Y, p.X, p.Y, skill, seq, actor.MonsterOrderFlags), .. InstanceProtocol.ActionEnded(id)]; },
                $"[{Label}] basic 0x{skill:x4}, stance {stance}");
        }
        async Task Cast(Player c, int effect, double now, (int X, int Y)? overrideAim = null)
        {
            var actor = CampaignBossHelpers.ActionActor(c);
            var attack = Move(actor, effect);
            var pos = boss.Walk.Position(now); var aim = overrideAim ?? c.Walk.Position(now);
            int generation;
            generation = ++boss.ActionGeneration; boss.BusyUntil = now + attack.Seconds + .2 + actor.LockstepActionTail; boss.SwingGeneration = null;
            ushort sequence = NextMonsterMoveSequence(actor, boss);
            await SendMonsterAction(actor, id, boss, generation, () =>
                [.. InstanceProtocol.ActionStarted(id, pos.X, pos.Y, aim.X, aim.Y, Skill(effect), sequence, actor.MonsterOrderFlags), .. InstanceProtocol.ActionEnded(id)],
                $"[{Label}] {Game.SkillsFor(actor).EffectId(attack.Effect!.Value)}, stance {stance}, {attack.Seconds:0.000} s");
            if (effect != Travel) await All(ModelScale(), true);
            if (effect == Laser)
                events.Add((now + attack.Seconds * LaserContactFraction, generation, Laser, aim, 0));
            else if (effect == Slam)
            {
                double d = Math.Max(1, Distance(pos, aim));
                var hit = ((int)Math.Round(pos.X + (aim.X - pos.X) / d * 8), (int)Math.Round(pos.Y + (aim.Y - pos.Y) / d * 8));
                hits.Add((now + attack.Seconds * 1.699 / 2.666, hit, Slam, 12, generation));
            }
            else if (effect is Summon or Ice)
            {
                double[] contacts = effect == Summon ? [.633,1.633,2.599,3.533,4.599,5.699,6.766,7.666] : [.466,.966,1.566,2.099,2.733,3.233,3.832,4.466];
                for (int i = 0; i < contacts.Length; i++) events.Add((now + contacts[i] / (effect == Summon ? 9.333 : 6.666) * attack.Seconds, generation, effect, aim, i));
                if (effect == Summon) { nextSummon = now + 20; boss.BusyUntil = now + attack.Seconds + .5; events.Add((now + attack.Seconds + .25, generation, Travel, aim, 0)); }
            }
            else if (effect == Rocks && vessel)
            {
                int duration = Duration(c, VesselStorm, boss.Level);
                int interval = Stat(c, VesselStorm, boss.Level, global::Stat.FireStormFireballDelayMs);
                if (interval <= 0 || duration <= 0) return;
                // IncaBossIcestorm has a spread modifier but no radii. [ESTIMATE] use Icestorm's
                // 22-cell placement area and 16-cell impact (GrantedEffectStatSets 5046).
                double spread = 22 * Math.Sqrt(1 + Stat(c, VesselStorm, boss.Level, global::Stat.FirestormBaseAreaOfEffectPlusPct) / 100d);
                var storm = new SkillCatalog.StormInfo(duration, interval, spread, attack.Damage);
                foreach (var fall in StormFalls(storm, now + attack.Seconds * .3 / 4, aim, id, sequence))
                    hits.Add((fall.At, fall.Cell, Rocks, 16, null));
            }
            else if (effect == Rocks)
            {
                events.Add((now + .3, generation, Rocks, aim, 0));
            }
        }
        async Task Events(Player c, double now)
        {
            foreach (var ev in events.Where(e => e.At <= now).ToArray())
            {
                events.Remove(ev);
                if (ev.Generation >= 0 && (ev.Generation != boss.ActionGeneration || MonsterActionFactor(boss, now) == 0)) continue;
                var pos = boss.Walk.Position(now);
                if (ev.Kind == Laser)
                {
                    // The native laser geometry draws the beam. Its hit tests the captured line, not the later cursor.
                    double distance = Math.Max(1, Distance(pos, ev.Aim));
                    var end = ((int)Math.Round(pos.X + (ev.Aim.X - pos.X) / distance * 105),
                        (int)Math.Round(pos.Y + (ev.Aim.Y - pos.Y) / distance * 105));
                    foreach (var p in players.Where(p => !p.Closed && !p.LeavingArea))
                        await Hit(p, Move(c, Laser), pos, end, 3, line: true);
                }
                else if (ev.Kind == Rocks)
                {
                    double duration = Math.Max(1, Stat(c, Rocks, boss.Level, global::Stat.BaseSkillEffectDuration) / 1000d);
                    for (int i = 0; i < duration / .2; i++) events.Add((now + i * .2, -1, RockHit, ev.Aim, i));
                }
                else if (ev.Kind == RockHit)
                {
                    double angle = AreaRng(c).NextDouble() * Math.Tau, range = 42 * Math.Sqrt(AreaRng(c).NextDouble());
                    var at = ((int)Math.Round(centre.X + Math.Cos(angle) * range), (int)Math.Round(centre.Y + Math.Sin(angle) * range));
                    await Effect(c, at, Art + $"rock_fall/rockdrop_0{1 + ev.Index % 4}.ao", now + 2, 0);
                    hits.Add((now + 1.26, at, RockHit, Math.Max(1, Stat(c, RockHit, boss.Level, global::Stat.ActiveSkillBaseAreaOfEffectRadius)), null));
                }
                else if (ev.Kind is Summon or Ice)
                {
                    double angle = Math.Atan2(ev.Aim.Y - pos.Y, ev.Aim.X - pos.X) + (ev.Index - 3.5) * .20;
                    if (vessel && ev.Kind == Ice)
                    {
                        var attack = Move(c, Ice);
                        if (MonsterBallLightningArt(VesselSpray) is { } art && Game.SkillsFor(c).Projectile(art) is { } row)
                        {
                            var ball = new SkillCatalog.MonsterProjectileInfo(row.Id, row.Speed, false, 2);
                            var aim = ((int)Math.Round(pos.X + Math.Cos(angle) * 105), (int)Math.Round(pos.Y + Math.Sin(angle) * 105));
                            LaunchMonsterProjectile(c, id, boss, attack with { Ranged = true, Projectile = ball },
                                ball, ev.Generation, aim, sequence: c.NextActionSequence());
                        }
                        continue;
                    }
                    var at = Floor(c, ((int)Math.Round(pos.X + Math.Cos(angle) * 24), (int)Math.Round(pos.Y + Math.Sin(angle) * 24)));
                    double flight = Distance(pos, at) / (750 / WorldUnits.PerCell);
                    uint fx = await Effect(c, pos, Art + (ev.Kind == Summon ? "summon_monster_proj.ao" : "iceshoot.ao"), now + flight, ev.Kind == Summon ? 0u : 1u);
                    await All(InstanceProtocol.MoveTo(fx, at.X, at.Y, (float)flight, InstanceProtocol.FollowTerrain));
                    events.Add((now + flight, -1, ev.Kind == Summon ? -Summon : -Ice, at, ev.Index));
                }
                else if (ev.Kind == -Summon)
                {
                    await Effect(c, ev.Aim, Art + "summon_monster_proj.ao", now + 2, 1);
                    int living; living = c.Area.Monsters.Values.Count(m => m.SummonerId == id && !m.Dead && m.Life > 0);
                    if (living >= summonLimit) continue;
                    string kind = (vessel, ev.Index % 2) switch
                    {
                        (true, 0) => "Metadata/Monsters/incaminion/FragmentMultipleProjectileAtziri",
                        (true, _) => "Metadata/Monsters/Snake/SnakeMeleeIncaAtziri",
                        (false, 0) => "Metadata/Monsters/incaminion/ShadowBossMinion",
                        _ => "Metadata/Monsters/Skeletons/SkeletonMeleeKnightElementalSummoned",
                    };
                    if (Monsters.Find(kind) is not { Supported: true } v) continue;
                    await SpawnMonster(c, v, boss.Level, MonsterRarity.Normal, ev.Aim.X, ev.Aim.Y,
                        owned: (_, m) => m.SummonerId = id);
                }
                else if (ev.Kind == -Ice)
                {
                    await Effect(c, ev.Aim, Art + "iceshoot.ao", now + 2, 0);
                    double seconds = Math.Max(1, Stat(c, Cold, boss.Level, global::Stat.BaseSkillEffectDuration) / 1000d);
                    uint fx = await Effect(c, ev.Aim, "Metadata/Effects/Spells/cold_snap_02/grd_fx.ao", now + seconds, 0, .5f);
                    cold.Add((fx, ev.Aim, now + seconds));
                }
                else if (ev.Kind == Travel)
                {
                    if (stance != 1) { stance = 1; await Basic(c, 5831, now, 1.133); readyAt = now + 1.25; events.Add((now + 1.2, boss.ActionGeneration, Travel, ev.Aim, 0)); continue; }
                    boss.EntranceGrace = true; burrowing = true;
                    double angle = AreaRng(c).NextDouble() * Math.Tau;
                    destination = Floor(c, ((int)Math.Round(centre.X + Math.Cos(angle) * 18), (int)Math.Round(centre.Y + Math.Sin(angle) * 18)));
                    surfaceAt = now + Duration(c, vessel ? VesselTravel : Travel, boss.Level) / 1000d;
                    await Cast(c, Travel, now, destination);
                    boss.BusyUntil = surfaceAt; readyAt = surfaceAt;
                    Console.WriteLine($"[gateway] {Label}: submerged until {surfaceAt:0.000}, destination {destination}");
                }
            }
        }
        async Task LandHits(Player c, double now)
        {
            foreach (var hit in hits.Where(h => h.At <= now).ToArray())
            {
                hits.Remove(hit);
                if (hit.Generation is int generation && (generation != boss.ActionGeneration || MonsterActionFactor(boss, now) == 0)) continue;
                if (vessel && hit.Effect == Rocks)
                {
                    double ice = Stat(c, VesselStorm, boss.Level, global::Stat.FirestormDropGroundIceDurationMs) / 1000d;
                    cold.Add((0, hit.Aim, hit.At + ice));
                }
                var attack = Move(c, hit.Effect);
                foreach (var p in players.Where(p => !p.Closed && !p.LeavingArea))
                    await Hit(p, attack, hit.Aim, hit.Aim, hit.Radius);
            }
        }
        async Task Hit(Player p, MonsterAttack attack, (int X, int Y) from, (int X, int Y) to, double radius, bool line = false)
        {
            Game.MonsterHitOutcome? outcome = null;
            bool Contains((int X, int Y) at) => line ? LineDistance(at, from, to) <= radius : Distance(at, to) <= radius;
            await Send(p, [], null, atGate: () =>
            {
                if (!CurrentGameWork || stopped || boss.Dead || p.Closed || p.LeavingArea || p.Paused || InGracePeriod(p)) return null;
                double now = Math.Max(ProjectileWorldTime(p), AreaTime(p));
                int effect = attack.Effect!.Value;
                var minionAttack = attack with { Damage = attack.Damage.Scale(Math.Max(0,
                    1 + Stat(p, effect, boss.Level, global::Stat.MonsterPenaltyAgainstMinionsDamagePlusPctFinalVsPlayerMinions) / 100d)) };
                foreach (var minion in p.Golems.All.Values.Concat(p.Reservations.Fighters.Values).ToArray())
                    if (!minion.Monster.Dead && Contains(minion.Monster.Walk.Position(now))) GolemTakeHitLocked(p, minion, id, boss, minionAttack, now, area: true);
                if (p.PlayerLife == 0 || !Contains(p.Walk.Position(now))) return null;
                outcome = CommitMonsterHitLocked(p, id, boss, attack, now, p.Walk.Position(now), from, false, p.NextActionSequence(), areaHit: true);
                return outcome?.HitPacket;
            });
            if (outcome is not null) await PresentMonsterHit(p, id, outcome);
        }
        async Task Ground(double now)
        {
            cold.RemoveAll(p => p.Ends <= now);
            if (now < nextGround) return;
            nextGround = now + .25;
            foreach (var p in players)
            {
                if (p.Closed || p.LeavingArea || p.PlayerLife == 0) { ClearExposure(p); continue; }
                bool inside = !InGracePeriod(p) && cold.Any(g => Distance(g.At, p.Walk.Position(now)) <= (vessel ? 16 : 7.5));
                if (!vessel)
                {
                    var exposure = Exposures.GetValue(p, _ => new());
                    double dps = inside && !PlayerImmunities(p).Contains(DamageType.Cold)
                        ? Stat(p, Cold, boss.Level, global::Stat.BaseColdDamageToDealPerMinute) / 60d * (1 - Math.Min(MaxResistance(p, DamageType.Cold), Resistance(p, DamageType.Cold)) / 100d) : 0;
                    p.Degens.Set(exposure, DamageType.Cold, dps); exposure.Dps = dps;
                }
                if (inside)
                {
                    var stats = CharacterPlayerStats(p);
                    var defences = PlayerElementalDefencesAt(p, now, stats.GetValueOrDefault);
                    ApplyPlayerAilmentsLocked(p, now, ailments =>
                        ailments.Inflict(PlayerElementalAilments.Kind.Chill, 30, .5, now, defences, p.IncomingHitRandom));
                }
                if (!vessel) VaalGroundMinionsLocked(p, now, Stat(p, Cold, boss.Level, global::Stat.BaseColdDamageToDealPerMinute) / 60d,
                    at => cold.Any(patch => Distance(patch.At, at) <= 7.5), minionDotCarry);
            }
            await Task.CompletedTask;
        }
        static (int X, int Y) Floor(Player c, (int X, int Y) at) => c.Layout.Walkable is { } walk && !walk(at.X, at.Y) ? c.Layout.Near(at) : at;
        async Task<uint> Effect(Player c, (int X, int Y) at, string art, double expires, uint animation, float scale = 1)
        {
            uint fx; fx = c.TakeObjectId();
            await All(InstanceEntities.CreateObject(fx, InstanceEntities.ObjectTypeHash(EffectObject.TypePath), new EffectObject(at.X, at.Y, art) { Scale = scale }.Blob()));
            await All(InstanceProtocol.EnterWakeZone(fx));
            await All(InstanceProtocol.AnimationUpdate(fx, 0, animation, 1));
            effects.Add((fx, expires)); return fx;
        }
        async Task Expire(double now)
        {
            foreach (var fx in effects.Where(f => f.Ends <= now).ToArray()) { effects.Remove(fx); await All(InstanceProtocol.RemoveObject(fx.Id)); }
        }
        // One record per client: a record every player in the fight sees (an effect) goes into the area's frame once,
        // while a record about the boss goes to each player whose client has it awake, to that player alone. Sending it
        // once per player without a viewer made every client receive N creates for the same object.
        async Task All(byte[] message, bool monster = false)
        {
            var targets = players.Where(p => !p.Closed && !p.LeavingArea && (!monster || Awake(p))).ToArray();
            if (!monster)
            {
                await SendToAreaMembers(targets, p => Send(p, [.. message], null,
                    still: () => !stopped && !p.Closed && !p.LeavingArea));
                return;
            }
            foreach (var p in targets)
            {
                await Private(p, () => SendWorldRecord(p, id, [.. message], null,
                    still: () => !stopped && !p.Closed && !p.LeavingArea && Awake(p)));
            }
        }
        byte TransitionIndex() => (byte)boss.Variety!.ComponentsOrBase.ToList().IndexOf("Transitionable");
        // The travel action sets x/y scale to zero underground. Viewers above ground need ordinary scale.
        byte[] ModelScale(float scale = 1) => InstanceEntities.ComponentUpdate(id, 0,
            new BlobWriter().U16(0x20).F32(scale).F32(scale).F32(1).ToArray());
        void UpdateOriginTransition(Player c, byte state)
        {
            if (c.Instance.World.MonsterOrigins.TryGetValue(id, out var origin))
                c.Instance.World.MonsterOrigins[id] = origin with { Object = origin.Object with { TransitionState = state } };
        }
        public void Stop(InstanceState instance)
        {
            stopped = true;
            if (!vessel) boss.EntranceGrace = false;
            else if (!Dead)
                instance.ContentState[PhaseKey] = JsonSerializer.Serialize(new VesselPhase(centre.X, centre.Y, stance,
                    rising, double.IsFinite(readyAt) ? readyAt : null, double.IsFinite(nextSummon) ? nextSummon : null,
                    burrowing, surfaceAt, destination.X, destination.Y));
            foreach (var p in players) ClearExposure(p);
            // The effects go once, for every client (the area's records), not once per player.
            foreach (var fx in effects)
                _ = SendToAreaMembers(players, p => Send(p, InstanceProtocol.RemoveObject(fx.Id), null));
        }
        static double Distance((int X, int Y) a, (int X, int Y) b) => Math.Sqrt(Math.Pow(a.X-b.X,2)+Math.Pow(a.Y-b.Y,2));
        static double LineDistance((int X, int Y) p, (int X, int Y) a, (int X, int Y) b)
        {
            double dx=b.X-a.X,dy=b.Y-a.Y;
            double t=Math.Clamp(((p.X-a.X)*dx+(p.Y-a.Y)*dy)/Math.Max(1,dx*dx+dy*dy),0,1);
            return Math.Sqrt(Math.Pow(p.X-a.X-t*dx,2)+Math.Pow(p.Y-a.Y-t*dy,2));
        }
    }
}

public static partial class Game
{
    public static void VaalGroundMinionsLocked(Player player, double now, double rawDps,
        Func<(int X, int Y), bool> inside, Dictionary<uint, double> carry) =>
        ApplyCampaignMinionGroundLocked(player, now, .25, DamageType.Cold,
            at => inside(at) ? rawDps : 0, carry, "Vaal chilled ground damages minion", chill: true);
}
