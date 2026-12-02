using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;

public static partial class Game
{
    /// <summary>Fills this type's game data at startup (the world loader, before the Gateway listens).</summary>
    public static void LoadFlaskGroundsData()
    {
        FlaskGroundArt = FlaskGrounds.LoadArt("data");
    }

    public static Dictionary<FlaskGrounds.Kind, (string Ao, int ArtRadius)> FlaskGroundArt = default!;

    // Ground creation belongs to the accepted charge transaction. Its art receipts and deadline survive
    // replacement, while taunt uses the same accepted character snapshot as the utility effect.
    static void MakeFlaskGroundsLocked(Player player, IReadOnlyDictionary<uint, int> local, double seconds,
        double now, IReadOnlyDictionary<uint, int> playerStats)
    {
        var at = player.Walk.Position(now);
        foreach (var (kind, radius) in FlaskGrounds.OnUse(local))
        {
            if (kind == FlaskGrounds.Kind.Taunt)
            {
                double duration = TauntSeconds(name => name is var key ? playerStats.GetValueOrDefault(key) : 0);
                TauntLocked(player, at, radius, now, duration);
                continue;
            }
            var ground = kind == FlaskGrounds.Kind.ConsecratedGround
                ? CreateOwnConsecratedGroundLocked(player, at, radius, now + seconds, playerStats)
                : new(kind, at.X, at.Y, radius, now + seconds, QueueGroundArtLocked(player, kind, at, radius));
            player.FlaskGrounds.Add(ground);
            PresentNearby(player);
            Console.WriteLine($"[gateway] flask ground {ground.Kind} at ({at.X}, {at.Y}) radius {radius} for {seconds:0.##} s" +
                (ground.EnemyDamageTakenPct > 0 ? $", enemies on it take {ground.EnemyDamageTakenPct}% increased damage" : ""));
        }
    }

    /// <summary>Bottled Faith: the increased damage taken a consecrated ground created now applies to enemies on it
    /// (the running flask effects' strongest).</summary>
    static int ConsecratedEnemyDamageTakenNow(Player player) =>
        UtilityFlaskStat(player, FlaskGrounds.EnemyDamageTakenStat);

    // The modifier belongs to this ground's creator and is captured once at creation.
    static FlaskGrounds.Ground CreateOwnConsecratedGroundLocked(Player player, (int X, int Y) at, int radius,
        double ends, IReadOnlyDictionary<uint, int> playerStats)
    {
        if (playerStats.GetValueOrDefault(Stat.CreateProfaneGroundInsteadOfConsecratedGround) != 0)
            return new(FlaskGrounds.Kind.ProfaneGround, at.X, at.Y, radius, ends,
                QueueGroundArtLocked(player, FlaskGrounds.Kind.ProfaneGround, at, radius));
        if (playerStats.GetValueOrDefault(Stat.GainArcaneSurgeFor4SecondsWhenYouCreateConsecratedGroundWhileAffectedByZealotry) != 0)
            GainArcaneSurgeLocked(player, AreaTime(player));
        int enemyTaken = ActorScale.Saturate((long)ConsecratedEnemyDamageTakenNow(player)
            + playerStats.GetValueOrDefault(Stat.ConsecratedGroundEnemyDamageTakenPlusPctWhileAffectedByZealotry));
        // A flask may have waited for payment since capturing its use stats. Resolve the jewel at ground creation.
        int lingerMs = AffectingAuras(player).Any(aura => aura.EffectId == "Zealotry")
            ? StatSourceValues(player).GetValueOrDefault(
                Stat.ConsecratedGroundEffectLingersForMsAfterLeavingTheAreaWhileAffectedByZealotry)
            : 0;
        return new(FlaskGrounds.Kind.ConsecratedGround, at.X, at.Y, radius, ends,
            QueueGroundArtLocked(player, FlaskGrounds.Kind.ConsecratedGround, at, radius), enemyTaken)
        {
            AdditionalLingerMs = lingerMs,
            MaximumChaosResistance = playerStats.GetValueOrDefault(Stat.YourConsecratedGroundGrantsMaxChaosResistancePlus),
            GrantsShieldRegeneration = playerStats.GetValueOrDefault(Stat.ConsecratedGroundAlliesRecoverEsAsWellAsLifeFromLifeRegeneration) != 0,
            ShieldRegenerationLingerMs = playerStats.GetValueOrDefault(Stat.YourConsecratedGroundEffectLingersForMsAfterLeavingTheArea),
        };
    }

