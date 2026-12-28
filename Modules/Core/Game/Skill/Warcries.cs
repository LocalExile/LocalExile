using System.Net.Sockets;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.Protocol.Login;
using GameServer.Core.World;

public static partial class Game
{
    // What every warcry does at its release besides its own effect, within its own radius around where it was used: the
    // client's warcry action (0x141abfb30) scans that radius for Chest objects and corpses when Deathrattle's stats are set.
    public const uint CorpseExplosionStat = Stat.NearbyCorpsesExplodeDealingPctMaximumLifePhysicalDamageOnWarcry,
        OpenChestsStat = Stat.OpenNearbyChestsOnWarcry,
        CorpseLootStat = Stat.CorpsesDropLootAgainOnWarcryChancePct;

    // Path of Building's EnemyExplode radius (skill("radius", 22)), grown by area of effect.
    const int CorpseExplosionRadius = 22;

    // shortcut: the generic gore burst (MiscAnimated SuicideExplodeNoGibs) at its own size; which art the client's warcry
    // wave (0x141abfea0) plays for an exploding corpse is not found yet. Upgrade once that consumer is traced.
    public const string CorpseExplosionAo = "Metadata/Effects/Spells/monsters_effects/gore_explode/gore_explosion_no_gibs.ao";
    const int CorpseExplosionArtMs = 2000;

    /// <summary>The client's warcry wave reaches a target within the warcry radius after distance / radius x 0.22 s
    /// (the wide scan at 0x141abfea0).</summary>
    internal const double WarcryWaveSeconds = 0.22;

    internal static double WarcryWaveDelay((int X, int Y) at, (int X, int Y) target, int radius) =>
        radius <= 0 ? 0 : Math.Clamp((double)Dist(at, target) / radius, 0, 1) * WarcryWaveSeconds;

    const ushort InspiringCryBuffRow = 399;


    public const ushort RallyingCryBuffRow = 1538, SeismicCryBuffRow = 1544, AncestralCryBuffRow = 1545,
        InfernalCryBuffRow = 1540, EnduringCryBuffRow = 1541, BattlemagesCryBuffRow = 1866, VengefulCryBuffRow = 2476;

    /// <summary>The BuffDefinitions row a warcry's own buff uses, or null when no buff is granted for it.</summary>
    public static ushort? WarcryBuffRow(string effectId) => effectId switch
    {
        "RallyingCry" => RallyingCryBuffRow,
        "SeismicCry" => SeismicCryBuffRow,
        "AncestralCry" => AncestralCryBuffRow,
        "InfernalCry" => InfernalCryBuffRow,
        "EnduringCry" => EnduringCryBuffRow,
        "BattlemagesCry" => BattlemagesCryBuffRow,
        VengefulCryEffect => VengefulCryBuffRow,
        _ => null,
    };

    /// <summary>Stats for buffs derived from the gem, in the order used by BuffDefinitions.
    /// Rallying Cry derives its damage separately from the main-hand weapon.</summary>
    public static (uint Key, int Value)[]? WarcryBuffStats(string effectId, int power, double buffEffect, Func<uint, int> own)
    {
        if (WarcryBuffRow(effectId) is null) return null;
        int capped = Math.Clamp(power, 0, effectId == "AncestralCry" ? 30 : 25);
        int steps5 = capped / 5, steps10 = capped / 10;
        int Scaled(int steps, int per) => (int)Math.Clamp(Math.Floor(steps * (double)per * buffEffect), 0, int.MaxValue);
        return effectId switch
        {
            "EnduringCry" =>
                [(Stat.LifeRegenerationRatePerMinutePct, Scaled(steps5, own(Stat.EnduringCryLifeRegenerationRatePerMinutePctPer5PowerUpToCap)))],
            "SeismicCry" =>
            [
                (Stat.ArmourPlusPctFinalFromSeismicCryBuff, Scaled(steps5, own(Stat.SeismicCryArmourPlusPctFinalPer5PowerUpToCap))),
                (Stat.StunThresholdPlusPct, Scaled(steps5, own(Stat.SeismicCryStunThresholdPlusPctPer5PowerUpToCap))),
            ],
            "AncestralCry" =>
            [
                (Stat.BaseResistAllElementsPct, Scaled(steps5, own(Stat.AncestralCryElementalResistPctPer5PowerUpToCap))),
                (Stat.AdditionalMaximumAllElementalResistancesPct, Scaled(steps10, own(Stat.AncestralCryMaximumElementalResistPctPer10PowerUpToCap))),
            ],
            "InfernalCry" =>
                [(Stat.PhysicalDamagePctToAddAsFire, Scaled(steps5, own(Stat.InfernalCryPhysicalDamagePctToAddAsFirePer5PowerUpToCap)))],
            "BattlemagesCry" =>
                [(Stat.AdditionalBaseCriticalStrikeChance, Scaled(steps5, own(Stat.DivineCryAdditionalBaseCriticalStrikeChancePer5PowerUpToCap)))],
            VengefulCryEffect =>
            [
                (Stat.BaseRageRegenerationPerMinute, Scaled(steps5, own(Stat.RageWarcryGainXRagePerMinutePer5MonsterPowerMax25Power))),
                (Stat.MaximumRage, Scaled(1, own(Stat.RageWarcryMaximumRagePlus))),
                (Stat.NoInherentRageLoss, 1),
                (Stat.AffectedByAWarcry, 1),
            ],
            _ => null,
        };
    }

    // BuffDefinitions lists all five minima first, followed by all five maxima.
    static readonly (DamageType Type, uint Min, uint Max)[] RallyingDamageStats =
    [
        (DamageType.Physical, Stat.AttackMinimumAddedPhysicalDamage, Stat.AttackMaximumAddedPhysicalDamage),
        (DamageType.Fire, Stat.AttackMinimumAddedFireDamage, Stat.AttackMaximumAddedFireDamage),
        (DamageType.Cold, Stat.AttackMinimumAddedColdDamage, Stat.AttackMaximumAddedColdDamage),
        (DamageType.Lightning, Stat.AttackMinimumAddedLightningDamage, Stat.AttackMaximumAddedLightningDamage),
        (DamageType.Chaos, Stat.AttackMinimumAddedChaosDamage, Stat.AttackMaximumAddedChaosDamage),
    ];

    static (uint Key, int Value)[] RallyingCryDamage(DamagePacket weapon, double fraction)
    {
        var values = new (uint, int)[2 * RallyingDamageStats.Length];
        for (int i = 0; i < RallyingDamageStats.Length; i++)
        {
            var (type, min, max) = RallyingDamageStats[i];
            var range = weapon[type];
            values[i] = (min, (int)Math.Clamp(Math.Floor(range.Min * fraction), 0, int.MaxValue));
            values[i + RallyingDamageStats.Length] = (max, (int)Math.Clamp(Math.Floor(range.Max * fraction), 0, int.MaxValue));
        }
        return values;
    }

    public const ushort BastionPrismplateBuffRow = 2609;
    public const ushort BastionInvulnerabilityBuffRow = 848;

    static bool IsBastionProtectionRow(ushort row) =>
        row is BastionPrismplateBuffRow or BastionInvulnerabilityBuffRow;

