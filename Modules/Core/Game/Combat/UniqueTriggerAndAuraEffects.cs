using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    const string KilledShockedEnemyEvent = "killed_shocked_enemy";
    const string FireHitDamageTakenEvent = "fire_hit_damage_taken";

    sealed class UniqueTriggerPlayerState
    {
        public int TrapMoveBonusPct;
        public double TrapMoveBonusUntil = double.NegativeInfinity;
        public long KalisaManaSpent;
        public double KalisaCritUntil = double.NegativeInfinity;
        public double KalisaAreaUntil = double.NegativeInfinity;
        public int ManastormMaxLightning;
        public double ManastormUntil = double.NegativeInfinity;
        public int SpellCastCount;
        public double ShapersPresenceUntil = double.NegativeInfinity;
        public double StunEsRegenPerSecond;
        public double StunEsRegenUntil = double.NegativeInfinity;
        public double StunEsCarry;
        public double BurdenLifeCarry;
        public double GuaranteedAttackCritUntil = double.NegativeInfinity;
        public int BrinerotArcaneSurgeEffectPct;
        public double BrinerotArcaneSurgeUntil = double.NegativeInfinity;
        public double LastLifeFlaskHitChargeAt = double.NegativeInfinity;
    }

    static readonly Store<Player, UniqueTriggerPlayerState> UniqueTriggerStates = new();

    static UniqueTriggerPlayerState UniqueTriggerStateOf(Player player) => UniqueTriggerStates.GetValue(player, static _ => new());

    /// <summary>Deerstalker: records timed movement speed bonus on throwing a trap.</summary>
    internal static void RecordTrapThrowMoveBonus(Player player, int movePct, double until)
    {
        var st = UniqueTriggerStateOf(player);
        st.TrapMoveBonusPct = movePct;
        st.TrapMoveBonusUntil = Math.Max(st.TrapMoveBonusUntil, until);
        MarkPlayerStats(player, PlayerStatStep.Sources);
    }

    /// <summary>Kalisa's Grace &amp; Replica Kalisa's Grace: tracks cumulative mana spent in 800-mana windows.</summary>
    internal static void RecordKalisaManaSpentLocked(Player player, uint amount, IReadOnlyDictionary<uint, int> stats, double now)
    {
        if (amount == 0) return;
        int critBonus = stats.GetValueOrDefault(Stat.GainCriticalStrikeChancePctFor2SecondsWhenYouSpend800Mana);
        int aoeBonus = stats.GetValueOrDefault(Stat.GainAreaOfEffectPlusPctFor2SecondsWhenYouSpend800Mana);
        if (critBonus == 0 && aoeBonus == 0) return;
        var st = UniqueTriggerStateOf(player);
        st.KalisaManaSpent += amount;
        if (st.KalisaManaSpent >= 800)
        {
            st.KalisaManaSpent %= 800;
            if (critBonus != 0) st.KalisaCritUntil = now + 2.0;
            if (aoeBonus != 0) st.KalisaAreaUntil = now + 2.0;
            MarkPlayerStats(player, PlayerStatStep.Sources);
        }
    }

    /// <summary>The Devouring Diadem, Manastorm, and Tawhanuku's Timing hooks on skill activation.</summary>
    internal static void OnUniqueTriggerSkillUseLocked(Player player, int effect, bool activated,
        IReadOnlyDictionary<uint, int> raw, double now)
    {
        if (!activated || player.PlayerLife == 0) return;

        // The Devouring Diadem: #% chance for Energy Shield Recharge to start when you use a Skill.
        if (raw.GetValueOrDefault(Stat.EnergyShieldRechargesOnSkillUseChancePct) is int esChance and > 0
            && RandomRolls.Chance(esChance, 100, AreaRng(player)))
            player.EnergyShield.StartRecharge(now, raw.GetValueOrDefault);

        bool isSpell = effect >= 0 && SkillsFor(player).IsSpell(effect) && !SkillsFor(player).IsAttack(effect);
        if (!isSpell) return;

        // Manastorm: When you Cast a Spell, Sacrifice all Mana to gain Added Maximum Lightning Damage equal to #% of Mana Sacrificed for 4 seconds.
        if (raw.GetValueOrDefault(Stat.OnCastLoseAllManaGainPctAsMaximumLightningDamageFor4Seconds) is int manastormPct and > 0
            && player.PlayerMana > 0)
        {
            uint sacrificed = player.PlayerMana;
            player.PlayerMana = 0;
            var st = UniqueTriggerStateOf(player);
            st.ManastormMaxLightning = ActorScale.Saturate((long)sacrificed * manastormPct / 100);
            st.ManastormUntil = now + 4.0;
            MarkPlayerStats(player, PlayerStatStep.Sources);
            player.Frames.Area?.Life.Resend(player);
        }

        // Tawhanuku's Timing: Every fifth time you Cast a Spell, Gain Energy Shield equal to the Skill's Cost.
        if (raw.GetValueOrDefault(Stat.GainSpellCostAsEnergyShieldEveryFifthCast) != 0)
        {
            var st = UniqueTriggerStateOf(player);
            st.SpellCastCount++;
            if (st.SpellCastCount % 5 == 0
                && raw.GetValueOrDefault(Stat.CannotRecoverEnergyShield) == 0
                && raw.GetValueOrDefault(Stat.NoEnergyShieldRecovery) == 0)
            {
                int baseCost = 0;
                foreach (var (k, v) in SkillsFor(player).EffectStats(effect, 1))
                    if (k == Stat.BaseManaCost) { baseCost = Math.Max(0, v); break; }
                if (baseCost > 0)
                    player.EnergyShield.Gain((uint)baseCost, EnergyShieldCapForKeystones(player, player.EnergyShield.Maximum, raw));
            }
        }
    }

    /// <summary>The Burden of Shadows degen + Regenerate % ES over 1s when Stunned notable.</summary>
    internal static void AdvanceUniqueTriggerDegenAndRegenLocked(Player player, double from, double now,
        IReadOnlyDictionary<uint, int> stats)
    {
        double dt = now - from;
        if (dt <= 0 || player.PlayerLife == 0) return;

        // The Burden of Shadows: Lose X Life per second while not in Grace Period.
        if (!InGracePeriod(player)
            && stats.GetValueOrDefault(Stat.LifeDegenerationPerMinuteNotInGrace) is int lifeDegenPerMin and > 0)
        {
            var st = UniqueTriggerStateOf(player);
            double loss = lifeDegenPerMin / 60.0 * dt + st.BurdenLifeCarry;
            int whole = (int)Math.Floor(loss);
            st.BurdenLifeCarry = loss - whole;
            if (whole > 0)
            {
                player.PlayerLife = (uint)Math.Max(0, (long)player.PlayerLife - whole);
                if (player.PlayerLife == 0) RecordHardcoreDeath(player);
            }
        }

        // Notable: Regenerate #% of Energy Shield over 1 second when Stunned.
        if (UniqueTriggerStates.TryGetValue(player, out var state) && state.StunEsRegenPerSecond > 0
            && state.StunEsRegenUntil > from)
        {
            double activeDt = Math.Max(0, Math.Min(now, state.StunEsRegenUntil) - from);
            if (activeDt > 0 && stats.GetValueOrDefault(Stat.CannotRecoverEnergyShield) == 0
                && stats.GetValueOrDefault(Stat.NoEnergyShieldRecovery) == 0)
            {
                double gain = state.StunEsRegenPerSecond * activeDt + state.StunEsCarry;
                uint whole = (uint)Math.Floor(gain);
                state.StunEsCarry = gain - whole;
                if (whole > 0)
                    player.EnergyShield.Gain(whole, EnergyShieldCapForKeystones(player, player.EnergyShield.Maximum, stats));
            }
            if (now >= state.StunEsRegenUntil)
            {
                state.StunEsRegenPerSecond = 0;
                state.StunEsCarry = 0;
            }
        }
    }

    /// <summary>Notable: Regenerate #% of Energy Shield over 1 second when Stunned.</summary>
    internal static void RecordUniqueTriggerStunnedLocked(Player player, IReadOnlyDictionary<uint, int> stats, double now)
    {
        int pct = stats.GetValueOrDefault(Stat.RegeneratePctEnergyShieldOver1SecondWhenStunned);
        if (pct <= 0 || player.EnergyShield.Maximum == 0) return;
        var st = UniqueTriggerStateOf(player);
        st.StunEsRegenPerSecond = player.EnergyShield.Maximum * (pct / 100.0);
        st.StunEsRegenUntil = now + 1.0;
    }

    /// <summary>Lash of Retribution: Your next non-Channelling Attack within X ms after being Crit is a guaranteed Critical Strike.</summary>
    internal static void RecordUniqueTriggerCritHitLocked(Player player, IReadOnlyDictionary<uint, int> stats, double now)
    {
        int ms = stats.GetValueOrDefault(Stat.AlwaysCritOnNextNonChannellingAttackWithinXMsAfterBeingCrit);
        if (ms <= 0) return;
        UniqueTriggerStateOf(player).GuaranteedAttackCritUntil = now + ms / 1000.0;
    }

    internal static bool ConsumeLashOfRetributionCritLocked(Player player, bool attack, bool channelled, double now)
    {
        if (!attack || channelled || !UniqueTriggerStates.TryGetValue(player, out var st)) return false;
        if (st.GuaranteedAttackCritUntil <= now) return false;
        st.GuaranteedAttackCritUntil = double.NegativeInfinity;
        return true;
    }

    /// <summary>Dawnbreaker: records fire hit damage taken recently (reduces attack block per 200 fire hit damage).</summary>
    internal static void RecordUniqueTriggerFireHitTakenLocked(Player player, int fireDamage, double now)
    {
        if (fireDamage <= 0) return;
        player.RecentEvents.RecordAmount(FireHitDamageTakenEvent, now, fireDamage);
        if (StatSourceValues(player).GetValueOrDefault(Stat.AttackBlockPctPer200FireHitDamageTakenRecently) != 0)
            MarkPlayerStats(player, PlayerStatStep.Sources);
    }

    /// <summary>Dawnbreaker: Scorch Enemies in Close Range when you Block.</summary>
    internal static void ScorchCloseEnemiesOnBlockLocked(Player player, IReadOnlyDictionary<uint, int> stats, double now)
    {
        int chance = stats.GetValueOrDefault(Stat.ScorchEnemiesInCloseRangeOnBlock);
        if (chance <= 0 || !RandomRolls.Chance(chance, 100, player.IncomingHitRandom)) return;
        const int closeRange = 25;
        var origin = player.Walk.Position(now);
        foreach (var (id, enemy) in player.Area.MonstersNear(origin, closeRange))
        {
            if (!enemy.Hostile || enemy.Dead || enemy.Life == 0 || enemy.Invulnerable || enemy.EntranceGrace) continue;
            if (Dist(enemy.Walk.Position(now), origin) > closeRange) continue;
            if (AlternateAilmentWithoutHit(enemy.RuleAilments, AlternateKind.Scorch, now,
                stats.GetValueOrDefault, name => enemy.Effects[name]) is not null)
                MonsterDebuffsChanged(player, id);
        }
    }

    /// <summary>Brinerot Flag: Warcry grants Arcane Surge to you and nearby allies with up to +50% effect per 5 power.</summary>
    internal static void OnUniqueTriggerWarcryLocked(Player player, int power, IReadOnlyDictionary<uint, int> stats, double now)
    {
        int per5 = stats.GetValueOrDefault(Stat.ArcaneSurgeToYouAndAlliesOnWarcryWithEffectPlusPctPer5PowerUpTo50Pct);
        if (per5 <= 0) return;
        int bonusEffect = Math.Min(50, Math.Max(0, power / 5) * per5);
        var st = UniqueTriggerStateOf(player);
        st.BrinerotArcaneSurgeEffectPct = bonusEffect;
        st.BrinerotArcaneSurgeUntil = now + ArcaneSurgeSeconds;
        GainArcaneSurgeLocked(player, now);
    }

    internal static int BrinerotArcaneSurgeBonusEffect(Player player, double now) =>
        UniqueTriggerStates.TryGetValue(player, out var st) && st.BrinerotArcaneSurgeUntil > now ? st.BrinerotArcaneSurgeEffectPct : 0;

    /// <summary>Esh's Mirror, Solstice Vigil, and Goblinedge kill hooks.</summary>
    internal static void OnUniqueTriggerKillLocked(Player player, SpawnedMonster slain, double now, bool culled = false)
    {
        if (!slain.Hostile) return;
        if (slain.Ailments.Magnitude(MonsterElementalAilments.Kind.Shock, now) > 0)
        {
            player.RecentEvents.RecordAmount(KilledShockedEnemyEvent, now);
            var raw = StatSourceValues(player);
            if (raw.GetValueOrDefault(Stat.MinimumAddedLightningDamagePerShockedEnemyKilledRecently) != 0
                || raw.GetValueOrDefault(Stat.MaximumAddedLightningDamagePerShockedEnemyKilledRecently) != 0)
                MarkPlayerStats(player, PlayerStatStep.Sources);
        }

        if (slain.Rarity is MonsterRarity.Rare or MonsterRarity.Unique
            && StatSourceValues(player).GetValueOrDefault(Stat.GainShapersPresenceFor10SecondsOnKillingRareOrUniqueMonster) != 0)
        {
            UniqueTriggerStateOf(player).ShapersPresenceUntil = now + 10.0;
            MarkPlayerStats(player, PlayerStatStep.Sources);
        }

        if (culled && StatSourceValues(player).GetValueOrDefault(Stat.FrenzyAndPowerChargeAddDurationMsOnCull) is int addMs and > 0)
        {
            var charges = ChargesOf(player);
            double addSec = addMs / 1000.0;
            charges.State.Extend(ChargeType.Frenzy, addSec, now);
            charges.State.Extend(ChargeType.Power, addSec, now);
        }
    }

    /// <summary>Notables: Life Flask charges on suppressing spell / on hit once per second.</summary>
    internal static Task GrantUniqueLifeFlaskChargesOnSuppress(Player player)
    {
        int charges = StatSourceValues(player).GetValueOrDefault(Stat.LifeFlasksGainXChargesOnSuppressingSpell);
        if (charges <= 0) return Task.CompletedTask;
        return GainLifeFlaskOnlyCharges(player, charges, "spell suppression");
    }

    internal static Task GrantUniqueLifeFlaskChargeOnHit(Player player, double now)
    {
        int charges = StatSourceValues(player).GetValueOrDefault(Stat.LifeFlasksGainAChargeOnHitOncePerSecond);
        if (charges <= 0) return Task.CompletedTask;
        var st = UniqueTriggerStateOf(player);
        if (now - st.LastLifeFlaskHitChargeAt < 1.0) return Task.CompletedTask;
        st.LastLifeFlaskHitChargeAt = now;
        return GainLifeFlaskOnlyCharges(player, charges, "hit once per second");
    }

    static Task GainLifeFlaskOnlyCharges(Player player, int amount, string why)
    {
        var catalog = ItemsFor(player);
        return GainFlaskCharges(player, (flask, _) =>
            catalog.ByHash(flask.Item.TypeHash) is { } type && catalog.FlaskOf(type) is { LifePerUse: > 0 } ? amount : 0, why);
    }

    /// <summary>Notable: Claw hits have #% chance to Steal a Power, Frenzy, or Endurance Charge on Hit.</summary>
    internal static void ClawStealChargeOnHitLocked(Player player, SkillCatalog.Unarmed weapon,
        IReadOnlyDictionary<uint, int> playerStats, SpawnedMonster target)
    {
        int chance = playerStats.GetValueOrDefault(Stat.ClawStealPowerFrenzyEnduranceChargesOnHitPct);
        if (chance <= 0 || !WeaponIdentity.CountsAs(weapon.ItemClass, weapon.LocalSources, "Claw")) return;
        if (!RandomRolls.Chance(chance, 100, AreaRng(player))) return;
        var stolen = (ChargeType)AreaRng(player).Next(3);
        ChargesOf(player).Enqueue(new ChargeEvent.Grant(stolen, 1, "claw steal charge"));
    }

    /// <summary>Queen of the Forest: flat Physical Damage taken modifier vs Beasts.</summary>
    public static int BeastPhysicalDamageTakenModifier(SpawnedMonster? attacker, Func<uint, int> get)
    {
        if (attacker?.Variety is not { } variety) return 0;
        bool isBeast = variety.Id.Contains("Beast", StringComparison.OrdinalIgnoreCase)
            || variety.Id.Contains("Bear", StringComparison.OrdinalIgnoreCase)
            || variety.Id.Contains("Ape", StringComparison.OrdinalIgnoreCase)
            || variety.Id.Contains("Rhoa", StringComparison.OrdinalIgnoreCase)
            || variety.Id.Contains("Spider", StringComparison.OrdinalIgnoreCase);
        return isBeast ? get(Stat.PhysicalDamageTakenPlusVsBeasts) : 0;
    }

    /// <summary>Notables: Cannot be Ignited by Ignited Enemies / Cannot be Bled by Bleeding Enemies.</summary>
    public static bool ImmuneToAilmentFromAilmentedAttacker(SpawnedMonster? attacker, Func<uint, int> get,
        bool ignite, bool bleed, double now)
    {
        if (attacker is null) return false;
        if (ignite && get(Stat.CannotBeIgnitedByIgnitedEnemies) != 0 && attacker.Ignites.BurningAt(now)) return true;
        if (bleed && get(Stat.CannotBeBledByBleedingEnemies) != 0 && attacker.Bleeds.BurningAt(now)) return true;
        return false;
    }

    /// <summary>Notables: Enemies Cursed by you have #% reduced Life Regeneration Rate / cannot Recharge Energy Shield.</summary>
    public static double CursedMonsterLifeRegenMultiplier(SpawnedMonster monster, Player player, double now)
    {
        if (!monster.HasCurses || !monster.Curses.HasActive(now)) return 1.0;
        int pct = StatSourceValues(player).GetValueOrDefault(Stat.EnemiesCursedByYouHaveLifeRegenerationRatePlusPct);
        return pct == 0 ? 1.0 : Math.Max(0, 1 + pct / 100.0);
    }

    public static bool CursedMonsterCannotRechargeEs(SpawnedMonster monster, Player player, double now) =>
        monster.HasCurses && monster.Curses.HasActive(now)
        && StatSourceValues(player).GetValueOrDefault(Stat.EnemiesYouCurseCannotRechargeEnergyShield) != 0;

    /// <summary>Notable: Enemies Taunted by your Warcries take #% increased Damage.</summary>
    public static int WarcryTauntedDamageTakenPct(SpawnedMonster monster, Player player, double now) =>
        WasWarcryTaunted(monster, player.Id, now)
            ? StatSourceValues(player).GetValueOrDefault(Stat.TauntedEnemiesByWarcryDamageTakenPlusPct) : 0;

    /// <summary>Applies all Wave 6 derived/timed player stats in PlayerStatStep.Sources.</summary>
    internal static void ApplyUniqueTriggerPlayerStats(Player player, StatMap stats, double now)
    {
        static int Get(StatMap s, uint k) => s.GetValueOrDefault(k);

        // Ewar's Mirage: main-hand additional chains / off-hand additional projectiles for attacks.
        var mods = ItemsFor(player).Mods;
        if (ActiveMainHand(player) is { Item: var mainItem })
        {
            int mainChains = PlainItemSum(mainItem, mods).GetValueOrDefault(Stat.AttacksNumOfAdditionalChainsWhenInMainHand);
            if (mainChains != 0) AddTo(stats, Stat.AttacksNumOfAdditionalChains, mainChains);
        }
        if (ActiveOffHand(player) is { Item: var offItem })
        {
            int offProj = PlainItemSum(offItem, mods).GetValueOrDefault(Stat.AttacksNumberOfAdditionalProjectilesWhenInOffHand);
            if (offProj != 0) AddTo(stats, Stat.AttacksNumberOfAdditionalProjectiles, offProj);
        }

        // Esh's Mirror: Adds 1 to 10 Lightning Damage per Shocked Enemy Killed Recently.
        int eshMin = Get(stats, Stat.MinimumAddedLightningDamagePerShockedEnemyKilledRecently);
        int eshMax = Get(stats, Stat.MaximumAddedLightningDamagePerShockedEnemyKilledRecently);
        if (eshMin != 0 || eshMax != 0)
        {
            long shockedKills = player.RecentEvents.Amount(KilledShockedEnemyEvent, now);
            if (shockedKills > 0)
            {
                if (eshMin != 0) AddTo(stats, Stat.GlobalMinimumAddedLightningDamage, shockedKills * eshMin);
                if (eshMax != 0) AddTo(stats, Stat.GlobalMaximumAddedLightningDamage, shockedKills * eshMax);
            }
        }

        // Dawnbreaker: -1% Attack Block per 200 Fire Damage Taken from Hits Recently.
        int blockPerFire = Get(stats, Stat.AttackBlockPctPer200FireHitDamageTakenRecently);
        if (blockPerFire != 0)
        {
            long fireTaken = player.RecentEvents.Amount(FireHitDamageTakenEvent, now);
            long steps = fireTaken / 200;
            if (steps > 0) AddTo(stats, Stat.AdditionalBlockPct, steps * blockPerFire);
        }

        // Notable: #% less/more Damage Taken per active Totem.
        int takenPerTotem = Get(stats, Stat.DamageTakenPlusPctFinalPerTotem);
        if (takenPerTotem != 0)
        {
            int activeTotems = 0;
            foreach (var totem in player.Totems.All)
                if (totem.Alive(now)) activeTotems++;
            if (activeTotems > 0)
                AddTo(stats, Stat.DamageTakenPlusPctFinal, (long)takenPerTotem * activeTotems);
        }

        // Notable: Physical Damage Taken + per Character Level.
        int physPerLevel = Get(stats, Stat.PhysicalDamageTakenPlusPerLevel);
        if (physPerLevel != 0)
            AddTo(stats, Stat.PhysicalDamageTakenPlus, (long)physPerLevel * player.Pools.Level);

        // Notable: Ignore Movement Penalties from Armour (offset body armour / shield movement speed penalty).
        if (Get(stats, Stat.IgnoreArmourMovementPenalties) != 0)
        {
            int penalty = 0;
            var catalog = ItemsFor(player);
            foreach (var entry in ItemsOf(player).EquipmentSnapshot())
            {
                if (IsInactive(player, entry.Item.Id)) continue;
                if (entry.Row == PlayerInventories.BodyArmour)
                {
                    var bt = catalog.ByHash(entry.Item.Item.TypeHash);
                    if (bt is not null)
                    {
                        var def = catalog.Defences(bt);
                        penalty += def is { ArmourMax: > 0, EvasionMax: 0, EnergyShieldMax: 0 } ? 5 : 3;
                    }
                }
                else if (entry.Row is PlayerInventories.Offhand1 or PlayerInventories.Offhand2)
                {
                    var bt = catalog.ByHash(entry.Item.Item.TypeHash);
                    if (bt?.Class == "Shield") penalty += 3;
                }
            }
            if (penalty > 0) AddTo(stats, Stat.BaseMovementVelocityPlusPct, penalty);
        }

        if (!UniqueTriggerStates.TryGetValue(player, out var st)) return;

        // Deerstalker: Movement speed after throwing a trap.
        if (st.TrapMoveBonusUntil > now && st.TrapMoveBonusPct != 0)
        {
            AddTo(stats, Stat.BaseMovementVelocityPlusPct, st.TrapMoveBonusPct);
            StatsChangeIn(st.TrapMoveBonusUntil - now);
        }

        // Kalisa's Grace & Replica Kalisa's Grace.
        if (st.KalisaCritUntil > now)
        {
            int bonus = Get(stats, Stat.GainCriticalStrikeChancePctFor2SecondsWhenYouSpend800Mana);
            if (bonus != 0) AddTo(stats, Stat.AdditionalBaseCriticalStrikeChance, bonus);
            StatsChangeIn(st.KalisaCritUntil - now);
        }
        if (st.KalisaAreaUntil > now)
        {
            int bonus = Get(stats, Stat.GainAreaOfEffectPlusPctFor2SecondsWhenYouSpend800Mana);
            if (bonus != 0) AddTo(stats, Stat.BaseSkillAreaOfEffectPlusPct, bonus);
            StatsChangeIn(st.KalisaAreaUntil - now);
        }

        // Manastorm: Added maximum lightning damage for 4s.
        if (st.ManastormUntil > now && st.ManastormMaxLightning > 0)
        {
            AddTo(stats, Stat.GlobalMaximumAddedLightningDamage, st.ManastormMaxLightning);
            StatsChangeIn(st.ManastormUntil - now);
        }

        // Solstice Vigil: Shaper's Presence (buffs expire 20% slower for 10s after rare/unique kill).
        if (st.ShapersPresenceUntil > now)
        {
            AddTo(stats, Stat.BuffTimePassedPlusPctOnlyBuffCategory, -20);
            StatsChangeIn(st.ShapersPresenceUntil - now);
        }
    }
}
