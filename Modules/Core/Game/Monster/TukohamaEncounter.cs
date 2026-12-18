using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Act6To8Driver;
using static CampaignBossHelpers;
using static Program;

/// <summary>
/// Act 6 — The Karui Fortress (<c>2_6_5</c>) Tukohama, Karui God of War encounter controller:
/// <list type="bullet">
/// <item>A single invulnerable Tukohama’s Suffering casts a rotating Scorching Ray throughout the fight.</item>
/// <item><b>50% HP Invulnerability Phase</b>: <c>CampaignBossHelpers.SetInvulnerable</c> + <c>tukohama_shield</c> (848),
/// summoning tethered <c>TukohamaShieldTotem[5793]</c> (<i>Tukohama's Protection</i>) at <c>ShieldingTotemSpawner</c>
/// markers that must be destroyed to drop Tukohama's shield and resume damage (persisted via <c>SyncSavedPhases</c>).</item>
/// <item><c>TukohamaSunderTotem[5792]</c> (<i>Tukohama's Servant</i>) &amp; <c>TukohamaSlamTotem[5795]</c>
/// (<i>Tukohama's Frenzy</i>) plus telegraphed <c>TukohamaSunder[6664]</c> and <c>TukohamaSlam[6665]</c>.</item>
/// </list>
/// </summary>
internal sealed class TukohamaEncounter : IEncounter
{
    public const string Area = "2_6_5";
    public const string Boss = "Metadata/Monsters/Tukohama/Tukohama";                         // MV 5783
    public const string RageTotem = "Metadata/Monsters/Totems/PuiTotemTukohamaMinion";        // MV 4255
    public const string BeamTotem = "Metadata/Monsters/Totems/TukohamaPuiTotemBeam";          // MV 5789
    public const string SunderTotem = "Metadata/Monsters/Tukohama/TukohamaSunderTotem";       // MV 5792
    public const string ShieldTotem = "Metadata/Monsters/Tukohama/TukohamaShieldTotem";       // MV 5793
    public const string SlamTotem = "Metadata/Monsters/Tukohama/TukohamaSlamTotem";           // MV 5795

    const string PhaseKey = "Tukohama";
    static readonly int[] PhaseThresholds = [50];
    const int Sunder = 6664, Slam = 6665;
    static readonly int[] BossEffects = [406, 5373, 5302, Sunder, Slam];

    const ushort ShieldBuffRow = 848; // tukohama_shield

    const ushort ShieldBeam = 44, FireBeam = 48; // MiscBeams
    const string SunderSurgeArt = "Metadata/Effects/Spells/monsters_effects/tukohama_e/sunder_surge.ao";
    const string FireQuakeArt = "Metadata/Effects/Spells/monsters_effects/tukohama_e/totemsunder/firequake_01_slam.ao";
    const string SlamMarkerArt = "Metadata/Effects/Spells/monsters_effects/tukohama_e/totemslam/marker.ao";
    const string TotemSlamArt = "Metadata/Effects/Spells/monsters_effects/tukohama_e/totemslam/tukohama_totemslam.ao";
    const string CircleSlamArt = "Metadata/Effects/Spells/monsters_effects/tukohama_e/circleslam_surge.ao";

    // Per-instance fight: the host owns one encounter object for the area instance.
    readonly EncounterContext context;
    Fight? fight;

    public TukohamaEncounter(EncounterContext context) => this.context = context;

    EncounterRng Rng => context.Rng;

    public Task Bind(Player viewer) => Task.CompletedTask;

    public async Task Step(Player runner, double now)
    {
        if (!Current(runner)) return;
        fight ??= HasBoss(runner) ? new Fight(this, runner) : null;
        if (fight is null) return;
        await fight.Step(runner, now);
    }

    public Task Leaving(Player player) => Task.CompletedTask;

    public void Stop()
    {
        fight?.StopAndClear();
        fight = null;
    }

    static bool Current(Player player) =>
        player.Layout.Id == Area && Game.CurrentGameWork && player.Connection.PlayerSent
        && !player.Closed && !player.LeavingArea && !player.Paused;

    static bool HasBoss(Player player) =>
        player.Area.Monsters.Values.Any(m => m.Hostile && m.Variety?.Id == Boss);