    public static void GrantBastionProtectionLocked(Player recipient, ActiveCompanion? companion, uint caster,
        bool invulnerable, double seconds, double now)
    {
        ushort row = invulnerable ? BastionInvulnerabilityBuffRow : BastionPrismplateBuffRow;
        (uint Key, int Value)[] stats = invulnerable
            ? [(Stat.BaseCannotBeDamaged, 1), (Stat.CannotDie, 1)]
            : [(Stat.ArmourPctAppliesToFireColdLightningDamage, 10)];
        var gift = new WarcryGrant(recipient.Area, row, caster, now + seconds, stats);
        if (companion is not null)
            ReceiveWarcry(recipient.Area, companion.EntityId, MinionWarcryGrants.GetOrCreateValue(companion.Monster), gift, now);
        else
        {
            ReceiveWarcry(recipient.Area, recipient.Id, WarcryGrants.GetOrCreateValue(recipient), gift, now);
            MarkPlayerStats(recipient, PlayerStatStep.Sources);
            UpdateWarcryStats(recipient);
        }
    }

    public static int BastionProtectionStat(GameArea area, SpawnedMonster recipient, ushort row, double now) =>
        MinionWarcryGrants.TryGetValue(recipient, out var grants)
            ? grants.Where(grant => grant.Area == area && grant.Row == row && grant.Until > now)
                .Select(grant => grant.Values[0].Value).DefaultIfEmpty().Max() : 0;

    sealed record WarcryGrant(GameArea Area, ushort Row, uint Source, double Until, (uint Key, int Value)[] Values, long Strength = 0)
    {
        public double ContinuousSince { get; init; }
    }
    static readonly Store<Player, List<WarcryGrant>> WarcryGrants = new();
    static readonly RuleTable<SpawnedMonster, List<WarcryGrant>> MinionWarcryGrants = new();

    sealed record WarningCallGrant(GameArea Area, int Armour, double Until);
    static readonly Store<Player, WarningCallGrant> WarningCallGrants = new();

    static void AddWarcryStats(Player player, Dictionary<uint, int> stats)
    {
        if (player.PlayerLife == 0) return;
        WarningCallGrants.TryGetValue(player, out var warning);
        WarcryGrants.TryGetValue(player, out var grants);
        if (warning is null && grants is null) return;
        var area = player.Area;
        double now = AreaTime(player);
        if (warning is not null && warning.Area == area && warning.Until > now)
        {
            uint key = Stat.PhysicalDamageReductionRatingPlusPct;
            stats[key] = ActorScale.Add(key, stats.GetValueOrDefault(key), warning.Armour);
            StatsChangeIn(warning.Until - now);
        }
        if (grants is null) return;
        AddWarcryStats(grants, area, now, stats, stats.GetValueOrDefault(Stat.BuffEffectOnSelfPlusPct));
        foreach (var grant in grants)
            if (grant.Row is VengefulCryBuffRow or EnduringCryBuffRow or InspiringCryBuffRow or BastionPrismplateBuffRow or BastionInvulnerabilityBuffRow && grant.Area == area && grant.Until > now)
                StatsChangeIn(grant.Until - now);
        AddEscalation(grants, area, now, stats);
    }

    static int ScaleReceivedBuff(int value, int effect) =>
        ActorScale.Saturate(value * Math.Max(0L, 100L + effect) / 100);

    static void AddWarcryStats(List<WarcryGrant> grants, GameArea area, double now, Dictionary<uint, int> stats, int receivedEffect = 0)
    {
        // One copy of a given buff applies. A weaker caster's unexpired grant takes over when the stronger ends.
        for (int i = 0; i < grants.Count; i++)
        {
            var grant = grants[i];
            if (grant.Until <= now || grant.Area != area) continue;
            for (int k = 0; k < grant.Values.Length; k++)
            {
                var (key, value) = grant.Values[k];
                bool strongest = true;
                for (int j = 0; j < grants.Count && strongest; j++)
                {
                    var other = grants[j];
                    if (j == i || other.Row != grant.Row || other.Area != area || other.Until <= now) continue;
                    long strength = grant.Row == RallyingCryBuffRow ? grant.Strength : value;
                    long competing = grant.Row == RallyingCryBuffRow ? other.Strength : other.Values[k].Value;
                    strongest = competing < strength || competing == strength && i < j;
                }
                if (strongest && value != 0)
                {
                    int applied = key is Stat.BaseCannotBeDamaged or Stat.CannotDie
                        ? value : ScaleReceivedBuff(value, receivedEffect);
                    stats[key] = ActorScale.Add(key, stats.GetValueOrDefault(key), applied);
                }
            }
        }
    }

    static void ReceiveWarcry(GameArea area, uint entity, List<WarcryGrant> grants, WarcryGrant gift, double now)
    {
        double since = now;
        if (!IsBastionProtectionRow(gift.Row))
            foreach (var grant in grants)
                if (grant.Area == area && grant.Until > now && !IsBastionProtectionRow(grant.Row))
                    since = Math.Min(since, grant.ContinuousSince);
        grants.RemoveAll(g => g.Until <= now || g.Row == gift.Row && g.Source == gift.Source);
        grants.Add(gift with { ContinuousSince = since });
        double seconds = gift.Until - now;
        if (gift.Row is VengefulCryBuffRow or InspiringCryBuffRow or BastionPrismplateBuffRow or BastionInvulnerabilityBuffRow)
        {
            area.Buffs.Set(entity, BuffRows.Spec(gift.Row, gift.Source,
                gift.Values.ToDictionary(v => v.Key, v => v.Value), seconds));
            return;
        }
        uint[]? values = gift.Row == RallyingCryBuffRow ? [.. gift.Values.Select(v => (uint)v.Value)] : null;
        area.Buffs.Set(entity, new Buff(gift.Row, gift.Source, Values: values, U68: Buff.Seconds(seconds)));
    }

    public static void GrantInspiringCryLocked(Player owner, uint source, IReadOnlyDictionary<uint, int> stats,
        (int X, int Y) at, int radius, double now, double duration)
    {
        if (duration <= 0) return;
        var gift = new WarcryGrant(owner.Area, InspiringCryBuffRow, source, now + duration,
            [(Stat.DamagePlusPct, stats.GetValueOrDefault(Stat.DamagePlusPct)),
             (Stat.BaseManaRegenerationRatePerMinute, stats.GetValueOrDefault(Stat.BaseManaRegenerationRatePerMinute))]);
        foreach (var recipient in (owner.Instance?.PlayersExcept(owner.Id) ?? []).Prepend(owner))
        {
            if (recipient.Area != owner.Area || recipient.Closed || recipient.LeavingArea || recipient.PlayerLife == 0
                || Dist(recipient.Walk.Position(now), at) > radius) continue;
            ReceiveWarcry(owner.Area, recipient.Id, WarcryGrants.GetOrCreateValue(recipient), gift, now);
            MarkPlayerStats(recipient, PlayerStatStep.Sources);
            UpdateWarcryStats(recipient);
        }
    }

