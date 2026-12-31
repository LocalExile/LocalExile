using GameServer.Core.Diagnostics;
using GameServer.Core.Projectiles;
using GameServer.Core.World;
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

    static void DesecrateOnBlockLocked(Player player, double now, IReadOnlyDictionary<uint, int> stats)
    {
        int chance = stats.GetValueOrDefault(Stat.DesecrateOnBlockPctChanceToCreate);
        if (chance <= 0 || player.PlayerLife == 0 || player.Closed || player.LeavingArea || player.RageRetired || !CurrentGameWork) return;
        int radius = stats.GetValueOrDefault(Stat.DesecrateOnBlockBaseRadius);
        int durationMs = stats.GetValueOrDefault(Stat.DesecrateOnBlockDurationMs);
        int damagePerMinute = stats.GetValueOrDefault(Stat.DesecrateOnBlockBaseChaosDamageToDealPerMinute);
        if (radius <= 0 || durationMs <= 0 || damagePerMinute <= 0
            || DamageStats.ProhibitedOverTime(DamageType.Chaos, stats.GetValueOrDefault)
            || !RandomRolls.Chance(chance, 100, AreaRng(player))) return;
        var at = player.Walk.Position(now);
        ProjectilesFor(player).PlaceDamageGround(new(at.X, at.Y), radius, durationMs / 1000d, DamageType.Chaos,
            damagePerMinute / 60d, ProjectileRuntime.Time(now), desecrated: true);
    }

    static void WakeAlliesForGrounds(Player player)
    {
        foreach (var ally in AreaPlayers(player))
            if (!ReferenceEquals(ally, player) && !ally.Closed && !ally.LeavingArea)
                PresentNearby(ally);
    }

    // Ground creation belongs to the accepted charge transaction. Its art receipts and deadline survive
    // replacement, while taunt uses the same accepted character snapshot as the utility effect.
    static FlaskGrounds.Ground CreateOwnProfaneGroundLocked(Player player, (int X, int Y) at, int radius,
        double ends, IReadOnlyDictionary<uint, int> playerStats)
    {
        bool grantsChaoticMight = playerStats.GetValueOrDefault(Stat.YourProfaneGroundAlsoAffectsAlliesGrantingChaoticMight) != 0;
        if (grantsChaoticMight) WakeAlliesForGrounds(player);
        return new(FlaskGrounds.Kind.ProfaneGround, at.X, at.Y, radius, ends,
            QueueGroundArtLocked(player, FlaskGrounds.Kind.ProfaneGround, at, radius))
        {
            InflictsMalediction = playerStats.GetValueOrDefault(Stat.ProfaneGroundYouCreateInflictsMaledictionOnEnemies) != 0,
            GrantsChaoticMight = grantsChaoticMight,
        };
    }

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
                : new(kind, at.X, at.Y, radius, now + seconds, QueueGroundArtLocked(player, kind, at, radius))
                {
                    ChillIncreasesColdDamageTaken = kind == FlaskGrounds.Kind.ChilledGround
                        && playerStats.GetValueOrDefault(Stat.KeystoneColdPurist) != 0,
                };
            player.FlaskGrounds.Add(ground);
            PresentNearby(player);
            if (ServerTrace.Combat)
                ServerLog.EnqueueDiagnostic($"[gateway] flask ground {ground.Kind} at ({at.X}, {at.Y}) radius {radius} for {seconds:0.##} s" +
                    (ground.EnemyDamageTakenPct > 0 ? $", enemies on it take {ground.EnemyDamageTakenPct}% increased damage" : ""));
        }
    }

    // Bastion of Faith is checked at application, before the next zone refresh. A party member's
    // ground can grant the general buff but cannot supply this player's duration modifier.
    internal static Func<uint, int> DamagingAilmentDefencesAt(Player player, double now, Func<uint, int> read)
    {
        int pct = read(Stat.ConsecratedGroundDamagingAilmentDurationOnSelfPlusPct);
        if (pct == 0 || !player.FlaskGrounds.Covers(FlaskGrounds.Kind.ConsecratedGround, player.Walk.Position(now), now))
            return read;
        long scaled = pct * Math.Max(0L, 100L + read(Stat.ConsecratedGroundEffectPlusPct)) / 100;
        return scaled == 0 ? read : WithGround(read, scaled);

        // Ignite reads the derived reduction. Bleed and poison read the additive duration input.
        static Func<uint, int> WithGround(Func<uint, int> get, long change) => key => key switch
        {
            Stat.SelfIgniteDurationMinusPct => ActorScale.Saturate(get(key) - change),
            Stat.BaseAllAilmentDurationOnSelfPlusPct => ActorScale.Saturate(get(key) + change),
            _ => get(key)
        };
    }

    /// <summary>Bottled Faith: the increased damage taken a consecrated ground created now applies to enemies on it
    /// (the running flask effects' strongest).</summary>
    static int ConsecratedEnemyDamageTakenNow(Player player) =>
        UtilityFlaskStat(player, FlaskGrounds.EnemyDamageTakenStat);

    // The modifier belongs to this ground's creator and is captured once at creation.
    static FlaskGrounds.Ground CreateOwnConsecratedGroundLocked(Player player, (int X, int Y) at, int radius,
        double ends, IReadOnlyDictionary<uint, int> playerStats, int skillEnemyDamageTakenPct = 0)
    {
        if (playerStats.GetValueOrDefault(Stat.CreateProfaneGroundInsteadOfConsecratedGround) != 0)
            return CreateOwnProfaneGroundLocked(player, at, radius, ends, playerStats);
        if (playerStats.GetValueOrDefault(Stat.CreateFungalGroundInsteadOfConsecratedGround) != 0)
        {
            WakeAlliesForGrounds(player);
            return new(FlaskGrounds.Kind.FungalGround, at.X, at.Y, radius, ends,
                QueueGroundArtLocked(player, FlaskGrounds.Kind.FungalGround, at, radius));
        }
        if (playerStats.GetValueOrDefault(Stat.GainArcaneSurgeFor4SecondsWhenYouCreateConsecratedGroundWhileAffectedByZealotry) != 0)
            GainArcaneSurgeLocked(player, AreaTime(player));
        int enemyTaken = ActorScale.Saturate((long)ConsecratedEnemyDamageTakenNow(player) + skillEnemyDamageTakenPct
            + playerStats.GetValueOrDefault(Stat.ConsecratedGroundEnemyDamageTakenPlusPct)
            + playerStats.GetValueOrDefault(Stat.ConsecratedGroundEnemyDamageTakenPlusPctWhileAffectedByZealotry));
        // A flask may have waited for payment since capturing its use stats. Resolve the jewel at ground creation.
        int lingerMs = AffectingAuras(player).Any(aura => aura.EffectId == "Zealotry")
            ? StatSourceValues(player).GetValueOrDefault(
                Stat.ConsecratedGroundEffectLingersForMsAfterLeavingTheAreaWhileAffectedByZealotry)
            : 0;
        WakeAlliesForGrounds(player);
        return new(FlaskGrounds.Kind.ConsecratedGround, at.X, at.Y, radius, ends,
            QueueGroundArtLocked(player, FlaskGrounds.Kind.ConsecratedGround, at, radius), enemyTaken)
        {
            AccuracyRatingPct = CreatedConsecratedGroundAccuracy(playerStats),
            AdditionalLingerMs = lingerMs,
            ManaRegenerationIncrease = ActorScale.Saturate(
                (long)playerStats.GetValueOrDefault(Stat.YourConsecratedGroundGrantsManaRegenerationRatePlusPct)
                * Math.Max(0L, 100L + playerStats.GetValueOrDefault(Stat.ConsecratedGroundEffectPlusPct)) / 100),
            MaximumChaosResistance = ActorScale.Saturate((long)playerStats.GetValueOrDefault(Stat.YourConsecratedGroundGrantsMaxChaosResistancePlus)
                * Math.Max(0L, 100L + playerStats.GetValueOrDefault(Stat.ConsecratedGroundEffectPlusPct)) / 100),
            GrantsShieldRegeneration = playerStats.GetValueOrDefault(Stat.ConsecratedGroundAlliesRecoverEsAsWellAsLifeFromLifeRegeneration) != 0,
            OwnerLingerMs = playerStats.GetValueOrDefault(FlaskGrounds.LingerStat),
        };
    }

    /// <summary>The strongest value of a stat the running utility flasks grant (their "during effect" mods).</summary>
    public static int UtilityFlaskStat(Player player, uint stat) =>
        player.UtilityFlaskEffects.MaximumStat(stat, AreaTime(player));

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

    static void CreateFreezeRewardGroundLocked(Player player, SpawnedMonster target, FlaskGrounds.Kind kind, double now,
        IReadOnlyDictionary<uint, int> stats)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return;
        var at = target.Walk.Position(now);
        const int radius = 14;
        const double seconds = 3;
        var ground = kind == FlaskGrounds.Kind.ConsecratedGround
            ? CreateOwnConsecratedGroundLocked(player, at, radius, now + seconds, stats)
            : new FlaskGrounds.Ground(kind, at.X, at.Y, radius, now + seconds, QueueGroundArtLocked(player, kind, at, radius));
        player.FlaskGrounds.Add(ground);
        PresentNearby(player);
    }

    static void MaybeCreateProfaneGroundLocked(Player player, (int X, int Y) at, IReadOnlyDictionary<uint, int> playerStats)
    {
        int chance = FlaskGrounds.ProfaneChance(name => name is var key ? playerStats.GetValueOrDefault(key) : 0);
        if (chance <= 0 || AreaRng(player).Next(100) >= chance) return;
        player.FlaskGrounds.Add(CreateOwnProfaneGroundLocked(player, at, FlaskGrounds.ProfaneRadius,
            AreaTime(player) + FlaskGrounds.ProfaneSeconds, playerStats));
        PresentNearby(player);
    }

    public static uint? QueueGroundArtLocked(Player player, FlaskGrounds.Kind kind, (int X, int Y) at, int radius)
    {
        return FlaskGroundArt.TryGetValue(kind, out var art) ? QueueGroundArtLocked(player, art, at, radius) : null;
    }

    static uint QueueGroundArtLocked(Player player, (string Ao, int ArtRadius) art, (int X, int Y) at, int radius)
    {
        uint obj = player.TakeObjectId();
        float scale = (float)(radius * (250.0 / 23) / Math.Max(1, art.ArtRadius));
        var effect = new EffectObject(at.X, at.Y, art.Ao) { Flags0 = EffectObject.FixedRotation, Scale = scale };
        var packets = Automation(player).Packets;
        var create = InstanceEntities.CreateObject(obj, InstanceEntities.ObjectTypeHash(EffectObject.TypePath), effect.Blob());
        lock (packets)
        {
            packets.Add(new(create, $"0x02bb create effect 0x{obj:x} {art.Ao} at ({at.X}, {at.Y}), scale {scale:0.###} for radius {radius}",
                WorldId: obj, CreatesObject: true));
            packets.Add(new(InstanceProtocol.EnterWakeZone(obj), WorldId: obj));
        }
        return obj;
    }

    // The current area claim advances flask and stationary grounds together: expiry, smoke, linger and
    // presentation cannot be stranded in an old timer when Game is replaced.
    // The grounds are zones (one per ground, at it) reaching the player and the hostile monsters; a walker in or out
    // presents them again.
    static void RemoveGroundArtLocked(Player player, FlaskGrounds.Ground ground)
    {
        if (ground.Object is uint obj) Automation(player).QueuePacket(new(InstanceProtocol.RemoveObject(obj),
            $"0x02bd remove effect 0x{obj:x} ({ground.Kind} ends)", WorldId: obj, RemovesObject: true));
    }

    const ZoneKind FlaskGroundZones = ZoneKind.FlaskGrounds;

    static void SyncFlaskGroundZones(Player player)
    {
        var hostile = ReachesHostileMonsters(player, body: false);
        SyncZones(player, player.Id, FlaskGroundZones, player.FlaskGrounds.Grounds
            .Where(ground => ground.Kind != FlaskGrounds.Kind.Slipstream).Select(g => (g.Id, g.Radius, (g.X, g.Y))),
            new(id => IsPlayerId(id.Value) ? 0 : hostile(id), Changed: id =>
            {
                PresentNearby(player);
                if (id.Value != player.Id && IsPlayerId(id.Value) && AreaPlayer(player, id.Value) is { } ally)
                    PresentNearby(ally);
            }));
    }

    // Whether a ground of the kind covers the monster.
    static bool InFlaskGround(Player player, FlaskGrounds.Kind kind, uint id) =>
        player.FlaskGrounds.Grounds.Any(g => g.Kind == kind && InZone(player, player.Id, FlaskGroundZones, g.Id, id));

    static bool EnemyOnConsecratedGround(Player player, uint id)
    {
        if (!player.Area.Monsters.ContainsKey(id)) return false;
        if (HasEnemyConsecratedGround(player, id)) return true;
        if (player.Instance is { } instance)
        {
            var players = instance.PlayersSnapshot;
            for (int i = 0; i < players.Length; i++)
            {
                var peer = players[i];
                if (ReferenceEquals(peer, player) || !ReferenceEquals(peer.Area, player.Area)
                    || !peer.Connection.PlayerSent)
                    continue;
                if (HasEnemyConsecratedGround(peer, id)) return true;
            }
        }
        return false;
    }

    static bool HasEnemyConsecratedGround(Player owner, uint id)
    {
        if (owner.Closed || owner.LeavingArea || !owner.FlaskGrounds.Any) return false;
        double now = AreaTime(owner);
        foreach (var ground in owner.FlaskGrounds.Grounds)
            if (ground.Kind == FlaskGrounds.Kind.ConsecratedGround && now < ground.Ends
                && (ground.SourceAlive?.Invoke(now) ?? true)
                && InZone(owner, owner.Id, FlaskGroundZones, ground.Id, id))
                return true;
        return false;
    }

    static int ConsecratedEnemyDamageTaken(Player player, uint id, Player? excluding = null)
    {
        if (!player.Area.Monsters.ContainsKey(id)) return 0;
        int best = player == excluding ? 0 : MaxEnemyConsecratedDamageTaken(player, id);
        if (player.Instance is { } instance)
        {
            var players = instance.PlayersSnapshot;
            for (int i = 0; i < players.Length; i++)
            {
                var peer = players[i];
                if (ReferenceEquals(peer, player) || peer == excluding
                    || !ReferenceEquals(peer.Area, player.Area) || !peer.Connection.PlayerSent)
                    continue;
                best = Math.Max(best, MaxEnemyConsecratedDamageTaken(peer, id));
            }
        }
        return best;
    }

    static int MaxEnemyConsecratedDamageTaken(Player owner, uint id)
    {
        if (owner.Closed || owner.LeavingArea || !owner.FlaskGrounds.Any) return 0;
        double now = AreaTime(owner);
        int best = 0;
        foreach (var ground in owner.FlaskGrounds.Grounds)
            if (ground.Kind == FlaskGrounds.Kind.ConsecratedGround && now < ground.Ends
                && (ground.SourceAlive?.Invoke(now) ?? true)
                && InZone(owner, owner.Id, FlaskGroundZones, ground.Id, id))
                best = Math.Max(best, Math.Max(0, ground.EnemyDamageTakenPct));
        return best;
    }

    internal static bool OnConsecratedGround(FlaskGrounds.State state, bool alive,
        IEnumerable<FlaskGrounds.Ground> covering, double now)
    {
        FlaskGrounds.Coverage accuracyCoverage = default;
        int accuracy = 0;
        FlaskGrounds.Coverage coverage = default, curseCoverage = default, enhancedRegenCoverage = default, shieldRegenCoverage = default;
        (int Value, Dictionary<int, FlaskGrounds.Coverage>? Lingers) chaos = default;
        FlaskGrounds.Coverage manaGroundCoverage = default;
        int enhancedRegen = 0, manaRegenerationIncrease = 0;
        int stateLingerMs = state.LingerMs;
        foreach (var ground in covering)
            AccumulateConsecratedGround(ground, stateLingerMs, ref coverage, ref curseCoverage,
                ref enhancedRegenCoverage, ref shieldRegenCoverage, ref enhancedRegen, ref chaos, ref manaGroundCoverage, ref manaRegenerationIncrease, ref accuracyCoverage, ref accuracy);
        if (alive) state.SetAccuracyCoverage(now, accuracyCoverage, accuracy, ResolveGroundLinger);
        return state.OnConsecrated(alive, now, coverage, curseCoverage, enhancedRegenCoverage, enhancedRegen,
            ResolveGroundLinger, shieldRegenCoverage, chaos, manaGroundCoverage, manaRegenerationIncrease);
    }

    // State.OnConsecrated adds the recipient's own LingerMs on top of coverage/curse/enhancedRegen, so only the excess
    // from the creator's OwnerLingerMs goes into their Coverage; shieldRegenCoverage carries the full linger directly.
    static void AccumulateConsecratedGround(FlaskGrounds.Ground ground, int stateLingerMs,
        ref FlaskGrounds.Coverage coverage, ref FlaskGrounds.Coverage curseCoverage,
        ref FlaskGrounds.Coverage enhancedRegenCoverage, ref FlaskGrounds.Coverage shieldRegenCoverage,
        ref int enhancedRegen, ref (int Value, Dictionary<int, FlaskGrounds.Coverage>? Lingers) chaos,
        ref FlaskGrounds.Coverage manaGroundCoverage, ref int manaRegenerationIncrease,
        ref FlaskGrounds.Coverage accuracyCoverage, ref int accuracy)
    {
        if (ground.Kind != FlaskGrounds.Kind.ConsecratedGround) return;
        if (ground.AccuracyRatingPct > 0 && ground.AccuracyRatingPct >= accuracy)
        {
            if (accuracy < ground.AccuracyRatingPct) accuracyCoverage = default;
            accuracy = ground.AccuracyRatingPct;
            accuracyCoverage = CoverWithGround(accuracyCoverage, ground,
                ActorScale.Saturate((long)ground.AdditionalLingerMs + ground.OwnerLingerMs));
        }
        int linger = ActorScale.Saturate((long)ground.AdditionalLingerMs + Math.Max(0, ground.OwnerLingerMs - stateLingerMs));
        coverage = CoverWithGround(coverage, ground, linger);
        if (ground.GrantsCurseImmunity) curseCoverage = CoverWithGround(curseCoverage, ground, linger);
        if (ground.ManaRegenerationIncrease > 0 && ground.ManaRegenerationIncrease >= manaRegenerationIncrease)
        {
            if (ground.ManaRegenerationIncrease > manaRegenerationIncrease) manaGroundCoverage = default;
            manaRegenerationIncrease = ground.ManaRegenerationIncrease;
            manaGroundCoverage = CoverWithGround(manaGroundCoverage, ground, linger);
        }
        if (ground.MaximumChaosResistance is > 0 and var bonus)
        {
            chaos.Value = Math.Max(chaos.Value, bonus);
            int duration = ActorScale.Saturate((long)ground.AdditionalLingerMs + ground.OwnerLingerMs);
            if (duration > 0)
            {
                chaos.Lingers ??= [];
                chaos.Lingers[bonus] = CoverWithGround(chaos.Lingers.GetValueOrDefault(bonus), ground, duration);
            }
        }
        if (ground.GrantsShieldRegeneration)
            shieldRegenCoverage = CoverWithGround(shieldRegenCoverage, ground,
                ActorScale.Saturate((long)ground.AdditionalLingerMs + ground.OwnerLingerMs));
        if (ground.LifeRegenerationPerMinutePct > FlaskGrounds.DefaultConsecratedRegenPerMinutePct)
        {
            enhancedRegenCoverage = CoverWithGround(enhancedRegenCoverage, ground, linger);
            enhancedRegen = Math.Max(enhancedRegen, ground.LifeRegenerationPerMinutePct);
        }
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

    static bool MinionHasPiousGround(Player player, GolemState.Golem minion, double now)
    {
        var at = minion.Monster.Walk.Position(now);
        foreach (var owner in AreaPlayers(player))
        {
            if (owner.Closed || owner.LeavingArea || !ReferenceEquals(owner.Area, player.Area)) continue;
            foreach (var ground in owner.FlaskGrounds.Grounds)
            {
                if (ground.Kind != FlaskGrounds.Kind.ConsecratedGround || !ground.GrantsShieldRegeneration
                    || now >= ground.Ends || ground.SourceAlive?.Invoke(now) == false || !ground.Covers(at)) continue;
                double linger = Math.Max(0, (long)ground.OwnerLingerMs + ground.AdditionalLingerMs) / 1000d;
                minion.PiousGroundUntil = Math.Max(minion.PiousGroundUntil, now + linger);
            }
        }
        return now <= minion.PiousGroundUntil;
    }

    static int CreatedConsecratedGroundAccuracy(IReadOnlyDictionary<uint, int> stats) =>
        ActorScale.Saturate((long)stats.GetValueOrDefault(Stat.YourConsecratedGroundGrantsAccuracyRatingPlusPct)
            * Math.Max(0L, 100L + stats.GetValueOrDefault(Stat.ConsecratedGroundEffectPlusPct)) / 100);

    static void ClearConsecratedGroundOnResurrect(Player player)
    {
        var state = player.FlaskGrounds;
        bool wasCurseImmune = state.CurseImmune;
        bool hadAccuracy = state.AccuracyRatingPct != 0;
        bool wasChaoticMight = state.ChaoticMight;
        bool hadShieldRegeneration = state.ShieldRegeneration;
        int previousChaos = state.MaximumChaosResistance;
        state.OnConsecrated(alive: false, covered: false, now: AreaTime(player));
        state.OnChaoticMightProfane(alive: false, covered: false, now: AreaTime(player));
        SetGroundChaoticMight(player, active: false);
        bool changed = SetConsecratedGroundBuff(player, on: false);
        if (!hadAccuracy && !changed && !wasCurseImmune && !wasChaoticMight && !hadShieldRegeneration && previousChaos == 0) return;
        if (previousChaos != 0 || hadAccuracy) RecomputePoolsAndSpeed(player);
        if (wasChaoticMight) MarkPlayerStats(player, PlayerStatStep.Sources);
        Automation(player).StatRevision++;
        MarkPlayerStats(player, PlayerStatStep.UtilityFlasks);
        MarkPlayerStats(player, PlayerStatStep.SelfVulnerability);
    }

    const string ProfaneMaledictionSourceKey = "profane_ground_malediction";

    static bool AnyAllyConsecratedGroundCovers(Player player, double now, out (int X, int Y) here)
    {
        bool haveHere = false;
        here = default;
        foreach (var owner in AreaPlayers(player))
        {
            if (ReferenceEquals(owner, player) || owner.Closed || owner.LeavingArea || !owner.FlaskGrounds.Any) continue;
            if (!haveHere) { here = player.Walk.Position(now); haveHere = true; }
            if (owner.FlaskGrounds.Covers(FlaskGrounds.Kind.ConsecratedGround, here)) return true;
        }
        return false;
    }

    static bool AnyAllyHasChaoticMightProfane(Player player)
    {
        foreach (var owner in AreaPlayers(player))
        {
            if (owner == player || owner.Closed || owner.LeavingArea || !owner.FlaskGrounds.Any) continue;
            foreach (var ground in owner.FlaskGrounds.Grounds)
                if (ground.Kind == FlaskGrounds.Kind.ProfaneGround && ground.GrantsChaoticMight) return true;
        }
        return false;
    }

    internal static bool AllyOnChaoticMightProfaneGround(Player player, (int X, int Y) at, double now)
    {
        foreach (var owner in AreaPlayers(player))
        {
            if (owner.Closed || owner.LeavingArea || !owner.FlaskGrounds.Any) continue;
            foreach (var ground in owner.FlaskGrounds.Grounds)
                if (ground.Kind == FlaskGrounds.Kind.ProfaneGround && ground.GrantsChaoticMight
                    && now < ground.Ends && ground.Covers(at))
                    return true;
        }
        return false;
    }

    public static void AdvanceFlaskGrounds(Player player, PlayerUpdatesState updates)
    {
        if (player.FlaskGrounds.Any) _ = FlaskGroundArt;
        if (!PlayerUpdatesCurrent(player, updates) || player.LeavingArea || player.Paused) return;
        double now = updates.Schedule.Now(player);
        var state = player.FlaskGrounds;
        if (!state.Any && !state.ChaoticMight && !AnyAllyHasChaoticMightProfane(player))
        {
            // Nothing of its own lingers (State.Any covers the consecrated buff and its lingers): only an ally's patch here
            // can start one.
            if (player.Instance is not null && AnyAllyConsecratedGroundCovers(player, now, out var at))
                RefreshConsecratedGroundCoverage(player, state, at, now, player.PlayerLife > 0);
            return;
        }
        var pending = Automation(player);
        var endedGrounds = state.Expire(now);
        foreach (var ground in endedGrounds) RemoveGroundArtLocked(player, ground);
        if (endedGrounds.Any(ground => ground.Kind == FlaskGrounds.Kind.Slipstream))
        {
            SyncSlipstreamZones(player);
            SkillDynamic.MarkChanged(player, SkillDynamicKey.ActionFactor);
            foreach (var peer in AreaPlayers(player))
                if (!ReferenceEquals(peer, player) && !peer.Closed && !peer.LeavingArea && ReferenceEquals(peer.Area, player.Area))
                    SkillDynamic.MarkChanged(peer, SkillDynamicKey.ActionFactor);
        }
        if (endedGrounds.Any(g => g.Kind == FlaskGrounds.Kind.ConsecratedGround || g.Kind == FlaskGrounds.Kind.ProfaneGround && g.GrantsChaoticMight))
            WakeAlliesForGrounds(player);
        foreach (uint gone in state.BlindedMonsters().Except(player.Area.Monsters.Keys)) state.SetBlinded(gone, false, () => 0);
        foreach (uint gone in state.ProfaneMonsters().Except(player.Area.Monsters.Keys))
            state.SetProfane(gone, false, false, now, () => 0);
        SyncFlaskGroundZones(player);
        bool groundAilmentAny = false;
        var currentGrounds = state.Grounds;
        foreach (var (id, monster) in player.Area.Monsters)
        {
            bool inside = monster.Hostile && !monster.Dead && monster.Life > 0 && monster.Mods.Effects[Stat.CannotBeBlinded] == 0
                && InFlaskGround(player, FlaskGrounds.Kind.SmokeCloud, id);
            if (state.SetBlinded(id, inside, () => 1) is { } change)
            {
                RecordAreaBlind(player, monster, state, change.Added, now);
                if (change.Added) player.Area.Buffs.Set(id, new(FlaskGrounds.BlindedBuffRow, player.Id, Tag: (ushort)BuffTag.FlaskBlind));
                else player.Area.Buffs.Clear(id, FlaskGrounds.BlindedBuffRow, player.Id, tag: (ushort)BuffTag.FlaskBlind);
            }
            bool aliveMonster = monster.Hostile && !monster.Dead && monster.Life > 0;
            bool targetable = aliveMonster && !monster.EntranceGrace && !BanditChoices.IsProtectedLeader(player, monster);
            bool inProfane = false, profaneMalediction = false;
            if (targetable)
                for (int i = 0; i < currentGrounds.Length; i++)
                {
                    var g = currentGrounds[i];
                    if (g.Kind != FlaskGrounds.Kind.ProfaneGround || !InZone(player, player.Id, FlaskGroundZones, g.Id, id)) continue;
                    inProfane = true;
                    profaneMalediction |= g.InflictsMalediction;
                }
            // Aquamarine Flask's chilled ground: the same chill Arctic Armour's trail applies
            // (ReservationSkills): 0.3 s at the stated 10% action-speed slow, refreshed every 0.2 s while
            // a monster remains in the ground.
            if (targetable && player.FlaskGrounds.Grounds.Where(g => g.Kind == FlaskGrounds.Kind.ChilledGround
                    && InZone(player, player.Id, FlaskGroundZones, g.Id, id))
                .MaxBy(g => g.ChillIncreasesColdDamageTaken) is { } chilledGround)
            {
                groundAilmentAny = true;
                InflictedLocked(player, monster, monster.Ailments.ApplyAuraEffect(MonsterElementalAilments.Kind.Chill,
                    (1UL << 61) | player.Id, .3, now, _ => 0, n => monster.Effects[n], stated: 10,
                    coldTakenFromChill: chilledGround.ChillIncreasesColdDamageTaken, owner: player.Id), countAsInflicted: false);
            }
            if (targetable && InFlaskGround(player, FlaskGrounds.Kind.ShockedGround, id))
            {
                groundAilmentAny = true;
                InflictedLocked(player, monster, monster.Ailments.WithoutDamage(MonsterElementalAilments.Kind.Shock,
                    .3, now, _ => 0, n => monster.Mods.Effects[n], stated: FlaskGrounds.ShockedGroundPct), countAsInflicted: false);
            }
            if (state.SetProfane(id, inProfane, aliveMonster, now, () => 1, profaneMalediction) is { } profane)
            {
                if (profane.Added) player.Area.Buffs.Set(id, new(FlaskGrounds.ProfaneBuffRow, player.Id));
                else player.Area.Buffs.Clear(id, FlaskGrounds.ProfaneBuffRow, player.Id);
            }
            bool hasMalediction = aliveMonster && state.ProfaneMalediction(id);
            bool hadMalediction = monster.HasSourceValues && monster.HasSourceValue(player.Id, ProfaneMaledictionSourceKey);
            if (hasMalediction != hadMalediction)
            {
                monster.SetSourceValue(player.Id, ProfaneMaledictionSourceKey, hasMalediction ? 1 : 0);
                PresentMaledictionLocked(player, id, monster, now);
            }
        }
        if (groundAilmentAny) PresentIn(player, .2);
        bool alive = player.PlayerLife > 0;
        var here = player.Walk.Position(now);
        var (stale, make) = state.Stationary(alive && !player.Walk.Moving(now) && !InTown(player), here);
        if (stale?.Object is uint old) pending.QueuePacket(new(InstanceProtocol.RemoveObject(old),
            $"0x02bd remove effect 0x{old:x} (stationary consecrated ground)", WorldId: old, RemovesObject: true));
        if (stale is not null && (stale.Kind == FlaskGrounds.Kind.ConsecratedGround || stale.Kind == FlaskGrounds.Kind.ProfaneGround && stale.GrantsChaoticMight))
            WakeAlliesForGrounds(player);
        if (make > 0)
        {
            state.PlaceStationary(CreateOwnConsecratedGroundLocked(player, here, make,
                double.PositiveInfinity, StatSourceValues(player)));
            SyncFlaskGroundZones(player);
        }
        bool coveredByChaoticMightProfane = false;
        double chaoticMightEnds = double.NegativeInfinity;
        foreach (var owner in AreaPlayers(player))
        {
            if (owner.Closed || owner.LeavingArea || !owner.FlaskGrounds.Any) continue;
            foreach (var g in owner.FlaskGrounds.Grounds)
                if (g.Kind == FlaskGrounds.Kind.ProfaneGround && g.GrantsChaoticMight
                    && now < g.Ends && (InZone(owner, owner.Id, FlaskGroundZones, g.Id, player.Id) || g.Covers(here)))
                {
                    coveredByChaoticMightProfane = true;
                    if (g.Ends > chaoticMightEnds) chaoticMightEnds = g.Ends;
                }
        }
        bool wasChaoticMight = state.ChaoticMight;
        bool nowChaoticMight = state.OnChaoticMightProfane(alive, coveredByChaoticMightProfane, now, chaoticMightEnds);
        if (wasChaoticMight != nowChaoticMight)
        {
            SetGroundChaoticMight(player, nowChaoticMight);
            MarkPlayerStats(player, PlayerStatStep.Sources);
            pending.StatRevision++;
            PresentStats(player);
        }
        RefreshConsecratedGroundCoverage(player, state, here, now, alive);
        state.StopTickerIfIdle();
    }

    static void RefreshConsecratedGroundCoverage(Player player, FlaskGrounds.State state, (int X, int Y) here,
        double now, bool alive)
    {
        // The cells of a new patch are known before its zone publishes the members.
        FlaskGrounds.Coverage accuracyCoverage = default;
        int accuracy = 0;
        FlaskGrounds.Coverage coverage = default, curseCoverage = default, enhancedRegenCoverage = default, shieldRegenCoverage = default;
        (int Value, Dictionary<int, FlaskGrounds.Coverage>? Lingers) chaos = default;
        FlaskGrounds.Coverage manaGroundCoverage = default;
        int enhancedRegen = 0, manaRegenerationIncrease = 0;
        int stateLingerMs = state.LingerMs;
        foreach (var owner in AreaPlayers(player))
        {
            if (owner.Closed || owner.LeavingArea || !owner.FlaskGrounds.Any
                || !owner.FlaskGrounds.Covers(FlaskGrounds.Kind.ConsecratedGround, here)) continue;
            foreach (var g in owner.FlaskGrounds.Grounds)
                if (g.Kind == FlaskGrounds.Kind.ConsecratedGround && now < g.Ends
                    && (g.SourceAlive?.Invoke(now) ?? true) && g.Covers(here))
                    AccumulateConsecratedGround(g, stateLingerMs, ref coverage, ref curseCoverage,
                        ref enhancedRegenCoverage, ref shieldRegenCoverage, ref enhancedRegen, ref chaos, ref manaGroundCoverage, ref manaRegenerationIncrease, ref accuracyCoverage, ref accuracy);
        }
        bool wasCurseImmune = state.CurseImmune;
        bool hadShieldRegeneration = state.ShieldRegeneration;
        int previousChaos = state.MaximumChaosResistance;
        int previousRegen = state.EnhancedLifeRegenerationPerMinutePct;
        int previousAccuracy = state.AccuracyRatingPct;
        int previousManaRegen = state.ManaRegenerationIncrease;
        if (alive) state.SetAccuracyCoverage(now, accuracyCoverage, accuracy, ResolveGroundLinger);
        bool consecratedChanged = SetConsecratedGroundBuff(player, state.OnConsecrated(alive, now, coverage,
            curseCoverage, enhancedRegenCoverage, enhancedRegen, ResolveGroundLinger, shieldRegenCoverage, chaos,
            manaGroundCoverage, manaRegenerationIncrease));
        bool regenerationChanged = previousRegen != state.EnhancedLifeRegenerationPerMinutePct
            || previousManaRegen != state.ManaRegenerationIncrease
            || hadShieldRegeneration != state.ShieldRegeneration;
        bool resistanceChanged = previousChaos != state.MaximumChaosResistance;
        bool accuracyChanged = previousAccuracy != state.AccuracyRatingPct;
        if (accuracyChanged || regenerationChanged || resistanceChanged) MarkPlayerStats(player, PlayerStatStep.UtilityFlasks);
        if (consecratedChanged || accuracyChanged || regenerationChanged || resistanceChanged || wasCurseImmune != state.CurseImmune)
        {
            Automation(player).StatRevision++;
            if (resistanceChanged || HasMapHexes(MapModsOf(player)) || accuracyChanged)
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