    sealed class Fight
    {
        readonly TukohamaEncounter encounter;
        readonly GameArea area;
        readonly InstanceWorld world;
        EncounterRng Rng => encounter.Rng;
        readonly List<(int X, int Y)> beamSpots;
        readonly List<(int X, int Y)> shieldSpots;
        readonly (int X, int Y)? cachedMiddle;

        readonly List<TimedEffect> effects = [];
        readonly List<ScheduledHit> hits = [];
        readonly HashSet<uint> perimeterTotems = [];
        readonly HashSet<uint> combatTotems = [];
        readonly HashSet<uint> shieldTotems = [];

        uint bossId;
        (int X, int Y) center;
        bool initialized, cleaned, stopped, shieldPhaseActive, totemsDiscovered;
        double nextChaseAt, nextSunderAt, nextSlamAt, nextTotemAt, nextPerimeterPulseAt, nextCombatTotemPulseAt;
        uint rayTotem, ray;
        double rayStarted, nextRayUpdate, nextRayHit;
        readonly Dictionary<uint, uint> links = [];

        public Fight(TukohamaEncounter encounter, Player owner)
        {
            this.encounter = encounter;
            area = owner.Area;
            world = owner.Instance.World;
            var placed = AreaPlacements(owner);
            cachedMiddle = placed.Of("Metadata/MiscellaneousObjects/ArenaMiddle").FirstOrDefault() is { } m ? (m.X, m.Y) : null;
            beamSpots = [.. placed.Of("Metadata/Monsters/Tukohama/BeamTotemSpawner").Select(p => (p.X, p.Y))];
            shieldSpots = [.. placed.Of("Metadata/Monsters/Tukohama/ShieldingTotemSpawner").Select(p => (p.X, p.Y))];
        }

        public void StopAndClear()
        {
            stopped = true;
            ArenaHazards.RetireObjects(area, [.. links.Values, .. effects.Select(f => f.Id)]);
            if (ray != 0) ArenaHazards.RetireObjects(area, [ray]);
            RetireMonsters(area, world, perimeterTotems.Concat(combatTotems).Concat(shieldTotems));
            if (bossId != 0 && area.Monsters.TryGetValue(bossId, out var b))
            {
                if (shieldPhaseActive) b.LifePhases?.Cancel();
                ClearInvulnerableOnUnload(area, bossId, b, ShieldBuffRow);
                ClearBossBarProtection(area, bossId);
            }
            hits.Clear();
            links.Clear();
            perimeterTotems.Clear();
            combatTotems.Clear();
            shieldTotems.Clear();
        }

