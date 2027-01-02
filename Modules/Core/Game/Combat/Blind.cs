using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;

/// <summary>Blind inputs captured before an accepted hit chooses its attack/spell and critical result.</summary>
public readonly record struct BlindHitInput(long GlobalChance, long AttackChance, long CriticalChance, int Effect, double Seconds)
{
    static int Saturate(long value) => (int)Math.Clamp(value, (long)int.MinValue, int.MaxValue);
    public static BlindHitInput Capture(IReadOnlyDictionary<uint, int> player,
        IReadOnlyDictionary<uint, int>? own = null, IReadOnlyDictionary<uint, int>? weaponLocal = null)
    {
        static long Sum(IReadOnlyDictionary<uint, int> player, IReadOnlyDictionary<uint, int>? own, uint key) =>
            (long)player.GetValueOrDefault(key) + (own?.GetValueOrDefault(key) ?? 0);
        int durationPct = Saturate(Sum(player, own, Stat.BlindDurationPlusPct));
        return new BlindHitInput(
            Sum(player, own, Stat.GlobalChanceToBlindOnHitPct),
            Sum(player, own, Stat.AttacksChanceToBlindOnHitPct),
            Sum(player, own, Stat.PctChanceToBlindOnCriticalStrike),
            Saturate(Sum(player, own, Stat.BlindEffectPlusPct)),
            Game.HitDebuffSeconds * Math.Max(0, 1 + durationPct / 100.0))
        {
            SpellChance = Sum(player, own, Stat.SpellsChanceToBlindOnHitPct),
            GlobalVsBleedingChance = Sum(player, own, Stat.GlobalChanceToBlindOnHitPctVsBleedingEnemies),
            AttackVsBleedingChance = Sum(player, own, Stat.AttackChanceToBlindOnHitPctVsBleedingEnemies),
        }.WithWeapon(weaponLocal);
    }

    public BlindHitInput WithWeapon(IReadOnlyDictionary<uint, int>? weaponLocal)
    {
        int local = weaponLocal?.GetValueOrDefault(Stat.LocalChanceToBlindOnHitPct) ?? 0;
        return local == 0 ? this : this with { AttackChance = AttackChance + local };
    }

    public static BlindHitInput CaptureSecondary(IReadOnlyDictionary<uint, int> player,
        IReadOnlyDictionary<uint, int>? skill = null) =>
        Capture(player, skill) with { AttackChance = 0, SpellChance = 0, AttackVsBleedingChance = 0 };

    public static BlindHitInput Capture(Func<uint, int> get) => new(
        get(Stat.GlobalChanceToBlindOnHitPct), get(Stat.AttacksChanceToBlindOnHitPct),
        get(Stat.PctChanceToBlindOnCriticalStrike), get(Stat.BlindEffectPlusPct), Game.BlindSeconds(get))
        {
            SpellChance = get(Stat.SpellsChanceToBlindOnHitPct),
            GlobalVsBleedingChance = get(Stat.GlobalChanceToBlindOnHitPctVsBleedingEnemies),
            AttackVsBleedingChance = get(Stat.AttackChanceToBlindOnHitPctVsBleedingEnemies),
        };
    public static BlindHitInput Capture(Func<uint, long> get) => new(
        get(Stat.GlobalChanceToBlindOnHitPct), get(Stat.AttacksChanceToBlindOnHitPct),
        get(Stat.PctChanceToBlindOnCriticalStrike), Saturate(get(Stat.BlindEffectPlusPct)),
        Game.BlindSeconds(name => Saturate(get(name))))
        {
            SpellChance = get(Stat.SpellsChanceToBlindOnHitPct),
            GlobalVsBleedingChance = get(Stat.GlobalChanceToBlindOnHitPctVsBleedingEnemies),
            AttackVsBleedingChance = get(Stat.AttackChanceToBlindOnHitPctVsBleedingEnemies),
        };
    public long SpellChance { get; init; }
    public long GlobalVsBleedingChance { get; init; }
    public long AttackVsBleedingChance { get; init; }
    public int Chance(bool spell, bool critical) => Chance(spell, critical, bleeding: false);

    public int Chance(bool spell, bool critical, bool bleeding) => (int)Math.Clamp(GlobalChance
        + (spell ? SpellChance : AttackChance) + (critical ? CriticalChance : 0)
        + (bleeding ? GlobalVsBleedingChance + (spell ? 0 : AttackVsBleedingChance) : 0), 0, 100);
}

public static partial class Game
{
    static readonly RuleTable<Player, GameArea> HostileSmokeBlindAreas = new();

    internal static bool IsPlayerInHostileSmoke(Player player) =>
        HostileSmokeBlindAreas.TryGetValue(player, out var area) && ReferenceEquals(area, player.Area);

    internal static void SetPlayerInHostileSmoke(Player player, bool inSmoke)
    {
        bool was = IsPlayerInHostileSmoke(player);
        if (was == inSmoke) return;
        if (inSmoke) HostileSmokeBlindAreas.AddOrUpdate(player, player.Area);
        else HostileSmokeBlindAreas.Remove(player);
        MarkPlayerBlind(player);
        PresentNearby(player);
    }

    static bool BlindImmune(Player player, IReadOnlyDictionary<uint, int>? playerStats = null)
    {
        uint key = Stat.CannotBeBlinded;
        return (playerStats ?? StatSourceValues(player)).GetValueOrDefault(key) != 0;
    }
    static (int Less, double Until) PlayerBlindValue(Player player, IReadOnlyDictionary<uint, int>? playerStats = null)
    {
        var state = ResourceEffectsOf(player);
        double now = ResourceEffectsTime(player);
        var value = state.PlayerBlind.Read(now, player.PlayerLife == 0);
        if (state.PlayerBlind.NextEnd is double end) StatsChangeAt(end, () => ResourceEffectsTime(player));
        if (player.PlayerLife == 0 && playerStats is null) return value;
        var stats = playerStats ?? StatSourceValues(player);
        bool selfBlinded = player.PlayerLife > 0 && (stats.GetValueOrDefault(Stat.KeystoneBlindMonk) != 0
            || stats.GetValueOrDefault(Stat.YouAreBlind) != 0 || IsPlayerInHostileSmoke(player));
        if ((value.Less > 0 || selfBlinded) && BlindImmune(player, stats))
            return state.PlayerBlind.Read(now, true);
        if (selfBlinded && value.Less <= 20) return (20, double.PositiveInfinity);
        return value;
    }
    static int SecondSightCriticalMore(Player player, IReadOnlyDictionary<uint, int> stats, bool melee)
    {
        if (!melee) return 0;
        int more = SecondSightModifier(stats);
        if (more == 0) return 0;
        bool blind = PlayerBlindValue(player, stats).Less > 0;
        if (SkillDynamic.Tracker is not null)
            SkillDynamic.Record(SkillDynamicKey.PlayerBlind, blind ? 1 : 0);
        return blind ? more : 0;
    }

