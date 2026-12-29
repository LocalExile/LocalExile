using GameServer.Core.World;

public static partial class Game
{
    // Percent recovery uses the maximum pool, including its reserved part, and rounds down.
    public static (int Life, int Mana, uint EnergyShield) BlockRecovery(Player player, IReadOnlyDictionary<uint, int> stats)
    {
        long Pct(uint key, long maximum) => maximum * Math.Max(0, stats.GetValueOrDefault(key)) / 100;
        long FromEvasion(uint key) => stats.GetValueOrDefault(key) is > 0 and var pct
            ? (long)PlayerEvasion(player, stats) * pct / 100 : 0;
        long flatShield = Math.Max(0, stats.GetValueOrDefault(Stat.EnergyShieldGainedOnBlock));
        if (ItemEffectRules.Enabled && ItemEffectRules.For(player) is { HasBlockRecoveryRules: true } rules)
        {
            long life = 0, mana = 0, shield = flatShield;
            var list = rules.BlockRecoveryRules;
            for (int i = 0; i < list.Count; i++)
            {
                var r = list[i];
                if (r.RequiresAttack is not null || r.RequiresStaff || r.ChanceRoll) continue;
                switch (r.Kind)
                {
                    case ItemEffectRules.BlockRecoveryKind.LifePct:
                        life += Pct(r.Stat, player.PlayerMaxLife); break;
                    case ItemEffectRules.BlockRecoveryKind.ManaPct:
                        mana += Pct(r.Stat, player.Pools.Mana); break;
                    case ItemEffectRules.BlockRecoveryKind.EnergyShieldPct:
                        shield += Pct(r.Stat, player.EnergyShield.Maximum); break;
                    case ItemEffectRules.BlockRecoveryKind.EnergyShieldPctOfArmour:
                        shield += Pct(r.Stat, player.Pools.Armour); break;
                    case ItemEffectRules.BlockRecoveryKind.EnergyShieldPctOfEvasion:
                        shield += FromEvasion(r.Stat); break;
                }
            }
            return ((int)life, (int)mana, (uint)Math.Min(uint.MaxValue, shield));
        }
        return ((int)Pct(Stat.RecoverPctOfMaximumLifeOnBlock, player.PlayerMaxLife), (int)Pct(Stat.ManaPctGainedOnBlock, player.Pools.Mana),
            (uint)Math.Min(uint.MaxValue, flatShield + Pct(Stat.EnergyShieldPctGainedOnBlock, player.EnergyShield.Maximum)
                + Pct(Stat.EnergyShieldPctOfArmourRatingGainedOnBlock, player.Pools.Armour)
                + FromEvasion(Stat.EnergyShieldPctOfEvasionRatingGainedOnBlock)));
    }

