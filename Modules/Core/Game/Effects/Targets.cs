using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    // Target resolution for fx_targets:
    //   self, enemy, enemies_near, enemies_area, players_area, allies_near, minions, ground.

    /// <summary>One living minion of a player across both <see cref="UtilityFighters"/> (golems, summons, reservations)
    /// and <see cref="PlayerMinions.All"/> (relics, spirit chieftains, other player-owned minions).</summary>
    public readonly record struct RuleMinionTarget(uint Id, SpawnedMonster Monster, string Kind, string Skill, GolemState.Golem? Fighter);

    /// <summary>One living enemy monster with its area object id.</summary>
    public readonly record struct RuleEnemyTarget(uint Id, SpawnedMonster Monster);

    /// <summary>An item resolved for a rule's <c>item_self</c> or <c>item_target</c> target.</summary>
    public readonly record struct RuleItemTarget(Item Item, uint ItemId);

    /// <summary>Resolves an item target (<c>item_self</c> from the rule's carrier, or <c>item_target</c> from the
    /// event's <see cref="CombatEvent.TargetItem"/>), returning the latest modified copy if already changed.</summary>
    public static RuleItemTarget? ResolveItem(EffectRules.Source? source, CombatEvent? e, string to) => to switch
    {
        "item_self" when source?.Thing is Item own => new(ModifiedItemOf(own), source.ItemId),
        "item_target" when e?.TargetItem is { } target => new(ModifiedItemOf(target), e.TargetItemId),
        _ => null,
    };

    // Flags encoded in the "flags" name parameter for target options (e.g. "players_only", "exclude_self").
    internal static bool TargetFlag(string? flags, string name)
    {
        if (string.IsNullOrEmpty(flags)) return false;
        foreach (var part in flags.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (part.Equals(name, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    internal static string[] ParseTargetKinds(string? kinds) =>
        string.IsNullOrWhiteSpace(kinds) ? []
        : [.. kinds.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    internal static bool MatchesMinionKinds(RuleMinionTarget minion, string[] kinds)
    {
        if (kinds.Length == 0) return true;
        foreach (string wanted in kinds)
            if (minion.Kind.Equals(wanted, StringComparison.OrdinalIgnoreCase)
                || minion.Skill.Equals(wanted, StringComparison.OrdinalIgnoreCase)
                || (minion.Fighter is { } f && f.Definition.Variety.Equals(wanted, StringComparison.OrdinalIgnoreCase)))
                return true;
        return false;
    }

    /// <summary>Every active player in <paramref name="player"/>'s area (including <paramref name="player"/> itself,
    /// deduplicated across frames and instance).</summary>
    internal static List<Player> RuleAreaPlayers(Player player)
    {
        var list = new List<Player>();
        void Add(Player p)
        {
            if (p.Closed || p.LeavingArea || p.PlayerLife == 0) return;
            foreach (var existing in list)
                if (ReferenceEquals(existing, p)) return;
            list.Add(p);
        }
        Add(player);
        foreach (var other in player.Frames.Players()) Add(other);
        if (player.Instance is { } instance)
            foreach (var other in instance.PlayersExcept(player.Id))
                if (ReferenceEquals(other.Instance, instance)) Add(other);
        return list;
    }

    /// <summary>All living minions belonging to <paramref name="player"/>, deduplicated by object id.</summary>
    internal static List<RuleMinionTarget> LivingMinions(Player player)
    {
        var result = new List<RuleMinionTarget>();
        HashSet<uint>? seen = null;
        void Add(uint id, SpawnedMonster monster, string kind, string skill, GolemState.Golem? fighter)
        {
            if (monster.Dead || monster.Life == 0) return;
            if (seen is not null && !seen.Add(id)) return;
            if (seen is null) { seen = [id]; }
            result.Add(new(id, monster, kind, skill, fighter));
        }
        foreach (var fighter in UtilityFighters(player))
            Add(fighter.Id, fighter.Monster, fighter.Definition.Kind, fighter.Definition.Id, fighter);
        foreach (var minion in player.Minions.All)
            Add(minion.Id, minion.Monster, minion.Kind, minion.Skill, null);
        return result;
    }

    /// <summary>Resolves the monster id for a known <see cref="SpawnedMonster"/> in <paramref name="player"/>'s area.</summary>
    internal static uint MonsterIdOf(Player player, SpawnedMonster monster, uint hint = 0)
    {
        var monsters = player.Area.Monsters;
        if (hint != 0 && ReferenceEquals(monsters.GetValueOrDefault(hint), monster)) return hint;
        if (monster.ObjectId != 0 && ReferenceEquals(monsters.GetValueOrDefault(monster.ObjectId), monster)) return monster.ObjectId;
        foreach (var (id, known) in player.Area.Monsters)
            if (ReferenceEquals(known, monster)) return id;
        return 0;
    }

    /// <summary>Resolves enemy targets for <c>enemy</c>, <c>enemies_near</c> (with <paramref name="of"/>: <c>self</c>
    /// or <c>enemy</c>, <paramref name="radius"/>, <paramref name="count"/>), or <c>enemies_area</c>.</summary>
    public static List<RuleEnemyTarget> ResolveEnemiesLocked(Player player, CombatEvent e, string to, string of,
        double radius, double count, double now)
    {
        var result = new List<RuleEnemyTarget>();
        if ((e is AreaEnterEvent or IntervalEvent) && InGracePeriod(player))
            return result;
        if (to == "enemy")
        {
            if (e.Monster is { Dead: false, Life: > 0, Hostile: true, NonTargetable: false } m
                && !m.Invulnerable && !BanditChoices.IsProtectedLeader(player, m))
            {
                uint id = MonsterIdOf(player, m, (e as HitLanded)?.MonsterId ?? (e as ChargeEvent)?.MonsterId ?? 0);
                if (id != 0) result.Add(new(id, m));
            }
            return result;
        }
        if (to == "enemies_area")
        {
            foreach (var (id, m) in player.Area.Monsters)
                if (!m.Dead && m.Life > 0 && m.Hostile && !m.Invulnerable && !m.NonTargetable
                    && !m.EntranceGrace && !BanditChoices.IsProtectedLeader(player, m))
                    result.Add(new(id, m));
            return result;
        }
        if (to != "enemies_near") return result;

        var origin = of == "enemy" && e.Monster is { } anchor ? anchor.Walk.Position(now) : player.Walk.Position(now);
        int limit = count > 0 ? (int)Math.Floor(count) : 0;
        if (limit > 0)
        {
            var ranked = new List<(double Dist, uint Id, SpawnedMonster Monster)>();
            foreach (var (id, m) in player.Area.Monsters)
            {
                if (m.Dead || m.Life == 0 || !m.Hostile || m.Invulnerable || m.NonTargetable
                    || m.EntranceGrace || BanditChoices.IsProtectedLeader(player, m)) continue;
                double d = Dist(origin, m.Walk.Position(now));
                if (radius <= 0 || d <= radius) ranked.Add((d, id, m));
            }
            ranked.Sort((a, b) => a.Dist.CompareTo(b.Dist));
            int take = Math.Min(limit, ranked.Count);
            for (int i = 0; i < take; i++) result.Add(new(ranked[i].Id, ranked[i].Monster));
            return result;
        }
        foreach (var (id, m) in player.Area.Monsters)
        {
            if (m.Dead || m.Life == 0 || !m.Hostile || m.Invulnerable || m.NonTargetable
                || m.EntranceGrace || BanditChoices.IsProtectedLeader(player, m)) continue;
            if (radius <= 0 || Dist(origin, m.Walk.Position(now)) <= radius)
                result.Add(new(id, m));
        }
        return result;
    }

    /// <summary>Resolves player targets for <c>self</c>, <c>players_area</c>, or <c>allies_near</c>.</summary>
    public static List<Player> ResolvePlayersLocked(Player player, string to, double radius, bool excludeSelf, double now)
    {
        var result = new List<Player>();
        if (to == "self")
        {
            if (!player.Closed && !player.LeavingArea && player.PlayerLife > 0) result.Add(player);
            return result;
        }
        if (to == "players_area") return RuleAreaPlayers(player);
        if (to != "allies_near") return result;

        var origin = player.Walk.Position(now);
        foreach (var other in RuleAreaPlayers(player))
        {
            bool isSelf = ReferenceEquals(other, player);
            if (isSelf && excludeSelf) continue;
            if (isSelf || radius <= 0 || Dist(origin, other.Walk.Position(now)) <= radius)
                result.Add(other);
        }
        return result;
    }

    /// <summary>Resolves minion targets for <c>minions</c> (with optional <paramref name="kinds"/> and
    /// <paramref name="radius"/>) or <c>allies_near</c> (when <paramref name="playersOnly"/> is false, within
    /// <paramref name="radius"/>).</summary>
    public static List<(Player Owner, RuleMinionTarget Minion)> ResolveMinionsLocked(Player player, string to,
        string[] kinds, double radius, bool playersOnly, double now)
    {
        var result = new List<(Player, RuleMinionTarget)>();
        var origin = player.Walk.Position(now);
        if (to == "minions")
        {
            foreach (var minion in LivingMinions(player))
                if (MatchesMinionKinds(minion, kinds)
                    && (radius <= 0 || Dist(origin, minion.Monster.Walk.Position(now)) <= radius))
                    result.Add((player, minion));
            return result;
        }
        if (to != "allies_near" || playersOnly) return result;
        foreach (var ally in RuleAreaPlayers(player))
        {
            double allyTime = ReferenceEquals(ally, player) ? now : AreaTime(ally);
            foreach (var minion in LivingMinions(ally))
                if (radius <= 0 || Dist(origin, minion.Monster.Walk.Position(allyTime)) <= radius)
                    result.Add((ally, minion));
            if (ally.Companion is { } comp && !comp.Monster.Dead && comp.Monster.Life > 0
                && ReferenceEquals(ally.Area.Monsters.GetValueOrDefault(comp.EntityId), comp.Monster)
                && (radius <= 0 || Dist(origin, comp.Monster.Walk.Position(allyTime)) <= radius))
                result.Add((ally, new(comp.EntityId, comp.Monster, "Mercenary", "Mercenary", null)));
        }
        return result;
    }

    /// <summary>Resolves walkable ground point(s) for <c>ground</c> (<paramref name="at"/>: <c>self</c>, <c>enemy</c>,
    /// or <c>random</c>; <paramref name="of"/>: <c>self</c> or <c>enemy</c> for random scatter; <paramref name="count"/>
    /// points within <paramref name="radius"/> cells).</summary>
    public static (int X, int Y)[] GroundPointsLocked(Player player, CombatEvent e, string at, string of,
        double count, double radius, double now)
    {
        int n = Math.Max(1, (int)Math.Round(count <= 0 ? 1 : count));
        var selfPos = player.Walk.Position(now);
        var enemyPos = e.Monster is { } monster ? monster.Walk.Position(now)
            : e is ChargeEvent.SkillUse { At: { } spot } ? spot
            : selfPos;
        var centre = at switch
        {
            "enemy" => enemyPos,
            "random" when of == "enemy" => enemyPos,
            _ => selfPos,
        };
        bool centreOpen = Walkable(centre.X, centre.Y);
        if (at is "self" or "enemy" && n == 1) return centreOpen ? [centre] : [];

        double spread = radius > 0 ? radius : 20;
        var rng = AreaRng(player);
        bool Walkable(int x, int y)
        {
            if (player.Layout.Walkable is { } floor && !floor(x, y)) return false;
            return !player.Barrier.Contains((x, y));
        }
        (int X, int Y)? RandomPoint()
        {
            for (int tries = 0; tries < 16; tries++)
            {
                double angle = rng.NextDouble() * Math.Tau;
                double dist = Math.Sqrt(rng.NextDouble()) * spread;
                int x = centre.X + (int)Math.Round(Math.Cos(angle) * dist);
                int y = centre.Y + (int)Math.Round(Math.Sin(angle) * dist);
                if (Dist(centre, (x, y)) <= spread && Walkable(x, y)) return (x, y);
            }
            return centreOpen ? centre : null;
        }
        var points = new (int X, int Y)[n];
        int used = 0;
        bool anchored = at is "self" or "enemy";
        if (anchored && centreOpen) points[used++] = centre;
        for (int i = anchored ? 1 : 0; i < n; i++)
            if (RandomPoint() is { } point) points[used++] = point;
        return used == n ? points : points[..used];
    }

    /// <summary>Recovers or drains a minion's life (or energy shield) from a rule's <c>recover</c> action.</summary>
    public static void RecoverMinionByRuleLocked(Player owner, RuleMinionTarget minion, string pool, bool lose,
        double flat, double percent)
    {
        var body = minion.Monster;
        if (body.Dead || body.Life == 0) return;
        double Amount(uint maximum) => Math.Max(0, Math.Floor(flat + maximum * percent / 100));
        switch (pool)
        {
            case "life":
                long delta = (long)Amount(body.MaxLife);
                if (delta <= 0) return;
                if (lose)
                {
                    uint next = (uint)Math.Max(1, (long)body.Life - Math.Min(body.Life - 1, delta));
                    if (next == body.Life) return;
                    body.Life = next;
                }
                else
                {
                    if (body.Life >= body.MaxLife || LifeRecovery.NonLeechBlocked(key => body.Effects[key])) return;
                    uint ceiling = MonsterRecoveryCeiling(body, body.Life, body.MaxLife);
                    if (body.Life >= ceiling) return;
                    body.Life = (uint)Math.Min(ceiling, (long)body.Life + delta);
                    if (body.Life == body.MaxLife && minion.Fighter is { } g)
                        ClearMinionLifeLeechOnFullLocked(owner, g, AreaTime(owner));
                }
                owner.Minions.OutputQueue.Add(new([], null, minion.Id, body, PlayerMinions.OutputKind.Life));
                break;
            case "energy_shield" when minion.Fighter is { } fighter:
                double es = Amount(fighter.MaximumShield);
                if (es <= 0) return;
                double carry = 0;
                if (lose) fighter.ShieldPool.Lose(es, ref carry);
                else
                {
                    if (body.Effects[Stat.CannotRecoverEnergyShield] != 0 || body.Effects[Stat.NoEnergyShieldRecovery] != 0) return;
                    fighter.ShieldPool.Gain(es, MonsterRecoveryCeiling(body, fighter.Shield, fighter.MaximumShield));
                    if (fighter.ShieldPool.Full && MinionShieldLeeches.TryGetValue(fighter, out var leech))
                        TrimFullMinionShieldLeech(fighter, leech, AreaTime(owner));
                }
                PublishEnergyShieldLocked(owner, fighter);
                break;
        }
    }

    /// <summary>Gives or removes charges on a minion from a rule's <c>charge</c> action.</summary>
    public static void GrantMinionChargeByRuleLocked(Player owner, RuleMinionTarget minion, ChargeType type,
        string does, int count, double now)
    {
        if (minion.Monster.Dead || minion.Monster.Life == 0) return;
        if (minion.Fighter is { } fighter)
        {
            switch (does)
            {
                case "to_maximum":
                    GrantMinionChargeLocked(owner, fighter, type, 1, now, toMaximum: true);
                    break;
                case "lose_all":
                case "lose_one":
                    if (fighter.ChargesFollowOwner) break;
                    ExpireMinionChargesLocked(owner, fighter, now);
                    if (fighter.CombatCharges is { } charges && charges.Held(type) > 0)
                    {
                        int? maximum = PlayerStat(owner, Stat.MinionsHaveSameMaximumNumOfChargesAsOwner) != 0
                            ? ChargeMaxima.Of(type, key => PlayerStat(owner, key)) : null;
                        var limits = Charges.LimitsOf(type, key => fighter.Monster.Effects[key], charges.Held(type), maximum);
                        var (before, next) = charges.Lose(type, does == "lose_all" ? int.MaxValue : 1, limits);
                        if (next == before) break;
                        PublishMinionChargeLocked(owner, fighter, type, next,
                            next <= limits.Minimum ? double.PositiveInfinity : charges.ExpiresAt(type), now);
                        if (next == 0 && charges.Held(ChargeType.Endurance) == 0 && charges.Held(ChargeType.Frenzy) == 0
                            && charges.Held(ChargeType.Power) == 0
                            && charges.Presented[0].Buff == 0 && charges.Presented[1].Buff == 0 && charges.Presented[2].Buff == 0)
                            fighter.CombatCharges = null;
                        MinionChargeLossLocked(owner, fighter, type, before - next, now);
                    }
                    break;
                default:
                    if (count > 0) GrantMinionChargeLocked(owner, fighter, type, count, now);
                    break;
            }
            return;
        }
        if (owner.Beasts.Active is { } beast && beast.Id == minion.Id && ReferenceEquals(beast.Monster, minion.Monster))
        {
            // Beast attacks and charge clocks use the active summon, not the generic monster charge table.
            if (does is "lose_one" or "lose_all")
                LoseBeastChargesLocked(owner, beast, type, does == "lose_one" ? 1 : int.MaxValue, now);
            else
                GrantBeastChargeLocked(owner, beast, type, does == "to_maximum" ? int.MaxValue : count, now);
            return;
        }
        switch (does)
        {
            case "lose_all":
                LoseMonsterChargeLocked(owner.Area, minion.Id, minion.Monster, type, now, count: 0);
                break;
            case "lose_one":
                LoseMonsterChargeLocked(owner.Area, minion.Id, minion.Monster, type, now, count: 1);
                break;
            case "to_maximum":
                GrantMonsterChargeLocked(owner.Area, minion.Id, minion.Monster, type, now, MonsterChargeMaximum(minion.Monster, type), allowFriendly: true);
                break;
            default:
                if (count > 0) GrantMonsterChargeLocked(owner.Area, minion.Id, minion.Monster, type, now, count, allowFriendly: true);
                break;
        }
    }

    /// <summary>Places one ground patch from a rule's <c>ground</c> action at <paramref name="at"/>.</summary>
    public static void PlaceRuleGroundLocked(Player player, string kindName, (int X, int Y) at, int radius,
        double seconds, double now) =>
        PlaceRuleGroundLocked(player, kindName, at, radius, seconds, now, 0);

    static void PlaceRuleGroundLocked(Player player, string kindName, (int X, int Y) at, int radius,
        double seconds, double now, uint sourceStat)
    {
        if (seconds <= 0 || radius <= 0 || player.Closed || player.LeavingArea) return;
        FlaskGrounds.Kind? kind = kindName switch
        {
            "consecrated_ground" => FlaskGrounds.Kind.ConsecratedGround,
            "chilled_ground" => FlaskGrounds.Kind.ChilledGround,
            "shocked_ground" => FlaskGrounds.Kind.ShockedGround,
            "profane_ground" => FlaskGrounds.Kind.ProfaneGround,
            "smoke_cloud" => FlaskGrounds.Kind.SmokeCloud,
            _ => null,
        };
        if (kind is not { } resolved) return;
        var playerStats = CharacterPlayerStats(player);
        FlaskGrounds.Ground ground;
        if (resolved == FlaskGrounds.Kind.ConsecratedGround)
        {
            int regeneration = 0;
            if (sourceStat == Stat.ConsecrateOnBlockPctChanceToCreate)
            {
                if (playerStats.GetValueOrDefault(Stat.ConsecrateOnBlockBaseRadius) is > 0 and var itemRadius)
                    radius = itemRadius;
                if (playerStats.GetValueOrDefault(Stat.ConsecrateOnBlockDurationMs) is > 0 and var duration)
                    seconds = duration / 1000d;
                regeneration = playerStats.GetValueOrDefault(Stat.ConsecrateOnBlockPctLifeRegenPerMinute);
            }
            ground = CreateOwnConsecratedGroundLocked(player, at, radius, now + seconds, playerStats);
            if (regeneration > 0) ground = ground with { LifeRegenerationPerMinutePct = regeneration };
        }
        else
            ground = new(resolved, at.X, at.Y, radius, now + seconds, QueueGroundArtLocked(player, resolved, at, radius), 0);
        player.FlaskGrounds.Add(ground);
        PresentNearby(player);
    }

    // ---- Item-level rule stat layers (targets: item_self, item_target) -----------------------------------------------

    sealed class ItemGrantStore
    {
        public readonly Dictionary<string, (IReadOnlyDictionary<uint, int> Stats, Func<bool>? On, double Until)> Layers = new(StringComparer.Ordinal);
    }

    static readonly RuleTable<Item, ItemGrantStore> ItemRuleGrants = new();
    static int _hasItemRuleGrants;

    internal static bool HasActiveItemRuleGrants => Volatile.Read(ref _hasItemRuleGrants) != 0;

    internal static void SetItemRuleGrant(Item item, string key, IReadOnlyDictionary<uint, int>? stats,
        Func<bool>? on = null, double until = double.PositiveInfinity)
    {
        if (stats is null)
        {
            if (ItemRuleGrants.TryGetValue(item, out var existing))
                lock (existing) existing.Layers.Remove(key);
            return;
        }
        Volatile.Write(ref _hasItemRuleGrants, 1);
        var store = ItemRuleGrants.GetOrCreateValue(item);
        lock (store) store.Layers[key] = (stats, on, until);
    }

    /// <summary>Active stats granted to <paramref name="item"/> by <c>item_self</c> or <c>item_target</c> rules.</summary>
    public static Dictionary<uint, int> ItemRuleStats(Item item, double now = 0) =>
        ItemRuleStats(item, now, out _);

    internal static Dictionary<uint, int> ItemRuleStats(Item item, double now, out double nextExpiry)
    {
        nextExpiry = double.PositiveInfinity;
        var result = new Dictionary<uint, int>();
        if (!ItemRuleGrants.TryGetValue(item, out var store)) return result;
        lock (store)
        {
            List<string>? stale = null;
            foreach (var (key, (stats, on, until)) in store.Layers)
            {
                if ((on is not null && !on()) || (now > 0 && now >= until))
                {
                    (stale ??= []).Add(key);
                    continue;
                }
                if (double.IsFinite(until) && until < nextExpiry) nextExpiry = until;
                foreach (var (stat, value) in stats)
                    result[stat] = ActorScale.Saturate((long)result.GetValueOrDefault(stat) + value);
            }
            if (stale is not null)
                foreach (string key in stale) store.Layers.Remove(key);
        }
        return result;
    }

    internal static void ClearItemRuleGrantsByPrefix(string prefix)
    {
        if (!HasActiveItemRuleGrants) return;
        foreach (var (_, store) in ItemRuleGrants.ToArray())
            lock (store)
                foreach (string key in store.Layers.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToArray())
                    store.Layers.Remove(key);
    }

    internal static void MigrateItemRuleGrants(Item from, Item to)
    {
        if (ReferenceEquals(from, to) || !HasActiveItemRuleGrants || !ItemRuleGrants.TryGetValue(from, out var oldStore)) return;
        KeyValuePair<string, (IReadOnlyDictionary<uint, int> Stats, Func<bool>? On, double Until)>[] snapshot;
        lock (oldStore)
        {
            if (oldStore.Layers.Count == 0) return;
            snapshot = [.. oldStore.Layers];
        }
        var nextStore = ItemRuleGrants.GetOrCreateValue(to);
        lock (nextStore)
            foreach (var (key, layer) in snapshot)
                nextStore.Layers[key] = layer;
    }

    internal static void ResetRuleTargetGrantsOnUnload()
    {
        Volatile.Write(ref _hasItemRuleGrants, 0);
        Volatile.Write(ref _hasAreaRuleGrants, 0);
        foreach (var (_, store) in ItemRuleGrants.ToArray())
            lock (store) store.Layers.Clear();
        ItemRuleGrants.Clear();
        foreach (var (_, store) in AreaRuleGrants.ToArray())
            lock (store) store.Layers.Clear();
        AreaRuleGrants.Clear();
    }

    // ---- Area-level rule stat layers (target: area) ------------------------------------------------------------------

    sealed class AreaGrantStore
    {
        public readonly Dictionary<string, (IReadOnlyDictionary<uint, int> Stats, Func<bool>? On, double Until)> Layers = new(StringComparer.Ordinal);
    }

    static readonly RuleTable<GameArea, AreaGrantStore> AreaRuleGrants = new();
    static int _hasAreaRuleGrants;

    internal static bool HasActiveAreaRuleGrants => Volatile.Read(ref _hasAreaRuleGrants) != 0;

    internal static void SetAreaRuleGrant(GameArea area, string key, IReadOnlyDictionary<uint, int>? stats,
        Func<bool>? on = null, double until = double.PositiveInfinity)
    {
        if (stats is null)
        {
            if (AreaRuleGrants.TryGetValue(area, out var existing))
                lock (existing) existing.Layers.Remove(key);
            return;
        }
        Volatile.Write(ref _hasAreaRuleGrants, 1);
        var store = AreaRuleGrants.GetOrCreateValue(area);
        lock (store) store.Layers[key] = (stats, on, until);
    }

    internal static void ClearAreaRuleGrantsByPrefix(GameArea area, string prefix)
    {
        if (!AreaRuleGrants.TryGetValue(area, out var store)) return;
        lock (store)
            foreach (string key in store.Layers.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToArray())
                store.Layers.Remove(key);
    }

    /// <summary>Active stats granted to <paramref name="player"/>'s area itself by <c>area</c>-targeted rules
    /// (both <see cref="FxRules.AreaGrants"/> from map modifiers and player standing/timed grants).</summary>
    public static Dictionary<uint, int> AreaRuleStats(Player player, double now = 0)
    {
        var result = new Dictionary<uint, int>();
        if (!EffectRules.Enabled || player.Area is null) return result;
        if (MapModsOf(player) is { } mods)
            foreach (var grant in EffectRules.AreaGrantsFor(LeagueFor(player)))
                if (grant.Target == "area" && mods.Get(grant.Stat) is int has and not 0)
                    foreach (var (stat, value) in BundleAt(grant.Bundle, grant.Roll + grant.RollPerPoint * has, grant.Effect + grant.EffectPerPoint * has, has))
                        result[stat] = ActorScale.Saturate((long)result.GetValueOrDefault(stat) + value);
        if (AreaRuleGrants.TryGetValue(player.Area, out var store))
        {
            double time = now > 0 ? now : AreaTime(player);
            lock (store)
            {
                List<string>? stale = null;
                foreach (var (key, (stats, on, until)) in store.Layers)
                {
                    if ((on is not null && !on()) || time >= until)
                    {
                        (stale ??= []).Add(key);
                        continue;
                    }
                    foreach (var (stat, value) in stats)
                        result[stat] = ActorScale.Saturate((long)result.GetValueOrDefault(stat) + value);
                }
                if (stale is not null)
                    foreach (string key in stale) store.Layers.Remove(key);
            }
        }
        return result;
    }
}