    public static void GrantCompanionRallyingCryLocked(Player owner, uint sourceId, SpawnedMonster companion,
        DamagePacket weapon, IReadOnlyDictionary<uint, int> own, (int X, int Y) at, double now)
    {
        var actor = companion.Effects.Stats;
        int Get(uint key) => ActorScale.Add(key, actor.GetValueOrDefault(key), own.GetValueOrDefault(key));
        if (Get(Stat.WarcriesDoNotApplyBuffsToSelfOrAllies) != 0 || weapon.IsZero) return;
        int radius = SkillArea.Radius(45, Get, spell: false);
        double seconds = SkillDurationModifiers.Seconds(own.GetValueOrDefault(Stat.BaseSkillEffectDuration),
            actor.GetValueOrDefault, own.GetValueOrDefault);
        if (seconds <= 0 || radius <= 0) return;
        int players = (owner.Instance?.PlayersExcept(owner.Id) ?? []).Prepend(owner)
            .Count(ally => ally.Area == owner.Area && !ally.Closed && !ally.LeavingArea && ally.PlayerLife > 0
                && Dist(ally.Walk.Position(now), at) <= radius);
        int power = WarcryPowerAt(owner, at, radius, now, "RallyingCry", actor, players,
            NearbyRallyingTotems(owner, at, radius), own, excludeActor: sourceId);
        double buffEffect = Math.Max(0, 1 + (Get(Stat.WarcryBuffEffectPlusPct) + (double)Get(Stat.SkillBuffEffectPlusPct)
            + Get(Stat.RallyingCryBuffEffectPlusPct)) / 100);
        double fraction = Math.Clamp(power, 0, 30) / 5 * own.GetValueOrDefault(Stat.RallyingCryWeaponDamagePctForAlliesPer5MonsterPower)
            * buffEffect / 100d;
        if (fraction <= 0) return;
        var values = RallyingCryDamage(weapon, fraction);
        var gift = new WarcryGrant(owner.Area, RallyingCryBuffRow, sourceId, now + seconds, values, values.Sum(v => (long)v.Value));
        foreach (var recipient in (owner.Instance?.PlayersExcept(owner.Id) ?? []).Prepend(owner))
        {
            if (recipient.Area != owner.Area || recipient.Closed || recipient.LeavingArea || recipient.PlayerLife == 0
                || Dist(recipient.Walk.Position(now), at) > radius) continue;
            ReceiveWarcry(owner.Area, recipient.Id, WarcryGrants.GetOrCreateValue(recipient), gift, now);
            MarkPlayerStats(recipient, PlayerStatStep.Sources);
            UpdateWarcryStats(recipient);
        }
        double minionEffect = Math.Max(0, 1 + own.GetValueOrDefault(Stat.RallyingCryBuffEffectOnMinionsPlusPctFinal) / 100d);
        var minionValues = RallyingCryDamage(weapon, fraction * minionEffect);
        var ownMinionGift = gift with { Values = minionValues, Strength = minionValues.Sum(v => (long)v.Value) };
        foreach (var (id, ally) in owner.Area.MonstersNear(at, radius))
            if (id != sourceId && !ally.Hostile && !ally.Dead && ally.Life > 0
                && RallyingCryAlly(ally) && !RallyingCryMirage(ally) && Dist(ally.Walk.Position(now), at) <= radius)
                ReceiveWarcry(owner.Area, id, MinionWarcryGrants.GetOrCreateValue(ally),
                    ally.SummonerId == sourceId ? ownMinionGift : gift, now);
    }

    static WarcryGrant? ActiveSelfEnduringCry(Player player, double now) =>
        player.PlayerLife > 0 && WarcryGrants.TryGetValue(player, out var grants)
            ? grants.Find(g => g.Area == player.Area && g.Row == EnduringCryBuffRow
                && g.Source == player.Id && g.Until > now)
            : null;

    // The caster retains their own Enduring Cry through a transfer. A nearby ally's buff belongs to the area.
    static (double Remaining, int Regeneration, double Elapsed) CarryEnduringCry(Player player, double now) =>
        ActiveSelfEnduringCry(player, now) is { } grant
            ? (grant.Until - now, grant.Values[0].Value, Math.Clamp(now - grant.ContinuousSince, 0, 60)) : default;

    static void RestoreEnduringCry(Player player, double now, (double Remaining, int Regeneration, double Elapsed) carry)
    {
        if (carry.Remaining <= 0) return;
        var gift = new WarcryGrant(player.Area, EnduringCryBuffRow, player.Id, now + carry.Remaining,
            [(Stat.LifeRegenerationRatePerMinutePct, carry.Regeneration)]) { ContinuousSince = now - carry.Elapsed };
        WarcryGrants.GetOrCreateValue(player).Add(gift);
        MarkPlayerStats(player, PlayerStatStep.Sources);
    }

    static void PresentCarriedEnduringCry(Player player)
    {
        double now = AreaTime(player);
        if (ActiveSelfEnduringCry(player, now) is { } grant)
            player.Area.Buffs.Set(player.Id, new(grant.Row, grant.Source, U68: Buff.Seconds(grant.Until - now)));
    }

    static void UpdateWarcryStats(Player player)
    {
        RebuildPools(player);
        MarkPlayerStats(player, PlayerStatStep.Sources);
        PresentStats(player);
    }

    internal static void ExpireWarcryBuffs(Player player)
    {
        WarningCallGrants.TryGetValue(player, out var warning);
        WarcryGrants.TryGetValue(player, out var grants);
        if (warning is null && grants is null) return;
        double now = AreaTime(player);
        bool changed = warning is not null
            && (warning.Until <= now || warning.Area != player.Area || player.PlayerLife == 0)
            && WarningCallGrants.Remove(player);
        if (grants is null)
        {
            if (changed) UpdateWarcryStats(player);
            return;
        }
        for (int i = grants.Count - 1; i >= 0; i--)
        {
            var grant = grants[i];
            if (player.PlayerLife > 0 && grant.Until > now && grant.Area == player.Area) continue;
            if (grant.Area == player.Area)
            {
                player.Area.Buffs.Clear(player.Id, grant.Row, grant.Source);
                if (grant.Row == EnduringCryBuffRow) player.Frames.Area?.Life.Resend(player);
            }
            grants.RemoveAt(i);
            changed = true;
        }
        if (grants.Count == 0) WarcryGrants.Remove(player);
        if (changed) UpdateWarcryStats(player);
    }

    static void RemoveRallyingCryOnWeaponSwapLocked(Player player)
    {
        var area = player.Area;
        bool RemoveOutgoing(uint recipient, List<WarcryGrant> grants)
        {
            if (grants.RemoveAll(grant => grant.Area == area && grant.Row == RallyingCryBuffRow
                && grant.Source == player.Id) == 0) return false;
            area.Buffs.Clear(recipient, RallyingCryBuffRow, player.Id);
            return true;
        }
        foreach (var ally in player.Instance?.PlayersExcept(player.Id) ?? [])
            if (WarcryGrants.TryGetValue(ally, out var grants) && RemoveOutgoing(ally.Id, grants))
            {
                if (grants.Count == 0) WarcryGrants.Remove(ally);
                UpdateWarcryStats(ally);
            }
        foreach (var (id, monster) in area.Monsters)
            if (MinionWarcryGrants.TryGetValue(monster, out var grants) && RemoveOutgoing(id, grants)
                && grants.Count == 0)
                MinionWarcryGrants.Remove(monster);
    }

    static void AddEscalation(List<WarcryGrant> grants, GameArea area, double now, Dictionary<uint, int> stats)
    {
        int perSecond = stats.GetValueOrDefault(Stat.MeleeDamagePlusPctPerSecondOfWarcryAffectingYou);
        if (perSecond <= 0) return;
        double since = now, until = now;
        foreach (var grant in grants)
        {
            if (grant.Area != area || grant.Until <= now || IsBastionProtectionRow(grant.Row)) continue;
            since = Math.Min(since, grant.ContinuousSince);
            until = Math.Max(until, grant.Until);
        }
        if (until <= now) return;

        double elapsed = Math.Clamp(now - since, 0, 60);
        int seconds = (int)elapsed;
        int bonus = (int)Math.Min(60L, (long)perSecond * seconds);
        const uint meleeDamage = Stat.MeleeDamagePlusPct;
        if (bonus > 0)
            stats[meleeDamage] = ActorScale.Add(meleeDamage, stats.GetValueOrDefault(meleeDamage), bonus);
        StatsChangeIn(bonus < 60 ? Math.Min(until - now, seconds + 1 - elapsed) : until - now);
    }

