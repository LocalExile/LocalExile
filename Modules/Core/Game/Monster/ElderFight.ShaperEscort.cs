using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;
using static Game;

// Absence of Value and Meaning after the first phase: the Shaper's four restraints, the unstable Elder and his last
// shockwave. The places are the arena's own objects (arena_1.arm): ElderSeal, ElderSeal2..4 are the restraints in the
// order west, east, south, north; ElderSealSpawner1..4 the Null Portals of each (2, 2, 3 and 4 of them).
sealed partial class ElderFight
{
    const int ShaperEscortRow = 5282, FirstPortalRow = 6474, SpawnRow = 6479, WitnessRow = 6484;
    const int UnstableSpawnRow = 6481, UnstableWitnessRow = 6486;
    const double RestraintSeconds = 35, PortalReviveSeconds = 5;
    // From a live video: he stands 16 cells inside the restraint he closes, a pulse every 2 s, the last shockwave 5.2 s
    // after Zana's call. Not in any source, chosen: how often a portal sends a monster and how many may be up.
    const double PortalEvery = 7, ShaperOffset = 16, UnstablePortalEvery = 12;
    const int MaxEscortAdds = 8, MaxUnstablePortals = 3, MaxUnstableAdds = 8;
    const double BlastWarning = 5.2, ZanaOffset = 45, ZanaArrivesPercent = 8, PulseEvery = 2, PulseDamage = 0.3;
    // Meant to kill: 100 times a ring's hit still does after the 90% cap on physical damage reduction.
    const double LastBlastDamage = 100;
    const string UnstableArt = "Metadata/Effects/Spells/monsters_effects/AtlasofWorldsBosses/Elder/idle_unstable/idle_unstable.ao";
    const string LastBlastArt = "Metadata/Effects/Spells/monsters_effects/AtlasofWorldsBosses/Elder/death_explosion/nova/nova.ao";
    // Live he is another variety by then (TheElderUnstable.ot): his loot lies there once his 4 s death clip has ended.
    static readonly IReadOnlyDictionary<uint, int> UnstableStats = new Dictionary<uint, int> { [Stat.MonsterDelayItemDropsMillis] = 4000 };
    static readonly string[] SealNames = ["ElderSeal", "ElderSeal2", "ElderSeal3", "ElderSeal4"];
    static readonly (int X, int Y)[] SealOffsets = [(-58, 58), (57, -58), (-58, -58), (57, 58)];

    readonly List<EscortPortal> escortPortals = [];
    readonly List<EscortAdd> escortAdds = [];
    readonly List<uint> playerAdds = [];
    uint escortShaper;
    // The actor behind the id: whether he lives is read from him, so neither a refused create nor a player on the way out
    // looks like his death.
    SpawnedMonster? shaper;
    (int X, int Y) escortAt, escortFacing;
    int escortStep, restraint = -1, sent;
    double escortStepAt, escortClock, escortSeen, bindUntil, nextPlace;
    bool unstable, chained, stanceOwed;
    double stanceUntil;
    // The arena's own server-only objects: the rune circle that chains him and the four restraints.
    uint rune;
    readonly uint[] seals = new uint[4];
    enum RuneClip : uint { Appear, BreakingFree, Fade, Idle, Restrained }
    enum SealState { Emerge = 1, Beam = 2, Submerge = 3, SubmergeBeam = 4 }
    double nextPulse, nextUnstablePortal;

    sealed class EscortPortal
    {
        internal uint Id;
        internal int Row;
        internal (int X, int Y) At;
        internal double Next, DownAt;
    }

    sealed class EscortAdd
    {
        internal uint Id;
        internal double Ready, Contact;
        internal int Generation;
        internal ushort Sequence;
    }

    internal static bool UsesShaperEscort(string? areaId, MonsterCatalog.Variety variety) =>
        areaId == "MapWorldsElderArena" && variety.Id == AtlasBosses.Elder;