    // "When you Block" effects occur before the blocked hit's damage, including the damage retained by Glancing Blows:
    // GGG's servers (3.30.0b) send the gained Life and then the hit's damage as two Life updates, and a gain at a full
    // pool is lost. Commit all three pools in the area's frame before routing the hit through ES/Mana/Life. Reaching full here
    // ends leech even though this same hit lowers the pool again: GGG's servers remove the leech buff between those two
    // updates (5 of 5 blocks that filled Life while leeching), and leech runs on after blocks that do not fill it.
    static void RecoverOnBlockLocked(Player player, IReadOnlyDictionary<uint, int> stats, double now, bool attack,
        SpawnedMonster? attacker = null)
    {
        using var recoverySource = RecoverySourceScope.Enter("onBlock");
        if (player.PlayerLife == 0 || player.Closed || player.LeavingArea) return;
        // Reported once every pool is written (a listener's change is kept, RecoveryReport.ListenerLeftNoLife).
        using var reports = RecoveryReport.Defer();
        int Get(uint key) => stats.GetValueOrDefault(key);
        if (Get(Stat.RegeneratePctArmourAsLifeOver1SecondOnBlock) is int armourPct and > 0)
            BeginOneSecondRegeneration(player.BlockRegenRecovery ??= new(), now,
                player.Pools.Armour * (double)armourPct / 100, Get);
        var recovery = BlockRecovery(player, stats);
        var leech = LeechOf(player);
        bool lifeOk = !LifeRecovery.NonLeechBlocked(Get);
        bool esOk = Get(Stat.CannotRecoverEnergyShield) == 0 && Get(Stat.NoEnergyShieldRecovery) == 0;
        long life = lifeOk ? (long)player.Pools.LifeGainedOnBlock + recovery.Life : 0;
        long mana = (long)player.Pools.ManaGainedOnBlock + recovery.Mana;
        long shieldTotal = esOk ? recovery.EnergyShield : 0;
        WeaponProfile? weapon = null;
        WeaponProfile Weapon() => weapon ??= WeaponProfileFor(player, activeSet: true);

        if (ItemEffectRules.Enabled && ItemEffectRules.For(player) is { HasBlockRecoveryRules: true } rules)
        {
            var list = rules.BlockRecoveryRules;
            for (int i = 0; i < list.Count; i++)
            {
                var r = list[i];
                if (r.ChanceRoll || (r.RequiresAttack is null && !r.RequiresStaff)) continue;
                if (r.RequiresAttack is bool needAttack && needAttack != attack) continue;
                int value = Get(r.Stat);
                if (value <= 0) continue;
                if (r.RequiresStaff && !Weapon().Staff) continue;
                switch (r.Kind)
                {
                    case ItemEffectRules.BlockRecoveryKind.LifePct when lifeOk:
                        life += (long)player.PlayerMaxLife * value / 100; break;
                    case ItemEffectRules.BlockRecoveryKind.ManaPct:
                        mana += (long)player.Pools.Mana * value / 100; break;
                    case ItemEffectRules.BlockRecoveryKind.EnergyShieldPct when esOk:
                        shieldTotal += (long)player.EnergyShield.Maximum * value / 100; break;
                    case ItemEffectRules.BlockRecoveryKind.EnergyShieldPctOfArmour when esOk:
                        shieldTotal += (long)player.Pools.Armour * value / 100; break;
                    case ItemEffectRules.BlockRecoveryKind.EnergyShieldPctOfEvasion when esOk:
                        shieldTotal += (long)PlayerEvasion(player, stats) * value / 100; break;
                }
            }
        }
        else
        {
            if (lifeOk && attack && Get(Stat.RecoverPctLifeWhenYouBlockAttackDamageWhileWieldingAStaff) is int staffRecovery and > 0
                && Weapon().Staff)
                life += (long)player.PlayerMaxLife * staffRecovery / 100;
            if (esOk && !attack && Get(Stat.RecoverPctEnergyShieldWhenYouBlockSpellDamageWhileWieldingAStaff) is int staffEs and > 0
                && Weapon().Staff)
                shieldTotal += (long)player.EnergyShield.Maximum * staffEs / 100;
        }
        // "Recover # Energy Shield when you Block Spell Damage" (Safeguard).
        if (esOk && !attack && Get(Stat.RecoverXEnergyShieldOnSpellBlock) is int flatEs and > 0)
            shieldTotal += flatEs;

        uint shield = (uint)Math.Min(uint.MaxValue, Math.Max(0, shieldTotal));
        if (life > 0) player.PlayerLife = PetrifiedBlood.RecoverLife(player, player.PlayerLife, life, ref leech.LifeInstantCarry, minimum: 1);
        if (mana > 0 && !ManaRecoveryBlocked(player, now, stats))
        {
            uint manaBefore = player.PlayerMana;
            player.PlayerMana = RecoveryPool.Advance(manaBefore, (uint)UnreservedMana(player), mana,
                ref leech.ManaInstantCarry);
            RecoveryReport.Pool(player, "mana", RecoverySourceScope.Current, manaBefore, player.PlayerMana, mana,
                (uint)UnreservedMana(player));
        }
        if (shield > 0) player.EnergyShield.Gain(shield, EnergyShieldRecoveryCeiling(player, stats));

        if (ItemEffectRules.Enabled && ItemEffectRules.For(player) is { HasBlockRecoveryRules: true } activeRules)
        {
            var list = activeRules.BlockRecoveryRules;
            for (int i = 0; i < list.Count; i++)
            {
                var r = list[i];
                if (!r.ChanceRoll) continue;
                int chance = Get(r.Stat);
                if (chance <= 0) continue;
                if (r.Kind == ItemEffectRules.BlockRecoveryKind.StartEsRecharge)
                {
                    TryStartRecharge(chance);
                }
                else if (r.Kind == ItemEffectRules.BlockRecoveryKind.RestoreWard)
                    TryRestoreBrokenWard(player, now, chance, player.IncomingHitRandom);
            }
            var buffs = activeRules.BlockBuffRules;
            for (int i = 0; i < buffs.Count; i++)
            {
                var b = buffs[i];
                int value = Get(b.Stat);
                if (value <= 0) continue;
                if (b.RequiresDualWield && !Weapon().DualWield) continue;
                if (b.ChanceRoll && !RandomRolls.Chance(value, 100, player.IncomingHitRandom)) continue;
                if (b.Buff == ItemEffectRules.BlockBuffKind.UnholyMight)
                {
                    int ms = b.DurationStat is uint durStat ? Get(durStat) : 0;
                    double seconds = ms > 0 ? ms / 1000d : b.Seconds;
                    if (seconds > 0) GrantTimedUnholyMightLocked(player, now, seconds);
                }
                else if (b.Buff == ItemEffectRules.BlockBuffKind.Elusive)
                    TryGainElusiveOnBlockLocked(player, stats, now, player.IncomingHitRandom);
            }
            var debuffs = activeRules.BlockDebuffRules;
            for (int i = 0; i < debuffs.Count; i++)
            {
                var d = debuffs[i];
                int value = Get(d.Stat);
                if (value <= 0) continue;
                if (d.RequiresShield && !Weapon().Shield) continue;
                if (d.ChanceRoll && !RandomRolls.Chance(value, 100, player.IncomingHitRandom)) continue;
                if (d.Debuff == "intimidate" && d.Seconds > 0
                    && attacker is { Hostile: true, Dead: false, Life: > 0, Invulnerable: false })
                {
                    int stunDur = Get(Stat.EnemiesYouIntimidateHaveStunDurationOnSelfPlusPct);
                    ApplyIntimidateLocked(attacker, now, now + d.Seconds / attacker.RecipientDebuffRate, stunDur, Get);
                }
            }
        }
        else
        {
            TryStartRecharge(Get(Stat.EnergyShieldRechargesOnBlockPct));
            TryRestoreBrokenWard(player, now, Get(Stat.RestoreWardOnBlockPct), player.IncomingHitRandom);
            int unholyChance = Get(Stat.ChanceToGainUnholyMightOnBlockPct);
            if (unholyChance > 0 && RandomRolls.Chance(unholyChance, 100, player.IncomingHitRandom))
            {
                int ms = Get(Stat.ChanceToGainUnholyMightOnBlockMs);
                GrantTimedUnholyMightLocked(player, now, ms > 0 ? ms / 1000d : 3.0);
            }
            int elusiveChance = Get(Stat.ChanceToGainElusiveWhenYouBlockWhileDualWieldingPct);
            if (elusiveChance > 0 && Weapon().DualWield && RandomRolls.Chance(elusiveChance, 100, player.IncomingHitRandom))
                TryGainElusiveOnBlockLocked(player, stats, now, player.IncomingHitRandom);
            if (Get(Stat.IntimidateEnemiesFor4SecondsOnBlockWhileHoldingAShield) > 0 && Weapon().Shield
                && attacker is { Hostile: true, Dead: false, Life: > 0, Invulnerable: false })
                ApplyIntimidateLocked(attacker, now, now + HitDebuffSeconds / attacker.RecipientDebuffRate,
                    Get(Stat.EnemiesYouIntimidateHaveStunDurationOnSelfPlusPct), Get);
        }
        TrimLeechLocked(player);

        void TryStartRecharge(int chance)
        {
            if (!RandomRolls.Chance(chance, 100, player.IncomingHitRandom)) return;
            if (Get(Stat.KeystoneEternalYouth) != 0) StartLifeRechargeLocked(player, now, Get);
            else player.EnergyShield.StartRecharge(now, Get);
        }
    }
}