    public static void ApplyWarcryBuffLocked(Player player, string effectId, IReadOnlyDictionary<uint, int> own,
        IReadOnlyDictionary<uint, int> playerStats, (int X, int Y) at, int radius, double now, double duration, double buffEffect) =>
        GrantWarcryBuffLocked(player, effectId, own, playerStats, at, radius, now, duration, buffEffect);

    internal static int GrantWarcryBuffLocked(Player player, string effectId, IReadOnlyDictionary<uint, int> own,
        IReadOnlyDictionary<uint, int> playerStats, (int X, int Y) at, int radius, double now, double duration, double buffEffect)
    {
        if (playerStats.GetValueOrDefault(Stat.WarcriesDoNotApplyBuffsToSelfOrAllies) != 0
            || own.GetValueOrDefault(Stat.WarcriesDoNotApplyBuffsToSelfOrAllies) != 0
            || WarcryBuffRow(effectId) is not ushort row || duration <= 0 && row != EnduringCryBuffRow) return 0;
        bool rallying = row == RallyingCryBuffRow;
        var nearbyPlayers = (player.Instance?.PlayersExcept(player.Id) ?? [])
            .Where(ally => ally.Area == player.Area && !ally.Closed && !ally.LeavingArea && ally.PlayerLife > 0
                && Dist(ally.Walk.Position(now), at) <= radius).ToArray();
        int nearbyTotems = rallying ? NearbyRallyingTotems(player, at, radius) : 0;
        int affectedAllies = rallying ? nearbyPlayers.Length + nearbyTotems + player.Area.Monsters.Values.Count(ally =>
            !ally.Hostile && !ally.Dead && ally.Life > 0 && RallyingCryAlly(ally) && Dist(ally.Walk.Position(now), at) <= radius) : 0;
        int power = WarcryPowerAt(player, at, radius, now, effectId, playerStats, nearbyPlayers.Length, nearbyTotems, own);
        bool givesSelf = playerStats.GetValueOrDefault(Stat.KeystoneCallToArms) == 0;
        if (row == EnduringCryBuffRow)
        {
            int per = own.GetValueOrDefault(Stat.EnduranceChargeGrantedPerXMonsterPowerDuringEnduranceWarcry);
            int charges = ActorScale.Saturate((long)(per > 0 ? power / per : 0)
                + playerStats.GetValueOrDefault(Stat.EnduringCryGrantsXAdditionalEnduranceCharges));
            if (charges > 0)
            {
                var grant = new ChargeEvent.Grant(ChargeType.Endurance, charges, $"Enduring Cry ({power} power)");
                if (givesSelf) ChargesOf(player).Enqueue(grant);
                foreach (var ally in nearbyPlayers) ChargesOf(ally).Enqueue(grant);
            }
            buffEffect += playerStats.GetValueOrDefault(Stat.EnduringCryBuffEffectPlusPct) / 100d;
        }
        if (duration <= 0) return 0;
        if (effectId == "BattlemagesCry") buffEffect += playerStats.GetValueOrDefault(Stat.BattlemagesCryBuffEffectPlusPct) / 100d;
        WarcryGrant gift;
        WarcryGrant? ownMinionGift = null;
        if (rallying)
        {
            if (WeaponIn(player, ActiveMainHand(player)) is not { LocalDamage: { } weapon }) return affectedAllies;
            double increased = (double)playerStats.GetValueOrDefault(Stat.RallyingCryBuffEffectPlusPct)
                + own.GetValueOrDefault(Stat.RallyingCryBuffEffectPlusPct);
            double fraction = Math.Clamp(power, 0, 30) / 5 * own.GetValueOrDefault(Stat.RallyingCryWeaponDamagePctForAlliesPer5MonsterPower)
                * Math.Max(0, buffEffect + increased / 100d) / 100d;
            if (fraction <= 0) return affectedAllies;
            var values = RallyingCryDamage(weapon, fraction);
            gift = new(player.Area, row, player.Id, now + duration, values, values.Sum(v => (long)v.Value));
            double minionEffect = Math.Max(0, 1 + own.GetValueOrDefault(Stat.RallyingCryBuffEffectOnMinionsPlusPctFinal) / 100d);
            var minionValues = RallyingCryDamage(weapon, fraction * minionEffect);
            ownMinionGift = gift with { Values = minionValues, Strength = minionValues.Sum(v => (long)v.Value) };
        }
        else
        {
            if (WarcryBuffStats(effectId, power, buffEffect, key => own.GetValueOrDefault(key)) is not { } stats) return 0;
            gift = new(player.Area, row, player.Id, now + duration, stats);
        }
        void GrantPlayer(Player recipient)
        {
            var stats = ReferenceEquals(recipient, player) ? playerStats : PlayerStatValues(recipient);
            double rate = RecipientEffectTime.Rate(1, stats.GetValueOrDefault);
            ReceiveWarcry(player.Area, recipient.Id, WarcryGrants.GetOrCreateValue(recipient),
                gift with { Until = now + duration / rate }, now);
            UpdateWarcryStats(recipient);
        }
        // Call to Arms suppresses the caster's own warcry buffs. Allies still get theirs.
        if (!rallying && givesSelf) GrantPlayer(player);
        foreach (var ally in nearbyPlayers) GrantPlayer(ally);
        if (row != VengefulCryBuffRow)
        {
            var ownMinions = ownMinionGift is null ? null : player.Minions.All.Select(m => m.Id).ToHashSet();
            foreach (var (id, ally) in player.Area.Monsters)
                if (!ally.Hostile && !ally.Dead && ally.Life > 0 && Dist(ally.Walk.Position(now), at) <= radius)
                {
                    if (rallying)
                    {
                        // A mirage uses its owner's stats. It counts as an ally, but cannot use the weapon-damage grant.
                        if (!RallyingCryAlly(ally) || RallyingCryMirage(ally)) continue;
                    }
                    ReceiveWarcry(player.Area, id, MinionWarcryGrants.GetOrCreateValue(ally),
                        ownMinions?.Contains(id) == true ? ownMinionGift! : gift, now);
                }
        }
        Console.WriteLine($"[gateway] {effectId}: warcry buff row {row} power={power} for {duration:0.###} s");
        return affectedAllies;
    }

    public static void GrantCompanionInfernalCryLocked(Player owner, SpawnedMonster companion,
        IReadOnlyDictionary<uint, int> own, (int X, int Y) at, int radius, double now)
    {
        var actor = companion.Effects.Stats;
        int Get(uint key) => ActorScale.Add(key, actor.GetValueOrDefault(key), own.GetValueOrDefault(key));
        if (Get(Stat.WarcriesDoNotApplyBuffsToSelfOrAllies) != 0) return;
        double seconds = SkillDurationModifiers.Seconds(own.GetValueOrDefault(Stat.BaseSkillEffectDuration),
            actor.GetValueOrDefault, own.GetValueOrDefault);
        if (seconds <= 0) return;
        double buffEffect = Math.Max(0, 1 + (Get(Stat.WarcryBuffEffectPlusPct) + (double)Get(Stat.SkillBuffEffectPlusPct)) / 100);
        int power = WarcryPowerAt(owner, at, radius, now, "InfernalCry", actor, 0, own: own);
        if (WarcryBuffStats("InfernalCry", power, buffEffect, own.GetValueOrDefault) is not { } values
            || values[0].Value <= 0) return;
        var gift = new WarcryGrant(owner.Area, InfernalCryBuffRow, companion.ObjectId, now + seconds, values);
        foreach (var recipient in (owner.Instance?.PlayersExcept(owner.Id) ?? []).Prepend(owner))
        {
            if (recipient.Area != owner.Area || recipient.Closed || recipient.LeavingArea || recipient.PlayerLife == 0
                || Dist(recipient.Walk.Position(now), at) > radius) continue;
            ReceiveWarcry(owner.Area, recipient.Id, WarcryGrants.GetOrCreateValue(recipient), gift, now);
            UpdateWarcryStats(recipient);
        }
    }

