using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    const ushort ValourBuffRow = 2480, PlacedBannerBuffRow = 2482;
    const ushort WarBannerAuraRow = 1221, DreadBannerAuraRow = 1222, DefianceBannerAuraRow = 1864;
    const string BannerArtRoot = "Metadata/Effects/Spells/Banner/";
    const string BannerMaim = "banner_affected_enemies_maimed", BannerTaken = "banner_affected_enemies_damage_taken_+%";
    static readonly string[] PlacedBannerAuraEffectInputs = ["aura_effect_pct", "valour", "per_valour_pct"];

    sealed record PlacedBanner(Player Owner, ushort Skill, SupportedGem Gem, GemSourceLifetimes.SourceLifetime Source, uint Object,
        ushort Row, (int X, int Y) At, int Radius, double Until, IReadOnlyDictionary<uint, int> Stats, double AuraEffect,
        bool AffectsOwner, double ValourSpent, (double Interval, int BaseDamagePerMinute, KillLootSupport Loot) CorruptedBlood)
    {
        public Player.ProjectileRegistration? Registration;
        public bool LinksOnly;
        public readonly HashSet<Player> Recipients = [];
        public readonly Dictionary<EntityId, SpawnedMonster> Enemies = [];
        public Zone? EnemyZone;
        public double NextCorruptedBloodAt;
    }

    sealed class BannerState
    {
        public double Valour;
        public double NextValourAt;
        public readonly Dictionary<ushort, PlacedBanner> Active = [];
        public readonly Dictionary<ushort, (PlacedBanner Banner, double Until)> Lingering = [];
    }

    static readonly RuleTable<Player, BannerState> Banners = new();
    static readonly RuleTable<InstanceState, Dictionary<uint, PlacedBanner>> AreaBanners = new();

    static ushort BannerAuraRow(string? id) => id switch
    {
        "WarBanner" => WarBannerAuraRow,
        "DreadBanner" => DreadBannerAuraRow,
        "DefianceBanner" => DefianceBannerAuraRow,
        _ => 0,
    };

    static bool HasBannerSource(Player player) => GemSkillEffects(player).Any(g =>
        BannerAuraRow(SkillsFor(player).EffectId(g.Effect)) != 0 && SupportedSkill(player, g.Id).RequirementsMet);

    static void ShowValour(Player player, BannerState state)
    {
        if (state.Valour < 1) player.Area.Buffs.Clear(player.Id, ValourBuffRow, player.Id);
        else player.Area.Buffs.Set(player.Id, new(ValourBuffRow, player.Id,
            Stacks: (ushort)Math.Min(ushort.MaxValue, Math.Floor(state.Valour)), KeepInstance: true));
    }

    static long MaximumValour(IReadOnlyDictionary<uint, int> stats) =>
        Math.Max(0, 50L + stats.GetValueOrDefault(Stat.BannerResourceMaximumPlus));

    internal static void GainValourFromMeleeLocked(Player player, SpawnedMonster monster, bool killed, double now,
        IReadOnlyDictionary<uint, int> stats)
    {
        if (player.PlayerLife == 0 || !monster.Hostile
            || !killed && monster.Rarity is not (MonsterRarity.Rare or MonsterRarity.Unique)) return;
        if (Banners.TryGetValue(player, out var current) && now < current.NextValourAt) return;
        if (GainValourLocked(player, stats, 1) is { } state) state.NextValourAt = now + .5;
    }

    static BannerState? GainValourLocked(Player player, IReadOnlyDictionary<uint, int> stats, int amount)
    {
        Banners.TryGetValue(player, out var current);
        if (amount <= 0 || !CanGainBannerValour(HasBannerSource(player), current?.Active.Count > 0, stats)) return null;
        var state = current ?? Banners.GetOrCreateValue(player);
        state.Valour = Math.Min(MaximumValour(stats), state.Valour
            + amount * Math.Max(0, 1 + stats.GetValueOrDefault(Stat.BannerResourceGainedPlusPct) / 100d));
        ShowValour(player, state);
        return state;
    }

    static bool CanUseBanner(Player player, ushort skill, bool triggered = false) => Banners.TryGetValue(player, out var state)
        && (state.Active.ContainsKey(skill) ? !triggered
            : state.Valour >= 1 && (triggered && SupportedSkill(player, skill).Stats.GetValueOrDefault(Stat.NoCost) != 0
                || CanPaySkillCost(player, skill)));

    static bool OwnBannerAt(Player player, (int X, int Y) at, double now)
    {
        if (!Banners.TryGetValue(player, out var state) || player.Instance is not { } instance
            || !AreaBanners.TryGetValue(instance, out var placed)) return false;
        foreach (var banner in state.Active.Values)
            if (ReferenceEquals(placed.GetValueOrDefault(banner.Object), banner)
                && now < banner.Until && Dist(at, banner.At) <= banner.Radius) return true;
        return false;
    }

    static bool BannerReaches(Player recipient, PlacedBanner banner, double now) =>
        !recipient.Closed && !recipient.LeavingArea && recipient.PlayerLife > 0 && now < banner.Until
        && Dist(recipient.Walk.Position(now), banner.At) <= banner.Radius;

    static bool BannerReachesRecipient(Player recipient, PlacedBanner banner, double now)
    {
        var owner = banner.Owner;
        if (ReferenceEquals(recipient, owner)) return banner.AffectsOwner && BannerReaches(owner, banner, now);
        if (owner.Pools.BuffAurasDoNotReachAllies || recipient.Pools.ImmuneToAllyBuffAuras) return false;
        if (!banner.LinksOnly) return BannerReaches(recipient, banner, now);
        return now < banner.Until && !recipient.Closed && !recipient.LeavingArea && recipient.PlayerLife > 0
            && recipient.Links.Incoming is { } incoming && ReferenceEquals(incoming.Source, owner)
            && ActivePlayerLink(owner, recipient, incoming.Link, now);
    }

    static void AddBannerAuraStats(Player player, Dictionary<uint, int> stats)
    {
        if (player.Instance is not { } instance) return;
        double now = AreaTime(player);
        var auras = AreaBanners.TryGetValue(instance, out var placed)
            ? placed.Values.Where(b => b.Recipients.Contains(player) && BannerReachesRecipient(player, b, now))
                .Select(b => (Banner: b, Until: b.Until))
            : Enumerable.Empty<(PlacedBanner Banner, double Until)>();
        if (player.PlayerLife > 0 && Banners.TryGetValue(player, out var state))
            auras = auras.Concat(state.Lingering.Values.Where(entry => now < entry.Until));
        int receivedEffect = stats.GetValueOrDefault(Stat.BuffEffectOnSelfPlusPct);
        foreach (var group in auras.GroupBy(a => a.Banner.Row))
        {
            var (strongest, until) = StrongestBanner(group);
            if (double.IsFinite(until)) StatsChangeIn(until - now);
            foreach (var (id, value) in strongest.Stats)
                stats[id] = ActorScale.Add(id, stats.GetValueOrDefault(id), ScaleReceivedBuff(value, receivedEffect));
        }
    }

    static (PlacedBanner Banner, double Until) StrongestBanner(IEnumerable<(PlacedBanner Banner, double Until)> group)
    {
        uint primaryStat = group.First().Banner.Row switch
        {
            WarBannerAuraRow => Stat.WarBannerPhysicalDamagePlusPctFinalWithMeleeSkills,
            DreadBannerAuraRow => Stat.AdditionalBlockPct,
            _ => Stat.BaseSpellSuppressionChancePct,
        };
        return group
            .OrderByDescending(entry => entry.Banner.Stats.GetValueOrDefault(primaryStat))
            .ThenByDescending(entry => entry.Banner.AuraEffect)
            .ThenByDescending(entry => entry.Until)
            .First();
    }

    static void AddAllyBannerAuraStats(Player player, (int X, int Y) at, double now, Dictionary<uint, int> values,
        List<(ushort Row, uint Source, ushort SkillId)>? icons = null, GolemState.Golem? minion = null,
        uint? companionId = null)
    {
        if (player.Instance is not { } instance || !AreaBanners.TryGetValue(instance, out var placed) || placed.Count == 0)
            return;
        foreach (var group in placed.Values
            .Where(b => now < b.Until && !b.Owner.Pools.BuffAurasDoNotReachAllies
                && (b.LinksOnly
                    ? ReferenceEquals(player, b.Owner) && (companionId is uint id
                        ? ActiveCompanionLink(player, id, now) is not null
                        : minion?.Monster is not null && ActiveMinionLink(player, minion, now) is not null)
                    : Dist(at, b.At) <= b.Radius)
                && !(SkillsFor(b.Owner).IsAura(b.Gem.Effect)
                    && CharacterPlayerStats(b.Owner).GetValueOrDefault(Stat.KeystoneSupremeEgo) != 0))
            .GroupBy(b => b.Row))
        {
            var (strongest, _) = StrongestBanner(group.Select(b => (b, b.Until)));
            foreach (var (id, value) in strongest.Stats)
                values[id] = ActorScale.Add(id, values.GetValueOrDefault(id), value);
            icons?.Add((strongest.Row, strongest.Object, 0));
        }
    }

    static void MarkBannerAllyAurasChanged(Player owner)
    {
        owner.Minions.StatRevision++;
        if (owner.Instance is { } instance)
            foreach (var ally in instance.PlayersExcept(owner.Id))
                ally.Minions.StatRevision++;
    }

    static void BannerRecipientChanged(Player recipient, PlacedBanner banner)
    {
        // A higher-effect banner of the same kind can displace a resistance grant even if it grants none itself.
        bool resistanceMayChange = banner.Stats.ContainsKey(Stat.BaseResistAllElementsPct)
            || recipient.Instance is { } instance && AreaBanners.TryGetValue(instance, out var placed)
                && placed.Values.Any(other => other.Row == banner.Row && other.Recipients.Contains(recipient)
                    && other.Stats.ContainsKey(Stat.BaseResistAllElementsPct))
            || Banners.TryGetValue(recipient, out var own) && own.Lingering.TryGetValue(banner.Row, out var lingering)
                && lingering.Banner.Stats.ContainsKey(Stat.BaseResistAllElementsPct);
        if (resistanceMayChange && !recipient.Closed && !recipient.LeavingArea)
            PlayerStatBuffsChanged(recipient);
        else
            MarkPlayerStats(recipient, PlayerStatStep.Sources);
    }

    static void StepBannerAuraLocked(Player owner, PlacedBanner banner, double now)
    {
        banner.LinksOnly = NonCurseAurasOnlyReachLinks(owner);
        bool selfOnly = SkillsFor(owner).IsAura(banner.Gem.Effect)
            && CharacterPlayerStats(owner).GetValueOrDefault(Stat.KeystoneSupremeEgo) != 0;
        bool Eligible(Player recipient) => (!selfOnly || ReferenceEquals(owner, recipient))
            && BannerReachesRecipient(recipient, banner, now);

        void For(Player recipient)
        {
            if (!Eligible(recipient)) return;
            if (!banner.Recipients.Add(recipient)) return;
            owner.Area.Buffs.Set(recipient.Id, BuffRows.Spec(banner.Row, banner.Object, banner.Stats));
            BannerRecipientChanged(recipient, banner);
        }

        foreach (var recipient in banner.Recipients.ToArray())
            if (!ReferenceEquals(recipient.Instance, owner.Instance) || !Eligible(recipient))
            {
                owner.Area.Buffs.Clear(recipient.Id, banner.Row, banner.Object);
                banner.Recipients.Remove(recipient);
                BannerRecipientChanged(recipient, banner);
            }
        For(owner);
        if (!selfOnly)
            foreach (var ally in owner.Instance.PlayersExcept(owner.Id)) For(ally);
    }

    static void AddBannerEnemyZone(Player player, PlacedBanner banner, Func<uint, int> get)
    {
        bool maim = get(Stat.BannerAffectedEnemiesMaimed) > 0;
        int taken = get(Stat.BannerAffectedEnemiesDamageTakenPlusPct);
        int maimDotTaken = get(Stat.EnemiesYouMaimHaveDamageTakenOverTimePlusPct);
        if (!maim && taken == 0) return;
        var area = player.Area;
        banner.EnemyZone = area.Zones.Add(new Zone
        {
            At = banner.At,
            Radius = () => banner.Radius,
            Reach = id => area.Monsters.GetValueOrDefault(id.Value) is
                { Hostile: true, Dead: false, WorldHidden: false, Life: > 0, OwnerId: null } ? 0 : null,
            Entered = id =>
            {
                if (area.Monsters.GetValueOrDefault(id.Value) is not { } monster) return;
                banner.Enemies[id] = monster;
                if (taken != 0) monster.SetSourceValue(banner.Object, BannerTaken, taken);
                if (maim && monster.Effects[Stat.ImmuneToMaim] == 0
                    && !RandomRolls.Chance(monster.Effects[Stat.AvoidMaimPctChance], 100, AreaRng(player)))
                {
                    monster.SetSourceValue(banner.Object, BannerMaim, 1);
                    if (maimDotTaken > 0)
                        MaimDotTaken.GetOrCreateValue(monster).Add(AreaTime(player), banner.Until, maimDotTaken, banner.Object);
                    area.Buffs.Set(id.Value, new(MaimedBuffRow, banner.Object));
                }
                monster.PresentationChanged?.Invoke();
            },
            Left = id => RemoveBannerEnemy(area, banner, id, AreaTime(player)),
        }, CombatLifetime);
    }

    static void RemoveBannerEnemy(GameArea area, PlacedBanner banner, EntityId id, double now)
    {
        if (!banner.Enemies.Remove(id, out var monster)) return;
        monster.SetSourceValue(banner.Object, BannerMaim, 0);
        if (MaimDotTaken.TryGetValue(monster, out var maim)) maim.EndSource(banner.Object, now);
        monster.SetSourceValue(banner.Object, BannerTaken, 0);
        area.Buffs.Clear(id.Value, MaimedBuffRow, banner.Object);
        monster.PresentationChanged?.Invoke();
    }

    internal static bool EnemyMaimed(SpawnedMonster monster, double now) => monster.MaimedUntil > now
        || monster.HasSourceValues && monster.SourceValues(BannerMaim).Any();

    static int BannerDamageTaken(SpawnedMonster monster) => monster.HasSourceValues
        ? monster.SourceValues(BannerTaken).Select(entry => entry.Value).DefaultIfEmpty(0).Max() : 0;

    static void StepBannerCorruptedBloodLocked(Player owner, PlacedBanner banner, double now)
    {
        var (interval, baseDamagePerMinute, loot) = banner.CorruptedBlood;
        if (interval <= 0 || now < banner.NextCorruptedBloodAt) return;
        // Keep the placement cadence. After a late tick, apply once to the targets currently in range.
        banner.NextCorruptedBloodAt += (1 + Math.Floor((now - banner.NextCorruptedBloodAt) / interval)) * interval;
        var stats = CharacterPlayerStats(owner);
        int Own(uint id) => banner.Gem.Stats.GetValueOrDefault(id);
        double dps = CorruptedBloodDps(owner, stats, banner.Gem.Stats, baseDamagePerMinute, now);
        double duration = SkillDurationModifiers.Seconds(Own(Stat.SupportBloodstainedBannerApplyCorruptedBloodDurationMs),
            stats.GetValueOrDefault, Own, DurationKinds(owner, banner.Gem.Effect) | SkillDurationModifiers.Kinds.Buff);
        if (dps <= 0 || duration <= 0) return;
        foreach (var (id, target) in owner.Area.MonstersNear(banner.At, banner.Radius))
            if (CanInflictAreaCorruptedBlood(target) && Dist(banner.At, target.Walk.Position(now)) <= banner.Radius)
                ApplyMonsterCorruptedBloodLocked(owner, id, target, banner.Skill, 1, dps, duration, now, loot);
    }

    static void EndBannerLocked(Player player, BannerState state, PlacedBanner banner, bool retiring = false)
    {
        if (!ReferenceEquals(state.Active.GetValueOrDefault(banner.Skill), banner)) return;
        state.Active.Remove(banner.Skill);
        if (banner.EnemyZone is { } zone)
        {
            foreach (var id in banner.Enemies.Keys.ToArray()) RemoveBannerEnemy(player.Area, banner, id, AreaTime(player));
            player.Area.Zones.Remove(zone);
        }
        if (AreaBanners.TryGetValue(player.Instance, out var held)
            && ReferenceEquals(held.GetValueOrDefault(banner.Object), banner)) held.Remove(banner.Object);
        if (!Banners.TryGetValue(player, out var other) || ReferenceEquals(other, state)
            || !other.Active.ContainsKey(banner.Skill))
            player.Area.Buffs.Clear(player.Id, PlacedBannerBuffRow, player.Id, tag: banner.Skill);
        foreach (var recipient in banner.Recipients)
        {
            player.Area.Buffs.Clear(recipient.Id, banner.Row, banner.Object);
            BannerRecipientChanged(recipient, banner);
        }
        banner.Recipients.Clear();
        MarkBannerAllyAurasChanged(player);
        if (banner.Registration is not { } registration) return;
        if (retiring || player.LeavingArea || player.Closed)
        {
            if (!player.UntrackProjectileObject(banner.Object, registration)) return;
            var area = player.Area;
            registration.Retire(area, area.DriverGeneration);
            if (!area.Driven && !player.LeavingArea && !player.Closed)
                player.RetiredCombatObjects.Add(banner.Object);
        }
        else ProjectilesFor(player).RemoveTrackedObject(banner.Object, registration);
    }

    static void LeaveBannerRangeLocked(Player player, BannerState state, PlacedBanner banner, double now)
    {
        var stats = CharacterPlayerStats(player);
        int linger = stats.GetValueOrDefault(Stat.BannerBuffLingersForXSecondsAfterLeavingArea);
        int refund = stats.GetValueOrDefault(Stat.OnLeavingBannerAreaRecoverPctOfPlantedBannerResources);
        EndBannerLocked(player, state, banner);
        if (refund > 0)
        {
            long maximum = Math.Max(0, 50L + stats.GetValueOrDefault(Stat.BannerResourceMaximumPlus));
            state.Valour = Math.Min(maximum, state.Valour + banner.ValourSpent * refund / 100d);
            ShowValour(player, state);
        }
        if (!banner.AffectsOwner || linger <= 0) return;
        if (state.Lingering.TryGetValue(banner.Row, out var existing) && existing.Until > now
            && existing.Banner.AuraEffect > banner.AuraEffect) return;
        double seconds = linger / RecipientEffectTime.Rate(1, stats.GetValueOrDefault);
        state.Lingering[banner.Row] = (banner, now + seconds);
        player.Area.Buffs.Set(player.Id, BuffRows.Spec(banner.Row, player.Id, banner.Stats, seconds));
        BannerRecipientChanged(player, banner);
    }

    static void ClearBannerLinger(Player player, BannerState state, ushort row)
    {
        if (!state.Lingering.Remove(row, out var ended)) return;
        player.Area.Buffs.Clear(player.Id, row, player.Id);
        BannerRecipientChanged(player, ended.Banner);
    }

    static void RetireBannerLocked(Player player)
    {
        if (!Banners.TryGetValue(player, out var state)) return;
        var area = player.Area;
        void Cleanup(GameArea _)
        {
            using var mutation = ProjectileMutation(player, advance: false);
            if (Banners.TryGetValue(player, out var current) && ReferenceEquals(current, state)) Banners.Remove(player);
            foreach (var banner in state.Active.Values.ToArray())
                EndBannerLocked(player, state, banner, retiring: true);
            foreach (ushort row in state.Lingering.Keys.ToArray())
                ClearBannerLinger(player, state, row);
            if (!Banners.TryGetValue(player, out var other) || other.Valour < 1)
                area.Buffs.Clear(player.Id, ValourBuffRow, player.Id);
        }
        // The module watcher also retires projectile sessions. Shared aura state and buff records belong to the area.
        if (area.Driven && !area.Owned) area.Defer(Cleanup);
        else Cleanup(area);
    }

    static void ApplyBannerPlacementRecovery(Player player, Func<uint, int> get, double valour, double now)
    {
        int cleanseAt = get(Stat.BannerRemoveRandomAilmentWhenPlacedWithXResources);
        if (cleanseAt > 0 && valour >= cleanseAt) CleanseBannerAilment(player, now);

        int recoveryPerFive = get(Stat.BannerRecoverXPctLifeWhenPlacedPer5Resources);
        if (recoveryPerFive <= 0 || valour < 5 || player.PlayerLife == 0 || LifeRecovery.NonLeechBlocked(get)) return;
        double recovered = player.PlayerMaxLife * (Math.Floor(valour / 5) * recoveryPerFive / 100);
        var leech = LeechOf(player);
        uint before = player.PlayerLife;
        player.PlayerLife = PetrifiedBlood.RecoverLife(player, before, recovered, ref leech.LifeInstantCarry, minimum: 1);
        leech.InstantLifeChanged |= before != player.PlayerLife;
    }

    static void CleanseBannerAilment(Player player, double now)
    {
        List<Action> candidates = [];
        foreach (var kind in Enum.GetValues<PlayerElementalAilments.Kind>())
            if (kind == PlayerElementalAilments.Kind.Freeze ? player.ElementalAilments.FreezeStatusUntil(now) > now
                : player.ElementalAilments.Magnitude(kind, now) > 0)
                candidates.Add(() =>
                {
                    if (player.ElementalAilments.Remove(now, kind) && kind == PlayerElementalAilments.Kind.Freeze)
                    {
                        player.FreezeHeldUntil = player.ElementalAilments.ActionHeldUntil(now);
                        player.ApplyMovementSpeedAt(now);
                    }
                });
        if (player.IncomingAilments.Bleeding(now))
            candidates.Add(() => player.IncomingAilments.RemoveOrProtectBleeding(now, 0));
        if (player.IncomingAilments.PoisonStacks(now) > 0)
            candidates.Add(() => player.IncomingAilments.RemoveOrProtectPoison(now, 0));
        foreach (var ailment in AlternateAilments)
            if (player.RuleAilments.Magnitude((int)ailment.Kind, now) > 0)
                candidates.Add(() =>
                {
                    player.RuleAilments.Remove((int)ailment.Kind);
                    MarkPlayerAlternateAilmentStats(player, ailment.Kind);
                });
        if (candidates.Count > 0) candidates[AreaRng(player).Next(candidates.Count)]();
    }

    static async Task<(bool Accepted, bool Activated)> ToggleBanner(Player player, ushort skill, Func<bool> current,
        bool triggered = false)
    {
        uint mana = 0, life = 0;
        bool activated = false;
        using (ProjectileMutation(player, advance: false))
        {
            if (!current() || player.Paused || player.Instance is null || InTown(player)
                || !CanUseBanner(player, skill, triggered)
                || !Banners.TryGetValue(player, out var state)) return (false, false);
            if (state.Active.TryGetValue(skill, out var previous))
                EndBannerLocked(player, state, previous);
            else
            {
                var gem = SupportedSkill(player, skill);
                if (CaptureGemSourceLifetimeLocked(player, skill, gem.Effect) is not { } source
                    || !GemSourceLifetimeCurrentLocked(player, skill, gem.Effect, source) || !gem.RequirementsMet) return (false, false);
                ushort row = BannerAuraRow(SkillsFor(player).EffectId(gem.Effect));
                if (row == 0) return (false, false);
                var stats = CharacterPlayerStats(player);
                int Own(uint id) => gem.Stats.GetValueOrDefault(id);
                int Combined(uint id) => ActorScale.Saturate((long)Own(id) + stats.GetValueOrDefault(id));
                if (ClampValour(player, state, MaximumValour(stats)) < 1) return (false, false);
                double now = AreaTime(player), valour = Math.Floor(state.Valour);
                double duration = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration),
                    id => stats.GetValueOrDefault(id), Own, DurationKinds(player, gem.Effect) | SkillDurationModifiers.Kinds.Banner);
                if (duration <= 0 || !PayMana(player, skill, out mana, out life, 100, triggered: triggered)) return (false, false);
                activated = true;
                var areaStats = new Dictionary<uint, int>(gem.Stats);
                areaStats[SkillArea.BaseIncreased] = ActorScale.Add(SkillArea.BaseIncreased,
                    areaStats.GetValueOrDefault(SkillArea.BaseIncreased), Combined(Stat.BannerAreaOfEffectPlusPct));
                double areaFactor = Math.Max(0, 1 + valour * Own(Stat.BannerAreaOfEffectPlusPctFinalPerResource) / 100);
                int radius = Math.Max(1, (int)Math.Round(SkillRadius(player, areaStats, spell: true, gem.Effect) * Math.Sqrt(areaFactor)));
                uint bannerEffect = row == WarBannerAuraRow ? Stat.WarBannerAuraEffectPlusPct
                    : row == DreadBannerAuraRow ? Stat.DreadBannerAuraEffectPlusPct
                    : row == DefianceBannerAuraRow ? Stat.DefianceBannerAuraEffectPlusPct : 0;
                double auraEffectPct = (double)Combined(Stat.NonCurseAuraEffectPlusPct)
                    + Combined(Stat.AuraEffectPlusPct) + Combined(Stat.BannerAuraEffectPlusPct)
                    + (Combined(Stat.NumberOfActiveLinks) > 0 ? Combined(Stat.NonCurseAuraEffectPlusPctWhileLinked) : 0)
                    + (bannerEffect == 0 ? 0 : Combined(bannerEffect));
                double perValourPct = Own(Stat.BannerBuffEffectPlusPctFinalPerResource);
                double effect = Math.Max(0, 1 + auraEffectPct / 100) * Math.Max(0, 1 + valour * perValourPct / 100);
                if (Quantities.HasOverrides)
                    effect = Quantities.OfDouble("placed_banner_aura_effect", effect, PlacedBannerAuraEffectInputs,
                        [auraEffectPct, valour, perValourPct], LeagueFor(player));
                uint[] fields = row switch
                {
                    WarBannerAuraRow => [Stat.WarBannerPhysicalDamagePlusPctFinalWithMeleeSkills, Stat.AccuracyRatingPlusPct],
                    DreadBannerAuraRow => [Stat.AdditionalBlockPct, Stat.RecoverXLifeOnBlock],
                    _ => [Stat.BaseMovementVelocityPlusPct, Stat.BaseSpellSuppressionChancePct, Stat.DamageTakenPlusFromSuppressedHits],
                };
                var values = fields.ToDictionary(id => id, id => ActorScale.Saturate((long)Math.Truncate(Own(id) * effect)));
                int resist = Combined(Stat.BannerResistAllElementsPct);
                if (resist != 0)
                    values[Stat.BaseResistAllElementsPct] = ActorScale.Saturate((long)Math.Truncate(resist * effect));
                int regeneration = Combined(Stat.YouAndAlliesAffectedByYourPlacedBannersRegeneratePctLifePerMinutePerResource);
                if (regeneration != 0)
                    values[Stat.LifeRegenerationRatePerMinutePct] = ActorScale.Saturate((long)(valour * regeneration));
                int dotPerTwoValour = Combined(Stat.BannerGrantXDamageOverTimeMultiplierPer2ValourConsumed);
                int dotBonus = ActorScale.Saturate((long)(dotPerTwoValour * Math.Floor(valour / 2)));
                if (dotBonus != 0) values[Stat.DotMultiplierPlus] = dotBonus;
                uint id = player.TakeObjectId();
                var at = player.Walk.Position(now);
                double interval = Own(Stat.SupportBloodstainedBannerApplyCorruptedBloodEveryXMs) / 1000d;
                int rate = Own(Stat.SupportBloodstainedBannerCorruptedBloodBasePhysicalDamageToDealPerMinutePerValour);
                var blood = (interval, ActorScale.Saturate((long)(valour * rate)), KillLootSupport.Read(gem.Stats));
                var banner = new PlacedBanner(player, skill, gem, source, id, row, at, radius, now + duration, values, effect,
                    Own(Stat.AuraCannotAffectSelf) == 0, valour, blood) { NextCorruptedBloodAt = now + interval };
                state.Active[skill] = banner;
                if (valour >= MaximumValour(stats))
                {
                    int endurance = Combined(Stat.BannerGainXEnduranceChargesWhenPlacedWithMaxResources);
                    int frenzy = Combined(Stat.BannerGainXFrenzyChargesWhenPlacedWithMaxResources);
                    if (endurance > 0) ChargesOf(player).Enqueue(new ChargeEvent.Grant(ChargeType.Endurance, endurance, "banner"));
                    if (frenzy > 0) ChargesOf(player).Enqueue(new ChargeEvent.Grant(ChargeType.Frenzy, frenzy, "banner"));
                }
                state.Valour = 0;
                int valourPerFortification = Combined(Stat.BannerGrant1FortifyWhenPlacedPerXResourcesFromRunegraft);
                if (valourPerFortification > 0 && valour >= valourPerFortification)
                {
                    var fortification = FortificationOf(player);
                    fortification.Read(now);
                    if (fortification.State.GrantExplicitStacks(now, (int)(valour / valourPerFortification),
                        stats.GetValueOrDefault(FortificationState.DurationStat)))
                        EnsureFortificationPools(player);
                }
                ShowValour(player, state);
                AreaBanners.GetOrCreateValue(player.Instance)[id] = banner;
                player.Area.Buffs.Set(player.Id, new(PlacedBannerBuffRow, player.Id, skill, U68: Buff.Seconds(duration),
                    // Banner icons match has_placed_banner's first list word, not the ordinary aura skill association.
                    List: [(uint)skill], Tag: skill));
                string art = BannerArtRoot + (row == WarBannerAuraRow ? "WarBannerPole.ao" : row == DreadBannerAuraRow
                    ? "DreadBannerPole.ao" : "ArmourEvasionBannerPole.ao");
                var visual = new EffectObject(at.X, at.Y, art);
                banner.Registration = player.RegisterProjectileObject(id);
                ProjectilesFor(player).Create(id, () => ReferenceEquals(state.Active.GetValueOrDefault(skill), banner)
                    ? InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(EffectObject.TypePath), visual.Blob())
                    : null, wake: true);
                StepBannerAuraLocked(player, banner, now);
                MarkBannerAllyAurasChanged(player);
                AddBannerEnemyZone(player, banner, Combined);
                ApplyBannerPlacementRecovery(player, Combined, valour, now);
            }
        }
        if (mana > 0 || life > 0) await SendSkillCost(player, life, "banner cost");
        await SendCharacterStats(player, PlayerStatChange.Sources);
        return (true, activated);
    }

    static void TickBanner(Player player, double now)
    {
        if (!Banners.TryGetValue(player, out var state)) return;
        using (ProjectileMutation(player, advance: false))
        {
            if (!CurrentGameWork || player.Closed || player.LeavingArea || player.Paused) return;
            foreach (var banner in state.Active.Values.ToArray())
            {
                if (player.PlayerLife == 0 || now >= banner.Until
                    || !GemSourceLifetimeCurrentLocked(player, banner.Skill, banner.Gem.Effect, banner.Source))
                    EndBannerLocked(player, state, banner);
                else if (!BannerReaches(player, banner, now))
                    LeaveBannerRangeLocked(player, state, banner, now);
                else
                {
                    StepBannerAuraLocked(player, banner, now);
                    StepBannerCorruptedBloodLocked(player, banner, now);
                }
            }
            foreach (var (row, entry) in state.Lingering.ToArray())
                if (player.PlayerLife == 0 || now >= entry.Until
                    || !GemSourceLifetimeCurrentLocked(player, entry.Banner.Skill, entry.Banner.Gem.Effect, entry.Banner.Source))
                    ClearBannerLinger(player, state, row);
            if (state.Valour > 0)
                ClampValour(player, state, player.PlayerLife == 0 || !HasBannerSource(player)
                    ? 0 : MaximumValour(CharacterPlayerStats(player)));
        }
    }

    static double ClampValour(Player player, BannerState state, long maximum)
    {
        if (state.Valour <= maximum) return state.Valour;
        state.Valour = maximum;
        ShowValour(player, state);
        return state.Valour;
    }
}