    /// <summary>The escort's result is the boss's own life gate, so it outlives a module reload: a closed 25% gate stays
    /// with the last one at 1%, and a Shaper who falls takes the whole gate with him (<see cref="FinishEscort"/>).</summary>
    internal static bool ShaperSurvived(SpawnedMonster elder) => elder.LifePhases is { Completed: > 0 };

    bool ShaperFell => shaper is { Dead: true } or { Life: 0 };

    (int X, int Y) SealAt(Player player, int index)
    {
        if (CampaignBossHelpers.AreaPlacements(player).Of(ArenaObjects + SealNames[index]).FirstOrDefault() is { } seal) return (seal.X, seal.Y);
        var centre = Stage(player);
        return (centre.X + SealOffsets[index].X, centre.Y + SealOffsets[index].Y);
    }

    async Task Rune(Player player, RuneClip clip)
    {
        await Shown(async () =>
        {
            if (rune == 0 && MemoryArena.Points(player, ArenaObjects + "ElderRuneCircle").FirstOrDefault() is { } at)
                rune = await MemoryArena.Spawn(player, at);
            if (rune != 0) await SendWorldRecord(player, rune, InstanceProtocol.AnimationUpdate(rune, 0, (uint)clip, 1f), null);
        });
        Log($"rune circle 0x{rune:x}: {clip}");
    }

    async Task Seal(Player player, int index, SealState state)
    {
        string type = ArenaObjects + SealNames[index];
        await Shown(async () =>
        {
            if (seals[index] == 0 && MemoryArena.Points(player, type).FirstOrDefault() is { } at)
                seals[index] = await MemoryArena.Spawn(player, at);
            if (seals[index] != 0) await MemoryArena.SetState(player, seals[index], type, "activated", (int)state);
        });
        Log($"restraint object {index + 1} 0x{seals[index]:x}: {state}");
    }

    async Task EndSeals(Player player, SealState state)
    {
        for (int i = 0; i < seals.Length; i++)
            if (seals[i] != 0) await Seal(player, i, state);
    }

    // ---- 25% life: the Shaper binds him

    async Task ShaperEscort(Player player, double now)
    {
        // The restraints count only the time someone is there: the fight waits out a wipe.
        double dt = Math.Clamp(now - escortSeen, 0, 0.5);
        escortSeen = now;
        var centre = Stage(player);
        switch (escortStep)
        {
            case 0:
                if (bindUntil == 0)
                {
                    bindUntil = now + 3;
                    later.Clear();
                    siphonDamage = DamagePacket.Empty;
                    // Immune without the glass shield art: live only the rune circle's chains hold him.
                    CampaignBossHelpers.SetInvulnerable(player, id, boss, true, ImmunityRow);
                    await ClearPropagators();
                }
                // "injured": the clip brings the Shaper at 1.66 s and moves the Elder to the middle at 2.19 s.
                if (!await Basic(player, "ChangeToStance2") && now < bindUntil) return;
                escortStep = 1;
                escortStepAt = now + 1.66;
                Log($"bound at {boss.Life}/{boss.MaxLife} life");
                return;
            case 1 when now >= escortStepAt:
                if (Monsters.Find(ShaperEscortRow) is not { Supported: true }) { await FinishEscort(player, now, survived: false); return; }
                var here = boss.Walk.Position(now);
                if (!await PlaceShaper(player, player.Layout.Near((here.X + 10, here.Y + 6)), here, channel: false)) return;
                escortStep = 2;
                escortStepAt = now + 0.53;
                return;
            case 2 when now >= escortStepAt:
                escortStep = 3;
                await Shown(() => Teleport(player, centre, now));
                await Rune(player, RuneClip.Appear);
                return;
            case 3: break;
            default: return;
        }

        if (ShaperFell)
        {
            await FinishEscort(player, now, survived: false);
            return;
        }
        if (shaper is null || !ReferenceEquals(area.Monsters.GetValueOrDefault(escortShaper), shaper))
        {
            await PlaceShaper(player, escortAt, escortFacing, channel: restraint >= 0);
            return;
        }
        int step = (int)(escortClock / RestraintSeconds);
        if (step >= SealNames.Length)
        {
            await FinishEscort(player, now, survived: true);
            return;
        }
        if (step != restraint) { await BeginRestraint(player, step, now); return; }
        escortClock += dt;
        if (!chained && escortClock >= 4)
        {
            chained = true;
            await Rune(player, RuneClip.Restrained);
        }

        // The tentacle whip joins from the third restraint.
        if (restraint >= 2 && now >= nextTentacles && Fighters() is { Length: > 0 } whipped)
        {
            nextTentacles = now + 10;
            await Tentacles(whipped[AreaRng(player).Next(whipped.Length)], now, 3, clip: false);
        }
        await StepPortals(player, now, MaxEscortAdds, EmitAtShaper);
        foreach (var add in escortAdds.ToArray())
        {
            if (!area.Monsters.TryGetValue(add.Id, out var attacker) || attacker.Dead || attacker.Life == 0) { escortAdds.Remove(add); continue; }
            if (shaper.Dead) break;
            await AdvancePropagator(player, add, attacker, shaper, now);
        }
    }