    static bool RallyingCryMirage(SpawnedMonster ally) =>
        ally.Variety?.Id.StartsWith("Metadata/Monsters/MirageWarrior/", StringComparison.Ordinal) == true;

    static bool RallyingCryAlly(SpawnedMonster ally) =>
        !ally.WorldHidden && (!ally.NonBlocking && ally.Variety?.PositionedBlocking != false || RallyingCryMirage(ally));

    internal static int RallyingCryNearbyAlliesLocked(Player player, (int X, int Y) at, int radius, double now) =>
        (player.Instance?.PlayersExcept(player.Id) ?? [])
            .Count(ally => ally.Area == player.Area && !ally.Closed && !ally.LeavingArea && ally.PlayerLife > 0
                && Dist(ally.Walk.Position(now), at) <= radius)
        + NearbyRallyingTotems(player, at, radius)
        + player.Area.Monsters.Values.Count(ally =>
            !ally.Hostile && !ally.Dead && ally.Life > 0 && RallyingCryAlly(ally) && Dist(ally.Walk.Position(now), at) <= radius);

    static int NearbyRallyingTotems(Player player, (int X, int Y) at, int radius)
    {
        int count = 0;
        foreach (var owner in (player.Instance?.PlayersExcept(player.Id) ?? []).Prepend(player))
        {
            if (owner.Area != player.Area || owner.Closed || owner.LeavingArea || owner.PlayerLife == 0) continue;
            double now = AreaTime(owner);
            foreach (var totem in owner.Totems.All)
                if (totem.Alive(now) && Dist(totem.At, at) <= radius) count++;
        }
        return count;
    }

    public static int WarcryPowerAt(Player player, (int X, int Y) at, int radius, double now, string effectId,
        IReadOnlyDictionary<uint, int> stats, int nearbyAllies, int nearbyTotems = 0,
        IReadOnlyDictionary<uint, int>? own = null, uint excludeActor = 0)
    {
        int Get(uint key) => own is null ? stats.GetValueOrDefault(key)
            : ActorScale.Saturate((long)stats.GetValueOrDefault(key) + own.GetValueOrDefault(key));
        if (Get(Stat.WarcriesHaveInfinitePower) != 0) return InfiniteWarcryPower;
        int minimum = Get(Stat.WarcriesHaveMinimum10Power) != 0 ? 10 : 0;
        minimum = Math.Max(minimum, effectId switch
        {
            "AncestralCry" => Get(Stat.AncestralCryMinimumPower),
            "SeismicCry" => Get(Stat.SeismicCryMinimumPower),
            _ => 0
        });
        bool rallying = effectId == "RallyingCry";
        long nearby = player.Area.Monsters.Values.Where(m => (excludeActor == 0 || m.ObjectId != excludeActor) && !m.Dead && m.Life > 0
            && (m.Hostile || rallying && RallyingCryAlly(m)) && Dist(m.Walk.Position(now), at) <= radius).Sum(m => (long)WarcryPower(m.Rarity));
        if (rallying) nearby += 5L * nearbyAllies + nearbyTotems;
        if (effectId == "GeneralsCry" || Get(Stat.WarcryGainMpFromCorpses) != 0)
            nearby += player.Area.Monsters.Values.Count(m => IsCorpse(m) && Dist(m.Walk.Position(now), at) <= radius);
        return Math.Max(minimum, ActorScale.Saturate(nearby * (100L + Get(Stat.WarcryMonsterPowerPlusPct)) / 100));
    }

    static void TriggerWarcryTrapsLocked(Player player, (int X, int Y) at, int radius, double now)
    {
        foreach (var trap in player.Placed.All.Values)
        {
            if (trap.Mine || now < trap.Armed || now < trap.TrapRearmAt || now >= trap.Until
                || !trap.Landed && now < trap.LandAt || now >= trap.DetonateAt) continue;
            if (trap.Own.GetValueOrDefault(Stat.TrapCanBeTriggeredByWarcries) != 0 && Dist(trap.At, at) <= radius)
                trap.DetonateAt = now;
        }
    }

    public static Task WarcryReleased(Player player, (int X, int Y) at, int radius, int epoch) =>
        WarcryReleased(player, at, radius, epoch, "");

