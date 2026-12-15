using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;
using GameServer.Core.World;

public static partial class Game
{
    sealed class UniqueHitPlayerState
    {
        public double SacrificialZealFrom;
        public double SacrificialZealUntil = double.NegativeInfinity;
        public double SacrificialZealDegenPerSecond;
        public int SacrificialZealAddedSpellPhys;
        public double StunnedWhileCastingUntil = double.NegativeInfinity;
        public double NextScorch;
        public readonly Dictionary<SpawnedMonster, LegacyBurn> Burns = [];
        public readonly List<SpawnedMonster> Targets = [];
    }

    sealed class LegacyBurn
    {
        public double Carry;
        public readonly List<(double From, double Until, double Dps)> Sources = [];
    }

    static readonly Store<Player, UniqueHitPlayerState> UniqueHitStates = new();
    static UniqueHitPlayerState UniqueHitStateOf(Player player) => UniqueHitStates.GetValue(player, static _ => new());

    internal static void ClearUniqueCombatEffects(Player player)
    {
        UniqueHitStates.Remove(player);
        UniqueTriggerStates.Remove(player);
    }

    // Corrosion subtracts from the final ratings. It is shared by attackers and expires on the monster's area clock.
    sealed class Corrosion
    {
        public int Stacks;
        public AreaTimer? Expiry;
    }

    static readonly RuleTable<SpawnedMonster, Corrosion> Corroded = new();

    internal static int AfterCorrosion(SpawnedMonster monster, int rating, int perStack) =>
        Corroded.TryGetValue(monster, out var state)
            ? (int)Math.Max(0, (long)rating - (long)perStack * state.Stacks) : rating;

    static void UniqueEffectsOnHit(Player player, SpawnedMonster target, IReadOnlyDictionary<uint, int> stats,
        bool attack, bool critical, double now, Random random)
    {
        if (!target.Hostile || target.Dead || target.Life == 0 || target.Invulnerable || target.EntranceGrace) return;
        if (attack && stats.GetValueOrDefault(Stat.AttacksCorrosionOnHitPct) is > 0 and var chance
            && RandomRolls.Chance(chance, 100, random))
        {
            var state = Corroded.GetOrCreateValue(target);
            state.Stacks = Math.Min(int.MaxValue - 1, state.Stacks) + 1;
            var area = player.Area;
            if (state.Expiry is null)
                state.Expiry = area.Timers.After(area.Frame, AreaDelayFrames(4), _ => Corroded.Remove(target), source: CombatLifetime);
            else state.Expiry.EndFrame = area.Frame + AreaDelayFrames(4);
        }
        if (critical && stats.GetValueOrDefault(Stat.InflictMalignantMadnessOnCriticalStrikePct) is > 0 and var madness
            && RandomRolls.Chance(madness, 100, random))
            InflictMalignantMadness(player.Area, target, now);
    }

    // Resolve local modifiers once when active equipment changes, before offensive snapshots are captured.
    static void ApplyLocalUniqueCombatStats(Player player, byte slot, Item item, ModCatalog mods, Dictionary<uint, int> stats)
    {
        if (slot == PlayerInventories.Boots)
        {
            if (ItemModStats.LocalValue(item, mods, Stat.LocalDisplayNearbyEnemiesScorched) != 0)
                stats[Stat.LocalDisplayNearbyEnemiesScorched] = 1;
            return;
        }
        if (slot != PlayerInventories.Amulet) return;
        var (cull, madness) = ItemModStats.LocalValuePair(item, mods,
            Stat.LocalKillEnemyOnHitIfUnder15PctLifeIfSearingExarchDominant,
            Stat.LocalInflictMalignantMadnessOnCriticalStrikePctIfEaterOfWorldsDominant);
        if (cull == 0 && madness == 0) return;
        switch (RollsFor(player).EldritchDominantSide(item))
        {
            case ItemRolls.Prefix when cull != 0:
                stats[Stat.KillEnemyOnHitIfUnder15PctLife] = 1;
                break;
            case ItemRolls.Suffix when madness > 0:
                GolemAdd(stats, Stat.InflictMalignantMadnessOnCriticalStrikePct, madness);
                break;
        }
    }