        public async Task Step(Player runner, double now)
        {
            if (stopped || !Game.CurrentGameWork || runner.Paused) return;
            await ExpireEffects(runner, effects, now);
            await ResolveHits(runner, hits, effects, now, () => !stopped);

            var entry = runner.Area.Monsters.FirstOrDefault(p => p.Value.Hostile && p.Value.Variety?.Id == Boss);
            if (entry.Value is not { } boss)
            {
                if (bossId != 0 && !cleaned) await Cleanup(runner, null);
                return;
            }
            bossId = entry.Key;

            if (!Alive(boss))
            {
                if (!cleaned) await Cleanup(runner, boss);
                return;
            }

            SyncSavedPhases(runner.Instance, boss, PhaseKey, PhaseThresholds);
            var pos = boss.Walk.Position(now);
            if (!totemsDiscovered)
            {
                totemsDiscovered = true;
                RediscoverTotems(runner, now);
            }

            if (!initialized)
            {
                initialized = true;
                PublishBossBarProtection(area, bossId, boss, boss.LifePhases!.Active);
                center = cachedMiddle ?? pos;
                boss.Aggro = true;
                MarkStarted(runner.Instance, PhaseKey);
                await BindEffects(runner, bossId, boss, BossEffects);
                await EnsureBossBar(runner, bossId, boss);
                nextSunderAt = now + 4.5;
                nextSlamAt = now + 8.0;
                nextTotemAt = now + 6.5;
                nextPerimeterPulseAt = now + 3.0;
                nextCombatTotemPulseAt = now + 4.0;
                rayStarted = now;
                await SpawnPerimeterTotems(runner, boss);
                Console.WriteLine($"[gateway] Tukohama controller active for 0x{bossId:x} (phases done {boss.LifePhases!.Completed})");
            }
            else
            {
                await EnsureBossBar(runner, bossId, boss);
            }

            var phases = boss.LifePhases!;
            // Protection prevents damage while Tukohama continues to chase and attack.
            if (shieldPhaseActive)
            {
                foreach (uint id in shieldTotems)
                {
                    if (area.Monsters.TryGetValue(id, out var totem) && Alive(totem)) continue;
                    shieldTotems.Remove(id);
                    if (links.Remove(id, out uint link)) await Game.SendWorldRemoval(runner, link, null);
                }
                if (shieldTotems.Count == 0)
                {
                    shieldPhaseActive = false;
                    SetInvulnerable(runner, bossId, boss, false, ShieldBuffRow);
                    MarkPhaseCompleted(runner.Instance, PhaseKey, phases.Completed);
                    phases.Finish();
                    PublishBossBarProtection(area, bossId, boss, false);
                    nextSunderAt = now + 2.5;
                    nextSlamAt = now + 5.5;
                    Console.WriteLine($"[gateway] Tukohama 0x{bossId:x}: Tukohama's Protection destroyed; shield dropped");
                }
            }
            else if (phases.Active || phases.Begin(boss.Life, boss.MaxLife))
            {
                shieldPhaseActive = true;
                SetInvulnerable(runner, bossId, boss, true, ShieldBuffRow);
                PublishBossBarProtection(area, bossId, boss, true);
                if (!shieldTotems.Any(id => area.Monsters.TryGetValue(id, out var t) && Alive(t)))
                    await SpawnShieldTotems(runner, boss, now);
                Console.WriteLine($"[gateway] Tukohama 0x{bossId:x}: 50% HP invulnerability phase -> {shieldTotems.Count} Protection totem(s)");
                return;
            }

            var target = NearestLivingTarget(runner, pos, now, maxRange: 125, awakeId: bossId);
            if (target is null) return;
            boss.Target = target;

            await StepPerimeterTotems(runner, boss, target, now);
            await StepCombatTotems(runner, boss, target, now);

            if (!CanAct(boss, now)) return;

            var aim = target.Walk.Position(now);
            double dist = Distance(pos, aim);

            // Summon TukohamaSunderTotem / TukohamaSlamTotem periodically
            if (now >= nextTotemAt)
            {
                nextTotemAt = now + (phases.Completed > 0 ? 11.0 : 14.0);
                int living = combatTotems.Count(id => runner.Area.Monsters.TryGetValue(id, out var t) && Alive(t));
                if (living < 3)
                {
                    var rng = Rng;
                    var spot = RingSpot(runner, aim, rng.NextDouble() * Math.Tau, 14);
                    string variety = (living & 1) == 0 ? SunderTotem : SlamTotem;
                    uint tid = await SpawnAdd(runner, variety, boss.Level, spot, bossId, combatTotems,
                        ownedCurrent: () => !stopped && !cleaned && Alive(boss));
                    if (tid != 0)
                        await SpawnTimedEffect(runner, effects, spot, SlamMarkerArt, now + 1.4, scale: 1.0f);
                }
            }

            // Telegraphed TukohamaSlam [6665]
            if (now >= nextSlamAt && dist <= 34)
            {
                nextSlamAt = now + (phases.Completed > 0 ? 7.5 : 9.5);
                if (await CastSpecial(runner, boss, Slam, aim, now, "[Tukohama] Slam") is { } gen)
                {
                    var impact = WalkableNear(runner, aim);
                    await SpawnTimedEffect(runner, effects, impact, SlamMarkerArt, now + 1.15, scale: 1.35f);
                    hits.Add(new(now + 1.1, bossId, boss, impact, 17,
                        HybridAttack(boss, DamageType.Fire, 1.0, 0.8, 17), gen, CircleSlamArt, 1.35f));
                    return;
                }
            }

            // Telegraphed TukohamaSunder [6664] — shockwave line of fire quakes
            if (now >= nextSunderAt && dist <= 55)
            {
                nextSunderAt = now + (phases.Completed > 0 ? 5.5 : 7.0);
                if (await CastSpecial(runner, boss, Sunder, aim, now, "[Tukohama] Sunder") is { } gen)
                {
                    double angle = Math.Atan2(aim.Y - pos.Y, aim.X - pos.X);
                    var atk = HybridAttack(boss, DamageType.Fire, 0.8, 0.75, 11);
                    for (int s = 1; s <= 4; s++)
                    {
                        var spot = WalkableNear(runner, (
                            (int)Math.Round(pos.X + Math.Cos(angle) * (s * 12)),
                            (int)Math.Round(pos.Y + Math.Sin(angle) * (s * 12))));
                        await SpawnTimedEffect(runner, effects, spot, SunderSurgeArt, now + 0.55 + s * 0.2, scale: 1.1f);
                        hits.Add(new(now + 0.5 + s * 0.2, bossId, boss, spot, 10.5, atk, gen, FireQuakeArt, 1.1f));
                    }
                    return;
                }
            }

            nextChaseAt = await StepChaseOrMelee(runner, bossId, boss, target, now, nextChaseAt, hits, meleeScale: 1.1);
        }