    static async Task WarcryReleased(Player player,
        (int X, int Y) at, int radius, int epoch, string effectId, IReadOnlyDictionary<uint, int>? own = null)
    {
        List<Player>? onslaught = null;
        Dictionary<uint, int> stats;
        WeaponProfile weapons = default;
        using (ProjectileMutation(player, advance: false))
        {
            if (!player.ProjectileActive(epoch) || player.PlayerLife == 0) return;
            double now = ProjectileWorldTime(player);
            player.RecentEvents.RecordAmount(StatConditions.UsedWarcry, now);
            TriggerEarthshatterSpikesLocked(player, at, radius, now);
            TriggerWarcryTrapsLocked(player, at, radius, now);
            stats = AreaPlayerStats(player);
            if (stats.GetValueOrDefault(CorpseExplosionStat) > 0)
                weapons = WeaponProfileFor(player, activeSet: true);
            OnWarcryReleasedLocked(player, at, radius, now, effectId, stats);
            GainValourLocked(player, stats, stats.GetValueOrDefault(Stat.BannerGainXResourcesOnWarcry));
            GrantWarcryMasteryRageLocked(player, at, radius, now, effectId, stats);
            // Warcry2 Mastery: "Recover 15% of Life when you use a Warcry".
            if (stats.GetValueOrDefault(Stat.RestoreLifeOnWarcryPct) is int restoreLifePct and > 0
                && !LifeRecovery.NonLeechBlocked(key => stats.GetValueOrDefault(key)))
            {
                var leech = LeechOf(player);
                uint before = player.PlayerLife;
                player.PlayerLife = PetrifiedBlood.RecoverLife(player, before,
                    player.PlayerMaxLife * (double)restoreLifePct / 100d, ref leech.LifeInstantCarry, minimum: 1);
                if (player.PlayerLife != before)
                {
                    leech.InstantLifeChanged = true;
                    player.Frames.Area?.Life.Resend(player);
                }
            }
            int ashMs = stats.GetValueOrDefault(Stat.WarcriesApplyCoverInAshForXMs);
            bool debilitate = stats.GetValueOrDefault(Stat.WarcriesDebilitateEnemiesFor1Second) != 0;
            if (ashMs > 0 || debilitate)
                foreach (var (id, enemy) in player.Area.MonstersNear(at, radius))
                {
                    if (!enemy.Hostile || enemy.Dead || enemy.Life == 0 || enemy.Invulnerable
                        || Dist(enemy.Walk.Position(now), at) > radius) continue;
                    if (debilitate) ApplyDebilitateLocked(player, id, enemy, now, 1);
                    double until = now + ashMs / 1000d / enemy.RecipientDebuffRate;
                    if (ashMs <= 0 || enemy.CoveredInAshUntil >= until) continue;
                    CoverInAshLocked(enemy, now, until);
                    enemy.PresentationChanged?.Invoke();
                }
            if (stats.GetValueOrDefault(Stat.WarcryPhysicalDamageReductionRatingPlusPctPer5PowerFor8Seconds) is int armour and > 0)
            {
                int allies = effectId == "RallyingCry" ? (player.Instance?.PlayersExcept(player.Id) ?? [])
                    .Count(ally => !ally.LeavingArea && ally.PlayerLife > 0 && Dist(ally.Walk.Position(now), at) <= radius) : 0;
                int totems = effectId == "RallyingCry" ? NearbyRallyingTotems(player, at, radius) : 0;
                int power = WarcryPowerAt(player, at, radius, now, effectId, stats, allies, totems);
                int increase = (int)Math.Min(100L, (long)(power / 5) * armour);
                if (increase > 0)
                {
                    WarningCallGrants.AddOrUpdate(player, new(player.Area, increase, now + 8));
                    UpdateWarcryStats(player);
                }
            }
            if (stats.GetValueOrDefault(Stat.ArcaneSurgeToYouAndAlliesOnWarcryWithEffectPlusPctPer5PowerUpTo50Pct)
                is > 0 and var surgePerPower)
                GrantWarcryArcaneSurgeLocked(player, at, radius, now, effectId, stats, own, surgePerPower);
            bool givesAlliesOnslaught = stats.GetValueOrDefault(Stat.YouAndNearbyAllysGainOnslaughtFor4SecondsOnWarcry) != 0;
            const double nearbyOnslaught = 4;
            double personalOnslaught = Math.Max(givesAlliesOnslaught ? nearbyOnslaught : 0,
                stats.GetValueOrDefault(Stat.GainOnslaughtMsOnUsingAWarcry) / 1000d);
            if (personalOnslaught > 0 && KillOnslaughtOf(player).Gain(now, personalOnslaught)
                && Marked(player, PlayerStatStep.Onslaught))
                (onslaught ??= []).Add(player);
            if (givesAlliesOnslaught)
            {
                foreach (var owner in (player.Instance?.PlayersExcept(player.Id) ?? []).Prepend(player))
                {
                    if (owner.Closed || owner.LeavingArea || owner.PlayerLife == 0) continue;
                    if (!ReferenceEquals(owner, player) && Dist(owner.Walk.Position(now), at) <= radius
                        && KillOnslaughtOf(owner).Gain(now, nearbyOnslaught) && Marked(owner, PlayerStatStep.Onslaught))
                        (onslaught ??= []).Add(owner);
                    if (owner.Companion is { IsPermanent: true } companion && CompanionAliveInArea(owner, companion)
                        && Dist(companion.Monster.Walk.Position(now), at) <= radius)
                        companion.WarcryOnslaughtUntil = Math.Max(companion.WarcryOnslaughtUntil, now + nearbyOnslaught);
                    foreach (var fighter in owner.Summons.Fighters.Values.Concat(owner.Golems.All.Values))
                        if (!fighter.Monster.Hostile && !fighter.Monster.Dead && fighter.Monster.Life > 0
                            && Dist(fighter.Monster.Walk.Position(now), at) <= radius && GolemCurrent(owner, fighter))
                            GainMinionOnslaughtLocked(owner, fighter, now, nearbyOnslaught);
                }
            }
            // Resolve power and nearby debuffs at release positions before displacing their targets.
            if (stats.GetValueOrDefault(Stat.WarcriesKnockBackEnemies) != 0
                || own?.GetValueOrDefault(Stat.WarcriesKnockBackEnemies) > 0)
            {
                // The stat specifies a smaller area without a separate radius. Use the inner half of the scaled cry.
                int inner = radius / 2;
                var random = AreaRng(player);
                foreach (var (id, monster) in player.Area.MonstersNear(at, inner))
                {
                    if (monster.WorldHidden || monster.Invulnerable || monster.OwnerId is not null
                        || Dist(monster.Walk.Position(now), at) > inner) continue;
                    // Seismic Cry can move the target farther than the grid's walk slack in this frame.
                    if (KnockbackOnHitLocked(player, monster, stats, own, now, random, origin: at,
                            guaranteed: true, presentNativeHit: false))
                        player.Area.Grid.Set(new(id), monster.Walk.Position(now), monster.StopRange);
                }
            }
        }
        if (onslaught is not null)
            foreach (var recipient in onslaught) await SendKillOnslaught(recipient);
        int Get(uint key) => stats.GetValueOrDefault(key);
        // "Removes Bleeding when you use a Warcry": the bleed owner a flask's bleed suffix also clears, with no protection.
        if (Get(Stat.RemoveBleedingOnWarcry) != 0) player.IncomingAilments.RemoveOrProtectBleeding(AreaTime(player), 0);
        // Warcry5 Mastery: "Remove all Damaging Ailments when you Warcry" (Bleeding, Poison and Ignite).
        if (Get(Stat.RemoveAllDamagingAilmentsOnWarcry) != 0)
        {
            double ailmentNow = AreaTime(player);
            player.IncomingAilments.RemoveOrProtectBleeding(ailmentNow, 0);
            player.IncomingAilments.RemoveOrProtectPoison(ailmentNow, 0);
            player.ElementalAilments.RemoveOrProtectIgnite(ailmentNow, 0);
        }
        double releasedAt = AreaTime(player);
        if (Get(CorpseExplosionStat) is int percent and > 0)
            await ExplodeCorpses(player, at, radius, epoch, percent, stats, own, weapons);
        bool current;
        current = player.ProjectileActive(epoch) && player.PlayerLife > 0;
        if (current && Get(OpenChestsStat) != 0) await OpenChestsInRadius(player, at, radius);
        if (current && Get(CorpseLootStat) is int lootChance and > 0)
            await DropCorpseLoot(player, at, radius, epoch, lootChance, releasedAt);
    }

    static void GrantWarcryArcaneSurgeLocked(Player player, (int X, int Y) at, int radius, double now, string effectId,
        IReadOnlyDictionary<uint, int> stats, IReadOnlyDictionary<uint, int>? own, int effectPerPower)
    {
        var owners = AreaPlayers(player).Where(ally => ally.Area == player.Area
            && !ally.Closed && !ally.LeavingArea && ally.PlayerLife > 0).ToArray();
        int allies = owners.Count(ally => !ReferenceEquals(ally, player) && Dist(ally.Walk.Position(now), at) <= radius);
        int totems = effectId == "RallyingCry" ? NearbyRallyingTotems(player, at, radius) : 0;
        int power = WarcryPowerAt(player, at, radius, now, effectId, stats, allies, totems, own);
        int effect = 100 + (int)Math.Min(50L, (long)(power / 5) * effectPerPower);
        int castSpeed = ArcaneSurgeCastSpeed * effect / 100;
        int manaRegen = ArcaneSurgeManaRegen * effect / 100;
        foreach (var owner in owners)
        {
            if (ReferenceEquals(owner, player) || Dist(owner.Walk.Position(now), at) <= radius)
                GainArcaneSurgeLocked(owner, now, ArcaneSurgeDurationMs, castSpeed, manaRegen);
            foreach (var totem in owner.Totems.All)
                if (totem.Alive(now) && Dist(totem.At, at) <= radius)
                    GrantAllyArcaneSurgeLocked(player, totem, totem.Id, now, castSpeed, manaRegen, owner);
        }
        foreach (var (id, ally) in player.Area.MonstersNear(at, radius))
            if (!ally.Hostile && !ally.Dead && ally.Life > 0 && !ally.WorldHidden && !RallyingCryMirage(ally)
                && Dist(ally.Walk.Position(now), at) <= radius)
                GrantAllyArcaneSurgeLocked(player, ally, id, now, castSpeed, manaRegen);
    }

