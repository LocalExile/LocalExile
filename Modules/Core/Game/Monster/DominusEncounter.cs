using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using GameServer.Data.Terrain.Generation;
using static CampaignBossHelpers;
using static Game;
using static Program;

/// <summary>
/// Act 3 — The Upper Sceptre of God (<c>1_3_18_2</c>) Dominus &amp; Scion Cage controller:
/// <list type="bullet">
/// <item><b>Phase 1 (<c>Pope</c>, High Templar Dominus)</b>: Augments <c>Act3.cs</c>'s Legionnaire → Miscreation → Dominus →
/// <c>Dominusdemon</c> chain with Chilling Bond (a formation of linked totems for the skill's duration; a player on a beam
/// between two of them holds the Cold Beam debuff, without invoking the crashing native bond packet), Lightning Souls waves, and telegraphed Touch of God slams (<c>NoRewards</c> on P1).</item>
/// <item><b>Phase 2 (<c>Dominusdemon</c>, Dominus, Ascendant)</b>: Periodic Blood Rain phase where Dominus raises his
/// Proximity Shield safe bubble (<c>SetEncounterProximityShield</c> + buff 227, without Temporal Bubble slow) while
/// players outside the bubble take escalating Blood Rain Corrupted Blood physical DoT (buff 238, cleared on Blood Rain
/// end, Dominus death, <c>PlayerLeaving</c>, and module unload).</item>
/// <item><b>Upper Sceptre Scion Cage</b>: One object ID per instance, shown in each character's saved quest state; opening it sets <c>ScionUnlocked</c> (QF 531, triggering the
/// <c>UnlockScion</c> achievement) and plays Scion's global unlock dialogue audio (NPC row 58, audio 484).</item>
/// </list>
/// </summary>
public static class DominusEncounter
{
    public const string Area = "1_3_18_2";
    public const string DominusP1 = "Metadata/Monsters/Pope/Pope";
    public const string DominusP2 = "Metadata/Monsters/Dominusdemon/Dominusdemon";
    public const string ChillingBondTotem = "Metadata/Monsters/Totems/ChillingBondTotem";
    public const string MiscreationLoop = "Metadata/Monsters/DemonModular/DemonModularTowerLoop";

    public const string ScionNpcType = "Metadata/NPC/Act3/Scion";
    public const string ScionCageType = "Metadata/NPC/Act3/ScionCage";
    public const string ScionUnlockedFlag = "ScionUnlocked";
    const ushort ScionUnlockedAudioRow = 484; // NPCTextAudio 484 ScionUnlocked
    const ushort ScionFallbackNpcRow = 58;    // NPCs row 58 Metadata/NPC/Act3/Scion

    const ushort ProximityShieldBuffRow = 227; // proximity_shield_aura
    const ushort CorruptedBloodBuffRow = 238;  // corrupted_blood
    const int SafeBubbleRadius = 24;

    const string BloodSplashArt = "Metadata/Effects/Spells/monsters_effects/act3/dominus/blood_rains/bloodsplash.ao";
    const string LightningSlamArt = "Metadata/Effects/Spells/monsters_effects/act3/dominus/lightning_slam/lightningslam.ao";
    const string LightningSoulsArt = "Metadata/Effects/Spells/monsters_effects/act3/dominus/lightning_souls/lightning_souls.ao";
    const string LightningExplosionArt = "Metadata/Effects/Spells/monsters_effects/act3/dominus/lightning_souls/lightningexplosion.ao";
    const string BirdcageModel = "Metadata/Terrain/Doodads/RuinedCity/Scepter_of_god/birdcage.ao";
    const float ParagonCageLocalX = 189f;
    const float ParagonCageLocalY = 67f;
    const float ParagonCageLocalAngle = -0.987783f;

    // The client registers Door in MiscObjects. Its two states play the cage model's
    // opening animation and disable interaction once open.
    const string CageWireType = "Metadata/MiscellaneousObjects/Door";

    static readonly RuleTable<InstanceState, Fight> Fights = new();
    static readonly RuleTable<Player, Fight> PresentedCages = new();
    static readonly RuleTable<Player, BloodRainExposure> BloodExposures = new();

    sealed class BloodRainExposure
    {
        public readonly ArenaHazards.Exposure Ground = new();
        public int Stacks;
        public double NextStackAt;
        public bool BuffShown;
    }

