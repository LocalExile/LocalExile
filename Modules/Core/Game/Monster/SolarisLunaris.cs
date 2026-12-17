using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;
using static Program;

/// <summary>The Harbour Bridge's corporeal/celestial handoff, isolated from standalone/map variants.</summary>
public static class SolarisLunaris
{
    public const string Area = "2_8_13", Root = "Metadata/Monsters/LunarisSolaris/",
        Sun = Root + "Solaris", Moon = Root + "Lunaris";
    internal const ushort TransformSkill = 0x4ffe,
        DodgeLeftSkill = 0x4ff8, DodgeRightSkill = 0x4ff9, DodgeBackSkill = 0x4ffa,
        BackflipSkill = 0x4ffb, SkyBeamSkill = 0x4ffc, CycloneSkill = 0x4ffd;
    const int DodgeLeftEffect = 4399, DodgeRightEffect = 4400, DodgeBackEffect = 4401,
        SolarisBackflipEffect = 6544, SolarisSkyBeamEffect = 6462, LunarisCycloneEffect = 2542;
    const string Art = "Metadata/Effects/Spells/monsters_effects/Solaris_and_Lunaris/";
    // Rotation cadence is a development calibration; the native OT supplies the 1.6-second entrance timer.
    internal const double RotationSeconds = 20, EntranceSeconds = 1.6, TransformSeconds = 1.8;
    const double SpawnSyncTimeoutSeconds = 2.0;
    static readonly int[] SisterPhaseThresholds = [75, 50, 25];
    static readonly string MoonActive = Quests.InstanceFlag("Sisters-MoonActive"),
        SunDead = Quests.InstanceFlag("Sisters-SunDead"),
        MoonDead = Quests.InstanceFlag("Sisters-MoonDead");
    static readonly Store<InstanceState, Fight> Fights = new();
    public static bool IsBody(MonsterCatalog.Variety? v) => v?.Id is Sun or Moon;
    public static bool IsCelestial(MonsterCatalog.Variety? v) => v?.Id is Root + "SolarisCelestialForm" or Root + "LunarisCelestialForm";
    public static bool Held(Player c, SpawnedMonster m) => c.Layout.Id == Area && IsBody(m.Variety) && m.EntranceGrace;
    public static byte StartState(Player c, MonsterCatalog.Variety v, byte otherwise) =>
        c.Layout.Id == Area && IsBody(v) ? (byte)1 : otherwise;
    internal static IReadOnlyList<GrantedSkill> AddSkills(Player c, MonsterCatalog.Variety v, byte level,
        IReadOnlyList<GrantedSkill> skills)
    {
        if (c.Layout.Id != Area || !IsBody(v)) return skills;
        var catalog = SkillsFor(c);
        List<GrantedSkill> extra = [.. skills];
        void Append(ushort skillId, int effect)
        {
            if (extra.Any(s => s.Id == skillId)) return;
            int rank = catalog.MaxLevelAt(effect, level);
            var stats = MonsterActionSkillStats(c, effect, rank, BossKits.AttackFor(c, v, level, effect, skillId));
            if (catalog.FindByRow(skillId, effect, rank, stats) is { } granted)
                extra.Add(granted);
        }
        bool isSun = v.Id == Sun;
        Append(TransformSkill, isSun ? 6739 : 6740);
        Append(DodgeLeftSkill, DodgeLeftEffect);
        Append(DodgeRightSkill, DodgeRightEffect);
        if (isSun)
        {
            Append(DodgeBackSkill, DodgeBackEffect);
            Append(BackflipSkill, SolarisBackflipEffect);
            Append(SkyBeamSkill, SolarisSkyBeamEffect);
        }
        else
        {
            Append(CycloneSkill, LunarisCycloneEffect);
        }
        return extra;
    }
    public static async Task Tick(Player c)
    {
        if (c.Layout.Id != Area || !CurrentGameWork || !c.Connection.PlayerSent || c.Closed || c.LeavingArea || c.Paused) return;
        if (!Fights.TryGetValue(c.Instance, out var f))
        {
            var sun = c.Area.Monsters.FirstOrDefault(p => p.Value.Hostile && p.Value.Variety?.Id == Sun);
            var moon = c.Area.Monsters.FirstOrDefault(p => p.Value.Hostile && p.Value.Variety?.Id == Moon);
            if (sun.Value is null && moon.Value is null) return;
            f = Fights.GetValue(c.Instance, _ => new(sun.Key, sun.Value, moon.Key, moon.Value, c));
        }
        await f.Gate.WaitAsync();
        try { await f.Bind(c); if (IsMonsterRunner(c)) await f.Step(c, AreaTime(c)); }
        finally { f.Gate.Release(); }
    }
    public static IDisposable CleanupOnUnload() => new Cleanup();
    sealed class Cleanup : IDisposable { public void Dispose() { foreach (var f in Fights) f.Value.Stop(); } }
    internal sealed class Fight
    {
        internal readonly SemaphoreSlim Gate = new(1);
        readonly InstanceState instance;
        readonly GameArea area;
        readonly HashSet<Player> players = [];
        readonly List<CampaignBossHelpers.TimedEffect> effects = [];
        readonly List<(double At, uint SourceId, SpawnedMonster Source, int Effect, ushort SkillId, (int X, int Y) Spot, double Radius, int Gen)> pendingHits = [];
        uint sunId, moonId;
        SpawnedMonster? sun, moon;
        (int X, int Y) arenaCenter;
        int active;
        bool initialized, changing, stopped, entering, soloFinale, soloNext;
        CelestialHazards? celestial;
        double firstSeenAt, nextSwap, deadline, nextCorporeal;
        int corporealStep;

