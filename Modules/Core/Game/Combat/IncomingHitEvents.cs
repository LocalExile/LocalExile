public static partial class Game
{
    const string TakenProjectileDamage = "have_taken_projectile_damage_recently";
    const string EnemyAttackHit = "have_been_hit_by_an_attack_recently";

    static double WindDancerHitFactor(Player player, bool attack, double now, IReadOnlyDictionary<uint, int> stats)
        => !attack || stats.GetValueOrDefault(Stat.KeystoneWindDancer) == 0 ? 1
            : player.RecentEvents.Happened(EnemyAttackHit, now) ? 1.2 : .8;

    // Infused Channelling Support (3.26+): "While Channelling a Supported Skill, take 12% less Damage from Hits", quality
    // adding 0.1% per 1% (poewiki). The client's constant support_storm_barrier_damage_taken_when_hit_+%_final_while_channelling
    // is -12 at every level, and GrantedEffectQualityStats' -100 thousandths per 1% fold into it (SkillCatalog.EffectStats),
    // so the channelled skill's supported stats hold the whole value. "Channelling" is the paid channel the conditional flag
    // _while_channelling reads (ConditionalItemPools): from the first paid tick until the channel ends. Enemy hits only
    // (a monster's hit and the synthetic one that mirrors it). 3.25 removed the Infusion buff and the per-gem-tag damage
    // types, so there is no type or duration to track.
    static double InfusedChannellingHitFactor(Player player, double now)
    {
        if (player.PaidChannel is not { } paid || !ChannelPaymentActionCurrent(player, paid, now)) return 1;
        int pct = SupportedSkill(player, paid.Skill).Stats
            .GetValueOrDefault(Stat.SupportStormBarrierDamageTakenWhenHitPlusPctFinalWhileChannelling);
        return pct == 0 ? 1 : Math.Max(0, 1 + pct / 100d);
    }

    // Every accepted enemy hit records the same events, whether it came from a monster action or a testing tool.
    // Call in the area's frame after applying damage. Presentation must not create gameplay events a second time.
    static void RecordIncomingHitLocked(Player player, double now, bool spell, bool blocked, bool suppressed,
        long lifeDamage, bool damaged, bool critical = false, bool enemy = true, bool projectile = false, bool attack = false,
        SpawnedMonster? attacker = null)
    {
        if (enemy)
        {
            player.RecentEnemyHits.Record(now);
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
        ChargesWhenHit(player, blocked, spell, critical);
    }
}