    public static async Task OnPlayerEntered(Player player)
    {
        if (player.Layout.Id != Area || !CurrentGameWork || player.Closed || player.LeavingArea) return;
        var fight = Fights.GetValue(player.Instance, _ => new Fight(player.Area, player.Seed));
        await fight.Gate.WaitAsync();
        try { await fight.EnsureScionCageCreated(player); }
        finally { fight.Gate.Release(); }
    }

    public static async Task<bool> Use(Player player, InstanceTransfer.UseSkillOnObject use, double requestedAt)
    {
        if (player.Layout.Id != Area || !Fights.TryGetValue(player.Instance, out var fight) || fight.CageId == 0 || use.TargetId != fight.CageId)
            return false;
        var at = fight.CageAt;
        if (!TryBeginObjectWalk(player, requestedAt, at.X, at.Y, 6, out var walk)) return true;
        var (action, now, here, stop, arrive) = walk;
        if (!use.Started)
            await SendWorldRecord(player, player.Id,
                InstanceProtocol.ActionStarted(player.Id, here.X, here.Y, at.X, at.Y, use.SkillId, use.Sequence, use.Flags, targetObjectId: use.TargetId),
                null, still: () => PlayerActionCurrent(player, action));
        if (arrive > now) await AreaDelay(player, arrive - now);
        if (!PlayerActionCurrent(player, action)) return true;
        try
        {
            if (!PlayerWalk.InReach(stop, at, 7, player.Layout.Walkable)) return true;
            await fight.Gate.WaitAsync();
            try { await fight.OpenScionCage(player); }
            finally { fight.Gate.Release(); }
        }
        finally { await SendWorldRecord(player, player.Id, InstanceProtocol.ActionEnded(player.Id), null); }
        return true;
    }

    public static async Task Tick(Player player)
    {
        if (player.Layout.Id != Area || !CurrentGameWork || !player.Connection.PlayerSent || player.Closed || player.LeavingArea || player.Paused)
            return;
        if (player.PlayerLife == 0) ClearBloodRain(player);
        var fight = Fights.GetValue(player.Instance, _ => new Fight(player.Area, player.Seed));
        await fight.Gate.WaitAsync();
        try
        {
            await fight.EnsureScionCageCreated(player);
            if (IsMonsterRunner(player))
                await fight.Step(player, AreaTime(player));
        }
        finally { fight.Gate.Release(); }
    }

    public static async Task Leaving(Player player)
    {
        if (player.Layout.Id != Area) return;
        ClearBloodRain(player);
        if (!Fights.TryGetValue(player.Instance, out var fight)) return;
        await fight.Gate.WaitAsync();
        try { await fight.ReleaseColdBeam(player); }
        finally { fight.Gate.Release(); }
    }

    internal static int BloodRainStacks(Player player)
    {
        if (player.Layout.Id != Area || player.PlayerLife == 0 || !BloodExposures.TryGetValue(player, out var exp)) return 0;
        lock (exp) return exp.Stacks;
    }

    internal static void ClearBloodRain(Player player, bool resetInterval = true)
    {
        if (!BloodExposures.TryGetValue(player, out var exp)) return;
        lock (exp) ClearBloodRainLocked(player, exp, resetInterval);
    }

    static void ClearBloodRainLocked(Player player, BloodRainExposure exp, bool resetInterval)
    {
        if (!resetInterval && exp.Stacks == 0) return;
        if (exp.Stacks > 0) Array.Clear(exp.Ground.Carry);
        exp.Stacks = 0;
        if (resetInterval) exp.NextStackAt = 0;
        exp.Ground.Last = double.NaN;
        if (exp.BuffShown && !player.Closed)
        {
            exp.BuffShown = false;
            player.Area.Buffs.Clear(player.Id, CorruptedBloodBuffRow, player.Id);
        }
    }

    public static IDisposable CleanupOnUnload() => new Cleanup();
    sealed class Cleanup : IDisposable
    {
        public void Dispose()
        {
            foreach (var (instance, fight) in Fights) fight.StopAndClear(instance.World);
            foreach (var pair in BloodExposures) ClearBloodRain(pair.Key);
        }
    }

    sealed record DelayedHit(double At, (int X, int Y) Spot, double Radius, string BurstAo, DamageType Element, double Scale, uint SourceId, SpawnedMonster Source);