    static int SecondSightModifier(IReadOnlyDictionary<uint, int> stats)
    {
        int more = stats.GetValueOrDefault(Stat.KeystoneBlindMonkMeleeCriticalStrikeChancePlusPctFinal);
        return more == 0 && stats.GetValueOrDefault(Stat.KeystoneBlindMonk) != 0
            ? TimelessAndRageMasteryMechanics.SecondSightMeleeCritMorePct : more;
    }

    /// <summary>Effective accuracy/evasion penalty (%) and active Blind expiry, or (0, 0) when clear.
    /// An unaffected player keeps the expiry with a zero penalty. A permanent self-Blind has infinite expiry.</summary>
    public static (int Less, double Until) PlayerBlindInfo(Player player)
    {
        var stats = player.PlayerLife > 0 ? StatSourceValues(player) : null;
        var blind = PlayerBlindValue(player, stats);
        return (EffectiveBlindPenalty(blind.Less, stats), blind.Until);
    }

    static int EffectiveBlindPenalty(int less, IReadOnlyDictionary<uint, int>? stats) =>
        less != 0 && stats is not null && stats.GetValueOrDefault(Stat.UnaffectedByBlind) != 0 ? 0 : less;

    // Snapshot value for SkillDynamicKey.PlayerBlind: the same Blind condition the skill record read, using the stat
    // graph's current final stats so it matches the build's final-stats decision rather than the raw sources.
    static bool PlayerBlindDynamicValue(Player player)
    {
        var stats = FrameStatsOf.TryGetValue(player, out var frame) && frame.Graph is { } graph
            ? graph.Values : null;
        return PlayerBlindValue(player, stats).Less > 0;
    }

    static int PlayerBlindPenalty(Player player, IReadOnlyDictionary<uint, int>? playerStats = null)
    {
        var stats = playerStats ?? (player.PlayerLife > 0 ? StatSourceValues(player) : null);
        return EffectiveBlindPenalty(PlayerBlindValue(player, stats).Less, stats);
    }

    public static int PlayerBlindAccuracy(Player player, int rating, IReadOnlyDictionary<uint, int>? playerStats = null) =>
        TimedBlind.Apply(rating, PlayerBlindPenalty(player, playerStats));
    public static int PlayerAccuracy(Player player, IReadOnlyDictionary<uint, int>? playerStats = null)
    {
        var stats = playerStats ?? (player.PlayerLife > 0 ? StatSourceValues(player) : null);
        int blindLess = PlayerBlindPenalty(player, stats);
        if (blindLess == 0) return player.Pools.Accuracy;
        // BaseStats calls this while building the final dictionary; read raw sources when that dictionary is absent.
        uint moreKey = PlayerAccuracyModifiers.BootsMore;
        int more = stats is not null ? stats.GetValueOrDefault(moreKey)
            : StatSourceValues(player).GetValueOrDefault(moreKey);
        return PlayerAccuracyModifiers.Unselected(player.Pools, more, blindLess);
    }
    public static int PlayerEvasion(Player player, IReadOnlyDictionary<uint, int>? playerStats = null) =>
        TimedBlind.Apply(PlayerEvasionBase(player, ResourceEffectsTime(player)), PlayerBlindPenalty(player, playerStats));
    public static int PlayerEvasion(Player player, double now) => PlayerEvasion(player, now, null);
    static int PlayerEvasion(Player player, double now, IReadOnlyDictionary<uint, int>? playerStats) =>
        TimedBlind.Apply(PlayerEvasionBase(player, now), PlayerBlindPenalty(player, playerStats));
    // The steps that read the player's blind.
    internal static void MarkPlayerBlind(Player player)
    {
        MarkPlayerStats(player, PlayerStatStep.ClassAttributes);
        MarkPlayerStats(player, PlayerStatStep.Blind);
        MarkPlayerStats(player, PlayerStatStep.Recovery);
        SkillDynamic.MarkChanged(player, SkillDynamicKey.PlayerBlind);
    }
    static void WithBlind(Player player, StatMap stats)
    {
        var blind = PlayerBlindValue(player, stats);
        if (blind.Less > 0 || player.ResourceEffectsState is ResourceEffectsState state && state.PlayerBlind.Sent.Less > 0)
        {
            stats[973] = blind.Less > 0 ? 1 : 0;
            stats[15023] = stats[15024] = stats.GetValueOrDefault(Stat.UnaffectedByBlind) != 0 ? 0 : -blind.Less;
        }
    }
    public static bool InflictPlayerBlind(Player player, double seconds, int effect = 0,
        IReadOnlyDictionary<uint, int>? playerStats = null)
    {
        var state = ResourceEffectsOf(player);
        if (!ResourceEffectsCurrent(player, state) || player.PlayerLife == 0 || player.LeavingArea || player.Paused) return false;
        playerStats ??= CharacterPlayerStats(player);
        if (BlindImmune(player, playerStats)
            || RandomRolls.Chance(playerStats.GetValueOrDefault(Stat.AvoidBlindPct), 100, player.IncomingHitRandom)
            || !state.PlayerBlind.Inflict(ResourceEffectsTime(player), seconds, effect, immune: false)) return false;
        MarkPlayerBlind(player);
        PresentNearby(player);
        return true;
    }
    static int BlindEffectLess(IReadOnlyDictionary<uint, int> stats) =>
        (int)Math.Clamp(20L * Math.Max(0L, 100L + (Stat.BlindEffectPlusPct is var key ? stats.GetValueOrDefault(key) : 0)), 0, 10000) / 100;
    static void RecordAreaBlind(Player player, SpawnedMonster monster, object source, bool inside, double now)
    {
        var state = ResourceEffectsOf(player);
        if (ResourceEffectsCurrent(player, state))
            state.TargetBlind(monster.ObjectId, monster).AreaChanged(source, inside, now);
        bool active = SyncBlindMaledictionLocked(player, monster.ObjectId, monster, now, out double ownedUntil);
        if (!inside && active && double.IsFinite(ownedUntil))
            MonsterDebuffsChanged(player, monster.ObjectId);
    }

    static bool HasAreaBlind(Player player, uint id) =>
        player.FlaskGrounds.Blinded(id) || player.BlindAura.Blinded(id) || PhysicalAegisBlinds(player, id);