    // Howl of the Wolf: each corpse within the warcry's radius drops its loot again with that chance, after the
    // client's wave reaches it (distance / radius x 0.22 s, the warcry scan at 0x141abfea0), like the explosion.
    // The corpse stays usable (its explosion, consumption or removal is another effect's). The flag is set when the
    // wave reaches the corpse: a corpse consumed on the way drops nothing, and of overlapping cries only the first
    // to arrive rolls.
    static async Task DropCorpseLoot(Player player,
        (int X, int Y) at, int radius, int epoch, int chance, double releasedAt)
    {
        var area = player.Area;
        var corpses = new List<(uint Id, SpawnedMonster Monster, (int X, int Y) Centre, double Delay)>();
        using (ProjectileMutation(player))
        {
            if (player.Closed || player.LeavingArea || !player.ProjectileActive(epoch) || player.PlayerLife == 0) return;
            double now = ProjectileWorldTime(player);
            foreach (var (id, m) in area.Monsters)
            {
                if (!IsCorpse(m) || m.CorpseLooted || m.NoRewards) continue;
                var centre = m.Walk.Position(now);
                if (Dist(centre, at) <= radius)
                    corpses.Add((id, m, centre, WarcryWaveDelay(at, centre, radius)));
            }
        }
        Console.WriteLine($"[gateway] warcry corpse loot: {corpses.Count} new corpse(s) within {radius} cells, {Math.Min(100, chance)}% each");
        foreach (var (id, monster, corpseAt, delay) in corpses.OrderBy(c => c.Delay))
        {
            double wait = releasedAt + delay - AreaTime(player);
            if (wait > 0) await AreaDelay(player, wait);
            if (!CurrentGameWork || player.Closed || player.LeavingArea || !player.ProjectileActive(epoch)
                || player.PlayerLife == 0 || !ReferenceEquals(player.Area, area)) return;
            bool claimed;
            using (ProjectileMutation(player))
            {
                claimed = ReferenceEquals(area.Monsters.GetValueOrDefault(id), monster)
                    && IsCorpse(monster) && !monster.CorpseLooted;
                // One reroll per corpse, at the wave's arrival: a later warcry sees the flag, so the same corpses cannot be farmed.
                if (claimed) monster.CorpseLooted = true;
            }
            if (claimed && AreaRng(player).Next(100) < Math.Min(100, chance))
                await DropLoot(player, monster, corpseAt);
        }
    }

    // A corpse the engine has: a hostile monster killed in this area visit whose Life type allows corpse use, not yet consumed.
    // A dead summon owns its body for a while (the death clip), and owned actors are no corpses (MonsterLifeData.IsUsableAsCorpse);
    // the rampage and Raise Zombie both agree only hostile bodies are corpses.
    static bool IsCorpse(SpawnedMonster m) =>
        m.Hostile && m.Dead && m.Life == 0 && !m.CorpseConsumed && CorpseTypeAllowsUse(m);

    // Only the base damage input varies between corpses and targets. Trace one point of it through the shared
    // hit resolver, alongside the caster's fixed global added damage. The packet retains its physical share
    // through conversion and pending chaos gains, and fractions survive until each target rolls the hit. Other
    // base types (Infernal Cry's fire explosion) resolve their complete raw packet through the same shared
    // added-damage and resolver path; physical-base explosions keep the one-resolve reuse.
    internal sealed class WarcryCorpseDamage
    {
        readonly Func<uint, int> get;
        readonly DamageConversion conversion;
        readonly DamagePacket added, hit;
        readonly (uint Id, int Value)[]? supports;
        readonly bool reusePhysical;

        internal WarcryCorpseDamage(Func<uint, int> get, DamageConversion conversion)
            : this(get, conversion, null, reusePhysicalOrigin: true) { }

        internal WarcryCorpseDamage(Func<uint, int> get, DamageConversion conversion,
            IEnumerable<(uint Id, int Value)>? supportModifiers, bool reusePhysicalOrigin)
        {
            this.get = get;
            this.conversion = conversion;
            supports = supportModifiers?.ToArray();
            reusePhysical = reusePhysicalOrigin;
            added = DamageStats.AddGlobalBaseDamage(DamagePacket.Empty, get);
            if (!reusePhysicalOrigin)
            {
                hit = DamagePacket.Empty;
                return;
            }
            var unit = added.Select((type, range) => type == DamageType.Physical ? new(1, 1) : range);
            hit = PlayerHitDamage.Resolve(unit, get, conversion, spell: false, area: true, secondary: true,
                supportModifiers: supports, trackPhysicalOrigin: true);
        }

        internal DamagePacket Raw(DamageType type, DamageRange range) => added.Add(type, range);

        internal DamagePacket Resolve(DamagePacket raw) =>
            PlayerHitDamage.Resolve(raw, get, conversion, spell: false, area: true, secondary: true,
                supportModifiers: supports);

        internal DamagePacket Hit(DamageType type, DamageRange range) =>
            reusePhysical && type == DamageType.Physical
                ? hit.ScalePhysicalOrigin(added[DamageType.Physical].Add(range))
                : Resolve(Raw(type, range));

        internal DamagePacket Hit(DamageRange physical) => Hit(DamageType.Physical, physical);
    }

    static DamageRange CorpsePhysicalDamage(uint life, int percent)
    {
        double damage = Math.Max(0, life * (double)percent / 100);
        return new(damage, damage);
    }

    public static DamagePacket CorpseExplosionHit(uint corpseMaxLife, int percent, Func<uint, int> get, DamageConversion conversion) =>
        new WarcryCorpseDamage(get, conversion).Hit(CorpsePhysicalDamage(corpseMaxLife, percent));