    sealed class Fight
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        readonly GameArea area;
        readonly List<TimedEffect> effects = [];
        readonly List<DelayedHit> hits = [];
        readonly HashSet<uint> totems = [];
        readonly HashSet<Player> beamFailed = []; // logged once until an update succeeds
        readonly HashSet<uint> p2Adds = [];
        readonly (int X, int Y, float Rotation)? cagePlacement;
        readonly List<(int X, int Y)> towerLoopSpawners;

        public uint CageId;
        public (int X, int Y) CageAt;
        float cageRotation;
        int cageTransitionIdx = -1;

        bool p1Initialized, p1Cleaned;
        uint p1BossId;
        double nextTotemAt, totemsEndAt, nextSoulsAt, nextTouchAt;
        readonly object beamHolder = new();
        readonly HashSet<Player> beamed = [];
        IReadOnlyDictionary<uint, int> beamStats = new Dictionary<uint, int>();

        bool p2Initialized, p2Cleaned, bloodRainActive;
        uint p2BossId;
        double nextBloodRainAt, bloodRainEndsAt, nextSplashAt, nextAddAt;
        volatile bool stopped; // set by the module unload, off the gate

        public Fight(GameArea area, uint seed)
        {
            this.area = area;
            var placements = LoadAreaPlacements(Area, seed);
            cagePlacement = placements.Of(ScionCageType).FirstOrDefault() is { } c
                ? (c.X, c.Y, c.Rotation)
                : ResolveParagonCagePlacement(seed);
            towerLoopSpawners = [.. placements.Of("Metadata/Monsters/Demonmodular/TowerSpawners/TowerSpawnerLoop").Select(s => (s.X, s.Y))];
        }

        static (int X, int Y, float Rotation)? ResolveParagonCagePlacement(uint seed)
        {
            if (ServerLevels.For(Area, seed) is not { } level) return null;
            foreach (var record in level.Records)
                foreach (var room in record.Rooms)
                {
                    if (room.Orientation is < 0 or > 7) continue;
                    string path = room.Room.Path ?? "";
                    if (!path.EndsWith("/brasstube_paragon_1.arm", StringComparison.OrdinalIgnoreCase)
                        && !path.EndsWith("/brasstube_paragon_2.arm", StringComparison.OrdinalIgnoreCase))
                        continue;
                    var doodad = room.Room.Doodads.FirstOrDefault(d =>
                        d.Model.EndsWith("/birdcage_open.ao", StringComparison.OrdinalIgnoreCase));
                    var (x, y, angle) = doodad is not null
                        ? AreaObjects.Place(room, doodad.X, doodad.Y, doodad.Angle)
                        : AreaObjects.Place(room, ParagonCageLocalX, ParagonCageLocalY, ParagonCageLocalAngle);
                    return (x, y, angle);
                }
            return null;
        }

        static (int X, int Y) FallbackCageSpot(Player player)
        {
            var candidates = player.Layout.AreaTransitions
                .Select(t => t.Transition)
                .Where(t => !string.Equals(AreaTransitionCatalog.IdOf(t.DestinationHash16), "1_3_18_1", StringComparison.OrdinalIgnoreCase))
                .ToList();
            var stairs = candidates
                .Where(t => t.TeleportTo.HasValue)
                .OrderByDescending(t => Distance((t.GridX, t.GridY), (player.Layout.SpawnX, player.Layout.SpawnY)))
                .FirstOrDefault()
                ?? candidates
                    .OrderByDescending(t => Distance((t.GridX, t.GridY), (player.Layout.SpawnX, player.Layout.SpawnY)))
                    .FirstOrDefault();
            return stairs is not null
                ? WalkableNear(player, (stairs.GridX, stairs.GridY))
                : WalkableNear(player, (player.Layout.SpawnX + 12, player.Layout.SpawnY + 8));
        }

        public void StopAndClear(InstanceWorld world)
        {
            stopped = true;
            // The unload runs off the gate, so a tick may be changing the set.
            Player[] held;
            lock (beamed) { held = [.. beamed]; beamed.Clear(); beamFailed.Clear(); }
            // Each release on the player's frame, as the tick's: never beside a hold changing its debuff list.
            foreach (var p in held) _ = p.Frames.Run(() => ReleaseOnUnload(p));
            // The instance and its replay records survive a reload. Retire this cast on the area's frame,
            // where an in-flight spawn has either registered its id or seen stopped at admission.
            if (area.Driven && !area.Owned) area.Defer(Retire);
            else Retire(area);

            void Retire(GameArea current)
            {
                RetireMonsters(current, world, totems);
                totems.Clear();
                if (!bloodRainActive || p2BossId == 0 || !current.Monsters.TryGetValue(p2BossId, out var b)) return;
                bloodRainActive = false;
                SetEncounterProximityShield(current, b, 0);
                current.Buffs.Clear(p2BossId, ProximityShieldBuffRow, p2BossId);
            }
        }