    static (int Less, double Until) MonsterBlindValue(Player player, uint id, SpawnedMonster target, double at, int? smokeLess = null,
        bool? auraBlinded = null, bool retiring = false)
    {
        bool immune = target.Dead || target.Life == 0 || target.Mods.Effects[Stat.CannotBeBlinded] != 0;
        if (immune)
        {
            if (player.ResourceEffectsState is ResourceEffectsState owner
                && owner.Targets.TryGetValue(id, out var existing) && ReferenceEquals(existing.Target, target))
                existing.Blind.Read(at, true);
            return (0, 0);
        }
        var value = retiring ? default : MonsterBlindFrom(player, id, target, at, auraBlinded, smokeLess);
        if (target.RampageBlindUntil > at && value.Less < 20) value = (20, target.RampageBlindUntil);
        int sandstorm = SandstormBlindLess(target);
        if (sandstorm > value.Less) value = (sandstorm, 0);
        // Membership is replaced on join/leave. Read durations and aura membership live so a hit,
        // movement or death earlier in this same frame is visible without rebuilding a party array.
        if (player.Instance?.PlayersSnapshot is { Length: > 0 } peers)
        {
            foreach (var peer in peers)
            {
                if (ReferenceEquals(peer, player) || !InstancePresence.IsInGame(peer) || peer.Connection.WorldOutput.Closed
                    || !ReferenceEquals(peer.Frames, player.Frames)) continue;
                var other = MonsterBlindFrom(peer, id, target, at);
                if (other.Less > value.Less || (other.Less == value.Less && value.Until > 0
                    && (other.Until == 0 || other.Until > value.Until)))
                    value = other;
            }
        }
        return value;
    }

    static (int Less, double Until) MonsterBlindFrom(Player owner, uint id, SpawnedMonster target, double at,
        bool? auraBlinded = null, int? smokeLess = null)
    {
        if (owner.Closed || owner.LeavingArea || owner.RageRetired || owner.PlayerLife == 0) return (0, 0);
        var applied = owner.ResourceEffectsState is ResourceEffectsState state && ResourceEffectsCurrent(owner, state)
            && state.Targets.TryGetValue(id, out var entry) && ReferenceEquals(entry.Target, target)
            ? entry.Blind.Read(at) : (Less: 0, Until: 0d);
        if (!(auraBlinded ?? HasAreaBlind(owner, id))) return applied;
        int areaLess = smokeLess ?? AreaBlindPenalty(owner, at);
        return areaLess > applied.Less ? (areaLess, 0) : applied;
    }

    sealed class BlindStrength
    {
        public double At = double.NaN;
        public StatSourcesResult? Sources;
        public long InventoryChanges;
        public long FlaskUses;
        public int Less;
    }
    static readonly RuleTable<Player, BlindStrength> BlindStrengths = new();

    static int AreaBlindPenalty(Player owner, double at)
    {
        if (CurrentFrameStatSources(owner) is { } sources) return BlindEffectLess(sources);
        // Between stat steps (or off the frame driver), share one source read across a sweep.
        var cached = BlindStrengths.GetOrCreateValue(owner);
        long changes = ItemsOfUnread(owner).Changes, flaskUses = FlaskUsesOf(owner);
        if (cached.At != at || cached.InventoryChanges != changes || cached.FlaskUses != flaskUses
            || !ReferenceEquals(cached.Sources, owner.StatSourcesCache))
        {
            cached.Less = BlindEffectLess(StatSourceValues(owner));
            cached.Sources = owner.StatSourcesCache;
            cached.InventoryChanges = changes;
            cached.FlaskUses = flaskUses;
            cached.At = at;
        }
        return cached.Less;
    }

    public static int MonsterBlindRating(Player player, uint id, SpawnedMonster target, int rating, double at,
        IReadOnlyDictionary<uint, int>? playerStats = null)
    {
        // The synchronous caller reuses its captured sources. Never build a full player panel for each target.
        bool auraBlinded = HasAreaBlind(player, id);
        int smoke = !auraBlinded ? 0 : playerStats is null ? AreaBlindPenalty(player, at) : BlindEffectLess(playerStats);
        return TimedBlind.Apply(rating, MonsterBlindValue(player, id, target, at, smoke, auraBlinded).Less);
    }
    public static (int Chance, int Effect, double Seconds) BlindInputs(IReadOnlyDictionary<uint, int> player,
        IReadOnlyDictionary<uint, int>? own = null)
    {
        int Get(uint key) => (int)Math.Clamp((long)player.GetValueOrDefault(key)
            + (own?.GetValueOrDefault(key) ?? 0), int.MinValue, int.MaxValue);
        return (Math.Clamp(Get(Stat.GlobalChanceToBlindOnHitPct), 0, 100), Get(Stat.BlindEffectPlusPct),
            4 * Math.Max(0d, 1 + Get(Stat.BlindDurationPlusPct) / 100d));
    }

    static void BlindOnElementalSkillUseLocked(Player player, int effect, double now, IReadOnlyDictionary<uint, int> sources)
    {
        int chance = sources.GetValueOrDefault(Stat.ElementalSkillChanceToBlindNearbyEnemiesPct);
        if (chance <= 0) return;
        var skills = SkillsFor(player);
        if (!(skills.HasType(effect, "Fire") || skills.HasType(effect, "Cold") || skills.HasType(effect, "Lightning"))
            || !RandomRolls.Chance(chance, 100, AreaRng(player))) return;
        const int radius = 30;
        var at = player.Walk.Position(now);
        var input = (100, sources.GetValueOrDefault(Stat.BlindEffectPlusPct), BlindSeconds(sources.GetValueOrDefault));
        foreach (var (id, enemy) in player.Area.MonstersNear(at, radius))
            if (Dist(enemy.Walk.Position(now), at) <= radius)
                InflictMonsterBlind(player, id, enemy, now, input, random: null, ownerStats: sources);
    }
    public static bool InflictMonsterBlind(Player player, uint id, SpawnedMonster target, double at,
        (int Chance, int Effect, double Seconds) input, Random? random = null) =>
        InflictMonsterBlind(player, id, target, at, input, random, ownerStats: PlayerStatValues(player));

    static bool InflictMonsterBlind(Player player, uint id, SpawnedMonster target, double at,
        (int Chance, int Effect, double Seconds) input, Random? random, IReadOnlyDictionary<uint, int>? ownerStats)
        => InflictMonsterBlind(player, id, target, at, input.Chance, input.Effect, input.Seconds, random, ownerStats);

    public static bool InflictMonsterBlind(Player player, uint id, SpawnedMonster target, double at,
        BlindHitInput input, bool spell, bool critical, Random? random = null) =>
        InflictMonsterBlind(player, id, target, at, input, spell, critical, random, ownerStats: PlayerStatValues(player));