    // On-hit modifiers that need an Abyss Jewel of one kind in the item's own socket: Tombfist (a Murderous Eye Jewel lets attacks
    // intimidate, a Searching Eye Jewel lets them maim, 4 seconds each) and Command of the Pit (a Hypnotic Eye Jewel: Arcane Surge on
    // hit with spells).
    static void ApplySocketedEyeJewelHitModifiers(IEnumerable<Item> active, ItemCatalog catalog, Dictionary<uint, int> sources)
    {
        foreach (var item in active)
        {
            foreach (string eye in item.Sockets
                .Select(socket => socket is { Colour: SocketColour.Abyss, Gem: { } jewel } ? catalog.ByHash(jewel.TypeHash)?.Id : null)
                .OfType<string>().Distinct())
            {
                var (modifier, effect, value) = eye switch
                {
                    "Metadata/Items/Jewels/JewelAbyssMelee" =>
                        (Stat.LocalAttacksIntimidateOnHitFor4SecondsWithMeleeAbyssJewelSocketed, Stat.AttacksIntimidateOnHitPct, 100),
                    "Metadata/Items/Jewels/JewelAbyssRanged" =>
                        (Stat.LocalAttacksMaimOnHitFor4SecondsWithRangedAbyssJewelSocketed, Stat.LocalMaimOnHit, 1),
                    "Metadata/Items/Jewels/JewelAbyssCaster" =>
                        (Stat.LocalSpellsGainArcaneSurgeOnHitWithCasterAbyssJewelSocketed, Stat.GainArcaneSurgeOnHitPctChance, 100),
                    _ => default,
                };
                if (value != 0 && ItemModStats.LocalValue(item, catalog.Mods, modifier) != 0) GolemAdd(sources, effect, value);
            }
        }
    }

    static void OnUniqueHitSkillUseLocked(Player player, uint manaCost, IReadOnlyDictionary<uint, int> stats, double now)
    {
        if (stats.GetValueOrDefault(Stat.GainSacrificialZealOnSkillUsePctCostAsDamagePerMinute) is not (> 0 and var zealPct)) return;
        var st = UniqueHitStateOf(player);
        st.SacrificialZealFrom = now;
        st.SacrificialZealUntil = now + 4;
        st.SacrificialZealDegenPerSecond = manaCost * (zealPct / 6000d);
        st.SacrificialZealAddedSpellPhys = (int)(manaCost / 4);
        MarkPlayerStats(player, PlayerStatStep.Sources);
    }

    /// <summary>Hand of the Fervent: routes Sacrificial Zeal physical DoT through the player DoT pipeline.</summary>
    internal static int SacrificialZealPhysicalDotLocked(Player player, double from, double until,
        IReadOnlyDictionary<uint, int> stats, HashSet<DamageType> immunities)
    {
        if (!UniqueHitStates.TryGetValue(player, out var st) || st.SacrificialZealDegenPerSecond <= 0
            || st.SacrificialZealUntil <= from)
            return 0;
        from = Math.Max(from, st.SacrificialZealFrom);
        until = Math.Min(until, st.SacrificialZealUntil);
        double activeDt = until - from;
        double rate = st.SacrificialZealDegenPerSecond;
        if (until >= st.SacrificialZealUntil)
        {
            st.SacrificialZealDegenPerSecond = 0;
            st.SacrificialZealAddedSpellPhys = 0;
        }
        if (activeDt <= 0 || InTown(player) || InGracePeriod(player) || player.Immune
            || stats.GetValueOrDefault(Stat.BaseCannotBeDamaged) != 0 || HardcoreProgressBlocked(player))
            return 0;
        return ApplyShiftedOverTimeDamageLocked(player, DamageType.Physical, rate * activeDt,
            from, until, stats, immunities, out _, out _);
    }