    async Task BeginRestraint(Player player, int step, double now)
    {
        var centre = Stage(player);
        var seal = SealAt(player, step);
        double length = Math.Max(1, Distance(centre, seal));
        var beside = player.Layout.Near((seal.X - (int)Math.Round((seal.X - centre.X) / length * ShaperOffset),
            seal.Y - (int)Math.Round((seal.Y - centre.Y) / length * ShaperOffset)));
        // The clock stands still until he is there.
        if (!await PlaceShaper(player, beside, seal, channel: true)) return;
        int finished = restraint;
        restraint = step;
        // The finished restraint's beam holds him from now on.
        if (finished >= 0) await Seal(player, finished, SealState.Beam);
        await ClosePortals();
        await Seal(player, step, SealState.Emerge);
        var spots = CampaignBossHelpers.AreaPlacements(player).Of($"{ArenaObjects}ElderSealSpawner{step + 1}").Select(p => (p.X, p.Y)).ToList();
        if (spots.Count == 0) spots = [(centre.X + 30, centre.Y), (centre.X - 30, centre.Y)];
        foreach (var spot in spots) await OpenPortal(player, FirstPortalRow + step, spot, now);
        Log($"restraint {step + 1} of 4 at {seal}: Shaper at {beside}, {spots.Count} null portals, his life {ShaperLife()}");
    }

    string ShaperLife() => shaper is { } s ? $"{s.Life}/{s.MaxLife}" : "gone";

    /// <summary>Stands the Shaper somewhere, facing a cell. An actor has no packet to turn it, so he is made again with the
    /// life he had, under his own blink. The one before stays until the new one stands: false when the create was refused,
    /// and the caller comes back.</summary>
    async Task<bool> PlaceShaper(Player player, (int X, int Y) at, (int X, int Y) facing, bool channel)
    {
        double now = AreaTime(player);
        if (now < nextPlace || Monsters.Find(ShaperEscortRow) is not { Supported: true } variety) return false;
        nextPlace = now + 0.25;
        var old = shaper;
        uint oldId = escortShaper;
        uint made = await Create(admitted => SpawnMonster(player, variety, boss.Level, MonsterRarity.Normal, at.X, at.Y, log: false, friendly: true,
            scripted: true, damagedLife: old?.Life, rotation: MathF.Atan2(facing.X - at.X, at.Y - facing.Y),
            owned: (id, actor) => { admitted(id); actor.NoRewards = true; }, ownedCurrent: () => !boss.Dead, instanceOwned: true,
            shape: actor => actor with { StateMachine = actor.StateMachine?.Set("beam", channel ? 1 : 0) }));
        if (made == 0 || !area.Monsters.TryGetValue(made, out var body))
        {
            Log("the Shaper cannot be placed yet");
            return false;
        }
        // He was hit for the last time while the new one was on its way.
        if (ShaperFell) { await RetireActors(made); return false; }
        var left = escortAt;
        (shaper, escortShaper, escortAt, escortFacing) = (body, made, at, facing);
        nextPlace = 0;
        foreach (var add in escortAdds) add.Contact = 0;
        if (old is not null)
        {
            if (old.Life < body.Life)
            {
                body.Life = old.Life;
                await Shown(() => SendWorldRecord(player, made, InstanceProtocol.LifeUpdate(made, body.Life), null));
            }
            await Effect(player, left, AtlasBosses.ShaperTeleportArt, 1.2);
            await RetireActors(oldId);
        }
        await Effect(player, at, AtlasBosses.ShaperTeleportArt, 1.2);
        return true;
    }