        // The damage lands before the animation ends. A chase during that recovery moves
        // only the server estimate until the client starts its next action and snaps to it.
        Task<int?> CastSpecial(Player runner, SpawnedMonster boss, int effect, (int X, int Y) aim, double now, string log)
        {
            double duration = Game.SkillsFor(runner).CastTimeMs(effect) / 1000d + runner.LockstepActionTail;
            return CastAction(runner, bossId, boss, effect, aim, duration, now, log, attackInPlace: true);
        }

        void RediscoverTotems(Player runner, double now)
        {
            // Re-entry / hot reload can keep the area's totems after the Fight state was recreated; adopt them
            // instead of spawning duplicates or leaving the shield phase unable to see its remaining totems.
            foreach (var (id, m) in runner.Area.Monsters)
            {
                if (!m.Hostile || !Alive(m)) continue;
                switch (m.Variety?.Id)
                {
                    case BeamTotem:
                        if (perimeterTotems.Add(id)) rayTotem = id;
                        break;
                    case RageTotem:
                        perimeterTotems.Add(id);
                        break;
                    case SunderTotem:
                    case SlamTotem:
                        combatTotems.Add(id);
                        break;
                    case ShieldTotem:
                        shieldTotems.Add(id);
                        break;
                }
            }
            if (rayTotem != 0 && rayStarted == 0) rayStarted = now;
        }

        async Task SpawnPerimeterTotems(Player runner, SpawnedMonster boss)
        {
            if (perimeterTotems.Any(id => area.Monsters.TryGetValue(id, out var existing) && Alive(existing)))
                return;
            // The campaign room has just one marker. Reserve the central one for the ray on every layout.
            var spots = beamSpots.Distinct().OrderBy(p => Distance(p, center)).DefaultIfEmpty(center).Take(6);
            foreach (var spot in spots)
            {
                string variety = rayTotem == 0 ? BeamTotem : RageTotem;
                uint tid = await SpawnAdd(runner, variety, boss.Level, spot, bossId, perimeterTotems,
                    ownedCurrent: () => !stopped && !cleaned && Alive(boss));
                if (tid == 0 || !area.Monsters.TryGetValue(tid, out var tm)) continue;
                if (variety == BeamTotem) rayTotem = tid;
                SetInvulnerable(runner, tid, tm, true, CannotBeDamagedBuff);
            }
        }

        async Task SpawnShieldTotems(Player runner, SpawnedMonster boss, double now)
        {
            // Prefer the four authored positions. Fill gaps only if the room is missing a marker.
            var fallback = Enumerable.Range(0, 4).Select(i => RingSpot(runner, center, i * Math.PI / 2, 48));
            foreach (var spot in shieldSpots.Concat(fallback).Select(p => WalkableNear(runner, p)).Distinct())
            {
                if (shieldTotems.Count >= 4 || stopped || !Alive(boss)) break;
                uint tid = await SpawnAdd(runner, ShieldTotem, boss.Level, spot, bossId, shieldTotems,
                    rarity: MonsterRarity.Unique, ownedCurrent: () => !stopped && !cleaned && Alive(boss));
                if (tid == 0 || !area.Monsters.TryGetValue(tid, out var tm)) continue;
                uint link = await UpdateBeam(runner, 0, tid, tm.Walk.Position(now), bossId, boss.Walk.Position(now), ShieldBeam,
                    () => !stopped && Alive(boss) && Alive(tm));
                if (link != 0) links.Add(tid, link);
            }
            // An empty wave completes through the same phase gate on the next step.
        }