    static bool ApplyUniqueFireIndirectDamageLocked(Player player, uint id, SpawnedMonster enemy, (int X, int Y) centre,
        double rawFire, double now, string reason, DamageType? singleType = null, DamageType? dotType = null, uint killerId = 0)
    {
        if (rawFire <= 0 || enemy.Effects.IsImmuneTo(DamageType.Fire)) return false;
        var resisted = DamageModel.Mitigate(DamagePacket.Of(DamageType.Fire, rawFire, rawFire),
            type => MonsterHitResistance(enemy, type, default, now));
        int damage = (int)Math.Clamp(Math.Round(resisted.MinTotal * MonsterDamageTaken(enemy, spell: false,
            now, elemental: true, hit: dotType is null)), 0, int.MaxValue);
        if (damage <= 0 || ApplyMonsterIndirectDamageLocked(player, enemy, damage, allyAt: centre,
            breakdown: resisted, singleType: singleType, damageOverTimeType: dotType) is not { } hit)
            return false;
        var session = ProjectilesFor(player);
        uint actor = killerId == 0 ? player.Id : killerId;
        var order = HitOrder(player, actor);
        if (dotType is null)
        {
            var target = enemy.Walk.Position(now);
            session.World(actor, SecondaryHitFeedback(actor, id, HitAngle(target.X - centre.X, target.Y - centre.Y),
                hit.Life == 0, order.Key, order.Hit, HitCode(resisted)));
        }
        if (hit.Life == 0) SetStats(player, id, [(Stat.HideMiniLifeBar, 1), (Stat.IsDead, 1)]);
        session.World(id, InstanceProtocol.LifeUpdate(id, hit.Life, orderKey: order.Key, checkpoint: order.Life),
            $"{reason} on monster 0x{id:x} for {damage}");
        long at = ProjectileRuntime.Time(now);
        if (hit.StageStarts) CommitProjectileBossStage(session, id, enemy, at);
        if (hit.Life == 0) CommitProjectileKill(session, id, enemy, at, AreaRng(player), playerKill: dotType is not null,
            skillStats: null, meleeKill: false, killerId: killerId);
        return true;
    }

    /// <summary>Torchoak Step: when a totem is hit, deal #% of totem's max life as AoE fire damage to nearby enemies.</summary>
    internal static void OnUniqueHitTotemHitLocked(Player player, TotemState.Totem totem, IReadOnlyDictionary<uint, int> stats, double now)
    {
        int pct = ActorScale.Saturate((long)stats.GetValueOrDefault(Stat.TotemPctMaximumLifeInflictedAsAoeFireDamageWhenHit)
            + totem.SkillFireBurstPct);
        if (pct <= 0 || totem.MaxLife == 0) return;
        double rawFire = Math.Max(1.0, (double)totem.MaxLife * pct / 100.0);
        List<(uint Id, SpawnedMonster Enemy)>? targets = null;
        foreach (var (id, enemy) in player.Area.MonstersNear(totem.At, 25))
        {
            if (!enemy.Hostile || enemy.Dead || enemy.Life == 0 || enemy.Invulnerable || enemy.EntranceGrace) continue;
            if (Dist(enemy.Walk.Position(now), totem.At) > 25) continue;
            (targets ??= []).Add((id, enemy));
        }
        if (targets is null) return;
        foreach (var (id, enemy) in targets)
            ApplyUniqueFireIndirectDamageLocked(player, id, enemy, totem.At, rawFire, now,
                "totem hit fire burst", singleType: DamageType.Fire, killerId: totem.Id);
    }

    /// <summary>Arcane Retaliation: records when player is stunned while casting.</summary>
    internal static void RecordUniqueHitPlayerStunnedWhileCastingLocked(Player player, double now)
    {
        UniqueHitStateOf(player).StunnedWhileCastingUntil = now + 4.0;
        MarkPlayerStats(player, PlayerStatStep.Sources);
    }