    static bool InflictMonsterBlind(Player player, uint id, SpawnedMonster target, double at,
        BlindHitInput input, bool spell, bool critical, Random? random, IReadOnlyDictionary<uint, int>? ownerStats)
        => InflictMonsterBlind(player, id, target, at, input.Chance(spell, critical,
                (input.GlobalVsBleedingChance > 0 || !spell && input.AttackVsBleedingChance > 0) && target.Bleeds.IgnitedAt(at)),
            input.Effect, input.Seconds, random, ownerStats);
    static bool InflictMonsterBlind(Player player, uint id, SpawnedMonster target, double at, int chance,
        int effect, double seconds, Random? random, IReadOnlyDictionary<uint, int>? ownerStats = null)
    {
        if (!target.Hostile || target.Dead || target.Life == 0
            || !player.Area.Monsters.TryGetValue(id, out var registered) || !ReferenceEquals(registered, target)) return false;
        if (chance <= 0 || !CurrentGameRules || player.LeavingArea || player.Paused
            || !RandomRolls.Chance(chance, 100, random ?? AreaRng(player))) return false;
        var state = ResourceEffectsOf(player);
        if (!(ResourceEffectsCurrent(player, state) && state.TargetBlind(id, target)
            .Inflict(at, seconds / target.RecipientDebuffRate, effect, target.Mods.Effects[Stat.CannotBeBlinded] != 0, ownerStats is not null))) return false;
        // The Dark Seer: "Enemies Blinded by you have Malediction", continuously while this player's Blind lasts.
        if (ownerStats is not null)
            SyncBlindMaledictionLocked(player, id, target, at,
                hasStat: ownerStats.GetValueOrDefault(Stat.EnemiesBlindedByYouHaveMalediction) != 0);
        target.PresentationChanged?.Invoke();
        if (ownerStats is not null && ownerStats.GetValueOrDefault(Stat.BlindReflectedToSelf) != 0)
            InflictPlayerBlind(player, seconds, effect, ownerStats);
        return true;
    }

    internal static void RetireBlind(Player player, uint actor)
    {
        var area = player.Area;
        if (area.Driven && !area.Owned)
        {
            area.Defer(_ => RetireBlind(player, actor));
            return;
        }
        area.Buffs.Clear(actor, 179, player.Id);
        int less = 0;
        if (actor != player.Id)
        {
            if (!area.Monsters.TryGetValue(actor, out var target)) return;
            less = MonsterBlindValue(player, actor, target, AreaTime(player), retiring: true).Less;
        }
        SetStats(player, actor, [(973u, less > 0 ? 1 : 0), (15023u, -less), (15024u, -less)]);
    }

    public static byte[]? BlindPresentation(Player player, IReadOnlyDictionary<uint, int>? snapshot = null)
    {
        if (!CurrentGameRules || player.Closed || player.LeavingArea || player.RageRetired) return null;
        var state = ResourceEffectsOf(player);
        if (!ResourceEffectsCurrent(player, state))
        {
            // Actual death has already retired the state synchronously. Publish primitive cleanup receipts
            // without binding a new live state or acknowledging an obsolete module continuation.
            if (player.PlayerLife != 0 || player.RetiredResourceBuffs.Count == 0) return null;
            foreach (var (actor, _) in player.RetiredResourceBuffs) RetireBlind(player, actor);
            player.RetiredResourceBuffs.Clear();
            return [];
        }
        double now = ResourceEffectsTime(player);
        state.CollectRetiredTargets(player);
        bool hasFlaskBlind = player.FlaskGrounds.HasBlindedMonsters;
        bool hasAuraBlind = player.BlindAura.Any || player.ProjectileRuntime is ProjectileSession { HasBladestormBlind: true };
        bool hasAegisBlind = player.PhysicalAegis.Blind.Any;
        bool hasRampageBlind = player.StandingRampageWorld is { Blinds.Count: > 0 };
        // Each Blind's end shows again (a nearby presentation, PresentIn).
        double next = state.PlayerBlind.NextEnd ?? double.PositiveInfinity;
        double incomingThrough = now;
        if (state.Targets.Count > 0)
            foreach (var recipient in AreaPlayers(player))
            {
                incomingThrough = Math.Min(incomingThrough, recipient.IncomingAilments.OldestUnsettledTime);
                incomingThrough = Math.Min(incomingThrough, recipient.ElementalAilments.OldestIgniteStart);
            }
        foreach (var (_, target) in state.Targets)
        {
            target.Blind.ForgetHistory(incomingThrough);
            next = Math.Min(next, target.Blind.NextEnd ?? double.PositiveInfinity);
        }
        if (hasRampageBlind)
            foreach (var (until, _) in player.StandingRampageWorld!.Blinds.Values)
                if (until > now) next = Math.Min(next, until);
        if (next > now && double.IsFinite(next)) PresentIn(player, next - now + 1e-6);
        bool selfOrSmokeBlind = player.PlayerLife > 0 && (IsPlayerInHostileSmoke(player)
            || (snapshot ?? player.StatSourcesCache?.Sources) is { } cachedSources
                && (cachedSources.GetValueOrDefault(Stat.KeystoneBlindMonk) != 0
                    || cachedSources.GetValueOrDefault(Stat.YouAreBlind) != 0));
        bool work = state.PlayerBlind.Read(now).Less > 0 || state.PlayerBlind.Sent.Less > 0
            || state.PlayerBlind.SentOwn.Less > 0 || selfOrSmokeBlind || state.Targets.Count > 0
            || player.RetiredResourceBuffs.Count > 0 || hasFlaskBlind || hasAuraBlind || hasAegisBlind || hasRampageBlind;
        if (!work) return null;
        var playerStats = snapshot ?? PlayerStatValues(player); // One fresh snapshot for the whole publication pass, at the gate.
        int smoke = BlindEffectLess(playerStats);
        var bytes = new List<byte>();
        foreach (var (actor, _) in player.RetiredResourceBuffs)
        {
            RetireBlind(player, actor);
            if (actor == player.Id) state.PlayerBlind.Sent = (-1, 0);
            else if (player.Area.Monsters.TryGetValue(actor, out var target)) state.TargetBlind(actor, target).Sent = (-1, 0);
        }
        player.RetiredResourceBuffs.Clear();
        void Present(uint actor, TimedBlind blind, (int Less, double Until) value, bool immune, bool isPlayer)
        {
            var own = isPlayer ? value : blind.Read(now, immune);
            bool ownChanged = own != blind.SentOwn, mergedChanged = value != blind.Sent;
            if (!ownChanged && !mergedChanged) return;
            // A weaker source renewed under stronger smoke still owns a new native duration.
            if (ownChanged)
            {
                blind.Buff = (ushort)(own.Less > 0 ? 1 : 0);
                if (own.Less > 0)
                    player.Area.Buffs.Set(actor, new(179, player.Id,
                        U68: double.IsFinite(own.Until) ? Buff.Seconds(own.Until - now) : null));
                else player.Area.Buffs.Clear(actor, 179, player.Id);
                blind.SentOwn = own;
            }
            if (mergedChanged)
            {
                int penalty = isPlayer ? EffectiveBlindPenalty(value.Less, playerStats) : value.Less;
                SetStats(player, actor, [(973u, value.Less > 0 ? 1 : 0), (15023u, -penalty), (15024u, -penalty)]);
            }
            if (isPlayer) bytes.AddRange(PlayerStatsOffFrames(player));
            blind.Sent = value;
        }
        Present(player.Id, state.PlayerBlind, PlayerBlindValue(player, playerStats), player.PlayerLife == 0 || BlindImmune(player, playerStats), true);
        if (!hasFlaskBlind && !hasAuraBlind && !hasAegisBlind && !hasRampageBlind)
        {
            foreach (var (id, entry) in state.Targets)
            {
                if (!player.Area.Monsters.TryGetValue(id, out var target) || !ReferenceEquals(entry.Target, target)) continue;
                var value = MonsterBlindValue(player, id, target, now, smoke, auraBlinded: false);
                Present(id, entry.Blind, value,
                    target.Dead || target.Life == 0 || target.Mods.Effects[Stat.CannotBeBlinded] != 0, false);
            }
        }
        else
        {
            foreach (var (id, target) in player.Area.Monsters)
            {
                if (!state.Targets.ContainsKey(id) && target.RampageBlindUntil <= now
                    && SandstormBlindLess(target) == 0 && !HasAreaBlind(player, id)) continue;
                var value = MonsterBlindValue(player, id, target, now, smoke);
                Present(id, state.TargetBlind(id, target), value,
                    target.Dead || target.Life == 0 || target.Mods.Effects[Stat.CannotBeBlinded] != 0, false);
            }
        }
        return bytes.Count == 0 ? null : [.. bytes];
    }
    public static Task SendBlind(Player player) =>
        Send(player, [], null, atGate: () => BlindPresentation(player));