    // The outcome is settled before anything is shown.
    async Task FinishEscort(Player player, double now, bool survived)
    {
        Log(survived ? $"all four restraints closed, Shaper {ShaperLife()}: the Elder is unstable" : "the Shaper fell: the Elder is free");
        CampaignBossHelpers.SetInvulnerable(player, id, boss, false, ImmunityRow);
        EndIntermission();
        // The freed Elder has no last shockwave, so nothing may hold him at 1% life.
        if (!survived) boss.LifePhases = null;
        bool shown = shaper is not null;
        stanceOwed = true; // "breakfree", 5 s
        stanceUntil = now + 2;
        busyUntil = now + 5;
        nextVolley = now + 5;
        nextTentacles = now + 8;
        nextRing = now + 12;
        nextSiphon = now + 16;
        nextSlam = now + 20;
        nextPropagator = now + 10;
        if (survived) BeginUnstable(now);
        await ClearEscort();
        if (shown) await Effect(player, escortAt, AtlasBosses.ShaperTeleportArt, 1.2);
        if (survived)
        {
            await Seal(player, seals.Length - 1, SealState.Beam);
            await Effect(player, Stage(player), UnstableArt, double.PositiveInfinity);
        }
        else
        {
            await EndSeals(player, SealState.Submerge);
            await Rune(player, RuneClip.BreakingFree);
            RetireArenaObjects(5); // both clips' length
        }
    }

    /// <summary>The rune circle and the restraints hold the last frame of their clips, so they are taken away.</summary>
    void RetireArenaObjects(double seconds)
    {
        uint[] ids = [.. seals.Append(rune).Where(o => o != 0)];
        rune = 0;
        Array.Clear(seals);
        Later(seconds, a => ArenaHazards.RetireObjects(a, ids));
    }

    /// <summary>Runs on the area's own clock, also after the fight has ended.</summary>
    void Later(double seconds, Action<GameArea> action) =>
        area.Timers.After(area.Frame, (long)Math.Ceiling(seconds * 1000 / Program.FrameMs), _ => action(area), source: CombatLifetime);

    void BeginUnstable(double now)
    {
        unstable = started = true;
        nextPulse = now + 2; // he pulses from the moment he strains against the restraints
        nextUnstablePortal = now + 5;
        boss.SetTemporaryStats("elder-unstable", UnstableStats);
        boss.RebuildStats();
    }

    /// <summary>The module was reloaded after the Shaper had bound him: the gate says so, and the arena is dressed again.</summary>
    async Task ResumeUnstable(Player player, double now)
    {
        BeginUnstable(now);
        nextVolley = now + 2;
        nextTentacles = now + 4;
        nextRing = now + 8;
        Log($"still unstable at {boss.Life}/{boss.MaxLife} life");
        for (int i = 0; i < seals.Length; i++) await Seal(player, i, SealState.Beam);
        await Rune(player, RuneClip.Restrained);
        await Effect(player, Stage(player), UnstableArt, double.PositiveInfinity);
    }

