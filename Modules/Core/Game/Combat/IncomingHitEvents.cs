public static partial class Game
{
    const string TakenProjectileDamage = "have_taken_projectile_damage_recently";
    const string EnemyAttackHit = "have_been_hit_by_an_attack_recently";

    static double WindDancerHitFactor(Player player, bool attack, double now, IReadOnlyDictionary<uint, int> stats)
        => !attack || stats.GetValueOrDefault(Stat.KeystoneWindDancer) == 0 ? 1
            : player.RecentEvents.Happened(EnemyAttackHit, now) ? 1.2 : .8;

    sealed record ChannelHitSupport(int Generation, PlayerInventories Items, long ItemChanges, CharacterStats.Pools Pools,
        object? PublishedSkills, long ExtraModsRevision, long RequirementsRevision, double Factor)
    {
        public bool Current(Player player, ChannelPaymentReceipt paid, PlayerInventories? items) =>
            Generation == paid.Generation && ReferenceEquals(items, Items) && Items.Changes == ItemChanges
            && ReferenceEquals(player.Pools, Pools) && ReferenceEquals(player.PlayerSkillsCache, PublishedSkills)
            && ExtraModsRevision == GameEvents.ItemExtraMods.Revision && RequirementsRevision == GameEvents.RequirementExemptions.Revision;
    }
    static readonly RuleTable<Player, ChannelHitSupport> ChannelHitSupports = new();

    static double CaptureChannelHitSupport(Player player, ChannelPaymentReceipt paid, SupportedGem skill, PlayerInventories items)
    {
        int pct = skill.Effect == paid.Effect && skill.RequirementsMet
            ? skill.Stats.GetValueOrDefault(Stat.SupportStormBarrierDamageTakenWhenHitPlusPctFinalWhileChannelling) : 0;
        double factor = Math.Max(0, 1 + pct / 100d);
        ChannelHitSupports.AddOrUpdate(player, new(paid.Generation, items, items.Changes, player.Pools, player.PlayerSkillsCache,
            GameEvents.ItemExtraMods.Revision, GameEvents.RequirementExemptions.Revision, factor));
        return factor;
    }

    // Keep the paid skill's factor until its source changes. A hit can arrive after a socket change and before
    // the next skill publication, or outside area frames where a SupportedSkill lookup builds the entire skill.
    public static double InfusedChannellingHitFactor(Player player, double now)
    {
        if (player.PaidChannel is not { } paid) return 1;
        var items = PlayerInventories.Current(CharacterName(player));
        double factor = ChannelHitSupports.TryGetValue(player, out var kept) && kept.Current(player, paid, items)
            ? kept.Factor : CaptureChannelHitSupport(player, paid, BaseSupportedSkill(player, paid.Skill), items ?? ItemsOf(player));
        return factor != 1 && ChannelPaymentActionCurrent(player, paid, now) ? factor : 1;
    }

    // Every accepted enemy hit records the same events, whether it came from a monster action or a testing tool.
    // Call in the area's frame after applying damage. Presentation must not create gameplay events a second time.
    static void RecordIncomingHitLocked(Player player, double now, bool spell, bool blocked, bool suppressed,
        long lifeDamage, bool damaged, bool critical = false, bool enemy = true, bool projectile = false, bool attack = false,
        SpawnedMonster? attacker = null, IReadOnlyDictionary<uint, int>? stats = null, uint byId = 0, int physicalTaken = 0)
    {
        if (enemy)
        {
            player.RecentEnemyHits.Record(now);
            RecordArsenalOfVengeanceHit(player, stats, now);
            if (attack) player.RecentEvents.Record(EnemyAttackHit, now);
            if (damaged)
            {
                player.RecentEvents.Record(DamagedByHitEvent, now);
                if (projectile) player.RecentEvents.Record(TakenProjectileDamage, now);
            }
        }
        player.RecentEvents.Record(StatConditions.BeenHit, now);
        if (critical) player.LastCritTakenAt = now;
        if (blocked)
        {
            player.RecentEvents.Record(StatConditions.Blocked, now);
            if ((stats?.GetValueOrDefault(Stat.KeystoneRetaliationHits) ?? 0) == 0)
                OpenRetaliationWindows(player, blocked: true, now);
            player.RecentEvents.Record(spell ? StatConditions.BlockedSpell : StatConditions.BlockedAttack, now);
            QueueFlaskTrigger(player, FlaskEnchantments.Trigger.Block);
            if (enemy) TryQueueManaStaffWave(player, now);
            if (ItemEffectRules.Enabled) CastSocketedSpellOnBlock(player, now, attacker);
        }
        if (suppressed) player.RecentEvents.Record(StatConditions.SuppressedSpell, now);
        if (lifeDamage > 0 && lifeDamage * 100 >= (long)player.PlayerMaxLife * 15)
        {
            player.RecentEvents.Record(StatConditions.TakenSavageHit, now);
            OpenRetaliationWindows(player, blocked: false, now);
            QueueFlaskTrigger(player, FlaskEnchantments.Trigger.SavageHit);
        }
        ChargesWhenHit(player, blocked, spell, critical, attacker, stats, now, byId, melee: attack && !projectile, physicalTaken: physicalTaken,
            suppressed: suppressed);
    }
}
