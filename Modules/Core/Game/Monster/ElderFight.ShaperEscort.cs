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
    const string UnstableArt = "Metadata/Effects/Spells/monsters_effects/AtlasofWorldsBosses/Elder/idle_unstable/idle_unstable.ao";
    const string LastBlastArt = "Metadata/Effects/Spells/monsters_effects/AtlasofWorldsBosses/Elder/death_explosion/nova/nova.ao";
    static readonly string[] SealNames = ["ElderSeal", "ElderSeal2", "ElderSeal3", "ElderSeal4"];
    static readonly (int X, int Y)[] SealOffsets = [(-58, 58), (57, -58), (-58, -58), (57, 58)];
    static readonly RuleTable<SpawnedMonster, object> SuccessfulEscorts = new();

    readonly List<EscortPortal> escortPortals = [];
    readonly List<EscortAdd> escortAdds = [];
    readonly List<uint> playerAdds = [];
    uint escortShaper;
    (int X, int Y) escortAt;
    int escortStep, restraint = -1, sent;
    double escortStepAt, escortClock, escortSeen;
    bool unstable;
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

    internal static bool ShaperSurvived(SpawnedMonster elder) => SuccessfulEscorts.TryGetValue(elder, out _);

    (int X, int Y) SealAt(Player player, int index)
    {
        if (CampaignBossHelpers.AreaPlacements(player).Of(ArenaObjects + SealNames[index]).FirstOrDefault() is { } seal) return (seal.X, seal.Y);
        var centre = Stage(player);
        return (centre.X + SealOffsets[index].X, centre.Y + SealOffsets[index].Y);
    }

    async Task Rune(Player player, RuneClip clip)
    {
        if (rune == 0 && MemoryArena.Points(player, ArenaObjects + "ElderRuneCircle").FirstOrDefault() is { } at)
            rune = await MemoryArena.Spawn(player, at);
        if (rune != 0) await SendWorldRecord(player, rune, InstanceProtocol.AnimationUpdate(rune, 0, (uint)clip, 1f), null);
        Log($"rune circle 0x{rune:x}: {clip}");
    }

    async Task Seal(Player player, int index, SealState state)
    {
        string type = ArenaObjects + SealNames[index];
        if (seals[index] == 0 && MemoryArena.Points(player, type).FirstOrDefault() is { } at)
            seals[index] = await MemoryArena.Spawn(player, at);
        if (seals[index] != 0) await MemoryArena.SetState(player, seals[index], type, "activated", (int)state);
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
                escortStep = 1;
                escortStepAt = now + 1.66;
                later.Clear();
                siphonDamage = DamagePacket.Empty;
                await CampaignBossHelpers.RetireMonsters(player, propagators.Keys.ToArray());
                propagators.Clear();
                // Immune without the glass shield art: live only the rune circle's chains hold him.
                CampaignBossHelpers.SetInvulnerable(player, id, boss, true, ImmunityRow);
                // "injured": the clip brings the Shaper at 1.66 s and moves the Elder to the middle at 2.19 s.
                await Basic(player, "ChangeToStance2");
                Log($"bound at {boss.Life}/{boss.MaxLife} life");
                return;
            case 1 when now >= escortStepAt:
                escortStep = 2;
                escortStepAt = now + 0.53;
                var here = boss.Walk.Position(now);
                await PlaceShaper(player, player.Layout.Near((here.X + 10, here.Y + 6)), here, channel: false);
                return;
            case 2 when now >= escortStepAt:
                escortStep = 3;
                await Teleport(player, centre, now);
                await Rune(player, RuneClip.Appear);
                At(now + 4, _ => unstable || Phases is { Active: true } ? Rune(player, RuneClip.Restrained) : Task.CompletedTask);
                return;
            case 3: break;
            default: return;
        }

        if (escortShaper == 0 || !player.Area.Monsters.TryGetValue(escortShaper, out var shaper) || !MonsterPresent(player, escortShaper, shaper))
        {
            await FinishEscort(player, now, survived: false);
            return;
        }
        escortClock += dt;
        int step = (int)(escortClock / RestraintSeconds);
        if (step >= SealNames.Length)
        {
            await FinishEscort(player, now, survived: true);
            return;
        }
        if (step != restraint) { await BeginRestraint(player, step, now); return; }

        // The tentacle whip joins from the third restraint.
        if (restraint >= 2 && now >= nextTentacles && Watchers() is { Length: > 0 } whipped)
        {
            nextTentacles = now + 10;
            await Tentacles(whipped[AreaRng(player).Next(whipped.Length)], now, 3, clip: false);
        }
        await StepPortals(player, now, MaxEscortAdds, EmitAtShaper);
        foreach (var add in escortAdds.ToArray())
        {
            if (!player.Area.Monsters.TryGetValue(add.Id, out var attacker) || attacker.Dead || attacker.Life == 0) { escortAdds.Remove(add); continue; }
            if (shaper.Dead) break;
            await AdvancePropagator(player, add, attacker, shaper, now);
        }
    }

    async Task BeginRestraint(Player player, int step, double now)
    {
        // The finished restraint's beam holds him from now on.
        if (restraint >= 0) await Seal(player, restraint, SealState.Beam);
        restraint = step;
        await ClosePortals(player);
        var centre = Stage(player);
        var seal = SealAt(player, step);
        double length = Math.Max(1, Distance(centre, seal));
        var beside = player.Layout.Near((seal.X - (int)Math.Round((seal.X - centre.X) / length * ShaperOffset),
            seal.Y - (int)Math.Round((seal.Y - centre.Y) / length * ShaperOffset)));
        await PlaceShaper(player, beside, seal, channel: true);
        await Seal(player, step, SealState.Emerge);
        var spots = CampaignBossHelpers.AreaPlacements(player).Of($"{ArenaObjects}ElderSealSpawner{step + 1}").Select(p => (p.X, p.Y)).ToList();
        if (spots.Count == 0) spots = [(centre.X + 30, centre.Y), (centre.X - 30, centre.Y)];
        foreach (var spot in spots) await OpenPortal(player, FirstPortalRow + step, spot, now);
        Log($"restraint {step + 1} of 4 at {seal}: Shaper at {beside}, {spots.Count} null portals, his life {ShaperLife(player)}");
    }

    string ShaperLife(Player player) => player.Area.Monsters.TryGetValue(escortShaper, out var s) ? $"{s.Life}/{s.MaxLife}" : "gone";

    /// <summary>Stands the Shaper somewhere, facing a cell. An actor has no packet to turn it, so he is made again with the
    /// life he had, under his own blink.</summary>
    async Task PlaceShaper(Player player, (int X, int Y) at, (int X, int Y) facing, bool channel)
    {
        uint? life = null;
        if (escortShaper != 0 && player.Area.Monsters.TryGetValue(escortShaper, out var old))
        {
            life = old.Life;
            await Effect(player, escortAt, AtlasBosses.ShaperTeleportArt, 1.2);
            await CampaignBossHelpers.RetireMonsters(player, [escortShaper]);
        }
        escortAt = at;
        escortShaper = Monsters.Find(ShaperEscortRow) is { Supported: true } variety
            ? await SpawnMonster(player, variety, boss.Level, MonsterRarity.Normal, at.X, at.Y, log: false, friendly: true,
                scripted: true, damagedLife: life, rotation: MathF.Atan2(facing.X - at.X, at.Y - facing.Y),
                owned: (_, actor) => actor.NoRewards = true, ownedCurrent: () => !boss.Dead, instanceOwned: true,
                shape: actor => actor with { StateMachine = actor.StateMachine?.Set("beam", channel ? 1 : 0) })
            : 0;
        await Effect(player, at, AtlasBosses.ShaperTeleportArt, 1.2);
        foreach (var add in escortAdds) add.Contact = 0;
    }

    async Task FinishEscort(Player player, double now, bool survived)
    {
        Log(survived ? $"all four restraints closed, Shaper {ShaperLife(player)}: the Elder is unstable" : "the Shaper fell: the Elder is free");
        if (survived) SuccessfulEscorts.GetValue(boss, static _ => new object());
        if (escortShaper != 0) await Effect(player, escortAt, AtlasBosses.ShaperTeleportArt, 1.2);
        await ClearEscort(player);
        CampaignBossHelpers.SetInvulnerable(player, id, boss, false, ImmunityRow);
        EndIntermission();
        if (survived) await Seal(player, seals.Length - 1, SealState.Beam);
        else
        {
            await EndSeals(player, SealState.Submerge);
            await Rune(player, RuneClip.BreakingFree);
        }
        await Basic(player, "ChangeToStance1"); // "breakfree", 5 s
        busyUntil = now + 5;
        nextVolley = now + 5;
        nextTentacles = now + 8;
        nextRing = now + 12;
        nextSiphon = now + 16;
        nextSlam = now + 20;
        nextPropagator = now + 10;
        if (!survived) return;
        unstable = true;
        nextPulse = now + 2; // he pulses from the moment he strains against the restraints
        nextUnstablePortal = now + 5;
        await Effect(player, Stage(player), UnstableArt, double.PositiveInfinity);
    }

    IEnumerable<uint> EscortActors() =>
        escortPortals.Select(p => p.Id).Concat(escortAdds.Select(a => a.Id)).Concat(playerAdds).Append(escortShaper).Where(a => a != 0);

    async Task ClearEscort(Player player)
    {
        await CampaignBossHelpers.RetireMonsters(player, EscortActors().ToArray());
        escortPortals.Clear();
        escortAdds.Clear();
        playerAdds.Clear();
        escortShaper = 0;
    }

    // ---- Null Portals

    Task<uint> SpawnEscortActor(Player player, int row, (int X, int Y) at) =>
        Monsters.Find(row) is { Supported: true } variety
            ? SpawnMonster(player, variety, boss.Level, MonsterRarity.Normal, at.X, at.Y, log: false, scripted: true,
                owned: (_, actor) => actor.NoRewards = true, ownedCurrent: () => !boss.Dead, instanceOwned: true)
            : Task.FromResult(0u);

    async Task OpenPortal(Player player, int row, (int X, int Y) spot, double now)
    {
        var at = player.Layout.Near(spot);
        uint portal = await SpawnEscortActor(player, row, at);
        if (portal == 0) { Log($"null portal {row} cannot be created"); return; }
        escortPortals.Add(new() { Id = portal, Row = row, At = at, Next = now + 2 + AreaRng(player).NextDouble() * 2 });
    }

    async Task ClosePortals(Player player)
    {
        if (escortPortals.Count == 0) return;
        await CampaignBossHelpers.RetireMonsters(player, escortPortals.Select(p => p.Id).ToArray());
        escortPortals.Clear();
    }

    /// <summary>A portal that is destroyed comes back after five seconds (ReviveAfterDurationElderPortal 5533).</summary>
    async Task StepPortals(Player player, double now, int most, Func<Player, EscortPortal, double, Task> emit)
    {
        playerAdds.RemoveAll(a => !player.Area.Monsters.TryGetValue(a, out var m) || m.Dead || m.Life == 0);
        foreach (var portal in escortPortals.ToArray())
        {
            if (!player.Area.Monsters.TryGetValue(portal.Id, out var source) || source.Dead || source.Life == 0)
            {
                if (portal.DownAt == 0) portal.DownAt = now;
                if (now < portal.DownAt + PortalReviveSeconds) continue;
                await CampaignBossHelpers.RetireMonsters(player, [portal.Id]);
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
        uint made = await CampaignBossHelpers.SpawnAdd(player, variety.Id, boss.Level, at, id, ownedCurrent: () => !boss.Dead);
        if (made != 0) playerAdds.Add(made);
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

    async Task ActUnstable(Player player, Player[] watchers, double now)
    {
        var centre = Stage(player);
        var target = watchers.MinBy(p => Distance(centre, p.Walk.Position(now)))!;
        // Live she is already there, under a small shield, while he is nearly down.
        if (!zanaSpawned && boss.Life <= boss.MaxLife * ZanaArrivesPercent / 100)
        {
            await EnsureZana(player, ZanaSpot(player));
            if (zanaId != 0) zanaWaitingFx = await Effect(player, zanaAt, AtlasBosses.ZanaBubbleArt, double.PositiveInfinity, 0.6f);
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
            var pulse = Attack(target, AtlasBosses.ExpandingNovaEffect) with { Projectile = null, Ranged = false };
            pulse = pulse with { Damage = pulse.Damage.Scale(PulseDamage) };
            await Effect(player, centre, AtlasBosses.ElderNovaArt, 2);
            Log($"pulse nova, {pulse.Damage.MaxTotal:0} max");
            At(now + 0.6, async t =>
            {
                if (boss.Dead) return;
                foreach (var peer in Watchers())
                    if (Distance(peer.Walk.Position(t), centre) <= ArenaReach) await Strike(peer, pulse, centre, "pulse");
            });
        }
        if (now >= nextRing)
        {
            nextRing = now + 22;
            var at = target.Walk.Position(now);
            double angle = Math.Atan2(at.Y - centre.Y, at.X - centre.X) + Math.PI / 2;
            await Ring(target, now, [centre, player.Layout.Near((centre.X + (int)Math.Round(Math.Cos(angle) * 55), centre.Y + (int)Math.Round(Math.Sin(angle) * 55)))]);
            return;
        }
        if (now >= nextTentacles)
        {
            nextTentacles = now + 9;
            await Tentacles(target, now, 5, clip: true);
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
    double blastAt;
    uint zanaWaitingFx;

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
        // The freed Elder (the Shaper fell) dies like any other.
        if (!unstable) { EndIntermission(); return; }
        switch (blastStep)
        {
            case 0:
                blastStep = 1;
                later.Clear();
                await ClearEscort(player);
                CampaignBossHelpers.SetInvulnerable(player, id, boss, true);
                await EnsureZana(player, ZanaSpot(player));
                await RemoveEffect(zanaWaitingFx);
                At(now + 1.3, _ => Effect(player, Stage(player), RingArt, BlastWarning - 1.3));
                blastAt = now + BlastWarning;
                if (zanaId != 0)
                {
                    await ZanaBubble(player, blastAt + 2.5);
                    await ZanaSays(1899, 180); // ZanaElderBossWarning: "To me, exile! Quickly!"
                }
                Log($"last shockwave in {BlastWarning} s: Zana 0x{zanaId:x} at {zanaAt}, safe within {ZanaBubbleRadius}");
                return;
            case 1 when now >= blastAt:
                blastStep = 2;
                blastAt = now + 1.2;
                await Effect(player, Stage(player), LastBlastArt, 2);
                await EndSeals(player, SealState.SubmergeBeam);
                await Rune(player, RuneClip.Fade);
                var blast = Attack(player, AtlasBosses.ExpandingNovaEffect) with
                    { Projectile = null, Ranged = false, CannotBeBlockedDodgedOrSuppressed = true };
                blast = blast with { Damage = blast.Damage.Scale(25) };
                foreach (var peer in Watchers())
                {
                    var at = peer.Walk.Position(now);
                    // Without her (she could not be created) there is no shelter, so there is no blast either.
                    bool safe = zanaId == 0 || InBubble(at);
                    Log($"last shockwave: player {Distance(at, zanaAt):0} cells from Zana, {(safe ? "safe" : "hit")}");
                    if (!safe) await Strike(peer, blast, Stage(player), "last shockwave");
                }
                return;
            case 2 when now >= blastAt:
                blastStep = 3;
                CampaignBossHelpers.SetInvulnerable(player, id, boss, false);
                EndIntermission();
                var killer = Watchers().FirstOrDefault() ?? player;
                bool dead = await HitMonster(killer, id, boss, 2_000_000_000, "the Elder's last shockwave");
                Log($"dies: {dead}, Shaper survived {ShaperSurvived(boss)}");
                return;
        }
    }
}