    IEnumerable<uint> EscortActors() =>
        escortPortals.Select(p => p.Id).Concat(escortAdds.Select(a => a.Id)).Concat(playerAdds).Append(escortShaper).Where(a => a != 0);

    Task ClearEscort()
    {
        uint[] ids = [.. EscortActors()];
        escortPortals.Clear();
        escortAdds.Clear();
        playerAdds.Clear();
        escortShaper = 0;
        shaper = null;
        return RetireActors(ids);
    }

    // ---- a wipe

    void HoldEscortDeadlines(double by)
    {
        escortStepAt += by;
        if (bindUntil > 0) bindUntil += by;
        stanceUntil += by;
        nextPulse += by;
        nextUnstablePortal += by;
        blastAt += by;
        zanaWaitUntil += by;
        foreach (var portal in escortPortals)
        {
            portal.Next += by;
            if (portal.DownAt > 0) portal.DownAt += by;
        }
        foreach (var add in escortAdds)
        {
            add.Ready += by;
            if (add.Contact > 0) add.Contact += by;
        }
    }

    async Task StandDown(Player player)
    {
        later.Clear();
        siphonDamage = DamagePacket.Empty;
        ringUntil = 0;
        if (blastStep != 1) return;
        Log("nobody left under the last shockwave: it waits");
        blastStep = 0;
        uint warning = blastWarningFx;
        blastWarningFx = 0;
        await ClearZanaBubble();
        await RemoveEffect(warning);
    }

    /// <summary>What goes on whatever clip he is in: the stance he owes, and the unstable phase's own mechanics.</summary>
    async Task EscortTicks(Player player, double now)
    {
        if (away || !player.AiEnabled || boss.Dead) return;
        if (!unstable && ShaperSurvived(boss)) await ResumeUnstable(player, now);
        if (stanceOwed && (await Basic(player, "ChangeToStance1") || now >= stanceUntil)) stanceOwed = false;
        if (unstable && Phases is { Active: false, Completed: 1 }) await UnstableTick(player, now);
    }

    // ---- Null Portals

    Task<uint> SpawnEscortActor(Player player, int row, (int X, int Y) at) =>
        Monsters.Find(row) is { Supported: true } variety
            ? Create(admitted => SpawnMonster(player, variety, boss.Level, MonsterRarity.Normal, at.X, at.Y, log: false, scripted: true,
                owned: (id, actor) => { admitted(id); actor.NoRewards = true; }, ownedCurrent: () => !boss.Dead, instanceOwned: true))
            : Task.FromResult(0u);

    async Task OpenPortal(Player player, int row, (int X, int Y) spot, double now)
    {
        var at = player.Layout.Near(spot);
        uint portal = await SpawnEscortActor(player, row, at);
        // A refused one is tried again like one that was destroyed.
        if (portal == 0) Log($"null portal {row} cannot be created yet");
        escortPortals.Add(new() { Id = portal, Row = row, At = at, Next = now + 2 + AreaRng(player).NextDouble() * 2 });
    }

    Task ClosePortals()
    {
        uint[] ids = [.. escortPortals.Select(p => p.Id).Where(p => p != 0)];
        escortPortals.Clear();
        return RetireActors(ids);
    }

    /// <summary>A portal that is destroyed comes back after five seconds (ReviveAfterDurationElderPortal 5533).</summary>
    async Task StepPortals(Player player, double now, int most, Func<Player, EscortPortal, double, Task> emit)
    {
        playerAdds.RemoveAll(a => !area.Monsters.TryGetValue(a, out var m) || m.Dead || m.Life == 0);
        foreach (var portal in escortPortals.ToArray())
        {
            if (!area.Monsters.TryGetValue(portal.Id, out var source) || source.Dead || source.Life == 0)
            {
                if (portal.DownAt == 0) portal.DownAt = now;
                if (now < portal.DownAt + PortalReviveSeconds) continue;
                await RetireActors(portal.Id);
                portal.Id = await SpawnEscortActor(player, portal.Row, portal.At);
                portal.DownAt = 0;
                portal.Next = now + 2;
                continue;
            }
            if (now < portal.Next || escortAdds.Count + playerAdds.Count >= most) continue;
            portal.Next = now + PortalEvery;
            await emit(player, portal, now);
        }
    }