        // Nobody awaits the unload's release: a failure is logged here, not left unobserved.
        internal async Task ReleaseOnUnload(Player p)
        {
            try { await ReleasePlayerDebuff(p, beamHolder); }
            catch (Exception ex) { Console.WriteLine($"[gateway] Dominus: Cold Beam release on unload failed: {ex.Message}"); }
        }

        public async Task EnsureScionCageCreated(Player player)
        {
            if (PresentedCages.TryGetValue(player, out var seen) && ReferenceEquals(seen, this)) return;
            var info = QuestObjectTypes.Find(CageWireType);
            if (info is null || !QuestObject.CanSerialize(info.Components))
                return;
            if (CageId == 0)
            {
                cageTransitionIdx = QuestObject.TransitionableIndex(info.Components);
                if (cagePlacement is { } placed)
                {
                    CageAt = (placed.X, placed.Y);
                    cageRotation = placed.Rotation;
                }
                else
                {
                    CageAt = FallbackCageSpot(player);
                    cageRotation = 0f;
                }
                CageId = player.TakeObjectId();
            }
            bool opened = ClientHasQuestFlag(player, ScionUnlockedFlag);
            var model = QuestObjectTypes.Find(ScionCageType)?.AnimatedModel ?? BirdcageModel;
            var blob = new QuestObject(CageAt.X, CageAt.Y, info.Components, Rotation: cageRotation, Model: model, TransitionState: (byte)(opened ? 2 : 1)).Blob();
            var previousView = Program.ViewOf.Value;
            Program.ViewOf.Value = player;
            try
            {
                if (await SendWorldCreate(player, CageId,
                    () => InstanceEntities.CreateObject(CageId, InstanceEntities.ObjectTypeHash(CageWireType), blob),
                    $"0x02bb ScionCage 0x{CageId:x} at ({CageAt.X}, {CageAt.Y}), opened={opened}", wake: true, awaitBirth: false))
                    PresentedCages.AddOrUpdate(player, this);
            }
            finally { Program.ViewOf.Value = previousView; }
        }

        public async Task OpenScionCage(Player player)
        {
            if (ClientHasQuestFlag(player, ScionUnlockedFlag)) return;
            await SetQuestFlags(player, [ScionUnlockedFlag]);
            UnlockAccountScion(player);
            var previousView = Program.ViewOf.Value;
            Program.ViewOf.Value = player;
            try
            {
                if (cageTransitionIdx >= 0)
                    await SendWorldRecord(player, CageId, InstanceEntities.TransitionableUpdate(CageId, (byte)cageTransitionIdx, 2),
                        $"0x02bc ScionCage 0x{CageId:x} opened");
            }
            finally { Program.ViewOf.Value = previousView; }
            ushort scionRow = Npcs.Find(ScionNpcType) is { } npc ? (ushort)npc.Row : ScionFallbackNpcRow;
            await Send(player, InstanceNpcs.TextAudio(0, scionRow, ScionUnlockedAudioRow), "0x01c7 Scion unlocked dialogue");
            await Send(player, InstanceChat.ChatLine("You have freed the Scion! The Scion class is now unlocked."), null);
        }

        public async Task Step(Player runner, double now)
        {
            if (stopped || !CurrentGameWork || runner.Paused) return;
            await ExpireEffects(runner, effects, now);
            await StepDelayedHits(runner, now);

            var p1Entry = runner.Area.Monsters.FirstOrDefault(p => p.Value.Variety?.Id == DominusP1);
            if (p1Entry.Value is { } p1 && Alive(p1))
                await StepPhase1(runner, p1Entry.Key, p1, now);
            else if (p1Initialized && !p1Cleaned)
                await CleanupPhase1(runner);

            var p2Entry = runner.Area.Monsters.FirstOrDefault(p => p.Value.Variety?.Id == DominusP2);
            if (p2Entry.Value is { } p2)
            {
                if (Alive(p2))
                    await StepPhase2(runner, p2Entry.Key, p2, now);
                else if (!p2Cleaned)
                    await CleanupPhase2(runner);
            }
        }