    public const uint VsBlindedCriticalStat = Stat.CriticalStrikeChancePlusPctVsBlindedEnemies;
    public const uint FromBlindedDamageTakenStat = Stat.DamageTakenPlusPctFromBlindedEnemies;

    public static bool Blinded(Player player, uint monster) => Blinded(player, monster, ResourceEffectsTime(player));

    static IEnumerable<TimedBlind> TimedBlindsFromArea(Player viewer, SpawnedMonster source)
    {
        foreach (var owner in AreaPlayers(viewer))
            if (ReferenceEquals(owner.Area, viewer.Area) && owner.ResourceEffectsState is ResourceEffectsState state
                && ResourceEffectsCurrent(owner, state) && state.Targets.TryGetValue(source.ObjectId, out var entry)
                && ReferenceEquals(entry.Target, source)) yield return entry.Blind;
    }

    static bool BlindedAtDamageTime(Player viewer, SpawnedMonster source, double at) =>
        source.Mods.Effects[Stat.CannotBeBlinded] == 0
        && (BlindSourceDeathTime(source) is not double death || at < death)
        && (source.RampageBlindFrom <= at && at < source.RampageBlindUntil
            || TimedBlindsFromArea(viewer, source).Any(blind => blind.ActiveAt(at)));

    static double? BlindSourceDeathTime(SpawnedMonster source) =>
        source.Dead || source.Life == 0 ? source.LastLifeEndedAt : null;

    static IEnumerable<double> BlindDamageBoundaries(Player viewer, uint sourceId, double from, double until)
    {
        if (!viewer.Area.Monsters.TryGetValue(sourceId, out var source)) yield break;
        if (BlindSourceDeathTime(source) is double death && from < death && death < until) yield return death;
        if (from < source.RampageBlindFrom && source.RampageBlindFrom < until) yield return source.RampageBlindFrom;
        if (from < source.RampageBlindUntil && source.RampageBlindUntil < until) yield return source.RampageBlindUntil;
        foreach (var blind in TimedBlindsFromArea(viewer, source))
            foreach (double boundary in blind.Boundaries(from, until)) yield return boundary;
    }

    sealed class BlindMaledictionState
    {
        public readonly Lock Gate = new();
        public volatile Player[] Owners = [];
    }

    static readonly RuleTable<SpawnedMonster, BlindMaledictionState> DarkSeerMaledictions = new();
    static volatile bool AnyDarkSeerMalediction;

    static bool PlayerOwnsBlindOnMonster(Player owner, uint id, SpawnedMonster target, double now, out double ownedUntil)
    {
        ownedUntil = double.PositiveInfinity;
        if (!double.IsFinite(now) || owner.PlayerLife == 0 || owner.Closed || owner.LeavingArea
            || target.Dead || target.Life == 0 || id == 0 || target.Mods.Effects[Stat.CannotBeBlinded] != 0
            || !owner.Area.Monsters.TryGetValue(id, out var registered) || !ReferenceEquals(registered, target))
            return false;
        if (HasAreaBlind(owner, id)) return true;
        bool found = false;
        double latest = double.NegativeInfinity;
        if (target.RampageBlindUntil > now && owner.StandingRampageWorld is { Enabled: true } world
            && world.Blinds.TryGetValue(id, out var rampage) && rampage.Until > now)
        {
            found = true;
            latest = Math.Max(latest, Math.Min(target.RampageBlindUntil, rampage.Until));
        }
        if (owner.ResourceEffectsState is ResourceEffectsState state && ResourceEffectsCurrent(owner, state)
            && state.Targets.TryGetValue(id, out var held) && ReferenceEquals(held.Target, target))
        {
            if (held.Blind.AreaAt(now)) return true;
            if (held.Blind.LatestOwnedEnd(now) is double end)
            {
                found = true;
                latest = Math.Max(latest, end);
            }
        }
        if (found) ownedUntil = latest;
        return found;
    }

    static bool HasBlindMalediction(SpawnedMonster monster, double now)
    {
        if (!AnyDarkSeerMalediction || !double.IsFinite(now) || monster.Dead || monster.Life == 0
            || monster.ObjectId == 0 || monster.Mods.Effects[Stat.CannotBeBlinded] != 0
            || !DarkSeerMaledictions.TryGetValue(monster, out var state))
            return false;
        var owners = state.Owners;
        for (int i = 0; i < owners.Length; i++)
        {
            var owner = owners[i];
            if (PlayerOwnsBlindOnMonster(owner, monster.ObjectId, monster, now, out _)
                && PlayerStat(owner, Stat.EnemiesBlindedByYouHaveMalediction) != 0)
                return true;
        }
        return false;
    }

