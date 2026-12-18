using GameServer.Core.World;

public static partial class Game
{
    public sealed record SyntheticEnemyHit(int Damage, string Mitigation, uint Life, uint Mana, uint ManaBefore,
        bool Blocked, int BlockChance, bool Suppressed, (int Chance, int Effect, bool Lucky, bool Unlucky) Suppression,
        DamagePacket Taken);

    /// <summary>A synthetic incoming enemy contact of one damage type through the player's whole defence (shift, avoidance, block when
    /// <paramref name="block"/>, resistance, armour, suppression when <paramref name="suppress"/>), as a monster's hit; for tests
    /// and testing tools. False when the player cannot be hit now.</summary>
    // Admission, prior-history decision, pool mutation and recording are a single combat commit.
    public static bool TrySyntheticEnemyHit(Player player, DamageType type, int amount, bool block, bool spell, bool suppress,
        out SyntheticEnemyHit hit, bool ranged = false) =>
        TrySyntheticEnemyHit(player, type, amount, block, spell, suppress, out hit, null, ranged);

    internal static bool TrySyntheticEnemyHit(Player player, DamageType type, int amount, bool block, bool spell, bool suppress,
        out SyntheticEnemyHit hit, SpawnedMonster? source, bool ranged = false, bool areaHit = false)
    {
        {
            hit = null!;
            if (player.Closed || player.LeavingArea || player.Paused || player.PlayerLife == 0) return false;
            double now = AreaTime(player);
            int priorContacts = player.RecentEnemyHits.Count(now);
            using var defenceTime = FortificationOf(player).Capture(now);
            // Refresh lazy aura/Fortification pools before reading ANY final defence at the accepted contact.
            var stats = CharacterPlayerStats(player);
            if (spell && DodgesSpellHit(player)) return false;
            GainLifeBeforeEnemyHitLocked(player, stats, now);
            uint manaBefore = player.PlayerMana;
            GainManaBeforeEnemyHitLocked(player, stats);
            // The order a monster's hit takes (Monsters.cs): damage taken as shifts the packet, each type taken is avoided
            // (Elusive's one roll for the whole hit first), the Gambler's one 90% resistance roll and each type's resistance,
            // then block, one armour decision for the hit, and each part through armour and the rest.
            var incoming = DamagePacket.Of(type, amount, amount);
            if (source is not null)
                incoming = ApplyPlaguebringerEnemyDamageLocked(player, source,
                    incoming.Scale(source.Ailments.ChillDamageDealtFactor(now)), now);
            var shifted = PlayerDamageTaken.Shift(incoming, stats.GetValueOrDefault);
            var kept = PlayerDamageTaken.Avoid(shifted, stats.GetValueOrDefault, player.IncomingHitRandom, out var avoided,
                ElusiveAvoidPct(player));
            var mitigated = HitRollsFor(stats).MitigateIncomingHit(kept, t =>
                new DamageModel.ResistanceValue(Resistance(player, t), MaxResistance(player, t)), player.IncomingHitRandom, out bool ninety);
            var immune = PlayerImmunities(player, stats);
            int blockChance = spell ? player.Pools.SpellBlockChance : player.Pools.BlockChance;
            bool blocked = block && RollPlayerBlock(player, blockChance, stats, now, spell);
            bool ArmourRelevant(DamageType part, DamageRange range) => !immune.Contains(part)
                && Math.Round(range.Min) > 0 && PlayerHitMitigation.ArmourPercent(player.Pools, part, stats.GetValueOrDefault, player.RecentEvents.Happened(StatConditions.Blocked, now)) > 0;
            bool nonPhysicalArmour = mitigated.Components.Any(c => c.Type != DamageType.Physical && ArmourRelevant(c.Type, c.Range));
            bool armourRelevant = nonPhysicalArmour || ArmourRelevant(DamageType.Physical, mitigated[DamageType.Physical]);
            var armour = IncomingArmourLocked(player, !blocked && armourRelevant, priorContacts, stats,
                nonPhysicalRelevant: nonPhysicalArmour);
            armour = WithRangedHitArmour(armour, stats, ranged && !spell);
            string mitigation = MitigationLabels(player, shifted, avoided, immune, ninety, armour.EffectiveArmour, stats);
            var suppression = suppress ? Suppression(player) : default;
            bool suppressed = suppress && DamageModel.Suppresses(suppression.Chance,
                player.IncomingHitRandom, suppression.Lucky, suppression.Unlucky,
                stats.GetValueOrDefault(Stat.LuckyOrUnluckyEffectsAreInsteadUnexciting) != 0);
            // Each part through armour and the rest, kept as the damage taken the ailments and recoup read.
            var ailmentTaken = DamagePacket.Empty;
            int physicalDealt = 0, chaosDealt = 0, dealt = 0;
            double hitMore = InfusedChannellingHitFactor(player, now)
                * (stats.GetValueOrDefault(Stat.KeystoneAbyssSearching) != 0 ? 1.15 : 1);
            if (areaHit && RandomRolls.Chance(stats.GetValueOrDefault(Stat.TakeHalfAreaDamageFromHitPctChance), 100, player.IncomingHitRandom))
                hitMore *= .5;
            int sourceTakenPct = source is { Hostile: true }
                ? DamageTakenFromBlindedPct(player, source.ObjectId, stats) : 0;
            if (spell && source is { Hostile: true }
                && stats.GetValueOrDefault(Stat.SpellDamageTakenPlusPctFromBlindedEnemies) is int blindedSpell and not 0
                && Blinded(player, source.ObjectId, now))
                sourceTakenPct = ActorScale.Saturate((long)sourceTakenPct + blindedSpell);
            foreach (var (part, range) in mitigated.Components)
            {
                if (immune.Contains(part)) continue;
                int value = TakenAfterResistance(player, part, (int)Math.Round(range.Min), armour.ArmourFor(part), stats,
                    attack: !spell, ranged: ranged && !spell, spell: spell, additionalIncreased: sourceTakenPct,
                    hitMore: hitMore, additionalFlat: spell && source is { Hostile: true }
                        ? ActorScale.Saturate((long)stats.GetValueOrDefault(Stat.SpellDamageTakenPlusPerBarkskinStack)
                            * stats.GetValueOrDefault(Stat.CurrentBarkskinStacks)) : 0);
                // A blocked hit deals only its share ("You take X% of Damage from Blocked Hits", 0 by default).
                if (blocked) value = (int)Math.Round(value * PlayerDamageTaken.BlockedPct(part, stats.GetValueOrDefault) / 100.0);
                if (suppressed) value = DamageModel.Suppress(value, suppression.Effect);
                ailmentTaken = ailmentTaken.Add(part, new(value, value));
                dealt += value;
                if (part == DamageType.Physical) physicalDealt += value;
                else if (part == DamageType.Chaos) chaosDealt += value;
            }
            // Fortification once, on the totals, as for a monster's hit.
            dealt = FortificationDamageTakenLocked(player, dealt, now, stats);
            chaosDealt = FortificationDamageTakenLocked(player, chaosDealt, now, stats);
            physicalDealt = Math.Min(FortificationDamageTakenLocked(player, physicalDealt, now, stats), Math.Max(0, dealt - chaosDealt));
            if (blocked) RecoverOnBlockLocked(player, stats, now, attack: !spell);
            var recouped = ailmentTaken.Select((_, r) => new(FortificationDamageTakenLocked(player, (int)r.Min, now, stats),
                FortificationDamageTakenLocked(player, (int)r.Max, now, stats)));
            if (stats.GetValueOrDefault(Stat.BaseElementalDamageHeals) != 0)
            {
                int elemental = Math.Max(0, dealt - physicalDealt - chaosDealt);
                RecoverElementalDamageAsLife(player, elemental, stats.GetValueOrDefault);
                dealt -= elemental;
                ailmentTaken = ailmentTaken.Select((part, range) => DamageTypes.IsElemental(part) ? default : range);
                recouped = recouped.Select((part, range) => DamageTypes.IsElemental(part) ? default : range);
            }
            RecoupHitLocked(player, recouped, now, stats);
            if (shifted[DamageType.Physical].Min > 0 || type == DamageType.Physical)
            {
                double preventedPhysical = shifted[DamageType.Physical].Min - physicalDealt;
                PreventedDamageOf(player).Add(now, preventedPhysical);
                RecordDivineShieldPreventedLocked(player, now, preventedPhysical, stats);
            }
            // Ghost Dance: lose 1 Ghost Shroud to recover ES before taking an unblocked hit, as for a monster's hit.
            if (!blocked) ConsumeGhostShroudOnHitLocked(player, now, stats);
            uint lifeBefore = player.PlayerLife;
            int lifeDamage = DamagePlayerHitFrom(player, physicalDealt, Math.Max(0, dealt - physicalDealt - chaosDealt), chaosDealt,
                now, stats, recouped, attacker: 0, enemyHit: true, reportHit: source is not null && GameEvents.MonsterHitTaken.Any,
                out var report, recoupSuppressed: suppressed, blocked: blocked);
            player.PlayerLife = (uint)Math.Max(0, (long)lifeBefore - lifeDamage);
            if (player.PlayerLife > 0 && report.LifeLeech > 0)
                ApplyOwnedLeechLocked(player, LeechOf(player), report.LifeLeech, 0, now);
            TrimLeechLocked(player);
            RecordIncomingHitLocked(player, stats, now, spell, blocked, suppressed, lifeDamage, dealt > 0, attack: !spell,
                physicalDamage: Math.Max(0, physicalDealt));
            if (source is { Hostile: true }) BarkskinOnEnemyHitLocked(player, !spell, spell, now, stats);
            if (suppressed && player.PlayerLife > 0 && RandomRolls.Chance(
                stats.GetValueOrDefault(Stat.EnergyShieldRechargesOnSuppressPct), 100, player.IncomingHitRandom))
                player.EnergyShield.StartRecharge(now, stats.GetValueOrDefault);
            if (spell && suppressed) OnSuppressedEnemySpellLocked(player, source, stats, now);
            RecentHitLifeLossOnHitLocked(player, now);
            UnhingedHitRecoveryLocked(player, now, stats);
            if (player.PlayerLife > 0 && stats.GetValueOrDefault(Stat.DamageTakenPlusPctToAnElementFor4SecondsWhenHitByDamageFromAnElement) != 0)
                ElementalAdaptationOnHitLocked(player, ailmentTaken, now, stats);
            if (player.PlayerLife > 0)
                TryTriggerShadeFormWhenHitLocked(player, now);
            RageWhenHitLocked(player);
            if (source is not null) OnPlayerHitAscendancyLocked(player, now, stats, lifeBefore);
            if (source is not null && report.Taken is { } hitTaken)
                GameEvents.RunMonsterHitTaken(new(player, source.ObjectId, source, shifted, hitTaken, report.Damage, blocked, now));
            if (player.PlayerLife == 0) { ClearIncomingHitTriggers(player); player.InvalidateIncomingHits(); ClearWardBreakOnDeath(player); }
            RecordHardcoreDeath(player);
            if (blocked && player.PlayerLife > 0) TriggerShieldShatterOnBlockLocked(player, now);
            hit = new(dealt, mitigation, player.PlayerLife, player.PlayerMana, manaBefore,
                blocked, blockChance, suppressed, suppression, recouped);
            return true;
        }
    }