        async Task StepPhase1(Player runner, uint bossId, SpawnedMonster boss, double now)
        {
            p1BossId = bossId;
            boss.NoRewards = true;
            var pos = boss.Walk.Position(now);
            // Expiry and the beams run before the target check, so totems expire and the debuff ends with nobody in range.
            if (totems.Count > 0 && now >= totemsEndAt)
            {
                await RetireMonsters(runner, totems);
                totems.Clear();
                Console.WriteLine($"[gateway] Dominus 0x{bossId:x}: Chilling Bond totems expire");
            }

            // The beams link the totems to each other, not to Dominus (poewiki Cold Beam). A player on one holds the
            // Cold Beam debuff (BuffDefinitions chilling_bond_in_beam): its slow, cold degeneration and stun recovery.
            var living = totems
                .Select(id => runner.Area.Monsters.TryGetValue(id, out var t) && Alive(t) ? ((int X, int Y)?)t.Walk.Position(now) : null)
                .OfType<(int X, int Y)>().ToArray();
            var listed = ActivePlayers(runner);
            foreach (var p in listed)
            {
                var at = p.Walk.Position(now);
                // No pause test: a stopped clock returns above; nobody pauses with another player here (SetPaused).
                // Grace: a player back through a portal onto a standing beam is not hit, like Blood Rain and the hits.
                await UpdateColdBeam(p, p.PlayerLife > 0 && !InGracePeriod(p) && OnBeam(at, living), bossId);
            }
            await ReleaseUnlisted(listed, bossId);
            // The target after the awaits above, so the ring is not raised around a player who left or died meanwhile.
            var target = NearestLivingTarget(runner, pos, now, maxRange: 115, awakeId: bossId);

            if (target is null) return;

            if (!p1Initialized)
            {
                p1Initialized = true;
                nextTotemAt = now + 5;
                nextSoulsAt = now + 8;
                nextTouchAt = now + 12;
                Console.WriteLine($"[gateway] Dominus P1 controller active for 0x{bossId:x}");
            }

            if (now >= nextTotemAt && totems.Count == 0)
            {
                // Chilling Bond (GrantedEffects DominusChillingBond): number_of_totems_summoned_in_formation linked totems
                // at once for base_totem_duration. shortcut: the 16 s recast and the ring around the target are ESTIMATED
                // (no source gives Dominus's cast rate or the formation's shape); replace when a retail trace shows them.
                var bond = ChillingBond(SkillsFor(runner), boss.Level);
                nextTotemAt = now + 16;
                if (bond.Count > 0) // no skill row: no cast
                {
                    totemsEndAt = now + bond.Seconds;
                    var center = target.Walk.Position(now);
                    double start = AreaRng(runner).NextDouble() * Math.Tau;
                    for (int i = 0; i < bond.Count; i++)
                        await SpawnAdd(runner, ChillingBondTotem, boss.Level,
                            RingSpot(runner, center, start + i * Math.Tau / bond.Count, 14), bossId, totems,
                            ownedCurrent: () => !stopped && !p1Cleaned && Alive(boss));
                    beamStats = bond.BeamStats;
                    Console.WriteLine($"[gateway] Dominus 0x{bossId:x}: Chilling Bond raises {totems.Count}/{bond.Count} totems for {bond.Seconds:0.#} s");
                }
            }

            if (now >= nextSoulsAt)
            {
                nextSoulsAt = now + 9.5;
                var aim = target.Walk.Position(now);
                var rng = AreaRng(runner);
                for (int i = 0; i < 3; i++)
                {
                    var spot = RingSpot(runner, aim, rng.NextDouble() * Math.Tau, 5 + i * 4);
                    await SpawnTimedEffect(runner, effects, spot, LightningSoulsArt, now + 1.5, scale: 1.0f);
                    hits.Add(new(now + 1.4, spot, 10, LightningExplosionArt, DamageType.Lightning, 1.15, bossId, boss));
                }
            }

            if (now >= nextTouchAt)
            {
                nextTouchAt = now + 14;
                var aim = target.Walk.Position(now);
                await SpawnTimedEffect(runner, effects, aim, LightningSlamArt, now + 2.2, scale: 1.25f);
                hits.Add(new(now + 1.75, aim, 16, LightningSlamArt, DamageType.Lightning, 1.85, bossId, boss));
            }
        }