    static void SyncBlindMaledictionLocked(Player player, uint id, SpawnedMonster target, double now, bool? hasStat = null) =>
        SyncBlindMaledictionLocked(player, id, target, now, out _, hasStat);

    static bool SyncBlindMaledictionLocked(Player player, uint id, SpawnedMonster target, double now,
        out double ownedUntil, bool? hasStat = null)
    {
        ownedUntil = double.PositiveInfinity;
        bool active = (hasStat ?? PlayerStat(player, Stat.EnemiesBlindedByYouHaveMalediction) != 0)
            && PlayerOwnsBlindOnMonster(player, id, target, now, out ownedUntil);
        if (!active && !AnyDarkSeerMalediction) return false;
        bool changed = active ? AddBlindMaledictionOwner(target, player) : RemoveBlindMaledictionOwner(target, player);
        if (changed) PresentMaledictionLocked(player, id, target, now);
        return active;
    }

    static bool AddBlindMaledictionOwner(SpawnedMonster target, Player owner)
    {
        var state = DarkSeerMaledictions.GetOrCreateValue(target);
        lock (state.Gate)
        {
            var current = state.Owners;
            for (int i = 0; i < current.Length; i++)
                if (ReferenceEquals(current[i], owner)) return false;
            var next = new Player[current.Length + 1];
            Array.Copy(current, next, current.Length);
            next[current.Length] = owner;
            state.Owners = next;
            AnyDarkSeerMalediction = true;
            return true;
        }
    }

    static bool RemoveBlindMaledictionOwner(SpawnedMonster target, Player owner)
    {
        if (!AnyDarkSeerMalediction || !DarkSeerMaledictions.TryGetValue(target, out var state)) return false;
        lock (state.Gate)
        {
            var current = state.Owners;
            int idx = Array.IndexOf(current, owner);
            if (idx < 0) return false;
            if (current.Length == 1) state.Owners = [];
            else
            {
                var next = new Player[current.Length - 1];
                if (idx > 0) Array.Copy(current, 0, next, 0, idx);
                if (idx + 1 < current.Length) Array.Copy(current, idx + 1, next, idx, current.Length - idx - 1);
                state.Owners = next;
            }
            return true;
        }
    }

    static void ClearBlindMaledictionOnDeath(SpawnedMonster target)
    {
        if (!AnyDarkSeerMalediction || !DarkSeerMaledictions.TryGetValue(target, out var state)) return;
        lock (state.Gate) state.Owners = [];
        DarkSeerMaledictions.Remove(target);
    }

    static int BlindedEnemyModifier(Player viewer, SpawnedMonster target, double now, uint stat, bool reduction)
    {
        if (!double.IsFinite(now) || target.Dead || target.Life == 0 || target.ObjectId == 0
            || target.Mods.Effects[Stat.CannotBeBlinded] != 0)
            return 0;
        int strongest = Stronger(0, Modifier(viewer));
        if (viewer.Frames.MemberCount > 1)
            foreach (var owner in viewer.Frames.Players())
                if (!ReferenceEquals(owner, viewer) && ReferenceEquals(owner.Area, viewer.Area))
                    strongest = Stronger(strongest, Modifier(owner));
        return strongest;

        int Stronger(int a, int b) => reduction ? Math.Min(a, b) : Math.Max(a, b);

        int Modifier(Player owner) =>
            PlayerOwnsBlindOnMonster(owner, target.ObjectId, target, now, out _) ? PlayerStat(owner, stat) : 0;
    }

    public static bool Blinded(Player player, uint monster, double at) =>
        player.Area.Monsters.TryGetValue(monster, out var target)
        && MonsterBlindValue(player, monster, target, at).Less > 0;

    static AttackAccuracyProfile AccuracyAgainst(Player player, uint target, double now, AttackAccuracyProfile profile) =>
        !profile.CannotBeEvaded && profile.CannotBeEvadedVsBlinded && Blinded(player, target, now)
            ? profile with { CannotBeEvaded = true } : profile;

    static Penetration.PerType PenetrationAgainst(Player player, uint target, double now, Penetration.PerType pen) =>
        pen.FireVsBlinded != 0 && Blinded(player, target, now)
            ? pen with { Fire = ActorScale.Saturate((long)pen.Fire + pen.FireVsBlinded) } : pen;

    public static int UnderBlind(Player player, uint monster, int value) =>
        player.Area.Monsters.TryGetValue(monster, out var target) ? MonsterBlindRating(player, monster, target, value, ResourceEffectsTime(player)) : value;

    static int StatOf(IReadOnlyDictionary<uint, int> stats, uint name) =>
        stats.GetValueOrDefault(name);

    // critical_strike_chance_+%_vs_blinded_enemies (PoB "against Blinded Enemies": ActorCondition enemy Blinded) is an
    // increase: a hit's chance against a Blinded target is recomputed from its base with it in the increased sum, never
    // the final chance scaled. Each site computes that second chance once (null without the stat) and picks it here.
    public static int CriticalChanceOn(Player player, uint target, int chance, int? vsBlinded, GroundCritical? vsGround = null,
        bool applyTargetStateFactors = true) =>
        CriticalChanceOn(player, player.Area.Monsters.GetValueOrDefault(target), target, chance, vsBlinded, vsGround,
            applyTargetStateFactors, ProjectileWorldTime(player));