    // Legacy of Fury applies a burn to the victims present at death. Moving away does not end it.
    internal static void OnUniqueHitKillLocked(Player player, SpawnedMonster slain, double now)
    {
        if (!slain.Hostile || player.PlayerLife == 0 || player.Closed || player.LeavingArea
            || slain.RuleAilments.Magnitude((int)AlternateKind.Scorch, now) <= 0
            || PlayerStatValues(player).GetValueOrDefault(Stat.ScorchedEnemiesExplodeOnDeathFor8PctLifeAsFireDegenChance)
                is not (> 0 and var chance) || !RandomRolls.Chance(chance, 100, AreaRng(player))) return;
        var centre = slain.Walk.Position(now);
        var burns = UniqueHitStateOf(player).Burns;
        foreach (var (_, enemy) in player.Area.MonstersNear(centre, 25))
        {
            if (!ValidBurnTarget(enemy) || ReferenceEquals(slain, enemy) || Dist(centre, enemy.Walk.Position(now)) > 25) continue;
            if (!burns.TryGetValue(enemy, out var burn)) burns.Add(enemy, burn = new());
            burn.Sources.Add((now, now + 4, slain.MaxLife * .08));
        }
    }

    static bool ValidBurnTarget(SpawnedMonster enemy) => enemy.Hostile && !enemy.Dead && enemy.Life > 0
        && !enemy.Invulnerable && !enemy.EntranceGrace;

    static void AdvanceUniqueHitEffectsLocked(Player player, double from, double now, IReadOnlyDictionary<uint, int> stats)
    {
        if (now <= from || player.PlayerLife == 0 || player.LeavingArea || player.Closed || InTown(player)) return;
        if (stats.GetValueOrDefault(Stat.LocalDisplayNearbyEnemiesScorched) != 0)
        {
            var source = UniqueHitStateOf(player);
            if (now >= source.NextScorch)
            {
                source.NextScorch = now + .25;
                var origin = player.Walk.Position(now);
                var scorch = AlternateAilmentOf(AlternateKind.Scorch);
                foreach (var (_, target) in player.Area.MonstersNear(origin, 30))
                {
                    if (!ValidBurnTarget(target) || Dist(origin, target.Walk.Position(now)) > 30) continue;
                    int Get(uint stat) => target.Effects[stat];
                    if (AlternateImmune(scorch, Get)) continue;
                    double magnitude = Math.Min(scorch.Cap, Math.Floor(scorch.WithoutHit * AlternateEffectModifier(scorch, stats.GetValueOrDefault, Get)));
                    target.RuleAilments.Hold((int)AlternateKind.Scorch, player.Id, now, now + .3, magnitude);
                }
            }
        }
        if (!UniqueHitStates.TryGetValue(player, out var st) || st.Burns.Count == 0) return;
        // A death during settlement can add fresh burns.
        st.Targets.Clear();
        st.Targets.AddRange(st.Burns.Keys);
        foreach (var enemy in st.Targets)
        {
            uint id = enemy.ObjectId;
            if (!ValidBurnTarget(enemy) || !ReferenceEquals(player.Area.Monsters.GetValueOrDefault(id), enemy))
            {
                st.Burns.Remove(enemy);
                continue;
            }
            var burn = st.Burns[enemy];
            double total = burn.Carry;
            for (int i = burn.Sources.Count - 1; i >= 0; i--)
            {
                var instance = burn.Sources[i];
                total += instance.Dps * Math.Max(0, Math.Min(now, instance.Until) - Math.Max(from, instance.From));
                if (now >= instance.Until) burn.Sources.RemoveAt(i);
            }
            burn.Carry = total - Math.Floor(total);
            if (burn.Sources.Count == 0) st.Burns.Remove(enemy);
            if (total >= 1)
                ApplyUniqueFireIndirectDamageLocked(player, id, enemy, enemy.Walk.Position(now), Math.Floor(total), now,
                    "Legacy of Fury", dotType: DamageType.Fire);
        }
        st.Targets.Clear();
    }

