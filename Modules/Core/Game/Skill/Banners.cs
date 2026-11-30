using GameServer.Core.Protocol.Instance;

public static partial class Game
{
    const ushort ValourBuffRow = 2480, PlacedBannerBuffRow = 2482;
    const ushort WarBannerAuraRow = 1221, DreadBannerAuraRow = 1222, DefianceBannerAuraRow = 1864;
    const string BannerArtRoot = "Metadata/Effects/Spells/Banner/";

    sealed record PlacedBanner(ushort Skill, SupportedGem Gem, GemSourceLifetimes.SourceLifetime Source, uint Object,
        ushort Row, (int X, int Y) At, int Radius, double Until, IReadOnlyDictionary<uint, int> Stats, double AuraEffect,
        bool AffectsOwner, (double Interval, double Dps, double Duration, KillLootSupport Loot) CorruptedBlood)
    {
        public readonly HashSet<Player> Recipients = [];
        public double NextCorruptedBloodAt;
    }

    sealed class BannerState
    {
        public double Valour;
        public double NextValourAt;
        public PlacedBanner? Active;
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
        if (amount <= 0 || !HasBannerSource(player)) return null;
        if (Banners.TryGetValue(player, out var current) && current.Active is not null
            && stats.GetValueOrDefault(Stat.CanGainBannerResourceWhileBannerIsPlaced) == 0) return null;
        var state = current ?? Banners.GetOrCreateValue(player);
        state.Valour = Math.Min(MaximumValour(stats), state.Valour
            + amount * Math.Max(0, 1 + stats.GetValueOrDefault(Stat.BannerResourceGainedPlusPct) / 100d));
        ShowValour(player, state);
        return state;
    }

    static bool CanUseBanner(Player player, ushort skill) => Banners.TryGetValue(player, out var state)
        && (state.Active is { } active ? active.Skill == skill : state.Valour >= 1 && CanPaySkillCost(player, skill));

    static bool CanAutomateBanner(Player player, ushort skill) => Banners.TryGetValue(player, out var state)
        && state.Active is null && state.Valour >= 1 && CanPaySkillCost(player, skill);

    static bool BannerReaches(Player recipient, PlacedBanner banner, double now) =>
        !recipient.Closed && !recipient.LeavingArea && recipient.PlayerLife > 0 && now < banner.Until
        && Dist(recipient.Walk.Position(now), banner.At) <= banner.Radius;

    static void AddBannerAuraStats(Player player, Dictionary<uint, int> stats)
    {
        if (player.Instance is not { } instance || !AreaBanners.TryGetValue(instance, out var placed) || placed.Count == 0) return;
        double now = AreaTime(player);
        foreach (var banner in placed.Values.Where(b => b.Recipients.Contains(player) && BannerReaches(player, b, now))
            .GroupBy(b => b.Row).Select(g => g.MaxBy(b => b.AuraEffect)!))
        {
            StatsChangeIn(banner.Until - now);
            foreach (var (id, value) in banner.Stats)
                stats[id] = ActorScale.Add(id, stats.GetValueOrDefault(id), value);
        }
    }

    static void BannerRecipientChanged(Player recipient, PlacedBanner banner)
    {
        // A higher-effect banner of the same kind can displace a resistance grant even if it grants none itself.
        bool resistanceMayChange = banner.Stats.ContainsKey(Stat.BaseResistAllElementsPct)
            || recipient.Instance is { } instance && AreaBanners.TryGetValue(instance, out var placed)
                && placed.Values.Any(other => other.Row == banner.Row && other.Recipients.Contains(recipient)
                    && other.Stats.ContainsKey(Stat.BaseResistAllElementsPct));
        if (resistanceMayChange && !recipient.Closed && !recipient.LeavingArea)
            PlayerStatBuffsChanged(recipient);
        else
            MarkPlayerStats(recipient, PlayerStatStep.Sources);
    }

    static void StepBannerAuraLocked(Player owner, PlacedBanner banner, double now)
    {
        void For(Player recipient)
        {
            if (!BannerReaches(recipient, banner, now) || ReferenceEquals(owner, recipient) && !banner.AffectsOwner) return;
            if (!banner.Recipients.Add(recipient)) return;
            owner.Area.Buffs.Set(recipient.Id, BuffRows.Spec(banner.Row, banner.Object, banner.Stats));
            BannerRecipientChanged(recipient, banner);
        }

        foreach (var recipient in banner.Recipients.ToArray())
            if (!ReferenceEquals(recipient.Instance, owner.Instance) || !BannerReaches(recipient, banner, now))
            {
                owner.Area.Buffs.Clear(recipient.Id, banner.Row, banner.Object);
                banner.Recipients.Remove(recipient);
                BannerRecipientChanged(recipient, banner);
            }
        For(owner);
        foreach (var ally in owner.Instance.PlayersExcept(owner.Id)) For(ally);
    }