    internal static int CriticalChanceOn(Player player, SpawnedMonster? monster, uint target, int chance, int? vsBlinded,
        GroundCritical? vsGround, bool applyTargetStateFactors, double now)
    {
        var state = vsGround;
        if (vsGround?.Poisoned is { } poisoned && monster is not null && monster.Poisons.Stacks(now) > 0)
        {
            chance = poisoned.Chance ?? chance;
            vsBlinded = poisoned.Blinded ?? vsBlinded;
            vsGround = poisoned.Ground;
        }
        if (applyTargetStateFactors && vsGround?.Chilled is { } chilled && monster is not null
            && AilmentOn(monster, AilmentType.Chill, now))
        {
            chance = chilled.Base ?? chance;
            vsBlinded = chilled.Blinded ?? vsBlinded;
            vsGround = chilled.Ground;
        }
        bool blinded = false;
        if (vsBlinded is not null || state is { } candidate
            && (candidate.BlindedProfane is not null || candidate.BlindedConsecrated is not null || candidate.BlindedBoth is not null))
            blinded = Blinded(player, target);
        int baseChance = GroundCriticalOn(player, target, vsGround, blinded) ?? (blinded ? vsBlinded : null) ?? chance;
        if (monster is not null && AnyEnemyMineAuraRecipient && baseChance < 10_000
            && IcicleMineCriticalChance(monster, now) is int mineCrit and > 0)
        {
            if (state is { Per100Increase: > 0 } critScale)
                baseChance = (int)Math.Clamp(baseChance + ((long)critScale.Per100Increase * mineCrit + 50) / 100, 0, 10_000);
            else if (state is null && baseChance > 0)
                baseChance = (int)Math.Clamp(Math.Round(baseChance * (1 + mineCrit / 100d)), 0, 10_000);
        }
        int additional = monster is null ? 0 : HitCurseStat(monster, Stat.EnemyAdditionalCriticalStrikeChanceAgainstSelf, now)
            + BrittleCriticalChance(monster, now);
        long result = (long)baseChance + additional;
        if (applyTargetStateFactors && monster is not null && state is { } lifeState
            && (lifeState.MoreVsLowLife != 0 || lifeState.MoreVsOtherLife != 0))
        {
            long more = EnemyOnLowLife(monster) ? lifeState.MoreVsLowLife : lifeState.MoreVsOtherLife;
            if (more != 0) result = (long)(result * Math.Max(0, 1 + more / 100d));
        }
        return (int)Math.Clamp(result, 0, 10000);
    }

    static int EnemyCriticalBaseBonus(Player player, uint target)
    {
        if (player.Area.Monsters.GetValueOrDefault(target) is not { } m) return 0;
        double now = ProjectileWorldTime(player);
        return HitCurseStat(m, Stat.EnemyAdditionalCriticalStrikeChanceAgainstSelf, now) + BrittleCriticalChance(m, now);
    }

    // The default attack's (and an ordinary bow's) chance against a Blinded target: the main hand's base with the pooled
    // attack increases and the vs-Blinded one, as Pools.AttackCriticalStrikeChance is built. A release keeps the
    // unprohibited chance, as the bow's ordinary one; the roll checks the prohibitions.
    // hand: the swinging hand of a dual-wielded use (AttackHands), whose weapon base replaces the main hand's.
    public static int? AttackCriticalChanceVsBlinded(Player player, IReadOnlyDictionary<uint, int> playerStats, bool release = false,
        AttackHand hand = AttackHand.Main) =>
        AttackCriticalChanceVsBlinded(player, playerStats, release, hand, extraBaseCrit: 0);

    internal static int? AttackCriticalChanceVsBlinded(Player player, IReadOnlyDictionary<uint, int> playerStats, bool release,
        AttackHand hand, int extraBaseCrit, long extraIncreasedCrit = 0) =>
        StatOf(playerStats, VsBlindedCriticalStat) is not (not 0 and var extra)
            ? null : AttackCriticalChanceWith(player, playerStats, extra + extraIncreasedCrit, release, hand, extraBaseCrit);

    /// <summary>A hit's chances against a target on ground effects, worked out once from the chance's base: on
    /// profane ground (+100% increased, PoB's SelfCritChance INC for enemies on Profane Ground), on consecrated ground with
    /// Bottled Faith's increase (null without it), and on both (the increases add). Picked per target at the hit.</summary>
    public readonly record struct GroundCritical(int? Profane, int? Consecrated, int? Both,
        int? BlindedProfane, int? BlindedConsecrated, int? BlindedBoth)
    {
        internal ChilledCritical? Chilled { get; init; }
        internal long MoreVsLowLife { get; init; }
        internal long MoreVsOtherLife { get; init; }
        internal int Per100Increase { get; init; }
        public PoisonedCritical? Poisoned { get; init; }
        public GroundCritical(int? profane, int? consecrated, int? both) : this(profane, consecrated, both, null, null, null) { }
        public void Deconstruct(out int? profane, out int? consecrated, out int? both) =>
            (profane, consecrated, both) = (Profane, Consecrated, Both);
    }

    internal sealed record ChilledCritical(int? Base, int? Blinded, GroundCritical Ground);

    public sealed record PoisonedCritical(int? Chance, int? Blinded, GroundCritical Ground);

    static GroundCritical GroundCriticalWith(Player player, Func<long, int?> with, int blinded, int poisoned,
        IReadOnlyDictionary<uint, int>? stats = null)
    {
        int consecrated = UtilityFlaskStat(player, FlaskGrounds.VsConsecratedCriticalStat);
        GroundCritical Chances(long increase)
        {
            long profane = FlaskGrounds.ProfaneCritIncrease;
            return new(with(increase + profane), consecrated > 0 ? with(increase + consecrated) : null,
                consecrated > 0 ? with(increase + profane + consecrated) : null,
                blinded != 0 ? with(increase + profane + blinded) : null,
                blinded != 0 && consecrated > 0 ? with(increase + consecrated + blinded) : null,
                blinded != 0 && consecrated > 0 ? with(increase + profane + consecrated + blinded) : null);
        }
        stats ??= CharacterPlayerStats(player);
        int chilled = StatOf(stats, Stat.GlobalCriticalStrikeChancePlusPctVsChilledEnemies);
        GroundCritical WithChill(long increase) => Chances(increase) with
        {
            Chilled = chilled == 0 ? null : new(with(increase + chilled),
                blinded == 0 ? null : with(increase + chilled + blinded), Chances(increase + chilled)),
        };
        var root = WithChill(0);
        int per100 = 0;
        if (with(0) is >= 0 and < 10_000 and int c0)
        {
            int? c100 = FlaskGrounds.ProfaneCritIncrease == 100 ? root.Profane : with(100);
            if (c100 is int hi && hi < 10_000) per100 = Math.Max(0, hi - c0);
            else if (c0 > 0 && with(-100) is int lo && lo > 0) per100 = Math.Max(0, c0 - lo);
            else if (with(10) is int step && step < 10_000) per100 = Math.Max(0, (step - c0) * 10);
            else if (c100 is > 0) per100 = Math.Max(0, 10_000 - c0);
        }
        return root with
        {
            Per100Increase = per100,
            Poisoned = poisoned == 0 ? null : new(with(poisoned),
                blinded == 0 ? null : with((long)poisoned + blinded), WithChill(poisoned)),
            MoreVsLowLife = StatOf(stats, Stat.AssassinatePassiveCriticalStrikeChanceVsEnemiesOnLowLifePlusPctFinal),
            MoreVsOtherLife = StatOf(stats, Stat.AssassinCriticalStrikeChancePlusPctFinalVsEnemiesNotOnLowLife),
        };
    }

