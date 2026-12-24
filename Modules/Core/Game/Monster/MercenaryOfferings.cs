public static partial class Game
{
    internal const int MercenaryBoneOffering = 3300, MercenaryFleshOffering = 3290;
    // The other Offering grants a monster variety holds (GrantedEffects). Flesh: Fairgraves, the side area bosses,
    // Congealed Blood, Fleshrend. Spirit: the map necromancer, Echo of Doedre, the Gemling Corpsemage. Bone: Pallias.
    const int FairgravesFleshOffering = 3293, SideAreaFleshOffering = 3294, BloodElementalFleshOffering = 3295,
        FleshrendFleshOffering = 3296, PerandusBoneOffering = 3305,
        NecromancerSpiritOffering = 5891, ProphecySpiritOffering = 5892, GemlingSpiritOffering = 5893;
    const string MercenaryOfferingStatKey = "mercenary_offering";

    sealed record MercenaryOffering(SpawnedMonster Caster, ushort BuffRow, double Until, IReadOnlyDictionary<uint, int> Stats)
    {
        public readonly Dictionary<uint, SpawnedMonster> Recipients = [];
    }

    static readonly RuleTable<GameArea, Dictionary<uint, MercenaryOffering>> MercenaryOfferings = new();

    static bool IsBoneOffering(int? effect) => effect is MercenaryBoneOffering or PerandusBoneOffering;

    static bool IsFleshOffering(int? effect) => effect is MercenaryFleshOffering or FairgravesFleshOffering
        or SideAreaFleshOffering or BloodElementalFleshOffering or FleshrendFleshOffering;

    static bool IsSpiritOffering(int? effect) =>
        effect is NecromancerSpiritOffering or ProphecySpiritOffering or GemlingSpiritOffering;

    internal static bool IsNonPlayerOffering(int? effect) =>
        IsBoneOffering(effect) || IsFleshOffering(effect) || IsSpiritOffering(effect);

    internal static ushort NonPlayerOfferingBuffRow(int effect) =>
        IsBoneOffering(effect) ? (ushort)296 : IsSpiritOffering(effect) ? (ushort)663 : (ushort)295;

    internal static bool MercenaryOfferingCorpse(SpawnedMonster corpse) =>
        corpse.Dead && corpse.Life == 0 && corpse.Hostile && corpse.OwnerId is null && !corpse.CorpseConsumed
        && !corpse.Ailments.Shattered && CorpseTypeAllowsUse(corpse, minionSkill: true);

    static bool MercenaryOfferingMinion(SpawnedMonster minion, uint owner) =>
        minion.SummonerId == owner && minion.Hostile && !minion.Dead && minion.Life > 0
        && minion.Effects[Stat.IsTotem] == 0 && minion.Attack is not { Proxy: true }
        && minion.Variety?.Row is not (MercenaryChillingSkitterbot or MercenaryShockingSkitterbot);

    internal static bool MercenaryOfferingHasSummons(GameArea area, uint owner, bool cached)
    {
        if (!cached) area.SyncLivingMonsters();
        return area.LivingSummons.Any(entry => MercenaryOfferingMinion(entry.Monster, owner));
    }

    internal static void GrantMercenaryOffering(GameArea area, uint owner, SpawnedMonster caster,
        int effect, MonsterSkillUse use, int count, double now)
    {
        int Get(uint key) => use.Stats.GetValueOrDefault(key);
        int durationMs = Get(Stat.BaseSkillEffectDuration) + (count - 1) * Get(Stat.OfferingSkillEffectDurationPerCorpse);
        var effects = caster.Effects;
        bool bone = IsBoneOffering(effect), spirit = IsSpiritOffering(effect);
        int Own(uint boneStat, uint fleshStat, uint spiritStat) =>
            effects[spirit ? spiritStat : bone ? boneStat : fleshStat];
        double seconds = SkillDurationModifiers.Seconds(durationMs,
            key => effects[key] + (key == Stat.SkillEffectDurationPlusPct
                ? effects[Stat.OfferingDurationPlusPct]
                    + Own(Stat.BoneOfferingDurationPlusPct, Stat.FleshOfferingDurationPlusPct,
                        Stat.SpiritOfferingDurationPlusPct)
                : 0), Get);
        if (seconds <= 0) return;
        int increase = effects[Stat.OfferingSpellsEffectPlusPct]
            + Own(Stat.BoneOfferingEffectPlusPct, Stat.FleshOfferingEffectPlusPct, Stat.SpiritOfferingEffectPlusPct)
            + Get(Stat.OfferingSpellsEffectPlusPct);
        double scale = Math.Max(0, 1 + increase / 100d);
        int Scaled(uint key, int bonus = 0) =>
            ActorScale.Saturate((long)Math.Floor((Get(key) + bonus) * scale));
        var stats = spirit
            ? new Dictionary<uint, int>
            {
                [Stat.CriticalStrikeChancePlusPct] = Scaled(Stat.SpiritOfferingCriticalStrikeChancePlusPct),
                [Stat.BaseCriticalStrikeMultiplierPlus] = Scaled(Stat.SpiritOfferingCriticalStrikeMultiplierPlus),
            }
            : bone
            ? new Dictionary<uint, int>
            {
                [Stat.MonsterBaseBlockPct] = Scaled(Stat.MonsterBaseBlockPct, effects[Stat.BoneOfferingBlockChancePlusPct]),
                [Stat.BaseSpellBlockPct] = Scaled(Stat.BaseSpellBlockPct),
                [Stat.LifeRegenerationRatePerMinutePctIfBlockedRecently] =
                    Scaled(Stat.MinionLifeRegenerationRatePerMinutePctIfBlockedRecently),
            }
            : new Dictionary<uint, int>
            {
                [Stat.AttackSpeedPlusPct] = Scaled(Stat.AttackSpeedPlusPctGrantedFromSkill,
                    effects[Stat.FleshOfferingAttackSpeedPlusPct]),
                [Stat.BaseCastSpeedPlusPct] = Scaled(Stat.CastSpeedPlusPctGrantedFromSkill),
                [Stat.BaseMovementVelocityPlusPct] = Scaled(Stat.BaseMovementVelocityPlusPct),
            };
        var offerings = MercenaryOfferings.GetOrCreateValue(area);
        if (offerings.Remove(owner, out var old))
            foreach (var (id, minion) in old.Recipients)
                ClearMercenaryOffering(area, id, minion, owner, old.BuffRow);
        offerings[owner] = new(caster, use.BuffRow, now + seconds, stats);
        TickMercenaryOfferings(area, now);
    }

    static void ClearMercenaryOffering(GameArea area, uint id, SpawnedMonster minion, uint owner, ushort row)
    {
        minion.RemoveTemporaryStats(MercenaryOfferingStatKey);
        area.Buffs.Clear(id, row, owner);
    }

    internal static void CleanupMercenaryOfferingsOnDeath(GameArea area, uint id, SpawnedMonster monster)
    {
        if (!MercenaryOfferings.TryGetValue(area, out var offerings) || offerings.Count == 0) return;
        foreach (var (owner, offering) in offerings.ToArray())
        {
            if (owner == id || ReferenceEquals(offering.Caster, monster))
            {
                foreach (var (recipientId, minion) in offering.Recipients)
                    ClearMercenaryOffering(area, recipientId, minion, owner, offering.BuffRow);
                offerings.Remove(owner);
            }
            else if (offering.Recipients.Remove(id, out var recipient))
                ClearMercenaryOffering(area, id, recipient, owner, offering.BuffRow);
        }
        if (offerings.Count == 0) MercenaryOfferings.Remove(area);
    }

    internal static void RemoveMercenaryOfferingsOnUnload()
    {
        foreach (var (area, offerings) in MercenaryOfferings)
        {
            void Remove(GameArea world)
            {
                foreach (var (owner, offering) in offerings)
                    foreach (var (id, minion) in offering.Recipients)
                        ClearMercenaryOffering(world, id, minion, owner, offering.BuffRow);
                offerings.Clear();
            }
            if (area.Driven && !area.Owned) area.Defer(Remove);
            else Remove(area);
        }
        MercenaryOfferings.Clear();
    }

    static void TickMercenaryOfferings(GameArea area, double now)
    {
        if (!MercenaryOfferings.TryGetValue(area, out var offerings) || offerings.Count == 0) return;
        area.SyncLivingMonsters();
        foreach (var (owner, offering) in offerings.ToArray())
        {
            bool active = now < offering.Until && offering.Caster.Hostile && !offering.Caster.Dead && offering.Caster.Life > 0
                && ReferenceEquals(area.Monsters.GetValueOrDefault(owner), offering.Caster);
            foreach (var (id, minion) in offering.Recipients.ToArray())
            {
                if (active && MercenaryOfferingMinion(minion, owner) && ReferenceEquals(area.Monsters.GetValueOrDefault(id), minion))
                    continue;
                ClearMercenaryOffering(area, id, minion, owner, offering.BuffRow);
                offering.Recipients.Remove(id);
            }
            if (!active)
            {
                offerings.Remove(owner);
                continue;
            }
            foreach (var (id, minion) in area.LivingSummons)
            {
                if (!MercenaryOfferingMinion(minion, owner) || !offering.Recipients.TryAdd(id, minion)) continue;
                minion.SetTemporaryStats(MercenaryOfferingStatKey, offering.Stats);
                area.Buffs.Set(id, BuffRows.Spec(offering.BuffRow, owner, offering.Stats, offering.Until - now));
            }
        }
    }
}