    // The report of a hit: one label per type taken (avoided, immune, or what mitigated it); the type is named when the
    // hit has several.
    static string MitigationLabels(Player player, DamagePacket shifted, DamageType[] avoided, HashSet<DamageType> immune,
        bool ninety, int effectiveArmour, IReadOnlyDictionary<uint, int> stats)
    {
        var labels = new List<string>();
        foreach (var (part, range) in shifted.Components)
        {
            bool ninetyPart = ninety && DamageTypes.IsElemental(part);
            labels.Add(avoided.Contains(part) ? "avoidance" : immune.Contains(part) ? "immunity"
                : MitigationLabel(player, part, (int)Math.Round(range.Min), ninetyPart ? 90 : DamageTakenResistance(player, part),
                    ninetyPart ? 90 : MaxResistance(player, part), effectiveArmour, stats));
        }
        return labels.Count == 1 ? labels[0]
            : string.Join("; ", shifted.Components.Select((c, i) => DamageTypes.Name(c.Type) + ": " + labels[i]));
    }

    // What MitigateTaken applied, for a hit's report: armour or resistance, and the additional reduction.
    public static string MitigationLabel(Player player, DamageType type, int amount, int resistance, int maxResistance,
        int effectiveArmour, IReadOnlyDictionary<uint, int> stats)
    {
        var (physical, elemental) = PlayerDamageReduction(player, stats);
        int share = PlayerHitMitigation.ArmourPercent(player.Pools, type, stats.GetValueOrDefault,
            player.RecentEvents.Happened(StatConditions.Blocked, AreaTime(player)));
        if (stats.GetValueOrDefault(Stat.KeystoneSacredBastion) != 0) effectiveArmour = ActorScale.Saturate(2L * effectiveArmour);
        if (type == DamageType.Physical)
            return $"{DamageModel.ArmourReduction(share > 0 ? effectiveArmour : 0, amount)}% armour"
                + (physical > 0 ? $" + {physical}% physical damage reduction" : "");
        return $"{DamageModel.Capped(resistance, maxResistance)}% resistance" +
            (share > 0
                ? $" + {DamageModel.ArmourReduction((int)((long)effectiveArmour * share / 100), DamageModel.Mitigate(amount, resistance, maxResistance))}% armour"
                : "") +
            (DamageTypes.IsElemental(type) && elemental > 0 ? $" + {elemental}% elemental damage reduction" : "");
    }
}