    static int? GroundCriticalOn(Player player, uint target, GroundCritical? vsGround, bool blinded)
    {
        if (vsGround is not { } g) return null;
        bool profane = player.FlaskGrounds.HasProfane && player.FlaskGrounds.Profane(target);
        bool consecrated = g.Consecrated is not null && EnemyOnConsecratedGround(player, target);
        if (blinded)
            return profane && consecrated ? g.BlindedBoth ?? g.Both
                : profane ? g.BlindedProfane ?? g.Profane : consecrated ? g.BlindedConsecrated ?? g.Consecrated : null;
        return profane && consecrated ? g.Both : profane ? g.Profane : consecrated ? g.Consecrated : null;
    }

    // The default attack's (and an ordinary bow's) chances against a target on the player's grounds (GroundCritical).
    public static GroundCritical AttackCriticalChanceVsGround(Player player, IReadOnlyDictionary<uint, int> playerStats, bool release = false,
        AttackHand hand = AttackHand.Main) =>
        AttackCriticalChanceVsGround(player, playerStats, release, hand, extraBaseCrit: 0);

    internal static GroundCritical AttackCriticalChanceVsGround(Player player, IReadOnlyDictionary<uint, int> playerStats, bool release,
        AttackHand hand, int extraBaseCrit, long extraIncreasedCrit = 0)
    {
        long increased = HandAttackCriticalIncrease(player, hand, playerStats) + extraIncreasedCrit;
        return GroundCriticalWith(player,
            extra => AttackCriticalChanceWith(player, playerStats, extra, release, hand, extraBaseCrit, increased),
            StatOf(playerStats, VsBlindedCriticalStat), StatOf(playerStats, Stat.CriticalStrikeChancePlusPctVsPoisonedEnemies), playerStats);
    }

    static int? AttackCriticalChanceWith(Player player, IReadOnlyDictionary<uint, int> playerStats, long extra, bool release,
        AttackHand hand, int extraBaseCrit = 0, long? handIncreased = null)
    {
        var weapon = WeaponProfileFor(player, activeSet: true);
        int Get(uint name) => release && IsCriticalProhibition(name) ? 0 : StatOf(playerStats, name);
        if ((hand != AttackHand.Off || EquippedOffhandWeaponFor(player) is null) && Get(Stat.DisplayCriticalLinkOverridesMainHandCriticalStrikeChance) != 0)
            return Get(Stat.OverrideMainHandCriticalStrikeChancePctFromCriticalLink);
        int weaponBase = hand == AttackHand.Main ? weapon.Critical : HandWeaponCritical(player, hand, playerStats);
        var selected = AttackWeaponProfile(weapon, HandWeapon(player, hand));
        if (selected != weapon)
            extra += AttackBaseCriticalStrike.IncreasedSum(selected, key => Get(key))
                - AttackBaseCriticalStrike.IncreasedSum(weapon, key => Get(key));
        extra += JewelRound5AttackCriticalChanceBonusPct(playerStats, hand);
        var off = hand == AttackHand.Off ? EquippedOffhandWeaponFor(player) : null;
        bool melee = off is not null ? off.Melee : weapon.Unarmed || weapon.Melee;
        int meleeMore = SecondSightCriticalMore(player, playerStats, melee);
        long increased = (handIncreased ?? HandAttackCriticalIncrease(player, hand, playerStats)) + extra;
        int unarmedOffBonus = off is not null && !WeaponAttributeDamage.Armed(off) ? weaponBase : 0;
        int basis = ActorScale.Saturate((long)AttackBaseCriticalStrike.OfMainHand(!weapon.Unarmed, weaponBase, Get)
            + unarmedOffBonus + extraBaseCrit);
        return AttackBaseCriticalStrike.ChanceOfBase(basis, increased, Get, skill: null, meleeMore: meleeMore);
    }

    // A supported gem's chance against a Blinded target (its attack or spell base, the pooled and own increases).
    public static int? SupportedCriticalChanceVsBlinded(Player player, ushort skillId, bool release, int? weaponCritical = null) =>
        SupportedCriticalChanceVsBlinded(player, skillId, release, weaponCritical, 0, extraBaseCrit: 0);

    static int? SupportedCriticalChanceVsBlinded(Player player, ushort skillId, bool release,
        int? weaponCritical, long extraIncrease, int extraBaseCrit = 0, bool projectileContact = false) =>
        player.Pools.VsBlindedCriticalPct is not 0 and var extra
            ? SupportedCriticalChanceFor(player, skillId, release, extra + extraIncrease, weaponCritical, extraBaseCrit, projectileContact) : null;

    // A passive-granted spell's chances against a target on the player's grounds, from its own chance function.
    public static GroundCritical SpellCriticalChanceVsGround(Player player, Func<long, int> with) =>
        SpellCriticalChanceVsGround(player, with, 0);

    public static GroundCritical SpellCriticalChanceVsGround(Player player, Func<long, int> with, int blinded) =>
        GroundCriticalWith(player, extra => with(extra), blinded, player.Pools.VsPoisonedCriticalPct);

    // A supported gem's chances against a target on the player's grounds (GroundCritical).
    public static GroundCritical SupportedCriticalChanceVsGround(Player player, ushort skillId, bool release, int? weaponCritical = null) =>
        SupportedCriticalChanceVsGround(player, skillId, release, weaponCritical, 0, extraBaseCrit: 0);

    static GroundCritical SupportedCriticalChanceVsGround(Player player, ushort skillId, bool release,
        int? weaponCritical, long extraIncrease, int extraBaseCrit = 0, IReadOnlyDictionary<uint, int>? stats = null,
        bool projectileContact = false)
    {
        var gem = SupportedSkill(player, skillId);
        var caster = stats ?? CharacterPlayerStats(player);
        return GroundCriticalWith(player, extra => SupportedCriticalChanceFor(player, gem, release,
            extra + extraIncrease, weaponCritical, extraBaseCrit, caster, projectileContact: projectileContact),
            player.Pools.VsBlindedCriticalPct, player.Pools.VsPoisonedCriticalPct, caster);
    }

    // damage_taken_+%_from_blinded_enemies (PoB DamageTaken INC, "from Blinded Enemies") for a Blinded monster's hits, where
    // it joins the other increased damage taken (shock), and the ticks of the ignite its hit inflicted (Advance's takenFrom).
    public static int DamageTakenFromBlindedPct(Player player, uint monster, IReadOnlyDictionary<uint, int> playerStats) =>
        Blinded(player, monster) ? StatOf(playerStats, FromBlindedDamageTakenStat) : 0;
}