        public Fight(uint sunId, SpawnedMonster? sun, uint moonId, SpawnedMonster? moon, Player owner)
        {
            this.sunId = sunId;
            this.sun = sun;
            this.moonId = moonId;
            this.moon = moon;
            instance = owner.Instance;
            area = owner.Area;
            active = owner.Instance.HasState(MoonActive) ? 1 : 0;
            firstSeenAt = AreaTime(owner);
            var first = sun ?? moon;
            arenaCenter = first is not null ? first.Walk.Position(firstSeenAt) : (owner.Layout.SpawnX, owner.Layout.SpawnY);
        }

        (uint Id, SpawnedMonster? Monster) Body(int index) => index == 0 ? (sunId, sun) : (moonId, moon);
        static string PhaseKeyOf(int index) => index == 0 ? "Solaris" : "Lunaris";
        IEnumerable<Player> Present => players.Where(p => !p.Closed && !p.LeavingArea && ReferenceEquals(p.Instance, instance));
        Player ActionActor(Player c)
        {
            if (c.PlayerLife > 0 && !c.Paused && !c.Closed && !c.LeavingArea) return c;
            foreach (var p in Present)
                if (p.PlayerLife > 0 && !p.Paused) return p;
            return c;
        }
        static bool Alive(SpawnedMonster? m) => m is { Dead: false, Life: > 0 };
        public async Task Bind(Player c)
        {
            players.RemoveWhere(p => p.Closed || p.LeavingArea || !ReferenceEquals(p.Instance, instance));
            players.Add(c);
            if (celestial is not null) await celestial.Bind(c);
        }

        void RefreshSisters(Player c)
        {
            if (sun is null || sunId == 0 || !c.Area.Monsters.TryGetValue(sunId, out var curSun) || !ReferenceEquals(curSun, sun))
            {
                var found = c.Area.Monsters.FirstOrDefault(p => p.Value.Hostile && p.Value.Variety?.Id == Sun);
                if (found.Value is not null) { sunId = found.Key; sun = found.Value; }
            }
            if (moon is null || moonId == 0 || !c.Area.Monsters.TryGetValue(moonId, out var curMoon) || !ReferenceEquals(curMoon, moon))
            {
                var found = c.Area.Monsters.FirstOrDefault(p => p.Value.Hostile && p.Value.Variety?.Id == Moon);
                if (found.Value is not null) { moonId = found.Key; moon = found.Value; }
            }
            if (sun is not null && !Alive(sun)) instance.SetState(SunDead);
            if (moon is not null && !Alive(moon)) instance.SetState(MoonDead);
            bool bothAlive = Alive(sun) && Alive(moon);
            if (bothAlive)
            {
                CampaignBossHelpers.SyncSavedPhases(instance, sun!, PhaseKeyOf(0), SisterPhaseThresholds);
                CampaignBossHelpers.SyncSavedPhases(instance, moon!, PhaseKeyOf(1), SisterPhaseThresholds);
            }
            else
            {
                if (sun is not null && Alive(sun)) sun.LifePhases = null;
                if (moon is not null && Alive(moon)) moon.LifePhases = null;
            }
        }