        async Task StepPerimeterTotems(Player runner, SpawnedMonster boss, Player target, double now)
        {
            if (now >= nextRayUpdate && area.Monsters.TryGetValue(rayTotem, out var source) && Alive(source))
            {
                const int length = 90;
                nextRayUpdate = now + 0.1;
                double angle = (now - rayStarted) * Math.Tau / 12;
                var origin = source.Walk.Position(now);
                var end = (origin.X + (int)Math.Round(length * Math.Cos(angle)),
                    origin.Y + (int)Math.Round(length * Math.Sin(angle)));
                bool Current() => !stopped && Alive(boss) && Alive(source);
                ray = await UpdateBeam(runner, ray, rayTotem, origin, 0, end, FireBeam, Current);
                if (now >= nextRayHit && Current())
                {
                    nextRayHit = now + 0.25;
                    await HitBeamLine(runner, rayTotem, source, origin, angle, length, 5,
                        ElementalSpellAttack(source, DamageType.Fire, 0.25, length), Current);
                }
            }
            if (now < nextPerimeterPulseAt || perimeterTotems.Count <= 1) return;
            nextPerimeterPulseAt = now + (shieldPhaseActive ? 2.6 : 3.6);
            var aim = target.Walk.Position(now);
            foreach (uint tid in perimeterTotems.ToArray())
            {
                if (!area.Monsters.TryGetValue(tid, out var tm) || !Alive(tm))
                {
                    if (tid != rayTotem) perimeterTotems.Remove(tid);
                    continue;
                }
                if (tid == rayTotem) continue;
                // Fire mortar volley targeting player vicinity
                var rng = Rng;
                var drop = RingSpot(runner, aim, rng.NextDouble() * Math.Tau, 4 + rng.NextDouble() * 10);
                await SpawnTimedEffect(runner, effects, drop, SlamMarkerArt, now + 1.25, scale: 0.95f);
                hits.Add(new(now + 1.2, tid, tm, drop, 9,
                    ElementalSpellAttack(tm, DamageType.Fire, 0.75, 9), null, FireQuakeArt, 0.95f));
            }
        }

        async Task StepCombatTotems(Player runner, SpawnedMonster boss, Player target, double now)
        {
            if (now < nextCombatTotemPulseAt || combatTotems.Count == 0) return;
            nextCombatTotemPulseAt = now + 3.2;
            var aim = target.Walk.Position(now);
            foreach (uint tid in combatTotems.ToArray())
            {
                if (!runner.Area.Monsters.TryGetValue(tid, out var tm) || !Alive(tm))
                {
                    combatTotems.Remove(tid);
                    continue;
                }
                var tpos = tm.Walk.Position(now);
                if (Distance(tpos, aim) > 40) continue;
                if (tm.Variety?.Id == SunderTotem)
                {
                    await SpawnTimedEffect(runner, effects, tpos, SunderSurgeArt, now + 0.95, scale: 1.0f);
                    hits.Add(new(now + 0.85, tid, tm, aim, 11,
                        HybridAttack(tm, DamageType.Fire, 0.6, 0.6, 11), null, FireQuakeArt, 1.0f));
                }
                else
                {
                    await SpawnTimedEffect(runner, effects, tpos, TotemSlamArt, now + 1.0, scale: 1.05f);
                    hits.Add(new(now + 0.85, tid, tm, tpos, 14,
                        PhysicalAttack(tm, 1.05, 14), null, CircleSlamArt, 1.0f));
                }
            }
        }

        async Task Cleanup(Player runner, SpawnedMonster? boss)
        {
            cleaned = true;
            shieldPhaseActive = false;
            if (boss is null && bossId != 0) area.Monsters.TryGetValue(bossId, out boss);
            if (boss is not null)
            {
                SetInvulnerable(runner, bossId, boss, false, ShieldBuffRow);
                ClearBossBarProtection(area, bossId);
            }
            hits.Clear();
            if (ray != 0) await Game.SendWorldRemoval(runner, ray, null);
            ray = 0;
            foreach (uint link in links.Values) await Game.SendWorldRemoval(runner, link, null);
            links.Clear();
            await RetireMonsters(runner, perimeterTotems);
            perimeterTotems.Clear();
            await RetireMonsters(runner, combatTotems);
            combatTotems.Clear();
            await RetireMonsters(runner, shieldTotems);
            shieldTotems.Clear();
            await ClearAllEffects(runner, effects);
            Console.WriteLine("[gateway] Tukohama defeated; totems and hazards cleared");
        }
    }
}