    static void StepBannerCorruptedBloodLocked(Player owner, PlacedBanner banner, double now)
    {
        var (interval, dps, duration, loot) = banner.CorruptedBlood;
        if (interval <= 0 || now < banner.NextCorruptedBloodAt || dps <= 0 || duration <= 0) return;
        // Keep the placement cadence. After a late tick, apply once to the targets currently in range.
        banner.NextCorruptedBloodAt += (1 + Math.Floor((now - banner.NextCorruptedBloodAt) / interval)) * interval;
        foreach (var (id, target) in owner.Area.MonstersNear(banner.At, banner.Radius))
            if (CanInflictAreaCorruptedBlood(target) && Dist(banner.At, target.Walk.Position(now)) <= banner.Radius)
                ApplyMonsterCorruptedBloodLocked(owner, id, target, banner.Skill, 1, dps, duration, now, loot);
    }

    static void EndBannerLocked(Player player, BannerState state, PlacedBanner banner, bool retiring = false)
    {
        state.Active = null;
        if (AreaBanners.TryGetValue(player.Instance, out var held)
            && ReferenceEquals(held.GetValueOrDefault(banner.Object), banner)) held.Remove(banner.Object);
        if (!Banners.TryGetValue(player, out var other) || ReferenceEquals(other, state) || other.Active is null)
            player.Area.Buffs.Clear(player.Id, PlacedBannerBuffRow, player.Id);
        foreach (var recipient in banner.Recipients)
        {
            player.Area.Buffs.Clear(recipient.Id, banner.Row, banner.Object);
            BannerRecipientChanged(recipient, banner);
        }
        banner.Recipients.Clear();
        player.ProjectileObjects.Remove(banner.Object);
        if (player.LeavingArea || player.Closed) return;
        if (retiring) player.RetiredCombatObjects.Add(banner.Object);
        else ProjectilesFor(player).WorldRecords(banner.Object, () => [InstanceProtocol.RemoveObject(banner.Object)], remove: true);
    }

    static void RetireBannerLocked(Player player)
    {
        if (!Banners.TryGetValue(player, out var state)) return;
        var area = player.Area;
        void Cleanup(GameArea _)
        {
            using var mutation = ProjectileMutation(player, advance: false);
            if (Banners.TryGetValue(player, out var current) && ReferenceEquals(current, state)) Banners.Remove(player);
            if (state.Active is { } banner) EndBannerLocked(player, state, banner, retiring: true);
            if (!Banners.TryGetValue(player, out var other) || other.Valour < 1)
                area.Buffs.Clear(player.Id, ValourBuffRow, player.Id);
        }
        // The module watcher also retires projectile sessions. Shared aura state and buff records belong to the area.
        if (area.Driven && !area.Owned) area.Defer(Cleanup);
        else Cleanup(area);
    }