    /// <summary>The strongest value of a stat the running utility flasks grant (their "during effect" mods).</summary>
    public static int UtilityFlaskStat(Player player, uint stat) =>
        player.UtilityFlaskEffects.MaximumStat(stat);

    public static Task MaybeCreateProfaneGround(Player player, (int X, int Y) at)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.PlayerLife == 0) return Task.CompletedTask;
        var playerStats = CharacterPlayerStats(player);
        MaybeCreateProfaneGroundLocked(player, at, playerStats);
        return PublishFlaskChanges(player);
    }

    /// <summary>Creates a real Consecrated Ground patch (art entity, zone, regen/curse buff, enemy crit bonus, and
    /// expiry cleanup) owned by <paramref name="player"/> at <paramref name="at"/>.</summary>
    public static Task CreateConsecratedGround(Player player, (int X, int Y) at, int radius, double seconds)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.PlayerLife == 0 || seconds <= 0)
            return Task.CompletedTask;
        var playerStats = CharacterPlayerStats(player);
        var ground = CreateOwnConsecratedGroundLocked(player, at, radius, AreaTime(player) + seconds, playerStats);
        player.FlaskGrounds.Add(ground);
        PresentNearby(player);
        return PublishFlaskChanges(player);
    }

    /// <summary>Creates a real Smoke Cloud or Chilled Ground patch owned by <paramref name="player"/> (e.g. stolen
    /// Shroud Walker ambush or Cold Walker trail).</summary>
    public static Task CreatePlayerGround(Player player, FlaskGrounds.Kind kind, (int X, int Y) at, int radius, double seconds)
    {
        if (!CurrentGameWork || player.Closed || player.LeavingArea || player.PlayerLife == 0 || seconds <= 0)
            return Task.CompletedTask;
        var ground = new FlaskGrounds.Ground(kind, at.X, at.Y, radius, AreaTime(player) + seconds,
            QueueGroundArtLocked(player, kind, at, radius));
        player.FlaskGrounds.Add(ground);
        PresentNearby(player);
        return PublishFlaskChanges(player);
    }

    static void ConsecrateOnBlockLocked(Player player, double now, IReadOnlyDictionary<uint, int> stats)
    {
        int chance = stats.GetValueOrDefault(Stat.ConsecrateOnBlockPctChanceToCreate);
        int radius = stats.GetValueOrDefault(Stat.ConsecrateOnBlockBaseRadius);
        int durationMs = stats.GetValueOrDefault(Stat.ConsecrateOnBlockDurationMs);
        if (player.PlayerLife == 0 || chance <= 0 || radius <= 0 || durationMs <= 0
            || !GameServer.Core.World.RandomRolls.Chance(chance, 100, AreaRng(player))) return;
        var ground = CreateOwnConsecratedGroundLocked(player, player.Walk.Position(now), radius, now + durationMs / 1000d, stats);
        int regeneration = stats.GetValueOrDefault(Stat.ConsecrateOnBlockPctLifeRegenPerMinute);
        player.FlaskGrounds.Add(regeneration > 0 ? ground with { LifeRegenerationPerMinutePct = regeneration } : ground);
        PresentNearby(player);
    }

    static void DesecrateOnBlockLocked(Player player, double now, IReadOnlyDictionary<uint, int> stats)
    {
        int chance = stats.GetValueOrDefault(Stat.DesecrateOnBlockPctChanceToCreate);
        int radius = stats.GetValueOrDefault(Stat.DesecrateOnBlockBaseRadius);
        int durationMs = stats.GetValueOrDefault(Stat.DesecrateOnBlockDurationMs);
        int damagePerMinute = stats.GetValueOrDefault(Stat.DesecrateOnBlockBaseChaosDamageToDealPerMinute);
        if (player.PlayerLife == 0 || chance <= 0 || radius <= 0 || durationMs <= 0 || damagePerMinute <= 0
            || !GameServer.Core.World.RandomRolls.Chance(chance, 100, AreaRng(player))) return;
        var at = player.Walk.Position(now);
        var session = ProjectilesFor(player);
        session.PlaceDamageGround(new(at.X, at.Y), radius, durationMs / 1000d, GameServer.Core.World.DamageType.Chaos,
            damagePerMinute / 60d, session.Runtime.Now, desecrated: true);
    }

    static void ChilledGroundWhenHitByAttackLocked(Player player, double now, IReadOnlyDictionary<uint, int> stats)
    {
        int chance = stats.GetValueOrDefault(Stat.ChilledGroundWhenHitWithAttackPct);
        if (player.PlayerLife == 0 || chance <= 0
            || !GameServer.Core.World.RandomRolls.Chance(chance, 100, AreaRng(player))) return;
        const FlaskGrounds.Kind kind = FlaskGrounds.Kind.ChilledGround;
        const int radius = 16;
        var at = player.Walk.Position(now);
        player.FlaskGrounds.Add(new(kind, at.X, at.Y, radius, now + 4, QueueGroundArtLocked(player, kind, at, radius)));
        PresentNearby(player);
    }

    static void SmokeCloudWhenHitLocked(Player player, double now, IReadOnlyDictionary<uint, int> stats)
    {
        int chance = stats.GetValueOrDefault(Stat.GroundSmokeWhenHitPct);
        if (player.PlayerLife == 0 || chance <= 0
            || !GameServer.Core.World.RandomRolls.Chance(chance, 100, AreaRng(player))) return;
        const FlaskGrounds.Kind kind = FlaskGrounds.Kind.SmokeCloud;
        const int radius = 16;
        var at = player.Walk.Position(now);
        player.FlaskGrounds.Add(new(kind, at.X, at.Y, radius, now + 4, QueueGroundArtLocked(player, kind, at, radius)));
        PresentNearby(player);
    }

    static readonly RuleTable<GameArea, List<(Player Owner, FlaskGrounds.Ground Ground)>> BlockTar = new();
    const int BlockTarMovementReduction = 50;

    static void CreateTarOnBlockLocked(Player player, double now, IReadOnlyDictionary<uint, int> stats)
    {
        int radius = stats.GetValueOrDefault(Stat.GroundTarOnBlockBaseAreaOfEffectRadius);
        int durationMs = stats.GetValueOrDefault(Stat.GroundTarOnBlockDurationMs);
        if (player.PlayerLife == 0 || radius <= 0 || durationMs <= 0) return;
        const FlaskGrounds.Kind kind = FlaskGrounds.Kind.Tar;
        var at = player.Walk.Position(now);
        var ground = new FlaskGrounds.Ground(kind, at.X, at.Y, radius, now + durationMs / 1000d,
            QueueGroundArtLocked(player, kind, at, radius));
        player.FlaskGrounds.Add(ground);
        BlockTar.GetOrCreateValue(player.Area).Add((player, ground));
        PresentNearby(player);
    }

    static int BlockTarSlow(GameArea area, SpawnedMonster target, double now)
    {
        if (!BlockTar.TryGetValue(area, out var patches)) return 0;
        for (int i = patches.Count - 1; i >= 0; i--)
        {
            var (owner, ground) = patches[i];
            if (now >= ground.Ends || owner.Closed || owner.LeavingArea || !ReferenceEquals(owner.Area, area))
                patches.RemoveAt(i);
        }
        if (patches.Count == 0) { BlockTar.Remove(area); return 0; }
        if (!target.Hostile || target.Dead || target.Life == 0) return 0;
        var at = target.Walk.Position(now);
        foreach (var (_, ground) in patches)
            if (ground.Covers(at)) return BlockTarMovementReduction;
        return 0;
    }

    static void MaybeCreateProfaneGroundLocked(Player player, (int X, int Y) at, IReadOnlyDictionary<uint, int> playerStats)
    {
        int chance = FlaskGrounds.ProfaneChance(name => name is var key ? playerStats.GetValueOrDefault(key) : 0);
        if (chance <= 0 || AreaRng(player).Next(100) >= chance) return;
        player.FlaskGrounds.Add(FlaskGrounds.ProfaneGround(at, AreaTime(player),
            QueueGroundArtLocked(player, FlaskGrounds.Kind.ProfaneGround, at, FlaskGrounds.ProfaneRadius)));
        PresentNearby(player);
    }

    static uint? QueueGroundArtLocked(Player player, FlaskGrounds.Kind kind, (int X, int Y) at, int radius)
    {
        return FlaskGroundArt.TryGetValue(kind, out var art) ? QueueGroundArtLocked(player, art, at, radius) : null;
    }

    static uint QueueGroundArtLocked(Player player, (string Ao, int ArtRadius) art, (int X, int Y) at, int radius)
    {
        uint obj = player.TakeObjectId();
        float scale = (float)(radius * (250.0 / 23) / Math.Max(1, art.ArtRadius));
        var effect = new EffectObject(at.X, at.Y, art.Ao) { Flags0 = EffectObject.FixedRotation, Scale = scale };
        var packets = Automation(player).Packets;
        packets.Add(new(InstanceEntities.CreateObject(obj, InstanceEntities.ObjectTypeHash(EffectObject.TypePath), effect.Blob()),
            $"0x02bb create effect 0x{obj:x} {art.Ao} at ({at.X}, {at.Y}), scale {scale:0.###} for radius {radius}", WorldId: obj, CreatesObject: true));
        packets.Add(new(InstanceProtocol.EnterWakeZone(obj), WorldId: obj));
        return obj;
    }

    // The current area claim advances flask and stationary grounds together: expiry, smoke, linger and
    // presentation cannot be stranded in an old timer when Game is replaced.
    // The grounds are zones (one per ground, at it) reaching the player and the hostile monsters; a walker in or out
    // presents them again.
    const ZoneKind FlaskGroundZones = ZoneKind.FlaskGrounds;

    static void SyncFlaskGroundZones(Player player)
    {
        var hostile = ReachesHostileMonsters(player, body: false);
        SyncZones(player, player.Id, FlaskGroundZones, player.FlaskGrounds.Grounds.Select(g => (g.Id, g.Radius, (g.X, g.Y))),
            new(id => id.Value == player.Id || IsPlayerId(id.Value) ? 0 : hostile(id), Changed: id =>
            {
                PresentNearby(player);
                if (id.Value != player.Id && IsPlayerId(id.Value) && AreaPlayer(player, id.Value) is { } ally)
                    PresentNearby(ally);
            }));
    }

    // Whether a ground of the kind covers the monster.
    static bool InFlaskGround(Player player, FlaskGrounds.Kind kind, uint id) =>
        player.FlaskGrounds.Grounds.Any(g => g.Kind == kind && InZone(player, player.Id, FlaskGroundZones, g.Id, id));

    // Bottled Faith checks the target's ground independently of who created it.
    static bool EnemyOnConsecratedGround(Player player, uint id)
    {
        if (!player.Area.Monsters.ContainsKey(id)) return false;
        foreach (var owner in AreaPlayers(player))
        {
            if (owner.Closed || owner.LeavingArea || !owner.FlaskGrounds.Any) continue;
            double now = AreaTime(owner);
            foreach (var ground in owner.FlaskGrounds.Grounds)
                if (ground.Kind == FlaskGrounds.Kind.ConsecratedGround && now < ground.Ends
                    && (ground.SourceAlive?.Invoke(now) ?? true) && InZone(owner, owner.Id, FlaskGroundZones, ground.Id, id))
                    return true;
        }
        return false;
    }

    // The increased damage taken a monster gets from the consecrated grounds covering it: the strongest one.
    static int ConsecratedEnemyDamageTaken(Player player, uint id) => player.FlaskGrounds.Grounds
        .Where(g => g is { Kind: FlaskGrounds.Kind.ConsecratedGround, EnemyDamageTakenPct: > 0 } && InZone(player, player.Id, FlaskGroundZones, g.Id, id))
        .Select(g => g.EnemyDamageTakenPct).DefaultIfEmpty(0).Max();

    public static int OwnConsecratedDamagingAilmentDurationPct(Player player, double now, Func<uint, int> get)
    {
        int pct = get(Stat.ConsecratedGroundDamagingAilmentDurationOnSelfPlusPct);
        if (pct == 0) return 0;
        var at = player.Walk.Position(now);
        return player.FlaskGrounds.Grounds.Any(ground => ground.Kind == FlaskGrounds.Kind.ConsecratedGround
            && ground.Ends > now && ground.Covers(at) && ground.SourceAlive?.Invoke(now) != false) ? pct : 0;
    }

    internal static bool OnConsecratedGround(FlaskGrounds.State state, bool alive, IEnumerable<FlaskGrounds.Ground> covering, double now)
    {
        FlaskGrounds.Coverage coverage = default, curseCoverage = default, enhancedRegenCoverage = default, shieldRegenCoverage = default;
        int enhancedRegen = 0;
        foreach (var ground in covering)
        {
            if (ground.Kind != FlaskGrounds.Kind.ConsecratedGround) continue;
            coverage = CoverWithGround(coverage, ground);
            if (ground.GrantsCurseImmunity) curseCoverage = CoverWithGround(curseCoverage, ground);
            if (ground.GrantsShieldRegeneration)
                shieldRegenCoverage = CoverWithGround(shieldRegenCoverage, ground, ground.ShieldRegenerationLingerMs);
            if (ground.LifeRegenerationPerMinutePct > FlaskGrounds.DefaultConsecratedRegenPerMinutePct)
            {
                enhancedRegenCoverage = CoverWithGround(enhancedRegenCoverage, ground);
                enhancedRegen = Math.Max(enhancedRegen, ground.LifeRegenerationPerMinutePct);
            }
        }
        return state.OnConsecrated(alive, now, coverage, curseCoverage, enhancedRegenCoverage, enhancedRegen, ResolveGroundLinger,
            shieldRegenCoverage);
    }

    static FlaskGrounds.Coverage CoverWithGround(FlaskGrounds.Coverage coverage, FlaskGrounds.Ground ground, int? lingerMs = null)
    {
        int linger = lingerMs ?? ground.AdditionalLingerMs;
        if (linger > 0 && (linger > coverage.LingerMs || linger == coverage.LingerMs && ground.Ends > coverage.SourceEnds))
            return new(true, linger, ground.Ends);
        return coverage with { Inside = true };
    }

    static FlaskGrounds.Coverage ResolveGroundLinger(FlaskGrounds.Coverage previous, FlaskGrounds.Coverage current, double now)
    {
        double? until = previous.LingersUntil;
        // A naturally expired ground stopped covering the player at its deadline even if processed later.
        if (current.LingerMs < previous.LingerMs)
            until = Math.Max(until ?? double.NegativeInfinity, Math.Min(now, previous.SourceEnds) + previous.LingerMs / 1000.0);
        return current with { LingersUntil = until };
    }

    static bool SetConsecratedGroundBuff(Player player, bool on)
    {
        if (player.FlaskGrounds.SetConsecrated(on, () => 1) is not { } change) return false;
        if (change.Added) player.Area.Buffs.Set(player.Id, new(FlaskGrounds.ConsecratedBuffRow, player.Id));
        else player.Area.Buffs.Clear(player.Id, FlaskGrounds.ConsecratedBuffRow, player.Id);
        if (player.StatSourcesCache?.Key.Flags is ReadFlags flags && flags.WasRead("_while_on_consecrated_ground"))
            MarkPlayerStats(player, PlayerStatStep.Sources);
        return true;
    }

    static long OwnConsecratedGroundAccuracy(Player player, Func<uint, int> get) =>
        player.FlaskGrounds.Consecrated
            ? (long)get(Stat.YourConsecratedGroundGrantsAccuracyRatingPlusPct)
                * Math.Max(0L, 100L + get(Stat.ConsecratedGroundEffectPlusPct)) / 100
            : 0;

    static bool HasOwnConsecratedGroundAccuracy(Player player) =>
        StatSourceValues(player).GetValueOrDefault(Stat.YourConsecratedGroundGrantsAccuracyRatingPlusPct) != 0;

    static void ClearConsecratedGroundOnResurrect(Player player)
    {
        var state = player.FlaskGrounds;
        bool wasCurseImmune = state.CurseImmune;
        bool hadShieldRegeneration = state.ShieldRegeneration;
        state.OnConsecrated(alive: false, covered: false, now: AreaTime(player));
        bool changed = SetConsecratedGroundBuff(player, on: false);
        if (!changed && !wasCurseImmune && !hadShieldRegeneration) return;
        if (changed && HasOwnConsecratedGroundAccuracy(player)) RecomputePoolsAndSpeed(player);
        Automation(player).StatRevision++;
        MarkPlayerStats(player, PlayerStatStep.UtilityFlasks);
        MarkPlayerStats(player, PlayerStatStep.SelfVulnerability);
    }

    public static void AdvanceFlaskGrounds(Player player, PlayerUpdatesState updates)
    {
        if (!PlayerUpdatesCurrent(player, updates) || player.LeavingArea || player.Paused) return;
        double now = updates.Schedule.Now(player);
        var state = player.FlaskGrounds;
        if (!state.Any)
        {
            if (player.Instance is not null && player.PlayerLife > 0)
                UpdateConsecratedGroundCoverage(player, now, player.Walk.Position(now), alive: true);
            return;
        }
        _ = FlaskGroundArt;
        var pending = Automation(player);
        foreach (var ground in state.Expire(now))
            if (ground.Object is uint obj) pending.Packets.Add(new(InstanceProtocol.RemoveObject(obj),
                $"0x02bd remove effect 0x{obj:x} ({ground.Kind} ends)", WorldId: obj, RemovesObject: true));
        foreach (uint gone in state.BlindedMonsters().Except(player.Area.Monsters.Keys)) state.SetBlinded(gone, false, () => 0);
        foreach (uint gone in state.ProfaneMonsters().Except(player.Area.Monsters.Keys))
            state.SetProfane(gone, false, false, now, () => 0);
        SyncFlaskGroundZones(player);
        bool chilledAny = false;
        foreach (var (id, monster) in player.Area.Monsters)
        {
            bool inside = monster.Hostile && !monster.Dead && monster.Life > 0 && monster.Mods.Effects[Stat.CannotBeBlinded] == 0
                && InFlaskGround(player, FlaskGrounds.Kind.SmokeCloud, id);
            if (state.SetBlinded(id, inside, () => 1) is { } change)
            {
                if (change.Added) player.Area.Buffs.Set(id, new(FlaskGrounds.BlindedBuffRow, player.Id, Tag: (ushort)BuffTag.FlaskBlind));
                else player.Area.Buffs.Clear(id, FlaskGrounds.BlindedBuffRow, player.Id, tag: (ushort)BuffTag.FlaskBlind);
            }
            bool aliveMonster = monster.Hostile && !monster.Dead && monster.Life > 0;
            bool inProfane = aliveMonster && InFlaskGround(player, FlaskGrounds.Kind.ProfaneGround, id);
            // Aquamarine Flask's chilled ground: the same chill Arctic Armour's trail applies
            // (ReservationSkills): 0.3 s at the stated 10% action-speed slow, refreshed every 0.2 s while
            // a monster remains in the ground.
            if (aliveMonster && InFlaskGround(player, FlaskGrounds.Kind.ChilledGround, id))
            {
                chilledAny = true;
                InflictedLocked(player, monster, monster.Ailments.WithoutDamage(MonsterElementalAilments.Kind.Chill,
                    .3, now, _ => 0, n => monster.Mods.Effects[n], stated: 10), countAsInflicted: false);
            }
            if (state.SetProfane(id, inProfane, aliveMonster, now, () => 1) is { } profane)
            {
                if (profane.Added) player.Area.Buffs.Set(id, new(FlaskGrounds.ProfaneBuffRow, player.Id));
                else player.Area.Buffs.Clear(id, FlaskGrounds.ProfaneBuffRow, player.Id);
            }
        }
        if (chilledAny) PresentIn(player, .2);
        bool alive = player.PlayerLife > 0;
        var here = player.Walk.Position(now);
        var (stale, make) = state.Stationary(alive && !player.Walk.Moving(now) && !InTown(player), here);
        if (stale?.Object is uint old) pending.Packets.Add(new(InstanceProtocol.RemoveObject(old),
            $"0x02bd remove effect 0x{old:x} (stationary consecrated ground)", WorldId: old, RemovesObject: true));
        if (make > 0)
        {
            state.PlaceStationary(CreateOwnConsecratedGroundLocked(player, here, make,
                double.PositiveInfinity, StatSourceValues(player)));
            SyncFlaskGroundZones(player);
        }
        UpdateConsecratedGroundCoverage(player, now, here, alive);
        state.StopTickerIfIdle();
    }

    static IEnumerable<FlaskGrounds.Ground> CoveringConsecratedGrounds(Player player, double now, (int X, int Y) here)
    {
        // Fresh grounds cover their cells before the zone publishes its members.
        foreach (var owner in AreaPlayers(player))
        {
            if (owner.Closed || owner.LeavingArea || !ReferenceEquals(owner.Area, player.Area)) continue;
            foreach (var ground in owner.FlaskGrounds.Grounds)
                if (ground.Kind == FlaskGrounds.Kind.ConsecratedGround
                    && ground.Ends > now && ground.SourceAlive?.Invoke(now) != false && ground.Covers(here))
                    yield return ground;
        }
    }

    static int ConsecratedMaximumChaosResistance(Player player)
    {
        double now = AreaTime(player);
        int strongest = 0;
        foreach (var ground in CoveringConsecratedGrounds(player, now, player.Walk.Position(now)))
            strongest = Math.Max(strongest, ground.MaximumChaosResistance);
        return strongest;
    }

    static void UpdateConsecratedGroundCoverage(Player player, double now, (int X, int Y) here, bool alive)
    {
        var state = player.FlaskGrounds;
        var covering = CoveringConsecratedGrounds(player, now, here);
        bool wasCurseImmune = state.CurseImmune;
        bool hadShieldRegeneration = state.ShieldRegeneration;
        int previousRegen = state.EnhancedLifeRegenerationPerMinutePct;
        bool consecratedChanged = SetConsecratedGroundBuff(player, OnConsecratedGround(state, alive, covering, now));
        bool regenerationChanged = previousRegen != state.EnhancedLifeRegenerationPerMinutePct
            || hadShieldRegeneration != state.ShieldRegeneration;
        if (regenerationChanged) MarkPlayerStats(player, PlayerStatStep.UtilityFlasks);
        if (consecratedChanged || regenerationChanged || wasCurseImmune != state.CurseImmune)
        {
            Automation(player).StatRevision++;
            if (HasMapHexes(MapModsOf(player)) || consecratedChanged && HasOwnConsecratedGroundAccuracy(player))
                RecomputePoolsAndSpeed(player);
        }
    }

    // A nearby presentation: grounds placed (PresentNearby), walkers in or out of them, the player still or moving (a stat
    // condition), and each ground's end or linger (PresentIn).
    static async Task SendFlaskGrounds(Player player)
    {
        if (player.PlayerUpdatesState is not PlayerUpdatesState updates) return;
        AdvanceFlaskGrounds(player, updates);
        double now = updates.Schedule.Now(player);
        if (player.FlaskGrounds.NextChangeAt(now) is double next) PresentIn(player, next - now + 1e-6);
        if (!PlayerUpdatesCurrent(player, updates)) return;
        await PublishFlaskChanges(player);
    }
}