        public Task ReleaseColdBeam(Player p)
        {
            bool was;
            lock (beamed) { was = beamed.Remove(p); beamFailed.Remove(p); }
            return was ? ReleasePlayerDebuff(p, beamHolder) : Task.CompletedTask;
        }

        // One player's send failing must not stop the beam for the others or the rest of the tick.
        // A held player missing from the tick's list (resync, leaving) is released too, so the debuff ends with the totems.
        internal async Task ReleaseUnlisted(IEnumerable<Player> listed, uint bossId)
        {
            Player[] unlisted;
            var keep = listed.ToHashSet();
            lock (beamed) unlisted = [.. beamed.Except(keep)];
            foreach (var p in unlisted) await UpdateColdBeam(p, false, bossId);
            // A failed player who is gone (no longer listed, nothing held) is forgotten, not kept until the fight ends.
            lock (beamed) beamFailed.RemoveWhere(p => !keep.Contains(p) && !beamed.Contains(p));
        }

        // An unload during a hold already emptied beamed: release the holder here, nobody else would.
        internal async Task ReleaseIfStopped(Player p)
        {
            if (!stopped) return;
            lock (beamed) beamed.Remove(p);
            await ReleasePlayerDebuff(p, beamHolder);
        }

        // A stopped fight (module unload mid-tick) only releases: its holder would never be released again.
        internal async Task UpdateColdBeam(Player p, bool inBeam, uint bossId)
        {
            try
            {
                if (inBeam && !stopped && !p.Closed && !p.LeavingArea)
                {
                    lock (beamed) beamed.Add(p);
                    await HoldPlayerDebuff(p, beamHolder, ColdBeamBuffRow, bossId, beamStats);
                    await ReleaseIfStopped(p);
                }
                else await ReleaseColdBeam(p);
                lock (beamed) beamFailed.Remove(p);
            }
            catch (Exception ex)
            {
                bool first;
                lock (beamed) first = beamFailed.Add(p);
                if (first) Console.WriteLine($"[gateway] Dominus 0x{bossId:x}: Cold Beam update failed: {ex.Message}");
            }
        }

        async Task CleanupPhase1(Player runner)
        {
            p1Cleaned = true;
            // Everyone held, not just who is listed now; one failing release must not leave the totems standing.
            Player[] held;
            lock (beamed) held = [.. beamed];
            foreach (var p in held) await UpdateColdBeam(p, false, p1BossId);
            await RetireMonsters(runner, totems);
            totems.Clear();
            hits.RemoveAll(h => h.SourceId == p1BossId);
        }

        async Task StepPhase2(Player runner, uint bossId, SpawnedMonster boss, double now)
        {
            p2BossId = bossId;
            var pos = boss.Walk.Position(now);
            var players = ActivePlayers(runner);
            var target = NearestLivingTarget(runner, pos, now, maxRange: 130, awakeId: bossId);

            if (!p2Initialized)
            {
                p2Initialized = true;
                nextBloodRainAt = now + 10;
                nextAddAt = now + 9;
                Console.WriteLine($"[gateway] Dominus P2 (Ascendant) controller active for 0x{bossId:x}");
            }

            if (target is null)
            {
                if (bloodRainActive) EndBloodRain(runner, bossId, boss);
                return;
            }

            if (!bloodRainActive && now >= nextBloodRainAt)
            {
                bloodRainActive = true;
                bloodRainEndsAt = now + 8.5;
                nextSplashAt = now;
                SetEncounterProximityShield(runner.Area, boss, SafeBubbleRadius);
                runner.Area.Buffs.Set(bossId, new(ProximityShieldBuffRow, bossId, U68: Buff.Seconds(8.5)));
                Console.WriteLine($"[gateway] Dominus Ascendant 0x{bossId:x}: Blood Rain begins (safe bubble radius {SafeBubbleRadius})");
            }

            if (bloodRainActive)
            {
                if (now >= bloodRainEndsAt)
                {
                    EndBloodRain(runner, bossId, boss);
                    nextBloodRainAt = now + 17;
                }
                else
                {
                    if (now >= nextSplashAt)
                    {
                        nextSplashAt = now + 0.9;
                        var rng = AreaRng(runner);
                        for (int i = 0; i < 3; i++)
                        {
                            var splash = RingSpot(runner, pos, rng.NextDouble() * Math.Tau, SafeBubbleRadius + 8 + rng.NextDouble() * 24);
                            await SpawnTimedEffect(runner, effects, splash, BloodSplashArt, now + 1.2, scale: 1.0f);
                        }
                    }
                    await TickBloodRainDamage(runner, boss, pos, players, now);
                }
            }
            else
            {
                foreach (var p in players)
                    ClearBloodRain(p);
            }

            if (now >= nextAddAt)
            {
                nextAddAt = now + 14;
                int living = p2Adds.Count(id => runner.Area.Monsters.TryGetValue(id, out var m) && Alive(m));
                if (living < 4)
                {
                    var rng = AreaRng(runner);
                    var spot = towerLoopSpawners.Count > 0
                        ? towerLoopSpawners[rng.Next(towerLoopSpawners.Count)]
                        : RingSpot(runner, pos, rng.NextDouble() * Math.Tau, 24);
                    await SpawnAdd(runner, MiscreationLoop, boss.Level, spot, bossId, p2Adds,
                        ownedCurrent: () => !stopped && !p2Cleaned);
                }
            }
        }

