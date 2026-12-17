public static partial class Game
{
    internal const int MercenaryBoneOffering = 3300, MercenaryFleshOffering = 3290;
    const string MercenaryOfferingStatKey = "mercenary_offering";

    sealed record MercenaryOffering(SpawnedMonster Caster, ushort BuffRow, double Until, IReadOnlyDictionary<uint, int> Stats)
    {
        public readonly Dictionary<uint, SpawnedMonster> Recipients = [];
    }

    static readonly RuleTable<GameArea, Dictionary<uint, MercenaryOffering>> MercenaryOfferings = new();

    internal static bool IsMercenaryOffering(int? effect) => effect is MercenaryBoneOffering or MercenaryFleshOffering;

    internal static bool MercenaryOfferingCorpse(SpawnedMonster corpse) =>
        corpse.Dead && corpse.Life == 0 && !corpse.CorpseConsumed && !corpse.Ailments.Shattered
        && CorpseTypeAllowsUse(corpse, minionSkill: true);

    static bool MercenaryOfferingMinion(SpawnedMonster minion, uint owner) =>
        minion.SummonerId == owner && minion.Hostile && !minion.Dead && minion.Life > 0
        && minion.Effects[Stat.IsTotem] == 0;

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
        double seconds = SkillDurationModifiers.Seconds(durationMs, key => caster.Effects[key], Get);
        if (seconds <= 0) return;
        var stats = effect == MercenaryBoneOffering
            ? new Dictionary<uint, int>
            {
                [Stat.MonsterBaseBlockPct] = Get(Stat.MonsterBaseBlockPct),
                [Stat.BaseSpellBlockPct] = Get(Stat.BaseSpellBlockPct),
                [Stat.LifeRegenerationRatePerMinutePctIfBlockedRecently] = Get(Stat.MinionLifeRegenerationRatePerMinutePctIfBlockedRecently),
            }
            : new Dictionary<uint, int>
            {
                [Stat.AttackSpeedPlusPct] = Get(Stat.AttackSpeedPlusPctGrantedFromSkill),
                [Stat.BaseCastSpeedPlusPct] = Get(Stat.CastSpeedPlusPctGrantedFromSkill),
                [Stat.BaseMovementVelocityPlusPct] = Get(Stat.BaseMovementVelocityPlusPct),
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