    static async Task<(bool Accepted, bool Activated)> ToggleBanner(Player player, ushort skill, Func<bool> current,
        bool allowRemove = true)
    {
        uint mana = 0, life = 0;
        bool activated = false;
        using (ProjectileMutation(player, advance: false))
        {
            if (!current() || player.Paused || player.Instance is null || InTown(player) || !CanUseBanner(player, skill)
                || !Banners.TryGetValue(player, out var state)) return (false, false);
            if (state.Active is { } previous)
            {
                if (!allowRemove) return (false, false);
                EndBannerLocked(player, state, previous);
            }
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
                double now = AreaTime(player), valour = Math.Floor(state.Valour);
                double duration = SkillDurationModifiers.Seconds(Own(Stat.BaseSkillEffectDuration),
                    id => stats.GetValueOrDefault(id), Own, DurationKinds(player, gem.Effect) | SkillDurationModifiers.Kinds.Banner);
                if (duration <= 0 || !PayMana(player, skill, out mana, out life)) return (false, false);
                activated = true;
                var areaStats = new Dictionary<uint, int>(gem.Stats);
                areaStats[SkillArea.BaseIncreased] = ActorScale.Add(SkillArea.BaseIncreased,
                    areaStats.GetValueOrDefault(SkillArea.BaseIncreased), Combined(Stat.BannerAreaOfEffectPlusPct));
                double areaFactor = Math.Max(0, 1 + valour * Own(Stat.BannerAreaOfEffectPlusPctFinalPerResource) / 100);
                int radius = Math.Max(1, (int)Math.Round(SkillRadius(player, areaStats, spell: true, gem.Effect) * Math.Sqrt(areaFactor)));
                uint bannerEffect = row == WarBannerAuraRow ? Stat.WarBannerAuraEffectPlusPct : row == DreadBannerAuraRow
                    ? Stat.DreadBannerAuraEffectPlusPct : 0;
                double effect = Math.Max(0, 1 + ((double)Combined(Stat.NonCurseAuraEffectPlusPct)
                    + Combined(Stat.AuraEffectPlusPct) + Combined(Stat.BannerAuraEffectPlusPct)
                    + (bannerEffect == 0 ? 0 : Combined(bannerEffect))) / 100)
                    * Math.Max(0, 1 + valour * Own(Stat.BannerBuffEffectPlusPctFinalPerResource) / 100);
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
                (double Interval, double Dps, double Duration, KillLootSupport Loot) blood = default;
                if (interval > 0)
                {
                    int rate = Own(Stat.SupportBloodstainedBannerCorruptedBloodBasePhysicalDamageToDealPerMinutePerValour);
                    double dps = CorruptedBloodDps(player, stats, gem.Stats, ActorScale.Saturate((long)(valour * rate)), now);
                    double debuffDuration = SkillDurationModifiers.Seconds(
                        Own(Stat.SupportBloodstainedBannerApplyCorruptedBloodDurationMs), stats.GetValueOrDefault, Own,
                        DurationKinds(player, gem.Effect) | SkillDurationModifiers.Kinds.Buff);
                    blood = (interval, dps, debuffDuration, KillLootSupport.Read(gem.Stats));
                }
                var banner = new PlacedBanner(skill, gem, source, id, row, at, radius, now + duration, values, effect,
                    Own(Stat.AuraCannotAffectSelf) == 0, blood) { NextCorruptedBloodAt = now + interval };
                state.Active = banner;
                if (valour >= MaximumValour(stats))
                {
                    int endurance = Combined(Stat.BannerGainXEnduranceChargesWhenPlacedWithMaxResources);
                    int frenzy = Combined(Stat.BannerGainXFrenzyChargesWhenPlacedWithMaxResources);
                    if (endurance > 0) ChargesOf(player).Enqueue(new ChargeEvent.Grant(ChargeType.Endurance, endurance, "banner"));
                    if (frenzy > 0) ChargesOf(player).Enqueue(new ChargeEvent.Grant(ChargeType.Frenzy, frenzy, "banner"));
                }
                state.Valour = 0;
                ShowValour(player, state);
                AreaBanners.GetOrCreateValue(player.Instance)[id] = banner;
                player.Area.Buffs.Set(player.Id, new(PlacedBannerBuffRow, player.Id, skill, U68: Buff.Seconds(duration)));
                string art = BannerArtRoot + (row == WarBannerAuraRow ? "WarBannerPole.ao" : row == DreadBannerAuraRow
                    ? "DreadBannerPole.ao" : "ArmourEvasionBannerPole.ao");
                var visual = new EffectObject(at.X, at.Y, art);
                player.ProjectileObjects.Add(id);
                ProjectilesFor(player).Create(id, () => ReferenceEquals(state.Active, banner)
                    ? InstanceEntities.CreateObject(id, InstanceEntities.ObjectTypeHash(EffectObject.TypePath), visual.Blob())
                    : null, wake: true);
                StepBannerAuraLocked(player, banner, now);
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
            if (state.Active is { } banner)
            {
                if (!BannerReaches(player, banner, now)
                    || !GemSourceLifetimeCurrentLocked(player, banner.Skill, banner.Gem.Effect, banner.Source))
                    EndBannerLocked(player, state, banner);
                else
                {
                    StepBannerAuraLocked(player, banner, now);
                    StepBannerCorruptedBloodLocked(player, banner, now);
                }
            }
            if (state.Valour > 0 && (player.PlayerLife == 0 || !HasBannerSource(player)))
            {
                state.Valour = 0;
                ShowValour(player, state);
            }
        }
    }
}