        async Task TickBloodRainDamage(Player runner, SpawnedMonster boss, (int X, int Y) bossPos, Player[] players, double now)
        {
            var (min, max) = Monsters.BaseDamage(boss.Variety!, boss.Level) ?? (25, 35);
            double perStackDps = (min + max) * 0.22;

            foreach (var p in players)
            {
                if (p.PlayerLife == 0 || p.Paused || InGracePeriod(p))
                {
                    ClearBloodRain(p);
                    continue;
                }
                var exp = BloodExposures.GetValue(p, _ => new());
                var stats = CharacterPlayerStats(p);
                bool immune = stats.GetValueOrDefault(Stat.ImmuneToCorruptedBlood) != 0
                    || stats.GetValueOrDefault(Stat.CannotBeInflictedByCorruptedBlood) != 0
                    || stats.GetValueOrDefault(Stat.BaseCannotBeDamaged) != 0;
                bool outsideBubble = Distance(p.Walk.Position(now), bossPos) > SafeBubbleRadius;
                int activeStacks;
                lock (exp)
                {
                    if (immune || CorruptedBloodProtected(p, now))
                    {
                        ClearBloodRainLocked(p, exp, resetInterval: true);
                        continue;
                    }

                    if (outsideBubble && now >= exp.NextStackAt)
                    {
                        exp.NextStackAt = now + 1.0;
                        int stacks = CorruptedBloodStacks(p, now);
                        bool prevented = stacks >= 5 && stats.GetValueOrDefault(Stat.CannotGainCorruptedBloodWhileYouHaveAtLeast5Stacks) != 0;
                        if (exp.Stacks < 10 && !prevented)
                        {
                            if (exp.Stacks == 0) exp.Ground.Last = double.NaN;
                            exp.Stacks++;
                            exp.BuffShown = true;
                            p.Area.Buffs.Set(p.Id, new(CorruptedBloodBuffRow, p.Id, Stacks: (ushort)exp.Stacks, U68: Buff.Seconds(3)));
                        }
                    }
                    else if (!outsideBubble && exp.Stacks > 0)
                    {
                        ClearBloodRainLocked(p, exp, resetInterval: true);
                    }

                    activeStacks = exp.Stacks;
                }

                if (activeStacks > 0)
                {
                    double dps = perStackDps * activeStacks;
                    await ArenaHazards.Ground(p, exp.Ground, now, (_, _) => DamagePacket.Of(DamageType.Physical, dps, dps),
                        () => !stopped && Alive(boss) && bloodRainActive && BloodRainStacks(p) > 0 && !CorruptedBloodProtected(p, now));
                }
            }
        }

        void EndBloodRain(Player runner, uint bossId, SpawnedMonster boss)
        {
            bloodRainActive = false;
            SetEncounterProximityShield(runner.Area, boss, 0);
            runner.Area.Buffs.Clear(bossId, ProximityShieldBuffRow, bossId);
            foreach (var p in ActivePlayers(runner))
                ClearBloodRain(p);
        }