        async Task State(Player c, int index, byte state, (int X, int Y)? returnSpot = null)
        {
            var (id, m) = Body(index);
            if (m is null || id == 0) return;
            int component = m.Variety!.ComponentsOrBase.ToList().IndexOf("Transitionable");
            if (state == 4)
            {
                if (c.Instance.World.MonsterOrigins.TryGetValue(id, out var origin))
                    c.Instance.World.MonsterOrigins[id] = origin with { Object = origin.Object with { TransitionState = 4 } };
                if (!m.WorldHidden && component >= 0 && Present.FirstOrDefault(p => MonsterShown(p, id) && !MonsterAsleep(p, id)) is { } p)
                    await SendWorldRecord(p, id, InstanceEntities.TransitionableUpdate(id, (byte)component, 4), $"[Sisters] {m.Variety.Name} state 4");
                await SetWorldHidden(c, id, m, true);
                return;
            }
            bool wasState1 = !m.WorldHidden
                && c.Instance.World.MonsterOrigins.TryGetValue(id, out var currentOrigin)
                && currentOrigin.Object.TransitionState == 1;
            if (m.WorldHidden)
            {
                if (returnSpot is { } spot)
                    m.Walk.Teleport(spot.X, spot.Y, AreaTime(c));
                // Recreate in state 1 before transitioning to 2 (so on_transition_to_2 plays *break.ao + 1.6 s Timer ->
                // EnableRendering/EnableTargetable), or in state 4 before transitioning to 5 (state 4 keeps rendering
                // enabled so on_transition_to_5 adds *_CelestialPowers.epk and MakeCollidable without hiding the model).
                byte createState = state == 2 ? (byte)1 : (byte)4;
                if (c.Instance.World.MonsterOrigins.TryGetValue(id, out var preOrigin))
                    c.Instance.World.MonsterOrigins[id] = preOrigin with { Object = preOrigin.Object with { TransitionState = createState } };
                await SetWorldHidden(c, id, m, false);
            }
            if (c.Instance.World.MonsterOrigins.TryGetValue(id, out var afterOrigin))
                c.Instance.World.MonsterOrigins[id] = afterOrigin with { Object = afterOrigin.Object with { TransitionState = state } };
            if (component >= 0 && Present.FirstOrDefault(p => MonsterShown(p, id) && !MonsterAsleep(p, id)) is { } viewer)
            {
                // Entering state 5 directly from create_state_1 (DisableRendering) needs state 2's 1.6 s Timer first
                // so Timer.on_finish runs EnableRendering() and EnableTargetable() before Super Form takes over.
                if (state == 5 && wasState1)
                    await SendWorldRecord(viewer, id,
                        InstanceEntities.TransitionableUpdate(id, (byte)component, 2), $"[Sisters] {m.Variety.Name} state 2 (enable render)");
                await SendWorldRecord(viewer, id,
                    InstanceEntities.TransitionableUpdate(id, (byte)component, state), $"[Sisters] {m.Variety.Name} state {state}");
            }
        }
        static void Hold(Player c, uint id, SpawnedMonster? m, bool held, double now)
        {
            if (m is null || id == 0) return;
            m.EntranceGrace = held;
            CampaignBossHelpers.SetInvulnerable(c, id, m, held);
            if (!held) { m.BusyUntil = now; return; }
            m.ActionGeneration++; m.SwingGeneration = null; m.StunSerial++; m.FlinchUntil = 0;
            CancelMonsterAction(c.Area, m);
            m.Leg = null;
            var at = m.Walk.Position(now); m.Walk.Teleport(at.X, at.Y, now);
        }
        async Task RemoveOrbs(Player c)
        {
            if (celestial is not null) { await celestial.Clear(c); celestial.Stop(); celestial = null; }
            uint[] ids = [.. c.Area.Monsters.Where(p => IsCelestial(p.Value.Variety)).Select(p => p.Key)];
            foreach (uint id in ids)
            {
                if (c.Area.Monsters.Remove(id, out var m))
                    CampaignBossHelpers.ClearInvulnerableOnUnload(c.Area, id, m);
                c.Instance.World.MonsterOrigins.TryRemove(id, out _);
            }
            foreach (uint id in ids) await SendWorldRemoval(c, id, "[Sisters] celestial form leaves");
        }
        async Task Orb(Player c, int index, double now)
        {
            var (_, body) = Body(index);
            if (body is null) return;
            string type = body.Variety!.Id + "CelestialForm";
            if (c.Area.Monsters.Values.Any(m => m.Variety?.Id == type && Alive(m))) return;
            var at = body.Walk.Position(now);
            uint id = await SpawnMonster(c, Monsters.Find(type)!, body.Level,
                MonsterRarity.Normal, at.X, at.Y, scripted: true, owned: (mid, m) =>
                {
                    m.NoRewards = true; m.EntranceGrace = true; m.Aggro = true;
                }, ownedCurrent: () => !stopped);
            if (id != 0 && c.Area.Monsters.TryGetValue(id, out var actor))
            {
                CampaignBossHelpers.SetInvulnerable(c, id, actor, true);
                celestial = new(id, actor, c, () => !stopped && Alive(sun) && Alive(moon), finalForm: false);
                foreach (var p in Present.ToArray()) await celestial.Bind(p);
            }
        }
        async Task StartSoloFinaleHazards(Player c)
        {
            var (id, survivor) = Body(active);
            if (survivor is null || id == 0) return;
            int other = 1 - active;
            // Activate SolarisFinalFormDaemon / LunarisFinalFormDaemon solo finale hazards in state 5.
            celestial = new(id, survivor, c, () => !stopped && Alive(survivor) && !Alive(Body(other).Monster), finalForm: true);
            foreach (var p in Present.ToArray()) await celestial.Bind(p);
            Console.WriteLine($"[Sisters] {survivor.Variety?.Name} solo finale (state 5) daemon hazards active");
        }
        async Task Activate(Player c, double now)
        {
            var returnSpot = CampaignBossHelpers.WalkableNear(c, arenaCenter);
            if (c.Area.Monsters.Values.FirstOrDefault(m => IsCelestial(m.Variety) && Alive(m)) is { } orb)
                returnSpot = CampaignBossHelpers.WalkableNear(c, orb.Walk.Position(now));
            await RemoveOrbs(c);
            int other = 1 - active;
            var (_, otherMonster) = Body(other);
            bool otherAlive = Alive(otherMonster);
            if (otherAlive)
            {
                if (otherMonster?.LifePhases is { Active: true } otherPhases)
                {
                    CampaignBossHelpers.MarkPhaseCompleted(instance, PhaseKeyOf(other), otherPhases.Completed);
                    otherPhases.Finish();
                }
                await State(c, other, 4);
                await Orb(c, other, now);
            }
            var (activeId, activeMonster) = Body(active);
            await State(c, active, otherAlive ? (byte)2 : (byte)5, returnSpot);
            if (activeMonster is not null && activeId != 0 && !activeMonster.BossBarShown
                && activeMonster.Variety is { BossHealthBar: true } && activeMonster.States?.IndexOf("boss_life_bar") >= 0)
            {
                activeMonster.BossBarShown = true;
                BossBars(c).Add(activeId);
                await ShowBossLifeBar(activeId, activeMonster, c);
                if (activeMonster.States is not null && c.Instance.World.MonsterOrigins.TryGetValue(activeId, out var barOrigin))
                    c.Instance.World.MonsterOrigins[activeId] = barOrigin with { Object = barOrigin.Object with { StateMachine = activeMonster.States } };
            }
            if (!otherAlive) { await StartSoloFinaleHazards(c); soloFinale = true; soloNext = false; }
            else soloFinale = false;
            entering = true; changing = false; deadline = now + EntranceSeconds;
            nextSwap = deadline + RotationSeconds;
            nextCorporeal = deadline + 4.5;
            if (active == 1) c.Instance.SetState(MoonActive); else c.Instance.ClearState(MoonActive);
        }
        async Task StepCorporeal(Player c, uint id, SpawnedMonster body, bool solo, double now)
        {
            if (now < nextCorporeal || now < body.BusyUntil || now < body.FlinchUntil || MonsterActionFactor(body, now) == 0)
                return;
            var actor = ActionActor(c);
            var pos = body.Walk.Position(now);
            var target = CampaignBossHelpers.NearestLivingTarget(c, pos, now, 240, id);
            if (target is null) return;
            var aim = target.Walk.Position(now);
            double dist = CampaignBossHelpers.Distance(pos, aim);
            bool isSun = active == 0;
            double cadence = solo ? 5.5 : 8.0;
            int step = corporealStep++ % 3;
            int effect;
            ushort skillId;
            if (isSun)
            {
                if (step == 0) { effect = SolarisSkyBeamEffect; skillId = SkyBeamSkill; }
                else if (step == 1 && dist <= 32) { effect = SolarisBackflipEffect; skillId = BackflipSkill; }
                else
                {
                    int pick = AreaRng(c).Next(3);
                    (effect, skillId) = pick == 0 ? (DodgeLeftEffect, DodgeLeftSkill)
                        : pick == 1 ? (DodgeRightEffect, DodgeRightSkill)
                        : (DodgeBackEffect, DodgeBackSkill);
                }
            }
            else
            {
                if (step != 2 && dist <= 45) { effect = LunarisCycloneEffect; skillId = CycloneSkill; }
                else
                {
                    bool left = AreaRng(c).Next(2) == 0;
                    (effect, skillId) = left ? (DodgeLeftEffect, DodgeLeftSkill) : (DodgeRightEffect, DodgeRightSkill);
                }
            }
            var attack = BossKits.AttackFor(c, body.Variety!, body.Level, effect, skillId);
            double duration = Math.Max(0.8, attack.Seconds);
            int generation = ++body.ActionGeneration;
            body.SwingGeneration = null;
            body.BusyUntil = now + duration + 0.15;
            nextCorporeal = now + cadence;
            double facing = Math.Atan2(aim.Y - pos.Y, aim.X - pos.X);

            if (effect is DodgeLeftEffect or DodgeRightEffect or DodgeBackEffect or SolarisBackflipEffect)
            {
                double offsetAngle = effect == DodgeLeftEffect ? facing + Math.PI / 2
                    : effect == DodgeRightEffect ? facing - Math.PI / 2
                    : facing + Math.PI;
                double hop = effect == SolarisBackflipEffect ? 24 : 16;
                var dest = CampaignBossHelpers.RingSpot(c, pos, offsetAngle, hop);
                body.Walk.Order(dest.X, dest.Y, now);
                await SendMonsterAction(actor, id, body, generation, () =>
                {
                    ushort seq = actor.Connection.LockstepClient ? body.NextSequence() : actor.NextActionSequence();
                    return [.. InstanceProtocol.ActionStarted(id, pos.X, pos.Y, dest.X, dest.Y, skillId, seq, actor.MonsterOrderFlags),
                            .. InstanceProtocol.ActionEnded(id)];
                }, $"[Sisters] {body.Variety?.Name} evade {effect}");
                if (effect == SolarisBackflipEffect)
                {
                    await CampaignBossHelpers.SpawnTimedEffect(c, effects, aim, Art + "Solaris_e/solarspear_main.ao", now + 1.4);
                    pendingHits.Add((now + duration * 0.45, id, body, effect, skillId, aim, 13, generation));
                }
            }
            else if (effect == SolarisSkyBeamEffect)
            {
                body.Walk.Cancel(now);
                body.Walk.Teleport(pos.X, pos.Y, now);
                await SendMonsterAction(actor, id, body, generation, () =>
                {
                    ushort seq = actor.Connection.LockstepClient ? body.NextSequence() : actor.NextActionSequence();
                    return [.. InstanceProtocol.ActionStarted(id, pos.X, pos.Y, aim.X, aim.Y, skillId, seq, actor.MonsterOrderFlags),
                            .. InstanceProtocol.ActionEnded(id)];
                }, "[Sisters] Solaris sky beam");
                await CampaignBossHelpers.SpawnTimedEffect(c, effects, aim, Art + "Solaris_e/solarbeam_impact.ao", now + duration + 0.6);
                await CampaignBossHelpers.SpawnTimedEffect(c, effects, aim, Art + "Solaris_e/solarbeam_groundfire_01.ao", now + duration + 3.0);
                pendingHits.Add((now + duration * 0.55, id, body, effect, skillId, aim, 14, generation));
            }
            else if (effect == LunarisCycloneEffect)
            {
                var dest = CampaignBossHelpers.WalkableNear(c, aim);
                body.Walk.Order(dest.X, dest.Y, now);
                await SendMonsterAction(actor, id, body, generation, () =>
                {
                    ushort seq = actor.Connection.LockstepClient ? body.NextSequence() : actor.NextActionSequence();
                    return [.. InstanceProtocol.ActionStarted(id, pos.X, pos.Y, dest.X, dest.Y, skillId, seq, actor.MonsterOrderFlags),
                            .. InstanceProtocol.ActionEnded(id)];
                }, "[Sisters] Lunaris cyclone");
                await CampaignBossHelpers.SpawnTimedEffect(c, effects, dest, Art + "Lunaris_e/lunaris_cyclone_new.ao", now + duration);
                var mid = ((pos.X + dest.X) / 2, (pos.Y + dest.Y) / 2);
                pendingHits.Add((now + duration * 0.35, id, body, effect, skillId, mid, 12, generation));
                pendingHits.Add((now + duration * 0.70, id, body, effect, skillId, dest, 12, generation));
            }
        }
        async Task ResolvePendingHits(Player c, double now)
        {
            for (int i = pendingHits.Count - 1; i >= 0; i--)
            {
                var h = pendingHits[i];
                if (h.At > now) continue;
                pendingHits.RemoveAt(i);
                if (!Alive(h.Source) || h.Source.ActionGeneration != h.Gen) continue;
                var atk = BossKits.AttackFor(c, h.Source.Variety!, h.Source.Level, h.Effect, h.SkillId) with { Scripted = true };
                foreach (var p in Present.ToArray())
                    await ArenaHazards.Hit(p, h.SourceId, h.Source, atk,
                        at => CampaignBossHelpers.Distance(at, h.Spot) <= h.Radius,
                        () => !stopped && Alive(h.Source));
                if (h.Effect == LunarisCycloneEffect && !stopped && Alive(h.Source))
                    await CastCycloneSpells(ActionActor(c), h.SourceId, h.Source, h.Gen, ActionActor(c).NextActionSequence());
            }
        }
        public async Task Step(Player c, double now)
        {
            if (stopped || !CurrentGameWork || c.Paused) return;
            RefreshSisters(c);
            await CampaignBossHelpers.ExpireEffects(c, effects, now);
            await ResolvePendingHits(c, now);
            if (celestial is not null) await celestial.Step(c, now);
            if (!Alive(sun) && !Alive(moon))
            {
                await RemoveOrbs(c);
                await CampaignBossHelpers.ClearAllEffects(c, effects);
                pendingHits.Clear();
                return;
            }
            bool hasViewer = Present.Any(p => p.PlayerLife > 0 && ((sunId != 0 && MonsterShown(p, sunId)) || (moonId != 0 && MonsterShown(p, moonId))));
            if (!initialized)
            {
                if (!hasViewer) return;
                // Act8.cs spawns Lunaris and Solaris sequentially via SpawnQuestEncounter; wait for both sisters to
                // finish spawning unless one sister's death was already persisted (solo-survivor portal re-entry).
                bool expectingBoth = !instance.HasState(SunDead) && !instance.HasState(MoonDead);
                if (expectingBoth && (sun is null || moon is null) && now - firstSeenAt < SpawnSyncTimeoutSeconds)
                {
                    Hold(c, sunId, sun, true, now);
                    Hold(c, moonId, moon, true, now);
                    return;
                }
                initialized = true;
                arenaCenter = (sun ?? moon)!.Walk.Position(now);
                Hold(c, sunId, sun, true, now);
                Hold(c, moonId, moon, true, now);
                if (!Alive(Body(active).Monster)) active = 1 - active;
                await Activate(c, now); return;
            }
            // If the second sister appeared after initialization (e.g. delayed spawn or restore) while active is in duo
            // combat, ensure she is immediately held and converted into her celestial orb rather than fighting alongside.
            int inactive = 1 - active;
            var (inactiveId, inactiveBody) = Body(inactive);
            if (Alive(inactiveBody) && !inactiveBody!.WorldHidden && !changing)
            {
                Hold(c, inactiveId, inactiveBody, true, now);
                await State(c, inactive, 4);
                await Orb(c, inactive, now);
            }
            if (!Alive(Body(active).Monster))
            {
                Hold(c, sunId, sun, true, now);
                Hold(c, moonId, moon, true, now);
                active = 1 - active; await Activate(c, now); return;
            }
            var (activeId, activeBody) = Body(active);
            if (activeBody is null) return;
            // Timer progression (entrance and transform deadlines) happens even when no living viewer is present,
            // so a wipe/re-entry cannot leave the sisters frozen in an entrance or transform hold.
            if (entering)
            {
                if (now < deadline) return;
                entering = false; Hold(c, activeId, activeBody, false, now);
            }
            if (changing)
            {
                if (now < deadline) return;
                changing = false;
                if (soloNext) { soloNext = false; await Activate(c, now); }
                else { active = 1 - active; await Activate(c, now); }
                return;
            }
            if (!hasViewer) return;
            bool otherAlive = Alive(Body(1 - active).Monster);
            bool soloHandoff = !otherAlive && !soloFinale;
            bool hpPhaseTriggered = otherAlive && activeBody.LifePhases is { } phases
                && (phases.Active || phases.Begin(activeBody.Life, activeBody.MaxLife));
            if (!hpPhaseTriggered && !soloHandoff)
                await StepCorporeal(c, activeId, activeBody, !otherAlive, now);
            if (!otherAlive && !soloHandoff) return;
            if (!hpPhaseTriggered && !soloHandoff && now < nextSwap) return;
            // Stop admitting new AI orders while the current action finishes, or continuous attacks can starve the handoff.
            activeBody.EntranceGrace = true;
            if (now < activeBody.BusyUntil) return;
            Hold(c, activeId, activeBody, true, now); await State(c, active, 3);
            var at = activeBody.Walk.Position(now);
            if (Present.FirstOrDefault(p => p.PlayerLife > 0 && MonsterShown(p, activeId) && !MonsterAsleep(p, activeId)) is { } p)
            {
                await SendWorldRecord(p, activeId,
                    InstanceProtocol.ActionStartedNow(activeId, at.X, at.Y, at.X, at.Y, TransformSkill,
                        NextMonsterMoveSequence(p, activeBody), 0x0800, activeId), "[Sisters] corporeal form submerges");
            }
            changing = true; deadline = now + TransformSeconds; soloNext = soloHandoff;
        }
        public void Stop()
        {
            stopped = true;
            celestial?.Stop();
            void Retire(GameArea current)
            {
                pendingHits.Clear();
                foreach (var fx in effects)
                    current.Delta.RemoveSharedObject(fx.Id, InstanceProtocol.RemoveObject(fx.Id));
                effects.Clear();
                if (sun is not null && sunId != 0)
                {
                    sun.EntranceGrace = false; sun.BusyUntil = 0;
                    CampaignBossHelpers.ClearInvulnerableOnUnload(current, sunId, sun);
                }
                if (moon is not null && moonId != 0)
                {
                    moon.EntranceGrace = false; moon.BusyUntil = 0;
                    CampaignBossHelpers.ClearInvulnerableOnUnload(current, moonId, moon);
                }
            }
            if (area.Driven && !area.Owned) area.Defer(Retire);
            else Retire(area);
        }
    }
}