    static void ApplySharedSuffering(Player player, StatMap stats, double now)
    {
        void Share(PlayerElementalAilments.Kind kind, uint all, uint chance)
        {
            if (player.ElementalAilments.Until(kind, now) <= now) return;
            stats[all] = 1;
            if (chance != 0) stats[chance] = 100;
        }
        Share(PlayerElementalAilments.Kind.Ignite, Stat.AllDamageCanIgnite, Stat.BaseChanceToIgnitePct);
        Share(PlayerElementalAilments.Kind.Freeze, Stat.AllDamageCanFreeze, Stat.ChanceToFreezePct);
        Share(PlayerElementalAilments.Kind.Chill, Stat.AllDamageCanChill, 0);
        Share(PlayerElementalAilments.Kind.Shock, Stat.AllDamageCanShock, Stat.ChanceToShockPct);
        foreach (var ailment in AlternateAilments)
            if (player.RuleAilments.Magnitude((int)ailment.Kind, now) > 0)
            {
                stats[AlternateCanNames[(int)ailment.Kind].All] = 1;
                stats[ailment.Always] = 1;
            }
    }

    internal static void ApplyUniqueHitPlayerStats(Player player, StatMap stats, double now)
    {
        static int Get(StatMap s, uint k) => s.GetValueOrDefault(k);

        if (Get(stats, Stat.KeystoneSharedSuffering) != 0)
            ApplySharedSuffering(player, stats, now);

        // Glory of Command: Attack AoE and Accuracy with an Ally Nearby (golems/minions).
        int allyAoe = Get(stats, Stat.AttackAreaOfEffectPlusPctWithAllyNearby);
        int allyAcc = Get(stats, Stat.AccuracyRatingPlusPctWithAllyNearby);
        if (allyAoe != 0 || allyAcc != 0)
        {
            StatsChangeIn(.25);
            if (RallyingCryNearbyAlliesLocked(player, player.Walk.Position(now), Slayer.NearbyRadius, now) > 0)
            {
                if (allyAoe != 0) AddTo(stats, Stat.AttackAreaOfEffectPlusPct, allyAoe);
                if (allyAcc != 0) AddTo(stats, Stat.AccuracyRatingPlusPct, allyAcc);
            }
        }

        if (!UniqueHitStates.TryGetValue(player, out var st)) return;

        // Hand of the Fervent: Sacrificial Zeal grants +# added spell physical damage and #% chance to ignore enemy PDR.
        if (st.SacrificialZealUntil > now)
        {
            stats[Stat.HasSacrificialZeal] = 1;
            if (st.SacrificialZealAddedSpellPhys > 0)
            {
                AddTo(stats, Stat.SpellMinimumAddedPhysicalDamage, st.SacrificialZealAddedSpellPhys);
                AddTo(stats, Stat.SpellMaximumAddedPhysicalDamage, st.SacrificialZealAddedSpellPhys);
            }
            int zealIgnorePdr = Get(stats, Stat.HitsIgnoreEnemyMonsterPhysicalDamageReductionPctChanceWhileHaveSacrificialZeal);
            if (zealIgnorePdr != 0) AddTo(stats, Stat.HitsIgnoreEnemyMonsterPhysicalDamageReductionPctChance, zealIgnorePdr);
            StatsChangeIn(st.SacrificialZealUntil - now);
        }

        // Arcane Retaliation: Spell Damage +% final if stunned while casting recently.
        int arcRetal = Get(stats, Stat.SpellDamagePlusPctFinalIfYouHaveBeenStunnedWhileCastingRecently);
        if (arcRetal != 0 && st.StunnedWhileCastingUntil > now)
        {
            AddTo(stats, Stat.ActiveSkillSpellDamagePlusPctFinal, arcRetal);
            StatsChangeIn(st.StunnedWhileCastingUntil - now);
        }
    }
}