        async Task CleanupPhase2(Player runner)
        {
            p2Cleaned = true;
            if (p2BossId != 0 && runner.Area.Monsters.TryGetValue(p2BossId, out var b))
                EndBloodRain(runner, p2BossId, b);
            else
                foreach (var p in ActivePlayers(runner)) ClearBloodRain(p);
            await RetireMonsters(runner, p2Adds);
            p2Adds.Clear();
            hits.Clear();
            await ClearAllEffects(runner, effects);
            Console.WriteLine("[gateway] Dominus Ascendant defeated; Blood Rain and adds cleared");
        }

        async Task StepDelayedHits(Player runner, double now)
        {
            if (hits.Count == 0) return;
            var players = ActivePlayers(runner).Where(p => p.PlayerLife > 0 && !p.Paused && !InGracePeriod(p)).ToArray();
            for (int i = hits.Count - 1; i >= 0; i--)
            {
                var h = hits[i];
                if (now < h.At) continue;
                hits.RemoveAt(i);
                if (!Alive(h.Source)) continue;
                await SpawnTimedEffect(runner, effects, h.Spot, h.BurstAo, now + 1.1, scale: 1.2f);
                var atk = ElementalSpellAttack(h.Source, h.Element, h.Scale, h.Radius);
                foreach (var p in players)
                    await ArenaHazards.Hit(p, h.SourceId, h.Source, atk, at => Distance(at, h.Spot) <= h.Radius, () => !stopped);
            }
        }
    }

    const ushort ColdBeamBuffRow = 223; // BuffDefinitions chilling_bond_in_beam, "Cold Beam"
    // shortcut: ESTIMATED beam half-width in cells (no source gives the beam's width); replace from a retail trace.
    const double BeamHalfWidth = 6.0;

    /// <summary>The bond one cast raises: how many totems, for how long (seconds), and the Cold Beam stats.</summary>
    internal sealed record Bond(int Count, double Seconds, IReadOnlyDictionary<uint, int> BeamStats);

    /// <summary>Dominus's Chilling Bond at his level (GrantedEffects DominusChillingBond):
    /// <c>number_of_totems_summoned_in_formation</c> totems for <c>base_totem_duration</c>, the beam giving
    /// chilling_bond_in_beam's stats from the skill's (its cold degeneration from
    /// <c>base_cold_damage_to_deal_per_minute</c>). A missing stat: poewiki's 3 totems for 10 s; values kept to
    /// 2-8 totems and 1-60 s (data from overlays or mods). Without the skill row no totems: a beam without its stats
    /// would neither slow nor hurt.</summary>
    internal static Bond ChillingBond(SkillCatalog catalog, int monsterLevel)
    {
        int effect = catalog.EffectRow("DominusChillingBond");
        if (effect < 0) return new(0, 0, new Dictionary<uint, int>());
        var stats = new Dictionary<uint, int>();
        foreach (var (id, value) in catalog.EffectStats(effect, catalog.MonsterEffectLevel(effect, monsterLevel)))
            stats[id] = value;
        var (count, seconds) = BondSize(stats.GetValueOrDefault(Stat.NumberOfTotemsSummonedInFormation, 3),
            stats.GetValueOrDefault(Stat.BaseTotemDuration, 10000));
        return new(count, seconds, ActionClasses.BuffStats(ColdBeamBuffRow, id => stats.GetValueOrDefault(id)));
    }

    internal static (int Count, double Seconds) BondSize(int count, int ms) =>
        (Math.Clamp(count, 2, 8), Math.Clamp(ms, 1000, 60000) / 1000d);

    /// <summary>Whether a spot is on a beam between any two of the totems.</summary>
    internal static bool OnBeam((int X, int Y) at, IReadOnlyList<(int X, int Y)> totems)
    {
        for (int i = 0; i < totems.Count; i++)
            for (int j = i + 1; j < totems.Count; j++)
                if (DistanceToSegment(at, totems[i], totems[j]) <= BeamHalfWidth) return true;
        return false;
    }

    static double DistanceToSegment((int X, int Y) p, (int X, int Y) a, (int X, int Y) b)
    {
        double vx = b.X - a.X, vy = b.Y - a.Y;
        double len2 = vx * vx + vy * vy;
        if (len2 <= 1e-6) return Distance(p, a);
        double t = Math.Clamp(((p.X - a.X) * vx + (p.Y - a.Y) * vy) / len2, 0, 1);
        double px = a.X + t * vx, py = a.Y + t * vy;
        double dx = p.X - px, dy = p.Y - py;
        return Math.Sqrt(dx * dx + dy * dy);
    }
}