    // Deathrattle consumes nearby corpses and deals secondary area hits centred on each corpse. The client's
    // warcry scan reaches each corpse after distance / radius * 0.22 s, so the explosions follow that wave order.
    static async Task ExplodeCorpses(Player player,
        (int X, int Y) at, int radius, int epoch, int percent, IReadOnlyDictionary<uint, int> stats,
        IReadOnlyDictionary<uint, int>? own, WeaponProfile weapons)
    {
        int Get(uint key) => stats.GetValueOrDefault(key);
        int blast = SkillArea.Radius(CorpseExplosionRadius, Get, spell: false);
        var conversion = DamageStats.Conversion(stats, Stats, attack: null);
        var rolls = CorpseExplosionRolls(stats);
        int baseCritMultiplier = CriticalHitMultiplier(DamageModel.BaseCriticalStrikeMultiplier
            + GlobalCriticalMultiplierBonus(weapons, Get), stats, null);
        var leech = SecondaryHitLeechSources(stats);
        var blind = BlindHitInput.CaptureSecondary(stats);
        var source = new WarcryCorpseDamage(Get, conversion);
        bool canPoison = CanPoisonWithSecondaryExplosion(Get);
        var penetration = Penetration.Of(stats, Stats, attack: false);
        int cannotPenetrate = Get(Stat.CannotPenetrateOrIgnoreElementalResistances);
        bool lowestElemental = Get(Stat.ElementalDamageResistedByLowestElementalResistance) != 0;
        int witherElementalPerStack = Get(Stat.EnemiesWitheredByYouTakePlusPctIncreasedElementalDamageFromYourHits);
        var area = player.Area;
        var pending = new List<(uint Id, SpawnedMonster Corpse, (int X, int Y) Centre, double Delay)>();
        double releasedAt = AreaTime(player);
        using (ProjectileMutation(player))
        {
            if (player.Closed || player.LeavingArea || !player.ProjectileActive(epoch) || player.PlayerLife == 0) return;
            double now = ProjectileWorldTime(player);
            foreach (var (id, corpse) in area.Monsters.Where(e => IsCorpse(e.Value) && Dist(e.Value.Walk.Position(now), at) <= radius).ToList())
            {
                var centre = corpse.Walk.Position(now);
                pending.Add((id, corpse, centre, WarcryWaveDelay(at, centre, radius)));
            }
        }
        foreach (var (id, corpse, centre, delay) in pending.OrderBy(c => c.Delay))
        {
            double wait = releasedAt + delay - AreaTime(player);
            if (wait > 0) await AreaDelay(player, wait);
            if (player.Closed || player.LeavingArea || !player.ProjectileActive(epoch) || player.PlayerLife == 0
                || !ReferenceEquals(player.Area, area)) return;
            var hits = new List<(uint Id, SpawnedMonster M, MonsterHit Hit, int Damage, StunHit? Stun, bool Critical, SpawnedMonster.NativeKnockback? Knockback)>();
            using (ProjectileMutation(player))
            {
                if (!ReferenceEquals(player.Area.Monsters.GetValueOrDefault(id), corpse) || !IsCorpse(corpse)) continue;
                // Gone for the client (0x2bd below), so gone here too: a later removal (a projectile kill's) must not send it again.
                double now = ProjectileWorldTime(player);
                corpse.CorpseConsumed = true;
                NoteCorpseConsumedLocked(player, corpse);
                player.RecentEvents.Record(StatConditions.ConsumedCorpse, now);
                area.Monsters.Remove(id);
                var physical = CorpsePhysicalDamage(corpse.MaxLife, percent);
                var raw = source.Raw(DamageType.Physical, physical);
                DamagePacket? hit = null;
                MonsterPoisons.Settings? poison = null;
                MonsterIgnites.Settings? ignite = null;
                var centreNow = corpse.Walk.Position(now);
                var addedType = AddedDamageTarget(Get) ?? DamageType.Physical;
                foreach (var (targetId, m) in area.MonstersNear(centreNow, blast).Where(e => e.Value.Hostile && !e.Value.Dead && e.Value.Life > 0
                    && Dist(e.Value.Walk.Position(now), centreNow) <= blast).ToList())
                {
                    var rng = AreaRng(player);
                    var added = PoachersAddedPhysical(m, now);
                    var rawOnTarget = added.IsZero ? raw : raw.Add(addedType, added.Normalized.NonNegative);
                    var contact = added.IsZero ? hit ??= source.Hit(physical)
                        : addedType == DamageType.Physical ? source.Hit(physical.Add(added.Normalized.NonNegative))
                        : source.Resolve(rawOnTarget);
                    // Deathrattle is an ascendancy non-skill corpse explosion: warcry skill/support stats do not apply.
                    bool critical = RollSecondaryExplosionCritical(player, targetId, m, stats, null, 0, now, capturedWeapons: weapons);
                    contact = RollSecondaryExplosionDamage(rolls, contact, m, critical, now, rng, stats, null);
                    bool invert = rolls.InvertsResistance(rng);
                    var resisted = MitigateMonsterHit(m, contact, now, PenetrationAgainst(player, targetId, now, penetration),
                        cannotPenetrate, lowestElemental, invertElemental: invert);
                    int witheredElemental = WitheredElementalHitTaken(m, player.Id, now, witherElementalPerStack);
                    int damage = MonsterTakesMitigated(m, resisted, false, now, random: rng, additionalElementalTakenPct: witheredElemental, secondary: true);
                    int criticalMultiplier = 100;
                    if (critical)
                    {
                        criticalMultiplier = CriticalMultiplierOn(m, baseCritMultiplier, now, stats, null, player);
                        damage = DamageModel.CriticalDamage(damage, criticalMultiplier);
                    }
                    var taken = new HitTakenRules(0, witheredElemental, false, Secondary: true);
                    int chaosDamage = MonsterHitChaosDamage(m, resisted, false, now, damage, taken);
                    void LeechFromExplosion() => LeechOnHitTargetLocked(player, m,
                        MonsterTakenComponents(m, resisted, spell: false, now, taken), damage, leech!, targetId, critical: critical);
                    var rolledStun = SecondaryExplosionStun(player, -1, m, damage, resisted, critical, stats, null, true);
                    var cull = StunCullsLocked(ref rolledStun, Cull.Of(stats, null, critical, spell: false, weaponHit: false),
                        m, stats, null, now, rng);
                    if (ApplyTypedMonsterHitLocked(player, m, damage, chaosDamage, playerStats: stats, cull: cull, critical: critical,
                        onAccepted: leech is null ? null : LeechFromExplosion, breakdown: resisted) is not { } applied) continue;
                    StunHit? stun = damage > 0 ? rolledStun : null;
                    // A killing hit inflicts its ailments too (AilmentsOnHitLocked handles the corpse).
                    if (damage > 0)
                    {
                        var poisonOnTarget = default(MonsterPoisons.Settings);
                        if (canPoison)
                            poisonOnTarget = added.IsZero
                                ? poison ??= SecondaryExplosionPoison(player, raw, conversion, Get)
                                : SecondaryExplosionPoison(player, rawOnTarget, conversion, Get);
                        var igniteOnTarget = added.IsZero
                            ? ignite ??= SecondaryExplosionIgniteSettings(player, raw, conversion, Get, stats, null)
                            : SecondaryExplosionIgniteSettings(player, rawOnTarget, conversion, Get, stats, null);
                        ApplySecondaryExplosionOnHitLocked(player, targetId, m, resisted, critical, criticalMultiplier,
                            stats, null, -1, true, centreNow, now, rng, poisonOnTarget, blind);
                        SecondaryExplosionIgnite(player, targetId, m, igniteOnTarget, contact, critical, now, stats, null, true);
                    }
                    if (applied.StageStarts)
                    {
                        CommitBossStage(player, targetId, m, now);
                        applied = applied with { StageStarts = false };
                    }
                    var knockback = TakeNativeKnockbackLocked(m);
                    hits.Add((targetId, m, applied, damage, stun, critical, knockback));
                }
            }
            uint effect = player.TakeObjectId();
            await SendWorldCreate(player, effect, () => InstanceEntities.CreateObject(effect, InstanceEntities.ObjectTypeHash(EffectObject.TypePath),
                new EffectObject(centre.X, centre.Y, CorpseExplosionAo).Blob()),
                    $"0x02bb create effect 0x{effect:x} {CorpseExplosionAo} at ({centre.X}, {centre.Y})", wake: true, awaitBirth: false);
            RemoveSharedEffectAfter(player, area, player.Instance, epoch, effect, CorpseExplosionArtMs / 1000.0);
            if (!corpse.CreatedAsCorpse)
                await Game.SendWorldRemoval(player, id, $"0x02bd corpse 0x{id:x} ({corpse.Label}) explodes (Deathrattle)");
            var deaths = new List<(uint Id, SpawnedMonster M)>();
            foreach (var (targetId, m, hit, damage, stunHit, critical, knockback) in hits)
                await NotifyMonsterHit(player, targetId, m, hit, damage, "a corpse explosion", deaths: deaths,
                    stun: stunHit, critical: critical, knockback: knockback);
            foreach (var (deathId, m) in deaths) await MonsterKilled(player, deathId, m);
        }
    }

    // Deathrattle: the warcry opens the chests within its radius, those the engine has (the quest chests, the QuestObjects
    // module's).
    static Task OpenChestsInRadius(Player player, (int X, int Y) at, int radius) => GameEvents.RunChestsOpened(player, at, radius);
}