    // The portals' own summons (4231, 4232): two Eldritch Spawn for the Shaper, then a Formless Witness for the player.
    async Task EmitAtShaper(Player player, EscortPortal portal, double now)
    {
        if (++sent % 3 == 0) { await EmitAtPlayer(player, portal.At, WitnessRow); return; }
        uint made = await SpawnEscortActor(player, SpawnRow, portal.At);
        if (made != 0) escortAdds.Add(new() { Id = made, Ready = now + 1 });
    }

    async Task EmitAtPlayer(Player player, (int X, int Y) at, int row)
    {
        if (Monsters.Find(row) is not { } variety) return;
        HashSet<uint> admitted = [];
        await Shown(() => CampaignBossHelpers.SpawnAdd(player, variety.Id, boss.Level, at, id, admitted, ownedCurrent: () => !boss.Dead));
        playerAdds.AddRange(admitted.Where(area.Monsters.ContainsKey));
    }

    async Task AdvancePropagator(Player player, EscortAdd add, SpawnedMonster attacker, SpawnedMonster shaper, double now)
    {
        if (attacker.Attack is not { } attack) return;
        uint attackerId = add.Id;
        uint shaperId = escortShaper;
        double reach = attack.Range + (shaper.Variety?.ObjectSize ?? 0);
        if (add.Contact > 0)
        {
            if (now < add.Contact) return;
            add.Contact = 0;
            var output = player.Connection.WorldOutput;
            await SendWorldBatch(player, [output.PublishedObject(attackerId), output.PublishedObject(shaperId)], admission =>
            {
                using var mutation = ProjectileMutation(player, phase: "send");
                if (!MonsterActionCurrent(player, attackerId, attacker, add.Generation)
                    || !MonsterPresent(player, shaperId, shaper)) return null;
                var from = attacker.Walk.Position(AreaTime(player));
                if (Distance(from, escortAt) > reach) return null;
                int hit = attack.Damage.RollTotal(AreaRng(player));
                if (hit <= 0) return null;
                shaper.Life -= Math.Min(shaper.Life, (uint)hit);
                shaper.Dead = shaper.Life == 0;
                var records = new WorldRecordBuilder(player, admission);
                records.World(attackerId, InstanceProtocol.ActionHit(attackerId, add.Sequence, shaperId,
                    flags: MonsterHitFlags(blocked: false, critical: false), code: HitCode(attack.Damage),
                    angle: HitAngle(escortAt.X - from.X, escortAt.Y - from.Y)));
                records.World(shaperId, InstanceProtocol.LifeUpdate(shaperId, shaper.Life));
                return records.Build();
            });
            return;
        }
        if (now < add.Ready) return;
        int generation = ++attacker.ActionGeneration;
        await SendMonsterAction(player, attackerId, attacker, generation, () =>
        {
            if (!MonsterPresent(player, shaperId, shaper)) return null;
            double at = AreaTime(player);
            var from = attacker.Walk.Position(at);
            ushort sequence = player.Connection.LockstepClient ? attacker.NextSequence() : player.NextActionSequence();
            double distance = Distance(from, escortAt);
            if (distance > reach)
            {
                double fraction = (distance - reach + 2) / distance;
                var goal = player.Layout.Near((from.X + (int)Math.Round((escortAt.X - from.X) * fraction),
                    from.Y + (int)Math.Round((escortAt.Y - from.Y) * fraction)));
                if (player.Connection.LockstepClient && !LockstepTakesMove(from, goal)) return null;
                attacker.Walk.Order(goal.X, goal.Y, at);
                add.Ready = at + 1;
                return InstanceProtocol.ActionStarted(attackerId, from.X, from.Y, goal.X, goal.Y, AtlasBosses.MoveSkill,
                    sequence, player.MonsterOrderFlags);
            }

            attacker.Walk.Order(from.X, from.Y, at);
            add.Generation = generation;
            add.Sequence = sequence;
            add.Contact = at + MonsterLaunchDelay(attack, attack.Release?.Fraction ?? 0.5, attack.Seconds);
            add.Ready = at + attack.Seconds;
            return InstanceProtocol.ActionStartedNow(attackerId, from.X, from.Y, escortAt.X, escortAt.Y, attack.SkillId,
                sequence, player.MonsterOrderFlags, shaperId);
        });
    }

    // ---- unstable: he no longer moves; pulses, more than one ring, portals

    // His own clips must not hold these up: they run from the first second, on their own clocks.
    async Task UnstableTick(Player player, double now)
    {
        var centre = Stage(player);
        // Live she is already there, under a small shield, while he is nearly down.
        if (!zanaSpawned && boss.Life <= boss.MaxLife * ZanaArrivesPercent / 100)
        {
            if (await EnsureZana(player, ZanaSpot(player))) zanaWaitingFx = await Effect(player, zanaAt, AtlasBosses.ZanaBubbleArt, double.PositiveInfinity, 0.6f);
            Log($"Zana 0x{zanaId:x} at {zanaAt}");
        }
        if (now >= nextUnstablePortal && escortPortals.Count < MaxUnstablePortals)
        {
            nextUnstablePortal = now + UnstablePortalEvery;
            var spots = CampaignBossHelpers.AreaPlacements(player).Of(ArenaObjects + "ElderSealSpawner4");
            var spot = spots.Count > 0 ? (spots[escortPortals.Count % spots.Count].X, spots[escortPortals.Count % spots.Count].Y) : (centre.X + 30, centre.Y);
            await OpenPortal(player, FirstPortalRow + 3, spot, now);
        }
        await StepPortals(player, now, MaxUnstableAdds, (p, portal, _) =>
            EmitAtPlayer(p, portal.At, ++sent % 2 == 0 ? UnstableSpawnRow : UnstableWitnessRow));
        if (now >= nextPulse)
        {
            nextPulse = now + PulseEvery;
            var pulse = Attack(player, AtlasBosses.ExpandingNovaEffect) with { Projectile = null, Ranged = false };
            pulse = pulse with { Damage = pulse.Damage.Scale(PulseDamage) };
            await Effect(player, centre, AtlasBosses.ElderNovaArt, 2);
            Log($"pulse nova, {pulse.Damage.MaxTotal:0} max");
            At(now + 0.6, async (_, t) =>
            {
                if (boss.Dead) return;
                foreach (var peer in Fighters())
                    if (Distance(peer.Walk.Position(t), centre) <= ArenaReach) await Strike(peer, pulse, centre, "pulse");
            });
        }
    }

    async Task ActUnstable(Player[] watchers, double now)
    {
        // The shockwave is over and something kept him from falling with it.
        if (Phases is { Completed: > 1 }) { await Fall(now); return; }
        var centre = Stage(watchers[0]);
        var target = watchers.MinBy(p => Distance(centre, p.Walk.Position(now)))!;
        if (now >= nextRing)
        {
            var at = target.Walk.Position(now);
            double angle = Math.Atan2(at.Y - centre.Y, at.X - centre.X) + Math.PI / 2;
            if (await Ring(target, [centre, target.Layout.Near((centre.X + (int)Math.Round(Math.Cos(angle) * 55), centre.Y + (int)Math.Round(Math.Sin(angle) * 55)))]))
                nextRing = now + 22;
            return;
        }
        if (now >= nextTentacles)
        {
            if (await Tentacles(target, now, 5, clip: true)) nextTentacles = now + 9;
            return;
        }
        if (now >= nextVolley)
        {
            nextVolley = now + 5;
            IceSpears(target, now);
        }
    }

    // ---- his last breath

    int blastStep;
    double blastAt, zanaWaitUntil;
    uint zanaWaitingFx, blastWarningFx;
    bool blastHeld;

    // South-east of the middle: halfway between the eastern and the southern restraint.
    (int X, int Y) ZanaSpot(Player player)
    {
        var centre = Stage(player);
        var east = SealAt(player, 1);
        var south = SealAt(player, 2);
        double x = east.X + south.X - 2 * centre.X, y = east.Y + south.Y - 2 * centre.Y, length = Math.Max(1, Math.Sqrt(x * x + y * y));
        return (centre.X + (int)Math.Round(x / length * ZanaOffset), centre.Y + (int)Math.Round(y / length * ZanaOffset));
    }

    async Task LastShockwave(Player player, double now)
    {
        // Reached by the last hit in the same step as a reload.
        if (!unstable) await ResumeUnstable(player, now);
        switch (blastStep)
        {
            case 0:
                if (!blastHeld)
                {
                    blastHeld = true;
                    zanaWaitUntil = now + 5;
                    later.Clear();
                    CampaignBossHelpers.SetInvulnerable(player, id, boss, true);
                    await ClearEscort();
                }
                // No shelter, no blast: she is tried again for a while before he falls without one.
                if (!await EnsureZana(player, ZanaSpot(player)) && !zanaSpawned && now < zanaWaitUntil) return;
                uint waiting = zanaWaitingFx;
                zanaWaitingFx = 0;
                await RemoveEffect(waiting);
                double blast = AreaTime(player) + BlastWarning;
                if (zanaId != 0)
                {
                    await ZanaBubble(player, blast + 2.5);
                    await ZanaSays(1899, 180); // ZanaElderBossWarning: "To me, exile! Quickly!"
                }
                At(blast - BlastWarning + 1.3, async (actor, _) =>
                    blastWarningFx = await Effect(actor, Stage(actor), RingArt, BlastWarning - 1.3));
                Log($"last shockwave in {BlastWarning} s: Zana 0x{zanaId:x} at {zanaAt}, safe within {ZanaBubbleRadius}");
                // Armed last, once her shelter and the warning are out.
                blastAt = blast;
                blastStep = 1;
                return;
            case 1 when now >= blastAt:
                blastStep = 2;
                blastAt = now + 1.2;
                blastWarningFx = 0;
                // Each player's fate is settled once, here, before anything goes out.
                // Without her (she could not be created) there is no shelter, so there is no blast either.
                var fates = Fighters().Select(p => (Player: p, At: p.Walk.Position(now)))
                    .Select(p => (p.Player, p.At, Safe: zanaId == 0 || InBubble(p.At))).ToArray();
                var hit = Attack(player, AtlasBosses.ExpandingNovaEffect) with
                    { Projectile = null, Ranged = false, CannotBeBlockedDodgedOrSuppressed = true };
                hit = hit with { Damage = hit.Damage.Scale(LastBlastDamage) };
                await Effect(player, Stage(player), LastBlastArt, 2);
                foreach (var (peer, at, safe) in fates)
                {
                    Log($"last shockwave: player {Distance(at, zanaAt):0} cells from Zana, {(safe ? "safe" : "hit")}");
                    if (!safe) await Strike(peer, hit, Stage(player), "last shockwave");
                }
                await EndSeals(player, SealState.SubmergeBeam);
                await Rune(player, RuneClip.Fade);
                return;
            case 2 when now >= blastAt:
                CampaignBossHelpers.SetInvulnerable(player, id, boss, false);
                EndIntermission();
                await Fall(now);
                return;
        }
    }

    async Task Fall(double now)
    {
        busyUntil = now + 0.5;
        if ((Fighters().FirstOrDefault() ?? Actor()) is not { } killer) return;
        bool dead = await HitMonster(killer, id, boss, 2_000_000_000, "the Elder's last shockwave");
        Log($"dies: {dead}, Shaper survived {ShaperSurvived(boss)}");
    }
}
